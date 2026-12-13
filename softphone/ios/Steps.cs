using System.Diagnostics;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// One step of a call's audio work, timed where it runs: the time and the number of times,
/// added up. A step can run on any thread.
/// </summary>
public sealed class Step(string name)
{
    private long _ticks, _count;

    public string Name { get; } = name;

    /// <summary>Adds the time since <paramref name="start"/> (a <see cref="Stopwatch"/> timestamp).</summary>
    public void Since(long start)
    {
        Interlocked.Add(ref _ticks, Stopwatch.GetTimestamp() - start);
        Interlocked.Increment(ref _count);
    }

    public (long Ticks, long Count) Read() => (Volatile.Read(ref _ticks), Volatile.Read(ref _count));
}

/// <summary>
/// The steps of a call's audio, timed as the call runs, so the CPU by thread (<see cref="ThreadCpu"/>)
/// can be split into what each step costs on the phone. <see cref="Readings"/> logs them every
/// 10 s and for the whole call, in milliseconds per second (1 ms/s is 0.1% of a core).
/// </summary>
public static class Steps
{
    // The send thread (AudioIO.SendLoop and CallAudio.PushMicrophone).
    public static readonly Step SendBusy = new("send thread busy");
    public static readonly Step Resample = new("resample");
    public static readonly Step Encode = new("encode");
    public static readonly Step Send = new("RTP send");
    public static readonly Step Protect = new("SRTP protect");

    // Incoming RTP, on the thread pool (CallAudio.OnRtpPacket).
    public static readonly Step Unprotect = new("SRTP unprotect");
    public static readonly Step Received = new("RTP handler");
    public static readonly Step Decode = new("decode");
    public static readonly Step JitterWrite = new("jitter buffer write");

    // The audio I/O thread (AudioIO's render callback).
    public static readonly Step Render = new("speaker render");

    private static readonly Step[] All = [SendBusy, Resample, Encode, Send, Protect, Unprotect, Received, Decode, JitterWrite, Render];

    /// <summary>Every step's totals now, to subtract from later.</summary>
    public static (long Ticks, long Count)[] Snapshot() => All.Select(s => s.Read()).ToArray();

    /// <summary>
    /// "send thread busy 1.9 ms/s (50/s, 38 µs each), resample …": each step since
    /// <paramref name="from"/>, over <paramref name="seconds"/> of wall time. Steps that didn't run are left out.
    /// </summary>
    public static string Describe((long Ticks, long Count)[] from, double seconds)
    {
        if (seconds <= 0) return "?";
        var parts = new List<string>();
        for (int i = 0; i < All.Length; i++)
        {
            var (ticks, count) = All[i].Read();
            ticks -= from[i].Ticks;
            count -= from[i].Count;
            if (count <= 0) continue;
            double ms = ticks * 1000.0 / Stopwatch.Frequency;
            parts.Add($"{All[i].Name} {ms / seconds:0.00} ms/s ({count / seconds:0}/s, {ms * 1000 / count:0.0} µs each)");
        }
        return parts.Count == 0 ? "none ran" : string.Join(", ", parts);
    }
}
