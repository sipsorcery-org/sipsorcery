//-----------------------------------------------------------------------------
// Filename: yv12extend.cs
//
// Description: Port of:
//  - vpx_scale/generic/yv12extend.c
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

internal static unsafe partial class yv12extend
{
    // ---- yv12extend.c ----

    private static void extend_plane(uint8_t* src, int src_stride, int width, int height, int extend_top, int extend_left, int extend_bottom, int extend_right)
    {
  int i;
  int linesize = extend_left + extend_right + width;

  /* copy the left and right most columns out */
  uint8_t* src_ptr1 = src;
  uint8_t* src_ptr2 = src + width - 1;
  uint8_t* dst_ptr1 = src - extend_left;
  uint8_t* dst_ptr2 = src + width;

  for (i = 0; i < height; ++i) {
    memset(dst_ptr1, src_ptr1[0], extend_left);
    memset(dst_ptr2, src_ptr2[0], extend_right);
    src_ptr1 += src_stride;
    src_ptr2 += src_stride;
    dst_ptr1 += src_stride;
    dst_ptr2 += src_stride;
  }

  /* Now copy the top and bottom lines into each line of the respective
   * borders
   */
  src_ptr1 = src - extend_left;
  src_ptr2 = src + src_stride * (height - 1) - extend_left;
  dst_ptr1 = src + src_stride * -extend_top - extend_left;
  dst_ptr2 = src + src_stride * height - extend_left;

  for (i = 0; i < extend_top; ++i) {
    memcpy(dst_ptr1, src_ptr1, linesize);
    dst_ptr1 += src_stride;
  }

  for (i = 0; i < extend_bottom; ++i) {
    memcpy(dst_ptr2, src_ptr2, linesize);
    dst_ptr2 += src_stride;
  }
}

    internal static void vp8_yv12_extend_frame_borders_c(YV12_BUFFER_CONFIG* ybf)
    {
  int uv_border = ybf->border / 2;

  Debug.Assert(ybf->border % 2 == 0);
  Debug.Assert(ybf->y_height - ybf->y_crop_height < 16);
  Debug.Assert(ybf->y_width - ybf->y_crop_width < 16);
  Debug.Assert(ybf->y_height - ybf->y_crop_height >= 0);
  Debug.Assert(ybf->y_width - ybf->y_crop_width >= 0);

  extend_plane(ybf->y_buffer, ybf->y_stride, ybf->y_crop_width,
               ybf->y_crop_height, ybf->border, ybf->border,
               ybf->border + ybf->y_height - ybf->y_crop_height,
               ybf->border + ybf->y_width - ybf->y_crop_width);

  extend_plane(ybf->u_buffer, ybf->uv_stride, ybf->uv_crop_width,
               ybf->uv_crop_height, uv_border, uv_border,
               uv_border + ybf->uv_height - ybf->uv_crop_height,
               uv_border + ybf->uv_width - ybf->uv_crop_width);

  extend_plane(ybf->v_buffer, ybf->uv_stride, ybf->uv_crop_width,
               ybf->uv_crop_height, uv_border, uv_border,
               uv_border + ybf->uv_height - ybf->uv_crop_height,
               uv_border + ybf->uv_width - ybf->uv_crop_width);
}

    private static void extend_frame(YV12_BUFFER_CONFIG* ybf, int ext_size)
    {
  int c_w = ybf->uv_crop_width;
  int c_h = ybf->uv_crop_height;
  int ss_x = ((ybf->uv_width < ybf->y_width) ? 1 : 0);
  int ss_y = ((ybf->uv_height < ybf->y_height) ? 1 : 0);
  int c_et = ext_size >> ss_y;
  int c_el = ext_size >> ss_x;
  int c_eb = c_et + ybf->uv_height - ybf->uv_crop_height;
  int c_er = c_el + ybf->uv_width - ybf->uv_crop_width;

  Debug.Assert(ybf->y_height - ybf->y_crop_height < 16);
  Debug.Assert(ybf->y_width - ybf->y_crop_width < 16);
  Debug.Assert(ybf->y_height - ybf->y_crop_height >= 0);
  Debug.Assert(ybf->y_width - ybf->y_crop_width >= 0);

  extend_plane(ybf->y_buffer, ybf->y_stride, ybf->y_crop_width,
               ybf->y_crop_height, ext_size, ext_size,
               ext_size + ybf->y_height - ybf->y_crop_height,
               ext_size + ybf->y_width - ybf->y_crop_width);

  extend_plane(ybf->u_buffer, ybf->uv_stride, c_w, c_h, c_et, c_el, c_eb, c_er);

  extend_plane(ybf->v_buffer, ybf->uv_stride, c_w, c_h, c_et, c_el, c_eb, c_er);
}

    internal static void vpx_extend_frame_borders_c(YV12_BUFFER_CONFIG* ybf)
    {
  extend_frame(ybf, ybf->border);
}

    internal static void vpx_extend_frame_inner_borders_c(YV12_BUFFER_CONFIG* ybf)
    {
  int inner_bw = (ybf->border > VP9INNERBORDERINPIXELS)
                           ? VP9INNERBORDERINPIXELS
                           : ybf->border;
  extend_frame(ybf, inner_bw);
}

    // Copies the source image into the destination image and updates the
    // destination's UMV borders.
    // Note: The frames are assumed to be identical in size.

    internal static void vp8_yv12_copy_frame_c(YV12_BUFFER_CONFIG* src_ybc, YV12_BUFFER_CONFIG* dst_ybc)
    {
  int row;
  uint8_t* src = src_ybc->y_buffer;
  uint8_t* dst = dst_ybc->y_buffer;

  for (row = 0; row < src_ybc->y_height; ++row) {
    memcpy(dst, src, src_ybc->y_width);
    src += src_ybc->y_stride;
    dst += dst_ybc->y_stride;
  }

  src = src_ybc->u_buffer;
  dst = dst_ybc->u_buffer;

  for (row = 0; row < src_ybc->uv_height; ++row) {
    memcpy(dst, src, src_ybc->uv_width);
    src += src_ybc->uv_stride;
    dst += dst_ybc->uv_stride;
  }

  src = src_ybc->v_buffer;
  dst = dst_ybc->v_buffer;

  for (row = 0; row < src_ybc->uv_height; ++row) {
    memcpy(dst, src, src_ybc->uv_width);
    src += src_ybc->uv_stride;
    dst += dst_ybc->uv_stride;
  }

  vp8_yv12_extend_frame_borders_c(dst_ybc);
}

    internal static void vpx_yv12_copy_frame_c(YV12_BUFFER_CONFIG* src_ybc, YV12_BUFFER_CONFIG* dst_ybc)
    {
  int row;
  uint8_t* src = src_ybc->y_buffer;
  uint8_t* dst = dst_ybc->y_buffer;

  for (row = 0; row < src_ybc->y_height; ++row) {
    memcpy(dst, src, src_ybc->y_width);
    src += src_ybc->y_stride;
    dst += dst_ybc->y_stride;
  }

  src = src_ybc->u_buffer;
  dst = dst_ybc->u_buffer;

  for (row = 0; row < src_ybc->uv_height; ++row) {
    memcpy(dst, src, src_ybc->uv_width);
    src += src_ybc->uv_stride;
    dst += dst_ybc->uv_stride;
  }

  src = src_ybc->v_buffer;
  dst = dst_ybc->v_buffer;

  for (row = 0; row < src_ybc->uv_height; ++row) {
    memcpy(dst, src, src_ybc->uv_width);
    src += src_ybc->uv_stride;
    dst += dst_ybc->uv_stride;
  }

  vpx_extend_frame_borders_c(dst_ybc);
}

    internal static void vpx_yv12_copy_y_c(YV12_BUFFER_CONFIG* src_ybc, YV12_BUFFER_CONFIG* dst_ybc)
    {
  int row;
  uint8_t* src = src_ybc->y_buffer;
  uint8_t* dst = dst_ybc->y_buffer;

  for (row = 0; row < src_ybc->y_height; ++row) {
    memcpy(dst, src, src_ybc->y_width);
    src += src_ybc->y_stride;
    dst += dst_ybc->y_stride;
  }
}
}
