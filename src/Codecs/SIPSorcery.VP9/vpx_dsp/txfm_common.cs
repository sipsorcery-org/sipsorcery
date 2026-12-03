//-----------------------------------------------------------------------------
// Filename: txfm_common.cs
//
// Description: Port of:
//  - vpx_dsp/txfm_common.h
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
 *  Copyright (c) 2015 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class txfm_common
{
    // ---- txfm_common.h ----

    // Constants and Macros used by all idct/dct functions
    internal const int DCT_CONST_BITS = 14;
    internal const int DCT_CONST_ROUNDING = (1 << (DCT_CONST_BITS - 1));

    internal const int UNIT_QUANT_SHIFT = 2;
    internal const int UNIT_QUANT_FACTOR = (1 << UNIT_QUANT_SHIFT);

    // Constants:
    //  for (int i = 1; i< 32; ++i)
    //    printf("static const int cospi_%d_64 = %.0f;\n", i,
    //           round(16384 * cos(i*M_PI/64)));
    // Note: sin(k*Pi/64) = cos((32-k)*Pi/64)
    internal const tran_coef_t cospi_1_64 = 16364;
    internal const tran_coef_t cospi_2_64 = 16305;
    internal const tran_coef_t cospi_3_64 = 16207;
    internal const tran_coef_t cospi_4_64 = 16069;
    internal const tran_coef_t cospi_5_64 = 15893;
    internal const tran_coef_t cospi_6_64 = 15679;
    internal const tran_coef_t cospi_7_64 = 15426;
    internal const tran_coef_t cospi_8_64 = 15137;
    internal const tran_coef_t cospi_9_64 = 14811;
    internal const tran_coef_t cospi_10_64 = 14449;
    internal const tran_coef_t cospi_11_64 = 14053;
    internal const tran_coef_t cospi_12_64 = 13623;
    internal const tran_coef_t cospi_13_64 = 13160;
    internal const tran_coef_t cospi_14_64 = 12665;
    internal const tran_coef_t cospi_15_64 = 12140;
    internal const tran_coef_t cospi_16_64 = 11585;
    internal const tran_coef_t cospi_17_64 = 11003;
    internal const tran_coef_t cospi_18_64 = 10394;
    internal const tran_coef_t cospi_19_64 = 9760;
    internal const tran_coef_t cospi_20_64 = 9102;
    internal const tran_coef_t cospi_21_64 = 8423;
    internal const tran_coef_t cospi_22_64 = 7723;
    internal const tran_coef_t cospi_23_64 = 7005;
    internal const tran_coef_t cospi_24_64 = 6270;
    internal const tran_coef_t cospi_25_64 = 5520;
    internal const tran_coef_t cospi_26_64 = 4756;
    internal const tran_coef_t cospi_27_64 = 3981;
    internal const tran_coef_t cospi_28_64 = 3196;
    internal const tran_coef_t cospi_29_64 = 2404;
    internal const tran_coef_t cospi_30_64 = 1606;
    internal const tran_coef_t cospi_31_64 = 804;

    //  16384 * sqrt(2) * sin(kPi/9) * 2 / 3
    internal const tran_coef_t sinpi_1_9 = 5283;
    internal const tran_coef_t sinpi_2_9 = 9929;
    internal const tran_coef_t sinpi_3_9 = 13377;
    internal const tran_coef_t sinpi_4_9 = 15212;

}
