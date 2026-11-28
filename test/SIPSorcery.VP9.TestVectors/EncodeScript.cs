//-----------------------------------------------------------------------------
// Filename: EncodeScript.cs
//
// Description: Runs one encoder script line (refharness/scripts/encode.txt)
// through the ported vpx encoder API, exactly as the reference harness's
// encode_run (refharness/src/encode_run.c) drives the C encoder: the same
// config, controls, per-frame events, layer flags and synthetic content
// (Content.cs), so the output packets can be compared byte for byte with
// reference/encode.tsv. Only the realtime one-pass configurations exist in
// the port (the reference build is CONFIG_REALTIME_ONLY).
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using static SIPSorcery.VP9.vp8;
using static SIPSorcery.VP9.vp8cx;
using static SIPSorcery.VP9.vpx_codec;
using static SIPSorcery.VP9.vpx_encoder;
using static SIPSorcery.VP9.vpx_image_c;

namespace SIPSorcery.VP9.TestVectors;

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
        public int Kind;   // 0 kf, 1 kbps, 2 size, 3 flags, 4 sync
        public int Frame;
        public int A;
        public int B;
    }

    private sealed class Params
    {
        public int W = 176, H = 144, Frames = 10, Kind, Fps = 30, Fmt = 420;
        public uint Seed = 1;
        public int Mode, Pass = 1, Cpu = 7, End, Kbps = 300, Minq = 2, Maxq = 56, Cq = 30, Lag, Aar;
        public int ArnrMax = -1, ArnrStr = -1, Kfmax = 3000, Kfmin, Kfauto = 1, Tcols, Trows, Er;
        public int Fpd = -1, Lossless, Aq = 3, Sharp = -1, Sthresh = -1, Drop, Resize, Rup, Rdown;
        public int Under = 50, Over = 50, Buf = 1000, Bufinit = 500, Bufopt = 600, Tune;
        public int Gfboost = -1, Maxintra = -1, Threads = 1, Rowmt, Noise, Postdrop, Lf, Ts = 1, Ss = 1;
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
                case "sync":
                    e.Kind = 4;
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
                case "fmt": p.Fmt = iv; break;
                case "pass": p.Pass = iv; break;
                case "cpu": p.Cpu = iv; break;
                case "kbps": p.Kbps = iv; break;
                case "minq": p.Minq = iv; break;
                case "maxq": p.Maxq = iv; break;
                case "cq": p.Cq = iv; break;
                case "lag": p.Lag = iv; break;
                case "aar": p.Aar = iv; break;
                case "arnr_max": p.ArnrMax = iv; break;
                case "arnr_str": p.ArnrStr = iv; break;
                case "kfmax": p.Kfmax = iv; break;
                case "kfmin": p.Kfmin = iv; break;
                case "kfauto": p.Kfauto = iv; break;
                case "tcols": p.Tcols = iv; break;
                case "trows": p.Trows = iv; break;
                case "er": p.Er = iv; break;
                case "fpd": p.Fpd = iv; break;
                case "lossless": p.Lossless = iv; break;
                case "aq": p.Aq = iv; break;
                case "sharp": p.Sharp = iv; break;
                case "sthresh": p.Sthresh = iv; break;
                case "drop": p.Drop = iv; break;
                case "resize": p.Resize = iv; break;
                case "rup": p.Rup = iv; break;
                case "rdown": p.Rdown = iv; break;
                case "under": p.Under = iv; break;
                case "over": p.Over = iv; break;
                case "buf": p.Buf = iv; break;
                case "bufinit": p.Bufinit = iv; break;
                case "bufopt": p.Bufopt = iv; break;
                case "tune": p.Tune = iv; break;
                case "gfboost": p.Gfboost = iv; break;
                case "maxintra": p.Maxintra = iv; break;
                case "threads": p.Threads = iv; break;
                case "rowmt": p.Rowmt = iv; break;
                case "noise": p.Noise = iv; break;
                case "postdrop": p.Postdrop = iv; break;
                case "lf": p.Lf = iv; break;
                case "ts": p.Ts = iv; break;
                case "ss": p.Ss = iv; break;
                case "seed": p.Seed = uint.Parse(v, CultureInfo.InvariantCulture); break;
                case "mode": p.Mode = v == "rt" ? 0 : (v == "good" ? 1 : 2); break;
                case "end": p.End = v == "cbr" ? 0 : v == "vbr" ? 1 : v == "cq" ? 2 : 3; break;
                case "ev": ParseEvents(p, v); break;
                default: throw new FormatException(name + ": bad key " + k);
            }
        }
        return p;
    }

    private static int ImgFmt(int fmt) => fmt switch
    {
        422 => VPX_IMG_FMT_I422,
        440 => VPX_IMG_FMT_I440,
        444 => VPX_IMG_FMT_I444,
        _ => VPX_IMG_FMT_I420,
    };

    private static void ApplyCfg(Params p, vpx_codec_enc_cfg_t* cfg, int w, int h)
    {
        cfg->g_w = (uint)w;
        cfg->g_h = (uint)h;
        cfg->g_profile = p.Fmt == 420 ? 0u : 1u;
        cfg->g_timebase.num = 1;
        cfg->g_timebase.den = p.Fps;
        cfg->g_threads = (uint)p.Threads;
        cfg->g_lag_in_frames = (uint)p.Lag;
        cfg->g_error_resilient = p.Er != 0 ? VPX_ERROR_RESILIENT_DEFAULT : 0;
        cfg->rc_end_usage = p.End == 0 ? VPX_CBR : p.End == 1 ? VPX_VBR : p.End == 2 ? VPX_CQ : VPX_Q;
        cfg->rc_target_bitrate = (uint)p.Kbps;
        cfg->rc_min_quantizer = (uint)p.Minq;
        cfg->rc_max_quantizer = (uint)p.Maxq;
        cfg->rc_dropframe_thresh = (uint)p.Drop;
        cfg->rc_resize_allowed = (uint)p.Resize;
        if (p.Rup != 0)
        {
            cfg->rc_resize_up_thresh = (uint)p.Rup;
        }
        if (p.Rdown != 0)
        {
            cfg->rc_resize_down_thresh = (uint)p.Rdown;
        }
        cfg->rc_undershoot_pct = (uint)p.Under;
        cfg->rc_overshoot_pct = (uint)p.Over;
        cfg->rc_buf_sz = (uint)p.Buf;
        cfg->rc_buf_initial_sz = (uint)p.Bufinit;
        cfg->rc_buf_optimal_sz = (uint)p.Bufopt;
        cfg->kf_mode = p.Kfauto != 0 ? VPX_KF_AUTO : VPX_KF_DISABLED;
        cfg->kf_min_dist = (uint)p.Kfmin;
        cfg->kf_max_dist = (uint)p.Kfmax;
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
        if (p.Pass != 1 || p.Mode != 0)
        {
            throw new NotSupportedException(name + ": only one-pass realtime encodes are ported");
        }
        var packets = new List<EncodedPacket>();
        vpx_codec_ctx_t codec = default;
        vpx_codec_enc_cfg_t cfg = default;
        vpx_image_t img = default;
        bool inited = false, imgAlloced = false;
        try
        {
            Check((int)vpx_codec_enc_config_default(vp9_cx_iface.vpx_codec_vp9_cx(), &cfg, 0), null, name, "config default");
            int cw = p.W, ch = p.H;
            ApplyCfg(p, &cfg, cw, ch);
            cfg.g_pass = VPX_RC_ONE_PASS;
            if (p.Ts > 1 || p.Ss > 1)
            {
                cfg.ts_number_layers = (uint)p.Ts;
                cfg.ss_number_layers = (uint)p.Ss;
                cfg.ts_periodicity = p.Ts == 1 ? 1u : (p.Ts == 2 ? 2u : 4u);
                for (int t = 0; t < p.Ts; ++t)
                {
                    cfg.ts_rate_decimator[t] = 1u << (p.Ts - 1 - t);
                    cfg.ts_target_bitrate[t] = (uint)(p.Kbps * (t + 1) / p.Ts);
                }
                for (int l = 0; l < p.Ss; ++l)
                {
                    int share = p.Ss == 1 ? 1 : (p.Ss == 2 ? (l == 0 ? 1 : 3) : (1 << l));
                    int total = p.Ss == 1 ? 1 : (p.Ss == 2 ? 4 : 7);
                    for (int t = 0; t < p.Ts; ++t)
                    {
                        cfg.layer_target_bitrate[l * p.Ts + t] = (uint)(p.Kbps * share / total * (t + 1) / p.Ts);
                    }
                }
                if (p.Ts == 2)
                {
                    cfg.ts_layer_id[0] = 0;
                    cfg.ts_layer_id[1] = 1;
                }
                else if (p.Ts == 3)
                {
                    cfg.ts_layer_id[0] = 0;
                    cfg.ts_layer_id[1] = 2;
                    cfg.ts_layer_id[2] = 1;
                    cfg.ts_layer_id[3] = 2;
                }
                if (p.Ss > 1)
                {
                    cfg.temporal_layering_mode = p.Ts == 1 ? 0 : (p.Ts == 2 ? 2 : 3);
                }
                else
                {
                    // Temporal layers only: the frame flags below set the pattern, as in
                    // vpx_temporal_svc_encoder, so bypass (NOLAYERING with layers fails
                    // vp9_svc_assert_constraints_pattern in a debug build).
                    cfg.temporal_layering_mode = 1;
                }
            }
            Check((int)vpx_codec_enc_init_ver(&codec, vp9_cx_iface.vpx_codec_vp9_cx(), &cfg, 0, VPX_ENCODER_ABI_VERSION), &codec, name, "init");
            inited = true;
            Ctrl(&codec, VP8E_SET_CPUUSED, p.Cpu, name);
            Ctrl(&codec, VP9E_SET_AQ_MODE, p.Aq, name);
            Ctrl(&codec, VP9E_SET_TILE_COLUMNS, p.Tcols, name);
            Ctrl(&codec, VP9E_SET_TILE_ROWS, p.Trows, name);
            if (p.Fpd >= 0)
            {
                Ctrl(&codec, VP9E_SET_FRAME_PARALLEL_DECODING, p.Fpd, name);
            }
            if (p.Lossless != 0)
            {
                Ctrl(&codec, VP9E_SET_LOSSLESS, 1, name);
            }
            if (p.Sharp >= 0)
            {
                Ctrl(&codec, VP8E_SET_SHARPNESS, p.Sharp, name);
            }
            if (p.Sthresh >= 0)
            {
                Ctrl(&codec, VP8E_SET_STATIC_THRESHOLD, p.Sthresh, name);
            }
            if (p.End == 2 || p.End == 3)
            {
                Ctrl(&codec, VP8E_SET_CQ_LEVEL, p.Cq, name);
            }
            if (p.Tune != 0)
            {
                Ctrl(&codec, VP9E_SET_TUNE_CONTENT, p.Tune, name);
            }
            if (p.Gfboost >= 0)
            {
                Ctrl(&codec, VP9E_SET_GF_CBR_BOOST_PCT, p.Gfboost, name);
            }
            if (p.Maxintra >= 0)
            {
                Ctrl(&codec, VP8E_SET_MAX_INTRA_BITRATE_PCT, p.Maxintra, name);
            }
            if (p.Rowmt != 0)
            {
                Ctrl(&codec, VP9E_SET_ROW_MT, 1, name);
            }
            if (p.Postdrop != 0)
            {
                Ctrl(&codec, VP9E_SET_POSTENCODE_DROP, 1, name);
            }
            if (p.Lf != 0)
            {
                Ctrl(&codec, VP9E_SET_DISABLE_LOOPFILTER, p.Lf, name);
            }
            if (p.Ts > 1 || p.Ss > 1)
            {
                vpx_svc_extra_cfg_t svc = default;
                for (int l = 0; l < p.Ss * p.Ts; ++l)
                {
                    svc.max_quantizers[l] = p.Maxq;
                    svc.min_quantizers[l] = p.Minq;
                }
                for (int l = 0; l < p.Ss; ++l)
                {
                    svc.scaling_factor_num[l] = 1;
                    svc.scaling_factor_den[l] = 1 << (p.Ss - 1 - l);
                }
                Ctrl(&codec, VP9E_SET_SVC, 1, name);
                Ctrl(&codec, VP9E_SET_SVC_PARAMETERS, (nint)(&svc), name);
            }

            if (vpx_img_alloc(&img, ImgFmt(p.Fmt), (uint)cw, (uint)ch, 16) == null)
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
                        if (ev.Kind == 4)
                        {
                            vpx_svc_spatial_layer_sync_t sync = default;
                            sync.base_layer_intra_only = 1;
                            for (int l = 1; l < p.Ss; ++l)
                            {
                                sync.spatial_layer_sync[l] = 1;
                            }
                            Ctrl(&codec, VP9E_SET_SVC_SPATIAL_LAYER_SYNC, (nint)(&sync), name);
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
                            if (vpx_img_alloc(&img, ImgFmt(p.Fmt), (uint)cw, (uint)ch, 16) == null)
                            {
                                throw new InvalidOperationException(name + ": vpx_img_alloc failed");
                            }
                            imgAlloced = true;
                        }
                    }
                    if (p.Ts > 1 || p.Ss > 1)
                    {
                        vpx_svc_layer_id_t lid = default;
                        lid.temporal_layer_id = (int)cfg.ts_layer_id[i % (int)cfg.ts_periodicity];
                        lid.spatial_layer_id = 0;
                        Ctrl(&codec, VP9E_SET_SVC_LAYER_ID, (nint)(&lid), name);
                    }
                    if (p.Ts > 1 && p.Ss == 1)
                    {
                        int tid = (int)cfg.ts_layer_id[i % (int)cfg.ts_periodicity];
                        if (tid == 0)
                        {
                            flags |= VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF;
                        }
                        else if (tid == 1 && p.Ts == 3)
                        {
                            flags |= VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_ARF;
                        }
                        else if (tid == 1)
                        {
                            flags |= VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF;
                        }
                        else
                        {
                            flags |= VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF;
                        }
                    }
                    Content.Frame(p.Kind, p.Seed, i, cw, ch, (int)img.x_chroma_shift, (int)img.y_chroma_shift,
                        img.planes[0], img.stride[0], img.planes[1], img.stride[1], img.planes[2], img.stride[2]);
                }
                Check((int)vpx_codec_encode(&codec, i < p.Frames ? &img : null, i, 1, flags, VPX_DL_REALTIME), &codec, name, "encode at " + i);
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
                    Check((int)vpx_codec_encode(&codec, null, i, 1, 0, VPX_DL_REALTIME), &codec, name, "flush");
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
