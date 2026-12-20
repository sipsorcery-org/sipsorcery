//-----------------------------------------------------------------------------
// Filename: RTCRtpTransceiverCodecPreferencesUnitTest.cs
//
// Description: Unit tests for RTCRtpTransceiver.setCodecPreferences (W3C WebRTC
// section 5.4) and the offers and answers it shapes (RFC 9429 sections 4.2.6,
// 5.2.1, 5.2.2 and 5.3.1), RTCRtpCodec and RTCPeerConnection.getTransceivers.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 18 Dec 2026  Claude          Created.
// 20 Dec 2026  Claude          An H.264 preference takes the offer's formats of its own profile (issue #675).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCRtpTransceiverCodecPreferencesUnitTest
    {
        private const string H264_FMTP = "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f";

        private static readonly VideoFormat VP8 = new VideoFormat(VideoCodecsEnum.VP8, 96);
        private static readonly VideoFormat VP9 = new VideoFormat(VideoCodecsEnum.VP9, 98, parameters: "profile-id=0");
        private static readonly VideoFormat H264 = new VideoFormat(VideoCodecsEnum.H264, 100, parameters: H264_FMTP);
        private static readonly VideoFormat H264_BASELINE = new VideoFormat(VideoCodecsEnum.H264, 102,
            parameters: "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42001f");
        private static readonly VideoFormat H264_HIGH = new VideoFormat(VideoCodecsEnum.H264, 112,
            parameters: "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=64001f");

        private readonly Microsoft.Extensions.Logging.ILogger logger = null;

        public RTCRtpTransceiverCodecPreferencesUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// An RTCRtpCodec from a format has its MIME type, the rtpmap's clock rate, channels for audio only and the
        /// fmtp line.
        /// </summary>
        [Fact]
        public void CodecFromAFormat()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var h264 = new RTCRtpCodec(H264);
            Assert.Equal("video/H264", h264.mimeType);
            Assert.Equal(90000u, h264.clockRate);
            Assert.Null(h264.channels);
            Assert.Equal(H264_FMTP, h264.sdpFmtpLine);

            var pcmu = new RTCRtpCodec(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU));
            Assert.Equal("audio/PCMU", pcmu.mimeType);
            Assert.Equal(8000u, pcmu.clockRate);
            Assert.Equal((ushort?)1, pcmu.channels);
            Assert.Null(pcmu.sdpFmtpLine);

            // G.722's rtpmap has 8000 for its 16 kHz audio (RFC 3551 section 4.5.2).
            var g722 = new RTCRtpCodec(new AudioFormat(SDPWellKnownMediaFormatsEnum.G722));
            Assert.Equal("audio/G722", g722.mimeType);
            Assert.Equal(8000u, g722.clockRate);

            var vp8 = new RTCRtpCodec(VP8);
            Assert.Equal("video/VP8", vp8.mimeType);
            Assert.Null(vp8.sdpFmtpLine);
        }

        /// <summary>
        /// setCodecPreferences takes codecs of the local track, by MIME type in any case and fmtp parameters in any
        /// order, and refuses one the track doesn't have, one with other fmtp or without the fmtp, and a list with no
        /// codec to send, leaving the preferences as they were (W3C WebRTC section 5.4).
        /// </summary>
        [Fact]
        public void PreferencesAreCheckedAgainstTheTracksCodecs()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var pc = CreatePeerConnection(withAudio: true, VP8, H264);
            var audio = pc.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.audio);
            var video = pc.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.video);

            video.setCodecPreferences(new[]
            {
                new RTCRtpCodec { mimeType = "VIDEO/h264", clockRate = 90000, sdpFmtpLine = "profile-level-id=42e01f;packetization-mode=1;level-asymmetry-allowed=1" },
            });
            Assert.Equal(new[] { "H264" }, VideoOfferCodecs(pc));

            Assert.Throws<ArgumentException>(() => video.setCodecPreferences(new[] { new RTCRtpCodec(VP9) }));
            Assert.Throws<ArgumentException>(() => video.setCodecPreferences(new[] { new RTCRtpCodec { mimeType = "video/H264", clockRate = 90000 } }));
            Assert.Throws<ArgumentException>(() => video.setCodecPreferences(new[]
            {
                new RTCRtpCodec { mimeType = "video/H264", clockRate = 90000, sdpFmtpLine = "packetization-mode=0;profile-level-id=42e01f;level-asymmetry-allowed=1" },
            }));
            Assert.Throws<ArgumentException>(() => video.setCodecPreferences(new[] { new RTCRtpCodec { mimeType = "video/VP8", clockRate = 48000 } }));
            Assert.Throws<ArgumentException>(() => audio.setCodecPreferences(new[] { new RTCRtpCodec { mimeType = "audio/PCMU", clockRate = 8000 } }));
            Assert.Throws<ArgumentException>(() => audio.setCodecPreferences(new[] { new RTCRtpCodec(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU)), null }));

            // The refused lists left the preferences as they were.
            Assert.Equal(new[] { "H264" }, VideoOfferCodecs(pc));

            video.setCodecPreferences(Array.Empty<RTCRtpCodec>());
            Assert.Equal(new[] { "VP8", "H264" }, VideoOfferCodecs(pc));

            video.setCodecPreferences(new[] { new RTCRtpCodec(H264), new RTCRtpCodec(VP8), new RTCRtpCodec(H264) });
            Assert.Equal(new[] { "H264", "VP8" }, VideoOfferCodecs(pc));

            video.setCodecPreferences(null);
            Assert.Equal(new[] { "VP8", "H264" }, VideoOfferCodecs(pc));

            // A list copied from a browser's capabilities, with rtx, RED and ULPFEC the track doesn't list, works;
            // with nothing else it has no codec to send.
            var rtx = new RTCRtpCodec { mimeType = "video/rtx", clockRate = 90000, sdpFmtpLine = "apt=96" };
            var red = new RTCRtpCodec { mimeType = "video/red", clockRate = 90000 };
            var ulpfec = new RTCRtpCodec { mimeType = "video/ulpfec", clockRate = 90000 };
            video.setCodecPreferences(new[] { new RTCRtpCodec(H264), rtx, red, ulpfec });
            Assert.Equal(new[] { "H264" }, VideoOfferCodecs(pc));
            Assert.Throws<ArgumentException>(() => video.setCodecPreferences(new[] { rtx, red, ulpfec }));
            Assert.Equal(new[] { "H264" }, VideoOfferCodecs(pc));

            pc.close();
        }

        /// <summary>
        /// A list of only telephone-event has no codec to send, so it's refused; telephone-event with a codec is
        /// taken, and the offer keeps its telephone-event either way.
        /// </summary>
        [Fact]
        public void TelephoneEventAloneIsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var pc = new RTCPeerConnection(null);
            var telephoneEvent = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 101, "telephone-event/8000", "0-16");
            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA),
                telephoneEvent,
            }));

            var audio = pc.getTransceivers().Single();
            var eventCodec = new RTCRtpCodec { mimeType = "audio/telephone-event", clockRate = 8000, channels = 1, sdpFmtpLine = "0-16" };

            Assert.Throws<ArgumentException>(() => audio.setCodecPreferences(new[] { eventCodec }));

            audio.setCodecPreferences(new[] { new RTCRtpCodec(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA)), eventCodec });

            var offer = SDP.ParseSDPDescription(pc.createOffer().sdp).Media.Single();
            Assert.Equal(new[] { 8, 101 }, offer.MediaFormats.Keys.ToArray());

            pc.close();
        }

        /// <summary>
        /// Preferences set before a remote offer choose the answer's codecs from it and order them whatever the
        /// offer's order (RFC 9429 section 5.3.1). The formats negotiated event and the codec sent follow them as the
        /// offer is set.
        /// </summary>
        [Fact]
        public async Task PreferencesSetBeforeTheOfferChooseTheAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: false, VP8, VP9, H264);
            var answerer = CreatePeerConnection(withAudio: false, VP8, VP9, H264);

            List<VideoFormat> negotiated = null;
            answerer.OnVideoFormatsNegotiated += formats => negotiated = formats;

            answerer.getTransceivers().Single().setCodecPreferences(new[] { new RTCRtpCodec(H264), new RTCRtpCodec(VP8) });

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(new[] { "VP8", "VP9", "H264" }, VideoCodecs(offer.sdp));

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            Assert.Equal(new[] { VideoCodecsEnum.H264, VideoCodecsEnum.VP8 }, negotiated.Select(x => x.Codec).ToArray());
            Assert.Equal("H264", answerer.VideoStream.GetSendingFormat().Name());

            var answer = answerer.createAnswer();
            Assert.Equal(new[] { "H264", "VP8" }, VideoCodecs(answer.sdp));
            await answerer.setLocalDescription(answer);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal("H264", offerer.VideoStream.GetSendingFormat().Name());

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Preferences set after the remote offer, before createAnswer, choose the answer's codecs from what the offer
        /// agreed (W3C WebRTC section 4.4.2). Nothing changes until the answer is set as the local description; then
        /// the formats negotiated event is raised with them and they're what's sent.
        /// </summary>
        [Fact]
        public async Task PreferencesSetAfterTheOfferTakeEffectWithTheAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: false, VP8, H264);
            var answerer = CreatePeerConnection(withAudio: false, VP8, H264);

            var negotiated = new List<List<VideoFormat>>();
            answerer.OnVideoFormatsNegotiated += formats => negotiated.Add(formats);

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            Assert.Equal("VP8", answerer.VideoStream.GetSendingFormat().Name());
            Assert.Single(negotiated);

            answerer.getTransceivers().Single().setCodecPreferences(new[] { new RTCRtpCodec(H264) });

            var answer = answerer.createAnswer();
            Assert.Equal(new[] { "H264" }, VideoCodecs(answer.sdp));

            // createAnswer changes nothing.
            Assert.Equal("VP8", answerer.VideoStream.GetSendingFormat().Name());
            Assert.Single(negotiated);

            await answerer.setLocalDescription(answer);
            Assert.Equal("H264", answerer.VideoStream.GetSendingFormat().Name());
            Assert.Equal(2, negotiated.Count);
            Assert.Equal(new[] { VideoCodecsEnum.H264 }, negotiated.Last().Select(x => x.Codec).ToArray());

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal("H264", offerer.VideoStream.GetSendingFormat().Name());

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Audio preferences set after the remote offer choose the answer's codec and keep its telephone-event, on the
        /// payload type the offer gave it.
        /// </summary>
        [Fact]
        public async Task AudioPreferencesSetAfterTheOfferKeepTheTelephoneEvent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: true, VP8);
            var answerer = CreatePeerConnection(withAudio: true, VP8);

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            var offeredEvent = SDP.ParseSDPDescription(offer.sdp).Media.Single(x => x.Media == SDPMediaTypesEnum.audio)
                .MediaFormats.Values.Single(x => x.Name() == SDP.TELEPHONE_EVENT_ATTRIBUTE).ID;

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            Assert.Equal("PCMU", answerer.AudioStream.GetSendingFormat().Name());

            answerer.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.audio)
                .setCodecPreferences(new[] { new RTCRtpCodec(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA)) });

            var answer = answerer.createAnswer();
            var answerAudio = SDP.ParseSDPDescription(answer.sdp).Media.Single(x => x.Media == SDPMediaTypesEnum.audio);
            Assert.Equal(new[] { 8, offeredEvent }, answerAudio.MediaFormats.Keys.ToArray());

            await answerer.setLocalDescription(answer);
            Assert.Equal("PCMA", answerer.AudioStream.GetSendingFormat().Name());
            Assert.Equal(offeredEvent, answerer.AudioStream.NegotiatedRtpEventPayloadID);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal("PCMA", offerer.AudioStream.GetSendingFormat().Name());

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// ULPFEC protects the codec sent (RFC 5109), so preferences set after the remote offer that change it move the
        /// protection to the new codec when the answer is set.
        /// </summary>
        [Fact]
        public async Task PreferencesSetAfterTheOfferMoveUlpfecToTheNewCodec()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: false, VP8, H264);
            var answerer = CreatePeerConnection(withAudio: false, VP8, H264);
            offerer.VideoStream.LocalTrack.Redundancy = RtpRedundancyOptions.Red | RtpRedundancyOptions.Ulpfec;
            answerer.VideoStream.LocalTrack.Redundancy = RtpRedundancyOptions.Red | RtpRedundancyOptions.Ulpfec;

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

            answerer.getTransceivers().Single().setCodecPreferences(new[] { new RTCRtpCodec(H264) });

            var answer = answerer.createAnswer();
            var answerVideo = SDP.ParseSDPDescription(answer.sdp).Media.Single();
            Assert.Equal(new[] { "H264" }, VideoCodecs(answer.sdp));
            Assert.Contains(answerVideo.MediaFormats.Values, x => x.IsRed);
            Assert.Contains(answerVideo.MediaFormats.Values, x => x.IsUlpfec);

            await answerer.setLocalDescription(answer);
            var h264 = answerVideo.MediaFormats.Values.Single(x => x.Name() == "H264").ID;
            Assert.Equal("H264", answerer.VideoStream.GetSendingFormat().Name());
            Assert.NotNull(answerer.VideoStream.FecEncoder);
            Assert.Equal(h264, answerer.VideoStream.FecEncoder.MediaPayloadType);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal(h264, offerer.VideoStream.FecEncoder.MediaPayloadType);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Preferences that leave none of the offer's codecs reject the m-line in the answer (RFC 9429 section 5.3.1).
        /// </summary>
        [Fact]
        public async Task PreferencesWithNoneOfTheOffersCodecsRejectTheLine()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: true, VP8);
            var answerer = CreatePeerConnection(withAudio: true, VP8, H264);

            answerer.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.video).setCodecPreferences(new[] { new RTCRtpCodec(H264) });

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

            var answer = SDP.ParseSDPDescription(answerer.createAnswer().sdp);
            Assert.Equal(0, answer.Media.Single(x => x.Media == SDPMediaTypesEnum.video).Port);
            Assert.NotEqual(0, answer.Media.Single(x => x.Media == SDPMediaTypesEnum.audio).Port);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Toggling the codec on each exchange, from either side: the answerer's preferences choose from each re-offer,
        /// and the offerer's bring back a codec the last exchange left out (RFC 9429 section 5.2.2). Both ends send what
        /// each exchange agreed.
        /// </summary>
        [Fact]
        public async Task TogglingTheCodecAcrossReoffers()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: true, VP8, VP9, H264);
            var answerer = CreatePeerConnection(withAudio: true, VP9, H264);
            var offererVideo = offerer.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.video);
            var answererVideo = answerer.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.video);

            // Without preferences a re-offer has the codecs the last exchange agreed; with all of them preferred it
            // has them all, as a browser's re-offer does.
            offererVideo.setCodecPreferences(new[] { new RTCRtpCodec(VP8), new RTCRtpCodec(VP9), new RTCRtpCodec(H264) });

            answererVideo.setCodecPreferences(new[] { new RTCRtpCodec(VP9) });
            await Exchange(offerer, answerer);
            Assert.Equal("VP9", offerer.VideoStream.GetSendingFormat().Name());
            Assert.Equal("VP9", answerer.VideoStream.GetSendingFormat().Name());

            answererVideo.setCodecPreferences(new[] { new RTCRtpCodec(H264) });
            var offer = await Exchange(offerer, answerer);
            Assert.Equal(new[] { "VP8", "VP9", "H264" }, VideoCodecs(offer));
            Assert.Equal("H264", offerer.VideoStream.GetSendingFormat().Name());
            Assert.Equal("H264", answerer.VideoStream.GetSendingFormat().Name());

            // The last exchange agreed H.264 alone; the offerer's preferences bring VP9 back.
            answererVideo.setCodecPreferences(null);
            offererVideo.setCodecPreferences(new[] { new RTCRtpCodec(VP9) });
            offer = await Exchange(offerer, answerer);
            Assert.Equal(new[] { "VP9" }, VideoCodecs(offer));
            Assert.Equal("VP9", offerer.VideoStream.GetSendingFormat().Name());
            Assert.Equal("VP9", answerer.VideoStream.GetSendingFormat().Name());

            offererVideo.setCodecPreferences(new[] { new RTCRtpCodec(H264), new RTCRtpCodec(VP9) });
            offer = await Exchange(offerer, answerer);
            Assert.Equal(new[] { "H264", "VP9" }, VideoCodecs(offer));
            Assert.Equal("H264", offerer.VideoStream.GetSendingFormat().Name());
            Assert.Equal("H264", answerer.VideoStream.GetSendingFormat().Name());

            // The answerer decides the order of the answer, and so what the offerer sends (RFC 3264 section 7).
            answererVideo.setCodecPreferences(new[] { new RTCRtpCodec(VP9), new RTCRtpCodec(H264) });
            await Exchange(offerer, answerer);
            Assert.Equal("VP9", offerer.VideoStream.GetSendingFormat().Name());
            Assert.Equal("VP9", answerer.VideoStream.GetSendingFormat().Name());

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// A codec the preferences bring back into an offer keeps its payload type unless another format of the
        /// session took it in the meantime, in which case it gets a free one.
        /// </summary>
        [Fact]
        public async Task ACodecBroughtBackGetsAFreePayloadType()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: false, VP8, H264);
            var answerer = CreatePeerConnection(withAudio: false, new VideoFormat(VideoCodecsEnum.VP8, 100));

            // The first offer comes from the answerer, so VP8 takes payload type 100, H.264's.
            var offer = answerer.createOffer();
            await answerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(offer));
            var answer = offerer.createAnswer();
            await offerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(answer));

            offerer.getTransceivers().Single().setCodecPreferences(new[] { new RTCRtpCodec(H264), new RTCRtpCodec(VP8) });
            var reoffer = SDP.ParseSDPDescription(offerer.createOffer().sdp).Media.Single();

            Assert.Equal("VP8/90000", reoffer.MediaFormats[100].Rtpmap);
            var h264 = reoffer.MediaFormats.Values.Single(x => x.Name() == "H264");
            Assert.NotEqual(100, h264.ID);
            Assert.Equal(h264.ID, reoffer.MediaFormats.Keys.First());

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// getTransceivers has a transceiver for each audio and video stream with a track, in the order of their
        /// m-lines, with the mid the remote description gave it, and the same object each time.
        /// </summary>
        [Fact]
        public async Task TransceiversInTheOrderOfTheirMediaLines()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(new List<VideoFormat> { VP8 }));
            pc.addTrack(new MediaStreamTrack(new List<AudioFormat> { new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));

            var transceivers = pc.getTransceivers();
            Assert.Equal(2, transceivers.Count);
            Assert.Same(transceivers[0], pc.getTransceivers()[0]);
            Assert.All(transceivers, x => Assert.Null(x.mid));

            var offerMedia = SDP.ParseSDPDescription(pc.createOffer().sdp).Media;
            Assert.Equal(offerMedia.Select(x => x.Media).ToArray(), transceivers.Select(x => x.kind).ToArray());

            // A peer connection with only video has only a video transceiver.
            var videoOnly = CreatePeerConnection(withAudio: false, VP8);
            Assert.Equal(SDPMediaTypesEnum.video, videoOnly.getTransceivers().Single().kind);
            videoOnly.close();

            var answerer = new RTCPeerConnection(null);
            answerer.addTrack(new MediaStreamTrack(new List<AudioFormat> { new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            answerer.addTrack(new MediaStreamTrack(new List<VideoFormat> { VP8 }));

            var offer = pc.createOffer();
            await pc.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(answer));

            var media = SDP.ParseSDPDescription(offer.sdp).Media;
            Assert.Equal(media.Select(x => x.MediaID).ToArray(), pc.getTransceivers().Select(x => x.mid).ToArray());
            foreach (var transceiver in answerer.getTransceivers())
            {
                Assert.Equal(media.Single(x => x.Media == transceiver.kind).MediaID, transceiver.mid);
            }

            pc.close();
            answerer.close();
        }

        /// <summary>
        /// Issue #675: an answerer whose only H.264 format is Constrained Baseline (<see cref="H264"/>, 100) gets an
        /// offer of Baseline (102), Constrained Baseline (100) and High (112), as Chrome's. Baseline and Constrained
        /// Baseline cover each other, so without preferences both are agreed (RFC 9429 section 5.3.1 answers with
        /// every offered format we support). Preferring its format, the answer has only the offer's Constrained
        /// Baseline format: a preference takes the formats of its own profile where the offer has any, as libwebrtc
        /// does, and that's what each side sends.
        /// </summary>
        [Fact]
        public async Task H264PreferenceAnswersWithOnlyItsOwnProfile()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: false, VP8, H264_BASELINE, H264, H264_HIGH);
            var withoutPreferences = CreatePeerConnection(withAudio: false, H264);
            var answerer = CreatePeerConnection(withAudio: false, H264);
            answerer.getTransceivers().Single().setCodecPreferences(new[] { new RTCRtpCodec(H264) });

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(new[] { 96, 102, 100, 112 }, VideoPayloadIds(offer.sdp));

            Assert.Equal(SetDescriptionResultEnum.OK, withoutPreferences.setRemoteDescription(offer));
            Assert.Equal(new[] { 102, 100 }, VideoPayloadIds(withoutPreferences.createAnswer().sdp));

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            Assert.Equal(100, answerer.VideoStream.GetSendingFormat().ID);

            var answer = answerer.createAnswer();
            Assert.Equal(new[] { 100 }, VideoPayloadIds(answer.sdp));
            await answerer.setLocalDescription(answer);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal(100, offerer.VideoStream.GetSendingFormat().ID);
            Assert.Equal(H264_FMTP, offerer.VideoStream.GetSendingFormat().Fmtp);

            offerer.close();
            withoutPreferences.close();
            answerer.close();
        }

        /// <summary>
        /// The same as <see cref="H264PreferenceAnswersWithOnlyItsOwnProfile"/> with the preference set after the
        /// offer: the offer agreed Baseline and Constrained Baseline, Baseline first as the offer has it, and the answer
        /// createAnswer chooses has only Constrained Baseline, sent once it's set.
        /// </summary>
        [Fact]
        public async Task H264PreferenceSetAfterTheOfferAnswersWithOnlyItsOwnProfile()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: false, VP8, H264_BASELINE, H264, H264_HIGH);
            var answerer = CreatePeerConnection(withAudio: false, H264);

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            Assert.Equal(102, answerer.VideoStream.GetSendingFormat().ID);

            answerer.getTransceivers().Single().setCodecPreferences(new[] { new RTCRtpCodec(H264) });

            var answer = answerer.createAnswer();
            Assert.Equal(new[] { 100 }, VideoPayloadIds(answer.sdp));
            await answerer.setLocalDescription(answer);
            Assert.Equal(100, answerer.VideoStream.GetSendingFormat().ID);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal(100, offerer.VideoStream.GetSendingFormat().ID);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// An offer with H.264 only in Baseline, as SIP phones often make, to an answerer preferring Constrained
        /// Baseline: with none of its own profile to take, the preference takes the Baseline format it covers, so the
        /// video isn't rejected.
        /// </summary>
        [Fact]
        public async Task H264PreferenceTakesTheProfileItCoversWithoutItsOwn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection(withAudio: false, H264_BASELINE);
            var answerer = CreatePeerConnection(withAudio: false, H264);
            answerer.getTransceivers().Single().setCodecPreferences(new[] { new RTCRtpCodec(H264) });

            await Exchange(offerer, answerer);

            Assert.Equal(102, answerer.VideoStream.GetSendingFormat().ID);
            Assert.Equal(102, offerer.VideoStream.GetSendingFormat().ID);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Our offer, from a track with Baseline and Constrained Baseline, has both without preferences and only
        /// Constrained Baseline when that's the one preferred.
        /// </summary>
        [Fact]
        public void H264PreferenceOffersOnlyItsOwnProfile()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var pc = CreatePeerConnection(withAudio: false, H264_BASELINE, H264);
            Assert.Equal(new[] { 102, 100 }, VideoPayloadIds(pc.createOffer().sdp));

            pc.getTransceivers().Single().setCodecPreferences(new[] { new RTCRtpCodec(H264) });
            Assert.Equal(new[] { 100 }, VideoPayloadIds(pc.createOffer().sdp));

            pc.close();
        }

        private static async Task<string> Exchange(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer();
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(offer));
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            return offer.sdp;
        }

        private static string[] VideoOfferCodecs(RTCPeerConnection pc) => VideoCodecs(pc.createOffer().sdp);

        private static int[] VideoPayloadIds(string sdp) =>
            SDP.ParseSDPDescription(sdp).Media.Single(x => x.Media == SDPMediaTypesEnum.video)
                .MediaFormats.Values.Where(x => x.IsVideoMediaCodec).Select(x => x.ID).ToArray();

        private static string[] VideoCodecs(string sdp) =>
            SDP.ParseSDPDescription(sdp).Media.Single(x => x.Media == SDPMediaTypesEnum.video)
                .MediaFormats.Values.Where(x => x.IsVideoMediaCodec).Select(x => x.Name()).ToArray();

        private static RTCPeerConnection CreatePeerConnection(bool withAudio, params VideoFormat[] videoFormats)
        {
            var pc = new RTCPeerConnection(null);
            if (withAudio)
            {
                pc.addTrack(new MediaStreamTrack(new List<AudioFormat>
                {
                    new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                    new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA),
                }));
            }
            pc.addTrack(new MediaStreamTrack(videoFormats.ToList()));
            return pc;
        }
    }
}
