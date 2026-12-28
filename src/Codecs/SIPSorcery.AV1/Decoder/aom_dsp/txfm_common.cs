//-----------------------------------------------------------------------------
// Filename: txfm_common.cs
//
// Description: Port of:
//  - aom_dsp/txfm_common.h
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

internal static unsafe partial class txfm_common
{
    // ---- txfm_common.h ----

    // Constants and Macros used by all idct/dct functions
    internal const int DCT_CONST_BITS = 14;
    internal const int DCT_CONST_ROUNDING = (1 << (DCT_CONST_BITS - 1));

    internal const int UNIT_QUANT_SHIFT = 2;
    internal const int UNIT_QUANT_FACTOR = (1 << UNIT_QUANT_SHIFT);

    // block transform size
    // enum (anonymous)
    internal const int TX_4X4 = 0;
    internal const int TX_8X8 = 1;
    internal const int TX_16X16 = 2;
    internal const int TX_32X32 = 3;
    internal const int TX_64X64 = 4;
    internal const int TX_4X8 = 5;
    internal const int TX_8X4 = 6;
    internal const int TX_8X16 = 7;
    internal const int TX_16X8 = 8;
    internal const int TX_16X32 = 9;
    internal const int TX_32X16 = 10;
    internal const int TX_32X64 = 11;
    internal const int TX_64X32 = 12;
    internal const int TX_4X16 = 13;
    internal const int TX_16X4 = 14;
    internal const int TX_8X32 = 15;
    internal const int TX_32X8 = 16;
    internal const int TX_16X64 = 17;
    internal const int TX_64X16 = 18;
    internal const int TX_SIZES_ALL = 19;
    internal const int TX_SIZES = TX_4X8;
    internal const int TX_SIZES_LARGEST = TX_64X64;
    internal const int TX_INVALID = 255;

    // enum (anonymous)
    internal const int DCT_DCT = 0;
    internal const int ADST_DCT = 1;
    internal const int DCT_ADST = 2;
    internal const int ADST_ADST = 3;
    internal const int FLIPADST_DCT = 4;
    internal const int DCT_FLIPADST = 5;
    internal const int FLIPADST_FLIPADST = 6;
    internal const int ADST_FLIPADST = 7;
    internal const int FLIPADST_ADST = 8;
    internal const int IDTX = 9;
    internal const int V_DCT = 10;
    internal const int H_DCT = 11;
    internal const int V_ADST = 12;
    internal const int H_ADST = 13;
    internal const int V_FLIPADST = 14;
    internal const int H_FLIPADST = 15;
    internal const int TX_TYPES = 16;
    internal const int DCT_ADST_TX_MASK = 0x000F;
    internal const int TX_TYPE_INVALID = 255;

    // enum (anonymous)
    internal const int EXT_TX_SET_DCTONLY = 0;
    internal const int EXT_TX_SET_DCT_IDTX = 1;
    internal const int EXT_TX_SET_DTT4_IDTX = 2;
    internal const int EXT_TX_SET_DTT4_IDTX_1DDCT = 3;
    internal const int EXT_TX_SET_DTT9_IDTX_1DDCT = 4;
    internal const int EXT_TX_SET_ALL16 = 5;
    internal const int EXT_TX_SET_TYPES = 6;


    // Constants:
    //  for (int i = 1; i< 32; ++i)
    //    printf("static const int cospi_%d_64 = %.0f;\n", i,
    //           round(16384 * cos(i*PI/64)));
    // Note: sin(k*Pi/64) = cos((32-k)*Pi/64)
    internal const tran_high_t cospi_1_64 = 16364;
    internal const tran_high_t cospi_2_64 = 16305;
    internal const tran_high_t cospi_3_64 = 16207;
    internal const tran_high_t cospi_4_64 = 16069;
    internal const tran_high_t cospi_5_64 = 15893;
    internal const tran_high_t cospi_6_64 = 15679;
    internal const tran_high_t cospi_7_64 = 15426;
    internal const tran_high_t cospi_8_64 = 15137;
    internal const tran_high_t cospi_9_64 = 14811;
    internal const tran_high_t cospi_10_64 = 14449;
    internal const tran_high_t cospi_11_64 = 14053;
    internal const tran_high_t cospi_12_64 = 13623;
    internal const tran_high_t cospi_13_64 = 13160;
    internal const tran_high_t cospi_14_64 = 12665;
    internal const tran_high_t cospi_15_64 = 12140;
    internal const tran_high_t cospi_16_64 = 11585;
    internal const tran_high_t cospi_17_64 = 11003;
    internal const tran_high_t cospi_18_64 = 10394;
    internal const tran_high_t cospi_19_64 = 9760;
    internal const tran_high_t cospi_20_64 = 9102;
    internal const tran_high_t cospi_21_64 = 8423;
    internal const tran_high_t cospi_22_64 = 7723;
    internal const tran_high_t cospi_23_64 = 7005;
    internal const tran_high_t cospi_24_64 = 6270;
    internal const tran_high_t cospi_25_64 = 5520;
    internal const tran_high_t cospi_26_64 = 4756;
    internal const tran_high_t cospi_27_64 = 3981;
    internal const tran_high_t cospi_28_64 = 3196;
    internal const tran_high_t cospi_29_64 = 2404;
    internal const tran_high_t cospi_30_64 = 1606;
    internal const tran_high_t cospi_31_64 = 804;

    //  16384 * sqrt(2) * sin(kPi/9) * 2 / 3
    internal const tran_high_t sinpi_1_9 = 5283;
    internal const tran_high_t sinpi_2_9 = 9929;
    internal const tran_high_t sinpi_3_9 = 13377;
    internal const tran_high_t sinpi_4_9 = 15212;

    // 16384 * sqrt(2)
    internal const tran_high_t Sqrt2 = 23170;
    internal const tran_high_t InvSqrt2 = 11585;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static tran_high_t fdct_round_shift(tran_high_t input)
    {
  tran_high_t rv = ROUND_POWER_OF_TWO(input, DCT_CONST_BITS);
  return rv;
}

}

internal unsafe struct TxfmParam
{
    public TX_TYPE tx_type;
    public TX_SIZE tx_size;
    public int lossless;
    public int bd;
    public int is_hbd;
    public TxSetType tx_set_type;
    public int eob;
}
