//-----------------------------------------------------------------------------
// Filename: vp9_pickmode.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_pickmode.h
//  - vp9/encoder/vp9_pickmode.c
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
 *  Copyright (c) 2014 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_pickmode
{
    // ---- vp9_pickmode.h ----

    // ---- vp9_pickmode.c ----



    private static readonly A4<int>* pos_shift_16x16 = Tab.Make<A4<int>, int>(
        9, 10, 13, 14, 11, 12, 15, 16, 17, 18, 21, 22, 19, 20, 23, 24);

    private static int mv_refs_rt(VP9_COMP* cpi, VP9_COMMON* cm, MACROBLOCK* x, MACROBLOCKD* xd, TileInfo* tile, MODE_INFO* mi, MV_REFERENCE_FRAME ref_frame, int_mv* mv_ref_list, int_mv* base_mv, int mi_row, int mi_col, int use_base_mv)
    {
  int* ref_sign_bias = cm->ref_frame_sign_bias;
  int i; int refmv_count = 0;

  POSITION* mv_ref_search = (POSITION*)&mv_ref_blocks[mi->sb_type];

  int different_ref_found = 0;
  int context_counter = 0;
  int const_motion = 0;

  // Blank the reference vector list
  memset(mv_ref_list, 0, sizeof(int_mv) * MAX_MV_REF_CANDIDATES);

  // The nearest 2 blocks are treated differently
  // if the size < 8x8 we get the mv from the bmi substructure,
  // and we also need to keep a mode count.
  for (i = 0; i < 2; ++i) {
    POSITION* mv_ref = &mv_ref_search[i];
    if ((is_inside(tile, mi_col, mi_row, cm->mi_rows, mv_ref)) != 0) {
      MODE_INFO* candidate_mi = xd->mi[mv_ref->col + mv_ref->row * xd->mi_stride];
      // Keep counts for entropy encoding.
      context_counter += mode_2_counter[candidate_mi->mode];
      different_ref_found = 1;

      if (candidate_mi->ref_frame[0] == ref_frame)
        do {                                                      
    if (
                        (refmv_count != 0)) {                                      
      if ((get_sub_block_mv(candidate_mi, 0, mv_ref->col, -1)).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[(
                        refmv_count)] = (get_sub_block_mv(candidate_mi, 0, mv_ref->col, -1));                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[(
                        refmv_count)++] = (get_sub_block_mv(candidate_mi, 0, mv_ref->col, -1));                
    }                                                       
  } while (0 != 0);
    }
  }

  const_motion = 1;

  // Check the rest of the neighbors in much the same way
  // as before except we don't need to keep track of sub blocks or
  // mode counts.
  for (; i < MVREF_NEIGHBOURS && (refmv_count == 0); ++i) {
    POSITION* mv_ref = &mv_ref_search[i];
    if ((is_inside(tile, mi_col, mi_row, cm->mi_rows, mv_ref)) != 0) {
      MODE_INFO* candidate_mi = xd->mi[mv_ref->col + mv_ref->row * xd->mi_stride];
      different_ref_found = 1;

      if (candidate_mi->ref_frame[0] == ref_frame)
        do {                                                      
    if ( (refmv_count != 0)) {                                      
      if ((candidate_mi->mv[0]).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[( refmv_count)] = (candidate_mi->mv[0]);                
        goto  Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[( refmv_count)++] = (candidate_mi->mv[0]);                
    }                                                       
  } while (0 != 0);
    }
  }

  // Since we couldn't find 2 mvs from the same reference frame
  // go back through the neighbors and find motion vectors from
  // different reference frames.
  if ((different_ref_found != 0) && (refmv_count == 0)) {
    for (i = 0; i < MVREF_NEIGHBOURS; ++i) {
      POSITION* mv_ref = &mv_ref_search[i];
      if ((is_inside(tile, mi_col, mi_row, cm->mi_rows, mv_ref)) != 0) {
        MODE_INFO* candidate_mi = xd->mi[mv_ref->col + mv_ref->row * xd->mi_stride];

        // If the candidate is INTRA we don't want to consider its mv.
        do {                                                                        
    if ((is_inter_block(candidate_mi)) != 0) {                                               
      if ((candidate_mi)-> ref_frame[0] != ( ref_frame))                                
        do {                                                      
    if (        
                        
                                 (refmv_count != 0)) {                                      
      if ((scale_mv((candidate_mi), 0,  ref_frame,  ref_sign_bias)).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[(        
                        
                                 refmv_count)] = (scale_mv((candidate_mi), 0,  ref_frame,  ref_sign_bias));                
        goto   Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[(        
                        
                                 refmv_count)++] = (scale_mv((candidate_mi), 0,  ref_frame,  ref_sign_bias));                
    }                                                       
  } while (0 != 0);                      
      if (((has_second_ref(candidate_mi)) != 0) && (candidate_mi)-> ref_frame[1] != ( ref_frame) &&      
          (candidate_mi)->mv[1].as_int != (candidate_mi)->mv[0].as_int)                       
        do {                                                      
    if (        
                        
                                 (refmv_count != 0)) {                                      
      if ((scale_mv((candidate_mi), 1,  ref_frame,  ref_sign_bias)).as_int != ( mv_ref_list)[0].as_int) {         
        ( mv_ref_list)[(        
                        
                                 refmv_count)] = (scale_mv((candidate_mi), 1,  ref_frame,  ref_sign_bias));                
        goto   Done;                                          
      }                                                     
    } else {                                                
      ( mv_ref_list)[(        
                        
                                 refmv_count)++] = (scale_mv((candidate_mi), 1,  ref_frame,  ref_sign_bias));                
    }                                                       
  } while (0 != 0);                      
    }                                                                         
  } while (0 != 0);
      }
    }
  }
  if ((use_base_mv != 0) &&
      ((cpi->svc.layer_context[cpi->svc.temporal_layer_id].is_key_frame) == 0) &&
      ref_frame == LAST_FRAME) {
    // Get base layer mv.
    int prev_layer = cpi->svc.spatial_layer_id - 1;
    int index = (mi_col >> 1) + (mi_row >> 1) * cpi->svc.mi_cols[prev_layer];
    // prev_frame->mvs[] is allocated to size mi_cols * mi_rows corresponding
    // to the previous spatial layer, so the index check is against
    // svc.mi_col/rows[prev_layer].
    if (index < cpi->svc.mi_cols[prev_layer] * cpi->svc.mi_rows[prev_layer]) {
      MV_REF* candidate = &cm->prev_frame->mvs[index];
      // Avoid using base_mv if scaled mv is out of range, for either component.
      if (candidate->mv[0].as_int != INVALID_MV &&
          abs(candidate->mv[0].as_mv.row) <= INT16_MAX >> 1 &&
          abs(candidate->mv[0].as_mv.col) <= INT16_MAX >> 1) {
        base_mv->as_mv.row = (short)(candidate->mv[0].as_mv.row * 2);
        base_mv->as_mv.col = (short)(candidate->mv[0].as_mv.col * 2);
        clamp_mv_ref(&base_mv->as_mv, xd);
      } else {
        base_mv->as_int = INVALID_MV;
      }
    }
  }

Done:

  x->mbmi_ext->mode_context[ref_frame] = (byte)counter_to_context[context_counter];

  // Clamp vectors
  for (i = 0; i < MAX_MV_REF_CANDIDATES; ++i)
    clamp_mv_ref(&mv_ref_list[i].as_mv, xd);

  return const_motion;
}

    private static int combined_motion_search(VP9_COMP* cpi, MACROBLOCK* x, BLOCK_SIZE bsize, int mi_row, int mi_col, int_mv* tmp_mv, int* rate_mv, int64_t best_rd_sofar, int use_base_mv)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  buf_2d* backup_yv12 = stackalloc buf_2d[MAX_MB_PLANE]; memset(backup_yv12, 0, 3 * sizeof(buf_2d));
  int step_param = cpi->sf.mv.fullpel_search_step_param;
  int sadpb = x->sadperbit16;
  MV mvp_full;
  int @ref = mi->ref_frame[0];
  MV ref_mv = x->mbmi_ext->ref_mvs[@ref][0].as_mv;
  MV center_mv;
  uint32_t dis;
  int rate_mode;
  MvLimits tmp_mv_limits = x->mv_limits;
  int rv = 0;
  int* cost_list = stackalloc int[5];
  int search_subpel = 1;
  YV12_BUFFER_CONFIG* scaled_ref_frame = vp9_get_scaled_ref_frame(cpi, @ref);
  if (scaled_ref_frame != null) {
    int i;
    // Swap out the reference frame for a version that's been scaled to
    // match the resolution of the current frame, allowing the existing
    // motion search code to be used without additional modifications.
    for (i = 0; i < MAX_MB_PLANE; i++) backup_yv12[i] = xd->plane[i].pre[0];
    vp9_setup_pre_planes(xd, 0, scaled_ref_frame, mi_row, mi_col, null);
  }
  vp9_set_mv_search_range(&x->mv_limits, &ref_mv);

  // Limit motion vector for large lightning change.
  if (cpi->oxcf.speed > 5 && ((x->lowvar_highsumdiff) != 0)) {
    x->mv_limits.col_min = VPXMAX(x->mv_limits.col_min, -10);
    x->mv_limits.row_min = VPXMAX(x->mv_limits.row_min, -10);
    x->mv_limits.col_max = VPXMIN(x->mv_limits.col_max, 10);
    x->mv_limits.row_max = VPXMIN(x->mv_limits.row_max, 10);
  }

  Debug.Assert(x->mv_best_ref_index[@ref] <= 2);
  if (x->mv_best_ref_index[@ref] < 2)
    mvp_full = x->mbmi_ext->ref_mvs[@ref][x->mv_best_ref_index[@ref]].as_mv;
  else
    mvp_full = x->pred_mv[@ref];

  mvp_full.col >>= 3;
  mvp_full.row >>= 3;

  if (use_base_mv == 0)
    center_mv = ref_mv;
  else
    center_mv = tmp_mv->as_mv;

  if ((x->sb_use_mv_part) != 0) {
    tmp_mv->as_mv.row = (short)(x->sb_mvrow_part >> 3);
    tmp_mv->as_mv.col = (short)(x->sb_mvcol_part >> 3);
  } else {
    vp9_full_pixel_search(
        cpi, x, bsize, &mvp_full, step_param, cpi->sf.mv.search_method, sadpb,
        cond_cost_list(cpi, cost_list), &center_mv, &tmp_mv->as_mv, INT_MAX, 0);
  }

  x->mv_limits = tmp_mv_limits;

  // calculate the bit cost on motion vector
  mvp_full.row = (short)(tmp_mv->as_mv.row * 8);
  mvp_full.col = (short)(tmp_mv->as_mv.col * 8);

  *rate_mv = vp9_mv_bit_cost(&mvp_full, &ref_mv, x->nmvjointcost, x->mvcost,
                             MV_COST_WEIGHT);

  rate_mode =
      (int)(cpi->inter_mode_cost[x->mbmi_ext->mode_context[@ref]][((NEWMV)-NEARESTMV)]);
  rv =
      ((!(ROUND_POWER_OF_TWO(((int64_t)( (*rate_mv + rate_mode))) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( 0) << ( x->rddiv)) > best_rd_sofar)) ? 1 : 0);

  // For SVC on non-reference frame, avoid subpel for (0, 0) motion.
  if (((cpi->use_svc) != 0) && ((cpi->svc.non_reference_frame) != 0)) {
    if (mvp_full.row == 0 && mvp_full.col == 0) search_subpel = 0;
  }

  if ((rv != 0) && (search_subpel != 0)) {
    SUBPEL_FORCE_STOP subpel_force_stop = cpi->sf.mv.subpel_force_stop;
    if ((use_base_mv != 0) && ((cpi->sf.base_mv_aggressive) != 0)) subpel_force_stop = HALF_PEL;
    if ((cpi->sf.mv.enable_adaptive_subpel_force_stop) != 0) {
      int mv_thresh = cpi->sf.mv.adapt_subpel_force_stop.mv_thresh;
      if (abs(tmp_mv->as_mv.row) >= mv_thresh ||
          abs(tmp_mv->as_mv.col) >= mv_thresh)
        subpel_force_stop = cpi->sf.mv.adapt_subpel_force_stop.force_stop_above;
      else
        subpel_force_stop = cpi->sf.mv.adapt_subpel_force_stop.force_stop_below;
    }
    cpi->find_fractional_mv_step(
        x, &tmp_mv->as_mv, &ref_mv, cpi->common.allow_high_precision_mv,
        x->errorperbit, addr(ref cpi->fn_ptr[bsize]), subpel_force_stop,
        cpi->sf.mv.subpel_search_level, cond_cost_list(cpi, cost_list),
        x->nmvjointcost, x->mvcost, &dis, &x->pred_sse[@ref], null, 0, 0,
        cpi->sf.use_accurate_subpel_search);
    *rate_mv = vp9_mv_bit_cost(&tmp_mv->as_mv, &ref_mv, x->nmvjointcost,
                               x->mvcost, MV_COST_WEIGHT);
  }

  if (scaled_ref_frame != null) {
    int i;
    for (i = 0; i < MAX_MB_PLANE; i++) xd->plane[i].pre[0] = backup_yv12[i];
  }
  return rv;
}

    private static void block_variance(uint8_t* src, int src_stride, uint8_t* @ref, int ref_stride, int w, int h, uint* sse, int* sum, int block_size, uint32_t* sse8x8, int* sum8x8, uint32_t* var8x8)
    {
  int i; int j; int k = 0;
  uint32_t k_sqr = 0;

  *sse = 0;
  *sum = 0;

  for (i = 0; i < h; i += block_size) {
    for (j = 0; j < w; j += block_size) {
      vpx_get8x8var_simd(src + src_stride * i + j, src_stride,
                    @ref + ref_stride * i + j, ref_stride, &sse8x8[k],
                    &sum8x8[k]);
      *sse += sse8x8[k];
      *sum += sum8x8[k];
      k_sqr = (uint32_t)(((int64_t)sum8x8[k] * sum8x8[k]) >> 6);
      var8x8[k] = sse8x8[k] > k_sqr ? sse8x8[k] - k_sqr : k_sqr - sse8x8[k];
      k++;
    }
  }
}

    private static void calculate_variance(int bw, int bh, TX_SIZE tx_size, uint* sse_i, int* sum_i, uint* var_o, uint* sse_o, int* sum_o)
    {
  BLOCK_SIZE unit_size = txsize_to_bsize[tx_size];
  int nw = 1 << (bw - b_width_log2_lookup[unit_size]);
  int nh = 1 << (bh - b_height_log2_lookup[unit_size]);
  int i; int j; int k = 0;
  uint32_t k_sqr = 0;

  for (i = 0; i < nh; i += 2) {
    for (j = 0; j < nw; j += 2) {
      sse_o[k] = sse_i[i * nw + j] + sse_i[i * nw + j + 1] +
                 sse_i[(i + 1) * nw + j] + sse_i[(i + 1) * nw + j + 1];
      sum_o[k] = sum_i[i * nw + j] + sum_i[i * nw + j + 1] +
                 sum_i[(i + 1) * nw + j] + sum_i[(i + 1) * nw + j + 1];
      k_sqr = (uint32_t)(((int64_t)sum_o[k] * sum_o[k]) >>
                         (b_width_log2_lookup[unit_size] +
                          b_height_log2_lookup[unit_size] + 6));
      var_o[k] = sse_o[k] > k_sqr ? sse_o[k] - k_sqr : k_sqr - sse_o[k];
      k++;
    }
  }
}

    // Adjust the ac_thr according to speed, width, height and normalized sum
    private static int ac_thr_factor(int speed, int width, int height, int norm_sum)
    {
  if (speed >= 8 && norm_sum < 5) {
    if (width <= 640 && height <= 480)
      return 4;
    else
      return 2;
  }
  return 1;
}

    private static TX_SIZE calculate_tx_size(VP9_COMP* cpi, BLOCK_SIZE bsize, MACROBLOCKD* xd, uint var, uint sse, int64_t ac_thr, uint source_variance, int is_intra)
    {
  // TODO(marpan): Tune selection for intra-modes, screen content, etc.
  TX_SIZE tx_size;
  uint var_thresh = (is_intra != 0) ? (uint)ac_thr : 1;
  int limit_tx = 1;
  if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ &&
      (source_variance == 0 || var < var_thresh))
    limit_tx = 0;
  if (cpi->common.tx_mode == TX_MODE_SELECT) {
    if (sse > (var << 2))
      tx_size = (byte)(VPXMIN(max_txsize_lookup[bsize],
                       tx_mode_to_biggest_tx_size[cpi->common.tx_mode]));
    else
      tx_size = TX_8X8;
    if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ && (limit_tx != 0) &&
        ((cyclic_refresh_segment_id_boosted(xd->mi[0]->segment_id)) != 0))
      tx_size = TX_8X8;
    else if (tx_size > TX_16X16 && (limit_tx != 0))
      tx_size = TX_16X16;
    // For screen-content force 4X4 tx_size over 8X8, for large variance.
    if (cpi->oxcf.content == VP9E_CONTENT_SCREEN && tx_size == TX_8X8 &&
        bsize <= BLOCK_16X16 && ((var >> 5) > (uint)ac_thr))
      tx_size = TX_4X4;
  } else {
    tx_size = (byte)(VPXMIN(max_txsize_lookup[bsize],
                     tx_mode_to_biggest_tx_size[cpi->common.tx_mode]));
  }
  return tx_size;
}

    private static void compute_intra_yprediction(PREDICTION_MODE mode, BLOCK_SIZE bsize, MACROBLOCK* x, MACROBLOCKD* xd)
    {
  macroblockd_plane* pd = addr(ref xd->plane[0]);
  macroblock_plane* p = addr(ref x->plane[0]);
  uint8_t* src_buf_base = p->src.buf;
  uint8_t* dst_buf_base = pd->dst.buf;
  int src_stride = p->src.stride;
  int dst_stride = pd->dst.stride;
  // block and transform sizes, in number of 4x4 blocks log 2 ("*_b")
  // 4x4=0, 8x8=2, 16x16=4, 32x32=6, 64x64=8
  TX_SIZE tx_size = max_txsize_lookup[bsize];
  int num_4x4_w = num_4x4_blocks_wide_lookup[bsize];
  int num_4x4_h = num_4x4_blocks_high_lookup[bsize];
  int row; int col;
  // If mb_to_right_edge is < 0 we are in a situation in which
  // the current block size extends into the UMV and we won't
  // visit the sub blocks that are wholly within the UMV.
  int max_blocks_wide = num_4x4_w + (xd->mb_to_right_edge >= 0
                       ? 0
                       : xd->mb_to_right_edge >> (5 + pd->subsampling_x));
  int max_blocks_high = num_4x4_h + (xd->mb_to_bottom_edge >= 0
                       ? 0
                       : xd->mb_to_bottom_edge >> (5 + pd->subsampling_y));

  // Keep track of the row and column of the blocks we use so that we know
  // if we are in the unrestricted motion border.
  for (row = 0; row < max_blocks_high; row += (1 << tx_size)) {
    // Skip visiting the sub blocks that are wholly within the UMV.
    for (col = 0; col < max_blocks_wide; col += (1 << tx_size)) {
      p->src.buf = &src_buf_base[4 * (row * (int64_t)src_stride + col)];
      pd->dst.buf = &dst_buf_base[4 * (row * (int64_t)dst_stride + col)];
      vp9_predict_intra_block(xd, b_width_log2_lookup[bsize], tx_size, mode,
                              ((x->skip_encode) != 0) ? p->src.buf : pd->dst.buf,
                              ((x->skip_encode) != 0) ? src_stride : dst_stride,
                              pd->dst.buf, dst_stride, col, row, 0);
    }
  }
  p->src.buf = src_buf_base;
  pd->dst.buf = dst_buf_base;
}

    private static void model_rd_for_sb_y_large(VP9_COMP* cpi, BLOCK_SIZE bsize, MACROBLOCK* x, MACROBLOCKD* xd, int* out_rate_sum, int64_t* out_dist_sum, uint* var_y, uint* sse_y, int mi_row, int mi_col, int* early_term, int* flag_preduv_computed)
    {
  // Note our transform coeffs are 8 times an orthogonal transform.
  // Hence quantizer step is also 8 times. To get effective quantizer
  // we need to divide by 8 before sending to modeling function.
  uint sse;
  int rate = default;
  int64_t dist = default;
  macroblock_plane* p = addr(ref x->plane[0]);
  macroblockd_plane* pd = addr(ref xd->plane[0]);
  uint32_t dc_quant = (uint)(pd->dequant[0]);
  uint32_t ac_quant = (uint)(pd->dequant[1]);
  int64_t dc_thr = dc_quant * dc_quant >> 6;
  int64_t ac_thr = ac_quant * ac_quant >> 6;
  uint var;
  int sum;
  int skip_dc = 0;

  int bw = b_width_log2_lookup[bsize];
  int bh = b_height_log2_lookup[bsize];
  int num8x8 = 1 << (bw + bh - 2);
  uint* sse8x8 = stackalloc uint[64]; memset(sse8x8, 0, 64 * sizeof(uint));
  int* sum8x8 = stackalloc int[64]; memset(sum8x8, 0, 64 * sizeof(int));
  uint* var8x8 = stackalloc uint[64]; memset(var8x8, 0, 64 * sizeof(uint));
  TX_SIZE tx_size;
  int i; int k;
  uint32_t sum_sqr;
  // Calculate variance for whole partition, and also save 8x8 blocks' variance
  // to be used in following transform skipping test.
  block_variance(p->src.buf, p->src.stride, pd->dst.buf, pd->dst.stride,
                 4 << bw, 4 << bh, &sse, &sum, 8,
                 sse8x8, sum8x8, var8x8);
  sum_sqr = (uint32_t)((int64_t)sum * sum) >> (bw + bh + 4);
  var = sse > sum_sqr ? sse - sum_sqr : sum_sqr - sse;

  *var_y = var;
  *sse_y = sse;

  ac_thr *= ac_thr_factor(cpi->oxcf.speed, cpi->common.width,
                          cpi->common.height, abs(sum) >> (bw + bh));

  tx_size = calculate_tx_size(cpi, bsize, xd, var, sse, ac_thr,
                              x->source_variance, 0);
  // The code below for setting skip flag assumes tranform size of at least 8x8,
  // so force this lower limit on transform.
  if (tx_size < TX_8X8) tx_size = TX_8X8;
  xd->mi[0]->tx_size = tx_size;

  if (cpi->oxcf.content == VP9E_CONTENT_SCREEN && ((x->zero_temp_sad_source) != 0) &&
      x->source_variance == 0)
    dc_thr = dc_thr << 1;

  // Evaluate if the partition block is a skippable block in Y plane.
  {
    uint* sse16x16 = stackalloc uint[16]; memset(sse16x16, 0, 16 * sizeof(uint));
    int* sum16x16 = stackalloc int[16]; memset(sum16x16, 0, 16 * sizeof(int));
    uint* var16x16 = stackalloc uint[16]; memset(var16x16, 0, 16 * sizeof(uint));
    int num16x16 = num8x8 >> 2;

    uint* sse32x32 = stackalloc uint[4]; memset(sse32x32, 0, 4 * sizeof(uint));
    int* sum32x32 = stackalloc int[4]; memset(sum32x32, 0, 4 * sizeof(int));
    uint* var32x32 = stackalloc uint[4]; memset(var32x32, 0, 4 * sizeof(uint));
    int num32x32 = num8x8 >> 4;

    int ac_test = 1;
    int dc_test = 1;
    int num = (tx_size == TX_8X8)
                        ? num8x8
                        : ((tx_size == TX_16X16) ? num16x16 : num32x32);
    uint* sse_tx = (tx_size == TX_8X8) ? sse8x8
                            : ((tx_size == TX_16X16) ? sse16x16 : sse32x32);
    uint* var_tx = (tx_size == TX_8X8) ? var8x8
                            : ((tx_size == TX_16X16) ? var16x16 : var32x32);

    // Calculate variance if tx_size > TX_8X8
    if (tx_size >= TX_16X16)
      calculate_variance(bw, bh, TX_8X8, sse8x8, sum8x8, var16x16, sse16x16,
                         sum16x16);
    if (tx_size == TX_32X32)
      calculate_variance(bw, bh, TX_16X16, sse16x16, sum16x16, var32x32,
                         sse32x32, sum32x32);

    // Skipping test
    x->skip_txfm[0] = SKIP_TXFM_NONE;
    for (k = 0; k < num; k++)
      // Check if all ac coefficients can be quantized to zero.
      if (!(var_tx[k] < ac_thr || var == 0)) {
        ac_test = 0;
        break;
      }

    for (k = 0; k < num; k++)
      // Check if dc coefficient can be quantized to zero.
      if (!(sse_tx[k] - var_tx[k] < dc_thr)) {
        dc_test = 0;
        break;
      }

    if (ac_test != 0) {
      x->skip_txfm[0] = SKIP_TXFM_AC_ONLY;

      if (dc_test != 0) x->skip_txfm[0] = SKIP_TXFM_AC_DC;
    } else if (dc_test != 0) {
      skip_dc = 1;
    }
  }

  if (x->skip_txfm[0] == SKIP_TXFM_AC_DC) {
    int* skip_uv = stackalloc int[2]; memset(skip_uv, 0, 2 * sizeof(int));
    uint* var_uv = stackalloc uint[2];
    uint* sse_uv = stackalloc uint[2];

    *out_rate_sum = 0;
    *out_dist_sum = sse << 4;

    // Transform skipping test in UV planes.
    for (i = 1; i <= 2; i++) {
      macroblock_plane* p_uv = addr(ref x->plane[i]);
      macroblockd_plane* pd_uv = addr(ref xd->plane[i]);
      TX_SIZE uv_tx_size = get_uv_tx_size(xd->mi[0], pd_uv);
      BLOCK_SIZE unit_size = txsize_to_bsize[uv_tx_size];
      BLOCK_SIZE uv_bsize = get_plane_block_size(bsize, pd_uv);
      int uv_bw = b_width_log2_lookup[uv_bsize];
      int uv_bh = b_height_log2_lookup[uv_bsize];
      int sf = (uv_bw - b_width_log2_lookup[unit_size]) +
                     (uv_bh - b_height_log2_lookup[unit_size]);
      uint32_t uv_dc_thr = (uint)(pd_uv->dequant[0] * pd_uv->dequant[0] >> (6 - sf));
      uint32_t uv_ac_thr = (uint)(pd_uv->dequant[1] * pd_uv->dequant[1] >> (6 - sf));
      int j = i - 1;

      vp9_build_inter_predictors_sbp(xd, mi_row, mi_col, bsize, i);
      flag_preduv_computed[i - 1] = 1;
      var_uv[j] = cpi->fn_ptr[uv_bsize].vf(p_uv->src.buf, p_uv->src.stride,
                                           pd_uv->dst.buf, pd_uv->dst.stride,
                                           &sse_uv[j]);

      if ((var_uv[j] < uv_ac_thr || var_uv[j] == 0) &&
          (sse_uv[j] - var_uv[j] < uv_dc_thr || sse_uv[j] == var_uv[j]))
        skip_uv[j] = 1;
      else
        break;
    }

    // If the transform in YUV planes are skippable, the mode search checks
    // fewer inter modes and doesn't check intra modes.
    if ((skip_uv[0] & skip_uv[1]) != 0) {
      *early_term = 1;
    }
    return;
  }

  if (skip_dc == 0) {
    vp9_model_rd_from_var_lapndz(sse - var, num_pels_log2_lookup[bsize],
                                 dc_quant >> 3, &rate, &dist);
  }

  if (skip_dc == 0) {
    *out_rate_sum = rate >> 1;
    *out_dist_sum = dist << 3;
  } else {
    *out_rate_sum = 0;
    *out_dist_sum = (sse - var) << 4;
  }

  vp9_model_rd_from_var_lapndz(var, num_pels_log2_lookup[bsize], ac_quant >> 3,
                               &rate, &dist);

  *out_rate_sum += rate;
  *out_dist_sum += dist << 4;
}

    private static void model_rd_for_sb_y(VP9_COMP* cpi, BLOCK_SIZE bsize, MACROBLOCK* x, MACROBLOCKD* xd, int* out_rate_sum, int64_t* out_dist_sum, uint* var_y, uint* sse_y, int is_intra)
    {
  // Note our transform coeffs are 8 times an orthogonal transform.
  // Hence quantizer step is also 8 times. To get effective quantizer
  // we need to divide by 8 before sending to modeling function.
  uint sse;
  int rate = default;
  int64_t dist = default;
  macroblock_plane* p = addr(ref x->plane[0]);
  macroblockd_plane* pd = addr(ref xd->plane[0]);
  int64_t dc_thr = p->quant_thred[0] >> 6;
  int64_t ac_thr = p->quant_thred[1] >> 6;
  uint32_t dc_quant = (uint)(pd->dequant[0]);
  uint32_t ac_quant = (uint)(pd->dequant[1]);
  uint var = cpi->fn_ptr[bsize].vf(p->src.buf, p->src.stride,
                                           pd->dst.buf, pd->dst.stride, &sse);
  int skip_dc = 0;

  *var_y = var;
  *sse_y = sse;

  xd->mi[0]->tx_size = calculate_tx_size(cpi, bsize, xd, var, sse, ac_thr,
                                         x->source_variance, is_intra);

  // Evaluate if the partition block is a skippable block in Y plane.
  {
    BLOCK_SIZE unit_size = txsize_to_bsize[xd->mi[0]->tx_size];
    uint num_blk_log2 = (uint)((b_width_log2_lookup[bsize] - b_width_log2_lookup[unit_size]) +
        (b_height_log2_lookup[bsize] - b_height_log2_lookup[unit_size]));
    uint sse_tx = sse >> (int)num_blk_log2;
    uint var_tx = var >> (int)num_blk_log2;

    x->skip_txfm[0] = SKIP_TXFM_NONE;
    // Check if all ac coefficients can be quantized to zero.
    if (var_tx < ac_thr || var == 0) {
      x->skip_txfm[0] = SKIP_TXFM_AC_ONLY;
      // Check if dc coefficient can be quantized to zero.
      if (sse_tx - var_tx < dc_thr || sse == var)
        x->skip_txfm[0] = SKIP_TXFM_AC_DC;
    } else {
      if (sse_tx - var_tx < dc_thr || sse == var) skip_dc = 1;
    }
  }

  if (x->skip_txfm[0] == SKIP_TXFM_AC_DC) {
    *out_rate_sum = 0;
    *out_dist_sum = sse << 4;
    return;
  }

  if (skip_dc == 0) {
    vp9_model_rd_from_var_lapndz(sse - var, num_pels_log2_lookup[bsize],
                                 dc_quant >> 3, &rate, &dist);
  }

  if (skip_dc == 0) {
    *out_rate_sum = rate >> 1;
    *out_dist_sum = dist << 3;
  } else {
    *out_rate_sum = 0;
    *out_dist_sum = (sse - var) << 4;
  }

  vp9_model_rd_from_var_lapndz(var, num_pels_log2_lookup[bsize], ac_quant >> 3,
                               &rate, &dist);

  *out_rate_sum += rate;
  *out_dist_sum += dist << 4;
}

    private static void block_yrd(VP9_COMP* cpi, MACROBLOCK* x, RD_COST* this_rdc, int* skippable, int64_t* sse, BLOCK_SIZE bsize, TX_SIZE tx_size, int rd_computed, int is_intra)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  macroblockd_plane* pd = addr(ref xd->plane[0]);
  macroblock_plane* p = addr(ref x->plane[0]);
  int num_4x4_w = num_4x4_blocks_wide_lookup[bsize];
  int num_4x4_h = num_4x4_blocks_high_lookup[bsize];
  int step = 1 << (tx_size << 1);
  int block_step = (1 << tx_size);
  int block = 0; int r; int c;
  int max_blocks_wide = num_4x4_w + (xd->mb_to_right_edge >= 0 ? 0 : xd->mb_to_right_edge >> 5);
  int max_blocks_high = num_4x4_h + (xd->mb_to_bottom_edge >= 0 ? 0 : xd->mb_to_bottom_edge >> 5);
  int eob_cost = 0;
  int bw = 4 * num_4x4_w;
  int bh = 4 * num_4x4_h;

  if (((cpi->sf.use_simple_block_yrd) != 0) && cpi->common.frame_type != KEY_FRAME &&
      (bsize < BLOCK_32X32 ||
       (((cpi->use_svc) != 0) &&
        (bsize < BLOCK_32X32 || cpi->svc.temporal_layer_id > 0)))) {
    uint var_y; uint sse_y;
    _ = tx_size;
    if (rd_computed == 0)
      model_rd_for_sb_y(cpi, bsize, x, xd, &this_rdc->rate, &this_rdc->dist,
                        &var_y, &sse_y, is_intra);
    *sse = INT_MAX;
    *skippable = 0;
    return;
  }

  _ = cpi;

  // The max tx_size passed in is TX_16X16.
  Debug.Assert(tx_size != TX_32X32);
  vpx_subtract_block_simd(bh, bw, p->src_diff, bw, p->src.buf, p->src.stride,
                     pd->dst.buf, pd->dst.stride);
  *skippable = 1;
  // Keep track of the row and column of the blocks we use so that we know
  // if we are in the unrestricted motion border.
  for (r = 0; r < max_blocks_high; r += block_step) {
    for (c = 0; c < num_4x4_w; c += block_step) {
      if (c < max_blocks_wide) {
        ScanOrder* scan_order = &vp9_default_scan_orders[tx_size];
        tran_low_t* coeff = ((p->coeff) + ( block)*16);
        tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
        tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
        uint16_t* eob = &p->eobs[block];
        int diff_stride = bw;
        int16_t* src_diff;
        src_diff = &p->src_diff[(r * diff_stride + c) << 2];

        // skip block condition should be handled before this is called.
        Debug.Assert((x->skip_block) == 0);

        switch (tx_size) {
          case TX_16X16:
            vpx_hadamard_16x16_simd(src_diff, diff_stride, coeff);
            vp9_quantize_fp_simd(coeff, 256, p, qcoeff, dqcoeff, pd->dequant, eob,
                            scan_order);
            break;
          case TX_8X8:
            vpx_hadamard_8x8_simd(src_diff, diff_stride, coeff);
            vp9_quantize_fp_simd(coeff, 64, p, qcoeff, dqcoeff, pd->dequant, eob,
                            scan_order);
            break;
          default:
            Debug.Assert(tx_size == TX_4X4);
            x->fwd_txfm4x4(src_diff, coeff, diff_stride);
            vp9_quantize_fp_simd(coeff, 16, p, qcoeff, dqcoeff, pd->dequant, eob,
                            scan_order);
            break;
        }
        *skippable &= ((*eob == 0) ? 1 : 0);
        eob_cost += 1;
      }
      block += step;
    }
  }

  this_rdc->rate = 0;
  if (*sse < INT64_MAX) {
    *sse = (*sse << 6) >> 2;
    if ((*skippable) != 0) {
      this_rdc->dist = *sse;
      return;
    }
  }

  block = 0;
  this_rdc->dist = 0;
  for (r = 0; r < max_blocks_high; r += block_step) {
    for (c = 0; c < num_4x4_w; c += block_step) {
      if (c < max_blocks_wide) {
        tran_low_t* coeff = ((p->coeff) + ( block)*16);
        tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
        tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
        uint16_t* eob = &p->eobs[block];

        if (*eob == 1)
          this_rdc->rate += (int)abs(qcoeff[0]);
        else if (*eob > 1)
          this_rdc->rate += vpx_satd_simd(qcoeff, step << 4);

        this_rdc->dist += vp9_block_error_fp_simd(coeff, dqcoeff, step << 4) >> 2;
      }
      block += step;
    }
  }

  // If skippable is set, rate gets clobbered later.
  this_rdc->rate <<= (2 + VP9_PROB_COST_SHIFT);
  this_rdc->rate += (eob_cost << VP9_PROB_COST_SHIFT);
}

    private static void model_rd_for_sb_uv(VP9_COMP* cpi, BLOCK_SIZE plane_bsize, MACROBLOCK* x, MACROBLOCKD* xd, RD_COST* this_rdc, uint* var_y, uint* sse_y, int start_plane, int stop_plane)
    {
  // Note our transform coeffs are 8 times an orthogonal transform.
  // Hence quantizer step is also 8 times. To get effective quantizer
  // we need to divide by 8 before sending to modeling function.
  uint sse;
  int rate;
  int64_t dist;
  int i;
  uint32_t tot_var = *var_y;
  uint32_t tot_sse = *sse_y;

  this_rdc->rate = 0;
  this_rdc->dist = 0;

  for (i = start_plane; i <= stop_plane; ++i) {
    macroblock_plane* p = addr(ref x->plane[i]);
    macroblockd_plane* pd = addr(ref xd->plane[i]);
    uint32_t dc_quant = (uint)(pd->dequant[0]);
    uint32_t ac_quant = (uint)(pd->dequant[1]);
    BLOCK_SIZE bs = plane_bsize;
    uint var;
    if ((x->color_sensitivity[i - 1]) == 0) continue;

    var = cpi->fn_ptr[bs].vf(p->src.buf, p->src.stride, pd->dst.buf,
                             pd->dst.stride, &sse);
    Debug.Assert(sse >= var);
    tot_var += var;
    tot_sse += sse;

    vp9_model_rd_from_var_lapndz(sse - var, num_pels_log2_lookup[bs],
                                 dc_quant >> 3, &rate, &dist);

    this_rdc->rate += rate >> 1;
    this_rdc->dist += dist << 3;

    vp9_model_rd_from_var_lapndz(var, num_pels_log2_lookup[bs], ac_quant >> 3,
                                 &rate, &dist);

    this_rdc->rate += rate;
    this_rdc->dist += dist << 4;
  }

  *var_y = tot_var;
  *sse_y = tot_sse;
}

    private static int get_pred_buffer(PRED_BUFFER* p, int len)
    {
  int i;

  for (i = 0; i < len; i++) {
    if ((p[i].in_use) == 0) {
      p[i].in_use = 1;
      return i;
    }
  }
  return -1;
}

    private static void free_pred_buffer(PRED_BUFFER* p)
    {
  if (p != null) p->in_use = 0;
}

    private static void encode_breakout_test(VP9_COMP* cpi, MACROBLOCK* x, BLOCK_SIZE bsize, int mi_row, int mi_col, MV_REFERENCE_FRAME ref_frame, PREDICTION_MODE this_mode, uint var_y, uint sse_y, A3<buf_2d>* yv12_mb, int* rate, int64_t* dist, int* flag_preduv_computed)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  BLOCK_SIZE uv_size = get_plane_block_size(bsize, addr(ref xd->plane[1]));
  uint var = var_y; uint sse = sse_y;
  // Skipping threshold for ac.
  uint thresh_ac;
  // Skipping threshold for dc.
  uint thresh_dc;
  int motion_low = 1;

  if (((cpi->use_svc) != 0) && ref_frame == GOLDEN_FRAME) return;
  if (mi->mv[0].as_mv.row > 64 || mi->mv[0].as_mv.row < -64 ||
      mi->mv[0].as_mv.col > 64 || mi->mv[0].as_mv.col < -64)
    motion_low = 0;
  if (x->encode_breakout > 0 && motion_low == 1) {
    // Set a maximum for threshold to avoid big PSNR loss in low bit rate
    // case. Use extreme low threshold for static frames to limit
    // skipping.
    uint max_thresh = 36000;
    // The encode_breakout input
    uint min_thresh = VPXMIN(((uint)x->encode_breakout << 4), max_thresh);

    // Calculate threshold according to dequant value.
    thresh_ac = (uint)((xd->plane[0].dequant[1] * xd->plane[0].dequant[1]) >> 3);
    thresh_ac = (uint)(clamp((int)thresh_ac, (int)min_thresh, (int)max_thresh));

    // Adjust ac threshold according to partition size.
    thresh_ac >>=
        8 - (b_width_log2_lookup[bsize] + b_height_log2_lookup[bsize]);

    thresh_dc = ((uint)(xd->plane[0].dequant[0] * xd->plane[0].dequant[0] >> 6));
  } else {
    thresh_ac = 0;
    thresh_dc = 0;
  }

  // Y skipping condition checking for ac and dc.
  if (var <= thresh_ac && (sse - var) <= thresh_dc) {
    uint sse_u; uint sse_v;
    uint var_u; uint var_v;
    uint thresh_ac_uv = thresh_ac;
    uint thresh_dc_uv = thresh_dc;
    if ((x->sb_is_skin) != 0) {
      thresh_ac_uv = 0;
      thresh_dc_uv = 0;
    }

    if ((flag_preduv_computed[0] == 0) || (flag_preduv_computed[1] == 0)) {
      xd->plane[1].pre[0] = yv12_mb[ref_frame][1];
      xd->plane[2].pre[0] = yv12_mb[ref_frame][2];
      vp9_build_inter_predictors_sbuv(xd, mi_row, mi_col, bsize);
    }

    var_u = cpi->fn_ptr[uv_size].vf(x->plane[1].src.buf, x->plane[1].src.stride,
                                    xd->plane[1].dst.buf,
                                    xd->plane[1].dst.stride, &sse_u);

    // U skipping condition checking
    if (((var_u << 2) <= thresh_ac_uv) && (sse_u - var_u <= thresh_dc_uv)) {
      var_v = cpi->fn_ptr[uv_size].vf(
          x->plane[2].src.buf, x->plane[2].src.stride, xd->plane[2].dst.buf,
          xd->plane[2].dst.stride, &sse_v);

      // V skipping condition checking
      if (((var_v << 2) <= thresh_ac_uv) && (sse_v - var_v <= thresh_dc_uv)) {
        x->skip = 1;

        // The cost of skip bit needs to be added.
        *rate = (int)(cpi->inter_mode_cost[x->mbmi_ext->mode_context[ref_frame]]
                                    [((this_mode)-NEARESTMV)]);

        // More on this part of rate
        // rate += vp9_cost_bit(vp9_get_skip_prob(cm, xd), 1);

        // Scaling factor for SSE from spatial domain to frequency
        // domain is 16. Adjust distortion accordingly.
        // TODO(yunqingwang): In this function, only y-plane dist is
        // calculated.
        *dist = (sse << 4);  // + ((sse_u + sse_v) << 4);

        // *disable_skip = 1;
      }
    }
  }
}


    private static void estimate_block_intra(int plane, int block, int row, int col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size, void* arg)
    {
  estimate_block_intra_args* args = (estimate_block_intra_args*)arg;
  VP9_COMP* cpi = args->cpi;
  MACROBLOCK* x = args->x;
  MACROBLOCKD* xd = &x->e_mbd;
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  BLOCK_SIZE bsize_tx = txsize_to_bsize[tx_size];
  uint8_t* src_buf_base = p->src.buf;
  uint8_t* dst_buf_base = pd->dst.buf;
  int src_stride = p->src.stride;
  int dst_stride = pd->dst.stride;
  RD_COST this_rdc;

  _ = block;

  p->src.buf = &src_buf_base[4 * (row * (int64_t)src_stride + col)];
  pd->dst.buf = &dst_buf_base[4 * (row * (int64_t)dst_stride + col)];
  // Use source buffer as an approximation for the fully reconstructed buffer.
  vp9_predict_intra_block(xd, b_width_log2_lookup[plane_bsize], tx_size,
                          args->mode, ((x->skip_encode) != 0) ? p->src.buf : pd->dst.buf,
                          ((x->skip_encode) != 0) ? src_stride : dst_stride, pd->dst.buf,
                          dst_stride, col, row, plane);

  if (plane == 0) {
    int64_t this_sse = INT64_MAX;
    block_yrd(cpi, x, &this_rdc, &args->skippable, &this_sse, bsize_tx,
              (byte)(VPXMIN(tx_size, TX_16X16)), 0, 1);
  } else {
    uint var = 0;
    uint sse = 0;
    model_rd_for_sb_uv(cpi, bsize_tx, x, xd, &this_rdc, &var, &sse, plane,
                       plane);
  }

  p->src.buf = src_buf_base;
  pd->dst.buf = dst_buf_base;
  args->rdc->rate += this_rdc.rate;
  args->rdc->dist += this_rdc.dist;
}

    private static readonly A4<THR_MODES>* mode_idx = Tab.Make<A4<THR_MODES>, int>(
        THR_DC, THR_V_PRED, THR_H_PRED, THR_TM, THR_NEARESTMV, THR_NEARMV, THR_ZEROMV, THR_NEWMV, THR_NEARESTG, THR_NEARG, THR_ZEROG, THR_NEWG, THR_NEARESTA, THR_NEARA, THR_ZEROA, THR_NEWA);

    private static readonly PREDICTION_MODE* intra_mode_list = Tab.U8(
        DC_PRED, V_PRED, H_PRED, TM_PRED);

    private static int mode_offset(PREDICTION_MODE mode)
    {
  if (mode >= NEARESTMV) {
    return ((mode)-NEARESTMV);
  } else {
    switch (mode) {
      case DC_PRED: return 0;
      case V_PRED: return 1;
      case H_PRED: return 2;
      case TM_PRED: return 3;
      default: return -1;
    }
  }
}

    private static int rd_less_than_thresh_row_mt(int64_t best_rd, int thresh, int* thresh_fact)
    {
  int is_rd_less_than_thresh;
  is_rd_less_than_thresh =
      ((best_rd < ((int64_t)thresh * (*thresh_fact) >> 5) || thresh == INT_MAX) ? 1 : 0);
  return is_rd_less_than_thresh;
}

    private static void update_thresh_freq_fact_row_mt(VP9_COMP* cpi, TileDataEnc* tile_data, uint source_variance, int thresh_freq_fact_idx, MV_REFERENCE_FRAME ref_frame, THR_MODES best_mode_idx, PREDICTION_MODE mode)
    {
  THR_MODES thr_mode_idx = mode_idx[ref_frame][mode_offset(mode)];
  int freq_fact_idx = thresh_freq_fact_idx + thr_mode_idx;
  int* freq_fact = &tile_data->row_base_thresh_freq_fact[freq_fact_idx];
  if (thr_mode_idx == best_mode_idx)
    *freq_fact -= (*freq_fact >> 4);
  else if (((cpi->sf.limit_newmv_early_exit) != 0) && mode == NEWMV &&
           ref_frame == LAST_FRAME && source_variance < 5) {
    *freq_fact = VPXMIN(*freq_fact + RD_THRESH_INC, 32);
  } else {
    *freq_fact = VPXMIN(*freq_fact + RD_THRESH_INC,
                        cpi->sf.adaptive_rd_thresh * RD_THRESH_MAX_FACT);
  }
}

    private static void update_thresh_freq_fact(VP9_COMP* cpi, TileDataEnc* tile_data, uint source_variance, BLOCK_SIZE bsize, MV_REFERENCE_FRAME ref_frame, THR_MODES best_mode_idx, PREDICTION_MODE mode)
    {
  THR_MODES thr_mode_idx = mode_idx[ref_frame][mode_offset(mode)];
  int* freq_fact = addr(ref tile_data->thresh_freq_fact[bsize][thr_mode_idx]);
  if (thr_mode_idx == best_mode_idx)
    *freq_fact -= (*freq_fact >> 4);
  else if (((cpi->sf.limit_newmv_early_exit) != 0) && mode == NEWMV &&
           ref_frame == LAST_FRAME && source_variance < 5) {
    *freq_fact = VPXMIN(*freq_fact + RD_THRESH_INC, 32);
  } else {
    *freq_fact = VPXMIN(*freq_fact + RD_THRESH_INC,
                        cpi->sf.adaptive_rd_thresh * RD_THRESH_MAX_FACT);
  }
}

    internal static void vp9_pick_intra_mode(VP9_COMP* cpi, MACROBLOCK* x, RD_COST* rd_cost, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  RD_COST this_rdc; RD_COST best_rdc;
  PREDICTION_MODE this_mode;
  estimate_block_intra_args args = new estimate_block_intra_args { cpi = cpi, x = x, mode = DC_PRED, skippable = 1, rdc = null };
  TX_SIZE intra_tx_size = (byte)(VPXMIN(max_txsize_lookup[bsize],
             tx_mode_to_biggest_tx_size[cpi->common.tx_mode]));
  MODE_INFO* mic = xd->mi[0];
  int* bmode_costs;
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  PREDICTION_MODE A = vp9_above_block_mode(mic, above_mi, 0);
  PREDICTION_MODE L = vp9_left_block_mode(mic, left_mi, 0);
  bmode_costs = (int*)addr(ref cpi->y_mode_costs[A][L]);

  _ = ctx;
  vp9_rd_cost_reset(&best_rdc);
  vp9_rd_cost_reset(&this_rdc);

  mi->ref_frame[0] = INTRA_FRAME;
  // Initialize interp_filter here so we do not have to check for inter block
  // modes in get_pred_context_switchable_interp()
  mi->interp_filter = SWITCHABLE_FILTERS;

  mi->mv[0].as_int = INVALID_MV;
  mi->uv_mode = DC_PRED;
  memset(x->skip_txfm, 0, (12 * sizeof(uint8_t)));

  // Change the limit of this loop to add other intra prediction
  // mode tests.
  for (this_mode = DC_PRED; this_mode <= H_PRED; ++this_mode) {
    this_rdc.dist = this_rdc.rate = 0;
    args.mode = this_mode;
    args.skippable = 1;
    args.rdc = &this_rdc;
    mi->tx_size = intra_tx_size;
    vp9_foreach_transformed_block_in_plane(xd, bsize, 0, &estimate_block_intra,
                                           &args);
    if (args.skippable != 0) {
      x->skip_txfm[0] = SKIP_TXFM_AC_DC;
      this_rdc.rate = (vp9_prob_cost[(( 1) != 0) ? 256 - (vp9_get_skip_prob(&cpi->common, xd)) : (vp9_get_skip_prob(&cpi->common, xd))]);
    } else {
      x->skip_txfm[0] = SKIP_TXFM_NONE;
      this_rdc.rate += (vp9_prob_cost[(( 0) != 0) ? 256 - (vp9_get_skip_prob(&cpi->common, xd)) : (vp9_get_skip_prob(&cpi->common, xd))]);
    }
    this_rdc.rate += bmode_costs[this_mode];
    this_rdc.rdcost = ROUND_POWER_OF_TWO(((int64_t)( this_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_rdc.dist) << ( x->rddiv));

    if (this_rdc.rdcost < best_rdc.rdcost) {
      best_rdc = this_rdc;
      mi->mode = this_mode;
    }
  }

  *rd_cost = best_rdc;
}

    private static void init_ref_frame_cost(VP9_COMMON* cm, MACROBLOCKD* xd, int* ref_frame_cost)
    {
  vpx_prob intra_inter_p = vp9_get_intra_inter_prob(cm, xd);
  vpx_prob ref_single_p1 = vp9_get_pred_prob_single_ref_p1(cm, xd);
  vpx_prob ref_single_p2 = vp9_get_pred_prob_single_ref_p2(cm, xd);

  ref_frame_cost[INTRA_FRAME] = (vp9_prob_cost[(( 0) != 0) ? 256 - (intra_inter_p) : (intra_inter_p)]);
  ref_frame_cost[LAST_FRAME] = ref_frame_cost[GOLDEN_FRAME] =
      ref_frame_cost[ALTREF_FRAME] = (vp9_prob_cost[(( 1) != 0) ? 256 - (intra_inter_p) : (intra_inter_p)]);

  ref_frame_cost[LAST_FRAME] += (vp9_prob_cost[(( 0) != 0) ? 256 - (ref_single_p1) : (ref_single_p1)]);
  ref_frame_cost[GOLDEN_FRAME] += (vp9_prob_cost[(( 1) != 0) ? 256 - (ref_single_p1) : (ref_single_p1)]);
  ref_frame_cost[ALTREF_FRAME] += (vp9_prob_cost[(( 1) != 0) ? 256 - (ref_single_p1) : (ref_single_p1)]);
  ref_frame_cost[GOLDEN_FRAME] += (vp9_prob_cost[(( 0) != 0) ? 256 - (ref_single_p2) : (ref_single_p2)]);
  ref_frame_cost[ALTREF_FRAME] += (vp9_prob_cost[(( 1) != 0) ? 256 - (ref_single_p2) : (ref_single_p2)]);
}


    private const int RT_INTER_MODES = 12;
    private static readonly REF_MODE* ref_mode_set = ref_mode_set__init();

    private static REF_MODE* ref_mode_set__init()
    {
        REF_MODE* p = Tab.Zeroed<REF_MODE>(12);
        p[0].ref_frame = unchecked((sbyte)(LAST_FRAME));
        p[0].pred_mode = unchecked((byte)(ZEROMV));
        p[1].ref_frame = unchecked((sbyte)(LAST_FRAME));
        p[1].pred_mode = unchecked((byte)(NEARESTMV));
        p[2].ref_frame = unchecked((sbyte)(GOLDEN_FRAME));
        p[2].pred_mode = unchecked((byte)(ZEROMV));
        p[3].ref_frame = unchecked((sbyte)(LAST_FRAME));
        p[3].pred_mode = unchecked((byte)(NEARMV));
        p[4].ref_frame = unchecked((sbyte)(LAST_FRAME));
        p[4].pred_mode = unchecked((byte)(NEWMV));
        p[5].ref_frame = unchecked((sbyte)(GOLDEN_FRAME));
        p[5].pred_mode = unchecked((byte)(NEARESTMV));
        p[6].ref_frame = unchecked((sbyte)(GOLDEN_FRAME));
        p[6].pred_mode = unchecked((byte)(NEARMV));
        p[7].ref_frame = unchecked((sbyte)(GOLDEN_FRAME));
        p[7].pred_mode = unchecked((byte)(NEWMV));
        p[8].ref_frame = unchecked((sbyte)(ALTREF_FRAME));
        p[8].pred_mode = unchecked((byte)(ZEROMV));
        p[9].ref_frame = unchecked((sbyte)(ALTREF_FRAME));
        p[9].pred_mode = unchecked((byte)(NEARESTMV));
        p[10].ref_frame = unchecked((sbyte)(ALTREF_FRAME));
        p[10].pred_mode = unchecked((byte)(NEARMV));
        p[11].ref_frame = unchecked((sbyte)(ALTREF_FRAME));
        p[11].pred_mode = unchecked((byte)(NEWMV));
        return p;
    }

    private const int RT_INTER_MODES_SVC = 8;
    private static readonly REF_MODE* ref_mode_set_svc = ref_mode_set_svc__init();

    private static REF_MODE* ref_mode_set_svc__init()
    {
        REF_MODE* p = Tab.Zeroed<REF_MODE>(8);
        p[0].ref_frame = unchecked((sbyte)(LAST_FRAME));
        p[0].pred_mode = unchecked((byte)(ZEROMV));
        p[1].ref_frame = unchecked((sbyte)(LAST_FRAME));
        p[1].pred_mode = unchecked((byte)(NEARESTMV));
        p[2].ref_frame = unchecked((sbyte)(LAST_FRAME));
        p[2].pred_mode = unchecked((byte)(NEARMV));
        p[3].ref_frame = unchecked((sbyte)(GOLDEN_FRAME));
        p[3].pred_mode = unchecked((byte)(ZEROMV));
        p[4].ref_frame = unchecked((sbyte)(GOLDEN_FRAME));
        p[4].pred_mode = unchecked((byte)(NEARESTMV));
        p[5].ref_frame = unchecked((sbyte)(GOLDEN_FRAME));
        p[5].pred_mode = unchecked((byte)(NEARMV));
        p[6].ref_frame = unchecked((sbyte)(LAST_FRAME));
        p[6].pred_mode = unchecked((byte)(NEWMV));
        p[7].ref_frame = unchecked((sbyte)(GOLDEN_FRAME));
        p[7].pred_mode = unchecked((byte)(NEWMV));
        return p;
    }

    private static void find_predictors(VP9_COMP* cpi, MACROBLOCK* x, MV_REFERENCE_FRAME ref_frame, A4<int_mv>* frame_mv, int* const_motion, int* ref_frame_skip_mask, TileDataEnc* tile_data, int mi_row, int mi_col, A3<buf_2d>* yv12_mb, BLOCK_SIZE bsize, int force_skip_low_temp_var, int comp_pred_allowed)
    {
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCKD* xd = &x->e_mbd;
  YV12_BUFFER_CONFIG* yv12 = get_ref_frame_buffer(cpi, ref_frame);
  TileInfo* tile_info = &tile_data->tile_info;
  // TODO(jingning) placeholder for inter-frame non-RD mode decision.
  x->pred_mv_sad[ref_frame] = INT_MAX;
  x->mv_best_ref_index[ref_frame] = 0;
  frame_mv[NEWMV][ref_frame].as_int = INVALID_MV;
  frame_mv[ZEROMV][ref_frame].as_int = 0;
  // this needs various further optimizations. to be continued..
  if (((cpi->ref_frame_flags & ref_frame_to_flag(ref_frame)) != 0) && (yv12 != null)) {
    int_mv* candidates = (int_mv*)addr(ref x->mbmi_ext->ref_mvs[ref_frame]);
    scale_factors* sf = addr(ref cm->frame_refs[ref_frame - 1].sf);
    vp9_setup_pred_block(xd, (buf_2d*)&yv12_mb[ref_frame], yv12, mi_row, mi_col, sf, sf);
    if (((cm->use_prev_frame_mvs) != 0) || (comp_pred_allowed != 0)) {
      vp9_find_mv_refs(cm, xd, xd->mi[0], ref_frame, candidates, mi_row, mi_col,
                       x->mbmi_ext->mode_context);
    } else {
      const_motion[ref_frame] =
          mv_refs_rt(cpi, cm, x, xd, tile_info, xd->mi[0], ref_frame,
                     candidates, addr(ref frame_mv[NEWMV][ref_frame]), mi_row, mi_col,
                     (int)((((cpi->svc.use_base_mv) != 0) && ((cpi->svc.spatial_layer_id) != 0)) ? 1 : 0));
    }
    vp9_find_best_ref_mvs(xd, cm->allow_high_precision_mv, candidates,
                          addr(ref frame_mv[NEARESTMV][ref_frame]),
                          addr(ref frame_mv[NEARMV][ref_frame]));
    // Early exit for golden frame if force_skip_low_temp_var is set.
    if (((vp9_is_scaled(sf)) == 0) && bsize >= BLOCK_8X8 &&
        !((force_skip_low_temp_var != 0) && ref_frame == GOLDEN_FRAME)) {
      vp9_mv_pred(cpi, x, yv12_mb[ref_frame][0].buf, yv12->y_stride, ref_frame,
                  bsize);
    }
  } else {
    *ref_frame_skip_mask |= (1 << ref_frame);
  }
}

    private static void vp9_NEWMV_diff_bias(NOISE_ESTIMATE* ne, MACROBLOCKD* xd, PREDICTION_MODE this_mode, RD_COST* this_rdc, BLOCK_SIZE bsize, int mv_row, int mv_col, int is_last_frame, int lowvar_highsumdiff, int is_skin)
    {
  // Bias against MVs associated with NEWMV mode that are very different from
  // top/left neighbors.
  if (this_mode == NEWMV) {
    int al_mv_average_row;
    int al_mv_average_col;
    int left_row = default; int left_col = default;
    int row_diff; int col_diff;
    int above_mv_valid = 0;
    int left_mv_valid = 0;
    int above_row = 0;
    int above_col = 0;

    if ((xd->above_mi) != null) {
      above_mv_valid = ((xd->above_mi->mv[0].as_int != INVALID_MV) ? 1 : 0);
      above_row = xd->above_mi->mv[0].as_mv.row;
      above_col = xd->above_mi->mv[0].as_mv.col;
    }
    if ((xd->left_mi) != null) {
      left_mv_valid = ((xd->left_mi->mv[0].as_int != INVALID_MV) ? 1 : 0);
      left_row = xd->left_mi->mv[0].as_mv.row;
      left_col = xd->left_mi->mv[0].as_mv.col;
    }
    if ((above_mv_valid != 0) && (left_mv_valid != 0)) {
      al_mv_average_row = (above_row + left_row + 1) >> 1;
      al_mv_average_col = (above_col + left_col + 1) >> 1;
    } else if (above_mv_valid != 0) {
      al_mv_average_row = above_row;
      al_mv_average_col = above_col;
    } else if (left_mv_valid != 0) {
      al_mv_average_row = left_row;
      al_mv_average_col = left_col;
    } else {
      al_mv_average_row = al_mv_average_col = 0;
    }
    row_diff = (al_mv_average_row - mv_row);
    col_diff = (al_mv_average_col - mv_col);
    if (row_diff > 48 || row_diff < -48 || col_diff > 48 || col_diff < -48) {
      if (bsize > BLOCK_32X32)
        this_rdc->rdcost = this_rdc->rdcost << 1;
      else
        this_rdc->rdcost = 3 * this_rdc->rdcost >> 1;
    }
  }
  // If noise estimation is enabled, and estimated level is above threshold,
  // add a bias to LAST reference with small motion, for large blocks.
  if (((ne->enabled) != 0) && ne->level >= kMedium && bsize >= BLOCK_32X32 &&
      (is_last_frame != 0) && mv_row < 8 && mv_row > -8 && mv_col < 8 && mv_col > -8)
    this_rdc->rdcost = 7 * (this_rdc->rdcost >> 3);
  else if ((lowvar_highsumdiff != 0) && (is_skin == 0) && bsize >= BLOCK_16X16 &&
           (is_last_frame != 0) && mv_row < 16 && mv_row > -16 && mv_col < 16 &&
           mv_col > -16)
    this_rdc->rdcost = 7 * (this_rdc->rdcost >> 3);
}

    private static int get_force_skip_low_temp_var(uint8_t* variance_low, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  int i = (mi_row & 0x7) >> 1;
  int j = (mi_col & 0x7) >> 1;
  int force_skip_low_temp_var = 0;
  // Set force_skip_low_temp_var based on the block size and block offset.
  if (bsize == BLOCK_64X64) {
    force_skip_low_temp_var = variance_low[0];
  } else if (bsize == BLOCK_64X32) {
    if (((mi_col & 0x7) == 0) && ((mi_row & 0x7) == 0)) {
      force_skip_low_temp_var = variance_low[1];
    } else if (((mi_col & 0x7) == 0) && ((mi_row & 0x7) != 0)) {
      force_skip_low_temp_var = variance_low[2];
    }
  } else if (bsize == BLOCK_32X64) {
    if (((mi_col & 0x7) == 0) && ((mi_row & 0x7) == 0)) {
      force_skip_low_temp_var = variance_low[3];
    } else if (((mi_col & 0x7) != 0) && ((mi_row & 0x7) == 0)) {
      force_skip_low_temp_var = variance_low[4];
    }
  } else if (bsize == BLOCK_32X32) {
    if (((mi_col & 0x7) == 0) && ((mi_row & 0x7) == 0)) {
      force_skip_low_temp_var = variance_low[5];
    } else if (((mi_col & 0x7) != 0) && ((mi_row & 0x7) == 0)) {
      force_skip_low_temp_var = variance_low[6];
    } else if (((mi_col & 0x7) == 0) && ((mi_row & 0x7) != 0)) {
      force_skip_low_temp_var = variance_low[7];
    } else if (((mi_col & 0x7) != 0) && ((mi_row & 0x7) != 0)) {
      force_skip_low_temp_var = variance_low[8];
    }
  } else if (bsize == BLOCK_16X16) {
    force_skip_low_temp_var = variance_low[pos_shift_16x16[i][j]];
  } else if (bsize == BLOCK_32X16) {
    // The col shift index for the second 16x16 block.
    int j2 = ((mi_col + 2) & 0x7) >> 1;
    // Only if each 16x16 block inside has low temporal variance.
    force_skip_low_temp_var = ((((variance_low[pos_shift_16x16[i][j]]) != 0) &&
                              ((variance_low[pos_shift_16x16[i][j2]]) != 0)) ? 1 : 0);
  } else if (bsize == BLOCK_16X32) {
    // The row shift index for the second 16x16 block.
    int i2 = ((mi_row + 2) & 0x7) >> 1;
    force_skip_low_temp_var = ((((variance_low[pos_shift_16x16[i][j]]) != 0) &&
                              ((variance_low[pos_shift_16x16[i2][j]]) != 0)) ? 1 : 0);
  }
  return force_skip_low_temp_var;
}

    private static void search_filter_ref(VP9_COMP* cpi, MACROBLOCK* x, RD_COST* this_rdc, int mi_row, int mi_col, PRED_BUFFER* tmp, BLOCK_SIZE bsize, int reuse_inter_pred, PRED_BUFFER** this_mode_pred, uint* var_y, uint* sse_y, int force_smooth_filter, int* this_early_term, int* flag_preduv_computed, int use_model_yrd_large)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  macroblockd_plane* pd = addr(ref xd->plane[0]);
  int bw = num_4x4_blocks_wide_lookup[bsize] << 2;

  int* pf_rate = stackalloc int[3]; memset(pf_rate, 0, 3 * sizeof(int));
  int64_t* pf_dist = stackalloc int64_t[3]; memset(pf_dist, 0, 3 * sizeof(int64_t));
  int* curr_rate = stackalloc int[3]; memset(curr_rate, 0, 3 * sizeof(int));
  uint* pf_var = stackalloc uint[3]; memset(pf_var, 0, 3 * sizeof(uint));
  uint* pf_sse = stackalloc uint[3]; memset(pf_sse, 0, 3 * sizeof(uint));
  TX_SIZE* pf_tx_size = stackalloc TX_SIZE[3]; memset(pf_tx_size, 0, 3 * sizeof(TX_SIZE));
  int64_t best_cost = INT64_MAX;
  INTERP_FILTER best_filter = SWITCHABLE; INTERP_FILTER filter;
  PRED_BUFFER* current_pred = *this_mode_pred;
  uint8_t skip_txfm = SKIP_TXFM_NONE;
  int best_early_term = 0;
  int* best_flag_preduv_computed = stackalloc int[2]; memset(best_flag_preduv_computed, 0, 2 * sizeof(int));
  INTERP_FILTER filter_start = (byte)((force_smooth_filter != 0) ? EIGHTTAP_SMOOTH : EIGHTTAP);
  INTERP_FILTER filter_end = EIGHTTAP_SMOOTH;
  for (filter = filter_start; filter <= filter_end; ++filter) {
    int64_t cost;
    mi->interp_filter = filter;
    vp9_build_inter_predictors_sby(xd, mi_row, mi_col, bsize);
    // For large partition blocks, extra testing is done.
    if (use_model_yrd_large != 0)
      model_rd_for_sb_y_large(cpi, bsize, x, xd, &pf_rate[filter],
                              &pf_dist[filter], &pf_var[filter],
                              &pf_sse[filter], mi_row, mi_col, this_early_term,
                              flag_preduv_computed);
    else
      model_rd_for_sb_y(cpi, bsize, x, xd, &pf_rate[filter], &pf_dist[filter],
                        &pf_var[filter], &pf_sse[filter], 0);
    curr_rate[filter] = pf_rate[filter];
    pf_rate[filter] += vp9_get_switchable_rate(cpi, xd);
    cost = ROUND_POWER_OF_TWO(((int64_t)( pf_rate[filter])) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( pf_dist[filter]) << ( x->rddiv));
    pf_tx_size[filter] = mi->tx_size;
    if (cost < best_cost) {
      best_filter = filter;
      best_cost = cost;
      skip_txfm = x->skip_txfm[0];
      best_early_term = *this_early_term;
      best_flag_preduv_computed[0] = flag_preduv_computed[0];
      best_flag_preduv_computed[1] = flag_preduv_computed[1];

      if (reuse_inter_pred != 0) {
        if (*this_mode_pred != current_pred) {
          free_pred_buffer(*this_mode_pred);
          *this_mode_pred = current_pred;
        }
        if (filter != filter_end) {
          current_pred = &tmp[get_pred_buffer(tmp, 3)];
          pd->dst.buf = current_pred->data;
          pd->dst.stride = bw;
        }
      }
    }
  }

  if ((reuse_inter_pred != 0) && *this_mode_pred != current_pred)
    free_pred_buffer(current_pred);

  mi->interp_filter = best_filter;
  mi->tx_size = pf_tx_size[best_filter];
  this_rdc->rate = curr_rate[best_filter];
  this_rdc->dist = pf_dist[best_filter];
  *var_y = pf_var[best_filter];
  *sse_y = pf_sse[best_filter];
  x->skip_txfm[0] = skip_txfm;
  *this_early_term = best_early_term;
  flag_preduv_computed[0] = best_flag_preduv_computed[0];
  flag_preduv_computed[1] = best_flag_preduv_computed[1];
  if (reuse_inter_pred != 0) {
    pd->dst.buf = (*this_mode_pred)->data;
    pd->dst.stride = (*this_mode_pred)->stride;
  } else if (best_filter < filter_end) {
    mi->interp_filter = best_filter;
    vp9_build_inter_predictors_sby(xd, mi_row, mi_col, bsize);
  }
}

    private static int search_new_mv(VP9_COMP* cpi, MACROBLOCK* x, A4<int_mv>* frame_mv, MV_REFERENCE_FRAME ref_frame, int gf_temporal_ref, BLOCK_SIZE bsize, int mi_row, int mi_col, int best_pred_sad, int* rate_mv, uint best_sse_sofar, RD_COST* best_rdc)
    {
  SVC* svc = &cpi->svc;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  SPEED_FEATURES* sf = &cpi->sf;

  if (ref_frame > LAST_FRAME && (gf_temporal_ref != 0) &&
      cpi->oxcf.rc_mode == VPX_CBR) {
    int tmp_sad;
    uint32_t dis;
    int* cost_list = stackalloc int[5] { INT_MAX, INT_MAX, INT_MAX, INT_MAX, INT_MAX };

    if (bsize < BLOCK_16X16) return -1;

    tmp_sad = (int)(vp9_int_pro_motion_estimation(
        cpi, x, bsize, mi_row, mi_col,
        addr(ref x->mbmi_ext->ref_mvs[ref_frame][0].as_mv)));

    if (tmp_sad > x->pred_mv_sad[LAST_FRAME]) return -1;
    if (tmp_sad + (num_pels_log2_lookup[bsize] << 4) > best_pred_sad) return -1;

    frame_mv[NEWMV][ref_frame].as_int = mi->mv[0].as_int;
    *rate_mv = vp9_mv_bit_cost(addr(ref frame_mv[NEWMV][ref_frame].as_mv),
                               addr(ref x->mbmi_ext->ref_mvs[ref_frame][0].as_mv),
                               x->nmvjointcost, x->mvcost, MV_COST_WEIGHT);
    frame_mv[NEWMV][ref_frame].as_mv.row >>= 3;
    frame_mv[NEWMV][ref_frame].as_mv.col >>= 3;

    cpi->find_fractional_mv_step(
        x, addr(ref frame_mv[NEWMV][ref_frame].as_mv),
        addr(ref x->mbmi_ext->ref_mvs[ref_frame][0].as_mv),
        cpi->common.allow_high_precision_mv, x->errorperbit,
        addr(ref cpi->fn_ptr[bsize]), cpi->sf.mv.subpel_force_stop,
        cpi->sf.mv.subpel_search_level, cond_cost_list(cpi, cost_list),
        x->nmvjointcost, x->mvcost, &dis, &x->pred_sse[ref_frame], null, 0, 0,
        cpi->sf.use_accurate_subpel_search);
  } else if (((svc->use_base_mv) != 0) && ((svc->spatial_layer_id) != 0)) {
    if (frame_mv[NEWMV][ref_frame].as_int != INVALID_MV) {
      int pre_stride = xd->plane[0].pre[0].stride;
      uint base_mv_sse = UINT_MAX;
      int scale = (cpi->rc.avg_frame_low_motion > 60) ? 2 : 4;
      uint8_t* pre_buf = xd->plane[0].pre[0].buf +
          (frame_mv[NEWMV][ref_frame].as_mv.row >> 3) * pre_stride +
          (frame_mv[NEWMV][ref_frame].as_mv.col >> 3);
      cpi->fn_ptr[bsize].vf(x->plane[0].src.buf, x->plane[0].src.stride,
                            pre_buf, pre_stride, &base_mv_sse);

      // Exit NEWMV search if base_mv is (0,0) && bsize < BLOCK_16x16,
      // for SVC encoding.
      if (((cpi->use_svc) != 0) && ((svc->use_base_mv) != 0) && bsize < BLOCK_16X16 &&
          frame_mv[NEWMV][ref_frame].as_mv.row == 0 &&
          frame_mv[NEWMV][ref_frame].as_mv.col == 0)
        return -1;

      // Exit NEWMV search if base_mv_sse is large.
      if (((sf->base_mv_aggressive) != 0) && (base_mv_sse >> scale) > best_sse_sofar)
        return -1;
      if ((base_mv_sse >> 1) < best_sse_sofar) {
        // Base layer mv is good.
        // Exit NEWMV search if the base_mv is (0, 0) and sse is low, since
        // (0, 0) mode is already tested.
        uint base_mv_sse_normalized = base_mv_sse >>
            (b_width_log2_lookup[bsize] + b_height_log2_lookup[bsize]);
        if (((sf->base_mv_aggressive) != 0) && base_mv_sse <= best_sse_sofar &&
            base_mv_sse_normalized < 400 &&
            frame_mv[NEWMV][ref_frame].as_mv.row == 0 &&
            frame_mv[NEWMV][ref_frame].as_mv.col == 0)
          return -1;
        if ((combined_motion_search(cpi, x, bsize, mi_row, mi_col,
                                    addr(ref frame_mv[NEWMV][ref_frame]), rate_mv,
                                    best_rdc->rdcost, 1)) == 0) {
          return -1;
        }
      } else if ((combined_motion_search(cpi, x, bsize, mi_row, mi_col,
                                         addr(ref frame_mv[NEWMV][ref_frame]), rate_mv,
                                         best_rdc->rdcost, 0)) == 0) {
        return -1;
      }
    } else if ((combined_motion_search(cpi, x, bsize, mi_row, mi_col,
                                       addr(ref frame_mv[NEWMV][ref_frame]), rate_mv,
                                       best_rdc->rdcost, 0)) == 0) {
      return -1;
    }
  } else if ((combined_motion_search(cpi, x, bsize, mi_row, mi_col,
                                     addr(ref frame_mv[NEWMV][ref_frame]), rate_mv,
                                     best_rdc->rdcost, 0)) == 0) {
    return -1;
  }

  return 0;
}

    private static void init_best_pickmode(BEST_PICKMODE* bp)
    {
  bp->best_mode = ZEROMV;
  bp->best_ref_frame = LAST_FRAME;
  bp->best_tx_size = TX_SIZES;
  bp->best_intra_tx_size = TX_SIZES;
  bp->best_pred_filter = EIGHTTAP;
  bp->best_mode_skip_txfm = SKIP_TXFM_NONE;
  bp->best_second_ref_frame = NO_REF_FRAME;
  bp->best_pred = null;
}

    internal static void vp9_pick_inter_mode(VP9_COMP* cpi, MACROBLOCK* x, TileDataEnc* tile_data, int mi_row, int mi_col, RD_COST* rd_cost, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx)
    {
  int* flag_preduv_computed = stackalloc int[2];
  VP9_COMMON* cm = &cpi->common;
  SPEED_FEATURES* sf = &cpi->sf;
  SVC* svc = &cpi->svc;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  macroblockd_plane* pd = addr(ref xd->plane[0]);

  BEST_PICKMODE best_pickmode;

  MV_REFERENCE_FRAME ref_frame;
  MV_REFERENCE_FRAME usable_ref_frame; MV_REFERENCE_FRAME second_ref_frame;
  A4<int_mv>* frame_mv = stackalloc A4<int_mv>[MB_MODE_COUNT];
  A4<uint8_t>* mode_checked = stackalloc A4<uint8_t>[MB_MODE_COUNT];
  A3<buf_2d>* yv12_mb = stackalloc A3<buf_2d>[4]; memset(yv12_mb, 0, 12 * sizeof(buf_2d));
  RD_COST this_rdc; RD_COST best_rdc;
  // var_y and sse_y are saved to be used in skipping checking
  uint var_y = UINT_MAX;
  uint sse_y = UINT_MAX;
  int intra_cost_penalty = vp9_get_intra_cost_penalty(cpi, bsize, cm->base_qindex, cm->y_dc_delta_q);
  int64_t inter_mode_thresh = ROUND_POWER_OF_TWO(((int64_t)( intra_cost_penalty)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( 0) << ( x->rddiv));
  int* rd_threshes = (int*)addr(ref cpi->rd.threshes[mi->segment_id][bsize]);
  int sb_row = mi_row >> MI_BLOCK_SIZE_LOG2;
  int thresh_freq_fact_idx = (sb_row * BLOCK_SIZES + bsize) * MAX_MODES;
  int* rd_thresh_freq_fact = ((cpi->sf.adaptive_rd_thresh_row_mt) != 0)
          ? &(tile_data->row_base_thresh_freq_fact[thresh_freq_fact_idx])
          : (int*)addr(ref tile_data->thresh_freq_fact[bsize]);
  INTERP_FILTER filter_ref;
  int pred_filter_search = ((cm->interp_filter == SWITCHABLE) ? 1 : 0);
  int* const_motion = stackalloc int[MAX_REF_FRAMES]; memset(const_motion, 0, 4 * sizeof(int));
  int bh = num_4x4_blocks_high_lookup[bsize] << 2;
  int bw = num_4x4_blocks_wide_lookup[bsize] << 2;
  // For speed 6, the result of interp filter is reused later in actual encoding
  // process.
  // tmp[3] points to dst buffer, and the other 3 point to allocated buffers.
  PRED_BUFFER* tmp = stackalloc PRED_BUFFER[4];
  uint8_t* pred_buf = stackalloc uint8_t[3*64*64];
  buf_2d orig_dst = pd->dst;
  PRED_BUFFER* this_mode_pred = null;
  int pixels_in_block = bh * bw;
  int reuse_inter_pred = ((((cpi->sf.reuse_inter_pred_sby) != 0) && ((ctx->pred_pixel_ready) != 0)) ? 1 : 0);
  int ref_frame_skip_mask = 0;
  int idx;
  int best_pred_sad = INT_MAX;
  int best_early_term = 0;
  int* ref_frame_cost = stackalloc int[MAX_REF_FRAMES];
  int* svc_force_zero_mode = stackalloc int[3]; memset(svc_force_zero_mode, 0, 3 * sizeof(int));
  int perform_intra_pred = 1;
  int use_golden_nonzeromv = 1;
  int force_skip_low_temp_var = 0;
  int* skip_ref_find_pred = stackalloc int[4]; memset(skip_ref_find_pred, 0, 4 * sizeof(int));
  uint sse_zeromv_normalized = UINT_MAX;
  uint best_sse_sofar = UINT_MAX;
  int gf_temporal_ref = 0;
  int force_test_gf_zeromv = 0;
  INTERP_FILTER filter_gf_svc = EIGHTTAP;
  MV_REFERENCE_FRAME inter_layer_ref = GOLDEN_FRAME;
  segmentation* seg = &cm->seg;
  int comp_modes = 0;
  int num_inter_modes = ((cpi->use_svc) != 0) ? RT_INTER_MODES_SVC : RT_INTER_MODES;
  int flag_svc_subpel = 0;
  int svc_mv_col = 0;
  int svc_mv_row = 0;
  int no_scaling = 0;
  int large_block = 0;
  int use_model_yrd_large = 0;
  uint thresh_svc_skip_golden = 500;
  uint thresh_skip_golden = 500;
  int force_smooth_filter = cpi->sf.force_smooth_interpol;
  int scene_change_detected = ((((cpi->rc.high_source_sad) != 0) ||
      (((cpi->use_svc) != 0) && ((cpi->svc.high_source_sad_superframe) != 0))) ? 1 : 0);

  init_best_pickmode(&best_pickmode);

  x->encode_breakout = ((seg->enabled) != 0)
                           ? cpi->segment_encode_breakout[mi->segment_id]
                           : cpi->encode_breakout;

  x->source_variance = UINT_MAX;
  if (cpi->sf.default_interp_filter == BILINEAR) {
    best_pickmode.best_pred_filter = BILINEAR;
    filter_gf_svc = BILINEAR;
  }
  if (((cpi->use_svc) != 0) && svc->spatial_layer_id > 0) {
    int layer = ((svc->spatial_layer_id - 1) * (
                         svc->number_temporal_layers) + ( svc->temporal_layer_id));
    LAYER_CONTEXT* lc = addr(ref svc->layer_context[layer]);
    if (lc->scaling_factor_num == lc->scaling_factor_den) no_scaling = 1;
  }
  if (svc->spatial_layer_id > 0 &&
      (((svc->high_source_sad_superframe) != 0) || (no_scaling != 0)))
    thresh_svc_skip_golden = 0;
  // Lower the skip threshold if lower spatial layer is better quality relative
  // to current layer.
  else if (svc->spatial_layer_id > 0 && cm->base_qindex > 150 &&
           cm->base_qindex > svc->lower_layer_qindex + 15)
    thresh_svc_skip_golden = 100;
  // Increase skip threshold if lower spatial layer is lower quality relative
  // to current layer.
  else if (svc->spatial_layer_id > 0 && cm->base_qindex < 140 &&
           cm->base_qindex < svc->lower_layer_qindex - 20)
    thresh_svc_skip_golden = 1000;

  if (((cpi->use_svc) == 0) ||
      (((svc->use_gf_temporal_ref_current_layer) != 0) &&
       ((svc->layer_context[svc->temporal_layer_id].is_key_frame) == 0))) {
    scale_factors* sf_last = addr(ref cm->frame_refs[LAST_FRAME - 1].sf);
    scale_factors* sf_golden = addr(ref cm->frame_refs[GOLDEN_FRAME - 1].sf);
    gf_temporal_ref = 1;
    // For temporal long term prediction, check that the golden reference
    // is same scale as last reference, otherwise disable.
    if ((sf_last->x_scale_fp != sf_golden->x_scale_fp) ||
        (sf_last->y_scale_fp != sf_golden->y_scale_fp)) {
      gf_temporal_ref = 0;
    } else {
      if (cpi->rc.avg_frame_low_motion > 70)
        thresh_svc_skip_golden = 500;
      else
        thresh_svc_skip_golden = 0;
    }
  }

  init_ref_frame_cost(cm, xd, ref_frame_cost);
  memset(addr(ref mode_checked[0][0]), 0, MB_MODE_COUNT * MAX_REF_FRAMES);

  if (reuse_inter_pred != 0) {
    int i;
    for (i = 0; i < 3; i++) {
      tmp[i].data = &pred_buf[pixels_in_block * i];
      tmp[i].stride = bw;
      tmp[i].in_use = 0;
    }
    tmp[3].data = pd->dst.buf;
    tmp[3].stride = pd->dst.stride;
    tmp[3].in_use = 0;
  }

  x->skip_encode = ((((cpi->sf.skip_encode_frame) != 0) && x->q_index < QIDX_SKIP_THRESH) ? 1 : 0);
  x->skip = 0;

  if ((cpi->sf.cb_pred_filter_search) != 0) {
    int bsl = mi_width_log2_lookup[bsize];
    pred_filter_search = cm->interp_filter == SWITCHABLE
                             ? (((mi_row + mi_col) >> bsl) +
                                get_chessboard_index((int)(cm->current_video_frame))) &
                                   0x1
                             : 0;
  }
  // Instead of using vp9_get_pred_context_switchable_interp(xd) to assign
  // filter_ref, we use a less strict condition on assigning filter_ref.
  // This is to reduce the probabily of entering the flow of not assigning
  // filter_ref and then skip filter search.
  filter_ref = cm->interp_filter;
  if (cpi->sf.default_interp_filter != BILINEAR) {
    if (((xd->above_mi) != null) && ((is_inter_block(xd->above_mi)) != 0))
      filter_ref = xd->above_mi->interp_filter;
    else if (((xd->left_mi) != null) && ((is_inter_block(xd->left_mi)) != 0))
      filter_ref = xd->left_mi->interp_filter;
  }

  // initialize mode decisions
  vp9_rd_cost_reset(&best_rdc);
  vp9_rd_cost_reset(rd_cost);
  mi->sb_type = bsize;
  mi->ref_frame[0] = NO_REF_FRAME;
  mi->ref_frame[1] = NO_REF_FRAME;

  mi->tx_size =
      (byte)(VPXMIN(max_txsize_lookup[bsize], tx_mode_to_biggest_tx_size[cm->tx_mode]));

  if (((sf->short_circuit_flat_blocks) != 0) || ((sf->limit_newmv_early_exit) != 0)) {
      x->source_variance =
          vp9_get_sby_perpixel_variance(cpi, addr(ref x->plane[0].src), bsize);

    if (cpi->oxcf.content == VP9E_CONTENT_SCREEN &&
        cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ && mi->segment_id > 0 &&
        ((x->zero_temp_sad_source) != 0) && x->source_variance == 0) {
      mi->segment_id = 0;
      vp9_init_plane_quantizers(cpi, x);
    }
  }

  if (cpi->rc.frames_since_golden == 0 && (gf_temporal_ref != 0) &&
      ((cpi->rc.alt_ref_gf_group) == 0) && ((cpi->rc.last_frame_is_src_altref) == 0)) {
    usable_ref_frame = LAST_FRAME;
  } else {
    usable_ref_frame = GOLDEN_FRAME;
  }

  if (cpi->oxcf.lag_in_frames > 0 && cpi->oxcf.rc_mode == VPX_VBR) {
    if (((cpi->rc.alt_ref_gf_group) != 0) || ((cpi->rc.is_src_frame_alt_ref) != 0))
      usable_ref_frame = ALTREF_FRAME;

    if ((cpi->rc.is_src_frame_alt_ref) != 0) {
      skip_ref_find_pred[LAST_FRAME] = 1;
      skip_ref_find_pred[GOLDEN_FRAME] = 1;
    }
    if ((cm->show_frame) == 0) {
      if (cpi->rc.frames_since_key == 1) {
        usable_ref_frame = LAST_FRAME;
        skip_ref_find_pred[GOLDEN_FRAME] = 1;
        skip_ref_find_pred[ALTREF_FRAME] = 1;
      }
    }
  }

  // For svc mode, on spatial_layer_id > 0: if the reference has different scale
  // constrain the inter mode to only test zero motion.
  if (((cpi->use_svc) != 0) && ((svc->force_zero_mode_spatial_ref) != 0) &&
      svc->spatial_layer_id > 0 && (gf_temporal_ref == 0)) {
    if ((cpi->ref_frame_flags & VP9_LAST_FLAG) != 0) {
      scale_factors* ref_sf = addr(ref cm->frame_refs[LAST_FRAME - 1].sf);
      if ((vp9_is_scaled(ref_sf)) != 0) {
        svc_force_zero_mode[LAST_FRAME - 1] = 1;
        inter_layer_ref = LAST_FRAME;
      }
    }
    if ((cpi->ref_frame_flags & VP9_GOLD_FLAG) != 0) {
      scale_factors* ref_sf = addr(ref cm->frame_refs[GOLDEN_FRAME - 1].sf);
      if ((vp9_is_scaled(ref_sf)) != 0) {
        svc_force_zero_mode[GOLDEN_FRAME - 1] = 1;
        inter_layer_ref = GOLDEN_FRAME;
      }
    }
  }

  if ((cpi->sf.short_circuit_low_temp_var) != 0) {
    force_skip_low_temp_var =
        get_force_skip_low_temp_var(&x->variance_low[0], mi_row, mi_col, bsize);
    // If force_skip_low_temp_var is set, and for short circuit mode = 1 and 3,
    // skip golden reference.
    if ((cpi->sf.short_circuit_low_temp_var == 1 ||
         cpi->sf.short_circuit_low_temp_var == 3) &&
        (force_skip_low_temp_var != 0)) {
      usable_ref_frame = LAST_FRAME;
    }
  }

  if (((sf->disable_golden_ref) != 0) && (x->content_state_sb != kVeryHighSad ||
                                 cpi->rc.avg_frame_low_motion < 60))
    usable_ref_frame = LAST_FRAME;

  if (!(((cpi->ref_frame_flags & VP9_GOLD_FLAG) != 0) &&
        (svc_force_zero_mode[GOLDEN_FRAME - 1] == 0) && (force_skip_low_temp_var == 0)))
    use_golden_nonzeromv = 0;

  if (cpi->oxcf.speed >= 8 && ((cpi->use_svc) == 0) &&
      ((cpi->rc.frames_since_golden + 1) < x->last_sb_high_content ||
       x->last_sb_high_content > 40 || cpi->rc.frames_since_golden > 120))
    usable_ref_frame = LAST_FRAME;

  // Compound prediction modes: (0,0) on LAST/GOLDEN and ARF.
  if (cm->reference_mode == REFERENCE_MODE_SELECT &&
      ((cpi->sf.use_compound_nonrd_pickmode) != 0) && usable_ref_frame == ALTREF_FRAME)
    comp_modes = 2;

  // If the segment reference frame feature is enabled and it's set to GOLDEN
  // reference, then make sure we don't skip checking GOLDEN, this is to
  // prevent possibility of not picking any mode.
  if (((segfeature_active(seg, mi->segment_id, SEG_LVL_REF_FRAME)) != 0) &&
      get_segdata(seg, mi->segment_id, SEG_LVL_REF_FRAME) == GOLDEN_FRAME) {
    usable_ref_frame = GOLDEN_FRAME;
    skip_ref_find_pred[GOLDEN_FRAME] = 0;
    thresh_svc_skip_golden = 0;
  }

  for (ref_frame = LAST_FRAME; ref_frame <= usable_ref_frame; ++ref_frame) {
    // Skip find_predictor if the reference frame is not in the
    // ref_frame_flags (i.e., not used as a reference for this frame).
    skip_ref_find_pred[ref_frame] =
        (((cpi->ref_frame_flags & ref_frame_to_flag(ref_frame)) == 0) ? 1 : 0);
    if (skip_ref_find_pred[ref_frame] == 0) {
      find_predictors(cpi, x, ref_frame, frame_mv, const_motion,
                      &ref_frame_skip_mask, tile_data, mi_row, mi_col, yv12_mb,
                      bsize, force_skip_low_temp_var, ((comp_modes > 0) ? 1 : 0));
    }
  }

  if (((cpi->use_svc) != 0) || cpi->oxcf.speed <= 7 || bsize < BLOCK_32X32)
    x->sb_use_mv_part = 0;

  // Set the flag_svc_subpel to 1 for SVC if the lower spatial layer used
  // an averaging filter for downsampling (phase = 8). If so, we will test
  // a nonzero motion mode on the spatial reference.
  // The nonzero motion is half pixel shifted to left and top (-4, -4).
  if (((cpi->use_svc) != 0) && svc->spatial_layer_id > 0 &&
      (svc_force_zero_mode[inter_layer_ref - 1] != 0) &&
      svc->downsample_filter_phase[svc->spatial_layer_id - 1] == 8 &&
      (gf_temporal_ref == 0)) {
    svc_mv_col = -4;
    svc_mv_row = -4;
    flag_svc_subpel = 1;
  }

  // For SVC with quality layers, when QP of lower layer is lower
  // than current layer: force check of GF-ZEROMV before early exit
  // due to skip flag.
  if (svc->spatial_layer_id > 0 && (no_scaling != 0) &&
      ((cpi->ref_frame_flags & VP9_GOLD_FLAG) != 0) &&
      cm->base_qindex > svc->lower_layer_qindex + 10)
    force_test_gf_zeromv = 1;

  // For low motion content use x->sb_is_skin in addition to VeryHighSad
  // for setting large_block.
  large_block = (((x->content_state_sb == kVeryHighSad ||
                 (((x->sb_is_skin) != 0) && cpi->rc.avg_frame_low_motion > 70) ||
                 cpi->oxcf.speed < 7)
                    ? bsize > BLOCK_32X32
                    : bsize >= BLOCK_32X32) ? 1 : 0);
  use_model_yrd_large =
      ((cpi->oxcf.rc_mode == VPX_CBR && (large_block != 0) &&
      ((cyclic_refresh_segment_id_boosted(xd->mi[0]->segment_id)) == 0) &&
      ((cm->base_qindex) != 0)) ? 1 : 0);

  for (idx = 0; idx < num_inter_modes + comp_modes; ++idx) {
    int rate_mv = 0;
    int mode_rd_thresh;
    int mode_index;
    int i;
    int64_t this_sse;
    int is_skippable;
    int this_early_term = 0;
    int rd_computed = 0;
    memset(flag_preduv_computed, 0, 2 * sizeof(int));
    int inter_mv_mode = 0;
    int skip_this_mv = 0;
    int comp_pred = 0;
    int force_mv_inter_layer = 0;
    PREDICTION_MODE this_mode;
    second_ref_frame = NO_REF_FRAME;

    if (idx < num_inter_modes) {
      this_mode = ref_mode_set[idx].pred_mode;
      ref_frame = ref_mode_set[idx].ref_frame;

      if ((cpi->use_svc) != 0) {
        this_mode = ref_mode_set_svc[idx].pred_mode;
        ref_frame = ref_mode_set_svc[idx].ref_frame;
      }
    } else {
      // Add (0,0) compound modes.
      this_mode = ZEROMV;
      ref_frame = LAST_FRAME;
      if (idx == num_inter_modes + comp_modes - 1) ref_frame = GOLDEN_FRAME;
      second_ref_frame = ALTREF_FRAME;
      comp_pred = 1;
    }

    if (ref_frame > usable_ref_frame) continue;
    if (skip_ref_find_pred[ref_frame] != 0) continue;

    if ((svc->previous_frame_is_intra_only) != 0) {
      if (ref_frame != LAST_FRAME || frame_mv[this_mode][ref_frame].as_int != 0)
        continue;
    }

    // If the segment reference frame feature is enabled then do nothing if the
    // current ref frame is not allowed.
    if (((segfeature_active(seg, mi->segment_id, SEG_LVL_REF_FRAME)) != 0) &&
        get_segdata(seg, mi->segment_id, SEG_LVL_REF_FRAME) != (int)ref_frame)
      continue;

    if ((flag_svc_subpel != 0) && ref_frame == inter_layer_ref) {
      force_mv_inter_layer = 1;
      // Only test mode if NEARESTMV/NEARMV is (svc_mv_col, svc_mv_row),
      // otherwise set NEWMV to (svc_mv_col, svc_mv_row).
      if (this_mode == NEWMV) {
        frame_mv[this_mode][ref_frame].as_mv.col = (short)svc_mv_col;
        frame_mv[this_mode][ref_frame].as_mv.row = (short)svc_mv_row;
      } else if (frame_mv[this_mode][ref_frame].as_mv.col != svc_mv_col ||
                 frame_mv[this_mode][ref_frame].as_mv.row != svc_mv_row) {
        continue;
      }
    }

    if (comp_pred != 0) {
      if ((cpi->allow_comp_inter_inter) == 0) continue;
      // Skip compound inter modes if ARF is not available.
      if ((cpi->ref_frame_flags & ref_frame_to_flag(second_ref_frame)) == 0)
        continue;
      // Do not allow compound prediction if the segment level reference frame
      // feature is in use as in this case there can only be one reference.
      if ((segfeature_active(seg, mi->segment_id, SEG_LVL_REF_FRAME)) != 0) continue;
    }

    // For CBR mode: skip the golden reference search if sse of zeromv_last is
    // below threshold.
    if (ref_frame == GOLDEN_FRAME && cpi->oxcf.rc_mode == VPX_CBR &&
        ((((cpi->use_svc) != 0) && sse_zeromv_normalized < thresh_svc_skip_golden) ||
         (((cpi->use_svc) == 0) && sse_zeromv_normalized < thresh_skip_golden)))
      continue;

    if ((cpi->ref_frame_flags & ref_frame_to_flag(ref_frame)) == 0) continue;

    // For screen content. If zero_temp_sad source is computed: skip
    // non-zero motion check for stationary blocks. If the superblock is
    // non-stationary then for flat blocks skip the zero last check (keep golden
    // as it may be inter-layer reference). Otherwise (if zero_temp_sad_source
    // is not computed) skip non-zero motion check for flat blocks.
    // TODO(marpan): Compute zero_temp_sad_source per coding block.
    if (cpi->oxcf.content == VP9E_CONTENT_SCREEN) {
      if (((cpi->compute_source_sad_onepass) != 0) && ((cpi->sf.use_source_sad) != 0)) {
        if ((frame_mv[this_mode][ref_frame].as_int != 0 &&
             ((x->zero_temp_sad_source) != 0)) ||
            (frame_mv[this_mode][ref_frame].as_int == 0 &&
             x->source_variance == 0 && ref_frame == LAST_FRAME &&
             ((x->zero_temp_sad_source) == 0)))
          continue;
      } else if (frame_mv[this_mode][ref_frame].as_int != 0 &&
                 x->source_variance == 0) {
        continue;
      }
    }

    if ((cpi->sf.inter_mode_mask[bsize] & (1 << this_mode)) == 0) continue;

    if (cpi->oxcf.lag_in_frames > 0 && cpi->oxcf.rc_mode == VPX_VBR) {
      if (((cpi->rc.is_src_frame_alt_ref) != 0) &&
          (ref_frame != ALTREF_FRAME ||
           frame_mv[this_mode][ref_frame].as_int != 0))
        continue;

      if (((cm->show_frame) == 0) && ref_frame == ALTREF_FRAME &&
          frame_mv[this_mode][ref_frame].as_int != 0)
        continue;

      if (((cpi->rc.alt_ref_gf_group) != 0) && ((cm->show_frame) != 0) &&
          cpi->rc.frames_since_golden > (cpi->rc.baseline_gf_interval >> 1) &&
          ref_frame == GOLDEN_FRAME &&
          frame_mv[this_mode][ref_frame].as_int != 0)
        continue;

      if (((cpi->rc.alt_ref_gf_group) != 0) && ((cm->show_frame) != 0) &&
          cpi->rc.frames_since_golden > 0 &&
          cpi->rc.frames_since_golden < (cpi->rc.baseline_gf_interval >> 1) &&
          ref_frame == ALTREF_FRAME &&
          frame_mv[this_mode][ref_frame].as_int != 0)
        continue;
    }

    if ((const_motion[ref_frame] != 0) && this_mode == NEARMV) continue;

    // Skip non-zeromv mode search for golden frame if force_skip_low_temp_var
    // is set. If nearestmv for golden frame is 0, zeromv mode will be skipped
    // later.
    if ((force_mv_inter_layer == 0) && (force_skip_low_temp_var != 0) &&
        ref_frame == GOLDEN_FRAME &&
        frame_mv[this_mode][ref_frame].as_int != 0) {
      continue;
    }

    if (x->content_state_sb != kVeryHighSad &&
        (cpi->sf.short_circuit_low_temp_var >= 2 ||
         (cpi->sf.short_circuit_low_temp_var == 1 && bsize == BLOCK_64X64)) &&
        (force_skip_low_temp_var != 0) && ref_frame == LAST_FRAME &&
        this_mode == NEWMV) {
      continue;
    }

    if ((cpi->use_svc) != 0) {
      if ((force_mv_inter_layer == 0) && (svc_force_zero_mode[ref_frame - 1] != 0) &&
          frame_mv[this_mode][ref_frame].as_int != 0)
        continue;
    }

    // Disable this drop out case if the ref frame segment level feature is
    // enabled for this segment. This is to prevent the possibility that we end
    // up unable to pick any mode.
    if ((segfeature_active(seg, mi->segment_id, SEG_LVL_REF_FRAME)) == 0) {
      if (((sf->reference_masking) != 0) &&
          !(frame_mv[this_mode][ref_frame].as_int == 0 &&
            ref_frame == LAST_FRAME)) {
        if (usable_ref_frame < ALTREF_FRAME) {
          if ((force_skip_low_temp_var == 0) && usable_ref_frame > LAST_FRAME) {
            i = (ref_frame == LAST_FRAME) ? GOLDEN_FRAME : LAST_FRAME;
            if ((cpi->ref_frame_flags & ref_frame_to_flag((sbyte)i)) != 0)
              if (x->pred_mv_sad[ref_frame] > (x->pred_mv_sad[i] << 1))
                ref_frame_skip_mask |= (1 << ref_frame);
          }
        } else if (((cpi->rc.is_src_frame_alt_ref) == 0) &&
                   !(frame_mv[this_mode][ref_frame].as_int == 0 &&
                     ref_frame == ALTREF_FRAME)) {
          int ref1 = (ref_frame == GOLDEN_FRAME) ? LAST_FRAME : GOLDEN_FRAME;
          int ref2 = (ref_frame == ALTREF_FRAME) ? LAST_FRAME : ALTREF_FRAME;
          if ((((cpi->ref_frame_flags & ref_frame_to_flag((sbyte)ref1)) != 0) &&
               (x->pred_mv_sad[ref_frame] > (x->pred_mv_sad[ref1] << 1))) ||
              (((cpi->ref_frame_flags & ref_frame_to_flag((sbyte)ref2)) != 0) &&
               (x->pred_mv_sad[ref_frame] > (x->pred_mv_sad[ref2] << 1))))
            ref_frame_skip_mask |= (1 << ref_frame);
        }
      }
      if ((ref_frame_skip_mask & (1 << ref_frame)) != 0) continue;
    }

    // Select prediction reference frames.
    for (i = 0; i < MAX_MB_PLANE; i++) {
      xd->plane[i].pre[0] = yv12_mb[ref_frame][i];
      if (comp_pred != 0) xd->plane[i].pre[1] = yv12_mb[second_ref_frame][i];
    }

    mi->ref_frame[0] = ref_frame;
    mi->ref_frame[1] = second_ref_frame;
    set_ref_ptrs(cm, xd, ref_frame, second_ref_frame);

    mode_index = mode_idx[ref_frame][((this_mode)-NEARESTMV)];
    mode_rd_thresh = (best_pickmode.best_mode_skip_txfm != 0)
                         ? rd_threshes[mode_index] << 1
                         : rd_threshes[mode_index];

    // Increase mode_rd_thresh value for GOLDEN_FRAME for improved encoding
    // speed with little/no subjective quality loss.
    if (((cpi->sf.bias_golden) != 0) && ref_frame == GOLDEN_FRAME &&
        cpi->rc.frames_since_golden > 4)
      mode_rd_thresh = mode_rd_thresh << 3;

    if ((((cpi->sf.adaptive_rd_thresh_row_mt) != 0) &&
         ((rd_less_than_thresh_row_mt(best_rdc.rdcost, mode_rd_thresh,
                                    &rd_thresh_freq_fact[mode_index])) != 0)) ||
        (((cpi->sf.adaptive_rd_thresh_row_mt) == 0) &&
         ((rd_less_than_thresh(best_rdc.rdcost, mode_rd_thresh,
                             &rd_thresh_freq_fact[mode_index])) != 0)))
      if (frame_mv[this_mode][ref_frame].as_int != 0) continue;

    if (this_mode == NEWMV && (force_mv_inter_layer == 0)) {
      if ((search_new_mv(cpi, x, frame_mv, ref_frame, gf_temporal_ref, bsize,
                        mi_row, mi_col, best_pred_sad, &rate_mv, best_sse_sofar,
                        &best_rdc)) != 0)
        continue;
    }

    // TODO(jianj): Skipping the testing of (duplicate) non-zero motion vector
    // causes some regression, leave it for duplicate zero-mv for now, until
    // regression issue is resolved.
    for (inter_mv_mode = NEARESTMV; inter_mv_mode <= NEWMV; inter_mv_mode++) {
      if (inter_mv_mode == this_mode || (comp_pred != 0)) continue;
      if ((mode_checked[inter_mv_mode][ref_frame] != 0) &&
          frame_mv[this_mode][ref_frame].as_int ==
              frame_mv[inter_mv_mode][ref_frame].as_int &&
          frame_mv[inter_mv_mode][ref_frame].as_int == 0) {
        skip_this_mv = 1;
        break;
      }
    }

    if (skip_this_mv != 0) continue;

    // If use_golden_nonzeromv is false, NEWMV mode is skipped for golden, no
    // need to compute best_pred_sad which is only used to skip golden NEWMV.
    if ((use_golden_nonzeromv != 0) && this_mode == NEWMV && ref_frame == LAST_FRAME &&
        frame_mv[NEWMV][LAST_FRAME].as_int != INVALID_MV) {
      int pre_stride = xd->plane[0].pre[0].stride;
      uint8_t* pre_buf = xd->plane[0].pre[0].buf +
          (frame_mv[NEWMV][LAST_FRAME].as_mv.row >> 3) * pre_stride +
          (frame_mv[NEWMV][LAST_FRAME].as_mv.col >> 3);
      best_pred_sad = (int)(cpi->fn_ptr[bsize].sdf(
          x->plane[0].src.buf, x->plane[0].src.stride, pre_buf, pre_stride));
      x->pred_mv_sad[LAST_FRAME] = best_pred_sad;
    }

    if (this_mode != NEARESTMV && (comp_pred == 0) &&
        frame_mv[this_mode][ref_frame].as_int ==
            frame_mv[NEARESTMV][ref_frame].as_int)
      continue;

    mi->mode = this_mode;
    mi->mv[0].as_int = frame_mv[this_mode][ref_frame].as_int;
    mi->mv[1].as_int = 0;

    // Search for the best prediction filter type, when the resulting
    // motion vector is at sub-pixel accuracy level for luma component, i.e.,
    // the last three bits are all zeros.
    if (reuse_inter_pred != 0) {
      if (this_mode_pred == null) {
        this_mode_pred = &tmp[3];
      } else {
        this_mode_pred = &tmp[get_pred_buffer(tmp, 3)];
        pd->dst.buf = this_mode_pred->data;
        pd->dst.stride = bw;
      }
    }

    if ((this_mode == NEWMV || filter_ref == SWITCHABLE) &&
        (pred_filter_search != 0) &&
        (ref_frame == LAST_FRAME ||
         (ref_frame == GOLDEN_FRAME && (force_mv_inter_layer == 0) &&
          (((cpi->use_svc) != 0) || cpi->oxcf.rc_mode == VPX_VBR))) &&
        (((mi->mv[0].as_mv.row | mi->mv[0].as_mv.col) & 0x07) != 0)) {
      rd_computed = 1;
      search_filter_ref(cpi, x, &this_rdc, mi_row, mi_col, tmp, bsize,
                        reuse_inter_pred, &this_mode_pred, &var_y, &sse_y,
                        force_smooth_filter, &this_early_term,
                        flag_preduv_computed, use_model_yrd_large);
    } else {
      mi->interp_filter = (byte)((filter_ref == SWITCHABLE) ? EIGHTTAP : filter_ref);

      if (((cpi->use_svc) != 0) && ref_frame == GOLDEN_FRAME &&
          (svc_force_zero_mode[ref_frame - 1] != 0))
        mi->interp_filter = filter_gf_svc;

      vp9_build_inter_predictors_sby(xd, mi_row, mi_col, bsize);

      // For large partition blocks, extra testing is done.
      if (use_model_yrd_large != 0) {
        rd_computed = 1;
        model_rd_for_sb_y_large(cpi, bsize, x, xd, &this_rdc.rate,
                                &this_rdc.dist, &var_y, &sse_y, mi_row, mi_col,
                                &this_early_term, flag_preduv_computed);
      } else {
        rd_computed = 1;
        model_rd_for_sb_y(cpi, bsize, x, xd, &this_rdc.rate, &this_rdc.dist,
                          &var_y, &sse_y, 0);
      }
      // Save normalized sse (between current and last frame) for (0, 0) motion.
      if (ref_frame == LAST_FRAME &&
          frame_mv[this_mode][ref_frame].as_int == 0) {
        sse_zeromv_normalized =
            sse_y >> (b_width_log2_lookup[bsize] + b_height_log2_lookup[bsize]);
      }
      if (sse_y < best_sse_sofar) best_sse_sofar = sse_y;
    }

    if (this_early_term == 0) {
      this_sse = (int64_t)sse_y;
      block_yrd(cpi, x, &this_rdc, &is_skippable, &this_sse, bsize,
                (byte)(VPXMIN(mi->tx_size, TX_16X16)), rd_computed, 0);
      x->skip_txfm[0] = (byte)is_skippable;
      if (is_skippable != 0) {
        this_rdc.rate = (vp9_prob_cost[(( 1) != 0) ? 256 - (vp9_get_skip_prob(cm, xd)) : (vp9_get_skip_prob(cm, xd))]);
      } else {
        if (ROUND_POWER_OF_TWO(((int64_t)( this_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_rdc.dist) << ( x->rddiv)) <
            ROUND_POWER_OF_TWO(((int64_t)( 0)), VP9_PROB_COST_SHIFT) + (( this_sse) << ( x->rddiv))) {
          this_rdc.rate += (vp9_prob_cost[(( 0) != 0) ? 256 - (vp9_get_skip_prob(cm, xd)) : (vp9_get_skip_prob(cm, xd))]);
        } else {
          this_rdc.rate = (vp9_prob_cost[(( 1) != 0) ? 256 - (vp9_get_skip_prob(cm, xd)) : (vp9_get_skip_prob(cm, xd))]);
          this_rdc.dist = this_sse;
          x->skip_txfm[0] = SKIP_TXFM_AC_DC;
        }
      }

      if (cm->interp_filter == SWITCHABLE) {
        if (((mi->mv[0].as_mv.row | mi->mv[0].as_mv.col) & 0x07) != 0)
          this_rdc.rate += vp9_get_switchable_rate(cpi, xd);
      }
    } else {
      if (cm->interp_filter == SWITCHABLE) {
        if (((mi->mv[0].as_mv.row | mi->mv[0].as_mv.col) & 0x07) != 0)
          this_rdc.rate += vp9_get_switchable_rate(cpi, xd);
      }
      this_rdc.rate += (vp9_prob_cost[(( 1) != 0) ? 256 - (vp9_get_skip_prob(cm, xd)) : (vp9_get_skip_prob(cm, xd))]);
    }

    if ((this_early_term == 0) &&
        (((x->color_sensitivity[0]) != 0) || ((x->color_sensitivity[1]) != 0))) {
      RD_COST rdc_uv;
      BLOCK_SIZE uv_bsize = get_plane_block_size(bsize, addr(ref xd->plane[1]));
      if (((x->color_sensitivity[0]) != 0) && (flag_preduv_computed[0] == 0)) {
        vp9_build_inter_predictors_sbp(xd, mi_row, mi_col, bsize, 1);
        flag_preduv_computed[0] = 1;
      }
      if (((x->color_sensitivity[1]) != 0) && (flag_preduv_computed[1] == 0)) {
        vp9_build_inter_predictors_sbp(xd, mi_row, mi_col, bsize, 2);
        flag_preduv_computed[1] = 1;
      }
      model_rd_for_sb_uv(cpi, uv_bsize, x, xd, &rdc_uv, &var_y, &sse_y, 1, 2);
      this_rdc.rate += rdc_uv.rate;
      this_rdc.dist += rdc_uv.dist;
    }

    this_rdc.rate += rate_mv;
    this_rdc.rate += unchecked((int)(cpi->inter_mode_cost[x->mbmi_ext->mode_context[ref_frame]]
                                         [((this_mode)-NEARESTMV)]));
    // TODO(marpan): Add costing for compound mode.
    this_rdc.rate += ref_frame_cost[ref_frame];
    this_rdc.rdcost = ROUND_POWER_OF_TWO(((int64_t)( this_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_rdc.dist) << ( x->rddiv));

    // Bias against NEWMV that is very different from its neighbors, and bias
    // to small motion-lastref for noisy input.
    if (cpi->oxcf.rc_mode == VPX_CBR && cpi->oxcf.speed >= 5 &&
        cpi->oxcf.content != VP9E_CONTENT_SCREEN) {
      vp9_NEWMV_diff_bias(&cpi->noise_estimate, xd, this_mode, &this_rdc, bsize,
                          frame_mv[this_mode][ref_frame].as_mv.row,
                          frame_mv[this_mode][ref_frame].as_mv.col,
                          ((ref_frame == LAST_FRAME) ? 1 : 0), x->lowvar_highsumdiff,
                          x->sb_is_skin);
    }

    // Skipping checking: test to see if this block can be reconstructed by
    // prediction only.
    if (((cpi->allow_encode_breakout) != 0) && ((xd->lossless) == 0) && (scene_change_detected == 0) &&
        ((svc->high_num_blocks_with_motion) == 0)) {
      encode_breakout_test(cpi, x, bsize, mi_row, mi_col, ref_frame, this_mode,
                           var_y, sse_y, yv12_mb, &this_rdc.rate,
                           &this_rdc.dist, flag_preduv_computed);
      if ((x->skip) != 0) {
        this_rdc.rate += rate_mv;
        this_rdc.rdcost =
            ROUND_POWER_OF_TWO(((int64_t)( this_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_rdc.dist) << ( x->rddiv));
      }
    }

    // On spatially flat blocks for screne content: bias against zero-last
    // if the sse_y is non-zero. Only on scene change or high motion frames.
    if (cpi->oxcf.content == VP9E_CONTENT_SCREEN &&
        ((scene_change_detected != 0) || ((svc->high_num_blocks_with_motion) != 0)) &&
        ref_frame == LAST_FRAME && frame_mv[this_mode][ref_frame].as_int == 0 &&
        svc->spatial_layer_id == 0 && x->source_variance == 0 && sse_y > 0) {
      this_rdc.rdcost = this_rdc.rdcost << 2;
    }

    _ = ctx;

    mode_checked[this_mode][ref_frame] = 1;

    if (this_rdc.rdcost < best_rdc.rdcost || ((x->skip) != 0)) {
      best_rdc = this_rdc;
      best_early_term = this_early_term;
      best_pickmode.best_mode = this_mode;
      best_pickmode.best_pred_filter = mi->interp_filter;
      best_pickmode.best_tx_size = mi->tx_size;
      best_pickmode.best_ref_frame = ref_frame;
      best_pickmode.best_mode_skip_txfm = x->skip_txfm[0];
      best_pickmode.best_second_ref_frame = second_ref_frame;

      if (reuse_inter_pred != 0) {
        free_pred_buffer(best_pickmode.best_pred);
        best_pickmode.best_pred = this_mode_pred;
      }
    } else {
      if (reuse_inter_pred != 0) free_pred_buffer(this_mode_pred);
    }

    if (((x->skip) != 0) &&
        ((force_test_gf_zeromv == 0) || (mode_checked[ZEROMV][GOLDEN_FRAME] != 0)))
      break;

    // If early termination flag is 1 and at least 2 modes are checked,
    // the mode search is terminated.
    if ((best_early_term != 0) && idx > 0 && (scene_change_detected == 0) &&
        ((force_test_gf_zeromv == 0) || (mode_checked[ZEROMV][GOLDEN_FRAME] != 0))) {
      x->skip = 1;
      break;
    }
  }

  mi->mode = best_pickmode.best_mode;
  mi->interp_filter = best_pickmode.best_pred_filter;
  mi->tx_size = best_pickmode.best_tx_size;
  mi->ref_frame[0] = best_pickmode.best_ref_frame;
  mi->mv[0].as_int =
      frame_mv[best_pickmode.best_mode][best_pickmode.best_ref_frame].as_int;
  xd->mi[0]->bmi[0].as_mv[0].as_int = mi->mv[0].as_int;
  x->skip_txfm[0] = best_pickmode.best_mode_skip_txfm;
  mi->ref_frame[1] = best_pickmode.best_second_ref_frame;

  // For spatial enhancemanent layer: perform intra prediction only if base
  // layer is chosen as the reference. Always perform intra prediction if
  // LAST is the only reference, or is_key_frame is set, or on base
  // temporal layer.
  if (((svc->spatial_layer_id) != 0) && (gf_temporal_ref == 0)) {
    perform_intra_pred =
        ((svc->temporal_layer_id == 0 ||
        ((svc->layer_context[svc->temporal_layer_id].is_key_frame) != 0) ||
        ((cpi->ref_frame_flags & VP9_GOLD_FLAG) == 0) ||
        (((svc->layer_context[svc->temporal_layer_id].is_key_frame) == 0) &&
         (svc_force_zero_mode[best_pickmode.best_ref_frame - 1] != 0))) ? 1 : 0);
    inter_mode_thresh = (inter_mode_thresh << 1) + inter_mode_thresh;
  }
  if ((cpi->oxcf.lag_in_frames > 0 && cpi->oxcf.rc_mode == VPX_VBR &&
       ((cpi->rc.is_src_frame_alt_ref) != 0)) ||
      ((svc->previous_frame_is_intra_only) != 0))
    perform_intra_pred = 0;

  // If the segment reference frame feature is enabled and set then
  // skip the intra prediction.
  if (((segfeature_active(seg, mi->segment_id, SEG_LVL_REF_FRAME)) != 0) &&
      get_segdata(seg, mi->segment_id, SEG_LVL_REF_FRAME) > 0)
    perform_intra_pred = 0;

  // Perform intra prediction search, if the best SAD is above a certain
  // threshold.
  if (best_rdc.rdcost == INT64_MAX ||
      (cpi->oxcf.content == VP9E_CONTENT_SCREEN && x->source_variance == 0) ||
      ((scene_change_detected != 0) && (perform_intra_pred != 0)) ||
      (((force_skip_low_temp_var == 0) || bsize < BLOCK_32X32 ||
        x->content_state_sb == kVeryHighSad) &&
       (perform_intra_pred != 0) && ((x->skip) == 0) && best_rdc.rdcost > inter_mode_thresh &&
       bsize <= cpi->sf.max_intra_bsize && ((x->skip_low_source_sad) == 0) &&
       ((x->lowvar_highsumdiff) == 0))) {
    estimate_block_intra_args args = new estimate_block_intra_args { cpi = cpi, x = x, mode = DC_PRED, skippable = 1, rdc = null };
    int64_t this_sse = INT64_MAX;
    int i;
    PRED_BUFFER* best_pred = best_pickmode.best_pred;
    TX_SIZE intra_tx_size = (byte)(VPXMIN(max_txsize_lookup[bsize],
               tx_mode_to_biggest_tx_size[cpi->common.tx_mode]));

    if ((reuse_inter_pred != 0) && best_pred != null) {
      if (best_pred->data == orig_dst.buf) {
        this_mode_pred = &tmp[get_pred_buffer(tmp, 3)];
        vpx_convolve_copy_simd(best_pred->data, best_pred->stride,
                          this_mode_pred->data, this_mode_pred->stride, null, 0,
                          0, 0, 0, bw, bh);
        best_pickmode.best_pred = this_mode_pred;
      }
    }
    pd->dst = orig_dst;

    for (i = 0; i < 4; ++i) {
      PREDICTION_MODE this_mode = intra_mode_list[i];
      THR_MODES mode_index = mode_idx[INTRA_FRAME][mode_offset(this_mode)];
      int mode_rd_thresh = rd_threshes[mode_index];
      // For spatially flat blocks, under short_circuit_flat_blocks flag:
      // only check DC mode for stationary blocks, otherwise also check
      // H and V mode.
      if (((sf->short_circuit_flat_blocks) != 0) && x->source_variance == 0 &&
          ((((x->zero_temp_sad_source) != 0) && this_mode != DC_PRED) || i > 2)) {
        continue;
      }

      if (((1 << this_mode) & cpi->sf.intra_y_mode_bsize_mask[bsize]) == 0)
        continue;

      if (((cpi->sf.rt_intra_dc_only_low_content) != 0) && this_mode != DC_PRED &&
          x->content_state_sb != kVeryHighSad)
        continue;

      if ((((cpi->sf.adaptive_rd_thresh_row_mt) != 0) &&
           ((rd_less_than_thresh_row_mt(best_rdc.rdcost, mode_rd_thresh,
                                      &rd_thresh_freq_fact[mode_index])) != 0)) ||
          (((cpi->sf.adaptive_rd_thresh_row_mt) == 0) &&
           ((rd_less_than_thresh(best_rdc.rdcost, mode_rd_thresh,
                               &rd_thresh_freq_fact[mode_index])) != 0))) {
        // Avoid this early exit for screen on base layer, for scene
        // changes or high motion frames.
        if (cpi->oxcf.content != VP9E_CONTENT_SCREEN ||
            svc->spatial_layer_id > 0 ||
            ((scene_change_detected == 0) && ((svc->high_num_blocks_with_motion) == 0)))
          continue;
      }

      mi->mode = this_mode;
      mi->ref_frame[0] = INTRA_FRAME;
      this_rdc.dist = this_rdc.rate = 0;
      args.mode = this_mode;
      args.skippable = 1;
      args.rdc = &this_rdc;
      mi->tx_size = intra_tx_size;

      compute_intra_yprediction(this_mode, bsize, x, xd);
      model_rd_for_sb_y(cpi, bsize, x, xd, &this_rdc.rate, &this_rdc.dist,
                        &var_y, &sse_y, 1);
      block_yrd(cpi, x, &this_rdc, &args.skippable, &this_sse, bsize,
                (byte)(VPXMIN(mi->tx_size, TX_16X16)), 1, 1);

      // Check skip cost here since skippable is not set for for uv, this
      // mirrors the behavior used by inter
      if (args.skippable != 0) {
        x->skip_txfm[0] = SKIP_TXFM_AC_DC;
        this_rdc.rate = (vp9_prob_cost[(( 1) != 0) ? 256 - (vp9_get_skip_prob(&cpi->common, xd)) : (vp9_get_skip_prob(&cpi->common, xd))]);
      } else {
        x->skip_txfm[0] = SKIP_TXFM_NONE;
        this_rdc.rate += (vp9_prob_cost[(( 0) != 0) ? 256 - (vp9_get_skip_prob(&cpi->common, xd)) : (vp9_get_skip_prob(&cpi->common, xd))]);
      }
      // Inter and intra RD will mismatch in scale for non-screen content.
      if (cpi->oxcf.content == VP9E_CONTENT_SCREEN) {
        if ((x->color_sensitivity[0]) != 0)
          vp9_foreach_transformed_block_in_plane(xd, bsize, 1,
                                                 &estimate_block_intra, &args);
        if ((x->color_sensitivity[1]) != 0)
          vp9_foreach_transformed_block_in_plane(xd, bsize, 2,
                                                 &estimate_block_intra, &args);
      }
      this_rdc.rate += cpi->mbmode_cost[this_mode];
      this_rdc.rate += ref_frame_cost[INTRA_FRAME];
      this_rdc.rate += intra_cost_penalty;
      this_rdc.rdcost =
          ROUND_POWER_OF_TWO(((int64_t)( this_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_rdc.dist) << ( x->rddiv));

      if (this_rdc.rdcost < best_rdc.rdcost) {
        best_rdc = this_rdc;
        best_pickmode.best_mode = this_mode;
        best_pickmode.best_intra_tx_size = mi->tx_size;
        best_pickmode.best_ref_frame = INTRA_FRAME;
        best_pickmode.best_second_ref_frame = NO_REF_FRAME;
        mi->uv_mode = this_mode;
        mi->mv[0].as_int = INVALID_MV;
        mi->mv[1].as_int = INVALID_MV;
        best_pickmode.best_mode_skip_txfm = x->skip_txfm[0];
      }
    }

    // Reset mb_mode_info to the best inter mode.
    if (best_pickmode.best_ref_frame != INTRA_FRAME) {
      mi->tx_size = best_pickmode.best_tx_size;
    } else {
      mi->tx_size = best_pickmode.best_intra_tx_size;
    }
  }

  pd->dst = orig_dst;
  mi->mode = best_pickmode.best_mode;
  mi->ref_frame[0] = best_pickmode.best_ref_frame;
  mi->ref_frame[1] = best_pickmode.best_second_ref_frame;
  x->skip_txfm[0] = best_pickmode.best_mode_skip_txfm;

  if ((is_inter_block(mi)) == 0) {
    mi->interp_filter = SWITCHABLE_FILTERS;
  }

  if ((reuse_inter_pred != 0) && best_pickmode.best_pred != null) {
    PRED_BUFFER* best_pred = best_pickmode.best_pred;
    if (best_pred->data != orig_dst.buf && ((is_inter_mode(mi->mode)) != 0)) {
      vpx_convolve_copy_simd(best_pred->data, best_pred->stride, pd->dst.buf,
                        pd->dst.stride, null, 0, 0, 0, 0, bw, bh);
    }
  }

  if (best_pickmode.best_ref_frame == ALTREF_FRAME ||
      best_pickmode.best_second_ref_frame == ALTREF_FRAME)
    x->arf_frame_usage++;
  else if (best_pickmode.best_ref_frame != INTRA_FRAME)
    x->lastgolden_frame_usage++;

  if ((cpi->sf.adaptive_rd_thresh) != 0) {
    THR_MODES best_mode_idx = mode_idx[best_pickmode.best_ref_frame][mode_offset(mi->mode)];

    if (best_pickmode.best_ref_frame == INTRA_FRAME) {
      // Only consider the modes that are included in the intra_mode_list.
      int intra_modes = (4 * sizeof(PREDICTION_MODE)) / sizeof(PREDICTION_MODE);
      int i;

      // TODO(yunqingwang): Check intra mode mask and only update freq_fact
      // for those valid modes.
      for (i = 0; i < intra_modes; i++) {
        if ((cpi->sf.adaptive_rd_thresh_row_mt) != 0)
          update_thresh_freq_fact_row_mt(cpi, tile_data, x->source_variance,
                                         thresh_freq_fact_idx, INTRA_FRAME,
                                         best_mode_idx, intra_mode_list[i]);
        else
          update_thresh_freq_fact(cpi, tile_data, x->source_variance, bsize,
                                  INTRA_FRAME, best_mode_idx,
                                  intra_mode_list[i]);
      }
    } else {
      for (ref_frame = LAST_FRAME; ref_frame <= GOLDEN_FRAME; ++ref_frame) {
        PREDICTION_MODE this_mode;
        if (best_pickmode.best_ref_frame != ref_frame) continue;
        for (this_mode = NEARESTMV; this_mode <= NEWMV; ++this_mode) {
          if ((cpi->sf.adaptive_rd_thresh_row_mt) != 0)
            update_thresh_freq_fact_row_mt(cpi, tile_data, x->source_variance,
                                           thresh_freq_fact_idx, ref_frame,
                                           best_mode_idx, this_mode);
          else
            update_thresh_freq_fact(cpi, tile_data, x->source_variance, bsize,
                                    ref_frame, best_mode_idx, this_mode);
        }
      }
    }
  }

  *rd_cost = best_rdc;
}

    internal static void vp9_pick_inter_mode_sub8x8(VP9_COMP* cpi, MACROBLOCK* x, int mi_row, int mi_col, RD_COST* rd_cost, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx)
    {
  int_mv* dummy_mv = stackalloc int_mv[2];
  int_mv* b_mv = stackalloc int_mv[MB_MODE_COUNT];
  buf_2d* orig_pre = stackalloc buf_2d[2];
  int* cost_list = stackalloc int[5];
  VP9_COMMON* cm = &cpi->common;
  SPEED_FEATURES* sf = &cpi->sf;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  MB_MODE_INFO_EXT* mbmi_ext = x->mbmi_ext;
  segmentation* seg = &cm->seg;
  MV_REFERENCE_FRAME ref_frame; MV_REFERENCE_FRAME second_ref_frame = NO_REF_FRAME;
  MV_REFERENCE_FRAME best_ref_frame = NO_REF_FRAME;
  byte segment_id = (byte)(mi->segment_id);
  A3<buf_2d>* yv12_mb = stackalloc A3<buf_2d>[4];
  int64_t best_rd = INT64_MAX;
  A4<b_mode_info>* bsi = stackalloc A4<b_mode_info>[MAX_REF_FRAMES];
  int ref_frame_skip_mask = 0;
  int num_4x4_blocks_wide = num_4x4_blocks_wide_lookup[bsize];
  int num_4x4_blocks_high = num_4x4_blocks_high_lookup[bsize];
  int idx; int idy;

  x->skip_encode = ((((sf->skip_encode_frame) != 0) && x->q_index < QIDX_SKIP_THRESH) ? 1 : 0);
  ctx->pred_pixel_ready = 0;

  for (ref_frame = LAST_FRAME; ref_frame <= GOLDEN_FRAME; ++ref_frame) {
    YV12_BUFFER_CONFIG* yv12 = get_ref_frame_buffer(cpi, ref_frame);
    
    x->pred_mv_sad[ref_frame] = INT_MAX;

    if (((cpi->ref_frame_flags & ref_frame_to_flag(ref_frame)) != 0) &&
        (yv12 != null)) {
      int_mv* candidates = (int_mv*)addr(ref mbmi_ext->ref_mvs[ref_frame]);
      scale_factors* ref_sf = addr(ref cm->frame_refs[ref_frame - 1].sf);
      vp9_setup_pred_block(xd, (buf_2d*)&yv12_mb[ref_frame], yv12, mi_row, mi_col, ref_sf,
                           ref_sf);
      vp9_find_mv_refs(cm, xd, xd->mi[0], ref_frame, candidates, mi_row, mi_col,
                       mbmi_ext->mode_context);

      vp9_find_best_ref_mvs(xd, cm->allow_high_precision_mv, candidates,
                            &dummy_mv[0], &dummy_mv[1]);
    } else {
      ref_frame_skip_mask |= (1 << ref_frame);
    }
  }

  mi->sb_type = bsize;
  mi->tx_size = TX_4X4;
  mi->uv_mode = DC_PRED;
  mi->ref_frame[0] = LAST_FRAME;
  mi->ref_frame[1] = NO_REF_FRAME;
  mi->interp_filter =
      (byte)(cm->interp_filter == SWITCHABLE ? EIGHTTAP : cm->interp_filter);

  for (ref_frame = LAST_FRAME; ref_frame <= GOLDEN_FRAME; ++ref_frame) {
    int64_t this_rd = 0;
    int plane;

    if ((ref_frame_skip_mask & (1 << ref_frame)) != 0) continue;

    // TODO(jingning, agrange): Scaling reference frame not supported for
    // sub8x8 blocks. Is this supported now?
    if (ref_frame > INTRA_FRAME &&
        ((vp9_is_scaled(addr(ref cm->frame_refs[ref_frame - 1].sf))) != 0))
      continue;

    // If the segment reference frame feature is enabled....
    // then do nothing if the current ref frame is not allowed..
    if (((segfeature_active(seg, segment_id, SEG_LVL_REF_FRAME)) != 0) &&
        get_segdata(seg, segment_id, SEG_LVL_REF_FRAME) != (int)ref_frame)
      continue;

    mi->ref_frame[0] = ref_frame;
    x->skip = 0;
    set_ref_ptrs(cm, xd, ref_frame, second_ref_frame);

    // Select prediction reference frames.
    for (plane = 0; plane < MAX_MB_PLANE; plane++)
      xd->plane[plane].pre[0] = yv12_mb[ref_frame][plane];

    for (idy = 0; idy < 2; idy += num_4x4_blocks_high) {
      for (idx = 0; idx < 2; idx += num_4x4_blocks_wide) {
        
        int64_t b_best_rd = INT64_MAX;
        int i = idy * 2 + idx;
        PREDICTION_MODE this_mode;
        RD_COST this_rdc;
        uint var_y; uint sse_y;

        macroblock_plane* p = addr(ref x->plane[0]);
        macroblockd_plane* pd = addr(ref xd->plane[0]);

        buf_2d orig_src = p->src;
        buf_2d orig_dst = pd->dst;
        
        memcpy(orig_pre, (void*)addr(ref xd->plane[0].pre), ((nuint)(2 * sizeof(buf_2d))));

        // set buffer pointers for sub8x8 motion search.
        p->src.buf =
            &p->src.buf[vp9_raster_block_offset(BLOCK_8X8, i, p->src.stride)];
        pd->dst.buf =
            &pd->dst.buf[vp9_raster_block_offset(BLOCK_8X8, i, pd->dst.stride)];
        pd->pre[0].buf =
            &pd->pre[0]
                 .buf[vp9_raster_block_offset(BLOCK_8X8, i, pd->pre[0].stride)];

        b_mv[ZEROMV].as_int = 0;
        b_mv[NEWMV].as_int = INVALID_MV;
        vp9_append_sub8x8_mvs_for_idx(cm, xd, i, 0, mi_row, mi_col,
                                      &b_mv[NEARESTMV], &b_mv[NEARMV],
                                      mbmi_ext->mode_context);

        for (this_mode = NEARESTMV; this_mode <= NEWMV; ++this_mode) {
          int b_rate = 0;
          xd->mi[0]->bmi[i].as_mv[0].as_int = b_mv[this_mode].as_int;

          if (this_mode == NEWMV) {
            int step_param = cpi->sf.mv.fullpel_search_step_param;
            MV mvp_full;
            MV tmp_mv;
            
            MvLimits tmp_mv_limits = x->mv_limits;
            uint32_t dummy_dist;

            if (i == 0) {
              mvp_full.row = (short)(b_mv[NEARESTMV].as_mv.row >> 3);
              mvp_full.col = (short)(b_mv[NEARESTMV].as_mv.col >> 3);
            } else {
              mvp_full.row = (short)(xd->mi[0]->bmi[0].as_mv[0].as_mv.row >> 3);
              mvp_full.col = (short)(xd->mi[0]->bmi[0].as_mv[0].as_mv.col >> 3);
            }

            vp9_set_mv_search_range(&x->mv_limits,
                                    addr(ref mbmi_ext->ref_mvs[ref_frame][0].as_mv));

            vp9_full_pixel_search(
                cpi, x, bsize, &mvp_full, step_param, cpi->sf.mv.search_method,
                x->sadperbit4, cond_cost_list(cpi, cost_list),
                addr(ref mbmi_ext->ref_mvs[ref_frame][0].as_mv), &tmp_mv, INT_MAX, 0);

            x->mv_limits = tmp_mv_limits;

            // calculate the bit cost on motion vector
            mvp_full.row = (short)(tmp_mv.row * 8);
            mvp_full.col = (short)(tmp_mv.col * 8);

            b_rate += vp9_mv_bit_cost(
                &mvp_full, addr(ref mbmi_ext->ref_mvs[ref_frame][0].as_mv),
                x->nmvjointcost, x->mvcost, MV_COST_WEIGHT);

            b_rate += unchecked((int)(cpi->inter_mode_cost[x->mbmi_ext->mode_context[ref_frame]]
                                          [((NEWMV)-NEARESTMV)]));
            if (ROUND_POWER_OF_TWO(((int64_t)( b_rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( 0) << ( x->rddiv)) > b_best_rd) continue;

            cpi->find_fractional_mv_step(
                x, &tmp_mv, addr(ref mbmi_ext->ref_mvs[ref_frame][0].as_mv),
                cpi->common.allow_high_precision_mv, x->errorperbit,
                addr(ref cpi->fn_ptr[bsize]), cpi->sf.mv.subpel_force_stop,
                cpi->sf.mv.subpel_search_level, cond_cost_list(cpi, cost_list),
                x->nmvjointcost, x->mvcost, &dummy_dist,
                &x->pred_sse[ref_frame], null, 0, 0,
                cpi->sf.use_accurate_subpel_search);

            xd->mi[0]->bmi[i].as_mv[0].as_mv = tmp_mv;
          } else {
            b_rate += unchecked((int)(cpi->inter_mode_cost[x->mbmi_ext->mode_context[ref_frame]]
                                          [((this_mode)-NEARESTMV)]));
          }

            vp9_build_inter_predictor(
                pd->pre[0].buf, pd->pre[0].stride, pd->dst.buf, pd->dst.stride,
                addr(ref xd->mi[0]->bmi[i].as_mv[0].as_mv), &xd->block_refs[0]->sf,
                4 * num_4x4_blocks_wide, 4 * num_4x4_blocks_high, 0,
                vp9_filter_kernels[mi->interp_filter], MV_PRECISION_Q3,
                mi_col * MI_SIZE + 4 * (i & 0x01),
                mi_row * MI_SIZE + 4 * (i >> 1));

          model_rd_for_sb_y(cpi, bsize, x, xd, &this_rdc.rate, &this_rdc.dist,
                            &var_y, &sse_y, 0);

          this_rdc.rate += b_rate;
          this_rdc.rdcost =
              ROUND_POWER_OF_TWO(((int64_t)( this_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_rdc.dist) << ( x->rddiv));
          if (this_rdc.rdcost < b_best_rd) {
            b_best_rd = this_rdc.rdcost;
            bsi[ref_frame][i].as_mode = this_mode;
            bsi[ref_frame][i].as_mv[0].as_mv = xd->mi[0]->bmi[i].as_mv[0].as_mv;
          }
        }  // mode search

        // restore source and prediction buffer pointers.
        p->src = orig_src;
        pd->pre[0] = orig_pre[0];
        pd->dst = orig_dst;
        this_rd += b_best_rd;

        xd->mi[0]->bmi[i] = bsi[ref_frame][i];
        if (num_4x4_blocks_wide > 1) xd->mi[0]->bmi[i + 1] = xd->mi[0]->bmi[i];
        if (num_4x4_blocks_high > 1) xd->mi[0]->bmi[i + 2] = xd->mi[0]->bmi[i];
      }
    }  // loop through sub8x8 blocks

    if (this_rd < best_rd) {
      best_rd = this_rd;
      best_ref_frame = ref_frame;
    }
  }  // reference frames

  mi->tx_size = TX_4X4;
  mi->ref_frame[0] = best_ref_frame;
  for (idy = 0; idy < 2; idy += num_4x4_blocks_high) {
    for (idx = 0; idx < 2; idx += num_4x4_blocks_wide) {
      int block = idy * 2 + idx;
      xd->mi[0]->bmi[block] = bsi[best_ref_frame][block];
      if (num_4x4_blocks_wide > 1)
        xd->mi[0]->bmi[block + 1] = bsi[best_ref_frame][block];
      if (num_4x4_blocks_high > 1)
        xd->mi[0]->bmi[block + 2] = bsi[best_ref_frame][block];
    }
  }
  mi->mode = xd->mi[0]->bmi[3].as_mode;
  ctx->mic = *(xd->mi[0]);
  ctx->mbmi_ext = *x->mbmi_ext;
  ctx->skip_txfm[0] = SKIP_TXFM_NONE;
  ctx->skip = 0;
  // Dummy assignment for speed -5. No effect in speed -6.
  rd_cost->rdcost = best_rd;
}
}

internal unsafe struct PRED_BUFFER
{
    public uint8_t* data;
    public int stride;
    public int in_use;
}

internal unsafe struct BEST_PICKMODE
{
    public PRED_BUFFER* best_pred;
    public PREDICTION_MODE best_mode;
    public TX_SIZE best_tx_size;
    public TX_SIZE best_intra_tx_size;
    public MV_REFERENCE_FRAME best_ref_frame;
    public MV_REFERENCE_FRAME best_second_ref_frame;
    public uint8_t best_mode_skip_txfm;
    public INTERP_FILTER best_pred_filter;
}

internal unsafe struct estimate_block_intra_args
{
    public VP9_COMP* cpi;
    public MACROBLOCK* x;
    public PREDICTION_MODE mode;
    public int skippable;
    public RD_COST* rdc;
}

internal unsafe struct REF_MODE
{
    public MV_REFERENCE_FRAME ref_frame;
    public PREDICTION_MODE pred_mode;
}
