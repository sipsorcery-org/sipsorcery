//-----------------------------------------------------------------------------
// Filename: SctpDataSenderUnitTest.cs
//
// Description: Unit tests for the SctpDataSender class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 05 Apr 2021	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    public class SctpDataSenderUnitTest
    {
        private readonly ILogger logger;

        public SctpDataSenderUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests that a small buffer, less than MTU, gets processed correctly.
        /// </summary>
        [Fact]
        public async Task SmallBufferSend()
        {
            BlockingCollection<byte[]> inStm = new BlockingCollection<byte[]>();
            BlockingCollection<byte[]> outStm = new BlockingCollection<byte[]>();
            var mockTransport = new MockB2BSctpTransport(outStm, inStm);
            SctpAssociation assoc = new SctpAssociation(mockTransport, null, 5000, 5000, 1400, 0);

            SctpDataSender sender = new SctpDataSender("dummy", assoc.SendChunk, 1400, 0, 1000);
            sender.StartSending();
            sender.SendData(0, 0, new byte[] { 0x00, 0x01, 0x02 });

            await Task.Delay(100);

            Assert.Single(outStm);

            byte[] sendBuffer = outStm.Single();
            SctpPacket pkt = SctpPacket.Parse(sendBuffer, 0, sendBuffer.Length);

            Assert.NotNull(pkt);
            Assert.NotNull(pkt.Chunks.Single() as SctpDataChunk);

            var datachunk = pkt.Chunks.Single() as SctpDataChunk;

            Assert.Equal("000102", datachunk.UserData.HexStr());
        }

        /// <summary>
        /// Tests that the congestion window gets filled up.
        /// </summary>
        [Fact]
        public async Task FillCongestionWindow()
        {
            uint arwnd = SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW;
            ushort mtu = 1400;

            Action<SctpDataChunk> blackholeSender = (chunk) => { };

            SctpDataSender sender = new SctpDataSender("dummy", blackholeSender, mtu, 0, arwnd);
            sender.StartSending();

            Assert.Equal(SctpDataSender.CONGESTION_WINDOW_FACTOR, sender._congestionWindow);

            var buffer = new byte[mtu];
            
            sender.SendData(0, 0, buffer);
            sender.SendData(0, 0, buffer);
            sender.SendData(0, 0, buffer);
            sender.SendData(0, 0, buffer);

            await Task.Delay(100);

            Assert.True(sender._congestionWindow < sender._outstandingBytes);
        }

        /// <summary>
        /// Regression test for the DoSend Reset-race (producer-consumer lost-wakeup).
        /// Before the fix, <c>_senderMre.Reset()</c> ran AFTER the send work, so any
        /// <c>Set()</c> fired by an incoming SACK in the window between the last chunk
        /// sent and the Reset was wiped, and the thread blocked for the full
        /// <see cref="SctpDataSender.BURST_PERIOD_MILLISECONDS"/> (50 ms) before noticing
        /// more cwnd was available. This capped throughput at
        /// <c>MAX_BURST * MTU / BURST_PERIOD = 4 * 1300 / 50 ms = 104 KB/s</c> even on
        /// localhost loopback where SACKs round-trip in microseconds.
        ///
        /// With the fix (Reset moved to the TOP of the loop, preserving Set-during-send
        /// for the next Wait), 500 KB ships in well under 500 ms on any reasonable
        /// machine - the bottleneck becomes the ManualResetEventSlim wake latency
        /// (sub-millisecond), not the 50 ms burst period.
        ///
        /// Pre-fix expected: 500 KB / 104 KB/s = ~4800 ms + slow-start ramp = ~5+ seconds.
        /// Post-fix expected: under 500 ms.
        /// Threshold set at 2000 ms to leave slack for CI jitter while still proving
        /// we're not on the broken 100-KB/s ceiling.
        /// </summary>
        [Fact]
        public async Task Throughput_FastSackWake_ExceedsBurstCeiling()
        {
            uint arwnd = SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW;
            ushort mtu = 1400;
            uint initialTSN = 0;

            SctpDataReceiver receiver = new SctpDataReceiver(arwnd, mtu, initialTSN);
            SctpDataSender sender = new SctpDataSender("throughput-probe", null, mtu, initialTSN, arwnd);

            // Deliver data + SACK synchronously on the sender's own DoSend thread - the
            // worst case for the Reset race, because the SACK's Set() fires BEFORE the
            // Reset that wiped it pre-fix.
            Action<SctpDataChunk> doSend = (chunk) =>
            {
                receiver.OnDataChunk(chunk);
                sender.GotSack(receiver.GetSackChunk());
            };
            sender._sendDataChunk = doSend;
            sender.StartSending();

            // 360 chunks of 1400 bytes = 504 KB. Large enough to exit slow-start and
            // enter the steady-state where the race would dominate, small enough that
            // a fast machine finishes in milliseconds.
            const int chunksToSend = 360;
            var buffer = new byte[mtu];

            var sw = Stopwatch.StartNew();
            for (int i = 0; i < chunksToSend; i++)
            {
                sender.SendData(0, 0, buffer);
            }

            // Wait for all chunks to be acknowledged by the receiver.
            uint expectedAckTSN = (uint)(chunksToSend - 1);
            while (receiver.CumulativeAckTSN != expectedAckTSN && sw.ElapsedMilliseconds < 10000)
            {
                await Task.Delay(5);
            }
            sw.Stop();

            Assert.Equal(expectedAckTSN, receiver.CumulativeAckTSN);
            Assert.True(sw.ElapsedMilliseconds < 2000,
                $"Throughput regression: {chunksToSend * mtu} bytes took {sw.ElapsedMilliseconds} ms (effective {(double)(chunksToSend * mtu) / sw.ElapsedMilliseconds:F1} KB/s). Expected under 2000 ms with SACK-wake race fix. Pre-fix throughput is capped at ~104 KB/s by the Reset race, giving ~{chunksToSend * mtu / 104} ms.");
        }

        /// <summary>
        /// Tests that the congestion window increases in slow start mode.
        /// </summary>
        [Fact(Skip = "Regularly failing on AppVeyor CI.")]
        public async Task IncreaseCongestionWindowSlowStart()
        {
            uint arwnd = SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW;
            ushort mtu = 1400;
            uint initialTSN = 0;

            SctpDataReceiver receiver = new SctpDataReceiver(arwnd, mtu, initialTSN);
            SctpDataSender sender = new SctpDataSender("dummy", null, mtu, initialTSN, arwnd);
            sender._burstPeriodMilliseconds = 1;

            Action<SctpDataChunk> reluctantSender = (chunk) =>
            {
                if (chunk.TSN % 5 == 0)
                {
                    receiver.OnDataChunk(chunk);
                    sender.GotSack(receiver.GetSackChunk());
                }
            };

            sender._sendDataChunk = reluctantSender;
            sender.StartSending();

            Assert.Equal(SctpDataSender.CONGESTION_WINDOW_FACTOR, sender._congestionWindow);

            var buffer = new byte[mtu];

            for (int i = 0; i <= 10; i++)
            {
                sender.SendData(0, 0, buffer);
            }

            await Task.Delay(100);

            Assert.Equal(SctpDataSender.CONGESTION_WINDOW_FACTOR + mtu, sender._congestionWindow);
        }

        /// <summary>
        /// A lost tail on a reliable stream gets no gap reports, so only the retransmission timer
        /// recovers it. One expiry marks every outstanding chunk for retransmission (RFC4960 6.3.3 E3)
        /// and the chunks that don't fit in the first burst are resent as SACKs arrive, so the RTO
        /// is backed off once rather than once per burst.
        /// </summary>
        [Fact]
        public async Task LostReliableTailIsRetransmittedAfterOneTimeout()
        {
            const ushort mtu = 1400;
            const uint arwnd = 131072;
            const int rtoMilliseconds = 500;
            const int deliveredCount = 4;
            const int tailCount = 12;
            uint initialTSN = Crypto.GetRandomUInt(true);
            uint Tsn(int offset) => unchecked(initialTSN + (uint)offset);
            bool IsInTail(uint tsn) => unchecked(tsn - initialTSN) >= deliveredCount;

            var receiver = new SctpDataReceiver(arwnd, mtu, initialTSN);
            var sender = new SctpDataSender("dummy", null, mtu, initialTSN, arwnd);
            // A short burst period gets the whole tail sent well inside one RTO.
            sender._burstPeriodMilliseconds = 1;
            sender._rtoInitialMilliseconds = rtoMilliseconds;
            sender._rtoMinimumMilliseconds = rtoMilliseconds;

            var sent = new ConcurrentQueue<(uint tsn, int sendCount)>();

            // The first transmission of each chunk in the tail is lost. Everything else arrives
            // and is acknowledged straight away.
            sender._sendDataChunk = chunk =>
            {
                sent.Enqueue((chunk.TSN, chunk.SendCount));

                if (!IsInTail(chunk.TSN) || chunk.SendCount > 1)
                {
                    receiver.OnDataChunk(chunk);
                    sender.GotSack(receiver.GetSackChunk());
                }
            };

            sender.StartSending();

            // Acknowledged first transmissions give the sender a round trip time, which the back off needs.
            for (int i = 0; i < deliveredCount; i++)
            {
                sender.SendData(0, 0, new byte[] { (byte)i });
            }
            await WaitUntilAsync(() => receiver.CumulativeAckTSN == Tsn(deliveredCount - 1), TimeSpan.FromSeconds(5));
            double rtoBeforeLoss = sender._rto;

            for (int i = deliveredCount; i < deliveredCount + tailCount; i++)
            {
                sender.SendData(0, 0, new byte[] { (byte)i });
            }
            await WaitUntilAsync(() => receiver.CumulativeAckTSN == Tsn(deliveredCount + tailCount - 1), TimeSpan.FromSeconds(10));
            sender.Close();

            // Retransmissions give no round trip samples, so one expiry leaves the RTO doubled once.
            Assert.Equal(2 * rtoBeforeLoss, sender._rto);

            // Each lost chunk was retransmitted exactly once.
            var tailSendCounts = sent
                .Where(x => IsInTail(x.tsn))
                .GroupBy(x => x.tsn)
                .Select(g => g.Max(x => x.sendCount))
                .ToList();
            Assert.Equal(tailCount, tailSendCounts.Count);
            Assert.All(tailSendCounts, count => Assert.Equal(2, count));
        }

        /// <summary>
        /// A gap report with blocks that overlap or go past the last chunk sent is ignored as a whole, and the next
        /// valid one is used. An end of 65535 used to keep the thread that handles the SACK in a loop for good.
        /// </summary>
        [Theory]
        [InlineData(2, 65535)]
        [InlineData(2, 65534)]
        [InlineData(2, 5)] // One past the last chunk sent.
        [InlineData(0, 4)]
        [InlineData(4, 2, 3, 3)] // Ends before it starts
        [InlineData(2, 3, 3, 4)] // Overlap
        [InlineData(3, 4, 2, 3)] // Overlap once sorted
        public async Task InvalidGapReportIsIgnored(params int[] blocks)
        {
            const ushort mtu = 100;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, 1, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender._congestionWindow = 10 * mtu;
            sender.StartSending();
            sender.SendData(0, 0, new byte[5 * mtu]);
            await WaitUntilAsync(() => sender._outstandingBytes == 5 * mtu, TimeSpan.FromSeconds(5));
            sender.GotSack(new SctpSackChunk(1, 1 << 20));
            Assert.Equal(4u * mtu, sender._outstandingBytes);

            var sack = new SctpSackChunk(1, 1 << 20);
            for (int i = 0; i < blocks.Length; i += 2)
            {
                sack.GapAckBlocks.Add(new SctpTsnGapBlock { Start = (ushort)blocks[i], End = (ushort)blocks[i + 1] });
            }
            AssertReturns(() => sender.GotSack(sack));
            Assert.Equal(4u * mtu, sender._outstandingBytes);

            sack = new SctpSackChunk(1, 1 << 20);
            sack.GapAckBlocks.Add(new SctpTsnGapBlock { Start = 2, End = 2 });
            sack.GapAckBlocks.Add(new SctpTsnGapBlock { Start = 4, End = 4 });
            sender.GotSack(sack);
            sender.Close();
            Assert.Equal(2u * mtu, sender._outstandingBytes);
        }

        /// <summary>
        /// SIPSorcery's receiver lists gap blocks by TSN, so after the TSN wraps around to 0 they are out of order,
        /// and the blocks just before and after 0 are not joined. Such a gap report is still used.
        /// </summary>
        [Fact]
        public async Task GapReportIsUsedWhenTheTsnWrapsAround()
        {
            const ushort mtu = 100;
            const uint initialTSN = uint.MaxValue - 4;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender._congestionWindow = 10 * mtu;
            var receiver = new SctpDataReceiver(1 << 20, mtu, initialTSN);

            // Eight chunks, from TSN 2^32 - 5 to 2. Two before 0 and one after it are lost.
            var lost = new[] { uint.MaxValue - 3, uint.MaxValue - 1, 1u };
            sender._sendDataChunk = chunk =>
            {
                if (!lost.Contains(chunk.TSN))
                {
                    receiver.OnDataChunk(chunk);
                }
            };
            sender.StartSending();
            sender.SendData(0, 0, new byte[8 * mtu]);
            await WaitUntilAsync(() => sender._outstandingBytes == 8 * mtu, TimeSpan.FromSeconds(5));

            var sack = receiver.GetSackChunk();
            Assert.Equal(initialTSN, sack.CumulativeTsnAck);
            Assert.Equal(new (ushort, ushort)[] { (2, 2), (4, 5), (7, 7) }, sack.GapAckBlocks.Select(block => (block.Start, block.End)));

            sender.GotSack(sack);
            sender.Close();
            Assert.Equal(3u * mtu, sender._outstandingBytes);
            Assert.Equal(lost.OrderBy(tsn => tsn), sender._missingChunks.Keys.OrderBy(tsn => tsn));
        }

        /// <summary>
        /// Earlier versions of SIPSorcery's receiver listed gap blocks by TSN, so after the TSN wrapped around
        /// to 0 the blocks past the wrap came first, and the blocks either side of 0 were not joined. Such a gap
        /// report is still used.
        /// </summary>
        [Fact]
        public async Task GapReportOutOfOrderAfterTheTsnWrapIsUsed()
        {
            const ushort mtu = 100;
            const uint initialTSN = uint.MaxValue - 4;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender._congestionWindow = 10 * mtu;
            sender.StartSending();
            sender.SendData(0, 0, new byte[8 * mtu]);
            await WaitUntilAsync(() => sender._outstandingBytes == 8 * mtu, TimeSpan.FromSeconds(5));

            // Eight chunks, from TSN 2^32 - 5 to 2: 2^32 - 4, 2^32 - 2 and 1 were lost.
            var sack = new SctpSackChunk(initialTSN, 1 << 20);
            foreach (ushort offset in new ushort[] { 5, 7, 2, 4 })
            {
                sack.GapAckBlocks.Add(new SctpTsnGapBlock { Start = offset, End = offset });
            }
            sender.GotSack(sack);
            sender.Close();

            Assert.Equal(3u * mtu, sender._outstandingBytes);
            Assert.Equal(new[] { 1u, uint.MaxValue - 3, uint.MaxValue - 1 }, sender._missingChunks.Keys.OrderBy(tsn => tsn));
        }

        /// <summary>
        /// A peer that lost the initial TSN acknowledges the initial TSN minus one (RFC9260 3.3.4). Its gap
        /// report is used, from that TSN. It used to be read as offsets from TSN 0.
        /// </summary>
        [Fact]
        public async Task FirstSackOfTheInitialTsnMinusOneUsesItsGapReport()
        {
            const ushort mtu = 100;
            const uint initialTSN = 1000;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender.StartSending();
            sender.SendData(0, 0, new byte[3 * mtu]);
            await WaitUntilAsync(() => sender._outstandingBytes == 3 * mtu, TimeSpan.FromSeconds(5));

            var sack = new SctpSackChunk(initialTSN - 1, 1 << 20);
            sack.GapAckBlocks.Add(new SctpTsnGapBlock { Start = 2, End = 3 });
            sender.GotSack(sack);
            sender.Close();

            Assert.Equal((uint)mtu, sender._outstandingBytes);
            Assert.Equal(new[] { initialTSN }, sender._missingChunks.Keys);
        }

        /// <summary>
        /// A SACK can't acknowledge the next TSN, which hasn't been sent yet, as the first SACK or a later one.
        /// </summary>
        [Fact]
        public async Task SackCannotAcknowledgeTheNextTsn()
        {
            const ushort mtu = 100;
            const uint initialTSN = 1000;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender.StartSending();
            sender.SendData(0, 0, new byte[3 * mtu]);
            await WaitUntilAsync(() => sender._outstandingBytes == 3 * mtu, TimeSpan.FromSeconds(5));
            Assert.Equal(initialTSN + 3, sender.TSN);

            sender.GotSack(new SctpSackChunk(initialTSN + 3, 1 << 20));
            Assert.Equal(3u * mtu, sender._outstandingBytes);

            sender.GotSack(new SctpSackChunk(initialTSN, 1 << 20));
            Assert.Equal(2u * mtu, sender._outstandingBytes);

            sender.GotSack(new SctpSackChunk(initialTSN + 3, 1 << 20));
            Assert.Equal(2u * mtu, sender._outstandingBytes);

            sender.GotSack(new SctpSackChunk(initialTSN + 2, 1 << 20));
            sender.Close();
            Assert.Equal(0u, sender._outstandingBytes);
        }

        /// <summary>
        /// 65535 is also the end of a valid block, if that many chunks are in flight.
        /// </summary>
        [Fact]
        public async Task GapBlockCanEndAtTheHighestOffset()
        {
            const ushort mtu = 100;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, 1, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender.StartSending();
            sender.SendData(0, 0, new byte[3 * mtu]);
            await WaitUntilAsync(() => sender._outstandingBytes == 3 * mtu, TimeSpan.FromSeconds(5));

            // As if 70000 chunks had been sent. Really sending them would take too long.
            sender.TSN = 70001;
            var sack = new SctpSackChunk(1, 1 << 20);
            sack.GapAckBlocks.Add(new SctpTsnGapBlock { Start = 2, End = 65535 });
            AssertReturns(() => sender.GotSack(sack));
            sender.Close();

            // Only the chunk before the block is left.
            Assert.Equal((uint)mtu, sender._outstandingBytes);
        }

        /// <summary>
        /// The first SACK can't acknowledge chunks that were not sent either. It used to be able to, and the
        /// sender then went through up to 2^31 TSNs to remove them.
        /// </summary>
        [Fact]
        public async Task FirstSackCannotAcknowledgeChunksThatWereNotSent()
        {
            const ushort mtu = 100;
            const uint initialTSN = 0x40000000;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender.StartSending();
            sender.SendData(0, 0, new byte[3 * mtu]);
            await WaitUntilAsync(() => sender._outstandingBytes == 3 * mtu, TimeSpan.FromSeconds(5));

            AssertReturns(() => sender.GotSack(new SctpSackChunk(initialTSN + 0x3FFFFFFF, 1 << 20)));
            Assert.Equal(3u * mtu, sender._outstandingBytes);

            sender.GotSack(new SctpSackChunk(initialTSN + 1, 1 << 20));
            sender.Close();
            Assert.Equal((uint)mtu, sender._outstandingBytes);
        }

        /// <summary>
        /// Runs something that may never return, without keeping the test run waiting for it.
        /// </summary>
        private static void AssertReturns(Action action)
        {
            var thread = new Thread(() => action()) { IsBackground = true };
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "It did not return.");
        }

        private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;

            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    Assert.Fail($"Condition not met within {timeout.TotalSeconds} seconds.");
                }

                await Task.Delay(10);
            }
        }
    }
}
