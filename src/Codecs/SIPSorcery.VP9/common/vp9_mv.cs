//-----------------------------------------------------------------------------
// Filename: vp9_mv.cs
//
// Description: Port of:
//  - vp9/common/vp9_mv.h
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

internal static unsafe partial class vp9_mv
{
    // ---- vp9_mv.h ----

    internal const uint INVALID_MV = 0x80008000;


    /* facilitates faster equality tests and copies */


    internal static int is_zero_mv(MV* mv)
    {
  return ((*(( uint32_t *)mv) == 0) ? 1 : 0);
}

    internal static int is_equal_mv(MV* a, MV* b)
    {
  return ((*(( uint32_t *)a) == *(( uint32_t *)b)) ? 1 : 0);
}

    internal static void clamp_mv(MV* mv, int min_col, int max_col, int min_row, int max_row)
    {
  mv->col = (short)(clamp(mv->col, min_col, max_col));
  mv->row = (short)(clamp(mv->row, min_row, max_row));
}

}

internal unsafe struct MV
{
    public int16_t row;
    public int16_t col;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct int_mv
{
    [FieldOffset(0)] public uint32_t as_int;
    [FieldOffset(0)] public MV as_mv;
}

internal unsafe struct MV32
{
    public int32_t row;
    public int32_t col;
}
