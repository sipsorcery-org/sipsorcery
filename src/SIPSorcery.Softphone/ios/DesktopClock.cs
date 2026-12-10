namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// The desktop's clock, as the phone can tell it from the desktop's RTCP sender reports. Each
/// report carries the desktop's wall-clock time as it was sent; arriving a moment later, the
/// phone's time less the report's is the difference between the two clocks plus the one-way
/// delay. The smallest seen is closest to the difference alone: on the same Wi-Fi, within a few
/// milliseconds. The test pattern draws the desktop's clock on every frame, so this clock shown
/// beside their video says, in one screenshot, how long ago the frame on the screen was drawn
/// (PLAN.md phase 2: glass-to-glass delay from the pattern's clock).
/// </summary>
/// <remarks>The desktop's SIPSorcery fills a report's time from <c>DateTime.Now</c>, the same clock
/// the page draws the pattern's from. The two clocks are taken to be in the same time zone.</remarks>
public sealed class DesktopClock
{
    private const ulong NtpToUnixSeconds = 2_208_988_800;
    private readonly object _lock = new();
    private double _minOffsetMs = double.MaxValue;
    private double _lastOffsetMs;

    /// <summary>The number of sender reports seen.</summary>
    public int Reports { get; private set; }

    /// <summary>The phone's clock less the desktop's, in ms (best estimate so far), or null before any report.</summary>
    public double? OffsetMs { get { lock (_lock) return Reports > 0 ? _minOffsetMs : null; } }

    /// <summary>The desktop's local time now, or null before any report.</summary>
    public DateTime? DesktopNow => OffsetMs is { } offset ? DateTime.Now.AddMilliseconds(-offset) : null;

    /// <summary>A sender report's NTP time, arriving now.</summary>
    public void OnSenderReport(ulong ntp)
    {
        if (ntp == 0) return;
        double sentMs = ((ntp >> 32) - (double)NtpToUnixSeconds) * 1000 + (ntp & 0xFFFF_FFFF) * 1000.0 / 4294967296.0;
        double offset = UnixMs() - sentMs;
        bool first;
        lock (_lock)
        {
            first = Reports == 0;
            Reports++;
            _lastOffsetMs = offset;
            if (offset < _minOffsetMs) _minOffsetMs = offset;
        }
        if (first) AppLog.Write($"video: the desktop's clock is {Describe()}");
    }

    /// <summary>How the clocks differ, for the log.</summary>
    public string Describe()
    {
        lock (_lock)
        {
            if (Reports == 0) return "not known yet (no RTCP sender report)";
            double d = _minOffsetMs;
            return $"{Math.Abs(d):0} ms {(d >= 0 ? "behind" : "ahead of")} the phone's ({Reports} reports, the last {_lastOffsetMs - _minOffsetMs:0} ms more)";
        }
    }

    /// <summary>Now, in ms since 1970, as the page's <c>performance.timeOrigin + performance.now()</c> has it.</summary>
    public static double UnixMs() => (DateTime.UtcNow - DateTime.UnixEpoch).TotalMilliseconds;
}
