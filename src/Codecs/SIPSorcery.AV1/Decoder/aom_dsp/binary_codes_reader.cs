//-----------------------------------------------------------------------------
// Filename: binary_codes_reader.cs
//
// Description: Port of:
//  - aom_dsp/binary_codes_reader.h
//  - aom_dsp/binary_codes_reader.c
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
 * Copyright (c) 2017, Alliance for Open Media. All rights reserved.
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

internal static unsafe partial class binary_codes_reader
{
    // ---- binary_codes_reader.h ----

    // ---- binary_codes_reader.c ----

    private static uint16_t read_primitive_quniform_(aom_reader* r, uint16_t n)
    {
  if (n <= 1) return 0;
  int l = get_msb(n) + 1;
  int m = (1 << l) - n;
  int v = aom_read_literal_(r,  l - 1 );
  return (ushort)(v < m ? v : (v << 1) - m + aom_read_bit_(r ));
}

    // Decode finite subexponential code that for a symbol v in [0, n-1] with
    // parameter k
    private static uint16_t read_primitive_subexpfin_(aom_reader* r, uint16_t n, uint16_t k)
    {
  int i = 0;
  int mk = 0;

  while (1 != 0) {
    int b = ((i != 0) ? k + i - 1 : k);
    int a = (1 << b);

    if (n <= mk + 3 * a) {
      return (ushort)(read_primitive_quniform_(r,  (ushort)(n - mk) ) + mk);
    }

    if ((aom_read_bit_(r )) == 0) {
      return (ushort)(aom_read_literal_(r,  b ) + mk);
    }

    i = i + 1;
    mk += a;
  }

  Debug.Assert(0 != 0);
  return 0;
}

    internal static uint16_t aom_read_primitive_refsubexpfin_(aom_reader* r, uint16_t n, uint16_t k, uint16_t @ref)
    {
  return inv_recenter_finite_nonneg(
      n, @ref, read_primitive_subexpfin_(r,  n,  k ));
}
}
