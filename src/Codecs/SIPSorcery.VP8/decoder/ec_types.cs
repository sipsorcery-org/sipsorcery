//-----------------------------------------------------------------------------
// Filename: ec_types.cs
//
// Description: Port of:
//  - vp8/decoder/ec_types.h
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
 *  Copyright (c) 2011 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP8;

internal static unsafe partial class ec_types
{
    // ---- ec_types.h ----

    internal const int MAX_OVERLAPS = 16;

    /* The area (pixel area in Q6) the block pointed to by bmi overlaps
     * another block with.
     */

    /* Structure to keep track of overlapping blocks on a block level. */

    /* Structure used to hold all the overlaps of a macroblock. The overlaps of a
     * macroblock is further divided into block overlaps.
     */

    /* Structure for keeping track of motion vectors and which reference frame they
     * refer to. Used for motion vector interpolation.
     */

}

internal unsafe struct OVERLAP_NODE
{
    public int overlap;
    public b_mode_info* bmi;
}

internal unsafe struct B_OVERLAP
{
    public A16<OVERLAP_NODE> overlaps;
}

internal unsafe struct MB_OVERLAP
{
    public A16<B_OVERLAP> overlaps;
}

internal unsafe struct EC_BLOCK
{
    public MV mv;
    public MV_REFERENCE_FRAME ref_frame;
}
