//-----------------------------------------------------------------------------
// Filename: vp9_rd.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_rd.h
//  - vp9/encoder/vp9_rd.c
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

internal static unsafe partial class vp9_rd
{
    // ---- vp9_rd.h ----

    internal const int RDDIV_BITS = 7;
    internal const int RD_EPB_SHIFT = 6;

    internal const int QIDX_SKIP_THRESH = 115;

    internal const int MV_COST_WEIGHT = 108;
    internal const int MV_COST_WEIGHT_SUB = 120;

    internal const int MAX_MODES = 30;
    internal const int MAX_REFS = 6;

    internal const int RD_THRESH_INIT_FACT = 32;
    internal const int RD_THRESH_MAX_FACT = 64;
    internal const int RD_THRESH_INC = 1;

    internal const int VP9_DIST_SCALE_LOG2 = 4;
    internal const int VP9_DIST_SCALE = (1 << VP9_DIST_SCALE_LOG2);

    // This enumerator type needs to be kept aligned with the mode order in
    // const MODE_DEFINITION vp9_mode_order[MAX_MODES] used in the rd code.
    // enum THR_MODES
    internal const int THR_NEARESTMV = 0;
    internal const int THR_NEARESTA = 1;
    internal const int THR_NEARESTG = 2;
    internal const int THR_DC = 3;
    internal const int THR_NEWMV = 4;
    internal const int THR_NEWA = 5;
    internal const int THR_NEWG = 6;
    internal const int THR_NEARMV = 7;
    internal const int THR_NEARA = 8;
    internal const int THR_NEARG = 9;
    internal const int THR_ZEROMV = 10;
    internal const int THR_ZEROG = 11;
    internal const int THR_ZEROA = 12;
    internal const int THR_COMP_NEARESTLA = 13;
    internal const int THR_COMP_NEARESTGA = 14;
    internal const int THR_TM = 15;
    internal const int THR_COMP_NEARLA = 16;
    internal const int THR_COMP_NEWLA = 17;
    internal const int THR_COMP_NEARGA = 18;
    internal const int THR_COMP_NEWGA = 19;
    internal const int THR_COMP_ZEROLA = 20;
    internal const int THR_COMP_ZEROGA = 21;
    internal const int THR_H_PRED = 22;
    internal const int THR_V_PRED = 23;
    internal const int THR_D135_PRED = 24;
    internal const int THR_D207_PRED = 25;
    internal const int THR_D153_PRED = 26;
    internal const int THR_D63_PRED = 27;
    internal const int THR_D117_PRED = 28;
    internal const int THR_D45_PRED = 29;

    // enum THR_MODES_SUB8X8
    internal const int THR_LAST = 0;
    internal const int THR_GOLD = 1;
    internal const int THR_ALTR = 2;
    internal const int THR_COMP_LA = 3;
    internal const int THR_COMP_GA = 4;
    internal const int THR_INTRA = 5;




    // Reset the rate distortion cost values to maximum (invalid) value.
    // Initialize the rate distortion cost values to zero.
    // It supports negative rate and dist, which is different from RDCOST().
    // Update the cost value based on its rate and distortion.

    internal static int rd_less_than_thresh(int64_t best_rd, int thresh, int* thresh_fact)
    {
  return ((best_rd < ((int64_t)thresh * (*thresh_fact) >> 5) || thresh == INT_MAX) ? 1 : 0);
}

    internal static void set_error_per_bit(MACROBLOCK* x, int rdmult)
    {
  x->errorperbit = rdmult >> RD_EPB_SHIFT;
  x->errorperbit += ((x->errorperbit == 0) ? 1 : 0);
}

    // ---- vp9_rd.c ----
    private static readonly A6<int>* vp9_set_rd_speed_thresholds_sub8x8_thresh_mult = Tab.Make<A6<int>, int>(
        2500, 2500, 2500, 4500, 4500, 2500, 2000, 2000, 2000, 4000, 4000, 2000);

    private const double RD_THRESH_POW = 1.25;

    // Factor to weigh the rate for switchable interp filters.
    private const int SWITCHABLE_INTERP_RATE_FACTOR = 1;

    internal static void vp9_rd_cost_reset(RD_COST* rd_cost)
    {
  rd_cost->rate = INT_MAX;
  rd_cost->dist = INT64_MAX;
  rd_cost->rdcost = INT64_MAX;
}

    internal static void vp9_rd_cost_init(RD_COST* rd_cost)
    {
  rd_cost->rate = 0;
  rd_cost->dist = 0;
  rd_cost->rdcost = 0;
}

    internal static int64_t vp9_calculate_rd_cost(int mult, int div, int rate, int64_t dist)
    {
  Debug.Assert(mult >= 0);
  Debug.Assert(div > 0);
  if (rate >= 0 && dist >= 0) {
    return ROUND_POWER_OF_TWO(((int64_t)( rate)) * (mult), VP9_PROB_COST_SHIFT) + (( dist) << ( div));
  }
  if (rate >= 0 && dist < 0) {
    return ROUND_POWER_OF_TWO(((int64_t)( rate)) * (mult), VP9_PROB_COST_SHIFT) - (( -dist) << ( div));
  }
  if (rate < 0 && dist >= 0) {
    return (( dist) << ( div)) - ROUND_POWER_OF_TWO(((int64_t)( -rate)) * (mult), VP9_PROB_COST_SHIFT);
  }
  return -ROUND_POWER_OF_TWO(((int64_t)( -rate)) * (mult), VP9_PROB_COST_SHIFT) + (( -dist) << ( div));
}

    internal static void vp9_rd_cost_update(int mult, int div, RD_COST* rd_cost)
    {
  if (rd_cost->rate < INT_MAX && rd_cost->dist < INT64_MAX) {
    rd_cost->rdcost =
        vp9_calculate_rd_cost(mult, div, rd_cost->rate, rd_cost->dist);
  } else {
    vp9_rd_cost_reset(rd_cost);
  }
}

    // The baseline rd thresholds for breaking out of the rd loop for
    // certain modes are assumed to be based on 8x8 blocks.
    // This table is used to correct for block size.
    // The factors here are << 2 (2 = x0.5, 32 = x8 etc).
    private static readonly uint8_t* rd_thresh_block_size_factor = Tab.U8(
        2, 3, 3, 4, 6, 6, 8, 12, 12, 16, 24, 24, 32);

    private static void fill_mode_costs(VP9_COMP* cpi)
    {
  FRAME_CONTEXT* fc = cpi->common.fc;
  int i; int j;

  for (i = 0; i < INTRA_MODES; ++i) {
    for (j = 0; j < INTRA_MODES; ++j) {
      vp9_cost_tokens((int*)addr(ref cpi->y_mode_costs[i][j]), (byte*)addr(ref vp9_kf_y_mode_prob[i][j]),
                      vp9_intra_mode_tree);
    }
  }

  vp9_cost_tokens(cpi->mbmode_cost, (byte*)addr(ref fc->y_mode_prob[1]), vp9_intra_mode_tree);
  for (i = 0; i < INTRA_MODES; ++i) {
    vp9_cost_tokens((int*)addr(ref cpi->intra_uv_mode_cost[KEY_FRAME][i]),
                    (byte*)&vp9_kf_uv_mode_prob[i], vp9_intra_mode_tree);
    vp9_cost_tokens((int*)addr(ref cpi->intra_uv_mode_cost[INTER_FRAME][i]),
                    (byte*)addr(ref fc->uv_mode_prob[i]), vp9_intra_mode_tree);
  }

  for (i = 0; i < SWITCHABLE_FILTER_CONTEXTS; ++i) {
    vp9_cost_tokens((int*)addr(ref cpi->switchable_interp_costs[i]),
                    (byte*)addr(ref fc->switchable_interp_prob[i]), vp9_switchable_interp_tree);
  }

  for (i = TX_8X8; i < TX_SIZES; ++i) {
    for (j = 0; j < TX_SIZE_CONTEXTS; ++j) {
      vpx_prob* tx_probs = get_tx_probs((byte)i, j, &fc->tx_probs);
      int k;
      for (k = 0; k <= i; ++k) {
        int cost = 0;
        int m;
        for (m = 0; m <= k - ((k == i) ? 1 : 0); ++m) {
          if (m == k)
            cost += (vp9_prob_cost[tx_probs[m]]);
          else
            cost += (vp9_prob_cost[256 - (tx_probs[m])]);
        }
        cpi->tx_size_cost[i - 1][j][k] = cost;
      }
    }
  }
}

    private static void fill_token_costs(vp9_coeff_cost* c, A2<vp9_coeff_probs_model>* p)
    {
  vpx_prob* probs = stackalloc vpx_prob[ENTROPY_NODES];
  int i; int j; int k; int l;
  TX_SIZE t;
  for (t = TX_4X4; t <= TX_32X32; ++t)
    for (i = 0; i < PLANE_TYPES; ++i)
      for (j = 0; j < REF_TYPES; ++j)
        for (k = 0; k < COEF_BANDS; ++k)
          for (l = 0; l < ((k) == 0 ? 3 : COEFF_CONTEXTS); ++l) {
            
            vp9_model_to_full_probs((byte*)addr(ref p[t][i][j][k][l]), probs);
            vp9_cost_tokens((int *)addr(ref c[t][i][j][k][0][l]), probs, vp9_coef_tree);
            vp9_cost_tokens_skip((int *)addr(ref c[t][i][j][k][1][l]), probs,
                                 vp9_coef_tree);
            Debug.Assert(c[t][i][j][k][0][l][EOB_TOKEN] ==
                   c[t][i][j][k][1][l][EOB_TOKEN]);
          }
}

    // Values are now correlated to quantizer.
    private static readonly int* sad_per_bit16lut_8 = Tab.Zeroed<int>(256);
    private static readonly int* sad_per_bit4lut_8 = Tab.Zeroed<int>(256);

    private static void init_me_luts_bd(int* bit16lut, int* bit4lut, int range, vpx_bit_depth_t bit_depth)
    {
  int i;
  // Initialize the sad lut tables using a formulaic calculation for now.
  // This is to make it easier to resolve the impact of experimental changes
  // to the quantizer tables.
  for (i = 0; i < range; i++) {
    double q = vp9_convert_qindex_to_q(i, bit_depth);
    bit16lut[i] = (int)(0.0418 * q + 2.4107);
    bit4lut[i] = (int)(0.063 * q + 2.742);
  }
}

    internal static void vp9_init_me_luts()
    {
  init_me_luts_bd(sad_per_bit16lut_8, sad_per_bit4lut_8, QINDEX_RANGE,
                  VPX_BITS_8);
}

    private static readonly int* rd_boost_factor = Tab.I32(
        64, 32, 32, 32, 24, 16, 12, 12, 8, 8, 4, 4, 2, 2, 1, 0);

    // Note that the element below for frame type "USE_BUF_FRAME", which indicates
    // that the show frame flag is set, should not be used as no real frame
    // is encoded so we should not reach here. However, a dummy value
    // is inserted here to make sure the data structure has the right number
    // of values assigned.
    private static readonly int* rd_frame_type_factor = Tab.I32(
        128, 144, 128, 128, 144, 144, 0);

    // Configure Vizier RD parameters.
    // Later this function will use passed in command line values.
    internal static void vp9_init_rd_parameters(VP9_COMP* cpi)
    {
  RD_CONTROL* rdc = &cpi->rd_ctrl;

  // When |use_vizier_rc_params| is 1, we expect the rd parameters have been
  // initialized by the pass in values.
  // Be careful that parameters below are only initialized to 1, if we do not
  // pass values to them. It is desired to take care of each parameter when
  // using |use_vizier_rc_params|.
  if ((cpi->twopass.use_vizier_rc_params) != 0) return;

  // Make sure this function is floating point safe.
  ;

  rdc->rd_mult_inter_qp_fac = 1.0;
  rdc->rd_mult_arf_qp_fac = 1.0;
  rdc->rd_mult_key_qp_fac = 1.0;
}

    // Returns the default rd multiplier for inter frames for a given qindex.
    // The function here is a first pass estimate based on data from
    // a previous Vizer run
    private static double def_inter_rd_multiplier(int qindex)
    {
  return 4.15 + (0.001 * (double)qindex);
}

    // Returns the default rd multiplier for ARF/Golden Frames for a given qindex.
    // The function here is a first pass estimate based on data from
    // a previous Vizer run
    private static double def_arf_rd_multiplier(int qindex)
    {
  return 4.25 + (0.001 * (double)qindex);
}

    // Returns the default rd multiplier for key frames for a given qindex.
    // The function here is a first pass estimate based on data from
    // a previous Vizer run
    private static double def_kf_rd_multiplier(int qindex)
    {
  return 4.35 + (0.001 * (double)qindex);
}

    internal static int vp9_compute_rd_mult_based_on_qindex(VP9_COMP* cpi, int qindex)
    {
  RD_CONTROL* rdc = &cpi->rd_ctrl;
  int q = vp9_dc_quant(qindex, 0, cpi->common.bit_depth);
  // largest dc_quant is 21387, therefore rdmult should fit in int32_t
  int rdmult = q * q;

  if (((cpi->ext_ratectrl.ready) != 0) &&
      (cpi->ext_ratectrl.funcs.rc_type & VPX_RC_RDMULT) != 0 &&
      cpi->ext_ratectrl.ext_rdmult != VPX_DEFAULT_RDMULT) {
    return cpi->ext_ratectrl.ext_rdmult;
  }

  // Make sure this function is floating point safe.
  ;

  if (cpi->common.frame_type == KEY_FRAME) {
    double def_rd_q_mult = def_kf_rd_multiplier(qindex);
    rdmult = (int)((double)rdmult * def_rd_q_mult * rdc->rd_mult_key_qp_fac);
  } else if (((cpi->rc.is_src_frame_alt_ref) == 0) &&
             (((cpi->refresh_golden_frame) != 0) || ((cpi->refresh_alt_ref_frame) != 0))) {
    double def_rd_q_mult = def_arf_rd_multiplier(qindex);
    rdmult = (int)((double)rdmult * def_rd_q_mult * rdc->rd_mult_arf_qp_fac);
  } else {
    double def_rd_q_mult = def_inter_rd_multiplier(qindex);
    rdmult = (int)((double)rdmult * def_rd_q_mult * rdc->rd_mult_inter_qp_fac);
  }

  return rdmult > 0 ? rdmult : 1;
}

    private static int modulate_rdmult(VP9_COMP* cpi, int rdmult)
    {
  int64_t rdmult_64 = rdmult;
  if (cpi->oxcf.pass == 2 && (cpi->common.frame_type != KEY_FRAME)) {
    GF_GROUP* gf_group = &cpi->twopass.gf_group;
    FRAME_UPDATE_TYPE frame_type = gf_group->update_type[gf_group->index];
    int gfu_boost = ((cpi->multi_layer_arf) != 0)
                              ? gf_group->gfu_boost[gf_group->index]
                              : cpi->rc.gfu_boost;
    int boost_index = VPXMIN(15, (gfu_boost / 100));

    rdmult_64 = (rdmult_64 * rd_frame_type_factor[frame_type]) >> 7;
    rdmult_64 += ((rdmult_64 * rd_boost_factor[boost_index]) >> 7);
  }
  return (int)rdmult_64;
}

    internal static int vp9_compute_rd_mult(VP9_COMP* cpi, int qindex)
    {
  int rdmult = vp9_compute_rd_mult_based_on_qindex(cpi, qindex);
  if (((cpi->ext_ratectrl.ready) != 0) &&
      (cpi->ext_ratectrl.funcs.rc_type & VPX_RC_RDMULT) != 0 &&
      cpi->ext_ratectrl.ext_rdmult != VPX_DEFAULT_RDMULT) {
    return cpi->ext_ratectrl.ext_rdmult;
  }
  return modulate_rdmult(cpi, rdmult);
}

    internal static int vp9_get_adaptive_rdmult(VP9_COMP* cpi, double beta)
    {
  int rdmult = vp9_compute_rd_mult_based_on_qindex(cpi, cpi->common.base_qindex);
  rdmult = (int)((double)rdmult / beta);
  rdmult = rdmult > 0 ? rdmult : 1;
  return modulate_rdmult(cpi, rdmult);
}

    private static int compute_rd_thresh_factor(int qindex, vpx_bit_depth_t bit_depth)
    {
  double q;
  _ = bit_depth;
  q = vp9_dc_quant(qindex, 0, VPX_BITS_8) / 4.0;
  // TODO(debargha): Adjust the function below.
  return VPXMAX((int)(pow(q, RD_THRESH_POW) * 5.12), 8);
}

    internal static void vp9_initialize_me_consts(VP9_COMP* cpi, MACROBLOCK* x, int qindex)
    {
  _ = cpi;
  x->sadperbit16 = sad_per_bit16lut_8[qindex];
  x->sadperbit4 = sad_per_bit4lut_8[qindex];
}

    private static void set_block_thresholds(VP9_COMMON* cm, RD_OPT* rd)
    {
  int i; int bsize; int segment_id;

  for (segment_id = 0; segment_id < MAX_SEGMENTS; ++segment_id) {
    int qindex = clamp(vp9_get_qindex(&cm->seg, segment_id, cm->base_qindex) +
                  cm->y_dc_delta_q,
              0, MAXQ);
    int q = compute_rd_thresh_factor(qindex, cm->bit_depth);

    for (bsize = 0; bsize < BLOCK_SIZES; ++bsize) {
      // Threshold here seems unnecessarily harsh but fine given actual
      // range of values used for cpi->sf.thresh_mult[].
      int t = q * rd_thresh_block_size_factor[bsize];
      int thresh_max = INT_MAX / t;

      if (bsize >= BLOCK_8X8) {
        for (i = 0; i < MAX_MODES; ++i)
          rd->threshes[segment_id][bsize][i] = rd->thresh_mult[i] < thresh_max
                                                   ? rd->thresh_mult[i] * t / 4
                                                   : INT_MAX;
      } else {
        for (i = 0; i < MAX_REFS; ++i)
          rd->threshes[segment_id][bsize][i] =
              rd->thresh_mult_sub8x8[i] < thresh_max
                  ? rd->thresh_mult_sub8x8[i] * t / 4
                  : INT_MAX;
      }
    }
  }
}

    internal static void vp9_build_inter_mode_cost(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int i;
  for (i = 0; i < INTER_MODE_CONTEXTS; ++i) {
    vp9_cost_tokens((int *)addr(ref cpi->inter_mode_cost[i]), (byte*)addr(ref cm->fc->inter_mode_probs[i]),
                    vp9_inter_mode_tree);
  }
}

    internal static void vp9_initialize_rd_consts(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCK* x = &cpi->td.mb;
  MACROBLOCKD* xd = &cpi->td.mb.e_mbd;
  RD_OPT* rd = &cpi->rd;
  int i;

  ;

  rd->RDDIV = RDDIV_BITS;  // In bits (to multiply D by 128).
  rd->RDMULT = vp9_compute_rd_mult(cpi, cm->base_qindex + cm->y_dc_delta_q);

  set_error_per_bit(x, rd->RDMULT);

  x->select_tx_size = (cpi->sf.tx_size_search_method == USE_LARGESTALL &&
                       cm->frame_type != KEY_FRAME)
                          ? 0
                          : 1;

  set_block_thresholds(cm, rd);
  set_partition_probs(cm, xd);

  if (cpi->oxcf.pass == 1) {
    if ((frame_is_intra_only(cm)) == 0)
      vp9_build_nmv_cost_table(
          x->nmvjointcost,
          (cm->allow_high_precision_mv != 0 ? (int**)&x->nmvcost_hp : (int**)&x->nmvcost),
          &cm->fc->nmvc, cm->allow_high_precision_mv);
  } else {
    if (((cpi->sf.use_nonrd_pick_mode) == 0) || cm->frame_type == KEY_FRAME)
      fill_token_costs((A2<A2<A6<A2<A6<A12<uint>>>>>>*)&(x->token_costs), (A2<A2<A6<A6<A3<byte>>>>>*)&(cm->fc->coef_probs));

    if (cpi->sf.partition_search_type != VAR_BASED_PARTITION ||
        cm->frame_type == KEY_FRAME) {
      for (i = 0; i < PARTITION_CONTEXTS; ++i)
        vp9_cost_tokens((int*)addr(ref cpi->partition_cost[i]), get_partition_probs(xd, i),
                        vp9_partition_tree);
    }

    if (((cpi->sf.use_nonrd_pick_mode) == 0) || (cm->current_video_frame & 0x07) == 1 ||
        cm->frame_type == KEY_FRAME) {
      fill_mode_costs(cpi);

      if ((frame_is_intra_only(cm)) == 0) {
        vp9_build_nmv_cost_table(
            x->nmvjointcost,
            (cm->allow_high_precision_mv != 0 ? (int**)&x->nmvcost_hp : (int**)&x->nmvcost),
            &cm->fc->nmvc, cm->allow_high_precision_mv);
        vp9_build_inter_mode_cost(cpi);
      }
    }
  }
}

    // NOTE: The tables below must be of the same size.

    // The functions described below are sampled at the four most significant
    // bits of x^2 + 8 / 256.

    // Normalized rate:
    // This table models the rate for a Laplacian source with given variance
    // when quantized with a uniform quantizer with given stepsize. The
    // closed form expression is:
    // Rn(x) = H(sqrt(r)) + sqrt(r)*[1 + H(r)/(1 - r)],
    // where r = exp(-sqrt(2) * x) and x = qpstep / sqrt(variance),
    // and H(x) is the binary entropy function.
    private static readonly int* rate_tab_q10 = Tab.I32(
        65536, 6086, 5574, 5275, 5063, 4899, 4764, 4651, 4553, 4389, 4255, 4142, 4044, 3958, 3881, 3811,
        3748, 3635, 3538, 3453, 3376, 3307, 3244, 3186, 3133, 3037, 2952, 2877, 2809, 2747, 2690, 2638,
        2589, 2501, 2423, 2353, 2290, 2232, 2179, 2130, 2084, 2001, 1928, 1862, 1802, 1748, 1698, 1651,
        1608, 1530, 1460, 1398, 1342, 1290, 1243, 1199, 1159, 1086, 1021, 963, 911, 864, 821, 781,
        745, 680, 623, 574, 530, 490, 455, 424, 395, 345, 304, 269, 239, 213, 190, 171,
        154, 126, 104, 87, 73, 61, 52, 44, 38, 28, 21, 16, 12, 10, 8, 6,
        5, 3, 2, 1, 1, 1, 0, 0);

    // Normalized distortion:
    // This table models the normalized distortion for a Laplacian source
    // with given variance when quantized with a uniform quantizer
    // with given stepsize. The closed form expression is:
    // Dn(x) = 1 - 1/sqrt(2) * x / sinh(x/sqrt(2))
    // where x = qpstep / sqrt(variance).
    // Note the actual distortion is Dn * variance.
    private static readonly int* dist_tab_q10 = Tab.I32(
        0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 4, 5, 5, 6, 7, 7,
        8, 9, 11, 12, 13, 15, 16, 17, 18, 21, 24, 26, 29, 31, 34, 36,
        39, 44, 49, 54, 59, 64, 69, 73, 78, 88, 97, 106, 115, 124, 133, 142,
        151, 167, 184, 200, 215, 231, 245, 260, 274, 301, 327, 351, 375, 397, 418, 439,
        458, 495, 528, 559, 587, 613, 637, 659, 680, 717, 749, 777, 801, 823, 842, 859,
        874, 899, 919, 936, 949, 960, 969, 977, 983, 994, 1001, 1006, 1010, 1013, 1015, 1017,
        1018, 1020, 1022, 1022, 1023, 1023, 1023, 1024);
    private static readonly int* xsq_iq_q10 = Tab.I32(
        0, 4, 8, 12, 16, 20, 24, 28, 32, 40, 48, 56, 64, 72, 80, 88,
        96, 112, 128, 144, 160, 176, 192, 208, 224, 256, 288, 320, 352, 384, 416, 448,
        480, 544, 608, 672, 736, 800, 864, 928, 992, 1120, 1248, 1376, 1504, 1632, 1760, 1888,
        2016, 2272, 2528, 2784, 3040, 3296, 3552, 3808, 4064, 4576, 5088, 5600, 6112, 6624, 7136, 7648,
        8160, 9184, 10208, 11232, 12256, 13280, 14304, 15328, 16352, 18400, 20448, 22496, 24544, 26592, 28640, 30688,
        32736, 36832, 40928, 45024, 49120, 53216, 57312, 61408, 65504, 73696, 81888, 90080, 98272, 106464, 114656, 122848,
        131040, 147424, 163808, 180192, 196576, 212960, 229344, 245728);

    private static void model_rd_norm(int xsq_q10, int* r_q10, int* d_q10)
    {
  int tmp = (xsq_q10 >> 2) + 8;
  int k = get_msb(tmp) - 3;
  int xq = (k << 3) + ((tmp >> k) & 0x7);
  int one_q10 = 1 << 10;
  int a_q10 = ((xsq_q10 - xsq_iq_q10[xq]) << 10) >> (2 + k);
  int b_q10 = one_q10 - a_q10;
  *r_q10 = (rate_tab_q10[xq] * b_q10 + rate_tab_q10[xq + 1] * a_q10) >> 10;
  *d_q10 = (dist_tab_q10[xq] * b_q10 + dist_tab_q10[xq + 1] * a_q10) >> 10;
}

    private const uint32_t MAX_XSQ_Q10 = 245727;

    internal static void vp9_model_rd_from_var_lapndz(uint var, uint n_log2, uint qstep, int* rate, int64_t* dist)
    {
  // This function models the rate and distortion for a Laplacian
  // source with given variance when quantized with a uniform quantizer
  // with given stepsize. The closed form expressions are in:
  // Hang and Chen, "Source Model for transform video coder and its
  // application - Part I: Fundamental Theory", IEEE Trans. Circ.
  // Sys. for Video Tech., April 1997.
  if (var == 0) {
    *rate = 0;
    *dist = 0;
  } else {
    int d_q10; int r_q10;
    uint64_t xsq_q10_64 = (((uint64_t)qstep * qstep << (int)(n_log2 + 10)) + (var >> 1)) / var;
    int xsq_q10 = (int)VPXMIN(xsq_q10_64, MAX_XSQ_Q10);
    model_rd_norm(xsq_q10, &r_q10, &d_q10);
    *rate = ROUND_POWER_OF_TWO(r_q10 << (int)n_log2, 10 - VP9_PROB_COST_SHIFT);
    *dist = (var * (int64_t)d_q10 + 512) >> 10;
  }
}

    // Disable gcc 12.2 false positive warning.
    // warning: writing 1 byte into a region of size 0 [-Wstringop-overflow=]
    internal static void vp9_get_entropy_contexts(BLOCK_SIZE bsize, TX_SIZE tx_size, macroblockd_plane* pd, ENTROPY_CONTEXT* t_above, ENTROPY_CONTEXT* t_left)
    {
  BLOCK_SIZE plane_bsize = get_plane_block_size(bsize, pd);
  int num_4x4_w = num_4x4_blocks_wide_lookup[plane_bsize];
  int num_4x4_h = num_4x4_blocks_high_lookup[plane_bsize];
  ENTROPY_CONTEXT* above = pd->above_context;
  ENTROPY_CONTEXT* left = pd->left_context;

  int i;
  switch (tx_size) {
    case TX_4X4:
      memcpy(t_above, above, sizeof(ENTROPY_CONTEXT) * num_4x4_w);
      memcpy(t_left, left, sizeof(ENTROPY_CONTEXT) * num_4x4_h);
      break;
    case TX_8X8:
      for (i = 0; i < num_4x4_w; i += 2)
        t_above[i] = (byte)((!((*( uint16_t *)&above[i]) == 0)) ? 1 : 0);
      for (i = 0; i < num_4x4_h; i += 2)
        t_left[i] = (byte)((!((*( uint16_t *)&left[i]) == 0)) ? 1 : 0);
      break;
    case TX_16X16:
      for (i = 0; i < num_4x4_w; i += 4)
        t_above[i] = (byte)((!((*( uint32_t *)&above[i]) == 0)) ? 1 : 0);
      for (i = 0; i < num_4x4_h; i += 4)
        t_left[i] = (byte)((!((*( uint32_t *)&left[i]) == 0)) ? 1 : 0);
      break;
    default:
      Debug.Assert(tx_size == TX_32X32);
      for (i = 0; i < num_4x4_w; i += 8)
        t_above[i] = (byte)((!((*( uint64_t *)&above[i]) == 0)) ? 1 : 0);
      for (i = 0; i < num_4x4_h; i += 8)
        t_left[i] = (byte)((!((*( uint64_t *)&left[i]) == 0)) ? 1 : 0);
      break;
  }
}

    internal static void vp9_mv_pred(VP9_COMP* cpi, MACROBLOCK* x, uint8_t* ref_y_buffer, int ref_y_stride, int ref_frame, BLOCK_SIZE block_size)
    {
  int i;
  int zero_seen = 0;
  int best_index = 0;
  int best_sad = INT_MAX;
  int this_sad = INT_MAX;
  int max_mv = 0;
  int near_same_nearest;
  uint8_t* src_y_ptr = x->plane[0].src.buf;
  uint8_t* ref_y_ptr;
  int num_mv_refs = MAX_MV_REF_CANDIDATES + ((block_size < x->max_partition_size) ? 1 : 0);

  MV* pred_mv = stackalloc MV[3];
  pred_mv[0] = x->mbmi_ext->ref_mvs[ref_frame][0].as_mv;
  pred_mv[1] = x->mbmi_ext->ref_mvs[ref_frame][1].as_mv;
  pred_mv[2] = x->pred_mv[ref_frame];
  Debug.Assert(num_mv_refs <= (int)((3 * sizeof(MV)) / sizeof(MV)));

  near_same_nearest = ((x->mbmi_ext->ref_mvs[ref_frame][0].as_int ==
                      x->mbmi_ext->ref_mvs[ref_frame][1].as_int) ? 1 : 0);

  // Get the sad for each candidate reference mv.
  for (i = 0; i < num_mv_refs; ++i) {
    MV* this_mv = &pred_mv[i];
    int fp_row; int fp_col;
    if (this_mv->row == INT16_MAX || this_mv->col == INT16_MAX) continue;
    if (i == 1 && (near_same_nearest != 0)) continue;
    fp_row = (this_mv->row + 3 + ((this_mv->row >= 0) ? 1 : 0)) >> 3;
    fp_col = (this_mv->col + 3 + ((this_mv->col >= 0) ? 1 : 0)) >> 3;
    max_mv = VPXMAX(max_mv, VPXMAX(abs(this_mv->row), abs(this_mv->col)) >> 3);

    if (fp_row == 0 && fp_col == 0 && (zero_seen != 0)) continue;
    zero_seen |= ((fp_row == 0 && fp_col == 0) ? 1 : 0);

    ref_y_ptr = &ref_y_buffer[ref_y_stride * fp_row + fp_col];
    // Find sad for current vector.
    this_sad = (int)(cpi->fn_ptr[block_size].sdf(src_y_ptr, x->plane[0].src.stride,
                                           ref_y_ptr, ref_y_stride));
    // Note if it is the best so far.
    if (this_sad < best_sad) {
      best_sad = this_sad;
      best_index = i;
    }
  }

  // Note the index of the mv that worked best in the reference list.
  x->mv_best_ref_index[ref_frame] = best_index;
  x->max_mv_context[ref_frame] = (uint)max_mv;
  x->pred_mv_sad[ref_frame] = best_sad;
}

    internal static void vp9_setup_pred_block(MACROBLOCKD* xd, buf_2d* dst, YV12_BUFFER_CONFIG* src, int mi_row, int mi_col, scale_factors* scale, scale_factors* scale_uv)
    {
  int i;

  dst[0].buf = src->y_buffer;
  dst[0].stride = src->y_stride;
  dst[1].buf = src->u_buffer;
  dst[2].buf = src->v_buffer;
  dst[1].stride = dst[2].stride = src->uv_stride;

  for (i = 0; i < MAX_MB_PLANE; ++i) {
    setup_pred_plane(dst + i, dst[i].buf, dst[i].stride, mi_row, mi_col,
                     (i != 0) ? scale_uv : scale, xd->plane[i].subsampling_x,
                     xd->plane[i].subsampling_y);
  }
}

    internal static int vp9_raster_block_offset(BLOCK_SIZE plane_bsize, int raster_block, int stride)
    {
  int bw = b_width_log2_lookup[plane_bsize];
  int y = 4 * (raster_block >> bw);
  int x = 4 * (raster_block & ((1 << bw) - 1));
  return y * stride + x;
}

    internal static int16_t* vp9_raster_block_offset_int16(BLOCK_SIZE plane_bsize, int raster_block, int16_t* @base)
    {
  int stride = 4 * num_4x4_blocks_wide_lookup[plane_bsize];
  return @base + vp9_raster_block_offset(plane_bsize, raster_block, stride);
}

    internal static YV12_BUFFER_CONFIG* vp9_get_scaled_ref_frame(VP9_COMP* cpi, int ref_frame)
    {
  VP9_COMMON* cm = &cpi->common;
  int scaled_idx = cpi->scaled_ref_idx[ref_frame - 1];
  int ref_idx = get_ref_frame_buf_idx(cpi, ref_frame);
  Debug.Assert(ref_frame >= LAST_FRAME && ref_frame <= ALTREF_FRAME);
  return (scaled_idx != ref_idx && scaled_idx != INVALID_IDX)
             ? addr(ref cm->buffer_pool->frame_bufs[scaled_idx].buf)
             : null;
}

    internal static int vp9_get_switchable_rate(VP9_COMP* cpi, MACROBLOCKD* xd)
    {
  MODE_INFO* mi = xd->mi[0];
  int ctx = get_pred_context_switchable_interp(xd);
  return SWITCHABLE_INTERP_RATE_FACTOR *
         cpi->switchable_interp_costs[ctx][mi->interp_filter];
}

    internal static void vp9_set_rd_speed_thresholds(VP9_COMP* cpi)
    {
  int i;
  RD_OPT* rd = &cpi->rd;
  SPEED_FEATURES* sf = &cpi->sf;

  // Set baseline threshold values.
  for (i = 0; i < MAX_MODES; ++i)
    rd->thresh_mult[i] = cpi->oxcf.mode == BEST ? -500 : 0;

  if ((sf->adaptive_rd_thresh) != 0) {
    rd->thresh_mult[THR_NEARESTMV] = 300;
    rd->thresh_mult[THR_NEARESTG] = 300;
    rd->thresh_mult[THR_NEARESTA] = 300;
  } else {
    rd->thresh_mult[THR_NEARESTMV] = 0;
    rd->thresh_mult[THR_NEARESTG] = 0;
    rd->thresh_mult[THR_NEARESTA] = 0;
  }

  rd->thresh_mult[THR_DC] += 1000;

  rd->thresh_mult[THR_NEWMV] += 1000;
  rd->thresh_mult[THR_NEWA] += 1000;
  rd->thresh_mult[THR_NEWG] += 1000;

  rd->thresh_mult[THR_NEARMV] += 1000;
  rd->thresh_mult[THR_NEARA] += 1000;
  rd->thresh_mult[THR_COMP_NEARESTLA] += 1000;
  rd->thresh_mult[THR_COMP_NEARESTGA] += 1000;

  rd->thresh_mult[THR_TM] += 1000;

  rd->thresh_mult[THR_COMP_NEARLA] += 1500;
  rd->thresh_mult[THR_COMP_NEWLA] += 2000;
  rd->thresh_mult[THR_NEARG] += 1000;
  rd->thresh_mult[THR_COMP_NEARGA] += 1500;
  rd->thresh_mult[THR_COMP_NEWGA] += 2000;

  rd->thresh_mult[THR_ZEROMV] += 2000;
  rd->thresh_mult[THR_ZEROG] += 2000;
  rd->thresh_mult[THR_ZEROA] += 2000;
  rd->thresh_mult[THR_COMP_ZEROLA] += 2500;
  rd->thresh_mult[THR_COMP_ZEROGA] += 2500;

  rd->thresh_mult[THR_H_PRED] += 2000;
  rd->thresh_mult[THR_V_PRED] += 2000;
  rd->thresh_mult[THR_D45_PRED] += 2500;
  rd->thresh_mult[THR_D135_PRED] += 2500;
  rd->thresh_mult[THR_D117_PRED] += 2500;
  rd->thresh_mult[THR_D153_PRED] += 2500;
  rd->thresh_mult[THR_D207_PRED] += 2500;
  rd->thresh_mult[THR_D63_PRED] += 2500;
}

    internal static void vp9_set_rd_speed_thresholds_sub8x8(VP9_COMP* cpi)
    {
  /* static vp9_set_rd_speed_thresholds_sub8x8_thresh_mult hoisted to vp9_set_rd_speed_thresholds_sub8x8_thresh_mult */
  RD_OPT* rd = &cpi->rd;
  int idx = ((cpi->oxcf.mode == BEST) ? 1 : 0);
  memcpy(rd->thresh_mult_sub8x8, (void*)&vp9_set_rd_speed_thresholds_sub8x8_thresh_mult[idx], (nuint)(sizeof(A6<int>)));
}

    internal static void vp9_update_rd_thresh_fact(A30<int>* factor_buf, int rd_thresh, int bsize, int best_mode_index)
    {
  if (rd_thresh > 0) {
    int top_mode = bsize < BLOCK_8X8 ? MAX_REFS : MAX_MODES;
    int mode;
    for (mode = 0; mode < top_mode; ++mode) {
      BLOCK_SIZE min_size = (byte)(VPXMAX(bsize - 1, BLOCK_4X4));
      BLOCK_SIZE max_size = (byte)(VPXMIN(bsize + 2, BLOCK_64X64));
      BLOCK_SIZE bs;
      for (bs = min_size; bs <= max_size; ++bs) {
        int* fact = addr(ref factor_buf[bs][mode]);
        if (mode == best_mode_index) {
          *fact -= (*fact >> 4);
        } else {
          *fact = VPXMIN(*fact + RD_THRESH_INC, rd_thresh * RD_THRESH_MAX_FACT);
        }
      }
    }
  }
}

    internal static int vp9_get_intra_cost_penalty(VP9_COMP* cpi, BLOCK_SIZE bsize, int qindex, int qdelta)
    {
  // Reduce the intra cost penalty for small blocks (<=16x16).
  int reduction_fac = (bsize <= BLOCK_16X16) ? ((bsize <= BLOCK_8X8) ? 4 : 2) : 0;

  if (((cpi->noise_estimate.enabled) != 0) && cpi->noise_estimate.level == kHigh)
    // Don't reduce intra cost penalty if estimated noise level is high.
    reduction_fac = 0;

  // Always use VPX_BITS_8 as input here because the penalty is applied
  // to rate not distortion so we want a consistent penalty for all bit
  // depths. If the actual bit depth were passed in here then the value
  // retured by vp9_dc_quant() would scale with the bit depth and we would
  // then need to apply inverse scaling to correct back to a bit depth
  // independent rate penalty.
  return (20 * vp9_dc_quant(qindex, qdelta, VPX_BITS_8)) >> reduction_fac;
}
}

internal unsafe struct RD_CONTROL
{
    public double rd_mult_inter_qp_fac;
    public double rd_mult_arf_qp_fac;
    public double rd_mult_key_qp_fac;
}

internal unsafe struct RD_OPT
{
    public fixed int thresh_mult[MAX_MODES];
    public fixed int thresh_mult_sub8x8[MAX_REFS];
    public A8<A13<A30<int>>> threshes;
    public A4<A3<int64_t>> prediction_type_threshes;
    public A4<A4<int64_t>> filter_threshes;
    public A4<A3<int64_t>> prediction_type_threshes_prev;
    public A4<A4<int64_t>> filter_threshes_prev;
    public int RDMULT;
    public int RDDIV;
    public double r0;
}

internal unsafe struct RD_COST
{
    public int rate;
    public int64_t dist;
    public int64_t rdcost;
}
