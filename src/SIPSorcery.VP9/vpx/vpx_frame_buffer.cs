//-----------------------------------------------------------------------------
// Filename: vpx_frame_buffer.cs
//
// Description: Port of:
//  - vpx/vpx_frame_buffer.h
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

internal static unsafe partial class vpx_frame_buffer
{
    // ---- vpx_frame_buffer.h ----

    /*!\file
     * \brief Describes the decoder external frame buffer interface.
     */

    /*!\brief The maximum number of work buffers used by libvpx.
     *  Support maximum 4 threads to decode video in parallel.
     *  Each thread will use one work buffer.
     * TODO(hkuang): Add support to set number of worker threads dynamically.
     */
    internal const int VPX_MAXIMUM_WORK_BUFFERS = 8;

    /*!\brief The maximum number of reference buffers that a VP9 encoder may use.
     */
    internal const int VP9_MAXIMUM_REF_BUFFERS = 8;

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
     * for every call to vpx_codec_decode. The application may set fb->priv to
     * some data which will be passed back in the vpx_image_t and the release
     * function call. |fb| is guaranteed to not be NULL. On success the callback
     * must return 0. Any failure the callback must return a value less than 0.
     *
     * \param[in] priv         Callback's private data
     * \param[in] min_size     Size in bytes needed by the buffer
     * \param[in,out] fb       Pointer to vpx_codec_frame_buffer_t
     */

    /*!\brief release frame buffer callback prototype
     *
     * This callback is invoked by the decoder when the frame buffer is not
     * referenced by any other buffers. |fb| is guaranteed to not be NULL. On
     * success the callback must return 0. Any failure the callback must return
     * a value less than 0.
     *
     * \param[in] priv         Callback's private data
     * \param[in] fb           Pointer to vpx_codec_frame_buffer_t
     */

}

internal unsafe struct vpx_codec_frame_buffer_t
{
    public uint8_t* data;
    public size_t size;
    public void* priv;
}
