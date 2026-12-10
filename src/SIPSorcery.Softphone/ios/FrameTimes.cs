namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// What's measured the same way for both ways of doing video (phase 2, PLAN.md section 7): their
/// frames arriving from the desktop (whole, as SIPSorcery hands them over), each one's time from
/// arriving to being shown, and the audio's time from arriving to being heard, so the two can be
/// compared for lip sync. Shown frames are matched to their arrival by RTP timestamp.
/// </summary>
/// <remarks>
/// Lip sync here is the phone's part of it: how much later a frame is shown than the sound that
/// arrived with it is heard. The desktop sends the two about together (its page captures and
/// encodes both), so this is most of the difference the far end would see. Thread-safe: frames
/// arrive on SIPSorcery's threads, the page's reports on the main thread.
/// </remarks>
public sealed class FrameTimes
{
    private const int Ring = 512;
    private const int MaxCallSamples = 200_000;

    private readonly object _lock = new();
    private readonly uint[] _ts = new uint[Ring];
    private readonly double[] _at = new double[Ring];
    private int _next, _filled;
    private Window _window = new(), _call = new();

    /// <summary>A frame of theirs arrived whole, now.</summary>
    public void Arrived(uint rtpTimestamp)
    {
        double now = DesktopClock.UnixMs();
        lock (_lock)
        {
            _ts[_next] = rtpTimestamp;
            _at[_next] = now;
            _next = (_next + 1) % Ring;
            if (_filled < Ring) _filled++;
            _window.Arrived++;
            _call.Arrived++;
        }
    }

    /// <summary>When the frame with this RTP timestamp arrived (ms since 1970), or null if it's not one seen lately.</summary>
    public double? ArrivedAt(uint rtpTimestamp)
    {
        lock (_lock) return Find(rtpTimestamp);
    }

    /// <summary>
    /// A frame was shown (or will be, by the next refresh) at <paramref name="unixMs"/>; with its
    /// RTP timestamp if known, which gives its time from arriving.
    /// </summary>
    public void Shown(uint? rtpTimestamp, double unixMs)
    {
        lock (_lock)
        {
            _window.Shown++;
            _call.Shown++;
            if (rtpTimestamp is { } ts && Find(ts) is { } at)
            {
                double d = unixMs - at;
                if (d is >= 0 and < 5000) Add(d, w => w.VideoDelays);
            }
        }
    }

    /// <summary>One frame's time from arriving in the app to the next stage (the page receiving it from the relay), for the log.</summary>
    public void Hop(uint rtpTimestamp, double unixMs)
    {
        lock (_lock)
        {
            if (Find(rtpTimestamp) is { } at && unixMs - at is var d and >= -5 and < 5000) Add(d, w => w.Hops);
        }
    }

    /// <summary>The audio's time from arriving to being heard just now (the jitter buffer and the output's latency).</summary>
    public void AudioDelay(double ms)
    {
        lock (_lock) Add(ms, w => w.AudioDelays);
    }

    /// <summary>The last few seconds, for the log, and starts the next window.</summary>
    public string TakeWindow()
    {
        Window w;
        lock (_lock)
        {
            w = _window;
            _window = new Window();
        }
        return w.Describe();
    }

    /// <summary>The whole call, for the log at its end.</summary>
    public string DescribeCall()
    {
        lock (_lock) return _call.Describe();
    }

    private double? Find(uint ts)
    {
        for (int i = 1; i <= _filled; i++)
        {
            int j = (_next - i + Ring) % Ring;
            if (_ts[j] == ts) return _at[j];
        }
        return null;
    }

    private void Add(double ms, Func<Window, List<double>> list)
    {
        list(_window).Add(ms);
        var all = list(_call);
        if (all.Count < MaxCallSamples) all.Add(ms);
    }

    private sealed class Window
    {
        public readonly DateTime Start = DateTime.UtcNow;
        public long Arrived, Shown;
        public readonly List<double> VideoDelays = new(), AudioDelays = new(), Hops = new();

        public string Describe()
        {
            double secs = Math.Max(0.001, (DateTime.UtcNow - Start).TotalSeconds);
            var parts = new List<string> { $"their frames arriving {Arrived / secs:0.0} fps, shown {Shown / secs:0.0} fps" };
            if (VideoDelays.Count > 0)
                parts.Add($"arrival to shown {Median(VideoDelays):0} ms (95% within {Percentile(VideoDelays, 0.95):0})");
            if (Hops.Count > 0)
                parts.Add($"to the page {Median(Hops):0} ms");
            if (AudioDelays.Count > 0)
                parts.Add($"audio arrival to heard {Median(AudioDelays):0} ms");
            if (VideoDelays.Count > 0 && AudioDelays.Count > 0)
            {
                double lip = Median(VideoDelays) - Median(AudioDelays);
                parts.Add($"so the picture {(lip >= 0 ? "lags" : "leads")} the sound by {Math.Abs(lip):0} ms");
            }
            return string.Join(", ", parts);
        }
    }

    private static double Median(List<double> xs) => Percentile(xs, 0.5);

    private static double Percentile(List<double> xs, double p)
    {
        var sorted = xs.ToArray();
        Array.Sort(sorted);
        return sorted[Math.Clamp((int)Math.Round(p * (sorted.Length - 1)), 0, sorted.Length - 1)];
    }
}
