//-----------------------------------------------------------------------------
// Filename: vp8cx.cs
//
// Description: Port of:
//  - vpx/vp8cx.h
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

internal static unsafe partial class vp8cx
{
    // ---- vp8cx.h ----

    /*!\defgroup vp8_encoder WebM VP8/VP9 Encoder
     * \ingroup vp8
     *
     * @{
     */

    /*!\file
     * \brief Provides definitions for using VP8 or VP9 encoder algorithm within the
     *        vpx Codec Interface.
     */

    /*!\name Algorithm interface for VP8
     *
     * This interface provides the capability to encode raw VP8 streams.
     * @{
     */

    /*!\brief A single instance of the VP8 encoder.
     *\deprecated This access mechanism is provided for backwards compatibility;
     * prefer vpx_codec_vp8_cx().
     */

    /*!\brief The interface to the VP8 encoder.
     */
    /*!@} - end algorithm interface member group*/

    /*!\name Algorithm interface for VP9
     *
     * This interface provides the capability to encode raw VP9 streams.
     * @{
     */

    /*!\brief A single instance of the VP9 encoder.
     *\deprecated This access mechanism is provided for backwards compatibility;
     * prefer vpx_codec_vp9_cx().
     */

    /*!\brief The interface to the VP9 encoder.
     */
    /*!@} - end algorithm interface member group*/

    /*
     * Algorithm Flags
     */

    /*!\brief Don't reference the last frame
     *
     * When this flag is set, the encoder will not use the last frame as a
     * predictor. When not set, the encoder will choose whether to use the
     * last frame or not automatically.
     */
    internal const int VP8_EFLAG_NO_REF_LAST = (1 << 16);

    /*!\brief Don't reference the golden frame
     *
     * When this flag is set, the encoder will not use the golden frame as a
     * predictor. When not set, the encoder will choose whether to use the
     * golden frame or not automatically.
     */
    internal const int VP8_EFLAG_NO_REF_GF = (1 << 17);

    /*!\brief Don't reference the alternate reference frame
     *
     * When this flag is set, the encoder will not use the alt ref frame as a
     * predictor. When not set, the encoder will choose whether to use the
     * alt ref frame or not automatically.
     */
    internal const int VP8_EFLAG_NO_REF_ARF = (1 << 21);

    /*!\brief Don't update the last frame
     *
     * When this flag is set, the encoder will not update the last frame with
     * the contents of the current frame.
     */
    internal const int VP8_EFLAG_NO_UPD_LAST = (1 << 18);

    /*!\brief Don't update the golden frame
     *
     * When this flag is set, the encoder will not update the golden frame with
     * the contents of the current frame.
     */
    internal const int VP8_EFLAG_NO_UPD_GF = (1 << 22);

    /*!\brief Don't update the alternate reference frame
     *
     * When this flag is set, the encoder will not update the alt ref frame with
     * the contents of the current frame.
     */
    internal const int VP8_EFLAG_NO_UPD_ARF = (1 << 23);

    /*!\brief Force golden frame update
     *
     * When this flag is set, the encoder copy the contents of the current frame
     * to the golden frame buffer.
     */
    internal const int VP8_EFLAG_FORCE_GF = (1 << 19);

    /*!\brief Force alternate reference frame update
     *
     * When this flag is set, the encoder copy the contents of the current frame
     * to the alternate reference frame buffer.
     */
    internal const int VP8_EFLAG_FORCE_ARF = (1 << 24);

    /*!\brief Disable entropy update
     *
     * When this flag is set, the encoder will not update its internal entropy
     * model based on the entropy of this frame.
     */
    internal const int VP8_EFLAG_NO_UPD_ENTROPY = (1 << 20);

    /*!\brief VPx encoder control functions
     *
     * This set of macros define the control functions available for VPx
     * encoder interface.
     *
     * \sa #vpx_codec_control
     */
    // enum vp8e_enc_control_id
    internal const int VP8E_SET_ROI_MAP = 8;
    internal const int VP8E_SET_ACTIVEMAP = 9;
    internal const int VP8E_SET_SCALEMODE = 11;
    internal const int VP8E_SET_CPUUSED = 13;
    internal const int VP8E_SET_ENABLEAUTOALTREF = 14;
    internal const int VP8E_SET_NOISE_SENSITIVITY = 15;
    internal const int VP8E_SET_SHARPNESS = 16;
    internal const int VP8E_SET_STATIC_THRESHOLD = 17;
    internal const int VP8E_SET_TOKEN_PARTITIONS = 18;
    internal const int VP8E_GET_LAST_QUANTIZER = 19;
    internal const int VP8E_GET_LAST_QUANTIZER_64 = 20;
    internal const int VP8E_SET_ARNR_MAXFRAMES = 21;
    internal const int VP8E_SET_ARNR_STRENGTH = 22;
    internal const int VP8E_SET_ARNR_TYPE = 23;
    internal const int VP8E_SET_TUNING = 24;
    internal const int VP8E_SET_CQ_LEVEL = 25;
    internal const int VP8E_SET_MAX_INTRA_BITRATE_PCT = 26;
    internal const int VP8E_SET_FRAME_FLAGS = 27;
    internal const int VP9E_SET_MAX_INTER_BITRATE_PCT = 28;
    internal const int VP9E_SET_GF_CBR_BOOST_PCT = 29;
    internal const int VP8E_SET_TEMPORAL_LAYER_ID = 30;
    internal const int VP8E_SET_SCREEN_CONTENT_MODE = 31;
    internal const int VP9E_SET_LOSSLESS = 32;
    internal const int VP9E_SET_TILE_COLUMNS = 33;
    internal const int VP9E_SET_TILE_ROWS = 34;
    internal const int VP9E_SET_FRAME_PARALLEL_DECODING = 35;
    internal const int VP9E_SET_AQ_MODE = 36;
    internal const int VP9E_SET_FRAME_PERIODIC_BOOST = 37;
    internal const int VP9E_SET_NOISE_SENSITIVITY = 38;
    internal const int VP9E_SET_SVC = 39;
    internal const int VP9E_SET_ROI_MAP = 40;
    internal const int VP9E_SET_SVC_PARAMETERS = 41;
    internal const int VP9E_SET_SVC_LAYER_ID = 42;
    internal const int VP9E_SET_TUNE_CONTENT = 43;
    internal const int VP9E_GET_SVC_LAYER_ID = 44;
    internal const int VP9E_REGISTER_CX_CALLBACK = 45;
    internal const int VP9E_SET_COLOR_SPACE = 46;
    internal const int VP9E_SET_MIN_GF_INTERVAL = 48;
    internal const int VP9E_SET_MAX_GF_INTERVAL = 49;
    internal const int VP9E_GET_ACTIVEMAP = 50;
    internal const int VP9E_SET_COLOR_RANGE = 51;
    internal const int VP9E_SET_SVC_REF_FRAME_CONFIG = 52;
    internal const int VP9E_SET_RENDER_SIZE = 53;
    internal const int VP9E_SET_TARGET_LEVEL = 54;
    internal const int VP9E_SET_ROW_MT = 55;
    internal const int VP9E_GET_LEVEL = 56;
    internal const int VP9E_SET_ALT_REF_AQ = 57;
    internal const int VP8E_SET_GF_CBR_BOOST_PCT = 58;
    internal const int VP9E_ENABLE_MOTION_VECTOR_UNIT_TEST = 59;
    internal const int VP9E_SET_SVC_INTER_LAYER_PRED = 60;
    internal const int VP9E_SET_SVC_FRAME_DROP_LAYER = 61;
    internal const int VP9E_GET_SVC_REF_FRAME_CONFIG = 62;
    internal const int VP9E_SET_SVC_GF_TEMPORAL_REF = 63;
    internal const int VP9E_SET_SVC_SPATIAL_LAYER_SYNC = 64;
    internal const int VP9E_SET_TPL = 65;
    internal const int VP9E_SET_POSTENCODE_DROP = 66;
    internal const int VP9E_SET_DELTA_Q_UV = 67;
    internal const int VP9E_SET_DISABLE_OVERSHOOT_MAXQ_CBR = 68;
    internal const int VP9E_SET_DISABLE_LOOPFILTER = 69;
    internal const int VP9E_SET_EXTERNAL_RATE_CONTROL = 70;
    internal const int VP9E_SET_RTC_EXTERNAL_RATECTRL = 71;
    internal const int VP9E_GET_LOOPFILTER_LEVEL = 72;
    internal const int VP9E_GET_LAST_QUANTIZER_SVC_LAYERS = 73;
    internal const int VP8E_SET_RTC_EXTERNAL_RATECTRL = 74;
    internal const int VP9E_SET_QUANTIZER_ONE_PASS = 75;
    internal const int VP9E_SET_KEY_FRAME_FILTERING = 76;

    /*!\brief vpx 1-D scaling mode
     *
     * This set of constants define 1-D vpx scaling modes
     */
    // enum VPX_SCALING_MODE
    internal const int VP8E_NORMAL = 0;
    internal const int VP8E_FOURFIVE = 1;
    internal const int VP8E_THREEFIVE = 2;
    internal const int VP8E_ONETWO = 3;

    /*!\brief Temporal layering mode enum for VP9 SVC.
     *
     * This set of macros define the different temporal layering modes.
     * Supported codecs: VP9 (in SVC mode)
     *
     */
    // enum VP9E_TEMPORAL_LAYERING_MODE
    internal const int VP9E_TEMPORAL_LAYERING_MODE_NOLAYERING = 0;
    internal const int VP9E_TEMPORAL_LAYERING_MODE_BYPASS = 1;
    internal const int VP9E_TEMPORAL_LAYERING_MODE_0101 = 2;
    internal const int VP9E_TEMPORAL_LAYERING_MODE_0212 = 3;

    /*!\brief  vpx region of interest map
     *
     * These defines the data structures for the region of interest map
     *
     */


    /*!\brief  vpx active region map
     *
     * These defines the data structures for active region map
     *
     */


    /*!\brief  vpx image scaling mode
     *
     * This defines the data structure for image scaling mode
     *
     */

    /*!\brief VP8 token partition mode
     *
     * This defines VP8 partitioning mode for compressed data, i.e., the number of
     * sub-streams in the bitstream. Used for parallelized decoding.
     *
     */

    // enum vp8e_token_partitions
    internal const int VP8_ONE_TOKENPARTITION = 0;
    internal const int VP8_TWO_TOKENPARTITION = 1;
    internal const int VP8_FOUR_TOKENPARTITION = 2;
    internal const int VP8_EIGHT_TOKENPARTITION = 3;

    /*!brief VP9 encoder content type */
    // enum vp9e_tune_content
    internal const int VP9E_CONTENT_DEFAULT = 0;
    internal const int VP9E_CONTENT_SCREEN = 1;
    internal const int VP9E_CONTENT_FILM = 2;
    internal const int VP9E_CONTENT_INVALID = 3;

    /*!\brief VP8 model tuning parameters
     *
     * Changes the encoder to tune for certain types of input material.
     *
     */
    // enum vp8e_tuning
    internal const int VP8_TUNE_PSNR = 0;
    internal const int VP8_TUNE_SSIM = 1;

    /*!\brief  vp9 svc layer parameters
     *
     * This defines the spatial and temporal layer id numbers for svc encoding.
     * This is used with the #VP9E_SET_SVC_LAYER_ID control to set the spatial and
     * temporal layer id for the current frame.
     *
     */

    /*!\brief vp9 svc frame flag parameters.
     *
     * This defines the frame flags and buffer indices for each spatial layer for
     * svc encoding.
     * This is used with the #VP9E_SET_SVC_REF_FRAME_CONFIG control to set frame
     * flags and buffer indices for each spatial layer for the current (super)frame.
     *
     */

    /*!\brief VP9 svc frame dropping mode.
     *
     * This defines the frame drop mode for SVC.
     *
     */
    // enum SVC_LAYER_DROP_MODE
    internal const int CONSTRAINED_LAYER_DROP = 0;
    internal const int LAYER_DROP = 1;
    internal const int FULL_SUPERFRAME_DROP = 2;
    internal const int CONSTRAINED_FROM_ABOVE_DROP = 3;

    /*!\brief vp9 svc frame dropping parameters.
     *
     * This defines the frame drop thresholds for each spatial layer, and
     * the frame dropping mode: 0 = layer based frame dropping (default),
     * 1 = constrained dropping where current layer drop forces all upper
     * spatial layers to drop.
     */

    /*!\brief vp9 svc spatial layer sync parameters.
     *
     * This defines the spatial layer sync flag, defined per spatial layer.
     *
     */

    /*!\cond */
    /*!\brief VP8 encoder control function parameter type
     *
     * Defines the data types that VP8E control functions take. Note that
     * additional common controls are defined in vp8.h
     *
     */

    // VPX_CTRL_USE_TYPE(...) declarations (typed vpx_codec_control_ wrappers per
    // control id) are not ported; callers use vpx_codec_control_(ctx, id, (nint)arg).

}

internal unsafe struct vpx_roi_map_t
{
    public uint8_t enabled;
    public byte* roi_map;
    public uint rows;
    public uint cols;
    public fixed int delta_q[8];
    public fixed int delta_lf[8];
    public fixed int skip[8];
    public fixed int ref_frame[8];
    public fixed uint static_threshold[4];
}

internal unsafe struct vpx_active_map_t
{
    public byte* active_map;
    public uint rows;
    public uint cols;
}

internal unsafe struct vpx_scaling_mode_t
{
    public VPX_SCALING_MODE h_scaling_mode;
    public VPX_SCALING_MODE v_scaling_mode;
}

internal unsafe struct vpx_svc_layer_id_t
{
    public int spatial_layer_id;
    public int temporal_layer_id;
    public fixed int temporal_layer_id_per_spatial[VPX_SS_MAX_LAYERS];
}

internal unsafe struct vpx_svc_ref_frame_config_t
{
    public fixed int lst_fb_idx[VPX_SS_MAX_LAYERS];
    public fixed int gld_fb_idx[VPX_SS_MAX_LAYERS];
    public fixed int alt_fb_idx[VPX_SS_MAX_LAYERS];
    public fixed int update_buffer_slot[VPX_SS_MAX_LAYERS];
    public fixed int update_last[VPX_SS_MAX_LAYERS];
    public fixed int update_golden[VPX_SS_MAX_LAYERS];
    public fixed int update_alt_ref[VPX_SS_MAX_LAYERS];
    public fixed int reference_last[VPX_SS_MAX_LAYERS];
    public fixed int reference_golden[VPX_SS_MAX_LAYERS];
    public fixed int reference_alt_ref[VPX_SS_MAX_LAYERS];
    public fixed int64_t duration[VPX_SS_MAX_LAYERS];
}

internal unsafe struct vpx_svc_frame_drop_t
{
    public fixed int framedrop_thresh[VPX_SS_MAX_LAYERS];
    public SVC_LAYER_DROP_MODE framedrop_mode;
    public int max_consec_drop;
}

internal unsafe struct vpx_svc_spatial_layer_sync_t
{
    public fixed int spatial_layer_sync[VPX_SS_MAX_LAYERS];
    public int base_layer_intra_only;
}
