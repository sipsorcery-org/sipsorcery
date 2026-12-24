//-----------------------------------------------------------------------------
// Filename: SIPContentLengthUnitTest.cs
//
// Description: Tests that the code that finds the end of a message in a stream
// and the code that parses its headers agree on the Content-Length, so that a
// message's body can't be processed as another message. See GHSA-8925-rw59-xv73.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPContentLengthUnitTest
    {
        private static readonly string _inner = GetMessage("inner", "Content-Length: 0\r\n");
        private static readonly int _length = _inner.Length;

        private static string GetMessage(string user, string contentLengthHeader) =>
            $"OPTIONS sip:{user}@example.com SIP/2.0\r\n" +
            $"Via: SIP/2.0/TCP 127.0.0.1:5099;branch=z9hG4bK{user}\r\n" +
            "From: <sip:a@example.com>;tag=1\r\n" +
            "To: <sip:b@example.com>\r\n" +
            $"Call-ID: {user}\r\n" +
            "CSeq: 1 OPTIONS\r\n" +
            $"Max-Forwards: 70\r\n{contentLengthHeader}\r\n";

        [Theory]
        [InlineData("Content-Length: {0}\r\n")]
        [InlineData("l: {0}\r\n")]
        [InlineData("CONTENT-LENGTH \t: \t{0} \r\n")]
        [InlineData("Content-Length:\r\n {0}\r\n")]                 // Folded, RFC 3261 section 7.3.1.
        [InlineData("Content-Length:\r\n\t{0}\r\n")]
        [InlineData("Content-Length:\r\n \r\n {0}\r\n")]
        [InlineData("X-A: 1\r\n \r\nContent-Length: {0}\r\n")]      // Follows a continuation line with nothing on it.
        [InlineData("Content-Length: {0}\r\nl: {0}\r\n")]
        [InlineData("X-A: Content-Length: 5\r\nX-Content-Length: 6\r\nContent-Length: {0}\r\n")]
        public async Task ValidLength_BodyStaysWithItsMessage(string header)
        {
            var requests = await SendOverTcp(GetMessage("outer", string.Format(header, _length)) + _inner + GetMessage("last", "Content-Length: 0\r\n"), false);

            Assert.Equal(new[] { "outer", "last" }, requests.ConvertAll(x => x.URI.User));
            Assert.Equal(_length, requests[0].Header.ContentLength);
            Assert.Equal(_inner, requests[0].Body);
        }

        [Theory]
        [InlineData("Content-Length: 0\r\nContent-Length: {0}\r\n")]
        [InlineData("Content-Length: {0}\r\nContent-Length: 0\r\n")]
        [InlineData("l: 0\r\nContent-Length: {0}\r\n")]
        [InlineData("Content-Length: 70000\r\n")]
        [InlineData("Content-Length: 99999999999999999999\r\n")]
        [InlineData("Content-Length: -1\r\n")]
        [InlineData("Content-Length: +{0}\r\n")]
        [InlineData("Content-Length: abc\r\n")]
        [InlineData("Content-Length: 0 {0}\r\n")]
        [InlineData("Content-Length: 0,{0}\r\n")]
        [InlineData("Content-Length: 0\r\n {0}\r\n")]
        [InlineData("Content-Length:\r\n")]
        [InlineData("X-A: 1\r Content-Length: {0}\r\n")]            // A bare CR or LF isn't a line end, but other software may think it is.
        [InlineData("X-A: 1\rl : {0}\r\n")]
        [InlineData("X-A: 1\nContent-Length: {0}\r\n")]
        [InlineData("X-A: 1\nContent-Length: {0}\r\nContent-Length: 0\r\n")]
        public async Task UnusableLength_NothingIsProcessedAndConnectionIsClosed(string header)
        {
            var message = GetMessage("outer", string.Format(header, _length));

            Assert.Empty(await SendOverTcp(message + _inner, true));

            // The same message by itself, as it would arrive over UDP.
            var excp = Assert.Throws<SIPValidationException>(() => SIPRequest.ParseSIPRequest(message));
            Assert.Equal(SIPResponseStatusCodesEnum.BadRequest, excp.SIPResponseErrorCode);
        }

        [Fact]
        public async Task MessageBeforeAnUnusableLength_IsProcessed()
        {
            var requests = await SendOverTcp(_inner + GetMessage("outer", "Content-Length: 70000\r\n") + _inner, true);
            Assert.Equal("inner", Assert.Single(requests).URI.User);
        }

        [Fact]
        public async Task NoLength_HasNoBody()
        {
            var requests = await SendOverTcp(GetMessage("outer", "") + GetMessage("last", "Content-Length: 0\r\n"), false);
            Assert.Equal(new[] { "outer", "last" }, requests.ConvertAll(x => x.URI.User));
        }

        /// <summary>
        /// Lines that didn't come from SplitHeaders can still have a header's value on continuation lines.
        /// </summary>
        [Fact]
        public void ContinuationLinesNotJoined_AreRead()
        {
            Assert.True(SIPContentLength.TryGet(new[] { "Subject: a", " 5", "Content-Length:", " ", " 42", "X-A: 1", " 7" }, out int length, out _));
            Assert.Equal(42, length);
            Assert.False(SIPContentLength.TryGet(new[] { "Content-Length: 4", " 2" }, out _, out _));
        }

        [Fact]
        public void BareCarriageReturn_DoesNotStartANewHeader()
        {
            var request = SIPRequest.ParseSIPRequest(GetMessage("outer", "X-A: 1\r Subject: hidden\r\nContent-Length: 0\r\n"));
            Assert.Null(request.Header.Subject);
        }

        /// <summary>
        /// Sends data to a TCP channel and returns the requests the transport raised. The transport raises them on its
        /// own thread, which can be after the connection has closed, so this waits for all those the channel received.
        /// </summary>
        private static async Task<List<SIPRequest>> SendOverTcp(string data, bool expectClose)
        {
            var transport = new SIPTransport();
            try
            {
                var channel = new SIPTCPChannel(IPAddress.Loopback, 0);
                transport.AddSIPChannel(channel);

                int received = 0;
                channel.SIPMessageReceived += (chan, local, remote, buffer) =>
                {
                    Interlocked.Increment(ref received);
                    return Task.CompletedTask;
                };

                var requests = new List<SIPRequest>();
                var gotLast = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                transport.SIPTransportRequestReceived += (local, remote, request) =>
                {
                    lock (requests)
                    {
                        requests.Add(request);
                    }
                    if (request.URI.User == "last")
                    {
                        gotLast.TrySetResult(true);
                    }
                    return Task.CompletedTask;
                };

                using (var client = new TcpClient())
                {
                    // Set before connecting, as macOS refuses it once the channel has reset the connection.
                    client.ReceiveTimeout = 4000;
                    await client.ConnectAsync(IPAddress.Loopback, channel.ListeningSIPEndPoint.Port);
                    var stream = client.GetStream();
                    var bytes = Encoding.UTF8.GetBytes(data);
                    await stream.WriteAsync(bytes, 0, bytes.Length);

                    if (expectClose)
                    {
                        var closed = Task.Run(() => WaitForClose(client.Client));
                        Assert.True(await Task.WhenAny(closed, Task.Delay(5000)) == closed, "The connection was not closed.");
                        Assert.Contains(await closed, new[] { "closed", nameof(SocketError.ConnectionReset), nameof(SocketError.ConnectionAborted) });
                    }
                    else
                    {
                        Assert.True(await Task.WhenAny(gotLast.Task, Task.Delay(5000)) == gotLast.Task, "The last request did not arrive.");
                    }
                }

                int expected = Volatile.Read(ref received);
                bool IsComplete()
                {
                    lock (requests)
                    {
                        return requests.Count >= expected;
                    }
                }
                Assert.True(SpinWait.SpinUntil(IsComplete, 5000), $"The channel received {expected} messages but not all were raised as requests.");

                lock (requests)
                {
                    return new List<SIPRequest>(requests);
                }
            }
            finally
            {
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Waits for the far end to close the connection and returns how the wait ended: "closed", the socket error or
        /// "data received".
        /// </summary>
        private static string WaitForClose(Socket socket)
        {
            try
            {
                return socket.Receive(new byte[1024]) == 0 ? "closed" : "data received";
            }
            catch (SocketException excp)
            {
                return excp.SocketErrorCode.ToString();
            }
        }
    }
}
