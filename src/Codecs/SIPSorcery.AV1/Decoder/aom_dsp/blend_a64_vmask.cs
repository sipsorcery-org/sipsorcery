//-----------------------------------------------------------------------------
// Filename: blend_a64_vmask.cs
//
// Description: Port of:
//  - aom_dsp/blend_a64_vmask.c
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

internal static unsafe partial class blend_a64_vmask
{
    // ---- blend_a64_vmask.c ----

    internal static void aom_blend_a64_vmask_c(uint8_t* dst, uint32_t dst_stride, uint8_t* src0, uint32_t src0_stride, uint8_t* src1, uint32_t src1_stride, uint8_t* mask, int w, int h)
    {
  int i; int j;

  Debug.Assert(IMPLIES(src0 == dst, src0_stride == dst_stride));
  Debug.Assert(IMPLIES(src1 == dst, src1_stride == dst_stride));

  Debug.Assert(h >= 1);
  Debug.Assert(w >= 1);
  Debug.Assert((((h) & ((h) - 1)) == 0));
  Debug.Assert((((w) & ((w) - 1)) == 0));

  for (i = 0; i < h; ++i) {
    int m = mask[i];
    for (j = 0; j < w; ++j) {
      dst[i * dst_stride + j] = (byte)(ROUND_POWER_OF_TWO((m) * ( src0[i * src0_stride + j]) + (AOM_BLEND_A64_MAX_ALPHA - (m)) * (
                                              src1[i * src1_stride + j]), 
                     AOM_BLEND_A64_ROUND_BITS));
    }
  }
}

}
