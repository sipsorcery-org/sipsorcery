//-----------------------------------------------------------------------------
// Filename: WebRTCWebSocketPeerAspNetTest.cs
//
// Description: Checks the WebRTCWebSocketPeerAspNet signalling helper over a
// loopback web socket. Without KeepOpen signalling ends once the peer
// connection is up. With it the web socket stays open, carries a
// renegotiation from the remote party, and closes cleanly.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 18 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using static SIPSorcery.Net.IntegrationTests.SignallingTestClient;

namespace SIPSorcery.Net.IntegrationTests
{
    public class WebRTCWebSocketPeerAspNetTest
    {
        public WebRTCWebSocketPeerAspNetTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// By default signalling ends once the peer connection is up: the web socket is dropped and
        /// Run returns.
        /// </summary>
        [Fact]
        public async Task WithoutKeepOpenTheWebSocketIsDroppedOnceConnected()
        {
            using var session = await Session.CreateAsync(new WebRTCWebSocketPeerOptions());

            var run = session.Server.Run();
            await session.ConnectAsync();

            await WithTimeout(run);
            await WithTimeout(session.Client.Closed);
            Assert.NotEqual(WebSocketState.Open, session.ServerSocket.State);
            Assert.Empty(session.Exceptions);
        }

        /// <summary>
        /// With KeepOpen the web socket stays open once the peer connection is up. Pings keep coming,
        /// and an offer from the remote party, sent in two frames, is answered. Closing the peer
        /// connection then ends signalling.
        /// </summary>
        [Fact]
        public async Task KeepOpenCarriesARenegotiationFromTheRemoteParty()
        {
            using var session = await Session.CreateAsync(new WebRTCWebSocketPeerOptions
            {
                KeepOpen = true,
                PingInterval = TimeSpan.FromMilliseconds(100),
            });

            var run = session.Server.Run();
            await session.ConnectAsync();

            // Signalling goes on past the connection.
            await WithTimeout(session.Client.NextAsync(m => m == "ping"));
            Assert.False(run.IsCompleted);

            await session.Client.RenegotiateAsync(session.Bob);
            var serverPc = session.Server.RTCPeerConnection;
            Assert.Equal(RTCSignalingState.stable, serverPc.signalingState);
            Assert.Equal(RTCPeerConnectionState.connected, serverPc.connectionState);

            serverPc.close();

            await WithTimeout(run);
            await WithTimeout(session.Client.Closed);
            Assert.Empty(session.Exceptions);
        }

        /// <summary>
        /// With KeepOpen, a close from the remote party ends signalling. It gets a close in reply, so
        /// the close is clean at both ends, and Run returns.
        /// </summary>
        [Fact]
        public async Task KeepOpenWebSocketClosedByTheRemotePartyClosesCleanly()
        {
            using var session = await Session.CreateAsync(new WebRTCWebSocketPeerOptions { KeepOpen = true });

            var run = session.Server.Run();
            await session.ConnectAsync();

            await session.ClientSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);

            await WithTimeout(session.Client.Closed);
            await WithTimeout(run);
            Assert.Equal(WebSocketState.Closed, session.ClientSocket.State);
            Assert.Equal(WebSocketCloseStatus.NormalClosure, session.ClientSocket.CloseStatus);
            Assert.Equal(WebSocketState.Closed, session.ServerSocket.State);
            Assert.Empty(session.Exceptions);
        }

        /// <summary>
        /// Cancelling Run's token ends signalling and drops the web socket, and leaves the peer
        /// connection as it is.
        /// </summary>
        [Fact]
        public async Task CancellingRunEndsSignallingAndLeavesThePeerConnection()
        {
            using var session = await Session.CreateAsync(new WebRTCWebSocketPeerOptions { KeepOpen = true });
            using var cts = new CancellationTokenSource();

            var run = session.Server.Run(cts.Token);
            await session.ConnectAsync();

            cts.Cancel();

            await WithTimeout(run);
            await WithTimeout(session.Client.Closed);
            Assert.Equal(RTCPeerConnectionState.connected, session.Server.RTCPeerConnection.connectionState);
            Assert.Empty(session.Exceptions);
        }

        /// <summary>
        /// The constructor's keepalive parameter keeps the web socket open, pinging every
        /// KeepAliveTime, as KeepOpen and PingInterval do.
        /// </summary>
        [Fact]
        public async Task KeepaliveParameterKeepsTheWebSocketOpenAndPings()
        {
            using var session = await Session.CreateAsync(socket =>
                new WebRTCWebSocketPeerAspNet(socket, _ => Task.FromResult(CreatePeerConnection()),
                    new RTCConfiguration(), RTCSdpType.offer, keepalive: true)
                {
                    KeepAliveTime = TimeSpan.FromMilliseconds(100)
                });

            var run = session.Server.Run();
            await session.ConnectAsync();

            await WithTimeout(session.Client.NextAsync(m => m == "ping"));
            await session.Client.RenegotiateAsync(session.Bob);
            Assert.False(run.IsCompleted);

            session.Server.RTCPeerConnection.close();

            await WithTimeout(run);
            Assert.Empty(session.Exceptions);
        }

        /// <summary>
        /// The signalling peer under test on one end of a loopback web socket, and Bob, the remote
        /// party, on the other.
        /// </summary>
        private sealed class Session : IDisposable
        {
            public WebSocket ServerSocket { get; }
            public WebSocket ClientSocket { get; }
            public WebRTCWebSocketPeerAspNet Server { get; }
            public SignallingTestClient Client { get; }
            public RTCPeerConnection Bob { get; } = CreatePeerConnection();
            public ConcurrentQueue<Exception> Exceptions { get; } = new ConcurrentQueue<Exception>();

            private readonly TaskCompletionSource<bool> _serverConnected =
                new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            private Session(WebSocket serverSocket, WebSocket clientSocket, Func<WebSocket, WebRTCWebSocketPeerAspNet> createServer)
            {
                ServerSocket = serverSocket;
                ClientSocket = clientSocket;
                Server = createServer(serverSocket);
                Server.OnRTCPeerConnectionConnected += () => _serverConnected.TrySetResult(true);
                Server.OnSignallingException += Exceptions.Enqueue;
                Client = new SignallingTestClient(clientSocket);
            }

            public static Task<Session> CreateAsync(WebRTCWebSocketPeerOptions options) =>
                CreateAsync(socket => new WebRTCWebSocketPeerAspNet(socket, () => Task.FromResult(CreatePeerConnection()), options));

            /// <summary>
            /// Two ends of a web socket over a loopback TCP connection, without the HTTP upgrade.
            /// </summary>
            public static async Task<Session> CreateAsync(Func<WebSocket, WebRTCWebSocketPeerAspNet> createServer)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();

                try
                {
                    var clientSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                    var accept = listener.AcceptSocketAsync();
                    await clientSocket.ConnectAsync((IPEndPoint)listener.LocalEndpoint);
                    var serverSocket = await accept;

                    return new Session(
                        WebSocket.CreateFromStream(new NetworkStream(serverSocket, ownsSocket: true), isServer: true, subProtocol: null, keepAliveInterval: System.Threading.Timeout.InfiniteTimeSpan),
                        WebSocket.CreateFromStream(new NetworkStream(clientSocket, ownsSocket: true), isServer: false, subProtocol: null, keepAliveInterval: System.Threading.Timeout.InfiniteTimeSpan),
                        createServer);
                }
                finally
                {
                    listener.Stop();
                }
            }

            /// <summary>
            /// Answers the server's offer from Bob and waits for both peer connections to connect.
            /// </summary>
            public async Task ConnectAsync()
            {
                await Client.AnswerAndConnectAsync(Bob);
                await WithTimeout(_serverConnected.Task);
            }

            public void Dispose()
            {
                Bob.close();
                Server.RTCPeerConnection?.close();
                ClientSocket.Dispose();
                ServerSocket.Dispose();
            }
        }
    }
}
