//-----------------------------------------------------------------------------
// Filename: WebRTCEndpointRouteBuilderExtensionsTest.cs
//
// Description: Checks MapWebRTC, from the SIPSorcery.AspNetCore package, on a
// Kestrel server: a web socket gets a peer connection signalled over it, and
// any other request gets 400.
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
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;
using static SIPSorcery.Net.IntegrationTests.SignallingTestClient;

namespace SIPSorcery.Net.IntegrationTests
{
    public class WebRTCEndpointRouteBuilderExtensionsTest
    {
        public WebRTCEndpointRouteBuilderExtensionsTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A request to the endpoint that isn't a web socket request gets 400 Bad Request.
        /// </summary>
        [Fact]
        public async Task ARequestThatIsNotAWebSocketRequestGetsBadRequest()
        {
            await using var app = await StartAsync(app => app.MapWebRTC("/ws", () => Task.FromResult(CreatePeerConnection())));
            using var http = new HttpClient();

            var response = await http.GetAsync(GetUri(app, "http", "/ws"));

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        /// <summary>
        /// A web socket to the endpoint gets a peer connection from the factory, which sees the
        /// request, and an offer for it. With KeepOpen, an offer from the client renegotiates it,
        /// and a close from the client closes the web socket cleanly.
        /// </summary>
        [Fact]
        public async Task AWebSocketGetsAPeerConnectionSignalledOverIt()
        {
            var created = new ConcurrentQueue<(string Name, RTCPeerConnection Pc, Task Connected)>();

            await using var app = await StartAsync(app => app.MapWebRTC("/ws", context =>
            {
                var pc = CreatePeerConnection();
                created.Enqueue((context.Request.Query["name"], pc, ConnectedAsync(pc)));
                return Task.FromResult(pc);
            },
            options => options.KeepOpen = true));

            using var clientSocket = new ClientWebSocket();
            var bob = CreatePeerConnection();

            try
            {
                await clientSocket.ConnectAsync(GetUri(app, "ws", "/ws?name=bob"), CancellationToken.None);
                var client = new SignallingTestClient(clientSocket);

                await client.AnswerAndConnectAsync(bob);

                var server = Assert.Single(created);
                Assert.Equal("bob", server.Name);
                await WithTimeout(server.Connected);

                await client.RenegotiateAsync(bob);
                Assert.Equal(RTCSignalingState.stable, server.Pc.signalingState);

                await clientSocket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);

                await WithTimeout(client.Closed);
                Assert.Equal(WebSocketCloseStatus.NormalClosure, clientSocket.CloseStatus);
            }
            finally
            {
                bob.close();

                foreach (var server in created)
                {
                    server.Pc.close();
                }
            }
        }

        /// <summary>
        /// A Kestrel server on a loopback port of its own, with web sockets enabled.
        /// </summary>
        private static async Task<WebApplication> StartAsync(Action<WebApplication> map)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(2));

            var app = builder.Build();
            app.UseWebSockets();
            map(app);

            await app.StartAsync();
            return app;
        }

        private static Uri GetUri(WebApplication app, string scheme, string pathAndQuery)
        {
            var address = new Uri(app.Urls.Single());
            return new Uri($"{scheme}://{address.Host}:{address.Port}{pathAndQuery}");
        }
    }
}
