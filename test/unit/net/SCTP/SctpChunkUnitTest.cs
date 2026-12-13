//-----------------------------------------------------------------------------
// Filename: SctpChunkUnitTest.cs
//
// Description: Unit tests for the SctpChunk class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 20 Mar 2021	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    public class SctpChunkUnitTest
    {
        private readonly ILogger logger;

        public SctpChunkUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests that a HEARTBEAT chunk can be round tripped correctly.
        /// </summary>
        [Fact]
        public void RoundtripHeartBeatChunk()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SctpChunk heartbeatChunk = new SctpChunk(SctpChunkType.HEARTBEAT)
            {
                ChunkFlags = 0,
                ChunkValue = new byte[] { 0x01, 0x02, 0x03, 0x04, 0x05 }
            };

            byte[] buffer = new byte[heartbeatChunk.GetChunkLength(true)];

            heartbeatChunk.WriteTo(buffer, 0);

            var rndTripChunk = SctpChunk.Parse(buffer, 0);

            Assert.Equal(SctpChunkType.HEARTBEAT, rndTripChunk.KnownType);
            Assert.Equal(0, rndTripChunk.ChunkFlags);
            Assert.Equal("0102030405", rndTripChunk.ChunkValue.HexStr());
        }

        /// <summary>
        /// An ABORT with an abort reason whose length isn't a multiple of four round trips. The error cause's length
        /// leaves out its padding, and so does the chunk's (RFC 9260 sections 3.2 and 3.3.10). The cause used to give
        /// its padded length, longer than the chunk, and the chunk didn't parse.
        /// </summary>
        [Fact]
        public void RoundtripAbortChunkWithAnOddLengthReason()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var abortChunk = new SctpAbortChunk(true);
            abortChunk.AddErrorCause(new SctpErrorUserInitiatedAbort { AbortReason = "Test over." });

            byte[] buffer = new byte[abortChunk.GetChunkLength(true)];
            abortChunk.WriteTo(buffer, 0);

            Assert.Equal(20, buffer.Length);
            Assert.Equal(18, NetConvert.ParseUInt16(buffer, 2));
            Assert.Equal(14, NetConvert.ParseUInt16(buffer, 6));

            var rndTripChunk = SctpChunk.Parse(buffer, 0) as SctpAbortChunk;

            Assert.NotNull(rndTripChunk);
            Assert.Equal(1, rndTripChunk.ChunkFlags);
            Assert.Equal("Test over.", rndTripChunk.GetAbortReason());
        }

        /// <summary>
        /// An ERROR chunk with two error causes whose lengths aren't multiples of four round trips: the chunk length
        /// counts the padding of the first cause but not the last's (RFC 9260 section 3.2).
        /// </summary>
        [Fact]
        public void RoundtripErrorChunkWithTwoOddLengthCauses()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var errorChunk = new SctpErrorChunk();
            errorChunk.AddErrorCause(new SctpErrorProtocolViolation { AdditionalInformation = "abc" });
            errorChunk.AddErrorCause(new SctpErrorProtocolViolation { AdditionalInformation = "hello" });

            byte[] buffer = new byte[errorChunk.GetChunkLength(true)];
            errorChunk.WriteTo(buffer, 0);

            // 4 for the chunk header, 7 for the first cause padded to 8, and 9 for the last.
            Assert.Equal(24, buffer.Length);
            Assert.Equal(21, NetConvert.ParseUInt16(buffer, 2));
            Assert.Equal(7, NetConvert.ParseUInt16(buffer, 6));
            Assert.Equal(9, NetConvert.ParseUInt16(buffer, 14));

            var rndTripChunk = SctpChunk.Parse(buffer, 0) as SctpErrorChunk;

            Assert.NotNull(rndTripChunk);
            Assert.Equal(new[] { "abc", "hello" },
                rndTripChunk.ErrorCauses.Cast<SctpErrorProtocolViolation>().Select(x => x.AdditionalInformation).ToArray());
        }

        /// <summary>
        /// Tests that a SACK chunk can be parsed correctly.
        /// </summary>
        [Fact]
        public void ParseSACKChunk()
        {
            var sackBuffer = BufferUtils.ParseHexStr("13881388E48092946AB2050003000014D19244F60002000000000001A7498379");

            var sackPkt = SctpPacket.Parse(sackBuffer, 0, sackBuffer.Length);

            Assert.NotNull(sackPkt);
            Assert.Single(sackPkt.Chunks);
            Assert.Equal(2806612857U, (sackPkt.Chunks.Single() as SctpSackChunk).DuplicateTSN.Single());
        }

        /// <summary>
        /// The gap ack block and duplicate TSN counts in a SACK chunk are supplied by the remote party and
        /// each allows up to 65535 entries. They must be validated against the length the chunk declared.
        /// The maximum counts drive the parse loops past the end of the receive buffer, and the resulting
        /// IndexOutOfRangeException is not one of the recoverable parse failures the SCTP receive loop
        /// expects, so it terminated the receive thread and with it the association and every data channel.
        /// The counts must be rejected as a recoverable parse failure instead.
        /// </summary>
        [Theory]
        [InlineData(0xFFFF, 0x0000)]   // gap ack blocks alone are enough.
        [InlineData(0x0000, 0xFFFF)]   // as are duplicate TSNs alone.
        [InlineData(0xFFFF, 0xFFFF)]
        [InlineData(0x0064, 0x0000)]   // a count small enough to stay in bounds must be rejected too - it
        [InlineData(0x0000, 0x0064)]   // silently parses stale bytes from earlier packets instead.
        public void ParseSACKChunkWithOversizedCountsIsRejected(int numGapAckBlocks, int numDuplicateTSNs)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // A SACK chunk declaring only the fixed parameters (chunk length 16) but claiming it carries
            // gap ack blocks and/or duplicate TSNs, parsed from a buffer the size of the real receive
            // buffer so an unbounded read has somewhere to run before it leaves the array.
            var buffer = new byte[(int)SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW];

            buffer[0] = (byte)SctpChunkType.SACK;
            buffer[1] = 0x00;                                       // Chunk flags.
            NetConvert.ToBuffer((ushort)16, buffer, 2);             // Chunk length, fixed parameters only.
            NetConvert.ToBuffer(1000U, buffer, 4);                  // Cumulative TSN ack.
            NetConvert.ToBuffer(262144U, buffer, 8);                // ARwnd.
            NetConvert.ToBuffer((ushort)numGapAckBlocks, buffer, 12);
            NetConvert.ToBuffer((ushort)numDuplicateTSNs, buffer, 14);

            var ex = Assert.Throws<ApplicationException>(() => SctpSackChunk.ParseChunk(buffer, 0));

            logger.LogDebug("Parse rejected with: {Message}", ex.Message);
        }

        /// <summary>
        /// A SACK chunk too short to even hold the fixed parameters must also be rejected. SctpPacket only
        /// checks a chunk is at least an SCTP chunk header long, so without this the fixed parameter reads
        /// run past the end of the chunk.
        /// </summary>
        [Fact]
        public void ParseSACKChunkShorterThanFixedParametersIsRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = new byte[64];

            buffer[0] = (byte)SctpChunkType.SACK;
            buffer[1] = 0x00;
            NetConvert.ToBuffer((ushort)4, buffer, 2);              // Chunk header only.

            Assert.Throws<ApplicationException>(() => SctpSackChunk.ParseChunk(buffer, 0));
        }

        /// <summary>
        /// A SACK chunk whose counts match its declared length must still parse, including when it sits
        /// after the SCTP common header in a full packet.
        /// </summary>
        [Fact]
        public void ParseSACKChunkWithMatchingCountsSucceeds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // Chunk length 16 fixed + 2 gap ack blocks (8) + 1 duplicate TSN (4) = 28.
            var buffer = new byte[64];

            buffer[0] = (byte)SctpChunkType.SACK;
            buffer[1] = 0x00;
            NetConvert.ToBuffer((ushort)28, buffer, 2);
            NetConvert.ToBuffer(1000U, buffer, 4);
            NetConvert.ToBuffer(262144U, buffer, 8);
            NetConvert.ToBuffer((ushort)2, buffer, 12);             // Gap ack blocks.
            NetConvert.ToBuffer((ushort)1, buffer, 14);             // Duplicate TSNs.
            NetConvert.ToBuffer((ushort)3, buffer, 16);             // Gap block 1 start.
            NetConvert.ToBuffer((ushort)5, buffer, 18);             // Gap block 1 end.
            NetConvert.ToBuffer((ushort)8, buffer, 20);             // Gap block 2 start.
            NetConvert.ToBuffer((ushort)9, buffer, 22);             // Gap block 2 end.
            NetConvert.ToBuffer(1234U, buffer, 24);                 // Duplicate TSN.

            var sackChunk = SctpSackChunk.ParseChunk(buffer, 0);

            Assert.Equal(1000U, sackChunk.CumulativeTsnAck);
            Assert.Equal(262144U, sackChunk.ARwnd);
            Assert.Equal(2, sackChunk.GapAckBlocks.Count);
            Assert.Equal(3, sackChunk.GapAckBlocks[0].Start);
            Assert.Equal(5, sackChunk.GapAckBlocks[0].End);
            Assert.Equal(8, sackChunk.GapAckBlocks[1].Start);
            Assert.Equal(9, sackChunk.GapAckBlocks[1].End);
            Assert.Equal(1234U, sackChunk.DuplicateTSN.Single());
        }

        /// <summary>
        /// Gets a buffer the size of the real SCTP receive buffer, filled with a marker byte to stand in
        /// for bytes left behind by earlier packets. A parser that reads past the end of its chunk finds
        /// the marker rather than running off the end of the array.
        /// </summary>
        private static byte[] GetStaleReceiveBuffer()
        {
            var buffer = new byte[(int)SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW];
            for (int i = 0; i < buffer.Length; i++)
            {
                buffer[i] = 0xAB;
            }
            return buffer;
        }

        /// <summary>
        /// An INIT or INIT ACK chunk too short to hold its 16 bytes of fixed parameters must be rejected
        /// rather than having the fixed parameters filled from whatever follows the chunk.
        /// </summary>
        [Theory]
        [InlineData(SctpChunkType.INIT, 4)]
        [InlineData(SctpChunkType.INIT, 19)]
        [InlineData(SctpChunkType.INIT_ACK, 4)]
        [InlineData(SctpChunkType.INIT_ACK, 19)]
        public void ParseInitChunkShorterThanFixedParametersIsRejected(SctpChunkType chunkType, int chunkLength)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = GetStaleReceiveBuffer();
            buffer[0] = (byte)chunkType;
            buffer[1] = 0x00;
            NetConvert.ToBuffer((ushort)chunkLength, buffer, 2);

            Assert.Throws<ApplicationException>(() => SctpInitChunk.ParseChunk(buffer, 0));
        }

        /// <summary>
        /// A SHUTDOWN chunk too short to hold its Cumulative TSN Ack must be rejected rather than having
        /// it filled from whatever follows the chunk.
        /// </summary>
        [Theory]
        [InlineData(4)]
        [InlineData(7)]
        public void ParseShutdownChunkShorterThanFixedParametersIsRejected(int chunkLength)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = GetStaleReceiveBuffer();
            buffer[0] = (byte)SctpChunkType.SHUTDOWN;
            buffer[1] = 0x00;
            NetConvert.ToBuffer((ushort)chunkLength, buffer, 2);

            Assert.Throws<ApplicationException>(() => SctpShutdownChunk.ParseChunk(buffer, 0));
        }

        /// <summary>
        /// A SHUTDOWN chunk that holds its Cumulative TSN Ack must still parse.
        /// </summary>
        [Fact]
        public void ParseShutdownChunkSucceeds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = GetStaleReceiveBuffer();
            buffer[0] = (byte)SctpChunkType.SHUTDOWN;
            buffer[1] = 0x00;
            NetConvert.ToBuffer((ushort)8, buffer, 2);
            NetConvert.ToBuffer(0x12345678U, buffer, 4);

            var shutdownChunk = SctpShutdownChunk.ParseChunk(buffer, 0);

            Assert.Equal(0x12345678U, shutdownChunk.CumulativeTsnAck);
        }

        /// <summary>
        /// A DATA chunk too short to hold its 12 bytes of fixed parameters after the chunk header must be
        /// rejected. The check used to compare the chunk length against the fixed parameters alone, which
        /// let lengths 12 to 15 through and read the PPID from past the end of the chunk.
        /// </summary>
        [Theory]
        [InlineData(4)]
        [InlineData(12)]
        [InlineData(15)]
        public void ParseDataChunkShorterThanFixedParametersIsRejected(int chunkLength)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = GetStaleReceiveBuffer();
            buffer[0] = (byte)SctpChunkType.DATA;
            buffer[1] = 0x03;
            NetConvert.ToBuffer((ushort)chunkLength, buffer, 2);

            Assert.Throws<ApplicationException>(() => SctpDataChunk.ParseChunk(buffer, 0));
        }

        /// <summary>
        /// A DATA chunk with the fixed parameters but no user data still parses, so that the association
        /// can respond with the "No User Data" error the RFC calls for.
        /// </summary>
        [Fact]
        public void ParseDataChunkWithNoUserDataSucceeds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = GetStaleReceiveBuffer();
            buffer[0] = (byte)SctpChunkType.DATA;
            buffer[1] = 0x03;
            NetConvert.ToBuffer((ushort)16, buffer, 2);
            NetConvert.ToBuffer(1000U, buffer, 4);                  // TSN.
            NetConvert.ToBuffer((ushort)1, buffer, 8);              // Stream ID.
            NetConvert.ToBuffer((ushort)2, buffer, 10);             // Stream sequence number.
            NetConvert.ToBuffer(51U, buffer, 12);                   // PPID.

            var dataChunk = SctpDataChunk.ParseChunk(buffer, 0);

            Assert.Equal(1000U, dataChunk.TSN);
            Assert.Equal(51U, dataChunk.PPID);
            Assert.Null(dataChunk.UserData);
        }

        /// <summary>
        /// Gets an INIT chunk with valid fixed parameters followed by the supplied variable length
        /// parameter bytes, written at the start of a stale receive buffer.
        /// </summary>
        private static byte[] GetInitChunkWithParameters(byte[] parameters)
        {
            var buffer = GetStaleReceiveBuffer();
            int chunkLength = SctpChunk.SCTP_CHUNK_HEADER_LENGTH + SctpInitChunk.FIXED_PARAMETERS_LENGTH + parameters.Length;

            buffer[0] = (byte)SctpChunkType.INIT;
            buffer[1] = 0x00;
            NetConvert.ToBuffer((ushort)chunkLength, buffer, 2);
            NetConvert.ToBuffer(0x11111111U, buffer, 4);            // Initiate tag.
            NetConvert.ToBuffer(131072U, buffer, 8);                // ARwnd.
            NetConvert.ToBuffer((ushort)1024, buffer, 12);          // Outbound streams.
            NetConvert.ToBuffer((ushort)1024, buffer, 14);          // Inbound streams.
            NetConvert.ToBuffer(0x22222222U, buffer, 16);           // Initial TSN.
            Buffer.BlockCopy(parameters, 0, buffer, 20, parameters.Length);

            return buffer;
        }

        /// <summary>
        /// A variable length parameter that declares more bytes than are left in its chunk must be
        /// rejected. Otherwise the parameter value is filled from whatever follows the chunk, and an
        /// unrecognised parameter marked "skip and report" is then echoed back in the INIT ACK.
        /// </summary>
        [Theory]
        [InlineData(0xC0FF, 1000)]   // Unrecognised, skip and report: the value would be echoed.
        [InlineData(0x0009, 8)]      // Cookie preservative, four bytes longer than the chunk holds.
        [InlineData(0xC0FF, 2)]      // Shorter than a parameter header.
        public void ParseInitChunkWithParameterPastChunkEndIsRejected(int paramType, int paramLength)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var parameters = new byte[4];
            NetConvert.ToBuffer((ushort)paramType, parameters, 0);
            NetConvert.ToBuffer((ushort)paramLength, parameters, 2);

            var buffer = GetInitChunkWithParameters(parameters);

            Assert.Throws<ApplicationException>(() => SctpInitChunk.ParseChunk(buffer, 0));
        }

        /// <summary>
        /// Bytes left at the end of a chunk's parameters that are too few for a parameter header must be
        /// rejected rather than parsed as a header that reaches past the chunk.
        /// </summary>
        [Fact]
        public void ParseInitChunkWithTruncatedParameterHeaderIsRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var buffer = GetInitChunkWithParameters(new byte[] { 0xC0, 0xFF });

            Assert.Throws<ApplicationException>(() => SctpInitChunk.ParseChunk(buffer, 0));
        }

        /// <summary>
        /// Parameters that fit inside the chunk must still parse, including an unrecognised parameter
        /// marked for reporting.
        /// </summary>
        [Fact]
        public void ParseInitChunkWithParametersSucceeds()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var parameters = new byte[16];
            NetConvert.ToBuffer((ushort)SctpInitChunkParameterType.CookiePreservative, parameters, 0);
            NetConvert.ToBuffer((ushort)8, parameters, 2);
            NetConvert.ToBuffer(5000U, parameters, 4);
            NetConvert.ToBuffer((ushort)0xC0FF, parameters, 8);
            NetConvert.ToBuffer((ushort)8, parameters, 10);
            NetConvert.ToBuffer(0xCAFEF00DU, parameters, 12);

            var buffer = GetInitChunkWithParameters(parameters);

            var initChunk = SctpInitChunk.ParseChunk(buffer, 0);

            Assert.Equal(0x11111111U, initChunk.InitiateTag);
            Assert.Equal(0x22222222U, initChunk.InitialTSN);
            Assert.Equal(5000U, initChunk.CookiePreservative);
            var unrecognised = Assert.Single(initChunk.UnrecognizedPeerParameters);
            Assert.Equal(new byte[] { 0xCA, 0xFE, 0xF0, 0x0D }, unrecognised.ParameterValue);
        }
    }
}
