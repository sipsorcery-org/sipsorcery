//-----------------------------------------------------------------------------
// Filename: SdpPacketWatch.cs
//
// Description: Holds the packets of a session's streams, as the library counts
// them (MediaStream.GetCounters), against what its last offer and answer agreed
// (docs/sdp-inspector.md, 3.2): what each side is sending, and what's wrong
// with it. sdp lab looks once a second and puts what it finds in the trace, as
// observed events, which the inspector page draws on the arrows.
//
// What was agreed is the library's snapshot from the exchange, not the session
// as it is now, which has a direction set for the next offer in it.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created, for SDP inspector step 6.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Text.Json.Nodes;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp;

/// <summary>What one side's packets on a stream are doing.</summary>
internal enum SdpPacketState
{
    /// <summary>Agreed, and none yet.</summary>
    Waiting,

    /// <summary>Agreed, and on their way.</summary>
    Flowing,

    /// <summary>Agreed, and none for <see cref="SdpPacketWatch.SILENCE"/>.</summary>
    Quiet,

    /// <summary>Agreed, with nothing here to send: text that nobody's typing, or a codec with no encoder.</summary>
    Idle,

    /// <summary>There are some, and they weren't agreed or are no use.</summary>
    Wrong,
}

/// <summary>How much something the packets show matters.</summary>
internal enum SdpPacketSeverity
{
    /// <summary>It's wrong: it's against what was agreed.</summary>
    Bad,

    /// <summary>It may be nothing, and is worth a look.</summary>
    Odd,

    /// <summary>It's how it is.</summary>
    Info,
}

/// <summary>
/// Something the packets show, in the inspector page's words. The page puts the stream's name in front of the text.
/// </summary>
/// <param name="Note">The few words that go under the stream's arrow, or null for none.</param>
internal sealed record SdpPacketCheck(SdpPacketSeverity Severity, string? Note, string Text);

/// <summary>A stream of ours in an observed event.</summary>
/// <param name="In">What they send, or null if nothing's agreed and nothing's coming.</param>
/// <param name="Out">What we send, or null if nothing's agreed and nothing's going.</param>
/// <param name="Counters">The packets since the counting started, not since the exchange.</param>
internal sealed record SdpObservedStream(SDPMediaTypesEnum Kind, int Index, string? Mid, int? RemoteMLineIndex,
    SdpPacketState? In, SdpPacketState? Out, IReadOnlyList<SdpPacketCheck> Checks, RtpStreamCounters Counters);

internal sealed class SdpPacketWatch
{
    /// <summary>
    /// How long after an exchange packets can still be the last one's: sent before the far end had the answer, or on
    /// their way.
    /// </summary>
    public static readonly TimeSpan GRACE = TimeSpan.FromSeconds(3);

    /// <summary>How long without a packet is silence.</summary>
    public static readonly TimeSpan SILENCE = TimeSpan.FromSeconds(5);

    /// <summary>How often the counts are news when nothing else is.</summary>
    public static readonly TimeSpan COUNTS_INTERVAL = TimeSpan.FromSeconds(10);

    /// <summary>The formats that go with a codec, and aren't one that's chosen to send in.</summary>
    private static readonly HashSet<string> _notCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "telephone-event", "CN", "red", "ulpfec", "flexfec", "flexfec-03", "rtx",
    };

    private sealed record Sample(DateTime At, RtpStreamCounters Counters, long Unauthenticated);

    private readonly RTPSession _session;
    private readonly Func<MediaStream, bool?> _hasEncoder;
    private readonly Dictionary<MediaStream, List<Sample>> _samples = new();
    private MediaSessionSnapshot? _agreed;
    private DateTime _since;
    private bool _wasConnected;
    private string? _lastKey;
    private long _lastCount;
    private DateTime _lastNews;

    /// <param name="hasEncoder">Whether our side has media to send on a stream: false if there's no encoder for its
    /// format, and null if it has no format to send.</param>
    public SdpPacketWatch(RTPSession session, Func<MediaStream, bool?> hasEncoder)
    {
        _session = session;
        _hasEncoder = hasEncoder;

        // The first ask starts the counting.
        foreach (var stream in Streams())
        {
            stream.GetCounters();
        }
    }

    private List<MediaStream> Streams()
        => _session.AudioStreamList.Cast<MediaStream>().Concat(_session.VideoStreamList).Concat(_session.TextStreamList).ToList();

    /// <summary>Whether packets can go both ways on a stream: it's connected, and has any keys it needs.</summary>
    public static bool IsUp(RTPSession session, MediaStreamSnapshot stream)
        => !session.IsClosed && stream.Security != MediaStreamSecurity.WaitingForKeys && stream.Destination != null &&
            (session is RTCPeerConnection pc ? pc.connectionState == RTCPeerConnectionState.connected
                : session.IsAudioStarted || session.IsVideoStarted || session.IsTextStarted);

    /// <summary>An answer has been set: its snapshot is what the packets are held against from now on.</summary>
    public void Agreed(MediaSessionSnapshot snapshot, DateTime now)
    {
        _agreed = snapshot;
        _since = now;
        _samples.Clear();
        _lastKey = null;
    }

    /// <summary>An offer has been set, by either side: nothing's agreed until its answer is.</summary>
    public void Offered() => _agreed = null;

    /// <summary>
    /// What the packets show now, stream by stream: null where there's nothing to go by. That's before there's an
    /// answer, with no media agreed, and once the connection's lost, when no packets says nothing about the SDP.
    /// </summary>
    /// <param name="report">A browser's own view of the session, if it's the far end, from its last report.</param>
    /// <param name="reportedAt">When that report came.</param>
    public IReadOnlyList<SdpObservedStream>? Look(DateTime now, JsonObject? report = null, DateTime reportedAt = default)
    {
        // Every stream's asked, so the counting starts on one that's been added before it has any packets.
        var counted = Streams().ToDictionary(x => x, x => x.GetCounters());

        if (_agreed is not MediaSessionSnapshot agreed || _session.IsClosed)
        {
            return null;
        }

        if (_session is RTCPeerConnection pc)
        {
            var isConnected = pc.connectionState == RTCPeerConnectionState.connected;

            if (_wasConnected && !isConnected)
            {
                _samples.Clear();
                return null;
            }

            _wasConnected |= isConnected;
        }

        var live = _session.GetMediaSnapshot();
        var observed = new List<SdpObservedStream>();

        foreach (var (stream, counters) in counted)
        {
            var was = agreed.Streams.FirstOrDefault(x => x.Kind == stream.MediaType && x.Index == stream.Index);
            var isNow = live.Streams.FirstOrDefault(x => x.Kind == stream.MediaType && x.Index == stream.Index);

            if (was != null && isNow != null)
            {
                observed.Add(LookAt(stream, was, isNow, counters, now, report != null && reportedAt >= _since + GRACE ? report : null));
            }
        }

        return observed.Any(x => x.In != null || x.Out != null) ? observed : null;
    }

    /// <summary>
    /// Whether what a look found is worth a line in the trace: something's changed other than the counts, or they
    /// have and it's been a while.
    /// </summary>
    public bool IsNews(IReadOnlyList<SdpObservedStream> observed, DateTime now)
    {
        var key = string.Join("\n", observed.Select(x => string.Join("|", x.Kind, x.Index, x.In, x.Out, string.Join(";", x.Checks.Select(c => c.Text)),
            string.Join(",", x.Counters.PacketsInByPayloadType.Keys.Order()), string.Join(",", x.Counters.PacketsOutByPayloadType.Keys.Order()),
            string.Join(",", x.Counters.ExtensionIdsIn.Keys.Order()), string.Join(",", x.Counters.ExtensionIdsOut.Keys.Order()),
            string.Join(",", x.Counters.SsrcsIn))));
        var count = observed.Sum(x => x.Counters.PacketsIn + x.Counters.PacketsOut + x.Counters.UndecryptedWithKeys + x.Counters.UndecryptedWithoutKeys);

        if (key == _lastKey && (count == _lastCount || now - _lastNews < COUNTS_INTERVAL))
        {
            return false;
        }

        _lastKey = key;
        _lastCount = count;
        _lastNews = now;
        return true;
    }

    // ---- A stream ----

    private SdpObservedStream LookAt(MediaStream stream, MediaStreamSnapshot agreed, MediaStreamSnapshot live, RtpStreamCounters counters, DateTime now, JsonObject? report)
    {
        bool takes = !agreed.IsRejected && Sends(agreed.RemoteStatus) && Takes(agreed.LocalStatus);
        bool sends = !agreed.IsRejected && Sends(agreed.LocalStatus) && Takes(agreed.RemoteStatus);
        var checks = new List<SdpPacketCheck>();
        SdpPacketState? incoming = takes ? SdpPacketState.Waiting : null, outgoing = sends ? SdpPacketState.Waiting : null;

        if (IsUp(_session, live))
        {
            var samples = _samples.TryGetValue(stream, out var kept) ? kept : _samples[stream] = new List<Sample>();
            samples.Add(new Sample(now, counters, stream.SrtpErrors.Authentication));

            // The packets of the last few seconds are what's gone by since the newest sample that's older than that.
            while (samples.Count > 1 && samples[1].At <= now - SILENCE)
            {
                samples.RemoveAt(0);
            }

            var window = new Window(samples[0], samples[^1], IsSilence: samples[0].At <= now - SILENCE);
            // And what's against the agreement only counts when it can't be left over from the last one.
            var settled = samples.FirstOrDefault(x => x.At >= _since + GRACE) is Sample first ? new Window(first, samples[^1], false) : null;

            incoming = Incoming(stream, agreed, live, takes, window, settled, checks);
            outgoing = Outgoing(stream, agreed, live, sends, window, settled, checks);
        }

        if (report != null)
        {
            checks.AddRange(SdpBrowserView.Check(report, agreed, takes, sends, isPayloadTypeChecked: incoming == SdpPacketState.Wrong));
        }

        return new SdpObservedStream(agreed.Kind, agreed.Index, agreed.Mid, agreed.RemoteMLineIndex, incoming, outgoing,
            checks.OrderBy(x => x.Severity).ToList(), counters);
    }

    private static SdpPacketState? Incoming(MediaStream stream, MediaStreamSnapshot agreed, MediaStreamSnapshot live, bool isAgreed,
        Window window, Window? settled, List<SdpPacketCheck> checks)
    {
        if (!isAgreed)
        {
            if (settled?.PacketsIn > 0)
            {
                checks.Add(new SdpPacketCheck(SdpPacketSeverity.Bad, "theirs wasn’t agreed", "they’re still sending, although it was agreed that they wouldn’t."));
                return SdpPacketState.Wrong;
            }

            return null;
        }

        if (settled?.Unauthenticated > 0 && settled.PacketsIn == 0)
        {
            checks.Add(new SdpPacketCheck(SdpPacketSeverity.Bad, "theirs can’t be decrypted",
                "theirs can’t be decrypted, so the two sides’ keys don’t match, or theirs isn’t encrypted."));
            return SdpPacketState.Wrong;
        }

        var allowed = PayloadTypes(agreed);
        var unknown = settled == null ? new List<int>() : Increased(settled.First.Counters.PacketsInByPayloadType, settled.Last.Counters.PacketsInByPayloadType)
            .Where(x => !allowed.Contains(x)).ToList();
        var unknownIds = settled == null ? new List<int>() : Increased(settled.First.Counters.ExtensionIdsIn, settled.Last.Counters.ExtensionIdsIn)
            .Except(ExtensionIds(agreed)).Except(ExtensionIds(live)).ToList();

        if (unknownIds.Count > 0)
        {
            checks.Add(new SdpPacketCheck(SdpPacketSeverity.Odd, null,
                $"theirs has header extension{Many(unknownIds)} {List(unknownIds)}, which {Were(unknownIds)}n’t agreed, so SIPSorcery ignores {It(unknownIds)}."));
        }

        if (unknown.Count > 0)
        {
            var isDropped = settled!.Last.Counters.UnknownPayloadTypeIn > settled.First.Counters.UnknownPayloadTypeIn;
            checks.Add(new SdpPacketCheck(SdpPacketSeverity.Bad, $"theirs: payload type {List(unknown)}",
                $"theirs has payload type{Many(unknown)} {List(unknown)}, which {Were(unknown)}n’t agreed{(isDropped ? $", so SIPSorcery drops {It(unknown)}" : "")}."));
            return SdpPacketState.Wrong;
        }

        if (window.PacketsIn > 0)
        {
            return SdpPacketState.Flowing;
        }

        if (stream.MediaType == SDPMediaTypesEnum.text)
        {
            return SdpPacketState.Idle;
        }

        if (!window.IsSilence)
        {
            return SdpPacketState.Waiting;
        }

        checks.Add(new SdpPacketCheck(SdpPacketSeverity.Odd, "none from them",
            $"nothing has come from them for {SILENCE.TotalSeconds} seconds. They may have nothing to send."));
        return SdpPacketState.Quiet;
    }

    private SdpPacketState? Outgoing(MediaStream stream, MediaStreamSnapshot agreed, MediaStreamSnapshot live, bool isAgreed,
        Window window, Window? settled, List<SdpPacketCheck> checks)
    {
        if (!isAgreed)
        {
            if (settled?.PacketsOut > 0)
            {
                checks.Add(new SdpPacketCheck(SdpPacketSeverity.Bad, "ours wasn’t agreed", "we’re still sending, although it was agreed that we wouldn’t."));
                return SdpPacketState.Wrong;
            }

            return null;
        }

        if (window.PacketsOut == 0)
        {
            if (stream.MediaType == SDPMediaTypesEnum.text)
            {
                return SdpPacketState.Idle;
            }

            if (_hasEncoder(stream) != true)
            {
                var codec = live.Sending ?? agreed.Sending;
                checks.Add(new SdpPacketCheck(SdpPacketSeverity.Info, "none from us",
                    codec == null ? "there’s no codec to send in, so nothing goes from us." : $"the lab can’t encode {CodecName(codec)}, so nothing goes from us."));
                return SdpPacketState.Idle;
            }

            if (!window.IsSilence)
            {
                return SdpPacketState.Waiting;
            }

            checks.Add(new SdpPacketCheck(SdpPacketSeverity.Bad, "none from us",
                $"nothing has gone out from us for {SILENCE.TotalSeconds} seconds, although we have something to send."));
            return SdpPacketState.Quiet;
        }

        if (settled == null)
        {
            return SdpPacketState.Flowing;
        }

        // The numbers are the receiver's, so ours can be one that only their SDP has: what the stream sends in.
        var sent = Increased(settled.First.Counters.PacketsOutByPayloadType, settled.Last.Counters.PacketsOutByPayloadType);
        var allowed = PayloadTypes(agreed);
        allowed.UnionWith(agreed.Sending == null ? Array.Empty<int>() : new[] { agreed.Sending.PayloadType });
        var unknown = sent.Where(x => !allowed.Contains(x)).ToList();
        var unknownIds = Increased(settled.First.Counters.ExtensionIdsOut, settled.Last.Counters.ExtensionIdsOut)
            .Except(agreed.HeaderExtensions.Concat(live.HeaderExtensions).Where(x => x.RemoteId != null).Select(x => x.RemoteId!.Value)).ToList();

        if (unknownIds.Count > 0)
        {
            checks.Add(new SdpPacketCheck(SdpPacketSeverity.Odd, null,
                $"ours has header extension{Many(unknownIds)} {List(unknownIds)}, which {Were(unknownIds)}n’t agreed, so their side should ignore {It(unknownIds)}."));
        }

        if (unknown.Count > 0)
        {
            checks.Add(new SdpPacketCheck(SdpPacketSeverity.Bad, $"ours: payload type {List(unknown)}",
                $"ours has payload type{Many(unknown)} {List(unknown)}, which {Were(unknown)}n’t agreed."));
            return SdpPacketState.Wrong;
        }

        var formats = agreed.Agreed.Append(agreed.Sending).OfType<FormatSnapshot>().ToList();
        // Not every one that's allowed has a format of its own: forward error correction's might not.
        var inUse = formats.FirstOrDefault(x => sent.Contains(x.PayloadType) && IsCodec(x));
        var first = agreed.Agreed.FirstOrDefault(IsCodec);

        if (inUse != null && first != null && !string.Equals(inUse.Rtpmap, first.Rtpmap, StringComparison.OrdinalIgnoreCase))
        {
            checks.Add(new SdpPacketCheck(SdpPacketSeverity.Odd, $"ours is {CodecName(inUse)}",
                $"we’re sending {CodecName(inUse)}, although {CodecName(first)} is first in what was agreed."));
        }

        return SdpPacketState.Flowing;
    }

    /// <summary>What went by between two samples of a stream.</summary>
    /// <param name="IsSilence">Whether they're far enough apart for no packets to be silence.</param>
    private sealed record Window(Sample First, Sample Last, bool IsSilence)
    {
        public long PacketsIn => Last.Counters.PacketsIn - First.Counters.PacketsIn;

        public long PacketsOut => Last.Counters.PacketsOut - First.Counters.PacketsOut;

        public long Unauthenticated => Last.Unauthenticated - First.Unauthenticated;
    }

    // ---- What was agreed ----

    internal static bool Sends(MediaStreamStatusEnum? status) => status is MediaStreamStatusEnum.SendRecv or MediaStreamStatusEnum.SendOnly;

    internal static bool Takes(MediaStreamStatusEnum? status) => status is MediaStreamStatusEnum.SendRecv or MediaStreamStatusEnum.RecvOnly;

    /// <summary>The payload types a stream takes: its formats', telephone events' and forward error correction's.</summary>
    internal static HashSet<int> PayloadTypes(MediaStreamSnapshot stream)
    {
        var types = new HashSet<int>((stream.Agreed ?? Array.Empty<FormatSnapshot>()).Select(x => x.PayloadType));
        types.UnionWith(new[] { stream.TelephoneEventPayloadType, stream.OfferedTelephoneEventPayloadType, stream.Fec?.RedPayloadType, stream.Fec?.UlpfecPayloadType }
            .OfType<int>().Where(x => x != 0));
        return types;
    }

    /// <summary>The header extension IDs a stream knows, whichever side's SDP has them.</summary>
    private static IEnumerable<int> ExtensionIds(MediaStreamSnapshot stream)
        => stream.HeaderExtensions.SelectMany(x => new[] { x.RemoteId, x.LocalTrackId, x.SendId }).OfType<int>();

    internal static string CodecName(FormatSnapshot format) => format.Rtpmap?.Split('/')[0] ?? $"payload type {format.PayloadType}";

    private static bool IsCodec(FormatSnapshot format) => !_notCodecs.Contains(CodecName(format));

    // ---- Counts, and words for them ----

    /// <summary>The keys whose counts have gone up, the most first.</summary>
    private static List<int> Increased(IReadOnlyDictionary<int, long> before, IReadOnlyDictionary<int, long> after)
        => after.Select(x => (x.Key, By: x.Value - before.GetValueOrDefault(x.Key))).Where(x => x.By > 0)
            .OrderByDescending(x => x.By).ThenBy(x => x.Key).Select(x => x.Key).ToList();

    private static string List(IEnumerable<int> numbers) => string.Join(", ", numbers.Order());

    private static string Many(IReadOnlyCollection<int> numbers) => numbers.Count > 1 ? "s" : "";

    private static string Were(IReadOnlyCollection<int> numbers) => numbers.Count > 1 ? "were" : "was";

    private static string It(IReadOnlyCollection<int> numbers) => numbers.Count > 1 ? "them" : "it";
}
