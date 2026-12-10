//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionRemoteSdpUnitTest.cs
//
// Description: Unit tests for setRemoteDescription given an SDP that is empty or
// that has a line the parser can't use. Each comes back as a result instead of
// an exception the application has to catch.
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
        /// Verifies that an offer with an rtpmap out of RTP's payload type range is set, without that format.
        /// It used to throw out of setRemoteDescription.
        /// </summary>
        [Fact]
        public void OfferWithRtpmapPayloadTypeOutOfRangeIsSet()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            var answerer = CreateAudioPeerConnection();

            var offer = offerer.createOffer(new RTCOfferOptions());
            var sdp = Regex.Replace(offer.sdp, @"(m=audio[^\r\n]*\r\n)", "$1a=rtpmap:128 opus/48000/2\r\n");
            Assert.Contains("a=rtpmap:128 ", sdp);

            var result = answerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp });

            Assert.Equal(SetDescriptionResultEnum.OK, result);
            Assert.DoesNotContain(128, answerer.remoteDescription.sdp.Media.Single().MediaFormats.Keys);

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
