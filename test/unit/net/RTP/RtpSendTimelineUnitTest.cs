//-----------------------------------------------------------------------------
// Filename: RtpSendTimelineUnitTest.cs
//
// Description: Tests that frames sent with the duration based send methods
// have their RTP timestamps moved on across a pause in sending, so they agree
// with the sender reports, and that nothing short of a pause moves them
// (issue #1751). Also tests the clock the sender reports are stamped from.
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
    public class RtpSendTimelineUnitTest
    {
        private const int PCMU_CLOCK_RATE = 8000;
        private const int VIDEO_CLOCK_RATE = 90000;
        private const uint AUDIO_FRAME = 160;          // 20 ms at 8 kHz.
        private const double AUDIO_FRAME_SECONDS = 0.02;
        private const uint VIDEO_FRAME = 3000;         // 30 frames a second at 90 kHz.
        private const double VIDEO_FRAME_SECONDS = 1.0 / 30;

        private readonly ILogger logger;

        public RtpSendTimelineUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A time source the tests move on by hand.
        /// </summary>
        private sealed class FakeTime
        {
            private const long TICKS_PER_SECOND = 10_000_000;

            public long Ticks { get; private set; }

            public void Advance(double seconds) => Ticks += (long)Math.Round(seconds * TICKS_PER_SECOND);

            public NtpClock CreateClock(DateTime startUtc) => new NtpClock(() => Ticks, TICKS_PER_SECOND, startUtc);
        }

        /// <summary>
        /// Sends frames through a timeline the way a source would, keeping the duration based
        /// timestamp and recording what the timeline stamped each frame with.
        /// </summary>
        private sealed class Sender
        {
            private readonly RtpSendTimeline _timeline = new RtpSendTimeline();
            private readonly int _clockRate;

            public uint Next { get; set; }
            public double Now { get; set; }
            public List<uint> Sent { get; } = new List<uint>();
            public int Moved { get; private set; }

            public Sender(uint start, double now, int clockRate)
            {
                Next = start;
                Now = now;
                _clockRate = clockRate;
            }

            public uint Send(uint duration)
            {
                uint stamped = _timeline.GetTimestamp(Next, Now, _clockRate);
                if (stamped != Next)
                {
                    Moved++;
                }

                Sent.Add(stamped);
                Next = unchecked(stamped + duration);
                return stamped;
            }

            public void Reset() => _timeline.Reset();
        }

        /// <summary>
        /// Frames sent on time, give or take the jitter of a timer, keep the timestamps the
        /// durations give them.
        /// </summary>
        [Fact]
        public void FramesSentOnTime_KeepTheirTimestamps()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(1_000, 10.0, PCMU_CLOCK_RATE);

            for (int i = 0; i < 1_000; i++)
            {
                // Up to 15 ms either side of when the frame is due, as a 15.6 ms Windows timer gives.
                sender.Now = 10.0 + i * AUDIO_FRAME_SECONDS + ((i % 3) - 1) * 0.015;
                Assert.Equal(1_000u + (uint)i * AUDIO_FRAME, sender.Send(AUDIO_FRAME));
            }

            Assert.Equal(0, sender.Moved);
        }

        /// <summary>
        /// After a pause the next frame is stamped as far on as the time that passed, so it
        /// agrees with the sender reports, whatever the clock rate and however long the pause.
        /// </summary>
        [Theory]
        [InlineData(PCMU_CLOCK_RATE, AUDIO_FRAME, AUDIO_FRAME_SECONDS, 0.5)]
        [InlineData(PCMU_CLOCK_RATE, AUDIO_FRAME, AUDIO_FRAME_SECONDS, 3)]
        [InlineData(VIDEO_CLOCK_RATE, VIDEO_FRAME, VIDEO_FRAME_SECONDS, 0.4)]
        [InlineData(VIDEO_CLOCK_RATE, VIDEO_FRAME, VIDEO_FRAME_SECONDS, 60)]
        // Long enough at 90 kHz that the pause is more than half the 32 bit timestamp space.
        [InlineData(VIDEO_CLOCK_RATE, VIDEO_FRAME, VIDEO_FRAME_SECONDS, 8 * 3600)]
        public void AfterAPause_TheNextFrameIsMovedOnByThePause(int clockRate, uint frame, double frameSeconds, double pauseSeconds)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(5_000, 100.0, clockRate);

            for (int i = 0; i < 50; i++)
            {
                sender.Send(frame);
                sender.Now += frameSeconds;
            }

            uint wouldHaveBeen = sender.Next;
            sender.Now += pauseSeconds;
            uint stamped = sender.Send(frame);

            uint expectedUnits = (uint)((long)Math.Round(pauseSeconds * clockRate) % 4294967296L);
            uint movedBy = unchecked(stamped - wouldHaveBeen);

            logger.LogDebug("{Pause}s pause at {Rate}Hz moved the timestamp on by {MovedBy} units, expected {Expected}.", pauseSeconds, clockRate, movedBy, expectedUnits);

            Assert.True(Math.Abs((long)movedBy - expectedUnits) <= 1, $"moved on by {movedBy} units rather than {expectedUnits}");
            Assert.Equal(1, sender.Moved);

            // And the frames after it carry on from there.
            sender.Now += frameSeconds;
            Assert.Equal(unchecked(stamped + frame), sender.Send(frame));
            Assert.Equal(1, sender.Moved);
        }

        /// <summary>
        /// A source that falls behind and then catches up with a burst of frames, as an
        /// AudioFramePacer does for up to 200 ms, hasn't paused: its audio is continuous and
        /// moving the timestamp would put a gap in it.
        /// </summary>
        [Fact]
        public void ASourceCatchingUpOnLateFrames_KeepsItsTimestamps()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(0, 0, PCMU_CLOCK_RATE);
            double due = 0;

            for (int stall = 0; stall < 20; stall++)
            {
                for (int i = 0; i < 25; i++)
                {
                    sender.Now = due;
                    sender.Send(AUDIO_FRAME);
                    due += AUDIO_FRAME_SECONDS;
                }

                // 200 ms late, then the 10 frames that were missed all at once.
                double lateAt = due + 0.2;
                for (int i = 0; i < 11; i++)
                {
                    sender.Now = lateAt;
                    sender.Send(AUDIO_FRAME);
                    due += AUDIO_FRAME_SECONDS;
                }
            }

            Assert.Equal(0, sender.Moved);
            Assert.Equal(Enumerable.Range(0, sender.Sent.Count).Select(i => (uint)i * AUDIO_FRAME), sender.Sent);
        }

        /// <summary>
        /// A source that sends a second of audio at a time, as soon as it has it, and then waits
        /// for real time to catch up, hasn't paused either.
        /// </summary>
        [Fact]
        public void ASourceSendingAheadInBursts_KeepsItsTimestamps()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(0, 0, PCMU_CLOCK_RATE);

            for (int second = 0; second < 600; second++)
            {
                sender.Now = second;
                for (int i = 0; i < 50; i++)
                {
                    sender.Send(AUDIO_FRAME);
                }
            }

            Assert.Equal(0, sender.Moved);
        }

        /// <summary>
        /// A source whose clock runs a little slow against the system's falls a little further
        /// behind with every frame. That mustn't build up into a jump.
        /// </summary>
        [Fact]
        public void ASourceWithASlowClock_NeverBuildsUpIntoAJump()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(0, 0, PCMU_CLOCK_RATE);
            const double PPM_SLOW = 300;

            // Two hours, by when it's 2.16 s behind the system clock.
            for (int i = 0; i < 2 * 3600 * 50; i++)
            {
                sender.Now = i * AUDIO_FRAME_SECONDS * (1 + PPM_SLOW / 1e6);
                sender.Send(AUDIO_FRAME);
            }

            Assert.Equal(0, sender.Moved);
        }

        /// <summary>
        /// A source whose clock runs a little fast gets ahead of the system's clock with every
        /// frame. A pause after a long while is still moved on by about the time that passed, not
        /// by that less however far ahead the source had got.
        /// </summary>
        [Fact]
        public void ASourceWithAFastClock_IsStillMovedOnByAboutThePause()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(0, 0, PCMU_CLOCK_RATE);
            const double PPM_FAST = 300;
            const double PAUSE_SECONDS = 2;

            // An hour, by when it's 1.08 s ahead of the system clock.
            int frames = 3600 * 50;
            for (int i = 0; i < frames; i++)
            {
                sender.Now = i * AUDIO_FRAME_SECONDS * (1 - PPM_FAST / 1e6);
                sender.Send(AUDIO_FRAME);
            }

            uint wouldHaveBeen = sender.Next;
            sender.Now += AUDIO_FRAME_SECONDS * (1 - PPM_FAST / 1e6) + PAUSE_SECONDS;
            double movedBySeconds = unchecked(sender.Send(AUDIO_FRAME) - wouldHaveBeen) / (double)PCMU_CLOCK_RATE;

            logger.LogDebug("A {Pause}s pause after an hour of a {Ppm} ppm fast source moved the timestamp on by {MovedBy:0.000}s.", PAUSE_SECONDS, PPM_FAST, movedBySeconds);

            // The timeline follows the source to within about 300 ppm of the 60 s it takes to follow, 18 ms.
            Assert.Equal(1, sender.Moved);
            Assert.True(Math.Abs(movedBySeconds - PAUSE_SECONDS) < 0.025, $"moved on by {movedBySeconds:0.000}s for a {PAUSE_SECONDS}s pause");
        }

        /// <summary>
        /// Without a clock rate there's no knowing how far to move the timestamp.
        /// </summary>
        [Fact]
        public void WithNoClockRate_NothingIsMoved()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(0, 0, 0);

            sender.Send(AUDIO_FRAME);
            sender.Now += 5;
            sender.Send(AUDIO_FRAME);

            Assert.Equal(new uint[] { 0, AUDIO_FRAME }, sender.Sent);
        }

        /// <summary>
        /// Once the timeline is reset, for example because a frame was sent with an explicit
        /// timestamp, the next frame starts a new one rather than being measured against the old.
        /// </summary>
        [Fact]
        public void AfterAReset_TheNextFrameStartsANewTimeline()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(0, 0, PCMU_CLOCK_RATE);

            sender.Send(AUDIO_FRAME);
            sender.Now += 5;
            sender.Reset();
            sender.Send(AUDIO_FRAME);

            Assert.Equal(0, sender.Moved);

            // The new timeline measures from that frame.
            sender.Now += 1;
            sender.Send(AUDIO_FRAME);
            Assert.Equal(1, sender.Moved);
        }

        /// <summary>
        /// Moving a timestamp past the top of the 32 bit space wraps it, as RTP timestamps do.
        /// </summary>
        [Fact]
        public void APauseNearTheTopOfTheTimestampSpace_Wraps()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sender = new Sender(uint.MaxValue - 1_000, 0, PCMU_CLOCK_RATE);

            sender.Send(AUDIO_FRAME);
            sender.Now += AUDIO_FRAME_SECONDS + 1;
            uint stamped = sender.Send(AUDIO_FRAME);

            Assert.Equal(unchecked(uint.MaxValue - 1_000 + AUDIO_FRAME + PCMU_CLOCK_RATE), stamped);
        }

        /// <summary>
        /// A change of clock rate, such as a switch to another codec, starts a new timeline: the
        /// old one's due times are in units that no longer apply.
        /// </summary>
        [Fact]
        public void AClockRateChange_StartsANewTimeline()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var timeline = new RtpSendTimeline();

            Assert.Equal(0u, timeline.GetTimestamp(0, 0, PCMU_CLOCK_RATE));
            Assert.Equal(160u, timeline.GetTimestamp(160, 5, 48000));
        }

        /// <summary>
        /// Through an audio stream: the first frame after a pause carries the RTP timestamp a
        /// sender report taken at the same moment states, which is what the remote party maps it
        /// to the wall clock with.
        /// </summary>
        [Fact]
        public void AudioStream_TheFirstFrameAfterAPause_AgreesWithTheSenderReport()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var (stream, channel) = CreateAudioStream(time.CreateClock(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc)));

            try
            {
                for (int i = 0; i < 10; i++)
                {
                    stream.SendAudio(AUDIO_FRAME, new byte[AUDIO_FRAME]);
                    time.Advance(AUDIO_FRAME_SECONDS);
                }

                time.Advance(3);

                var sr = stream.RtcpSession.GetRtcpReport().SenderReport;
                stream.SendAudio(AUDIO_FRAME, new byte[AUDIO_FRAME]);

                var timestamps = Timestamps(channel);
                logger.LogDebug("before the pause {Before}, after it {After}, sender report {Report}.", timestamps[9], timestamps[10], sr.RtpTimestamp);

                // The report's timestamp is truncated from its NTP timestamp, so it can be a unit short.
                Assert.InRange(unchecked((int)(timestamps[10] - sr.RtpTimestamp)), 0, 1);
                Assert.Equal(unchecked(timestamps[9] + AUDIO_FRAME + 3 * PCMU_CLOCK_RATE), timestamps[10]);
            }
            finally
            {
                stream.RtcpSession.Close("test done");
                channel.Close("test done");
            }
        }

        /// <summary>
        /// Frames sent with an explicit timestamp are timed by the application and never moved.
        /// </summary>
        [Fact]
        public void AudioStream_SendAudioAt_IsNeverMoved()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var (stream, channel) = CreateAudioStream(time.CreateClock(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc)));

            try
            {
                stream.SendAudioAt(1_000, AUDIO_FRAME, new byte[AUDIO_FRAME]);
                time.Advance(3);
                stream.SendAudioAt(1_160, AUDIO_FRAME, new byte[AUDIO_FRAME]);
                time.Advance(3);
                // A duration based frame straight after an explicit one starts a new timeline.
                stream.SendAudio(AUDIO_FRAME, new byte[AUDIO_FRAME]);

                Assert.Equal(new uint[] { 1_000, 1_160, 1_320 }, Timestamps(channel));
            }
            finally
            {
                stream.RtcpSession.Close("test done");
                channel.Close("test done");
            }
        }

        /// <summary>
        /// Through a video stream: every packet of the first frame after a pause carries the moved
        /// timestamp.
        /// </summary>
        [Fact]
        public void VideoStream_EveryPacketOfTheFirstFrameAfterAPause_IsMovedOn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var format = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", VIDEO_CLOCK_RATE, 0, null);
            var stream = new VideoStream(new RtpSessionConfig(), 0);
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat> { format }, MediaStreamStatusEnum.SendOnly);
            stream.LocalTrack.Timestamp = 90_000;
            stream.DestinationEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);
            stream.CreateRtcpSession("cname", time.CreateClock(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc)));
            stream.RtcpSession.PayloadSampleRateHz = VIDEO_CLOCK_RATE;
            var channel = new CapturingRtpChannel();
            stream.AddRtpChannel(channel);

            try
            {
                byte[] frame = new byte[2_500]; // three packets at the 1200 byte MTU

                stream.SendVideo(VIDEO_FRAME, frame);
                time.Advance(VIDEO_FRAME_SECONDS);
                stream.SendVideo(VIDEO_FRAME, frame);
                time.Advance(VIDEO_FRAME_SECONDS + 2);
                stream.SendVideo(VIDEO_FRAME, frame);

                Assert.Equal(new uint[] { 90_000, 90_000, 90_000, 93_000, 93_000, 93_000, 276_000, 276_000, 276_000 }, Timestamps(channel));
            }
            finally
            {
                stream.RtcpSession.Close("test done");
                channel.Close("test done");
            }
        }

        /// <summary>
        /// RFC 3550 section 5.1: a track's first timestamp should be random, as its sequence number
        /// and SSRC already are.
        /// </summary>
        [Fact]
        public void LocalTracks_StartAtRandomTimestamps()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var timestamps = Enumerable.Range(0, 4)
                .Select(_ => new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU)).Timestamp)
                .ToList();

            logger.LogDebug("first timestamps {Timestamps}", string.Join(", ", timestamps));

            // Four the same would happen by chance about once in 2^96.
            Assert.True(timestamps.Distinct().Count() > 1);
        }

        /// <summary>
        /// The clock counts on from the time it starts at, at the rate of its time source.
        /// </summary>
        [Fact]
        public void NtpClock_CountsOnFromItsStartTime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var start = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);
            var time = new FakeTime();
            var clock = time.CreateClock(start);

            Assert.Equal(RTCPSession.DateTimeToNtpTimestamp(start), clock.NowNtp);

            time.Advance(1.5);

            Assert.Equal(1.5, clock.ElapsedSeconds, 6);
            Assert.Equal(1.5, Ntp64Timestamp.GetElapsedSeconds(RTCPSession.DateTimeToNtpTimestamp(start), clock.NowNtp), 6);
            Assert.Equal(RTCPSession.To32Bit(clock.NowNtp), clock.NowNtp32);
        }

        /// <summary>
        /// A reading of the clock's time source, such as a capture time, can be put on the clock, including one from
        /// before the clock was created.
        /// </summary>
        [Fact]
        public void NtpClock_PutsAReadingOfItsTimeSourceOnTheClock()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var start = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc);
            var time = new FakeTime();
            time.Advance(10);
            long beforeTheClock = time.Ticks - 5_000_000;
            var clock = time.CreateClock(start);

            time.Advance(2);
            long reading = time.Ticks - 2_500_000;

            Assert.Equal(1.75, clock.GetElapsedSeconds(reading), 6);
            Assert.Equal(-0.5, clock.GetElapsedSeconds(beforeTheClock), 6);
            Assert.Equal(RTCPSession.DateTimeToNtpTimestamp(start.AddSeconds(1.75)), clock.ToNtp(1.75));
            Assert.Equal(RTCPSession.DateTimeToNtpTimestamp(start.AddSeconds(-0.5)), clock.ToNtp(-0.5));
            Assert.Equal(clock.NowNtp, clock.ToNtp(clock.ElapsedSeconds));
        }

        /// <summary>
        /// Timestamped from capture times, a frame is the time since the previous one was captured after it, in RTP
        /// units, at least one unit and wrapping at the top of the timestamp space. The first frame, and the first after a
        /// change of clock rate, keeps the timestamp it was given. A frame captured before the previous one doesn't set
        /// the timeline back.
        /// </summary>
        [Fact]
        public void TimestampsFromCaptureTimes_FollowTheTimeBetweenCaptures()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var timeline = new RtpSendTimeline();

            Assert.Equal(uint.MaxValue - 1000, timeline.GetTimestampFromCaptureTime(uint.MaxValue - 1000, 5.0, VIDEO_CLOCK_RATE));
            Assert.Equal(1999u, timeline.GetTimestampFromCaptureTime(0, 5.0 + 1.0 / 30, VIDEO_CLOCK_RATE));
            Assert.Equal(2000u, timeline.GetTimestampFromCaptureTime(0, 5.0 + 1.0 / 30, VIDEO_CLOCK_RATE));
            Assert.Equal(2000u + 18000, timeline.GetTimestampFromCaptureTime(0, 5.0 + 1.0 / 30 + 0.2, VIDEO_CLOCK_RATE));
            Assert.Equal(7u, timeline.GetTimestampFromCaptureTime(7, 6.0, PCMU_CLOCK_RATE));
            Assert.Equal(7u + 160, timeline.GetTimestampFromCaptureTime(0, 6.02, PCMU_CLOCK_RATE));

            // Captured before the previous frame: a unit on, and the next frame follows from the previous one's time.
            Assert.Equal(7u + 161, timeline.GetTimestampFromCaptureTime(0, 6.0, PCMU_CLOCK_RATE));
            Assert.Equal(7u + 161 + 160, timeline.GetTimestampFromCaptureTime(0, 6.04, PCMU_CLOCK_RATE));
        }

        /// <summary>
        /// The NTP timestamp's seconds field runs out in February 2036 and starts again from zero.
        /// </summary>
        [Fact]
        public void NtpClock_RollsOverWithTheNtpEra()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            var clock = time.CreateClock(new DateTime(2036, 2, 7, 6, 28, 15, DateTimeKind.Utc));

            time.Advance(2);

            Assert.Equal(1u, Ntp64Timestamp.GetSeconds(clock.NowNtp));
            Assert.Equal(RTCPSession.DateTimeToNtpTimestamp(new DateTime(2036, 2, 7, 6, 28, 17, DateTimeKind.Utc)), clock.NowNtp);
        }

        /// <summary>
        /// All the streams of a session stamp their sender reports from the same clock.
        /// </summary>
        [Fact]
        public void AllStreamsInOneSession_ShareAClock()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var session = new RtpSessionBuilder().WithAudioTrack().WithVideoTrack().Build())
            using (var other = new RtpSessionBuilder().WithAudioTrack().Build())
            {
                Assert.Same(session.Clock, session.AudioStream.RtcpSession.Clock);
                Assert.Same(session.Clock, session.VideoStream.RtcpSession.Clock);
                Assert.NotSame(session.Clock, other.AudioStream.RtcpSession.Clock);
            }
        }

        /// <summary>
        /// The round trip time is now less the time of the sender report the remote party echoes
        /// and the delay it reports holding it for (RFC 3550 section 6.4.1). The echoed time is one
        /// of ours, so now has to come from the same clock.
        /// </summary>
        [Fact]
        public void RoundTripTime_IsMeasuredOnTheSenderReportClock()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var time = new FakeTime();
            // Years from the system time, so a round trip measured against the system time would be nonsense.
            var rtcpSession = new RTCPSession(SDPMediaTypesEnum.audio, 1234, "cname", time.CreateClock(new DateTime(2031, 6, 1, 0, 0, 0, DateTimeKind.Utc)));

            try
            {
                rtcpSession.RecordRtpPacketSend(new RTPPacket(10) { Header = new RTPHeader { SyncSource = 1234, Timestamp = 1 } });
                var sr = rtcpSession.GetRtcpReport().SenderReport;

                time.Advance(0.3);

                // The remote party held the report for 100 ms before answering.
                var rr = new ReceptionReportSample(1234, 0, 0, 1, 0, RTCPSession.To32Bit(sr.NtpTimestamp), (uint)(0.1 * 65536));
                rtcpSession.UpdateRoundTripTime(rr);

                logger.LogDebug("round trip {RoundTrip}ms.", rtcpSession.RoundTripTime.TotalMilliseconds);

                Assert.InRange(rtcpSession.RoundTripTime.TotalMilliseconds, 199, 201);
            }
            finally
            {
                rtcpSession.Close("test done");
            }
        }

        /// <summary>
        /// The delay since the last sender report received, which our reception reports carry, is
        /// measured on the same clock as the reports it goes out in.
        /// </summary>
        [Fact]
        public void DelaySinceLastSenderReport_IsMeasuredOnTheSessionClock()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const uint REMOTE_SSRC = 5678;
            var time = new FakeTime();
            var rtcpSession = new RTCPSession(SDPMediaTypesEnum.audio, 1234, "cname", time.CreateClock(new DateTime(2031, 6, 1, 0, 0, 0, DateTimeKind.Utc)));

            try
            {
                rtcpSession.RecordRtpPacketReceived(new RTPPacket(10) { Header = new RTPHeader { SyncSource = REMOTE_SSRC, SequenceNumber = 1, Timestamp = 1 } });

                ulong remoteNtp = RTCPSession.DateTimeToNtpTimestamp(new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc));
                var remoteSr = new RTCPSenderReport(REMOTE_SSRC, remoteNtp, 1, 1, 10, null);
                rtcpSession.ReportReceived(new IPEndPoint(IPAddress.Loopback, 5005), new RTCPCompoundPacket(remoteSr, new RTCPSDesReport(REMOTE_SSRC, "remote")));

                time.Advance(0.5);

                var report = rtcpSession.GetRtcpReport();
                var sample = report.ReceiverReport.ReceptionReports.Single();

                logger.LogDebug("LSR {Lsr}, DLSR {Dlsr}.", sample.LastSenderReportTimestamp, sample.DelaySinceLastSenderReport);

                Assert.Equal(RTCPSession.To32Bit(remoteNtp), sample.LastSenderReportTimestamp);
                Assert.InRange(sample.DelaySinceLastSenderReport, 32767u, 32769u);
            }
            finally
            {
                rtcpSession.Close("test done");
            }
        }

        private static (AudioStream, CapturingRtpChannel) CreateAudioStream(NtpClock clock)
        {
            var format = new SDPAudioVideoMediaFormat(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU));
            var stream = new AudioStream(new RtpSessionConfig(), 0);
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat> { format }, MediaStreamStatusEnum.SendOnly);
            stream.DestinationEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);
            stream.CreateRtcpSession("cname", clock);
            stream.RtcpSession.PayloadSampleRateHz = PCMU_CLOCK_RATE;

            var channel = new CapturingRtpChannel();
            stream.AddRtpChannel(channel);
            return (stream, channel);
        }

        private static List<uint> Timestamps(CapturingRtpChannel channel) =>
            channel.Packets.Select(p => new RTPPacket(p).Header.Timestamp).ToList();
    }
}
