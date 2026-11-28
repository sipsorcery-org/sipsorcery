//-----------------------------------------------------------------------------
// Filename: vp9_iface_common.cs
//
// Description: Port of:
//  - vp9/vp9_iface_common.h
//  - vp9/vp9_iface_common.c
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

internal static unsafe partial class vp9_iface_common
{
    // ---- vp9_iface_common.h ----

    internal static VP9_REFFRAME ref_frame_to_vp9_reframe(vpx_ref_frame_type_t frame)
    {
  switch (frame) {
    case VP8_LAST_FRAME: return VP9_LAST_FLAG;
    case VP8_GOLD_FRAME: return VP9_GOLD_FLAG;
    case VP8_ALTR_FRAME: return VP9_ALT_FLAG;
  }
  Debug.Assert(false, "Invalid Reference Frame");
  return VP9_LAST_FLAG;
}

    // ---- vp9_iface_common.c ----

    internal static void yuvconfig2image(vpx_image_t* img, YV12_BUFFER_CONFIG* yv12, void* user_priv)
    {
  /** vpx_img_wrap() doesn't allow specifying independent strides for
   * the Y, U, and V planes, nor other alignment adjustments that
   * might be representable by a YV12_BUFFER_CONFIG, so we just
   * initialize all the fields.*/
  int bps;
  if ((yv12->subsampling_y) == 0) {
    if ((yv12->subsampling_x) == 0) {
      img->fmt = VPX_IMG_FMT_I444;
      bps = 24;
    } else {
      img->fmt = VPX_IMG_FMT_I422;
      bps = 16;
    }
  } else {
    if ((yv12->subsampling_x) == 0) {
      img->fmt = VPX_IMG_FMT_I440;
      bps = 16;
    } else {
      img->fmt = VPX_IMG_FMT_I420;
      bps = 12;
    }
  }
  img->cs = yv12->color_space;
  img->range = yv12->color_range;
  img->bit_depth = 8;
  img->w = (uint)(yv12->y_stride);
  img->h = (uint)(ALIGN_POWER_OF_TWO(yv12->y_height + 2 * VP9_ENC_BORDER_IN_PIXELS, 3));
  img->d_w = (uint)(yv12->y_crop_width);
  img->d_h = (uint)(yv12->y_crop_height);
  img->r_w = (uint)(yv12->render_width);
  img->r_h = (uint)(yv12->render_height);
  img->x_chroma_shift = (uint)(yv12->subsampling_x);
  img->y_chroma_shift = (uint)(yv12->subsampling_y);
  img->planes[VPX_PLANE_Y] = yv12->y_buffer;
  img->planes[VPX_PLANE_U] = yv12->u_buffer;
  img->planes[VPX_PLANE_V] = yv12->v_buffer;
  img->planes[VPX_PLANE_ALPHA] = null;
  img->stride[VPX_PLANE_Y] = yv12->y_stride;
  img->stride[VPX_PLANE_U] = yv12->uv_stride;
  img->stride[VPX_PLANE_V] = yv12->uv_stride;
  img->stride[VPX_PLANE_ALPHA] = yv12->y_stride;
  img->bps = bps;
  img->user_priv = user_priv;
  img->img_data = yv12->buffer_alloc;
  img->img_data_owner = 0;
  img->self_allocd = 0;
}

    internal static vpx_codec_err_t image2yuvconfig(vpx_image_t* img, YV12_BUFFER_CONFIG* yv12)
    {
  yv12->y_buffer = img->planes[VPX_PLANE_Y];
  yv12->u_buffer = img->planes[VPX_PLANE_U];
  yv12->v_buffer = img->planes[VPX_PLANE_V];

  yv12->y_crop_width = (int)(img->d_w);
  yv12->y_crop_height = (int)(img->d_h);
  yv12->render_width = (int)(img->r_w);
  yv12->render_height = (int)(img->r_h);
  yv12->y_width = (int)(img->d_w);
  yv12->y_height = (int)(img->d_h);

  yv12->uv_width = img->x_chroma_shift == 1 || img->fmt == VPX_IMG_FMT_NV12
                       ? (1 + yv12->y_width) / 2
                       : yv12->y_width;
  yv12->uv_height =
      img->y_chroma_shift == 1 ? (1 + yv12->y_height) / 2 : yv12->y_height;
  yv12->uv_crop_width = yv12->uv_width;
  yv12->uv_crop_height = yv12->uv_height;

  yv12->y_stride = img->stride[VPX_PLANE_Y];
  yv12->uv_stride = img->stride[VPX_PLANE_U];
  yv12->color_space = img->cs;
  yv12->color_range = img->range;

  yv12->border = (int)((img->stride[VPX_PLANE_Y] - img->w) / 2);
  yv12->subsampling_x = (int)(img->x_chroma_shift);
  yv12->subsampling_y = (int)(img->y_chroma_shift);
  // When reading the data, UV are in one plane for NV12 format, thus
  // x_chroma_shift is 0. After converting, UV are in separate planes, and
  // subsampling_x should be set to 1.
  if (img->fmt == VPX_IMG_FMT_NV12) yv12->subsampling_x = 1;
  return VPX_CODEC_OK;
}
}
