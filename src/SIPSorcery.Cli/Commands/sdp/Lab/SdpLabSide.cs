//-----------------------------------------------------------------------------
// Filename: SdpLabSide.cs
//
// Description: One side of an sdp lab: a session made from a profile, and what
// can be changed on it before its next offer or answer: a direction, a track
// added or removed, the codec it puts first, ICE credentials, a data channel.
// None of these starts an exchange. Loopback has two sides, the browser and
// WHIP modes one, ours.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created from SdpLoopbackLab, for SDP inspector step 5.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Text.Json.Nodes;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Cli.Commands.Sdp;

/// <summary>A side's offer or answer, set as its own and on its way to the other side.</summary>
internal sealed record SdpLabDescription(RTCSdpType Type, string Sdp, string? Intent);

internal sealed class SdpLabSide
{
    public const string OURS = "ours";
    public const string THEIRS = "theirs";

    /// <summary>Formats for a track added to a session whose profile has none of its kind.</summary>
    private static readonly Dictionary<SDPMediaTypesEnum, string[]> _defaultFormats = new()
    {
        [SDPMediaTypesEnum.audio] = new[] { "0 PCMU/8000", "8 PCMA/8000" },
        [SDPMediaTypesEnum.video] = new[] { "96 VP8/90000" },
    };

    private static readonly HashSet<string> _actionNames = new() { "direction", "add-track", "remove-track", "prefer", "restart-ice", "data-channel" };

    /// <summary>The codec choice that puts none first. peer.js has the same one.</summary>
    private const string NO_PREFERENCE = "no preference";

    private static readonly SDPMediaTypesEnum[] _kinds = { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.text };

    private readonly Action<string> _note;

    /// <summary>The direction a stream had before it was set to inactive, for starting it again.</summary>
    private readonly Dictionary<MediaStream, MediaStreamStatusEnum> _paused = new();

    /// <summary>
    /// The profile's tracks and the ones added here. A stream can have one that isn't: the library's stand-in, for an
    /// m-line of theirs we've no track for, or one whose track was removed.
    /// </summary>
    private readonly HashSet<MediaStreamTrack> _tracks;

    /// <summary>The streams whose tracks were removed here.</summary>
    private readonly HashSet<MediaStream> _removed = new();

    private int _dataChannels;

    /// <param name="name">ours or theirs.</param>
    /// <param name="note">Writes a line to the trace.</param>
    public SdpLabSide(string name, RTPSession session, SdpProfile profile, Action<string> note)
    {
        Name = name;
        Session = session;
        Profile = profile;
        _note = note;
        _tracks = session.AudioStreamList.Concat<MediaStream>(session.VideoStreamList).Concat(session.TextStreamList)
            .Select(x => x.LocalTrack).OfType<MediaStreamTrack>().ToHashSet();
    }

    public string Name { get; }

    public RTPSession Session { get; }

    public SdpProfile Profile { get; }

    public bool IsOurs => Name == OURS;

    public string Whose => IsOurs ? "our" : "their";

    /// <summary>An offer or answer set as this side's own and held before it's sent.</summary>
    public SdpLabDescription? Pending { get; set; }

    public RTCPeerConnection PeerConnection
        => Session as RTCPeerConnection ?? throw new SdpLabException("Only a WebRTC session does that.");

    /// <summary>A line in the trace that starts with whose side it was, as a sentence.</summary>
    public void Say(string text) => _note(text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] : text);

    /// <summary>Whether an action is one a side takes itself: the ones in <see cref="Actions"/>.</summary>
    public static bool IsAction(string action) => _actionNames.Contains(action);

    /// <summary>Takes an action on this side's session.</summary>
    public async Task ActAsync(string action, JsonObject request)
    {
        switch (action)
        {
            case "direction":
                SetDirection(SdpLab.ParseKind(SdpLab.Arg(request, "kind")), Target(request), SdpLab.ParseDirection(SdpLab.Arg(request, "value")));
                break;

            case "add-track":
                AddTrack(SdpLab.ParseKind(SdpLab.Arg(request, "kind")), Target(request));
                break;

            case "remove-track":
                RemoveTrack(SdpLab.ParseKind(SdpLab.Arg(request, "kind")), Target(request));
                break;

            case "prefer":
                Prefer(SdpLab.ParseKind(SdpLab.Arg(request, "kind")), Target(request), SdpLab.Arg(request, "value"));
                break;

            case "restart-ice":
                PeerConnection.restartIce();
                Say($"{Whose} side restarted ICE: its next offer has new credentials.");
                break;

            case "data-channel":
                {
                    var label = $"data{++_dataChannels}";
                    _ = await PeerConnection.createDataChannel(label).ConfigureAwait(false);
                    Say($"{Whose} side added a data channel, \"{label}\".");
                    break;
                }

            default:
                throw new SdpLabException($"\"{action}\" isn't an action on a side.");
        }
    }

    /// <summary>The stream an action is for, by its place among its kind's, or null if it doesn't say.</summary>
    private static int? Target(JsonObject request)
        => request["target"]?.GetValue<string>() is string target && int.TryParse(target, out var index) ? index : null;

    private void SetDirection(SDPMediaTypesEnum kind, int? index, MediaStreamStatusEnum direction)
    {
        var stream = SdpLab.PrimaryStream(Session, kind);

        if (index != null && index != stream?.Index)
        {
            throw new SdpLabException($"SIPSorcery sets the direction of the first {kind} stream only (SetMediaStreamStatus).");
        }

        if (direction == MediaStreamStatusEnum.Inactive && stream?.LocalTrack is MediaStreamTrack track)
        {
            var now = SdpLab.ChosenDirection(Session.GetMediaSnapshot(), stream, track);

            if (now != MediaStreamStatusEnum.Inactive)
            {
                _paused[stream] = now;
            }
        }

        Session.SetMediaStreamStatus(kind, direction);
        Say($"{Whose} {kind} direction set to {SdpLab.DirectionName(direction)}: the next offer or answer has it.");
    }

    /// <summary>
    /// Holds or resumes each kind the session has a track of, as RFC 3264 section 8.4 has it: sendrecv to sendonly
    /// and recvonly to inactive, and back. The next offer has it.
    /// </summary>
    public void Hold(bool hold)
    {
        var snapshot = Session.GetMediaSnapshot();

        foreach (var stream in _kinds.Select(x => SdpLab.PrimaryStream(Session, x)).OfType<MediaStream>().Where(x => x.LocalTrack != null))
        {
            var now = SdpLab.ChosenDirection(snapshot, stream, stream.LocalTrack);
            var next = (hold, now) switch
            {
                (true, MediaStreamStatusEnum.SendRecv) => MediaStreamStatusEnum.SendOnly,
                (true, MediaStreamStatusEnum.RecvOnly) => MediaStreamStatusEnum.Inactive,
                (false, MediaStreamStatusEnum.SendOnly) => MediaStreamStatusEnum.SendRecv,
                (false, MediaStreamStatusEnum.Inactive) => MediaStreamStatusEnum.RecvOnly,
                _ => now,
            };
            Session.SetMediaStreamStatus(stream.MediaType, next);
        }
    }

    /// <summary>The codecs a transceiver's track can have, by name, leaving out what the track adds itself.</summary>
    private static List<SDPAudioVideoMediaFormat> Codecs(RTCRtpTransceiver transceiver)
        => (transceiver.Stream.LocalTrack?.Capabilities ?? new List<SDPAudioVideoMediaFormat>())
            .Where(x => !string.Equals(x.Name(), "telephone-event", StringComparison.OrdinalIgnoreCase))
            .ToList();

    private static RTCRtpCodec ToCodec(SDPAudioVideoMediaFormat format)
        => format.Kind == SDPMediaTypesEnum.video ? new RTCRtpCodec(format.ToVideoFormat()) : new RTCRtpCodec(format.ToAudioFormat());

    /// <summary>
    /// A codec first in a transceiver's preferences (setCodecPreferences, W3C WebRTC section 5.4), the rest after it
    /// as they were, or no preferences. It's the first one of its kind if the action doesn't say.
    /// </summary>
    private void Prefer(SDPMediaTypesEnum kind, int? index, string name)
    {
        var transceiver = PeerConnection.getTransceivers()
            .FirstOrDefault(x => x.kind == kind && x.Stream.LocalTrack != null && (index == null || x.Stream.Index == index))
            ?? throw new SdpLabException($"{Whose} side has no {kind} transceiver with a track.");

        if (name == NO_PREFERENCE)
        {
            transceiver.setCodecPreferences(Array.Empty<RTCRtpCodec>());
            Say($"{Whose} side has no codec preference for {kind} now: the next offer keeps the order last agreed.");
            return;
        }

        var codecs = Codecs(transceiver);
        var first = codecs.FindIndex(x => string.Equals(x.Name(), name, StringComparison.OrdinalIgnoreCase));

        if (first < 0)
        {
            throw new SdpLabException($"{Whose} {kind} track has no {name}.");
        }

        transceiver.setCodecPreferences(new[] { codecs[first] }.Concat(codecs.Where((_, i) => i != first)).Select(ToCodec));
        Say($"{Whose} side prefers {name} for {kind}: the next offer or answer puts it first.");
    }

    /// <param name="index">The stream to put it on, or null for addTrack's choice.</param>
    private void AddTrack(SDPMediaTypesEnum kind, int? index)
    {
        // Once an exchange has had a stream without its track, addTrack doesn't put another on it, as W3C's doesn't: it's
        // the stand-in the stream has that's set to send, as a browser's transceiver is.
        var stream = SdpLab.PrimaryStream(Session, kind);

        if (index != null && index == stream?.Index && _removed.Contains(stream) && stream.LocalTrack is MediaStreamTrack standIn)
        {
            Session.SetMediaStreamStatus(kind, MediaStreamStatusEnum.SendRecv);
            _tracks.Add(standIn);
            _removed.Remove(stream);
            Say($"{Whose} side has a {kind} track on that m-line again, sendrecv: the next offer has it.");
            return;
        }

        var formats = Profile.Tracks.FirstOrDefault(x => string.Equals(x.Kind, kind.ToString(), StringComparison.OrdinalIgnoreCase))?.Formats
            ?? _defaultFormats.GetValueOrDefault(kind)?.ToList()
            ?? throw new SdpLabException($"There are no formats to add a {kind} track with.");

        var track = new MediaStreamTrack(kind, false, formats.Select(x => SdpProfile.ParseFormat(kind, x)).ToList());
        Session.addTrack(track);
        _tracks.Add(track);
        _removed.RemoveWhere(x => x.LocalTrack == track);
        Say($"{Whose} side added a {kind} track: the next offer has it.");
    }

    private void RemoveTrack(SDPMediaTypesEnum kind, int? index)
    {
        IEnumerable<MediaStream> streams = kind switch
        {
            SDPMediaTypesEnum.audio => Session.AudioStreamList,
            SDPMediaTypesEnum.video => Session.VideoStreamList,
            _ => Session.TextStreamList,
        };
        var stream = streams.LastOrDefault(x => x.LocalTrack != null && (index == null || x.Index == index))
            ?? throw new SdpLabException($"{Whose} side has no {kind} track to remove.");

        Session.removeTrack(stream.LocalTrack);
        _removed.Add(stream);
        Say($"{Whose} side removed its {kind} track ({kind} {stream.Index}): the next offer has the m-line without it.");
    }

    /// <summary>
    /// What can be changed on this side now, for its next offer or answer: the session's, and then each stream's. The
    /// browser's page has the same ones in the same order (peer.js, controls), and three more that SIPSorcery has no
    /// call for: replaceTrack, an encoding on or off (setParameters), and RTCRtpTransceiver.stop.
    /// </summary>
    /// <param name="isOneExchange">Whether there's only the one exchange to come, which the far end offers: what
    /// needs an offer of ours is left out.</param>
    public IEnumerable<SdpLabAction> Actions(bool isOneExchange = false)
    {
        foreach (var kind in new[] { "audio", "video" })
        {
            yield return new SdpLabAction("add-track", $"Add {kind}", Name)
            {
                Kind = kind,
                Title = $"addTrack: it goes on the first {kind} stream without a track, or on an m-line of its own in the next offer.",
            };
        }

        if (Session is RTCPeerConnection && !isOneExchange)
        {
            yield return new SdpLabAction("restart-ice", "Restart ICE", Name) { Title = "restartIce: the next offer has new credentials." };
            yield return new SdpLabAction("data-channel", "Add a data channel", Name) { Title = "createDataChannel." };
        }

        var snapshot = Session.GetMediaSnapshot();
        var free = new HashSet<SDPMediaTypesEnum>();

        foreach (var (stream, place) in Streams(snapshot).Select((x, i) => (x, i)))
        {
            foreach (var action in StreamActions(stream, place, snapshot, free))
            {
                yield return action;
            }
        }
    }

    /// <summary>
    /// The streams that have an m-line, or will in the next offer, in the order of their m-lines. A SIP one whose track
    /// was removed has port 0 from then on, so there's nothing more to change on it.
    /// </summary>
    private List<MediaStream> Streams(MediaSessionSnapshot snapshot)
    {
        var order = snapshot.Streams.Select(x => (x.Kind, x.Index)).ToList();
        return Session.AudioStreamList.Concat<MediaStream>(Session.VideoStreamList).Concat(Session.TextStreamList)
            .Where(x => order.Contains((x.MediaType, x.Index)) && (Session is RTCPeerConnection || !_removed.Contains(x)))
            .OrderBy(x => order.IndexOf((x.MediaType, x.Index)))
            .ToList();
    }

    /// <summary>
    /// Whether addTrack can put a track on a stream that has none of ours: one that isn't rejected, and that hasn't been
    /// set to send.
    /// </summary>
    private static bool IsFree(MediaStream stream, MediaStreamSnapshot? shown)
        => stream.LocalTrack == null || (shown?.IsRejected != true && !IsSending(shown?.LocalStatus) && !IsSending(shown?.LocalStatusBeforeAnswer));

    private static bool IsSending(MediaStreamStatusEnum? direction) => direction is MediaStreamStatusEnum.SendRecv or MediaStreamStatusEnum.SendOnly;

    /// <param name="free">The kinds a stream a new track can go on has been seen of: it goes on the first.</param>
    private IEnumerable<SdpLabAction> StreamActions(MediaStream stream, int place, MediaSessionSnapshot snapshot, HashSet<SDPMediaTypesEnum> free)
    {
        var kind = stream.MediaType;
        var shown = snapshot.Streams.FirstOrDefault(x => x.Kind == kind && x.Index == stream.Index);
        var group = !string.IsNullOrEmpty(shown?.Mid) ? $"{kind} mid {shown.Mid}"
            : Session is RTCPeerConnection ? $"{kind} (transceiver {place}, no mid yet)"
            : stream.Index == 0 ? kind.ToString() : $"{kind} {stream.Index + 1}";

        SdpLabAction Action(string action, string label, string title, string? value = null, IReadOnlyList<string>? choices = null)
            => new(action, label, Name) { Kind = kind.ToString(), Target = stream.Index.ToString(), Group = group, Title = title, Value = value, Choices = choices };

        // Only the first stream of a kind has a direction that can be set (SetMediaStreamStatus), once it has a track,
        // which one whose track was removed doesn't until the next offer.
        var track = stream.LocalTrack;
        var hasTrack = track != null && _tracks.Contains(track);
        var direction = track != null && stream == SdpLab.PrimaryStream(Session, kind)
            ? SdpLab.ChosenDirection(snapshot, stream, track) : (MediaStreamStatusEnum?)null;

        if (direction == MediaStreamStatusEnum.Inactive)
        {
            yield return Action("direction", "Start it again", "Its direction set back to what it was: it starts once that's negotiated.",
                SdpLab.DirectionName(_paused.GetValueOrDefault(stream, hasTrack ? MediaStreamStatusEnum.SendRecv : MediaStreamStatusEnum.RecvOnly)));
        }
        else if (direction != null)
        {
            yield return Action("direction", "Stop it", "Its direction set to inactive: it keeps its m-line, and stops once that's negotiated.",
                SdpLab.DirectionName(MediaStreamStatusEnum.Inactive));
        }

        if (hasTrack)
        {
            yield return Action("remove-track", "Remove its track", Session is RTCPeerConnection
                ? "removeTrack: the next offer has its m-line without sending, so sendrecv is recvonly."
                : "removeTrack: the next offer has its m-line with port 0.");
        }
        else if (_removed.Contains(stream) && track != null ? direction != null : IsFree(stream, shown) && free.Add(kind))
        {
            yield return Action("add-track", "Add a track", "A track on this m-line, and sendrecv in the next offer.");
        }

        if (direction != null)
        {
            yield return Action("direction", "direction", "Its direction in the next offer or answer. It doesn't start an exchange.",
                SdpLab.DirectionName(direction.Value), SdpLab.Directions);
        }

        if ((Session as RTCPeerConnection)?.getTransceivers().FirstOrDefault(x => x.Stream == stream) is RTCRtpTransceiver transceiver &&
            Codecs(transceiver).Select(x => x.Name()).Distinct().ToList() is { Count: > 1 } codecs)
        {
            yield return Action("prefer", "codec first", "setCodecPreferences: the codec first and the rest after it, in the next offer or answer.",
                shown?.CodecPreferences?.FirstOrDefault()?.Rtpmap?.Split('/')[0] ?? NO_PREFERENCE, codecs.Prepend(NO_PREFERENCE).ToList());
        }
    }
}
