using System;
using System.Buffers;
using System.Runtime.CompilerServices;

#if NET8_0_OR_GREATER
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
#endif

namespace SIPSorceryMedia.Abstractions
{
    /// <summary>
    /// Converts video frames between the raw pixel formats used by the media pipeline.
    /// </summary>
    /// <remarks>
    /// Conversions between RGB and YUV (I420, NV12) use ITU-R BT.601 limited range YCbCr, the
    /// colour space that VP8, H264 and browsers use for standard definition and WebRTC video:
    /// Y spans 16 to 235 and Cb/Cr span 16 to 240, centred on 128. The arithmetic is 16.16 fixed
    /// point, which matches the floating point BT.601 equations to within one code value.
    ///
    /// When the width or height is odd the last column or row still has chroma of its own, so the chroma
    /// planes are (width + 1) / 2 samples across and (height + 1) / 2 down.
    /// </remarks>
    public class PixelConverter
    {
        // ITU-R BT.601 limited range coefficients scaled by 2^16. The chroma rows are rounded so that
        // each sums to exactly zero, which keeps every grey at Cb = Cr = 128.
        private const int FixedPointShift = 16;
        private const int FixedPointHalf = 1 << (FixedPointShift - 1);

        // RGB to YCbCr:
        //   Y  =  16 + 0.256788 R + 0.504129 G + 0.097906 B
        //   Cb = 128 - 0.148223 R - 0.290993 G + 0.439216 B
        //   Cr = 128 + 0.439216 R - 0.367788 G - 0.071427 B
        private const int YFromR = 16829;
        private const int YFromG = 33039;
        private const int YFromB = 6416;
        private const int UFromR = -9714;
        private const int UFromG = -19070;
        private const int UFromB = 28784;
        private const int VFromR = 28784;
        private const int VFromG = -24103;
        private const int VFromB = -4681;
        private const int YBias = (16 << FixedPointShift) + FixedPointHalf;
        private const int UVBias = (128 << FixedPointShift) + FixedPointHalf;

        // YCbCr to RGB:
        //   R = 1.164384 (Y - 16)                        + 1.596027 (Cr - 128)
        //   G = 1.164384 (Y - 16) - 0.391762 (Cb - 128)  - 0.812968 (Cr - 128)
        //   B = 1.164384 (Y - 16) + 2.017232 (Cb - 128)
        private const int RgbFromY = 76309;
        private const int RFromV = 104597;
        private const int GFromU = -25675;
        private const int GFromV = -53279;
        private const int BFromU = 132201;

        /// <summary>
        /// BT.601 limited range luma for an 8 bit RGB pixel. The result is always within 16 to 235.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte RgbToY(int r, int g, int b)
            => (byte)((YFromR * r + YFromG * g + YFromB * b + YBias) >> FixedPointShift);

        /// <summary>
        /// BT.601 limited range blue difference chroma (Cb) for an 8 bit RGB pixel. The result is always
        /// within 16 to 240.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte RgbToU(int r, int g, int b)
            => (byte)((UFromR * r + UFromG * g + UFromB * b + UVBias) >> FixedPointShift);

        /// <summary>
        /// BT.601 limited range red difference chroma (Cr) for an 8 bit RGB pixel. The result is always
        /// within 16 to 240.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte RgbToV(int r, int g, int b)
            => (byte)((VFromR * r + VFromG * g + VFromB * b + UVBias) >> FixedPointShift);

        /// <summary>
        /// Converts a BT.601 limited range YCbCr sample to 8 bit RGB, clamping anything outside the RGB cube.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void YuvToRgb(int y, int u, int v, out byte r, out byte g, out byte b)
        {
            // An arithmetic right shift floors, so adding half before it rounds negative values correctly too.
            int luma = (y - 16) * RgbFromY + FixedPointHalf;
            int cb = u - 128;
            int cr = v - 128;

            r = ClampToByte((luma + RFromV * cr) >> FixedPointShift);
            g = ClampToByte((luma + GFromU * cb + GFromV * cr) >> FixedPointShift);
            b = ClampToByte((luma + BFromU * cb) >> FixedPointShift);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte ClampToByte(int value) => (byte)(value < 0 ? 0 : value > 255 ? 255 : value);

        [Obsolete("Use overload with stride parameter in order to deal with uneven dimensions.")]
        public static byte[] ToI420(int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat)
        {
            switch (pixelFormat)
            {
                case VideoPixelFormatsEnum.I420:
                    return sample;
                case VideoPixelFormatsEnum.Bgra:
                    return PixelConverter.BGRAtoI420(sample, width, height, width * 4);
                case VideoPixelFormatsEnum.Rgba:
                    return PixelConverter.RGBAtoI420(sample, width, height, width * 4);
                case VideoPixelFormatsEnum.Bgr:
                    return PixelConverter.BGRtoI420(sample, width, height, width * 3);
                case VideoPixelFormatsEnum.Rgb:
                    return PixelConverter.RGBtoI420(sample, width, height, width * 3);
                default:
                    throw new ApplicationException($"Pixel format {pixelFormat} does not have an I420 conversion implemented.");
            }
        }

        /// <summary>
        /// Attempts to convert an image buffer into an I420 format.
        /// </summary>
        /// <param name="width">The width of the image in pixels.</param>
        /// <param name="height">The height of the image in pixels.</param>
        /// <param name="stride">The stride of the image. Currently this method can only convert RGB and BGR
        /// formats. For those formats the stride is typically: width x bytes per pixel. For example for
        /// a 640x480 RGB sample stride=640x3. For a 640x480 BGRA sample stride=640x4. Note in some cases 
        /// the stride could be greater than the width x bytes per pixel.</param>
        /// <param name="sample">The buffer containing the image data.</param>
        /// <param name="pixelFormat">The pixel format of the image.</param>
        /// <returns>If successful a buffer containing an I420 formatted image sample.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="ToI420(IBufferWriter{byte}, int, int, int, ReadOnlySpan{byte}, VideoPixelFormatsEnum)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] ToI420(int width, int height, int stride, byte[] sample, VideoPixelFormatsEnum pixelFormat)
        {
            switch (pixelFormat)
            {
                case VideoPixelFormatsEnum.I420:
                    // No conversion needed.
                    return sample;
                case VideoPixelFormatsEnum.Bgra:
                    return PixelConverter.BGRAtoI420(sample, width, height, stride);
                case VideoPixelFormatsEnum.Bgr:
                    return PixelConverter.BGRtoI420(sample, width, height, stride);
                case VideoPixelFormatsEnum.Rgba:
                    return PixelConverter.RGBAtoI420(sample, width, height, stride);
                case VideoPixelFormatsEnum.Rgb:
                    return PixelConverter.RGBtoI420(sample, width, height, stride);
                case VideoPixelFormatsEnum.NV12:
                    return PixelConverter.NV12toI420(sample, width, height);
                default:
                    throw new ApplicationException($"Pixel format {pixelFormat} does not have an I420 conversion implemented.");
            }
        }

        /// <summary>
        /// Attempts to convert an image buffer into an I420 format.
        /// </summary>
        /// <param name="output">The buffer writer to write the I420 data to.</param>
        /// <param name="width">The width of the image in pixels.</param>
        /// <param name="height">The height of the image in pixels.</param>
        /// <param name="stride">
        /// The stride of the image. Currently this method can only convert RGB and BGR formats. For those formats the
        /// stride is typically: width x bytes per pixel. For example for a 640x480 RGB sample stride=640x3. For a 640x480
        /// BGRA sample stride=640x4. Note in some cases the stride could be greater than the width x bytes per pixel.
        /// </param>
        /// <param name="sample">The buffer containing the image data.</param>
        /// <param name="pixelFormat">The pixel format of the image.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int ToI420(IBufferWriter<byte> output, int width, int height, int stride, ReadOnlySpan<byte> sample, VideoPixelFormatsEnum pixelFormat)
        {
            switch (pixelFormat)
            {
                case VideoPixelFormatsEnum.I420:
                    // No conversion needed.
                    output.Write(sample);
                    return sample.Length;
                case VideoPixelFormatsEnum.Bgra:
                    return PixelConverter.BGRAtoI420(output, sample, width, height, stride);
                case VideoPixelFormatsEnum.Bgr:
                    return PixelConverter.BGRtoI420(output, sample, width, height, stride);
                case VideoPixelFormatsEnum.Rgba:
                    return PixelConverter.RGBAtoI420(output, sample, width, height, stride);
                case VideoPixelFormatsEnum.Rgb:
                    return PixelConverter.RGBtoI420(output, sample, width, height, stride);
                case VideoPixelFormatsEnum.NV12:
                    return PixelConverter.NV12toI420(output, sample, width, height);
                default:
                    throw new ApplicationException($"Pixel format {pixelFormat} does not have an I420 conversion implemented.");
            }
        }

        [Obsolete("Use overload with stride parameter in order to deal with uneven dimensions.")]
        public static byte[] RGBAtoI420(byte[] rgba, int width, int height)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            return RGBAtoI420(rgba, width, height, width * 4);
#pragma warning restore CS0618 // Type or member is obsolete
        }

        /// <summary>
        /// Converts an RGBA sample to an I420 formatted sample.
        /// </summary>
        /// <param name="rgba">The RGBA image sample.</param>
        /// <param name="width">The width in pixels of the RGBA sample.</param>
        /// <param name="height">The height in pixels of the RGBA sample.</param>
        /// <param name="stride">The stride of the RGBA sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>An I420 buffer representing the source image.</returns>
        /// <remarks>
        /// <para>
        /// <sealso href="https://docs.microsoft.com/en-us/previous-versions/visualstudio/hh394035(v=vs.105)">https://docs.microsoft.com/en-us/previous-versions/visualstudio/hh394035(v=vs.105)</sealso>
        /// <sealso href="http://qiita.com/gomachan7/items/54d43693f943a0986e95">http://qiita.com/gomachan7/items/54d43693f943a0986e95</sealso>
        /// </para>
        /// <para>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="RGBAtoI420(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int, int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </para>
        /// </remarks>
        public static byte[] RGBAtoI420(byte[] rgba, int width, int height, int stride, int dop = 1)
        {
            RGBAtoI420Validation(rgba, width, height, stride, out var uOffset, out var vOffset, out var outputSize);

            var buffer = new byte[outputSize];

            RGBAtoI420Core(buffer, rgba, width, height, stride, uOffset, vOffset);

            return buffer;
        }

        /// <summary>
        /// Converts an RGBA sample to an I420 formatted sample.
        /// </summary>
        /// <param name="bufferWriter">The buffer writer to write the I420 data to.</param>
        /// <param name="rgba">The RGBA image sample.</param>
        /// <param name="width">The width in pixels of the RGBA sample.</param>
        /// <param name="height">The height in pixels of the RGBA sample.</param>
        /// <param name="stride">The stride of the RGBA sample.</param>
        /// <remarks>
        /// <sealso href="https://docs.microsoft.com/en-us/previous-versions/visualstudio/hh394035(v=vs.105)">https://docs.microsoft.com/en-us/previous-versions/visualstudio/hh394035(v=vs.105)</sealso>
        /// <sealso href="http://qiita.com/gomachan7/items/54d43693f943a0986e95">http://qiita.com/gomachan7/items/54d43693f943a0986e95</sealso>
        /// </remarks>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int RGBAtoI420(IBufferWriter<byte> bufferWriter, ReadOnlySpan<byte> rgba, int width, int height, int stride)
        {
            RGBAtoI420Validation(rgba, width, height, stride, out var uOffset, out var vOffset, out var outputSize);

            var buffer = bufferWriter.GetSpan(outputSize).Slice(0, outputSize);
            buffer.Clear();

            RGBAtoI420Core(buffer, rgba, width, height, stride, uOffset, vOffset);

            bufferWriter.Advance(outputSize);

            return outputSize;
        }

        private static void RGBAtoI420Validation(ReadOnlySpan<byte> rgba, int width, int height, int stride, out int uOffset, out int vOffset, out int outputSize)
        {
            if (rgba.Length < (stride * height))
            {
                throw new ApplicationException($"RGBA buffer supplied to RGBAtoI420 was too small, expected {stride * height} but got {rgba.Length}.");
            }

            var ySize = width * height;
            var uvSize = ((width + 1) / 2) * ((height + 1) / 2) * 2;
            uOffset = ySize;
            vOffset = ySize + uvSize / 2;
            outputSize = ySize + uvSize;
        }

        private static void RGBAtoI420Core(Span<byte> buffer, ReadOnlySpan<byte> rgba, int width, int height, int stride, int uOffset, int vOffset)
        {
            // RGBA: Byte order is Red, Green, Blue, Alpha.
            for (var row = 0; row < height; row++)
            {
                for (var col = 0; col < width; col++)
                {
                    int r = rgba[row * stride + col * 4];
                    int g = rgba[row * stride + col * 4 + 1];
                    int b = rgba[row * stride + col * 4 + 2];
                    // Alpha at index 3 is ignored.

                    buffer[col + row * width] = RgbToY(r, g, b);

                    var uvposn = col / 2 + row / 2 * ((width + 1) / 2);

                    buffer[uOffset + uvposn] = RgbToU(r, g, b);
                    buffer[vOffset + uvposn] = RgbToV(r, g, b);
                }
            }
        }

        [Obsolete("Use overload with stride parameter in order to deal with uneven dimensions.")]
        public static byte[] RGBtoI420(byte[] rgb, int width, int height)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            return RGBtoI420(rgb, width, height, width * 3);
#pragma warning restore CS0618 // Type or member is obsolete
        }

        /// <summary>
        /// Converts an RGB sample to an I420 formatted sample.
        /// </summary>
        /// <param name="rgb">The RGB image sample.</param>
        /// <param name="width">The width in pixels of the RGB sample.</param>
        /// <param name="height">The height in pixels of the RGB sample.</param>
        /// <param name="stride">The stride of the RGB sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>An I420 buffer representing the source image.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="RGBtoI420(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int, int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] RGBtoI420(byte[] rgb, int width, int height, int stride, int dop = 1)
        {
            RGBtoI420Validation(rgb, width, height, stride, out var uOffset, out var vOffset, out var outputSize);

            var buffer = new byte[outputSize];

            RGBtoI420Core(buffer, rgb, width, height, stride, uOffset, vOffset);

            return buffer;
        }

        /// <summary>
        /// Converts an RGB sample to an I420 formatted sample.
        /// </summary>
        /// <param name="bufferWriter">The buffer writer to write the I420 data to.</param>
        /// <param name="rgb">The RGB image sample.</param>
        /// <param name="width">The width in pixels of the RGB sample.</param>
        /// <param name="height">The height in pixels of the RGB sample.</param>
        /// <param name="stride">The stride of the RGB sample.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int RGBtoI420(IBufferWriter<byte> bufferWriter, ReadOnlySpan<byte> rgb, int width, int height, int stride)
        {
            RGBtoI420Validation(rgb, width, height, stride, out var uOffset, out var vOffset, out var outputSize);

            var buffer = bufferWriter.GetSpan(outputSize).Slice(0, outputSize);
            buffer.Clear();

            RGBtoI420Core(buffer, rgb, width, height, stride, uOffset, vOffset);

            bufferWriter.Advance(outputSize);

            return outputSize;
        }

        private static void RGBtoI420Validation(ReadOnlySpan<byte> rgb, int width, int height, int stride, out int uOffset, out int vOffset, out int outputSize)
        {
            if (rgb.Length < (stride * height))
            {
                throw new ApplicationException($"RGB buffer supplied to RGBtoI420 was too small, expected {stride * height} but got {rgb.Length}.");
            }

            var ySize = width * height;
            var uvSize = ((width + 1) / 2) * ((height + 1) / 2) * 2;
            uOffset = ySize;
            vOffset = ySize + uvSize / 2;
            outputSize = ySize + uvSize;
        }

        private static void RGBtoI420Core(Span<byte> buffer, ReadOnlySpan<byte> rgb, int width, int height, int stride, int uOffset, int vOffset)
        {
            // RGB: Byte order is Red, Green, Blue.
            for (var row = 0; row < height; row++)
            {
                for (var col = 0; col < width; col++)
                {
                    int r = rgb[row * stride + col * 3];
                    int g = rgb[row * stride + col * 3 + 1];
                    int b = rgb[row * stride + col * 3 + 2];

                    buffer[col + row * width] = RgbToY(r, g, b);

                    var uvposn = col / 2 + row / 2 * ((width + 1) / 2);

                    buffer[uOffset + uvposn] = RgbToU(r, g, b);
                    buffer[vOffset + uvposn] = RgbToV(r, g, b);
                }
            }
        }

        [Obsolete("Use overload with stride parameter in order to deal with uneven dimensions.")]
        public static byte[] BGRtoI420(byte[] bgr, int width, int height)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            return BGRtoI420(bgr, width, height, width * 3);
#pragma warning restore CS0618 // Type or member is obsolete
        }

        /// <summary>
        /// Converts a BGR sample to an I420 formatted sample.
        /// </summary>
        /// <param name="bgr">The BGR image sample.</param>
        /// <param name="width">The width in pixels of the BGR sample.</param>
        /// <param name="height">The height in pixels of the BGR sample.</param>
        /// <param name="stride">The stride of the BGR sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>An I420 buffer representing the source image.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="BGRtoI420(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int, int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] BGRtoI420(byte[] bgr, int width, int height, int stride, int dop = 1)
        {
            BGRtoI420Validation(bgr, width, height, stride, out var uOffset, out var vOffset, out var outputSize);

            var buffer = new byte[outputSize];

            BGRtoI420Core(buffer, bgr, width, height, stride, uOffset, vOffset);

            return buffer;
        }

        /// <summary>
        /// Converts a BGR sample to an I420 formatted sample.
        /// </summary>
        /// <param name="output">The buffer writer to write the I420 data to.</param>
        /// <param name="bgr">The BGR image sample.</param>
        /// <param name="width">The width in pixels of the BGR sample.</param>
        /// <param name="height">The height in pixels of the BGR sample.</param>
        /// <param name="stride">The stride of the BGR sample.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int BGRtoI420(IBufferWriter<byte> output, ReadOnlySpan<byte> bgr, int width, int height, int stride)
        {
            BGRtoI420Validation(bgr, width, height, stride, out var uOffset, out var vOffset, out var outputSize);

            var buffer = output.GetSpan(outputSize).Slice(0, outputSize);
            buffer.Clear();

            BGRtoI420Core(buffer, bgr, width, height, stride, uOffset, vOffset);

            output.Advance(outputSize);

            return outputSize;
        }

        private static void BGRtoI420Validation(ReadOnlySpan<byte> bgr, int width, int height, int stride, out int uOffset, out int vOffset, out int outputSize)
        {
            if (bgr.Length < (stride * height))
            {
                throw new ApplicationException($"BGR buffer supplied to BGRtoI420 was too small, expected {stride * height} but got {bgr.Length}.");
            }

            var ySize = width * height;
            var uvSize = ((width + 1) / 2) * ((height + 1) / 2) * 2;
            uOffset = ySize;
            vOffset = ySize + uvSize / 2;
            outputSize = ySize + uvSize;
        }

        private static void BGRtoI420Core(Span<byte> buffer, ReadOnlySpan<byte> bgr, int width, int height, int stride, int uOffset, int vOffset)
        {
            // BGR: Byte order is Blue, Green, Red.
            for (var row = 0; row < height; row++)
            {
                for (var col = 0; col < width; col++)
                {
                    int b = bgr[row * stride + col * 3];
                    int g = bgr[row * stride + col * 3 + 1];
                    int r = bgr[row * stride + col * 3 + 2];

                    buffer[col + row * width] = RgbToY(r, g, b);

                    var uvposn = col / 2 + row / 2 * ((width + 1) / 2);

                    buffer[uOffset + uvposn] = RgbToU(r, g, b);
                    buffer[vOffset + uvposn] = RgbToV(r, g, b);
                }
            }
        }

        /// <summary>
        /// Converts a BGRA sample to an I420 formatted sample.
        /// </summary>
        /// <param name="bgra">The BGRA image sample.</param>
        /// <param name="width">The width in pixels of the BGRA sample.</param>
        /// <param name="height">The height in pixels of the BGRA sample.</param>
        /// <param name="stride">The stride of the BGRA sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>An I420 buffer representing the source image.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="BGRAtoI420(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int, int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] BGRAtoI420(byte[] bgra, int width, int height, int stride, int dop = 1)
        {
            BGRAtoI420Validation(bgra, width, height, stride, out var uOffset, out var vOffset, out var outputSize);

            var buffer = new byte[outputSize];

            BGRAtoI420Core(buffer, bgra, width, height, stride, uOffset, vOffset);

            return buffer;
        }

        /// <summary>
        /// Converts a BGRA sample to an I420 formatted sample.
        /// </summary>
        /// <param name="output">The buffer writer to write the I420 data to.</param>
        /// <param name="bgra">The BGRA image sample.</param>
        /// <param name="width">The width in pixels of the BGRA sample.</param>
        /// <param name="height">The height in pixels of the BGRA sample.</param>
        /// <param name="stride">The stride of the BGRA sample.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int BGRAtoI420(IBufferWriter<byte> output, ReadOnlySpan<byte> bgra, int width, int height, int stride)
        {
            BGRAtoI420Validation(bgra, width, height, stride, out var uOffset, out var vOffset, out var outputSize);

            var buffer = output.GetSpan(outputSize).Slice(0, outputSize);
            buffer.Clear();

            BGRAtoI420Core(buffer, bgra, width, height, stride, uOffset, vOffset);

            output.Advance(outputSize);

            return outputSize;
        }

        private static void BGRAtoI420Validation(ReadOnlySpan<byte> bgra, int width, int height, int stride, out int uOffset, out int vOffset, out int outputSize)
        {
            if (bgra.Length < (stride * height))
            {
                throw new ApplicationException($"BGRA buffer supplied to BGRAtoI420 was too small, expected {stride * height} but got {bgra.Length}.");
            }

            var ySize = width * height;
            var uvSize = ((width + 1) / 2) * ((height + 1) / 2) * 2;
            uOffset = ySize;
            vOffset = ySize + uvSize / 2;
            outputSize = ySize + uvSize;
        }

        private static void BGRAtoI420Core(Span<byte> buffer, ReadOnlySpan<byte> bgra, int width, int height, int stride, int uOffset, int vOffset)
        {
            // BGRA: Byte order is Blue, Green, Red, Alpha.
            for (var row = 0; row < height; row++)
            {
                for (var col = 0; col < width; col++)
                {
                    int b = bgra[row * stride + col * 4];
                    int g = bgra[row * stride + col * 4 + 1];
                    int r = bgra[row * stride + col * 4 + 2];
                    // Alpha at index 3 is ignored.

                    buffer[col + row * width] = RgbToY(r, g, b);

                    var uvposn = col / 2 + row / 2 * ((width + 1) / 2);
                    buffer[uOffset + uvposn] = RgbToU(r, g, b);
                    buffer[vOffset + uvposn] = RgbToV(r, g, b);
                }
            }
        }

        [Obsolete("Use overload with stride parameter in order to deal with uneven dimensions.")]
        public static byte[] I420toRGB(byte[] data, int width, int height)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            return I420toRGB(data, width, height, out _);
#pragma warning restore CS0618 // Type or member is obsolete
        }

        /// <summary>
        /// Converts an I420 sample to an RGB formatted sample.
        /// </summary>
        /// <param name="data">The I420 image sample.</param>
        /// <param name="width">The width in pixels of the I420 sample.</param>
        /// <param name="height">The height in pixels of the I420 sample.</param>
        /// <param name="stride">The stride to use for the desintation RGB sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>An RGB buffer representing the source image.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="I420toRGB(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int, out int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] I420toRGB(byte[] data, int width, int height, out int stride, int dop = 1)
        {
            I420toRGBValidation(data, width, height, out stride, out var uOffset, out var vOffset, out var lclStride, out var outputSize);

            var rgb = new byte[outputSize];

            I420toRGBCore(rgb, data, width, height, uOffset, vOffset, lclStride);

            return rgb;
        }

        /// <summary>
        /// Converts an I420 sample to an RGB formatted sample.
        /// </summary>
        /// <param name="output">The buffer writer to write the RGB data to.</param>
        /// <param name="data">The I420 image sample.</param>
        /// <param name="width">The width in pixels of the I420 sample.</param>
        /// <param name="height">The height in pixels of the I420 sample.</param>
        /// <param name="stride">The stride to use for the desintation RGB sample.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int I420toRGB(IBufferWriter<byte> output, ReadOnlySpan<byte> data, int width, int height, out int stride)
        {
            I420toRGBValidation(data, width, height, out stride, out var uOffset, out var vOffset, out var lclStride, out var outputSize);

            var rgb = output.GetSpan(outputSize).Slice(0, outputSize);
            rgb.Clear();

            I420toRGBCore(rgb, data, width, height, uOffset, vOffset, lclStride);

            output.Advance(outputSize);

            return outputSize;
        }

        private static void I420toRGBValidation(ReadOnlySpan<byte> data, int width, int height, out int stride, out int uOffset, out int vOffset, out int lclStride, out int outputSize)
        {
            var ySize = width * height;
            var uvSize = ((width + 1) / 2) * ((height + 1) / 2) * 2;
            if (data.Length < (ySize + uvSize))
            {
                throw new ApplicationException($"I420 buffer supplied to I420toRGB was too small, expected {ySize + uvSize} but got {data.Length}.");
            }

            uOffset = ySize;
            vOffset = ySize + uvSize / 2;
            lclStride = stride = (width * 3 + 3) / 4 * 4;
            outputSize = height * stride;
        }

        private static void I420toRGBCore(Span<byte> rgb, ReadOnlySpan<byte> data, int width, int height, int uOffset, int vOffset, int lclStride)
        {
            // RGB: Byte order is Red, Green, Blue.
            for (var row = 0; row < height; row++)
            {
                var col = 0;

#if NET8_0_OR_GREATER
                var uvRow = row / 2 * ((width + 1) / 2);
                col = I420RowToPackedRgbSimd(
                    rgb.Slice(row * lclStride, width * 3),
                    data.Slice(row * width, width),
                    data.Slice(uOffset + uvRow, width / 2),
                    data.Slice(vOffset + uvRow, width / 2),
                    blueFirst: false);
#endif

                for (; col < width; col++)
                {
                    var uvposn = col / 2 + row / 2 * ((width + 1) / 2);

                    YuvToRgb(data[col + row * width], data[uOffset + uvposn], data[vOffset + uvposn], out var r, out var g, out var b);

                    rgb[row * lclStride + col * 3] = r;
                    rgb[row * lclStride + col * 3 + 1] = g;
                    rgb[row * lclStride + col * 3 + 2] = b;
                }
            }
        }

        [Obsolete("Use overload with stride parameter in order to deal with uneven dimensions.")]
        public static byte[] I420toBGR(byte[] data, int width, int height)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            return I420toBGR(data, width, height, out _);
#pragma warning restore CS0618 // Type or member is obsolete
        }

        /// <summary>
        /// Converts an I420 sample to an BGR formatted sample.
        /// </summary>
        /// <param name="data">The I420 image sample.</param>
        /// <param name="width">The width in pixels of the I420 sample.</param>
        /// <param name="height">The height in pixels of the I420 sample.</param>
        /// <param name="stride">The stride to use for the desintation BGR sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>A BGR buffer representing the source image.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="I420toBGR(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int, out int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] I420toBGR(byte[] data, int width, int height, out int stride, int dop = 1)
        {
            I420toBGRValidation(data, width, height, out stride, out var uOffset, out var vOffset, out var lclStride, out var outputSize);

            var bgr = new byte[outputSize];

            I420toBGRCore(bgr, data, width, height, uOffset, vOffset, lclStride);

            return bgr;
        }

        /// <summary>
        /// Converts an I420 sample to an BGR formatted sample.
        /// </summary>
        /// <param name="output">The buffer writer to write the BGR data to.</param>
        /// <param name="data">The I420 image sample.</param>
        /// <param name="width">The width in pixels of the I420 sample.</param>
        /// <param name="height">The height in pixels of the I420 sample.</param>
        /// <param name="stride">The stride to use for the desintation BGR sample.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int I420toBGR(IBufferWriter<byte> output, ReadOnlySpan<byte> data, int width, int height, out int stride)
        {
            I420toBGRValidation(data, width, height, out stride, out var uOffset, out var vOffset, out var lclStride, out var outputSize);

            var bgr = output.GetSpan(outputSize).Slice(0, outputSize);
            bgr.Clear();

            I420toBGRCore(bgr, data, width, height, uOffset, vOffset, lclStride);

            output.Advance(height * lclStride);

            return outputSize;
        }

        private static void I420toBGRValidation(ReadOnlySpan<byte> data, int width, int height, out int stride, out int uOffset, out int vOffset, out int lclStride, out int outputSize)
        {
            var ySize = width * height;
            var uvSize = ((width + 1) / 2) * ((height + 1) / 2) * 2;
            if (data.Length < (ySize + uvSize))
            {
                throw new ApplicationException($"I420 buffer supplied to I420toBGR was too small, expected {ySize + uvSize} but got {data.Length}.");
            }

            uOffset = ySize;
            vOffset = ySize + uvSize / 2;
            lclStride = stride = (width * 3 + 3) / 4 * 4;
            outputSize = height * stride;
        }

        private static void I420toBGRCore(Span<byte> bgr, ReadOnlySpan<byte> data, int width, int height, int uOffset, int vOffset, int lclStride)
        {
            // BGR: Byte order is Blue, Green, Red.
            for (var row = 0; row < height; row++)
            {
                var col = 0;

#if NET8_0_OR_GREATER
                var uvRow = row / 2 * ((width + 1) / 2);
                col = I420RowToPackedRgbSimd(
                    bgr.Slice(row * lclStride, width * 3),
                    data.Slice(row * width, width),
                    data.Slice(uOffset + uvRow, width / 2),
                    data.Slice(vOffset + uvRow, width / 2),
                    blueFirst: true);
#endif

                for (; col < width; col++)
                {
                    var uvposn = col / 2 + row / 2 * ((width + 1) / 2);

                    YuvToRgb(data[col + row * width], data[uOffset + uvposn], data[vOffset + uvposn], out var r, out var g, out var b);

                    bgr[row * lclStride + col * 3] = b;
                    bgr[row * lclStride + col * 3 + 1] = g;
                    bgr[row * lclStride + col * 3 + 2] = r;
                }
            }
        }

#if NET8_0_OR_GREATER
        /// <summary>
        /// Converts as much of a row of I420 as fills whole vectors to packed 24 bit RGB or BGR. The arithmetic is
        /// exact, so every pixel is the same as <see cref="YuvToRgb"/> gives.
        /// </summary>
        /// <param name="dst">The row to write, 3 bytes for each luma sample.</param>
        /// <param name="ySrc">The row's luma samples.</param>
        /// <param name="uSrc">The row's Cb samples, one for each pair of luma samples.</param>
        /// <param name="vSrc">The row's Cr samples, one for each pair of luma samples.</param>
        /// <param name="blueFirst">True to write BGR, false to write RGB.</param>
        /// <returns>The number of pixels converted. The caller has to convert the rest of the row.</returns>
        private static int I420RowToPackedRgbSimd(Span<byte> dst, ReadOnlySpan<byte> ySrc, ReadOnlySpan<byte> uSrc, ReadOnlySpan<byte> vSrc, bool blueFirst)
        {
            if (!Vector128.IsHardwareAccelerated)
            {
                return 0;
            }

            // Most of the coefficients are too big for a 16 bit multiply. Taking whole multiples of 2^16 out of them
            // leaves remainders that fit, and those multiples can be added after the shift without changing the result:
            //   R = y + 2 cr + ((yRem y + rFromV cr + half) >> 16)
            //   G = y -   cr + ((yRem y + GFromU cb + gFromV cr + half) >> 16)
            //   B = y + 2 cb + ((yRem y + bFromU cb + half) >> 16)
            const short yRem = RgbFromY - (1 << FixedPointShift);
            const short rFromV = RFromV - (2 << FixedPointShift);
            const short gFromV = GFromV + (1 << FixedPointShift);
            const short bFromU = BFromU - (2 << FixedPointShift);

            ref var dstRef = ref MemoryMarshal.GetReference(dst);
            ref var yRef = ref MemoryMarshal.GetReference(ySrc);
            ref var uRef = ref MemoryMarshal.GetReference(uSrc);
            ref var vRef = ref MemoryMarshal.GetReference(vSrc);

            var col = 0;

            // 16 pixels at a time, which take 8 Cb and 8 Cr samples and make 48 bytes.
            for (; col <= ySrc.Length - 16; col += 16)
            {
                var y = Vector128.LoadUnsafe(ref Unsafe.Add(ref yRef, col));
                var cb = Vector128.WidenLower(Vector64.LoadUnsafe(ref Unsafe.Add(ref uRef, col / 2)).ToVector128Unsafe()).AsInt16() - Vector128.Create((short)128);
                var cr = Vector128.WidenLower(Vector64.LoadUnsafe(ref Unsafe.Add(ref vRef, col / 2)).ToVector128Unsafe()).AsInt16() - Vector128.Create((short)128);

                var y0 = Vector128.WidenLower(y).AsInt16() - Vector128.Create((short)16);
                var y1 = Vector128.WidenUpper(y).AsInt16() - Vector128.Create((short)16);

                // Each chroma sample covers two pixels.
                var cb0 = Vector128.Shuffle(cb, Vector128.Create((short)0, 0, 1, 1, 2, 2, 3, 3));
                var cb1 = Vector128.Shuffle(cb, Vector128.Create((short)4, 4, 5, 5, 6, 6, 7, 7));
                var cr0 = Vector128.Shuffle(cr, Vector128.Create((short)0, 0, 1, 1, 2, 2, 3, 3));
                var cr1 = Vector128.Shuffle(cr, Vector128.Create((short)4, 4, 5, 5, 6, 6, 7, 7));

                var zero = Vector128<short>.Zero;
                var r = PackToBytes(
                    y0 + cr0 + cr0 + WeightedSum(y0, yRem, cr0, rFromV, zero, 0),
                    y1 + cr1 + cr1 + WeightedSum(y1, yRem, cr1, rFromV, zero, 0));
                var g = PackToBytes(
                    y0 - cr0 + WeightedSum(y0, yRem, cb0, GFromU, cr0, gFromV),
                    y1 - cr1 + WeightedSum(y1, yRem, cb1, GFromU, cr1, gFromV));
                var b = PackToBytes(
                    y0 + cb0 + cb0 + WeightedSum(y0, yRem, cb0, bFromU, zero, 0),
                    y1 + cb1 + cb1 + WeightedSum(y1, yRem, cb1, bFromU, zero, 0));

                StoreInterleaved(ref Unsafe.Add(ref dstRef, col * 3), blueFirst ? b : r, g, blueFirst ? r : b);
            }

            return col;
        }

        /// <summary>
        /// Calculates (a * aWeight + b * bWeight + c * cWeight + half) >> 16 in 32 bits for each element.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<short> WeightedSum(Vector128<short> a, short aWeight, Vector128<short> b, short bWeight, Vector128<short> c, short cWeight)
        {
            var half = Vector128.Create(FixedPointHalf);

            if (Sse2.IsSupported)
            {
                var abWeights = Vector128.Create((ushort)aWeight | (bWeight << 16)).AsInt16();
                var lower = Sse2.MultiplyAddAdjacent(Sse2.UnpackLow(a, b), abWeights) + half;
                var upper = Sse2.MultiplyAddAdjacent(Sse2.UnpackHigh(a, b), abWeights) + half;

                if (cWeight != 0)
                {
                    var cWeights = Vector128.Create((int)(ushort)cWeight).AsInt16();
                    lower += Sse2.MultiplyAddAdjacent(Sse2.UnpackLow(c, c), cWeights);
                    upper += Sse2.MultiplyAddAdjacent(Sse2.UnpackHigh(c, c), cWeights);
                }

                return Sse2.PackSignedSaturate(lower >> FixedPointShift, upper >> FixedPointShift);
            }
            else
            {
                var lower = Vector128.WidenLower(a) * aWeight + Vector128.WidenLower(b) * bWeight + half;
                var upper = Vector128.WidenUpper(a) * aWeight + Vector128.WidenUpper(b) * bWeight + half;

                if (cWeight != 0)
                {
                    lower += Vector128.WidenLower(c) * cWeight;
                    upper += Vector128.WidenUpper(c) * cWeight;
                }

                return Vector128.Narrow(lower >> FixedPointShift, upper >> FixedPointShift);
            }
        }

        /// <summary>
        /// Narrows two vectors to bytes, clamping each element as <see cref="ClampToByte"/> does.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector128<byte> PackToBytes(Vector128<short> lower, Vector128<short> upper)
        {
            if (Sse2.IsSupported)
            {
                return Sse2.PackUnsignedSaturate(lower, upper);
            }

            var max = Vector128.Create((short)255);
            lower = Vector128.Min(Vector128.Max(lower, Vector128<short>.Zero), max);
            upper = Vector128.Min(Vector128.Max(upper, Vector128<short>.Zero), max);

            return Vector128.Narrow(lower.AsUInt16(), upper.AsUInt16());
        }

        /// <summary>
        /// Writes three vectors as 48 bytes of a0, b0, c0, a1, b1, c1 and so on. A shuffle index of 255 gives zero.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void StoreInterleaved(ref byte dst, Vector128<byte> a, Vector128<byte> b, Vector128<byte> c)
        {
            const byte z = 255;

            var out0 = Vector128.Shuffle(a, Vector128.Create((byte)0, z, z, 1, z, z, 2, z, z, 3, z, z, 4, z, z, 5))
                | Vector128.Shuffle(b, Vector128.Create(z, 0, z, z, 1, z, z, 2, z, z, 3, z, z, 4, z, z))
                | Vector128.Shuffle(c, Vector128.Create(z, z, 0, z, z, 1, z, z, 2, z, z, 3, z, z, 4, z));
            var out1 = Vector128.Shuffle(a, Vector128.Create(z, z, 6, z, z, 7, z, z, 8, z, z, 9, z, z, 10, z))
                | Vector128.Shuffle(b, Vector128.Create((byte)5, z, z, 6, z, z, 7, z, z, 8, z, z, 9, z, z, 10))
                | Vector128.Shuffle(c, Vector128.Create(z, 5, z, z, 6, z, z, 7, z, z, 8, z, z, 9, z, z));
            var out2 = Vector128.Shuffle(a, Vector128.Create(z, 11, z, z, 12, z, z, 13, z, z, 14, z, z, 15, z, z))
                | Vector128.Shuffle(b, Vector128.Create(z, z, 11, z, z, 12, z, z, 13, z, z, 14, z, z, 15, z))
                | Vector128.Shuffle(c, Vector128.Create((byte)10, z, z, 11, z, z, 12, z, z, 13, z, z, 14, z, z, 15));

            out0.StoreUnsafe(ref dst);
            out1.StoreUnsafe(ref dst, 16);
            out2.StoreUnsafe(ref dst, 32);
        }
#endif

        [Obsolete("Use overload with stride parameter in order to deal with uneven dimensions.")]
        public static byte[] NV12toBGR(byte[] data, int width, int height)
        {
#pragma warning disable CS0618 // Type or member is obsolete
            return NV12toBGR(data, width, height, width * 3);
#pragma warning restore CS0618 // Type or member is obsolete
        }

        /// <summary>
        /// Converts an NV12 sample to an BGR formatted sample.
        /// </summary>
        /// <param name="data">The NV12 image sample.</param>
        /// <param name="width">The width in pixels of the NV12 sample.</param>
        /// <param name="height">The height in pixels of the NV12 sample.</param>
        /// <param name="stride">The stride to use for the desintation BGR sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>A BGR buffer representing the source image.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="NV12toBGR(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int, int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] NV12toBGR(byte[] data, int width, int height, int stride, int dop = 1)
        {
            NV12toBGRValidation(data, width, height, stride, out var uvOffset, out var outputSize);

            var bgr = new byte[outputSize];

            NV12toBGRCore(bgr, data, width, height, stride, uvOffset);

            return bgr;
        }

        /// <summary>
        /// Converts an NV12 sample to an BGR formatted sample.
        /// </summary>
        /// <param name="output">The buffer writer to write the BGR data to.</param>
        /// <param name="data">The NV12 image sample.</param>
        /// <param name="width">The width in pixels of the NV12 sample.</param>
        /// <param name="height">The height in pixels of the NV12 sample.</param>
        /// <param name="stride">The stride to use for the desintation BGR sample.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int NV12toBGR(IBufferWriter<byte> output, ReadOnlySpan<byte> data, int width, int height, int stride)
        {
            NV12toBGRValidation(data, width, height, stride, out var uvOffset, out var outputSize);

            var bgr = output.GetSpan(outputSize).Slice(0, outputSize);
            bgr.Clear();

            NV12toBGRCore(bgr, data, width, height, stride, uvOffset);

            output.Advance(outputSize);

            return outputSize;
        }

        private static void NV12toBGRValidation(ReadOnlySpan<byte> data, int width, int height, int stride, out int uvOffset, out int outputSize)
        {
            var ySize = width * height;
            var uvSize = ((width + 1) / 2) * ((height + 1) / 2) * 2;
            if (data.Length < (ySize + uvSize))
            {
                throw new ApplicationException($"NV12 buffer supplied to NV12toBGR was too small, expected {ySize + uvSize} but got {data.Length}.");
            }

            uvOffset = ySize;
            outputSize = height * stride;
        }

        private static void NV12toBGRCore(Span<byte> bgr, ReadOnlySpan<byte> data, int width, int height, int stride, int uvOffset)
        {
            // BGR: Byte order is Blue, Green, Red.
            for (var row = 0; row < height; row++)
            {
                for (var col = 0; col < width; col++)
                {
                    var uvposn = row / 2 * ((width + 1) / 2 * 2) + col / 2 * 2;

                    YuvToRgb(data[col + row * width], data[uvOffset + uvposn], data[uvOffset + uvposn + 1], out var r, out var g, out var b);

                    bgr[row * stride + col * 3] = b;
                    bgr[row * stride + col * 3 + 1] = g;
                    bgr[row * stride + col * 3 + 2] = r;
                }
            }
        }

        /// <summary>
        /// Converts an NV12 sample to an I420 formatted sample.
        /// NV12: Y plane followed by interleaved UV plane (UVUVUV...).
        /// I420: Y plane followed by U plane, then V plane (planar format).
        /// </summary>
        /// <param name="nv12">The NV12 image sample.</param>
        /// <param name="width">The width in pixels of the NV12 sample.</param>
        /// <param name="height">The height in pixels of the NV12 sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>An I420 buffer representing the source image.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="NV12toI420(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] NV12toI420(byte[] nv12, int width, int height, int dop = 1)
        {
            NV12toI420Validation(nv12, width, height, out var ySize, out var uvWidth, out var uvHeight, out var outputSize);

            var i420 = new byte[outputSize];

            NV12toI420Core(i420, nv12, width, height, ySize, ySize, uvWidth, uvHeight);

            return i420;
        }

        /// <summary>
        /// Converts an NV12 sample to an I420 formatted sample.
        /// NV12: Y plane followed by interleaved UV plane (UVUVUV...).
        /// I420: Y plane followed by U plane, then V plane (planar format).
        /// </summary>
        /// <param name="output">The buffer writer to write the I420 data to.</param>
        /// <param name="nv12">The NV12 image sample.</param>
        /// <param name="width">The width in pixels of the NV12 sample.</param>
        /// <param name="height">The height in pixels of the NV12 sample.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int NV12toI420(IBufferWriter<byte> output, ReadOnlySpan<byte> nv12, int width, int height)
        {
            NV12toI420Validation(nv12, width, height, out var ySize, out var uvWidth, out var uvHeight, out var outputSize);

            var i420 = output.GetSpan(outputSize).Slice(0, outputSize);
            i420.Clear();

            NV12toI420Core(i420, nv12, width, height, ySize, ySize, uvWidth, uvHeight);

            output.Advance(outputSize);

            return outputSize;
        }

        private static void NV12toI420Validation(ReadOnlySpan<byte> nv12, int width, int height, out int ySize, out int uvWidth, out int uvHeight, out int outputSize)
        {
            ySize = width * height;
            uvWidth = (width + 1) / 2;
            uvHeight = (height + 1) / 2;
            var uvSize = uvWidth * uvHeight * 2;

            outputSize = ySize + uvSize;
            if (nv12.Length < outputSize)
            {
                throw new ApplicationException($"NV12 buffer supplied to NV12toI420 was too small, expected {outputSize} but got {nv12.Length}.");
            }
        }

        private static void NV12toI420Core(Span<byte> i420, ReadOnlySpan<byte> nv12, int width, int height, int ySize, int uvOffset, int uvWidth, int uvHeight)
        {
            // Copy Y plane (same layout in both formats).
            nv12.Slice(0, ySize).CopyTo(i420);

            var nv12UvOffset = ySize;
            var i420UOffset = ySize;
            var i420VOffset = ySize + uvWidth * uvHeight;

#if NET8_0_OR_GREATER
            // Use SIMD for de-interleaving UV plane when available
            DeinterleaveUVSimd(i420, nv12, nv12UvOffset, i420UOffset, i420VOffset, uvWidth, uvHeight);
#else

            // De-interleave UV plane: NV12 has UV interleaved, I420 has separate U and V planes.
            for (var row = 0; row < uvHeight; row++)
            {
                for (var col = 0; col < uvWidth; col++)
                {
                    var nv12Posn = nv12UvOffset + row * uvWidth * 2 + col * 2;
                    var i420UPosn = i420UOffset + row * uvWidth + col;
                    var i420VPosn = i420VOffset + row * uvWidth + col;

                    i420[i420UPosn] = nv12[nv12Posn];       // U
                    i420[i420VPosn] = nv12[nv12Posn + 1];   // V
                }
            }
#endif
        }

        private static void NV12toI420Core()
        {
        }

#if NET8_0_OR_GREATER
        /// <summary>
        /// SIMD-optimized de-interleave of UV plane from NV12 format (UVUVUV...) to I420 format (separate U and V planes).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void DeinterleaveUVSimd(Span<byte> dst, ReadOnlySpan<byte> src, int srcOffset, int dstUOffset, int dstVOffset, int uvWidth, int uvHeight)
        {
            var totalUV = uvWidth * uvHeight;
            var i = 0;

            ref var srcRef = ref Unsafe.Add(ref MemoryMarshal.GetReference(src), srcOffset);
            ref var dstURef = ref Unsafe.Add(ref MemoryMarshal.GetReference(dst), dstUOffset);
            ref var dstVRef = ref Unsafe.Add(ref MemoryMarshal.GetReference(dst), dstVOffset);

            // Process 32 UV pairs at a time (64 bytes) using Vector256
            if (Vector256.IsHardwareAccelerated)
            {
                // Indices for de-interleaving: extract U values (even positions) and V values (odd positions)
                // For byte pairs: [U0,V0,U1,V1,U2,V2,...] -> U: [U0,U1,U2,...], V: [V0,V1,V2,...]
                for (; i <= totalUV - 32; i += 32)
                {
                    // Load 64 bytes (32 UV pairs)
                    var uv0 = Vector256.LoadUnsafe(ref Unsafe.Add(ref srcRef, i * 2));
                    var uv1 = Vector256.LoadUnsafe(ref Unsafe.Add(ref srcRef, i * 2 + 32));

                    // Use shuffle to de-interleave - extract even bytes (U) and odd bytes (V)
                    var (u0, v0) = DeinterleaveVector256(uv0);
                    var (u1, v1) = DeinterleaveVector256(uv1);

                    // Combine into 256-bit vectors
                    var u = Vector256.Create(u0, u1);
                    var v = Vector256.Create(v0, v1);

                    u.StoreUnsafe(ref Unsafe.Add(ref dstURef, i));
                    v.StoreUnsafe(ref Unsafe.Add(ref dstVRef, i));
                }
            }

            // Process 16 UV pairs at a time (32 bytes) using Vector128
            if (Vector128.IsHardwareAccelerated)
            {
                for (; i <= totalUV - 16; i += 16)
                {
                    // Load 32 bytes (16 UV pairs)
                    var uv0 = Vector128.LoadUnsafe(ref Unsafe.Add(ref srcRef, i * 2));
                    var uv1 = Vector128.LoadUnsafe(ref Unsafe.Add(ref srcRef, i * 2 + 16));

                    var (u0, v0) = DeinterleaveVector128(uv0);
                    var (u1, v1) = DeinterleaveVector128(uv1);

                    var u = Vector128.Create(u0, u1);
                    var v = Vector128.Create(v0, v1);

                    u.StoreUnsafe(ref Unsafe.Add(ref dstURef, i));
                    v.StoreUnsafe(ref Unsafe.Add(ref dstVRef, i));
                }
            }

            // Handle remaining elements with scalar code
            for (; i < totalUV; i++)
            {
                Unsafe.Add(ref dstURef, i) = Unsafe.Add(ref srcRef, i * 2);
                Unsafe.Add(ref dstVRef, i) = Unsafe.Add(ref srcRef, i * 2 + 1);
            }
        }

        /// <summary>
        /// De-interleave 16 byte pairs from a Vector256 into two Vector128 containing U and V values.
        /// Input: [U0,V0,U1,V1,U2,V2,...,U15,V15]
        /// Output: U=[U0,U1,...,U15], V=[V0,V1,...,V15]
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static (Vector128<byte> u, Vector128<byte> v) DeinterleaveVector256(Vector256<byte> uv)
        {
            // Extract low and high 128-bit halves
            var low = uv.GetLower();   // [U0,V0,U1,V1,U2,V2,U3,V3,U4,V4,U5,V5,U6,V6,U7,V7]
            var high = uv.GetUpper();  // [U8,V8,U9,V9,U10,V10,U11,V11,U12,V12,U13,V13,U14,V14,U15,V15]

            var (uLow, vLow) = DeinterleaveVector128(low);
            var (uHigh, vHigh) = DeinterleaveVector128(high);

            // Combine halves
            var u = Vector128.Create(uLow, uHigh);
            var v = Vector128.Create(vLow, vHigh);

            return (u, v);
        }

        /// <summary>
        /// De-interleave 8 byte pairs from a Vector128 into two Vector64 containing U and V values.
        /// Input: [U0,V0,U1,V1,U2,V2,U3,V3,U4,V4,U5,V5,U6,V6,U7,V7]
        /// Output: U=[U0,U1,U2,U3,U4,U5,U6,U7], V=[V0,V1,V2,V3,V4,V5,V6,V7]
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static (Vector64<byte> u, Vector64<byte> v) DeinterleaveVector128(Vector128<byte> uv)
        {
            // Shuffle bytes to gather all U values in low 64 bits and V values in high 64 bits
            // This shuffle pattern extracts even indices (U) to the first 8 bytes and odd indices (V) to the last 8 bytes
            var shuffleIndices = Vector128.Create(
                (byte)0, 2, 4, 6, 8, 10, 12, 14,  // U indices (even positions)
                1, 3, 5, 7, 9, 11, 13, 15         // V indices (odd positions)
            );

            var shuffled = Vector128.Shuffle(uv, shuffleIndices);

            return (shuffled.GetLower(), shuffled.GetUpper());
        }
#endif

        /// <summary>
        /// Converts an I420 sample to an NV12 formatted sample.
        /// I420: Y plane followed by U plane, then V plane (planar format).
        /// NV12: Y plane followed by interleaved UV plane (UVUVUV...).
        /// </summary>
        /// <param name="i420">The I420 image sample.</param>
        /// <param name="width">The width in pixels of the I420 sample.</param>
        /// <param name="height">The height in pixels of the I420 sample.</param>
        /// <param name="dop">The degree of parallelism for converting.</param>
        /// <returns>An NV12 buffer representing the source image.</returns>
        /// <remarks>
        /// This overload allocates a new output buffer. For conversion workloads around
        /// 1080p at 30 fps or equivalent, use
        /// <see cref="I420toNV12(IBufferWriter{byte}, ReadOnlySpan{byte}, int, int)"/>
        /// with a reusable buffer writer to reduce allocations.
        /// </remarks>
        public static byte[] I420toNV12(byte[] i420, int width, int height, int dop = 1)
        {
            I420toNV12Validation(i420, width, height, out var ySize, out var uvWidth, out var uvHeight, out var outputSize);

            var nv12 = new byte[outputSize];

            I420toNV12Core(nv12, i420, width, height, ySize, uvWidth, uvHeight);

            return nv12;
        }

        /// <summary>
        /// Converts an I420 sample to an NV12 formatted sample.
        /// I420: Y plane followed by U plane, then V plane (planar format).
        /// NV12: Y plane followed by interleaved UV plane (UVUVUV...).
        /// </summary>
        /// <param name="output">The buffer writer to write the NV12 data to.</param>
        /// <param name="i420">The I420 image sample.</param>
        /// <param name="width">The width in pixels of the I420 sample.</param>
        /// <param name="height">The height in pixels of the I420 sample.</param>
        /// <returns>The number of bytes written to the output buffer.</returns>
        public static int I420toNV12(IBufferWriter<byte> output, ReadOnlySpan<byte> i420, int width, int height)
        {
            I420toNV12Validation(i420, width, height, out var ySize, out var uvWidth, out var uvHeight, out var outputSize);

            var nv12 = output.GetSpan(outputSize).Slice(0, outputSize);
            nv12.Clear();

            I420toNV12Core(nv12, i420, width, height, ySize, uvWidth, uvHeight);

            output.Advance(outputSize);

            return outputSize;
        }

        private static void I420toNV12Validation(ReadOnlySpan<byte> i420, int width, int height, out int ySize, out int uvWidth, out int uvHeight, out int outputSize)
        {
            ySize = width * height;
            uvWidth = (width + 1) / 2;
            uvHeight = (height + 1) / 2;
            var uvSize = uvWidth * uvHeight * 2;

            outputSize = ySize + uvSize;
            if (i420.Length < outputSize)
            {
                throw new ApplicationException($"I420 buffer supplied to I420toNV12 was too small, expected {outputSize} but got {i420.Length}.");
            }
        }

        private static void I420toNV12Core(Span<byte> nv12, ReadOnlySpan<byte> i420, int width, int height, int ySize, int uvWidth, int uvHeight)
        {
            // Copy Y plane (same layout in both formats).
            i420.Slice(0, ySize).CopyTo(nv12);

            var i420UOffset = ySize;
            var i420VOffset = ySize + uvWidth * uvHeight;
            var nv12UvOffset = ySize;

#if NET8_0_OR_GREATER
            // Use SIMD for interleaving U and V planes when available
            InterleaveUVSimd(nv12, i420, i420UOffset, i420VOffset, nv12UvOffset, uvWidth, uvHeight);
#else
            // Interleave UV plane: I420 has separate U and V planes, NV12 has UV interleaved.
            for (var row = 0; row < uvHeight; row++)
            {
                for (var col = 0; col < uvWidth; col++)
                {
                    var i420UPosn = i420UOffset + row * uvWidth + col;
                    var i420VPosn = i420VOffset + row * uvWidth + col;
                    var nv12Posn = nv12UvOffset + row * uvWidth * 2 + col * 2;

                    nv12[nv12Posn] = i420[i420UPosn];       // U
                    nv12[nv12Posn + 1] = i420[i420VPosn];   // V
                }
            }
#endif
        }

#if NET8_0_OR_GREATER
        /// <summary>
        /// SIMD-optimized interleave of separate U and V planes from I420 format to NV12 format (UVUVUV...).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void InterleaveUVSimd(Span<byte> dst, ReadOnlySpan<byte> src, int srcUOffset, int srcVOffset, int dstOffset, int uvWidth, int uvHeight)
        {
            var totalUV = uvWidth * uvHeight;
            var i = 0;

            ref var srcURef = ref Unsafe.Add(ref MemoryMarshal.GetReference(src), srcUOffset);
            ref var srcVRef = ref Unsafe.Add(ref MemoryMarshal.GetReference(src), srcVOffset);
            ref var dstRef = ref Unsafe.Add(ref MemoryMarshal.GetReference(dst), dstOffset);

            // Process 32 U/V values at a time using Vector256
            if (Vector256.IsHardwareAccelerated)
            {
                for (; i <= totalUV - 32; i += 32)
                {
                    // Load 32 U values and 32 V values
                    var u = Vector256.LoadUnsafe(ref Unsafe.Add(ref srcURef, i));
                    var v = Vector256.LoadUnsafe(ref Unsafe.Add(ref srcVRef, i));

                    // Interleave U and V values
                    var (uv0, uv1) = InterleaveVector256(u, v);

                    // Store 64 bytes (32 UV pairs)
                    uv0.StoreUnsafe(ref Unsafe.Add(ref dstRef, i * 2));
                    uv1.StoreUnsafe(ref Unsafe.Add(ref dstRef, i * 2 + 32));
                }
            }

            // Process 16 U/V values at a time using Vector128
            if (Vector128.IsHardwareAccelerated)
            {
                for (; i <= totalUV - 16; i += 16)
                {
                    // Load 16 U values and 16 V values
                    var u = Vector128.LoadUnsafe(ref Unsafe.Add(ref srcURef, i));
                    var v = Vector128.LoadUnsafe(ref Unsafe.Add(ref srcVRef, i));

                    // Interleave U and V values
                    var (uv0, uv1) = InterleaveVector128(u, v);

                    // Store 32 bytes (16 UV pairs)
                    uv0.StoreUnsafe(ref Unsafe.Add(ref dstRef, i * 2));
                    uv1.StoreUnsafe(ref Unsafe.Add(ref dstRef, i * 2 + 16));
                }
            }

            // Handle remaining elements with scalar code
            for (; i < totalUV; i++)
            {
                Unsafe.Add(ref dstRef, i * 2) = Unsafe.Add(ref srcURef, i);
                Unsafe.Add(ref dstRef, i * 2 + 1) = Unsafe.Add(ref srcVRef, i);
            }
        }

        /// <summary>
        /// Interleave two Vector256 of U and V values into two Vector256 of interleaved UV pairs.
        /// Input: U=[U0,U1,...,U31], V=[V0,V1,...,V31]
        /// Output: UV0=[U0,V0,U1,V1,...,U15,V15], UV1=[U16,V16,...,U31,V31]
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static (Vector256<byte> uv0, Vector256<byte> uv1) InterleaveVector256(Vector256<byte> u, Vector256<byte> v)
        {
            // Get low and high halves
            var uLow = u.GetLower();   // U0-U15
            var uHigh = u.GetUpper();  // U16-U31
            var vLow = v.GetLower();   // V0-V15
            var vHigh = v.GetUpper();  // V16-V31

            // Interleave low halves -> first 32 bytes
            var (uv0Low, uv0High) = InterleaveVector128ToTwo(uLow, vLow);
            var uv0 = Vector256.Create(uv0Low, uv0High);

            // Interleave high halves -> second 32 bytes
            var (uv1Low, uv1High) = InterleaveVector128ToTwo(uHigh, vHigh);
            var uv1 = Vector256.Create(uv1Low, uv1High);

            return (uv0, uv1);
        }

        /// <summary>
        /// Interleave two Vector128 of U and V values into two Vector128 of interleaved UV pairs.
        /// Input: U=[U0,U1,...,U15], V=[V0,V1,...,V15]
        /// Output: UV0=[U0,V0,U1,V1,...,U7,V7], UV1=[U8,V8,...,U15,V15]
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static (Vector128<byte> uv0, Vector128<byte> uv1) InterleaveVector128(Vector128<byte> u, Vector128<byte> v)
        {
            return InterleaveVector128ToTwo(u, v);
        }

        /// <summary>
        /// Interleave two Vector128 of 16 bytes each into two Vector128 of interleaved pairs.
        /// Input: A=[A0,A1,...,A15], B=[B0,B1,...,B15]
        /// Output: Out0=[A0,B0,A1,B1,...,A7,B7], Out1=[A8,B8,...,A15,B15]
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static (Vector128<byte> out0, Vector128<byte> out1) InterleaveVector128ToTwo(Vector128<byte> a, Vector128<byte> b)
        {
            // Create interleave shuffle patterns for low and high halves
            // Low: takes elements 0-7 from A and B, interleaves them
            // Pattern for first 8 pairs: A0,B0,A1,B1,A2,B2,A3,B3,A4,B4,A5,B5,A6,B6,A7,B7
            var shuffleLowA = Vector128.Create((byte)0, 255, 1, 255, 2, 255, 3, 255, 4, 255, 5, 255, 6, 255, 7, 255);
            var shuffleLowB = Vector128.Create((byte)255, 0, 255, 1, 255, 2, 255, 3, 255, 4, 255, 5, 255, 6, 255, 7);

            // Pattern for second 8 pairs: A8,B8,A9,B9,...,A15,B15
            var shuffleHighA = Vector128.Create((byte)8, 255, 9, 255, 10, 255, 11, 255, 12, 255, 13, 255, 14, 255, 15, 255);
            var shuffleHighB = Vector128.Create((byte)255, 8, 255, 9, 255, 10, 255, 11, 255, 12, 255, 13, 255, 14, 255, 15);

            // Shuffle and OR to combine
            var out0 = Vector128.Shuffle(a, shuffleLowA) | Vector128.Shuffle(b, shuffleLowB);
            var out1 = Vector128.Shuffle(a, shuffleHighA) | Vector128.Shuffle(b, shuffleHighB);

            return (out0, out1);
        }
#endif
    }
}
