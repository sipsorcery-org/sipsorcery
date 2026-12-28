//-----------------------------------------------------------------------------
// Filename: av1_loopfilter.cs
//
// Description: Port of:
//  - av1/common/av1_loopfilter.h
//  - av1/common/av1_loopfilter.c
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

internal static unsafe partial class av1_loopfilter
{
    // ---- av1_loopfilter.h ----

    internal const int MAX_LOOP_FILTER = 63;
    internal const int MAX_SHARPNESS = 7;

    internal const int SIMD_WIDTH = 16;

    // enum lf_path
    internal const int LF_PATH_420 = 0;
    internal const int LF_PATH_444 = 1;
    internal const int LF_PATH_SLOW = 2;

    /*!\cond */
    // enum (anonymous)
    internal const int VERT_EDGE = 0;
    internal const int HORZ_EDGE = 1;
    internal const int NUM_EDGE_DIRS = 2;





    /*!\endcond */

    /* assorted loopfilter functions which get used elsewhere */

    // ---- av1_loopfilter.c ----

    // enum (anonymous)
    internal const int USE_SINGLE = 0;
    internal const int USE_DUAL = 1;
    internal const int USE_QUAD = 2;

    private static readonly A2<SEG_LVL_FEATURES>* seg_lvl_lf_lut = Tab.Make<A2<SEG_LVL_FEATURES>, byte>(
        SEG_LVL_ALT_LF_Y_V, SEG_LVL_ALT_LF_Y_H, SEG_LVL_ALT_LF_U, SEG_LVL_ALT_LF_U, SEG_LVL_ALT_LF_V, SEG_LVL_ALT_LF_V);

    private static readonly A2<int>* delta_lf_id_lut = Tab.Make<A2<int>, int>(
        0, 1, 2, 2, 3, 3);

    private static readonly int* mode_lf_lut = Tab.I32(
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 0,
        1, 1, 1, 1, 1, 1, 1, 0, 1);

    private static void update_sharpness(loop_filter_info_n* lfi, int sharpness_lvl)
    {
  int lvl;

  // For each possible value for the loop filter fill out limits
  for (lvl = 0; lvl <= MAX_LOOP_FILTER; lvl++) {
    // Set loop filter parameters that control sharpness.
    int block_inside_limit = lvl >> (((sharpness_lvl > 0) ? 1 : 0) + ((sharpness_lvl > 4) ? 1 : 0));

    if (sharpness_lvl > 0) {
      if (block_inside_limit > (9 - sharpness_lvl))
        block_inside_limit = (9 - sharpness_lvl);
    }

    if (block_inside_limit < 1) block_inside_limit = 1;

    memset(lfi->lfthr[lvl].lim, block_inside_limit, SIMD_WIDTH);
    memset(lfi->lfthr[lvl].mblim, (2 * (lvl + 2) + block_inside_limit),
           SIMD_WIDTH);
  }
}

    private static uint8_t get_filter_level(AV1_COMMON* cm, loop_filter_info_n* lfi_n, int dir_idx, int plane, MB_MODE_INFO* mbmi)
    {
  int segment_id = mbmi->segment_id;
  if ((cm->delta_q_info.delta_lf_present_flag) != 0) {
    int8_t delta_lf;
    if ((cm->delta_q_info.delta_lf_multi) != 0) {
      int delta_lf_idx = delta_lf_id_lut[plane][dir_idx];
      delta_lf = mbmi->delta_lf[delta_lf_idx];
    } else {
      delta_lf = mbmi->delta_lf_from_base;
    }
    int base_level;
    if (plane == 0)
      base_level = cm->lf.filter_level[dir_idx];
    else if (plane == 1)
      base_level = cm->lf.filter_level_u;
    else
      base_level = cm->lf.filter_level_v;
    int lvl_seg = clamp(delta_lf + base_level, 0, MAX_LOOP_FILTER);
    Debug.Assert(plane >= 0 && plane <= 2);
    int seg_lf_feature_id = seg_lvl_lf_lut[plane][dir_idx];
    if ((segfeature_active(&cm->seg, (byte)segment_id, (byte)seg_lf_feature_id)) != 0) {
      int data = get_segdata(&cm->seg, segment_id, (byte)seg_lf_feature_id);
      lvl_seg = clamp(lvl_seg + data, 0, MAX_LOOP_FILTER);
    }

    if ((cm->lf.mode_ref_delta_enabled) != 0) {
      int scale = 1 << (lvl_seg >> 5);
      lvl_seg += cm->lf.ref_deltas[mbmi->ref_frame[0]] * scale;
      if (mbmi->ref_frame[0] > INTRA_FRAME)
        lvl_seg += cm->lf.mode_deltas[mode_lf_lut[mbmi->mode]] * scale;
      lvl_seg = clamp(lvl_seg, 0, MAX_LOOP_FILTER);
    }
    return (byte)lvl_seg;
  } else {
    return lfi_n->lvl[plane][segment_id][dir_idx][mbmi->ref_frame[0]]
                     [mode_lf_lut[mbmi->mode]];
  }
}

    internal static void av1_loop_filter_init(AV1_COMMON* cm)
    {
  Debug.Assert(MB_MODE_COUNT == (int)((25 * sizeof(int)) / sizeof(int)));
  loop_filter_info_n* lfi = &cm->lf_info;
  loopfilter* lf = &cm->lf;
  int lvl;

  // init limits for given sharpness
  update_sharpness(lfi, lf->sharpness_level);

  // init hev threshold const vectors
  for (lvl = 0; lvl <= MAX_LOOP_FILTER; lvl++)
    memset(lfi->lfthr[lvl].hev_thr, (lvl >> 4), SIMD_WIDTH);
}

    // Update the loop filter for the current frame.
    // This should be called before loop_filter_rows(),
    // av1_loop_filter_frame() calls this function directly.
    internal static void av1_loop_filter_frame_init(AV1_COMMON* cm, int plane_start, int plane_end)
    {
  int* filt_lvl = stackalloc int[MAX_MB_PLANE]; int* filt_lvl_r = stackalloc int[MAX_MB_PLANE];
  int plane;
  int seg_id;
  // n_shift is the multiplier for lf_deltas
  // the multiplier is 1 for when filter_lvl is between 0 and 31;
  // 2 when filter_lvl is between 32 and 63
  loop_filter_info_n* lfi = &cm->lf_info;
  loopfilter* lf = &cm->lf;
  segmentation* seg = &cm->seg;

  // update sharpness limits
  update_sharpness(lfi, lf->sharpness_level);

  filt_lvl[0] = cm->lf.filter_level[0];
  filt_lvl[1] = cm->lf.filter_level_u;
  filt_lvl[2] = cm->lf.filter_level_v;

  filt_lvl_r[0] = cm->lf.filter_level[1];
  filt_lvl_r[1] = cm->lf.filter_level_u;
  filt_lvl_r[2] = cm->lf.filter_level_v;

  Debug.Assert(plane_start >= AOM_PLANE_Y);
  Debug.Assert(plane_end <= MAX_MB_PLANE);

  for (plane = plane_start; plane < plane_end; plane++) {
    if (plane == 0 && (filt_lvl[0] == 0) && (filt_lvl_r[0] == 0))
      break;
    else if (plane == 1 && (filt_lvl[1] == 0))
      continue;
    else if (plane == 2 && (filt_lvl[2] == 0))
      continue;

    for (seg_id = 0; seg_id < MAX_SEGMENTS; seg_id++) {
      for (int dir = 0; dir < 2; ++dir) {
        int lvl_seg = (dir == 0) ? filt_lvl[plane] : filt_lvl_r[plane];
        int seg_lf_feature_id = seg_lvl_lf_lut[plane][dir];
        if ((segfeature_active(seg, (byte)seg_id, (byte)seg_lf_feature_id)) != 0) {
          int data = get_segdata(&cm->seg, seg_id, (byte)seg_lf_feature_id);
          lvl_seg = clamp(lvl_seg + data, 0, MAX_LOOP_FILTER);
        }

        if ((lf->mode_ref_delta_enabled) == 0) {
          // we could get rid of this if we assume that deltas are set to
          // zero when not in use; encoder always uses deltas
          memset((void*)&(lfi->lvl[plane][seg_id][dir]), lvl_seg,
                 (16 * sizeof(uint8_t)));
        } else {
          int @ref; int mode;
          int scale = 1 << (lvl_seg >> 5);
          int intra_lvl = lvl_seg + lf->ref_deltas[INTRA_FRAME] * scale;
          lfi->lvl[plane][seg_id][dir][INTRA_FRAME][0] =
              (byte)(clamp(intra_lvl, 0, MAX_LOOP_FILTER));

          for (@ref = LAST_FRAME; @ref < REF_FRAMES; ++@ref) {
            for (mode = 0; mode < MAX_MODE_LF_DELTAS; ++mode) {
              int inter_lvl = lvl_seg + lf->ref_deltas[@ref] * scale +
                                    lf->mode_deltas[mode] * scale;
              lfi->lvl[plane][seg_id][dir][@ref][mode] =
                  (byte)(clamp(inter_lvl, 0, MAX_LOOP_FILTER));
            }
          }
        }
      }
    }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TX_SIZE get_transform_size(MACROBLOCKD* xd, MB_MODE_INFO* mbmi, int mi_row, int mi_col, int plane, int ss_x, int ss_y)
    {
  Debug.Assert(mbmi != null);
  if ((xd != null) && ((xd->lossless[mbmi->segment_id]) != 0)) return TX_4X4;

  TX_SIZE tx_size = (plane == AOM_PLANE_Y)
                        ? mbmi->tx_size
                        : av1_get_max_uv_txsize(mbmi->bsize, ss_x, ss_y);
  Debug.Assert(tx_size < TX_SIZES_ALL);
  if ((plane == AOM_PLANE_Y) && ((is_inter_block(mbmi)) != 0) && ((mbmi->skip_txfm) == 0)) {
    BLOCK_SIZE sb_type = mbmi->bsize;
    int blk_row = mi_row & (mi_size_high[sb_type] - 1);
    int blk_col = mi_col & (mi_size_wide[sb_type] - 1);
    TX_SIZE mb_tx_size = mbmi->inter_tx_size[av1_get_txb_size_index(sb_type, blk_row, blk_col)];
    Debug.Assert(mb_tx_size < TX_SIZES_ALL);
    tx_size = mb_tx_size;
  }

  return tx_size;
}

    private static readonly int* tx_dim_to_filter_length = Tab.I32(
        4, 8, 14, 14, 14);

    // Return TX_SIZE from get_transform_size(), so it is plane and direction
    // aware
    private static TX_SIZE set_lpf_parameters(AV1_DEBLOCKING_PARAMETERS* @params, ptrdiff_t mode_step, AV1_COMMON* cm, MACROBLOCKD* xd, EDGE_DIR edge_dir, uint32_t x, uint32_t y, int plane, MACROBLOCKD_PLANE* plane_ptr)
    {
  // reset to initial values
  @params->filter_length = 0;

  // no deblocking is required
  uint32_t width = (uint)(plane_ptr->dst.width);
  uint32_t height = (uint)(plane_ptr->dst.height);
  if ((width <= x) || (height <= y)) {
    // just return the smallest transform unit size
    return TX_4X4;
  }

  uint32_t scale_horz = (uint)(plane_ptr->subsampling_x);
  uint32_t scale_vert = (uint)(plane_ptr->subsampling_y);
  // for sub8x8 block, chroma prediction mode is obtained from the bottom/right
  // mi structure of the co-located 8x8 luma block. so for chroma plane, mi_row
  // and mi_col should map to the bottom/right mi structure, i.e, both mi_row
  // and mi_col should be odd number for chroma plane.
  int mi_row = (int)(scale_vert | ((y << (int)scale_vert) >> MI_SIZE_LOG2));
  int mi_col = (int)(scale_horz | ((x << (int)scale_horz) >> MI_SIZE_LOG2));
  MB_MODE_INFO** mi = cm->mi_params.mi_grid_base + mi_row * cm->mi_params.mi_stride + mi_col;
  MB_MODE_INFO* mbmi = mi[0];
  // If current mbmi is not correctly setup, return an invalid value to stop
  // filtering. One example is that if this tile is not coded, then its mbmi
  // it not set up.
  if (mbmi == null) return TX_INVALID;

  TX_SIZE ts = get_transform_size(xd, mi[0], mi_row, mi_col, plane,
                                        (int)scale_horz, (int)scale_vert);

  {
    uint32_t coord = (VERT_EDGE == edge_dir) ? (x) : (y);
    uint32_t transform_masks = (uint)(edge_dir == VERT_EDGE ? tx_size_wide[ts] - 1 : tx_size_high[ts] - 1);
    int32_t tu_edge = ((coord & transform_masks) != 0) ? (0) : (1);

    if (tu_edge == 0) return ts;

    // prepare outer edge parameters. deblock the edge if it's an edge of a TU
    {
      uint32_t curr_level = get_filter_level(cm, &cm->lf_info, edge_dir, plane, mbmi);
      int curr_skipped = ((((mbmi->skip_txfm) != 0) && ((is_inter_block(mbmi)) != 0)) ? 1 : 0);
      uint32_t level = curr_level;
      if (coord != 0) {
        {
          MB_MODE_INFO* mi_prev = *(mi - mode_step);
          if (mi_prev == null) return TX_INVALID;
          int pv_row = (VERT_EDGE == edge_dir) ? (mi_row) : (mi_row - (1 << (int)scale_vert));
          int pv_col = (VERT_EDGE == edge_dir) ? (mi_col - (1 << (int)scale_horz)) : (mi_col);
          TX_SIZE pv_ts = get_transform_size(
              xd, mi_prev, pv_row, pv_col, plane, (int)scale_horz, (int)scale_vert);

          uint32_t pv_lvl = get_filter_level(cm, &cm->lf_info, edge_dir, plane, mi_prev);

          int pv_skip_txfm = ((((mi_prev->skip_txfm) != 0) && ((is_inter_block(mi_prev)) != 0)) ? 1 : 0);
          BLOCK_SIZE bsize = get_plane_block_size(
              mbmi->bsize, plane_ptr->subsampling_x, plane_ptr->subsampling_y);
          Debug.Assert(bsize < BLOCK_SIZES_ALL);
          int prediction_masks = edge_dir == VERT_EDGE
                                           ? block_size_wide[bsize] - 1
                                           : block_size_high[bsize] - 1;
          int32_t pu_edge = (((coord & prediction_masks) == 0) ? 1 : 0);
          // if the current and the previous blocks are skipped,
          // deblock the edge if the edge belongs to a PU's edge only.
          if (((curr_level != 0) || (pv_lvl != 0)) &&
              ((pv_skip_txfm == 0) || (curr_skipped == 0) || (pu_edge != 0))) {
            int dim = (VERT_EDGE == edge_dir)
                                ? AOMMIN(tx_size_wide_unit_log2[ts],
                                         tx_size_wide_unit_log2[pv_ts])
                                : AOMMIN(tx_size_high_unit_log2[ts],
                                         tx_size_high_unit_log2[pv_ts]);
            if (plane != 0) {
              @params->filter_length = (byte)((dim == 0) ? 4 : 6);
            } else {
              Debug.Assert(dim < TX_SIZES);
              Debug.Assert(dim >= 0);
              @params->filter_length = (byte)tx_dim_to_filter_length[dim];
            }

            // update the level if the current block is skipped,
            // but the previous one is not
            level = ((curr_level) != 0) ? (curr_level) : (pv_lvl);
          }
        }
      }
      // prepare common parameters
      if ((@params->filter_length) != 0) {
        loop_filter_thresh* limits = ((loop_filter_thresh*)&(cm->lf_info.lfthr)) + level;
        @params->lfthr = limits;
      }
    }
  }

  return ts;
}

    private static readonly A19<uint32_t>* vert_filter_length_luma = Tab.Make<A19<uint32_t>, uint>(
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 8, 8, 8, 8, 4, 8, 8, 8, 8, 8, 8, 8,
        4, 8, 8, 8, 8, 8, 4, 8, 14, 14, 14, 4, 8, 8, 14, 14,
        14, 14, 14, 4, 14, 8, 14, 14, 14, 4, 8, 14, 14, 14, 4, 8,
        8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 14, 4, 8, 14, 14,
        14, 4, 8, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 14, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 8, 8, 8, 8, 4, 8, 8, 8, 8, 8, 8, 8, 4,
        8, 8, 8, 8, 8, 4, 8, 8, 8, 8, 4, 8, 8, 8, 8, 8,
        8, 8, 4, 8, 8, 8, 8, 8, 4, 8, 14, 14, 14, 4, 8, 8,
        14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 14, 4, 8, 14, 14, 14,
        4, 8, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 14, 4, 8,
        14, 14, 14, 4, 8, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14,
        14, 4, 8, 14, 14, 14, 4, 8, 8, 14, 14, 14, 14, 14, 4, 14,
        8, 14, 14, 14, 4, 8, 14, 14, 14, 4, 8, 8, 14, 14, 14, 14,
        14, 4, 14, 8, 14, 14, 14, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 8, 14, 14, 14, 4,
        8, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 14, 4, 8, 8,
        8, 8, 4, 8, 8, 8, 8, 8, 8, 8, 4, 8, 8, 8, 8, 8,
        4, 8, 14, 14, 14, 4, 8, 8, 14, 14, 14, 14, 14, 4, 14, 8,
        14, 14, 14, 4, 8, 14, 14, 14, 4, 8, 8, 14, 14, 14, 14, 14,
        4, 14, 8, 14, 14, 14, 4, 8, 14, 14, 14, 4, 8, 8, 14, 14,
        14, 14, 14, 4, 14, 8, 14, 14, 14);

    private static readonly A19<uint32_t>* horz_filter_length_luma = Tab.Make<A19<uint32_t>, uint>(
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 8, 8, 8, 8, 8, 4, 8, 8, 8, 8, 8, 8,
        8, 4, 8, 8, 8, 8, 4, 8, 14, 14, 14, 8, 4, 14, 8, 14,
        14, 14, 14, 14, 4, 14, 8, 14, 14, 4, 8, 14, 14, 14, 8, 4,
        14, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 4, 8, 14, 14,
        14, 8, 4, 14, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 4,
        8, 8, 8, 8, 8, 4, 8, 8, 8, 8, 8, 8, 8, 4, 8, 8,
        8, 8, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 8, 14, 14, 14, 8, 4, 14, 8, 14, 14,
        14, 14, 14, 4, 14, 8, 14, 14, 4, 8, 8, 8, 8, 8, 4, 8,
        8, 8, 8, 8, 8, 8, 4, 8, 8, 8, 8, 4, 8, 14, 14, 14,
        8, 4, 14, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 4, 8,
        14, 14, 14, 8, 4, 14, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14,
        14, 4, 8, 14, 14, 14, 8, 4, 14, 8, 14, 14, 14, 14, 14, 4,
        14, 8, 14, 14, 4, 8, 14, 14, 14, 8, 4, 14, 8, 14, 14, 14,
        14, 14, 4, 14, 8, 14, 14, 4, 8, 14, 14, 14, 8, 4, 14, 8,
        14, 14, 14, 14, 14, 4, 14, 8, 14, 14, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 8, 14,
        14, 14, 8, 4, 14, 8, 14, 14, 14, 14, 14, 4, 14, 8, 14, 14,
        4, 8, 8, 8, 8, 8, 4, 8, 8, 8, 8, 8, 8, 8, 4, 8,
        8, 8, 8, 4, 8, 14, 14, 14, 8, 4, 14, 8, 14, 14, 14, 14,
        14, 4, 14, 8, 14, 14, 4, 8, 14, 14, 14, 8, 4, 14, 8, 14,
        14, 14, 14, 14, 4, 14, 8, 14, 14);

    private static readonly A19<uint32_t>* vert_filter_length_chroma = Tab.Make<A19<uint32_t>, uint>(
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6,
        4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6,
        6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6,
        6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6,
        6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4,
        6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6,
        6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6,
        6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6,
        4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6,
        6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6,
        6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6,
        6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6,
        6, 4, 6, 6, 6, 6, 6, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 6, 6, 6, 6, 4,
        6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6,
        6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6,
        4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6,
        6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6,
        4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6,
        6, 6, 6, 4, 6, 6, 6, 6, 6);

    private static readonly A19<uint32_t>* horz_filter_length_chroma = Tab.Make<A19<uint32_t>, uint>(
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6,
        6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6,
        6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4,
        6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6,
        6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4,
        6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6,
        6, 6, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6,
        6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6,
        6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6,
        6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 6,
        6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6,
        6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4,
        6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6,
        6, 6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6,
        6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 4, 4, 4, 4, 4, 4,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 6, 6,
        6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6,
        4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6, 6, 4, 6,
        6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 6,
        6, 4, 6, 6, 6, 6, 4, 6, 6, 6, 6, 6, 4, 6, 6, 6,
        6, 6, 6, 6, 4, 6, 6, 6, 6);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void set_one_param_for_line_luma(AV1_DEBLOCKING_PARAMETERS* @params, TX_SIZE* tx_size, AV1_COMMON* cm, MACROBLOCKD* xd, EDGE_DIR edge_dir, uint32_t mi_col, uint32_t mi_row, MACROBLOCKD_PLANE* plane_ptr, int coord, bool is_first_block, TX_SIZE prev_tx_size, ptrdiff_t mode_step, int* min_dim)
    {
  _ = plane_ptr;
  Debug.Assert(mi_col << MI_SIZE_LOG2 < (uint32_t)plane_ptr->dst.width &&
         mi_row << MI_SIZE_LOG2 < (uint32_t)plane_ptr->dst.height);
  int is_vert = ((edge_dir == VERT_EDGE) ? 1 : 0);
  // reset to initial values
  @params->filter_length = 0;

  MB_MODE_INFO** mi = cm->mi_params.mi_grid_base + mi_row * cm->mi_params.mi_stride + mi_col;
  MB_MODE_INFO* mbmi = mi[0];
  Debug.Assert(mbmi != null);

  TX_SIZE ts = get_transform_size(xd, mi[0], (int)mi_row, (int)mi_col, AOM_PLANE_Y, 0, 0);

  // If we are not the first block, then coord is always true, so
  // !is_first_block is technically redundant. But we are keeping it here so the
  // compiler can compile away this conditional if we pass in is_first_block :=
  // false
  bool curr_skipped = false;
  if (!is_first_block || (coord != 0)) {
    MB_MODE_INFO* mi_prev = *(mi - mode_step);
    int pv_row = (int)((is_vert != 0) ? mi_row : (mi_row - 1));
    int pv_col = (int)((is_vert != 0) ? (mi_col - 1) : mi_col);
    TX_SIZE pv_ts = is_first_block
            ? get_transform_size(xd, mi_prev, pv_row, pv_col, AOM_PLANE_Y, 0, 0)
            : prev_tx_size;
    if (is_first_block) {
      *min_dim = (is_vert != 0) ? block_size_high[mi_prev->bsize]
                         : block_size_wide[mi_prev->bsize];
    }
    Debug.Assert(mi_prev != null);
    uint8_t level = get_filter_level(cm, &cm->lf_info, edge_dir, AOM_PLANE_Y, mbmi);
    if (level == 0) {
      level =
          get_filter_level(cm, &cm->lf_info, edge_dir, AOM_PLANE_Y, mi_prev);
    }

    int32_t pu_edge = ((mi_prev != mbmi) ? 1 : 0);

    // The quad loop filter assumes that all the transform blocks within a
    // 8x16/16x8/16x16 prediction block are of the same size.
    Debug.Assert(IMPLIES(
        (pu_edge == 0) && (mbmi->bsize >= BLOCK_8X16 && mbmi->bsize <= BLOCK_16X16),
        pv_ts == ts));

    if (pu_edge == 0) {
      curr_skipped = ((mbmi->skip_txfm) != 0) && ((is_inter_block(mbmi)) != 0);
    }
    if (((pu_edge != 0) || !curr_skipped) && (level != 0)) {
      @params->filter_length = (byte)((is_vert != 0) ? vert_filter_length_luma[ts][pv_ts]
                                      : horz_filter_length_luma[ts][pv_ts]);

      // prepare common parameters
      loop_filter_thresh* limits = ((loop_filter_thresh*)&(cm->lf_info.lfthr)) + level;
      @params->lfthr = limits;
    }
  }
  int block_dim = (is_vert != 0) ? block_size_high[mbmi->bsize] : block_size_wide[mbmi->bsize];
  *min_dim = AOMMIN(*min_dim, block_dim);

  *tx_size = ts;
}

    // Similar to set_lpf_parameters, but does so one row/col at a time to reduce
    // calls to \ref get_transform_size and \ref get_filter_level
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void set_lpf_parameters_for_line_luma(AV1_DEBLOCKING_PARAMETERS* params_buf, TX_SIZE* tx_buf, AV1_COMMON* cm, MACROBLOCKD* xd, EDGE_DIR edge_dir, uint32_t mi_col, uint32_t mi_row, MACROBLOCKD_PLANE* plane_ptr, uint32_t mi_range, ptrdiff_t mode_step, int* min_dim)
    {
  int is_vert = ((edge_dir == VERT_EDGE) ? 1 : 0);

  AV1_DEBLOCKING_PARAMETERS* @params = params_buf;
  TX_SIZE* tx_size = tx_buf;
  uint32_t* counter_ptr = (is_vert != 0) ? &mi_col : &mi_row;
  TX_SIZE prev_tx_size = TX_INVALID;

  // Unroll the first iteration of the loop
  set_one_param_for_line_luma(@params, tx_size, cm, xd, edge_dir, mi_col, mi_row,
                              plane_ptr, (int)(*counter_ptr), true, prev_tx_size,
                              mode_step, min_dim);

  // Advance
  int advance_units = (is_vert != 0) ? tx_size_wide_unit[*tx_size] : tx_size_high_unit[*tx_size];
  prev_tx_size = *tx_size;
  *counter_ptr += unchecked((uint)advance_units);
  @params += advance_units;
  tx_size += advance_units;

  while (*counter_ptr < mi_range) {
    set_one_param_for_line_luma(@params, tx_size, cm, xd, edge_dir, mi_col,
                                mi_row, plane_ptr, (int)(*counter_ptr), false,
                                prev_tx_size, mode_step, min_dim);

    // Advance
    advance_units =
        (is_vert != 0) ? tx_size_wide_unit[*tx_size] : tx_size_high_unit[*tx_size];
    prev_tx_size = *tx_size;
    *counter_ptr += unchecked((uint)advance_units);
    @params += advance_units;
    tx_size += advance_units;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void set_one_param_for_line_chroma(AV1_DEBLOCKING_PARAMETERS* @params, TX_SIZE* tx_size, AV1_COMMON* cm, MACROBLOCKD* xd, EDGE_DIR edge_dir, uint32_t mi_col, uint32_t mi_row, int coord, bool is_first_block, TX_SIZE prev_tx_size, MACROBLOCKD_PLANE* plane_ptr, ptrdiff_t mode_step, int scale_horz, int scale_vert, int* min_dim, int plane, int joint_filter_chroma)
    {
  int is_vert = ((edge_dir == VERT_EDGE) ? 1 : 0);
  _ = plane_ptr;
  Debug.Assert((mi_col << MI_SIZE_LOG2) <
             (uint32_t)(plane_ptr->dst.width << scale_horz) &&
         (mi_row << MI_SIZE_LOG2) <
             (uint32_t)(plane_ptr->dst.height << scale_vert));
  // reset to initial values
  @params->filter_length = 0;

  // for sub8x8 block, chroma prediction mode is obtained from the
  // bottom/right mi structure of the co-located 8x8 luma block. so for chroma
  // plane, mi_row and mi_col should map to the bottom/right mi structure,
  // i.e, both mi_row and mi_col should be odd number for chroma plane.
  mi_row |= unchecked((uint)scale_vert);
  mi_col |= unchecked((uint)scale_horz);
  MB_MODE_INFO** mi = cm->mi_params.mi_grid_base + mi_row * cm->mi_params.mi_stride + mi_col;
  MB_MODE_INFO* mbmi = mi[0];
  Debug.Assert(mbmi != null);

  TX_SIZE ts = get_transform_size(xd, mi[0], (int)mi_row, (int)mi_col, plane,
                                        scale_horz, scale_vert);
  *tx_size = ts;

  // If we are not the first block, then coord is always true, so
  // !is_first_block is technically redundant. But we are keeping it here so the
  // compiler can compile away this conditional if we pass in is_first_block :=
  // false
  bool curr_skipped = false;
  if (!is_first_block || (coord != 0)) {
    MB_MODE_INFO* mi_prev = *(mi - mode_step);
    Debug.Assert(mi_prev != null);
    int pv_row = (int)((is_vert != 0) ? (mi_row) : (mi_row - (1 << scale_vert)));
    int pv_col = (int)((is_vert != 0) ? (mi_col - (1 << scale_horz)) : (mi_col));
    TX_SIZE pv_ts = is_first_block ? get_transform_size(xd, mi_prev, pv_row, pv_col, plane,
                                            scale_horz, scale_vert)
                       : prev_tx_size;
    if (is_first_block) {
      *min_dim = (is_vert != 0) ? tx_size_high[pv_ts] : tx_size_wide[pv_ts];
    }

    uint8_t level = get_filter_level(cm, &cm->lf_info, edge_dir, plane, mbmi);
    if (level == 0) {
      level = get_filter_level(cm, &cm->lf_info, edge_dir, plane, mi_prev);
    }
    _ = joint_filter_chroma;
    int32_t pu_edge = ((mi_prev != mbmi) ? 1 : 0);

    if (pu_edge == 0) {
      curr_skipped = ((mbmi->skip_txfm) != 0) && ((is_inter_block(mbmi)) != 0);
    }
    // For realtime mode, u and v have the same level
    if ((!curr_skipped || (pu_edge != 0)) && (level != 0)) {
      @params->filter_length = (byte)((is_vert != 0) ? vert_filter_length_chroma[ts][pv_ts]
                                      : horz_filter_length_chroma[ts][pv_ts]);

      loop_filter_thresh* limits = (loop_filter_thresh*)&(cm->lf_info.lfthr);
      @params->lfthr = limits + level;
    }
  }
  int tx_dim = (is_vert != 0) ? tx_size_high[ts] : tx_size_wide[ts];
  *min_dim = AOMMIN(*min_dim, tx_dim);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void set_lpf_parameters_for_line_chroma(AV1_DEBLOCKING_PARAMETERS* params_buf, TX_SIZE* tx_buf, AV1_COMMON* cm, MACROBLOCKD* xd, EDGE_DIR edge_dir, uint32_t mi_col, uint32_t mi_row, MACROBLOCKD_PLANE* plane_ptr, uint32_t mi_range, ptrdiff_t mode_step, int scale_horz, int scale_vert, int* min_dim, int plane, int joint_filter_chroma)
    {
  int is_vert = ((edge_dir == VERT_EDGE) ? 1 : 0);

  AV1_DEBLOCKING_PARAMETERS* @params = params_buf;
  TX_SIZE* tx_size = tx_buf;
  uint32_t* counter_ptr = (is_vert != 0) ? &mi_col : &mi_row;
  uint32_t scale = (uint)((is_vert != 0) ? scale_horz : scale_vert);
  TX_SIZE prev_tx_size = TX_INVALID;

  // Unroll the first iteration of the loop
  set_one_param_for_line_chroma(@params, tx_size, cm, xd, edge_dir, mi_col,
                                mi_row, (int)(*counter_ptr), true, prev_tx_size,
                                plane_ptr, mode_step, scale_horz, scale_vert,
                                min_dim, plane, joint_filter_chroma);

  // Advance
  int advance_units = (is_vert != 0) ? tx_size_wide_unit[*tx_size] : tx_size_high_unit[*tx_size];
  prev_tx_size = *tx_size;
  *counter_ptr += unchecked((uint)(advance_units << (int)scale));
  @params += advance_units;
  tx_size += advance_units;

  while (*counter_ptr < mi_range) {
    set_one_param_for_line_chroma(@params, tx_size, cm, xd, edge_dir, mi_col,
                                  mi_row, (int)(*counter_ptr), false, prev_tx_size,
                                  plane_ptr, mode_step, scale_horz, scale_vert,
                                  min_dim, plane, joint_filter_chroma);

    // Advance
    advance_units =
        (is_vert != 0) ? tx_size_wide_unit[*tx_size] : tx_size_high_unit[*tx_size];
    prev_tx_size = *tx_size;
    *counter_ptr += unchecked((uint)(advance_units << (int)scale));
    @params += advance_units;
    tx_size += advance_units;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void filter_vert(uint8_t* dst, int dst_stride, AV1_DEBLOCKING_PARAMETERS* @params, SequenceHeader* seq_params, USE_FILTER_TYPE use_filter_type)
    {
  loop_filter_thresh* limits = @params->lfthr;
  if (use_filter_type == USE_QUAD) {
    // Only one set of loop filter parameters (mblim, lim and hev_thr) is
    // passed as argument to quad loop filter because quad loop filter is
    // called for those cases where all the 4 set of loop filter parameters
    // are equal.
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_vertical_4_quad_simd(dst, dst_stride, limits->mblim, limits->lim,
                                limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_vertical_6_quad_simd(dst, dst_stride, limits->mblim, limits->lim,
                                limits->hev_thr);
        break;
      // apply 8-tap filtering
      case 8:
        aom_lpf_vertical_8_quad_simd(dst, dst_stride, limits->mblim, limits->lim,
                                limits->hev_thr);
        break;
      // apply 14-tap filtering
      case 14:
        aom_lpf_vertical_14_quad_simd(dst, dst_stride, limits->mblim, limits->lim,
                                 limits->hev_thr);
        break;
      // no filtering
      default: break;
    }
  } else if (use_filter_type == USE_DUAL) {
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_vertical_4_dual_simd(dst, dst_stride, limits->mblim, limits->lim,
                                limits->hev_thr, limits->mblim, limits->lim,
                                limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_vertical_6_dual_simd(dst, dst_stride, limits->mblim, limits->lim,
                                limits->hev_thr, limits->mblim, limits->lim,
                                limits->hev_thr);
        break;
      // apply 8-tap filtering
      case 8:
        aom_lpf_vertical_8_dual_simd(dst, dst_stride, limits->mblim, limits->lim,
                                limits->hev_thr, limits->mblim, limits->lim,
                                limits->hev_thr);
        break;
      // apply 14-tap filtering
      case 14:
        aom_lpf_vertical_14_dual_simd(dst, dst_stride, limits->mblim, limits->lim,
                                 limits->hev_thr, limits->mblim, limits->lim,
                                 limits->hev_thr);
        break;
      // no filtering
      default: break;
    }
  } else {
    Debug.Assert(use_filter_type == USE_SINGLE);
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_vertical_4_simd(dst, dst_stride, limits->mblim, limits->lim,
                           limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_vertical_6_simd(dst, dst_stride, limits->mblim, limits->lim,
                           limits->hev_thr);
        break;
      // apply 8-tap filtering
      case 8:
        aom_lpf_vertical_8_simd(dst, dst_stride, limits->mblim, limits->lim,
                           limits->hev_thr);
        break;
      // apply 14-tap filtering
      case 14:
        aom_lpf_vertical_14_simd(dst, dst_stride, limits->mblim, limits->lim,
                            limits->hev_thr);
        break;
      // no filtering
      default: break;
    }
  }
  _ = seq_params;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void filter_vert_chroma(uint8_t* u_dst, uint8_t* v_dst, int dst_stride, AV1_DEBLOCKING_PARAMETERS* @params, SequenceHeader* seq_params, USE_FILTER_TYPE use_filter_type)
    {
  loop_filter_thresh* u_limits = @params->lfthr;
  loop_filter_thresh* v_limits = @params->lfthr;
  if (use_filter_type == USE_QUAD) {
    // Only one set of loop filter parameters (mblim, lim and hev_thr) is
    // passed as argument to quad loop filter because quad loop filter is
    // called for those cases where all the 4 set of loop filter parameters
    // are equal.
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_vertical_4_quad_simd(u_dst, dst_stride, u_limits->mblim,
                                u_limits->lim, u_limits->hev_thr);
        aom_lpf_vertical_4_quad_simd(v_dst, dst_stride, v_limits->mblim,
                                v_limits->lim, v_limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_vertical_6_quad_simd(u_dst, dst_stride, u_limits->mblim,
                                u_limits->lim, u_limits->hev_thr);
        aom_lpf_vertical_6_quad_simd(v_dst, dst_stride, v_limits->mblim,
                                v_limits->lim, v_limits->hev_thr);
        break;
      case 8:
      case 14: Debug.Assert(0 != 0); goto default;
      // no filtering
      default: break;
    }
  } else if (use_filter_type == USE_DUAL) {
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_vertical_4_dual_simd(u_dst, dst_stride, u_limits->mblim,
                                u_limits->lim, u_limits->hev_thr,
                                u_limits->mblim, u_limits->lim,
                                u_limits->hev_thr);
        aom_lpf_vertical_4_dual_simd(v_dst, dst_stride, v_limits->mblim,
                                v_limits->lim, v_limits->hev_thr,
                                v_limits->mblim, v_limits->lim,
                                v_limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_vertical_6_dual_simd(u_dst, dst_stride, u_limits->mblim,
                                u_limits->lim, u_limits->hev_thr,
                                u_limits->mblim, u_limits->lim,
                                u_limits->hev_thr);
        aom_lpf_vertical_6_dual_simd(v_dst, dst_stride, v_limits->mblim,
                                v_limits->lim, v_limits->hev_thr,
                                v_limits->mblim, v_limits->lim,
                                v_limits->hev_thr);
        break;
      case 8:
      case 14: Debug.Assert(0 != 0); goto default;
      // no filtering
      default: break;
    }
  } else {
    Debug.Assert(use_filter_type == USE_SINGLE);
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_vertical_4_simd(u_dst, dst_stride, u_limits->mblim, u_limits->lim,
                           u_limits->hev_thr);
        aom_lpf_vertical_4_simd(v_dst, dst_stride, v_limits->mblim, v_limits->lim,
                           u_limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_vertical_6_simd(u_dst, dst_stride, u_limits->mblim, u_limits->lim,
                           u_limits->hev_thr);
        aom_lpf_vertical_6_simd(v_dst, dst_stride, v_limits->mblim, v_limits->lim,
                           v_limits->hev_thr);
        break;
      case 8:
      case 14: Debug.Assert(0 != 0); break;
      // no filtering
      default: break;
    }
  }
  _ = seq_params;
}

    internal static void av1_filter_block_plane_vert(AV1_COMMON* cm, MACROBLOCKD* xd, int plane, MACROBLOCKD_PLANE* plane_ptr, uint32_t mi_row, uint32_t mi_col)
    {
  uint32_t scale_horz = (uint)(plane_ptr->subsampling_x);
  uint32_t scale_vert = (uint)(plane_ptr->subsampling_y);
  uint8_t* dst_ptr = plane_ptr->dst.buf;
  int dst_stride = plane_ptr->dst.stride;
  int plane_mi_rows = ROUND_POWER_OF_TWO(cm->mi_params.mi_rows, (int)scale_vert);
  int plane_mi_cols = ROUND_POWER_OF_TWO(cm->mi_params.mi_cols, (int)scale_horz);
  int y_range = AOMMIN((int)(plane_mi_rows - (mi_row >> (int)scale_vert)),
                             (MAX_MIB_SIZE >> (int)scale_vert));
  int x_range = AOMMIN((int)(plane_mi_cols - (mi_col >> (int)scale_horz)),
                             (MAX_MIB_SIZE >> (int)scale_horz));

  for (int y = 0; y < y_range; y++) {
    uint8_t* p = dst_ptr + y * MI_SIZE * dst_stride;
    for (int x = 0; x < x_range;) {
      // inner loop always filter vertical edges in a MI block. If MI size
      // is 8x8, it will filter the vertical edge aligned with a 8x8 block.
      // If 4x4 transform is used, it will then filter the internal edge
      //  aligned with a 4x4 block
      uint32_t curr_x = (uint)(((mi_col * MI_SIZE) >> (int)scale_horz) + x * MI_SIZE);
      uint32_t curr_y = (uint)(((mi_row * MI_SIZE) >> (int)scale_vert) + y * MI_SIZE);
      uint32_t advance_units;
      TX_SIZE tx_size;
      AV1_DEBLOCKING_PARAMETERS @params;
      memset(&@params, 0, sizeof(AV1_DEBLOCKING_PARAMETERS));

      tx_size =
          set_lpf_parameters(&@params, ((ptrdiff_t)1 << (int)scale_horz), cm, xd,
                             VERT_EDGE, curr_x, curr_y, plane, plane_ptr);
      if (tx_size == TX_INVALID) {
        @params.filter_length = 0;
        tx_size = TX_4X4;
      }

      filter_vert(p, dst_stride, &@params, cm->seq_params, USE_SINGLE);

      // advance the destination pointer
      advance_units = (uint)tx_size_wide_unit[tx_size];
      x += unchecked((int)advance_units);
      p += advance_units * MI_SIZE;
    }
  }
}

    internal static void av1_filter_block_plane_vert_opt(AV1_COMMON* cm, MACROBLOCKD* xd, MACROBLOCKD_PLANE* plane_ptr, uint32_t mi_row, uint32_t mi_col, AV1_DEBLOCKING_PARAMETERS* params_buf, TX_SIZE* tx_buf, int num_mis_in_lpf_unit_height_log2)
    {
  uint8_t* dst_ptr = plane_ptr->dst.buf;
  int dst_stride = plane_ptr->dst.stride;
  // Ensure that mi_cols/mi_rows are calculated based on frame dimension aligned
  // to MI_SIZE.
  int plane_mi_cols = CEIL_POWER_OF_TWO(plane_ptr->dst.width, MI_SIZE_LOG2);
  int plane_mi_rows = CEIL_POWER_OF_TWO(plane_ptr->dst.height, MI_SIZE_LOG2);
  // Whenever 'pipeline_lpf_mt_with_enc' is enabled, height of the unit to
  // filter (i.e., y_range) is calculated based on the size of the superblock
  // used.
  int y_range = AOMMIN((int)(plane_mi_rows - mi_row),
                             (1 << num_mis_in_lpf_unit_height_log2));
  // Width of the unit to filter (i.e., x_range) should always be calculated
  // based on maximum superblock size as this function is called for mi_col = 0,
  // MAX_MIB_SIZE, 2 * MAX_MIB_SIZE etc.
  int x_range = AOMMIN((int)(plane_mi_cols - mi_col), MAX_MIB_SIZE);
  ptrdiff_t mode_step = 1;
  for (int y = 0; y < y_range; y++) {
    uint32_t curr_y = (uint)(mi_row + y);
    uint32_t x_start = mi_col;
    uint32_t x_end = (uint)(mi_col + x_range);
    int min_block_height = block_size_high[BLOCK_128X128];
    set_lpf_parameters_for_line_luma(params_buf, tx_buf, cm, xd, VERT_EDGE,
                                     x_start, curr_y, plane_ptr, x_end,
                                     mode_step, &min_block_height);

    AV1_DEBLOCKING_PARAMETERS* @params = params_buf;
    TX_SIZE* tx_size = tx_buf;
    USE_FILTER_TYPE use_filter_type = USE_SINGLE;

    uint8_t* p = dst_ptr + y * MI_SIZE * dst_stride;

    if ((y & 3) == 0 && (y + 3) < y_range && min_block_height >= 16) {
      // If we are on a row which is a multiple of 4, and the minimum height is
      // 16 pixels, then the current and right 3 cols must contain the same
      // prediction block. This is because dim 16 can only happen every unit of
      // 4 mi's.
      use_filter_type = USE_QUAD;
      y += 3;
    } else if ((y + 1) < y_range && min_block_height >= 8) {
      use_filter_type = USE_DUAL;
      y += 1;
    }

    for (int x = 0; x < x_range;) {
      if (*tx_size == TX_INVALID) {
        @params->filter_length = 0;
        *tx_size = TX_4X4;
      }

      filter_vert(p, dst_stride, @params, cm->seq_params, use_filter_type);

      // advance the destination pointer
      uint32_t advance_units = (uint)tx_size_wide_unit[*tx_size];
      x += unchecked((int)advance_units);
      p += advance_units * MI_SIZE;
      @params += advance_units;
      tx_size += advance_units;
    }
  }
}

    internal static void av1_filter_block_plane_vert_opt_chroma(AV1_COMMON* cm, MACROBLOCKD* xd, MACROBLOCKD_PLANE* plane_ptr, uint32_t mi_row, uint32_t mi_col, AV1_DEBLOCKING_PARAMETERS* params_buf, TX_SIZE* tx_buf, int plane, bool joint_filter_chroma, int num_mis_in_lpf_unit_height_log2)
    {
  uint32_t scale_horz = (uint)(plane_ptr->subsampling_x);
  uint32_t scale_vert = (uint)(plane_ptr->subsampling_y);
  int dst_stride = plane_ptr->dst.stride;
  // Ensure that mi_cols/mi_rows are calculated based on frame dimension aligned
  // to MI_SIZE.
  int mi_cols = ((plane_ptr->dst.width << (int)scale_horz) + MI_SIZE - 1) >> MI_SIZE_LOG2;
  int mi_rows = ((plane_ptr->dst.height << (int)scale_vert) + MI_SIZE - 1) >> MI_SIZE_LOG2;
  int plane_mi_rows = ROUND_POWER_OF_TWO(mi_rows, (int)scale_vert);
  int plane_mi_cols = ROUND_POWER_OF_TWO(mi_cols, (int)scale_horz);
  int y_range = AOMMIN((int)(plane_mi_rows - (mi_row >> (int)scale_vert)),
             ((1 << num_mis_in_lpf_unit_height_log2) >> (int)scale_vert));
  int x_range = AOMMIN((int)(plane_mi_cols - (mi_col >> (int)scale_horz)),
                             (MAX_MIB_SIZE >> (int)scale_horz));
  ptrdiff_t mode_step = (ptrdiff_t)1 << (int)scale_horz;

  for (int y = 0; y < y_range; y++) {
    uint32_t curr_y = (uint)(mi_row + (y << (int)scale_vert));
    uint32_t x_start = (uint)(mi_col + (0 << (int)scale_horz));
    uint32_t x_end = (uint)(mi_col + (x_range << (int)scale_horz));
    int min_height = tx_size_high[TX_64X64];
    set_lpf_parameters_for_line_chroma(params_buf, tx_buf, cm, xd, VERT_EDGE,
                                       x_start, curr_y, plane_ptr, x_end,
                                       mode_step, (int)scale_horz, (int)scale_vert,
                                       &min_height, plane, (joint_filter_chroma ? 1 : 0));

    AV1_DEBLOCKING_PARAMETERS* @params = params_buf;
    TX_SIZE* tx_size = tx_buf;
    int use_filter_type = USE_SINGLE;
    int y_inc = 0;

    if ((y & 3) == 0 && (y + 3) < y_range && min_height >= 16) {
      // If we are on a row which is a multiple of 4, and the minimum height is
      // 16 pixels, then the current and below 3 rows must contain the same tx
      // block. This is because dim 16 can only happen every unit of 4 mi's.
      use_filter_type = USE_QUAD;
      y_inc = 3;
    } else if (y % 2 == 0 && (y + 1) < y_range && min_height >= 8) {
      // If we are on an even row, and the minimum height is 8 pixels, then the
      // current and below rows must contain the same tx block. This is because
      // dim 4 can only happen every unit of 2**0, and 8 every unit of 2**1,
      // etc.
      use_filter_type = USE_DUAL;
      y_inc = 1;
    }

    for (int x = 0; x < x_range;) {
      // inner loop always filter vertical edges in a MI block. If MI size
      // is 8x8, it will filter the vertical edge aligned with a 8x8 block.
      // If 4x4 transform is used, it will then filter the internal edge
      //  aligned with a 4x4 block
      if (*tx_size == TX_INVALID) {
        @params->filter_length = 0;
        *tx_size = TX_4X4;
      }

      int offset = y * MI_SIZE * dst_stride + x * MI_SIZE;
      if (joint_filter_chroma) {
        uint8_t* u_dst = plane_ptr[0].dst.buf + offset;
        uint8_t* v_dst = plane_ptr[1].dst.buf + offset;
        filter_vert_chroma(u_dst, v_dst, dst_stride, @params, cm->seq_params,
                           (byte)use_filter_type);
      } else {
        uint8_t* dst_ptr = plane_ptr->dst.buf + offset;
        filter_vert(dst_ptr, dst_stride, @params, cm->seq_params,
                    (byte)use_filter_type);
      }

      // advance the destination pointer
      uint32_t advance_units = (uint)tx_size_wide_unit[*tx_size];
      x += unchecked((int)advance_units);
      @params += advance_units;
      tx_size += advance_units;
    }
    y += y_inc;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void filter_horz(uint8_t* dst, int dst_stride, AV1_DEBLOCKING_PARAMETERS* @params, SequenceHeader* seq_params, USE_FILTER_TYPE use_filter_type)
    {
  loop_filter_thresh* limits = @params->lfthr;
  if (use_filter_type == USE_QUAD) {
    // Only one set of loop filter parameters (mblim, lim and hev_thr) is
    // passed as argument to quad loop filter because quad loop filter is
    // called for those cases where all the 4 set of loop filter parameters
    // are equal.
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_horizontal_4_quad_simd(dst, dst_stride, limits->mblim, limits->lim,
                                  limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_horizontal_6_quad_simd(dst, dst_stride, limits->mblim, limits->lim,
                                  limits->hev_thr);
        break;
      // apply 8-tap filtering
      case 8:
        aom_lpf_horizontal_8_quad_simd(dst, dst_stride, limits->mblim, limits->lim,
                                  limits->hev_thr);
        break;
      // apply 14-tap filtering
      case 14:
        aom_lpf_horizontal_14_quad_simd(dst, dst_stride, limits->mblim, limits->lim,
                                   limits->hev_thr);
        break;
      // no filtering
      default: break;
    }
  } else if (use_filter_type == USE_DUAL) {
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_horizontal_4_dual_simd(dst, dst_stride, limits->mblim, limits->lim,
                                  limits->hev_thr, limits->mblim, limits->lim,
                                  limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_horizontal_6_dual_simd(dst, dst_stride, limits->mblim, limits->lim,
                                  limits->hev_thr, limits->mblim, limits->lim,
                                  limits->hev_thr);
        break;
      // apply 8-tap filtering
      case 8:
        aom_lpf_horizontal_8_dual_simd(dst, dst_stride, limits->mblim, limits->lim,
                                  limits->hev_thr, limits->mblim, limits->lim,
                                  limits->hev_thr);
        break;
      // apply 14-tap filtering
      case 14:
        aom_lpf_horizontal_14_dual_simd(dst, dst_stride, limits->mblim, limits->lim,
                                   limits->hev_thr, limits->mblim, limits->lim,
                                   limits->hev_thr);
        break;
      // no filtering
      default: break;
    }
  } else {
    Debug.Assert(use_filter_type == USE_SINGLE);
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_horizontal_4_simd(dst, dst_stride, limits->mblim, limits->lim,
                             limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_horizontal_6_simd(dst, dst_stride, limits->mblim, limits->lim,
                             limits->hev_thr);
        break;
      // apply 8-tap filtering
      case 8:
        aom_lpf_horizontal_8_simd(dst, dst_stride, limits->mblim, limits->lim,
                             limits->hev_thr);
        break;
      // apply 14-tap filtering
      case 14:
        aom_lpf_horizontal_14_simd(dst, dst_stride, limits->mblim, limits->lim,
                              limits->hev_thr);
        break;
      // no filtering
      default: break;
    }
  }
  _ = seq_params;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void filter_horz_chroma(uint8_t* u_dst, uint8_t* v_dst, int dst_stride, AV1_DEBLOCKING_PARAMETERS* @params, SequenceHeader* seq_params, USE_FILTER_TYPE use_filter_type)
    {
  loop_filter_thresh* u_limits = @params->lfthr;
  loop_filter_thresh* v_limits = @params->lfthr;
  if (use_filter_type == USE_QUAD) {
    // Only one set of loop filter parameters (mblim, lim and hev_thr) is
    // passed as argument to quad loop filter because quad loop filter is
    // called for those cases where all the 4 set of loop filter parameters
    // are equal.
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_horizontal_4_quad_simd(u_dst, dst_stride, u_limits->mblim,
                                  u_limits->lim, u_limits->hev_thr);
        aom_lpf_horizontal_4_quad_simd(v_dst, dst_stride, v_limits->mblim,
                                  v_limits->lim, v_limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_horizontal_6_quad_simd(u_dst, dst_stride, u_limits->mblim,
                                  u_limits->lim, u_limits->hev_thr);
        aom_lpf_horizontal_6_quad_simd(v_dst, dst_stride, v_limits->mblim,
                                  v_limits->lim, v_limits->hev_thr);
        break;
      case 8:
      case 14: Debug.Assert(0 != 0); goto default;
      // no filtering
      default: break;
    }
  } else if (use_filter_type == USE_DUAL) {
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_horizontal_4_dual_simd(u_dst, dst_stride, u_limits->mblim,
                                  u_limits->lim, u_limits->hev_thr,
                                  u_limits->mblim, u_limits->lim,
                                  u_limits->hev_thr);
        aom_lpf_horizontal_4_dual_simd(v_dst, dst_stride, v_limits->mblim,
                                  v_limits->lim, v_limits->hev_thr,
                                  v_limits->mblim, v_limits->lim,
                                  v_limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_horizontal_6_dual_simd(u_dst, dst_stride, u_limits->mblim,
                                  u_limits->lim, u_limits->hev_thr,
                                  u_limits->mblim, u_limits->lim,
                                  u_limits->hev_thr);
        aom_lpf_horizontal_6_dual_simd(v_dst, dst_stride, v_limits->mblim,
                                  v_limits->lim, v_limits->hev_thr,
                                  v_limits->mblim, v_limits->lim,
                                  v_limits->hev_thr);
        break;
      case 8:
      case 14: Debug.Assert(0 != 0); goto default;
      // no filtering
      default: break;
    }
  } else {
    Debug.Assert(use_filter_type == USE_SINGLE);
    switch (@params->filter_length) {
      // apply 4-tap filtering
      case 4:
        aom_lpf_horizontal_4_simd(u_dst, dst_stride, u_limits->mblim, u_limits->lim,
                             u_limits->hev_thr);
        aom_lpf_horizontal_4_simd(v_dst, dst_stride, v_limits->mblim, v_limits->lim,
                             u_limits->hev_thr);
        break;
      case 6:  // apply 6-tap filter for chroma plane only
        aom_lpf_horizontal_6_simd(u_dst, dst_stride, u_limits->mblim, u_limits->lim,
                             u_limits->hev_thr);
        aom_lpf_horizontal_6_simd(v_dst, dst_stride, v_limits->mblim, v_limits->lim,
                             v_limits->hev_thr);
        break;
      case 8:
      case 14: Debug.Assert(0 != 0); break;
      // no filtering
      default: break;
    }
  }
  _ = seq_params;
}

    internal static void av1_filter_block_plane_horz(AV1_COMMON* cm, MACROBLOCKD* xd, int plane, MACROBLOCKD_PLANE* plane_ptr, uint32_t mi_row, uint32_t mi_col)
    {
  uint32_t scale_horz = (uint)(plane_ptr->subsampling_x);
  uint32_t scale_vert = (uint)(plane_ptr->subsampling_y);
  uint8_t* dst_ptr = plane_ptr->dst.buf;
  int dst_stride = plane_ptr->dst.stride;
  int plane_mi_rows = ROUND_POWER_OF_TWO(cm->mi_params.mi_rows, (int)scale_vert);
  int plane_mi_cols = ROUND_POWER_OF_TWO(cm->mi_params.mi_cols, (int)scale_horz);
  int y_range = AOMMIN((int)(plane_mi_rows - (mi_row >> (int)scale_vert)),
                             (MAX_MIB_SIZE >> (int)scale_vert));
  int x_range = AOMMIN((int)(plane_mi_cols - (mi_col >> (int)scale_horz)),
                             (MAX_MIB_SIZE >> (int)scale_horz));
  for (int x = 0; x < x_range; x++) {
    uint8_t* p = dst_ptr + x * MI_SIZE;
    for (int y = 0; y < y_range;) {
      // inner loop always filter vertical edges in a MI block. If MI size
      // is 8x8, it will first filter the vertical edge aligned with a 8x8
      // block. If 4x4 transform is used, it will then filter the internal
      // edge aligned with a 4x4 block
      uint32_t curr_x = (uint)(((mi_col * MI_SIZE) >> (int)scale_horz) + x * MI_SIZE);
      uint32_t curr_y = (uint)(((mi_row * MI_SIZE) >> (int)scale_vert) + y * MI_SIZE);
      uint32_t advance_units;
      TX_SIZE tx_size;
      AV1_DEBLOCKING_PARAMETERS @params;
      memset(&@params, 0, sizeof(AV1_DEBLOCKING_PARAMETERS));

      tx_size = set_lpf_parameters(
          &@params, (cm->mi_params.mi_stride << (int)scale_vert), cm, xd, HORZ_EDGE,
          curr_x, curr_y, plane, plane_ptr);
      if (tx_size == TX_INVALID) {
        @params.filter_length = 0;
        tx_size = TX_4X4;
      }

      filter_horz(p, dst_stride, &@params, cm->seq_params, USE_SINGLE);

      // advance the destination pointer
      advance_units = (uint)tx_size_high_unit[tx_size];
      y += unchecked((int)advance_units);
      p += advance_units * dst_stride * MI_SIZE;
    }
  }
}

    internal static void av1_filter_block_plane_horz_opt(AV1_COMMON* cm, MACROBLOCKD* xd, MACROBLOCKD_PLANE* plane_ptr, uint32_t mi_row, uint32_t mi_col, AV1_DEBLOCKING_PARAMETERS* params_buf, TX_SIZE* tx_buf, int num_mis_in_lpf_unit_height_log2)
    {
  uint8_t* dst_ptr = plane_ptr->dst.buf;
  int dst_stride = plane_ptr->dst.stride;
  // Ensure that mi_cols/mi_rows are calculated based on frame dimension aligned
  // to MI_SIZE.
  int plane_mi_cols = CEIL_POWER_OF_TWO(plane_ptr->dst.width, MI_SIZE_LOG2);
  int plane_mi_rows = CEIL_POWER_OF_TWO(plane_ptr->dst.height, MI_SIZE_LOG2);
  int y_range = AOMMIN((int)(plane_mi_rows - mi_row),
                             (1 << num_mis_in_lpf_unit_height_log2));
  int x_range = AOMMIN((int)(plane_mi_cols - mi_col), MAX_MIB_SIZE);

  ptrdiff_t mode_step = cm->mi_params.mi_stride;
  for (int x = 0; x < x_range; x++) {
    uint32_t curr_x = (uint)(mi_col + x);
    uint32_t y_start = mi_row;
    uint32_t y_end = (uint)(mi_row + y_range);
    int min_block_width = block_size_high[BLOCK_128X128];
    set_lpf_parameters_for_line_luma(params_buf, tx_buf, cm, xd, HORZ_EDGE,
                                     curr_x, y_start, plane_ptr, y_end,
                                     mode_step, &min_block_width);

    AV1_DEBLOCKING_PARAMETERS* @params = params_buf;
    TX_SIZE* tx_size = tx_buf;
    USE_FILTER_TYPE filter_type = USE_SINGLE;

    uint8_t* p = dst_ptr + x * MI_SIZE;

    if ((x & 3) == 0 && (x + 3) < x_range && min_block_width >= 16) {
      // If we are on a col which is a multiple of 4, and the minimum width is
      // 16 pixels, then the current and right 3 cols must contain the same
      // prediction block. This is because dim 16 can only happen every unit of
      // 4 mi's.
      filter_type = USE_QUAD;
      x += 3;
    } else if ((x + 1) < x_range && min_block_width >= 8) {
      filter_type = USE_DUAL;
      x += 1;
    }

    for (int y = 0; y < y_range;) {
      if (*tx_size == TX_INVALID) {
        @params->filter_length = 0;
        *tx_size = TX_4X4;
      }

      filter_horz(p, dst_stride, @params, cm->seq_params, filter_type);

      // advance the destination pointer
      uint32_t advance_units = (uint)tx_size_high_unit[*tx_size];
      y += unchecked((int)advance_units);
      p += advance_units * dst_stride * MI_SIZE;
      @params += advance_units;
      tx_size += advance_units;
    }
  }
}

    internal static void av1_filter_block_plane_horz_opt_chroma(AV1_COMMON* cm, MACROBLOCKD* xd, MACROBLOCKD_PLANE* plane_ptr, uint32_t mi_row, uint32_t mi_col, AV1_DEBLOCKING_PARAMETERS* params_buf, TX_SIZE* tx_buf, int plane, bool joint_filter_chroma, int num_mis_in_lpf_unit_height_log2)
    {
  uint32_t scale_horz = (uint)(plane_ptr->subsampling_x);
  uint32_t scale_vert = (uint)(plane_ptr->subsampling_y);
  int dst_stride = plane_ptr->dst.stride;
  // Ensure that mi_cols/mi_rows are calculated based on frame dimension aligned
  // to MI_SIZE.
  int mi_cols = ((plane_ptr->dst.width << (int)scale_horz) + MI_SIZE - 1) >> MI_SIZE_LOG2;
  int mi_rows = ((plane_ptr->dst.height << (int)scale_vert) + MI_SIZE - 1) >> MI_SIZE_LOG2;
  int plane_mi_rows = ROUND_POWER_OF_TWO(mi_rows, (int)scale_vert);
  int plane_mi_cols = ROUND_POWER_OF_TWO(mi_cols, (int)scale_horz);
  int y_range = AOMMIN((int)(plane_mi_rows - (mi_row >> (int)scale_vert)),
             ((1 << num_mis_in_lpf_unit_height_log2) >> (int)scale_vert));
  int x_range = AOMMIN((int)(plane_mi_cols - (mi_col >> (int)scale_horz)),
                             (MAX_MIB_SIZE >> (int)scale_horz));
  ptrdiff_t mode_step = cm->mi_params.mi_stride << (int)scale_vert;
  for (int x = 0; x < x_range; x++) {
    uint32_t y_start = (uint)(mi_row + (0 << (int)scale_vert));
    uint32_t curr_x = (uint)(mi_col + (x << (int)scale_horz));
    uint32_t y_end = (uint)(mi_row + (y_range << (int)scale_vert));
    int min_width = tx_size_wide[TX_64X64];
    set_lpf_parameters_for_line_chroma(params_buf, tx_buf, cm, xd, HORZ_EDGE,
                                       curr_x, y_start, plane_ptr, y_end,
                                       mode_step, (int)scale_horz, (int)scale_vert,
                                       &min_width, plane, (joint_filter_chroma ? 1 : 0));

    AV1_DEBLOCKING_PARAMETERS* @params = params_buf;
    TX_SIZE* tx_size = tx_buf;
    USE_FILTER_TYPE use_filter_type = USE_SINGLE;
    int x_inc = 0;

    if ((x & 3) == 0 && (x + 3) < x_range && min_width >= 16) {
      // If we are on a col which is a multiple of 4, and the minimum width is
      // 16 pixels, then the current and right 3 cols must contain the same tx
      // block. This is because dim 16 can only happen every unit of 4 mi's.
      use_filter_type = USE_QUAD;
      x_inc = 3;
    } else if (x % 2 == 0 && (x + 1) < x_range && min_width >= 8) {
      // If we are on an even col, and the minimum width is 8 pixels, then the
      // current and left cols must contain the same tx block. This is because
      // dim 4 can only happen every unit of 2**0, and 8 every unit of 2**1,
      // etc.
      use_filter_type = USE_DUAL;
      x_inc = 1;
    }

    for (int y = 0; y < y_range;) {
      // inner loop always filter vertical edges in a MI block. If MI size
      // is 8x8, it will first filter the vertical edge aligned with a 8x8
      // block. If 4x4 transform is used, it will then filter the internal
      // edge aligned with a 4x4 block
      if (*tx_size == TX_INVALID) {
        @params->filter_length = 0;
        *tx_size = TX_4X4;
      }

      int offset = y * MI_SIZE * dst_stride + x * MI_SIZE;
      if (joint_filter_chroma) {
        uint8_t* u_dst = plane_ptr[0].dst.buf + offset;
        uint8_t* v_dst = plane_ptr[1].dst.buf + offset;
        filter_horz_chroma(u_dst, v_dst, dst_stride, @params, cm->seq_params,
                           use_filter_type);
      } else {
        uint8_t* dst_ptr = plane_ptr->dst.buf + offset;
        filter_horz(dst_ptr, dst_stride, @params, cm->seq_params,
                    use_filter_type);
      }

      // advance the destination pointer
      int advance_units = tx_size_high_unit[*tx_size];
      y += advance_units;
      @params += advance_units;
      tx_size += advance_units;
    }
    x += x_inc;
  }
}
}

internal unsafe struct FilterMask
{
    public fixed uint64_t bits[4];
}

internal unsafe struct loopfilter
{
    public fixed int filter_level[2];
    public int filter_level_u;
    public int filter_level_v;
    public fixed int backup_filter_level[2];
    public int backup_filter_level_u;
    public int backup_filter_level_v;
    public int sharpness_level;
    public uint8_t mode_ref_delta_enabled;
    public uint8_t mode_ref_delta_update;
    public fixed int8_t ref_deltas[REF_FRAMES];
    public fixed int8_t mode_deltas[MAX_MODE_LF_DELTAS];
}

// Need to align this structure so when it is declared and
// passed it can be loaded into vector registers.
internal unsafe struct loop_filter_thresh
{
    public fixed uint8_t mblim[SIMD_WIDTH];
    public fixed uint8_t lim[SIMD_WIDTH];
    public fixed uint8_t hev_thr[SIMD_WIDTH];
}

internal unsafe struct loop_filter_info_n
{
    public A64<loop_filter_thresh> lfthr;
    public A3<A8<A2<A8<A2<uint8_t>>>>> lvl;
}

internal unsafe struct AV1_DEBLOCKING_PARAMETERS
{
    public uint8_t filter_length;
    public loop_filter_thresh* lfthr;
}

internal unsafe struct LFWorkerData
{
    public YV12_BUFFER_CONFIG* frame_buffer;
    public AV1_COMMON* cm;
    public A3<MACROBLOCKD_PLANE> planes;
    public MACROBLOCKD* xd;
    public A32<AV1_DEBLOCKING_PARAMETERS> params_buf;
    public fixed TX_SIZE tx_buf[MAX_MIB_SIZE];
    public aom_internal_error_info error_info;
}
