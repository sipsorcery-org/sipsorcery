//-----------------------------------------------------------------------------
// Filename: RtpLossFeedbackUnitTest.cs
//
// Description: Unit tests for the pieces a receiver's loss feedback is built
// from: generic NACKs (RFC 4585) and where they go in a compound RTCP packet,
// the tracking of missing packets, packets that are all padding (RFC 3550),
// and telling a key frame's packets apart.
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

namespace SIPSorcery.Net.UnitTests;

[Trait("Category", "unit")]
public class RtpLossFeedbackUnitTest
{
    private const uint SENDER_SSRC = 0x01020304;
    private const uint MEDIA_SSRC = 0x0a0b0c0d;

    /// <summary>
    /// Lost packets are packed into as few FCI entries as fit: each entry names one and, in its bitmask, which of
    /// the 16 after it are lost too. The parsed NACK reports the same packets, across the sequence number wrap.
    /// </summary>
    [Fact]
    public void GenericNackPacksLostPacketsIntoEntriesAndRoundTrips()
    {
        ushort[] lost = [100, 101, 116, 117, 200, 65534, 65535, 0, 3];

        var nack = RTCPFeedback.CreateGenericNack(SENDER_SSRC, MEDIA_SSRC, lost);
        var bytes = nack.GetBytes();

        // 100 (+101, +116), 117 (17 past 100), 200, 65534 (+65535, +0, +3).
        Assert.Equal(12 + 4 * 4, bytes.Length);
        Assert.Equal(bytes.Length / 4 - 1, bytes[3]);
        var parsed = new RTCPFeedback(bytes);
        Assert.Equal(RTCPReportTypesEnum.RTPFB, parsed.Header.PacketType);
        Assert.Equal(RTCPFeedbackTypesEnum.NACK, parsed.Header.FeedbackMessageType);
        Assert.Equal(SENDER_SSRC, parsed.SenderSSRC);
        Assert.Equal(MEDIA_SSRC, parsed.MediaSSRC);
        Assert.Equal(lost, parsed.LostSequenceNumbers);
        Assert.Equal(lost, nack.LostSequenceNumbers);
    }

    [Fact]
    public void GenericNackNeedsALostPacket()
    {
        Assert.Throws<ArgumentException>(() => RTCPFeedback.CreateGenericNack(SENDER_SSRC, MEDIA_SSRC, Array.Empty<ushort>()));
    }

    /// <summary>
    /// Feedback goes in a compound packet after the report and the SDES (RFC 4585 section 3.1), and comes back out
    /// of it in the same order.
    /// </summary>
    [Fact]
    public void CompoundPacketCarriesItsFeedbackAfterTheSdes()
    {
        var report = new RTCPCompoundPacket(
            new RTCPReceiverReport(SENDER_SSRC, new List<ReceptionReportSample>()),
            new RTCPSDesReport(SENDER_SSRC, "cname"));
        report.AddFeedback(RTCPFeedback.CreateGenericNack(SENDER_SSRC, MEDIA_SSRC, [7, 9]));
        report.AddFeedback(new RTCPFeedback(SENDER_SSRC, MEDIA_SSRC, PSFBFeedbackTypesEnum.PLI));

        var bytes = report.GetBytes();
        var parsed = new RTCPCompoundPacket(bytes);

        Assert.Equal((byte)RTCPReportTypesEnum.RR, bytes[1]);
        Assert.NotNull(parsed.ReceiverReport);
        Assert.Equal("cname", parsed.SDesReport.CNAME);
        Assert.Equal(2, parsed.FeedbackMessages.Count);
        Assert.Equal(new ushort[] { 7, 9 }, parsed.FeedbackMessages[0].LostSequenceNumbers);
        Assert.Equal(PSFBFeedbackTypesEnum.PLI, parsed.FeedbackMessages[1].Header.PayloadFeedbackMessageType);
        Assert.Equal(MEDIA_SSRC, parsed.FeedbackMessages[1].MediaSSRC);
    }

    /// <summary>
    /// A packet that's all padding has nothing in its payload: the padding count includes itself (RFC 3550
    /// section 5.1), so it can be the whole payload.
    /// </summary>
    [Fact]
    public void PaddingOnlyPacketHasAnEmptyPayload()
    {
        var packet = new byte[12 + 224];
        packet[0] = 0xA0; // Version 2, padding.
        packet[1] = 96;
        packet[3] = 5;
        packet[packet.Length - 1] = 224;

        var header = new RTPHeader(packet);
        Assert.True(RTPHeader.TryParse(packet, out var parsedHeader, out _));
        var rtp = new RTPPacket(packet);

        Assert.Equal(1, header.PaddingFlag);
        Assert.Equal(0, header.PayloadSize);
        Assert.Equal(0, parsedHeader.PayloadSize);
        Assert.Equal(0u, rtp.GetPayloadLength());
    }

    /// <summary>
    /// A gap is asked for once it's been missing longer than a reorder would take, and again after a round trip,
    /// oldest first. A packet that arrives after it was asked for is recovered; one that arrives before is only
    /// reordered.
    /// </summary>
    [Fact]
    public void NackRequesterAsksForGapsAfterTheReorderWaitAndAgainEachRoundTrip()
    {
        var requester = new RtpNackRequester();
        var now = TimeSpan.FromSeconds(1);
        var roundTrip = TimeSpan.FromMilliseconds(50);
        var maxWait = TimeSpan.FromSeconds(1);
        var due = new List<ushort>();

        Assert.Equal(RtpNackRequester.ReceivedResult.Newest, requester.PacketReceived(65533, now));
        Assert.Equal(RtpNackRequester.ReceivedResult.Newest, requester.PacketReceived(2, now));
        Assert.Equal(4, requester.MissingCount); // 65534, 65535, 0, 1.

        Assert.Equal(0, requester.TakeDue(now + TimeSpan.FromMilliseconds(5), roundTrip, maxWait, true, due));
        Assert.Empty(due);

        Assert.Equal(RtpNackRequester.ReceivedResult.Reordered, requester.PacketReceived(65535, now + TimeSpan.FromMilliseconds(5)));

        now += RtpNackRequester.ReorderWait;
        requester.TakeDue(now, roundTrip, maxWait, true, due);
        Assert.Equal(new ushort[] { 65534, 0, 1 }, due);

        due.Clear();
        requester.TakeDue(now + roundTrip - TimeSpan.FromMilliseconds(1), roundTrip, maxWait, true, due);
        Assert.Empty(due);

        Assert.Equal(RtpNackRequester.ReceivedResult.Recovered, requester.PacketReceived(0, now));
        Assert.Equal(RtpNackRequester.ReceivedResult.Old, requester.PacketReceived(0, now));
        Assert.Equal(RtpNackRequester.ReceivedResult.Old, requester.PacketReceived(2, now));

        requester.TakeDue(now + roundTrip, roundTrip, maxWait, true, due);
        Assert.Equal(new ushort[] { 65534, 1 }, due);
    }

    /// <summary>
    /// A packet is given up once it's been asked for as many times as it's worth, or has been missing longer than
    /// it's worth waiting for; and at once by a stream that only detects loss.
    /// </summary>
    [Fact]
    public void NackRequesterGivesUpPackets()
    {
        var roundTrip = TimeSpan.FromMilliseconds(20);
        var due = new List<ushort>();

        var requester = new RtpNackRequester();
        var now = TimeSpan.Zero;
        requester.PacketReceived(10, now);
        requester.PacketReceived(12, now);
        int requests = 0, givenUp = 0;
        for (int tick = 1; tick <= 20; tick++)
        {
            due.Clear();
            givenUp += requester.TakeDue(now + TimeSpan.FromTicks(roundTrip.Ticks * tick), roundTrip, TimeSpan.FromSeconds(10), true, due);
            requests += due.Count;
        }
        Assert.Equal(RtpNackRequester.MAX_REQUESTS, requests);
        Assert.Equal(1, givenUp);
        Assert.Equal(0, requester.MissingCount);

        requester = new RtpNackRequester();
        requester.PacketReceived(10, now);
        requester.PacketReceived(12, now);
        Assert.Equal(0, requester.TakeDue(now + TimeSpan.FromMilliseconds(99), roundTrip, TimeSpan.FromMilliseconds(100), true, due));
        Assert.Equal(1, requester.TakeDue(now + TimeSpan.FromMilliseconds(100), roundTrip, TimeSpan.FromMilliseconds(100), true, due));

        requester = new RtpNackRequester();
        requester.PacketReceived(10, now);
        requester.PacketReceived(14, now);
        due.Clear();
        Assert.Equal(3, requester.TakeDue(now + RtpNackRequester.ReorderWait, roundTrip, TimeSpan.FromSeconds(1), false, due));
        Assert.Empty(due);
    }

    /// <summary>
    /// A jump further than can be asked for, or a packet from long before the newest, starts the tracking again:
    /// the receiver needs a key frame.
    /// </summary>
    [Fact]
    public void NackRequesterStartsAgainAfterADiscontinuity()
    {
        var requester = new RtpNackRequester();
        var now = TimeSpan.Zero;
        requester.PacketReceived(1000, now);
        requester.PacketReceived(1002, now);

        Assert.Equal(RtpNackRequester.ReceivedResult.Discontinuity,
            requester.PacketReceived((ushort)(1002 + RtpNackRequester.MAX_MISSING + 2), now));
        Assert.Equal(0, requester.MissingCount);

        requester.PacketReceived(30000, now);
        Assert.Equal(RtpNackRequester.ReceivedResult.Discontinuity, requester.PacketReceived(15000, now));
        Assert.Equal(RtpNackRequester.ReceivedResult.Newest, requester.PacketReceived(15001, now));

        // Gaps that add up past the limit lose the oldest.
        requester.Reset();
        requester.PacketReceived(0, now);
        Assert.Equal(RtpNackRequester.ReceivedResult.Newest, requester.PacketReceived(RtpNackRequester.MAX_MISSING - 9, now));
        Assert.Equal(RtpNackRequester.ReceivedResult.Discontinuity, requester.PacketReceived(RtpNackRequester.MAX_MISSING + 10, now));
        Assert.Equal(RtpNackRequester.MAX_MISSING, requester.MissingCount);
    }

    public static IEnumerable<object[]> KeyFrameStarts() =>
    [
        // VP8: S=1, PID=0, then the payload header's P bit (0 = key frame).
        ["VP8", new byte[] { 0x10, 0x00, 0x9d }, true],
        ["VP8", new byte[] { 0x10, 0x01, 0x9d }, false],
        ["VP8", new byte[] { 0x00, 0x00, 0x9d }, false],
        // VP8 with X, I and a 15-bit picture ID, and L: three more bytes before the payload header.
        ["VP8", new byte[] { 0x90, 0xC0, 0x81, 0x02, 0x05, 0x00 }, true],
        ["VP8", new byte[] { 0x90, 0xC0, 0x81, 0x02, 0x05, 0x01 }, false],
        // H.264: IDR, SPS, a non-IDR slice, STAP-A holding an SPS, FU-A starting an IDR and one continuing it.
        ["H264", new byte[] { 0x65, 0x88 }, true],
        ["H264", new byte[] { 0x67, 0x42 }, true],
        ["H264", new byte[] { 0x41, 0x9a }, false],
        ["H264", new byte[] { 0x78, 0x00, 0x02, 0x67, 0x42, 0x00, 0x02, 0x68, 0xce }, true],
        ["H264", new byte[] { 0x7c, 0x85, 0x88 }, true],
        ["H264", new byte[] { 0x7c, 0x05, 0x88 }, false],
        // VP9: B set, P clear is a key frame's start.
        ["VP9", new byte[] { 0x08, 0x00 }, true],
        ["VP9", new byte[] { 0x48, 0x00 }, false],
        // AV1: N, a new coded video sequence.
        ["AV1", new byte[] { 0x08 }, true],
        ["AV1", new byte[] { 0x10 }, false],
        // H.265: an IDR (19) and a trailing picture (1).
        ["H265", new byte[] { 19 << 1, 0x01 }, true],
        ["H265", new byte[] { 1 << 1, 0x01 }, false],
    ];

    [Theory]
    [MemberData(nameof(KeyFrameStarts))]
    public void TellsAKeyFramesFirstPacket(string codec, byte[] payload, bool isKeyFrame)
    {
        var format = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, codec, 90000);
        Assert.Equal(isKeyFrame, MediaStream.IsKeyFrameStart(payload, format));
    }

    [Fact]
    public void KeyFramesOfOtherCodecsCannotBeTold()
    {
        var format = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 26, "JPEG", 90000);
        Assert.Null(MediaStream.IsKeyFrameStart([0, 0, 0, 0], format));
    }
}
