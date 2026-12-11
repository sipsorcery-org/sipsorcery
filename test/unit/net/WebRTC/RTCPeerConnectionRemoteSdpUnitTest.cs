//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionRemoteSdpUnitTest.cs
//
// Description: Unit tests for setRemoteDescription given an SDP that is empty,
// that has a line the parser can't use, or that is an answer not matching our
// offer. Each comes back as a result instead of an exception the application
// has to catch, and changes nothing. Also the parsed-SDP overload, and when
// the description is set for an event handler.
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

        /// <summary>
        /// Verifies that the SetRemoteDescription(SdpType, SDP) overload uses the SDP it's given, without writing
        /// it out and parsing it again, and that a null one returns NoRemoteMedia.
        /// </summary>
        [Fact]
        public void ParsedOfferIsUsedAsItIs()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            var answerer = CreateAudioPeerConnection();

            Assert.Equal(SetDescriptionResultEnum.NoRemoteMedia, answerer.SetRemoteDescription(SdpType.offer, null));

            var parsed = SDP.ParseSDPDescription(offerer.createOffer(new RTCOfferOptions()).sdp);

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetRemoteDescription(SdpType.offer, parsed));
            Assert.Same(parsed, answerer.remoteDescription.sdp);
            Assert.Same(parsed, answerer.RemoteDescription);
            Assert.Equal(RTCSignalingState.have_remote_offer, answerer.signalingState);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Verifies that remoteDescription is set when OnRemoteDescriptionChanged is raised, so a handler can
        /// answer from it.
        /// </summary>
        [Fact]
        public void HandlerOfRemoteDescriptionChangedCanAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            var answerer = CreateAudioPeerConnection();

            RTCSessionDescription seen = null;
            RTCSessionDescriptionInit answer = null;
            answerer.OnRemoteDescriptionChanged += sdp =>
            {
                seen = answerer.remoteDescription;
                answer = answerer.createAnswer(new RTCAnswerOptions());
            };

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offerer.createOffer(new RTCOfferOptions())));

            Assert.NotNull(seen);
            Assert.Equal(RTCSdpType.offer, seen.type);
            Assert.Same(answerer.RemoteDescription, seen.sdp);
            Assert.NotNull(answer);
            Assert.Contains("m=audio", answer.sdp);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Verifies that a DTLS fingerprint that isn't hex bytes separated by colons is rejected (RFC 8122
        /// section 5, RFC 9429 section 5.8) and changes nothing.
        /// </summary>
        [Theory]
        [InlineData("ZZ")]
        [InlineData("A")]
        [InlineData("AABB")]
        public void FingerprintThatIsNotHexBytesIsRejected(string firstByte)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            var answerer = CreateAudioPeerConnection();

            var offer = offerer.createOffer(new RTCOfferOptions()).sdp;
            var broken = Regex.Replace(offer, @"(a=fingerprint:sha-256 )[0-9A-F]{2}", "${1}" + firstByte);
            Assert.NotEqual(offer, broken);

            var result = answerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = broken });

            Assert.Equal(SetDescriptionResultEnum.MalformedDescription, result);
            Assert.Null(answerer.remoteDescription);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer }));

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Verifies that an answer taking a data channel on a transport we don't have is rejected before
        /// anything is applied: it doesn't match our offer (RFC 9429 section 5.8.3), which an answer is checked
        /// against before the data channel's transport is.
        /// </summary>
        [Fact]
        public async Task AnswerWithDataChannelOnAnotherTransportIsRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            await offerer.createDataChannel("dc");
            var answerer = CreateAudioPeerConnection();

            var offer = offerer.createOffer(new RTCOfferOptions());
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(offer));
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer(new RTCAnswerOptions());
            Assert.Matches(@"m=application [1-9]\d* UDP/DTLS/SCTP webrtc-datachannel", answer.sdp);

            var broken = Regex.Replace(answer.sdp, @"(m=application \d+) UDP/DTLS/SCTP", "$1 UDP/SCTP");
            var result = offerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = broken });

            Assert.Equal(SetDescriptionResultEnum.AnswerDoesNotMatchOffer, result);
            Assert.Null(offerer.remoteDescription);
            Assert.Null(offerer.RemoteDescription);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Verifies that SCTP is held back when our answer rejects the offer's data channel m-line, here one on
        /// SCTP over plain UDP, and released by a later offer with a data channel we take.
        /// </summary>
        [Fact]
        public async Task RejectedDataChannelHoldsSctpBack()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            await offerer.createDataChannel("dc");
            var answerer = CreateAudioPeerConnection();
            var rejected = typeof(RTCPeerConnection).GetField("_isRemoteDataChannelRejected",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.NotNull(rejected);

            var offer = offerer.createOffer(new RTCOfferOptions()).sdp;
            var plainUdp = Regex.Replace(offer, @"(m=application \d+) UDP/DTLS/SCTP", "$1 UDP/SCTP");
            Assert.NotEqual(offer, plainUdp);

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = plainUdp }));
            Assert.Contains("m=application 0 UDP/SCTP", answerer.createAnswer(new RTCAnswerOptions()).sdp);
            Assert.True((bool)rejected.GetValue(answerer));

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer }));
            Assert.False((bool)rejected.GetValue(answerer));

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Verifies that the web socket signalling client sends no answer to an offer it couldn't set, and
        /// answers one it could.
        /// </summary>
        [Fact]
        public async Task WebSocketClientDoesNotAnswerAnOfferThatFailed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreateAudioPeerConnection();
            var offer = offerer.createOffer(new RTCOfferOptions());
            var broken = new RTCSessionDescriptionInit
            {
                type = RTCSdpType.offer,
                sdp = Regex.Replace(offer.sdp, @"(a=fingerprint:sha-256 )[0-9A-F]{2}", "${1}ZZ")
            };

            var client = new WebRTCWebSocketClient("ws://127.0.0.1:1", () => Task.FromResult(CreateAudioPeerConnection()));
            var onMessage = typeof(WebRTCWebSocketClient).GetMethod("OnMessage",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Assert.NotNull(onMessage);

            var failed = CreateAudioPeerConnection();
            Assert.Null(await (Task<string>)onMessage.Invoke(client, new object[] { broken.toJSON(), failed }));
            Assert.True(failed.IsClosed);

            var answerer = CreateAudioPeerConnection();
            var answer = await (Task<string>)onMessage.Invoke(client, new object[] { offer.toJSON(), answerer });
            Assert.True(RTCSessionDescriptionInit.TryParse(answer, out var answerInit));
            Assert.Equal(RTCSdpType.answer, answerInit.type);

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
