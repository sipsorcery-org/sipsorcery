//-----------------------------------------------------------------------------
// Filename: RtpIceChannelTransactionIdUnitTest.cs
//
// Description: Tests for the STUN requests an RtpIceChannel sends once it's
// connected. Each check for consent has a transaction ID of its own (RFC 7675
// Section 5.1), and so does a TURN Create Permission refresh (RFC 8489 Section
// 5), which used to go out with the ID of a check on the pair. And for Send,
// which reads the pair in use once, as a renomination can move it from another
// thread while it runs.
//
// The TURN server is SIPSorcery's own, on loopback, and the remote peer's socket
// is a FakeIcePeer.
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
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
    public class RtpIceChannelTransactionIdUnitTest : IDisposable
    {
        private const string TURN_USERNAME = "user";
        private const string TURN_PASSWORD = "password";
        private const string PEER_USER = "peer";
        private const string PEER_PASSWORD = "peerpasswordpeerpassword";

        /// <summary>
        /// How many times a TURN server start is tried on a free port, which something else can take
        /// between the probe that found it and the server binding it.
        /// </summary>
        private const int PORT_BIND_ATTEMPTS = 10;

        private readonly Microsoft.Extensions.Logging.ILogger logger;
        private readonly List<IDisposable> _disposables = new List<IDisposable>();

        public RtpIceChannelTransactionIdUnitTest(Xunit.Abstractions.ITestOutputHelper output)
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
        /// Checks for consent on the pair in use that go unanswered each have a transaction ID of their
        /// own: RFC 7675 Section 5.1 says each check for consent has a new one and is sent once. One
        /// that wasn't answered used to be sent again with the same ID every 3 s until one was.
        /// </summary>
        [Fact]
        public async Task UnansweredConsentChecksEachHaveATransactionIdOfTheirOwn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(iceServers: null, RTCIceTransportPolicy.all);
            var peer = Track(new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD));

            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => IsConnectedTo(channel, peer), "connected");

            peer.AnswerDelay = (_, _) => -1;
            int before = peer.Checks.Count;

            for (int i = 0; i < 3; i++)
            {
                channel.SendCheckOnConnectedPair(channel.NominatedEntry, channel._connectivityChecksTimer);
            }
            await WaitFor(() => peer.Checks.Count >= before + 3, "three checks for consent received");

            var ids = peer.Checks.Skip(before).Select(TransactionId).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
        }

        /// <summary>
        /// An answer to a check for consent that comes after a later check has been sent still counts:
        /// "a response might be for a previous request" (RFC 7675 Section 5.1). The pair keeps its
        /// recent transaction IDs, so a new ID for each check doesn't lose the answers to earlier ones.
        /// </summary>
        [Fact]
        public async Task ALateAnswerToAnEarlierConsentCheckStillCounts()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(iceServers: null, RTCIceTransportPolicy.all);
            var peer = Track(new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD));

            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => IsConnectedTo(channel, peer), "connected");

            var entry = channel.NominatedEntry;
            peer.AnswerDelay = (_, _) => -1;
            int before = peer.Checks.Count;

            channel.SendCheckOnConnectedPair(entry, channel._connectivityChecksTimer);
            channel.SendCheckOnConnectedPair(entry, channel._connectivityChecksTimer);
            await WaitFor(() => peer.Checks.Count >= before + 2, "two checks for consent received");

            var earlier = peer.Checks.Skip(before).First();
            var from = peer.CheckSources.Skip(before).First();
            Assert.NotEqual(entry.RequestTransactionID, TransactionId(earlier));

            int answered = entry.ResponsesReceived;
            peer.AnswerCheck(earlier, from, 0);

            await WaitFor(() => entry.ResponsesReceived > answered, "the late answer taken");
            Assert.Equal(RTCIceConnectionState.connected, channel.IceConnectionState);
            Assert.True(DateTime.UtcNow.Subtract(entry.LastConnectedResponseAt).TotalSeconds < 5);
        }

        /// <summary>
        /// The Create Permission that refreshes the permission for the pair in use, sent 4 minutes after
        /// the last, is a request of its own, with a transaction ID of its own (RFC 8489 Section 5). It
        /// used to take the pair's ID, which the next check for consent then went out with: one ID for a
        /// request to the TURN server and a request to the remote peer. The server's answer still reaches
        /// the pair, which records the permission.
        /// </summary>
        [Fact]
        public async Task TurnPermissionRefreshHasATransactionIdOfItsOwn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (_, port) = StartTurnServer();
            var iceServers = new List<RTCIceServer>
            {
                new RTCIceServer { urls = $"turn:127.0.0.1:{port}", username = TURN_USERNAME, credential = TURN_PASSWORD }
            };
            var channel = NewChannel(iceServers, RTCIceTransportPolicy.relay);
            var peer = Track(new FakeIcePeer(channel, PEER_USER, PEER_PASSWORD));

            channel.AddRemoteCandidate(peer.Candidate());
            await WaitFor(() => IsConnectedTo(channel, peer) && channel.NominatedEntry.LocalCandidate.type == RTCIceCandidateType.relay,
                "connected through the relay");

            var refreshes = new ConcurrentQueue<STUNMessage>();
            channel.OnStunMessageSent += (message, to, relayed) =>
            {
                if (message.Header.MessageType == STUNMessageTypesEnum.CreatePermission)
                {
                    refreshes.Enqueue(message);
                }
            };

            // The TURN server's clock is moved on to when the permission is due for a refresh; the channel's
            // isn't, so that the pair in use isn't out of consent.
            var entry = channel.NominatedEntry;
            var grantedAt = entry.TurnPermissionsResponseAt;
            entry.LocalCandidate.IceServer.Clock = () => DateTime.UtcNow.AddSeconds(RtpIceChannel.REFRESH_PERMISSION_PERIOD + 1);

            await WaitFor(() => !refreshes.IsEmpty, "the permission refreshed");
            await WaitFor(() => entry.TurnPermissionsResponseAt > grantedAt, "the refresh answered");

            int before = peer.Checks.Count;
            channel.SendCheckOnConnectedPair(entry, channel._connectivityChecksTimer);
            await WaitFor(() => peer.Checks.Count > before, "a check for consent after the refresh");

            var refreshIds = refreshes.Select(TransactionId).ToList();
            Assert.DoesNotContain(peer.Checks, check => refreshIds.Contains(TransactionId(check)));
            Assert.Equal(RTCIceConnectionState.connected, channel.IceConnectionState);
        }

        /// <summary>
        /// Send reads the pair in use once. A renomination moves it from another thread, here between a
        /// relayed pair and a direct one to the same remote end point, and Send used to read it again for
        /// each thing it needed: a pair read after the check that it's relayed could be the direct one,
        /// with no TURN server, and that threw.
        /// </summary>
        [Fact]
        public async Task SendWhileThePairInUseMovesUsesOnePairThroughout()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var turnServer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            var remoteEndPoint = (IPEndPoint)remote.Client.LocalEndPoint;

            var channel = NewChannel(iceServers: null, RTCIceTransportPolicy.all, startGathering: false);

            STUNUri.TryParse("turn:127.0.0.1", out var uri);
            var iceServer = new IceServer(uri, 0, TURN_USERNAME, TURN_PASSWORD)
            {
                ServerEndPoint = (IPEndPoint)turnServer.Client.LocalEndPoint
            };
            iceServer.Allocation.Host = channel;
            var relayCandidate = new RTCIceCandidate(RTCIceProtocol.udp, IPAddress.Loopback, 50000, RTCIceCandidateType.relay) { IceServer = iceServer };
            var hostCandidate = new RTCIceCandidate(RTCIceProtocol.udp, IPAddress.Loopback, 50001, RTCIceCandidateType.host);
            var remoteCandidate = new RTCIceCandidate(RTCIceProtocol.udp, IPAddress.Loopback, (ushort)remoteEndPoint.Port, RTCIceCandidateType.host);
            remoteCandidate.SetDestinationEndPoint(remoteEndPoint);

            var relayed = new ChecklistEntry(relayCandidate, remoteCandidate, true);
            var direct = new ChecklistEntry(hostCandidate, remoteCandidate, true);
            var nominatedEntry = typeof(RtpIceChannel).GetProperty(nameof(RtpIceChannel.NominatedEntry));

            var media = new byte[20];
            media[0] = 0x80;

            var errors = new ConcurrentQueue<Exception>();
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

            var renominate = Task.Run(() =>
            {
                bool relay = true;
                while (!stop.IsCancellationRequested)
                {
                    nominatedEntry.SetValue(channel, relay ? relayed : direct);
                    relay = !relay;
                }
            });

            var send = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        channel.Send(RTPChannelSocketsEnum.RTP, remoteEndPoint, media);
                    }
                    catch (Exception excp)
                    {
                        errors.Enqueue(excp);
                    }
                }
            });

            await Task.WhenAll(renominate, send);

            Assert.True(errors.IsEmpty, $"Send threw {errors.Count} times, first: {errors.FirstOrDefault()}");
        }

        private RtpIceChannel NewChannel(List<RTCIceServer> iceServers, RTCIceTransportPolicy policy, bool startGathering = true)
        {
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, iceServers, policy);
            _disposables.Add(new Closer(channel));
            channel.IsController = true;
            channel.SetRemoteCredentials(PEER_USER, PEER_PASSWORD);
            if (startGathering)
            {
                channel.StartGathering();
            }
            return channel;
        }

        private T Track<T>(T disposable) where T : IDisposable
        {
            _disposables.Add(disposable);
            return disposable;
        }

        private static string TransactionId(STUNMessage message) => Encoding.ASCII.GetString(message.Header.TransactionId);

        private static bool IsConnectedTo(RtpIceChannel channel, FakeIcePeer peer) =>
            channel.IceConnectionState == RTCIceConnectionState.connected &&
            channel.NominatedEntry?.RemoteCandidate.DestinationEndPoint?.Port == peer.Port;

        /// <summary>
        /// Waits for a condition. The TURN permission is refreshed on a 2 s timer, so a wait for a
        /// refresh needs a few seconds.
        /// </summary>
        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 10)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                if (DateTime.UtcNow > until)
                {
                    throw new TimeoutException($"Not {what} within {seconds} s.");
                }
                await Task.Delay(50);
            }
        }

        private (TurnServer server, int port) StartTurnServer()
        {
            for (int attempt = 1; ; attempt++)
            {
                int port;
                using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                {
                    port = ((IPEndPoint)probe.Client.LocalEndPoint).Port;
                }

                var server = new TurnServer(new TurnServerConfig
                {
                    ListenAddress = IPAddress.Loopback,
                    Port = port,
                    EnableTcp = false,
                    EnableUdp = true,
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
                    // The port went between the probe closing and the server binding it. Start sets its
                    // running flag before binding, so the instance can't be started again.
                    try { server.Dispose(); } catch { }
                }
            }
        }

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
