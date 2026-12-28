//-----------------------------------------------------------------------------
// Filename: AV1DecoderUnitTest.cs
//
// Description: Unit tests for the decoding half of AV1VideoEncoder: the encoder's
// own output, formats and colour, lost frames, resizes and refused streams. That the
// decoder is exact is tested in SIPSorcery.AV1.TestVectors.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Av1rt;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.AV1.UnitTest;

[Trait("Category", "unit")]
public class AV1DecoderUnitTest
{
    // A 64x64 key frame of ffmpeg's testsrc2, 10-bit, encoded by libaom.
    private const string TEN_BIT = "EgAKCgAAAAKv/5tfKAgyhAEUAD4AIojACy6ywMNtHSfHd6z1OIVbd4q4KpcR8ym8vjYZv6EnWtG2qC8/jb+gZIhBBU35dy/zAuar6xIjOYKKcRcOwDR6bbKq5puB4+at7BXmZOXGAoBLv549km/LyzJzojx3Jxp42hLEFHNS3OoGJ0xuXjTywS6tGtc5ts2dNXAYDu0=";

    /// <summary>A smooth picture that moves, which a codec keeps close to. Red, green and blue differ.</summary>
    private static byte[] Picture(VideoPixelFormatsEnum format, int w, int h, int t)
    {
        int bpp = format == VideoPixelFormatsEnum.Bgr ? 3 : 4;
        var p = new byte[w * h * bpp];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * bpp;
                p[i] = (byte)(60 + 100 * y / h);
                p[i + 1] = (byte)(120 + 60 * Math.Sin((x + 2 * t) / 20.0));
                p[i + 2] = (byte)(200 - 120 * x / w);
            }
        }
        return p;
    }

    /// <summary>
    /// Encodes with this overload, which times frames at the nominal rate: timed by their arrival,
    /// frames encoded one after another would get few bits, and a different number each run.
    /// </summary>
    private static List<byte[]> Encode(AV1VideoEncoder codec, int w, int h, int count, int from = 0) =>
        Enumerable.Range(from, count).Select(t =>
        {
            var output = new ArrayBufferWriter<byte>();
            Assert.False(codec.EncodeVideo(w, h, Picture(VideoPixelFormatsEnum.Bgra, w, h, t), 0, VideoPixelFormatsEnum.Bgra, output).Dropped);
            return output.WrittenSpan.ToArray();
        }).ToList();

    private static AV1VideoEncoder New() => new(new Av1EncoderOptions { Threads = 1, TargetBitrateKbps = 4000 });

    /// <summary>The mean size of the difference between two pictures, and each channel's mean difference.</summary>
    private static (double Size, double[] Channels) Difference(byte[] bgr, int stride, byte[] bgra, int w, int h)
    {
        long size = 0;
        var sums = new long[3];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                for (int c = 0; c < 3; c++)
                {
                    int d = bgr[y * stride + 3 * x + c] - bgra[(y * w + x) * 4 + c];
                    size += Math.Abs(d);
                    sums[c] += d;
                }
            }
        }
        return (size / (3.0 * w * h), sums.Select(s => s / (double)(w * h)).ToArray());
    }

    // The encoder signals BT.709 for RGB input, so this also checks the matrix.
    [Theory]
    [InlineData(320, 180)]
    [InlineData(194, 130)]
    [InlineData(66, 50)]
    public void OwnOutputDecodesToThePicture(int w, int h)
    {
        using AV1VideoEncoder codec = New();
        int stride = (3 * w + 3) / 4 * 4;
        List<byte[]> units = Encode(codec, w, h, 10);
        for (int t = 0; t < units.Count; t++)
        {
            VideoSample s = Assert.Single(codec.DecodeVideo(units[t], VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1));
            Assert.Equal(((uint)w, (uint)h, VideoPixelFormatsEnum.Bgr, stride * h), (s.Width, s.Height, s.PixelFormat, s.Sample.Length));
            (double size, double[] channels) = Difference(s.Sample, stride, Picture(VideoPixelFormatsEnum.Bgra, w, h, t), w, h);
            if (t == 0)
            {
                Assert.InRange(size, 0, 1.5);
                Assert.All(channels, c => Assert.InRange(c, -1, 1));
            }
            // The encoder spends little on the colour of the frames after it: libaom's realtime mode
            // leaves blue up to 8 levels out here, and dav1d decodes these packets to the same frames.
            Assert.InRange(size, 0, 6);
            Assert.False(codec.KeyFrameRequired);
        }
    }

    [Fact]
    public void FormatsAgree()
    {
        const int w = 98, h = 66;
        using AV1VideoEncoder encoder = New();
        byte[] unit = Encode(encoder, w, h, 1)[0];
        VideoSample Get(VideoPixelFormatsEnum f)
        {
            using var decoder = new AV1VideoEncoder();
            VideoSample s = Assert.Single(decoder.DecodeVideo(unit, f, VideoCodecsEnum.AV1));
            using var faster = new AV1VideoEncoder();
            RawImage i = Assert.Single(faster.DecodeVideoFaster(unit, f, VideoCodecsEnum.AV1));
            Assert.Equal((w, h, s.PixelFormat), (i.Width, i.Height, i.PixelFormat));
            var copy = new byte[s.Sample.Length];
            Marshal.Copy(i.Sample, copy, 0, copy.Length);
            Assert.Equal(s.Sample, copy);
            Assert.Equal(f == VideoPixelFormatsEnum.I420 ? w : (3 * w + 3) / 4 * 4, i.Stride);
            return s;
        }
        VideoSample bgr = Get(VideoPixelFormatsEnum.Bgr), rgb = Get(VideoPixelFormatsEnum.Rgb), i420 = Get(VideoPixelFormatsEnum.I420), other = Get(VideoPixelFormatsEnum.NV12);
        Assert.Equal((VideoPixelFormatsEnum.Rgb, VideoPixelFormatsEnum.I420, VideoPixelFormatsEnum.Bgr), (rgb.PixelFormat, i420.PixelFormat, other.PixelFormat));
        Assert.Equal(w * h * 3 / 2, i420.Sample.Length);
        Assert.Equal(bgr.Sample, other.Sample);
        int stride = (3 * w + 3) / 4 * 4;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * stride + 3 * x;
                Assert.Equal((bgr.Sample[i], bgr.Sample[i + 1], bgr.Sample[i + 2]), (rgb.Sample[i + 2], rgb.Sample[i + 1], rgb.Sample[i]));
            }
        }
    }

    [Fact]
    public void ADamagedFrameAsksForAKeyFrame()
    {
        const int w = 128, h = 96;
        using AV1VideoEncoder codec = New();
        List<byte[]> units = Encode(codec, w, h, 6);
        codec.ForceKeyFrame();
        units.AddRange(Encode(codec, w, h, 2, 6));
        int Decode(byte[] u) => codec.DecodeVideo(u, VideoPixelFormatsEnum.I420, VideoCodecsEnum.AV1).Count();

        Assert.False(codec.KeyFrameRequired);
        Assert.Equal(1, Decode(units[0]));
        Assert.Equal(1, Decode(units[1]));
        Assert.Equal(0, Decode(units[2].AsSpan(0, units[2].Length / 2).ToArray()));
        Assert.True(codec.KeyFrameRequired);
        Assert.Equal(0, Decode(units[3]));
        Assert.True(codec.KeyFrameRequired);
        Assert.Equal(1, Decode(units[6]));
        Assert.False(codec.KeyFrameRequired);
        Assert.Equal(1, Decode(units[7]));
    }

    [Fact]
    public void AStreamJoinedLateAsksForAKeyFrame()
    {
        using AV1VideoEncoder codec = New();
        List<byte[]> units = Encode(codec, 64, 64, 3);
        Assert.Empty(codec.DecodeVideo(units[1], VideoPixelFormatsEnum.I420, VideoCodecsEnum.AV1));
        Assert.True(codec.KeyFrameRequired);
        Assert.Single(codec.DecodeVideo(units[0], VideoPixelFormatsEnum.I420, VideoCodecsEnum.AV1));
        Assert.False(codec.KeyFrameRequired);
    }

    [Fact]
    public void TheFrameSizeCanChange()
    {
        using AV1VideoEncoder codec = New();
        foreach ((int w, int h) in new[] { (64, 64), (1280, 720), (320, 180), (642, 362) })
        {
            foreach (byte[] unit in Encode(codec, w, h, 2))
            {
                RawImage i = Assert.Single(codec.DecodeVideoFaster(unit, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1));
                Assert.Equal((w, h), (i.Width, i.Height));
            }
        }
    }

    [Theory]
    [InlineData(64, 64, 16, 1)]
    [InlineData(640, 360, 16, 1)]
    [InlineData(640, 480, 16, 2)]
    [InlineData(1280, 720, 16, 4)]
    [InlineData(1920, 1080, 2, 2)]
    [InlineData(1920, 1080, 1, 1)]
    public void ThreadsAreChosenByFrameSize(int w, int h, int cores, int want) => Assert.Equal(want, AV1FrameDecoder.ThreadsForFrameSize(w, h, cores));

    [Fact]
    public void DecoderThreadsGiveTheSameFrames()
    {
        using AV1VideoEncoder codec = New();
        Assert.Equal(0, codec.DecoderThreads);
        Assert.Throws<ArgumentOutOfRangeException>(() => codec.DecoderThreads = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => codec.DecoderThreads = 65);
        List<byte[]> units = Encode(codec, 640, 480, 3);
        codec.DecoderThreads = 1;
        List<byte[]> one = units.Select(u => codec.DecodeVideo(u, VideoPixelFormatsEnum.I420, VideoCodecsEnum.AV1).Single().Sample).ToList();
        codec.DecoderThreads = 5;
        List<byte[]> five = units.Select(u => codec.DecodeVideo(u, VideoPixelFormatsEnum.I420, VideoCodecsEnum.AV1).Single().Sample).ToList();
        Assert.Equal(one, five);
    }

    // Another key frame would be 10-bit too, so none is asked for.
    [Fact]
    public void ATenBitStreamIsRefused()
    {
        using AV1VideoEncoder codec = New();
        Assert.Empty(codec.DecodeVideo(Convert.FromBase64String(TEN_BIT), VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1));
        Assert.False(codec.KeyFrameRequired);
        Assert.Single(codec.DecodeVideo(Encode(codec, 64, 64, 1)[0], VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1));
    }

    [Fact]
    public void BadArgumentsAndDisposal()
    {
        AV1VideoEncoder codec = New();
        byte[] unit = Encode(codec, 64, 64, 1)[0];
        Assert.Empty(codec.DecodeVideo(Array.Empty<byte>(), VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1));
        Assert.Throws<ArgumentNullException>(() => codec.DecodeVideo(null!, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1));
        Assert.Throws<NotSupportedException>(() => codec.DecodeVideo(unit, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.VP9));
        Assert.Single(codec.DecodeVideoFaster(unit, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1));
        codec.Dispose();
        codec.Dispose();
        Assert.Throws<ObjectDisposedException>(() => codec.DecodeVideo(unit, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1));
    }

    [Fact]
    public async Task EncodesAndDecodesAtOnce()
    {
        using AV1VideoEncoder codec = New();
        List<byte[]> units;
        using (AV1VideoEncoder other = New())
        {
            units = Encode(other, 320, 180, 20);
        }
        Task<List<byte[]>> encoding = Task.Run(() => Encode(codec, 320, 180, 20));
        int shown = await Task.Run(() => units.Sum(u => codec.DecodeVideo(u, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.AV1).Count()));
        Assert.Equal(20, shown);
        Assert.Equal(units, await encoding);
    }

    public static IEnumerable<object[]> Colours() =>
        from m in new[] { Av1MatrixCoefficients.Unspecified, Av1MatrixCoefficients.Bt709, Av1MatrixCoefficients.Bt601, Av1MatrixCoefficients.Smpte240, Av1MatrixCoefficients.Bt2020Ncl, Av1MatrixCoefficients.YCgCo }
        from full in new[] { false, true }
        select new object[] { m, full };

    /// <summary>Against the equations in floating point, over the whole range and at every width.</summary>
    [Theory]
    [MemberData(nameof(Colours))]
    public unsafe void ConverterMatchesTheEquations(Av1MatrixCoefficients matrix, bool full)
    {
        if (!RgbToYuvWeights.TryGetLumaWeights(matrix, out double kr, out double kb))
        {
            (kr, kb) = (0.299, 0.114);
        }
        double kg = 1 - kr - kb, ls = full ? 1 : 255 / 219.0, cs = full ? 1 : 255 / 224.0;
        YuvToRgbConverter converter = YuvToRgbConverter.For((int)matrix, full);
        var rng = new Random(1);
        for (int run = 0; run < 2000; run++)
        {
            int w = 1 + run % 70;
            bool half = (run & 128) != 0, blueFirst = (run & 256) != 0;
            byte[] y = new byte[w], u = new byte[w], v = new byte[w], got = new byte[3 * w + 1];
            rng.NextBytes(y);
            rng.NextBytes(u);
            rng.NextBytes(v);
            if (run % 5 == 0)
            {
                // The corners, where the sums are largest.
                for (int x = 0; x < w; x++)
                {
                    (y[x], u[x], v[x]) = ((byte)((rng.Next() & 1) * 255), (byte)((rng.Next() & 1) * 255), (byte)((rng.Next() & 1) * 255));
                }
            }
            got[3 * w] = 77;
            fixed (byte* py = y, pu = u, pv = v, d = got)
            {
                converter.Row(py, pu, pv, half, d, w, blueFirst);
            }
            Assert.Equal(77, got[3 * w]);
            for (int x = 0; x < w; x++)
            {
                double l = (y[x] - (full ? 0 : 16)) * ls, cb = (u[half ? x / 2 : x] - 128) * cs, cr = (v[half ? x / 2 : x] - 128) * cs;
                double r = l + 2 * (1 - kr) * cr, b = l + 2 * (1 - kb) * cb, g = l - (2 * (1 - kr) * kr * cr + 2 * (1 - kb) * kb * cb) / kg;
                double[] want = blueFirst ? new[] { b, g, r } : new[] { r, g, b };
                for (int c = 0; c < 3; c++)
                {
                    Assert.InRange(got[3 * x + c] - Math.Clamp(want[c], 0, 255), -0.6, 0.6);
                }
            }
        }
    }
}
