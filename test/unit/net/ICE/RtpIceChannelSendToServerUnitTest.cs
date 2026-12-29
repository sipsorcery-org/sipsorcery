//-----------------------------------------------------------------------------
// Filename: RtpIceChannelSendToServerUnitTest.cs
//
// Description: Unit tests for the one method that sends the ICE channel's requests to
// STUN and TURN servers.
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
using System.Collections.Generic;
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
    public class RtpIceChannelSendToServerUnitTest
    {
        private const string USERNAME = "user";
        private const string PASSWORD = "password";
        private const string PEER_USER = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";
        private const int PORT_BIND_ATTEMPTS = 10;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelSendToServerUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A subclass that overrides SendOverTCP is given every request to a TURN server reached over TCP,
        /// the ChannelBind included, which used to go round it. Relayed data still doesn't go through it.
        /// </summary>
        [Fact]
        public async Task EveryRequestOverTcpGoesThroughSendOverTCP()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var server = StartTurnServer(out int port);
            var channel = new RecordingChannel($"turn:127.0.0.1:{port}?transport=tcp");

            try
            {
                using var peer = new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD);
                channel.IsController = true;
                channel.SetRemoteCredentials(PEER_USER, PEER_PASSWORD);
                channel.StartGathering();
                channel.AddRemoteCandidate(peer.Candidate());

                await WaitFor(() => server.Allocations.Values.Any(x => x.ChannelBindings.Count == 1), "a channel bound to the peer");

                var types = channel.Sent.Select(x => STUNMessage.ParseSTUNMessage(x, x.Length)?.Header.MessageType).Distinct().ToList();
                Assert.Contains(STUNMessageTypesEnum.Allocate, types);
                Assert.Contains(STUNMessageTypesEnum.CreatePermission, types);
                Assert.Contains(STUNMessageTypesEnum.ChannelBind, types);
                Assert.Equal(3, types.Count);
            }
            finally
            {
                channel.Close("test complete");
            }
        }

        private static TurnServer StartTurnServer(out int port)
        {
            for (int attempt = 1; ; attempt++)
            {
                using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    port = ((IPEndPoint)probe.LocalEndPoint).Port;
                }

                var server = new TurnServer(new TurnServerConfig
                {
                    ListenAddress = IPAddress.Loopback,
                    RelayAddress = IPAddress.Loopback,
                    Port = port,
                    EnableTcp = true,
                    EnableUdp = false,
                    Username = USERNAME,
                    Password = PASSWORD,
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

        private sealed class RecordingChannel : RtpIceChannel
        {
            public ConcurrentQueue<byte[]> Sent { get; } = new ConcurrentQueue<byte[]>();

            public RecordingChannel(string turnUrl) :
                base(IPAddress.Loopback, RTCIceComponent.rtp,
                    new List<RTCIceServer> { new RTCIceServer { urls = turnUrl, username = USERNAME, credential = PASSWORD } },
                    RTCIceTransportPolicy.relay)
            { }

            // Every request goes through the overload that takes the buffer's owner. The bytes are copied, as the
            // buffer goes back to the pool once they've been sent.
            protected override SocketError SendOverTCP(IceServer iceServer, ReadOnlyMemory<byte> buffer, IDisposable memoryOwner)
            {
                Sent.Enqueue(buffer.ToArray());
                return base.SendOverTCP(iceServer, buffer, memoryOwner);
            }
        }
    }
}
