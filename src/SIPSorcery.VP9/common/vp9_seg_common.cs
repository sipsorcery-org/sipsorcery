//-----------------------------------------------------------------------------
// Filename: vp9_seg_common.cs
//
// Description: Port of:
//  - vp9/common/vp9_seg_common.h
//  - vp9/common/vp9_seg_common.c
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
 *  Copyright (c) 2012 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_seg_common
{
    // ---- vp9_seg_common.h ----

    internal const int SEGMENT_DELTADATA = 0;
    internal const int SEGMENT_ABSDATA = 1;

    internal const int MAX_SEGMENTS = 8;
    internal const int SEG_TREE_PROBS = (MAX_SEGMENTS - 1);

    internal const int PREDICTION_PROBS = 3;

    // Segment ID used to skip background encoding
    internal const int BACKGROUND_SEG_SKIP_ID = 3;
    // Number of frames that don't skip after a key frame
    internal const int FRAMES_NO_SKIPPING_AFTER_KEY = 20;

    // Segment level features.
    // enum SEG_LVL_FEATURES
    internal const int SEG_LVL_ALT_Q = 0;
    internal const int SEG_LVL_ALT_LF = 1;
    internal const int SEG_LVL_REF_FRAME = 2;
    internal const int SEG_LVL_SKIP = 3;
    internal const int SEG_LVL_MAX = 4;


    internal static int segfeature_active(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id)
    {
  return ((((seg->enabled) != 0) && ((seg->feature_mask[segment_id] & (1 << feature_id)) != 0)) ? 1 : 0);
}

    internal static int get_segdata(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id)
    {
  return seg->feature_data[segment_id][feature_id];
}

    // ---- vp9_seg_common.c ----

    private static readonly int* seg_feature_data_signed = Tab.I32(
        1, 1, 0, 0);

    private static readonly int* seg_feature_data_max = Tab.I32(
        MAXQ, MAX_LOOP_FILTER, 3, 0);

    // These functions provide access to new segment level features.
    // Eventually these function may be "optimized out" but for the moment,
    // the coding mechanism is still subject to change so these provide a
    // convenient single point of change.

    internal static void vp9_clearall_segfeatures(segmentation* seg)
    {
  vp9_zero(ref seg->feature_data);
  memset(seg->feature_mask, 0, (MAX_SEGMENTS) * sizeof(uint32_t));
  seg->aq_av_offset = 0;
}

    internal static void vp9_enable_segfeature(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id)
    {
  seg->feature_mask[segment_id] |= unchecked((uint)(1 << feature_id));
}

    internal static int vp9_seg_feature_data_max(SEG_LVL_FEATURES feature_id)
    {
  return seg_feature_data_max[feature_id];
}

    internal static int vp9_is_segfeature_signed(SEG_LVL_FEATURES feature_id)
    {
  return seg_feature_data_signed[feature_id];
}

    internal static void vp9_set_segdata(segmentation* seg, int segment_id, SEG_LVL_FEATURES feature_id, int seg_data)
    {
  Debug.Assert(seg_data <= seg_feature_data_max[feature_id]);
  if (seg_data < 0) {
    Debug.Assert(seg_feature_data_signed[feature_id] != 0);
    Debug.Assert(-seg_data <= seg_feature_data_max[feature_id]);
  }

  seg->feature_data[segment_id][feature_id] = (short)seg_data;
}

    internal static readonly vpx_tree_index* vp9_segment_tree = Tab.I8(
        2, 4, 6, 8, 10, 12, 0, -1, -2, -3, -4, -5, -6, -7);

    // TBD? Functions to read and write segment data with range / validity checking
}

internal unsafe struct segmentation
{
    public uint8_t enabled;
    public uint8_t update_map;
    public uint8_t update_data;
    public uint8_t abs_delta;
    public uint8_t temporal_update;
    public fixed vpx_prob tree_probs[SEG_TREE_PROBS];
    public fixed vpx_prob pred_probs[PREDICTION_PROBS];
    public A8<A4<int16_t>> feature_data;
    public fixed uint32_t feature_mask[MAX_SEGMENTS];
    public int aq_av_offset;
}
