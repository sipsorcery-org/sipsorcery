//-----------------------------------------------------------------------------
// Filename: av1_inv_txfm1d_cfg.cs
//
// Description: Port of:
//  - av1/common/av1_inv_txfm1d_cfg.h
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

internal static unsafe partial class av1_inv_txfm1d_cfg
{
    // ---- av1_inv_txfm1d_cfg.h ----

    // sum of fwd_shift_##
    internal static readonly int8_t* inv_start_range = Tab.I8(
        5, 6, 7, 7, 7, 5, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7,
        7, 7, 7);

    internal static readonly A2<int8_t>* av1_inv_txfm_shift_ls = Tab.Make<A2<int8_t>, sbyte>(
        0, -4, -1, -4, -2, -4, -2, -4, -2, -4, 0, -4, 0, -4, -1, -4,
        -1, -4, -1, -4, -1, -4, -1, -4, -1, -4, -1, -4, -1, -4, -2, -4,
        -2, -4, -2, -4, -2, -4);

    // Values in both av1_inv_cos_bit_col and av1_inv_cos_bit_row are always 12
    // for each valid row and col combination
    internal const int INV_COS_BIT = 12;

}
