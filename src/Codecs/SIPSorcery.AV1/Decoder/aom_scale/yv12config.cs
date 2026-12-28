//-----------------------------------------------------------------------------
// Filename: yv12config.cs
//
// Description: Port of:
//  - aom_scale/yv12config.h
//  - aom_scale/generic/yv12config.c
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

internal static unsafe partial class yv12config
{
    // ---- yv12config.h ----

    /*!\cond */

    internal const int AOMINNERBORDERINPIXELS = 160;
    internal const int AOM_INTERP_EXTEND = 4;
    internal const int AOM_BORDER_IN_PIXELS = 288;
    internal const int AOM_ENC_NO_SCALE_BORDER = 160;
    internal const int AOM_ENC_ALLINTRA_BORDER = 64;
    internal const int AOM_DEC_BORDER_IN_PIXELS = 64;

    /*!\endcond */
    /*!
     * \brief YV12 frame buffer data structure
     */

    /*!\cond */

    internal const int YV12_FLAG_HIGHBITDEPTH = 8;

    // Allocate a frame buffer
    //
    // If ybf currently contains an image, all associated memory will be freed and
    // then reallocated. In contrast, aom_realloc_frame_buffer() will reuse any
    // existing allocations where possible. So, if ybf is likely to already be
    // set up, please consider aom_realloc_frame_buffer() instead.
    //
    // See aom_realloc_frame_buffer() for the meanings of the arguments, and
    // available return values.

    // Updates the yv12 buffer config with the frame buffer. |byte_alignment| must
    // be a power of 2, from 32 to 1024. 0 sets legacy alignment. If cb is not
    // NULL, then libaom is using the frame buffer callbacks to handle memory.
    // If cb is not NULL, libaom will call cb with minimum size in bytes needed
    // to decode the current frame. If cb is NULL, libaom will allocate memory
    // internally to decode the current frame.
    //
    // If alloc_pyramid is true, then an image pyramid will be allocated
    // for use in global motion estimation. This is only needed if this frame
    // buffer will be used to store a source frame or a reference frame in
    // the encoder. Any other framebuffers (eg, intermediates for filtering,
    // or any buffer in the decoder) can set alloc_pyramid = false.
    //
    // Returns 0 on success. Returns < 0  on failure.

    /*!\endcond */
    /*!\brief Removes metadata from YUV_BUFFER_CONFIG struct.
     *
     * Frees metadata in frame buffer.
     * Frame buffer metadata pointer will be set to NULL.
     *
     * \param[in]    ybf       Frame buffer struct pointer
     */

    /*!\brief Copy metadata to YUV_BUFFER_CONFIG struct.
     *
     * Copies metadata to frame buffer.
     * Frame buffer will clear any previous metadata and will reallocate the
     * metadata array to the new metadata size. Then, it will copy the new metadata
     * array into it.
     * If arr metadata pointer points to the same address as current metadata in the
     * frame buffer, function will do nothing and return 0.
     * Returns 0 on success or -1 on failure.
     *
     * \param[in]    ybf       Frame buffer struct pointer
     * \param[in]    arr       Metadata array struct pointer
     */

    /*!\brief Calculate the stride required for the image.
     *
     * Calculates the stride value for an image from aligned width and border.
     * Returns the y stride value.
     *
     * \param[in]    aligned_width       Aligned width of the image
     * \param[in]    border              Border in pixels
     */
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int aom_calc_y_stride(int aligned_width, int border)
    {
  return ((aligned_width + 2 * border) + 31) & ~31;
}

    // ---- yv12config.c ----

    /****************************************************************************
     *  Exports
     ****************************************************************************/

    /****************************************************************************
     *
     ****************************************************************************/

    // TODO(jkoleszar): Maybe replace this with struct aom_image
    internal static int aom_free_frame_buffer(YV12_BUFFER_CONFIG* ybf)
    {
  if (ybf != null) {
    if (ybf->buffer_alloc_sz > 0) {
      aom_free(ybf->buffer_alloc);
    }
    aom_remove_metadata_from_frame_buffer(ybf);
    /* buffer_alloc isn't accessed by most functions.  Rather y_buffer,
      u_buffer and v_buffer point to buffer_alloc and are used.  Clear out
      all of this so that a freed pointer isn't inadvertently used */
    memset(ybf, 0, sizeof(YV12_BUFFER_CONFIG));
    return 0;
  }

  return AOM_CODEC_MEM_ERROR;
}

    private static int realloc_frame_buffer_aligned(YV12_BUFFER_CONFIG* ybf, int width, int height, int ss_x, int ss_y, int use_highbitdepth, int border, int byte_alignment, aom_codec_frame_buffer_t* fb, aom_get_frame_buffer_cb_fn_t cb, void* cb_priv, int y_stride, uint64_t yplane_size, uint64_t uvplane_size, int aligned_width, int aligned_height, int uv_width, int uv_height, int uv_stride, int uv_border_w, int uv_border_h, bool alloc_pyramid, int alloc_y_plane_only)
    {
  if (ybf != null) {
    int aom_byte_align = (byte_alignment == 0) ? 1 : byte_alignment;
    uint64_t frame_size = (ulong)(1 + use_highbitdepth) * (yplane_size + 2 * uvplane_size);

    uint8_t* buf = null;

    // We should only need an 8-bit version of the source frame if we are
    // encoding in non-realtime mode
    _ = alloc_pyramid;
    Debug.Assert(!alloc_pyramid);

    if (cb != null) {
      int align_addr_extra_size = 31;
      uint64_t external_frame_size = frame_size + (ulong)align_addr_extra_size;

      Debug.Assert(fb != null);

      if (external_frame_size != (size_t)external_frame_size)
        return AOM_CODEC_MEM_ERROR;

      // Allocation to hold larger frame, or first allocation.
      if (cb(cb_priv, (size_t)external_frame_size, fb) < 0)
        return AOM_CODEC_MEM_ERROR;

      if (fb->data == null || fb->size < external_frame_size)
        return AOM_CODEC_MEM_ERROR;

      ybf->buffer_alloc = (uint8_t *)(void *)(((uintptr_t)(fb->data) + (( 32) - 1)) & ~(uintptr_t)(( 32) - 1));

    } else if (frame_size > ybf->buffer_alloc_sz) {
      // Allocation to hold larger frame, or first allocation.
      aom_free(ybf->buffer_alloc);
      ybf->buffer_alloc = null;
      ybf->buffer_alloc_sz = 0;

      if (frame_size != (size_t)frame_size) return AOM_CODEC_MEM_ERROR;

      ybf->buffer_alloc = (uint8_t *)aom_memalign(32, (size_t)frame_size);
      if ((ybf->buffer_alloc) == null) return AOM_CODEC_MEM_ERROR;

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
    if (use_highbitdepth != 0) {
      // Store uint16 addresses when using 16bit framebuffers
      buf = CONVERT_TO_BYTEPTR(ybf->buffer_alloc);
      ybf->flags = YV12_FLAG_HIGHBITDEPTH;
    } else {
      ybf->flags = 0;
    }

    ybf->y_buffer = (uint8_t *)(void *)(((uintptr_t)(
        buf + (border * y_stride) + border) + (nuint)(( aom_byte_align) - 1)) & ~(uintptr_t)(( aom_byte_align) - 1));
    if (alloc_y_plane_only == 0) {
      ybf->u_buffer = (uint8_t *)(void *)(((uintptr_t)(
          buf + yplane_size + (uv_border_h * uv_stride) + uv_border_w) + (nuint)((
          aom_byte_align) - 1)) & ~(uintptr_t)((
          aom_byte_align) - 1));
      ybf->v_buffer =
          (uint8_t *)(void *)(((uintptr_t)(buf + yplane_size + uvplane_size +
                                        (uv_border_h * uv_stride) + uv_border_w) + (nuint)((
                                    aom_byte_align) - 1)) & ~(uintptr_t)((
                                    aom_byte_align) - 1));
    } else {
      ybf->u_buffer = null;
      ybf->v_buffer = null;
    }

    ybf->use_external_reference_buffers = 0;

    ybf->corrupted = 0; /* assume not corrupted by errors */
    return 0;
  }
  return AOM_CODEC_MEM_ERROR;
}

    private static int calc_stride_and_planesize(int ss_x, int ss_y, int aligned_width, int aligned_height, int border, int byte_alignment, int alloc_y_plane_only, int* y_stride, int* uv_stride, uint64_t* yplane_size, uint64_t* uvplane_size, int uv_height)
    {
  /* Only support allocating buffers that have a border that's a multiple
   * of 32. The border restriction is required to get 16-byte alignment of
   * the start of the chroma rows without introducing an arbitrary gap
   * between planes, which would break the semantics of things like
   * aom_img_set_rect(). */
  if ((border & 0x1f) != 0) return AOM_CODEC_MEM_ERROR;
  *y_stride = aom_calc_y_stride(aligned_width, border);
  *yplane_size =
      (ulong)(aligned_height + 2 * border) * (uint64_t)(*y_stride) + (ulong)byte_alignment;

  if (alloc_y_plane_only == 0) {
    *uv_stride = *y_stride >> ss_x;
    *uvplane_size =
        (ulong)(uv_height + 2 * (border >> ss_y)) * (uint64_t)(*uv_stride) +
        (ulong)byte_alignment;
  } else {
    *uv_stride = 0;
    *uvplane_size = 0;
  }
  return 0;
}

    internal static int aom_realloc_frame_buffer(YV12_BUFFER_CONFIG* ybf, int width, int height, int ss_x, int ss_y, int use_highbitdepth, int border, int byte_alignment, aom_codec_frame_buffer_t* fb, aom_get_frame_buffer_cb_fn_t cb, void* cb_priv, bool alloc_pyramid, int alloc_y_plane_only)
    {
  if (ybf != null) {
    int y_stride = 0;
    int uv_stride = 0;
    uint64_t yplane_size = 0;
    uint64_t uvplane_size = 0;
    int aligned_width = (width + 7) & ~7;
    int aligned_height = (height + 7) & ~7;
    int uv_width = aligned_width >> ss_x;
    int uv_height = aligned_height >> ss_y;
    int uv_border_w = border >> ss_x;
    int uv_border_h = border >> ss_y;

    int error = calc_stride_and_planesize(
        ss_x, ss_y, aligned_width, aligned_height, border, byte_alignment,
        alloc_y_plane_only, &y_stride, &uv_stride, &yplane_size, &uvplane_size,
        uv_height);
    if (error != 0) return error;
    return realloc_frame_buffer_aligned(
        ybf, width, height, ss_x, ss_y, use_highbitdepth, border,
        byte_alignment, fb, cb, cb_priv, y_stride, yplane_size, uvplane_size,
        aligned_width, aligned_height, uv_width, uv_height, uv_stride,
        uv_border_w, uv_border_h, alloc_pyramid, alloc_y_plane_only);
  }
  return AOM_CODEC_MEM_ERROR;
}

    internal static int aom_alloc_frame_buffer(YV12_BUFFER_CONFIG* ybf, int width, int height, int ss_x, int ss_y, int use_highbitdepth, int border, int byte_alignment, bool alloc_pyramid, int alloc_y_plane_only)
    {
  if (ybf != null) {
    aom_free_frame_buffer(ybf);
    return aom_realloc_frame_buffer(
        ybf, width, height, ss_x, ss_y, use_highbitdepth, border,
        byte_alignment, null, null, null, alloc_pyramid, alloc_y_plane_only);
  }
  return AOM_CODEC_MEM_ERROR;
}

    internal static void aom_remove_metadata_from_frame_buffer(YV12_BUFFER_CONFIG* ybf)
    {
  if ((ybf != null) && ((ybf->metadata) != null)) {
    aom_img_metadata_array_free(ybf->metadata);
    ybf->metadata = null;
  }
}

    internal static int aom_copy_metadata_to_frame_buffer(YV12_BUFFER_CONFIG* ybf, aom_metadata_array_t* arr)
    {
  if ((ybf == null) || (arr == null) || ((arr->metadata_array) == null)) return -1;
  if (ybf->metadata == arr) return 0;
  aom_remove_metadata_from_frame_buffer(ybf);
  ybf->metadata = aom_img_metadata_array_alloc(arr->sz);
  if ((ybf->metadata) == null) return -1;
  for (size_t i = 0; i < ybf->metadata->sz; i++) {
    ybf->metadata->metadata_array[i] = aom_img_metadata_alloc(
        arr->metadata_array[i]->type, arr->metadata_array[i]->payload,
        arr->metadata_array[i]->sz, arr->metadata_array[i]->insert_flag);
    if (ybf->metadata->metadata_array[i] == null) {
      aom_img_metadata_array_free(ybf->metadata);
      ybf->metadata = null;
      return -1;
    }
  }
  ybf->metadata->sz = arr->sz;
  return 0;
}
}

internal unsafe struct YV12_BUFFER_CONFIG
{
    public int y_width;
    public int uv_width;
    public int y_height;
    public int uv_height;
    public int y_crop_width;
    public int uv_crop_width;
    public int y_crop_height;
    public int uv_crop_height;
    public int y_stride;
    public int uv_stride;
    public uint8_t* y_buffer;
    public uint8_t* u_buffer;
    public uint8_t* v_buffer;

    // The arrays C has in unions with the fields above: [0] is luma, [1] and [2] chroma. A
    // YV12_BUFFER_CONFIG is always in native memory or on the stack, so the pointers hold.
    public int* widths { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_width); }
    public int* heights { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_height); }
    public int* crop_widths { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_crop_width); }
    public int* crop_heights { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_crop_height); }
    public int* strides { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (int*)Unsafe.AsPointer(ref y_stride); }
    public uint8_t** buffers { [MethodImpl(MethodImplOptions.AggressiveInlining)] get { fixed (uint8_t** p = &y_buffer) { return p; } } }

    public int use_external_reference_buffers;
    public P3<uint8_t> store_buf_adr;
    public uint8_t* buffer_alloc;
    public size_t buffer_alloc_sz;
    public int border;
    public size_t frame_size;
    public int subsampling_x;
    public int subsampling_y;
    public uint bit_depth;
    public aom_color_primaries_t color_primaries;
    public aom_transfer_characteristics_t transfer_characteristics;
    public aom_matrix_coefficients_t matrix_coefficients;
    public uint8_t monochrome;
    public aom_chroma_sample_position_t chroma_sample_position;
    public aom_color_range_t color_range;
    public int render_width;
    public int render_height;
    public int corrupted;
    public int flags;
    public aom_metadata_array_t* metadata;
}
