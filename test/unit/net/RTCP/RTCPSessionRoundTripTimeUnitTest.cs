//-----------------------------------------------------------------------------
// Filename: RTCPSessionRoundTripTimeUnitTest.cs
//
// Description: Unit tests for the round trip time an RTCP session measures
// from the reception reports it receives.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;
using Xunit;

namespace SIPSorcery.Net.UnitTests;

[Trait("Category", "unit")]
public class RTCPSessionRoundTripTimeUnitTest
{
    private const uint LOCAL_SSRC = 0x22222222;
    private const double NTP_TIMESTAMP32_UNITS_PER_SECOND = 65536;
    private static readonly TimeSpan SenderReportAge = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ReceiverDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan TruncationTolerance = TimeSpan.FromMilliseconds(1);

    private static ReceptionReportSample ReceptionReport(uint ssrc, uint lastSenderReport, uint delaySinceLastSenderReport) =>
        new(ssrc, 0, 0, 0, 0, lastSenderReport, delaySinceLastSenderReport);

    /// <summary>
    /// The round trip time is the time since the sender report a reception report for our SSRC echoes, less
    /// the time the remote party held it (RFC 3550 section 6.4.1). Reports for other SSRCs, or that echo no
    /// sender report, are ignored.
    /// </summary>
    [Fact]
    public void MeasuresRoundTripTimeFromReceptionReports()
    {
        // A clock that stands still: the system time moves in steps of up to 15.6 ms on .NET Framework.
        var clock = new NtpClock(() => 0, 1, DateTime.UtcNow);
        var session = new RTCPSession(SDPMediaTypesEnum.video, LOCAL_SSRC, null, clock);
        uint lastSenderReport = clock.NowNtp32 - (uint)(SenderReportAge.TotalSeconds * NTP_TIMESTAMP32_UNITS_PER_SECOND);
        uint delay = (uint)(ReceiverDelay.TotalSeconds * NTP_TIMESTAMP32_UNITS_PER_SECOND);

        session.UpdateRoundTripTime(ReceptionReport(LOCAL_SSRC + 1, lastSenderReport, delay));
        session.UpdateRoundTripTime(ReceptionReport(LOCAL_SSRC, 0, 0));
        Assert.Equal(TimeSpan.Zero, session.RoundTripTime);

        session.UpdateRoundTripTime(ReceptionReport(LOCAL_SSRC, lastSenderReport, delay));
        Assert.InRange(session.RoundTripTime, SenderReportAge - ReceiverDelay - TruncationTolerance, SenderReportAge - ReceiverDelay + TruncationTolerance);
    }

    /// <summary>
    /// The reception report we send echoes the last sender report from the source it's about, so that
    /// source's sender can measure the round trip time (RFC 3550 section 6.4.1). A sender report from
    /// another source, which can reach the session by its reception reports, is not echoed.
    /// </summary>
    [Fact]
    public void EchoesOnlyTheReceivedSourcesSenderReport()
    {
        const uint REMOTE_SSRC = 0x33333333;
        var session = new RTCPSession(SDPMediaTypesEnum.video, LOCAL_SSRC);
        try
        {
            var rtp = new RTPPacket(10);
            rtp.Header.SyncSource = REMOTE_SSRC;
            rtp.Header.SequenceNumber = 1;
            session.RecordRtpPacketReceived(rtp);

            ulong ntpTimestamp = RTCPSession.DateTimeToNtpTimestamp(DateTime.Now);
            var remoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5005);

            session.ReportReceived(remoteEndPoint, SenderReport(REMOTE_SSRC + 1, ntpTimestamp));
            Assert.Equal(0u, EchoedSenderReport(session));

            session.ReportReceived(remoteEndPoint, SenderReport(REMOTE_SSRC, ntpTimestamp));
            Assert.Equal((uint)((ntpTimestamp >> 16) & 0xFFFFFFFF), EchoedSenderReport(session));
        }
        finally
        {
            session.Close(null);
        }
    }

    private static RTCPCompoundPacket SenderReport(uint ssrc, ulong ntpTimestamp) =>
        new(new RTCPSenderReport(ssrc, ntpTimestamp, 0, 1, 10, null), new RTCPSDesReport(ssrc, "remote"));

    private static uint EchoedSenderReport(RTCPSession session) =>
        Assert.Single(session.GetRtcpReport().ReceiverReport.ReceptionReports).LastSenderReportTimestamp;
}
