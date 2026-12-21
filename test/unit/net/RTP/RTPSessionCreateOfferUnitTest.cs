//-----------------------------------------------------------------------------
// Filename: RTPSessionCreateOfferUnitTest.cs
//
// Description: Characterization tests for RTPSession.CreateOffer (the
// plain-RTP / SIP-VoIP offer surface, distinct from the WebRTC
// RTCPeerConnection.createOffer covered in
// RTCPeerConnectionCreateOfferUnitTest). Locks down the observable shape
// of the SDP that is produced for typical track configurations.
//
// Category 2 in the SDP-refactor test plan. Out of scope here:
//   - Answer generation (Category 3)
//   - SDES crypto negotiation deep dive (Category 5)
//
// History:
// 22 May 2026	Claude Code - Opus 4.7	Created.
// 13 Dec 2026	Claude Code - Opus 5.5	Offers have the application's direction, after a hold too.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTPSessionCreateOfferUnitTest
    {
        private readonly ILogger logger;

        public RTPSessionCreateOfferUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// CreateOffer on a session with a single PCMU audio track must
        /// return a parsed SDP with one audio m-line advertising PCMU.
        /// </summary>
        [Fact]
        public void AudioOnly_ProducesOfferWithSingleAudioMediaLine()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .Build())
            {
                SDP sdp = session.CreateOffer(IPAddress.Loopback);

                Assert.NotNull(sdp);
                SdpAssert.HasMediaLines(sdp, "audio");
                SdpAssert.HasCodec(SdpAssert.Audio(sdp), "PCMU", 0);
                logger.LogDebug("Offer SDP:\n{Sdp}", sdp.ToString());
            }
        }

        /// <summary>
        /// CreateOffer on a session with no local tracks returns null and
        /// does not throw. Documents the no-local-media contract; callers
        /// must guard against null.
        /// </summary>
        [Fact]
        public void NoLocalTracks_ReturnsNull()
        {
            using (var session = new RtpSessionBuilder().Build())
            {
                SDP sdp = session.CreateOffer(IPAddress.Loopback);

                Assert.Null(sdp);
            }
        }

        /// <summary>
        /// CreateOffer leaves RequireRenegotiation as it was. The flag says the media changed since the
        /// last exchange (a track added or removed); nothing reads it to choose between an offer and an
        /// answer any more, so making an offer doesn't set it.
        /// </summary>
        [Fact]
        public void Offer_LeavesRequireRenegotiationAsItWas()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                // A new session with a track has had nothing negotiated.
                Assert.True(session.RequireRenegotiation);
                session.CreateOffer(IPAddress.Loopback);
                Assert.True(session.RequireRenegotiation);

                // A successful SetRemoteDescription clears it, and a re-offer leaves it clear.
                SDP remote = SDP.ParseSDPDescription(SdpFixtures.AudioOnlyOfferPcmu);
                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, remote));
                Assert.False(session.RequireRenegotiation);

                session.CreateOffer(IPAddress.Loopback);

                Assert.False(session.RequireRenegotiation);
            }
        }

        [Theory]
        [InlineData(SdpType.offer)]
        [InlineData(SdpType.answer)]
        public void AddingTextToAudioCall_AppendsTextInSerialisedOffer(SdpType remoteDescriptionType)
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                session.CreateAndSetOffer(IPAddress.Loopback);
                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(remoteDescriptionType,
                        SDP.ParseSDPDescription(SdpFixtures.AudioOnlyOfferPcmu)));

                if (remoteDescriptionType == SdpType.offer)
                {
                    session.CreateAndSetAnswer(IPAddress.Loopback);
                }

                session.addTrack(new MediaStreamTrack(new TextFormat(TextCodecsEnum.T140, 98)));
                var offer = session.CreateAndSetOffer(IPAddress.Loopback);

                SdpAssert.HasMediaLines(SDP.ParseSDPDescription(offer.ToString()), "audio", "text");
            }
        }

        /// <summary>
        /// Adding audio then video produces an offer with audio m-line
        /// first, then video. Locks down the insertion-order contract that
        /// re-INVITE flows depend on.
        /// </summary>
        [Fact]
        public void AudioThenVideo_PreservesInsertionOrderInOffer()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .WithVideoTrack(96, "VP8", 90000)
                .Build())
            {
                SDP sdp = session.CreateOffer(IPAddress.Loopback);

                SdpAssert.HasMediaLines(sdp, "audio", "video");
            }
        }

        /// <summary>
        /// Inverse insertion order: adding video first must emit a video
        /// m-line ahead of the audio one.
        /// </summary>
        [Fact]
        public void VideoThenAudio_PreservesInsertionOrderInOffer()
        {
            using (var session = new RtpSessionBuilder()
                .WithVideoTrack(96, "VP8", 90000)
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .Build())
            {
                SDP sdp = session.CreateOffer(IPAddress.Loopback);

                SdpAssert.HasMediaLines(sdp, "video", "audio");
            }
        }

        /// <summary>
        /// The supplied connectionAddress (an IPv4 loopback in this test)
        /// must appear on the SDP c= line. Sanity check that the offered
        /// SDP carries a routable destination.
        /// </summary>
        [Fact]
        public void Offer_UsesSuppliedConnectionAddressOnCLine()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                SDP sdp = session.CreateOffer(IPAddress.Loopback);

                Assert.NotNull(sdp.Connection);
                Assert.Equal(IPAddress.Loopback.ToString(), sdp.Connection.ConnectionAddress);
            }
        }

        /// <summary>
        /// An IPv6 connection address gets propagated to the SDP c= line
        /// and the address-type field flips to IP6. Locks down the dual-
        /// stack handling in GetSdpConnectionAddress.
        /// </summary>
        [Fact]
        public void Offer_UsesIPv6ConnectionAddressOnCLine()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                SDP sdp = session.CreateOffer(IPAddress.IPv6Loopback);

                Assert.NotNull(sdp.Connection);
                Assert.Equal(IPAddress.IPv6Loopback.ToString(), sdp.Connection.ConnectionAddress);
                Assert.Equal("IP6", sdp.Connection.ConnectionAddressType);
            }
        }

        /// <summary>
        /// A track an earlier exchange left inactive (set directly here, as an inactive answer
        /// leaves it) is offered in its default direction, and goes back to it when the offer is
        /// set. Mirrors the RTCPeerConnection behaviour from Category 2's WebRTC tests. One the
        /// application set inactive stays inactive (InactiveSetByApplication_IsOfferedInactive).
        /// </summary>
        [Fact]
        public void InactiveLocalTrack_RevertsToDefaultStreamStatusOnOffer()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                session.AudioStream.LocalTrack.StreamStatus = MediaStreamStatusEnum.Inactive;
                Assert.Equal(MediaStreamStatusEnum.Inactive, session.AudioStream.LocalTrack.StreamStatus);

                session.CreateAndSetOffer(IPAddress.Loopback);

                Assert.Equal(MediaStreamStatusEnum.SendRecv, session.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// A track configured with SendOnly stays SendOnly through offer
        /// generation — only Inactive gets reverted (per
        /// InactiveLocalTrack_RevertsToDefaultStreamStatusOnOffer). The
        /// produced SDP must reflect the configured direction.
        /// </summary>
        [Fact]
        public void SendOnlyLocalTrack_OfferAdvertisesSendOnly()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack(direction: MediaStreamStatusEnum.SendOnly)
                .Build())
            {
                SDP sdp = session.CreateOffer(IPAddress.Loopback);

                SdpAssert.HasDirection(SdpAssert.Audio(sdp), MediaStreamStatusEnum.SendOnly);
            }
        }

        /// <summary>
        /// Hold by direction (RFC 3264 section 8.4): sendonly, then inactive, then sendrecv again.
        /// The track the application set inactive is offered inactive, on its media port, not in its
        /// default direction, and stays inactive after an inactive answer, so a re-offer that
        /// changes nothing else keeps the call on hold.
        /// </summary>
        [Fact]
        public void InactiveSetByApplication_IsOfferedInactive()
        {
            using (var offerer = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build())
            using (var answerer = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build())
            {
                Exchange(offerer, answerer);

                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                var (hold, holdAnswer) = Exchange(offerer, answerer);
                SdpAssert.HasDirection(SdpAssert.Audio(hold), MediaStreamStatusEnum.SendOnly);
                SdpAssert.HasDirection(SdpAssert.Audio(holdAnswer), MediaStreamStatusEnum.RecvOnly);

                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.Inactive);
                var (inactive, inactiveAnswer) = Exchange(offerer, answerer);
                SdpAssert.HasDirection(SdpAssert.Audio(inactive), MediaStreamStatusEnum.Inactive);
                SdpAssert.IsAccepted(SdpAssert.Audio(inactive));
                SdpAssert.HasDirection(SdpAssert.Audio(inactiveAnswer), MediaStreamStatusEnum.Inactive);
                Assert.Equal(MediaStreamStatusEnum.Inactive, offerer.AudioStream.LocalTrack.StreamStatus);

                var (again, _) = Exchange(offerer, answerer);
                SdpAssert.HasDirection(SdpAssert.Audio(again), MediaStreamStatusEnum.Inactive);

                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
                var (resume, resumeAnswer) = Exchange(offerer, answerer);
                SdpAssert.HasDirection(SdpAssert.Audio(resume), MediaStreamStatusEnum.SendRecv);
                SdpAssert.HasDirection(SdpAssert.Audio(resumeAnswer), MediaStreamStatusEnum.SendRecv);
            }
        }

        /// <summary>
        /// A sendonly hold the far end answers inactive (RFC 3264 section 6.1 allows it) leaves the
        /// track inactive, but the next offer has the application's direction, sendonly, not the
        /// track's default: sendrecv would take the call off hold. The track doesn't send until the
        /// far end answers that offer (RFC 3264 section 7).
        /// </summary>
        [Fact]
        public void SendOnlyHoldAnsweredInactive_IsOfferedSendOnlyAgain()
        {
            using (var offerer = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build())
            using (var answerer = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build())
            {
                Exchange(offerer, answerer);

                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                var (hold, _) = Exchange(offerer, answerer,
                    answer => answer.Replace("a=recvonly", "a=inactive"));
                SdpAssert.HasDirection(SdpAssert.Audio(hold), MediaStreamStatusEnum.SendOnly);
                Assert.Equal(MediaStreamStatusEnum.Inactive, offerer.AudioStream.LocalTrack.StreamStatus);

                SDP reoffer = offerer.CreateAndSetOffer(IPAddress.Loopback);

                SdpAssert.HasDirection(SdpAssert.Audio(reoffer), MediaStreamStatusEnum.SendOnly);
                Assert.Equal(MediaStreamStatusEnum.Inactive, offerer.AudioStream.LocalTrack.StreamStatus);

                Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(reoffer.ToString())));
                SDP answer = answerer.CreateAndSetAnswer(IPAddress.Loopback);
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, SDP.ParseSDPDescription(answer.ToString())));

                SdpAssert.HasDirection(SdpAssert.Audio(answer), MediaStreamStatusEnum.RecvOnly);
                Assert.Equal(MediaStreamStatusEnum.SendOnly, offerer.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// Held by the far end (its sendonly offer answered recvonly), the application setting sendrecv
        /// doesn't make the track send: the far end's description says it doesn't receive (RFC 3264
        /// section 7). The offer it makes is sendrecv, and the track still doesn't send once that offer is
        /// set, only once the far end's answer allows it.
        /// </summary>
        [Fact]
        public void SetMediaStreamStatus_SendsOnlyAsFarAsTheFarEndAllows()
        {
            using (var held = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build())
            using (var holder = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build())
            {
                Exchange(held, holder);

                holder.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                Exchange(holder, held);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, held.AudioStream.LocalTrack.StreamStatus);

                held.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, held.AudioStream.LocalTrack.StreamStatus);

                SDP offer = held.CreateAndSetOffer(IPAddress.Loopback);
                SdpAssert.HasDirection(SdpAssert.Audio(offer), MediaStreamStatusEnum.SendRecv);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, held.AudioStream.LocalTrack.StreamStatus);

                holder.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
                Assert.Equal(SetDescriptionResultEnum.OK, holder.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(offer.ToString())));
                SDP answer = holder.CreateAndSetAnswer(IPAddress.Loopback);
                Assert.Equal(SetDescriptionResultEnum.OK, held.SetRemoteDescription(SdpType.answer, SDP.ParseSDPDescription(answer.ToString())));

                SdpAssert.HasDirection(SdpAssert.Audio(answer), MediaStreamStatusEnum.SendRecv);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, held.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// The far end holds the call: sendonly, answered recvonly. An offer from this end then has the
        /// application's direction, sendrecv, not the recvonly its answer left the track at (RFC 9429
        /// section 4.2.3; RFC 6337 section 5.3: a UA that didn't start the hold offers sendrecv). The far
        /// end, still holding, answers sendonly, which leaves this end receiving only (RFC 3264 section 7),
        /// and the offer after that is sendrecv again. When the far end resumes, this end sends again.
        /// </summary>
        [Fact]
        public void HeldByFarEnd_IsOfferedApplicationsDirection()
        {
            using (var held = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build())
            using (var holder = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build())
            {
                Exchange(held, holder);

                holder.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                var (_, holdAnswer) = Exchange(holder, held);
                SdpAssert.HasDirection(SdpAssert.Audio(holdAnswer), MediaStreamStatusEnum.RecvOnly);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, held.AudioStream.LocalTrack.StreamStatus);

                var (reoffer, reofferAnswer) = Exchange(held, holder);
                SdpAssert.HasDirection(SdpAssert.Audio(reoffer), MediaStreamStatusEnum.SendRecv);
                SdpAssert.HasDirection(SdpAssert.Audio(reofferAnswer), MediaStreamStatusEnum.SendOnly);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, held.AudioStream.LocalTrack.StreamStatus);

                var (again, _) = Exchange(held, holder);
                SdpAssert.HasDirection(SdpAssert.Audio(again), MediaStreamStatusEnum.SendRecv);

                holder.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
                var (_, resumeAnswer) = Exchange(held, holder);
                SdpAssert.HasDirection(SdpAssert.Audio(resumeAnswer), MediaStreamStatusEnum.SendRecv);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, held.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// For SIP, removing a local track removes its stream: the next offer declines the m-line with
        /// port 0 (RFC 3264 section 8.2), keeping its place. (A peer connection offers it recvonly, as
        /// W3C WebRTC's removeTrack has it.)
        /// </summary>
        [Fact]
        public void RemovedTrack_IsOfferedDeclined()
        {
            using (var offerer = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().WithVideoTrack().Build())
            using (var answerer = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().WithVideoTrack().Build())
            {
                Exchange(offerer, answerer);

                Assert.True(offerer.removeTrack(offerer.VideoStream.LocalTrack));
                SDP reoffer = offerer.CreateAndSetOffer(IPAddress.Loopback);

                SdpAssert.HasMediaLines(reoffer, "audio", "video");
                SdpAssert.IsAccepted(SdpAssert.Audio(reoffer));
                SdpAssert.IsRejected(SdpAssert.Video(reoffer));
            }
        }

        /// <summary>
        /// An offer from one session, set as the other's remote offer, and its answer set back: a
        /// complete exchange. The answer can be edited before it's set, as a far end would write it.
        /// </summary>
        private static (SDP Offer, SDP Answer) Exchange(RTPSession offerer, RTPSession answerer, System.Func<string, string> editAnswer = null)
        {
            SDP offer = offerer.CreateAndSetOffer(IPAddress.Loopback);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(offer.ToString())));
            SDP answer = answerer.CreateAndSetAnswer(IPAddress.Loopback);
            string answerSdp = editAnswer != null ? editAnswer(answer.ToString()) : answer.ToString();
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, SDP.ParseSDPDescription(answerSdp)));
            return (offer, SDP.ParseSDPDescription(answerSdp));
        }

        /// <summary>
        /// RecvOnly direction is preserved through offer generation.
        /// </summary>
        [Fact]
        public void RecvOnlyLocalTrack_OfferAdvertisesRecvOnly()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack(direction: MediaStreamStatusEnum.RecvOnly)
                .Build())
            {
                SDP sdp = session.CreateOffer(IPAddress.Loopback);

                SdpAssert.HasDirection(SdpAssert.Audio(sdp), MediaStreamStatusEnum.RecvOnly);
            }
        }

        /// <summary>
        /// Two sessions built from the same builder spec produce SDPs that
        /// match after normalisation. Same idea as the WebRTC counterpart
        /// — locks down the deterministic portion of plain-RTP offer
        /// generation so any structural change in the refactor surfaces
        /// immediately.
        /// </summary>
        [Fact]
        public void TwoSessionsSameBuilder_ProduceIdenticalNormalisedOffers()
        {
            string sdp1, sdp2;
            using (var s1 = new RtpSessionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .Build())
            {
                sdp1 = s1.CreateOffer(IPAddress.Loopback).ToString();
            }
            using (var s2 = new RtpSessionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .Build())
            {
                sdp2 = s2.CreateOffer(IPAddress.Loopback).ToString();
            }

            Assert.Equal(
                SdpNormaliser.NormaliseCompact(sdp1),
                SdpNormaliser.NormaliseCompact(sdp2));
        }
    }
}
