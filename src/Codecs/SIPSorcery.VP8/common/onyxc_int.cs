//-----------------------------------------------------------------------------
// Filename: onyxc_int.cs
//
// Description: Port of:
//  - vp8/common/onyxc_int.h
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

internal static unsafe partial class onyxc_int
{
    // ---- onyxc_int.h ----

    /*#ifdef PACKET_TESTING*/
    /*#endif*/

    internal const int MINQ = 0;
    internal const int MAXQ = 127;
    internal const int QINDEX_RANGE = (MAXQ + 1);

    internal const int NUM_YV12_BUFFERS = 4;

    internal const int MAX_PARTITIONS = 9;


    // enum TOKEN_PARTITION
    internal const int ONE_PARTITION = 0;
    internal const int TWO_PARTITION = 1;
    internal const int FOUR_PARTITION = 2;
    internal const int EIGHT_PARTITION = 3;

    // enum CLAMP_TYPE
    internal const int RECON_CLAMP_REQUIRED = 0;
    internal const int RECON_CLAMP_NOTREQUIRED = 1;


}

internal unsafe struct FRAME_CONTEXT
{
    public fixed vp8_prob bmode_prob[VP8_BINTRAMODES - 1];
    public fixed vp8_prob ymode_prob[VP8_YMODES - 1];
    public fixed vp8_prob uv_mode_prob[VP8_UV_MODES - 1];
    public fixed vp8_prob sub_mv_ref_prob[VP8_SUBMVREFS - 1];
    public A4<A8<A3<A11<vp8_prob>>>> coef_probs;
    public A2<MV_CONTEXT> mvc;
}

internal unsafe struct VP8_COMMON
{
    public vpx_internal_error_info error;
    public A128<A2<short>> Y1dequant;
    public A128<A2<short>> Y2dequant;
    public A128<A2<short>> UVdequant;
    public int Width;
    public int Height;
    public int horiz_scale;
    public int vert_scale;
    public CLAMP_TYPE clamp_type;
    public YV12_BUFFER_CONFIG* frame_to_show;
    public A4<YV12_BUFFER_CONFIG> yv12_fb;
    public fixed int fb_idx_ref_cnt[NUM_YV12_BUFFERS];
    public int new_fb_idx;
    public int lst_fb_idx;
    public int gld_fb_idx;
    public int alt_fb_idx;
    public YV12_BUFFER_CONFIG temp_scale_frame;
    public FRAME_TYPE last_frame_type;
    public FRAME_TYPE frame_type;
    public int show_frame;
    public int frame_flags;
    public int MBs;
    public int mb_rows;
    public int mb_cols;
    public int mode_info_stride;
    public int mb_no_coeff_skip;
    public int no_lpf;
    public int use_bilinear_mc_filter;
    public int full_pixel;
    public int base_qindex;
    public int y1dc_delta_q;
    public int y2dc_delta_q;
    public int y2ac_delta_q;
    public int uvdc_delta_q;
    public int uvac_delta_q;
    public MODE_INFO* mip;
    public MODE_INFO* mi;
    public MODE_INFO* show_frame_mi;
    public LOOPFILTERTYPE filter_type;
    public loop_filter_info_n lf_info;
    public int filter_level;
    public int last_sharpness_level;
    public int sharpness_level;
    public int refresh_last_frame;
    public int refresh_golden_frame;
    public int refresh_alt_ref_frame;
    public int copy_buffer_to_gf;
    public int copy_buffer_to_arf;
    public int refresh_entropy_probs;
    public fixed int ref_frame_sign_bias[MAX_REF_FRAMES];
    public ENTROPY_CONTEXT_PLANES* above_context;
    public ENTROPY_CONTEXT_PLANES left_context;
    public FRAME_CONTEXT lfc;
    public FRAME_CONTEXT fc;
    public uint current_video_frame;
    public int version;
    public TOKEN_PARTITION multi_token_partition;
    public int processor_core_count;
}
