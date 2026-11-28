//-----------------------------------------------------------------------------
// Filename: vp9_firstpass_stats.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_firstpass_stats.h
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

internal static unsafe partial class vp9_firstpass_stats
{
    // ---- vp9_firstpass_stats.h ----


}

internal unsafe struct FIRSTPASS_STATS
{
    public double frame;
    public double weight;
    public double intra_error;
    public double coded_error;
    public double sr_coded_error;
    public double frame_noise_energy;
    public double pcnt_inter;
    public double pcnt_motion;
    public double pcnt_second_ref;
    public double pcnt_neutral;
    public double pcnt_intra_low;
    public double pcnt_intra_high;
    public double intra_skip_pct;
    public double intra_smooth_pct;
    public double inactive_zone_rows;
    public double inactive_zone_cols;
    public double MVr;
    public double mvr_abs;
    public double MVc;
    public double mvc_abs;
    public double MVrv;
    public double MVcv;
    public double mv_in_out_count;
    public double duration;
    public double count;
    public double new_mv_count;
    public int64_t spatial_layer_id;
}
