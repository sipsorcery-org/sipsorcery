//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionSctpPortTest.cs
//
// Description: Checks an SDP "sctp-port" attribute of zero between two peer
// connections (RFC 8841 Sections 9.3, 10.3 and 10.4, issue #1789 C10). No SCTP
// association is established while it is zero, renegotiating a non-zero port
// establishes one, and an answer with zero closes one that is up.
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

using System;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SIPSorcery.Net.IntegrationTests
{
    public class RTCPeerConnectionSctpPortTest
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        private readonly ILogger logger;

        public RTCPeerConnectionSctpPortTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// An offer with an SCTP port of zero is answered with zero, and neither end starts SCTP
        /// once connected, so the data channel stays closed. Renegotiating with the default port
        /// then opens it.
        /// </summary>
        [Fact]
        public async Task ZeroSctpPortKeepsTheDataChannelClosedUntilRenegotiated()
        {
            var alice = new RTCPeerConnection();
            var bob = new RTCPeerConnection();

            try
            {
                var connected = Task.WhenAll(ConnectedAsync(alice), ConnectedAsync(bob));
                var dc = await alice.createDataChannel("dc1");
                var aliceOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                dc.onopen += () => aliceOpened.TrySetResult(true);
                var bobOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bob.ondatachannel += _ => bobOpened.TrySetResult(true);

                // Alice sets the offer she created: SDP can't be changed between createOffer and
                // setLocalDescription (W3C WebRTC section 4.4.2). Bob gets it with port zero.
                var created = alice.createOffer();
                Assert.Equal(SetDescriptionResultEnum.OK, await alice.setLocalDescription(created));
                var offer = WithSctpPort(created, 0);
                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
                var answer = bob.createAnswer();
                Assert.Contains("a=sctp-port:0", answer.sdp);
                await bob.setLocalDescription(answer);
                Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

                await WithTimeout(connected);

                // Time for an association to come up if it were going to.
                await Task.Delay(1000);
                Assert.False(aliceOpened.Task.IsCompleted);
                Assert.False(bobOpened.Task.IsCompleted);
                Assert.False(alice.sctp.IsStarted);
                Assert.False(bob.sctp.IsStarted);

                await NegotiateAsync(alice, bob);

                await WithTimeout(Task.WhenAll(aliceOpened.Task, bobOpened.Task));
                Assert.True(dc.IsOpened);
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        /// <summary>
        /// An answer with an SCTP port of zero to a later offer closes the SCTP association that is
        /// up, and its data channel (RFC 8841 Section 10.4).
        /// </summary>
        [Fact]
        public async Task AnswerWithAZeroSctpPortClosesTheAssociation()
        {
            var alice = new RTCPeerConnection();
            var bob = new RTCPeerConnection();

            try
            {
                var dc = await alice.createDataChannel("dc1");
                var aliceOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                dc.onopen += () => aliceOpened.TrySetResult(true);
                var aliceClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                dc.onclose += () => aliceClosed.TrySetResult(true);

                await NegotiateAsync(alice, bob);
                await WithTimeout(aliceOpened.Task);
                Assert.False(alice.sctp.IsClosed);

                var offer = alice.createOffer();
                await alice.setLocalDescription(offer);
                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
                // Bob sets the answer he created; Alice gets it with port zero.
                var created = bob.createAnswer();
                Assert.Equal(SetDescriptionResultEnum.OK, await bob.setLocalDescription(created));
                var answer = WithSctpPort(created, 0);
                Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

                Assert.True(aliceClosed.Task.IsCompleted);
                Assert.Equal(RTCDataChannelState.closed, dc.readyState);
                Assert.True(alice.sctp.IsClosed);
            }
            finally
            {
                bob.close();
                alice.close();
            }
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
        /// A description with the data channel m= section's SCTP port set.
        /// </summary>
        private static RTCSessionDescriptionInit WithSctpPort(RTCSessionDescriptionInit init, int port)
        {
            Assert.Contains("a=sctp-port:5000", init.sdp);
            return new RTCSessionDescriptionInit { type = init.type, sdp = init.sdp.Replace("a=sctp-port:5000", $"a=sctp-port:{port}") };
        }
    }
}
