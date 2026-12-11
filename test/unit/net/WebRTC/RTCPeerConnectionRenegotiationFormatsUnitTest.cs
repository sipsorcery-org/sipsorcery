//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionRenegotiationFormatsUnitTest.cs
//
// Description: Unit tests for the formats a peer connection is left with across
// re-offers: an offer that can't be used leaves the formats as they were, and
// each offer is answered from what the tracks support, so RTCP feedback one
// re-offer left out comes back with the next. From issue 1789.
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

using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionRenegotiationFormatsUnitTest
    {
        private const int VP8_PAYLOAD_ID = 96;

        private readonly Microsoft.Extensions.Logging.ILogger logger = null;

        public RTCPeerConnectionRenegotiationFormatsUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// An offer with PCMU and PCMA, a re-offer with opus alone, then the first offer again. The re-offer's
        /// audio m-line is rejected in its answer (RFC 9429 section 5.3.1), and the first offer is still
        /// accepted with both codecs after it. The re-offer used to leave the audio track with no codec, so the
        /// third offer was rejected too.
        /// </summary>
        [Fact]
        public void RejectedReofferLeavesTheCodecs()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withVideo: false);
            var answerer = CreatePeerConnection(withVideo: false);

            var offer = offerer.createOffer(new RTCOfferOptions()).sdp;
            var opusOffer = SetVersion(Regex.Replace(
                Regex.Replace(offer, @"a=(rtpmap|fmtp):(0|8|101) [^\r\n]*\r\n", string.Empty),
                @"(m=audio \d+ \S+) [^\r\n]*\r\n", "$1 111\r\na=rtpmap:111 opus/48000/2\r\n"), 1);
            Assert.Contains("a=rtpmap:111 opus/48000/2", opusOffer);
            Assert.DoesNotContain("PCMU", opusOffer);

            Assert.Equal(SetDescriptionResultEnum.OK, SetOffer(answerer, offer));
            Assert.Equal(SetDescriptionResultEnum.OK, SetOffer(answerer, opusOffer));

            var opusAnswer = SDP.ParseSDPDescription(answerer.createAnswer(new RTCAnswerOptions()).sdp);
            Assert.Equal(0, opusAnswer.Media.Single().Port);

            Assert.Equal(SetDescriptionResultEnum.OK, SetOffer(answerer, SetVersion(offer, 2)));

            var answer = SDP.ParseSDPDescription(answerer.createAnswer(new RTCAnswerOptions()).sdp);
            Assert.Contains(0, answer.Media.Single().MediaFormats.Keys);
            Assert.Contains(8, answer.Media.Single().MediaFormats.Keys);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// An offer with "nack", "nack pli" and "goog-remb" on VP8, a re-offer with no a=rtcp-fb, then the first
        /// offer again. The third answer has the feedback the first had: what we support doesn't depend on an earlier
        /// offer (RFC 4585 section 4.2). Each negotiation used to narrow the track's formats, so the feedback never
        /// came back.
        /// </summary>
        [Fact]
        public void RtcpFeedbackComesBackAfterAReofferWithoutIt()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withVideo: true);
            var answerer = CreatePeerConnection(withVideo: true);

            var noFeedbackOffer = Regex.Replace(offerer.createOffer(new RTCOfferOptions()).sdp, @"a=rtcp-fb:[^\r\n]*\r\n", string.Empty);
            var feedbackOffer = noFeedbackOffer.Replace(
                $"a=rtpmap:{VP8_PAYLOAD_ID} VP8/90000\r\n",
                $"a=rtpmap:{VP8_PAYLOAD_ID} VP8/90000\r\n" +
                $"a=rtcp-fb:{VP8_PAYLOAD_ID} nack\r\n" +
                $"a=rtcp-fb:{VP8_PAYLOAD_ID} nack pli\r\n" +
                $"a=rtcp-fb:{VP8_PAYLOAD_ID} goog-remb\r\n");
            Assert.Contains("goog-remb", feedbackOffer);

            var first = AnswerFeedback(answerer, feedbackOffer);
            var second = AnswerFeedback(answerer, SetVersion(noFeedbackOffer, 1));
            var third = AnswerFeedback(answerer, SetVersion(feedbackOffer, 2));

            Assert.Equal(new[] { "nack", "nack pli" }, first);
            Assert.Empty(second);
            Assert.Equal(first, third);

            offerer.close();
            answerer.close();
        }

        private List<string> AnswerFeedback(RTCPeerConnection answerer, string offer)
        {
            Assert.Equal(SetDescriptionResultEnum.OK, SetOffer(answerer, offer));
            var answer = answerer.createAnswer(new RTCAnswerOptions());
            answerer.setLocalDescription(answer);
            logger.LogDebug("Answer SDP:\n{Sdp}", answer.sdp);

            var video = SDP.ParseSDPDescription(answer.sdp).Media.Single(x => x.Media == SDPMediaTypesEnum.video);
            return video.MediaFormats[VP8_PAYLOAD_ID].SupportedRtcpFeedbackMessages.ToList();
        }

        private static SetDescriptionResultEnum SetOffer(RTCPeerConnection pc, string sdp)
            => pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });

        private static string SetVersion(string sdp, int version)
            => Regex.Replace(sdp, @"^(o=\S+ \S+ )\d+", m => m.Groups[1].Value + version, RegexOptions.Multiline);

        private static RTCPeerConnection CreatePeerConnection(bool withVideo)
        {
            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(
                SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA)
                }));

            if (withVideo)
            {
                pc.addTrack(new MediaStreamTrack(
                    SDPMediaTypesEnum.video, false,
                    new List<SDPAudioVideoMediaFormat>
                    {
                        new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, VP8_PAYLOAD_ID, "VP8", 90000)
                    }));
            }

            return pc;
        }
    }
}
