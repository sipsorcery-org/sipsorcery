//-----------------------------------------------------------------------------
// Filename: vp9_encodemv.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_encodemv.h
//  - vp9/encoder/vp9_encodemv.c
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

internal static unsafe partial class vp9_encodemv
{
    // ---- vp9_encodemv.h ----

    // ---- vp9_encodemv.c ----

    private static readonly vp9_token* mv_joint_encodings = Tab.Zeroed<vp9_token>(4);
    private static readonly vp9_token* mv_class_encodings = Tab.Zeroed<vp9_token>(11);
    private static readonly vp9_token* mv_fp_encodings = Tab.Zeroed<vp9_token>(4);

    internal static void vp9_entropy_mv_init()
    {
  vp9_tokens_from_tree(mv_joint_encodings, vp9_mv_joint_tree);
  vp9_tokens_from_tree(mv_class_encodings, vp9_mv_class_tree);
  vp9_tokens_from_tree(mv_fp_encodings, vp9_mv_fp_tree);
}

    private static void encode_mv_component(vpx_writer* w, int comp, nmv_component* mvcomp, int usehp)
    {
  int offset;
  int sign = ((comp < 0) ? 1 : 0);
  int mag = (sign != 0) ? -comp : comp;
  int mv_class = vp9_get_mv_class(mag - 1, &offset);
  int d = offset >> 3;         // int mv data
  int fr = (offset >> 1) & 3;  // fractional mv data
  int hp = offset & 1;         // high precision mv data

  Debug.Assert(comp != 0);

  // Sign
  vpx_write(w, sign, mvcomp->sign);

  // Class
  vp9_write_token(w, vp9_mv_class_tree, mvcomp->classes,
                  &mv_class_encodings[mv_class]);

  // Integer bits
  if (mv_class == MV_CLASS_0) {
    vpx_write(w, d, mvcomp->class0[0]);
  } else {
    int i;
    int n = mv_class + CLASS0_BITS - 1;  // number of bits
    for (i = 0; i < n; ++i) vpx_write(w, (d >> i) & 1, mvcomp->bits[i]);
  }

  // Fractional bits
  vp9_write_token(w, vp9_mv_fp_tree,
                  mv_class == MV_CLASS_0 ? (vpx_prob*)addr(ref mvcomp->class0_fp[d]) : mvcomp->fp,
                  &mv_fp_encodings[fr]);

  // High precision bit
  if (usehp != 0)
    vpx_write(w, hp, mv_class == MV_CLASS_0 ? mvcomp->class0_hp : mvcomp->hp);
}

    private static void build_nmv_component_cost_table(int* mvcost, nmv_component* mvcomp, int usehp)
    {
  int* sign_cost = stackalloc int[2]; int* class_cost = stackalloc int[MV_CLASSES]; int* class0_cost = stackalloc int[CLASS0_SIZE];
  A2<int>* bits_cost = stackalloc A2<int>[MV_OFFSET_BITS];
  A4<int>* class0_fp_cost = stackalloc A4<int>[CLASS0_SIZE]; int* fp_cost = stackalloc int[MV_FP_SIZE];
  int* class0_hp_cost = stackalloc int[2]; int* hp_cost = stackalloc int[2];
  int i;
  int c; int o;

  sign_cost[0] = (vp9_prob_cost[mvcomp->sign]);
  sign_cost[1] = (vp9_prob_cost[256 - (mvcomp->sign)]);
  vp9_cost_tokens(class_cost, mvcomp->classes, vp9_mv_class_tree);
  vp9_cost_tokens(class0_cost, mvcomp->class0, vp9_mv_class0_tree);
  for (i = 0; i < MV_OFFSET_BITS; ++i) {
    bits_cost[i][0] = (vp9_prob_cost[mvcomp->bits[i]]);
    bits_cost[i][1] = (vp9_prob_cost[256 - (mvcomp->bits[i])]);
  }

  for (i = 0; i < CLASS0_SIZE; ++i)
    vp9_cost_tokens((int*)&class0_fp_cost[i], (byte*)addr(ref mvcomp->class0_fp[i]), vp9_mv_fp_tree);
  vp9_cost_tokens(fp_cost, mvcomp->fp, vp9_mv_fp_tree);

  // Always build the hp costs to avoid an uninitialized warning from gcc
  class0_hp_cost[0] = (vp9_prob_cost[mvcomp->class0_hp]);
  class0_hp_cost[1] = (vp9_prob_cost[256 - (mvcomp->class0_hp)]);
  hp_cost[0] = (vp9_prob_cost[mvcomp->hp]);
  hp_cost[1] = (vp9_prob_cost[256 - (mvcomp->hp)]);

  mvcost[0] = 0;
  // MV_CLASS_0
  for (o = 0; o < (CLASS0_SIZE << 3); ++o) {
    int d; int e; int f;
    int cost = class_cost[MV_CLASS_0];
    int v = o + 1;
    d = (o >> 3);     /* int mv data */
    f = (o >> 1) & 3; /* fractional pel mv data */
    cost += class0_cost[d];
    cost += class0_fp_cost[d][f];
    if (usehp != 0) {
      e = (o & 1); /* high precision mv data */
      cost += class0_hp_cost[e];
    }
    mvcost[v] = cost + sign_cost[0];
    mvcost[-v] = cost + sign_cost[1];
  }
  for (c = MV_CLASS_1; c < MV_CLASSES; ++c) {
    int d;
    for (d = 0; d < (1 << c); ++d) {
      int f;
      int whole_cost = class_cost[c];
      int b = c + CLASS0_BITS - 1; /* number of bits */
      for (i = 0; i < b; ++i) whole_cost += bits_cost[i][((d >> i) & 1)];
      for (f = 0; f < 4; ++f) {
        int cost = whole_cost + fp_cost[f];
        int v = (CLASS0_SIZE << (c + 2)) + d * 8 + f * 2 /* + e */ + 1;
        if (usehp != 0) {
          mvcost[v] = cost + hp_cost[0] + sign_cost[0];
          mvcost[-v] = cost + hp_cost[0] + sign_cost[1];
          if (v + 1 > MV_MAX) break;
          mvcost[v + 1] = cost + hp_cost[1] + sign_cost[0];
          mvcost[-v - 1] = cost + hp_cost[1] + sign_cost[1];
        } else {
          mvcost[v] = cost + sign_cost[0];
          mvcost[-v] = cost + sign_cost[1];
          if (v + 1 > MV_MAX) break;
          mvcost[v + 1] = cost + sign_cost[0];
          mvcost[-v - 1] = cost + sign_cost[1];
        }
      }
    }
  }
}

    private static int update_mv(vpx_writer* w, uint* ct, vpx_prob* cur_p, vpx_prob upd_p)
    {
  vpx_prob new_p = (byte)(get_binary_prob(ct[0], ct[1]) | 1);
  int update = ((cost_branch256(ct, *cur_p) + (vp9_prob_cost[upd_p]) >
                     cost_branch256(ct, new_p) + (vp9_prob_cost[256 - (upd_p)]) +
                         (7 << VP9_PROB_COST_SHIFT)) ? 1 : 0);
  vpx_write(w, update, upd_p);
  if (update != 0) {
    *cur_p = new_p;
    vpx_write_literal(w, new_p >> 1, 7);
  }
  return update;
}

    private static void write_mv_update(vpx_tree_index* tree, vpx_prob* probs, uint* counts, int n, vpx_writer* w)
    {
  int i;
  A2<uint>* branch_ct = stackalloc A2<uint>[32];

  // Assuming max number of probabilities <= 32
  Debug.Assert(n <= 32);

  vp9_tree_probs_from_distribution(tree, branch_ct, counts);
  for (i = 0; i < n - 1; ++i)
    update_mv(w, (uint*)&branch_ct[i], &probs[i], MV_UPDATE_PROB);
}

    internal static void vp9_write_nmv_probs(VP9_COMMON* cm, int usehp, vpx_writer* w, nmv_context_counts* counts)
    {
  int i; int j;
  nmv_context* mvc = &cm->fc->nmvc;

  write_mv_update(vp9_mv_joint_tree, mvc->joints, counts->joints, MV_JOINTS, w);

  for (i = 0; i < 2; ++i) {
    nmv_component* comp = addr(ref mvc->comps[i]);
    nmv_component_counts* comp_counts = addr(ref counts->comps[i]);

    update_mv(w, comp_counts->sign, &comp->sign, MV_UPDATE_PROB);
    write_mv_update(vp9_mv_class_tree, comp->classes, comp_counts->classes,
                    MV_CLASSES, w);
    write_mv_update(vp9_mv_class0_tree, comp->class0, comp_counts->class0,
                    CLASS0_SIZE, w);
    for (j = 0; j < MV_OFFSET_BITS; ++j)
      update_mv(w, (uint*)addr(ref comp_counts->bits[j]), &comp->bits[j], MV_UPDATE_PROB);
  }

  for (i = 0; i < 2; ++i) {
    for (j = 0; j < CLASS0_SIZE; ++j)
      write_mv_update(vp9_mv_fp_tree, (byte*)addr(ref mvc->comps[i].class0_fp[j]),
                      (uint*)addr(ref counts->comps[i].class0_fp[j]), MV_FP_SIZE, w);

    write_mv_update(vp9_mv_fp_tree, addr(ref mvc->comps[i])->fp, addr(ref counts->comps[i])->fp,
                    MV_FP_SIZE, w);
  }

  if (usehp != 0) {
    for (i = 0; i < 2; ++i) {
      update_mv(w, addr(ref counts->comps[i])->class0_hp, addr(ref mvc->comps[i].class0_hp),
                MV_UPDATE_PROB);
      update_mv(w, addr(ref counts->comps[i])->hp, addr(ref mvc->comps[i].hp), MV_UPDATE_PROB);
    }
  }
}

    internal static void vp9_encode_mv(VP9_COMP* cpi, vpx_writer* w, MV* mv, MV* @ref, nmv_context* mvctx, int usehp, uint* max_mv_magnitude)
    {
  MV diff = new MV { row = (short)(mv->row-@ref->row), col = (short)(mv->col-@ref->col) };
  MV_JOINT_TYPE j = vp9_get_mv_joint(&diff);
  usehp = (((usehp != 0) && ((use_mv_hp(@ref)) != 0)) ? 1 : 0);

  vp9_write_token(w, vp9_mv_joint_tree, mvctx->joints, &mv_joint_encodings[j]);
  if ((mv_joint_vertical(j)) != 0)
    encode_mv_component(w, diff.row, addr(ref mvctx->comps[0]), usehp);

  if ((mv_joint_horizontal(j)) != 0)
    encode_mv_component(w, diff.col, addr(ref mvctx->comps[1]), usehp);

  // If auto_mv_step_size is enabled then keep track of the largest
  // motion vector component used.
  if ((cpi->sf.mv.auto_mv_step_size) != 0) {
    uint maxv = (uint)(VPXMAX(abs(mv->row), abs(mv->col)) >> 3);
    *max_mv_magnitude = VPXMAX(maxv, *max_mv_magnitude);
  }
}

    internal static void vp9_build_nmv_cost_table(int* mvjoint, int** mvcost, nmv_context* ctx, int usehp)
    {
  vp9_cost_tokens(mvjoint, ctx->joints, vp9_mv_joint_tree);
  build_nmv_component_cost_table(mvcost[0], addr(ref ctx->comps[0]), usehp);
  build_nmv_component_cost_table(mvcost[1], addr(ref ctx->comps[1]), usehp);
}

    private static void inc_mvs(MODE_INFO* mi, MB_MODE_INFO_EXT* mbmi_ext, int_mv* mvs, nmv_context_counts* counts)
    {
  int i;

  for (i = 0; i < 1 + has_second_ref(mi); ++i) {
    MV* @ref = addr(ref mbmi_ext->ref_mvs[mi->ref_frame[i]][0].as_mv);
    MV diff = new MV { row = (short)(mvs[i].as_mv.row-@ref->row), col = (short)(mvs[i].as_mv.col-@ref->col) };
    vp9_inc_mv(&diff, counts);
  }
}

    internal static void vp9_update_mv_count(ThreadData* td)
    {
  MACROBLOCKD* xd = &td->mb.e_mbd;
  MODE_INFO* mi = xd->mi[0];
  MB_MODE_INFO_EXT* mbmi_ext = td->mb.mbmi_ext;

  if (mi->sb_type < BLOCK_8X8) {
    int num_4x4_w = num_4x4_blocks_wide_lookup[mi->sb_type];
    int num_4x4_h = num_4x4_blocks_high_lookup[mi->sb_type];
    int idx; int idy;

    for (idy = 0; idy < 2; idy += num_4x4_h) {
      for (idx = 0; idx < 2; idx += num_4x4_w) {
        int i = idy * 2 + idx;
        if (mi->bmi[i].as_mode == NEWMV)
          inc_mvs(mi, mbmi_ext, (int_mv*)addr(ref mi->bmi[i].as_mv), &td->counts->mv);
      }
    }
  } else {
    if (mi->mode == NEWMV) inc_mvs(mi, mbmi_ext, (int_mv*)&(mi->mv), &td->counts->mv);
  }
}
}
