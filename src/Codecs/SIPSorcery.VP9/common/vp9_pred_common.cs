//-----------------------------------------------------------------------------
// Filename: vp9_pred_common.cs
//
// Description: Port of:
//  - vp9/common/vp9_pred_common.h
//  - vp9/common/vp9_pred_common.c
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

internal static unsafe partial class vp9_pred_common
{
    // ---- vp9_pred_common.h ----

    internal static int get_segment_id(VP9_COMMON* cm, uint8_t* segment_ids, BLOCK_SIZE bsize, int mi_row, int mi_col)
    {
  int mi_offset = mi_row * cm->mi_cols + mi_col;
  int bw = num_8x8_blocks_wide_lookup[bsize];
  int bh = num_8x8_blocks_high_lookup[bsize];
  int xmis = VPXMIN(cm->mi_cols - mi_col, bw);
  int ymis = VPXMIN(cm->mi_rows - mi_row, bh);
  int x; int y; int segment_id = MAX_SEGMENTS;

  for (y = 0; y < ymis; ++y)
    for (x = 0; x < xmis; ++x)
      segment_id =
          VPXMIN(segment_id, segment_ids[mi_offset + y * cm->mi_cols + x]);

  Debug.Assert(segment_id >= 0 && segment_id < MAX_SEGMENTS);
  return segment_id;
}

    internal static int vp9_get_pred_context_seg_id(MACROBLOCKD* xd)
    {
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  int above_sip = (above_mi != null) ? above_mi->seg_id_predicted : 0;
  int left_sip = (left_mi != null) ? left_mi->seg_id_predicted : 0;

  return above_sip + left_sip;
}

    internal static vpx_prob vp9_get_pred_prob_seg_id(segmentation* seg, MACROBLOCKD* xd)
    {
  return seg->pred_probs[vp9_get_pred_context_seg_id(xd)];
}

    internal static int vp9_get_skip_context(MACROBLOCKD* xd)
    {
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  int above_skip = (above_mi != null) ? above_mi->skip : 0;
  int left_skip = (left_mi != null) ? left_mi->skip : 0;
  return above_skip + left_skip;
}

    internal static vpx_prob vp9_get_skip_prob(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  return cm->fc->skip_probs[vp9_get_skip_context(xd)];
}

    // Returns a context number for the given MB prediction signal
    internal static int get_pred_context_switchable_interp(MACROBLOCKD* xd)
    {
  // Note:
  // The mode info data structure has a one element border above and to the
  // left of the entries corresponding to real macroblocks.
  // The prediction flags in these dummy entries are initialized to 0.
  MODE_INFO* left_mi = xd->left_mi;
  int left_type = (left_mi != null) ? left_mi->interp_filter : SWITCHABLE_FILTERS;
  MODE_INFO* above_mi = xd->above_mi;
  int above_type = (above_mi != null) ? above_mi->interp_filter : SWITCHABLE_FILTERS;

  if (left_type == above_type)
    return left_type;
  else if (left_type == SWITCHABLE_FILTERS)
    return above_type;
  else if (above_type == SWITCHABLE_FILTERS)
    return left_type;
  else
    return SWITCHABLE_FILTERS;
}

    // The mode info data structure has a one element border above and to the
    // left of the entries corresponding to real macroblocks.
    // The prediction flags in these dummy entries are initialized to 0.
    // 0 - inter/inter, inter/--, --/inter, --/--
    // 1 - intra/inter, inter/intra
    // 2 - intra/--, --/intra
    // 3 - intra/intra
    internal static int get_intra_inter_context(MACROBLOCKD* xd)
    {
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  int has_above = ((!(above_mi == null)) ? 1 : 0);
  int has_left = ((!(left_mi == null)) ? 1 : 0);

  if ((has_above != 0) && (has_left != 0)) {  // both edges available
    int above_intra = (((is_inter_block(above_mi)) == 0) ? 1 : 0);
    int left_intra = (((is_inter_block(left_mi)) == 0) ? 1 : 0);
    return (left_intra != 0) && (above_intra != 0) ? 3 : (((left_intra != 0) || (above_intra != 0)) ? 1 : 0);
  } else if ((has_above != 0) || (has_left != 0)) {  // one edge available
    return 2 * (((is_inter_block((has_above != 0) ? above_mi : left_mi)) == 0) ? 1 : 0);
  }
  return 0;
}

    internal static vpx_prob vp9_get_intra_inter_prob(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  return cm->fc->intra_inter_prob[get_intra_inter_context(xd)];
}

    internal static vpx_prob vp9_get_reference_mode_prob(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  return cm->fc->comp_inter_prob[vp9_get_reference_mode_context(cm, xd)];
}

    internal static vpx_prob vp9_get_pred_prob_comp_ref_p(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  int pred_context = vp9_get_pred_context_comp_ref_p(cm, xd);
  return cm->fc->comp_ref_prob[pred_context];
}

    internal static vpx_prob vp9_get_pred_prob_single_ref_p1(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  return cm->fc->single_ref_prob[vp9_get_pred_context_single_ref_p1(xd)][0];
}

    internal static vpx_prob vp9_get_pred_prob_single_ref_p2(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  return cm->fc->single_ref_prob[vp9_get_pred_context_single_ref_p2(xd)][1];
}

    // Returns a context number for the given MB prediction signal
    // The mode info data structure has a one element border above and to the
    // left of the entries corresponding to real blocks.
    // The prediction flags in these dummy entries are initialized to 0.
    internal static int get_tx_size_context(MACROBLOCKD* xd)
    {
  int max_tx_size = max_txsize_lookup[xd->mi[0]->sb_type];
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  int has_above = ((!(above_mi == null)) ? 1 : 0);
  int has_left = ((!(left_mi == null)) ? 1 : 0);
  int above_ctx = ((has_above != 0) && ((above_mi->skip) == 0)) ? (int)above_mi->tx_size : max_tx_size;
  int left_ctx = ((has_left != 0) && ((left_mi->skip) == 0)) ? (int)left_mi->tx_size : max_tx_size;
  if (has_left == 0) left_ctx = above_ctx;

  if (has_above == 0) above_ctx = left_ctx;

  return (((above_ctx + left_ctx) > max_tx_size) ? 1 : 0);
}

    internal static vpx_prob* get_tx_probs(TX_SIZE max_tx_size, int ctx, tx_probs* tx_probs)
    {
  switch (max_tx_size) {
    case TX_8X8: return (byte*)addr(ref tx_probs->p8x8[ctx]);
    case TX_16X16: return (byte*)addr(ref tx_probs->p16x16[ctx]);
    case TX_32X32: return (byte*)addr(ref tx_probs->p32x32[ctx]);
    default: Debug.Assert(false, "Invalid max_tx_size."); return null;
  }
}

    internal static uint* get_tx_counts(TX_SIZE max_tx_size, int ctx, tx_counts* tx_counts)
    {
  switch (max_tx_size) {
    case TX_8X8: return (uint*)addr(ref tx_counts->p8x8[ctx]);
    case TX_16X16: return (uint*)addr(ref tx_counts->p16x16[ctx]);
    case TX_32X32: return (uint*)addr(ref tx_counts->p32x32[ctx]);
    default: Debug.Assert(false, "Invalid max_tx_size."); return null;
  }
}

    // ---- vp9_pred_common.c ----

    internal static int vp9_compound_reference_allowed(VP9_COMMON* cm)
    {
  int i;
  for (i = 1; i < REFS_PER_FRAME; ++i)
    if (cm->ref_frame_sign_bias[i + 1] != cm->ref_frame_sign_bias[1]) return 1;

  return 0;
}

    internal static void vp9_setup_compound_reference_mode(VP9_COMMON* cm)
    {
  if (cm->ref_frame_sign_bias[LAST_FRAME] ==
      cm->ref_frame_sign_bias[GOLDEN_FRAME]) {
    cm->comp_fixed_ref = ALTREF_FRAME;
    cm->comp_var_ref[0] = LAST_FRAME;
    cm->comp_var_ref[1] = GOLDEN_FRAME;
  } else if (cm->ref_frame_sign_bias[LAST_FRAME] ==
             cm->ref_frame_sign_bias[ALTREF_FRAME]) {
    cm->comp_fixed_ref = GOLDEN_FRAME;
    cm->comp_var_ref[0] = LAST_FRAME;
    cm->comp_var_ref[1] = ALTREF_FRAME;
  } else {
    cm->comp_fixed_ref = LAST_FRAME;
    cm->comp_var_ref[0] = GOLDEN_FRAME;
    cm->comp_var_ref[1] = ALTREF_FRAME;
  }
}

    internal static int vp9_get_reference_mode_context(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  int ctx;
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  int has_above = ((!(above_mi == null)) ? 1 : 0);
  int has_left = ((!(left_mi == null)) ? 1 : 0);
  // Note:
  // The mode info data structure has a one element border above and to the
  // left of the entries corresponding to real macroblocks.
  // The prediction flags in these dummy entries are initialized to 0.
  if ((has_above != 0) && (has_left != 0)) {  // both edges available
    if (((has_second_ref(above_mi)) == 0) && ((has_second_ref(left_mi)) == 0))
      // neither edge uses comp pred (0/1)
      ctx = (((above_mi->ref_frame[0] == cm->comp_fixed_ref) ^
            (left_mi->ref_frame[0] == cm->comp_fixed_ref)) ? 1 : 0);
    else if ((has_second_ref(above_mi)) == 0)
      // one of two edges uses comp pred (2/3)
      ctx = 2 + ((above_mi->ref_frame[0] == cm->comp_fixed_ref ||
                 ((is_inter_block(above_mi)) == 0)) ? 1 : 0);
    else if ((has_second_ref(left_mi)) == 0)
      // one of two edges uses comp pred (2/3)
      ctx = 2 + ((left_mi->ref_frame[0] == cm->comp_fixed_ref ||
                 ((is_inter_block(left_mi)) == 0)) ? 1 : 0);
    else  // both edges use comp pred (4)
      ctx = 4;
  } else if ((has_above != 0) || (has_left != 0)) {  // one edge available
    MODE_INFO* edge_mi = (has_above != 0) ? above_mi : left_mi;

    if ((has_second_ref(edge_mi)) == 0)
      // edge does not use comp pred (0/1)
      ctx = ((edge_mi->ref_frame[0] == cm->comp_fixed_ref) ? 1 : 0);
    else
      // edge uses comp pred (3)
      ctx = 3;
  } else {  // no edges available (1)
    ctx = 1;
  }
  Debug.Assert(ctx >= 0 && ctx < COMP_INTER_CONTEXTS);
  return ctx;
}

    // Returns a context number for the given MB prediction signal
    internal static int vp9_get_pred_context_comp_ref_p(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  int pred_context;
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  int above_in_image = ((!(above_mi == null)) ? 1 : 0);
  int left_in_image = ((!(left_mi == null)) ? 1 : 0);

  // Note:
  // The mode info data structure has a one element border above and to the
  // left of the entries corresponding to real macroblocks.
  // The prediction flags in these dummy entries are initialized to 0.
  int fix_ref_idx = cm->ref_frame_sign_bias[cm->comp_fixed_ref];
  int var_ref_idx = ((fix_ref_idx == 0) ? 1 : 0);

  if ((above_in_image != 0) && (left_in_image != 0)) {  // both edges available
    int above_intra = (((is_inter_block(above_mi)) == 0) ? 1 : 0);
    int left_intra = (((is_inter_block(left_mi)) == 0) ? 1 : 0);

    if ((above_intra != 0) && (left_intra != 0)) {  // intra/intra (2)
      pred_context = 2;
    } else if ((above_intra != 0) || (left_intra != 0)) {  // intra/inter
      MODE_INFO* edge_mi = (above_intra != 0) ? left_mi : above_mi;

      if ((has_second_ref(edge_mi)) == 0)  // single pred (1/3)
        pred_context = 1 + 2 * ((edge_mi->ref_frame[0] != cm->comp_var_ref[1]) ? 1 : 0);
      else  // comp pred (1/3)
        pred_context =
            1 + 2 * ((edge_mi->ref_frame[var_ref_idx] != cm->comp_var_ref[1]) ? 1 : 0);
    } else {  // inter/inter
      int l_sg = (((has_second_ref(left_mi)) == 0) ? 1 : 0);
      int a_sg = (((has_second_ref(above_mi)) == 0) ? 1 : 0);
      MV_REFERENCE_FRAME vrfa = (a_sg != 0) ? above_mi->ref_frame[0] : above_mi->ref_frame[var_ref_idx];
      MV_REFERENCE_FRAME vrfl = (l_sg != 0) ? left_mi->ref_frame[0] : left_mi->ref_frame[var_ref_idx];

      if (vrfa == vrfl && cm->comp_var_ref[1] == vrfa) {
        pred_context = 0;
      } else if ((l_sg != 0) && (a_sg != 0)) {  // single/single
        if ((vrfa == cm->comp_fixed_ref && vrfl == cm->comp_var_ref[0]) ||
            (vrfl == cm->comp_fixed_ref && vrfa == cm->comp_var_ref[0]))
          pred_context = 4;
        else if (vrfa == vrfl)
          pred_context = 3;
        else
          pred_context = 1;
      } else if ((l_sg != 0) || (a_sg != 0)) {  // single/comp
        MV_REFERENCE_FRAME vrfc = (l_sg != 0) ? vrfa : vrfl;
        MV_REFERENCE_FRAME rfs = (a_sg != 0) ? vrfa : vrfl;
        if (vrfc == cm->comp_var_ref[1] && rfs != cm->comp_var_ref[1])
          pred_context = 1;
        else if (rfs == cm->comp_var_ref[1] && vrfc != cm->comp_var_ref[1])
          pred_context = 2;
        else
          pred_context = 4;
      } else if (vrfa == vrfl) {  // comp/comp
        pred_context = 4;
      } else {
        pred_context = 2;
      }
    }
  } else if ((above_in_image != 0) || (left_in_image != 0)) {  // one edge available
    MODE_INFO* edge_mi = (above_in_image != 0) ? above_mi : left_mi;

    if ((is_inter_block(edge_mi)) == 0) {
      pred_context = 2;
    } else {
      if ((has_second_ref(edge_mi)) != 0)
        pred_context =
            4 * ((edge_mi->ref_frame[var_ref_idx] != cm->comp_var_ref[1]) ? 1 : 0);
      else
        pred_context = 3 * ((edge_mi->ref_frame[0] != cm->comp_var_ref[1]) ? 1 : 0);
    }
  } else {  // no edges available (2)
    pred_context = 2;
  }
  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);

  return pred_context;
}

    internal static int vp9_get_pred_context_single_ref_p1(MACROBLOCKD* xd)
    {
  int pred_context;
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  int has_above = ((!(above_mi == null)) ? 1 : 0);
  int has_left = ((!(left_mi == null)) ? 1 : 0);
  // Note:
  // The mode info data structure has a one element border above and to the
  // left of the entries corresponding to real macroblocks.
  // The prediction flags in these dummy entries are initialized to 0.
  if ((has_above != 0) && (has_left != 0)) {  // both edges available
    int above_intra = (((is_inter_block(above_mi)) == 0) ? 1 : 0);
    int left_intra = (((is_inter_block(left_mi)) == 0) ? 1 : 0);

    if ((above_intra != 0) && (left_intra != 0)) {  // intra/intra
      pred_context = 2;
    } else if ((above_intra != 0) || (left_intra != 0)) {  // intra/inter or inter/intra
      MODE_INFO* edge_mi = (above_intra != 0) ? left_mi : above_mi;
      if ((has_second_ref(edge_mi)) == 0)
        pred_context = 4 * ((edge_mi->ref_frame[0] == LAST_FRAME) ? 1 : 0);
      else
        pred_context = 1 + ((edge_mi->ref_frame[0] == LAST_FRAME ||
                            edge_mi->ref_frame[1] == LAST_FRAME) ? 1 : 0);
    } else {  // inter/inter
      int above_has_second = has_second_ref(above_mi);
      int left_has_second = has_second_ref(left_mi);
      MV_REFERENCE_FRAME above0 = above_mi->ref_frame[0];
      MV_REFERENCE_FRAME above1 = above_mi->ref_frame[1];
      MV_REFERENCE_FRAME left0 = left_mi->ref_frame[0];
      MV_REFERENCE_FRAME left1 = left_mi->ref_frame[1];

      if ((above_has_second != 0) && (left_has_second != 0)) {
        pred_context = 1 + ((above0 == LAST_FRAME || above1 == LAST_FRAME ||
                            left0 == LAST_FRAME || left1 == LAST_FRAME) ? 1 : 0);
      } else if ((above_has_second != 0) || (left_has_second != 0)) {
        MV_REFERENCE_FRAME rfs = (above_has_second == 0) ? above0 : left0;
        MV_REFERENCE_FRAME crf1 = (above_has_second != 0) ? above0 : left0;
        MV_REFERENCE_FRAME crf2 = (above_has_second != 0) ? above1 : left1;

        if (rfs == LAST_FRAME)
          pred_context = 3 + ((crf1 == LAST_FRAME || crf2 == LAST_FRAME) ? 1 : 0);
        else
          pred_context = ((crf1 == LAST_FRAME || crf2 == LAST_FRAME) ? 1 : 0);
      } else {
        pred_context = 2 * ((above0 == LAST_FRAME) ? 1 : 0) + 2 * ((left0 == LAST_FRAME) ? 1 : 0);
      }
    }
  } else if ((has_above != 0) || (has_left != 0)) {  // one edge available
    MODE_INFO* edge_mi = (has_above != 0) ? above_mi : left_mi;
    if ((is_inter_block(edge_mi)) == 0) {  // intra
      pred_context = 2;
    } else {  // inter
      if ((has_second_ref(edge_mi)) == 0)
        pred_context = 4 * ((edge_mi->ref_frame[0] == LAST_FRAME) ? 1 : 0);
      else
        pred_context = 1 + ((edge_mi->ref_frame[0] == LAST_FRAME ||
                            edge_mi->ref_frame[1] == LAST_FRAME) ? 1 : 0);
    }
  } else {  // no edges available
    pred_context = 2;
  }

  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);
  return pred_context;
}

    internal static int vp9_get_pred_context_single_ref_p2(MACROBLOCKD* xd)
    {
  int pred_context;
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  int has_above = ((!(above_mi == null)) ? 1 : 0);
  int has_left = ((!(left_mi == null)) ? 1 : 0);

  // Note:
  // The mode info data structure has a one element border above and to the
  // left of the entries corresponding to real macroblocks.
  // The prediction flags in these dummy entries are initialized to 0.
  if ((has_above != 0) && (has_left != 0)) {  // both edges available
    int above_intra = (((is_inter_block(above_mi)) == 0) ? 1 : 0);
    int left_intra = (((is_inter_block(left_mi)) == 0) ? 1 : 0);

    if ((above_intra != 0) && (left_intra != 0)) {  // intra/intra
      pred_context = 2;
    } else if ((above_intra != 0) || (left_intra != 0)) {  // intra/inter or inter/intra
      MODE_INFO* edge_mi = (above_intra != 0) ? left_mi : above_mi;
      if ((has_second_ref(edge_mi)) == 0) {
        if (edge_mi->ref_frame[0] == LAST_FRAME)
          pred_context = 3;
        else
          pred_context = 4 * ((edge_mi->ref_frame[0] == GOLDEN_FRAME) ? 1 : 0);
      } else {
        pred_context = 1 + 2 * ((edge_mi->ref_frame[0] == GOLDEN_FRAME ||
                                edge_mi->ref_frame[1] == GOLDEN_FRAME) ? 1 : 0);
      }
    } else {  // inter/inter
      int above_has_second = has_second_ref(above_mi);
      int left_has_second = has_second_ref(left_mi);
      MV_REFERENCE_FRAME above0 = above_mi->ref_frame[0];
      MV_REFERENCE_FRAME above1 = above_mi->ref_frame[1];
      MV_REFERENCE_FRAME left0 = left_mi->ref_frame[0];
      MV_REFERENCE_FRAME left1 = left_mi->ref_frame[1];

      if ((above_has_second != 0) && (left_has_second != 0)) {
        if (above0 == left0 && above1 == left1)
          pred_context =
              3 * ((above0 == GOLDEN_FRAME || above1 == GOLDEN_FRAME ||
                   left0 == GOLDEN_FRAME || left1 == GOLDEN_FRAME) ? 1 : 0);
        else
          pred_context = 2;
      } else if ((above_has_second != 0) || (left_has_second != 0)) {
        MV_REFERENCE_FRAME rfs = (above_has_second == 0) ? above0 : left0;
        MV_REFERENCE_FRAME crf1 = (above_has_second != 0) ? above0 : left0;
        MV_REFERENCE_FRAME crf2 = (above_has_second != 0) ? above1 : left1;

        if (rfs == GOLDEN_FRAME)
          pred_context = 3 + ((crf1 == GOLDEN_FRAME || crf2 == GOLDEN_FRAME) ? 1 : 0);
        else if (rfs == ALTREF_FRAME)
          pred_context = ((crf1 == GOLDEN_FRAME || crf2 == GOLDEN_FRAME) ? 1 : 0);
        else
          pred_context = 1 + 2 * ((crf1 == GOLDEN_FRAME || crf2 == GOLDEN_FRAME) ? 1 : 0);
      } else {
        if (above0 == LAST_FRAME && left0 == LAST_FRAME) {
          pred_context = 3;
        } else if (above0 == LAST_FRAME || left0 == LAST_FRAME) {
          MV_REFERENCE_FRAME edge0 = (above0 == LAST_FRAME) ? left0 : above0;
          pred_context = 4 * ((edge0 == GOLDEN_FRAME) ? 1 : 0);
        } else {
          pred_context =
              2 * ((above0 == GOLDEN_FRAME) ? 1 : 0) + 2 * ((left0 == GOLDEN_FRAME) ? 1 : 0);
        }
      }
    }
  } else if ((has_above != 0) || (has_left != 0)) {  // one edge available
    MODE_INFO* edge_mi = (has_above != 0) ? above_mi : left_mi;

    if (((is_inter_block(edge_mi)) == 0) ||
        (edge_mi->ref_frame[0] == LAST_FRAME && ((has_second_ref(edge_mi)) == 0)))
      pred_context = 2;
    else if ((has_second_ref(edge_mi)) == 0)
      pred_context = 4 * ((edge_mi->ref_frame[0] == GOLDEN_FRAME) ? 1 : 0);
    else
      pred_context = 3 * ((edge_mi->ref_frame[0] == GOLDEN_FRAME ||
                          edge_mi->ref_frame[1] == GOLDEN_FRAME) ? 1 : 0);
  } else {  // no edges available (2)
    pred_context = 2;
  }
  Debug.Assert(pred_context >= 0 && pred_context < REF_CONTEXTS);
  return pred_context;
}
}
