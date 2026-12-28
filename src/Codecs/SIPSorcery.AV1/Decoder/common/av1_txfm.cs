//-----------------------------------------------------------------------------
// Filename: av1_txfm.cs
//
// Description: Port of:
//  - av1/common/av1_txfm.h
//  - av1/common/av1_txfm.c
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

internal static unsafe partial class av1_txfm
{
    // ---- av1_txfm.h ----
    private static readonly A64<int32_t>* cospi_arr_av1_cospi_arr_data_inline = Tab.Make<A64<int32_t>, int>(
        1024, 1024, 1023, 1021, 1019, 1016, 1013, 1009, 1004, 999, 993, 987, 980, 972, 964, 955,
        946, 936, 926, 915, 903, 891, 878, 865, 851, 837, 822, 807, 792, 775, 759, 742,
        724, 706, 688, 669, 650, 630, 610, 590, 569, 548, 526, 505, 483, 460, 438, 415,
        392, 369, 345, 321, 297, 273, 249, 224, 200, 175, 150, 125, 100, 75, 50, 25,
        2048, 2047, 2046, 2042, 2038, 2033, 2026, 2018, 2009, 1998, 1987, 1974, 1960, 1945, 1928, 1911,
        1892, 1872, 1851, 1829, 1806, 1782, 1757, 1730, 1703, 1674, 1645, 1615, 1583, 1551, 1517, 1483,
        1448, 1412, 1375, 1338, 1299, 1260, 1220, 1179, 1138, 1096, 1053, 1009, 965, 921, 876, 830,
        784, 737, 690, 642, 595, 546, 498, 449, 400, 350, 301, 251, 201, 151, 100, 50,
        4096, 4095, 4091, 4085, 4076, 4065, 4052, 4036, 4017, 3996, 3973, 3948, 3920, 3889, 3857, 3822,
        3784, 3745, 3703, 3659, 3612, 3564, 3513, 3461, 3406, 3349, 3290, 3229, 3166, 3102, 3035, 2967,
        2896, 2824, 2751, 2675, 2598, 2520, 2440, 2359, 2276, 2191, 2106, 2019, 1931, 1842, 1751, 1660,
        1567, 1474, 1380, 1285, 1189, 1092, 995, 897, 799, 700, 601, 501, 401, 301, 201, 101,
        8192, 8190, 8182, 8170, 8153, 8130, 8103, 8071, 8035, 7993, 7946, 7895, 7839, 7779, 7713, 7643,
        7568, 7489, 7405, 7317, 7225, 7128, 7027, 6921, 6811, 6698, 6580, 6458, 6333, 6203, 6070, 5933,
        5793, 5649, 5501, 5351, 5197, 5040, 4880, 4717, 4551, 4383, 4212, 4038, 3862, 3683, 3503, 3320,
        3135, 2948, 2760, 2570, 2378, 2185, 1990, 1795, 1598, 1401, 1202, 1003, 803, 603, 402, 201);
    private static readonly A5<int32_t>* sinpi_arr_av1_sinpi_arr_data_inline = Tab.Make<A5<int32_t>, int>(
        0, 330, 621, 836, 951, 0, 660, 1241, 1672, 1901, 0, 1321, 2482, 3344, 3803, 0,
        2642, 4964, 6689, 7606);

    internal const int MAX_TXFM_STAGE_NUM = 12;

    internal const int cos_bit_min = 10;

    internal const int NewSqrt2Bits = ((int32_t)12);
    // 2^12 * sqrt(2)
    internal const int32_t NewSqrt2 = 5793;
    // 2^12 / sqrt(2)
    internal const int32_t NewInvSqrt2 = 2896;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int32_t* cospi_arr(int n)
    {
  /* static cospi_arr_av1_cospi_arr_data_inline hoisted to cospi_arr_av1_cospi_arr_data_inline */
  return (int*)&cospi_arr_av1_cospi_arr_data_inline[n - cos_bit_min];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int32_t* sinpi_arr(int n)
    {
  /* static sinpi_arr_av1_sinpi_arr_data_inline hoisted to sinpi_arr_av1_sinpi_arr_data_inline */
  return (int*)&sinpi_arr_av1_sinpi_arr_data_inline[n - cos_bit_min];
}

    // The reduced bit-width and permuted arrays are only used in the Arm Neon
    // implementations in av1_fwd_txfm2d_neon.c and highbd_fwd_txfm_neon.c for now.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int32_t range_check_value(int32_t value, int8_t bit)
    {
  _ = bit;
  return value;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int64_t range_check_value64(int64_t value, int8_t bit)
    {
  _ = bit;
  return value;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int32_t round_shift(int64_t value, int bit)
    {
  Debug.Assert(bit >= 1);
  return (int32_t)((value + (1L << (bit - 1))) >> bit);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int32_t half_btf(int32_t w0, int32_t in0, int32_t w1, int32_t in1, int bit)
    {
  int64_t result_64 = (int64_t)(w0 * in0) + (int64_t)(w1 * in1);
  int64_t intermediate = result_64 + (1L << (bit - 1));
  // NOTE(rachelbarker): The value 'result_64' may not necessarily fit
  // into 32 bits. However, the result of this function is nominally
  // ROUND_POWER_OF_TWO_64(result_64, bit)
  // and that is required to fit into stage_range[stage] many bits
  // (checked by range_check_buf()).
  //
  // Here we've unpacked that rounding operation, and it can be shown
  // that the value of 'intermediate' here *does* fit into 32 bits
  // for any conformant bitstream.
  // The upshot is that, if you do all this calculation using
  // wrapping 32-bit arithmetic instead of (non-wrapping) 64-bit arithmetic,
  // then you'll still get the correct result.
  // To provide a check on this logic, we assert that 'intermediate'
  // would fit into an int32 if range checking is enabled.
  return (int32_t)(intermediate >> bit);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint16_t highbd_clip_pixel_add(uint16_t dest, tran_high_t trans, int bd)
    {
  return clip_pixel_highbd(dest + (int)trans, bd);
}

    // enum (anonymous)
    internal const int TXFM_TYPE_DCT4 = 0;
    internal const int TXFM_TYPE_DCT8 = 1;
    internal const int TXFM_TYPE_DCT16 = 2;
    internal const int TXFM_TYPE_DCT32 = 3;
    internal const int TXFM_TYPE_DCT64 = 4;
    internal const int TXFM_TYPE_ADST4 = 5;
    internal const int TXFM_TYPE_ADST8 = 6;
    internal const int TXFM_TYPE_ADST16 = 7;
    internal const int TXFM_TYPE_IDENTITY4 = 8;
    internal const int TXFM_TYPE_IDENTITY8 = 9;
    internal const int TXFM_TYPE_IDENTITY16 = 10;
    internal const int TXFM_TYPE_IDENTITY32 = 11;
    internal const int TXFM_TYPES = 12;
    internal const int TXFM_TYPE_INVALID = 13;


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void get_flip_cfg(TX_TYPE tx_type, int* ud_flip, int* lr_flip)
    {
  Debug.Assert((uint)tx_type < TX_TYPES);
  // ud_flip is 1 for FLIPADST_DCT (4), FLIPADST_FLIPADST (6),
  // FLIPADST_ADST (8), V_FLIPADST (14) -> mask 0x4150.
  // lr_flip is 1 for DCT_FLIPADST (5), FLIPADST_FLIPADST (6),
  // ADST_FLIPADST (7), H_FLIPADST (15) -> mask 0x80E0.
  *ud_flip = (0x4150 >> tx_type) & 1;
  *lr_flip = (0x80E0 >> tx_type) & 1;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_flip_cfg(TX_TYPE tx_type, TXFM_2D_FLIP_CFG* cfg)
    {
  get_flip_cfg(tx_type, &cfg->ud_flip, &cfg->lr_flip);
}

    // Utility function that returns the log of the ratio of the col and row
    // sizes.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_rect_tx_log_ratio(int col, int row)
    {
  if (col == row) return 0;
  if (col > row) {
    if (col == row * 2) return 1;
    if (col == row * 4) return 2;
    Debug.Assert(false, "Unsupported transform size");
  } else {
    if (row == col * 2) return -1;
    if (row == col * 4) return -2;
    Debug.Assert(false, "Unsupported transform size");
  }
  return 0;  // Invalid
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_txw_idx(TX_SIZE tx_size)
    {
  return tx_size_wide_log2[tx_size] - tx_size_wide_log2[0];
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_txh_idx(TX_SIZE tx_size)
    {
  return tx_size_high_log2[tx_size] - tx_size_high_log2[0];
}

    internal const int MAX_TXWH_IDX = 5;

    // ---- av1_txfm.c ----

    // av1_cospi_arr[i][j] = (int)round(cos(PI*j/128) * (1<<(cos_bit_min+i)));
    internal static readonly A64<int32_t>* av1_cospi_arr_data = Tab.Make<A64<int32_t>, int>(
        1024, 1024, 1023, 1021, 1019, 1016, 1013, 1009, 1004, 999, 993, 987, 980, 972, 964, 955,
        946, 936, 926, 915, 903, 891, 878, 865, 851, 837, 822, 807, 792, 775, 759, 742,
        724, 706, 688, 669, 650, 630, 610, 590, 569, 548, 526, 505, 483, 460, 438, 415,
        392, 369, 345, 321, 297, 273, 249, 224, 200, 175, 150, 125, 100, 75, 50, 25,
        2048, 2047, 2046, 2042, 2038, 2033, 2026, 2018, 2009, 1998, 1987, 1974, 1960, 1945, 1928, 1911,
        1892, 1872, 1851, 1829, 1806, 1782, 1757, 1730, 1703, 1674, 1645, 1615, 1583, 1551, 1517, 1483,
        1448, 1412, 1375, 1338, 1299, 1260, 1220, 1179, 1138, 1096, 1053, 1009, 965, 921, 876, 830,
        784, 737, 690, 642, 595, 546, 498, 449, 400, 350, 301, 251, 201, 151, 100, 50,
        4096, 4095, 4091, 4085, 4076, 4065, 4052, 4036, 4017, 3996, 3973, 3948, 3920, 3889, 3857, 3822,
        3784, 3745, 3703, 3659, 3612, 3564, 3513, 3461, 3406, 3349, 3290, 3229, 3166, 3102, 3035, 2967,
        2896, 2824, 2751, 2675, 2598, 2520, 2440, 2359, 2276, 2191, 2106, 2019, 1931, 1842, 1751, 1660,
        1567, 1474, 1380, 1285, 1189, 1092, 995, 897, 799, 700, 601, 501, 401, 301, 201, 101,
        8192, 8190, 8182, 8170, 8153, 8130, 8103, 8071, 8035, 7993, 7946, 7895, 7839, 7779, 7713, 7643,
        7568, 7489, 7405, 7317, 7225, 7128, 7027, 6921, 6811, 6698, 6580, 6458, 6333, 6203, 6070, 5933,
        5793, 5649, 5501, 5351, 5197, 5040, 4880, 4717, 4551, 4383, 4212, 4038, 3862, 3683, 3503, 3320,
        3135, 2948, 2760, 2570, 2378, 2185, 1990, 1795, 1598, 1401, 1202, 1003, 803, 603, 402, 201);

    // av1_sinpi_arr_data[i][j] = (int)round((sqrt(2) * sin(j*Pi/9) * 2 / 3) * (1
    // << (cos_bit_min + i))) modified so that elements j=1,2 sum to element j=4.
    internal static readonly A5<int32_t>* av1_sinpi_arr_data = Tab.Make<A5<int32_t>, int>(
        0, 330, 621, 836, 951, 0, 660, 1241, 1672, 1901, 0, 1321, 2482, 3344, 3803, 0,
        2642, 4964, 6689, 7606);

    // The reduced bit-width arrays are only used in the Arm Neon implementations
    // in av1_fwd_txfm2d_neon.c for now.

    internal static void av1_round_shift_array_c(int32_t* arr, int size, int bit)
    {
  int i;
  if (bit == 0) {
    return;
  } else {
    if (bit > 0) {
      for (i = 0; i < size; i++) {
        arr[i] = round_shift(arr[i], bit);
      }
    } else {
      for (i = 0; i < size; i++) {
        arr[i] = (int32_t)clamp64(((int64_t)1 << (-bit)) * arr[i], INT32_MIN,
                                  INT32_MAX);
      }
    }
  }
}

    internal static readonly A4<TXFM_TYPE>* av1_txfm_type_ls = Tab.Make<A4<TXFM_TYPE>, byte>(
        TXFM_TYPE_DCT4, TXFM_TYPE_ADST4, TXFM_TYPE_ADST4, TXFM_TYPE_IDENTITY4, TXFM_TYPE_DCT8, TXFM_TYPE_ADST8, TXFM_TYPE_ADST8, TXFM_TYPE_IDENTITY8, TXFM_TYPE_DCT16, TXFM_TYPE_ADST16, TXFM_TYPE_ADST16, TXFM_TYPE_IDENTITY16, TXFM_TYPE_DCT32, TXFM_TYPE_INVALID, TXFM_TYPE_INVALID, TXFM_TYPE_IDENTITY32,
        TXFM_TYPE_DCT64, TXFM_TYPE_INVALID, TXFM_TYPE_INVALID, TXFM_TYPE_INVALID);

    internal static readonly int8_t* av1_txfm_stage_num_list = Tab.I8(
        4, 6, 8, 10, 12, 7, 8, 10, 1, 1, 1, 1);

    internal static void av1_range_check_buf(int32_t stage, int32_t* input, int32_t* buf, int32_t size, int8_t bit)
    {
  _ = stage;
  _ = input;
  _ = buf;
  _ = size;
  _ = bit;
}
}

internal unsafe struct TXFM_2D_FLIP_CFG
{
    public TX_SIZE tx_size;
    public int ud_flip;
    public int lr_flip;
    public int8_t* shift;
    public int8_t cos_bit_col;
    public int8_t cos_bit_row;
    public fixed int8_t stage_range_col[MAX_TXFM_STAGE_NUM];
    public fixed int8_t stage_range_row[MAX_TXFM_STAGE_NUM];
    public TXFM_TYPE txfm_type_col;
    public TXFM_TYPE txfm_type_row;
    public int stage_num_col;
    public int stage_num_row;
}
