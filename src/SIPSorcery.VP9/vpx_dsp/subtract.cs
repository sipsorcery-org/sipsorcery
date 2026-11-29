//-----------------------------------------------------------------------------
// Filename: subtract.cs
//
// Description: Port of:
//  - vpx_dsp/subtract.c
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

internal static unsafe partial class subtract
{
    // ---- subtract.c ----

    internal static void vpx_subtract_block_c(int rows, int cols, int16_t* diff_ptr, ptrdiff_t diff_stride, uint8_t* src_ptr, ptrdiff_t src_stride, uint8_t* pred_ptr, ptrdiff_t pred_stride)
    {
  int r; int c;

  for (r = 0; r < rows; r++) {
    for (c = 0; c < cols; c++) diff_ptr[c] = (short)(src_ptr[c] - pred_ptr[c]);

    diff_ptr += diff_stride;
    pred_ptr += pred_stride;
    src_ptr += src_stride;
  }
}

}
