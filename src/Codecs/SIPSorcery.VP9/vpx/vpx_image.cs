//-----------------------------------------------------------------------------
// Filename: vpx_image.cs
//
// Description: Port of:
//  - vpx/vpx_image.h
//  - vpx/src/vpx_image.c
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

internal static unsafe partial class vpx_image_c
{
    // ---- vpx_image.h ----

    // Image data pointers (defined inside struct vpx_image in C).
    internal const int VPX_PLANE_PACKED = 0;   // To be used for all packed formats
    internal const int VPX_PLANE_Y = 0;        // Y (Luminance) plane
    internal const int VPX_PLANE_U = 1;        // U (Chroma) plane
    internal const int VPX_PLANE_V = 2;        // V (Chroma) plane
    internal const int VPX_PLANE_ALPHA = 3;    // A (Transparency) plane

    /*!\file
     * \brief Describes the vpx image descriptor and associated operations
     *
     */

    /*!\brief Current ABI version number
     *
     * \internal
     * If this file is altered in any way that changes the ABI, this value
     * must be bumped.  Examples include, but are not limited to, changing
     * types, removing or reassigning enums, adding/removing/rearranging
     * fields to structures
     */
    internal const int VPX_IMAGE_ABI_VERSION = (5);

    internal const int VPX_IMG_FMT_PLANAR = 0x100;
    internal const int VPX_IMG_FMT_UV_FLIP = 0x200;
    internal const int VPX_IMG_FMT_HAS_ALPHA = 0x400;
    internal const int VPX_IMG_FMT_HIGHBITDEPTH = 0x800;

    /*!\brief List of supported image formats */
    // enum vpx_img_fmt_t
    internal const int VPX_IMG_FMT_NONE = 0;
    internal const int VPX_IMG_FMT_YV12 = VPX_IMG_FMT_PLANAR|VPX_IMG_FMT_UV_FLIP|1;
    internal const int VPX_IMG_FMT_I420 = VPX_IMG_FMT_PLANAR|2;
    internal const int VPX_IMG_FMT_I422 = VPX_IMG_FMT_PLANAR|5;
    internal const int VPX_IMG_FMT_I444 = VPX_IMG_FMT_PLANAR|6;
    internal const int VPX_IMG_FMT_I440 = VPX_IMG_FMT_PLANAR|7;
    internal const int VPX_IMG_FMT_NV12 = VPX_IMG_FMT_PLANAR|9;
    internal const int VPX_IMG_FMT_I42016 = VPX_IMG_FMT_I420|VPX_IMG_FMT_HIGHBITDEPTH;
    internal const int VPX_IMG_FMT_I42216 = VPX_IMG_FMT_I422|VPX_IMG_FMT_HIGHBITDEPTH;
    internal const int VPX_IMG_FMT_I44416 = VPX_IMG_FMT_I444|VPX_IMG_FMT_HIGHBITDEPTH;
    internal const int VPX_IMG_FMT_I44016 = VPX_IMG_FMT_I440|VPX_IMG_FMT_HIGHBITDEPTH;
    /**< alias for enum vpx_img_fmt */

    /*!\brief List of supported color spaces */
    // enum vpx_color_space_t
    internal const int VPX_CS_UNKNOWN = 0;
    internal const int VPX_CS_BT_601 = 1;
    internal const int VPX_CS_BT_709 = 2;
    internal const int VPX_CS_SMPTE_170 = 3;
    internal const int VPX_CS_SMPTE_240 = 4;
    internal const int VPX_CS_BT_2020 = 5;
    internal const int VPX_CS_RESERVED = 6;
    internal const int VPX_CS_SRGB = 7;
    /**< alias for enum vpx_color_space */

    /*!\brief List of supported color range */
    // enum vpx_color_range_t
    internal const int VPX_CR_STUDIO_RANGE = 0;
    internal const int VPX_CR_FULL_RANGE = 1;
    /**< alias for enum vpx_color_range */

    /**\brief Image Descriptor */
    /**< alias for struct vpx_image */

    /**\brief Representation of a rectangle on a surface */
    /**< alias for struct vpx_image_rect */

    /*!\brief Open a descriptor, allocating storage for the underlying image
     *
     * Returns a descriptor for storing an image of the given format. The
     * storage for the descriptor is allocated on the heap.
     *
     * \param[in]    img       Pointer to storage for descriptor. If this parameter
     *                         is NULL, the storage for the descriptor will be
     *                         allocated on the heap.
     * \param[in]    fmt       Format for the image
     * \param[in]    d_w       Width of the image. Must not exceed 0x08000000
     *                         (2^27).
     * \param[in]    d_h       Height of the image. Must not exceed 0x08000000
     *                         (2^27).
     * \param[in]    align     Alignment, in bytes, of the image buffer and
     *                         each row in the image (stride). Must not exceed
     *                         65536.
     *
     * \return Returns a pointer to the initialized image descriptor. If the img
     *         parameter is non-null, the value of the img parameter will be
     *         returned.
     */

    /*!\brief Open a descriptor, using existing storage for the underlying image
     *
     * Returns a descriptor for storing an image of the given format. The
     * storage for descriptor has been allocated elsewhere, and a descriptor is
     * desired to "wrap" that storage.
     *
     * \param[in]    img           Pointer to storage for descriptor. If this
     *                             parameter is NULL, the storage for the descriptor
     *                             will be allocated on the heap.
     * \param[in]    fmt           Format for the image
     * \param[in]    d_w           Width of the image. Must not exceed 0x08000000
     *                             (2^27).
     * \param[in]    d_h           Height of the image. Must not exceed 0x08000000
     *                             (2^27).
     * \param[in]    stride_align  Alignment, in bytes, of each row in the image
     *                             (stride). Must not exceed 65536.
     * \param[in]    img_data      Storage to use for the image. The storage must
     *                             outlive the returned image descriptor; it can be
     *                             disposed of after calling vpx_img_free().
     *
     * \return Returns a pointer to the initialized image descriptor. If the img
     *         parameter is non-null, the value of the img parameter will be
     *         returned.
     */

    /*!\brief Set the rectangle identifying the displayed portion of the image
     *
     * Updates the displayed rectangle (aka viewport) on the image surface to
     * match the specified coordinates and size. Specifically, sets img->d_w,
     * img->d_h, and elements of the img->planes[] array.
     *
     * \param[in]    img       Image descriptor
     * \param[in]    x         leftmost column
     * \param[in]    y         topmost row
     * \param[in]    w         width
     * \param[in]    h         height
     *
     * \return 0 if the requested rectangle is valid, nonzero (-1) otherwise.
     */

    /*!\brief Flip the image vertically (top for bottom)
     *
     * Adjusts the image descriptor's pointers and strides to make the image
     * be referenced upside-down.
     *
     * \param[in]    img       Image descriptor
     */

    /*!\brief Close an image descriptor
     *
     * Frees all allocated storage associated with an image descriptor.
     *
     * \param[in]    img       Image descriptor
     */

    // ---- vpx_image.c ----

    private static vpx_image_t* img_alloc_helper(vpx_image_t* img, vpx_img_fmt_t fmt, uint d_w, uint d_h, uint buf_align, uint stride_align, byte* img_data)
    {
  uint h; uint w; uint xcs; uint ycs; uint bps;
  uint64_t s;
  int stride_in_bytes;
  uint align;

  if (img != null) memset(img, 0, sizeof(vpx_image_t));

  if (fmt == VPX_IMG_FMT_NONE) goto fail;

  /* Impose maximum values on input parameters so that this function can
   * perform arithmetic operations without worrying about overflows.
   */
  if (d_w > 0x08000000 || d_h > 0x08000000 || buf_align > 65536 ||
      stride_align > 65536) {
    goto fail;
  }

  /* Treat align==0 like align==1 */
  if (buf_align == 0) buf_align = 1;

  /* Validate alignment (must be power of 2) */
  if ((buf_align & (buf_align - 1)) != 0) goto fail;

  /* Treat align==0 like align==1 */
  if (stride_align == 0) stride_align = 1;

  /* Validate alignment (must be power of 2) */
  if ((stride_align & (stride_align - 1)) != 0) goto fail;

  /* Get sample size for this format */
  switch (fmt) {
    case VPX_IMG_FMT_I420:
    case VPX_IMG_FMT_YV12:
    case VPX_IMG_FMT_NV12: bps = 12; break;
    case VPX_IMG_FMT_I422:
    case VPX_IMG_FMT_I440: bps = 16; break;
    case VPX_IMG_FMT_I444: bps = 24; break;
    case VPX_IMG_FMT_I42016: bps = 24; break;
    case VPX_IMG_FMT_I42216:
    case VPX_IMG_FMT_I44016: bps = 32; break;
    case VPX_IMG_FMT_I44416: bps = 48; break;
    default: bps = 16; break;
  }

  /* Get chroma shift values for this format */
  // For VPX_IMG_FMT_NV12, xcs needs to be 0 such that UV data is all read at
  // once.
  switch (fmt) {
    case VPX_IMG_FMT_I420:
    case VPX_IMG_FMT_YV12:
    case VPX_IMG_FMT_I422:
    case VPX_IMG_FMT_I42016:
    case VPX_IMG_FMT_I42216: xcs = 1; break;
    default: xcs = 0; break;
  }

  switch (fmt) {
    case VPX_IMG_FMT_I420:
    case VPX_IMG_FMT_NV12:
    case VPX_IMG_FMT_I440:
    case VPX_IMG_FMT_YV12:
    case VPX_IMG_FMT_I42016:
    case VPX_IMG_FMT_I44016: ycs = 1; break;
    default: ycs = 0; break;
  }

  /* Calculate storage sizes. */
  if (img_data != null) {
    /* If the buffer was allocated externally, the width and height shouldn't
     * be adjusted. */
    w = d_w;
    h = d_h;
  } else {
    /* Calculate storage sizes given the chroma subsampling */
    align = (uint)((1 << (int)xcs) - 1);
    w = (d_w + align) & ~align;
    Debug.Assert(d_w <= w);
    align = (uint)((1 << (int)ycs) - 1);
    h = (d_h + align) & ~align;
    Debug.Assert(d_h <= h);
  }

  s = ((fmt & VPX_IMG_FMT_PLANAR) != 0) ? w : (uint64_t)bps * w / 8;
  s = ((fmt & VPX_IMG_FMT_HIGHBITDEPTH) != 0) ? s * 2 : s;
  s = (s + stride_align - 1) & ~((uint64_t)stride_align - 1);
  if (s > INT_MAX) goto fail;
  stride_in_bytes = (int)s;
  s = ((fmt & VPX_IMG_FMT_HIGHBITDEPTH) != 0) ? s / 2 : s;

  /* Allocate the new image */
  if (img == null) {
    img = (vpx_image_t *)calloc(1, sizeof(vpx_image_t));

    if (img == null) goto fail;

    img->self_allocd = 1;
  }

  img->img_data = img_data;

  if (img_data == null) {
    uint64_t alloc_size;
    alloc_size = ((fmt & VPX_IMG_FMT_PLANAR) != 0) ? (uint64_t)h * s * bps / 8
                                            : (uint64_t)h * s;

    if (alloc_size != (size_t)alloc_size) goto fail;

    img->img_data = (uint8_t *)vpx_memalign(buf_align, (size_t)alloc_size);
    img->img_data_owner = 1;
  }

  if ((img->img_data) == null) goto fail;

  img->fmt = fmt;
  img->bit_depth = (uint)(((fmt & VPX_IMG_FMT_HIGHBITDEPTH) != 0) ? 16 : 8);
  img->w = w;
  img->h = h;
  img->x_chroma_shift = xcs;
  img->y_chroma_shift = ycs;
  img->bps = (int)bps;

  /* Calculate strides */
  img->stride[VPX_PLANE_Y] = img->stride[VPX_PLANE_ALPHA] = stride_in_bytes;
  img->stride[VPX_PLANE_U] = img->stride[VPX_PLANE_V] = stride_in_bytes >> (int)xcs;

  /* Default viewport to entire image. (This vpx_img_set_rect call always
   * succeeds.) */
  int ret = vpx_img_set_rect(img, 0, 0, d_w, d_h);
  Debug.Assert(ret == 0);
  _ = ret;
  return img;

fail:
  vpx_img_free(img);
  return null;
}

    internal static vpx_image_t* vpx_img_alloc(vpx_image_t* img, vpx_img_fmt_t fmt, uint d_w, uint d_h, uint align)
    {
  return img_alloc_helper(img, fmt, d_w, d_h, align, align, null);
}

    internal static vpx_image_t* vpx_img_wrap(vpx_image_t* img, vpx_img_fmt_t fmt, uint d_w, uint d_h, uint stride_align, byte* img_data)
    {
  /* Set buf_align = 1. It is ignored by img_alloc_helper because img_data is
   * not NULL. */
  return img_alloc_helper(img, fmt, d_w, d_h, 1, stride_align, img_data);
}

    internal static int vpx_img_set_rect(vpx_image_t* img, uint x, uint y, uint w, uint h)
    {
  if (x <= UINT_MAX - w && x + w <= img->w && y <= UINT_MAX - h &&
      y + h <= img->h) {
    img->d_w = w;
    img->d_h = h;

    /* Calculate plane pointers */
    if ((img->fmt & VPX_IMG_FMT_PLANAR) == 0) {
      img->planes[VPX_PLANE_PACKED] =
          img->img_data + x * img->bps / 8 + y * img->stride[VPX_PLANE_PACKED];
    } else {
      int bytes_per_sample = ((img->fmt & VPX_IMG_FMT_HIGHBITDEPTH) != 0) ? 2 : 1;
      byte* data = img->img_data;

      if ((img->fmt & VPX_IMG_FMT_HAS_ALPHA) != 0) {
        img->planes[VPX_PLANE_ALPHA] =
            data + x * bytes_per_sample + y * img->stride[VPX_PLANE_ALPHA];
        data += (size_t)img->h * (nuint)(img->stride[VPX_PLANE_ALPHA]);
      }

      img->planes[VPX_PLANE_Y] =
          data + x * bytes_per_sample + y * img->stride[VPX_PLANE_Y];
      data += (size_t)img->h * (nuint)(img->stride[VPX_PLANE_Y]);

      uint uv_x = x >> (int)(img->x_chroma_shift);
      uint uv_y = y >> (int)(img->y_chroma_shift);
      if (img->fmt == VPX_IMG_FMT_NV12) {
        img->planes[VPX_PLANE_U] =
            data + uv_x + uv_y * img->stride[VPX_PLANE_U];
        img->planes[VPX_PLANE_V] = img->planes[VPX_PLANE_U] + 1;
      } else if ((img->fmt & VPX_IMG_FMT_UV_FLIP) == 0) {
        img->planes[VPX_PLANE_U] =
            data + uv_x * bytes_per_sample + uv_y * img->stride[VPX_PLANE_U];
        data +=
            (size_t)(img->h >> (int)(img->y_chroma_shift)) * (nuint)(img->stride[VPX_PLANE_U]);
        img->planes[VPX_PLANE_V] =
            data + uv_x * bytes_per_sample + uv_y * img->stride[VPX_PLANE_V];
      } else {
        img->planes[VPX_PLANE_V] =
            data + uv_x * bytes_per_sample + uv_y * img->stride[VPX_PLANE_V];
        data +=
            (size_t)(img->h >> (int)(img->y_chroma_shift)) * (nuint)(img->stride[VPX_PLANE_V]);
        img->planes[VPX_PLANE_U] =
            data + uv_x * bytes_per_sample + uv_y * img->stride[VPX_PLANE_U];
      }
    }
    return 0;
  }
  return -1;
}

    internal static void vpx_img_flip(vpx_image_t* img)
    {
  /* Note: In the calculation pointer adjustment calculation, we want the
   * rhs to be promoted to a signed type. Section 6.3.1.8 of the ISO C99
   * standard indicates that if the adjustment parameter is unsigned, the
   * stride parameter will be promoted to unsigned, causing errors when
   * the lhs is a larger type than the rhs.
   */
  img->planes[VPX_PLANE_Y] += (int)(img->d_h - 1) * img->stride[VPX_PLANE_Y];
  img->stride[VPX_PLANE_Y] = -img->stride[VPX_PLANE_Y];

  img->planes[VPX_PLANE_U] += (int)((img->d_h >> (int)(img->y_chroma_shift)) - 1) *
                              img->stride[VPX_PLANE_U];
  img->stride[VPX_PLANE_U] = -img->stride[VPX_PLANE_U];

  img->planes[VPX_PLANE_V] += (int)((img->d_h >> (int)(img->y_chroma_shift)) - 1) *
                              img->stride[VPX_PLANE_V];
  img->stride[VPX_PLANE_V] = -img->stride[VPX_PLANE_V];

  img->planes[VPX_PLANE_ALPHA] +=
      (int)(img->d_h - 1) * img->stride[VPX_PLANE_ALPHA];
  img->stride[VPX_PLANE_ALPHA] = -img->stride[VPX_PLANE_ALPHA];
}

    internal static void vpx_img_free(vpx_image_t* img)
    {
  if (img != null) {
    if (((img->img_data) != null) && ((img->img_data_owner) != 0)) vpx_free(img->img_data);

    if ((img->self_allocd) != 0) free(img);
  }
}
}

internal unsafe struct vpx_image_t
{
    public vpx_img_fmt_t fmt;
    public vpx_color_space_t cs;
    public vpx_color_range_t range;
    public uint w;
    public uint h;
    public uint bit_depth;
    public uint d_w;
    public uint d_h;
    public uint r_w;
    public uint r_h;
    public uint x_chroma_shift;
    public uint y_chroma_shift;
    public P4<byte> planes;   // pointer to the top left pixel for each plane
    public fixed int stride[4];
    public int bps;
    public void* user_priv;
    public byte* img_data;
    public int img_data_owner;
    public int self_allocd;
    public void* fb_priv;
}

internal unsafe struct vpx_image_rect_t
{
    public uint x;
    public uint y;
    public uint w;
    public uint h;
}
