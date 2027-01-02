//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionSctpPortUnitTest.cs
//
// Description: Tests for the SDP "sctp-port" attribute (RFC 8841, issue #1789
// C10). An offer with a port of zero is answered with zero, the SCTP transport
// isn't started while the remote port is zero, and a remote port that differs
// from the association's is applied, the default port included.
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
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionSctpPortUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionSctpPortUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The answer has an SCTP port of zero when the offer does (RFC 8841 Section 10.3), and the
        /// default port otherwise.
        /// </summary>
        [Theory]
        [InlineData(0, 0)]
        [InlineData(5000, 5000)]
        [InlineData(5001, 5000)]
        public async Task AnswerHasAZeroSctpPortWhenTheOfferDoes(int offerPort, int answerPort)
        {
            using var alice = await CreateWithDataChannelAsync();
            using var bob = new RTCPeerConnection();

            var offer = WithSctpPort(alice.createOffer(), offerPort);
            await alice.setLocalDescription(offer);

            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();

            Assert.Equal((ushort)answerPort, SctpPort(answer));
        }

        /// <summary>
        /// The data channel retransmission timeouts are the RFC 9260 values (3 seconds, not 1, for the initial one, as in
        /// RFC 4960) unless the configuration sets them.
        /// </summary>
        [Fact]
        public void ConfigurationSetsTheSctpRetransmissionTimeouts()
        {
            static (int, int, int) Timeouts(RTCPeerConnection pc)
            {
                var sender = pc.sctp.RTCSctpAssociation._dataSender;
                return (sender._rtoInitialMilliseconds, sender._rtoMinimumMilliseconds, sender._rtoMaximumMilliseconds);
            }

            using var standard = new RTCPeerConnection();
            using var realTime = new RTCPeerConnection(new RTCConfiguration
            {
                X_SctpRtoInitialMs = 1000,
                X_SctpRtoMinimumMs = 200,
                X_SctpRtoMaximumMs = 400
            });

            Assert.Equal((3000, 1000, 60000), Timeouts(standard));
            Assert.Equal((1000, 200, 400), Timeouts(realTime));
        }

        /// <summary>
        /// While the remote description has an SCTP port of zero, the SCTP transport isn't started
        /// when DTLS connects (RFC 8841 Sections 10.3 and 10.4).
        /// </summary>
        [Fact]
        public async Task TransportIsNotStartedWhileTheRemotePortIsZero()
        {
            using var alice = await CreateWithDataChannelAsync();
            using var bob = new RTCPeerConnection();

            var offer = WithSctpPort(alice.createOffer(), 0);
            await alice.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));

            await InitialiseSctpTransport(bob);

            Assert.False(bob.sctp.IsStarted);
            Assert.False(bob.sctp.IsClosed);
            Assert.True(IsSctpStartHeldBack(bob));
        }

        /// <summary>
        /// A remote SCTP port that differs from the association's is applied before the association
        /// starts, the default port of 5000 included.
        /// </summary>
        [Fact]
        public async Task RemoteSctpPortIsApplied()
        {
            using var alice = await CreateWithDataChannelAsync();
            using var bob = new RTCPeerConnection();

            var offer = WithSctpPort(alice.createOffer(), 5001);
            await alice.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            await bob.setLocalDescription(bob.createAnswer());

            Assert.Equal(5001, bob.sctp.RTCSctpAssociation.DestinationPort);

            var reoffer = WithSctpPort(alice.createOffer(), 5000);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(reoffer));

            Assert.Equal(5000, bob.sctp.RTCSctpAssociation.DestinationPort);
        }

        private static async Task<RTCPeerConnection> CreateWithDataChannelAsync()
        {
            var pc = new RTCPeerConnection();
            await pc.createDataChannel("dc");
            return pc;
        }

        /// <summary>
        /// A description with the data channel m= section's SCTP port set.
        /// </summary>
        private static RTCSessionDescriptionInit WithSctpPort(RTCSessionDescriptionInit init, int port)
        {
            Assert.Contains("a=sctp-port:5000", init.sdp);
            return new RTCSessionDescriptionInit { type = init.type, sdp = init.sdp.Replace("a=sctp-port:5000", $"a=sctp-port:{port}") };
        }

        private static ushort? SctpPort(RTCSessionDescriptionInit init) =>
            SDP.ParseSDPDescription(init.sdp).Media.Single(x => x.Media == SDPMediaTypesEnum.application).SctpPort;

        /// <summary>
        /// Runs what the peer connection does with the SCTP transport once DTLS connects.
        /// </summary>
        private static Task InitialiseSctpTransport(RTCPeerConnection pc)
        {
            var method = typeof(RTCPeerConnection).GetMethod("InitialiseSctpTransport", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(method);
            return (Task)method.Invoke(pc, null);
        }

        private static bool IsSctpStartHeldBack(RTCPeerConnection pc)
        {
            var field = typeof(RTCPeerConnection).GetField("_isSctpStartHeldBack", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            return (bool)field.GetValue(pc);
        }
    }
}
