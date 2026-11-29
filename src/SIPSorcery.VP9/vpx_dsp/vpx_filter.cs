//-----------------------------------------------------------------------------
// Filename: vpx_filter.cs
//
// Description: Port of:
//  - vpx_dsp/vpx_filter.h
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

internal static unsafe partial class vpx_filter
{
    // ---- vpx_filter.h ----

    internal const int FILTER_BITS = 7;

    internal const int SUBPEL_BITS = 4;
    internal const int SUBPEL_MASK = ((1 << SUBPEL_BITS) - 1);
    internal const int SUBPEL_SHIFTS = (1 << SUBPEL_BITS);
    internal const int SUBPEL_TAPS = 8;

    internal static int vpx_get_filter_taps(int16_t* filter)
    {
  if ((filter[0] | filter[7]) != 0) {
    return 8;
  }
  if ((filter[1] | filter[6]) != 0) {
    return 6;
  }
  if ((filter[2] | filter[5]) != 0) {
    return 4;
  }
  return 2;
}

}
