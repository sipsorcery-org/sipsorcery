//-----------------------------------------------------------------------------
// Filename: TurnCredentialRejectionTest.cs
//
// Description: Integration tests for a TURN server that refuses the client's
// credentials (a wrong or expired password). ICE gathering, and so createOffer
// waiting for it, and the plain RTP TurnClient must give up after a few rejected
// Allocates instead of retrying them forever.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Wexford, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

#pragma warning disable SIPSORCERY001

namespace SIPSorcery.Net.IntegrationTests
{
    [Trait("Category", "integration")]
    public class TurnCredentialRejectionTest
    {
        private const string USERNAME = "user";
        private const string PASSWORD = "password";
        private const string WRONG_PASSWORD = "wrong";

        // Far longer than the tests allow, so a pass shows gathering ended on the rejections and
        // not on the gather timeout.
        private const int GATHER_TIMEOUT_MS = 60000;
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(15);

        private readonly ILogger logger;

        public TurnCredentialRejectionTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// createOffer waiting for ICE gathering must return when the only TURN server refuses the
        /// credentials, both with the relay only policy (no candidates at all) and with the all policy
        /// (host candidates gathered, the relay never).
        /// </summary>
        [Theory]
        [InlineData(RTCIceTransportPolicy.relay)]
        [InlineData(RTCIceTransportPolicy.all)]
        public async Task OfferCompletesWhenTurnRefusesCredentials(RTCIceTransportPolicy policy)
        {
            logger.LogDebug("--> {MethodName} {Policy}", TestHelper.GetCurrentMethodName(), policy);

            using var turn = StartTurnServer(out int turnPort);

            var pc = new RTCPeerConnection(new RTCConfiguration
            {
                iceServers = new List<RTCIceServer>
                {
                    new RTCIceServer { urls = $"turn:127.0.0.1:{turnPort}", username = USERNAME, credential = WRONG_PASSWORD }
                },
                iceTransportPolicy = policy,
                X_GatherTimeoutMs = GATHER_TIMEOUT_MS
            });

            try
            {
                await pc.createDataChannel("dc");

                var stopwatch = Stopwatch.StartNew();
                var offerTask = Task.Run(() => pc.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true }));
                var completed = await Task.WhenAny(offerTask, Task.Delay(MaxWait));

                Assert.True(completed == offerTask, $"createOffer was still waiting for ICE gathering after {MaxWait.TotalSeconds}s.");

                var offer = await offerTask;
                logger.LogDebug("createOffer returned after {ElapsedMs}ms.", stopwatch.ElapsedMilliseconds);

                Assert.Equal(RTCIceGatheringState.complete, pc.iceGatheringState);
                Assert.DoesNotContain("typ relay", offer.sdp);
            }
            finally
            {
                pc.Close("test complete");
            }
        }

        /// <summary>
        /// The plain RTP TurnClient (MediaStream.UseTurn) must stop sending Allocates once the server
        /// has refused the credentials, and GetRelayEndPoint must return then, not at its timeout.
        /// </summary>
        [Fact]
        public async Task TurnClientStopsAllocatingWhenCredentialsAreRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var turn = StartTurnServer(out int turnPort);

            var rtpChannel = new RTPChannel(false, null);
            rtpChannel.Start();

            try
            {
                var turnClient = new TurnClient($"turn:127.0.0.1:{turnPort};{USERNAME};{WRONG_PASSWORD}");

                int requestsSent = 0;
                turnClient.OnStunMessageSent += (message, endPoint, viaRelay) => Interlocked.Increment(ref requestsSent);
                turnClient.SetRtpChannel(rtpChannel);

                var stopwatch = Stopwatch.StartNew();
                var relayEndPoint = await turnClient.GetRelayEndPoint(10000);

                Assert.Null(relayEndPoint);
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                    $"GetRelayEndPoint took {stopwatch.ElapsedMilliseconds}ms: it waited for its timeout instead of giving up on the refusals.");

                int sentWhenGivenUp = Volatile.Read(ref requestsSent);
                await Task.Delay(1500);

                Assert.Equal(sentWhenGivenUp, Volatile.Read(ref requestsSent));
                Assert.True(sentWhenGivenUp <= IceServer.MAX_ERRORS + 2, $"{sentWhenGivenUp} Allocate requests were sent.");
            }
            finally
            {
                rtpChannel.Close("test complete");
            }
        }

        private static TurnServer StartTurnServer(out int port)
        {
            port = GetFreeUdpPort();

            var turn = new TurnServer(new TurnServerConfig
            {
                ListenAddress = IPAddress.Loopback,
                RelayAddress = IPAddress.Loopback,
                Port = port,
                EnableTcp = false,
                Username = USERNAME,
                Password = PASSWORD,
                Realm = "rejection-test"
            });

            turn.Start();
            return turn;
        }

        private static int GetFreeUdpPort()
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)probe.Client.LocalEndPoint).Port;
        }
    }
}
