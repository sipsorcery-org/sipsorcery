//-----------------------------------------------------------------------------
// Filename: prob.cs
//
// Description: Port of:
//  - aom_dsp/prob.h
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

internal static unsafe partial class prob
{
    // ---- prob.h ----

    internal const int CDF_PROB_BITS = 15;
    internal const int CDF_PROB_TOP = (1 << CDF_PROB_BITS);
    /*The value stored in an iCDF is CDF_PROB_TOP minus the actual cumulative
      probability (an "inverse" CDF).
      This function converts from one representation to the other (and is its own
      inverse).*/

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint8_t get_prob(uint num, uint den)
    {
  Debug.Assert(den != 0);
  {
    int p = (int)(((uint64_t)num * 256 + (den >> 1)) / den);
    // (p > 255) ? 255 : (p < 1) ? 1 : p;
    int clipped_prob = p | ((255 - p) >> 23) | ((p == 0) ? 1 : 0);
    return (uint8_t)clipped_prob;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void update_cdf(aom_cdf_prob* cdf, int8_t val, int nsymbs)
    {
  Debug.Assert(nsymbs < 17);
  int count = cdf[nsymbs];

  // rate is computed in the spec as:
  //  3 + ( cdf[N] > 15 ) + ( cdf[N] > 31 ) + Min(FloorLog2(N), 2)
  // In this case cdf[N] is |count|.
  // Min(FloorLog2(N), 2) is 1 for nsymbs == {2, 3} and 2 for all
  // nsymbs > 3. So the equation becomes:
  //  4 + (count > 15) + (count > 31) + (nsymbs > 3).
  // Note that the largest value for count is 32 (it is not incremented beyond
  // 32). So using that information:
  //  count >> 4 is 0 for count from 0 to 15.
  //  count >> 4 is 1 for count from 16 to 31.
  //  count >> 4 is 2 for count == 31.
  // Now, the equation becomes:
  //  4 + (count >> 4) + (nsymbs > 3).
  int rate = 4 + (count >> 4) + ((nsymbs > 3) ? 1 : 0);

  int i = 0;
  do {
    // Compute both and select, a branch on val is hard to predict.
    int up = cdf[i] + ((CDF_PROB_TOP - cdf[i]) >> rate);
    int down = cdf[i] - (cdf[i] >> rate);
    cdf[i] = (aom_cdf_prob)(i < val ? up : down);
  } while (++i < nsymbs - 1);
  cdf[nsymbs] += unchecked((ushort)((count < 32) ? 1 : 0));
}

}
