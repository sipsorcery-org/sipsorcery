//-----------------------------------------------------------------------------
// Filename: vp9_firstpass.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_firstpass.h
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

internal static unsafe partial class vp9_firstpass
{
    // ---- vp9_firstpass.h ----

    internal const int INVALID_ROW = (-1);

    internal const int MAX_ARF_LAYERS = 6;
    internal const double SECTION_NOISE_DEF = 250.0;



    // enum FRAME_UPDATE_TYPE
    internal const int KF_UPDATE = 0;
    internal const int LF_UPDATE = 1;
    internal const int GF_UPDATE = 2;
    internal const int ARF_UPDATE = 3;
    internal const int OVERLAY_UPDATE = 4;
    internal const int MID_OVERLAY_UPDATE = 5;
    internal const int USE_BUF_FRAME = 6;
    internal const int FRAME_UPDATE_TYPES = 7;

    internal const double FC_ANIMATION_THRESH = 0.15;
    // enum FRAME_CONTENT_TYPE
    internal const int FC_NORMAL = 0;
    internal const int FC_GRAPHICS_ANIMATION = 1;
    internal const int FRAME_CONTENT_TYPES = 2;




    internal static void fps_init_first_pass_info(FIRST_PASS_INFO* first_pass_info, FIRSTPASS_STATS* stats, int num_frames)
    {
  first_pass_info->stats = stats;
  first_pass_info->num_frames = num_frames;
}

    internal static int fps_get_num_frames(FIRST_PASS_INFO* first_pass_info)
    {
  return first_pass_info->num_frames;
}

    internal static FIRSTPASS_STATS* fps_get_frame_stats(FIRST_PASS_INFO* first_pass_info, int show_idx)
    {
  if (show_idx < 0 || show_idx >= first_pass_info->num_frames) {
    return null;
  }
  return &first_pass_info->stats[show_idx];
}


    // Post encode update of the rate control parameters for 2-pass


}

internal unsafe struct FP_MB_FLOAT_STATS
{
    public double frame_mb_intra_factor;
    public double frame_mb_brightness_factor;
    public double frame_mb_neutral_count;
}

internal unsafe struct FIRSTPASS_DATA
{
    public double intra_factor;
    public double brightness_factor;
    public int64_t coded_error;
    public int64_t sr_coded_error;
    public int64_t frame_noise_energy;
    public int64_t intra_error;
    public int intercount;
    public int second_ref_count;
    public double neutral_count;
    public double intra_count_low;
    public double intra_count_high;
    public int intra_skip_count;
    public int image_data_start_row;
    public int mvcount;
    public int sum_mvr;
    public int sum_mvr_abs;
    public int sum_mvc;
    public int sum_mvc_abs;
    public int64_t sum_mvrs;
    public int64_t sum_mvcs;
    public int sum_in_vectors;
    public int intra_smooth_count;
    public int new_mv_count;
}

internal unsafe struct ExternalRcReference
{
    public int last_index;
    public int golden_index;
    public int altref_index;
}

internal unsafe struct GF_GROUP
{
    public byte index;
    public fixed RATE_FACTOR_LEVEL rf_level[MAX_STATIC_GF_GROUP_LENGTH + 2];
    public fixed FRAME_UPDATE_TYPE update_type[MAX_STATIC_GF_GROUP_LENGTH + 2];
    public fixed byte arf_src_offset[MAX_STATIC_GF_GROUP_LENGTH + 2];
    public fixed byte layer_depth[MAX_STATIC_GF_GROUP_LENGTH + 2];
    public fixed byte frame_gop_index[MAX_STATIC_GF_GROUP_LENGTH + 2];
    public fixed int bit_allocation[MAX_STATIC_GF_GROUP_LENGTH + 2];
    public fixed int gfu_boost[MAX_STATIC_GF_GROUP_LENGTH + 2];
    public fixed int update_ref_idx[MAX_STATIC_GF_GROUP_LENGTH + 2];
    public int frame_start;
    public int frame_end;
    public fixed int arf_index_stack[MAX_LAG_BUFFERS * 2];
    public int top_arf_idx;
    public int stack_size;
    public int gf_group_size;
    public int max_layer_depth;
    public int allowed_max_layer_depth;
    public int group_noise_energy;
    public A252<ExternalRcReference> ext_rc_ref;
    public A252<A3<int>> ref_frame_list;
}

internal unsafe struct FIRST_PASS_INFO
{
    public FIRSTPASS_STATS* stats;
    public int num_frames;
}

internal unsafe struct TWO_PASS
{
    public uint section_intra_rating;
    public uint key_frame_section_intra_rating;
    public FIRSTPASS_STATS total_stats;
    public FIRSTPASS_STATS this_frame_stats;
    public FIRSTPASS_STATS* stats_in;
    public FIRSTPASS_STATS* stats_in_start;
    public FIRSTPASS_STATS* stats_in_end;
    public FIRST_PASS_INFO first_pass_info;
    public FIRSTPASS_STATS total_left_stats;
    public int first_pass_done;
    public int64_t bits_left;
    public double mean_mod_score;
    public double normalized_score_left;
    public double mb_av_energy;
    public double mb_smooth_pct;
    public FP_MB_FLOAT_STATS* fp_mb_float_stats;
    public FRAME_CONTENT_TYPE fr_content_type;
    public int64_t kf_group_bits;
    public double kf_group_error_left;
    public double bpm_factor;
    public int rolling_arf_group_target_bits;
    public int rolling_arf_group_actual_bits;
    public int sr_update_lag;
    public int kf_zeromotion_pct;
    public int last_kfgroup_zeromotion_pct;
    public int active_worst_quality;
    public int baseline_active_worst_quality;
    public int extend_minq;
    public int extend_maxq;
    public int extend_minq_fast;
    public int arnr_strength_adjustment;
    public fixed int last_qindex_of_arf_layer[MAX_ARF_LAYERS];
    public GF_GROUP gf_group;
    public int use_vizier_rc_params;
    public double active_wq_factor;
    public double err_per_mb;
    public double sr_default_decay_limit;
    public double sr_diff_factor;
    public double kf_err_per_mb;
    public double kf_frame_min_boost;
    public double kf_frame_max_boost_first;
    public double kf_frame_max_boost_subs;
    public double kf_max_total_boost;
    public double gf_max_total_boost;
    public double gf_frame_max_boost;
    public double zm_factor;
}
