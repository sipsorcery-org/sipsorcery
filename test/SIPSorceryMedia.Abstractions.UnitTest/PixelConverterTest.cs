//-----------------------------------------------------------------------------
// Filename: PixelConverterTest.cs
//
// Description: Unit tests for the pixel conversion methods.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 17 Nov 2020  Aaron Clauson	Created, Dublin, Ireland.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Xunit;

namespace SIPSorceryMedia.Abstractions.UnitTest
{
    public class PixelConverterTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public PixelConverterTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogger.GetLogger(output).CreateLogger(this.GetType().Name);
        }

        /// <summary>
        /// Tests that a BGR24 bitmap can be round tripped to I420 and back again.
        /// </summary>
        [WindowsFact]
        public unsafe void RoundtripBgr24ToI420Test()
        {
            Bitmap bmp = new Bitmap("img/ref-bgr24.bmp");

            // BGR formats get recognised as RGB but when rendered by WPF are treated as BGR.
            Assert.Equal(PixelFormat.Format24bppRgb, bmp.PixelFormat);

            byte[] buffer = BitmapToBuffer(bmp, out int stride);

            byte[] i420 = PixelConverter.BGRtoI420(buffer, bmp.Width, bmp.Height, stride);
            byte[] bgr = PixelConverter.I420toBGR(i420, bmp.Width, bmp.Height, out int rtStride);

            fixed (byte* s = bgr)
            {
                Bitmap roundTripBmp = new Bitmap(bmp.Width, bmp.Height, rtStride, PixelFormat.Format24bppRgb, (IntPtr)s);
                roundTripBmp.Save("RoundtripBgr24ToI420Test.bmp");
                roundTripBmp.Dispose();
            }

            bmp.Dispose();
        }

        /// <summary>
        /// Tests that a BGRA32 bitmap can be round tripped to I420 and back again.
        /// </summary>
        [WindowsFact]
        public unsafe void RoundtripBgra32ToI420Test()
        {
            Bitmap bmp = new Bitmap("img/ref-bgra32.bmp");

            Assert.Equal(PixelFormat.Format32bppRgb, bmp.PixelFormat);

            byte[] buffer = BitmapToBuffer(bmp, out int stride);

            // The buffer is BGRA, so it needs the BGRA converter. Using RGBAtoI420 here silently
            // swapped the red and blue channels; the test only saved the result so never caught it.
            byte[] i420 = PixelConverter.BGRAtoI420(buffer, bmp.Width, bmp.Height, stride);
            byte[] bgr = PixelConverter.I420toBGR(i420, bmp.Width, bmp.Height, out int rtStride);

            fixed (byte* s = bgr)
            {
                Bitmap roundTripBmp = new Bitmap(bmp.Width, bmp.Height, rtStride, PixelFormat.Format24bppRgb, (IntPtr)s);
                roundTripBmp.Save("RoundtripBgra32ToI420Test.bmp");
                roundTripBmp.Dispose();
            }

            bmp.Dispose();
        }

        /// <summary>
        /// Tests that a known image in I420 (ffmpeg -pix_fmt yuv420p) can be converted to a bitmap.
        /// </summary>
        [WindowsFact]
         public unsafe void ConvertKnownI420ToBGRTest()
        {
            int width = 640;
            int height = 480;

            byte[] i420 = File.ReadAllBytes("img/ref-i420.yuv");
            byte[] bgr = PixelConverter.I420toBGR(i420, width, height, out int rtStride);

            fixed (byte* s = bgr)
            {
                Bitmap bmp = new Bitmap(width,height, rtStride, PixelFormat.Format24bppRgb, (IntPtr)s);
                bmp.Save("ConvertKnownI420ToBGRTest.bmp");
                bmp.Dispose();
            }
        }

        /// <summary>
        /// Tests that a known image in NV12 (ffmpeg -pix_fmt nv12) can be converted to a bitmap.
        /// </summary>
        [WindowsFact]
        public unsafe void ConvertKnownNV12ToBGRTest()
        {
            logger.LogDebug("--> " + System.Reflection.MethodBase.GetCurrentMethod().Name);
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            int width = 640;
            int height = 480;
            int stride = width * 3;

            byte[] nv12 = File.ReadAllBytes("img/ref-nv12.yuv");
            byte[] bgr = PixelConverter.NV12toBGR(nv12, width, height, stride);

            fixed (byte* s = bgr)
            {
                Bitmap bmp = new Bitmap(width, height, stride, PixelFormat.Format24bppRgb, (IntPtr)s);
                bmp.Save("ConvertKnownNV12ToBGRTest.bmp");
                bmp.Dispose();
            }
        }
          
        /// <summary>
        /// Tests that an I420 buffer with an odd height (as in height % 2 != 0) can be converted to BGR.
        /// </summary>
        [Fact]
        public unsafe void ConvertOddDimensionI420ToBGRTest()
        {
            int width = 4;
            int height = 3;

            byte[] i420 = new byte[20];
            byte[] bgr = PixelConverter.I420toBGR(i420, width, height, out _);

            Assert.NotNull(bgr);
            Assert.Equal(36, bgr.Length);
        }

        /// <summary>
        /// Tests that an I420 buffer with less than the required data throws an exception.
        /// </summary>
        [Fact]
        public unsafe void WrongSizeI420ToBGRTest()
        {
            int width = 720;
            int height = 405;

            byte[] i420 = new byte[width * height * 3/2];
            Assert.Throws<ApplicationException>(() => PixelConverter.I420toBGR(i420, width, height, out _));
        }

        /// <summary>
        /// Tests that a 480p image can be converted to I420 and back successfully.
        /// </summary>
        [WindowsFact]
        public unsafe void Roundtrip_Bitmap_640x480()
        {
            int width = 640;
            int height = 480;

            using (Bitmap bmp = new Bitmap($"img/testpattern_{width}x{height}.bmp"))
            {
                byte[] bgr = BitmapToBuffer(bmp, out int stride);

                byte[] i420 = PixelConverter.BGRtoI420(bgr, width, height, stride);

                Assert.NotNull(i420);

                byte[] rtBgr = PixelConverter.I420toBGR(i420, width, height, out int rtStride);

                Assert.NotNull(rtBgr);

                fixed (byte* pBgr = rtBgr)
                {
                    Bitmap rtBmp = new Bitmap(width, height, rtStride, System.Drawing.Imaging.PixelFormat.Format24bppRgb, new IntPtr(pBgr));
                    rtBmp.Save($"roundtrip_bitmap_{width}x{height}.bmp");
                    rtBmp.Dispose();
                }
            }
        }

        /// <summary>
        /// Tests that an image with an uneven height can be converted to I420 and back successfully.
        /// </summary>
        [WindowsFact]
        public unsafe void Roundtrip_Bitmap_720x405()
        {
            int width = 720;
            int height = 405;

            using (Bitmap bmp = new Bitmap($"img/testpattern_{width}x{height}.bmp"))
            {
                byte[] bgr = BitmapToBuffer(bmp, out int stride);

                byte[] i420 = PixelConverter.BGRtoI420(bgr, width, height, stride);

                Assert.NotNull(i420);

                byte[] rtBgr = PixelConverter.I420toBGR(i420, width, height, out int rtStride);

                Assert.NotNull(rtBgr);
                Assert.Equal(874800, rtBgr.Length);

                fixed (byte* pBgr = rtBgr)
                {
                    Bitmap rtBmp = new Bitmap(width, height, rtStride, System.Drawing.Imaging.PixelFormat.Format24bppRgb, new IntPtr(pBgr));
                    rtBmp.Save($"roundtrip_bitmap_{width}x{height}.bmp");
                    rtBmp.Dispose();
                }
            }
        }

        /// <summary>
        /// Tests that an image with an uneven width can be converted to I420 and back successfully.
        /// </summary>
        [WindowsFact]
        public unsafe void Roundtrip_Bitmap_719x404()
        {
            int width = 719;
            int height = 404;

            using (Bitmap bmp = new Bitmap($"img/testpattern_{width}x{height}.bmp"))
            {
                byte[] bgr = BitmapToBuffer(bmp, out int stride);

                byte[] i420 = PixelConverter.BGRtoI420(bgr, width, height, stride);

                Assert.NotNull(i420);

                byte[] rtBgr = PixelConverter.I420toBGR(i420, width, height, out int rtStride);

                Assert.NotNull(rtBgr);

                fixed (byte* pBgr = rtBgr)
                {
                    Bitmap rtBmp = new Bitmap(width, height, rtStride, System.Drawing.Imaging.PixelFormat.Format24bppRgb, new IntPtr(pBgr));
                    rtBmp.Save($"roundtrip_bitmap_{width}x{height}.bmp");
                    rtBmp.Dispose();
                }
            }
        }

        /// <summary>
        /// Tests that an image with an uneven width and height can be converted to I420 and back successfully.
        /// </summary>
        [WindowsFact]
        public unsafe void Roundtrip_Bitmap_719x405()
        {
            int width = 719;
            int height = 405;

            using (Bitmap bmp = new Bitmap($"img/testpattern_{width}x{height}.bmp"))
            {
                byte[] bgr = BitmapToBuffer(bmp, out int stride);

                byte[] i420 = PixelConverter.BGRtoI420(bgr, width, height, stride);

                Assert.NotNull(i420);

                byte[] rtBgr = PixelConverter.I420toBGR(i420, width, height, out int rtStride);

                Assert.NotNull(rtBgr);

                fixed (byte* pBgr = rtBgr)
                {
                    Bitmap rtBmp = new Bitmap(width, height, rtStride, System.Drawing.Imaging.PixelFormat.Format24bppRgb, new IntPtr(pBgr));
                    rtBmp.Save($"roundtrip_bitmap_{width}x{height}.bmp");
                    rtBmp.Dispose();
                }
            }
        }

        /// <summary>
        /// Tests that a known NV12 image can be converted to I420 and the resulting
        /// image can be rendered to a bitmap.
        /// </summary>
        [WindowsFact]
        public unsafe void ConvertNV12ToI420Test()
        {
            logger.LogDebug("--> " + System.Reflection.MethodBase.GetCurrentMethod().Name);
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            int width = 640;
            int height = 480;

            byte[] nv12 = File.ReadAllBytes("img/ref-nv12.yuv");
            byte[] i420 = PixelConverter.NV12toI420(nv12, width, height);

            Assert.NotNull(i420);
            // I420 and NV12 have the same size: Y + UV = width*height + (width/2)*(height/2)*2
            Assert.Equal(nv12.Length, i420.Length);

            // Convert the I420 to BGR for visual verification.
            byte[] bgr = PixelConverter.I420toBGR(i420, width, height, out int stride);

            fixed (byte* s = bgr)
            {
                Bitmap bmp = new Bitmap(width, height, stride, PixelFormat.Format24bppRgb, (IntPtr)s);
                bmp.Save("ConvertNV12ToI420Test.bmp");
                bmp.Dispose();
            }
        }

        /// <summary>
        /// Tests that a known I420 image can be converted to NV12 and the resulting
        /// image can be rendered to a bitmap.
        /// </summary>
        [WindowsFact]
        public unsafe void ConvertI420ToNV12Test()
        {
            logger.LogDebug("--> " + System.Reflection.MethodBase.GetCurrentMethod().Name);
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            int width = 640;
            int height = 480;
            int stride = width * 3;

            byte[] i420 = File.ReadAllBytes("img/ref-i420.yuv");
            byte[] nv12 = PixelConverter.I420toNV12(i420, width, height);

            Assert.NotNull(nv12);
            // I420 and NV12 have the same size: Y + UV = width*height + (width/2)*(height/2)*2
            Assert.Equal(i420.Length, nv12.Length);

            // Convert the NV12 to BGR for visual verification.
            byte[] bgr = PixelConverter.NV12toBGR(nv12, width, height, stride);

            fixed (byte* s = bgr)
            {
                Bitmap bmp = new Bitmap(width, height, stride, PixelFormat.Format24bppRgb, (IntPtr)s);
                bmp.Save("ConvertI420ToNV12Test.bmp");
                bmp.Dispose();
            }
        }

        /// <summary>
        /// Tests that an NV12 buffer can be round tripped to I420 and back to NV12.
        /// </summary>
        [Fact]
        public void RoundtripNV12ToI420Test()
        {
            logger.LogDebug("--> " + System.Reflection.MethodBase.GetCurrentMethod().Name);
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            int width = 640;
            int height = 480;

            byte[] originalNv12 = File.ReadAllBytes("img/ref-nv12.yuv");
            byte[] i420 = PixelConverter.NV12toI420(originalNv12, width, height);
            byte[] roundtripNv12 = PixelConverter.I420toNV12(i420, width, height);

            Assert.Equal(originalNv12.Length, roundtripNv12.Length);

            // The round-tripped NV12 should be identical to the original.
            for (int i = 0; i < originalNv12.Length; i++)
            {
                Assert.Equal(originalNv12[i], roundtripNv12[i]);
            }
        }

        /// <summary>
        /// Tests that an I420 buffer can be round tripped to NV12 and back to I420.
        /// </summary>
        [Fact]
        public void RoundtripI420ToNV12Test()
        {
            logger.LogDebug("--> " + System.Reflection.MethodBase.GetCurrentMethod().Name);
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            int width = 640;
            int height = 480;

            byte[] originalI420 = File.ReadAllBytes("img/ref-i420.yuv");
            byte[] nv12 = PixelConverter.I420toNV12(originalI420, width, height);
            byte[] roundtripI420 = PixelConverter.NV12toI420(nv12, width, height);

            Assert.Equal(originalI420.Length, roundtripI420.Length);

            // The round-tripped I420 should be identical to the original.
            for (int i = 0; i < originalI420.Length; i++)
            {
                Assert.Equal(originalI420[i], roundtripI420[i]);
            }
        }

        /// <summary>
        /// Tests that NV12 to I420 conversion works with odd dimensions.
        /// </summary>
        [Fact]
        public void ConvertOddDimensionNV12ToI420Test()
        {
            int width = 5;
            int height = 3;
            int ySize = width * height;
            int uvWidth = (width + 1) / 2;
            int uvHeight = (height + 1) / 2;
            int uvSize = uvWidth * uvHeight * 2;

            byte[] nv12 = new byte[ySize + uvSize];
            byte[] i420 = PixelConverter.NV12toI420(nv12, width, height);

            Assert.NotNull(i420);
            Assert.Equal(nv12.Length, i420.Length);
        }

        /// <summary>
        /// Tests that I420 to NV12 conversion works with odd dimensions.
        /// </summary>
        [Fact]
        public void ConvertOddDimensionI420ToNV12Test()
        {
            int width = 5;
            int height = 3;
            int ySize = width * height;
            int uvWidth = (width + 1) / 2;
            int uvHeight = (height + 1) / 2;
            int uvSize = uvWidth * uvHeight * 2;

            byte[] i420 = new byte[ySize + uvSize];
            byte[] nv12 = PixelConverter.I420toNV12(i420, width, height);

            Assert.NotNull(nv12);
            Assert.Equal(i420.Length, nv12.Length);
        }

        /// <summary>
        /// Tests that an NV12 buffer with less than the required data throws an exception.
        /// </summary>
        [Fact]
        public void WrongSizeNV12ToI420Test()
        {
            int width = 720;
            int height = 480;
            int expectedSize = width * height * 3 / 2;

            // Provide a buffer that is too small.
            byte[] nv12 = new byte[expectedSize - 1];
            Assert.Throws<ApplicationException>(() => PixelConverter.NV12toI420(nv12, width, height));
        }

        /// <summary>
        /// Tests that an I420 buffer with less than the required data throws an exception.
        /// </summary>
        [Fact]
        public void WrongSizeI420ToNV12Test()
        {
            int width = 720;
            int height = 480;
            int expectedSize = width * height * 3 / 2;

            // Provide a buffer that is too small.
            byte[] i420 = new byte[expectedSize - 1];
            Assert.Throws<ApplicationException>(() => PixelConverter.I420toNV12(i420, width, height));
        }

        /// <summary>
        /// Tests that ToI420 dispatches each 32 bits per pixel format to the converter matching its
        /// channel order. A solid red source is used because a red/blue mix-up is unmissable in the
        /// result, whereas the mean channel values of a photographic reference barely move.
        /// </summary>
        [Theory]
        [InlineData(VideoPixelFormatsEnum.Bgra)]
        [InlineData(VideoPixelFormatsEnum.Rgba)]
        public void ToI420PreservesChannelOrderTest(VideoPixelFormatsEnum pixelFormat)
        {
            int width = 16;
            int height = 16;

            // A solid red image laid out in the byte order the pixel format advertises.
            byte[] sample = new byte[width * height * 4];
            for (int i = 0; i < width * height; i++)
            {
                if (pixelFormat == VideoPixelFormatsEnum.Bgra)
                {
                    sample[i * 4] = 0;          // B
                    sample[i * 4 + 1] = 0;      // G
                    sample[i * 4 + 2] = 255;    // R
                }
                else
                {
                    sample[i * 4] = 255;        // R
                    sample[i * 4 + 1] = 0;      // G
                    sample[i * 4 + 2] = 0;      // B
                }

                sample[i * 4 + 3] = 255;        // A
            }

#pragma warning disable CS0618 // Deliberately exercising the obsolete overload.
            byte[] i420 = PixelConverter.ToI420(width, height, sample, pixelFormat);
#pragma warning restore CS0618

            byte[] bgr = PixelConverter.I420toBGR(i420, width, height, out int stride);

            // Sample the centre so any edge handling in the chroma subsampling is not in play.
            int offset = (height / 2) * stride + (width / 2) * 3;
            byte b = bgr[offset];
            byte g = bgr[offset + 1];
            byte r = bgr[offset + 2];

            logger.LogDebug("{PixelFormat} round tripped to B={B} G={G} R={R}.", pixelFormat, b, g, r);

            // The YUV round trip is lossy, so allow generous tolerances. A swapped red and blue
            // channel would put the 255 into b and leave r at 0, which these comfortably catch.
            Assert.True(r > 200, $"Expected a red result but got B={b} G={g} R={r}.");
            Assert.True(b < 60, $"Expected no blue in the result but got B={b} G={g} R={r}.");
        }

        /// <summary>
        /// Tests that the I420 to BGR and RGB conversions, which use SIMD where they can, give the same bytes as
        /// converting a pixel at a time. The sizes cover rows shorter than a vector, every length of row left over
        /// after the last vector and every amount of row padding.
        /// </summary>
        [Theory]
        [InlineData(VideoPixelFormatsEnum.Bgr)]
        [InlineData(VideoPixelFormatsEnum.Rgb)]
        public void I420ToPackedRgbMatchesScalarForAllSizesTest(VideoPixelFormatsEnum pixelFormat)
        {
            var random = new Random(12345);

            for (int width = 1; width <= 70; width++)
            {
                for (int height = 1; height <= 7; height++)
                {
                    // The exact size, so that a read past the end of the sample would be an error.
                    byte[] i420 = new byte[width * height + (width + 1) / 2 * ((height + 1) / 2) * 2];
                    random.NextBytes(i420);

                    AssertMatchesScalar(i420, width, height, pixelFormat);
                }
            }
        }

        /// <summary>
        /// Tests that the I420 to BGR and RGB conversions give the same bytes as converting a pixel at a time for
        /// every combination of Y, Cb and Cr.
        /// </summary>
        [Theory]
        [InlineData(VideoPixelFormatsEnum.Bgr)]
        [InlineData(VideoPixelFormatsEnum.Rgb)]
        public void I420ToPackedRgbMatchesScalarForAllColoursTest(VideoPixelFormatsEnum pixelFormat)
        {
            // Each frame has one Cb value, with Y changing down it and Cr changing across it.
            const int size = 512;
            const int ySize = size * size;
            const int uvSize = ySize / 4;
            byte[] i420 = new byte[ySize + uvSize * 2];

            for (int i = 0; i < ySize; i++)
            {
                i420[i] = (byte)(i / size / 2);
            }

            for (int i = 0; i < uvSize; i++)
            {
                i420[ySize + uvSize + i] = (byte)i;
            }

            for (int cb = 0; cb <= 255; cb++)
            {
                i420.AsSpan(ySize, uvSize).Fill((byte)cb);
                AssertMatchesScalar(i420, size, size, pixelFormat);
            }
        }

        /// <summary>
        /// Tests that images with odd widths and heights convert to I420 with the chroma in the right place. Each
        /// 2x2 block is one colour, so an odd sized image has the same chroma planes as the image with its last
        /// column and row repeated to make the size even.
        /// </summary>
        [Theory]
        [InlineData(VideoPixelFormatsEnum.Bgr)]
        [InlineData(VideoPixelFormatsEnum.Bgra)]
        [InlineData(VideoPixelFormatsEnum.Rgb)]
        [InlineData(VideoPixelFormatsEnum.Rgba)]
        public void ToI420OddDimensionsMatchEvenTest(VideoPixelFormatsEnum pixelFormat)
        {
            var random = new Random(12345);
            int bytesPerPixel = pixelFormat == VideoPixelFormatsEnum.Bgra || pixelFormat == VideoPixelFormatsEnum.Rgba ? 4 : 3;

            foreach (var (width, height) in OddAndEvenSizes())
            {
                int evenWidth = (width + 1) / 2 * 2;
                int evenHeight = (height + 1) / 2 * 2;
                int evenStride = evenWidth * bytesPerPixel;
                byte[] even = new byte[evenStride * evenHeight];

                for (int row = 0; row < evenHeight; row += 2)
                {
                    for (int col = 0; col < evenWidth; col += 2)
                    {
                        var pixel = even.AsSpan(row * evenStride + col * bytesPerPixel, bytesPerPixel);
                        random.NextBytes(pixel);
                        pixel.CopyTo(even.AsSpan(row * evenStride + (col + 1) * bytesPerPixel));
                    }

                    even.AsSpan(row * evenStride, evenStride).CopyTo(even.AsSpan((row + 1) * evenStride));
                }

                byte[] sample = Crop(even, evenStride, width * bytesPerPixel, height);

                byte[] evenI420 = PixelConverter.ToI420(evenWidth, evenHeight, evenStride, even, pixelFormat);
                byte[] i420 = PixelConverter.ToI420(width, height, width * bytesPerPixel, sample, pixelFormat);

                byte[] expected = Crop(evenI420, evenWidth, width, height).Concat(evenI420.Skip(evenWidth * evenHeight)).ToArray();
                Assert.True(expected.AsSpan().SequenceEqual(i420), $"{pixelFormat} to I420 is wrong at {width}x{height}.");
            }
        }

        /// <summary>
        /// Tests that I420 and NV12 images with odd widths and heights take their chroma from the right place when
        /// converted to RGB. They have the same chroma planes as an image one bigger, so the pixels have to match it.
        /// </summary>
        [Fact]
        public void I420AndNV12OddDimensionsMatchEvenTest()
        {
            var random = new Random(12345);

            foreach (var (width, height) in OddAndEvenSizes())
            {
                int evenWidth = (width + 1) / 2 * 2;
                int evenHeight = (height + 1) / 2 * 2;
                byte[] even = new byte[evenWidth * evenHeight * 3 / 2];
                random.NextBytes(even);

                byte[] i420 = Crop(even, evenWidth, width, height).Concat(even.Skip(evenWidth * evenHeight)).ToArray();

                byte[] expected = Crop(PixelConverter.I420toBGR(even, evenWidth, evenHeight, out int evenStride), evenStride, width * 3, height);
                byte[] bgr = Crop(PixelConverter.I420toBGR(i420, width, height, out int stride), stride, width * 3, height);
                Assert.True(expected.AsSpan().SequenceEqual(bgr), $"I420 to BGR is wrong at {width}x{height}.");

                byte[] nv12 = PixelConverter.I420toNV12(i420, width, height);
                byte[] nv12Bgr = PixelConverter.NV12toBGR(nv12, width, height, width * 3);
                Assert.True(expected.AsSpan().SequenceEqual(nv12Bgr), $"NV12 to BGR is wrong at {width}x{height}.");

                expected = Crop(PixelConverter.I420toRGB(even, evenWidth, evenHeight, out evenStride), evenStride, width * 3, height);
                byte[] rgb = Crop(PixelConverter.I420toRGB(i420, width, height, out stride), stride, width * 3, height);
                Assert.True(expected.AsSpan().SequenceEqual(rgb), $"I420 to RGB is wrong at {width}x{height}.");
            }
        }

        private static IEnumerable<(int Width, int Height)> OddAndEvenSizes()
        {
            for (int width = 1; width <= 40; width++)
            {
                for (int height = 1; height <= 9; height++)
                {
                    yield return (width, height);
                }
            }
        }

        /// <summary>
        /// Copies the start of each row, so the result has no padding between its rows.
        /// </summary>
        private static byte[] Crop(byte[] buffer, int stride, int rowLength, int rows)
        {
            byte[] result = new byte[rowLength * rows];

            for (int row = 0; row < rows; row++)
            {
                buffer.AsSpan(row * stride, rowLength).CopyTo(result.AsSpan(row * rowLength));
            }

            return result;
        }

        private static void AssertMatchesScalar(byte[] i420, int width, int height, VideoPixelFormatsEnum pixelFormat)
        {
            bool isBgr = pixelFormat == VideoPixelFormatsEnum.Bgr;
            byte[] expected = ScalarI420ToPackedRgb(i420, width, height, isBgr, out int expectedStride);

            byte[] actual = isBgr
                ? PixelConverter.I420toBGR(i420, width, height, out int stride)
                : PixelConverter.I420toRGB(i420, width, height, out stride);

            Assert.Equal(expectedStride, stride);
            Assert.True(expected.AsSpan().SequenceEqual(actual), $"{pixelFormat} array differs at {width}x{height}.");

            // A writer can hand out a buffer that has been used before, and the row padding still has to be zero.
            var writer = new UsedBufferWriter(expected.Length);
            int written = isBgr
                ? PixelConverter.I420toBGR(writer, i420, width, height, out stride)
                : PixelConverter.I420toRGB(writer, i420, width, height, out stride);

            Assert.Equal(expectedStride, stride);
            Assert.Equal(expected.Length, written);
            Assert.Equal(expected.Length, writer.WrittenCount);
            Assert.True(expected.AsSpan().SequenceEqual(writer.Buffer.AsSpan(0, written)), $"{pixelFormat} writer differs at {width}x{height}.");
            Assert.True(writer.Buffer.AsSpan(written).IndexOfAnyExcept(UsedBufferWriter.Filler) < 0, $"{pixelFormat} wrote past the end at {width}x{height}.");
        }

        /// <summary>
        /// Converts I420 a pixel at a time.
        /// </summary>
        private static byte[] ScalarI420ToPackedRgb(byte[] i420, int width, int height, bool isBgr, out int stride)
        {
            int ySize = width * height;
            int uOffset = ySize;
            int uvWidth = (width + 1) / 2;
            int vOffset = ySize + uvWidth * ((height + 1) / 2);
            stride = (width * 3 + 3) / 4 * 4;
            byte[] result = new byte[stride * height];

            for (int row = 0; row < height; row++)
            {
                for (int col = 0; col < width; col++)
                {
                    int uvPosn = col / 2 + row / 2 * uvWidth;
                    int luma = (i420[row * width + col] - 16) * 76309 + 32768;
                    int cb = i420[uOffset + uvPosn] - 128;
                    int cr = i420[vOffset + uvPosn] - 128;

                    byte r = (byte)Math.Clamp((luma + 104597 * cr) >> 16, 0, 255);
                    byte g = (byte)Math.Clamp((luma - 25675 * cb - 53279 * cr) >> 16, 0, 255);
                    byte b = (byte)Math.Clamp((luma + 132201 * cb) >> 16, 0, 255);

                    int posn = row * stride + col * 3;
                    result[posn] = isBgr ? b : r;
                    result[posn + 1] = g;
                    result[posn + 2] = isBgr ? r : b;
                }
            }

            return result;
        }

        /// <summary>
        /// A buffer writer whose buffer starts out full of non-zero bytes, with some to spare at the end.
        /// </summary>
        private sealed class UsedBufferWriter : IBufferWriter<byte>
        {
            public const byte Filler = 0xa5;

            public byte[] Buffer { get; }

            public int WrittenCount { get; private set; }

            public UsedBufferWriter(int size)
            {
                Buffer = new byte[size + 64];
                Buffer.AsSpan().Fill(Filler);
            }

            public void Advance(int count) => WrittenCount += count;

            public Memory<byte> GetMemory(int sizeHint = 0) => Buffer;

            public Span<byte> GetSpan(int sizeHint = 0) => Buffer;
        }

        private static byte[] BitmapToBuffer(Bitmap bitmap, out int stride)
        {
            BitmapData bmpdata = null;

            try
            {
                bmpdata = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, bitmap.PixelFormat);
                stride = bmpdata.Stride;
                int numbytes = stride * bitmap.Height;
                byte[] bytedata = new byte[numbytes];
                IntPtr ptr = bmpdata.Scan0;

                Marshal.Copy(ptr, bytedata, 0, numbytes);

                return bytedata;
            }
            finally
            {
                if (bmpdata != null)
                {
                    bitmap.UnlockBits(bmpdata);
                }
            }
        }
    }
}
