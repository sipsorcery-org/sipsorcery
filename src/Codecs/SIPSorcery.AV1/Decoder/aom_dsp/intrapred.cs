//-----------------------------------------------------------------------------
// Filename: intrapred.cs
//
// Description: Port of:
//  - aom_dsp/intrapred.c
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

internal static unsafe partial class intrapred
{
    // ---- intrapred.c ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void v_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  int r;
  _ = left;

  for (r = 0; r < bh; r++) {
    memcpy(dst, above, bw);
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void h_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  int r;
  _ = above;

  for (r = 0; r < bh; r++) {
    memset(dst, left[r], bw);
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int abs_diff(int a, int b)
    { return (a > b) ? a - b : b - a; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint16_t paeth_predictor_single(uint16_t left, uint16_t top, uint16_t top_left)
    {
  int @base = top + left - top_left;
  int p_left = abs_diff(@base, left);
  int p_top = abs_diff(@base, top);
  int p_top_left = abs_diff(@base, top_left);

  // Return nearest to base of left, top and top_left.
  return (p_left <= p_top && p_left <= p_top_left) ? left
         : (p_top <= p_top_left)                   ? top
                                                   : top_left;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void paeth_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  int r; int c;
  uint8_t ytop_left = above[-1];

  for (r = 0; r < bh; r++) {
    for (c = 0; c < bw; c++)
      dst[c] = (uint8_t)paeth_predictor_single(left[r], above[c], ytop_left);
    dst += stride;
  }
}

    // Some basic checks on weights for smooth predictor.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void smooth_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  uint8_t* pixels = stackalloc uint8_t[4];
  uint8_t* weights = stackalloc uint8_t[4];
  uint8_t below_pred = left[bh - 1];   // estimated by bottom-left pixel
  uint8_t right_pred = above[bw - 1];  // estimated by top-right pixel
  uint8_t* sm_weights_w = smooth_weights + bw - 4;
  uint8_t* sm_weights_h = smooth_weights + bh - 4;
  // scale = 2 * 2^SMOOTH_WEIGHT_LOG2_SCALE
  int log2_scale = 1 + SMOOTH_WEIGHT_LOG2_SCALE;
  uint16_t scale = (1 << SMOOTH_WEIGHT_LOG2_SCALE);
  Debug.Assert(sm_weights_w[0] <  scale);                               
  Debug.Assert( sm_weights_h[0] <  scale);                               
  Debug.Assert( scale - sm_weights_w[bw - 1] <  scale);          
  Debug.Assert( scale -  sm_weights_h[bh - 1] <  scale);          
  Debug.Assert(
                           log2_scale + sizeof(uint8_t) < 31);
  int r;
  for (r = 0; r < bh; ++r) {
    int c;
    for (c = 0; c < bw; ++c) {
      pixels[0] = above[c]; pixels[1] = below_pred; pixels[2] = left[r]; pixels[3] = right_pred;
      weights[0] = sm_weights_h[r]; weights[1] = (byte)(scale-sm_weights_h[r]); weights[2] = sm_weights_w[c]; weights[3] = (byte)(scale-sm_weights_w[c]);
      uint32_t this_pred = 0;
      int i;
      Debug.Assert(scale >= sm_weights_h[r] && scale >= sm_weights_w[c]);
      for (i = 0; i < 4; ++i) {
        this_pred += unchecked((uint)(weights[i] * pixels[i]));
      }
      dst[c] = ((byte)(((this_pred) + (1 << (( log2_scale) - 1))) >> ( log2_scale)));
    }
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void smooth_v_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  uint8_t* pixels = stackalloc uint8_t[2];
  uint8_t* weights = stackalloc uint8_t[2];
  uint8_t below_pred = left[bh - 1];  // estimated by bottom-left pixel
  uint8_t* sm_weights = smooth_weights + bh - 4;
  // scale = 2^SMOOTH_WEIGHT_LOG2_SCALE
  int log2_scale = SMOOTH_WEIGHT_LOG2_SCALE;
  uint16_t scale = (1 << SMOOTH_WEIGHT_LOG2_SCALE);
  Debug.Assert(sm_weights[0] <  scale);                               
  Debug.Assert( sm_weights[0] <  scale);                               
  Debug.Assert( scale - sm_weights[bw - 1] <  scale);          
  Debug.Assert( scale -  sm_weights[bh - 1] <  scale);          
  Debug.Assert(
                           log2_scale + sizeof(uint8_t) < 31);

  int r;
  for (r = 0; r < bh; r++) {
    int c;
    for (c = 0; c < bw; ++c) {
      pixels[0] = above[c]; pixels[1] = below_pred;
      weights[0] = sm_weights[r]; weights[1] = (byte)(scale-sm_weights[r]);
      uint32_t this_pred = 0;
      Debug.Assert(scale >= sm_weights[r]);
      int i;
      for (i = 0; i < 2; ++i) {
        this_pred += unchecked((uint)(weights[i] * pixels[i]));
      }
      dst[c] = ((byte)(((this_pred) + (1 << (( log2_scale) - 1))) >> ( log2_scale)));
    }
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void smooth_h_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  uint8_t* pixels = stackalloc uint8_t[2];
  uint8_t* weights = stackalloc uint8_t[2];
  uint8_t right_pred = above[bw - 1];  // estimated by top-right pixel
  uint8_t* sm_weights = smooth_weights + bw - 4;
  // scale = 2^SMOOTH_WEIGHT_LOG2_SCALE
  int log2_scale = SMOOTH_WEIGHT_LOG2_SCALE;
  uint16_t scale = (1 << SMOOTH_WEIGHT_LOG2_SCALE);
  Debug.Assert(sm_weights[0] <  scale);                               
  Debug.Assert( sm_weights[0] <  scale);                               
  Debug.Assert( scale - sm_weights[bw - 1] <  scale);          
  Debug.Assert( scale -  sm_weights[bh - 1] <  scale);          
  Debug.Assert(
                           log2_scale + sizeof(uint8_t) < 31);

  int r;
  for (r = 0; r < bh; r++) {
    int c;
    for (c = 0; c < bw; ++c) {
      pixels[0] = left[r]; pixels[1] = right_pred;
      weights[0] = sm_weights[c]; weights[1] = (byte)(scale-sm_weights[c]);
      uint32_t this_pred = 0;
      Debug.Assert(scale >= sm_weights[c]);
      int i;
      for (i = 0; i < 2; ++i) {
        this_pred += unchecked((uint)(weights[i] * pixels[i]));
      }
      dst[c] = ((byte)(((this_pred) + (1 << (( log2_scale) - 1))) >> ( log2_scale)));
    }
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void dc_128_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  int r;
  _ = above;
  _ = left;

  for (r = 0; r < bh; r++) {
    memset(dst, 128, bw);
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void dc_left_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  int i; int r; int expected_dc; int sum = 0;
  _ = above;

  for (i = 0; i < bh; i++) sum += left[i];
  expected_dc = (sum + (bh >> 1)) / bh;

  for (r = 0; r < bh; r++) {
    memset(dst, expected_dc, bw);
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void dc_top_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  int i; int r; int expected_dc; int sum = 0;
  _ = left;

  for (i = 0; i < bw; i++) sum += above[i];
  expected_dc = (sum + (bw >> 1)) / bw;

  for (r = 0; r < bh; r++) {
    memset(dst, expected_dc, bw);
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void dc_predictor(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left)
    {
  int i; int r; int expected_dc; int sum = 0;
  int count = bw + bh;

  for (i = 0; i < bw; i++) {
    sum += above[i];
  }
  for (i = 0; i < bh; i++) {
    sum += left[i];
  }

  expected_dc = (sum + (count >> 1)) / count;

  for (r = 0; r < bh; r++) {
    memset(dst, expected_dc, bw);
    dst += stride;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int divide_using_multiply_shift(int num, int shift1, int multiplier, int shift2)
    {
  int interm = num >> shift1;
  return interm * multiplier >> shift2;
}

    // The constants (multiplier and shifts) for a given block size are obtained
    // as follows:
    // - Let sum_w_h =  block width + block height.
    // - Shift 'sum_w_h' right until we reach an odd number. Let the number of
    // shifts for that block size be called 'shift1' (see the parameter in
    // dc_predictor_rect() function), and let the odd number be 'd'. [d has only 2
    // possible values: d = 3 for a 1:2 rect block and d = 5 for a 1:4 rect
    // block].
    // - Find multipliers for (i) dividing by 3, and (ii) dividing by 5,
    // using the "Algorithm 1" in:
    // http://ieeexplore.ieee.org/stamp/stamp.jsp?tp=&arnumber=1467632
    // by ensuring that m + n = 16 (in that algorithm). This ensures that our 2nd
    // shift will be 16, regardless of the block size.

    // Note: For low bitdepth, assembly code may be optimized by using smaller
    // constants for smaller block sizes, where the range of the 'sum' is
    // restricted to fewer bits.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void dc_predictor_rect(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left, int shift1, int multiplier)
    {
  int sum = 0;

  for (int i = 0; i < bw; i++) {
    sum += above[i];
  }
  for (int i = 0; i < bh; i++) {
    sum += left[i];
  }

  int expected_dc = divide_using_multiply_shift(
      sum + ((bw + bh) >> 1), shift1, multiplier, 16);
  Debug.Assert(expected_dc < (1 << 8));

  for (int r = 0; r < bh; r++) {
    memset(dst, expected_dc, bw);
    dst += stride;
  }
}

    internal static void aom_dc_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 4, 8, above, left, 2, 0x5556);
}

    internal static void aom_dc_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 8, 4, above, left, 2, 0x5556);
}

    internal static void aom_dc_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 4, 16, above, left, 2, 0x3334);
}

    internal static void aom_dc_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 16, 4, above, left, 2, 0x3334);
}

    internal static void aom_dc_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 8, 16, above, left, 3, 0x5556);
}

    internal static void aom_dc_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 16, 8, above, left, 3, 0x5556);
}

    internal static void aom_dc_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 8, 32, above, left, 3, 0x3334);
}

    internal static void aom_dc_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 32, 8, above, left, 3, 0x3334);
}

    internal static void aom_dc_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 16, 32, above, left, 4, 0x5556);
}

    internal static void aom_dc_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 32, 16, above, left, 4, 0x5556);
}

    internal static void aom_dc_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 16, 64, above, left, 4, 0x3334);
}

    internal static void aom_dc_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 64, 16, above, left, 4, 0x3334);
}

    internal static void aom_dc_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 32, 64, above, left, 5, 0x5556);
}

    internal static void aom_dc_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  dc_predictor_rect(dst, stride, 64, 32, above, left, 5, 0x5556);
}

    // This serves as a wrapper function, so that all the prediction functions
    // can be unified and accessed as a pointer array. Note that the boundary
    // above and left are not necessarily used all the time.

    /* clang-format off */

    internal static void aom_v_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_v_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_v_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_v_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_v_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_v_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_v_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_v_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_v_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_v_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_v_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_v_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_v_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_v_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_v_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_v_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_v_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_v_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_v_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        v_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_h_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_h_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_h_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_h_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_h_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_h_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_h_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_h_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_h_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_h_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_h_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_h_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_h_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_h_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_h_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_h_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_h_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_h_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_h_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        h_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_smooth_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_smooth_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_smooth_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_smooth_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_smooth_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_smooth_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_smooth_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_smooth_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_smooth_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_smooth_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_smooth_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_smooth_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_smooth_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_smooth_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_smooth_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_smooth_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_smooth_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_smooth_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_smooth_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_smooth_v_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_smooth_v_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_smooth_v_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_smooth_v_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_smooth_v_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_smooth_v_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_smooth_v_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_smooth_v_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_smooth_v_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_smooth_v_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_smooth_v_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_smooth_v_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_smooth_v_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_smooth_v_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_smooth_v_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_smooth_v_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_smooth_v_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_smooth_v_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_smooth_v_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_v_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_smooth_h_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_smooth_h_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_smooth_h_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_smooth_h_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_smooth_h_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_smooth_h_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_smooth_h_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_smooth_h_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_smooth_h_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_smooth_h_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_smooth_h_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_smooth_h_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_smooth_h_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_smooth_h_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_smooth_h_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_smooth_h_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_smooth_h_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_smooth_h_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_smooth_h_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        smooth_h_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_paeth_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_paeth_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_paeth_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_paeth_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_paeth_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_paeth_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_paeth_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_paeth_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_paeth_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_paeth_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_paeth_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_paeth_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_paeth_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_paeth_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_paeth_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_paeth_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_paeth_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_paeth_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_paeth_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        paeth_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_dc_128_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_dc_128_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_dc_128_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_dc_128_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_dc_128_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_dc_128_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_dc_128_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_dc_128_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_dc_128_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_dc_128_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_dc_128_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_dc_128_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_dc_128_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_dc_128_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_dc_128_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_dc_128_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_dc_128_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_dc_128_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_dc_128_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_128_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_dc_left_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_dc_left_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_dc_left_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_dc_left_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_dc_left_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_dc_left_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_dc_left_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_dc_left_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_dc_left_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_dc_left_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_dc_left_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_dc_left_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_dc_left_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_dc_left_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_dc_left_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_dc_left_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_dc_left_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_dc_left_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_dc_left_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_left_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_dc_top_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_dc_top_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_dc_top_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_dc_top_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_dc_top_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  64,  64, above, left);    }
    internal static void aom_dc_top_predictor_4x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  4,  8, above, left);    }
    internal static void aom_dc_top_predictor_8x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  8,  4, above, left);    }
    internal static void aom_dc_top_predictor_8x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  8,  16, above, left);    }
    internal static void aom_dc_top_predictor_16x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  16,  8, above, left);    }
    internal static void aom_dc_top_predictor_16x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  16,  32, above, left);    }
    internal static void aom_dc_top_predictor_32x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  32,  16, above, left);    }
    internal static void aom_dc_top_predictor_32x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  32,  64, above, left);    }
    internal static void aom_dc_top_predictor_64x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  64,  32, above, left);    }
    internal static void aom_dc_top_predictor_4x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  4,  16, above, left);    }
    internal static void aom_dc_top_predictor_16x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  16,  4, above, left);    }
    internal static void aom_dc_top_predictor_8x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  8,  32, above, left);    }
    internal static void aom_dc_top_predictor_32x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  32,  8, above, left);    }
    internal static void aom_dc_top_predictor_16x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  16,  64, above, left);    }
    internal static void aom_dc_top_predictor_64x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_top_predictor(dst, stride,  64,  16, above, left);    }
    internal static void aom_dc_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_predictor(dst, stride,  4,  4, above, left);    }
    internal static void aom_dc_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_predictor(dst, stride,  8,  8, above, left);    }
    internal static void aom_dc_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_predictor(dst, stride,  16,  16, above, left);    }
    internal static void aom_dc_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_predictor(dst, stride,  32,  32, above, left);    }
    internal static void aom_dc_predictor_64x64_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                        dc_predictor(dst, stride,  64,  64, above, left);    }
    /* clang-format on */
}
