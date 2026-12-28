//-----------------------------------------------------------------------------
// Filename: AV1FrameDecoder.cs
//
// Description: The decoding half of AV1VideoEncoder: libaom's decoder, ported in
// Decoder/, given a temporal unit at a time and asked for its picture.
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
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using static SIPSorcery.AV1.aom_codec;
using static SIPSorcery.AV1.aom_decoder;

namespace SIPSorcery.AV1;

/// <summary>Decodes temporal units to I420, RGB or BGR. Calls are serialised by the caller.</summary>
internal sealed unsafe class AV1FrameDecoder : IDisposable
{
    /// <summary>The most threads a decoder takes: libaom's MAX_NUM_THREADS.</summary>
    internal const int MAX_THREADS = 64;

    /// <summary>The widest and highest picture decoded, as in Chromium's build of libaom.</summary>
    private const int MAX_SIZE = 16384;

    private static readonly ILogger logger = SIPSorcery.LogFactory.CreateLogger<AV1VideoEncoder>();

    private aom_codec_ctx_t* _codec;
    private int _codecThreads;
    private aom_image_t* _image;
    private bool _refused;

    /// <summary>The threads to decode on, or 0 to choose by the frame size. Applies from the next key frame.</summary>
    public int Threads { get; set; }

    /// <summary>The last unit did not decode, or needs a key frame that hasn't come.</summary>
    public bool KeyFrameRequired { get; private set; }

    public int Width => (int)_image->d_w;

    public int Height => (int)_image->d_h;

    ~AV1FrameDecoder() => Release();

    /// <summary>
    /// The threads a frame size is decoded on when none are set. Measured on a 10 core i9-10900, a
    /// 1080p frame of a stream with tiles takes 10 ms on one thread, 6 on two and 3.7 on four, and a
    /// 360p one 1.7, 1.2 and 1.1.
    /// </summary>
    internal static int ThreadsForFrameSize(int width, int height, int cores)
    {
        long pixels = (long)width * height;
        return Math.Max(1, Math.Min(pixels >= 1280 * 720 ? 4 : pixels > 640 * 360 ? 2 : 1, cores));
    }

    /// <summary>
    /// Decodes a temporal unit. True if it shows a picture, which the other members then describe,
    /// until the next call.
    /// </summary>
    public bool Decode(byte[] unit)
    {
        _image = null;
        if (unit.Length == 0)
        {
            return false;   // To libaom, a flush.
        }
        fixed (byte* p = unit)
        {
            aom_codec_stream_info_t info = default;
            bool key = aom_codec_peek_stream_info(av1_dx_iface.aom_codec_av1_dx(), p, (nuint)unit.Length, &info) == AOM_CODEC_OK && info.is_kf != 0;
            if (key && (info.w > MAX_SIZE || info.h > MAX_SIZE))
            {
                return Refuse($"its frames are {info.w}x{info.h}, over the {MAX_SIZE}x{MAX_SIZE} limit");
            }
            // The size is known at a key frame, which needs nothing decoded before it.
            int threads = Threads > 0 ? Threads : key ? ThreadsForFrameSize((int)info.w, (int)info.h, Environment.ProcessorCount) : Math.Max(_codecThreads, 1);
            if (_codec == null || (key && threads != _codecThreads))
            {
                Create(threads);
            }

            int err = aom_codec_decode(_codec, p, (nuint)unit.Length, null);
            if (err != AOM_CODEC_OK)
            {
                string detail = Tab.ToStr(aom_codec_error_detail(_codec)) ?? Tab.ToStr(aom_codec_error(_codec)) ?? "";
                if (detail.StartsWith("Bit-depth", StringComparison.Ordinal))
                {
                    return Refuse("it is 10 or 12-bit; only 8-bit is supported");
                }
                if (!KeyFrameRequired)
                {
                    logger.LogWarning("AV1 decode of a {Length} byte temporal unit failed ({Error}: {Detail}). A key frame is needed.", unit.Length, err, detail);
                }
                KeyFrameRequired = true;
                return false;
            }
        }

        // Of a unit with spatial layers the decoder gives only the highest.
        void* iter = null;
        aom_image_t* next;
        while ((next = aom_codec_get_frame(_codec, &iter)) != null)
        {
            _image = next;
        }
        // After an error the decoder shows nothing until a key frame.
        KeyFrameRequired = ((aom_codec_alg_priv_t*)_codec->priv)->need_resync != 0;
        _refused = false;
        return _image != null;
    }

    /// <summary>A stream that another key frame wouldn't help with, so none is asked for.</summary>
    private bool Refuse(string why)
    {
        if (!_refused)
        {
            _refused = true;
            logger.LogError("The AV1 stream can't be decoded: {Reason}.", why);
        }
        KeyFrameRequired = false;
        return false;
    }

    private void Create(int threads)
    {
        Destroy();
        _codec = (aom_codec_ctx_t*)NativeMemory.AllocZeroed((nuint)sizeof(aom_codec_ctx_t));
        aom_codec_dec_cfg_t cfg = new aom_codec_dec_cfg_t { threads = (uint)threads, allow_lowbitdepth = 1 };
        if (aom_codec_dec_init_ver(_codec, av1_dx_iface.aom_codec_av1_dx(), &cfg, 0, AOM_DECODER_ABI_VERSION) != AOM_CODEC_OK)
        {
            NativeMemory.Free(_codec);
            _codec = null;
            throw new InvalidOperationException("The AV1 decoder could not be created.");
        }
        _codecThreads = threads;
    }

    /// <summary>The bytes between rows, and in all, of the picture in a format.</summary>
    public int Size(VideoPixelFormatsEnum format, out int stride)
    {
        if (format == VideoPixelFormatsEnum.I420)
        {
            stride = Width;
            return Width * Height + 2 * ((Width + 1) / 2) * ((Height + 1) / 2);
        }
        stride = (3 * Width + 3) / 4 * 4;
        return stride * Height;
    }

    /// <summary>Writes the picture, <see cref="Size"/> bytes of it.</summary>
    public void Write(byte* dst, VideoPixelFormatsEnum format)
    {
        aom_image_t* img = _image;
        int w = Width, h = Height, xs = (int)img->x_chroma_shift, ys = (int)img->y_chroma_shift;
        if (format != VideoPixelFormatsEnum.I420)
        {
            var converter = YuvToRgbConverter.For(img->mc, img->range != 0);
            int stride = (3 * w + 3) / 4 * 4;
            for (int r = 0; r < h; r++)
            {
                byte* u = img->planes[1] + (nint)(r >> ys) * img->stride[1], v = img->planes[2] + (nint)(r >> ys) * img->stride[2];
                converter.Row(img->planes[0] + (nint)r * img->stride[0], u, v, xs != 0, dst, w, format == VideoPixelFormatsEnum.Bgr);
                for (int c = 3 * w; c < stride; c++)
                {
                    dst[c] = 0;
                }
                dst += stride;
            }
            return;
        }
        for (int plane = 0; plane < 3; plane++)
        {
            int pw = plane == 0 ? w : (w + 1) / 2, ph = plane == 0 ? h : (h + 1) / 2;
            // 4:4:4 and 4:2:2 streams' chroma is point sampled down to 4:2:0.
            int skipX = plane == 0 ? 0 : 1 - xs, skipY = plane == 0 ? 0 : 1 - ys;
            for (int r = 0; r < ph; r++)
            {
                byte* row = img->planes[plane] + ((nint)r << skipY) * img->stride[plane];
                if (skipX == 0)
                {
                    Buffer.MemoryCopy(row, dst, pw, pw);
                }
                else
                {
                    for (int c = 0; c < pw; c++)
                    {
                        dst[c] = row[c << 1];
                    }
                }
                dst += pw;
            }
        }
    }

    private void Destroy()
    {
        _image = null;
        if (_codec != null)
        {
            aom_codec_destroy(_codec);
            NativeMemory.Free(_codec);
            _codec = null;
        }
    }

    private void Release() => Destroy();

    public void Dispose()
    {
        Release();
        GC.SuppressFinalize(this);
    }
}
