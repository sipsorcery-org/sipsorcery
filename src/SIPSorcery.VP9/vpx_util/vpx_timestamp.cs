//-----------------------------------------------------------------------------
// Filename: vpx_timestamp.cs
//
// Description: Port of:
//  - vpx_util/vpx_timestamp.h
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
 *  Copyright (c) 2019 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vpx_timestamp
{
    // ---- vpx_timestamp.h ----

    // alias for struct vpx_rational64_t

    internal static int gcd(int64_t a, int b)
    {
  int r;  // remainder
  Debug.Assert(a >= 0);
  Debug.Assert(b > 0);
  while (b != 0) {
    r = (int)(a % b);
    a = b;
    b = r;
  }

  return (int)a;
}

    internal static void reduce_ratio(vpx_rational64_t* ratio)
    {
  int denom = gcd(ratio->num, ratio->den);
  ratio->num /= denom;
  ratio->den /= denom;
}

}

// Rational Number with an int64 numerator
internal unsafe struct vpx_rational64_t
{
    public int64_t num;
    public int den;
}
