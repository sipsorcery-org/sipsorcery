using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SIPSorcery.Softphone;

/// <summary>
/// One end's half of the path a test call took: ICE's nominated pair at our end (its local
/// candidate), or a plain RTP call's direct path with no ICE. <see cref="Kind"/> is direct (host,
/// server reflexive or peer reflexive), relay, or plain (no ICE).
/// </summary>
public sealed record PathHalf(string Kind, string? Candidate = null, string? Protocol = null, string? Relay = null, int Ip = 4, string? RelayHost = null)
{
    public static readonly PathHalf Plain = new("plain");

    /// <summary>"relay (Cloudflare), over TCP", "direct, IPv6", "direct (no ICE)".</summary>
    public string Describe()
    {
        if (Kind == "plain") return "direct (plain RTP, no ICE)";
        var how = Kind == "relay"
            ? $"relay{(string.IsNullOrEmpty(RelayHost) ? "" : $" ({RelayHost})")}{(Relay is "tcp" or "tls" ? $", over {Relay.ToUpperInvariant()}" : "")}"
            : Candidate is "srflx" or "prflx" ? "direct, through a NAT" : "direct";
        return Ip == 6 ? $"{how}, IPv6" : how;
    }
}

/// <summary>What an end allows a test to use: the ramp's top (kbit/s, the load alone), a byte budget
/// per direction, and whether it's on a metered network (which makes the test light at both ends).</summary>
public sealed record PathCaps(int CeilingKbps, int BudgetKB, bool Metered)
{
    public static PathCaps For(bool metered) => metered
        ? new(PathTest.LightCeilingKbps, PathTest.LightBudgetKB, true)
        : new(PathTest.DefaultCeilingKbps, PathTest.DefaultBudgetKB, false);
}

/// <summary>A round trip's spread: the least, the median, the 95th percentile and the worst, in ms.</summary>
public sealed record RttStats(double MinMs, double MedianMs, double P95Ms, double MaxMs, int Samples)
{
    public static RttStats? Of(IEnumerable<double> ms)
    {
        var s = ms.OrderBy(x => x).ToList();
        if (s.Count == 0) return null;
        return new(Math.Round(s[0], 1), Math.Round(Pct(s, 0.5), 1), Math.Round(Pct(s, 0.95), 1), Math.Round(s[^1], 1), s.Count);
    }

    /// <summary>A sorted list's percentile (nearest rank).</summary>
    internal static double Pct(IReadOnlyList<double> sorted, double p) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
}

/// <summary>A 100 ms window of one direction, for the charts: what went, what arrived, the standing queue and the loss.</summary>
public sealed record PathWindow(uint N, int SentKbps, int RxKbps, double QueueMs, double LossPct, string Mode);

/// <summary>
/// What the sending end of a direction knows: how its ramp went and what it found, from the far
/// end's feedback, its own round trips, and the TURN TCP drops at its end.
/// </summary>
public sealed class PathSenderView
{
    /// <summary>
    /// carries (a hold passed), less-than (neither hold did), first-step (even the first step
    /// overloaded the path), overloaded (the heartbeats and the audio alone queued: no ramp),
    /// nothing-back (no feedback came back), budget (the byte budget ran out), timed-out (the
    /// direction's time ran out, its feedback slow: at least the last clean step), stopped (the test
    /// was stopped mid-ramp: at least the last clean step), not-run.
    /// </summary>
    public string Outcome { get; set; } = "not-run";
    /// <summary>What the passing hold delivered, everything from this end (load, heartbeats, audio), kbit/s.</summary>
    public int CarriesKbps { get; set; }
    /// <summary>The passing hold's load alone (the rate it was sent at), kbit/s.</summary>
    public int CarriesLoadKbps { get; set; }
    /// <summary>Why the ramp stopped: delay, deep-delay, loss, no-feedback, ceiling, budget.</summary>
    public string? StopReason { get; set; }
    /// <summary>The ramp's rate (load) when it stopped, and the last step that was clean.</summary>
    public int StopKbps { get; set; }
    public int LastCleanKbps { get; set; }
    /// <summary>The standing queue when it stopped, ms: the queue's depth in time.</summary>
    public double StopQueueMs { get; set; }
    /// <summary>How long the queue took to drain after the ramp stopped, ms; whether it hadn't by 3 s.</summary>
    public int DrainMs { get; set; }
    public bool DrainOver { get; set; }
    /// <summary>The most delivered over any 500 ms of the ramp, from the feedback: everything, and the load alone.</summary>
    public int PeakKbps { get; set; }
    public int PeakLoadKbps { get; set; }
    /// <summary>What got through while only the heartbeats and the audio went (the hello).</summary>
    public int RestKbps { get; set; }
    public RttStats? RttRest { get; set; }
    public double? RttHoldMs { get; set; }
    /// <summary>The worst round trip during the ramp and the drain: what a call sees with the queue full.</summary>
    public double? RttPeakMs { get; set; }
    public long TcpDropPackets { get; set; }
    public long TcpDropBytes { get; set; }
    /// <summary>The ramp waited for feedback at least once: the other direction is slow to carry it.</summary>
    public bool FeedbackLate { get; set; }
    /// <summary>Both ways at once: the rate this end sent at, and what the far end's feedback said of it.</summary>
    public int? BothKbps { get; set; }
    public double? BothQueueMs { get; set; }
    public double? BothLossPct { get; set; }
    public List<PathWindow> Windows { get; set; } = [];
}

/// <summary>What the receiving end of a direction measured of what arrived.</summary>
public sealed class PathReceiverView
{
    /// <summary>The highest receive rate over any 500 ms while they ramped (everything from them).</summary>
    public int PeakKbps { get; set; }
    /// <summary>The deepest standing queue while they ramped and drained, ms.</summary>
    public double MaxQueueMs { get; set; }
    public long Received { get; set; }
    public long Lost { get; set; }
    public double LossPct { get; set; }
    public double LossRestPct { get; set; }
    public double? LossHoldPct { get; set; }
    /// <summary>Losses came in runs, not one at a time.</summary>
    public bool LossBursty { get; set; }
    public long Reordered { get; set; }
    public long ReorderMax { get; set; }
    public long Duplicates { get; set; }
    /// <summary>RFC 3550 interarrival jitter on the heartbeats (small, evenly spaced: what audio sees), at rest and during their hold.</summary>
    public double JitterRestMs { get; set; }
    public double? JitterHoldMs { get; set; }
    /// <summary>The same on the call's own audio, over the whole test.</summary>
    public double? AudioJitterMs { get; set; }
    /// <summary>How much later the call's audio arrived while their load ran: during the hold (median) and at the worst.</summary>
    public double? AudioAddedHoldMs { get; set; }
    public double? AudioAddedPeakMs { get; set; }
    /// <summary>The call's audio from them, at rest, kbit/s (with the estimated headers).</summary>
    public int AudioKbps { get; set; }
    public double? BothQueueMs { get; set; }
    public double? BothLossPct { get; set; }
    public List<PathWindow> Windows { get; set; } = [];
}

/// <summary>One end's results, sent to the other in an INFO (<see cref="PathProbe.InfoPackage"/>).</summary>
public sealed class PathReport
{
    public int V { get; set; } = 1;
    public uint TestId { get; set; }
    public string Role { get; set; } = "caller";
    public PathHalf Path { get; set; } = PathHalf.Plain;
    public PathCaps Caps { get; set; } = PathCaps.For(false);
    public bool Light { get; set; }
    /// <summary>This end's direction out, as it sent it; and its direction in, as it received it.</summary>
    public PathSenderView Sent { get; set; } = new();
    public PathReceiverView Received { get; set; } = new();
    /// <summary>Why the test stopped early, in words, or null.</summary>
    public string? Aborted { get; set; }
    public long DurationMs { get; set; }

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly JsonSerializerOptions Wire = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        // Nulls, zeros and falses read back as they were: no field starts out as anything else but V, which is never 0.
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault,
    };
    /// <summary>The whole report, windows and all: for this end's diagnostics.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    /// <summary>
    /// The report as the INFO carries it: without the 100 ms windows (they stay in this end's
    /// diagnostics; the other end's summary doesn't use them) and without empty fields, so it's
    /// small enough for SIP over UDP. All of it came to 30 KB, which a real network won't carry
    /// as one datagram.
    /// </summary>
    public string ToWireJson()
    {
        var node = JsonSerializer.SerializeToNode(this, Wire)!.AsObject();
        (node["sent"] as System.Text.Json.Nodes.JsonObject)?.Remove("windows");
        (node["received"] as System.Text.Json.Nodes.JsonObject)?.Remove("windows");
        return node.ToJsonString();
    }
    public static PathReport? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<PathReport>(json, Json); }
        catch { return null; }
    }
}

/// <summary>
/// A test's result, the two ends' reports put together: the two directions as columns, as Call
/// quality's ↑ Sent and ↓ Received are, so there's no "you" and "them" to work out.
/// </summary>
public sealed class PathSummary
{
    public sealed class Direction
    {
        public string Carries { get; set; } = "";
        public string Peak { get; set; } = "";
        public string Queue { get; set; } = "";
        public string RoundTrip { get; set; } = "";
        public string Lost { get; set; } = "";
        public string Jitter { get; set; } = "";
        public string GoodFor { get; set; } = "";
        /// <summary>For a later call: what it carried (kbit/s, everything), the audio's share, and whether it was only a "less than".</summary>
        public int CarriesKbps { get; set; }
        public int AudioKbps { get; set; }
        public bool LessThan { get; set; }
        public bool VideoOk { get; set; }
    }

    public string Them { get; set; } = "";
    public long At { get; set; }
    public int Seconds { get; set; }
    public string Path { get; set; } = "";
    /// <summary>↑ you → them, ↓ them → you.</summary>
    public Direction Up { get; set; } = new();
    public Direction Down { get; set; } = new();
    public string Verdict { get; set; } = "";
    public string? Aborted { get; set; }
    /// <summary>One line: "↑ 1.2 Mbit/s ↓ 90 kbit/s · relay (TCP)", for the history and People.</summary>
    public string Short { get; set; } = "";
    /// <summary>The card as text, for Copy summary and the log.</summary>
    public string Text { get; set; } = "";
    public bool Light { get; set; }

    /// <summary>"1.2 Mbit/s", "90 kbit/s".</summary>
    public static string Rate(int kbps) => kbps >= 1000
        ? $"{(kbps / 1000.0).ToString(kbps >= 10000 ? "0" : "0.0", CultureInfo.InvariantCulture)} Mbit/s"
        : $"{kbps} kbit/s";

    private static string Ms(double ms) => ms >= 1000
        ? $"{(ms / 1000).ToString("0.0", CultureInfo.InvariantCulture)} s"
        : $"{Math.Round(ms):0} ms";

    private static string Pct(double p) => p < 0.05 ? "0%" : p < 10 ? $"{p.ToString("0.0", CultureInfo.InvariantCulture)}%" : $"{Math.Round(p):0}%";

    /// <summary>Video's steps, as VideoRate has them, counting the rate beyond the audio.</summary>
    public static string GoodFor(int beyondAudioKbps, bool noAudio) =>
        noAudio ? "not even audio" : beyondAudioKbps >= 900 ? "HD video (720p)" : beyondAudioKbps >= 300 ? "video (360p)"
        : beyondAudioKbps >= 100 ? "small video" : "audio only";

    /// <summary>Puts our report and theirs together. <paramref name="them"/> is their name, as the call shows it.</summary>
    public static PathSummary Combine(PathReport ours, PathReport? theirs, string them, DateTime started)
    {
        var s = new PathSummary
        {
            Them = them,
            At = new DateTimeOffset(started).ToUnixTimeMilliseconds(),
            Seconds = (int)Math.Round(Math.Max(ours.DurationMs, theirs?.DurationMs ?? 0) / 1000.0),
            Aborted = ours.Aborted ?? theirs?.Aborted,
            Light = ours.Light || theirs?.Light == true,
        };
        s.Path = $"your end {ours.Path.Describe()}" + (theirs != null ? $" · {them}'s {theirs.Path.Describe()}" : "");
        s.Up = Describe(ours.Sent, theirs?.Received);
        s.Down = theirs != null ? Describe(theirs.Sent, ours.Received) : Describe(null, ours.Received);
        // Round trips are each sender's: the up column has ours, the down column theirs.
        bool both = s.Up.VideoOk && s.Down.VideoOk;
        s.Verdict = s.Aborted != null ? $"The test stopped early: {s.Aborted}."
            : both ? $"Video both ways: yes.{(BothWaysNote(ours, theirs) is { } note ? $" {note}" : "")}"
            : VerdictOneWay(s, them);
        s.Short = $"↑ {(s.Up.CarriesKbps > 0 ? (s.Up.LessThan ? "< " : "") + Rate(s.Up.CarriesKbps) : "?")} ↓ {(s.Down.CarriesKbps > 0 ? (s.Down.LessThan ? "< " : "") + Rate(s.Down.CarriesKbps) : "?")} · {ShortPath(ours.Path, theirs?.Path)}";
        s.Text = TextOf(s);
        return s;
    }

    private static string? BothWaysNote(PathReport ours, PathReport? theirs)
    {
        var q = new[] { ours.Received.BothQueueMs, theirs?.Received.BothQueueMs }.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        if (q.Count == 0) return null;
        return q.Max() > 150 ? "Both at once, the queue grew: video may stall when both send it." : "Both at once at 70%, it held.";
    }

    private static string VerdictOneWay(PathSummary s, string them)
    {
        string Up() => s.Up.VideoOk ? $"You can send {them} video at up to {Rate(s.Up.CarriesKbps - s.Up.AudioKbps)}" : $"{them} can hear you, but your video won't get through well";
        string Down() => s.Down.GoodFor == "not even audio" ? $"{them}'s side can't carry even their voice right now"
            : s.Down.VideoOk ? $"{them} can send you video" : $"{them}'s side carries their voice, not video";
        return $"Video both ways: no. {Up()}; {Down()}.";
    }

    private static string ShortPath(PathHalf ours, PathHalf? theirs)
    {
        var relay = ours.Kind == "relay" ? ours : theirs?.Kind == "relay" ? theirs : null;
        if (ours.Kind == "plain") return "direct";
        return relay != null ? $"relay ({(relay.Relay is "tcp" or "tls" ? relay.Relay.ToUpperInvariant() : "UDP")})" : "direct";
    }

    private static Direction Describe(PathSenderView? tx, PathReceiverView? rx)
    {
        var d = new Direction();
        if (tx == null && rx == null) return d;
        d.AudioKbps = rx?.AudioKbps ?? 0;
        // The receiver's peak is by arrival, every packet; the sender's (from feedback) stands in for a far end that sent none.
        int peak = rx is { PeakKbps: > 0 } ? rx.PeakKbps : tx?.PeakKbps ?? 0;
        bool noAudio = tx?.Outcome == "overloaded" || (rx?.AudioAddedPeakMs ?? 0) > 400 && tx?.Outcome is "first-step";
        switch (tx?.Outcome)
        {
            case "carries":
                d.CarriesKbps = tx.CarriesKbps;
                d.Carries = Rate(tx.CarriesKbps);
                break;
            case "less-than":
                d.CarriesKbps = tx.CarriesKbps;
                d.LessThan = true;
                d.Carries = $"less than {Rate(tx.CarriesKbps)}";
                break;
            case "first-step":
                d.CarriesKbps = Math.Max(peak, 1);
                d.LessThan = true;
                // What got through counts the audio and heartbeats too, so it can be more than the first step's load.
                d.Carries = $"about {Rate(peak)}: it queued at the first step ({Rate(PathTest.RampKbps[0])})";
                break;
            case "overloaded":
                d.CarriesKbps = Math.Max(tx.RestKbps, 1);
                d.LessThan = true;
                d.Carries = $"less than the call's audio: about {Rate(tx.RestKbps)} got through";
                break;
            case "budget":
                d.CarriesKbps = tx.CarriesKbps;
                d.Carries = $"at least {Rate(tx.CarriesKbps)} (the test's data budget ran out)";
                break;
            case "timed-out":
                d.CarriesKbps = tx.CarriesKbps;
                d.Carries = tx.CarriesKbps > 0 ? $"at least {Rate(tx.CarriesKbps)}: the feedback came back too slowly to go further"
                    : "unknown: the feedback came back too slowly";
                break;
            case "stopped":
                d.CarriesKbps = tx.CarriesKbps;
                d.Carries = tx.CarriesKbps > 0 ? $"at least {Rate(tx.CarriesKbps)}: the test stopped before it found the limit"
                    : "unknown: the test stopped first";
                break;
            case "nothing-back":
                d.Carries = "unknown: nothing came back";
                break;
            default:
                d.Carries = "not tested";
                break;
        }
        d.Peak = peak > 0 ? Rate(peak) : "–";
        if (tx != null)
        {
            if (tx.Outcome == "overloaded") d.Queue = "builds with the audio alone";
            else if (tx.StopReason is "delay" or "deep-delay" || (rx?.MaxQueueMs ?? 0) > 150)
            {
                var depth = Math.Max(rx?.MaxQueueMs ?? 0, tx.StopQueueMs);
                d.Queue = $"builds above {Rate(tx.StopKbps)}, to {Ms(depth)}{(tx.DrainOver ? ", slow to drain" : "")}";
            }
            else if (tx.StopReason == "loss") d.Queue = $"none: loses packets above {Rate(tx.StopKbps)}";
            else if (tx.StopReason == "ceiling") d.Queue = "none, up to the test's top rate";
            else d.Queue = "none seen";
        }
        if (tx?.RttRest is { } r)
        {
            var parts = new List<string> { $"{Ms(r.MinMs)} at rest (95%: {Ms(r.P95Ms)})" };
            if (tx.RttHoldMs is { } h) parts.Add($"{Ms(h)} loaded");
            if (tx.RttPeakMs is { } p && p > (tx.RttHoldMs ?? r.P95Ms) * 1.5) parts.Add($"{Ms(p)} at the peak");
            d.RoundTrip = string.Join(" · ", parts);
        }
        else d.RoundTrip = "–";
        if (rx != null)
        {
            double loss = rx.LossHoldPct ?? rx.LossPct;
            d.Lost = $"{Pct(loss)}{(rx.Lost > 2 && rx.LossBursty ? ", in bursts" : "")}" +
                     (tx is { TcpDropPackets: > 0 } ? $" ({tx.TcpDropPackets} dropped in the TCP relay queue)" : "");
            d.Jitter = Ms(rx.JitterHoldMs ?? rx.JitterRestMs);
            if (rx.AudioAddedPeakMs is { } added && added >= 50) d.Jitter += $" · audio up to {Ms(added)} late under load";
        }
        int beyond = d.CarriesKbps - d.AudioKbps;
        d.GoodFor = d.CarriesKbps == 0 && tx?.Outcome is not ("overloaded") ? "–" : GoodFor(beyond, noAudio);
        d.VideoOk = !d.LessThan && beyond >= 300 && d.GoodFor is not ("–" or "audio only" or "not even audio");
        return d;
    }

    private static string TextOf(PathSummary s)
    {
        var at = DateTimeOffset.FromUnixTimeMilliseconds(s.At).LocalDateTime;
        var b = new StringBuilder();
        b.AppendLine($"Connection to {s.Them} · {at.ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture)} · {s.Seconds} s{(s.Light ? " · light (metered network)" : "")}");
        b.AppendLine($"Path: {s.Path}");
        b.AppendLine();
        string upHead = $"↑ You → {s.Them}", downHead = $"↓ {s.Them} → you";
        int w = Math.Max(24, new[] { upHead, s.Up.Carries, s.Up.Peak, s.Up.Queue, s.Up.Lost, s.Up.Jitter, s.Up.GoodFor }.Max(x => x.Length) + 2);
        void Row(string label, string up, string down) => b.AppendLine($"{label,-15}{up.PadRight(w)}{down}".TrimEnd());
        Row("", upHead, downHead);
        Row("Carries", s.Up.Carries, s.Down.Carries);
        Row("Peak delivered", s.Up.Peak, s.Down.Peak);
        Row("Queue", s.Up.Queue, s.Down.Queue);
        Row("Lost", s.Up.Lost, s.Down.Lost);
        Row("Jitter", s.Up.Jitter, s.Down.Jitter);
        Row("Good for", s.Up.GoodFor, s.Down.GoodFor);
        b.AppendLine($"Round trip ↑   {s.Up.RoundTrip}");
        b.AppendLine($"Round trip ↓   {s.Down.RoundTrip}");
        b.AppendLine();
        b.AppendLine(s.Verdict);
        return b.ToString().TrimEnd();
    }
}
