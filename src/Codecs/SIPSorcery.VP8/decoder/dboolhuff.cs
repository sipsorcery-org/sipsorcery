//-----------------------------------------------------------------------------
// Filename: dboolhuff.cs
//
// Description: Port of:
//  - vp8/decoder/dboolhuff.h
//  - vp8/decoder/dboolhuff.c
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

internal static unsafe partial class dboolhuff
{
    // ---- dboolhuff.h ----

    /*This is meant to be a large, positive constant that can still be efficiently
       loaded as an immediate (on platforms like ARM, for example).
      Even relatively modest values like 100 would work fine.*/
    internal const int VP8_LOTS_OF_BITS = (0x40000000);


    internal static int vp8dx_decode_bool(BOOL_DECODER* br, int probability)
    {
  uint bit = 0;
  VP8_BD_VALUE value;
  uint split;
  VP8_BD_VALUE bigsplit;
  int count;
  uint range;

  split = (uint)(1 + (((br->range - 1) * probability) >> 8));

  if (br->count < 0) vp8dx_bool_decoder_fill(br);

  value = br->value;
  count = br->count;

  bigsplit = (VP8_BD_VALUE)split << (((int)sizeof(VP8_BD_VALUE) * CHAR_BIT) - 8);

  range = split;

  if (value >= bigsplit) {
    range = br->range - split;
    value = value - bigsplit;
    bit = 1;
  }

  {
    byte shift = vp8_norm[(byte)range];
    range <<= shift;
    value <<= shift;
    count -= shift;
  }
  br->value = value;
  br->count = count;
  br->range = range;

  return (int)bit;
}

    internal static int vp8_decode_value(BOOL_DECODER* br, int bits)
    {
  int z = 0;
  int bit;

  for (bit = bits - 1; bit >= 0; bit--) {
    z |= (vp8dx_decode_bool(br, 0x80) << bit);
  }

  return z;
}

    internal static int vp8dx_bool_error(BOOL_DECODER* br)
    {
  /* Check if we have reached the end of the buffer.
   *
   * Variable 'count' stores the number of bits in the 'value' buffer, minus
   * 8. The top byte is part of the algorithm, and the remainder is buffered
   * to be shifted into it. So if count == 8, the top 16 bits of 'value' are
   * occupied, 8 for the algorithm and 8 in the buffer.
   *
   * When reading a byte from the user's buffer, count is filled with 8 and
   * one byte is filled into the value buffer. When we reach the end of the
   * data, count is additionally filled with VP8_LOTS_OF_BITS. So when
   * count == VP8_LOTS_OF_BITS - 1, the user's data has been exhausted.
   */
  if ((br->count > ((int)sizeof(VP8_BD_VALUE) * CHAR_BIT)) && (br->count < VP8_LOTS_OF_BITS)) {
    /* We have tried to decode bits after the end of
     * stream was encountered.
     */
    return 1;
  }

  /* No error. */
  return 0;
}

    // ---- dboolhuff.c ----

    internal static int vp8dx_start_decode(BOOL_DECODER* br, byte* source, uint source_sz, vpx_decrypt_cb decrypt_cb, void* decrypt_state)
    {
  if ((source_sz != 0) && (source == null)) return 1;

  // To simplify calling code this fuction can be called with |source| == null
  // and |source_sz| == 0. This and vp8dx_bool_decoder_fill() are essentially
  // no-ops in this case.
  // Work around a ubsan warning with a ternary to avoid adding 0 to null.
  br->user_buffer_end = (source != null) ? source + source_sz : source;
  br->user_buffer = source;
  br->value = 0;
  br->count = -8;
  br->range = 255;
  br->decrypt_cb = decrypt_cb;
  br->decrypt_state = decrypt_state;

  /* Populate the buffer */
  vp8dx_bool_decoder_fill(br);

  return 0;
}

    internal static void vp8dx_bool_decoder_fill(BOOL_DECODER* br)
    {
  byte* bufptr = br->user_buffer;
  VP8_BD_VALUE value = br->value;
  int count = br->count;
  int shift = ((int)sizeof(VP8_BD_VALUE) * CHAR_BIT) - CHAR_BIT - (count + CHAR_BIT);
  size_t bytes_left = (nuint)(br->user_buffer_end - bufptr);
  size_t bits_left = bytes_left * CHAR_BIT;
  int x = shift + CHAR_BIT - (int)bits_left;
  int loop_end = 0;
  byte* decrypted = stackalloc byte[sizeof(VP8_BD_VALUE)+1];

  if ((br->decrypt_cb) != null) {
    size_t n = (nuint)(VPXMIN((size_t)(sizeof(VP8_BD_VALUE) + 1), bytes_left));
    br->decrypt_cb(br->decrypt_state, bufptr, decrypted, (int)n);
    bufptr = decrypted;
  }

  if (x >= 0) {
    count += VP8_LOTS_OF_BITS;
    loop_end = x;
  }

  if (x < 0 || (bits_left != 0)) {
    while (shift >= loop_end) {
      count += CHAR_BIT;
      value |= (VP8_BD_VALUE)(*bufptr) << shift;
      ++bufptr;
      ++br->user_buffer;
      shift -= CHAR_BIT;
    }
  }

  br->value = value;
  br->count = count;
}
}

internal unsafe struct BOOL_DECODER
{
    public byte* user_buffer_end;
    public byte* user_buffer;
    public VP8_BD_VALUE value;
    public int count;
    public uint range;
    public vpx_decrypt_cb decrypt_cb;
    public void* decrypt_state;
}
