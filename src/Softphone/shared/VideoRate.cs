namespace SIPSorcery.Softphone;

/// <summary>
/// How much video to send, from the far end's RTCP receiver reports (RFC 3550 6.4.1), for an app
/// that encodes its own (the iPhone's: <c>ios/NativeSend.cs</c>). Each report says what share of our
/// packets went missing since the one before, and echoes our last sender report, which gives the
/// round trip. An uplink that can't take what we send shows both: packets queue, so the round trip
/// grows (a mobile network's queue can hold seconds), and then they drop. Either way the sound,
/// which shares the uplink, arrives late or not at all.
/// <list type="bullet">
/// <item>It starts at <see cref="StartKbps"/>, as libwebrtc does, not the most: the first report
/// comes two or three seconds in, and on a slow uplink everything sent before it queues in front
/// of the sound.</item>
/// <item>Over 10% lost: down to a little under what got through (what was sent, less what was
/// lost), so one report is enough however far over it was. Lost to their report on our sound (the
/// same uplink, small packets): down by half the share lost.</item>
/// <item>Packets queueing: the round trip well over the best of the last minute, or up on the last
/// one by more than <see cref="RisingBy"/>: down 15% (with a second's queue, to the bottom, below).
/// The best can be no good, measured with a queue already there: so it's taken as no more than
/// <see cref="BestAtMost"/>, which no path's own round trip comes near (a satellite link's is about
/// 600 ms). An iPhone on 5G, relaying over TCP, measured 15.9 s from its very first report
/// (13 December 2026); as the best, that hid the queue, and the rate went up.</item>
/// <item>Under 2% lost and the round trip near its best, with the encoder using most of what it's
/// given: up 25%, or 10% within half a minute of coming down, at most every 4 s. Only once there's
/// a round trip to go by (or after 15 s, from a far end whose reports never give one). In between
/// it holds.</item>
/// <item>The picture's size and frame rate follow the rate (<see cref="Steps"/>), as other WebRTC
/// senders do: at 200 kbit/s a smaller picture at 15 frames a second looks better than a blocky
/// 720p one.</item>
/// <item>The sound losing a third of its packets, or a second's queue: video goes to the bottom
/// at once, whatever it was at; the call is its sound.</item>
/// <item>At the bottom and still losing, two reports running (or one, that bad): video pauses, so
/// the sound has the uplink, for 10 s, then tries again at the bottom. Losing again within a
/// minute of that pauses it again at once, for twice as long each time, up to a minute.</item>
/// </list>
/// Thread-safe: reports come on the RTCP thread, <see cref="Poll"/> and <see cref="Current"/> on the
/// camera's. Times are the caller's clock, so it can be tried with simulated ones.
/// </summary>
public sealed class VideoRate
{
    public const int StartKbps = 300, MinKbps = 100, MaxKbps = 1500;

    private const double LossyAbove = 0.10, CleanBelow = 0.02, SoundLostBadly = 0.30;
    private static readonly TimeSpan DecreaseGap = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan IncreaseGap = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RttWindow = TimeSpan.FromSeconds(60), BestAtMost = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan QueueFloor = TimeSpan.FromMilliseconds(150), ClearBelow = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan RisingBy = TimeSpan.FromMilliseconds(150), NearLastDecrease = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NoRttWait = TimeSpan.FromSeconds(15), BadlyLate = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan JustBack = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan FirstPause = TimeSpan.FromSeconds(10), LongestPause = TimeSpan.FromSeconds(60);

    /// <summary>What to send: the encoder's average rate, the share of the camera's width and height, frames a second, or nothing.</summary>
    public readonly record struct Setting(int Kbps, double Scale, int Fps, bool Paused);

    /// <summary>
    /// The picture for a rate, biggest first: the first whose rate the target reaches. Down a step
    /// at once; up only with 20% to spare, so it doesn't go back and forth (each change of size is
    /// a new encoder and a keyframe).
    /// </summary>
    private static readonly (int Kbps, double Scale, int Fps)[] Steps =
    [
        (900, 1.0, 30),     // 720x1280 from the iPhone's camera
        (450, 0.75, 30),    // 540x960
        (300, 0.5, 30),     // 360x640
        (200, 0.5, 15),
        (0, 0.25, 15),      // 180x320
    ];

    private readonly object _lock = new();
    private readonly Queue<(TimeSpan At, TimeSpan Rtt)> _rtts = new();
    private int _kbps = StartKbps, _step, _badAtBottom;
    private bool _paused;
    private TimeSpan _pausedUntil, _pauseLength = FirstPause;
    private TimeSpan? _lastDecrease, _lastChange, _firstReport, _resumed;
    private (TimeSpan At, TimeSpan Rtt)? _lastRtt;

    public VideoRate() => _step = Pick(StartKbps, Steps.Length - 1);

    public Setting Current
    {
        get { lock (_lock) return new(_kbps, Steps[_step].Scale, Steps[_step].Fps, _paused); }
    }

    /// <summary>
    /// A block of their report about one of our streams.
    /// </summary>
    /// <param name="video">It's about our video; otherwise our sound.</param>
    /// <param name="lost">Their fraction lost since their last report, 0 to 1.</param>
    /// <param name="rtt">The round trip, if it echoed a sender report of ours.</param>
    /// <param name="sentKbps">What the encoder has made over the last few seconds.</param>
    /// <param name="now">The caller's clock.</param>
    /// <returns>What changed and why, for the log; null if nothing did.</returns>
    public string? OnReport(bool video, double lost, TimeSpan? rtt, double sentKbps, TimeSpan now)
    {
        lock (_lock)
        {
            _firstReport ??= now;
            TimeSpan? queue = null;
            bool rising = false;
            if (rtt is { } r)
            {
                // Their reports on our sound and our video both come back through the same queue.
                rising = _lastRtt is { } last && now - last.At < TimeSpan.FromSeconds(10) && r - last.Rtt > RisingBy;
                _lastRtt = (now, r);
                _rtts.Enqueue((now, r));
                while (_rtts.Peek().At < now - RttWindow) _rtts.Dequeue();
                queue = r - Base();
            }
            // Paused, their reports on our video cover nothing; we try again on the clock (Poll).
            if (_paused) return null;

            var best = Base();
            bool lossy = lost > LossyAbove;
            bool queued = queue > Max(QueueFloor, best / 2) || rising;
            bool clear = _lastRtt == null ? now - _firstReport >= NoRttWait : queue < Max(ClearBelow, best / 4) && !rising;
            string why = $"their report on our {(video ? "video" : "sound")}: {lost * 100:0}% lost" +
                (rtt is { } rt ? $", round trip {rt.TotalMilliseconds:0} ms ({queue!.Value.TotalMilliseconds:0} of it queued{(rising ? ", rising" : "")})" : "");

            if (lossy || queued)
            {
                if (_lastDecrease is { } d && now - d < DecreaseGap) return null;
                bool badly = !video && lost > SoundLostBadly || queue > BadlyLate;
                if (_kbps <= MinKbps)
                {
                    bool again = _resumed is { } back && now - back < JustBack;
                    if (!badly && !again && ++_badAtBottom < 2) return null;
                    _pauseLength = !again ? FirstPause : _pauseLength * 2 > LongestPause ? LongestPause : _pauseLength * 2;
                    _paused = true;
                    _pausedUntil = now + _pauseLength;
                    _badAtBottom = 0;
                    _lastDecrease = _lastChange = now;
                    return $"{why}: video paused for {_pauseLength.TotalSeconds:0} s, already at {MinKbps} kbit/s";
                }
                if (badly) return Set(MinKbps, now, decrease: true, why);
                double to = _kbps;
                if (lossy) to = video && sentKbps > 0 ? Math.Min(_kbps * (1 - lost / 2), 0.9 * sentKbps * (1 - lost)) : _kbps * (1 - lost / 2);
                if (queued) to = Math.Min(to, _kbps * 0.85);
                return Set((int)to, now, decrease: true, why);
            }

            _badAtBottom = 0;
            if (!video || lost >= CleanBelow) return null;
            if (!clear || _kbps >= MaxKbps || _lastChange is { } c && now - c < IncreaseGap) return null;
            // Not using what it has (a still picture): nothing says more would get through.
            if (sentKbps < _kbps / 2.0) return null;
            double by = _lastDecrease is { } down && now - down < NearLastDecrease ? 1.1 : 1.25;
            return Set((int)Math.Ceiling(_kbps * by), now, decrease: false, why);
        }
    }

    /// <summary>On the camera's clock: a pause that's over starts the video again, at the bottom.</summary>
    /// <returns>What changed, for the log; null if nothing did.</returns>
    public string? Poll(TimeSpan now)
    {
        lock (_lock)
        {
            if (!_paused || now < _pausedUntil) return null;
            _paused = false;
            _kbps = MinKbps;
            _step = Pick(_kbps, _step);
            _badAtBottom = 0;
            _lastDecrease = _lastChange = _resumed = now;
            return $"video on again at {MinKbps} kbit/s, to see whether it gets through now";
        }
    }

    private string? Set(int kbps, TimeSpan now, bool decrease, string why)
    {
        kbps = Math.Clamp(kbps, MinKbps, MaxKbps);
        if (kbps == _kbps) return null;
        int from = _kbps;
        _kbps = kbps;
        _step = Pick(kbps, _step);
        _lastChange = now;
        if (decrease) _lastDecrease = now;
        return $"{why}: {from} → {kbps} kbit/s";
    }

    // The round trip without a queue: the best of the last minute, but no more than BestAtMost.
    private TimeSpan Base()
    {
        var best = TimeSpan.MaxValue;
        foreach (var (_, rtt) in _rtts) if (rtt < best) best = rtt;
        return best == TimeSpan.MaxValue ? TimeSpan.Zero : best < BestAtMost ? best : BestAtMost;
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>The step for a rate, from the one we're on: down at once, up with 20% to spare.</summary>
    private static int Pick(int kbps, int current)
    {
        int fits = Array.FindIndex(Steps, s => kbps >= s.Kbps);
        if (fits >= current) return fits;
        int spare = Array.FindIndex(Steps, s => kbps >= s.Kbps * 1.2);
        return Math.Min(current, spare);
    }
}
