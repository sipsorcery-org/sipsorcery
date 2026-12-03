//-----------------------------------------------------------------------------
// Filename: vp8dx.cs
//
// Description: Port of:
//  - vpx/vp8dx.h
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

internal static unsafe partial class vp8dx
{
    // ---- vp8dx.h ----

    /*!\defgroup vp8_decoder WebM VP8/VP9 Decoder
     * \ingroup vp8
     *
     * @{
     */
    /*!\file
     * \brief Provides definitions for using VP8 or VP9 within the vpx Decoder
     *        interface.
     */

    /* Include controls common to both the encoder and decoder */

    /*!\name Algorithm interface for VP8
     *
     * This interface provides the capability to decode VP8 streams.
     * @{
     */

    /*!\brief A single instance of the VP8 decoder.
     *\deprecated This access mechanism is provided for backwards compatibility;
     * prefer vpx_codec_vp8_dx().
     */

    /*!\brief The interface to the VP8 decoder.
     */
    /*!@} - end algorithm interface member group*/

    /*!\name Algorithm interface for VP9
     *
     * This interface provides the capability to decode VP9 streams.
     * @{
     */

    /*!\brief A single instance of the VP9 decoder.
     *\deprecated This access mechanism is provided for backwards compatibility;
     * prefer vpx_codec_vp9_dx().
     */

    /*!\brief The interface to the VP9 decoder.
     */
    /*!@} - end algorithm interface member group*/

    /*!\enum vp8_dec_control_id
     * \brief VP8 decoder control functions
     *
     * This set of macros define the control functions available for the VP8
     * decoder interface.
     *
     * \sa #vpx_codec_control
     */
    // enum vp8_dec_control_id
    internal const int VP8D_GET_LAST_REF_UPDATES = VP8_DECODER_CTRL_ID_START;
    internal const int VP8D_GET_FRAME_CORRUPTED = 257;
    internal const int VP8D_GET_LAST_REF_USED = 258;
    internal const int VPXD_SET_DECRYPTOR = 259;
    internal const int VP8D_SET_DECRYPTOR = VPXD_SET_DECRYPTOR;
    internal const int VP9D_GET_FRAME_SIZE = 260;
    internal const int VP9D_GET_DISPLAY_SIZE = 261;
    internal const int VP9D_GET_BIT_DEPTH = 262;
    internal const int VP9_SET_BYTE_ALIGNMENT = 263;
    internal const int VP9_INVERT_TILE_DECODE_ORDER = 264;
    internal const int VP9_SET_SKIP_LOOP_FILTER = 265;
    internal const int VP9_DECODE_SVC_SPATIAL_LAYER = 266;
    internal const int VPXD_GET_LAST_QUANTIZER = 267;
    internal const int VP9D_SET_ROW_MT = 268;
    internal const int VP9D_SET_LOOP_FILTER_OPT = 269;
    internal const int VP8_DECODER_CTRL_ID_MAX = 270;

    /** Decrypt n bytes of data from input -> output, using the decrypt_state
     *  passed in VPXD_SET_DECRYPTOR.
     */

    /*!\brief Structure to hold decryption state
     *
     * Defines a structure to hold the decryption state and access function.
     */

    /*!\cond */
    /*!\brief VP8 decoder control function parameter type
     *
     * Defines the data types that VP8D control functions take. Note that
     * additional common controls are defined in vp8.h
     *
     */

    // VPX_CTRL_USE_TYPE(...) declarations (typed vpx_codec_control_ wrappers per
    // control id) are not ported; callers use vpx_codec_control_(ctx, id, (nint)arg).
}

internal unsafe struct vpx_decrypt_init
{
    public vpx_decrypt_cb decrypt_cb;
    public void* decrypt_state;
}
