//-----------------------------------------------------------------------------
// Filename: block.cs
//
// Description: Port of:
//  - vp8/encoder/block.h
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

internal static unsafe partial class block
{
    // ---- block.h ----

    internal const int MAX_MODES = 20;
    internal const int MAX_ERROR_BINS = 1024;

    /* motion search site */





}

internal unsafe struct search_site
{
    public MV mv;
    public int offset;
}

internal unsafe struct BLOCK
{
    public short* src_diff;
    public short* coeff;
    public short* quant;
    public short* quant_fast;
    public short* quant_shift;
    public short* zbin;
    public short* zrun_zbin_boost;
    public short* round;
    public short zbin_extra;
    public byte** base_src;
    public int src;
    public int src_stride;
}

internal unsafe struct PARTITION_INFO
{
    public int count;
    public A16<PARTITION_INFO_bmi> bmi;
}

internal unsafe struct PARTITION_INFO_bmi
{
    public B_PREDICTION_MODE mode;
    public int_mv mv;
}

internal unsafe struct MACROBLOCK
{
    public fixed short src_diff[400];
    public fixed short coeff[400];
    public fixed byte thismb[256];
    public byte* thismb_ptr;
    public A25<BLOCK> block;
    public YV12_BUFFER_CONFIG src;
    public MACROBLOCKD e_mbd;
    public PARTITION_INFO* partition_info;
    public PARTITION_INFO* pi;
    public PARTITION_INFO* pip;
    public fixed int ref_frame_cost[MAX_REF_FRAMES];
    public search_site* ss;
    public int ss_count;
    public int searches_per_step;
    public int errorperbit;
    public int sadperbit16;
    public int sadperbit4;
    public int rddiv;
    public int rdmult;
    public uint* mb_activity_ptr;
    public int* mb_norm_activity_ptr;
    public int act_zbin_adj;
    public int last_act_zbin_adj;
    public P2<int> mvcost;
    public P2<int> mvsadcost;
    public A10<int>* mbmode_cost;   // int (*)[MB_MODE_COUNT]
    public A10<int>* intra_uv_mode_cost;   // int (*)[MB_MODE_COUNT]
    public A10<A10<int>>* bmode_costs;   // int (*)[10][10]
    public int* inter_bmode_costs;
    public A8<A3<A12<int>>>* token_costs;   // int (*)[COEF_BANDS][PREV_COEF_CONTEXTS][MAX_ENTROPY_TOKENS]
    public int mv_col_min;
    public int mv_col_max;
    public int mv_row_min;
    public int mv_row_max;
    public int skip;
    public uint encode_breakout;
    public sbyte* gf_active_ptr;
    public byte* active_ptr;
    public MV_CONTEXT* mvc;
    public int optimize;
    public int q_index;
    public int is_skin;
    public int denoise_zeromv;
    public int skip_true_count;
    public A4<A8<A3<A12<uint>>>> coef_counts;
    public A2<A2047<uint>> MVcount;
    public fixed int ymode_count[VP8_YMODES];
    public fixed int uv_mode_count[VP8_UV_MODES];
    public int64_t prediction_error;
    public int64_t intra_error;
    public fixed int count_mb_ref_frame_usage[MAX_REF_FRAMES];
    public fixed int rd_thresh_mult[MAX_MODES];
    public fixed int rd_threshes[MAX_MODES];
    public uint mbs_tested_so_far;
    public fixed uint mode_test_hit_counts[MAX_MODES];
    public int zbin_mode_boost_enabled;
    public int zbin_mode_boost;
    public int last_zbin_mode_boost;
    public int last_zbin_over_quant;
    public int zbin_over_quant;
    public fixed int error_bins[MAX_ERROR_BINS];
    public delegate*<short*, short*, int, void> short_fdct4x4;
    public delegate*<short*, short*, int, void> short_fdct8x4;
    public delegate*<short*, short*, int, void> short_walsh4x4;
    public delegate*<SIPSorcery.VP8.BLOCK*, SIPSorcery.VP8.BLOCKD*, void> quantize_b;
    public uint mbs_zero_last_dot_suppress;
    public int zero_last_dot_suppress;
}
