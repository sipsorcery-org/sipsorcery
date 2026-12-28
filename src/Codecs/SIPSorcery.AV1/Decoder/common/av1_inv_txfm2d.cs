//-----------------------------------------------------------------------------
// Filename: av1_inv_txfm2d.cs
//
// Description: Port of:
//  - av1/common/av1_inv_txfm2d.h
//  - av1/common/av1_inv_txfm2d.c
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
 * Copyright (c) 2026, Alliance for Open Media. All rights reserved.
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

internal static unsafe partial class av1_inv_txfm2d
{
    // ---- av1_inv_txfm2d.h ----

    // ---- av1_inv_txfm2d.c ----

    internal static void av1_highbd_iwht4x4_16_add_c(tran_low_t* input, uint8_t* dest8, int stride, int bd)
    {
  /* 4-point reversible, orthonormal inverse Walsh-Hadamard in 3.5 adds,
     0.5 shifts per pixel. */
  int i;
  tran_low_t* output = stackalloc tran_low_t[16];
  tran_low_t a1; tran_low_t b1; tran_low_t c1; tran_low_t d1; tran_low_t e1;
  tran_low_t* ip = input;
  tran_low_t* op = output;
  uint16_t* dest = CONVERT_TO_SHORTPTR(dest8);

  for (i = 0; i < 4; i++) {
    a1 = ip[4 * 0] >> UNIT_QUANT_SHIFT;
    c1 = ip[4 * 1] >> UNIT_QUANT_SHIFT;
    d1 = ip[4 * 2] >> UNIT_QUANT_SHIFT;
    b1 = ip[4 * 3] >> UNIT_QUANT_SHIFT;
    a1 += c1;
    d1 -= b1;
    e1 = (a1 - d1) >> 1;
    b1 = e1 - b1;
    c1 = e1 - c1;
    a1 -= b1;
    d1 += c1;

    op[4 * 0] = a1;
    op[4 * 1] = b1;
    op[4 * 2] = c1;
    op[4 * 3] = d1;
    ip++;
    op++;
  }

  ip = output;
  for (i = 0; i < 4; i++) {
    a1 = ip[0];
    c1 = ip[1];
    d1 = ip[2];
    b1 = ip[3];
    a1 += c1;
    d1 -= b1;
    e1 = (a1 - d1) >> 1;
    b1 = e1 - b1;
    c1 = e1 - c1;
    a1 -= b1;
    d1 += c1;

    range_check_value(a1, (sbyte)(bd + 1));
    range_check_value(b1, (sbyte)(bd + 1));
    range_check_value(c1, (sbyte)(bd + 1));
    range_check_value(d1, (sbyte)(bd + 1));

    dest[stride * 0] = highbd_clip_pixel_add(dest[stride * 0], a1, bd);
    dest[stride * 1] = highbd_clip_pixel_add(dest[stride * 1], b1, bd);
    dest[stride * 2] = highbd_clip_pixel_add(dest[stride * 2], c1, bd);
    dest[stride * 3] = highbd_clip_pixel_add(dest[stride * 3], d1, bd);

    ip += 4;
    dest++;
  }
}

    internal static void av1_highbd_iwht4x4_1_add_c(tran_low_t* @in, uint8_t* dest8, int dest_stride, int bd)
    {
  int i;
  tran_low_t a1; tran_low_t e1;
  tran_low_t* tmp = stackalloc tran_low_t[4];
  tran_low_t* ip = @in;
  tran_low_t* op = tmp;
  uint16_t* dest = CONVERT_TO_SHORTPTR(dest8);
  _ = bd;

  a1 = ip[0 * 4] >> UNIT_QUANT_SHIFT;
  e1 = a1 >> 1;
  a1 -= e1;
  op[0] = a1;
  op[1] = op[2] = op[3] = e1;

  ip = tmp;
  for (i = 0; i < 4; i++) {
    e1 = ip[0] >> 1;
    a1 = ip[0] - e1;
    dest[dest_stride * 0] =
        highbd_clip_pixel_add(dest[dest_stride * 0], a1, bd);
    dest[dest_stride * 1] =
        highbd_clip_pixel_add(dest[dest_stride * 1], e1, bd);
    dest[dest_stride * 2] =
        highbd_clip_pixel_add(dest[dest_stride * 2], e1, bd);
    dest[dest_stride * 3] =
        highbd_clip_pixel_add(dest[dest_stride * 3], e1, bd);
    ip++;
    dest++;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TxfmFunc inv_txfm_type_to_func(TXFM_TYPE txfm_type)
    {
  switch (txfm_type) {
    case TXFM_TYPE_DCT4: return &av1_idct4;
    case TXFM_TYPE_DCT8: return &av1_idct8;
    case TXFM_TYPE_DCT16: return &av1_idct16;
    case TXFM_TYPE_DCT32: return &av1_idct32;
    case TXFM_TYPE_DCT64: return &av1_idct64;
    case TXFM_TYPE_ADST4: return &av1_iadst4;
    case TXFM_TYPE_ADST8: return &av1_iadst8;
    case TXFM_TYPE_ADST16: return &av1_iadst16;
    case TXFM_TYPE_IDENTITY4: return &av1_iidentity4_c;
    case TXFM_TYPE_IDENTITY8: return &av1_iidentity8_c;
    case TXFM_TYPE_IDENTITY16: return &av1_iidentity16_c;
    case TXFM_TYPE_IDENTITY32: return &av1_iidentity32_c;
    default: Debug.Assert(0 != 0); return null;
  }
}

    private static readonly int8_t* iadst4_range = Tab.I8(
        0, 1, 0, 0, 0, 0, 0);

    internal static void av1_get_inv_txfm_cfg(TX_TYPE tx_type, TX_SIZE tx_size, TXFM_2D_FLIP_CFG* cfg)
    {
  Debug.Assert(cfg != null);
  cfg->tx_size = tx_size;
  memset(cfg->stage_range_col, 0, (12 * sizeof(int8_t)));
  memset(cfg->stage_range_row, 0, (12 * sizeof(int8_t)));
  set_flip_cfg(tx_type, cfg);
  TX_TYPE_1D tx_type_1d_col = vtx_tab[tx_type];
  TX_TYPE_1D tx_type_1d_row = htx_tab[tx_type];
  cfg->shift = (sbyte*)&av1_inv_txfm_shift_ls[tx_size];
  int txw_idx = get_txw_idx(tx_size);
  int txh_idx = get_txh_idx(tx_size);
  cfg->cos_bit_col = INV_COS_BIT;
  cfg->cos_bit_row = INV_COS_BIT;
  cfg->txfm_type_col = av1_txfm_type_ls[txh_idx][tx_type_1d_col];
  if (cfg->txfm_type_col == TXFM_TYPE_ADST4) {
    memcpy(cfg->stage_range_col, iadst4_range, (7 * sizeof(int8_t)));
  }
  cfg->txfm_type_row = av1_txfm_type_ls[txw_idx][tx_type_1d_row];
  if (cfg->txfm_type_row == TXFM_TYPE_ADST4) {
    memcpy(cfg->stage_range_row, iadst4_range, (7 * sizeof(int8_t)));
  }
  cfg->stage_num_col = av1_txfm_stage_num_list[cfg->txfm_type_col];
  cfg->stage_num_row = av1_txfm_stage_num_list[cfg->txfm_type_row];
}

    internal static void av1_gen_inv_stage_range(int8_t* stage_range_col, int8_t* stage_range_row, TXFM_2D_FLIP_CFG* cfg, TX_SIZE tx_size, int bd)
    {
  int fwd_shift = inv_start_range[tx_size];
  int8_t* shift = cfg->shift;
  int8_t opt_range_row; int8_t opt_range_col;
  if (bd == 8) {
    opt_range_row = 16;
    opt_range_col = 16;
  } else if (bd == 10) {
    opt_range_row = 18;
    opt_range_col = 16;
  } else {
    Debug.Assert(bd == 12);
    opt_range_row = 20;
    opt_range_col = 18;
  }
  // i < MAX_TXFM_STAGE_NUM will mute above array bounds warning
  for (int i = 0; i < cfg->stage_num_row && i < MAX_TXFM_STAGE_NUM; ++i) {
    int real_range_row = cfg->stage_range_row[i] + fwd_shift + bd + 1;
    _ = real_range_row;
    if (cfg->txfm_type_row == TXFM_TYPE_ADST4 && i == 1) {
      // the adst4 may use 1 extra bit on top of opt_range_row at stage 1
      // so opt_range_row >= real_range_row will not hold
      stage_range_row[i] = opt_range_row;
    } else {
      Debug.Assert(opt_range_row >= real_range_row);
      stage_range_row[i] = opt_range_row;
    }
  }
  // i < MAX_TXFM_STAGE_NUM will mute above array bounds warning
  for (int i = 0; i < cfg->stage_num_col && i < MAX_TXFM_STAGE_NUM; ++i) {
    int real_range_col = cfg->stage_range_col[i] + fwd_shift + shift[0] + bd + 1;
    _ = real_range_col;
    if (cfg->txfm_type_col == TXFM_TYPE_ADST4 && i == 1) {
      // the adst4 may use 1 extra bit on top of opt_range_col at stage 1
      // so opt_range_col >= real_range_col will not hold
      stage_range_col[i] = opt_range_col;
    } else {
      Debug.Assert(opt_range_col >= real_range_col);
      stage_range_col[i] = opt_range_col;
    }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void inv_txfm2d_add_c(int32_t* input, uint16_t* output, int stride, TXFM_2D_FLIP_CFG* cfg, int32_t* txfm_buf, TX_SIZE tx_size, int bd)
    {
  // Note when assigning txfm_size_col, we use the txfm_size from the
  // row configuration and vice versa. This is intentionally done to
  // accurately perform rectangular transforms. When the transform is
  // rectangular, the number of columns will be the same as the
  // txfm_size stored in the row cfg struct. It will make no difference
  // for square transforms.
  int txfm_size_col = tx_size_wide[cfg->tx_size];
  int txfm_size_row = tx_size_high[cfg->tx_size];
  // Take the shift from the larger dimension in the rectangular case.
  int8_t* shift = cfg->shift;
  int rect_type = get_rect_tx_log_ratio(txfm_size_col, txfm_size_row);
  int8_t* stage_range_row = stackalloc int8_t[MAX_TXFM_STAGE_NUM];
  int8_t* stage_range_col = stackalloc int8_t[MAX_TXFM_STAGE_NUM];
  Debug.Assert(cfg->stage_num_row <= MAX_TXFM_STAGE_NUM);
  Debug.Assert(cfg->stage_num_col <= MAX_TXFM_STAGE_NUM);
  av1_gen_inv_stage_range(stage_range_col, stage_range_row, cfg, tx_size, bd);

  int8_t cos_bit_col = cfg->cos_bit_col;
  int8_t cos_bit_row = cfg->cos_bit_row;
  TxfmFunc txfm_func_col = inv_txfm_type_to_func(cfg->txfm_type_col);
  TxfmFunc txfm_func_row = inv_txfm_type_to_func(cfg->txfm_type_row);

  // txfm_buf's length is  txfm_size_row * txfm_size_col + 2 *
  // AOMMAX(txfm_size_row, txfm_size_col)
  // it is used for intermediate data buffering
  int buf_offset = AOMMAX(txfm_size_row, txfm_size_col);
  int32_t* temp_in = txfm_buf;
  int32_t* temp_out = temp_in + buf_offset;
  int32_t* buf = temp_out + buf_offset;
  int32_t* buf_ptr = buf;
  int c; int r;

  // Rows
  for (r = 0; r < txfm_size_row; ++r) {
    if (abs(rect_type) == 1) {
      for (c = 0; c < txfm_size_col; ++c) {
        temp_in[c] = round_shift(
            (int64_t)input[c * txfm_size_row + r] * NewInvSqrt2, NewSqrt2Bits);
      }
      clamp_buf(temp_in, txfm_size_col, (sbyte)(bd + 8));
      txfm_func_row(temp_in, buf_ptr, cos_bit_row, stage_range_row);
    } else {
      for (c = 0; c < txfm_size_col; ++c) {
        temp_in[c] = input[c * txfm_size_row + r];
      }
      clamp_buf(temp_in, txfm_size_col, (sbyte)(bd + 8));
      txfm_func_row(temp_in, buf_ptr, cos_bit_row, stage_range_row);
    }
    av1_round_shift_array_c(buf_ptr, txfm_size_col, -shift[0]);
    buf_ptr += txfm_size_col;
  }

  // Columns
  for (c = 0; c < txfm_size_col; ++c) {
    if (cfg->lr_flip == 0) {
      for (r = 0; r < txfm_size_row; ++r)
        temp_in[r] = buf[r * txfm_size_col + c];
    } else {
      // flip left right
      for (r = 0; r < txfm_size_row; ++r)
        temp_in[r] = buf[r * txfm_size_col + (txfm_size_col - c - 1)];
    }
    clamp_buf(temp_in, txfm_size_row, (sbyte)(AOMMAX(bd + 6, 16)));
    txfm_func_col(temp_in, temp_out, cos_bit_col, stage_range_col);
    av1_round_shift_array_c(temp_out, txfm_size_row, -shift[1]);
    if (cfg->ud_flip == 0) {
      for (r = 0; r < txfm_size_row; ++r) {
        output[r * stride + c] =
            highbd_clip_pixel_add(output[r * stride + c], temp_out[r], bd);
      }
    } else {
      // flip upside down
      for (r = 0; r < txfm_size_row; ++r) {
        output[r * stride + c] = highbd_clip_pixel_add(
            output[r * stride + c], temp_out[txfm_size_row - r - 1], bd);
      }
    }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void inv_txfm2d_add_facade(int32_t* input, uint16_t* output, int stride, int32_t* txfm_buf, TX_TYPE tx_type, TX_SIZE tx_size, int bd)
    {
  TXFM_2D_FLIP_CFG cfg;
  av1_get_inv_txfm_cfg(tx_type, tx_size, &cfg);
  // Forward shift sum uses larger square size, to be consistent with what
  // av1_gen_inv_stage_range() does for inverse shifts.
  inv_txfm2d_add_c(input, output, stride, &cfg, txfm_buf, tx_size, bd);
}

    internal static void av1_inv_txfm2d_add_4x8_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[4*8+8+8];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_4X8, bd);
}

    internal static void av1_inv_txfm2d_add_8x4_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[8*4+8+8];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_8X4, bd);
}

    internal static void av1_inv_txfm2d_add_8x16_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[8*16+16+16];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_8X16, bd);
}

    internal static void av1_inv_txfm2d_add_16x8_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[16*8+16+16];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_16X8, bd);
}

    internal static void av1_inv_txfm2d_add_16x32_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[16*32+32+32];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_16X32, bd);
}

    internal static void av1_inv_txfm2d_add_32x16_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[32*16+32+32];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_32X16, bd);
}

    internal static void av1_inv_txfm2d_add_4x4_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[4*4+4+4];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_4X4, bd);
}

    internal static void av1_inv_txfm2d_add_8x8_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[8*8+8+8];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_8X8, bd);
}

    internal static void av1_inv_txfm2d_add_16x16_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[16*16+16+16];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_16X16, bd);
}

    internal static void av1_inv_txfm2d_add_32x32_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[32*32+32+32];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_32X32, bd);
}

    internal static void av1_inv_txfm2d_add_64x64_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  // TODO(urvang): Can the same array be reused, instead of using a new array?
  // Remap 32x32 input into a modified 64x64 by:
  // - Copying over these values in top-left 32x32 locations.
  // - Setting the rest of the locations to 0.
  int32_t* mod_input = stackalloc int32_t[64*64];
  for (int col = 0; col < 32; ++col) {
    memcpy(mod_input + col * 64, input + col * 32, 32 * sizeof(int32_t));
    memset(mod_input + col * 64 + 32, 0, 32 * sizeof(int32_t));
  }
  memset(mod_input + 32 * 64, 0, 32 * 64 * sizeof(int32_t));
  int* txfm_buf = stackalloc int[64*64+64+64];
  inv_txfm2d_add_facade(mod_input, output, stride, txfm_buf, tx_type, TX_64X64,
                        bd);
}

    internal static void av1_inv_txfm2d_add_64x32_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  // Remap 32x32 input into a modified 64x32 by:
  // - Copying over these values in top-left 32x32 locations.
  // - Setting the rest of the locations to 0.
  int32_t* mod_input = stackalloc int32_t[32*64];
  memcpy(mod_input, input, 32 * 32 * sizeof(int32_t));
  memset(mod_input + 32 * 32, 0, 32 * 32 * sizeof(int32_t));
  int* txfm_buf = stackalloc int[64*32+64+64];
  inv_txfm2d_add_facade(mod_input, output, stride, txfm_buf, tx_type, TX_64X32,
                        bd);
}

    internal static void av1_inv_txfm2d_add_32x64_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  // Remap 32x32 input into a modified 32x64 input by:
  // - Copying over these values in top-left 32x32 locations.
  // - Setting the rest of the locations to 0.
  int32_t* mod_input = stackalloc int32_t[64*32];
  for (int col = 0; col < 32; ++col) {
    memcpy(mod_input + col * 64, input + col * 32, 32 * sizeof(int32_t));
    memset(mod_input + col * 64 + 32, 0, 32 * sizeof(int32_t));
  }
  int* txfm_buf = stackalloc int[64*32+64+64];
  inv_txfm2d_add_facade(mod_input, output, stride, txfm_buf, tx_type, TX_32X64,
                        bd);
}

    internal static void av1_inv_txfm2d_add_16x64_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  // Remap 16x32 input into a modified 16x64 input by:
  // - Copying over these values in top-left 16x32 locations.
  // - Setting the rest of the locations to 0.
  int32_t* mod_input = stackalloc int32_t[64*16];
  for (int col = 0; col < 16; ++col) {
    memcpy(mod_input + col * 64, input + col * 32, 32 * sizeof(int32_t));
    memset(mod_input + col * 64 + 32, 0, 32 * sizeof(int32_t));
  }
  int* txfm_buf = stackalloc int[16*64+64+64];
  inv_txfm2d_add_facade(mod_input, output, stride, txfm_buf, tx_type, TX_16X64,
                        bd);
}

    internal static void av1_inv_txfm2d_add_64x16_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  // Remap 32x16 input into a modified 64x16 by:
  // - Copying over these values in top-left 32x16 locations.
  // - Setting the rest of the locations to 0.
  int32_t* mod_input = stackalloc int32_t[16*64];
  memcpy(mod_input, input, 16 * 32 * sizeof(int32_t));
  memset(mod_input + 16 * 32, 0, 16 * 32 * sizeof(int32_t));
  int* txfm_buf = stackalloc int[16*64+64+64];
  inv_txfm2d_add_facade(mod_input, output, stride, txfm_buf, tx_type, TX_64X16,
                        bd);
}

    internal static void av1_inv_txfm2d_add_4x16_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[4*16+16+16];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_4X16, bd);
}

    internal static void av1_inv_txfm2d_add_16x4_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[4*16+16+16];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_16X4, bd);
}

    internal static void av1_inv_txfm2d_add_8x32_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[8*32+32+32];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_8X32, bd);
}

    internal static void av1_inv_txfm2d_add_32x8_c(int32_t* input, uint16_t* output, int stride, TX_TYPE tx_type, int bd)
    {
  int* txfm_buf = stackalloc int[8*32+32+32];
  inv_txfm2d_add_facade(input, output, stride, txfm_buf, tx_type, TX_32X8, bd);
}
}
