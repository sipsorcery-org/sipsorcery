//-----------------------------------------------------------------------------
// Filename: MJPEGPacketiser.cs
//
// Description: The MJPEGPacketiser class provides functionality to packetize MJPEG (Motion JPEG) data for transmission over RTP (Real-time Transport Protocol).
// It includes methods to create RTP headers for MJPEG frames, process JPEG markers, and extract frame data.
// The class supports handling of quantization tables and restart markers in MJPEG streams.
// This class offers only support for YUV color space.
//
// RFC 2435 can only carry part of what a JPEG can hold: baseline sequential DCT
// frames of at most 2040x2040 pixels, with three components, 4:2:2 or 4:2:0
// chroma subsampling, 8 bit quantisation tables and the standard Huffman tables.
// A frame that falls outside that can't be decoded correctly by the receiver, so
// it is rejected rather than sent.
//
// Author(s):
// Morten Palner Drescher (mdr@milestone.dk)
//
// History:
// 21 Jan 2025    Morten Palner Drescher	Created, Copenhagen, Denmark.
// 05 Dec 2026    Aaron Clauson         Parse the JPEG by marker segment lengths, send the restart interval and
//                                      reject frames RFC 2435 can't carry (issue #1387).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------
using System;
using System.Collections.Generic;

namespace SIPSorcery.net.RTP.Packetisation
{
    /// <summary>
    /// This class offers packetisation of MJPEG to be sent over RTP. @author mdr@milestone.dk
    /// </summary>
    public class MJPEGPacketiser
    {
        /// <summary>
        /// The largest frame width or height RFC 2435 can describe: the header carries them in units of 8 pixels in a
        /// single byte.
        /// </summary>
        public const int MaxDimension = 2040;

        private const int QTableLength8Bit = 64;
        private const int QTableLength16Bit = 128;
        private const int JpegNumberOfComponents = 3; //Only support for YUV

        private const byte SOF2 = 0xC2;
        private const byte SOF15 = 0xCF;
        private const byte DHT = 0xC4;
        private const byte JPG = 0xC8;
        private const byte DAC = 0xCC;
        private const byte RST0 = 0xD0;
        private const byte RST7 = 0xD7;
        private const byte TEM = 0x01;

        public class Marker
        {
            public byte[] MarkerBytes;
            public byte Type;
            public int StartPosition = -1;
        }
        public struct MJPEG
        {
            public MJPEG()
            {
                MjpegHeader = new MJPEGHeader();
                MjpegHeaderQTable = new MJPEGHeaderQTable();
                MjpegHeaderRestartMarker = new MJPEGHeaderRestartMarker();
                QTables = new List<byte[]>();
                HasRestartMarker = false;
            }
            public MJPEGHeader MjpegHeader;
            public MJPEGHeaderQTable MjpegHeaderQTable;
            public MJPEGHeaderRestartMarker MjpegHeaderRestartMarker;
            public bool HasRestartMarker;
            public List<byte[]> QTables;
        }

        public class MJPEGData
        {
            public byte[] Data;
        }

        public class MJPEGHeader
        {
            public byte tspec = (int)JpegHeaderTypesSpec.jpegHeaderTypeSpec_Progressive;
            public byte offsetHigh = 0;
            public byte offsetMid = 0;
            public byte offsetLow = 0;
            public byte type = (int)JpegHeaderTypes.jpegHeaderType_422;
            public byte q = 0;
            public byte width = 0;
            public byte height = 0;

            public void SetOffset(int offset)
            {
                offsetHigh = (byte)((offset >> 16) & 0xFF);
                offsetMid = (byte)((offset >> 8) & 0xFF);
                offsetLow = (byte)((offset >> 0) & 0xFF);
            }

            /// <summary>
            /// Sets the width field, in 8 pixel blocks. A width that is not a multiple of 8 is rounded up so the
            /// receiver's frame covers the same number of MCUs as the sender's.
            /// </summary>
            public void SetWidth(int width)
            {
                this.width = (byte)((width + 7) >> 3);
            }

            /// <summary>
            /// Sets the height field, in 8 pixel blocks, rounded up as for <see cref="SetWidth(int)"/>.
            /// </summary>
            public void SetHeight(int height)
            {
                this.height = (byte)((height + 7) >> 3);
            }
        }

        public class MJPEGHeaderQTable
        {
            public byte mbz = 0;
            public byte precision = 0;
            public byte lengthHigh = 0;
            public byte lengthLow = 0;

            public static int GetSize() { return 4; }

            public void SetLength(int length)
            {
                lengthHigh = (byte)((length >> 8) & 0xff);
                lengthLow = (byte)((length >> 0) & 0xff);
            }

            public int GetLength()
            {
                return (lengthHigh << 8) | lengthLow;
            }
        }

        public class MJPEGHeaderRestartMarker
        {
            public ushort RestartInterval = 0;
            public byte IsFirst = 1;
            public byte IsLast = 1;
            public int RestartCount = 0x3FFF;
        }

        public enum JpegComponents
        {
            jpegComponent_Y = 0,
            jpegComponent_U,
            jpegComponent_V
        }

        public enum JpegHeaderTypes
        {
            jpegHeaderType_422 = 0,
            jpegHeaderType_420,
            jpegHeaderType_422wRestartMarkers = 64,
            jpegHeaderType_420wRestartMarkers = 65
        }

        public enum JpegHeaderTypesSpec
        {
            jpegHeaderTypeSpec_Progressive = 0,
            jpegHeaderTypeSpec_OddFiled,
            jpegHeaderTypeSpec_EvenFiled,
            jpegHeaderTypeSpec_OddAndEvenFileds
        }

        public enum JpegMarkerTypes
        {
            jmt_BeginMarker = 0xFF,
            jmt_NotAmarker = 0x00,

            jmt_SOI = 0xD8,
            jmt_EOI = 0xD9,

            jmt_SOF0 = 0xC0,
            jmt_SOF1 = 0xC1,

            jmt_DQT = 0xDB,

            jmt_SOS = 0xDA,
            jmt_DRI = 0xDD
        }

        /// <summary>
        /// Create an RTP header for an MJPEG frame fragment. Typically it will not be a full frame due to the frame
        /// size. This method does not support multiple frames in one packet.
        /// </summary>
        /// <remarks>
        /// Each packet contains a special JPEG header which immediately follows the rtp header.the first 8 bytes of
        /// this header, called the "main jpeg header", are as follows: <code> 0 1 2 3 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6
        /// 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+ |
        /// type-specific | fragment offset | +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+ | type |
        /// q | width | height | +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+ </code> All fields in
        /// this header except for the fragment offset field must remain the same in all packets that correspond to the
        /// same jpeg frame. A restart marker header and/or quantization table header may follow this header, depending
        /// on the values of the type and q fields.
        /// </remarks>
        /// <param name="customData">The MJPEG header to be written into bytes</param>
        /// <param name="offset">The offset of current RTP package</param>
        /// <returns></returns>
        public static byte[] GetMJPEGRTPHeader(MJPEG customData, int offset)
        {
            customData.MjpegHeader.SetOffset(offset);

            bool includeQTables = customData.MjpegHeaderQTable.GetLength() > 0 && customData.QTables.Count > 0 && offset == 0;
            int qTablesLength = 0;
            if (includeQTables)
            {
                foreach (var qTable in customData.QTables)
                {
                    qTablesLength += qTable.Length;
                }
            }

            var header = new byte[8 + (customData.HasRestartMarker ? 4 : 0) + (includeQTables ? MJPEGHeaderQTable.GetSize() + qTablesLength : 0)];

            var mainHeader = customData.MjpegHeader;
            header[0] = mainHeader.tspec;
            header[1] = mainHeader.offsetHigh;
            header[2] = mainHeader.offsetMid;
            header[3] = mainHeader.offsetLow;
            header[4] = mainHeader.type;
            header[5] = mainHeader.q;
            header[6] = mainHeader.width;
            header[7] = mainHeader.height;
            int pos = 8;

            if (customData.HasRestartMarker)
            {
                // RFC 2435 3.1.7: the restart interval, in network byte order, then the F and L bits and a 14 bit
                // restart count. F and L set with a count of 0x3FFF mean the packets are not split on restart interval
                // boundaries, so the receiver has to reassemble the whole frame before decoding it.
                var restartMarker = customData.MjpegHeaderRestartMarker;
                int flagsAndCount = ((restartMarker.IsFirst & 0x01) << 15) | ((restartMarker.IsLast & 0x01) << 14) | (restartMarker.RestartCount & 0x3FFF);
                header[pos++] = (byte)(restartMarker.RestartInterval >> 8);
                header[pos++] = (byte)restartMarker.RestartInterval;
                header[pos++] = (byte)(flagsAndCount >> 8);
                header[pos++] = (byte)flagsAndCount;
            }

            if (includeQTables)
            {
                header[pos++] = customData.MjpegHeaderQTable.mbz;
                header[pos++] = customData.MjpegHeaderQTable.precision;
                header[pos++] = customData.MjpegHeaderQTable.lengthHigh;
                header[pos++] = customData.MjpegHeaderQTable.lengthLow;

                foreach (var qTable in customData.QTables)
                {
                    Buffer.BlockCopy(qTable, 0, header, pos, qTable.Length);
                    pos += qTable.Length;
                }
            }

            return header;
        }

        /// <summary>
        /// Parses the frame's marker segments and builds the RTPHeader data. Returns the scan data, from the end of the
        /// start of scan header to the end of the frame, or null if the frame can't be sent with RFC 2435 (see
        /// <see cref="MaxDimension"/> and the remarks on the class).
        /// </summary>
        /// <param name="jpegFrame">The entire frame data</param>
        /// <param name="customData">RTPHeader data in a readable structure</param>
        /// <returns></returns>
        public static MJPEGData GetFrameData(byte[] jpegFrame, out MJPEG customData)
        {
            if (!TryParseFrame(jpegFrame, out customData, out int scanOffset, out _))
            {
                return null;
            }

            return new MJPEGData() { Data = jpegFrame.AsSpan(scanOffset).ToArray() };
        }

        /// <summary>
        /// Walks the marker segments of a JPEG frame, using their lengths so that bytes inside a segment (an EXIF
        /// thumbnail, a comment) are never mistaken for markers, and builds the RTP JPEG header for it.
        /// </summary>
        /// <param name="jpegFrame">The JPEG frame.</param>
        /// <param name="customData">The RTP JPEG header fields for the frame.</param>
        /// <param name="scanOffset">The position of the scan data in the frame, just after the start of scan header.
        /// Everything from there to the end of the frame is the payload to send.</param>
        /// <param name="error">If the frame can't be sent, why not.</param>
        /// <returns>True if the frame can be sent.</returns>
        internal static bool TryParseFrame(ReadOnlySpan<byte> jpegFrame, out MJPEG customData, out int scanOffset, out string error)
        {
            customData = new MJPEG();
            scanOffset = 0;
            error = null;

            if (jpegFrame.Length < 4 || jpegFrame[0] != (byte)JpegMarkerTypes.jmt_BeginMarker || jpegFrame[1] != (byte)JpegMarkerTypes.jmt_SOI)
            {
                error = "the frame does not start with a JPEG start of image marker";
                return false;
            }

            var qTables = new byte[4][];
            var qTable16Bit = new bool[4];
            // Indexed by (table class << 2) | table id: 0 = not defined, 1 = the standard table, -1 = a custom table.
            var huffmanTables = new sbyte[8];
            bool haveFrameHeader = false;
            int width = 0, height = 0;
            int type = 0;
            var componentIds = new byte[JpegNumberOfComponents];
            var componentQTables = new byte[JpegNumberOfComponents];
            int restartInterval = 0;

            int pos = 2;
            while (true)
            {
                if (pos >= jpegFrame.Length)
                {
                    error = "the frame has no start of scan marker";
                    return false;
                }

                if (jpegFrame[pos] != (byte)JpegMarkerTypes.jmt_BeginMarker)
                {
                    error = $"expected a JPEG marker at byte {pos}";
                    return false;
                }

                // Any number of 0xFF fill bytes can precede a marker.
                while (pos < jpegFrame.Length && jpegFrame[pos] == (byte)JpegMarkerTypes.jmt_BeginMarker)
                {
                    pos++;
                }

                if (pos >= jpegFrame.Length)
                {
                    error = "the frame has no start of scan marker";
                    return false;
                }

                byte marker = jpegFrame[pos++];

                if (marker == (byte)JpegMarkerTypes.jmt_SOI || marker == TEM || (marker >= RST0 && marker <= RST7))
                {
                    // Markers that stand alone, without a length or a segment.
                    continue;
                }
                else if (marker == (byte)JpegMarkerTypes.jmt_EOI)
                {
                    error = "the frame has no start of scan marker";
                    return false;
                }

                if (pos + 2 > jpegFrame.Length)
                {
                    error = $"the JPEG marker 0x{marker:X2} segment is truncated";
                    return false;
                }

                int segmentLength = (jpegFrame[pos] << 8) | jpegFrame[pos + 1];
                if (segmentLength < 2 || pos + segmentLength > jpegFrame.Length)
                {
                    error = $"the JPEG marker 0x{marker:X2} segment is truncated";
                    return false;
                }

                var segment = jpegFrame.Slice(pos + 2, segmentLength - 2);
                pos += segmentLength;

                switch (marker)
                {
                    case (byte)JpegMarkerTypes.jmt_SOF0:
                    case (byte)JpegMarkerTypes.jmt_SOF1:
                        if (!TryParseFrameHeader(segment, out width, out height, out type, componentIds, componentQTables, out error))
                        {
                            return false;
                        }
                        haveFrameHeader = true;
                        break;

                    case (byte)JpegMarkerTypes.jmt_DQT:
                        if (!TryParseQuantisationTables(segment, qTables, qTable16Bit, out error))
                        {
                            return false;
                        }
                        break;

                    case DHT:
                        if (!TryParseHuffmanTables(segment, huffmanTables, out error))
                        {
                            return false;
                        }
                        break;

                    case (byte)JpegMarkerTypes.jmt_DRI:
                        if (segment.Length < 2)
                        {
                            error = "the JPEG restart interval segment is truncated";
                            return false;
                        }
                        restartInterval = (segment[0] << 8) | segment[1];
                        break;

                    case (byte)JpegMarkerTypes.jmt_SOS:
                        if (!haveFrameHeader)
                        {
                            error = "the frame has no start of frame marker before its start of scan";
                            return false;
                        }

                        if (!CheckScanHeader(segment, componentIds, huffmanTables, out error) ||
                            !TryGetQuantisationTables(componentQTables, qTables, qTable16Bit, customData.QTables, out error))
                        {
                            return false;
                        }

                        int qTablesLength = 0;
                        foreach (var qTable in customData.QTables)
                        {
                            qTablesLength += qTable.Length;
                        }

                        customData.HasRestartMarker = restartInterval > 0;
                        customData.MjpegHeaderRestartMarker.RestartInterval = (ushort)restartInterval;
                        customData.MjpegHeader.type = (byte)(type + (restartInterval > 0 ? (int)JpegHeaderTypes.jpegHeaderType_422wRestartMarkers : 0));
                        customData.MjpegHeader.q = 255;
                        customData.MjpegHeader.SetWidth(width);
                        customData.MjpegHeader.SetHeight(height);
                        customData.MjpegHeaderQTable.precision = 0;
                        customData.MjpegHeaderQTable.SetLength(qTablesLength);

                        scanOffset = pos;
                        return true;

                    default:
                        // DHT (0xC4) is in this range too but has its own case above.
                        if (marker >= SOF2 && marker <= SOF15 && marker != JPG && marker != DAC)
                        {
                            error = $"the JPEG is coded with SOF{marker - (byte)JpegMarkerTypes.jmt_SOF0}, RFC 2435 can only carry baseline sequential DCT JPEGs";
                            return false;
                        }
                        // Application and comment segments are not sent.
                        break;
                }
            }
        }

        /// <summary>
        /// Checks the frame header against what RFC 2435 types 0 and 1 describe and gets the frame's dimensions and
        /// type.
        /// </summary>
        private static bool TryParseFrameHeader(ReadOnlySpan<byte> segment, out int width, out int height, out int type,
            byte[] componentIds, byte[] componentQTables, out string error)
        {
            width = 0;
            height = 0;
            type = 0;
            error = null;

            if (segment.Length < 6)
            {
                error = "the JPEG start of frame segment is truncated";
                return false;
            }

            int precision = segment[0];
            height = (segment[1] << 8) | segment[2];
            width = (segment[3] << 8) | segment[4];
            int numberOfComponents = segment[5];

            if (precision != 8)
            {
                error = $"the JPEG has {precision} bit samples, RFC 2435 can only carry 8 bit samples";
                return false;
            }

            if (width == 0 || height == 0)
            {
                error = "the JPEG start of frame has no width or height";
                return false;
            }

            if (width > MaxDimension || height > MaxDimension)
            {
                error = $"the JPEG is {width}x{height}, RFC 2435 can only carry frames up to {MaxDimension}x{MaxDimension}";
                return false;
            }

            if (numberOfComponents != JpegNumberOfComponents)
            {
                error = $"the JPEG has {numberOfComponents} components, RFC 2435 can only carry three component YUV JPEGs";
                return false;
            }

            if (segment.Length < 6 + 3 * numberOfComponents)
            {
                error = "the JPEG start of frame segment is truncated";
                return false;
            }

            var horizontal = new int[JpegNumberOfComponents];
            var vertical = new int[JpegNumberOfComponents];
            for (int i = 0; i < JpegNumberOfComponents; i++)
            {
                componentIds[i] = segment[6 + 3 * i];
                horizontal[i] = segment[7 + 3 * i] >> 4;
                vertical[i] = segment[7 + 3 * i] & 0x0F;
                componentQTables[i] = segment[8 + 3 * i];
            }

            bool chromaNotSubsampled = horizontal[1] == 1 && vertical[1] == 1 && horizontal[2] == 1 && vertical[2] == 1;

            if (chromaNotSubsampled && horizontal[0] == 2 && vertical[0] == 1)
            {
                type = (int)JpegHeaderTypes.jpegHeaderType_422;
            }
            else if (chromaNotSubsampled && horizontal[0] == 2 && vertical[0] == 2)
            {
                type = (int)JpegHeaderTypes.jpegHeaderType_420;
            }
            else
            {
                error = $"the JPEG's sampling factors are Y {horizontal[0]}x{vertical[0]}, Cb {horizontal[1]}x{vertical[1]} and " +
                    $"Cr {horizontal[2]}x{vertical[2]}, RFC 2435 can only carry 4:2:2 (Y 2x1) or 4:2:0 (Y 2x2) chroma subsampling";
                return false;
            }

            return true;
        }

        private static bool TryParseQuantisationTables(ReadOnlySpan<byte> segment, byte[][] qTables, bool[] qTable16Bit, out string error)
        {
            error = null;
            int pos = 0;

            while (pos < segment.Length)
            {
                int precision = segment[pos] >> 4;
                int tableId = segment[pos] & 0x0F;
                int tableLength = precision == 0 ? QTableLength8Bit : QTableLength16Bit;

                if (tableId > 3 || precision > 1 || pos + 1 + tableLength > segment.Length)
                {
                    error = "the JPEG quantisation table segment is malformed";
                    return false;
                }

                qTables[tableId] = segment.Slice(pos + 1, tableLength).ToArray();
                qTable16Bit[tableId] = precision != 0;
                pos += 1 + tableLength;
            }

            return true;
        }

        private static bool TryParseHuffmanTables(ReadOnlySpan<byte> segment, sbyte[] huffmanTables, out string error)
        {
            error = null;
            int pos = 0;

            while (pos < segment.Length)
            {
                if (pos + 17 > segment.Length)
                {
                    error = "the JPEG Huffman table segment is malformed";
                    return false;
                }

                int tableClass = segment[pos] >> 4;
                int tableId = segment[pos] & 0x0F;
                int symbolCount = 0;
                for (int i = 1; i <= 16; i++)
                {
                    symbolCount += segment[pos + i];
                }

                if (tableClass > 1 || tableId > 3 || pos + 17 + symbolCount > segment.Length)
                {
                    error = "the JPEG Huffman table segment is malformed";
                    return false;
                }

                var table = segment.Slice(pos + 1, 16 + symbolCount);
                huffmanTables[(tableClass << 2) | tableId] = IsStandardHuffmanTable(tableClass, tableId, table) ? (sbyte)1 : (sbyte)-1;
                pos += 17 + symbolCount;
            }

            return true;
        }

        /// <summary>
        /// The receiver always rebuilds the JPEG with the standard Huffman tables (JPEG Annex K.3, RFC 2435 section 3.1.3):
        /// luminance tables as number 0 and chrominance tables as number 1.
        /// </summary>
        private static bool IsStandardHuffmanTable(int tableClass, int tableId, ReadOnlySpan<byte> table)
        {
            byte[] codeLengths;
            byte[] symbols;

            switch ((tableClass << 2) | tableId)
            {
                case 0:
                    codeLengths = MJPEGDepacketiser.LumDcCodelens;
                    symbols = MJPEGDepacketiser.LumDcSymbols;
                    break;
                case 1:
                    codeLengths = MJPEGDepacketiser.ChmDcCodelens;
                    symbols = MJPEGDepacketiser.ChmDcSymbols;
                    break;
                case 4:
                    codeLengths = MJPEGDepacketiser.LumAcCodelens;
                    symbols = MJPEGDepacketiser.LumAcSymbols;
                    break;
                case 5:
                    codeLengths = MJPEGDepacketiser.ChmAcCodelens;
                    symbols = MJPEGDepacketiser.ChmAcSymbols;
                    break;
                default:
                    return false;
            }

            return table.Length == codeLengths.Length + symbols.Length &&
                table.Slice(0, codeLengths.Length).SequenceEqual(codeLengths) &&
                table.Slice(codeLengths.Length).SequenceEqual(symbols);
        }

        /// <summary>
        /// Checks the scan is the single interleaved scan, using Huffman tables 0 for luminance and 1 for chrominance,
        /// that RFC 2435 types 0 and 1 describe, and that any Huffman tables the JPEG defines for it are the standard
        /// ones. A JPEG with no Huffman tables at all, as some MJPEG cameras send, uses the standard ones.
        /// </summary>
        private static bool CheckScanHeader(ReadOnlySpan<byte> segment, byte[] componentIds, sbyte[] huffmanTables, out string error)
        {
            error = null;

            int numberOfComponents = segment.Length > 0 ? segment[0] : 0;
            if (numberOfComponents != JpegNumberOfComponents)
            {
                error = "the JPEG's scan does not interleave all three components, RFC 2435 can only carry a single interleaved scan";
                return false;
            }

            if (segment.Length < 1 + 2 * numberOfComponents)
            {
                error = "the JPEG start of scan segment is truncated";
                return false;
            }

            for (int i = 0; i < JpegNumberOfComponents; i++)
            {
                byte componentId = segment[1 + 2 * i];
                int dcTable = segment[2 + 2 * i] >> 4;
                int acTable = segment[2 + 2 * i] & 0x0F;
                int expectedTable = i == 0 ? 0 : 1;

                if (componentId != componentIds[i])
                {
                    error = "the JPEG's scan does not list the components in the order of its start of frame";
                    return false;
                }

                if (dcTable != expectedTable || acTable != expectedTable)
                {
                    error = "the JPEG's scan does not use Huffman tables 0 for luminance and 1 for chrominance, as RFC 2435 requires";
                    return false;
                }

                if (huffmanTables[dcTable] < 0 || huffmanTables[(1 << 2) | acTable] < 0)
                {
                    error = "the JPEG has custom Huffman tables, RFC 2435 can only carry JPEGs coded with the standard tables";
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        /// Gets the quantisation tables in the order RFC 2435 sends them: the luminance table, then the table the two
        /// chrominance components share, unless that is the same table.
        /// </summary>
        private static bool TryGetQuantisationTables(byte[] componentQTables, byte[][] qTables, bool[] qTable16Bit, List<byte[]> tables, out string error)
        {
            error = null;

            int lumaTable = componentQTables[0];
            int chromaTable = componentQTables[1];

            if (componentQTables[2] != chromaTable)
            {
                error = "the JPEG's chrominance components use different quantisation tables, RFC 2435 needs them to share one";
                return false;
            }

            if (lumaTable > 3 || chromaTable > 3 || qTables[lumaTable] == null || qTables[chromaTable] == null)
            {
                error = "the JPEG is missing a quantisation table";
                return false;
            }

            if (qTable16Bit[lumaTable] || qTable16Bit[chromaTable])
            {
                error = "the JPEG has 16 bit quantisation tables, only 8 bit tables are supported";
                return false;
            }

            tables.Add(qTables[lumaTable]);
            if (chromaTable != lumaTable)
            {
                tables.Add(qTables[chromaTable]);
            }

            return true;
        }
    }
}
