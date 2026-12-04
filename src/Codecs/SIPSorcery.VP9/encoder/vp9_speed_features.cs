//-----------------------------------------------------------------------------
// Filename: vp9_speed_features.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_speed_features.h
//  - vp9/encoder/vp9_speed_features.c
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

internal static unsafe partial class vp9_speed_features
{
    // ---- vp9_speed_features.h ----

    // enum (anonymous)
    internal const int INTRA_ALL = (1<<DC_PRED)|(1<<V_PRED)|(1<<H_PRED)|(1<<D45_PRED)|(1<<D135_PRED)|(1<<D117_PRED)|(1<<D153_PRED)|(1<<D207_PRED)|(1<<D63_PRED)|(1<<TM_PRED);
    internal const int INTRA_DC = (1<<DC_PRED);
    internal const int INTRA_DC_TM = (1<<DC_PRED)|(1<<TM_PRED);
    internal const int INTRA_DC_H_V = (1<<DC_PRED)|(1<<V_PRED)|(1<<H_PRED);
    internal const int INTRA_DC_TM_H_V = (1<<DC_PRED)|(1<<TM_PRED)|(1<<V_PRED)|(1<<H_PRED);

    // enum (anonymous)
    internal const int INTER_ALL = (1<<NEARESTMV)|(1<<NEARMV)|(1<<ZEROMV)|(1<<NEWMV);
    internal const int INTER_NEAREST = (1<<NEARESTMV);
    internal const int INTER_NEAREST_NEW = (1<<NEARESTMV)|(1<<NEWMV);
    internal const int INTER_NEAREST_ZERO = (1<<NEARESTMV)|(1<<ZEROMV);
    internal const int INTER_NEAREST_NEW_ZERO = (1<<NEARESTMV)|(1<<ZEROMV)|(1<<NEWMV);
    internal const int INTER_NEAREST_NEAR_NEW = (1<<NEARESTMV)|(1<<NEARMV)|(1<<NEWMV);
    internal const int INTER_NEAREST_NEAR_ZERO = (1<<NEARESTMV)|(1<<NEARMV)|(1<<ZEROMV);

    // enum (anonymous)
    internal const int DISABLE_ALL_INTER_SPLIT = (1<<THR_COMP_GA)|(1<<THR_COMP_LA)|(1<<THR_ALTR)|(1<<THR_GOLD)|(1<<THR_LAST);
    internal const int DISABLE_ALL_SPLIT = (1<<THR_INTRA)|DISABLE_ALL_INTER_SPLIT;
    internal const int DISABLE_COMPOUND_SPLIT = (1<<THR_COMP_GA)|(1<<THR_COMP_LA);
    internal const int LAST_AND_INTRA_SPLIT_ONLY = (1<<THR_COMP_GA)|(1<<THR_COMP_LA)|(1<<THR_ALTR)|(1<<THR_GOLD);

    // enum SEARCH_METHODS
    internal const int DIAMOND = 0;
    internal const int NSTEP = 1;
    internal const int HEX = 2;
    internal const int BIGDIA = 3;
    internal const int SQUARE = 4;
    internal const int FAST_HEX = 5;
    internal const int FAST_DIAMOND = 6;
    internal const int MESH = 7;

    // enum RECODE_LOOP_TYPE
    internal const int DISALLOW_RECODE = 0;
    internal const int ALLOW_RECODE_KFMAXBW = 1;
    internal const int ALLOW_RECODE_KFARFGF = 2;
    internal const int ALLOW_RECODE_FIRST = 3;
    internal const int ALLOW_RECODE = 4;

    // enum SUBPEL_SEARCH_METHODS
    internal const int SUBPEL_TREE = 0;
    internal const int SUBPEL_TREE_PRUNED = 1;
    internal const int SUBPEL_TREE_PRUNED_MORE = 2;
    internal const int SUBPEL_TREE_PRUNED_EVENMORE = 3;

    // enum MOTION_THRESHOLD
    internal const int NO_MOTION_THRESHOLD = 0;
    internal const int LOW_MOTION_THRESHOLD = 7;

    // enum TX_SIZE_SEARCH_METHOD
    internal const int USE_FULL_RD = 0;
    internal const int USE_LARGESTALL = 1;
    internal const int USE_TX_8X8 = 2;

    // enum AUTO_MIN_MAX_MODE
    internal const int NOT_IN_USE = 0;
    internal const int RELAXED_NEIGHBORING_MIN_MAX = 1;
    internal const int STRICT_NEIGHBORING_MIN_MAX = 2;

    // enum LPF_PICK_METHOD
    internal const int LPF_PICK_FROM_FULL_IMAGE = 0;
    internal const int LPF_PICK_FROM_SUBIMAGE = 1;
    internal const int LPF_PICK_FROM_Q = 2;
    internal const int LPF_PICK_MINIMAL_LPF = 3;

    // enum MODE_SEARCH_SKIP_LOGIC
    internal const int FLAG_EARLY_TERMINATE = 1<<0;
    internal const int FLAG_SKIP_COMP_BESTINTRA = 1<<1;
    internal const int FLAG_SKIP_INTRA_BESTINTER = 1<<3;
    internal const int FLAG_SKIP_INTRA_DIRMISMATCH = 1<<4;
    internal const int FLAG_SKIP_INTRA_LOWVAR = 1<<5;

    // enum INTERP_FILTER_MASK
    internal const int FLAG_SKIP_EIGHTTAP = 1<<EIGHTTAP;
    internal const int FLAG_SKIP_EIGHTTAP_SMOOTH = 1<<EIGHTTAP_SMOOTH;
    internal const int FLAG_SKIP_EIGHTTAP_SHARP = 1<<EIGHTTAP_SHARP;

    // enum PARTITION_SEARCH_TYPE
    internal const int SEARCH_PARTITION = 0;
    internal const int FIXED_PARTITION = 1;
    internal const int REFERENCE_PARTITION = 2;
    internal const int VAR_BASED_PARTITION = 3;
    internal const int SOURCE_VAR_BASED_PARTITION = 4;
    internal const int ML_BASED_PARTITION = 5;

    // enum FAST_COEFF_UPDATE
    internal const int TWO_LOOP = 0;
    internal const int ONE_LOOP_REDUCED = 1;

    // enum SUBPEL_FORCE_STOP
    internal const int EIGHTH_PEL = 0;
    internal const int QUARTER_PEL = 1;
    internal const int HALF_PEL = 2;
    internal const int FULL_PEL = 3;




    internal const int MAX_MESH_STEP = 4;


    // enum OVERSHOOT_DETECTION_CBR_RT
    internal const int NO_DETECTION = 0;
    internal const int FAST_DETECTION_MAXQ = 1;
    internal const int RE_ENCODE_MAXQ = 2;

    // enum SUBPEL_SEARCH_TYPE
    internal const int USE_2_TAPS = 0;
    internal const int USE_4_TAPS = 1;
    internal const int USE_8_TAPS = 2;
    internal const int USE_8_TAPS_SHARP = 3;

    // enum ENABLE_TRELLIS_OPT_METHOD
    internal const int DISABLE_TRELLIS_OPT = 0;
    internal const int ENABLE_TRELLIS_OPT = 1;
    internal const int ENABLE_TRELLIS_OPT_TX_RD_SRC_VAR = 2;
    internal const int ENABLE_TRELLIS_OPT_TX_RD_RESIDUAL_MSE = 3;




    // ---- vp9_speed_features.c ----

    // Mesh search patters for various speed settings
    // Define 2 mesh density levels for FC_GRAPHICS_ANIMATION content type and non
    // FC_GRAPHICS_ANIMATION content type.
    private static readonly A4<MESH_PATTERN>* best_quality_mesh_pattern = Tab.Make<A4<MESH_PATTERN>, int>(
        64, 4, 28, 2, 15, 1, 7, 1,
        64, 8, 28, 4, 15, 1, 7, 1);

    private static void set_rt_speed_feature_framesize_dependent(VP9_COMP* cpi, SPEED_FEATURES* sf, int speed)
    {
  VP9_COMMON* cm = &cpi->common;

  if (speed >= 1) {
    if (VPXMIN(cm->width, cm->height) >= 720) {
      sf->disable_split_mask =
          ((cm->show_frame) != 0) ? DISABLE_ALL_SPLIT : DISABLE_ALL_INTER_SPLIT;
    } else {
      sf->disable_split_mask = DISABLE_COMPOUND_SPLIT;
    }
  }

  if (speed >= 2) {
    if (VPXMIN(cm->width, cm->height) >= 720) {
      sf->disable_split_mask =
          ((cm->show_frame) != 0) ? DISABLE_ALL_SPLIT : DISABLE_ALL_INTER_SPLIT;
    } else {
      sf->disable_split_mask = LAST_AND_INTRA_SPLIT_ONLY;
    }
  }

  if (speed >= 5) {
    sf->partition_search_breakout_thr.rate = 200;
    if (VPXMIN(cm->width, cm->height) >= 720) {
      sf->partition_search_breakout_thr.dist = (1 << 25);
    } else {
      sf->partition_search_breakout_thr.dist = (1 << 23);
    }
  }

  if (speed >= 7) {
    sf->encode_breakout_thresh =
        (VPXMIN(cm->width, cm->height) >= 720) ? 800 : 300;
  }
}

    private static void set_rt_speed_feature_framesize_independent(VP9_COMP* cpi, SPEED_FEATURES* sf, int speed, vp9e_tune_content content)
    {
  VP9_COMMON* cm = &cpi->common;
  SVC* svc = &cpi->svc;
  int is_keyframe = ((cm->frame_type == KEY_FRAME) ? 1 : 0);
  int frames_since_key = (is_keyframe != 0) ? 0 : cpi->rc.frames_since_key;
  sf->static_segmentation = 0;
  sf->adaptive_rd_thresh = 1;
  sf->adaptive_rd_thresh_row_mt = 0;
  sf->use_fast_coef_costing = 1;
  sf->exhaustive_searches_thresh = INT_MAX;
  sf->allow_acl = 0;
  sf->copy_partition_flag = 0;
  sf->use_source_sad = 0;
  sf->use_simple_block_yrd = 0;
  sf->adapt_partition_source_sad = 0;
  sf->use_altref_onepass = 0;
  sf->use_compound_nonrd_pickmode = 0;
  sf->nonrd_keyframe = 0;
  sf->svc_use_lowres_part = 0;
  sf->overshoot_detection_cbr_rt = NO_DETECTION;
  sf->disable_16x16part_nonkey = 0;
  sf->disable_golden_ref = 0;
  sf->enable_tpl_model = 0;
  sf->enhanced_full_pixel_motion_search = 0;
  sf->use_accurate_subpel_search = USE_2_TAPS;
  sf->nonrd_use_ml_partition = 0;
  sf->variance_part_thresh_mult = 1;
  sf->cb_pred_filter_search = 0;
  sf->force_smooth_interpol = 0;
  sf->rt_intra_dc_only_low_content = 0;
  sf->mv.enable_adaptive_subpel_force_stop = 0;

  if (speed >= 1) {
    sf->allow_txfm_domain_distortion = 1;
    sf->tx_domain_thresh = 0.0;
    sf->trellis_opt_tx_rd.method = DISABLE_TRELLIS_OPT;
    sf->trellis_opt_tx_rd.thresh = 0.0;
    sf->use_square_partition_only = (((frame_is_intra_only(cm)) == 0) ? 1 : 0);
    sf->less_rectangular_check = 1;
    sf->tx_size_search_method =
        ((frame_is_intra_only(cm)) != 0) ? USE_FULL_RD : USE_LARGESTALL;

    sf->use_rd_breakout = 1;

    sf->adaptive_motion_search = 1;
    sf->adaptive_pred_interp_filter = 1;
    sf->mv.auto_mv_step_size = 1;
    sf->adaptive_rd_thresh = 2;
    sf->intra_y_mode_mask[TX_32X32] = INTRA_DC_H_V;
    sf->intra_uv_mode_mask[TX_32X32] = INTRA_DC_H_V;
    sf->intra_uv_mode_mask[TX_16X16] = INTRA_DC_H_V;
  }

  if (speed >= 2) {
    sf->mode_search_skip_flags =
        (uint)((cm->frame_type == KEY_FRAME)
            ? 0
            : FLAG_SKIP_INTRA_DIRMISMATCH | FLAG_SKIP_INTRA_BESTINTER |
                  FLAG_SKIP_COMP_BESTINTRA | FLAG_SKIP_INTRA_LOWVAR);
    sf->adaptive_pred_interp_filter = 2;

    // Reference masking only enabled for 1 spatial layer, and if none of the
    // references have been scaled. The latter condition needs to be checked
    // for external or internal dynamic resize.
    sf->reference_masking = ((svc->number_spatial_layers == 1) ? 1 : 0);
    if (sf->reference_masking == 1 &&
        (cpi->external_resize == 1 ||
         cpi->oxcf.resize_mode == RESIZE_DYNAMIC)) {
      MV_REFERENCE_FRAME ref_frame;
      for (ref_frame = LAST_FRAME; ref_frame <= ALTREF_FRAME; ++ref_frame) {
        YV12_BUFFER_CONFIG* yv12 = get_ref_frame_buffer(cpi, ref_frame);
        if (yv12 != null &&
            ((cpi->ref_frame_flags & ref_frame_to_flag(ref_frame)) != 0)) {
          scale_factors* scale_fac = addr(ref cm->frame_refs[ref_frame - 1].sf);
          if ((vp9_is_scaled(scale_fac)) != 0) sf->reference_masking = 0;
        }
      }
    }

    sf->disable_filter_search_var_thresh = 50;
    sf->comp_inter_joint_search_iter_level = 2;
    sf->auto_min_max_partition_size = RELAXED_NEIGHBORING_MIN_MAX;
    sf->lf_motion_threshold = LOW_MOTION_THRESHOLD;
    sf->adjust_partitioning_from_last_frame = 1;
    sf->last_partitioning_redo_frequency = 3;
    sf->use_lp32x32fdct = 1;
    sf->mode_skip_start = 11;
    sf->intra_y_mode_mask[TX_16X16] = INTRA_DC_H_V;
  }

  if (speed >= 3) {
    sf->use_square_partition_only = 1;
    sf->disable_filter_search_var_thresh = 100;
    sf->use_uv_intra_rd_estimate = 1;
    sf->skip_encode_sb = 1;
    sf->mv.subpel_search_level = 0;
    sf->adaptive_rd_thresh = 4;
    sf->mode_skip_start = 6;
    sf->allow_skip_recode = 0;
    sf->optimize_coefficients = 0;
    sf->disable_split_mask = DISABLE_ALL_SPLIT;
    sf->lpf_pick = LPF_PICK_FROM_Q;
  }

  if (speed >= 4) {
    int i;
    if (cpi->oxcf.rc_mode == VPX_VBR && cpi->oxcf.lag_in_frames > 0)
      sf->use_altref_onepass = 1;
    sf->mv.subpel_force_stop = QUARTER_PEL;
    for (i = 0; i < TX_SIZES; i++) {
      sf->intra_y_mode_mask[i] = INTRA_DC_H_V;
      sf->intra_uv_mode_mask[i] = INTRA_DC;
    }
    sf->intra_y_mode_mask[TX_32X32] = INTRA_DC;
    sf->frame_parameter_update = 0;
    sf->mv.search_method = FAST_HEX;
    sf->allow_skip_recode = 0;
    sf->max_intra_bsize = BLOCK_32X32;
    sf->use_fast_coef_costing = 0;
    sf->use_quant_fp = ((is_keyframe == 0) ? 1 : 0);
    sf->inter_mode_mask[BLOCK_32X32] = INTER_NEAREST_NEW_ZERO;
    sf->inter_mode_mask[BLOCK_32X64] = INTER_NEAREST_NEW_ZERO;
    sf->inter_mode_mask[BLOCK_64X32] = INTER_NEAREST_NEW_ZERO;
    sf->inter_mode_mask[BLOCK_64X64] = INTER_NEAREST_NEW_ZERO;
    sf->adaptive_rd_thresh = 2;
    sf->use_fast_coef_updates = (is_keyframe != 0) ? TWO_LOOP : ONE_LOOP_REDUCED;
    sf->mode_search_skip_flags = FLAG_SKIP_INTRA_DIRMISMATCH;
    sf->tx_size_search_method = (is_keyframe != 0) ? USE_LARGESTALL : USE_TX_8X8;
    sf->partition_search_type = VAR_BASED_PARTITION;
  }

  if (speed >= 5) {
    sf->use_altref_onepass = 0;
    sf->use_quant_fp = ((is_keyframe == 0) ? 1 : 0);
    sf->auto_min_max_partition_size =
        (is_keyframe != 0) ? RELAXED_NEIGHBORING_MIN_MAX : STRICT_NEIGHBORING_MIN_MAX;
    sf->default_max_partition_size = BLOCK_32X32;
    sf->default_min_partition_size = BLOCK_8X8;
    sf->force_frame_boost =
        (((is_keyframe != 0) ||
        (frames_since_key % (sf->last_partitioning_redo_frequency << 1) == 1)) ? 1 : 0);
    sf->max_delta_qindex = (is_keyframe != 0) ? 20 : 15;
    sf->partition_search_type = REFERENCE_PARTITION;
    if (cpi->oxcf.rc_mode == VPX_VBR && cpi->oxcf.lag_in_frames > 0 &&
        ((cpi->rc.is_src_frame_alt_ref) != 0)) {
      sf->partition_search_type = VAR_BASED_PARTITION;
    }
    sf->use_nonrd_pick_mode = 1;
    sf->allow_skip_recode = 0;
    sf->inter_mode_mask[BLOCK_32X32] = INTER_NEAREST_NEW_ZERO;
    sf->inter_mode_mask[BLOCK_32X64] = INTER_NEAREST_NEW_ZERO;
    sf->inter_mode_mask[BLOCK_64X32] = INTER_NEAREST_NEW_ZERO;
    sf->inter_mode_mask[BLOCK_64X64] = INTER_NEAREST_NEW_ZERO;
    sf->adaptive_rd_thresh = 2;
    // This feature is only enabled when partition search is disabled.
    sf->reuse_inter_pred_sby = 1;
    sf->coeff_prob_appx_step = 4;
    sf->use_fast_coef_updates = (is_keyframe != 0) ? TWO_LOOP : ONE_LOOP_REDUCED;
    sf->mode_search_skip_flags = FLAG_SKIP_INTRA_DIRMISMATCH;
    sf->tx_size_search_method = (is_keyframe != 0) ? USE_LARGESTALL : USE_TX_8X8;
    sf->simple_model_rd_from_var = 1;
    if (cpi->oxcf.rc_mode == VPX_VBR) sf->mv.search_method = NSTEP;

    if (is_keyframe == 0) {
      int i;
      if (content == VP9E_CONTENT_SCREEN) {
        for (i = 0; i < BLOCK_SIZES; ++i)
          if (i >= BLOCK_32X32)
            sf->intra_y_mode_bsize_mask[i] = INTRA_DC_H_V;
          else
            sf->intra_y_mode_bsize_mask[i] = INTRA_DC_TM_H_V;
      } else {
        for (i = 0; i < BLOCK_SIZES; ++i)
          if (i > BLOCK_16X16)
            sf->intra_y_mode_bsize_mask[i] = INTRA_DC;
          else
            // Use H and V intra mode for block sizes <= 16X16.
            sf->intra_y_mode_bsize_mask[i] = INTRA_DC_H_V;
      }
    }
    if (content == VP9E_CONTENT_SCREEN) {
      sf->short_circuit_flat_blocks = 1;
    }
    if (cpi->oxcf.rc_mode == VPX_CBR &&
        cpi->oxcf.content != VP9E_CONTENT_SCREEN) {
      sf->limit_newmv_early_exit = 1;
      if ((cpi->use_svc) == 0) sf->bias_golden = 1;
    }
    // Keep nonrd_keyframe = 1 for non-base spatial layers to prevent
    // increase in encoding time.
    if (((cpi->use_svc) != 0) && svc->spatial_layer_id > 0) sf->nonrd_keyframe = 1;
    if (cm->frame_type != KEY_FRAME && cpi->resize_state == ORIG &&
        cpi->oxcf.rc_mode == VPX_CBR && ((cpi->rc.disable_overshoot_maxq_cbr) == 0)) {
      if (cm->width * cm->height <= 352 * 288 && ((cpi->use_svc) == 0) &&
          cpi->oxcf.content != VP9E_CONTENT_SCREEN)
        sf->overshoot_detection_cbr_rt = RE_ENCODE_MAXQ;
      else
        sf->overshoot_detection_cbr_rt = FAST_DETECTION_MAXQ;
    }
    if (cpi->oxcf.rc_mode == VPX_VBR && cpi->oxcf.lag_in_frames > 0 &&
        cm->width <= 1280 && cm->height <= 720) {
      sf->use_altref_onepass = 1;
      sf->use_compound_nonrd_pickmode = 1;
    }
    if (cm->width * cm->height > 1280 * 720) sf->cb_pred_filter_search = 2;
    if ((cpi->external_resize) == 0) sf->use_source_sad = 1;
  }

  if (speed >= 6) {
    if (cpi->oxcf.rc_mode == VPX_VBR && cpi->oxcf.lag_in_frames > 0) {
      sf->use_altref_onepass = 1;
      sf->use_compound_nonrd_pickmode = 1;
    }
    sf->partition_search_type = VAR_BASED_PARTITION;
    sf->mv.search_method = NSTEP;
    sf->mv.reduce_first_step_size = 1;
    sf->skip_encode_sb = 0;

    if ((sf->use_source_sad) != 0) {
      sf->adapt_partition_source_sad = 1;
      sf->adapt_partition_thresh =
          (cm->width * cm->height <= 640 * 360) ? 40000 : 60000;
      if (cpi->content_state_sb_fd == null &&
          (((cpi->use_svc) == 0) ||
           svc->spatial_layer_id == svc->number_spatial_layers - 1)) {
        { Debug.Assert((&cm->error)->setjmp != 0); cpi->content_state_sb_fd = (uint8_t *)vpx_calloc( (cm->mi_stride >> 3) * ((cm->mi_rows >> 3) + 1), sizeof(uint8_t)); if (cpi->content_state_sb_fd == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->content_state_sb_fd"); }
      }
    }
    if (cpi->oxcf.rc_mode == VPX_CBR && content != VP9E_CONTENT_SCREEN) {
      // Enable short circuit for low temporal variance.
      sf->short_circuit_low_temp_var = 1;
    }
    if (svc->temporal_layer_id > 0) {
      sf->adaptive_rd_thresh = 4;
      sf->limit_newmv_early_exit = 0;
      sf->base_mv_aggressive = 1;
    }
    if (cm->frame_type != KEY_FRAME && cpi->resize_state == ORIG &&
        cpi->oxcf.rc_mode == VPX_CBR && ((cpi->rc.disable_overshoot_maxq_cbr) == 0))
      sf->overshoot_detection_cbr_rt = FAST_DETECTION_MAXQ;
  }

  if (speed >= 7) {
    sf->adapt_partition_source_sad = 0;
    sf->adaptive_rd_thresh = 3;
    sf->mv.search_method = FAST_DIAMOND;
    sf->mv.fullpel_search_step_param = 10;
    // For SVC: use better mv search on base temporal layer, and only
    // on base spatial layer if highest resolution is above 640x360.
    if (svc->number_temporal_layers > 2 && svc->temporal_layer_id == 0 &&
        (svc->spatial_layer_id == 0 ||
         cpi->oxcf.width * cpi->oxcf.height <= 640 * 360)) {
      sf->mv.search_method = NSTEP;
      sf->mv.fullpel_search_step_param = 6;
    }
    if (svc->temporal_layer_id > 0 || svc->spatial_layer_id > 1) {
      sf->use_simple_block_yrd = 1;
      if ((svc->non_reference_frame) != 0)
        sf->mv.subpel_search_method = SUBPEL_TREE_PRUNED_EVENMORE;
    }
    if (((cpi->use_svc) != 0) && ((cpi->row_mt) != 0) && cpi->oxcf.max_threads > 1)
      sf->adaptive_rd_thresh_row_mt = 1;
    // Enable partition copy. For SVC only enabled for top spatial resolution
    // layer.
    cpi->max_copied_frame = 0;
    if (((cpi->last_frame_dropped) == 0) && cpi->resize_state == ORIG &&
        ((cpi->external_resize) == 0) &&
        (((cpi->use_svc) == 0) ||
         (svc->spatial_layer_id == svc->number_spatial_layers - 1 &&
          ((svc->last_layer_dropped[svc->number_spatial_layers - 1]) == 0)))) {
      sf->copy_partition_flag = 1;
      cpi->max_copied_frame = 2;
      // The top temporal enhancement layer (for number of temporal layers > 1)
      // are non-reference frames, so use large/max value for max_copied_frame.
      if (svc->number_temporal_layers > 1 &&
          svc->temporal_layer_id == svc->number_temporal_layers - 1)
        cpi->max_copied_frame = 255;
    }
    // For SVC: enable use of lower resolution partition for higher resolution,
    // only for 3 spatial layers and when config/top resolution is above VGA.
    // Enable only for non-base temporal layer frames.
    if (((cpi->use_svc) != 0) && ((svc->use_partition_reuse) != 0) &&
        svc->number_spatial_layers == 3 && svc->temporal_layer_id > 0 &&
        cpi->oxcf.width * cpi->oxcf.height > 640 * 480)
      sf->svc_use_lowres_part = 1;
    // For SVC when golden is used as second temporal reference: to avoid
    // encode time increase only use this feature on base temporal layer.
    // (i.e remove golden flag from frame_flags for temporal_layer_id > 0).
    if (((cpi->use_svc) != 0) && ((svc->use_gf_temporal_ref_current_layer) != 0) &&
        svc->temporal_layer_id > 0)
      cpi->ref_frame_flags &= (~VP9_GOLD_FLAG);
    if (cm->width * cm->height > 640 * 480) sf->cb_pred_filter_search = 2;
  }

  if (speed >= 8) {
    sf->adaptive_rd_thresh = 4;
    sf->skip_encode_sb = 1;
    if (cpi->svc.number_spatial_layers > 1 && ((cpi->svc.simulcast_mode) == 0))
      sf->nonrd_keyframe = 0;
    else
      sf->nonrd_keyframe = 1;
    if ((cpi->use_svc) == 0) cpi->max_copied_frame = 4;
    if (((cpi->row_mt) != 0) && cpi->oxcf.max_threads > 1)
      sf->adaptive_rd_thresh_row_mt = 1;
    // Enable ML based partition for low res.
    if (((frame_is_intra_only(cm)) == 0) && cm->width * cm->height <= 352 * 288) {
      sf->nonrd_use_ml_partition = 1;
    }
    if (content == VP9E_CONTENT_SCREEN) sf->mv.subpel_force_stop = HALF_PEL;
    sf->rt_intra_dc_only_low_content = 1;
    if (((cpi->use_svc) == 0) && cpi->oxcf.rc_mode == VPX_CBR &&
        content != VP9E_CONTENT_SCREEN) {
      // More aggressive short circuit for speed 8.
      sf->short_circuit_low_temp_var = 3;
      // Use level 2 for noisey cases as there is a regression in some
      // noisy clips with level 3.
      if (((cpi->noise_estimate.enabled) != 0) && cm->width >= 1280 &&
          cm->height >= 720) {
        NOISE_LEVEL noise_level = vp9_noise_estimate_extract_level(&cpi->noise_estimate);
        if (noise_level >= kMedium) sf->short_circuit_low_temp_var = 2;
      }
      // Since the short_circuit_low_temp_var is used, reduce the
      // adaptive_rd_thresh level.
      if (cm->width * cm->height > 352 * 288)
        sf->adaptive_rd_thresh = 1;
      else
        sf->adaptive_rd_thresh = 2;
    }
    sf->limit_newmv_early_exit = 0;
    sf->use_simple_block_yrd = 1;
    if (cm->width * cm->height > 352 * 288) sf->cb_pred_filter_search = 2;
  }

  if (speed >= 9) {
    // Only keep INTRA_DC mode for speed 9.
    if (is_keyframe == 0) {
      int i = 0;
      for (i = 0; i < BLOCK_SIZES; ++i)
        sf->intra_y_mode_bsize_mask[i] = INTRA_DC;
    }
    sf->cb_pred_filter_search = 2;
    sf->mv.enable_adaptive_subpel_force_stop = 1;
    sf->mv.adapt_subpel_force_stop.mv_thresh = 1;
    sf->mv.adapt_subpel_force_stop.force_stop_below = QUARTER_PEL;
    sf->mv.adapt_subpel_force_stop.force_stop_above = HALF_PEL;
    // Disable partition blocks below 16x16, except for low-resolutions.
    if (cm->frame_type != KEY_FRAME && cm->width >= 320 && cm->height >= 240)
      sf->disable_16x16part_nonkey = 1;
    // Allow for disabling GOLDEN reference, for CBR mode.
    if (cpi->oxcf.rc_mode == VPX_CBR) sf->disable_golden_ref = 1;
    if (cpi->rc.avg_frame_low_motion < 70) sf->default_interp_filter = BILINEAR;
    if (cm->width * cm->height >= 640 * 360) sf->variance_part_thresh_mult = 2;
  }

  // Disable split to 8x8 for low-resolution at very high Q.
  // For variance partition (speed >= 6). Ignore the first few frames
  // as avg_frame_qindex starts at max_q (worst_quality).
  if (cm->frame_type != KEY_FRAME && cm->width * cm->height <= 320 * 240 &&
      sf->partition_search_type == VAR_BASED_PARTITION &&
      cpi->rc.avg_frame_qindex[INTER_FRAME] > 208 &&
      cpi->common.current_video_frame > 8)
    sf->disable_16x16part_nonkey = 1;

  if ((sf->nonrd_use_ml_partition) != 0)
    sf->partition_search_type = ML_BASED_PARTITION;

  if ((sf->use_altref_onepass) != 0) {
    if (((cpi->rc.is_src_frame_alt_ref) != 0) && cm->frame_type != KEY_FRAME) {
      sf->partition_search_type = FIXED_PARTITION;
      sf->always_this_block_size = BLOCK_64X64;
    }
    if (cpi->count_arf_frame_usage == null) {
      { Debug.Assert((&cm->error)->setjmp != 0); cpi->count_arf_frame_usage = (uint8_t *)vpx_calloc((cm->mi_stride >> 3) * ((cm->mi_rows >> 3) + 1), sizeof(uint8_t)); if (cpi->count_arf_frame_usage == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->count_arf_frame_usage"); }
    }
    if (cpi->count_lastgolden_frame_usage == null)
      { Debug.Assert((&cm->error)->setjmp != 0); cpi->count_lastgolden_frame_usage = (uint8_t *)vpx_calloc((cm->mi_stride >> 3) * ((cm->mi_rows >> 3) + 1), sizeof(uint8_t)); if (cpi->count_lastgolden_frame_usage == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->count_lastgolden_frame_usage"); }
  }
  if ((svc->previous_frame_is_intra_only) != 0) {
    sf->partition_search_type = FIXED_PARTITION;
    sf->always_this_block_size = BLOCK_64X64;
  }
  // Special case for screen content: increase motion search on base spatial
  // layer when high motion is detected or previous SL0 frame was dropped.
  if (cpi->oxcf.content == VP9E_CONTENT_SCREEN && cpi->oxcf.speed >= 5 &&
      (((svc->high_num_blocks_with_motion) != 0) || ((svc->last_layer_dropped[0]) != 0))) {
    sf->mv.search_method = NSTEP;
    // TODO(marpan/jianj): Tune this setting for screensharing. For now use
    // small step_param for all spatial layers.
    sf->mv.fullpel_search_step_param = 2;
  }
  // TODO(marpan): There is regression for aq-mode=3 speed <= 4, force it
  // off for now.
  if (speed <= 3 && cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ)
    cpi->oxcf.aq_mode = 0;
  // For all speeds for rt mode: if the deadline mode changed (was good/best
  // quality on previous frame and now is realtime) set nonrd_keyframe to 1 to
  // avoid entering rd pickmode. This causes issues, such as: b/310663186.
  if (cpi->oxcf.mode != cpi->deadline_mode_previous_frame)
    sf->nonrd_keyframe = 1;

  // TODO(marpan): Force this feature off always, for the issue: 366146260
  // Remove this disabling when underlying issue is resolved.
  sf->svc_use_lowres_part = 0;
}

    internal static void vp9_set_speed_features_framesize_dependent(VP9_COMP* cpi, int speed)
    {
  SPEED_FEATURES* sf = &cpi->sf;
  VP9EncoderConfig* oxcf = &cpi->oxcf;
  RD_OPT* rd = &cpi->rd;
  int i;

  // best quality defaults
  // Some speed-up features even for best quality as minimal impact on quality.
  sf->partition_search_breakout_thr.dist = (1 << 19);
  sf->partition_search_breakout_thr.rate = 80;
  sf->rd_ml_partition.search_early_termination = 0;
  sf->rd_ml_partition.search_breakout = 0;

  if (oxcf->mode == REALTIME)
    set_rt_speed_feature_framesize_dependent(cpi, sf, speed);

  if (sf->disable_split_mask == DISABLE_ALL_SPLIT) {
    sf->adaptive_pred_interp_filter = 0;
  }

  if (((cpi->encode_breakout) != 0) && oxcf->mode == REALTIME &&
      sf->encode_breakout_thresh > cpi->encode_breakout) {
    cpi->encode_breakout = sf->encode_breakout_thresh;
  }

  // Check for masked out split cases.
  for (i = 0; i < MAX_REFS; ++i) {
    if ((sf->disable_split_mask & (1 << i)) != 0) {
      rd->thresh_mult_sub8x8[i] = INT_MAX;
    }
  }

  // With row based multi-threading, the following speed features
  // have to be disabled to guarantee that bitstreams encoded with single thread
  // and multiple threads match.
  // It can be used in realtime when adaptive_rd_thresh_row_mt is enabled since
  // adaptive_rd_thresh is defined per-row for non-rd pickmode.
  if (((sf->adaptive_rd_thresh_row_mt) == 0) && ((cpi->row_mt_bit_exact) != 0) &&
      oxcf->max_threads > 1)
    sf->adaptive_rd_thresh = 0;
}

    internal static void vp9_set_speed_features_framesize_independent(VP9_COMP* cpi, int speed)
    {
  SPEED_FEATURES* sf = &cpi->sf;
  MACROBLOCK* x = &cpi->td.mb;
  VP9EncoderConfig* oxcf = &cpi->oxcf;
  int i;

  // best quality defaults
  sf->frame_parameter_update = 1;
  sf->mv.search_method = NSTEP;
  sf->recode_loop = ALLOW_RECODE_FIRST;
  sf->mv.subpel_search_method = SUBPEL_TREE;
  sf->mv.subpel_search_level = 2;
  sf->mv.subpel_force_stop = EIGHTH_PEL;
  sf->optimize_coefficients = (((is_lossless_requested(&cpi->oxcf)) == 0) ? 1 : 0);
  sf->mv.reduce_first_step_size = 0;
  sf->coeff_prob_appx_step = 1;
  sf->mv.auto_mv_step_size = 0;
  sf->mv.fullpel_search_step_param = 6;
  sf->mv.use_downsampled_sad = 0;
  sf->comp_inter_joint_search_iter_level = 0;
  sf->tx_size_search_method = USE_FULL_RD;
  sf->use_lp32x32fdct = 0;
  sf->adaptive_motion_search = 0;
  sf->enhanced_full_pixel_motion_search = 1;
  sf->adaptive_pred_interp_filter = 0;
  sf->adaptive_mode_search = 0;
  sf->prune_single_mode_based_on_mv_diff_mode_rate = 0;
  sf->cb_pred_filter_search = 0;
  sf->early_term_interp_search_plane_rd = 0;
  sf->cb_partition_search = 0;
  sf->motion_field_mode_search = 0;
  sf->alt_ref_search_fp = 0;
  sf->use_quant_fp = 0;
  sf->reference_masking = 0;
  sf->partition_search_type = SEARCH_PARTITION;
  sf->less_rectangular_check = 0;
  sf->use_square_partition_only = 0;
  sf->use_square_only_thresh_high = BLOCK_SIZES;
  sf->use_square_only_thresh_low = BLOCK_4X4;
  sf->auto_min_max_partition_size = NOT_IN_USE;
  sf->rd_auto_partition_min_limit = BLOCK_4X4;
  sf->default_max_partition_size = BLOCK_64X64;
  sf->default_min_partition_size = BLOCK_4X4;
  sf->adjust_partitioning_from_last_frame = 0;
  sf->last_partitioning_redo_frequency = 4;
  sf->disable_split_mask = 0;
  sf->mode_search_skip_flags = 0;
  sf->force_frame_boost = 0;
  sf->max_delta_qindex = 0;
  sf->disable_filter_search_var_thresh = 0;
  sf->adaptive_interp_filter_search = 0;
  sf->allow_txfm_domain_distortion = 0;
  sf->tx_domain_thresh = 99.0;
  sf->trellis_opt_tx_rd.method =
      ((sf->optimize_coefficients) != 0) ? ENABLE_TRELLIS_OPT : DISABLE_TRELLIS_OPT;
  sf->trellis_opt_tx_rd.thresh = 99.0;
  sf->allow_acl = 1;
  sf->enable_tpl_model = oxcf->enable_tpl_model;
  sf->prune_ref_frame_for_rect_partitions = 0;
  sf->temporal_filter_search_method = MESH;
  sf->allow_skip_txfm_ac_dc = 0;

  for (i = 0; i < TX_SIZES; i++) {
    sf->intra_y_mode_mask[i] = INTRA_ALL;
    sf->intra_uv_mode_mask[i] = INTRA_ALL;
  }
  sf->use_rd_breakout = 0;
  sf->skip_encode_sb = 0;
  sf->use_uv_intra_rd_estimate = 0;
  sf->allow_skip_recode = 0;
  sf->lpf_pick = LPF_PICK_FROM_FULL_IMAGE;
  sf->use_fast_coef_updates = TWO_LOOP;
  sf->use_fast_coef_costing = 0;
  sf->mode_skip_start = MAX_MODES;  // Mode index at which mode skip mask set
  sf->schedule_mode_search = 0;
  sf->use_nonrd_pick_mode = 0;
  for (i = 0; i < BLOCK_SIZES; ++i) sf->inter_mode_mask[i] = INTER_ALL;
  sf->max_intra_bsize = BLOCK_64X64;
  sf->reuse_inter_pred_sby = 0;
  // This setting only takes effect when partition_search_type is set
  // to FIXED_PARTITION.
  sf->always_this_block_size = BLOCK_16X16;
  sf->search_type_check_frequency = 50;
  sf->encode_breakout_thresh = 0;
  // Recode loop tolerance %.
  sf->recode_tolerance_low = 12;
  sf->recode_tolerance_high = 25;
  sf->default_interp_filter = SWITCHABLE;
  sf->simple_model_rd_from_var = 0;
  sf->short_circuit_flat_blocks = 0;
  sf->short_circuit_low_temp_var = 0;
  sf->limit_newmv_early_exit = 0;
  sf->bias_golden = 0;
  sf->base_mv_aggressive = 0;
  sf->rd_ml_partition.prune_rect_thresh[0] = -1;
  sf->rd_ml_partition.prune_rect_thresh[1] = -1;
  sf->rd_ml_partition.prune_rect_thresh[2] = -1;
  sf->rd_ml_partition.prune_rect_thresh[3] = -1;
  sf->rd_ml_partition.var_pruning = 0;
  sf->use_accurate_subpel_search = USE_8_TAPS;

  // Some speed-up features even for best quality as minimal impact on quality.
  sf->adaptive_rd_thresh = 1;
  sf->tx_size_search_breakout = 1;
  sf->tx_size_search_depth = 2;

  sf->exhaustive_searches_thresh =
      (cpi->twopass.fr_content_type == FC_GRAPHICS_ANIMATION) ? (1 << 20)
                                                              : INT_MAX;
  {
    int mesh_density_level = (cpi->twopass.fr_content_type == FC_GRAPHICS_ANIMATION) ? 0 : 1;
    for (i = 0; i < MAX_MESH_STEP; ++i) {
      sf->mesh_patterns[i].range =
          best_quality_mesh_pattern[mesh_density_level][i].range;
      sf->mesh_patterns[i].interval =
          best_quality_mesh_pattern[mesh_density_level][i].interval;
    }
  }

  if (oxcf->mode == REALTIME)
    set_rt_speed_feature_framesize_independent(cpi, sf, speed, oxcf->content);

  cpi->diamond_search_sad = &vp9_diamond_search_sad_c;

  // Slow quant, dct and trellis not worthwhile for first pass
  // so make sure they are always turned off.
  if (oxcf->pass == 1) sf->optimize_coefficients = 0;

  // No recode for 1 pass.
  if (oxcf->pass == 0) {
    sf->recode_loop = DISALLOW_RECODE;
    sf->optimize_coefficients = 0;
  }

  if (sf->mv.subpel_force_stop == FULL_PEL) {
    // Whole pel only
    cpi->find_fractional_mv_step = &vp9_skip_sub_pixel_tree;
  } else if (sf->mv.subpel_search_method == SUBPEL_TREE) {
    cpi->find_fractional_mv_step = &vp9_find_best_sub_pixel_tree;
  } else if (sf->mv.subpel_search_method == SUBPEL_TREE_PRUNED) {
    cpi->find_fractional_mv_step = &vp9_find_best_sub_pixel_tree_pruned;
  } else if (sf->mv.subpel_search_method == SUBPEL_TREE_PRUNED_MORE) {
    cpi->find_fractional_mv_step = &vp9_find_best_sub_pixel_tree_pruned_more;
  } else if (sf->mv.subpel_search_method == SUBPEL_TREE_PRUNED_EVENMORE) {
    cpi->find_fractional_mv_step = &vp9_find_best_sub_pixel_tree_pruned_evenmore;
  }

  // This is only used in motion vector unit test.
  if (cpi->oxcf.motion_vector_unit_test == 1)
    cpi->find_fractional_mv_step = &vp9_return_max_sub_pixel_mv;
  else if (cpi->oxcf.motion_vector_unit_test == 2)
    cpi->find_fractional_mv_step = &vp9_return_min_sub_pixel_mv;

  x->optimize = ((sf->optimize_coefficients == 1 && oxcf->pass != 1) ? 1 : 0);

  x->min_partition_size = sf->default_min_partition_size;
  x->max_partition_size = sf->default_max_partition_size;

  if ((cpi->oxcf.frame_periodic_boost) == 0) {
    sf->max_delta_qindex = 0;
  }

  // With row based multi-threading, the following speed features
  // have to be disabled to guarantee that bitstreams encoded with single thread
  // and multiple threads match.
  // It can be used in realtime when adaptive_rd_thresh_row_mt is enabled since
  // adaptive_rd_thresh is defined per-row for non-rd pickmode.
  if (((sf->adaptive_rd_thresh_row_mt) == 0) && ((cpi->row_mt_bit_exact) != 0) &&
      oxcf->max_threads > 1)
    sf->adaptive_rd_thresh = 0;
}
}

internal unsafe struct ADAPT_SUBPEL_FORCE_STOP
{
    public int mv_thresh;
    public SUBPEL_FORCE_STOP force_stop_below;
    public SUBPEL_FORCE_STOP force_stop_above;
}

internal unsafe struct MV_SPEED_FEATURES
{
    public SEARCH_METHODS search_method;
    public int reduce_first_step_size;
    public int auto_mv_step_size;
    public SUBPEL_SEARCH_METHODS subpel_search_method;
    public int subpel_search_level;
    public SUBPEL_FORCE_STOP subpel_force_stop;
    public int enable_adaptive_subpel_force_stop;
    public ADAPT_SUBPEL_FORCE_STOP adapt_subpel_force_stop;
    public int fullpel_search_step_param;
    public int use_downsampled_sad;
}

internal unsafe struct PARTITION_SEARCH_BREAKOUT_THR
{
    public int64_t dist;
    public int rate;
}

internal unsafe struct MESH_PATTERN
{
    public int range;
    public int interval;
}

internal unsafe struct TRELLIS_OPT_CONTROL
{
    public ENABLE_TRELLIS_OPT_METHOD method;
    public double thresh;
}

internal unsafe struct SPEED_FEATURES
{
    public MV_SPEED_FEATURES mv;
    public int frame_parameter_update;
    public RECODE_LOOP_TYPE recode_loop;
    public int optimize_coefficients;
    public int static_segmentation;
    public int comp_inter_joint_search_iter_level;
    public int adaptive_rd_thresh;
    public int adaptive_rd_thresh_row_mt;
    public int skip_encode_sb;
    public int skip_encode_frame;
    public int allow_skip_recode;
    public int coeff_prob_appx_step;
    public TRELLIS_OPT_CONTROL trellis_opt_tx_rd;
    public int allow_acl;
    public int enable_tpl_model;
    public int allow_txfm_domain_distortion;
    public double tx_domain_thresh;
    public MOTION_THRESHOLD lf_motion_threshold;
    public TX_SIZE_SEARCH_METHOD tx_size_search_method;
    public int tx_size_search_depth;
    public int use_lp32x32fdct;
    public int mode_skip_start;
    public int reference_masking;
    public PARTITION_SEARCH_TYPE partition_search_type;
    public BLOCK_SIZE always_this_block_size;
    public int less_rectangular_check;
    public int use_square_partition_only;
    public BLOCK_SIZE use_square_only_thresh_high;
    public BLOCK_SIZE use_square_only_thresh_low;
    public int prune_ref_frame_for_rect_partitions;
    public AUTO_MIN_MAX_MODE auto_min_max_partition_size;
    public BLOCK_SIZE rd_auto_partition_min_limit;
    public BLOCK_SIZE default_min_partition_size;
    public BLOCK_SIZE default_max_partition_size;
    public int adjust_partitioning_from_last_frame;
    public int last_partitioning_redo_frequency;
    public int disable_split_mask;
    public int adaptive_motion_search;
    public int enhanced_full_pixel_motion_search;
    public int exhaustive_searches_thresh;
    public A4<MESH_PATTERN> mesh_patterns;
    public int schedule_mode_search;
    public int adaptive_pred_interp_filter;
    public int adaptive_mode_search;
    public int prune_single_mode_based_on_mv_diff_mode_rate;
    public int cb_pred_filter_search;
    public int early_term_interp_search_plane_rd;
    public int cb_partition_search;
    public int motion_field_mode_search;
    public int alt_ref_search_fp;
    public int use_quant_fp;
    public int force_frame_boost;
    public int max_delta_qindex;
    public uint mode_search_skip_flags;
    public uint disable_filter_search_var_thresh;
    public fixed int intra_y_mode_mask[TX_SIZES];
    public fixed int intra_uv_mode_mask[TX_SIZES];
    public fixed int intra_y_mode_bsize_mask[BLOCK_SIZES];
    public int use_rd_breakout;
    public int use_uv_intra_rd_estimate;
    public LPF_PICK_METHOD lpf_pick;
    public FAST_COEFF_UPDATE use_fast_coef_updates;
    public int use_nonrd_pick_mode;
    public fixed int inter_mode_mask[BLOCK_SIZES];
    public int use_fast_coef_costing;
    public int recode_tolerance_low;
    public int recode_tolerance_high;
    public BLOCK_SIZE max_intra_bsize;
    public int search_type_check_frequency;
    public int reuse_inter_pred_sby;
    public int encode_breakout_thresh;
    public INTERP_FILTER default_interp_filter;
    public int tx_size_search_breakout;
    public int adaptive_interp_filter_search;
    public INTERP_FILTER_MASK interp_filter_search_mask;
    public PARTITION_SEARCH_BREAKOUT_THR partition_search_breakout_thr;
    public SPEED_FEATURES_rd_ml_partition rd_ml_partition;
    public int simple_model_rd_from_var;
    public int short_circuit_flat_blocks;
    public int short_circuit_low_temp_var;
    public int limit_newmv_early_exit;
    public int bias_golden;
    public int base_mv_aggressive;
    public int copy_partition_flag;
    public int use_source_sad;
    public int use_simple_block_yrd;
    public int adapt_partition_source_sad;
    public int adapt_partition_thresh;
    public int use_altref_onepass;
    public int use_compound_nonrd_pickmode;
    public int nonrd_keyframe;
    public int svc_use_lowres_part;
    public OVERSHOOT_DETECTION_CBR_RT overshoot_detection_cbr_rt;
    public int disable_16x16part_nonkey;
    public int disable_golden_ref;
    public SUBPEL_SEARCH_TYPE use_accurate_subpel_search;
    public SEARCH_METHODS temporal_filter_search_method;
    public int nonrd_use_ml_partition;
    public int variance_part_thresh_mult;
    public int force_smooth_interpol;
    public int rt_intra_dc_only_low_content;
    public int allow_skip_txfm_ac_dc;
}

internal unsafe struct SPEED_FEATURES_rd_ml_partition
{
    public int search_breakout;
    public fixed float search_breakout_thresh[3];
    public int search_early_termination;
    public int var_pruning;
    public fixed int prune_rect_thresh[4];
}
