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
        /// The peer's a_rwnd from its INIT or INIT ACK is the initial receiver window and slow start threshold
        /// (RFC9260 6.2.1 A, 7.2.1). The threshold used to stay at SIPSorcery's own default window.
        /// </summary>
        [Fact]
        public void PeersInitialWindowSetsTheReceiverWindowAndSlowStartThreshold()
        {
            var sender = new SctpDataSender("dummy", _ => { }, 1000, 1, SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW);

            sender.SetReceiverWindow(4_718_592);

            Assert.Equal(4_718_592u, sender.ReceiverWindow);
            Assert.Equal(4_718_592u, sender._slowStartThreshold);
        }

        /// <summary>
        /// New DATA only goes while the peer's receive window has room for it (RFC9260 6.1 A), however large the
        /// congestion window and burst. The window is the latest a_rwnd less the bytes in flight (6.2.1). It used
        /// to be only recomputed on a SACK, so a sender with a large congestion window went on past it.
        /// </summary>
        [Fact]
        public async Task NewDataStaysWithinTheReceiverWindow()
        {
            const ushort mtu = 100;
            const uint initialTSN = 1000;
            var sent = new ConcurrentQueue<uint>();
            var sender = new SctpDataSender("dummy", chunk => sent.Enqueue(chunk.TSN), mtu, initialTSN, 3 * mtu);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender._burstPeriodMilliseconds = 1;
            sender._maxBurst = 100;
            sender._congestionWindow = 100 * mtu;
            sender.StartSending();

            sender.SendData(0, 0, new byte[10 * mtu]);
            await WaitUntilAsync(() => sent.Count == 3, TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            Assert.Equal(3, sent.Count);
            Assert.Equal(0u, sender.ReceiverWindow);
            Assert.Equal(7ul * mtu, sender.BufferedAmount);

            // The first chunk is acknowledged and the peer's buffer is empty again: room for one more chunk
            // beside the two in flight.
            sender.GotSack(new SctpSackChunk(initialTSN, 3 * mtu));
            await WaitUntilAsync(() => sent.Count == 4, TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            Assert.Equal(4, sent.Count);

            // The peer's application is slow: the second chunk is acknowledged, but the peer still holds two
            // chunks, so the two in flight fill what's left.
            sender.GotSack(new SctpSackChunk(initialTSN + 1, mtu));
            await Task.Delay(100);
            Assert.Equal(4, sent.Count);
            Assert.Equal(0u, sender.ReceiverWindow);

            sender.GotSack(new SctpSackChunk(initialTSN + 3, 3 * mtu));
            await WaitUntilAsync(() => sent.Count == 7, TimeSpan.FromSeconds(5));
            await Task.Delay(100);
            sender.Close();

            Assert.Equal(7, sent.Count);
            Assert.Equal(Enumerable.Range(0, 7).Select(i => initialTSN + (uint)i), sent);
            Assert.Equal(3ul * mtu, sender.BufferedAmount);
        }

        /// <summary>
        /// When the peer's window is closed and nothing is outstanding, a single chunk goes as a zero window probe,
        /// one RTO after the window was found closed, and the next probe after twice that (RFC9260 6.1 A).
        /// </summary>
        [Fact]
        public async Task ZeroWindowProbesGoOneRtoAfterTheWindowClosesThenDoubling()
        {
            const ushort mtu = 100;
            const uint initialTSN = 1000;
            const int rtoMilliseconds = 300;
            // DateTime.UtcNow can be read a little early on one thread for another.
            TimeSpan tolerance = TimeSpan.FromMilliseconds(5);
            var sent = new ConcurrentQueue<(uint tsn, DateTime at)>();
            var sender = new SctpDataSender("dummy", chunk => sent.Enqueue((chunk.TSN, DateTime.UtcNow)), mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = rtoMilliseconds;
            sender._rtoMinimumMilliseconds = rtoMilliseconds;
            sender._burstPeriodMilliseconds = 1;
            sender.StartSending();

            // A slow test run can make the RTO longer than the minimum, from the round trip times its SACKs give,
            // and a SACK later than the RTO lets the retransmission timer resend a probe: so the waits are long and
            // look for the TSNs.
            TimeSpan timeout = TimeSpan.FromSeconds(30);
            (uint tsn, DateTime at) FirstSendOf(uint tsn) => sent.First(x => x.tsn == tsn);

            sender.SendData(0, 0, new byte[mtu]);
            await WaitUntilAsync(() => sent.Any(x => x.tsn == initialTSN), timeout);

            // The peer acknowledges the chunk with its buffer full.
            sender.GotSack(new SctpSackChunk(initialTSN, 0));
            DateTime closedAt = DateTime.UtcNow;
            sender.SendData(0, 0, new byte[4 * mtu]);

            await WaitUntilAsync(() => sent.Any(x => x.tsn == initialTSN + 1), timeout);
            var firstProbe = FirstSendOf(initialTSN + 1);
            Assert.True(firstProbe.at - closedAt >= TimeSpan.FromMilliseconds(rtoMilliseconds) - tolerance,
                $"The first probe went {(firstProbe.at - closedAt).TotalMilliseconds:F0} ms after the window closed.");

            // Taken in, with the window still closed. Nothing more went while the probe was outstanding.
            DateTime firstProbeAckedAt = DateTime.UtcNow;
            sender.GotSack(new SctpSackChunk(initialTSN + 1, 0));
            await WaitUntilAsync(() => sent.Any(x => x.tsn == initialTSN + 2), timeout);
            var secondProbe = FirstSendOf(initialTSN + 2);
            Assert.True(secondProbe.at >= firstProbeAckedAt - tolerance, "The second probe went before the first was acknowledged.");
            Assert.True(secondProbe.at - firstProbe.at >= TimeSpan.FromMilliseconds(2 * rtoMilliseconds) - tolerance,
                $"The second probe went {(secondProbe.at - firstProbe.at).TotalMilliseconds:F0} ms after the first.");

            // The window opens and the rest goes at once.
            sender.GotSack(new SctpSackChunk(initialTSN + 2, 1 << 20));
            await WaitUntilAsync(() => sent.Any(x => x.tsn == initialTSN + 4), timeout);
            sender.Close();
        }

        /// <summary>
        /// In slow start the congestion window only grows while it is fully used, by the bytes acknowledged and
        /// at most one MTU per SACK (RFC9260 7.2.1). It used to be judged on the bytes still outstanding after
        /// the SACK's chunks were taken off, so a SACK that acknowledged anything barely ever grew it.
        /// </summary>
        [Fact]
        public async Task SlowStartGrowsTheCongestionWindowOnlyWhenItIsFullyUsed()
        {
            const ushort mtu = 1000;
            const uint initialTSN = 1000;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender._burstPeriodMilliseconds = 1;
            sender._maxBurst = 100;
            sender.StartSending();
            uint initialCwnd = sender._congestionWindow;
            Assert.Equal(4u * mtu, initialCwnd);

            // Two chunks don't fill the window, so acknowledging one doesn't grow it.
            sender.SendData(0, 0, new byte[2 * mtu]);
            await WaitUntilAsync(() => sender._outstandingBytes == 2 * mtu, TimeSpan.FromSeconds(5));
            sender.GotSack(new SctpSackChunk(initialTSN, 1 << 20));
            Assert.Equal(initialCwnd, sender._congestionWindow);

            // With more queued the sender stops once the flightsize reaches cwnd.
            sender.SendData(0, 0, new byte[10 * mtu]);
            await WaitUntilAsync(() => sender.FlightBytes == initialCwnd, TimeSpan.FromSeconds(5));
            await Task.Delay(50);
            Assert.Equal(initialCwnd, sender.FlightBytes);

            // Two chunks acknowledged grow it by one MTU.
            sender.GotSack(new SctpSackChunk(initialTSN + 2, 1 << 20));
            sender.Close();
            Assert.Equal(initialCwnd + mtu, sender._congestionWindow);
        }

        /// <summary>
        /// Above the slow start threshold the congestion window grows by one MTU for each congestion window of
        /// bytes acknowledged while it is fully used, about once a round trip (RFC9260 7.2.2). It used to grow
        /// by an MTU on every SACK.
        /// </summary>
        [Fact]
        public async Task CongestionAvoidanceGrowsTheWindowOnceAWindowIsAcknowledged()
        {
            const ushort mtu = 1000;
            const uint initialTSN = 1000;
            var sender = new SctpDataSender("dummy", _ => { }, mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender._burstPeriodMilliseconds = 1;
            sender._maxBurst = 100;
            sender._congestionWindow = 4 * mtu;
            sender._slowStartThreshold = 2 * mtu;
            sender.StartSending();

            sender.SendData(0, 0, new byte[20 * mtu]);

            for (uint i = 0; i < 3; i++)
            {
                // The sender fills the window again after each SACK, which acknowledges one chunk.
                await WaitUntilAsync(() => sender.FlightBytes == 4 * mtu, TimeSpan.FromSeconds(5));
                sender.GotSack(new SctpSackChunk(initialTSN + i, 1 << 20));
                Assert.Equal(4u * mtu, sender._congestionWindow);
                Assert.Equal((i + 1) * mtu, sender._partialBytesAcked);
            }

            await WaitUntilAsync(() => sender.FlightBytes == 4 * mtu, TimeSpan.FromSeconds(5));
            sender.GotSack(new SctpSackChunk(initialTSN + 3, 1 << 20));
            sender.Close();

            Assert.Equal(5u * mtu, sender._congestionWindow);
            Assert.Equal(0u, sender._partialBytesAcked);
        }

        /// <summary>
        /// The third miss indication for a chunk starts Fast Recovery, which halves the congestion window
        /// (RFC9260 7.2.3): it used to drop to one MTU, the reaction to a retransmission timeout. The chunk is resent
        /// at once, though the window is full (7.2.4). SACKs for chunks sent before the retransmission don't resend
        /// it again, as every third SACK used to, but if chunks sent after it arrive without it, it was lost too and
        /// is resent. Losses before the Fast Recovery exit point don't cut the window again.
        /// </summary>
        [Fact]
        public async Task FastRetransmitHalvesTheCongestionWindowAndResendsOnlyALostRetransmission()
        {
            const ushort mtu = 1000;
            const uint initialTSN = 1000;
            var sent = new ConcurrentQueue<(uint tsn, int sendCount)>();
            var sender = new SctpDataSender("dummy", chunk => sent.Enqueue((chunk.TSN, chunk.SendCount)), mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender._burstPeriodMilliseconds = 1;
            sender._maxBurst = 100;
            sender._congestionWindow = 20 * mtu;
            // Congestion avoidance, so the SACKs below don't grow the window.
            sender._slowStartThreshold = 10 * mtu;
            sender.StartSending();

            // Gap report offsets are from the cumulative TSN ACK, the TSN before the lost one.
            SctpSackChunk SackMissingTheFirst(uint highestTsn)
            {
                var sack = new SctpSackChunk(initialTSN - 1, 1 << 20);
                sack.GapAckBlocks.Add(new SctpTsnGapBlock { Start = 2, End = (ushort)(highestTsn - initialTSN + 1) });
                return sack;
            }

            int SendCountOfTheFirst() => sent.Where(x => x.tsn == initialTSN).Max(x => x.sendCount);

            sender.SendData(0, 0, new byte[20 * mtu]);
            await WaitUntilAsync(() => sender.FlightBytes == 20 * mtu, TimeSpan.FromSeconds(5));

            // The first chunk is lost: the SACKs for the next three are its three miss indications.
            sender.GotSack(SackMissingTheFirst(initialTSN + 1));
            sender.GotSack(SackMissingTheFirst(initialTSN + 2));
            Assert.Equal(20u * mtu, sender._congestionWindow);
            sender.GotSack(SackMissingTheFirst(initialTSN + 3));

            Assert.Equal(10u * mtu, sender._congestionWindow);
            Assert.Equal(10u * mtu, sender._slowStartThreshold);
            await WaitUntilAsync(() => SendCountOfTheFirst() == 2, TimeSpan.FromSeconds(5));

            // SACKs for chunks sent before the retransmission don't count against it.
            for (uint tsn = initialTSN + 4; tsn <= initialTSN + 6; tsn++)
            {
                sender.GotSack(SackMissingTheFirst(tsn));
            }
            await Task.Delay(100);
            Assert.Equal(2, SendCountOfTheFirst());

            // As SACKs open the window new chunks go, sent after the retransmission.
            sender.SendData(0, 0, new byte[5 * mtu]);
            sender.GotSack(SackMissingTheFirst(initialTSN + 15));
            await WaitUntilAsync(() => sent.Any(x => x.tsn == initialTSN + 24), TimeSpan.FromSeconds(5));
            Assert.Equal(2, SendCountOfTheFirst());

            // Three of those arrive without the retransmission: it was lost, and goes again.
            for (uint tsn = initialTSN + 20; tsn <= initialTSN + 22; tsn++)
            {
                sender.GotSack(SackMissingTheFirst(tsn));
            }
            await WaitUntilAsync(() => SendCountOfTheFirst() == 3, TimeSpan.FromSeconds(5));
            sender.Close();

            // Still in the same Fast Recovery, so the window wasn't cut again.
            Assert.Equal(10u * mtu, sender._congestionWindow);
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
        /// The retransmission timer runs from when the earliest chunk in flight was sent (RFC9260 6.3.2), whatever wakes
        /// the send thread in between. It used to sleep a whole RTO from its latest pass, so with more data to send the
        /// timer could expire almost twice as late.
        /// </summary>
        [Theory]
        [InlineData(1)] // The congestion window is full, so the later data waits.
        [InlineData(100)] // The later data goes at once.
        public async Task LaterDataDoesNotDelayTheRetransmissionTimer(int windowChunks)
        {
            const ushort mtu = 100;
            const uint initialTSN = 1000;
            const int rtoMilliseconds = 1000;
            var sent = new ConcurrentQueue<(uint tsn, int sendCount, DateTime at)>();
            var sender = new SctpDataSender("dummy", chunk => sent.Enqueue((chunk.TSN, chunk.SendCount, DateTime.UtcNow)), mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = rtoMilliseconds;
            sender._rtoMinimumMilliseconds = rtoMilliseconds;
            sender._congestionWindow = (uint)(windowChunks * mtu);
            sender.StartSending();

            sender.SendData(0, 0, new byte[mtu]);
            await WaitUntilAsync(() => !sent.IsEmpty, TimeSpan.FromSeconds(5));
            await Task.Delay(rtoMilliseconds * 8 / 10);
            sender.SendData(0, 0, new byte[mtu]);

            await WaitUntilAsync(() => sent.Any(x => x.tsn == initialTSN && x.sendCount == 2), TimeSpan.FromSeconds(10));
            sender.Close();

            double waited = (sent.First(x => x.tsn == initialTSN && x.sendCount == 2).at - sent.First().at).TotalMilliseconds;
            Assert.InRange(waited, rtoMilliseconds - 5, rtoMilliseconds * 1.4);
        }

        /// <summary>
        /// The chunk that fills the congestion or receiver window asks for its SACK without delay, with the I bit
        /// (RFC9260 6.1), as nothing more can go until it arrives. The chunks before it don't.
        /// </summary>
        [Theory]
        [InlineData(3, 100)]
        [InlineData(100, 3)]
        public async Task TheChunkThatFillsAWindowAsksForAnImmediateSack(int congestionWindowChunks, int receiverWindowChunks)
        {
            const ushort mtu = 100;
            const uint initialTSN = 1000;
            var sent = new ConcurrentQueue<bool>();
            var sender = new SctpDataSender("dummy", chunk => sent.Enqueue((chunk.ChunkFlags & SctpDataChunk.IMMEDIATE_SACK_FLAG) != 0), mtu, initialTSN, (uint)(receiverWindowChunks * mtu));
            sender._rtoInitialMilliseconds = 60000;
            sender._rtoMinimumMilliseconds = 60000;
            sender._burstPeriodMilliseconds = 1;
            sender._maxBurst = 100;
            sender._congestionWindow = (uint)(congestionWindowChunks * mtu);
            sender.StartSending();

            sender.SendData(0, 0, new byte[5 * mtu]);
            await WaitUntilAsync(() => sent.Count == 3, TimeSpan.FromSeconds(5));
            Assert.Equal(new[] { false, false, true }, sent);

            // Both windows have room for what's left.
            sender.GotSack(new SctpSackChunk(initialTSN + 2, (uint)(receiverWindowChunks * mtu)));
            await WaitUntilAsync(() => sent.Count == 5, TimeSpan.FromSeconds(5));
            sender.Close();
            Assert.Equal(new[] { false, false, true, false, false }, sent);
        }

        /// <summary>
        /// After a timeout only one packet is in flight until data is acknowledged, so each asks for its SACK without
        /// delay. A peer can otherwise delay it for 200 ms (RFC9260 6.2).
        /// </summary>
        [Fact]
        public async Task ARetransmissionAfterATimeoutAsksForAnImmediateSack()
        {
            const ushort mtu = 100;
            const uint initialTSN = 1000;
            var sent = new ConcurrentQueue<(int sendCount, bool immediate)>();
            var sender = new SctpDataSender("dummy", chunk => sent.Enqueue((chunk.SendCount, (chunk.ChunkFlags & SctpDataChunk.IMMEDIATE_SACK_FLAG) != 0)), mtu, initialTSN, 1 << 20);
            sender._rtoInitialMilliseconds = 100;
            sender._rtoMinimumMilliseconds = 100;
            sender.StartSending();

            sender.SendData(0, 0, new byte[mtu / 2]);
            await WaitUntilAsync(() => sent.Count >= 2, TimeSpan.FromSeconds(5));
            sender.Close();

            Assert.Equal(new[] { (1, false), (2, true) }, sent.Take(2));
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
