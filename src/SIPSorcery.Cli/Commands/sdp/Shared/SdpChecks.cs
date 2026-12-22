//-----------------------------------------------------------------------------
// Filename: SdpChecks.cs
//
// Description: The standards checks of sdp explain and the SDP negotiation
// golden tests. Each marks an offer, an answer or a description set that
// breaks a SIP, SDP or WebRTC standard, with the clause and what's wrong.
//
// A mark on SIPSorcery's side starts with the conflict's number from section
// 1.6 of docs/sdp-negotiation-refactor.md (S1 to S19), or "new" for one the
// plan doesn't list. The checks of an offer or answer also run on the far
// end's: a mark on their side starts with "theirs" in place of the number,
// since the numbers are SIPSorcery's conflicts.
//
// The unit tests compile this file from here (a linked file in
// SIPSorcery.UnitTests.csproj), so the CLI and the golden transcripts check
// the same things.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created, in the unit tests' SdpGolden.cs.
// 21 Dec 2026  Aaron Clauson   Moved to the CLI for sdp explain, and run on the far end's SDP too.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using SIPSorcery.Net;

namespace SIPSorcery.Cli.Commands.Sdp
{
    /// <summary>
    /// Whose SDP a check looks at.
    /// </summary>
    internal enum SdpSide
    {
        /// <summary>SIPSorcery's: a mark starts with the conflict's number, or "new".</summary>
        Ours,

        /// <summary>The far end's: a mark starts with "theirs".</summary>
        Theirs,
    }

    /// <summary>
    /// Checks offers, answers and description sets against the standards, each returning its marks.
    /// </summary>
    internal static class SdpChecks
    {
        /// <summary>
        /// Checks an answer against the offer it answers, for the conflicts listed in section 1.6 of the
        /// refactor plan that can be seen in the two SDPs: ours to their offer, or theirs to ours.
        /// </summary>
        public static List<string> CheckAnswer(SDP offer, string answerText, bool webRtc, SdpSide side)
        {
            var marks = new List<string>();
            var answer = SDP.ParseSDPDescription(answerText);
            var answerLines = MediaLines(answerText);

            // A SIP far end that doesn't support grouping leaves a=mid out of its answer (RFC 5888 section 9.2), and
            // SIP doesn't require it: only an answer with some a=mid has to echo the offer's.
            bool answersWithoutMids = side == SdpSide.Theirs && !webRtc && answer.Media.All(x => string.IsNullOrEmpty(x.MediaID));

            if (answer.Media.Count != offer.Media.Count)
            {
                marks.Add(Mark(side, "S2", $"RFC 3264 section 6: the answer has {answer.Media.Count} m= lines, the offer {offer.Media.Count}."));
            }

            var offerBundle = offer.Group != null && offer.Group.StartsWith("BUNDLE", StringComparison.Ordinal)
                ? offer.Group.Substring("BUNDLE".Length).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList()
                : new List<string>();

            if (webRtc && offerBundle.Count > 0 && answer.Media.Count == offer.Media.Count)
            {
                int tagged = offer.Media.FindIndex(x => x.MediaID == offerBundle[0]);
                if (tagged >= 0 && IsRtp(offer.Media[tagged]) && offer.Media[tagged].Port != 0 && answer.Media[tagged].Port == 0)
                {
                    for (int i = 0; i < answer.Media.Count; i++)
                    {
                        if (answer.Media[i].Port != 0 && offerBundle.Contains(offer.Media[i].MediaID))
                        {
                            marks.Add(Mark(side, "S5", $"RFC 9429 section 5.3.1: the BUNDLE group's tagged m= line {tagged} is rejected, and m= line {i} in the group is accepted."));
                        }
                    }
                }
            }

            for (int i = 0; i < Math.Min(answer.Media.Count, offer.Media.Count); i++)
            {
                var offered = offer.Media[i];
                var answered = answer.Media[i];

                if (MediaType(answered) != MediaType(offered))
                {
                    marks.Add(Mark(side, "S2", $"RFC 3264 section 6.1: m= line {i} is {MediaType(answered)} in the answer, {MediaType(offered)} in the offer."));
                    continue;
                }

                if (webRtc && answered.Transport != offered.Transport)
                {
                    marks.Add(Mark(side, "S4", $"RFC 9429 section 5.3.1: m= line {i} has protocol {answered.Transport}, the offer {offered.Transport}."));
                }

                // Port zero on an m-line in the BUNDLE group is bundle-only (RFC 9143 section 6).
                if (offered.Port == 0 && answered.Port != 0 && !offerBundle.Contains(offered.MediaID))
                {
                    marks.Add(Mark(side, "S3", $"RFC 3264 section 8.2: m= line {i} is offered with port 0 and answered with port {answered.Port}."));
                }

                if (answered.Port == 0 && i < answerLines.Count && answerLines[i].Length < 4)
                {
                    marks.Add(Mark(side, "S3", $"RFC 3264 section 6: rejected m= line {i} has no format."));
                }

                if (answered.Port != 0 && offered.Port != 0 &&
                    (offered.Transport == "RTP/SAVP" || offered.Transport == "RTP/SAVPF") &&
                    offered.SecurityDescriptions.Count > 0 && answered.SecurityDescriptions.Count == 0)
                {
                    marks.Add(Mark(side, "S14", $"RFC 4568 section 7.1.2: m= line {i} is offered {offered.Transport} with a=crypto and accepted ({answered.Transport}) with none, rather than rejected."));
                }

                if (answered.Port != 0 && answered.Media == SDPMediaTypesEnum.audio)
                {
                    var formats = answered.MediaFormats.Values.ToList();
                    var events = formats.Where(x => IsCodec(x, "telephone-event")).ToList();
                    var audio = formats.FirstOrDefault(x => !IsCodec(x, "telephone-event") && !IsCodec(x, "CN") && !IsCodec(x, "red"));

                    foreach (var ev in events.Where(x => audio.Rtpmap != null && ClockRate(x) != ClockRate(audio)))
                    {
                        marks.Add(Mark(side, "S16", $"RFC 4733 section 2.1: m= line {i} answers {ev.Rtpmap} with {audio.Rtpmap} first; events 'MUST use the same ... timestamp base as the regular audio channel'."));
                    }
                }

                if (answered.Port != 0 && offered.Port != 0 && IsRtp(offered))
                {
                    var common = answered.MediaFormats.Values.Where(a => offered.MediaFormats.Values.Any(o => SameCodec(o, a))).ToList();

                    if (common.Count == 0)
                    {
                        marks.Add(Mark(side, "S3", $"RFC 3264 section 6.1, RFC 9429 section 5.3.1: m= line {i} is accepted with no format in common with the offer."));
                    }

                    foreach (var format in common)
                    {
                        var offeredFormat = offered.MediaFormats.Values.First(o => SameCodec(o, format));
                        if (!offered.MediaFormats.ContainsKey(format.ID) || !SameCodec(offered.MediaFormats[format.ID], format))
                        {
                            marks.Add(Mark(side, "new", $"RFC 3264 section 6.1 (SHOULD): m= line {i} answers {format.Rtpmap} as {format.ID}, the offer has it as {offeredFormat.ID}."));
                        }
                    }

                    marks.AddRange(CheckRtx(answered, $"m= line {i} of the answer", side));
                }

                if (answered.Port != 0 && offered.Port != 0)
                {
                    if (IsRtp(offered))
                    {
                        var offeredWay = offered.MediaStreamStatus ?? offer.SessionMediaStreamStatus ?? MediaStreamStatusEnum.SendRecv;
                        var answeredWay = answered.MediaStreamStatus ?? answer.SessionMediaStreamStatus ?? MediaStreamStatusEnum.SendRecv;

                        if (!CanAnswer(offeredWay, answeredWay))
                        {
                            marks.Add(Mark(side, "new", $"RFC 3264 section 6.1: m= line {i} is offered {Name(offeredWay)} and answered {Name(answeredWay)}."));
                        }
                    }

                    if (SetupOf(answered, answer) is IceRolesEnum answeredRole)
                    {
                        if (answeredRole == IceRolesEnum.actpass)
                        {
                            marks.Add(Mark(side, "new", $"RFC 5763 section 5: m= line {i} is answered a=setup:actpass, and an answer has to choose active or passive."));
                        }
                        else if (SetupOf(offered, offer) == answeredRole)
                        {
                            marks.Add(Mark(side, "new", $"RFC 4145 section 4.1: m= line {i} is a=setup:{answeredRole} in the offer and the answer, so DTLS can't start."));
                        }
                    }
                }

                if (!answersWithoutMids &&
                    (string.IsNullOrEmpty(offered.MediaID) != string.IsNullOrEmpty(answered.MediaID) ||
                    (!string.IsNullOrEmpty(offered.MediaID) && offered.MediaID != answered.MediaID)))
                {
                    marks.Add(Mark(side, "S5", $"RFC 9429 section 5.3.1: m= line {i} has a=mid '{answered.MediaID}' in the answer, '{offered.MediaID}' in the offer."));
                }
            }

            foreach (var duplicate in answer.Media.Where(x => !string.IsNullOrEmpty(x.MediaID)).GroupBy(x => x.MediaID).Where(x => x.Count() > 1))
            {
                marks.Add(Mark(side, "S5", $"RFC 5888 section 4: the answer has a=mid '{duplicate.Key}' on {duplicate.Count()} m= lines; it MUST be unique."));
            }

            if (!string.IsNullOrEmpty(answer.Group))
            {
                if (offer.Media.Any(x => string.IsNullOrEmpty(x.MediaID)))
                {
                    marks.Add(Mark(side, "S5", $"RFC 5888 section 6: the answer groups m= lines ('{answer.Group}') though an offer m= line has no a=mid."));
                }

                var tags = answer.Group.Split(' ').Skip(1).ToList();

                if (tags.Any(string.IsNullOrEmpty))
                {
                    marks.Add(Mark(side, "S5", $"RFC 5888 section 5: the answer's group '{answer.Group}' has an empty identification tag."));
                }

                foreach (var tag in tags.Where(x => !string.IsNullOrEmpty(x)))
                {
                    if (answer.Media.Any(x => x.MediaID == tag && x.Port == 0))
                    {
                        marks.Add(Mark(side, "S5", $"RFC 9143 section 7.3.3: the answer's BUNDLE group has '{tag}', an m= line it rejects."));
                    }
                }
            }

            return marks;
        }

        /// <summary>
        /// Whether an offered direction can have an answered one: what the answer sends the offer has to receive, and
        /// what it receives the offer has to send (RFC 3264 section 6.1).
        /// </summary>
        private static bool CanAnswer(MediaStreamStatusEnum offered, MediaStreamStatusEnum answered)
        {
            bool answerSends = answered == MediaStreamStatusEnum.SendRecv || answered == MediaStreamStatusEnum.SendOnly;
            bool answerReceives = answered == MediaStreamStatusEnum.SendRecv || answered == MediaStreamStatusEnum.RecvOnly;
            bool offerSends = offered == MediaStreamStatusEnum.SendRecv || offered == MediaStreamStatusEnum.SendOnly;
            bool offerReceives = offered == MediaStreamStatusEnum.SendRecv || offered == MediaStreamStatusEnum.RecvOnly;

            return (!answerSends || offerReceives) && (!answerReceives || offerSends);
        }

        private static string Name(MediaStreamStatusEnum status) => status.ToString().ToLowerInvariant();

        /// <summary>An m= line's a=setup, its own or the session's, or null if there's none.</summary>
        private static IceRolesEnum? SetupOf(SDPMediaAnnouncement media, SDP sdp) => media.IceRole ?? sdp.IceRole;

        /// <summary>
        /// Checks the H.264 formats of an offer or answer of ours say packetization mode 1, the only one
        /// SIPSorcery sends: it fragments with FU-A, which mode 0 doesn't allow (S18, RFC 6184 section 6.2), and
        /// without packetization-mode it's mode 0 (section 8.1). Rejected m= lines don't count. Ours only: the far
        /// end's mode is what it can receive, and mode 0 is allowed.
        /// </summary>
        public static List<string> CheckH264PacketizationMode(SDP ours, string what)
        {
            var marks = new List<string>();

            for (int i = 0; i < ours.Media.Count; i++)
            {
                if (ours.Media[i].Port == 0)
                {
                    continue;
                }

                foreach (var format in ours.Media[i].MediaFormats.Values.Where(x => IsCodec(x, "H264")))
                {
                    var mode = (format.Fmtp ?? string.Empty).Split(';')
                        .Select(x => x.Split('='))
                        .Where(x => x.Length == 2 && x[0].Trim().Equals("packetization-mode", StringComparison.OrdinalIgnoreCase))
                        .Select(x => x[1].Trim())
                        .LastOrDefault() ?? "0";

                    if (mode != "1")
                    {
                        marks.Add($"S18 RFC 6184 section 6.2: m= line {i} of {what} has H.264 {format.ID} in packetization mode {mode}, where FUs MUST NOT be used, and we send FU-A.");
                    }
                }
            }

            return marks;
        }

        /// <summary>
        /// Checks a new offer against the same side's last SDP in the session: RFC 3264 section 8 keeps every
        /// m= line, in its place and of its type, rejected ones with port 0 (S12 for ours).
        /// </summary>
        public static List<string> CheckReoffer(SDP previous, SDP offer, SdpSide side)
        {
            var marks = new List<string>();
            var whose = side == SdpSide.Ours ? "our" : "their";

            if (offer.Media.Count < previous.Media.Count)
            {
                marks.Add(Mark(side, "S12", $"RFC 3264 section 8: {whose} offer has {offer.Media.Count} m= lines, {whose} last SDP {previous.Media.Count}; deleted streams MUST NOT be removed."));
            }

            for (int i = 0; i < Math.Min(offer.Media.Count, previous.Media.Count); i++)
            {
                if (MediaType(offer.Media[i]) != MediaType(previous.Media[i]))
                {
                    marks.Add(Mark(side, "S12", $"RFC 3264 section 8: m= line {i} is {MediaType(offer.Media[i])} in {whose} offer, {MediaType(previous.Media[i])} in {whose} last SDP."));
                }
            }

            for (int i = 0; i < offer.Media.Count; i++)
            {
                if (offer.Media[i].Port != 0 && IsRtp(offer.Media[i]))
                {
                    marks.AddRange(CheckRtx(offer.Media[i], $"m= line {i} of {whose} offer", side));
                }
            }

            return marks;
        }

        /// <summary>
        /// Each rtx format of an m= line has an apt naming another format of the line (RFC 4588 section 8.1:
        /// apt "MUST be used to map the retransmission payload type to the associated original stream payload
        /// type"). Chrome refuses a description with an rtx whose apt isn't on the line.
        /// </summary>
        private static List<string> CheckRtx(SDPMediaAnnouncement announcement, string where, SdpSide side)
        {
            var marks = new List<string>();

            foreach (var rtx in announcement.MediaFormats.Values.Where(x => IsCodec(x, "rtx")))
            {
                var apt = (rtx.Fmtp ?? string.Empty).Split(';')
                    .Select(x => x.Split('='))
                    .Where(x => x.Length == 2 && x[0].Trim().Equals("apt", StringComparison.OrdinalIgnoreCase))
                    .Select(x => x[1].Trim())
                    .FirstOrDefault();

                if (!int.TryParse(apt, out var id) || !announcement.MediaFormats.TryGetValue(id, out var original) || IsCodec(original, "rtx"))
                {
                    marks.Add(Mark(side, "new", $"RFC 4588 section 8.1 (MUST): {where} has rtx {rtx.ID} with apt={apt ?? "none"}, which isn't a format of the line."));
                }
            }

            return marks;
        }

        /// <summary>
        /// Checks a remote answer we accepted against our offer (S11, RFC 9429 section 5.8.3 and 5.11): the marks
        /// are ours, for accepting it.
        /// </summary>
        public static List<string> CheckRemoteAnswer(SDP offer, SDP answer)
        {
            var marks = new List<string>();

            if (answer.Media.Count != offer.Media.Count)
            {
                marks.Add($"S11 RFC 9429 section 5.8.3: the answer has {answer.Media.Count} m= lines, our offer {offer.Media.Count}, and it was accepted.");
            }

            for (int i = 0; i < Math.Min(answer.Media.Count, offer.Media.Count); i++)
            {
                var offered = offer.Media[i];
                var answered = answer.Media[i];

                if (MediaType(answered) != MediaType(offered))
                {
                    marks.Add($"S11 RFC 9429 section 5.8.3: m= line {i} is {MediaType(answered)} in the answer, {MediaType(offered)} in our offer, and it was accepted.");
                    continue;
                }

                if (answered.Transport != offered.Transport)
                {
                    marks.Add($"S11 RFC 9429 section 5.8.3: m= line {i} has protocol {answered.Transport} in the answer, {offered.Transport} in our offer, and it was accepted.");
                }

                foreach (var format in answered.MediaFormats.Values.Where(x => x.Kind == SDPMediaTypesEnum.video))
                {
                    var ours = offered.MediaFormats.Values.Where(o => SameCodec(o, format)).ToList();
                    var extra = format.SupportedRtcpFeedbackMessages.Where(fb => !ours.Any(o => o.SupportedRtcpFeedbackMessages.Contains(fb))).ToList();

                    if (ours.Count > 0 && extra.Count > 0)
                    {
                        marks.Add($"S11 RFC 9429 section 5.11: m= line {i} answers {format.Rtpmap} with feedback our offer didn't have ({string.Join(", ", extra)}), and it was accepted.");
                    }
                }
            }

            return marks;
        }

        /// <summary>
        /// The m= lines in an SDP's text the parser didn't keep (S6, RFC 9429 section 5.8).
        /// </summary>
        public static List<string> CheckParsed(string sdpText, SDP? parsed)
        {
            var marks = new List<string>();
            var lines = sdpText.Replace("\r\n", "\n").Split('\n').Count(x => x.StartsWith("m=", StringComparison.Ordinal));

            if (parsed != null && lines != parsed.Media.Count)
            {
                marks.Add($"S6 RFC 9429 section 5.8: the description has {lines} m= lines, the parser kept {parsed.Media.Count}, and it was accepted.");
            }

            return marks;
        }

        /// <summary>
        /// A remote offer that failed because one of its streams had no format in common, where it should have been
        /// rejected with port 0 and the rest answered (S3). A SIP offer with one stream may fail.
        /// </summary>
        public static List<string> CheckIncompatibleOffer(string sdpText, SetDescriptionResultEnum result, bool webRtc)
        {
            var marks = new List<string>();

            if (result == SetDescriptionResultEnum.AudioIncompatible ||
                result == SetDescriptionResultEnum.VideoIncompatible ||
                result == SetDescriptionResultEnum.TextIncompatible)
            {
                var lines = MediaLines(sdpText);
                if (webRtc || lines.Count(x => x.Length > 1 && x[1] != "0") > 1)
                {
                    marks.Add($"S3 RFC 3264 section 6, RFC 9429 section 5.3.1: a stream with no format in common fails the whole offer ({result}) rather than being rejected with port 0.");
                }
            }

            return marks;
        }

        /// <summary>
        /// Whether a remote description of a type is allowed in a signalling state: RFC 9429 section 5.6, with
        /// an offer in have-local-offer rolling ours back (W3C WebRTC section 4.4.2) and a rollback only with an
        /// offer outstanding (W3C WebRTC section 4.4.1.4).
        /// </summary>
        public static bool IsRemoteAllowed(RTCSdpType type, RTCSignalingState state)
        {
            switch (type)
            {
                case RTCSdpType.offer:
                    return state == RTCSignalingState.stable || state == RTCSignalingState.have_remote_offer || state == RTCSignalingState.have_local_offer;
                case RTCSdpType.rollback:
                    return state == RTCSignalingState.have_local_offer || state == RTCSignalingState.have_remote_offer;
                default:
                    return state == RTCSignalingState.have_local_offer || state == RTCSignalingState.have_remote_pranswer;
            }
        }

        /// <summary>
        /// A remote description accepted in a signalling state where it isn't allowed, or refused where it is (S10).
        /// </summary>
        public static List<string> CheckRemoteSignalling(RTCSdpType type, RTCSignalingState stateBefore, SetDescriptionResultEnum result)
        {
            var marks = new List<string>();
            bool allowed = IsRemoteAllowed(type, stateBefore);
            bool refusedForState = result == SetDescriptionResultEnum.WrongSignalingState ||
                result == SetDescriptionResultEnum.WrongSdpTypeOfferAfterOffer;

            if (result == SetDescriptionResultEnum.OK && !allowed)
            {
                marks.Add($"S10 RFC 9429 section 5.6: a remote {type} was accepted in {stateBefore}.");
            }
            else if (allowed && refusedForState && type == RTCSdpType.offer && stateBefore == RTCSignalingState.have_local_offer)
            {
                marks.Add("S10 W3C WebRTC section 4.4.2: an offer in have-local-offer is refused rather than rolling back our offer first.");
            }
            else if (allowed && refusedForState)
            {
                marks.Add($"S10 RFC 9429 section 5.6: a remote {type} was refused in {stateBefore}, where it's allowed.");
            }

            return marks;
        }

        /// <summary>
        /// The W3C rules for a peer connection's descriptions (W3C WebRTC section 4.4.1, RFC 9429 sections
        /// 4.1.13 to 4.1.16): local and remote are the pending one if there is one, else the current one. Only
        /// stable has neither pending; an offer stays pending under a provisional answer to it.
        /// </summary>
        public static List<string> CheckSignalling(RTCPeerConnection pc)
        {
            var marks = new List<string>();
            var state = pc.signalingState;

            if (pc.localDescription != (pc.pendingLocalDescription ?? pc.currentLocalDescription) ||
                pc.remoteDescription != (pc.pendingRemoteDescription ?? pc.currentRemoteDescription))
            {
                marks.Add("S10 W3C WebRTC section 4.4.1: localDescription or remoteDescription isn't the pending description, or else the current one.");
            }

            if (state != RTCSignalingState.closed)
            {
                bool localPending = state == RTCSignalingState.have_local_offer || state == RTCSignalingState.have_local_pranswer ||
                    state == RTCSignalingState.have_remote_pranswer;
                bool remotePending = state == RTCSignalingState.have_remote_offer || state == RTCSignalingState.have_remote_pranswer ||
                    state == RTCSignalingState.have_local_pranswer;

                if ((pc.pendingLocalDescription != null) != localPending)
                {
                    marks.Add($"S10 RFC 9429 section 4.1.14: in {state} there's {(localPending ? "no" : "a")} pending local description.");
                }

                if ((pc.pendingRemoteDescription != null) != remotePending)
                {
                    marks.Add($"S10 RFC 9429 section 4.1.16: in {state} there's {(remotePending ? "no" : "a")} pending remote description.");
                }
            }

            return marks;
        }

        /// <summary>
        /// The DTLS fingerprints of a description we accepted that aren't hex bytes separated by colons
        /// (S15, RFC 8122 section 5, RFC 9429 section 5.8).
        /// </summary>
        public static List<string> CheckFingerprints(SDP sdp)
        {
            var marks = new List<string>();
            var fingerprints = new[] { sdp.DtlsFingerprint }.Concat(sdp.Media.Select(x => x.DtlsFingerprint))
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct();

            foreach (var fingerprint in fingerprints)
            {
                var fields = fingerprint.Trim().Split(' ');
                if (fields.Length != 2 || !Regex.IsMatch(fields[1], "^[0-9A-Fa-f]{2}(:[0-9A-Fa-f]{2})*$"))
                {
                    marks.Add($"S15 RFC 8122 section 5, RFC 9429 section 5.8: the fingerprint '{fingerprint.Trim()}' isn't hex bytes separated by colons, and it was accepted.");
                }
            }

            return marks;
        }

        /// <summary>
        /// The fields of each m= line of an SDP's text, in order.
        /// </summary>
        public static List<string[]> MediaLines(string sdpText)
            => sdpText.Replace("\r\n", "\n").Split('\n')
                .Where(x => x.StartsWith("m=", StringComparison.Ordinal))
                .Select(x => x.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
                .ToList();

        /// <summary>
        /// A mark: for our SDP, the conflict's number ("S2", or "new" for one the refactor plan doesn't list) and
        /// the text; for the far end's, "theirs" and the text.
        /// </summary>
        internal static string Mark(SdpSide side, string conflict, string text)
            => (side == SdpSide.Ours ? conflict : "theirs") + " " + text;

        private static bool IsRtp(SDPMediaAnnouncement announcement)
            => announcement.Media == SDPMediaTypesEnum.audio || announcement.Media == SDPMediaTypesEnum.video || announcement.Media == SDPMediaTypesEnum.text;

        private static bool IsCodec(SDPAudioVideoMediaFormat format, string name)
            => format.Rtpmap != null && format.Rtpmap.Split('/')[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase);

        private static string? ClockRate(SDPAudioVideoMediaFormat format)
        {
            var fields = format.Rtpmap?.Split('/');
            return fields != null && fields.Length > 1 ? fields[1].Trim() : null;
        }

        private static bool SameCodec(SDPAudioVideoMediaFormat a, SDPAudioVideoMediaFormat b)
        {
            if (a.Rtpmap == null || b.Rtpmap == null)
            {
                return a.ID == b.ID && a.Rtpmap == b.Rtpmap;
            }

            var x = a.Rtpmap.Split('/');
            var y = b.Rtpmap.Split('/');

            return string.Equals(x[0].Trim(), y[0].Trim(), StringComparison.OrdinalIgnoreCase) &&
                (x.Length < 2 || y.Length < 2 || x[1].Trim() == y[1].Trim());
        }

        /// <summary>
        /// An m= line's kind as its text has it: for a kind the library doesn't know, the name the line gave, which the
        /// announcement keeps only for writing its m= line.
        /// </summary>
        private static string MediaType(SDPMediaAnnouncement announcement)
        {
            if (announcement.Media != SDPMediaTypesEnum.invalid)
            {
                return announcement.Media.ToString();
            }

            var builder = new StringBuilder();
            announcement.WriteString(builder);
            var mLine = builder.ToString();
            int end = mLine.IndexOf(' ');

            return mLine.StartsWith("m=", StringComparison.Ordinal) && end > 2 ? mLine.Substring(2, end - 2) : announcement.Media.ToString();
        }
    }

    /// <summary>
    /// Keeps the codec each payload type number was given in one side's SDPs in a session, to check that none
    /// changes (S13 for ours, RFC 3264 section 8.3.2). Numbers are kept per m= line kind and position, since each
    /// m= line has its own unless they're bundled.
    /// </summary>
    internal sealed class PayloadTypeTracker
    {
        private readonly Dictionary<string, string> _bindings = new Dictionary<string, string>();
        private readonly SdpSide _side;

        public PayloadTypeTracker(SdpSide side)
        {
            _side = side;
        }

        public List<string> Add(SDP sdp)
        {
            var marks = new List<string>();
            var counts = new Dictionary<SDPMediaTypesEnum, int>();

            foreach (var announcement in sdp.Media.Where(x => x.Port != 0))
            {
                counts.TryGetValue(announcement.Media, out var index);
                counts[announcement.Media] = index + 1;

                foreach (var format in announcement.MediaFormats.Values)
                {
                    var key = $"{announcement.Media}[{index}] {format.ID}";
                    var codec = format.Rtpmap?.Trim();

                    if (codec == null)
                    {
                        continue;
                    }

                    if (_bindings.TryGetValue(key, out var earlier) && !string.Equals(earlier, codec, StringComparison.OrdinalIgnoreCase))
                    {
                        marks.Add(SdpChecks.Mark(_side, "S13", $"RFC 3264 section 8.3.2: payload type {format.ID} on {announcement.Media}[{index}] was {earlier}, now {codec}."));
                    }

                    _bindings[key] = codec;
                }
            }

            return marks;
        }
    }

    /// <summary>
    /// Diffs two snapshots line by line, for a failed description that changed the session (S1).
    /// </summary>
    internal static class SnapshotDiff
    {
        public static List<string> Changes(string before, string after)
        {
            var beforeLines = before.Split('\n');
            var afterLines = after.Split('\n');
            var changes = new List<string>();

            for (int i = 0; i < Math.Max(beforeLines.Length, afterLines.Length); i++)
            {
                var was = i < beforeLines.Length ? beforeLines[i] : string.Empty;
                var now = i < afterLines.Length ? afterLines[i] : string.Empty;

                if (was != now)
                {
                    changes.Add($"  was: {was.Trim()}");
                    changes.Add($"  now: {now.Trim()}");
                }
            }

            return changes;
        }
    }
}
