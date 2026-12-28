//-----------------------------------------------------------------------------
// Filename: bitreader.cs
//
// Description: Port of:
//  - aom_dsp/bitreader.h
//  - aom_dsp/bitreader.c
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

internal static unsafe partial class bitreader
{
    // ---- bitreader.h ----


    // Returns true if the bit reader has tried to decode more data from the buffer
    // than was actually provided.

    // Returns the position in the bit reader in bits.

    // Returns the position in the bit reader in 1/8th bits.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int aom_read_(aom_reader* r, int prob)
    {
  int p = (0x7FFFFF - (prob << 15) + prob) >> 8;
  int bit = od_ec_decode_bool_q15(&r->ec, (uint)p);

  return bit;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int aom_read_bit_(aom_reader* r)
    {
  int ret;
  ret = aom_read_(r,  128 );  // aom_prob_half
  return ret;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int aom_read_literal_(aom_reader* r, int bits)
    {
  int literal = 0; int bit;

  for (bit = bits - 1; bit >= 0; bit--) literal |= aom_read_bit_(r ) << bit;
  return literal;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int aom_read_cdf_(aom_reader* r, aom_cdf_prob* cdf, int nsymbs)
    {
  int symb;
  Debug.Assert(cdf != null);
  symb = od_ec_decode_cdf_q15(&r->ec, cdf, nsymbs);

  return symb;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int aom_read_symbol_(aom_reader* r, aom_cdf_prob* cdf, int nsymbs)
    {
  int ret;
  ret = aom_read_cdf_(r,  cdf,  nsymbs );
  if ((r->allow_update_cdf) != 0) update_cdf(cdf, (sbyte)ret, nsymbs);
  return ret;
}

    // ---- bitreader.c ----

    internal static int aom_reader_init(aom_reader* r, uint8_t* buffer, size_t size)
    {
  if ((size != 0) && (buffer == null)) {
    return 1;
  }
  r->buffer_end = buffer + size;
  r->buffer = buffer;
  od_ec_dec_init(&r->ec, buffer, (uint32_t)size);
  return 0;
}

    internal static uint8_t* aom_reader_find_begin(aom_reader* r)
    { return r->buffer; }

    internal static uint8_t* aom_reader_find_end(aom_reader* r)
    { return r->buffer_end; }

    internal static uint32_t aom_reader_tell(aom_reader* r)
    { return (uint)(od_ec_dec_tell(&r->ec)); }

    internal static uint32_t aom_reader_tell_frac(aom_reader* r)
    {
  return od_ec_dec_tell_frac(&r->ec);
}

    internal static int aom_reader_has_overflowed(aom_reader* r)
    {
  uint32_t tell_bits = aom_reader_tell(r);
  uint32_t tell_bytes = (tell_bits + 7) >> 3;
  return (((ptrdiff_t)tell_bytes > r->buffer_end - r->buffer) ? 1 : 0);
}
}

internal unsafe struct aom_reader
{
    public uint8_t* buffer;
    public uint8_t* buffer_end;
    public od_ec_dec ec;
    public uint8_t allow_update_cdf;
}
