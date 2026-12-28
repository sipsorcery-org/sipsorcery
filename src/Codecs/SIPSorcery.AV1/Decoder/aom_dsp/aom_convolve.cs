//-----------------------------------------------------------------------------
// Filename: aom_convolve.cs
//
// Description: Port of:
//  - aom_dsp/aom_convolve.c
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

internal static unsafe partial class aom_convolve
{
    // ---- aom_convolve.c ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int horz_scalar_product(uint8_t* a, int16_t* b)
    {
  int sum = 0;
  for (int k = 0; k < SUBPEL_TAPS; ++k) sum += a[k] * b[k];
  return sum;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int vert_scalar_product(uint8_t* a, ptrdiff_t a_stride, int16_t* b)
    {
  int sum = 0;
  for (int k = 0; k < SUBPEL_TAPS; ++k) sum += a[k * a_stride] * b[k];
  return sum;
}

    private static void convolve_horiz(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* x_filters, int x0_q4, int x_step_q4, int w, int h)
    {
  src -= SUBPEL_TAPS / 2 - 1;
  for (int y = 0; y < h; ++y) {
    int x_q4 = x0_q4;
    for (int x = 0; x < w; ++x) {
      uint8_t* src_x = &src[x_q4 >> SUBPEL_BITS];
      int16_t* x_filter = (short*)&x_filters[x_q4 & SUBPEL_MASK];
      int sum = horz_scalar_product(src_x, x_filter);
      dst[x] = clip_pixel(ROUND_POWER_OF_TWO(sum, FILTER_BITS));
      x_q4 += x_step_q4;
    }
    src += src_stride;
    dst += dst_stride;
  }
}

    private static void convolve_vert(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* y_filters, int y0_q4, int y_step_q4, int w, int h)
    {
  src -= src_stride * (SUBPEL_TAPS / 2 - 1);

  for (int x = 0; x < w; ++x) {
    int y_q4 = y0_q4;
    for (int y = 0; y < h; ++y) {
      byte* src_y = &src[(y_q4 >> SUBPEL_BITS) * src_stride];
      int16_t* y_filter = (short*)&y_filters[y_q4 & SUBPEL_MASK];
      int sum = vert_scalar_product(src_y, src_stride, y_filter);
      dst[y * dst_stride] = clip_pixel(ROUND_POWER_OF_TWO(sum, FILTER_BITS));
      y_q4 += y_step_q4;
    }
    ++src;
    ++dst;
  }
}

    private static InterpKernel* get_filter_base(int16_t* filter)
    {
  // NOTE: This assumes that the filter table is 256-byte aligned.
  return ( InterpKernel *)(((intptr_t)filter) & ~((intptr_t)0xFF));
}

    private static int get_filter_offset(int16_t* f, InterpKernel* @base)
    {
  return (int)(( InterpKernel *)(intptr_t)f - @base);
}

    internal static void aom_convolve8_horiz_c(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, int16_t* filter_x, int x_step_q4, int16_t* filter_y, int y_step_q4, int w, int h)
    {
  InterpKernel* filters_x = get_filter_base(filter_x);
  int x0_q4 = get_filter_offset(filter_x, filters_x);

  _ = filter_y;
  _ = y_step_q4;

  convolve_horiz(src, src_stride, dst, dst_stride, filters_x, x0_q4, x_step_q4,
                 w, h);
}

    internal static void aom_convolve8_vert_c(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, int16_t* filter_x, int x_step_q4, int16_t* filter_y, int y_step_q4, int w, int h)
    {
  InterpKernel* filters_y = get_filter_base(filter_y);
  int y0_q4 = get_filter_offset(filter_y, filters_y);

  _ = filter_x;
  _ = x_step_q4;

  convolve_vert(src, src_stride, dst, dst_stride, filters_y, y0_q4, y_step_q4,
                w, h);
}

    internal static void aom_scaled_2d_c(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
  // Note: Fixed size intermediate buffer, temp, places limits on parameters.
  // 2d filtering proceeds in 2 steps:
  //   (1) Interpolate horizontally into an intermediate buffer, temp.
  //   (2) Interpolate temp vertically to derive the sub-pixel result.
  // Deriving the maximum number of rows in the temp buffer (135):
  // --Smallest scaling factor is x1/2 ==> y_step_q4 = 32 (Normative).
  // --Largest block size is 64x64 pixels.
  // --64 rows in the downscaled frame span a distance of (64 - 1) * 32 in the
  //   original frame (in 1/16th pixel units).
  // --Must round-up because block may be located at sub-pixel position.
  // --Require an additional SUBPEL_TAPS rows for the 8-tap filter tails.
  // --((64 - 1) * 32 + 15) >> 4 + 8 = 135.
  // When calling in frame scaling function, the smallest scaling factor is x1/4
  // ==> y_step_q4 = 64. Since w and h are at most 16, the temp buffer is still
  // big enough.
  uint8_t* temp = stackalloc uint8_t[64*135];
  int intermediate_height = (((h - 1) * y_step_q4 + y0_q4) >> SUBPEL_BITS) + SUBPEL_TAPS;

  Debug.Assert(w <= 64);
  Debug.Assert(h <= 64);
  Debug.Assert(y_step_q4 <= 32 || (y_step_q4 <= 64 && h <= 32));
  Debug.Assert(x_step_q4 <= 64);

  convolve_horiz(src - src_stride * (SUBPEL_TAPS / 2 - 1), src_stride, temp, 64,
                 filter, x0_q4, x_step_q4, w, intermediate_height);
  convolve_vert(temp + 64 * (SUBPEL_TAPS / 2 - 1), 64, dst, dst_stride, filter,
                y0_q4, y_step_q4, w, h);
}

    internal static void aom_convolve_copy_c(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, int w, int h)
    {
  for (int r = h; r > 0; --r) {
    memcpy(dst, src, w);
    src += src_stride;
    dst += dst_stride;
  }
}

}
