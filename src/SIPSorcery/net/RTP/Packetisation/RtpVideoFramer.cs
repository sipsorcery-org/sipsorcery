//-----------------------------------------------------------------------------
// Filename: RtpVideoFramer.cs
//
// Description: Video frames can be spread across multiple RTP packets. The
// purpose of this class is to put the RTP packets together to get back the
// encoded video frame.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Sep 2020	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using Microsoft.Extensions.Logging;
using SIPSorcery.net.RTP.Packetisation;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Net
{
    public class RtpVideoFramer
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<RtpVideoFramer>();

        /// <summary>
        /// The fewest packets an unfinished frame can have before it's dropped, however small the maximum frame size.
        /// </summary>
        private const int MIN_FRAME_PACKET_LIMIT = 2048;

        /// <summary>
        /// The average payload size, in bytes, below which the packet limit is reached before the maximum frame size.
        /// Each packet held costs memory beyond its payload, so tiny ones can't be limited by their size alone.
        /// </summary>
        private const int MIN_AVERAGE_PAYLOAD_SIZE = 256;

        /// <summary>
        /// The bytes of each payload that aren't counted towards the maximum frame size. The payload formats add a few
        /// of their own to each packet, such as a fragmentation header or a VP9 payload descriptor.
        /// </summary>
        private const int PAYLOAD_FRAMING_ALLOWANCE = 16;

        private VideoCodecsEnum _codec;
        private int _maxFrameSize;
        private byte[] _currVideoFrame;
        private int _currVideoFramePosn = 0;
        private AV1Depacketiser _av1Depacketiser;
        private Vp9Depacketiser _vp9Depacketiser;
        private H264Depacketiser _h264Depacketiser;
        private H265Depacketiser _h265Depacketiser;
        private MJPEGDepacketiser _mJPEGDepacketiser;

        // The unfinished frame held by the H264, H265, VP9 or AV1 depacketiser.
        private uint _pendingTimestamp;
        private long _pendingBytes;
        private int _pendingPackets;
        private bool _isDroppingFrame;

        public RtpVideoFramer(VideoCodecsEnum codec, int maxFrameSize)
        {
            if (!(codec == VideoCodecsEnum.VP8 || codec == VideoCodecsEnum.VP9 || codec == VideoCodecsEnum.AV1 || codec == VideoCodecsEnum.H264 || codec == VideoCodecsEnum.H265 || codec == VideoCodecsEnum.JPEG))
            {
                throw new NotSupportedException("The RTP video framer currently only understands VP8, VP9, AV1, H264, H265 and JPEG encoded frames.");
            }

            _codec = codec;
            _maxFrameSize = maxFrameSize;
            _currVideoFrame = new byte[maxFrameSize];

            CreateDepacketiser();
        }

        /// <summary>
        /// Creates the depacketiser for the codec, or replaces it with one holding no packets.
        /// </summary>
        private void CreateDepacketiser()
        {
            if (_codec == VideoCodecsEnum.AV1)
            {
                _av1Depacketiser = new AV1Depacketiser();
            }
            else if (_codec == VideoCodecsEnum.VP9)
            {
                _vp9Depacketiser = new Vp9Depacketiser();
            }
            else if (_codec == VideoCodecsEnum.H264)
            {
                _h264Depacketiser = new H264Depacketiser();
            }
            else if(_codec == VideoCodecsEnum.JPEG)
            {
                _mJPEGDepacketiser = new MJPEGDepacketiser();
            }
            else if(_codec == VideoCodecsEnum.H265)
            {
                _h265Depacketiser = new H265Depacketiser();
            }
        }

        public byte[] GotRtpPacket(RTPPacket rtpPacket)
            => GotRtpPacket(rtpPacket, rtpPacket.Header.SequenceNumber);

        internal byte[] GotRtpPacket(RTPPacket rtpPacket, ushort framingSequence)
        {
            var payload = rtpPacket.GetPayloadBytes();

            if (!HoldsPackets)
            {
                return Depacketise(rtpPacket, payload, framingSequence);
            }

            if (IsOverFrameLimit(rtpPacket.Header, payload.Length))
            {
                return null;
            }

            try
            {
                return Depacketise(rtpPacket, payload, framingSequence);
            }
            catch
            {
                // A malformed packet. The depacketiser still holds it, and would fail on it again.
                CreateDepacketiser();
                ResetPendingFrame();
                throw;
            }
        }

        /// <summary>
        /// Whether the codec's depacketiser holds every packet of a frame until the last one arrives. The VP8 and MJPEG
        /// frames are put together as the packets arrive, and have limits of their own.
        /// </summary>
        private bool HoldsPackets => _codec != VideoCodecsEnum.VP8 && _codec != VideoCodecsEnum.JPEG;

        private byte[] Depacketise(RTPPacket rtpPacket, byte[] payload, ushort framingSequence)
        {
            var hdr = rtpPacket.Header;

            if (_codec == VideoCodecsEnum.VP8)
            {
                //logger.LogDebug("rtp VP8 video, seqnum {SequenceNumber}, ts {Timestamp}, marker {MarkerBit}, payload {PayloadLength}.", hdr.SequenceNumber, hdr.Timestamp, hdr.MarkerBit, payload.Length);

                if (_currVideoFramePosn + payload.Length >= _maxFrameSize)
                {
                    // Something has gone very wrong. Clear the buffer.
                    _currVideoFramePosn = 0;
                }

                // New frames must have the VP8 Payload Descriptor Start bit set.
                // The tracking of the current video frame position is to deal with a VP8 frame being split across multiple RTP packets
                // as per https://tools.ietf.org/html/rfc7741#section-4.4.
                if (_currVideoFramePosn > 0 || (payload[0] & 0x10) > 0)
                {
                    RtpVP8Header vp8Header = RtpVP8Header.GetVP8Header(payload);

                    Buffer.BlockCopy(payload, vp8Header.Length, _currVideoFrame, _currVideoFramePosn, payload.Length - vp8Header.Length);
                    _currVideoFramePosn += payload.Length - vp8Header.Length;

                    if (rtpPacket.Header.MarkerBit > 0)
                    {
                        var frame = _currVideoFrame.AsSpan(0, _currVideoFramePosn).ToArray();

                        _currVideoFramePosn = 0;

                        return frame;
                    }
                }
                else
                {
                    logger.LogWarning("Discarding RTP packet, VP8 header Start bit not set.");
                    //logger.LogWarning("rtp video, seqnum {SequenceNumber}, ts {Timestamp}, marker {MarkerBit}, payload {PayloadLength}.", hdr.SequenceNumber, hdr.Timestamp, hdr.MarkerBit, payload.Length);
                }
            }
            else if (_codec == VideoCodecsEnum.VP9)
            {
                var frameStream = _vp9Depacketiser.ProcessRTPPayload(payload, framingSequence, hdr.Timestamp, hdr.MarkerBit, out bool isKeyFrame);

                if (frameStream != null)
                {
                    return frameStream.ToArray();
                }
            }
            else if (_codec == VideoCodecsEnum.AV1)
            {
                var frameStream = _av1Depacketiser.ProcessRTPPayload(payload, framingSequence, hdr.Timestamp, hdr.MarkerBit, out bool isKeyFrame);

                if (frameStream != null)
                {
                    return frameStream.ToArray();
                }
            }
            else if (_codec == VideoCodecsEnum.H264)
            {
                var frameStream = _h264Depacketiser.ProcessRTPPayload(payload, framingSequence, hdr.Timestamp, hdr.MarkerBit, out bool isKeyFrame);

                if (frameStream != null)
                {
                    return frameStream.ToArray();
                }
            }
            else if (_codec == VideoCodecsEnum.H265)
            {
                var frameStream = _h265Depacketiser.ProcessRTPPayload(payload, framingSequence, hdr.Timestamp, hdr.MarkerBit, out bool isKeyFrame);

                if (frameStream != null)
                {
                    return frameStream.ToArray();
                }
            }
            else if(_codec == VideoCodecsEnum.JPEG)
            {
                var frameStream = _mJPEGDepacketiser.ProcessRTPPayload(payload, framingSequence, hdr.Timestamp, hdr.MarkerBit, out bool isKeyFrame);
                if (frameStream != null)
                {
                    return frameStream.ToArray();
                }
            }
            else
            {
                logger.LogWarning("rtp unknown video, seqnum {SequenceNumber}, ts {Timestamp}, marker {MarkerBit}, payload {PayloadLength}.", hdr.SequenceNumber, hdr.Timestamp, hdr.MarkerBit, payload.Length);
            }

            return null;
        }

        /// <summary>
        /// Limits the frame being put together by a depacketiser that holds its packets. Without it a sender that never
        /// ends a frame uses up the memory.
        /// </summary>
        /// <returns>True if the packet belongs to a frame that's too big, and must be discarded.</returns>
        private bool IsOverFrameLimit(RTPHeader hdr, int payloadLength)
        {
            if (hdr.Timestamp != _pendingTimestamp)
            {
                ResetPendingFrame();
                _pendingTimestamp = hdr.Timestamp;
            }

            if (!_isDroppingFrame)
            {
                _pendingBytes += Math.Max(0, payloadLength - PAYLOAD_FRAMING_ALLOWANCE);
                _pendingPackets++;

                if (_pendingBytes > _maxFrameSize ||
                    _pendingPackets > Math.Max(MIN_FRAME_PACKET_LIMIT, _maxFrameSize / MIN_AVERAGE_PAYLOAD_SIZE))
                {
                    logger.LogWarning("Dropping {Codec} frame with timestamp {Timestamp}, it reached {FrameSize} bytes in {PacketCount} packets and the maximum frame size is {MaxFrameSize} bytes.",
                        _codec, hdr.Timestamp, _pendingBytes, _pendingPackets, _maxFrameSize);

                    // The rest of the frame is discarded as well, or its end would be delivered as if it was whole.
                    _isDroppingFrame = true;
                    CreateDepacketiser();
                }
            }

            bool isOverLimit = _isDroppingFrame;

            if (hdr.MarkerBit == 1)
            {
                // The frame ends here. The next one can have the same timestamp.
                ResetPendingFrame();
            }

            return isOverLimit;
        }

        private void ResetPendingFrame()
        {
            _pendingBytes = 0;
            _pendingPackets = 0;
            _isDroppingFrame = false;
        }

        /// <summary>
        /// Utility function to create RtpJpegHeader either for initial packet or template for further packets
        /// 
        /// <code>
        /// 0                   1                   2                   3
        /// 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1
        /// +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
        /// | Type-specific |              Fragment Offset                  |
        /// +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
        /// |      Type     |       Q       |     Width     |     Height    |
        /// +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
        /// </code>
        /// </summary>
        /// <param name="fragmentOffset"></param>
        /// <param name="quality"></param>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <returns></returns>
        public static byte[] CreateLowQualityRtpJpegHeader(uint fragmentOffset, int quality, int width, int height)
        {
            byte[] rtpJpegHeader = new byte[8] { 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00 };

            // Byte 0: Type specific
            //http://tools.ietf.org/search/rfc2435#section-3.1.1

            // Bytes 1 to 3: Three byte fragment offset
            //http://tools.ietf.org/search/rfc2435#section-3.1.2

            var offsetBytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(offsetBytes, fragmentOffset);
            rtpJpegHeader[1] = offsetBytes[2];
            rtpJpegHeader[2] = offsetBytes[1];
            rtpJpegHeader[3] = offsetBytes[0];

            // Byte 4: JPEG Type.
            //http://tools.ietf.org/search/rfc2435#section-3.1.3

            //Byte 5: http://tools.ietf.org/search/rfc2435#section-3.1.4 (Q)
            rtpJpegHeader[5] = (byte)quality;

            // Byte 6: http://tools.ietf.org/search/rfc2435#section-3.1.5 (Width)
            rtpJpegHeader[6] = (byte)(width / 8);

            // Byte 7: http://tools.ietf.org/search/rfc2435#section-3.1.6 (Height)
            rtpJpegHeader[7] = (byte)(height / 8);

            return rtpJpegHeader;
        }
    }
}
