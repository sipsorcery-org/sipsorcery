//-----------------------------------------------------------------------------
// Filename: vp8.cs
//
// Description: Port of:
//  - vpx/vp8.h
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

internal static unsafe partial class vp8
{
    // ---- vp8.h ----

    /*!\defgroup vp8 VP8
     * \ingroup codecs
     * VP8 is a video compression algorithm that uses motion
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
     * \brief Provides controls common to both the VP8 encoder and decoder.
     */

    /*!\brief Control functions
     *
     * The set of macros define the control functions of VP8 interface
     */
    // enum vp8_com_control_id
    internal const int VP8_SET_REFERENCE = 1;
    internal const int VP8_COPY_REFERENCE = 2;
    internal const int VP8_SET_POSTPROC = 3;
    internal const int VP9_GET_REFERENCE = 128;
    internal const int VP8_COMMON_CTRL_ID_MAX = 129;
    internal const int VP8_DECODER_CTRL_ID_START = 256;

    /*!\brief post process flags
     *
     * The set of macros define VP8 decoder post processing flags
     */
    // enum vp8_postproc_level
    internal const int VP8_NOFILTERING = 0;
    internal const int VP8_DEBLOCK = 1<<0;
    internal const int VP8_DEMACROBLOCK = 1<<1;
    internal const int VP8_ADDNOISE = 1<<2;
    internal const int VP8_MFQE = 1<<3;

    /*!\brief post process flags
     *
     * This define a structure that describe the post processing settings. For
     * the best objective measure (using the PSNR metric) set post_proc_flag
     * to VP8_DEBLOCK and deblocking_level to 1.
     */


    /*!\brief reference frame type
     *
     * The set of macros define the type of VP8 reference frames
     */
    // enum vpx_ref_frame_type_t
    internal const int VP8_LAST_FRAME = 1;
    internal const int VP8_GOLD_FRAME = 2;
    internal const int VP8_ALTR_FRAME = 4;

    /*!\brief reference frame data struct
     *
     * Define the data struct to access vp8 reference frames.
     */

    /*!\brief VP9 specific reference frame data struct
     *
     * Define the data struct to access vp9 reference frames.
     */

    /*!\cond */
    /*!\brief vp8 decoder control function parameter type
     *
     * defines the data type for each of VP8 decoder control function requires
     */
    // VPX_CTRL_USE_TYPE(...) declarations (typed vpx_codec_control_ wrappers per
    // control id) are not ported; callers use vpx_codec_control_(ctx, id, (nint)arg).
}

internal unsafe struct vp8_postproc_cfg_t
{
    public int post_proc_flag;
    public int deblocking_level;
    public int noise_level;
}

internal unsafe struct vpx_ref_frame_t
{
    public vpx_ref_frame_type_t frame_type;
    public vpx_image_t img;
}

internal unsafe struct vp9_ref_frame_t
{
    public int idx;
    public vpx_image_t img;
}
