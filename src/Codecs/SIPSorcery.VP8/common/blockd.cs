//-----------------------------------------------------------------------------
// Filename: blockd.cs
//
// Description: Port of:
//  - vp8/common/blockd.h
//  - vp8/common/blockd.c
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

internal static unsafe partial class blockd
{
    // ---- blockd.h ----

    /*#define DCPRED 1*/
    internal const int DCPREDSIMTHRESH = 0;
    internal const int DCPREDCNTTHRESH = 3;

    internal const int MB_FEATURE_TREE_PROBS = 3;
    internal const int MAX_MB_SEGMENTS = 4;

    internal const int MAX_REF_LF_DELTAS = 4;
    internal const int MAX_MODE_LF_DELTAS = 4;

    /* Segment Feature Masks */
    internal const int SEGMENT_DELTADATA = 0;
    internal const int SEGMENT_ABSDATA = 1;


    internal const int PLANE_TYPE_Y_NO_DC = 0;
    internal const int PLANE_TYPE_Y2 = 1;
    internal const int PLANE_TYPE_UV = 2;
    internal const int PLANE_TYPE_Y_WITH_DC = 3;


    // enum FRAME_TYPE
    internal const int KEY_FRAME = 0;
    internal const int INTER_FRAME = 1;

    // enum MB_PREDICTION_MODE
    internal const int DC_PRED = 0;
    internal const int V_PRED = 1;
    internal const int H_PRED = 2;
    internal const int TM_PRED = 3;
    internal const int B_PRED = 4;
    internal const int NEARESTMV = 5;
    internal const int NEARMV = 6;
    internal const int ZEROMV = 7;
    internal const int NEWMV = 8;
    internal const int SPLITMV = 9;
    internal const int MB_MODE_COUNT = 10;

    /* Macroblock level features */
    // enum MB_LVL_FEATURES
    internal const int MB_LVL_ALT_Q = 0;
    internal const int MB_LVL_ALT_LF = 1;
    internal const int MB_LVL_MAX = 2;

    /* Segment Feature Masks */
    internal const int SEGMENT_ALTQ = 0x01;
    internal const int SEGMENT_ALT_LF = 0x02;

    internal const int VP8_YMODES = (B_PRED + 1);
    internal const int VP8_UV_MODES = (TM_PRED + 1);

    internal const int VP8_MVREFS = (1 + SPLITMV - NEARESTMV);

    // enum B_PREDICTION_MODE
    internal const int B_DC_PRED = 0;
    internal const int B_TM_PRED = 1;
    internal const int B_VE_PRED = 2;
    internal const int B_HE_PRED = 3;
    internal const int B_LD_PRED = 4;
    internal const int B_RD_PRED = 5;
    internal const int B_VR_PRED = 6;
    internal const int B_VL_PRED = 7;
    internal const int B_HD_PRED = 8;
    internal const int B_HU_PRED = 9;
    internal const int LEFT4X4 = 10;
    internal const int ABOVE4X4 = 11;
    internal const int ZERO4X4 = 12;
    internal const int NEW4X4 = 13;
    internal const int B_MODE_COUNT = 14;

    internal const int VP8_BINTRAMODES = (B_HU_PRED + 1);
    internal const int VP8_SUBMVREFS = (1 + NEW4X4 - LEFT4X4);

    /* For keyframes, intra block modes are predicted by the (already decoded)
       modes for the Y blocks to the left and above us; for interframes, there
       is a single probability table. */


    // enum MV_REFERENCE_FRAME
    internal const int INTRA_FRAME = 0;
    internal const int LAST_FRAME = 1;
    internal const int GOLDEN_FRAME = 2;
    internal const int ALTREF_FRAME = 3;
    internal const int MAX_REF_FRAMES = 4;





    // ---- blockd.c ----

    internal static readonly byte* vp8_block2left = Tab.U8(
        0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3,
        4, 4, 5, 5, 6, 6, 7, 7, 8);
    internal static readonly byte* vp8_block2above = Tab.U8(
        0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3,
        4, 5, 4, 5, 6, 7, 6, 7, 8);
}

internal unsafe struct POS
{
    public int r;
    public int c;
}

internal unsafe struct ENTROPY_CONTEXT_PLANES
{
    public fixed ENTROPY_CONTEXT y1[4];
    public fixed ENTROPY_CONTEXT u[2];
    public fixed ENTROPY_CONTEXT v[2];
    public ENTROPY_CONTEXT y2;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct b_mode_info
{
    [FieldOffset(0)] public B_PREDICTION_MODE as_mode;
    [FieldOffset(0)] public int_mv mv;
}

internal unsafe struct MB_MODE_INFO
{
    public uint8_t mode;
    public uint8_t uv_mode;
    public uint8_t ref_frame;
    public uint8_t is_4x4;
    public int_mv mv;
    public uint8_t partitioning;
    public uint8_t mb_skip_coeff;
    public uint8_t need_to_clamp_mvs;
    public uint8_t segment_id;
}

internal unsafe struct MODE_INFO
{
    public MB_MODE_INFO mbmi;
    public A16<b_mode_info> bmi;
}

internal unsafe struct BLOCKD
{
    public short* qcoeff;
    public short* dqcoeff;
    public byte* predictor;
    public short* dequant;
    public int offset;
    public byte* eob;
    public b_mode_info bmi;
}

internal unsafe struct MACROBLOCKD
{
    public fixed byte predictor[384];
    public fixed short qcoeff[400];
    public fixed short dqcoeff[400];
    public fixed byte eobs[25];
    public fixed short dequant_y1[16];
    public fixed short dequant_y1_dc[16];
    public fixed short dequant_y2[16];
    public fixed short dequant_uv[16];
    public A25<BLOCKD> block;
    public int fullpixel_mask;
    public YV12_BUFFER_CONFIG pre;
    public YV12_BUFFER_CONFIG dst;
    public MODE_INFO* mode_info_context;
    public int mode_info_stride;
    public FRAME_TYPE frame_type;
    public int up_available;
    public int left_available;
    public P3<byte> recon_above;
    public P3<byte> recon_left;
    public fixed int recon_left_stride[2];
    public ENTROPY_CONTEXT_PLANES* above_context;
    public ENTROPY_CONTEXT_PLANES* left_context;
    public byte segmentation_enabled;
    public byte update_mb_segmentation_map;
    public byte update_mb_segmentation_data;
    public byte mb_segment_abs_delta;
    public fixed vp8_prob mb_segment_tree_probs[MB_FEATURE_TREE_PROBS];
    public A2<A4<sbyte>> segment_feature_data;
    public byte mode_ref_lf_delta_enabled;
    public byte mode_ref_lf_delta_update;
    public fixed sbyte last_ref_lf_deltas[MAX_REF_LF_DELTAS];
    public fixed sbyte ref_lf_deltas[MAX_REF_LF_DELTAS];
    public fixed sbyte last_mode_lf_deltas[MAX_MODE_LF_DELTAS];
    public fixed sbyte mode_lf_deltas[MAX_MODE_LF_DELTAS];
    public int mb_to_left_edge;
    public int mb_to_right_edge;
    public int mb_to_top_edge;
    public int mb_to_bottom_edge;
    public vp8_subpix_fn_t subpixel_predict;
    public vp8_subpix_fn_t subpixel_predict8x4;
    public vp8_subpix_fn_t subpixel_predict8x8;
    public vp8_subpix_fn_t subpixel_predict16x16;
    public void* current_bc;
    public int corrupted;
    public vpx_internal_error_info error_info;
}
