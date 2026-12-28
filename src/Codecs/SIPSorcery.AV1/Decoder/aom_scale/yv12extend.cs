//-----------------------------------------------------------------------------
// Filename: yv12extend.cs
//
// Description: Port of:
//  - aom_scale/generic/yv12extend.c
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

internal static unsafe partial class yv12extend
{
    // ---- yv12extend.c ----

    private static void extend_plane(uint8_t* src, int src_stride, int width, int height, int extend_top, int extend_left, int extend_bottom, int extend_right, int v_start, int v_end)
    {
  Debug.Assert(src != null);
  int i;
  int linesize = extend_left + extend_right + width;
  Debug.Assert(linesize <= src_stride);

  /* copy the left and right most columns out */
  uint8_t* src_ptr1 = src + v_start * src_stride;
  uint8_t* src_ptr2 = src + v_start * src_stride + width - 1;
  uint8_t* dst_ptr1 = src + v_start * src_stride - extend_left;
  uint8_t* dst_ptr2 = src_ptr2 + 1;

  for (i = v_start; i < v_end; ++i) {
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
  dst_ptr1 = src_ptr1 + src_stride * -extend_top;

  for (i = 0; i < extend_top; ++i) {
    memcpy(dst_ptr1, src_ptr1, linesize);
    dst_ptr1 += src_stride;
  }

  src_ptr2 = src_ptr1 + src_stride * (height - 1);
  dst_ptr2 = src_ptr2;

  for (i = 0; i < extend_bottom; ++i) {
    dst_ptr2 += src_stride;
    memcpy(dst_ptr2, src_ptr2, linesize);
  }
}

    internal static void aom_extend_frame_borders_plane_row_c(YV12_BUFFER_CONFIG* ybf, int plane, int v_start, int v_end)
    {
  int ext_size = ybf->border;
  int ss_x = ybf->subsampling_x;
  int ss_y = ybf->subsampling_y;

  Debug.Assert(ybf->y_height - ybf->y_crop_height < 16);
  Debug.Assert(ybf->y_width - ybf->y_crop_width < 16);
  Debug.Assert(ybf->y_height - ybf->y_crop_height >= 0);
  Debug.Assert(ybf->y_width - ybf->y_crop_width >= 0);

  int is_uv = ((plane > 0) ? 1 : 0);
  int top = ext_size >> ((is_uv != 0) ? ss_y : 0);
  int left = ext_size >> ((is_uv != 0) ? ss_x : 0);
  int bottom = top + ybf->heights[is_uv] - ybf->crop_heights[is_uv];
  int right = left + ybf->widths[is_uv] - ybf->crop_widths[is_uv];
  int extend_top_border = ((v_start == 0) ? 1 : 0);
  int extend_bottom_border = ((v_end == ybf->crop_heights[is_uv]) ? 1 : 0);

  extend_plane(ybf->buffers[plane], ybf->strides[is_uv],
               ybf->crop_widths[is_uv], ybf->crop_heights[is_uv],
               (extend_top_border != 0) ? top : 0, left,
               (extend_bottom_border != 0) ? bottom : 0, right, v_start, v_end);
}

    private static void extend_frame(YV12_BUFFER_CONFIG* ybf, int ext_size, int num_planes)
    {
  int ss_x = ybf->subsampling_x;
  int ss_y = ybf->subsampling_y;

  Debug.Assert(ybf->y_height - ybf->y_crop_height < 16);
  Debug.Assert(ybf->y_width - ybf->y_crop_width < 16);
  Debug.Assert(ybf->y_height - ybf->y_crop_height >= 0);
  Debug.Assert(ybf->y_width - ybf->y_crop_width >= 0);

  for (int plane = 0; plane < num_planes; ++plane) {
    int is_uv = ((plane > 0) ? 1 : 0);
    int top = ext_size >> ((is_uv != 0) ? ss_y : 0);
    int left = ext_size >> ((is_uv != 0) ? ss_x : 0);
    int bottom = top + ybf->heights[is_uv] - ybf->crop_heights[is_uv];
    int right = left + ybf->widths[is_uv] - ybf->crop_widths[is_uv];
    extend_plane(ybf->buffers[plane], ybf->strides[is_uv],
                 ybf->crop_widths[is_uv], ybf->crop_heights[is_uv], top, left,
                 bottom, right, 0, ybf->crop_heights[is_uv]);
  }
}

    internal static void aom_extend_frame_borders_c(YV12_BUFFER_CONFIG* ybf, int num_planes)
    {
  extend_frame(ybf, ybf->border, num_planes);
}

    // Copies the source image into the destination image and updates the
    // destination's UMV borders.
    // Note: The frames are assumed to be identical in size.
    internal static void aom_yv12_copy_frame_c(YV12_BUFFER_CONFIG* src_bc, YV12_BUFFER_CONFIG* dst_bc, int num_planes)
    {
  Debug.Assert(src_bc->y_width == dst_bc->y_width);
  Debug.Assert(src_bc->y_height == dst_bc->y_height);

  for (int plane = 0; plane < num_planes; ++plane) {
    uint8_t* plane_src = src_bc->buffers[plane];
    uint8_t* plane_dst = dst_bc->buffers[plane];
    int is_uv = ((plane > 0) ? 1 : 0);

    for (int row = 0; row < src_bc->heights[is_uv]; ++row) {
      memcpy(plane_dst, plane_src, src_bc->widths[is_uv]);
      plane_src += src_bc->strides[is_uv];
      plane_dst += dst_bc->strides[is_uv];
    }
  }
  aom_extend_frame_borders_c(dst_bc, num_planes);
}

    internal static void aom_yv12_copy_y_c(YV12_BUFFER_CONFIG* src_ybc, YV12_BUFFER_CONFIG* dst_ybc, int use_crop)
    {
  int row;
  int width = (use_crop != 0) ? src_ybc->y_crop_width : src_ybc->y_width;
  int height = (use_crop != 0) ? src_ybc->y_crop_height : src_ybc->y_height;
  uint8_t* src = src_ybc->y_buffer;
  uint8_t* dst = dst_ybc->y_buffer;

  for (row = 0; row < height; ++row) {
    memcpy(dst, src, width);
    src += src_ybc->y_stride;
    dst += dst_ybc->y_stride;
  }
}

    internal static void aom_yv12_copy_u_c(YV12_BUFFER_CONFIG* src_bc, YV12_BUFFER_CONFIG* dst_bc, int use_crop)
    {
  int row;
  int width = (use_crop != 0) ? src_bc->uv_crop_width : src_bc->uv_width;
  int height = (use_crop != 0) ? src_bc->uv_crop_height : src_bc->uv_height;
  uint8_t* src = src_bc->u_buffer;
  uint8_t* dst = dst_bc->u_buffer;
  for (row = 0; row < height; ++row) {
    memcpy(dst, src, width);
    src += src_bc->uv_stride;
    dst += dst_bc->uv_stride;
  }
}

    internal static void aom_yv12_copy_v_c(YV12_BUFFER_CONFIG* src_bc, YV12_BUFFER_CONFIG* dst_bc, int use_crop)
    {
  int row;
  int width = (use_crop != 0) ? src_bc->uv_crop_width : src_bc->uv_width;
  int height = (use_crop != 0) ? src_bc->uv_crop_height : src_bc->uv_height;
  uint8_t* src = src_bc->v_buffer;
  uint8_t* dst = dst_bc->v_buffer;
  for (row = 0; row < height; ++row) {
    memcpy(dst, src, width);
    src += src_bc->uv_stride;
    dst += dst_bc->uv_stride;
  }
}

    internal static void aom_yv12_partial_copy_y_c(YV12_BUFFER_CONFIG* src_ybc, int hstart1, int hend1, int vstart1, int vend1, YV12_BUFFER_CONFIG* dst_ybc, int hstart2, int vstart2)
    {
  int row;
  uint8_t* src = src_ybc->y_buffer;
  uint8_t* dst = dst_ybc->y_buffer;
  src = (src + vstart1 * src_ybc->y_stride + hstart1);
  dst = (dst + vstart2 * dst_ybc->y_stride + hstart2);

  for (row = vstart1; row < vend1; ++row) {
    memcpy(dst, src, (hend1 - hstart1));
    src += src_ybc->y_stride;
    dst += dst_ybc->y_stride;
  }
}

    internal static void aom_yv12_partial_coloc_copy_y_c(YV12_BUFFER_CONFIG* src_ybc, YV12_BUFFER_CONFIG* dst_ybc, int hstart, int hend, int vstart, int vend)
    {
  aom_yv12_partial_copy_y_c(src_ybc, hstart, hend, vstart, vend, dst_ybc,
                            hstart, vstart);
}

    internal static void aom_yv12_partial_copy_u_c(YV12_BUFFER_CONFIG* src_bc, int hstart1, int hend1, int vstart1, int vend1, YV12_BUFFER_CONFIG* dst_bc, int hstart2, int vstart2)
    {
  int row;
  uint8_t* src = src_bc->u_buffer;
  uint8_t* dst = dst_bc->u_buffer;
  src = (src + vstart1 * src_bc->uv_stride + hstart1);
  dst = (dst + vstart2 * dst_bc->uv_stride + hstart2);

  for (row = vstart1; row < vend1; ++row) {
    memcpy(dst, src, (hend1 - hstart1));
    src += src_bc->uv_stride;
    dst += dst_bc->uv_stride;
  }
}

    internal static void aom_yv12_partial_coloc_copy_u_c(YV12_BUFFER_CONFIG* src_bc, YV12_BUFFER_CONFIG* dst_bc, int hstart, int hend, int vstart, int vend)
    {
  aom_yv12_partial_copy_u_c(src_bc, hstart, hend, vstart, vend, dst_bc, hstart,
                            vstart);
}

    internal static void aom_yv12_partial_copy_v_c(YV12_BUFFER_CONFIG* src_bc, int hstart1, int hend1, int vstart1, int vend1, YV12_BUFFER_CONFIG* dst_bc, int hstart2, int vstart2)
    {
  int row;
  uint8_t* src = src_bc->v_buffer;
  uint8_t* dst = dst_bc->v_buffer;
  src = (src + vstart1 * src_bc->uv_stride + hstart1);
  dst = (dst + vstart2 * dst_bc->uv_stride + hstart2);

  for (row = vstart1; row < vend1; ++row) {
    memcpy(dst, src, (hend1 - hstart1));
    src += src_bc->uv_stride;
    dst += dst_bc->uv_stride;
  }
}

    internal static void aom_yv12_partial_coloc_copy_v_c(YV12_BUFFER_CONFIG* src_bc, YV12_BUFFER_CONFIG* dst_bc, int hstart, int hend, int vstart, int vend)
    {
  aom_yv12_partial_copy_v_c(src_bc, hstart, hend, vstart, vend, dst_bc, hstart,
                            vstart);
}

    internal static int aom_yv12_realloc_with_new_border_c(YV12_BUFFER_CONFIG* ybf, int new_border, int byte_alignment, bool alloc_pyramid, int num_planes)
    {
  if (ybf != null) {
    if (new_border == ybf->border) return 0;
    YV12_BUFFER_CONFIG new_buf;
    memset(&new_buf, 0, sizeof(YV12_BUFFER_CONFIG));
    int error = aom_alloc_frame_buffer(
        &new_buf, ybf->y_crop_width, ybf->y_crop_height, ybf->subsampling_x,
        ybf->subsampling_y, ybf->flags & YV12_FLAG_HIGHBITDEPTH, new_border,
        byte_alignment, alloc_pyramid, 0);
    if (error != 0) return error;
    // Copy image buffer
    aom_yv12_copy_frame_c(ybf, &new_buf, num_planes);

    // Now free the old buffer and replace with the new
    aom_free_frame_buffer(ybf);
    *ybf = new_buf;
    return 0;
  }
  return -2;
}
}
