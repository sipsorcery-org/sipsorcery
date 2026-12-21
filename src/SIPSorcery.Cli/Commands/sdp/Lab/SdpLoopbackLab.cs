//-----------------------------------------------------------------------------
// Filename: SdpLoopbackLab.cs
//
// Description: sdp lab's loopback mode: our session and another, each made
// from a profile, in the same process, with the SDP passed between them by
// the lab. Either side can offer, hold, resume, change a direction, add or
// remove a track, restart ICE or add a data channel (WebRTC). An offer or
// answer can be held before it's sent, to edit it by hand or to send both
// sides' offers at once (glare), and a WebRTC offer rolled back.
//
// The trace is our session's; the other session's streams go in as peer
// events, its own view of the far end. Two copies of the same library agree
// on their shared mistakes, so this is for showing sequences: the SIP and
// browser modes are the real checks (docs/sdp-inspector.md, 3.5).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 4.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Cli.Commands.Sdp;

internal sealed class SdpLoopbackLab : SdpLab
{
    public const string OURS = "ours";
    public const string THEIRS = "theirs";

    /// <summary>Formats for a track added to a session whose profile has none of its kind.</summary>
    private static readonly Dictionary<SDPMediaTypesEnum, string[]> _defaultFormats = new()
    {
        [SDPMediaTypesEnum.audio] = new[] { "0 PCMU/8000", "8 PCMA/8000" },
        [SDPMediaTypesEnum.video] = new[] { "96 VP8/90000" },
    };

    private readonly RTPSession _theirs;
    private readonly SdpProfile _theirProfile;
    private readonly ConcurrentDictionary<string, Pending> _pending = new();
    private bool _holdBeforeSending;
    private string? _nextHeading;
    private string? _lastPeer;
    private int _dataChannels;

    /// <summary>A side's offer or answer, set as its own and not sent yet.</summary>
    private sealed record Pending(RTCSdpType Type, string Sdp, string? Intent);

    public SdpLoopbackLab(SdpProfile ours, SdpProfile theirs, SdpLabLog log, bool redact, ILogger logger)
        : base("loopback", ours, ours.CreateSession(), log, redact,
            new JsonObject { ["name"] = $"loopback: {theirs.Name ?? "a profile"}", ["profile"] = JsonNode.Parse(theirs.ToJson()) }, logger)
    {
        _theirProfile = theirs;
        _theirs = theirs.CreateSession();
        WritePeer();
    }

    /// <summary>The other session, for the tests.</summary>
    public RTPSession Theirs => _theirs;

    private RTPSession SessionOf(string side) => side == OURS ? Ours : _theirs;

    private static string Other(string side) => side == OURS ? THEIRS : OURS;

    private static string Whose(string side) => side == OURS ? "our" : "their";

    private static string Side(JsonObject request)
    {
        var side = Arg(request, "side");
        return side == OURS || side == THEIRS ? side : throw new SdpLabException($"\"{side}\" isn't a side: ours or theirs.");
    }

    protected override (string Heading, string? Source) Describe(SdpDescriptionRecord record)
    {
        var heading = _nextHeading ?? $"{(record.IsLocal ? "our" : "their")} {record.Type}";
        _nextHeading = null;
        return (heading, "loopback");
    }

    protected override async Task ActCoreAsync(string action, JsonObject request)
    {
        switch (action)
        {
            case "hold-before-sending":
                _holdBeforeSending = Arg(request, "value") == "on";
                break;

            case "offer":
                await OfferAsync(Side(request), null).ConfigureAwait(false);
                break;

            case "hold":
            case "resume":
                {
                    var side = Side(request);
                    Hold(SessionOf(side), action == "hold");
                    await OfferAsync(side, action).ConfigureAwait(false);
                    break;
                }

            case "send":
                await SendAsync(Side(request), request["sdp"]?.GetValue<string>()).ConfigureAwait(false);
                break;

            case "rollback":
                await RollbackAsync(Side(request)).ConfigureAwait(false);
                break;

            case "direction":
                {
                    var side = Side(request);
                    var kind = ParseKind(Arg(request, "kind"));
                    var direction = ParseDirection(Arg(request, "value"));
                    SessionOf(side).SetMediaStreamStatus(kind, direction);
                    Say($"{Whose(side)} {kind} direction set to {DirectionName(direction)}: the next offer or answer has it.");
                    break;
                }

            case "add-track":
                AddTrack(Side(request), ParseKind(Arg(request, "kind")));
                break;

            case "remove-track":
                RemoveTrack(Side(request), ParseKind(Arg(request, "kind")));
                break;

            case "prefer":
                Prefer(Side(request), ParseKind(Arg(request, "kind")), Arg(request, "value"));
                break;

            case "restart-ice":
                {
                    var side = Side(request);
                    PeerConnectionOf(side).restartIce();
                    Say($"{Whose(side)} side restarted ICE: its next offer has new credentials.");
                    break;
                }

            case "data-channel":
                {
                    var side = Side(request);
                    var label = $"data{++_dataChannels}";
                    _ = await PeerConnectionOf(side).createDataChannel(label).ConfigureAwait(false);
                    Say($"{Whose(side)} side added a data channel, \"{label}\".");
                    break;
                }

            default:
                throw new SdpLabException($"\"{action}\" isn't something loopback does.");
        }

        WritePeer();
    }

    private RTCPeerConnection PeerConnectionOf(string side)
        => SessionOf(side) as RTCPeerConnection ?? throw new SdpLabException("Only a WebRTC session does that.");

    /// <summary>
    /// Holds or resumes each kind a session has a track of, as RFC 3264 section 8.4 has it: sendrecv to sendonly
    /// and recvonly to inactive, and back.
    /// </summary>
    private static void Hold(RTPSession session, bool hold)
    {
        var snapshot = session.GetMediaSnapshot();

        foreach (var kind in new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.text })
        {
            if (PrimaryStream(session, kind) is MediaStream stream && stream.LocalTrack != null)
            {
                var shown = snapshot.Streams.FirstOrDefault(x => x.Kind == kind && x.Index == stream.Index);
                var now = shown?.LocalStatusBeforeAnswer ?? shown?.LocalStatus ?? stream.LocalTrack.StreamStatus;
                var next = (hold, now) switch
                {
                    (true, MediaStreamStatusEnum.SendRecv) => MediaStreamStatusEnum.SendOnly,
                    (true, MediaStreamStatusEnum.RecvOnly) => MediaStreamStatusEnum.Inactive,
                    (false, MediaStreamStatusEnum.SendOnly) => MediaStreamStatusEnum.SendRecv,
                    (false, MediaStreamStatusEnum.Inactive) => MediaStreamStatusEnum.RecvOnly,
                    _ => now,
                };
                session.SetMediaStreamStatus(kind, next);
            }
        }
    }

    private async Task OfferAsync(string side, string? intent)
    {
        if (_pending.ContainsKey(side))
        {
            throw new SdpLabException($"{Whose(side)} side has an {_pending[side].Type} waiting to be sent: send it, or roll it back.");
        }

        var sdp = await SetLocalAsync(side, RTCSdpType.offer, intent).ConfigureAwait(false);
        await HandOnAsync(side, new Pending(RTCSdpType.offer, sdp, intent)).ConfigureAwait(false);
    }

    /// <summary>Sends a side's description, or keeps it to be sent if the page asked for that.</summary>
    private async Task HandOnAsync(string side, Pending description)
    {
        if (_holdBeforeSending)
        {
            _pending[side] = description;
            return;
        }

        await DeliverAsync(side, description, description.Sdp).ConfigureAwait(false);
    }

    private async Task SendAsync(string side, string? edited)
    {
        if (!_pending.TryRemove(side, out var description))
        {
            throw new SdpLabException($"{Whose(side)} side has nothing waiting to be sent.");
        }

        var sdp = description.Sdp;

        if (!string.IsNullOrWhiteSpace(edited) && Normalise(edited) != Normalise(sdp))
        {
            sdp = edited.ReplaceLineEndings("\r\n");

            if (side == OURS)
            {
                Note($"Our {description.Type} was edited by hand before it was sent: their side gets this, and ours keeps the one " +
                    "it created. The checks below are on what was sent.", CheckSent(description, sdp), sdp);
            }
            else
            {
                Note($"Their {description.Type} was edited by hand before it was sent: our side gets this, and the checks are on it.", sdp: sdp);
            }
        }

        await DeliverAsync(side, description, sdp).ConfigureAwait(false);
    }

    private static string Normalise(string sdp) => sdp.ReplaceLineEndings("\n").Trim();

    /// <summary>
    /// The standards checks on an SDP of ours edited by hand: on what was sent, where the runner's are on what was set.
    /// </summary>
    private List<string> CheckSent(Pending description, string sdp)
    {
        SDP? parsed = null;

        try
        {
            parsed = SDP.ParseSDPDescription(sdp);
        }
        catch (Exception excp)
        {
            return new List<string> { $"The edited SDP doesn't parse: {excp.Message}" };
        }

        var marks = SdpChecks.CheckParsed(sdp, parsed);

        if (parsed != null && IsWebRtc)
        {
            marks.AddRange(SdpChecks.CheckFingerprints(parsed));
        }

        var remote = Ours is RTCPeerConnection pc ? pc.remoteDescription?.sdp : Ours.RemoteDescription;

        if (parsed != null && description.Type == RTCSdpType.answer && remote != null)
        {
            marks.AddRange(SdpChecks.CheckAnswer(remote, sdp, IsWebRtc, SdpSide.Ours));
        }

        return marks;
    }

    /// <summary>A note that starts with a capital: the lab's notes start with whose side it was.</summary>
    private void Say(string text) => Note(text.Length > 0 ? char.ToUpperInvariant(text[0]) + text[1..] : text);

    /// <summary>
    /// Sets a side's description on the other: an offer the other answers, and its answer comes back the same way.
    /// </summary>
    private async Task DeliverAsync(string from, Pending description, string sdp)
    {
        var to = Other(from);
        var session = SessionOf(to);
        var label = $"{Whose(from)} {description.Type}{(description.Intent != null ? $" ({description.Intent})" : "")}";

        if (to == OURS)
        {
            _nextHeading = label;
            StateBefore = (session as RTCPeerConnection)?.signalingState;
        }

        SetDescriptionResultEnum result;

        try
        {
            result = session is RTCPeerConnection pc
                ? pc.setRemoteDescription(new RTCSessionDescriptionInit { type = description.Type, sdp = sdp })
                : session.SetRemoteDescription(description.Type == RTCSdpType.offer ? SdpType.offer : SdpType.answer, SDP.ParseSDPDescription(sdp));
        }
        catch (Exception excp) when (excp is not SdpLabException)
        {
            _nextHeading = null;
            StateBefore = null;
            Say($"{Whose(to)} side couldn't take {label}: {excp.Message}");
            return;
        }

        if (result != SetDescriptionResultEnum.OK)
        {
            Say($"{Whose(to)} side refused {label}: {result}.");
            return;
        }

        if (description.Type == RTCSdpType.offer)
        {
            if (_pending.TryRemove(to, out var crossed))
            {
                Say($"{Whose(to)} {crossed.Type}, waiting to be sent, is dropped: {Whose(to)} side took {label} over it" +
                    (session is RTCPeerConnection ? ", rolling its own back (an implicit rollback, as W3C WebRTC's setRemoteDescription has it)." : "."));
            }

            var answer = await SetLocalAsync(to, RTCSdpType.answer, description.Intent).ConfigureAwait(false);
            await HandOnAsync(to, new Pending(RTCSdpType.answer, answer, description.Intent)).ConfigureAwait(false);
        }
    }

    /// <summary>Creates a side's offer or answer and sets it as its own.</summary>
    private async Task<string> SetLocalAsync(string side, RTCSdpType type, string? intent)
    {
        var session = SessionOf(side);
        var what = $"{Whose(side)} {type}{(intent != null ? $" ({intent})" : "")}";

        if (side == OURS)
        {
            _nextHeading = what;
        }

        if (session is RTCPeerConnection pc)
        {
            var init = type == RTCSdpType.offer ? pc.createOffer() : pc.createAnswer();

            if (side == OURS)
            {
                StateBefore = pc.signalingState;
            }

            var result = await pc.setLocalDescription(init).ConfigureAwait(false);
            return result == SetDescriptionResultEnum.OK ? init.sdp : throw new SdpLabException($"{what} couldn't be set: {result}.");
        }

        var sdp = (type == RTCSdpType.offer ? session.CreateOffer(null) : session.CreateAnswer(null))
            ?? throw new SdpLabException($"{what} couldn't be created: there's nothing to {(type == RTCSdpType.offer ? "offer" : "answer")}.");
        var set = session.SetLocalDescription(type == RTCSdpType.offer ? SdpType.offer : SdpType.answer, sdp);
        return set == SetDescriptionResultEnum.OK ? sdp.ToString() : throw new SdpLabException($"{what} couldn't be set: {set}.");
    }

    private async Task RollbackAsync(string side)
    {
        var pc = PeerConnectionOf(side);

        if (pc.signalingState != RTCSignalingState.have_local_offer)
        {
            throw new SdpLabException($"{Whose(side)} side has no offer to roll back: it's {pc.signalingState}.");
        }

        _pending.TryRemove(side, out _);

        if (side == OURS)
        {
            _nextHeading = "our rollback";
            StateBefore = pc.signalingState;
        }

        var result = await pc.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }).ConfigureAwait(false);

        if (side == THEIRS)
        {
            Say($"their side rolled its offer back: {result}.");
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
    /// A codec first in the first transceiver of a kind's preferences (setCodecPreferences, W3C WebRTC section
    /// 5.4), the rest after it as they were.
    /// </summary>
    private void Prefer(string side, SDPMediaTypesEnum kind, string name)
    {
        var transceiver = PeerConnectionOf(side).getTransceivers().FirstOrDefault(x => x.kind == kind && x.Stream.LocalTrack != null)
            ?? throw new SdpLabException($"{Whose(side)} side has no {kind} transceiver with a track.");
        var codecs = Codecs(transceiver);
        var index = codecs.FindIndex(x => string.Equals(x.Name(), name, StringComparison.OrdinalIgnoreCase));

        if (index < 0)
        {
            throw new SdpLabException($"{Whose(side)} {kind} track has no {name}.");
        }

        transceiver.setCodecPreferences(new[] { codecs[index] }.Concat(codecs.Where((_, i) => i != index)).Select(ToCodec));
        Say($"{Whose(side)} side prefers {name} for {kind}: the next offer or answer puts it first.");
    }

    private void AddTrack(string side, SDPMediaTypesEnum kind)
    {
        var profile = side == OURS ? Profile : _theirProfile;
        var formats = profile.Tracks.FirstOrDefault(x => string.Equals(x.Kind, kind.ToString(), StringComparison.OrdinalIgnoreCase))?.Formats
            ?? _defaultFormats.GetValueOrDefault(kind)?.ToList()
            ?? throw new SdpLabException($"There are no formats to add a {kind} track with.");
        var track = new MediaStreamTrack(kind, false, formats.Select(x => SdpProfile.ParseFormat(kind, x)).ToList());

        SessionOf(side).addTrack(track);
        Say($"{Whose(side)} side added a {kind} track: the next offer has it.");
    }

    private void RemoveTrack(string side, SDPMediaTypesEnum kind)
    {
        var session = SessionOf(side);
        IEnumerable<MediaStream> streams = kind switch
        {
            SDPMediaTypesEnum.audio => session.AudioStreamList,
            SDPMediaTypesEnum.video => session.VideoStreamList,
            _ => session.TextStreamList,
        };
        var stream = streams.LastOrDefault(x => x.LocalTrack != null)
            ?? throw new SdpLabException($"{Whose(side)} side has no {kind} track to remove.");

        session.removeTrack(stream.LocalTrack);
        Say($"{Whose(side)} side removed its {kind} track ({kind} {stream.Index}): the next offer has the m-line without it.");
    }

    /// <summary>The other session's streams, when they've changed since they were last written.</summary>
    private void WritePeer()
    {
        var snapshot = _theirs.GetMediaSnapshot();
        var json = JsonSerializer.Serialize(snapshot, SdpTraceFormat.JsonOptions);

        lock (Sync)
        {
            if (json != _lastPeer)
            {
                _lastPeer = json;
                Writer.WritePeer(snapshot, DateTime.UtcNow);
            }
        }
    }

    protected override void AddState(JsonObject state)
    {
        state["holdBeforeSending"] = _holdBeforeSending;
        var sides = new JsonObject();

        foreach (var side in new[] { OURS, THEIRS })
        {
            var session = SessionOf(side);
            sides[side] = new JsonObject
            {
                ["profile"] = (side == OURS ? Profile : _theirProfile).Name,
                ["signalingState"] = (session as RTCPeerConnection)?.signalingState.ToString(),
                ["pending"] = _pending.TryGetValue(side, out var pending)
                    ? new JsonObject { ["type"] = pending.Type.ToString(), ["sdp"] = pending.Sdp }
                    : null,
            };
        }

        state["sides"] = sides;
    }

    protected override IEnumerable<SdpLabAction> Actions()
    {
        yield return new SdpLabAction("hold-before-sending", "Hold before sending")
        {
            Choices = new[] { "off", "on" },
            Value = _holdBeforeSending ? "on" : "off",
            Title = "Keep each offer and answer once it's set, to edit it by hand or send it when you choose: two offers held and then sent make glare.",
        };

        foreach (var side in new[] { OURS, THEIRS })
        {
            var session = SessionOf(side);
            var pc = session as RTCPeerConnection;

            if (_pending.TryGetValue(side, out var pending))
            {
                yield return new SdpLabAction("send", $"Send the {pending.Type}", side)
                {
                    TakesSdp = true,
                    Title = "Set it on the other side, as it is here: edited, the other side gets the edit.",
                };
            }
            else
            {
                yield return new SdpLabAction("offer", "Offer", side) { Title = "Create an offer, set it, and send it: the other side answers." };
                yield return new SdpLabAction("hold", "Hold", side) { Title = "sendrecv to sendonly, recvonly to inactive (RFC 3264 section 8.4), and offer." };
                yield return new SdpLabAction("resume", "Resume", side) { Title = "Back from hold, and offer." };
            }

            if (pc?.signalingState == RTCSignalingState.have_local_offer)
            {
                yield return new SdpLabAction("rollback", "Roll back", side) { Title = "Roll the offer back (RFC 9429 section 4.1.10.2)." };
            }

            foreach (var choice in DirectionChoices(session, side))
            {
                yield return choice;
            }

            yield return new SdpLabAction("add-track", "Add audio", side) { Kind = "audio" };
            yield return new SdpLabAction("add-track", "Add video", side) { Kind = "video" };

            foreach (var (kind, streams) in new (string, IEnumerable<MediaStream>)[] { ("audio", session.AudioStreamList), ("video", session.VideoStreamList) })
            {
                if (streams.Any(x => x.LocalTrack != null))
                {
                    yield return new SdpLabAction("remove-track", $"Remove {kind}", side) { Kind = kind };
                }
            }

            if (pc != null)
            {
                foreach (var kind in new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video })
                {
                    var transceiver = pc.getTransceivers().FirstOrDefault(x => x.kind == kind && x.Stream.LocalTrack != null);
                    var codecs = transceiver != null ? Codecs(transceiver) : new List<SDPAudioVideoMediaFormat>();

                    if (codecs.Count > 1)
                    {
                        var preferred = session.GetMediaSnapshot().Streams
                            .FirstOrDefault(x => x.Kind == kind && x.Index == transceiver!.Stream.Index)?.CodecPreferences?.FirstOrDefault();
                        yield return new SdpLabAction("prefer", $"{kind} codec first", side)
                        {
                            Kind = kind.ToString(),
                            Choices = codecs.Select(x => x.Name()).Distinct().ToList(),
                            Value = preferred?.Rtpmap?.Split('/')[0] ?? codecs[0].Name(),
                            Title = $"setCodecPreferences on the first {kind} transceiver: the codec first, the rest after it. It doesn't start an exchange.",
                        };
                    }
                }

                yield return new SdpLabAction("restart-ice", "Restart ICE", side);
                yield return new SdpLabAction("data-channel", "Add a data channel", side);
            }
        }
    }

    public override void Dispose()
    {
        if (_theirs is RTCPeerConnection pc)
        {
            pc.close();
        }
        else
        {
            _theirs.Close("sdp lab done");
        }

        base.Dispose();
    }
}
