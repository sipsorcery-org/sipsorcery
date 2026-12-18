//-----------------------------------------------------------------------------
// Filename: SctpPartialReliabilityUnitTest.cs
//
// Description: Unit tests for the SCTP partial reliability extension (PR-SCTP),
// RFC3758 and RFC7496.
//
// Author(s):
// George Hazboun (georgehazboun925@gmail.com)
//
// History:
// 30 Nov 2026  George Hazboun  Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    public class SctpPartialReliabilityUnitTest
    {
        private const ushort MTU = 1400;
        private const uint PPID = (uint)DataChannelPayloadProtocols.WebRTC_Binary;
        private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(10);

        private readonly ILogger logger;

        public SctpPartialReliabilityUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public void NegotiatedWhenBothPeersAdvertise()
        {
            var (a, b, _, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU);

            Assert.True(a.SupportsPartialReliability);
            Assert.True(b.SupportsPartialReliability);
        }

        [Fact]
        public void OnlyUsableTowardsAPeerThatAdvertises()
        {
            var (a, b, _, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU, bAdvertisesForwardTsn: false);

            Assert.False(a.SupportsPartialReliability);
            Assert.True(b.SupportsPartialReliability);
        }

        /// <summary>
        /// The packet loss measurement case: unordered, never retransmitted (RFC8831 6.1).
        /// </summary>
        [Fact]
        public async Task LostUnorderedMessageWithZeroRetransmitsIsSentOnceAndSkipped()
        {
            var (a, b, aTransport, bTransport) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU);
            const byte lostID = 3;
            aTransport.DropOutgoing = pkt => DataChunks(pkt).Any(c => c.UserData[0] == lostID);
            var received = new ConcurrentQueue<byte>();
            b.OnData += frame => received.Enqueue(frame.UserData[0]);

            for (byte id = 1; id <= 10; id++)
            {
                a.SendData(0, PPID, new[] { id }, 0, 1, true, new SctpPartialReliability.LimitedRetransmissions(0));
            }

            await WaitUntilAsync(() => received.Count == 9);
            uint lostTSN = SentDataChunks(aTransport).Single(c => c.UserData[0] == lostID).TSN;
            await WaitUntilAsync(() => PeerHasAcknowledged(bTransport, lostTSN));

            Assert.DoesNotContain(lostID, received);
            Assert.Single(SentDataChunks(aTransport), c => c.UserData[0] == lostID);
            var forwardTsn = SentForwardTsns(aTransport).First(f => SctpDataReceiver.IsNewerOrEqual(lostTSN, f.NewCumulativeTSN));
            Assert.Empty(forwardTsn.StreamSequences);
        }

        [Fact]
        public async Task OrderedMessagesHeldBehindALostMessageAreReleasedInOrder()
        {
            var (a, b, aTransport, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU);
            const byte lostID = 3;
            aTransport.DropOutgoing = pkt => DataChunks(pkt).Any(c => c.UserData[0] == lostID);
            var received = new ConcurrentQueue<byte>();
            b.OnData += frame => received.Enqueue(frame.UserData[0]);

            for (byte id = 1; id <= 6; id++)
            {
                a.SendData(0, PPID, new[] { id }, 0, 1, false, new SctpPartialReliability.LimitedRetransmissions(0));
            }

            await WaitUntilAsync(() => received.Count == 5);

            Assert.Equal(new byte[] { 1, 2, 4, 5, 6 }, received.ToArray());
            var lost = SentDataChunks(aTransport).Single(c => c.UserData[0] == lostID);
            Assert.Contains(SentForwardTsns(aTransport),
                f => f.StreamSequences.Any(s => s.StreamID == 0 && s.StreamSeqNum == lost.StreamSeqNum));
        }

        /// <summary>
        /// With nothing sent after it there are no gap reports, so the retransmission timer
        /// has to abandon the message and send the FORWARD TSN (RFC3758 3.5 A5).
        /// </summary>
        [Fact]
        public async Task LastMessageLostIsAbandonedOnRetransmissionTimeout()
        {
            var (a, b, aTransport, bTransport) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU);
            const byte lostID = 3;
            aTransport.DropOutgoing = pkt => DataChunks(pkt).Any(c => c.UserData[0] == lostID);
            var received = new ConcurrentQueue<byte>();
            b.OnData += frame => received.Enqueue(frame.UserData[0]);

            for (byte id = 1; id <= lostID; id++)
            {
                a.SendData(0, PPID, new[] { id }, 0, 1, true, new SctpPartialReliability.LimitedRetransmissions(0));
            }

            await WaitUntilAsync(() => SentDataChunks(aTransport).Any(c => c.UserData[0] == lostID));
            uint lostTSN = SentDataChunks(aTransport).Single(c => c.UserData[0] == lostID).TSN;
            await WaitUntilAsync(() => PeerHasAcknowledged(bTransport, lostTSN));

            Assert.Equal(new byte[] { 1, 2 }, received.ToArray());
            Assert.Single(SentDataChunks(aTransport), c => c.UserData[0] == lostID);
        }

        [Fact]
        public async Task TimedMessageIsRetransmittedUntilItsLifetimeExpires()
        {
            var (a, b, aTransport, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU);
            const byte lostID = 2;
            aTransport.DropOutgoing = pkt => DataChunks(pkt).Any(c => c.UserData[0] == lostID);
            var received = new ConcurrentQueue<byte>();
            b.OnData += frame => received.Enqueue(frame.UserData[0]);

            for (byte id = 1; id <= 5; id++)
            {
                a.SendData(0, PPID, new[] { id }, 0, 1, false, new SctpPartialReliability.Timed(300));
            }

            await WaitUntilAsync(() => received.Count == 4);

            Assert.Equal(new byte[] { 1, 3, 4, 5 }, received.ToArray());
            // Fast retransmit fires well inside the lifetime, so the message was retried before being abandoned.
            Assert.True(SentDataChunks(aTransport).Count(c => c.UserData[0] == lostID) > 1);
            Assert.NotEmpty(SentForwardTsns(aTransport));
        }

        /// <summary>
        /// Abandoning one fragment abandons the whole message (RFC3758 3.5 A3) and the receiver
        /// discards the partly reassembled message rather than delivering it.
        /// </summary>
        [Fact]
        public async Task LostFragmentAbandonsTheWholeMessage()
        {
            // A 4 byte MTU fragments each 12 byte message into a beginning, middle and end chunk.
            var (a, b, aTransport, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, 4);
            const byte lostID = 2;
            aTransport.DropOutgoing = pkt => DataChunks(pkt).Any(c => c.UserData[0] == lostID && !c.Begining && !c.Ending);
            var received = new ConcurrentQueue<byte[]>();
            b.OnData += frame => received.Enqueue(frame.UserData);

            for (byte id = 1; id <= 4; id++)
            {
                a.SendData(0, PPID, Enumerable.Repeat(id, 12).ToArray(), 0, 12, false, new SctpPartialReliability.LimitedRetransmissions(0));
            }

            await WaitUntilAsync(() => received.Count == 3);

            Assert.Equal(new byte[] { 1, 3, 4 }, received.Select(x => x[0]).ToArray());
            Assert.All(received, frame => Assert.Equal(12, frame.Length));
        }

        /// <summary>
        /// A timed message that expires after its sent fragments are all acknowledged has nothing
        /// outstanding to abandon, so an unsent fragment takes a TSN for the FORWARD TSN to cover.
        /// Otherwise the peer holds the partial message and every later message on the stream.
        /// </summary>
        [Fact]
        public async Task TimedMessageExpiringAfterItsSentFragmentsAreAckedIsStillForwarded()
        {
            const ushort mtu = 4;
            const uint initialTSN = 100;
            var toPeer = new ConcurrentQueue<SctpChunk>();
            // A 4 byte MTU gives a 16 byte congestion window, so only the first 4 fragments go out.
            var sender = new SctpDataSender("dummy", toPeer.Enqueue, mtu, initialTSN, 100_000, toPeer.Enqueue);
            sender.SetPeerSupportsForwardTsn(true);
            var receiver = new SctpDataReceiver(100_000, mtu, initialTSN);
            var delivered = new List<SctpDataFrame>();

            void DeliverToPeer()
            {
                while (toPeer.TryDequeue(out var chunk))
                {
                    delivered.AddRange(chunk is SctpDataChunk data
                        ? receiver.OnDataChunk(data)
                        : receiver.OnForwardTsnChunk((SctpForwardCumulativeTSNChunk)chunk));
                }
            }

            sender.SendData(0, PPID, Enumerable.Repeat((byte)1, 40).ToArray(), 0, 40, false, new SctpPartialReliability.Timed(300));
            sender.StartSending();
            await WaitUntilAsync(() => toPeer.Count == 4);
            DeliverToPeer();

            await Task.Delay(500);
            sender.SendData(0, PPID, new byte[] { 2 }, 0, 1, false, SctpPartialReliability.Reliable);
            sender.GotSack(receiver.GetSackChunk());

            await WaitUntilAsync(() => toPeer.OfType<SctpForwardCumulativeTSNChunk>().Any() && toPeer.OfType<SctpDataChunk>().Any());
            DeliverToPeer();

            var frame = Assert.Single(delivered);
            Assert.Equal(new byte[] { 2 }, frame.UserData);
            sender.Close();
        }

        /// <summary>
        /// Without FORWARD TSN support a TSN can't be skipped, so delivery stays reliable (RFC3758 3.3).
        /// </summary>
        [Fact]
        public async Task MessagesStayReliableWhenThePeerDoesNotSupportForwardTsn()
        {
            var (a, b, aTransport, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU, bAdvertisesForwardTsn: false);
            const byte lostID = 2;
            int drops = 0;
            aTransport.DropOutgoing = pkt => DataChunks(pkt).Any(c => c.UserData[0] == lostID) && drops++ == 0;
            var received = new ConcurrentQueue<byte>();
            b.OnData += frame => received.Enqueue(frame.UserData[0]);

            for (byte id = 1; id <= 5; id++)
            {
                a.SendData(0, PPID, new[] { id }, 0, 1, true, new SctpPartialReliability.LimitedRetransmissions(0));
            }

            await WaitUntilAsync(() => received.Count == 5);

            Assert.Contains(lostID, received);
            Assert.Empty(SentForwardTsns(aTransport));
        }

        /// <summary>
        /// Messages held behind a gap must still be acknowledged, otherwise the sender abandons
        /// them although they arrived.
        /// </summary>
        [Fact]
        public async Task OrderedZeroRetransmitLosesOnlyTheDroppedMessage()
        {
            var (a, b, aTransport, _) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU);
            const byte lostID = 2;
            const int count = 40;
            int dataSeen = 0;
            aTransport.DropOutgoing = pkt =>
            {
                var data = DataChunks(pkt).ToList();
                dataSeen += data.Count;
                // Also drop FORWARD TSNs until more than 25 messages are held behind the lost one.
                return data.Any(c => c.UserData[0] == lostID) ||
                    (pkt.Chunks.OfType<SctpForwardCumulativeTSNChunk>().Any() && dataSeen < 35);
            };
            var received = new ConcurrentQueue<byte>();
            b.OnData += frame => received.Enqueue(frame.UserData[0]);

            for (byte id = 1; id <= count; id++)
            {
                a.SendData(0, PPID, new[] { id }, 0, 1, false, new SctpPartialReliability.LimitedRetransmissions(0));
            }

            await WaitUntilAsync(() => received.Count == count - 1);

            Assert.Equal(Enumerable.Range(1, count).Select(x => (byte)x).Where(x => x != lostID), received);
        }

        /// <summary>
        /// A retransmission timeout abandons every expired chunk at once, so a lost tail is
        /// skipped with one FORWARD TSN rather than a few chunks per backed off timeout.
        /// </summary>
        [Fact]
        public async Task LostTailIsAbandonedWithOneForwardTsn()
        {
            var (a, _, aTransport, bTransport) = AssociationTestHelper.GetConnectedAssociationsWithTransports(logger, MTU);
            aTransport.DropOutgoing = pkt => DataChunks(pkt).Any(c => c.UserData[0] > 10);

            for (byte id = 1; id <= 20; id++)
            {
                a.SendData(0, PPID, new[] { id }, 0, 1, true, new SctpPartialReliability.LimitedRetransmissions(0));
            }

            await WaitUntilAsync(() => SentDataChunks(aTransport).Any(c => c.UserData[0] == 20));
            uint lastTSN = SentDataChunks(aTransport).Single(c => c.UserData[0] == 20).TSN;
            await WaitUntilAsync(() => PeerHasAcknowledged(bTransport, lastTSN));

            Assert.Equal(lastTSN, SentForwardTsns(aTransport).First().NewCumulativeTSN);
        }

        [Fact]
        public void HeldOutOfOrderDataShrinksTheAdvertisedWindow()
        {
            var receiver = new SctpDataReceiver(1000, 100, 0);
            receiver.OnDataChunk(Ordered(0, 0, 100));

            Assert.Empty(receiver.OnDataChunk(Ordered(2, 2, 300)));

            Assert.Equal(700U, receiver.GetSackChunk().ARwnd);
        }

        [Fact]
        public void OutOfOrderDataBeyondTheReceiveWindowIsNotAcknowledged()
        {
            var receiver = new SctpDataReceiver(1000, 100, 0);
            receiver.OnDataChunk(Ordered(0, 0, 100));
            receiver.OnDataChunk(Ordered(2, 2, 600));

            receiver.OnDataChunk(Ordered(3, 3, 600));

            var sack = receiver.GetSackChunk();
            Assert.Equal(400U, sack.ARwnd);
            Assert.Equal(2, sack.GapAckBlocks.Single().End);
        }

        [Fact]
        public void ForwardTsnMovesCumulativeTsnPastTheSkippedAndAlreadyReceivedTSNs()
        {
            var receiver = new SctpDataReceiver(0, 0, 10);
            receiver.OnDataChunk(Unordered(10));
            receiver.OnDataChunk(Unordered(12));
            receiver.OnDataChunk(Unordered(13));

            receiver.OnForwardTsnChunk(ForwardTsn(11));

            Assert.Equal(13U, receiver.CumulativeAckTSN);
            Assert.Empty(receiver.GetSackChunk().GapAckBlocks);
        }

        [Fact]
        public void OutOfDateForwardTsnIsIgnored()
        {
            var receiver = new SctpDataReceiver(0, 0, 10);
            receiver.OnDataChunk(Unordered(10));
            receiver.OnDataChunk(Unordered(11));

            receiver.OnForwardTsnChunk(ForwardTsn(10));

            Assert.Equal(11U, receiver.CumulativeAckTSN);
        }

        /// <summary>
        /// A FORWARD TSN further ahead than the receive window allows, at one byte per TSN, is
        /// ignored, so it can't make the peer's real DATA chunks look old.
        /// </summary>
        [Theory]
        [InlineData(1000U, 1010U)]
        [InlineData(1001U, 10U)]
        public void ForwardTsnBeyondTheReceiveWindowIsIgnored(uint distance, uint expectedCumulativeTSN)
        {
            // A 1000 byte window allows a FORWARD TSN up to 1000 TSNs ahead.
            var receiver = new SctpDataReceiver(1000, 100, 10);
            receiver.OnDataChunk(Unordered(10));

            receiver.OnForwardTsnChunk(ForwardTsn(10 + distance));

            Assert.Equal(expectedCumulativeTSN, receiver.CumulativeAckTSN);
        }

        [Fact]
        public void DataStillFlowsAfterAForwardTsnBeyondTheReceiveWindow()
        {
            var receiver = new SctpDataReceiver(1000, 100, 10);
            receiver.OnDataChunk(Unordered(10));

            receiver.OnForwardTsnChunk(ForwardTsn(0x7FFFFFFFU));

            Assert.Single(receiver.OnDataChunk(Unordered(11)));
            Assert.Equal(11U, receiver.CumulativeAckTSN);
        }

        /// <summary>
        /// DATA chunks more than the TSN window ahead are dropped, so a sender of small partially
        /// reliable messages can abandon a longer run of TSNs than that window. The FORWARD TSN
        /// that skips them must be accepted, otherwise every later DATA chunk is beyond the window
        /// too and nothing more is received on the association.
        /// </summary>
        [Fact]
        public void ForwardTsnSkippingMoreTsnsThanTheDataWindowIsAccepted()
        {
            // The default 262144 byte window and 1300 byte MTU accept DATA up to 201 TSNs ahead.
            var receiver = new SctpDataReceiver(0, 0, 10);
            receiver.OnDataChunk(Unordered(10));
            Assert.Empty(receiver.OnDataChunk(Unordered(310)));

            receiver.OnForwardTsnChunk(ForwardTsn(310));

            Assert.Equal(310U, receiver.CumulativeAckTSN);
            Assert.Single(receiver.OnDataChunk(Unordered(311)));
            Assert.Equal(311U, receiver.CumulativeAckTSN);
        }

        [Fact]
        public void ForwardTsnCanSkipTheInitialTSN()
        {
            var receiver = new SctpDataReceiver(0, 0, 100);

            receiver.OnForwardTsnChunk(ForwardTsn(100));
            Assert.Equal(100U, receiver.CumulativeAckTSN);

            receiver.OnDataChunk(Unordered(101));
            Assert.Equal(101U, receiver.CumulativeAckTSN);
        }

        [Fact]
        public void ForwardTsnCanSkipAcrossTheTsnMidpoint()
        {
            var receiver = new SctpDataReceiver(0, 0, 0x7FFFFFFEU);
            receiver.OnDataChunk(Unordered(0x7FFFFFFEU));

            receiver.OnForwardTsnChunk(ForwardTsn(0x80000000U));

            Assert.Equal(0x80000000U, receiver.CumulativeAckTSN);
        }

        [Fact]
        public void ForwardTsnReleasesOrderedFramesHeldBehindTheSkippedSequenceNumber()
        {
            var receiver = new SctpDataReceiver(0, 0, 0);
            Assert.Single(receiver.OnDataChunk(Ordered(0, 0)));
            Assert.Empty(receiver.OnDataChunk(Ordered(2, 2)));
            Assert.Empty(receiver.OnDataChunk(Ordered(3, 3)));

            Assert.Equal(2, receiver.HeldCount);

            var released = receiver.OnForwardTsnChunk(ForwardTsn(1, new SctpForwardTsnStreamSequence(0, 1)));

            Assert.Equal(new ushort[] { 2, 3 }, released.Select(x => x.StreamSeqNum).ToArray());
            Assert.Equal(0, receiver.HeldCount);
            Assert.Equal(0, receiver.HeldBytes);
            Assert.Single(receiver.OnDataChunk(Ordered(4, 4)));
        }

        /// <summary>
        /// If the first message on a stream (such as a DCEP OPEN) is lost, a later message that
        /// arrives first must wait for it rather than be delivered ahead of it.
        /// </summary>
        [Fact]
        public void LaterMessageArrivingBeforeTheFirstOnAStreamWaitsForIt()
        {
            var receiver = new SctpDataReceiver(0, 0, 0);

            Assert.Empty(receiver.OnDataChunk(Ordered(1, 1)));
            var released = receiver.OnDataChunk(Ordered(0, 0));

            Assert.Equal(new ushort[] { 0, 1 }, released.Select(x => x.StreamSeqNum).ToArray());
        }

        [Fact]
        public void ForwardTsnSkippingTheFirstMessageOnAStreamReleasesTheNext()
        {
            var receiver = new SctpDataReceiver(0, 0, 0);
            Assert.Empty(receiver.OnDataChunk(Ordered(1, 1)));

            var released = receiver.OnForwardTsnChunk(ForwardTsn(0, new SctpForwardTsnStreamSequence(0, 0)));

            Assert.Equal(new ushort[] { 1 }, released.Select(x => x.StreamSeqNum).ToArray());
        }

        [Fact]
        public void ForwardTsnChunkRoundTrips()
        {
            var packet = new SctpPacket(5000, 5000, 1);
            packet.AddChunk(ForwardTsn(7213,
                new SctpForwardTsnStreamSequence(123, 456),
                new SctpForwardTsnStreamSequence(543, 729)));
            var buffer = packet.GetBytes();

            var parsed = SctpPacket.Parse(buffer, 0, buffer.Length).Chunks.Single() as SctpForwardCumulativeTSNChunk;

            Assert.NotNull(parsed);
            Assert.Equal(7213U, parsed.NewCumulativeTSN);
            Assert.Equal(new[] { (123, 456), (543, 729) },
                parsed.StreamSequences.Select(x => ((int)x.StreamID, (int)x.StreamSeqNum)).ToArray());
        }

        [Fact]
        public void ForwardTsnChunkWithAPartialStreamEntryIsRejected()
        {
            byte[] buffer = { 192, 0, 0, 10, 0, 0, 0, 1, 0, 5, 0, 0 };

            Assert.Throws<ApplicationException>(() => SctpForwardCumulativeTSNChunk.ParseChunk(buffer, 0));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ForwardTsnSupportedParameterRoundTrips(bool supported)
        {
            var init = new SctpInitChunk(SctpChunkType.INIT, 1, 2, 3, 4, 5) { ForwardTSNSupported = supported };
            var buffer = new byte[init.GetChunkLength(true)];
            init.WriteTo(buffer, 0);

            var parsed = SctpInitChunk.ParseChunk(buffer, 0);

            Assert.Equal(supported, parsed.ForwardTSNSupported);
            Assert.Empty(parsed.UnrecognizedPeerParameters);
        }

        [Fact]
        public void ForwardTsnListedInSupportedExtensionsCountsAsSupported()
        {
            // INIT with no parameters other than Supported Extensions (0x8008) listing FORWARD TSN (192).
            byte[] buffer =
            {
                0x01, 0x00, 0x00, 0x19,
                0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x03, 0x00, 0x04, 0x00, 0x05, 0x00, 0x00, 0x00, 0x02,
                0x80, 0x08, 0x00, 0x05, 0xC0, 0x00, 0x00, 0x00
            };

            Assert.True(SctpInitChunk.ParseChunk(buffer, 0).ForwardTSNSupported);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void CookieCarriesThePeersForwardTsnSupport(bool supported)
        {
            var cookie = new SctpTransportCookie { CreatedAt = DateTime.UtcNow, PeerSupportsForwardTsn = supported };

            Assert.True(SctpTransportCookie.TryParse(cookie.GetBytes(), out var parsed));
            Assert.Equal(supported, parsed.PeerSupportsForwardTsn);
        }

        private static SctpDataChunk Unordered(uint tsn) =>
            new SctpDataChunk(true, true, true, tsn, 0, 0, PPID, new byte[] { 0x00 });

        private static SctpDataChunk Ordered(uint tsn, ushort seqNum) =>
            new SctpDataChunk(false, true, true, tsn, 0, seqNum, PPID, new byte[] { (byte)seqNum });

        private static SctpDataChunk Ordered(uint tsn, ushort seqNum, int length) =>
            new SctpDataChunk(false, true, true, tsn, 0, seqNum, PPID, new byte[length]);

        private static SctpForwardCumulativeTSNChunk ForwardTsn(uint newCumulativeTSN, params SctpForwardTsnStreamSequence[] streams) =>
            new SctpForwardCumulativeTSNChunk(newCumulativeTSN, streams);

        private static IEnumerable<SctpDataChunk> DataChunks(SctpPacket pkt) => pkt.Chunks.OfType<SctpDataChunk>();

        private static List<SctpDataChunk> SentDataChunks(MockB2BSctpTransport transport) =>
            transport.SentPackets.SelectMany(DataChunks).ToList();

        private static List<SctpForwardCumulativeTSNChunk> SentForwardTsns(MockB2BSctpTransport transport) =>
            transport.SentPackets.SelectMany(p => p.Chunks.OfType<SctpForwardCumulativeTSNChunk>()).ToList();

        private static bool PeerHasAcknowledged(MockB2BSctpTransport peerTransport, uint tsn) =>
            peerTransport.SentPackets
                .SelectMany(p => p.Chunks.OfType<SctpSackChunk>())
                .Any(s => SctpDataReceiver.IsNewerOrEqual(tsn, s.CumulativeTsnAck));

        private static async Task WaitUntilAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow + WaitTimeout;

            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    Assert.Fail($"Condition not met within {WaitTimeout.TotalSeconds} seconds.");
                }

                await Task.Delay(10);
            }
        }
    }
}
