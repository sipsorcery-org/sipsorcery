using System.Runtime.InteropServices;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Each thread's CPU time, from Mach (<c>task_threads</c> and <c>thread_info</c>), added up by the
/// thread's name, so the readings can say where a call's CPU goes: Apple's audio I/O thread (voice
/// processing, with our callbacks inside it), the send thread, the thread pool (RTP in, SIP,
/// timers), the main thread (the screen), and the rest.
/// </summary>
/// <remarks>Built on the main thread, which it then knows by its port. A thread that ends between
/// two samples takes its last moments with it; <see cref="Readings"/> shows that as "unaccounted"
/// (the process's total from <c>getrusage</c> less what the threads add up to).</remarks>
public sealed unsafe class ThreadCpu
{
    private const string LibSystem = ObjCRuntime.Constants.libSystemLibrary;
    private const int THREAD_IDENTIFIER_INFO = 4, THREAD_EXTENDED_INFO = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct IdentifierInfo
    {
        public ulong ThreadId, ThreadHandle, DispatchQueueAddress;
    }

    // struct thread_extended_info: times in nanoseconds, then eight int32s and a 64-byte name.
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedInfo
    {
        public ulong UserTime, SystemTime;
        public int CpuUsage, Policy, RunState, Flags, SleepTime, CurrentPriority, Priority, MaxPriority;
        public fixed byte Name[64];
    }

    [DllImport(LibSystem)]
    private static extern int task_threads(uint task, out IntPtr threads, out uint count);

    [DllImport(LibSystem)]
    private static extern int thread_info(uint thread, int flavor, void* info, ref uint count);

    [DllImport(LibSystem)]
    private static extern int mach_port_deallocate(uint task, uint name);

    [DllImport(LibSystem)]
    private static extern int vm_deallocate(uint task, nuint address, nuint size);

    [DllImport(LibSystem)]
    private static extern uint mach_thread_self();

    private readonly uint _task, _main;
    private Dictionary<ulong, (ulong Total, ulong Kernel)> _last = new();
    private bool _failed;

    /// <summary>Each thread's group, by its thread ID, as of the last sample (for <see cref="RuntimeCheck"/>'s lists).</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<ulong, string> Names = new();

    public ThreadCpu()
    {
        // mach_task_self() is a macro for this variable.
        var lib = ObjCRuntime.Dlfcn.dlopen(LibSystem, 0);
        var symbol = ObjCRuntime.Dlfcn.dlsym(lib, "mach_task_self_");
        if (symbol == IntPtr.Zero) throw new InvalidOperationException("no mach_task_self_");
        _task = (uint)Marshal.ReadInt32(symbol);
        _main = mach_thread_self();
        Sample();
    }

    /// <summary>
    /// The CPU seconds each group of threads used since the last sample, the part of them in the
    /// kernel (system calls: the network stack, waits), and how many threads it had; empty once
    /// anything has failed (logged once).
    /// </summary>
    public Dictionary<string, (double Cpu, double Kernel, int Threads)> Sample()
    {
        var groups = new Dictionary<string, (double Cpu, double Kernel, int Threads)>();
        if (_failed) return groups;
        var seen = new Dictionary<ulong, (ulong Total, ulong Kernel)>(_last.Count + 4);
        IntPtr list = IntPtr.Zero;
        uint count = 0;
        try
        {
            int kr = task_threads(_task, out list, out count);
            if (kr != 0) throw new InvalidOperationException($"task_threads returned {kr}");
            var threads = (uint*)list;
            int lastError = 0;
            for (int i = 0; i < count; i++)
            {
                uint thread = threads[i];
                IdentifierInfo id;
                ExtendedInfo info;
                uint idCount = (uint)(sizeof(IdentifierInfo) / 4), infoCount = (uint)(sizeof(ExtendedInfo) / 4);
                // A thread can end between the list and its info: skip it.
                if ((kr = thread_info(thread, THREAD_IDENTIFIER_INFO, &id, ref idCount)) != 0 ||
                    (kr = thread_info(thread, THREAD_EXTENDED_INFO, &info, ref infoCount)) != 0)
                {
                    lastError = kr;
                    continue;
                }

                ulong ns = info.UserTime + info.SystemTime, kernel = info.SystemTime;
                seen[id.ThreadId] = (ns, kernel);
                // A thread new since the last sample started in this interval.
                bool known = _last.TryGetValue(id.ThreadId, out var before) && ns >= before.Total && kernel >= before.Kernel;
                ulong used = known ? ns - before.Total : ns, usedKernel = known ? kernel - before.Kernel : kernel;
                string group = Group(thread, System.Text.Encoding.UTF8.GetString(info.Name, Length(info.Name, 64)));
                Names[id.ThreadId] = group;
                var g = groups.TryGetValue(group, out var v) ? v : (0, 0, 0);
                groups[group] = (g.Cpu + used / 1e9, g.Kernel + usedKernel / 1e9, g.Threads + 1);
            }
            if (seen.Count == 0 && count > 0) throw new InvalidOperationException($"thread_info returned {lastError}");
            _last = seen;
        }
        catch (Exception ex)
        {
            _failed = true;
            groups.Clear();
            AppLog.Write($"readings: CPU by thread unavailable ({ex.Message})");
        }
        finally
        {
            if (list != IntPtr.Zero)
            {
                var threads = (uint*)list;
                for (int i = 0; i < count; i++) mach_port_deallocate(_task, threads[i]);
                vm_deallocate(_task, (nuint)list, (nuint)(count * sizeof(uint)));
            }
        }
        return groups;
    }

    private string Group(uint thread, string name)
    {
        if (thread == _main) return "main (UI)";
        if (name.StartsWith(".NET TP Worker", StringComparison.Ordinal)) return "thread pool";
        if (name.Length == 0) return "unnamed";
        return name.Length > 40 ? name[..40] : name;
    }

    private static int Length(byte* s, int max)
    {
        int n = 0;
        while (n < max && s[n] != 0) n++;
        return n;
    }

    /// <summary>
    /// "AURemoteIO::IOThread 5.1% (our callbacks 0.8%), audio send 1.9% (kernel 0.6%), …": the
    /// groups by CPU, as a share of a core over <paramref name="seconds"/>, with the kernel's part
    /// where it's 0.1% or more, and what's left as "other".
    /// </summary>
    public static string Describe(Dictionary<string, (double Cpu, double Kernel, int Threads)> groups, double seconds, double callbacks, double total)
    {
        if (seconds <= 0 || groups.Count == 0) return "?";
        string Pct(double cpu) => $"{cpu / seconds * 100:0.0}%";
        var parts = new List<string>();
        double shown = 0, other = 0;
        int otherThreads = 0;
        bool callbacksShown = false;
        foreach (var (name, (cpu, kernel, threads)) in groups.OrderByDescending(kv => kv.Value.Cpu))
        {
            if (cpu / seconds < 0.002 || parts.Count >= 8)
            {
                other += cpu;
                otherThreads += threads;
                continue;
            }
            shown += cpu;
            var part = $"{name}{(threads > 1 ? $" ×{threads}" : "")} {Pct(cpu)}";
            if (kernel / seconds >= 0.001) part += $" (kernel {Pct(kernel)})";
            if (!callbacksShown && name.Contains("IOThread", StringComparison.Ordinal))
            {
                part += $" (our callbacks {Pct(callbacks)})";
                callbacksShown = true;
            }
            parts.Add(part);
        }
        if (other > 0) parts.Add($"other ({otherThreads} threads) {Pct(other)}");
        if (!callbacksShown) parts.Add($"our audio callbacks {Pct(callbacks)}");
        double unaccounted = total - shown - other;
        if (unaccounted / seconds >= 0.002) parts.Add($"unaccounted (threads that ended) {Pct(unaccounted)}");
        return string.Join(", ", parts);
    }
}
