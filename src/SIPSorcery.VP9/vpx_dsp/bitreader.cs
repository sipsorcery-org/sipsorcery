//-----------------------------------------------------------------------------
// Filename: bitreader.cs
//
// Description: Port of:
//  - vpx_dsp/bitreader.h
//  - vpx_dsp/bitreader.c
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

internal static unsafe partial class bitreader
{
    // ---- bitreader.h ----

    // This is meant to be a large, positive constant that can still be efficiently
    // loaded as an immediate (on platforms like ARM, for example).
    // Even relatively modest values like 100 would work fine.
    internal const int LOTS_OF_BITS = 0x40000000;


    internal static int vpx_reader_has_error(vpx_reader* r)
    {
  // Check if we have reached the end of the buffer.
  //
  // Variable 'count' stores the number of bits in the 'value' buffer, minus
  // 8. The top byte is part of the algorithm, and the remainder is buffered
  // to be shifted into it. So if count == 8, the top 16 bits of 'value' are
  // occupied, 8 for the algorithm and 8 in the buffer.
  //
  // When reading a byte from the user's buffer, count is filled with 8 and
  // one byte is filled into the value buffer. When we reach the end of the
  // data, count is additionally filled with LOTS_OF_BITS. So when
  // count == LOTS_OF_BITS - 1, the user's data has been exhausted.
  //
  // 1 if we have tried to decode bits after the end of stream was encountered.
  // 0 No error.
  return ((r->count > ((int)sizeof(BD_VALUE) * CHAR_BIT) && r->count < LOTS_OF_BITS) ? 1 : 0);
}

    internal static int vpx_read(vpx_reader* r, int prob)
    {
  uint bit = 0;
  BD_VALUE value;
  BD_VALUE bigsplit;
  int count;
  uint range;
  uint split = (uint)((r->range * prob + (256 - prob)) >> CHAR_BIT);

  if (r->count < 0) vpx_reader_fill(r);

  value = r->value;
  count = r->count;

  bigsplit = (BD_VALUE)split << (((int)sizeof(BD_VALUE) * CHAR_BIT) - CHAR_BIT);

  range = split;

  if (value >= bigsplit) {
    range = r->range - split;
    value = value - bigsplit;
    bit = 1;
  }

  {
    byte shift = vpx_norm[(byte)range];
    range <<= shift;
    value <<= shift;
    count -= shift;
  }
  r->value = value;
  r->count = count;
  r->range = range;

  return (int)bit;
}

    internal static int vpx_read_bit(vpx_reader* r)
    {
  return vpx_read(r, 128);  // vpx_prob_half
}

    internal static int vpx_read_literal(vpx_reader* r, int bits)
    {
  int literal = 0; int bit;

  for (bit = bits - 1; bit >= 0; bit--) literal |= vpx_read_bit(r) << bit;

  return literal;
}

    internal static int vpx_read_tree(vpx_reader* r, vpx_tree_index* tree, vpx_prob* probs)
    {
  vpx_tree_index i = 0;

  while ((i = tree[i + vpx_read(r, probs[i >> 1])]) > 0) continue;

  return -i;
}

    // ---- bitreader.c ----

    internal static int vpx_reader_init(vpx_reader* r, uint8_t* buffer, size_t size, vpx_decrypt_cb decrypt_cb, void* decrypt_state)
    {
  if ((size != 0) && (buffer == null)) {
    return 1;
  } else {
    r->buffer_end = buffer + size;
    r->buffer = buffer;
    r->value = 0;
    r->count = -8;
    r->range = 255;
    r->decrypt_cb = decrypt_cb;
    r->decrypt_state = decrypt_state;
    vpx_reader_fill(r);
    return ((vpx_read_bit(r) != 0) ? 1 : 0);  // marker bit
  }
}

    internal static void vpx_reader_fill(vpx_reader* r)
    {
  uint8_t* buffer_end = r->buffer_end;
  uint8_t* buffer = r->buffer;
  uint8_t* buffer_start = buffer;
  BD_VALUE value = r->value;
  int count = r->count;
  size_t bytes_left = (nuint)(buffer_end - buffer);
  size_t bits_left = bytes_left * CHAR_BIT;
  int shift = ((int)sizeof(BD_VALUE) * CHAR_BIT) - CHAR_BIT - (count + CHAR_BIT);

  if ((r->decrypt_cb) != null) {
    size_t n = (nuint)(VPXMIN((nuint)9, bytes_left));   // sizeof(r->clear_buffer)
    r->decrypt_cb(r->decrypt_state, buffer, r->clear_buffer, (int)n);
    buffer = r->clear_buffer;
    buffer_start = r->clear_buffer;
  }
  if (bits_left > (nuint)((int)sizeof(BD_VALUE) * CHAR_BIT)) {
    int bits = (int)((shift & 0xfffffff8) + CHAR_BIT);
    BD_VALUE nv;
    BD_VALUE big_endian_values;
    memcpy(&big_endian_values, buffer, sizeof(BD_VALUE));
    big_endian_values = BSwap64(big_endian_values);
    nv = big_endian_values >> (((int)sizeof(BD_VALUE) * CHAR_BIT) - bits);
    count += bits;
    buffer += (bits >> 3);
    value = r->value | (nv << (shift & 0x7));
  } else {
    int bits_over = (int)(shift + CHAR_BIT - (int)bits_left);
    int loop_end = 0;
    if (bits_over >= 0) {
      count += LOTS_OF_BITS;
      loop_end = bits_over;
    }

    if (bits_over < 0 || (bits_left != 0)) {
      while (shift >= loop_end) {
        count += CHAR_BIT;
        value |= (BD_VALUE)(*buffer++) << shift;
        shift -= CHAR_BIT;
      }
    }
  }

  // NOTE: Variable 'buffer' may not relate to 'r->buffer' after decryption,
  // so we increase 'r->buffer' by the amount that 'buffer' moved, rather than
  // assign 'buffer' to 'r->buffer'.
  r->buffer += buffer - buffer_start;
  r->value = value;
  r->count = count;
}

    internal static uint8_t* vpx_reader_find_end(vpx_reader* r)
    {
  // Find the end of the coded buffer
  while (r->count > CHAR_BIT && r->count < ((int)sizeof(BD_VALUE) * CHAR_BIT)) {
    r->count -= CHAR_BIT;
    r->buffer--;
  }
  return r->buffer;
}
}

internal unsafe struct vpx_reader
{
    public BD_VALUE value;
    public uint range;
    public int count;
    public uint8_t* buffer_end;
    public uint8_t* buffer;
    public vpx_decrypt_cb decrypt_cb;
    public void* decrypt_state;
    public fixed uint8_t clear_buffer[9];   // sizeof(BD_VALUE) + 1, BD_VALUE is 64-bit
}
