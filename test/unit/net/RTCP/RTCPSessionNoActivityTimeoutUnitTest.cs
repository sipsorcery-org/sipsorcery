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
using System.Collections.Generic;
using System.Net;
using System.Threading;
using SIPSorceryMedia.Abstractions;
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

        session.CheckNoActivityTimeout(TimeSpan.FromSeconds(29));
        Assert.False(session.IsTimedOut);

        session.CheckNoActivityTimeout(TimeSpan.FromSeconds(31));
        session.CheckNoActivityTimeout(TimeSpan.FromSeconds(36));
        Assert.True(session.IsTimedOut);
        Assert.Equal(1, timeouts);

        session.RecordRtpPacketReceived(ReceivedPacket(), DateTime.Now);
        Assert.False(session.IsTimedOut);

        // So does the end of a hold, after which the session can time out again.
        session.CheckNoActivityTimeout(TimeSpan.FromSeconds(31));
        session.RestartNoActivityTimeout();
        Assert.False(session.IsTimedOut);
        session.CheckNoActivityTimeout(TimeSpan.FromSeconds(31));
        Assert.Equal(3, timeouts);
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

        session.CheckNoActivityTimeout(TimeSpan.FromMilliseconds(1));
        session.CheckNoActivityTimeout(TimeSpan.FromDays(1));

        Assert.False(session.IsTimedOut);
        Assert.False(timedOut);
    }

    /// <summary>
    /// A session that has never received anything times out counting from when it started, and the count starts again
    /// with each packet. The times reported by packets, which follow the system clock, don't matter to it.
    /// </summary>
    [Fact]
    public void QuietTimeCountsFromStartAndFromEachPacket()
    {
        var session = new RTCPSession(SDPMediaTypesEnum.audio, LOCAL_SSRC);
        session.NoActivityTimeoutMilliseconds = 10000;

        try
        {
            session.Start();
            Assert.InRange(session.QuietFor, TimeSpan.Zero, TimeSpan.FromSeconds(5));

            session.CheckNoActivityTimeout(TimeSpan.FromSeconds(9));
            Assert.False(session.IsTimedOut);

            session.CheckNoActivityTimeout(TimeSpan.FromSeconds(11));
            Assert.True(session.IsTimedOut);

            Thread.Sleep(30);
            var quietSinceStart = session.QuietFor;
            session.RecordRtpPacketReceived(ReceivedPacket(), DateTime.Now.AddHours(-1));
            Assert.True(session.QuietFor < quietSinceStart);
            Assert.False(session.IsTimedOut);
        }
        finally
        {
            session.Close(null);
        }
    }

    /// <summary>
    /// Comfort noise (payload type 13) that was never negotiated has no format here, so it's dropped, but it shows that
    /// the remote party is still there.
    /// </summary>
    [Fact]
    public void PacketWithUnknownPayloadTypeIsActivity()
    {
        var formats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA) };
        var session = new RTCPSession(SDPMediaTypesEnum.audio, LOCAL_SSRC);
        var stream = new AudioStream(new RtpSessionConfig(), 0)
        {
            LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, formats, MediaStreamStatusEnum.SendRecv),
            RtcpSession = session
        };
        bool delivered = false;
        stream.OnRtpPacketReceivedByIndex += (index, remoteEndPoint, mediaType, packet) => delivered = true;

        session.CheckNoActivityTimeout(TimeSpan.FromSeconds(31));
        Assert.True(session.IsTimedOut);

        var comfortNoise = new RTPPacket(1);
        comfortNoise.Header.PayloadType = 13;
        byte[] buffer = comfortNoise.GetBytes();
        stream.OnReceiveRTPPacket(new RTPHeader(buffer), 0, new IPEndPoint(IPAddress.Loopback, 5004), buffer);

        Assert.False(delivered);
        Assert.False(session.IsTimedOut);
    }
}
