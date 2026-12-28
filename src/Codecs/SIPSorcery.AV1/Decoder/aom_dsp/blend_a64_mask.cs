//-----------------------------------------------------------------------------
// Filename: blend_a64_mask.cs
//
// Description: Port of:
//  - aom_dsp/blend_a64_mask.c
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

internal static unsafe partial class blend_a64_mask
{
    // ---- blend_a64_mask.c ----

    // Blending with alpha mask. Mask values come from the range [0, 64],
    // as described for AOM_BLEND_A64 in aom_dsp/blend.h. src0 or src1 can
    // be the same as dst, or dst can be different from both sources.

    // NOTE(rachelbarker): The input and output of aom_blend_a64_d16_mask_c() are
    // in a higher intermediate precision, and will later be rounded down to pixel
    // precision.
    // Thus, in order to avoid double-rounding, we want to use normal right shifts
    // within this function, not ROUND_POWER_OF_TWO.
    // This works because of the identity:
    // ROUND_POWER_OF_TWO(x >> y, z) == ROUND_POWER_OF_TWO(x, y+z)
    //
    // In contrast, the output of the non-d16 functions will not be further rounded,
    // so we *should* use ROUND_POWER_OF_TWO there.

    internal static void aom_lowbd_blend_a64_d16_mask_c(uint8_t* dst, uint32_t dst_stride, CONV_BUF_TYPE* src0, uint32_t src0_stride, CONV_BUF_TYPE* src1, uint32_t src1_stride, uint8_t* mask, uint32_t mask_stride, int w, int h, int subw, int subh, ConvolveParams* conv_params)
    {
  int i; int j;
  int bd = 8;
  int offset_bits = bd + 2 * FILTER_BITS - conv_params->round_0;
  int round_offset = (1 << (offset_bits - conv_params->round_1)) +
                           (1 << (offset_bits - conv_params->round_1 - 1));
  int round_bits = 2 * FILTER_BITS - conv_params->round_0 - conv_params->round_1;

  Debug.Assert(IMPLIES((void *)src0 == dst, src0_stride == dst_stride));
  Debug.Assert(IMPLIES((void *)src1 == dst, src1_stride == dst_stride));

  Debug.Assert(h >= 4);
  Debug.Assert(w >= 4);
  Debug.Assert((((h) & ((h) - 1)) == 0));
  Debug.Assert((((w) & ((w) - 1)) == 0));

  if (subw == 0 && subh == 0) {
    for (i = 0; i < h; ++i) {
      for (j = 0; j < w; ++j) {
        int32_t res;
        int m = mask[i * mask_stride + j];
        res = ((m * (int32_t)src0[i * src0_stride + j] +
                (AOM_BLEND_A64_MAX_ALPHA - m) *
                    (int32_t)src1[i * src1_stride + j]) >>
               AOM_BLEND_A64_ROUND_BITS);
        res -= round_offset;
        dst[i * dst_stride + j] =
            clip_pixel(ROUND_POWER_OF_TWO(res, round_bits));
      }
    }
  } else if (subw == 1 && subh == 1) {
    for (i = 0; i < h; ++i) {
      for (j = 0; j < w; ++j) {
        int32_t res;
        int m = ROUND_POWER_OF_TWO(
            mask[(2 * i) * mask_stride + (2 * j)] +
                mask[(2 * i + 1) * mask_stride + (2 * j)] +
                mask[(2 * i) * mask_stride + (2 * j + 1)] +
                mask[(2 * i + 1) * mask_stride + (2 * j + 1)],
            2);
        res = ((m * (int32_t)src0[i * src0_stride + j] +
                (AOM_BLEND_A64_MAX_ALPHA - m) *
                    (int32_t)src1[i * src1_stride + j]) >>
               AOM_BLEND_A64_ROUND_BITS);
        res -= round_offset;
        dst[i * dst_stride + j] =
            clip_pixel(ROUND_POWER_OF_TWO(res, round_bits));
      }
    }
  } else if (subw == 1 && subh == 0) {
    for (i = 0; i < h; ++i) {
      for (j = 0; j < w; ++j) {
        int32_t res;
        int m = ROUND_POWER_OF_TWO((mask[i * mask_stride + (2 * j)]) + (
                                    mask[i * mask_stride + (2 * j + 1)]), 1);
        res = ((m * (int32_t)src0[i * src0_stride + j] +
                (AOM_BLEND_A64_MAX_ALPHA - m) *
                    (int32_t)src1[i * src1_stride + j]) >>
               AOM_BLEND_A64_ROUND_BITS);
        res -= round_offset;
        dst[i * dst_stride + j] =
            clip_pixel(ROUND_POWER_OF_TWO(res, round_bits));
      }
    }
  } else {
    for (i = 0; i < h; ++i) {
      for (j = 0; j < w; ++j) {
        int32_t res;
        int m = ROUND_POWER_OF_TWO((mask[(2 * i) * mask_stride + j]) + (
                                    mask[(2 * i + 1) * mask_stride + j]), 1);
        res = ((int32_t)(m * (int32_t)src0[i * src0_stride + j] +
                         (AOM_BLEND_A64_MAX_ALPHA - m) *
                             (int32_t)src1[i * src1_stride + j]) >>
               AOM_BLEND_A64_ROUND_BITS);
        res -= round_offset;
        dst[i * dst_stride + j] =
            clip_pixel(ROUND_POWER_OF_TWO(res, round_bits));
      }
    }
  }
}

    // Blending with alpha mask. Mask values come from the range [0, 64],
    // as described for AOM_BLEND_A64 in aom_dsp/blend.h. src0 or src1 can
    // be the same as dst, or dst can be different from both sources.

    internal static void aom_blend_a64_mask_c(uint8_t* dst, uint32_t dst_stride, uint8_t* src0, uint32_t src0_stride, uint8_t* src1, uint32_t src1_stride, uint8_t* mask, uint32_t mask_stride, int w, int h, int subw, int subh)
    {
  int i; int j;

  Debug.Assert(IMPLIES(src0 == dst, src0_stride == dst_stride));
  Debug.Assert(IMPLIES(src1 == dst, src1_stride == dst_stride));

  Debug.Assert(h >= 1);
  Debug.Assert(w >= 1);
  Debug.Assert((((h) & ((h) - 1)) == 0));
  Debug.Assert((((w) & ((w) - 1)) == 0));

  if (subw == 0 && subh == 0) {
    for (i = 0; i < h; ++i) {
      for (j = 0; j < w; ++j) {
        int m = mask[i * mask_stride + j];
        dst[i * dst_stride + j] = (byte)(ROUND_POWER_OF_TWO((m) * ( src0[i * src0_stride + j]) + (AOM_BLEND_A64_MAX_ALPHA - (m)) * (
                                                src1[i * src1_stride + j]), 
                     AOM_BLEND_A64_ROUND_BITS));
      }
    }
  } else if (subw == 1 && subh == 1) {
    for (i = 0; i < h; ++i) {
      for (j = 0; j < w; ++j) {
        int m = ROUND_POWER_OF_TWO(
            mask[(2 * i) * mask_stride + (2 * j)] +
                mask[(2 * i + 1) * mask_stride + (2 * j)] +
                mask[(2 * i) * mask_stride + (2 * j + 1)] +
                mask[(2 * i + 1) * mask_stride + (2 * j + 1)],
            2);
        dst[i * dst_stride + j] = (byte)(ROUND_POWER_OF_TWO((m) * ( src0[i * src0_stride + j]) + (AOM_BLEND_A64_MAX_ALPHA - (m)) * (
                                                src1[i * src1_stride + j]), 
                     AOM_BLEND_A64_ROUND_BITS));
      }
    }
  } else if (subw == 1 && subh == 0) {
    for (i = 0; i < h; ++i) {
      for (j = 0; j < w; ++j) {
        int m = ROUND_POWER_OF_TWO((mask[i * mask_stride + (2 * j)]) + (
                                    mask[i * mask_stride + (2 * j + 1)]), 1);
        dst[i * dst_stride + j] = (byte)(ROUND_POWER_OF_TWO((m) * ( src0[i * src0_stride + j]) + (AOM_BLEND_A64_MAX_ALPHA - (m)) * (
                                                src1[i * src1_stride + j]), 
                     AOM_BLEND_A64_ROUND_BITS));
      }
    }
  } else {
    for (i = 0; i < h; ++i) {
      for (j = 0; j < w; ++j) {
        int m = ROUND_POWER_OF_TWO((mask[(2 * i) * mask_stride + j]) + (
                                    mask[(2 * i + 1) * mask_stride + j]), 1);
        dst[i * dst_stride + j] = (byte)(ROUND_POWER_OF_TWO((m) * ( src0[i * src0_stride + j]) + (AOM_BLEND_A64_MAX_ALPHA - (m)) * (
                                                src1[i * src1_stride + j]), 
                     AOM_BLEND_A64_ROUND_BITS));
      }
    }
  }
}

}
