//-----------------------------------------------------------------------------
// Filename: SdpNegotiatorShadow.cs
//
// Description: Shadow mode for SdpNegotiator: RTPSession.SetRemoteDescription
// still decides and changes its streams as it goes, and with this switched on it
// also runs the negotiator and checks the two agree. Step 2 of the SDP
// negotiation refactor; it goes when the session applies the negotiator's
// result (step 3).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Runs <see cref="SdpNegotiator"/> beside <see cref="RTPSession.SetRemoteDescription(SdpType, SDP)"/> and
    /// compares what each decided: the result, and per stream the formats, telephone-event IDs, directions,
    /// destinations, FEC, crypto choice and declines. Off unless a test project turns it on; it changes
    /// nothing either way.
    /// </summary>
    internal static class SdpNegotiatorShadow
    {
        /// <summary>
        /// Whether sessions run the negotiator beside their own negotiation. The test projects turn it on.
        /// </summary>
        internal static volatile bool Enabled;

        /// <summary>
        /// Called with a description of each disagreement, as well as the session's log. The test projects
        /// record them.
        /// </summary>
        internal static Action<string> OnMismatch;

        /// <summary>
        /// What the negotiator decided for a description, before the session set it.
        /// </summary>
        internal sealed class Prediction
        {
            public SdpType SdpType { get; set; }

            public SdpNegotiationResult Result { get; set; }

            /// <summary>Set if the negotiator threw, which it never should.</summary>
            public Exception Exception { get; set; }
        }

        /// <summary>
        /// Negotiates a description against the session as it is, before the session sets it.
        /// </summary>
        internal static Prediction Predict(Func<SdpNegotiationSnapshot> takeSnapshot, SdpType sdpType, SDP remote)
        {
            var prediction = new Prediction { SdpType = sdpType };

            try
            {
                prediction.Result = SdpNegotiator.Negotiate(sdpType, remote, takeSnapshot());
            }
            catch (Exception excp)
            {
                prediction.Exception = excp;
            }

            return prediction;
        }

        /// <summary>
        /// Compares what the negotiator decided with what the session did.
        /// </summary>
        /// <returns>The disagreements, empty if there are none.</returns>
        internal static List<string> Compare(
            Prediction prediction,
            SetDescriptionResultEnum actual,
            IReadOnlyList<MediaStream> audioStreams,
            IReadOnlyList<MediaStream> videoStreams,
            IReadOnlyList<MediaStream> textStreams)
        {
            var diffs = new List<string>();

            if (prediction.Exception != null)
            {
                diffs.Add($"the negotiator threw {prediction.Exception.GetType().Name}: {prediction.Exception.Message}");
                return diffs;
            }

            var predicted = prediction.Result;
            if (predicted.Result != actual)
            {
                diffs.Add($"result: negotiator {predicted.Result} ({predicted.FailureReason ?? "no reason"}), session {actual}");
                return diffs;
            }

            if (actual != SetDescriptionResultEnum.OK)
            {
                // A failure leaves the session as far as it got (S1), so only the result is compared.
                return diffs;
            }

            IReadOnlyList<MediaStream> StreamsOf(SDPMediaTypesEnum kind) =>
                kind == SDPMediaTypesEnum.audio ? audioStreams :
                kind == SDPMediaTypesEnum.video ? videoStreams :
                textStreams;

            var matched = new HashSet<MediaStream>();

            foreach (var media in predicted.Media)
            {
                var where = $"{media.Kind} stream {media.StreamIndex} (m-line {media.RemoteIndex})";
                var streams = StreamsOf(media.Kind);

                if (media.StreamIndex >= streams.Count)
                {
                    diffs.Add($"{where}: the session has no such stream");
                    continue;
                }

                var stream = streams[media.StreamIndex];
                matched.Add(stream);

                void Check<T>(string what, T expected, T got)
                {
                    if (!EqualityComparer<T>.Default.Equals(expected, got))
                    {
                        diffs.Add($"{where} {what}: negotiator {Show(expected)}, session {Show(got)}");
                    }
                }

                if (media.Stream != null && !ReferenceEquals(media.Stream.Stream, stream))
                {
                    diffs.Add($"{where}: matched to a different stream");
                }

                Check("mid", media.MediaID, stream.MediaID);

                if (stream.RemoteTrack == null)
                {
                    diffs.Add($"{where}: the session has no remote track");
                }
                else
                {
                    Check("remote formats", Describe(media.RemoteFormats), Describe(stream.RemoteTrack.Capabilities));
                    Check("remote direction", media.RemoteStatus, stream.RemoteTrack.StreamStatus);
                }

                if (stream.LocalTrack == null)
                {
                    diffs.Add($"{where}: the session has no local track");
                }
                else
                {
                    Check("local formats", Describe(media.LocalFormats), Describe(stream.LocalTrack.Capabilities));
                    Check("direction", media.LocalStatus, stream.LocalTrack.StreamStatus);
                    Check("direction before the answer", media.LocalStatusBeforeAnswer, stream.LocalTrack.StreamStatusBeforeAnswer);
                }

                if (media.NegotiatedRtpEventPayloadID.HasValue)
                {
                    Check("telephone-event payload ID", media.NegotiatedRtpEventPayloadID.Value, stream.NegotiatedRtpEventPayloadID);
                }

                if (media.OfferedRtpEventPayloadID.HasValue)
                {
                    Check("offered telephone-event payload ID", media.OfferedRtpEventPayloadID.Value, stream.OfferedRtpEventPayloadID);
                }

                Check("destination", media.DestinationEndPoint?.ToString(), stream.DestinationEndPoint?.ToString());
                Check("control destination", media.ControlDestinationEndPoint?.ToString(), stream.ControlDestinationEndPoint?.ToString());

                if (media.Kind == SDPMediaTypesEnum.video)
                {
                    var encoder = stream.FecEncoder;
                    Check("FEC", media.Fec?.ToString() ?? "off",
                        encoder == null ? "off" : $"RED {encoder.RedPayloadType}, ULPFEC {encoder.UlpfecPayloadType}, media {encoder.MediaPayloadType}");
                }

                // SDES: best effort's choice of SRTP or plain RTP, and the keys taken or chosen.
                var crypto = media.Crypto;
                var before = media.Stream;
                var handler = stream.CurrentSrtpHandler;

                bool expectedPlain = crypto.Mode == SdpCryptoMode.PlainRtp ||
                    (crypto.Mode == SdpCryptoMode.Unchanged && before != null && before.IsPlainRtpAgreed);
                Check("plain RTP agreed", expectedPlain, stream.IsPlainRtpAgreed);

                bool expectedSavp = crypto.Mode == SdpCryptoMode.Srtp ? crypto.UsesSecureProfile :
                    crypto.Mode == SdpCryptoMode.PlainRtp ? false :
                    before != null && before.UsesSecureProfile;
                Check("RTP/SAVP", expectedSavp, stream.UsesSecureProfile);

                if (crypto.NegotiationComplete.HasValue)
                {
                    Check("SRTP keys complete", crypto.NegotiationComplete.Value.ToString(),
                        handler == null ? "no SRTP handler" : handler.IsNegotiationComplete.ToString());

                    if (crypto.Local != null)
                    {
                        Check("crypto chosen", $"{DescribeCrypto(crypto.Local)} / {DescribeCrypto(crypto.Remote)}",
                            handler == null ? "no SRTP handler" : $"{DescribeCrypto(handler.LocalSecurityDescription)} / {DescribeCrypto(handler.RemoteSecurityDescription)}");
                    }
                }
                else if (crypto.Mode == SdpCryptoMode.PlainRtp)
                {
                    Check("SRTP handler", "none", handler == null ? "none" : "one");
                }
            }

            foreach (var omitted in predicted.Omitted)
            {
                var stream = omitted.Stream;
                if (stream.LocalTrack?.StreamStatus != MediaStreamStatusEnum.Inactive)
                {
                    diffs.Add($"{omitted.Kind} stream {omitted.Index}: the negotiator takes it as declined (left out of the answer), the session has it {stream.LocalTrack?.StreamStatus}");
                }
            }

            foreach (var stream in audioStreams.Concat(videoStreams).Concat(textStreams).Where(s => !matched.Contains(s)))
            {
                if (stream.RemoteTrack != null)
                {
                    diffs.Add($"{stream.MediaType} stream {stream.Index}: the description has no m-line for it, but the session has a remote track");
                }
            }

            return diffs;
        }

        private static string Show<T>(T value) => value == null ? "null" : value.ToString();

        /// <summary>A crypto line's tag and suite, leaving out the keys.</summary>
        private static string DescribeCrypto(SDPSecurityDescription description)
            => description == null ? "none" : $"{description.Tag} {description.CryptoSuite}";

        /// <summary>
        /// A format list as text, with what the session compares formats by: payload ID, rtpmap, fmtp, and
        /// a video codec's RTCP feedback types.
        /// </summary>
        internal static string Describe(IEnumerable<SDPAudioVideoMediaFormat> formats)
        {
            if (formats == null)
            {
                return "none";
            }

            return "[" + string.Join("; ", formats.Select(format =>
            {
                var text = $"{format.ID} {format.Rtpmap}";
                if (!string.IsNullOrEmpty(format.Fmtp))
                {
                    text += $" fmtp {format.Fmtp}";
                }
                if (format.Kind == SDPMediaTypesEnum.video && format.IsVideoMediaCodec)
                {
                    text += $" fb {string.Join(",", format.SupportedRtcpFeedbackMessages)}";
                }
                return text;
            })) + "]";
        }
    }
}
