//-----------------------------------------------------------------------------
// Filename: RtpCaptureTimeUnitTest.cs
//
// Description: Tests that frames sent with their capture time are timestamped
// and reported from it rather than from when they were sent, so the time it
// takes to encode a frame doesn't put it out of sync with the session's other
// streams, and the abs-capture-time header extension that carries the capture
// time with the media (issue #1751).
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
    public class RtpCaptureTimeUnitTest
    {
        private const int PCMU_CLOCK_RATE = 8000;
        private const int VIDEO_CLOCK_RATE = 90000;
        private const int ABS_CAPTURE_TIME_ID = 3;
        private const long TICKS_PER_SECOND = 10_000_000;

        private static readonly DateTime SessionStart = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);
        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 12000);

        private readonly ILogger logger;

        public RtpCaptureTimeUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A test clock that only moves when told to. Capture times are readings of it, as they'd be readings of
        /// <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>.
        /// </summary>
        private sealed class FakeTime
        {
            public long Ticks { get; private set; }

            public void Advance(double seconds) => Ticks += (long)Math.Round(seconds * TICKS_PER_SECOND);

            public long Ago(double seconds) => Ticks - (long)Math.Round(seconds * TICKS_PER_SECOND);

            public NtpClock CreateClock() => new NtpClock(() => Ticks, TICKS_PER_SECOND, SessionStart);
        }

        private sealed class Sender<T> where T : MediaStream
        {
            public T Stream { get; set; }
            public CapturingRtpChannel Channel { get; set; }
            public List<uint> Timestamps => Channel.Packets.Select(p => new RTPHeader(p).Timestamp).ToList();

            public void Close()
            {
                Stream.RtcpSession.Close("test done");
                Channel.Close("test done");
            }
        }

        private static Dictionary<int, RTPHeaderExtension> AbsCaptureTime(bool withExtension) => withExtension
            ? new Dictionary<int, RTPHeaderExtension> { { ABS_CAPTURE_TIME_ID, new AbsCaptureTimeExtension(ABS_CAPTURE_TIME_ID) } }
            : null;

        private static Sender<AudioStream> CreateAudioSender(NtpClock clock, bool withExtension = false)
        {
            var formats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) };
            var stream = new AudioStream(new RtpSessionConfig(), 0);
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, formats, MediaStreamStatusEnum.SendOnly, null, AbsCaptureTime(withExtension));
            return Start(stream, clock, PCMU_CLOCK_RATE);
        }

        private static Sender<VideoStream> CreateVideoSender(NtpClock clock, bool withExtension = false)
        {
            var formats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", VIDEO_CLOCK_RATE, 0, null) };
            var stream = new VideoStream(new RtpSessionConfig(), 0);
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, false, formats, MediaStreamStatusEnum.SendOnly, null, AbsCaptureTime(withExtension));
            return Start(stream, clock, VIDEO_CLOCK_RATE);
        }

        private static Sender<T> Start<T>(T stream, NtpClock clock, int clockRate) where T : MediaStream
        {
            stream.LocalTrack.Timestamp = 100_000;
            stream.DestinationEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);
            stream.CreateRtcpSession("sender", clock);
            stream.RtcpSession.Ssrc = stream.LocalTrack.Ssrc;
            stream.RtcpSession.PayloadSampleRateHz = clockRate;
            var channel = new CapturingRtpChannel();
            stream.AddRtpChannel(channel);
            return new Sender<T> { Stream = stream, Channel = channel };
        }

        private static uint SenderReportRtpTimestamp(MediaStream stream) => stream.RtcpSession.GetRtcpReport().SenderReport.RtpTimestamp;

        private static int Units(uint from, uint to) => unchecked((int)(to - from));

        /// <summary>
        /// A sender report pairs an audio frame's timestamp with when it was captured, not when it was sent, so a
        /// report straight after the frame is ahead of the frame by the time it spent being encoded.
        /// </summary>
        [Fact]
        public void Audio_TheSenderReport_PairsTheTimestampWithTheCaptureTime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateAudioSender(time.CreateClock());

            try
            {
                time.Advance(1);
                sender.Stream.SendAudio(160, new byte[160], time.Ago(0.03));

                Assert.InRange(Units(sender.Timestamps.Single(), SenderReportRtpTimestamp(sender.Stream)), 239, 240);
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// Audio timestamps keep following the durations, so the audio stays sample accurate whatever jitter the
        /// capture times have.
        /// </summary>
        [Fact]
        public void Audio_WithJitteryCaptureTimes_StaysSampleAccurate()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateAudioSender(time.CreateClock());
            var jitter = new[] { 0.0, 0.004, -0.003, 0.006, -0.005, 0.001, 0.0, -0.002 };

            try
            {
                foreach (var offset in jitter)
                {
                    time.Advance(0.02);
                    sender.Stream.SendAudio(160, new byte[160], time.Ago(0.01 + offset));
                }

                var timestamps = sender.Timestamps;
                Assert.All(timestamps.Skip(1).Select((ts, i) => Units(timestamps[i], ts)), step => Assert.Equal(160, step));
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// A pause in capturing moves the audio timestamp on even when the frames are sent together afterwards, as a
        /// source that buffers might.
        /// </summary>
        [Fact]
        public void Audio_APauseInCapturing_MovesTheTimestampOn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateAudioSender(time.CreateClock());

            try
            {
                time.Advance(4);
                sender.Stream.SendAudio(160, new byte[160], time.Ago(3.04));
                sender.Stream.SendAudio(160, new byte[160], time.Ago(3.02));
                sender.Stream.SendAudio(160, new byte[160], time.Ago(0.02));

                var timestamps = sender.Timestamps;
                Assert.Equal(160, Units(timestamps[0], timestamps[1]));
                Assert.Equal(3 * PCMU_CLOCK_RATE, Units(timestamps[1], timestamps[2]));
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// An audio frame too big for one packet is split across several. The sender report, from the last of them,
        /// still pairs the frame's timestamp with its capture time.
        /// </summary>
        [Fact]
        public void Audio_AFrameSplitAcrossPackets_IsReportedFromItsCaptureTime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateAudioSender(time.CreateClock());

            try
            {
                time.Advance(1);
                sender.Stream.SendAudio(3000, new byte[3000], time.Ago(0.4));

                Assert.True(sender.Timestamps.Count > 1);
                Assert.InRange(Units(sender.Timestamps[0], SenderReportRtpTimestamp(sender.Stream)), 3199, 3201);
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// A DTMF event sent after the audio stops carries the timestamp where the last frame ended. It's paired with
        /// when it's sent, not put on the last frame's capture time.
        /// </summary>
        [Fact]
        public async System.Threading.Tasks.Task Audio_ADtmfEventSentLater_IsPairedWithWhenItsSent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateAudioSender(time.CreateClock());

            try
            {
                time.Advance(1);
                sender.Stream.SendAudio(160, new byte[160], time.Ago(0.03));
                time.Advance(5);
                await sender.Stream.SendDtmfEvent(new RTPEvent(5, false, RTPEvent.DEFAULT_VOLUME, 480, 101), System.Threading.CancellationToken.None, samplePeriod: 20);

                uint dtmfTimestamp = sender.Timestamps.Last();
                Assert.Equal(160, Units(sender.Timestamps[0], dtmfTimestamp));
                Assert.Equal(dtmfTimestamp, SenderReportRtpTimestamp(sender.Stream));
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// RFC 3550 section 5.1: a video frame's timestamp is its sampling instant, so with capture times each frame is
        /// timestamped from the time since the previous one was captured, whatever duration the source gave.
        /// </summary>
        [Fact]
        public void Video_TimestampsFollowTheCaptureTimes()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateVideoSender(time.CreateClock());
            var captures = new[] { 1.0, 1.033, 1.07, 1.1, 1.2 };

            try
            {
                foreach (var capturedAt in captures)
                {
                    long captureTimestamp = (long)Math.Round(capturedAt * TICKS_PER_SECOND);
                    time.Advance(capturedAt + 0.025 - time.Ticks / (double)TICKS_PER_SECOND);
                    sender.Stream.SendVideo(3000, new byte[100], captureTimestamp);
                }

                var timestamps = sender.Timestamps;
                Assert.Equal(new[] { 0, 2970, 6300, 9000, 18000 }, timestamps.Select(ts => Units(timestamps[0], ts)));
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// Two frames captured at the same time still get timestamps of their own, or the remote party would take
        /// them for one frame.
        /// </summary>
        [Fact]
        public void Video_FramesCapturedAtTheSameTime_GetTimestampsOfTheirOwn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateVideoSender(time.CreateClock());

            try
            {
                time.Advance(1);
                long capturedAt = time.Ago(0.01);
                sender.Stream.SendVideo(3000, new byte[100], capturedAt);
                sender.Stream.SendVideo(3000, new byte[100], capturedAt);

                Assert.Equal(1, Units(sender.Timestamps[0], sender.Timestamps[1]));
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// A frame can't have been captured after it was sent, so a capture time in the future is taken as now.
        /// </summary>
        [Fact]
        public void Video_ACaptureTimeAfterTheSend_IsTakenAsNow()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateVideoSender(time.CreateClock());

            try
            {
                time.Advance(1);
                sender.Stream.SendVideo(3000, new byte[100], time.Ago(0));
                time.Advance(0.04);
                sender.Stream.SendVideo(3000, new byte[100], time.Ago(-5));

                Assert.Equal(3600, Units(sender.Timestamps[0], sender.Timestamps[1]));
                Assert.Equal(sender.Timestamps[1], SenderReportRtpTimestamp(sender.Stream));
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// A send with a capture time that stops early, here because the track isn't sending, doesn't leave its capture
        /// time for the next frame.
        /// </summary>
        [Fact]
        public void ACaptureTime_IsOnlyUsedForItsOwnFrame()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateAudioSender(time.CreateClock());

            try
            {
                time.Advance(1);
                sender.Stream.LocalTrack.StreamStatus = MediaStreamStatusEnum.RecvOnly;
                sender.Stream.SendAudio(160, new byte[160], time.Ago(0.5));
                sender.Stream.LocalTrack.StreamStatus = MediaStreamStatusEnum.SendOnly;
                sender.Stream.SendAudio(160, new byte[160]);

                Assert.Single(sender.Timestamps);
                Assert.InRange(Units(sender.Timestamps[0], SenderReportRtpTimestamp(sender.Stream)), 0, 1);
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// Audio and video captured together, with the video taking much longer to encode, come out at the receiving
        /// streams at the same times when they're sent with their capture times. Sent without them, the video comes
        /// out late by the difference in encoding time.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AudioAndVideoCapturedTogether_ArePutAtTheSameTimes_WhenSentWithTheirCaptureTimes(bool withCaptureTimes)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const double AUDIO_ENCODE_SECONDS = 0.002;
            const double VIDEO_ENCODE_SECONDS = 0.045;

            var time = new FakeTime();
            var clock = time.CreateClock();
            var audio = CreateAudioSender(clock);
            var video = CreateVideoSender(clock);

            var audioReceiver = CreateReceiver(new AudioStream(new RtpSessionConfig(), 0), audio.Stream.LocalTrack.Capabilities);
            var videoReceiver = CreateReceiver(new VideoStream(new RtpSessionConfig(), 0), video.Stream.LocalTrack.Capabilities);

            try
            {
                // Every 20 ms an audio frame is captured and every 40 ms a video frame, both at the same moment, and each
                // is sent once it's encoded.
                var sends = new List<(double SentAt, bool IsVideo, double CapturedAt)>();
                for (int i = 0; i < 50; i++)
                {
                    double capturedAt = 1 + i * 0.02;
                    sends.Add((capturedAt + AUDIO_ENCODE_SECONDS, false, capturedAt));
                    if (i % 2 == 0)
                    {
                        sends.Add((capturedAt + VIDEO_ENCODE_SECONDS, true, capturedAt));
                    }
                }

                foreach (var send in sends.OrderBy(s => s.SentAt))
                {
                    time.Advance(send.SentAt - time.Ticks / (double)TICKS_PER_SECOND);
                    long captureTimestamp = (long)Math.Round(send.CapturedAt * TICKS_PER_SECOND);

                    if (send.IsVideo)
                    {
                        if (withCaptureTimes) video.Stream.SendVideo(3600, new byte[100], captureTimestamp);
                        else video.Stream.SendVideo(3600, new byte[100]);
                    }
                    else
                    {
                        if (withCaptureTimes) audio.Stream.SendAudio(160, new byte[160], captureTimestamp);
                        else audio.Stream.SendAudio(160, new byte[160]);
                    }
                }

                Deliver(audio, audioReceiver);
                Deliver(video, videoReceiver);

                var audioTimes = audio.Timestamps.Select(ts => audioReceiver.GetRemoteWallclockTime(ts).Value).ToList();
                var videoTimes = video.Timestamps.Select(ts => videoReceiver.GetRemoteWallclockTime(ts).Value).ToList();

                var offsets = videoTimes.Select((videoTime, i) => (videoTime - audioTimes[2 * i]).TotalSeconds).ToList();
                logger.LogDebug("Video put after the audio captured with it by {Min:0.0000} to {Max:0.0000} s.", offsets.Min(), offsets.Max());

                double expected = withCaptureTimes ? 0 : VIDEO_ENCODE_SECONDS - AUDIO_ENCODE_SECONDS;
                Assert.All(offsets, offset => Assert.InRange(offset, expected - 0.0002, expected + 0.0002));
            }
            finally
            {
                audio.Close();
                video.Close();
                audioReceiver.RtcpSession.Close("test done");
                videoReceiver.RtcpSession.Close("test done");
            }
        }

        /// <summary>
        /// Once abs-capture-time is agreed, a frame's first packet carries its capture time, on the clock the sender
        /// reports are stamped from, and the frame's other packets don't.
        /// </summary>
        [Fact]
        public void AbsCaptureTime_IsInTheFirstPacketOfAFrame()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var clock = time.CreateClock();
            var sender = CreateVideoSender(clock, withExtension: true);

            try
            {
                time.Advance(1);
                sender.Stream.SendVideo(3000, new byte[2500], time.Ago(0.03));

                var elements = sender.Channel.Packets.Select(AbsCaptureTimeOf).ToList();

                Assert.Equal(3, elements.Count);
                Assert.Equal(clock.ToNtp(0.97), elements[0]);
                Assert.Null(elements[1]);
                Assert.Null(elements[2]);
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// As the extension's description suggests, abs-capture-time is sent again once a second, or sooner if the
        /// remote party couldn't work the capture time out from the last one and the RTP timestamps.
        /// </summary>
        [Fact]
        public void AbsCaptureTime_IsSentOnceASecond_OrWhenTheTimestampsDontTellIt()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var sender = CreateAudioSender(time.CreateClock(), withExtension: true);
            var sentAt = new List<int>();

            try
            {
                for (int i = 0; i < 70; i++)
                {
                    time.Advance(0.03);
                    // Frame 30's capture is 5 ms later than its timestamp says, without being a pause.
                    double encodeDelay = i == 30 ? 0.005 : 0.01;
                    sender.Stream.SendAudio(240, new byte[240], time.Ago(encodeDelay));
                }

                var elements = sender.Channel.Packets.Select(AbsCaptureTimeOf).ToList();
                for (int i = 0; i < elements.Count; i++)
                {
                    if (elements[i].HasValue)
                    {
                        sentAt.Add(i);
                    }
                }

                logger.LogDebug("abs-capture-time sent with frames {Frames}.", string.Join(", ", sentAt));

                // Frame 30 is off by 5 ms, frame 31 by 5 ms the other way from frame 30, and 34 frames of 30 ms after
                // frame 31 a second has passed.
                Assert.Equal(new[] { 0, 30, 31, 65 }, sentAt);
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// Frames sent without a capture time carry the time they were sent, which is what their timestamps stand for.
        /// </summary>
        [Fact]
        public void AbsCaptureTime_WithoutACaptureTime_IsWhenTheFrameWasSent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var clock = time.CreateClock();
            var sender = CreateAudioSender(clock, withExtension: true);

            try
            {
                time.Advance(2);
                sender.Stream.SendAudio(160, new byte[160]);

                Assert.Equal(clock.ToNtp(2), AbsCaptureTimeOf(sender.Channel.Packets.Single()));
            }
            finally
            {
                sender.Close();
            }
        }

        /// <summary>
        /// A received abs-capture-time is kept on the remote track with the RTP timestamp of its packet.
        /// </summary>
        [Fact]
        public void AbsCaptureTime_Received_IsKeptOnTheRemoteTrack()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var clock = time.CreateClock();
            var sender = CreateVideoSender(clock, withExtension: true);
            var receiver = CreateReceiver(new VideoStream(new RtpSessionConfig(), 0), sender.Stream.LocalTrack.Capabilities, withExtension: true);

            try
            {
                Assert.Null(receiver.RemoteTrack.LastAbsoluteCaptureTimestamp);

                time.Advance(1);
                sender.Stream.SendVideo(3000, new byte[100], time.Ago(0.03));
                Deliver(sender, receiver);

                var received = receiver.RemoteTrack.LastAbsoluteCaptureTimestamp;
                Assert.NotNull(received);
                Assert.Equal(clock.ToNtp(0.97), received.NtpTimestamp);
                Assert.Equal(sender.Timestamps.Single(), received.RtpTimestamp);
            }
            finally
            {
                sender.Close();
                receiver.RtcpSession.Close("test done");
            }
        }

        [Fact]
        public void AbsCaptureTime_IsKnownByItsUri_ForAudioAndVideo()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            Assert.IsType<AbsCaptureTimeExtension>(RTPHeaderExtension.GetRTPHeaderExtension(4, AbsCaptureTimeExtension.RTP_HEADER_EXTENSION_URI, SDPMediaTypesEnum.audio));
            Assert.IsType<AbsCaptureTimeExtension>(RTPHeaderExtension.GetRTPHeaderExtension(4, AbsCaptureTimeExtension.RTP_HEADER_EXTENSION_URI, SDPMediaTypesEnum.video));
            Assert.Null(RTPHeaderExtension.GetRTPHeaderExtension(4, AbsCaptureTimeExtension.RTP_HEADER_EXTENSION_URI, SDPMediaTypesEnum.text));
        }

        /// <summary>
        /// The element is the capture time, or the capture time and an estimated capture clock offset. Anything else
        /// can't be read.
        /// </summary>
        [Theory]
        [InlineData(8, true)]
        [InlineData(16, true)]
        [InlineData(3, false)]
        [InlineData(9, false)]
        public void AbsCaptureTime_Unmarshal_ReadsTheCaptureTime(int length, bool readable)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var data = Enumerable.Range(1, length).Select(b => (byte)b).ToArray();
            var value = new AbsCaptureTimeExtension(1).Unmarshal(new RTPHeader { Timestamp = 1234 }, data);

            if (readable)
            {
                var pair = Assert.IsType<TimestampPair>(value);
                Assert.Equal(0x0102030405060708UL, pair.NtpTimestamp);
                Assert.Equal(1234u, pair.RtpTimestamp);
            }
            else
            {
                Assert.Null(value);
            }
        }

        private static ulong? AbsCaptureTimeOf(byte[] packet)
        {
            var element = new RTPHeader(packet).GetHeaderExtensions().FirstOrDefault(e => e.Id == ABS_CAPTURE_TIME_ID);
            return element == null ? (ulong?)null : System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(element.Data);
        }

        private static T CreateReceiver<T>(T stream, List<SDPAudioVideoMediaFormat> formats, bool withExtension = false) where T : MediaStream
        {
            var kind = formats[0].Kind;
            stream.LocalTrack = new MediaStreamTrack(kind, false, formats);
            stream.RemoteTrack = new MediaStreamTrack(kind, true, formats, MediaStreamStatusEnum.SendRecv, null, AbsCaptureTime(withExtension));
            stream.DestinationEndPoint = Remote;
            stream.ControlDestinationEndPoint = new IPEndPoint(Remote.Address, Remote.Port + 1);
            stream.CreateRtcpSession("receiver");
            stream.SetRtcpRtpClockRate(formats);
            return stream;
        }

        private static void Deliver<T>(Sender<T> sender, MediaStream receiver) where T : MediaStream
        {
            foreach (var packet in sender.Channel.Packets)
            {
                receiver.OnReceiveRTPPacket(new RTPHeader(packet), 0, Remote, packet);
            }

            receiver.RtcpSession.ReportReceived(Remote, sender.Stream.RtcpSession.GetRtcpReport());
        }
    }
}
