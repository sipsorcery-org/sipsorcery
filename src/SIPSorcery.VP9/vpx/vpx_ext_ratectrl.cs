//-----------------------------------------------------------------------------
// Filename: vpx_ext_ratectrl.cs
//
// Description: Port of:
//  - vpx/vpx_ext_ratectrl.h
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
 *  Copyright (c) 2020 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vpx_ext_ratectrl
{
    // ---- vpx_ext_ratectrl.h ----

    /*!\file
     * \brief Defines structs and callbacks needed for external rate control.
     *
     */

    /*!\brief Current ABI version number
     *
     * \internal
     * If this file is altered in any way that changes the ABI, this value
     * must be bumped. Examples include, but are not limited to, changing
     * types, removing or reassigning enums, adding/removing/rearranging
     * fields to structures.
     */
    internal const int VPX_EXT_RATECTRL_ABI_VERSION = (6 + VPX_TPL_ABI_VERSION);

    /*!\brief Corresponds to MAX_STATIC_GF_GROUP_LENGTH defined in vp9_ratectrl.h
     */
    internal const int VPX_RC_MAX_STATIC_GF_GROUP_LENGTH = 250;

    /*!\brief Max number of ref frames returned by the external RC.
     *
     * Corresponds to MAX_REF_FRAMES defined in vp9_blockd.h.
     */
    internal const int VPX_RC_MAX_REF_FRAMES = 4;

    /*!\brief The type of the external rate control.
     *
     * This controls what encoder parameters are determined by the external rate
     * control.
     */
    // enum vpx_rc_type_t
    internal const int VPX_RC_NONE = 0;
    internal const int VPX_RC_QP = 1<<0;
    internal const int VPX_RC_GOP = 1<<1;
    internal const int VPX_RC_RDMULT = 1<<2;
    internal const int VPX_RC_GOP_QP = VPX_RC_QP|VPX_RC_GOP;
    internal const int VPX_RC_GOP_QP_RDMULT = VPX_RC_QP|VPX_RC_GOP|VPX_RC_RDMULT;

    /*!\brief The rate control mode for the external rate control model.
     */
    // enum vpx_ext_rc_mode_t
    internal const int VPX_RC_QMODE = 0;
    internal const int VPX_RC_VBR = 1;
    internal const int VPX_RC_CQ = 2;

    /*!\brief Corresponds to FRAME_UPDATE_TYPE defined in vp9_firstpass.h.
     */
    // enum vpx_rc_frame_update_type_t
    internal const int VPX_RC_INVALID_UPDATE_TYPE = -1;
    internal const int VPX_RC_KF_UPDATE = 0;
    internal const int VPX_RC_LF_UPDATE = 1;
    internal const int VPX_RC_GF_UPDATE = 2;
    internal const int VPX_RC_ARF_UPDATE = 3;
    internal const int VPX_RC_OVERLAY_UPDATE = 4;
    internal const int VPX_RC_MID_OVERLAY_UPDATE = 5;
    internal const int VPX_RC_USE_BUF_FRAME = 6;

    /*!\brief Name for the ref frames returned by the external RC.
     *
     * Corresponds to the ref frames defined in vp9_blockd.h.
     */
    // enum vpx_rc_ref_name_t
    internal const int VPX_RC_INVALID_REF_FRAME = -1;
    internal const int VPX_RC_INTRA_FRAME = 0;
    internal const int VPX_RC_LAST_FRAME = 1;
    internal const int VPX_RC_GOLDEN_FRAME = 2;
    internal const int VPX_RC_ALTREF_FRAME = 3;

    /*!\brief Abstract rate control model handler
     *
     * The encoder will receive the model handler from
     * vpx_rc_funcs_t::create_model().
     */

    /*!\brief A reserved value for the q index.
     * If the external rate control model returns this value,
     * the encoder will use the default q selected by libvpx's rate control
     * system.
     */
    internal const int VPX_DEFAULT_Q = -1;

    /*!\brief A reserved value for the rdmult.
     * If the external rate control model returns this value,
     * the encoder will use the default rdmult selected by libvpx's rate control
     * system.
     */
    internal const int VPX_DEFAULT_RDMULT = -1;

    /*!\brief Superblock quantization parameters
     * Store the superblock quantiztaion parameters
     */

    /*!\brief Encode frame decision made by the external rate control model
     *
     * The encoder will receive the decision from the external rate control model
     * through vpx_rc_funcs_t::get_encodeframe_decision().
     */

    /*!\brief Information for the frame to be encoded.
     *
     * The encoder will send the information to external rate control model through
     * vpx_rc_funcs_t::get_encodeframe_decision().
     *
     */

    /*!\brief Frame coding result
     *
     * The encoder will send the result to the external rate control model through
     * vpx_rc_funcs_t::update_encodeframe_result().
     */

    /*!\brief Status returned by rate control callback functions.
     */
    // enum vpx_rc_status_t
    internal const int VPX_RC_OK = 0;
    internal const int VPX_RC_ERROR = 1;

    /*!\brief First pass frame stats
     * This is a mirror of vp9's FIRSTPASS_STATS except that spatial_layer_id is
     * omitted
     */

    /*!\brief Collection of first pass frame stats
     */

    /*!\brief Encode config sent to external rate control model
     */

    /*!\brief Control what ref frame to use and its index.
     */

    /*!\brief The decision made by the external rate control model to set the
     * group of picture.
     */

    /*!\brief The decision made by the external rate control model to set the
     * key frame location and the show frame count in the key frame group
     */

    /*!\brief Create an external rate control model callback prototype
     *
     * This callback is invoked by the encoder to create an external rate control
     * model.
     *
     * \param[in]  priv                Callback's private data
     * \param[in]  ratectrl_config     Pointer to vpx_rc_config_t
     * \param[out] rate_ctrl_model_ptr Pointer to vpx_rc_model_t
     */

    /*!\brief Send first pass stats to the external rate control model callback
     * prototype
     *
     * This callback is invoked by the encoder to send first pass stats to the
     * external rate control model.
     *
     * \param[in]  rate_ctrl_model    rate control model
     * \param[in]  first_pass_stats   first pass stats
     */

    /*!\brief Send TPL stats for the current GOP to the external rate control model
     * callback prototype
     *
     * This callback is invoked by the encoder to send TPL stats for the GOP to the
     * external rate control model.
     *
     * \param[in]  rate_ctrl_model  rate control model
     * \param[in]  tpl_gop_stats    TPL stats for current GOP
     */

    /*!\brief Receive encode frame decision callback prototype
     *
     * This callback is invoked by the encoder to receive encode frame decision from
     * the external rate control model.
     *
     * \param[in]  rate_ctrl_model    rate control model
     * \param[in]  frame_gop_index    index of the frame in current gop
     * \param[out] frame_decision     encode decision of the coding frame
     */

    /*!\brief Update encode frame result callback prototype
     *
     * This callback is invoked by the encoder to update encode frame result to the
     * external rate control model.
     *
     * \param[in]  rate_ctrl_model     rate control model
     * \param[out] encode_frame_result encode result of the coding frame
     */

    /*!\brief Get the key frame decision from the external rate control model.
     *
     * This callback is invoked by the encoder to get key frame decision from
     * the external rate control model.
     *
     * \param[in]  rate_ctrl_model    rate control model
     * \param[out] key_frame_decision key frame decision from the model
     */

    /*!\brief Get the GOP structure from the external rate control model.
     *
     * This callback is invoked by the encoder to get GOP decisions from
     * the external rate control model.
     *
     * \param[in]  rate_ctrl_model  rate control model
     * \param[out] gop_decision     GOP decision from the model
     */

    /*!\brief Get the frame rdmult from the external rate control model.
     *
     * This callback is invoked by the encoder to get rdmult from
     * the external rate control model.
     *
     * \param[in]  rate_ctrl_model  rate control model
     * \param[in]  frame_info       information collected from the encoder
     * \param[out] rdmult           frame rate-distortion multiplier from the model
     */

    /*!\brief Delete the external rate control model callback prototype
     *
     * This callback is invoked by the encoder to delete the external rate control
     * model.
     *
     * \param[in]  rate_ctrl_model     rate control model
     */

    /*!\brief Callback function set for external rate control.
     *
     * The user can enable external rate control by registering
     * a set of callback functions with the codec control flag
     * #VP9E_SET_EXTERNAL_RATE_CONTROL.
     */

}

internal unsafe struct sb_params
{
    public int q_index;
    public int rdmult;
}

internal unsafe struct vpx_rc_encodeframe_decision_t
{
    public int q_index;
    public int rdmult;
    public int delta_q_uv;
    public sb_params* sb_params_list;
}

internal unsafe struct vpx_rc_encodeframe_info_t
{
    public int frame_type;
    public int show_index;
    public int coding_index;
    public int gop_index;
    public fixed int ref_frame_coding_indexes[3];
    public fixed int ref_frame_valid_list[3];
    public int gop_size;
    public int use_alt_ref;
}

internal unsafe struct vpx_rc_encodeframe_result_t
{
    public int64_t bit_count;
    public int actual_encoding_qindex;
}

internal unsafe struct vpx_rc_frame_stats_t
{
    public double frame;
    public double weight;
    public double intra_error;
    public double coded_error;
    public double sr_coded_error;
    public double frame_noise_energy;
    public double pcnt_inter;
    public double pcnt_motion;
    public double pcnt_second_ref;
    public double pcnt_neutral;
    public double pcnt_intra_low;
    public double pcnt_intra_high;
    public double intra_skip_pct;
    public double intra_smooth_pct;
    public double inactive_zone_rows;
    public double inactive_zone_cols;
    public double MVr;
    public double mvr_abs;
    public double MVc;
    public double mvc_abs;
    public double MVrv;
    public double MVcv;
    public double mv_in_out_count;
    public double duration;
    public double count;
    public double new_mv_count;
}

internal unsafe struct vpx_rc_firstpass_stats_t
{
    public vpx_rc_frame_stats_t* frame_stats;
    public int num_frames;
}

internal unsafe struct vpx_rc_config_t
{
    public int frame_width;
    public int frame_height;
    public int show_frame_count;
    public int max_gf_interval;
    public int min_gf_interval;
    public int target_bitrate_kbps;
    public int frame_rate_num;
    public int frame_rate_den;
    public vpx_ext_rc_mode_t rc_mode;
    public int overshoot_percent;
    public int undershoot_percent;
    public int min_base_q_index;
    public int max_base_q_index;
    public int base_qp;
}

internal unsafe struct vpx_rc_ref_frame_t
{
    public fixed int index[VPX_RC_MAX_REF_FRAMES];
    public fixed vpx_rc_ref_name_t name[VPX_RC_MAX_REF_FRAMES];
}

internal unsafe struct vpx_rc_gop_decision_t
{
    public int gop_coding_frames;
    public int use_alt_ref;
    public int use_key_frame;
    public fixed vpx_rc_frame_update_type_t update_type[VPX_RC_MAX_STATIC_GF_GROUP_LENGTH + 2];
    public fixed int update_ref_index[VPX_RC_MAX_STATIC_GF_GROUP_LENGTH + 2];
    public A252<vpx_rc_ref_frame_t> ref_frame_list;
}

internal unsafe struct vpx_rc_key_frame_decision_t
{
    public int key_frame_show_index;
    public int key_frame_group_size;
}

internal unsafe struct vpx_rc_funcs_t
{
    public vpx_rc_type_t rc_type;
    public vpx_rc_create_model_cb_fn_t create_model;
    public vpx_rc_send_firstpass_stats_cb_fn_t send_firstpass_stats;
    public vpx_rc_send_tpl_gop_stats_cb_fn_t send_tpl_gop_stats;
    public vpx_rc_get_encodeframe_decision_cb_fn_t get_encodeframe_decision;
    public vpx_rc_update_encodeframe_result_cb_fn_t update_encodeframe_result;
    public vpx_rc_get_key_frame_decision_cb_fn_t get_key_frame_decision;
    public vpx_rc_get_gop_decision_cb_fn_t get_gop_decision;
    public vpx_rc_get_frame_rdmult_cb_fn_t get_frame_rdmult;
    public vpx_rc_delete_model_cb_fn_t delete_model;
    public byte* rate_ctrl_log_path;
    public void* priv;
}
