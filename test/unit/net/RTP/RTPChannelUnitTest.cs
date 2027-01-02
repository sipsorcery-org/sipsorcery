//-----------------------------------------------------------------------------
// Filename: RTPChannelUnitTest.cs
//
// Description: Unit tests for the RTPChannel class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 01 May 2020	Aaron Clauson	Created, Dublin, Ireland.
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
    public class RTPChannelUnitTest
    {
        private const int TEST_TIMEOUT_SECONDS = 2;

        private Microsoft.Extensions.Logging.ILogger logger = null;

        public RTPChannelUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests that multiple RTP channels can be created during a short space of time.
        /// </summary>
        [Fact]
        public void RtpChannelCreateManyUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            List<RTPChannel> channels = new List<RTPChannel>();

            for (int i = 0; i < 10; i++)
            {
                RTPChannel channel = new RTPChannel(true, null);
                channels.Add(channel);
            }

            Assert.Equal(10, channels.Count);

            foreach (var channel in channels)
            {
                channel.Close("normal");
            }
        }

        /// <summary>
        /// Tests that closing a channel closes its sockets when it was never started, as for a call that is cancelled.
        /// </summary>
        [Fact]
        public void CloseBeforeStartClosesSocketsUnitTest()
        {
            var channel = new RTPChannel(true, IPAddress.Loopback);
            channel.Close(null);

            Assert.Throws<ObjectDisposedException>(() => channel.RtpSocket.Available);
        }

        /// <summary>
        /// Tests that two RTP channels can communicate.
        /// </summary>
        [Fact]
        public async Task RtpChannelLoopbackUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            RTPChannel channel1 = new RTPChannel(false, null);

            bool testResult = false;
            ManualResetEventSlim testCompleteEvent = new ManualResetEventSlim(false);

            RTPChannel channel2 = new RTPChannel(false, null);
            channel2.OnRTPDataReceived += (lep, rep, pkt) =>
            {
                logger.LogDebug("RTP data receive packet length {Length}.", pkt.Length);
                testResult = true;
                testCompleteEvent.Set();
            };

            channel1.Start();
            channel2.Start();

            // Give the socket receive tasks time to fire up.
            await Task.Delay(1000);

            IPAddress channel2Address = (channel2.RTPLocalEndPoint.AddressFamily == AddressFamily.InterNetworkV6) ? IPAddress.IPv6Loopback : IPAddress.Loopback;
            IPEndPoint channel2Dst = new IPEndPoint(channel2Address, channel2.RTPPort);

            logger.LogDebug("Attempting to send packet from {LocalEndPoint} to {RemoteEndPoint}.", channel1.RTPLocalEndPoint, channel2Dst);

            // 12 byte packet (RTP minimum header length) starting 0x02 (0x00 & 0x01 are STUN packets).
            var sendResult = channel1.Send(RTPChannelSocketsEnum.RTP, channel2Dst, new byte[] { 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });

            logger.LogDebug("Send result {SendResult}.", sendResult);

            testCompleteEvent.Wait(TimeSpan.FromSeconds(TEST_TIMEOUT_SECONDS));

            Assert.True(testResult);

            channel1.Close("normal");
            channel2.Close("normal");

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// Tests that two RTP channels can communicate when they are instantiated with a
        /// specific IPv4 bind address.
        /// </summary>
        [Fact]
        public async Task RtpChannelWithIPv4BindAddressLoopbackUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            RTPChannel channel1 = new RTPChannel(false, IPAddress.Loopback);
            RTPChannel channel2 = new RTPChannel(false, IPAddress.Loopback);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            channel2.OnRTPDataReceived += (lep, rep, pkt) =>
            {
                logger.LogDebug("RTP data receive packet length {Length}.", pkt.Length);
                tcs.TrySetResult(true);
            };

            channel1.Start();
            channel2.Start();

            // Give the socket receive tasks time to fire up.
            await Task.Delay(1000);

            IPEndPoint channel2Dst = new IPEndPoint(IPAddress.Loopback, channel2.RTPPort);

            logger.LogDebug("Attempting to send packet from {LocalEndPoint} to {RemoteEndPoint}.", channel1.RTPLocalEndPoint, channel2Dst);

            // 12 byte packet (RTP minimum header length) starting 0x02 (0x00 & 0x01 are STUN packets).
            var sendResult = channel1.Send(RTPChannelSocketsEnum.RTP, channel2Dst, new byte[] { 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });

            logger.LogDebug("Send result {SendResult}.", sendResult);

            // Wait for receive or timeout
            var timeoutTask = Task.Delay(TimeSpan.FromSeconds(TEST_TIMEOUT_SECONDS));
            var completed = await Task.WhenAny(tcs.Task, timeoutTask);

            channel1.Close("normal");
            channel2.Close("normal");

            logger.LogDebug("Test complete.");

            // Assert.
            if (completed == timeoutTask)
            {
                Assert.Fail($"RTP packet not received within {TEST_TIMEOUT_SECONDS} seconds.");
            }

            Assert.True(await tcs.Task);
        }

        /// <summary>
        /// Tests that two RTP channels can communicate when they are instantiated with a
        /// specific IPv6 bind address.
        /// </summary>
        [Fact]
        public async Task RtpChannelWithIPv6BindAddressLoopbackUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            RTPChannel channel1 = new RTPChannel(false, IPAddress.IPv6Loopback);

            bool testResult = false;
            ManualResetEventSlim testCompleteEvent = new ManualResetEventSlim(false);

            RTPChannel channel2 = new RTPChannel(false, IPAddress.IPv6Loopback);
            channel2.OnRTPDataReceived += (lep, rep, pkt) =>
            {
                logger.LogDebug("RTP data receive packet length {Length}.", pkt.Length);
                testResult = true;
                testCompleteEvent.Set();
            };

            channel1.Start();
            channel2.Start();

            // Give the socket receive tasks time to fire up.
            await Task.Delay(1000);

            IPEndPoint channel2Dst = new IPEndPoint(IPAddress.IPv6Loopback, channel2.RTPPort);

            logger.LogDebug("Attempting to send packet from {LocalEndPoint} to {RemoteEndPoint}.", channel1.RTPLocalEndPoint, channel2Dst);

            // 12 byte packet (RTP minimum header length) starting 0x02 (0x00 & 0x01 are STUN packets).
            var sendResult = channel1.Send(RTPChannelSocketsEnum.RTP, channel2Dst, new byte[] { 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });

            logger.LogDebug("Send result {SendResult}.", sendResult);

            testCompleteEvent.Wait(TimeSpan.FromSeconds(TEST_TIMEOUT_SECONDS));

            Assert.True(testResult);

            channel1.Close("normal");
            channel2.Close("normal");

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// Regression test for a remotely exploitable denial-of-service issue. A single malformed inbound
        /// UDP packet (here a 1 byte packet) used to throw in the packet receive handler which the UDP
        /// receive loop converted into a channel Close, terminating the media session. The receive loop
        /// must now drop the offending packet and keep the channel open.
        /// </summary>
        [Fact]
        public async Task RtpChannelMalformedPacketDoesNotCloseChannelUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            RTPChannel channel = new RTPChannel(false, IPAddress.Loopback);

            string closedReason = null;
            channel.OnClosed += reason => closedReason = reason;

            channel.Start();

            // Give the socket receive task time to fire up.
            await Task.Delay(1000);

            using (var attacker = new UdpClient())
            {
                // A 1 byte 0x00 packet. The old handler read packet[1] after only checking the packet was
                // non-empty, throwing IndexOutOfRangeException which tore the channel down.
                attacker.Send(new byte[] { 0x00 }, 1, new IPEndPoint(IPAddress.Loopback, channel.RTPPort));
            }

            // Allow time for the packet to be received and (previously) close the channel.
            await Task.Delay(1000);

            Assert.False(channel.IsClosed, $"The RTP channel was closed by a malformed packet. Reason: {closedReason ?? "(none)"}.");

            // The channel must still be usable - confirm it can receive a subsequent valid RTP packet.
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.OnRTPDataReceived += (lep, rep, pkt) => tcs.TrySetResult(true);

            using (var sender = new UdpClient())
            {
                // A 12 byte packet (RTP minimum header length) starting 0x02 so it is not treated as STUN.
                sender.Send(new byte[] { 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }, 12, new IPEndPoint(IPAddress.Loopback, channel.RTPPort));
            }

            var completed = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(TEST_TIMEOUT_SECONDS)));

            channel.Close("normal");

            Assert.True(completed == tcs.Task && await tcs.Task, "The RTP channel did not receive a valid packet after a malformed packet was dropped.");

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// Test harness that drives the protected packet received handler directly, the same way the socket
        /// receive loop does, so a malformed packet can be exercised without live socket traffic.
        /// </summary>
        private sealed class TestableRTPChannel : RTPChannel
        {
            public TestableRTPChannel() : base(false, IPAddress.Loopback) { }

            /// <summary>Where the packets received come from, which is the TURN server.</summary>
            public IPEndPoint From { get; } = new IPEndPoint(IPAddress.Loopback, 9);

            public void Receive(byte[] packet)
            {
                RelayServer = From;
                ReceiveWithoutRelay(packet);
            }

            public void ReceiveWithoutRelay(byte[] packet) => OnRTPPacketReceived(null, RTPPort, From, packet);
        }

        /// <summary>
        /// A TURN data indication with no DATA attribute (or a zero length one) leaves the relayed payload
        /// null after it is extracted, which is after the length guard on the original packet has already
        /// run. The discriminator byte reads must not be reached with that null payload. On the ICE-over-TCP
        /// receive path the resulting NullReferenceException closed the receiver outright, permanently
        /// killing the relay path for the session.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RtpChannelDataIndicationWithoutPayloadIsDropped(bool includeEmptyDataAttribute)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var dataIndication = new STUNMessage(STUNMessageTypesEnum.DataIndication);
            if (includeEmptyDataAttribute)
            {
                dataIndication.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, new byte[0]));
            }

            var buffer = dataIndication.ToByteBuffer(null, false);

            Assert.Equal(0x00, buffer[0]);
            Assert.Equal(0x17, buffer[1]);

            var channel = new TestableRTPChannel();

            try
            {
                bool dataReceived = false;
                bool stunReceived = false;
                channel.OnRTPDataReceived += (lep, rep, pkt) => dataReceived = true;
                channel.OnStunMessageReceived += (msg, rep, relayed) => stunReceived = true;

                // Must not throw - previously a NullReferenceException on the null payload.
                channel.Receive(buffer);

                Assert.False(dataReceived);
                Assert.False(stunReceived);
                Assert.False(channel.IsClosed);
            }
            finally
            {
                channel.Close("normal");
            }

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// A TURN data indication whose DATA value is too short to be a packet of any of the multiplexed
        /// types must be dropped. The guard the payload used to meet rejected only a null or zero length
        /// value, so a 1 to 19 byte value beginning 0x00 or 0x01 reached a STUN re-parse it was too short
        /// for and threw on the null header that came back. A peer sending to the client's relay allocation
        /// controls that value, and on the TURN over TLS read loop the throw ended the loop for good, taking
        /// the relayed media leg with it. See GHSA-6848-qmp4-652w.
        /// </summary>
        [Theory]
        [InlineData(new byte[] { 0x00, 0x01, 0x02 })]                   // The payload from the advisory.
        [InlineData(new byte[] { 0x01, 0x02, 0x03 })]
        [InlineData(new byte[] { 0x00 })]
        [InlineData(new byte[] { 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 })]   // 19 bytes, one short of a STUN header.
        [InlineData(new byte[] { 0x02, 0x03, 0x04 })]                   // Too short to be RTP either.
        public void RtpChannelDataIndicationWithShortPayloadIsDropped(byte[] relayedPayload)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var dataIndication = new STUNMessage(STUNMessageTypesEnum.DataIndication);
            dataIndication.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, relayedPayload));

            var buffer = dataIndication.ToByteBuffer(null, false);

            Assert.Equal(0x00, buffer[0]);
            Assert.Equal(0x17, buffer[1]);

            var channel = new TestableRTPChannel();

            try
            {
                bool dataReceived = false;
                bool stunReceived = false;
                channel.OnRTPDataReceived += (lep, rep, pkt) => dataReceived = true;
                channel.OnStunMessageReceived += (msg, rep, relayed) => stunReceived = true;

                // Must not throw - previously a NullReferenceException on the null STUN header.
                channel.Receive(buffer);

                Assert.False(dataReceived);
                Assert.False(stunReceived);
                Assert.False(channel.IsClosed);
            }
            finally
            {
                channel.Close("normal");
            }

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// A TURN data indication has to say which peer its data is from (RFC 8656 Section 11.4). One without
        /// an XOR-PEER-ADDRESS used to be passed on with no remote end point.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void RtpChannelDataIndicationNeedsAPeerAddress(bool hasPeerAddress)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var peer = new IPEndPoint(IPAddress.Parse("203.0.113.5"), 5000);
            var data = new byte[20];
            data[0] = 0x80;

            var dataIndication = new STUNMessage(STUNMessageTypesEnum.DataIndication);
            dataIndication.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, data));
            if (hasPeerAddress)
            {
                dataIndication.AddXORPeerAddressAttribute(peer.Address, peer.Port);
            }

            var channel = new TestableRTPChannel();

            try
            {
                IPEndPoint from = null;
                int count = 0;
                channel.OnRTPDataReceived += (lep, rep, pkt) => { from = rep; count++; };

                channel.Receive(dataIndication.ToByteBuffer(null, false));

                Assert.Equal(hasPeerAddress ? 1 : 0, count);
                Assert.Equal(hasPeerAddress ? peer : null, from);
            }
            finally
            {
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A Data indication names the peer its data is from, so one that isn't from the TURN server in use, as
        /// when there isn't one, is dropped: it could pass its data off as the remote party's.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RtpChannelDataIndicationOnlyFromTheTurnServer(bool hasServer)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var dataIndication = new STUNMessage(STUNMessageTypesEnum.DataIndication);
            dataIndication.Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Data, new byte[] { 0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
            dataIndication.AddXORPeerAddressAttribute(IPAddress.Parse("203.0.113.5"), 5000);

            var channel = new TestableRTPChannel();

            try
            {
                int count = 0;
                channel.OnRTPDataReceived += (lep, rep, pkt) => count++;
                channel.RelayServer = hasServer ? new IPEndPoint(IPAddress.Parse("198.51.100.7"), 3478) : null;

                channel.ReceiveWithoutRelay(dataIndication.ToByteBuffer(null, false));
                Assert.Equal(0, count);

                channel.Receive(dataIndication.ToByteBuffer(null, false));
                Assert.Equal(1, count);
            }
            finally
            {
                channel.Close("normal");
            }
        }

        /// <summary>
        /// A packet received directly that is long enough for the channel's guard but too short to hold a
        /// STUN header must be dropped rather than dispatched. Handlers read the header, so passing on a
        /// message that could not be parsed would move the null reference rather than remove it.
        /// </summary>
        [Fact]
        public void RtpChannelShortStunPacketIsDropped()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // 12 bytes, RTPHeader.MIN_HEADER_LEN, so the channel's own length guard admits it.
            byte[] packet = new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 };

            var channel = new TestableRTPChannel();

            try
            {
                bool stunReceived = false;
                channel.OnStunMessageReceived += (msg, rep, relayed) => stunReceived = true;

                channel.Receive(packet);

                Assert.False(stunReceived);
                Assert.False(channel.IsClosed);
            }
            finally
            {
                channel.Close("normal");
            }

            logger.LogDebug("Test complete.");
        }
    }
}
