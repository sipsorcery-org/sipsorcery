//-----------------------------------------------------------------------------
// Filename: vp9_cx_iface.cs
//
// Description: Port of:
//  - vp9/vp9_cx_iface.h
//  - vp9/vp9_cx_iface.c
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
 *  Copyright (c) 2019 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_cx_iface
{
    // ---- vp9_cx_iface.h ----

    internal static int64_t timebase_units_to_ticks(vpx_rational64_t* timestamp_ratio, int64_t n)
    {
  return n * timestamp_ratio->num / timestamp_ratio->den;
}

    internal static int64_t ticks_to_timebase_units(vpx_rational64_t* timestamp_ratio, int64_t n)
    {
  int64_t round = timestamp_ratio->num / 2;
  if (round > 0) --round;
  return (n * timestamp_ratio->den + round) / timestamp_ratio->num;
}

    // ---- vp9_cx_iface.c ----


    private static vp9_extracfg default_extra_cfg = new vp9_extracfg { cpu_used = 5, enable_auto_alt_ref = 1, noise_sensitivity = 0, sharpness = 0, static_thresh = 0, tile_columns = 6, tile_rows = 0, enable_tpl_model = 1, enable_keyframe_filtering = 0, arnr_max_frames = 7, arnr_strength = 5, min_gf_interval = 0, max_gf_interval = 0, tuning = VP8_TUNE_PSNR, cq_level = 10, rc_max_intra_bitrate_pct = 0, rc_max_inter_bitrate_pct = 0, gf_cbr_boost_pct = 0, lossless = 0, target_level = 255, frame_parallel_decoding_mode = 1, aq_mode = NO_AQ, alt_ref_aq = 0, frame_periodic_boost = 0, bit_depth = VPX_BITS_8, content = VP9E_CONTENT_DEFAULT, color_space = VPX_CS_UNKNOWN, color_range = 0, render_width = 0, render_height = 0, row_mt = 0, motion_vector_unit_test = 0, delta_q_uv = 0 };




    // Called by encoder_set_config() and encoder_encode() only. Must not be called
    // by encoder_init() because the `error` paramerer (cpi->common.error) will be
    // destroyed by vpx_codec_enc_init_ver() after encoder_init() returns an error.
    // See the "IMPORTANT" comment in vpx_codec_enc_init_ver().
    private static vpx_codec_err_t update_error_state(vp9_cx_alg_priv* ctx, vpx_internal_error_info* error)
    {
  vpx_codec_err_t res = error->error_code;

  if (res != VPX_CODEC_OK)
    ctx->@base.err_detail = ((error->has_detail) != 0) ? error->detail : null;

  return res;
}

    private static vpx_codec_err_t validate_config(vp9_cx_alg_priv* ctx, vpx_codec_enc_cfg_t* cfg, vp9_extracfg* extra_cfg)
    {
  do {                                                                        if (!(((cfg)-> g_w == ( 1) || (cfg)-> g_w > ( 1)) && (cfg)-> g_w <= ( 65536)))        do {                                   ctx->@base.err_detail = cstr("g_w out of range [1..65536]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);  // 16 bits available
  do {                                                                        if (!(((cfg)-> g_h == ( 1) || (cfg)-> g_h > ( 1)) && (cfg)-> g_h <= ( 65536)))        do {                                   ctx->@base.err_detail = cstr("g_h out of range [1..65536]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);  // 16 bits available
  do {                                                                        if (!(((cfg)-> g_timebase.den == ( 1) || (cfg)-> g_timebase.den > ( 1)) && (cfg)-> g_timebase.den <= ( 1000000000)))        do {                                   ctx->@base.err_detail = cstr("g_timebase.den out of range [1..1000000000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> g_timebase.num == ( 1) || (cfg)-> g_timebase.num > ( 1)) && (cfg)-> g_timebase.num <= ( 1000000000)))        do {                                   ctx->@base.err_detail = cstr("g_timebase.num out of range [1..1000000000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((cfg)-> g_profile <= ( 3))) do {                                   ctx->@base.err_detail = cstr("g_profile out of range [..3]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);

  do {                                                                       if (!((cfg)-> rc_max_quantizer <= ( 63))) do {                                   ctx->@base.err_detail = cstr("rc_max_quantizer out of range [..63]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_min_quantizer <= ( cfg->rc_max_quantizer))) do {                                   ctx->@base.err_detail = cstr("rc_min_quantizer out of range [..cfg->rc_max_quantizer]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                     if (((!(((extra_cfg)-> lossless) == 0)) ? 1 : 0) != (extra_cfg)-> lossless) do {                                   ctx->@base.err_detail = cstr("lossless expected boolean");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                     if (((!(((extra_cfg)-> frame_parallel_decoding_mode) == 0)) ? 1 : 0) != (extra_cfg)-> frame_parallel_decoding_mode) do {                                   ctx->@base.err_detail = cstr("frame_parallel_decoding_mode expected boolean");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> aq_mode == ( 0) || (extra_cfg)-> aq_mode > ( 0)) && (extra_cfg)-> aq_mode <= ( AQ_MODE_COUNT - 2)))        do {                                   ctx->@base.err_detail = cstr("aq_mode out of range [0..AQ_MODE_COUNT-2]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> alt_ref_aq == ( 0) || (extra_cfg)-> alt_ref_aq > ( 0)) && (extra_cfg)-> alt_ref_aq <= ( 1)))        do {                                   ctx->@base.err_detail = cstr("alt_ref_aq out of range [0..1]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> frame_periodic_boost == ( 0) || (extra_cfg)-> frame_periodic_boost > ( 0)) && (extra_cfg)-> frame_periodic_boost <= ( 1)))        do {                                   ctx->@base.err_detail = cstr("frame_periodic_boost out of range [0..1]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((cfg)-> g_threads <= ( MAX_NUM_THREADS))) do {                                   ctx->@base.err_detail = cstr("g_threads out of range [..MAX_NUM_THREADS]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> g_lag_in_frames <= ( MAX_LAG_BUFFERS))) do {                                   ctx->@base.err_detail = cstr("g_lag_in_frames out of range [..MAX_LAG_BUFFERS]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((cfg)-> rc_end_usage == ( VPX_VBR) || (cfg)-> rc_end_usage > ( VPX_VBR)) && (cfg)-> rc_end_usage <= ( VPX_Q)))        do {                                   ctx->@base.err_detail = cstr("rc_end_usage out of range [VPX_VBR..VPX_Q]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_undershoot_pct <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_undershoot_pct out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_overshoot_pct <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_overshoot_pct out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_2pass_vbr_bias_pct <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_2pass_vbr_bias_pct out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((cfg)-> rc_2pass_vbr_corpus_complexity == ( 0) || (cfg)-> rc_2pass_vbr_corpus_complexity > ( 0)) && (cfg)-> rc_2pass_vbr_corpus_complexity <= ( 10000)))        do {                                   ctx->@base.err_detail = cstr("rc_2pass_vbr_corpus_complexity out of range [0..10000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> kf_mode == ( VPX_KF_DISABLED) || (cfg)-> kf_mode > ( VPX_KF_DISABLED)) && (cfg)-> kf_mode <= ( VPX_KF_AUTO)))        do {                                   ctx->@base.err_detail = cstr("kf_mode out of range [VPX_KF_DISABLED..VPX_KF_AUTO]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                     if (((!(((cfg)-> rc_resize_allowed) == 0)) ? 1 : 0) != (cfg)-> rc_resize_allowed) do {                                   ctx->@base.err_detail = cstr("rc_resize_allowed expected boolean");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_dropframe_thresh <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_dropframe_thresh out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_resize_up_thresh <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_resize_up_thresh out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_resize_down_thresh <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_resize_down_thresh out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((cfg)-> g_pass == ( VPX_RC_ONE_PASS) || (cfg)-> g_pass > ( VPX_RC_ONE_PASS)) && (cfg)-> g_pass <= ( VPX_RC_ONE_PASS)))        do {                                   ctx->@base.err_detail = cstr("g_pass out of range [VPX_RC_ONE_PASS..VPX_RC_ONE_PASS]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> min_gf_interval == ( 0) || (extra_cfg)-> min_gf_interval > ( 0)) && (extra_cfg)-> min_gf_interval <= ( (MAX_LAG_BUFFERS - 1))))        do {                                   ctx->@base.err_detail = cstr("min_gf_interval out of range [0..(MAX_LAG_BUFFERS-1)]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> max_gf_interval == ( 0) || (extra_cfg)-> max_gf_interval > ( 0)) && (extra_cfg)-> max_gf_interval <= ( (MAX_LAG_BUFFERS - 1))))        do {                                   ctx->@base.err_detail = cstr("max_gf_interval out of range [0..(MAX_LAG_BUFFERS-1)]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  if (extra_cfg->max_gf_interval > 0) {
    do {                                                                        if (!(((extra_cfg)-> max_gf_interval == ( 2) || (extra_cfg)-> max_gf_interval > ( 2)) && (extra_cfg)-> max_gf_interval <= ( (MAX_LAG_BUFFERS - 1))))        do {                                   ctx->@base.err_detail = cstr("max_gf_interval out of range [2..(MAX_LAG_BUFFERS-1)]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  }
  if (extra_cfg->min_gf_interval > 0 && extra_cfg->max_gf_interval > 0) {
    do {                                                                        if (!(((extra_cfg)-> max_gf_interval == ( extra_cfg->min_gf_interval) || (extra_cfg)-> max_gf_interval > ( extra_cfg->min_gf_interval)) && (extra_cfg)-> max_gf_interval <= (
                (MAX_LAG_BUFFERS - 1))))        do {                                   ctx->@base.err_detail = cstr("max_gf_interval out of range [extra_cfg->min_gf_interval..(MAX_LAG_BUFFERS-1)]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  }

  // For formation of valid ARF groups lag_in _frames should be 0 or greater
  // than the max_gf_interval + 2
  if (cfg->g_lag_in_frames > 0 && extra_cfg->max_gf_interval > 0 &&
      cfg->g_lag_in_frames < extra_cfg->max_gf_interval + 2) {
    do {                                   ctx->@base.err_detail = cstr("Set lag in frames to 0 (low delay) or >= (max-gf-interval + 2)");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }

  if (cfg->rc_resize_allowed == 1) {
    do {                                                                        if (!(((cfg)-> rc_scaled_width == ( 0) || (cfg)-> rc_scaled_width > ( 0)) && (cfg)-> rc_scaled_width <= ( cfg->g_w)))        do {                                   ctx->@base.err_detail = cstr("rc_scaled_width out of range [0..cfg->g_w]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
    do {                                                                        if (!(((cfg)-> rc_scaled_height == ( 0) || (cfg)-> rc_scaled_height > ( 0)) && (cfg)-> rc_scaled_height <= ( cfg->g_h)))        do {                                   ctx->@base.err_detail = cstr("rc_scaled_height out of range [0..cfg->g_h]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  }

  do {                                                                        if (!(((cfg)-> ss_number_layers == ( 1) || (cfg)-> ss_number_layers > ( 1)) && (cfg)-> ss_number_layers <= ( VPX_SS_MAX_LAYERS)))        do {                                   ctx->@base.err_detail = cstr("ss_number_layers out of range [1..VPX_SS_MAX_LAYERS]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> ts_number_layers == ( 1) || (cfg)-> ts_number_layers > ( 1)) && (cfg)-> ts_number_layers <= ( VPX_TS_MAX_LAYERS)))        do {                                   ctx->@base.err_detail = cstr("ts_number_layers out of range [1..VPX_TS_MAX_LAYERS]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  {
    uint level = extra_cfg->target_level;
    if (level != LEVEL_1 && level != LEVEL_1_1 && level != LEVEL_2 &&
        level != LEVEL_2_1 && level != LEVEL_3 && level != LEVEL_3_1 &&
        level != LEVEL_4 && level != LEVEL_4_1 && level != LEVEL_5 &&
        level != LEVEL_5_1 && level != LEVEL_5_2 && level != LEVEL_6 &&
        level != LEVEL_6_1 && level != LEVEL_6_2 && level != LEVEL_UNKNOWN &&
        level != LEVEL_AUTO && level != LEVEL_MAX)
      do {                                   ctx->@base.err_detail = cstr("target_level is invalid");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }

  if (cfg->ss_number_layers * cfg->ts_number_layers > VPX_MAX_LAYERS)
    do {                                   ctx->@base.err_detail = cstr("ss_number_layers * ts_number_layers is out of range");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  if (cfg->ts_number_layers > 1) {
    uint sl; uint tl;
    for (sl = 1; sl < cfg->ss_number_layers; ++sl) {
      for (tl = 1; tl < cfg->ts_number_layers; ++tl) {
        int layer = ((int)((sl) * ( cfg->ts_number_layers) + ( tl)));
        if (cfg->layer_target_bitrate[layer] <
            cfg->layer_target_bitrate[layer - 1])
          do {                                   ctx->@base.err_detail = cstr("ts_target_bitrate entries are not increasing");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
      }
    }

    do {                                                                        if (!(((cfg)-> ts_rate_decimator[cfg->ts_number_layers - 1] == ( 1) || (cfg)-> ts_rate_decimator[cfg->ts_number_layers - 1] > ( 1)) && (cfg)-> ts_rate_decimator[cfg->ts_number_layers - 1] <= ( 1)))        do {                                   ctx->@base.err_detail = cstr("ts_rate_decimator[cfg->ts_number_layers-1] out of range [1..1]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
    for (tl = cfg->ts_number_layers - 2; tl > 0; --tl)
      if (cfg->ts_rate_decimator[tl - 1] != 2 * cfg->ts_rate_decimator[tl])
        do {                                   ctx->@base.err_detail = cstr("ts_rate_decimator factors are not powers of 2");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }

  // VP9 does not support a lower bound on the keyframe interval in
  // automatic keyframe placement mode.
  if (cfg->kf_mode != VPX_KF_DISABLED && cfg->kf_min_dist != cfg->kf_max_dist &&
      cfg->kf_min_dist > 0)
    do {                                   ctx->@base.err_detail = 
        cstr("kf_min_dist not supported in auto mode, use 0 or kf_max_dist instead.");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);

  do {                                                                        if (!(((extra_cfg)-> row_mt == ( 0) || (extra_cfg)-> row_mt > ( 0)) && (extra_cfg)-> row_mt <= ( 1)))        do {                                   ctx->@base.err_detail = cstr("row_mt out of range [0..1]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> motion_vector_unit_test == ( 0) || (extra_cfg)-> motion_vector_unit_test > ( 0)) && (extra_cfg)-> motion_vector_unit_test <= ( 2)))        do {                                   ctx->@base.err_detail = cstr("motion_vector_unit_test out of range [0..2]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> enable_auto_alt_ref == ( 0) || (extra_cfg)-> enable_auto_alt_ref > ( 0)) && (extra_cfg)-> enable_auto_alt_ref <= ( MAX_ARF_LAYERS)))        do {                                   ctx->@base.err_detail = cstr("enable_auto_alt_ref out of range [0..MAX_ARF_LAYERS]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> cpu_used == ( -9) || (extra_cfg)-> cpu_used > ( -9)) && (extra_cfg)-> cpu_used <= ( 9)))        do {                                   ctx->@base.err_detail = cstr("cpu_used out of range [-9..9]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((extra_cfg)-> noise_sensitivity <= ( 6))) do {                                   ctx->@base.err_detail = cstr("noise_sensitivity out of range [..6]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> tile_columns == ( 0) || (extra_cfg)-> tile_columns > ( 0)) && (extra_cfg)-> tile_columns <= ( 6)))        do {                                   ctx->@base.err_detail = cstr("tile_columns out of range [0..6]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> tile_rows == ( 0) || (extra_cfg)-> tile_rows > ( 0)) && (extra_cfg)-> tile_rows <= ( 2)))        do {                                   ctx->@base.err_detail = cstr("tile_rows out of range [0..2]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((extra_cfg)-> sharpness <= ( 7))) do {                                   ctx->@base.err_detail = cstr("sharpness out of range [..7]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> arnr_max_frames == ( 0) || (extra_cfg)-> arnr_max_frames > ( 0)) && (extra_cfg)-> arnr_max_frames <= ( 15)))        do {                                   ctx->@base.err_detail = cstr("arnr_max_frames out of range [0..15]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((extra_cfg)-> arnr_strength <= ( 6))) do {                                   ctx->@base.err_detail = cstr("arnr_strength out of range [..6]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> cq_level == ( 0) || (extra_cfg)-> cq_level > ( 0)) && (extra_cfg)-> cq_level <= ( 63)))        do {                                   ctx->@base.err_detail = cstr("cq_level out of range [0..63]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> g_bit_depth == ( VPX_BITS_8) || (cfg)-> g_bit_depth > ( VPX_BITS_8)) && (cfg)-> g_bit_depth <= ( VPX_BITS_12)))        do {                                   ctx->@base.err_detail = cstr("g_bit_depth out of range [VPX_BITS_8..VPX_BITS_12]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> g_input_bit_depth == ( 8) || (cfg)-> g_input_bit_depth > ( 8)) && (cfg)-> g_input_bit_depth <= ( 12)))        do {                                   ctx->@base.err_detail = cstr("g_input_bit_depth out of range [8..12]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> content == ( VP9E_CONTENT_DEFAULT) || (extra_cfg)-> content > ( VP9E_CONTENT_DEFAULT)) && (extra_cfg)-> content <= (
              VP9E_CONTENT_INVALID - 1)))        do {                                   ctx->@base.err_detail = cstr("content out of range [VP9E_CONTENT_DEFAULT..VP9E_CONTENT_INVALID-1]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  if (cfg->g_profile > (uint)PROFILE_1) {
    do {                                   ctx->@base.err_detail = cstr("Profile > 1 not supported in this build configuration");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }
  if (cfg->g_profile <= (uint)PROFILE_1 &&
      cfg->g_bit_depth > VPX_BITS_8) {
    do {                                   ctx->@base.err_detail = cstr("Codec high bit-depth not supported in profile < 2");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }
  if (cfg->g_profile <= (uint)PROFILE_1 && cfg->g_input_bit_depth > 8) {
    do {                                   ctx->@base.err_detail = cstr("Source high bit-depth not supported in profile < 2");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }
  if (cfg->g_profile > (uint)PROFILE_1 &&
      cfg->g_bit_depth == VPX_BITS_8) {
    do {                                   ctx->@base.err_detail = cstr("Codec bit-depth 8 not supported in profile > 1");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }
  do {                                                                        if (!(((extra_cfg)-> color_space == ( VPX_CS_UNKNOWN) || (extra_cfg)-> color_space > ( VPX_CS_UNKNOWN)) && (extra_cfg)-> color_space <= ( VPX_CS_SRGB)))        do {                                   ctx->@base.err_detail = cstr("color_space out of range [VPX_CS_UNKNOWN..VPX_CS_SRGB]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((extra_cfg)-> color_range == ( VPX_CR_STUDIO_RANGE) || (extra_cfg)-> color_range > ( VPX_CR_STUDIO_RANGE)) && (extra_cfg)-> color_range <= ( VPX_CR_FULL_RANGE)))        do {                                   ctx->@base.err_detail = cstr("color_range out of range [VPX_CR_STUDIO_RANGE..VPX_CR_FULL_RANGE]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  // The range below shall be further tuned.
  do {                                                                        if (!(((cfg)-> use_vizier_rc_params == ( 0) || (cfg)-> use_vizier_rc_params > ( 0)) && (cfg)-> use_vizier_rc_params <= ( 1)))        do {                                   ctx->@base.err_detail = cstr("use_vizier_rc_params out of range [0..1]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> active_wq_factor.den == ( 1) || (cfg)-> active_wq_factor.den > ( 1)) && (cfg)-> active_wq_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("active_wq_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> err_per_mb_factor.den == ( 1) || (cfg)-> err_per_mb_factor.den > ( 1)) && (cfg)-> err_per_mb_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("err_per_mb_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> sr_default_decay_limit.den == ( 1) || (cfg)-> sr_default_decay_limit.den > ( 1)) && (cfg)-> sr_default_decay_limit.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("sr_default_decay_limit.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> sr_diff_factor.den == ( 1) || (cfg)-> sr_diff_factor.den > ( 1)) && (cfg)-> sr_diff_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("sr_diff_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> kf_err_per_mb_factor.den == ( 1) || (cfg)-> kf_err_per_mb_factor.den > ( 1)) && (cfg)-> kf_err_per_mb_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("kf_err_per_mb_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> kf_frame_min_boost_factor.den == ( 1) || (cfg)-> kf_frame_min_boost_factor.den > ( 1)) && (cfg)-> kf_frame_min_boost_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("kf_frame_min_boost_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> kf_frame_max_boost_subs_factor.den == ( 1) || (cfg)-> kf_frame_max_boost_subs_factor.den > ( 1)) && (cfg)-> kf_frame_max_boost_subs_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("kf_frame_max_boost_subs_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> kf_max_total_boost_factor.den == ( 1) || (cfg)-> kf_max_total_boost_factor.den > ( 1)) && (cfg)-> kf_max_total_boost_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("kf_max_total_boost_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> gf_max_total_boost_factor.den == ( 1) || (cfg)-> gf_max_total_boost_factor.den > ( 1)) && (cfg)-> gf_max_total_boost_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("gf_max_total_boost_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> gf_frame_max_boost_factor.den == ( 1) || (cfg)-> gf_frame_max_boost_factor.den > ( 1)) && (cfg)-> gf_frame_max_boost_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("gf_frame_max_boost_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> zm_factor.den == ( 1) || (cfg)-> zm_factor.den > ( 1)) && (cfg)-> zm_factor.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("zm_factor.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> rd_mult_inter_qp_fac.den == ( 1) || (cfg)-> rd_mult_inter_qp_fac.den > ( 1)) && (cfg)-> rd_mult_inter_qp_fac.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("rd_mult_inter_qp_fac.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> rd_mult_arf_qp_fac.den == ( 1) || (cfg)-> rd_mult_arf_qp_fac.den > ( 1)) && (cfg)-> rd_mult_arf_qp_fac.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("rd_mult_arf_qp_fac.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> rd_mult_key_qp_fac.den == ( 1) || (cfg)-> rd_mult_key_qp_fac.den > ( 1)) && (cfg)-> rd_mult_key_qp_fac.den <= ( 1000)))        do {                                   ctx->@base.err_detail = cstr("rd_mult_key_qp_fac.den out of range [1..1000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t validate_img(vp9_cx_alg_priv* ctx, vpx_image_t* img)
    {
  switch (img->fmt) {
    case VPX_IMG_FMT_YV12:
    case VPX_IMG_FMT_I420:
    case VPX_IMG_FMT_I42016:
    case VPX_IMG_FMT_NV12: break;
    case VPX_IMG_FMT_I422:
    case VPX_IMG_FMT_I444:
    case VPX_IMG_FMT_I440:
      if (ctx->cfg.g_profile != (uint)PROFILE_1) {
        do {                                   ctx->@base.err_detail = 
            cstr("Invalid image format. I422, I444, I440 images are not supported in profile.");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
      }
      break;
    case VPX_IMG_FMT_I42216:
    case VPX_IMG_FMT_I44416:
    case VPX_IMG_FMT_I44016:
      if (ctx->cfg.g_profile != (uint)PROFILE_1 &&
          ctx->cfg.g_profile != (uint)PROFILE_3) {
        do {                                   ctx->@base.err_detail = 
            cstr("Invalid image format. 16-bit I422, I444, I440 images are not supported in profile.");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
      }
      break;
    default:
      do {                                   ctx->@base.err_detail = 
          cstr("Invalid image format. Only YV12, I420, I422, I444, I440, NV12 images are supported.");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
      break;
  }

  if (img->d_w != ctx->cfg.g_w || img->d_h != ctx->cfg.g_h)
    do {                                   ctx->@base.err_detail = cstr("Image size must match encoder init configuration size");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);

  return VPX_CODEC_OK;
}

    private static int get_image_bps(vpx_image_t* img)
    {
  switch (img->fmt) {
    case VPX_IMG_FMT_YV12:
    case VPX_IMG_FMT_NV12:
    case VPX_IMG_FMT_I420: return 12;
    case VPX_IMG_FMT_I422: return 16;
    case VPX_IMG_FMT_I444: return 24;
    case VPX_IMG_FMT_I440: return 16;
    case VPX_IMG_FMT_I42016: return 24;
    case VPX_IMG_FMT_I42216: return 32;
    case VPX_IMG_FMT_I44416: return 48;
    case VPX_IMG_FMT_I44016: return 32;
    default: Debug.Assert(false, "Invalid image format"); break;
  }
  return 0;
}

    // Modify the encoder config for the target level.
    private static void config_target_level(VP9EncoderConfig* oxcf)
    {
  double max_average_bitrate;  // in bits per second
  int max_over_shoot_pct;
  int target_level_index = get_level_index((int)(oxcf->target_level));

  ;
  Debug.Assert(target_level_index >= 0);
  Debug.Assert(target_level_index < VP9_LEVELS);

  // Maximum target bit-rate is level_limit * 80%.
  max_average_bitrate =
      vp9_level_defs[target_level_index].average_bitrate * 800.0;
  if ((double)oxcf->target_bandwidth > max_average_bitrate)
    oxcf->target_bandwidth = (int64_t)(max_average_bitrate);
  if (oxcf->ss_number_layers == 1 && oxcf->pass != 0)
    oxcf->ss_target_bitrate[0] = (int)oxcf->target_bandwidth;

  // Adjust max over-shoot percentage.
  max_over_shoot_pct =
      (int)((max_average_bitrate * 1.10 - (double)oxcf->target_bandwidth) *
            100 / (double)(oxcf->target_bandwidth));
  if (oxcf->over_shoot_pct > max_over_shoot_pct)
    oxcf->over_shoot_pct = max_over_shoot_pct;

  // Adjust worst allowed quantizer.
  oxcf->worst_allowed_q = vp9_quantizer_to_qindex(63);

  // Adjust minimum art-ref distance.
  // min_gf_interval should be no less than min_altref_distance + 1,
  // as the encoder may produce bitstream with alt-ref distance being
  // min_gf_interval - 1.
  if (oxcf->min_gf_interval <=
      (int)vp9_level_defs[target_level_index].min_altref_distance) {
    oxcf->min_gf_interval =
        (int)vp9_level_defs[target_level_index].min_altref_distance + 1;
    // If oxcf->max_gf_interval == 0, it will be assigned with a default value
    // in vp9_rc_set_gf_interval_range().
    if (oxcf->max_gf_interval != 0) {
      oxcf->max_gf_interval =
          VPXMAX(oxcf->max_gf_interval, oxcf->min_gf_interval);
    }
  }

  // Adjust maximum column tiles.
  if (vp9_level_defs[target_level_index].max_col_tiles <
      (1 << oxcf->tile_columns)) {
    while (oxcf->tile_columns > 0 &&
           vp9_level_defs[target_level_index].max_col_tiles <
               (1 << oxcf->tile_columns))
      --oxcf->tile_columns;
  }
}

    private static vpx_rational64_t get_g_timebase_in_ts(vpx_rational_t g_timebase)
    {
  vpx_rational64_t g_timebase_in_ts;
  g_timebase_in_ts.den = g_timebase.den;
  g_timebase_in_ts.num = g_timebase.num;
  g_timebase_in_ts.num *= TICKS_PER_SEC;
  reduce_ratio(&g_timebase_in_ts);
  return g_timebase_in_ts;
}

    private static vpx_codec_err_t set_encoder_config(VP9EncoderConfig* oxcf, vpx_codec_enc_cfg_t* cfg, vp9_extracfg* extra_cfg)
    {
  int sl; int tl;
  uint raw_target_rate;
  oxcf->profile = (int)(cfg->g_profile);
  oxcf->max_threads = (int)cfg->g_threads;
  oxcf->width = (int)(cfg->g_w);
  oxcf->height = (int)(cfg->g_h);
  oxcf->bit_depth = cfg->g_bit_depth;
  oxcf->input_bit_depth = cfg->g_input_bit_depth;
  // TODO(angiebird): Figure out if we can just use g_timebase to indicate the
  // inverse of framerate
  // guess a frame rate if out of whack, use 30
  oxcf->init_framerate = (double)cfg->g_timebase.den / cfg->g_timebase.num;
  if (oxcf->init_framerate > 180) oxcf->init_framerate = 30;
  oxcf->g_timebase = cfg->g_timebase;
  oxcf->g_timebase_in_ts = get_g_timebase_in_ts(oxcf->g_timebase);

  oxcf->mode = GOOD;

  switch (cfg->g_pass) {
    case VPX_RC_ONE_PASS: oxcf->pass = 0; break;
    case VPX_RC_FIRST_PASS: oxcf->pass = 1; break;
    case VPX_RC_LAST_PASS: oxcf->pass = 2; break;
  }

  oxcf->lag_in_frames =
      (int)(cfg->g_pass == VPX_RC_FIRST_PASS ? 0 : cfg->g_lag_in_frames);
  oxcf->rc_mode = cfg->rc_end_usage;

  raw_target_rate =
      (uint)((int64_t)oxcf->width * oxcf->height * oxcf->bit_depth * 3 *
                     oxcf->init_framerate / 1000);
  // Cap target bitrate to raw rate or 1000Mbps, whichever is less
  cfg->rc_target_bitrate =
      VPXMIN(VPXMIN(raw_target_rate, cfg->rc_target_bitrate), 1000000);

  // Convert target bandwidth from Kbit/s to Bit/s
  oxcf->target_bandwidth = 1000 * (int64_t)cfg->rc_target_bitrate;
  oxcf->rc_max_intra_bitrate_pct = extra_cfg->rc_max_intra_bitrate_pct;
  oxcf->rc_max_inter_bitrate_pct = extra_cfg->rc_max_inter_bitrate_pct;
  oxcf->gf_cbr_boost_pct = extra_cfg->gf_cbr_boost_pct;

  oxcf->best_allowed_q =
      ((extra_cfg->lossless) != 0) ? 0 : vp9_quantizer_to_qindex((int)(cfg->rc_min_quantizer));
  oxcf->worst_allowed_q =
      ((extra_cfg->lossless) != 0) ? 0 : vp9_quantizer_to_qindex((int)(cfg->rc_max_quantizer));
  oxcf->cq_level = vp9_quantizer_to_qindex((int)(extra_cfg->cq_level));
  oxcf->fixed_q = -1;

  oxcf->under_shoot_pct = (int)(cfg->rc_undershoot_pct);
  oxcf->over_shoot_pct = (int)(cfg->rc_overshoot_pct);

  oxcf->scaled_frame_width = (int)(cfg->rc_scaled_width);
  oxcf->scaled_frame_height = (int)(cfg->rc_scaled_height);
  if (cfg->rc_resize_allowed == 1) {
    oxcf->resize_mode =
        (oxcf->scaled_frame_width == 0 || oxcf->scaled_frame_height == 0)
            ? RESIZE_DYNAMIC
            : RESIZE_FIXED;
  } else {
    oxcf->resize_mode = RESIZE_NONE;
  }

  oxcf->maximum_buffer_size_ms = cfg->rc_buf_sz;
  oxcf->starting_buffer_level_ms = cfg->rc_buf_initial_sz;
  oxcf->optimal_buffer_level_ms = cfg->rc_buf_optimal_sz;

  oxcf->drop_frames_water_mark = (int)(cfg->rc_dropframe_thresh);

  oxcf->two_pass_vbrbias = (int)(cfg->rc_2pass_vbr_bias_pct);
  oxcf->two_pass_vbrmin_section = (int)(cfg->rc_2pass_vbr_minsection_pct);
  oxcf->two_pass_vbrmax_section = (int)(cfg->rc_2pass_vbr_maxsection_pct);
  oxcf->vbr_corpus_complexity = (int)(cfg->rc_2pass_vbr_corpus_complexity);

  oxcf->auto_key =
      ((cfg->kf_mode == VPX_KF_AUTO && cfg->kf_min_dist != cfg->kf_max_dist) ? 1 : 0);

  oxcf->key_freq = (int)(cfg->kf_max_dist);

  oxcf->speed = abs(extra_cfg->cpu_used);
  oxcf->encode_breakout = (int)(extra_cfg->static_thresh);
  oxcf->enable_auto_arf = (int)(extra_cfg->enable_auto_alt_ref);
  if (oxcf->bit_depth == VPX_BITS_8) {
    oxcf->noise_sensitivity = (int)(extra_cfg->noise_sensitivity);
  } else {
    // Disable denoiser for high bitdepth since vp9_denoiser_filter only works
    // for 8 bits.
    oxcf->noise_sensitivity = 0;
  }
  oxcf->sharpness = (int)(extra_cfg->sharpness);

  vp9_set_first_pass_stats(oxcf, &cfg->rc_twopass_stats_in);

  oxcf->color_space = extra_cfg->color_space;
  oxcf->color_range = extra_cfg->color_range;
  oxcf->render_width = extra_cfg->render_width;
  oxcf->render_height = extra_cfg->render_height;
  oxcf->arnr_max_frames = (int)(extra_cfg->arnr_max_frames);
  oxcf->arnr_strength = (int)(extra_cfg->arnr_strength);
  oxcf->min_gf_interval = (int)(extra_cfg->min_gf_interval);
  oxcf->max_gf_interval = (int)(extra_cfg->max_gf_interval);

  oxcf->tuning = extra_cfg->tuning;
  oxcf->content = extra_cfg->content;

  oxcf->tile_columns = (int)(extra_cfg->tile_columns);

  oxcf->enable_tpl_model = (int)(extra_cfg->enable_tpl_model);

  oxcf->enable_keyframe_filtering = (int)(extra_cfg->enable_keyframe_filtering);

  // TODO(yunqing): The dependencies between row tiles cause error in multi-
  // threaded encoding. For now, tile_rows is forced to be 0 in this case.
  // The further fix can be done by adding synchronizations after a tile row
  // is encoded. But this will hurt multi-threaded encoder performance. So,
  // it is recommended to use tile-rows=0 while encoding with threads > 1.
  if (oxcf->max_threads > 1 && oxcf->tile_columns > 0)
    oxcf->tile_rows = 0;
  else
    oxcf->tile_rows = (int)(extra_cfg->tile_rows);

  oxcf->error_resilient_mode = cfg->g_error_resilient;
  oxcf->frame_parallel_decoding_mode = extra_cfg->frame_parallel_decoding_mode;

  oxcf->aq_mode = extra_cfg->aq_mode;
  oxcf->alt_ref_aq = extra_cfg->alt_ref_aq;

  oxcf->frame_periodic_boost = (int)(extra_cfg->frame_periodic_boost);

  oxcf->ss_number_layers = (int)(cfg->ss_number_layers);
  oxcf->ts_number_layers = (int)(cfg->ts_number_layers);
  oxcf->temporal_layering_mode =
      (vp9e_temporal_layering_mode)cfg->temporal_layering_mode;

  oxcf->target_level = extra_cfg->target_level;

  oxcf->row_mt = (int)(extra_cfg->row_mt);
  oxcf->motion_vector_unit_test = extra_cfg->motion_vector_unit_test;

  oxcf->delta_q_uv = extra_cfg->delta_q_uv;

  for (sl = 0; sl < oxcf->ss_number_layers; ++sl) {
    for (tl = 0; tl < oxcf->ts_number_layers; ++tl) {
      int layer = sl * oxcf->ts_number_layers + tl;
      if (cfg->layer_target_bitrate[layer] > INT_MAX / 1000)
        oxcf->layer_target_bitrate[layer] = INT_MAX;
      else
        oxcf->layer_target_bitrate[layer] =
            (int)(1000 * cfg->layer_target_bitrate[layer]);
    }
  }
  if (oxcf->ss_number_layers == 1 && oxcf->pass != 0) {
    oxcf->ss_target_bitrate[0] = (int)oxcf->target_bandwidth;
  }
  if (oxcf->ts_number_layers > 1) {
    for (tl = 0; tl < VPX_TS_MAX_LAYERS; ++tl) {
      oxcf->ts_rate_decimator[tl] =
          (int)(((cfg->ts_rate_decimator[tl]) != 0) ? cfg->ts_rate_decimator[tl] : 1);
    }
  } else if (oxcf->ts_number_layers == 1) {
    oxcf->ts_rate_decimator[0] = 1;
  }

  if (get_level_index((int)(oxcf->target_level)) >= 0) config_target_level(oxcf);
  oxcf->use_simple_encode_api = 0;
  // vp9_dump_encoder_config(oxcf, stderr);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t set_twopass_params_from_config(vpx_codec_enc_cfg_t* cfg, VP9_COMP* cpi)
    {
  if ((cfg->use_vizier_rc_params) == 0) return VPX_CODEC_OK;
  if (cpi == null) return VPX_CODEC_ERROR;

  cpi->twopass.use_vizier_rc_params = cfg->use_vizier_rc_params;

  // The values set here are factors that will be applied to default values
  // to get the final value used in the two pass code. Hence 1.0 will
  // match the default behaviour when not using passed in values.
  // We also apply limits here to prevent the user from applying settings
  // that make no sense.
  cpi->twopass.active_wq_factor =
      (double)cfg->active_wq_factor.num / (double)cfg->active_wq_factor.den;
  if (cpi->twopass.active_wq_factor < 0.25)
    cpi->twopass.active_wq_factor = 0.25;
  else if (cpi->twopass.active_wq_factor > 16.0)
    cpi->twopass.active_wq_factor = 16.0;

  cpi->twopass.err_per_mb =
      (double)cfg->err_per_mb_factor.num / (double)cfg->err_per_mb_factor.den;
  if (cpi->twopass.err_per_mb < 0.25)
    cpi->twopass.err_per_mb = 0.25;
  else if (cpi->twopass.err_per_mb > 4.0)
    cpi->twopass.err_per_mb = 4.0;

  cpi->twopass.sr_default_decay_limit =
      (double)cfg->sr_default_decay_limit.num /
      (double)cfg->sr_default_decay_limit.den;
  if (cpi->twopass.sr_default_decay_limit < 0.25)
    cpi->twopass.sr_default_decay_limit = 0.25;
  // If the default changes this will need to change.
  else if (cpi->twopass.sr_default_decay_limit > 1.33)
    cpi->twopass.sr_default_decay_limit = 1.33;

  cpi->twopass.sr_diff_factor =
      (double)cfg->sr_diff_factor.num / (double)cfg->sr_diff_factor.den;
  if (cpi->twopass.sr_diff_factor < 0.25)
    cpi->twopass.sr_diff_factor = 0.25;
  else if (cpi->twopass.sr_diff_factor > 4.0)
    cpi->twopass.sr_diff_factor = 4.0;

  cpi->twopass.kf_err_per_mb = (double)cfg->kf_err_per_mb_factor.num /
                               (double)cfg->kf_err_per_mb_factor.den;
  if (cpi->twopass.kf_err_per_mb < 0.25)
    cpi->twopass.kf_err_per_mb = 0.25;
  else if (cpi->twopass.kf_err_per_mb > 4.0)
    cpi->twopass.kf_err_per_mb = 4.0;

  cpi->twopass.kf_frame_min_boost = (double)cfg->kf_frame_min_boost_factor.num /
                                    (double)cfg->kf_frame_min_boost_factor.den;
  if (cpi->twopass.kf_frame_min_boost < 0.25)
    cpi->twopass.kf_frame_min_boost = 0.25;
  else if (cpi->twopass.kf_frame_min_boost > 4.0)
    cpi->twopass.kf_frame_min_boost = 4.0;

  cpi->twopass.kf_frame_max_boost_first =
      (double)cfg->kf_frame_max_boost_first_factor.num /
      (double)cfg->kf_frame_max_boost_first_factor.den;
  if (cpi->twopass.kf_frame_max_boost_first < 0.25)
    cpi->twopass.kf_frame_max_boost_first = 0.25;
  else if (cpi->twopass.kf_frame_max_boost_first > 4.0)
    cpi->twopass.kf_frame_max_boost_first = 4.0;

  cpi->twopass.kf_frame_max_boost_subs =
      (double)cfg->kf_frame_max_boost_subs_factor.num /
      (double)cfg->kf_frame_max_boost_subs_factor.den;
  if (cpi->twopass.kf_frame_max_boost_subs < 0.25)
    cpi->twopass.kf_frame_max_boost_subs = 0.25;
  else if (cpi->twopass.kf_frame_max_boost_subs > 4.0)
    cpi->twopass.kf_frame_max_boost_subs = 4.0;

  cpi->twopass.kf_max_total_boost = (double)cfg->kf_max_total_boost_factor.num /
                                    (double)cfg->kf_max_total_boost_factor.den;
  if (cpi->twopass.kf_max_total_boost < 0.25)
    cpi->twopass.kf_max_total_boost = 0.25;
  else if (cpi->twopass.kf_max_total_boost > 4.0)
    cpi->twopass.kf_max_total_boost = 4.0;

  cpi->twopass.gf_max_total_boost = (double)cfg->gf_max_total_boost_factor.num /
                                    (double)cfg->gf_max_total_boost_factor.den;
  if (cpi->twopass.gf_max_total_boost < 0.25)
    cpi->twopass.gf_max_total_boost = 0.25;
  else if (cpi->twopass.gf_max_total_boost > 4.0)
    cpi->twopass.gf_max_total_boost = 4.0;

  cpi->twopass.gf_frame_max_boost = (double)cfg->gf_frame_max_boost_factor.num /
                                    (double)cfg->gf_frame_max_boost_factor.den;
  if (cpi->twopass.gf_frame_max_boost < 0.25)
    cpi->twopass.gf_frame_max_boost = 0.25;
  else if (cpi->twopass.gf_frame_max_boost > 4.0)
    cpi->twopass.gf_frame_max_boost = 4.0;

  cpi->twopass.zm_factor =
      (double)cfg->zm_factor.num / (double)cfg->zm_factor.den;
  if (cpi->twopass.zm_factor < 0.25)
    cpi->twopass.zm_factor = 0.25;
  else if (cpi->twopass.zm_factor > 2.0)
    cpi->twopass.zm_factor = 2.0;

  cpi->rd_ctrl.rd_mult_inter_qp_fac = (double)cfg->rd_mult_inter_qp_fac.num /
                                      (double)cfg->rd_mult_inter_qp_fac.den;
  if (cpi->rd_ctrl.rd_mult_inter_qp_fac < 0.25)
    cpi->rd_ctrl.rd_mult_inter_qp_fac = 0.25;
  else if (cpi->rd_ctrl.rd_mult_inter_qp_fac > 4.0)
    cpi->rd_ctrl.rd_mult_inter_qp_fac = 4.0;

  cpi->rd_ctrl.rd_mult_arf_qp_fac =
      (double)cfg->rd_mult_arf_qp_fac.num / (double)cfg->rd_mult_arf_qp_fac.den;
  if (cpi->rd_ctrl.rd_mult_arf_qp_fac < 0.25)
    cpi->rd_ctrl.rd_mult_arf_qp_fac = 0.25;
  else if (cpi->rd_ctrl.rd_mult_arf_qp_fac > 4.0)
    cpi->rd_ctrl.rd_mult_arf_qp_fac = 4.0;

  cpi->rd_ctrl.rd_mult_key_qp_fac =
      (double)cfg->rd_mult_key_qp_fac.num / (double)cfg->rd_mult_key_qp_fac.den;
  if (cpi->rd_ctrl.rd_mult_key_qp_fac < 0.25)
    cpi->rd_ctrl.rd_mult_key_qp_fac = 0.25;
  else if (cpi->rd_ctrl.rd_mult_key_qp_fac > 4.0)
    cpi->rd_ctrl.rd_mult_key_qp_fac = 4.0;

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t encoder_set_config(vp9_cx_alg_priv* ctx, vpx_codec_enc_cfg_t* cfg)
    {
  vpx_codec_err_t res;
  int force_key = 0;

  if (cfg->g_w != ctx->cfg.g_w || cfg->g_h != ctx->cfg.g_h) {
    if (cfg->g_lag_in_frames > 1 || cfg->g_pass != VPX_RC_ONE_PASS)
      do {                                   ctx->@base.err_detail = cstr("Cannot change width or height after initialization");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
    // Note: function encoder_set_config() is allowed to be called multiple
    // times. However, when the original frame width or height is less than two
    // times of the new frame width or height, a forced key frame should be
    // used (for the case of single spatial layer, since otherwise a previous
    //  encoded frame at a lower layer may be the desired reference). To make
    //  sure the correct detection of a forced key frame, we need
    // to update the frame width and height only when the actual encoding is
    // performed. cpi->last_coded_width and cpi->last_coded_height are used to
    // track the actual coded frame size.
    if ((((ctx->cpi->last_coded_width) != 0) && ((ctx->cpi->last_coded_height) != 0) &&
         (((valid_ref_frame_size(ctx->cpi->last_coded_width,
                                ctx->cpi->last_coded_height, (int)(cfg->g_w),
                                (int)(cfg->g_h))) == 0) &&
          ctx->cpi->svc.number_spatial_layers == 1)) ||
        (((ctx->cpi->initial_width) != 0) && (int)cfg->g_w > ctx->cpi->initial_width) ||
        (((ctx->cpi->initial_height) != 0) &&
         (int)cfg->g_h > ctx->cpi->initial_height)) {
      force_key = 1;
    }
  }

  // Prevent increasing lag_in_frames. This check is stricter than it needs
  // to be -- the limit is not increasing past the first lag_in_frames
  // value, but we don't track the initial config, only the last successful
  // config.
  if (cfg->g_lag_in_frames > ctx->cfg.g_lag_in_frames)
    do {                                   ctx->@base.err_detail = cstr("Cannot increase lag_in_frames");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);

  res = validate_config(ctx, cfg, &ctx->extra_cfg);
  if (res != VPX_CODEC_OK) return res;

  try
  {
  ctx->cpi->common.error.setjmp = 1;

  ctx->cfg = *cfg;
  set_encoder_config(&ctx->oxcf, &ctx->cfg, &ctx->extra_cfg);
  set_twopass_params_from_config(&ctx->cfg, ctx->cpi);
  // On profile change, request a key frame
  force_key |= ((ctx->cpi->common.profile != ctx->oxcf.profile) ? 1 : 0);
  vp9_change_config(ctx->cpi, &ctx->oxcf);

  if (force_key != 0) ctx->next_frame_flags |= VPX_EFLAG_FORCE_KF;

  ctx->cpi->common.error.setjmp = 0;
  return VPX_CODEC_OK;
  }
  catch (VpxInternalError e) when (e.Info == &ctx->cpi->common.error)
  {
    vpx_codec_err_t codec_err = update_error_state(ctx, &ctx->cpi->common.error);
    ctx->cpi->common.error.setjmp = 0;
    ;
    Debug.Assert(codec_err != VPX_CODEC_OK);
    return codec_err;
  }
}

    private static vpx_codec_err_t ctrl_get_quantizer(vp9_cx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return VPX_CODEC_INVALID_PARAM;
  *arg = vp9_get_quantizer(ctx->cpi);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_get_quantizer64(vp9_cx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return VPX_CODEC_INVALID_PARAM;
  *arg = vp9_qindex_to_quantizer(vp9_get_quantizer(ctx->cpi));
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_get_quantizer_svc_layers(vp9_cx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  int i;
  if (arg == null) return VPX_CODEC_INVALID_PARAM;
  for (i = 0; i < VPX_SS_MAX_LAYERS; i++) {
    arg[i] = ctx->cpi->svc.base_qindex[i];
  }
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_get_loopfilter_level(vp9_cx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return VPX_CODEC_INVALID_PARAM;
  *arg = ctx->cpi->common.lf.filter_level;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t update_extra_cfg(vp9_cx_alg_priv* ctx, vp9_extracfg* extra_cfg)
    {
  vpx_codec_err_t res = validate_config(ctx, &ctx->cfg, extra_cfg);
  if (res == VPX_CODEC_OK) {
    ctx->extra_cfg = *extra_cfg;
    set_encoder_config(&ctx->oxcf, &ctx->cfg, &ctx->extra_cfg);
    set_twopass_params_from_config(&ctx->cfg, ctx->cpi);
    vp9_change_config(ctx->cpi, &ctx->oxcf);
  }
  return res;
}

    private static vpx_codec_err_t ctrl_set_cpuused(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  // Use fastest speed setting (speed 9 or -9) if it's set beyond the range.
  extra_cfg.cpu_used = ((int)args);
  extra_cfg.cpu_used = VPXMIN(9, extra_cfg.cpu_used);
  extra_cfg.cpu_used = VPXMAX(-9, extra_cfg.cpu_used);
  if (extra_cfg.cpu_used > -5 && extra_cfg.cpu_used < 5)
    extra_cfg.cpu_used = (extra_cfg.cpu_used > 0) ? 5 : -5;
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_enable_auto_alt_ref(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.enable_auto_alt_ref = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_noise_sensitivity(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.noise_sensitivity = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_sharpness(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.sharpness = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_static_thresh(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.static_thresh = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_tile_columns(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.tile_columns = ((uint)((int)args));
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_tile_rows(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.tile_rows = ((uint)((int)args));
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_tpl_model(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.enable_tpl_model = ((uint)((int)args));
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_keyframe_filtering(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.enable_keyframe_filtering =
      ((uint)((int)args));
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_arnr_max_frames(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.arnr_max_frames = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_arnr_strength(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.arnr_strength = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_arnr_type(vp9_cx_alg_priv* ctx, va_list args)
    {
  _ = ctx;
  _ = args;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_tuning(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.tuning = ((int)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_cq_level(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.cq_level = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_rc_max_intra_bitrate_pct(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.rc_max_intra_bitrate_pct =
      ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_rc_max_inter_bitrate_pct(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.rc_max_inter_bitrate_pct =
      ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_rc_gf_cbr_boost_pct(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.gf_cbr_boost_pct = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_lossless(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.lossless = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_frame_parallel_decoding_mode(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.frame_parallel_decoding_mode =
      ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_aq_mode(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.aq_mode = ((int)((uint)args));
  if ((ctx->cpi->fixed_qp_onepass) != 0) extra_cfg.aq_mode = 0;
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_alt_ref_aq(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.alt_ref_aq = ((int)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_min_gf_interval(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.min_gf_interval = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_max_gf_interval(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.max_gf_interval = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_frame_periodic_boost(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.frame_periodic_boost = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_target_level(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.target_level = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_row_mt(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.row_mt = ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_rtc_external_ratectrl(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  uint data = ((uint)args);
  if (data != 0) {
    cpi->compute_frame_low_motion_onepass = 0;
    cpi->rc.constrain_gf_key_freq_onepass_vbr = 0;
    cpi->cyclic_refresh->content_mode = 0;
    cpi->disable_scene_detection_rtc_ratectrl = 1;
  }
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_enable_motion_vector_unit_test(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.motion_vector_unit_test =
      ((uint)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_get_level(vp9_cx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return VPX_CODEC_INVALID_PARAM;
  *arg = (int)vp9_get_level(&ctx->cpi->level_info.level_spec);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t encoder_init(vpx_codec_ctx_t* ctx, vpx_codec_priv_enc_mr_cfg_t* data)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;
  _ = data;

  if (ctx->priv == null) {
    vp9_cx_alg_priv* priv = (vp9_cx_alg_priv*)(vpx_calloc(1, sizeof(vp9_cx_alg_priv)));
    if (priv == null) return VPX_CODEC_MEM_ERROR;

    ctx->priv = (vpx_codec_priv_t *)priv;
    ctx->priv->init_flags = ctx->init_flags;
    ctx->priv->enc.total_encoders = 1;
    priv->buffer_pool = (BufferPool *)vpx_calloc(1, sizeof(BufferPool));
    if (priv->buffer_pool == null) return VPX_CODEC_MEM_ERROR;

    if ((ctx->config.enc) != null) {
      // Update the reference to the config structure to an internal copy.
      priv->cfg = *ctx->config.enc;
      ctx->config.enc = &priv->cfg;
    }

    priv->extra_cfg = default_extra_cfg;
    vp9_initialize_enc();

    res = validate_config(priv, &priv->cfg, &priv->extra_cfg);

    if (res == VPX_CODEC_OK) {
      priv->pts_offset_initialized = 0;
      priv->global_header_subsampling = -1;
      set_encoder_config(&priv->oxcf, &priv->cfg, &priv->extra_cfg);
      priv->cpi = vp9_create_compressor(&priv->oxcf, priv->buffer_pool);
      if (priv->cpi == null) res = VPX_CODEC_MEM_ERROR;
      set_twopass_params_from_config(&priv->cfg, priv->cpi);
    }
  }

  return res;
}

    private static vpx_codec_err_t encoder_destroy(vp9_cx_alg_priv* ctx)
    {
  free(ctx->cx_data);
  free(ctx->global_headers.buf);
  vp9_remove_compressor(ctx->cpi);
  vpx_free(ctx->buffer_pool);
  vpx_free(ctx);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t pick_quickcompress_mode(vp9_cx_alg_priv* ctx, uint duration, vpx_enc_deadline_t deadline)
    {
  MODE new_mode = BEST;

  _ = duration;
  deadline = VPX_DL_REALTIME;

  if (deadline == VPX_DL_REALTIME) {
    ctx->oxcf.pass = 0;
    new_mode = REALTIME;
  }

  if (ctx->oxcf.mode != new_mode) {
    ctx->oxcf.mode = new_mode;
    vp9_change_config(ctx->cpi, &ctx->oxcf);
  }
  return VPX_CODEC_OK;
}

    // Turn on to test if supplemental superframe data breaks decoding
    // #define TEST_SUPPLEMENTAL_SUPERFRAME_DATA
    private static int write_superframe_index(vp9_cx_alg_priv* ctx)
    {
  uint8_t marker = 0xc0;
  uint mask;
  int mag; int index_sz;

  Debug.Assert((ctx->pending_frame_count) != 0);
  Debug.Assert(ctx->pending_frame_count <= 8);

  // Add the number of frames to the marker byte
  marker |= unchecked((byte)(ctx->pending_frame_count - 1));

  // Choose the magnitude
  for (mag = 0, mask = 0xff; mag < 4; mag++) {
    if (ctx->pending_frame_magnitude < mask) break;
    mask <<= 8;
    mask |= 0xff;
  }
  marker |= unchecked((byte)(mag << 3));

  // Write the index
  index_sz = 2 + (mag + 1) * ctx->pending_frame_count;
  if (ctx->pending_cx_data_sz + (nuint)index_sz < ctx->cx_data_sz) {
    uint8_t* x = ctx->pending_cx_data + ctx->pending_cx_data_sz;
    int i; int j;

    *x++ = marker;
    for (i = 0; i < ctx->pending_frame_count; i++) {
      uint this_sz = (uint)ctx->pending_frame_sizes[i];

      for (j = 0; j <= mag; j++) {
        *x++ = (byte)(this_sz & 0xff);
        this_sz >>= 8;
      }
    }
    *x++ = marker;
    ctx->pending_cx_data_sz += unchecked((nuint)index_sz);
  }
  return index_sz;
}

    private static vpx_codec_frame_flags_t get_frame_pkt_flags(VP9_COMP* cpi, uint lib_flags)
    {
  vpx_codec_frame_flags_t flags = lib_flags << 16;

  if (((lib_flags & FRAMEFLAGS_KEY) != 0) ||
      (((cpi->use_svc) != 0) && ((cpi->svc
                           .layer_context[cpi->svc.spatial_layer_id *
                                              cpi->svc.number_temporal_layers +
                                          cpi->svc.temporal_layer_id]
                           .is_key_frame) != 0)))
    flags |= VPX_FRAME_IS_KEY;

  if ((cpi->common.show_frame) == 0) {
    flags |= VPX_FRAME_IS_INVISIBLE;
  }

  if ((cpi->droppable) != 0) flags |= VPX_FRAME_IS_DROPPABLE;

  return flags;
}

    private static vpx_codec_cx_pkt_t get_psnr_pkt(PSNR_STATS* psnr)
    {
  vpx_codec_cx_pkt_t pkt; Unsafe.SkipInit(out pkt);
  pkt.kind = VPX_CODEC_PSNR_PKT;
  pkt.data.psnr = *psnr;
  return pkt;
}

    internal const size_t kMinCompressedSize = 8192;
    private static vpx_codec_err_t encoder_encode(vp9_cx_alg_priv* ctx, vpx_image_t* img, vpx_codec_pts_t pts_val, uint duration, vpx_enc_frame_flags_t enc_flags, vpx_enc_deadline_t deadline)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;
  vpx_enc_frame_flags_t flags = enc_flags;
  vpx_codec_pts_t pts = pts_val;
  VP9_COMP* cpi = ctx->cpi;
  vpx_rational64_t* timebase_in_ts = &ctx->oxcf.g_timebase_in_ts;
  size_t data_sz;
  vpx_codec_cx_pkt_t pkt;
  memset(&pkt, 0, sizeof(vpx_codec_cx_pkt_t));

  if (cpi == null) return VPX_CODEC_INVALID_PARAM;

  cpi->last_coded_width = ctx->oxcf.width;
  cpi->last_coded_height = ctx->oxcf.height;

  if (img != null) {
    res = validate_img(ctx, img);
    if (res == VPX_CODEC_OK) {
      // There's no codec control for multiple alt-refs so check the encoder
      // instance for its status to determine the compressed data size.
      data_sz = (nuint)(ctx->cfg.g_w * ctx->cfg.g_h * get_image_bps(img) / 8 *
                (((cpi->multi_layer_arf) != 0) ? 8 : 2));
      if (data_sz < kMinCompressedSize) data_sz = kMinCompressedSize;
      if (ctx->cx_data == null || ctx->cx_data_sz < data_sz) {
        ctx->cx_data_sz = data_sz;
        free(ctx->cx_data);
        ctx->cx_data = (byte *)malloc(ctx->cx_data_sz);
        if (ctx->cx_data == null) {
          return VPX_CODEC_MEM_ERROR;
        }
      }

      int chroma_subsampling = -1;
      if ((img->fmt & VPX_IMG_FMT_I420) == VPX_IMG_FMT_I420 ||
          (img->fmt & VPX_IMG_FMT_NV12) == VPX_IMG_FMT_NV12 ||
          (img->fmt & VPX_IMG_FMT_YV12) == VPX_IMG_FMT_YV12) {
        chroma_subsampling = 1;  // matches default for Codec Parameter String
      } else if ((img->fmt & VPX_IMG_FMT_I422) == VPX_IMG_FMT_I422) {
        chroma_subsampling = 2;
      } else if ((img->fmt & VPX_IMG_FMT_I444) == VPX_IMG_FMT_I444) {
        chroma_subsampling = 3;
      }
      if (chroma_subsampling > ctx->global_header_subsampling) {
        ctx->global_header_subsampling = chroma_subsampling;
      }
    }
  }

  res = pick_quickcompress_mode(ctx, duration, deadline);
  if (res != VPX_CODEC_OK) {
    return res;
  }
  ctx->pkt_list.alloc.head.cnt = 0;
  ctx->pkt_list.alloc.head.max = 256;   // vpx_codec_pkt_list_init: NELEMENTS(alloc.pkts)

  // Handle Flags
  if ((((flags & VP8_EFLAG_NO_UPD_GF) != 0) && ((flags & VP8_EFLAG_FORCE_GF) != 0)) ||
      (((flags & VP8_EFLAG_NO_UPD_ARF) != 0) && ((flags & VP8_EFLAG_FORCE_ARF) != 0))) {
    ctx->@base.err_detail = cstr("Conflicting flags.");
    return VPX_CODEC_INVALID_PARAM;
  }

  try
  {
  cpi->common.error.setjmp = 1;

  if (res == VPX_CODEC_OK) vp9_apply_encoding_flags(cpi, flags);

  // Handle fixed keyframe intervals
  if (ctx->cfg.kf_mode == VPX_KF_AUTO &&
      ctx->cfg.kf_min_dist == ctx->cfg.kf_max_dist) {
    if (++ctx->fixed_kf_cntr > ctx->cfg.kf_min_dist) {
      flags |= VPX_EFLAG_FORCE_KF;
      ctx->fixed_kf_cntr = 1;
    }
  }

  if (res == VPX_CODEC_OK) {
    uint lib_flags = 0;
    size_t size; size_t cx_data_sz;
    byte* cx_data;

    // Set up internal flags
    if ((ctx->@base.init_flags & VPX_CODEC_USE_PSNR) != 0) cpi->b_calculate_psnr = 1;

    if (img != null) {
      YV12_BUFFER_CONFIG sd;

      if ((ctx->pts_offset_initialized) == 0) {
        ctx->pts_offset = pts;
        ctx->pts_offset_initialized = 1;
      }
      if (pts < ctx->pts_offset) {
        vpx_internal_error(&cpi->common.error, VPX_CODEC_INVALID_PARAM,
                           "pts is smaller than initial pts");
      }
      pts -= ctx->pts_offset;
      if (pts > INT64_MAX / timebase_in_ts->num) {
        vpx_internal_error(
            &cpi->common.error, VPX_CODEC_INVALID_PARAM,
            "conversion of relative pts to ticks would overflow");
      }
      int64_t dst_time_stamp = timebase_units_to_ticks(timebase_in_ts, pts);

      cpi->svc.timebase_fac = timebase_units_to_ticks(timebase_in_ts, 1);
      cpi->svc.time_stamp_superframe = dst_time_stamp;

      if (pts > INT64_MAX - (int64_t)duration) {
        vpx_internal_error(&cpi->common.error, VPX_CODEC_INVALID_PARAM,
                           "relative pts + duration is too big");
      }
      vpx_codec_pts_t pts_end = pts + (int64_t)duration;
      if (pts_end > INT64_MAX / timebase_in_ts->num) {
        vpx_internal_error(
            &cpi->common.error, VPX_CODEC_INVALID_PARAM,
            "conversion of relative pts + duration to ticks would overflow");
      }
      int64_t dst_end_time_stamp = timebase_units_to_ticks(timebase_in_ts, pts_end);
      res = image2yuvconfig(img, &sd);

      // Store the original flags in to the frame buffer. Will extract the
      // key frame flag when we actually encode this frame.
      if ((vp9_receive_raw_frame(cpi, flags | ctx->next_frame_flags, &sd,
                                dst_time_stamp, dst_end_time_stamp)) != 0) {
        res = update_error_state(ctx, &cpi->common.error);
      }
      ctx->next_frame_flags = 0;
    }

    cx_data = ctx->cx_data;
    cx_data_sz = ctx->cx_data_sz;

    /* Any pending invisible frames? */
    if ((ctx->pending_cx_data) != null) {
      Debug.Assert(cx_data_sz >= ctx->pending_cx_data_sz);
      memmove(cx_data, ctx->pending_cx_data, ctx->pending_cx_data_sz);
      ctx->pending_cx_data = cx_data;
      cx_data += ctx->pending_cx_data_sz;
      cx_data_sz -= ctx->pending_cx_data_sz;

      /* TODO(webm:1844): this is a minimal check, the underlying codec doesn't
       * respect the buffer size anyway.
       */
      if (cx_data_sz < ctx->cx_data_sz / 2) {
        vpx_internal_error(&cpi->common.error, VPX_CODEC_ERROR,
                           "Compressed data buffer too small");
      }
    }

    if (cpi->oxcf.pass == 1 && ((cpi->use_svc) == 0)) {
      Debug.Assert(0 != 0);
    } else {
      ENCODE_FRAME_RESULT encode_frame_result;
      int64_t dst_time_stamp;
      int64_t dst_end_time_stamp;
      vp9_init_encode_frame_result(&encode_frame_result);
      while (cx_data_sz >= ctx->cx_data_sz / 2 &&
             -1 != vp9_get_compressed_data(cpi, &lib_flags, &size, cx_data,
                                           cx_data_sz, &dst_time_stamp,
                                           &dst_end_time_stamp, ((img == null) ? 1 : 0),
                                           &encode_frame_result)) {
        // Pack psnr pkt
        if (size > 0 && ((cpi->use_svc) == 0)) {
          // TODO(angiebird): Figure out while we don't need psnr pkt when
          // use_svc is on
          PSNR_STATS psnr;
          if ((vp9_get_psnr(cpi, &psnr)) != 0) {
            vpx_codec_cx_pkt_t psnr_pkt = get_psnr_pkt(&psnr);
            vpx_codec_pkt_list_add(&ctx->pkt_list.head, &psnr_pkt);
          }
        }

        if ((size != 0) || (((cpi->use_svc) != 0) && ((cpi->svc.skip_enhancement_layer) != 0))) {
          // Pack invisible frames with the next visible frame
          if (((cpi->common.show_frame) == 0) ||
              (((cpi->use_svc) != 0) && cpi->svc.spatial_layer_id <
                                   cpi->svc.number_spatial_layers - 1)) {
            if (ctx->pending_cx_data == null) ctx->pending_cx_data = cx_data;
            ctx->pending_cx_data_sz += size;
            if (size != 0)
              ctx->pending_frame_sizes[ctx->pending_frame_count++] = size;
            ctx->pending_frame_magnitude |= size;
            cx_data += size;
            cx_data_sz -= size;
            pkt.data.frame.width[cpi->svc.spatial_layer_id] = (uint)(cpi->common.width);
            pkt.data.frame.height[cpi->svc.spatial_layer_id] =
                (uint)(cpi->common.height);
            pkt.data.frame.spatial_layer_encoded[cpi->svc.spatial_layer_id] =
                (byte)(1 - cpi->svc.drop_spatial_layer[cpi->svc.spatial_layer_id]);

            if ((ctx->output_cx_pkt_cb.output_cx_pkt) != null) {
              pkt.kind = VPX_CODEC_CX_FRAME_PKT;
              pkt.data.frame.pts =
                  ticks_to_timebase_units(timebase_in_ts, dst_time_stamp) +
                  ctx->pts_offset;
              pkt.data.frame.duration = (uint)ticks_to_timebase_units(
                  timebase_in_ts, dst_end_time_stamp - dst_time_stamp);
              pkt.data.frame.flags = get_frame_pkt_flags(cpi, lib_flags);
              pkt.data.frame.buf = ctx->pending_cx_data;
              pkt.data.frame.sz = size;
              ctx->pending_cx_data = null;
              ctx->pending_cx_data_sz = 0;
              ctx->pending_frame_count = 0;
              ctx->pending_frame_magnitude = 0;
              ctx->output_cx_pkt_cb.output_cx_pkt(
                  &pkt, ctx->output_cx_pkt_cb.user_priv);
            }
            continue;
          }

          // Add the frame packet to the list of returned packets.
          pkt.kind = VPX_CODEC_CX_FRAME_PKT;
          pkt.data.frame.pts =
              ticks_to_timebase_units(timebase_in_ts, dst_time_stamp) +
              ctx->pts_offset;
          pkt.data.frame.duration = (uint)ticks_to_timebase_units(
              timebase_in_ts, dst_end_time_stamp - dst_time_stamp);
          pkt.data.frame.flags = get_frame_pkt_flags(cpi, lib_flags);
          pkt.data.frame.width[cpi->svc.spatial_layer_id] = (uint)(cpi->common.width);
          pkt.data.frame.height[cpi->svc.spatial_layer_id] = (uint)(cpi->common.height);
          pkt.data.frame.spatial_layer_encoded[cpi->svc.spatial_layer_id] =
              (byte)(1 - cpi->svc.drop_spatial_layer[cpi->svc.spatial_layer_id]);

          if ((ctx->pending_cx_data) != null) {
            if (size != 0)
              ctx->pending_frame_sizes[ctx->pending_frame_count++] = size;
            ctx->pending_frame_magnitude |= size;
            ctx->pending_cx_data_sz += size;
            // write the superframe only for the case when
            if ((ctx->output_cx_pkt_cb.output_cx_pkt) == null)
              size += unchecked((nuint)(write_superframe_index(ctx)));
            pkt.data.frame.buf = ctx->pending_cx_data;
            pkt.data.frame.sz = ctx->pending_cx_data_sz;
            ctx->pending_cx_data = null;
            ctx->pending_cx_data_sz = 0;
            ctx->pending_frame_count = 0;
            ctx->pending_frame_magnitude = 0;
          } else {
            pkt.data.frame.buf = cx_data;
            pkt.data.frame.sz = size;
          }
          pkt.data.frame.partition_id = -1;

          if ((ctx->output_cx_pkt_cb.output_cx_pkt) != null)
            ctx->output_cx_pkt_cb.output_cx_pkt(
                &pkt, ctx->output_cx_pkt_cb.user_priv);
          else
            vpx_codec_pkt_list_add(&ctx->pkt_list.head, &pkt);

          cx_data += size;
          cx_data_sz -= size;
          if (((is_one_pass_svc(cpi)) != 0) && (cpi->svc.spatial_layer_id ==
                                       cpi->svc.number_spatial_layers - 1)) {
            // Encoded all spatial layers; exit loop.
            break;
          }
        }
      }
    }
  }

  cpi->common.error.setjmp = 0;
  return res;
  }
  catch (VpxInternalError e) when (e.Info == &cpi->common.error)
  {
    cpi->common.error.setjmp = 0;
    res = update_error_state(ctx, &cpi->common.error);
    ;
    return res;
  }
}

    private static vpx_codec_cx_pkt_t* encoder_get_cxdata(vp9_cx_alg_priv* ctx, vpx_codec_iter_t* iter)
    {
  return vpx_codec_pkt_list_get(&ctx->pkt_list.head, iter);
}

    private static vpx_codec_err_t ctrl_set_reference(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_ref_frame_t* frame = ((vpx_ref_frame_t*)args);

  if (frame != null) {
    YV12_BUFFER_CONFIG sd;

    image2yuvconfig(&frame->img, &sd);
    vp9_set_reference_enc(ctx->cpi, ref_frame_to_vp9_reframe(frame->frame_type),
                          &sd);
    return VPX_CODEC_OK;
  }
  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_copy_reference(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_ref_frame_t* frame = ((vpx_ref_frame_t*)args);

  if (frame != null) {
    YV12_BUFFER_CONFIG sd;

    image2yuvconfig(&frame->img, &sd);
    vp9_copy_reference_enc(ctx->cpi,
                           ref_frame_to_vp9_reframe(frame->frame_type), &sd);
    return VPX_CODEC_OK;
  }
  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_get_reference(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_ref_frame_t* frame = ((vp9_ref_frame_t*)args);

  if (frame != null) {
    int fb_idx = ctx->cpi->common.cur_show_frame_fb_idx;
    YV12_BUFFER_CONFIG* fb = get_buf_frame(&ctx->cpi->common, fb_idx);
    if (fb == null) return VPX_CODEC_ERROR;
    yuvconfig2image(&frame->img, fb, null);
    return VPX_CODEC_OK;
  }
  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_set_previewpp(vp9_cx_alg_priv* ctx, va_list args)
    {
  _ = ctx;
  _ = args;
  return VPX_CODEC_INCAPABLE;
}

    // Returns the contents of CodecPrivate described in:
    // https://www.webmproject.org/docs/container/#vp9-codec-feature-metadata-codecprivate
    // This includes Profile, Level, Bit depth and Chroma subsampling. Each entry
    // is 3 bytes. 1 byte ID, 1 byte length (= 1) and 1 byte value.
    private static vpx_fixed_buf_t* encoder_get_global_headers(vp9_cx_alg_priv* ctx)
    {
  if ((ctx->cpi) == null) return null;

  uint profile = ctx->cfg.g_profile;
  VP9_LEVEL level = vp9_get_level(&ctx->cpi->level_info.level_spec);
  vpx_bit_depth_t bit_depth = ctx->cfg.g_bit_depth;
  int subsampling = ctx->global_header_subsampling;
  uint8_t* buf = stackalloc uint8_t[12] { 1, 1, (uint8_t)profile, 2, 1, (uint8_t)level, 3, 1, (uint8_t)bit_depth, 4, 1, (uint8_t)subsampling };

  if ((ctx->global_headers.buf) != null) free(ctx->global_headers.buf);
  ctx->global_headers.buf = malloc((12 * sizeof(uint8_t)));
  if ((ctx->global_headers.buf) == null) return null;

  ctx->global_headers.sz = (12 * sizeof(uint8_t));
  // No data or I440, which isn't mapped.
  if (ctx->global_header_subsampling == -1) ctx->global_headers.sz -= 3;
  memcpy(ctx->global_headers.buf, buf, ctx->global_headers.sz);

  return &ctx->global_headers;
}

    private static vpx_image_t* encoder_get_preview(vp9_cx_alg_priv* ctx)
    {
  YV12_BUFFER_CONFIG sd;
  vp9_ppflags_t flags; Unsafe.SkipInit(out flags);
  vp9_zero(ref flags);

  if ((ctx->preview_ppcfg.post_proc_flag) != 0) {
    flags.post_proc_flag = ctx->preview_ppcfg.post_proc_flag;
    flags.deblocking_level = ctx->preview_ppcfg.deblocking_level;
    flags.noise_level = ctx->preview_ppcfg.noise_level;
  }

  if (vp9_get_preview_raw_frame(ctx->cpi, &sd, &flags) == 0) {
    yuvconfig2image(&ctx->preview_img, &sd, null);
    return &ctx->preview_img;
  }
  return null;
}

    private static vpx_codec_err_t ctrl_set_roi_map(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_roi_map_t* data = ((vpx_roi_map_t*)args);

  if (data != null) {
    vpx_roi_map_t* roi = (vpx_roi_map_t *)data;
    return vp9_set_roi_map(ctx->cpi, roi->roi_map, roi->rows, roi->cols,
                           roi->delta_q, roi->delta_lf, roi->skip,
                           roi->ref_frame);
  }
  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_set_active_map(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_active_map_t* map = ((vpx_active_map_t*)args);

  if (map != null) {
    if ((vp9_set_active_map(ctx->cpi, map->active_map, (int)map->rows,
                            (int)map->cols)) == 0)
      return VPX_CODEC_OK;

    return VPX_CODEC_INVALID_PARAM;
  }
  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_get_active_map(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_active_map_t* map = ((vpx_active_map_t*)args);

  if (map != null) {
    if ((vp9_get_active_map(ctx->cpi, map->active_map, (int)map->rows,
                            (int)map->cols)) == 0)
      return VPX_CODEC_OK;

    return VPX_CODEC_INVALID_PARAM;
  }
  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_set_scale_mode(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_scaling_mode_t* mode = ((vpx_scaling_mode_t*)args);

  if (mode != null) {
    int res = vp9_set_internal_size(ctx->cpi, mode->h_scaling_mode,
                                          mode->v_scaling_mode);
    return (res == 0) ? VPX_CODEC_OK : VPX_CODEC_INVALID_PARAM;
  }
  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_set_svc(vp9_cx_alg_priv* ctx, va_list args)
    {
  int data = ((int)args);
  vpx_codec_enc_cfg_t* cfg = &ctx->cfg;
  // Both one-pass and two-pass RC are supported now.
  // User setting this has to make sure of the following.
  // In two-pass setting: either (but not both)
  //      cfg->ss_number_layers > 1, or cfg->ts_number_layers > 1
  // In one-pass setting:
  //      either or both cfg->ss_number_layers > 1, or cfg->ts_number_layers > 1

  vp9_set_svc(ctx->cpi, data);

  if (data == 1 &&
      (cfg->g_pass == VPX_RC_FIRST_PASS || cfg->g_pass == VPX_RC_LAST_PASS) &&
      cfg->ss_number_layers > 1 && cfg->ts_number_layers > 1) {
    return VPX_CODEC_INVALID_PARAM;
  }

  vp9_set_row_mt(ctx->cpi);

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_svc_layer_id(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_svc_layer_id_t* data = ((vpx_svc_layer_id_t*)args);
  VP9_COMP* cpi = (VP9_COMP *)ctx->cpi;
  SVC* svc = &cpi->svc;
  int sl;

  svc->spatial_layer_to_encode = data->spatial_layer_id;
  svc->first_spatial_layer_to_encode = data->spatial_layer_id;
  // TODO(jianj): Deprecated to be removed.
  svc->temporal_layer_id = data->temporal_layer_id;
  // Allow for setting temporal layer per spatial layer for superframe.
  for (sl = 0; sl < cpi->svc.number_spatial_layers; ++sl) {
    svc->temporal_layer_id_per_spatial[sl] =
        data->temporal_layer_id_per_spatial[sl];
  }
  // Checks on valid layer_id input.
  if (svc->temporal_layer_id < 0 ||
      svc->temporal_layer_id >= (int)ctx->cfg.ts_number_layers) {
    return VPX_CODEC_INVALID_PARAM;
  }

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_get_svc_layer_id(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_svc_layer_id_t* data = ((vpx_svc_layer_id_t*)args);
  VP9_COMP* cpi = (VP9_COMP *)ctx->cpi;
  SVC* svc = &cpi->svc;

  data->spatial_layer_id = svc->spatial_layer_id;
  data->temporal_layer_id = svc->temporal_layer_id;

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_svc_parameters(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  vpx_svc_extra_cfg_t* @params = ((vpx_svc_extra_cfg_t*)args);
  int sl; int tl;

  // Number of temporal layers and number of spatial layers have to be set
  // properly before calling this control function.
  for (sl = 0; sl < cpi->svc.number_spatial_layers; ++sl) {
    for (tl = 0; tl < cpi->svc.number_temporal_layers; ++tl) {
      int layer = ((sl) * ( cpi->svc.number_temporal_layers) + ( tl));
      LAYER_CONTEXT* lc = &cpi->svc.layer_context[layer];
      lc->max_q = @params->max_quantizers[layer];
      lc->min_q = @params->min_quantizers[layer];
      // Checks on valid scale factors.
      if (@params->scaling_factor_num[sl] < 1 ||
          @params->scaling_factor_den[sl] < 1 ||
          (@params->scaling_factor_num[sl] > @params->scaling_factor_den[sl])) {
        return VPX_CODEC_INVALID_PARAM;
      }
      lc->scaling_factor_num = @params->scaling_factor_num[sl];
      lc->scaling_factor_den = @params->scaling_factor_den[sl];
      lc->speed = (byte)(@params->speed_per_layer[sl]);
      lc->loopfilter_ctrl = @params->loopfilter_ctrl[sl];
    }
  }

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_get_svc_ref_frame_config(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  vpx_svc_ref_frame_config_t* data = ((vpx_svc_ref_frame_config_t*)args);
  int sl;
  for (sl = 0; sl <= cpi->svc.spatial_layer_id; sl++) {
    data->update_buffer_slot[sl] = cpi->svc.update_buffer_slot[sl];
    data->reference_last[sl] = cpi->svc.reference_last[sl];
    data->reference_golden[sl] = cpi->svc.reference_golden[sl];
    data->reference_alt_ref[sl] = cpi->svc.reference_altref[sl];
    data->lst_fb_idx[sl] = cpi->svc.lst_fb_idx[sl];
    data->gld_fb_idx[sl] = cpi->svc.gld_fb_idx[sl];
    data->alt_fb_idx[sl] = cpi->svc.alt_fb_idx[sl];
    // TODO(jianj): Remove these 3, deprecated.
    data->update_last[sl] = cpi->svc.update_last[sl];
    data->update_golden[sl] = cpi->svc.update_golden[sl];
    data->update_alt_ref[sl] = cpi->svc.update_altref[sl];
  }
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_svc_ref_frame_config(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  vpx_svc_ref_frame_config_t* data = ((vpx_svc_ref_frame_config_t*)args);
  int sl;
  cpi->svc.use_set_ref_frame_config = 1;
  for (sl = 0; sl < cpi->svc.number_spatial_layers; ++sl) {
    cpi->svc.update_buffer_slot[sl] = data->update_buffer_slot[sl];
    cpi->svc.reference_last[sl] = (byte)(data->reference_last[sl]);
    cpi->svc.reference_golden[sl] = (byte)(data->reference_golden[sl]);
    cpi->svc.reference_altref[sl] = (byte)(data->reference_alt_ref[sl]);
    cpi->svc.lst_fb_idx[sl] = data->lst_fb_idx[sl];
    cpi->svc.gld_fb_idx[sl] = data->gld_fb_idx[sl];
    cpi->svc.alt_fb_idx[sl] = data->alt_fb_idx[sl];
    cpi->svc.duration[sl] = data->duration[sl];
  }
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_svc_inter_layer_pred(vp9_cx_alg_priv* ctx, va_list args)
    {
  int data = ((int)args);
  VP9_COMP* cpi = ctx->cpi;
  cpi->svc.disable_inter_layer_pred = data;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_svc_frame_drop_layer(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  vpx_svc_frame_drop_t* data = ((vpx_svc_frame_drop_t*)args);
  int sl;
  cpi->svc.framedrop_mode = data->framedrop_mode;
  for (sl = 0; sl < cpi->svc.number_spatial_layers; ++sl)
    cpi->svc.framedrop_thresh[sl] = data->framedrop_thresh[sl];
  // Don't allow max_consec_drop values below 1.
  cpi->svc.max_consec_drop = VPXMAX(1, data->max_consec_drop);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_svc_gf_temporal_ref(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  uint data = ((uint)args);
  cpi->svc.use_gf_temporal_ref = (int)data;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_svc_spatial_layer_sync(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  vpx_svc_spatial_layer_sync_t* data = ((vpx_svc_spatial_layer_sync_t*)args);
  int sl;
  for (sl = 0; sl < cpi->svc.number_spatial_layers; ++sl)
    cpi->svc.spatial_layer_sync[sl] = data->spatial_layer_sync[sl];
  cpi->svc.set_intra_only_frame = (byte)(data->base_layer_intra_only);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_delta_q_uv(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  int data = ((int)args);
  data = VPXMIN(VPXMAX(data, -15), 15);
  extra_cfg.delta_q_uv = data;
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_register_cx_callback(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_codec_priv_output_cx_pkt_cb_pair_t* cbp = (vpx_codec_priv_output_cx_pkt_cb_pair_t *)((void*)args);
  ctx->output_cx_pkt_cb.output_cx_pkt = cbp->output_cx_pkt;
  ctx->output_cx_pkt_cb.user_priv = cbp->user_priv;

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_tune_content(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.content = ((int)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_color_space(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.color_space = ((int)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_color_range(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  extra_cfg.color_range = ((int)args);
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_render_size(vp9_cx_alg_priv* ctx, va_list args)
    {
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  int* render_size = ((int*)args);
  extra_cfg.render_width = render_size[0];
  extra_cfg.render_height = render_size[1];
  return update_extra_cfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_postencode_drop(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  uint data = ((uint)args);
  cpi->rc.ext_use_post_encode_drop = (int)data;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_disable_overshoot_maxq_cbr(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  uint data = ((uint)args);
  cpi->rc.disable_overshoot_maxq_cbr = (int)data;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_disable_loopfilter(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  uint data = ((uint)args);
  cpi->loopfilter_ctrl = (int)data;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_external_rate_control(vp9_cx_alg_priv* ctx, va_list args)
    {
  vpx_rc_funcs_t funcs = *((vpx_rc_funcs_t*)args);
  VP9_COMP* cpi = ctx->cpi;
  EXT_RATECTRL* ext_ratectrl = &cpi->ext_ratectrl;
  VP9EncoderConfig* oxcf = &cpi->oxcf;
  if (oxcf->pass == 2) {
    FRAME_INFO* frame_info = &cpi->frame_info;
    vpx_rc_config_t ratectrl_config;
    vpx_codec_err_t codec_status;
    memset(&ratectrl_config, 0, sizeof(vpx_rc_config_t));

    ratectrl_config.frame_width = frame_info->frame_width;
    ratectrl_config.frame_height = frame_info->frame_height;
    ratectrl_config.show_frame_count = cpi->twopass.first_pass_info.num_frames;
    ratectrl_config.max_gf_interval = oxcf->max_gf_interval;
    ratectrl_config.min_gf_interval = oxcf->min_gf_interval;
    // TODO(angiebird): Double check whether this is the proper way to set up
    // target_bitrate and frame_rate.
    ratectrl_config.target_bitrate_kbps = (int)(oxcf->target_bandwidth / 1000);
    ratectrl_config.frame_rate_num = oxcf->g_timebase.den;
    ratectrl_config.frame_rate_den = oxcf->g_timebase.num;
    ratectrl_config.overshoot_percent = oxcf->over_shoot_pct;
    ratectrl_config.undershoot_percent = oxcf->under_shoot_pct;
    ratectrl_config.min_base_q_index = oxcf->best_allowed_q;
    ratectrl_config.max_base_q_index = oxcf->worst_allowed_q;
    ratectrl_config.base_qp = oxcf->cq_level;

    if (oxcf->rc_mode == VPX_VBR) {
      ratectrl_config.rc_mode = VPX_RC_VBR;
    } else if (oxcf->rc_mode == VPX_Q) {
      ratectrl_config.rc_mode = VPX_RC_QMODE;
    } else if (oxcf->rc_mode == VPX_CQ) {
      ratectrl_config.rc_mode = VPX_RC_CQ;
    }

    codec_status = vp9_extrc_create(funcs, ratectrl_config, ext_ratectrl);
    if (codec_status != VPX_CODEC_OK) {
      return codec_status;
    }
  }
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_quantizer_one_pass(vp9_cx_alg_priv* ctx, va_list args)
    {
  VP9_COMP* cpi = ctx->cpi;
  int qp = ((int)args);
  vpx_codec_enc_cfg_t* cfg = &ctx->cfg;
  vp9_extracfg extra_cfg = ctx->extra_cfg;
  vpx_codec_err_t res;

  if (qp < 0 || qp > 63) return VPX_CODEC_INVALID_PARAM;

  cfg->rc_min_quantizer = cfg->rc_max_quantizer = (uint)qp;
  extra_cfg.aq_mode = 0;
  cpi->fixed_qp_onepass = 1;

  res = update_extra_cfg(ctx, &extra_cfg);
  return res;
}

    private static readonly vpx_codec_ctrl_fn_map_t* encoder_ctrl_maps = encoder_ctrl_maps__init();

    private static vpx_codec_ctrl_fn_map_t* encoder_ctrl_maps__init()
    {
        vpx_codec_ctrl_fn_map_t* p = Tab.Zeroed<vpx_codec_ctrl_fn_map_t>(63);
        p[0].ctrl_id = unchecked((int)(VP8_COPY_REFERENCE));
        p[0].fn = ctrl(&ctrl_copy_reference);
        p[1].ctrl_id = unchecked((int)(VP8_SET_REFERENCE));
        p[1].fn = ctrl(&ctrl_set_reference);
        p[2].ctrl_id = unchecked((int)(VP8_SET_POSTPROC));
        p[2].fn = ctrl(&ctrl_set_previewpp);
        p[3].ctrl_id = unchecked((int)(VP9E_SET_ROI_MAP));
        p[3].fn = ctrl(&ctrl_set_roi_map);
        p[4].ctrl_id = unchecked((int)(VP8E_SET_ACTIVEMAP));
        p[4].fn = ctrl(&ctrl_set_active_map);
        p[5].ctrl_id = unchecked((int)(VP8E_SET_SCALEMODE));
        p[5].fn = ctrl(&ctrl_set_scale_mode);
        p[6].ctrl_id = unchecked((int)(VP8E_SET_CPUUSED));
        p[6].fn = ctrl(&ctrl_set_cpuused);
        p[7].ctrl_id = unchecked((int)(VP8E_SET_ENABLEAUTOALTREF));
        p[7].fn = ctrl(&ctrl_set_enable_auto_alt_ref);
        p[8].ctrl_id = unchecked((int)(VP8E_SET_SHARPNESS));
        p[8].fn = ctrl(&ctrl_set_sharpness);
        p[9].ctrl_id = unchecked((int)(VP8E_SET_STATIC_THRESHOLD));
        p[9].fn = ctrl(&ctrl_set_static_thresh);
        p[10].ctrl_id = unchecked((int)(VP9E_SET_TILE_COLUMNS));
        p[10].fn = ctrl(&ctrl_set_tile_columns);
        p[11].ctrl_id = unchecked((int)(VP9E_SET_TILE_ROWS));
        p[11].fn = ctrl(&ctrl_set_tile_rows);
        p[12].ctrl_id = unchecked((int)(VP9E_SET_TPL));
        p[12].fn = ctrl(&ctrl_set_tpl_model);
        p[13].ctrl_id = unchecked((int)(VP9E_SET_KEY_FRAME_FILTERING));
        p[13].fn = ctrl(&ctrl_set_keyframe_filtering);
        p[14].ctrl_id = unchecked((int)(VP8E_SET_ARNR_MAXFRAMES));
        p[14].fn = ctrl(&ctrl_set_arnr_max_frames);
        p[15].ctrl_id = unchecked((int)(VP8E_SET_ARNR_STRENGTH));
        p[15].fn = ctrl(&ctrl_set_arnr_strength);
        p[16].ctrl_id = unchecked((int)(VP8E_SET_ARNR_TYPE));
        p[16].fn = ctrl(&ctrl_set_arnr_type);
        p[17].ctrl_id = unchecked((int)(VP8E_SET_TUNING));
        p[17].fn = ctrl(&ctrl_set_tuning);
        p[18].ctrl_id = unchecked((int)(VP8E_SET_CQ_LEVEL));
        p[18].fn = ctrl(&ctrl_set_cq_level);
        p[19].ctrl_id = unchecked((int)(VP8E_SET_MAX_INTRA_BITRATE_PCT));
        p[19].fn = ctrl(&ctrl_set_rc_max_intra_bitrate_pct);
        p[20].ctrl_id = unchecked((int)(VP9E_SET_MAX_INTER_BITRATE_PCT));
        p[20].fn = ctrl(&ctrl_set_rc_max_inter_bitrate_pct);
        p[21].ctrl_id = unchecked((int)(VP9E_SET_GF_CBR_BOOST_PCT));
        p[21].fn = ctrl(&ctrl_set_rc_gf_cbr_boost_pct);
        p[22].ctrl_id = unchecked((int)(VP9E_SET_LOSSLESS));
        p[22].fn = ctrl(&ctrl_set_lossless);
        p[23].ctrl_id = unchecked((int)(VP9E_SET_FRAME_PARALLEL_DECODING));
        p[23].fn = ctrl(&ctrl_set_frame_parallel_decoding_mode);
        p[24].ctrl_id = unchecked((int)(VP9E_SET_AQ_MODE));
        p[24].fn = ctrl(&ctrl_set_aq_mode);
        p[25].ctrl_id = unchecked((int)(VP9E_SET_ALT_REF_AQ));
        p[25].fn = ctrl(&ctrl_set_alt_ref_aq);
        p[26].ctrl_id = unchecked((int)(VP9E_SET_FRAME_PERIODIC_BOOST));
        p[26].fn = ctrl(&ctrl_set_frame_periodic_boost);
        p[27].ctrl_id = unchecked((int)(VP9E_SET_SVC));
        p[27].fn = ctrl(&ctrl_set_svc);
        p[28].ctrl_id = unchecked((int)(VP9E_SET_SVC_PARAMETERS));
        p[28].fn = ctrl(&ctrl_set_svc_parameters);
        p[29].ctrl_id = unchecked((int)(VP9E_REGISTER_CX_CALLBACK));
        p[29].fn = ctrl(&ctrl_register_cx_callback);
        p[30].ctrl_id = unchecked((int)(VP9E_SET_SVC_LAYER_ID));
        p[30].fn = ctrl(&ctrl_set_svc_layer_id);
        p[31].ctrl_id = unchecked((int)(VP9E_SET_TUNE_CONTENT));
        p[31].fn = ctrl(&ctrl_set_tune_content);
        p[32].ctrl_id = unchecked((int)(VP9E_SET_COLOR_SPACE));
        p[32].fn = ctrl(&ctrl_set_color_space);
        p[33].ctrl_id = unchecked((int)(VP9E_SET_COLOR_RANGE));
        p[33].fn = ctrl(&ctrl_set_color_range);
        p[34].ctrl_id = unchecked((int)(VP9E_SET_NOISE_SENSITIVITY));
        p[34].fn = ctrl(&ctrl_set_noise_sensitivity);
        p[35].ctrl_id = unchecked((int)(VP9E_SET_MIN_GF_INTERVAL));
        p[35].fn = ctrl(&ctrl_set_min_gf_interval);
        p[36].ctrl_id = unchecked((int)(VP9E_SET_MAX_GF_INTERVAL));
        p[36].fn = ctrl(&ctrl_set_max_gf_interval);
        p[37].ctrl_id = unchecked((int)(VP9E_SET_SVC_REF_FRAME_CONFIG));
        p[37].fn = ctrl(&ctrl_set_svc_ref_frame_config);
        p[38].ctrl_id = unchecked((int)(VP9E_SET_RENDER_SIZE));
        p[38].fn = ctrl(&ctrl_set_render_size);
        p[39].ctrl_id = unchecked((int)(VP9E_SET_TARGET_LEVEL));
        p[39].fn = ctrl(&ctrl_set_target_level);
        p[40].ctrl_id = unchecked((int)(VP9E_SET_ROW_MT));
        p[40].fn = ctrl(&ctrl_set_row_mt);
        p[41].ctrl_id = unchecked((int)(VP9E_SET_POSTENCODE_DROP));
        p[41].fn = ctrl(&ctrl_set_postencode_drop);
        p[42].ctrl_id = unchecked((int)(VP9E_SET_DISABLE_OVERSHOOT_MAXQ_CBR));
        p[42].fn = ctrl(&ctrl_set_disable_overshoot_maxq_cbr);
        p[43].ctrl_id = unchecked((int)(VP9E_ENABLE_MOTION_VECTOR_UNIT_TEST));
        p[43].fn = ctrl(&ctrl_enable_motion_vector_unit_test);
        p[44].ctrl_id = unchecked((int)(VP9E_SET_SVC_INTER_LAYER_PRED));
        p[44].fn = ctrl(&ctrl_set_svc_inter_layer_pred);
        p[45].ctrl_id = unchecked((int)(VP9E_SET_SVC_FRAME_DROP_LAYER));
        p[45].fn = ctrl(&ctrl_set_svc_frame_drop_layer);
        p[46].ctrl_id = unchecked((int)(VP9E_SET_SVC_GF_TEMPORAL_REF));
        p[46].fn = ctrl(&ctrl_set_svc_gf_temporal_ref);
        p[47].ctrl_id = unchecked((int)(VP9E_SET_SVC_SPATIAL_LAYER_SYNC));
        p[47].fn = ctrl(&ctrl_set_svc_spatial_layer_sync);
        p[48].ctrl_id = unchecked((int)(VP9E_SET_DELTA_Q_UV));
        p[48].fn = ctrl(&ctrl_set_delta_q_uv);
        p[49].ctrl_id = unchecked((int)(VP9E_SET_DISABLE_LOOPFILTER));
        p[49].fn = ctrl(&ctrl_set_disable_loopfilter);
        p[50].ctrl_id = unchecked((int)(VP9E_SET_RTC_EXTERNAL_RATECTRL));
        p[50].fn = ctrl(&ctrl_set_rtc_external_ratectrl);
        p[51].ctrl_id = unchecked((int)(VP9E_SET_EXTERNAL_RATE_CONTROL));
        p[51].fn = ctrl(&ctrl_set_external_rate_control);
        p[52].ctrl_id = unchecked((int)(VP9E_SET_QUANTIZER_ONE_PASS));
        p[52].fn = ctrl(&ctrl_set_quantizer_one_pass);
        p[53].ctrl_id = unchecked((int)(VP8E_GET_LAST_QUANTIZER));
        p[53].fn = ctrl(&ctrl_get_quantizer);
        p[54].ctrl_id = unchecked((int)(VP8E_GET_LAST_QUANTIZER_64));
        p[54].fn = ctrl(&ctrl_get_quantizer64);
        p[55].ctrl_id = unchecked((int)(VP9E_GET_LAST_QUANTIZER_SVC_LAYERS));
        p[55].fn = ctrl(&ctrl_get_quantizer_svc_layers);
        p[56].ctrl_id = unchecked((int)(VP9E_GET_LOOPFILTER_LEVEL));
        p[56].fn = ctrl(&ctrl_get_loopfilter_level);
        p[57].ctrl_id = unchecked((int)(VP9_GET_REFERENCE));
        p[57].fn = ctrl(&ctrl_get_reference);
        p[58].ctrl_id = unchecked((int)(VP9E_GET_SVC_LAYER_ID));
        p[58].fn = ctrl(&ctrl_get_svc_layer_id);
        p[59].ctrl_id = unchecked((int)(VP9E_GET_ACTIVEMAP));
        p[59].fn = ctrl(&ctrl_get_active_map);
        p[60].ctrl_id = unchecked((int)(VP9E_GET_LEVEL));
        p[60].fn = ctrl(&ctrl_get_level);
        p[61].ctrl_id = unchecked((int)(VP9E_GET_SVC_REF_FRAME_CONFIG));
        p[61].fn = ctrl(&ctrl_get_svc_ref_frame_config);
        p[62].ctrl_id = unchecked((int)(-1));
        p[62].fn = null;
        return p;
    }

    private static readonly vpx_codec_enc_cfg_map_t* encoder_usage_cfg_map = encoder_usage_cfg_map__init();

    private static vpx_codec_enc_cfg_map_t* encoder_usage_cfg_map__init()
    {
        vpx_codec_enc_cfg_map_t* p = Tab.Zeroed<vpx_codec_enc_cfg_map_t>(1);
        p[0].usage = unchecked((int)(0));
        p[0].cfg.g_usage = unchecked((uint)(0));
        p[0].cfg.g_threads = unchecked((uint)(8));
        p[0].cfg.g_profile = unchecked((uint)(0));
        p[0].cfg.g_w = unchecked((uint)(320));
        p[0].cfg.g_h = unchecked((uint)(240));
        p[0].cfg.g_bit_depth = unchecked((int)(VPX_BITS_8));
        p[0].cfg.g_input_bit_depth = unchecked((uint)(8));
        p[0].cfg.g_timebase.num = unchecked((int)(1));
        p[0].cfg.g_timebase.den = unchecked((int)(30));
        p[0].cfg.g_error_resilient = unchecked((uint)(0));
        p[0].cfg.g_pass = unchecked((int)(VPX_RC_ONE_PASS));
        p[0].cfg.g_lag_in_frames = unchecked((uint)(25));
        p[0].cfg.rc_dropframe_thresh = unchecked((uint)(0));
        p[0].cfg.rc_resize_allowed = unchecked((uint)(0));
        p[0].cfg.rc_scaled_width = unchecked((uint)(0));
        p[0].cfg.rc_scaled_height = unchecked((uint)(0));
        p[0].cfg.rc_resize_up_thresh = unchecked((uint)(60));
        p[0].cfg.rc_resize_down_thresh = unchecked((uint)(30));
        p[0].cfg.rc_end_usage = unchecked((int)(VPX_VBR));
        p[0].cfg.rc_twopass_stats_in.sz = 0;
        p[0].cfg.rc_firstpass_mb_stats_in.sz = 0;
        p[0].cfg.rc_target_bitrate = unchecked((uint)(256));
        p[0].cfg.rc_min_quantizer = unchecked((uint)(0));
        p[0].cfg.rc_max_quantizer = unchecked((uint)(63));
        p[0].cfg.rc_undershoot_pct = unchecked((uint)(25));
        p[0].cfg.rc_overshoot_pct = unchecked((uint)(25));
        p[0].cfg.rc_buf_sz = unchecked((uint)(6000));
        p[0].cfg.rc_buf_initial_sz = unchecked((uint)(4000));
        p[0].cfg.rc_buf_optimal_sz = unchecked((uint)(5000));
        p[0].cfg.rc_2pass_vbr_bias_pct = unchecked((uint)(50));
        p[0].cfg.rc_2pass_vbr_minsection_pct = unchecked((uint)(0));
        p[0].cfg.rc_2pass_vbr_maxsection_pct = unchecked((uint)(2000));
        p[0].cfg.rc_2pass_vbr_corpus_complexity = unchecked((uint)(0));
        p[0].cfg.kf_mode = unchecked((int)(VPX_KF_AUTO));
        p[0].cfg.kf_min_dist = unchecked((uint)(0));
        p[0].cfg.kf_max_dist = unchecked((uint)(128));
        p[0].cfg.ss_number_layers = unchecked((uint)(VPX_SS_DEFAULT_LAYERS));
        p[0].cfg.ss_enable_auto_alt_ref[0] = unchecked((int)(0));
        p[0].cfg.ss_target_bitrate[0] = unchecked((uint)(0));
        p[0].cfg.ts_number_layers = unchecked((uint)(1));
        p[0].cfg.ts_target_bitrate[0] = unchecked((uint)(0));
        p[0].cfg.ts_rate_decimator[0] = unchecked((uint)(0));
        p[0].cfg.ts_periodicity = unchecked((uint)(0));
        p[0].cfg.ts_layer_id[0] = unchecked((uint)(0));
        p[0].cfg.layer_target_bitrate[0] = unchecked((uint)(0));
        p[0].cfg.temporal_layering_mode = unchecked((int)(0));
        p[0].cfg.use_vizier_rc_params = unchecked((int)(0));
        p[0].cfg.active_wq_factor.num = unchecked((int)(1));
        p[0].cfg.active_wq_factor.den = unchecked((int)(1));
        p[0].cfg.err_per_mb_factor.num = unchecked((int)(1));
        p[0].cfg.err_per_mb_factor.den = unchecked((int)(1));
        p[0].cfg.sr_default_decay_limit.num = unchecked((int)(1));
        p[0].cfg.sr_default_decay_limit.den = unchecked((int)(1));
        p[0].cfg.sr_diff_factor.num = unchecked((int)(1));
        p[0].cfg.sr_diff_factor.den = unchecked((int)(1));
        p[0].cfg.kf_err_per_mb_factor.num = unchecked((int)(1));
        p[0].cfg.kf_err_per_mb_factor.den = unchecked((int)(1));
        p[0].cfg.kf_frame_min_boost_factor.num = unchecked((int)(1));
        p[0].cfg.kf_frame_min_boost_factor.den = unchecked((int)(1));
        p[0].cfg.kf_frame_max_boost_first_factor.num = unchecked((int)(1));
        p[0].cfg.kf_frame_max_boost_first_factor.den = unchecked((int)(1));
        p[0].cfg.kf_frame_max_boost_subs_factor.num = unchecked((int)(1));
        p[0].cfg.kf_frame_max_boost_subs_factor.den = unchecked((int)(1));
        p[0].cfg.kf_max_total_boost_factor.num = unchecked((int)(1));
        p[0].cfg.kf_max_total_boost_factor.den = unchecked((int)(1));
        p[0].cfg.gf_max_total_boost_factor.num = unchecked((int)(1));
        p[0].cfg.gf_max_total_boost_factor.den = unchecked((int)(1));
        p[0].cfg.gf_frame_max_boost_factor.num = unchecked((int)(1));
        p[0].cfg.gf_frame_max_boost_factor.den = unchecked((int)(1));
        p[0].cfg.zm_factor.num = unchecked((int)(1));
        p[0].cfg.zm_factor.den = unchecked((int)(1));
        p[0].cfg.rd_mult_inter_qp_fac.num = unchecked((int)(1));
        p[0].cfg.rd_mult_inter_qp_fac.den = unchecked((int)(1));
        p[0].cfg.rd_mult_arf_qp_fac.num = unchecked((int)(1));
        p[0].cfg.rd_mult_arf_qp_fac.den = unchecked((int)(1));
        p[0].cfg.rd_mult_key_qp_fac.num = unchecked((int)(1));
        p[0].cfg.rd_mult_key_qp_fac.den = unchecked((int)(1));
        return p;
    }

    private static vpx_codec_control_fn_t ctrl(delegate*<vp9_cx_alg_priv*, va_list, vpx_codec_err_t> f) => (vpx_codec_control_fn_t)(void*)f;

    internal static readonly vpx_codec_iface_t* vpx_codec_vp9_cx_algo = make_vp9_cx_iface();

    internal static vpx_codec_iface_t* vpx_codec_vp9_cx() { return vpx_codec_vp9_cx_algo; }

    // CODEC_INTERFACE(vpx_codec_vp9_cx) = { ... }
    private static vpx_codec_iface_t* make_vp9_cx_iface()
    {
        vpx_codec_iface_t* iface = Tab.Zeroed<vpx_codec_iface_t>(1);
        iface->name = cstr("WebM Project VP9 Encoder");   // VERSION_STRING is empty
        iface->abi_version = VPX_CODEC_INTERNAL_ABI_VERSION;
        iface->caps = VPX_CODEC_CAP_ENCODER | VPX_CODEC_CAP_PSNR;
        iface->init = &encoder_init;
        iface->destroy = (vpx_codec_destroy_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_codec_err_t>)&encoder_destroy;
        iface->ctrl_maps = encoder_ctrl_maps;
        // no decoder entries (C: NULLs)
        iface->enc.cfg_map_count = 1;
        iface->enc.cfg_maps = encoder_usage_cfg_map;
        iface->enc.encode = (vpx_codec_encode_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_image_t*, vpx_codec_pts_t, uint, vpx_enc_frame_flags_t, vpx_enc_deadline_t, vpx_codec_err_t>)&encoder_encode;
        iface->enc.get_cx_data = (vpx_codec_get_cx_data_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_codec_iter_t*, vpx_codec_cx_pkt_t*>)&encoder_get_cxdata;
        iface->enc.cfg_set = (vpx_codec_enc_config_set_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_codec_enc_cfg_t*, vpx_codec_err_t>)&encoder_set_config;
        iface->enc.get_glob_hdrs = null;
        iface->enc.get_preview = (vpx_codec_get_preview_frame_fn_t)(void*)(delegate*<vp9_cx_alg_priv*, vpx_image_t*>)&encoder_get_preview;
        iface->enc.mr_get_mem_loc = null;
        return iface;
    }

    private static vpx_codec_enc_cfg_t get_enc_cfg(int frame_width, int frame_height, vpx_rational_t frame_rate, int target_bitrate, vpx_enc_pass enc_pass)
    {
  vpx_codec_enc_cfg_t enc_cfg = encoder_usage_cfg_map[0].cfg;
  enc_cfg.g_w = (uint)frame_width;
  enc_cfg.g_h = (uint)frame_height;
  enc_cfg.rc_target_bitrate = (uint)target_bitrate;
  enc_cfg.g_pass = enc_pass;
  // g_timebase is the inverse of frame_rate
  enc_cfg.g_timebase.num = frame_rate.den;
  enc_cfg.g_timebase.den = frame_rate.num;
  return enc_cfg;
}

    private static vp9_extracfg get_extra_cfg()
    {
  vp9_extracfg extra_cfg = default_extra_cfg;
  return extra_cfg;
}

    internal static VP9EncoderConfig vp9_get_encoder_config(int frame_width, int frame_height, vpx_rational_t frame_rate, int target_bitrate, int encode_speed, int target_level, vpx_enc_pass enc_pass)
    {
  /* This function will generate the same VP9EncoderConfig used by the
   * vpxenc command given below.
   * The configs in the vpxenc command corresponds to parameters of
   * vp9_get_encoder_config() as follows.
   *
   * WIDTH:   frame_width
   * HEIGHT:  frame_height
   * FPS:     frame_rate
   * BITRATE: target_bitrate
   * CPU_USED:encode_speed
   * TARGET_LEVEL: target_level
   *
   * INPUT, OUTPUT, LIMIT will not affect VP9EncoderConfig
   *
   * vpxenc command:
   * INPUT=bus_cif.y4m
   * OUTPUT=output.webm
   * WIDTH=352
   * HEIGHT=288
   * BITRATE=600
   * FPS=30/1
   * LIMIT=150
   * CPU_USED=0
   * TARGET_LEVEL=0
   * ./vpxenc --limit=$LIMIT --width=$WIDTH --height=$HEIGHT --fps=$FPS
   * --lag-in-frames=25 \
   *  --codec=vp9 --good --cpu-used=CPU_USED --threads=0 --profile=0 \
   *  --min-q=0 --max-q=63 --auto-alt-ref=1 --passes=2 --kf-max-dist=150 \
   *  --kf-min-dist=0 --drop-frame=0 --static-thresh=0 --bias-pct=50 \
   *  --minsection-pct=0 --maxsection-pct=150 --arnr-maxframes=7 --psnr \
   *  --arnr-strength=5 --sharpness=0 --undershoot-pct=100 --overshoot-pct=100 \
   *  --frame-parallel=0 --tile-columns=0 --cpu-used=0 --end-usage=vbr \
   *  --target-bitrate=$BITRATE --target-level=0 -o $OUTPUT $INPUT
   */

  VP9EncoderConfig oxcf;
  vp9_extracfg extra_cfg = get_extra_cfg();
  vpx_codec_enc_cfg_t enc_cfg = get_enc_cfg(
      frame_width, frame_height, frame_rate, target_bitrate, enc_pass);
  set_encoder_config(&oxcf, &enc_cfg, &extra_cfg);

  // These settings are made to match the settings of the vpxenc command.
  oxcf.key_freq = 150;
  oxcf.under_shoot_pct = 100;
  oxcf.over_shoot_pct = 100;
  oxcf.max_threads = 0;
  oxcf.tile_columns = 0;
  oxcf.frame_parallel_decoding_mode = 0;
  oxcf.two_pass_vbrmax_section = 150;
  oxcf.speed = abs(encode_speed);
  oxcf.target_level = (uint)target_level;
  return oxcf;
}

    // vp9_dump_encoder_config (a debug dump of every field, for the SimpleEncode API) is not ported.

    internal static FRAME_INFO vp9_get_frame_info(VP9EncoderConfig* oxcf)
    {
  FRAME_INFO frame_info;
  int dummy;
  frame_info.frame_width = oxcf->width;
  frame_info.frame_height = oxcf->height;
  frame_info.render_frame_width = oxcf->width;
  frame_info.render_frame_height = oxcf->height;
  frame_info.bit_depth = oxcf->bit_depth;
  vp9_set_mi_size(&frame_info.mi_rows, &frame_info.mi_cols, &dummy,
                  frame_info.frame_width, frame_info.frame_height);
  vp9_set_mb_size(&frame_info.mb_rows, &frame_info.mb_cols, &frame_info.num_mbs,
                  frame_info.mi_rows, frame_info.mi_cols);
  // TODO(angiebird): Figure out how to get subsampling_x/y here
  return frame_info;
}

    internal static void vp9_set_first_pass_stats(VP9EncoderConfig* oxcf, vpx_fixed_buf_t* stats)
    {
  oxcf->two_pass_stats_in = *stats;
}
}

internal unsafe struct vp9_extracfg
{
    public int cpu_used;
    public uint enable_auto_alt_ref;
    public uint noise_sensitivity;
    public uint sharpness;
    public uint static_thresh;
    public uint tile_columns;
    public uint tile_rows;
    public uint enable_tpl_model;
    public uint enable_keyframe_filtering;
    public uint arnr_max_frames;
    public uint arnr_strength;
    public uint min_gf_interval;
    public uint max_gf_interval;
    public vp8e_tuning tuning;
    public uint cq_level;
    public uint rc_max_intra_bitrate_pct;
    public uint rc_max_inter_bitrate_pct;
    public uint gf_cbr_boost_pct;
    public uint lossless;
    public uint target_level;
    public uint frame_parallel_decoding_mode;
    public AQ_MODE aq_mode;
    public int alt_ref_aq;
    public uint frame_periodic_boost;
    public vpx_bit_depth_t bit_depth;
    public vp9e_tune_content content;
    public vpx_color_space_t color_space;
    public vpx_color_range_t color_range;
    public int render_width;
    public int render_height;
    public uint row_mt;
    public uint motion_vector_unit_test;
    public int delta_q_uv;
}

// C: struct vpx_codec_alg_priv (each codec interface defines its own).
internal unsafe struct vp9_cx_alg_priv
{
    public vpx_codec_priv_t @base;
    public vpx_codec_enc_cfg_t cfg;
    public vp9_extracfg extra_cfg;
    public vpx_codec_pts_t pts_offset;
    public byte pts_offset_initialized;
    public VP9EncoderConfig oxcf;
    public VP9_COMP* cpi;
    public byte* cx_data;
    public size_t cx_data_sz;
    public byte* pending_cx_data;
    public size_t pending_cx_data_sz;
    public int pending_frame_count;
    public A8<size_t> pending_frame_sizes;
    public size_t pending_frame_magnitude;
    public vpx_image_t preview_img;
    public vpx_enc_frame_flags_t next_frame_flags;
    public vp8_postproc_cfg_t preview_ppcfg;
    public vp9_cx_alg_priv_pkt_list pkt_list;
    public uint fixed_kf_cntr;
    public vpx_codec_priv_output_cx_pkt_cb_pair_t output_cx_pkt_cb;
    public BufferPool* buffer_pool;
    public vpx_fixed_buf_t global_headers;
    public int global_header_subsampling;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct vp9_cx_alg_priv_pkt_list
{
    [FieldOffset(0)] public vpx_codec_pkt_list head;
    [FieldOffset(0)] public vp9_cx_alg_priv_pkt_list_alloc alloc;
}

internal unsafe struct vp9_cx_alg_priv_pkt_list_alloc
{
    public vpx_codec_pkt_list head;
    public A256<vpx_codec_cx_pkt_t> pkts;
}
