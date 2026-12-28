//-----------------------------------------------------------------------------
// Filename: aom_image.cs
//
// Description: Port of:
//  - aom/aom_image.h
//  - aom/src/aom_image.c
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

internal static unsafe partial class aom_image_c
{
    // ---- aom_image.h ----

    // Image data pointers (defined inside struct aom_image in C).
    internal const int AOM_PLANE_PACKED = 0;   // To be used for all packed formats
    internal const int AOM_PLANE_Y = 0;        // Y (Luminance) plane
    internal const int AOM_PLANE_U = 1;        // U (Chroma) plane
    internal const int AOM_PLANE_V = 2;        // V (Chroma) plane

    /*!\file
     * \brief Describes the aom image descriptor and associated operations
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
    internal const int AOM_IMAGE_ABI_VERSION = (9);

    internal const int AOM_IMG_FMT_PLANAR = 0x100;
    internal const int AOM_IMG_FMT_UV_FLIP = 0x200;
    /** 0x400 used to signal alpha channel, skipping for backwards compatibility. */
    internal const int AOM_IMG_FMT_HIGHBITDEPTH = 0x800;

    /*!\brief List of supported image formats */
    // enum aom_img_fmt_t
    internal const int AOM_IMG_FMT_NONE = 0;
    internal const int AOM_IMG_FMT_YV12 = AOM_IMG_FMT_PLANAR|AOM_IMG_FMT_UV_FLIP|1;
    internal const int AOM_IMG_FMT_I420 = AOM_IMG_FMT_PLANAR|2;
    internal const int AOM_IMG_FMT_AOMYV12 = AOM_IMG_FMT_PLANAR|AOM_IMG_FMT_UV_FLIP|3;
    internal const int AOM_IMG_FMT_AOMI420 = AOM_IMG_FMT_PLANAR|4;
    internal const int AOM_IMG_FMT_I422 = AOM_IMG_FMT_PLANAR|5;
    internal const int AOM_IMG_FMT_I444 = AOM_IMG_FMT_PLANAR|6;
    internal const int AOM_IMG_FMT_NV12 = AOM_IMG_FMT_PLANAR|7;
    internal const int AOM_IMG_FMT_I42016 = AOM_IMG_FMT_I420|AOM_IMG_FMT_HIGHBITDEPTH;
    internal const int AOM_IMG_FMT_YV1216 = AOM_IMG_FMT_YV12|AOM_IMG_FMT_HIGHBITDEPTH;
    internal const int AOM_IMG_FMT_I42216 = AOM_IMG_FMT_I422|AOM_IMG_FMT_HIGHBITDEPTH;
    internal const int AOM_IMG_FMT_I44416 = AOM_IMG_FMT_I444|AOM_IMG_FMT_HIGHBITDEPTH;
    /**< alias for enum aom_img_fmt */

    /*!\brief List of supported color primaries */
    // enum aom_color_primaries_t
    internal const int AOM_CICP_CP_RESERVED_0 = 0;
    internal const int AOM_CICP_CP_BT_709 = 1;
    internal const int AOM_CICP_CP_UNSPECIFIED = 2;
    internal const int AOM_CICP_CP_RESERVED_3 = 3;
    internal const int AOM_CICP_CP_BT_470_M = 4;
    internal const int AOM_CICP_CP_BT_470_B_G = 5;
    internal const int AOM_CICP_CP_BT_601 = 6;
    internal const int AOM_CICP_CP_SMPTE_240 = 7;
    internal const int AOM_CICP_CP_GENERIC_FILM = 8;
    internal const int AOM_CICP_CP_BT_2020 = 9;
    internal const int AOM_CICP_CP_XYZ = 10;
    internal const int AOM_CICP_CP_SMPTE_431 = 11;
    internal const int AOM_CICP_CP_SMPTE_432 = 12;
    internal const int AOM_CICP_CP_RESERVED_13 = 13;
    internal const int AOM_CICP_CP_EBU_3213 = 22;
    internal const int AOM_CICP_CP_RESERVED_23 = 23;
    /**< alias for enum aom_color_primaries */

    /*!\brief List of supported transfer functions */
    // enum aom_transfer_characteristics_t
    internal const int AOM_CICP_TC_RESERVED_0 = 0;
    internal const int AOM_CICP_TC_BT_709 = 1;
    internal const int AOM_CICP_TC_UNSPECIFIED = 2;
    internal const int AOM_CICP_TC_RESERVED_3 = 3;
    internal const int AOM_CICP_TC_BT_470_M = 4;
    internal const int AOM_CICP_TC_BT_470_B_G = 5;
    internal const int AOM_CICP_TC_BT_601 = 6;
    internal const int AOM_CICP_TC_SMPTE_240 = 7;
    internal const int AOM_CICP_TC_LINEAR = 8;
    internal const int AOM_CICP_TC_LOG_100 = 9;
    internal const int AOM_CICP_TC_LOG_100_SQRT10 = 10;
    internal const int AOM_CICP_TC_IEC_61966 = 11;
    internal const int AOM_CICP_TC_BT_1361 = 12;
    internal const int AOM_CICP_TC_SRGB = 13;
    internal const int AOM_CICP_TC_BT_2020_10_BIT = 14;
    internal const int AOM_CICP_TC_BT_2020_12_BIT = 15;
    internal const int AOM_CICP_TC_SMPTE_2084 = 16;
    internal const int AOM_CICP_TC_SMPTE_428 = 17;
    internal const int AOM_CICP_TC_HLG = 18;
    internal const int AOM_CICP_TC_RESERVED_19 = 19;
    /**< alias for enum
                                          aom_transfer_characteristics */

    /*!\brief List of supported matrix coefficients */
    // enum aom_matrix_coefficients_t
    internal const int AOM_CICP_MC_IDENTITY = 0;
    internal const int AOM_CICP_MC_BT_709 = 1;
    internal const int AOM_CICP_MC_UNSPECIFIED = 2;
    internal const int AOM_CICP_MC_RESERVED_3 = 3;
    internal const int AOM_CICP_MC_FCC = 4;
    internal const int AOM_CICP_MC_BT_470_B_G = 5;
    internal const int AOM_CICP_MC_BT_601 = 6;
    internal const int AOM_CICP_MC_SMPTE_240 = 7;
    internal const int AOM_CICP_MC_SMPTE_YCGCO = 8;
    internal const int AOM_CICP_MC_BT_2020_NCL = 9;
    internal const int AOM_CICP_MC_BT_2020_CL = 10;
    internal const int AOM_CICP_MC_SMPTE_2085 = 11;
    internal const int AOM_CICP_MC_CHROMAT_NCL = 12;
    internal const int AOM_CICP_MC_CHROMAT_CL = 13;
    internal const int AOM_CICP_MC_ICTCP = 14;
    internal const int AOM_CICP_MC_RESERVED_15 = 15;
    internal const int AOM_CICP_MC_IPT_C2 = 15;
    internal const int AOM_CICP_MC_YCGCO_RE = 16;
    internal const int AOM_CICP_MC_YCGCO_RO = 17;
    /**< alias for enum aom_matrix_coefficients */

    /*!\brief List of supported color range */
    // enum aom_color_range_t
    internal const int AOM_CR_STUDIO_RANGE = 0;
    internal const int AOM_CR_FULL_RANGE = 1;
    /**< alias for enum aom_color_range */

    /*!\brief List of chroma sample positions */
    // enum aom_chroma_sample_position_t
    internal const int AOM_CSP_UNKNOWN = 0;
    internal const int AOM_CSP_VERTICAL = 1;
    internal const int AOM_CSP_COLOCATED = 2;
    internal const int AOM_CSP_RESERVED = 3;
    /**< alias for enum aom_chroma_sample_position
                                     */

    /*!\brief List of insert flags for Metadata
     *
     * These flags control how the library treats metadata during encode.
     *
     * While encoding, when metadata is added to an aom_image via
     * aom_img_add_metadata(), the flag passed along with the metadata will
     * determine where the metadata OBU will be placed in the encoded OBU stream,
     * and whether it's layer-specific. Metadata will be emitted into the output
     * stream within the next temporal unit if it satisfies the specified insertion
     * flag.
     *
     * If the video contains multiple spatial and/or temporal layers,
     * a layer-specific metadata OBU only applies to the current frame's layer, as
     * determined by the frame's temporal_id and spatial_id. Some metadata types
     * cannot be layer-specific, as listed in Section 6.7.1 of the draft AV1
     * specification as of 2025-03-06.
     *
     * During decoding, when the library encounters a metadata OBU, it is emitted
     * with the next output aom_image. Its insert_flag is set to either
     * AOM_MIF_ANY_FRAME, or AOM_MIF_ANY_FRAME_LAYER_SPECIFIC if the OBU contains an
     * OBU header extension (i.e. the video contains multiple layers AND the
     * metadata was added using *_LAYER_SPECIFIC insert flag if using libaom).
     */
    // enum aom_metadata_insert_flags_t
    internal const int AOM_MIF_NON_KEY_FRAME = 0;
    internal const int AOM_MIF_KEY_FRAME = 1;
    internal const int AOM_MIF_ANY_FRAME = 2;
    internal const int AOM_MIF_NON_KEY_FRAME_LAYER_SPECIFIC = 16;
    internal const int AOM_MIF_KEY_FRAME_LAYER_SPECIFIC = 17;
    internal const int AOM_MIF_ANY_FRAME_LAYER_SPECIFIC = 18;

    /*!\brief Array of aom_metadata structs for an image. */

    /*!\brief Metadata payload. */

    /**\brief Image Descriptor */
    /**< alias for struct aom_image */

    /*!\brief Open a descriptor, allocating storage for the underlying image
     *
     * Returns a descriptor for storing an image of the given format. The
     * storage for the image is allocated on the heap.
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
     * storage for the image has been allocated elsewhere, and a descriptor is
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
     *                             disposed of after calling aom_img_free().
     *
     * \return Returns a pointer to the initialized image descriptor. If the img
     *         parameter is non-null, the value of the img parameter will be
     *         returned.
     *
     * \note \a img_data is required to have a minimum allocation size that
     *       satisfies the requirements of the \a fmt, \a d_w, \a d_h and \a
     *       stride_align parameters. This size can be calculated as follows (see
     *       \c img_alloc_helper in the aom_image.c file in the libaom source tree
     *       for more detail):
     * \code
     * align = (1 << x_chroma_shift) - 1;
     * w = (d_w + align) & ~align;
     * align = (1 << y_chroma_shift) - 1;
     * h = (d_h + align) & ~align;
     *
     * s = (fmt & AOM_IMG_FMT_PLANAR) ? w : (uint64_t)bps * w / 8;
     * s = (fmt & AOM_IMG_FMT_HIGHBITDEPTH) ? s * 2 : s;
     * s = (s + stride_align - 1) & ~((uint64_t)stride_align - 1);
     * s = (fmt & AOM_IMG_FMT_HIGHBITDEPTH) ? s / 2 : s;
     * alloc_size = (fmt & AOM_IMG_FMT_PLANAR) ? (uint64_t)h * s * bps / 8
     *                                         : (uint64_t)h * s;
     * \endcode
     * \a x_chroma_shift, \a y_chroma_shift and \a bps can be obtained by calling
     * \ref aom_img_wrap with a non-\c NULL \a img_data parameter. The \c
     * aom_image_t pointer should \em not be used in other API calls until \em after
     * a successful call to \ref aom_img_wrap with a valid image buffer. For
     * example:
     * \code
     * aom_img_wrap(img, fmt, d_w, d_h, stride_align, (unsigned char *)1);
     * ... calculate buffer size and allocate buffer as described earlier
     * aom_img_wrap(img, fmt, d_w, d_h, stride_align, img_data);
     * \endcode
     */

    /*!\brief Open a descriptor, allocating storage for the underlying image with a
     * border
     *
     * Returns a descriptor for storing an image of the given format and its
     * borders. The storage for the image is allocated on the heap.
     *
     * \param[in]    img        Pointer to storage for descriptor. If this parameter
     *                          is NULL, the storage for the descriptor will be
     *                          allocated on the heap.
     * \param[in]    fmt        Format for the image
     * \param[in]    d_w        Width of the image. Must not exceed 0x08000000
     *                          (2^27).
     * \param[in]    d_h        Height of the image. Must not exceed 0x08000000
     *                          (2^27).
     * \param[in]    align      Alignment, in bytes, of the image buffer and
     *                          each row in the image (stride). Must not exceed
     *                          65536.
     * \param[in]    size_align Alignment, in pixels, of the image width and height.
     *                          Must not exceed 65536.
     * \param[in]    border     A border that is padded on four sides of the image.
     *                          Must not exceed 65536.
     *
     * \return Returns a pointer to the initialized image descriptor. If the img
     *         parameter is non-null, the value of the img parameter will be
     *         returned.
     */

    /*!\brief Set the rectangle identifying the displayed portion of the image
     *
     * Updates the displayed rectangle (aka viewport) on the image surface to
     * match the specified coordinates and size. Specifically, sets img->d_w,
     * img->d_h, and elements of the img->planes[] array. The image must not be
     * vertically flipped. On failure, the image descriptor is left unchanged.
     *
     * \param[in]    img       Image descriptor
     * \param[in]    x         leftmost column
     * \param[in]    y         topmost row
     * \param[in]    w         width
     * \param[in]    h         height
     * \param[in]    border    A border that is padded on four sides of the image.
     *
     * \return 0 if the requested rectangle is valid and the image is not flipped,
     *         nonzero (-1) otherwise.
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

    /*!\brief Get the width of a plane
     *
     * Get the width of a plane of an image
     *
     * \param[in]    img       Image descriptor
     * \param[in]    plane     Plane index
     */

    /*!\brief Get the height of a plane
     *
     * Get the height of a plane of an image
     *
     * \param[in]    img       Image descriptor
     * \param[in]    plane     Plane index
     */

    /*!\brief Add metadata to image.
     *
     * Adds metadata to aom_image_t.
     * Function makes a copy of the provided data parameter.
     * Metadata insertion point is controlled by insert_flag.
     *
     * \param[in]    img          Image descriptor
     * \param[in]    type         Metadata type
     * \param[in]    data         Metadata contents
     * \param[in]    sz           Metadata contents size
     * \param[in]    insert_flag  Metadata insert flag
     *
     * \return Returns 0 on success. If img or data is NULL, sz is 0, or memory
     * allocation fails, it returns -1.
     */

    /*!\brief Return a metadata payload stored within the image metadata array.
     *
     * Gets the metadata (aom_metadata_t) at the indicated index in the image
     * metadata array.
     *
     * \param[in] img          Pointer to image descriptor to get metadata from
     * \param[in] index        Metadata index to get from metadata array
     *
     * \return Returns a const pointer to the selected metadata, if img and/or index
     * is invalid, it returns NULL.
     */

    /*!\brief Return the number of metadata blocks within the image.
     *
     * Gets the number of metadata blocks contained within the provided image
     * metadata array.
     *
     * \param[in] img          Pointer to image descriptor to get metadata number
     * from.
     *
     * \return Returns the size of the metadata array. If img or metadata is NULL,
     * it returns 0.
     */

    /*!\brief Remove metadata from image.
     *
     * Removes all metadata in image metadata list and sets metadata list pointer
     * to NULL.
     *
     * \param[in]    img       Image descriptor
     */

    /*!\brief Allocate memory for aom_metadata struct.
     *
     * Allocates storage for the metadata payload, sets its type and copies the
     * payload data into the aom_metadata struct. A metadata payload buffer of size
     * sz is allocated and sz bytes are copied from data into the payload buffer.
     *
     * \param[in]    type         Metadata type
     * \param[in]    data         Metadata data pointer
     * \param[in]    sz           Metadata size
     * \param[in]    insert_flag  Metadata insert flag
     *
     * \return Returns the newly allocated aom_metadata struct. If data is NULL,
     * sz is 0, or memory allocation fails, it returns NULL.
     */

    /*!\brief Free metadata struct.
     *
     * Free metadata struct and its buffer.
     *
     * \param[in]    metadata       Metadata struct pointer
     */

    // ---- aom_image.c ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint align_image_dimension(uint d, uint subsampling, uint size_align)
    {
  uint align;

  align = (uint)((1 << (int)subsampling) - 1);
  align = (size_align - 1 > align) ? (size_align - 1) : align;
  return ((d + align) & ~align);
}

    private static bool is_valid_img_fmt(aom_img_fmt_t fmt)
    {
  switch (fmt) {
    case AOM_IMG_FMT_YV12:
    case AOM_IMG_FMT_I420:
    case AOM_IMG_FMT_I422:
    case AOM_IMG_FMT_I444:
    case AOM_IMG_FMT_NV12:
    case AOM_IMG_FMT_I42016:
    case AOM_IMG_FMT_YV1216:
    case AOM_IMG_FMT_I42216:
    case AOM_IMG_FMT_I44416: return true;
    default: return false;
  }
}

    private static aom_image_t* img_alloc_helper(aom_image_t* img, aom_img_fmt_t fmt, uint d_w, uint d_h, uint buf_align, uint stride_align, uint size_align, uint border, byte* img_data, aom_alloc_img_data_cb_fn_t alloc_cb, void* cb_priv)
    {
  /* NOTE: In this function, bit_depth is either 8 or 16 (if
   * AOM_IMG_FMT_HIGHBITDEPTH is set), never 10 or 12.
   */
  uint xcs; uint ycs; uint bps; uint bit_depth;

  if (img != null) memset(img, 0, sizeof(aom_image_t));

  if (!is_valid_img_fmt(fmt)) goto fail;

  /* Impose maximum values on input parameters so that this function can
   * perform arithmetic operations without worrying about overflows.
   */
  if (d_w > 0x08000000 || d_h > 0x08000000 || buf_align > 65536 ||
      stride_align > 65536 || size_align > 65536 || border > 65536) {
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

  /* Treat align==0 like align==1 */
  if (size_align == 0) size_align = 1;

  /* Validate alignment (must be power of 2) */
  if ((size_align & (size_align - 1)) != 0) goto fail;

  /* Get sample size for this format */
  switch (fmt) {
    case AOM_IMG_FMT_I420:
    case AOM_IMG_FMT_YV12:
    case AOM_IMG_FMT_NV12: bps = 12; break;
    case AOM_IMG_FMT_I422: bps = 16; break;
    case AOM_IMG_FMT_I444: bps = 24; break;
    case AOM_IMG_FMT_YV1216:
    case AOM_IMG_FMT_I42016: bps = 24; break;
    case AOM_IMG_FMT_I42216: bps = 32; break;
    case AOM_IMG_FMT_I44416: bps = 48; break;
    default: bps = 16; break;
  }

  bit_depth = (uint)(((fmt & AOM_IMG_FMT_HIGHBITDEPTH) != 0) ? 16 : 8);

  /* Get chroma shift values for this format */
  switch (fmt) {
    case AOM_IMG_FMT_I420:
    case AOM_IMG_FMT_YV12:
    case AOM_IMG_FMT_NV12:
    case AOM_IMG_FMT_I422:
    case AOM_IMG_FMT_I42016:
    case AOM_IMG_FMT_YV1216:
    case AOM_IMG_FMT_I42216: xcs = 1; break;
    default: xcs = 0; break;
  }

  switch (fmt) {
    case AOM_IMG_FMT_I420:
    case AOM_IMG_FMT_YV12:
    case AOM_IMG_FMT_NV12:
    case AOM_IMG_FMT_YV1216:
    case AOM_IMG_FMT_I42016: ycs = 1; break;
    default: ycs = 0; break;
  }

  /* Calculate storage sizes given the chroma subsampling */
  uint w = align_image_dimension(d_w, xcs, size_align);
  Debug.Assert(d_w <= w);
  uint h = align_image_dimension(d_h, ycs, size_align);
  Debug.Assert(d_h <= h);

  uint64_t s = (uint64_t)w + 2 * border;
  s = ((fmt & AOM_IMG_FMT_PLANAR) != 0) ? s : s * bps / bit_depth;
  s = s * bit_depth / 8;
  s = (s + stride_align - 1) & ~((uint64_t)stride_align - 1);
  if (s > INT_MAX) goto fail;
  int stride_in_bytes = (int)s;

  /* Allocate the new image */
  if (img == null) {
    img = (aom_image_t *)calloc(1, sizeof(aom_image_t));

    if (img == null) goto fail;

    img->self_allocd = 1;
  }

  img->img_data = img_data;

  if (img_data == null) {
    uint64_t alloc_size = ((fmt & AOM_IMG_FMT_PLANAR) != 0)
            ? (uint64_t)(h + 2 * border) * (ulong)stride_in_bytes * bps / bit_depth
            : (uint64_t)(h + 2 * border) * (ulong)stride_in_bytes;

    if (alloc_size != (size_t)alloc_size) goto fail;

    if (alloc_cb != null) {
      size_t padded_alloc_size = (size_t)alloc_size + buf_align - 1;
      img->img_data = (uint8_t *)alloc_cb(cb_priv, padded_alloc_size);
      if ((img->img_data) != null) {
        img->img_data = (uint8_t *)(void *)(((uintptr_t)(img->img_data) + (( buf_align) - 1)) & ~(uintptr_t)(( buf_align) - 1));
      }
      img->img_data_owner = 0;
    } else {
      img->img_data = (uint8_t *)aom_memalign(buf_align, (size_t)alloc_size);
      img->img_data_owner = 1;
    }
    img->sz = (size_t)alloc_size;
  }

  if ((img->img_data) == null) goto fail;

  img->fmt = fmt;
  img->bit_depth = bit_depth;
  // aligned width and aligned height
  img->w = w;
  img->h = h;
  img->x_chroma_shift = xcs;
  img->y_chroma_shift = ycs;
  img->bps = (int)bps;

  /* Calculate strides */
  img->stride[AOM_PLANE_Y] = stride_in_bytes;
  img->stride[AOM_PLANE_U] = img->stride[AOM_PLANE_V] = stride_in_bytes >> (int)xcs;

  if (fmt == AOM_IMG_FMT_NV12) {
    // Each row is a row of U and a row of V interleaved, so the stride is twice
    // as long.
    img->stride[AOM_PLANE_U] *= 2;
    img->stride[AOM_PLANE_V] = 0;
  }

  img->cp = AOM_CICP_CP_UNSPECIFIED;
  img->tc = AOM_CICP_TC_UNSPECIFIED;
  img->mc = AOM_CICP_MC_UNSPECIFIED;

  /* Default viewport to entire image. (This aom_img_set_rect call always
   * succeeds.) */
  int ret = aom_img_set_rect(img, 0, 0, d_w, d_h, border);
  Debug.Assert(ret == 0);
  _ = ret;
  return img;

fail:
  aom_img_free(img);
  return null;
}

    internal static aom_image_t* aom_img_alloc(aom_image_t* img, aom_img_fmt_t fmt, uint d_w, uint d_h, uint align)
    {
  return img_alloc_helper(img, fmt, d_w, d_h, align, align, 1, 0, null, null,
                          null);
}

    internal static aom_image_t* aom_img_alloc_with_cb(aom_image_t* img, aom_img_fmt_t fmt, uint d_w, uint d_h, uint align, aom_alloc_img_data_cb_fn_t alloc_cb, void* cb_priv)
    {
  return img_alloc_helper(img, fmt, d_w, d_h, align, align, 1, 0, null,
                          alloc_cb, cb_priv);
}

    internal static aom_image_t* aom_img_wrap(aom_image_t* img, aom_img_fmt_t fmt, uint d_w, uint d_h, uint stride_align, byte* img_data)
    {
  /* Set buf_align = 1. It is ignored by img_alloc_helper because img_data is
   * not NULL. */
  return img_alloc_helper(img, fmt, d_w, d_h, 1, stride_align, 1, 0, img_data,
                          null, null);
}

    internal static aom_image_t* aom_img_alloc_with_border(aom_image_t* img, aom_img_fmt_t fmt, uint d_w, uint d_h, uint align, uint size_align, uint border)
    {
  return img_alloc_helper(img, fmt, d_w, d_h, align, align, size_align, border,
                          null, null, null);
}

    internal static int aom_img_set_rect(aom_image_t* img, uint x, uint y, uint w, uint h, uint border)
    {
  if (img->stride[AOM_PLANE_Y] < 0) return -1;

  if (x <= UINT_MAX - w && x + w <= img->w && y <= UINT_MAX - h &&
      y + h <= img->h) {
    img->d_w = w;
    img->d_h = h;

    x += border;
    y += border;

    /* Calculate plane pointers */
    if ((img->fmt & AOM_IMG_FMT_PLANAR) == 0) {
      img->planes[AOM_PLANE_PACKED] =
          img->img_data + x * img->bps / 8 + y * img->stride[AOM_PLANE_PACKED];
    } else {
      int bytes_per_sample = ((img->fmt & AOM_IMG_FMT_HIGHBITDEPTH) != 0) ? 2 : 1;
      byte* data = img->img_data;

      img->planes[AOM_PLANE_Y] =
          data + x * bytes_per_sample + y * img->stride[AOM_PLANE_Y];
      data += ((size_t)img->h + 2 * border) * (nuint)(img->stride[AOM_PLANE_Y]);

      uint uv_border_h = border >> (int)(img->y_chroma_shift);
      uint uv_x = x >> (int)(img->x_chroma_shift);
      uint uv_y = y >> (int)(img->y_chroma_shift);
      if (img->fmt == AOM_IMG_FMT_NV12) {
        img->planes[AOM_PLANE_U] = data + uv_x * bytes_per_sample * 2 +
                                   uv_y * img->stride[AOM_PLANE_U];
        img->planes[AOM_PLANE_V] = null;
      } else if ((img->fmt & AOM_IMG_FMT_UV_FLIP) == 0) {
        img->planes[AOM_PLANE_U] =
            data + uv_x * bytes_per_sample + uv_y * img->stride[AOM_PLANE_U];
        data += ((size_t)(img->h >> (int)(img->y_chroma_shift)) + 2 * uv_border_h) *
                (nuint)(img->stride[AOM_PLANE_U]);
        img->planes[AOM_PLANE_V] =
            data + uv_x * bytes_per_sample + uv_y * img->stride[AOM_PLANE_V];
      } else {
        img->planes[AOM_PLANE_V] =
            data + uv_x * bytes_per_sample + uv_y * img->stride[AOM_PLANE_V];
        data += ((size_t)(img->h >> (int)(img->y_chroma_shift)) + 2 * uv_border_h) *
                (nuint)(img->stride[AOM_PLANE_V]);
        img->planes[AOM_PLANE_U] =
            data + uv_x * bytes_per_sample + uv_y * img->stride[AOM_PLANE_U];
      }
    }
    return 0;
  }
  return -1;
}

    internal static void aom_img_flip(aom_image_t* img)
    {
  uint chroma_height = (img->d_h + img->y_chroma_shift) >> (int)(img->y_chroma_shift);

  if ((img->planes[AOM_PLANE_Y]) != null) {
    img->planes[AOM_PLANE_Y] +=
        (ptrdiff_t)(img->d_h - 1) * img->stride[AOM_PLANE_Y];
  }
  img->stride[AOM_PLANE_Y] = -img->stride[AOM_PLANE_Y];

  if ((img->planes[AOM_PLANE_U]) != null) {
    img->planes[AOM_PLANE_U] +=
        (ptrdiff_t)(chroma_height - 1) * img->stride[AOM_PLANE_U];
  }
  img->stride[AOM_PLANE_U] = -img->stride[AOM_PLANE_U];

  if ((img->planes[AOM_PLANE_V]) != null) {
    img->planes[AOM_PLANE_V] +=
        (ptrdiff_t)(chroma_height - 1) * img->stride[AOM_PLANE_V];
  }
  img->stride[AOM_PLANE_V] = -img->stride[AOM_PLANE_V];
}

    internal static void aom_img_free(aom_image_t* img)
    {
  if (img != null) {
    aom_img_remove_metadata(img);
    if (((img->img_data) != null) && ((img->img_data_owner) != 0)) aom_free(img->img_data);

    if ((img->self_allocd) != 0) free(img);
  }
}

    internal static int aom_img_plane_width(aom_image_t* img, int plane)
    {
  if (plane > 0)
    return (int)((img->d_w + img->x_chroma_shift) >> (int)(img->x_chroma_shift));
  else
    return (int)(img->d_w);
}

    internal static int aom_img_plane_height(aom_image_t* img, int plane)
    {
  if (plane > 0)
    return (int)((img->d_h + img->y_chroma_shift) >> (int)(img->y_chroma_shift));
  else
    return (int)(img->d_h);
}

    internal static aom_metadata_t* aom_img_metadata_alloc(uint32_t type, uint8_t* data, size_t sz, aom_metadata_insert_flags_t insert_flag)
    {
  if ((data == null) || sz == 0) return null;
  aom_metadata_t* metadata = (aom_metadata_t *)malloc((nuint)(sizeof(aom_metadata_t)));
  if (metadata == null) return null;
  metadata->type = type;
  metadata->payload = (uint8_t *)malloc(sz);
  if ((metadata->payload) == null) {
    free(metadata);
    return null;
  }
  memcpy(metadata->payload, data, sz);
  metadata->sz = sz;
  metadata->insert_flag = insert_flag;
  return metadata;
}

    internal static void aom_img_metadata_free(aom_metadata_t* metadata)
    {
  if (metadata != null) {
    if ((metadata->payload) != null) free(metadata->payload);
    free(metadata);
  }
}

    internal static aom_metadata_array_t* aom_img_metadata_array_alloc(size_t sz)
    {
  aom_metadata_array_t* arr = (aom_metadata_array_t *)calloc(1, sizeof(aom_metadata_array_t));
  if (arr == null) return null;
  if (sz > 0) {
    arr->metadata_array =
        (aom_metadata_t **)calloc(sz, (nuint)(sizeof(aom_metadata_t*)));
    if ((arr->metadata_array) == null) {
      aom_img_metadata_array_free(arr);
      return null;
    }
    arr->sz = sz;
  }
  return arr;
}

    internal static void aom_img_metadata_array_free(aom_metadata_array_t* arr)
    {
  if (arr != null) {
    if ((arr->metadata_array) != null) {
      for (size_t i = 0; i < arr->sz; i++) {
        aom_img_metadata_free(arr->metadata_array[i]);
      }
      free(arr->metadata_array);
    }
    free(arr);
  }
}

    internal static int aom_img_add_metadata(aom_image_t* img, uint32_t type, uint8_t* data, size_t sz, aom_metadata_insert_flags_t insert_flag)
    {
  if (img == null) return -1;
  if ((img->metadata) == null) {
    img->metadata = aom_img_metadata_array_alloc(0);
    if ((img->metadata) == null) return -1;
  }
  // Some metadata types are not allowed to be layer specific, according to
  // the Table in Section 6.7.1 of the AV1 specifiction.
  // Do not check for OBU_METADATA_TYPE_HDR_CLL or OBU_METADATA_TYPE_HDR_MDCV
  // because there are plans to alow them to be layer specific.
  if (((insert_flag & AOM_MIF_LAYER_SPECIFIC) != 0) &&
      (type == OBU_METADATA_TYPE_SCALABILITY ||
       type == OBU_METADATA_TYPE_TIMECODE)) {
    return -1;
  }
  aom_metadata_t* metadata = aom_img_metadata_alloc(type, data, sz, insert_flag);
  if (metadata == null) return -1;
  aom_metadata_t** metadata_array = (aom_metadata_t **)realloc(
      img->metadata->metadata_array,
      (img->metadata->sz + 1) * (nuint)(sizeof(aom_metadata_t*)));
  if (metadata_array == null) {
    aom_img_metadata_free(metadata);
    return -1;
  }
  img->metadata->metadata_array = metadata_array;
  img->metadata->metadata_array[img->metadata->sz] = metadata;
  img->metadata->sz++;
  return 0;
}

    internal static void aom_img_remove_metadata(aom_image_t* img)
    {
  if ((img != null) && ((img->metadata) != null)) {
    aom_img_metadata_array_free(img->metadata);
    img->metadata = null;
  }
}

    internal static aom_metadata_t* aom_img_get_metadata(aom_image_t* img, size_t index)
    {
  if (img == null) return null;
  aom_metadata_array_t* array = img->metadata;
  if ((array != null) && index < array->sz) {
    return array->metadata_array[index];
  }
  return null;
}

    internal static size_t aom_img_num_metadata(aom_image_t* img)
    {
  if ((img == null) || ((img->metadata) == null)) return 0;
  return img->metadata->sz;
}
}

internal unsafe struct aom_metadata_t
{
    public uint32_t type;
    public uint8_t* payload;
    public size_t sz;
    public aom_metadata_insert_flags_t insert_flag;
}

internal unsafe struct aom_image_t
{
    public aom_img_fmt_t fmt;
    public aom_color_primaries_t cp;
    public aom_transfer_characteristics_t tc;
    public aom_matrix_coefficients_t mc;
    public int monochrome;
    public aom_chroma_sample_position_t csp;
    public aom_color_range_t range;
    public uint w;
    public uint h;
    public uint bit_depth;
    public uint d_w;
    public uint d_h;
    public uint r_w;
    public uint r_h;
    public uint x_chroma_shift;
    public uint y_chroma_shift;
    public P3<byte> planes;   // pointer to the top left pixel for each plane
    public fixed int stride[3];
    public size_t sz;
    public int bps;
    public int temporal_id;
    public int spatial_id;
    public void* user_priv;
    public byte* img_data;
    public int img_data_owner;
    public int self_allocd;
    public aom_metadata_array_t* metadata;
    public void* fb_priv;
}
