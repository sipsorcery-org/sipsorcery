//-----------------------------------------------------------------------------
// Filename: enums.cs
//
// Description: Port of:
//  - av1/common/enums.h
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

internal static unsafe partial class enums
{
    // ---- enums.h ----

    /*! @file */

    /*!\cond */

    // Max superblock size
    internal const int MAX_SB_SIZE_LOG2 = 7;
    internal const int MAX_SB_SIZE = (1 << MAX_SB_SIZE_LOG2);
    internal const int MAX_SB_SQUARE = (MAX_SB_SIZE * MAX_SB_SIZE);

    // Min superblock size
    internal const int MIN_SB_SIZE_LOG2 = 6;

    // Pixels per Mode Info (MI) unit
    internal const int MI_SIZE_LOG2 = 2;
    internal const int MI_SIZE = (1 << MI_SIZE_LOG2);

    // MI-units per max superblock (MI Block - MIB)
    internal const int MAX_MIB_SIZE_LOG2 = (MAX_SB_SIZE_LOG2 - MI_SIZE_LOG2);
    internal const int MAX_MIB_SIZE = (1 << MAX_MIB_SIZE_LOG2);

    // MI-units per min superblock
    internal const int MIN_MIB_SIZE_LOG2 = (MIN_SB_SIZE_LOG2 - MI_SIZE_LOG2);

    // Mask to extract MI offset within max MIB
    internal const int MAX_MIB_MASK = (MAX_MIB_SIZE - 1);

    // Maximum number of tile rows and tile columns
    internal const int MAX_TILE_ROWS = 64;
    internal const int MAX_TILE_COLS = 64;

    internal const int MAX_VARTX_DEPTH = 2;

    internal const int MI_SIZE_64X64 = (64 >> MI_SIZE_LOG2);
    internal const int MI_SIZE_128X128 = (128 >> MI_SIZE_LOG2);

    internal const int MAX_PALETTE_SQUARE = (64 * 64);
    // Maximum number of colors in a palette.
    internal const int PALETTE_MAX_SIZE = 8;
    // Minimum number of colors in a palette.
    internal const int PALETTE_MIN_SIZE = 2;

    internal const int FRAME_OFFSET_BITS = 5;
    internal const int MAX_FRAME_DISTANCE = ((1 << FRAME_OFFSET_BITS) - 1);

    // 4 frame filter levels: y plane vertical, y plane horizontal,
    // u plane, and v plane
    internal const int FRAME_LF_COUNT = 4;
    internal const int DEFAULT_DELTA_LF_MULTI = 0;
    internal const int MAX_MODE_LF_DELTAS = 2;

    internal const int DIST_PRECISION_BITS = 4;
    internal const int DIST_PRECISION = (1 << DIST_PRECISION_BITS);

    internal const int PROFILE_BITS = 3;
    // The following three profiles are currently defined.
    // Profile 0.  8-bit and 10-bit 4:2:0 and 4:0:0 only.
    // Profile 1.  8-bit and 10-bit 4:4:4
    // Profile 2.  8-bit and 10-bit 4:2:2
    //            12-bit  4:0:0, 4:2:2 and 4:4:4
    // Since we have three bits for the profiles, it can be extended later.
    // enum (anonymous)
    internal const int PROFILE_0 = 0;
    internal const int PROFILE_1 = 1;
    internal const int PROFILE_2 = 2;
    internal const int MAX_PROFILES = 3;

    internal const int OP_POINTS_CNT_MINUS_1_BITS = 5;
    internal const int OP_POINTS_IDC_BITS = 12;

    // Note: Some enums use the attribute 'packed' to use smallest possible integer
    // type, so that we can save memory when they are used in structs/arrays.

    // enum BLOCK_SIZE
    internal const int BLOCK_4X4 = 0;
    internal const int BLOCK_4X8 = 1;
    internal const int BLOCK_8X4 = 2;
    internal const int BLOCK_8X8 = 3;
    internal const int BLOCK_8X16 = 4;
    internal const int BLOCK_16X8 = 5;
    internal const int BLOCK_16X16 = 6;
    internal const int BLOCK_16X32 = 7;
    internal const int BLOCK_32X16 = 8;
    internal const int BLOCK_32X32 = 9;
    internal const int BLOCK_32X64 = 10;
    internal const int BLOCK_64X32 = 11;
    internal const int BLOCK_64X64 = 12;
    internal const int BLOCK_64X128 = 13;
    internal const int BLOCK_128X64 = 14;
    internal const int BLOCK_128X128 = 15;
    internal const int BLOCK_4X16 = 16;
    internal const int BLOCK_16X4 = 17;
    internal const int BLOCK_8X32 = 18;
    internal const int BLOCK_32X8 = 19;
    internal const int BLOCK_16X64 = 20;
    internal const int BLOCK_64X16 = 21;
    internal const int BLOCK_SIZES_ALL = 22;
    internal const int BLOCK_SIZES = BLOCK_4X16;
    internal const int BLOCK_INVALID = 255;
    internal const int BLOCK_LARGEST = (BLOCK_SIZES-1);

    // 4X4, 8X8, 16X16, 32X32, 64X64, 128X128
    internal const int SQR_BLOCK_SIZES = 6;

    //  Partition types.  R: Recursive
    //
    //  NONE          HORZ          VERT          SPLIT
    //  +-------+     +-------+     +---+---+     +---+---+
    //  |       |     |       |     |   |   |     | R | R |
    //  |       |     +-------+     |   |   |     +---+---+
    //  |       |     |       |     |   |   |     | R | R |
    //  +-------+     +-------+     +---+---+     +---+---+
    //
    //  HORZ_A        HORZ_B        VERT_A        VERT_B
    //  +---+---+     +-------+     +---+---+     +---+---+
    //  |   |   |     |       |     |   |   |     |   |   |
    //  +---+---+     +---+---+     +---+   |     |   +---+
    //  |       |     |   |   |     |   |   |     |   |   |
    //  +-------+     +---+---+     +---+---+     +---+---+
    //
    //  HORZ_4        VERT_4
    //  +-----+       +-+-+-+
    //  +-----+       | | | |
    //  +-----+       | | | |
    //  +-----+       +-+-+-+
    // enum (anonymous)
    internal const int PARTITION_NONE = 0;
    internal const int PARTITION_HORZ = 1;
    internal const int PARTITION_VERT = 2;
    internal const int PARTITION_SPLIT = 3;
    internal const int PARTITION_HORZ_A = 4;
    internal const int PARTITION_HORZ_B = 5;
    internal const int PARTITION_VERT_A = 6;
    internal const int PARTITION_VERT_B = 7;
    internal const int PARTITION_HORZ_4 = 8;
    internal const int PARTITION_VERT_4 = 9;
    internal const int EXT_PARTITION_TYPES = 10;
    internal const int PARTITION_TYPES = PARTITION_SPLIT+1;
    internal const int PARTITION_INVALID = 255;

    internal const int PARTITION_PLOFFSET = 4;
    internal const int PARTITION_BLOCK_SIZES = 5;
    internal const int PARTITION_CONTEXTS = (PARTITION_BLOCK_SIZES * PARTITION_PLOFFSET);

    internal const int TX_SIZE_LUMA_MIN = (TX_4X4);
    /* We don't need to code a transform size unless the allowed size is at least
       one more than the minimum. */
    internal const int TX_SIZE_CTX_MIN = (TX_SIZE_LUMA_MIN + 1);

    // Maximum tx_size categories
    internal const int MAX_TX_CATS = (TX_SIZES - TX_SIZE_CTX_MIN);
    internal const int MAX_TX_DEPTH = 2;

    internal const int MAX_TX_SIZE_LOG2 = (6);
    internal const int MAX_TX_SIZE = (1 << MAX_TX_SIZE_LOG2);
    internal const int MIN_TX_SIZE_LOG2 = 2;
    internal const int MIN_TX_SIZE = (1 << MIN_TX_SIZE_LOG2);
    internal const int MAX_TX_SQUARE = (MAX_TX_SIZE * MAX_TX_SIZE);

    // Pad 4 extra columns to remove horizontal availability check.
    internal const int TX_PAD_HOR_LOG2 = 2;
    internal const int TX_PAD_HOR = 4;
    // Pad 6 extra rows (2 on top and 4 on bottom) to remove vertical availability
    // check.
    internal const int TX_PAD_TOP = 0;
    internal const int TX_PAD_BOTTOM = 4;
    internal const int TX_PAD_VER = (TX_PAD_TOP + TX_PAD_BOTTOM);
    // Pad 16 extra bytes to avoid reading overflow in SIMD optimization.
    internal const int TX_PAD_END = 16;
    internal const int TX_PAD_2D = ((32 + TX_PAD_HOR) * (32 + TX_PAD_VER) + TX_PAD_END);

    // Number of maximum size transform blocks in the maximum size superblock
    internal const int MAX_TX_BLOCKS_IN_MAX_SB_LOG2 = ((MAX_SB_SIZE_LOG2 - MAX_TX_SIZE_LOG2) * 2);
    internal const int MAX_TX_BLOCKS_IN_MAX_SB = (1 << MAX_TX_BLOCKS_IN_MAX_SB_LOG2);

    // frame transform mode
    // enum (anonymous)
    internal const int ONLY_4X4 = 0;
    internal const int TX_MODE_LARGEST = 1;
    internal const int TX_MODE_SELECT = 2;
    internal const int TX_MODES = 3;

    // 1D tx types
    // enum (anonymous)
    internal const int DCT_1D = 0;
    internal const int ADST_1D = 1;
    internal const int FLIPADST_1D = 2;
    internal const int IDTX_1D = 3;
    internal const int TX_TYPES_1D = 4;

    // enum (anonymous)
    internal const int REG_REG = 0;
    internal const int REG_SMOOTH = 1;
    internal const int REG_SHARP = 2;
    internal const int SMOOTH_REG = 3;
    internal const int SMOOTH_SMOOTH = 4;
    internal const int SMOOTH_SHARP = 5;
    internal const int SHARP_REG = 6;
    internal const int SHARP_SMOOTH = 7;
    internal const int SHARP_SHARP = 8;

    internal const int EXT_TX_SIZES = 4;
    internal const int EXT_TX_SETS_INTER = 4;
    internal const int EXT_TX_SETS_INTRA = 3;

    // enum (anonymous)
    internal const int AOM_LAST_FLAG = 1<<0;
    internal const int AOM_LAST2_FLAG = 1<<1;
    internal const int AOM_LAST3_FLAG = 1<<2;
    internal const int AOM_GOLD_FLAG = 1<<3;
    internal const int AOM_BWD_FLAG = 1<<4;
    internal const int AOM_ALT2_FLAG = 1<<5;
    internal const int AOM_ALT_FLAG = 1<<6;
    internal const int AOM_REFFRAME_ALL = (1<<7)-1;

    // enum (anonymous)
    internal const int UNIDIR_COMP_REFERENCE = 0;
    internal const int BIDIR_COMP_REFERENCE = 1;
    internal const int COMP_REFERENCE_TYPES = 2;

    // enum (anonymous)
    internal const int PLANE_TYPE_Y = 0;
    internal const int PLANE_TYPE_UV = 1;
    internal const int PLANE_TYPES = 2;

    internal const int CFL_ALPHABET_SIZE_LOG2 = 4;
    internal const int CFL_ALPHABET_SIZE = (1 << CFL_ALPHABET_SIZE_LOG2);
    internal const int CFL_MAGS_SIZE = ((2 << CFL_ALPHABET_SIZE_LOG2) + 1);
    internal const int CFL_INDEX_ZERO = CFL_ALPHABET_SIZE;

    // enum (anonymous)
    internal const int CFL_PRED_U = 0;
    internal const int CFL_PRED_V = 1;
    internal const int CFL_PRED_PLANES = 2;

    // enum (anonymous)
    internal const int CFL_SIGN_ZERO = 0;
    internal const int CFL_SIGN_NEG = 1;
    internal const int CFL_SIGN_POS = 2;
    internal const int CFL_SIGNS = 3;

    // enum (anonymous)
    internal const int CFL_DISALLOWED = 0;
    internal const int CFL_ALLOWED = 1;
    internal const int CFL_ALLOWED_TYPES = 2;

    // CFL_SIGN_ZERO,CFL_SIGN_ZERO is invalid
    internal const int CFL_JOINT_SIGNS = (CFL_SIGNS * CFL_SIGNS - 1);
    // CFL_SIGN_U is equivalent to (js + 1) / 3 for js in 0 to 8
    // CFL_SIGN_V is equivalent to (js + 1) % 3 for js in 0 to 8

    // There is no context when the alpha for a given plane is zero.
    // So there are 2 fewer contexts than joint signs.
    internal const int CFL_ALPHA_CONTEXTS = (CFL_JOINT_SIGNS + 1 - CFL_SIGNS);
    // Also, the contexts are symmetric under swapping the planes.

    // enum (anonymous)
    internal const int PALETTE_MAP = 0;
    internal const int COLOR_MAP_TYPES = 1;

    // enum (anonymous)
    internal const int TWO_COLORS = 0;
    internal const int THREE_COLORS = 1;
    internal const int FOUR_COLORS = 2;
    internal const int FIVE_COLORS = 3;
    internal const int SIX_COLORS = 4;
    internal const int SEVEN_COLORS = 5;
    internal const int EIGHT_COLORS = 6;
    internal const int PALETTE_SIZES = 7;

    // enum (anonymous)
    internal const int PALETTE_COLOR_ONE = 0;
    internal const int PALETTE_COLOR_TWO = 1;
    internal const int PALETTE_COLOR_THREE = 2;
    internal const int PALETTE_COLOR_FOUR = 3;
    internal const int PALETTE_COLOR_FIVE = 4;
    internal const int PALETTE_COLOR_SIX = 5;
    internal const int PALETTE_COLOR_SEVEN = 6;
    internal const int PALETTE_COLOR_EIGHT = 7;
    internal const int PALETTE_COLORS = 8;

    // Note: All directional predictors must be between V_PRED and D67_PRED (both
    // inclusive).
    // enum (anonymous)
    internal const int DC_PRED = 0;
    internal const int V_PRED = 1;
    internal const int H_PRED = 2;
    internal const int D45_PRED = 3;
    internal const int D135_PRED = 4;
    internal const int D113_PRED = 5;
    internal const int D157_PRED = 6;
    internal const int D203_PRED = 7;
    internal const int D67_PRED = 8;
    internal const int SMOOTH_PRED = 9;
    internal const int SMOOTH_V_PRED = 10;
    internal const int SMOOTH_H_PRED = 11;
    internal const int PAETH_PRED = 12;
    internal const int NEARESTMV = 13;
    internal const int NEARMV = 14;
    internal const int GLOBALMV = 15;
    internal const int NEWMV = 16;
    internal const int NEAREST_NEARESTMV = 17;
    internal const int NEAR_NEARMV = 18;
    internal const int NEAREST_NEWMV = 19;
    internal const int NEW_NEARESTMV = 20;
    internal const int NEAR_NEWMV = 21;
    internal const int NEW_NEARMV = 22;
    internal const int GLOBAL_GLOBALMV = 23;
    internal const int NEW_NEWMV = 24;
    internal const int MB_MODE_COUNT = 25;
    internal const int PRED_MODE_INVALID = MB_MODE_COUNT;
    internal const int INTRA_MODE_START = DC_PRED;
    internal const int INTRA_MODE_END = NEARESTMV;
    internal const int DIR_MODE_START = V_PRED;
    internal const int DIR_MODE_END = D67_PRED+1;
    internal const int INTRA_MODE_NUM = INTRA_MODE_END-INTRA_MODE_START;
    internal const int SINGLE_INTER_MODE_START = NEARESTMV;
    internal const int SINGLE_INTER_MODE_END = NEAREST_NEARESTMV;
    internal const int SINGLE_INTER_MODE_NUM = SINGLE_INTER_MODE_END-SINGLE_INTER_MODE_START;
    internal const int COMP_INTER_MODE_START = NEAREST_NEARESTMV;
    internal const int COMP_INTER_MODE_END = MB_MODE_COUNT;
    internal const int COMP_INTER_MODE_NUM = COMP_INTER_MODE_END-COMP_INTER_MODE_START;
    internal const int INTER_MODE_START = NEARESTMV;
    internal const int INTER_MODE_END = MB_MODE_COUNT;
    internal const int INTRA_MODES = PAETH_PRED+1;
    internal const int INTRA_INVALID = MB_MODE_COUNT;

    // TODO(ltrudeau) Do we really want to pack this?
    // TODO(ltrudeau) Do we match with PREDICTION_MODE?
    // enum (anonymous)
    internal const int UV_DC_PRED = 0;
    internal const int UV_V_PRED = 1;
    internal const int UV_H_PRED = 2;
    internal const int UV_D45_PRED = 3;
    internal const int UV_D135_PRED = 4;
    internal const int UV_D113_PRED = 5;
    internal const int UV_D157_PRED = 6;
    internal const int UV_D203_PRED = 7;
    internal const int UV_D67_PRED = 8;
    internal const int UV_SMOOTH_PRED = 9;
    internal const int UV_SMOOTH_V_PRED = 10;
    internal const int UV_SMOOTH_H_PRED = 11;
    internal const int UV_PAETH_PRED = 12;
    internal const int UV_CFL_PRED = 13;
    internal const int UV_INTRA_MODES = 14;
    internal const int UV_MODE_INVALID = 15;

    // Number of top model rd to store for pruning y modes in intra mode decision
    internal const int TOP_INTRA_MODEL_COUNT = 4;
    // Total number of luma intra prediction modes (include both directional and
    // non-directional modes)
    // Because there are 8 directional modes, each has additional 6 delta angles.
    internal const int LUMA_MODE_COUNT = (PAETH_PRED - DC_PRED + 1 + 6 * 8);

    // enum (anonymous)
    internal const int SIMPLE_TRANSLATION = 0;
    internal const int OBMC_CAUSAL = 1;
    internal const int WARPED_CAUSAL = 2;
    internal const int MOTION_MODES = 3;

    // enum (anonymous)
    internal const int II_DC_PRED = 0;
    internal const int II_V_PRED = 1;
    internal const int II_H_PRED = 2;
    internal const int II_SMOOTH_PRED = 3;
    internal const int INTERINTRA_MODES = 4;

    // enum (anonymous)
    internal const int COMPOUND_AVERAGE = 0;
    internal const int COMPOUND_DISTWTD = 1;
    internal const int COMPOUND_WEDGE = 2;
    internal const int COMPOUND_DIFFWTD = 3;
    internal const int COMPOUND_TYPES = 4;
    internal const int MASKED_COMPOUND_TYPES = 2;

    // enum (anonymous)
    internal const int FILTER_DC_PRED = 0;
    internal const int FILTER_V_PRED = 1;
    internal const int FILTER_H_PRED = 2;
    internal const int FILTER_D157_PRED = 3;
    internal const int FILTER_PAETH_PRED = 4;
    internal const int FILTER_INTRA_MODES = 5;

    // enum (anonymous)
    internal const int SEQ_LEVEL_2_0 = 0;
    internal const int SEQ_LEVEL_2_1 = 1;
    internal const int SEQ_LEVEL_2_2 = 2;
    internal const int SEQ_LEVEL_2_3 = 3;
    internal const int SEQ_LEVEL_3_0 = 4;
    internal const int SEQ_LEVEL_3_1 = 5;
    internal const int SEQ_LEVEL_3_2 = 6;
    internal const int SEQ_LEVEL_3_3 = 7;
    internal const int SEQ_LEVEL_4_0 = 8;
    internal const int SEQ_LEVEL_4_1 = 9;
    internal const int SEQ_LEVEL_4_2 = 10;
    internal const int SEQ_LEVEL_4_3 = 11;
    internal const int SEQ_LEVEL_5_0 = 12;
    internal const int SEQ_LEVEL_5_1 = 13;
    internal const int SEQ_LEVEL_5_2 = 14;
    internal const int SEQ_LEVEL_5_3 = 15;
    internal const int SEQ_LEVEL_6_0 = 16;
    internal const int SEQ_LEVEL_6_1 = 17;
    internal const int SEQ_LEVEL_6_2 = 18;
    internal const int SEQ_LEVEL_6_3 = 19;
    internal const int SEQ_LEVEL_7_0 = 20;
    internal const int SEQ_LEVEL_7_1 = 21;
    internal const int SEQ_LEVEL_7_2 = 22;
    internal const int SEQ_LEVEL_7_3 = 23;
    internal const int SEQ_LEVEL_8_0 = 24;
    internal const int SEQ_LEVEL_8_1 = 25;
    internal const int SEQ_LEVEL_8_2 = 26;
    internal const int SEQ_LEVEL_8_3 = 27;
    internal const int SEQ_LEVELS = 28;
    internal const int SEQ_LEVEL_MAX = 31;
    internal const int SEQ_LEVEL_KEEP_STATS = 32;

    internal const int LEVEL_BITS = 5;

    internal const int DIRECTIONAL_MODES = 8;
    internal const int MAX_ANGLE_DELTA = 3;
    internal const int ANGLE_STEP = 3;

    internal const int INTER_MODES = (1 + NEWMV - NEARESTMV);

    internal const int INTER_COMPOUND_MODES = (1 + NEW_NEWMV - NEAREST_NEARESTMV);

    internal const int SKIP_CONTEXTS = 3;
    internal const int SKIP_MODE_CONTEXTS = 3;

    internal const int COMP_INDEX_CONTEXTS = 6;
    internal const int COMP_GROUP_IDX_CONTEXTS = 6;

    internal const int NMV_CONTEXTS = 3;

    internal const int NEWMV_MODE_CONTEXTS = 6;
    internal const int GLOBALMV_MODE_CONTEXTS = 2;
    internal const int REFMV_MODE_CONTEXTS = 6;
    internal const int DRL_MODE_CONTEXTS = 3;

    internal const int GLOBALMV_OFFSET = 3;
    internal const int REFMV_OFFSET = 4;

    internal const int NEWMV_CTX_MASK = ((1 << GLOBALMV_OFFSET) - 1);
    internal const int GLOBALMV_CTX_MASK = ((1 << (REFMV_OFFSET - GLOBALMV_OFFSET)) - 1);
    internal const int REFMV_CTX_MASK = ((1 << (8 - REFMV_OFFSET)) - 1);

    internal const int COMP_NEWMV_CTXS = 5;
    internal const int INTER_MODE_CONTEXTS = 8;

    internal const int DELTA_Q_SMALL = 3;
    internal const int DELTA_Q_PROBS = (DELTA_Q_SMALL);
    internal const int DEFAULT_DELTA_Q_RES_PERCEPTUAL = 4;
    internal const int DEFAULT_DELTA_Q_RES_OBJECTIVE = 4;
    internal const int DEFAULT_DELTA_Q_RES_DUCKY_ENCODE = 4;

    internal const int DELTA_LF_SMALL = 3;
    internal const int DELTA_LF_PROBS = (DELTA_LF_SMALL);
    internal const int DEFAULT_DELTA_LF_RES = 2;

    /* Segment Feature Masks */
    internal const int MAX_MV_REF_CANDIDATES = 2;

    internal const int MAX_REF_MV_STACK_SIZE = 8;
    internal const int USABLE_REF_MV_STACK_SIZE = 4;
    internal const int REF_CAT_LEVEL = 640;

    internal const int INTRA_INTER_CONTEXTS = 4;
    internal const int COMP_INTER_CONTEXTS = 5;
    internal const int REF_CONTEXTS = 3;

    internal const int COMP_REF_TYPE_CONTEXTS = 5;
    internal const int UNI_COMP_REF_CONTEXTS = 3;

    internal const int TXFM_PARTITION_CONTEXTS = ((TX_SIZES - TX_8X8) * 6 - 3);

    // An enum for single reference types (and some derived values).
    // enum (anonymous)
    internal const int NONE_FRAME = -1;
    internal const int INTRA_FRAME = 0;
    internal const int LAST_FRAME = 1;
    internal const int LAST2_FRAME = 2;
    internal const int LAST3_FRAME = 3;
    internal const int GOLDEN_FRAME = 4;
    internal const int BWDREF_FRAME = 5;
    internal const int ALTREF2_FRAME = 6;
    internal const int ALTREF_FRAME = 7;
    internal const int REF_FRAMES = 8;
    internal const int EXTREF_FRAME = REF_FRAMES;
    internal const int INTER_REFS_PER_FRAME = ALTREF_FRAME-LAST_FRAME+1;
    internal const int FWD_REFS = GOLDEN_FRAME-LAST_FRAME+1;
    internal const int BWD_REFS = ALTREF_FRAME-BWDREF_FRAME+1;
    internal const int SINGLE_REFS = FWD_REFS+BWD_REFS;

    internal const int REF_FRAMES_LOG2 = 3;

    // REF_FRAMES for the cm->ref_frame_map array, 1 scratch frame for the new
    // frame in cm->cur_frame, INTER_REFS_PER_FRAME for scaled references on the
    // encoder in the cpi->scaled_ref_buf array.
    // The encoder uses FRAME_BUFFERS only in GOOD and REALTIME encoding modes.
    // The decoder also uses FRAME_BUFFERS.
    internal const int FRAME_BUFFERS = (REF_FRAMES + 1 + INTER_REFS_PER_FRAME);

    // During allintra encoding, one reference frame buffer is free to be used again
    // only after another frame buffer is stored as the reference frame. Hence, it
    // is necessary and sufficient to maintain only two reference frame buffers in
    // this case.
    internal const int FRAME_BUFFERS_ALLINTRA = 2;

    // Select all the decoded frame buffer slots
    internal const int SELECT_ALL_BUF_SLOTS = 0xFF;

    // enum (anonymous)
    internal const int LAST_LAST2_FRAMES = 0;
    internal const int LAST_LAST3_FRAMES = 1;
    internal const int LAST_GOLDEN_FRAMES = 2;
    internal const int BWDREF_ALTREF_FRAMES = 3;
    internal const int LAST2_LAST3_FRAMES = 4;
    internal const int LAST2_GOLDEN_FRAMES = 5;
    internal const int LAST3_GOLDEN_FRAMES = 6;
    internal const int BWDREF_ALTREF2_FRAMES = 7;
    internal const int ALTREF2_ALTREF_FRAMES = 8;
    internal const int TOTAL_UNIDIR_COMP_REFS = 9;
    internal const int UNIDIR_COMP_REFS = BWDREF_ALTREF_FRAMES+1;

    internal const int TOTAL_COMP_REFS = (FWD_REFS * BWD_REFS + TOTAL_UNIDIR_COMP_REFS);

    internal const int COMP_REFS = (FWD_REFS * BWD_REFS + UNIDIR_COMP_REFS);

    // NOTE: A limited number of unidirectional reference pairs can be signalled for
    //       compound prediction. The use of skip mode, on the other hand, makes it
    //       possible to have a reference pair not listed for explicit signaling.
    internal const int MODE_CTX_REF_FRAMES = (REF_FRAMES + TOTAL_COMP_REFS);

    // Note: It includes single and compound references. So, it can take values from
    // NONE_FRAME to (MODE_CTX_REF_FRAMES - 1). Hence, it is not defined as an enum.

    /*!\endcond */

    /*!\enum RestorationType
     * \brief This enumeration defines various restoration types supported
     */
    // enum RestorationType
    internal const int RESTORE_NONE = 0;
    internal const int RESTORE_WIENER = 1;
    internal const int RESTORE_SGRPROJ = 2;
    internal const int RESTORE_SWITCHABLE = 3;
    internal const int RESTORE_SWITCHABLE_TYPES = RESTORE_SWITCHABLE;
    internal const int RESTORE_TYPES = 4;

    /*!\cond */
    // Picture prediction structures (0-13 are predefined) in scalability metadata.
    // enum (anonymous)
    internal const int SCALABILITY_L1T2 = 0;
    internal const int SCALABILITY_L1T3 = 1;
    internal const int SCALABILITY_L2T1 = 2;
    internal const int SCALABILITY_L2T2 = 3;
    internal const int SCALABILITY_L2T3 = 4;
    internal const int SCALABILITY_S2T1 = 5;
    internal const int SCALABILITY_S2T2 = 6;
    internal const int SCALABILITY_S2T3 = 7;
    internal const int SCALABILITY_L2T1h = 8;
    internal const int SCALABILITY_L2T2h = 9;
    internal const int SCALABILITY_L2T3h = 10;
    internal const int SCALABILITY_S2T1h = 11;
    internal const int SCALABILITY_S2T2h = 12;
    internal const int SCALABILITY_S2T3h = 13;
    internal const int SCALABILITY_SS = 14;

    internal const int SUPERRES_SCALE_BITS = 3;
    internal const int SUPERRES_SCALE_DENOMINATOR_MIN = (SCALE_NUMERATOR + 1);

    // In large_scale_tile coding, external references are used.
    internal const int MAX_EXTERNAL_REFERENCES = 128;
    internal const int MAX_TILES = 512;

    /*!\endcond */

}
