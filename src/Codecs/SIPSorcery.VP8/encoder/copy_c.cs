//-----------------------------------------------------------------------------
// Filename: copy_c.cs
//
// Description: Port of:
//  - vp8/encoder/copy_c.c
// libvpx commit d1186e5b1.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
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

namespace SIPSorcery.VP8;

internal static unsafe partial class copy_c
{
    // ---- copy_c.c ----

    /* Copy 2 macroblocks to a buffer */
    internal static void vp8_copy32xn_c(byte* src_ptr, int src_stride, byte* dst_ptr, int dst_stride, int height)
    {
  int r;

  for (r = 0; r < height; ++r) {
    memcpy(dst_ptr, src_ptr, 32);

    src_ptr += src_stride;
    dst_ptr += dst_stride;
  }
}
}
