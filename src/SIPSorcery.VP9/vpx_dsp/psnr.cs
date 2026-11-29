//-----------------------------------------------------------------------------
// Filename: psnr.cs
//
// Description: Port of:
//  - vpx_dsp/psnr.h
//  - vpx_dsp/psnr.c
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
 *  Copyright (c) 2016 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class psnr
{
    // ---- psnr.h ----

    internal const double MAX_PSNR = 100.0;

    // TODO(dkovalev) change vpx_sse_to_psnr signature: double -> int64_t

    /*!\brief Converts SSE to PSNR
     *
     * Converts sum of squared errros (SSE) to peak signal-to-noise ratio (PSNR).
     *
     * \param[in]    samples       Number of samples
     * \param[in]    peak          Max sample value
     * \param[in]    sse           Sum of squared errors
     */

    // ---- psnr.c ----
    private const double vpx_calc_psnr_peak = 255.0;

    internal static double vpx_sse_to_psnr(double samples, double vpx_calc_psnr_peak, double sse)
    {
  if (sse > 0.0) {
    double psnr = 10.0 * log10(samples * vpx_calc_psnr_peak * vpx_calc_psnr_peak / sse);
    return psnr > MAX_PSNR ? MAX_PSNR : psnr;
  } else {
    return MAX_PSNR;
  }
}

    /* TODO(yaowu): The block_variance calls the unoptimized versions of variance()
     * and highbd_8_variance(). It should not.
     */
    private static int64_t encoder_sse(uint8_t* a, int a_stride, uint8_t* b, int b_stride, int w, int h)
    {
  int i; int j;
  int64_t sse = 0;

  for (i = 0; i < h; i++) {
    for (j = 0; j < w; j++) {
      int diff = a[j] - b[j];
      sse += diff * diff;
    }

    a += a_stride;
    b += b_stride;
  }

  return sse;
}

    private static int64_t get_sse(uint8_t* a, int a_stride, uint8_t* b, int b_stride, int width, int height)
    {
  int dw = width % 16;
  int dh = height % 16;
  int64_t total_sse = 0;
  int x; int y;

  if (dw > 0) {
    total_sse += encoder_sse(&a[width - dw], a_stride, &b[width - dw], b_stride,
                             dw, height);
  }

  if (dh > 0) {
    total_sse +=
        encoder_sse(&a[(height - dh) * a_stride], a_stride,
                    &b[(height - dh) * b_stride], b_stride, width - dw, dh);
  }

  for (y = 0; y < height / 16; ++y) {
    uint8_t* pa = a;
    uint8_t* pb = b;
    for (x = 0; x < width / 16; ++x) {
      total_sse += vpx_sse_c(pa, a_stride, pb, b_stride, 16, 16);

      pa += 16;
      pb += 16;
    }

    a += 16 * a_stride;
    b += 16 * b_stride;
  }

  return total_sse;
}

    internal static int64_t vpx_get_y_sse(YV12_BUFFER_CONFIG* a, YV12_BUFFER_CONFIG* b)
    {
  Debug.Assert(a->y_crop_width == b->y_crop_width);
  Debug.Assert(a->y_crop_height == b->y_crop_height);

  return get_sse(a->y_buffer, a->y_stride, b->y_buffer, b->y_stride,
                 a->y_crop_width, a->y_crop_height);
}

    internal static void vpx_calc_psnr(YV12_BUFFER_CONFIG* a, YV12_BUFFER_CONFIG* b, PSNR_STATS* psnr)
    {
  /* static vpx_calc_psnr_peak hoisted to vpx_calc_psnr_peak */
  int* widths = stackalloc int[3] { a->y_crop_width, a->uv_crop_width, a->uv_crop_width };
  int* heights = stackalloc int[3] { a->y_crop_height, a->uv_crop_height, a->uv_crop_height };
  uint8_t** a_planes = stackalloc uint8_t*[3] { a->y_buffer, a->u_buffer, a->v_buffer };
  int* a_strides = stackalloc int[3] { a->y_stride, a->uv_stride, a->uv_stride };
  uint8_t** b_planes = stackalloc uint8_t*[3] { b->y_buffer, b->u_buffer, b->v_buffer };
  int* b_strides = stackalloc int[3] { b->y_stride, b->uv_stride, b->uv_stride };
  int i;
  uint64_t total_sse = 0;
  uint32_t total_samples = 0;

  for (i = 0; i < 3; ++i) {
    int w = widths[i];
    int h = heights[i];
    uint32_t samples = (uint)(w * h);
    uint64_t sse = (ulong)(get_sse(a_planes[i], a_strides[i], b_planes[i], b_strides[i], w, h));
    psnr->sse[1 + i] = sse;
    psnr->samples[1 + i] = samples;
    psnr->psnr[1 + i] = vpx_sse_to_psnr(samples, vpx_calc_psnr_peak, (double)sse);

    total_sse += sse;
    total_samples += samples;
  }

  psnr->sse[0] = total_sse;
  psnr->samples[0] = total_samples;
  psnr->psnr[0] =
      vpx_sse_to_psnr((double)total_samples, vpx_calc_psnr_peak, (double)total_sse);
}
}
