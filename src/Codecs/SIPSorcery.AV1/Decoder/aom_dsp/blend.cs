//-----------------------------------------------------------------------------
// Filename: blend.cs
//
// Description: Port of:
//  - aom_dsp/blend.h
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

internal static unsafe partial class blend
{
    // ---- blend.h ----

    // Various blending functions and macros.
    // See also the aom_blend_* functions in aom_dsp_rtcd.h

    // Alpha blending with alpha values from the range [0, 64], where 64
    // means use the first input and 0 means use the second input.

    internal const int AOM_BLEND_A64_ROUND_BITS = 6;
    internal const int AOM_BLEND_A64_MAX_ALPHA = (1 << AOM_BLEND_A64_ROUND_BITS);

    // Alpha blending with alpha values from the range [0, 256], where 256
    // means use the first input and 0 means use the second input.
    internal const int AOM_BLEND_A256_ROUND_BITS = 8;
    internal const int AOM_BLEND_A256_MAX_ALPHA = (1 << AOM_BLEND_A256_ROUND_BITS);

    // Blending by averaging.

    internal const int DIFF_FACTOR_LOG2 = 4;
    internal const int DIFF_FACTOR = (1 << DIFF_FACTOR_LOG2);

}
