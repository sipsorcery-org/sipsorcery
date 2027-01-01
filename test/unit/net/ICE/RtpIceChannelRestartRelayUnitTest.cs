//-----------------------------------------------------------------------------
// Filename: RtpIceChannelRestartRelayUnitTest.cs
//
// Description: Tests for the ICE servers in an RtpIceChannel ICE restart
// (RFC 8445 Section 9): the restart gathers its own server reflexive and relay
// candidates. A TURN allocation is kept and confirmed with a Refresh, as the
// server refuses another Allocate from the same 5-tuple (RFC 8656 Section 7.2),
// or allocated again if the server no longer has it (RFC 8656 Section 8.3). An
// Allocate still to be answered at the restart is carried on with.
// Media goes on through the allocation while the restart runs, and the restart
// connects on its own relay candidate. A TURN server whose TCP or TLS connection has
// been lost, or couldn't be made, gets a new one, and a new allocation.
//
// The TURN server is SIPSorcery's own, on loopback, and the remote peer's sockets
// are FakeIcePeers.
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

// TurnServer is marked experimental as it isn't hardened for production use. It's the test's TURN server.
#pragma warning disable SIPSORCERY001

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelRestartRelayUnitTest : IDisposable
    {
        private const string TURN_USERNAME = "user";
        private const string TURN_PASSWORD = "password";
        private const string BEFORE_USER = "peer";
        private const string BEFORE_PASSWORD = "peerpasswordpeerpassword";
        private const string AFTER_USER = "prst";
        private const string AFTER_PASSWORD = "restartedpasswordrestart";

        /// <summary>
        /// How many times a TURN server start is tried on a free port, which something else can take
        /// between the probe that found it and the server binding it.
        /// </summary>
        private const int PORT_BIND_ATTEMPTS = 10;

        private readonly Microsoft.Extensions.Logging.ILogger logger;
        private readonly List<IDisposable> _disposables = new List<IDisposable>();

        public RtpIceChannelRestartRelayUnitTest(Xunit.Abstractions.ITestOutputHelper output)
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
        /// A restart gathers a relay candidate of its own, with the new username fragment, from the TURN
        /// allocation it keeps: a Refresh confirms the server still has it, and no other Allocate is sent.
        /// It gathers a server reflexive candidate again too, and gathering completes. Before, the restart
        /// kept the relay candidate from before it, so none was gathered, and gathering never completed.
        /// </summary>
        [Fact]
        public async Task RestartGathersTheRelayCandidateAgainFromTheSameAllocation()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer();
            var channel = NewChannel($"turn:127.0.0.1:{port}", RTCIceTransportPolicy.all, controlling: false);

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered");
            var before = Candidate(channel, RTCIceCandidateType.relay);
            var allocation = server.Allocations.Values.Single();

            var gathered = new ConcurrentQueue<RTCIceCandidate>();
            var sent = new ConcurrentQueue<STUNMessageTypesEnum>();
            channel.OnIceCandidate += gathered.Enqueue;
            channel.OnStunMessageSent += (message, to, relayed) => sent.Enqueue(message.Header.MessageType);

            channel.Restart();

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered again after the restart");
            var after = Candidate(channel, RTCIceCandidateType.relay);

            Assert.NotSame(before, after);
            Assert.Same(after, Assert.Single(channel._gatherer.RelayCandidates));
            Assert.Equal(channel.LocalIceUser, after.usernameFragment);
            Assert.Contains(gathered, x => x.type == RTCIceCandidateType.relay && x.usernameFragment == channel.LocalIceUser);
            Assert.Contains(channel.Candidates, x => x.type == RTCIceCandidateType.srflx && x.usernameFragment == channel.LocalIceUser);

            Assert.Same(allocation, server.Allocations.Values.Single());
            Assert.Equal(before.port, after.port);
            Assert.Equal(allocation.RelayEndPoint.Port, after.port);
            Assert.Contains(STUNMessageTypesEnum.Refresh, sent);
            Assert.DoesNotContain(STUNMessageTypesEnum.Allocate, sent);
        }

        /// <summary>
        /// The TURN server no longer has the allocation, as after it restarts: it answers the restart's
        /// Refresh with a 437 (RFC 8656 Section 8.3), and the channel allocates again and gathers its relay
        /// candidate from the new allocation.
        /// </summary>
        [Fact]
        public async Task RestartAllocatesAgainWhenTheServerNoLongerHasTheAllocation()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (first, port) = StartTurnServer();
            var channel = NewChannel($"turn:127.0.0.1:{port}", RTCIceTransportPolicy.all, controlling: false);

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered");

            first.Dispose();
            var second = await StartTurnServerOnPort(port);

            var sent = new ConcurrentQueue<STUNMessageTypesEnum>();
            channel.OnStunMessageSent += (message, to, relayed) => sent.Enqueue(message.Header.MessageType);

            channel.Restart();

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered from a new allocation");
            var after = Candidate(channel, RTCIceCandidateType.relay);

            Assert.Equal(channel.LocalIceUser, after.usernameFragment);
            Assert.Equal(second.Allocations.Values.Single().RelayEndPoint.Port, after.port);
            Assert.Contains(STUNMessageTypesEnum.Refresh, sent);
            Assert.Contains(STUNMessageTypesEnum.Allocate, sent);
        }

        /// <summary>
        /// The TURN server lost the allocation, and the restart made another. The pair in use before the
        /// restart goes on being used until the restart nominates one, and reaches the peer through the new
        /// allocation: a permission is asked for on it, and nothing goes in ChannelData on the channel bound
        /// on the old one, which the server would discard.
        /// </summary>
        [Fact]
        public async Task MediaGoesOnThroughANewAllocationAfterTheServerLostTheOldOne()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (first, port) = StartTurnServer();
            var channel = NewChannel($"turn:127.0.0.1:{port}", RTCIceTransportPolicy.relay, controlling: true);
            var peer = Track(new FakeIcePeer(channel, BEFORE_USER, BEFORE_PASSWORD));
            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => IsConnectedThroughRelayTo(channel, peer) && channel.MediaChannelNumber != null, "connected through the relay with a channel bound");

            first.Dispose();
            await StartTurnServerOnPort(port);
            channel.Restart();
            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered from a new allocation");

            await WaitFor(() =>
            {
                channel.Send(RTPChannelSocketsEnum.RTP, EndPoint(peer), Media(1));
                return peer.Datagrams.Any(x => x.Data[1] == 1 && x.From.Equals(RelayEndPoint(channel)));
            }, "media relayed to the peer through the new allocation");
        }

        /// <summary>
        /// A restart comes while the Allocate is still to be answered. The TURN server has made the
        /// allocation, so it would refuse another Allocate with a 437 (RFC 8656 Section 7.2); the channel
        /// goes on with the one it sent, and gathers the restart's relay candidate from its answer.
        /// </summary>
        [Fact]
        public async Task RestartWhileTheAllocateIsUnansweredGoesOnWithIt()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer();
            var proxy = Track(new AllocateHoldingProxy(port));
            var channel = NewChannel($"turn:127.0.0.1:{proxy.Port}", RTCIceTransportPolicy.all, controlling: false);

            Assert.True(await Task.WhenAny(proxy.Holding, Task.Delay(5000)) == proxy.Holding, "The TURN server didn't answer the Allocate within 5 s.");

            channel.Restart();
            proxy.Release();

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered after the restart");

            Assert.Equal(server.Allocations.Values.Single().RelayEndPoint.Port, Candidate(channel, RTCIceCandidateType.relay).port);
        }

        /// <summary>
        /// A restart with a STUN server gathers its server reflexive candidate again, with the new username
        /// fragment, and gathering completes. Before, the restart kept the server from before it, which had
        /// its answer already, so nothing was sent and gathering never completed.
        /// </summary>
        [Fact]
        public async Task RestartGathersTheServerReflexiveCandidateAgain()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer();
            var channel = NewChannel($"stun:127.0.0.1:{port}", RTCIceTransportPolicy.all, controlling: false);

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.srflx), "the server reflexive candidate gathered");

            channel.Restart();

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.srflx), "the server reflexive candidate gathered again after the restart");

            Assert.Equal(channel.LocalIceUser, Candidate(channel, RTCIceCandidateType.srflx).usernameFragment);
            Assert.Empty(server.Allocations);
        }

        /// <summary>
        /// A relayed connection through a restart: media goes on through the TURN allocation both ways
        /// while the restart runs, the restart's checks go through the same allocation from its own relay
        /// candidate, and the channel connects on it, with the media following.
        /// </summary>
        [Fact]
        public async Task RelayedMediaGoesOnThroughARestartAndMovesToTheRestartsPair()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer();
            var channel = NewChannel($"turn:127.0.0.1:{port}", RTCIceTransportPolicy.relay, controlling: true);
            var first = Track(new FakeIcePeer(channel, BEFORE_USER, BEFORE_PASSWORD));
            var second = Track(new FakeIcePeer(channel, AFTER_USER, AFTER_PASSWORD));

            var received = new ConcurrentQueue<(IPEndPoint From, byte[] Data)>();
            channel.OnRTPDataReceived += (localPort, from, data) => received.Enqueue((from, data));

            channel.AddRemoteCandidate(first.Candidate());
            await WaitFor(() => IsConnectedThroughRelayTo(channel, first), "connected to the first socket through the relay");

            var relay = new IPEndPoint(IPAddress.Loopback, Candidate(channel, RTCIceCandidateType.relay).port);
            var before = channel.NominatedEntry;
            Assert.All(first.CheckSources, x => Assert.Equal(relay, x));

            channel.Restart();

            // The pair in use carries the media until the restart nominates another.
            channel.Send(RTPChannelSocketsEnum.RTP, EndPoint(first), Media(1));
            await WaitFor(() => first.Datagrams.Any(x => x.Data[1] == 1 && x.From.Equals(relay)), "media relayed to the first socket during the restart");

            first.Send(Media(2), relay);
            await WaitFor(() => received.Any(x => x.Data[1] == 2 && x.From.Equals(EndPoint(first))), "media relayed from the first socket during the restart");

            channel.SetRemoteCredentials(AFTER_USER, AFTER_PASSWORD);
            channel.AddRemoteCandidate(second.Candidate());
            await WaitFor(() => IsConnectedThroughRelayTo(channel, second), "connected to the second socket through the restart's relay candidate");

            Assert.NotSame(before, channel.NominatedEntry);
            Assert.NotSame(before.LocalCandidate, channel.NominatedEntry.LocalCandidate);
            Assert.Equal(channel.LocalIceUser, channel.NominatedEntry.LocalCandidate.usernameFragment);
            Assert.True(second.NominationsReceived > 0);
            Assert.Equal(0, second.InvalidChecksReceived);
            Assert.All(second.CheckSources, x => Assert.Equal(relay, x));

            channel.Send(RTPChannelSocketsEnum.RTP, EndPoint(second), Media(3));
            await WaitFor(() => second.Datagrams.Any(x => x.Data[1] == 3 && x.From.Equals(relay)), "media relayed to the second socket after the restart");

            second.Send(Media(4), relay);
            await WaitFor(() => received.Any(x => x.Data[1] == 4 && x.From.Equals(EndPoint(second))), "media relayed from the second socket after the restart");

            Assert.Single(server.Allocations);
        }

        /// <summary>
        /// The connection to a TURN server reached over TCP or TLS is lost, and with it the allocation, which
        /// belongs to that connection's 5-tuple (RFC 8656 Section 3.2). A restart makes a new connection,
        /// allocates on it, and connects through it, with the media following. The channel had one socket
        /// for each server, which couldn't be connected again, so the relay was lost for good.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RestartConnectsAgainAfterTheConnectionWasLost(bool tls)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer(tcp: true);
            var proxy = Track(new DroppingProxy(port, tls));
            proxy.Start();
            var channel = NewChannel(proxy.Url, RTCIceTransportPolicy.relay, controlling: true);
            var first = Track(new FakeIcePeer(channel, BEFORE_USER, BEFORE_PASSWORD));
            var second = Track(new FakeIcePeer(channel, AFTER_USER, AFTER_PASSWORD));

            var received = new ConcurrentQueue<(IPEndPoint From, byte[] Data)>();
            channel.OnRTPDataReceived += (localPort, from, data) => received.Enqueue((from, data));

            channel.AddRemoteCandidate(first.Candidate());
            await WaitFor(() => IsConnectedThroughRelayTo(channel, first), "connected to the first socket through the relay");

            var before = channel.NominatedEntry;
            var relayBefore = RelayEndPoint(channel);
            var socketBefore = Assert.Single(channel.RtpTcpSocketByUri).Value;

            proxy.Drop();
            await WaitFor(() => channel.Send(RTPChannelSocketsEnum.RTP, EndPoint(first), Media(1)) == SocketError.NotConnected, "the connection found to be lost");

            channel.Restart();
            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered over a new connection");

            var relay = RelayEndPoint(channel);
            Assert.NotEqual(relayBefore, relay);
            Assert.Equal(2, proxy.Accepted);
            Assert.NotSame(socketBefore, Assert.Single(channel.RtpTcpSocketByUri).Value);

            // The pair from before the restart was relayed by the allocation that's gone, so what's sent on
            // it doesn't go to the new connection, whose allocation knows nothing of it.
            Assert.Same(before, channel.NominatedEntry);
            Assert.Equal(SocketError.NotConnected, channel.Send(RTPChannelSocketsEnum.RTP, EndPoint(first), Media(2)));

            channel.SetRemoteCredentials(AFTER_USER, AFTER_PASSWORD);
            channel.AddRemoteCandidate(second.Candidate());
            await WaitFor(() => IsConnectedThroughRelayTo(channel, second), "connected to the second socket through the new connection");
            Assert.All(second.CheckSources, x => Assert.Equal(relay, x));

            channel.Send(RTPChannelSocketsEnum.RTP, EndPoint(second), Media(3));
            await WaitFor(() => second.Datagrams.Any(x => x.Data[1] == 3 && x.From.Equals(relay)), "media relayed to the second socket");

            second.Send(Media(4), relay);
            await WaitFor(() => received.Any(x => x.Data[1] == 4 && x.From.Equals(EndPoint(second))), "media relayed from the second socket");

            Assert.Equal(2, proxy.Accepted);
        }

        /// <summary>
        /// A TURN server reached over TCP or TLS that refuses the connection is tried again by a restart, on
        /// every platform. Except on Windows .NET won't connect a socket again after a failed attempt.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RestartConnectsToAServerThatRefusedBefore(bool tls)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer(tcp: true);
            var proxy = Track(new DroppingProxy(port, tls));
            var channel = NewChannel(proxy.Url, RTCIceTransportPolicy.relay, controlling: false);

            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering completed without the server");
            Assert.Null(Candidate(channel, RTCIceCandidateType.relay));

            proxy.Start();
            channel.Restart();

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered after the restart");
            Assert.Equal(server.Allocations.Values.Single().RelayEndPoint.Port, RelayEndPoint(channel).Port);
        }

        /// <summary>
        /// A restart keeps the connection, as it does the allocation made on it, of a TURN server that's
        /// still there.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task RestartKeepsAConnectionThatIsStillThere(bool tls)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer(tcp: true);
            var proxy = Track(new DroppingProxy(port, tls));
            proxy.Start();
            var channel = NewChannel(proxy.Url, RTCIceTransportPolicy.relay, controlling: false);

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered");
            var allocation = server.Allocations.Values.Single();

            channel.Restart();

            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered again after the restart");
            Assert.Same(allocation, server.Allocations.Values.Single());
            Assert.Equal(1, proxy.Accepted);
        }

        /// <summary>
        /// A check relayed by the allocation a restart keeps that comes before the restart's relay candidate
        /// is gathered has no local candidate to be paired with. It's answered through the relay, and not
        /// paired. It used to be paired with a null local candidate, which threw, so it went unanswered.
        /// </summary>
        /// <remarks>
        /// The restart's relay candidate is gathered as soon as the TURN server answers the Refresh, too
        /// soon to aim at, so the test clears it again, as the restart does, to hold that moment open.
        /// </remarks>
        [Fact]
        public async Task RelayedCheckBeforeTheRestartsRelayCandidateIsAnsweredNotPaired()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (server, port) = StartTurnServer();
            var channel = NewChannel($"turn:127.0.0.1:{port}", RTCIceTransportPolicy.relay, controlling: true);
            var first = Track(new FakeIcePeer(channel, BEFORE_USER, BEFORE_PASSWORD));
            var second = Track(new FakeIcePeer(channel, AFTER_USER, AFTER_PASSWORD));

            // Connecting through the relay gives the TURN server a permission for the loopback address,
            // so that it relays the second socket's check.
            channel.AddRemoteCandidate(first.Candidate());
            await WaitFor(() => IsConnectedThroughRelayTo(channel, first), "connected to the first socket through the relay");
            var relay = RelayEndPoint(channel);

            channel.Restart();
            channel.SetRemoteCredentials(AFTER_USER, AFTER_PASSWORD);
            await WaitFor(() => IsGathered(channel, RTCIceCandidateType.relay), "the relay candidate gathered again after the restart");

            channel._gatherer.RelayCandidates = new RTCIceCandidate[0];

            var answer = await second.SendRequest(claimControlling: false, tiebreaker: 1, to: relay);

            Assert.Equal(STUNMessageTypesEnum.BindingSuccessResponse, answer.Header.MessageType);
            Assert.Equal(relay, second.ResponseSources.Single());
            Assert.DoesNotContain(channel.GetChecklistSnapshot(), x => x.RemoteCandidate.DestinationEndPoint?.Port == second.Port);
        }

        private RtpIceChannel NewChannel(string iceServerUrl, RTCIceTransportPolicy policy, bool controlling)
        {
            var iceServers = new List<RTCIceServer>
            {
                new RTCIceServer { urls = iceServerUrl, username = TURN_USERNAME, credential = TURN_PASSWORD }
            };

            // The proxy's TLS certificate is made for the test, so nothing would trust it.
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, iceServers, policy,
                false, 0, null, (sender, certificate, chain, errors) => true);
            _disposables.Add(new Closer(channel));
            channel.IsController = controlling;
            channel.SetRemoteCredentials(BEFORE_USER, BEFORE_PASSWORD);
            channel.StartGathering();
            return channel;
        }

        private T Track<T>(T disposable) where T : IDisposable
        {
            _disposables.Add(disposable);
            return disposable;
        }

        private static RTCIceCandidate Candidate(RtpIceChannel channel, RTCIceCandidateType type) =>
            channel.Candidates.FirstOrDefault(x => x.type == type);

        /// <summary>Whether gathering has completed with a candidate of a type for the current ICE generation.</summary>
        private static bool IsGathered(RtpIceChannel channel, RTCIceCandidateType type) =>
            channel.IceGatheringState == RTCIceGatheringState.complete &&
            Candidate(channel, type)?.usernameFragment == channel.LocalIceUser;

        private static IPEndPoint RelayEndPoint(RtpIceChannel channel) =>
            new IPEndPoint(IPAddress.Loopback, Candidate(channel, RTCIceCandidateType.relay).port);

        private static bool IsConnectedThroughRelayTo(RtpIceChannel channel, FakeIcePeer peer) =>
            channel.IceConnectionState == RTCIceConnectionState.connected &&
            channel.NominatedEntry?.LocalCandidate.type == RTCIceCandidateType.relay &&
            channel.NominatedEntry.RemoteCandidate.DestinationEndPoint?.Port == peer.Port;

        private static IPEndPoint EndPoint(FakeIcePeer peer) => new IPEndPoint(IPAddress.Loopback, peer.Port);

        /// <summary>
        /// A media datagram, marked with a number in its second byte. Its first byte is an RTP version 2
        /// header's, so it isn't taken for STUN, and it's longer than the shortest packet the channel takes.
        /// </summary>
        private static byte[] Media(byte number)
        {
            var media = new byte[20];
            media[0] = 0x80;
            media[1] = number;
            return media;
        }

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

        private (TurnServer server, int port) StartTurnServer(bool tcp = false)
        {
            for (int attempt = 1; ; attempt++)
            {
                int port;
                // Found with a TCP socket if the server needs one: Windows reserves blocks of ports for TCP
                // that it still hands out for UDP.
                using (var probe = tcp ?
                    new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) :
                    new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    port = ((IPEndPoint)probe.LocalEndPoint).Port;
                }

                try
                {
                    return (StartTurnServer(port, tcp), port);
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    // The port went between the probe closing and the server binding it.
                }
            }
        }

        /// <summary>
        /// Starts a TURN server on the port of one that has stopped, as when a server restarts. The port
        /// is free once the server has stopped, but is given a moment if something takes it meanwhile.
        /// </summary>
        private async Task<TurnServer> StartTurnServerOnPort(int port)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return StartTurnServer(port);
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    await Task.Delay(100);
                }
            }
        }

        private TurnServer StartTurnServer(int port, bool tcp = false)
        {
            var server = new TurnServer(new TurnServerConfig
            {
                ListenAddress = IPAddress.Loopback,
                Port = port,
                EnableTcp = tcp,
                EnableUdp = true,
                Username = TURN_USERNAME,
                Password = TURN_PASSWORD,
                RelayAddress = IPAddress.Loopback,
            });

            try
            {
                server.Start();
            }
            catch
            {
                // Start sets its running flag before binding, so the instance can't be started again.
                try { server.Dispose(); } catch { }
                throw;
            }

            _disposables.Add(server);
            return server;
        }

        /// <summary>
        /// A UDP proxy in front of the TURN server, for one client, that can hold back the server's answer
        /// to an Allocate. While it holds it, the server's answers to the Allocate's retransmissions, 437s
        /// as the allocation is made, are dropped.
        /// </summary>
        private sealed class AllocateHoldingProxy : IDisposable
        {
            private readonly UdpClient _clientSide = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            private readonly UdpClient _serverSide = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            private readonly IPEndPoint _server;
            private readonly TaskCompletionSource<bool> _holding = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private volatile IPEndPoint _client;
            private volatile bool _released;
            private byte[] _held;

            /// <summary>The port the client sends to.</summary>
            public int Port => ((IPEndPoint)_clientSide.Client.LocalEndPoint).Port;

            /// <summary>Completes once an Allocate success response is being held.</summary>
            public Task Holding => _holding.Task;

            public AllocateHoldingProxy(int serverPort)
            {
                _server = new IPEndPoint(IPAddress.Loopback, serverPort);
                _ = Task.Run(FromClient);
                _ = Task.Run(FromServer);
            }

            /// <summary>Sends the held answer on, and every answer after it.</summary>
            public void Release()
            {
                _released = true;
                var held = Interlocked.Exchange(ref _held, null);
                if (held != null)
                {
                    _clientSide.Send(held, held.Length, _client);
                }
            }

            private async Task FromClient()
            {
                while (true)
                {
                    UdpReceiveResult received;
                    try
                    {
                        received = await _clientSide.ReceiveAsync();
                        _client = received.RemoteEndPoint;
                        _serverSide.Send(received.Buffer, received.Buffer.Length, _server);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (SocketException)
                    {
                        continue;
                    }
                }
            }

            private async Task FromServer()
            {
                while (true)
                {
                    try
                    {
                        var received = await _serverSide.ReceiveAsync();

                        if (!_released)
                        {
                            if (Volatile.Read(ref _held) != null)
                            {
                                continue;
                            }

                            var message = STUNMessage.ParseSTUNMessage(received.Buffer, received.Buffer.Length);
                            if (message?.Header.MessageType == STUNMessageTypesEnum.AllocateSuccessResponse)
                            {
                                Volatile.Write(ref _held, received.Buffer);
                                _holding.TrySetResult(true);
                                continue;
                            }
                        }

                        _clientSide.Send(received.Buffer, received.Buffer.Length, _client);
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    catch (SocketException)
                    {
                        continue;
                    }
                }
            }

            public void Dispose()
            {
                _clientSide.Dispose();
                _serverSide.Dispose();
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

        /// <summary>
        /// Stands between the channel and a TURN server, on a TCP or TLS connection of its own, which it can
        /// drop. Its port refuses connections until <see cref="Start"/>.
        /// </summary>
        /// <remarks>
        /// The port has no socket on it until then. One that's bound but not listening refuses connections too,
        /// except on macOS, which drops the attempt and answers nothing.
        /// </remarks>
        private sealed class DroppingProxy : IDisposable
        {
            private readonly Socket _listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            private readonly X509Certificate2 _certificate;
            private readonly int _port;
            private readonly int _serverPort;
            private readonly ConcurrentBag<Socket> _sockets = new ConcurrentBag<Socket>();
            private int _accepted;

            public DroppingProxy(int serverPort, bool tls)
            {
                _serverPort = serverPort;

                using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                    _port = ((IPEndPoint)probe.LocalEndPoint).Port;
                }

                Url = tls ? $"turns:127.0.0.1:{_port}" : $"turn:127.0.0.1:{_port}?transport=tcp";

                if (tls)
                {
                    _certificate = RtpIceChannelTlsCertificateUnitTest.CreateCertificate(dnsName: null, ipAddress: IPAddress.Loopback);
                }
            }

            /// <summary>The proxy's URL for the channel.</summary>
            public string Url { get; }

            /// <summary>The connections accepted.</summary>
            public int Accepted => Volatile.Read(ref _accepted);

            public void Start()
            {
                _listener.Bind(new IPEndPoint(IPAddress.Loopback, _port));
                _listener.Listen(5);
                _ = Task.Run(() =>
                {
                    try
                    {
                        while (true)
                        {
                            var client = _listener.Accept();
                            Interlocked.Increment(ref _accepted);
                            _ = Task.Run(() => Relay(client));
                        }
                    }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { }
                });
            }

            private async Task Relay(Socket client)
            {
                var server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                _sockets.Add(client);
                _sockets.Add(server);

                try
                {
                    Stream near = new NetworkStream(client, true);
                    if (_certificate != null)
                    {
                        var tls = new SslStream(near, false);
                        await tls.AuthenticateAsServerAsync(_certificate);
                        near = tls;
                    }

                    server.Connect(new IPEndPoint(IPAddress.Loopback, _serverPort));
                    var far = new NetworkStream(server, true);
                    await Task.WhenAny(near.CopyToAsync(far), far.CopyToAsync(near));
                }
                catch (Exception excp) when (excp is IOException || excp is SocketException || excp is ObjectDisposedException)
                { }
                finally
                {
                    client.Dispose();
                    server.Dispose();
                }
            }

            /// <summary>Closes the connections there are. New ones are still accepted.</summary>
            public void Drop()
            {
                while (_sockets.TryTake(out var socket))
                {
                    socket.Dispose();
                }
            }

            public void Dispose()
            {
                _listener.Dispose();
                Drop();
                _certificate?.Dispose();
            }
        }
    }
}
