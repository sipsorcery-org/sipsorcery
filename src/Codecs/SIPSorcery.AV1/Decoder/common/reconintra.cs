//-----------------------------------------------------------------------------
// Filename: reconintra.cs
//
// Description: Port of:
//  - av1/common/reconintra.h
//  - av1/common/reconintra.c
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

internal static unsafe partial class reconintra
{
    // ---- reconintra.h ----

    // Mapping of interintra to intra mode for use in the intra component
    internal static readonly PREDICTION_MODE* interintra_to_intra_mode = Tab.U8(
        DC_PRED, V_PRED, H_PRED, SMOOTH_PRED);

    // Mapping of intra mode to the interintra mode
    internal static readonly INTERINTRA_MODE* intra_to_interintra_mode = Tab.U8(
        II_DC_PRED, II_V_PRED, II_H_PRED, II_V_PRED, II_SMOOTH_PRED, II_V_PRED, II_H_PRED, II_H_PRED, II_V_PRED, II_SMOOTH_PRED, II_SMOOTH_PRED, 0, 0);

    internal const int FILTER_INTRA_SCALE_BITS = 4;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_is_directional_mode(PREDICTION_MODE mode)
    {
  return ((mode >= V_PRED && mode <= D67_PRED) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_is_diagonal_mode(PREDICTION_MODE mode)
    {
  return ((mode >= D45_PRED && mode <= D67_PRED) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_use_angle_delta(BLOCK_SIZE bsize)
    {
  return ((bsize >= BLOCK_8X8) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_allow_intrabc(AV1_COMMON* cm)
    {
  return ((((frame_is_intra_only(cm)) != 0) && cm->features.allow_screen_content_tools &&
         cm->features.allow_intrabc) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_filter_intra_allowed_bsize(AV1_COMMON* cm, BLOCK_SIZE bs)
    {
  if (((cm->seq_params->enable_filter_intra) == 0) || bs == BLOCK_INVALID) return 0;

  return ((block_size_wide[bs] <= 32 && block_size_high[bs] <= 32) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_filter_intra_allowed(AV1_COMMON* cm, MB_MODE_INFO* mbmi)
    {
  return ((mbmi->mode == DC_PRED &&
         mbmi->palette_mode_info.palette_size[0] == 0 &&
         ((av1_filter_intra_allowed_bsize(cm, mbmi->bsize)) != 0)) ? 1 : 0);
}

    internal static readonly int16_t* dr_intra_derivative = Tab.I16(
        0, 0, 0, 1023, 0, 0, 547, 0, 0, 372, 0, 0, 0, 0, 273, 0,
        0, 215, 0, 0, 178, 0, 0, 151, 0, 0, 132, 0, 0, 116, 0, 0,
        102, 0, 0, 0, 90, 0, 0, 80, 0, 0, 71, 0, 0, 64, 0, 0,
        57, 0, 0, 51, 0, 0, 45, 0, 0, 0, 40, 0, 0, 35, 0, 0,
        31, 0, 0, 27, 0, 0, 23, 0, 0, 19, 0, 0, 15, 0, 0, 0,
        0, 11, 0, 0, 7, 0, 0, 3, 0, 0);

    // Get the shift (up-scaled by 256) in X w.r.t a unit change in Y.
    // If angle > 0 && angle < 90, dx = -((int)(256 / t));
    // If angle > 90 && angle < 180, dx = (int)(256 / t);
    // If angle > 180 && angle < 270, dx = 1;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_dx(int angle)
    {
  if (angle > 0 && angle < 90) {
    return dr_intra_derivative[angle];
  } else if (angle > 90 && angle < 180) {
    return dr_intra_derivative[180 - angle];
  } else {
    // In this case, we are not really going to use dx. We may return any value.
    return 1;
  }
}

    // Get the shift (up-scaled by 256) in Y w.r.t a unit change in X.
    // If angle > 0 && angle < 90, dy = 1;
    // If angle > 90 && angle < 180, dy = (int)(256 * t);
    // If angle > 180 && angle < 270, dy = -((int)(256 * t));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_dy(int angle)
    {
  if (angle > 90 && angle < 180) {
    return dr_intra_derivative[angle - 90];
  } else if (angle > 180 && angle < 270) {
    return dr_intra_derivative[270 - angle];
  } else {
    // In this case, we are not really going to use dy. We may return any value.
    return 1;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_use_intra_edge_upsample(int bs0, int bs1, int delta, int type)
    {
  int d = abs(delta);
  int blk_wh = bs0 + bs1;
  if (d == 0 || d >= 40) return 0;
  return (((type != 0) ? (blk_wh <= 8) : (blk_wh <= 16)) ? 1 : 0);
}

    // ---- reconintra.c ----

    // enum (anonymous)
    internal const int NEED_LEFT = 1<<1;
    internal const int NEED_ABOVE = 1<<2;
    internal const int NEED_ABOVERIGHT = 1<<3;
    internal const int NEED_ABOVELEFT = 1<<4;
    internal const int NEED_BOTTOMLEFT = 1<<5;

    private const int INTRA_EDGE_FILT = 3;
    private const int INTRA_EDGE_TAPS = 5;
    private const int MAX_UPSAMPLE_SZ = 16;
    private const int NUM_INTRA_NEIGHBOUR_PIXELS = (MAX_TX_SIZE * 2 + 32);

    private static readonly uint8_t* extend_modes = Tab.U8(
        NEED_ABOVE|NEED_LEFT, NEED_ABOVE, NEED_LEFT, NEED_ABOVE|NEED_ABOVERIGHT, NEED_LEFT|NEED_ABOVE|NEED_ABOVELEFT, NEED_LEFT|NEED_ABOVE|NEED_ABOVELEFT, NEED_LEFT|NEED_ABOVE|NEED_ABOVELEFT, NEED_LEFT|NEED_BOTTOMLEFT, NEED_ABOVE|NEED_ABOVERIGHT, NEED_LEFT|NEED_ABOVE, NEED_LEFT|NEED_ABOVE, NEED_LEFT|NEED_ABOVE, NEED_LEFT|NEED_ABOVE|NEED_ABOVELEFT);

    // Tables to store if the top-right reference pixels are available. The flags
    // are represented with bits, packed into 8-bit integers. E.g., for the 32x32
    // blocks in a 128x128 superblock, the index of the "o" block is 10 (in raster
    // order), so its flag is stored at the 3rd bit of the 2nd entry in the table,
    // i.e. (table[10 / 8] >> (10 % 8)) & 1.
    //       . . . .
    //       . . . .
    //       . . o .
    //       . . . .
    private static readonly uint8_t* has_tr_4x4 = Tab.U8(
        255, 255, 255, 255, 85, 85, 85, 85, 119, 119, 119, 119, 85, 85, 85, 85,
        127, 127, 127, 127, 85, 85, 85, 85, 119, 119, 119, 119, 85, 85, 85, 85,
        255, 127, 255, 127, 85, 85, 85, 85, 119, 119, 119, 119, 85, 85, 85, 85,
        127, 127, 127, 127, 85, 85, 85, 85, 119, 119, 119, 119, 85, 85, 85, 85,
        255, 255, 255, 127, 85, 85, 85, 85, 119, 119, 119, 119, 85, 85, 85, 85,
        127, 127, 127, 127, 85, 85, 85, 85, 119, 119, 119, 119, 85, 85, 85, 85,
        255, 127, 255, 127, 85, 85, 85, 85, 119, 119, 119, 119, 85, 85, 85, 85,
        127, 127, 127, 127, 85, 85, 85, 85, 119, 119, 119, 119, 85, 85, 85, 85);
    private static readonly uint8_t* has_tr_4x8 = Tab.U8(
        255, 255, 255, 255, 119, 119, 119, 119, 127, 127, 127, 127, 119, 119, 119, 119,
        255, 127, 255, 127, 119, 119, 119, 119, 127, 127, 127, 127, 119, 119, 119, 119,
        255, 255, 255, 127, 119, 119, 119, 119, 127, 127, 127, 127, 119, 119, 119, 119,
        255, 127, 255, 127, 119, 119, 119, 119, 127, 127, 127, 127, 119, 119, 119, 119);
    private static readonly uint8_t* has_tr_8x4 = Tab.U8(
        255, 255, 0, 0, 85, 85, 0, 0, 119, 119, 0, 0, 85, 85, 0, 0,
        127, 127, 0, 0, 85, 85, 0, 0, 119, 119, 0, 0, 85, 85, 0, 0,
        255, 127, 0, 0, 85, 85, 0, 0, 119, 119, 0, 0, 85, 85, 0, 0,
        127, 127, 0, 0, 85, 85, 0, 0, 119, 119, 0, 0, 85, 85, 0, 0);
    private static readonly uint8_t* has_tr_8x8 = Tab.U8(
        255, 255, 85, 85, 119, 119, 85, 85, 127, 127, 85, 85, 119, 119, 85, 85,
        255, 127, 85, 85, 119, 119, 85, 85, 127, 127, 85, 85, 119, 119, 85, 85);
    private static readonly uint8_t* has_tr_8x16 = Tab.U8(
        255, 255, 119, 119, 127, 127, 119, 119, 255, 127, 119, 119, 127, 127, 119, 119);
    private static readonly uint8_t* has_tr_16x8 = Tab.U8(
        255, 0, 85, 0, 119, 0, 85, 0, 127, 0, 85, 0, 119, 0, 85, 0);
    private static readonly uint8_t* has_tr_16x16 = Tab.U8(
        255, 85, 119, 85, 127, 85, 119, 85);
    private static readonly uint8_t* has_tr_16x32 = Tab.U8(
        255, 119, 127, 119);
    private static readonly uint8_t* has_tr_32x16 = Tab.U8(
        15, 5, 7, 5);
    private static readonly uint8_t* has_tr_32x32 = Tab.U8(
        95, 87);
    private static readonly uint8_t* has_tr_32x64 = Tab.U8(
        127);
    private static readonly uint8_t* has_tr_64x32 = Tab.U8(
        19);
    private static readonly uint8_t* has_tr_64x64 = Tab.U8(
        7);
    private static readonly uint8_t* has_tr_64x128 = Tab.U8(
        3);
    private static readonly uint8_t* has_tr_128x64 = Tab.U8(
        1);
    private static readonly uint8_t* has_tr_128x128 = Tab.U8(
        1);
    private static readonly uint8_t* has_tr_4x16 = Tab.U8(
        255, 255, 255, 255, 127, 127, 127, 127, 255, 127, 255, 127, 127, 127, 127, 127,
        255, 255, 255, 127, 127, 127, 127, 127, 255, 127, 255, 127, 127, 127, 127, 127);
    private static readonly uint8_t* has_tr_16x4 = Tab.U8(
        255, 0, 0, 0, 85, 0, 0, 0, 119, 0, 0, 0, 85, 0, 0, 0,
        127, 0, 0, 0, 85, 0, 0, 0, 119, 0, 0, 0, 85, 0, 0, 0);
    private static readonly uint8_t* has_tr_8x32 = Tab.U8(
        255, 255, 127, 127, 255, 127, 127, 127);
    private static readonly uint8_t* has_tr_32x8 = Tab.U8(
        15, 0, 5, 0, 7, 0, 5, 0);
    private static readonly uint8_t* has_tr_16x64 = Tab.U8(
        255, 127);
    private static readonly uint8_t* has_tr_64x16 = Tab.U8(
        3, 1);

    private static readonly uint8_t** has_tr_tables = Tab.Ptrs<uint8_t>(
        (nint)has_tr_4x4, (nint)has_tr_4x8, (nint)has_tr_8x4, (nint)has_tr_8x8,
        (nint)has_tr_8x16, (nint)has_tr_16x8, (nint)has_tr_16x16, (nint)has_tr_16x32,
        (nint)has_tr_32x16, (nint)has_tr_32x32, (nint)has_tr_32x64, (nint)has_tr_64x32,
        (nint)has_tr_64x64, (nint)has_tr_64x128, (nint)has_tr_128x64, (nint)has_tr_128x128,
        (nint)has_tr_4x16, (nint)has_tr_16x4, (nint)has_tr_8x32, (nint)has_tr_32x8,
        (nint)has_tr_16x64, (nint)has_tr_64x16);

    private static readonly uint8_t* has_tr_vert_8x8 = Tab.U8(
        255, 255, 0, 0, 119, 119, 0, 0, 127, 127, 0, 0, 119, 119, 0, 0,
        255, 127, 0, 0, 119, 119, 0, 0, 127, 127, 0, 0, 119, 119, 0, 0);
    private static readonly uint8_t* has_tr_vert_16x16 = Tab.U8(
        255, 0, 119, 0, 127, 0, 119, 0);
    private static readonly uint8_t* has_tr_vert_32x32 = Tab.U8(
        15, 7);
    private static readonly uint8_t* has_tr_vert_64x64 = Tab.U8(
        3);

    // The _vert_* tables are like the ordinary tables above, but describe the
    // order we visit square blocks when doing a PARTITION_VERT_A or
    // PARTITION_VERT_B. This is the same order as normal except for on the last
    // split where we go vertically (TL, BL, TR, BR). We treat the rectangular block
    // as a pair of squares, which means that these tables work correctly for both
    // mixed vertical partition types.
    //
    // There are tables for each of the square sizes. Vertical rectangles (like
    // BLOCK_16X32) use their respective "non-vert" table
    private static readonly uint8_t** has_tr_vert_tables = Tab.Ptrs<uint8_t>(
        0, (nint)has_tr_4x8, 0, (nint)has_tr_vert_8x8,
        (nint)has_tr_8x16, 0, (nint)has_tr_vert_16x16, (nint)has_tr_16x32,
        0, (nint)has_tr_vert_32x32, (nint)has_tr_32x64, 0,
        (nint)has_tr_vert_64x64, (nint)has_tr_64x128, 0, (nint)has_tr_128x128);

    private static uint8_t* get_has_tr_table(PARTITION_TYPE partition, BLOCK_SIZE bsize)
    {
  uint8_t* ret = null;
  // If this is a mixed vertical partition, look up bsize in orders_vert.
  if (partition == PARTITION_VERT_A || partition == PARTITION_VERT_B) {
    Debug.Assert(bsize < BLOCK_SIZES);
    ret = has_tr_vert_tables[bsize];
  } else {
    ret = has_tr_tables[bsize];
  }
  Debug.Assert(ret != null);
  return ret;
}

    private static int has_top_right(BLOCK_SIZE sb_size, BLOCK_SIZE bsize, int mi_row, int mi_col, int top_available, int right_available, PARTITION_TYPE partition, TX_SIZE txsz, int row_off, int col_off, int ss_x, int ss_y)
    {
  if ((top_available == 0) || (right_available == 0)) return 0;

  int bw_unit = mi_size_wide[bsize];
  int plane_bw_unit = AOMMAX(bw_unit >> ss_x, 1);
  int top_right_count_unit = tx_size_wide_unit[txsz];

  if (row_off > 0) {  // Just need to check if enough pixels on the right.
    if (block_size_wide[bsize] > block_size_wide[BLOCK_64X64]) {
      // Special case: For 128x128 blocks, the transform unit whose
      // top-right corner is at the center of the block does in fact have
      // pixels available at its top-right corner.
      if (row_off == mi_size_high[BLOCK_64X64] >> ss_y &&
          col_off + top_right_count_unit == mi_size_wide[BLOCK_64X64] >> ss_x) {
        return 1;
      }
      int plane_bw_unit_64 = mi_size_wide[BLOCK_64X64] >> ss_x;
      int col_off_64 = col_off % plane_bw_unit_64;
      return ((col_off_64 + top_right_count_unit < plane_bw_unit_64) ? 1 : 0);
    }
    return ((col_off + top_right_count_unit < plane_bw_unit) ? 1 : 0);
  } else {
    // All top-right pixels are in the block above, which is already available.
    if (col_off + top_right_count_unit < plane_bw_unit) return 1;

    int bw_in_mi_log2 = mi_size_wide_log2[bsize];
    int bh_in_mi_log2 = mi_size_high_log2[bsize];
    int sb_mi_size = mi_size_high[sb_size];
    int blk_row_in_sb = (mi_row & (sb_mi_size - 1)) >> bh_in_mi_log2;
    int blk_col_in_sb = (mi_col & (sb_mi_size - 1)) >> bw_in_mi_log2;

    // Top row of superblock: so top-right pixels are in the top and/or
    // top-right superblocks, both of which are already available.
    if (blk_row_in_sb == 0) return 1;

    // Rightmost column of superblock (and not the top row): so top-right pixels
    // fall in the right superblock, which is not available yet.
    if (((blk_col_in_sb + 1) << bw_in_mi_log2) >= sb_mi_size) {
      return 0;
    }

    // General case (neither top row nor rightmost column): check if the
    // top-right block is coded before the current block.
    int this_blk_index = ((blk_row_in_sb + 0) << (MAX_MIB_SIZE_LOG2 - bw_in_mi_log2)) +
        blk_col_in_sb + 0;
    int idx1 = this_blk_index / 8;
    int idx2 = this_blk_index % 8;
    uint8_t* has_tr_table = get_has_tr_table(partition, bsize);
    return (has_tr_table[idx1] >> idx2) & 1;
  }
}

    // Similar to the has_tr_* tables, but store if the bottom-left reference
    // pixels are available.
    private static readonly uint8_t* has_bl_4x4 = Tab.U8(
        84, 85, 85, 85, 16, 17, 17, 17, 84, 85, 85, 85, 0, 1, 1, 1,
        84, 85, 85, 85, 16, 17, 17, 17, 84, 85, 85, 85, 0, 0, 1, 0,
        84, 85, 85, 85, 16, 17, 17, 17, 84, 85, 85, 85, 0, 1, 1, 1,
        84, 85, 85, 85, 16, 17, 17, 17, 84, 85, 85, 85, 0, 0, 0, 0,
        84, 85, 85, 85, 16, 17, 17, 17, 84, 85, 85, 85, 0, 1, 1, 1,
        84, 85, 85, 85, 16, 17, 17, 17, 84, 85, 85, 85, 0, 0, 1, 0,
        84, 85, 85, 85, 16, 17, 17, 17, 84, 85, 85, 85, 0, 1, 1, 1,
        84, 85, 85, 85, 16, 17, 17, 17, 84, 85, 85, 85, 0, 0, 0, 0);
    private static readonly uint8_t* has_bl_4x8 = Tab.U8(
        16, 17, 17, 17, 0, 1, 1, 1, 16, 17, 17, 17, 0, 0, 1, 0,
        16, 17, 17, 17, 0, 1, 1, 1, 16, 17, 17, 17, 0, 0, 0, 0,
        16, 17, 17, 17, 0, 1, 1, 1, 16, 17, 17, 17, 0, 0, 1, 0,
        16, 17, 17, 17, 0, 1, 1, 1, 16, 17, 17, 17, 0, 0, 0, 0);
    private static readonly uint8_t* has_bl_8x4 = Tab.U8(
        254, 255, 84, 85, 254, 255, 16, 17, 254, 255, 84, 85, 254, 255, 0, 1,
        254, 255, 84, 85, 254, 255, 16, 17, 254, 255, 84, 85, 254, 255, 0, 0,
        254, 255, 84, 85, 254, 255, 16, 17, 254, 255, 84, 85, 254, 255, 0, 1,
        254, 255, 84, 85, 254, 255, 16, 17, 254, 255, 84, 85, 254, 255, 0, 0);
    private static readonly uint8_t* has_bl_8x8 = Tab.U8(
        84, 85, 16, 17, 84, 85, 0, 1, 84, 85, 16, 17, 84, 85, 0, 0,
        84, 85, 16, 17, 84, 85, 0, 1, 84, 85, 16, 17, 84, 85, 0, 0);
    private static readonly uint8_t* has_bl_8x16 = Tab.U8(
        16, 17, 0, 1, 16, 17, 0, 0, 16, 17, 0, 1, 16, 17, 0, 0);
    private static readonly uint8_t* has_bl_16x8 = Tab.U8(
        254, 84, 254, 16, 254, 84, 254, 0, 254, 84, 254, 16, 254, 84, 254, 0);
    private static readonly uint8_t* has_bl_16x16 = Tab.U8(
        84, 16, 84, 0, 84, 16, 84, 0);
    private static readonly uint8_t* has_bl_16x32 = Tab.U8(
        16, 0, 16, 0);
    private static readonly uint8_t* has_bl_32x16 = Tab.U8(
        78, 14, 78, 14);
    private static readonly uint8_t* has_bl_32x32 = Tab.U8(
        4, 4);
    private static readonly uint8_t* has_bl_32x64 = Tab.U8(
        0);
    private static readonly uint8_t* has_bl_64x32 = Tab.U8(
        34);
    private static readonly uint8_t* has_bl_64x64 = Tab.U8(
        0);
    private static readonly uint8_t* has_bl_64x128 = Tab.U8(
        0);
    private static readonly uint8_t* has_bl_128x64 = Tab.U8(
        0);
    private static readonly uint8_t* has_bl_128x128 = Tab.U8(
        0);
    private static readonly uint8_t* has_bl_4x16 = Tab.U8(
        0, 1, 1, 1, 0, 0, 1, 0, 0, 1, 1, 1, 0, 0, 0, 0,
        0, 1, 1, 1, 0, 0, 1, 0, 0, 1, 1, 1, 0, 0, 0, 0);
    private static readonly uint8_t* has_bl_16x4 = Tab.U8(
        254, 254, 254, 84, 254, 254, 254, 16, 254, 254, 254, 84, 254, 254, 254, 0,
        254, 254, 254, 84, 254, 254, 254, 16, 254, 254, 254, 84, 254, 254, 254, 0);
    private static readonly uint8_t* has_bl_8x32 = Tab.U8(
        0, 1, 0, 0, 0, 1, 0, 0);
    private static readonly uint8_t* has_bl_32x8 = Tab.U8(
        238, 78, 238, 14, 238, 78, 238, 14);
    private static readonly uint8_t* has_bl_16x64 = Tab.U8(
        0, 0);
    private static readonly uint8_t* has_bl_64x16 = Tab.U8(
        42, 42);

    private static readonly uint8_t** has_bl_tables = Tab.Ptrs<uint8_t>(
        (nint)has_bl_4x4, (nint)has_bl_4x8, (nint)has_bl_8x4, (nint)has_bl_8x8,
        (nint)has_bl_8x16, (nint)has_bl_16x8, (nint)has_bl_16x16, (nint)has_bl_16x32,
        (nint)has_bl_32x16, (nint)has_bl_32x32, (nint)has_bl_32x64, (nint)has_bl_64x32,
        (nint)has_bl_64x64, (nint)has_bl_64x128, (nint)has_bl_128x64, (nint)has_bl_128x128,
        (nint)has_bl_4x16, (nint)has_bl_16x4, (nint)has_bl_8x32, (nint)has_bl_32x8,
        (nint)has_bl_16x64, (nint)has_bl_64x16);

    private static readonly uint8_t* has_bl_vert_8x8 = Tab.U8(
        254, 255, 16, 17, 254, 255, 0, 1, 254, 255, 16, 17, 254, 255, 0, 0,
        254, 255, 16, 17, 254, 255, 0, 1, 254, 255, 16, 17, 254, 255, 0, 0);
    private static readonly uint8_t* has_bl_vert_16x16 = Tab.U8(
        254, 16, 254, 0, 254, 16, 254, 0);
    private static readonly uint8_t* has_bl_vert_32x32 = Tab.U8(
        14, 14);
    private static readonly uint8_t* has_bl_vert_64x64 = Tab.U8(
        2);

    // The _vert_* tables are like the ordinary tables above, but describe the
    // order we visit square blocks when doing a PARTITION_VERT_A or
    // PARTITION_VERT_B. This is the same order as normal except for on the last
    // split where we go vertically (TL, BL, TR, BR). We treat the rectangular block
    // as a pair of squares, which means that these tables work correctly for both
    // mixed vertical partition types.
    //
    // There are tables for each of the square sizes. Vertical rectangles (like
    // BLOCK_16X32) use their respective "non-vert" table
    private static readonly uint8_t** has_bl_vert_tables = Tab.Ptrs<uint8_t>(
        0, (nint)has_bl_4x8, 0, (nint)has_bl_vert_8x8,
        (nint)has_bl_8x16, 0, (nint)has_bl_vert_16x16, (nint)has_bl_16x32,
        0, (nint)has_bl_vert_32x32, (nint)has_bl_32x64, 0,
        (nint)has_bl_vert_64x64, (nint)has_bl_64x128, 0, (nint)has_bl_128x128);

    private static uint8_t* get_has_bl_table(PARTITION_TYPE partition, BLOCK_SIZE bsize)
    {
  uint8_t* ret = null;
  // If this is a mixed vertical partition, look up bsize in orders_vert.
  if (partition == PARTITION_VERT_A || partition == PARTITION_VERT_B) {
    Debug.Assert(bsize < BLOCK_SIZES);
    ret = has_bl_vert_tables[bsize];
  } else {
    ret = has_bl_tables[bsize];
  }
  Debug.Assert(ret != null);
  return ret;
}

    private static int has_bottom_left(BLOCK_SIZE sb_size, BLOCK_SIZE bsize, int mi_row, int mi_col, int bottom_available, int left_available, PARTITION_TYPE partition, TX_SIZE txsz, int row_off, int col_off, int ss_x, int ss_y)
    {
  if ((bottom_available == 0) || (left_available == 0)) return 0;

  // Special case for 128x* blocks, when col_off is half the block width.
  // This is needed because 128x* superblocks are divided into 64x* blocks in
  // raster order
  if (block_size_wide[bsize] > block_size_wide[BLOCK_64X64] && col_off > 0) {
    int plane_bw_unit_64 = mi_size_wide[BLOCK_64X64] >> ss_x;
    int col_off_64 = col_off % plane_bw_unit_64;
    if (col_off_64 == 0) {
      // We are at the left edge of top-right or bottom-right 64x* block.
      int plane_bh_unit_64 = mi_size_high[BLOCK_64X64] >> ss_y;
      int row_off_64 = row_off % plane_bh_unit_64;
      int plane_bh_unit = AOMMIN(mi_size_high[bsize] >> ss_y, plane_bh_unit_64);
      // Check if all bottom-left pixels are in the left 64x* block (which is
      // already coded).
      return ((row_off_64 + tx_size_high_unit[txsz] < plane_bh_unit) ? 1 : 0);
    }
  }

  if (col_off > 0) {
    // Bottom-left pixels are in the bottom-left block, which is not available.
    return 0;
  } else {
    int bh_unit = mi_size_high[bsize];
    int plane_bh_unit = AOMMAX(bh_unit >> ss_y, 1);
    int bottom_left_count_unit = tx_size_high_unit[txsz];

    // All bottom-left pixels are in the left block, which is already available.
    if (row_off + bottom_left_count_unit < plane_bh_unit) return 1;

    int bw_in_mi_log2 = mi_size_wide_log2[bsize];
    int bh_in_mi_log2 = mi_size_high_log2[bsize];
    int sb_mi_size = mi_size_high[sb_size];
    int blk_row_in_sb = (mi_row & (sb_mi_size - 1)) >> bh_in_mi_log2;
    int blk_col_in_sb = (mi_col & (sb_mi_size - 1)) >> bw_in_mi_log2;

    // Leftmost column of superblock: so bottom-left pixels maybe in the left
    // and/or bottom-left superblocks. But only the left superblock is
    // available, so check if all required pixels fall in that superblock.
    if (blk_col_in_sb == 0) {
      int blk_start_row_off = blk_row_in_sb << (bh_in_mi_log2 + MI_SIZE_LOG2 - MI_SIZE_LOG2) >>
          ss_y;
      int row_off_in_sb = blk_start_row_off + row_off;
      int sb_height_unit = sb_mi_size >> ss_y;
      return ((row_off_in_sb + bottom_left_count_unit < sb_height_unit) ? 1 : 0);
    }

    // Bottom row of superblock (and not the leftmost column): so bottom-left
    // pixels fall in the bottom superblock, which is not available yet.
    if (((blk_row_in_sb + 1) << bh_in_mi_log2) >= sb_mi_size) return 0;

    // General case (neither leftmost column nor bottom row): check if the
    // bottom-left block is coded before the current block.
    int this_blk_index = ((blk_row_in_sb + 0) << (MAX_MIB_SIZE_LOG2 - bw_in_mi_log2)) +
        blk_col_in_sb + 0;
    int idx1 = this_blk_index / 8;
    int idx2 = this_blk_index % 8;
    uint8_t* has_bl_table = get_has_bl_table(partition, bsize);
    return (has_bl_table[idx1] >> idx2) & 1;
  }
}

    private static readonly A19<nint>* pred = Tab.Zeroed<A19<nint>>(13);
    private static readonly A2<A19<nint>>* dc_pred = Tab.Zeroed<A2<A19<nint>>>(2);

    private static void init_intra_predictors_internal()
    {
  Debug.Assert((int)((13 * sizeof(uint8_t)) / sizeof(uint8_t)) == INTRA_MODES);

  pred[V_PRED][TX_4X4] = (nint)((intra_pred_fn)(&aom_v_predictor_4x4_c)); 
  pred[V_PRED][TX_8X8] = (nint)((intra_pred_fn)(&aom_v_predictor_8x8_c));     
  pred[V_PRED][TX_16X16] = (nint)((intra_pred_fn)(&aom_v_predictor_16x16_c)); 
  pred[V_PRED][TX_32X32] = (nint)((intra_pred_fn)(&aom_v_predictor_32x32_c)); 
  pred[V_PRED][TX_64X64] = (nint)((intra_pred_fn)(&aom_v_predictor_64x64_c)); 
  pred[V_PRED][TX_4X8] = (nint)((intra_pred_fn)(&aom_v_predictor_4x8_c));     
  pred[V_PRED][TX_8X4] = (nint)((intra_pred_fn)(&aom_v_predictor_8x4_c));     
  pred[V_PRED][TX_8X16] = (nint)((intra_pred_fn)(&aom_v_predictor_8x16_c));   
  pred[V_PRED][TX_16X8] = (nint)((intra_pred_fn)(&aom_v_predictor_16x8_c));   
  pred[V_PRED][TX_16X32] = (nint)((intra_pred_fn)(&aom_v_predictor_16x32_c)); 
  pred[V_PRED][TX_32X16] = (nint)((intra_pred_fn)(&aom_v_predictor_32x16_c)); 
  pred[V_PRED][TX_32X64] = (nint)((intra_pred_fn)(&aom_v_predictor_32x64_c)); 
  pred[V_PRED][TX_64X32] = (nint)((intra_pred_fn)(&aom_v_predictor_64x32_c)); 
  pred[V_PRED][TX_4X16] = (nint)((intra_pred_fn)(&aom_v_predictor_4x16_c));   
  pred[V_PRED][TX_16X4] = (nint)((intra_pred_fn)(&aom_v_predictor_16x4_c));   
  pred[V_PRED][TX_8X32] = (nint)((intra_pred_fn)(&aom_v_predictor_8x32_c));   
  pred[V_PRED][TX_32X8] = (nint)((intra_pred_fn)(&aom_v_predictor_32x8_c));   
  pred[V_PRED][TX_16X64] = (nint)((intra_pred_fn)(&aom_v_predictor_16x64_c)); 
  pred[V_PRED][TX_64X16] = (nint)((intra_pred_fn)(&aom_v_predictor_64x16_c));
  pred[H_PRED][TX_4X4] = (nint)((intra_pred_fn)(&aom_h_predictor_4x4_c)); 
  pred[H_PRED][TX_8X8] = (nint)((intra_pred_fn)(&aom_h_predictor_8x8_c));     
  pred[H_PRED][TX_16X16] = (nint)((intra_pred_fn)(&aom_h_predictor_16x16_c)); 
  pred[H_PRED][TX_32X32] = (nint)((intra_pred_fn)(&aom_h_predictor_32x32_c)); 
  pred[H_PRED][TX_64X64] = (nint)((intra_pred_fn)(&aom_h_predictor_64x64_c)); 
  pred[H_PRED][TX_4X8] = (nint)((intra_pred_fn)(&aom_h_predictor_4x8_c));     
  pred[H_PRED][TX_8X4] = (nint)((intra_pred_fn)(&aom_h_predictor_8x4_c));     
  pred[H_PRED][TX_8X16] = (nint)((intra_pred_fn)(&aom_h_predictor_8x16_c));   
  pred[H_PRED][TX_16X8] = (nint)((intra_pred_fn)(&aom_h_predictor_16x8_c));   
  pred[H_PRED][TX_16X32] = (nint)((intra_pred_fn)(&aom_h_predictor_16x32_c)); 
  pred[H_PRED][TX_32X16] = (nint)((intra_pred_fn)(&aom_h_predictor_32x16_c)); 
  pred[H_PRED][TX_32X64] = (nint)((intra_pred_fn)(&aom_h_predictor_32x64_c)); 
  pred[H_PRED][TX_64X32] = (nint)((intra_pred_fn)(&aom_h_predictor_64x32_c)); 
  pred[H_PRED][TX_4X16] = (nint)((intra_pred_fn)(&aom_h_predictor_4x16_c));   
  pred[H_PRED][TX_16X4] = (nint)((intra_pred_fn)(&aom_h_predictor_16x4_c));   
  pred[H_PRED][TX_8X32] = (nint)((intra_pred_fn)(&aom_h_predictor_8x32_c));   
  pred[H_PRED][TX_32X8] = (nint)((intra_pred_fn)(&aom_h_predictor_32x8_c));   
  pred[H_PRED][TX_16X64] = (nint)((intra_pred_fn)(&aom_h_predictor_16x64_c)); 
  pred[H_PRED][TX_64X16] = (nint)((intra_pred_fn)(&aom_h_predictor_64x16_c));
  pred[PAETH_PRED][TX_4X4] = (nint)((intra_pred_fn)(&aom_paeth_predictor_4x4_c)); 
  pred[PAETH_PRED][TX_8X8] = (nint)((intra_pred_fn)(&aom_paeth_predictor_8x8_c));     
  pred[PAETH_PRED][TX_16X16] = (nint)((intra_pred_fn)(&aom_paeth_predictor_16x16_c)); 
  pred[PAETH_PRED][TX_32X32] = (nint)((intra_pred_fn)(&aom_paeth_predictor_32x32_c)); 
  pred[PAETH_PRED][TX_64X64] = (nint)((intra_pred_fn)(&aom_paeth_predictor_64x64_c)); 
  pred[PAETH_PRED][TX_4X8] = (nint)((intra_pred_fn)(&aom_paeth_predictor_4x8_c));     
  pred[PAETH_PRED][TX_8X4] = (nint)((intra_pred_fn)(&aom_paeth_predictor_8x4_c));     
  pred[PAETH_PRED][TX_8X16] = (nint)((intra_pred_fn)(&aom_paeth_predictor_8x16_c));   
  pred[PAETH_PRED][TX_16X8] = (nint)((intra_pred_fn)(&aom_paeth_predictor_16x8_c));   
  pred[PAETH_PRED][TX_16X32] = (nint)((intra_pred_fn)(&aom_paeth_predictor_16x32_c)); 
  pred[PAETH_PRED][TX_32X16] = (nint)((intra_pred_fn)(&aom_paeth_predictor_32x16_c)); 
  pred[PAETH_PRED][TX_32X64] = (nint)((intra_pred_fn)(&aom_paeth_predictor_32x64_c)); 
  pred[PAETH_PRED][TX_64X32] = (nint)((intra_pred_fn)(&aom_paeth_predictor_64x32_c)); 
  pred[PAETH_PRED][TX_4X16] = (nint)((intra_pred_fn)(&aom_paeth_predictor_4x16_c));   
  pred[PAETH_PRED][TX_16X4] = (nint)((intra_pred_fn)(&aom_paeth_predictor_16x4_c));   
  pred[PAETH_PRED][TX_8X32] = (nint)((intra_pred_fn)(&aom_paeth_predictor_8x32_c));   
  pred[PAETH_PRED][TX_32X8] = (nint)((intra_pred_fn)(&aom_paeth_predictor_32x8_c));   
  pred[PAETH_PRED][TX_16X64] = (nint)((intra_pred_fn)(&aom_paeth_predictor_16x64_c)); 
  pred[PAETH_PRED][TX_64X16] = (nint)((intra_pred_fn)(&aom_paeth_predictor_64x16_c));
  pred[SMOOTH_PRED][TX_4X4] = (nint)((intra_pred_fn)(&aom_smooth_predictor_4x4_c)); 
  pred[SMOOTH_PRED][TX_8X8] = (nint)((intra_pred_fn)(&aom_smooth_predictor_8x8_c));     
  pred[SMOOTH_PRED][TX_16X16] = (nint)((intra_pred_fn)(&aom_smooth_predictor_16x16_c)); 
  pred[SMOOTH_PRED][TX_32X32] = (nint)((intra_pred_fn)(&aom_smooth_predictor_32x32_c)); 
  pred[SMOOTH_PRED][TX_64X64] = (nint)((intra_pred_fn)(&aom_smooth_predictor_64x64_c)); 
  pred[SMOOTH_PRED][TX_4X8] = (nint)((intra_pred_fn)(&aom_smooth_predictor_4x8_c));     
  pred[SMOOTH_PRED][TX_8X4] = (nint)((intra_pred_fn)(&aom_smooth_predictor_8x4_c));     
  pred[SMOOTH_PRED][TX_8X16] = (nint)((intra_pred_fn)(&aom_smooth_predictor_8x16_c));   
  pred[SMOOTH_PRED][TX_16X8] = (nint)((intra_pred_fn)(&aom_smooth_predictor_16x8_c));   
  pred[SMOOTH_PRED][TX_16X32] = (nint)((intra_pred_fn)(&aom_smooth_predictor_16x32_c)); 
  pred[SMOOTH_PRED][TX_32X16] = (nint)((intra_pred_fn)(&aom_smooth_predictor_32x16_c)); 
  pred[SMOOTH_PRED][TX_32X64] = (nint)((intra_pred_fn)(&aom_smooth_predictor_32x64_c)); 
  pred[SMOOTH_PRED][TX_64X32] = (nint)((intra_pred_fn)(&aom_smooth_predictor_64x32_c)); 
  pred[SMOOTH_PRED][TX_4X16] = (nint)((intra_pred_fn)(&aom_smooth_predictor_4x16_c));   
  pred[SMOOTH_PRED][TX_16X4] = (nint)((intra_pred_fn)(&aom_smooth_predictor_16x4_c));   
  pred[SMOOTH_PRED][TX_8X32] = (nint)((intra_pred_fn)(&aom_smooth_predictor_8x32_c));   
  pred[SMOOTH_PRED][TX_32X8] = (nint)((intra_pred_fn)(&aom_smooth_predictor_32x8_c));   
  pred[SMOOTH_PRED][TX_16X64] = (nint)((intra_pred_fn)(&aom_smooth_predictor_16x64_c)); 
  pred[SMOOTH_PRED][TX_64X16] = (nint)((intra_pred_fn)(&aom_smooth_predictor_64x16_c));
  pred[SMOOTH_V_PRED][TX_4X4] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_4x4_c)); 
  pred[SMOOTH_V_PRED][TX_8X8] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_8x8_c));     
  pred[SMOOTH_V_PRED][TX_16X16] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_16x16_c)); 
  pred[SMOOTH_V_PRED][TX_32X32] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_32x32_c)); 
  pred[SMOOTH_V_PRED][TX_64X64] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_64x64_c)); 
  pred[SMOOTH_V_PRED][TX_4X8] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_4x8_c));     
  pred[SMOOTH_V_PRED][TX_8X4] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_8x4_c));     
  pred[SMOOTH_V_PRED][TX_8X16] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_8x16_c));   
  pred[SMOOTH_V_PRED][TX_16X8] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_16x8_c));   
  pred[SMOOTH_V_PRED][TX_16X32] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_16x32_c)); 
  pred[SMOOTH_V_PRED][TX_32X16] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_32x16_c)); 
  pred[SMOOTH_V_PRED][TX_32X64] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_32x64_c)); 
  pred[SMOOTH_V_PRED][TX_64X32] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_64x32_c)); 
  pred[SMOOTH_V_PRED][TX_4X16] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_4x16_c));   
  pred[SMOOTH_V_PRED][TX_16X4] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_16x4_c));   
  pred[SMOOTH_V_PRED][TX_8X32] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_8x32_c));   
  pred[SMOOTH_V_PRED][TX_32X8] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_32x8_c));   
  pred[SMOOTH_V_PRED][TX_16X64] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_16x64_c)); 
  pred[SMOOTH_V_PRED][TX_64X16] = (nint)((intra_pred_fn)(&aom_smooth_v_predictor_64x16_c));
  pred[SMOOTH_H_PRED][TX_4X4] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_4x4_c)); 
  pred[SMOOTH_H_PRED][TX_8X8] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_8x8_c));     
  pred[SMOOTH_H_PRED][TX_16X16] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_16x16_c)); 
  pred[SMOOTH_H_PRED][TX_32X32] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_32x32_c)); 
  pred[SMOOTH_H_PRED][TX_64X64] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_64x64_c)); 
  pred[SMOOTH_H_PRED][TX_4X8] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_4x8_c));     
  pred[SMOOTH_H_PRED][TX_8X4] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_8x4_c));     
  pred[SMOOTH_H_PRED][TX_8X16] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_8x16_c));   
  pred[SMOOTH_H_PRED][TX_16X8] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_16x8_c));   
  pred[SMOOTH_H_PRED][TX_16X32] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_16x32_c)); 
  pred[SMOOTH_H_PRED][TX_32X16] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_32x16_c)); 
  pred[SMOOTH_H_PRED][TX_32X64] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_32x64_c)); 
  pred[SMOOTH_H_PRED][TX_64X32] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_64x32_c)); 
  pred[SMOOTH_H_PRED][TX_4X16] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_4x16_c));   
  pred[SMOOTH_H_PRED][TX_16X4] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_16x4_c));   
  pred[SMOOTH_H_PRED][TX_8X32] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_8x32_c));   
  pred[SMOOTH_H_PRED][TX_32X8] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_32x8_c));   
  pred[SMOOTH_H_PRED][TX_16X64] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_16x64_c)); 
  pred[SMOOTH_H_PRED][TX_64X16] = (nint)((intra_pred_fn)(&aom_smooth_h_predictor_64x16_c));
  dc_pred[0][0][TX_4X4] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_4x4_c)); 
  dc_pred[0][0][TX_8X8] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_8x8_c));     
  dc_pred[0][0][TX_16X16] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_16x16_c)); 
  dc_pred[0][0][TX_32X32] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_32x32_c)); 
  dc_pred[0][0][TX_64X64] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_64x64_c)); 
  dc_pred[0][0][TX_4X8] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_4x8_c));     
  dc_pred[0][0][TX_8X4] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_8x4_c));     
  dc_pred[0][0][TX_8X16] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_8x16_c));   
  dc_pred[0][0][TX_16X8] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_16x8_c));   
  dc_pred[0][0][TX_16X32] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_16x32_c)); 
  dc_pred[0][0][TX_32X16] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_32x16_c)); 
  dc_pred[0][0][TX_32X64] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_32x64_c)); 
  dc_pred[0][0][TX_64X32] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_64x32_c)); 
  dc_pred[0][0][TX_4X16] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_4x16_c));   
  dc_pred[0][0][TX_16X4] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_16x4_c));   
  dc_pred[0][0][TX_8X32] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_8x32_c));   
  dc_pred[0][0][TX_32X8] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_32x8_c));   
  dc_pred[0][0][TX_16X64] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_16x64_c)); 
  dc_pred[0][0][TX_64X16] = (nint)((intra_pred_fn)(&aom_dc_128_predictor_64x16_c));
  dc_pred[0][1][TX_4X4] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_4x4_c)); 
  dc_pred[0][1][TX_8X8] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_8x8_c));     
  dc_pred[0][1][TX_16X16] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_16x16_c)); 
  dc_pred[0][1][TX_32X32] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_32x32_c)); 
  dc_pred[0][1][TX_64X64] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_64x64_c)); 
  dc_pred[0][1][TX_4X8] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_4x8_c));     
  dc_pred[0][1][TX_8X4] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_8x4_c));     
  dc_pred[0][1][TX_8X16] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_8x16_c));   
  dc_pred[0][1][TX_16X8] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_16x8_c));   
  dc_pred[0][1][TX_16X32] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_16x32_c)); 
  dc_pred[0][1][TX_32X16] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_32x16_c)); 
  dc_pred[0][1][TX_32X64] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_32x64_c)); 
  dc_pred[0][1][TX_64X32] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_64x32_c)); 
  dc_pred[0][1][TX_4X16] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_4x16_c));   
  dc_pred[0][1][TX_16X4] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_16x4_c));   
  dc_pred[0][1][TX_8X32] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_8x32_c));   
  dc_pred[0][1][TX_32X8] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_32x8_c));   
  dc_pred[0][1][TX_16X64] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_16x64_c)); 
  dc_pred[0][1][TX_64X16] = (nint)((intra_pred_fn)(&aom_dc_top_predictor_64x16_c));
  dc_pred[1][0][TX_4X4] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_4x4_c)); 
  dc_pred[1][0][TX_8X8] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_8x8_c));     
  dc_pred[1][0][TX_16X16] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_16x16_c)); 
  dc_pred[1][0][TX_32X32] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_32x32_c)); 
  dc_pred[1][0][TX_64X64] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_64x64_c)); 
  dc_pred[1][0][TX_4X8] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_4x8_c));     
  dc_pred[1][0][TX_8X4] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_8x4_c));     
  dc_pred[1][0][TX_8X16] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_8x16_c));   
  dc_pred[1][0][TX_16X8] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_16x8_c));   
  dc_pred[1][0][TX_16X32] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_16x32_c)); 
  dc_pred[1][0][TX_32X16] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_32x16_c)); 
  dc_pred[1][0][TX_32X64] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_32x64_c)); 
  dc_pred[1][0][TX_64X32] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_64x32_c)); 
  dc_pred[1][0][TX_4X16] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_4x16_c));   
  dc_pred[1][0][TX_16X4] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_16x4_c));   
  dc_pred[1][0][TX_8X32] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_8x32_c));   
  dc_pred[1][0][TX_32X8] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_32x8_c));   
  dc_pred[1][0][TX_16X64] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_16x64_c)); 
  dc_pred[1][0][TX_64X16] = (nint)((intra_pred_fn)(&aom_dc_left_predictor_64x16_c));
  dc_pred[1][1][TX_4X4] = (nint)((intra_pred_fn)(&aom_dc_predictor_4x4_c)); 
  dc_pred[1][1][TX_8X8] = (nint)((intra_pred_fn)(&aom_dc_predictor_8x8_c));     
  dc_pred[1][1][TX_16X16] = (nint)((intra_pred_fn)(&aom_dc_predictor_16x16_c)); 
  dc_pred[1][1][TX_32X32] = (nint)((intra_pred_fn)(&aom_dc_predictor_32x32_c)); 
  dc_pred[1][1][TX_64X64] = (nint)((intra_pred_fn)(&aom_dc_predictor_64x64_c)); 
  dc_pred[1][1][TX_4X8] = (nint)((intra_pred_fn)(&aom_dc_predictor_4x8_c));     
  dc_pred[1][1][TX_8X4] = (nint)((intra_pred_fn)(&aom_dc_predictor_8x4_c));     
  dc_pred[1][1][TX_8X16] = (nint)((intra_pred_fn)(&aom_dc_predictor_8x16_c));   
  dc_pred[1][1][TX_16X8] = (nint)((intra_pred_fn)(&aom_dc_predictor_16x8_c));   
  dc_pred[1][1][TX_16X32] = (nint)((intra_pred_fn)(&aom_dc_predictor_16x32_c)); 
  dc_pred[1][1][TX_32X16] = (nint)((intra_pred_fn)(&aom_dc_predictor_32x16_c)); 
  dc_pred[1][1][TX_32X64] = (nint)((intra_pred_fn)(&aom_dc_predictor_32x64_c)); 
  dc_pred[1][1][TX_64X32] = (nint)((intra_pred_fn)(&aom_dc_predictor_64x32_c)); 
  dc_pred[1][1][TX_4X16] = (nint)((intra_pred_fn)(&aom_dc_predictor_4x16_c));   
  dc_pred[1][1][TX_16X4] = (nint)((intra_pred_fn)(&aom_dc_predictor_16x4_c));   
  dc_pred[1][1][TX_8X32] = (nint)((intra_pred_fn)(&aom_dc_predictor_8x32_c));   
  dc_pred[1][1][TX_32X8] = (nint)((intra_pred_fn)(&aom_dc_predictor_32x8_c));   
  dc_pred[1][1][TX_16X64] = (nint)((intra_pred_fn)(&aom_dc_predictor_16x64_c)); 
  dc_pred[1][1][TX_64X16] = (nint)((intra_pred_fn)(&aom_dc_predictor_64x16_c));

}

    // Directional prediction, zone 1: 0 < angle < 90
    internal static void av1_dr_prediction_z1_c(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left, int upsample_above, int dx, int dy)
    {
  int r; int c; int x; int @base; int shift; int val;

  _ = left;
  _ = dy;
  Debug.Assert(dy == 1);
  Debug.Assert(dx > 0);

  int max_base_x = ((bw + bh) - 1) << upsample_above;
  int frac_bits = 6 - upsample_above;
  int base_inc = 1 << upsample_above;
  x = dx;
  for (r = 0; r < bh; ++r, dst += stride, x += dx) {
    @base = x >> frac_bits;
    shift = ((x << upsample_above) & 0x3F) >> 1;

    if (@base >= max_base_x) {
      for (int i = r; i < bh; ++i) {
        memset(dst, above[max_base_x], bw * sizeof(uint8_t));
        dst += stride;
      }
      return;
    }

    for (c = 0; c < bw; ++c, @base += base_inc) {
      if (@base < max_base_x) {
        val = above[@base] * (32 - shift) + above[@base + 1] * shift;
        dst[c] = (byte)(ROUND_POWER_OF_TWO(val, 5));
      } else {
        dst[c] = above[max_base_x];
      }
    }
  }
}

    // Directional prediction, zone 2: 90 < angle < 180
    internal static void av1_dr_prediction_z2_c(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left, int upsample_above, int upsample_left, int dx, int dy)
    {
  Debug.Assert(dx > 0);
  Debug.Assert(dy > 0);

  int min_base_x = -(1 << upsample_above);
  int min_base_y = -(1 << upsample_left);
  _ = min_base_y;
  int frac_bits_x = 6 - upsample_above;
  int frac_bits_y = 6 - upsample_left;

  for (int r = 0; r < bh; ++r) {
    for (int c = 0; c < bw; ++c) {
      int val;
      int y = r + 1;
      int x = (c << 6) - y * dx;
      int base_x = x >> frac_bits_x;
      if (base_x >= min_base_x) {
        int shift = ((x * (1 << upsample_above)) & 0x3F) >> 1;
        val = above[base_x] * (32 - shift) + above[base_x + 1] * shift;
        val = ROUND_POWER_OF_TWO(val, 5);
      } else {
        x = c + 1;
        y = (r << 6) - x * dy;
        int base_y = y >> frac_bits_y;
        Debug.Assert(base_y >= min_base_y);
        int shift = ((y * (1 << upsample_left)) & 0x3F) >> 1;
        val = left[base_y] * (32 - shift) + left[base_y + 1] * shift;
        val = ROUND_POWER_OF_TWO(val, 5);
      }
      dst[c] = (byte)val;
    }
    dst += stride;
  }
}

    // Directional prediction, zone 3: 180 < angle < 270
    internal static void av1_dr_prediction_z3_c(uint8_t* dst, ptrdiff_t stride, int bw, int bh, uint8_t* above, uint8_t* left, int upsample_left, int dx, int dy)
    {
  int r; int c; int y; int @base; int shift; int val;

  _ = above;
  _ = dx;

  Debug.Assert(dx == 1);
  Debug.Assert(dy > 0);

  int max_base_y = (bw + bh - 1) << upsample_left;
  int frac_bits = 6 - upsample_left;
  int base_inc = 1 << upsample_left;
  y = dy;
  for (c = 0; c < bw; ++c, y += dy) {
    @base = y >> frac_bits;
    shift = ((y << upsample_left) & 0x3F) >> 1;

    for (r = 0; r < bh; ++r, @base += base_inc) {
      if (@base < max_base_y) {
        val = left[@base] * (32 - shift) + left[@base + 1] * shift;
        dst[r * stride + c] = (byte)(ROUND_POWER_OF_TWO(val, 5));
      } else {
        for (; r < bh; ++r) dst[r * stride + c] = left[max_base_y];
        break;
      }
    }
  }
}

    private static void dr_predictor(uint8_t* dst, ptrdiff_t stride, TX_SIZE tx_size, uint8_t* above, uint8_t* left, int upsample_above, int upsample_left, int angle)
    {
  int dx = av1_get_dx(angle);
  int dy = av1_get_dy(angle);
  int bw = tx_size_wide[tx_size];
  int bh = tx_size_high[tx_size];
  Debug.Assert(angle > 0 && angle < 270);

  if (angle > 0 && angle < 90) {
    av1_dr_prediction_z1_c(dst, stride, bw, bh, above, left, upsample_above, dx,
                         dy);
  } else if (angle > 90 && angle < 180) {
    av1_dr_prediction_z2_c(dst, stride, bw, bh, above, left, upsample_above,
                         upsample_left, dx, dy);
  } else if (angle > 180 && angle < 270) {
    av1_dr_prediction_z3_c(dst, stride, bw, bh, above, left, upsample_left, dx,
                         dy);
  } else if (angle == 90) {
    ((intra_pred_fn)pred[V_PRED][tx_size])(dst, stride, above, left);
  } else if (angle == 180) {
    ((intra_pred_fn)pred[H_PRED][tx_size])(dst, stride, above, left);
  }
}

    internal static readonly A8<A8<int8_t>>* av1_filter_intra_taps = Tab.Make<A8<A8<int8_t>>, sbyte>(
        -6, 10, 0, 0, 0, 12, 0, 0, -5, 2, 10, 0, 0, 9, 0, 0,
        -3, 1, 1, 10, 0, 7, 0, 0, -3, 1, 1, 2, 10, 5, 0, 0,
        -4, 6, 0, 0, 0, 2, 12, 0, -3, 2, 6, 0, 0, 2, 9, 0,
        -3, 2, 2, 6, 0, 2, 7, 0, -3, 1, 2, 2, 6, 3, 5, 0,
        -10, 16, 0, 0, 0, 10, 0, 0, -6, 0, 16, 0, 0, 6, 0, 0,
        -4, 0, 0, 16, 0, 4, 0, 0, -2, 0, 0, 0, 16, 2, 0, 0,
        -10, 16, 0, 0, 0, 0, 10, 0, -6, 0, 16, 0, 0, 0, 6, 0,
        -4, 0, 0, 16, 0, 0, 4, 0, -2, 0, 0, 0, 16, 0, 2, 0,
        -8, 8, 0, 0, 0, 16, 0, 0, -8, 0, 8, 0, 0, 16, 0, 0,
        -8, 0, 0, 8, 0, 16, 0, 0, -8, 0, 0, 0, 8, 16, 0, 0,
        -4, 4, 0, 0, 0, 0, 16, 0, -4, 0, 4, 0, 0, 0, 16, 0,
        -4, 0, 0, 4, 0, 0, 16, 0, -4, 0, 0, 0, 4, 0, 16, 0,
        -2, 8, 0, 0, 0, 10, 0, 0, -1, 3, 8, 0, 0, 6, 0, 0,
        -1, 2, 3, 8, 0, 4, 0, 0, 0, 1, 2, 3, 8, 2, 0, 0,
        -1, 4, 0, 0, 0, 3, 10, 0, -1, 3, 4, 0, 0, 4, 6, 0,
        -1, 2, 3, 4, 0, 4, 4, 0, -1, 2, 2, 3, 4, 3, 3, 0,
        -12, 14, 0, 0, 0, 14, 0, 0, -10, 0, 14, 0, 0, 12, 0, 0,
        -9, 0, 0, 14, 0, 11, 0, 0, -8, 0, 0, 0, 14, 10, 0, 0,
        -10, 12, 0, 0, 0, 0, 14, 0, -9, 1, 12, 0, 0, 0, 12, 0,
        -8, 0, 0, 12, 0, 1, 11, 0, -7, 0, 0, 1, 12, 1, 9, 0);

    internal static void av1_filter_intra_predictor_c(uint8_t* dst, ptrdiff_t stride, TX_SIZE tx_size, uint8_t* above, uint8_t* left, int mode)
    {
  int r; int c;
  A33<uint8_t>* buffer = stackalloc A33<uint8_t>[33];
  int bw = tx_size_wide[tx_size];
  int bh = tx_size_high[tx_size];

  Debug.Assert(bw <= 32 && bh <= 32);

  for (r = 0; r < bh; ++r) buffer[r + 1][0] = left[r];
  memcpy((void*)&buffer[0], &above[-1], (nuint)((bw + 1) * sizeof(uint8_t)));

  for (r = 1; r < bh + 1; r += 2)
    for (c = 1; c < bw + 1; c += 4) {
      uint8_t p0 = buffer[r - 1][c - 1];
      uint8_t p1 = buffer[r - 1][c];
      uint8_t p2 = buffer[r - 1][c + 1];
      uint8_t p3 = buffer[r - 1][c + 2];
      uint8_t p4 = buffer[r - 1][c + 3];
      uint8_t p5 = buffer[r][c - 1];
      uint8_t p6 = buffer[r + 1][c - 1];
      for (int k = 0; k < 8; ++k) {
        int r_offset = k >> 2;
        int c_offset = k & 0x03;
        int pr = av1_filter_intra_taps[mode][k][0] * p0 +
                 av1_filter_intra_taps[mode][k][1] * p1 +
                 av1_filter_intra_taps[mode][k][2] * p2 +
                 av1_filter_intra_taps[mode][k][3] * p3 +
                 av1_filter_intra_taps[mode][k][4] * p4 +
                 av1_filter_intra_taps[mode][k][5] * p5 +
                 av1_filter_intra_taps[mode][k][6] * p6;
        // Section 7.11.2.3 specifies the right-hand side of the assignment as
        //   Clip1( Round2Signed( pr, INTRA_FILTER_SCALE_BITS ) ).
        // Since Clip1() clips a negative value to 0, it is safe to replace
        // Round2Signed() with Round2().
        buffer[r + r_offset][c + c_offset] =
            clip_pixel(ROUND_POWER_OF_TWO(pr, FILTER_INTRA_SCALE_BITS));
      }
    }

  for (r = 0; r < bh; ++r) {
    memcpy(dst, &buffer[r + 1][1], bw * sizeof(uint8_t));
    dst += stride;
  }
}

    private static int is_smooth(MB_MODE_INFO* mbmi, int plane)
    {
  if (plane == 0) {
    PREDICTION_MODE mode = mbmi->mode;
    return ((mode == SMOOTH_PRED || mode == SMOOTH_V_PRED ||
            mode == SMOOTH_H_PRED) ? 1 : 0);
  } else {
    // uv_mode is not set for inter blocks, so need to explicitly
    // detect that case.
    if ((is_inter_block(mbmi)) != 0) return 0;

    UV_PREDICTION_MODE uv_mode = mbmi->uv_mode;
    return ((uv_mode == UV_SMOOTH_PRED || uv_mode == UV_SMOOTH_V_PRED ||
            uv_mode == UV_SMOOTH_H_PRED) ? 1 : 0);
  }
}

    private static int get_intra_edge_filter_type(MACROBLOCKD* xd, int plane)
    {
  MB_MODE_INFO* above;
  MB_MODE_INFO* left;

  if (plane == 0) {
    above = xd->above_mbmi;
    left = xd->left_mbmi;
  } else {
    above = xd->chroma_above_mbmi;
    left = xd->chroma_left_mbmi;
  }

  return ((((above != null) && ((is_smooth(above, plane)) != 0)) || ((left != null) && ((is_smooth(left, plane)) != 0))) ? 1 : 0);
}

    private static int intra_edge_filter_strength(int bs0, int bs1, int delta, int type)
    {
  int d = abs(delta);
  int strength = 0;

  int blk_wh = bs0 + bs1;
  if (type == 0) {
    if (blk_wh <= 8) {
      if (d >= 56) strength = 1;
    } else if (blk_wh <= 12) {
      if (d >= 40) strength = 1;
    } else if (blk_wh <= 16) {
      if (d >= 40) strength = 1;
    } else if (blk_wh <= 24) {
      if (d >= 8) strength = 1;
      if (d >= 16) strength = 2;
      if (d >= 32) strength = 3;
    } else if (blk_wh <= 32) {
      if (d >= 1) strength = 1;
      if (d >= 4) strength = 2;
      if (d >= 32) strength = 3;
    } else {
      if (d >= 1) strength = 3;
    }
  } else {
    if (blk_wh <= 8) {
      if (d >= 40) strength = 1;
      if (d >= 64) strength = 2;
    } else if (blk_wh <= 16) {
      if (d >= 20) strength = 1;
      if (d >= 48) strength = 2;
    } else if (blk_wh <= 24) {
      if (d >= 4) strength = 3;
    } else {
      if (d >= 1) strength = 3;
    }
  }
  return strength;
}

    internal static void av1_filter_intra_edge_c(uint8_t* p, int sz, int strength)
    {
  if (strength == 0) return;

  int* kernel__flat = stackalloc int[15] { 0, 4, 8, 4, 0, 0, 5, 6, 5, 0, 2, 4, 4, 4, 2 }; A5<int>* kernel = (A5<int>*)kernel__flat;
  int filt = strength - 1;
  uint8_t* edge = stackalloc uint8_t[129];

  memcpy(edge, p, sz * sizeof(uint8_t));
  for (int i = 1; i < sz; i++) {
    int s = 0;
    for (int j = 0; j < INTRA_EDGE_TAPS; j++) {
      int k = i - 2 + j;
      k = (k < 0) ? 0 : k;
      k = (k > sz - 1) ? sz - 1 : k;
      s += edge[k] * kernel[filt][j];
    }
    s = (s + 8) >> 4;
    p[i] = (byte)s;
  }
}

    private static void filter_intra_edge_corner(uint8_t* p_above, uint8_t* p_left)
    {
  int* kernel = stackalloc int[3] { 5, 6, 5 };

  int s = (p_left[0] * kernel[0]) + (p_above[-1] * kernel[1]) +
          (p_above[0] * kernel[2]);
  s = (s + 8) >> 4;
  p_above[-1] = (byte)s;
  p_left[-1] = (byte)s;
}

    internal static void av1_upsample_intra_edge_c(uint8_t* p, int sz)
    {
  // interpolate half-sample positions
  Debug.Assert(sz <= MAX_UPSAMPLE_SZ);

  uint8_t* @in = stackalloc uint8_t[MAX_UPSAMPLE_SZ+3];
  // copy p[-1..(sz-1)] and extend first and last samples
  @in[0] = p[-1];
  @in[1] = p[-1];
  for (int i = 0; i < sz; i++) {
    @in[i + 2] = p[i];
  }
  @in[sz + 2] = p[sz - 1];

  // interpolate half-sample edge positions
  p[-2] = @in[0];
  for (int i = 0; i < sz; i++) {
    int s = -@in[i] + (9 * @in[i + 1]) + (9 * @in[i + 2]) - @in[i + 3];
    s = clip_pixel((s + 8) >> 4);
    p[2 * i - 1] = (byte)s;
    p[2 * i] = @in[i + 2];
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void copy_above_row_lbd(uint8_t* above_row, uint8_t* above_ref, int n_copy)
    {
  if (n_copy == 4) {
    memcpy(above_row, above_ref, 4);
  } else if (n_copy == 8) {
    memcpy(above_row, above_ref, 8);
  } else if (n_copy == 16) {
    memcpy(above_row, above_ref, 16);
  } else if (n_copy == 32) {
    memcpy(above_row, above_ref, 32);
  } else if (n_copy == 64) {
    memcpy(above_row, above_ref, 64);
  } else if (n_copy == 128) {
    memcpy(above_row, above_ref, 128);
  } else {
    memcpy(above_row, above_ref, n_copy);
  }
}

    private static void build_directional_and_filter_intra_predictors(uint8_t* @ref, int ref_stride, uint8_t* dst, int dst_stride, PREDICTION_MODE mode, int p_angle, FILTER_INTRA_MODE filter_intra_mode, TX_SIZE tx_size, int disable_edge_filter, int n_top_px, int n_topright_px, int n_left_px, int n_bottomleft_px, int intra_edge_filter_type)
    {
  int i;
  uint8_t* above_ref = @ref - ref_stride;
  uint8_t* left_ref = @ref - 1;
  int txwpx = tx_size_wide[tx_size];
  int txhpx = tx_size_high[tx_size];
  int is_dr_mode = av1_is_directional_mode(mode);
  int use_filter_intra = ((filter_intra_mode != FILTER_INTRA_MODES) ? 1 : 0);
  Debug.Assert((use_filter_intra != 0) || (is_dr_mode != 0));
  _ = is_dr_mode;
  int need_above = (((use_filter_intra != 0) || (p_angle < 180)) ? 1 : 0);
  int need_left = (((use_filter_intra != 0) || (p_angle > 90)) ? 1 : 0);
  int need_above_left = 1;

  Debug.Assert(n_top_px >= 0);
  Debug.Assert(n_topright_px >= -1);
  Debug.Assert(n_left_px >= 0);
  Debug.Assert(n_bottomleft_px >= -1);

  if (((need_above == 0) && n_left_px == 0) || ((need_left == 0) && n_top_px == 0)) {
    int val;
    if (need_left != 0) {
      val = (n_top_px > 0) ? above_ref[0] : 129;
    } else {
      val = (n_left_px > 0) ? left_ref[0] : 127;
    }
    for (i = 0; i < txhpx; ++i) {
      memset(dst, val, txwpx);
      dst += dst_stride;
    }
    return;
  }

  uint8_t* left_data = stackalloc uint8_t[NUM_INTRA_NEIGHBOUR_PIXELS];
  uint8_t* above_data = stackalloc uint8_t[NUM_INTRA_NEIGHBOUR_PIXELS];
  uint8_t* above_row = above_data + 16;
  uint8_t* left_col = left_data + 16;

  // NEED_LEFT
  if (need_left != 0) {
    int num_left_pixels_needed = txhpx + (n_bottomleft_px >= 0 ? txwpx : 0);
    if (n_left_px > 0) {
      int n_left_copy = n_left_px + (n_bottomleft_px > 0 ? n_bottomleft_px : 0);
      Debug.Assert(n_left_copy > 0);
      for (i = 0; i < n_left_copy; i++) left_col[i] = left_ref[i * ref_stride];
      if (i < num_left_pixels_needed)
        memset(&left_col[i], left_col[i - 1], num_left_pixels_needed - i);
    } else {
      uint8_t val = (byte)((n_top_px > 0) ? above_ref[0] : 129);
      memset(left_col, val, num_left_pixels_needed);
    }
  }

  // NEED_ABOVE
  if (need_above != 0) {
    int num_top_pixels_needed = txwpx + (n_topright_px >= 0 ? txhpx : 0);
    if (n_top_px > 0) {
      int n_top_copy = n_top_px + (n_topright_px > 0 ? n_topright_px : 0);
      copy_above_row_lbd(above_row, above_ref, n_top_copy);
      if (n_top_copy < num_top_pixels_needed)
        memset(&above_row[n_top_copy], above_row[n_top_copy - 1],
               num_top_pixels_needed - n_top_copy);
    } else {
      uint8_t val = (byte)((n_left_px > 0) ? left_ref[0] : 127);
      memset(above_row, val, num_top_pixels_needed);
    }
  }

  // Pure vertical (90 deg) and horizontal (180 deg) directional predictors do
  // not require the top-left corner pixel or intra edge filtering.
  if (use_filter_intra == 0) {
    if (p_angle == 90) {
      ((intra_pred_fn)pred[V_PRED][tx_size])(dst, dst_stride, above_row, left_col);
      return;
    }
    if (p_angle == 180) {
      ((intra_pred_fn)pred[H_PRED][tx_size])(dst, dst_stride, above_row, left_col);
      return;
    }
  }

  // Zero the 16-byte prefix, any uninitialized top-right / bottom-left span
  // (when n_topright_px < 0 or n_bottomleft_px < 0), and the SIMD over-read
  // tail for Valgrind/MemorySanitizer.
  int tail_zero = (txwpx + txhpx == 128) ? 16 : 32;
  memset(above_data, 0, 16);
  memset(left_data, 0, 16);
  if (need_above != 0) {
    int num_top_pixels_needed = txwpx + (n_topright_px >= 0 ? txhpx : 0);
    Debug.Assert(num_top_pixels_needed >= 0 &&
           num_top_pixels_needed <= txwpx + txhpx);
    memset(above_row + num_top_pixels_needed, 0,
           (txwpx + txhpx + tail_zero) - num_top_pixels_needed);
  }
  if (need_left != 0) {
    int num_left_pixels_needed = txhpx + (n_bottomleft_px >= 0 ? txwpx : 0);
    Debug.Assert(num_left_pixels_needed >= 0 &&
           num_left_pixels_needed <= txhpx + txwpx);
    memset(left_col + num_left_pixels_needed, 0,
           (txhpx + txwpx + tail_zero) - num_left_pixels_needed);
  }

  if (need_above_left != 0) {
    if (n_top_px > 0 && n_left_px > 0) {
      above_row[-1] = above_ref[-1];
    } else if (n_top_px > 0) {
      above_row[-1] = above_ref[0];
    } else if (n_left_px > 0) {
      above_row[-1] = left_ref[0];
    } else {
      above_row[-1] = 128;
    }
    left_col[-1] = above_row[-1];
  }

  if (use_filter_intra != 0) {
    av1_filter_intra_predictor_c(dst, dst_stride, tx_size, above_row, left_col,
                               filter_intra_mode);
    return;
  }

  Debug.Assert(is_dr_mode != 0);
  int upsample_above = 0;
  int upsample_left = 0;
  if (disable_edge_filter == 0) {
    int need_right = ((p_angle < 90) ? 1 : 0);
    int need_bottom = ((p_angle > 180) ? 1 : 0);
    if (p_angle != 90 && p_angle != 180) {
      Debug.Assert(need_above_left != 0);
      int ab_le = 1;
      if ((need_above != 0) && (need_left != 0) && (txwpx + txhpx >= 24)) {
        filter_intra_edge_corner(above_row, left_col);
      }
      if ((need_above != 0) && n_top_px > 0) {
        int strength = intra_edge_filter_strength(
            txwpx, txhpx, p_angle - 90, intra_edge_filter_type);
        int n_px = n_top_px + ab_le + ((need_right != 0) ? txhpx : 0);
        av1_filter_intra_edge_c(above_row - ab_le, n_px, strength);
      }
      if ((need_left != 0) && n_left_px > 0) {
        int strength = intra_edge_filter_strength(
            txhpx, txwpx, p_angle - 180, intra_edge_filter_type);
        int n_px = n_left_px + ab_le + ((need_bottom != 0) ? txwpx : 0);
        av1_filter_intra_edge_c(left_col - ab_le, n_px, strength);
      }
    }
    upsample_above = av1_use_intra_edge_upsample(txwpx, txhpx, p_angle - 90,
                                                 intra_edge_filter_type);
    if ((need_above != 0) && (upsample_above != 0)) {
      int n_px = txwpx + ((need_right != 0) ? txhpx : 0);
      av1_upsample_intra_edge_c(above_row, n_px);
    }
    upsample_left = av1_use_intra_edge_upsample(txhpx, txwpx, p_angle - 180,
                                                intra_edge_filter_type);
    if ((need_left != 0) && (upsample_left != 0)) {
      int n_px = txhpx + ((need_bottom != 0) ? txwpx : 0);
      av1_upsample_intra_edge_c(left_col, n_px);
    }
  }
  dr_predictor(dst, dst_stride, tx_size, above_row, left_col, upsample_above,
               upsample_left, p_angle);
}

    // This function generates the pred data of a given block for non-directional
    // intra prediction modes (i.e., DC, SMOOTH, SMOOTH_H, SMOOTH_V and PAETH).
    private static void build_non_directional_intra_predictors(uint8_t* @ref, int ref_stride, uint8_t* dst, int dst_stride, PREDICTION_MODE mode, TX_SIZE tx_size, int n_top_px, int n_left_px)
    {
  uint8_t* above_ref = @ref - ref_stride;
  uint8_t* left_ref = @ref - 1;
  int txwpx = tx_size_wide[tx_size];
  int txhpx = tx_size_high[tx_size];
  int need_left = extend_modes[mode] & NEED_LEFT;
  int need_above = extend_modes[mode] & NEED_ABOVE;
  int need_above_left = extend_modes[mode] & NEED_ABOVELEFT;
  int i = 0;
  Debug.Assert(n_top_px >= 0);
  Debug.Assert(n_left_px >= 0);
  Debug.Assert(mode == DC_PRED || mode == SMOOTH_PRED || mode == SMOOTH_V_PRED ||
         mode == SMOOTH_H_PRED || mode == PAETH_PRED);

  if (((need_above == 0) && n_left_px == 0) || ((need_left == 0) && n_top_px == 0)) {
    int val = 0;
    if (need_left != 0) {
      val = (n_top_px > 0) ? above_ref[0] : 129;
    } else {
      val = (n_left_px > 0) ? left_ref[0] : 127;
    }
    for (i = 0; i < txhpx; ++i) {
      memset(dst, val, txwpx);
      dst += dst_stride;
    }
    return;
  }

  uint8_t* left_data = stackalloc uint8_t[NUM_INTRA_NEIGHBOUR_PIXELS];
  uint8_t* above_data = stackalloc uint8_t[NUM_INTRA_NEIGHBOUR_PIXELS];
  uint8_t* above_row = above_data + 16;
  uint8_t* left_col = left_data + 16;

  if (need_left != 0) {
    if (n_left_px > 0) {
      for (i = 0; i < n_left_px; i++) left_col[i] = left_ref[i * ref_stride];
      if (i < txhpx) memset(&left_col[i], left_col[i - 1], txhpx - i);
    } else {
      uint8_t val = (byte)((n_top_px > 0) ? above_ref[0] : 129);
      memset(left_col, val, txhpx);
    }
  }

  if (need_above != 0) {
    if (LIKELY(n_top_px == txwpx)) {
      copy_above_row_lbd(above_row, above_ref, txwpx);
    } else if (n_top_px > 0) {
      copy_above_row_lbd(above_row, above_ref, n_top_px);
      memset(&above_row[n_top_px], above_row[n_top_px - 1], txwpx - n_top_px);
    } else {
      uint8_t val = (byte)((n_left_px > 0) ? left_ref[0] : 127);
      memset(above_row, val, txwpx);
    }
  }

  if (need_above_left != 0) {
    // aom_paeth_predictor_{4x4,8x4}_ssse3 load 8 bytes from left and above
    // before shuffling with a runtime mask; zero bytes 4..7 to avoid
    // uninitialized reads under Valgrind/MemorySanitizer (see aomedia:2752).
    if (txhpx == 4) memset(left_col + 4, 0, 4);
    if (txwpx == 4) memset(above_row + 4, 0, 4);
    if (n_top_px > 0 && n_left_px > 0) {
      above_row[-1] = above_ref[-1];
    } else if (n_top_px > 0) {
      above_row[-1] = above_ref[0];
    } else if (n_left_px > 0) {
      above_row[-1] = left_ref[0];
    } else {
      above_row[-1] = 128;
    }
    left_col[-1] = above_row[-1];
  }

  if (mode == DC_PRED) {
    ((intra_pred_fn)dc_pred[((n_left_px > 0) ? 1 : 0)][((n_top_px > 0) ? 1 : 0)][tx_size])(dst, dst_stride, above_row,
                                                  left_col);
  } else {
    ((intra_pred_fn)pred[mode][tx_size])(dst, dst_stride, above_row, left_col);
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static BLOCK_SIZE scale_chroma_bsize(BLOCK_SIZE bsize, int subsampling_x, int subsampling_y)
    {
  Debug.Assert(subsampling_x >= 0 && subsampling_x < 2);
  Debug.Assert(subsampling_y >= 0 && subsampling_y < 2);
  BLOCK_SIZE bs = bsize;
  switch (bsize) {
    case BLOCK_4X4:
      if (subsampling_x == 1 && subsampling_y == 1)
        bs = BLOCK_8X8;
      else if (subsampling_x == 1)
        bs = BLOCK_8X4;
      else if (subsampling_y == 1)
        bs = BLOCK_4X8;
      break;
    case BLOCK_4X8:
      if (subsampling_x == 1 && subsampling_y == 1)
        bs = BLOCK_8X8;
      else if (subsampling_x == 1)
        bs = BLOCK_8X8;
      else if (subsampling_y == 1)
        bs = BLOCK_4X8;
      break;
    case BLOCK_8X4:
      if (subsampling_x == 1 && subsampling_y == 1)
        bs = BLOCK_8X8;
      else if (subsampling_x == 1)
        bs = BLOCK_8X4;
      else if (subsampling_y == 1)
        bs = BLOCK_8X8;
      break;
    case BLOCK_4X16:
      if (subsampling_x == 1 && subsampling_y == 1)
        bs = BLOCK_8X16;
      else if (subsampling_x == 1)
        bs = BLOCK_8X16;
      else if (subsampling_y == 1)
        bs = BLOCK_4X16;
      break;
    case BLOCK_16X4:
      if (subsampling_x == 1 && subsampling_y == 1)
        bs = BLOCK_16X8;
      else if (subsampling_x == 1)
        bs = BLOCK_16X4;
      else if (subsampling_y == 1)
        bs = BLOCK_16X8;
      break;
    default: break;
  }
  return bs;
}

    private static void predict_palette_block(MACROBLOCKD* xd, int wpx, int txwpx, int txhpx, int x, int y, uint8_t* dst, int dst_stride, int plane, int is_hbd)
    {
  int r; int c;
  MB_MODE_INFO* mbmi = xd->mi[0];
  uint8_t* map = xd->plane[((plane != 0) ? 1 : 0)].color_index_map +
                             xd->color_index_map_offset[((plane != 0) ? 1 : 0)];
  uint16_t* palette = mbmi->palette_mode_info.palette_colors + plane * PALETTE_MAX_SIZE;
  if (is_hbd != 0) {
    uint16_t* dst16 = CONVERT_TO_SHORTPTR(dst);
    for (r = 0; r < txhpx; ++r) {
      for (c = 0; c < txwpx; ++c) {
        dst16[r * dst_stride + c] = palette[map[(r + y) * wpx + c + x]];
      }
    }
  } else {
    for (r = 0; r < txhpx; ++r) {
      for (c = 0; c < txwpx; ++c) {
        dst[r * dst_stride + c] = (uint8_t)palette[map[(r + y) * wpx + c + x]];
      }
    }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void predict_intra_block_internal(MACROBLOCKD* xd, BLOCK_SIZE sb_size, int enable_intra_edge_filter, int wpx, int hpx, TX_SIZE tx_size, PREDICTION_MODE mode, int angle_delta, int use_palette, FILTER_INTRA_MODE filter_intra_mode, uint8_t* @ref, int ref_stride, uint8_t* dst, int dst_stride, int col_off, int row_off, int plane)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  int txwpx = tx_size_wide[tx_size];
  int txhpx = tx_size_high[tx_size];
  int x = col_off << MI_SIZE_LOG2;
  int y = row_off << MI_SIZE_LOG2;
  int is_hbd = is_cur_buf_hbd(xd);

  Debug.Assert(mode < INTRA_MODES);

  if (UNLIKELY(use_palette)) {
    predict_palette_block(xd, wpx, txwpx, txhpx, x, y, dst, dst_stride, plane,
                          is_hbd);
    return;
  }

  MACROBLOCKD_PLANE* pd = &xd->plane[plane];
  int ss_x = pd->subsampling_x;
  int ss_y = pd->subsampling_y;
  int have_top = (((row_off != 0) || ((ss_y != 0) ? xd->chroma_up_available : xd->up_available)) ? 1 : 0);
  int have_left = (((col_off != 0) || ((ss_x != 0) ? xd->chroma_left_available : xd->left_available)) ? 1 : 0);

  // Distance between the right edge of this prediction block to
  // the frame right edge
  int xr = (xd->mb_to_right_edge >> (3 + ss_x)) + wpx - x - txwpx;
  // Distance between the bottom edge of this prediction block to
  // the frame bottom edge
  int yd = (xd->mb_to_bottom_edge >> (3 + ss_y)) + hpx - y - txhpx;
  int use_filter_intra = ((filter_intra_mode != FILTER_INTRA_MODES) ? 1 : 0);
  int is_dr_mode = av1_is_directional_mode(mode);

  int n_top_px = (have_top != 0) ? clamp(xr + txwpx, 0, txwpx) : 0;
  int n_left_px = (have_left != 0) ? clamp(yd + txhpx, 0, txhpx) : 0;
  if ((use_filter_intra == 0) && (is_dr_mode == 0)) {
    build_non_directional_intra_predictors(@ref, ref_stride, dst, dst_stride,
                                           mode, tx_size, n_top_px, n_left_px);
    return;
  }

  int p_angle = 0;
  int n_topright_px = -1;
  int n_bottomleft_px = -1;

  if (is_dr_mode != 0) {
    p_angle = mode_to_angle_map[mode] + angle_delta;
    if (p_angle < 90) {
      n_topright_px = 0;
      if ((have_top != 0) && xr > 0) {
        int mi_col = -xd->mb_to_left_edge >> (3 + MI_SIZE_LOG2);
        int txw = tx_size_wide_unit[tx_size];
        if (mi_col + ((col_off + txw) << ss_x) < xd->tile.mi_col_end) {
          int mi_row = -xd->mb_to_top_edge >> (3 + MI_SIZE_LOG2);
          BLOCK_SIZE bsize = mbmi->bsize;
          if ((ss_x != 0) || (ss_y != 0)) bsize = scale_chroma_bsize(bsize, ss_x, ss_y);
          if ((has_top_right(sb_size, bsize, mi_row, mi_col, 1, 1,
                            mbmi->partition, tx_size, row_off, col_off, ss_x,
                            ss_y)) != 0) {
            n_topright_px = AOMMIN(xr, txwpx);
          }
        }
      }
    } else if (p_angle > 180) {
      n_bottomleft_px = 0;
      if ((have_left != 0) && yd > 0) {
        int mi_row = -xd->mb_to_top_edge >> (3 + MI_SIZE_LOG2);
        int txh = tx_size_high_unit[tx_size];
        if (mi_row + ((row_off + txh) << ss_y) < xd->tile.mi_row_end) {
          int mi_col = -xd->mb_to_left_edge >> (3 + MI_SIZE_LOG2);
          BLOCK_SIZE bsize = mbmi->bsize;
          if ((ss_x != 0) || (ss_y != 0)) bsize = scale_chroma_bsize(bsize, ss_x, ss_y);
          if ((has_bottom_left(sb_size, bsize, mi_row, mi_col, 1, 1,
                              mbmi->partition, tx_size, row_off, col_off, ss_x,
                              ss_y)) != 0) {
            n_bottomleft_px = AOMMIN(yd, txhpx);
          }
        }
      }
    }
  }

  int disable_edge_filter = ((enable_intra_edge_filter == 0) ? 1 : 0);
  int intra_edge_filter_type = ((disable_edge_filter == 0) && (use_filter_intra == 0) && p_angle != 90 &&
       p_angle != 180)
          ? get_intra_edge_filter_type(xd, plane)
          : 0;
  build_directional_and_filter_intra_predictors(
      @ref, ref_stride, dst, dst_stride, mode, p_angle, filter_intra_mode,
      tx_size, disable_edge_filter, n_top_px, n_topright_px, n_left_px,
      n_bottomleft_px, intra_edge_filter_type);
}

    internal static void av1_predict_intra_block(MACROBLOCKD* xd, BLOCK_SIZE sb_size, int enable_intra_edge_filter, int wpx, int hpx, TX_SIZE tx_size, PREDICTION_MODE mode, int angle_delta, int use_palette, FILTER_INTRA_MODE filter_intra_mode, uint8_t* @ref, int ref_stride, uint8_t* dst, int dst_stride, int col_off, int row_off, int plane)
    {
  predict_intra_block_internal(xd, sb_size, enable_intra_edge_filter, wpx, hpx,
                               tx_size, mode, angle_delta, use_palette,
                               filter_intra_mode, @ref, ref_stride, dst,
                               dst_stride, col_off, row_off, plane);
}

    internal static void av1_predict_intra_block_facade(AV1_COMMON* cm, MACROBLOCKD* xd, int plane, int blk_col, int blk_row, TX_SIZE tx_size)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  MACROBLOCKD_PLANE* pd = &xd->plane[plane];
  int dst_stride = pd->dst.stride;
  uint8_t* dst = &pd->dst.buf[(blk_row * dst_stride + blk_col) << MI_SIZE_LOG2];
  PREDICTION_MODE mode = (plane == AOM_PLANE_Y) ? mbmi->mode : get_uv_mode(mbmi->uv_mode);
  int use_palette = ((mbmi->palette_mode_info.palette_size[((plane != 0) ? 1 : 0)] > 0) ? 1 : 0);
  FILTER_INTRA_MODE filter_intra_mode = (byte)((plane == AOM_PLANE_Y && ((mbmi->filter_intra_mode_info.use_filter_intra) != 0))
          ? mbmi->filter_intra_mode_info.filter_intra_mode
          : FILTER_INTRA_MODES);
  int angle_delta = mbmi->angle_delta[((plane != AOM_PLANE_Y) ? 1 : 0)] * ANGLE_STEP;
  SequenceHeader* seq_params = cm->seq_params;

  if (UNLIKELY(plane != AOM_PLANE_Y && mbmi->uv_mode == UV_CFL_PRED)) {
    CFL_CTX* cfl = &xd->cfl;
    CFL_PRED_TYPE pred_plane = get_cfl_pred_type(plane);
    if (!cfl->dc_pred_is_cached[pred_plane]) {
      predict_intra_block_internal(
          xd, seq_params->sb_size, seq_params->enable_intra_edge_filter,
          pd->width, pd->height, tx_size, mode, angle_delta, use_palette,
          filter_intra_mode, dst, dst_stride, dst, dst_stride, blk_col, blk_row,
          plane);
      if (cfl->use_dc_pred_cache) {
        cfl_store_dc_pred(xd, dst, pred_plane, tx_size_wide[tx_size]);
        cfl->dc_pred_is_cached[pred_plane] = true;
      }
    } else {
      cfl_load_dc_pred(xd, dst, dst_stride, tx_size, pred_plane);
    }
    av1_cfl_predict_block(xd, dst, dst_stride, tx_size, plane);
    return;
  }
  predict_intra_block_internal(
      xd, seq_params->sb_size, seq_params->enable_intra_edge_filter, pd->width,
      pd->height, tx_size, mode, angle_delta, use_palette, filter_intra_mode,
      dst, dst_stride, dst, dst_stride, blk_col, blk_row, plane);
}

    internal static void av1_init_intra_predictors()
    {
  aom_once(&init_intra_predictors_internal);
}
}
