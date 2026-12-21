//-----------------------------------------------------------------------------
// Filename: TransportWideCCFeedbackBuilderUnitTest.cs
//
// Description: Unit tests for building TWCC feedback from packet arrivals
// (draft-holmer-rmcat-transport-wide-cc-extensions-01): the reference time and
// deltas, lost, late and repeated packets, sequence number wrap, and splitting
// into several messages.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class TransportWideCCFeedbackBuilderUnitTest
    {
        private const uint SENDER_SSRC = 0x1111;
        private const uint MEDIA_SSRC = 0x2222;

        private const TWCCPacketStatusType N = TWCCPacketStatusType.NotReceived;
        private const TWCCPacketStatusType S = TWCCPacketStatusType.ReceivedSmallDelta;
        private const TWCCPacketStatusType L = TWCCPacketStatusType.ReceivedLargeDelta;

        private static TimeSpan Ms(double milliseconds) => TimeSpan.FromTicks((long)Math.Round(milliseconds * TimeSpan.TicksPerMillisecond));

        /// <summary>
        /// The reference time is the first arrival in 64 ms units, rounded down, and its delta is from there. Each
        /// delta after is from the arrival time as the deltas before put it, so their rounding doesn't add up.
        /// </summary>
        [Fact]
        public void ReportsArrivalsFromTheReferenceTime()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            for (int i = 0; i < 5; i++)
            {
                Assert.True(builder.Record((ushort)i, MEDIA_SSRC, Ms(1000.3 + i)));
            }

            var feedback = Assert.Single(builder.Build(SENDER_SSRC));

            Assert.Equal(SENDER_SSRC, feedback.SenderSSRC);
            Assert.Equal(MEDIA_SSRC, feedback.MediaSSRC);
            Assert.Equal(0, feedback.BaseSequenceNumber);
            Assert.Equal(15u, feedback.ReferenceTime);        // 960 ms.
            Assert.Equal(new int?[] { 40250, 1000, 1000, 1000, 1000 }, feedback.PacketStatuses.Select(x => x.Delta));
            Assert.All(feedback.PacketStatuses, x => Assert.Equal(S, x.Status));

            Assert.Empty(builder.Build(SENDER_SSRC));
        }

        /// <summary>
        /// A missing packet is reported lost. One that arrives late, while the packets reported after it are still
        /// kept, is reported along with them in the next message; the message after that starts after them.
        /// </summary>
        [Fact]
        public void ReportsLossAndThenALatePacket()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            builder.Record(10, MEDIA_SSRC, Ms(100));
            builder.Record(11, MEDIA_SSRC, Ms(101));
            builder.Record(13, MEDIA_SSRC, Ms(103));

            var first = Assert.Single(builder.Build(SENDER_SSRC));
            Assert.Equal(10, first.BaseSequenceNumber);
            Assert.Equal(new[] { S, S, N, S }, first.PacketStatuses.Select(x => x.Status));

            Assert.True(builder.Record(12, MEDIA_SSRC, Ms(110)));
            var second = Assert.Single(builder.Build(SENDER_SSRC));
            Assert.Equal(12, second.BaseSequenceNumber);
            Assert.Equal(new ushort[] { 12, 13 }, second.PacketStatuses.Select(x => x.SequenceNumber));
            Assert.Equal(new[] { S, L }, second.PacketStatuses.Select(x => x.Status));
            Assert.Equal(-7000, second.PacketStatuses[1].Delta);
            Assert.Equal((byte)(first.FeedbackPacketCount + 1), second.FeedbackPacketCount);

            builder.Record(14, MEDIA_SSRC, Ms(111));
            Assert.Equal(14, Assert.Single(builder.Build(SENDER_SSRC)).BaseSequenceNumber);
        }

        /// <summary>
        /// A packet received again, such as one sent again, keeps its first arrival.
        /// </summary>
        [Fact]
        public void RepeatedPacketKeepsItsFirstArrival()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            Assert.True(builder.Record(1, MEDIA_SSRC, Ms(64)));
            Assert.False(builder.Record(1, MEDIA_SSRC, Ms(80)));

            Assert.Equal(0, Assert.Single(builder.Build(SENDER_SSRC)).PacketStatuses.Single().Delta);

            Assert.False(builder.Record(1, MEDIA_SSRC, Ms(90)));
            Assert.Empty(builder.Build(SENDER_SSRC));
        }

        /// <summary>
        /// A packet so late that the ones after it are no longer kept isn't reported.
        /// </summary>
        [Fact]
        public void PacketTooLateIsNotReported()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            for (int i = 0; i < 10; i++)
            {
                builder.Record((ushort)(i == 5 ? 100 : i), MEDIA_SSRC, Ms(i));
            }
            builder.Build(SENDER_SSRC);

            builder.Record(101, MEDIA_SSRC, Ms(1000));

            Assert.False(builder.Record(5, MEDIA_SSRC, Ms(1001)));
            var feedback = Assert.Single(builder.Build(SENDER_SSRC));
            Assert.Equal(101, feedback.BaseSequenceNumber);
        }

        [Fact]
        public void SequenceNumbersWrap()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            foreach (ushort seq in new ushort[] { 65534, 65535, 1 })
            {
                builder.Record(seq, MEDIA_SSRC, Ms(seq == 1 ? 3 : 1));
            }

            var feedback = Assert.Single(builder.Build(SENDER_SSRC));

            Assert.Equal(65534, feedback.BaseSequenceNumber);
            Assert.Equal(new ushort[] { 65534, 65535, 0, 1 }, feedback.PacketStatuses.Select(x => x.SequenceNumber));
            Assert.Equal(new[] { S, S, N, S }, feedback.PacketStatuses.Select(x => x.Status));
        }

        /// <summary>
        /// More received packets than one message reports go in another, which starts where the first ended.
        /// </summary>
        [Fact]
        public void ManyPacketsAreSplitAcrossMessages()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            int count = TransportWideCCFeedbackBuilder.MAX_RECEIVED_PER_FEEDBACK + 1;
            for (int i = 0; i < count; i++)
            {
                builder.Record((ushort)i, MEDIA_SSRC, Ms(i * 0.5));
            }

            var messages = builder.Build(SENDER_SSRC);

            Assert.Equal(2, messages.Count);
            Assert.Equal(TransportWideCCFeedbackBuilder.MAX_RECEIVED_PER_FEEDBACK, messages[0].PacketStatuses.Count);
            Assert.Equal(TransportWideCCFeedbackBuilder.MAX_RECEIVED_PER_FEEDBACK, messages[1].BaseSequenceNumber);
            Assert.Single(messages[1].PacketStatuses);
            Assert.Equal((byte)(messages[0].FeedbackPacketCount + 1), messages[1].FeedbackPacketCount);
            Assert.All(messages, x => Assert.Equal(0, x.GetBytes().Length % 4));
        }

        /// <summary>
        /// A long run of lost packets ends a message, and the next starts at the packet after them rather than
        /// reporting them all.
        /// </summary>
        [Fact]
        public void LongLossStartsAnotherMessage()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            builder.Record(0, MEDIA_SSRC, Ms(0));
            builder.Record(1500, MEDIA_SSRC, Ms(10));

            var messages = builder.Build(SENDER_SSRC);

            Assert.Equal(2, messages.Count);
            Assert.Equal(new ushort[] { 0 }, messages[0].PacketStatuses.Select(x => x.SequenceNumber));
            Assert.Equal(new ushort[] { 1500 }, messages[1].PacketStatuses.Select(x => x.SequenceNumber));
        }

        /// <summary>
        /// A gap between arrivals too long for a two byte delta starts another message, with its own reference time.
        /// </summary>
        [Fact]
        public void LongPauseStartsAnotherMessage()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            builder.Record(0, MEDIA_SSRC, Ms(0));
            builder.Record(1, MEDIA_SSRC, Ms(9000));

            var messages = builder.Build(SENDER_SSRC);

            Assert.Equal(2, messages.Count);
            Assert.Equal(0u, messages[0].ReferenceTime);
            Assert.Equal(1, messages[1].BaseSequenceNumber);
            Assert.Equal(140u, messages[1].ReferenceTime);    // 8960 ms.
            Assert.Equal(40000, messages[1].PacketStatuses.Single().Delta);
        }

        /// <summary>
        /// A message's reference time is the lowest 24 bits of the arrival in 64 ms units.
        /// </summary>
        [Fact]
        public void ReferenceTimeWrapsAt24Bits()
        {
            var builder = new TransportWideCCFeedbackBuilder();
            builder.Record(0, MEDIA_SSRC, TimeSpan.FromMilliseconds(64.0 * (0x1000000 + 3)));

            Assert.Equal(3u, Assert.Single(builder.Build(SENDER_SSRC)).ReferenceTime);
        }
    }
}
