//-----------------------------------------------------------------------------
// Filename: SctpDataReceiverUnitTest.cs
//
// Description: Unit tests for the SctpDataReceiver class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 30 Mar 2021	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    public class SctpDataReceiverUnitTest
    {
        private readonly ILogger logger;

        public SctpDataReceiverUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests that a single packet frame gets processed correctly.
        /// </summary>
        [Fact]
        public void SinglePacketFrame()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, 0);

            SctpDataChunk chunk = new SctpDataChunk(false, true, true, 0, 0, 0, 0, new byte[] { 0x00 });

            var sortedFrames = receiver.OnDataChunk(chunk);

            Assert.Single(sortedFrames);
            Assert.Equal("00", sortedFrames.Single().UserData.HexStr());
            Assert.Equal(0U, receiver.CumulativeAckTSN);
            Assert.Equal(0, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that a chunk fragmented across three packets gets processed correctly.
        /// </summary>
        [Fact]
        public void ThreeFragments()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, 0);

            SctpDataChunk chunk1 = new SctpDataChunk(false, true, false, 0, 0, 0, 0, new byte[] { 0x00 });
            SctpDataChunk chunk2 = new SctpDataChunk(false, false, false, 1, 0, 0, 0, new byte[] { 0x01 });
            SctpDataChunk chunk3 = new SctpDataChunk(false, false, true, 2, 0, 0, 0, new byte[] { 0x02 });

            var sortFrames1 = receiver.OnDataChunk(chunk1);
            Assert.Equal(0U, receiver.CumulativeAckTSN);
            var sortFrames2 = receiver.OnDataChunk(chunk2);
            Assert.Equal(1U, receiver.CumulativeAckTSN);
            var sortFrames3 = receiver.OnDataChunk(chunk3);
            Assert.Equal(2U, receiver.CumulativeAckTSN);

            Assert.Empty(sortFrames1);
            Assert.Empty(sortFrames2);
            Assert.Single(sortFrames3);
            Assert.Equal("000102", sortFrames3.Single().UserData.HexStr());
            Assert.Equal(0, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that a fragmented chunk spread across three packets, and received out of order,
        /// gets processed correctly.
        /// </summary>
        [Fact]
        public void ThreeFragmentsOutOfOrder()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, 0);

            SctpDataChunk chunk1 = new SctpDataChunk(false, true, false, 0, 0, 0, 0, new byte[] { 0x00 });
            SctpDataChunk chunk2 = new SctpDataChunk(false, false, false, 1, 0, 0, 0, new byte[] { 0x01 });
            SctpDataChunk chunk3 = new SctpDataChunk(false, false, true, 2, 0, 0, 0, new byte[] { 0x02 });

            var sortFrames1 = receiver.OnDataChunk(chunk1);
            Assert.Equal(0U, receiver.CumulativeAckTSN);
            var sortFrames2 = receiver.OnDataChunk(chunk3);
            Assert.Equal(0U, receiver.CumulativeAckTSN);
            var sortFrames3 = receiver.OnDataChunk(chunk2);
            Assert.Equal(2U, receiver.CumulativeAckTSN);

            Assert.Empty(sortFrames1);
            Assert.Empty(sortFrames2);
            Assert.Single(sortFrames3);
            Assert.Equal("000102", sortFrames3.Single().UserData.HexStr());
            Assert.Equal(0, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that a fragmented chunk with the beginning chunk received last
        /// gets processed correctly.
        /// </summary>
        [Fact]
        public void ThreeFragmentsBeginLast()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, 0);

            SctpDataChunk chunk1 = new SctpDataChunk(false, true, false, 0, 0, 0, 0, new byte[] { 0x00 });
            SctpDataChunk chunk2 = new SctpDataChunk(false, false, false, 1, 0, 0, 0, new byte[] { 0x01 });
            SctpDataChunk chunk3 = new SctpDataChunk(false, false, true, 2, 0, 0, 0, new byte[] { 0x02 });

            var sortFrames1 = receiver.OnDataChunk(chunk3);
            Assert.Null(receiver.CumulativeAckTSN);
            var sortFrames2 = receiver.OnDataChunk(chunk2);
            Assert.Null(receiver.CumulativeAckTSN);
            var sortFrames3 = receiver.OnDataChunk(chunk1);
            Assert.Equal(2U, receiver.CumulativeAckTSN);

            Assert.Empty(sortFrames1);
            Assert.Empty(sortFrames2);
            Assert.Single(sortFrames3);
            Assert.Equal("000102", sortFrames3.Single().UserData.HexStr());
            Assert.Equal(0, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that a fragmented chunk that includes a TSN wrap gets processed correctly.
        /// </summary>
        [Fact]
        public void FragmentWithTSNWrap()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, uint.MaxValue - 2);

            SctpDataChunk chunk1 = new SctpDataChunk(false, true, false, uint.MaxValue - 2, 0, 0, 0, new byte[] { 0x00 });
            SctpDataChunk chunk2 = new SctpDataChunk(false, false, false, uint.MaxValue - 1, 0, 0, 0, new byte[] { 0x01 });
            SctpDataChunk chunk3 = new SctpDataChunk(false, false, false, uint.MaxValue, 0, 0, 0, new byte[] { 0x02 });
            SctpDataChunk chunk4 = new SctpDataChunk(false, false, false, 0, 0, 0, 0, new byte[] { 0x03 });
            SctpDataChunk chunk5 = new SctpDataChunk(false, false, true, 1, 0, 0, 0, new byte[] { 0x04 });

            var sFrames1 = receiver.OnDataChunk(chunk1);
            Assert.Equal(uint.MaxValue - 2, receiver.CumulativeAckTSN);
            var sFrames2 = receiver.OnDataChunk(chunk2);
            Assert.Equal(uint.MaxValue - 1, receiver.CumulativeAckTSN);
            var sFrames3 = receiver.OnDataChunk(chunk3);
            Assert.Equal(uint.MaxValue, receiver.CumulativeAckTSN);
            var sFrames4 = receiver.OnDataChunk(chunk4);
            Assert.Equal(0U, receiver.CumulativeAckTSN);
            var sFrames5 = receiver.OnDataChunk(chunk5);
            Assert.Equal(1U, receiver.CumulativeAckTSN);

            Assert.Empty(sFrames1);
            Assert.Empty(sFrames2);
            Assert.Empty(sFrames3);
            Assert.Empty(sFrames4);
            Assert.Single(sFrames5);
            Assert.Equal("0001020304", sFrames5.Single().UserData.HexStr());
            Assert.Equal(0, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that a fragmented chunk that includes a TSN wrap, and with out of order 
        /// chunks, gets processed correctly.
        /// </summary>
        [Fact]
        public void FragmentWithTSNWrapAndOutOfOrder()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, uint.MaxValue - 2);

            SctpDataChunk chunk1 = new SctpDataChunk(true, true, false, uint.MaxValue - 2, 0, 0, 0, new byte[] { 0x00 });
            SctpDataChunk chunk2 = new SctpDataChunk(true, false, false, uint.MaxValue - 1, 0, 0, 0, new byte[] { 0x01 });
            SctpDataChunk chunk3 = new SctpDataChunk(true, false, false, uint.MaxValue, 0, 0, 0, new byte[] { 0x02 });
            SctpDataChunk chunk4 = new SctpDataChunk(true, false, false, 0, 0, 0, 0, new byte[] { 0x03 });
            SctpDataChunk chunk5 = new SctpDataChunk(true, false, true, 1, 0, 0, 0, new byte[] { 0x04 });

            // Intersperse a couple of full chunks in the middle of the fragmented chunk.
            SctpDataChunk chunk6 = new SctpDataChunk(true, true, true, 6, 0, 0, 0, new byte[] { 0x06 });
            SctpDataChunk chunk9 = new SctpDataChunk(true, true, true, 9, 0, 0, 0, new byte[] { 0x09 });

            var sframes9 = receiver.OnDataChunk(chunk9);
            Assert.Null(receiver.CumulativeAckTSN);
            var sframes1 = receiver.OnDataChunk(chunk1);
            Assert.Equal(uint.MaxValue - 2, receiver.CumulativeAckTSN);
            var sframes2 = receiver.OnDataChunk(chunk2);
            Assert.Equal(uint.MaxValue - 1, receiver.CumulativeAckTSN);
            var sframes3 = receiver.OnDataChunk(chunk3);
            Assert.Equal(uint.MaxValue, receiver.CumulativeAckTSN);
            var sframes6 = receiver.OnDataChunk(chunk6);
            Assert.Equal(uint.MaxValue, receiver.CumulativeAckTSN);
            var sframes4 = receiver.OnDataChunk(chunk4);
            Assert.Equal(0U, receiver.CumulativeAckTSN);
            var sframes5 = receiver.OnDataChunk(chunk5);
            Assert.Equal(1U, receiver.CumulativeAckTSN);

            Assert.Empty(sframes1);
            Assert.Empty(sframes2);
            Assert.Empty(sframes3);
            Assert.Empty(sframes4);
            Assert.Single(sframes6);
            Assert.Single(sframes9);
            Assert.Single(sframes5);
            Assert.Equal("0001020304", sframes5.Single().UserData.HexStr());
            Assert.Equal(2, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that a fragmented chunk gets processed correctly when the expected TSN wraps
        /// within the fragment.
        /// </summary>
        [Fact]
        public void FragmentWithExpectedTSNWrap()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, uint.MaxValue - 2);

            SctpDataChunk chunk1 = new SctpDataChunk(false, true, false, uint.MaxValue - 2, 0, 0, 0, new byte[] { 0x00 });
            SctpDataChunk chunk2 = new SctpDataChunk(false, false, false, uint.MaxValue - 1, 0, 0, 0, new byte[] { 0x01 });
            SctpDataChunk chunk3 = new SctpDataChunk(false, false, false, uint.MaxValue, 0, 0, 0, new byte[] { 0x02 });
            SctpDataChunk chunk4 = new SctpDataChunk(false, false, false, 0, 0, 0, 0, new byte[] { 0x03 });
            SctpDataChunk chunk5 = new SctpDataChunk(false, false, true, 1, 0, 0, 0, new byte[] { 0x04 });

            var sframes1 = receiver.OnDataChunk(chunk1);
            var sframes2 = receiver.OnDataChunk(chunk2);
            var sframes3 = receiver.OnDataChunk(chunk3);
            var sframes4 = receiver.OnDataChunk(chunk4);
            var sframes5 = receiver.OnDataChunk(chunk5);

            Assert.Empty(sframes1);
            Assert.Empty(sframes2);
            Assert.Empty(sframes3);
            Assert.Empty(sframes4);
            Assert.Single(sframes5);
            Assert.Equal("0001020304", sframes5.Single().UserData.HexStr());
            Assert.Equal(0, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that get distance method returns the correct value for a series of start and end points.
        /// </summary>
        [Fact]
        public void CheckGetDistance()
        {
            Assert.Equal(55U, SctpDataReceiver.GetDistance(95, 150));
            Assert.Equal(1U, SctpDataReceiver.GetDistance(0, uint.MaxValue));
            Assert.Equal(1U, SctpDataReceiver.GetDistance(uint.MaxValue, 0));
            Assert.Equal(11U, SctpDataReceiver.GetDistance(5, uint.MaxValue - 5));
            Assert.Equal(11U, SctpDataReceiver.GetDistance(uint.MaxValue - 5, 5));
            Assert.Equal(50U, SctpDataReceiver.GetDistance(100, 50));
        }

        /// <summary>
        /// Tests that is current method returns the correct value for a series expected and received TSNs.
        /// </summary>
        [Fact]
        public void CheckIsCurrent()
        {
            Assert.True(SctpDataReceiver.IsNewer(0, 1));
            Assert.True(SctpDataReceiver.IsNewerOrEqual(0, 0));
            Assert.True(SctpDataReceiver.IsNewerOrEqual(1, 1));
            Assert.True(SctpDataReceiver.IsNewerOrEqual(uint.MaxValue, uint.MaxValue));
            Assert.True(SctpDataReceiver.IsNewerOrEqual(uint.MaxValue - 1, uint.MaxValue - 1));
            Assert.True(SctpDataReceiver.IsNewer(uint.MaxValue, 0));
            Assert.True(SctpDataReceiver.IsNewer(uint.MaxValue, 1));
            Assert.True(SctpDataReceiver.IsNewer(uint.MaxValue - 1, uint.MaxValue));
            Assert.True(SctpDataReceiver.IsNewer(uint.MaxValue - 1, 0));
            Assert.True(SctpDataReceiver.IsNewer(103040, 232933));

            Assert.False(SctpDataReceiver.IsNewer(uint.MaxValue, uint.MaxValue - 1));
            Assert.False(SctpDataReceiver.IsNewer(0, uint.MaxValue));
            Assert.False(SctpDataReceiver.IsNewer(1, uint.MaxValue));
            Assert.False(SctpDataReceiver.IsNewer(0, uint.MaxValue - 1));
            Assert.False(SctpDataReceiver.IsNewer(1, uint.MaxValue - 1));
        }

        /// <summary>
        /// TSNs either side of 2^31 are compared with serial number arithmetic (RFC1982).
        /// </summary>
        [Fact]
        public void CheckIsNewerAcrossTheMidpoint()
        {
            Assert.True(SctpDataReceiver.IsNewer(0x7FFFFFFEU, 0x80000000U));
            Assert.True(SctpDataReceiver.IsNewer(0x7FFFFFF0U, 0x80000010U));
            Assert.False(SctpDataReceiver.IsNewer(0x80000000U, 0x7FFFFFFEU));
            Assert.False(SctpDataReceiver.IsNewer(0x80000010U, 0x7FFFFFF0U));
        }

        /// <summary>
        /// Checks that the expiry mechanism, removing old chunks, works correctly
        /// when single packet unordered chunks are being received in the correct order.
        /// </summary>
        [Fact]
        public void CheckExpiryWithSinglePacketChunksUnordered()
        {
            uint tsn = uint.MaxValue - 3;
            uint receiveWindow = 8;
            uint mtu = 1;
            SctpDataReceiver receiver = new SctpDataReceiver(receiveWindow, mtu, tsn);

            for (int i = 0; i < 50; i++)
            {
                SctpDataChunk chunk = new SctpDataChunk(true, true, true, tsn++, 0, 0, 0, new byte[] { 0x55 });

                var sortedFrames = receiver.OnDataChunk(chunk);

                Assert.Single(sortedFrames);
                Assert.Equal("55", sortedFrames.Single().UserData.HexStr());
                Assert.Equal(0, receiver.ForwardTSNCount);
                Assert.Equal(tsn - 1, receiver.CumulativeAckTSN);
            }
        }

        /// <summary>
        /// Checks that the expiry mechanism, removing old chunks, works correctly
        /// when single packet ordered chunks are being received in the correct order.
        /// </summary>
        [Fact]
        public void CheckExpiryWithSinglePacketChunksOrdered()
        {
            uint tsn = uint.MaxValue - 3;
            uint receiveWindow = 8;
            uint mtu = 1;
            ushort streamSeqnum = 0;
            SctpDataReceiver receiver = new SctpDataReceiver(receiveWindow, mtu, tsn);

            for (int i = 0; i < 50; i++)
            {
                SctpDataChunk chunk = new SctpDataChunk(false, true, true, tsn++, 0, streamSeqnum++, 0, new byte[] { 0x55 });

                var sortedFrames = receiver.OnDataChunk(chunk);

                Assert.Single(sortedFrames);
                Assert.Equal("55", sortedFrames.Single().UserData.HexStr());
                Assert.Equal(0, receiver.ForwardTSNCount);
                Assert.Equal(tsn - 1, receiver.CumulativeAckTSN);
            }
        }

        /// <summary>
        /// Tests that single packet ordered chunks get delivered correctly when received in order.
        /// </summary>
        [Fact]
        public void ThreeStreamPackets()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, 0);

            SctpDataChunk chunk1 = new SctpDataChunk(false, true, true, 0, 0, 0, 0, new byte[] { 0x00 });
            SctpDataChunk chunk2 = new SctpDataChunk(false, true, true, 1, 0, 1, 0, new byte[] { 0x01 });
            SctpDataChunk chunk3 = new SctpDataChunk(false, true, true, 2, 0, 2, 0, new byte[] { 0x02 });

            var sortFrames1 = receiver.OnDataChunk(chunk1);
            var sortFrames2 = receiver.OnDataChunk(chunk2);
            var sortFrames3 = receiver.OnDataChunk(chunk3);

            Assert.Single(sortFrames1);
            Assert.Equal(0, sortFrames1.Single().StreamSeqNum);
            Assert.Equal("00", sortFrames1.Single().UserData.HexStr());
            Assert.Single(sortFrames2);
            Assert.Equal(1, sortFrames2.Single().StreamSeqNum);
            Assert.Equal("01", sortFrames2.Single().UserData.HexStr());
            Assert.Single(sortFrames3);
            Assert.Equal(2, sortFrames3.Single().StreamSeqNum);
            Assert.Equal("02", sortFrames3.Single().UserData.HexStr());
            Assert.Equal(0, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that single packet ordered chunks get delivered correctly when received out
        /// of order.
        /// </summary>
        [Fact]
        public void StreamPacketsReceviedOutOfOrder()
        {
            // Streams start at sequence number 0, so deliver up to 65534 to test the sequence number wrap.
            const uint initialTSN = uint.MaxValue - ushort.MaxValue;
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, initialTSN);
            for (ushort seqNum = 0; seqNum < ushort.MaxValue; seqNum++)
            {
                Assert.Single(receiver.OnDataChunk(new SctpDataChunk(false, true, true, initialTSN + seqNum, 0, seqNum, 0, new byte[] { 0x00 })));
            }

            SctpDataChunk chunk0 = new SctpDataChunk(false, true, true, uint.MaxValue, 0, ushort.MaxValue, 0, new byte[] { 0x00 });
            SctpDataChunk chunk1 = new SctpDataChunk(false, true, true, 0, 0, 0, 0, new byte[] { 0x00 });
            SctpDataChunk chunk2 = new SctpDataChunk(false, true, true, 1, 0, 1, 0, new byte[] { 0x01 });
            SctpDataChunk chunk3 = new SctpDataChunk(false, true, true, 2, 0, 2, 0, new byte[] { 0x02 });

            var sortFrames0 = receiver.OnDataChunk(chunk0);
            var sortFrames1 = receiver.OnDataChunk(chunk3);
            var sortFrames2 = receiver.OnDataChunk(chunk2);
            var sortFrames3 = receiver.OnDataChunk(chunk1);

            Assert.Single(sortFrames0);
            Assert.Empty(sortFrames1);
            Assert.Empty(sortFrames2);
            Assert.Equal(3, sortFrames3.Count);
            Assert.Equal(0, sortFrames3.First().StreamSeqNum);
            Assert.Equal("00", sortFrames3.First().UserData.HexStr());
            Assert.Equal(2, sortFrames3.Last().StreamSeqNum);
            Assert.Equal("02", sortFrames3.Last().UserData.HexStr());
            Assert.Equal(0, receiver.ForwardTSNCount);
        }

        /// <summary>
        /// Tests that a forward TSN list with only single entry generates the correct gap report.
        /// </summary>
        [Fact]
        public void GetSingleGapReport()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, 25);
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 25, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 30, 0, 0, 0, new byte[] { 0x33 }));

            var gapReports = receiver.GetForwardTSNGaps();

            Assert.Single(gapReports);

            var report = gapReports.Single();

            Assert.Equal(5, report.Start);
            Assert.Equal(5, report.End);
        }

        /// <summary>
        /// Tests that a forward TSN list with only single entry generates the correct gap report
        /// when the TSN gaps occurs across a TNS wrap.
        /// </summary>
        [Fact]
        public void GetSingleGapReportWithWrap()
        {
            uint initialTSN = uint.MaxValue - 2;
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, initialTSN);
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 2, 0, 0, 0, new byte[] { 0x33 }));

            var gapReports = receiver.GetForwardTSNGaps();

            Assert.Single(gapReports);

            var report = gapReports.Single();

            Assert.Equal(5, report.Start);
            Assert.Equal(5, report.End);
        }

        /// <summary>
        /// Tests that a forward TSN list with two gaps generates the correct reports.
        /// </summary>
        [Fact]
        public void GetTwoGapReports()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, 15005);
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 15005, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 15007, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 15008, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 15010, 0, 0, 0, new byte[] { 0x33 }));

            var gapReports = receiver.GetForwardTSNGaps();

            Assert.Equal(2, gapReports.Count);
            Assert.True(gapReports[0].Start == 2 && gapReports[0].End == 3);
            Assert.True(gapReports[1].Start == 5 && gapReports[1].End == 5);
        }

        /// <summary>
        /// Gap reports past a wrap of the TSN to 0 are in ascending order of offset, and a block runs across
        /// the wrap rather than being split there. They used to be in TSN order, past the wrap first.
        /// </summary>
        [Fact]
        public void GapReportsAcrossTheTsnWrapAreInOrder()
        {
            uint initialTSN = uint.MaxValue - 4;
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, initialTSN);

            // TSNs 2^32 - 3, 2^32 - 1 and 1 are missing.
            foreach (uint tsn in new[] { initialTSN, uint.MaxValue - 2, uint.MaxValue, 0u, 2u })
            {
                receiver.OnDataChunk(new SctpDataChunk(true, true, true, tsn, 0, 0, 0, new byte[] { 0x33 }));
            }

            var gapReports = receiver.GetForwardTSNGaps();

            Assert.Equal(new (ushort, ushort)[] { (2, 2), (4, 5), (7, 7) }, gapReports.Select(gap => (gap.Start, gap.End)));
        }

        /// <summary>
        /// Tests that a forward TSN list with three gaps generates the correct reports.
        /// </summary>
        [Fact]
        public void GetThreeGapReports()
        {
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, 3);
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 3, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 7, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 8, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 9, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 11, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 12, 0, 0, 0, new byte[] { 0x33 }));
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, 14, 0, 0, 0, new byte[] { 0x33 }));

            var gapReports = receiver.GetForwardTSNGaps();

            Assert.Equal(3, gapReports.Count);
            Assert.True(gapReports[0].Start == 4 && gapReports[0].End == 6);
            Assert.True(gapReports[1].Start == 8 && gapReports[1].End == 9);
            Assert.True(gapReports[2].Start == 11 && gapReports[2].End == 11);
        }

        /// <summary>
        /// Tests that a forward TSN list that has a duplicate TSN that's already been 
        /// received does not generate a gap report.
        /// </summary>
        [Fact]
        public void GeGapReportWithDuplicateForwardTSN()
        {
            uint initialTSN = Crypto.GetRandomUInt(true);
            SctpDataReceiver receiver = new SctpDataReceiver(0, 0, initialTSN);

            // Forward TSN.
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN + 1, 0, 0, 0, new byte[] { 0x33 }));
            // Initial expected TSN.
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN, 0, 0, 0, new byte[] { 0x33 }));
            // Duplicate of first received TSN.
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN + 1, 0, 0, 0, new byte[] { 0x33 }));

            var gapReports = receiver.GetForwardTSNGaps();

            Assert.Empty(gapReports);
        }

        /// <summary>
        /// Checks that the receiver generates the correct SACK chunk for a single missing DATA chunk.
        /// </summary>
        [Fact]
        public void GetSackForSingleMissingChunk()
        {
            uint arwnd = 131072;
            ushort mtu = 1400;
            uint initialTSN = Crypto.GetRandomUInt(true);

            SctpDataReceiver receiver = new SctpDataReceiver(arwnd, mtu, initialTSN);

            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN, 0, 0, 0, new byte[] { 0x44 }));
            Assert.Equal(initialTSN, receiver.CumulativeAckTSN);

            // Simulate a missing chunk by incrementing the TSN by 2.
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN + 2, 0, 0, 0, new byte[] { 0x44 }));
            Assert.Equal(initialTSN, receiver.CumulativeAckTSN);

            var sack = receiver.GetSackChunk();
            Assert.Equal(initialTSN, sack.CumulativeTsnAck);
            Assert.Single(sack.GapAckBlocks);
            Assert.Equal(2, sack.GapAckBlocks[0].Start);
            Assert.Equal(2, sack.GapAckBlocks[0].End);
        }

        /// <summary>
        /// Checks that the receiver generates a null SACK if the first DATA chunk has not been received.
        /// </summary>
        [Fact]
        public void GetSackForInitialChunkMissing()
        {
            uint arwnd = 131072;
            ushort mtu = 1400;
            uint initialTSN = Crypto.GetRandomUInt(true);

            SctpDataReceiver receiver = new SctpDataReceiver(arwnd, mtu, initialTSN);

            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN + 1, 0, 0, 0, new byte[] { 0x44 }));
            Assert.Null(receiver.CumulativeAckTSN);
            Assert.Null(receiver.GetSackChunk());
        }

        /// <summary>
        /// Checks that the receiver handles the initial chunk being delivered out of order.
        /// </summary>
        [Fact]
        public void InitialChunkOutOfOrder()
        {
            uint arwnd = 131072;
            ushort mtu = 1400;
            uint initialTSN = Crypto.GetRandomUInt(true);

            SctpDataReceiver receiver = new SctpDataReceiver(arwnd, mtu, initialTSN);

            // Skip initial DATA chunk.
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN + 1, 0, 0, 0, new byte[] { 0x44 }));
            Assert.Null(receiver.CumulativeAckTSN);
            Assert.Null(receiver.GetSackChunk());

            // Give the receiver the initial DATA chunk.
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN, 0, 0, 0, new byte[] { 0x44 }));
            Assert.Equal(initialTSN + 1, receiver.CumulativeAckTSN);

            var sack = receiver.GetSackChunk();

            Assert.NotNull(sack);
            Assert.Empty(sack.GapAckBlocks);
        }

        /// <summary>
        /// Checks that the receiver handles the initial chunk being delivered two chunks out of order.
        /// </summary>
        [Fact]
        public void InitialChunkTwoChunkDelay()
        {
            uint arwnd = 131072;
            ushort mtu = 1400;
            uint initialTSN = Crypto.GetRandomUInt(true);

            SctpDataReceiver receiver = new SctpDataReceiver(arwnd, mtu, initialTSN);

            // Skip initial DATA chunk.
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN + 1, 0, 0, 0, new byte[] { 0x44 }));
            Assert.Null(receiver.CumulativeAckTSN);
            Assert.Null(receiver.GetSackChunk());

            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN + 2, 0, 0, 0, new byte[] { 0x44 }));
            Assert.Null(receiver.CumulativeAckTSN);
            Assert.Null(receiver.GetSackChunk());

            // Give the receiver the initial DATA chunk.
            receiver.OnDataChunk(new SctpDataChunk(true, true, true, initialTSN, 0, 0, 0, new byte[] { 0x44 }));
            Assert.Equal(initialTSN + 2, receiver.CumulativeAckTSN);

            var sack = receiver.GetSackChunk();

            Assert.NotNull(sack);
            Assert.Empty(sack.GapAckBlocks);
        }

        /// <summary>
        /// In order fragments of a message that is never ended are held only up to the window. They used to
        /// be held without limit, as only out of order chunks were checked against it.
        /// </summary>
        [Fact]
        public void InOrderFragmentsPastTheWindowAreDropped()
        {
            var receiver = new SctpDataReceiver(10000, 1000, 0);

            for (uint tsn = 0; tsn < 20; tsn++)
            {
                Assert.Empty(receiver.OnDataChunk(Fragment(tsn, tsn == 0, false, 1000)));
            }

            Assert.Equal(10000, receiver.HeldBytes);
            Assert.Equal(9U, receiver.CumulativeAckTSN);
            Assert.Equal(0U, receiver.GetSackChunk().ARwnd);
        }

        /// <summary>
        /// A message as long as the window is still received.
        /// </summary>
        [Fact]
        public void MessageFillingTheWindowIsDelivered()
        {
            var receiver = new SctpDataReceiver(10000, 1000, 0);
            var frames = new List<SctpDataFrame>();

            for (uint tsn = 0; tsn < 10; tsn++)
            {
                frames.AddRange(receiver.OnDataChunk(Fragment(tsn, tsn == 0, tsn == 9, 1000)));
            }

            Assert.Equal(10000, frames.Single().UserData.Length);
            Assert.Equal(0, receiver.HeldBytes);
            Assert.Equal(0, receiver.HeldCount);
        }

        /// <summary>
        /// A message longer than 256 KB, in a window that has room for it, is delivered whole. It used to be
        /// copied into a 256 KB buffer, which threw part way through and left the rest of its fragments held.
        /// </summary>
        [Fact]
        public void MessageLongerThan256KBIsDelivered()
        {
            const uint count = 300;
            const int length = 1200;
            var receiver = new SctpDataReceiver(1000000, 1200, 0);
            var frames = new List<SctpDataFrame>();

            for (uint tsn = 0; tsn < count; tsn++)
            {
                frames.AddRange(receiver.OnDataChunk(Fragment(tsn, tsn == 0, tsn == count - 1, length)));
            }

            var message = frames.Single().UserData;
            Assert.Equal(count * length, (uint)message.Length);
            Assert.All(Enumerable.Range(0, (int)count), index => Assert.Equal((byte)index, message[index * length]));
            Assert.Equal(0, receiver.HeldBytes);
            Assert.Equal(0, receiver.HeldCount);
        }

        /// <summary>
        /// With the window full, a chunk that fills a gap is still taken: it is what lets the data held after
        /// it be delivered.
        /// </summary>
        [Fact]
        public void ChunkFillingAGapIsTakenWithTheWindowFull()
        {
            var receiver = new SctpDataReceiver(9500, 1000, 0);

            Assert.Empty(receiver.OnDataChunk(Fragment(0, true, false, 1000)));
            for (uint tsn = 2; tsn < 10; tsn++)
            {
                Assert.Empty(receiver.OnDataChunk(Fragment(tsn, false, tsn == 9, 1000)));
            }
            Assert.Equal(9000, receiver.HeldBytes);

            var frames = receiver.OnDataChunk(Fragment(1, false, false, 1000));

            Assert.Equal(10000, frames.Single().UserData.Length);
            Assert.Equal(9U, receiver.CumulativeAckTSN);
            Assert.Equal(0, receiver.HeldBytes);
        }

        /// <summary>
        /// With the window full, a chunk past the largest TSN received is dropped (RFC9260 6.2), even one that
        /// wouldn't be held, in order or not.
        /// </summary>
        [Fact]
        public void NewDataIsDroppedWithTheWindowFull()
        {
            var receiver = new SctpDataReceiver(10000, 1000, 0);
            for (uint tsn = 0; tsn < 10; tsn++)
            {
                receiver.OnDataChunk(Fragment(tsn, tsn == 0, false, 1000));
            }

            Assert.Empty(receiver.OnDataChunk(new SctpDataChunk(true, true, true, 10, 1, 0, 0, new byte[10])));
            Assert.Empty(receiver.OnDataChunk(new SctpDataChunk(true, true, true, 12, 1, 0, 0, new byte[10])));

            var sack = receiver.GetSackChunk();
            Assert.Equal(9U, sack.CumulativeTsnAck);
            Assert.Empty(sack.GapAckBlocks);
        }

        /// <summary>
        /// The number of chunks held is limited as well as their bytes, so tiny chunks can't have a very large
        /// number held. The window is advertised as closed when the limit is reached.
        /// </summary>
        [Fact]
        public void HeldChunksAreLimitedInNumber()
        {
            // The default 262144 byte window holds up to 4096 chunks.
            var receiver = new SctpDataReceiver(0, 0, 0);

            for (uint tsn = 0; tsn < 5000; tsn++)
            {
                receiver.OnDataChunk(Fragment(tsn, tsn == 0, false, 1));
            }

            Assert.Equal(4096, receiver.HeldCount);
            Assert.Equal(4095U, receiver.CumulativeAckTSN);
            Assert.Equal(0U, receiver.GetSackChunk().ARwnd);
        }

        /// <summary>
        /// A second message held with the same stream sequence number is ignored. Holding it used to throw.
        /// </summary>
        [Fact]
        public void SecondMessageWithAHeldStreamSequenceNumberIsIgnored()
        {
            var receiver = new SctpDataReceiver(0, 0, 0);

            Assert.Empty(receiver.OnDataChunk(new SctpDataChunk(false, true, true, 0, 0, 1, 0, new byte[] { 1 })));
            Assert.Empty(receiver.OnDataChunk(new SctpDataChunk(false, true, true, 1, 0, 1, 0, new byte[] { 2 })));

            Assert.Equal(1, receiver.HeldCount);
            Assert.Equal(new byte[] { 0, 1 }, receiver.OnDataChunk(new SctpDataChunk(false, true, true, 2, 0, 0, 0, new byte[] { 0 }))
                .Select(frame => frame.UserData[0]));
            Assert.Equal(0, receiver.HeldCount);
        }

        /// <summary>
        /// A FORWARD TSN that skips a partly received message releases its fragments from what is held.
        /// </summary>
        [Fact]
        public void ForwardTsnReleasesTheFragmentsOfASkippedMessage()
        {
            var receiver = new SctpDataReceiver(0, 0, 0);
            receiver.OnDataChunk(Fragment(0, true, false, 100));
            receiver.OnDataChunk(Fragment(1, false, false, 100));
            receiver.OnDataChunk(Fragment(3, false, false, 100));
            Assert.Equal(3, receiver.HeldCount);

            receiver.OnForwardTsnChunk(new SctpForwardCumulativeTSNChunk(2, new SctpForwardTsnStreamSequence[0]));

            Assert.Equal(0, receiver.HeldCount);
            Assert.Equal(0, receiver.HeldBytes);
        }

        /// <summary>
        /// An unordered fragment of a message, filled with its TSN.
        /// </summary>
        private static SctpDataChunk Fragment(uint tsn, bool begin, bool end, int length)
        {
            return new SctpDataChunk(true, begin, end, tsn, 0, 0, 0, Enumerable.Repeat((byte)tsn, length).ToArray());
        }
    }
}
