//-----------------------------------------------------------------------------
// Filename: RTPSessionCreateAnswerUnitTest.cs
//
// Description: Characterization tests for RTPSession.CreateAnswer
// (the plain-RTP / SIP-VoIP answer surface). Pairs with the
// RTPSessionCreateOffer tests from Category 2 — locks down the
// observable shape of the answer SDP that is produced for typical
// offer/local combinations.
//
// Category 3 in the SDP-refactor test plan.
//
// History:
// 22 May 2026	Claude Code - Opus 4.7	Created.
// 13 Dec 2026	Claude Code - Opus 5.5	A track added between the remote offer and the answer.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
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
    public class RTPSessionCreateAnswerUnitTest
    {
        private readonly ILogger logger;

        public RTPSessionCreateAnswerUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// CreateAnswer must throw ApplicationException when no remote
        /// description has been set. Mirrors the WebRTC createAnswer
        /// contract.
        /// </summary>
        [Fact]
        public void NoRemoteDescriptionSet_Throws()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                Assert.Throws<ApplicationException>(() => session.CreateAnswer(IPAddress.Loopback));
            }
        }

        /// <summary>
        /// CreateAnswer against a basic audio-only PCMU offer produces an
        /// audio-only answer advertising PCMU.
        /// </summary>
        [Fact]
        public void AudioOnlyOffer_AudioOnlyLocal_ProducesAudioAnswer()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioOnlyOfferPcmu);
                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, offer));

                SDP answer = session.CreateAnswer(IPAddress.Loopback);

                Assert.NotNull(answer);
                SdpAssert.HasMediaLines(answer, "audio");
                SdpAssert.HasCodec(SdpAssert.Audio(answer), "PCMU", 0);
                logger.LogDebug("Answer SDP:\n{Sdp}", answer.ToString());
            }
        }

        /// <summary>
        /// RFC 3264 §6 contract: "The order of the media lines in the
        /// answer MUST match the order in the offer." Audio-first offer
        /// produces audio-first answer.
        /// </summary>
        [Fact]
        public void AudioFirstOffer_AnswerHasAudioFirst()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .WithVideoTrack(96, "VP8", 90000)
                .Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioVideoOfferAudioFirst);
                session.SetRemoteDescription(SdpType.offer, offer);

                SDP answer = session.CreateAnswer(IPAddress.Loopback);

                SdpAssert.HasMediaLines(answer, "audio", "video");
            }
        }

        /// <summary>
        /// Mirror of the previous test for inverse order. Video-first
        /// offer MUST produce video-first answer per RFC 3264.
        /// </summary>
        [Fact]
        public void VideoFirstOffer_AnswerHasVideoFirst()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .WithVideoTrack(96, "VP8", 90000)
                .Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioVideoOfferVideoFirst);
                session.SetRemoteDescription(SdpType.offer, offer);

                SDP answer = session.CreateAnswer(IPAddress.Loopback);

                SdpAssert.HasMediaLines(answer, "video", "audio");
            }
        }

        /// <summary>
        /// The answer's c= line is always populated. The exact address
        /// comes from GetSdpConnectionAddress, which prefers (in order):
        /// relay endpoint, STUN srflx endpoint, the supplied address, then
        /// the OS-routed local address to the offer's c= line. With no
        /// address supplied the literal value is environment-dependent (the
        /// OS routes to whatever interface can reach the offer's address),
        /// so this test only verifies non-null.
        /// </summary>
        [Fact]
        public void Answer_AlwaysHasPopulatedConnectionAddress()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioOnlyOfferPcmu);
                session.SetRemoteDescription(SdpType.offer, offer);

                SDP answer = session.CreateAnswer(IPAddress.Loopback);

                Assert.NotNull(answer.Connection);
                Assert.False(string.IsNullOrEmpty(answer.Connection.ConnectionAddress));
            }
        }

        /// <summary>
        /// An address the application supplies is the answer's c= address,
        /// rather than the local address the OS would route to the offer's
        /// c= address by. It's how SIPUserAgent.Answer's publicIpAddress
        /// reaches the SDP. (From #1460 the OS-routed address won, so a
        /// server behind NAT answered with its private address.)
        /// </summary>
        [Fact]
        public void Answer_SuppliedAddress_UsedOverOsRoutedAddress()
        {
            var publicAddress = IPAddress.Parse("203.0.113.5");

            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioOnlyOfferPcmu);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, offer));

                SDP answer = session.CreateAnswer(publicAddress);

                Assert.Equal(publicAddress.ToString(), answer.Connection.ConnectionAddress);
            }
        }

        /// <summary>
        /// When the offer's connection address is 0.0.0.0 (the classic
        /// "hold" form, IPAddress.Any) the supplied connectionAddress is
        /// used, as it is for any other offer. The supplied loopback then
        /// appears on the answer's c= line verbatim.
        /// </summary>
        [Fact]
        public void Answer_OfferConnectionIsAny_UsesSuppliedFallbackAddress()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioOfferHoldNullConnectionAddress);
                session.SetRemoteDescription(SdpType.offer, offer);

                SDP answer = session.CreateAnswer(IPAddress.Loopback);

                Assert.NotNull(answer.Connection);
                Assert.Equal(IPAddress.Loopback.ToString(), answer.Connection.ConnectionAddress);
            }
        }

        /// <summary>
        /// Answering an offer twice (e.g. during renegotiation) is
        /// idempotent at the SDP-shape level. After normalisation the
        /// two answers are equal.
        /// </summary>
        [Fact]
        public void TwoConsecutiveAnswersForSameOffer_AreIdenticalAfterNormalisation()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioOnlyOfferPcmu);
                session.SetRemoteDescription(SdpType.offer, offer);

                SDP answer1 = session.CreateAnswer(IPAddress.Loopback);
                SDP answer2 = session.CreateAnswer(IPAddress.Loopback);

                Assert.Equal(
                    SdpNormaliser.NormaliseCompact(answer1.ToString()),
                    SdpNormaliser.NormaliseCompact(answer2.ToString()));
            }
        }

        /// <summary>
        /// When the offer rejects video with m=video 0, the answer still
        /// emits a video m-line (preserving offer order) but with port 0,
        /// confirming RFC 3264 §6 "the answer MUST also set the port to
        /// zero" handling.
        /// </summary>
        [Fact]
        public void OfferWithRejectedVideoPortZero_AnswerHasVideoRejected()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack()
                .WithVideoTrack()
                .Build())
            {
                // First settle the streams with a full audio+video offer
                // (so the renegotiation hits the existing media streams).
                SDP firstOffer = SDP.ParseSDPDescription(SdpFixtures.AudioVideoOfferAudioFirst);
                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, firstOffer));

                SDP reInvite = SDP.ParseSDPDescription(SdpFixtures.ReInviteRejectsVideoPortZero);
                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, reInvite));

                SDP answer = session.CreateAnswer(IPAddress.Loopback);

                SdpAssert.HasMediaLines(answer, "audio", "video");
                SdpAssert.IsAccepted(SdpAssert.Audio(answer));
                SdpAssert.IsRejected(SdpAssert.Video(answer));
            }
        }

        /// <summary>
        /// Answering an audio+video offer when the local side only has an
        /// audio track: the answer still includes both m-lines (because
        /// SetRemoteDescription created an Inactive local video track),
        /// and the video line in the answer is Inactive.
        /// </summary>
        [Fact]
        public void AudioVideoOffer_AudioOnlyLocal_AnswerHasBothWithVideoInactive()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioVideoOfferAudioFirst);
                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, offer));

                SDP answer = session.CreateAnswer(IPAddress.Loopback);

                SdpAssert.HasMediaLines(answer, "audio", "video");
                SdpAssert.HasDirection(SdpAssert.Audio(answer), MediaStreamStatusEnum.SendRecv);
                SdpAssert.HasDirection(SdpAssert.Video(answer), MediaStreamStatusEnum.Inactive);
            }
        }

        /// <summary>
        /// A video track added after an audio and video offer is set, before it's answered, takes the stream
        /// the offer's video line made rather than a second one, so the answer sends video on that line with
        /// the formats the track has in common with the offer (RFC 3264 section 6.1), to the offer's address.
        /// </summary>
        [Fact]
        public void AudioVideoOffer_VideoTrackAddedBeforeAnswer_AnswerSendsVideo()
        {
            using (var session = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                SDP offer = SDP.ParseSDPDescription(SdpFixtures.AudioVideoOfferAudioFirst.Replace("RTP/AVP 96", "RTP/AVP 96 98").Replace("a=rtpmap:96 VP8/90000", "a=rtpmap:96 VP8/90000\r\na=rtpmap:98 VP9/90000"));
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, offer));

                var video = new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "VP8", 90000),
                });
                session.addTrack(video);

                SDP answer = session.CreateAnswer(IPAddress.Loopback);
                logger.LogDebug("Answer SDP:\n{Sdp}", answer.ToString());

                SdpAssert.HasMediaLines(answer, "audio", "video");
                var answeredVideo = SdpAssert.Video(answer);
                SdpAssert.IsAccepted(answeredVideo);
                SdpAssert.HasDirection(answeredVideo, MediaStreamStatusEnum.SendRecv);
                Assert.Equal(new[] { 96 }, answeredVideo.MediaFormats.Keys);
                SdpAssert.HasCodec(answeredVideo, "VP8", 96);

                Assert.Single(session.VideoStreamList);
                Assert.Same(video, session.VideoStreamList[0].LocalTrack);
                Assert.Equal(new IPEndPoint(IPAddress.Parse("192.0.2.10"), 20008), session.VideoStreamList[0].DestinationEndPoint);

                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.answer, answer));
                Assert.Equal(MediaStreamStatusEnum.SendRecv, video.StreamStatus);
            }
        }

        /// <summary>
        /// RFC 3264 section 6: the answer has an m= line for every one in the offer. One for media there's no
        /// stream for here, of a type this library doesn't know or T.38's image, is rejected with port zero
        /// rather than left out, so the remote party matches the lines after it to the right ones.
        /// </summary>
        [Fact]
        public void OfferWithMediaThereIsNoStreamFor_AnswerRejectsIt()
        {
            using (var session = new RtpSessionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .Build())
            {
                SDP offer = SDP.ParseSDPDescription(
                    "v=0\r\n" +
                    "o=- 1000 0 IN IP4 192.0.2.10\r\n" +
                    "s=-\r\n" +
                    "c=IN IP4 192.0.2.10\r\n" +
                    "t=0 0\r\n" +
                    "m=foo 20004 RTP/AVP 0\r\n" +
                    "m=audio 20000 RTP/AVP 0\r\n" +
                    "a=rtpmap:0 PCMU/8000\r\n" +
                    "m=image 20002 udptl t38\r\n" +
                    "a=T38FaxVersion:0\r\n");
                Assert.Equal(SetDescriptionResultEnum.OK,
                    session.SetRemoteDescription(SdpType.offer, offer));

                // The answer as the remote party reads it, its m= lines in the order of the text.
                string answerText = session.CreateAnswer(IPAddress.Loopback).ToString();
                SDP answer = SDP.ParseSDPDescription(answerText);
                logger.LogDebug("Answer SDP:\n{Sdp}", answerText);

                Assert.Equal(3, answer.Media.Count);
                Assert.Contains("m=foo 0 RTP/AVP 0\r\n", answerText);
                Assert.Equal(SDPMediaTypesEnum.audio, answer.Media[1].Media);
                Assert.NotEqual(0, answer.Media[1].Port);
                SdpAssert.HasCodec(answer.Media[1], "PCMU", 0);
                Assert.Contains("m=image 0 udptl t38\r\n", answerText);
                Assert.Equal(0, answer.Media[2].Port);
            }
        }
    }
}
