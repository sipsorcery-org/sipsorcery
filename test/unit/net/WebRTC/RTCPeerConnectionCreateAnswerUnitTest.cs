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
// 13 Dec 2026	Claude Code - Opus 5.5	A track added between the remote offer and the answer.
// 13 Dec 2026	Claude Code - Opus 5.5	No rtx in an answer for a format it doesn't have.
// 13 Dec 2026	Claude Code - Opus 5.5	A track the application set inactive is answered inactive.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Golden;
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
        /// (the unmatched video gets a recvonly local track created by
        /// SetRemoteDescription, as W3C WebRTC's transceiver for it). The video
        /// m-line in the answer is present and receives.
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
                SdpAssert.HasDirection(SdpAssert.Video(answerSdp), MediaStreamStatusEnum.RecvOnly);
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
        /// Chrome adds video to an audio call, and the application answers as W3C has it: setRemoteDescription,
        /// addTrack with a video track, createAnswer. The track goes on the stream the offer's video m-line made
        /// (W3C addTrack reuses a transceiver of its kind that has no track and has never sent), so the answer
        /// sends video on that m-line, with only the offer's formats the track has, at the offer's payload types
        /// (RFC 3264 section 6.1, RFC 9429 section 5.3.1). It used to go on a second video stream, which left
        /// the answer's m-line inactive with every format of the offer but RED and ULPFEC, rtx 115 for RED 114
        /// among them, an answer Chrome refuses.
        /// </summary>
        [Fact]
        public async Task ReofferAddsVideo_TrackAddedBeforeAnswer_AnswersOnTheOfferedLine()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = ChromeAudioOnlyOffer() }));
                Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(pc.createAnswer()));

                var reoffer = SdpText.WithVersion(SdpCorpus.ChromeOffer, 3);
                Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = reoffer }));

                var video = Vp8AndH264Track();
                pc.addTrack(video);

                var answerInit = pc.createAnswer();
                logger.LogDebug("Answer SDP:\n{Sdp}", answerInit.sdp);
                SDP answer = SdpAssert.Parse(answerInit.sdp);

                SdpAssert.HasMediaLines(answer, "audio", "video");
                var answeredVideo = SdpAssert.Video(answer);
                SdpAssert.IsAccepted(answeredVideo);
                SdpAssert.HasMid(answeredVideo, "1");
                SdpAssert.HasDirection(answeredVideo, MediaStreamStatusEnum.SendRecv);
                SdpAssert.HasCodec(answeredVideo, "VP8", 96);
                SdpAssert.HasCodec(answeredVideo, "H264", 102);
                Assert.Equal(new[] { 96, 102 }, answeredVideo.MediaFormats.Keys.OrderBy(x => x));

                Assert.Single(pc.VideoStreamList);
                Assert.Same(video, pc.VideoStreamList[0].LocalTrack);

                Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(answerInit));
                Assert.Equal(RTCSignalingState.stable, pc.signalingState);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, video.StreamStatus);
                Assert.Equal("VP8", pc.VideoStream.GetSendingFormat().Name());
            }
        }

        /// <summary>
        /// A video track added after the answer to an offer with video it had no track for takes that m-line
        /// (W3C addTrack), so the next offer has the video m-line where it was, sending, not a second one.
        /// </summary>
        [Fact]
        public async Task VideoAnsweredWithoutTrack_TrackAddedLater_OfferedOnTheSameLine()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = SdpCorpus.ChromeOffer }));
                var answer = pc.createAnswer();
                SdpAssert.HasDirection(SdpAssert.Video(SdpAssert.Parse(answer.sdp)), MediaStreamStatusEnum.RecvOnly);
                Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(answer));

                var video = Vp8AndH264Track();
                pc.addTrack(video);

                var offerInit = pc.createOffer();
                logger.LogDebug("Offer SDP:\n{Sdp}", offerInit.sdp);
                SDP offer = SdpAssert.Parse(offerInit.sdp);

                SdpAssert.HasMediaLines(offer, "audio", "video");
                SdpAssert.HasMid(SdpAssert.Video(offer), "1");
                SdpAssert.HasDirection(SdpAssert.Video(offer), MediaStreamStatusEnum.SendRecv);
                Assert.Single(pc.VideoStreamList);
                Assert.Same(video, pc.VideoStreamList[0].LocalTrack);
            }
        }

        /// <summary>
        /// A video track added after an offer whose video m-line it has no format for: the answer rejects the
        /// m-line (port 0, RFC 3264 section 6), as it would have had the track been added before the offer was
        /// set, and audio goes on.
        /// </summary>
        [Fact]
        public void TrackAddedBeforeAnswer_NoFormatInCommon_AnswerRejectsTheLine()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = SdpCorpus.ChromeOffer }));

                var video = new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "H265", 90000),
                });
                pc.addTrack(video);

                SDP answer = SdpAssert.Parse(pc.createAnswer().sdp);

                SdpAssert.HasMediaLines(answer, "audio", "video");
                SdpAssert.IsAccepted(SdpAssert.Audio(answer));
                SdpAssert.IsRejected(SdpAssert.Video(answer));
                Assert.Single(pc.VideoStreamList);
                Assert.Same(video, pc.VideoStreamList[0].LocalTrack);
            }
        }

        /// <summary>
        /// An audio-only peer connection answering Chrome's audio and video offer: the video m-line, which it
        /// has no track for, is answered recvonly with the offer's formats less RED and ULPFEC, and less the rtx
        /// that retransmits RED (115, apt=114). RFC 4588 section 8.1 maps every rtx to a format of the m-line,
        /// and Chrome refuses an answer with an rtx whose apt isn't on it.
        /// </summary>
        [Fact]
        public void ChromeAudioVideoOffer_AudioOnlyLocal_VideoAnswerHasNoRtxForADroppedFormat()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = SdpCorpus.ChromeOffer }));

                var answerInit = pc.createAnswer();
                logger.LogDebug("Answer SDP:\n{Sdp}", answerInit.sdp);
                var video = SdpAssert.Video(SdpAssert.Parse(answerInit.sdp));

                SdpAssert.IsAccepted(video);
                SdpAssert.HasDirection(video, MediaStreamStatusEnum.RecvOnly);
                Assert.Equal(new[] { 45, 46, 96, 97, 98, 99, 102, 103 }, video.MediaFormats.Keys.OrderBy(x => x));
                AssertEveryRtxHasItsFormat(video);
            }
        }

        /// <summary>
        /// A track that lists rtx matches every rtx of the offer, whatever format it retransmits, so the answer
        /// keeps only the rtx for a format it agreed: VP8's 97, not VP9's 99, H.264's 103, AV1's 46 or RED's 115
        /// (RFC 4588 section 8.1).
        /// </summary>
        [Fact]
        public void TrackWithRtx_AnswerKeepsOnlyTheRtxForAgreedFormats()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 97, "rtx", 90000, 1, "apt=96"),
                }));

                Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = SdpCorpus.ChromeOffer }));

                var answerInit = pc.createAnswer();
                logger.LogDebug("Answer SDP:\n{Sdp}", answerInit.sdp);
                var video = SdpAssert.Video(SdpAssert.Parse(answerInit.sdp));

                SdpAssert.IsAccepted(video);
                SdpAssert.HasDirection(video, MediaStreamStatusEnum.SendRecv);
                Assert.Equal(new[] { 96, 97 }, video.MediaFormats.Keys.OrderBy(x => x));
                AssertEveryRtxHasItsFormat(video);
            }
        }

        /// <summary>Each rtx format of the m-line has an apt naming a format of the line that isn't rtx (RFC 4588 section 8.1).</summary>
        private static void AssertEveryRtxHasItsFormat(SDPMediaAnnouncement announcement)
        {
            foreach (var rtx in announcement.MediaFormats.Values.Where(x => x.Rtpmap?.StartsWith("rtx/", StringComparison.OrdinalIgnoreCase) == true))
            {
                var apt = rtx.Fmtp?.Split(';').Select(x => x.Trim()).FirstOrDefault(x => x.StartsWith("apt=", StringComparison.OrdinalIgnoreCase))?.Substring(4);
                Assert.True(int.TryParse(apt, out var id), $"rtx {rtx.ID} has no apt.");
                Assert.True(announcement.MediaFormats.TryGetValue(id, out var original), $"rtx {rtx.ID} retransmits {id}, which isn't on the m-line.");
                Assert.False(original.Rtpmap?.StartsWith("rtx/", StringComparison.OrdinalIgnoreCase) == true, $"rtx {rtx.ID} retransmits rtx {id}.");
            }
        }

        /// <summary>The corpus's Chrome offer without its video m-line.</summary>
        private static string ChromeAudioOnlyOffer()
        {
            var sdp = SdpText.WithVersion(SdpCorpus.ChromeOffer, 2);
            return sdp.Substring(0, sdp.IndexOf("m=video", StringComparison.Ordinal)).Replace("a=group:BUNDLE 0 1", "a=group:BUNDLE 0");
        }

        /// <summary>A video track with VP8 and H.264, at payload types of its own (Chrome's H.264 is 102).</summary>
        private static MediaStreamTrack Vp8AndH264Track() => new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
        {
            new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000),
            new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264", 90000, 1, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f"),
        });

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
