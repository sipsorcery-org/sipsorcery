//-----------------------------------------------------------------------------
// Filename: RTCDataChannelReliabilityTest.cs
//
// Description: Checks that a data channel's ordered and maxRetransmits settings
// change how its messages are delivered across a lossy path and across an
// outage. Two peer connections are relayed through a TURN server, with a proxy
// in front of it that drops some of one peer's relayed datagrams, or all
// relayed datagrams both ways while the outage lasts.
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

        /// <summary>
        /// Few enough to go out in one SCTP burst, and to all be sent during the outage even if the
        /// sender stalls and they go one per retransmission timeout, which doubles each time.
        /// </summary>
        private const int OUTAGE_MESSAGE_COUNT = 3;

        private static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(4);
        private static readonly TimeSpan Outage = TimeSpan.FromSeconds(5);

        /// <summary>
        /// Long enough after an outage for a retransmission with a backed off RTO to arrive.
        /// </summary>
        private static readonly TimeSpan OutageQuietPeriod = TimeSpan.FromSeconds(8);

        /// <summary>
        /// Limit on the waits for a message to arrive or be put on the wire. Short enough that an
        /// outage extended by it still ends before ICE gives up on the connection.
        /// </summary>
        private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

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
        /// Messages sent on a maxRetransmits: 0 channel while the path is down are sent once and
        /// lost, not delivered when the path comes back (issue 1502). Only the messages sent before
        /// and after the outage arrive.
        /// </summary>
        [Fact]
        public async Task ZeroRetransmitChannelDropsMessagesSentDuringAnOutage()
        {
            var received = await SendAcrossOutageAsync(new RTCDataChannelInit { ordered = false, maxRetransmits = 0 });

            Assert.Equal(new[] { 1, OUTAGE_MESSAGE_COUNT + 2 }, received.OrderBy(n => n));
        }

        /// <summary>
        /// Control: a reliable channel delivers the messages sent during an outage once the path
        /// is back, which shows the outage cut the path and the connection recovered from it.
        /// </summary>
        [Fact]
        public async Task ReliableChannelDeliversMessagesSentDuringAnOutage()
        {
            var received = await SendAcrossOutageAsync(new RTCDataChannelInit());

            Assert.Equal(Enumerable.Range(1, OUTAGE_MESSAGE_COUNT + 2), received.OrderBy(n => n));
        }

        /// <summary>
        /// Sends MESSAGE_COUNT numbered messages while the proxy drops every DROP_EVERY'th
        /// datagram Alice relays, and returns the numbers Bob received, in order.
        /// </summary>
        private Task<List<int>> SendAcrossLossyPathAsync(RTCDataChannelInit init) =>
            SendAcrossProxyAsync(init, QuietPeriod, async (dc, proxy, _) =>
            {
                proxy.StartDropping(DROP_EVERY);

                for (int n = 1; n <= MESSAGE_COUNT; n++)
                {
                    dc.send(BitConverter.GetBytes(n));
                    if (n % 10 == 0)
                    {
                        await Task.Delay(5);
                    }
                }

                return MESSAGE_COUNT;
            });

        /// <summary>
        /// Sends message 1, then OUTAGE_MESSAGE_COUNT messages while the proxy drops all relayed
        /// data both ways for the Outage period, then one more once the path is back, and returns
        /// the numbers Bob received, in order.
        /// </summary>
        /// <remarks>
        /// maxRetransmits limits how often a message is resent, not how long it can wait to be sent
        /// the first time. Once the SCTP retransmission timer (1s at least) expires, new messages
        /// wait in the send queue, and any still there when the path comes back are rightly
        /// delivered. So the outage messages go back to back, well inside the timer, and the outage
        /// period only starts once they have all left the queue.
        /// </remarks>
        private Task<List<int>> SendAcrossOutageAsync(RTCDataChannelInit init) =>
            SendAcrossProxyAsync(init, OutageQuietPeriod, async (dc, proxy, received) =>
            {
                int n = 0;
                dc.send(BitConverter.GetBytes(++n));
                Assert.True(await WaitForAsync(() => !received.IsEmpty), "The message sent before the outage did not arrive.");

                // Time for its acknowledgement to get back to Alice.
                await Task.Delay(500);

                proxy.StartOutage();

                for (int i = 0; i < OUTAGE_MESSAGE_COUNT; i++)
                {
                    dc.send(BitConverter.GetBytes(++n));
                }

                if (!await WaitForAsync(() => dc.bufferedAmount == 0))
                {
                    logger.LogWarning("{Buffered} bytes were still waiting to be sent for the first time during the outage.", dc.bufferedAmount);
                }

                await Task.Delay(Outage);

                proxy.EndOutage();
                logger.LogDebug("Outage ended, {Dropped} relayed datagrams dropped.", proxy.Dropped);

                dc.send(BitConverter.GetBytes(++n));
                return n;
            });

        /// <summary>
        /// Waits for a condition, for no longer than SendTimeout. Returns whether it was met.
        /// </summary>
        private static async Task<bool> WaitForAsync(Func<bool> condition)
        {
            var waitEnds = DateTime.UtcNow + SendTimeout;
            while (!condition())
            {
                if (DateTime.UtcNow >= waitEnds)
                {
                    return false;
                }

                await Task.Delay(20);
            }

            return true;
        }

        /// <summary>
        /// Opens a channel with the given settings from Alice to Bob, through a TURN server with
        /// a proxy in front of it for Alice, then runs the sends. Returns the numbers Bob received,
        /// in order, once all the messages sent have arrived or nothing has for the quiet period.
        /// </summary>
        /// <param name="sendAsync">Sends numbered messages on the open channel, using the proxy to
        /// drop datagrams and the queue of numbers Bob has received so far, and returns how many it
        /// sent.</param>
        private async Task<List<int>> SendAcrossProxyAsync(
            RTCDataChannelInit init,
            TimeSpan quietPeriod,
            Func<RTCDataChannel, DroppingUdpProxy, ConcurrentQueue<int>, Task<int>> sendAsync)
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

            using var proxy = new DroppingUdpProxy(new IPEndPoint(IPAddress.Loopback, turnPort));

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
                int sent = await sendAsync(dc, proxy, received);

                lastArrival = DateTime.UtcNow;
                while (received.Count < sent && DateTime.UtcNow - lastArrival < quietPeriod)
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
        /// Forwards a TURN client's datagrams to a TURN server and back. Once told to, it drops
        /// every nth datagram of relayed data (ChannelData or Send indications) the client sends,
        /// or all relayed data both ways for an outage.
        /// </summary>
        private sealed class DroppingUdpProxy : IDisposable
        {
            private const ushort SEND_INDICATION = 0x0016;
            private const ushort DATA_INDICATION = 0x0017;

            private readonly UdpClient _listener;
            private readonly IPEndPoint _turnServer;
            private readonly ConcurrentDictionary<IPEndPoint, UdpClient> _upstreams = new ConcurrentDictionary<IPEndPoint, UdpClient>();
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private int _relayedCount;
            private int _dropped;
            private volatile int _dropEvery;
            private volatile bool _outage;

            public int Port { get; }

            public int Dropped => Volatile.Read(ref _dropped);

            public DroppingUdpProxy(IPEndPoint turnServer)
            {
                _turnServer = turnServer;
                _listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                Port = ((IPEndPoint)_listener.Client.LocalEndPoint).Port;
                _ = ForwardFromClientAsync();
            }

            public void StartDropping(int dropEvery) => _dropEvery = dropEvery;

            public void StartOutage() => _outage = true;

            public void EndOutage() => _outage = false;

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

                    if (IsRelayedData(received.Buffer, SEND_INDICATION))
                    {
                        int dropEvery = _dropEvery;
                        if (_outage || (dropEvery > 0 && Interlocked.Increment(ref _relayedCount) % dropEvery == 0))
                        {
                            Interlocked.Increment(ref _dropped);
                            continue;
                        }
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

                        if (_outage && IsRelayedData(received.Buffer, DATA_INDICATION))
                        {
                            Interlocked.Increment(ref _dropped);
                            continue;
                        }

                        await _listener.SendAsync(received.Buffer, client, _cts.Token);
                    }
                    catch (Exception ex) when (ex is OperationCanceledException || ex is ObjectDisposedException || ex is SocketException)
                    {
                        return;
                    }
                }
            }

            /// <summary>
            /// Whether a datagram is ChannelData or the given STUN indication, which carry relayed data.
            /// </summary>
            private static bool IsRelayedData(byte[] datagram, ushort indication) =>
                datagram.Length >= 2 &&
                ((datagram[0] & 0xC0) == 0x40 || ((datagram[0] << 8) | datagram[1]) == indication);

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
