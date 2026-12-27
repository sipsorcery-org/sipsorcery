//-----------------------------------------------------------------------------
// Filename: SIPClientWebSocketChannelUnitTest.cs
//
// Description: Unit tests for the SIPClientWebSocketChannel class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 27 Dec 2026	Aaron Clauson	Created, Wexford, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPClientWebSocketChannelUnitTest
    {
        private readonly ILogger logger;

        public SIPClientWebSocketChannelUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Verifies that the web socket handshake asks for the sip subprotocol (RFC 7118 section 4.1), and that
        /// a server that doesn't confirm it can still be used.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task HandshakeRequestsSipSubprotocol(bool isConfirmedByServer)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var channel = new SIPClientWebSocketChannel();

            try
            {
                var acceptTask = AcceptHandshakeAsync(listener, isConfirmedByServer);
                var dstEndPoint = new SIPEndPoint(SIPProtocolsEnum.ws, (IPEndPoint)listener.LocalEndpoint);
                var sendTask = channel.SendAsync(dstEndPoint, Encoding.UTF8.GetBytes("test"), true, null);

                await Task.WhenAny(Task.WhenAll(acceptTask, sendTask), Task.Delay(10000));
                Assert.True(acceptTask.IsCompleted && sendTask.IsCompleted, "The web socket handshake did not complete.");

                using var serverSocket = (await acceptTask).Client;
                string request = (await acceptTask).Request;
                logger.LogDebug("{Request}", request);

                Assert.Equal("sip", GetHeader(request, "Sec-WebSocket-Protocol"));
                Assert.Equal(SocketError.Success, await sendTask);
            }
            finally
            {
                channel.Close();
                listener.Stop();
            }
        }

        /// <summary>
        /// Accepts a connection, reads the web socket handshake request and answers it with a 101.
        /// </summary>
        private static async Task<(TcpClient Client, string Request)> AcceptHandshakeAsync(TcpListener listener, bool isConfirmed)
        {
            var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[4096];
            string request = string.Empty;

            while (!request.Contains("\r\n\r\n"))
            {
                int read = await stream.ReadAsync(buffer, 0, buffer.Length);
                Assert.True(read > 0, "The connection was closed during the handshake.");
                request += Encoding.ASCII.GetString(buffer, 0, read);
            }

            using var sha1 = SHA1.Create();
            string accept = Convert.ToBase64String(sha1.ComputeHash(
                Encoding.ASCII.GetBytes(GetHeader(request, "Sec-WebSocket-Key") + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));

            string response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {accept}\r\n" + (isConfirmed ? "Sec-WebSocket-Protocol: sip\r\n" : "") + "\r\n";
            var responseBytes = Encoding.ASCII.GetBytes(response);
            await stream.WriteAsync(responseBytes, 0, responseBytes.Length);

            return (client, request);
        }

        private static string GetHeader(string request, string name) =>
            request.Split(new[] { "\r\n" }, StringSplitOptions.None)
                .Where(x => x.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Substring(name.Length + 1).Trim())
                .SingleOrDefault();
    }
}
