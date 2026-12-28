//-----------------------------------------------------------------------------
// Filename: aom_frame_buffer.cs
//
// Description: Port of:
//  - aom/aom_frame_buffer.h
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

internal static unsafe partial class aom_frame_buffer
{
    // ---- aom_frame_buffer.h ----

    /*!\file
     * \brief Describes the decoder external frame buffer interface.
     */

    /*!\brief The maximum number of work buffers used by libaom.
     *  Support maximum 4 threads to decode video in parallel.
     *  Each thread will use one work buffer.
     * TODO(hkuang): Add support to set number of worker threads dynamically.
     */
    internal const int AOM_MAXIMUM_WORK_BUFFERS = 8;

    /*!\brief The maximum number of reference buffers that a AV1 encoder may use.
     */
    internal const int AOM_MAXIMUM_REF_BUFFERS = 8;

    /*!\brief External frame buffer
     *
     * This structure holds allocated frame buffers used by the decoder.
     */

    /*!\brief get frame buffer callback prototype
     *
     * This callback is invoked by the decoder to retrieve data for the frame
     * buffer in order for the decode call to complete. The callback must
     * allocate at least min_size in bytes and assign it to fb->data. The callback
     * must zero out all the data allocated. Then the callback must set fb->size
     * to the allocated size. The application does not need to align the allocated
     * data. The callback is triggered when the decoder needs a frame buffer to
     * decode a compressed image into. This function may be called more than once
     * for every call to aom_codec_decode. The application may set fb->priv to
     * some data which will be passed back in the aom_image_t and the release
     * function call. |fb| is guaranteed to not be NULL. On success the callback
     * must return 0. Any failure the callback must return a value less than 0.
     *
     * \param[in] priv         Callback's private data
     * \param[in] min_size     Size in bytes needed by the buffer
     * \param[in,out] fb       Pointer to aom_codec_frame_buffer_t
     */

    /*!\brief release frame buffer callback prototype
     *
     * This callback is invoked by the decoder when the frame buffer is not
     * referenced by any other buffers. |fb| is guaranteed to not be NULL. On
     * success the callback must return 0. Any failure the callback must return
     * a value less than 0.
     *
     * \param[in] priv         Callback's private data
     * \param[in] fb           Pointer to aom_codec_frame_buffer_t
     */

}

internal unsafe struct aom_codec_frame_buffer_t
{
    public uint8_t* data;
    public size_t size;
    public void* priv;
}
