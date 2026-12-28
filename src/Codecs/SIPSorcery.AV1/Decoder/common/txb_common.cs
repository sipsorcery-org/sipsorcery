//-----------------------------------------------------------------------------
// Filename: txb_common.cs
//
// Description: Port of:
//  - av1/common/txb_common.h
//  - av1/common/txb_common.c
// libaom commit d03d2c63a.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libaom LICENSE (BSD 2-Clause) and PATENTS
// files, reproduced in LIBAOM_LICENSE and LIBAOM_PATENTS.
//-----------------------------------------------------------------------------

/*
 * Copyright (c) 2017, Alliance for Open Media. All rights reserved.
 *
 * This source code is subject to the terms of the BSD 2 Clause License and
 * the Alliance for Open Media Patent License 1.0. If the BSD 2 Clause License
 * was not distributed with this source code in the LICENSE file, you can
 * obtain it at www.aomedia.org/license/software. If the Alliance for Open
 * Media Patent License 1.0 was not distributed with this source code in the
 * PATENTS file, you can obtain it at www.aomedia.org/license/patent.
 */

#nullable disable

namespace SIPSorcery.AV1;

internal static unsafe partial class txb_common
{
    // ---- txb_common.h ----

    // Indexed by [bhl - MIN_TX_SIZE_LOG2][coeff_idx].


    internal static readonly int* base_level_count_to_index = Tab.I32(
        0, 0, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3);

    internal static readonly TX_CLASS* tx_type_to_class = Tab.U8(
        TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_2D, TX_CLASS_VERT, TX_CLASS_HORIZ, TX_CLASS_VERT, TX_CLASS_HORIZ, TX_CLASS_VERT, TX_CLASS_HORIZ);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_txb_bhl(TX_SIZE tx_size)
    {
  tx_size = av1_get_adjusted_tx_size(tx_size);
  return tx_size_high_log2[tx_size];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_txb_wide(TX_SIZE tx_size)
    {
  tx_size = av1_get_adjusted_tx_size(tx_size);
  return tx_size_wide[tx_size];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_txb_high(TX_SIZE tx_size)
    {
  tx_size = av1_get_adjusted_tx_size(tx_size);
  return tx_size_high[tx_size];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint8_t* set_levels(uint8_t* levels_buf, int height)
    {
  return levels_buf + TX_PAD_TOP * (height + TX_PAD_HOR);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_padded_idx(int idx, int bhl)
    {
  return av1_txb_padded_idx[bhl - MIN_TX_SIZE_LOG2][idx];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_br_ctx_2d(uint8_t* levels, int c, int bhl)
    {
  Debug.Assert(c > 0);
  int col = c >> bhl;
  int row = c - (col << bhl);
  intptr_t stride = (1 << bhl) + TX_PAD_HOR;
  uint8_t* lv = levels + c + (col << TX_PAD_HOR_LOG2);
  uint8_t* lvs = lv + stride;
  int mag = lv[1] + lvs[0] + lvs[1];
  mag = AOMMIN((mag + 1) >> 1, 6);
  //((row | col) < 2) is equivalent to ((row < 2) && (col < 2))
  if ((row | col) < 2) return mag + 7;
  return mag + 14;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_br_ctx_eob(int c, int bhl, TX_CLASS tx_class)
    {
  if (c == 0) return 0;
  int col = c >> bhl;
  int row = c - (col << bhl);
  if ((tx_class == TX_CLASS_2D && ((row | col) < 2)) ||
      (tx_class == TX_CLASS_HORIZ && col == 0) ||
      (tx_class == TX_CLASS_VERT && row == 0))
    return 7;
  return 14;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_br_ctx(uint8_t* levels, int c, int bhl, TX_CLASS tx_class)
    {
  int col = c >> bhl;
  int row = c - (col << bhl);
  intptr_t stride = (1 << bhl) + TX_PAD_HOR;
  uint8_t* lv = levels + c + (col << TX_PAD_HOR_LOG2);
  uint8_t* lvs = lv + stride;
  int mag = lv[1] + lvs[0];
  switch (tx_class) {
    case TX_CLASS_2D:
      mag += lvs[1];
      mag = AOMMIN((mag + 1) >> 1, 6);
      if (c == 0) return mag;
      if ((row | col) < 2) return mag + 7;
      break;
    case TX_CLASS_HORIZ:
      mag += lvs[stride];
      mag = AOMMIN((mag + 1) >> 1, 6);
      if (c == 0) return mag;
      if (col == 0) return mag + 7;
      break;
    case TX_CLASS_VERT:
      mag += lv[2];
      mag = AOMMIN((mag + 1) >> 1, 6);
      if (c == 0) return mag;
      if (row == 0) return mag + 7;
      break;
    default: break;
  }

  return mag + 14;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_br_ctx_simple(uint8_t* levels, int c, int bhl, TX_CLASS tx_class)
    {
  Debug.Assert(c > 0);
  int col = c >> bhl;
  int row = c - (col << bhl);
  intptr_t stride = (1 << bhl) + TX_PAD_HOR;
  uint8_t* lv = levels + c + (col << TX_PAD_HOR_LOG2);
  uint8_t* lvs = lv + stride;
  int mag = lv[1] + lvs[0];
  switch (tx_class) {
    case TX_CLASS_2D:
      mag += lvs[1];
      mag = AOMMIN((mag + 1) >> 1, 6);
      return mag + (((row | col) < 2) ? 7 : 14);
    case TX_CLASS_HORIZ:
      mag += lvs[stride];
      mag = AOMMIN((mag + 1) >> 1, 6);
      return mag + ((col == 0) ? 7 : 14);
    case TX_CLASS_VERT:
      mag += lv[2];
      mag = AOMMIN((mag + 1) >> 1, 6);
      return mag + ((row == 0) ? 7 : 14);
    default: return mag + 14;
  }
}

    internal static readonly uint8_t* clip_max3 = Tab.U8(
        0, 1, 2, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_nz_mag_stride(uint8_t* levels, intptr_t stride, TX_CLASS tx_class)
    {
  int mag;
  uint8_t* lvs = levels + stride;

  // Note: AOMMIN(level, 3) is useless for decoder since level < 3.
  mag = clip_max3[lvs[0]];      // { 0, 1 }
  mag += clip_max3[levels[1]];  // { 1, 0 }

  if (tx_class == TX_CLASS_2D) {
    mag += clip_max3[lvs[1]];       // { 1, 1 }
    mag += clip_max3[lvs[stride]];  // { 0, 2 }
    mag += clip_max3[levels[2]];    // { 2, 0 }
  } else if (tx_class == TX_CLASS_VERT) {
    mag += clip_max3[levels[2]];  // { 2, 0 }
    mag += clip_max3[levels[3]];  // { 3, 0 }
    mag += clip_max3[levels[4]];  // { 4, 0 }
  } else {
    uint8_t* lvs2 = lvs + stride;
    mag += clip_max3[lvs2[0]];           // { 0, 2 }
    mag += clip_max3[lvs2[stride]];      // { 0, 3 }
    mag += clip_max3[lvs2[stride * 2]];  // { 0, 4 }
  }

  return mag;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_nz_mag(uint8_t* levels, int bhl, TX_CLASS tx_class)
    {
  intptr_t stride = (1 << bhl) + TX_PAD_HOR;
  return get_nz_mag_stride(levels, stride, tx_class);
}

    internal const int NZ_MAP_CTX_0 = SIG_COEF_CONTEXTS_2D;
    internal const int NZ_MAP_CTX_5 = (NZ_MAP_CTX_0 + 5);
    internal const int NZ_MAP_CTX_10 = (NZ_MAP_CTX_0 + 10);

    internal static readonly int* nz_map_ctx_offset_1d = Tab.I32(
        NZ_MAP_CTX_0, NZ_MAP_CTX_5, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10,
        NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10, NZ_MAP_CTX_10);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_nz_map_ctx_from_stats(int stats, int coeff_idx, int bhl, TX_SIZE tx_size, TX_CLASS tx_class)
    {
  // tx_class == 0(TX_CLASS_2D)
  if ((tx_class | coeff_idx) == 0) return 0;
  int ctx = (stats + 1) >> 1;
  ctx = AOMMIN(ctx, 4);
  switch (tx_class) {
    case TX_CLASS_2D: {
      // This is the algorithm to generate av1_nz_map_ctx_offset[][]
      //   const int width = tx_size_wide[tx_size];
      //   const int height = tx_size_high[tx_size];
      //   if (width < height) {
      //     if (row < 2) return 11 + ctx;
      //   } else if (width > height) {
      //     if (col < 2) return 16 + ctx;
      //   }
      //   if (row + col < 2) return ctx + 1;
      //   if (row + col < 4) return 5 + ctx + 1;
      //   return 21 + ctx;
      return ctx + av1_nz_map_ctx_offset[tx_size][coeff_idx];
    }
    case TX_CLASS_HORIZ: {
      int col = coeff_idx >> bhl;
      return ctx + nz_map_ctx_offset_1d[col];
    }
    case TX_CLASS_VERT: {
      int col = coeff_idx >> bhl;
      int row = coeff_idx - (col << bhl);
      return ctx + nz_map_ctx_offset_1d[row];
    }
    default: break;
  }
  return 0;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_lower_levels_ctx_eob(int bhl, int width, int scan_idx)
    {
  if (scan_idx == 0) return 0;
  if (scan_idx <= ((width << bhl) >> 3)) return 1;
  if (scan_idx <= ((width << bhl) >> 2)) return 2;
  return 3;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_lower_levels_ctx_2d(uint8_t* levels, int coeff_idx, int bhl, TX_SIZE tx_size)
    {
  Debug.Assert(coeff_idx > 0);
  int mag;
  // Note: AOMMIN(level, 3) is useless for decoder since level < 3.
  levels = levels + get_padded_idx(coeff_idx, bhl);
  mag = AOMMIN(levels[(1 << bhl) + TX_PAD_HOR], 3);               // { 0, 1 }
  mag += AOMMIN(levels[1], 3);                                    // { 1, 0 }
  mag += AOMMIN(levels[(1 << bhl) + TX_PAD_HOR + 1], 3);          // { 1, 1 }
  mag += AOMMIN(levels[(2 << bhl) + (2 << TX_PAD_HOR_LOG2)], 3);  // { 0, 2 }
  mag += AOMMIN(levels[2], 3);                                    // { 2, 0 }

  int ctx = AOMMIN((mag + 1) >> 1, 4);
  return ctx + av1_nz_map_ctx_offset[tx_size][coeff_idx];
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_lower_levels_ctx(uint8_t* levels, int coeff_idx, int bhl, TX_SIZE tx_size, TX_CLASS tx_class)
    {
  Debug.Assert(bhl >= MIN_TX_SIZE_LOG2 && bhl <= MAX_TX_SIZE_LOG2 - 1);
  uint8_t* nb = levels + get_padded_idx(coeff_idx, bhl);
  int stride = (1 << bhl) + TX_PAD_HOR;
  // When all the neighbors read by get_nz_mag() are zero, stats is 0 and the
  // context is the offset alone.
  if (tx_class == TX_CLASS_2D) {
    if (coeff_idx == 0) return 0;
    if ((nb[1] | nb[2] | nb[stride] | nb[stride + 1] | nb[2 * stride]) == 0)
      return av1_nz_map_ctx_offset[tx_size][coeff_idx];
  } else if (tx_class == TX_CLASS_VERT) {
    if ((nb[stride] | nb[1] | nb[2] | nb[3] | nb[4]) == 0)
      return nz_map_ctx_offset_1d[coeff_idx & ((1 << bhl) - 1)];
  } else {
    if ((nb[stride] | nb[1] | nb[2 * stride] | nb[3 * stride] |
         nb[4 * stride]) == 0)
      return nz_map_ctx_offset_1d[coeff_idx >> bhl];
  }
  int stats = get_nz_mag(nb, bhl, tx_class);
  return get_nz_map_ctx_from_stats(stats, coeff_idx, bhl, tx_size, tx_class);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_lower_levels_ctx_fast(uint8_t* levels, int coeff_idx, int bhl, intptr_t stride, int8_t* nz_map_ctx_offset, TX_CLASS tx_class)
    {
  Debug.Assert(bhl >= MIN_TX_SIZE_LOG2 && bhl <= MAX_TX_SIZE_LOG2 - 1);
  Debug.Assert(stride == ((intptr_t)1 << bhl) + TX_PAD_HOR);
  uint8_t* nb = levels + get_padded_idx(coeff_idx, bhl);
  uint8_t* lvs = nb + stride;
  if (tx_class == TX_CLASS_2D) {
    if (coeff_idx == 0) return 0;
    int offset = nz_map_ctx_offset[coeff_idx];
    if ((nb[1] | nb[2] | lvs[0] | lvs[1] | lvs[stride]) == 0) return offset;
    int mag = clip_max3[lvs[0]] + clip_max3[nb[1]] + clip_max3[lvs[1]] +
                    clip_max3[lvs[stride]] + clip_max3[nb[2]];
    return offset + AOMMIN((mag + 1) >> 1, 4);
  } else if (tx_class == TX_CLASS_VERT) {
    int offset = nz_map_ctx_offset_1d[coeff_idx & ((int)stride - (TX_PAD_HOR + 1))];
    if ((lvs[0] | nb[1] | nb[2] | nb[3] | nb[4]) == 0) return offset;
    int mag = clip_max3[lvs[0]] + clip_max3[nb[1]] + clip_max3[nb[2]] +
                    clip_max3[nb[3]] + clip_max3[nb[4]];
    return offset + AOMMIN((mag + 1) >> 1, 4);
  } else {
    Debug.Assert(tx_class == TX_CLASS_HORIZ);
    uint8_t* lvs2 = lvs + stride;
    int offset = nz_map_ctx_offset_1d[coeff_idx >> bhl];
    if ((lvs[0] | nb[1] | lvs2[0] | lvs2[stride] | lvs2[stride * 2]) == 0)
      return offset;
    int mag = clip_max3[lvs[0]] + clip_max3[nb[1]] + clip_max3[lvs2[0]] +
                    clip_max3[lvs2[stride]] + clip_max3[lvs2[stride * 2]];
    return offset + AOMMIN((mag + 1) >> 1, 4);
  }
}

    // Specialized variant for AC coefficients (coeff_idx > 0), skipping the
    // redundant coeff_idx == 0 checks and dispatching on tx_class once.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_lower_levels_ctx_simple_fast(uint8_t* levels, int coeff_idx, int bhl, intptr_t stride, int8_t* nz_map_ctx_offset, TX_CLASS tx_class)
    {
  Debug.Assert(coeff_idx > 0);
  Debug.Assert(bhl >= MIN_TX_SIZE_LOG2 && bhl <= MAX_TX_SIZE_LOG2 - 1);
  Debug.Assert(stride == ((intptr_t)1 << bhl) + TX_PAD_HOR);
  uint8_t* nb = levels + get_padded_idx(coeff_idx, bhl);
  uint8_t* lvs = nb + stride;
  if (tx_class == TX_CLASS_2D) {
    int offset = nz_map_ctx_offset[coeff_idx];
    if ((nb[1] | nb[2] | lvs[0] | lvs[1] | lvs[stride]) == 0) return offset;
    int mag = clip_max3[lvs[0]] + clip_max3[nb[1]] + clip_max3[lvs[1]] +
                    clip_max3[lvs[stride]] + clip_max3[nb[2]];
    return offset + AOMMIN((mag + 1) >> 1, 4);
  } else if (tx_class == TX_CLASS_VERT) {
    int offset = nz_map_ctx_offset_1d[coeff_idx & ((int)stride - (TX_PAD_HOR + 1))];
    if ((lvs[0] | nb[1] | nb[2] | nb[3] | nb[4]) == 0) return offset;
    int mag = clip_max3[lvs[0]] + clip_max3[nb[1]] + clip_max3[nb[2]] +
                    clip_max3[nb[3]] + clip_max3[nb[4]];
    return offset + AOMMIN((mag + 1) >> 1, 4);
  } else {
    Debug.Assert(tx_class == TX_CLASS_HORIZ);
    uint8_t* lvs2 = lvs + stride;
    int offset = nz_map_ctx_offset_1d[coeff_idx >> bhl];
    if ((lvs[0] | nb[1] | lvs2[0] | lvs2[stride] | lvs2[stride * 2]) == 0)
      return offset;
    int mag = clip_max3[lvs[0]] + clip_max3[nb[1]] + clip_max3[lvs2[0]] +
                    clip_max3[lvs2[stride]] + clip_max3[lvs2[stride * 2]];
    return offset + AOMMIN((mag + 1) >> 1, 4);
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_lower_levels_ctx_simple(uint8_t* levels, int coeff_idx, int bhl, TX_SIZE tx_size, TX_CLASS tx_class)
    {
  intptr_t stride = (1 << bhl) + TX_PAD_HOR;
  int8_t* nz_map_ctx = (tx_class == TX_CLASS_2D) ? av1_nz_map_ctx_offset[tx_size] : null;
  return get_lower_levels_ctx_simple_fast(levels, coeff_idx, bhl, stride,
                                          nz_map_ctx, tx_class);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_lower_levels_ctx_general(int is_last, int scan_idx, int bhl, int width, uint8_t* levels, int coeff_idx, TX_SIZE tx_size, TX_CLASS tx_class)
    {
  if (is_last != 0) {
    if (scan_idx == 0) return 0;
    if (scan_idx <= (width << bhl) >> 3) return 1;
    if (scan_idx <= (width << bhl) >> 2) return 2;
    return 3;
  }
  return get_lower_levels_ctx(levels, coeff_idx, bhl, tx_size, tx_class);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_dc_sign(int* cul_level, int dc_val)
    {
  *cul_level += (((dc_val < 0) ? 1 : 0) + (((dc_val > 0) ? 1 : 0) << 1)) << COEFF_CONTEXT_BITS;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint8_t av1_get_txb_entropy_context(tran_low_t* qcoeff, SCAN_ORDER* scan_order, int eob)
    {
  if (eob == 0) return 0;
  int32_t dc_val = qcoeff[0];
  int cul_level = abs(dc_val);
  if (cul_level < COEFF_CONTEXT_MASK && eob > 1) {
    int16_t* scan = scan_order->scan;
    int c = 1;
    for (; c + 3 < eob; c += 4) {
      cul_level += abs(qcoeff[scan[c]]) + abs(qcoeff[scan[c + 1]]) +
                   abs(qcoeff[scan[c + 2]]) + abs(qcoeff[scan[c + 3]]);
      if (cul_level >= COEFF_CONTEXT_MASK) break;
    }
    if (cul_level < COEFF_CONTEXT_MASK) {
      for (; c < eob; ++c) {
        cul_level += abs(qcoeff[scan[c]]);
      }
    }
  }

  cul_level = AOMMIN(COEFF_CONTEXT_MASK, cul_level);
  set_dc_sign(&cul_level, dc_val);

  return (uint8_t)cul_level;
}

    internal static readonly int8_t* kTxbCtxSigns = Tab.I8(
        0, -1, 1);
    internal static readonly int8_t* kTxbCtxDcSignContexts = Tab.I8(
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        0, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2);

    // This is the algorithm to generate table kTxbCtxSkipContexts[top][left].
    //    const int max = AOMMIN(top | left, 4);
    //    const int min = AOMMIN(AOMMIN(top, left), 4);
    //    if (!max)
    //      txb_skip_ctx = 1;
    //    else if (!min)
    //      txb_skip_ctx = 2 + (max > 3);
    //    else if (max <= 3)
    //      txb_skip_ctx = 4;
    //    else if (min <= 3)
    //      txb_skip_ctx = 5;
    //    else
    //      txb_skip_ctx = 6;
    internal static readonly A5<uint8_t>* kTxbCtxSkipContexts = Tab.Make<A5<uint8_t>, byte>(
        1, 2, 2, 2, 3, 2, 4, 4, 4, 5, 2, 4, 4, 4, 5, 2,
        4, 4, 4, 5, 3, 5, 5, 5, 6);

    internal static void get_txb_ctx_general(BLOCK_SIZE plane_bsize, TX_SIZE tx_size, int plane, ENTROPY_CONTEXT* a, ENTROPY_CONTEXT* l, TXB_CTX* txb_ctx)
    {
  int txb_w_unit = tx_size_wide_unit[tx_size];
  int txb_h_unit = tx_size_high_unit[tx_size];
  int dc_sign = 0;
  int k = 0;

  do {
    uint sign = (uint)(((uint8_t)a[k]) >> COEFF_CONTEXT_BITS);
    Debug.Assert(sign <= 2);
    dc_sign += kTxbCtxSigns[sign];
  } while (++k < txb_w_unit);

  k = 0;
  do {
    uint sign = (uint)(((uint8_t)l[k]) >> COEFF_CONTEXT_BITS);
    Debug.Assert(sign <= 2);
    dc_sign += kTxbCtxSigns[sign];
  } while (++k < txb_h_unit);

  txb_ctx->dc_sign_ctx = kTxbCtxDcSignContexts[dc_sign + 2 * 16];

  if (plane == 0) {
    if (plane_bsize == txsize_to_bsize[tx_size]) {
      txb_ctx->txb_skip_ctx = 0;
    } else {
      // For top and left, we only care about which of the following three
      // categories they belong to: { 0 }, { 1, 2, 3 }, or { 4, 5, ... }. The
      // spec calculates top and left with the Max() function. We can calculate
      // an approximate max with bitwise OR because the real max and the
      // approximate max belong to the same category.
      int top = 0;
      int left = 0;

      k = 0;
      do {
        top |= a[k];
      } while (++k < txb_w_unit);
      top &= COEFF_CONTEXT_MASK;
      top = AOMMIN(top, 4);

      k = 0;
      do {
        left |= l[k];
      } while (++k < txb_h_unit);
      left &= COEFF_CONTEXT_MASK;
      left = AOMMIN(left, 4);

      txb_ctx->txb_skip_ctx = kTxbCtxSkipContexts[top][left];
    }
  } else {
    int ctx_base = get_entropy_context(tx_size, a, l);
    int ctx_offset = (num_pels_log2_lookup[plane_bsize] >
                            num_pels_log2_lookup[txsize_to_bsize[tx_size]])
                               ? 10
                               : 7;
    txb_ctx->txb_skip_ctx = ctx_base + ctx_offset;
  }
}

    internal static void get_txb_ctx_4x4(BLOCK_SIZE plane_bsize, int plane, ENTROPY_CONTEXT* a, ENTROPY_CONTEXT* l, TXB_CTX* txb_ctx)
    {                                                    TX_SIZE tx_size = TX_4X4;                                          int txb_w_unit = tx_size_wide_unit[tx_size];                             int txb_h_unit = tx_size_high_unit[tx_size];                             int dc_sign = 0;                                                               int k = 0;                                                                                                                                                    do {                                                                             uint sign = (uint)(((uint8_t)a[k]) >> COEFF_CONTEXT_BITS);               Debug.Assert(sign <= 2);                                                             dc_sign += kTxbCtxSigns[sign];                                               } while (++k < txb_w_unit);                                                                                                                                   k = 0;                                                                         do {                                                                             uint sign = (uint)(((uint8_t)l[k]) >> COEFF_CONTEXT_BITS);               Debug.Assert(sign <= 2);                                                             dc_sign += kTxbCtxSigns[sign];                                               } while (++k < txb_h_unit);                                                                                                                                   txb_ctx->dc_sign_ctx =                                                             kTxbCtxDcSignContexts[dc_sign + 2 * 16];                                                                                                    if (plane == 0) {                                                                if (plane_bsize == txsize_to_bsize[tx_size]) {                                   txb_ctx->txb_skip_ctx = 0;                                                   } else {                                                                         int top = 0;                                                                   int left = 0;                                                                                                                                                 k = 0;                                                                         do {                                                                             top |= a[k];                                                                 } while (++k < txb_w_unit);                                                    top &= COEFF_CONTEXT_MASK;                                                     top = AOMMIN(top, 4);                                                                                                                                         k = 0;                                                                         do {                                                                             left |= l[k];                                                                } while (++k < txb_h_unit);                                                    left &= COEFF_CONTEXT_MASK;                                                    left = AOMMIN(left, 4);                                                                                                                                       txb_ctx->txb_skip_ctx = kTxbCtxSkipContexts[top][left];                      }                                                                            } else {                                                                         int ctx_base = get_entropy_context(tx_size, a, l);                       int ctx_offset = (num_pels_log2_lookup[plane_bsize] >                                            num_pels_log2_lookup[txsize_to_bsize[tx_size]])                                   ? 10                                                                           : 7;                                                txb_ctx->txb_skip_ctx = ctx_base + ctx_offset;                               }                                                                            }
    internal static void get_txb_ctx_8x8(BLOCK_SIZE plane_bsize, int plane, ENTROPY_CONTEXT* a, ENTROPY_CONTEXT* l, TXB_CTX* txb_ctx)
    {                                                    TX_SIZE tx_size = TX_8X8;                                          int txb_w_unit = tx_size_wide_unit[tx_size];                             int txb_h_unit = tx_size_high_unit[tx_size];                             int dc_sign = 0;                                                               int k = 0;                                                                                                                                                    do {                                                                             uint sign = (uint)(((uint8_t)a[k]) >> COEFF_CONTEXT_BITS);               Debug.Assert(sign <= 2);                                                             dc_sign += kTxbCtxSigns[sign];                                               } while (++k < txb_w_unit);                                                                                                                                   k = 0;                                                                         do {                                                                             uint sign = (uint)(((uint8_t)l[k]) >> COEFF_CONTEXT_BITS);               Debug.Assert(sign <= 2);                                                             dc_sign += kTxbCtxSigns[sign];                                               } while (++k < txb_h_unit);                                                                                                                                   txb_ctx->dc_sign_ctx =                                                             kTxbCtxDcSignContexts[dc_sign + 2 * 16];                                                                                                    if (plane == 0) {                                                                if (plane_bsize == txsize_to_bsize[tx_size]) {                                   txb_ctx->txb_skip_ctx = 0;                                                   } else {                                                                         int top = 0;                                                                   int left = 0;                                                                                                                                                 k = 0;                                                                         do {                                                                             top |= a[k];                                                                 } while (++k < txb_w_unit);                                                    top &= COEFF_CONTEXT_MASK;                                                     top = AOMMIN(top, 4);                                                                                                                                         k = 0;                                                                         do {                                                                             left |= l[k];                                                                } while (++k < txb_h_unit);                                                    left &= COEFF_CONTEXT_MASK;                                                    left = AOMMIN(left, 4);                                                                                                                                       txb_ctx->txb_skip_ctx = kTxbCtxSkipContexts[top][left];                      }                                                                            } else {                                                                         int ctx_base = get_entropy_context(tx_size, a, l);                       int ctx_offset = (num_pels_log2_lookup[plane_bsize] >                                            num_pels_log2_lookup[txsize_to_bsize[tx_size]])                                   ? 10                                                                           : 7;                                                txb_ctx->txb_skip_ctx = ctx_base + ctx_offset;                               }                                                                            }
    internal static void get_txb_ctx_16x16(BLOCK_SIZE plane_bsize, int plane, ENTROPY_CONTEXT* a, ENTROPY_CONTEXT* l, TXB_CTX* txb_ctx)
    {                                                    TX_SIZE tx_size = TX_16X16;                                          int txb_w_unit = tx_size_wide_unit[tx_size];                             int txb_h_unit = tx_size_high_unit[tx_size];                             int dc_sign = 0;                                                               int k = 0;                                                                                                                                                    do {                                                                             uint sign = (uint)(((uint8_t)a[k]) >> COEFF_CONTEXT_BITS);               Debug.Assert(sign <= 2);                                                             dc_sign += kTxbCtxSigns[sign];                                               } while (++k < txb_w_unit);                                                                                                                                   k = 0;                                                                         do {                                                                             uint sign = (uint)(((uint8_t)l[k]) >> COEFF_CONTEXT_BITS);               Debug.Assert(sign <= 2);                                                             dc_sign += kTxbCtxSigns[sign];                                               } while (++k < txb_h_unit);                                                                                                                                   txb_ctx->dc_sign_ctx =                                                             kTxbCtxDcSignContexts[dc_sign + 2 * 16];                                                                                                    if (plane == 0) {                                                                if (plane_bsize == txsize_to_bsize[tx_size]) {                                   txb_ctx->txb_skip_ctx = 0;                                                   } else {                                                                         int top = 0;                                                                   int left = 0;                                                                                                                                                 k = 0;                                                                         do {                                                                             top |= a[k];                                                                 } while (++k < txb_w_unit);                                                    top &= COEFF_CONTEXT_MASK;                                                     top = AOMMIN(top, 4);                                                                                                                                         k = 0;                                                                         do {                                                                             left |= l[k];                                                                } while (++k < txb_h_unit);                                                    left &= COEFF_CONTEXT_MASK;                                                    left = AOMMIN(left, 4);                                                                                                                                       txb_ctx->txb_skip_ctx = kTxbCtxSkipContexts[top][left];                      }                                                                            } else {                                                                         int ctx_base = get_entropy_context(tx_size, a, l);                       int ctx_offset = (num_pels_log2_lookup[plane_bsize] >                                            num_pels_log2_lookup[txsize_to_bsize[tx_size]])                                   ? 10                                                                           : 7;                                                txb_ctx->txb_skip_ctx = ctx_base + ctx_offset;                               }                                                                            }
    internal static void get_txb_ctx_32x32(BLOCK_SIZE plane_bsize, int plane, ENTROPY_CONTEXT* a, ENTROPY_CONTEXT* l, TXB_CTX* txb_ctx)
    {                                                    TX_SIZE tx_size = TX_32X32;                                          int txb_w_unit = tx_size_wide_unit[tx_size];                             int txb_h_unit = tx_size_high_unit[tx_size];                             int dc_sign = 0;                                                               int k = 0;                                                                                                                                                    do {                                                                             uint sign = (uint)(((uint8_t)a[k]) >> COEFF_CONTEXT_BITS);               Debug.Assert(sign <= 2);                                                             dc_sign += kTxbCtxSigns[sign];                                               } while (++k < txb_w_unit);                                                                                                                                   k = 0;                                                                         do {                                                                             uint sign = (uint)(((uint8_t)l[k]) >> COEFF_CONTEXT_BITS);               Debug.Assert(sign <= 2);                                                             dc_sign += kTxbCtxSigns[sign];                                               } while (++k < txb_h_unit);                                                                                                                                   txb_ctx->dc_sign_ctx =                                                             kTxbCtxDcSignContexts[dc_sign + 2 * 16];                                                                                                    if (plane == 0) {                                                                if (plane_bsize == txsize_to_bsize[tx_size]) {                                   txb_ctx->txb_skip_ctx = 0;                                                   } else {                                                                         int top = 0;                                                                   int left = 0;                                                                                                                                                 k = 0;                                                                         do {                                                                             top |= a[k];                                                                 } while (++k < txb_w_unit);                                                    top &= COEFF_CONTEXT_MASK;                                                     top = AOMMIN(top, 4);                                                                                                                                         k = 0;                                                                         do {                                                                             left |= l[k];                                                                } while (++k < txb_h_unit);                                                    left &= COEFF_CONTEXT_MASK;                                                    left = AOMMIN(left, 4);                                                                                                                                       txb_ctx->txb_skip_ctx = kTxbCtxSkipContexts[top][left];                      }                                                                            } else {                                                                         int ctx_base = get_entropy_context(tx_size, a, l);                       int ctx_offset = (num_pels_log2_lookup[plane_bsize] >                                            num_pels_log2_lookup[txsize_to_bsize[tx_size]])                                   ? 10                                                                           : 7;                                                txb_ctx->txb_skip_ctx = ctx_base + ctx_offset;                               }                                                                            }

    // Wrapper for get_txb_ctx that calls the specialized version of get_txb_ctc_*
    // so that the compiler can compile away the while loops.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void get_txb_ctx(BLOCK_SIZE plane_bsize, TX_SIZE tx_size, int plane, ENTROPY_CONTEXT* a, ENTROPY_CONTEXT* l, TXB_CTX* txb_ctx)
    {
  switch (tx_size) {
    case TX_4X4: get_txb_ctx_4x4(plane_bsize, plane, a, l, txb_ctx); break;
    case TX_8X8: get_txb_ctx_8x8(plane_bsize, plane, a, l, txb_ctx); break;
    case TX_16X16: get_txb_ctx_16x16(plane_bsize, plane, a, l, txb_ctx); break;
    case TX_32X32: get_txb_ctx_32x32(plane_bsize, plane, a, l, txb_ctx); break;
    default:
      get_txb_ctx_general(plane_bsize, tx_size, plane, a, l, txb_ctx);
      break;
  }
}

    // ---- txb_common.c ----

    // Maps a coefficient index to its index in the padded levels[] buffer,
    // which has TX_PAD_HOR bytes of padding after each column.
    private static readonly int16_t* padded_idx_h4 = Tab.I16(
        0, 1, 2, 3, 8, 9, 10, 11, 16, 17, 18, 19, 24, 25, 26, 27,
        32, 33, 34, 35, 40, 41, 42, 43, 48, 49, 50, 51, 56, 57, 58, 59,
        64, 65, 66, 67, 72, 73, 74, 75, 80, 81, 82, 83, 88, 89, 90, 91,
        96, 97, 98, 99, 104, 105, 106, 107, 112, 113, 114, 115, 120, 121, 122, 123,
        128, 129, 130, 131, 136, 137, 138, 139, 144, 145, 146, 147, 152, 153, 154, 155,
        160, 161, 162, 163, 168, 169, 170, 171, 176, 177, 178, 179, 184, 185, 186, 187,
        192, 193, 194, 195, 200, 201, 202, 203, 208, 209, 210, 211, 216, 217, 218, 219,
        224, 225, 226, 227, 232, 233, 234, 235, 240, 241, 242, 243, 248, 249, 250, 251);

    private static readonly int16_t* padded_idx_h8 = Tab.I16(
        0, 1, 2, 3, 4, 5, 6, 7, 12, 13, 14, 15, 16, 17, 18, 19,
        24, 25, 26, 27, 28, 29, 30, 31, 36, 37, 38, 39, 40, 41, 42, 43,
        48, 49, 50, 51, 52, 53, 54, 55, 60, 61, 62, 63, 64, 65, 66, 67,
        72, 73, 74, 75, 76, 77, 78, 79, 84, 85, 86, 87, 88, 89, 90, 91,
        96, 97, 98, 99, 100, 101, 102, 103, 108, 109, 110, 111, 112, 113, 114, 115,
        120, 121, 122, 123, 124, 125, 126, 127, 132, 133, 134, 135, 136, 137, 138, 139,
        144, 145, 146, 147, 148, 149, 150, 151, 156, 157, 158, 159, 160, 161, 162, 163,
        168, 169, 170, 171, 172, 173, 174, 175, 180, 181, 182, 183, 184, 185, 186, 187,
        192, 193, 194, 195, 196, 197, 198, 199, 204, 205, 206, 207, 208, 209, 210, 211,
        216, 217, 218, 219, 220, 221, 222, 223, 228, 229, 230, 231, 232, 233, 234, 235,
        240, 241, 242, 243, 244, 245, 246, 247, 252, 253, 254, 255, 256, 257, 258, 259,
        264, 265, 266, 267, 268, 269, 270, 271, 276, 277, 278, 279, 280, 281, 282, 283,
        288, 289, 290, 291, 292, 293, 294, 295, 300, 301, 302, 303, 304, 305, 306, 307,
        312, 313, 314, 315, 316, 317, 318, 319, 324, 325, 326, 327, 328, 329, 330, 331,
        336, 337, 338, 339, 340, 341, 342, 343, 348, 349, 350, 351, 352, 353, 354, 355,
        360, 361, 362, 363, 364, 365, 366, 367, 372, 373, 374, 375, 376, 377, 378, 379);

    private static readonly int16_t* padded_idx_h16 = Tab.I16(
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35,
        40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51, 52, 53, 54, 55,
        60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72, 73, 74, 75,
        80, 81, 82, 83, 84, 85, 86, 87, 88, 89, 90, 91, 92, 93, 94, 95,
        100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 114, 115,
        120, 121, 122, 123, 124, 125, 126, 127, 128, 129, 130, 131, 132, 133, 134, 135,
        140, 141, 142, 143, 144, 145, 146, 147, 148, 149, 150, 151, 152, 153, 154, 155,
        160, 161, 162, 163, 164, 165, 166, 167, 168, 169, 170, 171, 172, 173, 174, 175,
        180, 181, 182, 183, 184, 185, 186, 187, 188, 189, 190, 191, 192, 193, 194, 195,
        200, 201, 202, 203, 204, 205, 206, 207, 208, 209, 210, 211, 212, 213, 214, 215,
        220, 221, 222, 223, 224, 225, 226, 227, 228, 229, 230, 231, 232, 233, 234, 235,
        240, 241, 242, 243, 244, 245, 246, 247, 248, 249, 250, 251, 252, 253, 254, 255,
        260, 261, 262, 263, 264, 265, 266, 267, 268, 269, 270, 271, 272, 273, 274, 275,
        280, 281, 282, 283, 284, 285, 286, 287, 288, 289, 290, 291, 292, 293, 294, 295,
        300, 301, 302, 303, 304, 305, 306, 307, 308, 309, 310, 311, 312, 313, 314, 315,
        320, 321, 322, 323, 324, 325, 326, 327, 328, 329, 330, 331, 332, 333, 334, 335,
        340, 341, 342, 343, 344, 345, 346, 347, 348, 349, 350, 351, 352, 353, 354, 355,
        360, 361, 362, 363, 364, 365, 366, 367, 368, 369, 370, 371, 372, 373, 374, 375,
        380, 381, 382, 383, 384, 385, 386, 387, 388, 389, 390, 391, 392, 393, 394, 395,
        400, 401, 402, 403, 404, 405, 406, 407, 408, 409, 410, 411, 412, 413, 414, 415,
        420, 421, 422, 423, 424, 425, 426, 427, 428, 429, 430, 431, 432, 433, 434, 435,
        440, 441, 442, 443, 444, 445, 446, 447, 448, 449, 450, 451, 452, 453, 454, 455,
        460, 461, 462, 463, 464, 465, 466, 467, 468, 469, 470, 471, 472, 473, 474, 475,
        480, 481, 482, 483, 484, 485, 486, 487, 488, 489, 490, 491, 492, 493, 494, 495,
        500, 501, 502, 503, 504, 505, 506, 507, 508, 509, 510, 511, 512, 513, 514, 515,
        520, 521, 522, 523, 524, 525, 526, 527, 528, 529, 530, 531, 532, 533, 534, 535,
        540, 541, 542, 543, 544, 545, 546, 547, 548, 549, 550, 551, 552, 553, 554, 555,
        560, 561, 562, 563, 564, 565, 566, 567, 568, 569, 570, 571, 572, 573, 574, 575,
        580, 581, 582, 583, 584, 585, 586, 587, 588, 589, 590, 591, 592, 593, 594, 595,
        600, 601, 602, 603, 604, 605, 606, 607, 608, 609, 610, 611, 612, 613, 614, 615,
        620, 621, 622, 623, 624, 625, 626, 627, 628, 629, 630, 631, 632, 633, 634, 635);

    private static readonly int16_t* padded_idx_h32 = Tab.I16(
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31,
        36, 37, 38, 39, 40, 41, 42, 43, 44, 45, 46, 47, 48, 49, 50, 51,
        52, 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66, 67,
        72, 73, 74, 75, 76, 77, 78, 79, 80, 81, 82, 83, 84, 85, 86, 87,
        88, 89, 90, 91, 92, 93, 94, 95, 96, 97, 98, 99, 100, 101, 102, 103,
        108, 109, 110, 111, 112, 113, 114, 115, 116, 117, 118, 119, 120, 121, 122, 123,
        124, 125, 126, 127, 128, 129, 130, 131, 132, 133, 134, 135, 136, 137, 138, 139,
        144, 145, 146, 147, 148, 149, 150, 151, 152, 153, 154, 155, 156, 157, 158, 159,
        160, 161, 162, 163, 164, 165, 166, 167, 168, 169, 170, 171, 172, 173, 174, 175,
        180, 181, 182, 183, 184, 185, 186, 187, 188, 189, 190, 191, 192, 193, 194, 195,
        196, 197, 198, 199, 200, 201, 202, 203, 204, 205, 206, 207, 208, 209, 210, 211,
        216, 217, 218, 219, 220, 221, 222, 223, 224, 225, 226, 227, 228, 229, 230, 231,
        232, 233, 234, 235, 236, 237, 238, 239, 240, 241, 242, 243, 244, 245, 246, 247,
        252, 253, 254, 255, 256, 257, 258, 259, 260, 261, 262, 263, 264, 265, 266, 267,
        268, 269, 270, 271, 272, 273, 274, 275, 276, 277, 278, 279, 280, 281, 282, 283,
        288, 289, 290, 291, 292, 293, 294, 295, 296, 297, 298, 299, 300, 301, 302, 303,
        304, 305, 306, 307, 308, 309, 310, 311, 312, 313, 314, 315, 316, 317, 318, 319,
        324, 325, 326, 327, 328, 329, 330, 331, 332, 333, 334, 335, 336, 337, 338, 339,
        340, 341, 342, 343, 344, 345, 346, 347, 348, 349, 350, 351, 352, 353, 354, 355,
        360, 361, 362, 363, 364, 365, 366, 367, 368, 369, 370, 371, 372, 373, 374, 375,
        376, 377, 378, 379, 380, 381, 382, 383, 384, 385, 386, 387, 388, 389, 390, 391,
        396, 397, 398, 399, 400, 401, 402, 403, 404, 405, 406, 407, 408, 409, 410, 411,
        412, 413, 414, 415, 416, 417, 418, 419, 420, 421, 422, 423, 424, 425, 426, 427,
        432, 433, 434, 435, 436, 437, 438, 439, 440, 441, 442, 443, 444, 445, 446, 447,
        448, 449, 450, 451, 452, 453, 454, 455, 456, 457, 458, 459, 460, 461, 462, 463,
        468, 469, 470, 471, 472, 473, 474, 475, 476, 477, 478, 479, 480, 481, 482, 483,
        484, 485, 486, 487, 488, 489, 490, 491, 492, 493, 494, 495, 496, 497, 498, 499,
        504, 505, 506, 507, 508, 509, 510, 511, 512, 513, 514, 515, 516, 517, 518, 519,
        520, 521, 522, 523, 524, 525, 526, 527, 528, 529, 530, 531, 532, 533, 534, 535,
        540, 541, 542, 543, 544, 545, 546, 547, 548, 549, 550, 551, 552, 553, 554, 555,
        556, 557, 558, 559, 560, 561, 562, 563, 564, 565, 566, 567, 568, 569, 570, 571,
        576, 577, 578, 579, 580, 581, 582, 583, 584, 585, 586, 587, 588, 589, 590, 591,
        592, 593, 594, 595, 596, 597, 598, 599, 600, 601, 602, 603, 604, 605, 606, 607,
        612, 613, 614, 615, 616, 617, 618, 619, 620, 621, 622, 623, 624, 625, 626, 627,
        628, 629, 630, 631, 632, 633, 634, 635, 636, 637, 638, 639, 640, 641, 642, 643,
        648, 649, 650, 651, 652, 653, 654, 655, 656, 657, 658, 659, 660, 661, 662, 663,
        664, 665, 666, 667, 668, 669, 670, 671, 672, 673, 674, 675, 676, 677, 678, 679,
        684, 685, 686, 687, 688, 689, 690, 691, 692, 693, 694, 695, 696, 697, 698, 699,
        700, 701, 702, 703, 704, 705, 706, 707, 708, 709, 710, 711, 712, 713, 714, 715,
        720, 721, 722, 723, 724, 725, 726, 727, 728, 729, 730, 731, 732, 733, 734, 735,
        736, 737, 738, 739, 740, 741, 742, 743, 744, 745, 746, 747, 748, 749, 750, 751,
        756, 757, 758, 759, 760, 761, 762, 763, 764, 765, 766, 767, 768, 769, 770, 771,
        772, 773, 774, 775, 776, 777, 778, 779, 780, 781, 782, 783, 784, 785, 786, 787,
        792, 793, 794, 795, 796, 797, 798, 799, 800, 801, 802, 803, 804, 805, 806, 807,
        808, 809, 810, 811, 812, 813, 814, 815, 816, 817, 818, 819, 820, 821, 822, 823,
        828, 829, 830, 831, 832, 833, 834, 835, 836, 837, 838, 839, 840, 841, 842, 843,
        844, 845, 846, 847, 848, 849, 850, 851, 852, 853, 854, 855, 856, 857, 858, 859,
        864, 865, 866, 867, 868, 869, 870, 871, 872, 873, 874, 875, 876, 877, 878, 879,
        880, 881, 882, 883, 884, 885, 886, 887, 888, 889, 890, 891, 892, 893, 894, 895,
        900, 901, 902, 903, 904, 905, 906, 907, 908, 909, 910, 911, 912, 913, 914, 915,
        916, 917, 918, 919, 920, 921, 922, 923, 924, 925, 926, 927, 928, 929, 930, 931,
        936, 937, 938, 939, 940, 941, 942, 943, 944, 945, 946, 947, 948, 949, 950, 951,
        952, 953, 954, 955, 956, 957, 958, 959, 960, 961, 962, 963, 964, 965, 966, 967,
        972, 973, 974, 975, 976, 977, 978, 979, 980, 981, 982, 983, 984, 985, 986, 987,
        988, 989, 990, 991, 992, 993, 994, 995, 996, 997, 998, 999, 1000, 1001, 1002, 1003,
        1008, 1009, 1010, 1011, 1012, 1013, 1014, 1015, 1016, 1017, 1018, 1019, 1020, 1021, 1022, 1023,
        1024, 1025, 1026, 1027, 1028, 1029, 1030, 1031, 1032, 1033, 1034, 1035, 1036, 1037, 1038, 1039,
        1044, 1045, 1046, 1047, 1048, 1049, 1050, 1051, 1052, 1053, 1054, 1055, 1056, 1057, 1058, 1059,
        1060, 1061, 1062, 1063, 1064, 1065, 1066, 1067, 1068, 1069, 1070, 1071, 1072, 1073, 1074, 1075,
        1080, 1081, 1082, 1083, 1084, 1085, 1086, 1087, 1088, 1089, 1090, 1091, 1092, 1093, 1094, 1095,
        1096, 1097, 1098, 1099, 1100, 1101, 1102, 1103, 1104, 1105, 1106, 1107, 1108, 1109, 1110, 1111,
        1116, 1117, 1118, 1119, 1120, 1121, 1122, 1123, 1124, 1125, 1126, 1127, 1128, 1129, 1130, 1131,
        1132, 1133, 1134, 1135, 1136, 1137, 1138, 1139, 1140, 1141, 1142, 1143, 1144, 1145, 1146, 1147);

    internal static readonly int16_t** av1_txb_padded_idx = Tab.Ptrs<int16_t>(
        (nint)padded_idx_h4, (nint)padded_idx_h8, (nint)padded_idx_h16, (nint)padded_idx_h32);

    // The ctx offset table when TX is TX_CLASS_2D.
    // TX col and row indices are clamped to 4

    private static readonly int8_t* av1_nz_map_ctx_offset_4x4 = Tab.I8(
        0, 1, 6, 6, 1, 6, 6, 21, 6, 6, 21, 21, 6, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_8x8 = Tab.I8(
        0, 1, 6, 6, 21, 21, 21, 21, 1, 6, 6, 21, 21, 21, 21, 21,
        6, 6, 21, 21, 21, 21, 21, 21, 6, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_16x16 = Tab.I8(
        0, 1, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        1, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_32x32 = Tab.I8(
        0, 1, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        1, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_4x8 = Tab.I8(
        0, 11, 6, 6, 21, 21, 21, 21, 11, 11, 6, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 11, 11, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_8x16 = Tab.I8(
        0, 11, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_16x32 = Tab.I8(
        0, 11, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_32x16 = Tab.I8(
        0, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
        16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
        6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_32x64 = Tab.I8(
        0, 11, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_64x32 = Tab.I8(
        0, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
        16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
        16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
        16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
        6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_4x16 = Tab.I8(
        0, 11, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_16x4 = Tab.I8(
        0, 16, 16, 16, 16, 16, 16, 16, 6, 6, 21, 21, 6, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_8x32 = Tab.I8(
        0, 11, 6, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 6, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        11, 11, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    private static readonly int8_t* av1_nz_map_ctx_offset_32x8 = Tab.I8(
        0, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16,
        6, 6, 21, 21, 21, 21, 21, 21, 6, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21,
        21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21, 21);

    internal static readonly int8_t** av1_nz_map_ctx_offset = Tab.Ptrs<int8_t>(
        (nint)av1_nz_map_ctx_offset_4x4, (nint)av1_nz_map_ctx_offset_8x8, (nint)av1_nz_map_ctx_offset_16x16, (nint)av1_nz_map_ctx_offset_32x32,
        (nint)av1_nz_map_ctx_offset_32x32, (nint)av1_nz_map_ctx_offset_4x8, (nint)av1_nz_map_ctx_offset_16x4, (nint)av1_nz_map_ctx_offset_8x16,
        (nint)av1_nz_map_ctx_offset_32x8, (nint)av1_nz_map_ctx_offset_16x32, (nint)av1_nz_map_ctx_offset_32x16, (nint)av1_nz_map_ctx_offset_32x64,
        (nint)av1_nz_map_ctx_offset_64x32, (nint)av1_nz_map_ctx_offset_4x16, (nint)av1_nz_map_ctx_offset_16x4, (nint)av1_nz_map_ctx_offset_8x32,
        (nint)av1_nz_map_ctx_offset_32x8, (nint)av1_nz_map_ctx_offset_32x64, (nint)av1_nz_map_ctx_offset_32x16);

    internal static readonly int16_t* av1_eob_group_start = Tab.I16(
        0, 1, 2, 3, 5, 9, 17, 33, 65, 129, 257, 513);
    internal static readonly int16_t* av1_eob_offset_bits = Tab.I16(
        0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9);
}

internal unsafe struct TXB_CTX
{
    public int txb_skip_ctx;
    public int dc_sign_ctx;
}
