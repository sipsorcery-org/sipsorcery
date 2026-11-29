//-----------------------------------------------------------------------------
// Filename: vp9_frame_scale.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_frame_scale.c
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
 *  Copyright (c) 2017 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_frame_scale
{
    // ---- vp9_frame_scale.c ----

    internal static void vp9_scale_and_extend_frame_c(YV12_BUFFER_CONFIG* src, YV12_BUFFER_CONFIG* dst, INTERP_FILTER filter_type, int phase_scaler)
    {
  int src_w = src->y_crop_width;
  int src_h = src->y_crop_height;
  uint8_t** srcs = stackalloc uint8_t*[3] { src->y_buffer, src->u_buffer, src->v_buffer };
  int* src_strides = stackalloc int[3] { src->y_stride, src->uv_stride, src->uv_stride };
  uint8_t** dsts = stackalloc uint8_t*[3] { dst->y_buffer, dst->u_buffer, dst->v_buffer };
  int* dst_strides = stackalloc int[3] { dst->y_stride, dst->uv_stride, dst->uv_stride };
  InterpKernel* kernel = vp9_filter_kernels[filter_type];
  int x; int y; int i;

  {
    int dst_w = dst->y_crop_width;
    int dst_h = dst->y_crop_height;

    // The issue b/311394513 reveals a corner case bug. vpx_scaled_2d() requires
    // both x_step_q4 and y_step_q4 are less than or equal to 64. Otherwise, it
    // needs to call vp9_scale_and_extend_frame_nonnormative() that supports
    // arbitrary scaling.
    int x_step_q4 = 16 * src_w / dst_w;
    int y_step_q4 = 16 * src_h / dst_h;
    if (x_step_q4 > 64 || y_step_q4 > 64) {
      // This function is only called while cm->bit_depth is VPX_BITS_8.
      vp9_scale_and_extend_frame_nonnormative(src, dst);
      return;
    }

    for (i = 0; i < MAX_MB_PLANE; ++i) {
      int factor = (i == 0 || i == 3 ? 1 : 2);
      int src_stride = src_strides[i];
      int dst_stride = dst_strides[i];
      for (y = 0; y < dst_h; y += 16) {
        int y_q4 = y * (16 / factor) * src_h / dst_h + phase_scaler;
        for (x = 0; x < dst_w; x += 16) {
          int x_q4 = x * (16 / factor) * src_w / dst_w + phase_scaler;
          uint8_t* src_ptr = srcs[i] +
                                   (y / factor) * src_h / dst_h * src_stride +
                                   (x / factor) * src_w / dst_w;
          uint8_t* dst_ptr = dsts[i] + (y / factor) * dst_stride + (x / factor);

          vpx_scaled_2d_c(src_ptr, src_stride, dst_ptr, dst_stride, kernel,
                        x_q4 & 0xf, 16 * src_w / dst_w, y_q4 & 0xf,
                        16 * src_h / dst_h, 16 / factor, 16 / factor);
        }
      }
    }
  }

  vpx_extend_frame_borders_c(dst);
}
}
