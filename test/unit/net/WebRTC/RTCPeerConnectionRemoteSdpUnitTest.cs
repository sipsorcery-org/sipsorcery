//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionRemoteSdpUnitTest.cs
//
// Description: Unit tests for setRemoteDescription given an SDP that is empty,
// that has a line the parser can't use, or that is an answer not matching our
// offer. Each comes back as a result instead of an exception the application
// has to catch.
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
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.SIP.App;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionRemoteSdpUnitTest
    {
        private readonly Microsoft.Extensions.Logging.ILogger logger = null;

        public RTCPeerConnectionRemoteSdpUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Verifies that an empty remote SDP returns NoRemoteMedia. The parser returns null for one, which
        /// setRemoteDescription used to dereference.
        /// </summary>
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  \r\n")]
        public void EmptyRemoteSdpReturnsNoRemoteMedia(string sdp)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var pc = CreateAudioPeerConnection();

            var result = pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });

            Assert.Equal(SetDescriptionResultEnum.NoRemoteMedia, result);
            Assert.Null(pc.remoteDescription);

            pc.close();
        }

        /// <summary>
        /// Verifies that an offer with an rtpmap out of RTP's payload type range is rejected whole, as SDP the
        /// parser couldn't read all of (RFC 9429 section 5.8), and changes nothing. It used to throw out of
        /// setRemoteDescription, then (from #1996) was set without that format.
        /// </summary>
        [Fact]
        public void OfferWithRtpmapPayloadTypeOutOfRangeIsRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            var answerer = CreateAudioPeerConnection();

            var offer = offerer.createOffer(new RTCOfferOptions());
            var sdp = Regex.Replace(offer.sdp, @"(m=audio[^\r\n]*\r\n)", "$1a=rtpmap:128 opus/48000/2\r\n");
            Assert.Contains("a=rtpmap:128 ", sdp);

            var result = answerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });

            Assert.Equal(SetDescriptionResultEnum.MalformedDescription, result);
            Assert.Null(answerer.remoteDescription);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Verifies that an offer with an m= line of a media type this library doesn't know is set, and that the
        /// answer rejects that line with port zero and leaves it out of the BUNDLE group, rather than leaving the
        /// line out. Parsing the offer used to throw.
        /// </summary>
        [Fact]
        public void OfferWithUnknownMediaTypeIsAnsweredWithThatLineRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            var answerer = CreateAudioPeerConnection();

            var offer = offerer.createOffer(new RTCOfferOptions());
            var sdp = Regex.Replace(offer.sdp, @"(a=group:BUNDLE [^\r\n]*)", "$1 foo") +
                "m=foo 9 UDP/TLS/RTP/SAVPF 0\r\n" +
                "c=IN IP4 0.0.0.0\r\n" +
                "a=mid:foo\r\n";
            Assert.Contains(" foo\r\n", sdp);

            var result = answerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });
            Assert.Equal(SetDescriptionResultEnum.OK, result);

            var answer = answerer.createAnswer(new RTCAnswerOptions());
            logger.LogDebug("Answer SDP:\n{Sdp}", answer.sdp);
            var answerSdp = SDP.ParseSDPDescription(answer.sdp);

            Assert.Equal(2, answerSdp.Media.Count);
            Assert.Equal(SDPMediaTypesEnum.audio, answerSdp.Media[0].Media);
            Assert.NotEqual(0, answerSdp.Media[0].Port);
            Assert.Contains("m=foo 0 UDP/TLS/RTP/SAVPF 0\r\n", answer.sdp);
            Assert.Equal("foo", answerSdp.Media[1].MediaID);
            Assert.DoesNotContain("foo", answerSdp.Group);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Verifies that a parsed description the parser couldn't read all of is rejected through the
        /// SetRemoteDescription(SdpType, SDP) overload too, the one SIPUserAgent uses.
        /// </summary>
        [Fact]
        public void ParsedOfferWithUnreadableLineIsRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            var answerer = CreateAudioPeerConnection();

            var sdp = Regex.Replace(offerer.createOffer(new RTCOfferOptions()).sdp, @"(m=audio \S+ \S+) ", "$1 300 ");
            var parsed = SDP.ParseSDPDescription(sdp);
            Assert.NotNull(parsed.Unreadable);
            var signalingState = answerer.signalingState;

            Assert.Equal(SetDescriptionResultEnum.MalformedDescription, answerer.SetRemoteDescription(SdpType.offer, parsed));
            Assert.Null(answerer.remoteDescription);
            Assert.Equal(signalingState, answerer.signalingState);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Verifies that an answer that doesn't match our offer is rejected and changes nothing (RFC 9429
        /// sections 5.8.3 and 5.11): one with fewer m-lines, one with another protocol, and one with RTCP
        /// feedback our offer didn't have. The same answer unchanged is then set.
        /// </summary>
        [Theory]
        [InlineData("fewer m-lines")]
        [InlineData("another protocol")]
        [InlineData("new feedback")]
        public async Task AnswerNotMatchingOurOfferIsRejected(string change)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioVideoPeerConnection();
            var answerer = CreateAudioVideoPeerConnection();

            var offer = offerer.createOffer(new RTCOfferOptions());
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer(new RTCAnswerOptions());

            string broken;
            switch (change)
            {
                case "fewer m-lines":
                    broken = answer.sdp.Substring(0, answer.sdp.IndexOf("m=video"));
                    break;
                case "another protocol":
                    broken = Regex.Replace(answer.sdp, @"m=video (\d+) \S+ ", "m=video $1 RTP/AVP ");
                    break;
                default:
                    broken = Regex.Replace(answer.sdp, @"(a=rtpmap:96 VP8/90000\r\n)", "$1a=rtcp-fb:96 goog-remb\r\n");
                    break;
            }
            Assert.NotEqual(answer.sdp, broken);

            var result = offerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = broken });

            Assert.Equal(SetDescriptionResultEnum.AnswerDoesNotMatchOffer, result);
            Assert.Equal(RTCSignalingState.have_local_offer, offerer.signalingState);
            Assert.Null(offerer.remoteDescription);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);

            offerer.close();
            answerer.close();
        }

        private static RTCPeerConnection CreateAudioVideoPeerConnection()
        {
            var pc = CreateAudioPeerConnection();
            pc.addTrack(new MediaStreamTrack(
                SDPMediaTypesEnum.video, false,
                new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000)
                }));
            return pc;
        }

        private static RTCPeerConnection CreateAudioPeerConnection()
        {
            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(
                SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU)
                }));
            return pc;
        }
    }
}
