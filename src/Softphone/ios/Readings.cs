using System.Runtime.InteropServices;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The app measuring itself, in place of Instruments (PLAN.md section 2, CPU and battery): its
/// CPU time from <c>getrusage</c>, the thermal state, the battery, low power mode and memory,
/// every second. Written to the log file every second during a call and every 10 s otherwise,
/// with a summary at the end of each call split by whether the app was on screen, in the
/// background, or the phone was locked. During a call it also splits the CPU by thread
/// (<see cref="ThreadCpu"/>), every 10 s in the file and for the whole call at the end.
/// </summary>
public sealed class Readings : IDisposable
{
    // struct rusage on 64-bit Darwin: two timevals (a long and an int, padded to 16 bytes) then 14 longs.
    [StructLayout(LayoutKind.Sequential)]
    private struct TimeVal { public long Seconds; public int Microseconds; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RUsage
    {
        public TimeVal User, System;
        public long MaxRss;          // Bytes on Darwin (kilobytes on Linux).
        public long IxRss, IdRss, IsRss, MinFlt, MajFlt, NSwap, InBlock, OuBlock, MsgSnd, MsgRcv, NSignals, NVcsw, NIvcsw;
    }

    [DllImport(ObjCRuntime.Constants.libSystemLibrary, SetLastError = true)]
    private static extern int getrusage(int who, out RUsage usage);

    [DllImport(ObjCRuntime.Constants.libSystemLibrary)]
    private static extern int sysctlbyname(string name, byte[]? oldp, ref nint oldlenp, IntPtr newp, nint newlen);

    private const int RUSAGE_SELF = 0;

    private readonly Timer _timer;
    private readonly ThreadCpu? _threads;
    // Every process's CPU: with video, Apple's media daemons do some of the work (phase 2).
    private readonly SystemCpu? _system;
    private double _lastCallbacks;
    private Window _window = new();
    private readonly NSObject _thermalObserver, _powerObserver;
    private DateTime _lastAt = DateTime.UtcNow;
    private double _lastCpu;
    private int _ticks;
    private bool _failed;
    private float _battery = -1;
    private UIDeviceBatteryState _batteryState;
    private CallTally? _call;

    /// <summary>Where the app is: on screen, in the background, or the phone locked. Set by the scene and app delegates.</summary>
    public static volatile string Place = "on screen";

    /// <summary>The latest readings, one line, for the screen. Raised on a timer thread.</summary>
    public event Action<string>? Updated;

    public Readings()
    {
        UIDevice.CurrentDevice.BatteryMonitoringEnabled = true;
        ReadBattery();
        _lastCpu = CpuSeconds(out _);
        try
        {
            _threads = new ThreadCpu();   // On the main thread (built in FinishedLaunching), which it then knows.
        }
        catch (Exception ex)
        {
            AppLog.Write($"readings: CPU by thread unavailable ({ex.GetType().Name}: {ex.Message})");
        }
        try
        {
            _system = new SystemCpu();
        }
        catch (Exception ex)
        {
            AppLog.Write($"readings: the whole phone's CPU unavailable ({ex.GetType().Name}: {ex.Message})");
        }
        _lastCallbacks = AudioIO.CallbackSeconds;
        _thermalObserver = NSNotificationCenter.DefaultCenter.AddObserver(NSProcessInfo.ThermalStateDidChangeNotification,
            _ => AppLog.Write($"thermal state: {Thermal()}"));
        _powerObserver = NSNotificationCenter.DefaultCenter.AddObserver(NSProcessInfo.PowerStateDidChangeNotification,
            _ => AppLog.Write($"low power mode: {(NSProcessInfo.ProcessInfo.LowPowerModeEnabled ? "on" : "off")}"));
        _timer = new Timer(_ => Tick(), null, 1000, 1000);
    }

    /// <summary>The device and what it's running, for the top of the log.</summary>
    public static string Describe()
    {
        var p = NSProcessInfo.ProcessInfo;
        var d = UIDevice.CurrentDevice;
        return $"{Machine()} ({d.Model}), {d.SystemName} {d.SystemVersion}, {p.ActiveProcessorCount} cores, " +
            $"{p.PhysicalMemory / (1024 * 1024)} MB, thermal {Thermal()}, low power mode {(p.LowPowerModeEnabled ? "on" : "off")}";
    }

    /// <summary>Starts adding up a call's readings.</summary>
    public void CallStarted()
    {
        lock (this)
        {
            _call = new CallTally(CpuSeconds(out _), _battery);
            _window = new Window();
        }
    }

    /// <summary>Logs the call's readings and stops adding them up.</summary>
    public void CallEnded()
    {
        CallTally? t;
        lock (this)
        {
            t = _call;
            _call = null;
        }
        if (t == null || t.Seconds == 0) return;
        double cpu = CpuSeconds(out var maxRss) - t.StartCpu;
        var places = string.Join(", ", t.ByPlace.Select(kv => $"{kv.Key} {Pct(kv.Value.Cpu, kv.Value.Seconds)} over {Span(kv.Value.Seconds)}"));
        var thermal = string.Join(", ", t.Thermal.Select(kv => $"{kv.Key} {Span(kv.Value)}"));
        var all = t.SystemSeconds > 0 ? $"; every process together {Pct(t.SystemCpu, t.SystemSeconds)} of a core" : "";
        AppLog.Write($"readings for the call ({Span(t.Seconds)}): CPU {Pct(cpu, t.Seconds)} of a core on average ({places}){all}; " +
            $"the busiest second {t.MaxPct:0.0}%; thermal {thermal}; battery {Battery(t.StartBattery)} to {Battery(_battery)}; " +
            $"memory peak {maxRss / (1024 * 1024)} MB, GC heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB, " +
            $"collections {GC.CollectionCount(0) - t.Gc0}/{GC.CollectionCount(1) - t.Gc1}/{GC.CollectionCount(2) - t.Gc2} (gen 0/1/2)");
        if (_threads != null && t.ByThread.Seconds > 0)
            AppLog.Write($"readings for the call by thread: {ThreadCpu.Describe(t.ByThread.Groups, t.ByThread.Seconds, t.ByThread.Callbacks, t.ByThread.Cpu)}");
        AppLog.Write($"readings for the call by step: {Steps.Describe(t.StepsFrom, t.Seconds)}");
    }

    private void Tick()
    {
        try
        {
            var now = DateTime.UtcNow;
            double wall = (now - _lastAt).TotalSeconds;
            double cpu = CpuSeconds(out var maxRss);
            double used = cpu - _lastCpu;
            _lastAt = now;
            _lastCpu = cpu;
            var groups = _threads?.Sample();
            double callbacks = AudioIO.CallbackSeconds;
            double ours = callbacks - _lastCallbacks;
            _lastCallbacks = callbacks;
            if (wall <= 0) return;
            double pct = used / wall * 100;
            double? system = _system?.Sample();
            if (++_ticks % 10 == 0) UIApplication.SharedApplication.BeginInvokeOnMainThread(ReadBattery);

            string place = Place;
            var thermal = Thermal();
            var line = $"CPU {pct:0.0}%{(system is { } sys ? $" (all {sys:0}%)" : "")} · {thermal} · battery {Battery(_battery)}{(_batteryState == UIDeviceBatteryState.Unplugged ? "" : $" ({State(_batteryState)})")} · " +
                $"{maxRss / (1024 * 1024)} MB";
            bool inCall;
            Window? full = null;
            lock (this)
            {
                inCall = _call != null;
                if (_call is { } t && wall < 5)
                {
                    t.Seconds += wall;
                    var b = t.ByPlace.TryGetValue(place, out var v) ? v : (0, 0);
                    t.ByPlace[place] = (b.Cpu + used, b.Seconds + wall);
                    t.Thermal[thermal] = (t.Thermal.TryGetValue(thermal, out var s) ? s : 0) + wall;
                    if (pct > t.MaxPct) t.MaxPct = pct;
                    if (system is { } allCpu)
                    {
                        t.SystemCpu += allCpu / 100 * wall;
                        t.SystemSeconds += wall;
                    }
                    if (groups != null)
                    {
                        t.ByThread.Add(groups, wall, used, ours);
                        _window.Add(groups, wall, used, ours);
                        if (_window.Seconds >= 10)
                        {
                            full = _window;
                            _window = new Window();
                        }
                    }
                }
            }
            if (full != null)
            {
                AppLog.Detail($"readings: CPU by thread over {full.Seconds:0} s: {ThreadCpu.Describe(full.Groups, full.Seconds, full.Callbacks, full.Cpu)}");
                AppLog.Detail($"readings: steps over {full.Seconds:0} s: {Steps.Describe(full.StepsFrom, full.Seconds)}");
            }
            if (_ticks % 10 == 0 && RuntimeCheck.Flush() is { } runtime) AppLog.Detail(runtime);
            if (inCall || _ticks % 10 == 0) AppLog.Detail($"readings: {line} · {place} · GC heap {GC.GetTotalMemory(false) / (1024 * 1024)} MB");
            Updated?.Invoke(line);
        }
        catch (Exception ex)
        {
            if (!_failed) AppLog.Write($"readings failed: {ex.GetType().Name}: {ex.Message}");
            _failed = true;
        }
    }

    private void ReadBattery()
    {
        _battery = UIDevice.CurrentDevice.BatteryLevel;
        _batteryState = UIDevice.CurrentDevice.BatteryState;
    }

    /// <summary>The process's CPU time so far (user and system, all threads), in seconds.</summary>
    private static double CpuSeconds(out long maxRss)
    {
        if (getrusage(RUSAGE_SELF, out var u) != 0) throw new InvalidOperationException($"getrusage failed ({Marshal.GetLastPInvokeError()})");
        maxRss = u.MaxRss;
        return u.User.Seconds + u.User.Microseconds / 1e6 + u.System.Seconds + u.System.Microseconds / 1e6;
    }

    private static string Thermal() => NSProcessInfo.ProcessInfo.ThermalState switch
    {
        NSProcessInfoThermalState.Nominal => "nominal",
        NSProcessInfoThermalState.Fair => "fair",
        NSProcessInfoThermalState.Serious => "serious",
        NSProcessInfoThermalState.Critical => "critical",
        var s => s.ToString(),
    };

    private static string Machine()
    {
        try
        {
            nint len = 0;
            if (sysctlbyname("hw.machine", null, ref len, IntPtr.Zero, 0) != 0 || len <= 0) return "?";
            var buf = new byte[len];
            if (sysctlbyname("hw.machine", buf, ref len, IntPtr.Zero, 0) != 0) return "?";
            return System.Text.Encoding.ASCII.GetString(buf, 0, (int)len).TrimEnd('\0');
        }
        catch (Exception ex)
        {
            return $"? ({ex.GetType().Name})";
        }
    }

    private static string Battery(float level) => level < 0 ? "?" : $"{level * 100:0}%";
    private static string State(UIDeviceBatteryState s) => s switch
    {
        UIDeviceBatteryState.Charging => "charging",
        UIDeviceBatteryState.Full => "full",
        _ => "unknown",
    };
    private static string Pct(double cpu, double seconds) => seconds > 0 ? $"{cpu / seconds * 100:0.0}%" : "?";
    private static string Span(double seconds) => TimeSpan.FromSeconds(Math.Round(seconds)).ToString(seconds >= 3600 ? @"h\:mm\:ss" : @"m\:ss");

    // CPU by thread added up over a stretch of a call: the threads in each group are the most seen at once.
    private sealed class Window
    {
        public readonly Dictionary<string, (double Cpu, double Kernel, int Threads)> Groups = new();
        public readonly (long Ticks, long Count)[] StepsFrom = Steps.Snapshot();
        public double Seconds, Cpu, Callbacks;

        public void Add(Dictionary<string, (double Cpu, double Kernel, int Threads)> sample, double seconds, double cpu, double callbacks)
        {
            foreach (var (name, (c, k, n)) in sample)
            {
                var g = Groups.TryGetValue(name, out var v) ? v : (0, 0, 0);
                Groups[name] = (g.Cpu + c, g.Kernel + k, Math.Max(g.Threads, n));
            }
            Seconds += seconds;
            Cpu += cpu;
            Callbacks += callbacks;
        }
    }

    private sealed class CallTally(double startCpu, float startBattery)
    {
        public readonly Window ByThread = new();
        public readonly (long Ticks, long Count)[] StepsFrom = Steps.Snapshot();
        public double StartCpu { get; } = startCpu;
        public float StartBattery { get; } = startBattery;
        public double Seconds;
        public double MaxPct;
        public double SystemCpu, SystemSeconds;
        public readonly Dictionary<string, (double Cpu, double Seconds)> ByPlace = new();
        public readonly Dictionary<string, double> Thermal = new();
        public int Gc0 { get; } = GC.CollectionCount(0);
        public int Gc1 { get; } = GC.CollectionCount(1);
        public int Gc2 { get; } = GC.CollectionCount(2);
    }

    public void Dispose()
    {
        _timer.Dispose();
        NSNotificationCenter.DefaultCenter.RemoveObserver(_thermalObserver);
        NSNotificationCenter.DefaultCenter.RemoveObserver(_powerObserver);
    }
}
