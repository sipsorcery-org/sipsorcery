//-----------------------------------------------------------------------------
// Filename: vp9_lookahead.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_lookahead.h
//  - vp9/encoder/vp9_lookahead.c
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
 *  Copyright (c) 2011 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_lookahead
{
    // ---- vp9_lookahead.h ----

    internal const int MAX_LAG_BUFFERS = 25;


    // The max of past frames we want to keep in the queue.
    internal const int MAX_PRE_FRAMES = 1;


    /**\brief Initializes the lookahead stage
     *
     * The lookahead stage is a queue of frame buffers on which some analysis
     * may be done when buffers are enqueued.
     */

    /**\brief Destroys the lookahead stage
     */

    /**\brief Check if lookahead is full
     *
     * \param[in] ctx         Pointer to the lookahead context
     *
     * Return 1 if lookahead is full, otherwise return 0.
     */

    /**\brief Return the next_show_idx
     *
     * \param[in] ctx         Pointer to the lookahead context
     *
     * Return the show_idx that will be assigned to the next
     * frame pushed by vp9_lookahead_push()
     */

    /**\brief Enqueue a source buffer
     *
     * This function will copy the source image into a new framebuffer with
     * the expected stride/border.
     *
     * \param[in] ctx         Pointer to the lookahead context
     * \param[in] src         Pointer to the image to enqueue
     * \param[in] ts_start    Timestamp for the start of this frame
     * \param[in] ts_end      Timestamp for the end of this frame
     * \param[in] flags       Flags set on this frame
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
     */

    /**\brief Get a future source buffer to encode
     *
     * \param[in] ctx       Pointer to the lookahead context
     * \param[in] index     Index of the frame to be returned, 0 == next frame
     *
     * \retval NULL, if no buffer exists at the specified index
     */

    /**\brief Get the number of frames currently in the lookahead queue
     *
     * \param[in] ctx       Pointer to the lookahead context
     */

    // ---- vp9_lookahead.c ----

    /* Return the buffer at the given absolute index and increment the index */
    private static lookahead_entry* pop(lookahead_ctx* ctx, int* idx)
    {
  int index = *idx;
  lookahead_entry* buf = ctx->buf + index;

  Debug.Assert(index < ctx->max_sz);
  if (++index >= ctx->max_sz) index -= ctx->max_sz;
  *idx = index;
  return buf;
}

    internal static void vp9_lookahead_destroy(lookahead_ctx* ctx)
    {
  if (ctx != null) {
    if ((ctx->buf) != null) {
      int i;

      for (i = 0; i < ctx->max_sz; i++) vpx_free_frame_buffer(&ctx->buf[i].img);
      free(ctx->buf);
    }
    free(ctx);
  }
}

    internal static lookahead_ctx* vp9_lookahead_init(uint width, uint height, uint subsampling_x, uint subsampling_y, uint depth)
    {
  lookahead_ctx* ctx = null;

  // Clamp the lookahead queue depth
  depth = (uint)(clamp((int)depth, 1, MAX_LAG_BUFFERS));

  // Allocate memory to keep previous source frames available.
  depth += MAX_PRE_FRAMES;

  // Allocate the lookahead structures
  ctx = (lookahead_ctx*)(calloc(1, sizeof(lookahead_ctx)));
  if (ctx != null) {
    int legacy_byte_alignment = 0;
    uint i;
    ctx->max_sz = (int)depth;
    ctx->buf = (lookahead_entry*)(calloc(depth, (nuint)(sizeof(lookahead_entry))));
    ctx->next_show_idx = 0;
    if ((ctx->buf) == null) goto bail;
    for (i = 0; i < depth; i++)
      if ((vpx_alloc_frame_buffer(
              &ctx->buf[i].img, (int)width, (int)height, (int)subsampling_x, (int)subsampling_y,
              VP9_ENC_BORDER_IN_PIXELS, legacy_byte_alignment)) != 0)
        goto bail;
  }
  return ctx;
bail:
  vp9_lookahead_destroy(ctx);
  return null;
}

    internal static int vp9_lookahead_full(lookahead_ctx* ctx)
    {
  return ((ctx->sz + 1 + MAX_PRE_FRAMES > ctx->max_sz) ? 1 : 0);
}

    internal static int vp9_lookahead_next_show_idx(lookahead_ctx* ctx)
    {
  return ctx->next_show_idx;
}

    internal static int vp9_lookahead_push(lookahead_ctx* ctx, YV12_BUFFER_CONFIG* src, int64_t ts_start, int64_t ts_end, int use_highbitdepth, vpx_enc_frame_flags_t flags)
    {
  lookahead_entry* buf;
  int width = src->y_crop_width;
  int height = src->y_crop_height;
  int uv_width = src->uv_crop_width;
  int uv_height = src->uv_crop_height;
  int subsampling_x = src->subsampling_x;
  int subsampling_y = src->subsampling_y;
  int larger_dimensions; int new_dimensions;
  _ = use_highbitdepth;
  Debug.Assert(use_highbitdepth == 0);

  if ((vp9_lookahead_full(ctx)) != 0) return 1;
  ctx->sz++;
  buf = pop(ctx, &ctx->write_idx);

  new_dimensions = ((width != buf->img.y_crop_width ||
                   height != buf->img.y_crop_height ||
                   uv_width != buf->img.uv_crop_width ||
                   uv_height != buf->img.uv_crop_height) ? 1 : 0);
  larger_dimensions =
      ((width > buf->img.y_crop_width || height > buf->img.y_crop_height ||
      uv_width > buf->img.uv_crop_width || uv_height > buf->img.uv_crop_height) ? 1 : 0);
  Debug.Assert((larger_dimensions == 0) || (new_dimensions != 0));

  if (larger_dimensions != 0) {
    YV12_BUFFER_CONFIG new_img;
    memset(&new_img, 0, sizeof(YV12_BUFFER_CONFIG));
    if ((vpx_alloc_frame_buffer(&new_img, width, height, subsampling_x,
                               subsampling_y,
                               VP9_ENC_BORDER_IN_PIXELS, 0)) != 0)
      return 1;
    vpx_free_frame_buffer(&buf->img);
    buf->img = new_img;
  } else if (new_dimensions != 0) {
    int aligned_width = ALIGN_POWER_OF_TWO(width, 3);
    buf->img.y_width = src->y_width;
    buf->img.y_height = src->y_height;
    buf->img.uv_width = src->uv_width;
    buf->img.uv_height = src->uv_height;
    buf->img.y_crop_width = src->y_crop_width;
    buf->img.y_crop_height = src->y_crop_height;
    buf->img.uv_crop_width = src->uv_crop_width;
    buf->img.uv_crop_height = src->uv_crop_height;
    buf->img.subsampling_x = src->subsampling_x;
    buf->img.subsampling_y = src->subsampling_y;
    // Here the new width (src->y_crop_width) is <= the previous width
    // (since otherwise it would enter the "larger_dimensions" code), so
    // it is safe here to update the stride.
    // The stride setting is taken from vpx_alloc_frame_buffer().
    buf->img.y_stride =
        ALIGN_POWER_OF_TWO((aligned_width + 2 * buf->img.border), 5);
    buf->img.uv_stride = buf->img.y_stride >> subsampling_x;
  }
  vp9_copy_and_extend_frame(src, &buf->img);

  buf->ts_start = ts_start;
  buf->ts_end = ts_end;
  buf->flags = flags;
  buf->show_idx = ctx->next_show_idx;
  ++ctx->next_show_idx;
  return 0;
}

    internal static lookahead_entry* vp9_lookahead_pop(lookahead_ctx* ctx, int drain)
    {
  lookahead_entry* buf = null;

  if ((ctx != null) && ((ctx->sz) != 0) && ((drain != 0) || ctx->sz == ctx->max_sz - MAX_PRE_FRAMES)) {
    buf = pop(ctx, &ctx->read_idx);
    ctx->sz--;
  }
  return buf;
}

    internal static lookahead_entry* vp9_lookahead_peek(lookahead_ctx* ctx, int index)
    {
  lookahead_entry* buf = null;

  if (index >= 0) {
    // Forward peek
    if (index < ctx->sz) {
      index += ctx->read_idx;
      if (index >= ctx->max_sz) index -= ctx->max_sz;
      buf = ctx->buf + index;
    }
  } else if (index < 0) {
    // Backward peek
    if (-index <= MAX_PRE_FRAMES) {
      index += ctx->read_idx;
      if (index < 0) index += ctx->max_sz;
      buf = ctx->buf + index;
    }
  }

  return buf;
}

    internal static uint vp9_lookahead_depth(lookahead_ctx* ctx)
    { return (uint)(ctx->sz); }
}

internal unsafe struct lookahead_entry
{
    public YV12_BUFFER_CONFIG img;
    public int64_t ts_start;
    public int64_t ts_end;
    public int show_idx;
    public vpx_enc_frame_flags_t flags;
}

internal unsafe struct lookahead_ctx
{
    public int max_sz;
    public int sz;
    public int read_idx;
    public int write_idx;
    public int next_show_idx;
    public lookahead_entry* buf;
}
