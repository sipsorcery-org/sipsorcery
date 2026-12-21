//-----------------------------------------------------------------------------
// Filename: RTCPRemoteWallclockUnitTest.cs
//
// Description: Tests that a stream receiving from a remote party can put each
// RTP timestamp it receives on the remote party's clock, from the last RTCP
// sender report the remote party sent (issue #1751), so the remote party's
// audio and video can be played in sync. Also tests the NTP timestamp
// arithmetic that relies on.
//
// History:
// 21 Dec 2026  Claude Code - Opus 5.5  Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPRemoteWallclockUnitTest
    {
        private const uint LOCAL_SSRC = 1234;
        private const uint REMOTE_SSRC = 5678;
        private const int OPUS_PAYLOAD_ID = 111;
        private const int OPUS_CLOCK_RATE = 48000;
        private const int PCMU_CLOCK_RATE = 8000;
        private const int VIDEO_CLOCK_RATE = 90000;

        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 12000);
        private static readonly DateTime RemoteReportTime = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);

        private readonly ILogger logger;

        public RTCPRemoteWallclockUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A test clock that only moves when told to.
        /// </summary>
        private sealed class FakeTime
        {
            private const long TICKS_PER_SECOND = 10_000_000;

            public long Ticks { get; private set; }

            public void Advance(double seconds) => Ticks += (long)Math.Round(seconds * TICKS_PER_SECOND);

            public NtpClock CreateClock(DateTime startUtc) => new NtpClock(() => Ticks, TICKS_PER_SECOND, startUtc);
        }

        private static RTCPSession CreateReceivingSession(int receiveClockRate, int payloadId = 0)
        {
            var rtcpSession = new RTCPSession(SDPMediaTypesEnum.audio, LOCAL_SSRC, "local", new FakeTime().CreateClock(DateTime.UtcNow));
            rtcpSession.SetReceivePayloadClockRates(new Dictionary<int, int> { { payloadId, receiveClockRate } });
            return rtcpSession;
        }

        private static RTPPacket ReceivedPacket(uint ssrc, uint rtpTimestamp, int payloadId = 0) => new RTPPacket(10)
        {
            Header = new RTPHeader { SyncSource = ssrc, SequenceNumber = 1, Timestamp = rtpTimestamp, PayloadType = payloadId }
        };

        private static RTCPCompoundPacket SenderReport(uint ssrc, ulong ntpTimestamp, uint rtpTimestamp) =>
            new RTCPCompoundPacket(new RTCPSenderReport(ssrc, ntpTimestamp, rtpTimestamp, 1, 10, null), new RTCPSDesReport(ssrc, "remote"));

        private static ulong RemoteTime(RTCPSession rtcpSession, uint rtpTimestamp)
        {
            Assert.True(rtcpSession.TryGetRemoteNtpTimestamp(rtpTimestamp, out var ntpTimestamp));
            return ntpTimestamp;
        }

        /// <summary>
        /// RFC 3550 section 6.4.1: a sender report's NTP and RTP timestamps are of the same instant, so a timestamp
        /// the remote party sent later or earlier is that much later or earlier on its clock. A frame captured just
        /// before the report was sent is earlier, not 2^32 units later.
        /// </summary>
        [Theory]
        [InlineData(OPUS_CLOCK_RATE, 0.5)]
        [InlineData(OPUS_CLOCK_RATE, -0.1)]
        [InlineData(VIDEO_CLOCK_RATE, 2.0)]
        [InlineData(VIDEO_CLOCK_RATE, -0.04)]
        public void ATimestampAfterOrBeforeTheSenderReport_IsThatMuchLaterOrEarlier(int clockRate, double offsetSeconds)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const uint REPORT_RTP_TIMESTAMP = 1_000_000;
            var rtcpSession = CreateReceivingSession(clockRate);

            try
            {
                rtcpSession.RecordRtpPacketReceived(ReceivedPacket(REMOTE_SSRC, REPORT_RTP_TIMESTAMP - 960));

                var reportNtp = RTCPSession.DateTimeToNtpTimestamp(RemoteReportTime);
                rtcpSession.ReportReceived(Remote, SenderReport(REMOTE_SSRC, reportNtp, REPORT_RTP_TIMESTAMP));

                var rtpTimestamp = unchecked((uint)(REPORT_RTP_TIMESTAMP + (long)Math.Round(offsetSeconds * clockRate)));

                Assert.Equal(offsetSeconds, Ntp64Timestamp.GetElapsedSeconds(reportNtp, RemoteTime(rtcpSession, rtpTimestamp)), 6);
            }
            finally
            {
                rtcpSession.Close("test done");
            }
        }

        /// <summary>
        /// The RTP timestamps are measured at the clock rate of the payload type the remote party is sending, which
        /// needn't be the one we send.
        /// </summary>
        [Fact]
        public void TheRemoteTimestamp_IsMeasuredAtTheClockRateOfThePayloadTypeReceived()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var rtcpSession = CreateReceivingSession(OPUS_CLOCK_RATE, OPUS_PAYLOAD_ID);
            rtcpSession.PayloadSampleRateHz = PCMU_CLOCK_RATE;

            try
            {
                rtcpSession.RecordRtpPacketReceived(ReceivedPacket(REMOTE_SSRC, 0, OPUS_PAYLOAD_ID));

                var reportNtp = RTCPSession.DateTimeToNtpTimestamp(RemoteReportTime);
                rtcpSession.ReportReceived(Remote, SenderReport(REMOTE_SSRC, reportNtp, 0));

                Assert.Equal(1.0, Ntp64Timestamp.GetElapsedSeconds(reportNtp, RemoteTime(rtcpSession, OPUS_CLOCK_RATE)), 6);
            }
            finally
            {
                rtcpSession.Close("test done");
            }
        }

        /// <summary>
        /// Until the remote party has sent a sender report there's nothing to put its timestamps on its clock with.
        /// </summary>
        [Fact]
        public void BeforeASenderReport_ThereIsNoRemoteTime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var rtcpSession = CreateReceivingSession(PCMU_CLOCK_RATE);

            try
            {
                rtcpSession.RecordRtpPacketReceived(ReceivedPacket(REMOTE_SSRC, 160));

                Assert.False(rtcpSession.TryGetRemoteNtpTimestamp(160, out _));
            }
            finally
            {
                rtcpSession.Close("test done");
            }
        }

        /// <summary>
        /// RFC 3550 section 6.4.1: a reception report's LSR is from the last sender report of the source it reports
        /// on. A sender report from another SSRC routed to the stream, such as a retransmission stream's, is neither
        /// the LSR nor used for the remote party's time.
        /// </summary>
        [Fact]
        public void ASenderReportFromAnotherSsrc_IsNotUsed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var rtcpSession = CreateReceivingSession(PCMU_CLOCK_RATE);

            try
            {
                rtcpSession.RecordRtpPacketReceived(ReceivedPacket(REMOTE_SSRC, 160));
                rtcpSession.ReportReceived(Remote, SenderReport(REMOTE_SSRC + 1, RTCPSession.DateTimeToNtpTimestamp(RemoteReportTime), 160));

                Assert.False(rtcpSession.TryGetRemoteNtpTimestamp(160, out _));
                Assert.Equal(0u, rtcpSession.GetRtcpReport().ReceiverReport.ReceptionReports.Single().LastSenderReportTimestamp);
            }
            finally
            {
                rtcpSession.Close("test done");
            }
        }

        /// <summary>
        /// Once the remote party has said goodbye to a source, that source's sender report says nothing about the
        /// timestamps of whatever is received next.
        /// </summary>
        [Fact]
        public void AfterTheSourceSaysGoodbye_ThereIsNoRemoteTime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var rtcpSession = CreateReceivingSession(PCMU_CLOCK_RATE);

            try
            {
                rtcpSession.RecordRtpPacketReceived(ReceivedPacket(REMOTE_SSRC, 160));
                rtcpSession.ReportReceived(Remote, SenderReport(REMOTE_SSRC, RTCPSession.DateTimeToNtpTimestamp(RemoteReportTime), 160));
                Assert.True(rtcpSession.TryGetRemoteNtpTimestamp(160, out _));

                rtcpSession.RemoveReceptionReport(REMOTE_SSRC);

                Assert.False(rtcpSession.TryGetRemoteNtpTimestamp(160, out _));
            }
            finally
            {
                rtcpSession.Close("test done");
            }
        }

        /// <summary>
        /// Our own audio, sent before and after a pause in sending, comes out at the receiving stream at the time on
        /// the sender's clock each frame was sent, from one sender report sent before the pause.
        /// </summary>
        [Fact]
        public void OurAudio_IsPutAtTheTimeEachFrameWasSent_AcrossAPause()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var senderClock = time.CreateClock(RemoteReportTime);
            var formats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) };

            var sender = new AudioStream(new RtpSessionConfig(), 0);
            sender.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, formats, MediaStreamStatusEnum.SendOnly);
            sender.DestinationEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);
            sender.CreateRtcpSession("sender", senderClock);
            sender.RtcpSession.Ssrc = sender.LocalTrack.Ssrc;
            sender.RtcpSession.PayloadSampleRateHz = PCMU_CLOCK_RATE;
            var channel = new CapturingRtpChannel();
            sender.AddRtpChannel(channel);

            var receiver = CreateReceiver(new AudioStream(new RtpSessionConfig(), 1), formats);
            var frames = new List<EncodedAudioFrame>();
            ((AudioStream)receiver).OnAudioFrameReceived += frames.Add;

            var sentAt = new List<DateTime>();

            try
            {
                for (int i = 0; i < 3; i++)
                {
                    sentAt.Add(Ntp64Timestamp.GetDatetime(senderClock.NowNtp));
                    sender.SendAudio(160, new byte[160]);
                    time.Advance(0.02);
                }

                var senderReport = sender.RtcpSession.GetRtcpReport();

                time.Advance(3);

                for (int i = 0; i < 2; i++)
                {
                    sentAt.Add(Ntp64Timestamp.GetDatetime(senderClock.NowNtp));
                    sender.SendAudio(160, new byte[160]);
                    time.Advance(0.02);
                }

                foreach (var packet in channel.Packets)
                {
                    receiver.OnReceiveRTPPacket(new RTPHeader(packet), 0, Remote, packet);
                }

                Assert.Null(receiver.GetRemoteWallclockTime(frames[0].RtpTimestamp.Value));

                receiver.RtcpSession.ReportReceived(Remote, senderReport);

                Assert.Equal(sentAt.Count, frames.Count);

                for (int i = 0; i < frames.Count; i++)
                {
                    var remoteTime = receiver.GetRemoteWallclockTime(frames[i].RtpTimestamp.Value);

                    logger.LogDebug("Frame {Index} sent at {SentAt:HH:mm:ss.fffffff}, put at {RemoteTime:HH:mm:ss.fffffff}.", i, sentAt[i], remoteTime);

                    Assert.NotNull(remoteTime);
                    Assert.Equal(DateTimeKind.Utc, remoteTime.Value.Kind);

                    // The sender report's RTP timestamp is truncated to a whole unit, which puts the frames up to a
                    // unit later.
                    Assert.InRange((remoteTime.Value - sentAt[i]).TotalSeconds, -1e-6, 1.0 / PCMU_CLOCK_RATE + 1e-6);
                }
            }
            finally
            {
                sender.RtcpSession.Close("test done");
                receiver.RtcpSession.Close("test done");
                channel.Close("test done");
            }
        }

        /// <summary>
        /// Our audio and video, sent at the same moments from one session's clock, come out at the receiving
        /// streams at the same times, which is what playing them in sync needs.
        /// </summary>
        [Fact]
        public void OurAudioAndVideo_SentTogether_ArePutAtTheSameTimes()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var senderClock = time.CreateClock(RemoteReportTime);
            var audioFormats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) };
            var videoFormats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", VIDEO_CLOCK_RATE, 0, null) };

            var audioSender = new AudioStream(new RtpSessionConfig(), 0);
            audioSender.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, audioFormats, MediaStreamStatusEnum.SendOnly);
            var videoSender = new VideoStream(new RtpSessionConfig(), 0);
            videoSender.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, false, videoFormats, MediaStreamStatusEnum.SendOnly);

            var audioChannel = new CapturingRtpChannel();
            var videoChannel = new CapturingRtpChannel();
            foreach (var (stream, channel, clockRate) in new (MediaStream, CapturingRtpChannel, int)[] { (audioSender, audioChannel, PCMU_CLOCK_RATE), (videoSender, videoChannel, VIDEO_CLOCK_RATE) })
            {
                stream.DestinationEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);
                stream.CreateRtcpSession("sender", senderClock);
                stream.RtcpSession.Ssrc = stream.LocalTrack.Ssrc;
                stream.RtcpSession.PayloadSampleRateHz = clockRate;
                stream.AddRtpChannel(channel);
            }

            var audioReceiver = CreateReceiver(new AudioStream(new RtpSessionConfig(), 0), audioFormats);
            var videoReceiver = CreateReceiver(new VideoStream(new RtpSessionConfig(), 0), videoFormats);

            try
            {
                // Audio every 20 ms, video every 40 ms, starting together.
                for (int i = 0; i < 10; i++)
                {
                    audioSender.SendAudio(160, new byte[160]);
                    if (i % 2 == 0)
                    {
                        videoSender.SendVideo(3600, new byte[100]);
                    }
                    time.Advance(0.02);
                }

                foreach (var (receiver, sender, channel) in new (MediaStream, MediaStream, CapturingRtpChannel)[] { (audioReceiver, audioSender, audioChannel), (videoReceiver, videoSender, videoChannel) })
                {
                    foreach (var packet in channel.Packets)
                    {
                        receiver.OnReceiveRTPPacket(new RTPHeader(packet), 0, Remote, packet);
                    }

                    receiver.RtcpSession.ReportReceived(Remote, sender.RtcpSession.GetRtcpReport());
                }

                var audioTimes = audioChannel.Packets.Select(p => audioReceiver.GetRemoteWallclockTime(new RTPHeader(p).Timestamp).Value).ToList();
                var videoTimes = videoChannel.Packets.Select(p => videoReceiver.GetRemoteWallclockTime(new RTPHeader(p).Timestamp).Value).ToList();

                Assert.Equal(10, audioTimes.Count);
                Assert.Equal(5, videoTimes.Count);

                for (int i = 0; i < videoTimes.Count; i++)
                {
                    Assert.InRange(Math.Abs((videoTimes[i] - audioTimes[2 * i]).TotalSeconds), 0, 1.0 / PCMU_CLOCK_RATE + 1e-6);
                }
            }
            finally
            {
                foreach (var stream in new MediaStream[] { audioSender, videoSender, audioReceiver, videoReceiver })
                {
                    stream.RtcpSession.Close("test done");
                }
                audioChannel.Close("test done");
                videoChannel.Close("test done");
            }
        }

        /// <summary>
        /// A stream with no reporting session has no sender reports to go on.
        /// </summary>
        [Fact]
        public void WithNoRtcpSession_ThereIsNoRemoteTime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            Assert.Null(new AudioStream(new RtpSessionConfig(), 0).GetRemoteWallclockTime(0));
        }

        /// <summary>
        /// A received audio frame carries the RTP timestamp of the packet it came in, which is what the remote
        /// party's time is looked up from. A frame made locally has none.
        /// </summary>
        [Fact]
        public void ReceivedAudioFrames_CarryTheirRtpTimestamp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var formats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) };
            var receiver = (AudioStream)CreateReceiver(new AudioStream(new RtpSessionConfig(), 0), formats);
            var frames = new List<EncodedAudioFrame>();
            receiver.OnAudioFrameReceived += frames.Add;

            try
            {
                foreach (uint timestamp in new uint[] { 4_000_000_000, 4_000_000_160 })
                {
                    var packet = new RTPPacket(160);
                    packet.Header.SyncSource = REMOTE_SSRC;
                    packet.Header.SequenceNumber = (ushort)(timestamp / 160);
                    packet.Header.Timestamp = timestamp;
                    var buffer = packet.GetBytes();
                    receiver.OnReceiveRTPPacket(new RTPHeader(buffer), 0, Remote, buffer);
                }

                Assert.Equal(new uint?[] { 4_000_000_000, 4_000_000_160 }, frames.Select(f => f.RtpTimestamp));
                Assert.Null(new EncodedAudioFrame(0, AudioFormat.Empty, 20, new byte[160]).RtpTimestamp);
            }
            finally
            {
                receiver.RtcpSession.Close("test done");
            }
        }

        [Fact]
        public void Ntp64Timestamp_InterpolateNtpTime_WorksAcrossTheRtpTimestampWrap()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var pair = new TimestampPair { NtpTimestamp = 1000UL << 32, RtpTimestamp = uint.MaxValue - 4_499 };

            ulong tenthOfASecond = (ulong)Math.Round((1UL << 32) / 10.0);

            Assert.Equal((1000UL << 32) + tenthOfASecond, Ntp64Timestamp.InterpolateNtpTime(pair, 4_500, VIDEO_CLOCK_RATE));

            pair = new TimestampPair { NtpTimestamp = 1000UL << 32, RtpTimestamp = 4_500 };

            Assert.Equal((1000UL << 32) - tenthOfASecond, Ntp64Timestamp.InterpolateNtpTime(pair, uint.MaxValue - 4_499, VIDEO_CLOCK_RATE));
        }

        /// <summary>
        /// In February 2036 the NTP seconds field wraps (RFC 5905 section 6), and so does the remote party's time.
        /// </summary>
        [Fact]
        public void Ntp64Timestamp_InterpolateNtpTime_RollsOverWithTheNtpEra()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var pair = new TimestampPair { NtpTimestamp = 0xFFFFFFFF_80000000, RtpTimestamp = 0 };

            var ntp = Ntp64Timestamp.InterpolateNtpTime(pair, (uint)VIDEO_CLOCK_RATE, VIDEO_CLOCK_RATE);

            Assert.Equal(0x00000000_80000000UL, ntp);
            Assert.Equal(new DateTime(2036, 2, 7, 6, 28, 16, 500, DateTimeKind.Utc), Ntp64Timestamp.GetDatetime(ntp));
        }

        [Fact]
        public void Ntp64Timestamp_InterpolateNtpTime_RejectsNoClockRateOrPair()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var pair = new TimestampPair { NtpTimestamp = 1UL << 32, RtpTimestamp = 0 };

            Assert.Throws<ArgumentOutOfRangeException>(() => Ntp64Timestamp.InterpolateNtpTime(pair, 1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => Ntp64Timestamp.InterpolateNtpTime(pair, 1, -8000));
            Assert.Throws<ArgumentNullException>(() => Ntp64Timestamp.InterpolateNtpTime(null, 1, 8000));
        }

        /// <summary>
        /// The UTC time of an NTP timestamp is to the tick, on either side of the 2036 wrap.
        /// </summary>
        [Theory]
        [InlineData("2026-12-21T09:00:00.1234567Z")]
        [InlineData("2036-02-07T06:28:15.9999999Z")]
        [InlineData("2036-02-07T06:28:16.0000001Z")]
        [InlineData("2040-01-01T00:00:00.5000000Z")]
        public void Ntp64Timestamp_GetDatetime_IsTheTimeOfTheTimestamp(string time)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var utc = DateTime.Parse(time, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);

            var converted = Ntp64Timestamp.GetDatetime(RTCPSession.DateTimeToNtpTimestamp(utc));

            Assert.Equal(DateTimeKind.Utc, converted.Kind);
            Assert.InRange(Math.Abs((converted - utc).TotalSeconds), 0, 1e-6);
        }

        /// <summary>
        /// A stream set up to receive from <see cref="Remote"/>, with a reporting session that knows the clock rate
        /// of each format.
        /// </summary>
        private static MediaStream CreateReceiver(MediaStream stream, List<SDPAudioVideoMediaFormat> formats)
        {
            var kind = formats[0].Kind;
            stream.LocalTrack = new MediaStreamTrack(kind, false, formats);
            stream.RemoteTrack = new MediaStreamTrack(kind, true, formats, MediaStreamStatusEnum.SendRecv);
            stream.DestinationEndPoint = Remote;
            stream.ControlDestinationEndPoint = new IPEndPoint(Remote.Address, Remote.Port + 1);
            stream.CreateRtcpSession("receiver");
            stream.SetRtcpRtpClockRate(formats);
            return stream;
        }
    }
}
