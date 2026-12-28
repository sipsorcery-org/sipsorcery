//-----------------------------------------------------------------------------
// Filename: aom.cs
//
// Description: Port of:
//  - aom/aom.h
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

internal static unsafe partial class aom_h
{
    // ---- aom.h ----

    /*!\defgroup aom AOM
     * \ingroup codecs
     * AOM is aom's newest video compression algorithm that uses motion
     * compensated prediction, Discrete Cosine Transform (DCT) coding of the
     * prediction error signal and context dependent entropy coding techniques
     * based on arithmetic principles. It features:
     *  - YUV 4:2:0 image format
     *  - Macro-block based coding (16x16 luma plus two 8x8 chroma)
     *  - 1/4 (1/8) pixel accuracy motion compensated prediction
     *  - 4x4 DCT transform
     *  - 128 level linear quantizer
     *  - In loop deblocking filter
     *  - Context-based entropy coding
     *
     * @{
     */
    /*!\file
     * \brief Provides controls common to both the AOM encoder and decoder.
     */

    /*!\brief Control functions
     *
     * The set of macros define the control functions of AOM interface
     * The range for common control IDs is 230-255(max).
     */
    // enum aom_com_control_id
    internal const int AV1_GET_REFERENCE = 230;
    internal const int AV1_SET_REFERENCE = 231;
    internal const int AV1_COPY_REFERENCE = 232;
    internal const int AV1_GET_NEW_FRAME_IMAGE = 233;
    internal const int AV1_COPY_NEW_FRAME_IMAGE = 234;
    internal const int AOM_DECODER_CTRL_ID_START = 256;

    /*!\brief AV1 specific reference frame data struct
     *
     * Define the data struct to access av1 reference frames.
     */

    /*!\cond */
    /*!\brief aom decoder control function parameter type
     *
     * Defines the data type for each of AOM decoder control function requires.
     *
     * \note For each control ID "X", a macro-define of
     * AOM_CTRL_X is provided. It is used at compile time to determine
     * if the control ID is supported by the libaom library available,
     * when the libaom version cannot be controlled.
     */
    // AOM_CTRL_USE_TYPE(...) declarations (typed aom_codec_control wrappers per control id)
    // are not ported; callers use aom_codec_control(ctx, id, (nint)arg).
}

internal unsafe struct av1_ref_frame_t
{
    public int idx;
    public int use_external_ref;
    public aom_image_t img;
}
