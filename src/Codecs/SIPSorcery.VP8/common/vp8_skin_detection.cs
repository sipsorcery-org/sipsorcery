//-----------------------------------------------------------------------------
// Filename: vp8_skin_detection.cs
//
// Description: Port of:
//  - vp8/common/vp8_skin_detection.h
//  - vp8/common/vp8_skin_detection.c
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
 *  Copyright (c) 2015 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP8;

internal static unsafe partial class vp8_skin_detection
{
    // ---- vp8_skin_detection.h ----

    // enum SKIN_DETECTION_BLOCK_SIZE
    internal const int SKIN_8X8 = 0;
    internal const int SKIN_16X16 = 1;

    // ---- vp8_skin_detection.c ----

    private static int avg_2x2(uint8_t* s, int p)
    {
  int i; int j;
  int sum = 0;
  for (i = 0; i < 2; ++i, s += p) {
    for (j = 0; j < 2; ++j) {
      sum += s[j];
    }
  }
  return (sum + 2) >> 2;
}

    internal static int vp8_compute_skin_block(uint8_t* y, uint8_t* u, uint8_t* v, int stride, int strideuv, SKIN_DETECTION_BLOCK_SIZE bsize, int consec_zeromv, int curr_motion_magn)
    {
  // No skin if block has been zero/small motion for long consecutive time.
  if (consec_zeromv > 60 && curr_motion_magn == 0) {
    return 0;
  } else {
    int motion = 1;
    if (consec_zeromv > 25 && curr_motion_magn == 0) motion = 0;
    if (bsize == SKIN_16X16) {
      // Take the average of center 2x2 pixels.
      int ysource = avg_2x2(y + 7 * stride + 7, stride);
      int usource = avg_2x2(u + 3 * strideuv + 3, strideuv);
      int vsource = avg_2x2(v + 3 * strideuv + 3, strideuv);
      return vpx_skin_pixel(ysource, usource, vsource, motion);
    } else {
      int num_skin = 0;
      int i; int j;
      for (i = 0; i < 2; i++) {
        for (j = 0; j < 2; j++) {
          // Take the average of center 2x2 pixels.
          int ysource = avg_2x2(y + 3 * stride + 3, stride);
          int usource = avg_2x2(u + strideuv + 1, strideuv);
          int vsource = avg_2x2(v + strideuv + 1, strideuv);
          num_skin += vpx_skin_pixel(ysource, usource, vsource, motion);
          if (num_skin >= 2) return 1;
          y += 8;
          u += 4;
          v += 4;
        }
        y += (stride << 3) - 16;
        u += (strideuv << 2) - 8;
        v += (strideuv << 2) - 8;
      }

      return 0;
    }
  }
}

}
