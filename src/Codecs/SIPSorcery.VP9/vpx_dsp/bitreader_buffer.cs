//-----------------------------------------------------------------------------
// Filename: bitreader_buffer.cs
//
// Description: Port of:
//  - vpx_dsp/bitreader_buffer.h
//  - vpx_dsp/bitreader_buffer.c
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
 *  Copyright (c) 2013 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class bitreader_buffer
{
    // ---- bitreader_buffer.h ----


    // ---- bitreader_buffer.c ----

    internal static size_t vpx_rb_bytes_read(vpx_read_bit_buffer* rb)
    {
  return (rb->bit_offset + 7) >> 3;
}

    internal static int vpx_rb_read_bit(vpx_read_bit_buffer* rb)
    {
  size_t off = rb->bit_offset;
  size_t p = off >> 3;
  int q = 7 - (int)(off & 0x7);
  if (rb->bit_buffer + p < rb->bit_buffer_end) {
    int bit = (rb->bit_buffer[p] >> q) & 1;
    rb->bit_offset = off + 1;
    return bit;
  } else {
    if (rb->error_handler != null) rb->error_handler(rb->error_handler_data);
    return 0;
  }
}

    internal static int vpx_rb_read_literal(vpx_read_bit_buffer* rb, int bits)
    {
  int value = 0; int bit;
  for (bit = bits - 1; bit >= 0; bit--) value |= vpx_rb_read_bit(rb) << bit;
  return value;
}

    internal static int vpx_rb_read_signed_literal(vpx_read_bit_buffer* rb, int bits)
    {
  int value = vpx_rb_read_literal(rb, bits);
  return ((vpx_rb_read_bit(rb)) != 0) ? -value : value;
}

    internal static int vpx_rb_read_inv_signed_literal(vpx_read_bit_buffer* rb, int bits)
    {
  return vpx_rb_read_signed_literal(rb, bits);
}
}

internal unsafe struct vpx_read_bit_buffer
{
    public uint8_t* bit_buffer;
    public uint8_t* bit_buffer_end;
    public size_t bit_offset;
    public void* error_handler_data;
    public vpx_rb_error_handler error_handler;
}
