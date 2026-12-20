//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionTrackEventUnitTest.cs
//
// Description: RTCPeerConnection.ontrack (W3C WebRTC section 5.7, RTCTrackEvent;
// issue 1135) and the recvonly transceiver a remote offer's new m-line
// gets: when the event is raised, in which order, when it's raised again, and
// what a handler that throws does.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 20 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionTrackEventUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionTrackEventUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A remote offer raises a track event for each m-line it sends on, in m-line order, after the change
        /// of signalling state, and before the answer is created (W3C WebRTC section 4.4.1.4).
        /// </summary>
        [Fact]
        public void RemoteOfferRaisesTrackEventsAfterTheSignallingStateChange()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track());
            using var bob = CreatePeer(audio: true);

            var raised = new List<string>();
            bob.onsignalingstatechange += () => raised.Add($"signalling {bob.signalingState}");
            bob.ontrack += e => raised.Add($"track {e.transceiver.kind} {e.transceiver.mid} {bob.signalingState}");

            var offer = CreateAndSetOffer(alice);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));

            Assert.Equal(new[]
            {
                "signalling have_remote_offer",
                "track audio 0 have_remote_offer",
                "track video 1 have_remote_offer",
            }, raised);
        }

        /// <summary>
        /// An m-line of the remote offer no track of ours was there for gets a transceiver that receives: the
        /// answer is recvonly, with the offer's mid, and getTransceivers has it.
        /// </summary>
        [Fact]
        public async Task NewRemoteMLineIsAnsweredRecvonly()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track());
            using var bob = CreatePeer(audio: true);

            RTCTrackEvent video = null;
            bob.ontrack += e => video = e.transceiver.kind == SDPMediaTypesEnum.video ? e : video;

            var answer = await ExchangeAsync(alice, bob);

            Assert.NotNull(video);
            Assert.Same(video.transceiver, bob.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.video));
            Assert.Same(bob.VideoStream, video.transceiver.Stream);
            Assert.Same(bob.VideoStream.RemoteTrack, video.track);

            var answeredVideo = answer.Media.Single(x => x.Media == SDPMediaTypesEnum.video);
            Assert.Equal(MediaStreamStatusEnum.RecvOnly, answeredVideo.MediaStreamStatus);
            Assert.Equal(video.transceiver.mid, answeredVideo.MediaID);
            Assert.NotEqual(0, answeredVideo.Port);

            Assert.Equal(MediaStreamStatusEnum.SendOnly, alice.VideoStream.LocalTrack.StreamStatus);
        }

        /// <summary>
        /// A remote offer that only receives on a new m-line is answered inactive, and raises no track event.
        /// Our own next offer has the transceiver's recvonly.
        /// </summary>
        [Fact]
        public async Task NewRemoteMLineThatOnlyReceivesIsAnsweredInactive()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track(MediaStreamStatusEnum.RecvOnly));
            using var bob = CreatePeer(audio: true);

            var kinds = new List<SDPMediaTypesEnum>();
            bob.ontrack += e => kinds.Add(e.transceiver.kind);

            var answer = await ExchangeAsync(alice, bob);

            Assert.Equal(new[] { SDPMediaTypesEnum.audio }, kinds);
            Assert.Equal(MediaStreamStatusEnum.Inactive, answer.Media.Single(x => x.Media == SDPMediaTypesEnum.video).MediaStreamStatus);

            var bobOffer = SDP.ParseSDPDescription(bob.createOffer().sdp);
            Assert.Equal(MediaStreamStatusEnum.RecvOnly, bobOffer.Media.Single(x => x.Media == SDPMediaTypesEnum.video).MediaStreamStatus);
        }

        /// <summary>
        /// A re-offer that changes nothing raises no track event: the remote party was already sending.
        /// </summary>
        [Fact]
        public async Task ReofferWithNoChangesRaisesNoTrackEvent()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track());
            using var bob = CreatePeer(audio: true);

            int raised = 0;
            bob.ontrack += _ => raised++;

            await ExchangeAsync(alice, bob);
            Assert.Equal(2, raised);

            await ExchangeAsync(alice, bob);
            await ExchangeAsync(bob, alice);
            Assert.Equal(2, raised);
        }

        /// <summary>
        /// The remote party stops sending video (recvonly), then starts again: the track event is raised again
        /// when it starts, and not when it stops.
        /// </summary>
        [Fact]
        public async Task RemotePartySendingAgainRaisesTheTrackEventAgain()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track());
            using var bob = CreatePeer(audio: true);

            var kinds = new List<SDPMediaTypesEnum>();
            bob.ontrack += e => kinds.Add(e.transceiver.kind);

            await ExchangeAsync(alice, bob);
            kinds.Clear();

            alice.SetMediaStreamStatus(SDPMediaTypesEnum.video, MediaStreamStatusEnum.RecvOnly);
            await ExchangeAsync(alice, bob);
            Assert.Empty(kinds);

            alice.SetMediaStreamStatus(SDPMediaTypesEnum.video, MediaStreamStatusEnum.SendRecv);
            await ExchangeAsync(alice, bob);
            Assert.Equal(new[] { SDPMediaTypesEnum.video }, kinds);
        }

        /// <summary>
        /// Our answer stops receiving video (sendonly), so the next remote offer that sends it raises the track
        /// event again (W3C WebRTC section 4.4.1.4: a local answer sets [[FiredDirection]]).
        /// </summary>
        [Fact]
        public async Task OurAnswerThatStopsReceivingRaisesTheTrackEventAgain()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track());
            using var bob = CreatePeer(audio: true, video: Vp8Track());

            var kinds = new List<SDPMediaTypesEnum>();
            bob.ontrack += e => kinds.Add(e.transceiver.kind);

            await ExchangeAsync(alice, bob);
            Assert.Equal(new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video }, kinds);
            kinds.Clear();

            bob.SetMediaStreamStatus(SDPMediaTypesEnum.video, MediaStreamStatusEnum.SendOnly);
            var answer = await ExchangeAsync(alice, bob);
            Assert.Equal(MediaStreamStatusEnum.SendOnly, answer.Media.Single(x => x.Media == SDPMediaTypesEnum.video).MediaStreamStatus);
            Assert.Empty(kinds);

            bob.SetMediaStreamStatus(SDPMediaTypesEnum.video, MediaStreamStatusEnum.SendRecv);
            await ExchangeAsync(alice, bob);
            Assert.Equal(new[] { SDPMediaTypesEnum.video }, kinds);
        }

        /// <summary>
        /// A remote answer raises a track event for each m-line it sends on: here audio, and not the video the
        /// answering side has no track for, which it answers recvonly.
        /// </summary>
        [Fact]
        public async Task RemoteAnswerRaisesTrackEventsForWhatItSends()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track());
            using var bob = CreatePeer(audio: true);

            var kinds = new List<SDPMediaTypesEnum>();
            alice.ontrack += e => kinds.Add(e.transceiver.kind);

            var offer = CreateAndSetOffer(alice);
            Assert.Empty(kinds);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            await bob.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

            Assert.Equal(new[] { SDPMediaTypesEnum.audio }, kinds);
        }

        /// <summary>
        /// An m-line our answer rejects, with no codec in common, raises no track event.
        /// </summary>
        [Fact]
        public void RejectedMLineRaisesNoTrackEvent()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track());
            using var bob = CreatePeer(audio: true, video: H264Track());

            var kinds = new List<SDPMediaTypesEnum>();
            bob.ontrack += e => kinds.Add(e.transceiver.kind);

            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(CreateAndSetOffer(alice)));

            Assert.Equal(new[] { SDPMediaTypesEnum.audio }, kinds);
            Assert.Equal(0, SDP.ParseSDPDescription(bob.createAnswer().sdp).Media.Single(x => x.Media == SDPMediaTypesEnum.video).Port);
        }

        /// <summary>
        /// An exception from a track event handler is thrown from setRemoteDescription, once the description
        /// has been applied: the answer can still be created and set.
        /// </summary>
        [Fact]
        public async Task TrackEventHandlerExceptionIsThrownAfterTheDescriptionIsApplied()
        {
            using var alice = CreatePeer(audio: true, video: Vp8Track());
            using var bob = CreatePeer(audio: true);

            bob.ontrack += _ => throw new InvalidOperationException("handler");

            var offer = CreateAndSetOffer(alice);
            var thrown = Assert.Throws<InvalidOperationException>(() => bob.setRemoteDescription(offer));
            Assert.Equal("handler", thrown.Message);

            Assert.Equal(RTCSignalingState.have_remote_offer, bob.signalingState);
            Assert.NotNull(bob.remoteDescription);

            var answer = bob.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await bob.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));
        }

        /// <summary>
        /// SIP keeps answering an m-line no track was there for inactive: only a peer connection has a
        /// transceiver that receives without a track.
        /// </summary>
        [Fact]
        public void SipSessionAnswersANewMLineInactive()
        {
            using var alice = new RTPSession(false, false, false);
            alice.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            alice.addTrack(Vp8Track());
            var offer = alice.CreateOffer(IPAddress.Loopback);

            using var bob = new RTPSession(false, false, false);
            bob.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));

            Assert.Equal(SetDescriptionResultEnum.OK, bob.SetRemoteDescription(SdpType.offer, offer));
            var answer = bob.CreateAnswer(IPAddress.Loopback);
            var answeredVideo = answer.Media.Single(x => x.Media == SDPMediaTypesEnum.video);
            Assert.True(answeredVideo.Port == 0 || answeredVideo.MediaStreamStatus == MediaStreamStatusEnum.Inactive,
                $"The SIP answer's video is {answeredVideo.MediaStreamStatus} on port {answeredVideo.Port}.");
        }

        private static RTCPeerConnection CreatePeer(bool audio, MediaStreamTrack video = null)
        {
            var pc = new RTCPeerConnection();
            if (audio)
            {
                pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                    new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            }
            if (video != null)
            {
                pc.addTrack(video);
            }
            return pc;
        }

        private static MediaStreamTrack Vp8Track(MediaStreamStatusEnum status = MediaStreamStatusEnum.SendRecv) =>
            new MediaStreamTrack(SDPMediaTypesEnum.video, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000) }, status);

        private static MediaStreamTrack H264Track() =>
            new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264", 90000, 1, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f"),
            });

        private static RTCSessionDescriptionInit CreateAndSetOffer(RTCPeerConnection offerer)
        {
            var offer = offerer.createOffer();
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setLocalDescription(offer).Result);
            return offer;
        }

        /// <summary>An offer from the offerer and the answer to it, both set on both sides.</summary>
        /// <returns>The answer.</returns>
        private static async Task<SDP> ExchangeAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer();
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(offer));
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            return SDP.ParseSDPDescription(answer.sdp);
        }
    }
}
