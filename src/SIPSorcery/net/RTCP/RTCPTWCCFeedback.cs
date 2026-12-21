/*
* Filename: RTCPTWCCFeedback.cs
*
* Description:
* Transport Wide Congestion Control (TWCC) Feedback Packet, as libwebrtc and the
* browsers send it: draft-holmer-rmcat-transport-wide-cc-extensions-01 section 3.1.
*         0                   1                   2                   3
*         0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
* header |V=2|P| FMT=15  |    PT=205     |             length            |
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
*        |                     SSRC of packet sender                     |
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
*        |                     SSRC of media source                      |
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
* TWCC   |      base sequence number     |      packet status count      |
* header +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
*        |                 reference time                | fb pkt. count |
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
*        |          packet chunk         |         packet chunk          |
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
*        .                                                               .
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
*        |         packet chunk          |  recv delta   |  recv delta   |
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
*        .                                                               .
*        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
*
* Author:        Sean Tearney
* Date:          2025 - 02 - 22
*
* License:       BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
*
* Change Log:
*   2025-02-20  Initial creation.
*   2026-12-21  Chunks, symbols and deltas read and written as the draft has them, and padded to 32 bits.
*/
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace SIPSorcery.Net
{
    /// <summary>
    /// A packet's status symbol in a TWCC feedback message (draft-holmer-rmcat-transport-wide-cc-extensions-01
    /// section 3.1.1).
    /// </summary>
    public enum TWCCPacketStatusType
    {
        /// <summary>The packet hasn't arrived.</summary>
        NotReceived = 0,

        /// <summary>The packet arrived, with a receive delta of 0 to 63.75 ms, sent in one byte.</summary>
        ReceivedSmallDelta = 1,

        /// <summary>The packet arrived, with a negative receive delta or one over 63.75 ms, sent in two bytes.</summary>
        ReceivedLargeDelta = 2,

        /// <summary>Reserved by the draft.</summary>
        Reserved = 3
    }

    /// <summary>
    /// Represents the status of a single RTP packet in a TWCC feedback message.
    /// </summary>
    public class TWCCPacketStatus
    {
        /// <summary>
        /// The packet's transport-wide sequence number.
        /// </summary>
        public ushort SequenceNumber { get; set; }

        /// <summary>
        /// The reception status.
        /// </summary>
        public TWCCPacketStatusType Status { get; set; }

        /// <summary>
        /// The packet's receive delta in microseconds, a multiple of <see cref="RTCPTWCCFeedback.DeltaScale"/>: from
        /// the reference time for the first packet received, and from the packet received before it for the others.
        /// Null if the packet wasn't received.
        /// </summary>
        public int? Delta { get; set; }
    }

    /// <summary>
    /// Parser and serializer for RTCP transport-wide congestion control feedback messages
    /// (draft-holmer-rmcat-transport-wide-cc-extensions-01 section 3.1), the feedback libwebrtc and the browsers
    /// send and expect for the transport-wide sequence number header extension (<see cref="TransportWideCCExtension"/>).
    /// RFC 8888 is a different message.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Packet status chunks are 16-bit fields of two kinds (section 3.1.3 and 3.1.4):
    /// </para>
    /// <list type="bullet">
    /// <item>A run length chunk (first bit 0): a 2-bit status symbol, then a 13-bit count of the packets that all
    /// have it.</item>
    /// <item>A status vector chunk (first bit 1): if the second bit is 0, fourteen 1-bit symbols (0 not received, 1
    /// received with a small delta); if it's 1, seven 2-bit symbols.</item>
    /// </list>
    /// <para>
    /// Each received packet has a receive delta in 250 µs units: one unsigned byte for a small delta, two bytes
    /// signed for a large or negative one. The reference time is a 24-bit signed count of 64 ms units, in the
    /// clock of the feedback's sender.
    /// </para>
    /// </remarks>
    public class RTCPTWCCFeedback
    {
        /// <summary>
        /// The receive delta unit in microseconds.
        /// </summary>
        internal const int DELTA_TICK_MICROSECONDS = 250;

        /// <summary>
        /// The reference time unit in microseconds.
        /// </summary>
        internal const int REFERENCE_TIME_TICK_MICROSECONDS = 64000;

        /// <summary>
        /// The most packets a run length chunk can describe.
        /// </summary>
        private const int MAX_RUN_LENGTH = 0x1FFF;

        /// <summary>
        /// The bytes before the packet status chunks: the RTCP header, the two SSRCs, the base sequence number and
        /// status count, and the reference time and feedback packet count.
        /// </summary>
        internal const int FIXED_LENGTH = RTCPHeader.HEADER_BYTES_LENGTH + 4 + 4 + 2 + 2 + 4;

        public RTCPHeader Header { get; private set; }
        public uint SenderSSRC { get; private set; }
        public uint MediaSSRC { get; private set; }

        /// <summary>
        /// The first (base) sequence number covered by this feedback.
        /// </summary>
        public ushort BaseSequenceNumber { get; private set; }

        /// <summary>
        /// Total number of packet statuses described.
        /// </summary>
        public ushort PacketStatusCount { get; private set; }

        /// <summary>
        /// The 24-bit reference time, in multiples of 64 ms. The first received packet's receive delta is from it.
        /// </summary>
        public uint ReferenceTime { get; private set; }

        /// <summary>
        /// Feedback packet count: the sender of the feedback counts the messages it sends, so lost ones can be told.
        /// </summary>
        public byte FeedbackPacketCount { get; private set; }

        /// <summary>
        /// The list of per-packet statuses (in order from BaseSequenceNumber).
        /// </summary>
        public List<TWCCPacketStatus> PacketStatuses { get; private set; } = new List<TWCCPacketStatus>();

        /// <summary>
        /// The receive delta unit in microseconds, 250. The deltas in <see cref="PacketStatuses"/> are in
        /// microseconds.
        /// </summary>
        public int DeltaScale { get; set; } = DELTA_TICK_MICROSECONDS;

        /// <summary>
        /// Creates a feedback message to send.
        /// </summary>
        /// <param name="senderSsrc">The SSRC of the feedback's sender.</param>
        /// <param name="mediaSsrc">The SSRC of a media source the feedback is about. The feedback covers every packet
        /// on the transport with a transport-wide sequence number, whatever its source.</param>
        /// <param name="baseSequenceNumber">The transport-wide sequence number of the first packet.</param>
        /// <param name="referenceTime">The reference time in 64 ms units. Only its lowest 24 bits are sent.</param>
        /// <param name="feedbackPacketCount">The feedback message's count.</param>
        /// <param name="packetStatuses">A status for each packet from the base sequence number on. A received
        /// packet's delta is in microseconds and is sent in 250 µs units; whether it's small or large is worked out
        /// from it.</param>
        public RTCPTWCCFeedback(uint senderSsrc, uint mediaSsrc, ushort baseSequenceNumber, uint referenceTime,
            byte feedbackPacketCount, List<TWCCPacketStatus> packetStatuses)
        {
            if (packetStatuses == null)
            {
                throw new ArgumentNullException(nameof(packetStatuses));
            }

            if (packetStatuses.Count > ushort.MaxValue)
            {
                throw new ArgumentException($"A TWCC feedback message can't describe more than {ushort.MaxValue} packets.", nameof(packetStatuses));
            }

            Header = new RTCPHeader(RTCPFeedbackTypesEnum.TWCC);
            SenderSSRC = senderSsrc;
            MediaSSRC = mediaSsrc;
            BaseSequenceNumber = baseSequenceNumber;
            ReferenceTime = referenceTime & 0xFFFFFF;
            FeedbackPacketCount = feedbackPacketCount;
            PacketStatuses = packetStatuses;
            PacketStatusCount = (ushort)packetStatuses.Count;
        }

        /// <summary>
        /// Parses a TWCC feedback packet: the RTCP packet at the start of the given bytes, which may be followed
        /// by more of a compound packet.
        /// </summary>
        /// <param name="packet">The bytes, starting with the RTCP header.</param>
        /// <exception cref="ArgumentException">The packet is too short for its contents or has a reserved status
        /// symbol.</exception>
        public RTCPTWCCFeedback(byte[] packet)
        {
            if (packet == null)
            {
                throw new ArgumentNullException(nameof(packet));
            }

            if (packet.Length < FIXED_LENGTH)
            {
                throw new ArgumentException("Packet too short to be a valid TWCC feedback message.");
            }

            Header = new RTCPHeader(packet);

            // The feedback ends where its RTCP header's length says, less any padding (RFC 3550 section 6.4.1).
            int end = (Header.Length + 1) * 4;
            if (end > packet.Length || end < FIXED_LENGTH)
            {
                throw new ArgumentException("TWCC feedback length is outside the packet.");
            }

            if (Header.PaddingFlag == 1)
            {
                int padding = packet[end - 1];
                if (padding == 0 || end - padding < FIXED_LENGTH)
                {
                    throw new ArgumentException("TWCC feedback padding is invalid.");
                }
                end -= padding;
            }

            int offset = RTCPHeader.HEADER_BYTES_LENGTH;
            SenderSSRC = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(offset));
            MediaSSRC = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(offset + 4));
            BaseSequenceNumber = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset + 8));
            PacketStatusCount = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset + 10));
            uint referenceTimeAndCount = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(offset + 12));
            ReferenceTime = referenceTimeAndCount >> 8;
            FeedbackPacketCount = (byte)referenceTimeAndCount;
            offset = FIXED_LENGTH;

            var symbols = new List<TWCCPacketStatusType>(PacketStatusCount);
            while (symbols.Count < PacketStatusCount)
            {
                if (offset + 2 > end)
                {
                    throw new ArgumentException($"TWCC feedback truncated in its packet status chunks, {PacketStatusCount - symbols.Count} statuses short.");
                }

                ushort chunk = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(offset));
                offset += 2;
                ReadChunk(chunk, symbols, PacketStatusCount - symbols.Count);
            }

            PacketStatuses = new List<TWCCPacketStatus>(symbols.Count);
            ushort sequenceNumber = BaseSequenceNumber;
            foreach (var symbol in symbols)
            {
                int? delta = null;

                switch (symbol)
                {
                    case TWCCPacketStatusType.ReceivedSmallDelta:
                        if (offset + 1 > end)
                        {
                            throw new ArgumentException("TWCC feedback truncated in its receive deltas.");
                        }
                        delta = packet[offset] * DELTA_TICK_MICROSECONDS;
                        offset += 1;
                        break;

                    case TWCCPacketStatusType.ReceivedLargeDelta:
                        if (offset + 2 > end)
                        {
                            throw new ArgumentException("TWCC feedback truncated in its receive deltas.");
                        }
                        delta = BinaryPrimitives.ReadInt16BigEndian(packet.AsSpan(offset)) * DELTA_TICK_MICROSECONDS;
                        offset += 2;
                        break;

                    case TWCCPacketStatusType.Reserved:
                        throw new ArgumentException("TWCC feedback has a reserved packet status symbol.");
                }

                PacketStatuses.Add(new TWCCPacketStatus
                {
                    SequenceNumber = sequenceNumber++,
                    Status = symbol,
                    Delta = delta
                });
            }
        }

        /// <summary>
        /// Adds the statuses a packet status chunk has, no more than the ones still to come.
        /// </summary>
        private static void ReadChunk(ushort chunk, List<TWCCPacketStatusType> symbols, int remaining)
        {
            if ((chunk & 0x8000) == 0)
            {
                // Run length chunk: |0| S (2) | run length (13) |
                var symbol = (TWCCPacketStatusType)((chunk >> 13) & 0x3);
                int runLength = Math.Min(chunk & MAX_RUN_LENGTH, remaining);
                for (int i = 0; i < runLength; i++)
                {
                    symbols.Add(symbol);
                }
            }
            else if ((chunk & 0x4000) == 0)
            {
                // Status vector chunk of fourteen 1-bit symbols: |1|0| symbols (14) |
                int count = Math.Min(14, remaining);
                for (int i = 0; i < count; i++)
                {
                    symbols.Add(((chunk >> (13 - i)) & 0x1) == 0 ? TWCCPacketStatusType.NotReceived : TWCCPacketStatusType.ReceivedSmallDelta);
                }
            }
            else
            {
                // Status vector chunk of seven 2-bit symbols: |1|1| symbols (14) |
                int count = Math.Min(7, remaining);
                for (int i = 0; i < count; i++)
                {
                    symbols.Add((TWCCPacketStatusType)((chunk >> (12 - 2 * i)) & 0x3));
                }
            }
        }

        /// <summary>
        /// Serializes this TWCC feedback message. Each received packet's status is set from its delta, small if
        /// it's 0 to 63.75 ms, large otherwise. Statuses the same for a run of 14 or more packets (7 for large
        /// deltas) go in a run length chunk, the rest in status vectors: 1-bit ones where the next fourteen have no
        /// large delta. The message is padded to a 32-bit boundary, with the padding bit set (RFC 3550 section
        /// 6.4.1).
        /// </summary>
        /// <returns>The serialized RTCP TWCC feedback packet.</returns>
        /// <exception cref="ArgumentException">A received packet's delta is missing, or out of range for two bytes
        /// of 250 µs units.</exception>
        public byte[] GetBytes()
        {
            int count = PacketStatuses.Count;
            var symbols = new TWCCPacketStatusType[count];
            var deltaTicks = new int[count];
            int deltaBytes = 0;

            for (int i = 0; i < count; i++)
            {
                var status = PacketStatuses[i];
                if (status.Status == TWCCPacketStatusType.ReceivedSmallDelta || status.Status == TWCCPacketStatusType.ReceivedLargeDelta)
                {
                    if (!status.Delta.HasValue)
                    {
                        throw new ArgumentException($"TWCC packet {status.SequenceNumber} is received but has no delta.");
                    }

                    int ticks = (int)Math.Round(status.Delta.Value / (double)DeltaScale);
                    if (ticks < short.MinValue || ticks > short.MaxValue)
                    {
                        throw new ArgumentException($"TWCC packet {status.SequenceNumber}'s delta of {status.Delta.Value} µs is too large to send.");
                    }

                    deltaTicks[i] = ticks;
                    symbols[i] = ticks >= 0 && ticks <= byte.MaxValue ? TWCCPacketStatusType.ReceivedSmallDelta : TWCCPacketStatusType.ReceivedLargeDelta;
                    deltaBytes += symbols[i] == TWCCPacketStatusType.ReceivedSmallDelta ? 1 : 2;
                }
                else
                {
                    symbols[i] = TWCCPacketStatusType.NotReceived;
                }
            }

            var chunks = WriteChunks(symbols);

            int unpaddedLength = FIXED_LENGTH + chunks.Count * 2 + deltaBytes;
            int padding = (4 - unpaddedLength % 4) % 4;
            int totalLength = unpaddedLength + padding;
            byte[] buffer = new byte[totalLength];

            // The header: V=2, the padding bit, FMT=15 and PT=205 (RTPFB), and the length in 32-bit words less one.
            buffer[0] = (byte)(0x80 | (padding > 0 ? 0x20 : 0x00) | (int)RTCPFeedbackTypesEnum.TWCC);
            buffer[1] = (byte)RTCPReportTypesEnum.RTPFB;
            BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), (ushort)(totalLength / 4 - 1));

            int offset = RTCPHeader.HEADER_BYTES_LENGTH;
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset), SenderSSRC);
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset + 4), MediaSSRC);
            BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset + 8), BaseSequenceNumber);
            BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset + 10), (ushort)count);
            BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(offset + 12), ((ReferenceTime & 0xFFFFFF) << 8) | FeedbackPacketCount);
            offset = FIXED_LENGTH;

            foreach (ushort chunk in chunks)
            {
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset), chunk);
                offset += 2;
            }

            for (int i = 0; i < count; i++)
            {
                if (symbols[i] == TWCCPacketStatusType.ReceivedSmallDelta)
                {
                    buffer[offset++] = (byte)deltaTicks[i];
                }
                else if (symbols[i] == TWCCPacketStatusType.ReceivedLargeDelta)
                {
                    BinaryPrimitives.WriteInt16BigEndian(buffer.AsSpan(offset), (short)deltaTicks[i]);
                    offset += 2;
                }
            }

            if (padding > 0)
            {
                // The padding's last byte is its length, including itself.
                buffer[totalLength - 1] = (byte)padding;
            }

            Header = new RTCPHeader(buffer);
            PacketStatusCount = (ushort)count;

            return buffer;
        }

        /// <summary>
        /// The packet status chunks for the given symbols.
        /// </summary>
        private static List<ushort> WriteChunks(TWCCPacketStatusType[] symbols)
        {
            var chunks = new List<ushort>();
            int i = 0;

            while (i < symbols.Length)
            {
                var symbol = symbols[i];
                int run = 1;
                while (i + run < symbols.Length && symbols[i + run] == symbol && run < MAX_RUN_LENGTH)
                {
                    run++;
                }

                // A run length chunk is worth it where a status vector would hold no more: fourteen 1-bit symbols,
                // or seven 2-bit ones. One at the end of the statuses saves nothing but is just as good.
                int vectorCapacity = symbol == TWCCPacketStatusType.ReceivedLargeDelta ? 7 : 14;
                if (run >= vectorCapacity || i + run == symbols.Length)
                {
                    chunks.Add((ushort)(((int)symbol << 13) | run));
                    i += run;
                    continue;
                }

                int oneBitCount = Math.Min(14, symbols.Length - i);
                bool fitsOneBit = true;
                for (int j = 0; j < oneBitCount; j++)
                {
                    if (symbols[i + j] == TWCCPacketStatusType.ReceivedLargeDelta)
                    {
                        fitsOneBit = false;
                        break;
                    }
                }

                if (fitsOneBit)
                {
                    ushort chunk = 0x8000;
                    for (int j = 0; j < oneBitCount; j++)
                    {
                        if (symbols[i + j] == TWCCPacketStatusType.ReceivedSmallDelta)
                        {
                            chunk |= (ushort)(1 << (13 - j));
                        }
                    }
                    chunks.Add(chunk);
                    i += oneBitCount;
                }
                else
                {
                    int twoBitCount = Math.Min(7, symbols.Length - i);
                    ushort chunk = 0xC000;
                    for (int j = 0; j < twoBitCount; j++)
                    {
                        chunk |= (ushort)((int)symbols[i + j] << (12 - 2 * j));
                    }
                    chunks.Add(chunk);
                    i += twoBitCount;
                }
            }

            return chunks;
        }

        public override string ToString()
        {
            var packetStatusInfo = string.Join(", ", PacketStatuses.Select(ps =>
                $"Seq:{ps.SequenceNumber}({ps.Status}{(ps.Delta.HasValue ? $",Δ:{ps.Delta.Value}" : "")})"));

            return $"TWCC Feedback: SenderSSRC={SenderSSRC}, MediaSSRC={MediaSSRC}, BaseSeq={BaseSequenceNumber}, StatusCount={PacketStatusCount}, RefTime={ReferenceTime} (64 ms), FbkPktCount={FeedbackPacketCount}, PacketStatuses=[{packetStatusInfo}]";
        }
    }
}
