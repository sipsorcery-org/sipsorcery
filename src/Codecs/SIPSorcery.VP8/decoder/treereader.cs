//-----------------------------------------------------------------------------
// Filename: treereader.cs
//
// Description: Port of:
//  - vp8/decoder/treereader.h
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

internal static unsafe partial class treereader
{
    // ---- treereader.h ----

    /* Intent of tree data structure is to make decoding trivial. */

    internal static int vp8_treed_read(vp8_reader* r, vp8_tree t, vp8_prob* p)
    {
  vp8_tree_index i = 0;

  while ((i = t[i + vp8dx_decode_bool(r, p[i >> 1])]) > 0) {
  }

  return -i;
}

}
