//-----------------------------------------------------------------------------
// Filename: TurnClientUnitTest.cs
//
// Description: Unit tests for TurnClient, the TURN client for calls without ICE, against
// SIPSorcery's own TURN server.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 29 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

// TurnServer is marked experimental as it isn't hardened for production use. It's the test's TURN server.
#pragma warning disable SIPSORCERY001

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class TurnClientUnitTest
    {
        private const string USERNAME = "user";
        private const string PASSWORD = "password";
        private const int PORT_BIND_ATTEMPTS = 10;

        /// <summary>The client refreshes 10 s before the allocation runs out, so 1 s after it's made.</summary>
        private const int ALLOCATION_LIFETIME_SECONDS = 11;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public TurnClientUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Each of the client's three requests, the Allocate, the CreatePermission and the Refresh, is
        /// accepted by a server that wants credentials.
        /// </summary>
        [Fact]
        public async Task AllocatesPermitsAndRefreshesWithCredentials()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            var rtpChannel = new RTPChannel(false, null);
            rtpChannel.Start();

            try
            {
                var client = new TurnClient($"turn:127.0.0.1:{port};{USERNAME};{PASSWORD}");
                var sent = new ConcurrentQueue<STUNMessageTypesEnum>();
                var received = new ConcurrentQueue<STUNMessageTypesEnum>();
                client.OnStunMessageSent += (message, to, relayed) => sent.Enqueue(message.Header.MessageType);
                rtpChannel.OnStunMessageReceived += (message, from, relayed) => received.Enqueue(message.Header.MessageType);
                client.SetRtpChannel(rtpChannel);

                var relay = await client.GetRelayEndPoint();
                var allocation = Assert.Single(server.Allocations).Value;
                Assert.Equal(allocation.RelayEndPoint.Port, relay.Port);

                Assert.Equal(SocketError.Success, client.CreatePermission(new IPEndPoint(IPAddress.Loopback, 9)));
                await WaitFor(() => allocation.Permissions.ContainsKey("127.0.0.1"), "a permission for the peer");

                await WaitFor(() => received.Contains(STUNMessageTypesEnum.RefreshSuccessResponse), "the allocation refreshed");
                Assert.Contains(STUNMessageTypesEnum.Allocate, sent);
                Assert.Contains(STUNMessageTypesEnum.CreatePermission, sent);
                Assert.Contains(STUNMessageTypesEnum.Refresh, sent);
            }
            finally
            {
                rtpChannel.Close("test complete");
            }
        }

        private static TurnServer StartTurnServer(out int port)
        {
            for (int attempt = 1; ; attempt++)
            {
                using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    port = ((IPEndPoint)probe.LocalEndPoint).Port;
                }

                var server = new TurnServer(new TurnServerConfig
                {
                    ListenAddress = IPAddress.Loopback,
                    RelayAddress = IPAddress.Loopback,
                    Port = port,
                    EnableTcp = false,
                    EnableUdp = true,
                    Username = USERNAME,
                    Password = PASSWORD,
                    DefaultLifetimeSeconds = ALLOCATION_LIFETIME_SECONDS,
                });

                try
                {
                    server.Start();
                    return server;
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    // The port went between the probe closing and the server binding it.
                    server.Dispose();
                }
            }
        }

        private static async Task WaitFor(Func<bool> condition, string what)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"Not {what} within 10 s.");
                await Task.Delay(50);
            }
        }
    }
}
