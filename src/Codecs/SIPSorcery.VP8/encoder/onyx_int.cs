//-----------------------------------------------------------------------------
// Filename: onyx_int.cs
//
// Description: Port of:
//  - vp8/encoder/onyx_int.h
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

internal static unsafe partial class onyx_int
{
    // ---- onyx_int.h ----

    internal const int MIN_GF_INTERVAL = 4;
    internal const int DEFAULT_GF_INTERVAL = 7;

    internal const int KEY_FRAME_CONTEXT = 5;

    internal const int AF_THRESH = 25;
    internal const int AF_THRESH2 = 100;
    internal const int ARF_DECAY_THRESH = 12;

    internal const int MIN_THRESHMULT = 32;
    internal const int MAX_THRESHMULT = 512;

    internal const int GF_ZEROMV_ZBIN_BOOST = 12;
    internal const int LF_ZEROMV_ZBIN_BOOST = 6;
    internal const int MV_ZBIN_BOOST = 4;
    internal const int ZBIN_OQ_MAX = 192;

    /* vp8 uses 10,000,000 ticks/second as time stamp */
    internal const int TICKS_PER_SEC = 10000000;




    // enum THR_MODES
    internal const int THR_ZERO1 = 0;
    internal const int THR_DC = 1;
    internal const int THR_NEAREST1 = 2;
    internal const int THR_NEAR1 = 3;
    internal const int THR_ZERO2 = 4;
    internal const int THR_NEAREST2 = 5;
    internal const int THR_ZERO3 = 6;
    internal const int THR_NEAREST3 = 7;
    internal const int THR_NEAR2 = 8;
    internal const int THR_NEAR3 = 9;
    internal const int THR_V_PRED = 10;
    internal const int THR_H_PRED = 11;
    internal const int THR_TM = 12;
    internal const int THR_NEW1 = 13;
    internal const int THR_NEW2 = 14;
    internal const int THR_NEW3 = 15;
    internal const int THR_SPLIT1 = 16;
    internal const int THR_SPLIT2 = 17;
    internal const int THR_SPLIT3 = 18;
    internal const int THR_B_PRED = 19;

    // enum SEARCH_METHODS
    internal const int DIAMOND = 0;
    internal const int NSTEP = 1;
    internal const int HEX = 2;





    // enum (anonymous)
    internal const int BLOCK_16X8 = 0;
    internal const int BLOCK_8X16 = 1;
    internal const int BLOCK_8X8 = 2;
    internal const int BLOCK_4X4 = 3;
    internal const int BLOCK_16X16 = 4;
    internal const int BLOCK_MAX_SEGMENTS = 5;






}

internal unsafe struct CODING_CONTEXT
{
    public int kf_indicated;
    public uint frames_since_key;
    public uint frames_since_golden;
    public int filter_level;
    public int frames_till_gf_update_due;
    public fixed int recent_ref_frame_usage[MAX_REF_FRAMES];
    public A2<MV_CONTEXT> mvc;
    public A2<A2048<int>> mvcosts;
    public fixed vp8_prob ymode_prob[4];
    public fixed vp8_prob uv_mode_prob[3];
    public fixed vp8_prob kf_ymode_prob[4];
    public fixed vp8_prob kf_uv_mode_prob[3];
    public fixed int ymode_count[5];
    public fixed int uv_mode_count[4];
    public fixed int count_mb_ref_frame_usage[MAX_REF_FRAMES];
    public int this_frame_percent_intra;
    public int last_frame_percent_intra;
}

internal unsafe struct FIRSTPASS_STATS
{
    public double frame;
    public double intra_error;
    public double coded_error;
    public double ssim_weighted_pred_err;
    public double pcnt_inter;
    public double pcnt_motion;
    public double pcnt_second_ref;
    public double pcnt_neutral;
    public double MVr;
    public double mvr_abs;
    public double MVc;
    public double mvc_abs;
    public double MVrv;
    public double MVcv;
    public double mv_in_out_count;
    public double new_mv_count;
    public double duration;
    public double count;
}

internal unsafe struct ONEPASS_FRAMESTATS
{
    public int frames_so_far;
    public double frame_intra_error;
    public double frame_coded_error;
    public double frame_pcnt_inter;
    public double frame_pcnt_motion;
    public double frame_mvr;
    public double frame_mvr_abs;
    public double frame_mvc;
    public double frame_mvc_abs;
}

internal unsafe struct SPEED_FEATURES
{
    public int RD;
    public SEARCH_METHODS search_method;
    public int improved_quant;
    public int improved_dct;
    public int auto_filter;
    public int recode_loop;
    public int iterative_sub_pixel;
    public int half_pixel_search;
    public int quarter_pixel_search;
    public fixed int thresh_mult[MAX_MODES];
    public int max_step_search_steps;
    public int first_step;
    public int optimize_coefficients;
    public int use_fastquant_for_pick;
    public int no_skip_block4x4_search;
    public int improved_mv_pred;
}

internal unsafe struct MB_ROW_COMP
{
    public MACROBLOCK mb;
    public fixed int segment_counts[MAX_MB_SEGMENTS];
    public int totalrate;
}

internal unsafe struct TOKENLIST
{
    public TOKENEXTRA* start;
    public TOKENEXTRA* stop;
}

internal unsafe struct ENCODETHREAD_DATA
{
    public int ithread;
    public void* ptr1;
    public void* ptr2;
}

internal unsafe struct LPFTHREAD_DATA
{
    public int ithread;
    public void* ptr1;
}

internal unsafe struct LAYER_CONTEXT
{
    public double framerate;
    public int target_bandwidth;
    public int64_t starting_buffer_level;
    public int64_t optimal_buffer_level;
    public int64_t maximum_buffer_size;
    public int64_t starting_buffer_level_in_ms;
    public int64_t optimal_buffer_level_in_ms;
    public int64_t maximum_buffer_size_in_ms;
    public int avg_frame_size_for_layer;
    public int64_t buffer_level;
    public int64_t bits_off_target;
    public int64_t total_actual_bits;
    public int64_t total_target_vs_actual;
    public int worst_quality;
    public int active_worst_quality;
    public int best_quality;
    public int active_best_quality;
    public int ni_av_qi;
    public int ni_tot_qi;
    public int ni_frames;
    public int avg_frame_qindex;
    public double rate_correction_factor;
    public double key_frame_rate_correction_factor;
    public double gf_rate_correction_factor;
    public int zbin_over_quant;
    public int inter_frame_target;
    public int64_t total_byte_count;
    public int filter_level;
    public int frames_since_last_drop_overshoot;
    public int force_maxqp;
    public int last_frame_percent_intra;
    public fixed int count_mb_ref_frame_usage[MAX_REF_FRAMES];
    public fixed int last_q[2];
}

internal unsafe struct VP8_COMP
{
    public A128<A16<short>> Y1quant;
    public A128<A16<short>> Y1quant_shift;
    public A128<A16<short>> Y1zbin;
    public A128<A16<short>> Y1round;
    public A128<A16<short>> Y2quant;
    public A128<A16<short>> Y2quant_shift;
    public A128<A16<short>> Y2zbin;
    public A128<A16<short>> Y2round;
    public A128<A16<short>> UVquant;
    public A128<A16<short>> UVquant_shift;
    public A128<A16<short>> UVzbin;
    public A128<A16<short>> UVround;
    public A128<A16<short>> zrun_zbin_boost_y1;
    public A128<A16<short>> zrun_zbin_boost_y2;
    public A128<A16<short>> zrun_zbin_boost_uv;
    public A128<A16<short>> Y1quant_fast;
    public A128<A16<short>> Y2quant_fast;
    public A128<A16<short>> UVquant_fast;
    public MACROBLOCK mb;
    public VP8_COMMON common;
    public A9<vp8_writer> bc;
    public VP8_CONFIG oxcf;
    public lookahead_ctx* lookahead;
    public lookahead_entry* source;
    public lookahead_entry* alt_ref_source;
    public lookahead_entry* last_source;
    public YV12_BUFFER_CONFIG* Source;
    public YV12_BUFFER_CONFIG* un_scaled_source;
    public YV12_BUFFER_CONFIG scaled_source;
    public YV12_BUFFER_CONFIG* last_frame_unscaled_source;
    public uint frames_till_alt_ref_frame;
    public int source_alt_ref_pending;
    public int source_alt_ref_active;
    public int is_src_frame_alt_ref;
    public int gold_is_last;
    public int alt_is_last;
    public int gold_is_alt;
    public YV12_BUFFER_CONFIG pick_lf_lvl_frame;
    public TOKENEXTRA* tok;
    public uint tok_count;
    public uint frames_since_key;
    public uint key_frame_frequency;
    public uint this_key_frame_forced;
    public uint next_key_frame_forced;
    public int ambient_err;
    public fixed uint mode_check_freq[MAX_MODES];
    public fixed int rd_baseline_thresh[MAX_MODES];
    public int RDMULT;
    public int RDDIV;
    public CODING_CONTEXT coding_context;
    public int64_t last_prediction_error;
    public int64_t last_intra_error;
    public int this_frame_target;
    public int projected_frame_size;
    public fixed int last_q[2];
    public double rate_correction_factor;
    public double key_frame_rate_correction_factor;
    public double gf_rate_correction_factor;
    public int frames_since_golden;
    public int frames_till_gf_update_due;
    public int current_gf_interval;
    public int gf_overspend_bits;
    public int non_gf_bitrate_adjustment;
    public int kf_overspend_bits;
    public int kf_bitrate_adjustment;
    public int max_gf_interval;
    public int baseline_gf_interval;
    public int active_arnr_frames;
    public int64_t key_frame_count;
    public fixed int prior_key_frame_distance[KEY_FRAME_CONTEXT];
    public int per_frame_bandwidth;
    public int av_per_frame_bandwidth;
    public int min_frame_bandwidth;
    public int inter_frame_target;
    public double output_framerate;
    public int64_t last_time_stamp_seen;
    public int64_t last_end_time_stamp_seen;
    public int64_t first_time_stamp_ever;
    public int ni_av_qi;
    public int ni_tot_qi;
    public int ni_frames;
    public int avg_frame_qindex;
    public int64_t total_byte_count;
    public int buffered_mode;
    public double framerate;
    public double ref_framerate;
    public int64_t buffer_level;
    public int64_t bits_off_target;
    public int rolling_target_bits;
    public int rolling_actual_bits;
    public int long_rolling_target_bits;
    public int long_rolling_actual_bits;
    public int64_t total_actual_bits;
    public int64_t total_target_vs_actual;
    public int worst_quality;
    public int active_worst_quality;
    public int best_quality;
    public int active_best_quality;
    public int cq_target_quality;
    public int drop_frames_allowed;
    public int drop_frame;
    public A4<A8<A3<A11<vp8_prob>>>> frame_coef_probs;
    public A4<A8<A3<A11<byte>>>> update_probs;
    public A4<A8<A3<A11<A2<uint>>>>> frame_branch_ct;
    public int gfu_boost;
    public int kf_boost;
    public int last_boost;
    public int target_bandwidth;
    public vpx_codec_pkt_list* output_pkt_list;
    public int decimation_factor;
    public int decimation_count;
    public int avg_encode_time;
    public int avg_pick_mode_time;
    public int Speed;
    public int compressor_speed;
    public int auto_gold;
    public int auto_adjust_gold_quantizer;
    public int auto_worst_q;
    public int cpu_used;
    public int pass;
    public int prob_intra_coded;
    public int prob_last_coded;
    public int prob_gf_coded;
    public int prob_skip_false;
    public fixed int last_skip_false_probs[3];
    public fixed int last_skip_probs_q[3];
    public fixed int recent_ref_frame_usage[MAX_REF_FRAMES];
    public int this_frame_percent_intra;
    public int last_frame_percent_intra;
    public int ref_frame_flags;
    public SPEED_FEATURES sf;
    public int zeromv_count;
    public int lf_zeromv_pct;
    public byte* skin_map;
    public byte* segmentation_map;
    public A2<A4<sbyte>> segment_feature_data;
    public fixed uint segment_encode_breakout[MAX_MB_SEGMENTS];
    public byte* active_map;
    public uint active_map_enabled;
    public int cyclic_refresh_mode_enabled;
    public int cyclic_refresh_mode_max_mbs_perframe;
    public int cyclic_refresh_mode_index;
    public int cyclic_refresh_q;
    public sbyte* cyclic_refresh_map;
    public byte* consec_zero_last;
    public byte* consec_zero_last_mvbias;
    public uint temporal_pattern_counter;
    public int temporal_layer_id;
    public int mse_source_denoised;
    public int force_maxqp;
    public int frames_since_last_drop_overshoot;
    public int last_pred_err_mb;
    public int gf_update_onepass_cbr;
    public int gf_interval_onepass_cbr;
    public int gf_noboost_onepass_cbr;
    public vpx_atomic_int* mt_current_mb_col;
    public int mt_current_mb_col_size;
    public int mt_sync_range;
    public vpx_atomic_int b_multi_threaded;
    public int encoding_thread_count;
    public int b_lpf_running;
    public pthread_t* h_encoding_thread;
    public pthread_t h_filter_thread;
    public MB_ROW_COMP* mb_row_ei;
    public ENCODETHREAD_DATA* en_thread_data;
    public LPFTHREAD_DATA lpf_thread_data;
    public vp8_sem_t* h_event_start_encoding;
    public vp8_sem_t* h_event_end_encoding;
    public vp8_sem_t h_event_start_lpf;
    public vp8_sem_t h_event_end_lpf;
    public TOKENLIST* tplist;
    public fixed uint partition_sz[MAX_PARTITIONS];
    public P9<byte> partition_d;
    public P9<byte> partition_d_end;
    public delegate*<SIPSorcery.VP8.MACROBLOCK*, SIPSorcery.VP8.BLOCK*, SIPSorcery.VP8.BLOCKD*, SIPSorcery.VP8.int_mv*, SIPSorcery.VP8.int_mv*, int, SIPSorcery.VP8.vp8_variance_fn_ptr_t*, int**, int*, uint*, int> find_fractional_mv_step;
    public vp8_refining_search_fn_t refining_search_sad;
    public vp8_diamond_search_fn_t diamond_search_sad;
    public A5<vp8_variance_fn_ptr_t> fn_ptr;
    public fixed int base_skip_false_prob[128];
    public FRAME_CONTEXT lfc_n;
    public FRAME_CONTEXT lfc_a;
    public FRAME_CONTEXT lfc_g;
    public VP8_COMP_twopass twopass;
    public int b_calculate_psnr;
    public uint activity_avg;
    public uint* mb_activity_map;
    public byte* gf_active_flags;
    public int gf_active_count;
    public int output_partition;
    public int_mv* lfmv;
    public int* lf_ref_frame_sign_bias;
    public int* lf_ref_frame;
    public int force_next_frame_intra;
    public int droppable;
    public int initial_width;
    public int initial_height;
    public uint current_layer;
    public A5<LAYER_CONTEXT> layer_context;
    public fixed int64_t frames_in_layer[VPX_TS_MAX_LAYERS];
    public fixed int64_t bytes_in_layer[VPX_TS_MAX_LAYERS];
    public fixed double sum_psnr[VPX_TS_MAX_LAYERS];
    public fixed double sum_psnr_p[VPX_TS_MAX_LAYERS];
    public fixed double total_error2[VPX_TS_MAX_LAYERS];
    public fixed double total_error2_p[VPX_TS_MAX_LAYERS];
    public fixed double sum_ssim[VPX_TS_MAX_LAYERS];
    public fixed double sum_weights[VPX_TS_MAX_LAYERS];
    public fixed double total_ssimg_y_in_layer[VPX_TS_MAX_LAYERS];
    public fixed double total_ssimg_u_in_layer[VPX_TS_MAX_LAYERS];
    public fixed double total_ssimg_v_in_layer[VPX_TS_MAX_LAYERS];
    public fixed double total_ssimg_all_in_layer[VPX_TS_MAX_LAYERS];
    public fixed uint current_ref_frames[MAX_REF_FRAMES];
    public MV_REFERENCE_FRAME closest_reference_frame;
    public VP8_COMP_rd_costs rd_costs;
    public int use_roi_static_threshold;
    public int ext_refresh_frame_flags_pending;
    public int rt_always_update_correction_factor;
    public int rt_drop_recode_on_overshoot;
}

internal unsafe struct VP8_COMP_twopass
{
    public uint section_intra_rating;
    public double section_max_qfactor;
    public uint next_iiratio;
    public uint this_iiratio;
    public FIRSTPASS_STATS total_stats;
    public FIRSTPASS_STATS this_frame_stats;
    public FIRSTPASS_STATS* stats_in;
    public FIRSTPASS_STATS* stats_in_end;
    public FIRSTPASS_STATS* stats_in_start;
    public FIRSTPASS_STATS total_left_stats;
    public int first_pass_done;
    public int64_t bits_left;
    public int64_t clip_bits_total;
    public double avg_iiratio;
    public double modified_error_total;
    public double modified_error_used;
    public double modified_error_left;
    public double kf_intra_err_min;
    public double gf_intra_err_min;
    public int frames_to_key;
    public int maxq_max_limit;
    public int maxq_min_limit;
    public int gf_decay_rate;
    public int static_scene_max_gf_interval;
    public int kf_bits;
    public int gf_group_error_left;
    public int64_t kf_group_bits;
    public int64_t kf_group_error_left;
    public int64_t gf_group_bits;
    public int gf_bits;
    public int alt_extra_bits;
    public double est_max_qcorrection_factor;
}

internal unsafe struct VP8_COMP_rd_costs
{
    public A2<A2048<int>> mvcosts;
    public A2<A512<int>> mvsadcosts;
    public A2<A10<int>> mbmode_cost;
    public A2<A10<int>> intra_uv_mode_cost;
    public A10<A10<A10<int>>> bmode_costs;
    public fixed int inter_bmode_costs[B_MODE_COUNT];
    public A4<A8<A3<A12<int>>>> token_costs;
}
