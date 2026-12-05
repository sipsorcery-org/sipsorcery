//-----------------------------------------------------------------------------
// Filename: MJPEGDepacketiser.cs
//
// Description: The MJPEGDepacketiser class is responsible for processing RTP payloads containing MJPEG data.
// It handles the extraction and reassembly of JPEG frames from RTP packets, including the management
// of JPEG headers, quantization tables, and Huffman tables. The class provides methods for reading
// various integer sizes from byte arrays, comparing byte sequences, and generating necessary JPEG
// headers and tables for proper frame reconstruction.
//
// A frame is only returned once all of its packets have arrived. A frame that
// lost a packet would decode as noise from the missing packet on, and at high
// resolutions, where a frame takes hundreds of packets, that happens often
// enough to be seen, so such frames are dropped.
//
// Author(s):
// Morten Palner Drescher (mdr@milestone.dk)
//
// History:
// 23 Jan 2025 Morten Palner Drescher  Created, Copenhagen, Denmark.
// 05 Dec 2026 Aaron Clauson           Drop frames that lost packets and return a frame as soon as its last packet
//                                     arrives (issue #1387).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------
using System;
using System.IO;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.net.RTP.Packetisation
{
    /// <summary>
    /// Based on https://github.com/BogdanovKirill/RtspClientSharp/blob/master/RtspClientSharp/MediaParsers/MJPEGVideoPayloadParser.cs
    /// Distributed under MIT License
    ///
    /// @author mdr@milestone.dk
    /// </summary>
    public class MJPEGDepacketiser
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<MJPEGDepacketiser>();

        #region Payload helper fields
        private const int JpegHeaderSize = 8;
        private const int RestartMarkerHeaderSize = 4;
        private const int QTableHeaderSize = 4;
        private const int JpegMaxSize = 16 * 1024 * 1024;

        /// <summary>
        /// The size of the JPEG header written in front of the scan data, without its quantisation tables and restart
        /// interval: SOI, APP0, SOF, the four Huffman tables and SOS.
        /// </summary>
        private const int JpegHeaderFixedSize = 485;

        private static readonly byte[] EndMarkerBytes = { 0xFF, 0xD9 };

        private static readonly byte[] DefaultQuantizers =
        {
            16, 11, 12, 14, 12, 10, 16, 14,
            13, 14, 18, 17, 16, 19, 24, 40,
            26, 24, 22, 22, 24, 49, 35, 37,
            29, 40, 58, 51, 61, 60, 57, 51,
            56, 55, 64, 72, 92, 78, 64, 68,
            87, 69, 55, 56, 80, 109, 81, 87,
            95, 98, 103, 104, 103, 62, 77, 113,
            121, 112, 100, 120, 92, 101, 103, 99,
            17, 18, 18, 24, 21, 24, 47, 26,
            26, 47, 99, 66, 56, 66, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99,
            99, 99, 99, 99, 99, 99, 99, 99
        };

        internal static readonly byte[] LumDcCodelens =
        {
            0, 1, 5, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0
        };

        internal static readonly byte[] LumDcSymbols =
        {
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11
        };

        internal static readonly byte[] LumAcCodelens =
        {
            0, 2, 1, 3, 3, 2, 4, 3, 5, 5, 4, 4, 0, 0, 1, 0x7d
        };

        internal static readonly byte[] LumAcSymbols =
        {
            0x01, 0x02, 0x03, 0x00, 0x04, 0x11, 0x05, 0x12,
            0x21, 0x31, 0x41, 0x06, 0x13, 0x51, 0x61, 0x07,
            0x22, 0x71, 0x14, 0x32, 0x81, 0x91, 0xa1, 0x08,
            0x23, 0x42, 0xb1, 0xc1, 0x15, 0x52, 0xd1, 0xf0,
            0x24, 0x33, 0x62, 0x72, 0x82, 0x09, 0x0a, 0x16,
            0x17, 0x18, 0x19, 0x1a, 0x25, 0x26, 0x27, 0x28,
            0x29, 0x2a, 0x34, 0x35, 0x36, 0x37, 0x38, 0x39,
            0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48, 0x49,
            0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58, 0x59,
            0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68, 0x69,
            0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78, 0x79,
            0x7a, 0x83, 0x84, 0x85, 0x86, 0x87, 0x88, 0x89,
            0x8a, 0x92, 0x93, 0x94, 0x95, 0x96, 0x97, 0x98,
            0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5, 0xa6, 0xa7,
            0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4, 0xb5, 0xb6,
            0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3, 0xc4, 0xc5,
            0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2, 0xd3, 0xd4,
            0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda, 0xe1, 0xe2,
            0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9, 0xea,
            0xf1, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
            0xf9, 0xfa
        };

        internal static readonly byte[] ChmDcCodelens =
        {
            0, 3, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0
        };

        internal static readonly byte[] ChmDcSymbols =
        {
            0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11
        };

        internal static readonly byte[] ChmAcCodelens =
        {
            0, 2, 1, 2, 4, 4, 3, 4, 7, 5, 4, 4, 0, 1, 2, 0x77
        };

        internal static readonly byte[] ChmAcSymbols =
        {
            0x00, 0x01, 0x02, 0x03, 0x11, 0x04, 0x05, 0x21,
            0x31, 0x06, 0x12, 0x41, 0x51, 0x07, 0x61, 0x71,
            0x13, 0x22, 0x32, 0x81, 0x08, 0x14, 0x42, 0x91,
            0xa1, 0xb1, 0xc1, 0x09, 0x23, 0x33, 0x52, 0xf0,
            0x15, 0x62, 0x72, 0xd1, 0x0a, 0x16, 0x24, 0x34,
            0xe1, 0x25, 0xf1, 0x17, 0x18, 0x19, 0x1a, 0x26,
            0x27, 0x28, 0x29, 0x2a, 0x35, 0x36, 0x37, 0x38,
            0x39, 0x3a, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48,
            0x49, 0x4a, 0x53, 0x54, 0x55, 0x56, 0x57, 0x58,
            0x59, 0x5a, 0x63, 0x64, 0x65, 0x66, 0x67, 0x68,
            0x69, 0x6a, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78,
            0x79, 0x7a, 0x82, 0x83, 0x84, 0x85, 0x86, 0x87,
            0x88, 0x89, 0x8a, 0x92, 0x93, 0x94, 0x95, 0x96,
            0x97, 0x98, 0x99, 0x9a, 0xa2, 0xa3, 0xa4, 0xa5,
            0xa6, 0xa7, 0xa8, 0xa9, 0xaa, 0xb2, 0xb3, 0xb4,
            0xb5, 0xb6, 0xb7, 0xb8, 0xb9, 0xba, 0xc2, 0xc3,
            0xc4, 0xc5, 0xc6, 0xc7, 0xc8, 0xc9, 0xca, 0xd2,
            0xd3, 0xd4, 0xd5, 0xd6, 0xd7, 0xd8, 0xd9, 0xda,
            0xe2, 0xe3, 0xe4, 0xe5, 0xe6, 0xe7, 0xe8, 0xe9,
            0xea, 0xf2, 0xf3, 0xf4, 0xf5, 0xf6, 0xf7, 0xf8,
            0xf9, 0xfa
        };

        /// <summary>
        /// The frame being reassembled, from its first packet on, or null if there isn't one.
        /// </summary>
        private MemoryStream _frameStream;

        /// <summary>
        /// How much scan data the frame being reassembled has, which is where the next packet's data goes.
        /// </summary>
        private int _scanLength;

        private ushort _lastSeqNum;
        private bool _haveLastSeqNum;

        private int _currentDri = -1;
        private int _currentQ = -1;
        private int _currentType = -1;
        private int _currentFrameWidth;
        private int _currentFrameHeight;

        private byte[] _jpegHeaderBytes;

        /// <summary>
        /// The quantisation tables the JPEG header was built with: one or two, each 64 bytes, or 128 if its bit in
        /// <see cref="_quantizationPrecision"/> is set.
        /// </summary>
        private byte[] _quantizationTables = new byte[0];
        private int _quantizationTablesLength;
        private int _quantizationPrecision;
        private bool _quantizationTablesChanged;

        /// <summary>
        /// The Q value the tables in <see cref="_quantizationTables"/> belong to, or -1 if there are none.
        /// </summary>
        private int _quantizationTablesQ = -1;

        #endregion

        /// <summary>
        /// Processes the payload of an RTP packet carrying part of an RFC 2435 JPEG frame.
        /// </summary>
        /// <param name="rtpPayload">The RTP payload, starting with the RTP JPEG header.</param>
        /// <param name="seqNum">The packet's sequence number, used to tell when packets have been lost.</param>
        /// <param name="timestamp">The packet's RTP timestamp.</param>
        /// <param name="markbit">The packet's marker bit, which the sender sets on the last packet of a frame.</param>
        /// <param name="isKeyFrame">Always true, every JPEG frame stands on its own.</param>
        /// <returns>A complete JPEG frame, if this packet completed one, otherwise null. A frame that lost a packet is
        /// dropped rather than returned.</returns>
        /// <remarks>
        /// A frame is complete when its scan data runs without a gap from its first packet and either ends with an end
        /// of image marker or ends in the packet with the marker bit set. Senders that do neither have each frame
        /// returned when the first packet of the next one arrives, as long as no packet was lost in between.
        /// </remarks>
        public virtual MemoryStream ProcessRTPPayload(byte[] rtpPayload, ushort seqNum, uint timestamp, int markbit, out bool isKeyFrame)
        {
            //MJPEG only contains full frames
            isKeyFrame = true;

            if (_haveLastSeqNum && seqNum == _lastSeqNum)
            {
                // A duplicate.
                return null;
            }

            bool inSequence = _haveLastSeqNum && seqNum == unchecked((ushort)(_lastSeqNum + 1));
            _lastSeqNum = seqNum;
            _haveLastSeqNum = true;

            if (rtpPayload == null || rtpPayload.Length < JpegHeaderSize)
            {
                DropFrame("a packet was too short to hold an RTP JPEG header");
                return null;
            }

            int offset = 1;
            int fragmentOffset = ReadUInt24(rtpPayload, offset);
            offset += 3;

            int type = rtpPayload[offset++];
            int q = rtpPayload[offset++];
            int width = rtpPayload[offset++] * 8;
            int height = rtpPayload[offset++] * 8;
            int dri = 0;

            if (type > 63)
            {
                if (rtpPayload.Length < offset + RestartMarkerHeaderSize)
                {
                    DropFrame("a packet was too short to hold its restart marker header");
                    return null;
                }

                dri = ReadUInt16(rtpPayload, offset);
                offset += RestartMarkerHeaderSize;
            }

            MemoryStream completedFrame = null;

            if (fragmentOffset == 0)
            {
                if (_frameStream != null)
                {
                    // The frame before this one never showed that it was complete. It is if no packet has been lost
                    // since its last one, as only its own packets can have come in between.
                    if (inSequence)
                    {
                        completedFrame = FinishFrame();
                    }
                    else
                    {
                        DropFrame("packets were lost");
                    }
                }

                if (!TryReadQuantizationTables(rtpPayload, ref offset, q))
                {
                    logger.LogDebug("MJPEG frame dropped, its quantisation tables could not be read (Q {Q}).", q);
                    return completedFrame;
                }

                if (width == 0 || height == 0)
                {
                    logger.LogDebug("MJPEG frame dropped, its RTP JPEG header has no width or height.");
                    return completedFrame;
                }

                if (_quantizationTablesChanged || _jpegHeaderBytes == null || _currentType != type || _currentQ != q ||
                    _currentFrameWidth != width || _currentFrameHeight != height || _currentDri != dri)
                {
                    _currentType = type;
                    _currentQ = q;
                    _currentFrameWidth = width;
                    _currentFrameHeight = height;
                    _currentDri = dri;
                    _quantizationTablesChanged = false;

                    ReInitializeJpegHeader();
                }

                _frameStream = new MemoryStream();
                _frameStream.Write(_jpegHeaderBytes, 0, _jpegHeaderBytes.Length);
                _scanLength = 0;
            }
            else if (_frameStream == null)
            {
                // The start of this frame was lost, or it began before this stream was joined, or it has already been
                // returned. Either way there is nothing to add this packet to.
                return null;
            }
            else if (!inSequence)
            {
                DropFrame("packets were lost");
                return null;
            }

            int dataSize = rtpPayload.Length - offset;

            if (_frameStream.Length + dataSize > JpegMaxSize)
            {
                DropFrame($"it was larger than {JpegMaxSize} bytes");
                return completedFrame;
            }

            // The marker bit can be trusted to end the frame once the fragment offsets have shown that they count the
            // scan data, as RFC 2435 has them do. SIPSorcery senders before 10.0.18 set the marker bit on every packet
            // of a frame but the last, and advanced the fragment offset by the packet size, so their marker bit can't.
            bool lastPacket = markbit != 0 && fragmentOffset > 0 && fragmentOffset == _scanLength;

            _frameStream.Write(rtpPayload, offset, dataSize);
            _scanLength += dataSize;

            if (completedFrame == null && (lastPacket || ScanEndsWithEndMarker()))
            {
                completedFrame = FinishFrame();
            }

            return completedFrame;
        }

        private uint ReadUInt32(byte[] buffer, int offset)
        {
            return (uint)(buffer[offset] << 24 |
                           buffer[offset + 1] << 16 |
                           buffer[offset + 2] << 8 |
                           buffer[offset + 3]);
        }

        private int ReadUInt24(byte[] buffer, int offset)
        {
            return buffer[offset] << 16 |
                   buffer[offset + 1] << 8 |
                   buffer[offset + 2];
        }

        private int ReadUInt16(byte[] buffer, int offset)
        {
            return (buffer[offset] << 8) | buffer[offset + 1];
        }

        private bool AreBytesEqual(byte[] bytes1, int offset1, int count1, byte[] bytes2, int offset2, int count2)
        {
            if (count1 != count2)
            {
                return false;
            }

            for (int i = 0; i < count1; i++)
            {
                if (bytes1[offset1 + i] != bytes2[offset2 + i])
                {
                    return false;
                }
            }

            return true;
        }

        private static bool EndsWith(byte[] array, int offset, int count, byte[] pattern)
        {
            int patternLength = pattern.Length;

            if (count < patternLength)
            {
                return false;
            }

            offset = offset + count - patternLength;

            for (int i = 0; i < patternLength; i++, offset++)
            {
                if (array[offset] != pattern[i])
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Whether the scan data ends with an end of image marker. The marker can't occur inside the scan data, where
        /// every 0xFF byte is followed by a zero byte or a restart marker, so if it is there the frame is complete.
        /// </summary>
        private bool ScanEndsWithEndMarker()
        {
            return _scanLength >= EndMarkerBytes.Length &&
                EndsWith(_frameStream.GetBuffer(), 0, (int)_frameStream.Length, EndMarkerBytes);
        }

        /// <summary>
        /// Reads the quantisation table header, if the Q value calls for one, and makes sure
        /// <see cref="_quantizationTables"/> holds the tables for the frame.
        /// </summary>
        /// <returns>False if there are no tables for the frame, in which case it can't be decoded.</returns>
        private bool TryReadQuantizationTables(byte[] rtpPayload, ref int offset, int q)
        {
            if (q < 128)
            {
                // The tables are derived from Q.
                if (_quantizationTablesQ != q)
                {
                    GenerateQuantizationTables(q);
                    _quantizationPrecision = 0;
                    _quantizationTablesQ = q;
                    _quantizationTablesChanged = true;
                }
                return true;
            }

            if (rtpPayload.Length < offset + QTableHeaderSize)
            {
                return false;
            }

            int precision = rtpPayload[offset + 1];
            int length = ReadUInt16(rtpPayload, offset + 2);
            offset += QTableHeaderSize;

            if (length > rtpPayload.Length - offset)
            {
                // RFC 2435 4.2: a packet whose length field is larger than what is left of it must be discarded.
                return false;
            }

            if (length == 0)
            {
                // Tables for Q 128 to 254 may be sent in an earlier frame only, Q 255 tables must come in every frame.
                return q != 255 && _quantizationTablesQ == q;
            }

            int firstTableLength = (precision & 0x01) != 0 ? 128 : 64;
            int secondTableLength = (precision & 0x02) != 0 ? 128 : 64;

            if (length < firstTableLength)
            {
                return false;
            }

            // Any tables past the two the YUV types use are ignored.
            int tablesLength = length >= firstTableLength + secondTableLength ? firstTableLength + secondTableLength : firstTableLength;
            int tablesPrecision = precision & (tablesLength > firstTableLength ? 0x03 : 0x01);

            if (_quantizationTablesQ != q || _quantizationPrecision != tablesPrecision ||
                !AreBytesEqual(rtpPayload, offset, tablesLength, _quantizationTables, 0, _quantizationTablesLength))
            {
                if (_quantizationTables.Length < tablesLength)
                {
                    _quantizationTables = new byte[tablesLength];
                }

                Buffer.BlockCopy(rtpPayload, offset, _quantizationTables, 0, tablesLength);
                _quantizationTablesLength = tablesLength;
                _quantizationPrecision = tablesPrecision;
                _quantizationTablesQ = q;
                _quantizationTablesChanged = true;
            }

            offset += length;
            return true;
        }

        private void ReInitializeJpegHeader()
        {
            var jpegHeaderSize = GetJpegHeaderSize(_currentDri);

            _jpegHeaderBytes = new byte[jpegHeaderSize];

            FillJpegHeader(_jpegHeaderBytes, _currentType, _currentFrameWidth, _currentFrameHeight, _currentDri);
        }

        private void GenerateQuantizationTables(int factor)
        {
            _quantizationTablesLength = 128;

            if (_quantizationTables.Length < _quantizationTablesLength)
            {
                _quantizationTables = new byte[_quantizationTablesLength];
            }

            int q;

            if (factor < 1)
            {
                factor = 1;
            }
            else if (factor > 99)
            {
                factor = 99;
            }

            if (factor < 50)
            {
                q = 5000 / factor;
            }
            else
            {
                q = 200 - factor * 2;
            }

            for (var i = 0; i < 128; ++i)
            {
                int newVal = (DefaultQuantizers[i] * q + 50) / 100;

                if (newVal < 1)
                {
                    newVal = 1;
                }
                else if (newVal > 255)
                {
                    newVal = 255;
                }

                _quantizationTables[i] = (byte)newVal;
            }
        }

        private int FirstQuantizationTableLength => (_quantizationPrecision & 0x01) != 0 ? 128 : 64;

        private int QuantizationTablesCount => _quantizationTablesLength > FirstQuantizationTableLength ? 2 : 1;

        private int GetJpegHeaderSize(int dri)
        {
            return JpegHeaderFixedSize + QuantizationTablesCount * 5 + _quantizationTablesLength + (dri > 0 ? 6 : 0);
        }

        private void FillJpegHeader(byte[] buffer, int type, int width, int height, int dri)
        {
            int qtablesCount = QuantizationTablesCount;
            int offset = 0;

            buffer[offset++] = 0xFF;
            buffer[offset++] = 0xD8;
            buffer[offset++] = 0xFF;
            buffer[offset++] = 0xe0;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x10;
            buffer[offset++] = (byte)'J';
            buffer[offset++] = (byte)'F';
            buffer[offset++] = (byte)'I';
            buffer[offset++] = (byte)'F';
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x01;
            buffer[offset++] = 0x01;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x01;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x01;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x00;

            if (dri > 0)
            {
                buffer[offset++] = 0xFF;
                buffer[offset++] = 0xdd;
                buffer[offset++] = 0x00;
                buffer[offset++] = 0x04;
                buffer[offset++] = (byte)(dri >> 8);
                buffer[offset++] = (byte)dri;
            }

            int qtablesOffset = 0;
            for (int table = 0; table < qtablesCount; table++)
            {
                int tablePrecision = (_quantizationPrecision >> table) & 0x01;
                int tableSize = tablePrecision != 0 ? 128 : 64;

                buffer[offset++] = 0xFF;
                buffer[offset++] = 0xdb;
                buffer[offset++] = 0x00;
                buffer[offset++] = (byte)(tableSize + 3);
                buffer[offset++] = (byte)((tablePrecision << 4) | table);
                Buffer.BlockCopy(_quantizationTables, qtablesOffset, buffer, offset, tableSize);
                qtablesOffset += tableSize;
                offset += tableSize;
            }

            buffer[offset++] = 0xFF;
            // Baseline JPEGs can only have 8 bit quantisation tables, so 16 bit ones need the extended sequential frame.
            buffer[offset++] = _quantizationPrecision == 0 ? (byte)0xc0 : (byte)0xc1;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x11;
            buffer[offset++] = 0x08;
            buffer[offset++] = (byte)(height >> 8);
            buffer[offset++] = (byte)height;
            buffer[offset++] = (byte)(width >> 8);
            buffer[offset++] = (byte)width;
            buffer[offset++] = 0x03;
            buffer[offset++] = 0x01;
            buffer[offset++] = (type & 1) != 0 ? (byte)0x22 : (byte)0x21;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x02;
            buffer[offset++] = 0x11;
            buffer[offset++] = qtablesCount == 1 ? (byte)0x00 : (byte)0x01;
            buffer[offset++] = 0x03;
            buffer[offset++] = 0x11;
            buffer[offset++] = qtablesCount == 1 ? (byte)0x00 : (byte)0x01;

            CreateHuffmanHeader(buffer, offset, LumDcCodelens, LumDcCodelens.Length, LumDcSymbols, LumDcSymbols.Length,
                0, 0);
            offset += 5 + LumDcCodelens.Length + LumDcSymbols.Length;

            CreateHuffmanHeader(buffer, offset, LumAcCodelens, LumAcCodelens.Length, LumAcSymbols, LumAcSymbols.Length,
                0, 1);
            offset += 5 + LumAcCodelens.Length + LumAcSymbols.Length;

            CreateHuffmanHeader(buffer, offset, ChmDcCodelens, ChmDcCodelens.Length, ChmDcSymbols, ChmDcSymbols.Length,
                1, 0);
            offset += 5 + ChmDcCodelens.Length + ChmDcSymbols.Length;

            CreateHuffmanHeader(buffer, offset, ChmAcCodelens, ChmAcCodelens.Length, ChmAcSymbols, ChmAcSymbols.Length,
                1, 1);
            offset += 5 + ChmAcCodelens.Length + ChmAcSymbols.Length;

            buffer[offset++] = 0xFF;
            buffer[offset++] = 0xda;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x0C;
            buffer[offset++] = 0x03;
            buffer[offset++] = 0x01;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x02;
            buffer[offset++] = 0x11;
            buffer[offset++] = 0x03;
            buffer[offset++] = 0x11;
            buffer[offset++] = 0x00;
            buffer[offset++] = 0x3F;
            buffer[offset] = 0x00;
        }

        private static void CreateHuffmanHeader(byte[] buffer, int offset, byte[] codelens, int ncodes, byte[] symbols,
            int nsymbols, int tableNo, int tableClass)
        {
            buffer[offset++] = 0xff;
            buffer[offset++] = 0xc4;
            buffer[offset++] = 0;
            buffer[offset++] = (byte)(3 + ncodes + nsymbols);
            buffer[offset++] = (byte)((tableClass << 4) | tableNo);
            Buffer.BlockCopy(codelens, 0, buffer, offset, ncodes);
            offset += ncodes;
            Buffer.BlockCopy(symbols, 0, buffer, offset, nsymbols);
        }

        /// <summary>
        /// Ends the frame being reassembled, adding an end of image marker if the sender left it out, and returns it.
        /// </summary>
        private MemoryStream FinishFrame()
        {
            var frame = _frameStream;
            _frameStream = null;

            if (!EndsWith(frame.GetBuffer(), 0, (int)frame.Length, EndMarkerBytes))
            {
                frame.Write(EndMarkerBytes, 0, EndMarkerBytes.Length);
            }

            return frame;
        }

        /// <summary>
        /// Abandons the frame being reassembled, if there is one.
        /// </summary>
        private void DropFrame(string reason)
        {
            if (_frameStream != null)
            {
                logger.LogDebug("MJPEG frame dropped, {Reason}.", reason);
                _frameStream = null;
            }
        }
    }
}
