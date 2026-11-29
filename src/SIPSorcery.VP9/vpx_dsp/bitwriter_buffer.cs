//-----------------------------------------------------------------------------
// Filename: bitwriter_buffer.cs
//
// Description: Port of:
//  - vpx_dsp/bitwriter_buffer.h
//  - vpx_dsp/bitwriter_buffer.c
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

internal static unsafe partial class bitwriter_buffer
{
    // ---- bitwriter_buffer.h ----


    // Must not be called if vpx_wb_has_error(wb) returns true.

    // ---- bitwriter_buffer.c ----

    internal static void vpx_wb_init(vpx_write_bit_buffer* wb, uint8_t* bit_buffer, size_t size)
    {
  wb->error = 0;
  wb->bit_offset = 0;
  wb->size = size;
  wb->bit_buffer = bit_buffer;
}

    internal static int vpx_wb_has_error(vpx_write_bit_buffer* wb)
    {
  return wb->error;
}

    internal static size_t vpx_wb_bytes_written(vpx_write_bit_buffer* wb)
    {
  Debug.Assert((wb->error) == 0);
  return wb->bit_offset / CHAR_BIT + (nuint)((wb->bit_offset % CHAR_BIT > 0) ? 1 : 0);
}

    internal static void vpx_wb_write_bit(vpx_write_bit_buffer* wb, int bit)
    {
  if ((wb->error) != 0) return;
  int off = (int)wb->bit_offset;
  int p = off / CHAR_BIT;
  int q = CHAR_BIT - 1 - off % CHAR_BIT;
  if ((size_t)p >= wb->size) {
    wb->error = 1;
    return;
  }
  if (q == CHAR_BIT - 1) {
    wb->bit_buffer[p] = (byte)(bit << q);
  } else {
    Debug.Assert((wb->bit_buffer[p] & (1 << q)) == 0);
    wb->bit_buffer[p] |= unchecked((byte)(bit << q));
  }
  wb->bit_offset = (nuint)(off + 1);
}

    internal static void vpx_wb_write_literal(vpx_write_bit_buffer* wb, int data, int bits)
    {
  int bit;
  for (bit = bits - 1; bit >= 0; bit--) vpx_wb_write_bit(wb, (data >> bit) & 1);
}

    internal static void vpx_wb_write_inv_signed_literal(vpx_write_bit_buffer* wb, int data, int bits)
    {
  vpx_wb_write_literal(wb, abs(data), bits);
  vpx_wb_write_bit(wb, ((data < 0) ? 1 : 0));
}
}

internal unsafe struct vpx_write_bit_buffer
{
    public int error;
    public size_t bit_offset;
    public size_t size;
    public uint8_t* bit_buffer;
}
