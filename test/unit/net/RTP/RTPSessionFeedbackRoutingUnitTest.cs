using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests;

public class RTPSessionFeedbackRoutingUnitTest
{
    private const int RembPayloadLength = 20;
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PictureLossFeedbackTargetsVideoWithUnknownReceiverSsrc(bool includeAudio, bool appendRemb)
    {
        using var session = new RTPSession(true, true, false);
        if (includeAudio)
        {
            session.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                MediaStreamStatusEnum.SendOnly));
        }
        session.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.AV1, 102),
            MediaStreamStatusEnum.SendOnly));
        var feedback = new RTCPFeedback(uint.MaxValue, session.VideoLocalTrack.Ssrc, PSFBFeedbackTypesEnum.PLI);
        SDPMediaTypesEnum? receivedMedia = null;
        session.OnReceiveReport += (_, media, packet) =>
        {
            Assert.Contains(packet.FeedbackMessages, message => message.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI);
            receivedMedia = media;
        };

        var receiveRtcp = typeof(RTPSession).GetMethod("OnReceiveRTCPPacket", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(receiveRtcp);
        byte[] bytes = feedback.GetBytes();
        if (appendRemb)
        {
            bytes = bytes.Concat(CreateRemb(feedback.SenderSSRC, feedback.MediaSSRC).GetBytes()).ToArray();
        }
        receiveRtcp.Invoke(session, new object[] { 0, new IPEndPoint(IPAddress.Loopback, 5005), bytes });

        Assert.Equal(SDPMediaTypesEnum.video, receivedMedia);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompoundPacketPreservesPictureLossFollowedByRemb(bool useTryParse)
    {
        const uint receiverSsrc = 123;
        const uint videoSsrc = 456;
        var pli = new RTCPFeedback(receiverSsrc, videoSsrc, PSFBFeedbackTypesEnum.PLI);
        byte[] bytes = pli.GetBytes().Concat(CreateRemb(receiverSsrc, videoSsrc).GetBytes()).ToArray();
        RTCPCompoundPacket packet;
        if (useTryParse)
        {
            Assert.True(RTCPCompoundPacket.TryParse(bytes.AsSpan(), out packet, out int consumed));
            Assert.Equal(bytes.Length, consumed);
        }
        else
        {
            packet = new RTCPCompoundPacket(bytes);
        }

        Assert.Equal(2, packet.FeedbackMessages.Count);
        Assert.Equal(PSFBFeedbackTypesEnum.PLI, packet.FeedbackMessages[0].Header.PayloadFeedbackMessageType);
        Assert.Equal(videoSsrc, packet.FeedbackMessages[0].MediaSSRC);
        Assert.Equal(PSFBFeedbackTypesEnum.AFB, packet.FeedbackMessages[1].Header.PayloadFeedbackMessageType);
        Assert.Same(packet.FeedbackMessages[1], packet.Feedback);
    }

    /// <summary>
    /// A Full Intra Request (RFC 5104) sets the media source SSRC to 0 and names the target in its FCI.
    /// It must still reach OnReceiveReport for the video stream, standalone or ahead of a REMB.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullIntraRequestTargetsVideoBySsrcInFci(bool appendRemb)
    {
        using var session = new RTPSession(true, true, false);
        session.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
            MediaStreamStatusEnum.SendOnly));
        session.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, 96),
            MediaStreamStatusEnum.SendOnly));
        var fir = RTCPFeedback.CreateFullIntraRequest(uint.MaxValue, session.VideoLocalTrack.Ssrc, 7);
        SDPMediaTypesEnum? receivedMedia = null;
        RTCPCompoundPacket received = null;
        session.OnReceiveReport += (_, media, packet) =>
        {
            receivedMedia = media;
            received = packet;
        };

        var receiveRtcp = typeof(RTPSession).GetMethod("OnReceiveRTCPPacket", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(receiveRtcp);
        byte[] bytes = fir.GetBytes();
        if (appendRemb)
        {
            bytes = bytes.Concat(CreateRemb(fir.SenderSSRC, session.VideoLocalTrack.Ssrc).GetBytes()).ToArray();
        }
        receiveRtcp.Invoke(session, new object[] { 0, new IPEndPoint(IPAddress.Loopback, 5005), bytes });

        Assert.Equal(SDPMediaTypesEnum.video, receivedMedia);
        var receivedFir = Assert.Single(received.FeedbackMessages, x => x.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR);
        Assert.Equal(session.VideoLocalTrack.Ssrc, receivedFir.FeedbackSSRC);
        Assert.Equal(appendRemb ? 2 : 1, received.FeedbackMessages.Count);
    }

    /// <summary>
    /// FIR packets parse and serialise their FCI entries, so a compound packet is not misaligned.
    /// </summary>
    [Fact]
    public void FullIntraRequestRoundTripsFciEntries()
    {
        // V=2, FMT=4 (FIR), PT=206, length=6 (two FCI entries).
        byte[] bytes =
        {
            0x84, 206, 0x00, 0x06,
            0x00, 0x00, 0x00, 0x01,   // Sender SSRC.
            0x00, 0x00, 0x00, 0x00,   // Media source SSRC, 0 for FIR.
            0x00, 0x00, 0x01, 0xC8, 0x05, 0x00, 0x00, 0x00,   // Target 456, seq 5.
            0x00, 0x00, 0x03, 0x15, 0x09, 0x00, 0x00, 0x00,   // Target 789, seq 9.
        };

        var fir = new RTCPFeedback(bytes);

        Assert.Equal(PSFBFeedbackTypesEnum.FIR, fir.Header.PayloadFeedbackMessageType);
        Assert.Equal(0u, fir.MediaSSRC);
        Assert.Equal(new uint[] { 456, 789 }, fir.FeedbackSSRCs);
        Assert.Equal(new byte[] { 5, 9 }, fir.FirSequenceNumbers);
        Assert.Equal(bytes, fir.GetBytes());

        var compound = new RTCPCompoundPacket(bytes.Concat(CreateRemb(1, 456).GetBytes()).ToArray());
        Assert.Equal(2, compound.FeedbackMessages.Count);
        Assert.Equal("REMB", compound.FeedbackMessages[1].UniqueID);
    }

    /// <summary>
    /// A standalone reduced-size PLI (RFC 5506) is exactly 12 bytes. It must get through the
    /// receive sanity check and be routed to the video stream by its media SSRC.
    /// </summary>
    [Fact]
    public void StandaloneTwelveBytePictureLossIsReceived()
    {
        using var session = new RTPSession(false, false, false);
        session.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
            MediaStreamStatusEnum.SendRecv));
        session.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, 96),
            MediaStreamStatusEnum.SendRecv));

        var pli = new RTCPFeedback(0x11223344, session.VideoLocalTrack.Ssrc, PSFBFeedbackTypesEnum.PLI);
        byte[] bytes = pli.GetBytes();
        Assert.Equal(12, bytes.Length);

        SDPMediaTypesEnum? receivedMedia = null;
        RTCPCompoundPacket receivedPacket = null;
        session.OnReceiveReport += (_, media, packet) =>
        {
            receivedMedia = media;
            receivedPacket = packet;
        };

        InvokeOnReceive(session, bytes);

        Assert.Equal(SDPMediaTypesEnum.video, receivedMedia);
        Assert.NotNull(receivedPacket);
        var received = Assert.Single(receivedPacket.FeedbackMessages);
        Assert.Equal(PSFBFeedbackTypesEnum.PLI, received.Header.PayloadFeedbackMessageType);
        Assert.Equal(session.VideoLocalTrack.Ssrc, received.MediaSSRC);
    }

    /// <summary>
    /// An empty receiver report is 8 bytes and must parse without throwing.
    /// </summary>
    [Fact]
    public void EightByteReceiverReportParses()
    {
        byte[] bytes = { 0x80, (byte)RTCPReportTypesEnum.RR, 0x00, 0x01, 0x01, 0x02, 0x03, 0x04 };

        var packet = new RTCPCompoundPacket(bytes);

        Assert.NotNull(packet.ReceiverReport);
        Assert.Equal(0x01020304u, packet.ReceiverReport.SSRC);
        Assert.Empty(packet.ReceiverReport.ReceptionReports);
    }

    /// <summary>
    /// Anything shorter than an RTCP header plus sender SSRC is still discarded.
    /// </summary>
    [Fact]
    public void SevenByteBufferIsIgnored()
    {
        using var session = new RTPSession(false, false, false);
        session.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, 96),
            MediaStreamStatusEnum.SendRecv));

        bool reportRaised = false;
        session.OnReceiveReport += (_, _, _) => reportRaised = true;

        byte[] bytes = { 0x81, (byte)RTCPReportTypesEnum.PSFB, 0x00, 0x02, 0x11, 0x22, 0x33 };
        InvokeOnReceive(session, bytes);

        Assert.False(reportRaised);
    }

    /// <summary>
    /// A party that only receives sends its reports and feedback from an SSRC that never appears in an
    /// RTP packet, in a receiver report with no report blocks (RFC 3550 section 6.4.2). The feedback
    /// behind that receiver report must still reach the stream it's about.
    /// </summary>
    [Theory]
    [InlineData("pli", SDPMediaTypesEnum.video)]
    [InlineData("nack", SDPMediaTypesEnum.video)]
    [InlineData("twcc-video", SDPMediaTypesEnum.video)]
    [InlineData("twcc-audio", SDPMediaTypesEnum.audio)]
    public void FeedbackBehindAnUnknownReceiverReportReachesItsStream(string feedbackKind, SDPMediaTypesEnum expectedMedia)
    {
        const uint receiverSsrc = 0x0BADCAFE;
        using var session = CreateAudioVideoSession();
        uint audioSsrc = session.AudioLocalTrack.Ssrc;
        uint videoSsrc = session.VideoLocalTrack.Ssrc;

        var compound = new RTCPCompoundPacket(new RTCPReceiverReport(receiverSsrc, null), new RTCPSDesReport(receiverSsrc, "receiver"));
        byte[] bytes = compound.GetBytes();
        switch (feedbackKind)
        {
            case "pli":
                bytes = bytes.Concat(new RTCPFeedback(receiverSsrc, videoSsrc, PSFBFeedbackTypesEnum.PLI).GetBytes()).ToArray();
                break;
            case "nack":
                bytes = bytes.Concat(new RTCPFeedback(receiverSsrc, videoSsrc, RTCPFeedbackTypesEnum.NACK, 10, 0).GetBytes()).ToArray();
                break;
            default:
                compound.TWCCFeedback = CreateTransportFeedback(receiverSsrc, feedbackKind == "twcc-audio" ? audioSsrc : videoSsrc);
                bytes = compound.GetBytes();
                break;
        }

        var received = ReceiveReport(session, bytes);

        Assert.Equal(expectedMedia, received.media);
        Assert.Equal(receiverSsrc, received.packet.ReceiverReport.SSRC);
        if (feedbackKind.StartsWith("twcc"))
        {
            Assert.NotNull(received.packet.TWCCFeedback);
        }
        else
        {
            Assert.Single(received.packet.FeedbackMessages);
        }
    }

    /// <summary>
    /// A sender report can arrive before the first RTP packet from its source, while its SSRC is still
    /// unknown. Its reception reports name the stream it's for.
    /// </summary>
    [Fact]
    public void SenderReportFromAnUnknownSourceIsMatchedByItsReceptionReports()
    {
        const uint senderSsrc = 0x0BADCAFE;
        using var session = CreateAudioVideoSession();
        var receptionReport = new ReceptionReportSample(session.VideoLocalTrack.Ssrc, 0, 0, 100, 0, 0, 0);
        var senderReport = new RTCPSenderReport(senderSsrc, RTCPSession.DateTimeToNtpTimestamp(DateTime.Now), 0, 1, 10,
            new List<ReceptionReportSample> { receptionReport });
        byte[] bytes = new RTCPCompoundPacket(senderReport, new RTCPSDesReport(senderSsrc, "sender")).GetBytes();

        var received = ReceiveReport(session, bytes);

        Assert.Equal(SDPMediaTypesEnum.video, received.media);
        Assert.Equal(senderSsrc, received.packet.SenderReport.SSRC);
    }

    /// <summary>
    /// A compound packet that names no SSRC the session knows reaches no stream.
    /// </summary>
    [Fact]
    public void ReportNamingNoKnownSsrcReachesNoStream()
    {
        const uint unknownSsrc = 0x0BADCAFE;
        using var session = CreateAudioVideoSession();
        var compound = new RTCPCompoundPacket(new RTCPReceiverReport(unknownSsrc, null), new RTCPSDesReport(unknownSsrc, "receiver"))
        {
            TWCCFeedback = CreateTransportFeedback(unknownSsrc, unknownSsrc + 1),
        };
        byte[] bytes = compound.GetBytes()
            .Concat(new RTCPFeedback(unknownSsrc, unknownSsrc + 1, PSFBFeedbackTypesEnum.PLI).GetBytes()).ToArray();

        var received = ReceiveReport(session, bytes);

        Assert.Null(received.packet);
    }

    private static RTPSession CreateAudioVideoSession()
    {
        var session = new RTPSession(true, true, false);
        session.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
            MediaStreamStatusEnum.SendRecv));
        session.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, 96),
            MediaStreamStatusEnum.SendRecv));
        return session;
    }

    private static RTCPTWCCFeedback CreateTransportFeedback(uint senderSsrc, uint mediaSsrc) =>
        new(senderSsrc, mediaSsrc, 0, 1, 0, new List<TWCCPacketStatus>
        {
            new() { SequenceNumber = 0, Status = TWCCPacketStatusType.ReceivedSmallDelta, Delta = 250 },
        });

    private static (SDPMediaTypesEnum? media, RTCPCompoundPacket packet) ReceiveReport(RTPSession session, byte[] bytes)
    {
        SDPMediaTypesEnum? receivedMedia = null;
        RTCPCompoundPacket receivedPacket = null;
        session.OnReceiveReport += (_, media, packet) =>
        {
            receivedMedia = media;
            receivedPacket = packet;
        };

        var receiveRtcp = typeof(RTPSession).GetMethod("OnReceiveRTCPPacket", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(receiveRtcp);
        receiveRtcp.Invoke(session, new object[] { 0, new IPEndPoint(IPAddress.Loopback, 5005), bytes });

        return (receivedMedia, receivedPacket);
    }

    private static void InvokeOnReceive(RTPSession session, byte[] buffer)
    {
        var onReceive = typeof(RTPSession).GetMethod("OnReceive", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(onReceive);
        onReceive.Invoke(session, new object[] { 0, new IPEndPoint(IPAddress.Loopback, 5005), buffer });
    }

    private static RTCPFeedback CreateRemb(uint receiverSsrc, uint videoSsrc) =>
        new RTCPFeedback(receiverSsrc, 0, PSFBFeedbackTypesEnum.AFB)
        {
            SENDER_PAYLOAD_SIZE = RembPayloadLength,
            UniqueID = "REMB",
            NumSsrcs = 1,
            FeedbackSSRCs = new[] { videoSsrc },
            BitrateMantissa = 100000,
        };

}
