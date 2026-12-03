//-----------------------------------------------------------------------------
// Filename: vp9_mbgraph.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_mbgraph.h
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
 *  Copyright (c) 2010 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_mbgraph
{
    // ---- vp9_mbgraph.h ----








}

internal unsafe struct MBGRAPH_MB_STATS
{
    public MBGRAPH_MB_STATS_ref @ref;
    public MBGRAPH_MB_STATS_MAX_REF_FRAMES MAX_REF_FRAMES;
}

internal unsafe struct MBGRAPH_MB_STATS_ref
{
    public int err;
    public MBGRAPH_MB_STATS_ref_m m;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct MBGRAPH_MB_STATS_ref_m
{
    [FieldOffset(0)] public int_mv mv;
    [FieldOffset(0)] public PREDICTION_MODE mode;
}

internal unsafe struct MBGRAPH_MB_STATS_MAX_REF_FRAMES
{
    public int err;
    public MBGRAPH_MB_STATS_MAX_REF_FRAMES_m m;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct MBGRAPH_MB_STATS_MAX_REF_FRAMES_m
{
    [FieldOffset(0)] public int_mv mv;
    [FieldOffset(0)] public PREDICTION_MODE mode;
}

internal unsafe struct MBGRAPH_FRAME_STATS
{
    public MBGRAPH_MB_STATS* mb_stats;
}
