//-----------------------------------------------------------------------------
// Filename: RtpIceChannelGatherAllServersUnitTest.cs
//
// Description: Tests for an RtpIceChannel gathering from every ICE server at once
// (RFC 8445 Section 5.1.1.2): with TURN servers reached over UDP and over TCP, a
// relay candidate is gathered from each, the UDP one with the higher priority,
// and the checks decide between them. When both work the UDP one is used, even
// if the TCP one answers first.
//
// The TURN server is SIPSorcery's own, on loopback, listening for UDP and TCP on
// the same port, as Cloudflare's does. The remote peer's socket is a FakeIcePeer.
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
using System.Collections.Generic;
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
    public class RtpIceChannelGatherAllServersUnitTest : IDisposable
    {
        private const string TURN_USERNAME = "user";
        private const string TURN_PASSWORD = "password";
        private const string PEER_USER = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";

        /// <summary>
        /// How many random ports a TURN server start is tried on, any of which may be taken for UDP or TCP.
        /// </summary>
        private const int PORT_BIND_ATTEMPTS = 20;

        private readonly Microsoft.Extensions.Logging.ILogger logger;
        private readonly List<IDisposable> _disposables = new List<IDisposable>();
        private readonly Random _random = new Random();

        public RtpIceChannelGatherAllServersUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        public void Dispose()
        {
            foreach (var disposable in Enumerable.Reverse(_disposables))
            {
                try { disposable.Dispose(); } catch { }
            }
        }

        /// <summary>
        /// A relay candidate is gathered from the TURN server over UDP and from the same server over TCP,
        /// and gathering completes. The UDP one has the higher priority. The server reflexive candidate
        /// comes from the UDP server alone: the TCP one's is the NAT's mapping for its connection. Before,
        /// one TURN server was used, whichever came first in a per-process hash order.
        /// </summary>
        [Fact]
        public async Task GathersARelayCandidateFromEveryTurnServer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer(enableUdp: true);
            var channel = NewChannel(port, RTCIceTransportPolicy.all, controlling: false);

            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");

            var udpRelay = RelayCandidate(channel, udp: true);
            var tcpRelay = RelayCandidate(channel, udp: false);

            Assert.NotNull(udpRelay);
            Assert.NotNull(tcpRelay);
            Assert.Equal(2, channel._relayChecklistCandidates.Length);
            Assert.True(udpRelay.priority > tcpRelay.priority, $"UDP relay priority {udpRelay.priority} is not above TCP relay priority {tcpRelay.priority}.");
            Assert.NotEqual(udpRelay.foundation, tcpRelay.foundation);
            Assert.Equal(2, server.Allocations.Count);

            var srflx = Assert.Single(channel.Candidates, x => x.type == RTCIceCandidateType.srflx);
            Assert.True(srflx.IceServer.IsUdp);
        }

        /// <summary>
        /// One TURN server doesn't answer (nothing listens for UDP), and the other's relay candidate is
        /// gathered all the same. Gathering completes once the silent one has timed out.
        /// </summary>
        [Fact]
        public async Task GatheringCompletesWhenOneServerDoesNotAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer(enableUdp: false);
            var channel = NewChannel(port, RTCIceTransportPolicy.all, controlling: false);

            await WaitFor(() => RelayCandidate(channel, udp: false) != null, "the TCP relay candidate gathered");
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");

            Assert.Null(RelayCandidate(channel, udp: true));
            Assert.Single(channel._relayChecklistCandidates);
            Assert.Single(server.Allocations);
        }

        /// <summary>
        /// Both relays work, and the remote peer answers the checks through the TCP one first, but the
        /// controlling agent holds its nomination for the UDP one, of higher priority, and connects on it.
        /// </summary>
        [Fact]
        public async Task ControllingAgentPrefersTheUdpRelayWhenBothWork()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer(enableUdp: true);
            var channel = NewChannel(port, RTCIceTransportPolicy.relay, controlling: true);
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");

            var udpRelay = RelayEndPoint(RelayCandidate(channel, udp: true));
            var tcpRelay = RelayEndPoint(RelayCandidate(channel, udp: false));

            var peer = Track(new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD));
            peer.AnswerDelay = (_, from) => from.Equals(udpRelay) ? 300 : 0;

            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => channel.IceConnectionState == RTCIceConnectionState.connected, "connected");

            Assert.True(channel.NominatedEntry.LocalCandidate.IceServer.IsUdp, "Connected on the TCP relay.");
            Assert.Contains(channel.GetChecklistSnapshot(), x => x.LocalCandidate.IceServer?.IsUdp == false && x.State == ChecklistEntryState.Succeeded);
            Assert.DoesNotContain(peer.Checks.Zip(peer.CheckSources, (check, from) => (check, from)),
                x => x.from.Equals(tcpRelay) && x.check.Attributes.Any(a => a.AttributeType == STUNAttributeTypesEnum.UseCandidate));
        }

        /// <summary>
        /// The relay over UDP was allocated but its checks go unanswered, and the controlling agent
        /// connects on the one over TCP once its hold for the UDP one is over.
        /// </summary>
        [Fact]
        public async Task ControllingAgentUsesTheTcpRelayWhenTheUdpOneGoesUnanswered()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer(enableUdp: true);
            var channel = NewChannel(port, RTCIceTransportPolicy.relay, controlling: true);
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");

            var udpRelay = RelayEndPoint(RelayCandidate(channel, udp: true));

            var peer = Track(new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD));
            peer.AnswerDelay = (_, from) => from.Equals(udpRelay) ? -1 : 0;

            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => channel.IceConnectionState == RTCIceConnectionState.connected, "connected",
                seconds: RtpIceChannel.RELAYED_NOMINATION_WAIT_MS / 1000 + 10);

            Assert.False(channel.NominatedEntry.LocalCandidate.IceServer.IsUdp, "Connected on the UDP relay.");
        }

        /// <summary>
        /// A check the remote peer sends through each relay is answered through the relay it came by, and
        /// counted on that relay's pair: the TURN servers over UDP and over TCP share an address and port,
        /// so it's the socket it came on that tells them apart.
        /// </summary>
        [Fact]
        public async Task RelayedCheckIsAnsweredThroughTheRelayItCameBy()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer(enableUdp: true);
            var channel = NewChannel(port, RTCIceTransportPolicy.relay, controlling: false);
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");

            var udpRelay = RelayEndPoint(RelayCandidate(channel, udp: true));
            var tcpRelay = RelayEndPoint(RelayCandidate(channel, udp: false));

            // The channel's own checks give each allocation a permission for the peer's address, so that the
            // TURN server relays the peer's checks to it.
            var peer = Track(new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD));
            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => channel.GetChecklistSnapshot().Count(x => x.State == ChecklistEntryState.Succeeded) == 2, "both relayed pairs checked");

            foreach (var relay in new[] { tcpRelay, udpRelay })
            {
                var answer = await peer.SendRequest(claimControlling: true, tiebreaker: 1, to: relay);
                Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, answer.Header.MessageType);
                Assert.Equal(relay, peer.ResponseSources.Last());
            }

            var pairs = channel.GetChecklistSnapshot();
            Assert.Equal(2, pairs.Count);
            Assert.All(pairs, x => Assert.Equal(1, x.RequestsReceived));
        }

        private RtpIceChannel NewChannel(int port, RTCIceTransportPolicy policy, bool controlling)
        {
            var iceServers = new List<RTCIceServer>
            {
                new RTCIceServer { urls = $"turn:127.0.0.1:{port}", username = TURN_USERNAME, credential = TURN_PASSWORD },
                new RTCIceServer { urls = $"turn:127.0.0.1:{port}?transport=tcp", username = TURN_USERNAME, credential = TURN_PASSWORD },
            };

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, iceServers, policy);
            _disposables.Add(new Closer(channel));
            channel.IsController = controlling;
            channel.SetRemoteCredentials(PEER_USER, PEER_PASSWORD);
            channel.StartGathering();
            return channel;
        }

        private T Track<T>(T disposable) where T : IDisposable
        {
            _disposables.Add(disposable);
            return disposable;
        }

        private static RTCIceCandidate RelayCandidate(RtpIceChannel channel, bool udp) =>
            channel.Candidates.FirstOrDefault(x => x.type == RTCIceCandidateType.relay && x.IceServer?.IsUdp == udp);

        private static IPEndPoint RelayEndPoint(RTCIceCandidate relay) => new IPEndPoint(IPAddress.Loopback, relay.port);

        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 10)
        {
            var until = DateTime.Now.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.Now > until)
                {
                    throw new TimeoutException($"Not {what} within {seconds} s.");
                }
                await Task.Delay(50);
            }
        }

        /// <summary>
        /// Starts a TURN server on loopback listening for TCP, and for UDP if asked, on the same port.
        /// </summary>
        private (TurnServer server, int port) StartTurnServer(bool enableUdp)
        {
            for (int attempt = 1; ; attempt++)
            {
                // A random port below the ephemeral range, which must be free for both UDP and TCP. Probing
                // with a socket bound to port 0 hands out ports in sequence, and on Windows those can run
                // into the excluded port ranges Hyper-V reserves there, for one protocol and not the other,
                // one attempt after another.
                int port = _random.Next(20000, 45000);

                var server = new TurnServer(new TurnServerConfig
                {
                    ListenAddress = IPAddress.Loopback,
                    Port = port,
                    EnableTcp = true,
                    EnableUdp = enableUdp,
                    Username = TURN_USERNAME,
                    Password = TURN_PASSWORD,
                    RelayAddress = IPAddress.Loopback,
                });

                try
                {
                    server.Start();
                    _disposables.Add(server);
                    return (server, port);
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    // The port is taken, for UDP or TCP. Start sets its running flag before binding, so the
                    // instance can't be started again.
                    try { server.Dispose(); } catch { }
                }
            }
        }

        /// <summary>Closes a channel when the test is done.</summary>
        private sealed class Closer : IDisposable
        {
            private readonly RtpIceChannel _channel;

            public Closer(RtpIceChannel channel) => _channel = channel;

            public void Dispose()
            {
                _channel.Close();
                _channel.Close("normal");
            }
        }
    }
}
