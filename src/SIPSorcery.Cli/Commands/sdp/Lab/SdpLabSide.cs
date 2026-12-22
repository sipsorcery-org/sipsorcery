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

    private static readonly SDPMediaTypesEnum[] _kinds = { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.text };

    private readonly Action<string> _note;
    private int _dataChannels;

    /// <param name="name">ours or theirs.</param>
    /// <param name="note">Writes a line to the trace.</param>
    public SdpLabSide(string name, RTPSession session, SdpProfile profile, Action<string> note)
    {
        Name = name;
        Session = session;
        Profile = profile;
        _note = note;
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
                {
                    var kind = SdpLab.ParseKind(SdpLab.Arg(request, "kind"));
                    var direction = SdpLab.ParseDirection(SdpLab.Arg(request, "value"));
                    Session.SetMediaStreamStatus(kind, direction);
                    Say($"{Whose} {kind} direction set to {SdpLab.DirectionName(direction)}: the next offer or answer has it.");
                    break;
                }

            case "add-track":
                AddTrack(SdpLab.ParseKind(SdpLab.Arg(request, "kind")));
                break;

            case "remove-track":
                RemoveTrack(SdpLab.ParseKind(SdpLab.Arg(request, "kind")));
                break;

            case "prefer":
                Prefer(SdpLab.ParseKind(SdpLab.Arg(request, "kind")), SdpLab.Arg(request, "value"));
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

    /// <summary>
    /// Holds or resumes each kind the session has a track of, as RFC 3264 section 8.4 has it: sendrecv to sendonly
    /// and recvonly to inactive, and back. The next offer has it.
    /// </summary>
    public void Hold(bool hold)
    {
        var snapshot = Session.GetMediaSnapshot();

        foreach (var kind in _kinds)
        {
            if (SdpLab.PrimaryStream(Session, kind) is MediaStream stream && stream.LocalTrack != null)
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
                Session.SetMediaStreamStatus(kind, next);
            }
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
    private void Prefer(SDPMediaTypesEnum kind, string name)
    {
        var transceiver = PeerConnection.getTransceivers().FirstOrDefault(x => x.kind == kind && x.Stream.LocalTrack != null)
            ?? throw new SdpLabException($"{Whose} side has no {kind} transceiver with a track.");
        var codecs = Codecs(transceiver);
        var index = codecs.FindIndex(x => string.Equals(x.Name(), name, StringComparison.OrdinalIgnoreCase));

        if (index < 0)
        {
            throw new SdpLabException($"{Whose} {kind} track has no {name}.");
        }

        transceiver.setCodecPreferences(new[] { codecs[index] }.Concat(codecs.Where((_, i) => i != index)).Select(ToCodec));
        Say($"{Whose} side prefers {name} for {kind}: the next offer or answer puts it first.");
    }

    private void AddTrack(SDPMediaTypesEnum kind)
    {
        var formats = Profile.Tracks.FirstOrDefault(x => string.Equals(x.Kind, kind.ToString(), StringComparison.OrdinalIgnoreCase))?.Formats
            ?? _defaultFormats.GetValueOrDefault(kind)?.ToList()
            ?? throw new SdpLabException($"There are no formats to add a {kind} track with.");

        Session.addTrack(new MediaStreamTrack(kind, false, formats.Select(x => SdpProfile.ParseFormat(kind, x)).ToList()));
        Say($"{Whose} side added a {kind} track: the next offer has it.");
    }

    private void RemoveTrack(SDPMediaTypesEnum kind)
    {
        IEnumerable<MediaStream> streams = kind switch
        {
            SDPMediaTypesEnum.audio => Session.AudioStreamList,
            SDPMediaTypesEnum.video => Session.VideoStreamList,
            _ => Session.TextStreamList,
        };
        var stream = streams.LastOrDefault(x => x.LocalTrack != null)
            ?? throw new SdpLabException($"{Whose} side has no {kind} track to remove.");

        Session.removeTrack(stream.LocalTrack);
        Say($"{Whose} side removed its {kind} track ({kind} {stream.Index}): the next offer has the m-line without it.");
    }

    /// <summary>What can be changed on this side now, for its next offer or answer.</summary>
    /// <param name="isOneExchange">Whether there's only the one exchange to come, which the far end offers: what
    /// needs an offer of ours is left out.</param>
    public IEnumerable<SdpLabAction> Actions(bool isOneExchange = false)
    {
        foreach (var choice in SdpLab.DirectionChoices(Session, Name))
        {
            yield return choice;
        }

        yield return new SdpLabAction("add-track", "Add audio", Name) { Kind = "audio" };
        yield return new SdpLabAction("add-track", "Add video", Name) { Kind = "video" };

        foreach (var (kind, streams) in new (string, IEnumerable<MediaStream>)[] { ("audio", Session.AudioStreamList), ("video", Session.VideoStreamList) })
        {
            if (streams.Any(x => x.LocalTrack != null))
            {
                yield return new SdpLabAction("remove-track", $"Remove {kind}", Name) { Kind = kind };
            }
        }

        if (Session is not RTCPeerConnection pc)
        {
            yield break;
        }

        foreach (var kind in new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video })
        {
            var transceiver = pc.getTransceivers().FirstOrDefault(x => x.kind == kind && x.Stream.LocalTrack != null);
            var codecs = transceiver != null ? Codecs(transceiver) : new List<SDPAudioVideoMediaFormat>();

            if (codecs.Count > 1)
            {
                var preferred = Session.GetMediaSnapshot().Streams
                    .FirstOrDefault(x => x.Kind == kind && x.Index == transceiver!.Stream.Index)?.CodecPreferences?.FirstOrDefault();
                yield return new SdpLabAction("prefer", $"{kind} codec first", Name)
                {
                    Kind = kind.ToString(),
                    Choices = codecs.Select(x => x.Name()).Distinct().ToList(),
                    Value = preferred?.Rtpmap?.Split('/')[0] ?? codecs[0].Name(),
                    Title = $"setCodecPreferences on the first {kind} transceiver: the codec first, the rest after it. It doesn't start an exchange.",
                };
            }
        }

        if (!isOneExchange)
        {
            yield return new SdpLabAction("restart-ice", "Restart ICE", Name);
            yield return new SdpLabAction("data-channel", "Add a data channel", Name);
        }
    }
}
