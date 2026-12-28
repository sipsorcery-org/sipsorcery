//-----------------------------------------------------------------------------
// Filename: bitreader_buffer.cs
//
// Description: Port of:
//  - aom_dsp/bitreader_buffer.h
//  - aom_dsp/bitreader_buffer.c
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

internal static unsafe partial class bitreader_buffer
{
    // ---- bitreader_buffer.h ----


    // Reads a variable length unsigned integer. Valid range is 0..UINT32_MAX - 1.
    // Returns UINT32_MAX if the input is too long (has 32 or more leading zero
    // bits).

    // ---- bitreader_buffer.c ----

    internal static size_t aom_rb_bytes_read(aom_read_bit_buffer* rb)
    {
  return (rb->bit_offset + 7) >> 3;
}

    internal static int aom_rb_read_bit(aom_read_bit_buffer* rb)
    {
  uint32_t off = rb->bit_offset;
  uint32_t p = off >> 3;
  int q = 7 - (int)(off & 0x7);
  if (rb->bit_buffer + p < rb->bit_buffer_end) {
    int bit = (rb->bit_buffer[p] >> q) & 1;
    rb->bit_offset = off + 1;
    return bit;
  } else {
    if ((rb->error_handler) != null) rb->error_handler(rb->error_handler_data);
    return 0;
  }
}

    internal static int aom_rb_read_literal(aom_read_bit_buffer* rb, int bits)
    {
  Debug.Assert(bits <= 31);
  int value = 0; int bit;
  for (bit = bits - 1; bit >= 0; bit--) value |= aom_rb_read_bit(rb) << bit;
  return value;
}

    internal static uint32_t aom_rb_read_unsigned_literal(aom_read_bit_buffer* rb, int bits)
    {
  Debug.Assert(bits <= 32);
  uint32_t value = 0;
  int bit;
  for (bit = bits - 1; bit >= 0; bit--)
    value |= (uint32_t)aom_rb_read_bit(rb) << bit;
  return value;
}

    internal static int aom_rb_read_inv_signed_literal(aom_read_bit_buffer* rb, int bits)
    {
  int nbits = sizeof(uint) * 8 - bits - 1;
  uint value = (uint)aom_rb_read_literal(rb, bits + 1) << nbits;
  return ((int)value) >> nbits;
}

    internal static uint32_t aom_rb_read_uvlc(aom_read_bit_buffer* rb)
    {
  int leading_zeros = 0;
  while (leading_zeros < 32 && ((aom_rb_read_bit(rb)) == 0)) ++leading_zeros;
  // Maximum 32 bits.
  if (leading_zeros == 32) return UINT32_MAX;  // Error.
  uint32_t @base = (1u << leading_zeros) - 1;
  uint32_t value = (uint)(aom_rb_read_literal(rb, leading_zeros));
  return @base + value;
}

    private static uint16_t aom_rb_read_primitive_quniform(aom_read_bit_buffer* rb, uint16_t n)
    {
  if (n <= 1) return 0;
  int l = get_msb(n) + 1;
  int m = (1 << l) - n;
  int v = aom_rb_read_literal(rb, l - 1);
  return (ushort)(v < m ? v : (v << 1) - m + aom_rb_read_bit(rb));
}

    private static uint16_t aom_rb_read_primitive_subexpfin(aom_read_bit_buffer* rb, uint16_t n, uint16_t k)
    {
  int i = 0;
  int mk = 0;

  while (1 != 0) {
    int b = ((i != 0) ? k + i - 1 : k);
    int a = (1 << b);

    if (n <= mk + 3 * a) {
      return (ushort)(aom_rb_read_primitive_quniform(rb, (ushort)(n - mk)) + mk);
    }

    if ((aom_rb_read_bit(rb)) == 0) {
      return (ushort)(aom_rb_read_literal(rb, b) + mk);
    }

    i = i + 1;
    mk += a;
  }

  Debug.Assert(0 != 0);
  return 0;
}

    private static uint16_t aom_rb_read_primitive_refsubexpfin(aom_read_bit_buffer* rb, uint16_t n, uint16_t k, uint16_t @ref)
    {
  return inv_recenter_finite_nonneg(n, @ref,
                                    aom_rb_read_primitive_subexpfin(rb, n, k));
}

    internal static int16_t aom_rb_read_signed_primitive_refsubexpfin(aom_read_bit_buffer* rb, uint16_t n, uint16_t k, int16_t @ref)
    {
  @ref += unchecked((short)(n - 1));
  uint16_t scaled_n = (ushort)((n << 1) - 1);
  return (short)(aom_rb_read_primitive_refsubexpfin(rb, scaled_n, k, (ushort)(@ref)) - n + 1);
}
}

internal unsafe struct aom_read_bit_buffer
{
    public uint8_t* bit_buffer;
    public uint8_t* bit_buffer_end;
    public uint32_t bit_offset;
    public void* error_handler_data;
    public aom_rb_error_handler error_handler;
}
