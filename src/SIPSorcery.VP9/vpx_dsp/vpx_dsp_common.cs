//-----------------------------------------------------------------------------
// Filename: vpx_dsp_common.cs
//
// Description: Port of:
//  - vpx_dsp/vpx_dsp_common.h
// libvpx commit d1186e5b1.
//
// VPXMIN/VPXMAX are type-generic C macros; the overloads cover the types the
// port uses. A mixed int/unsigned call resolves to the long overload and fails
// to compile when assigned back to an int, which flags the spot to check
// against C's unsigned conversion.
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

internal static class vpx_dsp_common
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int VPXMIN(int x, int y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int VPXMAX(int x, int y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint VPXMIN(uint x, uint y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static uint VPXMAX(uint x, uint y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static long VPXMIN(long x, long y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static long VPXMAX(long x, long y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static ulong VPXMIN(ulong x, ulong y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static ulong VPXMAX(ulong x, ulong y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static double VPXMIN(double x, double y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static double VPXMAX(double x, double y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float VPXMIN(float x, float y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float VPXMAX(float x, float y) => x > y ? x : y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void VPX_SWAP<T>(ref T a, ref T b) { T c = b; b = a; a = c; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint8_t clip_pixel(int val) => (uint8_t)((val > 255) ? 255 : (val < 0) ? 0 : val);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int clamp(int value, int low, int high) => value < low ? low : (value > high ? high : value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double fclamp(double value, double low, double high) => value < low ? low : (value > high ? high : value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int64_t lclamp(int64_t value, int64_t low, int64_t high) => value < low ? low : (value > high ? high : value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int saturate_cast_double_to_int(double d)
    {
        if (d > crt.INT_MAX) return crt.INT_MAX;
        return (int)d;
    }
}
