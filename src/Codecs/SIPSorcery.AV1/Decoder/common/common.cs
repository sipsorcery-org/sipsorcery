//-----------------------------------------------------------------------------
// Filename: common.cs
//
// Description: Port of:
//  - av1/common/common.h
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

internal static unsafe partial class common_h
{
    // ---- common.h ----

    /* Interface header for common constant data structures and lookup tables */

    // Only need this for fixed-size arrays, for structs just assign.

    // Use this for variably-sized arrays.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_unsigned_bits(uint num_values)
    {
  return num_values > 0 ? get_msb(num_values) + 1 : 0;
}

    internal const int AOM_FRAME_MARKER = 0x2;

    internal const int AV1_MIN_TILE_SIZE_BYTES = 1;

}
