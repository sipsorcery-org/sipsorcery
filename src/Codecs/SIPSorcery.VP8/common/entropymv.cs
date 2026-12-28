//-----------------------------------------------------------------------------
// Filename: entropymv.cs
//
// Description: Port of:
//  - vp8/common/entropymv.h
//  - vp8/common/entropymv.c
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

internal static unsafe partial class entropymv
{
    // ---- entropymv.h ----

    // enum (anonymous)
    internal const int mv_max = 1023;
    internal const int MVvals = (2*mv_max)+1;
    internal const int mvfp_max = 255;
    internal const int MVfpvals = (2*mvfp_max)+1;
    internal const int mvlong_width = 10;
    internal const int mvnum_short = 8;
    internal const int mvpis_short = 0;
    internal const int MVPsign = 1;
    internal const int MVPshort = 2;
    internal const int MVPbits = MVPshort+mvnum_short-1;
    internal const int MVPcount = MVPbits+mvlong_width;


    // ---- entropymv.c ----

    /* clang-format off */
    internal static readonly MV_CONTEXT* vp8_mv_update_probs = Tab.Make<MV_CONTEXT, byte>(
        237, 246, 253, 253, 254, 254, 254, 254,
        254, 254, 254, 254, 254, 254, 250, 250,
        252, 254, 254, 231, 243, 245, 253, 254,
        254, 254, 254, 254, 254, 254, 254, 254,
        254, 251, 251, 254, 254, 254);
    /* clang-format on */

    internal static readonly MV_CONTEXT* vp8_default_mv_context = Tab.Make<MV_CONTEXT, byte>(
        162, 128, 225, 146, 172, 147, 214, 39,
        156, 128, 129, 132, 75, 145, 178, 206,
        239, 254, 254, 164, 128, 204, 170, 119,
        235, 140, 230, 228, 128, 130, 130, 74,
        148, 180, 203, 236, 254, 254);
}

internal unsafe struct MV_CONTEXT
{
    public fixed vp8_prob prob[MVPcount];
}
