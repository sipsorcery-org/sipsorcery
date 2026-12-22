//-----------------------------------------------------------------------------
// Filename: SdpWhatIf.cs
//
// Description: What SIPSorcery makes of an offer and an answer that weren't
// exchanged as they are: one edited on the inspector page, or two from
// different exchanges of a trace. A new session is given the streams our SDP
// has, takes their SDP, and says how that went, with the standards checks on
// the two texts. Nothing is sent, and a live session isn't touched.
//
// Our SDP can't be set as it is: what a session sets as its own is what it
// created (W3C WebRTC section 4.4.2). So the session stands in for the one that
// sent it, with its kinds, formats and directions, and the checks read the text.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created, for the inspector's four lanes.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Cli.Commands.Sdp;

/// <summary>What came of the two SDPs, as a trace has it for a description.</summary>
/// <param name="Result">The result of setting their SDP.</param>
/// <param name="FailureReason">Why it failed, if it did.</param>
/// <param name="Marks">The standards marks on the two SDPs.</param>
/// <param name="Snapshot">The session's streams after it.</param>
internal sealed record SdpWhatIfResult(SetDescriptionResultEnum Result, string? FailureReason, IReadOnlyList<string> Marks, MediaSessionSnapshot? Snapshot);

internal static partial class SdpWhatIf
{
    [GeneratedRegex(@"^a=(sendonly|recvonly)(?=\r?$)", RegexOptions.Multiline)]
    private static partial Regex OneWayRegex();

    /// <summary>
    /// The page's request: { webRtc, weOffer, ours, theirs }, the last two each an SDP.
    /// </summary>
    public static Task<JsonObject> NegotiateAsync(JsonObject request)
    {
        var ours = Text(request, "ours");
        var theirs = Text(request, "theirs");
        var result = Negotiate(ours, theirs, Flag(request, "weOffer"), Flag(request, "webRtc"));

        return Task.FromResult(JsonSerializer.SerializeToNode(result, SdpTraceFormat.JsonOptions)!.AsObject());
    }

    /// <param name="ourSdp">Our offer or answer.</param>
    /// <param name="theirSdp">Theirs.</param>
    /// <param name="weOffer">Whether ours is the offer.</param>
    /// <param name="webRtc">Whether our session is an RTCPeerConnection, or an RTPSession.</param>
    public static SdpWhatIfResult Negotiate(string ourSdp, string theirSdp, bool weOffer, bool webRtc)
    {
        if (Parse(ourSdp, out var ours) is string oursWrong)
        {
            return Refused($"Our SDP can't be read: {oursWrong}");
        }

        if (Parse(theirSdp, out var theirs) is string theirsWrong)
        {
            return Refused($"Their SDP can't be read: {theirsWrong}");
        }

        using var runner = new SdpSessionRunner("what if", CreateSession(ours!, ourSdp, weOffer, webRtc));

        if (weOffer)
        {
            if (ours!.Media.Any(IsClosed))
            {
                TakeOurLines(runner, ours, ourSdp);
            }

            runner.Offer();

            if (Last(runner) is { Result: not SetDescriptionResultEnum.OK } offer)
            {
                return Refused($"A session with our SDP's streams couldn't offer them: {offer.FailureReason ?? offer.Result?.ToString()}");
            }
        }

        var result = runner.Remote(weOffer ? "their answer" : "their offer", weOffer ? SdpType.answer : SdpType.offer, theirSdp);
        var reason = Last(runner).FailureReason;

        if (result == SetDescriptionResultEnum.OK && !weOffer)
        {
            runner.Answer();
        }

        return new SdpWhatIfResult(result, reason, Check(ourSdp, theirSdp, ours!, theirs!, weOffer, webRtc, result), runner.Session.GetMediaSnapshot());
    }

    private static SdpWhatIfResult Refused(string reason) => new(SetDescriptionResultEnum.Error, reason, Array.Empty<string>(), null);

    private static SdpRunStep Last(SdpSessionRunner runner) => runner.Steps[runner.Steps.Count - 1];

    /// <summary>Reads an SDP: what's wrong if it can't be.</summary>
    private static string? Parse(string text, out SDP? sdp)
    {
        sdp = null;

        try
        {
            sdp = SDP.ParseSDPDescription(text);
        }
        catch (Exception excp)
        {
            // The parser throws what its parts do (a FormatException, an ApplicationException, ...): all of them mean this.
            return excp.Message;
        }

        return sdp == null ? "it's empty." : sdp.Media.Count == 0 ? "it has no m= line." : null;
    }

    /// <summary>
    /// A session with the streams of our SDP: a track for each m-line that's open, with its formats and direction.
    /// </summary>
    private static RTPSession CreateSession(SDP ours, string text, bool weOffer, bool webRtc)
    {
        RTPSession session;

        if (webRtc)
        {
            session = new RTCPeerConnection(new RTCConfiguration { X_BindAddress = IPAddress.Loopback });
        }
        else
        {
            session = new RTPSession(new RtpSessionConfig
            {
                IsMediaMultiplexed = ours.Group?.StartsWith("BUNDLE", StringComparison.Ordinal) == true,
                IsRtcpMultiplexed = text.Contains("a=rtcp-mux", StringComparison.Ordinal),
                RtpSecureMediaOption = !ours.Media.Any(x => x.SecurityDescriptions.Count > 0) ? RtpSecureMediaOptionEnum.None
                    : ours.Media.Any(x => x.Transport?.Contains("SAVP", StringComparison.Ordinal) == true) ? RtpSecureMediaOptionEnum.SdpCryptoNegotiation
                    : RtpSecureMediaOptionEnum.SdpCryptoBestEffort,
                BindAddress = IPAddress.Loopback,
            });
        }

        foreach (var media in ours.Media.Where(x => !IsClosed(x)))
        {
            if (media.Media is SDPMediaTypesEnum.audio or SDPMediaTypesEnum.video or SDPMediaTypesEnum.text)
            {
                // The track adds telephone events itself.
                var formats = media.MediaFormats.Values.Where(x => !string.Equals(x.Name(), "telephone-event", StringComparison.OrdinalIgnoreCase)).ToList();

                if (formats.Count > 0)
                {
                    session.addTrack(new MediaStreamTrack(media.Media, false, formats, media.MediaStreamStatus ?? MediaStreamStatusEnum.SendRecv));
                }
            }
            else if (weOffer && media.Media == SDPMediaTypesEnum.application && session is RTCPeerConnection pc)
            {
                _ = pc.createDataChannel("data");
            }
        }

        return session;
    }

    /// <summary>
    /// Gives the session our SDP's m-lines, in their places, for an offer with one closed: a session has a closed
    /// m-line from an exchange before (RFC 3264 section 8.2), so this makes that exchange, with our own SDP as their
    /// offer. A one-way direction is turned round, for the session to have it the way our SDP does.
    /// </summary>
    private static void TakeOurLines(SdpSessionRunner runner, SDP ours, string text)
    {
        var mirrored = OneWayRegex().Replace(text, x => x.Groups[1].Value == "sendonly" ? "a=recvonly" : "a=sendonly");

        if (runner.Remote("the lines of our SDP", SdpType.offer, mirrored) == SetDescriptionResultEnum.OK)
        {
            runner.Answer();
        }
    }

    /// <summary>Port 0, and not for being bundle-only (RFC 9143 section 6).</summary>
    private static bool IsClosed(SDPMediaAnnouncement media)
        => media.Port == 0 && !media.ExtraMediaAttributes.Any(x => x.Contains("bundle-only", StringComparison.Ordinal));

    /// <summary>
    /// The checks a trace has on each side's SDP (SdpSessionRunner) that need only the two texts: a first exchange has
    /// no SDP before it to check a new one against.
    /// </summary>
    private static List<string> Check(string ourSdp, string theirSdp, SDP ours, SDP theirs, bool weOffer, bool webRtc, SetDescriptionResultEnum result)
    {
        var marks = SdpChecks.CheckH264PacketizationMode(ours, weOffer ? "our offer" : "our answer");

        if (!weOffer)
        {
            marks.AddRange(SdpChecks.CheckIncompatibleOffer(theirSdp, result, webRtc));
        }

        if (result == SetDescriptionResultEnum.OK)
        {
            marks.AddRange(SdpChecks.CheckParsed(theirSdp, theirs));

            if (webRtc)
            {
                marks.AddRange(SdpChecks.CheckFingerprints(theirs));

                if (weOffer)
                {
                    marks.AddRange(SdpChecks.CheckRemoteAnswer(ours, theirs));
                }
            }
        }

        marks.AddRange(weOffer
            ? SdpChecks.CheckAnswer(ours, theirSdp, webRtc, SdpSide.Theirs)
            : SdpChecks.CheckAnswer(theirs, ourSdp, webRtc, SdpSide.Ours));

        return marks;
    }

    private static string Text(JsonObject request, string name)
        => request[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : throw new SdpLabException($"The request has no {name}.");

    private static bool Flag(JsonObject request, string name)
        => request[name] is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag : throw new SdpLabException($"The request has no {name}.");
}
