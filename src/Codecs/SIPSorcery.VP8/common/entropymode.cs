//-----------------------------------------------------------------------------
// Filename: entropymode.cs
//
// Description: Port of:
//  - vp8/common/entropymode.h
//  - vp8/common/entropymode.c
// libvpx commit d1186e5b1.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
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

namespace SIPSorcery.VP8;

internal static unsafe partial class entropymode
{
    // ---- entropymode.h ----

    // enum sumvfref_t
    internal const int SUBMVREF_NORMAL = 0;
    internal const int SUBMVREF_LEFT_ZED = 1;
    internal const int SUBMVREF_ABOVE_ZED = 2;
    internal const int SUBMVREF_LEFT_ABOVE_SAME = 3;
    internal const int SUBMVREF_LEFT_ABOVE_ZED = 4;

    internal const int VP8_NUMMBSPLITS = 4;

    /* # of subsets */

    internal const int SUBMVREF_COUNT = 5;

    /* Inter mode values do not start at zero */

    /* Key frame default mode probs */

    // ---- entropymode.c ----

    internal static int vp8_mv_cont(int_mv* l, int_mv* a)
    {
  int lez = ((l->as_int == 0) ? 1 : 0);
  int aez = ((a->as_int == 0) ? 1 : 0);
  int lea = ((l->as_int == a->as_int) ? 1 : 0);

  if ((lea != 0) && (lez != 0)) return SUBMVREF_LEFT_ABOVE_ZED;

  if (lea != 0) return SUBMVREF_LEFT_ABOVE_SAME;

  if (aez != 0) return SUBMVREF_ABOVE_ZED;

  if (lez != 0) return SUBMVREF_LEFT_ZED;

  return SUBMVREF_NORMAL;
}

    private static readonly vp8_prob* sub_mv_ref_prob = Tab.U8(
        180, 162, 25);

    internal static readonly A3<vp8_prob>* vp8_sub_mv_ref_prob2 = Tab.Make<A3<vp8_prob>, byte>(
        147, 136, 18, 106, 145, 1, 179, 121, 1, 223, 1, 34, 208, 1, 1);

    internal static readonly vp8_mbsplit* vp8_mbsplits = Tab.Make<vp8_mbsplit, int>(
        0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1,
        0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1,
        0, 0, 1, 1, 0, 0, 1, 1, 2, 2, 3, 3, 2, 2, 3, 3,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

    internal static readonly int* vp8_mbsplit_count = Tab.I32(
        2, 2, 4, 16);

    internal static readonly vp8_prob* vp8_mbsplit_probs = Tab.U8(
        110, 111, 150);

    /* Array indices are identical to previously-existing INTRAMODECONTEXTNODES. */

    internal static readonly vp8_tree_index* vp8_bmode_tree = Tab.I8(
        -B_DC_PRED, 2, -B_TM_PRED, 4, -B_VE_PRED, 6, 8, 12, -B_HE_PRED, 10, -B_RD_PRED, -B_VR_PRED, -B_LD_PRED, 14, -B_VL_PRED, 16,
        -B_HD_PRED, -B_HU_PRED);

    /* Again, these trees use the same probability indices as their
       explicitly-programmed predecessors. */

    internal static readonly vp8_tree_index* vp8_ymode_tree = Tab.I8(
        -DC_PRED, 2, 4, 6, -V_PRED, -H_PRED, -TM_PRED, -B_PRED);

    internal static readonly vp8_tree_index* vp8_kf_ymode_tree = Tab.I8(
        -B_PRED, 2, 4, 6, -DC_PRED, -V_PRED, -H_PRED, -TM_PRED);

    internal static readonly vp8_tree_index* vp8_uv_mode_tree = Tab.I8(
        -DC_PRED, 2, -V_PRED, 4, -H_PRED, -TM_PRED);

    internal static readonly vp8_tree_index* vp8_mbsplit_tree = Tab.I8(
        -3, 2, -2, 4, -0, -1);

    internal static readonly vp8_tree_index* vp8_mv_ref_tree = Tab.I8(
        -ZEROMV, 2, -NEARESTMV, 4, -NEARMV, 6, -NEWMV, -SPLITMV);

    internal static readonly vp8_tree_index* vp8_sub_mv_ref_tree = Tab.I8(
        -LEFT4X4, 2, -ABOVE4X4, 4, -ZERO4X4, -NEW4X4);

    internal static readonly vp8_tree_index* vp8_small_mvtree = Tab.I8(
        2, 8, 4, 6, -0, -1, -2, -3, 10, 12, -4, -5, -6, -7);

    internal static void vp8_init_mbmode_probs(VP8_COMMON* x)
    {
  memcpy(x->fc.ymode_prob, vp8_ymode_prob, (4 * sizeof(vp8_prob)));
  memcpy(x->fc.uv_mode_prob, vp8_uv_mode_prob, (3 * sizeof(vp8_prob)));
  memcpy(x->fc.sub_mv_ref_prob, sub_mv_ref_prob, (3 * sizeof(vp8_prob)));
}

    internal static void vp8_default_bmode_probs(vp8_prob* dest)
    {
  memcpy(dest, vp8_bmode_prob, (9 * sizeof(vp8_prob)));
}
}
