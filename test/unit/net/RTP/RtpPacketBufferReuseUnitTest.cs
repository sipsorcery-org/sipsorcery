//-----------------------------------------------------------------------------
// Filename: RtpPacketBufferReuseUnitTest.cs
//
// Description: Unit tests for the RTP paths that reuse buffers, headers and end
// points between packets: each packet must still arrive as it was sent.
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
using SIPSorcery.Sys;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpPacketBufferReuseUnitTest
    {
        private const int PACKET_COUNT = 200;
        private const int PAYLOAD_LENGTH = 160;
        private const byte PROTECTION_TAG = 0xA5;
        private const int PROTECTION_LENGTH = 10;

        /// <summary>
        /// Buffers, receive operations and end points are reused from one packet to the next, while the packets
        /// received are the application's to keep. So packets sent in a burst and read only once all have arrived
        /// must each have their own content.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SendAudio_BurstOverSockets_EveryPacketArrivesIntact(bool secure)
        {
            using var sendChannel = new RTPChannel(false, IPAddress.Loopback, 0);
            using var receiveChannel = new RTPChannel(false, IPAddress.Loopback, 0);

            var received = new ConcurrentQueue<byte[]>();
            using var allReceived = new SemaphoreSlim(0);
            receiveChannel.OnRTPDataReceived += (_, _, packet) =>
            {
                received.Enqueue(packet);
                if (received.Count == PACKET_COUNT)
                {
                    allReceived.Release();
                }
            };
            receiveChannel.Start();
            sendChannel.Start();

            var stream = new AudioStream(new RtpSessionConfig(), 0);
            var format = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA) };
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, format, MediaStreamStatusEnum.SendRecv);
            stream.RemoteTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, true, format, MediaStreamStatusEnum.SendRecv);
            stream.DestinationEndPoint = receiveChannel.RTPLocalEndPoint;
            stream.AddRtpChannel(sendChannel);
            if (secure)
            {
                stream.SetSecurityContext(AppendTag, AppendTag, AppendTag, AppendTag);
            }

            byte[] sample = new byte[PAYLOAD_LENGTH];
            for (int i = 0; i < PACKET_COUNT; i++)
            {
                // The caller's own buffer is reused as well: it's only read during the call.
                sample.AsSpan().Fill((byte)i);
                stream.SendAudio(PAYLOAD_LENGTH, sample);
            }

            Assert.True(await allReceived.WaitAsync(TimeSpan.FromSeconds(10)), $"{received.Count} of {PACKET_COUNT} packets arrived.");

            int index = 0;
            foreach (byte[] packet in received.OrderBy(x => (ushort)(new RTPHeader(x).SequenceNumber - stream.LocalTrack.SeqNum)))
            {
                Assert.Equal(RTPHeader.MIN_HEADER_LEN + PAYLOAD_LENGTH + (secure ? PROTECTION_LENGTH : 0), packet.Length);
                Assert.All(packet.Skip(RTPHeader.MIN_HEADER_LEN).Take(PAYLOAD_LENGTH), x => Assert.Equal((byte)index, x));
                Assert.All(packet.Skip(RTPHeader.MIN_HEADER_LEN + PAYLOAD_LENGTH), x => Assert.Equal(PROTECTION_TAG, x));
                index++;
            }
        }

        /// <summary>
        /// Several threads send on one channel at once, as the streams of a session do: every send succeeds. The
        /// runtime's SendToAsync that takes a SocketAddress fails now and then here (dotnet/runtime#138334).
        /// </summary>
        [Fact]
        public void Send_FromSeveralThreadsOnOneChannel_EverySendSucceeds()
        {
            const int THREADS = 3;
            const int SENDS = 40_000;

            using var channel = new RTPChannel(false, IPAddress.Loopback, 0);
            using var receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            var destination = (IPEndPoint)receiver.LocalEndPoint;
            channel.Start();

            var failures = new ConcurrentBag<SocketError>();
            Parallel.For(0, THREADS, new ParallelOptions { MaxDegreeOfParallelism = THREADS }, _ =>
            {
                byte[] packet = new byte[RTPHeader.MIN_HEADER_LEN + PAYLOAD_LENGTH];
                for (int i = 0; i < SENDS; i++)
                {
                    var result = channel.Send(RTPChannelSocketsEnum.RTP, destination, packet);
                    if (result != SocketError.Success)
                    {
                        failures.Add(result);
                    }
                }
            });

            Assert.Empty(failures);
        }

        [Theory]
        [InlineData(0, 8)]
        [InlineData(1, 127)]
        public void WriteMinimal_WritesTheSameBytesAsAHeaderObject(int markerBit, int payloadType)
        {
            var header = new RTPHeader(65535, 0xFEDCBA98, 0x89ABCDEF) { MarkerBit = markerBit, PayloadType = payloadType };
            byte[] written = new byte[RTPHeader.MIN_HEADER_LEN];

            RTPHeader.WriteMinimal(written, markerBit, payloadType, header.SequenceNumber, header.Timestamp, header.SyncSource);

            Assert.Equal(header.GetBytes(), written);
        }

        /// <summary>
        /// The header parsed from a received packet is used as it is. One that doesn't describe the packet, such as a
        /// header made by the caller, is parsed again.
        /// </summary>
        [Fact]
        public void EnsureBufferUnprotected_ReusesOnlyAHeaderThatDescribesThePacket()
        {
            var stream = new AudioStream(new RtpSessionConfig(), 0);
            byte[] payload = { 1, 2, 3, 4 };
            byte[] plain = Packet(payload, padding: 0);
            byte[] padded = Packet(payload, padding: 4);

            var parsed = new RTPHeader(plain);
            Assert.True(stream.EnsureBufferUnprotected(plain, parsed, out var packet));
            Assert.Same(parsed, packet.Header);
            Assert.Equal(payload, packet.Payload);

            var notParsed = new RTPHeader { ReceivedTime = new DateTime(2026, 12, 20) };
            Assert.True(stream.EnsureBufferUnprotected(plain, notParsed, out packet));
            Assert.Equal(payload, packet.Payload);
            Assert.Equal(parsed.SequenceNumber, packet.Header.SequenceNumber);
            Assert.Equal(notParsed.ReceivedTime, packet.Header.ReceivedTime);

            Assert.True(stream.EnsureBufferUnprotected(padded, new RTPHeader(padded), out packet));
            Assert.Equal(payload, packet.Payload);
        }

        [Fact]
        public void RtcpReportTypes_IsDefined_MatchesTheEnum()
        {
            for (int value = byte.MinValue; value <= byte.MaxValue; value++)
            {
                Assert.Equal(Enum.IsDefined(typeof(RTCPReportTypesEnum), (byte)value), RTCPReportTypes.IsDefined((byte)value));
            }
        }

        [Fact]
        public void IPEndPointMap_MapsAgainOnlyWhenTheEndPointChanges()
        {
            var map = IPEndPointMap.ToIPv6();
            var source = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 5004);

            var mapped = map.Map(source);
            Assert.Equal(new IPEndPoint(IPAddress.Parse("::ffff:192.0.2.1"), 5004), mapped);
            Assert.Same(mapped, map.Map(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 5004)));
            Assert.Equal(source, IPEndPointMap.ToIPv4().Map(mapped));

            source.Port = 5006; // The same object, modified.
            Assert.Equal(5006, map.Map(source).Port);
            Assert.Equal(5004, mapped.Port);
        }

        private static byte[] Packet(byte[] payload, int padding)
        {
            var header = new RTPHeader(7, 160, 0x1234) { PayloadType = 8, PaddingFlag = padding > 0 ? 1 : 0 };
            byte[] packet = header.GetBytes().Concat(payload).Concat(new byte[padding]).ToArray();
            if (padding > 0)
            {
                packet[packet.Length - 1] = (byte)padding;
            }
            return packet;
        }

        private static int AppendTag(byte[] payload, int length, out int outputBufferLength)
        {
            payload.AsSpan(length, PROTECTION_LENGTH).Fill(PROTECTION_TAG);
            outputBufferLength = length + PROTECTION_LENGTH;
            return 0;
        }
    }
}
