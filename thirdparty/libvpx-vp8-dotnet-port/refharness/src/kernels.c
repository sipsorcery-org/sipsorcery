/*
 * Kernel fixtures for the SIPSorcery.VP8 port: each kernel runs on 200 seeded
 * random inputs, a quarter of them extremes, and one TSV row is the MD5 of
 * everything it wrote. The C# mirror (test/SIPSorcery.VP8.UnitTest/
 * KernelFixtures.cs) makes the same draws in the same order: keep both in step.
 */
#include <stdio.h>
#include <string.h>

#include "./vp8_rtcd.h"
#include "./vpx_config.h"
#include "./vpx_dsp_rtcd.h"
#include "md5_utils.h"
#include "vp8/common/loopfilter.h"

#define RUNS 200
#define S 64 /* stride of the pixel buffers, S x S */

static uint32_t rng;
static MD5Context md5;
static uint8_t A[S * S], B[S * S], D[S * S];
static short I[1024], O[1024], Q[16];

static uint32_t next(void) {
  rng ^= rng << 13;
  rng ^= rng >> 17;
  rng ^= rng << 5;
  return rng;
}

static void pixels(uint8_t *p, int n) {
  const uint32_t mode = next() % 4;
  int i;
  const int base = (int)(next() & 255);
  for (i = 0; i < n; ++i) {
    const uint32_t r = next() >> 8;
    if (mode == 0) {
      p[i] = (r & 1) ? 255 : 0;
    } else if (mode == 1) {
      const int v = base + (int)(r % 9) - 4;
      p[i] = (uint8_t)(v < 0 ? 0 : v > 255 ? 255 : v);
    } else {
      p[i] = (uint8_t)r;
    }
  }
}

static void coeffs(short *p, int n, int range) {
  int i;
  for (i = 0; i < n; ++i) p[i] = (short)((int)((next() >> 4) % (uint32_t)(2 * range + 1)) - range);
}

static void out(const void *p, size_t n) { MD5Update(&md5, (const uint8_t *)p, (unsigned)n); }
static void out_int(int v) {
  uint8_t b[4];
  b[0] = (uint8_t)v;
  b[1] = (uint8_t)(v >> 8);
  b[2] = (uint8_t)(v >> 16);
  b[3] = (uint8_t)(v >> 24);
  out(b, 4);
}

static void begin(uint32_t seed) {
  rng = 0x9e3779b9u ^ (seed * 2654435761u);
  if (!rng) rng = 1;
  MD5Init(&md5);
}

static void end(FILE *f, const char *name) {
  uint8_t digest[16];
  int i;
  MD5Final(digest, &md5);
  fprintf(f, "%s\t", name);
  for (i = 0; i < 16; ++i) fprintf(f, "%02x", digest[i]);
  fprintf(f, "\n");
}

typedef void (*pred_fn)(unsigned char *, int, int, int, unsigned char *, int);
typedef unsigned int (*sad_fn)(const uint8_t *, int, const uint8_t *, int);
typedef void (*sad4_fn)(const uint8_t *, int, const uint8_t *const *, int, uint32_t *);
typedef unsigned int (*var_fn)(const uint8_t *, int, const uint8_t *, int, unsigned int *);
typedef uint32_t (*svar_fn)(const uint8_t *, int, int, int, const uint8_t *, int, uint32_t *);
typedef void (*copy_fn)(unsigned char *, int, unsigned char *, int);
typedef void (*intra_fn)(uint8_t *, ptrdiff_t, const uint8_t *, const uint8_t *);
typedef void (*lf_fn)(unsigned char *, unsigned char *, unsigned char *, int, int, loop_filter_info *);
typedef void (*lfs_fn)(unsigned char *, int, const unsigned char *);

#define EACH(seed, name, ...)       \
  begin(seed);                      \
  for (i = 0; i < RUNS; ++i) __VA_ARGS__ \
  end(f, name);                     \
  ++rows;

int kernels_main(FILE *f) {
  int i, k, rows = 0;
  uint32_t seed = 1;
  {
    static const struct { const char *n; pred_fn fn; } t[] = {
#define P(x) { #x, x##_c }
      P(vp8_sixtap_predict16x16), P(vp8_sixtap_predict8x8), P(vp8_sixtap_predict8x4),
      P(vp8_sixtap_predict4x4), P(vp8_bilinear_predict16x16), P(vp8_bilinear_predict8x8),
      P(vp8_bilinear_predict8x4), P(vp8_bilinear_predict4x4) };
    for (k = 0; k < 8; ++k) {
      EACH(seed++, t[k].n, {
        const int xo = (int)(next() % 8), yo = (int)(next() % 8);
        pixels(A, S * S);
        pixels(D, S * S);
        t[k].fn(A + 8 * S + 8, S, xo, yo, D + 8 * S + 8, S);
        out(D, S * S);
      })
    }
  }
  {
    static const struct { const char *n; copy_fn fn; } t[] = { P(vp8_copy_mem16x16),
      P(vp8_copy_mem8x8), P(vp8_copy_mem8x4) };
    for (k = 0; k < 3; ++k) {
      EACH(seed++, t[k].n, {
        pixels(A, S * S);
        pixels(D, S * S);
        t[k].fn(A + 5, S, D + 8 * S + 8, S);
        out(D, S * S);
      })
    }
  }
  EACH(seed++, "vp8_short_idct4x4llm", {
    coeffs(I, 16, (i & 1) ? 2047 : 32767);
    pixels(A, S * S);
    pixels(D, S * S);
    vp8_short_idct4x4llm_c(I, A, S, D + 8 * S + 8, S);
    out(D, S * S);
  })
  EACH(seed++, "vp8_dc_only_idct_add", {
    coeffs(I, 1, (i & 1) ? 2047 : 32767);
    pixels(A, S * S);
    pixels(D, S * S);
    vp8_dc_only_idct_add_c(I[0], A, S, D + 8 * S + 8, S);
    out(D, S * S);
  })
  EACH(seed++, "vp8_dequant_idct_add", {
    coeffs(I, 16, 2047);
    coeffs(Q, 16, 157);
    pixels(D, S * S);
    vp8_dequant_idct_add_c(I, Q, D + 8 * S + 8, S);
    out(D, S * S);
    out(I, 32);
  })
  EACH(seed++, "vp8_dequant_idct_add_y_block", {
    char eobs[16];
    int j;
    coeffs(I, 256, 2047);
    coeffs(Q, 16, 157);
    for (j = 0; j < 16; ++j) eobs[j] = (char)(next() % 4);
    pixels(D, S * S);
    vp8_dequant_idct_add_y_block_c(I, Q, D + 8 * S + 8, S, eobs);
    out(D, S * S);
    out(I, 512);
  })
  EACH(seed++, "vp8_dequant_idct_add_uv_block", {
    char eobs[8];
    int j;
    coeffs(I, 128, 2047);
    coeffs(Q, 16, 157);
    for (j = 0; j < 8; ++j) eobs[j] = (char)(next() % 4);
    pixels(D, S * S);
    vp8_dequant_idct_add_uv_block_c(I, Q, D + 8 * S + 8, D + 8 * S + 32, S, eobs);
    out(D, S * S);
    out(I, 256);
  })
  EACH(seed++, "vp8_short_inv_walsh4x4", {
    coeffs(I, 16, (i & 1) ? 2047 : 32767);
    coeffs(O, 400, 100);
    vp8_short_inv_walsh4x4_c(I, O);
    out(O, 800);
  })
  EACH(seed++, "vp8_short_inv_walsh4x4_1", {
    coeffs(I, 16, 32767);
    coeffs(O, 400, 100);
    vp8_short_inv_walsh4x4_1_c(I, O);
    out(O, 800);
  })
  EACH(seed++, "vp8_short_fdct4x4", {
    coeffs(I, 64, 255);
    vp8_short_fdct4x4_c(I, O, 32);
    out(O, 32);
  })
  EACH(seed++, "vp8_short_fdct8x4", {
    coeffs(I, 64, 255);
    vp8_short_fdct8x4_c(I, O, 32);
    out(O, 64);
  })
  EACH(seed++, "vp8_short_walsh4x4", {
    coeffs(I, 64, 2047);
    vp8_short_walsh4x4_c(I, O, 32);
    out(O, 32);
  })
  EACH(seed++, "vp8_block_error", {
    coeffs(I, 16, 2047);
    coeffs(O, 16, 2047);
    out_int(vp8_block_error_c(I, O));
  })
  {
    static const struct { const char *n; lf_fn fn; } t[] = { P(vp8_loop_filter_mbv),
      P(vp8_loop_filter_bv), P(vp8_loop_filter_mbh), P(vp8_loop_filter_bh) };
    static const struct { const char *n; lfs_fn fn; } t2[] = {
      P(vp8_loop_filter_simple_horizontal_edge), P(vp8_loop_filter_simple_vertical_edge),
      P(vp8_loop_filter_bhs), P(vp8_loop_filter_bvs) };
    unsigned char lim[4][16];
    for (k = 0; k < 4; ++k) {
      EACH(seed++, t[k].n, {
        loop_filter_info lfi;
        memset(lim[0], (int)(next() % 140), 16);
        memset(lim[1], (int)(next() % 140), 16);
        memset(lim[2], (int)(next() % 64), 16);
        memset(lim[3], (int)(next() % 4), 16);
        lfi.mblim = lim[0];
        lfi.blim = lim[1];
        lfi.lim = lim[2];
        lfi.hev_thr = lim[3];
        pixels(A, S * S);
        pixels(B, S * S);
        pixels(D, S * S);
        t[k].fn(A + 8 * S + 8, B + 8 * S + 8, D + 8 * S + 8, S, S, &lfi);
        out(A, S * S);
        out(B, S * S);
        out(D, S * S);
      })
    }
    for (k = 0; k < 4; ++k) {
      EACH(seed++, t2[k].n, {
        memset(lim[0], (int)(next() % 140), 16);
        pixels(A, S * S);
        t2[k].fn(A + 8 * S + 8, S, lim[0]);
        out(A, S * S);
      })
    }
  }
  {
    static const struct { const char *n; sad_fn s; sad4_fn s4; var_fn v; svar_fn sv; } t[] = {
#define V(x) { #x, vpx_sad##x##_c, vpx_sad##x##x4d_c, vpx_variance##x##_c, vpx_sub_pixel_variance##x##_c }
      V(16x16), V(16x8), V(8x16), V(8x8), V(4x4) };
    char name[64];
    for (k = 0; k < 5; ++k) {
      snprintf(name, sizeof(name), "vpx_sad%s", t[k].n);
      EACH(seed++, name, {
        pixels(A, S * S);
        pixels(B, S * S);
        out_int((int)t[k].s(A, S, B + 3, S));
      })
      snprintf(name, sizeof(name), "vpx_sad%sx4d", t[k].n);
      EACH(seed++, name, {
        const uint8_t *r[4];
        uint32_t s[4];
        int j;
        pixels(A, S * S);
        pixels(B, S * S);
        for (j = 0; j < 4; ++j) r[j] = B + next() % 1024;
        t[k].s4(A, S, r, S, s);
        for (j = 0; j < 4; ++j) out_int((int)s[j]);
      })
      snprintf(name, sizeof(name), "vpx_variance%s", t[k].n);
      EACH(seed++, name, {
        unsigned int sse;
        pixels(A, S * S);
        pixels(B, S * S);
        out_int((int)t[k].v(A, S, B + 3, S, &sse));
        out_int((int)sse);
      })
      snprintf(name, sizeof(name), "vpx_sub_pixel_variance%s", t[k].n);
      EACH(seed++, name, {
        uint32_t sse;
        const int xo = (int)(next() % 8), yo = (int)(next() % 8);
        pixels(A, S * S);
        pixels(B, S * S);
        out_int((int)t[k].sv(A, S, xo, yo, B + 3, S, &sse));
        out_int((int)sse);
      })
    }
  }
  EACH(seed++, "vpx_mse16x16", {
    unsigned int sse;
    pixels(A, S * S);
    pixels(B, S * S);
    out_int((int)vpx_mse16x16_c(A, S, B + 3, S, &sse));
    out_int((int)sse);
  })
  EACH(seed++, "vpx_get4x4sse_cs", {
    pixels(A, S * S);
    pixels(B, S * S);
    out_int((int)vpx_get4x4sse_cs_c(A, S, B + 3, S));
  })
  EACH(seed++, "vpx_subtract_block", {
    static const int n[3] = { 4, 8, 16 };
    const int sz = n[next() % 3];
    pixels(A, S * S);
    pixels(B, S * S);
    memset(O, 0, sizeof(O));
    vpx_subtract_block_c(sz, sz, O, 32, A, S, B + 3, S);
    out(O, 1024);
  })
  {
    static const struct { const char *n; intra_fn fn; } t[] = {
      P(vpx_dc_predictor_16x16), P(vpx_dc_left_predictor_16x16), P(vpx_dc_top_predictor_16x16),
      P(vpx_dc_128_predictor_16x16), P(vpx_v_predictor_16x16), P(vpx_h_predictor_16x16),
      P(vpx_tm_predictor_16x16), P(vpx_dc_predictor_8x8), P(vpx_dc_left_predictor_8x8),
      P(vpx_dc_top_predictor_8x8), P(vpx_dc_128_predictor_8x8), P(vpx_v_predictor_8x8),
      P(vpx_h_predictor_8x8), P(vpx_tm_predictor_8x8), P(vpx_dc_predictor_4x4),
      P(vpx_tm_predictor_4x4), P(vpx_ve_predictor_4x4), P(vpx_he_predictor_4x4),
      P(vpx_d45e_predictor_4x4), P(vpx_d135_predictor_4x4), P(vpx_d117_predictor_4x4),
      P(vpx_d63e_predictor_4x4), P(vpx_d153_predictor_4x4), P(vpx_d207_predictor_4x4) };
    for (k = 0; k < (int)(sizeof(t) / sizeof(t[0])); ++k) {
      EACH(seed++, t[k].n, {
        pixels(A, 64);
        pixels(B, 64);
        pixels(D, S * S);
        t[k].fn(D + 8 * S + 8, S, A + 16, B);
        out(D, S * S);
      })
    }
  }
  printf("%d kernel rows\n", rows);
  return 0;
}
