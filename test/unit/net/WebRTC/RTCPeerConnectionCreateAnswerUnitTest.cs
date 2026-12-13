//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionCreateAnswerUnitTest.cs
//
// Description: Characterization tests for RTCPeerConnection.createAnswer.
// Pairs with RTCPeerConnectionCreateOfferUnitTest (Category 2) — locks
// down the observable shape of the answer SDP produced after a remote
// offer is set.
//
// Category 3 in the SDP-refactor test plan. The existing
// RTCPeerConnectionAnswerUnitTest already covers the RFC 4145 setup
// requirement (no actpass in an answer); this file fills the rest of
// the matrix.
//
// Out of scope here:
//   - Codec / payload-type matching (Category 4)
//   - Header-extension negotiation deep dive (Category 6)
//   - RTCP session lifecycle (Category 9)
//
// History:
// 22 May 2026	Claude Code - Opus 4.7	Created.
// 13 Dec 2026	Claude Code - Opus 5.5	A track the application set inactive is answered inactive.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionCreateAnswerUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionCreateAnswerUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// createAnswer must throw when no remote description has been set.
        /// The current implementation throws ApplicationException; locking
        /// down the exception type here so a refactor can't quietly change
        /// it to a typed RTCError or similar.
        /// </summary>
        [Fact]
        public void NoRemoteDescriptionSet_Throws()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                Assert.Throws<ApplicationException>(() => pc.createAnswer(null));
            }
        }

        /// <summary>
        /// Answer to a basic audio-only offer is itself an audio-only
        /// answer, of type=answer, with non-empty sdp.
        /// </summary>
        [Fact]
        public void AudioOnlyOffer_AudioOnlyLocal_ProducesAudioAnswer()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU).Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU).Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

                var answerInit = answerer.createAnswer();

                Assert.NotNull(answerInit);
                Assert.Equal(RTCSdpType.answer, answerInit.type);
                Assert.False(string.IsNullOrEmpty(answerInit.sdp));

                SDP answerSdp = SdpAssert.Parse(answerInit.sdp);
                SdpAssert.HasMediaLines(answerSdp, "audio");
                SdpAssert.HasCodec(SdpAssert.Audio(answerSdp), "PCMU", 0);
            }
        }

        /// <summary>
        /// Answer to a video-only offer is a video-only answer.
        /// </summary>
        [Fact]
        public void VideoOnlyOffer_VideoOnlyLocal_ProducesVideoAnswer()
        {
            using (var offerer = new PeerConnectionBuilder().WithVideoTrack(96, "VP8", 90000).Build())
            using (var answerer = new PeerConnectionBuilder().WithVideoTrack(96, "VP8", 90000).Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                answerer.setRemoteDescription(offer);

                var answerInit = answerer.createAnswer();

                SDP answerSdp = SdpAssert.Parse(answerInit.sdp);
                SdpAssert.HasMediaLines(answerSdp, "video");
                SdpAssert.HasCodec(SdpAssert.Video(answerSdp), "VP8", 96);
            }
        }

        /// <summary>
        /// When the offer has both audio and video and the local side has
        /// both too, the answer must include both m-lines in the same
        /// order as the offer.
        /// </summary>
        [Fact]
        public void AudioVideoOffer_AnswerHasBothLinesInOfferOrder()
        {
            using (var offerer = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .WithVideoTrack(96, "VP8", 90000)
                .Build())
            using (var answerer = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .WithVideoTrack(96, "VP8", 90000)
                .Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                answerer.setRemoteDescription(offer);

                var answerInit = answerer.createAnswer();

                SDP answerSdp = SdpAssert.Parse(answerInit.sdp);
                SdpAssert.HasMediaLines(answerSdp, "audio", "video");
            }
        }

        /// <summary>
        /// Every m-line in the answer must carry ICE credentials, a DTLS
        /// fingerprint, and the SDP must declare a BUNDLE group. These
        /// are non-negotiable transport bits per the WebRTC spec.
        /// </summary>
        [Fact]
        public void Answer_AlwaysIncludesIceFingerprintAndBundle()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                answerer.setRemoteDescription(offer);

                var answerInit = answerer.createAnswer();
                SDP answerSdp = SdpAssert.Parse(answerInit.sdp);

                SdpAssert.HasIceCredentials(answerSdp);
                SdpAssert.HasFingerprint(answerSdp);
                SdpAssert.HasBundle(answerSdp);
            }
        }

        /// <summary>
        /// Per RFC 4145 §4.1 and RFC 5763 §5, an SDP answer must declare
        /// a=setup:active or a=setup:passive, never actpass. The default
        /// for the answerer (when IceRole isn't explicitly active) is
        /// passive. Verified across both m-lines of an audio+video answer.
        /// </summary>
        [Fact]
        public void Answer_EveryMediaLineHasSetupActiveOrPassiveNeverActpass()
        {
            using (var offerer = new PeerConnectionBuilder()
                .WithAudioTrack()
                .WithVideoTrack()
                .Build())
            using (var answerer = new PeerConnectionBuilder()
                .WithAudioTrack()
                .WithVideoTrack()
                .Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                answerer.setRemoteDescription(offer);

                var answerInit = answerer.createAnswer();
                SDP answerSdp = SdpAssert.Parse(answerInit.sdp);

                Assert.NotEmpty(answerSdp.Media);
                foreach (var media in answerSdp.Media)
                {
                    Assert.NotNull(media.IceRole);
                    Assert.NotEqual(IceRolesEnum.actpass, media.IceRole.Value);
                    Assert.True(
                        media.IceRole.Value == IceRolesEnum.active ||
                        media.IceRole.Value == IceRolesEnum.passive,
                        $"Answer m-line {media.Media} had setup:{media.IceRole}.");
                }
                Assert.DoesNotContain("a=setup:actpass", answerInit.sdp);
            }
        }

        /// <summary>
        /// A local track left inactive is answered in its DefaultStreamStatus (as createOffer offers it), and
        /// goes back to it when the answer is set as the local description, not when it's created (RFC 9429
        /// section 4.1.9).
        /// </summary>
        [Fact]
        public async Task InactiveLocalTrack_IsAnsweredInDefaultDirection_AndRevertsWhenSet()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                answerer.setRemoteDescription(offer);

                answerer.AudioStream.LocalTrack.StreamStatus = MediaStreamStatusEnum.Inactive;

                var answer = answerer.createAnswer();

                Assert.Equal(MediaStreamStatusEnum.SendRecv, SdpAssert.Parse(answer.sdp).Media.Single().MediaStreamStatus);
                Assert.Equal(MediaStreamStatusEnum.Inactive, answerer.AudioStream.LocalTrack.StreamStatus);
                Assert.Equal(RTCSignalingState.have_remote_offer, answerer.signalingState);

                Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));

                Assert.Equal(MediaStreamStatusEnum.SendRecv, answerer.AudioStream.LocalTrack.StreamStatus);
                Assert.Equal(RTCSignalingState.stable, answerer.signalingState);
            }
        }

        /// <summary>
        /// X_ExcludeIceCandidates option suppresses a=candidate lines in
        /// the produced answer SDP. Matches the equivalent option on
        /// createOffer.
        /// </summary>
        [Fact]
        public void AnswerOptions_ExcludeIceCandidates_ProducesSdpWithNoCandidateLines()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                answerer.setRemoteDescription(offer);

                var answerInit = answerer.createAnswer(new RTCAnswerOptions { X_ExcludeIceCandidates = true });

                Assert.DoesNotContain("a=candidate:", answerInit.sdp);
            }
        }

        /// <summary>
        /// Two independent answerers, given functionally-identical offers,
        /// produce SDPs that match after normalisation. Locks down the
        /// deterministic portion of answer generation so any structural
        /// change in the refactor (attribute ordering, capability set,
        /// rtcp-mux/setup placement) surfaces immediately.
        /// </summary>
        [Fact]
        public void TwoAnswerersSameOfferShape_ProduceIdenticalNormalisedAnswers()
        {
            string answer1, answer2;
            using (var offerer1 = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU).Build())
            using (var answerer1 = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU).Build())
            {
                var o1 = offerer1.createOffer(new RTCOfferOptions());
                answerer1.setRemoteDescription(o1);
                answer1 = answerer1.createAnswer().sdp;
            }
            using (var offerer2 = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU).Build())
            using (var answerer2 = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU).Build())
            {
                var o2 = offerer2.createOffer(new RTCOfferOptions());
                answerer2.setRemoteDescription(o2);
                answer2 = answerer2.createAnswer().sdp;
            }

            Assert.Equal(
                SdpNormaliser.NormaliseCompact(answer1),
                SdpNormaliser.NormaliseCompact(answer2));
        }

        /// <summary>
        /// When the offer has both audio and video but the answerer only
        /// has a local audio track, createAnswer still emits both m-lines
        /// (the unmatched video gets an Inactive local track created by
        /// SetRemoteDescription). The video m-line in the answer is
        /// present but Inactive.
        /// </summary>
        [Fact]
        public void AudioVideoOffer_AudioOnlyLocal_AnswerStillHasBothLines()
        {
            using (var offerer = new PeerConnectionBuilder()
                .WithAudioTrack()
                .WithVideoTrack()
                .Build())
            using (var answerer = new PeerConnectionBuilder()
                .WithAudioTrack()
                .Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                answerer.setRemoteDescription(offer);

                var answerInit = answerer.createAnswer();
                SDP answerSdp = SdpAssert.Parse(answerInit.sdp);

                SdpAssert.HasMediaLines(answerSdp, "audio", "video");
                SdpAssert.HasDirection(SdpAssert.Audio(answerSdp), MediaStreamStatusEnum.SendRecv);
                SdpAssert.HasDirection(SdpAssert.Video(answerSdp), MediaStreamStatusEnum.Inactive);
            }
        }

        /// <summary>
        /// The answer honours the direction of the offer the way a browser's does (RFC 3264
        /// section 6.1, JSEP 5.3.1): a sendrecv answerer answers a sendonly offer recvonly, a
        /// recvonly offer sendonly and an inactive offer inactive. The local track, which decides
        /// whether the peer connection sends, takes the same direction.
        /// </summary>
        [Theory]
        [InlineData(MediaStreamStatusEnum.SendOnly, MediaStreamStatusEnum.RecvOnly)]
        [InlineData(MediaStreamStatusEnum.RecvOnly, MediaStreamStatusEnum.SendOnly)]
        [InlineData(MediaStreamStatusEnum.Inactive, MediaStreamStatusEnum.Inactive)]
        [InlineData(MediaStreamStatusEnum.SendRecv, MediaStreamStatusEnum.SendRecv)]
        public void OfferDirection_AnswerHonoursIt(MediaStreamStatusEnum offered, MediaStreamStatusEnum expected)
        {
            using (var offerer = new PeerConnectionBuilder()
                .WithAudioTrack(direction: offered)
                .WithVideoTrack(direction: offered)
                .Build())
            using (var answerer = new PeerConnectionBuilder()
                .WithAudioTrack()
                .WithVideoTrack()
                .Build())
            {
                var offer = offerer.createOffer(new RTCOfferOptions());
                SdpAssert.HasDirection(SdpAssert.Audio(SdpAssert.Parse(offer.sdp)), offered);
                Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

                var answerInit = answerer.createAnswer();
                logger.LogDebug("Answer SDP:\n{Sdp}", answerInit.sdp);
                SDP answerSdp = SdpAssert.Parse(answerInit.sdp);

                SdpAssert.HasDirection(SdpAssert.Audio(answerSdp), expected);
                SdpAssert.HasDirection(SdpAssert.Video(answerSdp), expected);
                Assert.Equal(expected, answerer.AudioStream.LocalTrack.StreamStatus);
                Assert.Equal(expected, answerer.VideoStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// A recvonly answerer (a WHIP ingest, say) answers a sendrecv offer recvonly, and a
        /// sendonly one (WHEP egress) answers a recvonly offer sendonly.
        /// </summary>
        [Theory]
        [InlineData(MediaStreamStatusEnum.SendRecv, MediaStreamStatusEnum.RecvOnly, MediaStreamStatusEnum.RecvOnly)]
        [InlineData(MediaStreamStatusEnum.RecvOnly, MediaStreamStatusEnum.SendOnly, MediaStreamStatusEnum.SendOnly)]
        [InlineData(MediaStreamStatusEnum.RecvOnly, MediaStreamStatusEnum.RecvOnly, MediaStreamStatusEnum.Inactive)]
        public void LocalTrackDirection_AnswerIsNoMoreThanItAllows(MediaStreamStatusEnum offered, MediaStreamStatusEnum local, MediaStreamStatusEnum expected)
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack(direction: offered).Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack(direction: local).Build())
            {
                answerer.setRemoteDescription(offerer.createOffer(new RTCOfferOptions()));

                SDP answerSdp = SdpAssert.Parse(answerer.createAnswer().sdp);

                SdpAssert.HasDirection(SdpAssert.Audio(answerSdp), expected);
            }
        }

        /// <summary>
        /// Renegotiation: an inactive re-offer is answered inactive, and a sendrecv one after it
        /// sendrecv again.
        /// </summary>
        [Fact]
        public async Task InactiveThenSendRecvReoffer_AnswerFollows()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                answerer.setRemoteDescription(offerer.createOffer(new RTCOfferOptions()));
                var first = answerer.createAnswer();
                SdpAssert.HasDirection(SdpAssert.Audio(SdpAssert.Parse(first.sdp)), MediaStreamStatusEnum.SendRecv);
                await answerer.setLocalDescription(first);

                var inactiveOffer = SdpAssert.Parse(offerer.createOffer(new RTCOfferOptions()).sdp);
                SdpAssert.Audio(inactiveOffer).MediaStreamStatus = MediaStreamStatusEnum.Inactive;
                Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(
                    new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = inactiveOffer.ToString() }));
                var inactiveAnswer = answerer.createAnswer();
                SdpAssert.HasDirection(SdpAssert.Audio(SdpAssert.Parse(inactiveAnswer.sdp)), MediaStreamStatusEnum.Inactive);
                await answerer.setLocalDescription(inactiveAnswer);

                Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offerer.createOffer(new RTCOfferOptions())));
                SdpAssert.HasDirection(SdpAssert.Audio(SdpAssert.Parse(answerer.createAnswer().sdp)), MediaStreamStatusEnum.SendRecv);
            }
        }

        /// <summary>
        /// A track the application set inactive, to hold the call, is answered inactive, not in its default
        /// direction: an answer has the offered direction intersected with the transceiver's (RFC 9429 section
        /// 5.3.1). It stays inactive once the answer is set, so the next offer is answered inactive too, until
        /// the application sets it sendrecv again.
        /// </summary>
        [Fact]
        public async Task InactiveSetByApplication_IsAnsweredInactive()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                await ExchangeAsync(offerer, answerer);

                answerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.Inactive);
                var (offer, answer) = await ExchangeAsync(offerer, answerer);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, Direction(offer));
                Assert.Equal(MediaStreamStatusEnum.Inactive, Direction(answer));
                Assert.Equal(MediaStreamStatusEnum.Inactive, answerer.AudioStream.LocalTrack.StreamStatus);

                var (again, againAnswer) = await ExchangeAsync(offerer, answerer);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, Direction(again));
                Assert.Equal(MediaStreamStatusEnum.Inactive, Direction(againAnswer));

                answerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
                var (_, resumeAnswer) = await ExchangeAsync(offerer, answerer);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, Direction(resumeAnswer));
                Assert.Equal(MediaStreamStatusEnum.SendRecv, answerer.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// A sendonly hold the other side answers inactive leaves the track inactive. A sendrecv offer from
        /// the other side after that is answered from the application's direction, sendonly, not the track's
        /// default: sendrecv would take the call off hold.
        /// </summary>
        [Fact]
        public async Task SendOnlyHoldAnsweredInactive_SendRecvOfferAnsweredSendOnly()
        {
            using (var holder = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var other = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                await ExchangeAsync(holder, other);

                holder.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                var hold = holder.createOffer(new RTCOfferOptions());
                Assert.Equal(SetDescriptionResultEnum.OK, await holder.setLocalDescription(hold));
                Assert.Equal(SetDescriptionResultEnum.OK, other.setRemoteDescription(hold));
                var holdAnswer = other.createAnswer();
                Assert.Equal(SetDescriptionResultEnum.OK, await other.setLocalDescription(holdAnswer));
                Assert.Equal(SetDescriptionResultEnum.OK, holder.setRemoteDescription(new RTCSessionDescriptionInit
                {
                    type = RTCSdpType.answer,
                    sdp = holdAnswer.sdp.Replace("a=recvonly", "a=inactive"),
                }));
                Assert.Equal(MediaStreamStatusEnum.Inactive, holder.AudioStream.LocalTrack.StreamStatus);

                // The other side offers sendrecv (whatever direction its own answer left its track at).
                var offer = other.createOffer(new RTCOfferOptions());
                Assert.Equal(SetDescriptionResultEnum.OK, await other.setLocalDescription(offer));
                Assert.Equal(SetDescriptionResultEnum.OK, holder.setRemoteDescription(new RTCSessionDescriptionInit
                {
                    type = RTCSdpType.offer,
                    sdp = offer.sdp.Replace("a=recvonly", "a=sendrecv"),
                }));
                var answer = holder.createAnswer();

                Assert.Equal(MediaStreamStatusEnum.SendOnly, Direction(answer));
                Assert.Equal(SetDescriptionResultEnum.OK, await holder.setLocalDescription(answer));
                Assert.Equal(MediaStreamStatusEnum.SendOnly, holder.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// One offer/answer exchange between two peer connections, each setting its own description.
        /// </summary>
        private static async Task<(RTCSessionDescriptionInit Offer, RTCSessionDescriptionInit Answer)> ExchangeAsync(
            RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer(new RTCOfferOptions());
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(offer));
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            return (offer, answer);
        }

        private static MediaStreamStatusEnum? Direction(RTCSessionDescriptionInit description) =>
            SdpAssert.Parse(description.sdp).Media.Single().MediaStreamStatus;
    }
}
