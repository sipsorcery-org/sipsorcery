//-----------------------------------------------------------------------------
// Author(s):
// Aaron Clauson
// 
// History:
// 
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTPHeaderUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public RTPHeaderUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public void GetHeaderTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            RTPHeader rtpHeader = new RTPHeader();
            byte[] headerBuffer = rtpHeader.GetHeader(1, 0, 1);

            int byteNum = 1;
            foreach (byte headerByte in headerBuffer)
            {
                logger.LogDebug("{ByteNum}: {HeaderByte}", byteNum, headerByte.ToString("x"));
                byteNum++;
            }
        }

        [Fact]
        public void HeaderRoundTripTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            RTPHeader src = new RTPHeader();
            byte[] headerBuffer = src.GetHeader(1, 0, 1);
            RTPHeader dst = new RTPHeader(headerBuffer);

            logger.LogDebug("Versions: {SrcVersion}, {DstVersion}", src.Version, dst.Version);
            logger.LogDebug("PaddingFlag: {SrcPaddingFlag}, {DstPaddingFlag}", src.PaddingFlag, dst.PaddingFlag);
            logger.LogDebug("HeaderExtensionFlag: {SrcHeaderExtensionFlag}, {DstHeaderExtensionFlag}", src.HeaderExtensionFlag, dst.HeaderExtensionFlag);
            logger.LogDebug("CSRCCount: {SrcCSRCCount}, {DstCSRCCount}", src.CSRCCount, dst.CSRCCount);
            logger.LogDebug("MarkerBit: {SrcMarkerBit}, {DstMarkerBit}", src.MarkerBit, dst.MarkerBit);
            logger.LogDebug("PayloadType: {SrcPayloadType}, {DstPayloadType}", src.PayloadType, dst.PayloadType);
            logger.LogDebug("SequenceNumber: {SrcSequenceNumber}, {DstSequenceNumber}", src.SequenceNumber, dst.SequenceNumber);
            logger.LogDebug("Timestamp: {SrcTimestamp}, {DstTimestamp}", src.Timestamp, dst.Timestamp);
            logger.LogDebug("SyncSource: {SrcSyncSource}, {DstSyncSource}", src.SyncSource, dst.SyncSource);

            logger.LogDebug("Raw Header: {RawHeader}", System.Text.Encoding.ASCII.GetString(headerBuffer, 0, headerBuffer.Length));

            Assert.True(src.Version == dst.Version, "Version was mismatched.");
            Assert.True(src.PaddingFlag == dst.PaddingFlag, "PaddingFlag was mismatched.");
            Assert.True(src.HeaderExtensionFlag == dst.HeaderExtensionFlag, "HeaderExtensionFlag was mismatched.");
            Assert.True(src.CSRCCount == dst.CSRCCount, "CSRCCount was mismatched.");
            Assert.True(src.MarkerBit == dst.MarkerBit, "MarkerBit was mismatched.");
            Assert.True(src.SequenceNumber == dst.SequenceNumber, "PayloadType was mismatched.");
            Assert.True(src.HeaderExtensionFlag == dst.HeaderExtensionFlag, "SequenceNumber was mismatched.");
            Assert.True(src.Timestamp == dst.Timestamp, "Timestamp was mismatched.");
            Assert.True(src.SyncSource == dst.SyncSource, "SyncSource was mismatched.");
        }

        [Fact]
        public void CustomisedHeaderRoundTripTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            RTPHeader src = new RTPHeader();
            src.Version = 3;
            src.PaddingFlag = 1;
            src.HeaderExtensionFlag = 1;
            src.MarkerBit = 1;
            src.CSRCCount = 3;
            src.PayloadType = (int)SDPWellKnownMediaFormatsEnum.PCMA;

            byte[] headerBuffer = src.GetHeader(1, 0, 1);

            RTPHeader dst = new RTPHeader(headerBuffer);

            logger.LogDebug("Versions: {SrcVersion}, {DstVersion}", src.Version, dst.Version);
            logger.LogDebug("PaddingFlag: {SrcPaddingFlag}, {DstPaddingFlag}", src.PaddingFlag, dst.PaddingFlag);
            logger.LogDebug("HeaderExtensionFlag: {SrcHeaderExtensionFlag}, {DstHeaderExtensionFlag}", src.HeaderExtensionFlag, dst.HeaderExtensionFlag);
            logger.LogDebug("CSRCCount: {SrcCSRCCount}, {DstCSRCCount}", src.CSRCCount, dst.CSRCCount);
            logger.LogDebug("MarkerBit: {SrcMarkerBit}, {DstMarkerBit}", src.MarkerBit, dst.MarkerBit);
            logger.LogDebug("PayloadType: {SrcPayloadType}, {DstPayloadType}", src.PayloadType, dst.PayloadType);
            logger.LogDebug("SequenceNumber: {SrcSequenceNumber}, {DstSequenceNumber}", src.SequenceNumber, dst.SequenceNumber);
            logger.LogDebug("Timestamp: {SrcTimestamp}, {DstTimestamp}", src.Timestamp, dst.Timestamp);
            logger.LogDebug("SyncSource: {SrcSyncSource}, {DstSyncSource}", src.SyncSource, dst.SyncSource);

            string rawHeader = null;
            foreach (byte headerByte in headerBuffer)
            {
                rawHeader += headerByte.ToString("x");
            }

            logger.LogDebug("Raw Header: {RawHeader}", rawHeader);

            Assert.True(src.Version == dst.Version, "Version was mismatched.");
            Assert.True(src.PaddingFlag == dst.PaddingFlag, "PaddingFlag was mismatched.");
            Assert.True(src.HeaderExtensionFlag == dst.HeaderExtensionFlag, "HeaderExtensionFlag was mismatched.");
            Assert.True(src.CSRCCount == dst.CSRCCount, "CSRCCount was mismatched.");
            Assert.True(src.MarkerBit == dst.MarkerBit, "MarkerBit was mismatched.");
            Assert.True(src.SequenceNumber == dst.SequenceNumber, "PayloadType was mismatched.");
            Assert.True(src.HeaderExtensionFlag == dst.HeaderExtensionFlag, "SequenceNumber was mismatched.");
            Assert.True(src.Timestamp == dst.Timestamp, "Timestamp was mismatched.");
            Assert.True(src.SyncSource == dst.SyncSource, "SyncSource was mismatched.");
        }

        [Fact]
        public void ParseRawRtpTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] rtpBytes = new byte[] {
                0x80, 0x88, 0xe6, 0xfd, 0x00, 0x00, 0x00, 0xf0, 0xde, 0xe0, 0xee, 0x8f,
                0xd5, 0xd5, 0xd5, 0xd5, 0xd5, 0xd5, 0xd5, 0xd5, 0xd5, 0xd5, 0xd5, 0xd5
               };

            RTPPacket rtpPacket = new RTPPacket(rtpBytes);

            Assert.True(2 == rtpPacket.Header.Version, "Version was mismatched.");
            Assert.True(0 == rtpPacket.Header.PaddingFlag, "PaddingFlag was mismatched.");
            Assert.True(0 == rtpPacket.Header.HeaderExtensionFlag, "HeaderExtensionFlag was mismatched.");
            Assert.True(0 == rtpPacket.Header.CSRCCount, "CSRCCount was mismatched.");
            Assert.True(1 == rtpPacket.Header.MarkerBit, "MarkerBit was mismatched.");
            Assert.True(59133 == rtpPacket.Header.SequenceNumber, "SequenceNumber was mismatched..");
            Assert.True(240U == rtpPacket.Header.Timestamp, "Timestamp was mismatched.");
            Assert.True(3739283087 == rtpPacket.Header.SyncSource, "SyncSource was mismatched.");
        }

        [Fact]
        public void ParseRawRtpWithExtensionTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            byte[] rtpBytes = new byte[] {
                0x90, 0x88, 0xe6, 0xfd,
                0x00, 0x00, 0x00, 0xf0,
                0xde, 0xe0, 0xee, 0x8f,
                0x00, 0x01, 0x00, 0x01,
                0xd5, 0xd5, 0xd5, 0xd5,
                0xd5, 0xd5, 0xd5, 0xd5,
                0xd5, 0xd5, 0xd5, 0xd5
               };

            RTPPacket rtpPacket = new RTPPacket(rtpBytes);
            Verify(rtpPacket);

            void Verify(RTPPacket localRtpPacket)
            {
                Assert.True(2 == localRtpPacket.Header.Version, "Version was mismatched.");
                Assert.True(0 == localRtpPacket.Header.PaddingFlag, "PaddingFlag was mismatched.");
                Assert.True(1 == localRtpPacket.Header.HeaderExtensionFlag, "HeaderExtensionFlag was mismatched.");
                Assert.True(0 == localRtpPacket.Header.CSRCCount, "CSRCCount was mismatched.");
                Assert.True(1 == localRtpPacket.Header.MarkerBit, "MarkerBit was mismatched.");
                Assert.True(59133 == localRtpPacket.Header.SequenceNumber, "SequenceNumber was mismatched..");
                Assert.True(240U == localRtpPacket.Header.Timestamp, "Timestamp was mismatched.");
                Assert.True(3739283087 == localRtpPacket.Header.SyncSource, "SyncSource was mismatched.");
                Assert.True(1U == localRtpPacket.Header.ExtensionLength, "Extension Length was mismatched.");
                Assert.True(localRtpPacket.Header.ExtensionPayload.Length == localRtpPacket.Header.ExtensionLength * 4, "Extension length and payload were mismatched.");
            }

            var result = RTPPacket.TryParse(rtpBytes, out var p, out var consumed);
            Assert.True(result, "RTP packet was not parsed correctly.");
            Verify(p);
        }

        [Fact]
        public void ParseChromeRtpPacketUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = TypeExtensions.ParseHexStr("800000099D5904B4838FCECF7F1E");

            RTPPacket rtp = new RTPPacket(buffer);

            logger.LogDebug("RTP SSRC: {RtpSSRC}", rtp.Header.SyncSource);
            logger.LogDebug("RTP length: {RtpLength}", rtp.Header.Length);

            Assert.NotNull(rtp);
        }

        [Fact]
        public void ParseHeaderExtensions()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var rtpHeaderBytes = new byte[] {
                0x90, 0x60, 0x0c, 0xd5, 0x83, 0x0a, 0xcd, 0x97, 0x2e, 0xba, 0x23, 0x57, 0xbe, 0xde, 0x00, 0x05,
                0xdf, 0xb3, 0x85, 0xb0, 0x8f, 0x0c, 0x13, 0x9d, 0xe5, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x00, 0x00, 0x00, 0x00
            };

            var header = new RTPHeader(rtpHeaderBytes);
            var extensions = header.GetHeaderExtensions();
            Assert.Single(extensions);
            var extension = extensions.Single();
            Assert.Equal(13, extension.Id);
            Assert.Equal(RTPHeaderExtensionType.OneByte, extension.Type);

            var expectedValue = new byte[] {0xb3, 0x85, 0xb0, 0x8f, 0xc, 0x13, 0x9d, 0xe5, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0, 0x0};
            Assert.Equal(expectedValue, extension.Data);
        }

        /// <summary>
        /// Creates a header with the given extension profile and payload. The payload length must be a
        /// multiple of 4.
        /// </summary>
        private static RTPHeader CreateHeaderWithExtension(ushort profile, params byte[] extensionPayload)
        {
            return new RTPHeader
            {
                HeaderExtensionFlag = 1,
                ExtensionProfile = profile,
                ExtensionLength = (ushort)(extensionPayload.Length / 4),
                ExtensionPayload = extensionPayload
            };
        }

        /// <summary>
        /// RFC 8285 Section 4.1.2: a padding byte between one-byte elements is skipped on its own. It used to
        /// also skip the following byte, losing the next element's header.
        /// </summary>
        [Fact]
        public void OneByteExtensionPaddingBetweenElementsUnitTest()
        {
            var header = CreateHeaderWithExtension((ushort)RTPHeader.ONE_BYTE_EXTENSION_PROFILE,
                0x10, 0xAA, 0x00, 0x21, 0xBB, 0xCC, 0x00, 0x00);

            var extensions = header.GetHeaderExtensions();

            Assert.Equal(2, extensions.Count);
            Assert.Equal(1, extensions[0].Id);
            Assert.Equal(new byte[] { 0xAA }, extensions[0].Data);
            Assert.Equal(2, extensions[1].Id);
            Assert.Equal(new byte[] { 0xBB, 0xCC }, extensions[1].Data);
        }

        /// <summary>
        /// RFC 8285 Section 4.1.2 and 4.2: a one-byte element with ID 0 and a non-zero length, or with the
        /// reserved ID 15, ends processing. Only the elements before it are returned.
        /// </summary>
        [Theory]
        [InlineData((byte)0x02)]
        [InlineData((byte)0xF0)]
        [InlineData((byte)0xF3)]
        public void OneByteExtensionStopsAtTerminatingIdUnitTest(byte terminatingByte)
        {
            var header = CreateHeaderWithExtension((ushort)RTPHeader.ONE_BYTE_EXTENSION_PROFILE,
                0x10, 0xAA, terminatingByte, 0x30, 0xDD, 0x00, 0x00, 0x00);

            var extension = Assert.Single(header.GetHeaderExtensions());

            Assert.Equal(1, extension.Id);
            Assert.Equal(new byte[] { 0xAA }, extension.Data);
        }

        /// <summary>
        /// An element whose length runs past the end of the extension block ends processing rather than
        /// the parser reading the element's data as further element headers.
        /// </summary>
        [Fact]
        public void OneByteExtensionTruncatedElementUnitTest()
        {
            var header = CreateHeaderWithExtension((ushort)RTPHeader.ONE_BYTE_EXTENSION_PROFILE,
                0x10, 0xAA, 0x2F, 0x31);

            var extension = Assert.Single(header.GetHeaderExtensions());

            Assert.Equal(1, extension.Id);
        }

        /// <summary>
        /// RFC 8285 Section 4.3: the two-byte form's length is the number of data bytes and can be zero, and the
        /// low 4 bits of the profile ("appbits") are ignored. The length used to be read as one more than it is.
        /// </summary>
        [Theory]
        [InlineData((ushort)0x1000)]
        [InlineData((ushort)0x100F)]
        public void TwoByteExtensionLengthUnitTest(ushort profile)
        {
            var header = CreateHeaderWithExtension(profile,
                0x01, 0x00, 0x00, 0x02, 0x03, 0xAA, 0xBB, 0xCC);

            var extensions = header.GetHeaderExtensions();

            Assert.Equal(2, extensions.Count);
            Assert.Equal(1, extensions[0].Id);
            Assert.Empty(extensions[0].Data);
            Assert.Equal(RTPHeaderExtensionType.TwoByte, extensions[0].Type);
            Assert.Equal(2, extensions[1].Id);
            Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC }, extensions[1].Data);
        }

        [Fact]
        public void should_empty_rtp_header_extensions()
        {
            var rtpPayload = new byte[] {
                0x90, 0x00, 0xb7, 0x5e, 0x5a, 0xbd,
                0x51, 0x99, 0x80, 0x09, 0x9e, 0x1b, 0xe0, 0x00, 0x00, 0x08, 0x00, 0x00, 0x00, 0x00, 0x00, 0x09,
                0x9e, 0x1b, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x71, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
                0x13, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
                0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
                0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
                0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
                0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff,
                0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff, 0xff
            };
            var packet = new RTPPacket(rtpPayload);
            var header = packet.Header;
            var extensions= header.GetHeaderExtensions().ToList();
            Assert.NotNull(extensions);
            Assert.Empty(extensions);
        }

        /// <summary>
        /// Serialising a packet whose payload is a byte array rather than an ArraySegment must
        /// work on every target framework. GetBytes used to select its copy branch with
        /// "_payloadSegment != null", which means different things on .NET Framework and .NET
        /// Core, so on .NET Framework it took the segment branch for an array backed packet and
        /// threw ArgumentNullException.
        /// </summary>
        [Fact]
        public void RtpPacketWithArrayPayloadGetBytesUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var packet = new RTPPacket(4);
            packet.Header.PayloadType = 0;
            packet.Header.SequenceNumber = 1234;
            packet.Header.SyncSource = 5678;
            packet.Payload[0] = 0xAA;
            packet.Payload[3] = 0xBB;

            var buffer = packet.GetBytes();

            Assert.Equal(packet.Header.Length + 4, buffer.Length);

            var roundTripped = new RTPPacket(buffer);

            Assert.Equal(1234, roundTripped.Header.SequenceNumber);
            Assert.Equal(5678u, roundTripped.Header.SyncSource);
            Assert.Equal(new byte[] { 0xAA, 0x00, 0x00, 0xBB }, roundTripped.Payload);
        }

        /// <summary>
        /// The ArraySegment backed form, which is what the library's own send path uses, must
        /// serialise the segment's bytes and honour its offset.
        /// </summary>
        [Fact]
        public void RtpPacketWithSegmentPayloadGetBytesUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var backing = new byte[] { 0x11, 0x22, 0xAA, 0x00, 0x00, 0xBB, 0x33 };
            var packet = new RTPPacket(new ArraySegment<byte>(backing, 2, 4), 0);
            packet.Header.PayloadType = 0;
            packet.Header.SequenceNumber = 4321;

            var buffer = packet.GetBytes();

            Assert.Equal(packet.Header.Length + 4, buffer.Length);
            Assert.Equal(new byte[] { 0xAA, 0x00, 0x00, 0xBB }, new RTPPacket(buffer).Payload);
        }

        /// <summary>
        /// WriteTo produces exactly the bytes GetBytes does, CSRC slots and header extension included, whatever the
        /// destination held before, so a packet can be serialised straight into its send buffer.
        /// </summary>
        [Theory]
        [InlineData(0, false)]
        [InlineData(0, true)]
        [InlineData(2, false)]
        [InlineData(3, true)]
        public void WriteToMatchesGetBytesUnitTest(int csrcCount, bool withExtension)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var header = new RTPHeader
            {
                SequenceNumber = 0xFEDC,
                Timestamp = 0x89ABCDEF,
                SyncSource = 0x01234567,
                MarkerBit = 1,
                PayloadType = 111,
                CSRCCount = csrcCount,
            };

            if (withExtension)
            {
                header.HeaderExtensionFlag = 1;
                header.ExtensionProfile = RTPHeader.ONE_BYTE_EXTENSION_PROFILE;
                header.ExtensionLength = 2;
                header.ExtensionPayload = new byte[] { 0x31, 0x00, 0x05, 0x52, 0x01, 0x02, 0x03, 0x00 };
            }

            byte[] expected = header.GetBytes();

            var destination = Enumerable.Repeat((byte)0xEE, expected.Length + 7).ToArray();
            int written = header.WriteTo(destination);

            Assert.Equal(expected.Length, written);
            Assert.Equal(expected, destination.Take(written).ToArray());
            Assert.All(destination.Skip(written), b => Assert.Equal(0xEE, b));
        }
    }
}
