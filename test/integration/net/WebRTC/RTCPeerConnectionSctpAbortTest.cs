//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionSctpAbortTest.cs
//
// Description: Checks that an SCTP ABORT between two peer connections ends the
// association at both ends and closes their SCTP transports and data channels
// (RFC 9260 section 9.1, W3C WebRTC sections 6.1.2 and 6.2.5).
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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SIPSorcery.Net.IntegrationTests
{
    public class RTCPeerConnectionSctpAbortTest
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        private readonly ILogger logger;

        public RTCPeerConnectionSctpAbortTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Bob aborts the SCTP association. Alice's SCTP transport closes, and her data channel gets an error event
        /// with the "sctp-failure" detail and the abort reason, then one close event. Bob's own transport and data
        /// channel close too, without an error. A received ABORT used to change nothing, and both channels stayed
        /// open.
        /// </summary>
        [Fact]
        public async Task AbortFromTheRemotePartyClosesTheDataChannelsWithAnError()
        {
            var alice = new RTCPeerConnection();
            var bob = new RTCPeerConnection();

            try
            {
                var aliceDc = await alice.createDataChannel("dc1");
                var aliceOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                aliceDc.onopen += () => aliceOpened.TrySetResult(true);
                var bobDcTask = new TaskCompletionSource<RTCDataChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
                bob.ondatachannel += dc => bobDcTask.TrySetResult(dc);

                await NegotiateAsync(alice, bob);
                await WithTimeout(Task.WhenAll(aliceOpened.Task, bobDcTask.Task), "the data channel to open", alice, bob);
                var bobDc = await bobDcTask.Task;

                string aliceError = null;
                int aliceCloses = 0;
                var aliceClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                aliceDc.onerror += error => aliceError = error;
                aliceDc.onclose += () =>
                {
                    Interlocked.Increment(ref aliceCloses);
                    aliceClosed.TrySetResult(true);
                };

                string bobError = null;
                var bobClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bobDc.onerror += error => bobError = error;
                bobDc.onclose += () => bobClosed.TrySetResult(true);

                bob.sctp.RTCSctpAssociation.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });

                await WithTimeout(Task.WhenAll(aliceClosed.Task, bobClosed.Task), "the data channels to close", alice, bob);

                Assert.Equal(RTCDataChannelState.closed, aliceDc.readyState);
                Assert.StartsWith("sctp-failure", aliceError);
                Assert.Contains("Test over.", aliceError);
                Assert.Equal(RTCSctpTransportState.Closed, alice.sctp.state);
                Assert.True(alice.sctp.IsClosed);
                Assert.Equal(SctpAssociationState.Closed, alice.sctp.RTCSctpAssociation.State);

                Assert.Equal(RTCDataChannelState.closed, bobDc.readyState);
                Assert.Null(bobError);
                Assert.Equal(RTCSctpTransportState.Closed, bob.sctp.state);

                // Closing the channel, or the peer connection, raises no second close event.
                aliceDc.close();
                alice.close();
                Assert.Equal(1, aliceCloses);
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

        private static async Task WithTimeout(Task task, string description, RTCPeerConnection alice, RTCPeerConnection bob)
        {
            var completed = await Task.WhenAny(task, Task.Delay(Timeout));
            Assert.True(completed == task, $"Timed out waiting for {description}. Alice: {States(alice)}. Bob: {States(bob)}.");
            await task;
        }

        private static string States(RTCPeerConnection pc) =>
            $"connection {pc.connectionState}, ICE {pc.iceConnectionState}, DTLS {pc.dtlsState}, SCTP {pc.sctp.state}, association {pc.sctp.RTCSctpAssociation.State}";
    }
}
