//-----------------------------------------------------------------------------
// Filename: idct.cs
//
// Description: Port of:
//  - av1/common/idct.h
//  - av1/common/idct.c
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
 * Copyright (c) 2016, Alliance for Open Media. All rights reserved.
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

internal static unsafe partial class idct
{
    // ---- idct.h ----
    private static readonly uint8_t* av1_get_tx_scale_tx_scale = Tab.U8(
        0, 0, 0, 1, 2, 0, 0, 0, 0, 1, 1, 2, 2, 0, 0, 0,
        0, 1, 1);


    internal const int MAX_TX_SCALE = 1;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_tx_scale(TX_SIZE tx_size)
    {
  // (pels > 256) + (pels > 1024), where pels = tx_size_2d[tx_size].
  /* static av1_get_tx_scale_tx_scale hoisted to av1_get_tx_scale_tx_scale */
  Debug.Assert(tx_size < TX_SIZES_ALL);
  return av1_get_tx_scale_tx_scale[tx_size];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void av1_inverse_transform_block(MACROBLOCKD* xd, tran_low_t* dqcoeff, int plane, TX_TYPE tx_type, TX_SIZE tx_size, uint8_t* dst, int stride, int eob, int reduced_tx_set)
    {
  if (eob == 0) return;

  Debug.Assert(eob <= av1_get_max_eob(tx_size));
  _ = plane;

  TxfmParam txfm_param;
  txfm_param.tx_type = tx_type;
  txfm_param.tx_size = tx_size;
  txfm_param.eob = eob;
  txfm_param.lossless = xd->lossless[xd->mi[0]->segment_id];
  txfm_param.bd = xd->bd;
  txfm_param.is_hbd = is_cur_buf_hbd(xd);
  _ = reduced_tx_set;

  if (UNLIKELY(txfm_param.is_hbd)) {
    av1_highbd_inv_txfm_add_c(dqcoeff, dst, stride, &txfm_param);
  } else {
    av1_inv_txfm_add_simd(dqcoeff, dst, stride, &txfm_param);
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int32_t* cast_to_int32(tran_low_t* input)
    {
    return ( int32_t *)input;
}

    // ---- idct.c ----

    // NOTE: The implementation of all inverses need to be aware of the fact
    // that input and output could be the same buffer.

    // idct
    internal static void av1_highbd_iwht4x4_add(tran_low_t* input, uint8_t* dest, int stride, int eob, int bd)
    {
  if (eob > 1)
    av1_highbd_iwht4x4_16_add_c(input, dest, stride, bd);
  else
    av1_highbd_iwht4x4_1_add_c(input, dest, stride, bd);
}

    private static void highbd_inv_txfm_add_4x4_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int eob = txfm_param->eob;
  int bd = txfm_param->bd;
  int lossless = txfm_param->lossless;
  int32_t* src = cast_to_int32(input);
  TX_TYPE tx_type = txfm_param->tx_type;
  if (lossless != 0) {
    Debug.Assert(tx_type == DCT_DCT);
    av1_highbd_iwht4x4_add(input, dest, stride, eob, bd);
    return;
  }

  av1_inv_txfm2d_add_4x4_c(src, CONVERT_TO_SHORTPTR(dest), stride, tx_type, bd);
}

    private static void highbd_inv_txfm_add_4x8_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_4x8_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                           txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_8x4_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_8x4_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                           txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_16x32_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_16x32_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                             txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_32x16_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_32x16_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                             txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_16x4_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_16x4_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                            txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_4x16_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_4x16_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                            txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_32x8_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_32x8_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                            txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_8x32_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_8x32_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                            txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_32x64_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_32x64_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                             txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_64x32_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_64x32_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                             txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_16x64_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_16x64_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                             txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_64x16_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_64x16_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                             txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_8x8_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int bd = txfm_param->bd;
  TX_TYPE tx_type = txfm_param->tx_type;
  int32_t* src = cast_to_int32(input);

  av1_inv_txfm2d_add_8x8_c(src, CONVERT_TO_SHORTPTR(dest), stride, tx_type, bd);
}

    private static void highbd_inv_txfm_add_16x16_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int bd = txfm_param->bd;
  TX_TYPE tx_type = txfm_param->tx_type;
  int32_t* src = cast_to_int32(input);

  av1_inv_txfm2d_add_16x16_c(src, CONVERT_TO_SHORTPTR(dest), stride, tx_type,
                             bd);
}

    private static void highbd_inv_txfm_add_8x16_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_8x16_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                            txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_16x8_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int32_t* src = cast_to_int32(input);
  av1_inv_txfm2d_add_16x8_c(src, CONVERT_TO_SHORTPTR(dest), stride,
                            txfm_param->tx_type, txfm_param->bd);
}

    private static void highbd_inv_txfm_add_32x32_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int bd = txfm_param->bd;
  TX_TYPE tx_type = txfm_param->tx_type;
  int32_t* src = cast_to_int32(input);

  av1_inv_txfm2d_add_32x32_c(src, CONVERT_TO_SHORTPTR(dest), stride, tx_type,
                             bd);
}

    private static void highbd_inv_txfm_add_64x64_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  int bd = txfm_param->bd;
  TX_TYPE tx_type = txfm_param->tx_type;
  int32_t* src = cast_to_int32(input);
  Debug.Assert(tx_type == DCT_DCT);
  av1_inv_txfm2d_add_64x64_c(src, CONVERT_TO_SHORTPTR(dest), stride, tx_type,
                             bd);
}

    internal static void av1_highbd_inv_txfm_add_c(tran_low_t* input, uint8_t* dest, int stride, TxfmParam* txfm_param)
    {
  TX_SIZE tx_size = txfm_param->tx_size;
  switch (tx_size) {
    case TX_32X32:
      highbd_inv_txfm_add_32x32_c(input, dest, stride, txfm_param);
      break;
    case TX_16X16:
      highbd_inv_txfm_add_16x16_c(input, dest, stride, txfm_param);
      break;
    case TX_8X8:
      highbd_inv_txfm_add_8x8_c(input, dest, stride, txfm_param);
      break;
    case TX_4X8:
      highbd_inv_txfm_add_4x8_c(input, dest, stride, txfm_param);
      break;
    case TX_8X4:
      highbd_inv_txfm_add_8x4_c(input, dest, stride, txfm_param);
      break;
    case TX_8X16:
      highbd_inv_txfm_add_8x16_c(input, dest, stride, txfm_param);
      break;
    case TX_16X8:
      highbd_inv_txfm_add_16x8_c(input, dest, stride, txfm_param);
      break;
    case TX_16X32:
      highbd_inv_txfm_add_16x32_c(input, dest, stride, txfm_param);
      break;
    case TX_32X16:
      highbd_inv_txfm_add_32x16_c(input, dest, stride, txfm_param);
      break;
    case TX_64X64:
      highbd_inv_txfm_add_64x64_c(input, dest, stride, txfm_param);
      break;
    case TX_32X64:
      highbd_inv_txfm_add_32x64_c(input, dest, stride, txfm_param);
      break;
    case TX_64X32:
      highbd_inv_txfm_add_64x32_c(input, dest, stride, txfm_param);
      break;
    case TX_16X64:
      highbd_inv_txfm_add_16x64_c(input, dest, stride, txfm_param);
      break;
    case TX_64X16:
      highbd_inv_txfm_add_64x16_c(input, dest, stride, txfm_param);
      break;
    case TX_4X4:
      // this is like av1_short_idct4x4 but has a special case around eob<=1
      // which is significant (not just an optimization) for the lossless
      // case.
      highbd_inv_txfm_add_4x4_c(input, dest, stride, txfm_param);
      break;
    case TX_16X4:
      highbd_inv_txfm_add_16x4_c(input, dest, stride, txfm_param);
      break;
    case TX_4X16:
      highbd_inv_txfm_add_4x16_c(input, dest, stride, txfm_param);
      break;
    case TX_8X32:
      highbd_inv_txfm_add_8x32_c(input, dest, stride, txfm_param);
      break;
    case TX_32X8:
      highbd_inv_txfm_add_32x8_c(input, dest, stride, txfm_param);
      break;
    default: Debug.Assert(false, "Invalid transform size"); break;
  }
}

    internal static void av1_inv_txfm_add_c(tran_low_t* dqcoeff, uint8_t* dst, int stride, TxfmParam* txfm_param)
    {
  TX_SIZE tx_size = txfm_param->tx_size;
  uint16_t* tmp = stackalloc uint16_t[MAX_TX_SQUARE];
  int tmp_stride = MAX_TX_SIZE;
  int w = tx_size_wide[tx_size];
  int h = tx_size_high[tx_size];
  for (int r = 0; r < h; ++r) {
    for (int c = 0; c < w; ++c) {
      tmp[r * tmp_stride + c] = dst[r * stride + c];
    }
  }

  av1_highbd_inv_txfm_add_c(dqcoeff, CONVERT_TO_BYTEPTR(tmp), tmp_stride,
                          txfm_param);

  for (int r = 0; r < h; ++r) {
    for (int c = 0; c < w; ++c) {
      dst[r * stride + c] = (uint8_t)tmp[r * tmp_stride + c];
    }
  }
}
}

internal unsafe struct transform_2d
{
    public transform_1d cols;
    public transform_1d rows;
}
