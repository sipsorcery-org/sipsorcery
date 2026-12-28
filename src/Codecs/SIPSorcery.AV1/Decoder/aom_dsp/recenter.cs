//-----------------------------------------------------------------------------
// Filename: recenter.cs
//
// Description: Port of:
//  - aom_dsp/recenter.h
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
 * Copyright (c) 2018, Alliance for Open Media. All rights reserved.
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

internal static unsafe partial class recenter
{
    // ---- recenter.h ----

    // Inverse recenters a non-negative literal v around a reference r
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint16_t inv_recenter_nonneg(uint16_t r, uint16_t v)
    {
  if (v > (r << 1))
    return v;
  else if ((v & 1) == 0)
    return (ushort)((v >> 1) + r);
  else
    return (ushort)(r - ((v + 1) >> 1));
}

    // Inverse recenters a non-negative literal v in [0, n-1] around a
    // reference r also in [0, n-1]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint16_t inv_recenter_finite_nonneg(uint16_t n, uint16_t r, uint16_t v)
    {
  if ((r << 1) <= n) {
    return inv_recenter_nonneg(r, v);
  } else {
    return (ushort)(n - 1 - inv_recenter_nonneg((ushort)(n - 1 - r), v));
  }
}

    // Recenters a non-negative literal v around a reference r
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint16_t recenter_nonneg(uint16_t r, uint16_t v)
    {
  if (v > (r << 1))
    return v;
  else if (v >= r)
    return ((ushort)((v - r) << 1));
  else
    return (ushort)(((r - v) << 1) - 1);
}

    // Recenters a non-negative literal v in [0, n-1] around a
    // reference r also in [0, n-1]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint16_t recenter_finite_nonneg(uint16_t n, uint16_t r, uint16_t v)
    {
  if ((r << 1) <= n) {
    return recenter_nonneg(r, v);
  } else {
    return recenter_nonneg((ushort)(n - 1 - r), (ushort)(n - 1 - v));
  }
}

}
