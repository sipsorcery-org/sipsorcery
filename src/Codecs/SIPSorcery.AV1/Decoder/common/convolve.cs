//-----------------------------------------------------------------------------
// Filename: convolve.cs
//
// Description: Port of:
//  - av1/common/convolve.h
//  - av1/common/convolve.c
// libaom commit d03d2c63a.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libaom LICENSE (BSD 2-Clause) and PATENTS
// files, reproduced in LIBAOM_LICENSE and LIBAOM_PATENTS.
//-----------------------------------------------------------------------------

/*
 * Copyright (c) 2016, Alliance for Open Media. All rights reserved.
 *
 * This source code is subject to the terms of the BSD 2 Clause License and
 * the Alliance for Open Media Patent License 1.0. If the BSD 2 Clause License
 * was not distributed with this source code in the LICENSE file, you can
 * obtain it at www.aomedia.org/license/software. If the Alliance for Open
 * Media Patent License 1.0 was not distributed with this source code in the
 * PATENTS file, you can obtain it at www.aomedia.org/license/patent.
 */

#nullable disable

namespace SIPSorcery.AV1;

internal static unsafe partial class convolve
{
    // ---- convolve.h ----



    internal const int ROUND0_BITS = 3;
    internal const int COMPOUND_ROUND1_BITS = 7;
    internal const int WIENER_ROUND0_BITS = 3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ConvolveParams get_conv_params_no_round(int cmp_index, int plane, CONV_BUF_TYPE* dst, int dst_stride, int is_compound, int bd)
    {
  ConvolveParams conv_params; Unsafe.SkipInit(out conv_params);
  Debug.Assert(IMPLIES((cmp_index != 0), (is_compound != 0)));

  conv_params.is_compound = is_compound;
  conv_params.use_dist_wtd_comp_avg = 0;
  conv_params.round_0 = ROUND0_BITS;
  conv_params.round_1 = (is_compound != 0) ? COMPOUND_ROUND1_BITS
                                    : 2 * FILTER_BITS - conv_params.round_0;
  _ = bd;
  // TODO(yunqing): The following dst should only be valid while
  // is_compound = 1;
  conv_params.dst = dst;
  conv_params.dst_stride = dst_stride;
  conv_params.plane = plane;

  // By default, set do average to 1 if this is the second single prediction
  // in a compound mode.
  conv_params.do_average = cmp_index;
  return conv_params;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ConvolveParams get_conv_params(int do_average, int plane, int bd)
    {
  return get_conv_params_no_round(do_average, plane, null, 0, 0, bd);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static WienerConvolveParams get_conv_params_wiener(int bd)
    {
  WienerConvolveParams conv_params;
  conv_params.round_0 = WIENER_ROUND0_BITS;
  conv_params.round_1 = 2 * FILTER_BITS - conv_params.round_0;
  int intbufrange = bd + FILTER_BITS - conv_params.round_0 + 2;
  Debug.Assert(IMPLIES(bd < 12, intbufrange <= 16));
  if (intbufrange > 16) {
    conv_params.round_0 += intbufrange - 16;
    conv_params.round_1 -= intbufrange - 16;
  }
  return conv_params;
}

    // ---- convolve.c ----

    internal static void av1_convolve_horiz_rs_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, int16_t* x_filters, int x0_qn, int x_step_qn)
    {
  src -= UPSCALE_NORMATIVE_TAPS / 2 - 1;
  for (int y = 0; y < h; ++y) {
    int x_qn = x0_qn;
    for (int x = 0; x < w; ++x) {
      uint8_t* src_x = &src[x_qn >> RS_SCALE_SUBPEL_BITS];
      int x_filter_idx = (x_qn & RS_SCALE_SUBPEL_MASK) >> RS_SCALE_EXTRA_BITS;
      Debug.Assert(x_filter_idx <= RS_SUBPEL_MASK);
      int16_t* x_filter = &x_filters[x_filter_idx * UPSCALE_NORMATIVE_TAPS];
      int sum = 0;
      for (int k = 0; k < UPSCALE_NORMATIVE_TAPS; ++k)
        sum += src_x[k] * x_filter[k];
      dst[x] = clip_pixel(ROUND_POWER_OF_TWO(sum, FILTER_BITS));
      x_qn += x_step_qn;
    }
    src += src_stride;
    dst += dst_stride;
  }
}

    internal static void av1_convolve_2d_sr_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int subpel_y_qn, ConvolveParams* conv_params)
    {
  int16_t* im_block = stackalloc int16_t[(MAX_SB_SIZE+MAX_FILTER_TAP-1)*MAX_SB_SIZE];
  int im_h = h + filter_params_y->taps - 1;
  int im_stride = w;
  Debug.Assert(w <= MAX_SB_SIZE && h <= MAX_SB_SIZE);
  int fo_vert = filter_params_y->taps / 2 - 1;
  int fo_horiz = filter_params_x->taps / 2 - 1;
  int bd = 8;
  int bits = FILTER_BITS * 2 - conv_params->round_0 - conv_params->round_1;

  // horizontal filter
  uint8_t* src_horiz = src - fo_vert * src_stride;
  int16_t* x_filter = av1_get_interp_filter_subpel_kernel(
      filter_params_x, subpel_x_qn & SUBPEL_MASK);
  for (int y = 0; y < im_h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t sum = (1 << (bd + FILTER_BITS - 1));
      for (int k = 0; k < filter_params_x->taps; ++k) {
        sum += x_filter[k] * src_horiz[y * src_stride + x - fo_horiz + k];
      }

      // TODO(aomedia:3393): for 12-tap filter, in extreme cases, the result can
      // be beyond the following range. For better prediction, a clamping can be
      // added for 12 tap filter to ensure the horizontal filtering result is
      // within 16 bit. The same applies to the vertical filtering.
      Debug.Assert(filter_params_x->taps > 8 ||
             (0 <= sum && sum < (1 << (bd + FILTER_BITS + 1))));
      im_block[y * im_stride + x] =
          (int16_t)ROUND_POWER_OF_TWO(sum, conv_params->round_0);
    }
  }

  // vertical filter
  int16_t* src_vert = im_block + fo_vert * im_stride;
  int16_t* y_filter = av1_get_interp_filter_subpel_kernel(
      filter_params_y, subpel_y_qn & SUBPEL_MASK);
  int offset_bits = bd + 2 * FILTER_BITS - conv_params->round_0;
  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t sum = 1 << offset_bits;
      for (int k = 0; k < filter_params_y->taps; ++k) {
        sum += y_filter[k] * src_vert[(y - fo_vert + k) * im_stride + x];
      }
      Debug.Assert(filter_params_y->taps > 8 ||
             (0 <= sum && sum < (1 << (offset_bits + 2))));
      int16_t res = (short)(ROUND_POWER_OF_TWO(sum, conv_params->round_1) -
                    ((1 << (offset_bits - conv_params->round_1)) +
                     (1 << (offset_bits - conv_params->round_1 - 1))));
      dst[y * dst_stride + x] = clip_pixel(ROUND_POWER_OF_TWO(res, bits));
    }
  }
}

    internal static void av1_convolve_y_sr_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_y, int subpel_y_qn)
    {
  int fo_vert = filter_params_y->taps / 2 - 1;

  // vertical filter
  int16_t* y_filter = av1_get_interp_filter_subpel_kernel(
      filter_params_y, subpel_y_qn & SUBPEL_MASK);
  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t res = 0;
      for (int k = 0; k < filter_params_y->taps; ++k) {
        res += y_filter[k] * src[(y - fo_vert + k) * src_stride + x];
      }
      dst[y * dst_stride + x] =
          clip_pixel(ROUND_POWER_OF_TWO(res, FILTER_BITS));
    }
  }
}

    internal static void av1_convolve_x_sr_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, int subpel_x_qn, ConvolveParams* conv_params)
    {
  int fo_horiz = filter_params_x->taps / 2 - 1;
  int bits = FILTER_BITS - conv_params->round_0;

  Debug.Assert(bits >= 0);
  Debug.Assert((FILTER_BITS - conv_params->round_1) >= 0 ||
         ((conv_params->round_0 + conv_params->round_1) == 2 * FILTER_BITS));

  // horizontal filter
  int16_t* x_filter = av1_get_interp_filter_subpel_kernel(
      filter_params_x, subpel_x_qn & SUBPEL_MASK);

  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t res = 0;
      for (int k = 0; k < filter_params_x->taps; ++k) {
        res += x_filter[k] * src[y * src_stride + x - fo_horiz + k];
      }
      res = ROUND_POWER_OF_TWO(res, conv_params->round_0);
      dst[y * dst_stride + x] = clip_pixel(ROUND_POWER_OF_TWO(res, bits));
    }
  }
}

    // This function is exactly the same as av1_convolve_2d_sr_c, and is an
    // optimized version for intrabc. Use the following 2-tap filter:
    // DECLARE_ALIGNED(256, static const int16_t,
    //                 av1_intrabc_bilinear_filter[2 * SUBPEL_SHIFTS]) = {
    //   128, 0,  0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    //   64,  64, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
    // };
    internal static void av1_convolve_2d_sr_intrabc_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int subpel_y_qn, ConvolveParams* conv_params)
    {
  Debug.Assert(subpel_x_qn == 8);
  Debug.Assert(subpel_y_qn == 8);
  Debug.Assert(filter_params_x->taps == 2 && filter_params_y->taps == 2);
  Debug.Assert((conv_params->round_0 + conv_params->round_1) == 2 * FILTER_BITS);
  _ = filter_params_x;
  _ = subpel_x_qn;
  _ = filter_params_y;
  _ = subpel_y_qn;
  _ = conv_params;

  int16_t* im_block = stackalloc int16_t[(MAX_SB_SIZE+MAX_FILTER_TAP-1)*MAX_SB_SIZE];
  int im_h = h + 1;
  int im_stride = w;
  Debug.Assert(w <= MAX_SB_SIZE && h <= MAX_SB_SIZE);
  int bd = 8;

  // horizontal filter
  // explicitly operate for subpel_x_qn = 8.
  int16_t* im = im_block;
  for (int y = 0; y < im_h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t sum = (1 << bd) + src[x] + src[x + 1];
      Debug.Assert(0 <= sum && sum < (1 << (bd + 2)));
      im[x] = (short)sum;
    }
    src += src_stride;
    im += im_stride;
  }

  // vertical filter
  // explicitly operate for subpel_y_qn = 8.
  int16_t* src_vert = im_block;
  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t sum = (1 << (bd + 2)) + src_vert[x] + src_vert[im_stride + x];
      Debug.Assert(0 <= sum && sum < (1 << (bd + 4)));
      int16_t res = (short)(ROUND_POWER_OF_TWO(sum, 2) - ((1 << bd) + (1 << (bd - 1))));
      dst[x] = clip_pixel(res);
    }
    src_vert += im_stride;
    dst += dst_stride;
  }
}

    // This function is exactly the same as av1_convolve_y_sr_c, and is an
    // optimized version for intrabc.
    internal static void av1_convolve_y_sr_intrabc_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_y, int subpel_y_qn)
    {
  Debug.Assert(subpel_y_qn == 8);
  Debug.Assert(filter_params_y->taps == 2);
  _ = filter_params_y;
  _ = subpel_y_qn;

  // vertical filter
  // explicitly operate for subpel_y_qn = 8.
  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t res = src[x] + src[src_stride + x];
      dst[x] = clip_pixel(ROUND_POWER_OF_TWO(res, 1));
    }
    src += src_stride;
    dst += dst_stride;
  }
}

    // This function is exactly the same as av1_convolve_x_sr_c, and is an
    // optimized version for intrabc.
    internal static void av1_convolve_x_sr_intrabc_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, int subpel_x_qn, ConvolveParams* conv_params)
    {
  Debug.Assert(subpel_x_qn == 8);
  Debug.Assert(filter_params_x->taps == 2);
  Debug.Assert((conv_params->round_0 + conv_params->round_1) == 2 * FILTER_BITS);
  _ = filter_params_x;
  _ = subpel_x_qn;
  _ = conv_params;

  // horizontal filter
  // explicitly operate for subpel_x_qn = 8.
  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t res = src[x] + src[x + 1];
      dst[x] = clip_pixel(ROUND_POWER_OF_TWO(res, 1));
    }
    src += src_stride;
    dst += dst_stride;
  }
}

    internal static void av1_dist_wtd_convolve_2d_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int subpel_y_qn, ConvolveParams* conv_params)
    {
  CONV_BUF_TYPE* dst16 = conv_params->dst;
  int dst16_stride = conv_params->dst_stride;
  int16_t* im_block = stackalloc int16_t[(MAX_SB_SIZE+MAX_FILTER_TAP-1)*MAX_SB_SIZE];
  int im_h = h + filter_params_y->taps - 1;
  int im_stride = w;
  int fo_vert = filter_params_y->taps / 2 - 1;
  int fo_horiz = filter_params_x->taps / 2 - 1;
  int bd = 8;
  int round_bits = 2 * FILTER_BITS - conv_params->round_0 - conv_params->round_1;

  // horizontal filter
  uint8_t* src_horiz = src - fo_vert * src_stride;
  int16_t* x_filter = av1_get_interp_filter_subpel_kernel(
      filter_params_x, subpel_x_qn & SUBPEL_MASK);
  for (int y = 0; y < im_h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t sum = (1 << (bd + FILTER_BITS - 1));
      for (int k = 0; k < filter_params_x->taps; ++k) {
        sum += x_filter[k] * src_horiz[y * src_stride + x - fo_horiz + k];
      }
      Debug.Assert(filter_params_x->taps > 8 ||
             (0 <= sum && sum < (1 << (bd + FILTER_BITS + 1))));
      im_block[y * im_stride + x] =
          (int16_t)ROUND_POWER_OF_TWO(sum, conv_params->round_0);
    }
  }

  // vertical filter
  int16_t* src_vert = im_block + fo_vert * im_stride;
  int16_t* y_filter = av1_get_interp_filter_subpel_kernel(
      filter_params_y, subpel_y_qn & SUBPEL_MASK);
  int offset_bits = bd + 2 * FILTER_BITS - conv_params->round_0;
  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t sum = 1 << offset_bits;
      for (int k = 0; k < filter_params_y->taps; ++k) {
        sum += y_filter[k] * src_vert[(y - fo_vert + k) * im_stride + x];
      }
      Debug.Assert(filter_params_y->taps > 8 ||
             (0 <= sum && sum < (1 << (offset_bits + 2))));
      CONV_BUF_TYPE res = (ushort)(ROUND_POWER_OF_TWO(sum, conv_params->round_1));
      if ((conv_params->do_average) != 0) {
        int32_t tmp = dst16[y * dst16_stride + x];
        if ((conv_params->use_dist_wtd_comp_avg) != 0) {
          tmp = tmp * conv_params->fwd_offset + res * conv_params->bck_offset;
          tmp = tmp >> DIST_PRECISION_BITS;
        } else {
          tmp += res;
          tmp = tmp >> 1;
        }
        tmp -= (1 << (offset_bits - conv_params->round_1)) +
               (1 << (offset_bits - conv_params->round_1 - 1));
        dst[y * dst_stride + x] =
            clip_pixel(ROUND_POWER_OF_TWO(tmp, round_bits));
      } else {
        dst16[y * dst16_stride + x] = res;
      }
    }
  }
}

    internal static void av1_dist_wtd_convolve_y_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_y, int subpel_y_qn, ConvolveParams* conv_params)
    {
  CONV_BUF_TYPE* dst16 = conv_params->dst;
  int dst16_stride = conv_params->dst_stride;
  int fo_vert = filter_params_y->taps / 2 - 1;
  int bits = FILTER_BITS - conv_params->round_0;
  int bd = 8;
  int offset_bits = bd + 2 * FILTER_BITS - conv_params->round_0;
  int round_offset = (1 << (offset_bits - conv_params->round_1)) +
                           (1 << (offset_bits - conv_params->round_1 - 1));
  int round_bits = 2 * FILTER_BITS - conv_params->round_0 - conv_params->round_1;

  // vertical filter
  int16_t* y_filter = av1_get_interp_filter_subpel_kernel(
      filter_params_y, subpel_y_qn & SUBPEL_MASK);
  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t res = 0;
      for (int k = 0; k < filter_params_y->taps; ++k) {
        res += y_filter[k] * src[(y - fo_vert + k) * src_stride + x];
      }
      res *= (1 << bits);
      res = ROUND_POWER_OF_TWO(res, conv_params->round_1) + round_offset;

      if ((conv_params->do_average) != 0) {
        int32_t tmp = dst16[y * dst16_stride + x];
        if ((conv_params->use_dist_wtd_comp_avg) != 0) {
          tmp = tmp * conv_params->fwd_offset + res * conv_params->bck_offset;
          tmp = tmp >> DIST_PRECISION_BITS;
        } else {
          tmp += res;
          tmp = tmp >> 1;
        }
        tmp -= round_offset;
        dst[y * dst_stride + x] =
            clip_pixel(ROUND_POWER_OF_TWO(tmp, round_bits));
      } else {
        dst16[y * dst16_stride + x] = (ushort)res;
      }
    }
  }
}

    internal static void av1_dist_wtd_convolve_x_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, int subpel_x_qn, ConvolveParams* conv_params)
    {
  CONV_BUF_TYPE* dst16 = conv_params->dst;
  int dst16_stride = conv_params->dst_stride;
  int fo_horiz = filter_params_x->taps / 2 - 1;
  int bits = FILTER_BITS - conv_params->round_1;
  int bd = 8;
  int offset_bits = bd + 2 * FILTER_BITS - conv_params->round_0;
  int round_offset = (1 << (offset_bits - conv_params->round_1)) +
                           (1 << (offset_bits - conv_params->round_1 - 1));
  int round_bits = 2 * FILTER_BITS - conv_params->round_0 - conv_params->round_1;

  // horizontal filter
  int16_t* x_filter = av1_get_interp_filter_subpel_kernel(
      filter_params_x, subpel_x_qn & SUBPEL_MASK);
  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      int32_t res = 0;
      for (int k = 0; k < filter_params_x->taps; ++k) {
        res += x_filter[k] * src[y * src_stride + x - fo_horiz + k];
      }
      res = (1 << bits) * ROUND_POWER_OF_TWO(res, conv_params->round_0);
      res += round_offset;

      if ((conv_params->do_average) != 0) {
        int32_t tmp = dst16[y * dst16_stride + x];
        if ((conv_params->use_dist_wtd_comp_avg) != 0) {
          tmp = tmp * conv_params->fwd_offset + res * conv_params->bck_offset;
          tmp = tmp >> DIST_PRECISION_BITS;
        } else {
          tmp += res;
          tmp = tmp >> 1;
        }
        tmp -= round_offset;
        dst[y * dst_stride + x] =
            clip_pixel(ROUND_POWER_OF_TWO(tmp, round_bits));
      } else {
        dst16[y * dst16_stride + x] = (ushort)res;
      }
    }
  }
}

    internal static void av1_dist_wtd_convolve_2d_copy_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, ConvolveParams* conv_params)
    {
  CONV_BUF_TYPE* dst16 = conv_params->dst;
  int dst16_stride = conv_params->dst_stride;
  int bits = FILTER_BITS * 2 - conv_params->round_1 - conv_params->round_0;
  int bd = 8;
  int offset_bits = bd + 2 * FILTER_BITS - conv_params->round_0;
  int round_offset = (1 << (offset_bits - conv_params->round_1)) +
                           (1 << (offset_bits - conv_params->round_1 - 1));

  for (int y = 0; y < h; ++y) {
    for (int x = 0; x < w; ++x) {
      CONV_BUF_TYPE res = (ushort)(src[y * src_stride + x] << bits);
      res += unchecked((ushort)round_offset);

      if ((conv_params->do_average) != 0) {
        int32_t tmp = dst16[y * dst16_stride + x];
        if ((conv_params->use_dist_wtd_comp_avg) != 0) {
          tmp = tmp * conv_params->fwd_offset + res * conv_params->bck_offset;
          tmp = tmp >> DIST_PRECISION_BITS;
        } else {
          tmp += res;
          tmp = tmp >> 1;
        }
        tmp -= round_offset;
        dst[y * dst_stride + x] = clip_pixel(ROUND_POWER_OF_TWO(tmp, bits));
      } else {
        dst16[y * dst16_stride + x] = res;
      }
    }
  }
}

    internal static void av1_convolve_2d_scale_c(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int x_step_qn, int subpel_y_qn, int y_step_qn, ConvolveParams* conv_params)
    {
  int16_t* im_block = stackalloc int16_t[(2*MAX_SB_SIZE+MAX_FILTER_TAP)*MAX_SB_SIZE];
  int im_h = (((h - 1) * y_step_qn + subpel_y_qn) >> SCALE_SUBPEL_BITS) +
             filter_params_y->taps;
  CONV_BUF_TYPE* dst16 = conv_params->dst;
  int dst16_stride = conv_params->dst_stride;
  int bits = FILTER_BITS * 2 - conv_params->round_0 - conv_params->round_1;
  Debug.Assert(bits >= 0);
  int im_stride = w;
  int fo_vert = filter_params_y->taps / 2 - 1;
  int fo_horiz = filter_params_x->taps / 2 - 1;
  int bd = 8;

  // horizontal filter
  uint8_t* src_horiz = src - fo_vert * src_stride;
  for (int y = 0; y < im_h; ++y) {
    int x_qn = subpel_x_qn;
    for (int x = 0; x < w; ++x, x_qn += x_step_qn) {
      uint8_t* src_x = &src_horiz[(x_qn >> SCALE_SUBPEL_BITS)];
      int x_filter_idx = (x_qn & SCALE_SUBPEL_MASK) >> SCALE_EXTRA_BITS;
      Debug.Assert(x_filter_idx < SUBPEL_SHIFTS);
      int16_t* x_filter = av1_get_interp_filter_subpel_kernel(filter_params_x, x_filter_idx);
      int32_t sum = (1 << (bd + FILTER_BITS - 1));
      for (int k = 0; k < filter_params_x->taps; ++k) {
        sum += x_filter[k] * src_x[k - fo_horiz];
      }
      Debug.Assert(filter_params_x->taps > 8 ||
             (0 <= sum && sum < (1 << (bd + FILTER_BITS + 1))));
      im_block[y * im_stride + x] =
          (int16_t)ROUND_POWER_OF_TWO(sum, conv_params->round_0);
    }
    src_horiz += src_stride;
  }

  // vertical filter
  int16_t* src_vert = im_block + fo_vert * im_stride;
  int offset_bits = bd + 2 * FILTER_BITS - conv_params->round_0;
  for (int x = 0; x < w; ++x) {
    int y_qn = subpel_y_qn;
    for (int y = 0; y < h; ++y, y_qn += y_step_qn) {
      int16_t* src_y = &src_vert[(y_qn >> SCALE_SUBPEL_BITS) * im_stride];
      int y_filter_idx = (y_qn & SCALE_SUBPEL_MASK) >> SCALE_EXTRA_BITS;
      Debug.Assert(y_filter_idx < SUBPEL_SHIFTS);
      int16_t* y_filter = av1_get_interp_filter_subpel_kernel(filter_params_y, y_filter_idx);
      int32_t sum = 1 << offset_bits;
      for (int k = 0; k < filter_params_y->taps; ++k) {
        sum += y_filter[k] * src_y[(k - fo_vert) * im_stride];
      }
      Debug.Assert(filter_params_y->taps > 8 ||
             (0 <= sum && sum < (1 << (offset_bits + 2))));
      CONV_BUF_TYPE res = (ushort)(ROUND_POWER_OF_TWO(sum, conv_params->round_1));
      if ((conv_params->is_compound) != 0) {
        if ((conv_params->do_average) != 0) {
          int32_t tmp = dst16[y * dst16_stride + x];
          if ((conv_params->use_dist_wtd_comp_avg) != 0) {
            tmp = tmp * conv_params->fwd_offset + res * conv_params->bck_offset;
            tmp = tmp >> DIST_PRECISION_BITS;
          } else {
            tmp += res;
            tmp = tmp >> 1;
          }
          /* Subtract round offset and convolve round */
          tmp = tmp - ((1 << (offset_bits - conv_params->round_1)) +
                       (1 << (offset_bits - conv_params->round_1 - 1)));
          dst[y * dst_stride + x] = clip_pixel(ROUND_POWER_OF_TWO(tmp, bits));
        } else {
          dst16[y * dst16_stride + x] = res;
        }
      } else {
        /* Subtract round offset and convolve round */
        int32_t tmp = res - ((1 << (offset_bits - conv_params->round_1)) +
                             (1 << (offset_bits - conv_params->round_1 - 1)));
        dst[y * dst_stride + x] = clip_pixel(ROUND_POWER_OF_TWO(tmp, bits));
      }
    }
    src_vert++;
  }
}

    private static void convolve_2d_scale_wrapper(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int x_step_qn, int subpel_y_qn, int y_step_qn, ConvolveParams* conv_params)
    {
  if ((conv_params->is_compound) != 0) {
    Debug.Assert(conv_params->dst != null);
  }
  av1_convolve_2d_scale_simd(src, src_stride, dst, dst_stride, w, h, filter_params_x,
                        filter_params_y, subpel_x_qn, x_step_qn, subpel_y_qn,
                        y_step_qn, conv_params);
}

    private static void convolve_2d_facade_compound(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int subpel_y_qn, ConvolveParams* conv_params)
    {
  bool need_x = subpel_x_qn != 0;
  bool need_y = subpel_y_qn != 0;
  if (!need_x && !need_y) {
    av1_dist_wtd_convolve_2d_copy_simd(src, src_stride, dst, dst_stride, w, h,
                                  conv_params);
  } else if (need_x && !need_y) {
    av1_dist_wtd_convolve_x_simd(src, src_stride, dst, dst_stride, w, h,
                            filter_params_x, subpel_x_qn, conv_params);
  } else if (!need_x && need_y) {
    av1_dist_wtd_convolve_y_simd(src, src_stride, dst, dst_stride, w, h,
                            filter_params_y, subpel_y_qn, conv_params);
  } else {
    Debug.Assert(need_y && need_x);
    av1_dist_wtd_convolve_2d_simd(src, src_stride, dst, dst_stride, w, h,
                             filter_params_x, filter_params_y, subpel_x_qn,
                             subpel_y_qn, conv_params);
  }
}

    private static void convolve_2d_facade_single(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int subpel_y_qn, ConvolveParams* conv_params)
    {
  bool need_x = subpel_x_qn != 0;
  bool need_y = subpel_y_qn != 0;
  if (!need_x && !need_y) {
    aom_convolve_copy_c(src, src_stride, dst, dst_stride, w, h);
  } else if (need_x && !need_y) {
    av1_convolve_x_sr_simd(src, src_stride, dst, dst_stride, w, h, filter_params_x,
                      subpel_x_qn, conv_params);
  } else if (!need_x && need_y) {
    av1_convolve_y_sr_simd(src, src_stride, dst, dst_stride, w, h, filter_params_y,
                      subpel_y_qn);
  } else {
    Debug.Assert(need_x && need_y);
    av1_convolve_2d_sr_simd(src, src_stride, dst, dst_stride, w, h, filter_params_x,
                       filter_params_y, subpel_x_qn, subpel_y_qn, conv_params);
  }
}

    internal static void av1_convolve_2d_facade(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams** interp_filters, int subpel_x_qn, int x_step_q4, int subpel_y_qn, int y_step_q4, int scaled, ConvolveParams* conv_params)
    {
  _ = x_step_q4;
  _ = y_step_q4;
  _ = dst;
  _ = dst_stride;

  InterpFilterParams* filter_params_x = interp_filters[0];
  InterpFilterParams* filter_params_y = interp_filters[1];

  // TODO(jingning, yunqing): Add SIMD support to 2-tap filter case.
  // 2-tap filter indicates that it is for IntraBC.
  if (filter_params_x->taps == 2 || filter_params_y->taps == 2) {
    Debug.Assert(filter_params_x->taps == 2 && filter_params_y->taps == 2);
    Debug.Assert(scaled == 0);
    if ((subpel_x_qn != 0) && (subpel_y_qn != 0)) {
      av1_convolve_2d_sr_intrabc_c(src, src_stride, dst, dst_stride, w, h,
                                 filter_params_x, filter_params_y, subpel_x_qn,
                                 subpel_y_qn, conv_params);
      return;
    } else if (subpel_x_qn != 0) {
      av1_convolve_x_sr_intrabc_c(src, src_stride, dst, dst_stride, w, h,
                                filter_params_x, subpel_x_qn, conv_params);
      return;
    } else if (subpel_y_qn != 0) {
      av1_convolve_y_sr_intrabc_c(src, src_stride, dst, dst_stride, w, h,
                                filter_params_y, subpel_y_qn);
      return;
    }
  }

  if (scaled != 0) {
    convolve_2d_scale_wrapper(src, src_stride, dst, dst_stride, w, h,
                              filter_params_x, filter_params_y, subpel_x_qn,
                              x_step_q4, subpel_y_qn, y_step_q4, conv_params);
  } else if ((conv_params->is_compound) != 0) {
    convolve_2d_facade_compound(src, src_stride, dst, dst_stride, w, h,
                                filter_params_x, filter_params_y, subpel_x_qn,
                                subpel_y_qn, conv_params);
  } else {
    convolve_2d_facade_single(src, src_stride, dst, dst_stride, w, h,
                              filter_params_x, filter_params_y, subpel_x_qn,
                              subpel_y_qn, conv_params);
  }
}

    // Note: Fixed size intermediate buffers, place limits on parameters
    // of some functions. 2d filtering proceeds in 2 steps:
    //   (1) Interpolate horizontally into an intermediate buffer, temp.
    //   (2) Interpolate temp vertically to derive the sub-pixel result.
    // Deriving the maximum number of rows in the temp buffer (135):
    // --Smallest scaling factor is x1/2 ==> y_step_q4 = 32 (Normative).
    // --Largest block size is 128x128 pixels.
    // --128 rows in the downscaled frame span a distance of (128 - 1) * 32 in the
    //   original frame (in 1/16th pixel units).
    // --Must round-up because block may be located at sub-pixel position.
    // --Require an additional SUBPEL_TAPS rows for the 8-tap filter tails.
    // --((128 - 1) * 32 + 15) >> 4 + 8 = 263.
    private const int WIENER_MAX_EXT_SIZE = 263;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int horz_scalar_product(uint8_t* a, int16_t* b)
    {
  int sum = 0;
  for (int k = 0; k < SUBPEL_TAPS; ++k) sum += a[k] * b[k];
  return sum;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int highbd_vert_scalar_product(uint16_t* a, ptrdiff_t a_stride, int16_t* b)
    {
  int sum = 0;
  for (int k = 0; k < SUBPEL_TAPS; ++k) sum += a[k * a_stride] * b[k];
  return sum;
}

    private static InterpKernel* get_filter_base(int16_t* filter)
    {
  // NOTE: This assumes that the filter table is 256-byte aligned.
  // TODO(agrange) Modify to make independent of table alignment.
  return ( InterpKernel *)filter;
}

    private static int get_filter_offset(int16_t* f, InterpKernel* @base)
    {
  return (int)(( InterpKernel *)(intptr_t)f - @base);
}

    private static void convolve_add_src_horiz_hip(uint8_t* src, ptrdiff_t src_stride, uint16_t* dst, ptrdiff_t dst_stride, InterpKernel* x_filters, int x0_q4, int x_step_q4, int w, int h, int round0_bits)
    {
  int bd = 8;
  src -= SUBPEL_TAPS / 2 - 1;
  for (int y = 0; y < h; ++y) {
    int x_q4 = x0_q4;
    for (int x = 0; x < w; ++x) {
      uint8_t* src_x = &src[x_q4 >> SUBPEL_BITS];
      int16_t* x_filter = (short*)&x_filters[x_q4 & SUBPEL_MASK];
      int rounding = ((int)src_x[SUBPEL_TAPS / 2 - 1] << FILTER_BITS) +
                           (1 << (bd + FILTER_BITS - 1));
      int sum = horz_scalar_product(src_x, x_filter) + rounding;
      dst[x] = (uint16_t)clamp(ROUND_POWER_OF_TWO(sum, round0_bits), 0,
                               (1 << (( bd) + 1 + FILTER_BITS - round0_bits)) - 1);
      x_q4 += x_step_q4;
    }
    src += src_stride;
    dst += dst_stride;
  }
}

    private static void convolve_add_src_vert_hip(uint16_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* y_filters, int y0_q4, int y_step_q4, int w, int h, int round1_bits)
    {
  int bd = 8;
  src -= src_stride * (SUBPEL_TAPS / 2 - 1);

  for (int x = 0; x < w; ++x) {
    int y_q4 = y0_q4;
    for (int y = 0; y < h; ++y) {
      uint16_t* src_y = &src[(y_q4 >> SUBPEL_BITS) * src_stride];
      int16_t* y_filter = (short*)&y_filters[y_q4 & SUBPEL_MASK];
      int rounding = ((int)src_y[(SUBPEL_TAPS / 2 - 1) * src_stride] << FILTER_BITS) -
          (1 << (bd + round1_bits - 1));
      int sum = highbd_vert_scalar_product(src_y, src_stride, y_filter) + rounding;
      dst[y * dst_stride] = clip_pixel(ROUND_POWER_OF_TWO(sum, round1_bits));
      y_q4 += y_step_q4;
    }
    ++src;
    ++dst;
  }
}

    internal static void av1_wiener_convolve_add_src_c(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, int16_t* filter_x, int x_step_q4, int16_t* filter_y, int y_step_q4, int w, int h, WienerConvolveParams* conv_params)
    {
  InterpKernel* filters_x = get_filter_base(filter_x);
  int x0_q4 = get_filter_offset(filter_x, filters_x);

  InterpKernel* filters_y = get_filter_base(filter_y);
  int y0_q4 = get_filter_offset(filter_y, filters_y);

  uint16_t* temp = stackalloc uint16_t[WIENER_MAX_EXT_SIZE*MAX_SB_SIZE];
  int intermediate_height = (((h - 1) * y_step_q4 + y0_q4) >> SUBPEL_BITS) + SUBPEL_TAPS - 1;
  memset(temp + (intermediate_height * MAX_SB_SIZE), 0, MAX_SB_SIZE);

  Debug.Assert(w <= MAX_SB_SIZE);
  Debug.Assert(h <= MAX_SB_SIZE);
  Debug.Assert(y_step_q4 <= 32);
  Debug.Assert(x_step_q4 <= 32);

  convolve_add_src_horiz_hip(src - src_stride * (SUBPEL_TAPS / 2 - 1),
                             src_stride, temp, MAX_SB_SIZE, filters_x, x0_q4,
                             x_step_q4, w, intermediate_height,
                             conv_params->round_0);
  convolve_add_src_vert_hip(temp + MAX_SB_SIZE * (SUBPEL_TAPS / 2 - 1),
                            MAX_SB_SIZE, dst, dst_stride, filters_y, y0_q4,
                            y_step_q4, w, h, conv_params->round_1);
}

}

internal unsafe struct ConvolveParams
{
    public int do_average;
    public CONV_BUF_TYPE* dst;
    public int dst_stride;
    public int round_0;
    public int round_1;
    public int plane;
    public int is_compound;
    public int use_dist_wtd_comp_avg;
    public int fwd_offset;
    public int bck_offset;
}

internal unsafe struct WienerConvolveParams
{
    public int round_0;
    public int round_1;
}
