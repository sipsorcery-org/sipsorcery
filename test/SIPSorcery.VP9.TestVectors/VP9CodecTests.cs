//-----------------------------------------------------------------------------
// Filename: VP9CodecTests.cs
//
// Description: Tests of the VP9Codec facade: encode and decode round trips
// through the IVideoEncoder surface, key frame forcing, bitrate and size
// changes.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
// 29 Nov 2026  Claude          The thread policy for client machines.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.VP9.TestVectors;

public unsafe class VP9CodecTests
{
    private static byte[] Frame(int w, int h, int index)
    {
        int cw = (w + 1) / 2, ch = (h + 1) / 2;
        var buf = new byte[w * h + 2 * cw * ch];
        fixed (byte* p = buf)
        {
            Content.Frame(0, 1, index, w, h, 1, 1, p, w, p + w * h, cw, p + w * h + cw * ch, cw);
        }
        return buf;
    }

    // VP9 uncompressed header, profile 0: frame_marker(2) profile(2) show_existing_frame(1) frame_type(1).
    private static bool IsKeyFrame(byte[] frame) => (frame[0] & 0xC8) == 0x80 && (frame[0] & 0x04) == 0;

    private static double LumaPsnr(byte[] a, byte[] b, int w, int h)
    {
        double sse = 0;
        for (int i = 0; i < w * h; i++)
        {
            int d = a[i] - b[i];
            sse += d * d;
        }
        return sse == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 * w * h / sse);
    }

    [Fact]
    public void EncodesAndDecodesI420()
    {
        const int W = 320, H = 240;
        using var codec = new VP9Codec(targetBitrateKbps: 800);
        for (int i = 0; i < 20; i++)
        {
            byte[] src = Frame(W, H, i);
            byte[] encoded = codec.EncodeVideo(W, H, src, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
            Assert.NotNull(encoded);
            if (i == 0)
            {
                Assert.True(IsKeyFrame(encoded));
            }
            var images = codec.DecodeVideoFaster(encoded, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9).ToList();
            Assert.Single(images);
            Assert.Equal(W, images[0].Width);
            Assert.Equal(H, images[0].Height);
            byte[] decoded = new byte[W * H];
            Marshal.Copy(images[0].Sample, decoded, 0, W * H);
            double psnr = LumaPsnr(src, decoded, W, H);
            Assert.True(psnr > 28, $"frame {i}: luma PSNR {psnr:F1} dB");
        }
    }

    [Fact]
    public void DecodesToBgr()
    {
        const int W = 176, H = 144;
        using var codec = new VP9Codec();
        byte[] encoded = codec.EncodeVideo(W, H, Frame(W, H, 0), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
        var samples = codec.DecodeVideo(encoded, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.VP9).ToList();
        Assert.Single(samples);
        Assert.Equal(VideoPixelFormatsEnum.Bgr, samples[0].PixelFormat);
        Assert.Equal((uint)W, samples[0].Width);
        Assert.True(samples[0].Sample.Length >= W * H * 3);
    }

    [Theory]
    [InlineData(VideoPixelFormatsEnum.Bgr)]
    [InlineData(VideoPixelFormatsEnum.Rgb)]
    public void DecodesFasterToRgb(VideoPixelFormatsEnum format)
    {
        const int W = 97, H = 61;
        using var codec = new VP9Codec();
        byte[] encoded = codec.EncodeVideo(W, H, Frame(W, H, 0), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
        byte[] i420 = codec.DecodeVideo(encoded, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9).Single().Sample;
        byte[] expected = format == VideoPixelFormatsEnum.Bgr
            ? PixelConverter.I420toBGR(i420, W, H, out int stride)
            : PixelConverter.I420toRGB(i420, W, H, out stride);

        using var decoder = new VP9Codec();
        var image = decoder.DecodeVideoFaster(encoded, format, VideoCodecsEnum.VP9).Single();
        Assert.Equal(format, image.PixelFormat);
        Assert.Equal(stride, image.Stride);
        Assert.Equal(expected, image.GetBuffer());
        var sample = decoder.DecodeVideo(encoded, format, VideoCodecsEnum.VP9).Single();
        Assert.Equal(format, sample.PixelFormat);
    }

    [Fact]
    public void RequiresKeyFrameWhenJoinedMidStream()
    {
        const int W = 176, H = 144;
        using var encoder = new VP9Codec();
        var frames = Enumerable.Range(0, 4).Select(i =>
        {
            if (i == 3)
            {
                encoder.ForceKeyFrame();
            }
            return encoder.EncodeVideo(W, H, Frame(W, H, i), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
        }).ToList();

        using var decoder = new VP9Codec();
        Assert.Empty(decoder.DecodeVideoFaster(frames[1], VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9));
        Assert.True(decoder.KeyFrameRequired);
        Assert.Empty(decoder.DecodeVideoFaster(frames[2], VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9));
        Assert.True(decoder.KeyFrameRequired);
        Assert.Single(decoder.DecodeVideoFaster(frames[3], VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9));
        Assert.False(decoder.KeyFrameRequired);
    }

    [Fact]
    public void EndPointRaisesBgrAndKeyFrameRequests()
    {
        const int W = 176, H = 144;
        using var encoder = new VP9Codec();
        byte[] key = encoder.EncodeVideo(W, H, Frame(W, H, 0), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
        byte[] inter = encoder.EncodeVideo(W, H, Frame(W, H, 1), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);

        using var sink = new VP9NetVideoEndPoint();
        int requests = 0, pictures = 0;
        sink.OnKeyFrameRequired += () => requests++;
        sink.OnVideoSinkDecodedSampleFaster += image =>
        {
            Assert.Equal(VideoPixelFormatsEnum.Bgr, image.PixelFormat);
            Assert.Equal(W, image.Width);
            pictures++;
        };
        sink.GotVideoFrame(null, 0, inter, VP9NetVideoEndPoint.SupportedFormats[0]);
        Assert.Equal(1, requests);
        Assert.Equal(0, pictures);
        sink.GotVideoFrame(null, 0, key, VP9NetVideoEndPoint.SupportedFormats[0]);
        sink.GotVideoFrame(null, 3000, inter, VP9NetVideoEndPoint.SupportedFormats[0]);
        Assert.Equal(2, pictures);
        Assert.False(sink.KeyFrameRequired);
    }

    [Fact]
    public void ForcesKeyFrames()
    {
        const int W = 176, H = 144;
        using var codec = new VP9Codec();
        for (int i = 0; i < 8; i++)
        {
            if (i == 5)
            {
                codec.ForceKeyFrame();
            }
            byte[] encoded = codec.EncodeVideo(W, H, Frame(W, H, i), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
            Assert.Equal(i == 0 || i == 5, IsKeyFrame(encoded));
        }
    }

    [Fact]
    public void FollowsBitrateAndSizeChanges()
    {
        // The codec times frames by their arrival, so they come at about 30 a second: back to back
        // (a few ms each), both bitrates would be below what the highest quantiser gives a frame.
        using var codec = new VP9Codec(targetBitrateKbps: 1500);
        int high = 0, low = 0;
        for (int i = 0; i < 40; i++)
        {
            if (i == 20)
            {
                codec.TargetBitrateKbps = 100;
            }
            Thread.Sleep(33);
            byte[] encoded = codec.EncodeVideo(320, 240, Frame(320, 240, i), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
            if (i >= 5 && i < 20)
            {
                high += encoded.Length;
            }
            else if (i >= 25)
            {
                low += encoded?.Length ?? 0;
            }
        }
        Assert.True(low < high, $"bytes at 1500 kbps {high}, at 100 kbps {low}");

        // A new size starts a new stream with a key frame.
        byte[] resized = codec.EncodeVideo(176, 144, Frame(176, 144, 0), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
        Assert.True(IsKeyFrame(resized));
        var images = codec.DecodeVideoFaster(resized, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9).ToList();
        Assert.Equal(176, images.Single().Width);
    }

    /// <summary>
    /// With <see cref="VP9Codec.FrameRate"/> set, frames encoded back to back are stamped at that rate,
    /// not by when they came: the output doesn't depend on timing, and a lower rate gives each frame more.
    /// </summary>
    [Fact]
    public void StampsFramesAtTheFrameRate()
    {
        int[] Encode(int frameRate)
        {
            using var codec = new VP9Codec(targetBitrateKbps: 500) { FrameRate = frameRate };
            return Enumerable.Range(0, 30)
                .Select(i => codec.EncodeVideo(320, 240, Frame(320, 240, i), VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9)?.Length ?? 0)
                .ToArray();
        }

        int[] first = Encode(30);
        Thread.Sleep(50);
        Assert.Equal(first, Encode(30));
        int at120 = Encode(120).Skip(1).Sum(), at30 = first.Skip(1).Sum();
        Assert.True(at120 < at30, $"bytes after the key frame at 30 fps {at30}, at 120 fps {at120}");
        Assert.Throws<ArgumentOutOfRangeException>(() => new VP9Codec { FrameRate = -1 });
    }

    /// <summary>Profile 1 streams come out as I420 too: same luma as the native decoder, chroma point sampled.</summary>
    [Theory]
    [InlineData("p1-444-rt.ivf")]
    [InlineData("p1-422-good.ivf")]
    [InlineData("p1-440-good.ivf")]
    public void DecodesProfile1ToI420(string name)
    {
        var (w, h, frames) = Ivf.Read(System.IO.Path.Combine(AppContext.BaseDirectory, "TestVectors", name));
        using var codec = new VP9Codec();
        vpx_codec_ctx_t native = default;
        vpx_codec_dec_cfg_t cfg = new vpx_codec_dec_cfg_t { threads = 1 };
        Assert.Equal(0, (int)vpx_decoder.vpx_codec_dec_init_ver(&native, vp9_dx_iface.vpx_codec_vp9_dx(), &cfg, 0, vpx_decoder.VPX_DECODER_ABI_VERSION));
        try
        {
            foreach (byte[] frame in frames)
            {
                var images = codec.DecodeVideoFaster(frame, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9).ToList();
                fixed (byte* p = frame)
                {
                    Assert.Equal(0, (int)vpx_decoder.vpx_codec_decode(&native, p, (uint)frame.Length, null, 0));
                }
                void* iter = null;
                vpx_image_t* img = vpx_decoder.vpx_codec_get_frame(&native, &iter);
                if (img == null)
                {
                    Assert.Empty(images);
                    continue;
                }
                var image = Assert.Single(images);
                Assert.Equal((int)img->d_w, image.Width);
                Assert.Equal((int)img->d_h, image.Height);
                int cw = (image.Width + 1) / 2, ch = (image.Height + 1) / 2;
                byte* got = (byte*)image.Sample;
                for (int r = 0; r < image.Height; r++)
                {
                    Assert.True(new ReadOnlySpan<byte>(img->planes[0] + r * img->stride[0], image.Width)
                        .SequenceEqual(new ReadOnlySpan<byte>(got + r * image.Width, image.Width)), $"luma row {r}");
                }
                // The first V sample of the last chroma row: plane 2 row (ch-1) << (1 - y_chroma_shift).
                int srcRow = (ch - 1) << (1 - (int)img->y_chroma_shift);
                Assert.Equal(img->planes[2][srcRow * img->stride[2]], got[image.Width * image.Height + cw * ch + (ch - 1) * cw]);
            }
        }
        finally
        {
            vpx_codec.vpx_codec_destroy(&native);
        }
    }

    [Theory]
    [InlineData(64, 48)]
    [InlineData(97, 61)]
    public void EncodesBgr(int W, int H)
    {
        // The key frame is the one encoding PixelConverter's I420 gives (later frames' rate control
        // follows the wall clock, so two encoders differ), and the conversion buffer, reused
        // frame after frame, keeps the stream decodable.
        using var codec = new VP9Codec();
        using var reference = new VP9Codec();
        for (int f = 0; f < 3; f++)
        {
            var bgr = new byte[W * H * 3];
            for (int i = 0; i < bgr.Length; i++)
            {
                bgr[i] = (byte)(i * 7 + f * 13);
            }
            byte[] encoded = codec.EncodeVideo(W, H, bgr, VideoPixelFormatsEnum.Bgr, VideoCodecsEnum.VP9);
            if (f == 0)
            {
                byte[] i420 = PixelConverter.ToI420(W, H, W * 3, bgr, VideoPixelFormatsEnum.Bgr);
                Assert.Equal(reference.EncodeVideo(W, H, i420, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9), encoded);
            }
            Assert.Equal(f == 0, IsKeyFrame(encoded));
            Assert.Single(codec.DecodeVideoFaster(encoded, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9));
        }
    }

    /// <summary>
    /// The threads the codec picks by frame size: 1, 2 from 640x360, 4 from 1280x720, 8 from 1920x1080
    /// and 16 from 2560x1440, no more than the processors.
    /// </summary>
    [Theory]
    [InlineData(320, 240, 20, 1)]
    [InlineData(640, 360, 20, 2)]
    [InlineData(640, 360, 1, 1)]
    [InlineData(1280, 720, 20, 4)]
    [InlineData(1280, 720, 3, 3)]
    [InlineData(1600, 900, 20, 4)]
    [InlineData(1920, 1080, 20, 8)]
    [InlineData(1920, 1080, 6, 6)]
    [InlineData(2560, 1440, 20, 16)]
    [InlineData(2560, 1440, 8, 8)]
    [InlineData(3840, 2160, 20, 16)]
    public void PicksThreadsByFrameSize(int W, int H, int cores, int threads)
    {
        Assert.Equal(threads, VP9Codec.ThreadsForFrameSize(W, H, cores));
    }

    /// <summary>
    /// Threads: the frames encoded on threads (4 at 1280x720 and 16 at 2560x1440 by default, on enough
    /// processors, else as asked), and the decoder's threads, give the frames one decoder thread does.
    /// </summary>
    [Theory]
    [InlineData(1280, 720, 0)]
    [InlineData(2560, 1440, 0)]
    [InlineData(1920, 1080, 4)]
    [InlineData(640, 360, 2)]
    public void EncodesAndDecodesOnThreads(int W, int H, int threads)
    {
        int threadsBefore = worker_threads.live_threads;
        // 2 Mbps leaves a 2560x1440 key frame of this content under the PSNR bar on any thread count.
        using (var codec = new VP9Codec(targetBitrateKbps: W * H > 1920 * 1080 ? 8000 : 2000, threads: threads))
        using (var oneThread = new VP9Codec(threads: 1))
        {
            for (int i = 0; i < 8; i++)
            {
                byte[] src = Frame(W, H, i);
                byte[] encoded = codec.EncodeVideo(W, H, src, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9);
                byte[] decoded = codec.DecodeVideo(encoded, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9).Single().Sample;
                Assert.Equal(oneThread.DecodeVideo(encoded, VideoPixelFormatsEnum.I420, VideoCodecsEnum.VP9).Single().Sample, decoded);
                double psnr = LumaPsnr(src, decoded, W, H);
                Assert.True(psnr > 28, $"frame {i}: luma PSNR {psnr:F1} dB");
            }
            if (threads > 1 || Environment.ProcessorCount > 4)
            {
                Assert.True(worker_threads.live_threads > threadsBefore, "no worker threads ran");
            }
        }
        Assert.Equal(threadsBefore, worker_threads.live_threads);
    }
}
