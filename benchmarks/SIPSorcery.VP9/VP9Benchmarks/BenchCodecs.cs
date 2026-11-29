//-----------------------------------------------------------------------------
// Filename: BenchCodecs.cs
//
// Description: The VP9 encoder and decoder as the benchmarks drive them: the
// port's libvpx API with VP9Codec's realtime settings, but with frames stamped
// at a steady 30 a second. VP9Codec stamps frames by the wall clock, so a
// benchmark that encodes faster than real time would give its rate control a
// higher frame rate, and so a different amount of work, from run to run.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
// 29 Nov 2026  Claude          Row based multithreading on by default, as VP9Codec.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Runtime.InteropServices;
using SIPSorcery.VP9;
using static SIPSorcery.VP9.vp8;
using static SIPSorcery.VP9.vp8cx;
using static SIPSorcery.VP9.vpx_codec;
using static SIPSorcery.VP9.vpx_decoder;
using static SIPSorcery.VP9.vpx_encoder;
using static SIPSorcery.VP9.vpx_image_c;

namespace VP9Benchmarks;

internal static class Resolutions
{
    public static (int Width, int Height) Parse(string resolution)
    {
        string[] parts = resolution.Split('x');
        return (int.Parse(parts[0]), int.Parse(parts[1]));
    }
}

/// <summary>The encoder settings a benchmark run varies.</summary>
internal sealed class EncoderSettings
{
    /// <summary>libvpx's cpu-used, 7 as libwebrtc uses above CIF.</summary>
    public int Speed = 7;

    /// <summary>0 picks <see cref="BenchEncoder.AUTO_BITS_PER_PIXEL"/>.</summary>
    public int Kbps;

    public int Threads = 1;

    /// <summary>log2 of the tile columns; -1 picks log2 of the threads, as libwebrtc does.</summary>
    public int TileColumns = -1;

    /// <summary>
    /// Row based multithreading, which libwebrtc and VP9Codec turn on with more than one thread: the
    /// threads share out the tiles' superblock rows.
    /// </summary>
    public bool RowMt;
}

internal sealed unsafe class BenchEncoder : IDisposable
{
    public const int FRAME_RATE = 30;

    /// <summary>The bitrate when none is given: 0.05 bits a pixel at 30 frames a second, 3.1 Mbps at 1080p.</summary>
    public const double AUTO_BITS_PER_PIXEL = 0.05;

    private const int TIMEBASE = 90000;

    private vpx_codec_ctx_t* _codec;
    private vpx_codec_enc_cfg_t* _cfg;
    private vpx_image_t* _image;
    private readonly int _width;
    private readonly int _height;
    private long _frames;

    public int Kbps { get; }

    /// <summary>Frames the rate control dropped (none, with frame dropping off as VP9Codec has it).</summary>
    public int Skipped { get; private set; }

    public BenchEncoder(int width, int height, EncoderSettings settings)
    {
        _width = width;
        _height = height;
        Kbps = settings.Kbps > 0 ? settings.Kbps : (int)Math.Round((double)width * height * FRAME_RATE * AUTO_BITS_PER_PIXEL / 1000);

        vpx_codec_iface* iface = vp9_cx_iface.vpx_codec_vp9_cx();
        _cfg = (vpx_codec_enc_cfg_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_enc_cfg_t));
        Check(vpx_codec_enc_config_default(iface, _cfg, 0), "vpx_codec_enc_config_default");
        // VP9Codec's settings (libwebrtc's for one layer).
        _cfg->g_w = (uint)width;
        _cfg->g_h = (uint)height;
        _cfg->g_timebase.num = 1;
        _cfg->g_timebase.den = TIMEBASE;
        _cfg->g_threads = (uint)settings.Threads;
        _cfg->g_lag_in_frames = 0;
        _cfg->g_error_resilient = 0;
        _cfg->g_pass = VPX_RC_ONE_PASS;
        _cfg->rc_end_usage = VPX_CBR;
        _cfg->rc_target_bitrate = (uint)Kbps;
        _cfg->rc_min_quantizer = 2;
        _cfg->rc_max_quantizer = 52;
        _cfg->rc_undershoot_pct = 50;
        _cfg->rc_overshoot_pct = 50;
        _cfg->rc_buf_sz = 1000;
        _cfg->rc_buf_initial_sz = 500;
        _cfg->rc_buf_optimal_sz = 600;
        _cfg->rc_dropframe_thresh = 0;
        _cfg->kf_mode = VPX_KF_AUTO;
        _cfg->kf_min_dist = 0;
        _cfg->kf_max_dist = 3000;

        _codec = (vpx_codec_ctx_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_ctx_t));
        Check(vpx_codec_enc_init_ver(_codec, iface, _cfg, 0, VPX_ENCODER_ABI_VERSION), "vpx_codec_enc_init_ver");
        Check(vpx_codec_control_(_codec, VP8E_SET_CPUUSED, settings.Speed), "VP8E_SET_CPUUSED");
        Check(vpx_codec_control_(_codec, VP9E_SET_AQ_MODE, 3), "VP9E_SET_AQ_MODE");
        Check(vpx_codec_control_(_codec, VP9E_SET_NOISE_SENSITIVITY, 0), "VP9E_SET_NOISE_SENSITIVITY");
        int tileColumns = settings.TileColumns >= 0 ? settings.TileColumns : (int)Math.Log2(settings.Threads);
        Check(vpx_codec_control_(_codec, VP9E_SET_TILE_COLUMNS, tileColumns), "VP9E_SET_TILE_COLUMNS");
        Check(vpx_codec_control_(_codec, VP9E_SET_ROW_MT, settings.RowMt ? 1 : 0), "VP9E_SET_ROW_MT");

        _image = (vpx_image_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_image_t));
        if (vpx_img_alloc(_image, VPX_IMG_FMT_I420, (uint)width, (uint)height, 16) == null)
        {
            throw new OutOfMemoryException("vpx_img_alloc");
        }
    }

    /// <summary>Encodes one packed I420 frame and returns the bytes coded.</summary>
    public long Encode(byte[] i420)
    {
        int cw = (_width + 1) / 2, ch = (_height + 1) / 2;
        fixed (byte* p = i420)
        {
            byte* src = p;
            for (int plane = 0; plane < 3; plane++)
            {
                int pw = plane == 0 ? _width : cw;
                int ph = plane == 0 ? _height : ch;
                byte* dst = _image->planes[plane];
                int stride = _image->stride[plane];
                for (int r = 0; r < ph; r++)
                {
                    Buffer.MemoryCopy(src, dst + r * stride, pw, pw);
                    src += pw;
                }
            }
        }
        long pts = _frames++ * (TIMEBASE / FRAME_RATE);
        Check(vpx_codec_encode(_codec, _image, pts, TIMEBASE / FRAME_RATE, 0, VPX_DL_REALTIME), "vpx_codec_encode");
        long bytes = 0;
        bool coded = false;
        void* iter = null;
        vpx_codec_cx_pkt_t* pkt;
        while ((pkt = vpx_codec_get_cx_data(_codec, &iter)) != null)
        {
            if (pkt->kind == VPX_CODEC_CX_FRAME_PKT)
            {
                bytes += (long)pkt->data.frame.sz;
                coded = true;
                if (KeepLast)
                {
                    Last = new ReadOnlySpan<byte>(pkt->data.frame.buf, (int)pkt->data.frame.sz).ToArray();
                }
            }
        }
        if (!coded)
        {
            Skipped++;
        }
        return bytes;
    }

    /// <summary>The last frame, when <see cref="KeepLast"/> is set.</summary>
    public byte[]? Last { get; private set; }

    public bool KeepLast { get; set; }

    public void Dispose()
    {
        if (_codec != null)
        {
            vpx_codec_destroy(_codec);
            NativeMemory.Free(_codec);
            _codec = null;
        }
        if (_image != null)
        {
            vpx_img_free(_image);
            NativeMemory.Free(_image);
            _image = null;
        }
        if (_cfg != null)
        {
            NativeMemory.Free(_cfg);
            _cfg = null;
        }
    }

    private void Check(int res, string what)
    {
        if (res != VPX_CODEC_OK)
        {
            throw new InvalidOperationException($"{what} failed: {res}");
        }
    }
}

internal sealed unsafe class BenchDecoder : IDisposable
{
    private vpx_codec_ctx_t* _codec;

    public BenchDecoder(int threads = 1)
    {
        _codec = (vpx_codec_ctx_t*)NativeMemory.AllocZeroed((nuint)sizeof(vpx_codec_ctx_t));
        vpx_codec_dec_cfg_t cfg = new vpx_codec_dec_cfg_t { threads = (uint)threads };
        if (vpx_codec_dec_init_ver(_codec, vp9_dx_iface.vpx_codec_vp9_dx(), &cfg, 0, VPX_DECODER_ABI_VERSION) != VPX_CODEC_OK)
        {
            throw new InvalidOperationException("vpx_codec_dec_init_ver failed");
        }
    }

    /// <summary>Decodes one frame; false when it did not decode or showed no picture.</summary>
    public bool Decode(byte[] frame)
    {
        fixed (byte* p = frame)
        {
            if (vpx_codec_decode(_codec, p, (uint)frame.Length, null, 0) != VPX_CODEC_OK)
            {
                return false;
            }
        }
        void* iter = null;
        bool shown = false;
        while (vpx_codec_get_frame(_codec, &iter) != null)
        {
            shown = true;
        }
        return shown;
    }

    public void Dispose()
    {
        if (_codec != null)
        {
            vpx_codec_destroy(_codec);
            NativeMemory.Free(_codec);
            _codec = null;
        }
    }
}
