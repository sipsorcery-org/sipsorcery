//-----------------------------------------------------------------------------
// Filename: IceServerConnectionsUnitTest.cs
//
// Description: Unit tests for an RTP ICE channel's TCP and TLS connections to its
// STUN and TURN servers.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 28 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class IceServerConnectionsUnitTest
    {
        private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public IceServerConnectionsUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private static IceServerConnections Create(PacketReceivedDelegate onPacketReceived, Func<bool> isClosed, params string[] urls) =>
            new IceServerConnections(
                urls.Select(x => new RTCIceServer { urls = x }).ToList(),
                IPAddress.Loopback, 0, null, null, onPacketReceived, isClosed, () => DateTime.UtcNow);

        /// <summary>
        /// There's a socket for each server reached over TCP or TLS, one however often it's listed, and
        /// none for a server reached over UDP or a URL that can't be parsed. Only the TCP ones get a
        /// receiver, and only the once.
        /// </summary>
        [Fact]
        public void OneSocketForEachTcpOrTlsServer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var connections = Create((r, p, e, b) => { }, () => false,
                "stun:127.0.0.1:3478",
                "turn:127.0.0.1:3478?transport=tcp",
                "turn:127.0.0.1:3478?transport=tcp",
                "turns:127.0.0.1:5349",
                null);

            try
            {
                Assert.Equal(2, connections.Sockets.Count);
                Assert.Empty(connections.Receivers);

                Assert.True(connections.StartReceivers());
                Assert.False(connections.StartReceivers());

                var receiver = Assert.Single(connections.Receivers);
                Assert.Equal(STUNSchemesEnum.turn, receiver.Key.Scheme);
                Assert.True(connections.IsReceiverFor(receiver.Key, receiver.Value));
                Assert.False(connections.IsReceiverFor(connections.Sockets.Keys.Single(x => x.Scheme == STUNSchemesEnum.turns), receiver.Value));
                Assert.False(connections.IsReceiverFor(connections.Receivers.Keys.First(), null));
            }
            finally
            {
                connections.Close("normal");
            }

            Assert.All(connections.Sockets.Values, x => Assert.Throws<ObjectDisposedException>(() => x.LocalEndPoint));
        }

        /// <summary>
        /// The sockets have whatever port the system gives, not an even one as RTP's have. On Windows
        /// making the port even gave a new connection the one a connection just closed had, which a server
        /// that remembered the old one left unanswered.
        /// </summary>
        [Fact]
        public void SocketsArentHeldToEvenPorts()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var urls = Enumerable.Range(1, 20).Select(x => $"turns:127.0.0.1:{x}").ToArray();
            var connections = Create((r, p, e, b) => { }, () => false, urls);

            try
            {
                Assert.Equal(urls.Length, connections.Sockets.Count);
                Assert.Contains(connections.Sockets.Values, x => ((IPEndPoint)x.LocalEndPoint).Port % 2 != 0);
            }
            finally
            {
                connections.Close("normal");
            }
        }

        /// <summary>
        /// A channel with no servers has no connections, and nothing to start or close.
        /// </summary>
        [Fact]
        public void NoServersNoConnections()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var connections = new IceServerConnections(null, null, 0, null, null, (r, p, e, b) => { }, () => false, () => DateTime.UtcNow);

            Assert.Empty(connections.Sockets);
            Assert.False(connections.StartReceivers());
            Assert.Equal(0, connections.MediaPacketsDropped);
            connections.Close("normal");
        }

        /// <summary>
        /// The first send connects to the server. What the server sends back is passed on with the receiver
        /// it came by, which says which server that is. Nothing is sent once the channel has closed.
        /// </summary>
        [Fact]
        public async Task FirstSendConnectsAndTheAnswerIsPassedOn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var serverEndPoint = (IPEndPoint)listener.LocalEndpoint;
            var received = new TaskCompletionSource<(UdpReceiver Receiver, byte[] Packet)>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool isClosed = false;

            var connections = Create((r, p, e, b) => received.TrySetResult((r, b)), () => isClosed,
                $"turn:127.0.0.1:{serverEndPoint.Port}?transport=tcp");

            try
            {
                connections.StartReceivers();
                var uri = Assert.Single(connections.Sockets).Key;
                var iceServer = new IceServer(uri, 0, "user", "password") { ServerEndPoint = serverEndPoint };
                var message = new STUNMessage(STUNMessageTypesEnum.BindingRequest).ToByteBuffer(null, false);

                var accept = listener.AcceptTcpClientAsync();
                Assert.Equal(SocketError.Success, connections.Send(iceServer, message, false));

                Assert.Same(accept, await Task.WhenAny(accept, Task.Delay(_timeout)));
                using var server = await accept;
                server.ReceiveTimeout = (int)_timeout.TotalMilliseconds;

                var stream = server.GetStream();
                var got = new byte[message.Length];
                int count = 0;
                while (count < got.Length)
                {
                    int read = stream.Read(got, count, got.Length - count);
                    Assert.NotEqual(0, read);
                    count += read;
                }
                Assert.Equal(message, got);

                stream.Write(message, 0, message.Length);

                Assert.Same(received.Task, await Task.WhenAny(received.Task, Task.Delay(_timeout)));
                var answer = await received.Task;
                Assert.Equal(message, answer.Packet);
                Assert.True(connections.IsReceiverFor(uri, answer.Receiver));

                isClosed = true;
                Assert.Equal(SocketError.Disconnecting, connections.Send(iceServer, message, false));
            }
            finally
            {
                connections.Close("normal");
                listener.Stop();
            }
        }

        private static IceServer Server(IceServerConnections connections, int port)
        {
            var uri = Assert.Single(connections.Sockets).Key;
            return new IceServer(uri, 0, "user", "password") { ServerEndPoint = new IPEndPoint(IPAddress.Loopback, port) };
        }

        private static byte[] Message() => new STUNMessage(STUNMessageTypesEnum.BindingRequest).ToByteBuffer(null, false);

        private static async Task<bool> Until(Func<bool> condition)
        {
            var waited = Stopwatch.StartNew();
            while (!condition())
            {
                if (waited.Elapsed > _timeout)
                {
                    return false;
                }
                await Task.Delay(10);
            }
            return true;
        }

        /// <summary>Whether the far end has closed a connection, once what it sent first is read.</summary>
        private static bool IsClosed(Socket socket)
        {
            try
            {
                return socket.Poll(0, SelectMode.SelectRead) && socket.Receive(new byte[4096]) == 0;
            }
            catch (SocketException)
            {
                return true;
            }
        }

        private static async Task<byte[]> ReadAsync(Stream stream, int count)
        {
            var got = new byte[count];
            int read = 0;
            while (read < count)
            {
                var reading = stream.ReadAsync(got, read, count - read);
                Assert.Same(reading, await Task.WhenAny(reading, Task.Delay(_timeout)));
                int n = await reading;
                Assert.NotEqual(0, n);
                read += n;
            }
            return got;
        }

        /// <summary>
        /// A send doesn't wait for the connection: not for a server that accepts it and never answers the
        /// TLS handshake. Until December 2026 the first send did, with the channel's locks held.
        /// </summary>
        [Fact]
        public async Task SendDoesNotWaitForTheHandshake()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var now = DateTime.UtcNow;

            var connections = new IceServerConnections(
                new List<RTCIceServer> { new RTCIceServer { urls = $"turns:127.0.0.1:{port}" } },
                IPAddress.Loopback, 0, null, null, (r, p, e, b) => { }, () => false, () => now);

            try
            {
                var iceServer = Server(connections, port);
                var sending = Task.Run(() => (connections.Send(iceServer, Message(), false), connections.Send(iceServer, Message(), false)));

                Assert.True(await Task.WhenAny(sending, Task.Delay(_timeout)) == sending, "The send waited for the TLS handshake.");
                Assert.Equal((SocketError.Success, SocketError.Success), await sending);
                Assert.True(connections.IsConnecting(iceServer._uri, out bool timedOut));
                Assert.False(timedOut);

                now = now.AddSeconds(IceServerConnections.CONNECT_TIMEOUT_SECONDS + 1);
                Assert.True(connections.IsConnecting(iceServer._uri, out timedOut));
                Assert.True(timedOut);

                // An ICE restart that keeps the server waits for it afresh.
                connections.Restart(new[] { iceServer });
                Assert.True(connections.IsConnecting(iceServer._uri, out timedOut));
                Assert.False(timedOut);

                // One that doesn't ends the attempt, and the next send makes another.
                using var first = await listener.AcceptSocketAsync();
                connections.Restart(new IceServer[0]);
                Assert.False(connections.IsConnecting(iceServer._uri, out _));
                Assert.True(await Until(() => IsClosed(first)), "The first attempt wasn't ended.");
                Assert.Equal(SocketError.Success, connections.Send(iceServer, Message(), false));
                using var second = await listener.AcceptSocketAsync();
            }
            finally
            {
                connections.Close("normal");
                listener.Stop();
            }
        }

        /// <summary>
        /// What's sent while the connection is being made goes once it is, in order.
        /// </summary>
        [Fact]
        public async Task MessagesSentWhileConnectingGoInOrder()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            using var certificate = RtpIceChannelTlsCertificateUnitTest.CreateCertificate(dnsName: null, ipAddress: IPAddress.Loopback);
            using var finishHandshake = new ManualResetEventSlim(false);

            var connections = new IceServerConnections(
                new List<RTCIceServer> { new RTCIceServer { urls = $"turns:127.0.0.1:{port}" } },
                IPAddress.Loopback, 0, null, (sender, cert, chain, errors) => finishHandshake.Wait(_timeout),
                (r, p, e, b) => { }, () => false, () => DateTime.UtcNow);

            try
            {
                var iceServer = Server(connections, port);
                var messages = Enumerable.Range(0, 3).Select(_ => Message()).ToList();

                foreach (var message in messages)
                {
                    Assert.Equal(SocketError.Success, connections.Send(iceServer, message, false));
                }

                using var server = await listener.AcceptTcpClientAsync();
                using var tls = new SslStream(server.GetStream(), false);
                var handshake = tls.AuthenticateAsServerAsync(certificate);
                Assert.True(connections.IsConnecting(iceServer._uri, out _));

                finishHandshake.Set();
                await handshake;

                Assert.Equal(messages.SelectMany(x => x), await ReadAsync(tls, messages.Sum(x => x.Length)));
                Assert.False(connections.IsConnecting(iceServer._uri, out _));
            }
            finally
            {
                finishHandshake.Set();
                connections.Close("normal");
                listener.Stop();
            }
        }

        /// <summary>
        /// A connection that's refused is reported once, and the next send tries again, with a new socket as
        /// except on Windows .NET won't connect one again after a failed attempt.
        /// </summary>
        [Fact]
        public async Task ARefusedConnectionIsReportedOnceThenTriedAgain()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // A port with no socket on it. One that's bound but not listening refuses too, and couldn't be taken
            // by anything else, except on macOS, which drops the connection attempt and answers nothing.
            int port;
            using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                port = ((IPEndPoint)probe.LocalEndPoint).Port;
            }

            var connections = Create((r, p, e, b) => { }, () => false, $"turn:127.0.0.1:{port}?transport=tcp");

            try
            {
                connections.StartReceivers();
                var iceServer = Server(connections, port);

                Assert.Equal(SocketError.Success, connections.Send(iceServer, Message(), false));

                var error = SocketError.Success;
                Assert.True(await Until(() => connections.TryTakeFailure(iceServer._uri, out error)), "The refusal wasn't reported.");
                Assert.Equal(SocketError.ConnectionRefused, error);
                Assert.False(connections.TryTakeFailure(iceServer._uri, out _));

                using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                listener.Bind(new IPEndPoint(IPAddress.Loopback, port));
                listener.Listen(1);
                var message = Message();
                Assert.Equal(SocketError.Success, connections.Send(iceServer, message, false));

                Assert.True(await Until(() => listener.Poll(0, SelectMode.SelectRead)), "It wasn't tried again.");
                using var server = listener.Accept();
                using var stream = new NetworkStream(server, false);
                Assert.Equal(message, await ReadAsync(stream, message.Length));
            }
            finally
            {
                connections.Close("normal");
            }
        }

        /// <summary>
        /// A connection the server closes, or resets, is lost: every send after says so, until an ICE restart.
        /// The next send then makes a new one, and what the server sends on it is passed on, but nothing the
        /// restart replaced can send on it.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ALostConnectionIsMadeAgainByARestart(bool reset)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;

            var received = new TaskCompletionSource<UdpReceiver>(TaskCreationOptions.RunContinuationsAsynchronously);
            var connections = Create((r, p, e, b) => received.TrySetResult(r), () => false, $"turn:127.0.0.1:{port}?transport=tcp");

            try
            {
                connections.StartReceivers();
                var iceServer = Server(connections, port);
                var message = Message();
                Assert.True(connections.IsUsable(iceServer._uri));
                Assert.Equal(SocketError.Success, connections.Send(iceServer, message, false));

                var server = await listener.AcceptTcpClientAsync();
                await ReadAsync(server.GetStream(), message.Length);
                if (reset)
                {
                    server.Client.LingerState = new LingerOption(true, 0);
                }
                server.Close();

                Assert.True(await Until(() => connections.Send(iceServer, message, false) == SocketError.NotConnected), "The connection wasn't found to be lost.");
                Assert.Equal(SocketError.NotConnected, connections.Send(iceServer, message, false));
                Assert.False(listener.Pending());
                Assert.False(connections.IsUsable(iceServer._uri));

                var firstReceiver = Assert.Single(connections.Receivers).Value;
                iceServer.IsReplaced = true;
                connections.Restart(new IceServer[0]);

                var newServer = Server(connections, port);
                Assert.Equal(SocketError.Success, connections.Send(newServer, message, false));
                using var second = await listener.AcceptTcpClientAsync();
                Assert.Equal(message, await ReadAsync(second.GetStream(), message.Length));
                Assert.Equal(SocketError.NotConnected, connections.Send(iceServer, message, false));

                second.GetStream().Write(message, 0, message.Length);
                Assert.Same(received.Task, await Task.WhenAny(received.Task, Task.Delay(_timeout)));
                Assert.NotSame(firstReceiver, await received.Task);
                Assert.True(connections.IsReceiverFor(newServer._uri, await received.Task));
                Assert.False(connections.IsReceiverFor(newServer._uri, firstReceiver));
                Assert.True(firstReceiver.IsClosed);
            }
            finally
            {
                connections.Close("normal");
                listener.Stop();
            }
        }

        /// <summary>
        /// A server whose TLS handshake hangs doesn't hold up the others, and is given up on in time.
        /// </summary>
        [Fact]
        public async Task AHangingHandshakeDoesNotHoldUpTheOtherServers()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var hanging = new TcpListener(IPAddress.Loopback, 0);
            hanging.Start();
            var working = new TcpListener(IPAddress.Loopback, 0);
            working.Start();

            var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, new List<RTCIceServer>
            {
                new RTCIceServer { urls = $"turns:127.0.0.1:{((IPEndPoint)hanging.LocalEndpoint).Port}", username = "user", credential = "password" },
                new RTCIceServer { urls = $"turn:127.0.0.1:{((IPEndPoint)working.LocalEndpoint).Port}?transport=tcp", username = "user", credential = "password" }
            });

            try
            {
                channel.StartGathering();

                var accept = working.AcceptTcpClientAsync();
                Assert.Same(accept, await Task.WhenAny(accept, Task.Delay(_timeout)));
                using var client = await accept;
                await ReadAsync(client.GetStream(), STUNHeader.STUN_HEADER_LENGTH);

                var hangingServer = channel._gatherer.Resolver.IceServers.Values.Single(x => x._uri.Scheme == STUNSchemesEnum.turns);
                Assert.Equal(SocketError.Success, hangingServer.Error);

                var later = DateTime.UtcNow.AddSeconds(IceServerConnections.CONNECT_TIMEOUT_SECONDS + 1);
                channel.Clock = () => later;
                Assert.True(await Until(() => hangingServer.Error == SocketError.TimedOut), "The hanging server wasn't given up on.");
            }
            finally
            {
                channel.Close("normal");
                hanging.Stop();
                working.Stop();
            }
        }
    }
}
