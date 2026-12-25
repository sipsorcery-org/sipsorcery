//-----------------------------------------------------------------------------
// Filename: RtpVideoFramerUnitTest.cs
//
// Description: Unit tests for the limits on the frame the RTP video framer is
// putting together.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 25 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpVideoFramerUnitTest
    {
        private const int MAX_FRAME_SIZE = 10000;
        private const int PACKET_LIMIT = 2048;
        private const int FRAMING_ALLOWANCE = 16;

        private ushort _sequenceNumber = 65000;

        /// <summary>
        /// A frame that never ends must not be held beyond the maximum frame size, and none of it is delivered.
        /// </summary>
        [Theory]
        [InlineData(VideoCodecsEnum.H264)]
        [InlineData(VideoCodecsEnum.H265)]
        [InlineData(VideoCodecsEnum.VP9)]
        [InlineData(VideoCodecsEnum.AV1)]
        public void UnfinishedFrameIsDroppedAtMaxSizeUnitTest(VideoCodecsEnum codec)
        {
            var framer = new RtpVideoFramer(codec, MAX_FRAME_SIZE);

            for (int i = 0; i < 1000; i++)
            {
                Assert.Null(Send(framer, codec, 1000, 90000, false));
                Assert.True(PacketsHeld(framer) <= MAX_FRAME_SIZE / 1000);
            }

            // The end of the dropped frame isn't delivered as if it was a whole one.
            Assert.Equal(0, PacketsHeld(framer));
            Assert.Null(Send(framer, codec, 1000, 90000, true));

            // The next frame is delivered, even with the same timestamp.
            Assert.NotNull(Send(framer, codec, 1000, 90000, true));
            Assert.NotNull(Send(framer, codec, 1000, 93000, true));
        }

        /// <summary>
        /// Packets with next to no payload are limited by their number.
        /// </summary>
        [Theory]
        [InlineData(VideoCodecsEnum.H264)]
        [InlineData(VideoCodecsEnum.H265)]
        [InlineData(VideoCodecsEnum.VP9)]
        [InlineData(VideoCodecsEnum.AV1)]
        public void UnfinishedFrameIsDroppedAtMaxPacketsUnitTest(VideoCodecsEnum codec)
        {
            var framer = new RtpVideoFramer(codec, MAX_FRAME_SIZE);

            for (int i = 0; i < PACKET_LIMIT; i++)
            {
                Assert.Null(Send(framer, codec, 3, 90000, false));
            }
            Assert.Equal(PACKET_LIMIT, PacketsHeld(framer));

            Assert.Null(Send(framer, codec, 3, 90000, false));
            Assert.Equal(0, PacketsHeld(framer));

            // A new timestamp starts a new frame although the last one never ended.
            Assert.Null(Send(framer, codec, 1000, 93000, false));
            Assert.NotNull(Send(framer, codec, 1000, 93000, true));
        }

        /// <summary>
        /// A malformed packet that a depacketiser throws on mustn't stay in it, or every frame end that follows fails as
        /// well and the packets pile up.
        /// </summary>
        [Theory]
        [InlineData(VideoCodecsEnum.H264, new byte[] { 0x5c })]
        [InlineData(VideoCodecsEnum.H265, new byte[] { 0x02 })]
        public void MalformedPacketIsNotHeldUnitTest(VideoCodecsEnum codec, byte[] malformed)
        {
            var framer = new RtpVideoFramer(codec, MAX_FRAME_SIZE);

            Assert.ThrowsAny<Exception>(() => Send(framer, malformed, 90000, true));
            Assert.Equal(0, PacketsHeld(framer));

            Assert.NotNull(Send(framer, codec, 1000, 90000, true));
        }

        /// <summary>
        /// A frame of exactly the maximum size, besides the framing in its packets, is delivered, and one a byte bigger
        /// isn't.
        /// </summary>
        [Theory]
        [InlineData(VideoCodecsEnum.H264)]
        [InlineData(VideoCodecsEnum.H265)]
        [InlineData(VideoCodecsEnum.VP9)]
        [InlineData(VideoCodecsEnum.AV1)]
        public void FrameSizeLimitBoundaryUnitTest(VideoCodecsEnum codec)
        {
            var framer = new RtpVideoFramer(codec, MAX_FRAME_SIZE);
            int halfFrame = MAX_FRAME_SIZE / 2 + FRAMING_ALLOWANCE;

            // More than one, as what's counted for a frame mustn't carry over to the next.
            for (uint timestamp = 3000; timestamp <= 9000; timestamp += 3000)
            {
                Assert.Null(Send(framer, codec, halfFrame, timestamp, false));
                Assert.NotNull(Send(framer, codec, halfFrame, timestamp, true));
            }

            Assert.Null(Send(framer, codec, halfFrame, 12000, false));
            Assert.Null(Send(framer, codec, halfFrame + 1, 12000, true));

            Assert.NotNull(Send(framer, codec, 1000, 15000, true));
        }

        private byte[] Send(RtpVideoFramer framer, VideoCodecsEnum codec, int payloadLength, uint timestamp, bool marker)
        {
            // Each payload is whole by itself: a NAL unit, a VP9 frame start, or an AV1 frame OBU.
            byte[] start = codec switch
            {
                VideoCodecsEnum.H264 => new byte[] { 0x41, 0x01, 0x01 },
                VideoCodecsEnum.H265 => new byte[] { 0x02, 0x01, 0x01 },
                VideoCodecsEnum.VP9 => new byte[] { Vp9Packetiser.B_BIT, 0x84, 0x01 },
                VideoCodecsEnum.AV1 => new byte[] { 0x10, 0x30, 0x01 },
                _ => throw new ArgumentOutOfRangeException(nameof(codec))
            };

            return Send(framer, start.Concat(new byte[payloadLength - start.Length]).ToArray(), timestamp, marker);
        }

        private byte[] Send(RtpVideoFramer framer, byte[] payload, uint timestamp, bool marker)
        {
            var packet = new RTPPacket(payload.Length);
            packet.Header.SequenceNumber = _sequenceNumber++;
            packet.Header.Timestamp = timestamp;
            packet.Header.MarkerBit = marker ? 1 : 0;
            packet.Payload = payload;

            return framer.GotRtpPacket(packet);
        }

        /// <summary>
        /// The number of packets held by the framer's depacketiser, which has no other way to tell.
        /// </summary>
        private static int PacketsHeld(RtpVideoFramer framer)
        {
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;

            var depacketiser = typeof(RtpVideoFramer).GetFields(fields)
                .Where(field => field.Name.EndsWith("Depacketiser"))
                .Select(field => field.GetValue(framer))
                .Single(value => value != null);

            return depacketiser.GetType().GetFields(fields)
                .Select(field => field.GetValue(depacketiser))
                .OfType<IList>()
                .Single().Count;
        }
    }
}
