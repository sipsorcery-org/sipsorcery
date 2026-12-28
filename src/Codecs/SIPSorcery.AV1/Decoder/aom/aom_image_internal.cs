//-----------------------------------------------------------------------------
// Filename: aom_image_internal.cs
//
// Description: Port of:
//  - aom/internal/aom_image_internal.h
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
 * Copyright (c) 2019, Alliance for Open Media. All rights reserved.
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

internal static unsafe partial class aom_image_internal
{
    // ---- aom_image_internal.h ----

    /*!\file
     * \brief Describes the internal functions associated with the aom image
     * descriptor.
     *
     */

    /*!\brief Array of aom_metadata structs for an image. */

    /*! \brief Bit in aom_metadata_insert_flags marking metadata as layer-specific.
     */
    internal const int AOM_MIF_LAYER_SPECIFIC = 0x10;
    /*! \brief Bits in aom_metadata_insert_flags used to signal which frames to
     * add the metadata to (keyframes, non keyframes...).
     */
    internal const int AOM_MIF_INSERT_LOCATION_MASK = 0x0f;

    /*!\brief Alloc memory for aom_metadata_array struct.
     *
     * Allocate memory for aom_metadata_array struct.
     * If sz is 0 the aom_metadata_array struct's internal buffer list will be
     * NULL, but the aom_metadata_array struct itself will still be allocated.
     * Returns a pointer to the allocated struct or NULL on failure.
     *
     * \param[in]    sz       Size of internal metadata list buffer
     */

    /*!\brief Free metadata array struct.
     *
     * Free metadata array struct and all metadata structs inside.
     *
     * \param[in]    arr       Metadata array struct pointer
     */

    /*!\brief Open a descriptor, allocating storage for the underlying image by
     * using the provided callback function.
     *
     * Returns a descriptor for storing an image of the given format. The storage
     * for the image is allocated by using the provided callback function. Unlike
     * aom_img_alloc(), the returned descriptor does not own the storage for the
     * image. The caller is responsible for freeing the storage for the image.
     *
     * Note: If the callback function is invoked and succeeds,
     * aom_img_alloc_with_cb() is guaranteed to succeed. Therefore, if
     * aom_img_alloc_with_cb() fails, the caller is assured that no storage was
     * allocated.
     *
     * \param[in]    img       Pointer to storage for descriptor. If this parameter
     *                         is NULL, the storage for the descriptor will be
     *                         allocated on the heap.
     * \param[in]    fmt       Format for the image
     * \param[in]    d_w       Width of the image
     * \param[in]    d_h       Height of the image
     * \param[in]    align     Alignment, in bytes, of the image buffer and
     *                         each row in the image (stride).
     * \param[in]    alloc_cb  Callback function used to allocate storage for the
     *                         image.
     * \param[in]    cb_priv   The first argument ('priv') for the callback
     *                         function.
     *
     * \return Returns a pointer to the initialized image descriptor. If the img
     *         parameter is non-null, the value of the img parameter will be
     *         returned.
     */

}

internal unsafe struct aom_metadata_array
{
    public size_t sz;
    public aom_metadata_t** metadata_array;
}
