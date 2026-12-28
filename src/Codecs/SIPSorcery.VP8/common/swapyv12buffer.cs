//-----------------------------------------------------------------------------
// Filename: swapyv12buffer.cs
//
// Description: Port of:
//  - vp8/common/swapyv12buffer.h
//  - vp8/common/swapyv12buffer.c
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

internal static unsafe partial class swapyv12buffer
{
    // ---- swapyv12buffer.h ----

    // ---- swapyv12buffer.c ----

    internal static void vp8_swap_yv12_buffer(YV12_BUFFER_CONFIG* new_frame, YV12_BUFFER_CONFIG* last_frame)
    {
  byte* temp;

  temp = last_frame->buffer_alloc;
  last_frame->buffer_alloc = new_frame->buffer_alloc;
  new_frame->buffer_alloc = temp;

  temp = last_frame->y_buffer;
  last_frame->y_buffer = new_frame->y_buffer;
  new_frame->y_buffer = temp;

  temp = last_frame->u_buffer;
  last_frame->u_buffer = new_frame->u_buffer;
  new_frame->u_buffer = temp;

  temp = last_frame->v_buffer;
  last_frame->v_buffer = new_frame->v_buffer;
  new_frame->v_buffer = temp;
}
}
