//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionTrackEventTest.cs
//
// Description: Media a remote peer sends on an m-line no track of ours was
// there for (issue 1135). The remote offer raises ontrack, the answer is
// recvonly, as for the transceiver W3C WebRTC creates for it, and the media
// arrives on the transceiver's stream without the application adding a track.
// It used to be answered inactive, so nothing was sent.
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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.IntegrationTests
{
    public class RTCPeerConnectionTrackEventTest
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        private const int VP8_PAYLOAD_TYPE = 96;

        private readonly ILogger logger;

        public RTCPeerConnectionTrackEventTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Video added to a connected audio call by one side only. The other side has no video track: the
        /// re-offer raises ontrack there, its answer is recvonly, and the video arrives on the transceiver's
        /// stream.
        /// </summary>
        [Fact]
        public async Task VideoAddedToAnAudioCallArrivesWithoutAVideoTrack()
        {
            var alice = CreatePeer(withVideo: false);
            var bob = CreatePeer(withVideo: false);

            try
            {
                await ConnectAsync(alice, bob);

                var trackEvents = new List<RTCTrackEvent>();
                bob.ontrack += trackEvents.Add;

                alice.addTrack(CreateVideoTrack());
                await NegotiateAsync(alice, bob);

                var trackEvent = Assert.Single(trackEvents);
                Assert.Equal(SDPMediaTypesEnum.video, trackEvent.transceiver.kind);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, trackEvent.track.StreamStatus);
                Assert.True(trackEvent.track.IsRemote);

                var answerVideo = bob.localDescription.sdp.Media.Single(x => x.Media == SDPMediaTypesEnum.video);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, answerVideo.MediaStreamStatus);
                Assert.Equal(trackEvent.transceiver.mid, answerVideo.MediaID);
                Assert.Equal(MediaStreamStatusEnum.SendOnly, alice.VideoStream.LocalTrack.StreamStatus);

                await AssertVideoArrivesAsync(alice, bob, trackEvent.transceiver.Stream);
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        /// <summary>
        /// The first offer has audio and video, and the answering side has no track at all. Each m-line raises
        /// ontrack, in order, the answer receives both, and both kinds of media arrive.
        /// </summary>
        [Fact]
        public async Task OfferToAPeerWithNoTracksIsReceivedOnBothMLines()
        {
            var alice = CreatePeer(withVideo: true);
            var bob = new RTCPeerConnection();

            try
            {
                var trackEvents = new List<RTCTrackEvent>();
                bob.ontrack += trackEvents.Add;

                await ConnectAsync(alice, bob);

                Assert.Equal(new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video }, trackEvents.Select(x => x.transceiver.kind));
                Assert.Equal(bob.getTransceivers(), trackEvents.Select(x => x.transceiver));
                Assert.All(bob.localDescription.sdp.Media, x => Assert.Equal(MediaStreamStatusEnum.RecvOnly, x.MediaStreamStatus));

                var audioReceived = Received(trackEvents[0].transceiver.Stream, packet => true);
                alice.SendRtpRaw(SDPMediaTypesEnum.audio, new byte[160], 0, 0, (int)SDPWellKnownMediaFormatsEnum.PCMU);
                await WithTimeoutRepeating(audioReceived,
                    () => alice.SendRtpRaw(SDPMediaTypesEnum.audio, new byte[160], 0, 0, (int)SDPWellKnownMediaFormatsEnum.PCMU));

                await AssertVideoArrivesAsync(alice, bob, trackEvents[1].transceiver.Stream);
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        /// <summary>
        /// The answering application adds a video track from its ontrack handler, as an application that
        /// answers video with video does: the answer sends as well, and video goes both ways.
        /// </summary>
        [Fact]
        public async Task TrackAddedFromTheTrackEventSendsBothWays()
        {
            var alice = CreatePeer(withVideo: false);
            var bob = CreatePeer(withVideo: false);

            try
            {
                await ConnectAsync(alice, bob);

                RTCTrackEvent trackEvent = null;
                bob.ontrack += e =>
                {
                    trackEvent = e;
                    bob.addTrack(CreateVideoTrack());
                };

                alice.addTrack(CreateVideoTrack());
                await NegotiateAsync(alice, bob);

                Assert.NotNull(trackEvent);
                Assert.Same(trackEvent.transceiver, bob.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.video));
                var answerVideo = bob.localDescription.sdp.Media.Single(x => x.Media == SDPMediaTypesEnum.video);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, answerVideo.MediaStreamStatus);

                await AssertVideoArrivesAsync(alice, bob, trackEvent.transceiver.Stream);
                await AssertVideoArrivesAsync(bob, alice, alice.VideoStream);
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        private static RTCPeerConnection CreatePeer(bool withVideo)
        {
            var pc = new RTCPeerConnection();
            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            if (withVideo)
            {
                pc.addTrack(CreateVideoTrack());
            }
            return pc;
        }

        private static MediaStreamTrack CreateVideoTrack() =>
            new MediaStreamTrack(SDPMediaTypesEnum.video, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, VP8_PAYLOAD_TYPE, "VP8", 90000) });

        /// <summary>
        /// Video RTP sent by the sender arrives on the receiving stream, with the negotiated payload type, and
        /// the receiving peer connection raises it with the stream's index.
        /// </summary>
        private static async Task AssertVideoArrivesAsync(RTCPeerConnection sender, RTCPeerConnection receiver, MediaStream receivingStream)
        {
            var received = Received(receivingStream, packet => packet.Header.PayloadType == VP8_PAYLOAD_TYPE);

            var receivedByIndex = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            receiver.OnRtpPacketReceivedByIndex += (index, remote, kind, packet) =>
            {
                if (kind == SDPMediaTypesEnum.video && packet.Header.PayloadType == VP8_PAYLOAD_TYPE)
                {
                    receivedByIndex.TrySetResult(index);
                }
            };

            await WithTimeoutRepeating(Task.WhenAll(received, receivedByIndex.Task),
                () => sender.SendRtpRaw(SDPMediaTypesEnum.video, new byte[] { 0x10, 0x00, 0x00, 0x9d, 0x01, 0x2a }, 0, 1, VP8_PAYLOAD_TYPE));
            Assert.Equal(receivingStream.Index, await receivedByIndex.Task);
        }

        private static Task<RTPPacket> Received(MediaStream stream, Func<RTPPacket, bool> match)
        {
            var received = new TaskCompletionSource<RTPPacket>(TaskCreationOptions.RunContinuationsAsynchronously);
            stream.OnRtpPacketReceivedByIndex += (index, remote, kind, packet) =>
            {
                if (match(packet))
                {
                    received.TrySetResult(packet);
                }
            };
            return received.Task;
        }

        private static async Task ConnectAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var connected = Task.WhenAll(ConnectedAsync(offerer), ConnectedAsync(answerer));
            await NegotiateAsync(offerer, answerer);
            await WithTimeout(connected);
        }

        private static async Task NegotiateAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
        }

        private static Task ConnectedAsync(RTCPeerConnection pc)
        {
            var connected = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.onconnectionstatechange += state =>
            {
                if (state == RTCPeerConnectionState.connected)
                {
                    connected.TrySetResult(true);
                }
            };
            return connected.Task;
        }

        private static async Task WithTimeout(Task task)
        {
            var completed = await Task.WhenAny(task, Task.Delay(Timeout));
            Assert.Same(task, completed);
            await task;
        }

        /// <summary>
        /// Sends every 50 ms until the task completes, or fails after the timeout: the first packets can arrive
        /// before the receiving side has the SRTP keys.
        /// </summary>
        private static async Task WithTimeoutRepeating(Task task, Action send)
        {
            using var cts = new CancellationTokenSource(Timeout);
            while (!task.IsCompleted && !cts.IsCancellationRequested)
            {
                send();
                await Task.WhenAny(task, Task.Delay(50));
            }
            Assert.True(task.IsCompleted, "The media didn't arrive.");
            await task;
        }
    }
}
