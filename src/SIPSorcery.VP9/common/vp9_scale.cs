//-----------------------------------------------------------------------------
// Filename: vp9_scale.cs
//
// Description: Port of:
//  - vp9/common/vp9_scale.h
//  - vp9/common/vp9_scale.c
// libvpx commit d1186e5b1.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libvpx LICENSE (BSD 3-Clause) and PATENTS
// files, reproduced in LIBVPX_LICENSE and LIBVPX_PATENTS.
//-----------------------------------------------------------------------------

/*
 *  Copyright (c) 2013 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_scale
{
    // ---- vp9_scale.h ----

    internal const int REF_SCALE_SHIFT = 14;
    internal const int REF_NO_SCALE = (1 << REF_SCALE_SHIFT);
    internal const int REF_INVALID_SCALE = (-1);


    internal static int vp9_is_valid_scale(scale_factors* sf)
    {
  return ((sf->x_scale_fp != REF_INVALID_SCALE &&
         sf->y_scale_fp != REF_INVALID_SCALE) ? 1 : 0);
}

    internal static int vp9_is_scaled(scale_factors* sf)
    {
  return ((((vp9_is_valid_scale(sf)) != 0) &&
         (sf->x_scale_fp != REF_NO_SCALE || sf->y_scale_fp != REF_NO_SCALE)) ? 1 : 0);
}

    internal static int valid_ref_frame_size(int ref_width, int ref_height, int this_width, int this_height)
    {
  return ((2 * this_width >= ref_width && 2 * this_height >= ref_height &&
         this_width <= 16 * ref_width && this_height <= 16 * ref_height) ? 1 : 0);
}

    // ---- vp9_scale.c ----

    private static int scaled_x(int val, scale_factors* sf)
    {
  return (int)((int64_t)val * sf->x_scale_fp >> REF_SCALE_SHIFT);
}

    private static int scaled_y(int val, scale_factors* sf)
    {
  return (int)((int64_t)val * sf->y_scale_fp >> REF_SCALE_SHIFT);
}

    private static int unscaled_value(int val, scale_factors* sf)
    {
  _ = sf;
  return val;
}

    private static int get_fixed_point_scale_factor(int other_size, int this_size)
    {
  // Calculate scaling factor once for each reference frame
  // and use fixed point scaling factors in decoding and encoding routines.
  // Hardware implementations can calculate scale factor in device driver
  // and use multiplication and shifting on hardware instead of division.
  return (other_size << REF_SCALE_SHIFT) / this_size;
}

    internal static MV32 vp9_scale_mv(MV* mv, int x, int y, scale_factors* sf)
    {
  int x_off_q4 = scaled_x(x << SUBPEL_BITS, sf) & SUBPEL_MASK;
  int y_off_q4 = scaled_y(y << SUBPEL_BITS, sf) & SUBPEL_MASK;
  MV32 res = new MV32 { row = scaled_y(mv->row,sf)+y_off_q4, col = scaled_x(mv->col,sf)+x_off_q4 };
  return res;
}

    internal static void vp9_setup_scale_factors_for_frame(scale_factors* sf, int other_w, int other_h, int this_w, int this_h)
    {
  if ((valid_ref_frame_size(other_w, other_h, this_w, this_h)) == 0) {
    sf->x_scale_fp = REF_INVALID_SCALE;
    sf->y_scale_fp = REF_INVALID_SCALE;
    return;
  }

  sf->x_scale_fp = get_fixed_point_scale_factor(other_w, this_w);
  sf->y_scale_fp = get_fixed_point_scale_factor(other_h, this_h);
  sf->x_step_q4 = scaled_x(16, sf);
  sf->y_step_q4 = scaled_y(16, sf);

  if ((vp9_is_scaled(sf)) != 0) {
    sf->scale_value_x = &scaled_x;
    sf->scale_value_y = &scaled_y;
  } else {
    sf->scale_value_x = &unscaled_value;
    sf->scale_value_y = &unscaled_value;
  }

  // TODO(agrange): Investigate the best choice of functions to use here
  // for EIGHTTAP_SMOOTH. Since it is not interpolating, need to choose what
  // to do at full-pel offsets. The current selection, where the filter is
  // applied in one direction only, and not at all for 0,0, seems to give the
  // best quality, but it may be worth trying an additional mode that does
  // do the filtering on full-pel.

  if (sf->x_step_q4 == 16) {
    if (sf->y_step_q4 == 16) {
      // No scaling in either direction.
      sf->predict[0][0][0] = (nint)(convolve_fn_t)(&vpx_convolve_copy_simd);
      sf->predict[0][0][1] = (nint)(convolve_fn_t)(&vpx_convolve_avg_simd);
      sf->predict[0][1][0] = (nint)(convolve_fn_t)(&vpx_convolve8_vert_simd);
      sf->predict[0][1][1] = (nint)(convolve_fn_t)(&vpx_convolve8_avg_vert_simd);
      sf->predict[1][0][0] = (nint)(convolve_fn_t)(&vpx_convolve8_horiz_simd);
      sf->predict[1][0][1] = (nint)(convolve_fn_t)(&vpx_convolve8_avg_horiz_simd);
    } else {
      // No scaling in x direction. Must always scale in the y direction.
      sf->predict[0][0][0] = (nint)(convolve_fn_t)(&vpx_scaled_vert_c);
      sf->predict[0][0][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_vert_c);
      sf->predict[0][1][0] = (nint)(convolve_fn_t)(&vpx_scaled_vert_c);
      sf->predict[0][1][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_vert_c);
      sf->predict[1][0][0] = (nint)(convolve_fn_t)(&vpx_scaled_2d_c);
      sf->predict[1][0][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_2d_c);
    }
  } else {
    if (sf->y_step_q4 == 16) {
      // No scaling in the y direction. Must always scale in the x direction.
      sf->predict[0][0][0] = (nint)(convolve_fn_t)(&vpx_scaled_horiz_c);
      sf->predict[0][0][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_horiz_c);
      sf->predict[0][1][0] = (nint)(convolve_fn_t)(&vpx_scaled_2d_c);
      sf->predict[0][1][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_2d_c);
      sf->predict[1][0][0] = (nint)(convolve_fn_t)(&vpx_scaled_horiz_c);
      sf->predict[1][0][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_horiz_c);
    } else {
      // Must always scale in both directions.
      sf->predict[0][0][0] = (nint)(convolve_fn_t)(&vpx_scaled_2d_c);
      sf->predict[0][0][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_2d_c);
      sf->predict[0][1][0] = (nint)(convolve_fn_t)(&vpx_scaled_2d_c);
      sf->predict[0][1][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_2d_c);
      sf->predict[1][0][0] = (nint)(convolve_fn_t)(&vpx_scaled_2d_c);
      sf->predict[1][0][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_2d_c);
    }
  }

  // 2D subpel motion always gets filtered in both directions

  if ((sf->x_step_q4 != 16) || (sf->y_step_q4 != 16)) {
    sf->predict[1][1][0] = (nint)(convolve_fn_t)(&vpx_scaled_2d_c);
    sf->predict[1][1][1] = (nint)(convolve_fn_t)(&vpx_scaled_avg_2d_c);
  } else {
    sf->predict[1][1][0] = (nint)(convolve_fn_t)(&vpx_convolve8_simd);
    sf->predict[1][1][1] = (nint)(convolve_fn_t)(&vpx_convolve8_avg_simd);
  }

}
}

internal unsafe struct scale_factors
{
    public int x_scale_fp;
    public int y_scale_fp;
    public int x_step_q4;
    public int y_step_q4;
    public delegate*<int, SIPSorcery.VP9.scale_factors*, int> scale_value_x;
    public delegate*<int, SIPSorcery.VP9.scale_factors*, int> scale_value_y;
    public A2<A2<A2<nint>>> predict;   // convolve_fn_t predict[2][2][2] (stored as nint)
}
