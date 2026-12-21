//-----------------------------------------------------------------------------
// Filename: SdpGolden.cs
//
// Description: The pieces of the SDP negotiation golden tests: a transcript of
// each step (the result, the SDP we generate and the state the session is left
// in), the standards checks that mark a result that breaks a SIP, SDP or WebRTC
// standard, and the comparison with the expected transcript on disk.
//
// The expected transcripts are in Expected/, one per test. They pin today's
// behaviour, including what's wrong with it: each standards conflict is marked
// with its number from section 1.6 of docs/sdp-negotiation-refactor.md and the
// clause, so the change that fixes one updates its transcript on purpose.
//
// To write the transcripts from the current code (a new test, or a deliberate
// change), set SIPSORCERY_UPDATE_SDP_GOLDEN=1 and run the tests; then review the
// diff of Expected/ like any other change. Build again before running without
// it: the tests read the copies in the output folder.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using SIPSorcery.Net.UnitTests.Helpers;
using Xunit;

// The transcripts print the session's MediaSessionSnapshot, which is marked for evaluation (SIPSORCERY002).
#pragma warning disable SIPSORCERY002

namespace SIPSorcery.Net.UnitTests.Golden
{
    /// <summary>
    /// Compares a transcript with its expected file, normalises generated SDP, captures the
    /// negotiated state of a session and checks an answer against the standards.
    /// </summary>
    internal static class SdpGolden
    {
        public const string UPDATE_ENVIRONMENT_VARIABLE = "SIPSORCERY_UPDATE_SDP_GOLDEN";

        private const string EXPECTED_FOLDER = "Expected";

        /// <summary>
        /// Checks a transcript against Expected/{name}.txt. With the update environment variable
        /// set, writes it there instead (in the source tree, beside this file).
        /// </summary>
        public static void AssertMatches(string name, string actual)
        {
            actual = actual.Replace("\r\n", "\n");

            if (Environment.GetEnvironmentVariable(UPDATE_ENVIRONMENT_VARIABLE) == "1")
            {
                var sourcePath = Path.Combine(GetSourceFolder(), EXPECTED_FOLDER, name + ".txt");
                Directory.CreateDirectory(Path.GetDirectoryName(sourcePath));
                File.WriteAllText(sourcePath, actual, new UTF8Encoding(false));
                return;
            }

            var path = Path.Combine(AppContext.BaseDirectory, "net", "SDP", "Golden", EXPECTED_FOLDER, name + ".txt");
            Assert.True(File.Exists(path),
                $"No expected transcript {path}. Set {UPDATE_ENVIRONMENT_VARIABLE}=1 to write it. This run gave:\n{actual}");

            var expected = File.ReadAllText(path).Replace("\r\n", "\n");
            Assert.Equal(expected, actual);
        }

        private static string GetSourceFolder([CallerFilePath] string thisFile = null)
            => Path.GetDirectoryName(thisFile);

        /// <summary>
        /// Normalises an SDP we generated for a transcript: the volatile fields as
        /// <see cref="SdpNormaliser"/> does, except a port of zero, which rejects an m= line and
        /// stays. ICE candidate lines are left out, since how many there are depends on the
        /// machine's network interfaces and how far gathering has got.
        /// </summary>
        public static string NormaliseSdp(string sdp)
        {
            var lines = sdp.Replace("\r\n", "\n").Split('\n');
            var rejected = new HashSet<int>();
            int mLine = 0;

            foreach (var line in lines)
            {
                if (line.StartsWith("m=", StringComparison.Ordinal))
                {
                    var fields = line.Split(' ');
                    if (fields.Length > 1 && fields[1] == "0")
                    {
                        rejected.Add(mLine);
                    }
                    mLine++;
                }
            }

            var normalised = SdpNormaliser.NormaliseCompact(sdp).TrimEnd('\n').Split('\n');
            var builder = new StringBuilder();
            mLine = 0;

            foreach (var line in normalised)
            {
                if (line.StartsWith("a=candidate:", StringComparison.Ordinal) || line == "a=end-of-candidates")
                {
                    continue;
                }

                if (line.StartsWith("m=", StringComparison.Ordinal))
                {
                    builder.AppendLine(rejected.Contains(mLine) ? line.Replace("<PORT>", "0") : line);
                    mLine++;
                }
                else
                {
                    builder.AppendLine(line);
                }
            }

            return builder.ToString().Replace("\r\n", "\n");
        }

        /// <summary>
        /// The negotiated state of a session's streams, one block per stream, from the session's
        /// <see cref="MediaSessionSnapshot"/>, so the transcripts pin the snapshot too.
        /// </summary>
        public static string Snapshot(RTPSession session) => Snapshot(session.GetMediaSnapshot());

        /// <summary>
        /// A snapshot's streams, one block per stream.
        /// </summary>
        public static string Snapshot(MediaSessionSnapshot snapshot)
        {
            var builder = new StringBuilder();

            builder.Append("remote description: ")
                .Append(snapshot.RemoteDescriptionVersion == null ? "none" : $"version {snapshot.RemoteDescriptionVersion}")
                .Append(", renegotiation needed: ").Append(snapshot.RequireRenegotiation ? "yes" : "no").Append('\n');

            var pc = snapshot.PeerConnection;
            if (pc != null)
            {
                builder.Append("signalling state: ").Append(pc.SignalingState)
                    .Append(", local description: ").Append(Describe(pc.PendingLocalDescription, pc.CurrentLocalDescription))
                    .Append(", remote description: ").Append(Describe(pc.PendingRemoteDescription, pc.CurrentRemoteDescription)).Append('\n');
            }

            foreach (var kind in new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video, SDPMediaTypesEnum.text })
            {
                foreach (var stream in snapshot.Streams.Where(x => x.Kind == kind).OrderBy(x => x.Index))
                {
                    AppendStream(builder, stream);
                }
            }

            return builder.ToString();
        }

        private static void AppendStream(StringBuilder builder, MediaStreamSnapshot stream)
        {
            builder.Append(stream.Kind).Append('[').Append(stream.Index).Append("] mid ").Append(stream.Mid ?? "none")
                .Append(", local ").Append(stream.LocalStatus?.ToString() ?? "none")
                .Append(", remote ").Append(stream.RemoteStatus?.ToString() ?? "none").Append('\n');

            builder.Append("  agreed: ").Append(FormatList(stream.Agreed)).Append('\n');

            // The remote fmtp for each agreed payload type where it isn't ours: what the far end asked for, where
            // "agreed" has our own (a codec whose fmtp is each side's own).
            var theirFmtp = (stream.Agreed ?? Array.Empty<FormatSnapshot>())
                .Where(x => x.IsInRemote && !string.Equals(x.Fmtp ?? string.Empty, x.RemoteFmtp, StringComparison.Ordinal))
                .Select(x => $"{x.PayloadType} {(x.RemoteFmtp.Length == 0 ? "none" : x.RemoteFmtp)}")
                .ToList();
            if (theirFmtp.Count > 0)
            {
                builder.Append("  their fmtp: ").Append(string.Join("; ", theirFmtp)).Append('\n');
            }

            if (stream.CodecPreferences != null)
            {
                builder.Append("  codec preferences: ").Append(FormatList(stream.CodecPreferences)).Append('\n');
            }

            if (stream.TelephoneEventPayloadType != null)
            {
                builder.Append("  telephone-event: negotiated ").Append(stream.TelephoneEventPayloadType)
                    .Append(", offered ").Append(stream.OfferedTelephoneEventPayloadType).Append('\n');
            }

            builder.Append("  send: ").Append(stream.Sending == null ? "none" : FormatOne(stream.Sending)).Append('\n');

            builder.Append("  security: ").Append(Describe(stream.Security))
                .Append(", fec: ").Append(stream.Fec == null ? "off" : $"red {stream.Fec.RedPayloadType} ulpfec {stream.Fec.UlpfecPayloadType}")
                .Append(", rtcp: ").Append(stream.IsRtcpOpen == null ? "none" : stream.IsRtcpOpen.Value ? "open" : "closed").Append('\n');

            builder.Append("  destination: ").Append(stream.Destination ?? "none")
                .Append(", control: ").Append(stream.ControlDestination ?? "none").Append('\n');

            builder.Append("  remote m-line: ").Append(stream.RemoteMLineIndex?.ToString() ?? "none");
            if (stream.IsRejected)
            {
                builder.Append(", rejected");
            }
            if (stream.LocalStatusBeforeAnswer != null)
            {
                builder.Append(", ours before the answer ").Append(stream.LocalStatusBeforeAnswer);
            }
            builder.Append('\n');

            if (stream.HeaderExtensions.Count == 0 && stream.UnknownRemoteExtmaps.Count == 0)
            {
                builder.Append("  extensions: none\n");
            }
            foreach (var extension in stream.HeaderExtensions)
            {
                builder.Append("  extension ").Append(extension.Uri)
                    .Append(": theirs ").Append(extension.RemoteId?.ToString() ?? "none")
                    .Append(", on our track ").Append(extension.LocalTrackId?.ToString() ?? "none")
                    .Append(", sent ").Append(extension.SendId == null ? "no" : extension.IsSentNow ? $"with {extension.SendId}" : $"with {extension.SendId} until a receiver report, now not")
                    .Append('\n');
            }
            foreach (var extmap in stream.UnknownRemoteExtmaps)
            {
                builder.Append("  extension not known: ").Append(extmap).Append('\n');
            }

            // SSRCs are random, so the line says which there are, as NormaliseSdp hides them in the SDP.
            builder.Append("  ssrc: ours ").Append(stream.LocalSsrc == null ? "none" : "set")
                .Append(", theirs in their SDP ").Append(stream.RemoteSdpSsrcs.Count)
                .Append(", received ").Append(stream.RemoteSsrc == null ? "none" : stream.RemoteSdpSsrcs.Contains(stream.RemoteSsrc.Value) ? "one in their SDP" : "one not in their SDP")
                .Append('\n');
        }

        private static string Describe(MediaStreamSecurity security) => security switch
        {
            MediaStreamSecurity.Plain => "plain",
            MediaStreamSecurity.PlainAgreed => "plain (agreed)",
            MediaStreamSecurity.Srtp => "srtp",
            _ => "waiting for keys",
        };

        /// <summary>
        /// What a description set decided, for the lines under its result: why it failed, and for a remote
        /// description each m-line's decision and the streams an answer left out. Empty if there's nothing.
        /// </summary>
        public static string Decisions(SdpDescriptionRecord record)
        {
            var builder = new StringBuilder();

            if (record.FailureReason != null)
            {
                builder.Append("reason: ").Append(record.FailureReason).Append('\n');
            }

            foreach (var media in record.Media)
            {
                builder.Append("m-line ").Append(media.MLineIndex).Append(": ")
                    .Append(media.Kind).Append('[').Append(media.StreamIndex).Append("] ").Append(media.Outcome.ToString().ToLowerInvariant());

                if (media.RejectReason != null)
                {
                    builder.Append(" (").Append(media.RejectReason).Append(')');
                }

                if (media.IsNewStream)
                {
                    builder.Append(", new stream");
                }

                if (media.CreatesPlaceholderTrack)
                {
                    builder.Append(", placeholder track");
                }

                builder.Append(", mid ").Append(media.Mid ?? "none")
                    .Append(", local ").Append(media.LocalStatus);

                if (media.LocalStatusBeforeAnswer != null)
                {
                    builder.Append(" (was ").Append(media.LocalStatusBeforeAnswer).Append(')');
                }

                builder.Append(", remote ").Append(media.RemoteStatus);

                var ours = media.LocalFormats?.Select(x => x.PayloadType).ToArray();
                builder.Append(", formats ").Append(ours == null ? "none" : ours.Length == 0 ? "empty" : string.Join(" ", ours));

                if (ours == null || !ours.SequenceEqual(media.RemotePayloadTypes))
                {
                    builder.Append(", theirs ").Append(media.RemotePayloadTypes.Count == 0 ? "empty" : string.Join(" ", media.RemotePayloadTypes));
                }

                if (media.TelephoneEventPayloadType != null || media.OfferedTelephoneEventPayloadType != null)
                {
                    builder.Append(", telephone-event ").Append(media.TelephoneEventPayloadType?.ToString() ?? "unchanged")
                        .Append(" offered ").Append(media.OfferedTelephoneEventPayloadType?.ToString() ?? "unchanged");
                }

                if (media.Fec != null)
                {
                    builder.Append(", fec RED ").Append(media.Fec.RedPayloadType).Append(" ULPFEC ").Append(media.Fec.UlpfecPayloadType)
                        .Append(" media ").Append(media.Fec.MediaPayloadType);
                }

                var crypto = media.Crypto;
                if (crypto != null)
                {
                    builder.Append(", sdes ").Append(crypto.Outcome.ToString().ToLowerInvariant());

                    if (crypto.UsesSecureProfile)
                    {
                        builder.Append(" savp");
                    }

                    if (crypto.TakesRemoteKeys)
                    {
                        builder.Append(" takes keys");
                    }

                    if (crypto.KeysComplete != null)
                    {
                        builder.Append(crypto.KeysComplete.Value ? " complete" : " incomplete");
                    }

                    if (crypto.CryptoSuite != null)
                    {
                        builder.Append(' ').Append(crypto.CryptoSuite);
                    }
                }

                if (media.ClosesRtcp)
                {
                    builder.Append(", closes rtcp");
                }

                if (media.Destination != null || media.ControlDestination != null)
                {
                    builder.Append(", to ").Append(media.Destination ?? "unchanged").Append(" control ").Append(media.ControlDestination ?? "unchanged");
                }

                builder.Append('\n');
            }

            foreach (var omitted in record.Omitted)
            {
                builder.Append("left out: ").Append(omitted.Kind).Append('[').Append(omitted.StreamIndex).Append("], taken as declined\n");
            }

            return builder.ToString();
        }

        public static string FormatList(IEnumerable<FormatSnapshot> formats)
            => formats == null ? "none" : formats.Any() ? string.Join("; ", formats.Select(FormatOne)) : "empty";

        private static string FormatOne(FormatSnapshot format)
        {
            var text = $"{format.PayloadType} {format.Rtpmap}";

            if (format.Fmtp != null)
            {
                text += $" fmtp {format.Fmtp}";
            }

            if (format.RtcpFeedback != null)
            {
                text += $" fb [{string.Join(", ", format.RtcpFeedback)}]";
            }

            return text;
        }

        public static string FormatList(IEnumerable<SDPAudioVideoMediaFormat> formats)
            => formats == null ? "none" : formats.Any() ? string.Join("; ", formats.Select(FormatOne)) : "empty";

        private static string FormatOne(SDPAudioVideoMediaFormat format)
        {
            var text = $"{format.ID} {format.Rtpmap}";

            if (!string.IsNullOrEmpty(format.Fmtp))
            {
                text += $" fmtp {format.Fmtp}";
            }

            if (format.Kind == SDPMediaTypesEnum.video && format.IsVideoMediaCodec)
            {
                text += $" fb [{string.Join(", ", format.SupportedRtcpFeedbackMessages)}]";
            }

            return text;
        }

        /// <summary>
        /// Checks an answer we generated against the offer it answers, for the conflicts listed in
        /// section 1.6 of the refactor plan that can be seen in the two SDPs.
        /// </summary>
        public static List<string> CheckAnswer(SDP offer, string answerText, bool webRtc)
        {
            var marks = new List<string>();
            var answer = SDP.ParseSDPDescription(answerText);
            var answerLines = MediaLines(answerText);

            if (answer.Media.Count != offer.Media.Count)
            {
                marks.Add($"S2 RFC 3264 section 6: the answer has {answer.Media.Count} m= lines, the offer {offer.Media.Count}.");
            }

            var offerBundle = offer.Group != null && offer.Group.StartsWith("BUNDLE")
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
                            marks.Add($"S5 RFC 9429 section 5.3.1: the BUNDLE group's tagged m= line {tagged} is rejected, and m= line {i} in the group is accepted.");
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
                    marks.Add($"S2 RFC 3264 section 6.1: m= line {i} is {MediaType(answered)} in the answer, {MediaType(offered)} in the offer.");
                    continue;
                }

                if (webRtc && answered.Transport != offered.Transport)
                {
                    marks.Add($"S4 RFC 9429 section 5.3.1: m= line {i} has protocol {answered.Transport}, the offer {offered.Transport}.");
                }

                // Port zero on an m-line in the BUNDLE group is bundle-only (RFC 9143 section 6).
                if (offered.Port == 0 && answered.Port != 0 && !offerBundle.Contains(offered.MediaID))
                {
                    marks.Add($"S3 RFC 3264 section 8.2: m= line {i} is offered with port 0 and answered with port {answered.Port}.");
                }

                if (answered.Port == 0 && i < answerLines.Count && answerLines[i].Length < 4)
                {
                    marks.Add($"S3 RFC 3264 section 6: rejected m= line {i} has no format.");
                }

                if (answered.Port != 0 && offered.Port != 0 &&
                    (offered.Transport == "RTP/SAVP" || offered.Transport == "RTP/SAVPF") &&
                    offered.SecurityDescriptions.Count > 0 && answered.SecurityDescriptions.Count == 0)
                {
                    marks.Add($"S14 RFC 4568 section 7.1.2: m= line {i} is offered {offered.Transport} with a=crypto and accepted ({answered.Transport}) with none, rather than rejected.");
                }

                if (answered.Port != 0 && answered.Media == SDPMediaTypesEnum.audio)
                {
                    var formats = answered.MediaFormats.Values.ToList();
                    var events = formats.Where(x => IsCodec(x, "telephone-event")).ToList();
                    var audio = formats.FirstOrDefault(x => !IsCodec(x, "telephone-event") && !IsCodec(x, "CN") && !IsCodec(x, "red"));

                    foreach (var ev in events.Where(x => audio.Rtpmap != null && ClockRate(x) != ClockRate(audio)))
                    {
                        marks.Add($"S16 RFC 4733 section 2.1: m= line {i} answers {ev.Rtpmap} with {audio.Rtpmap} first; events 'MUST use the same ... timestamp base as the regular audio channel'.");
                    }
                }

                if (answered.Port != 0 && offered.Port != 0 && IsRtp(offered))
                {
                    var common = answered.MediaFormats.Values.Where(a => offered.MediaFormats.Values.Any(o => SameCodec(o, a))).ToList();

                    if (common.Count == 0)
                    {
                        marks.Add($"S3 RFC 3264 section 6.1, RFC 9429 section 5.3.1: m= line {i} is accepted with no format in common with the offer.");
                    }

                    foreach (var format in common)
                    {
                        var offeredFormat = offered.MediaFormats.Values.First(o => SameCodec(o, format));
                        if (!offered.MediaFormats.ContainsKey(format.ID) || !SameCodec(offered.MediaFormats[format.ID], format))
                        {
                            marks.Add($"new RFC 3264 section 6.1 (SHOULD): m= line {i} answers {format.Rtpmap} as {format.ID}, the offer has it as {offeredFormat.ID}.");
                        }
                    }

                    marks.AddRange(CheckRtx(answered, $"m= line {i} of the answer"));
                }

                if (string.IsNullOrEmpty(offered.MediaID) != string.IsNullOrEmpty(answered.MediaID) ||
                    (!string.IsNullOrEmpty(offered.MediaID) && offered.MediaID != answered.MediaID))
                {
                    marks.Add($"S5 RFC 9429 section 5.3.1: m= line {i} has a=mid '{answered.MediaID}' in the answer, '{offered.MediaID}' in the offer.");
                }
            }

            foreach (var duplicate in answer.Media.Where(x => !string.IsNullOrEmpty(x.MediaID)).GroupBy(x => x.MediaID).Where(x => x.Count() > 1))
            {
                marks.Add($"S5 RFC 5888 section 4: the answer has a=mid '{duplicate.Key}' on {duplicate.Count()} m= lines; it MUST be unique.");
            }

            if (!string.IsNullOrEmpty(answer.Group))
            {
                if (offer.Media.Any(x => string.IsNullOrEmpty(x.MediaID)))
                {
                    marks.Add($"S5 RFC 5888 section 6: the answer groups m= lines ('{answer.Group}') though an offer m= line has no a=mid.");
                }

                var tags = answer.Group.Split(' ').Skip(1).ToList();

                if (tags.Any(string.IsNullOrEmpty))
                {
                    marks.Add($"S5 RFC 5888 section 5: the answer's group '{answer.Group}' has an empty identification tag.");
                }

                foreach (var tag in tags.Where(x => !string.IsNullOrEmpty(x)))
                {
                    if (answer.Media.Any(x => x.MediaID == tag && x.Port == 0))
                    {
                        marks.Add($"S5 RFC 9143 section 7.3.3: the answer's BUNDLE group has '{tag}', an m= line it rejects.");
                    }
                }
            }

            return marks;
        }

        /// <summary>
        /// Checks the H.264 formats of an offer or answer of ours say packetization mode 1, the only one
        /// SIPSorcery sends: it fragments with FU-A, which mode 0 doesn't allow (S18, RFC 6184 section 6.2), and
        /// without packetization-mode it's mode 0 (section 8.1). Rejected m= lines don't count.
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
        /// Checks a new offer of ours against our last SDP in the session: RFC 3264 section 8 keeps every
        /// m= line, in its place and of its type, rejected ones with port 0 (S12).
        /// </summary>
        public static List<string> CheckReoffer(SDP previous, SDP offer)
        {
            var marks = new List<string>();

            if (offer.Media.Count < previous.Media.Count)
            {
                marks.Add($"S12 RFC 3264 section 8: our offer has {offer.Media.Count} m= lines, our last SDP {previous.Media.Count}; deleted streams MUST NOT be removed.");
            }

            for (int i = 0; i < Math.Min(offer.Media.Count, previous.Media.Count); i++)
            {
                if (MediaType(offer.Media[i]) != MediaType(previous.Media[i]))
                {
                    marks.Add($"S12 RFC 3264 section 8: m= line {i} is {MediaType(offer.Media[i])} in our offer, {MediaType(previous.Media[i])} in our last SDP.");
                }
            }

            for (int i = 0; i < offer.Media.Count; i++)
            {
                if (offer.Media[i].Port != 0 && IsRtp(offer.Media[i]))
                {
                    marks.AddRange(CheckRtx(offer.Media[i], $"m= line {i} of our offer"));
                }
            }

            return marks;
        }

        /// <summary>
        /// Each rtx format of an m= line has an apt naming another format of the line (RFC 4588 section 8.1:
        /// apt "MUST be used to map the retransmission payload type to the associated original stream payload
        /// type"). Chrome refuses a description with an rtx whose apt isn't on the line.
        /// </summary>
        private static List<string> CheckRtx(SDPMediaAnnouncement announcement, string where)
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
                    marks.Add($"new RFC 4588 section 8.1 (MUST): {where} has rtx {rtx.ID} with apt={apt ?? "none"}, which isn't a format of the line.");
                }
            }

            return marks;
        }

        /// <summary>
        /// Checks a remote answer we accepted against our offer (S11, RFC 9429 section 5.8.3 and 5.11).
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
        public static List<string> CheckParsed(string sdpText, SDP parsed)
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
        /// A peer connection's pending or current description: "pending offer", "current answer" or "none".
        /// </summary>
        private static string Describe(RTCSdpType? pending, RTCSdpType? current)
            => pending != null ? $"pending {pending}" : current != null ? $"current {current}" : "none";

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

        private static bool IsRtp(SDPMediaAnnouncement announcement)
            => announcement.Media == SDPMediaTypesEnum.audio || announcement.Media == SDPMediaTypesEnum.video || announcement.Media == SDPMediaTypesEnum.text;

        private static bool IsCodec(SDPAudioVideoMediaFormat format, string name)
            => format.Rtpmap != null && format.Rtpmap.Split('/')[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase);

        private static string ClockRate(SDPAudioVideoMediaFormat format)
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

        private static string MediaType(SDPMediaAnnouncement announcement)
            => announcement.Media == SDPMediaTypesEnum.invalid && announcement.UnknownMediaType != null
                ? announcement.UnknownMediaType
                : announcement.Media.ToString();
    }

    /// <summary>
    /// Keeps the codec each payload type number was given in the SDPs we generated in a session, to
    /// check that none changes (S13, RFC 3264 section 8.3.2). Numbers are kept per m= line kind and
    /// position, since each m= line has its own unless they're bundled.
    /// </summary>
    internal sealed class PayloadTypeTracker
    {
        private readonly Dictionary<string, string> _bindings = new Dictionary<string, string>();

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
                        marks.Add($"S13 RFC 3264 section 8.3.2: payload type {format.ID} on {announcement.Media}[{index}] was {earlier}, now {codec}.");
                    }

                    _bindings[key] = codec;
                }
            }

            return marks;
        }
    }

    /// <summary>
    /// Builds the transcript of a golden test: a heading per step, then what came of it.
    /// </summary>
    internal sealed class SdpGoldenTranscript
    {
        private readonly StringBuilder _builder = new StringBuilder();

        public SdpGoldenTranscript(string title)
        {
            _builder.Append("# ").Append(title).Append('\n');
        }

        public void Step(string heading) => _builder.Append('\n').Append("## ").Append(heading).Append('\n');

        public void Line(string text) => _builder.Append(text).Append('\n');

        public void Block(string text) => _builder.Append(text.Replace("\r\n", "\n").TrimEnd('\n')).Append('\n');

        public void Sdp(string label, string sdp)
        {
            _builder.Append(label).Append(":\n");
            Block(SdpGolden.NormaliseSdp(sdp));
        }

        public void Marks(IEnumerable<string> marks)
        {
            var list = marks.ToList();

            if (list.Count == 0)
            {
                Line("standards: no conflict found");
            }
            else
            {
                foreach (var mark in list)
                {
                    Line("standards: " + mark);
                }
            }
        }

        public override string ToString() => _builder.ToString();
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

    internal static class SdpText
    {
        /// <summary>
        /// Sets the version on the o= line of an SDP, for a re-offer, with its lines ending in LF so a
        /// test can change a line or two with string replacements whatever the checkout's line endings.
        /// </summary>
        public static string WithVersion(string sdp, long version)
            => Regex.Replace(sdp.Replace("\r\n", "\n"), @"^(o=\S+ \S+ )\d+", m => m.Groups[1].Value + version, RegexOptions.Multiline);
    }
}
