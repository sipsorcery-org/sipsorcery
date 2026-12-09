//-----------------------------------------------------------------------------
// Filename: RTCPSessionNoActivityTimeoutUnitTest.cs
//
// Description: Unit tests for the RTCP session timing out when nothing has been
// received from the remote party for its no activity timeout.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Threading;
using Xunit;

namespace SIPSorcery.Net.UnitTests;

[Trait("Category", "unit")]
public class RTCPSessionNoActivityTimeoutUnitTest
{
    private const uint LOCAL_SSRC = 0x33333333;

    private static RTPPacket ReceivedPacket() => new RTPPacket(10)
    {
        Header = new RTPHeader { SyncSource = 5678, PayloadType = 0, SequenceNumber = 1, Timestamp = 160 }
    };

    /// <summary>
    /// With the default timeout the session times out once nothing has been received for over
    /// 30 seconds, and raises OnTimeout only the once. Another packet ends the timed out state.
    /// </summary>
    [Fact]
    public void TimesOutAfterDefaultTimeout()
    {
        var session = new RTCPSession(SDPMediaTypesEnum.audio, LOCAL_SSRC);
        int timeouts = 0;
        session.OnTimeout += (mediaType) => timeouts++;

        session.RecordRtpPacketReceived(ReceivedPacket(), DateTime.Now);
        var lastActivity = session.LastActivityAt;

        session.CheckNoActivityTimeout(lastActivity.AddSeconds(29));
        Assert.False(session.IsTimedOut);

        session.CheckNoActivityTimeout(lastActivity.AddSeconds(31));
        session.CheckNoActivityTimeout(lastActivity.AddSeconds(36));
        Assert.True(session.IsTimedOut);
        Assert.Equal(1, timeouts);

        session.RecordRtpPacketReceived(ReceivedPacket(), DateTime.Now);
        Assert.False(session.IsTimedOut);
    }

    /// <summary>
    /// A no activity timeout of zero or less means the session never times out, rather than
    /// timing out at the first check.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(Timeout.Infinite)]
    public void NeverTimesOutWhenTimeoutIsZeroOrLess(int noActivityTimeoutMilliseconds)
    {
        var session = new RTCPSession(SDPMediaTypesEnum.audio, LOCAL_SSRC);
        session.NoActivityTimeoutMilliseconds = noActivityTimeoutMilliseconds;
        bool timedOut = false;
        session.OnTimeout += (mediaType) => timedOut = true;

        session.RecordRtpPacketReceived(ReceivedPacket(), DateTime.Now);

        session.CheckNoActivityTimeout(session.LastActivityAt.AddMilliseconds(1));
        session.CheckNoActivityTimeout(session.LastActivityAt.AddDays(1));

        Assert.False(session.IsTimedOut);
        Assert.False(timedOut);
    }

    /// <summary>
    /// A session that has never received anything times out counting from when it started.
    /// </summary>
    [Fact]
    public void TimesOutFromStartWhenNothingReceived()
    {
        var session = new RTCPSession(SDPMediaTypesEnum.audio, LOCAL_SSRC);
        session.NoActivityTimeoutMilliseconds = 10000;

        try
        {
            session.Start();

            session.CheckNoActivityTimeout(session.StartedAt.AddSeconds(9));
            Assert.False(session.IsTimedOut);

            session.CheckNoActivityTimeout(session.StartedAt.AddSeconds(11));
            Assert.True(session.IsTimedOut);
        }
        finally
        {
            session.Close(null);
        }
    }
}
