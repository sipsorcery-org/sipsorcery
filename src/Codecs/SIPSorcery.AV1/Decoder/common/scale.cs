//-----------------------------------------------------------------------------
// Filename: scale.cs
//
// Description: Port of:
//  - av1/common/scale.h
//  - av1/common/scale.c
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

internal static unsafe partial class scale
{
    // ---- scale.h ----

    internal const int SCALE_NUMERATOR = 8;

    internal const int REF_SCALE_SHIFT = 14;
    internal const int REF_NO_SCALE = (1 << REF_SCALE_SHIFT);
    internal const int REF_INVALID_SCALE = -1;


    // Note: Expect val to be in q4 precision
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_scaled_x(int val, scale_factors* sf)
    {
  int off = (sf->x_scale_fp - (1 << REF_SCALE_SHIFT)) * (1 << (SUBPEL_BITS - 1));
  int64_t tval = (int64_t)val * sf->x_scale_fp + off;
  return (int)ROUND_POWER_OF_TWO_SIGNED_64(tval,
                                           REF_SCALE_SHIFT - SCALE_EXTRA_BITS);
}

    // Note: Expect val to be in q4 precision
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_scaled_y(int val, scale_factors* sf)
    {
  int off = (sf->y_scale_fp - (1 << REF_SCALE_SHIFT)) * (1 << (SUBPEL_BITS - 1));
  int64_t tval = (int64_t)val * sf->y_scale_fp + off;
  return (int)ROUND_POWER_OF_TWO_SIGNED_64(tval,
                                           REF_SCALE_SHIFT - SCALE_EXTRA_BITS);
}

    // Note: Expect val to be in q4 precision
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_unscaled_value(int val, scale_factors* sf)
    {
  _ = sf;
  return val * (1 << SCALE_EXTRA_BITS);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_is_valid_scale(scale_factors* sf)
    {
  Debug.Assert(sf != null);
  return ((sf->x_scale_fp != REF_INVALID_SCALE &&
         sf->y_scale_fp != REF_INVALID_SCALE) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_is_scaled(scale_factors* sf)
    {
  Debug.Assert(sf != null);
  return ((((av1_is_valid_scale(sf)) != 0) &&
         (sf->x_scale_fp != REF_NO_SCALE || sf->y_scale_fp != REF_NO_SCALE)) ? 1 : 0);
}

    // See AV1 spec, Section 6.8.6. Frame size with refs semantics.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int valid_ref_frame_size(int ref_width, int ref_height, int this_width, int this_height)
    {
  return ((2 * this_width >= ref_width && 2 * this_height >= ref_height &&
         this_width <= 16 * ref_width && this_height <= 16 * ref_height) ? 1 : 0);
}

    // ---- scale.c ----

    private static int get_fixed_point_scale_factor(int other_size, int this_size)
    {
  // Calculate scaling factor once for each reference frame
  // and use fixed point scaling factors in decoding and encoding routines.
  // Hardware implementations can calculate scale factor in device driver
  // and use multiplication and shifting on hardware instead of division.
  return ((other_size << REF_SCALE_SHIFT) + this_size / 2) / this_size;
}

    // Given the fixed point scale, calculate coarse point scale.
    private static int fixed_point_scale_to_coarse_point_scale(int scale_fp)
    {
  return ROUND_POWER_OF_TWO(scale_fp, REF_SCALE_SHIFT - SCALE_SUBPEL_BITS);
}

    // Note: x and y are integer precision, mvq4 is q4 precision.
    internal static MV32 av1_scale_mv(MV* mvq4, int x, int y, scale_factors* sf)
    {
  int x_off_q4 = av1_scaled_x(x << SUBPEL_BITS, sf);
  int y_off_q4 = av1_scaled_y(y << SUBPEL_BITS, sf);
  MV32 res = new MV32 { row = av1_scaled_y((y<<SUBPEL_BITS)+mvq4->row,sf)-y_off_q4, col = av1_scaled_x((x<<SUBPEL_BITS)+mvq4->col,sf)-x_off_q4 };
  return res;
}

    internal static void av1_setup_scale_factors_for_frame(scale_factors* sf, int other_w, int other_h, int this_w, int this_h)
    {
  if ((valid_ref_frame_size(other_w, other_h, this_w, this_h)) == 0) {
    sf->x_scale_fp = REF_INVALID_SCALE;
    sf->y_scale_fp = REF_INVALID_SCALE;
    return;
  }

  sf->x_scale_fp = get_fixed_point_scale_factor(other_w, this_w);
  sf->y_scale_fp = get_fixed_point_scale_factor(other_h, this_h);

  sf->x_step_q4 = fixed_point_scale_to_coarse_point_scale(sf->x_scale_fp);
  sf->y_step_q4 = fixed_point_scale_to_coarse_point_scale(sf->y_scale_fp);
}
}

internal unsafe struct scale_factors
{
    public int x_scale_fp;
    public int y_scale_fp;
    public int x_step_q4;
    public int y_step_q4;
}
