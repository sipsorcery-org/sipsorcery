//-----------------------------------------------------------------------------
// Filename: RTPSessionLossFeedbackUnitTest.cs
//
// Description: Unit tests for what an RTP session's receiver sends about the
// video it lost: generic NACKs (RFC 4585) asking for packets again, with the
// frames they're in held until they arrive, and key frame requests, Picture
// Loss Indications (RFC 4585) or Full Intra Requests (RFC 5104), when they
// don't. And for what the sender does with a key frame request.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using SIPSorcery.Media;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests;

[Trait("Category", "unit")]
public class RTPSessionLossFeedbackUnitTest
{
    private const int VP8_PAYLOAD_TYPE = 96;
    private const uint REMOTE_SSRC = 0x22222222;
    private const ushort FIRST_SEQUENCE_NUMBER = 1000;
    private static readonly TimeSpan WaitForNetwork = TimeSpan.FromSeconds(5);

    private static readonly MethodInfo OnReceive =
        typeof(RTPSession).GetMethod("OnReceive", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly MethodInfo OnReceiveRtcp =
        typeof(RTPSession).GetMethod("OnReceiveRTCPPacket", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>
    /// An RTP session receiving VP8 on a test clock. RTP from the remote party is handed to it directly, and the RTCP
    /// it sends is caught as it goes.
    /// </summary>
    private sealed class Receiver : IDisposable
    {
        public RTPSession Session;
        public readonly FecTestClock Clock = new FecTestClock();
        public UdpClient RemoteRtp;
        public UdpClient RemoteRtcp;
        public IPEndPoint RemoteEndPoint;
        public readonly ConcurrentQueue<RTCPCompoundPacket> Reports = new ConcurrentQueue<RTCPCompoundPacket>();
        public readonly List<ushort> Delivered = [];
        public readonly List<uint> Frames = [];
        private ushort _nextSequence = FIRST_SEQUENCE_NUMBER;
        private uint _nextTimestamp = 90000;

        public MediaStream Video => Session.VideoStream;

        public RtpReceiveFeedbackMetrics Metrics => Session.VideoStream.ReceiveFeedbackMetrics;

        public List<RTCPFeedback> Feedback => Reports.SelectMany(report => report.FeedbackMessages).ToList();

        public List<RTCPFeedback> Nacks => Feedback.Where(feedback => feedback.Header.PacketType == RTCPReportTypesEnum.RTPFB &&
            feedback.Header.FeedbackMessageType == RTCPFeedbackTypesEnum.NACK).ToList();

        public List<RTCPFeedback> Plis => Feedback.Where(feedback => feedback.Header.PacketType == RTCPReportTypesEnum.PSFB &&
            feedback.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI).ToList();

        public List<RTCPFeedback> Firs => Feedback.Where(feedback => feedback.Header.PacketType == RTCPReportTypesEnum.PSFB &&
            feedback.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR).ToList();

        public void Receive(byte[] rtp) => OnReceive.Invoke(Session, [0, RemoteEndPoint, rtp]);

        /// <summary>
        /// Receives a VP8 frame of the given number of packets, except the ones lost, and returns all its packets.
        /// </summary>
        public byte[][] Frame(bool key, int packets = 2, int[] lost = null)
        {
            var frame = new byte[packets][];
            for (int i = 0; i < packets; i++)
            {
                var payload = new byte[20];
                payload[0] = i == 0 ? (byte)0x10 : (byte)0x00; // S, partition 0.
                payload[1] = key ? (byte)0x00 : (byte)0x01;    // The VP8 payload header's P bit.
                payload[2] = (byte)i;
                frame[i] = Rtp(_nextSequence++, _nextTimestamp, i == packets - 1, payload);
                if (lost == null || Array.IndexOf(lost, i) < 0)
                {
                    Receive(frame[i]);
                }
            }
            _nextTimestamp += 3000;
            return frame;
        }

        /// <summary>
        /// Receives a packet that's all padding, as libwebrtc sends to probe bandwidth, with the last frame's
        /// timestamp.
        /// </summary>
        public void Padding()
        {
            var padding = new byte[64];
            padding[padding.Length - 1] = (byte)padding.Length;
            Receive(Rtp(_nextSequence++, _nextTimestamp - 3000, false, padding, isPadding: true));
        }

        public void Dispose()
        {
            Session.Close("test done");
            Session.Dispose();
            RemoteRtp.Dispose();
            RemoteRtcp.Dispose();
        }
    }

    private static byte[] Rtp(ushort sequenceNumber, uint timestamp, bool marker, byte[] payload, bool isPadding = false)
    {
        var rtp = new byte[RTPHeader.MIN_HEADER_LEN + payload.Length];
        rtp[0] = isPadding ? (byte)0xA0 : (byte)0x80;
        rtp[1] = (byte)((marker ? 0x80 : 0) | VP8_PAYLOAD_TYPE);
        BinaryPrimitives.WriteUInt16BigEndian(rtp.AsSpan(2), sequenceNumber);
        BinaryPrimitives.WriteUInt32BigEndian(rtp.AsSpan(4), timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(rtp.AsSpan(8), REMOTE_SSRC);
        payload.CopyTo(rtp, RTPHeader.MIN_HEADER_LEN);
        return rtp;
    }

    /// <summary>
    /// Binds the remote party's RTP port and the RTCP port after it, where the session sends its RTCP.
    /// </summary>
    private static (UdpClient Rtp, UdpClient Rtcp) BindPortPair()
    {
        for (int attempt = 0; ; attempt++)
        {
            var rtp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            int port = ((IPEndPoint)rtp.Client.LocalEndPoint).Port;
            try
            {
                return (rtp, new UdpClient(new IPEndPoint(IPAddress.Loopback, port + 1)));
            }
            catch (Exception ex) when (attempt < 20 && (ex is SocketException || ex is ArgumentOutOfRangeException))
            {
                rtp.Dispose();
            }
        }
    }

    private static string RemoteDescription(int port, string direction, params string[] feedback) =>
        "v=0\r\n" +
        "o=- 1 1 IN IP4 127.0.0.1\r\n" +
        "s=-\r\n" +
        "c=IN IP4 127.0.0.1\r\n" +
        "t=0 0\r\n" +
        $"m=video {port} RTP/AVPF {VP8_PAYLOAD_TYPE}\r\n" +
        $"a=rtpmap:{VP8_PAYLOAD_TYPE} VP8/90000\r\n" +
        string.Concat(feedback.Select(type => $"a=rtcp-fb:{VP8_PAYLOAD_TYPE} {type}\r\n")) +
        $"a={direction}\r\n";

    /// <summary>
    /// A session receiving VP8 from a remote party whose answer agrees the given RTCP feedback.
    /// </summary>
    private static async Task<Receiver> CreateReceiver(params string[] feedback)
    {
        var receiver = new Receiver();
        (receiver.RemoteRtp, receiver.RemoteRtcp) = BindPortPair();
        int port = ((IPEndPoint)receiver.RemoteRtp.Client.LocalEndPoint).Port;
        receiver.RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, port);

        receiver.Session = new RTPSession(false, false, false);
        receiver.Session.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, VP8_PAYLOAD_TYPE), MediaStreamStatusEnum.RecvOnly));
        receiver.Session.VideoStream.SetFecReceiveTiming(() => receiver.Clock.Now, receiver.Clock.CreateTimer);
        receiver.Session.CreateAndSetOffer(IPAddress.Loopback);
        Assert.Equal(SetDescriptionResultEnum.OK,
            receiver.Session.SetRemoteDescription(SdpType.answer, SDP.ParseSDPDescription(RemoteDescription(port, "sendonly", feedback))));

        receiver.Session.OnSendReport += (media, report) => receiver.Reports.Enqueue(report);
        receiver.Session.OnRtpPacketReceived += (remote, media, packet) => receiver.Delivered.Add(packet.Header.SequenceNumber);
        receiver.Session.OnVideoFrameReceived += (remote, timestamp, frame, format) => receiver.Frames.Add(timestamp);
        await receiver.Session.Start();
        return receiver;
    }

    private static ushort[] Sequence(int first, int count) => Enumerable.Range(first, count).Select(seq => (ushort)seq).ToArray();

    /// <summary>
    /// A packet missing from a frame is asked for in a NACK, in a compound packet after a report and the CNAME, once
    /// it's been missing longer than a reorder takes. The frame, and the one after it, are held until it arrives,
    /// then delivered in order.
    /// </summary>
    [Fact]
    public async Task NacksALostPacketAndHoldsItsFrameUntilItIsSentAgain()
    {
        using var receiver = await CreateReceiver("nack", "nack pli");
        Assert.True(receiver.Video.IsNackAgreed);

        receiver.Frame(key: true, packets: 3);
        var lostFrom = receiver.Frame(key: false, packets: 3, lost: [1]);
        receiver.Frame(key: false, packets: 2);

        Assert.Equal(Sequence(1000, 3), receiver.Delivered);
        Assert.Empty(receiver.Nacks);

        receiver.Clock.Advance(RtpNackRequester.ReorderWait);

        var nack = Assert.Single(receiver.Nacks);
        Assert.Equal(new ushort[] { 1004 }, nack.LostSequenceNumbers);
        Assert.Equal(REMOTE_SSRC, nack.MediaSSRC);
        Assert.Equal(receiver.Video.RtcpSession.Ssrc, nack.SenderSSRC);
        var report = Assert.Single(receiver.Reports, sent => sent.FeedbackMessages.Count > 0);
        Assert.NotNull(report.ReceiverReport);
        Assert.NotNull(report.SDesReport);

        // It went on the wire, to the remote party's RTCP port.
        receiver.RemoteRtcp.Client.ReceiveTimeout = (int)WaitForNetwork.TotalMilliseconds;
        RTCPCompoundPacket onTheWire;
        do
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            onTheWire = new RTCPCompoundPacket(receiver.RemoteRtcp.Receive(ref from));
        }
        while (onTheWire.FeedbackMessages.Count == 0);
        Assert.Equal(new ushort[] { 1004 }, Assert.Single(onTheWire.FeedbackMessages).LostSequenceNumbers);

        receiver.Receive(lostFrom[1]);

        Assert.Equal(Sequence(1000, 8), receiver.Delivered);
        Assert.Equal(new uint[] { 90000, 93000, 96000 }, receiver.Frames);
        Assert.Equal(1, receiver.Metrics.NacksSent);
        Assert.Equal(1, receiver.Metrics.RetransmissionsRequested);
        Assert.Equal(1, receiver.Metrics.PacketsRecovered);

        receiver.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Single(receiver.Nacks);
        Assert.Empty(receiver.Plis);
        Assert.Equal(0, receiver.Metrics.FramesLost);
        Assert.Equal(0, receiver.Metrics.KeyFrameRequestsSent);
    }

    /// <summary>
    /// A packet that isn't sent again is asked for each round trip until the frame it's in has been held as long as
    /// it's worth. Then the frame is dropped, the next whole frame goes through, and a key frame is asked for with a
    /// PLI: again, no more often than the least interval, until one arrives.
    /// </summary>
    [Fact]
    public async Task AsksForAKeyFrameWhenALostPacketIsNotSentAgain()
    {
        using var receiver = await CreateReceiver("nack", "nack pli");
        var holdWait = MediaStream.DefaultFeedbackRoundTripTime + MediaStream.DefaultFeedbackRoundTripTime + MediaStream.DefaultFeedbackRoundTripTime;

        receiver.Frame(key: true, packets: 3);
        receiver.Frame(key: false, packets: 3, lost: [1]);
        receiver.Frame(key: false, packets: 2);

        receiver.Clock.Advance(holdWait - TimeSpan.FromMilliseconds(1));
        Assert.Equal(Sequence(1000, 3), receiver.Delivered);
        Assert.Empty(receiver.Plis);
        Assert.True(receiver.Nacks.Count >= 2, $"Only {receiver.Nacks.Count} NACK(s) sent.");
        Assert.All(receiver.Nacks, nack => Assert.Equal(new ushort[] { 1004 }, nack.LostSequenceNumbers));

        receiver.Clock.Advance(1);

        Assert.Equal(new ushort[] { 1000, 1001, 1002, 1006, 1007 }, receiver.Delivered);
        var pli = Assert.Single(receiver.Plis);
        Assert.Equal(REMOTE_SSRC, pli.MediaSSRC);
        Assert.Equal(receiver.Video.RtcpSession.Ssrc, pli.SenderSSRC);
        Assert.Equal(1, receiver.Metrics.FramesLost);
        Assert.Equal(1, receiver.Metrics.PacketsGivenUp);
        Assert.Equal(1, receiver.Metrics.KeyFrameRequestsSent);

        receiver.Frame(key: false);
        Assert.Single(receiver.Plis);

        receiver.Clock.Advance(MediaStream.MinKeyFrameRequestInterval);
        receiver.Frame(key: false);
        Assert.Equal(2, receiver.Plis.Count);

        receiver.Clock.Advance(MediaStream.MinKeyFrameRequestInterval);
        receiver.Frame(key: true);
        receiver.Clock.Advance(MediaStream.MinKeyFrameRequestInterval);
        receiver.Frame(key: false);

        Assert.Equal(2, receiver.Plis.Count);
        Assert.Equal(2, receiver.Metrics.KeyFrameRequestsSent);
        Assert.Empty(receiver.Firs);
    }

    /// <summary>
    /// With only FIR agreed, nothing is held or asked for again: a packet missing longer than a reorder takes is a
    /// lost frame, and a key frame is asked for with a FIR, each with the next command sequence number.
    /// </summary>
    [Fact]
    public async Task AsksForAKeyFrameWithAFullIntraRequestWhenOnlyThatIsAgreed()
    {
        using var receiver = await CreateReceiver("ccm fir");
        Assert.False(receiver.Video.IsNackAgreed);
        Assert.True(receiver.Video.CanRequestKeyFrame);

        receiver.Frame(key: true);
        receiver.Frame(key: false, packets: 3, lost: [1]);
        receiver.Frame(key: false);

        Assert.Equal(new ushort[] { 1000, 1001, 1002, 1004, 1005, 1006 }, receiver.Delivered);

        receiver.Clock.Advance(RtpNackRequester.ReorderWait);

        Assert.Empty(receiver.Nacks);
        Assert.Empty(receiver.Plis);
        var fir = Assert.Single(receiver.Firs);
        Assert.Equal(0u, fir.MediaSSRC);
        Assert.Equal(new[] { REMOTE_SSRC }, fir.FeedbackSSRCs);
        Assert.Equal(new byte[] { 1 }, fir.FirSequenceNumbers);
        Assert.Equal(1, receiver.Metrics.PacketsGivenUp);

        Assert.False(receiver.Session.RequestKeyFrame());
        receiver.Clock.Advance(MediaStream.MinKeyFrameRequestInterval);
        Assert.True(receiver.Session.RequestKeyFrame());

        Assert.Equal(new byte[] { 1, 2 }, receiver.Firs.Select(request => request.FirSequenceNumbers[0]));
        Assert.Equal(2, receiver.Metrics.KeyFrameRequestsSent);
    }

    /// <summary>
    /// With no feedback agreed, packets go straight through as before, nothing is sent about the ones missing, and
    /// a packet that's all padding isn't delivered: it has nothing to play.
    /// </summary>
    [Fact]
    public async Task SendsAndHoldsNothingWhenNoFeedbackIsAgreed()
    {
        using var receiver = await CreateReceiver();
        Assert.False(receiver.Video.IsNackAgreed);
        Assert.False(receiver.Video.CanRequestKeyFrame);

        receiver.Frame(key: true);
        receiver.Frame(key: false, packets: 3, lost: [1]);
        receiver.Padding();
        receiver.Frame(key: false);
        receiver.Clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(new ushort[] { 1000, 1001, 1002, 1004, 1006, 1007 }, receiver.Delivered);
        Assert.Empty(receiver.Feedback);
        Assert.False(receiver.Session.RequestKeyFrame());
    }

    /// <summary>
    /// Packets that are all padding hold their places in the sequence: the frame after them goes straight through,
    /// and they're not asked for.
    /// </summary>
    [Fact]
    public async Task PaddingHoldsItsPlaceWithoutHoldingUpTheNextFrame()
    {
        using var receiver = await CreateReceiver("nack", "nack pli");

        receiver.Frame(key: true);
        receiver.Padding();
        receiver.Padding();
        receiver.Frame(key: false);

        Assert.Equal(new ushort[] { 1000, 1001, 1004, 1005 }, receiver.Delivered);
        Assert.Equal(2, receiver.Frames.Count);

        receiver.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(receiver.Feedback);
    }

    /// <summary>
    /// A PLI for the stream we send, alone or in a compound packet, and a FIR with a new command sequence number
    /// raise the key frame request events. A FIR repeating the last one's number, and requests for other streams,
    /// don't.
    /// </summary>
    [Fact]
    public async Task KeyFrameRequestsForTheStreamWeSendAreRaised()
    {
        using var remote = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)remote.Client.LocalEndPoint).Port;
        var session = new RTPSession(false, false, false);
        try
        {
            session.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, VP8_PAYLOAD_TYPE), MediaStreamStatusEnum.SendOnly));
            session.CreateAndSetOffer(IPAddress.Loopback);
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.answer,
                SDP.ParseSDPDescription(RemoteDescription(port, "recvonly", "nack", "nack pli", "ccm fir"))));

            var requested = new List<SDPMediaTypesEnum>();
            var requestedByIndex = new List<int>();
            session.OnKeyFrameRequested += requested.Add;
            session.OnKeyFrameRequestedByIndex += (index, media) => requestedByIndex.Add(index);
            await session.Start();

            uint local = session.VideoLocalTrack.Ssrc;
            void ReceiveRtcp(byte[] rtcp) => OnReceiveRtcp.Invoke(session, [0, new IPEndPoint(IPAddress.Loopback, port), rtcp]);

            ReceiveRtcp(new RTCPFeedback(REMOTE_SSRC, local, PSFBFeedbackTypesEnum.PLI).GetBytes());
            ReceiveRtcp(new RTCPFeedback(REMOTE_SSRC, local + 1, PSFBFeedbackTypesEnum.PLI).GetBytes());

            var compound = new RTCPCompoundPacket(new RTCPReceiverReport(REMOTE_SSRC, new List<ReceptionReportSample>()),
                new RTCPSDesReport(REMOTE_SSRC, "remote"));
            compound.AddFeedback(new RTCPFeedback(REMOTE_SSRC, local, PSFBFeedbackTypesEnum.PLI));
            ReceiveRtcp(compound.GetBytes());

            ReceiveRtcp(RTCPFeedback.CreateFullIntraRequest(REMOTE_SSRC, local, 7).GetBytes());
            ReceiveRtcp(RTCPFeedback.CreateFullIntraRequest(REMOTE_SSRC, local, 7).GetBytes());
            ReceiveRtcp(RTCPFeedback.CreateFullIntraRequest(REMOTE_SSRC, local, 8).GetBytes());
            ReceiveRtcp(RTCPFeedback.CreateFullIntraRequest(REMOTE_SSRC, local + 1, 9).GetBytes());

            Assert.Equal(Enumerable.Repeat(SDPMediaTypesEnum.video, 4), requested);
            Assert.Equal(Enumerable.Repeat(0, 4), requestedByIndex);
            Assert.Equal(4, session.VideoStream.RetransmissionMetrics.KeyFrameRequestsReceived);
        }
        finally
        {
            session.Close("test done");
            session.Dispose();
        }
    }

    /// <summary>
    /// A video source that counts the key frames asked of it.
    /// </summary>
    private sealed class KeyFrameCountingVideoSource : IVideoSource
    {
        public event EncodedSampleDelegate OnVideoSourceEncodedSample;
#pragma warning disable CS0067
        public event RawVideoSampleDelegate OnVideoSourceRawSample;
        public event RawVideoSampleFasterDelegate OnVideoSourceRawSampleFaster;
        public event SourceErrorDelegate OnVideoSourceError;
#pragma warning restore CS0067

        public int KeyFramesForced;

        public void RaiseEncodedSample(uint durationRtpUnits, byte[] sample) => OnVideoSourceEncodedSample?.Invoke(durationRtpUnits, sample);

        public Task PauseVideo() => Task.CompletedTask;
        public Task ResumeVideo() => Task.CompletedTask;
        public Task StartVideo() => Task.CompletedTask;
        public Task CloseVideo() => Task.CompletedTask;
        public List<VideoFormat> GetVideoSourceFormats() => [new VideoFormat(VideoCodecsEnum.VP8, VP8_PAYLOAD_TYPE)];
        public void SetVideoSourceFormat(VideoFormat videoFormat) { }
        public void RestrictFormats(Func<VideoFormat, bool> filter) { }
        public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat) { }
        public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage) { }
        public void ForceKeyFrame() => KeyFramesForced++;
        public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;
        public bool IsVideoSourcePaused() => false;
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + WaitForNetwork;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }
    }

    /// <summary>
    /// A key frame the receiver asks for, over loopback, has the sending VoIP media session's video source make its
    /// next frame a key frame.
    /// </summary>
    [Fact]
    public async Task VoIPMediaSessionMakesAKeyFrameWhenAskedForOne()
    {
        var source = new KeyFrameCountingVideoSource();
        var sender = new VoIPMediaSession(new MediaEndPoints { VideoSource = source }, IPAddress.Loopback);
        var receiver = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback)
            .WithVideoTrack(VP8_PAYLOAD_TYPE, "VP8", 90000, MediaStreamStatusEnum.RecvOnly).Build();
        int framesReceived = 0;
        receiver.OnVideoFrameReceived += (remote, timestamp, frame, format) => framesReceived++;

        try
        {
            Assert.Equal(SetDescriptionResultEnum.OK, receiver.SetRemoteDescription(SdpType.offer, sender.CreateAndSetOffer(IPAddress.Loopback)));
            Assert.Equal(SetDescriptionResultEnum.OK, sender.SetRemoteDescription(SdpType.answer, receiver.CreateAndSetAnswer(IPAddress.Loopback)));
            await sender.Start();
            await receiver.Start();

            // The receiver learns the sender's SSRC from its first frame.
            source.RaiseEncodedSample(3000, new byte[] { 0x00, 0x01, 0x02 });
            await WaitFor(() => framesReceived > 0);
            Assert.Equal(1, framesReceived);

            Assert.True(receiver.RequestKeyFrame());
            await WaitFor(() => source.KeyFramesForced > 0);

            Assert.Equal(1, source.KeyFramesForced);
            Assert.Equal(1, sender.VideoStream.RetransmissionMetrics.KeyFrameRequestsReceived);
        }
        finally
        {
            sender.Close("test done");
            receiver.Close("test done");
            sender.Dispose();
            receiver.Dispose();
        }
    }

    /// <summary>
    /// Forwards UDP between two parties, each of which it stands in for to the other, and drops the first copy of
    /// chosen RTP packets on their way from the sender.
    /// </summary>
    private sealed class LossyRelay : IDisposable
    {
        private readonly UdpClient _towardsSender = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly UdpClient _towardsReceiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly HashSet<ushort> _dropOnce;
        private volatile bool _disposed;

        public IPEndPoint Sender;
        public IPEndPoint Receiver;
        public int Dropped;

        public LossyRelay(params ushort[] dropOnce) => _dropOnce = [.. dropOnce];

        /// <summary>The port the sender sends to, as the receiver.</summary>
        public int SenderFacingPort => ((IPEndPoint)_towardsSender.Client.LocalEndPoint).Port;

        /// <summary>The port the receiver sends to, as the sender.</summary>
        public int ReceiverFacingPort => ((IPEndPoint)_towardsReceiver.Client.LocalEndPoint).Port;

        public void Start()
        {
            _ = Forward(_towardsSender, _towardsReceiver, () => Receiver, fromSender: true);
            _ = Forward(_towardsReceiver, _towardsSender, () => Sender, fromSender: false);
        }

        private async Task Forward(UdpClient from, UdpClient to, Func<IPEndPoint> destination, bool fromSender)
        {
            while (!_disposed)
            {
                try
                {
                    var packet = (await from.ReceiveAsync()).Buffer;
                    // RTP and RTCP share the port (RFC 5761): RTCP's packet types are 192 to 223.
                    bool isRtp = packet.Length > RTPHeader.MIN_HEADER_LEN && (packet[1] < 192 || packet[1] > 223);
                    if (fromSender && isRtp)
                    {
                        lock (_dropOnce)
                        {
                            if (_dropOnce.Remove(BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2))))
                            {
                                Dropped++;
                                continue;
                            }
                        }
                    }
                    await to.SendAsync(packet, packet.Length, destination());
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException)
                {
                    // An ICMP port unreachable for an earlier send, on Windows: carry on.
                }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _towardsSender.Dispose();
            _towardsReceiver.Dispose();
        }
    }

    /// <summary>
    /// End to end over a path that loses packets: the receiver asks for them, the sender sends them again, and every
    /// frame arrives whole and in order, with no key frame asked for.
    /// </summary>
    [Fact]
    public async Task EveryFrameArrivesOverALossyPath()
    {
        RtpSessionConfig Config() => new RtpSessionConfig { IsMediaMultiplexed = false, IsRtcpMultiplexed = true, BindAddress = IPAddress.Loopback };
        var sender = new RTPSession(Config());
        var receiver = new RTPSession(Config());
        // Frames of 2,500 bytes are three packets each: drop the middle of the second frame and the end of the fourth.
        using var relay = new LossyRelay(FIRST_SEQUENCE_NUMBER + 4, FIRST_SEQUENCE_NUMBER + 11);
        var received = new ConcurrentQueue<byte[]>();
        receiver.OnVideoFrameReceived += (remote, timestamp, frame, format) => received.Enqueue(frame);

        try
        {
            sender.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, VP8_PAYLOAD_TYPE), MediaStreamStatusEnum.SendOnly));
            receiver.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.VP8, VP8_PAYLOAD_TYPE), MediaStreamStatusEnum.RecvOnly));
            sender.VideoLocalTrack.SeqNum = FIRST_SEQUENCE_NUMBER;

            var offer = sender.CreateAndSetOffer(IPAddress.Loopback);
            relay.Sender = new IPEndPoint(IPAddress.Loopback, offer.Media[0].Port);
            var offerViaRelay = SDP.ParseSDPDescription(offer.ToString());
            offerViaRelay.Media[0].Port = relay.ReceiverFacingPort;
            Assert.Equal(SetDescriptionResultEnum.OK, receiver.SetRemoteDescription(SdpType.offer, offerViaRelay));

            var answer = receiver.CreateAndSetAnswer(IPAddress.Loopback);
            relay.Receiver = new IPEndPoint(IPAddress.Loopback, answer.Media[0].Port);
            var answerViaRelay = SDP.ParseSDPDescription(answer.ToString());
            answerViaRelay.Media[0].Port = relay.SenderFacingPort;
            Assert.Equal(SetDescriptionResultEnum.OK, sender.SetRemoteDescription(SdpType.answer, answerViaRelay));

            Assert.True(receiver.VideoStream.IsNackAgreed);
            relay.Start();
            await sender.Start();
            await receiver.Start();

            var random = new Random(7);
            var frames = new List<byte[]>();
            for (int i = 0; i < 10; i++)
            {
                var frame = new byte[2500];
                random.NextBytes(frame);
                frames.Add(frame);
                sender.SendVideo(3000, frame);
                await Task.Delay(30);
            }

            await WaitFor(() => received.Count >= frames.Count);

            Assert.Equal(2, relay.Dropped);
            Assert.Equal(frames, received);
            var metrics = receiver.VideoStream.ReceiveFeedbackMetrics;
            Assert.True(metrics.NacksSent >= 1, metrics.ToString());
            Assert.Equal(2, metrics.PacketsRecovered);
            Assert.Equal(0, metrics.FramesLost);
            Assert.Equal(0, metrics.KeyFrameRequestsSent);
            Assert.True(sender.VideoStream.RetransmissionMetrics.PacketsRetransmitted >= 2);
        }
        finally
        {
            sender.Close("test done");
            receiver.Close("test done");
            sender.Dispose();
            receiver.Dispose();
        }
    }
}
