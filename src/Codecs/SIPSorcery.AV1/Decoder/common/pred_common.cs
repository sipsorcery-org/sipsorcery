//-----------------------------------------------------------------------------
// Filename: pred_common.cs
//
// Description: Port of:
//  - av1/common/pred_common.h
//  - av1/common/pred_common.c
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

internal static unsafe partial class pred_common
{
    // ---- pred_common.h ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint8_t get_segment_id(CommonModeInfoParams* mi_params, uint8_t* segment_ids, BLOCK_SIZE bsize, int mi_row, int mi_col)
    {
  int mi_offset = mi_row * mi_params->mi_cols + mi_col;
  int bw = mi_size_wide[bsize];
  int bh = mi_size_high[bsize];
  int xmis = AOMMIN(mi_params->mi_cols - mi_col, bw);
  int ymis = AOMMIN(mi_params->mi_rows - mi_row, bh);
  int seg_stride = mi_params->mi_cols;
  uint8_t segment_id = MAX_SEGMENTS;

  for (int y = 0; y < ymis; ++y) {
    for (int x = 0; x < xmis; ++x) {
      segment_id =
          (byte)(AOMMIN(segment_id, segment_ids[mi_offset + y * seg_stride + x]));
    }
  }

  Debug.Assert(segment_id < MAX_SEGMENTS);
  return segment_id;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint8_t av1_get_spatial_seg_pred(AV1_COMMON* cm, MACROBLOCKD* xd, int* cdf_index, int skip_over4x4)
    {
  int step_size = (skip_over4x4 != 0) ? 2 : 1;
  uint8_t prev_ul = UINT8_MAX;  // top left segment_id
  uint8_t prev_l = UINT8_MAX;   // left segment_id
  uint8_t prev_u = UINT8_MAX;   // top segment_id
  int mi_row = xd->mi_row;
  int mi_col = xd->mi_col;
  CommonModeInfoParams* mi_params = &cm->mi_params;
  uint8_t* seg_map = cm->cur_frame->seg_map;
  if ((xd->up_available) && (xd->left_available)) {
    prev_ul = get_segment_id(mi_params, seg_map, BLOCK_4X4, mi_row - step_size,
                             mi_col - step_size);
  }
  if (xd->up_available) {
    prev_u = get_segment_id(mi_params, seg_map, BLOCK_4X4, mi_row - step_size,
                            mi_col - 0);
  }
  if (xd->left_available) {
    prev_l = get_segment_id(mi_params, seg_map, BLOCK_4X4, mi_row - 0,
                            mi_col - step_size);
  }
  Debug.Assert(IMPLIES(prev_ul != UINT8_MAX,
                 prev_u != UINT8_MAX && prev_l != UINT8_MAX));

  // Pick CDF index based on number of matching/out-of-bounds segment IDs.
  if (prev_ul == UINT8_MAX) /* Edge cases */
    *cdf_index = 0;
  else if ((prev_ul == prev_u) && (prev_ul == prev_l))
    *cdf_index = 2;
  else if ((prev_ul == prev_u) || (prev_ul == prev_l) || (prev_u == prev_l))
    *cdf_index = 1;
  else
    *cdf_index = 0;

  // If 2 or more are identical returns that as predictor, otherwise prev_l.
  if (prev_u == UINT8_MAX)  // edge case
    return (byte)(prev_l == UINT8_MAX ? 0 : prev_l);
  if (prev_l == UINT8_MAX)  // edge case
    return prev_u;
  return (prev_ul == prev_u) ? prev_u : prev_l;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint8_t av1_get_pred_context_seg_id(MACROBLOCKD* xd)
    {
  MB_MODE_INFO* above_mi = xd->above_mbmi;
  MB_MODE_INFO* left_mi = xd->left_mbmi;
  int above_sip = (above_mi != null) ? above_mi->seg_id_predicted : 0;
  int left_sip = (left_mi != null) ? left_mi->seg_id_predicted : 0;

  return (byte)(above_sip + left_sip);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_comp_index_context(AV1_COMMON* cm, MACROBLOCKD* xd)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  RefCntBuffer* bck_buf = get_ref_frame_buf(cm, mbmi->ref_frame[0]);
  RefCntBuffer* fwd_buf = get_ref_frame_buf(cm, mbmi->ref_frame[1]);
  int bck_frame_index = 0; int fwd_frame_index = 0;
  int cur_frame_index = (int)(cm->cur_frame->order_hint);

  if (bck_buf != null) bck_frame_index = (int)(bck_buf->order_hint);
  if (fwd_buf != null) fwd_frame_index = (int)(fwd_buf->order_hint);

  int fwd = abs(get_relative_dist(&cm->seq_params->order_hint_info,
                                  fwd_frame_index, cur_frame_index));
  int bck = abs(get_relative_dist(&cm->seq_params->order_hint_info,
                                  cur_frame_index, bck_frame_index));

  MB_MODE_INFO* above_mi = xd->above_mbmi;
  MB_MODE_INFO* left_mi = xd->left_mbmi;

  int above_ctx = 0; int left_ctx = 0;
  int offset = ((fwd == bck) ? 1 : 0);

  if (above_mi != null) {
    if ((has_second_ref(above_mi)) != 0)
      above_ctx = above_mi->compound_idx;
    else if (above_mi->ref_frame[0] == ALTREF_FRAME)
      above_ctx = 1;
  }

  if (left_mi != null) {
    if ((has_second_ref(left_mi)) != 0)
      left_ctx = left_mi->compound_idx;
    else if (left_mi->ref_frame[0] == ALTREF_FRAME)
      left_ctx = 1;
  }

  return above_ctx + left_ctx + 3 * offset;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_comp_group_idx_context(MACROBLOCKD* xd)
    {
  MB_MODE_INFO* above_mi = xd->above_mbmi;
  MB_MODE_INFO* left_mi = xd->left_mbmi;
  int above_ctx = 0; int left_ctx = 0;

  if (above_mi != null) {
    if ((has_second_ref(above_mi)) != 0)
      above_ctx = above_mi->comp_group_idx;
    else if (above_mi->ref_frame[0] == ALTREF_FRAME)
      above_ctx = 3;
  }
  if (left_mi != null) {
    if ((has_second_ref(left_mi)) != 0)
      left_ctx = left_mi->comp_group_idx;
    else if (left_mi->ref_frame[0] == ALTREF_FRAME)
      left_ctx = 3;
  }

  return AOMMIN(5, above_ctx + left_ctx);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_seg_id(segmentation_probs* segp, MACROBLOCKD* xd)
    {
  return (ushort*)&(segp->pred_cdf[av1_get_pred_context_seg_id(xd)]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_skip_mode_context(MACROBLOCKD* xd)
    {
  MB_MODE_INFO* above_mi = xd->above_mbmi;
  MB_MODE_INFO* left_mi = xd->left_mbmi;
  int above_skip_mode = (above_mi != null) ? above_mi->skip_mode : 0;
  int left_skip_mode = (left_mi != null) ? left_mi->skip_mode : 0;
  return above_skip_mode + left_skip_mode;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_skip_txfm_context(MACROBLOCKD* xd)
    {
  MB_MODE_INFO* above_mi = xd->above_mbmi;
  MB_MODE_INFO* left_mi = xd->left_mbmi;
  int above_skip_txfm = (above_mi != null) ? above_mi->skip_txfm : 0;
  int left_skip_txfm = (left_mi != null) ? left_mi->skip_txfm : 0;
  return above_skip_txfm + left_skip_txfm;
}

    // Get a list of palette base colors that are used in the above and left blocks,
    // referred to as "color cache". The return value is the number of colors in the
    // cache (<= 2 * PALETTE_MAX_SIZE). The color values are stored in "cache"
    // in ascending order.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_palette_bsize_ctx(BLOCK_SIZE bsize)
    {
  Debug.Assert(bsize < BLOCK_SIZES_ALL);
  return num_pels_log2_lookup[bsize] - num_pels_log2_lookup[BLOCK_8X8];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_palette_mode_ctx(MACROBLOCKD* xd)
    {
  MB_MODE_INFO* above_mi = xd->above_mbmi;
  MB_MODE_INFO* left_mi = xd->left_mbmi;
  int ctx = 0;
  if (above_mi != null) ctx += ((above_mi->palette_mode_info.palette_size[0] > 0) ? 1 : 0);
  if (left_mi != null) ctx += ((left_mi->palette_mode_info.palette_size[0] > 0) ? 1 : 0);
  return ctx;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_reference_mode_cdf(MACROBLOCKD* xd)
    {
  return (ushort*)&(xd->tile_ctx->comp_inter_cdf[av1_get_reference_mode_context(xd)]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_skip_txfm_cdf(MACROBLOCKD* xd)
    {
  return (ushort*)&(xd->tile_ctx->skip_txfm_cdfs[av1_get_skip_txfm_context(xd)]);
}

    // == Uni-directional contexts ==

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_comp_reference_type_cdf(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_comp_reference_type_context(xd);
  return (ushort*)&(xd->tile_ctx->comp_ref_type_cdf[pred_context]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_uni_comp_ref_p(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_pred_context_uni_comp_ref_p(xd);
  return (ushort*)&(xd->tile_ctx->uni_comp_ref_cdf[pred_context][0]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_uni_comp_ref_p1(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_pred_context_uni_comp_ref_p1(xd);
  return (ushort*)&(xd->tile_ctx->uni_comp_ref_cdf[pred_context][1]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_uni_comp_ref_p2(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_pred_context_uni_comp_ref_p2(xd);
  return (ushort*)&(xd->tile_ctx->uni_comp_ref_cdf[pred_context][2]);
}

    // == Bi-directional contexts ==

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_comp_ref_p(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_pred_context_comp_ref_p(xd);
  return (ushort*)&(xd->tile_ctx->comp_ref_cdf[pred_context][0]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_comp_ref_p1(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_pred_context_comp_ref_p1(xd);
  return (ushort*)&(xd->tile_ctx->comp_ref_cdf[pred_context][1]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_comp_ref_p2(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_pred_context_comp_ref_p2(xd);
  return (ushort*)&(xd->tile_ctx->comp_ref_cdf[pred_context][2]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_comp_bwdref_p(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_pred_context_comp_bwdref_p(xd);
  return (ushort*)&(xd->tile_ctx->comp_bwdref_cdf[pred_context][0]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_comp_bwdref_p1(MACROBLOCKD* xd)
    {
  int pred_context = av1_get_pred_context_comp_bwdref_p1(xd);
  return (ushort*)&(xd->tile_ctx->comp_bwdref_cdf[pred_context][1]);
}

    // == Single contexts ==

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_single_ref_p1(MACROBLOCKD* xd)
    {
  return (ushort*)&(xd->tile_ctx
      ->single_ref_cdf[av1_get_pred_context_single_ref_p1(xd)][0]);
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_single_ref_p2(MACROBLOCKD* xd)
    {
  return (ushort*)&(xd->tile_ctx
      ->single_ref_cdf[av1_get_pred_context_single_ref_p2(xd)][1]);
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_single_ref_p3(MACROBLOCKD* xd)
    {
  return (ushort*)&(xd->tile_ctx
      ->single_ref_cdf[av1_get_pred_context_single_ref_p3(xd)][2]);
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_single_ref_p4(MACROBLOCKD* xd)
    {
  return (ushort*)&(xd->tile_ctx
      ->single_ref_cdf[av1_get_pred_context_single_ref_p4(xd)][3]);
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_single_ref_p5(MACROBLOCKD* xd)
    {
  return (ushort*)&(xd->tile_ctx
      ->single_ref_cdf[av1_get_pred_context_single_ref_p5(xd)][4]);
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* av1_get_pred_cdf_single_ref_p6(MACROBLOCKD* xd)
    {
  return (ushort*)&(xd->tile_ctx
      ->single_ref_cdf[av1_get_pred_context_single_ref_p6(xd)][5]);
}

    // Returns a context number for the given MB prediction signal
    // The mode info data structure has a one element border above and to the
    // left of the entries corresponding to real blocks.
    // The prediction flags in these dummy entries are initialized to 0.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_tx_size_context(MACROBLOCKD* xd)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  MB_MODE_INFO* above_mbmi = xd->above_mbmi;
  MB_MODE_INFO* left_mbmi = xd->left_mbmi;
  TX_SIZE max_tx_size = max_txsize_rect_lookup[mbmi->bsize];
  int max_tx_wide = tx_size_wide[max_tx_size];
  int max_tx_high = tx_size_high[max_tx_size];
  int has_above = ((xd->up_available) ? 1 : 0);
  int has_left = ((xd->left_available) ? 1 : 0);

  int above = ((xd->above_txfm_context[0] >= max_tx_wide) ? 1 : 0);
  int left = ((xd->left_txfm_context[0] >= max_tx_high) ? 1 : 0);

  if (has_above != 0)
    if ((is_inter_block(above_mbmi)) != 0)
      above = ((block_size_wide[above_mbmi->bsize] >= max_tx_wide) ? 1 : 0);

  if (has_left != 0)
    if ((is_inter_block(left_mbmi)) != 0)
      left = ((block_size_high[left_mbmi->bsize] >= max_tx_high) ? 1 : 0);

  if ((has_above != 0) && (has_left != 0))
    return (above + left);
  else if (has_above != 0)
    return above;
  else if (has_left != 0)
    return left;
  else
    return 0;
}

    // ---- pred_common.c ----

    // Returns a context number for the given MB prediction signal
    private static InterpFilter get_ref_filter_type(MB_MODE_INFO* ref_mbmi, MACROBLOCKD* xd, int dir, MV_REFERENCE_FRAME ref_frame)
    {
  _ = xd;

  return ((ref_mbmi->ref_frame[0] == ref_frame ||
           ref_mbmi->ref_frame[1] == ref_frame)
              ? av1_extract_interp_filter(ref_mbmi->interp_filters, dir & 0x01)
              : SWITCHABLE_FILTERS);
}

    internal static int av1_get_pred_context_switchable_interp(MACROBLOCKD* xd, int dir)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  int ctx_offset = ((mbmi->ref_frame[1] > INTRA_FRAME) ? 1 : 0) * INTER_FILTER_COMP_OFFSET;
  Debug.Assert(dir == 0 || dir == 1);
  MV_REFERENCE_FRAME ref_frame = mbmi->ref_frame[0];
  // Note:
  // The mode info data structure has a one element border above and to the
  // left of the entries corresponding to real macroblocks.
  // The prediction flags in these dummy entries are initialized to 0.
  int filter_type_ctx = ctx_offset + (dir & 0x01) * INTER_FILTER_DIR_OFFSET;
  int left_type = SWITCHABLE_FILTERS;
  int above_type = SWITCHABLE_FILTERS;

  if (xd->left_available)
    left_type = get_ref_filter_type(xd->mi[-1], xd, dir, ref_frame);

  if (xd->up_available)
    above_type =
        get_ref_filter_type(xd->mi[-xd->mi_stride], xd, dir, ref_frame);

  if (left_type == above_type) {
    filter_type_ctx += left_type;
  } else if (left_type == SWITCHABLE_FILTERS) {
    Debug.Assert(above_type != SWITCHABLE_FILTERS);
    filter_type_ctx += above_type;
  } else if (above_type == SWITCHABLE_FILTERS) {
    Debug.Assert(left_type != SWITCHABLE_FILTERS);
    filter_type_ctx += left_type;
  } else {
    filter_type_ctx += SWITCHABLE_FILTERS;
  }

  return filter_type_ctx;
}

    private static void palette_add_to_cache(uint16_t* cache, int* n, uint16_t val)
    {
  // Do not add an already existing value
  if (*n > 0 && val == cache[*n - 1]) return;

  cache[(*n)++] = val;
}

    internal static int av1_get_palette_cache(MACROBLOCKD* xd, int plane, uint16_t* cache)
    {
  int row = -xd->mb_to_top_edge >> 3;
  // Do not refer to above SB row when on SB boundary.
  MB_MODE_INFO* above_mi = ((row % (1 << MIN_SB_SIZE_LOG2)) != 0) ? xd->above_mbmi : null;
  MB_MODE_INFO* left_mi = xd->left_mbmi;
  int above_n = 0; int left_n = 0;
  if (above_mi != null) above_n = above_mi->palette_mode_info.palette_size[((plane != 0) ? 1 : 0)];
  if (left_mi != null) left_n = left_mi->palette_mode_info.palette_size[((plane != 0) ? 1 : 0)];
  if (above_n == 0 && left_n == 0) return 0;
  int above_idx = plane * PALETTE_MAX_SIZE;
  int left_idx = plane * PALETTE_MAX_SIZE;
  int n = 0;
  uint16_t* above_colors = (above_mi != null) ? above_mi->palette_mode_info.palette_colors : null;
  uint16_t* left_colors = (left_mi != null) ? left_mi->palette_mode_info.palette_colors : null;
  // Merge the sorted lists of base colors from above and left to get
  // combined sorted color cache.
  while (above_n > 0 && left_n > 0) {
    uint16_t v_above = above_colors[above_idx];
    uint16_t v_left = left_colors[left_idx];
    if (v_left < v_above) {
      palette_add_to_cache(cache, &n, v_left);
      ++left_idx;
      --left_n;
    } else {
      palette_add_to_cache(cache, &n, v_above);
      ++above_idx;
      --above_n;
      if (v_left == v_above) {
        ++left_idx;
        --left_n;
      }
    }
  }
  while (above_n-- > 0) {
    uint16_t val = above_colors[above_idx++];
    palette_add_to_cache(cache, &n, val);
  }
  while (left_n-- > 0) {
    uint16_t val = left_colors[left_idx++];
    palette_add_to_cache(cache, &n, val);
  }
  Debug.Assert(n <= 2 * PALETTE_MAX_SIZE);
  return n;
}

    // The mode info data structure has a one element border above and to the
    // left of the entries corresponding to real macroblocks.
    // The prediction flags in these dummy entries are initialized to 0.
    // 0 - inter/inter, inter/--, --/inter, --/--
    // 1 - intra/inter, inter/intra
    // 2 - intra/--, --/intra
    // 3 - intra/intra
    internal static int av1_get_intra_inter_context(MACROBLOCKD* xd)
    {
  MB_MODE_INFO* above_mbmi = xd->above_mbmi;
  MB_MODE_INFO* left_mbmi = xd->left_mbmi;
  int has_above = ((xd->up_available) ? 1 : 0);
  int has_left = ((xd->left_available) ? 1 : 0);

  if ((has_above != 0) && (has_left != 0)) {  // both edges available
    int above_intra = (((is_inter_block(above_mbmi)) == 0) ? 1 : 0);
    int left_intra = (((is_inter_block(left_mbmi)) == 0) ? 1 : 0);
    return (left_intra != 0) && (above_intra != 0) ? 3 : (((left_intra != 0) || (above_intra != 0)) ? 1 : 0);
  } else if ((has_above != 0) || (has_left != 0)) {  // one edge available
    return 2 * (((is_inter_block((has_above != 0) ? above_mbmi : left_mbmi)) == 0) ? 1 : 0);
  } else {
    return 0;
  }
}

    internal static int av1_get_reference_mode_context(MACROBLOCKD* xd)
    {
  int ctx;
  MB_MODE_INFO* above_mbmi = xd->above_mbmi;
  MB_MODE_INFO* left_mbmi = xd->left_mbmi;
  int has_above = ((xd->up_available) ? 1 : 0);
  int has_left = ((xd->left_available) ? 1 : 0);

  // Note:
  // The mode info data structure has a one element border above and to the
  // left of the entries corresponding to real macroblocks.
  // The prediction flags in these dummy entries are initialized to 0.
  if ((has_above != 0) && (has_left != 0)) {  // both edges available
    if (((has_second_ref(above_mbmi)) == 0) && ((has_second_ref(left_mbmi)) == 0))
      // neither edge uses comp pred (0/1)
      ctx = (((((above_mbmi->ref_frame[0]) >= BWDREF_FRAME) && ((above_mbmi->ref_frame[0]) <= ALTREF_FRAME)) ^
            (((left_mbmi->ref_frame[0]) >= BWDREF_FRAME) && ((left_mbmi->ref_frame[0]) <= ALTREF_FRAME))) ? 1 : 0);
    else if ((has_second_ref(above_mbmi)) == 0)
      // one of two edges uses comp pred (2/3)
      ctx = 2 + (((((above_mbmi->ref_frame[0]) >= BWDREF_FRAME) && ((above_mbmi->ref_frame[0]) <= ALTREF_FRAME)) ||
                 ((is_inter_block(above_mbmi)) == 0)) ? 1 : 0);
    else if ((has_second_ref(left_mbmi)) == 0)
      // one of two edges uses comp pred (2/3)
      ctx = 2 + (((((left_mbmi->ref_frame[0]) >= BWDREF_FRAME) && ((left_mbmi->ref_frame[0]) <= ALTREF_FRAME)) ||
                 ((is_inter_block(left_mbmi)) == 0)) ? 1 : 0);
    else  // both edges use comp pred (4)
      ctx = 4;
  } else if ((has_above != 0) || (has_left != 0)) {  // one edge available
    MB_MODE_INFO* edge_mbmi = (has_above != 0) ? above_mbmi : left_mbmi;

    if ((has_second_ref(edge_mbmi)) == 0)
      // edge does not use comp pred (0/1)
      ctx = ((((edge_mbmi->ref_frame[0]) >= BWDREF_FRAME) && ((edge_mbmi->ref_frame[0]) <= ALTREF_FRAME)) ? 1 : 0);
    else
      // edge uses comp pred (3)
      ctx = 3;
  } else {  // no edges available (1)
    ctx = 1;
  }
  Debug.Assert(ctx >= 0 && ctx < COMP_INTER_CONTEXTS);
  return ctx;
}

    internal static int av1_get_comp_reference_type_context(MACROBLOCKD* xd)
    {
  int pred_context;
  MB_MODE_INFO* above_mbmi = xd->above_mbmi;
  MB_MODE_INFO* left_mbmi = xd->left_mbmi;
  int above_in_image = ((xd->up_available) ? 1 : 0);
  int left_in_image = ((xd->left_available) ? 1 : 0);

  if ((above_in_image != 0) && (left_in_image != 0)) {  // both edges available
    int above_intra = (((is_inter_block(above_mbmi)) == 0) ? 1 : 0);
    int left_intra = (((is_inter_block(left_mbmi)) == 0) ? 1 : 0);

    if ((above_intra != 0) && (left_intra != 0)) {  // intra/intra
      pred_context = 2;
    } else if ((above_intra != 0) || (left_intra != 0)) {  // intra/inter
      MB_MODE_INFO* inter_mbmi = (above_intra != 0) ? left_mbmi : above_mbmi;

      if ((has_second_ref(inter_mbmi)) == 0)  // single pred
        pred_context = 2;
      else  // comp pred
        pred_context = 1 + 2 * has_uni_comp_refs(inter_mbmi);
    } else {  // inter/inter
      int a_sg = (((has_second_ref(above_mbmi)) == 0) ? 1 : 0);
      int l_sg = (((has_second_ref(left_mbmi)) == 0) ? 1 : 0);
      MV_REFERENCE_FRAME frfa = above_mbmi->ref_frame[0];
      MV_REFERENCE_FRAME frfl = left_mbmi->ref_frame[0];

      if ((a_sg != 0) && (l_sg != 0)) {  // single/single
        pred_context = 1 + 2 * ((!((((frfa) >= BWDREF_FRAME) && ((frfa) <= ALTREF_FRAME)) ^
                                  (((frfl) >= BWDREF_FRAME) && ((frfl) <= ALTREF_FRAME)))) ? 1 : 0);
      } else if ((l_sg != 0) || (a_sg != 0)) {  // single/comp
        int uni_rfc = (a_sg != 0) ? has_uni_comp_refs(left_mbmi) : has_uni_comp_refs(above_mbmi);

        if (uni_rfc == 0)  // comp bidir
          pred_context = 1;
        else  // comp unidir
          pred_context = 3 + ((!((((frfa) >= BWDREF_FRAME) && ((frfa) <= ALTREF_FRAME)) ^
                                (((frfl) >= BWDREF_FRAME) && ((frfl) <= ALTREF_FRAME)))) ? 1 : 0);
      } else {  // comp/comp
        int a_uni_rfc = has_uni_comp_refs(above_mbmi);
        int l_uni_rfc = has_uni_comp_refs(left_mbmi);

        if ((a_uni_rfc == 0) && (l_uni_rfc == 0))  // bidir/bidir
          pred_context = 0;
        else if ((a_uni_rfc == 0) || (l_uni_rfc == 0))  // unidir/bidir
          pred_context = 2;
        else  // unidir/unidir
          pred_context =
              3 + ((!((frfa == BWDREF_FRAME) ^ (frfl == BWDREF_FRAME))) ? 1 : 0);
      }
    }
  } else if ((above_in_image != 0) || (left_in_image != 0)) {  // one edge available
    MB_MODE_INFO* edge_mbmi = (above_in_image != 0) ? above_mbmi : left_mbmi;

    if ((is_inter_block(edge_mbmi)) == 0) {  // intra
      pred_context = 2;
    } else {                           // inter
      if ((has_second_ref(edge_mbmi)) == 0)  // single pred
        pred_context = 2;
      else  // comp pred
        pred_context = 4 * has_uni_comp_refs(edge_mbmi);
    }
  } else {  // no edges available
    pred_context = 2;
  }

  Debug.Assert(pred_context >= 0 && pred_context < COMP_REF_TYPE_CONTEXTS);
  return pred_context;
}

    // Returns a context number for the given MB prediction signal
    //
    // Signal the uni-directional compound reference frame pair as either
    // (BWDREF, ALTREF), or (LAST, LAST2) / (LAST, LAST3) / (LAST, GOLDEN),
    // conditioning on the pair is known as uni-directional.
    //
    // 3 contexts: Voting is used to compare the count of forward references with
    //             that of backward references from the spatial neighbors.
    internal static int av1_get_pred_context_uni_comp_ref_p(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Count of forward references (L, L2, L3, or G)
  int frf_count = ref_counts[LAST_FRAME] + ref_counts[LAST2_FRAME] +
                        ref_counts[LAST3_FRAME] + ref_counts[GOLDEN_FRAME];
  // Count of backward references (B or A)
  int brf_count = ref_counts[BWDREF_FRAME] + ref_counts[ALTREF2_FRAME] +
                        ref_counts[ALTREF_FRAME];

  int pred_context = (frf_count == brf_count) ? 1 : ((frf_count < brf_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < UNI_COMP_REF_CONTEXTS);
  return pred_context;
}

    // Returns a context number for the given MB prediction signal
    //
    // Signal the uni-directional compound reference frame pair as
    // either (LAST, LAST2), or (LAST, LAST3) / (LAST, GOLDEN),
    // conditioning on the pair is known as one of the above three.
    //
    // 3 contexts: Voting is used to compare the count of LAST2_FRAME with the
    //             total count of LAST3/GOLDEN from the spatial neighbors.
    internal static int av1_get_pred_context_uni_comp_ref_p1(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Count of LAST2
  int last2_count = ref_counts[LAST2_FRAME];
  // Count of LAST3 or GOLDEN
  int last3_or_gld_count = ref_counts[LAST3_FRAME] + ref_counts[GOLDEN_FRAME];

  int pred_context = (last2_count == last3_or_gld_count)
                               ? 1
                               : ((last2_count < last3_or_gld_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < UNI_COMP_REF_CONTEXTS);
  return pred_context;
}

    // Returns a context number for the given MB prediction signal
    //
    // Signal the uni-directional compound reference frame pair as
    // either (LAST, LAST3) or (LAST, GOLDEN),
    // conditioning on the pair is known as one of the above two.
    //
    // 3 contexts: Voting is used to compare the count of LAST3_FRAME with the
    //             total count of GOLDEN_FRAME from the spatial neighbors.
    internal static int av1_get_pred_context_uni_comp_ref_p2(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Count of LAST3
  int last3_count = ref_counts[LAST3_FRAME];
  // Count of GOLDEN
  int gld_count = ref_counts[GOLDEN_FRAME];

  int pred_context = (last3_count == gld_count) ? 1 : ((last3_count < gld_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < UNI_COMP_REF_CONTEXTS);
  return pred_context;
}

    // == Common context functions for both comp and single ref ==
    //
    // Obtain contexts to signal a reference frame to be either LAST/LAST2 or
    // LAST3/GOLDEN.
    private static int get_pred_context_ll2_or_l3gld(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Count of LAST + LAST2
  int last_last2_count = ref_counts[LAST_FRAME] + ref_counts[LAST2_FRAME];
  // Count of LAST3 + GOLDEN
  int last3_gld_count = ref_counts[LAST3_FRAME] + ref_counts[GOLDEN_FRAME];

  int pred_context = (last_last2_count == last3_gld_count)
                               ? 1
                               : ((last_last2_count < last3_gld_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);
  return pred_context;
}

    // Obtain contexts to signal a reference frame to be either LAST or LAST2.
    private static int get_pred_context_last_or_last2(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Count of LAST
  int last_count = ref_counts[LAST_FRAME];
  // Count of LAST2
  int last2_count = ref_counts[LAST2_FRAME];

  int pred_context = (last_count == last2_count) ? 1 : ((last_count < last2_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);
  return pred_context;
}

    // Obtain contexts to signal a reference frame to be either LAST3 or GOLDEN.
    private static int get_pred_context_last3_or_gld(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Count of LAST3
  int last3_count = ref_counts[LAST3_FRAME];
  // Count of GOLDEN
  int gld_count = ref_counts[GOLDEN_FRAME];

  int pred_context = (last3_count == gld_count) ? 1 : ((last3_count < gld_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);
  return pred_context;
}

    // Obtain contexts to signal a reference frame be either BWDREF/ALTREF2, or
    // ALTREF.
    private static int get_pred_context_brfarf2_or_arf(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Counts of BWDREF, ALTREF2, or ALTREF frames (B, A2, or A)
  int brfarf2_count = ref_counts[BWDREF_FRAME] + ref_counts[ALTREF2_FRAME];
  int arf_count = ref_counts[ALTREF_FRAME];

  int pred_context = (brfarf2_count == arf_count) ? 1 : ((brfarf2_count < arf_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);
  return pred_context;
}

    // Obtain contexts to signal a reference frame be either BWDREF or ALTREF2.
    private static int get_pred_context_brf_or_arf2(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Count of BWDREF frames (B)
  int brf_count = ref_counts[BWDREF_FRAME];
  // Count of ALTREF2 frames (A2)
  int arf2_count = ref_counts[ALTREF2_FRAME];

  int pred_context = (brf_count == arf2_count) ? 1 : ((brf_count < arf2_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);
  return pred_context;
}

    // == Context functions for comp ref ==
    //
    // Returns a context number for the given MB prediction signal
    // Signal the first reference frame for a compound mode be either
    // GOLDEN/LAST3, or LAST/LAST2.
    internal static int av1_get_pred_context_comp_ref_p(MACROBLOCKD* xd)
    {
  return get_pred_context_ll2_or_l3gld(xd);
}

    // Returns a context number for the given MB prediction signal
    // Signal the first reference frame for a compound mode be LAST,
    // conditioning on that it is known either LAST/LAST2.
    internal static int av1_get_pred_context_comp_ref_p1(MACROBLOCKD* xd)
    {
  return get_pred_context_last_or_last2(xd);
}

    // Returns a context number for the given MB prediction signal
    // Signal the first reference frame for a compound mode be GOLDEN,
    // conditioning on that it is known either GOLDEN or LAST3.
    internal static int av1_get_pred_context_comp_ref_p2(MACROBLOCKD* xd)
    {
  return get_pred_context_last3_or_gld(xd);
}

    // Signal the 2nd reference frame for a compound mode be either
    // ALTREF, or ALTREF2/BWDREF.
    internal static int av1_get_pred_context_comp_bwdref_p(MACROBLOCKD* xd)
    {
  return get_pred_context_brfarf2_or_arf(xd);
}

    // Signal the 2nd reference frame for a compound mode be either
    // ALTREF2 or BWDREF.
    internal static int av1_get_pred_context_comp_bwdref_p1(MACROBLOCKD* xd)
    {
  return get_pred_context_brf_or_arf2(xd);
}

    // == Context functions for single ref ==
    //
    // For the bit to signal whether the single reference is a forward reference
    // frame or a backward reference frame.
    internal static int av1_get_pred_context_single_ref_p1(MACROBLOCKD* xd)
    {
  uint8_t* ref_counts = &xd->neighbors_ref_counts[0];

  // Count of forward reference frames
  int fwd_count = ref_counts[LAST_FRAME] + ref_counts[LAST2_FRAME] +
                        ref_counts[LAST3_FRAME] + ref_counts[GOLDEN_FRAME];
  // Count of backward reference frames
  int bwd_count = ref_counts[BWDREF_FRAME] + ref_counts[ALTREF2_FRAME] +
                        ref_counts[ALTREF_FRAME];

  int pred_context = (fwd_count == bwd_count) ? 1 : ((fwd_count < bwd_count) ? 0 : 2);

  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);
  return pred_context;
}

    // For the bit to signal whether the single reference is ALTREF_FRAME or
    // non-ALTREF backward reference frame, knowing that it shall be either of
    // these 2 choices.
    internal static int av1_get_pred_context_single_ref_p2(MACROBLOCKD* xd)
    {
  return get_pred_context_brfarf2_or_arf(xd);
}

    // For the bit to signal whether the single reference is LAST3/GOLDEN or
    // LAST2/LAST, knowing that it shall be either of these 2 choices.
    internal static int av1_get_pred_context_single_ref_p3(MACROBLOCKD* xd)
    {
  return get_pred_context_ll2_or_l3gld(xd);
}

    // For the bit to signal whether the single reference is LAST2_FRAME or
    // LAST_FRAME, knowing that it shall be either of these 2 choices.
    internal static int av1_get_pred_context_single_ref_p4(MACROBLOCKD* xd)
    {
  return get_pred_context_last_or_last2(xd);
}

    // For the bit to signal whether the single reference is GOLDEN_FRAME or
    // LAST3_FRAME, knowing that it shall be either of these 2 choices.
    internal static int av1_get_pred_context_single_ref_p5(MACROBLOCKD* xd)
    {
  return get_pred_context_last3_or_gld(xd);
}

    // For the bit to signal whether the single reference is ALTREF2_FRAME or
    // BWDREF_FRAME, knowing that it shall be either of these 2 choices.
    internal static int av1_get_pred_context_single_ref_p6(MACROBLOCKD* xd)
    {
  return get_pred_context_brf_or_arf2(xd);
}
}
