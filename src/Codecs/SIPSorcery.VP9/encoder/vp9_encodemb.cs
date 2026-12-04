//-----------------------------------------------------------------------------
// Filename: vp9_encodemb.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_encodemb.h
//  - vp9/encoder/vp9_encodemb.c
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

internal static unsafe partial class vp9_encodemb
{
    // ---- vp9_encodemb.h ----


    // ---- vp9_encodemb.c ----


    internal static void vp9_subtract_plane(MACROBLOCK* x, BLOCK_SIZE bsize, int plane)
    {
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref x->e_mbd.plane[plane]);
  BLOCK_SIZE plane_bsize = get_plane_block_size(bsize, pd);
  int bw = 4 * num_4x4_blocks_wide_lookup[plane_bsize];
  int bh = 4 * num_4x4_blocks_high_lookup[plane_bsize];

  vpx_subtract_block_simd(bh, bw, p->src_diff, bw, p->src.buf, p->src.stride,
                     pd->dst.buf, pd->dst.stride);
}

    private static readonly A2<int>* plane_rd_mult = Tab.Make<A2<int>, int>(
        10, 6, 8, 5);

    // 'num' can be negative, but 'shift' must be non-negative.

    internal static int vp9_optimize_b(MACROBLOCK* mb, int plane, int block, TX_SIZE tx_size, int ctx)
    {
  MACROBLOCKD* xd = &mb->e_mbd;
  macroblock_plane* p = addr(ref mb->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  int @ref = is_inter_block(xd->mi[0]);
  uint8_t* token_cache = stackalloc uint8_t[1024];
  tran_low_t* coeff = ((p->coeff) + ( block)*16);
  tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
  tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
  int eob = p->eobs[block];
  PLANE_TYPE plane_type = get_plane_type(plane);
  int default_eob = 16 << (tx_size << 1);
  int shift = ((tx_size == TX_32X32) ? 1 : 0);
  int16_t* dequant_ptr = pd->dequant;
  uint8_t* band_translate = get_band_translate(tx_size);
  ScanOrder* so = get_scan(xd, tx_size, plane_type, block);
  int16_t* scan = so->scan;
  int16_t* nb = so->neighbors;
  MODE_INFO* mbmi = xd->mi[0];
  int sharpness = mb->sharpness;
  int64_t rdadj = (int64_t)mb->rdmult * plane_rd_mult[@ref][plane_type];
  int64_t rdmult = (sharpness == 0 ? rdadj >> 1
                      : (rdadj * (8 - sharpness + mbmi->segment_id)) >> 4);

  int64_t rddiv = mb->rddiv;
  int64_t rd_cost0; int64_t rd_cost1;
  int64_t rate0; int64_t rate1;
  int16_t t0; int16_t t1;
  int i; int final_eob;
  int count_high_values_after_eob = 0;
  uint16_t* cat6_high_cost = vp9_get_high_cost_table(8);
  A2<A6<A12<uint>>>* token_costs = (A2<A6<A12<uint>>>*)addr(ref mb->token_costs[tx_size][plane_type][@ref]);
  A2<A6<A12<uint>>>* token_costs_cur;
  int64_t eob_cost0; int64_t eob_cost1;
  int ctx0 = ctx;
  int64_t accu_rate = 0;
  // Initialized to the worst possible error for the largest transform size.
  // This ensures that it never goes negative.
  int64_t accu_error = ((int64_t)1) << 50;
  int64_t best_block_rd_cost = INT64_MAX;
  int x_prev = 1;
  tran_low_t before_best_eob_qc = 0;
  tran_low_t before_best_eob_dqc = 0;

  Debug.Assert(((plane_type == 0) && (plane == 0)) || ((plane_type != 0) && (plane != 0)));
  Debug.Assert(eob <= default_eob);

  for (i = 0; i < eob; i++) {
    int rc = scan[i];
    token_cache[rc] = vp9_pt_energy_class[vp9_get_token(qcoeff[rc])];
  }
  final_eob = 0;

  // Initial RD cost.
  token_costs_cur = token_costs + band_translate[0];
  rate0 = (*token_costs_cur)[0][ctx0][EOB_TOKEN];
  best_block_rd_cost = ROUND_POWER_OF_TWO(((int64_t)( rate0)) * (rdmult), VP9_PROB_COST_SHIFT) + (( accu_error) << (int)( rddiv));

  // For each token, pick one of two choices greedily:
  // (i) First candidate: Keep current quantized value, OR
  // (ii) Second candidate: Reduce quantized value by 1.
  for (i = 0; i < eob; i++) {
    int rc = scan[i];
    int x = qcoeff[rc];
    int band_cur = band_translate[i];
    int ctx_cur = (i == 0) ? ctx : get_coef_context(nb, token_cache, i);
    int token_tree_sel_cur = ((x_prev == 0) ? 1 : 0);
    token_costs_cur = token_costs + band_cur;
    if (x == 0) {  // No need to search
      int token = vp9_get_token(x);
      rate0 = (*token_costs_cur)[token_tree_sel_cur][ctx_cur][token];
      accu_rate += rate0;
      x_prev = 0;
      // Note: accu_error does not change.
    } else {
      int dqv = dequant_ptr[((rc != 0) ? 1 : 0)];
      // Compute the distortion for quantizing to 0.
      int diff_for_zero_raw = (0 - coeff[rc]) * (1 << shift);
      int diff_for_zero = diff_for_zero_raw;
      int64_t distortion_for_zero = (int64_t)diff_for_zero * diff_for_zero;

      // Compute the distortion for the first candidate
      int diff0_raw = (dqcoeff[rc] - coeff[rc]) * (1 << shift);
      int diff0 = diff0_raw;
      int64_t distortion0 = (int64_t)diff0 * diff0;

      // Compute the distortion for the second candidate
      int sign = -((x < 0) ? 1 : 0);        // -1 if x is negative and 0 otherwise.
      int x1 = x - 2 * sign - 1;  // abs(x1) = abs(x) - 1.
      int64_t distortion1;
      if (x1 != 0) {
        int dqv_step = dqv;
        int diff_step = (dqv_step + sign) ^ sign;
        int diff1 = diff0 - diff_step;
        Debug.Assert(dqv > 0);  // We aren't right shifting a negative number above.
        distortion1 = (int64_t)diff1 * diff1;
      } else {
        distortion1 = distortion_for_zero;
      }
      {
        // Calculate RDCost for current coeff for the two candidates.
        int64_t base_bits0 = vp9_get_token_cost(x, &t0, cat6_high_cost);
        int64_t base_bits1 = vp9_get_token_cost(x1, &t1, cat6_high_cost);
        rate0 =
            base_bits0 + (*token_costs_cur)[token_tree_sel_cur][ctx_cur][t0];
        rate1 =
            base_bits1 + (*token_costs_cur)[token_tree_sel_cur][ctx_cur][t1];
      }
      {
        int rdcost_better_for_x1; int eob_rdcost_better_for_x1;
        int dqc0; int dqc1;
        int64_t best_eob_cost_cur;
        int use_x1;

        // Calculate RD Cost effect on the next coeff for the two candidates.
        int64_t next_bits0 = 0;
        int64_t next_bits1 = 0;
        int64_t next_eob_bits0 = 0;
        int64_t next_eob_bits1 = 0;
        if (i < default_eob - 1) {
          int ctx_next; int token_tree_sel_next;
          int band_next = band_translate[i + 1];
          int token_next = (i + 1 != eob) ? vp9_get_token(qcoeff[scan[i + 1]]) : EOB_TOKEN;
          A2<A6<A12<uint>>>* token_costs_next = token_costs + band_next;
          token_cache[rc] = vp9_pt_energy_class[t0];
          ctx_next = get_coef_context(nb, token_cache, i + 1);
          token_tree_sel_next = ((x == 0) ? 1 : 0);
          next_bits0 =
              (*token_costs_next)[token_tree_sel_next][ctx_next][token_next];
          next_eob_bits0 =
              (*token_costs_next)[token_tree_sel_next][ctx_next][EOB_TOKEN];
          token_cache[rc] = vp9_pt_energy_class[t1];
          ctx_next = get_coef_context(nb, token_cache, i + 1);
          token_tree_sel_next = ((x1 == 0) ? 1 : 0);
          next_bits1 =
              (*token_costs_next)[token_tree_sel_next][ctx_next][token_next];
          if (x1 != 0) {
            next_eob_bits1 =
                (*token_costs_next)[token_tree_sel_next][ctx_next][EOB_TOKEN];
          }
        }

        // Compare the total RD costs for two candidates.
        rd_cost0 = ROUND_POWER_OF_TWO(((int64_t)( (rate0 + next_bits0))) * (rdmult), VP9_PROB_COST_SHIFT) + (( distortion0) << (int)( rddiv));
        rd_cost1 = ROUND_POWER_OF_TWO(((int64_t)( (rate1 + next_bits1))) * (rdmult), VP9_PROB_COST_SHIFT) + (( distortion1) << (int)( rddiv));
        rdcost_better_for_x1 = ((rd_cost1 < rd_cost0) ? 1 : 0);
        eob_cost0 = ROUND_POWER_OF_TWO(((int64_t)( (accu_rate + rate0 + next_eob_bits0))) * (rdmult), VP9_PROB_COST_SHIFT) + ((
                           (accu_error + distortion0 - distortion_for_zero)) << (int)( rddiv));
        eob_cost1 = eob_cost0;
        if (x1 != 0) {
          eob_cost1 =
              ROUND_POWER_OF_TWO(((int64_t)( (accu_rate + rate1 + next_eob_bits1))) * (rdmult), VP9_PROB_COST_SHIFT) + ((
                     (accu_error + distortion1 - distortion_for_zero)) << (int)( rddiv));
          eob_rdcost_better_for_x1 = ((eob_cost1 < eob_cost0) ? 1 : 0);
        } else {
          eob_rdcost_better_for_x1 = 0;
        }

        // Calculate the two candidate de-quantized values.
        dqc0 = dqcoeff[rc];
        dqc1 = 0;
        if ((rdcost_better_for_x1 + eob_rdcost_better_for_x1) != 0) {
          if (x1 != 0) {
            dqc1 = (((x1 * dqv) >= 0) ? (x1 * dqv) >> ( shift) : -((-(x1 * dqv)) >> ( shift)));
          } else {
            dqc1 = 0;
          }
        }

        // Pick and record the better quantized and de-quantized values.
        if (rdcost_better_for_x1 != 0) {
          qcoeff[rc] = (short)x1;
          dqcoeff[rc] = (short)dqc1;
          accu_rate += rate1;
          accu_error += distortion1 - distortion_for_zero;
          Debug.Assert(distortion1 <= distortion_for_zero);
          token_cache[rc] = vp9_pt_energy_class[t1];
        } else {
          accu_rate += rate0;
          accu_error += distortion0 - distortion_for_zero;
          Debug.Assert(distortion0 <= distortion_for_zero);
          token_cache[rc] = vp9_pt_energy_class[t0];
        }
        if (sharpness > 0 && abs(qcoeff[rc]) > 1) count_high_values_after_eob++;
        Debug.Assert(accu_error >= 0);
        x_prev = qcoeff[rc];  // Update based on selected quantized value.

        use_x1 = (((x1 != 0) && (eob_rdcost_better_for_x1 != 0)) ? 1 : 0);
        best_eob_cost_cur = (use_x1 != 0) ? eob_cost1 : eob_cost0;

        // Determine whether to move the eob position to i+1
        if (best_eob_cost_cur < best_block_rd_cost) {
          best_block_rd_cost = best_eob_cost_cur;
          final_eob = i + 1;
          count_high_values_after_eob = 0;
          if (use_x1 != 0) {
            before_best_eob_qc = (short)x1;
            before_best_eob_dqc = (short)dqc1;
          } else {
            before_best_eob_qc = (short)x;
            before_best_eob_dqc = (short)dqc0;
          }
        }
      }
    }
  }
  if (count_high_values_after_eob > 0) {
    final_eob = eob - 1;
    for (; final_eob >= 0; final_eob--) {
      int rc = scan[final_eob];
      int x = qcoeff[rc];
      if (x != 0) {
        break;
      }
    }
    final_eob++;
  } else {
    Debug.Assert(final_eob <= eob);
    if (final_eob > 0) {
      int rc;
      Debug.Assert(before_best_eob_qc != 0);
      i = final_eob - 1;
      rc = scan[i];
      qcoeff[rc] = before_best_eob_qc;
      dqcoeff[rc] = before_best_eob_dqc;
    }
    for (i = final_eob; i < eob; i++) {
      int rc = scan[i];
      qcoeff[rc] = 0;
      dqcoeff[rc] = 0;
    }
  }
  mb->plane[plane].eobs[block] = (ushort)final_eob;
  return final_eob;
}

    private static void fdct32x32(int rd_transform, int16_t* src, tran_low_t* dst, int src_stride)
    {
  if (rd_transform != 0)
    vpx_fdct32x32_rd_c(src, dst, src_stride);
  else
    vpx_fdct32x32_c(src, dst, src_stride);
}

    internal static void vp9_xform_quant_fp(MACROBLOCK* x, int plane, int block, int row, int col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  ScanOrder* scan_order = &vp9_default_scan_orders[tx_size];
  tran_low_t* coeff = ((p->coeff) + ( block)*16);
  tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
  tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
  uint16_t* eob = &p->eobs[block];
  int diff_stride = 4 * num_4x4_blocks_wide_lookup[plane_bsize];
  int16_t* src_diff;
  src_diff = &p->src_diff[4 * (row * diff_stride + col)];
  // skip block condition should be handled before this is called.
  Debug.Assert((x->skip_block) == 0);

  switch (tx_size) {
    case TX_32X32:
      fdct32x32(x->use_lp32x32fdct, src_diff, coeff, diff_stride);
      vp9_quantize_fp_32x32_simd(coeff, 1024, p, qcoeff, dqcoeff, pd->dequant, eob,
                            scan_order);
      break;
    case TX_16X16:
      vpx_fdct16x16_c(src_diff, coeff, diff_stride);
      vp9_quantize_fp_simd(coeff, 256, p, qcoeff, dqcoeff, pd->dequant, eob,
                      scan_order);
      break;
    case TX_8X8:
      vpx_fdct8x8_simd(src_diff, coeff, diff_stride);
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
}

    internal static void vp9_xform_quant_dc(MACROBLOCK* x, int plane, int block, int row, int col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  tran_low_t* coeff = ((p->coeff) + ( block)*16);
  tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
  tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
  uint16_t* eob = &p->eobs[block];
  int diff_stride = 4 * num_4x4_blocks_wide_lookup[plane_bsize];
  int16_t* src_diff;
  src_diff = &p->src_diff[4 * (row * diff_stride + col)];
  // skip block condition should be handled before this is called.
  Debug.Assert((x->skip_block) == 0);

  switch (tx_size) {
    case TX_32X32:
      vpx_fdct32x32_1_c(src_diff, coeff, diff_stride);
      vpx_quantize_dc_32x32(coeff, p->round, p->quant_fp[0], qcoeff, dqcoeff,
                            pd->dequant[0], eob);
      break;
    case TX_16X16:
      vpx_fdct16x16_1_c(src_diff, coeff, diff_stride);
      vpx_quantize_dc(coeff, 256, p->round, p->quant_fp[0], qcoeff, dqcoeff,
                      pd->dequant[0], eob);
      break;
    case TX_8X8:
      vpx_fdct8x8_1_c(src_diff, coeff, diff_stride);
      vpx_quantize_dc(coeff, 64, p->round, p->quant_fp[0], qcoeff, dqcoeff,
                      pd->dequant[0], eob);
      break;
    default:
      Debug.Assert(tx_size == TX_4X4);
      x->fwd_txfm4x4(src_diff, coeff, diff_stride);
      vpx_quantize_dc(coeff, 16, p->round, p->quant_fp[0], qcoeff, dqcoeff,
                      pd->dequant[0], eob);
      break;
  }
}

    internal static void vp9_xform_quant(MACROBLOCK* x, int plane, int block, int row, int col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  ScanOrder* scan_order = &vp9_default_scan_orders[tx_size];
  tran_low_t* coeff = ((p->coeff) + ( block)*16);
  tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
  tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
  uint16_t* eob = &p->eobs[block];
  int diff_stride = 4 * num_4x4_blocks_wide_lookup[plane_bsize];
  int16_t* src_diff;
  src_diff = &p->src_diff[4 * (row * diff_stride + col)];
  // skip block condition should be handled before this is called.
  Debug.Assert((x->skip_block) == 0);

  switch (tx_size) {
    case TX_32X32:
      fdct32x32(x->use_lp32x32fdct, src_diff, coeff, diff_stride);
      vpx_quantize_b_32x32_simd(coeff, p, qcoeff, dqcoeff, pd->dequant, eob,
                           scan_order);
      break;
    case TX_16X16:
      vpx_fdct16x16_c(src_diff, coeff, diff_stride);
      vpx_quantize_b_simd(coeff, 256, p, qcoeff, dqcoeff, pd->dequant, eob,
                     scan_order);
      break;
    case TX_8X8:
      vpx_fdct8x8_simd(src_diff, coeff, diff_stride);
      vpx_quantize_b_simd(coeff, 64, p, qcoeff, dqcoeff, pd->dequant, eob,
                     scan_order);
      break;
    default:
      Debug.Assert(tx_size == TX_4X4);
      x->fwd_txfm4x4(src_diff, coeff, diff_stride);
      vpx_quantize_b_simd(coeff, 16, p, qcoeff, dqcoeff, pd->dequant, eob,
                     scan_order);
      break;
  }
}

    private static void encode_block(int plane, int block, int row, int col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size, void* arg)
    {
  encode_b_args* args = (encode_b_args*)arg;
  MACROBLOCK* x = args->x;
  MACROBLOCKD* xd = &x->e_mbd;
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
  uint8_t* dst;
  ENTROPY_CONTEXT* a; ENTROPY_CONTEXT* l;
  dst = &pd->dst.buf[4 * row * pd->dst.stride + 4 * col];
  a = &args->ta[col];
  l = &args->tl[row];

  // TODO(jingning): per transformed block zero forcing only enabled for
  // luma component. will integrate chroma components as well.
  if (((x->zcoeff_blk[tx_size][block]) != 0) && plane == 0) {
    p->eobs[block] = 0;
    *a = *l = 0;
    return;
  }

  if ((x->skip_recode) == 0) {
    if ((x->quant_fp) != 0) {
      // Encoding process for rtc mode
      if (x->skip_txfm[0] == SKIP_TXFM_AC_DC && plane == 0) {
        // skip forward transform
        p->eobs[block] = 0;
        *a = *l = 0;
        return;
      } else {
        vp9_xform_quant_fp(x, plane, block, row, col, plane_bsize, tx_size);
      }
    } else {
      if (max_txsize_lookup[plane_bsize] == tx_size) {
        int txfm_blk_index = (plane << 2) + (block >> (tx_size << 1));
        if (x->skip_txfm[txfm_blk_index] == SKIP_TXFM_NONE) {
          // full forward transform and quantization
          vp9_xform_quant(x, plane, block, row, col, plane_bsize, tx_size);
        } else if (x->skip_txfm[txfm_blk_index] == SKIP_TXFM_AC_ONLY) {
          // fast path forward transform and quantization
          vp9_xform_quant_dc(x, plane, block, row, col, plane_bsize, tx_size);
        } else {
          // skip forward transform
          p->eobs[block] = 0;
          *a = *l = 0;
          return;
        }
      } else {
        vp9_xform_quant(x, plane, block, row, col, plane_bsize, tx_size);
      }
    }
  }

  if (((x->optimize) != 0) && (((x->skip_recode) == 0) || ((x->skip_optimize) == 0))) {
    int ctx = combine_entropy_contexts(*a, *l);
    *a = *l = (byte)((vp9_optimize_b(x, plane, block, tx_size, ctx) > 0) ? 1 : 0);
  } else {
    *a = *l = (byte)((p->eobs[block] > 0) ? 1 : 0);
  }

  if ((p->eobs[block]) != 0) *(args->skip) = 0;

  if (((x->skip_encode) != 0) || p->eobs[block] == 0) {
    return;
  }

  switch (tx_size) {
    case TX_32X32:
      vp9_idct32x32_add(dqcoeff, dst, pd->dst.stride, p->eobs[block]);
      break;
    case TX_16X16:
      vp9_idct16x16_add(dqcoeff, dst, pd->dst.stride, p->eobs[block]);
      break;
    case TX_8X8:
      vp9_idct8x8_add(dqcoeff, dst, pd->dst.stride, p->eobs[block]);
      break;
    default:
      Debug.Assert(tx_size == TX_4X4);
      // this is like vp9_short_idct4x4 but has a special case around eob<=1
      // which is significant (not just an optimization) for the lossless
      // case.
      x->inv_txfm_add(dqcoeff, dst, pd->dst.stride, p->eobs[block]);
      break;
  }
}

    private static void encode_block_pass1(int plane, int block, int row, int col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size, void* arg)
    {
  MACROBLOCK* x = (MACROBLOCK *)arg;
  MACROBLOCKD* xd = &x->e_mbd;
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
  uint8_t* dst;
  dst = &pd->dst.buf[4 * row * pd->dst.stride + 4 * col];

  vp9_xform_quant(x, plane, block, row, col, plane_bsize, tx_size);

  if (p->eobs[block] > 0) {
    x->inv_txfm_add(dqcoeff, dst, pd->dst.stride, p->eobs[block]);
  }
}

    internal static void vp9_encode_sby_pass1(MACROBLOCK* x, BLOCK_SIZE bsize)
    {
  vp9_subtract_plane(x, bsize, 0);
  vp9_foreach_transformed_block_in_plane(&x->e_mbd, bsize, 0,
                                         &encode_block_pass1, x);
}

    internal static void vp9_encode_sb(MACROBLOCK* x, BLOCK_SIZE bsize, int mi_row, int mi_col, int output_enabled)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  optimize_ctx ctx; Unsafe.SkipInit(out ctx);
  MODE_INFO* mi = xd->mi[0];
  int plane;
  encode_b_args arg = new encode_b_args { x = x, enable_trellis_opt = 1, trellis_opt_thresh = 0.0, sse_calc_done = null, sse = null, ta = null, tl = null, skip = &mi->skip };
  _ = mi_row;
  _ = mi_col;
  _ = output_enabled;

  mi->skip = 1;

  if ((x->skip) != 0) return;

  for (plane = 0; plane < MAX_MB_PLANE; ++plane) {
    if ((x->skip_recode) == 0) vp9_subtract_plane(x, bsize, plane);

    if (((x->optimize) != 0) && (((x->skip_recode) == 0) || ((x->skip_optimize) == 0))) {
      macroblockd_plane* pd = addr(ref xd->plane[plane]);
      TX_SIZE tx_size = (plane != 0) ? get_uv_tx_size(mi, pd) : mi->tx_size;
      vp9_get_entropy_contexts(bsize, tx_size, pd, (byte*)addr(ref ctx.ta[plane]),
                               (byte*)addr(ref ctx.tl[plane]));
      arg.enable_trellis_opt = 1;
    } else {
      arg.enable_trellis_opt = 0;
    }
    arg.ta = (byte*)addr(ref ctx.ta[plane]);
    arg.tl = (byte*)addr(ref ctx.tl[plane]);

    vp9_foreach_transformed_block_in_plane(xd, bsize, plane, &encode_block,
                                           &arg);
  }
}

    internal static void vp9_encode_block_intra(int plane, int block, int row, int col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size, void* arg)
    {
  encode_b_args* args = (encode_b_args*)arg;
  MACROBLOCK* x = args->x;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  tran_low_t* coeff = ((p->coeff) + ( block)*16);
  tran_low_t* qcoeff = ((p->qcoeff) + ( block)*16);
  tran_low_t* dqcoeff = ((pd->dqcoeff) + ( block)*16);
  ScanOrder* scan_order;
  TX_TYPE tx_type = DCT_DCT;
  PREDICTION_MODE mode;
  int bwl = b_width_log2_lookup[plane_bsize];
  int diff_stride = 4 * (1 << bwl);
  uint8_t* src; uint8_t* dst;
  int16_t* src_diff;
  uint16_t* eob = &p->eobs[block];
  int src_stride = p->src.stride;
  int dst_stride = pd->dst.stride;
  int enable_trellis_opt = (((x->skip_recode) == 0) ? 1 : 0);
  ENTROPY_CONTEXT* a = null;
  ENTROPY_CONTEXT* l = null;
  int entropy_ctx = 0;
  dst = &pd->dst.buf[4 * (row * dst_stride + col)];
  src = &p->src.buf[4 * (row * src_stride + col)];
  src_diff = &p->src_diff[4 * (row * diff_stride + col)];

  if (tx_size == TX_4X4) {
    tx_type = get_tx_type_4x4(get_plane_type(plane), xd, block);
    scan_order = addr(ref vp9_scan_orders[TX_4X4][tx_type]);
    mode = plane == 0 ? get_y_mode(xd->mi[0], block) : mi->uv_mode;
  } else {
    mode = plane == 0 ? mi->mode : mi->uv_mode;
    if (tx_size == TX_32X32) {
      scan_order = &vp9_default_scan_orders[TX_32X32];
    } else {
      tx_type = get_tx_type(get_plane_type(plane), xd);
      scan_order = addr(ref vp9_scan_orders[tx_size][tx_type]);
    }
  }

  vp9_predict_intra_block(
      xd, bwl, tx_size, mode, (((x->skip_encode) != 0) || ((x->fp_src_pred) != 0)) ? src : dst,
      (((x->skip_encode) != 0) || ((x->fp_src_pred) != 0)) ? src_stride : dst_stride, dst,
      dst_stride, col, row, plane);

  // skip block condition should be handled before this is called.
  Debug.Assert((x->skip_block) == 0);

  if ((x->skip_recode) == 0) {
    int tx_size_in_pixels = (1 << tx_size) << 2;
    vpx_subtract_block_simd(tx_size_in_pixels, tx_size_in_pixels, src_diff,
                       diff_stride, src, src_stride, dst, dst_stride);
    enable_trellis_opt = do_trellis_opt(pd, src_diff, diff_stride, row, col,
                                        plane_bsize, tx_size, args);
  }

  if (enable_trellis_opt != 0) {
    a = &args->ta[col];
    l = &args->tl[row];
    entropy_ctx = combine_entropy_contexts(*a, *l);
  }

  switch (tx_size) {
    case TX_32X32:
      if ((x->skip_recode) == 0) {
        fdct32x32(x->use_lp32x32fdct, src_diff, coeff, diff_stride);
        vpx_quantize_b_32x32_simd(coeff, p, qcoeff, dqcoeff, pd->dequant, eob,
                             scan_order);
      }
      if (enable_trellis_opt != 0) {
        *a = *l = (byte)((vp9_optimize_b(x, plane, block, tx_size, entropy_ctx) > 0) ? 1 : 0);
      }
      if (((x->skip_encode) == 0) && ((*eob) != 0))
        vp9_idct32x32_add(dqcoeff, dst, dst_stride, *eob);
      break;
    case TX_16X16:
      if ((x->skip_recode) == 0) {
        vp9_fht16x16_c(src_diff, coeff, diff_stride, tx_type);
        vpx_quantize_b_simd(coeff, 256, p, qcoeff, dqcoeff, pd->dequant, eob,
                       scan_order);
      }
      if (enable_trellis_opt != 0) {
        *a = *l = (byte)((vp9_optimize_b(x, plane, block, tx_size, entropy_ctx) > 0) ? 1 : 0);
      }
      if (((x->skip_encode) == 0) && ((*eob) != 0))
        vp9_iht16x16_add(tx_type, dqcoeff, dst, dst_stride, *eob);
      break;
    case TX_8X8:
      if ((x->skip_recode) == 0) {
        vp9_fht8x8_simd(src_diff, coeff, diff_stride, tx_type);
        vpx_quantize_b_simd(coeff, 64, p, qcoeff, dqcoeff, pd->dequant, eob,
                       scan_order);
      }
      if (enable_trellis_opt != 0) {
        *a = *l = (byte)((vp9_optimize_b(x, plane, block, tx_size, entropy_ctx) > 0) ? 1 : 0);
      }
      if (((x->skip_encode) == 0) && ((*eob) != 0))
        vp9_iht8x8_add(tx_type, dqcoeff, dst, dst_stride, *eob);
      break;
    default:
      Debug.Assert(tx_size == TX_4X4);
      if ((x->skip_recode) == 0) {
        if (tx_type != DCT_DCT)
          vp9_fht4x4_simd(src_diff, coeff, diff_stride, tx_type);
        else
          x->fwd_txfm4x4(src_diff, coeff, diff_stride);
        vpx_quantize_b_simd(coeff, 16, p, qcoeff, dqcoeff, pd->dequant, eob,
                       scan_order);
      }
      if (enable_trellis_opt != 0) {
        *a = *l = (byte)((vp9_optimize_b(x, plane, block, tx_size, entropy_ctx) > 0) ? 1 : 0);
      }
      if (((x->skip_encode) == 0) && ((*eob) != 0)) {
        if (tx_type == DCT_DCT)
          // this is like vp9_short_idct4x4 but has a special case around eob<=1
          // which is significant (not just an optimization) for the lossless
          // case.
          x->inv_txfm_add(dqcoeff, dst, dst_stride, *eob);
        else
          vp9_iht4x4_16_add_c(dqcoeff, dst, dst_stride, tx_type);
      }
      break;
  }
  if ((*eob) != 0) *(args->skip) = 0;
}

    internal static void vp9_encode_intra_block_plane(MACROBLOCK* x, BLOCK_SIZE bsize, int plane, int enable_trellis_opt)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  optimize_ctx ctx; Unsafe.SkipInit(out ctx);
  encode_b_args arg = new encode_b_args { x = x, enable_trellis_opt = enable_trellis_opt, trellis_opt_thresh = 0.0, sse_calc_done = null, sse = null, ta = (byte*)addr(ref ctx.ta[plane]), tl = (byte*)addr(ref ctx.tl[plane]), skip = &xd->mi[0]->skip };

  if ((enable_trellis_opt != 0) && ((x->optimize) != 0) &&
      (((x->skip_recode) == 0) || ((x->skip_optimize) == 0))) {
    macroblockd_plane* pd = addr(ref xd->plane[plane]);
    TX_SIZE tx_size = (plane != 0) ? get_uv_tx_size(xd->mi[0], pd) : xd->mi[0]->tx_size;
    vp9_get_entropy_contexts(bsize, tx_size, pd, (byte*)addr(ref ctx.ta[plane]), (byte*)addr(ref ctx.tl[plane]));
  } else {
    arg.enable_trellis_opt = 0;
  }

  vp9_foreach_transformed_block_in_plane(xd, bsize, plane,
                                         &vp9_encode_block_intra, &arg);
}
}

internal unsafe struct encode_b_args
{
    public MACROBLOCK* x;
    public int enable_trellis_opt;
    public double trellis_opt_thresh;
    public int* sse_calc_done;
    public int64_t* sse;
    public ENTROPY_CONTEXT* ta;
    public ENTROPY_CONTEXT* tl;
    public int8_t* skip;
}

internal unsafe struct optimize_ctx
{
    public A3<A16<ENTROPY_CONTEXT>> ta;
    public A3<A16<ENTROPY_CONTEXT>> tl;
}
