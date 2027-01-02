//-----------------------------------------------------------------------------
// Filename: RTPSessionRtcpMuxUnitTest.cs
//
// Description: Unit tests for negotiating rtcp-mux (RFC 5761 section 5.1.1) on a
// SIP call. RTCP through a TURN server is tested in TurnClientUnitTest.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 02 Jan 2027  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Net;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTPSessionRtcpMuxUnitTest
    {
        private const string MUX = "a=rtcp-mux";
        private const int RELAY_PORT = 50000;

        private static readonly IPAddress RemoteAddress = IPAddress.Parse("192.0.2.10");
        private static readonly IPEndPoint RtpEndPoint = new IPEndPoint(RemoteAddress, 49170);
        private static readonly IPEndPoint RtcpEndPoint = new IPEndPoint(RemoteAddress, 49171);

        private static RTPSession CreateSession(bool isRelayed, bool isRtcpMultiplexed = false)
        {
            var session = new RTPSession(new RtpSessionConfig { IsRtcpMultiplexed = isRtcpMultiplexed, BindAddress = IPAddress.Loopback });
            session.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));
            if (isRelayed)
            {
                SetRelay(session.AudioStream);
            }
            return session;
        }

        /// <summary>Gives a stream a relay, as UseTurn does, without a TURN server.</summary>
        private static void SetRelay(MediaStream stream) => stream.RtpRelayEndPoint = new TurnRelayEndPoint
        {
            RelayServerEndPoint = new IPEndPoint(IPAddress.Parse("198.51.100.1"), 3478),
            RemotePeerRelayEndPoint = new IPEndPoint(IPAddress.Parse("198.51.100.1"), RELAY_PORT),
        };

        private static SDP Remote(string extra = "") => SDP.ParseSDPDescription(
            "v=0\r\no=- 1 1 IN IP4 192.0.2.10\r\ns=-\r\nc=IN IP4 192.0.2.10\r\nt=0 0\r\n" +
            $"m=audio 49170 RTP/AVP 0\r\na=rtpmap:0 PCMU/8000\r\n{extra}\r\n");

        private static void SendOffer(RTPSession session) =>
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, session.CreateOffer(null)));

        private static void Receive(RTPSession session, SdpType type, SDP sdp) =>
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(type, sdp));

        private static SDP SendAnswer(RTPSession session)
        {
            var answer = session.CreateAnswer(null);
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.answer, answer));
            return answer;
        }

        private static bool HasMux(SDP sdp, int index = 0) =>
            SDP.ParseSDPDescription(sdp.ToString()).Media[index].ExtraMediaAttributes.Count(x => x == MUX) == 1;

        private static void AssertRtcp(RTPSession session, bool isMultiplexed, IPEndPoint destination)
        {
            Assert.Equal(isMultiplexed, session.AudioStream.IsRtcpMultiplexed);
            Assert.Equal(destination, session.AudioStream.ControlDestinationEndPoint);
        }

        /// <summary>A stream asks for rtcp-mux if it's relayed, or the session has no RTCP socket.</summary>
        [Theory]
        [InlineData(false, false, false)]
        [InlineData(true, false, true)]
        [InlineData(false, true, true)]
        public void OfferHasRtcpMuxWhereItIsWanted(bool isRelayed, bool isRtcpMultiplexed, bool expected)
        {
            using var session = CreateSession(isRelayed, isRtcpMultiplexed);

            var offer = session.CreateOffer(null);

            Assert.Equal(expected, HasMux(offer));
            Assert.Equal(expected, offer.ToString().Contains(MUX));
        }

        /// <summary>It's for each stream: one that isn't relayed doesn't ask because another is.</summary>
        [Fact]
        public void OfferHasRtcpMuxOnlyOnTheRelayedStream()
        {
            using var session = CreateSession(true);
            session.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000) }));

            var offer = session.CreateOffer(null);

            Assert.True(HasMux(offer, 0));
            Assert.False(HasMux(offer, 1));
        }

        [Theory]
        [InlineData(MUX, true)]
        [InlineData("", false)]
        [InlineData("a=rtcp-mux-only", false)]
        public void AnswerDecidesWhetherOurOffersRtcpMuxIsUsed(string attribute, bool expected)
        {
            using var session = CreateSession(true);

            SendOffer(session);
            Assert.False(session.AudioStream.IsRtcpMultiplexed);

            Receive(session, SdpType.answer, Remote(attribute));

            AssertRtcp(session, expected, expected ? RtpEndPoint : RtcpEndPoint);
            Assert.Equal(RtpEndPoint, session.AudioStream.DestinationEndPoint);
        }

        /// <summary>RFC 5761 section 5.1.1: an answer can't have it if the offer didn't.</summary>
        [Fact]
        public void AnswerWithRtcpMuxWeDidNotOfferIsIgnored()
        {
            using var session = CreateSession(false);

            SendOffer(session);
            Receive(session, SdpType.answer, Remote(MUX));

            AssertRtcp(session, false, RtcpEndPoint);
        }

        /// <summary>Our answer has it if the offer did, relayed or not.</summary>
        [Theory]
        [InlineData(true, MUX, true)]
        [InlineData(true, "", false)]
        [InlineData(false, MUX, true)]
        [InlineData(false, "", false)]
        public void AnswerHasRtcpMuxIfOffered(bool isRelayed, string attribute, bool expected)
        {
            using var session = CreateSession(isRelayed);

            Receive(session, SdpType.offer, Remote(attribute));
            var answer = SendAnswer(session);

            Assert.Equal(expected, HasMux(answer));
            AssertRtcp(session, expected, expected ? RtpEndPoint : RtcpEndPoint);
        }

        /// <summary>
        /// A session with no RTCP socket multiplexes whatever the SDP says, but doesn't answer with an attribute the
        /// offer didn't have.
        /// </summary>
        [Theory]
        [InlineData(MUX, true)]
        [InlineData("", false)]
        public void SessionWithoutAnRtcpSocketAlwaysMultiplexes(string attribute, bool isAnswered)
        {
            using var session = CreateSession(false, isRtcpMultiplexed: true);

            Receive(session, SdpType.offer, Remote(attribute));
            Assert.Equal(isAnswered, HasMux(SendAnswer(session)));
            AssertRtcp(session, true, RtpEndPoint);
        }

        /// <summary>A re-offer of ours on a call that isn't relayed keeps what their offer agreed, as for a hold.</summary>
        [Theory]
        [InlineData(MUX, true)]
        [InlineData("", false)]
        public void OurReOfferKeepsWhatWasAgreed(string attribute, bool expected)
        {
            using var session = CreateSession(false);
            Receive(session, SdpType.offer, Remote(attribute));
            SendAnswer(session);

            session.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
            var reOffer = session.CreateOffer(null);
            Assert.Equal(expected, HasMux(reOffer));
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, reOffer));
            Receive(session, SdpType.answer, Remote(attribute));

            AssertRtcp(session, expected, expected ? RtpEndPoint : RtcpEndPoint);
        }

        [Fact]
        public void AnswerRejectingTheStreamHasNoRtcpMux()
        {
            using var session = CreateSession(true);
            var offer = SDP.ParseSDPDescription(
                "v=0\r\no=- 1 1 IN IP4 192.0.2.10\r\ns=-\r\nc=IN IP4 192.0.2.10\r\nt=0 0\r\n" +
                "m=audio 0 RTP/AVP 0\r\na=rtpmap:0 PCMU/8000\r\na=rtcp-mux\r\n");

            Receive(session, SdpType.offer, offer);

            Assert.DoesNotContain(MUX, SendAnswer(session).ToString());
        }

        /// <summary>Each remote re-offer decides again, and our own changes nothing until it's answered.</summary>
        [Fact]
        public void ReOffersNegotiateRtcpMuxAgain()
        {
            using var session = CreateSession(true);
            SendOffer(session);
            Receive(session, SdpType.answer, Remote(MUX));
            AssertRtcp(session, true, RtpEndPoint);

            Receive(session, SdpType.offer, Remote());
            Assert.False(HasMux(SendAnswer(session)));
            AssertRtcp(session, false, RtcpEndPoint);

            var reOffer = session.CreateOffer(null);
            Assert.True(HasMux(reOffer));
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, reOffer));
            AssertRtcp(session, false, RtcpEndPoint);

            Receive(session, SdpType.answer, Remote(MUX));
            AssertRtcp(session, true, RtpEndPoint);
        }

        /// <summary>
        /// RFC 5761 section 5.1.2: the parties a call forks to can answer the one offer differently. The answer
        /// set last is the one in use, whichever way round they come.
        /// </summary>
        [Theory]
        [InlineData(MUX, "", false)]
        [InlineData("", MUX, true)]
        public void ForkedAnswersEachDecide(string first, string second, bool expected)
        {
            using var session = CreateSession(true);
            SendOffer(session);

            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteProvisionalAnswer(Remote(first)));
            Assert.Equal(!expected, session.AudioStream.IsRtcpMultiplexed);

            Receive(session, SdpType.answer, Remote(second));
            AssertRtcp(session, expected, expected ? RtpEndPoint : RtcpEndPoint);
        }
    }
}
