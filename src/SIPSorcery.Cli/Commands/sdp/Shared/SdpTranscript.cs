//-----------------------------------------------------------------------------
// Filename: SdpTranscript.cs
//
// Description: The transcript of an offer/answer sequence, in the form of the
// SDP negotiation golden tests' Expected/*.txt: a heading per step, then what
// came of it (the result and each m-line's decision, the state the session's
// streams are left in, the SDP we generate, normalised) and the standards
// marks. sdp explain prints the same transcript.
//
// The unit tests compile this file from here (a linked file in
// SIPSorcery.UnitTests.csproj), so sdp explain and the golden transcripts
// can't drift apart.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created, in the unit tests' SdpGolden.cs.
// 21 Dec 2026  Aaron Clauson   Moved to the CLI for sdp explain.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SIPSorcery.Net;

// The transcript prints a session's MediaSessionSnapshot and SdpDescriptionRecord, which are marked for evaluation
// (SIPSORCERY002).
#pragma warning disable SIPSORCERY002

namespace SIPSorcery.Cli.Commands.Sdp
{
    /// <summary>
    /// Builds a transcript: a heading per step, then what came of it. The static members print a session's state
    /// and a description's decisions in the transcript's form.
    /// </summary>
    internal sealed class SdpTranscript
    {
        private readonly StringBuilder _builder = new StringBuilder();

        public SdpTranscript(string title)
        {
            _builder.Append("# ").Append(title).Append('\n');
        }

        public void Step(string heading) => _builder.Append('\n').Append("## ").Append(heading).Append('\n');

        public void Line(string text) => _builder.Append(text).Append('\n');

        public void Block(string text) => _builder.Append(text.Replace("\r\n", "\n").TrimEnd('\n')).Append('\n');

        public void Sdp(string label, string sdp)
        {
            _builder.Append(label).Append(":\n");
            Block(NormaliseSdp(sdp));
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

            var normalised = (SdpNormaliser.NormaliseCompact(sdp) ?? string.Empty).TrimEnd('\n').Split('\n');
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
        /// <see cref="MediaSessionSnapshot"/>.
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
        /// A peer connection's pending or current description: "pending offer", "current answer" or "none".
        /// </summary>
        private static string Describe(RTCSdpType? pending, RTCSdpType? current)
            => pending != null ? $"pending {pending}" : current != null ? $"current {current}" : "none";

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

        public static string FormatList(IEnumerable<FormatSnapshot>? formats)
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

        public static string FormatList(IEnumerable<SDPAudioVideoMediaFormat>? formats)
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
    }
}
