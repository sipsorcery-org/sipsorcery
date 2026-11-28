//-----------------------------------------------------------------------------
// Filename: vp9_common.cs
//
// Description: Port of:
//  - vp9/common/vp9_common.h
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

internal static unsafe partial class vp9_common
{
    // ---- vp9_common.h ----

    /* Interface header for common constant data structures and lookup tables */

    // Only need this for fixed-size arrays, for structs just assign.

    // Use this for variably-sized arrays.

    internal static int get_unsigned_bits(uint num_values)
    {
  return num_values > 0 ? get_msb(num_values) + 1 : 0;
}

    internal const int VP9_SYNC_CODE_0 = 0x49;
    internal const int VP9_SYNC_CODE_1 = 0x83;
    internal const int VP9_SYNC_CODE_2 = 0x42;

    internal const int VP9_FRAME_MARKER = 0x2;

}
