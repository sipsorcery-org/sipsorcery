//-----------------------------------------------------------------------------
// Filename: vp9_segmentation.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_segmentation.h
//  - vp9/encoder/vp9_segmentation.c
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

internal static unsafe partial class vp9_segmentation
{
    // ---- vp9_segmentation.h ----

    // The values given for each segment can be either deltas (from the default
    // value chosen for the frame) or absolute values.
    //
    // Valid range for abs values is (0-127 for MB_LVL_ALT_Q), (0-63 for
    // SEGMENT_ALT_LF)
    // Valid range for delta values are (+/-127 for MB_LVL_ALT_Q), (+/-63 for
    // SEGMENT_ALT_LF)
    //
    // abs_delta = SEGMENT_DELTADATA (deltas) abs_delta = SEGMENT_ABSDATA (use
    // the absolute values given).

    // ---- vp9_segmentation.c ----

    internal static void vp9_enable_segmentation(segmentation* seg)
    {
  seg->enabled = 1;
  seg->update_map = 1;
  seg->update_data = 1;
}

    internal static void vp9_disable_segmentation(segmentation* seg)
    {
  seg->enabled = 0;
  seg->update_map = 0;
  seg->update_data = 0;
}

    internal static void vp9_set_segment_data(segmentation* seg, sbyte* feature_data, byte abs_delta)
    {
  seg->abs_delta = abs_delta;

  memcpy((void*)&(seg->feature_data), feature_data, (32 * sizeof(int16_t)));
}
    internal static void vp9_disable_segfeature(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id)
    {
  seg->feature_mask[segment_id] &= ~(1u << feature_id);
}

    internal static void vp9_clear_segdata(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id)
    {
  seg->feature_data[segment_id][feature_id] = 0;
}

    internal static void vp9_psnr_aq_mode_setup(segmentation* seg)
    {
  int i;

  vp9_enable_segmentation(seg);
  vp9_clearall_segfeatures(seg);
  seg->abs_delta = SEGMENT_DELTADATA;

  for (i = 0; i < MAX_SEGMENTS; ++i) {
    vp9_set_segdata(seg, i, SEG_LVL_ALT_Q, 2 * (i - (MAX_SEGMENTS / 2)));
    vp9_enable_segfeature(seg, i, SEG_LVL_ALT_Q);
  }
}

    internal static void vp9_perceptual_aq_mode_setup(VP9_COMP* cpi, segmentation* seg)
    {
  VP9_COMMON* cm = &cpi->common;
  int seg_counts = cpi->kmeans_ctr_num;
  int base_qindex = cm->base_qindex;
  double base_qstep = vp9_convert_qindex_to_q(base_qindex, cm->bit_depth);
  double mid_ctr = cpi->kmeans_ctr_ls[seg_counts / 2];
  double var_diff_scale = 4.0;
  int i;

  Debug.Assert(seg_counts <= MAX_SEGMENTS);

  vp9_enable_segmentation(seg);
  vp9_clearall_segfeatures(seg);
  seg->abs_delta = SEGMENT_DELTADATA;

  for (i = 0; i < seg_counts / 2; ++i) {
    double wiener_var_diff = mid_ctr - cpi->kmeans_ctr_ls[i];
    double target_qstep = base_qstep / (1.0 + wiener_var_diff / var_diff_scale);
    int target_qindex = vp9_convert_q_to_qindex(target_qstep, cm->bit_depth);
    Debug.Assert(wiener_var_diff >= 0.0);

    vp9_set_segdata(seg, i, SEG_LVL_ALT_Q, target_qindex - base_qindex);
    vp9_enable_segfeature(seg, i, SEG_LVL_ALT_Q);
  }

  vp9_set_segdata(seg, i, SEG_LVL_ALT_Q, 0);
  vp9_enable_segfeature(seg, i, SEG_LVL_ALT_Q);

  for (; i < seg_counts; ++i) {
    double wiener_var_diff = cpi->kmeans_ctr_ls[i] - mid_ctr;
    double target_qstep = base_qstep * (1.0 + wiener_var_diff / var_diff_scale);
    int target_qindex = vp9_convert_q_to_qindex(target_qstep, cm->bit_depth);
    Debug.Assert(wiener_var_diff >= 0.0);

    vp9_set_segdata(seg, i, SEG_LVL_ALT_Q, target_qindex - base_qindex);
    vp9_enable_segfeature(seg, i, SEG_LVL_ALT_Q);
  }
}

    // Based on set of segment counts calculate a probability tree
    private static void calc_segtree_probs(int* segcounts, vpx_prob* segment_tree_probs)
    {
  // Work out probabilities of each segment
  int c01 = segcounts[0] + segcounts[1];
  int c23 = segcounts[2] + segcounts[3];
  int c45 = segcounts[4] + segcounts[5];
  int c67 = segcounts[6] + segcounts[7];

  segment_tree_probs[0] = get_binary_prob((uint)(c01 + c23), (uint)(c45 + c67));
  segment_tree_probs[1] = get_binary_prob((uint)c01, (uint)c23);
  segment_tree_probs[2] = get_binary_prob((uint)c45, (uint)c67);
  segment_tree_probs[3] = get_binary_prob((uint)segcounts[0], (uint)segcounts[1]);
  segment_tree_probs[4] = get_binary_prob((uint)segcounts[2], (uint)segcounts[3]);
  segment_tree_probs[5] = get_binary_prob((uint)segcounts[4], (uint)segcounts[5]);
  segment_tree_probs[6] = get_binary_prob((uint)segcounts[6], (uint)segcounts[7]);
}

    // Based on set of segment counts and probabilities calculate a cost estimate
    private static int cost_segmap(int* segcounts, vpx_prob* probs)
    {
  int c01 = segcounts[0] + segcounts[1];
  int c23 = segcounts[2] + segcounts[3];
  int c45 = segcounts[4] + segcounts[5];
  int c67 = segcounts[6] + segcounts[7];
  int c0123 = c01 + c23;
  int c4567 = c45 + c67;

  // Cost the top node of the tree
  int cost = c0123 * (vp9_prob_cost[probs[0]]) + c4567 * (vp9_prob_cost[256 - (probs[0])]);

  // Cost subsequent levels
  if (c0123 > 0) {
    cost += c01 * (vp9_prob_cost[probs[1]]) + c23 * (vp9_prob_cost[256 - (probs[1])]);

    if (c01 > 0)
      cost += segcounts[0] * (vp9_prob_cost[probs[3]]) +
              segcounts[1] * (vp9_prob_cost[256 - (probs[3])]);
    if (c23 > 0)
      cost += segcounts[2] * (vp9_prob_cost[probs[4]]) +
              segcounts[3] * (vp9_prob_cost[256 - (probs[4])]);
  }

  if (c4567 > 0) {
    cost += c45 * (vp9_prob_cost[probs[2]]) + c67 * (vp9_prob_cost[256 - (probs[2])]);

    if (c45 > 0)
      cost += segcounts[4] * (vp9_prob_cost[probs[5]]) +
              segcounts[5] * (vp9_prob_cost[256 - (probs[5])]);
    if (c67 > 0)
      cost += segcounts[6] * (vp9_prob_cost[probs[6]]) +
              segcounts[7] * (vp9_prob_cost[256 - (probs[6])]);
  }

  return cost;
}

    private static void count_segs(VP9_COMMON* cm, MACROBLOCKD* xd, TileInfo* tile, MODE_INFO** mi, int* no_pred_segcounts, A2<int>* temporal_predictor_count, int* t_unpred_seg_counts, int bw, int bh, int mi_row, int mi_col)
    {
  int segment_id;

  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  xd->mi = mi;
  segment_id = xd->mi[0]->segment_id;

  set_mi_row_col(xd, tile, mi_row, bh, mi_col, bw, cm->mi_rows, cm->mi_cols);

  // Count the number of hits on each segment with no prediction
  no_pred_segcounts[segment_id]++;

  // Temporal prediction not allowed on key frames
  if (cm->frame_type != KEY_FRAME) {
    BLOCK_SIZE bsize = xd->mi[0]->sb_type;
    // Test to see if the segment id matches the predicted value.
    int pred_segment_id = get_segment_id(cm, cm->last_frame_seg_map, bsize, mi_row, mi_col);
    int pred_flag = ((pred_segment_id == segment_id) ? 1 : 0);
    int pred_context = vp9_get_pred_context_seg_id(xd);

    // Store the prediction status for this mb and update counts
    // as appropriate
    xd->mi[0]->seg_id_predicted = (sbyte)pred_flag;
    temporal_predictor_count[pred_context][pred_flag]++;

    // Update the "unpredicted" segment count
    if (pred_flag == 0) t_unpred_seg_counts[segment_id]++;
  }
}

    private static void count_segs_sb(VP9_COMMON* cm, MACROBLOCKD* xd, TileInfo* tile, MODE_INFO** mi, int* no_pred_segcounts, A2<int>* temporal_predictor_count, int* t_unpred_seg_counts, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  int mis = cm->mi_stride;
  int bw; int bh;
  int bs = num_8x8_blocks_wide_lookup[bsize]; int hbs = bs / 2;

  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  bw = num_8x8_blocks_wide_lookup[mi[0]->sb_type];
  bh = num_8x8_blocks_high_lookup[mi[0]->sb_type];

  if (bw == bs && bh == bs) {
    count_segs(cm, xd, tile, mi, no_pred_segcounts, temporal_predictor_count,
               t_unpred_seg_counts, bs, bs, mi_row, mi_col);
  } else if (bw == bs && bh < bs) {
    count_segs(cm, xd, tile, mi, no_pred_segcounts, temporal_predictor_count,
               t_unpred_seg_counts, bs, hbs, mi_row, mi_col);
    count_segs(cm, xd, tile, mi + hbs * mis, no_pred_segcounts,
               temporal_predictor_count, t_unpred_seg_counts, bs, hbs,
               mi_row + hbs, mi_col);
  } else if (bw < bs && bh == bs) {
    count_segs(cm, xd, tile, mi, no_pred_segcounts, temporal_predictor_count,
               t_unpred_seg_counts, hbs, bs, mi_row, mi_col);
    count_segs(cm, xd, tile, mi + hbs, no_pred_segcounts,
               temporal_predictor_count, t_unpred_seg_counts, hbs, bs, mi_row,
               mi_col + hbs);
  } else {
    BLOCK_SIZE subsize = subsize_lookup[PARTITION_SPLIT][bsize];
    int n;

    Debug.Assert(bw < bs && bh < bs);

    for (n = 0; n < 4; n++) {
      int mi_dc = hbs * (n & 1);
      int mi_dr = hbs * (n >> 1);

      count_segs_sb(cm, xd, tile, &mi[mi_dr * mis + mi_dc], no_pred_segcounts,
                    temporal_predictor_count, t_unpred_seg_counts,
                    mi_row + mi_dr, mi_col + mi_dc, subsize);
    }
  }
}

    internal static void vp9_choose_segmap_coding_method(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  segmentation* seg = &cm->seg;

  int no_pred_cost;
  int t_pred_cost = INT_MAX;

  int i; int tile_col; int mi_row; int mi_col;

  A2<int>* temporal_predictor_count = stackalloc A2<int>[PREDICTION_PROBS]; memset(temporal_predictor_count, 0, 6 * sizeof(int));
  int* no_pred_segcounts = stackalloc int[MAX_SEGMENTS]; memset(no_pred_segcounts, 0, 8 * sizeof(int));
  int* t_unpred_seg_counts = stackalloc int[MAX_SEGMENTS]; memset(t_unpred_seg_counts, 0, 8 * sizeof(int));

  vpx_prob* no_pred_tree = stackalloc vpx_prob[SEG_TREE_PROBS];
  vpx_prob* t_pred_tree = stackalloc vpx_prob[SEG_TREE_PROBS];
  vpx_prob* t_nopred_prob = stackalloc vpx_prob[PREDICTION_PROBS];

  // Set default state for the segment tree probabilities and the
  // temporal coding probabilities
  memset(seg->tree_probs, 255, (7 * sizeof(vpx_prob)));
  memset(seg->pred_probs, 255, (3 * sizeof(vpx_prob)));

  // First of all generate stats regarding how well the last segment map
  // predicts this one
  for (tile_col = 0; tile_col < 1 << cm->log2_tile_cols; tile_col++) {
    TileInfo tile;
    MODE_INFO** mi_ptr;
    vp9_tile_init(&tile, cm, 0, tile_col);

    mi_ptr = cm->mi_grid_visible + tile.mi_col_start;
    for (mi_row = 0; mi_row < cm->mi_rows;
         mi_row += 8, mi_ptr += 8 * cm->mi_stride) {
      MODE_INFO** mi = mi_ptr;
      for (mi_col = tile.mi_col_start; mi_col < tile.mi_col_end;
           mi_col += 8, mi += 8)
        count_segs_sb(cm, xd, &tile, mi, no_pred_segcounts,
                      temporal_predictor_count, t_unpred_seg_counts, mi_row,
                      mi_col, BLOCK_64X64);
    }
  }

  // Work out probability tree for coding segments without prediction
  // and the cost.
  calc_segtree_probs(no_pred_segcounts, no_pred_tree);
  no_pred_cost = cost_segmap(no_pred_segcounts, no_pred_tree);

  // Key frames cannot use temporal prediction
  if ((frame_is_intra_only(cm)) == 0) {
    // Work out probability tree for coding those segments not
    // predicted using the temporal method and the cost.
    calc_segtree_probs(t_unpred_seg_counts, t_pred_tree);
    t_pred_cost = cost_segmap(t_unpred_seg_counts, t_pred_tree);

    // Add in the cost of the signaling for each prediction context.
    for (i = 0; i < PREDICTION_PROBS; i++) {
      int count0 = temporal_predictor_count[i][0];
      int count1 = temporal_predictor_count[i][1];

      t_nopred_prob[i] = get_binary_prob((uint)count0, (uint)count1);

      // Add in the predictor signaling cost
      t_pred_cost += count0 * (vp9_prob_cost[t_nopred_prob[i]]) +
                     count1 * (vp9_prob_cost[256 - (t_nopred_prob[i])]);
    }
  }

  // Now choose which coding method to use.
  if (t_pred_cost < no_pred_cost) {
    seg->temporal_update = 1;
    memcpy(seg->tree_probs, t_pred_tree, (7 * sizeof(vpx_prob)));
    memcpy(seg->pred_probs, t_nopred_prob, (3 * sizeof(vpx_prob)));
  } else {
    seg->temporal_update = 0;
    memcpy(seg->tree_probs, no_pred_tree, (7 * sizeof(vpx_prob)));
  }
}

    internal static void vp9_reset_segment_features(segmentation* seg)
    {
  // Set up default state for MB feature flags
  seg->enabled = 0;
  seg->update_map = 0;
  seg->update_data = 0;
  memset(seg->tree_probs, 255, (7 * sizeof(vpx_prob)));
  vp9_clearall_segfeatures(seg);
}
}
