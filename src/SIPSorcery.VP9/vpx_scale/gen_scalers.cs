//-----------------------------------------------------------------------------
// Filename: gen_scalers.cs
//
// Description: Port of:
//  - vpx_scale/generic/gen_scalers.c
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

internal static unsafe partial class gen_scalers
{
    // ---- gen_scalers.c ----

    /****************************************************************************
     *  Imports
     ****************************************************************************/

    /****************************************************************************
     *
     *
     *  INPUTS        : const unsigned char *source : Pointer to source data.
     *                  unsigned int source_width   : Stride of source.
     *                  unsigned char *dest         : Pointer to destination data.
     *                  unsigned int dest_width     : Stride of dest (UNUSED).
     *
     *  OUTPUTS       : None.
     *
     *  RETURNS       : void
     *
     *  FUNCTION      : Copies horizontal line of pixels from source to
     *                  destination scaling up by 4 to 5.
     *
     *  SPECIAL NOTES : None.
     *
     ****************************************************************************/
    internal static void vp8_horizontal_line_5_4_scale_c(byte* source, uint source_width, byte* dest, uint dest_width)
    {
  uint i;
  uint a; uint b; uint c; uint d; uint e;
  byte* des = dest;
  byte* src = source;

  _ = dest_width;

  for (i = 0; i < source_width; i += 5) {
    a = src[0];
    b = src[1];
    c = src[2];
    d = src[3];
    e = src[4];

    des[0] = (byte)a;
    des[1] = (byte)((b * 192 + c * 64 + 128) >> 8);
    des[2] = (byte)((c * 128 + d * 128 + 128) >> 8);
    des[3] = (byte)((d * 64 + e * 192 + 128) >> 8);

    src += 5;
    des += 4;
  }
}

    internal static void vp8_vertical_band_5_4_scale_c(byte* source, uint src_pitch, byte* dest, uint dest_pitch, uint dest_width)
    {
  uint i;
  uint a; uint b; uint c; uint d; uint e;
  byte* des = dest;
  byte* src = source;

  for (i = 0; i < dest_width; i++) {
    a = src[0 * src_pitch];
    b = src[1 * src_pitch];
    c = src[2 * src_pitch];
    d = src[3 * src_pitch];
    e = src[4 * src_pitch];

    des[0 * dest_pitch] = (byte)a;
    des[1 * dest_pitch] = (byte)((b * 192 + c * 64 + 128) >> 8);
    des[2 * dest_pitch] = (byte)((c * 128 + d * 128 + 128) >> 8);
    des[3 * dest_pitch] = (byte)((d * 64 + e * 192 + 128) >> 8);

    src++;
    des++;
  }
}

    /*7***************************************************************************
     *
     *  ROUTINE       : vp8_horizontal_line_3_5_scale_c
     *
     *  INPUTS        : const unsigned char *source : Pointer to source data.
     *                  unsigned int source_width   : Stride of source.
     *                  unsigned char *dest         : Pointer to destination data.
     *                  unsigned int dest_width     : Stride of dest (UNUSED).
     *
     *  OUTPUTS       : None.
     *
     *  RETURNS       : void
     *
     *  FUNCTION      : Copies horizontal line of pixels from source to
     *                  destination scaling up by 3 to 5.
     *
     *  SPECIAL NOTES : None.
     *
     *
     ****************************************************************************/
    internal static void vp8_horizontal_line_5_3_scale_c(byte* source, uint source_width, byte* dest, uint dest_width)
    {
  uint i;
  uint a; uint b; uint c; uint d; uint e;
  byte* des = dest;
  byte* src = source;

  _ = dest_width;

  for (i = 0; i < source_width; i += 5) {
    a = src[0];
    b = src[1];
    c = src[2];
    d = src[3];
    e = src[4];

    des[0] = (byte)a;
    des[1] = (byte)((b * 85 + c * 171 + 128) >> 8);
    des[2] = (byte)((d * 171 + e * 85 + 128) >> 8);

    src += 5;
    des += 3;
  }
}

    internal static void vp8_vertical_band_5_3_scale_c(byte* source, uint src_pitch, byte* dest, uint dest_pitch, uint dest_width)
    {
  uint i;
  uint a; uint b; uint c; uint d; uint e;
  byte* des = dest;
  byte* src = source;

  for (i = 0; i < dest_width; i++) {
    a = src[0 * src_pitch];
    b = src[1 * src_pitch];
    c = src[2 * src_pitch];
    d = src[3 * src_pitch];
    e = src[4 * src_pitch];

    des[0 * dest_pitch] = (byte)a;
    des[1 * dest_pitch] = (byte)((b * 85 + c * 171 + 128) >> 8);
    des[2 * dest_pitch] = (byte)((d * 171 + e * 85 + 128) >> 8);

    src++;
    des++;
  }
}

    /****************************************************************************
     *
     *  ROUTINE       : vp8_horizontal_line_1_2_scale_c
     *
     *  INPUTS        : const unsigned char *source : Pointer to source data.
     *                  unsigned int source_width   : Stride of source.
     *                  unsigned char *dest         : Pointer to destination data.
     *                  unsigned int dest_width     : Stride of dest (UNUSED).
     *
     *  OUTPUTS       : None.
     *
     *  RETURNS       : void
     *
     *  FUNCTION      : Copies horizontal line of pixels from source to
     *                  destination scaling up by 1 to 2.
     *
     *  SPECIAL NOTES : None.
     *
     ****************************************************************************/
    internal static void vp8_horizontal_line_2_1_scale_c(byte* source, uint source_width, byte* dest, uint dest_width)
    {
  uint i;
  uint a;
  byte* des = dest;
  byte* src = source;

  _ = dest_width;

  for (i = 0; i < source_width; i += 2) {
    a = src[0];
    des[0] = (byte)(a);
    src += 2;
    des += 1;
  }
}

    internal static void vp8_vertical_band_2_1_scale_c(byte* source, uint src_pitch, byte* dest, uint dest_pitch, uint dest_width)
    {
  _ = dest_pitch;
  _ = src_pitch;
  memcpy(dest, source, dest_width);
}

    internal static void vp8_vertical_band_2_1_scale_i_c(byte* source, uint src_pitch, byte* dest, uint dest_pitch, uint dest_width)
    {
  int i;
  int temp;
  int width = (int)dest_width;

  _ = dest_pitch;

  for (i = 0; i < width; i++) {
    temp = 8;
    temp += source[i - (int)src_pitch] * 3;
    temp += source[i] * 10;
    temp += source[i + src_pitch] * 3;
    temp >>= 4;
    dest[i] = (byte)(temp);
  }
}
}
