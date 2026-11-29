//-----------------------------------------------------------------------------
// Filename: yv12config.cs
//
// Description: Port of:
//  - vpx_scale/yv12config.h
//  - vpx_scale/generic/yv12config.c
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
 *  Copyright (c) 2010 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class yv12config
{
    // ---- yv12config.h ----

    internal const int VP8BORDERINPIXELS = 32;
    internal const int VP9INNERBORDERINPIXELS = 96;
    internal const int VP9_INTERP_EXTEND = 4;
    internal const int VP9_ENC_BORDER_IN_PIXELS = 160;
    internal const int VP9_DEC_BORDER_IN_PIXELS = 32;


    internal const int YV12_FLAG_HIGHBITDEPTH = 8;

    // Updates the yv12 buffer config with the frame buffer. |byte_alignment| must
    // be a power of 2, from 32 to 1024. 0 sets legacy alignment. If cb is not
    // NULL, then libvpx is using the frame buffer callbacks to handle memory.
    // If cb is not NULL, libvpx will call cb with minimum size in bytes needed
    // to decode the current frame. If cb is NULL, libvpx will allocate memory
    // internally to decode the current frame. Returns 0 on success. Returns < 0
    // on failure.

    // ---- yv12config.c ----

    /****************************************************************************
     *  Exports
     ****************************************************************************/

    /****************************************************************************
     *
     ****************************************************************************/

    internal static int vp8_yv12_de_alloc_frame_buffer(YV12_BUFFER_CONFIG* ybf)
    {
  if (ybf != null) {
    // If libvpx is using frame buffer callbacks then buffer_alloc_sz must
    // not be set.
    if (ybf->buffer_alloc_sz > 0) {
      vpx_free(ybf->buffer_alloc);
    }

    /* buffer_alloc isn't accessed by most functions.  Rather y_buffer,
      u_buffer and v_buffer point to buffer_alloc and are used.  Clear out
      all of this so that a freed pointer isn't inadvertently used */
    memset(ybf, 0, sizeof(YV12_BUFFER_CONFIG));
  } else {
    return -1;
  }

  return 0;
}

    internal static int vp8_yv12_realloc_frame_buffer(YV12_BUFFER_CONFIG* ybf, int width, int height, int border)
    {
  if (ybf != null) {
    int aligned_width = (width + 15) & ~15;
    int aligned_height = (height + 15) & ~15;
    int y_stride = ((aligned_width + 2 * border) + 31) & ~31;
    int yplane_size = (aligned_height + 2 * border) * y_stride;
    int uv_width = aligned_width >> 1;
    int uv_height = aligned_height >> 1;
    /** There is currently a bunch of code which assumes
     *  uv_stride == y_stride/2, so enforce this here. */
    int uv_stride = y_stride >> 1;
    int uvplane_size = (uv_height + border) * uv_stride;
    size_t frame_size = (nuint)(yplane_size + 2 * uvplane_size);

    if ((ybf->buffer_alloc) == null) {
      ybf->buffer_alloc = (uint8_t *)vpx_memalign(32, frame_size);
      if ((ybf->buffer_alloc) == null) {
        ybf->buffer_alloc_sz = 0;
        return -1;
      }
      ybf->buffer_alloc_sz = frame_size;
    }

    if (ybf->buffer_alloc_sz < frame_size) return -1;

    /* Only support allocating buffers that have a border that's a multiple
     * of 32. The border restriction is required to get 16-byte alignment of
     * the start of the chroma rows without introducing an arbitrary gap
     * between planes, which would break the semantics of things like
     * vpx_img_set_rect(). */
    if ((border & 0x1f) != 0) return -3;

    ybf->y_crop_width = width;
    ybf->y_crop_height = height;
    ybf->y_width = aligned_width;
    ybf->y_height = aligned_height;
    ybf->y_stride = y_stride;

    ybf->uv_crop_width = (width + 1) / 2;
    ybf->uv_crop_height = (height + 1) / 2;
    ybf->uv_width = uv_width;
    ybf->uv_height = uv_height;
    ybf->uv_stride = uv_stride;

    ybf->alpha_width = 0;
    ybf->alpha_height = 0;
    ybf->alpha_stride = 0;

    ybf->border = border;
    ybf->frame_size = frame_size;

    ybf->y_buffer = ybf->buffer_alloc + (border * y_stride) + border;
    ybf->u_buffer =
        ybf->buffer_alloc + yplane_size + (border / 2 * uv_stride) + border / 2;
    ybf->v_buffer = ybf->buffer_alloc + yplane_size + uvplane_size +
                    (border / 2 * uv_stride) + border / 2;
    ybf->alpha_buffer = null;

    ybf->corrupted = 0; /* assume not currupted by errors */
    return 0;
  }
  return -2;
}

    internal static int vp8_yv12_alloc_frame_buffer(YV12_BUFFER_CONFIG* ybf, int width, int height, int border)
    {
  if (ybf != null) {
    vp8_yv12_de_alloc_frame_buffer(ybf);
    return vp8_yv12_realloc_frame_buffer(ybf, width, height, border);
  }
  return -2;
}

    // TODO(jkoleszar): Maybe replace this with struct vpx_image

    internal static int vpx_free_frame_buffer(YV12_BUFFER_CONFIG* ybf)
    {
  if (ybf != null) {
    if (ybf->buffer_alloc_sz > 0) {
      vpx_free(ybf->buffer_alloc);
    }

    /* buffer_alloc isn't accessed by most functions.  Rather y_buffer,
      u_buffer and v_buffer point to buffer_alloc and are used.  Clear out
      all of this so that a freed pointer isn't inadvertently used */
    memset(ybf, 0, sizeof(YV12_BUFFER_CONFIG));
  } else {
    return -1;
  }

  return 0;
}

    internal static int vpx_realloc_frame_buffer(YV12_BUFFER_CONFIG* ybf, int width, int height, int ss_x, int ss_y, int border, int byte_alignment, vpx_codec_frame_buffer_t* fb, vpx_get_frame_buffer_cb_fn_t cb, void* cb_priv)
    {

  /* Only support allocating buffers that have a border that's a multiple
   * of 32. The border restriction is required to get 16-byte alignment of
   * the start of the chroma rows without introducing an arbitrary gap
   * between planes, which would break the semantics of things like
   * vpx_img_set_rect(). */
  if ((border & 0x1f) != 0) return -3;

  if (ybf != null) {
    int vp9_byte_align = (byte_alignment == 0) ? 1 : byte_alignment;
    int aligned_width = (width + 7) & ~7;
    int aligned_height = (height + 7) & ~7;
    int y_stride = ((aligned_width + 2 * border) + 31) & ~31;
    uint64_t yplane_size = (ulong)(aligned_height + 2 * border) * (uint64_t)y_stride + (ulong)byte_alignment;
    int uv_width = aligned_width >> ss_x;
    int uv_height = aligned_height >> ss_y;
    int uv_stride = y_stride >> ss_x;
    int uv_border_w = border >> ss_x;
    int uv_border_h = border >> ss_y;
    uint64_t uvplane_size = (ulong)(uv_height + 2 * uv_border_h) * (uint64_t)uv_stride + (ulong)byte_alignment;

    uint64_t frame_size = yplane_size + 2 * uvplane_size;

    uint8_t* buf = null;

    // The decoder may allocate REF_FRAMES frame buffers in the frame buffer
    // pool. Bound the total amount of allocated memory as if these REF_FRAMES
    // frame buffers were allocated in a single allocation.
    if (frame_size > VPX_MAX_ALLOCABLE_MEMORY / REF_FRAMES) return -1;

    if (cb != null) {
      int align_addr_extra_size = 31;
      uint64_t external_frame_size = frame_size + (ulong)align_addr_extra_size;

      Debug.Assert(fb != null);

      if (external_frame_size != (size_t)external_frame_size) return -1;

      // Allocation to hold larger frame, or first allocation.
      if (cb(cb_priv, (size_t)external_frame_size, fb) < 0) return -1;

      if (fb->data == null || fb->size < external_frame_size) return -1;

      ybf->buffer_alloc = (uint8_t *)(void *)(((size_t)(fb->data) + (( 32)-1)) & unchecked((size_t)(-(nint)(32))));

    } else if (frame_size > ybf->buffer_alloc_sz) {
      // Allocation to hold larger frame, or first allocation.
      vpx_free(ybf->buffer_alloc);
      ybf->buffer_alloc = null;
      ybf->buffer_alloc_sz = 0;

      ybf->buffer_alloc = (uint8_t *)vpx_memalign(32, (size_t)frame_size);
      if ((ybf->buffer_alloc) == null) return -1;

      ybf->buffer_alloc_sz = (size_t)frame_size;

      // This memset is needed for fixing valgrind error from C loop filter
      // due to access uninitialized memory in frame border. It could be
      // removed if border is totally removed.
      memset(ybf->buffer_alloc, 0, ybf->buffer_alloc_sz);
    }

    ybf->y_crop_width = width;
    ybf->y_crop_height = height;
    ybf->y_width = aligned_width;
    ybf->y_height = aligned_height;
    ybf->y_stride = y_stride;

    ybf->uv_crop_width = (width + ss_x) >> ss_x;
    ybf->uv_crop_height = (height + ss_y) >> ss_y;
    ybf->uv_width = uv_width;
    ybf->uv_height = uv_height;
    ybf->uv_stride = uv_stride;

    ybf->border = border;
    ybf->frame_size = (size_t)frame_size;
    ybf->subsampling_x = ss_x;
    ybf->subsampling_y = ss_y;

    buf = ybf->buffer_alloc;

    ybf->y_buffer = (uint8_t *)(void *)(((size_t)(
        buf + (border * y_stride) + border) + (nuint)(( vp9_byte_align)-1)) & unchecked((size_t)(-(nint)(vp9_byte_align))));
    ybf->u_buffer = (uint8_t *)(void *)(((size_t)(
        buf + yplane_size + (uv_border_h * uv_stride) + uv_border_w) + (nuint)((
        vp9_byte_align)-1)) & unchecked((size_t)(-(nint)(vp9_byte_align))));
    ybf->v_buffer =
        (uint8_t *)(void *)(((size_t)(buf + yplane_size + uvplane_size +
                                       (uv_border_h * uv_stride) + uv_border_w) + (nuint)((
                                   vp9_byte_align)-1)) & unchecked((size_t)(-(nint)(vp9_byte_align))));

    ybf->corrupted = 0; /* assume not corrupted by errors */
    return 0;
  }
  return -2;
}

    internal static int vpx_alloc_frame_buffer(YV12_BUFFER_CONFIG* ybf, int width, int height, int ss_x, int ss_y, int border, int byte_alignment)
    {
  if (ybf != null) {
    vpx_free_frame_buffer(ybf);
    return vpx_realloc_frame_buffer(ybf, width, height, ss_x, ss_y,
                                    border, byte_alignment, null, null, null);
  }
  return -2;
}
}

internal unsafe struct YV12_BUFFER_CONFIG
{
    public int y_width;
    public int y_height;
    public int y_crop_width;
    public int y_crop_height;
    public int y_stride;
    public int uv_width;
    public int uv_height;
    public int uv_crop_width;
    public int uv_crop_height;
    public int uv_stride;
    public int alpha_width;
    public int alpha_height;
    public int alpha_stride;
    public uint8_t* y_buffer;
    public uint8_t* u_buffer;
    public uint8_t* v_buffer;
    public uint8_t* alpha_buffer;
    public uint8_t* buffer_alloc;
    public size_t buffer_alloc_sz;
    public int border;
    public size_t frame_size;
    public int subsampling_x;
    public int subsampling_y;
    public uint bit_depth;
    public vpx_color_space_t color_space;
    public vpx_color_range_t color_range;
    public int render_width;
    public int render_height;
    public int corrupted;
    public int flags;
}
