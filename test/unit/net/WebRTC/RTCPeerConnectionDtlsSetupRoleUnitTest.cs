//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionDtlsSetupRoleUnitTest.cs
//
// Description: Tests for the DTLS setup role ("a=setup") in offers and answers.
// An offer made once the DTLS transport is in place is actpass (RFC 8842
// Section 5.5), and the answer to it keeps the DTLS roles, whichever end makes
// the offer (issue #1789 C12).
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

using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionDtlsSetupRoleUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionDtlsSetupRoleUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The initial offerer is the DTLS server once a browser-shaped answerer takes the client
        /// role. Its re-offer is actpass, on the data channel m-line too, and the answer keeps the
        /// roles.
        /// </summary>
        [Fact]
        public async Task ReofferFromTheInitialOffererIsActpass()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            await alice.createDataChannel("dc");

            var offer = await NegotiateAsync(alice, bob);
            AssertSetup(offer, IceRolesEnum.actpass);
            AssertDtlsRoles(client: bob, server: alice);

            var reoffer = alice.createOffer();
            AssertSetup(reoffer, IceRolesEnum.actpass);
            Assert.Equal(2, Sdp(reoffer).Media.Count);

            await alice.setLocalDescription(reoffer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(reoffer));
            var reanswer = bob.createAnswer();
            AssertSetup(reanswer, IceRolesEnum.active);
            await bob.setLocalDescription(reanswer);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(reanswer));

            AssertDtlsRoles(client: bob, server: alice);
        }

        /// <summary>
        /// The initial answerer is the DTLS client. Its re-offer is actpass, and the answer from the
        /// initial offerer, the DTLS server, is passive. It used to be active, reversing the roles,
        /// which a browser refuses once its DTLS association is up.
        /// </summary>
        [Fact]
        public async Task ReofferFromTheInitialAnswererKeepsTheRoles()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();

            await NegotiateAsync(alice, bob);
            AssertDtlsRoles(client: bob, server: alice);

            var reoffer = bob.createOffer();
            AssertSetup(reoffer, IceRolesEnum.actpass);

            await bob.setLocalDescription(reoffer);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(reoffer));
            var reanswer = alice.createAnswer();
            AssertSetup(reanswer, IceRolesEnum.passive);
            await alice.setLocalDescription(reanswer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(reanswer));

            AssertDtlsRoles(client: bob, server: alice);
        }

        /// <summary>
        /// An initial offer of setup:active, here from an application that set the role, gets a
        /// passive answer. A remote offer used to make this end active whatever its role, so both
        /// ends were DTLS clients.
        /// </summary>
        [Fact]
        public async Task OfferOfActiveGetsAPassiveAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();
            alice.IceRole = IceRolesEnum.active;

            var offer = alice.createOffer();
            AssertSetup(offer, IceRolesEnum.active);

            await alice.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            AssertSetup(answer, IceRolesEnum.passive);
            await bob.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

            AssertDtlsRoles(client: alice, server: bob);

            // Later offers are actpass, whatever role the application set.
            AssertSetup(alice.createOffer(), IceRolesEnum.actpass);
        }

        /// <summary>
        /// An answer whose setup role would reverse the DTLS roles of the association in place is
        /// accepted, but the roles are kept: a new association isn't supported.
        /// </summary>
        [Fact]
        public async Task AnswerReversingTheRolesKeepsThem()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var alice = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().Build();

            await NegotiateAsync(alice, bob);

            var reoffer = alice.createOffer();
            await alice.setLocalDescription(reoffer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(reoffer));
            var reanswer = bob.createAnswer();
            Assert.Contains("a=setup:active", reanswer.sdp);
            reanswer.sdp = reanswer.sdp.Replace("a=setup:active", "a=setup:passive");

            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(reanswer));

            AssertDtlsRoles(client: bob, server: alice);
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

        private static SDP Sdp(RTCSessionDescriptionInit description) => SDP.ParseSDPDescription(description.sdp);

        private static void AssertSetup(RTCSessionDescriptionInit description, IceRolesEnum expected)
        {
            var media = Sdp(description).Media;
            Assert.NotEmpty(media);
            Assert.All(media, m => Assert.Equal(expected, m.IceRole));
        }

        private static void AssertDtlsRoles(RTCPeerConnection client, RTCPeerConnection server)
        {
            Assert.Equal(IceRolesEnum.active, client.IceRole);
            Assert.True(GetDtlsHandle(client).IsClient);
            Assert.Equal(IceRolesEnum.passive, server.IceRole);
            Assert.False(GetDtlsHandle(server).IsClient);
        }

        private static DtlsSrtpTransport GetDtlsHandle(RTCPeerConnection pc)
        {
            var handle = typeof(RTCPeerConnection)
                .GetField("_dtlsHandle", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(pc) as DtlsSrtpTransport;
            Assert.NotNull(handle);
            return handle;
        }
    }
}
