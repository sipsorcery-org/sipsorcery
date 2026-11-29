//-----------------------------------------------------------------------------
// Filename: vp9_temporal_filter.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_temporal_filter.h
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

internal static unsafe partial class vp9_temporal_filter
{
    // ---- vp9_temporal_filter.h ----

    internal const int ARNR_FILT_QINDEX = 128;

    // Block size used in temporal filtering
    internal const int TF_BLOCK = BLOCK_32X32;
    internal const int BH = 32;
    internal const int BH_LOG2 = 5;
    internal const int BW = 32;
    internal const int BW_LOG2 = 5;
    internal const int BLK_PELS = ((BH) * (BW));
    internal const int TF_SHIFT = 2;
    internal const int TF_ROUND = 3;
    internal const int THR_SHIFT = 2;
    internal const int TF_SUB_BLOCK = BLOCK_16X16;
    internal const int SUB_BH = 16;
    internal const int SUB_BW = 16;
    internal const int MAX_FILTER_TAP = 12;

    // 12-tap filter (used by the encoder only).
    internal static readonly InterpKernel12* sub_pel_filters_12 = Tab.Make<InterpKernel12, short>(
        0, 0, 0, 0, 0, 128, 0, 0, 0, 0, 0, 0, 0, 1, -2, 3,
        -7, 127, 8, -4, 2, -1, 1, 0, -1, 2, -3, 6, -13, 124, 18, -8,
        4, -2, 2, -1, -1, 3, -4, 8, -18, 120, 28, -12, 7, -4, 2, -1,
        -1, 3, -6, 10, -21, 115, 38, -15, 8, -5, 3, -1, -2, 4, -6, 12,
        -24, 108, 49, -18, 10, -6, 3, -2, -2, 4, -7, 13, -25, 100, 60, -21,
        11, -7, 4, -2, -2, 4, -7, 13, -26, 91, 71, -24, 13, -7, 4, -2,
        -2, 4, -7, 13, -25, 81, 81, -25, 13, -7, 4, -2, -2, 4, -7, 13,
        -24, 71, 91, -26, 13, -7, 4, -2, -2, 4, -7, 11, -21, 60, 100, -25,
        13, -7, 4, -2, -2, 3, -6, 10, -18, 49, 108, -24, 12, -6, 4, -2,
        -1, 3, -5, 8, -15, 38, 115, -21, 10, -6, 3, -1, -1, 2, -4, 7,
        -12, 28, 120, -18, 8, -4, 3, -1, -1, 2, -2, 4, -8, 18, 124, -13,
        6, -3, 2, -1, 0, 1, -1, 2, -4, 8, 127, -7, 3, -2, 1, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);


}
