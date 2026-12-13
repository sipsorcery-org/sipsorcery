//-----------------------------------------------------------------------------
// Filename: VideoStreamNoDepacketiserUnitTest.cs
//
// Description: Unit tests for a video stream whose format has no depacketiser
// (one the application defines for itself, such as a probe stream): its RTP
// packets still go to OnRtpPacketReceived, no frames are made of them, and a
// format with a depacketiser on the same stream afterwards still gets one.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 13 Dec 2026  Aaron Clauson   Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class VideoStreamNoDepacketiserUnitTest
    {
        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public VideoStreamNoDepacketiserUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        private static byte[] Packet(int payloadType, ushort seq, uint timestamp, int marker, byte[] payload)
        {
            var pkt = new RTPPacket(payload.Length);
            pkt.Header.SyncSource = 0x1234;
            pkt.Header.SequenceNumber = seq;
            pkt.Header.Timestamp = timestamp;
            pkt.Header.MarkerBit = marker;
            pkt.Header.PayloadType = payloadType;
            payload.CopyTo(pkt.Payload, 0);
            return pkt.GetBytes();
        }

        /// <summary>
        /// Packets of a format the library can't depacketise reach OnRtpPacketReceived, every one and
        /// in order, and no frame is made of them; VP8 on the same stream afterwards is framed.
        /// </summary>
        [Fact]
        public void PacketsOfAFormatWithNoDepacketiserGoToTheApplication()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var probe = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 125, "x-sipsorcery-probe/90000", "v=1");
            var vp8 = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000);
            var formats = new List<SDPAudioVideoMediaFormat> { probe, vp8 };
            var stream = new VideoStream(new RtpSessionConfig(), 0)
            {
                LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, false, formats, MediaStreamStatusEnum.SendRecv),
                RemoteTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, true, formats, MediaStreamStatusEnum.SendRecv),
            };

            var received = new List<(int PayloadType, ushort Seq)>();
            var frames = new List<byte[]>();
            stream.OnRtpPacketReceivedByIndex += (_, _, _, pkt) => received.Add((pkt.Header.PayloadType, pkt.Header.SequenceNumber));
            stream.OnVideoFrameReceivedByIndex += (_, _, _, frame, _) => frames.Add(frame);

            var from = new IPEndPoint(IPAddress.Loopback, 5004);
            const int probes = 500;
            for (int i = 0; i < probes; i++)
            {
                var bytes = Packet(125, (ushort)(1000 + i), (uint)(i * 3000), i % 5 == 4 ? 1 : 0, new byte[] { 1, (byte)i, 2, 3 });
                stream.OnReceiveRTPPacket(new RTPHeader(bytes), 5004, from, bytes);
            }

            Assert.Equal(probes, received.Count);
            for (int i = 0; i < probes; i++)
            {
                Assert.Equal((125, (ushort)(1000 + i)), received[i]);
            }
            Assert.Empty(frames);

            // A VP8 key frame in one packet: payload descriptor with S set (start of partition 0),
            // then a frame whose first byte has the key frame bit clear.
            var vp8Payload = new byte[] { 0x10, 0x00, 0x01, 0x02, 0x03, 0x04, 0x05 };
            var vp8Bytes = Packet(96, 1000 + probes, (uint)(probes * 3000), 1, vp8Payload);
            stream.OnReceiveRTPPacket(new RTPHeader(vp8Bytes), 5004, from, vp8Bytes);

            Assert.Equal(probes + 1, received.Count);
            Assert.Equal(96, received[probes].PayloadType);
            Assert.Single(frames);
        }
    }
}
