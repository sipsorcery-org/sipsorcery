using System.Runtime.InteropServices;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The whole phone's CPU, every process together, from Mach (<c>host_processor_info</c>): each
/// core's ticks busy and idle. The app's own CPU (<c>getrusage</c>) leaves out WebKit, whose
/// networking, web content and GPU processes do all of the page's video (phase 2a, PLAN.md
/// section 2), and Apple's media daemons, which capture and decode for both ways of doing video;
/// this counts them, along with anything else the phone happens to be doing.
/// </summary>
public sealed unsafe class SystemCpu
{
    private const string LibSystem = ObjCRuntime.Constants.libSystemLibrary;
    private const int PROCESSOR_CPU_LOAD_INFO = 2, CPU_STATE_MAX = 4, CPU_STATE_IDLE = 2;

    [DllImport(LibSystem)]
    private static extern uint mach_host_self();

    [DllImport(LibSystem)]
    private static extern int host_processor_info(uint host, int flavor, out uint processorCount, out IntPtr info, out uint infoCount);

    [DllImport(LibSystem)]
    private static extern int vm_deallocate(uint task, nuint address, nuint size);

    private readonly uint _host, _task;
    private ulong _lastBusy, _lastTotal;

    /// <summary>The number of cores Mach reports.</summary>
    public int Cores { get; private set; }

    public SystemCpu()
    {
        _host = mach_host_self();
        var lib = ObjCRuntime.Dlfcn.dlopen(LibSystem, 0);
        var symbol = ObjCRuntime.Dlfcn.dlsym(lib, "mach_task_self_");
        if (symbol == IntPtr.Zero) throw new InvalidOperationException("no mach_task_self_");
        _task = (uint)Marshal.ReadInt32(symbol);
        if (!Read(out _lastBusy, out _lastTotal)) throw new InvalidOperationException("host_processor_info gave nothing");
    }

    /// <summary>
    /// Every process's CPU since the last sample, as a percentage of one core (so 600% is all six
    /// of an iPhone 14's cores busy), or null if Mach didn't answer.
    /// </summary>
    public double? Sample()
    {
        if (!Read(out ulong busy, out ulong total)) return null;
        ulong dBusy = busy - _lastBusy, dTotal = total - _lastTotal;
        _lastBusy = busy;
        _lastTotal = total;
        if (dTotal == 0) return null;
        return (double)dBusy / dTotal * Cores * 100;
    }

    private bool Read(out ulong busy, out ulong total)
    {
        busy = total = 0;
        if (host_processor_info(_host, PROCESSOR_CPU_LOAD_INFO, out uint count, out IntPtr info, out uint infoCount) != 0 || info == IntPtr.Zero)
            return false;
        try
        {
            Cores = (int)count;
            var ticks = (uint*)info;
            for (int cpu = 0; cpu < count; cpu++)
            {
                for (int state = 0; state < CPU_STATE_MAX; state++)
                {
                    uint t = ticks[cpu * CPU_STATE_MAX + state];
                    total += t;
                    if (state != CPU_STATE_IDLE) busy += t;
                }
            }
            return true;
        }
        finally
        {
            vm_deallocate(_task, (nuint)(ulong)info, infoCount * sizeof(uint));
        }
    }
}
