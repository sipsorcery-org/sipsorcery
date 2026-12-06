//-----------------------------------------------------------------------------
// Filename: MJPEGDepacketiserUnitTest.cs
//
// Description: Unit tests for the MJPEGDepacketiser class: that frames are
// reassembled from the packets MJPEGPacketiser and VideoStream produce, that a
// frame which lost a packet is dropped rather than returned with a hole in it,
// and that streams from older SIPSorcery senders, whose marker bits and fragment
// offsets don't follow RFC 2435, still reassemble (issue #1387).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 05 Dec 2026  Aaron Clauson   Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorcery.net.RTP.Packetisation;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class MJPEGDepacketiserUnitTest
    {
        private const int MAX_PAYLOAD = 1200;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public MJPEGDepacketiserUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private sealed class Packet
        {
            public byte[] Payload;
            public int Marker;
        }

        /// <summary>
        /// Splits a JPEG into RTP payloads as VideoStream does.
        /// </summary>
        private static List<Packet> Packetise(byte[] jpeg)
        {
            Assert.True(MJPEGPacketiser.TryParseFrame(jpeg, out var customData, out int scanOffset, out string error), error);

            var scanData = jpeg.AsSpan(scanOffset).ToArray();
            var packets = new List<Packet>();
            int offset = 0;
            do
            {
                var header = MJPEGPacketiser.GetMJPEGRTPHeader(customData, offset);
                int dataSize = Math.Min(MAX_PAYLOAD - header.Length, scanData.Length - offset);
                packets.Add(new Packet { Payload = header.Concat(scanData.Skip(offset).Take(dataSize)).ToArray(), Marker = offset + dataSize >= scanData.Length ? 1 : 0 });
                offset += dataSize;
            }
            while (offset < scanData.Length);

            return packets;
        }

        /// <summary>
        /// Feeds the packets to the depacketiser with consecutive sequence numbers, skipping those listed, and returns
        /// the frames that come out with the index of the packet each came out on.
        /// </summary>
        private static List<(int PacketIndex, byte[] Frame)> Feed(MJPEGDepacketiser depacketiser, IList<Packet> packets, ref ushort seqNum, params int[] skip)
        {
            var frames = new List<(int, byte[])>();
            for (int i = 0; i < packets.Count; i++)
            {
                ushort packetSeqNum = seqNum++;
                if (skip.Contains(i))
                {
                    continue;
                }

                var frame = depacketiser.ProcessRTPPayload(packets[i].Payload, packetSeqNum, 0, packets[i].Marker, out _);
                if (frame != null)
                {
                    frames.Add((i, frame.ToArray()));
                }
            }
            return frames;
        }

        /// <summary>
        /// Checks a reassembled JPEG carries the same frame as the original: re-parsing it gives the same RTP JPEG
        /// header and the same scan data.
        /// </summary>
        private static void AssertSameFrame(byte[] original, byte[] reassembled)
        {
            Assert.True(MJPEGPacketiser.TryParseFrame(original, out var originalHeader, out int originalScan, out _));
            Assert.True(MJPEGPacketiser.TryParseFrame(reassembled, out var header, out int scan, out string error), error);

            Assert.Equal(MJPEGPacketiser.GetMJPEGRTPHeader(originalHeader, 0), MJPEGPacketiser.GetMJPEGRTPHeader(header, 0));
            Assert.Equal(original.AsSpan(originalScan).ToArray(), reassembled.AsSpan(scan).ToArray());
        }

        /// <summary>
        /// A frame spread over many packets is returned when its last packet arrives, not when the next frame starts,
        /// and carries the same frame, restart interval included, as the one sent.
        /// </summary>
        [Theory]
        [InlineData(0x21, -1, false)]
        [InlineData(0x22, -1, true)]
        [InlineData(0x22, 120, true)]
        [InlineData(0x21, 7, false)]
        public void FrameReturnedOnLastPacketUnitTest(byte lumaSampling, int restartInterval, bool twoQuantisationTables)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var jpeg = new TestJpegBuilder
            {
                Width = 1920,
                Height = 1080,
                LumaSampling = lumaSampling,
                RestartInterval = restartInterval,
                TwoQuantisationTables = twoQuantisationTables,
                ScanData = TestJpegBuilder.CreateScanData(100_000, restartEvery: restartInterval > 0 ? 900 : 0),
            }.Build();
            var packets = Packetise(jpeg);
            Assert.True(packets.Count > 80);

            ushort seqNum = 65500;   // Wraps part way through.
            var frames = Feed(new MJPEGDepacketiser(), packets, ref seqNum);

            var (packetIndex, frame) = Assert.Single(frames);
            Assert.Equal(packets.Count - 1, packetIndex);
            AssertSameFrame(jpeg, frame);

            if (restartInterval > 0)
            {
                int dri = MJPEGPacketiserUnitTest.IndexOf(frame, new byte[] { 0xFF, 0xDD, 0x00, 0x04 });
                Assert.True(dri > 0);
                Assert.Equal(restartInterval, (frame[dri + 4] << 8) | frame[dri + 5]);
            }
        }

        /// <summary>
        /// A frame that lost a packet, whether its first, a middle one or its last, is dropped, and the frame after it
        /// is returned intact.
        /// </summary>
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(40)]
        [InlineData(-1)]
        public void FrameWithLostPacketDroppedUnitTest(int lostPacket)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var first = new TestJpegBuilder { Width = 1280, Height = 720, ScanData = TestJpegBuilder.CreateScanData(60_000, seed: 1) }.Build();
            var second = new TestJpegBuilder { Width = 1280, Height = 720, ScanData = TestJpegBuilder.CreateScanData(50_000, seed: 2) }.Build();
            var firstPackets = Packetise(first);
            var secondPackets = Packetise(second);
            if (lostPacket < 0)
            {
                lostPacket = firstPackets.Count - 1;
            }

            var depacketiser = new MJPEGDepacketiser();
            ushort seqNum = 100;

            Assert.Empty(Feed(depacketiser, firstPackets, ref seqNum, lostPacket));
            var frames = Feed(depacketiser, secondPackets, ref seqNum);

            var (packetIndex, frame) = Assert.Single(frames);
            Assert.Equal(secondPackets.Count - 1, packetIndex);
            AssertSameFrame(second, frame);
        }

        /// <summary>
        /// Packets that arrive out of order can't be placed, so the frame is dropped rather than returned scrambled.
        /// A repeated packet is ignored.
        /// </summary>
        [Fact]
        public void ReorderedAndDuplicatePacketsUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var jpeg = new TestJpegBuilder { Width = 640, Height = 480, ScanData = TestJpegBuilder.CreateScanData(20_000) }.Build();
            var packets = Packetise(jpeg);

            var depacketiser = new MJPEGDepacketiser();
            var seqNums = Enumerable.Range(0, packets.Count).Select(i => (ushort)(200 + i)).ToList();

            // Swap two packets.
            var order = Enumerable.Range(0, packets.Count).ToList();
            (order[5], order[6]) = (order[6], order[5]);
            foreach (int i in order)
            {
                Assert.Null(depacketiser.ProcessRTPPayload(packets[i].Payload, seqNums[i], 0, packets[i].Marker, out _));
            }

            // Send it again with packet 3 repeated.
            ushort seqNum = (ushort)(200 + packets.Count);
            var withDuplicate = packets.Take(4).Concat(packets.Skip(3)).ToList();
            var frames = new List<byte[]>();
            for (int i = 0; i < withDuplicate.Count; i++)
            {
                ushort packetSeqNum = i == 4 ? (ushort)(seqNum - 1) : seqNum++;
                var frame = depacketiser.ProcessRTPPayload(withDuplicate[i].Payload, packetSeqNum, 0, withDuplicate[i].Marker, out _);
                if (frame != null)
                {
                    frames.Add(frame.ToArray());
                }
            }

            AssertSameFrame(jpeg, Assert.Single(frames));
        }

        /// <summary>
        /// A sender that leaves the end of image marker out of the scan data, as FFmpeg does, has its frames returned on
        /// the packet with the marker bit, with the end of image marker added.
        /// </summary>
        [Fact]
        public void SenderWithoutEndMarkerUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var jpeg = new TestJpegBuilder { Width = 640, Height = 480, ScanData = TestJpegBuilder.CreateScanData(10_000), IncludeEoi = false }.Build();
            var packets = Packetise(jpeg);

            ushort seqNum = 1;
            var frames = Feed(new MJPEGDepacketiser(), packets, ref seqNum);

            var (packetIndex, frame) = Assert.Single(frames);
            Assert.Equal(packets.Count - 1, packetIndex);
            Assert.Equal(new byte[] { 0xFF, 0xD9 }, frame.Skip(frame.Length - 2));
            Assert.Equal(jpeg.Concat(new byte[] { 0xFF, 0xD9 }).Skip(jpeg.Length - 100), frame.Skip(frame.Length - 102));
        }

        /// <summary>
        /// A single packet frame with neither an end of image marker nor a fragment offset to show the marker bit can
        /// be trusted is returned when the next frame starts, provided no packet was lost in between.
        /// </summary>
        [Fact]
        public void SinglePacketFrameWithoutEndMarkerUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var jpeg = new TestJpegBuilder { ScanData = TestJpegBuilder.CreateScanData(200), IncludeEoi = false }.Build();
            var packet = Assert.Single(Packetise(jpeg));

            var depacketiser = new MJPEGDepacketiser();
            Assert.Null(depacketiser.ProcessRTPPayload(packet.Payload, 10, 0, 1, out _));
            var frame = depacketiser.ProcessRTPPayload(packet.Payload, 11, 3000, 1, out _);
            Assert.NotNull(frame);
            Assert.Equal(new byte[] { 0xFF, 0xD9 }, frame.ToArray().Skip((int)frame.Length - 2));

            // With a packet lost before the next frame, the pending one may have lost its tail, so it is dropped.
            Assert.Null(depacketiser.ProcessRTPPayload(packet.Payload, 13, 6000, 1, out _));
        }

        /// <summary>
        /// SIPSorcery senders before 10.0.18 set the marker bit on every packet of a frame except the last, and advanced
        /// the fragment offset by RTP_MAX_PAYLOAD rather than by the data sent. Their frames end with the end of image
        /// marker, which is enough to tell when one is complete.
        /// </summary>
        [Fact]
        public void LegacySipSorcerySenderUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var jpeg = new TestJpegBuilder { Width = 1280, Height = 720, RestartInterval = 0, ScanData = TestJpegBuilder.CreateScanData(30_000) }.Build();
            var legacyPackets = Packetise(jpeg).Select((p, i) =>
            {
                int legacyOffset = i * MAX_PAYLOAD;
                var payload = (byte[])p.Payload.Clone();
                payload[1] = (byte)(legacyOffset >> 16);
                payload[2] = (byte)(legacyOffset >> 8);
                payload[3] = (byte)legacyOffset;
                return new Packet { Payload = payload, Marker = p.Marker == 1 ? 0 : 1 };
            }).ToList();

            var depacketiser = new MJPEGDepacketiser();
            ushort seqNum = 7;
            var frames = Feed(depacketiser, legacyPackets, ref seqNum);
            frames.AddRange(Feed(depacketiser, legacyPackets, ref seqNum));

            Assert.Equal(2, frames.Count);
            Assert.All(frames, f => Assert.Equal(legacyPackets.Count - 1, f.PacketIndex));
            Assert.All(frames, f => AssertSameFrame(jpeg, f.Frame));
        }

        /// <summary>
        /// Quantisation tables for a Q of 128 to 254 may be sent only in an earlier frame, with a zero length in later
        /// ones. Q 255 tables have to be in every frame, so a frame without them is dropped.
        /// </summary>
        [Fact]
        public void QuantisationTablesFromEarlierFrameUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var jpeg = new TestJpegBuilder { TwoQuantisationTables = true, ScanData = TestJpegBuilder.CreateScanData(300) }.Build();
            byte[] withTables = Assert.Single(Packetise(jpeg)).Payload;

            byte[] WithQ(byte q, bool keepTables)
            {
                var payload = (byte[])withTables.Clone();
                payload[5] = q;
                if (!keepTables)
                {
                    // Zero the length and remove the tables.
                    payload = payload.Take(10).Concat(new byte[] { 0x00, 0x00 }).Concat(payload.Skip(12 + 128)).ToArray();
                }
                return payload;
            }

            var depacketiser = new MJPEGDepacketiser();
            var first = depacketiser.ProcessRTPPayload(WithQ(200, true), 1, 0, 1, out _);
            var second = depacketiser.ProcessRTPPayload(WithQ(200, false), 2, 3000, 1, out _);
            var third = depacketiser.ProcessRTPPayload(WithQ(255, false), 3, 6000, 1, out _);
            var fresh = new MJPEGDepacketiser().ProcessRTPPayload(WithQ(200, false), 1, 0, 1, out _);

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(first.ToArray(), second.ToArray());
            AssertSameFrame(jpeg, second.ToArray());
            Assert.Null(third);
            Assert.Null(fresh);
        }

        /// <summary>
        /// Frames sent through a VideoStream and reassembled by its RTP video framer come out as they went in, one per
        /// frame, as soon as each frame's last packet arrives.
        /// </summary>
        [Fact]
        public void VideoStreamRoundTripUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var jpegs = new[]
            {
                new TestJpegBuilder { Width = 1920, Height = 1080, LumaSampling = 0x22, RestartInterval = 120, TwoQuantisationTables = true,
                    ScanData = TestJpegBuilder.CreateScanData(150_000, restartEvery: 1000, seed: 3) }.Build(),
                new TestJpegBuilder { Width = 1366, Height = 768, TwoQuantisationTables = true, StandardHuffmanTables = true,
                    ScanData = TestJpegBuilder.CreateScanData(80_000, seed: 4) }.Build(),
                new TestJpegBuilder { ScanData = TestJpegBuilder.CreateScanData(100, seed: 5) }.Build(),
            };

            var format = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 26, "JPEG", 90000);
            var stream = new VideoStream(new RtpSessionConfig(), 0);
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat> { format }, MediaStreamStatusEnum.SendOnly);
            stream.DestinationEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);
            var channel = new CapturingRtpChannel();
            stream.AddRtpChannel(channel);

            try
            {
                foreach (var jpeg in jpegs)
                {
                    stream.SendVideo(3000, jpeg);
                }

                // A frame RFC 2435 can't carry is not sent at all.
                int packetCount = channel.Packets.Count;
                stream.SendVideo(3000, new TestJpegBuilder { Width = 2560, Height = 1440 }.Build());
                Assert.Equal(packetCount, channel.Packets.Count);

                var framer = new RtpVideoFramer(VideoCodecsEnum.JPEG, 1024 * 1024);
                var frames = new List<(int PacketIndex, byte[] Frame)>();
                for (int i = 0; i < channel.Packets.Count; i++)
                {
                    var rtpPacket = new RTPPacket(channel.Packets[i]);
                    Assert.True(rtpPacket.Payload.Length <= MAX_PAYLOAD);
                    var frame = framer.GotRtpPacket(rtpPacket);
                    if (frame != null)
                    {
                        Assert.Equal(1, rtpPacket.Header.MarkerBit);
                        frames.Add((i, frame));
                    }
                }

                Assert.Equal(jpegs.Length, frames.Count);
                Assert.Equal(channel.Packets.Count - 1, frames.Last().PacketIndex);
                for (int i = 0; i < jpegs.Length; i++)
                {
                    AssertSameFrame(jpegs[i], frames[i].Frame);
                }
            }
            finally
            {
                channel.Close("test complete");
            }
        }
    }
}
