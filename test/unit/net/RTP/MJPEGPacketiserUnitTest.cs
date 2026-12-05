//-----------------------------------------------------------------------------
// Filename: MJPEGPacketiserUnitTest.cs
//
// Description: Unit tests for the MJPEGPacketiser class. These pin the marker
// scanning behaviour of GetFrameData, in particular that the marker byte
// slices are tolerant of segments that run to the end of the frame. The SOS
// (start of scan) segment always runs to the end of the frame so any slicing
// change that throws on an out of range length breaks every MJPEG frame.
//
// Also checks the RTP JPEG header built for each frame (restart interval, type,
// dimensions, quantisation table order) and that frames RFC 2435 can't carry are
// rejected rather than sent (issue #1387).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 11 Jun 2026  Aaron Clauson   Created, Dublin, Ireland.
// 05 Dec 2026  Aaron Clauson   Header and rejection tests for issue #1387.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.net.RTP.Packetisation;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class MJPEGPacketiserUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public MJPEGPacketiserUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private static readonly byte[] _entropyData = Enumerable.Range(0x10, 24).Select(x => (byte)x).ToArray();

        /// <summary>
        /// Builds a minimal synthetic baseline JPEG frame: SOI, DQT (one 8 bit quantisation
        /// table), SOF0 (16x16, 3 components with 4:2:2 sampling) and SOS followed by entropy
        /// coded data, optionally terminated with an EOI marker.
        /// </summary>
        private static byte[] CreateTestJpegFrame(bool includeEoi)
        {
            var frame = new List<byte>();

            // SOI.
            frame.AddRange(new byte[] { 0xFF, 0xD8 });

            // DQT: length 67 (2 length bytes + 1 precision/table id byte + 64 table bytes).
            frame.AddRange(new byte[] { 0xFF, 0xDB, 0x00, 0x43, 0x00 });
            frame.AddRange(Enumerable.Range(1, 64).Select(x => (byte)x));

            // SOF0: length 17, 8 bit precision, 16x16, 3 components with 4:2:2 sampling factors.
            frame.AddRange(new byte[] { 0xFF, 0xC0, 0x00, 0x11, 0x08, 0x00, 0x10, 0x00, 0x10, 0x03,
                0x01, 0x21, 0x00,
                0x02, 0x11, 0x00,
                0x03, 0x11, 0x00 });

            // SOS: length 12, 3 components, then the entropy coded data.
            frame.AddRange(new byte[] { 0xFF, 0xDA, 0x00, 0x0C, 0x03, 0x01, 0x00, 0x02, 0x11, 0x03, 0x11, 0x00, 0x3F, 0x00 });
            frame.AddRange(_entropyData);

            if (includeEoi)
            {
                frame.AddRange(new byte[] { 0xFF, 0xD9 });
            }

            return frame.ToArray();
        }

        /// <summary>
        /// Tests that a frame terminated with an EOI marker is scanned without an exception and
        /// that the quantisation table, frame dimensions and scan data are extracted correctly.
        /// The SOS marker is closed by the trailing EOI marker, which exercises the slice whose
        /// nominal length extends past the end of the frame and must be clamped.
        /// </summary>
        [Fact]
        public void GetFrameDataWithEoiUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var frame = CreateTestJpegFrame(includeEoi: true);

            var data = MJPEGPacketiser.GetFrameData(frame, out var customData);

            Assert.NotNull(data);
            Assert.NotNull(data.Data);
            Assert.True(data.Data.Length >= _entropyData.Length);
            Assert.Equal(_entropyData, data.Data.Take(_entropyData.Length));

            Assert.Equal(255, customData.MjpegHeader.q);
            Assert.Equal(2, customData.MjpegHeader.width);   // 16 >> 3.
            Assert.Equal(2, customData.MjpegHeader.height);  // 16 >> 3.
            var qTable = Assert.Single(customData.QTables);
            Assert.Equal(Enumerable.Range(1, 64).Select(x => (byte)x), qTable);
        }

        /// <summary>
        /// Tests that a frame WITHOUT a trailing EOI marker is scanned without an exception. The
        /// SOS segment is then the final marker and runs to the end of the frame, exercising the
        /// end-of-scan slice whose nominal length always extends past the end of the frame.
        /// </summary>
        [Fact]
        public void GetFrameDataWithoutEoiUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var frame = CreateTestJpegFrame(includeEoi: false);

            var data = MJPEGPacketiser.GetFrameData(frame, out var customData);

            Assert.NotNull(data);
            Assert.Equal(_entropyData, data.Data);
            Assert.Single(customData.QTables);
        }

        /// <summary>
        /// The restart interval from the DRI segment is sent in the restart marker header in network byte order,
        /// followed by F and L set and a restart count of 0x3FFF, and the type is moved into the 64-127 range. It
        /// used to be byte swapped out of existence, so the receiver decoded restart markers as image data.
        /// </summary>
        [Theory]
        [InlineData(0x21, 64)]
        [InlineData(0x22, 65)]
        public void RestartIntervalSentInRestartMarkerHeaderUnitTest(byte lumaSampling, byte expectedType)
        {
            var jpeg = new TestJpegBuilder { LumaSampling = lumaSampling, RestartInterval = 0x0123, ScanData = TestJpegBuilder.CreateScanData(3000, restartEvery: 100) }.Build();

            var data = MJPEGPacketiser.GetFrameData(jpeg, out var customData);

            Assert.NotNull(data);
            Assert.Equal(expectedType, customData.MjpegHeader.type);
            Assert.True(customData.HasRestartMarker);

            var firstHeader = MJPEGPacketiser.GetMJPEGRTPHeader(customData, 0);
            Assert.Equal(new byte[] { 0x01, 0x23, 0xFF, 0xFF }, firstHeader.Skip(8).Take(4));
            // The quantisation table header follows the restart marker header in the first packet.
            Assert.Equal(new byte[] { 0x00, 0x00, 0x00, 0x40 }, firstHeader.Skip(12).Take(4));
            Assert.Equal(8 + 4 + 4 + 64, firstHeader.Length);

            var laterHeader = MJPEGPacketiser.GetMJPEGRTPHeader(customData, 1000);
            Assert.Equal(12, laterHeader.Length);
            Assert.Equal(new byte[] { 0x00, 0x03, 0xE8 }, laterHeader.Skip(1).Take(3));
            Assert.Equal(new byte[] { 0x01, 0x23, 0xFF, 0xFF }, laterHeader.Skip(8).Take(4));
        }

        /// <summary>
        /// A JPEG without a DRI segment, or with a zero restart interval, is sent as type 0 or 1 with no restart marker
        /// header.
        /// </summary>
        [Theory]
        [InlineData(0x21, 0, 0)]
        [InlineData(0x22, 0, 1)]
        [InlineData(0x22, -1, 1)]
        public void NoRestartIntervalUnitTest(byte lumaSampling, int restartInterval, byte expectedType)
        {
            var jpeg = new TestJpegBuilder { LumaSampling = lumaSampling, RestartInterval = restartInterval }.Build();

            var data = MJPEGPacketiser.GetFrameData(jpeg, out var customData);

            Assert.NotNull(data);
            Assert.Equal(expectedType, customData.MjpegHeader.type);
            Assert.False(customData.HasRestartMarker);
            Assert.Equal(8, MJPEGPacketiser.GetMJPEGRTPHeader(customData, 1000).Length);
        }

        /// <summary>
        /// Dimensions that are not a multiple of 8 are rounded up, so the receiver's frame has as many MCUs per row as
        /// the sender's. Rounding down gave 1366 pixel wide frames one MCU too few per row, which shears the image.
        /// </summary>
        [Theory]
        [InlineData(1366, 768, 171, 96)]
        [InlineData(1920, 1080, 240, 135)]
        [InlineData(641, 479, 81, 60)]
        [InlineData(2040, 2040, 255, 255)]
        public void DimensionsRoundedUpUnitTest(int width, int height, byte expectedWidth, byte expectedHeight)
        {
            var jpeg = new TestJpegBuilder { Width = width, Height = height }.Build();

            var data = MJPEGPacketiser.GetFrameData(jpeg, out var customData);

            Assert.NotNull(data);
            Assert.Equal(expectedWidth, customData.MjpegHeader.width);
            Assert.Equal(expectedHeight, customData.MjpegHeader.height);
        }

        /// <summary>
        /// Frames RFC 2435 can't describe are rejected rather than sent with a header the receiver would decode as
        /// noise: dimensions over 2040, which overflowed the one byte width and height fields, chroma subsampling other
        /// than 4:2:2 and 4:2:0, a component count other than three, and coding other than baseline sequential DCT.
        /// </summary>
        [Theory]
        [InlineData(2048, 1080, (byte)0x21, 3, (byte)0xC0, "2040x2040")]
        [InlineData(1920, 2041, (byte)0x21, 3, (byte)0xC0, "2040x2040")]
        [InlineData(3840, 2160, (byte)0x22, 3, (byte)0xC0, "2040x2040")]
        [InlineData(1920, 1080, (byte)0x11, 3, (byte)0xC0, "4:2:2")]
        [InlineData(1920, 1080, (byte)0x12, 3, (byte)0xC0, "4:2:2")]
        [InlineData(1920, 1080, (byte)0x41, 3, (byte)0xC0, "4:2:2")]
        [InlineData(1920, 1080, (byte)0x21, 1, (byte)0xC0, "three component")]
        [InlineData(1920, 1080, (byte)0x21, 3, (byte)0xC2, "baseline")]
        public void UnsupportedFrameRejectedUnitTest(int width, int height, byte lumaSampling, int components, byte sof, string expectedReason)
        {
            var jpeg = new TestJpegBuilder { Width = width, Height = height, LumaSampling = lumaSampling, Components = components, Sof = sof }.Build();

            Assert.Null(MJPEGPacketiser.GetFrameData(jpeg, out _));
            Assert.False(MJPEGPacketiser.TryParseFrame(jpeg, out _, out _, out string error));
            Assert.Contains(expectedReason, error);
        }

        /// <summary>
        /// Bytes inside a segment that look like markers, as an EXIF block can hold, are skipped over using the
        /// segment's length. Scanning byte by byte took them for real start of scan, start of frame, quantisation table
        /// and restart markers.
        /// </summary>
        [Fact]
        public void MarkerBytesInsideApplicationSegmentIgnoredUnitTest()
        {
            var scanData = TestJpegBuilder.CreateScanData(500);
            var plain = new TestJpegBuilder { ScanData = scanData, TwoQuantisationTables = true }.Build();
            var withApp = new TestJpegBuilder
            {
                ScanData = scanData,
                TwoQuantisationTables = true,
                ApplicationSegment = Enumerable.Repeat(new byte[] { 0xFF, 0xDA, 0x00, 0x0C, 0xFF, 0xC0, 0x00, 0x11, 0xFF, 0xDB, 0x00, 0x43, 0xFF, 0xD0 }, 20)
                    .SelectMany(x => x).ToArray(),
            }.Build();

            var plainData = MJPEGPacketiser.GetFrameData(plain, out var plainHeader);
            var appData = MJPEGPacketiser.GetFrameData(withApp, out var appHeader);

            Assert.NotNull(appData);
            Assert.Equal(plainData.Data, appData.Data);
            Assert.Equal(plainHeader.MjpegHeader.type, appHeader.MjpegHeader.type);
            Assert.False(appHeader.HasRestartMarker);
            Assert.Equal(2, appHeader.QTables.Count);
            Assert.Equal(MJPEGPacketiser.GetMJPEGRTPHeader(plainHeader, 0), MJPEGPacketiser.GetMJPEGRTPHeader(appHeader, 0));
        }

        /// <summary>
        /// The quantisation tables are sent luminance table first, then the chrominance table, whatever order the
        /// JPEG defines them in.
        /// </summary>
        [Fact]
        public void QuantisationTablesSentLuminanceFirstUnitTest()
        {
            var jpeg = new TestJpegBuilder { TwoQuantisationTables = true, ChromaTableFirst = true }.Build();

            var data = MJPEGPacketiser.GetFrameData(jpeg, out var customData);

            Assert.NotNull(data);
            Assert.Equal(2, customData.QTables.Count);
            Assert.Equal(TestJpegBuilder.LumaQuantisationTable, customData.QTables[0]);
            Assert.Equal(TestJpegBuilder.ChromaQuantisationTable, customData.QTables[1]);
            Assert.Equal(128, customData.MjpegHeaderQTable.GetLength());
        }

        /// <summary>
        /// The receiver rebuilds every frame with the standard Huffman tables, so a JPEG that carries them is sent and
        /// one coded with its own tables, as an encoder optimising its Huffman coding produces, is rejected.
        /// </summary>
        [Theory]
        [InlineData(false, false, true)]
        [InlineData(true, false, true)]
        [InlineData(true, true, false)]
        public void HuffmanTablesCheckedUnitTest(bool standardHuffmanTables, bool customLumaAcTable, bool expectSent)
        {
            var jpeg = new TestJpegBuilder { StandardHuffmanTables = standardHuffmanTables, CustomLumaAcHuffmanTable = customLumaAcTable }.Build();

            bool sent = MJPEGPacketiser.TryParseFrame(jpeg, out _, out _, out string error);

            Assert.Equal(expectSent, sent);
            if (!expectSent)
            {
                Assert.Contains("Huffman", error);
            }
        }

        /// <summary>
        /// Truncated or malformed frames are rejected without an exception.
        /// </summary>
        [Fact]
        public void TruncatedFrameRejectedUnitTest()
        {
            var jpeg = new TestJpegBuilder().Build();
            int sosPosition = IndexOf(jpeg, new byte[] { 0xFF, 0xDA });

            Assert.Null(MJPEGPacketiser.GetFrameData(new byte[0], out _));
            Assert.Null(MJPEGPacketiser.GetFrameData(new byte[] { 0xFF, 0xD8 }, out _));
            Assert.Null(MJPEGPacketiser.GetFrameData(new byte[] { 0x00, 0x01, 0x02, 0x03, 0x04 }, out _));

            for (int length = 3; length < sosPosition + 8; length++)
            {
                Assert.Null(MJPEGPacketiser.GetFrameData(jpeg.Take(length).ToArray(), out _));
            }
        }

        internal static int IndexOf(byte[] buffer, byte[] pattern, int start = 0)
        {
            for (int i = start; i <= buffer.Length - pattern.Length; i++)
            {
                if (buffer.AsSpan(i, pattern.Length).SequenceEqual(pattern))
                {
                    return i;
                }
            }
            return -1;
        }
    }

    /// <summary>
    /// Builds synthetic baseline JPEG frames for the MJPEG packetiser and depacketiser tests. The scan data is not
    /// real entropy coded data, which those classes never decode, but follows its rules: no 0xFF byte other than
    /// restart markers and the 0xFF 0x00 stuffing.
    /// </summary>
    internal sealed class TestJpegBuilder
    {
        public static readonly byte[] LumaQuantisationTable = Enumerable.Range(1, 64).Select(x => (byte)x).ToArray();
        public static readonly byte[] ChromaQuantisationTable = Enumerable.Range(101, 64).Select(x => (byte)x).ToArray();

        public int Width = 16;
        public int Height = 16;
        public byte LumaSampling = 0x21;
        public int Components = 3;
        public byte Sof = 0xC0;

        /// <summary>The DRI segment's restart interval, or -1 for no DRI segment.</summary>
        public int RestartInterval = -1;

        /// <summary>Whether the chrominance components have their own quantisation table, number 1.</summary>
        public bool TwoQuantisationTables;

        /// <summary>Whether the chrominance quantisation table is defined before the luminance one.</summary>
        public bool ChromaTableFirst;

        /// <summary>Whether to include DHT segments with the standard Huffman tables.</summary>
        public bool StandardHuffmanTables;

        /// <summary>Whether to change the luminance AC Huffman table so it is no longer the standard one.</summary>
        public bool CustomLumaAcHuffmanTable;

        /// <summary>An APP1 segment's contents, or null for none.</summary>
        public byte[] ApplicationSegment;

        public byte[] ScanData = CreateScanData(64);

        public bool IncludeEoi = true;

        public byte[] Build()
        {
            var frame = new List<byte> { 0xFF, 0xD8 };

            frame.AddRange(new byte[] { 0xFF, 0xE0, 0x00, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00 });

            if (ApplicationSegment != null)
            {
                AddSegment(frame, 0xE1, ApplicationSegment);
            }

            var lumaTable = new byte[] { 0x00 }.Concat(LumaQuantisationTable).ToArray();
            var chromaTable = new byte[] { 0x01 }.Concat(ChromaQuantisationTable).ToArray();
            if (!TwoQuantisationTables)
            {
                AddSegment(frame, 0xDB, lumaTable);
            }
            else if (ChromaTableFirst)
            {
                // Both tables in one DQT segment.
                AddSegment(frame, 0xDB, chromaTable.Concat(lumaTable).ToArray());
            }
            else
            {
                AddSegment(frame, 0xDB, lumaTable);
                AddSegment(frame, 0xDB, chromaTable);
            }

            if (RestartInterval >= 0)
            {
                AddSegment(frame, 0xDD, new byte[] { (byte)(RestartInterval >> 8), (byte)RestartInterval });
            }

            if (StandardHuffmanTables)
            {
                var lumaAcCodeLengths = (byte[])MJPEGDepacketiser.LumAcCodelens.Clone();
                if (CustomLumaAcHuffmanTable)
                {
                    // Move a code from length 16 to length 15, keeping the symbol count.
                    lumaAcCodeLengths[14]++;
                    lumaAcCodeLengths[15]--;
                }

                AddSegment(frame, 0xC4, new byte[] { 0x00 }.Concat(MJPEGDepacketiser.LumDcCodelens).Concat(MJPEGDepacketiser.LumDcSymbols)
                    .Concat(new byte[] { 0x10 }).Concat(lumaAcCodeLengths).Concat(MJPEGDepacketiser.LumAcSymbols).ToArray());
                AddSegment(frame, 0xC4, new byte[] { 0x01 }.Concat(MJPEGDepacketiser.ChmDcCodelens).Concat(MJPEGDepacketiser.ChmDcSymbols)
                    .Concat(new byte[] { 0x11 }).Concat(MJPEGDepacketiser.ChmAcCodelens).Concat(MJPEGDepacketiser.ChmAcSymbols).ToArray());
            }

            byte chromaTableId = TwoQuantisationTables ? (byte)1 : (byte)0;
            var sof = new List<byte> { 0x08, (byte)(Height >> 8), (byte)Height, (byte)(Width >> 8), (byte)Width, (byte)Components };
            for (int i = 0; i < Components; i++)
            {
                sof.AddRange(new byte[] { (byte)(i + 1), i == 0 ? LumaSampling : (byte)0x11, i == 0 ? (byte)0 : chromaTableId });
            }
            AddSegment(frame, Sof, sof.ToArray());

            var sos = new List<byte> { (byte)Components };
            for (int i = 0; i < Components; i++)
            {
                sos.AddRange(new byte[] { (byte)(i + 1), i == 0 ? (byte)0x00 : (byte)0x11 });
            }
            sos.AddRange(new byte[] { 0x00, 0x3F, 0x00 });
            AddSegment(frame, 0xDA, sos.ToArray());

            frame.AddRange(ScanData);

            if (IncludeEoi)
            {
                frame.AddRange(new byte[] { 0xFF, 0xD9 });
            }

            return frame.ToArray();
        }

        /// <summary>
        /// Scan data of the given length with some 0xFF 0x00 stuffing and, optionally, a restart marker every
        /// <paramref name="restartEvery"/> bytes.
        /// </summary>
        public static byte[] CreateScanData(int length, int restartEvery = 0, int seed = 0)
        {
            var data = new byte[length];
            int restart = 0;
            for (int i = 0; i < length; i++)
            {
                if (restartEvery > 0 && i % restartEvery == restartEvery - 2 && i + 1 < length)
                {
                    data[i] = 0xFF;
                    data[++i] = (byte)(0xD0 + (restart++ & 0x07));
                }
                else if (i % 37 == 36 && i + 1 < length)
                {
                    data[i] = 0xFF;
                    data[++i] = 0x00;
                }
                else
                {
                    data[i] = (byte)(0x10 + ((i + seed) % 0x60));
                }
            }

            // Scan data never ends part way through a marker or stuffing.
            if (length > 0 && data[length - 1] == 0xFF)
            {
                data[length - 1] = 0x10;
            }

            return data;
        }

        private static void AddSegment(List<byte> frame, byte marker, byte[] contents)
        {
            int length = contents.Length + 2;
            frame.AddRange(new byte[] { 0xFF, marker, (byte)(length >> 8), (byte)length });
            frame.AddRange(contents);
        }
    }
}
