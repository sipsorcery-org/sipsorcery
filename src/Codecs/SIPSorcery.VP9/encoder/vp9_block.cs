//-----------------------------------------------------------------------------
// Filename: vp9_block.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_block.h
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

internal static unsafe partial class vp9_block
{
    // ---- vp9_block.h ----

    // skip_txfm values (defined inside struct macroblock in C).
    internal const int SKIP_TXFM_NONE = 0;
    internal const int SKIP_TXFM_AC_DC = 1;
    internal const int SKIP_TXFM_AC_ONLY = 2;



    /* The [2] dimension is for whether we skip the EOB node (i.e. if previous
     * coefficient in this block was zero) or not. */




}

internal unsafe struct Diff
{
    public uint sse;
    public int sum;
    public uint var;
}

internal unsafe struct macroblock_plane
{
    public fixed int16_t src_diff[64 * 64];
    public tran_low_t* qcoeff;
    public tran_low_t* coeff;
    public uint16_t* eobs;
    public buf_2d src;
    public int16_t* round_fp;
    public int16_t* quant_fp;
    public int16_t* quant;
    public int16_t* quant_shift;
    public int16_t* zbin;
    public int16_t* round;
    public fixed int64_t quant_thred[2];
}

internal unsafe struct MB_MODE_INFO_EXT
{
    public A4<A2<int_mv>> ref_mvs;
    public fixed uint8_t mode_context[MAX_REF_FRAMES];
}

internal unsafe struct MvLimits
{
    public int col_min;
    public int col_max;
    public int row_min;
    public int row_max;
}

internal unsafe struct macroblock
{
    public A3<macroblock_plane> plane;
    public MACROBLOCKD e_mbd;
    public MB_MODE_INFO_EXT* mbmi_ext;
    public MB_MODE_INFO_EXT* mbmi_ext_base;
    public int skip_block;
    public int select_tx_size;
    public int skip_recode;
    public int skip_optimize;
    public int q_index;
    public double log_block_src_var;
    public int block_tx_domain;
    public int errorperbit;
    public int sadperbit16;
    public int sadperbit4;
    public int rddiv;
    public int rdmult;
    public int cb_rdmult;
    public int segment_id;
    public int mb_energy;
    public BLOCK_SIZE min_partition_size;
    public BLOCK_SIZE max_partition_size;
    public fixed int mv_best_ref_index[MAX_REF_FRAMES];
    public fixed uint max_mv_context[MAX_REF_FRAMES];
    public uint source_variance;
    public fixed uint pred_sse[MAX_REF_FRAMES];
    public fixed int pred_mv_sad[MAX_REF_FRAMES];
    public fixed int nmvjointcost[MV_JOINTS];
    public P2<int> nmvcost;
    public P2<int> nmvcost_hp;
    public int** mvcost;
    public fixed int nmvjointsadcost[MV_JOINTS];
    public P2<int> nmvsadcost;
    public P2<int> nmvsadcost_hp;
    public int** mvsadcost;
    public int sharpness;
    public int adjust_rdmult_by_segment;
    public MvLimits mv_limits;
    public A4<A256<uint8_t>> zcoeff_blk;
    public fixed int32_t sum_y_eobs[TX_SIZES];
    public int skip;
    public int encode_breakout;
    public A4<vp9_coeff_cost> token_costs;
    public int optimize;
    public int use_lp32x32fdct;
    public int skip_encode;
    public int fp_src_pred;
    public int quant_fp;
    public fixed uint8_t skip_txfm[MAX_MB_PLANE << 2];
    public fixed int64_t bsse[MAX_MB_PLANE << 2];
    public A4<MV> pred_mv;
    public fixed uint8_t color_sensitivity[2];
    public uint8_t sb_is_skin;
    public uint8_t skip_low_source_sad;
    public uint8_t lowvar_highsumdiff;
    public uint8_t last_sb_high_content;
    public int sb_use_mv_part;
    public int sb_mvcol_part;
    public int sb_mvrow_part;
    public int sb_pickmode_part;
    public int zero_temp_sad_source;
    public uint8_t content_state_sb;
    public fixed uint8_t variance_low[25];
    public uint8_t arf_frame_usage;
    public uint8_t lastgolden_frame_usage;
    public delegate*<short*, short*, int, void> fwd_txfm4x4;
    public delegate*<short*, byte*, int, int, void> inv_txfm_add;
    public fixed uint8_t est_pred[64 * 64];
    public scale_factors* me_sf;
}
