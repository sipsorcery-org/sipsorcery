//-----------------------------------------------------------------------------
// Filename: VideoTestCardSourceUnitTest.cs
//
// Description: Unit tests for the VideoTestCardSource class and the test card
// it draws.
//
// Author(s):
// Claude Code
//
// History:
// 18 Dec 2026  Claude Code    Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.Media;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class VideoTestCardSourceUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public VideoTestCardSourceUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// An encoder for one codec that records what it was asked to do.
        /// </summary>
        private class RecordingVideoEncoder : IVideoEncoder
        {
            public List<VideoFormat> SupportedFormats { get; }
            public List<VideoCodecsEnum> Encoded { get; } = new List<VideoCodecsEnum>();
            public int KeyFramesForced { get; private set; }
            public int DisposeCount { get; private set; }
            public int LastWidth { get; private set; }
            public int LastHeight { get; private set; }
            public int LastSampleLength { get; private set; }

            public RecordingVideoEncoder(VideoCodecsEnum codec, int formatID)
            {
                SupportedFormats = new List<VideoFormat> { new VideoFormat(codec, formatID) };
            }

            public byte[] EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec)
            {
                Encoded.Add(codec);
                LastWidth = width;
                LastHeight = height;
                LastSampleLength = sample.Length;
                return new byte[] { 1, 2, 3 };
            }

            public void ForceKeyFrame() => KeyFramesForced++;

            public void Dispose() => DisposeCount++;

            public byte[] EncodeVideoFaster(RawImage rawImage, VideoCodecsEnum codec) => throw new NotImplementedException();
            public IEnumerable<VideoSample> DecodeVideo(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) => throw new NotImplementedException();
            public IEnumerable<RawImage> DecodeVideoFaster(byte[] encodedSample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) => throw new NotImplementedException();
        }

        private class ThrowingVideoEncoder : RecordingVideoEncoder, IVideoEncoder
        {
            public ThrowingVideoEncoder() : base(VideoCodecsEnum.VP8, 96) { }

            byte[] IVideoEncoder.EncodeVideo(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat, VideoCodecsEnum codec) =>
                throw new InvalidOperationException("Encoder failed.");
        }

        /// <summary>
        /// The single encoder constructor offers that encoder's formats.
        /// </summary>
        [Fact]
        public void OffersTheEncodersFormats()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new RecordingVideoEncoder(VideoCodecsEnum.VP8, 96);
            using var source = new VideoTestCardSource(encoder);

            var formats = source.GetVideoSourceFormats();

            Assert.Single(formats);
            Assert.Equal(VideoCodecsEnum.VP8, formats[0].Codec);
            Assert.Equal(96, formats[0].FormatID);
            Assert.Equal(VideoTestCardSource.DEFAULT_WIDTH, source.Width);
            Assert.Equal(VideoTestCardSource.DEFAULT_HEIGHT, source.Height);
        }

        /// <summary>
        /// The list constructor offers every encoder's formats in the order given, renumbers a payload ID
        /// an earlier format already has (VP8Codec and H264Codec both suggest 100), and leaves a codec to
        /// the first encoder that supports it.
        /// </summary>
        [Fact]
        public void CombinesTheEncodersFormats()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var vp8 = new RecordingVideoEncoder(VideoCodecsEnum.VP8, 100);
            var h264 = new RecordingVideoEncoder(VideoCodecsEnum.H264, 100);
            var vp9 = new RecordingVideoEncoder(VideoCodecsEnum.VP9, 98);
            var secondVp8 = new RecordingVideoEncoder(VideoCodecsEnum.VP8, 120);

            using var source = new VideoTestCardSource(new List<IVideoEncoder> { vp8, h264, vp9, secondVp8 });

            var formats = source.GetVideoSourceFormats();

            Assert.Equal(new[] { VideoCodecsEnum.VP8, VideoCodecsEnum.H264, VideoCodecsEnum.VP9 }, formats.Select(x => x.Codec));
            Assert.Equal(100, formats[0].FormatID);
            Assert.Equal(96, formats[1].FormatID);
            Assert.Equal(98, formats[2].FormatID);
            Assert.Equal(formats.Count, formats.Select(x => x.FormatID).Distinct().Count());

            // The encoder's own list is left alone.
            Assert.Equal(100, h264.SupportedFormats[0].FormatID);
        }

        [Fact]
        public void RejectsMissingEncodersAndBadSizes()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Assert.Throws<ArgumentNullException>(() => new VideoTestCardSource((IVideoEncoder)null));
            Assert.Throws<ArgumentNullException>(() => new VideoTestCardSource((IEnumerable<IVideoEncoder>)null));
            Assert.Throws<ArgumentException>(() => new VideoTestCardSource(new List<IVideoEncoder>()));
            Assert.Throws<ArgumentException>(() => new VideoTestCardSource(new List<IVideoEncoder> { null }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new VideoTestCardSource(new RecordingVideoEncoder(VideoCodecsEnum.VP8, 96), 641, 480));
            Assert.Throws<ArgumentOutOfRangeException>(() => new VideoTestCardSource(new RecordingVideoEncoder(VideoCodecsEnum.VP8, 96), 640, 8));
        }

        /// <summary>
        /// Each frame is encoded by the encoder for the selected codec, at the source's size, and a switch
        /// to another codec, or back, starts that encoder with a key frame.
        /// </summary>
        [Fact]
        public void EncodesWithTheSelectedCodecsEncoder()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var vp8 = new RecordingVideoEncoder(VideoCodecsEnum.VP8, 100);
            var h264 = new RecordingVideoEncoder(VideoCodecsEnum.H264, 100);
            using var source = new VideoTestCardSource(new IVideoEncoder[] { vp8, h264 }, 320, 240);

            var durations = new List<uint>();
            source.OnVideoSourceEncodedSample += (duration, sample) => durations.Add(duration);

            // Nothing is encoded before a format is chosen.
            source.GenerateFrame();
            Assert.Empty(vp8.Encoded);
            Assert.Empty(h264.Encoded);

            var formats = source.GetVideoSourceFormats();
            source.SetVideoSourceFormat(formats.Single(x => x.Codec == VideoCodecsEnum.H264));
            source.GenerateFrame();
            source.GenerateFrame();

            Assert.Equal(new[] { VideoCodecsEnum.H264, VideoCodecsEnum.H264 }, h264.Encoded);
            Assert.Empty(vp8.Encoded);
            Assert.Equal(1, h264.KeyFramesForced);
            Assert.Equal(320, h264.LastWidth);
            Assert.Equal(240, h264.LastHeight);
            Assert.Equal(320 * 240 * 3 / 2, h264.LastSampleLength);

            source.SetVideoSourceFormat(formats.Single(x => x.Codec == VideoCodecsEnum.VP8));
            source.GenerateFrame();

            Assert.Equal(new[] { VideoCodecsEnum.VP8 }, vp8.Encoded);
            Assert.Equal(1, vp8.KeyFramesForced);

            source.SetVideoSourceFormat(formats.Single(x => x.Codec == VideoCodecsEnum.H264));
            source.GenerateFrame();

            Assert.Equal(3, h264.Encoded.Count);
            Assert.Equal(2, h264.KeyFramesForced);

            Assert.Equal(4, durations.Count);
            Assert.All(durations, x => Assert.True(x > 0));

            // Forcing a key frame goes to the selected codec's encoder.
            source.ForceKeyFrame();
            Assert.Equal(3, h264.KeyFramesForced);
            Assert.Equal(1, vp8.KeyFramesForced);
        }

        /// <summary>
        /// The durations sent with the frames follow the clock rather than the frame count, so a frame
        /// that comes late, because a tick was skipped or the source was paused, moves the RTP clock on
        /// by the time that passed.
        /// </summary>
        [Fact]
        public void DurationsFollowTheClock()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new RecordingVideoEncoder(VideoCodecsEnum.VP8, 96);
            using var source = new VideoTestCardSource(encoder, 64, 64);
            source.SetVideoSourceFormat(source.GetVideoSourceFormats()[0]);

            var durations = new List<uint>();
            source.OnVideoSourceEncodedSample += (duration, sample) => durations.Add(duration);

            source.GenerateFrame();
            System.Threading.Thread.Sleep(200);
            source.GenerateFrame();

            // The first lasts a frame period (90 kHz RTP clock at the default 30 frames per second), the
            // second the 200 ms since plus a frame period, less the first's. Sleep can wake a little
            // early, so allow 10 ms.
            Assert.Equal(3000u, durations[0]);
            Assert.True(durations[1] >= 190 * 90, $"The second frame's duration was {durations[1]}.");

            // Frames generated back to back don't make the clock go backwards or stand still.
            source.GenerateFrame();
            source.GenerateFrame();
            Assert.All(durations, x => Assert.True(x > 0));
        }

        [Fact]
        public void RaisesRawFramesAsBgr()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var source = new VideoTestCardSource(new RecordingVideoEncoder(VideoCodecsEnum.VP8, 96), 320, 180);

            int width = 0, height = 0, length = 0;
            VideoPixelFormatsEnum pixelFormat = VideoPixelFormatsEnum.I420;
            int fasterWidth = 0;
            source.OnVideoSourceRawSample += (duration, w, h, sample, format) =>
            {
                width = w;
                height = h;
                length = sample.Length;
                pixelFormat = format;
            };
            source.OnVideoSourceRawSampleFaster += (duration, image) => fasterWidth = image.Width;

            source.GenerateFrame();

            Assert.Equal(320, width);
            Assert.Equal(180, height);
            Assert.Equal(320 * 180 * 3, length);
            Assert.Equal(VideoPixelFormatsEnum.Bgr, pixelFormat);
            Assert.Equal(320, fasterWidth);
        }

        /// <summary>
        /// An encoder that throws is reported through the error event rather than thrown on the timer
        /// thread, where it would end the process.
        /// </summary>
        [Fact]
        public void ReportsAnEncoderException()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var encoder = new ThrowingVideoEncoder();
            using var source = new VideoTestCardSource(encoder, 64, 64);
            source.SetVideoSourceFormat(source.GetVideoSourceFormats()[0]);
            source.OnVideoSourceEncodedSample += (duration, sample) => { };

            string error = null;
            source.OnVideoSourceError += message => error = message;

            source.GenerateFrame();

            Assert.Contains("Encoder failed.", error);
        }

        [Fact]
        public void DisposesEachEncoderOnce()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var vp8 = new RecordingVideoEncoder(VideoCodecsEnum.VP8, 96);
            var vp9 = new RecordingVideoEncoder(VideoCodecsEnum.VP9, 98);
            var source = new VideoTestCardSource(new IVideoEncoder[] { vp8, vp9, vp8 });

            source.Dispose();

            Assert.Equal(1, vp8.DisposeCount);
            Assert.Equal(1, vp9.DisposeCount);

            // A disposed source generates nothing.
            source.OnVideoSourceEncodedSample += (duration, sample) => { };
            source.SetVideoSourceFormat(source.GetVideoSourceFormats()[0]);
            source.GenerateFrame();
            Assert.Empty(vp8.Encoded);
        }

        [Fact]
        public void IgnoresAFrameRateOutOfRange()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var source = new VideoTestCardSource(new RecordingVideoEncoder(VideoCodecsEnum.VP8, 96));

            source.SetFrameRate(0);
            source.SetFrameRate(VideoTestCardSource.MAXIMUM_FRAMES_PER_SECOND + 1);
            Assert.Equal(VideoTestCardSource.DEFAULT_FRAMES_PER_SECOND, source.FramesPerSecond);

            source.SetFrameRate(15);
            Assert.Equal(15, source.FramesPerSecond);
        }

        [Fact]
        public void DrawsColourBars()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            const int width = 1280, height = 720;
            var card = new VideoTestCard(width, height, 30);
            var frame = new byte[card.I420Size];

            card.Draw(frame, 0, new DateTime(2026, 12, 18, 12, 0, 0), "VP8");

            // Top left is the white bar and top right the blue bar (BT.601 75% bar luma).
            Assert.Equal(180, frame[0]);
            Assert.Equal(35, frame[width - 1]);

            // The footer band along the bottom is dark.
            Assert.True(frame[(height - 1) * width] < 40);
        }

        [Fact]
        public void FramesChangeWithTheFrameIndexAndTheClock()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var card = new VideoTestCard(640, 360, 30);
            var now = new DateTime(2026, 12, 18, 12, 0, 0);
            var first = new byte[card.I420Size];
            var same = new byte[card.I420Size];
            var nextFrame = new byte[card.I420Size];
            var nextMillisecond = new byte[card.I420Size];

            card.Draw(first, 42, now, "H264");
            card.Draw(same, 42, now, "H264");
            card.Draw(nextFrame, 43, now, "H264");
            card.Draw(nextMillisecond, 42, now.AddMilliseconds(1), "H264");

            Assert.Equal(first, same);
            Assert.NotEqual(first, nextFrame);
            Assert.NotEqual(first, nextMillisecond);
        }

        /// <summary>
        /// The card can be drawn at sizes and rates far from the 1280x720 it was designed on, with every
        /// shape clipped to the frame.
        /// </summary>
        [Theory]
        [InlineData(16, 16, 1)]
        [InlineData(176, 144, 60)]
        [InlineData(360, 640, 30)]
        [InlineData(1920, 1080, 25)]
        public void DrawsAtAnySize(int width, int height, int fps)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var card = new VideoTestCard(width, height, fps);
            var frame = new byte[card.I420Size];

            for (int i = 0; i < fps * 5; i++)
            {
                card.Draw(frame, i, DateTime.Now, "AV1");
            }

            Assert.Equal(width * height * 3 / 2, frame.Length);
        }
    }
}
