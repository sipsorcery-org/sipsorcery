//-----------------------------------------------------------------------------
// Filename: entropymv.cs
//
// Description: Port of:
//  - av1/common/entropymv.h
//  - av1/common/entropymv.c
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

internal static unsafe partial class entropymv
{
    // ---- entropymv.h ----

    internal const int MV_UPDATE_PROB = 252;

    /* Symbols for coding which components are zero jointly */
    internal const int MV_JOINTS = 4;
    // enum (anonymous)
    internal const int MV_JOINT_ZERO = 0;
    internal const int MV_JOINT_HNZVZ = 1;
    internal const int MV_JOINT_HZVNZ = 2;
    internal const int MV_JOINT_HNZVNZ = 3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int mv_joint_vertical(MV_JOINT_TYPE type)
    {
  return ((type == MV_JOINT_HZVNZ || type == MV_JOINT_HNZVNZ) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int mv_joint_horizontal(MV_JOINT_TYPE type)
    {
  return ((type == MV_JOINT_HNZVZ || type == MV_JOINT_HNZVNZ) ? 1 : 0);
}

    /* Symbols for coding magnitude class of nonzero components */
    internal const int MV_CLASSES = 11;
    // enum (anonymous)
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
    internal const int MV_BITS_CONTEXTS = 6;
    internal const int MV_FP_SIZE = 4;

    internal const int MV_MAX_BITS = (MV_CLASSES + CLASS0_BITS + 2);
    internal const int MV_MAX = ((1 << MV_MAX_BITS) - 1);
    internal const int MV_VALS = ((MV_MAX << 1) + 1);

    internal const int MV_IN_USE_BITS = 14;
    internal const int MV_UPP = (1 << MV_IN_USE_BITS);
    internal const int MV_LOW = (-(1 << MV_IN_USE_BITS));



    // enum (anonymous)
    internal const int MV_SUBPEL_NONE = -1;
    internal const int MV_SUBPEL_LOW_PRECISION = 0;
    internal const int MV_SUBPEL_HIGH_PRECISION = 1;

    // ---- entropymv.c ----

    // C: a nmv_context value; here a pointer to it (use *default_nmv_context for the value).
    private static readonly nmv_context* default_nmv_context = Tab.Make<nmv_context, ushort>(
        (CDF_PROB_TOP-(4096)), (CDF_PROB_TOP-(11264)), (CDF_PROB_TOP-(19328)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(28672)), (CDF_PROB_TOP-(30976)), (CDF_PROB_TOP-(31858)), (CDF_PROB_TOP-(32320)), (CDF_PROB_TOP-(32551)), (CDF_PROB_TOP-(32656)), (CDF_PROB_TOP-(32740)), (CDF_PROB_TOP-(32757)), (CDF_PROB_TOP-(32762)), (CDF_PROB_TOP-(32767)), (CDF_PROB_TOP-(CDF_PROB_TOP)),
        0, (CDF_PROB_TOP-(16384)), (CDF_PROB_TOP-(24576)), (CDF_PROB_TOP-(26624)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(12288)), (CDF_PROB_TOP-(21248)), (CDF_PROB_TOP-(24128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(8192)), (CDF_PROB_TOP-(17408)), (CDF_PROB_TOP-(21248)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0,
        (CDF_PROB_TOP-(128*128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(160*128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(216*128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*136)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*140)),
        (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*148)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*160)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*176)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*192)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*224)), (CDF_PROB_TOP-(CDF_PROB_TOP)),
        0, (CDF_PROB_TOP-(128*234)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*234)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*240)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(28672)), (CDF_PROB_TOP-(30976)), (CDF_PROB_TOP-(31858)), (CDF_PROB_TOP-(32320)), (CDF_PROB_TOP-(32551)), (CDF_PROB_TOP-(32656)),
        (CDF_PROB_TOP-(32740)), (CDF_PROB_TOP-(32757)), (CDF_PROB_TOP-(32762)), (CDF_PROB_TOP-(32767)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(16384)), (CDF_PROB_TOP-(24576)), (CDF_PROB_TOP-(26624)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(12288)), (CDF_PROB_TOP-(21248)), (CDF_PROB_TOP-(24128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0,
        (CDF_PROB_TOP-(8192)), (CDF_PROB_TOP-(17408)), (CDF_PROB_TOP-(21248)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(160*128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*128)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(216*128)), (CDF_PROB_TOP-(CDF_PROB_TOP)),
        0, (CDF_PROB_TOP-(128*136)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*140)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*148)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*160)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*176)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0,
        (CDF_PROB_TOP-(128*192)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*224)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*234)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*234)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0, (CDF_PROB_TOP-(128*240)), (CDF_PROB_TOP-(CDF_PROB_TOP)), 0);

    internal static void av1_init_mv_probs(AV1_COMMON* cm)
    {
  // NB: this sets CDFs too
  cm->fc->nmvc = (*default_nmv_context);
  cm->fc->ndvc = (*default_nmv_context);
}
}

internal unsafe struct nmv_component
{
    public fixed aom_cdf_prob classes_cdf[((MV_CLASSES) + 1)];
    public A2<A5<aom_cdf_prob>> class0_fp_cdf;
    public fixed aom_cdf_prob fp_cdf[((MV_FP_SIZE) + 1)];
    public fixed aom_cdf_prob sign_cdf[((2) + 1)];
    public fixed aom_cdf_prob class0_hp_cdf[((2) + 1)];
    public fixed aom_cdf_prob hp_cdf[((2) + 1)];
    public fixed aom_cdf_prob class0_cdf[((CLASS0_SIZE) + 1)];
    public A10<A3<aom_cdf_prob>> bits_cdf;
}

internal unsafe struct nmv_context
{
    public fixed aom_cdf_prob joints_cdf[((MV_JOINTS) + 1)];
    public A2<nmv_component> comps;
}
