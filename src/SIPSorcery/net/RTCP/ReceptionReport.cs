//-----------------------------------------------------------------------------
// Filename: ReceptionReport.cs
//
// Description: One or more reception report blocks are included in each
// RTCP Sender and Receiver report.

//
//        RTCP Reception Report Block
//        0                   1                   2                   3
//        0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1
//        +=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+
// report |                 SSRC_1(SSRC of first source)                  |
// block  +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
//  1     | fraction lost |       cumulative number of packets lost       |
//        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
//        |           extended highest sequence number received           |
//        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
//        |                      interarrival jitter                      |
//        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
//        |                         last SR(LSR)                          |
//        +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
//        |                   delay since last SR(DLSR)                   |
//        +=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 29 Dec 2019  Aaron Clauson   Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Represents a point in time sample for a reception report.
    /// </summary>
    public class ReceptionReportSample
    {
        public const int PAYLOAD_SIZE = 24;

        /// <summary>
        /// Data source being reported.
        /// </summary>
        public uint SSRC;

        /// <summary>
        /// Fraction lost since last SR/RR.
        /// </summary>
        public byte FractionLost;

        /// <summary>
        /// Cumulative number of packets lost (signed!).
        /// </summary>
        public int PacketsLost;

        /// <summary>
        /// Extended last sequence number received.
        /// </summary>
        public uint ExtendedHighestSequenceNumber;

        /// <summary>
        /// Interarrival jitter.
        /// </summary>
        public uint Jitter;

        /// <summary>
        /// Last SR packet from this source.
        /// </summary>
        public uint LastSenderReportTimestamp;

        /// <summary>
        /// Delay since last SR packet.
        /// </summary>
        public uint DelaySinceLastSenderReport;

        /// <summary>
        /// Creates a new Reception Report object.
        /// </summary>
        /// <param name="ssrc">The synchronisation source this reception report is for.</param>
        /// <param name="fractionLost">The fraction of RTP packets lost since the previous Sender or Receiver
        /// Report was sent.</param>
        /// <param name="packetsLost">The total number of RTP packets that have been lost since the
        /// beginning of reception.</param>
        /// <param name="highestSeqNum">Extended highest sequence number received from source.</param>
        /// <param name="jitter">Interarrival jitter of the RTP packets received within the last reporting period.</param>
        /// <param name="lastSRTimestamp">The timestamp from the most recent RTCP Sender Report packet
        /// received.</param>
        /// <param name="delaySinceLastSR">The delay between receiving the last Sender Report packet and the sending
        /// of this Reception Report.</param>
        public ReceptionReportSample(
            uint ssrc,
            byte fractionLost,
            int packetsLost,
            uint highestSeqNum,
            uint jitter,
            uint lastSRTimestamp,
            uint delaySinceLastSR)
        {
            SSRC = ssrc;
            FractionLost = fractionLost;
            PacketsLost = packetsLost;
            ExtendedHighestSequenceNumber = highestSeqNum;
            Jitter = jitter;
            LastSenderReportTimestamp = lastSRTimestamp;
            DelaySinceLastSenderReport = delaySinceLastSR;
        }

        public ReceptionReportSample(byte[] packet)
        {
            SSRC = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(0));
            FractionLost = packet[4];
            PacketsLost = BinaryPrimitives.ReadInt32BigEndian(new ReadOnlySpan<byte>(new byte[] { 0x00, packet[5], packet[6], packet[7] }));
            ExtendedHighestSequenceNumber = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8));
            Jitter = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(12));
            LastSenderReportTimestamp = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(16));
            DelaySinceLastSenderReport = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(20));
        }

        /// <summary>
        /// Serialises the reception report block to a byte array.
        /// </summary>
        /// <returns>A byte array.</returns>
        public byte[] GetBytes()
        {
            byte[] payload = new byte[24];

            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(0), SSRC);
            payload[4] = FractionLost;
            var packetsLostBuf = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(packetsLostBuf, PacketsLost);
            Buffer.BlockCopy(packetsLostBuf, 1, payload, 5, 3);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(8), ExtendedHighestSequenceNumber);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(12), Jitter);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(16), LastSenderReportTimestamp);
            BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(20), DelaySinceLastSenderReport);

            return payload;
        }
    }

    /// <summary>
    /// Maintains the reception statistics for a received RTP stream.
    /// </summary>
    public class ReceptionReport
    {
        //private const int MAX_DROPOUT = 3000;
        //private const int MAX_MISORDER = 100;
        //private const int MIN_SEQUENTIAL = 2;
        private const int RTP_SEQ_MOD = 1 << 16;
        //private const int MAX_POSITIVE_LOSS = 0x7fffff;
        //private const int MAX_NEGATIVE_LOSS = 0x800000;
        private const int SEQ_NUM_WRAP_LOW = 256;
        private const int SEQ_NUM_WRAP_HIGH = 65280;

        /// <summary>
        /// Data source being reported.
        /// </summary>
        public uint SSRC;

        /// <summary>
        /// highest seq. number seen
        /// </summary>
        private ushort m_max_seq;

        /// <summary>
        /// Increments by UInt16.MaxValue each time the sequence number wraps around.
        /// </summary>
        private ulong m_cycles;

        /// <summary>
        /// The first sequence number received.
        /// </summary>
        private uint m_base_seq;

        /// <summary>
        /// last 'bad' seq number + 1.
        /// </summary>
        private uint m_bad_seq;

        /// <summary>
        /// sequ. packets till source is valid.
        /// </summary>
        //private uint m_probation;

        /// <summary>
        /// packets received.
        /// </summary>
        private uint m_received;

        /// <summary>
        /// packet expected at last interval.
        /// </summary>
        private ulong m_expected_prior;

        /// <summary>
        /// packet received at last interval.
        /// </summary>
        private uint m_received_prior;

        /// <summary>
        /// relative trans time for prev pkt.
        /// </summary>
        private uint m_transit;

        /// <summary>
        /// True once m_transit holds a previous packet's transit time that the next packet's
        /// can be compared with.
        /// </summary>
        private bool m_transitSet;

        /// <summary>
        /// Estimated jitter.
        /// </summary>
        private uint m_jitter;

        /// <summary>
        /// Received last SR packet timestamp.
        /// </summary>
        private ReceivedSRTimestamp m_receivedLSRTimestamp = null;

        /// <summary>
        /// Creates a new Reception Report object.
        /// </summary>
        /// <param name="ssrc">The synchronisation source this reception report is for.</param>
        public ReceptionReport(uint ssrc)
        {
            SSRC = ssrc;
        }

        /// <summary>
        /// The last RTCP sender report received from this source, or null if there hasn't been one.
        /// </summary>
        internal ReceivedSRTimestamp LastSenderReport => System.Threading.Volatile.Read(ref m_receivedLSRTimestamp);

        /// <summary>
        /// Updates the state when an RTCP sender report is received from the remote party.
        /// </summary>
        /// <param name="srNtpTimestamp">The sender report's NTP timestamp.</param>
        /// <param name="srRtpTimestamp">The sender report's RTP timestamp, for the same instant as its NTP timestamp
        /// (RFC 3550 section 6.4.1).</param>
        /// <param name="receivedAtNtp32">When the sender report was received, as the middle 32 bits of an NTP
        /// timestamp on the clock the reception reports are sent by, see <see cref="GetSample(uint)"/>.</param>
        internal void RtcpSenderReportReceived(ulong srNtpTimestamp, uint srRtpTimestamp, uint receivedAtNtp32)
        {
            System.Threading.Interlocked.Exchange(ref m_receivedLSRTimestamp,
                new ReceivedSRTimestamp
                {
                    NTP = (uint)((srNtpTimestamp >> 16) & 0xFFFFFFFF),
                    ReceivedAt = receivedAtNtp32,
                    SenderNtpTimestamp = srNtpTimestamp,
                    SenderRtpTimestamp = srRtpTimestamp
                });
        }

        /// <summary>
        /// Carries out the calculations required to measure properties related to the reception of 
        /// received RTP packets. The algorithms employed are:
        ///  - RFC3550 A.1 RTP Data Header Validity Checks (for sequence number calculations).
        ///  - RFC3550 A.3 Determining Number of Packets Expected and Lost.
        ///  - RFC3550 A.8 Estimating the Interarrival Jitter.
        /// </summary>
        /// <param name="seq">The sequence number in the RTP header.</param>
        /// <param name="rtpTimestamp">The timestamp in the RTP header.</param>
        /// <param name="arrivalTimestamp">The current timestamp in the SAME units as the RTP timestamp.
        /// For example for 8Khz audio the arrival timestamp needs 8000 ticks per second.</param>
        internal void RtpPacketReceived(ushort seq, uint rtpTimestamp, uint arrivalTimestamp, bool measureJitter = true)
        {
            // Sequence number calculations and cycles as per RFC3550 Appendix A.1.
            //if (m_received == 0)
            //{
            //    init_seq(seq);
            //    m_max_seq = (ushort)(seq - 1);
            //    m_probation = MIN_SEQUENTIAL;
            //}
            //bool ready = update_seq(seq);

            if (m_received == 0)
            {
                m_base_seq = seq;
            }

            m_received++;

            if (seq == m_max_seq + 1)
            {
                // Packet is in sequence.
                m_max_seq = seq;
            }
            else if (seq == 0 && m_max_seq == ushort.MaxValue)
            {
                // Packet is in sequence and a wrap around has occurred.
                m_max_seq = seq;
                m_cycles += RTP_SEQ_MOD;
            }
            else
            {
                // Out of order, duplicate or skipped sequence number.
                if (seq > m_max_seq)
                {
                    // Seqnum is greater than expected. RTP packet is dropped or out of order.
                    m_max_seq = seq;
                }
                else if (seq < SEQ_NUM_WRAP_LOW && m_max_seq > SEQ_NUM_WRAP_HIGH)
                {
                    // Seqnum is out of order and has wrapped.
                    m_max_seq = seq;
                    m_cycles += RTP_SEQ_MOD;
                }
                else
                {
                    // Remaining conditions are:
                    // - seqnum == m_max_seq indicating a duplicate RTP packet, or
                    // - is seqnum is more than 1 less than m_max_seqnum. Which most 
                    //   likely indicates an RTP packet was delivered out of order.
                    m_bad_seq++;
                }
            }

            // Estimating the Interarrival Jitter as defined in RFC3550 Appendix A.8.
            if (!measureJitter)
            {
                return;
            }

            uint transit = arrivalTimestamp - rtpTimestamp;

            if (!m_transitSet)
            {
                // There is no previous transit time to take a difference from. The relative
                // transit time includes the arbitrary offset between the two clocks, so taking a
                // difference from the initial zero would add a meaningless amount of jitter.
                m_transit = transit;
                m_transitSet = true;
                return;
            }

            int d = (int)(transit - m_transit);
            m_transit = transit;
            if (d < 0)
            {
                d = -d;
            }
            m_jitter += (uint)(d - ((m_jitter + 8) >> 4));

            //return ready;
        }

        /// <summary>
        /// Discards the previous packet's transit time so the next packet does not contribute
        /// to the jitter estimate. Used when the units of the RTP or arrival timestamps change,
        /// for example when the remote party switches to a codec with a different RTP clock
        /// rate. The jitter already estimated is kept.
        /// </summary>
        internal void ResetJitterTransit()
        {
            m_transitSet = false;
        }

        /// <summary>
        /// Gets a point in time sample for the reception report.
        /// </summary>
        /// <returns>A reception report sample.</returns>
        public ReceptionReportSample GetSample(uint ntpTimestampNow)
        {
            // Determining the number of packets expected and lost in RFC3550 Appendix A.3.
            ulong extended_max = m_cycles + m_max_seq;
            ulong expected = extended_max - m_base_seq + 1;
            //int lost = (m_received == 0) ? 0 : (int)(expected - m_received);

            ulong expected_interval = expected - m_expected_prior;
            m_expected_prior = expected;
            uint received_interval = m_received - m_received_prior;
            m_received_prior = m_received;
            ulong lost_interval = (m_received == 0) ? 0 : expected_interval - received_interval;
            byte fraction = (byte)((expected_interval == 0 || lost_interval <= 0) ? 0 : (lost_interval << 8) / expected_interval);

            // In this case, the estimate is sampled for the reception report as:
            uint jitter = m_jitter >> 4;

            var receivedLSRTimestamp = m_receivedLSRTimestamp;
            uint delay = receivedLSRTimestamp == null ? 0 : ntpTimestampNow - receivedLSRTimestamp.ReceivedAt;

            return new ReceptionReportSample(SSRC, fraction, (int)lost_interval, m_max_seq, jitter, receivedLSRTimestamp?.NTP ?? 0, delay);
        }

        /// <summary>
        /// NOTE 20 Dec 2020: This algorigthm. from RFC3550 Appendix A.1 is intended as part of determining when a new
        /// RTP source should be accepted as valid. The intention is not necessarily to be used to determine when 
        /// a reception report can be generated, which was wat it was being used for here.
        /// 
        /// Initialises the sequence number state for the reception RTP stream.
        /// This method is from RFC3550 Appendix A.1 "RTP Data Header Validity Checks".
        /// </summary>
        /// <param name="seq">The sequence number from the received RTP packet that triggered this update.</param>
        //void init_seq(ushort seq)
        //{
        //    m_base_seq = seq;
        //    m_max_seq = seq;
        //    m_bad_seq = RTP_SEQ_MOD + 1;   /* so seq == bad_seq is false */
        //    m_cycles = 0;
        //    m_received = 0;
        //    m_received_prior = 0;
        //    m_expected_prior = 0;
        //}

        /// <summary>
        /// NOTE 20 Dec 2020: This algorigthm. from RFC3550 Appendix A.1 is intended to decide when a new RTP
        /// source should be accepted as valid. The intention is not necessarily to be used to determine when 
        /// a reception report can be generated, which was wat it was being used for here.
        /// 
        /// Update the sequence number state for the reception RTP stream.
        /// This method is from RFC3550 Appendix A.1 "RTP Data Header Validity Checks".
        /// </summary>
        /// <param name="seq">The sequence number from the received RTP packet that triggered this update.</param>
        /// <returns>True when the required number of packets have been received and a report can be generated. False
        /// indicates not yet enough data.</returns>
        //bool update_seq(ushort seq)
        //{
        //    ushort udelta = (ushort)(seq - m_max_seq);

        //    /*
        //     * Source is not valid until MIN_SEQUENTIAL packets with
        //     * sequential sequence numbers have been received.
        //     */
        //    if (m_probation > 0)
        //    {
        //        /* packet is in sequence */
        //        if (seq == m_max_seq + 1)
        //        {
        //            m_probation--;
        //            m_max_seq = seq;
        //            if (m_probation == 0)
        //            {
        //                init_seq(seq);
        //                m_received++;
        //                return false;
        //            }
        //        }
        //        else
        //        {
        //            m_probation = MIN_SEQUENTIAL - 1;
        //            m_max_seq = seq;
        //        }
        //        return true;
        //    }
        //    else if (udelta < MAX_DROPOUT)
        //    {
        //        /* in order, with permissible gap */
        //        if (seq < m_max_seq)
        //        {
        //            /*
        //             * Sequence number wrapped - count another 64K cycle.
        //             */
        //            m_cycles += RTP_SEQ_MOD;
        //        }
        //        m_max_seq = seq;
        //    }
        //    else if (udelta <= RTP_SEQ_MOD - MAX_MISORDER)
        //    {
        //        /* the sequence number made a very large jump */
        //        if (seq == m_bad_seq)
        //        {
        //            /*
        //             * Two sequential packets -- assume that the other side
        //             * restarted without telling us so just re-sync
        //             * (i.e., pretend this was the first packet).
        //             */
        //            init_seq(seq);
        //        }
        //        else
        //        {
        //            m_bad_seq = (uint)((seq + 1) & (RTP_SEQ_MOD - 1));
        //            return true;
        //        }
        //    }
        //    else
        //    {
        //        /* duplicate or reordered packet */
        //    }
        //    m_received++;
        //    return false;
        //}
    }

    internal class ReceivedSRTimestamp
    {
        /// <summary>
        /// NTP timestamp in sender report packet, in 32bit.
        /// </summary>
        public uint NTP = 0;

        /// <summary>
        /// When the sender report was received, as the middle 32 bits of an NTP timestamp.
        /// </summary>
        public uint ReceivedAt = 0;

        /// <summary>
        /// The sender report's NTP timestamp, all 64 bits of it.
        /// </summary>
        public ulong SenderNtpTimestamp = 0;

        /// <summary>
        /// The sender report's RTP timestamp, for the same instant as <see cref="SenderNtpTimestamp"/>.
        /// </summary>
        public uint SenderRtpTimestamp = 0;
    }
}
