//-----------------------------------------------------------------------------
// Filename: vp9_frame_buffers.cs
//
// Description: Port of:
//  - vp9/common/vp9_frame_buffers.h
//  - vp9/common/vp9_frame_buffers.c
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
 *  Copyright (c) 2014 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_frame_buffers
{
    // ---- vp9_frame_buffers.h ----



    // Initializes |list|. Returns 0 on success.

    // Free any data allocated to the frame buffers.

    // Callback used by libvpx to request an external frame buffer. |cb_priv|
    // Callback private data, which points to an InternalFrameBufferList.
    // |min_size| is the minimum size in bytes needed to decode the next frame.
    // |fb| pointer to the frame buffer.

    // Callback used by libvpx when there are no references to the frame buffer.
    // |cb_priv| is not used. |fb| pointer to the frame buffer.

    // ---- vp9_frame_buffers.c ----

    internal static int vp9_alloc_internal_frame_buffers(InternalFrameBufferList* list)
    {
  int num_buffers = VP9_MAXIMUM_REF_BUFFERS + VPX_MAXIMUM_WORK_BUFFERS;
  Debug.Assert(list != null);
  vp9_free_internal_frame_buffers(list);

  list->int_fb =
      (InternalFrameBuffer *)vpx_calloc(num_buffers, sizeof(InternalFrameBuffer));
  if ((list->int_fb) != null) {
    list->num_internal_frame_buffers = num_buffers;
    return 0;
  }
  return -1;
}

    internal static void vp9_free_internal_frame_buffers(InternalFrameBufferList* list)
    {
  int i;

  Debug.Assert(list != null);

  for (i = 0; i < list->num_internal_frame_buffers; ++i) {
    vpx_free(list->int_fb[i].data);
    list->int_fb[i].data = null;
  }
  vpx_free(list->int_fb);
  list->int_fb = null;
  list->num_internal_frame_buffers = 0;
}

    internal static int vp9_get_frame_buffer(void* cb_priv, size_t min_size, vpx_codec_frame_buffer_t* fb)
    {
  int i;
  InternalFrameBufferList* int_fb_list = (InternalFrameBufferList *)cb_priv;
  if (int_fb_list == null) return -1;

  // Find a free frame buffer.
  for (i = 0; i < int_fb_list->num_internal_frame_buffers; ++i) {
    if ((int_fb_list->int_fb[i].in_use) == 0) break;
  }

  if (i == int_fb_list->num_internal_frame_buffers) return -1;

  if (int_fb_list->int_fb[i].size < min_size) {
    vpx_free(int_fb_list->int_fb[i].data);
    // The data must be zeroed to fix a valgrind error from the C loop filter
    // due to access uninitialized memory in frame border. It could be
    // skipped if border were totally removed.
    int_fb_list->int_fb[i].data = (uint8_t *)vpx_calloc(1, min_size);
    if ((int_fb_list->int_fb[i].data) == null) return -1;
    int_fb_list->int_fb[i].size = min_size;
  }

  fb->data = int_fb_list->int_fb[i].data;
  fb->size = int_fb_list->int_fb[i].size;
  int_fb_list->int_fb[i].in_use = 1;

  // Set the frame buffer's private data to point at the internal frame buffer.
  fb->priv = &int_fb_list->int_fb[i];
  return 0;
}

    internal static int vp9_release_frame_buffer(void* cb_priv, vpx_codec_frame_buffer_t* fb)
    {
  InternalFrameBuffer* int_fb = (InternalFrameBuffer *)fb->priv;
  _ = cb_priv;
  if (int_fb != null) int_fb->in_use = 0;
  return 0;
}
}

internal unsafe struct InternalFrameBuffer
{
    public uint8_t* data;
    public size_t size;
    public int in_use;
}

internal unsafe struct InternalFrameBufferList
{
    public int num_internal_frame_buffers;
    public InternalFrameBuffer* int_fb;
}
