//-----------------------------------------------------------------------------
// Filename: vp9_rdopt.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_rdopt.h
//  - vp9/encoder/vp9_rdopt.c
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

internal static unsafe partial class vp9_rdopt
{
    // ---- vp9_rdopt.h ----

    // ---- vp9_rdopt.c ----

    private const int LAST_FRAME_MODE_MASK = ((1 << GOLDEN_FRAME) | (1 << ALTREF_FRAME) | (1 << INTRA_FRAME));
    private const int GOLDEN_FRAME_MODE_MASK = ((1 << LAST_FRAME) | (1 << ALTREF_FRAME) | (1 << INTRA_FRAME));
    private const int ALT_REF_MODE_MASK = ((1 << LAST_FRAME) | (1 << GOLDEN_FRAME) | (1 << INTRA_FRAME));

    private const int SECOND_REF_FRAME_MASK = ((1 << ALTREF_FRAME) | 0x01);

    private const int MIN_EARLY_TERM_INDEX = 3;
    private const int NEW_MV_DISCOUNT_FACTOR = 8;




    private const int LAST_NEW_MV_INDEX = 6;

    private static void swap_block_ptr(MACROBLOCK* x, PICK_MODE_CONTEXT* ctx, int m, int n, int min_plane, int max_plane)
    {
  int i;

  for (i = min_plane; i < max_plane; ++i) {
    macroblock_plane* p = addr(ref x->plane[i]);
    macroblockd_plane* pd = addr(ref x->e_mbd.plane[i]);

    p->coeff = ctx->coeff_pbuf[i][m];
    p->qcoeff = ctx->qcoeff_pbuf[i][m];
    pd->dqcoeff = ctx->dqcoeff_pbuf[i][m];
    p->eobs = ctx->eobs_pbuf[i][m];

    ctx->coeff_pbuf[i][m] = ctx->coeff_pbuf[i][n];
    ctx->qcoeff_pbuf[i][m] = ctx->qcoeff_pbuf[i][n];
    ctx->dqcoeff_pbuf[i][m] = ctx->dqcoeff_pbuf[i][n];
    ctx->eobs_pbuf[i][m] = ctx->eobs_pbuf[i][n];

    ctx->coeff_pbuf[i][n] = p->coeff;
    ctx->qcoeff_pbuf[i][n] = p->qcoeff;
    ctx->dqcoeff_pbuf[i][n] = pd->dqcoeff;
    ctx->eobs_pbuf[i][n] = p->eobs;
  }
}

    internal static int64_t vp9_block_error_c(tran_low_t* coeff, tran_low_t* dqcoeff, intptr_t block_size, int64_t* ssz)
    {
  int i;
  int64_t error = 0; int64_t sqcoeff = 0;

  for (i = 0; i < block_size; i++) {
    int diff = coeff[i] - dqcoeff[i];
    error += diff * diff;
    sqcoeff += coeff[i] * coeff[i];
  }

  *ssz = sqcoeff;
  return error;
}

    internal static int64_t vp9_block_error_fp_c(tran_low_t* coeff, tran_low_t* dqcoeff, int block_size)
    {
  int i;
  int64_t error = 0;

  for (i = 0; i < block_size; i++) {
    int diff = coeff[i] - dqcoeff[i];
    error += diff * diff;
  }

  return error;
}

    /* The trailing '0' is a terminator which is used inside cost_coeffs() to
     * decide whether to include cost of a trailing EOB node or not (i.e. we
     * can skip this if the last coefficient in this transform block, e.g. the
     * 16th coefficient in a 4x4 block or the 64th coefficient in a 8x8 block,
     * were non-zero). */
    private static readonly A8<int16_t>* band_counts = Tab.Make<A8<int16_t>, short>(
        1, 2, 3, 4, 3, 16-13, 0, 0, 1, 2, 3, 4, 11, 64-21, 0, 0,
        1, 2, 3, 4, 11, 256-21, 0, 0, 1, 2, 3, 4, 11, 1024-21, 0, 0);
    private static int cost_coeffs(MACROBLOCK* x, int plane, int block, TX_SIZE tx_size, int pt, int16_t* scan, int16_t* nb, int use_fast_coef_costing)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  macroblock_plane* p = addr(ref x->plane[plane]);
  PLANE_TYPE type = get_plane_type(plane);
  int16_t* band_count = addr(ref band_counts[tx_size][1]);
  int eob = p->eobs[block];
  tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
  A2<A6<A12<uint>>>* token_costs = (A2<A6<A12<uint>>>*)addr(ref x->token_costs[tx_size][type][is_inter_block(mi)]);
  uint8_t* token_cache = stackalloc uint8_t[32*32];
  int cost;
  uint16_t* cat6_high_cost = vp9_get_high_cost_table(8);

  // Check for consistency of tx_size with mode info
  Debug.Assert(type == PLANE_TYPE_Y
             ? mi->tx_size == tx_size
             : get_uv_tx_size(mi, addr(ref xd->plane[plane])) == tx_size);

  if (eob == 0) {
    // single eob token
    cost = (int)token_costs[0][0][pt][EOB_TOKEN];
  } else {
    if (use_fast_coef_costing != 0) {
      int band_left = *band_count++;
      int c;

      // dc token
      int v = qcoeff[0];
      int16_t prev_t;
      cost = vp9_get_token_cost(v, &prev_t, cat6_high_cost);
      cost += unchecked((int)((*token_costs)[0][pt][prev_t]));

      token_cache[0] = vp9_pt_energy_class[prev_t];
      ++token_costs;

      // ac tokens
      for (c = 1; c < eob; c++) {
        int rc = scan[c];
        int16_t t;

        v = qcoeff[rc];
        cost += vp9_get_token_cost(v, &t, cat6_high_cost);
        cost += unchecked((int)((*token_costs)[((prev_t == 0) ? 1 : 0)][((prev_t == 0) ? 1 : 0)][t]));
        prev_t = t;
        if ((--band_left) == 0) {
          band_left = *band_count++;
          ++token_costs;
        }
      }

      // eob token
      if (band_left != 0) cost += unchecked((int)((*token_costs)[0][((prev_t == 0) ? 1 : 0)][EOB_TOKEN]));

    } else {  // !use_fast_coef_costing
      int band_left = *band_count++;
      int c;

      // dc token
      int v = qcoeff[0];
      int16_t tok;
      A6<A12<uint>>* tok_cost_ptr;
      cost = vp9_get_token_cost(v, &tok, cat6_high_cost);
      cost += unchecked((int)((*token_costs)[0][pt][tok]));

      token_cache[0] = vp9_pt_energy_class[tok];
      ++token_costs;

      tok_cost_ptr = addr(ref (*token_costs)[((tok == 0) ? 1 : 0)]);

      // ac tokens
      for (c = 1; c < eob; c++) {
        int rc = scan[c];

        v = qcoeff[rc];
        cost += vp9_get_token_cost(v, &tok, cat6_high_cost);
        pt = get_coef_context(nb, token_cache, c);
        cost += unchecked((int)((*tok_cost_ptr)[pt][tok]));
        token_cache[rc] = vp9_pt_energy_class[tok];
        if ((--band_left) == 0) {
          band_left = *band_count++;
          ++token_costs;
        }
        tok_cost_ptr = addr(ref (*token_costs)[((tok == 0) ? 1 : 0)]);
      }

      // eob token
      if (band_left != 0) {
        pt = get_coef_context(nb, token_cache, c);
        cost += unchecked((int)((*token_costs)[0][pt][EOB_TOKEN]));
      }
    }
  }

  return cost;
}

    // Copy all visible 4x4s in the transform block.
    private static void copy_block_visible(MACROBLOCKD* xd, macroblockd_plane* pd, uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int blk_row, int blk_col, BLOCK_SIZE plane_bsize, BLOCK_SIZE tx_bsize)
    {
  int plane_4x4_w = num_4x4_blocks_wide_lookup[plane_bsize];
  int plane_4x4_h = num_4x4_blocks_high_lookup[plane_bsize];
  int tx_4x4_w = num_4x4_blocks_wide_lookup[tx_bsize];
  int tx_4x4_h = num_4x4_blocks_high_lookup[tx_bsize];
  int b4x4s_to_right_edge = num_4x4_to_edge(plane_4x4_w, xd->mb_to_right_edge,
                                            pd->subsampling_x, blk_col);
  int b4x4s_to_bottom_edge = num_4x4_to_edge(plane_4x4_h, xd->mb_to_bottom_edge,
                                             pd->subsampling_y, blk_row);
  int is_highbd = xd->cur_buf->flags & YV12_FLAG_HIGHBITDEPTH;
  if (tx_bsize == BLOCK_4X4 ||
      (b4x4s_to_right_edge >= tx_4x4_w && b4x4s_to_bottom_edge >= tx_4x4_h)) {
    int w = tx_4x4_w << 2;
    int h = tx_4x4_h << 2;
      vpx_convolve_copy_simd(src, src_stride, dst, dst_stride, null, 0, 0, 0, 0, w,
                        h);
  } else {
    int r; int c;
    int max_r = VPXMIN(b4x4s_to_bottom_edge, tx_4x4_h);
    int max_c = VPXMIN(b4x4s_to_right_edge, tx_4x4_w);
    // if we are in the unrestricted motion border.
    for (r = 0; r < max_r; ++r) {
      // Skip visiting the sub blocks that are wholly within the UMV.
      for (c = 0; c < max_c; ++c) {
        uint8_t* src_ptr = src + r * src_stride * 4 + c * 4;
        uint8_t* dst_ptr = dst + r * dst_stride * 4 + c * 4;
          vpx_convolve_copy_simd(src_ptr, src_stride, dst_ptr, dst_stride, null, 0,
                            0, 0, 0, 4, 4);
      }
    }
  }
  _ = is_highbd;
}

    // Compute the pixel domain sum square error on all visible 4x4s in the
    // transform block.
    private static uint pixel_sse(VP9_COMP* cpi, MACROBLOCKD* xd, macroblockd_plane* pd, uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int blk_row, int blk_col, BLOCK_SIZE plane_bsize, BLOCK_SIZE tx_bsize)
    {
  uint sse = 0;
  int plane_4x4_w = num_4x4_blocks_wide_lookup[plane_bsize];
  int plane_4x4_h = num_4x4_blocks_high_lookup[plane_bsize];
  int tx_4x4_w = num_4x4_blocks_wide_lookup[tx_bsize];
  int tx_4x4_h = num_4x4_blocks_high_lookup[tx_bsize];
  int b4x4s_to_right_edge = num_4x4_to_edge(plane_4x4_w, xd->mb_to_right_edge,
                                            pd->subsampling_x, blk_col);
  int b4x4s_to_bottom_edge = num_4x4_to_edge(plane_4x4_h, xd->mb_to_bottom_edge,
                                             pd->subsampling_y, blk_row);
  if (tx_bsize == BLOCK_4X4 ||
      (b4x4s_to_right_edge >= tx_4x4_w && b4x4s_to_bottom_edge >= tx_4x4_h)) {
    cpi->fn_ptr[tx_bsize].vf(src, src_stride, dst, dst_stride, &sse);
  } else {
    vpx_variance_fn_t vf_4x4 = cpi->fn_ptr[BLOCK_4X4].vf;
    int r; int c;
    uint this_sse = 0;
    int max_r = VPXMIN(b4x4s_to_bottom_edge, tx_4x4_h);
    int max_c = VPXMIN(b4x4s_to_right_edge, tx_4x4_w);
    sse = 0;
    // if we are in the unrestricted motion border.
    for (r = 0; r < max_r; ++r) {
      // Skip visiting the sub blocks that are wholly within the UMV.
      for (c = 0; c < max_c; ++c) {
        vf_4x4(src + r * src_stride * 4 + c * 4, src_stride,
               dst + r * dst_stride * 4 + c * 4, dst_stride, &this_sse);
        sse += this_sse;
      }
    }
  }
  return sse;
}

    private static void dist_block(VP9_COMP* cpi, MACROBLOCK* x, int plane, BLOCK_SIZE plane_bsize, int block, int blk_row, int blk_col, TX_SIZE tx_size, int64_t* out_dist, int64_t* out_sse, buf_2d* out_recon, int sse_calc_done)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  int eob = p->eobs[block];

  if ((out_recon == null) && ((x->block_tx_domain) != 0) && (eob != 0)) {
    int ss_txfrm_size = tx_size << 1;
    int64_t this_sse;
    int shift = tx_size == TX_32X32 ? 0 : 2;
    tran_low_t* coeff = ((p->coeff) + ( block)*16);
    tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
    *out_dist =
        vp9_block_error_simd(coeff, dqcoeff, 16 << ss_txfrm_size, &this_sse) >>
        shift;
    *out_sse = this_sse >> shift;

    if (((x->skip_encode) != 0) && ((is_inter_block(xd->mi[0])) == 0)) {
      // TODO(jingning): tune the model to better capture the distortion.
      int64_t mean_quant_error = (pd->dequant[1] * pd->dequant[1] * (1 << ss_txfrm_size)) >>
          (shift + 2);
      *out_dist += (mean_quant_error >> 4);
      *out_sse += mean_quant_error;
    }
  } else {
    BLOCK_SIZE tx_bsize = txsize_to_bsize[tx_size];
    int bs = 4 * num_4x4_blocks_wide_lookup[tx_bsize];
    int src_stride = p->src.stride;
    int dst_stride = pd->dst.stride;
    int src_idx = 4 * (blk_row * src_stride + blk_col);
    int dst_idx = 4 * (blk_row * dst_stride + blk_col);
    uint8_t* src = &p->src.buf[src_idx];
    uint8_t* dst = &pd->dst.buf[dst_idx];
    uint8_t* out_recon_ptr = null;

    tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
    uint tmp;

    if (sse_calc_done != 0) {
      tmp = (uint)(*out_sse);
    } else {
      tmp = pixel_sse(cpi, xd, pd, src, src_stride, dst, dst_stride, blk_row,
                      blk_col, plane_bsize, tx_bsize);
    }
    *out_sse = (int64_t)tmp * 16;
    if (out_recon != null) {
      int out_recon_idx = 4 * (blk_row * out_recon->stride + blk_col);
      out_recon_ptr = &out_recon->buf[out_recon_idx];
      copy_block_visible(xd, pd, dst, dst_stride, out_recon_ptr,
                         out_recon->stride, blk_row, blk_col, plane_bsize,
                         tx_bsize);
    }

    if (eob != 0) {
      uint8_t* recon = stackalloc uint8_t[1024];

        vpx_convolve_copy_simd(dst, dst_stride, recon, 32, null, 0, 0, 0, 0, bs, bs);
        switch (tx_size) {
          case TX_32X32: vp9_idct32x32_add(dqcoeff, recon, 32, eob); break;
          case TX_16X16: vp9_idct16x16_add(dqcoeff, recon, 32, eob); break;
          case TX_8X8: vp9_idct8x8_add(dqcoeff, recon, 32, eob); break;
          default:
            Debug.Assert(tx_size == TX_4X4);
            // this is like vp9_short_idct4x4 but has a special case around
            // eob<=1, which is significant (not just an optimization) for
            // the lossless case.
            x->inv_txfm_add(dqcoeff, recon, 32, eob);
            break;
        }

      tmp = pixel_sse(cpi, xd, pd, src, src_stride, recon, 32, blk_row, blk_col,
                      plane_bsize, tx_bsize);
      if (out_recon != null) {
        copy_block_visible(xd, pd, recon, 32, out_recon_ptr, out_recon->stride,
                           blk_row, blk_col, plane_bsize, tx_bsize);
      }
    }

    *out_dist = (int64_t)tmp * 16;
  }
}

    private static int rate_block(int plane, int block, TX_SIZE tx_size, int coeff_ctx, rdcost_block_args* args)
    {
  return cost_coeffs(args->x, plane, block, tx_size, coeff_ctx, args->so->scan,
                     args->so->neighbors, args->use_fast_coef_costing);
}

    private static void block_rd_txfm(int plane, int block, int blk_row, int blk_col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size, void* arg)
    {
  rdcost_block_args* args = (rdcost_block_args*)arg;
  MACROBLOCK* x = args->x;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  int64_t rd1; int64_t rd2; int64_t rd;
  int rate;
  int64_t dist = INT64_MAX;
  int64_t sse = INT64_MAX;
  int coeff_ctx = combine_entropy_contexts(args->t_left[blk_row], args->t_above[blk_col]);
  buf_2d* recon = args->this_recon;
  BLOCK_SIZE tx_bsize = txsize_to_bsize[tx_size];
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  int dst_stride = pd->dst.stride;
  uint8_t* dst = &pd->dst.buf[4 * (blk_row * dst_stride + blk_col)];
  int enable_trellis_opt = args->cpi->sf.trellis_opt_tx_rd.method;
  double trellis_opt_thresh = args->cpi->sf.trellis_opt_tx_rd.thresh;
  int sse_calc_done = 0;
  encode_b_args encode_b_arg = new encode_b_args { x = x, enable_trellis_opt = enable_trellis_opt, trellis_opt_thresh = trellis_opt_thresh, sse_calc_done = &sse_calc_done, sse = &sse, ta = args->t_above, tl = args->t_left, skip = &mi->skip };

  if ((args->exit_early) != 0) return;

  if ((is_inter_block(mi)) == 0) {
    vp9_encode_block_intra(plane, block, blk_row, blk_col, plane_bsize, tx_size,
                           &encode_b_arg);
    if (recon != null) {
      uint8_t* rec_ptr = &recon->buf[4 * (blk_row * recon->stride + blk_col)];
      copy_block_visible(xd, pd, dst, dst_stride, rec_ptr, recon->stride,
                         blk_row, blk_col, plane_bsize, tx_bsize);
    }
    if ((x->block_tx_domain) != 0) {
      dist_block(args->cpi, x, plane, plane_bsize, block, blk_row, blk_col,
                 tx_size, &dist, &sse, /*out_recon=*/null, sse_calc_done);
    } else {
      macroblock_plane* p = addr(ref x->plane[plane]);
      int src_stride = p->src.stride;
      uint8_t* src = &p->src.buf[4 * (blk_row * src_stride + blk_col)];
      uint tmp;
      if (sse_calc_done == 0) {
        int diff_stride = 4 * num_4x4_blocks_wide_lookup[plane_bsize];
        int16_t* diff = &p->src_diff[4 * (blk_row * diff_stride + blk_col)];
        int visible_width; int visible_height;
        sse = sum_squares_visible(xd, pd, diff, diff_stride, blk_row, blk_col,
                                  plane_bsize, tx_bsize, &visible_width,
                                  &visible_height);
      }
      sse = sse * 16;
      tmp = pixel_sse(args->cpi, xd, pd, src, src_stride, dst, dst_stride,
                      blk_row, blk_col, plane_bsize, tx_bsize);
      dist = (int64_t)tmp * 16;
    }
  } else {
    int skip_txfm_flag = SKIP_TXFM_NONE;
    if (max_txsize_lookup[plane_bsize] == tx_size)
      skip_txfm_flag = x->skip_txfm[(plane << 2) + (block >> (tx_size << 1))];

    // This reduces the risk of bad perceptual quality due to bad prediction.
    // We always force the encoder to perform transform and quantization.
    if (((args->cpi->sf.allow_skip_txfm_ac_dc) == 0) &&
        skip_txfm_flag == SKIP_TXFM_AC_DC) {
      skip_txfm_flag = SKIP_TXFM_NONE;
    }

    if (skip_txfm_flag == SKIP_TXFM_NONE ||
        ((recon != null) && skip_txfm_flag == SKIP_TXFM_AC_ONLY)) {
      macroblock_plane* p = addr(ref x->plane[plane]);
      int diff_stride = 4 * num_4x4_blocks_wide_lookup[plane_bsize];
      int16_t* diff = &p->src_diff[4 * (blk_row * diff_stride + blk_col)];
      int use_trellis_opt = do_trellis_opt(pd, diff, diff_stride, blk_row, blk_col, plane_bsize,
                         tx_size, &encode_b_arg);
      // full forward transform and quantization
      vp9_xform_quant(x, plane, block, blk_row, blk_col, plane_bsize, tx_size);
      if (use_trellis_opt != 0) vp9_optimize_b(x, plane, block, tx_size, coeff_ctx);
      dist_block(args->cpi, x, plane, plane_bsize, block, blk_row, blk_col,
                 tx_size, &dist, &sse, recon, sse_calc_done);
    } else if (skip_txfm_flag == SKIP_TXFM_AC_ONLY) {
      // compute DC coefficient
      tran_low_t* coeff = ((x->plane[plane].coeff) + ( block)*16);
      tran_low_t* dqcoeff = ((xd->plane[plane].dqcoeff) + ( block)*16);
      vp9_xform_quant_dc(x, plane, block, blk_row, blk_col, plane_bsize,
                         tx_size);
      sse = x->bsse[(plane << 2) + (block >> (tx_size << 1))] << 4;
      dist = sse;
      if ((x->plane[plane].eobs[block]) != 0) {
        int64_t orig_sse = (int64_t)coeff[0] * coeff[0];
        int64_t resd_sse = coeff[0] - dqcoeff[0];
        int64_t dc_correct = orig_sse - resd_sse * resd_sse;
        if (tx_size != TX_32X32) dc_correct >>= 2;

        dist = VPXMAX(0, sse - dc_correct);
      }
    } else {
      Debug.Assert(false, "allow_skip_txfm_ac_dc does not allow SKIP_TXFM_AC_DC.");
    }
  }

  rd = ROUND_POWER_OF_TWO(((int64_t)( 0)), VP9_PROB_COST_SHIFT) + (( dist) << ( x->rddiv));
  if (args->this_rd + rd > args->best_rd) {
    args->exit_early = 1;
    return;
  }

  rate = rate_block(plane, block, tx_size, coeff_ctx, args);
  args->t_above[blk_col] = (byte)((x->plane[plane].eobs[block] > 0) ? 1 : 0);
  args->t_left[blk_row] = (byte)((x->plane[plane].eobs[block] > 0) ? 1 : 0);
  rd1 = ROUND_POWER_OF_TWO(((int64_t)( rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( dist) << ( x->rddiv));
  rd2 = ROUND_POWER_OF_TWO(((int64_t)( 0)), VP9_PROB_COST_SHIFT) + (( sse) << ( x->rddiv));

  // TODO(jingning): temporarily enabled only for luma component
  rd = VPXMIN(rd1, rd2);
  if (plane == 0) {
    x->zcoeff_blk[tx_size][block] =
        (byte)((((x->plane[plane].eobs[block]) == 0) ||
        (x->sharpness == 0 && rd1 > rd2 && ((xd->lossless) == 0))) ? 1 : 0);
    x->sum_y_eobs[tx_size] += x->plane[plane].eobs[block];
  }

  args->this_rate += rate;
  args->this_dist += dist;
  args->this_sse += sse;
  args->this_rd += rd;

  if (args->this_rd > args->best_rd) {
    args->exit_early = 1;
    return;
  }

  args->skippable &= unchecked((byte)(((x->plane[plane].eobs[block]) == 0) ? 1 : 0));
}

    private static void txfm_rd_in_plane(VP9_COMP* cpi, MACROBLOCK* x, int* rate, int64_t* distortion, int* skippable, int64_t* sse, int64_t ref_best_rd, int plane, BLOCK_SIZE bsize, TX_SIZE tx_size, int use_fast_coef_costing, buf_2d* recon)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  rdcost_block_args args; Unsafe.SkipInit(out args);
  vp9_zero(ref args);
  args.cpi = cpi;
  args.x = x;
  args.best_rd = ref_best_rd;
  args.use_fast_coef_costing = use_fast_coef_costing;
  args.skippable = 1;
  args.this_recon = recon;

  if (plane == 0) xd->mi[0]->tx_size = tx_size;

  vp9_get_entropy_contexts(bsize, tx_size, pd, args.t_above, args.t_left);

  args.so = get_scan(xd, tx_size, get_plane_type(plane), 0);

  vp9_foreach_transformed_block_in_plane(xd, bsize, plane, &block_rd_txfm,
                                         &args);
  if (args.exit_early != 0) {
    *rate = INT_MAX;
    *distortion = INT64_MAX;
    *sse = INT64_MAX;
    *skippable = 0;
  } else {
    *distortion = args.this_dist;
    *rate = args.this_rate;
    *sse = args.this_sse;
    *skippable = args.skippable;
  }
}

    private static void choose_largest_tx_size(VP9_COMP* cpi, MACROBLOCK* x, int* rate, int64_t* distortion, int* skip, int64_t* sse, int64_t ref_best_rd, BLOCK_SIZE bs, buf_2d* recon)
    {
  TX_SIZE max_tx_size = max_txsize_lookup[bs];
  VP9_COMMON* cm = &cpi->common;
  TX_SIZE largest_tx_size = tx_mode_to_biggest_tx_size[cm->tx_mode];
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];

  mi->tx_size = (byte)(VPXMIN(max_tx_size, largest_tx_size));

  txfm_rd_in_plane(cpi, x, rate, distortion, skip, sse, ref_best_rd, 0, bs,
                   mi->tx_size, cpi->sf.use_fast_coef_costing, recon);
}

    private static void choose_tx_size_from_rd(VP9_COMP* cpi, MACROBLOCK* x, int* rate, int64_t* distortion, int* skip, int64_t* psse, int64_t ref_best_rd, BLOCK_SIZE bs, buf_2d* recon)
    {
  TX_SIZE max_tx_size = max_txsize_lookup[bs];
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  vpx_prob skip_prob = vp9_get_skip_prob(cm, xd);
  A2<int>* r = stackalloc A2<int>[TX_SIZES]; int* s = stackalloc int[TX_SIZES];
  int64_t* d = stackalloc int64_t[TX_SIZES]; int64_t* sse = stackalloc int64_t[TX_SIZES];
  int64_t* rd__flat = stackalloc int64_t[8] { INT64_MAX, INT64_MAX, INT64_MAX, INT64_MAX, INT64_MAX, INT64_MAX, INT64_MAX, INT64_MAX }; A2<int64_t>* rd = (A2<int64_t>*)rd__flat;
  int n;
  int s0; int s1;
  int64_t best_rd = ref_best_rd;
  TX_SIZE best_tx = max_tx_size;
  int start_tx; int end_tx;
  int tx_size_ctx = get_tx_size_context(xd);
  A4096<uint8_t>* recon_buf = stackalloc A4096<uint8_t>[TX_SIZES];

  Debug.Assert(skip_prob > 0);
  s0 = (vp9_prob_cost[(( 0) != 0) ? 256 - (skip_prob) : (skip_prob)]);
  s1 = (vp9_prob_cost[(( 1) != 0) ? 256 - (skip_prob) : (skip_prob)]);

  if (cm->tx_mode == TX_MODE_SELECT) {
    start_tx = max_tx_size;
    end_tx = VPXMAX(start_tx - cpi->sf.tx_size_search_depth, 0);
    if (bs > BLOCK_32X32) end_tx = VPXMIN(end_tx + 1, start_tx);
  } else {
    TX_SIZE chosen_tx_size = (byte)(VPXMIN(max_tx_size, tx_mode_to_biggest_tx_size[cm->tx_mode]));
    start_tx = chosen_tx_size;
    end_tx = chosen_tx_size;
  }

  for (n = start_tx; n >= end_tx; n--) {
    int r_tx_size = cpi->tx_size_cost[max_tx_size - 1][tx_size_ctx][n];
    if (recon != null) {
      buf_2d this_recon;
      this_recon.buf = (byte*)&recon_buf[n];
      this_recon.stride = recon->stride;
      txfm_rd_in_plane(cpi, x, addr(ref r[n][0]), &d[n], &s[n], &sse[n], best_rd, 0, bs,
                       (byte)n, cpi->sf.use_fast_coef_costing, &this_recon);
    } else {
      txfm_rd_in_plane(cpi, x, addr(ref r[n][0]), &d[n], &s[n], &sse[n], best_rd, 0, bs,
                       (byte)n, cpi->sf.use_fast_coef_costing, null);
    }
    r[n][1] = r[n][0];
    if (r[n][0] < INT_MAX) {
      r[n][1] += r_tx_size;
    }
    if (d[n] == INT64_MAX || r[n][0] == INT_MAX) {
      rd[n][0] = rd[n][1] = INT64_MAX;
    } else if (s[n] != 0) {
      if ((is_inter_block(mi)) != 0) {
        rd[n][0] = rd[n][1] = ROUND_POWER_OF_TWO(((int64_t)( s1)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( sse[n]) << ( x->rddiv));
        r[n][1] -= r_tx_size;
      } else {
        rd[n][0] = ROUND_POWER_OF_TWO(((int64_t)( s1)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( sse[n]) << ( x->rddiv));
        rd[n][1] = ROUND_POWER_OF_TWO(((int64_t)( s1 + r_tx_size)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( sse[n]) << ( x->rddiv));
      }
    } else {
      rd[n][0] = ROUND_POWER_OF_TWO(((int64_t)( r[n][0] + s0)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( d[n]) << ( x->rddiv));
      rd[n][1] = ROUND_POWER_OF_TWO(((int64_t)( r[n][1] + s0)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( d[n]) << ( x->rddiv));
    }

    if (((is_inter_block(mi)) != 0) && ((xd->lossless) == 0) && (s[n] == 0) && sse[n] != INT64_MAX) {
      rd[n][0] = VPXMIN(rd[n][0], ROUND_POWER_OF_TWO(((int64_t)( s1)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( sse[n]) << ( x->rddiv)));
      rd[n][1] = VPXMIN(rd[n][1], ROUND_POWER_OF_TWO(((int64_t)( s1)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( sse[n]) << ( x->rddiv)));
    }

    // Early termination in transform size search.
    if (((cpi->sf.tx_size_search_breakout) != 0) &&
        (rd[n][1] == INT64_MAX ||
         (n < (int)max_tx_size && rd[n][1] > rd[n + 1][1]) || s[n] == 1))
      break;

    if (rd[n][1] < best_rd) {
      best_tx = (byte)n;
      best_rd = rd[n][1];
    }
  }
  mi->tx_size = best_tx;

  *distortion = d[mi->tx_size];
  *rate = r[mi->tx_size][((cm->tx_mode == TX_MODE_SELECT) ? 1 : 0)];
  *skip = s[mi->tx_size];
  *psse = sse[mi->tx_size];
  if (recon != null) {
      memcpy(recon->buf, (void*)&recon_buf[mi->tx_size], 64 * 64);
  }
}

    private static void super_block_yrd(VP9_COMP* cpi, MACROBLOCK* x, int* rate, int64_t* distortion, int* skip, int64_t* psse, BLOCK_SIZE bs, int64_t ref_best_rd, buf_2d* recon)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  int64_t sse;
  int64_t* ret_sse = (psse != null) ? psse : &sse;

  Debug.Assert(bs == xd->mi[0]->sb_type);

  if (cpi->sf.tx_size_search_method == USE_LARGESTALL || ((xd->lossless) != 0)) {
    choose_largest_tx_size(cpi, x, rate, distortion, skip, ret_sse, ref_best_rd,
                           bs, recon);
  } else {
    choose_tx_size_from_rd(cpi, x, rate, distortion, skip, ret_sse, ref_best_rd,
                           bs, recon);
  }
}

    private static int conditional_skipintra(PREDICTION_MODE mode, PREDICTION_MODE best_intra_mode)
    {
  if (mode == D117_PRED && best_intra_mode != V_PRED &&
      best_intra_mode != D135_PRED)
    return 1;
  if (mode == D63_PRED && best_intra_mode != V_PRED &&
      best_intra_mode != D45_PRED)
    return 1;
  if (mode == D207_PRED && best_intra_mode != H_PRED &&
      best_intra_mode != D45_PRED)
    return 1;
  if (mode == D153_PRED && best_intra_mode != H_PRED &&
      best_intra_mode != D135_PRED)
    return 1;
  return 0;
}

    private static int64_t rd_pick_intra4x4block(VP9_COMP* cpi, MACROBLOCK* x, int row, int col, PREDICTION_MODE* best_mode, int* bmode_costs, ENTROPY_CONTEXT* a, ENTROPY_CONTEXT* l, int* bestrate, int* bestratey, int64_t* bestdistortion, BLOCK_SIZE bsize, int64_t rd_thresh)
    {
  PREDICTION_MODE mode;
  MACROBLOCKD* xd = &x->e_mbd;
  int64_t best_rd = rd_thresh;
  macroblock_plane* p = addr(ref x->plane[0]);
  macroblockd_plane* pd = addr(ref xd->plane[0]);
  int src_stride = p->src.stride;
  int dst_stride = pd->dst.stride;
  uint8_t* src_init = &p->src.buf[row * 4 * src_stride + col * 4];
  uint8_t* dst_init = &pd->dst.buf[row * 4 * src_stride + col * 4];
  ENTROPY_CONTEXT* ta = stackalloc ENTROPY_CONTEXT[2]; ENTROPY_CONTEXT* tempa = stackalloc ENTROPY_CONTEXT[2];
  ENTROPY_CONTEXT* tl = stackalloc ENTROPY_CONTEXT[2]; ENTROPY_CONTEXT* templ = stackalloc ENTROPY_CONTEXT[2];
  int num_4x4_blocks_wide = num_4x4_blocks_wide_lookup[bsize];
  int num_4x4_blocks_high = num_4x4_blocks_high_lookup[bsize];
  int idx; int idy;
  uint8_t* best_dst = stackalloc uint8_t[8*8];
  memcpy(ta, a, num_4x4_blocks_wide * sizeof(ENTROPY_CONTEXT));
  memcpy(tl, l, num_4x4_blocks_high * sizeof(ENTROPY_CONTEXT));

  xd->mi[0]->tx_size = TX_4X4;

  Debug.Assert((x->skip_block) == 0);

  for (mode = DC_PRED; mode <= TM_PRED; ++mode) {
    int64_t this_rd;
    int ratey = 0;
    int64_t distortion = 0;
    int rate = bmode_costs[mode];

    if ((cpi->sf.intra_y_mode_mask[TX_4X4] & (1 << mode)) == 0) continue;

    // Only do the oblique modes if the best so far is
    // one of the neighboring directional modes
    if ((cpi->sf.mode_search_skip_flags & FLAG_SKIP_INTRA_DIRMISMATCH) != 0) {
      if ((conditional_skipintra(mode, *best_mode)) != 0) continue;
    }

    memcpy(tempa, ta, num_4x4_blocks_wide * sizeof(ENTROPY_CONTEXT));
    memcpy(templ, tl, num_4x4_blocks_high * sizeof(ENTROPY_CONTEXT));

    for (idy = 0; idy < num_4x4_blocks_high; ++idy) {
      for (idx = 0; idx < num_4x4_blocks_wide; ++idx) {
        int block = (row + idy) * 2 + (col + idx);
        uint8_t* src = &src_init[idx * 4 + idy * 4 * src_stride];
        uint8_t* dst = &dst_init[idx * 4 + idy * 4 * dst_stride];
        int16_t* src_diff = vp9_raster_block_offset_int16(BLOCK_8X8, block, p->src_diff);
        tran_low_t* coeff = ((p->coeff) + ( block)*16);
        tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
        tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
        uint16_t* eob = &p->eobs[block];
        xd->mi[0]->bmi[block].as_mode = mode;
        vp9_predict_intra_block(xd, 1, TX_4X4, mode, ((x->skip_encode) != 0) ? src : dst,
                                ((x->skip_encode) != 0) ? src_stride : dst_stride, dst,
                                dst_stride, col + idx, row + idy, 0);
        vpx_subtract_block_simd(4, 4, src_diff, 8, src, src_stride, dst, dst_stride);

        if ((xd->lossless) != 0) {
          ScanOrder* so = &vp9_default_scan_orders[TX_4X4];
          int coeff_ctx = combine_entropy_contexts(tempa[idx], templ[idy]);
          vp9_fwht4x4_c(src_diff, coeff, 8);
          vpx_quantize_b_simd(coeff, 4 * 4, p, qcoeff, dqcoeff, pd->dequant, eob,
                         so);
          ratey += cost_coeffs(x, 0, block, TX_4X4, coeff_ctx, so->scan,
                               so->neighbors, cpi->sf.use_fast_coef_costing);
          tempa[idx] = templ[idy] = (byte)((x->plane[0].eobs[block] > 0) ? 1 : 0);
          if (ROUND_POWER_OF_TWO(((int64_t)( ratey)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( distortion) << ( x->rddiv)) >= best_rd)
            goto next;
          vp9_iwht4x4_add(((pd->dqcoeff) + ( block)*16), dst, dst_stride,
                          p->eobs[block]);
        } else {
          int64_t unused;
          TX_TYPE tx_type = get_tx_type_4x4(PLANE_TYPE_Y, xd, block);
          ScanOrder* so = addr(ref vp9_scan_orders[TX_4X4][tx_type]);
          int coeff_ctx = combine_entropy_contexts(tempa[idx], templ[idy]);
          vp9_fht4x4_simd(src_diff, coeff, 8, tx_type);
          vpx_quantize_b_simd(coeff, 4 * 4, p, qcoeff, dqcoeff, pd->dequant, eob,
                         so);
          ratey += cost_coeffs(x, 0, block, TX_4X4, coeff_ctx, so->scan,
                               so->neighbors, cpi->sf.use_fast_coef_costing);
          tempa[idx] = templ[idy] = (byte)((x->plane[0].eobs[block] > 0) ? 1 : 0);
          distortion += vp9_block_error_simd(coeff, ((pd->dqcoeff) + ( block)*16),
                                        16, &unused) >>
                        2;
          if (ROUND_POWER_OF_TWO(((int64_t)( ratey)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( distortion) << ( x->rddiv)) >= best_rd)
            goto next;
          vp9_iht4x4_add(tx_type, ((pd->dqcoeff) + ( block)*16), dst,
                         dst_stride, p->eobs[block]);
        }
      }
    }

    rate += ratey;
    this_rd = ROUND_POWER_OF_TWO(((int64_t)( rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( distortion) << ( x->rddiv));

    if (this_rd < best_rd) {
      *bestrate = rate;
      *bestratey = ratey;
      *bestdistortion = distortion;
      best_rd = this_rd;
      *best_mode = mode;
      memcpy(a, tempa, num_4x4_blocks_wide * sizeof(ENTROPY_CONTEXT));
      memcpy(l, templ, num_4x4_blocks_high * sizeof(ENTROPY_CONTEXT));
      for (idy = 0; idy < num_4x4_blocks_high * 4; ++idy)
        memcpy(best_dst + idy * 8, dst_init + idy * dst_stride,
               num_4x4_blocks_wide * 4);
    }
  next : {}
  }

  if (best_rd >= rd_thresh || ((x->skip_encode) != 0)) return best_rd;

  for (idy = 0; idy < num_4x4_blocks_high * 4; ++idy)
    memcpy(dst_init + idy * dst_stride, best_dst + idy * 8,
           num_4x4_blocks_wide * 4);

  return best_rd;
}

    private static int64_t rd_pick_intra_sub_8x8_y_mode(VP9_COMP* cpi, MACROBLOCK* mb, int* rate, int* rate_y, int64_t* distortion, int64_t best_rd)
    {
  int i; int j;
  MACROBLOCKD* xd = &mb->e_mbd;
  MODE_INFO* mic = xd->mi[0];
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  BLOCK_SIZE bsize = xd->mi[0]->sb_type;
  int num_4x4_blocks_wide = num_4x4_blocks_wide_lookup[bsize];
  int num_4x4_blocks_high = num_4x4_blocks_high_lookup[bsize];
  int idx; int idy;
  int cost = 0;
  int64_t total_distortion = 0;
  int tot_rate_y = 0;
  int64_t total_rd = 0;
  int* bmode_costs = cpi->mbmode_cost;

  // Pick modes for each sub-block (of size 4x4, 4x8, or 8x4) in an 8x8 block.
  for (idy = 0; idy < 2; idy += num_4x4_blocks_high) {
    for (idx = 0; idx < 2; idx += num_4x4_blocks_wide) {
      PREDICTION_MODE best_mode = DC_PRED;
      int r = INT_MAX; int ry = INT_MAX;
      int64_t d = INT64_MAX; int64_t this_rd = INT64_MAX;
      i = idy * 2 + idx;
      if (cpi->common.frame_type == KEY_FRAME) {
        PREDICTION_MODE A = vp9_above_block_mode(mic, above_mi, i);
        PREDICTION_MODE L = vp9_left_block_mode(mic, left_mi, i);

        bmode_costs = (int*)addr(ref cpi->y_mode_costs[A][L]);
      }

      this_rd = rd_pick_intra4x4block(
          cpi, mb, idy, idx, &best_mode, bmode_costs,
          xd->plane[0].above_context + idx, xd->plane[0].left_context + idy, &r,
          &ry, &d, bsize, best_rd - total_rd);

      if (this_rd >= best_rd - total_rd) return INT64_MAX;

      total_rd += this_rd;
      cost += r;
      total_distortion += d;
      tot_rate_y += ry;

      mic->bmi[i].as_mode = best_mode;
      for (j = 1; j < num_4x4_blocks_high; ++j)
        mic->bmi[i + j * 2].as_mode = best_mode;
      for (j = 1; j < num_4x4_blocks_wide; ++j)
        mic->bmi[i + j].as_mode = best_mode;

      if (total_rd >= best_rd) return INT64_MAX;
    }
  }

  *rate = cost;
  *rate_y = tot_rate_y;
  *distortion = total_distortion;
  mic->mode = mic->bmi[3].as_mode;

  return ROUND_POWER_OF_TWO(((int64_t)( cost)) * (mb->rdmult), VP9_PROB_COST_SHIFT) + (( total_distortion) << ( mb->rddiv));
}

    // This function is used only for intra_only frames
    private static int64_t rd_pick_intra_sby_mode(VP9_COMP* cpi, MACROBLOCK* x, int* rate, int* rate_tokenonly, int64_t* distortion, int* skippable, BLOCK_SIZE bsize, int64_t best_rd)
    {
  PREDICTION_MODE mode;
  PREDICTION_MODE mode_selected = DC_PRED;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mic = xd->mi[0];
  int this_rate; int this_rate_tokenonly; int s;
  int64_t this_distortion; int64_t this_rd;
  TX_SIZE best_tx = TX_4X4;
  int* bmode_costs;
  MODE_INFO* above_mi = xd->above_mi;
  MODE_INFO* left_mi = xd->left_mi;
  PREDICTION_MODE A = vp9_above_block_mode(mic, above_mi, 0);
  PREDICTION_MODE L = vp9_left_block_mode(mic, left_mi, 0);
  bmode_costs = (int*)addr(ref cpi->y_mode_costs[A][L]);

  memset(x->skip_txfm, SKIP_TXFM_NONE, (12 * sizeof(uint8_t)));
  /* Y Search for intra prediction mode */
  for (mode = DC_PRED; mode <= TM_PRED; mode++) {
    if ((cpi->sf.use_nonrd_pick_mode) != 0) {
      // These speed features are turned on in hybrid non-RD and RD mode
      // for key frame coding in the context of real-time setting.
      if ((conditional_skipintra(mode, mode_selected)) != 0) continue;
      if ((*skippable) != 0) break;
    }

    mic->mode = mode;

    super_block_yrd(cpi, x, &this_rate_tokenonly, &this_distortion, &s, null,
                    bsize, best_rd, /*recon=*/null);

    if (this_rate_tokenonly == INT_MAX) continue;

    this_rate = this_rate_tokenonly + bmode_costs[mode];
    this_rd = ROUND_POWER_OF_TWO(((int64_t)( this_rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_distortion) << ( x->rddiv));

    if (this_rd < best_rd) {
      mode_selected = mode;
      best_rd = this_rd;
      best_tx = mic->tx_size;
      *rate = this_rate;
      *rate_tokenonly = this_rate_tokenonly;
      *distortion = this_distortion;
      *skippable = s;
    }
  }

  mic->mode = mode_selected;
  mic->tx_size = best_tx;

  return best_rd;
}

    // Return value 0: early termination triggered, no valid rd cost available;
    //              1: rd cost values are valid.
    private static int super_block_uvrd(VP9_COMP* cpi, MACROBLOCK* x, int* rate, int64_t* distortion, int* skippable, int64_t* sse, BLOCK_SIZE bsize, int64_t ref_best_rd)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  TX_SIZE uv_tx_size = get_uv_tx_size(mi, addr(ref xd->plane[1]));
  int plane;
  int pnrate = 0; int pnskip = 1;
  int64_t pndist = 0; int64_t pnsse = 0;
  int is_cost_valid = 1;

  if (ref_best_rd < 0) is_cost_valid = 0;

  if (((is_inter_block(mi)) != 0) && (is_cost_valid != 0)) {
    for (plane = 1; plane < MAX_MB_PLANE; ++plane)
      vp9_subtract_plane(x, bsize, plane);
  }

  *rate = 0;
  *distortion = 0;
  *sse = 0;
  *skippable = 1;

  for (plane = 1; plane < MAX_MB_PLANE; ++plane) {
    txfm_rd_in_plane(cpi, x, &pnrate, &pndist, &pnskip, &pnsse, ref_best_rd,
                     plane, bsize, uv_tx_size, cpi->sf.use_fast_coef_costing,
                     /*recon=*/null);
    if (pnrate == INT_MAX) {
      is_cost_valid = 0;
      break;
    }
    *rate += pnrate;
    *distortion += pndist;
    *sse += pnsse;
    *skippable &= pnskip;
  }

  if (is_cost_valid == 0) {
    // reset cost value
    *rate = INT_MAX;
    *distortion = INT64_MAX;
    *sse = INT64_MAX;
    *skippable = 0;
  }

  return is_cost_valid;
}

    private static int64_t rd_pick_intra_sbuv_mode(VP9_COMP* cpi, MACROBLOCK* x, PICK_MODE_CONTEXT* ctx, int* rate, int* rate_tokenonly, int64_t* distortion, int* skippable, BLOCK_SIZE bsize, TX_SIZE max_tx_size)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  PREDICTION_MODE mode;
  PREDICTION_MODE mode_selected = DC_PRED;
  int64_t best_rd = INT64_MAX; int64_t this_rd;
  int this_rate_tokenonly; int this_rate; int s;
  int64_t this_distortion; int64_t this_sse;

  memset(x->skip_txfm, SKIP_TXFM_NONE, (12 * sizeof(uint8_t)));
  for (mode = DC_PRED; mode <= TM_PRED; ++mode) {
    if ((cpi->sf.intra_uv_mode_mask[max_tx_size] & (1 << mode)) == 0) continue;

    xd->mi[0]->uv_mode = mode;

    if ((super_block_uvrd(cpi, x, &this_rate_tokenonly, &this_distortion, &s,
                          &this_sse, bsize, best_rd)) == 0)
      continue;
    this_rate =
        this_rate_tokenonly +
        cpi->intra_uv_mode_cost[cpi->common.frame_type][xd->mi[0]->mode][mode];
    this_rd = ROUND_POWER_OF_TWO(((int64_t)( this_rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_distortion) << ( x->rddiv));

    if (this_rd < best_rd) {
      mode_selected = mode;
      best_rd = this_rd;
      *rate = this_rate;
      *rate_tokenonly = this_rate_tokenonly;
      *distortion = this_distortion;
      *skippable = s;
      if ((x->select_tx_size) == 0) swap_block_ptr(x, ctx, 2, 0, 1, MAX_MB_PLANE);
    }
  }

  xd->mi[0]->uv_mode = mode_selected;
  return best_rd;
}



    internal static void vp9_rd_pick_intra_mode_sb(VP9_COMP* cpi, MACROBLOCK* x, RD_COST* rd_cost, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx, int64_t best_rd)
    {
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCKD* xd = &x->e_mbd;
  macroblockd_plane* pd = (macroblockd_plane*)&(xd->plane);
  int rate_y = 0; int rate_uv = 0; int rate_y_tokenonly = 0; int rate_uv_tokenonly = 0;
  int y_skip = 0; int uv_skip = 0;
  int64_t dist_y = 0; int64_t dist_uv = 0;
  TX_SIZE max_uv_tx_size;
  x->skip_encode = 0;
  ctx->skip = 0;
  xd->mi[0]->ref_frame[0] = INTRA_FRAME;
  xd->mi[0]->ref_frame[1] = NO_REF_FRAME;
  // Initialize interp_filter here so we do not have to check for inter block
  // modes in get_pred_context_switchable_interp()
  xd->mi[0]->interp_filter = SWITCHABLE_FILTERS;

  if (bsize >= BLOCK_8X8) {
    if (rd_pick_intra_sby_mode(cpi, x, &rate_y, &rate_y_tokenonly, &dist_y,
                               &y_skip, bsize, best_rd) >= best_rd) {
      rd_cost->rate = INT_MAX;
      return;
    }
  } else {
    y_skip = 0;
    if (rd_pick_intra_sub_8x8_y_mode(cpi, x, &rate_y, &rate_y_tokenonly,
                                     &dist_y, best_rd) >= best_rd) {
      rd_cost->rate = INT_MAX;
      return;
    }
  }
  max_uv_tx_size = uv_txsize_lookup[bsize][xd->mi[0]->tx_size]
                                   [pd[1].subsampling_x][pd[1].subsampling_y];
  rd_pick_intra_sbuv_mode(cpi, x, ctx, &rate_uv, &rate_uv_tokenonly, &dist_uv,
                          &uv_skip, (byte)(VPXMAX(BLOCK_8X8, bsize)), max_uv_tx_size);

  if ((y_skip != 0) && (uv_skip != 0)) {
    rd_cost->rate = rate_y + rate_uv - rate_y_tokenonly - rate_uv_tokenonly +
                    (vp9_prob_cost[(( 1) != 0) ? 256 - (vp9_get_skip_prob(cm, xd)) : (vp9_get_skip_prob(cm, xd))]);
    rd_cost->dist = dist_y + dist_uv;
  } else {
    rd_cost->rate =
        rate_y + rate_uv + (vp9_prob_cost[(( 0) != 0) ? 256 - (vp9_get_skip_prob(cm, xd)) : (vp9_get_skip_prob(cm, xd))]);
    rd_cost->dist = dist_y + dist_uv;
  }

  ctx->mic = *xd->mi[0];
  ctx->mbmi_ext = *x->mbmi_ext;
  rd_cost->rdcost = ROUND_POWER_OF_TWO(((int64_t)( rd_cost->rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( rd_cost->dist) << ( x->rddiv));
}

    // Do we have an internal image edge (e.g. formatting bars).
    internal static int vp9_internal_image_edge(VP9_COMP* cpi)
    {
  return (((cpi->oxcf.pass == 2) &&
         ((cpi->twopass.this_frame_stats.inactive_zone_rows > 0) ||
          (cpi->twopass.this_frame_stats.inactive_zone_cols > 0))) ? 1 : 0);
}

    // Checks to see if a super block is on a horizontal image edge.
    // In most cases this is the "real" edge unless there are formatting
    // bars embedded in the stream.
    internal static int vp9_active_h_edge(VP9_COMP* cpi, int mi_row, int mi_step)
    {
  int top_edge = 0;
  int bottom_edge = cpi->common.mi_rows;
  int is_active_h_edge = 0;

  // For two pass account for any formatting bars detected.
  if (cpi->oxcf.pass == 2) {
    TWO_PASS* twopass = &cpi->twopass;
    ;

    // The inactive region is specified in MBs not mi units.
    // The image edge is in the following MB row.
    top_edge += (int)(twopass->this_frame_stats.inactive_zone_rows * 2);

    bottom_edge -= (int)(twopass->this_frame_stats.inactive_zone_rows * 2);
    bottom_edge = VPXMAX(top_edge, bottom_edge);
  }

  if (((top_edge >= mi_row) && (top_edge < (mi_row + mi_step))) ||
      ((bottom_edge >= mi_row) && (bottom_edge < (mi_row + mi_step)))) {
    is_active_h_edge = 1;
  }
  return is_active_h_edge;
}

    // Checks to see if a super block is on a vertical image edge.
    // In most cases this is the "real" edge unless there are formatting
    // bars embedded in the stream.
    internal static int vp9_active_v_edge(VP9_COMP* cpi, int mi_col, int mi_step)
    {
  int left_edge = 0;
  int right_edge = cpi->common.mi_cols;
  int is_active_v_edge = 0;

  // For two pass account for any formatting bars detected.
  if (cpi->oxcf.pass == 2) {
    TWO_PASS* twopass = &cpi->twopass;
    ;

    // The inactive region is specified in MBs not mi units.
    // The image edge is in the following MB row.
    left_edge += (int)(twopass->this_frame_stats.inactive_zone_cols * 2);

    right_edge -= (int)(twopass->this_frame_stats.inactive_zone_cols * 2);
    right_edge = VPXMAX(left_edge, right_edge);
  }

  if (((left_edge >= mi_col) && (left_edge < (mi_col + mi_step))) ||
      ((right_edge >= mi_col) && (right_edge < (mi_col + mi_step)))) {
    is_active_v_edge = 1;
  }
  return is_active_v_edge;
}

    // Checks to see if a super block is at the edge of the active image.
    // In most cases this is the "real" edge unless there are formatting
    // bars embedded in the stream.
    internal static int vp9_active_edge_sb(VP9_COMP* cpi, int mi_row, int mi_col)
    {
  return ((((vp9_active_h_edge(cpi, mi_row, MI_BLOCK_SIZE)) != 0) ||
         ((vp9_active_v_edge(cpi, mi_col, MI_BLOCK_SIZE)) != 0)) ? 1 : 0);
}

}

internal unsafe struct MODE_DEFINITION
{
    public PREDICTION_MODE mode;
    public fixed MV_REFERENCE_FRAME ref_frame[2];
}

internal unsafe struct REF_DEFINITION
{
    public fixed MV_REFERENCE_FRAME ref_frame[2];
}

internal unsafe struct rdcost_block_args
{
    public VP9_COMP* cpi;
    public MACROBLOCK* x;
    public fixed ENTROPY_CONTEXT t_above[16];
    public fixed ENTROPY_CONTEXT t_left[16];
    public int this_rate;
    public int64_t this_dist;
    public int64_t this_sse;
    public int64_t this_rd;
    public int64_t best_rd;
    public int exit_early;
    public int use_fast_coef_costing;
    public ScanOrder* so;
    public uint8_t skippable;
    public buf_2d* this_recon;
}

internal unsafe struct SEG_RDSTAT
{
    public int eobs;
    public int brate;
    public int byrate;
    public int64_t bdist;
    public int64_t bsse;
    public int64_t brdcost;
    public A2<int_mv> mvs;
    public fixed ENTROPY_CONTEXT ta[2];
    public fixed ENTROPY_CONTEXT tl[2];
}

internal unsafe struct BEST_SEG_INFO
{
    public P2<int_mv> ref_mv;
    public int_mv mvp;
    public int64_t segment_rd;
    public int r;
    public int64_t d;
    public int64_t sse;
    public int segment_yrate;
    public fixed PREDICTION_MODE modes[4];
    public A4<A4<SEG_RDSTAT>> rdstat;
    public int mvthresh;
}
