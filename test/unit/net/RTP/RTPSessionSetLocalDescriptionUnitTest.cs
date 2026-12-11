//-----------------------------------------------------------------------------
// Filename: RTPSessionSetLocalDescriptionUnitTest.cs
//
// Description: RTPSession's CreateOffer and CreateAnswer change nothing, as a
// WebRTC peer connection's createOffer and createAnswer don't (RFC 9429
// sections 4.1.8 and 4.1.9): SetLocalDescription makes the SDP the session's
// own, when it's sent.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTPSessionSetLocalDescriptionUnitTest
    {
        private readonly ILogger logger;

        public RTPSessionSetLocalDescriptionUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        private static RTPSession Audio(bool sdes = false)
        {
            var builder = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack();
            if (sdes)
            {
                builder.WithSdpCryptoNegotiation();
            }
            return builder.Build();
        }

        /// <summary>
        /// A local track an earlier exchange left inactive is offered in its default direction, but only goes
        /// back to it when the offer is set.
        /// </summary>
        [Fact]
        public void InactiveTrack_IsOfferedInItsDefaultDirection_AndRevertsWhenSet()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = Audio())
            {
                var track = session.AudioStream.LocalTrack;
                track.StreamStatus = MediaStreamStatusEnum.Inactive;

                var offer = session.CreateOffer(IPAddress.Loopback);

                Assert.Equal(MediaStreamStatusEnum.SendRecv, offer.Media[0].MediaStreamStatus);
                Assert.Equal(MediaStreamStatusEnum.Inactive, track.StreamStatus);

                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, offer));
                Assert.Equal(MediaStreamStatusEnum.SendRecv, track.StreamStatus);
            }
        }

        /// <summary>
        /// With SDES the answer's keys are set up when it's set, which completes the key exchange.
        /// </summary>
        [Fact]
        public void SdesAnswer_KeysAreSetUpWhenItsSet()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var offerer = Audio(true))
            using (var answerer = Audio(true))
            {
                var offer = offerer.CreateAndSetOffer(IPAddress.Loopback);
                Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetRemoteDescription(SdpType.offer, offer));

                var answer = answerer.CreateAnswer(IPAddress.Loopback);
                Assert.False(answerer.AudioStream.IsSecurityContextReady());

                Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetLocalDescription(SdpType.answer, answer));
                Assert.True(answerer.AudioStream.IsSecurityContextReady());

                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, answer));
                Assert.True(offerer.AudioStream.IsSecurityContextReady());
            }
        }

        /// <summary>
        /// An answer to an offer that was created but never set is refused, and changes nothing: the offer was
        /// never the session's own, as when code written for CreateOffer setting its offer sends one.
        /// </summary>
        [Fact]
        public void AnswerToAnOfferNeverSet_IsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var offerer = Audio())
            using (var answerer = Audio())
            {
                var offer = offerer.CreateOffer(IPAddress.Loopback);
                answerer.SetRemoteDescription(SdpType.offer, offer);
                var answer = answerer.CreateAndSetAnswer(IPAddress.Loopback);

                Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, offerer.SetRemoteDescription(SdpType.answer, answer));
                Assert.Null(offerer.RemoteDescription);

                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetLocalDescription(SdpType.offer, offer));
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, answer));
            }
        }

        /// <summary>
        /// An offer created after one was set, just to look at, doesn't stop the answer to the one that was set,
        /// and a provisional response's answer and the final response's can both be set, as SIP early media has.
        /// </summary>
        [Fact]
        public void OfferCreatedAfterOneWasSet_AndASecondAnswer_AreFine()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var offerer = Audio())
            using (var answerer = Audio())
            {
                var offer = offerer.CreateAndSetOffer(IPAddress.Loopback);
                answerer.SetRemoteDescription(SdpType.offer, offer);
                var answer = answerer.CreateAndSetAnswer(IPAddress.Loopback);

                Assert.NotNull(offerer.CreateOffer(IPAddress.Loopback));

                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, answer));
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, answer));
            }
        }

        /// <summary>
        /// Only the offer or answer last created can be set: the object CreateOffer returned, even with lines
        /// added to it, or the same SDP. Once an answer completes the exchange, the offer created before it
        /// can't be set.
        /// </summary>
        [Fact]
        public void OnlyTheLastCreatedCanBeSet()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var offerer = Audio())
            using (var answerer = Audio())
            {
                Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, offerer.SetLocalDescription(SdpType.offer, null));

                var offer = offerer.CreateOffer(IPAddress.Loopback);
                var other = SDP.ParseSDPDescription(offer.ToString() + "a=x-other:1\r\n");

                Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, offerer.SetLocalDescription(SdpType.offer, other));
                Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, offerer.SetLocalDescription(SdpType.answer, offer));
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetLocalDescription(SdpType.offer, SDP.ParseSDPDescription(offer.ToString())));

                offer.Media[0].ExtraMediaAttributes.Add("a=x-added:1");
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetLocalDescription(SdpType.offer, offer));

                answerer.SetRemoteDescription(SdpType.offer, offer);
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, answerer.CreateAndSetAnswer(IPAddress.Loopback)));

                Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, offerer.SetLocalDescription(SdpType.offer, offer));
            }
        }
    }
}
