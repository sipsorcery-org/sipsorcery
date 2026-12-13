//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionDataChannelRenegotiationUnitTest.cs
//
// Description: A data channel created on a call whose offer/answer exchange had
// no data channel m-line (W3C WebRTC sections 4.7.3 and 6.1): it waits, raises
// negotiationneeded in the stable state, and the next offer adds an
// m=application line. The browser interop tests found createDataChannel
// throwing instead on a connected audio call; the integration tests
// (RTCPeerConnectionDataChannelRenegotiationTest) cover that connected case.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 13 Dec 2026  Claude          Created.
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
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionDataChannelRenegotiationUnitTest
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

        private readonly ILogger logger;

        public RTCPeerConnectionDataChannelRenegotiationUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A data channel created after an audio only exchange is returned connecting and raises
        /// negotiationneeded. The re-offer adds an m=application line for it, after the audio, and the
        /// answer takes it.
        /// </summary>
        [Fact]
        public async Task DataChannelAfterAnAudioExchangeRaisesNegotiationNeeded()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            var first = await NegotiateAsync(alice, bob);
            Assert.DoesNotContain(Sdp(first).Media, x => x.Media == SDPMediaTypesEnum.application);

            var negotiationNeeded = NegotiationNeeded(alice);
            var dc = await alice.createDataChannel("dc");

            Assert.Equal(RTCDataChannelState.connecting, dc.readyState);
            await WithTimeout(negotiationNeeded);

            var reoffer = await NegotiateAsync(alice, bob);

            var media = Sdp(reoffer).Media;
            Assert.Equal(new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.application }, media.Select(x => x.Media));
            Assert.Equal(RTCPeerConnection.RTP_MEDIA_DATACHANNEL_UDPDTLS_PROFILE, media[1].Transport);
            Assert.NotEqual(0, media[1].Port);
            var answered = Sdp(bob.localDescription).Media.Single(x => x.Media == SDPMediaTypesEnum.application);
            Assert.NotEqual(0, answered.Port);
            Assert.Equal((ushort)5000, answered.SctpPort);
        }

        /// <summary>
        /// The remote peer re-offers first, without a data channel m-line, so the answer can't have one. Once
        /// it's set, and the signalling state is stable again, negotiationneeded is raised for the data channel
        /// that's still waiting, and the next offer has it.
        /// </summary>
        [Fact]
        public async Task DataChannelStillWaitingAfterAnswerRaisesNegotiationNeeded()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            await NegotiateAsync(alice, bob);

            await alice.createDataChannel("dc");

            var offer = bob.createOffer();
            await bob.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(offer));
            var answer = alice.createAnswer();
            Assert.DoesNotContain(Sdp(answer).Media, x => x.Media == SDPMediaTypesEnum.application);

            // Set from here: the remote offer cleared the flag the data channel set, and nothing was raised
            // for it while the offer was outstanding.
            var negotiationNeeded = NegotiationNeeded(alice);
            await alice.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(answer));

            await WithTimeout(negotiationNeeded);
            Assert.Contains(Sdp(alice.createOffer()).Media, x => x.Media == SDPMediaTypesEnum.application);
        }

        /// <summary>
        /// An offer made before negotiationneeded is raised has the data channel, so the event isn't raised
        /// while it's outstanding (W3C WebRTC section 4.7.3: only in the stable state), nor once its answer
        /// has taken the data channel.
        /// </summary>
        [Fact]
        public async Task NegotiationNeededIsNotRaisedForAnOfferThatHasTheDataChannel()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            await NegotiateAsync(alice, bob);

            int raised = 0;
            alice.onnegotiationneeded += () => Interlocked.Increment(ref raised);

            await alice.createDataChannel("dc");
            var offer = alice.createOffer();
            await alice.setLocalDescription(offer);
            Assert.Contains(Sdp(offer).Media, x => x.Media == SDPMediaTypesEnum.application);

            // Longer than the moment negotiationneeded waits for.
            await Task.Delay(500);
            Assert.Equal(0, Volatile.Read(ref raised));

            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            await bob.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

            await Task.Delay(500);
            Assert.Equal(0, Volatile.Read(ref raised));
        }

        /// <summary>
        /// Rolling back the offer that had the data channel leaves it waiting, and negotiationneeded is raised
        /// again for it.
        /// </summary>
        [Fact]
        public async Task RollingBackTheOfferRaisesNegotiationNeededAgain()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            await NegotiateAsync(alice, bob);

            await alice.createDataChannel("dc");
            await alice.setLocalDescription(alice.createOffer());

            var negotiationNeeded = NegotiationNeeded(alice);
            Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));

            await WithTimeout(negotiationNeeded);
            Assert.Equal(RTCSignalingState.stable, alice.signalingState);
        }

        /// <summary>
        /// A data channel that an exchange had from the start doesn't need another one, nor does a second
        /// channel created after it: no negotiationneeded.
        /// </summary>
        [Fact]
        public async Task DataChannelInTheFirstExchangeNeedsNoOther()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();

            await alice.createDataChannel("dc");
            await NegotiateAsync(alice, bob);

            int raised = 0;
            alice.onnegotiationneeded += () => Interlocked.Increment(ref raised);
            await alice.createDataChannel("dc2");

            await Task.Delay(500);
            Assert.Equal(0, Volatile.Read(ref raised));
            Assert.Equal(2, alice.DataChannels.Count);
        }

        private static Task NegotiationNeeded(RTCPeerConnection pc)
        {
            var raised = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pc.onnegotiationneeded += () => raised.TrySetResult(true);
            return raised.Task;
        }

        private static async Task<RTCSessionDescriptionInit> NegotiateAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            return offer;
        }

        private static async Task WithTimeout(Task task)
        {
            var completed = await Task.WhenAny(task, Task.Delay(Timeout));
            Assert.Same(task, completed);
            await task;
        }

        private static SDP Sdp(RTCSessionDescriptionInit description) => SDP.ParseSDPDescription(description.sdp);

        private static SDP Sdp(RTCSessionDescription description) => description.sdp;
    }
}
