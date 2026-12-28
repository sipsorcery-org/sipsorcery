//-----------------------------------------------------------------------------
// Filename: loopfilter.cs
//
// Description: Port of:
//  - vp8/common/loopfilter.h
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

internal static unsafe partial class loopfilter
{
    // ---- loopfilter.h ----

    internal const int MAX_LOOP_FILTER = 63;
    /* fraction of total macroblock rows to be used in fast filter level picking */
    /* has to be > 2 */
    internal const int PARTIAL_FRAME_FRACTION = 8;

    // enum LOOPFILTERTYPE
    internal const int NORMAL_LOOPFILTER = 0;
    internal const int SIMPLE_LOOPFILTER = 1;

    internal const int SIMD_WIDTH = 16;

    /* Need to align this structure so when it is declared and
     * passed it can be loaded into vector registers.
     */


    /* assorted loopfilter functions which get used elsewhere */


}

internal unsafe struct loop_filter_info_n
{
    public A64<A16<byte>> mblim;
    public A64<A16<byte>> blim;
    public A64<A16<byte>> lim;
    public A4<A16<byte>> hev_thr;
    public A4<A4<A4<byte>>> lvl;
    public A2<A64<byte>> hev_thr_lut;
    public fixed byte mode_lf_lut[10];
}

internal unsafe struct loop_filter_info
{
    public byte* mblim;
    public byte* blim;
    public byte* lim;
    public byte* hev_thr;
}
