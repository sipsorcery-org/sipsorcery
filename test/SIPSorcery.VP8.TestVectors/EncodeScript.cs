//-----------------------------------------------------------------------------
// Filename: EncodeScript.cs
//
// Description: Runs one encoder script line (refharness/scripts/encode.txt)
// through the ported vpx encoder API, exactly as the reference harness's
// encode_run (refharness/src/encode_run.c) drives the C encoder: the same
// config, controls, per-frame events, layer flags and synthetic content
// (Content.cs), so the output packets can be compared byte for byte with
// reference/encode.tsv.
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
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using static SIPSorcery.VP8.vp8;
using static SIPSorcery.VP8.vp8cx;
using static SIPSorcery.VP8.vpx_codec;
using static SIPSorcery.VP8.vpx_encoder;
using static SIPSorcery.VP8.vpx_image_c;

namespace SIPSorcery.VP8.TestVectors;

/// <summary>One output packet of a scripted encode.</summary>
internal sealed class EncodedPacket
{
    public int Index;
    public int Frame;
    public long Pts;
    public uint Flags;
    public byte[] Data;

    /// <summary>The reference row after the name: packet, frame, pts, size, flags, md5.</summary>
    public string Row => string.Format(CultureInfo.InvariantCulture, "{0}\t{1}\t{2}\t{3}\t{4}\t{5}",
        Index, Frame, Pts, Data.Length, Flags, Convert.ToHexString(MD5.HashData(Data)).ToLowerInvariant());
}

internal static unsafe class EncodeScript
{
    private sealed class Event
    {
        public int Kind;   // 0 kf, 1 kbps, 2 size, 3 flags, 4 map, 5 roi, 6 scale
        public int Frame;
        public int A;
        public int B;
    }

    private sealed class Params
    {
        public int W = 176, H = 144, Frames = 10, Kind, Fps = 30;
        public uint Seed = 1;
        public int Cpu = -6, End, Kbps = 300, Minq = 2, Maxq = 56, Cq = 30, Lag, Aar, Kfmax = 3000, Kfauto = 1, Er;
        public int Sharp = -1, Sthresh = -1, Drop, Resize, Under = 100, Over = 15, Buf = 1000, Bufinit = 500, Bufopt = 600;
        public int Gfboost = -1, Maxintra = -1, Threads = 1, Parts, Screen, Tune, Ts = 1, Dl;
        public readonly List<Event> Events = new List<Event>();
    }

    private static void ParseEvents(Params p, string v)
    {
        foreach (string tok in v.Split(','))
        {
            int at = tok.IndexOf('@');
            string tag = tok.Substring(0, at);
            string rest = tok.Substring(at + 1);
            int eq = rest.IndexOf('=');
            var e = new Event { Frame = int.Parse(eq < 0 ? rest : rest.Substring(0, eq), CultureInfo.InvariantCulture) };
            string arg = eq < 0 ? null : rest.Substring(eq + 1);
            switch (tag)
            {
                case "kf":
                    e.Kind = 0;
                    break;
                case "kbps":
                    e.Kind = 1;
                    e.A = int.Parse(arg, CultureInfo.InvariantCulture);
                    break;
                case "size":
                    e.Kind = 2;
                    string[] wh = arg.Split('x');
                    e.A = int.Parse(wh[0], CultureInfo.InvariantCulture);
                    e.B = int.Parse(wh[1], CultureInfo.InvariantCulture);
                    break;
                case "map":
                    e.Kind = 4;
                    break;
                case "roi":
                    e.Kind = 5;
                    break;
                case "scale":
                    e.Kind = 6;
                    e.A = arg[0] - '0';
                    e.B = arg[1] - '0';
                    break;
                case "flags":
                    e.Kind = 3;
                    e.A = (int)uint.Parse(arg, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    break;
                default:
                    throw new FormatException("bad event " + tok);
            }
            p.Events.Add(e);
        }
    }

    private static Params Parse(string line, out string name)
    {
        var p = new Params();
        string[] toks = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        name = toks[0];
        for (int i = 1; i < toks.Length; i++)
        {
            int eq = toks[i].IndexOf('=');
            string k = toks[i].Substring(0, eq);
            string v = toks[i].Substring(eq + 1);
            int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int iv);
            switch (k)
            {
                case "w": p.W = iv; break;
                case "h": p.H = iv; break;
                case "frames": p.Frames = iv; break;
                case "kind": p.Kind = iv; break;
                case "fps": p.Fps = iv; break;
                case "cpu": p.Cpu = iv; break;
                case "kbps": p.Kbps = iv; break;
                case "minq": p.Minq = iv; break;
                case "maxq": p.Maxq = iv; break;
                case "cq": p.Cq = iv; break;
                case "kfmax": p.Kfmax = iv; break;
                case "kfauto": p.Kfauto = iv; break;
                case "er": p.Er = iv; break;
                case "sharp": p.Sharp = iv; break;
                case "sthresh": p.Sthresh = iv; break;
                case "drop": p.Drop = iv; break;
                case "resize": p.Resize = iv; break;
                case "under": p.Under = iv; break;
                case "over": p.Over = iv; break;
                case "buf": p.Buf = iv; break;
                case "bufinit": p.Bufinit = iv; break;
                case "bufopt": p.Bufopt = iv; break;
                case "gfboost": p.Gfboost = iv; break;
                case "maxintra": p.Maxintra = iv; break;
                case "threads": p.Threads = iv; break;
                case "parts": p.Parts = iv; break;
                case "screen": p.Screen = iv; break;
                case "tune": p.Tune = iv; break;
                case "lag": p.Lag = iv; break;
                case "ts": p.Ts = iv; break;
                case "dl": p.Dl = v == "rt" ? 0 : 1; break;
                case "aar": p.Aar = iv; break;
                case "seed": p.Seed = uint.Parse(v, CultureInfo.InvariantCulture); break;
                case "end": p.End = v == "cbr" ? 0 : v == "vbr" ? 1 : 2; break;
                case "ev": ParseEvents(p, v); break;
                default: throw new FormatException(name + ": bad key " + k);
            }
        }
        return p;
    }

    private static void ApplyCfg(Params p, vpx_codec_enc_cfg_t* cfg, int w, int h)
    {
        cfg->g_w = (uint)w;
        cfg->g_h = (uint)h;
        cfg->g_timebase.num = 1;
        cfg->g_timebase.den = p.Fps;
        cfg->g_threads = (uint)p.Threads;
        cfg->g_lag_in_frames = (uint)p.Lag;
        cfg->g_error_resilient = (uint)p.Er;
        cfg->rc_end_usage = p.End == 0 ? VPX_CBR : p.End == 1 ? VPX_VBR : VPX_CQ;
        cfg->rc_target_bitrate = (uint)p.Kbps;
        cfg->rc_min_quantizer = (uint)p.Minq;
        cfg->rc_max_quantizer = (uint)p.Maxq;
        cfg->rc_dropframe_thresh = (uint)p.Drop;
        cfg->rc_resize_allowed = (uint)p.Resize;
        cfg->rc_undershoot_pct = (uint)p.Under;
        cfg->rc_overshoot_pct = (uint)p.Over;
        cfg->rc_buf_sz = (uint)p.Buf;
        cfg->rc_buf_initial_sz = (uint)p.Bufinit;
        cfg->rc_buf_optimal_sz = (uint)p.Bufopt;
        cfg->kf_mode = p.Kfauto != 0 ? VPX_KF_AUTO : VPX_KF_DISABLED;
        cfg->kf_min_dist = 0;
        cfg->kf_max_dist = (uint)p.Kfmax;
        if (p.Ts > 1)
        {
            cfg->ts_number_layers = (uint)p.Ts;
            cfg->ts_periodicity = p.Ts == 2 ? 2u : 4u;
            for (int t = 0; t < p.Ts; ++t)
            {
                cfg->ts_rate_decimator[t] = 1u << (p.Ts - 1 - t);
                cfg->ts_target_bitrate[t] = (uint)(p.Kbps * (t + 1) / p.Ts);
            }
            cfg->ts_layer_id[0] = 0;
            cfg->ts_layer_id[1] = p.Ts == 2 ? 1u : 2u;
            cfg->ts_layer_id[2] = 1;
            cfg->ts_layer_id[3] = 2;
        }
    }

    /// <summary>encode_run.c's layer_flags.</summary>
    private static int LayerFlags(int ts, int tid)
    {
        if (tid == 0)
        {
            return VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF;
        }
        if (tid == 1 && ts == 3)
        {
            return VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_ARF;
        }
        return VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF | VP8_EFLAG_NO_UPD_ENTROPY;
    }

    /// <summary>A checkerboard of 4x4 macroblock squares (active map), or four quadrants of segments (region of interest).</summary>
    private static void SetMap(vpx_codec_ctx_t* codec, bool roi, int cw, int ch, string name)
    {
        int mc = (cw + 15) / 16, mr = (ch + 15) / 16;
        byte[] data = new byte[mc * mr];
        for (int r = 0; r < mr; ++r)
        {
            for (int c = 0; c < mc; ++c)
            {
                data[r * mc + c] = (byte)(roi ? (r * 2 >= mr ? 2 : 0) + (c * 2 >= mc ? 1 : 0) : ((r >> 2) + (c >> 2)) & 1);
            }
        }
        fixed (byte* map = data)
        {
            if (!roi)
            {
                vpx_active_map_t am = new vpx_active_map_t { active_map = map, rows = (uint)mr, cols = (uint)mc };
                Ctrl(codec, VP8E_SET_ACTIVEMAP, (nint)(&am), name);
                return;
            }
            vpx_roi_map_t rm = default;
            rm.roi_map = map;
            rm.rows = (uint)mr;
            rm.cols = (uint)mc;
            ReadOnlySpan<int> dq = [0, -10, 10, 20], dlf = [0, 5, -5, 10], st = [0, 100, 1000, 0];
            for (int r = 0; r < 4; ++r)
            {
                rm.delta_q[r] = dq[r];
                rm.delta_lf[r] = dlf[r];
                rm.static_threshold[r] = (uint)st[r];
            }
            Ctrl(codec, VP8E_SET_ROI_MAP, (nint)(&rm), name);
        }
    }

    private static void Check(int res, vpx_codec_ctx_t* codec, string name, string what)
    {
        if (res != 0)
        {
            string detail = Tab.ToStr(vpx_codec_error_detail(codec)) ?? Tab.ToStr(vpx_codec_error(codec));
            throw new InvalidOperationException(string.Format("{0}: {1} failed ({2}): {3}", name, what, res, detail));
        }
    }

    private static void Ctrl(vpx_codec_ctx_t* codec, int id, nint value, string name) =>
        Check((int)vpx_codec_control_(codec, id, value), codec, name, "control " + id);

    /// <summary>Encodes one script line; returns the output packets in order.</summary>
    internal static List<EncodedPacket> Run(string line, out string name)
    {
        Params p = Parse(line, out name);
        var packets = new List<EncodedPacket>();
        vpx_codec_ctx_t codec = default;
        uint deadline = p.Dl == 0 ? (uint)VPX_DL_REALTIME : (uint)VPX_DL_GOOD_QUALITY;
        vpx_codec_enc_cfg_t cfg = default;
        vpx_image_t img = default;
        bool inited = false, imgAlloced = false;
        try
        {
            Check((int)vpx_codec_enc_config_default(vp8_cx_iface.vpx_codec_vp8_cx(), &cfg, 0), null, name, "config default");
            int cw = p.W, ch = p.H;
            ApplyCfg(p, &cfg, cw, ch);
            Check((int)vpx_codec_enc_init_ver(&codec, vp8_cx_iface.vpx_codec_vp8_cx(), &cfg, 0, VPX_ENCODER_ABI_VERSION), &codec, name, "init");
            inited = true;
            Ctrl(&codec, VP8E_SET_CPUUSED, p.Cpu, name);
            Ctrl(&codec, VP8E_SET_TOKEN_PARTITIONS, p.Parts, name);
            if (p.Sharp >= 0) { Ctrl(&codec, VP8E_SET_SHARPNESS, p.Sharp, name); }
            if (p.Sthresh >= 0) { Ctrl(&codec, VP8E_SET_STATIC_THRESHOLD, p.Sthresh, name); }
            if (p.Aar != 0) { Ctrl(&codec, VP8E_SET_ENABLEAUTOALTREF, 1, name); }
            if (p.End == 2) { Ctrl(&codec, VP8E_SET_CQ_LEVEL, p.Cq, name); }
            if (p.Tune != 0) { Ctrl(&codec, VP8E_SET_TUNING, p.Tune, name); }
            if (p.Gfboost >= 0) { Ctrl(&codec, VP8E_SET_GF_CBR_BOOST_PCT, p.Gfboost, name); }
            if (p.Maxintra >= 0) { Ctrl(&codec, VP8E_SET_MAX_INTRA_BITRATE_PCT, p.Maxintra, name); }
            if (p.Screen != 0) { Ctrl(&codec, VP8E_SET_SCREEN_CONTENT_MODE, p.Screen, name); }

            if (vpx_img_alloc(&img, VPX_IMG_FMT_I420, (uint)cw, (uint)ch, 16) == null)
            {
                throw new InvalidOperationException(name + ": vpx_img_alloc failed");
            }
            imgAlloced = true;

            for (int i = 0; i <= p.Frames; ++i)
            {
                int flags = 0;
                if (i < p.Frames)
                {
                    foreach (Event ev in p.Events)
                    {
                        if (ev.Frame != i)
                        {
                            continue;
                        }
                        if (ev.Kind == 0)
                        {
                            flags |= VPX_EFLAG_FORCE_KF;
                        }
                        if (ev.Kind == 3)
                        {
                            flags |= ev.A;
                        }
                        if (ev.Kind == 4 || ev.Kind == 5)
                        {
                            SetMap(&codec, ev.Kind == 5, cw, ch, name);
                        }
                        if (ev.Kind == 6)
                        {
                            vpx_scaling_mode_t sm = new vpx_scaling_mode_t { h_scaling_mode = ev.A, v_scaling_mode = ev.B };
                            Ctrl(&codec, VP8E_SET_SCALEMODE, (nint)(&sm), name);
                        }
                        if (ev.Kind == 1)
                        {
                            cfg.rc_target_bitrate = (uint)ev.A;
                            Check((int)vpx_codec_enc_config_set(&codec, &cfg), &codec, name, "config set");
                        }
                        if (ev.Kind == 2)
                        {
                            cw = ev.A;
                            ch = ev.B;
                            cfg.g_w = (uint)cw;
                            cfg.g_h = (uint)ch;
                            Check((int)vpx_codec_enc_config_set(&codec, &cfg), &codec, name, "size change");
                            vpx_img_free(&img);
                            imgAlloced = false;
                            if (vpx_img_alloc(&img, VPX_IMG_FMT_I420, (uint)cw, (uint)ch, 16) == null)
                            {
                                throw new InvalidOperationException(name + ": vpx_img_alloc failed");
                            }
                            imgAlloced = true;
                        }
                    }
                    if (p.Ts > 1)
                    {
                        int tid = (int)cfg.ts_layer_id[i % (int)cfg.ts_periodicity];
                        Ctrl(&codec, VP8E_SET_TEMPORAL_LAYER_ID, tid, name);
                        flags |= LayerFlags(p.Ts, tid);
                    }
                    Content.Frame(p.Kind, p.Seed, i, cw, ch, (int)img.x_chroma_shift, (int)img.y_chroma_shift,
                        img.planes[0], img.stride[0], img.planes[1], img.stride[1], img.planes[2], img.stride[2]);
                }
                Check((int)vpx_codec_encode(&codec, i < p.Frames ? &img : null, i, 1, flags, deadline), &codec, name, "encode at " + i);
                for (; ; )
                {
                    bool got = false;
                    void* iter = null;
                    vpx_codec_cx_pkt_t* pkt;
                    while ((pkt = vpx_codec_get_cx_data(&codec, &iter)) != null)
                    {
                        got = true;
                        if (pkt->kind == VPX_CODEC_CX_FRAME_PKT)
                        {
                            packets.Add(new EncodedPacket
                            {
                                Index = packets.Count,
                                Frame = i,
                                Pts = pkt->data.frame.pts,
                                Flags = pkt->data.frame.flags,
                                Data = new ReadOnlySpan<byte>(pkt->data.frame.buf, (int)pkt->data.frame.sz).ToArray(),
                            });
                        }
                    }
                    // Flushing: keep calling encode(NULL) until no more packets come out.
                    if (i < p.Frames || !got)
                    {
                        break;
                    }
                    Check((int)vpx_codec_encode(&codec, null, i, 1, 0, deadline), &codec, name, "flush");
                }
            }
        }
        finally
        {
            if (imgAlloced)
            {
                vpx_img_free(&img);
            }
            if (inited)
            {
                vpx_codec_destroy(&codec);
            }
        }
        return packets;
    }
}
