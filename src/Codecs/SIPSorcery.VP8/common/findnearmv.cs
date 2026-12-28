//-----------------------------------------------------------------------------
// Filename: findnearmv.cs
//
// Description: Port of:
//  - vp8/common/findnearmv.h
//  - vp8/common/findnearmv.c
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

internal static unsafe partial class findnearmv
{
    // ---- findnearmv.h ----

    internal static void mv_bias(int refmb_ref_frame_sign_bias, int refframe, int_mv* mvp, int* ref_frame_sign_bias)
    {
  if (refmb_ref_frame_sign_bias != ref_frame_sign_bias[refframe]) {
    mvp->as_mv.row *= -1;
    mvp->as_mv.col *= -1;
  }
}

    internal const int LEFT_TOP_MARGIN = (16 << 3);
    internal const int RIGHT_BOTTOM_MARGIN = (16 << 3);
    internal static void vp8_clamp_mv2(int_mv* mv, MACROBLOCKD* xd)
    {
  if (mv->as_mv.col < (xd->mb_to_left_edge - LEFT_TOP_MARGIN)) {
    mv->as_mv.col = (short)(xd->mb_to_left_edge - LEFT_TOP_MARGIN);
  } else if (mv->as_mv.col > xd->mb_to_right_edge + RIGHT_BOTTOM_MARGIN) {
    mv->as_mv.col = (short)(xd->mb_to_right_edge + RIGHT_BOTTOM_MARGIN);
  }

  if (mv->as_mv.row < (xd->mb_to_top_edge - LEFT_TOP_MARGIN)) {
    mv->as_mv.row = (short)(xd->mb_to_top_edge - LEFT_TOP_MARGIN);
  } else if (mv->as_mv.row > xd->mb_to_bottom_edge + RIGHT_BOTTOM_MARGIN) {
    mv->as_mv.row = (short)(xd->mb_to_bottom_edge + RIGHT_BOTTOM_MARGIN);
  }
}

    internal static void vp8_clamp_mv(int_mv* mv, int mb_to_left_edge, int mb_to_right_edge, int mb_to_top_edge, int mb_to_bottom_edge)
    {
  mv->as_mv.col =
      (short)((mv->as_mv.col < mb_to_left_edge) ? mb_to_left_edge : mv->as_mv.col);
  mv->as_mv.col =
      (short)((mv->as_mv.col > mb_to_right_edge) ? mb_to_right_edge : mv->as_mv.col);
  mv->as_mv.row =
      (short)((mv->as_mv.row < mb_to_top_edge) ? mb_to_top_edge : mv->as_mv.row);
  mv->as_mv.row =
      (short)((mv->as_mv.row > mb_to_bottom_edge) ? mb_to_bottom_edge : mv->as_mv.row);
}
    internal static uint vp8_check_mv_bounds(int_mv* mv, int mb_to_left_edge, int mb_to_right_edge, int mb_to_top_edge, int mb_to_bottom_edge)
    {
  uint need_to_clamp;
  need_to_clamp = ((uint)((mv->as_mv.col < mb_to_left_edge) ? 1 : 0));
  need_to_clamp |= unchecked((uint)((mv->as_mv.col > mb_to_right_edge) ? 1 : 0));
  need_to_clamp |= unchecked((uint)((mv->as_mv.row < mb_to_top_edge) ? 1 : 0));
  need_to_clamp |= unchecked((uint)((mv->as_mv.row > mb_to_bottom_edge) ? 1 : 0));
  return need_to_clamp;
}

    internal static uint32_t left_block_mv(MODE_INFO* cur_mb, int b)
    {
  if ((b & 3) == 0) {
    /* On L edge, get from MB to left of us */
    --cur_mb;

    if (cur_mb->mbmi.mode != SPLITMV) return cur_mb->mbmi.mv.as_int;
    b += 4;
  }

  return (((b_mode_info*)&(cur_mb->bmi)) + b - 1)->mv.as_int;
}

    internal static uint32_t above_block_mv(MODE_INFO* cur_mb, int b, int mi_stride)
    {
  if ((b >> 2) == 0) {
    /* On top edge, get from MB above us */
    cur_mb -= mi_stride;

    if (cur_mb->mbmi.mode != SPLITMV) return cur_mb->mbmi.mv.as_int;
    b += 16;
  }

  return (((b_mode_info*)&(cur_mb->bmi)) + (b - 4))->mv.as_int;
}
    internal static B_PREDICTION_MODE left_block_mode(MODE_INFO* cur_mb, int b)
    {
  if ((b & 3) == 0) {
    /* On L edge, get from MB to left of us */
    --cur_mb;
    switch (cur_mb->mbmi.mode) {
      case B_PRED: return (((b_mode_info*)&(cur_mb->bmi)) + b + 3)->as_mode;
      case DC_PRED: return B_DC_PRED;
      case V_PRED: return B_VE_PRED;
      case H_PRED: return B_HE_PRED;
      case TM_PRED: return B_TM_PRED;
      default: return B_DC_PRED;
    }
  }

  return (((b_mode_info*)&(cur_mb->bmi)) + b - 1)->as_mode;
}

    internal static B_PREDICTION_MODE above_block_mode(MODE_INFO* cur_mb, int b, int mi_stride)
    {
  if ((b >> 2) == 0) {
    /* On top edge, get from MB above us */
    cur_mb -= mi_stride;

    switch (cur_mb->mbmi.mode) {
      case B_PRED: return (((b_mode_info*)&(cur_mb->bmi)) + b + 12)->as_mode;
      case DC_PRED: return B_DC_PRED;
      case V_PRED: return B_VE_PRED;
      case H_PRED: return B_HE_PRED;
      case TM_PRED: return B_TM_PRED;
      default: return B_DC_PRED;
    }
  }

  return (((b_mode_info*)&(cur_mb->bmi)) + b - 4)->as_mode;
}

    // ---- findnearmv.c ----

    internal static readonly A16<byte>* vp8_mbsplit_offset = Tab.Make<A16<byte>, byte>(
        0, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 2, 8, 10, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);

    /* Predict motion vectors using those from already-decoded nearby blocks.
       Note that we only consider one 4x4 subblock from each candidate 16x16
       macroblock.   */
    internal static void vp8_find_near_mvs(MACROBLOCKD* xd, MODE_INFO* here, int_mv* nearest, int_mv* nearby, int_mv* best_mv, int* near_mv_ref_cnts, int refframe, int* ref_frame_sign_bias)
    {
  MODE_INFO* above = here - xd->mode_info_stride;
  MODE_INFO* left = here - 1;
  MODE_INFO* aboveleft = above - 1;
  int_mv* near_mvs = stackalloc int_mv[4];
  int_mv* mv = near_mvs;
  int* cntx = near_mv_ref_cnts;
  const int CNT_INTRA = 0, CNT_NEAREST = 1, CNT_NEAR = 2, CNT_SPLITMV = 3;

  /* Zero accumulators */
  mv[0].as_int = mv[1].as_int = mv[2].as_int = 0;
  near_mv_ref_cnts[0] = near_mv_ref_cnts[1] = near_mv_ref_cnts[2] =
      near_mv_ref_cnts[3] = 0;

  /* Process above */
  if (above->mbmi.ref_frame != INTRA_FRAME) {
    if ((above->mbmi.mv.as_int) != 0) {
      (++mv)->as_int = above->mbmi.mv.as_int;
      mv_bias(ref_frame_sign_bias[above->mbmi.ref_frame], refframe, mv,
              ref_frame_sign_bias);
      ++cntx;
    }

    *cntx += 2;
  }

  /* Process left */
  if (left->mbmi.ref_frame != INTRA_FRAME) {
    if ((left->mbmi.mv.as_int) != 0) {
      int_mv this_mv;

      this_mv.as_int = left->mbmi.mv.as_int;
      mv_bias(ref_frame_sign_bias[left->mbmi.ref_frame], refframe, &this_mv,
              ref_frame_sign_bias);

      if (this_mv.as_int != mv->as_int) {
        (++mv)->as_int = this_mv.as_int;
        ++cntx;
      }

      *cntx += 2;
    } else {
      near_mv_ref_cnts[CNT_INTRA] += 2;
    }
  }

  /* Process above left */
  if (aboveleft->mbmi.ref_frame != INTRA_FRAME) {
    if ((aboveleft->mbmi.mv.as_int) != 0) {
      int_mv this_mv;

      this_mv.as_int = aboveleft->mbmi.mv.as_int;
      mv_bias(ref_frame_sign_bias[aboveleft->mbmi.ref_frame], refframe,
              &this_mv, ref_frame_sign_bias);

      if (this_mv.as_int != mv->as_int) {
        (++mv)->as_int = this_mv.as_int;
        ++cntx;
      }

      *cntx += 1;
    } else {
      near_mv_ref_cnts[CNT_INTRA] += 1;
    }
  }

  /* If we have three distinct MV's ... */
  if (near_mv_ref_cnts[CNT_SPLITMV] != 0) {
    /* See if above-left MV can be merged with NEAREST */
    if (mv->as_int == near_mvs[CNT_NEAREST].as_int)
      near_mv_ref_cnts[CNT_NEAREST] += 1;
  }

  near_mv_ref_cnts[CNT_SPLITMV] =
      (((above->mbmi.mode == SPLITMV) ? 1 : 0) + ((left->mbmi.mode == SPLITMV) ? 1 : 0)) * 2 +
      ((aboveleft->mbmi.mode == SPLITMV) ? 1 : 0);

  /* Swap near and nearest if necessary */
  if (near_mv_ref_cnts[CNT_NEAR] > near_mv_ref_cnts[CNT_NEAREST]) {
    int tmp;
    tmp = near_mv_ref_cnts[CNT_NEAREST];
    near_mv_ref_cnts[CNT_NEAREST] = near_mv_ref_cnts[CNT_NEAR];
    near_mv_ref_cnts[CNT_NEAR] = tmp;
    tmp = (int)near_mvs[CNT_NEAREST].as_int;
    near_mvs[CNT_NEAREST].as_int = near_mvs[CNT_NEAR].as_int;
    near_mvs[CNT_NEAR].as_int = (uint32_t)tmp;
  }

  /* Use near_mvs[0] to store the "best" MV */
  if (near_mv_ref_cnts[CNT_NEAREST] >= near_mv_ref_cnts[CNT_INTRA]) {
    near_mvs[CNT_INTRA] = near_mvs[CNT_NEAREST];
  }

  /* Set up return values */
  best_mv->as_int = near_mvs[0].as_int;
  nearest->as_int = near_mvs[CNT_NEAREST].as_int;
  nearby->as_int = near_mvs[CNT_NEAR].as_int;
}

    private static void invert_and_clamp_mvs(int_mv* inv, int_mv* src, MACROBLOCKD* xd)
    {
  inv->as_mv.row = (short)(src->as_mv.row * -1);
  inv->as_mv.col = (short)(src->as_mv.col * -1);
  vp8_clamp_mv2(inv, xd);
  vp8_clamp_mv2(src, xd);
}

    internal static int vp8_find_near_mvs_bias(MACROBLOCKD* xd, MODE_INFO* here, A10<int_mv>* mode_mv_sb, int_mv* best_mv_sb, int* cnt, int refframe, int* ref_frame_sign_bias)
    {
  int sign_bias = ref_frame_sign_bias[refframe];

  vp8_find_near_mvs(xd, here, &mode_mv_sb[sign_bias][NEARESTMV],
                    &mode_mv_sb[sign_bias][NEARMV], &best_mv_sb[sign_bias], cnt,
                    refframe, ref_frame_sign_bias);

  invert_and_clamp_mvs(&mode_mv_sb[((sign_bias == 0) ? 1 : 0)][NEARESTMV],
                       &mode_mv_sb[sign_bias][NEARESTMV], xd);
  invert_and_clamp_mvs(&mode_mv_sb[((sign_bias == 0) ? 1 : 0)][NEARMV],
                       &mode_mv_sb[sign_bias][NEARMV], xd);
  invert_and_clamp_mvs(&best_mv_sb[((sign_bias == 0) ? 1 : 0)], &best_mv_sb[sign_bias], xd);

  return sign_bias;
}

    internal static vp8_prob* vp8_mv_ref_probs(vp8_prob* p, int* near_mv_ref_ct)
    {
  p[0] = (byte)(vp8_mode_contexts[near_mv_ref_ct[0]][0]);
  p[1] = (byte)(vp8_mode_contexts[near_mv_ref_ct[1]][1]);
  p[2] = (byte)(vp8_mode_contexts[near_mv_ref_ct[2]][2]);
  p[3] = (byte)(vp8_mode_contexts[near_mv_ref_ct[3]][3]);
  /* p[3] = vp8_mode_contexts[near_mv_ref_ct[1] + near_mv_ref_ct[2] +
                           near_mv_ref_ct[3]][3]; */
  return p;
}
}
