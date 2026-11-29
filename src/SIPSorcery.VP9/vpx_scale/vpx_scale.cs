//-----------------------------------------------------------------------------
// Filename: vpx_scale.cs
//
// Description: Port of:
//  - vpx_scale/vpx_scale.h
//  - vpx_scale/generic/vpx_scale.c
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

internal static unsafe partial class vpx_scale
{
    // ---- vpx_scale.h ----

    // ---- vpx_scale.c ----

    /****************************************************************************
     *
     *   Module Title :     scale.c
     *
     *   Description  :     Image scaling functions.
     *
     ***************************************************************************/

    /****************************************************************************
     *  Header Files
     ****************************************************************************/


    /****************************************************************************
     *
     *  ROUTINE       : scale1d_2t1_i
     *
     *  INPUTS        : const unsigned char *source : Pointer to data to be scaled.
     *                  int source_step             : Number of pixels to step on in
     *                                                source.
     *                  unsigned int source_scale   : Scale for source (UNUSED).
     *                  unsigned int source_length  : Length of source (UNUSED).
     *                  unsigned char *dest         : Pointer to output data array.
     *                  int dest_step               : Number of pixels to step on in
     *                                                destination.
     *                  unsigned int dest_scale     : Scale for destination
     *                                                (UNUSED).
     *                  unsigned int dest_length    : Length of destination.
     *
     *  OUTPUTS       : None.
     *
     *  RETURNS       : void
     *
     *  FUNCTION      : Performs 2-to-1 interpolated scaling.
     *
     *  SPECIAL NOTES : None.
     *
     ****************************************************************************/
    private static void scale1d_2t1_i(byte* source, int source_step, uint source_scale, uint source_length, byte* dest, int dest_step, uint dest_scale, uint dest_length)
    {
  uint i; uint j;
  uint temp;
  int source_pitch = source_step;
  _ = source_length;
  _ = source_scale;
  _ = dest_scale;

  source_step *= 2;
  dest[0] = source[0];

  for (i = (uint)dest_step, j = (uint)source_step; i < dest_length * dest_step;
       i += unchecked((uint)dest_step), j += unchecked((uint)source_step)) {
    temp = 8;
    temp += unchecked((uint)(3 * source[j - source_pitch]));
    temp += unchecked((uint)(10 * source[j]));
    temp += unchecked((uint)(3 * source[j + source_pitch]));
    temp >>= 4;
    dest[i] = (byte)(temp);
  }
}

    /****************************************************************************
     *
     *  ROUTINE       : scale1d_2t1_ps
     *
     *  INPUTS        : const unsigned char *source : Pointer to data to be scaled.
     *                  int source_step             : Number of pixels to step on in
     *                                                source.
     *                  unsigned int source_scale   : Scale for source (UNUSED).
     *                  unsigned int source_length  : Length of source (UNUSED).
     *                  unsigned char *dest         : Pointer to output data array.
     *                  int dest_step               : Number of pixels to step on in
     *                                                destination.
     *                  unsigned int dest_scale     : Scale for destination
     *                                                (UNUSED).
     *                  unsigned int dest_length    : Length of destination.
     *
     *  OUTPUTS       : None.
     *
     *  RETURNS       : void
     *
     *  FUNCTION      : Performs 2-to-1 point subsampled scaling.
     *
     *  SPECIAL NOTES : None.
     *
     ****************************************************************************/
    private static void scale1d_2t1_ps(byte* source, int source_step, uint source_scale, uint source_length, byte* dest, int dest_step, uint dest_scale, uint dest_length)
    {
  uint i; uint j;

  _ = source_length;
  _ = source_scale;
  _ = dest_scale;

  source_step *= 2;
  j = 0;

  for (i = 0; i < dest_length * dest_step; i += unchecked((uint)dest_step), j += unchecked((uint)source_step))
    dest[i] = source[j];
}
    /****************************************************************************
     *
     *  ROUTINE       : scale1d_c
     *
     *  INPUTS        : const unsigned char *source : Pointer to data to be scaled.
     *                  int source_step             : Number of pixels to step on in
     *                                                source.
     *                  unsigned int source_scale   : Scale for source.
     *                  unsigned int source_length  : Length of source (UNUSED).
     *                  unsigned char *dest         : Pointer to output data array.
     *                  int dest_step               : Number of pixels to step on in
     *                                                destination.
     *                  unsigned int dest_scale     : Scale for destination.
     *                  unsigned int dest_length    : Length of destination.
     *
     *  OUTPUTS       : None.
     *
     *  RETURNS       : void
     *
     *  FUNCTION      : Performs linear interpolation in one dimension.
     *
     *  SPECIAL NOTES : None.
     *
     ****************************************************************************/
    private static void scale1d_c(byte* source, int source_step, uint source_scale, uint source_length, byte* dest, int dest_step, uint dest_scale, uint dest_length)
    {
  uint i;
  uint round_value = dest_scale / 2;
  uint left_modifier = dest_scale;
  uint right_modifier = 0;
  byte left_pixel = *source;
  byte right_pixel = *(source + source_step);

  _ = source_length;

  /* These asserts are needed if there are boundary issues... */
  /*assert ( dest_scale > source_scale );*/
  /*assert ( (source_length-1) * dest_scale >= (dest_length-1) * source_scale
   * );*/

  Debug.Assert(dest_scale != 0);
  for (i = 0; i < dest_length * dest_step; i += unchecked((uint)dest_step)) {
    dest[i] = (byte)((left_modifier * left_pixel +
                      right_modifier * right_pixel + round_value) /
                     dest_scale);

    right_modifier += source_scale;

    while (right_modifier > dest_scale) {
      right_modifier -= dest_scale;
      source += source_step;
      left_pixel = *source;
      right_pixel = *(source + source_step);
    }

    left_modifier = dest_scale - right_modifier;
  }
}

    /****************************************************************************
     *
     *  ROUTINE       : Scale2D
     *
     *  INPUTS        : const unsigned char *source    : Pointer to data to be
     *                                                   scaled.
     *                  int source_pitch               : Stride of source image.
     *                  unsigned int source_width      : Width of input image.
     *                  unsigned int source_height     : Height of input image.
     *                  unsigned char *dest            : Pointer to output data
     *                                                   array.
     *                  int dest_pitch                 : Stride of destination
     *                                                   image.
     *                  unsigned int dest_width        : Width of destination image.
     *                  unsigned int dest_height       : Height of destination
     *                                                   image.
     *                  unsigned char *temp_area       : Pointer to temp work area.
     *                  unsigned char temp_area_height : Height of temp work area.
     *                  unsigned int hscale            : Horizontal scale factor
     *                                                   numerator.
     *                  unsigned int hratio            : Horizontal scale factor
     *                                                   denominator.
     *                  unsigned int vscale            : Vertical scale factor
     *                                                   numerator.
     *                  unsigned int vratio            : Vertical scale factor
     *                                                   denominator.
     *                  unsigned int interlaced        : Interlace flag.
     *
     *  OUTPUTS       : None.
     *
     *  RETURNS       : void
     *
     *  FUNCTION      : Performs 2-tap linear interpolation in two dimensions.
     *
     *  SPECIAL NOTES : Expansion is performed one band at a time to help with
     *                  caching.
     *
     ****************************************************************************/
    private static void Scale2D(byte* source, int source_pitch, uint source_width, uint source_height, byte* dest, int dest_pitch, uint dest_width, uint dest_height, byte* temp_area, byte temp_area_height, uint hscale, uint hratio, uint vscale, uint vratio, uint interlaced)
    {
  /*unsigned*/
  int i; int j; int k;
  int bands;
  int dest_band_height = default;
  int source_band_height = default;

  // typedef void Scale1D(...)
  delegate*<byte*, int, uint, uint, byte*, int, uint, uint, void> Scale1Dv = &scale1d_c;
  delegate*<byte*, int, uint, uint, byte*, int, uint, uint, void> Scale1Dh = &scale1d_c;

  delegate*<byte*, uint, byte*, uint, void> horiz_line_scale = null;
  delegate*<byte*, uint, byte*, uint, uint, void> vert_band_scale = null;

  int ratio_scalable = 1;
  int interpolation = 0;

  byte* source_base;
  byte* line_src;

  source_base = (byte *)source;

  if (source_pitch < 0) {
    int offset;

    offset = ((int)(source_height - 1));
    offset *= source_pitch;

    source_base += offset;
  }

  /* find out the ratio for each direction */
  switch (hratio * 10 / hscale) {
    case 8:
      /* 4-5 Scale in Width direction */
      horiz_line_scale = &vp8_horizontal_line_5_4_scale_c;
      break;
    case 6:
      /* 3-5 Scale in Width direction */
      horiz_line_scale = &vp8_horizontal_line_5_3_scale_c;
      break;
    case 5:
      /* 1-2 Scale in Width direction */
      horiz_line_scale = &vp8_horizontal_line_2_1_scale_c;
      break;
    default:
      /* The ratio is not acceptable now */
      /* throw("The ratio is not acceptable for now!"); */
      ratio_scalable = 0;
      break;
  }

  switch (vratio * 10 / vscale) {
    case 8:
      /* 4-5 Scale in vertical direction */
      vert_band_scale = &vp8_vertical_band_5_4_scale_c;
      source_band_height = 5;
      dest_band_height = 4;
      break;
    case 6:
      /* 3-5 Scale in vertical direction */
      vert_band_scale = &vp8_vertical_band_5_3_scale_c;
      source_band_height = 5;
      dest_band_height = 3;
      break;
    case 5:
      /* 1-2 Scale in vertical direction */

      if (interlaced != 0) {
        /* if the content is interlaced, point sampling is used */
        vert_band_scale = &vp8_vertical_band_2_1_scale_c;
      } else {
        interpolation = 1;
        /* if the content is progressive, interplo */
        vert_band_scale = &vp8_vertical_band_2_1_scale_i_c;
      }

      source_band_height = 2;
      dest_band_height = 1;
      break;
    default:
      /* The ratio is not acceptable now */
      /* throw("The ratio is not acceptable for now!"); */
      ratio_scalable = 0;
      break;
  }

  if (ratio_scalable != 0) {
    if (source_height == dest_height) {
      /* for each band of the image */
      for (k = 0; k < (int)dest_height; k++) {
        horiz_line_scale(source, source_width, dest, dest_width);
        source += source_pitch;
        dest += dest_pitch;
      }

      return;
    }

    if (interpolation != 0) {
      if (source < source_base) source = source_base;

      horiz_line_scale(source, source_width, temp_area, dest_width);
    }

    for (k = 0;
         k < (int)(dest_height + dest_band_height - 1) / dest_band_height;
         k++) {
      /* scale one band horizontally */
      for (i = 0; i < source_band_height; i++) {
        /* Trap case where we could read off the base of the source buffer */

        line_src = (byte *)source + i * source_pitch;

        if (line_src < source_base) line_src = source_base;

        horiz_line_scale(line_src, source_width,
                         temp_area + (i + 1) * dest_pitch, dest_width);
      }

      /* Vertical scaling is in place */
      vert_band_scale(temp_area + dest_pitch, (uint)dest_pitch, dest, (uint)dest_pitch,
                      dest_width);

      if (interpolation != 0)
        memcpy(temp_area, temp_area + source_band_height * dest_pitch,
               dest_width);

      /* Next band... */
      source += (uint)source_band_height * source_pitch;
      dest += (uint)dest_band_height * dest_pitch;
    }

    return;
  }

  if (hscale == 2 && hratio == 1) Scale1Dh = &scale1d_2t1_ps;

  if (vscale == 2 && vratio == 1) {
    if (interlaced != 0)
      Scale1Dv = &scale1d_2t1_ps;
    else
      Scale1Dv = &scale1d_2t1_i;
  }

  if (source_height == dest_height) {
    /* for each band of the image */
    for (k = 0; k < (int)dest_height; k++) {
      Scale1Dh(source, 1, hscale, source_width + 1, dest, 1, hratio,
               dest_width);
      source += source_pitch;
      dest += dest_pitch;
    }

    return;
  }

  if (dest_height > source_height) {
    dest_band_height = temp_area_height - 1;
    source_band_height = (int)(dest_band_height * source_height / dest_height);
  } else {
    source_band_height = temp_area_height - 1;
    dest_band_height = (int)(source_band_height * vratio / vscale);
  }

  /* first row needs to be done so that we can stay one row ahead for vertical
   * zoom */
  Scale1Dh(source, 1, hscale, source_width + 1, temp_area, 1, hratio,
           dest_width);

  /* for each band of the image */
  bands = (int)((dest_height + dest_band_height - 1) / dest_band_height);

  for (k = 0; k < bands; k++) {
    /* scale one band horizontally */
    for (i = 1; i < source_band_height + 1; i++) {
      if (k * source_band_height + i < (int)source_height) {
        Scale1Dh(source + i * source_pitch, 1, hscale, source_width + 1,
                 temp_area + i * dest_pitch, 1, hratio, dest_width);
      } else { /*  Duplicate the last row */
        /* copy temp_area row 0 over from last row in the past */
        memcpy(temp_area + i * dest_pitch, temp_area + (i - 1) * dest_pitch,
               dest_pitch);
      }
    }

    /* scale one band vertically */
    for (j = 0; j < (int)dest_width; j++) {
      Scale1Dv(&temp_area[j], dest_pitch, vscale, (uint)(source_band_height + 1),
               &dest[j], dest_pitch, vratio, (uint)dest_band_height);
    }

    /* copy temp_area row 0 over from last row in the past */
    memcpy(temp_area, temp_area + source_band_height * dest_pitch, dest_pitch);

    /* move to the next band */
    source += source_band_height * source_pitch;
    dest += dest_band_height * dest_pitch;
  }
}

    /****************************************************************************
     *
     *  ROUTINE       : vpx_scale_frame
     *
     *  INPUTS        : YV12_BUFFER_CONFIG *src        : Pointer to frame to be
     *                                                   scaled.
     *                  YV12_BUFFER_CONFIG *dst        : Pointer to buffer to hold
     *                                                   scaled frame.
     *                  unsigned char *temp_area       : Pointer to temp work area.
     *                  unsigned char temp_area_height : Height of temp work area.
     *                  unsigned int hscale            : Horizontal scale factor
     *                                                   numerator.
     *                  unsigned int hratio            : Horizontal scale factor
     *                                                   denominator.
     *                  unsigned int vscale            : Vertical scale factor
     *                                                   numerator.
     *                  unsigned int vratio            : Vertical scale factor
     *                                                   denominator.
     *                  unsigned int interlaced        : Interlace flag.
     *
     *  OUTPUTS       : None.
     *
     *  RETURNS       : void
     *
     *  FUNCTION      : Performs 2-tap linear interpolation in two dimensions.
     *
     *  SPECIAL NOTES : Expansion is performed one band at a time to help with
     *                  caching.
     *
     ****************************************************************************/
    internal static void vpx_scale_frame(YV12_BUFFER_CONFIG* src, YV12_BUFFER_CONFIG* dst, byte* temp_area, byte temp_height, uint hscale, uint hratio, uint vscale, uint vratio, uint interlaced)
    {
  int i;
  int dw = (int)((hscale - 1 + src->y_width * hratio) / hscale);
  int dh = (int)((vscale - 1 + src->y_height * vratio) / vscale);

  /* call our internal scaling routines!! */
  Scale2D((byte *)src->y_buffer, src->y_stride, (uint)(src->y_width),
          (uint)(src->y_height), (byte *)dst->y_buffer, dst->y_stride, (uint)dw, (uint)dh,
          temp_area, temp_height, hscale, hratio, vscale, vratio, interlaced);

  if (dw < (int)dst->y_width)
    for (i = 0; i < dh; i++)
      memset(dst->y_buffer + i * dst->y_stride + dw - 1,
             dst->y_buffer[i * dst->y_stride + dw - 2], dst->y_width - dw + 1);

  if (dh < (int)dst->y_height)
    for (i = dh - 1; i < (int)dst->y_height; i++)
      memcpy(dst->y_buffer + i * dst->y_stride,
             dst->y_buffer + (dh - 2) * dst->y_stride, dst->y_width + 1);

  Scale2D((byte *)src->u_buffer, src->uv_stride, (uint)(src->uv_width),
          (uint)(src->uv_height), (byte *)dst->u_buffer, dst->uv_stride,
          (uint)(dw / 2), (uint)(dh / 2), temp_area, temp_height, hscale, hratio, vscale,
          vratio, interlaced);

  if (dw / 2 < (int)dst->uv_width)
    for (i = 0; i < dst->uv_height; i++)
      memset(dst->u_buffer + i * dst->uv_stride + dw / 2 - 1,
             dst->u_buffer[i * dst->uv_stride + dw / 2 - 2],
             dst->uv_width - dw / 2 + 1);

  if (dh / 2 < (int)dst->uv_height)
    for (i = dh / 2 - 1; i < (int)dst->y_height / 2; i++)
      memcpy(dst->u_buffer + i * dst->uv_stride,
             dst->u_buffer + (dh / 2 - 2) * dst->uv_stride, dst->uv_width);

  Scale2D((byte *)src->v_buffer, src->uv_stride, (uint)(src->uv_width),
          (uint)(src->uv_height), (byte *)dst->v_buffer, dst->uv_stride,
          (uint)(dw / 2), (uint)(dh / 2), temp_area, temp_height, hscale, hratio, vscale,
          vratio, interlaced);

  if (dw / 2 < (int)dst->uv_width)
    for (i = 0; i < dst->uv_height; i++)
      memset(dst->v_buffer + i * dst->uv_stride + dw / 2 - 1,
             dst->v_buffer[i * dst->uv_stride + dw / 2 - 2],
             dst->uv_width - dw / 2 + 1);

  if (dh / 2 < (int)dst->uv_height)
    for (i = dh / 2 - 1; i < (int)dst->y_height / 2; i++)
      memcpy(dst->v_buffer + i * dst->uv_stride,
             dst->v_buffer + (dh / 2 - 2) * dst->uv_stride, dst->uv_width);
}
}

internal unsafe struct SCALE_VARS
{
    public int expanded_frame_width;
    public int expanded_frame_height;
    public int HScale;
    public int HRatio;
    public int VScale;
    public int VRatio;
    public YV12_BUFFER_CONFIG* src_yuv_config;
    public YV12_BUFFER_CONFIG* dst_yuv_config;
}
