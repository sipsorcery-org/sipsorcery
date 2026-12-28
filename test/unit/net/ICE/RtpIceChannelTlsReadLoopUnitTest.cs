//-----------------------------------------------------------------------------
// Filename: RtpIceChannelTlsReadLoopUnitTest.cs
//
// Description: Unit tests for the TURNS / STUNS read loop in IceServerConnections.
//
// The loop is driven over a plain loopback stream rather than a TLS one. Nothing
// in the loop is TLS specific - the caller owns the handshake - so a socket pair
// exercises the real framing and dispatch without a certificate.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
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
    public class RtpIceChannelTlsReadLoopUnitTest
    {
        private const int TEST_TIMEOUT_SECONDS = 5;

        private Microsoft.Extensions.Logging.ILogger logger = null;

        public RtpIceChannelTlsReadLoopUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Regression test for a remotely triggerable denial of service. A packet that threw while being
        /// processed used to unwind to the loop's single catch, which exits. The finally then drops the TLS
        /// stream and nothing restarts a loop that was started fire and forget, so relayed media and ICE
        /// connectivity on that leg stopped for the rest of the session. The loop must drop the offending
        /// packet and go on reading, the way the other ICE receive loops do. See GHSA-6848-qmp4-652w.
        /// </summary>
        [Fact]
        public async Task TlsReadLoopDropsAThrowingPacketAndKeepsReading()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            var acceptTask = listener.AcceptTcpClientAsync();

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);

            using var server = await acceptTask;

            var channel = new ThrowOnFirstPacketIceChannel();
            var uri = new STUNUri(STUNSchemesEnum.turns, IPAddress.Loopback.ToString(), 5349);

            try
            {
                var readLoop = channel._iceServerConnections.StartTlsReadLoop(uri, client.GetStream(), new IPEndPoint(IPAddress.Loopback, 5349));

                // A binding request with no attributes is exactly the 20 bytes of a STUN header, and its
                // body length of zero frames it as one packet, so two of them are two dispatches.
                byte[] packet = new STUNMessage(STUNMessageTypesEnum.BindingRequest).ToByteBuffer(null, false);

                Assert.Equal(STUNHeader.STUN_HEADER_LENGTH, packet.Length);

                var serverStream = server.GetStream();
                await serverStream.WriteAsync(packet, 0, packet.Length);
                await serverStream.WriteAsync(packet, 0, packet.Length);
                await serverStream.FlushAsync();

                bool gotSecondPacket = channel.SecondPacketReceived.Wait(TimeSpan.FromSeconds(TEST_TIMEOUT_SECONDS));

                Assert.True(gotSecondPacket, "The TLS read loop stopped after a packet threw while being processed.");

                // Closing the channel and the stream is what ends the loop normally.
                channel.Close("normal");
                client.Close();

                await Task.WhenAny(readLoop, Task.Delay(TimeSpan.FromSeconds(TEST_TIMEOUT_SECONDS)));
            }
            finally
            {
                channel.Close("normal");
                listener.Stop();
            }

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// A TURNS or STUNS socket has no TCP receiver to close it, since the TLS read loop owns it, and that
        /// loop stays blocked in a read for as long as the server keeps the connection open. Closing the
        /// channel has to close the socket itself, or every closed peer connection keeps one connected
        /// socket, and its port, for good.
        /// </summary>
        [Fact]
        public void CloseClosesTlsIceServerSocket()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var iceServer = new RTCIceServer { urls = "turns:127.0.0.1:5349?transport=tcp", username = "user", credential = "password" };
            var channel = new RtpIceChannel(null, RTCIceComponent.rtp, new List<RTCIceServer> { iceServer });
            var socket = Assert.Single(channel.RtpTcpSocketByUri).Value;

            channel.StartGathering();
            channel.Close();
            channel.Close("normal");

            Assert.Throws<ObjectDisposedException>(() => socket.LocalEndPoint);

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// A channel closed before it starts gathering closes the sockets it made for its TCP and TLS ICE servers.
        /// </summary>
        [Theory]
        [InlineData("turn:127.0.0.1:3478?transport=tcp")]
        [InlineData("turns:127.0.0.1:5349?transport=tcp")]
        public void CloseBeforeGatheringClosesIceServerSocket(string url)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var iceServer = new RTCIceServer { urls = url, username = "user", credential = "password" };
            var channel = new RtpIceChannel(null, RTCIceComponent.rtp, new List<RTCIceServer> { iceServer });
            var socket = Assert.Single(channel.RtpTcpSocketByUri).Value;

            channel.Close();
            channel.Close("normal");

            Assert.Throws<ObjectDisposedException>(() => socket.LocalEndPoint);
        }

        /// <summary>
        /// TURN ChannelData over TLS is padded to a multiple of four bytes (RFC 8656 Section 12.5). The
        /// loop framed it by its length alone, so the padding was read as the start of the next message and
        /// everything after was mis-framed. The padding is consumed, not passed on, and the STUN message
        /// after it arrives whole.
        /// </summary>
        [Fact]
        public async Task TlsReadLoopFramesPaddedChannelData()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var acceptTask = listener.AcceptTcpClientAsync();

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            using var server = await acceptTask;

            var channel = new CapturingIceChannel(2);
            var uri = new STUNUri(STUNSchemesEnum.turns, IPAddress.Loopback.ToString(), 5349);

            try
            {
                _ = channel._iceServerConnections.StartTlsReadLoop(uri, client.GetStream(), new IPEndPoint(IPAddress.Loopback, 5349));

                var rtp = new byte[173];
                rtp[0] = 0x80;
                var channelData = TurnChannelData.Build(0x4000, rtp, true);
                var stun = new STUNMessage(STUNMessageTypesEnum.BindingRequest).ToByteBuffer(null, false);

                var bytes = new byte[channelData.Length + stun.Length];
                Buffer.BlockCopy(channelData, 0, bytes, 0, channelData.Length);
                Buffer.BlockCopy(stun, 0, bytes, channelData.Length, stun.Length);
                await server.GetStream().WriteAsync(bytes, 0, bytes.Length);

                Assert.True(channel.AllReceived.Wait(TimeSpan.FromSeconds(TEST_TIMEOUT_SECONDS)), "The TLS read loop didn't frame the message after the padded ChannelData.");
                Assert.Equal(4 + rtp.Length, channel.Packets[0].Length);
                Assert.Equal(stun, channel.Packets[1]);
            }
            finally
            {
                channel.Close("normal");
                client.Close();
                listener.Stop();
            }
        }

        /// <summary>
        /// Records the packets the read loop passes on.
        /// </summary>
        private sealed class CapturingIceChannel : RtpIceChannel
        {
            private readonly int _expected;

            public readonly List<byte[]> Packets = new List<byte[]>();

            public readonly ManualResetEventSlim AllReceived = new ManualResetEventSlim(false);

            public CapturingIceChannel(int expected) => _expected = expected;

            protected override void OnRTPPacketReceived(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet)
            {
                lock (Packets)
                {
                    Packets.Add(packet);
                    if (Packets.Count == _expected)
                    {
                        AllReceived.Set();
                    }
                }
            }
        }

        /// <summary>
        /// Stands in for any packet handler failure. The first packet throws the exception the advisory's
        /// short relayed payload produced; the second records that the loop was still reading.
        /// </summary>
        private sealed class ThrowOnFirstPacketIceChannel : RtpIceChannel
        {
            private int _packetCount;

            public readonly ManualResetEventSlim SecondPacketReceived = new ManualResetEventSlim(false);

            protected override void OnRTPPacketReceived(UdpReceiver receiver, int localPort, IPEndPoint remoteEndPoint, byte[] packet)
            {
                if (Interlocked.Increment(ref _packetCount) == 1)
                {
                    throw new NullReferenceException("Object reference not set to an instance of an object.");
                }

                SecondPacketReceived.Set();
            }
        }
    }
}
