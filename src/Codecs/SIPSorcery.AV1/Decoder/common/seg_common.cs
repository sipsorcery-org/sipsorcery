//-----------------------------------------------------------------------------
// Filename: seg_common.cs
//
// Description: Port of:
//  - av1/common/seg_common.h
//  - av1/common/seg_common.c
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

internal static unsafe partial class seg_common
{
    // ---- seg_common.h ----

    internal const int MAX_SEGMENTS = 8;
    internal const int SEG_TREE_PROBS = (MAX_SEGMENTS - 1);

    internal const int SEG_TEMPORAL_PRED_CTXS = 3;
    internal const int SPATIAL_PREDICTION_PROBS = 3;

    // enum (anonymous)
    internal const int SEG_LVL_ALT_Q = 0;
    internal const int SEG_LVL_ALT_LF_Y_V = 1;
    internal const int SEG_LVL_ALT_LF_Y_H = 2;
    internal const int SEG_LVL_ALT_LF_U = 3;
    internal const int SEG_LVL_ALT_LF_V = 4;
    internal const int SEG_LVL_REF_FRAME = 5;
    internal const int SEG_LVL_SKIP = 6;
    internal const int SEG_LVL_GLOBALMV = 7;
    internal const int SEG_LVL_MAX = 8;



    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int segfeature_active(segmentation* seg, uint8_t segment_id, SEG_LVL_FEATURES feature_id)
    {
  return ((((seg->enabled) != 0) && ((seg->feature_mask[segment_id] & (1 << feature_id)) != 0)) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void segfeatures_copy(segmentation* dst, segmentation* src)
    {
  int i; int j;
  for (i = 0; i < MAX_SEGMENTS; i++) {
    dst->feature_mask[i] = src->feature_mask[i];
    for (j = 0; j < SEG_LVL_MAX; j++) {
      dst->feature_data[i][j] = src->feature_data[i][j];
    }
  }
  dst->segid_preskip = src->segid_preskip;
  dst->last_active_segid = src->last_active_segid;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_segdata(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id)
    {
  return seg->feature_data[segment_id][feature_id];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_segment_id(uint8_t* segment_ids, int mi_offset, int x_mis, int y_mis, int mi_stride, uint8_t segment_id)
    {
  segment_ids += mi_offset;
  for (int y = 0; y < y_mis; ++y) {
    memset(&segment_ids[y * mi_stride], segment_id,
           x_mis * sizeof(uint8_t));
  }
}

    // ---- seg_common.c ----

    private static readonly int* seg_feature_data_signed = Tab.I32(
        1, 1, 1, 1, 1, 0, 0, 0);

    private static readonly int* seg_feature_data_max = Tab.I32(
        MAXQ, MAX_LOOP_FILTER, MAX_LOOP_FILTER, MAX_LOOP_FILTER, MAX_LOOP_FILTER, 7, 0, 0);

    // These functions provide access to new segment level features.
    // Eventually these function may be "optimized out" but for the moment,
    // the coding mechanism is still subject to change so these provide a
    // convenient single point of change.

    internal static void av1_clearall_segfeatures(segmentation* seg)
    {
  memset(&seg->feature_data, 0, (64 * sizeof(int16_t)));
  memset(seg->feature_mask, 0, (8 * sizeof(uint)));
}

    internal static void av1_calculate_segdata(segmentation* seg)
    {
  seg->segid_preskip = 0;
  seg->last_active_segid = 0;
  for (int i = 0; i < MAX_SEGMENTS; i++) {
    for (int j = 0; j < SEG_LVL_MAX; j++) {
      if ((seg->feature_mask[i] & (1 << j)) != 0) {
        seg->segid_preskip |= unchecked((byte)((j >= SEG_LVL_REF_FRAME) ? 1 : 0));
        seg->last_active_segid = i;
      }
    }
  }
}

    internal static void av1_enable_segfeature(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id)
    {
  seg->feature_mask[segment_id] |= unchecked((uint)(1 << feature_id));
}

    internal static int av1_seg_feature_data_max(SEG_LVL_FEATURES feature_id)
    {
  return seg_feature_data_max[feature_id];
}

    internal static int av1_is_segfeature_signed(SEG_LVL_FEATURES feature_id)
    {
  return seg_feature_data_signed[feature_id];
}

    // The 'seg_data' given for each segment can be either deltas (from the default
    // value chosen for the frame) or absolute values.
    //
    // Valid range for abs values is (0-127 for MB_LVL_ALT_Q), (0-63 for
    // SEGMENT_ALT_LF)
    // Valid range for delta values are (+/-127 for MB_LVL_ALT_Q), (+/-63 for
    // SEGMENT_ALT_LF)
    //
    // abs_delta = SEGMENT_DELTADATA (deltas) abs_delta = SEGMENT_ABSDATA (use
    // the absolute values given).

    internal static void av1_set_segdata(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id, int seg_data)
    {
  if (seg_data < 0) {
    Debug.Assert(seg_feature_data_signed[feature_id] != 0);
    Debug.Assert(-seg_data <= seg_feature_data_max[feature_id]);
  } else {
    Debug.Assert(seg_data <= seg_feature_data_max[feature_id]);
  }

  seg->feature_data[segment_id][feature_id] = (short)seg_data;
}

    // TBD? Functions to read and write segment data with range / validity checking
}

internal unsafe struct segmentation
{
    public uint8_t enabled;
    public uint8_t update_map;
    public uint8_t update_data;
    public uint8_t temporal_update;
    public A8<A8<int16_t>> feature_data;
    public fixed uint feature_mask[MAX_SEGMENTS];
    public int last_active_segid;
    public uint8_t segid_preskip;
}

internal unsafe struct segmentation_probs
{
    public A3<A3<aom_cdf_prob>> pred_cdf;
    public A3<A9<aom_cdf_prob>> spatial_pred_seg_cdf;
}
