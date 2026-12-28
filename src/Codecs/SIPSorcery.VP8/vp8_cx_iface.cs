//-----------------------------------------------------------------------------
// Filename: vp8_cx_iface.cs
//
// Description: Port of:
//  - vp8/vp8_cx_iface.c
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

internal static unsafe partial class vp8_cx_iface
{
    // ---- vp8_cx_iface.c ----


    private static vp8_extracfg default_extracfg = new vp8_extracfg { pkt_list = null, cpu_used = 4, enable_auto_alt_ref = 0, noise_sensitivity = 0, Sharpness = 0, static_thresh = 0, token_partitions = VP8_ONE_TOKENPARTITION, arnr_max_frames = 0, arnr_strength = 3, arnr_type = 3, tuning = 0, cq_level = 10, rc_max_intra_bitrate_pct = 0, gf_cbr_boost_pct = 0, screen_content_mode = 0 };




    // Called by vp8e_set_config() and vp8e_encode() only. Must not be called
    // by vp8e_init() because the `error` paramerer (cpi->common.error) will be
    // destroyed by vpx_codec_enc_init_ver() after vp8e_init() returns an error.
    // See the "IMPORTANT" comment in vpx_codec_enc_init_ver().
    private static vpx_codec_err_t update_error_state(vp8_cx_alg_priv* ctx, vpx_internal_error_info* error)
    {
  vpx_codec_err_t res = error->error_code;

  if (res != VPX_CODEC_OK)
    ctx->@base.err_detail = ((error->has_detail) != 0) ? error->detail : null;

  return res;
}

    private static vpx_codec_err_t validate_config(vp8_cx_alg_priv* ctx, vpx_codec_enc_cfg_t* cfg, vp8_extracfg* vp8_cfg, int finalize)
    {
  do {                                                                        if (!(((cfg)-> g_w == ( 1) || (cfg)-> g_w > ( 1)) && (cfg)-> g_w <= ( 16383)))        do {                                   ctx->@base.err_detail = cstr("g_w out of range [1..16383]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0); /* 14 bits available */
  do {                                                                        if (!(((cfg)-> g_h == ( 1) || (cfg)-> g_h > ( 1)) && (cfg)-> g_h <= ( 16383)))        do {                                   ctx->@base.err_detail = cstr("g_h out of range [1..16383]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0); /* 14 bits available */
  do {                                                                        if (!(((cfg)-> g_timebase.den == ( 1) || (cfg)-> g_timebase.den > ( 1)) && (cfg)-> g_timebase.den <= ( 1000000000)))        do {                                   ctx->@base.err_detail = cstr("g_timebase.den out of range [1..1000000000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((cfg)-> g_timebase.num == ( 1) || (cfg)-> g_timebase.num > ( 1)) && (cfg)-> g_timebase.num <= ( 1000000000)))        do {                                   ctx->@base.err_detail = cstr("g_timebase.num out of range [1..1000000000]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((cfg)-> g_profile <= ( 3))) do {                                   ctx->@base.err_detail = cstr("g_profile out of range [..3]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_max_quantizer <= ( 63))) do {                                   ctx->@base.err_detail = cstr("rc_max_quantizer out of range [..63]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_min_quantizer <= ( cfg->rc_max_quantizer))) do {                                   ctx->@base.err_detail = cstr("rc_min_quantizer out of range [..cfg->rc_max_quantizer]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> g_threads <= ( 64))) do {                                   ctx->@base.err_detail = cstr("g_threads out of range [..64]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> g_lag_in_frames <= ( 0))) do {                                   ctx->@base.err_detail = cstr("g_lag_in_frames out of range [..0]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((cfg)-> rc_end_usage == ( VPX_VBR) || (cfg)-> rc_end_usage > ( VPX_VBR)) && (cfg)-> rc_end_usage <= ( VPX_Q)))        do {                                   ctx->@base.err_detail = cstr("rc_end_usage out of range [VPX_VBR..VPX_Q]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_undershoot_pct <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_undershoot_pct out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_overshoot_pct <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_overshoot_pct out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_2pass_vbr_bias_pct <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_2pass_vbr_bias_pct out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((cfg)-> kf_mode == ( VPX_KF_DISABLED) || (cfg)-> kf_mode > ( VPX_KF_DISABLED)) && (cfg)-> kf_mode <= ( VPX_KF_AUTO)))        do {                                   ctx->@base.err_detail = cstr("kf_mode out of range [VPX_KF_DISABLED..VPX_KF_AUTO]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

/* TODO: add spatial re-sampling support and frame dropping in
 * multi-res-encoder.*/
  do {                                                                     if (((!(((cfg)-> rc_resize_allowed) == 0)) ? 1 : 0) != (cfg)-> rc_resize_allowed) do {                                   ctx->@base.err_detail = cstr("rc_resize_allowed expected boolean");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_dropframe_thresh <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_dropframe_thresh out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_resize_up_thresh <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_resize_up_thresh out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                       if (!((cfg)-> rc_resize_down_thresh <= ( 100))) do {                                   ctx->@base.err_detail = cstr("rc_resize_down_thresh out of range [..100]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);

  do {                                                                        if (!(((cfg)-> g_pass == ( VPX_RC_ONE_PASS) || (cfg)-> g_pass > ( VPX_RC_ONE_PASS)) && (cfg)-> g_pass <= ( VPX_RC_ONE_PASS)))        do {                                   ctx->@base.err_detail = cstr("g_pass out of range [VPX_RC_ONE_PASS..VPX_RC_ONE_PASS]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  /* VP8 does not support a lower bound on the keyframe interval in
   * automatic keyframe placement mode.
   */
  if (cfg->kf_mode != VPX_KF_DISABLED && cfg->kf_min_dist != cfg->kf_max_dist &&
      cfg->kf_min_dist > 0)
    do {                                   ctx->@base.err_detail = 
        cstr("kf_min_dist not supported in auto mode, use 0 or kf_max_dist instead.");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);

  do {                                                                     if (((!(((vp8_cfg)-> enable_auto_alt_ref) == 0)) ? 1 : 0) != (vp8_cfg)-> enable_auto_alt_ref) do {                                   ctx->@base.err_detail = cstr("enable_auto_alt_ref expected boolean");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((vp8_cfg)-> cpu_used == ( -16) || (vp8_cfg)-> cpu_used > ( -16)) && (vp8_cfg)-> cpu_used <= ( 16)))        do {                                   ctx->@base.err_detail = cstr("cpu_used out of range [-16..16]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  do {                                                                        if (!(((vp8_cfg)-> noise_sensitivity == ( 0) || (vp8_cfg)-> noise_sensitivity > ( 0)) && (vp8_cfg)-> noise_sensitivity <= ( 0)))        do {                                   ctx->@base.err_detail = cstr("noise_sensitivity out of range [0..0]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  do {                                                                        if (!(((vp8_cfg)-> token_partitions == ( VP8_ONE_TOKENPARTITION) || (vp8_cfg)-> token_partitions > ( VP8_ONE_TOKENPARTITION)) && (vp8_cfg)-> token_partitions <= (
              VP8_EIGHT_TOKENPARTITION)))        do {                                   ctx->@base.err_detail = cstr("token_partitions out of range [VP8_ONE_TOKENPARTITION..VP8_EIGHT_TOKENPARTITION]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((vp8_cfg)-> Sharpness <= ( 7))) do {                                   ctx->@base.err_detail = cstr("Sharpness out of range [..7]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((vp8_cfg)-> arnr_max_frames == ( 0) || (vp8_cfg)-> arnr_max_frames > ( 0)) && (vp8_cfg)-> arnr_max_frames <= ( 15)))        do {                                   ctx->@base.err_detail = cstr("arnr_max_frames out of range [0..15]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((vp8_cfg)-> arnr_strength <= ( 6))) do {                                   ctx->@base.err_detail = cstr("arnr_strength out of range [..6]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  do {                                                                        if (!(((vp8_cfg)-> arnr_type == ( 1) || (vp8_cfg)-> arnr_type > ( 1)) && (vp8_cfg)-> arnr_type <= ( 3)))        do {                                   ctx->@base.err_detail = cstr("arnr_type out of range [1..3]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                        if (!(((vp8_cfg)-> cq_level == ( 0) || (vp8_cfg)-> cq_level > ( 0)) && (vp8_cfg)-> cq_level <= ( 63)))        do {                                   ctx->@base.err_detail = cstr("cq_level out of range [0..63]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
  do {                                                                       if (!((vp8_cfg)-> screen_content_mode <= ( 2))) do {                                   ctx->@base.err_detail = cstr("screen_content_mode out of range [..2]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  if ((finalize != 0) && (cfg->rc_end_usage == VPX_CQ || cfg->rc_end_usage == VPX_Q))
    do {                                                                        if (!(((vp8_cfg)-> cq_level == ( cfg->rc_min_quantizer) || (vp8_cfg)-> cq_level > ( cfg->rc_min_quantizer)) && (vp8_cfg)-> cq_level <= (
                cfg->rc_max_quantizer)))        do {                                   ctx->@base.err_detail = cstr("cq_level out of range [cfg->rc_min_quantizer..cfg->rc_max_quantizer]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  do {                                                                        if (!(((cfg)-> ts_number_layers == ( 1) || (cfg)-> ts_number_layers > ( 1)) && (cfg)-> ts_number_layers <= ( 5)))        do {                                   ctx->@base.err_detail = cstr("ts_number_layers out of range [1..5]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);

  if (cfg->ts_number_layers > 1) {
    uint i;
    do {                                                                       if (!((cfg)-> ts_periodicity <= ( 16))) do {                                   ctx->@base.err_detail = cstr("ts_periodicity out of range [..16]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);

    for (i = 1; i < cfg->ts_number_layers; ++i) {
      if (cfg->ts_target_bitrate[i] <= cfg->ts_target_bitrate[i - 1] &&
          cfg->rc_target_bitrate > 0)
        do {                                   ctx->@base.err_detail = cstr("ts_target_bitrate entries are not strictly increasing");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
    }

    do {                                                                        if (!(((cfg)-> ts_rate_decimator[cfg->ts_number_layers - 1] == ( 1) || (cfg)-> ts_rate_decimator[cfg->ts_number_layers - 1] > ( 1)) && (cfg)-> ts_rate_decimator[cfg->ts_number_layers - 1] <= ( 1)))        do {                                   ctx->@base.err_detail = cstr("ts_rate_decimator[cfg->ts_number_layers-1] out of range [1..1]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);                      } while (0 != 0);
    for (i = cfg->ts_number_layers - 2; i > 0; i--) {
      if (cfg->ts_rate_decimator[i - 1] != 2 * cfg->ts_rate_decimator[i])
        do {                                   ctx->@base.err_detail = cstr("ts_rate_decimator factors are not powers of 2");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
    }

    do {                                                                       if (!((cfg)-> ts_layer_id[i] <= ( cfg->ts_number_layers - 1))) do {                                   ctx->@base.err_detail = cstr("ts_layer_id[i] out of range [..cfg->ts_number_layers-1]");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);    } while (0 != 0);
  }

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

    private static vpx_codec_err_t validate_img(vp8_cx_alg_priv* ctx, vpx_image_t* img)
    {
  switch (img->fmt) {
    case VPX_IMG_FMT_YV12:
    case VPX_IMG_FMT_I420:
    case VPX_IMG_FMT_NV12: break;
    default:
      do {                                   ctx->@base.err_detail = 
          cstr("Invalid image format. Only YV12, I420 and NV12 images are supported");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }

  if ((img->d_w != ctx->cfg.g_w) || (img->d_h != ctx->cfg.g_h))
    do {                                   ctx->@base.err_detail = cstr("Image size must match encoder init configuration size");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t set_vp8e_config(VP8_CONFIG* oxcf, vpx_codec_enc_cfg_t cfg, vp8_extracfg vp8_cfg, vpx_codec_priv_enc_mr_cfg_t* mr_cfg)
    {
  oxcf->multi_threaded = (int)cfg.g_threads;
  oxcf->Version = (int)cfg.g_profile;

  oxcf->Width = (int)cfg.g_w;
  oxcf->Height = (int)cfg.g_h;
  oxcf->timebase = cfg.g_timebase;

  oxcf->error_resilient_mode = cfg.g_error_resilient;

  switch (cfg.g_pass) {
    case VPX_RC_ONE_PASS: oxcf->Mode = MODE_BESTQUALITY; break;
    case VPX_RC_FIRST_PASS: oxcf->Mode = MODE_FIRSTPASS; break;
    case VPX_RC_LAST_PASS: oxcf->Mode = MODE_SECONDPASS_BEST; break;
  }

  if (cfg.g_pass == VPX_RC_FIRST_PASS || cfg.g_pass == VPX_RC_ONE_PASS) {
    oxcf->allow_lag = 0;
    oxcf->lag_in_frames = 0;
  } else {
    oxcf->allow_lag = (((cfg.g_lag_in_frames) > 0) ? 1 : 0);
    oxcf->lag_in_frames = (int)cfg.g_lag_in_frames;
  }

  oxcf->allow_df = ((cfg.rc_dropframe_thresh > 0) ? 1 : 0);
  oxcf->drop_frames_water_mark = (int)cfg.rc_dropframe_thresh;

  oxcf->allow_spatial_resampling = (int)cfg.rc_resize_allowed;
  oxcf->resample_up_water_mark = (int)cfg.rc_resize_up_thresh;
  oxcf->resample_down_water_mark = (int)cfg.rc_resize_down_thresh;

  if (cfg.rc_end_usage == VPX_VBR) {
    oxcf->end_usage = USAGE_LOCAL_FILE_PLAYBACK;
  } else if (cfg.rc_end_usage == VPX_CBR) {
    oxcf->end_usage = USAGE_STREAM_FROM_SERVER;
  } else if (cfg.rc_end_usage == VPX_CQ) {
    oxcf->end_usage = USAGE_CONSTRAINED_QUALITY;
  } else if (cfg.rc_end_usage == VPX_Q) {
    oxcf->end_usage = USAGE_CONSTANT_QUALITY;
  }

  // Cap the target rate to 1000 Mbps to avoid some integer overflows in
  // target bandwidth calculations.
  oxcf->target_bandwidth = VPXMIN(cfg.rc_target_bitrate, 1000000);
  oxcf->rc_max_intra_bitrate_pct = vp8_cfg.rc_max_intra_bitrate_pct;
  oxcf->gf_cbr_boost_pct = vp8_cfg.gf_cbr_boost_pct;

  oxcf->best_allowed_q = (int)cfg.rc_min_quantizer;
  oxcf->worst_allowed_q = (int)cfg.rc_max_quantizer;
  oxcf->cq_level = (int)vp8_cfg.cq_level;
  oxcf->fixed_q = -1;

  oxcf->under_shoot_pct = (int)cfg.rc_undershoot_pct;
  oxcf->over_shoot_pct = (int)cfg.rc_overshoot_pct;

  oxcf->maximum_buffer_size_in_ms = cfg.rc_buf_sz;
  oxcf->starting_buffer_level_in_ms = cfg.rc_buf_initial_sz;
  oxcf->optimal_buffer_level_in_ms = cfg.rc_buf_optimal_sz;

  oxcf->maximum_buffer_size = cfg.rc_buf_sz;
  oxcf->starting_buffer_level = cfg.rc_buf_initial_sz;
  oxcf->optimal_buffer_level = cfg.rc_buf_optimal_sz;

  oxcf->two_pass_vbrbias = (int)cfg.rc_2pass_vbr_bias_pct;
  oxcf->two_pass_vbrmin_section = (int)cfg.rc_2pass_vbr_minsection_pct;
  oxcf->two_pass_vbrmax_section = (int)cfg.rc_2pass_vbr_maxsection_pct;

  oxcf->auto_key =
      ((cfg.kf_mode == VPX_KF_AUTO && cfg.kf_min_dist != cfg.kf_max_dist) ? 1 : 0);
  oxcf->key_freq = (int)cfg.kf_max_dist;

  oxcf->number_of_layers = cfg.ts_number_layers;
  oxcf->periodicity = cfg.ts_periodicity;

  if (oxcf->number_of_layers > 1) {
    memcpy(oxcf->target_bitrate, cfg.ts_target_bitrate,
           (5 * sizeof(uint)));
    memcpy(oxcf->rate_decimator, cfg.ts_rate_decimator,
           (5 * sizeof(uint)));
    memcpy(oxcf->layer_id, cfg.ts_layer_id, (16 * sizeof(uint)));
  }

  _ = mr_cfg;

  oxcf->cpu_used = vp8_cfg.cpu_used;
  if (cfg.g_pass == VPX_RC_FIRST_PASS) {
    oxcf->cpu_used = VPXMAX(4, oxcf->cpu_used);
  }
  oxcf->encode_breakout = (int)vp8_cfg.static_thresh;
  oxcf->play_alternate = (int)vp8_cfg.enable_auto_alt_ref;
  oxcf->noise_sensitivity = (int)vp8_cfg.noise_sensitivity;
  oxcf->Sharpness = (int)vp8_cfg.Sharpness;
  oxcf->token_partitions = (int)vp8_cfg.token_partitions;

  oxcf->two_pass_stats_in = cfg.rc_twopass_stats_in;
  oxcf->output_pkt_list = vp8_cfg.pkt_list;

  oxcf->arnr_max_frames = (int)vp8_cfg.arnr_max_frames;
  oxcf->arnr_strength = (int)vp8_cfg.arnr_strength;
  oxcf->arnr_type = (int)vp8_cfg.arnr_type;

  oxcf->tuning = vp8_cfg.tuning;

  oxcf->screen_content_mode = vp8_cfg.screen_content_mode;

  /*
      printf("Current VP8 Settings: \n");
      printf("target_bandwidth: %d\n", oxcf->target_bandwidth);
      printf("noise_sensitivity: %d\n", oxcf->noise_sensitivity);
      printf("Sharpness: %d\n",    oxcf->Sharpness);
      printf("cpu_used: %d\n",  oxcf->cpu_used);
      printf("Mode: %d\n",     oxcf->Mode);
      printf("auto_key: %d\n",  oxcf->auto_key);
      printf("key_freq: %d\n", oxcf->key_freq);
      printf("end_usage: %d\n", oxcf->end_usage);
      printf("under_shoot_pct: %d\n", oxcf->under_shoot_pct);
      printf("over_shoot_pct: %d\n", oxcf->over_shoot_pct);
      printf("starting_buffer_level: %d\n", oxcf->starting_buffer_level);
      printf("optimal_buffer_level: %d\n",  oxcf->optimal_buffer_level);
      printf("maximum_buffer_size: %d\n", oxcf->maximum_buffer_size);
      printf("fixed_q: %d\n",  oxcf->fixed_q);
      printf("worst_allowed_q: %d\n", oxcf->worst_allowed_q);
      printf("best_allowed_q: %d\n", oxcf->best_allowed_q);
      printf("allow_spatial_resampling: %d\n",  oxcf->allow_spatial_resampling);
      printf("resample_down_water_mark: %d\n", oxcf->resample_down_water_mark);
      printf("resample_up_water_mark: %d\n", oxcf->resample_up_water_mark);
      printf("allow_df: %d\n", oxcf->allow_df);
      printf("drop_frames_water_mark: %d\n", oxcf->drop_frames_water_mark);
      printf("two_pass_vbrbias: %d\n",  oxcf->two_pass_vbrbias);
      printf("two_pass_vbrmin_section: %d\n", oxcf->two_pass_vbrmin_section);
      printf("two_pass_vbrmax_section: %d\n", oxcf->two_pass_vbrmax_section);
      printf("allow_lag: %d\n", oxcf->allow_lag);
      printf("lag_in_frames: %d\n", oxcf->lag_in_frames);
      printf("play_alternate: %d\n", oxcf->play_alternate);
      printf("Version: %d\n", oxcf->Version);
      printf("multi_threaded: %d\n",   oxcf->multi_threaded);
      printf("encode_breakout: %d\n", oxcf->encode_breakout);
  */
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t vp8e_set_config(vp8_cx_alg_priv* ctx, vpx_codec_enc_cfg_t* cfg)
    {
  vpx_codec_err_t res;

  if (cfg->g_w != ctx->cfg.g_w || cfg->g_h != ctx->cfg.g_h) {
    if (cfg->g_lag_in_frames > 1 || cfg->g_pass != VPX_RC_ONE_PASS)
      do {                                   ctx->@base.err_detail = cstr("Cannot change width or height after initialization");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
    if ((((ctx->cpi->initial_width) != 0) && (int)cfg->g_w > ctx->cpi->initial_width) ||
        (((ctx->cpi->initial_height) != 0) && (int)cfg->g_h > ctx->cpi->initial_height))
      do {                                   ctx->@base.err_detail = cstr("Cannot increase width or height larger than their initial values");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);
  }

  /* Prevent increasing lag_in_frames. This check is stricter than it needs
   * to be -- the limit is not increasing past the first lag_in_frames
   * value, but we don't track the initial config, only the last successful
   * config.
   */
  if ((cfg->g_lag_in_frames > ctx->cfg.g_lag_in_frames))
    do {                                   ctx->@base.err_detail = cstr("Cannot increase lag_in_frames");          return VPX_CODEC_INVALID_PARAM;    } while (0 != 0);

  res = validate_config(ctx, cfg, &ctx->vp8_cfg, 0);
  if (res != VPX_CODEC_OK) return res;

  try
  {

  ctx->cpi->common.error.setjmp = 1;
  ctx->cfg = *cfg;
  set_vp8e_config(&ctx->oxcf, ctx->cfg, ctx->vp8_cfg, null);
  vp8_change_config(ctx->cpi, &ctx->oxcf);
  if ((vp8cx_create_encoder_threads(ctx->cpi)) != 0) {
    ctx->cpi->common.error.setjmp = 0;
    return VPX_CODEC_ERROR;
  }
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

    private static vpx_codec_err_t get_quantizer(vp8_cx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return VPX_CODEC_INVALID_PARAM;
  *arg = vp8_get_quantizer(ctx->cpi);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t get_quantizer64(vp8_cx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return VPX_CODEC_INVALID_PARAM;
  *arg = vp8_reverse_trans(vp8_get_quantizer(ctx->cpi));
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t update_extracfg(vp8_cx_alg_priv* ctx, vp8_extracfg* extra_cfg)
    {
  vpx_codec_err_t res = validate_config(ctx, &ctx->cfg, extra_cfg, 0);
  if (res == VPX_CODEC_OK) {
    ctx->vp8_cfg = *extra_cfg;
    set_vp8e_config(&ctx->oxcf, ctx->cfg, ctx->vp8_cfg, null);
    vp8_change_config(ctx->cpi, &ctx->oxcf);
  }
  return res;
}

    private static vpx_codec_err_t set_cpu_used(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.cpu_used = ((int)args);
  // Use fastest speed setting (speed 16 or -16) if it's set beyond the range.
  extra_cfg.cpu_used = VPXMIN(16, extra_cfg.cpu_used);
  extra_cfg.cpu_used = VPXMAX(-16, extra_cfg.cpu_used);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_enable_auto_alt_ref(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.enable_auto_alt_ref = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_noise_sensitivity(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.noise_sensitivity = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_sharpness(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.Sharpness = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_static_thresh(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.static_thresh = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_token_partitions(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.token_partitions = ((uint)((int)args));
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_arnr_max_frames(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.arnr_max_frames = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_arnr_strength(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.arnr_strength = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_arnr_type(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.arnr_type = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_tuning(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.tuning = ((int)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_cq_level(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.cq_level = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_rc_max_intra_bitrate_pct(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.rc_max_intra_bitrate_pct =
      ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_rc_gf_cbr_boost_pct(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.gf_cbr_boost_pct = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t set_screen_content_mode(vp8_cx_alg_priv* ctx, va_list args)
    {
  vp8_extracfg extra_cfg = ctx->vp8_cfg;
  extra_cfg.screen_content_mode = ((uint)args);
  return update_extracfg(ctx, &extra_cfg);
}

    private static vpx_codec_err_t ctrl_set_rtc_external_ratectrl(vp8_cx_alg_priv* ctx, va_list args)
    {
  VP8_COMP* cpi = ctx->cpi;
  uint data = ((uint)args);
  if (data != 0) {
    cpi->cyclic_refresh_mode_enabled = 0;
    cpi->rt_always_update_correction_factor = 1;
    cpi->rt_drop_recode_on_overshoot = 0;
  }
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t vp8e_mr_alloc_mem(vpx_codec_enc_cfg_t* cfg, void** mem_loc)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;

  _ = cfg;
  _ = mem_loc;
  return res;
}

    private static vpx_codec_err_t vp8e_init(vpx_codec_ctx_t* ctx, vpx_codec_priv_enc_mr_cfg_t* mr_cfg)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;

  vp8_rtcd();
  vpx_dsp_rtcd();
  vpx_scale_rtcd();

  if ((ctx->priv) == null) {
    vp8_cx_alg_priv* priv = (vp8_cx_alg_priv *)vpx_calloc(1, sizeof(vp8_cx_alg_priv));

    if (priv == null) {
      return VPX_CODEC_MEM_ERROR;
    }

    ctx->priv = (vpx_codec_priv_t *)priv;
    ctx->priv->init_flags = ctx->init_flags;

    if ((ctx->config.enc) != null) {
      /* Update the reference to the config structure to an
       * internal copy.
       */
      priv->cfg = *ctx->config.enc;
      ctx->config.enc = &priv->cfg;
    }

    priv->vp8_cfg = default_extracfg;
    priv->vp8_cfg.pkt_list = &priv->pkt_list.head;

    priv->cx_data_sz = priv->cfg.g_w * priv->cfg.g_h * 3 / 2 * 2;

    if (priv->cx_data_sz < 32768) priv->cx_data_sz = 32768;

    priv->cx_data = (byte*)(malloc(priv->cx_data_sz));

    if ((priv->cx_data) == null) {
      priv->cx_data_sz = 0;
      return VPX_CODEC_MEM_ERROR;
    }

    if (mr_cfg != null) {
      ctx->priv->enc.total_encoders = mr_cfg->mr_total_resolutions;
    } else {
      ctx->priv->enc.total_encoders = 1;
    }

    vp8_initialize_enc();

    res = validate_config(priv, &priv->cfg, &priv->vp8_cfg, 0);

    if (res == 0) {
      priv->pts_offset_initialized = 0;
      priv->timestamp_ratio.den = priv->cfg.g_timebase.den;
      priv->timestamp_ratio.num = (int64_t)priv->cfg.g_timebase.num;
      priv->timestamp_ratio.num *= TICKS_PER_SEC;
      reduce_ratio(&priv->timestamp_ratio);

      set_vp8e_config(&priv->oxcf, priv->cfg, priv->vp8_cfg, mr_cfg);
      priv->cpi = vp8_create_compressor(&priv->oxcf);
      if ((priv->cpi) == null) res = VPX_CODEC_MEM_ERROR;
    }
  }

  return res;
}

    private static vpx_codec_err_t vp8e_destroy(vp8_cx_alg_priv* ctx)
    {

  free(ctx->cx_data);
  vp8_remove_compressor(&ctx->cpi);
  vpx_free(ctx);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t image2yuvconfig(vpx_image_t* img, YV12_BUFFER_CONFIG* yv12)
    {
  int y_w = (int)(img->d_w);
  int y_h = (int)(img->d_h);
  int uv_w = (int)((img->d_w + 1) / 2);
  int uv_h = (int)((img->d_h + 1) / 2);
  vpx_codec_err_t res = VPX_CODEC_OK;
  yv12->y_buffer = img->planes[VPX_PLANE_Y];
  yv12->u_buffer = img->planes[VPX_PLANE_U];
  yv12->v_buffer = img->planes[VPX_PLANE_V];

  yv12->y_crop_width = y_w;
  yv12->y_crop_height = y_h;
  yv12->y_width = y_w;
  yv12->y_height = y_h;
  yv12->uv_crop_width = uv_w;
  yv12->uv_crop_height = uv_h;
  yv12->uv_width = uv_w;
  yv12->uv_height = uv_h;

  yv12->y_stride = img->stride[VPX_PLANE_Y];
  yv12->uv_stride = img->stride[VPX_PLANE_U];

  yv12->border = (int)((img->stride[VPX_PLANE_Y] - img->w) / 2);
  return res;
}

    private static vpx_codec_err_t pick_quickcompress_mode(vp8_cx_alg_priv* ctx, uint duration, vpx_enc_deadline_t deadline)
    {
  int new_qc;

  _ = duration;
  new_qc = MODE_REALTIME;

  if (deadline == VPX_DL_REALTIME) {
    new_qc = MODE_REALTIME;
  } else if (ctx->cfg.g_pass == VPX_RC_FIRST_PASS) {
    new_qc = MODE_FIRSTPASS;
  } else if (ctx->cfg.g_pass == VPX_RC_LAST_PASS) {
    new_qc =
        (new_qc == MODE_BESTQUALITY) ? MODE_SECONDPASS_BEST : MODE_SECONDPASS;
  }

  if (ctx->oxcf.Mode != new_qc) {
    ctx->oxcf.Mode = new_qc;
    vp8_change_config(ctx->cpi, &ctx->oxcf);
  }
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t set_reference_and_update(vp8_cx_alg_priv* ctx, vpx_enc_frame_flags_t flags)
    {
  /* Handle Flags */
  if ((((flags & VP8_EFLAG_NO_UPD_GF) != 0) && ((flags & VP8_EFLAG_FORCE_GF) != 0)) ||
      (((flags & VP8_EFLAG_NO_UPD_ARF) != 0) && ((flags & VP8_EFLAG_FORCE_ARF) != 0))) {
    ctx->@base.err_detail = cstr("Conflicting flags.");
    return VPX_CODEC_INVALID_PARAM;
  }

  if ((flags &
      (VP8_EFLAG_NO_REF_LAST | VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF)) != 0) {
    int @ref = 7;

    if ((flags & VP8_EFLAG_NO_REF_LAST) != 0) @ref ^= VP8_LAST_FRAME;

    if ((flags & VP8_EFLAG_NO_REF_GF) != 0) @ref ^= VP8_GOLD_FRAME;

    if ((flags & VP8_EFLAG_NO_REF_ARF) != 0) @ref ^= VP8_ALTR_FRAME;

    vp8_use_as_reference(ctx->cpi, @ref);
  }

  if ((flags &
      (VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF |
       VP8_EFLAG_FORCE_GF | VP8_EFLAG_FORCE_ARF)) != 0) {
    int upd = 7;

    if ((flags & VP8_EFLAG_NO_UPD_LAST) != 0) upd ^= VP8_LAST_FRAME;

    if ((flags & VP8_EFLAG_NO_UPD_GF) != 0) upd ^= VP8_GOLD_FRAME;

    if ((flags & VP8_EFLAG_NO_UPD_ARF) != 0) upd ^= VP8_ALTR_FRAME;

    vp8_update_reference(ctx->cpi, upd);
  }

  if ((flags & VP8_EFLAG_NO_UPD_ENTROPY) != 0) {
    vp8_update_entropy(ctx->cpi, 0);
  }

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t vp8e_encode(vp8_cx_alg_priv* ctx, vpx_image_t* img, vpx_codec_pts_t pts, uint duration, vpx_enc_frame_flags_t enc_flags, vpx_enc_deadline_t deadline)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;
  // Make a copy as volatile to avoid -Wclobbered with longjmp.
  vpx_enc_frame_flags_t flags = enc_flags;
  vpx_codec_pts_t pts_val = pts;

  if ((ctx->cfg.rc_target_bitrate) == 0) {
    return res;
  }

  if (img != null) res = validate_img(ctx, img);

  if (res == 0) res = validate_config(ctx, &ctx->cfg, &ctx->vp8_cfg, 1);

  if (res == 0) res = pick_quickcompress_mode(ctx, duration, deadline);
  ctx->pkt_list.alloc.head.cnt = 0;
  ctx->pkt_list.alloc.head.max = 64;   // vpx_codec_pkt_list_init: NELEMENTS(alloc.pkts)

  // If no flags are set in the encode call, then use the frame flags as
  // defined via the control function: vp8e_set_frame_flags.
  if (flags == 0) {
    flags = ctx->control_frame_flags;
  }
  ctx->control_frame_flags = 0;

  if (res == 0) res = set_reference_and_update(ctx, flags);

  /* Handle fixed keyframe intervals */
  if (ctx->cfg.kf_mode == VPX_KF_AUTO &&
      ctx->cfg.kf_min_dist == ctx->cfg.kf_max_dist) {
    if (++ctx->fixed_kf_cntr > ctx->cfg.kf_min_dist) {
      flags |= VPX_EFLAG_FORCE_KF;
      ctx->fixed_kf_cntr = 1;
    }
  }

  /* Initialize the encoder instance on the first frame*/
  if ((res == 0) && ((ctx->cpi) != null)) {
    uint lib_flags;
    int64_t dst_time_stamp; int64_t dst_end_time_stamp;
    size_t size; size_t cx_data_sz;
    byte* cx_data;
    byte* cx_data_end;
    int comp_data_state = 0;

    try
    {
    ctx->cpi->common.error.setjmp = 1;

    /* Set up internal flags */
    if ((ctx->@base.init_flags & VPX_CODEC_USE_PSNR) != 0) {
      ((VP8_COMP *)ctx->cpi)->b_calculate_psnr = 1;
    }

    if ((ctx->@base.init_flags & VPX_CODEC_USE_OUTPUT_PARTITION) != 0) {
      ((VP8_COMP *)ctx->cpi)->output_partition = 1;
    }

    /* Convert API flags to internal codec lib flags */
    lib_flags = (uint)(((flags & VPX_EFLAG_FORCE_KF) != 0) ? FRAMEFLAGS_KEY : 0);

    if (img != null) {
      YV12_BUFFER_CONFIG sd;

      if ((ctx->pts_offset_initialized) == 0) {
        ctx->pts_offset = pts_val;
        ctx->pts_offset_initialized = 1;
      }
      if (pts_val < ctx->pts_offset) {
        vpx_internal_error(&ctx->cpi->common.error, VPX_CODEC_INVALID_PARAM,
                           "pts is smaller than initial pts");
      }
      pts_val -= ctx->pts_offset;
      if (pts_val > INT64_MAX / ctx->timestamp_ratio.num) {
        vpx_internal_error(
            &ctx->cpi->common.error, VPX_CODEC_INVALID_PARAM,
            "conversion of relative pts to ticks would overflow");
      }
      dst_time_stamp =
          pts_val * ctx->timestamp_ratio.num / ctx->timestamp_ratio.den;
      if (pts_val > INT64_MAX - (int64_t)duration) {
        vpx_internal_error(&ctx->cpi->common.error, VPX_CODEC_INVALID_PARAM,
                           "relative pts + duration is too big");
      }
      vpx_codec_pts_t pts_end = pts_val + (int64_t)duration;
      if (pts_end > INT64_MAX / ctx->timestamp_ratio.num) {
        vpx_internal_error(
            &ctx->cpi->common.error, VPX_CODEC_INVALID_PARAM,
            "conversion of relative pts + duration to ticks would overflow");
      }
      dst_end_time_stamp =
          pts_end * ctx->timestamp_ratio.num / ctx->timestamp_ratio.den;

      res = image2yuvconfig(img, &sd);

      if ((vp8_receive_raw_frame(ctx->cpi, ctx->next_frame_flag | lib_flags, &sd,
                                dst_time_stamp, dst_end_time_stamp)) != 0) {
        VP8_COMP* cpi = (VP8_COMP *)ctx->cpi;
        res = update_error_state(ctx, &cpi->common.error);
      }

      /* reset for next frame */
      ctx->next_frame_flag = 0;
    }

    cx_data = ctx->cx_data;
    cx_data_sz = ctx->cx_data_sz;
    cx_data_end = ctx->cx_data + cx_data_sz;
    lib_flags = 0;

    while (cx_data_sz >= ctx->cx_data_sz / 2) {
      comp_data_state = vp8_get_compressed_data(
          ctx->cpi, &lib_flags, &size, cx_data, cx_data_end, &dst_time_stamp,
          &dst_end_time_stamp, ((img == null) ? 1 : 0));

      if (comp_data_state == VPX_CODEC_CORRUPT_FRAME) {
        ctx->cpi->common.error.setjmp = 0;
        return VPX_CODEC_CORRUPT_FRAME;
      } else if (comp_data_state == -1) {
        break;
      }

      if (size != 0) {
        vpx_codec_pts_t round; vpx_codec_pts_t delta;
        vpx_codec_cx_pkt_t pkt;
        VP8_COMP* cpi = (VP8_COMP *)ctx->cpi;

        /* Add the frame packet to the list of returned packets. */
        round = (vpx_codec_pts_t)ctx->timestamp_ratio.num / 2;
        if (round > 0) --round;
        delta = (dst_end_time_stamp - dst_time_stamp);
        pkt.kind = VPX_CODEC_CX_FRAME_PKT;
        pkt.data.frame.pts =
            (dst_time_stamp * ctx->timestamp_ratio.den + round) /
                ctx->timestamp_ratio.num +
            ctx->pts_offset;
        pkt.data.frame.duration =
            (uint)((delta * ctx->timestamp_ratio.den + round) /
                            ctx->timestamp_ratio.num);
        pkt.data.frame.flags = lib_flags << 16;
        pkt.data.frame.width[0] = (uint)(cpi->common.Width);
        pkt.data.frame.height[0] = (uint)(cpi->common.Height);
        pkt.data.frame.spatial_layer_encoded[0] = 1;

        if ((lib_flags & FRAMEFLAGS_KEY) != 0) {
          pkt.data.frame.flags |= VPX_FRAME_IS_KEY;
        }

        if ((cpi->common.show_frame) == 0) {
          pkt.data.frame.flags |= VPX_FRAME_IS_INVISIBLE;

          /* This timestamp should be as close as possible to the
           * prior PTS so that if a decoder uses pts to schedule when
           * to do this, we start right after last frame was decoded.
           * Invisible frames have no duration.
           */
          pkt.data.frame.pts =
              ((cpi->last_time_stamp_seen * ctx->timestamp_ratio.den + round) /
               ctx->timestamp_ratio.num) +
              ctx->pts_offset + 1;
          pkt.data.frame.duration = 0;
        }

        if ((cpi->droppable) != 0) pkt.data.frame.flags |= VPX_FRAME_IS_DROPPABLE;

        if ((cpi->output_partition) != 0) {
          int i;
          int num_partitions = (1 << cpi->common.multi_token_partition) + 1;

          pkt.data.frame.flags |= VPX_FRAME_IS_FRAGMENT;

          for (i = 0; i < num_partitions; ++i) {
            pkt.data.frame.buf = cx_data;
            cx_data += cpi->partition_sz[i];
            cx_data_sz -= cpi->partition_sz[i];
            pkt.data.frame.sz = cpi->partition_sz[i];
            pkt.data.frame.partition_id = i;
            /* don't set the fragment bit for the last partition */
            if (i == (num_partitions - 1)) {
              pkt.data.frame.flags &= ~VPX_FRAME_IS_FRAGMENT;
            }
            vpx_codec_pkt_list_add(&ctx->pkt_list.head, &pkt);
          }
        } else {
          pkt.data.frame.buf = cx_data;
          pkt.data.frame.sz = size;
          pkt.data.frame.partition_id = -1;
          vpx_codec_pkt_list_add(&ctx->pkt_list.head, &pkt);
          cx_data += size;
          cx_data_sz -= size;
        }
      }
    }
    ctx->cpi->common.error.setjmp = 0;
    }
    catch (VpxInternalError e) when (e.Info == &ctx->cpi->common.error)
    {
      ctx->cpi->common.error.setjmp = 0;
      res = update_error_state(ctx, &ctx->cpi->common.error);
      ;
      return res;
    }
}

  return res;
}

    private static vpx_codec_cx_pkt_t* vp8e_get_cxdata(vp8_cx_alg_priv* ctx, vpx_codec_iter_t* iter)
    {
  return vpx_codec_pkt_list_get(&ctx->pkt_list.head, iter);
}

    private static vpx_codec_err_t vp8e_set_reference(vp8_cx_alg_priv* ctx, va_list args)
    {
  vpx_ref_frame_t* data = ((vpx_ref_frame_t*)args);

  if (data != null) {
    vpx_ref_frame_t* frame = (vpx_ref_frame_t *)data;
    YV12_BUFFER_CONFIG sd;

    image2yuvconfig(&frame->img, &sd);
    vp8_set_reference(ctx->cpi, frame->frame_type, &sd);
    return VPX_CODEC_OK;
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8e_get_reference(vp8_cx_alg_priv* ctx, va_list args)
    {
  vpx_ref_frame_t* data = ((vpx_ref_frame_t*)args);

  if (data != null) {
    vpx_ref_frame_t* frame = (vpx_ref_frame_t *)data;
    YV12_BUFFER_CONFIG sd;

    image2yuvconfig(&frame->img, &sd);
    vp8_get_reference(ctx->cpi, frame->frame_type, &sd);
    return VPX_CODEC_OK;
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8e_set_previewpp(vp8_cx_alg_priv* ctx, va_list args)
    {
  _ = ctx;
  _ = args;
  return VPX_CODEC_INCAPABLE;
}

    private static vpx_image_t* vp8e_get_preview(vp8_cx_alg_priv* ctx)
    {
  YV12_BUFFER_CONFIG sd;
  vp8_ppflags_t flags;
  memset(&flags, 0, sizeof(vp8_ppflags_t));

  if ((ctx->preview_ppcfg.post_proc_flag) != 0) {
    flags.post_proc_flag = ctx->preview_ppcfg.post_proc_flag;
    flags.deblocking_level = ctx->preview_ppcfg.deblocking_level;
    flags.noise_level = ctx->preview_ppcfg.noise_level;
  }

  if (0 == vp8_get_preview_raw_frame(ctx->cpi, &sd, &flags)) {
    /*
    vpx_img_wrap(&ctx->preview_img, VPX_IMG_FMT_YV12,
        sd.y_width + 2*VP8BORDERINPIXELS,
        sd.y_height + 2*VP8BORDERINPIXELS,
        1,
        sd.buffer_alloc);
    vpx_img_set_rect(&ctx->preview_img,
        VP8BORDERINPIXELS, VP8BORDERINPIXELS,
        sd.y_width, sd.y_height);
        */

    ctx->preview_img.bps = 12;
    ctx->preview_img.planes[VPX_PLANE_Y] = sd.y_buffer;
    ctx->preview_img.planes[VPX_PLANE_U] = sd.u_buffer;
    ctx->preview_img.planes[VPX_PLANE_V] = sd.v_buffer;

    ctx->preview_img.fmt = VPX_IMG_FMT_I420;
    ctx->preview_img.x_chroma_shift = 1;
    ctx->preview_img.y_chroma_shift = 1;

    ctx->preview_img.d_w = (uint)sd.y_width;
    ctx->preview_img.d_h = (uint)sd.y_height;
    ctx->preview_img.stride[VPX_PLANE_Y] = sd.y_stride;
    ctx->preview_img.stride[VPX_PLANE_U] = sd.uv_stride;
    ctx->preview_img.stride[VPX_PLANE_V] = sd.uv_stride;
    ctx->preview_img.w = (uint)sd.y_width;
    ctx->preview_img.h = (uint)sd.y_height;

    return &ctx->preview_img;
  } else {
    return null;
  }
}

    private static vpx_codec_err_t vp8e_set_frame_flags(vp8_cx_alg_priv* ctx, va_list args)
    {
  int frame_flags = ((int)args);
  ctx->control_frame_flags = frame_flags;
  return set_reference_and_update(ctx, frame_flags);
}

    private static vpx_codec_err_t vp8e_set_temporal_layer_id(vp8_cx_alg_priv* ctx, va_list args)
    {
  int layer_id = ((int)args);
  if (layer_id < 0 || layer_id >= (int)ctx->cfg.ts_number_layers) {
    return VPX_CODEC_INVALID_PARAM;
  }
  ctx->cpi->temporal_layer_id = layer_id;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t vp8e_set_roi_map(vp8_cx_alg_priv* ctx, va_list args)
    {
  vpx_roi_map_t* data = ((vpx_roi_map_t*)args);

  if (data != null) {
    vpx_roi_map_t* roi = (vpx_roi_map_t *)data;

    if ((vp8_set_roimap(ctx->cpi, roi->roi_map, roi->rows, roi->cols,
                        roi->delta_q, roi->delta_lf, roi->static_threshold)) == 0) {
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_INVALID_PARAM;
    }
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8e_set_activemap(vp8_cx_alg_priv* ctx, va_list args)
    {
  vpx_active_map_t* data = ((vpx_active_map_t*)args);

  if (data != null) {
    vpx_active_map_t* map = (vpx_active_map_t *)data;

    if ((vp8_set_active_map(ctx->cpi, map->active_map, map->rows, map->cols)) == 0) {
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_INVALID_PARAM;
    }
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8e_set_scalemode(vp8_cx_alg_priv* ctx, va_list args)
    {
  vpx_scaling_mode_t* data = ((vpx_scaling_mode_t*)args);

  if (data != null) {
    int res;
    vpx_scaling_mode_t scalemode = *(vpx_scaling_mode_t *)data;
    res = vp8_set_internal_size(ctx->cpi, scalemode.h_scaling_mode,
                                scalemode.v_scaling_mode);

    if (res == 0) {
      /*force next frame a key frame to effect scaling mode */
      ctx->next_frame_flag |= FRAMEFLAGS_KEY;
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_INVALID_PARAM;
    }
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static readonly vpx_codec_ctrl_fn_map_t* vp8e_ctf_maps = vp8e_ctf_maps__init();

    private static vpx_codec_ctrl_fn_map_t* vp8e_ctf_maps__init()
    {
        vpx_codec_ctrl_fn_map_t* p = Tab.Zeroed<vpx_codec_ctrl_fn_map_t>(26);
        p[0].ctrl_id = unchecked((int)(VP8_SET_REFERENCE));
        p[0].fn = ctrl(&vp8e_set_reference);
        p[1].ctrl_id = unchecked((int)(VP8_COPY_REFERENCE));
        p[1].fn = ctrl(&vp8e_get_reference);
        p[2].ctrl_id = unchecked((int)(VP8_SET_POSTPROC));
        p[2].fn = ctrl(&vp8e_set_previewpp);
        p[3].ctrl_id = unchecked((int)(VP8E_SET_FRAME_FLAGS));
        p[3].fn = ctrl(&vp8e_set_frame_flags);
        p[4].ctrl_id = unchecked((int)(VP8E_SET_TEMPORAL_LAYER_ID));
        p[4].fn = ctrl(&vp8e_set_temporal_layer_id);
        p[5].ctrl_id = unchecked((int)(VP8E_SET_ROI_MAP));
        p[5].fn = ctrl(&vp8e_set_roi_map);
        p[6].ctrl_id = unchecked((int)(VP8E_SET_ACTIVEMAP));
        p[6].fn = ctrl(&vp8e_set_activemap);
        p[7].ctrl_id = unchecked((int)(VP8E_SET_SCALEMODE));
        p[7].fn = ctrl(&vp8e_set_scalemode);
        p[8].ctrl_id = unchecked((int)(VP8E_SET_CPUUSED));
        p[8].fn = ctrl(&set_cpu_used);
        p[9].ctrl_id = unchecked((int)(VP8E_SET_NOISE_SENSITIVITY));
        p[9].fn = ctrl(&set_noise_sensitivity);
        p[10].ctrl_id = unchecked((int)(VP8E_SET_ENABLEAUTOALTREF));
        p[10].fn = ctrl(&set_enable_auto_alt_ref);
        p[11].ctrl_id = unchecked((int)(VP8E_SET_SHARPNESS));
        p[11].fn = ctrl(&set_sharpness);
        p[12].ctrl_id = unchecked((int)(VP8E_SET_STATIC_THRESHOLD));
        p[12].fn = ctrl(&set_static_thresh);
        p[13].ctrl_id = unchecked((int)(VP8E_SET_TOKEN_PARTITIONS));
        p[13].fn = ctrl(&set_token_partitions);
        p[14].ctrl_id = unchecked((int)(VP8E_GET_LAST_QUANTIZER));
        p[14].fn = ctrl(&get_quantizer);
        p[15].ctrl_id = unchecked((int)(VP8E_GET_LAST_QUANTIZER_64));
        p[15].fn = ctrl(&get_quantizer64);
        p[16].ctrl_id = unchecked((int)(VP8E_SET_ARNR_MAXFRAMES));
        p[16].fn = ctrl(&set_arnr_max_frames);
        p[17].ctrl_id = unchecked((int)(VP8E_SET_ARNR_STRENGTH));
        p[17].fn = ctrl(&set_arnr_strength);
        p[18].ctrl_id = unchecked((int)(VP8E_SET_ARNR_TYPE));
        p[18].fn = ctrl(&set_arnr_type);
        p[19].ctrl_id = unchecked((int)(VP8E_SET_TUNING));
        p[19].fn = ctrl(&set_tuning);
        p[20].ctrl_id = unchecked((int)(VP8E_SET_CQ_LEVEL));
        p[20].fn = ctrl(&set_cq_level);
        p[21].ctrl_id = unchecked((int)(VP8E_SET_MAX_INTRA_BITRATE_PCT));
        p[21].fn = ctrl(&set_rc_max_intra_bitrate_pct);
        p[22].ctrl_id = unchecked((int)(VP8E_SET_SCREEN_CONTENT_MODE));
        p[22].fn = ctrl(&set_screen_content_mode);
        p[23].ctrl_id = unchecked((int)(VP8E_SET_GF_CBR_BOOST_PCT));
        p[23].fn = ctrl(&ctrl_set_rc_gf_cbr_boost_pct);
        p[24].ctrl_id = unchecked((int)(VP8E_SET_RTC_EXTERNAL_RATECTRL));
        p[24].fn = ctrl(&ctrl_set_rtc_external_ratectrl);
        p[25].ctrl_id = unchecked((int)(-1));
        p[25].fn = null;
        return p;
    }

    private static readonly vpx_codec_enc_cfg_map_t* vp8e_usage_cfg_map = vp8e_usage_cfg_map__init();

    private static vpx_codec_enc_cfg_map_t* vp8e_usage_cfg_map__init()
    {
        vpx_codec_enc_cfg_map_t* p = Tab.Zeroed<vpx_codec_enc_cfg_map_t>(1);
        p[0].usage = unchecked((int)(0));
        p[0].cfg.g_usage = unchecked((uint)(0));
        p[0].cfg.g_threads = unchecked((uint)(0));
        p[0].cfg.g_profile = unchecked((uint)(0));
        p[0].cfg.g_w = unchecked((uint)(320));
        p[0].cfg.g_h = unchecked((uint)(240));
        p[0].cfg.g_bit_depth = unchecked((int)(VPX_BITS_8));
        p[0].cfg.g_input_bit_depth = unchecked((uint)(8));
        p[0].cfg.g_timebase.num = unchecked((int)(1));
        p[0].cfg.g_timebase.den = unchecked((int)(30));
        p[0].cfg.g_error_resilient = unchecked((uint)(0));
        p[0].cfg.g_pass = unchecked((int)(VPX_RC_ONE_PASS));
        p[0].cfg.g_lag_in_frames = unchecked((uint)(0));
        p[0].cfg.rc_dropframe_thresh = unchecked((uint)(0));
        p[0].cfg.rc_resize_allowed = unchecked((uint)(0));
        p[0].cfg.rc_scaled_width = unchecked((uint)(1));
        p[0].cfg.rc_scaled_height = unchecked((uint)(1));
        p[0].cfg.rc_resize_up_thresh = unchecked((uint)(60));
        p[0].cfg.rc_resize_down_thresh = unchecked((uint)(30));
        p[0].cfg.rc_end_usage = unchecked((int)(VPX_VBR));
        p[0].cfg.rc_twopass_stats_in.sz = 0;
        p[0].cfg.rc_firstpass_mb_stats_in.sz = 0;
        p[0].cfg.rc_target_bitrate = unchecked((uint)(256));
        p[0].cfg.rc_min_quantizer = unchecked((uint)(4));
        p[0].cfg.rc_max_quantizer = unchecked((uint)(63));
        p[0].cfg.rc_undershoot_pct = unchecked((uint)(100));
        p[0].cfg.rc_overshoot_pct = unchecked((uint)(100));
        p[0].cfg.rc_buf_sz = unchecked((uint)(6000));
        p[0].cfg.rc_buf_initial_sz = unchecked((uint)(4000));
        p[0].cfg.rc_buf_optimal_sz = unchecked((uint)(5000));
        p[0].cfg.rc_2pass_vbr_bias_pct = unchecked((uint)(50));
        p[0].cfg.rc_2pass_vbr_minsection_pct = unchecked((uint)(0));
        p[0].cfg.rc_2pass_vbr_maxsection_pct = unchecked((uint)(400));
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

    private static vpx_codec_control_fn_t ctrl(delegate*<vp8_cx_alg_priv*, va_list, vpx_codec_err_t> f) => (vpx_codec_control_fn_t)(void*)f;

    // In native memory, so its address can be given out.
    private static readonly vpx_codec_iface_t* vpx_codec_vp8_cx_algo = make_vpx_codec_vp8_cx();

    internal static vpx_codec_iface_t* vpx_codec_vp8_cx() { return vpx_codec_vp8_cx_algo; }

    // CODEC_INTERFACE(vpx_codec_vp8_cx) = { ... }
    private static vpx_codec_iface_t* make_vpx_codec_vp8_cx()
    {
        vpx_codec_iface_t* iface = Tab.Zeroed<vpx_codec_iface_t>(1);
        iface->name = cstr("WebM Project VP8 Encoder");
        iface->abi_version = VPX_CODEC_INTERNAL_ABI_VERSION;
        iface->caps = VPX_CODEC_CAP_ENCODER | VPX_CODEC_CAP_PSNR | VPX_CODEC_CAP_OUTPUT_PARTITION;
        iface->init = &vp8e_init;
        iface->destroy = (vpx_codec_destroy_fn_t)(void*)(delegate*<vp8_cx_alg_priv*, vpx_codec_err_t>)&vp8e_destroy;
        iface->ctrl_maps = vp8e_ctf_maps;
        iface->enc.cfg_map_count = 1;
        iface->enc.cfg_maps = vp8e_usage_cfg_map;
        iface->enc.encode = (vpx_codec_encode_fn_t)(void*)(delegate*<vp8_cx_alg_priv*, vpx_image_t*, vpx_codec_pts_t, uint, vpx_enc_frame_flags_t, vpx_enc_deadline_t, vpx_codec_err_t>)&vp8e_encode;
        iface->enc.get_cx_data = (vpx_codec_get_cx_data_fn_t)(void*)(delegate*<vp8_cx_alg_priv*, vpx_codec_iter_t*, vpx_codec_cx_pkt_t*>)&vp8e_get_cxdata;
        iface->enc.cfg_set = (vpx_codec_enc_config_set_fn_t)(void*)(delegate*<vp8_cx_alg_priv*, vpx_codec_enc_cfg_t*, vpx_codec_err_t>)&vp8e_set_config;
        iface->enc.get_preview = (vpx_codec_get_preview_frame_fn_t)(void*)(delegate*<vp8_cx_alg_priv*, vpx_image_t*>)&vp8e_get_preview;
        iface->enc.mr_get_mem_loc = &vp8e_mr_alloc_mem;
        return iface;
    }
}

internal unsafe struct vp8_extracfg
{
    public vpx_codec_pkt_list* pkt_list;
    public int cpu_used;
    public uint enable_auto_alt_ref;
    public uint noise_sensitivity;
    public uint Sharpness;
    public uint static_thresh;
    public uint token_partitions;
    public uint arnr_max_frames;
    public uint arnr_strength;
    public uint arnr_type;
    public vp8e_tuning tuning;
    public uint cq_level;
    public uint rc_max_intra_bitrate_pct;
    public uint gf_cbr_boost_pct;
    public uint screen_content_mode;
}

// C: struct vpx_codec_alg_priv (each codec interface defines its own).
internal unsafe struct vp8_cx_alg_priv
{
    public vpx_codec_priv_t @base;
    public vpx_codec_enc_cfg_t cfg;
    public vp8_extracfg vp8_cfg;
    public vpx_rational64_t timestamp_ratio;
    public vpx_codec_pts_t pts_offset;
    public byte pts_offset_initialized;
    public VP8_CONFIG oxcf;
    public VP8_COMP* cpi;
    public byte* cx_data;
    public uint cx_data_sz;
    public vpx_image_t preview_img;
    public uint next_frame_flag;
    public vp8_postproc_cfg_t preview_ppcfg;
    public vp8_cx_alg_priv_pkt_list pkt_list;
    public uint fixed_kf_cntr;
    public vpx_enc_frame_flags_t control_frame_flags;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct vp8_cx_alg_priv_pkt_list
{
    [FieldOffset(0)] public vpx_codec_pkt_list head;
    [FieldOffset(0)] public vp8_cx_alg_priv_pkt_list_alloc alloc;
}

internal unsafe struct vp8_cx_alg_priv_pkt_list_alloc
{
    public vpx_codec_pkt_list head;
    public A64<vpx_codec_cx_pkt_t> pkts;
}
