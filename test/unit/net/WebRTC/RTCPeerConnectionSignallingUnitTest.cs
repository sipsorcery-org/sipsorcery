//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionSignallingUnitTest.cs
//
// Description: Tests for the signalling state and the pending and current
// descriptions of a peer connection, as the W3C WebRTC API defines them (W3C
// WebRTC section 4.4, RFC 9429 sections 4.1.10 to 4.1.16 and 5.6): every
// description type checked against the state, provisional answers, rollback,
// a remote offer while ours is outstanding, and the SDP given to
// setLocalDescription.
//
// History:
// 11 Dec 2026  Aaron Clauson   Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.UnitTests;
using SIPSorcery.SIP.App;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionSignallingUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionSignallingUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        private static RTCPeerConnection CreatePeerConnection() => new PeerConnectionBuilder().WithAudioTrack().Build();

        /// <summary>
        /// Records the signalling state each time the event fires.
        /// </summary>
        private static List<RTCSignalingState> RecordStates(RTCPeerConnection pc)
        {
            var states = new List<RTCSignalingState>();
            pc.onsignalingstatechange += () => states.Add(pc.signalingState);
            return states;
        }

        /// <summary>
        /// A new peer connection is in stable, with no descriptions (W3C WebRTC section 4.4.1.1).
        /// </summary>
        [Fact]
        public void StartsStable()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var pc = CreatePeerConnection();

            Assert.Equal(RTCSignalingState.stable, pc.signalingState);
            Assert.Null(pc.localDescription);
            Assert.Null(pc.remoteDescription);
            Assert.Null(pc.currentLocalDescription);
            Assert.Null(pc.pendingLocalDescription);
            Assert.Null(pc.currentRemoteDescription);
            Assert.Null(pc.pendingRemoteDescription);
        }

        /// <summary>
        /// A full offer/answer exchange: our offer pending until their answer, then both current, and the
        /// event raised for each change of state.
        /// </summary>
        [Fact]
        public async Task OfferAnswerMovesPendingToCurrent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();
            var offererStates = RecordStates(offerer);
            var answererStates = RecordStates(answerer);

            var offer = offerer.createOffer();
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(offer));
            Assert.Equal(RTCSignalingState.have_local_offer, offerer.signalingState);
            Assert.Equal(RTCSdpType.offer, offerer.pendingLocalDescription?.type);
            Assert.Null(offerer.currentLocalDescription);
            Assert.Same(offerer.pendingLocalDescription, offerer.localDescription);

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            Assert.Equal(RTCSignalingState.have_remote_offer, answerer.signalingState);
            Assert.Equal(RTCSdpType.offer, answerer.pendingRemoteDescription?.type);

            var answer = answerer.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
            Assert.Equal(RTCSignalingState.stable, answerer.signalingState);
            Assert.Null(answerer.pendingLocalDescription);
            Assert.Null(answerer.pendingRemoteDescription);
            Assert.Equal(RTCSdpType.answer, answerer.currentLocalDescription?.type);
            Assert.Equal(RTCSdpType.offer, answerer.currentRemoteDescription?.type);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
            Assert.Null(offerer.pendingLocalDescription);
            Assert.Null(offerer.pendingRemoteDescription);
            Assert.Equal(RTCSdpType.offer, offerer.currentLocalDescription?.type);
            Assert.Equal(RTCSdpType.answer, offerer.currentRemoteDescription?.type);
            Assert.Same(offerer.currentRemoteDescription, offerer.remoteDescription);

            Assert.Equal(new[] { RTCSignalingState.have_local_offer, RTCSignalingState.stable }, offererStates);
            Assert.Equal(new[] { RTCSignalingState.have_remote_offer, RTCSignalingState.stable }, answererStates);
        }

        /// <summary>
        /// Our offer set again while it's outstanding doesn't change the state, so raises no event.
        /// </summary>
        [Fact]
        public async Task SecondOfferRaisesNoEvent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var pc = CreatePeerConnection();
            var states = RecordStates(pc);

            Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(pc.createOffer()));
            Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(pc.createOffer()));

            Assert.Equal(new[] { RTCSignalingState.have_local_offer }, states);
        }

        /// <summary>
        /// A local answer with no remote offer is refused, and changes nothing (RFC 9429 section 5.6).
        /// </summary>
        [Fact]
        public async Task LocalAnswerInStableIsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            answerer.setRemoteDescription(offer);
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            var states = RecordStates(answerer);

            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, await answerer.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState,
                await answerer.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.pranswer, sdp = answer.sdp }));
            Assert.Equal(RTCSignalingState.stable, answerer.signalingState);
            Assert.Empty(states);
        }

        /// <summary>
        /// A local offer while a remote one is outstanding is refused: it has to be answered first.
        /// </summary>
        [Fact]
        public async Task LocalOfferWithRemoteOfferOutstandingIsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            answerer.setRemoteDescription(offer);

            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, await answerer.setLocalDescription(answerer.createOffer()));
            Assert.Equal(RTCSignalingState.have_remote_offer, answerer.signalingState);
            Assert.Null(answerer.pendingLocalDescription);
        }

        /// <summary>
        /// A remote answer, or provisional answer, with no offer of ours is refused, and changes nothing.
        /// </summary>
        [Fact]
        public async Task RemoteAnswerWithoutOfferIsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();
            using var other = CreatePeerConnection();

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            answerer.setRemoteDescription(offer);
            var answer = answerer.createAnswer();

            var states = RecordStates(other);
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, other.setRemoteDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState,
                other.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.pranswer, sdp = answer.sdp }));
            Assert.Equal(RTCSignalingState.stable, other.signalingState);
            Assert.Null(other.remoteDescription);
            Assert.Empty(states);
        }

        /// <summary>
        /// setLocalDescription takes only the SDP last created: an offer changed in between is refused (W3C
        /// WebRTC section 4.4.2, InvalidModificationError), and so is an answer changed in between.
        /// </summary>
        [Fact]
        public async Task ModifiedLocalDescriptionIsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            var offer = offerer.createOffer();
            var modifiedOffer = new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer.sdp.Replace("s=sipsorcery", "s=changed") };
            Assert.NotEqual(offer.sdp, modifiedOffer.sdp);

            Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, await offerer.setLocalDescription(modifiedOffer));
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
            Assert.Null(offerer.localDescription);

            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(offer));

            answerer.setRemoteDescription(offer);
            var answer = answerer.createAnswer();
            var modifiedAnswer = new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = answer.sdp.Replace("s=sipsorcery", "s=changed") };

            Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, await answerer.setLocalDescription(modifiedAnswer));
            Assert.Equal(RTCSignalingState.have_remote_offer, answerer.signalingState);
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
        }

        /// <summary>
        /// No SDP stands for a new offer or answer, and no description at all for whichever the state calls for
        /// (W3C WebRTC section 4.4.2).
        /// </summary>
        [Fact]
        public async Task ImplicitDescriptions()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(null));
            Assert.Equal(RTCSignalingState.have_local_offer, offerer.signalingState);
            Assert.Equal(RTCSdpType.offer, offerer.localDescription.type);

            var offer = new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offerer.localDescription.sdp.ToString() };
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer }));
            Assert.Equal(RTCSignalingState.stable, answerer.signalingState);
            Assert.Equal(RTCSdpType.answer, answerer.localDescription.type);

            var answer = new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = answerer.localDescription.sdp.ToString() };
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
        }

        /// <summary>
        /// Their provisional answer, then their answer: have-remote-pranswer, with our offer pending under it,
        /// then stable (RFC 9429 section 4.1.10.1).
        /// </summary>
        [Fact]
        public async Task RemoteProvisionalAnswerThenAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();
            var states = RecordStates(offerer);

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            answerer.setRemoteDescription(offer);
            var answer = answerer.createAnswer();
            var pranswer = new RTCSessionDescriptionInit { type = RTCSdpType.pranswer, sdp = answer.sdp };

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(pranswer));
            Assert.Equal(RTCSignalingState.have_remote_pranswer, offerer.signalingState);
            Assert.Equal(RTCSdpType.offer, offerer.pendingLocalDescription?.type);
            Assert.Equal(RTCSdpType.pranswer, offerer.pendingRemoteDescription?.type);
            Assert.Null(offerer.currentRemoteDescription);

            // Another provisional answer leaves the state as it is.
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(pranswer));

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
            Assert.Null(offerer.pendingLocalDescription);
            Assert.Null(offerer.pendingRemoteDescription);
            Assert.Equal(RTCSdpType.offer, offerer.currentLocalDescription?.type);
            Assert.Equal(RTCSdpType.answer, offerer.currentRemoteDescription?.type);

            Assert.Equal(new[] { RTCSignalingState.have_local_offer, RTCSignalingState.have_remote_pranswer, RTCSignalingState.stable }, states);
        }

        /// <summary>
        /// Our provisional answer, then our answer: have-local-pranswer, with their offer pending under it, then
        /// stable. The other end takes them the same way.
        /// </summary>
        [Fact]
        public async Task LocalProvisionalAnswerThenAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            answerer.setRemoteDescription(offer);

            var answer = answerer.createAnswer();
            var pranswer = new RTCSessionDescriptionInit { type = RTCSdpType.pranswer, sdp = answer.sdp };
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(pranswer));
            Assert.Equal(RTCSignalingState.have_local_pranswer, answerer.signalingState);
            Assert.Equal(RTCSdpType.pranswer, answerer.pendingLocalDescription?.type);
            Assert.Equal(RTCSdpType.offer, answerer.pendingRemoteDescription?.type);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(pranswer));

            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
            Assert.Equal(RTCSignalingState.stable, answerer.signalingState);
            Assert.Equal(RTCSdpType.answer, answerer.currentLocalDescription?.type);
            Assert.Equal(RTCSdpType.offer, answerer.currentRemoteDescription?.type);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
        }

        /// <summary>
        /// Our offer rolled back: back to stable, the descriptions of the last exchange, and the ICE role not
        /// taken, so their offer makes us the controlled end (RFC 8445 section 6.1.1).
        /// </summary>
        [Fact]
        public async Task LocalRollbackWithdrawsOurOffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var pc = CreatePeerConnection();
            using var remote = CreatePeerConnection();
            var states = RecordStates(pc);

            Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(pc.createOffer()));
            Assert.True(pc.GetRtpChannel().IsController);

            Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));
            Assert.Equal(RTCSignalingState.stable, pc.signalingState);
            Assert.Null(pc.localDescription);
            Assert.False(pc.GetRtpChannel().IsController);

            var offer = remote.createOffer();
            await remote.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(offer));
            Assert.False(pc.GetRtpChannel().IsController);

            Assert.Equal(new[] { RTCSignalingState.have_local_offer, RTCSignalingState.stable, RTCSignalingState.have_remote_offer }, states);
        }

        /// <summary>
        /// A rollback set as the remote description withdraws our offer too (RFC 9429 section 4.1.10.2).
        /// </summary>
        [Fact]
        public async Task RemoteRollbackWithdrawsOurOffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var pc = CreatePeerConnection();

            await pc.setLocalDescription(pc.createOffer());
            Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));

            Assert.Equal(RTCSignalingState.stable, pc.signalingState);
            Assert.Null(pc.localDescription);
        }

        /// <summary>
        /// A rollback after a completed exchange keeps its descriptions: only the outstanding offer goes.
        /// </summary>
        [Fact]
        public async Task RollbackKeepsTheLastExchange()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            answerer.setRemoteDescription(offer);
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            offerer.setRemoteDescription(answer);

            var current = offerer.currentLocalDescription;
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(offerer.createOffer()));
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));

            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
            Assert.Same(current, offerer.localDescription);
            Assert.Equal(RTCSdpType.answer, offerer.remoteDescription?.type);
            Assert.True(offerer.GetRtpChannel().IsController);
        }

        /// <summary>
        /// A rollback with no offer outstanding is refused.
        /// </summary>
        [Fact]
        public async Task RollbackInStableIsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var pc = CreatePeerConnection();

            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, await pc.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));
            Assert.Equal(RTCSignalingState.stable, pc.signalingState);
        }

        /// <summary>
        /// A rollback of their offer isn't supported: it was applied when it was set. It stays, to be answered.
        /// </summary>
        [Fact]
        public async Task RollbackOfRemoteOfferIsNotSupported()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            answerer.setRemoteDescription(offer);

            Assert.Equal(SetDescriptionResultEnum.RemoteOfferRollbackNotSupported,
                await answerer.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));
            Assert.Equal(SetDescriptionResultEnum.RemoteOfferRollbackNotSupported,
                answerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));
            Assert.Equal(RTCSignalingState.have_remote_offer, answerer.signalingState);

            var answer = answerer.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
        }

        /// <summary>
        /// Their offer while ours is outstanding rolls ours back and is taken (W3C WebRTC section 4.4.2): both
        /// ends offered, one takes the other's offer and answers it, and the end whose offer was taken controls
        /// ICE.
        /// </summary>
        [Fact]
        public async Task RemoteOfferWhileOursOutstandingRollsOursBack()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var polite = CreatePeerConnection();
            using var impolite = CreatePeerConnection();
            var states = RecordStates(polite);

            await polite.setLocalDescription(polite.createOffer());
            var offer = impolite.createOffer();
            await impolite.setLocalDescription(offer);

            Assert.Equal(SetDescriptionResultEnum.OK, polite.setRemoteDescription(offer));
            Assert.Equal(RTCSignalingState.have_remote_offer, polite.signalingState);
            Assert.Null(polite.pendingLocalDescription);
            Assert.Equal(RTCSdpType.offer, polite.pendingRemoteDescription?.type);

            var answer = polite.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await polite.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, impolite.setRemoteDescription(answer));
            Assert.Equal(RTCSignalingState.stable, impolite.signalingState);

            Assert.False(polite.GetRtpChannel().IsController);
            Assert.True(impolite.GetRtpChannel().IsController);

            Assert.Equal(new[]
            {
                RTCSignalingState.have_local_offer,
                RTCSignalingState.stable,
                RTCSignalingState.have_remote_offer,
                RTCSignalingState.stable
            }, states);
        }

        /// <summary>
        /// Closing goes to closed with no event (W3C WebRTC section 4.4.1.3), and then every description is
        /// refused.
        /// </summary>
        [Fact]
        public async Task ClosedRefusesDescriptions()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var pc = CreatePeerConnection();
            using var remote = CreatePeerConnection();
            var offer = remote.createOffer();
            await remote.setLocalDescription(offer);
            var localOffer = pc.createOffer();
            var states = RecordStates(pc);

            pc.close();

            Assert.Equal(RTCSignalingState.closed, pc.signalingState);
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, pc.setRemoteDescription(offer));
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, await pc.setLocalDescription(localOffer));
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, await pc.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));
            Assert.Equal(RTCSignalingState.closed, pc.signalingState);
            Assert.Empty(states);
        }

        /// <summary>
        /// The IMediaSession methods SIP uses: creating an offer or answer changes nothing, and
        /// SetLocalDescription sets it as the local description, so an answer is checked against our offer
        /// and moves the state on.
        /// </summary>
        [Fact]
        public void MediaSessionMethods_CreateChangesNothing_SetLocalDescriptionSets()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            var offer = offerer.CreateOffer(null);
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
            Assert.Null(offerer.localDescription);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetLocalDescription(SdpType.offer, offer));
            Assert.Equal(RTCSignalingState.have_local_offer, offerer.signalingState);
            Assert.Equal(RTCSdpType.offer, offerer.pendingLocalDescription?.type);

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetRemoteDescription(SdpType.offer, offer));
            var answer = answerer.CreateAnswer(null);
            Assert.Equal(RTCSignalingState.have_remote_offer, answerer.signalingState);

            Assert.Equal(SetDescriptionResultEnum.OK, answerer.SetLocalDescription(SdpType.answer, answer));
            Assert.Equal(RTCSignalingState.stable, answerer.signalingState);
            Assert.Equal(RTCSdpType.answer, answerer.currentLocalDescription?.type);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteDescription(SdpType.answer, answer));
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);

            // With no remote offer outstanding an answer can be created, as a transfer does for the old call,
            // but not set.
            var again = answerer.CreateAnswer(null);
            Assert.NotNull(again);
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, answerer.SetLocalDescription(SdpType.answer, again));
            Assert.Equal(RTCSignalingState.stable, answerer.signalingState);
        }

        /// <summary>
        /// SetLocalDescription takes the SDP CreateOffer returned, which the application may have added to, as
        /// SIP applications and the softphone's T.140 data channel do; the local description is the SDP created.
        /// An SDP that isn't the one last created changes nothing.
        /// </summary>
        [Fact]
        public void MediaSessionSetLocalDescription_TakesTheCreatedSdp_EvenWithAdditions()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var pc = CreatePeerConnection();

            var offer = pc.CreateOffer(null);
            var created = offer.ToString();

            Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, pc.SetLocalDescription(SdpType.offer, SDP.ParseSDPDescription(created + "a=x-other:1\r\n")));
            Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, pc.SetLocalDescription(SdpType.answer, offer));
            Assert.Equal(RTCSignalingState.stable, pc.signalingState);
            Assert.Null(pc.localDescription);

            offer.Media[0].ExtraMediaAttributes.Add("a=x-added:1");
            Assert.Equal(SetDescriptionResultEnum.OK, pc.SetLocalDescription(SdpType.offer, offer));
            Assert.Equal(RTCSignalingState.have_local_offer, pc.signalingState);
            Assert.DoesNotContain("x-added", pc.localDescription.sdp.ToString());
        }

        /// <summary>
        /// The SIP hooks: early media as a provisional answer, a final response without SDP taking it as the
        /// answer, and a failed re-INVITE withdrawing our offer (RFC 3261 section 14.1).
        /// </summary>
        [Fact]
        public async Task SipProvisionalAnswerAndRollback()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var offerer = CreatePeerConnection();
            using var answerer = CreatePeerConnection();

            var offer = offerer.CreateAndSetOffer();
            answerer.SetRemoteDescription(SdpType.offer, offer);
            var answer = answerer.CreateAndSetAnswer();

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteProvisionalAnswer(answer));
            Assert.Equal(RTCSignalingState.have_remote_pranswer, offerer.signalingState);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.ConfirmProvisionalAnswer());
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
            Assert.Equal(RTCSdpType.answer, offerer.currentRemoteDescription?.type);

            // Nothing to confirm in stable.
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.ConfirmProvisionalAnswer());

            var current = offerer.currentLocalDescription;
            offerer.CreateAndSetOffer();
            Assert.Equal(RTCSignalingState.have_local_offer, offerer.signalingState);
            offerer.RollbackLocalOffer();
            Assert.Equal(RTCSignalingState.stable, offerer.signalingState);
            Assert.Same(current, offerer.localDescription);

            await Task.CompletedTask;
        }
    }
}
