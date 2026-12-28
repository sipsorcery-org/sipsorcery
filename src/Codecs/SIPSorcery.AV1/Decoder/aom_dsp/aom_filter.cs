//-----------------------------------------------------------------------------
// Filename: aom_filter.cs
//
// Description: Port of:
//  - aom_dsp/aom_filter.h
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

internal static unsafe partial class aom_filter
{
    // ---- aom_filter.h ----

    internal const int FILTER_BITS = 7;

    internal const int SUBPEL_BITS = 4;
    internal const int SUBPEL_MASK = ((1 << SUBPEL_BITS) - 1);
    internal const int SUBPEL_SHIFTS = (1 << SUBPEL_BITS);
    internal const int SUBPEL_TAPS = 8;

    internal const int SCALE_SUBPEL_BITS = 10;
    internal const int SCALE_SUBPEL_SHIFTS = (1 << SCALE_SUBPEL_BITS);
    internal const int SCALE_SUBPEL_MASK = (SCALE_SUBPEL_SHIFTS - 1);
    internal const int SCALE_EXTRA_BITS = (SCALE_SUBPEL_BITS - SUBPEL_BITS);
    internal const int SCALE_EXTRA_OFF = ((1 << SCALE_EXTRA_BITS) / 2);

    internal const int RS_SUBPEL_BITS = 6;
    internal const int RS_SUBPEL_MASK = ((1 << RS_SUBPEL_BITS) - 1);
    internal const int RS_SCALE_SUBPEL_BITS = 14;
    internal const int RS_SCALE_SUBPEL_MASK = ((1 << RS_SCALE_SUBPEL_BITS) - 1);
    internal const int RS_SCALE_EXTRA_BITS = (RS_SCALE_SUBPEL_BITS - RS_SUBPEL_BITS);
    internal const int RS_SCALE_EXTRA_OFF = (1 << (RS_SCALE_EXTRA_BITS - 1));

    internal const int BIL_SUBPEL_BITS = 3;
    internal const int BIL_SUBPEL_SHIFTS = (1 << BIL_SUBPEL_BITS);

    // 2 tap bilinear filters
    internal static readonly A2<uint8_t>* bilinear_filters_2t = Tab.Make<A2<uint8_t>, byte>(
        128, 0, 112, 16, 96, 32, 80, 48, 64, 64, 48, 80, 32, 96, 16, 112);

}
