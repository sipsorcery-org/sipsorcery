//-----------------------------------------------------------------------------
// Filename: vp9_entropymv.cs
//
// Description: Port of:
//  - vp9/common/vp9_entropymv.h
//  - vp9/common/vp9_entropymv.c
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

internal static unsafe partial class vp9_entropymv
{
    // ---- vp9_entropymv.h ----

    internal static int use_mv_hp(MV* @ref)
    {
  int kMvRefThresh = 64;  // threshold for use of high-precision 1/8 mv
  return ((abs(@ref->row) < kMvRefThresh && abs(@ref->col) < kMvRefThresh) ? 1 : 0);
}

    internal const int MV_UPDATE_PROB = 252;

    /* Symbols for coding which components are zero jointly */
    internal const int MV_JOINTS = 4;
    // enum MV_JOINT_TYPE
    internal const int MV_JOINT_ZERO = 0;
    internal const int MV_JOINT_HNZVZ = 1;
    internal const int MV_JOINT_HZVNZ = 2;
    internal const int MV_JOINT_HNZVNZ = 3;

    internal static int mv_joint_vertical(MV_JOINT_TYPE type)
    {
  return ((type == MV_JOINT_HZVNZ || type == MV_JOINT_HNZVNZ) ? 1 : 0);
}

    internal static int mv_joint_horizontal(MV_JOINT_TYPE type)
    {
  return ((type == MV_JOINT_HNZVZ || type == MV_JOINT_HNZVNZ) ? 1 : 0);
}

    /* Symbols for coding magnitude class of nonzero components */
    internal const int MV_CLASSES = 11;
    // enum MV_CLASS_TYPE
    internal const int MV_CLASS_0 = 0;
    internal const int MV_CLASS_1 = 1;
    internal const int MV_CLASS_2 = 2;
    internal const int MV_CLASS_3 = 3;
    internal const int MV_CLASS_4 = 4;
    internal const int MV_CLASS_5 = 5;
    internal const int MV_CLASS_6 = 6;
    internal const int MV_CLASS_7 = 7;
    internal const int MV_CLASS_8 = 8;
    internal const int MV_CLASS_9 = 9;
    internal const int MV_CLASS_10 = 10;

    internal const int CLASS0_BITS = 1;
    internal const int CLASS0_SIZE = (1 << CLASS0_BITS);
    internal const int MV_OFFSET_BITS = (MV_CLASSES + CLASS0_BITS - 2);
    internal const int MV_FP_SIZE = 4;

    internal const int MV_MAX_BITS = (MV_CLASSES + CLASS0_BITS + 2);
    internal const int MV_MAX = ((1 << MV_MAX_BITS) - 1);
    internal const int MV_VALS = ((MV_MAX << 1) + 1);

    internal const int MV_IN_USE_BITS = 14;
    internal const int MV_UPP = ((1 << MV_IN_USE_BITS) - 1);
    internal const int MV_LOW = (-(1 << MV_IN_USE_BITS));



    internal static MV_JOINT_TYPE vp9_get_mv_joint(MV* mv)
    {
  if (mv->row == 0) {
    return mv->col == 0 ? MV_JOINT_ZERO : MV_JOINT_HNZVZ;
  } else {
    return mv->col == 0 ? MV_JOINT_HZVNZ : MV_JOINT_HNZVNZ;
  }
}



    // ---- vp9_entropymv.c ----

    internal static readonly vpx_tree_index* vp9_mv_joint_tree = Tab.I8(
        -MV_JOINT_ZERO, 2, -MV_JOINT_HNZVZ, 4, -MV_JOINT_HZVNZ, -MV_JOINT_HNZVNZ);

    internal static readonly vpx_tree_index* vp9_mv_class_tree = Tab.I8(
        -MV_CLASS_0, 2, -MV_CLASS_1, 4, 6, 8, -MV_CLASS_2, -MV_CLASS_3, 10, 12, -MV_CLASS_4, -MV_CLASS_5, -MV_CLASS_6, 14, 16, 18,
        -MV_CLASS_7, -MV_CLASS_8, -MV_CLASS_9, -MV_CLASS_10);

    internal static readonly vpx_tree_index* vp9_mv_class0_tree = Tab.I8(
        -0, -1);

    internal static readonly vpx_tree_index* vp9_mv_fp_tree = Tab.I8(
        -0, 2, -1, 4, -2, -3);

    // C: a nmv_context value; here a pointer to it (use *default_nmv_context for the value).
    private static readonly nmv_context* default_nmv_context = Tab.Make<nmv_context, byte>(
        32, 64, 96, 128, 224, 144, 192, 168, 192, 176, 192, 198, 198, 245, 216, 136,
        140, 148, 160, 176, 192, 224, 234, 234, 240, 128, 128, 64, 96, 112, 64, 64,
        96, 64, 160, 128, 128, 216, 128, 176, 160, 176, 176, 192, 198, 198, 208, 208,
        136, 140, 148, 160, 176, 192, 224, 234, 234, 240, 128, 128, 64, 96, 112, 64,
        64, 96, 64, 160, 128);

    private static readonly uint8_t* log_in_base_2 = Tab.U8(
        0, 0, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3, 3,
        4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4, 4,
        5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
        5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
        6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
        10);

    private static int mv_class_base(MV_CLASS_TYPE c)
    {
  return (c != 0) ? CLASS0_SIZE << (c + 2) : 0;
}

    internal static MV_CLASS_TYPE vp9_get_mv_class(int z, int* offset)
    {
  MV_CLASS_TYPE c = (z >= CLASS0_SIZE * 4096)
                              ? MV_CLASS_10
                              : (MV_CLASS_TYPE)log_in_base_2[z >> 3];
  if (offset != null) *offset = z - mv_class_base(c);
  return c;
}

    private static void inc_mv_component(int v, nmv_component_counts* comp_counts, int incr, int usehp)
    {
  int s; int z; int c; int o; int d; int e; int f;
  Debug.Assert(v != 0); /* should not be zero */
  s = ((v < 0) ? 1 : 0);
  comp_counts->sign[s] += unchecked((uint)incr);
  z = ((s != 0) ? -v : v) - 1; /* magnitude - 1 */

  c = vp9_get_mv_class(z, &o);
  comp_counts->classes[c] += unchecked((uint)incr);

  d = (o >> 3);     /* int mv data */
  f = (o >> 1) & 3; /* fractional pel mv data */
  e = (o & 1);      /* high precision mv data */

  if (c == MV_CLASS_0) {
    comp_counts->class0[d] += unchecked((uint)incr);
    comp_counts->class0_fp[d][f] += unchecked((uint)incr);
    comp_counts->class0_hp[e] += unchecked((uint)(usehp * incr));
  } else {
    int i;
    int b = c + CLASS0_BITS - 1;  // number of bits
    for (i = 0; i < b; ++i) comp_counts->bits[i][((d >> i) & 1)] += unchecked((uint)incr);
    comp_counts->fp[f] += unchecked((uint)incr);
    comp_counts->hp[e] += unchecked((uint)(usehp * incr));
  }
}

    internal static void vp9_inc_mv(MV* mv, nmv_context_counts* counts)
    {
  if (counts != null) {
    MV_JOINT_TYPE j = vp9_get_mv_joint(mv);
    ++counts->joints[j];

    if ((mv_joint_vertical(j)) != 0) {
      inc_mv_component(mv->row, addr(ref counts->comps[0]), 1, 1);
    }

    if ((mv_joint_horizontal(j)) != 0) {
      inc_mv_component(mv->col, addr(ref counts->comps[1]), 1, 1);
    }
  }
}

    internal static void vp9_adapt_mv_probs(VP9_COMMON* cm, int allow_hp)
    {
  int i; int j;

  nmv_context* fc = &cm->fc->nmvc;
  nmv_context* pre_fc = &cm->frame_contexts[cm->frame_context_idx].nmvc;
  nmv_context_counts* counts = &cm->counts.mv;

  vpx_tree_merge_probs(vp9_mv_joint_tree, pre_fc->joints, counts->joints,
                       fc->joints);

  for (i = 0; i < 2; ++i) {
    nmv_component* comp = addr(ref fc->comps[i]);
    nmv_component* pre_comp = addr(ref pre_fc->comps[i]);
    nmv_component_counts* c = addr(ref counts->comps[i]);

    comp->sign = mode_mv_merge_probs(pre_comp->sign, c->sign);
    vpx_tree_merge_probs(vp9_mv_class_tree, pre_comp->classes, c->classes,
                         comp->classes);
    vpx_tree_merge_probs(vp9_mv_class0_tree, pre_comp->class0, c->class0,
                         comp->class0);

    for (j = 0; j < MV_OFFSET_BITS; ++j)
      comp->bits[j] = mode_mv_merge_probs(pre_comp->bits[j], (uint*)addr(ref c->bits[j]));

    for (j = 0; j < CLASS0_SIZE; ++j)
      vpx_tree_merge_probs(vp9_mv_fp_tree, (byte*)addr(ref pre_comp->class0_fp[j]),
                           (uint*)addr(ref c->class0_fp[j]), (byte*)addr(ref comp->class0_fp[j]));

    vpx_tree_merge_probs(vp9_mv_fp_tree, pre_comp->fp, c->fp, comp->fp);

    if (allow_hp != 0) {
      comp->class0_hp = mode_mv_merge_probs(pre_comp->class0_hp, c->class0_hp);
      comp->hp = mode_mv_merge_probs(pre_comp->hp, c->hp);
    }
  }
}

    internal static void vp9_init_mv_probs(VP9_COMMON* cm)
    { cm->fc->nmvc = (*default_nmv_context); }
}

internal unsafe struct nmv_component
{
    public vpx_prob sign;
    public fixed vpx_prob classes[MV_CLASSES - 1];
    public fixed vpx_prob class0[CLASS0_SIZE - 1];
    public fixed vpx_prob bits[MV_OFFSET_BITS];
    public A2<A3<vpx_prob>> class0_fp;
    public fixed vpx_prob fp[MV_FP_SIZE - 1];
    public vpx_prob class0_hp;
    public vpx_prob hp;
}

internal unsafe struct nmv_context
{
    public fixed vpx_prob joints[MV_JOINTS - 1];
    public A2<nmv_component> comps;
}

internal unsafe struct nmv_component_counts
{
    public fixed uint sign[2];
    public fixed uint classes[MV_CLASSES];
    public fixed uint class0[CLASS0_SIZE];
    public A10<A2<uint>> bits;
    public A2<A4<uint>> class0_fp;
    public fixed uint fp[MV_FP_SIZE];
    public fixed uint class0_hp[2];
    public fixed uint hp[2];
}

internal unsafe struct nmv_context_counts
{
    public fixed uint joints[MV_JOINTS];
    public A2<nmv_component_counts> comps;
}
