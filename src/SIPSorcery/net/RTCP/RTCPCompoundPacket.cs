//-----------------------------------------------------------------------------
// Filename: RTCPCompoundPacket.cs
//
// Description: Represents an RTCP compound packet consisting of 1 or more
// RTCP packets combined together in a single buffer.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Dec 2019	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Represents an RTCP compound packet consisting of 1 or more
    /// RTCP packets combined together in a single buffer. According to RFC3550 RTCP 
    /// transmissions should always have at least 2 RTCP packets (a sender/receiver report
    /// and an SDES report). This implementation does not enforce that constraint for
    /// received reports but does for sends.
    /// </summary>
    public class RTCPCompoundPacket
    {
        private static readonly ILogger logger = LogFactory.CreateLogger<RTCPCompoundPacket>();
        private List<RTCPFeedback> _feedbackMessages;

        public RTCPSenderReport SenderReport { get; private set; }
        public RTCPReceiverReport ReceiverReport { get; private set; }
        public RTCPSDesReport SDesReport { get; private set; }
        public RTCPBye Bye { get; set; }
        public RTCPFeedback Feedback { get; set; }
        /// <summary>
        /// All feedback messages parsed from this packet, in wire order.
        /// The Feedback property retains the last message for existing callers.
        /// </summary>
        public IReadOnlyList<RTCPFeedback> FeedbackMessages =>
            _feedbackMessages ?? (IReadOnlyList<RTCPFeedback>)Array.Empty<RTCPFeedback>();
        public RTCPTWCCFeedback TWCCFeedback { get; set; }

        protected internal RTCPCompoundPacket()
        {
        }

        public RTCPCompoundPacket(RTCPSenderReport senderReport, RTCPSDesReport sdesReport)
        {
            SenderReport = senderReport;
            SDesReport = sdesReport;
        }

        public RTCPCompoundPacket(RTCPReceiverReport receiverReport, RTCPSDesReport sdesReport)
        {
            ReceiverReport = receiverReport;
            SDesReport = sdesReport;
        }

        /// <summary>
        /// Creates a new RTCP compound packet from a serialised buffer.
        /// </summary>
        /// <param name="packet">The serialised RTCP compound packet to parse.</param>
        public RTCPCompoundPacket(byte[] packet)
        {
            int offset = 0;
            while (offset < packet.Length)
            {
                if (packet.Length - offset < RTCPHeader.HEADER_BYTES_LENGTH)
                {
                    // Not enough bytes left for a RTCP header.
                    break;
                }
                else
                {
                    var buffer = packet.AsSpan(offset).ToArray();

                    // The payload type field is the second byte in the RTCP header.
                    byte packetTypeID = buffer[1];
                    switch (packetTypeID)
                    {
                        case (byte)RTCPReportTypesEnum.SR:
                            SenderReport = new RTCPSenderReport(buffer);
                            int srLength = (SenderReport != null) ? SenderReport.GetBytes().Length : Int32.MaxValue;
                            offset += srLength;
                            break;
                        case (byte)RTCPReportTypesEnum.RR:
                            ReceiverReport = new RTCPReceiverReport(buffer);
                            int rrLength = (ReceiverReport != null) ? ReceiverReport.GetBytes().Length : Int32.MaxValue;
                            offset += rrLength;
                            break;
                        case (byte)RTCPReportTypesEnum.SDES:
                            SDesReport = new RTCPSDesReport(buffer);
                            int sdesLength = (SDesReport.Header.Length + 1) * 4;
                            if (sdesLength < RTCPHeader.HEADER_BYTES_LENGTH ||
                                sdesLength > packet.Length - offset)
                            {
                                return;
                            }
                            offset += sdesLength;
                            break;
                        case (byte)RTCPReportTypesEnum.BYE:
                            Bye = new RTCPBye(buffer);
                            int byeLength = (Bye != null) ? Bye.GetBytes().Length : Int32.MaxValue;
                            offset += byeLength;
                            break;
                        case (byte)RTCPReportTypesEnum.RTPFB:
                            var typ = RTCPHeader.ParseFeedbackType(buffer);
                            switch (typ) {
                                case RTCPFeedbackTypesEnum.TWCC:
                                    TWCCFeedback = ParseTWCCFeedback(buffer) ?? TWCCFeedback;
                                    offset += FeedbackLength(buffer);
                                    break;
                                default:
                                    AddFeedback(new RTCPFeedback(buffer));
                                    offset += FeedbackLength(buffer);
                                    break;
                            }
                            break;
                        case (byte)RTCPReportTypesEnum.PSFB:
                            // TODO: Interpret Payload specific feedback reports.
                            AddFeedback(new RTCPFeedback(buffer));
                            offset += FeedbackLength(buffer);
                            break;
                        default:
                            offset = Int32.MaxValue;
                            logger.LogWarning("RTCPCompoundPacket did not recognise packet type ID {PacketTypeID}. {Packet}", packetTypeID, buffer.HexStr());
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// Serialises a compound RTCP packet to a byte array ready for transmission.
        /// </summary>
        /// <returns>A byte array representing a serialised compound RTCP packet.</returns>
        public byte[] GetBytes()
        {
            if (SenderReport == null && ReceiverReport == null)
            {
                throw new ApplicationException("An RTCP compound packet must have either a Sender or Receiver report set.");
            }
            else if (SDesReport == null)
            {
                throw new ApplicationException("An RTCP compound packet must have an SDES report set.");
            }

            List<byte> compoundBuffer = new List<byte>();
            compoundBuffer.AddRange((SenderReport != null) ? SenderReport.GetBytes() : ReceiverReport.GetBytes());
            compoundBuffer.AddRange(SDesReport.GetBytes());

            if (_feedbackMessages != null)
            {
                // RFC 4585 section 3.1: feedback goes in a compound packet after the report and the SDES.
                foreach (var feedback in _feedbackMessages)
                {
                    compoundBuffer.AddRange(feedback.GetBytes());
                }
            }

            if (TWCCFeedback != null)
            {
                compoundBuffer.AddRange(TWCCFeedback.GetBytes());
            }

            if (Bye != null)
            {
                compoundBuffer.AddRange(Bye.GetBytes());
            }

            return compoundBuffer.ToArray();
        }

        public string GetDebugSummary()
        {
            StringBuilder sb = new StringBuilder();

            if (Bye != null)
            {
                sb.AppendLine("BYE");
            }

            if (SDesReport != null)
            {
                sb.AppendLine($"SDES: SSRC={SDesReport.SSRC}, CNAME={SDesReport.CNAME}");
            }

            if (SenderReport != null)
            {
                var sr = SenderReport;
                sb.AppendLine($"Sender: SSRC={sr.SSRC}, PKTS={sr.PacketCount}, BYTES={sr.OctetCount}");
                if (sr.ReceptionReports != null)
                {
                    foreach (var rr in sr.ReceptionReports)
                    {
                        sb.AppendLine($" RR: SSRC={rr.SSRC}, LOST={rr.PacketsLost}, JITTER={rr.Jitter}");
                    }
                }
            }

            if (ReceiverReport != null)
            {
                var recv = ReceiverReport;
                sb.AppendLine($"Receiver: SSRC={recv.SSRC}");
                if (recv.ReceptionReports != null)
                {
                    foreach (var rr in recv.ReceptionReports)
                    {
                        sb.AppendLine($" RR: SSRC={rr.SSRC}, LOST={rr.PacketsLost}, JITTER={rr.Jitter}");
                    }
                }
            }

            return sb.ToString().TrimEnd('\n');
        }

        /// <summary>
        /// Adds a feedback message (RFC 4585) to the packet, after any already in it.
        /// </summary>
        internal void AddFeedback(RTCPFeedback feedback)
        {
            Feedback = feedback;
            (_feedbackMessages ??= new List<RTCPFeedback>()).Add(feedback);
        }

        public static bool TryParse(
            ReadOnlySpan<byte> packet,
            out RTCPCompoundPacket rtcpCompoundPacket,
            out int consumed)
        {
            rtcpCompoundPacket = new RTCPCompoundPacket();
            return TryParse(packet.ToArray(), rtcpCompoundPacket, out consumed);
        }

        /// <summary>
        /// The length of a feedback packet (RTPFB or PSFB) from its header: (length + 1) 32-bit words.
        /// The parsed <see cref="RTCPFeedback"/> can't be used for this. It keeps only the first FCI
        /// entry (one PID/BLP of a generic NACK, for instance), so its serialised length is shorter
        /// than a packet with several entries, and the next packet in the compound would be looked
        /// for in the middle of this one's FCI. A length past the end of the buffer ends the parse.
        /// </summary>
        private static int FeedbackLength(byte[] buffer)
        {
            int length = (BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(2)) + 1) * 4;
            return length <= buffer.Length ? length : Int32.MaxValue;
        }

        /// <summary>
        /// Parses the TWCC feedback at the start of the buffer. One that can't be read is left out, so the rest of
        /// the compound packet is still read: the RTCP header's length says where it ends.
        /// </summary>
        /// <returns>The feedback, or null if it can't be read.</returns>
        private static RTCPTWCCFeedback ParseTWCCFeedback(byte[] buffer)
        {
            try
            {
                return new RTCPTWCCFeedback(buffer);
            }
            catch (ArgumentException ex)
            {
                logger.LogDebug("RTCP TWCC feedback could not be read, it was ignored. {ErrorMessage}", ex.Message);
                return null;
            }
        }

        /// <summary>
        /// Creates a new RTCP compound packet from a serialised buffer.
        /// </summary>
        /// <param name="packet"></param>
        /// <param name="rtcpCompoundPacket"></param>
        /// <param name="consumed"></param>
        /// <returns>The amount read from the packet</returns>
        public static bool TryParse(
            byte[] packet,
            RTCPCompoundPacket rtcpCompoundPacket,
            out int consumed)
        {
            if (rtcpCompoundPacket == null)
            {
                rtcpCompoundPacket = new RTCPCompoundPacket();
            }
            int offset = 0;
            while (offset < packet.Length)
            {
                if (packet.Length - offset < RTCPHeader.HEADER_BYTES_LENGTH)
                {
                    // Not enough bytes left for a RTCP header.
                    break;
                }
                else
                {
                    var buffer = packet.AsSpan(offset).ToArray();

                    // The payload type field is the second byte in the RTCP header.
                    byte packetTypeID = buffer[1];
                    switch (packetTypeID)
                    {
                        case (byte)RTCPReportTypesEnum.SR:
                            rtcpCompoundPacket.SenderReport = new RTCPSenderReport(buffer);
                            int srLength = (rtcpCompoundPacket.SenderReport != null) ? rtcpCompoundPacket.SenderReport.GetBytes().Length : Int32.MaxValue;
                            offset += srLength;
                            break;
                        case (byte)RTCPReportTypesEnum.RR:
                            rtcpCompoundPacket.ReceiverReport = new RTCPReceiverReport(buffer);
                            int rrLength = (rtcpCompoundPacket.ReceiverReport != null) ? rtcpCompoundPacket.ReceiverReport.GetBytes().Length : Int32.MaxValue;
                            offset += rrLength;
                            break;
                        case (byte)RTCPReportTypesEnum.SDES:
                            rtcpCompoundPacket.SDesReport = new RTCPSDesReport(buffer);
                            int sdesLength = (rtcpCompoundPacket.SDesReport.Header.Length + 1) * 4;
                            if (sdesLength < RTCPHeader.HEADER_BYTES_LENGTH ||
                                sdesLength > packet.Length - offset)
                            {
                                consumed = offset;
                                return false;
                            }
                            offset += sdesLength;
                            break;
                        case (byte)RTCPReportTypesEnum.BYE:
                            rtcpCompoundPacket.Bye = new RTCPBye(buffer);
                            int byeLength = (rtcpCompoundPacket.Bye != null) ? rtcpCompoundPacket.Bye.GetBytes().Length : Int32.MaxValue;
                            offset += byeLength;
                            break;
                        case (byte)RTCPReportTypesEnum.RTPFB:
                            var typ = RTCPHeader.ParseFeedbackType(buffer);
                            switch (typ)
                            {
                                default:
                                    {
                                        rtcpCompoundPacket.AddFeedback(new RTCPFeedback(buffer));
                                        offset += FeedbackLength(buffer);
                                    }
                                    break;
                                case RTCPFeedbackTypesEnum.TWCC:
                                    {
                                        rtcpCompoundPacket.TWCCFeedback = ParseTWCCFeedback(buffer) ?? rtcpCompoundPacket.TWCCFeedback;
                                        offset += FeedbackLength(buffer);
                                    }
                                    break;
                            }
                            break;
                        case (byte)RTCPReportTypesEnum.PSFB:
                            // TODO: Interpret Payload specific feedback reports.
                            rtcpCompoundPacket.AddFeedback(new RTCPFeedback(buffer));
                            offset += FeedbackLength(buffer);
                            break;
                        default:
                            offset = Int32.MaxValue;
                            logger.LogWarning("RTCPCompoundPacket did not recognise packet type ID {PacketTypeID}. {Packet}", packetTypeID, packet.HexStr());
                            break;
                    }
                }
            }

            consumed = offset;
            return true;
        }
    }
}
