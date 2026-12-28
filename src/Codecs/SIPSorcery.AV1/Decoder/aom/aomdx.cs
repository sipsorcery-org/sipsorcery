//-----------------------------------------------------------------------------
// Filename: aomdx.cs
//
// Description: Port of:
//  - aom/aomdx.h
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

internal static unsafe partial class aomdx
{
    // ---- aomdx.h ----

    /*!\defgroup aom_decoder AOMedia AOM/AV1 Decoder
     * \ingroup aom
     *
     * @{
     */
    /*!\file
     * \brief Provides definitions for using AOM or AV1 within the aom Decoder
     *        interface.
     */

    /* Include controls common to both the encoder and decoder */

    /*!\name Algorithm interface for AV1
     *
     * This interface provides the capability to decode AV1 streams.
     * @{
     */

    /*!\brief A single instance of the AV1 decoder.
     *\deprecated This access mechanism is provided for backwards compatibility;
     * prefer aom_codec_av1_dx().
     */
    /*!\brief The interface to the AV1 decoder.
     */

    /*!@} - end algorithm interface member group */

    /** Data structure that stores bit accounting for debug
     */

    /** Callback that inspects decoder frame data.
     */

    /*!\brief Structure to hold inspection callback and context.
     *
     * Defines a structure to hold the inspection callback function and calling
     * context.
     */

    /*!\brief Structure to collect a buffer index when inspecting.
     *
     * Defines a structure to hold the buffer and return an index
     * when calling decode from inspect. This enables us to decode
     * non showable sub frames.
     */

    /*!\brief Structure to hold a tile's start address and size in the bitstream.
     *
     * Defines a structure to hold a tile's start address and size in the bitstream.
     */

    /*!\brief Max number of tile columns
     *
     * This is the limit of number of tile columns allowed within a frame.
     *
     * Currently same as "MAX_TILE_COLS" in AV1, the maximum that AV1 supports.
     *
     */
    internal const int AOM_MAX_TILE_COLS = 64;
    /*!\brief Max number of tile rows
     *
     * This is the limit of number of tile rows allowed within a frame.
     *
     * Currently same as "MAX_TILE_ROWS" in AV1, the maximum that AV1 supports.
     *
     */
    internal const int AOM_MAX_TILE_ROWS = 64;

    /*!\brief Structure to hold information about tiles in a frame.
     *
     * Defines a structure to hold a frame's tile information, namely
     * number of tile columns, number of tile_rows, and the width and
     * height of each tile.
     */

    /*!\brief Structure to hold information about still image coding.
     *
     * Defines a structure to hold a information regarding still picture
     * and its header type.
     */

    /*!\brief Structure to hold information about S_FRAME.
     *
     * Defines a structure to hold a information regarding S_FRAME
     * and its position.
     */

    /*!\brief Structure to hold information about screen content tools.
     *
     * Defines a structure to hold information about screen content
     * tools, namely: allow_screen_content_tools, allow_intrabc, and
     * force_integer_mv.
     */

    /*!\brief Structure to hold the external reference frame pointer.
     *
     * Define a structure to hold the external reference frame pointer.
     */

    /*!\enum aom_dec_control_id
     * \brief AOM decoder control functions
     *
     * This set of macros define the control functions available for the AOM
     * decoder interface.
     * The range for decoder control ID is >= 256.
     *
     * \sa #aom_codec_control(aom_codec_ctx_t *ctx, int ctrl_id, ...)
     */
    // enum aom_dec_control_id
    internal const int AOMD_GET_LAST_REF_UPDATES = AOM_DECODER_CTRL_ID_START;
    internal const int AOMD_GET_FRAME_CORRUPTED = 257;
    internal const int AOMD_GET_LAST_REF_USED = 258;
    internal const int AV1D_GET_FRAME_SIZE = 259;
    internal const int AV1D_GET_DISPLAY_SIZE = 260;
    internal const int AV1D_GET_BIT_DEPTH = 261;
    internal const int AV1D_GET_IMG_FORMAT = 262;
    internal const int AV1D_GET_TILE_SIZE = 263;
    internal const int AV1D_GET_TILE_COUNT = 264;
    internal const int AV1_SET_BYTE_ALIGNMENT = 265;
    internal const int AV1_INVERT_TILE_DECODE_ORDER = 266;
    internal const int AV1_SET_SKIP_LOOP_FILTER = 267;
    internal const int AV1_GET_ACCOUNTING = 268;
    internal const int AOMD_GET_LAST_QUANTIZER = 269;
    internal const int AV1_SET_DECODE_TILE_ROW = 270;
    internal const int AV1_SET_DECODE_TILE_COL = 271;
    internal const int AV1_SET_TILE_MODE = 272;
    internal const int AV1D_GET_FRAME_HEADER_INFO = 273;
    internal const int AV1D_GET_TILE_DATA = 274;
    internal const int AV1D_SET_EXT_REF_PTR = 275;
    internal const int AV1D_EXT_TILE_DEBUG = 276;
    internal const int AV1D_SET_ROW_MT = 277;
    internal const int AV1D_SET_IS_ANNEXB = 278;
    internal const int AV1D_SET_OPERATING_POINT = 279;
    internal const int AV1D_SET_OUTPUT_ALL_LAYERS = 280;
    internal const int AV1_SET_INSPECTION_CALLBACK = 281;
    internal const int AV1D_SET_SKIP_FILM_GRAIN = 282;
    internal const int AOMD_GET_FWD_KF_PRESENT = 283;
    internal const int AOMD_GET_FRAME_FLAGS = 284;
    internal const int AOMD_GET_ALTREF_PRESENT = 285;
    internal const int AOMD_GET_TILE_INFO = 286;
    internal const int AOMD_GET_SCREEN_CONTENT_TOOLS_INFO = 287;
    internal const int AOMD_GET_STILL_PICTURE = 288;
    internal const int AOMD_GET_SB_SIZE = 289;
    internal const int AOMD_GET_SHOW_EXISTING_FRAME_FLAG = 290;
    internal const int AOMD_GET_S_FRAME_INFO = 291;
    internal const int AOMD_GET_SHOW_FRAME_FLAG = 292;
    internal const int AOMD_GET_BASE_Q_IDX = 293;
    internal const int AOMD_GET_ORDER_HINT = 294;
    internal const int AV1D_GET_MI_INFO = 295;
    internal const int AOMD_SET_FRAME_SIZE_LIMIT = 296;

    /*!\cond */
    /*!\brief AOM decoder control function parameter type
     *
     * Defines the data types that AOMD control functions take.
     *
     * \note Additional common controls are defined in aom.h.
     *
     * \note For each control ID "X", a macro-define of
     * AOM_CTRL_X is provided. It is used at compile time to determine
     * if the control ID is supported by the libaom library available,
     * when the libaom version cannot be controlled.
     */
    // AOM_CTRL_USE_TYPE(...) declarations (typed aom_codec_control wrappers per control id)
    // are not ported; callers use aom_codec_control(ctx, id, (nint)arg).
}

internal unsafe struct aom_inspect_init
{
    public aom_inspect_cb inspect_cb;
    public void* inspect_ctx;
}

internal unsafe struct Av1DecodeReturn
{
    public byte* buf;
    public int idx;
    public int show_existing;
}

internal unsafe struct aom_tile_data
{
    public size_t coded_tile_data_size;
    public void* coded_tile_data;
    public size_t extra_size;
}

internal unsafe struct aom_tile_info
{
    public int tile_columns;
    public int tile_rows;
    public fixed int tile_widths[AOM_MAX_TILE_COLS];
    public fixed int tile_heights[AOM_MAX_TILE_ROWS];
    public int num_tile_groups;
}

internal unsafe struct aom_still_picture_info
{
    public int is_still_picture;
    public int is_reduced_still_picture_hdr;
}

internal unsafe struct aom_s_frame_info
{
    public int is_s_frame;
    public int is_s_frame_at_altref;
}

internal unsafe struct aom_screen_content_tools_info
{
    public int allow_screen_content_tools;
    public int allow_intrabc;
    public int force_integer_mv;
}

internal unsafe struct av1_ext_ref_frame_t
{
    public aom_image_t* img;
    public int num;
}
