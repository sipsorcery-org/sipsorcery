/* See encode_run.h. */
#include "encode_run.h"

#include <stdlib.h>
#include <string.h>

#include "content.h"
#include "vpx/vp8cx.h"
#include "vpx/vpx_encoder.h"

#define MAX_EVENTS 64

typedef struct {
  int kind;  /* 0 kf, 1 kbps, 2 size, 3 flags */
  int frame;
  int a, b;
} enc_event;

typedef struct {
  int w, h, frames, kind, fps, fmt;
  uint32_t seed;
  int mode, pass, cpu, end, kbps, minq, maxq, cq, lag, aar, arnr_max, arnr_str;
  int kfmax, kfmin, kfauto, tcols, trows, er, fpd, lossless, aq, sharp, sthresh, drop;
  int resize, rup, rdown, under, over, buf, bufinit, bufopt, tune, gfboost, maxintra;
  int threads, rowmt, noise, postdrop, lf, ts, ss, aar_set;
  int nev;
  enc_event ev[MAX_EVENTS];
} enc_params;

static void defaults(enc_params *p) {
  memset(p, 0, sizeof(*p));
  p->w = 176;
  p->h = 144;
  p->frames = 10;
  p->fps = 30;
  p->fmt = 420;
  p->seed = 1;
  p->mode = 0; /* rt */
  p->pass = 1;
  p->cpu = 7;
  p->end = 0; /* cbr */
  p->kbps = 300;
  p->minq = 2;
  p->maxq = 56;
  p->cq = 30;
  p->lag = 0;
  p->aar = 0;
  p->arnr_max = -1;
  p->arnr_str = -1;
  p->kfmax = 3000;
  p->kfmin = 0;
  p->kfauto = 1;
  p->aq = 3;
  p->drop = 0;
  p->under = 50;
  p->over = 50;
  p->buf = 1000;
  p->bufinit = 500;
  p->bufopt = 600;
  p->gfboost = -1;
  p->maxintra = -1;
  p->threads = 1;
  p->sthresh = -1;
  p->sharp = -1;
  p->ts = 1;
  p->ss = 1;
  p->fpd = -1;
}

static int parse_events(enc_params *p, const char *v) {
  const char *s = v;
  while (*s) {
    enc_event *e;
    char tag[16];
    int n = 0, frame = 0, a = 0, b = 0;
    const char *comma = strchr(s, ',');
    size_t len = comma ? (size_t)(comma - s) : strlen(s);
    char tok[64];
    if (len >= sizeof(tok) || p->nev >= MAX_EVENTS) return -1;
    memcpy(tok, s, len);
    tok[len] = 0;
    e = &p->ev[p->nev];
    if (sscanf(tok, "%15[^@]@%d%n", tag, &frame, &n) < 2) return -1;
    e->frame = frame;
    if (!strcmp(tag, "kf")) {
      e->kind = 0;
    } else if (!strcmp(tag, "kbps")) {
      e->kind = 1;
      if (sscanf(tok + n, "=%d", &a) != 1) return -1;
      e->a = a;
    } else if (!strcmp(tag, "size")) {
      e->kind = 2;
      if (sscanf(tok + n, "=%dx%d", &a, &b) != 2) return -1;
      e->a = a;
      e->b = b;
    } else if (!strcmp(tag, "sync")) {
      e->kind = 4;
    } else if (!strcmp(tag, "flags")) {
      e->kind = 3;
      if (sscanf(tok + n, "=%x", (unsigned *)&a) != 1) return -1;
      e->a = a;
    } else {
      return -1;
    }
    p->nev++;
    s += len;
    if (*s == ',') s++;
  }
  return 0;
}

static int set_key(enc_params *p, const char *k, const char *v) {
  int iv = atoi(v);
#define K(name, field) \
  if (!strcmp(k, name)) { \
    p->field = iv;        \
    return 0;             \
  }
  K("w", w) K("h", h) K("frames", frames) K("kind", kind) K("fps", fps) K("fmt", fmt)
  K("pass", pass) K("cpu", cpu) K("kbps", kbps) K("minq", minq) K("maxq", maxq) K("cq", cq)
  K("lag", lag) K("aar", aar) K("arnr_max", arnr_max) K("arnr_str", arnr_str) K("kfmax", kfmax)
  K("kfmin", kfmin) K("kfauto", kfauto) K("tcols", tcols) K("trows", trows) K("er", er)
  K("fpd", fpd) K("lossless", lossless) K("aq", aq) K("sharp", sharp) K("sthresh", sthresh)
  K("drop", drop) K("resize", resize) K("rup", rup) K("rdown", rdown) K("under", under)
  K("over", over) K("buf", buf) K("bufinit", bufinit) K("bufopt", bufopt) K("tune", tune)
  K("gfboost", gfboost) K("maxintra", maxintra) K("threads", threads) K("rowmt", rowmt)
  K("noise", noise) K("postdrop", postdrop) K("lf", lf) K("ts", ts) K("ss", ss)
#undef K
  if (!strcmp(k, "seed")) {
    p->seed = (uint32_t)strtoul(v, NULL, 10);
    return 0;
  }
  if (!strcmp(k, "mode")) {
    p->mode = !strcmp(v, "rt") ? 0 : (!strcmp(v, "good") ? 1 : 2);
    return 0;
  }
  if (!strcmp(k, "end")) {
    p->end = !strcmp(v, "cbr") ? 0 : !strcmp(v, "vbr") ? 1 : !strcmp(v, "cq") ? 2 : 3;
    return 0;
  }
  if (!strcmp(k, "ev")) return parse_events(p, v);
  return -1;
}

static int parse_line(const char *line, enc_params *p, char *name, size_t cap) {
  char buf[2048];
  char *tok, *ctx = NULL;
  defaults(p);
  if (strlen(line) >= sizeof(buf)) return -1;
  strcpy(buf, line);
  tok = strtok_s(buf, " \t\r\n", &ctx);
  if (!tok) return -1;
  if (strlen(tok) >= cap) return -1;
  strcpy(name, tok);
  while ((tok = strtok_s(NULL, " \t\r\n", &ctx)) != NULL) {
    char *eq = strchr(tok, '=');
    if (!eq) return -1;
    *eq = 0;
    if (set_key(p, tok, eq + 1)) {
      fprintf(stderr, "%s: bad key %s\n", name, tok);
      return -1;
    }
  }
  return 0;
}

static vpx_img_fmt_t img_fmt(int fmt) {
  switch (fmt) {
    case 422: return VPX_IMG_FMT_I422;
    case 440: return VPX_IMG_FMT_I440;
    case 444: return VPX_IMG_FMT_I444;
    default: return VPX_IMG_FMT_I420;
  }
}

#define CTRL(id, val)                                                \
  do {                                                               \
    if (vpx_codec_control(&codec, id, val)) {                        \
      fprintf(stderr, "%s: control " #id " failed: %s\n", name,     \
              vpx_codec_error_detail(&codec) ? vpx_codec_error_detail(&codec) : ""); \
      goto fail;                                                     \
    }                                                                \
  } while (0)

static void apply_cfg(const enc_params *p, vpx_codec_enc_cfg_t *cfg, int w, int h) {
  cfg->g_w = (unsigned)w;
  cfg->g_h = (unsigned)h;
  cfg->g_profile = p->fmt == 420 ? 0 : 1;
  cfg->g_timebase.num = 1;
  cfg->g_timebase.den = p->fps;
  cfg->g_threads = (unsigned)p->threads;
  cfg->g_lag_in_frames = (unsigned)p->lag;
  cfg->g_error_resilient = p->er ? VPX_ERROR_RESILIENT_DEFAULT : 0;
  cfg->rc_end_usage = p->end == 0 ? VPX_CBR : p->end == 1 ? VPX_VBR : p->end == 2 ? VPX_CQ : VPX_Q;
  cfg->rc_target_bitrate = (unsigned)p->kbps;
  cfg->rc_min_quantizer = (unsigned)p->minq;
  cfg->rc_max_quantizer = (unsigned)p->maxq;
  cfg->rc_dropframe_thresh = (unsigned)p->drop;
  cfg->rc_resize_allowed = (unsigned)p->resize;
  if (p->rup) cfg->rc_resize_up_thresh = (unsigned)p->rup;
  if (p->rdown) cfg->rc_resize_down_thresh = (unsigned)p->rdown;
  cfg->rc_undershoot_pct = (unsigned)p->under;
  cfg->rc_overshoot_pct = (unsigned)p->over;
  cfg->rc_buf_sz = (unsigned)p->buf;
  cfg->rc_buf_initial_sz = (unsigned)p->bufinit;
  cfg->rc_buf_optimal_sz = (unsigned)p->bufopt;
  cfg->kf_mode = p->kfauto ? VPX_KF_AUTO : VPX_KF_DISABLED;
  cfg->kf_min_dist = (unsigned)p->kfmin;
  cfg->kf_max_dist = (unsigned)p->kfmax;
}

int encode_run(const char *line, encode_sink *sink, char *name, size_t name_cap) {
  enc_params p;
  vpx_codec_ctx_t codec;
  vpx_codec_enc_cfg_t cfg;
  vpx_image_t img;
  int inited = 0, img_alloced = 0;
  int pass, npasses, i;
  vpx_fixed_buf_t stats = { NULL, 0 };
  size_t stats_cap = 0;
  int cw, ch;
  int rc = -1;

  if (parse_line(line, &p, name, name_cap)) {
    fprintf(stderr, "bad script line: %s\n", line);
    return -1;
  }
  npasses = p.pass == 2 ? 2 : 1;
  sink->w = p.w;
  sink->h = p.h;
  sink->fps = p.fps;

  for (pass = 0; pass < npasses; ++pass) {
    const int last = pass == npasses - 1;
    if (vpx_codec_enc_config_default(vpx_codec_vp9_cx(), &cfg, 0)) goto fail;
    cw = p.w;
    ch = p.h;
    apply_cfg(&p, &cfg, cw, ch);
    cfg.g_pass = npasses == 1 ? VPX_RC_ONE_PASS : (pass == 0 ? VPX_RC_FIRST_PASS : VPX_RC_LAST_PASS);
    if (cfg.g_pass == VPX_RC_LAST_PASS) cfg.rc_twopass_stats_in = stats;
    if (p.ts > 1 || p.ss > 1) {
      int l, t;
      cfg.ts_number_layers = (unsigned)p.ts;
      cfg.ss_number_layers = (unsigned)p.ss;
      cfg.ts_periodicity = p.ts == 1 ? 1 : (p.ts == 2 ? 2 : 4);
      for (t = 0; t < p.ts; ++t) {
        cfg.ts_rate_decimator[t] = 1u << (p.ts - 1 - t);
        cfg.ts_target_bitrate[t] = (unsigned)(p.kbps * (t + 1) / p.ts);
      }
      /* Spatial layers share the bitrate 1:2:4 (or 1:3 for two); temporal
       * layers within a spatial layer are cumulative. */
      for (l = 0; l < p.ss; ++l) {
        const int share = p.ss == 1 ? 1 : (p.ss == 2 ? (l == 0 ? 1 : 3) : (1 << l));
        const int total = p.ss == 1 ? 1 : (p.ss == 2 ? 4 : 7);
        for (t = 0; t < p.ts; ++t)
          cfg.layer_target_bitrate[l * p.ts + t] =
              (unsigned)(p.kbps * share / total * (t + 1) / p.ts);
      }
      if (p.ts == 2) {
        cfg.ts_layer_id[0] = 0;
        cfg.ts_layer_id[1] = 1;
      } else if (p.ts == 3) {
        cfg.ts_layer_id[0] = 0;
        cfg.ts_layer_id[1] = 2;
        cfg.ts_layer_id[2] = 1;
        cfg.ts_layer_id[3] = 2;
      }
      if (p.ss > 1)
        cfg.temporal_layering_mode = p.ts == 1 ? 0 : (p.ts == 2 ? 2 : 3);
      else
        /* Temporal layers only: the frame flags below set the pattern, as in
         * vpx_temporal_svc_encoder, so bypass (NOLAYERING with layers fails
         * vp9_svc_assert_constraints_pattern in a debug build). */
        cfg.temporal_layering_mode = 1;
    }
    if (vpx_codec_enc_init(&codec, vpx_codec_vp9_cx(), &cfg, 0)) {
      fprintf(stderr, "%s: init failed: %s\n", name, vpx_codec_error_detail(&codec) ? vpx_codec_error_detail(&codec) : vpx_codec_error(&codec));
      goto fail;
    }
    inited = 1;
    CTRL(VP8E_SET_CPUUSED, p.cpu);
    CTRL(VP9E_SET_AQ_MODE, p.aq);
    CTRL(VP9E_SET_TILE_COLUMNS, p.tcols);
    CTRL(VP9E_SET_TILE_ROWS, p.trows);
    if (p.fpd >= 0) CTRL(VP9E_SET_FRAME_PARALLEL_DECODING, p.fpd);
    if (p.lossless) CTRL(VP9E_SET_LOSSLESS, 1);
    if (p.sharp >= 0) CTRL(VP8E_SET_SHARPNESS, p.sharp);
    if (p.sthresh >= 0) CTRL(VP8E_SET_STATIC_THRESHOLD, p.sthresh);
    if (p.mode != 0) {
      CTRL(VP8E_SET_ENABLEAUTOALTREF, p.aar);
      if (p.arnr_max >= 0) CTRL(VP8E_SET_ARNR_MAXFRAMES, p.arnr_max);
      if (p.arnr_str >= 0) CTRL(VP8E_SET_ARNR_STRENGTH, p.arnr_str);
    }
    if (p.end == 2 || p.end == 3) CTRL(VP8E_SET_CQ_LEVEL, p.cq);
    if (p.tune) CTRL(VP9E_SET_TUNE_CONTENT, p.tune);
    if (p.gfboost >= 0) CTRL(VP9E_SET_GF_CBR_BOOST_PCT, p.gfboost);
    if (p.maxintra >= 0) CTRL(VP8E_SET_MAX_INTRA_BITRATE_PCT, p.maxintra);
    if (p.rowmt) CTRL(VP9E_SET_ROW_MT, 1);
    if (p.postdrop) CTRL(VP9E_SET_POSTENCODE_DROP, 1);
    if (p.lf) CTRL(VP9E_SET_DISABLE_LOOPFILTER, p.lf);
    if (p.ts > 1 || p.ss > 1) {
      vpx_svc_extra_cfg_t svc;
      int l;
      memset(&svc, 0, sizeof(svc));
      for (l = 0; l < p.ss * p.ts; ++l) {
        svc.max_quantizers[l] = p.maxq;
        svc.min_quantizers[l] = p.minq;
      }
      for (l = 0; l < p.ss; ++l) {
        svc.scaling_factor_num[l] = 1;
        svc.scaling_factor_den[l] = 1 << (p.ss - 1 - l);
      }
      CTRL(VP9E_SET_SVC, 1);
      CTRL(VP9E_SET_SVC_PARAMETERS, &svc);
    }

    if (!vpx_img_alloc(&img, img_fmt(p.fmt), (unsigned)cw, (unsigned)ch, 16)) goto fail;
    img_alloced = 1;

    for (i = 0; i <= p.frames; ++i) {
      const vpx_codec_cx_pkt_t *pkt;
      vpx_codec_iter_t iter = NULL;
      vpx_enc_frame_flags_t flags = 0;
      int e;
      if (i < p.frames) {
        for (e = 0; e < p.nev; ++e) {
          const enc_event *ev = &p.ev[e];
          if (ev->frame != i) continue;
          if (ev->kind == 0) flags |= VPX_EFLAG_FORCE_KF;
          if (ev->kind == 3) flags |= (vpx_enc_frame_flags_t)(unsigned)ev->a;
          if (ev->kind == 4) {
            vpx_svc_spatial_layer_sync_t sync;
            int l;
            memset(&sync, 0, sizeof(sync));
            sync.base_layer_intra_only = 1;
            for (l = 1; l < p.ss; ++l) sync.spatial_layer_sync[l] = 1;
            CTRL(VP9E_SET_SVC_SPATIAL_LAYER_SYNC, &sync);
          }
          if (ev->kind == 1) {
            cfg.rc_target_bitrate = (unsigned)ev->a;
            if (vpx_codec_enc_config_set(&codec, &cfg)) goto fail;
          }
          if (ev->kind == 2) {
            cw = ev->a;
            ch = ev->b;
            cfg.g_w = (unsigned)cw;
            cfg.g_h = (unsigned)ch;
            if (vpx_codec_enc_config_set(&codec, &cfg)) {
              fprintf(stderr, "%s: size change failed: %s\n", name, vpx_codec_error_detail(&codec) ? vpx_codec_error_detail(&codec) : "");
              goto fail;
            }
            vpx_img_free(&img);
            if (!vpx_img_alloc(&img, img_fmt(p.fmt), (unsigned)cw, (unsigned)ch, 16)) goto fail;
          }
        }
        if (p.ts > 1 || p.ss > 1) {
          vpx_svc_layer_id_t lid;
          int tid;
          memset(&lid, 0, sizeof(lid));
          tid = (int)cfg.ts_layer_id[i % cfg.ts_periodicity];
          lid.temporal_layer_id = tid;
          lid.spatial_layer_id = 0;
          CTRL(VP9E_SET_SVC_LAYER_ID, &lid);
        }
        if (p.ts > 1 && p.ss == 1) {
          const int tid = (int)cfg.ts_layer_id[i % cfg.ts_periodicity];
          /* The vpx_temporal_svc_encoder patterns: layer 0 refs and updates last,
           * higher layers reference last (and golden for layer 2) and do not
           * update last. */
          if (tid == 0) {
            flags |= VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_GF |
                     VP8_EFLAG_NO_UPD_ARF;
          } else if (tid == 1 && p.ts == 3) {
            flags |= VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST |
                     VP8_EFLAG_NO_UPD_ARF;
          } else if (tid == 1) {
            flags |= VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST |
                     VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF;
          } else {
            flags |= VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_GF |
                     VP8_EFLAG_NO_UPD_ARF;
          }
        }
        content_frame(p.kind, p.seed, i, cw, ch, img.x_chroma_shift, img.y_chroma_shift,
                      img.planes[0], img.stride[0], img.planes[1], img.stride[1], img.planes[2],
                      img.stride[2]);
      }
      if (vpx_codec_encode(&codec, i < p.frames ? &img : NULL, i, 1, flags,
                           p.mode == 0 ? VPX_DL_REALTIME : (p.mode == 1 ? VPX_DL_GOOD_QUALITY : VPX_DL_BEST_QUALITY))) {
        fprintf(stderr, "%s: encode failed at %d: %s\n", name, i, vpx_codec_error_detail(&codec) ? vpx_codec_error_detail(&codec) : vpx_codec_error(&codec));
        goto fail;
      }
      for (;;) {
        int got = 0;
        while ((pkt = vpx_codec_get_cx_data(&codec, &iter)) != NULL) {
          got = 1;
          if (pkt->kind == VPX_CODEC_CX_FRAME_PKT && last) {
            sink->on_packet(sink->user, pkt->data.frame.buf, pkt->data.frame.sz,
                            pkt->data.frame.pts, pkt->data.frame.flags, i);
          } else if (pkt->kind == VPX_CODEC_STATS_PKT && !last) {
            const size_t need = stats.sz + pkt->data.twopass_stats.sz;
            if (need > stats_cap) {
              stats_cap = need * 2;
              stats.buf = realloc(stats.buf, stats_cap);
            }
            memcpy((uint8_t *)stats.buf + stats.sz, pkt->data.twopass_stats.buf,
                   pkt->data.twopass_stats.sz);
            stats.sz = need;
          }
        }
        /* Flushing: keep calling encode(NULL) until no more packets come out. */
        if (i < p.frames || !got) break;
        if (vpx_codec_encode(&codec, NULL, i, 1, 0, p.mode == 0 ? VPX_DL_REALTIME : VPX_DL_GOOD_QUALITY)) goto fail;
        iter = NULL;
      }
    }
    vpx_img_free(&img);
    img_alloced = 0;
    vpx_codec_destroy(&codec);
    inited = 0;
  }
  rc = 0;
fail:
  if (img_alloced) vpx_img_free(&img);
  if (inited) vpx_codec_destroy(&codec);
  free(stats.buf);
  return rc;
}
