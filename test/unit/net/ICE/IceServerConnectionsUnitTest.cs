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
using System.Linq;
using System.Net;
using System.Net.Sockets;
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
                IPAddress.Loopback, 0, null, null, onPacketReceived, isClosed);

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
                Assert.Equal(receiver.Key, connections.GetServerUri(receiver.Value));
                Assert.True(connections.IsReceiverFor(receiver.Key, receiver.Value));
                Assert.False(connections.IsReceiverFor(connections.Sockets.Keys.Single(x => x.Scheme == STUNSchemesEnum.turns), receiver.Value));
                Assert.Null(connections.GetServerUri(null));
            }
            finally
            {
                connections.Close("normal");
            }

            Assert.All(connections.Sockets.Values, x => Assert.Throws<ObjectDisposedException>(() => x.LocalEndPoint));
        }

        /// <summary>
        /// A channel with no servers has no connections, and nothing to start or close.
        /// </summary>
        [Fact]
        public void NoServersNoConnections()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var connections = new IceServerConnections(null, null, 0, null, null, (r, p, e, b) => { }, () => false);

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
                Assert.Equal(uri, connections.GetServerUri(answer.Receiver));

                isClosed = true;
                Assert.Equal(SocketError.Disconnecting, connections.Send(iceServer, message, false));
            }
            finally
            {
                connections.Close("normal");
                listener.Stop();
            }
        }
    }
}
