//-----------------------------------------------------------------------------
// Filename: RtpIceChannelGoldenUnitTest.cs
//
// Description: Golden transcripts of an RtpIceChannel's STUN and TURN traffic,
// one per scenario: every message it sends and receives, to and from the TURN
// and STUN servers and the remote peer, directly or through a relay. They pin
// today's behaviour for the ICE and TURN refactor (docs/ice-turn-refactor.md,
// step 1): a step that moves code shouldn't change a transcript, and a step that
// changes behaviour changes its transcripts on purpose, for review.
//
// The servers are SIPSorcery's own TurnServer, on loopback, each behind a
// RecordingTurnProxy, and the remote peer's sockets are FakeIcePeers. The
// channel's clock stands still unless a test moves it, so no check is sent again
// because time went by: what's sent again is what the test makes happen.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 21 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Golden;
using SIPSorcery.UnitTests;
using Xunit;

// TurnServer is marked experimental as it isn't hardened for production use. It's the test's TURN server.
#pragma warning disable SIPSORCERY001

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelGoldenUnitTest : IDisposable
    {
        private const string TURN_USERNAME = "user";
        private const string TURN_PASSWORD = "password";
        private const string PEER_USER = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";
        private const string RESTART_USER = "prst";
        private const string RESTART_PASSWORD = "restartedpasswordrestart";

        /// <summary>
        /// How many times a TURN server start is tried on a free port, which something else can take between
        /// the probe that found it and the server binding it.
        /// </summary>
        private const int PORT_BIND_ATTEMPTS = 10;

        private readonly Microsoft.Extensions.Logging.ILogger logger;
        private readonly List<IDisposable> _disposables = new List<IDisposable>();
        private readonly TestClock _clock = new TestClock();

        public RtpIceChannelGoldenUnitTest(Xunit.Abstractions.ITestOutputHelper output)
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
        /// A connection on host candidates, with no ICE servers: the checks, the nomination, and a check for
        /// consent once connected.
        /// </summary>
        [Fact]
        public async Task Direct()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var channel = NewChannel(transcript, RTCIceTransportPolicy.all, controlling: true);
            var peer = NewPeer(transcript, channel, "peer");

            transcript.Phase("connect");
            channel.StartGathering();
            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => channel.IceConnectionState == RTCIceConnectionState.connected, "connected");

            await ConsentCheck(transcript);

            Assert(transcript, nameof(Direct),
                "The channel, controlling, connects to the peer's host candidate from its own, with no ICE servers.");
        }

        /// <summary>A server reflexive candidate gathered from a STUN server.</summary>
        [Fact]
        public async Task ServerReflexive()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var stun = NewProxy(transcript, "stun", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.all, controlling: true, $"stun:127.0.0.1:{stun.Port}");

            transcript.Phase("gather");
            channel.StartGathering();
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");
            transcript.Stop();

            Xunit.Assert.Contains(channel.Candidates, x => x.type == RTCIceCandidateType.srflx);
            Assert(transcript, nameof(ServerReflexive),
                "The channel gathers a server reflexive candidate from a STUN server over UDP.");
        }

        /// <summary>
        /// A connection through a TURN server over UDP: the allocation, the permission, the checks through the
        /// relay, the channel bound for the pair in use, and a check for consent in ChannelData.
        /// </summary>
        [Fact]
        public async Task UdpRelay()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);
            await ConsentCheck(transcript);

            Assert(transcript, nameof(UdpRelay),
                "The channel, controlling, with the relay policy, connects to the peer's host candidate through a TURN server over UDP.");
        }

        /// <summary>As <see cref="UdpRelay"/>, through a TURN server over TCP.</summary>
        [Fact]
        public async Task TcpRelay()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-tcp", RecordingTurnProxy.Transport.Tcp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}?transport=tcp");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);
            await ConsentCheck(transcript);

            Assert(transcript, nameof(TcpRelay),
                "The channel, controlling, with the relay policy, connects to the peer's host candidate through a TURN server over TCP.");
        }

        /// <summary>As <see cref="UdpRelay"/>, through a TURN server over TLS (TURNS).</summary>
        [Fact]
        public async Task TlsRelay()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var certificate = Track(RtpIceChannelTlsCertificateUnitTest.CreateCertificate(dnsName: null, ipAddress: IPAddress.Loopback));
            var turn = NewProxy(transcript, "turns", RecordingTurnProxy.Transport.Tls, StartTurnServer(), certificate);
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turns:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);
            await ConsentCheck(transcript);

            Assert(transcript, nameof(TlsRelay),
                "The channel, controlling, with the relay policy, connects to the peer's host candidate through a TURN server over TLS.");
        }

        /// <summary>
        /// Relay candidates from a TURN server over UDP and one over TCP. The pair through TCP is checked first,
        /// as the UDP server's answer to the permission is held back, and the channel waits for the pair through
        /// UDP, which it prefers, and nominates it.
        /// </summary>
        [Fact]
        public async Task UdpAndTcpRelaysUdpPreferred()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var server = StartTurnServer();
            var udp = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, server);
            var tcp = NewProxy(transcript, "turn-tcp", RecordingTurnProxy.Transport.Tcp, server);
            udp.Hold = x => x.Header.MessageType == STUNMessageTypesEnum.CreatePermissionSuccessResponse;
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true,
                $"turn:127.0.0.1:{udp.Port}", $"turn:127.0.0.1:{tcp.Port}?transport=tcp");
            var peer = NewPeer(transcript, channel, "peer");

            transcript.Phase("connect");
            channel.StartGathering();
            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => transcript.Has(x => x.Via == tcp.Name && !x.FromChannel && x.Type == STUNMessageTypesEnum.BindingSuccessResponse),
                "the pair through the TCP relay checked");
            await WaitFor(() => udp.Holding.IsCompleted, "the UDP server's answer to the permission held");

            udp.Release();
            await WaitFor(() => IsConnectedThroughRelay(channel) && channel.MediaChannelNumber != null, "connected through a relay with a channel bound");
            transcript.Stop();

            Xunit.Assert.Equal(ProtocolType.Udp, channel.NominatedEntry.LocalCandidate.IceServer.Protocol);
            Assert(transcript, nameof(UdpAndTcpRelaysUdpPreferred),
                "The channel, controlling, with the relay policy, has relay candidates from a TURN server over UDP and one over TCP. " +
                "The UDP server's answer to the permission is held back until the pair through TCP has been checked.");
        }

        /// <summary>
        /// A TURN server over UDP that never answers, and one over TCP: the channel gives up on the first and
        /// connects through the second.
        /// </summary>
        [Fact]
        public async Task TcpRelayWhenTheUdpServerDoesNotAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var server = StartTurnServer();
            var udp = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, server);
            var tcp = NewProxy(transcript, "turn-tcp", RecordingTurnProxy.Transport.Tcp, server);
            udp.Drop = _ => true;
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true,
                $"turn:127.0.0.1:{udp.Port}", $"turn:127.0.0.1:{tcp.Port}?transport=tcp");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);
            transcript.Stop();

            Xunit.Assert.Equal(ProtocolType.Tcp, channel.NominatedEntry.LocalCandidate.IceServer.Protocol);
            Assert(transcript, nameof(TcpRelayWhenTheUdpServerDoesNotAnswer),
                "The channel, controlling, with the relay policy, has a TURN server over UDP that never answers, and one over TCP.");
        }

        /// <summary>A TURN server that refuses the channel's credentials.</summary>
        [Fact]
        public async Task RefusedCredentials()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer(password: "anotherpassword"));
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");

            transcript.Phase("gather");
            channel.StartGathering();
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");
            transcript.Stop();

            Xunit.Assert.DoesNotContain(channel.Candidates, x => x.type == RTCIceCandidateType.relay);
            Assert(transcript, nameof(RefusedCredentials),
                "The channel, with the relay policy, has a TURN server over UDP that refuses its credentials.");
        }

        /// <summary>
        /// A TURN server that asks for credentials and then doesn't answer the Allocate that has them. The
        /// channel gives up on it after <see cref="IceServer.GATHERING_TIMEOUT_MILLISECONDS"/>,
        /// and gathering completes without a relay candidate.
        /// </summary>
        [Fact]
        public async Task TurnServerQuietAfterTheChallenge()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            turn.Drop = x => x.Header.MessageType == STUNMessageTypesEnum.Allocate &&
                x.Attributes.Any(y => y.AttributeType == STUNAttributeTypesEnum.MessageIntegrity);
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");

            transcript.Phase("gather");
            channel.StartGathering();
            await WaitFor(() => turn.Dropped.IsCompleted, "the Allocate with the credentials lost");
            _clock.Advance(TimeSpan.FromMilliseconds(IceServer.GATHERING_TIMEOUT_MILLISECONDS));
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");
            transcript.Stop();

            Xunit.Assert.DoesNotContain(channel.Candidates, x => x.type == RTCIceCandidateType.relay);
            Xunit.Assert.Equal(SocketError.TimedOut, channel._gatherer.Resolver.IceServers.Values.Single().Error);
            Assert(transcript, nameof(TurnServerQuietAfterTheChallenge),
                "The channel, with the relay policy, has a TURN server over UDP that asks for credentials and then " +
                "doesn't answer the Allocate that has them.");
        }

        /// <summary>
        /// Once connected through the relay, a check comes through it from a socket of the peer's the channel
        /// hasn't been told of: a peer reflexive candidate (RFC 8445 Section 7.3.1.3).
        /// </summary>
        [Fact]
        public async Task PeerReflexiveThroughRelay()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");
            var peer2 = NewPeer(transcript, channel, "peer2");

            await ConnectThroughRelay(transcript, channel, peer);

            // The server has a permission for the peer's address, loopback, so it relays peer2's check.
            transcript.Phase("a check from peer2 through the relay", "peer2");
            await peer2.SendRequest(claimControlling: false, tiebreaker: 1, to: RelayEndPoint(channel));
            await Settle();
            transcript.Stop();

            Assert(transcript, nameof(PeerReflexiveThroughRelay),
                "The channel, controlling, connected to the peer through a TURN server over UDP, gets a check through the relay " +
                "from peer2, which it hasn't been told of.");
        }

        /// <summary>
        /// The permission for the peer in use is refreshed 4 minutes after it was made (RFC 8656 Section 9: a
        /// permission lasts 5).
        /// </summary>
        [Fact]
        public async Task PermissionRefreshed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);
            await MoveClockOn(transcript, channel, turn, TimeSpan.FromSeconds(RtpIceChannel.REFRESH_PERMISSION_PERIOD + 1),
                STUNMessageTypesEnum.CreatePermissionSuccessResponse);

            Assert(transcript, nameof(PermissionRefreshed),
                "The channel, connected to the peer through a TURN server over UDP, is moved on past the time to refresh the permission.");
        }

        /// <summary>
        /// The channel to the peer in use is refreshed 5 minutes after it was bound (RFC 8656 Section 12: a
        /// channel binding lasts 10), with the permission, which is due too.
        /// </summary>
        [Fact]
        public async Task ChannelRefreshed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);
            await MoveClockOn(transcript, channel, turn, TimeSpan.FromSeconds(301),
                STUNMessageTypesEnum.CreatePermissionSuccessResponse, STUNMessageTypesEnum.ChannelBindSuccessResponse);

            Assert(transcript, nameof(ChannelRefreshed),
                "The channel, connected to the peer through a TURN server over UDP, is moved on past the time to refresh the channel.");
        }

        /// <summary>
        /// The allocation is refreshed when a minute of its lifetime is left, with the permission and the
        /// channel, which are due too. The Refresh has the transaction ID of the Allocate that made the
        /// allocation (I5 in the plan).
        /// </summary>
        [Fact]
        public async Task AllocationRefreshed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);

            // The server's allocations last 600 s.
            await MoveClockOn(transcript, channel, turn, TimeSpan.FromSeconds(600 - 59),
                STUNMessageTypesEnum.RefreshSuccessResponse, STUNMessageTypesEnum.CreatePermissionSuccessResponse, STUNMessageTypesEnum.ChannelBindSuccessResponse);

            Assert(transcript, nameof(AllocationRefreshed),
                "The channel, connected to the peer through a TURN server over UDP, is moved on to a minute before its allocation expires.");
        }

        /// <summary>
        /// The server never gets the first CreatePermission for the peer. Once the retransmission time is
        /// past, the channel sends it again, with the same transaction ID (RFC 8489 Section 6.2.1).
        /// </summary>
        [Fact]
        public async Task PermissionRequestLost()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            int permissions = 0;
            turn.Drop = x => x.Header.MessageType == STUNMessageTypesEnum.CreatePermission && Interlocked.Increment(ref permissions) == 1;
            turn.DropRetransmissions = false;
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");

            transcript.Phase("connect");
            channel.StartGathering();
            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => turn.Dropped.IsCompleted, "the first CreatePermission lost");

            // Past the first retransmission time, 500 ms.
            _clock.Advance(TimeSpan.FromSeconds(1));
            await WaitFor(() => IsConnectedThroughRelay(channel) && channel.MediaChannelNumber != null, "connected through the relay with a channel bound");
            transcript.Stop();

            Assert(transcript, nameof(PermissionRequestLost),
                "The channel, controlling, with the relay policy, connects to the peer through a TURN server over UDP. " +
                "The first CreatePermission is lost, and the clock is moved on 1 s.");
        }

        /// <summary>
        /// An ICE restart keeps the allocation, confirmed with a Refresh (RFC 8656 Section 7.2: the server
        /// refuses another Allocate from the same 5-tuple), and connects to the peer's new socket through it.
        /// </summary>
        [Fact]
        public async Task RestartKeepsTheAllocation()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");
            var peer2 = NewPeer(transcript, channel, "peer2", RESTART_USER, RESTART_PASSWORD);

            await ConnectThroughRelay(transcript, channel, peer);

            transcript.Phase("restart");
            channel.Restart();
            channel.SetRemoteCredentials(RESTART_USER, RESTART_PASSWORD);
            channel.AddRemoteCandidate(peer2.Candidate());
            await WaitFor(() => IsConnectedThroughRelay(channel) && channel.NominatedEntry.RemoteCandidate.port == peer2.Port &&
                transcript.Has(x => x.ToServer && !x.FromChannel && x.Type == STUNMessageTypesEnum.ChannelBindSuccessResponse),
                "connected to peer2 through the relay with a channel bound");
            transcript.Stop();

            Assert(transcript, nameof(RestartKeepsTheAllocation),
                "The channel, controlling, connected to the peer through a TURN server over UDP, restarts ICE and connects to peer2, " +
                "the peer's socket after the restart, through the same allocation.");
        }

        /// <summary>
        /// An ICE restart after the TURN server has lost the allocation, as when it restarts: the Refresh that
        /// would confirm it is refused with a 437 (RFC 8656 Section 8.3), and the channel allocates again.
        /// </summary>
        [Fact]
        public async Task RestartAllocatesAgainWhenTheServerLostTheAllocation()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var first = StartTurnServer();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, first);
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);

            int port = _serverPorts[first];
            first.Dispose();
            await StartTurnServerOnPort(port);

            transcript.Phase("restart", turn.Name);
            channel.Restart();
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete &&
                channel.Candidates.Any(x => x.type == RTCIceCandidateType.relay && x.usernameFragment == channel.LocalIceUser),
                "the relay candidate gathered again after the restart");

            // The pair from before the restart is in use until the restart has one of its own, so its peer is
            // given a permission on the new allocation, as soon as gathering is complete.
            await WaitFor(() => transcript.Has(x => x.ToServer && !x.FromChannel && x.Type == STUNMessageTypesEnum.CreatePermissionSuccessResponse),
                "granted a permission on the new allocation");
            transcript.Stop();

            Assert(transcript, nameof(RestartAllocatesAgainWhenTheServerLostTheAllocation),
                "The channel, connected to the peer through a TURN server over UDP, restarts ICE after the server has restarted " +
                "and lost the allocation. The pair in use gets a permission on the new one.");
        }

        /// <summary>
        /// A check relayed by the allocation a restart keeps that comes before the restart's relay candidate
        /// is gathered: it's answered through the relay, and not paired.
        /// </summary>
        /// <remarks>
        /// The restart's relay candidate is gathered as soon as the TURN server answers the Refresh, too
        /// soon to aim at, so the test clears it again, as the restart does, to hold that moment open.
        /// </remarks>
        [Fact]
        public async Task RelayedCheckBeforeTheRestartsRelayCandidate()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");
            var peer2 = NewPeer(transcript, channel, "peer2", RESTART_USER, RESTART_PASSWORD);

            await ConnectThroughRelay(transcript, channel, peer);

            transcript.Phase("restart", turn.Name);
            channel.Restart();
            channel.SetRemoteCredentials(RESTART_USER, RESTART_PASSWORD);
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete &&
                channel.Candidates.Any(x => x.type == RTCIceCandidateType.relay && x.usernameFragment == channel.LocalIceUser),
                "the relay candidate gathered again after the restart");

            channel._gatherer.RelayCandidates = new RTCIceCandidate[0];

            transcript.Phase("a check from peer2 through the relay", "peer2");
            await peer2.SendRequest(claimControlling: false, tiebreaker: 1, to: RelayEndPoint(channel));
            await Settle();
            transcript.Stop();

            Assert(transcript, nameof(RelayedCheckBeforeTheRestartsRelayCandidate),
                "The channel, controlling, connected to the peer through a TURN server over UDP, restarts ICE, and a check " +
                "through the relay comes from peer2 before the restart's relay candidate is paired.");
        }

        /// <summary>Closing the channel sends nothing to the TURN server or the peer.</summary>
        [Fact]
        public async Task Close()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transcript = new IceTranscript();
            var turn = NewProxy(transcript, "turn-udp", RecordingTurnProxy.Transport.Udp, StartTurnServer());
            var channel = NewChannel(transcript, RTCIceTransportPolicy.relay, controlling: true, $"turn:127.0.0.1:{turn.Port}");
            var peer = NewPeer(transcript, channel, "peer");

            await ConnectThroughRelay(transcript, channel, peer);

            transcript.Phase("close");
            channel.Close("normal");
            await Settle();
            transcript.Stop();

            Assert(transcript, nameof(Close),
                "The channel, connected to the peer through a TURN server over UDP, is closed.");
        }

        /// <summary>
        /// Gathers, adds the peer's host candidate, and waits until the channel is connected through its relay
        /// and has bound a channel to the peer, in a phase called connect.
        /// </summary>
        private async Task ConnectThroughRelay(IceTranscript transcript, RtpIceChannel channel, FakeIcePeer peer)
        {
            transcript.Phase("connect");
            channel.StartGathering();
            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => IsConnectedThroughRelay(channel) && channel.MediaChannelNumber != null,
                "connected through the relay with a channel bound");
        }

        /// <summary>
        /// Moves the channel's clock on, in a phase that shows the TURN server's messages only, and waits for
        /// the server's answers. The connected pair's checks for consent go on meanwhile, so the pair is given a
        /// check from the peer at the time moved to, as if the peer's own checks had gone on: otherwise the
        /// next check for consent would find nothing from the peer for longer than the failed timeout.
        /// </summary>
        private async Task MoveClockOn(IceTranscript transcript, RtpIceChannel channel, RecordingTurnProxy turn, TimeSpan by,
            params STUNMessageTypesEnum[] answers)
        {
            transcript.Phase($"{by.TotalSeconds:0} s on", turn.Name);
            channel.NominatedEntry.LastBindingRequestReceivedAt = _clock.Now + by;
            _clock.Advance(by);

            foreach (var answer in answers)
            {
                await WaitFor(() => transcript.Has(x => x.ToServer && !x.FromChannel && x.Type == answer), $"a {answer} from the server");
            }
            transcript.Stop();
        }

        /// <summary>
        /// Gives the channel time to send anything more after a step the test can't wait on the end of.
        /// </summary>
        private static Task Settle() => Task.Delay(500);

        private static bool IsConnectedThroughRelay(RtpIceChannel channel) =>
            channel.IceConnectionState == RTCIceConnectionState.connected &&
            channel.NominatedEntry?.LocalCandidate.type == RTCIceCandidateType.relay;

        /// <summary>The address of the channel's relay candidate of its current ICE generation.</summary>
        private static IPEndPoint RelayEndPoint(RtpIceChannel channel) =>
            new IPEndPoint(IPAddress.Loopback, channel.Candidates.First(x => x.type == RTCIceCandidateType.relay).port);

        /// <summary>
        /// Moves the clock on to the first check for consent on the connected pair and waits for its answer, in a phase of its own,
        /// and stops the transcript.
        /// </summary>
        private async Task ConsentCheck(IceTranscript transcript)
        {
            transcript.Phase("consent check");
            _clock.Advance(TimeSpan.FromMilliseconds(IceConnectivityChecks.CONSENT_CHECK_MAX_MS));
            await WaitFor(() => transcript.Has(x => !x.ToServer && !x.FromChannel && x.Type == STUNMessageTypesEnum.BindingSuccessResponse),
                "a check for consent answered");
            transcript.Stop();
        }

        private void Assert(IceTranscript transcript, string name, string description)
        {
            transcript.Stop();
            var actual = transcript.Render(name, description);
            logger.LogDebug("Transcript:\n{Transcript}", actual);
            IceTranscript.AssertMatches(name, actual);
        }

        private RtpIceChannel NewChannel(IceTranscript transcript, RTCIceTransportPolicy policy, bool controlling, params string[] iceServerUrls)
        {
            var iceServers = iceServerUrls
                .Select(x => new RTCIceServer { urls = x, username = TURN_USERNAME, credential = TURN_PASSWORD })
                .ToList();

            // The TLS proxy's certificate is the test's own, self signed.
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, iceServers, policy, false, 0, null,
                (sender, certificate, chain, errors) => true);
            channel.Clock = _clock.Read;
            _disposables.Add(new Closer(channel));
            transcript.Name(channel.RTPLocalEndPoint, "channel");
            channel.IsController = controlling;
            channel.SetRemoteCredentials(PEER_USER, PEER_PASSWORD);
            return channel;
        }

        private FakeIcePeer NewPeer(IceTranscript transcript, RtpIceChannel channel, string name, string user = PEER_USER, string password = PEER_PASSWORD)
        {
            var peer = Track(new FakeIcePeer(channel, user, password));
            transcript.Name(new IPEndPoint(IPAddress.Loopback, peer.Port), name);
            peer.OnStunMessage = (sent, message, remote) => transcript.RecordPeer(name, sent, message, remote);
            return peer;
        }

        private RecordingTurnProxy NewProxy(IceTranscript transcript, string name, RecordingTurnProxy.Transport transport, TurnServer server, X509Certificate2 certificate = null) =>
            Track(new RecordingTurnProxy(transcript, name, transport, new IPEndPoint(IPAddress.Loopback, _serverPorts[server]), certificate));

        private T Track<T>(T disposable) where T : IDisposable
        {
            _disposables.Add(disposable);
            return disposable;
        }

        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 10)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > until)
                {
                    throw new TimeoutException($"Not {what} within {seconds} s.");
                }
                await Task.Delay(20);
            }
        }

        private readonly Dictionary<TurnServer, int> _serverPorts = new Dictionary<TurnServer, int>();

        /// <summary>Starts a TURN server on loopback, over UDP and TCP on the same port.</summary>
        private TurnServer StartTurnServer(string password = TURN_PASSWORD)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return StartTurnServer(FreePort(), password);
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    // The port went between the probe closing and the server binding it.
                }
            }
        }

        /// <summary>
        /// A port free for both UDP and TCP on loopback. Windows keeps ranges of ports, a few hundred wide, from
        /// one protocol or the other, so a port free for one may not be for the other. Each port tried is held
        /// until one is found, so that the next try is another port.
        /// </summary>
        private static int FreePort()
        {
            var held = new List<TcpListener>();
            try
            {
                for (int attempt = 0; attempt < 2000; attempt++)
                {
                    var tcp = new TcpListener(IPAddress.Loopback, 0);
                    tcp.Start();
                    held.Add(tcp);
                    int port = ((IPEndPoint)tcp.LocalEndpoint).Port;

                    try
                    {
                        using (new UdpClient(new IPEndPoint(IPAddress.Loopback, port)))
                        {
                            return port;
                        }
                    }
                    catch (SocketException)
                    {
                        // Kept from UDP.
                    }
                }

                throw new InvalidOperationException("No port on loopback is free for both UDP and TCP.");
            }
            finally
            {
                foreach (var listener in held)
                {
                    listener.Stop();
                }
            }
        }

        /// <summary>
        /// Starts a TURN server on the port of one that has stopped, as when a server restarts. The port is
        /// free once the server has stopped, but is given a moment if something takes it meanwhile.
        /// </summary>
        private async Task<TurnServer> StartTurnServerOnPort(int port)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return StartTurnServer(port, TURN_PASSWORD);
                }
                catch (SocketException) when (attempt < PORT_BIND_ATTEMPTS)
                {
                    await Task.Delay(100);
                }
            }
        }

        private TurnServer StartTurnServer(int port, string password)
        {
            var server = new TurnServer(new TurnServerConfig
            {
                ListenAddress = IPAddress.Loopback,
                Port = port,
                EnableTcp = true,
                EnableUdp = true,
                Username = TURN_USERNAME,
                Password = password,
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

            _serverPorts[server] = port;
            return Track(server);
        }

        /// <summary>
        /// The channel's clock in a test: it stands still until the test moves it on.
        /// </summary>
        private sealed class TestClock
        {
            private long _ticks = DateTime.UtcNow.Ticks;

            public Func<DateTime> Read => () => new DateTime(Interlocked.Read(ref _ticks), DateTimeKind.Utc);

            public DateTime Now => Read();

            public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, by.Ticks);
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
