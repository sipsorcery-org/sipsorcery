//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionLateTrackUnitTest.cs
//
// Description: A track added too late for the offer/answer exchange under way:
// after the offer or the answer was created. It isn't in the exchange, doesn't
// send beyond what the answer says, and once the exchange completes
// negotiationneeded is raised for it (W3C WebRTC section 4.7.3).
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionLateTrackUnitTest
    {
        /// <summary>Longer than the moment negotiationneeded waits for before it's raised.</summary>
        private const int EventWaitMilliseconds = 400;

        private readonly ILogger logger;

        public RTCPeerConnectionLateTrackUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private static MediaStreamTrack VideoTrack() => new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, 96));

        private static SDPMediaAnnouncement Video(string sdp) =>
            SDP.ParseSDPDescription(sdp).Media.SingleOrDefault(x => x.Media == SDPMediaTypesEnum.video);

        private static async Task AnswerAsync(RTCPeerConnection offerer, RTCPeerConnection answerer, RTCSessionDescriptionInit offer)
        {
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
        }

        /// <summary>
        /// Counts negotiationneeded, once the event for the tracks the peer connection was built with is past.
        /// </summary>
        private static async Task<Func<int>> CountNegotiationNeededAsync(RTCPeerConnection pc)
        {
            await Task.Delay(EventWaitMilliseconds);
            int raised = 0;
            pc.onnegotiationneeded += () => Interlocked.Increment(ref raised);
            return () => Volatile.Read(ref raised);
        }

        /// <summary>
        /// A track added after the offer was created, before or after the offer is set, isn't in it. The event is
        /// raised once the answer completes the exchange, not before, and the next offer has the track.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task TrackAddedAfterTheOffer_NegotiationNeededOnceAnswered(bool isOfferSet)
        {
            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            var raised = await CountNegotiationNeededAsync(alice);

            var offer = alice.createOffer();
            if (isOfferSet)
            {
                Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(offer));
                alice.addTrack(VideoTrack());
                await Task.Delay(EventWaitMilliseconds);
                Assert.Equal(0, raised());
            }
            else
            {
                alice.addTrack(VideoTrack());
                Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(offer));
            }
            Assert.Null(Video(offer.sdp));

            await AnswerAsync(alice, bob, offer);

            Assert.True(alice.RequireRenegotiation);
            await Task.Delay(EventWaitMilliseconds);
            Assert.Equal(1, raised());

            var next = alice.createOffer();
            Assert.Equal(MediaStreamStatusEnum.SendRecv, Video(next.sdp).MediaStreamStatus);

            // The exchange that has it settles it.
            Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(next));
            await AnswerAsync(alice, bob, next);
            Assert.False(alice.RequireRenegotiation);
            await Task.Delay(EventWaitMilliseconds);
            Assert.Equal(1, raised());
        }

        /// <summary>
        /// A track added after the answer was created, which answered the video m-line recvonly. Once that answer
        /// is set the track doesn't send (RFC 3264 section 6.1), the event is raised, and the next offer has the
        /// m-line sendrecv.
        /// </summary>
        [Fact]
        public async Task TrackAddedAfterTheAnswer_KeepsToTheAnswerUntilTheNextExchange()
        {
            using var alice = new PeerConnectionBuilder().WithAudioTrack().WithTrack(VideoTrack()).Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            var raised = await CountNegotiationNeededAsync(bob);

            var offer = alice.createOffer();
            Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(offer));
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            Assert.Equal(MediaStreamStatusEnum.RecvOnly, Video(answer.sdp).MediaStreamStatus);

            var track = VideoTrack();
            bob.addTrack(track);
            Assert.Equal(SetDescriptionResultEnum.OK, await bob.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

            Assert.Same(track, bob.VideoStream.LocalTrack);
            Assert.Equal(MediaStreamStatusEnum.RecvOnly, track.StreamStatus);

            await Task.Delay(EventWaitMilliseconds);
            Assert.Equal(1, raised());

            var next = bob.createOffer();
            Assert.Equal(MediaStreamStatusEnum.SendRecv, Video(next.sdp).MediaStreamStatus);
            Assert.Equal(SetDescriptionResultEnum.OK, await bob.setLocalDescription(next));
            await AnswerAsync(bob, alice, next);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, track.StreamStatus);
            Assert.False(bob.RequireRenegotiation);
        }

        /// <summary>
        /// A track added before the answer is created is in it, so there's nothing more to negotiate. So is one
        /// added after an answer that's created again.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task TrackInTheAnswer_NegotiationNotNeeded(bool isAnswerCreatedTwice)
        {
            using var alice = new PeerConnectionBuilder().WithAudioTrack().WithTrack(VideoTrack()).Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            var raised = await CountNegotiationNeededAsync(bob);

            var offer = alice.createOffer();
            Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(offer));
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            if (isAnswerCreatedTwice)
            {
                bob.createAnswer();
            }
            var track = VideoTrack();
            bob.addTrack(track);
            var answer = bob.createAnswer();
            Assert.Equal(MediaStreamStatusEnum.SendRecv, Video(answer.sdp).MediaStreamStatus);
            Assert.Equal(SetDescriptionResultEnum.OK, await bob.setLocalDescription(answer));

            Assert.Equal(MediaStreamStatusEnum.SendRecv, track.StreamStatus);
            Assert.False(bob.RequireRenegotiation);
            await Task.Delay(EventWaitMilliseconds);
            Assert.Equal(0, raised());
        }

        /// <summary>
        /// An answerer with a video track the audio only offer has no m-line for needs an exchange of its own.
        /// </summary>
        [Fact]
        public async Task TrackTheOfferHasNoLineFor_NegotiationNeededOnceAnswered()
        {
            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().WithTrack(VideoTrack()).Build();
            var raised = await CountNegotiationNeededAsync(bob);

            var offer = alice.createOffer();
            Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(offer));
            await AnswerAsync(alice, bob, offer);

            await Task.Delay(EventWaitMilliseconds);
            Assert.Equal(1, raised());
        }

        /// <summary>
        /// An answer that narrows a direction, or rejects an m-line, agrees less than was offered, and offering
        /// the same again wouldn't change that: neither side needs another exchange.
        /// </summary>
        [Theory]
        [InlineData(MediaStreamStatusEnum.RecvOnly)]
        [InlineData(MediaStreamStatusEnum.SendOnly)]
        [InlineData(MediaStreamStatusEnum.Inactive)]
        [InlineData(null)]
        public async Task NarrowedOrRejectedLine_NegotiationNotNeeded(MediaStreamStatusEnum? answererDirection)
        {
            var answererVideo = answererDirection.HasValue
                ? new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, 96), answererDirection.Value)
                : new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.H265, 102));

            using var alice = new PeerConnectionBuilder().WithAudioTrack().WithTrack(VideoTrack()).Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().WithTrack(answererVideo).Build();

            var offer = alice.createOffer();
            Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(offer));
            await AnswerAsync(alice, bob, offer);
            logger.LogDebug("Answer:\n{Sdp}", bob.localDescription.sdp);

            Assert.False(alice.RequireRenegotiation);
            Assert.False(bob.RequireRenegotiation);
        }
    }
}
