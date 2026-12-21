//-----------------------------------------------------------------------------
// Filename: RTCPTWCCFeedbackUnitTest.cs
//
// Description: Unit tests for reading and writing transport-wide congestion
// control feedback (draft-holmer-rmcat-transport-wide-cc-extensions-01 section
// 3.1): run length and status vector chunks, small and large receive deltas,
// padding, and a compound packet with feedback that can't be read.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPTWCCFeedbackUnitTest
    {
        private const TWCCPacketStatusType N = TWCCPacketStatusType.NotReceived;
        private const TWCCPacketStatusType S = TWCCPacketStatusType.ReceivedSmallDelta;
        private const TWCCPacketStatusType L = TWCCPacketStatusType.ReceivedLargeDelta;

        /// <summary>
        /// Twenty packets from sequence number 100, built by hand from the draft: a run length chunk of three small
        /// deltas, a status vector of fourteen 1-bit symbols and one of seven 2-bit symbols (three used).
        /// </summary>
        private static readonly byte[] HandBuilt =
        {
            0x8F, 0xCD, 0x00, 0x08,         // V=2, FMT=15, PT=205, length 8 (36 bytes).
            0x11, 0x11, 0x11, 0x11,         // Sender SSRC.
            0x22, 0x22, 0x22, 0x22,         // Media source SSRC.
            0x00, 0x64, 0x00, 0x14,         // Base sequence number 100, 20 statuses.
            0x00, 0x01, 0x02, 0x05,         // Reference time 258 (x 64 ms), feedback packet count 5.
            0x20, 0x03,                     // |0|01|3|: 100 to 102 received, small deltas.
            0xAC, 0x01,                     // |1|0|10110000000001|: 103, 105, 106 and 116 received.
            0xE1, 0x00,                     // |1|1|10 00 01 ...|: 117 large delta, 118 lost, 119 small delta.
            0x00, 0x04, 0xFF,               // 100 to 102: 0, 1 and 63.75 ms.
            0x01, 0x02, 0x03, 0x80,         // 103, 105, 106, 116: 0.25, 0.5, 0.75 and 32 ms.
            0xFF, 0xFC,                     // 117: -1 ms.
            0x10,                           // 119: 4 ms.
        };

        private static readonly TWCCPacketStatusType[] HandBuiltStatuses =
            { S, S, S, S, N, S, S, N, N, N, N, N, N, N, N, N, S, L, N, S };

        private static readonly int[] HandBuiltDeltas = { 0, 1000, 63750, 250, 500, 750, 32000, -1000, 4000 };

        [Fact]
        public void ReadsEachKindOfChunkAndDelta()
        {
            var feedback = new RTCPTWCCFeedback(HandBuilt);

            Assert.Equal(0x11111111u, feedback.SenderSSRC);
            Assert.Equal(0x22222222u, feedback.MediaSSRC);
            Assert.Equal(100, feedback.BaseSequenceNumber);
            Assert.Equal(20, feedback.PacketStatusCount);
            Assert.Equal(258u, feedback.ReferenceTime);
            Assert.Equal(5, feedback.FeedbackPacketCount);
            Assert.Equal(Enumerable.Range(100, 20).Select(x => (ushort)x), feedback.PacketStatuses.Select(x => x.SequenceNumber));
            Assert.Equal(HandBuiltStatuses, feedback.PacketStatuses.Select(x => x.Status));
            Assert.Equal(HandBuiltDeltas, feedback.PacketStatuses.Where(x => x.Delta.HasValue).Select(x => x.Delta.Value));
            Assert.All(feedback.PacketStatuses.Where(x => x.Status == N), x => Assert.Null(x.Delta));
        }

        /// <summary>
        /// The same statuses written: the first fourteen fit a 1-bit status vector, the last six need a 2-bit one
        /// for the large delta. That's 34 bytes, padded to 36 with the padding bit set and the padding's length last.
        /// </summary>
        [Fact]
        public void WritesStatusVectorsAndPadding()
        {
            var feedback = new RTCPTWCCFeedback(0x11111111, 0x22222222, 100, 258, 5, Statuses(100, HandBuiltStatuses, HandBuiltDeltas));

            var bytes = feedback.GetBytes();

            var expected = new byte[]
            {
                0xAF, 0xCD, 0x00, 0x08,     // The padding bit set.
                0x11, 0x11, 0x11, 0x11,
                0x22, 0x22, 0x22, 0x22,
                0x00, 0x64, 0x00, 0x14,
                0x00, 0x01, 0x02, 0x05,
                0xBD, 0x80,                 // |1|0|11110110000000|: 100 to 113.
                0xC1, 0x84,                 // |1|1|00 00 01 10 00 01 00|: 114 to 119.
                0x00, 0x04, 0xFF, 0x01, 0x02, 0x03, 0x80, 0xFF, 0xFC, 0x10,
                0x00, 0x02,                 // Padding, its last byte its length.
            };
            Assert.Equal(expected, bytes);

            var read = new RTCPTWCCFeedback(bytes);
            Assert.Equal(HandBuiltStatuses, read.PacketStatuses.Select(x => x.Status));
            Assert.Equal(HandBuiltDeltas, read.PacketStatuses.Where(x => x.Delta.HasValue).Select(x => x.Delta.Value));
        }

        /// <summary>
        /// Long runs of the same status go in run length chunks.
        /// </summary>
        [Fact]
        public void WritesRunLengthChunks()
        {
            var statuses = Enumerable.Repeat(S, 100).Concat(Enumerable.Repeat(N, 20)).Concat(new[] { S }).ToArray();
            var deltas = Enumerable.Repeat(250, 101).ToArray();
            var feedback = new RTCPTWCCFeedback(1, 2, 65530, 0, 0, Statuses(65530, statuses, deltas));

            var bytes = feedback.GetBytes();

            Assert.Equal(new byte[] { 0x20, 0x64, 0x00, 0x14, 0x20, 0x01 }, bytes.Skip(RTCPTWCCFeedback.FIXED_LENGTH).Take(6));
            Assert.Equal(0, bytes.Length % 4);

            var read = new RTCPTWCCFeedback(bytes);
            Assert.Equal(statuses, read.PacketStatuses.Select(x => x.Status));
            Assert.Equal((ushort)65530, read.PacketStatuses[0].SequenceNumber);
            Assert.Equal(unchecked((ushort)(65530 + 120)), read.PacketStatuses[120].SequenceNumber);
        }

        /// <summary>
        /// A received packet's status comes from its delta: small from 0 to 63.75 ms, large otherwise.
        /// </summary>
        [Theory]
        [InlineData(0, S)]
        [InlineData(63750, S)]
        [InlineData(64000, L)]
        [InlineData(-250, L)]
        [InlineData(8191750, L)]
        public void StatusFollowsTheDelta(int delta, TWCCPacketStatusType expected)
        {
            var feedback = new RTCPTWCCFeedback(1, 2, 7, 0, 0, Statuses(7, new[] { S }, new[] { delta }));

            var read = new RTCPTWCCFeedback(feedback.GetBytes());

            Assert.Equal(expected, read.PacketStatuses.Single().Status);
            Assert.Equal(delta, read.PacketStatuses.Single().Delta);
        }

        [Fact]
        public void DeltaTooLargeToSendThrows()
        {
            var feedback = new RTCPTWCCFeedback(1, 2, 7, 0, 0, Statuses(7, new[] { S }, new[] { 32768 * 250 }));

            Assert.Throws<ArgumentException>(() => feedback.GetBytes());
        }

        /// <summary>
        /// Feedback shorter than its status count needs, or with a reserved symbol, can't be read.
        /// </summary>
        [Fact]
        public void TruncatedOrReservedFeedbackIsRejected()
        {
            var truncated = HandBuilt.Take(HandBuilt.Length - 4).ToArray();
            truncated[3] = (byte)(truncated.Length / 4 - 1);
            Assert.Throws<ArgumentException>(() => new RTCPTWCCFeedback(truncated));

            var reserved = (byte[])HandBuilt.Clone();
            reserved[20] = 0x60;    // A run length chunk of the reserved symbol 11.
            Assert.Throws<ArgumentException>(() => new RTCPTWCCFeedback(reserved));
        }

        /// <summary>
        /// Feedback in a compound packet is written after the report and SDES, and read back. Feedback that can't be
        /// read is skipped by its length, so what follows it in the compound packet is still read.
        /// </summary>
        [Fact]
        public void CompoundPacketCarriesFeedbackAndSkipsFeedbackItCantRead()
        {
            var compound = new RTCPCompoundPacket(new RTCPReceiverReport(1, null), new RTCPSDesReport(1, "cname"))
            {
                TWCCFeedback = new RTCPTWCCFeedback(HandBuilt)
            };
            var read = new RTCPCompoundPacket(compound.GetBytes());
            Assert.NotNull(read.ReceiverReport);
            Assert.Equal(HandBuiltStatuses, read.TWCCFeedback.PacketStatuses.Select(x => x.Status));

            var reserved = (byte[])HandBuilt.Clone();
            reserved[20] = 0x60;
            var nack = RTCPFeedback.CreateGenericNack(1, 0x22222222, new List<ushort> { 42 });
            var withBroken = new RTCPReceiverReport(1, null).GetBytes()
                .Concat(new RTCPSDesReport(1, "cname").GetBytes())
                .Concat(reserved)
                .Concat(nack.GetBytes())
                .ToArray();

            var skipped = new RTCPCompoundPacket(withBroken);

            Assert.Null(skipped.TWCCFeedback);
            Assert.Equal(new ushort[] { 42 }, Assert.Single(skipped.FeedbackMessages).LostSequenceNumbers);
        }

        private static List<TWCCPacketStatus> Statuses(ushort first, TWCCPacketStatusType[] symbols, int[] deltas)
        {
            var statuses = new List<TWCCPacketStatus>();
            int delta = 0;
            for (int i = 0; i < symbols.Length; i++)
            {
                bool received = symbols[i] != N;
                statuses.Add(new TWCCPacketStatus
                {
                    SequenceNumber = (ushort)(first + i),
                    Status = symbols[i],
                    Delta = received ? deltas[delta++] : (int?)null
                });
            }
            return statuses;
        }
    }
}
