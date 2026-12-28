//-----------------------------------------------------------------------------
// Filename: lookahead.cs
//
// Description: Port of:
//  - vp8/encoder/lookahead.h
//  - vp8/encoder/lookahead.c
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
 *  Copyright (c) 2011 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP8;

internal static unsafe partial class lookahead
{
    // ---- lookahead.h ----


    /**\brief Initializes the lookahead stage
     *
     * The lookahead stage is a queue of frame buffers on which some analysis
     * may be done when buffers are enqueued.
     *
     *
     */

    /**\brief Destroys the lookahead stage
     *
     */

    /**\brief Enqueue a source buffer
     *
     * This function will copy the source image into a new framebuffer with
     * the expected stride/border.
     *
     * If active_map is non-NULL and there is only one frame in the queue, then copy
     * only active macroblocks.
     *
     * \param[in] ctx         Pointer to the lookahead context
     * \param[in] src         Pointer to the image to enqueue
     * \param[in] ts_start    Timestamp for the start of this frame
     * \param[in] ts_end      Timestamp for the end of this frame
     * \param[in] flags       Flags set on this frame
     * \param[in] active_map  Map that specifies which macroblock is active
     */

    /**\brief Get the next source buffer to encode
     *
     *
     * \param[in] ctx       Pointer to the lookahead context
     * \param[in] drain     Flag indicating the buffer should be drained
     *                      (return a buffer regardless of the current queue depth)
     *
     * \retval NULL, if drain set and queue is empty
     * \retval NULL, if drain not set and queue not of the configured depth
     *
     */

    internal const int PEEK_FORWARD = 1;
    internal const int PEEK_BACKWARD = (-1);
    /**\brief Get a future source buffer to encode
     *
     * \param[in] ctx       Pointer to the lookahead context
     * \param[in] index     Index of the frame to be returned, 0 == next frame
     *
     * \retval NULL, if no buffer exists at the specified index
     *
     */

    /**\brief Get the number of frames currently in the lookahead queue
     *
     * \param[in] ctx       Pointer to the lookahead context
     */

    // ---- lookahead.c ----


    /* Return the buffer at the given absolute index and increment the index */
    private static lookahead_entry* pop(lookahead_ctx* ctx, uint* idx)
    {
  uint index = *idx;
  lookahead_entry* buf = ctx->buf + index;

  Debug.Assert(index < ctx->max_sz);
  if (++index >= ctx->max_sz) index -= ctx->max_sz;
  *idx = index;
  return buf;
}

    internal static void vp8_lookahead_destroy(lookahead_ctx* ctx)
    {
  if (ctx != null) {
    if ((ctx->buf) != null) {
      uint i;

      for (i = 0; i < ctx->max_sz; ++i) {
        vp8_yv12_de_alloc_frame_buffer(&ctx->buf[i].img);
      }
      free(ctx->buf);
    }
    free(ctx);
  }
}

    internal static lookahead_ctx* vp8_lookahead_init(uint width, uint height, uint depth)
    {
  lookahead_ctx* ctx = null;
  uint i;

  /* Clamp the lookahead queue depth */
  if (depth < 1) {
    depth = 1;
  } else if (depth > 1) {
    depth = 1;
  }

  /* Keep last frame in lookahead buffer by increasing depth by 1.*/
  depth += 1;

  /* Align the buffer dimensions */
  width = (width + 15) & ~15u;
  height = (height + 15) & ~15u;

  /* Allocate the lookahead structures */
  ctx = (lookahead_ctx*)(calloc(1, sizeof(lookahead_ctx)));
  if (ctx != null) {
    ctx->max_sz = depth;
    ctx->buf = (lookahead_entry*)(calloc(depth, (nuint)(sizeof(lookahead_entry))));
    if ((ctx->buf) == null) goto bail;
    for (i = 0; i < depth; ++i) {
      if ((vp8_yv12_alloc_frame_buffer(&ctx->buf[i].img, (int)width, (int)height,
                                      VP8BORDERINPIXELS)) != 0) {
        goto bail;
      }
    }
  }
  return ctx;
bail:
  vp8_lookahead_destroy(ctx);
  return null;
}

    internal static int vp8_lookahead_push(lookahead_ctx* ctx, YV12_BUFFER_CONFIG* src, int64_t ts_start, int64_t ts_end, uint flags, byte* active_map)
    {
  lookahead_entry* buf;
  int row; int col; int active_end;
  int mb_rows = (src->y_height + 15) >> 4;
  int mb_cols = (src->y_width + 15) >> 4;

  if (ctx->sz + 2 > ctx->max_sz) return 1;
  ctx->sz++;
  buf = pop(ctx, &ctx->write_idx);

  /* Only do this partial copy if the following conditions are all met:
   * 1. Lookahead queue has has size of 1.
   * 2. Active map is provided.
   * 3. This is not a key frame, golden nor altref frame.
   */
  if (ctx->max_sz == 1 && (active_map != null) && (flags == 0)) {
    for (row = 0; row < mb_rows; ++row) {
      col = 0;

      while (1 != 0) {
        /* Find the first active macroblock in this row. */
        for (; col < mb_cols; ++col) {
          if (active_map[col] != 0) break;
        }

        /* No more active macroblock in this row. */
        if (col == mb_cols) break;

        /* Find the end of active region in this row. */
        active_end = col;

        for (; active_end < mb_cols; ++active_end) {
          if (active_map[active_end] == 0) break;
        }

        /* Only copy this active region. */
        vp8_copy_and_extend_frame_with_rect(src, &buf->img, row << 4, col << 4,
                                            16, (active_end - col) << 4);

        /* Start again from the end of this active region. */
        col = active_end;
      }

      active_map += mb_cols;
    }
  } else {
    vp8_copy_and_extend_frame(src, &buf->img);
  }
  buf->ts_start = ts_start;
  buf->ts_end = ts_end;
  buf->flags = flags;
  return 0;
}

    internal static lookahead_entry* vp8_lookahead_pop(lookahead_ctx* ctx, int drain)
    {
  lookahead_entry* buf = null;

  Debug.Assert(ctx != null);
  if (((ctx->sz) != 0) && ((drain != 0) || ctx->sz == ctx->max_sz - 1)) {
    buf = pop(ctx, &ctx->read_idx);
    ctx->sz--;
  }
  return buf;
}

    internal static lookahead_entry* vp8_lookahead_peek(lookahead_ctx* ctx, uint index, int direction)
    {
  lookahead_entry* buf = null;

  if (direction == PEEK_FORWARD) {
    Debug.Assert(index < ctx->max_sz - 1);
    if (index < ctx->sz) {
      index += ctx->read_idx;
      if (index >= ctx->max_sz) index -= ctx->max_sz;
      buf = ctx->buf + index;
    }
  } else if (direction == PEEK_BACKWARD) {
    Debug.Assert(index == 1);

    if (ctx->read_idx == 0) {
      index = ctx->max_sz - 1;
    } else {
      index = ctx->read_idx - index;
    }
    buf = ctx->buf + index;
  }

  return buf;
}

    internal static uint vp8_lookahead_depth(lookahead_ctx* ctx)
    { return ctx->sz; }
}

internal unsafe struct lookahead_entry
{
    public YV12_BUFFER_CONFIG img;
    public int64_t ts_start;
    public int64_t ts_end;
    public uint flags;
}

internal unsafe struct lookahead_ctx
{
    public uint max_sz;
    public uint sz;
    public uint read_idx;
    public uint write_idx;
    public lookahead_entry* buf;
}
