//-----------------------------------------------------------------------------
// Filename: vpx_tpl.cs
//
// Description: Port of:
//  - vpx/vpx_tpl.h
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
 *  Copyright (c) 2023 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vpx_tpl
{
    // ---- vpx_tpl.h ----

    /*!\file
     * \brief Describes the TPL stats descriptor and associated operations
     *
     */

    /*!\brief Current ABI version number
     *
     * \internal
     * If this file is altered in any way that changes the ABI, this value
     * must be bumped.  Examples include, but are not limited to, changing
     * types, removing or reassigning enums, adding/removing/rearranging
     * fields to structures
     */
    internal const int VPX_TPL_ABI_VERSION = 4;

    /*!\brief Temporal dependency model stats for each block before propagation */

    /*!\brief Temporal dependency model stats for each frame before propagation */

    /*!\brief Temporal dependency model stats for each GOP before propagation */

}

internal unsafe struct VpxTplBlockStats
{
    public int16_t row;
    public int16_t col;
    public int64_t intra_cost;
    public int64_t inter_cost;
    public int16_t mv_r;
    public int16_t mv_c;
    public int64_t srcrf_rate;
    public int64_t srcrf_dist;
    public int64_t pred_error;
    public int64_t inter_pred_err;
    public int64_t intra_pred_err;
    public int ref_frame_index;
}

internal unsafe struct VpxTplFrameStats
{
    public int frame_width;
    public int frame_height;
    public int num_blocks;
    public VpxTplBlockStats* block_stats_list;
}

internal unsafe struct VpxTplGopStats
{
    public int size;
    public VpxTplFrameStats* frame_stats_list;
}
