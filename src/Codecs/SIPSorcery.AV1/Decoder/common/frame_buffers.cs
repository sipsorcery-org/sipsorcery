//-----------------------------------------------------------------------------
// Filename: frame_buffers.cs
//
// Description: Port of:
//  - av1/common/frame_buffers.h
//  - av1/common/frame_buffers.c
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

internal static unsafe partial class frame_buffers
{
    // ---- frame_buffers.h ----



    // Initializes |list|. Returns 0 on success.

    // Free any data allocated to the frame buffers.

    // Zeros all unused internal frame buffers. In particular, this zeros the
    // frame borders. Call this function after a sequence header change to
    // re-initialize the frame borders for the different width, height, or bit
    // depth.

    // Callback used by libaom to request an external frame buffer. |cb_priv|
    // Callback private data, which points to an InternalFrameBufferList.
    // |min_size| is the minimum size in bytes needed to decode the next frame.
    // |fb| pointer to the frame buffer.

    // Callback used by libaom when there are no references to the frame buffer.
    // |cb_priv| is not used. |fb| pointer to the frame buffer.

    // ---- frame_buffers.c ----

    internal static int av1_alloc_internal_frame_buffers(InternalFrameBufferList* list)
    {
  Debug.Assert(list != null);
  av1_free_internal_frame_buffers(list);

  list->num_internal_frame_buffers =
      AOM_MAXIMUM_REF_BUFFERS + AOM_MAXIMUM_WORK_BUFFERS;
  list->int_fb = (InternalFrameBuffer *)aom_calloc(
      list->num_internal_frame_buffers, sizeof(InternalFrameBuffer));
  if (list->int_fb == null) {
    list->num_internal_frame_buffers = 0;
    return 1;
  }
  return 0;
}

    internal static void av1_free_internal_frame_buffers(InternalFrameBufferList* list)
    {
  int i;

  Debug.Assert(list != null);

  for (i = 0; i < list->num_internal_frame_buffers; ++i) {
    aom_free(list->int_fb[i].data);
    list->int_fb[i].data = null;
  }
  aom_free(list->int_fb);
  list->int_fb = null;
  list->num_internal_frame_buffers = 0;
}

    internal static void av1_zero_unused_internal_frame_buffers(InternalFrameBufferList* list)
    {
  int i;

  Debug.Assert(list != null);

  for (i = 0; i < list->num_internal_frame_buffers; ++i) {
    if (((list->int_fb[i].data) != null) && ((list->int_fb[i].in_use) == 0))
      memset(list->int_fb[i].data, 0, list->int_fb[i].size);
  }
}

    internal static int av1_get_frame_buffer(void* cb_priv, size_t min_size, aom_codec_frame_buffer_t* fb)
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
    aom_free(int_fb_list->int_fb[i].data);
    // The data must be zeroed to fix a valgrind error from the C loop filter
    // due to access uninitialized memory in frame border. It could be
    // skipped if border were totally removed.
    int_fb_list->int_fb[i].data = (uint8_t *)aom_calloc(1, min_size);
    if ((int_fb_list->int_fb[i].data) == null) {
      int_fb_list->int_fb[i].size = 0;
      return -1;
    }
    int_fb_list->int_fb[i].size = min_size;
  }

  fb->data = int_fb_list->int_fb[i].data;
  fb->size = int_fb_list->int_fb[i].size;
  int_fb_list->int_fb[i].in_use = 1;

  // Set the frame buffer's private data to point at the internal frame buffer.
  fb->priv = &int_fb_list->int_fb[i];
  return 0;
}

    internal static int av1_release_frame_buffer(void* cb_priv, aom_codec_frame_buffer_t* fb)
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
