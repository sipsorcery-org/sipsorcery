/* See vp8_encode_run.h. */
#include "vp8_encode_run.h"

#include <stdlib.h>
#include <string.h>
#include <windows.h>

#include "content.h"
#include "vpx/vp8cx.h"
#include "vpx/vpx_encoder.h"

#define MAX_EVENTS 64

enum { EV_KF, EV_KBPS, EV_SIZE, EV_FLAGS, EV_MAP, EV_ROI, EV_SCALE };

typedef struct {
  int kind;
  int frame;
  int a, b;
} enc_event;

typedef struct {
  int w, h, frames, kind, fps;
  uint32_t seed;
  int cpu, end, kbps, minq, maxq, cq, kfmax, kfauto, er, sharp, sthresh, drop, resize;
  int under, over, buf, bufinit, bufopt, gfboost, maxintra, threads, parts, screen, tune, lag;
  int ts, dl, aar;
  int nev;
  enc_event ev[MAX_EVENTS];
} enc_params;

static void defaults(enc_params *p) {
  memset(p, 0, sizeof(*p));
  p->w = 176;
  p->h = 144;
  p->frames = 10;
  p->fps = 30;
  p->seed = 1;
  p->cpu = -6;
  p->end = 0; /* cbr */
  p->kbps = 300;
  p->minq = 2;
  p->maxq = 56;
  p->cq = 30;
  p->kfmax = 3000;
  p->kfauto = 1;
  p->under = 100;
  p->over = 15;
  p->buf = 1000;
  p->bufinit = 500;
  p->bufopt = 600;
  p->gfboost = -1;
  p->maxintra = -1;
  p->threads = 1;
  p->sthresh = -1;
  p->sharp = -1;
  p->ts = 1;
}

static int parse_events(enc_params *p, const char *v) {
  const char *s = v;
  while (*s) {
    enc_event *e;
    char tag[16];
    int n = 0, frame = 0;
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
      e->kind = EV_KF;
    } else if (!strcmp(tag, "kbps")) {
      e->kind = EV_KBPS;
      if (sscanf(tok + n, "=%d", &e->a) != 1) return -1;
    } else if (!strcmp(tag, "size")) {
      e->kind = EV_SIZE;
      if (sscanf(tok + n, "=%dx%d", &e->a, &e->b) != 2) return -1;
    } else if (!strcmp(tag, "flags")) {
      e->kind = EV_FLAGS;
      if (sscanf(tok + n, "=%x", (unsigned *)&e->a) != 1) return -1;
    } else if (!strcmp(tag, "map")) {
      e->kind = EV_MAP;
    } else if (!strcmp(tag, "roi")) {
      e->kind = EV_ROI;
    } else if (!strcmp(tag, "scale")) {
      e->kind = EV_SCALE;
      if (sscanf(tok + n, "=%1d%1d", &e->a, &e->b) != 2) return -1;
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
#define K(field) \
  if (!strcmp(k, #field)) { \
    p->field = iv;          \
    return 0;               \
  }
  K(w) K(h) K(frames) K(kind) K(fps) K(cpu) K(kbps) K(minq) K(maxq) K(cq) K(kfmax) K(kfauto)
  K(er) K(sharp) K(sthresh) K(drop) K(resize) K(under) K(over) K(buf) K(bufinit) K(bufopt)
  K(gfboost) K(maxintra) K(threads) K(parts) K(screen) K(tune) K(lag) K(ts) K(aar)
#undef K
  if (!strcmp(k, "seed")) {
    p->seed = (uint32_t)strtoul(v, NULL, 10);
    return 0;
  }
  if (!strcmp(k, "dl")) {
    p->dl = !strcmp(v, "rt") ? 0 : 1;
    return 0;
  }
  if (!strcmp(k, "end")) {
    p->end = !strcmp(v, "cbr") ? 0 : !strcmp(v, "vbr") ? 1 : 2;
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
  cfg->g_timebase.num = 1;
  cfg->g_timebase.den = p->fps;
  cfg->g_threads = (unsigned)p->threads;
  cfg->g_lag_in_frames = (unsigned)p->lag;
  cfg->g_error_resilient = (vpx_codec_er_flags_t)p->er;
  cfg->rc_end_usage = p->end == 0 ? VPX_CBR : p->end == 1 ? VPX_VBR : VPX_CQ;
  cfg->rc_target_bitrate = (unsigned)p->kbps;
  cfg->rc_min_quantizer = (unsigned)p->minq;
  cfg->rc_max_quantizer = (unsigned)p->maxq;
  cfg->rc_dropframe_thresh = (unsigned)p->drop;
  cfg->rc_resize_allowed = (unsigned)p->resize;
  cfg->rc_undershoot_pct = (unsigned)p->under;
  cfg->rc_overshoot_pct = (unsigned)p->over;
  cfg->rc_buf_sz = (unsigned)p->buf;
  cfg->rc_buf_initial_sz = (unsigned)p->bufinit;
  cfg->rc_buf_optimal_sz = (unsigned)p->bufopt;
  cfg->kf_mode = p->kfauto ? VPX_KF_AUTO : VPX_KF_DISABLED;
  cfg->kf_min_dist = 0;
  cfg->kf_max_dist = (unsigned)p->kfmax;
  if (p->ts > 1) {
    int t;
    cfg->ts_number_layers = (unsigned)p->ts;
    cfg->ts_periodicity = p->ts == 2 ? 2 : 4;
    for (t = 0; t < p->ts; ++t) {
      cfg->ts_rate_decimator[t] = 1u << (p->ts - 1 - t);
      cfg->ts_target_bitrate[t] = (unsigned)(p->kbps * (t + 1) / p->ts);
    }
    cfg->ts_layer_id[0] = 0;
    cfg->ts_layer_id[1] = p->ts == 2 ? 1 : 2;
    cfg->ts_layer_id[2] = 1;
    cfg->ts_layer_id[3] = 2;
  }
}

/* The frame flags of libwebrtc's default temporal layer patterns, near enough:
 * layer 0 references and updates last, layer 1 golden, layer 2 updates nothing. */
static vpx_enc_frame_flags_t layer_flags(int ts, int tid) {
  if (tid == 0)
    return VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF;
  if (tid == 1 && ts == 3)
    return VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_ARF;
  return VP8_EFLAG_NO_REF_ARF | VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_GF |
         VP8_EFLAG_NO_UPD_ARF | VP8_EFLAG_NO_UPD_ENTROPY;
}

static double now_ms(void) {
  LARGE_INTEGER t, f;
  QueryPerformanceCounter(&t);
  QueryPerformanceFrequency(&f);
  return 1000.0 * (double)t.QuadPart / (double)f.QuadPart;
}

static int run(const char *line, const char *yuv, encode_sink *sink, char *name, size_t name_cap,
               double *ms) {
  enc_params p;
  vpx_codec_ctx_t codec;
  vpx_codec_enc_cfg_t cfg;
  unsigned long deadline;
  vpx_image_t img;
  int inited = 0, img_alloced = 0;
  int i, cw, ch;
  int rc = -1;
  double total = 0;
  FILE *in = NULL;

  if (parse_line(line, &p, name, name_cap)) {
    fprintf(stderr, "bad script line: %s\n", line);
    return -1;
  }
  if (yuv && !(in = fopen(yuv, "rb"))) return -1;
  sink->w = p.w;
  sink->h = p.h;
  sink->fps = p.fps;

  if (vpx_codec_enc_config_default(vpx_codec_vp8_cx(), &cfg, 0)) goto fail;
  cw = p.w;
  ch = p.h;
  apply_cfg(&p, &cfg, cw, ch);
  deadline = p.dl == 0 ? VPX_DL_REALTIME : VPX_DL_GOOD_QUALITY;
  if (vpx_codec_enc_init(&codec, vpx_codec_vp8_cx(), &cfg, 0)) {
    fprintf(stderr, "%s: init failed: %s\n", name, vpx_codec_error_detail(&codec) ? vpx_codec_error_detail(&codec) : vpx_codec_error(&codec));
    goto fail;
  }
  inited = 1;
  CTRL(VP8E_SET_CPUUSED, p.cpu);
  CTRL(VP8E_SET_TOKEN_PARTITIONS, p.parts);
  if (p.sharp >= 0) CTRL(VP8E_SET_SHARPNESS, (unsigned)p.sharp);
  if (p.sthresh >= 0) CTRL(VP8E_SET_STATIC_THRESHOLD, (unsigned)p.sthresh);
  if (p.aar) CTRL(VP8E_SET_ENABLEAUTOALTREF, 1);
  if (p.end == 2) CTRL(VP8E_SET_CQ_LEVEL, (unsigned)p.cq);
  if (p.tune) CTRL(VP8E_SET_TUNING, p.tune);
  if (p.gfboost >= 0) CTRL(VP8E_SET_GF_CBR_BOOST_PCT, (unsigned)p.gfboost);
  if (p.maxintra >= 0) CTRL(VP8E_SET_MAX_INTRA_BITRATE_PCT, (unsigned)p.maxintra);
  if (p.screen) CTRL(VP8E_SET_SCREEN_CONTENT_MODE, (unsigned)p.screen);

  if (!vpx_img_alloc(&img, VPX_IMG_FMT_I420, (unsigned)cw, (unsigned)ch, 16)) goto fail;
  img_alloced = 1;

  for (i = 0; i <= p.frames; ++i) {
    vpx_enc_frame_flags_t flags = 0;
    int e, flushing = i == p.frames;
    if (!flushing) {
      for (e = 0; e < p.nev; ++e) {
        const enc_event *ev = &p.ev[e];
        if (ev->frame != i) continue;
        if (ev->kind == EV_KF) flags |= VPX_EFLAG_FORCE_KF;
        if (ev->kind == EV_FLAGS) flags |= (vpx_enc_frame_flags_t)(unsigned)ev->a;
        if (ev->kind == EV_KBPS) {
          cfg.rc_target_bitrate = (unsigned)ev->a;
          if (vpx_codec_enc_config_set(&codec, &cfg)) goto fail;
        }
        if (ev->kind == EV_SIZE) {
          cw = ev->a;
          ch = ev->b;
          cfg.g_w = (unsigned)cw;
          cfg.g_h = (unsigned)ch;
          if (vpx_codec_enc_config_set(&codec, &cfg)) {
            fprintf(stderr, "%s: size change failed: %s\n", name, vpx_codec_error_detail(&codec) ? vpx_codec_error_detail(&codec) : "");
            goto fail;
          }
          vpx_img_free(&img);
          if (!vpx_img_alloc(&img, VPX_IMG_FMT_I420, (unsigned)cw, (unsigned)ch, 16)) goto fail;
        }
        if (ev->kind == EV_MAP || ev->kind == EV_ROI) {
          /* A checkerboard of 4x4 macroblock squares (active map), or four
           * quadrants of segments (region of interest). */
          const int mc = (cw + 15) / 16, mr = (ch + 15) / 16;
          unsigned char *map = (unsigned char *)malloc((size_t)(mc * mr));
          int r, c, err;
          for (r = 0; r < mr; ++r)
            for (c = 0; c < mc; ++c)
              map[r * mc + c] = (unsigned char)(ev->kind == EV_MAP
                                                    ? (((r >> 2) + (c >> 2)) & 1)
                                                    : (r * 2 >= mr) * 2 + (c * 2 >= mc));
          if (ev->kind == EV_MAP) {
            vpx_active_map_t am;
            am.active_map = map;
            am.rows = (unsigned)mr;
            am.cols = (unsigned)mc;
            err = vpx_codec_control(&codec, VP8E_SET_ACTIVEMAP, &am);
          } else {
            vpx_roi_map_t roi;
            static const int dq[4] = { 0, -10, 10, 20 }, dlf[4] = { 0, 5, -5, 10 };
            static const unsigned st[4] = { 0, 100, 1000, 0 };
            memset(&roi, 0, sizeof(roi));
            roi.roi_map = map;
            roi.rows = (unsigned)mr;
            roi.cols = (unsigned)mc;
            for (r = 0; r < 4; ++r) {
              roi.delta_q[r] = dq[r];
              roi.delta_lf[r] = dlf[r];
              roi.static_threshold[r] = st[r];
            }
            err = vpx_codec_control(&codec, VP8E_SET_ROI_MAP, &roi);
          }
          free(map);
          if (err) {
            fprintf(stderr, "%s: map failed\n", name);
            goto fail;
          }
        }
        if (ev->kind == EV_SCALE) {
          vpx_scaling_mode_t sm;
          sm.h_scaling_mode = (VPX_SCALING_MODE)ev->a;
          sm.v_scaling_mode = (VPX_SCALING_MODE)ev->b;
          CTRL(VP8E_SET_SCALEMODE, &sm);
        }
      }
      if (p.ts > 1) {
        const int tid = (int)cfg.ts_layer_id[i % cfg.ts_periodicity];
        CTRL(VP8E_SET_TEMPORAL_LAYER_ID, tid);
        flags |= layer_flags(p.ts, tid);
      }
      if (in) {
        int plane, y;
        for (plane = 0; plane < 3; ++plane) {
          const int pw = plane ? (cw + 1) / 2 : cw, ph = plane ? (ch + 1) / 2 : ch;
          for (y = 0; y < ph; ++y)
            if (fread(img.planes[plane] + y * img.stride[plane], 1, (size_t)pw, in) != (size_t)pw)
              goto fail;
        }
      } else {
        content_frame(p.kind, p.seed, i, cw, ch, 1, 1, img.planes[0], img.stride[0],
                      img.planes[1], img.stride[1], img.planes[2], img.stride[2]);
      }
    }
    for (;;) {
      const vpx_codec_cx_pkt_t *pkt;
      vpx_codec_iter_t iter = NULL;
      int got = 0;
      const double t0 = now_ms();
      if (vpx_codec_encode(&codec, flushing ? NULL : &img, i, 1, flags, deadline)) {
        fprintf(stderr, "%s: encode failed at %d: %s\n", name, i, vpx_codec_error_detail(&codec) ? vpx_codec_error_detail(&codec) : vpx_codec_error(&codec));
        goto fail;
      }
      total += now_ms() - t0;
      while ((pkt = vpx_codec_get_cx_data(&codec, &iter)) != NULL) {
        if (pkt->kind != VPX_CODEC_CX_FRAME_PKT) continue;
        got = 1;
        sink->on_packet(sink->user, pkt->data.frame.buf, pkt->data.frame.sz, pkt->data.frame.pts,
                        pkt->data.frame.flags, i);
      }
      if (!flushing || !got) break;
    }
  }
  rc = 0;
fail:
  if (in) fclose(in);
  if (img_alloced) vpx_img_free(&img);
  if (inited) vpx_codec_destroy(&codec);
  if (ms) *ms = total;
  return rc;
}

int encode_run(const char *line, encode_sink *sink, char *name, size_t name_cap) {
  return run(line, NULL, sink, name, name_cap, NULL);
}

int encode_run_yuv(const char *line, const char *yuv, encode_sink *sink, char *name,
                   size_t name_cap, double *ms) {
  return run(line, yuv, sink, name, name_cap, ms);
}
