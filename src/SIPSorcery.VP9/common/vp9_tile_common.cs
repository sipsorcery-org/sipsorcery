//-----------------------------------------------------------------------------
// Filename: vp9_tile_common.cs
//
// Description: Port of:
//  - vp9/common/vp9_tile_common.h
//  - vp9/common/vp9_tile_common.c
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
 *  Copyright (c) 2010 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_tile_common
{
    // ---- vp9_tile_common.h ----


    // initializes 'tile->mi_(row|col)_(start|end)' for (row, col) based on
    // 'cm->log2_tile_(rows|cols)' & 'cm->mi_(rows|cols)'

    // ---- vp9_tile_common.c ----

    private const int MIN_TILE_WIDTH_B64 = 4;
    private const int MAX_TILE_WIDTH_B64 = 64;

    private static int get_tile_offset(int idx, int mis, int log2)
    {
  int sb_cols = mi_cols_aligned_to_sb(mis) >> MI_BLOCK_SIZE_LOG2;
  int offset = ((idx * sb_cols) >> log2) << MI_BLOCK_SIZE_LOG2;
  return VPXMIN(offset, mis);
}

    internal static void vp9_tile_set_row(TileInfo* tile, VP9_COMMON* cm, int row)
    {
  tile->mi_row_start = get_tile_offset(row, cm->mi_rows, cm->log2_tile_rows);
  tile->mi_row_end = get_tile_offset(row + 1, cm->mi_rows, cm->log2_tile_rows);
}

    internal static void vp9_tile_set_col(TileInfo* tile, VP9_COMMON* cm, int col)
    {
  tile->mi_col_start = get_tile_offset(col, cm->mi_cols, cm->log2_tile_cols);
  tile->mi_col_end = get_tile_offset(col + 1, cm->mi_cols, cm->log2_tile_cols);
}

    internal static void vp9_tile_init(TileInfo* tile, VP9_COMMON* cm, int row, int col)
    {
  vp9_tile_set_row(tile, cm, row);
  vp9_tile_set_col(tile, cm, col);
}

    private static int get_min_log2_tile_cols(int sb64_cols)
    {
  int min_log2 = 0;
  while ((MAX_TILE_WIDTH_B64 << min_log2) < sb64_cols) ++min_log2;
  return min_log2;
}

    private static int get_max_log2_tile_cols(int sb64_cols)
    {
  int max_log2 = 1;
  while ((sb64_cols >> max_log2) >= MIN_TILE_WIDTH_B64) ++max_log2;
  return max_log2 - 1;
}

    internal static void vp9_get_tile_n_bits(int mi_cols, int* min_log2_tile_cols, int* max_log2_tile_cols)
    {
  int sb64_cols = mi_cols_aligned_to_sb(mi_cols) >> MI_BLOCK_SIZE_LOG2;
  *min_log2_tile_cols = get_min_log2_tile_cols(sb64_cols);
  *max_log2_tile_cols = get_max_log2_tile_cols(sb64_cols);
  Debug.Assert(*min_log2_tile_cols <= *max_log2_tile_cols);
}
}

internal unsafe struct TileInfo
{
    public int mi_row_start;
    public int mi_row_end;
    public int mi_col_start;
    public int mi_col_end;
}
