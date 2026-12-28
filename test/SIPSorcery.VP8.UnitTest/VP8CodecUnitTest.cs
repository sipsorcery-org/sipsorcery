//-----------------------------------------------------------------------------
// Filename: VP8CodecUnitTest.cs
//
// Description: Unit tests for logic in VP8Codec.cs.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 11 Nov 2020	Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Drawing;
using System.IO;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace Vpx.Net.UnitTest
{
    public class VP8CodecUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public VP8CodecUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogger.GetLogger(output).CreateLogger(this.GetType().Name);
        }

        [WindowsFact]
        public unsafe void DecodeKeyFrame()
        {
            string hexKeyFrame = File.ReadAllText("testpattern_keyframe.vp8");
            byte[] buffer = HexStr.ParseHexStr(hexKeyFrame.Trim());

            VP8Codec vp8Codec = new VP8Codec();

            var rgbSamples = vp8Codec.DecodeVideo(buffer, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.VP8);

            Assert.Single(rgbSamples);

            var rgbSample = rgbSamples.First();

            fixed (byte* bmpPtr = rgbSample.Sample)
            {
                Bitmap bmp = new Bitmap((int)rgbSample.Width, (int)rgbSample.Height, (int)rgbSample.Width * 3, System.Drawing.Imaging.PixelFormat.Format24bppRgb, new IntPtr(bmpPtr));
                bmp.Save("decodekeyframe.bmp");
                bmp.Dispose();
            }
        }

        /// <summary>
        /// Tests that a change of frame size part way through a GOP is encoded as a key frame at the new size, the same
        /// frame a new codec produces, as there is no reference frame of that size to predict from.
        /// </summary>
        [Fact]
        public void EncodeVideoSizeChangeMidGop()
        {
            var small = Vp8GoldenScenario.Create("Small", 64, 48, VideoPixelFormatsEnum.I420, frameCount: 2);
            var large = Vp8GoldenScenario.Create("Large", 96, 64, VideoPixelFormatsEnum.I420, frameCount: 1);

            var codec = new VP8Codec();
            codec.EncodeVideo(64, 48, small.CreateFrame(0), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8);
            byte[] inter = codec.EncodeVideo(64, 48, small.CreateFrame(1), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8);

            byte[] resized = codec.EncodeVideo(96, 64, large.CreateFrame(0), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8);
            byte[] fromNewCodec = new VP8Codec().EncodeVideo(96, 64, large.CreateFrame(0), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8);

            // Bit 0 of the frame tag is 0 for a key frame and 1 for an inter frame (RFC 6386 section 9.1).
            Assert.Equal(1, inter[0] & 0x01);
            Assert.Equal(0, resized[0] & 0x01);
            Assert.Equal(fromNewCodec, resized);
        }

        /// <summary>A gradient that moves a pixel each frame, with the chroma rounded up for odd sizes.</summary>
        internal static byte[] Gradient(int width, int height, int index)
        {
            int cw = (width + 1) / 2, ch = (height + 1) / 2;
            var frame = new byte[width * height + 2 * cw * ch];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    frame[y * width + x] = (byte)(48 + Math.Abs((x + 2 * y + index) % 256 - 128));
                }
            }
            for (int i = 0; i < cw * ch; i++)
            {
                frame[width * height + i] = (byte)(100 + i % cw * 40 / cw);
                frame[width * height + cw * ch + i] = (byte)(150 - i / cw * 40 / ch);
            }
            return frame;
        }

        private static double Psnr(byte[] a, byte[] b)
        {
            Assert.Equal(a.Length, b.Length);
            double sse = 0;
            for (int i = 0; i < a.Length; i++)
            {
                sse += (a[i] - b[i]) * (a[i] - b[i]);
            }
            return sse == 0 ? 100 : 10 * Math.Log10(255.0 * 255 * a.Length / sse);
        }

        private static byte[] Decode(VP8Codec codec, byte[] frame, VideoPixelFormatsEnum format = VideoPixelFormatsEnum.I420) =>
            Assert.Single(codec.DecodeVideo(frame, format, VideoCodecsEnum.VP8)).Sample;

        /// <summary>Any size goes both ways, whole macroblocks or not, down to one pixel.</summary>
        [Theory]
        [InlineData(1, 1)]
        [InlineData(15, 17)]
        [InlineData(97, 61)]
        [InlineData(320, 180)]
        [InlineData(641, 481)]
        public void AnySize_RoundTrips(int width, int height)
        {
            using var codec = new VP8Codec { BaseQIndex = 10, FrameRate = 30 };
            for (int i = 0; i < 4; i++)
            {
                byte[] source = Gradient(width, height, i);
                byte[] encoded = codec.EncodeVideo(width, height, source, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8);
                var decoded = Assert.Single(codec.DecodeVideo(encoded, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8));
                Assert.Equal(((uint)width, (uint)height), (decoded.Width, decoded.Height));
                double psnr = Psnr(source, decoded.Sample);
                Assert.True(psnr > 38, $"Frame {i}: {psnr:F1} dB.");
            }
        }

        /// <summary>
        /// A packed frame's row stride is in bytes, not pixels: getting it wrong smears the picture sideways. The two
        /// encode methods give the same frame, the pointer one also from rows with padding between them.
        /// </summary>
        [Theory]
        [InlineData(VideoPixelFormatsEnum.Rgb, 3)]
        [InlineData(VideoPixelFormatsEnum.Bgr, 3)]
        [InlineData(VideoPixelFormatsEnum.Rgba, 4)]
        [InlineData(VideoPixelFormatsEnum.Bgra, 4)]
        public unsafe void PackedPixels_RoundTrip(VideoPixelFormatsEnum format, int bytesPerPixel)
        {
            const int width = 98, height = 62, stride = width * 4 + 24;
            var source = new byte[width * height * bytesPerPixel];
            var padded = new byte[stride * height];
            bool rgb = format == VideoPixelFormatsEnum.Rgb || format == VideoPixelFormatsEnum.Rgba;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int p = (y * width + x) * bytesPerPixel;
                    source[p + (rgb ? 0 : 2)] = (byte)(60 + x);
                    source[p + 1] = (byte)(60 + y);
                    source[p + (rgb ? 2 : 0)] = 90;
                }
                Array.Copy(source, y * width * bytesPerPixel, padded, y * stride, width * bytesPerPixel);
            }

            using var codec = new VP8Codec { BaseQIndex = 4, FrameRate = 30 };
            byte[] encoded = codec.EncodeVideo(width, height, source, format, VideoCodecsEnum.VP8);

            byte[] decoded = Decode(codec, encoded, VideoPixelFormatsEnum.Rgb);
            int row = decoded.Length / height;
            foreach ((int x, int y) in new[] { (4, 4), (90, 5), (5, 55), (88, 54), (49, 31) })
            {
                int p = y * row + x * 3;
                Assert.InRange(decoded[p], 60 + x - 8, 60 + x + 8);
                Assert.InRange(decoded[p + 1], 60 + y - 8, 60 + y + 8);
                Assert.InRange(decoded[p + 2], 82, 98);
            }

            using var other = new VP8Codec { BaseQIndex = 4, FrameRate = 30 };
            fixed (byte* p = padded)
            {
                var image = new RawImage { Width = width, Height = height, Stride = stride, Sample = (IntPtr)p, PixelFormat = format };
                Assert.Equal(encoded, other.EncodeVideoFaster(image, VideoCodecsEnum.VP8));
            }
        }

        /// <summary>
        /// The coded bitrate follows the target, and a change to it, on content that would take more.
        /// </summary>
        [Fact]
        public void TargetBitrate_IsMet()
        {
            const int width = 320, height = 240, second = 30;
            var scenario = Vp8GoldenScenario.Create("Bitrate", width, height, VideoPixelFormatsEnum.I420, frameCount: 0);
            using var codec = new VP8Codec { FrameRate = 30, TargetBitrateKbps = 300, KeyframeIntervalFrames = 1000 };
            int n = 0;
            double Kbps(int seconds)
            {
                long bytes = 0;
                for (int i = 0; i < seconds * second; i++)
                {
                    bytes += codec.EncodeVideo(width, height, scenario.CreateFrame(n++), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8).Length;
                }
                return bytes * 8 / 1000.0 / seconds;
            }

            Kbps(2);   // The first key frame's bits are paid back.
            Assert.InRange(Kbps(4), 240, 360);
            codec.TargetBitrateKbps = 1000;
            Kbps(1);
            Assert.InRange(Kbps(4), 800, 1200);
        }

        [Theory]
        [InlineData(640, 480, 921)]
        [InlineData(1280, 720, 2764)]
        [InlineData(1920, 1080, 6220)]
        [InlineData(16, 16, 100)]
        public void DefaultBitrate_FollowsTheFrameSize(int width, int height, int kbps) =>
            Assert.Equal(kbps, VP8Codec.DefaultBitrateKbps(width, height));

        [Theory]
        [InlineData(640, 480, 16, 1)]
        [InlineData(1280, 720, 16, 2)]
        [InlineData(1920, 1080, 16, 4)]
        [InlineData(3840, 2160, 16, 8)]
        [InlineData(1920, 1080, 2, 2)]
        public void DefaultThreads_FollowTheFrameSizeAndProcessors(int width, int height, int cores, int threads) =>
            Assert.Equal(threads, VP8Codec.ThreadsForFrameSize(width, height, cores));

        /// <summary>A fixed quantiser changes from one frame to the next without a key frame, and back.</summary>
        [Fact]
        public void BaseQIndex_IsFixedAndCanChange()
        {
            var scenario = Vp8GoldenScenario.Create("Q", 320, 240, VideoPixelFormatsEnum.I420, frameCount: 0);
            using var codec = new VP8Codec { FrameRate = 30 };
            Assert.Equal(-1, codec.BaseQIndex);
            int n = 0;
            byte[] Next() => codec.EncodeVideo(320, 240, scenario.CreateFrame(n++), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8);

            codec.BaseQIndex = 20;
            byte[] key = Next();
            byte[] fine = Next();
            codec.BaseQIndex = 110;
            byte[] coarse = Next();
            Assert.True(coarse.Length * 3 < fine.Length, $"{coarse.Length} bytes at 110, {fine.Length} at 20.");
            codec.BaseQIndex = -1;
            Next();
            Assert.Equal(4, codec.FramesSinceLastKeyframe);
            Assert.Equal(0, key[0] & 1);
        }

        [Fact]
        public void Settings_OutOfRange_Throw()
        {
            using var codec = new VP8Codec();
            Assert.Throws<ArgumentOutOfRangeException>(() => codec.BaseQIndex = 128);
            Assert.Throws<ArgumentOutOfRangeException>(() => codec.BaseQIndex = -2);
            Assert.Throws<ArgumentOutOfRangeException>(() => codec.TargetBitrateKbps = -1);
            Assert.Throws<ArgumentOutOfRangeException>(() => codec.Speed = 0);
            Assert.Throws<ArgumentOutOfRangeException>(() => codec.Speed = 17);
            Assert.Throws<ArgumentOutOfRangeException>(() => codec.Threads = 65);
            Assert.Throws<ArgumentOutOfRangeException>(() => codec.FrameRate = -1);
            Assert.Throws<NotSupportedException>(() => codec.EncodeVideo(0, 16, new byte[0], VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8));
            Assert.Throws<NotSupportedException>(() => codec.EncodeVideo(16384, 16, new byte[16384 * 24], VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8));
        }

        /// <summary>
        /// A timer source calls the codec from a different thread pool thread each frame, and the application changes
        /// settings from others: every frame still follows from the one before.
        /// </summary>
        [Fact]
        public void CallsFromManyThreads_KeepTheStreamDecodable()
        {
            using var encoder = new VP8Codec { FrameRate = 30, BaseQIndex = 20 };
            using var decoder = new VP8Codec();
            for (int i = 0; i < 24; i++)
            {
                byte[] source = Gradient(176, 144, i), encoded = null;
                var encode = new System.Threading.Thread(() => encoded = encoder.EncodeVideo(176, 144, source, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8));
                var change = new System.Threading.Thread(() =>
                {
                    encoder.Speed = 4 + i % 8;
                    encoder.Threads = 1 + i / 8;
                });
                encode.Start();
                change.Start();
                encode.Join();
                change.Join();
                Assert.True(Psnr(source, Decode(decoder, encoded)) > 34);
                Assert.False(decoder.KeyFrameRequired);
            }
        }

        /// <summary>Codecs that are dropped rather than disposed are collected, with an encoder's threads running.</summary>
        [Fact]
        public void UndisposedCodecs_AreCollected()
        {
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
            static WeakReference Drop()
            {
                var codec = new VP8Codec { Threads = 4 };
                Decode(codec, codec.EncodeVideo(176, 144, Gradient(176, 144, 0), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP8));
                return new WeakReference(codec);
            }

            WeakReference dropped = Drop();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(dropped.IsAlive);
        }
    }
}
