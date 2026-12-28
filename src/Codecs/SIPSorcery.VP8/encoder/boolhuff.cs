//-----------------------------------------------------------------------------
// Filename: boolhuff.cs
//
// Description: Port of:
//  - vp8/encoder/boolhuff.h
//  - vp8/encoder/boolhuff.c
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

internal static unsafe partial class boolhuff
{
    // ---- boolhuff.h ----

    /****************************************************************************
     *
     *   Module Title :     boolhuff.h
     *
     *   Description  :     Bool Coder header file.
     *
     ****************************************************************************/


    internal static int validate_buffer(byte* start, size_t len, byte* end, vpx_internal_error_info* error)
    {
  if (start + len > start && start + len < end) {
    return 1;
  } else {
    vpx_internal_error(error, VPX_CODEC_CORRUPT_FRAME,
                       "Truncated packet or corrupt partition ");
  }

  return 0;
}
    internal static void vp8_encode_bool(BOOL_CODER* bc, int bit, int probability)
    {
  uint split;
  int count = bc->count;
  uint range = bc->range;
  uint lowvalue = bc->lowvalue;
  int shift;

  split = (uint)(1 + (((range - 1) * probability) >> 8));

  range = split;

  if (bit != 0) {
    lowvalue += split;
    range = bc->range - split;
  }

  shift = vp8_norm[range];

  range <<= shift;
  count += shift;

  if (count >= 0) {
    int offset = shift - count;

    if (((lowvalue << (offset - 1)) & 0x80000000) != 0) {
      int x = (int)(bc->pos - 1);

      while (x >= 0 && bc->buffer[x] == 0xff) {
        bc->buffer[x] = (byte)0;
        x--;
      }

      bc->buffer[x] += 1;
    }

    validate_buffer(bc->buffer + bc->pos, 1, bc->buffer_end, bc->error);
    bc->buffer[bc->pos++] = ((byte)(lowvalue >> (24 - offset) & 0xff));

    shift = count;
    lowvalue = (uint)((int)(((uint64_t)lowvalue << offset) & 0xffffff));
    count -= 8;
  }

  lowvalue <<= shift;
  bc->count = count;
  bc->lowvalue = lowvalue;
  bc->range = range;
}

    // ---- boolhuff.c ----

    internal static readonly uint* vp8_prob_cost = Tab.U32(
        2047, 2047, 1791, 1641, 1535, 1452, 1385, 1328, 1279, 1235, 1196, 1161, 1129, 1099, 1072, 1046,
        1023, 1000, 979, 959, 940, 922, 905, 889, 873, 858, 843, 829, 816, 803, 790, 778,
        767, 755, 744, 733, 723, 713, 703, 693, 684, 675, 666, 657, 649, 641, 633, 625,
        617, 609, 602, 594, 587, 580, 573, 567, 560, 553, 547, 541, 534, 528, 522, 516,
        511, 505, 499, 494, 488, 483, 477, 472, 467, 462, 457, 452, 447, 442, 437, 433,
        428, 424, 419, 415, 410, 406, 401, 397, 393, 389, 385, 381, 377, 373, 369, 365,
        361, 357, 353, 349, 346, 342, 338, 335, 331, 328, 324, 321, 317, 314, 311, 307,
        304, 301, 297, 294, 291, 288, 285, 281, 278, 275, 272, 269, 266, 263, 260, 257,
        255, 252, 249, 246, 243, 240, 238, 235, 232, 229, 227, 224, 221, 219, 216, 214,
        211, 208, 206, 203, 201, 198, 196, 194, 191, 189, 186, 184, 181, 179, 177, 174,
        172, 170, 168, 165, 163, 161, 159, 156, 154, 152, 150, 148, 145, 143, 141, 139,
        137, 135, 133, 131, 129, 127, 125, 123, 121, 119, 117, 115, 113, 111, 109, 107,
        105, 103, 101, 99, 97, 95, 93, 92, 90, 88, 86, 84, 82, 81, 79, 77,
        75, 73, 72, 70, 68, 66, 65, 63, 61, 60, 58, 56, 55, 53, 51, 50,
        48, 46, 45, 43, 41, 40, 38, 37, 35, 33, 32, 30, 29, 27, 25, 24,
        22, 21, 19, 18, 16, 15, 13, 12, 10, 9, 7, 6, 4, 3, 1, 1);

    internal static void vp8_start_encode(BOOL_CODER* bc, byte* source, byte* source_end)
    {
  bc->lowvalue = 0;
  bc->range = 255;
  bc->count = -24;
  bc->buffer = source;
  bc->buffer_end = source_end;
  bc->pos = 0;
}

    internal static void vp8_stop_encode(BOOL_CODER* bc)
    {
  int i;

  for (i = 0; i < 32; ++i) vp8_encode_bool(bc, 0, 128);
}

    internal static void vp8_encode_value(BOOL_CODER* bc, int data, int bits)
    {
  int bit;

  for (bit = bits - 1; bit >= 0; bit--) {
    vp8_encode_bool(bc, (1 & (data >> bit)), 0x80);
  }
}
}

internal unsafe struct BOOL_CODER
{
    public uint lowvalue;
    public uint range;
    public int count;
    public uint pos;
    public byte* buffer;
    public byte* buffer_end;
    public vpx_internal_error_info* error;
}
