//-----------------------------------------------------------------------------
// Filename: mv.cs
//
// Description: Port of:
//  - av1/common/mv.h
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

internal static unsafe partial class mv
{
    // ---- mv.h ----

    internal const uint INVALID_MV = 0x80008000;
    internal const int INVALID_MV_ROW_COL = -32768;



    internal static MV kZeroMv = new MV { row = 0, col = 0 };
    internal static FULLPEL_MV kZeroFullMv = new FULLPEL_MV { row = 0, col = 0 };

    /* facilitates faster equality tests and copies */




    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static FULLPEL_MV get_fullmv_from_mv(MV* subpel_mv)
    {
  FULLPEL_MV full_mv = new FULLPEL_MV { row = (int16_t)(((subpel_mv->row)+3+(((subpel_mv->row)>=0) ? 1 : 0))>>3), col = (int16_t)(((subpel_mv->col)+3+(((subpel_mv->col)>=0) ? 1 : 0))>>3) };
  return full_mv;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static MV get_mv_from_fullmv(FULLPEL_MV* full_mv)
    {
  MV subpel_mv = new MV { row = (int16_t)((full_mv->row)*8), col = (int16_t)((full_mv->col)*8) };
  return subpel_mv;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void convert_fullmv_to_mv(int_mv* mv)
    {
  mv->as_mv = get_mv_from_fullmv(&mv->as_fullmv);
}

    internal const int MAX_PARAMDIM = 6;

    // enum (anonymous)
    internal const int IDENTITY = 0;
    internal const int TRANSLATION = 1;
    internal const int ROTZOOM = 2;
    internal const int AFFINE = 3;
    internal const int TRANS_TYPES = 4;

    // Bits of precision used for the model
    internal const int WARPEDMODEL_PREC_BITS = 16;

    internal const int WARPEDMODEL_TRANS_CLAMP = (128 << WARPEDMODEL_PREC_BITS);
    internal const int WARPEDMODEL_NONDIAGAFFINE_CLAMP = (1 << (WARPEDMODEL_PREC_BITS - 3));

    // Bits of subpel precision for warped interpolation
    internal const int WARPEDPIXEL_PREC_BITS = 6;
    internal const int WARPEDPIXEL_PREC_SHIFTS = (1 << WARPEDPIXEL_PREC_BITS);

    internal const int WARP_PARAM_REDUCE_BITS = 6;

    internal const int WARPEDDIFF_PREC_BITS = (WARPEDMODEL_PREC_BITS - WARPEDPIXEL_PREC_BITS);



    /* clang-format off */
    // C: a WarpedMotionParams value; here a pointer to it (uses read (*default_warp_params)).
    internal static readonly WarpedMotionParams* default_warp_params = default_warp_params__init();

    private static WarpedMotionParams* default_warp_params__init()
    {
        WarpedMotionParams* p = Tab.Zeroed<WarpedMotionParams>(1);
        p[0].wmmat[0] = unchecked((int)(0));
        p[0].wmmat[1] = unchecked((int)(0));
        p[0].wmmat[2] = unchecked((int)((1<<WARPEDMODEL_PREC_BITS)));
        p[0].wmmat[3] = unchecked((int)(0));
        p[0].wmmat[4] = unchecked((int)(0));
        p[0].wmmat[5] = unchecked((int)((1<<WARPEDMODEL_PREC_BITS)));
        return p;
    }
    /* clang-format on */

    // The following constants describe the various precisions
    // of different parameters in the global motion experiment.
    //
    // Given the general homography:
    //      [x'     (a  b  c   [x
    //  z .  y'  =   d  e  f *  y
    //       1]      g  h  i)    1]
    //
    // Constants using the name ALPHA here are related to parameters
    // a, b, d, e. Constants using the name TRANS are related
    // to parameters c and f.
    //
    // Anything ending in PREC_BITS is the number of bits of precision
    // to maintain when converting from double to integer.
    //
    // The ABS parameters are used to create an upper and lower bound
    // for each parameter. In other words, after a parameter is integerized
    // it is clamped between -(1 << ABS_XXX_BITS) and (1 << ABS_XXX_BITS).
    //
    // XXX_PREC_DIFF and XXX_DECODE_FACTOR
    // are computed once here to prevent repetitive
    // computation on the decoder side. These are
    // to allow the global motion parameters to be encoded in a lower
    // precision than the warped model precision. This means that they
    // need to be changed to warped precision when they are decoded.
    //
    // XX_MIN, XX_MAX are also computed to avoid repeated computation

    internal const int SUBEXPFIN_K = 3;
    internal const int GM_TRANS_PREC_BITS = 6;
    internal const int GM_ABS_TRANS_BITS = 12;
    internal const int GM_ABS_TRANS_ONLY_BITS = (GM_ABS_TRANS_BITS - GM_TRANS_PREC_BITS + 3);
    internal const int GM_TRANS_PREC_DIFF = (WARPEDMODEL_PREC_BITS - GM_TRANS_PREC_BITS);
    internal const int GM_TRANS_ONLY_PREC_DIFF = (WARPEDMODEL_PREC_BITS - 3);
    internal const int GM_TRANS_DECODE_FACTOR = (1 << GM_TRANS_PREC_DIFF);
    internal const int GM_TRANS_ONLY_DECODE_FACTOR = (1 << GM_TRANS_ONLY_PREC_DIFF);

    internal const int GM_ALPHA_PREC_BITS = 15;
    internal const int GM_ABS_ALPHA_BITS = 12;
    internal const int GM_ALPHA_PREC_DIFF = (WARPEDMODEL_PREC_BITS - GM_ALPHA_PREC_BITS);
    internal const int GM_ALPHA_DECODE_FACTOR = (1 << GM_ALPHA_PREC_DIFF);

    internal const int GM_TRANS_MAX = (1 << GM_ABS_TRANS_BITS);
    internal const int GM_ALPHA_MAX = (1 << GM_ABS_ALPHA_BITS);

    internal const int GM_TRANS_MIN = -GM_TRANS_MAX;
    internal const int GM_ALPHA_MIN = -GM_ALPHA_MAX;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int block_center_x(int mi_col, BLOCK_SIZE bs)
    {
  int bw = block_size_wide[bs];
  return mi_col * MI_SIZE + bw / 2 - 1;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int block_center_y(int mi_row, BLOCK_SIZE bs)
    {
  int bh = block_size_high[bs];
  return mi_row * MI_SIZE + bh / 2 - 1;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int convert_to_trans_prec(int allow_hp, int coor)
    {
  if (allow_hp != 0)
    return ROUND_POWER_OF_TWO_SIGNED(coor, WARPEDMODEL_PREC_BITS - 3);
  else
    return ROUND_POWER_OF_TWO_SIGNED(coor, WARPEDMODEL_PREC_BITS - 2) * 2;
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void integer_mv_precision(MV* mv)
    {
  int mod = (mv->row % 8);
  if (mod != 0) {
    mv->row -= unchecked((short)mod);
    if (abs(mod) > 4) {
      if (mod > 0) {
        mv->row += 8;
      } else {
        mv->row -= 8;
      }
    }
  }

  mod = (mv->col % 8);
  if (mod != 0) {
    mv->col -= unchecked((short)mod);
    if (abs(mod) > 4) {
      if (mod > 0) {
        mv->col += 8;
      } else {
        mv->col -= 8;
      }
    }
  }
}
    // Convert a global motion vector into a motion vector at the centre of the
    // given block.
    //
    // The resulting motion vector will have three fractional bits of precision. If
    // allow_hp is zero, the bottom bit will always be zero. If CONFIG_AMVR and
    // is_integer is true, the bottom three bits will be zero (so the motion vector
    // represents an integer)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int_mv gm_get_motion_vector(WarpedMotionParams* gm, int allow_hp, BLOCK_SIZE bsize, int mi_col, int mi_row, int is_integer)
    {
  int_mv res; Unsafe.SkipInit(out res);

  if (gm->wmtype == IDENTITY) {
    res.as_int = 0;
    return res;
  }

  int32_t* mat = gm->wmmat;
  int x; int y; int tx; int ty;

  if (gm->wmtype == TRANSLATION) {
    // All global motion vectors are stored with WARPEDMODEL_PREC_BITS (16)
    // bits of fractional precision. The offset for a translation is stored in
    // entries 0 and 1. For translations, all but the top three (two if
    // cm->features.allow_high_precision_mv is false) fractional bits are always
    // zero.
    //
    // After the right shifts, there are 3 fractional bits of precision. If
    // allow_hp is false, the bottom bit is always zero (so we don't need a
    // call to convert_to_trans_prec here)
    //
    // Note: There is an AV1 specification bug here:
    //
    // gm->wmmat[0] is supposed to be the horizontal translation, and so should
    // go into res.as_mv.col, and gm->wmmat[1] is supposed to be the vertical
    // translation and so should go into res.as_mv.row
    //
    // However, in the spec, these assignments are accidentally reversed, and so
    // we must keep this incorrect logic to match the spec.
    //
    // See also: https://crbug.com/aomedia/3328
    res.as_mv.row = (short)(gm->wmmat[0] >> GM_TRANS_ONLY_PREC_DIFF);
    res.as_mv.col = (short)(gm->wmmat[1] >> GM_TRANS_ONLY_PREC_DIFF);
    Debug.Assert(IMPLIES(((1 & (res.as_mv.row | res.as_mv.col)) != 0), (allow_hp != 0)));
    if (is_integer != 0) {
      integer_mv_precision(&res.as_mv);
    }
    return res;
  }

  x = block_center_x(mi_col, bsize);
  y = block_center_y(mi_row, bsize);

  if (gm->wmtype == ROTZOOM) {
    Debug.Assert(gm->wmmat[5] == gm->wmmat[2]);
    Debug.Assert(gm->wmmat[4] == -gm->wmmat[3]);
  }

  int xc = (mat[2] - (1 << WARPEDMODEL_PREC_BITS)) * x + mat[3] * y + mat[0];
  int yc = mat[4] * x + (mat[5] - (1 << WARPEDMODEL_PREC_BITS)) * y + mat[1];
  tx = convert_to_trans_prec(allow_hp, xc);
  ty = convert_to_trans_prec(allow_hp, yc);

  res.as_mv.row = (short)ty;
  res.as_mv.col = (short)tx;

  if (is_integer != 0) {
    integer_mv_precision(&res.as_mv);
  }
  return res;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TransformationType get_wmtype(WarpedMotionParams* gm)
    {
  if (gm->wmmat[5] == (1 << WARPEDMODEL_PREC_BITS) && ((gm->wmmat[4]) == 0) &&
      gm->wmmat[2] == (1 << WARPEDMODEL_PREC_BITS) && ((gm->wmmat[3]) == 0)) {
    return ((byte)((((gm->wmmat[1]) == 0) && ((gm->wmmat[0]) == 0)) ? IDENTITY : TRANSLATION));
  }
  if (gm->wmmat[2] == gm->wmmat[5] && gm->wmmat[3] == -gm->wmmat[4])
    return ROTZOOM;
  else
    return AFFINE;
}


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_zero_mv(MV* mv)
    {
  return ((*(( uint32_t *)mv) == 0) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_equal_mv(MV* a, MV* b)
    {
  return ((*(( uint32_t *)a) == *(( uint32_t *)b)) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void clamp_mv(MV* mv, SubpelMvLimits* mv_limits)
    {
  mv->col = (short)(clamp(mv->col, mv_limits->col_min, mv_limits->col_max));
  mv->row = (short)(clamp(mv->row, mv_limits->row_min, mv_limits->row_max));
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void clamp_fullmv(FULLPEL_MV* mv, FullMvLimits* mv_limits)
    {
  mv->col = (short)(clamp(mv->col, mv_limits->col_min, mv_limits->col_max));
  mv->row = (short)(clamp(mv->row, mv_limits->row_min, mv_limits->row_max));
}

}

// The motion vector in units of full pixel
internal unsafe struct FULLPEL_MV
{
    public int16_t row;
    public int16_t col;
}

// The motion vector in units of 1/8-pel
internal unsafe struct MV
{
    public int16_t row;
    public int16_t col;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct int_mv
{
    [FieldOffset(0)] public uint32_t as_int;
    [FieldOffset(0)] public MV as_mv;
    [FieldOffset(0)] public FULLPEL_MV as_fullmv;
}

internal unsafe struct MV32
{
    public int32_t row;
    public int32_t col;
}

// The mv limit for fullpel mvs
internal unsafe struct FullMvLimits
{
    public int col_min;
    public int col_max;
    public int row_min;
    public int row_max;
}

// The mv limit for subpel mvs
internal unsafe struct SubpelMvLimits
{
    public int col_min;
    public int col_max;
    public int row_min;
    public int row_max;
}

internal unsafe struct WarpTypesAllowed
{
    public int global_warp_allowed;
    public int local_warp_allowed;
}

// The order of values in the wmmat matrix below is best described
// by the affine transformation:
//      [x'     (m2 m3 m0   [x
//  z .  y'  =   m4 m5 m1 *  y
//       1]       0  0 1)    1]
internal unsafe struct WarpedMotionParams
{
    public fixed int32_t wmmat[MAX_PARAMDIM];
    public int16_t alpha;
    public int16_t beta;
    public int16_t gamma;
    public int16_t delta;
    public TransformationType wmtype;
    public int8_t invalid;
}

internal unsafe struct CANDIDATE_MV
{
    public int_mv this_mv;
    public int_mv comp_mv;
}
