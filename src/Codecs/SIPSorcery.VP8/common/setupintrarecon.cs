//-----------------------------------------------------------------------------
// Filename: setupintrarecon.cs
//
// Description: Port of:
//  - vp8/common/setupintrarecon.h
//  - vp8/common/setupintrarecon.c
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

internal static unsafe partial class setupintrarecon
{
    // ---- setupintrarecon.h ----

    internal static void setup_intra_recon_left(byte* y_buffer, byte* u_buffer, byte* v_buffer, int y_stride, int uv_stride)
    {
  int i;

  for (i = 0; i < 16; ++i) y_buffer[y_stride * i] = (byte)129;

  for (i = 0; i < 8; ++i) u_buffer[uv_stride * i] = (byte)129;

  for (i = 0; i < 8; ++i) v_buffer[uv_stride * i] = (byte)129;
}

    // ---- setupintrarecon.c ----

    internal static void vp8_setup_intra_recon(YV12_BUFFER_CONFIG* ybf)
    {
  int i;

  /* set up frame new frame for intra coded blocks */
  memset(ybf->y_buffer - 1 - ybf->y_stride, 127, ybf->y_width + 5);
  for (i = 0; i < ybf->y_height; ++i) {
    ybf->y_buffer[ybf->y_stride * i - 1] = (byte)129;
  }

  memset(ybf->u_buffer - 1 - ybf->uv_stride, 127, ybf->uv_width + 5);
  for (i = 0; i < ybf->uv_height; ++i) {
    ybf->u_buffer[ybf->uv_stride * i - 1] = (byte)129;
  }

  memset(ybf->v_buffer - 1 - ybf->uv_stride, 127, ybf->uv_width + 5);
  for (i = 0; i < ybf->uv_height; ++i) {
    ybf->v_buffer[ybf->uv_stride * i - 1] = (byte)129;
  }
}

    internal static void vp8_setup_intra_recon_top_line(YV12_BUFFER_CONFIG* ybf)
    {
  memset(ybf->y_buffer - 1 - ybf->y_stride, 127, ybf->y_width + 5);
  memset(ybf->u_buffer - 1 - ybf->uv_stride, 127, ybf->uv_width + 5);
  memset(ybf->v_buffer - 1 - ybf->uv_stride, 127, ybf->uv_width + 5);
}
}
