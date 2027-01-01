//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionIceRestartUnitTest.cs
//
// Description: Tests that a remote offer with new ICE credentials restarts ICE
// and gets an answer with new credentials of its own (RFC 9429 Section 5.10,
// RFC 8445 Section 9, issue #1789 C13), that candidates from before a restart
// are ignored, and that the ICE roles are kept through later negotiations.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 09 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionIceRestartUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionIceRestartUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// An offer with new ICE credentials is the remote peer restarting ICE. The answer to it
        /// carries new credentials too, and is accepted by the peer that restarted.
        /// </summary>
        [Fact]
        public async Task RemoteOfferWithNewCredentialsGetsAnAnswerWithNewCredentials()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var alice = NewPeer();
            var bob = NewPeer();
            try
            {
                var (offer, answer) = await NegotiateAsync(alice, bob);

                alice.restartIce();
                var restartOffer = alice.createOffer();
                await alice.setLocalDescription(restartOffer);
                Assert.NotEqual(Credentials(offer), Credentials(restartOffer));

                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(restartOffer));
                var restartAnswer = bob.createAnswer();
                await bob.setLocalDescription(restartAnswer);

                var (user, password) = Credentials(restartAnswer);
                Assert.NotEqual(Credentials(answer).user, user);
                Assert.NotEqual(Credentials(answer).password, password);
                Assert.Equal(user, IceChannel(bob).LocalIceUser);
                Assert.Equal(Credentials(restartOffer).user, IceChannel(bob).RemoteIceUser);

                Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(restartAnswer));
                Assert.Equal(user, IceChannel(alice).RemoteIceUser);
                Assert.Equal(Credentials(restartOffer).user, IceChannel(alice).LocalIceUser);
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        /// <summary>
        /// A renegotiation that keeps the ICE credentials is not a restart: the answer keeps its
        /// credentials as well.
        /// </summary>
        [Fact]
        public async Task RemoteOfferWithTheSameCredentialsKeepsThem()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var alice = NewPeer();
            var bob = NewPeer();
            try
            {
                var (offer, answer) = await NegotiateAsync(alice, bob);

                var reoffer = alice.createOffer();
                await alice.setLocalDescription(reoffer);
                Assert.Equal(Credentials(offer), Credentials(reoffer));

                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(reoffer));
                Assert.Equal(Credentials(answer), Credentials(bob.createAnswer()));
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        /// <summary>
        /// A candidate the remote peer gathered before an ICE restart, arriving after it, is
        /// ignored. One for the current credentials is added, and so is one with a username
        /// fragment not seen yet, which may be for a remote description still on its way.
        /// </summary>
        [Fact]
        public async Task CandidateFromBeforeARestartIsIgnored()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var alice = NewPeer();
            var bob = NewPeer();
            try
            {
                var (offer, _) = await NegotiateAsync(alice, bob);

                // Trickled: with its candidates the offer would say end-of-candidates, after which
                // trickled ones are ignored anyway.
                alice.restartIce();
                var restartOffer = alice.createOffer(new RTCOfferOptions { X_ExcludeIceCandidates = true });
                await alice.setLocalDescription(restartOffer);
                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(restartOffer));

                bob.addIceCandidate(Candidate("192.0.2.10", Credentials(offer).user));
                bob.addIceCandidate(Candidate("192.0.2.11", Credentials(restartOffer).user));
                bob.addIceCandidate(Candidate("192.0.2.12", "next"));

                var remoteAddresses = IceChannel(bob)._remoteCandidates.GetAll().Select(x => x.address).ToList();
                Assert.DoesNotContain("192.0.2.10", remoteAddresses);
                Assert.Contains("192.0.2.11", remoteAddresses);
                Assert.Contains("192.0.2.12", remoteAddresses);
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        /// <summary>
        /// The ICE roles come from the first offer/answer exchange and are kept (RFC 8445 Sections
        /// 6.1.1 and 9). The answerer used to become controlling when it later made an offer of its
        /// own, leaving both ends controlling.
        /// </summary>
        [Fact]
        public async Task IceRolesAreKeptWhenTheAnswererMakesAnOffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var alice = NewPeer();
            var bob = NewPeer();
            try
            {
                await NegotiateAsync(alice, bob);
                Assert.True(IceChannel(alice).IsController);
                Assert.False(IceChannel(bob).IsController);

                bob.restartIce();
                await NegotiateAsync(bob, alice);

                Assert.True(IceChannel(alice).IsController);
                Assert.False(IceChannel(bob).IsController);
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        private static RTCPeerConnection NewPeer()
        {
            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));
            return pc;
        }

        private static async Task<(RTCSessionDescriptionInit offer, RTCSessionDescriptionInit answer)> NegotiateAsync(RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            return (offer, answer);
        }

        private static (string user, string password) Credentials(RTCSessionDescriptionInit description)
        {
            var sdp = SDP.ParseSDPDescription(description.sdp);
            return (sdp.IceUfrag ?? sdp.Media.First().IceUfrag, sdp.IcePwd ?? sdp.Media.First().IcePwd);
        }

        private static RTCIceCandidateInit Candidate(string address, string usernameFragment) =>
            new RTCIceCandidateInit
            {
                candidate = $"candidate:1 1 udp 2130706431 {address} 40000 typ host",
                sdpMid = "0",
                sdpMLineIndex = 0,
                usernameFragment = usernameFragment
            };

        private static RtpIceChannel IceChannel(RTCPeerConnection pc) =>
            (RtpIceChannel)typeof(RTCPeerConnection)
                .GetField("_rtpIceChannel", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(pc);
    }
}
