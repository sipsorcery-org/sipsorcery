//-----------------------------------------------------------------------------
// Filename: bitwriter.cs
//
// Description: Port of:
//  - vpx_dsp/bitwriter.h
//  - vpx_dsp/bitwriter.c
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

internal static unsafe partial class bitwriter
{
    // ---- bitwriter.h ----


    // Returns 0 on success and returns -1 in case of error.

    internal static void vpx_write(vpx_writer* br, int bit, int probability)
    {
  uint split;
  int count = br->count;
  uint range = br->range;
  uint lowvalue = br->lowvalue;
  int shift;

  split = (uint)(1 + (((range - 1) * probability) >> 8));

  range = split;

  if (bit != 0) {
    lowvalue += split;
    range = br->range - split;
  }

  shift = vpx_norm[range];

  range <<= shift;
  count += shift;

  if (count >= 0) {
    int offset = shift - count;

    if ((br->error) == 0) {
      if (((lowvalue << (offset - 1)) & 0x80000000) != 0) {
        int x = (int)br->pos - 1;

        while (x >= 0 && br->buffer[x] == 0xff) {
          br->buffer[x] = 0;
          x--;
        }

        // TODO(wtc): How to prove x >= 0?
        br->buffer[x] += 1;
      }

      if (br->pos < br->size) {
        br->buffer[br->pos++] = (byte)((lowvalue >> (24 - offset)) & 0xff);
      } else {
        br->error = 1;
      }
    }
    lowvalue <<= offset;
    shift = count;
    lowvalue &= 0xffffff;
    count -= 8;
  }

  lowvalue <<= shift;
  br->count = count;
  br->lowvalue = lowvalue;
  br->range = range;
}

    internal static void vpx_write_bit(vpx_writer* w, int bit)
    {
  vpx_write(w, bit, 128);  // vpx_prob_half
}

    internal static void vpx_write_literal(vpx_writer* w, int data, int bits)
    {
  int bit;

  for (bit = bits - 1; bit >= 0; bit--) vpx_write_bit(w, 1 & (data >> bit));
}

    // ---- bitwriter.c ----

    internal static void vpx_start_encode(vpx_writer* br, uint8_t* source, size_t size)
    {
  br->lowvalue = 0;
  br->range = 255;
  br->count = -24;
  br->error = 0;
  br->pos = 0;
  // Make sure it is safe to cast br->pos to int in vpx_write().
  if (size > INT_MAX) size = INT_MAX;
  br->size = (uint)size;
  br->buffer = source;
  vpx_write_bit(br, 0);
}

    internal static int vpx_stop_encode(vpx_writer* br)
    {
  int i;

  for (i = 0; i < 32; i++) vpx_write_bit(br, 0);

  // Ensure there's no ambigous collision with any index marker bytes
  if (((br->error) == 0) && (br->buffer[br->pos - 1] & 0xe0) == 0xc0) {
    if (br->pos < br->size) {
      br->buffer[br->pos++] = 0;
    } else {
      br->error = 1;
    }
  }

  return ((br->error) != 0) ? -1 : 0;
}
}

internal unsafe struct vpx_writer
{
    public uint lowvalue;
    public uint range;
    public int count;
    public int error;
    public uint pos;
    public uint size;
    public uint8_t* buffer;
}
