//-----------------------------------------------------------------------------
// Filename: RtpIceChannelServerRetransmitUnitTest.cs
//
// Description: Tests for when an RtpIceChannel, gathering, sends its request to a
// STUN or TURN server again, and when it gives up on a server that doesn't answer
// (RFC 8489 Section 6.2). The server is a socket of the test's that doesn't
// answer, and the channel's clock stands still unless the test moves it.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 01 Jan 2027  Claude          Created.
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
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelServerRetransmitUnitTest : IDisposable
    {
        /// <summary>Several ticks of the 50 ms timer that checks the servers.</summary>
        private static readonly TimeSpan SEVERAL_TICKS = TimeSpan.FromMilliseconds(400);

        private readonly Microsoft.Extensions.Logging.ILogger logger;
        private readonly ConcurrentQueue<byte[]> _requests = new ConcurrentQueue<byte[]>();
        private readonly ConcurrentStack<IDisposable> _disposables = new ConcurrentStack<IDisposable>();
        private long _clock = DateTime.UtcNow.Ticks;

        public RtpIceChannelServerRetransmitUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        public void Dispose()
        {
            // The last made first.
            while (_disposables.TryPop(out var disposable))
            {
                disposable.Dispose();
            }
        }

        /// <summary>
        /// Over UDP a request is sent again after 500 ms, and then twice as long each time, with the same
        /// transaction ID (RFC 8489 Section 6.2.1). Before, it was sent every 50 ms. Gathering gives up on
        /// the server after 5 s.
        /// </summary>
        [Theory]
        [InlineData("stun")]
        [InlineData("turn")]
        public async Task UnansweredRequestBacksOffOverUdp(string scheme)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel($"{scheme}:127.0.0.1:{StartUdpServer()}");
            await WaitFor(() => _requests.Count == 1, "the request sent");

            int now = 0;
            int expected = 1;
            foreach (int due in new[] { 500, 1500, 3500 })
            {
                Advance(due - 1 - now);
                await Task.Delay(SEVERAL_TICKS);
                Assert.Equal(expected, _requests.Count);

                Advance(1);
                now = due;
                expected++;
                await WaitFor(() => _requests.Count == expected, $"the request sent again at {due} ms");
            }

            Advance(4999 - now);
            await Task.Delay(SEVERAL_TICKS);
            Assert.Equal(4, _requests.Count);
            Assert.Equal(RTCIceGatheringState.gathering, channel.IceGatheringState);

            Advance(1);
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");
            Assert.Equal(SocketError.TimedOut, channel._gatherer.Resolver.IceServers.Values.Single().Error);
            Assert.Equal(4, _requests.Count);
            Assert.Single(_requests.Select(TransactionID).Distinct());
        }

        /// <summary>
        /// Over TCP, which delivers it, a request is sent once (RFC 8489 Section 6.2.2), and the server has
        /// the same time to answer it.
        /// </summary>
        [Fact]
        public async Task UnansweredRequestIsSentOnceOverTcp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel($"turn:127.0.0.1:{StartTcpServer(_ => { })}?transport=tcp");
            await WaitFor(() => _requests.Count == 1, "the request sent");
            await Task.Delay(SEVERAL_TICKS);

            Advance(4999);
            await Task.Delay(SEVERAL_TICKS);
            Assert.Single(_requests);
            Assert.Equal(RTCIceGatheringState.gathering, channel.IceGatheringState);

            Advance(1);
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");
            Assert.Equal(SocketError.TimedOut, channel._gatherer.Resolver.IceServers.Values.Single().Error);
            Assert.Single(_requests);
        }

        /// <summary>
        /// A server that closes the connection without answering is given up on there and then, as the
        /// request on it isn't sent again. The clock doesn't move.
        /// </summary>
        [Fact]
        public async Task LostConnectionIsNotWaitedFor()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel($"turn:127.0.0.1:{StartTcpServer(x => x.Dispose())}?transport=tcp");

            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");
            Assert.Equal(SocketError.NotConnected, channel._gatherer.Resolver.IceServers.Values.Single().Error);
        }

        /// <summary>
        /// An ICE restart goes on with an Allocate that hasn't been answered, and gives it its 5 s over again,
        /// however long ago it was first sent.
        /// </summary>
        [Theory]
        [InlineData(false, 2)]
        [InlineData(true, 1)]
        public async Task RestartGivesAnUnansweredRequestItsTimeAgain(bool tcp, int expectedRequests)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel(tcp ?
                $"turn:127.0.0.1:{StartTcpServer(_ => { })}?transport=tcp" :
                $"turn:127.0.0.1:{StartUdpServer()}");
            await WaitFor(() => _requests.Count == 1, "the request sent");
            await Task.Delay(SEVERAL_TICKS);

            // A moment before the 500 ms the request would be sent again at.
            Advance(499);
            channel.Restart();
            await WaitFor(() => _requests.Count == expectedRequests, "the request sent again over UDP");

            Advance(4999);
            await Task.Delay(SEVERAL_TICKS);
            Assert.Equal(RTCIceGatheringState.gathering, channel.IceGatheringState);
            Assert.Single(_requests.Select(TransactionID).Distinct());

            Advance(1);
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");
        }

        /// <summary>
        /// A pair connects while a server hasn't answered. The server still has its 5 s, and gathering completes
        /// once it's been given up on. Before, the server's checks stopped when the pair connected, and the
        /// gathering state never changed.
        /// </summary>
        [Fact]
        public async Task GatheringCompletesAfterConnecting()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = NewChannel($"stun:127.0.0.1:{StartUdpServer()}");
            channel.IsController = true;
            channel.SetRemoteCredentials("peer", "peerpasswordpeerpassword");
            var peer = Track(new FakeIcePeer(channel, "peer", "peerpasswordpeerpassword"));
            channel.AddRemoteCandidate(peer.Candidate());

            await WaitFor(() => channel.IceConnectionState == RTCIceConnectionState.connected, "connected");
            await Task.Delay(SEVERAL_TICKS);
            Assert.Equal(RTCIceGatheringState.gathering, channel.IceGatheringState);

            Advance(5000);
            await WaitFor(() => channel.IceGatheringState == RTCIceGatheringState.complete, "gathering complete");
            Assert.Equal(RTCIceConnectionState.connected, channel.IceConnectionState);
        }

        private static string TransactionID(byte[] request) => BitConverter.ToString(request, 8, 12);

        private void Advance(int milliseconds) => Interlocked.Add(ref _clock, TimeSpan.FromMilliseconds(milliseconds).Ticks);

        private T Track<T>(T disposable) where T : IDisposable
        {
            _disposables.Push(disposable);
            return disposable;
        }

        private RtpIceChannel NewChannel(string url)
        {
            var servers = new List<RTCIceServer> { new RTCIceServer { urls = url, username = "user", credential = "password" } };
            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, servers);
            channel.Clock = () => new DateTime(Interlocked.Read(ref _clock), DateTimeKind.Utc);
            Track(new Closer(channel));
            channel.StartGathering();
            return channel;
        }

        private int StartUdpServer()
        {
            var server = Track(new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)));
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    _requests.Enqueue((await server.ReceiveAsync()).Buffer);
                }
            });
            return ((IPEndPoint)server.Client.LocalEndPoint).Port;
        }

        /// <param name="onRequest">Called with the connection when something has been received on it.</param>
        private int StartTcpServer(Action<NetworkStream> onRequest)
        {
            var listener = Track(new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp));
            listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            listener.Listen(1);
            _ = Task.Run(async () =>
            {
                var client = Track(new NetworkStream(await listener.AcceptAsync(), ownsSocket: true));
                var buffer = new byte[2048];
                int length;
                while ((length = await client.ReadAsync(buffer, 0, buffer.Length)) > 0)
                {
                    // Requests sent together would be read together: each is told by its header's length.
                    for (int i = 0; i < length; i += 20 + (buffer[i + 2] << 8 | buffer[i + 3]))
                    {
                        _requests.Enqueue(buffer.Skip(i).Take(20).ToArray());
                    }
                    onRequest(client);
                }
            });
            return ((IPEndPoint)listener.LocalEndPoint).Port;
        }

        private static async Task WaitFor(Func<bool> condition, string what, int seconds = 10)
        {
            var until = DateTime.UtcNow.AddSeconds(seconds);
            while (!condition())
            {
                Assert.True(DateTime.UtcNow < until, $"Not {what} within {seconds} s.");
                await Task.Delay(20);
            }
        }

        /// <summary>Closes a channel when the test is done.</summary>
        private sealed class Closer : IDisposable
        {
            private readonly RtpIceChannel _channel;

            public Closer(RtpIceChannel channel) => _channel = channel;

            public void Dispose() => _channel.Close("normal");
        }
    }
}
