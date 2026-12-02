//-----------------------------------------------------------------------------
// Filename: RTCDataChannelReliabilityTest.cs
//
// Description: Checks that a data channel's ordered and maxRetransmits settings
// change how its messages are delivered across a lossy path. Two peer
// connections are relayed through a TURN server, with a proxy in front of it
// that drops some of one peer's relayed datagrams.
//
// Remarks:
// Uses only the public WebRTC API so the same file builds against earlier
// versions of the library, where these settings were ignored.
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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Xunit;

// TurnServer is experimental; these tests use it as the relay.
#pragma warning disable SIPSORCERY001

namespace SIPSorcery.Net.IntegrationTests
{
    public class RTCDataChannelReliabilityTest
    {
        private const int MESSAGE_COUNT = 200;
        private const int DROP_EVERY = 10;
        private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(4);

        private readonly ILogger logger;

        public RTCDataChannelReliabilityTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Control: a reliable channel recovers every message the proxy drops.
        /// </summary>
        [Fact]
        public async Task ReliableChannelRecoversDroppedMessages()
        {
            var received = await SendAcrossLossyPathAsync(new RTCDataChannelInit());

            Assert.Equal(Enumerable.Range(1, MESSAGE_COUNT), received.OrderBy(n => n));
        }

        /// <summary>
        /// maxRetransmits: 0 means a message is sent once (RFC8831 6.1), so what the proxy drops
        /// stays lost instead of being retransmitted.
        /// </summary>
        [Fact]
        public async Task ZeroRetransmitChannelDoesNotRecoverDroppedMessages()
        {
            var received = await SendAcrossLossyPathAsync(new RTCDataChannelInit { ordered = false, maxRetransmits = 0 });

            int lost = MESSAGE_COUNT - received.Distinct().Count();
            logger.LogDebug("Received {Received} of {Sent}, {Lost} lost.", received.Count, MESSAGE_COUNT, lost);

            // Roughly one in DROP_EVERY is dropped; demand a clear share of that so a few late
            // retransmissions can't pass for loss.
            Assert.True(lost >= MESSAGE_COUNT / DROP_EVERY / 2, $"Only {lost} of {MESSAGE_COUNT} messages were lost; dropped messages were retransmitted.");
            Assert.Equal(received.Count, received.Distinct().Count());
        }

        /// <summary>
        /// An unordered channel delivers messages sent after a dropped one without waiting for its
        /// retransmission, so the retransmitted message arrives after them.
        /// </summary>
        [Fact]
        public async Task UnorderedChannelDoesNotHoldMessagesBehindADroppedOne()
        {
            var received = await SendAcrossLossyPathAsync(new RTCDataChannelInit { ordered = false });

            Assert.Equal(Enumerable.Range(1, MESSAGE_COUNT), received.OrderBy(n => n));
            int outOfOrder = received.Where((n, i) => i > 0 && n < received[i - 1]).Count();
            Assert.True(outOfOrder > 0, "Every message arrived in order, so later messages were held behind dropped ones.");
        }

        /// <summary>
        /// Opens a channel with the given settings from Alice to Bob, through a TURN server with
        /// a proxy that drops every DROP_EVERY'th datagram Alice relays once the channel is open,
        /// sends MESSAGE_COUNT numbered messages and returns the numbers Bob received, in order.
        /// </summary>
        private async Task<List<int>> SendAcrossLossyPathAsync(RTCDataChannelInit init)
        {
            int turnPort = GetFreeUdpPort();
            using var turn = new TurnServer(new TurnServerConfig
            {
                ListenAddress = IPAddress.Loopback,
                RelayAddress = IPAddress.Loopback,
                Port = turnPort,
                EnableTcp = false,
                Username = "user",
                Password = "password",
                Realm = "reliability-test"
            });
            turn.Start();

            using var proxy = new DroppingUdpProxy(new IPEndPoint(IPAddress.Loopback, turnPort), DROP_EVERY);

            var alice = new RTCPeerConnection(RelayOnly(proxy.Port));
            var bob = new RTCPeerConnection(RelayOnly(turnPort));

            try
            {
                var received = new ConcurrentQueue<int>();
                var lastArrival = DateTime.UtcNow;
                var bobOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                bob.ondatachannel += channel =>
                {
                    channel.onmessage += (_, _, data) =>
                    {
                        received.Enqueue(BitConverter.ToInt32(data, 0));
                        lastArrival = DateTime.UtcNow;
                    };
                    bobOpened.TrySetResult(true);
                };

                var dc = await alice.createDataChannel("reliability", init);
                var aliceOpened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                dc.onopen += () => aliceOpened.TrySetResult(true);

                var offer = await Task.Run(() => alice.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true }));
                await alice.setLocalDescription(offer);
                Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
                var answer = await Task.Run(() => bob.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = true }));
                await bob.setLocalDescription(answer);
                Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

                var opened = Task.WhenAll(aliceOpened.Task, bobOpened.Task);
                Assert.True(await Task.WhenAny(opened, Task.Delay(TimeSpan.FromSeconds(15))) == opened, "The data channel did not open through the TURN server.");

                // Bob's side has spoken once the channel is open on both ends (RFC8832 6), so
                // Alice's messages now go out with the channel's own settings.
                proxy.StartDropping();

                for (int n = 1; n <= MESSAGE_COUNT; n++)
                {
                    dc.send(BitConverter.GetBytes(n));
                    if (n % 10 == 0)
                    {
                        await Task.Delay(5);
                    }
                }

                lastArrival = DateTime.UtcNow;
                while (received.Count < MESSAGE_COUNT && DateTime.UtcNow - lastArrival < QuietPeriod)
                {
                    await Task.Delay(50);
                }

                Assert.True(proxy.Dropped > 0, "The proxy dropped nothing, so the test proves nothing.");
                return received.ToList();
            }
            finally
            {
                alice.close();
                bob.close();
            }
        }

        private static RTCConfiguration RelayOnly(int turnPort) => new RTCConfiguration
        {
            iceServers = new List<RTCIceServer>
            {
                new RTCIceServer { urls = $"turn:127.0.0.1:{turnPort}?transport=udp", username = "user", credential = "password" }
            },
            iceTransportPolicy = RTCIceTransportPolicy.relay
        };

        private static int GetFreeUdpPort()
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)probe.Client.LocalEndPoint).Port;
        }

        /// <summary>
        /// Forwards a TURN client's datagrams to a TURN server and back, dropping every nth
        /// datagram of relayed data (ChannelData or Send indications) once told to.
        /// </summary>
        private sealed class DroppingUdpProxy : IDisposable
        {
            private const ushort SEND_INDICATION = 0x0016;

            private readonly UdpClient _listener;
            private readonly IPEndPoint _turnServer;
            private readonly int _dropEvery;
            private readonly ConcurrentDictionary<IPEndPoint, UdpClient> _upstreams = new ConcurrentDictionary<IPEndPoint, UdpClient>();
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private int _relayedCount;
            private int _dropped;
            private volatile bool _dropping;

            public int Port { get; }

            public int Dropped => Volatile.Read(ref _dropped);

            public DroppingUdpProxy(IPEndPoint turnServer, int dropEvery)
            {
                _turnServer = turnServer;
                _dropEvery = dropEvery;
                _listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                Port = ((IPEndPoint)_listener.Client.LocalEndPoint).Port;
                _ = ForwardFromClientAsync();
            }

            public void StartDropping() => _dropping = true;

            private async Task ForwardFromClientAsync()
            {
                while (!_cts.IsCancellationRequested)
                {
                    UdpReceiveResult received;
                    try
                    {
                        received = await _listener.ReceiveAsync(_cts.Token);
                    }
                    catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException)
                    {
                        return;
                    }

                    if (_dropping && IsRelayedData(received.Buffer) && Interlocked.Increment(ref _relayedCount) % _dropEvery == 0)
                    {
                        Interlocked.Increment(ref _dropped);
                        continue;
                    }

                    var upstream = _upstreams.GetOrAdd(received.RemoteEndPoint, client =>
                    {
                        var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                        _ = ForwardToClientAsync(socket, client);
                        return socket;
                    });

                    await upstream.SendAsync(received.Buffer, _turnServer, _cts.Token);
                }
            }

            private async Task ForwardToClientAsync(UdpClient upstream, IPEndPoint client)
            {
                while (!_cts.IsCancellationRequested)
                {
                    try
                    {
                        var received = await upstream.ReceiveAsync(_cts.Token);
                        await _listener.SendAsync(received.Buffer, client, _cts.Token);
                    }
                    catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException)
                    {
                        return;
                    }
                }
            }

            private static bool IsRelayedData(byte[] datagram) =>
                datagram.Length >= 2 &&
                ((datagram[0] & 0xC0) == 0x40 || ((datagram[0] << 8) | datagram[1]) == SEND_INDICATION);

            public void Dispose()
            {
                _cts.Cancel();
                _listener.Dispose();
                foreach (var upstream in _upstreams.Values)
                {
                    upstream.Dispose();
                }
            }
        }
    }
}
