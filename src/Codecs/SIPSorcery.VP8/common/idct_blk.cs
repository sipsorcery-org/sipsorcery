//-----------------------------------------------------------------------------
// Filename: idct_blk.cs
//
// Description: Port of:
//  - vp8/common/idct_blk.c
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

internal static unsafe partial class idct_blk
{
    // ---- idct_blk.c ----

    internal static void vp8_dequant_idct_add_y_block_c(short* q, short* dq, byte* dst, int stride, byte* eobs)
    {
  int i; int j;

  for (i = 0; i < 4; ++i) {
    for (j = 0; j < 4; ++j) {
      if (*eobs++ > 1) {
        vp8_dequant_idct_add_c(q, dq, dst, stride);
      } else {
        vp8_dc_only_idct_add_c((short)(q[0] * dq[0]), dst, stride, dst, stride);
        memset(q, 0, 2 * sizeof(short));
      }

      q += 16;
      dst += 4;
    }

    dst += 4 * stride - 16;
  }
}

    internal static void vp8_dequant_idct_add_uv_block_c(short* q, short* dq, byte* dst_u, byte* dst_v, int stride, byte* eobs)
    {
  int i; int j;

  for (i = 0; i < 2; ++i) {
    for (j = 0; j < 2; ++j) {
      if (*eobs++ > 1) {
        vp8_dequant_idct_add_c(q, dq, dst_u, stride);
      } else {
        vp8_dc_only_idct_add_c((short)(q[0] * dq[0]), dst_u, stride, dst_u, stride);
        memset(q, 0, 2 * sizeof(short));
      }

      q += 16;
      dst_u += 4;
    }

    dst_u += 4 * stride - 8;
  }

  for (i = 0; i < 2; ++i) {
    for (j = 0; j < 2; ++j) {
      if (*eobs++ > 1) {
        vp8_dequant_idct_add_c(q, dq, dst_v, stride);
      } else {
        vp8_dc_only_idct_add_c((short)(q[0] * dq[0]), dst_v, stride, dst_v, stride);
        memset(q, 0, 2 * sizeof(short));
      }

      q += 16;
      dst_v += 4;
    }

    dst_v += 4 * stride - 8;
  }
}
}
