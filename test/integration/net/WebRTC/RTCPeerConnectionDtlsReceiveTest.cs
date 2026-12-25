//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionDtlsReceiveTest.cs
//
// Description: Checks that a peer connection keeps reading its DTLS transport
// when there's no SCTP association on it, whether SCTP ended or never started.
// Datagrams must not build up, and the remote party's alerts must still be
// noticed.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 25 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Tls;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.IntegrationTests
{
    public class RTCPeerConnectionDtlsReceiveTest
    {
        private const BindingFlags ANY_INSTANCE = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        private readonly ILogger logger;

        public RTCPeerConnectionDtlsReceiveTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Bob connects to Alice and then leaves her with no SCTP association, or never lets her start one. What he
        /// sends over DTLS after that doesn't stay in Alice's receive queue, and his close_notify closes her peer
        /// connection. Nothing used to read the queue: it grew without a limit and the close_notify stayed in it.
        /// </summary>
        [Theory]
        [InlineData("abort")]
        [InlineData("shutdown")]
        [InlineData("zero sctp-port")]
        [InlineData("declined data channel")]
        [InlineData("abort, close handler throws")]
        public async Task DtlsIsStillReadWithoutAnSctpAssociation(string sctpEnd)
        {
            var alice = new RTCPeerConnection();
            var bob = new RTCPeerConnection();

            try
            {
                if (sctpEnd.EndsWith("throws"))
                {
                    alice.ondatachannel += dc => dc.onclose += () => throw new InvalidOperationException("Test close handler.");
                }

                await ConnectAsync(alice, bob, sdp =>
                    sctpEnd == "zero sctp-port" ? sdp.Replace("a=sctp-port:5000", "a=sctp-port:0") :
                    sctpEnd == "declined data channel" ? DeclineDataChannel(sdp) : sdp);

                if (sctpEnd.StartsWith("abort"))
                {
                    await WaitForAsync(() => alice.DataChannels.Any(), "Alice's data channel");
                    bob.sctp.RTCSctpAssociation.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });
                }
                else if (sctpEnd == "shutdown")
                {
                    await WaitForAsync(() => alice.DataChannels.Any(), "Alice's data channel");
                    bob.sctp.RTCSctpAssociation.Shutdown();
                }

                await WaitForAsync(() => alice.sctp.state == RTCSctpTransportState.Closed, "Alice's SCTP transport to close");

                // Genuine DTLS records, sent over the peer connection.
                var aliceDtls = DtlsHandle(alice);
                var bobDtls = DtlsHandle(bob);
                for (int i = 0; i < 500; i++)
                {
                    bobDtls.Transport.Send(new byte[1000], 0, 1000);
                }
                await WaitForAsync(() => aliceDtls.QueuedDatagrams == 0, "Alice's DTLS receive queue to empty");
                Assert.Equal(RTCPeerConnectionState.connected, alice.connectionState);

                bobDtls.Close();

                await WaitForAsync(() => alice.connectionState == RTCPeerConnectionState.closed, "Alice to close on the close_notify");
                Assert.Equal(RTCDtlsTransportState.closed, alice.dtlsState);
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        /// <summary>
        /// A fatal alert ends the DTLS connection, so Alice's DTLS transport fails and her peer connection closes. It
        /// used to stay connected with nothing reading the DTLS transport.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AFatalAlertClosesThePeerConnection(bool isDataChannelDeclined)
        {
            var alice = new RTCPeerConnection();
            var bob = new RTCPeerConnection();

            try
            {
                await ConnectAsync(alice, bob, sdp => isDataChannelDeclined ? DeclineDataChannel(sdp) : sdp);

                // BouncyCastle has no public way to send a fatal alert once connected.
                var recordLayer = typeof(DtlsTransport).GetField("m_recordLayer", ANY_INSTANCE).GetValue(DtlsHandle(bob).Transport);
                recordLayer.GetType().GetMethod("Fail", ANY_INSTANCE, null, new[] { typeof(short) }, null)
                    .Invoke(recordLayer, new object[] { AlertDescription.internal_error });

                await WaitForAsync(() => alice.connectionState == RTCPeerConnectionState.closed, "Alice to close on the fatal alert");
                Assert.Equal(RTCDtlsTransportState.failed, alice.dtlsState);
                Assert.Contains("internal_error", alice.DtlsTransportInfo.LastAlert);
                Assert.True(alice.IsClosed);
            }
            finally
            {
                bob.close();
                alice.close();
            }
        }

        /// <summary>
        /// Bob offers audio and a data channel to Alice, and both connect.
        /// </summary>
        /// <param name="changeOffer">Applied to the SDP Alice gets.</param>
        private static async Task ConnectAsync(RTCPeerConnection alice, RTCPeerConnection bob, Func<string, string> changeOffer)
        {
            foreach (var pc in new[] { alice, bob })
            {
                pc.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU)));
            }
            await bob.createDataChannel("dc1");

            var offer = bob.createOffer();
            await bob.setLocalDescription(offer);
            var changed = changeOffer(offer.sdp);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = changed }));
            var answer = alice.createAnswer();
            await alice.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(answer));

            await WaitForAsync(() => alice.connectionState == RTCPeerConnectionState.connected &&
                bob.connectionState == RTCPeerConnectionState.connected, "both to connect");
        }

        private static string DeclineDataChannel(string sdp)
        {
            var declined = Regex.Replace(sdp, @"m=application \d+", "m=application 0");
            declined = Regex.Replace(declined, @"(a=group:BUNDLE \S+) \S+", "$1");
            Assert.NotEqual(sdp, declined);
            return declined;
        }

        private static DtlsSrtpTransport DtlsHandle(RTCPeerConnection pc) =>
            (DtlsSrtpTransport)typeof(RTCPeerConnection).GetField("_dtlsHandle", ANY_INSTANCE).GetValue(pc);

        private static async Task WaitForAsync(Func<bool> condition, string description)
        {
            var deadline = DateTime.UtcNow.Add(Timeout);
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {description}.");
                await Task.Delay(20);
            }
        }
    }
}
