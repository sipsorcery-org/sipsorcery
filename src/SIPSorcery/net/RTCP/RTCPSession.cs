//-----------------------------------------------------------------------------
// Filename: RTCPSession.cs
//
// Description: Represents an RTCP session intended to be used in conjunction
// with an RTP session. This class needs to get notified of all RTP sends and
// receives and will take care of RTCP reporting.
//
// Notes: Design decisions:
// - No switch from Sender Report to Receiver Report if there are no sends
//   within the 2 sample period Window. For 2 party sessions the tiny 
//   bandwidth saving does not justify the complexity.
// - First report will be sent straight after the first RTP send. The initial
//   delay is inconsequential for 2 party sessions.
// - The jitter calculation uses a millisecond resolution NTP timestamp for the
//   arrival time. RFC3550 states to use a arrival clock with the same resolution
//   as the RTP stream. Given the jitter calculation is to compare the difference
//   between differences in packet arrivals the NTP timestamp may be sufficient.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Dec 2019	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Represents an RTCP session intended to be used in conjunction with an 
    /// RTP session. This class needs to get notified of all RTP sends and receives 
    /// and will take care of RTCP reporting.
    /// </summary>
    /// <remarks>
    /// RTCP Design Decisions:
    /// - Minimum Report Period set to 5s as per RFC3550: 6.2 RTCP Transmission Interval (page 24).
    /// - Delay for initial report transmission set to 2.5s (0.5 * minimum report period) as per RFC3550: 6.2 RTCP Transmission Interval (page 26).
    /// - Randomisation factor to apply to report intervals to attempt to ensure RTCP reports amongst participants don't become synchronised
    ///   [0.5 * interval, 1.5 * interval] as per RFC3550: 6.2 RTCP Transmission Interval (page 26).
    /// - Timeout period during which if no RTP or RTCP packets received a participant is assumed to have dropped
    ///   defaults to 6 x minimum report period (30s), RFC3550: 6.2.1 (page 27) and 6.3.5 (page 31) suggest 5 x.
    ///   See <see cref="NoActivityTimeoutMilliseconds"/>.
    /// - All RTCP composite reports must satisfy (this includes when a BYE is sent):
    ///   - First RTCP packet must be a SR or RR,
    ///   - Must contain an SDES packet.
    /// </remarks>
    public class RTCPSession
    {
        public const string NO_ACTIVITY_TIMEOUT_REASON = "No activity timeout.";
        private const int RTCP_MINIMUM_REPORT_PERIOD_MILLISECONDS = 5000;
        private const float RTCP_INTERVAL_LOW_RANDOMISATION_FACTOR = 0.5F;
        private const float RTCP_INTERVAL_HIGH_RANDOMISATION_FACTOR = 1.5F;
        private const int NO_ACTIVITY_TIMEOUT_FACTOR = 6;
        private const double NTP_TIMESTAMP32_UNITS_PER_SECOND = 65536;

        /// <summary>
        /// How long the source the reception report is for has to have been quiet before RTP
        /// packets from a different SSRC replace it. Long enough that a stream interleaved with
        /// another one, or briefly paused, keeps its report.
        /// </summary>
        internal const int RECEPTION_REPORT_SOURCE_QUIET_MILLISECONDS = 1000;

        /// <summary>
        /// How many packets in a row a new SSRC has to send before it replaces the quiet
        /// source the reception report is for, so a single stray packet cannot replace it.
        /// Matches the MIN_SEQUENTIAL probation of RFC3550 appendix A.1.
        /// </summary>
        internal const int RECEPTION_REPORT_NEW_SOURCE_MIN_PACKETS = 2;
        
        private static readonly ILogger logger = LogFactory.CreateLogger<RTCPSession>();

        private static DateTime UtcEpoch2036 = new DateTime(2036, 2, 7, 6, 28, 16, DateTimeKind.Utc);
        private static DateTime UtcEpoch1900 = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        /// <summary>
        /// The media type this report session is measuring.
        /// </summary>
        public SDPMediaTypesEnum MediaType { get; private set; }

        /// <summary>
        /// The SSRC number of the RTP packets we are sending.
        /// </summary>
        public uint Ssrc { get; set; }

        /// <summary>
        /// Timestamp that the RTCP session was created at.
        /// </summary>
        public DateTime CreatedAt { get; private set; }

        /// <summary>
        /// Timestamp that the RTCP session sender report scheduler was started at.
        /// </summary>
        public DateTime StartedAt { get; private set; } = DateTime.MinValue;

        /// <summary>
        /// Timestamp that the last RTP or RTCP packet for was received at.
        /// </summary>
        public DateTime LastActivityAt { get; private set; } = DateTime.MinValue;

        // When the session started or, later, last received something. Monotonic, unlike the times above: a correction
        // of the system clock must not make every call in progress look as if it had gone quiet.
        private long m_quietSince;

        /// <summary>
        /// How long it's been since anything was received or, if nothing has been, since the session started.
        /// </summary>
        internal TimeSpan QuietFor => TimeSpan.FromSeconds((Stopwatch.GetTimestamp() - m_quietSince) / (double)Stopwatch.Frequency);

        /// <summary>
        /// How long the session can go without receiving an RTP or RTCP packet before it times out
        /// and raises <see cref="OnTimeout"/> (a SIPUserAgent hangs up the call then, unless its
        /// HangupOnRtpTimeout is false). Defaults to 30 seconds. It's checked each time an RTCP
        /// report is due, every 2.5 to 7.5 seconds, so a timeout can be noticed up to that much
        /// later. Zero or less means the session never times out.
        /// </summary>
        public int NoActivityTimeoutMilliseconds { get; set; } = NO_ACTIVITY_TIMEOUT_FACTOR * RTCP_MINIMUM_REPORT_PERIOD_MILLISECONDS;

        
        /// <summary>
        /// Indicates whether the session is currently in a timed out state. This
        /// occurs if no RTP or RTCP packets have been received during an expected
        /// interval.
        /// </summary>
        public bool IsTimedOut { get; private set; } = false;

        /// <summary>
        /// Number of RTP packets sent to the remote party.
        /// </summary>
        public uint PacketsSentCount { get; private set; }

        /// <summary>
        /// Number of RTP bytes sent to the remote party.
        /// </summary>
        public uint OctetsSentCount { get; private set; }

        /// <summary>
        /// The last RTP sequence number sent by us.
        /// </summary>
        public ushort LastSeqNum { get; private set; }

        /// <summary>
        /// The last RTP timestamp sent by us.
        /// </summary>
        public uint LastRtpTimestampSent { get; private set; }

        /// <summary>
        /// The last NTP timestamp corresponding to the last RTP timestamp sent by us.
        /// </summary>
        public ulong LastNtpTimestampSent { get; private set; }

        /// <summary>
        /// The clock sender reports are stamped from, and that everything compared with their NTP timestamps,
        /// such as the round trip time, is measured on.
        /// </summary>
        internal NtpClock Clock { get; }

        /// <summary>
        /// The round trip time to the remote party, from the last reception report it sent for our packets
        /// (RFC 3550 section 6.4.1). Zero until measured.
        /// </summary>
        public TimeSpan RoundTripTime { get; private set; }

        /// <summary>
        /// Number of RTP packets received from the remote party.
        /// </summary>
        public uint PacketsReceivedCount { get; private set; }

        /// <summary>
        /// Number of RTP bytes received from the remote party.
        /// </summary>
        public uint OctetsReceivedCount { get; private set; }

        /// <summary>
        /// Unique common name field for use in SDES packets.
        /// </summary>
        public string Cname { get; private set; }

        /// <summary>
        /// The reception report to keep track of the RTP statistics
        /// from packets received from the remote call party.
        /// </summary>
        public ReceptionReport ReceptionReport { get; private set; }

        /// <summary>
        /// Indicates whether the RTCP session has been closed.
        /// An RTCP BYE request will typically trigger an close.
        /// </summary>
        public bool IsClosed { get; private set; } = false;

        /// <summary>
        /// Indicates the sample rate for RTP media data. This is the RTP clock rate used for the
        /// RTP timestamp in sender reports. It is also the rate interarrival jitter is measured
        /// at for received packets whose payload type has no clock rate set with
        /// <see cref="SetReceivePayloadClockRates"/>.
        /// </summary>
        public int PayloadSampleRateHz { get; set; } = 0;

        /// <summary>
        /// The RTP clock rate for each payload type that can be received, keyed by payload ID.
        /// The reference is replaced rather than the dictionary modified so the receive path
        /// can read it without locking.
        /// </summary>
        private Dictionary<int, int> m_receivePayloadClockRates = new Dictionary<int, int>();

        /// <summary>
        /// The RTP clock rate the previous received packet's arrival time was measured at. Zero
        /// means the NTP based fallback clock, -1 that no packet has been received yet.
        /// </summary>
        private int m_receiveClockRate = -1;

        /// <summary>
        /// Time to schedule the delivery of RTCP reports.
        /// </summary>
        private Timer m_rtcpReportTimer;

        private ReceptionReport m_receptionReport;
        private DateTime m_receptionReportLastPacketAt;     // Arrival time of the last packet from the reception report's source.
        private uint m_candidateSsrc;                       // A different SSRC that may be replacing the reception report's source.
        private int m_candidatePacketCount;                 // Packets in a row received from the candidate SSRC.
        private uint m_previousPacketsSentCount = 0;    // Used to track whether we have sent any packets since the last report was sent.
        private readonly object m_sentCountsLock = new object();
        private readonly object m_reportLock = new object();

        /// <summary>
        /// Event handler for sending RTCP reports.
        /// </summary>
        public event Action<SDPMediaTypesEnum, RTCPCompoundPacket> OnReportReadyToSend;

        /// <summary>
        /// Fires when the connection is classified as timed out due to not
        /// receiving any RTP or RTCP packets within the given period.
        /// </summary>
        public event Action<SDPMediaTypesEnum> OnTimeout;

        /// <summary>
        /// Default constructor.
        /// </summary>
        /// <param name="mediaType">The media type this reporting session will be measuring.</param>
        /// <param name="ssrc">The SSRC of the RTP stream being sent.</param>
        public RTCPSession(SDPMediaTypesEnum mediaType, uint ssrc)
            : this(mediaType, ssrc, null)
        { }

        /// <summary>
        /// Constructor that allows the CNAME to be supplied by the owning RTP session.
        /// </summary>
        /// <param name="mediaType">The media type this reporting session will be measuring.</param>
        /// <param name="ssrc">The SSRC of the RTP stream being sent.</param>
        /// <param name="cname">The CNAME to use in SDES reports. All the RTCP sessions belonging to
        /// one RTP session must use the same CNAME, it is what tells the remote party the streams
        /// share a wall clock and can therefore be synchronised with each other, see RFC3550
        /// section 6.5.1. If not supplied a CNAME unique to this reporting session is generated,
        /// which means the stream cannot be synchronised against any other stream.</param>
        public RTCPSession(SDPMediaTypesEnum mediaType, uint ssrc, string cname)
            : this(mediaType, ssrc, cname, null)
        { }

        /// <summary>
        /// Constructor that allows the CNAME and the wall clock to be supplied by the owning RTP session.
        /// </summary>
        /// <param name="mediaType">The media type this reporting session will be measuring.</param>
        /// <param name="ssrc">The SSRC of the RTP stream being sent.</param>
        /// <param name="cname">The CNAME to use in SDES reports, see <see cref="RTCPSession(SDPMediaTypesEnum, uint, string)"/>.</param>
        /// <param name="clock">The clock to stamp sender reports from. All the RTCP sessions belonging to one
        /// RTP session must share one, for the same reason they share a CNAME. If null the reporting session
        /// gets a clock of its own.</param>
        internal RTCPSession(SDPMediaTypesEnum mediaType, uint ssrc, string cname, NtpClock clock)
        {
            MediaType = mediaType;
            Ssrc = ssrc;
            CreatedAt = DateTime.Now;
            Cname = string.IsNullOrWhiteSpace(cname) ? Guid.NewGuid().ToString() : cname;
            Clock = clock ?? new NtpClock();
        }

        public void Start()
        {
            if (StartedAt != DateTime.MinValue)
            {
                logger.LogWarning("Start was called on RTCP session for {CNameOrSsrc} but it has already been started.", !string.IsNullOrWhiteSpace(Cname) ? Cname : Ssrc.ToString());
            }
            else
            {
                logger.LogDebug("Starting RTCP session for {CNameOrSsrc}.", !string.IsNullOrWhiteSpace(Cname) ? Cname : Ssrc.ToString());

                StartedAt = DateTime.Now;
                m_quietSince = Stopwatch.GetTimestamp();

                // Schedule an immediate sender report.
                var interval = GetNextRtcpInterval(RTCP_MINIMUM_REPORT_PERIOD_MILLISECONDS);
            m_rtcpReportTimer = new Timer(SendReportTimerCallback);
            m_rtcpReportTimer.Change(interval, Timeout.Infinite);
            }
        }

        public void Close(string reason)
        {
            if (!IsClosed)
            {
                IsClosed = true;
                m_rtcpReportTimer?.Dispose();

                var byeReport = GetRtcpReport();
                byeReport.Bye = new RTCPBye(Ssrc, reason);
                OnReportReadyToSend?.Invoke(MediaType, byeReport);
            }
        }

        /// <summary>
        /// Event handler for an RTP packet being received by the RTP session.
        /// Used for measuring transmission statistics.
        /// </summary>
        public void RecordRtpPacketReceived(RTPPacket rtpPacket)
        {
            RecordRtpPacketReceived(rtpPacket, isEvent: false);
        }

        /// <param name="isEvent">Whether it's a telephone event packet. All those of an event have the timestamp at which
        /// it started, so their arrival times say nothing about jitter.</param>
        internal void RecordRtpPacketReceived(RTPPacket rtpPacket, bool isEvent)
        {
            var receivedTime = rtpPacket.Header.ReceivedTime;
            RecordRtpPacketReceived(rtpPacket, receivedTime != default ? receivedTime : DateTime.Now, isEvent);
        }

        /// <summary>
        /// Sets the RTP clock rate of each payload type that can be received. RFC3550 section
        /// 6.4.1 measures interarrival jitter in the units of the received packets' RTP
        /// timestamps, and the two parties to a call do not have to send the same codec. For
        /// example one party can send Opus, with a 48kHz RTP clock, while the other sends G722,
        /// with an 8kHz RTP clock. The arrival time of each received packet is therefore measured
        /// at the clock rate of that packet's payload type.
        /// </summary>
        /// <param name="clockRates">The RTP clock rate for each payload ID. Payload types that
        /// are not the stream's media clock, such as telephone events, should be left out.
        /// Packets with a payload type not in the map are measured at the clock rate of the
        /// previous packet, or <see cref="PayloadSampleRateHz"/> if there has not been one.</param>
        public void SetReceivePayloadClockRates(IDictionary<int, int> clockRates)
        {
            m_receivePayloadClockRates = clockRates == null
                ? new Dictionary<int, int>()
                : clockRates.Where(entry => entry.Value > 0).ToDictionary(entry => entry.Key, entry => entry.Value);
        }

        /// <summary>
        /// Records an RTP packet received at a specific time. Split out so the arrival time can
        /// be controlled by tests.
        /// </summary>
        internal void RecordRtpPacketReceived(RTPPacket rtpPacket, DateTime arrivalTime, bool isEvent = false)
        {
            RecordActivity();
            PacketsReceivedCount++;
            OctetsReceivedCount += rtpPacket.GetPayloadLength();

            uint ssrc = rtpPacket.Header.SyncSource;

            // The field is read once because an RTCP BYE arriving on another thread can null it,
            // see RemoveReceptionReport.
            var receptionReport = m_receptionReport;

            if (receptionReport == null)
            {
                receptionReport = new ReceptionReport(ssrc);
                m_receptionReport = receptionReport;
            }
            else if (receptionReport.SSRC != ssrc && !IsReplacingReceptionReportSource(ref receptionReport, ssrc, arrivalTime))
            {
                // The packet is from a different source than the one being reported on. Mixing
                // its sequence numbers and timestamps into the report would corrupt it.
                return;
            }

            m_receptionReportLastPacketAt = arrivalTime;
            m_candidatePacketCount = 0;

            var clockRate = GetReceiveClockRate(rtpPacket.Header.PayloadType);

            if (clockRate != m_receiveClockRate)
            {
                // The arrival times are about to be measured in different units to the previous
                // packet's, and the RTP timestamps will usually change units too, so the previous
                // packet's transit time cannot be compared with this one's.
                receptionReport.ResetJitterTransit();
                m_receiveClockRate = clockRate;
            }

            var arrivalTimestamp = clockRate == 0 ? DateTimeToNtpTimestamp32(arrivalTime) : SecondsToRtpUnits((arrivalTime - CreatedAt).TotalSeconds, clockRate);
            receptionReport.RtpPacketReceived(rtpPacket.Header.SequenceNumber, rtpPacket.Header.Timestamp, arrivalTimestamp, measureJitter: !isEvent);
        }

        /// <summary>
        /// Records that something was received from the remote party, which keeps the session from timing out.
        /// </summary>
        private void RecordActivity()
        {
            LastActivityAt = DateTime.Now;
            RestartNoActivityTimeout();
        }

        /// <summary>
        /// Starts counting the quiet time again, for example once the call is no longer on hold.
        /// </summary>
        internal void RestartNoActivityTimeout()
        {
            m_quietSince = Stopwatch.GetTimestamp();
            IsTimedOut = false;
        }

        /// <summary>
        /// Checks whether an RTP packet from a different SSRC to the reception report's source
        /// means the remote party has changed, for example when the RTP session is reused for
        /// a transferred call, and if so replaces the reception report with one for the new
        /// SSRC. Without this the receiver reports would keep describing a source that has
        /// stopped and never list the new one, which can lead the remote party to decide its
        /// media is not being received. The source is only replaced once it has gone quiet and
        /// the new SSRC has sent a few packets in a row, so interleaved sources cannot make the
        /// report flip-flop between them.
        /// </summary>
        /// <param name="receptionReport">The current reception report. Set to the new one if it
        /// is replaced.</param>
        /// <param name="ssrc">The SSRC of the received packet.</param>
        /// <param name="arrivalTime">The time the packet was received.</param>
        /// <returns>True if the reception report was replaced with one for the new SSRC.</returns>
        private bool IsReplacingReceptionReportSource(ref ReceptionReport receptionReport, uint ssrc, DateTime arrivalTime)
        {
            if (ssrc != m_candidateSsrc || m_candidatePacketCount == 0)
            {
                m_candidateSsrc = ssrc;
                m_candidatePacketCount = 0;
            }

            m_candidatePacketCount++;

            if (m_candidatePacketCount < RECEPTION_REPORT_NEW_SOURCE_MIN_PACKETS ||
                (arrivalTime - m_receptionReportLastPacketAt).TotalMilliseconds < RECEPTION_REPORT_SOURCE_QUIET_MILLISECONDS)
            {
                return false;
            }

            logger.LogDebug("RTCP session for {MediaType} switching reception report from remote ssrc {OldSsrc} to {NewSsrc}.",
                MediaType, receptionReport.SSRC, ssrc);

            receptionReport = new ReceptionReport(ssrc);
            m_receptionReport = receptionReport;
            return true;
        }

        /// <summary>
        /// Gets the RTP clock rate to measure a received packet's arrival time at.
        /// </summary>
        /// <param name="payloadType">The payload type of the received packet.</param>
        /// <returns>The RTP clock rate, or zero if none is known.</returns>
        private int GetReceiveClockRate(int payloadType)
        {
            if (m_receivePayloadClockRates.TryGetValue(payloadType, out var clockRate))
            {
                return clockRate;
            }

            // A payload type without its own media clock, such as a telephone event, stays on
            // the clock of the media it is interleaved with rather than resetting the jitter.
            return m_receiveClockRate > 0 ? m_receiveClockRate : Math.Max(PayloadSampleRateHz, 0);
        }

        /// <summary>
        /// Gets the NTP timestamp, on the remote party's clock, of an RTP timestamp from the source being reported
        /// on, from the last sender report that source sent (RFC 3550 section 6.4.1).
        /// </summary>
        /// <param name="rtpTimestamp">The RTP timestamp of a packet from the source.</param>
        /// <param name="ntpTimestamp">The NTP timestamp, or 0 if there isn't one.</param>
        /// <returns>True if there was a sender report from the source and a clock rate to measure the RTP timestamp
        /// at: the rate of the last media packet received, or <see cref="PayloadSampleRateHz"/> before one.</returns>
        internal bool TryGetRemoteNtpTimestamp(uint rtpTimestamp, out ulong ntpTimestamp)
        {
            ntpTimestamp = 0;

            var senderReport = m_receptionReport?.LastSenderReport;
            var receiveClockRate = m_receiveClockRate;
            var clockRate = receiveClockRate > 0 ? receiveClockRate : PayloadSampleRateHz;

            if (senderReport == null || clockRate <= 0)
            {
                return false;
            }

            var pair = new TimestampPair { NtpTimestamp = senderReport.SenderNtpTimestamp, RtpTimestamp = senderReport.SenderRtpTimestamp };
            ntpTimestamp = Ntp64Timestamp.InterpolateNtpTime(pair, rtpTimestamp, clockRate);
            return true;
        }

        /// <summary>
        /// Removes the reception report when the remote party indicates no more RTP packets
        /// for that SSRC will be received by sending an RTCP BYE.
        /// </summary>
        /// <param name="ssrc">The SSRC of the reception report being closed. Typically this
        /// should be the SSRC received in the RTCP BYE.</param>
        public void RemoveReceptionReport(uint ssrc)
        {
            // This is called from the RTCP receive path while the RTP receive path, the report
            // timer and Close can all be using the reception report. They each read the field
            // once into a local, so nulling it here cannot leave them holding null. The compare
            // exchange only removes the report that was checked, not one the RTP receive path
            // has just replaced it with for a new source.
            var receptionReport = m_receptionReport;

            if (receptionReport != null && receptionReport.SSRC == ssrc &&
                Interlocked.CompareExchange(ref m_receptionReport, null, receptionReport) == receptionReport)
            {
                logger.LogDebug("RTCP session removing reception report for remote ssrc {Ssrc}.", ssrc);
            }
        }

        /// <summary>
        /// Event handler for an RTP packet being sent by the RTP session.
        /// Used for measuring transmission statistics.
        /// </summary>
        public void RecordRtpPacketSend(RTPPacket rtpPacket)
        {
            RecordRtpPacketSend(rtpPacket.Header.SequenceNumber, rtpPacket.Header.Timestamp, rtpPacket.GetPayloadLength());
        }

        /// <summary>
        /// Records an RTP packet having been sent, from the header fields and payload length the statistics need, for
        /// senders that build the packet straight into its wire buffer without an <see cref="RTPPacket"/>.
        /// </summary>
        /// <param name="sequenceNumber">The packet's sequence number.</param>
        /// <param name="timestamp">The packet's RTP timestamp.</param>
        /// <param name="payloadLength">The packet's payload length.</param>
        /// <param name="sampledAtNtp">When the media the RTP timestamp stands for was captured, if that's known, on
        /// <see cref="Clock"/>. The sender reports pair the RTP timestamp with this time rather than the time the
        /// packet was sent, so a frame that took a while to encode isn't placed that much later. Null to pair it with
        /// the time the packet was sent.</param>
        internal void RecordRtpPacketSend(ushort sequenceNumber, uint timestamp, uint payloadLength, ulong? sampledAtNtp = null)
        {
            if(StartedAt == DateTime.MinValue)
            {
                Start();
            }

            lock (m_sentCountsLock)
            {
                PacketsSentCount++;
                OctetsSentCount += payloadLength;
            }

            LastSeqNum = sequenceNumber;
            LastRtpTimestampSent = timestamp;
            LastNtpTimestampSent = sampledAtNtp ?? Clock.NowNtp;
        }

        /// <summary>
        /// Records an RTP packet having been sent again. It counts towards the sender report totals but, being
        /// older, does not change the RTP timestamp sender reports pair with the current time.
        /// </summary>
        internal void RecordRtpPacketResend(uint payloadLength)
        {
            lock (m_sentCountsLock)
            {
                PacketsSentCount++;
                OctetsSentCount += payloadLength;
            }
        }

        /// <summary>
        /// Updates the round trip time from a reception report the remote party sent about our packets
        /// (RFC 3550 section 6.4.1). Reports about other SSRCs, or that echo no sender report, are ignored.
        /// </summary>
        internal void UpdateRoundTripTime(ReceptionReportSample receptionReport)
        {
            if (receptionReport.SSRC == Ssrc && receptionReport.LastSenderReportTimestamp != 0)
            {
                // The last sender report timestamp the remote party echoes is one of ours, so it's on our clock.
                int roundTrip = unchecked((int)(Clock.NowNtp32 - receptionReport.LastSenderReportTimestamp - receptionReport.DelaySinceLastSenderReport));
                if (roundTrip >= 0)
                {
                    RoundTripTime = TimeSpan.FromSeconds(roundTrip / NTP_TIMESTAMP32_UNITS_PER_SECOND);
                }
            }
        }

        /// <summary>
        /// Event handler for an RTCP packet being received from the remote party.
        /// </summary>
        /// <param name="remoteEndPoint">The end point the packet was received from.</param>
        /// <param name="rtcpCompoundPacket">The data received.</param>
        public void ReportReceived(IPEndPoint remoteEndPoint, RTCPCompoundPacket rtcpCompoundPacket)
        {
            try
            {
                if (StartedAt == DateTime.MinValue)
                {
                    Start();
                }

                RecordActivity();

                if (rtcpCompoundPacket != null)
                {
                    var receptionReport = m_receptionReport;
                    var senderReport = rtcpCompoundPacket.SenderReport;

                    // The last sender report time is per source (RFC 3550 section 6.4.1). A packet can
                    // reach this session by its reception reports or feedback while its sender report
                    // is from a source this session doesn't receive, for example one whose first RTP
                    // packet hasn't arrived yet.
                    if (senderReport != null && receptionReport != null && senderReport.SSRC == receptionReport.SSRC)
                    {
                        receptionReport.RtcpSenderReportReceived(senderReport.NtpTimestamp, senderReport.RtpTimestamp, Clock.NowNtp32);
                    }

                    // TODO: Apply information from report.
                    //if (rtcpCompoundPacket.SenderReport != null)
                    //{
                    //    if (m_receptionReport == null)
                    //    {
                    //        m_receptionReport = new ReceptionReport(rtcpCompoundPacket.SenderReport.SSRC);
                    //    }

                    //    m_receptionReport.RtcpSenderReportReceived(rtcpCompoundPacket.SenderReport.NtpTimestamp);

                    //    var sr = rtcpCompoundPacket.SenderReport;
                    //}

                    //if (rtcpCompoundPacket.ReceiverReport != null)
                    //{
                    //    var rr = rtcpCompoundPacket.ReceiverReport.ReceptionReports.First();
                    //}
                }
            }
            catch (Exception excp)
            {
                logger.LogError(excp, "Exception RTCPSession.ReportReceived. {ErrorMessage}", excp.Message);
            }
        }

        /// <summary>
        /// Raises <see cref="OnTimeout"/>, once, if nothing has been received for longer than
        /// <see cref="NoActivityTimeoutMilliseconds"/>: since the last RTP or RTCP packet or, if
        /// there hasn't been one, since the session started.
        /// </summary>
        /// <param name="quietFor">How long nothing has been received for, <see cref="QuietFor"/>.</param>
        internal void CheckNoActivityTimeout(TimeSpan quietFor)
        {
            if (NoActivityTimeoutMilliseconds <= 0 || IsTimedOut)
            {
                return;
            }

            if (quietFor.TotalMilliseconds > NoActivityTimeoutMilliseconds)
            {
                logger.LogWarning("RTCP session for local ssrc {Ssrc} has not had any activity for over {NoActivityTimeoutSeconds} seconds.", Ssrc, NoActivityTimeoutMilliseconds / 1000);
                IsTimedOut = true;

                OnTimeout?.Invoke(MediaType);
            }
        }

        /// <summary>
        /// Callback function for the RTCP report timer.
        /// </summary>
        /// <param name="stateInfo">Not used.</param>
        private void SendReportTimerCallback(Object stateInfo)
        {
            try
            {
                if (!IsClosed)
                {
                    lock (m_rtcpReportTimer)
                    {
                        CheckNoActivityTimeout(QuietFor);

                        //logger.LogDebug("SendRtcpSenderReport ssrc {Ssrc}, last seqnum {LastSeqNum}, pkts {PacketsSentCount}, bytes {OctetsSentCount}", Ssrc, LastSeqNum, PacketsSentCount, OctetsSentCount);

                        var report = GetRtcpReport();

                        OnReportReadyToSend?.Invoke(MediaType, report);

                        m_previousPacketsSentCount = PacketsSentCount;

                        var interval = GetNextRtcpInterval(RTCP_MINIMUM_REPORT_PERIOD_MILLISECONDS);
                        if (m_rtcpReportTimer == null)
                        {
                            m_rtcpReportTimer = new Timer(SendReportTimerCallback);
                            m_rtcpReportTimer.Change(interval, Timeout.Infinite);
                        }
                        else
                        {
                            m_rtcpReportTimer?.Change(interval, Timeout.Infinite);
                        }
                    }
                }
            }
            catch (ObjectDisposedException) // The RTP socket can disappear between the null check and the report send.
            {
                m_rtcpReportTimer?.Dispose();
            }
            catch (Exception excp)
            {
                // RTCP reports are not critical enough to bubble the exception up to the application.
                logger.LogError(excp, "Exception SendReportTimerCallback. {ErrorMessage}", excp.Message);
                m_rtcpReportTimer?.Dispose();
            }
        }

        /// <summary>
        /// Gets the RTCP compound packet containing the RTCP reports we send.
        /// </summary>
        /// <returns>An RTCP compound packet.</returns>
        public RTCPCompoundPacket GetRtcpReport()
        {
            // The report timer and the loss feedback the stream sends between reports (RFC 4585 section 3.1)
            // both take a reception report sample, which moves the interval its fraction lost is measured over.
            lock (m_reportLock)
            {
                return GetRtcpReportLocked();
            }
        }

        private RTCPCompoundPacket GetRtcpReportLocked()
        {
            var ntcTime = Clock.NowNtp;

            // Read once: an RTCP BYE received while the report is being built, for example while
            // both parties are closing, nulls the field, see RemoveReceptionReport.
            var receptionReport = m_receptionReport;
            ReceptionReportSample rr = receptionReport?.GetSample(To32Bit(ntcTime));
            var sdesReport = new RTCPSDesReport(Ssrc, Cname);

            if (PacketsSentCount > m_previousPacketsSentCount)
            {
                // If we have sent a packet since the last report then we send an RTCP Sender Report.
                var senderReport = new RTCPSenderReport(Ssrc, ntcTime, GetSenderReportRtpTimestamp(ntcTime), PacketsSentCount, OctetsSentCount, (rr != null) ? new List<ReceptionReportSample> { rr } : null);
                return new RTCPCompoundPacket(senderReport, sdesReport);
            }
            else
            {
                // If we have NOT sent a packet since the last report then we send an RTCP Receiver Report.
                if (rr != null)
                {
                    var receiverReport = new RTCPReceiverReport(Ssrc, new List<ReceptionReportSample> { rr });
                    return new RTCPCompoundPacket(receiverReport, sdesReport);
                }
                else
                {
                    var receiverReport = new RTCPReceiverReport(Ssrc, null);
                    return new RTCPCompoundPacket(receiverReport, sdesReport);
                }
            }
        }

        /// <summary>
        /// Gets the RTP timestamp to place in a sender report alongside the supplied NTP timestamp.
        /// </summary>
        /// <remarks>
        /// RFC3550 section 6.4.1 requires the sender report's RTP timestamp to correspond to the
        /// same instant as its NTP timestamp, and notes that "in most cases this timestamp will not
        /// be equal to the RTP timestamp in any adjacent data packet. Rather, it MUST be calculated
        /// from the corresponding NTP timestamp using the relationship between the RTP timestamp
        /// counter and real time". The last timestamp sent is therefore extrapolated forward to the
        /// report instant using the RTP clock rate. Without this the pair is out by however long it
        /// has been since the last packet was sent, which is what a receiver's estimate of the
        /// sender's wall clock, and hence any synchronisation against another stream, is out by.
        /// 
        /// The duration based send methods only move the RTP timestamp on as media is sent, which
        /// after a pause in sending would leave the extrapolated report ahead of the packets that
        /// follow it. They move the timestamp on by the length of the pause instead, see
        /// <see cref="RtpSendTimeline"/>, so the packets after it agree with the report.
        /// </remarks>
        /// <param name="ntpReportTimestamp">The NTP timestamp being placed in the report.</param>
        /// <returns>The RTP timestamp corresponding to <paramref name="ntpReportTimestamp"/>.</returns>
        private uint GetSenderReportRtpTimestamp(ulong ntpReportTimestamp)
        {
            if (PayloadSampleRateHz <= 0 || LastNtpTimestampSent == 0)
            {
                // The RTP clock rate is not known, or nothing has been sent yet, so there is no
                // relationship available to extrapolate with.
                return LastRtpTimestampSent;
            }

            var elapsedSeconds = Ntp64Timestamp.GetElapsedSeconds(LastNtpTimestampSent, ntpReportTimestamp);

            if (double.IsNaN(elapsedSeconds) || elapsedSeconds <= 0)
            {
                // The clock went backwards, or the NTP era rolled over between the two timestamps.
                return LastRtpTimestampSent;
            }

            // The RTP timestamp is a 32 bit counter that is expected to wrap.
            return unchecked(LastRtpTimestampSent + SecondsToRtpUnits(elapsedSeconds));
        }

        /// <summary>
        /// Converts a number of seconds to RTP timestamp units at this session's RTP clock rate.
        /// </summary>
        /// <param name="seconds">The number of seconds to convert.</param>
        /// <returns>The equivalent number of RTP timestamp units, reduced into the 32 bit RTP
        /// timestamp space. A 90kHz clock only takes about 13 hours to exhaust that space, and
        /// casting a double that is outside a uint's range to uint has no defined result, so the
        /// reduction has to happen before the conversion rather than after it. Zero is returned
        /// for anything that is not a positive number of seconds, NaN included, so that the
        /// conversion below is only ever reached with a value it is defined for.</returns>
        private uint SecondsToRtpUnits(double seconds) => SecondsToRtpUnits(seconds, PayloadSampleRateHz);

        /// <summary>
        /// Converts a number of seconds to RTP timestamp units at the given RTP clock rate, see
        /// <see cref="SecondsToRtpUnits(double)"/>.
        /// </summary>
        private static uint SecondsToRtpUnits(double seconds, int clockRate)
        {
            if (double.IsNaN(seconds) || seconds <= 0)
            {
                return 0;
            }

            return (uint)(long)((seconds * clockRate) % 4294967296.0);
        }

        /// <summary>
        /// Gets a pseudo-randomised interval for the next RTCP report period.
        /// </summary>
        /// <param name="baseInterval">The base report interval to randomise.</param>
        /// <returns>A value in milliseconds to use for the next RTCP report interval.</returns>
        private int GetNextRtcpInterval(int baseInterval)
        {
            return Crypto.GetRandomInt((int)(RTCP_INTERVAL_LOW_RANDOMISATION_FACTOR * baseInterval),
                (int)(RTCP_INTERVAL_HIGH_RANDOMISATION_FACTOR * baseInterval));
        }

        public static uint To32Bit(ulong ntpTime) => (uint)((ntpTime >> 16) & 0xFFFFFFFF);

        public static uint DateTimeToNtpTimestamp32(DateTime value) { return (uint)((DateTimeToNtpTimestamp(value) >> 16) & 0xFFFFFFFF); }

        /// <summary>
        /// Converts specified DateTime value to long NTP time.
        /// </summary>
        /// <param name="value">DateTime value to convert. This value must be in local time.</param>
        /// <returns>Returns NTP value.</returns>
        /// <notes>
        /// Wallclock time (absolute date and time) is represented using the
        /// timestamp format of the Network Time Protocol (NPT), which is in
        /// seconds relative to 0h UTC on 1 January 1900 [4].  The full
        /// resolution NPT timestamp is a 64-bit unsigned fixed-point number with
        /// the integer part in the first 32 bits and the fractional part in the
        /// last 32 bits. In some fields where a more compact representation is
        /// appropriate, only the middle 32 bits are used; that is, the low 16
        /// bits of the integer part and the high 16 bits of the fractional part.
        /// The high 16 bits of the integer part must be determined independently.
        /// </notes>
        public static ulong DateTimeToNtpTimestamp(DateTime value)
        {
            DateTime baseDate = value >= UtcEpoch2036 ? UtcEpoch2036 : UtcEpoch1900;

            TimeSpan elapsedTime = value > baseDate ? value.ToUniversalTime() - baseDate.ToUniversalTime() : baseDate.ToUniversalTime() - value.ToUniversalTime();

            var seconds = elapsedTime.TotalSeconds;
            return ((ulong)seconds << 32) | (ulong)((seconds - (ulong)seconds) * ((ulong)1 << 32));
        }
    }
}
