//-----------------------------------------------------------------------------
// Filename: skin_detection.cs
//
// Description: Port of:
//  - vpx_dsp/skin_detection.h
//  - vpx_dsp/skin_detection.c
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
 *  Copyright (c) 2017 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class skin_detection_dsp
{
    // ---- skin_detection.h ----

    // ---- skin_detection.c ----

    // static readonly, not const: a const makes the MODEL_MODE == 0 branch unreachable (CS0162).
    private static readonly int MODEL_MODE = 1;

    // Fixed-point skin color model parameters.
    private static readonly A2<int>* skin_mean = Tab.Make<A2<int>, int>(
        7463, 9614, 6400, 10240, 7040, 10240, 8320, 9280, 6800, 9614);
    private static readonly int* skin_inv_cov = Tab.I32(
        4107, 1663, 1663, 2157);
    // q16
    private static readonly int* skin_threshold = Tab.I32(
        1570636, 1400000, 800000, 800000, 800000, 800000);
    // q18
    // Thresholds on luminance.
    private const int y_low = 40;
    private const int y_high = 220;

    // Evaluates the Mahalanobis distance measure for the input CbCr values.
    private static int vpx_evaluate_skin_color_difference(int cb, int cr, int idx)
    {
  int cb_q6 = cb << 6;
  int cr_q6 = cr << 6;
  int cb_diff_q12 = (cb_q6 - skin_mean[idx][0]) * (cb_q6 - skin_mean[idx][0]);
  int cbcr_diff_q12 = (cb_q6 - skin_mean[idx][0]) * (cr_q6 - skin_mean[idx][1]);
  int cr_diff_q12 = (cr_q6 - skin_mean[idx][1]) * (cr_q6 - skin_mean[idx][1]);
  int cb_diff_q2 = (cb_diff_q12 + (1 << 9)) >> 10;
  int cbcr_diff_q2 = (cbcr_diff_q12 + (1 << 9)) >> 10;
  int cr_diff_q2 = (cr_diff_q12 + (1 << 9)) >> 10;
  int skin_diff = skin_inv_cov[0] * cb_diff_q2 + skin_inv_cov[1] * cbcr_diff_q2 +
      skin_inv_cov[2] * cbcr_diff_q2 + skin_inv_cov[3] * cr_diff_q2;
  return skin_diff;
}

    // Checks if the input yCbCr values corresponds to skin color.
    internal static int vpx_skin_pixel(int y, int cb, int cr, int motion)
    {
  if (y < y_low || y > y_high) {
    return 0;
  } else if (MODEL_MODE == 0) {
    return ((vpx_evaluate_skin_color_difference(cb, cr, 0) < skin_threshold[0]) ? 1 : 0);
  } else {
    int i = 0;
    // Exit on grey.
    if (cb == 128 && cr == 128) return 0;
    // Exit on very strong cb.
    if (cb > 150 && cr < 110) return 0;
    for (; i < 5; ++i) {
      int skin_color_diff = vpx_evaluate_skin_color_difference(cb, cr, i);
      if (skin_color_diff < skin_threshold[i + 1]) {
        if (y < 60 && skin_color_diff > 3 * (skin_threshold[i + 1] >> 2)) {
          return 0;
        } else if (motion == 0 &&
                   skin_color_diff > (skin_threshold[i + 1] >> 1)) {
          return 0;
        } else {
          return 1;
        }
      }
      // Exit if difference is much large than the threshold.
      if (skin_color_diff > (skin_threshold[i + 1] << 3)) {
        return 0;
      }
    }
    return 0;
  }
}
}
