/*
 * vpx_dsp / vp9 rtcd kernel fixtures. Every row is produced by one procedure
 * per kernel family, seeded by the row's seed; the C# mirror
 * (test/SIPSorcery.VP9.UnitTest/KernelFixtures.cs) runs the same procedure.
 * The draws happen in exactly the order written here: keep both in step.
 */
#include <stdlib.h>
#include <string.h>

#include "kernels.h"
#include "md5_utils.h"
#include "./vp9_rtcd.h"
#include "./vpx_dsp_rtcd.h"
#include "vp9/common/vp9_filter.h"
#include "vp9/common/vp9_scan.h"
#include "vp9/encoder/vp9_block.h"

void kemit(FILE *out, const char *group, const char *kernel, const char *params,
           const void *buf, size_t n) {
  MD5Context md5;
  uint8_t digest[16];
  int i;
  MD5Init(&md5);
  MD5Update(&md5, (const uint8_t *)buf, (unsigned)n);
  MD5Final(digest, &md5);
  fprintf(out, "%s\t%s\t%s\t", group, kernel, params);
  for (i = 0; i < 16; ++i) fprintf(out, "%02x", digest[i]);
  fprintf(out, "\n");
}

#define SEEDS 24

/* ---------------------------------------------------------------- itx ---- */

typedef void (*itx_fn)(const tran_low_t *input, uint8_t *dest, int stride);
typedef void (*iht_fn)(const tran_low_t *input, uint8_t *dest, int stride, int tx_type);

static void itx_inputs(krng *r, int size, tran_low_t *coeff, uint8_t *dest) {
  const int ck = krng_range(r, 0, 4);
  int i, rr, c;
  memset(coeff, 0, sizeof(tran_low_t) * 1024);
  fill_u8(r, dest, 64 * 64);
  switch (ck) {
    case 0: fill_i16(r, coeff, size * size, -256, 255); break;
    case 1:
    case 2: {
      const int q = ck == 1 ? size / 2 : (size > 4 ? 4 : 2);
      for (rr = 0; rr < q; ++rr)
        for (c = 0; c < q; ++c) coeff[rr * size + c] = (tran_low_t)krng_range(r, -2048, 2047);
      break;
    }
    case 3: coeff[0] = (tran_low_t)krng_range(r, -4096, 4095); break;
    default: fill_i16(r, coeff, size * size, -4096, 4095); break;
  }
  (void)i;
}

static int run_itx(FILE *out) {
  static const struct {
    const char *name;
    itx_fn fn;
    int size;
  } k[] = {
    { "vpx_idct4x4_16_add", vpx_idct4x4_16_add_c, 4 },
    { "vpx_idct4x4_1_add", vpx_idct4x4_1_add_c, 4 },
    { "vpx_idct8x8_64_add", vpx_idct8x8_64_add_c, 8 },
    { "vpx_idct8x8_12_add", vpx_idct8x8_12_add_c, 8 },
    { "vpx_idct8x8_1_add", vpx_idct8x8_1_add_c, 8 },
    { "vpx_idct16x16_256_add", vpx_idct16x16_256_add_c, 16 },
    { "vpx_idct16x16_38_add", vpx_idct16x16_38_add_c, 16 },
    { "vpx_idct16x16_10_add", vpx_idct16x16_10_add_c, 16 },
    { "vpx_idct16x16_1_add", vpx_idct16x16_1_add_c, 16 },
    { "vpx_idct32x32_1024_add", vpx_idct32x32_1024_add_c, 32 },
    { "vpx_idct32x32_135_add", vpx_idct32x32_135_add_c, 32 },
    { "vpx_idct32x32_34_add", vpx_idct32x32_34_add_c, 32 },
    { "vpx_idct32x32_1_add", vpx_idct32x32_1_add_c, 32 },
    { "vpx_iwht4x4_16_add", vpx_iwht4x4_16_add_c, 4 },
    { "vpx_iwht4x4_1_add", vpx_iwht4x4_1_add_c, 4 },
  };
  static const struct {
    const char *name;
    iht_fn fn;
    int size;
  } h[] = {
    { "vp9_iht4x4_16_add", vp9_iht4x4_16_add_c, 4 },
    { "vp9_iht8x8_64_add", vp9_iht8x8_64_add_c, 8 },
    { "vp9_iht16x16_256_add", vp9_iht16x16_256_add_c, 16 },
  };
  tran_low_t coeff[1024];
  uint8_t dest[64 * 64];
  char params[64];
  int i, s, t, rows = 0;
  for (i = 0; i < (int)(sizeof(k) / sizeof(k[0])); ++i) {
    for (s = 1; s <= SEEDS; ++s) {
      krng r;
      krng_seed(&r, (uint32_t)s);
      itx_inputs(&r, k[i].size, coeff, dest);
      k[i].fn(coeff, dest, 64);
      sprintf(params, "seed=%d", s);
      kemit(out, "itx", k[i].name, params, dest, sizeof(dest));
      ++rows;
    }
  }
  for (i = 0; i < (int)(sizeof(h) / sizeof(h[0])); ++i) {
    for (t = 0; t < 4; ++t) {
      for (s = 1; s <= SEEDS; ++s) {
        krng r;
        krng_seed(&r, (uint32_t)s);
        itx_inputs(&r, h[i].size, coeff, dest);
        h[i].fn(coeff, dest, 64, t);
        sprintf(params, "seed=%d tx_type=%d", s, t);
        kemit(out, "itx", h[i].name, params, dest, sizeof(dest));
        ++rows;
      }
    }
  }
  return rows;
}

/* -------------------------------------------------------------- ipred ---- */

typedef void (*ipred_fn)(uint8_t *dst, ptrdiff_t stride, const uint8_t *above, const uint8_t *left);

#define IP(t, n) { "vpx_" #t "_predictor_" #n "x" #n, vpx_##t##_predictor_##n##x##n##_c, n }
#define IP4(t) IP(t, 4), IP(t, 8), IP(t, 16), IP(t, 32)

static int run_ipred(FILE *out) {
  static const struct {
    const char *name;
    ipred_fn fn;
    int size;
  } k[] = {
    IP4(d207), IP4(d63), IP4(d45), IP4(d117), IP4(d135), IP4(d153), IP4(v), IP4(h), IP4(tm),
    IP4(dc), IP4(dc_left), IP4(dc_top), IP4(dc_128),
    { "vpx_d45e_predictor_4x4", vpx_d45e_predictor_4x4_c, 4 },
    { "vpx_d63e_predictor_4x4", vpx_d63e_predictor_4x4_c, 4 },
    { "vpx_he_predictor_4x4", vpx_he_predictor_4x4_c, 4 },
    { "vpx_ve_predictor_4x4", vpx_ve_predictor_4x4_c, 4 },
  };
  uint8_t above_buf[16 + 64 + 16], left[32], dst[32 * 32];
  char params[64];
  int i, s, rows = 0;
  for (i = 0; i < (int)(sizeof(k) / sizeof(k[0])); ++i) {
    for (s = 1; s <= SEEDS; ++s) {
      krng r;
      int kind, j;
      krng_seed(&r, (uint32_t)s);
      kind = krng_range(&r, 0, 5);
      memset(dst, 0, sizeof(dst));
      if (kind == 0) {
        memset(above_buf, 255, sizeof(above_buf));
        memset(left, 255, sizeof(left));
      } else if (kind == 1) {
        memset(above_buf, 0, sizeof(above_buf));
        memset(left, 0, sizeof(left));
      } else if (kind == 2) {
        for (j = 0; j < (int)sizeof(above_buf); ++j) above_buf[j] = (uint8_t)(j * 3);
        for (j = 0; j < 32; ++j) left[j] = (uint8_t)(255 - j * 7);
      } else {
        fill_u8(&r, above_buf, sizeof(above_buf));
        fill_u8(&r, left, sizeof(left));
      }
      k[i].fn(dst, 32, above_buf + 16, left);
      sprintf(params, "seed=%d", s);
      kemit(out, "ipred", k[i].name, params, dst, sizeof(dst));
      ++rows;
    }
  }
  return rows;
}

/* ---------------------------------------------------------------- lpf ---- */

typedef void (*lpf_fn)(uint8_t *s, int pitch, const uint8_t *blimit, const uint8_t *limit,
                       const uint8_t *thresh);
typedef void (*lpf_dual_fn)(uint8_t *s, int pitch, const uint8_t *blimit0, const uint8_t *limit0,
                            const uint8_t *thresh0, const uint8_t *blimit1,
                            const uint8_t *limit1, const uint8_t *thresh1);

static const int kAmps[6] = { 1, 2, 4, 8, 16, 40 };

static void lpf_inputs(krng *r, uint8_t *buf, int vertical, uint8_t thr[6][16]) {
  const int a = krng_range(r, 16, 240);
  const int b = krng_range(r, 0, 3) == 0 ? a : krng_range(r, 16, 240);
  const int amp = kAmps[krng_range(r, 0, 5)];
  int i, row, col;
  for (i = 0; i < 2; ++i) {
    const int limit = krng_range(r, 1, 63);
    const int blimit = krng_range(r, limit, 255);
    const int thresh = krng_range(r, 0, 3);
    memset(thr[i * 3 + 0], blimit, 16);
    memset(thr[i * 3 + 1], limit, 16);
    memset(thr[i * 3 + 2], thresh, 16);
  }
  for (row = 0; row < 64; ++row) {
    for (col = 0; col < 64; ++col) {
      const int q = vertical ? col >= 32 : row >= 32;
      const int v = (q ? b : a) + krng_range(r, -amp, amp);
      buf[row * 64 + col] = (uint8_t)(v < 0 ? 0 : v > 255 ? 255 : v);
    }
  }
}

static int run_lpf(FILE *out) {
  static const struct {
    const char *name;
    lpf_fn fn;
    int vertical;
  } k[] = {
    { "vpx_lpf_horizontal_4", vpx_lpf_horizontal_4_c, 0 },
    { "vpx_lpf_horizontal_8", vpx_lpf_horizontal_8_c, 0 },
    { "vpx_lpf_horizontal_16", vpx_lpf_horizontal_16_c, 0 },
    { "vpx_lpf_horizontal_16_dual", vpx_lpf_horizontal_16_dual_c, 0 },
    { "vpx_lpf_vertical_4", vpx_lpf_vertical_4_c, 1 },
    { "vpx_lpf_vertical_8", vpx_lpf_vertical_8_c, 1 },
    { "vpx_lpf_vertical_16", vpx_lpf_vertical_16_c, 1 },
    { "vpx_lpf_vertical_16_dual", vpx_lpf_vertical_16_dual_c, 1 },
  };
  static const struct {
    const char *name;
    lpf_dual_fn fn;
    int vertical;
  } d[] = {
    { "vpx_lpf_horizontal_4_dual", vpx_lpf_horizontal_4_dual_c, 0 },
    { "vpx_lpf_horizontal_8_dual", vpx_lpf_horizontal_8_dual_c, 0 },
    { "vpx_lpf_vertical_4_dual", vpx_lpf_vertical_4_dual_c, 1 },
    { "vpx_lpf_vertical_8_dual", vpx_lpf_vertical_8_dual_c, 1 },
  };
  uint8_t buf[64 * 64];
  uint8_t thr[6][16];
  char params[64];
  int i, s, rows = 0;
  for (i = 0; i < (int)(sizeof(k) / sizeof(k[0])); ++i) {
    for (s = 1; s <= SEEDS * 2; ++s) {
      krng r;
      krng_seed(&r, (uint32_t)s);
      lpf_inputs(&r, buf, k[i].vertical, thr);
      k[i].fn(buf + 32 * 64 + 32, 64, thr[0], thr[1], thr[2]);
      sprintf(params, "seed=%d", s);
      kemit(out, "lpf", k[i].name, params, buf, sizeof(buf));
      ++rows;
    }
  }
  for (i = 0; i < (int)(sizeof(d) / sizeof(d[0])); ++i) {
    for (s = 1; s <= SEEDS * 2; ++s) {
      krng r;
      krng_seed(&r, (uint32_t)s);
      lpf_inputs(&r, buf, d[i].vertical, thr);
      d[i].fn(buf + 32 * 64 + 32, 64, thr[0], thr[1], thr[2], thr[3], thr[4], thr[5]);
      sprintf(params, "seed=%d", s);
      kemit(out, "lpf", d[i].name, params, buf, sizeof(buf));
      ++rows;
    }
  }
  return rows;
}

/* --------------------------------------------------------------- conv ---- */

typedef void (*conv_fn)(const uint8_t *src, ptrdiff_t src_stride, uint8_t *dst,
                        ptrdiff_t dst_stride, const InterpKernel *filter, int x0_q4,
                        int x_step_q4, int y0_q4, int y_step_q4, int w, int h);

static const int kSizes[5] = { 4, 8, 16, 32, 64 };
static const int kSteps[4] = { 16, 20, 24, 32 };

static int run_conv(FILE *out) {
  static const struct {
    const char *name;
    conv_fn fn;
    int scaled;
  } k[] = {
    { "vpx_convolve_copy", vpx_convolve_copy_c, 0 },
    { "vpx_convolve_avg", vpx_convolve_avg_c, 0 },
    { "vpx_convolve8", vpx_convolve8_c, 0 },
    { "vpx_convolve8_horiz", vpx_convolve8_horiz_c, 0 },
    { "vpx_convolve8_vert", vpx_convolve8_vert_c, 0 },
    { "vpx_convolve8_avg", vpx_convolve8_avg_c, 0 },
    { "vpx_convolve8_avg_horiz", vpx_convolve8_avg_horiz_c, 0 },
    { "vpx_convolve8_avg_vert", vpx_convolve8_avg_vert_c, 0 },
    { "vpx_scaled_2d", vpx_scaled_2d_c, 1 },
    { "vpx_scaled_horiz", vpx_scaled_horiz_c, 1 },
    { "vpx_scaled_vert", vpx_scaled_vert_c, 1 },
    { "vpx_scaled_avg_2d", vpx_scaled_avg_2d_c, 1 },
    { "vpx_scaled_avg_horiz", vpx_scaled_avg_horiz_c, 1 },
    { "vpx_scaled_avg_vert", vpx_scaled_avg_vert_c, 1 },
  };
  static uint8_t src[256 * 256];
  uint8_t dst[64 * 64];
  char params[128];
  int i, s, rows = 0;
  for (i = 0; i < (int)(sizeof(k) / sizeof(k[0])); ++i) {
    for (s = 1; s <= SEEDS * 2; ++s) {
      krng r;
      int filter, w, h, x0, y0, xs, ys;
      krng_seed(&r, (uint32_t)s);
      filter = krng_range(&r, 0, 3);
      w = kSizes[krng_range(&r, 0, 4)];
      h = kSizes[krng_range(&r, 0, 4)];
      x0 = krng_range(&r, 0, 15);
      y0 = krng_range(&r, 0, 15);
      xs = k[i].scaled ? kSteps[krng_range(&r, 0, 3)] : 16;
      ys = k[i].scaled ? kSteps[krng_range(&r, 0, 3)] : 16;
      if (krng_range(&r, 0, 1))
        fill_u8(&r, src, sizeof(src));
      else
        fill_u8_smooth(&r, src, sizeof(src), krng_range(&r, 30, 220), 25);
      fill_u8(&r, dst, sizeof(dst));
      k[i].fn(src + 64 * 256 + 64, 256, dst, 64, vp9_filter_kernels[filter], x0, xs, y0, ys, w,
              h);
      sprintf(params, "seed=%d filter=%d w=%d h=%d x0=%d y0=%d xs=%d ys=%d", s, filter, w, h, x0,
              y0, xs, ys);
      kemit(out, "conv", k[i].name, params, dst, sizeof(dst));
      ++rows;
    }
  }
  return rows;
}

int kernels_dsp_decoder(FILE *out) {
  int rows = 0;
  rows += run_itx(out);
  rows += run_ipred(out);
  rows += run_lpf(out);
  rows += run_conv(out);
  return rows;
}

/* =========================================================== encoder ===== */

/* ---------------------------------------------------------------- fdct --- */

typedef void (*fdct_fn)(const int16_t *input, tran_low_t *output, int stride);
typedef void (*fht_fn)(const int16_t *input, tran_low_t *output, int stride, int tx_type);

static void fdct_inputs(krng *r, int16_t *in) {
  const int kind = krng_range(r, 0, 2);
  int i;
  for (i = 0; i < 64 * 64; ++i) {
    if (kind == 0)
      in[i] = (int16_t)krng_range(r, -255, 255);
    else if (kind == 1)
      in[i] = (int16_t)krng_range(r, -16, 16);
    else
      in[i] = (int16_t)(krng_range(r, 0, 1) ? 255 : -255);
  }
}

static int run_fdct(FILE *out) {
  static const struct {
    const char *name;
    fdct_fn fn;
  } k[] = {
    { "vpx_fdct4x4", vpx_fdct4x4_c },       { "vpx_fdct4x4_1", vpx_fdct4x4_1_c },
    { "vpx_fdct8x8", vpx_fdct8x8_c },       { "vpx_fdct8x8_1", vpx_fdct8x8_1_c },
    { "vpx_fdct16x16", vpx_fdct16x16_c },   { "vpx_fdct16x16_1", vpx_fdct16x16_1_c },
    { "vpx_fdct32x32", vpx_fdct32x32_c },   { "vpx_fdct32x32_rd", vpx_fdct32x32_rd_c },
    { "vpx_fdct32x32_1", vpx_fdct32x32_1_c }, { "vp9_fwht4x4", vp9_fwht4x4_c },
  };
  static const struct {
    const char *name;
    fht_fn fn;
  } h[] = {
    { "vp9_fht4x4", vp9_fht4x4_c },
    { "vp9_fht8x8", vp9_fht8x8_c },
    { "vp9_fht16x16", vp9_fht16x16_c },
  };
  static int16_t in[64 * 64];
  tran_low_t o[1024];
  char params[64];
  int i, s, t, rows = 0;
  for (i = 0; i < (int)(sizeof(k) / sizeof(k[0])); ++i) {
    for (s = 1; s <= SEEDS; ++s) {
      krng r;
      krng_seed(&r, (uint32_t)s);
      fdct_inputs(&r, in);
      memset(o, 0, sizeof(o));
      k[i].fn(in, o, 64);
      sprintf(params, "seed=%d", s);
      kemit(out, "fdct", k[i].name, params, o, sizeof(o));
      ++rows;
    }
  }
  for (i = 0; i < (int)(sizeof(h) / sizeof(h[0])); ++i) {
    for (t = 0; t < 4; ++t) {
      for (s = 1; s <= SEEDS; ++s) {
        krng r;
        krng_seed(&r, (uint32_t)s);
        fdct_inputs(&r, in);
        memset(o, 0, sizeof(o));
        h[i].fn(in, o, 64, t);
        sprintf(params, "seed=%d tx_type=%d", s, t);
        kemit(out, "fdct", h[i].name, params, o, sizeof(o));
        ++rows;
      }
    }
  }
  return rows;
}

/* --------------------------------------------------------------- quant --- */

typedef void (*quant_fn)(const tran_low_t *coeff_ptr, intptr_t n_coeffs,
                         const struct macroblock_plane *const mb_plane, tran_low_t *qcoeff_ptr,
                         tran_low_t *dqcoeff_ptr, const int16_t *dequant_ptr, uint16_t *eob_ptr,
                         const struct ScanOrder *const scan_order);

static void k_invert_quant(int16_t *quant, int16_t *shift, int d) {
  unsigned t;
  int l, m;
  t = (unsigned)d;
  for (l = 0; t > 1; l++) t >>= 1;
  m = 1 + (1 << (16 + l)) / d;
  *quant = (int16_t)(m - (1 << 16));
  *shift = (int16_t)(1 << (16 - l));
}

static void quant_qcoeff_wrapper_32x32(const tran_low_t *coeff_ptr, intptr_t n_coeffs,
                                       const struct macroblock_plane *const mb_plane,
                                       tran_low_t *qcoeff_ptr, tran_low_t *dqcoeff_ptr,
                                       const int16_t *dequant_ptr, uint16_t *eob_ptr,
                                       const struct ScanOrder *const scan_order) {
  (void)n_coeffs;
  vpx_quantize_b_32x32_c(coeff_ptr, mb_plane, qcoeff_ptr, dqcoeff_ptr, dequant_ptr, eob_ptr,
                         scan_order);
}

static int run_quant(FILE *out) {
  static const struct {
    const char *name;
    quant_fn fn;
    int is32;
  } k[] = {
    { "vpx_quantize_b", vpx_quantize_b_c, 0 },
    { "vpx_quantize_b_32x32", quant_qcoeff_wrapper_32x32, 1 },
    { "vp9_quantize_fp", vp9_quantize_fp_c, 0 },
    { "vp9_quantize_fp_32x32", vp9_quantize_fp_32x32_c, 1 },
  };
  static const int kRanges[4] = { 64, 512, 4096, 32767 };
  struct macroblock_plane p;
  int16_t zbin[8], round[8], quant[8], quant_shift[8], round_fp[8], quant_fp[8], dequant[8];
  tran_low_t coeff[1024];
  uint8_t outbuf[1024 * 2 * 2 + 2];
  char params[64];
  int i, s, rows = 0;
  memset(&p, 0, sizeof(p));
  p.zbin = zbin;
  p.round = round;
  p.quant = quant;
  p.quant_shift = quant_shift;
  p.round_fp = round_fp;
  p.quant_fp = quant_fp;
  for (i = 0; i < (int)(sizeof(k) / sizeof(k[0])); ++i) {
    for (s = 1; s <= SEEDS * 2; ++s) {
      krng r;
      int tx, n, j, range;
      tran_low_t qcoeff[1024], dqcoeff[1024];
      uint16_t eob = 0;
      krng_seed(&r, (uint32_t)s);
      tx = k[i].is32 ? 3 : krng_range(&r, 0, 2);
      n = 16 << (2 * tx);
      for (j = 0; j < 2; ++j) {
        const int d = j == 0 ? krng_range(&r, 8, 1336) : krng_range(&r, 8, 1828);
        const int zf = krng_range(&r, 64, 84);
        const int rf = krng_range(&r, 40, 64);
        const int rff = krng_range(&r, 40, 64);
        k_invert_quant(&quant[j], &quant_shift[j], d);
        quant_fp[j] = (int16_t)((1 << 16) / d);
        round_fp[j] = (int16_t)((rff * d) >> 7);
        zbin[j] = (int16_t)ROUND_POWER_OF_TWO(zf * d, 7);
        round[j] = (int16_t)((rf * d) >> 7);
        dequant[j] = (int16_t)d;
      }
      for (j = 2; j < 8; ++j) {
        quant[j] = quant[1];
        quant_shift[j] = quant_shift[1];
        quant_fp[j] = quant_fp[1];
        round_fp[j] = round_fp[1];
        zbin[j] = zbin[1];
        round[j] = round[1];
        dequant[j] = dequant[1];
      }
      range = kRanges[krng_range(&r, 0, 3)];
      memset(coeff, 0, sizeof(coeff));
      for (j = 0; j < n; ++j) {
        /* Mostly zeros near the end, as real residuals are. */
        const int keep = krng_range(&r, 0, n - 1) >= j / 2;
        const int v = krng_range(&r, -range, range);
        coeff[j] = (tran_low_t)(keep ? v : 0);
      }
      memset(qcoeff, 0x55, sizeof(qcoeff));
      memset(dqcoeff, 0x55, sizeof(dqcoeff));
      k[i].fn(coeff, n, &p, qcoeff, dqcoeff, dequant, &eob, &vp9_default_scan_orders[tx]);
      memcpy(outbuf, qcoeff, sizeof(tran_low_t) * n);
      memcpy(outbuf + sizeof(tran_low_t) * n, dqcoeff, sizeof(tran_low_t) * n);
      memcpy(outbuf + sizeof(tran_low_t) * n * 2, &eob, 2);
      sprintf(params, "seed=%d tx=%d eob=%d", s, tx, eob);
      kemit(out, "quant", k[i].name, params, outbuf, sizeof(tran_low_t) * n * 2 + 2);
      ++rows;
    }
  }
  return rows;
}

/* ------------------------------------------------------- sad/variance --- */

typedef unsigned int (*sad_fn)(const uint8_t *src_ptr, int src_stride, const uint8_t *ref_ptr,
                               int ref_stride);
typedef unsigned int (*sad_avg_fn)(const uint8_t *src_ptr, int src_stride,
                                   const uint8_t *ref_ptr, int ref_stride,
                                   const uint8_t *second_pred);
typedef void (*sad4d_fn)(const uint8_t *src_ptr, int src_stride, const uint8_t *const ref_array[4],
                         int ref_stride, uint32_t sad_array[4]);
typedef unsigned int (*var_fn)(const uint8_t *src_ptr, int src_stride, const uint8_t *ref_ptr,
                               int ref_stride, unsigned int *sse);
typedef uint32_t (*subvar_fn)(const uint8_t *src_ptr, int src_stride, int x_offset, int y_offset,
                              const uint8_t *ref_ptr, int ref_stride, uint32_t *sse);
typedef uint32_t (*subavg_fn)(const uint8_t *src_ptr, int src_stride, int x_offset, int y_offset,
                              const uint8_t *ref_ptr, int ref_stride, uint32_t *sse,
                              const uint8_t *second_pred);

typedef struct {
  const char *n;
  int w, h;
  sad_fn sad, sad_skip;
  sad_avg_fn sad_avg;
  sad4d_fn sad4d, sad_skip4d;
  var_fn var;
  subvar_fn subvar;
  subavg_fn subavg;
} blk_fns;

#define BLK(W, H)                                                                          \
  { #W "x" #H, W, H, vpx_sad##W##x##H##_c, vpx_sad_skip_##W##x##H##_c,                     \
    vpx_sad##W##x##H##_avg_c, vpx_sad##W##x##H##x4d_c, vpx_sad_skip_##W##x##H##x4d_c,      \
    vpx_variance##W##x##H##_c, vpx_sub_pixel_variance##W##x##H##_c,                        \
    vpx_sub_pixel_avg_variance##W##x##H##_c }

static const blk_fns kBlk[13] = {
  BLK(4, 4),   BLK(4, 8),   BLK(8, 4),   BLK(8, 8),   BLK(8, 16),  BLK(16, 8),  BLK(16, 16),
  BLK(16, 32), BLK(32, 16), BLK(32, 32), BLK(32, 64), BLK(64, 32), BLK(64, 64),
};

/* src: 80x80 (stride 80), ref: 128x128 (stride 128), pred: 64x64 contiguous. */
static void blk_inputs(krng *r, uint8_t *src, uint8_t *ref, uint8_t *pred) {
  const int kind = krng_range(r, 0, 2);
  int i;
  fill_u8(r, src, 80 * 80);
  if (kind == 0) {
    fill_u8(r, ref, 128 * 128);
  } else {
    /* ref close to src (around the offset the kernels read from). */
    const int amp = kind == 1 ? 3 : 20;
    for (i = 0; i < 128 * 128; ++i) {
      const int row = i / 128, col = i % 128;
      const int base = (row >= 8 && row < 88 && col >= 8 && col < 88)
                           ? src[(row - 8) * 80 + (col - 8)]
                           : 128;
      const int v = base + krng_range(r, -amp, amp);
      ref[i] = (uint8_t)(v < 0 ? 0 : v > 255 ? 255 : v);
    }
  }
  fill_u8(r, pred, 64 * 64);
}

static void put32(uint8_t *p, uint32_t v) { memcpy(p, &v, 4); }

static int run_blk(FILE *out) {
  static uint8_t src[80 * 80], ref[128 * 128], pred[64 * 64];
  char params[64];
  int i, s, rows = 0;
  for (i = 0; i < 13; ++i) {
    const blk_fns *b = &kBlk[i];
    char name[64];
    for (s = 1; s <= SEEDS; ++s) {
      krng r;
      uint8_t o[32];
      uint32_t sse = 0, v;
      const uint8_t *refs[4];
      uint32_t sads[4];
      int xo, yo;
      krng_seed(&r, (uint32_t)s);
      blk_inputs(&r, src, ref, pred);
      xo = krng_range(&r, 0, 7);
      yo = krng_range(&r, 0, 7);
      refs[0] = ref + 8 * 128 + 8;
      refs[1] = ref + 9 * 128 + 8;
      refs[2] = ref + 8 * 128 + 7;
      refs[3] = ref + 7 * 128 + 9;
      sprintf(params, "seed=%d xo=%d yo=%d", s, xo, yo);

      v = b->sad(src, 80, ref + 8 * 128 + 8, 128);
      put32(o, v);
      sprintf(name, "vpx_sad%s", b->n);
      kemit(out, "sad", name, params, o, 4);
      v = b->sad_skip(src, 80, ref + 8 * 128 + 8, 128);
      put32(o, v);
      sprintf(name, "vpx_sad_skip_%s", b->n);
      kemit(out, "sad", name, params, o, 4);
      v = b->sad_avg(src, 80, ref + 8 * 128 + 8, 128, pred);
      put32(o, v);
      sprintf(name, "vpx_sad%s_avg", b->n);
      kemit(out, "sad", name, params, o, 4);
      b->sad4d(src, 80, refs, 128, sads);
      memcpy(o, sads, 16);
      sprintf(name, "vpx_sad%sx4d", b->n);
      kemit(out, "sad", name, params, o, 16);
      b->sad_skip4d(src, 80, refs, 128, sads);
      memcpy(o, sads, 16);
      sprintf(name, "vpx_sad_skip_%sx4d", b->n);
      kemit(out, "sad", name, params, o, 16);

      v = b->var(src, 80, ref + 8 * 128 + 8, 128, &sse);
      put32(o, v);
      put32(o + 4, sse);
      sprintf(name, "vpx_variance%s", b->n);
      kemit(out, "var", name, params, o, 8);
      v = b->subvar(src, 80, xo, yo, ref + 8 * 128 + 8, 128, &sse);
      put32(o, v);
      put32(o + 4, sse);
      sprintf(name, "vpx_sub_pixel_variance%s", b->n);
      kemit(out, "var", name, params, o, 8);
      v = b->subavg(src, 80, xo, yo, ref + 8 * 128 + 8, 128, &sse, pred);
      put32(o, v);
      put32(o + 4, sse);
      sprintf(name, "vpx_sub_pixel_avg_variance%s", b->n);
      kemit(out, "var", name, params, o, 8);
      rows += 8;
    }
  }
  return rows;
}

static int run_var_misc(FILE *out) {
  static uint8_t src[80 * 80], ref[128 * 128], pred[64 * 64];
  static const struct {
    const char *name;
    var_fn fn;
  } mse[] = {
    { "vpx_mse16x16", vpx_mse16x16_c },
    { "vpx_mse16x8", vpx_mse16x8_c },
    { "vpx_mse8x16", vpx_mse8x16_c },
    { "vpx_mse8x8", vpx_mse8x8_c },
  };
  char params[64];
  int s, i, rows = 0;
  for (s = 1; s <= SEEDS; ++s) {
    krng r;
    uint8_t o[64 * 64];
    uint32_t sse = 0, v;
    int sum = 0;
    int16_t mb[256];
    int w, h;
    krng_seed(&r, (uint32_t)s);
    blk_inputs(&r, src, ref, pred);
    fill_i16(&r, mb, 256, -255, 255);
    w = kSizes[krng_range(&r, 0, 4)];
    h = kSizes[krng_range(&r, 0, 4)];
    sprintf(params, "seed=%d", s);
    for (i = 0; i < 4; ++i) {
      v = mse[i].fn(src, 80, ref + 8 * 128 + 8, 128, &sse);
      put32(o, v);
      put32(o + 4, sse);
      kemit(out, "var", mse[i].name, params, o, 8);
    }
    vpx_get8x8var_c(src, 80, ref + 8 * 128 + 8, 128, &sse, &sum);
    put32(o, sse);
    put32(o + 4, (uint32_t)sum);
    kemit(out, "var", "vpx_get8x8var", params, o, 8);
    vpx_get16x16var_c(src, 80, ref + 8 * 128 + 8, 128, &sse, &sum);
    put32(o, sse);
    put32(o + 4, (uint32_t)sum);
    kemit(out, "var", "vpx_get16x16var", params, o, 8);
    v = vpx_get4x4sse_cs_c(src, 80, ref + 8 * 128 + 8, 128);
    put32(o, v);
    kemit(out, "var", "vpx_get4x4sse_cs", params, o, 4);
    v = vpx_get_mb_ss_c(mb);
    put32(o, v);
    kemit(out, "var", "vpx_get_mb_ss", params, o, 4);
    memset(o, 0, sizeof(o));
    vpx_comp_avg_pred_c(o, pred, w, h, ref + 8 * 128 + 8, 128);
    sprintf(params, "seed=%d w=%d h=%d", s, w, h);
    kemit(out, "var", "vpx_comp_avg_pred", params, o, sizeof(o));
    rows += 9;
  }
  return rows;
}

/* ----------------------------------------------------------- avg/misc --- */

static int run_avg(FILE *out) {
  static uint8_t src[80 * 80], ref[128 * 128], pred[64 * 64];
  char params[96];
  int s, rows = 0;
  for (s = 1; s <= SEEDS; ++s) {
    krng r;
    static int16_t diff[64 * 64], coeff[1024], coeff2[1024];
    static int16_t diffout[64 * 64];
    uint8_t o[16];
    int mn, mx, len, bwl, ph, pw, rows_, cols_, ss, bs;
    int16_t hbuf[16], vec_ref[64], vec_src[64];
    int64_t e, ssz;
    uint64_t u;
    uint32_t v;
    krng_seed(&r, (uint32_t)s);
    blk_inputs(&r, src, ref, pred);
    fill_i16(&r, diff, 64 * 64, -255, 255);
    fill_i16(&r, coeff, 1024, -2000, 2000);
    fill_i16(&r, coeff2, 1024, -2000, 2000);
    fill_i16(&r, vec_ref, 64, -2000, 2000);
    fill_i16(&r, vec_src, 64, -2000, 2000);
    len = 16 << (2 * krng_range(&r, 0, 3));
    bwl = krng_range(&r, 2, 4);
    ph = kSizes[krng_range(&r, 2, 4)];
    pw = kSizes[krng_range(&r, 2, 4)];
    rows_ = kSizes[krng_range(&r, 0, 4)];
    cols_ = kSizes[krng_range(&r, 0, 4)];
    ss = kSizes[krng_range(&r, 0, 4)];
    bs = 16 << (2 * krng_range(&r, 0, 3));
    sprintf(params, "seed=%d len=%d bwl=%d ph=%d pw=%d rows=%d cols=%d ss=%d bs=%d", s, len, bwl,
            ph, pw, rows_, cols_, ss, bs);

    v = vpx_avg_4x4_c(src, 80);
    put32(o, v);
    kemit(out, "avg", "vpx_avg_4x4", params, o, 4);
    v = vpx_avg_8x8_c(src, 80);
    put32(o, v);
    kemit(out, "avg", "vpx_avg_8x8", params, o, 4);
    vpx_minmax_8x8_c(src, 80, ref + 8 * 128 + 8, 128, &mn, &mx);
    put32(o, (uint32_t)mn);
    put32(o + 4, (uint32_t)mx);
    kemit(out, "avg", "vpx_minmax_8x8", params, o, 8);
    {
      static int16_t hc[1024];
      memset(hc, 0, sizeof(hc));
      vpx_hadamard_8x8_c(diff, 64, hc);
      kemit(out, "avg", "vpx_hadamard_8x8", params, hc, sizeof(hc));
      memset(hc, 0, sizeof(hc));
      vpx_hadamard_16x16_c(diff, 64, hc);
      kemit(out, "avg", "vpx_hadamard_16x16", params, hc, sizeof(hc));
      memset(hc, 0, sizeof(hc));
      vpx_hadamard_32x32_c(diff, 64, hc);
      kemit(out, "avg", "vpx_hadamard_32x32", params, hc, sizeof(hc));
    }
    v = (uint32_t)vpx_satd_c(coeff, len);
    put32(o, v);
    kemit(out, "avg", "vpx_satd", params, o, 4);
    memset(hbuf, 0, sizeof(hbuf));
    vpx_int_pro_row_c(hbuf, ref + 8 * 128 + 8, 128, ph);
    kemit(out, "avg", "vpx_int_pro_row", params, hbuf, sizeof(hbuf));
    {
      const int16_t c = vpx_int_pro_col_c(ref + 8 * 128 + 8, pw);
      kemit(out, "avg", "vpx_int_pro_col", params, &c, 2);
    }
    v = (uint32_t)vpx_vector_var_c(vec_ref, vec_src, bwl);
    put32(o, v);
    kemit(out, "avg", "vpx_vector_var", params, o, 4);
    memset(diffout, 0, sizeof(diffout));
    vpx_subtract_block_c(rows_, cols_, diffout, 64, src, 80, pred, 64);
    kemit(out, "avg", "vpx_subtract_block", params, diffout, sizeof(diffout));
    u = vpx_sum_squares_2d_i16_c(diff, 64, ss);
    kemit(out, "avg", "vpx_sum_squares_2d_i16", params, &u, 8);
    e = vpx_sse_c(src, 80, ref + 8 * 128 + 8, 128, cols_, rows_);
    kemit(out, "avg", "vpx_sse", params, &e, 8);
    ssz = 0;
    e = vp9_block_error_c(coeff, coeff2, bs, &ssz);
    {
      int64_t eo[2];
      eo[0] = e;
      eo[1] = ssz;
      kemit(out, "avg", "vp9_block_error", params, eo, 16);
    }
    e = vp9_block_error_fp_c(coeff, coeff2, bs);
    kemit(out, "avg", "vp9_block_error_fp", params, &e, 8);
    rows += 15;
  }
  return rows;
}

int kernels_dsp_encoder(FILE *out) {
  int rows = 0;
  rows += run_fdct(out);
  rows += run_quant(out);
  rows += run_blk(out);
  rows += run_var_misc(out);
  rows += run_avg(out);
  return rows;
}
