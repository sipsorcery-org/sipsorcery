//-----------------------------------------------------------------------------
// Filename: aom_dsp_common.cs
//
// Description: Port of:
//  - aom_dsp/aom_dsp_common.h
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

internal static unsafe partial class aom_dsp_common
{
    // ---- aom_dsp_common.h ----

    internal const double PI = 3.141592653589793238462643383279502884;

    /* Left shifting a negative value became undefined behavior in C99 (downgraded
       from merely implementation-defined in C89). This should still compile to the
       correct thing on any two's-complement machine, but avoid ubsan warnings.*/

    // These can be used to give a hint about branch outcomes.
    // This can have an effect, even if your target processor has a
    // good branch predictor, as these hints can affect basic block
    // ordering by the compiler.

    internal const int AOM_QM_BITS = 5;

    // Note:
    // tran_low_t  is the datatype used for final transform coefficients.
    // tran_high_t is the datatype used for intermediate transform stages.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint8_t clip_pixel(int val)
    {
  return (byte)((val > 255) ? 255 : (val < 0) ? 0 : val);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int clamp(int value, int low, int high)
    {
  return value < low ? low : (value > high ? high : value);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int64_t clamp64(int64_t value, int64_t low, int64_t high)
    {
  return value < low ? low : (value > high ? high : value);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double fclamp(double value, double low, double high)
    {
  return value < low ? low : (value > high ? high : value);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint16_t clip_pixel_highbd(int val, int bd)
    {
  switch (bd) {
    case 8:
    default: return (uint16_t)clamp(val, 0, 255);
    case 10: return (uint16_t)clamp(val, 0, 1023);
    case 12: return (uint16_t)clamp(val, 0, 4095);
  }
}

    // The result of this branchless code is equivalent to (value < 0 ? 0 : value)
    // or max(0, value) and might be faster in some cases.
    // Care should be taken since the behavior of right shifting signed type
    // negative value is undefined by C standards and implementation defined,
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint negative_to_zero(int value)
    {
  return (uint)(value & ~(value >> (sizeof(int) * 8 - 1)));
}

    // Returns the saturating cast of a double value to int.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int saturate_cast_double_to_int(double d)
    {
  if (d > INT_MAX) return INT_MAX;
  return (int)d;
}

}
