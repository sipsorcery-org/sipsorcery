//-----------------------------------------------------------------------------
// Filename: prob.cs
//
// Description: Port of:
//  - vpx_dsp/prob.h
//  - vpx_dsp/prob.c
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

internal static unsafe partial class prob
{
    // ---- prob.h ----

    internal const int MAX_PROB = 255;

    internal const int vpx_prob_half = ((vpx_prob)128);

    internal const int MODE_MV_COUNT_SAT = 20;

    /* We build coding trees compactly in arrays.
       Each node of the tree is a pair of vpx_tree_indices.
       Array index often references a corresponding probability table.
       Index <= 0 means done encoding/decoding and value = -Index,
       Index > 0 means need another bit, specification at index.
       Nonnegative indices are always even;  processing begins at node 0. */

    internal static vpx_prob get_prob(uint num, uint den)
    {
  Debug.Assert(den != 0);
  {
    int p = (int)(((uint64_t)num * 256 + (den >> 1)) / den);
    // (p > 255) ? 255 : (p < 1) ? 1 : p;
    int clipped_prob = p | ((255 - p) >> 23) | ((p == 0) ? 1 : 0);
    return (vpx_prob)clipped_prob;
  }
}

    internal static vpx_prob get_binary_prob(uint n0, uint n1)
    {
  uint den = n0 + n1;
  if (den == 0) return (byte)128u;
  return get_prob(n0, den);
}

    /* This function assumes prob1 and prob2 are already within [1,255] range. */
    internal static vpx_prob weighted_prob(int prob1, int prob2, int factor)
    {
  return (byte)(ROUND_POWER_OF_TWO(prob1 * (256 - factor) + prob2 * factor, 8));
}

    internal static vpx_prob merge_probs(vpx_prob pre_prob, uint* ct, uint count_sat, uint max_update_factor)
    {
  vpx_prob prob = get_binary_prob(ct[0], ct[1]);
  uint count = VPXMIN(ct[0] + ct[1], count_sat);
  uint factor = max_update_factor * count / count_sat;
  return weighted_prob(pre_prob, prob, (int)factor);
}

    // MODE_MV_MAX_UPDATE_FACTOR (128) * count / MODE_MV_COUNT_SAT;
    internal static readonly int* count_to_update_factor = Tab.I32(
        0, 6, 12, 19, 25, 32, 38, 44, 51, 57, 64, 70, 76, 83, 89, 96,
        102, 108, 115, 121, 128);

    internal static vpx_prob mode_mv_merge_probs(vpx_prob pre_prob, uint* ct)
    {
  uint den = ct[0] + ct[1];
  if (den == 0) {
    return pre_prob;
  } else {
    uint count = VPXMIN(den, MODE_MV_COUNT_SAT);
    uint factor = (uint)count_to_update_factor[count];
    vpx_prob prob = get_prob(ct[0], den);
    return weighted_prob(pre_prob, prob, (int)factor);
  }
}

    // ---- prob.c ----

    internal static readonly uint8_t* vpx_norm = Tab.U8(
        0, 7, 6, 6, 5, 5, 5, 5, 4, 4, 4, 4, 4, 4, 4, 4,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    private static uint tree_merge_probs_impl(uint i, vpx_tree_index* tree, vpx_prob* pre_probs, uint* counts, vpx_prob* probs)
    {
  int l = tree[i];
  uint left_count = (l <= 0) ? counts[-l]
               : tree_merge_probs_impl((uint)l, tree, pre_probs, counts, probs);
  int r = tree[i + 1];
  uint right_count = (r <= 0) ? counts[-r]
               : tree_merge_probs_impl((uint)r, tree, pre_probs, counts, probs);
  uint* ct = stackalloc uint[2] { left_count, right_count };
  probs[i >> 1] = mode_mv_merge_probs(pre_probs[i >> 1], ct);
  return left_count + right_count;
}

    internal static void vpx_tree_merge_probs(vpx_tree_index* tree, vpx_prob* pre_probs, uint* counts, vpx_prob* probs)
    {
  tree_merge_probs_impl(0, tree, pre_probs, counts, probs);
}
}
