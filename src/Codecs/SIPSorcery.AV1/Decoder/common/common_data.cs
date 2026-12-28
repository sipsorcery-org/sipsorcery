//-----------------------------------------------------------------------------
// Filename: common_data.cs
//
// Description: Port of:
//  - av1/common/common_data.h
//  - av1/common/common_data.c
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

internal static unsafe partial class common_data
{
    // ---- common_data.h ----

    // Log 2 conversion lookup tables in units of mode info (4x4).
    // The Mi_Width_Log2 table in the spec (Section 9.3. Conversion tables).
    internal static readonly uint8_t* mi_size_wide_log2 = Tab.U8(
        0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 5, 5,
        0, 2, 1, 3, 2, 4);
    // The Mi_Height_Log2 table in the spec (Section 9.3. Conversion tables).
    internal static readonly uint8_t* mi_size_high_log2 = Tab.U8(
        0, 1, 0, 1, 2, 1, 2, 3, 2, 3, 4, 3, 4, 5, 4, 5,
        2, 0, 3, 1, 4, 2);

    // Width/height lookup tables in units of mode info (4x4).
    // The Num_4x4_Blocks_Wide table in the spec (Section 9.3. Conversion tables).
    internal static readonly uint8_t* mi_size_wide = Tab.U8(
        1, 1, 2, 2, 2, 4, 4, 4, 8, 8, 8, 16, 16, 16, 32, 32,
        1, 4, 2, 8, 4, 16);

    // The Num_4x4_Blocks_High table in the spec (Section 9.3. Conversion tables).
    internal static readonly uint8_t* mi_size_high = Tab.U8(
        1, 2, 1, 2, 4, 2, 4, 8, 4, 8, 16, 8, 16, 32, 16, 32,
        4, 1, 8, 2, 16, 4);

    // Width/height lookup tables in units of samples.
    // The Block_Width table in the spec (Section 9.3. Conversion tables).
    internal static readonly uint8_t* block_size_wide = Tab.U8(
        4, 4, 8, 8, 8, 16, 16, 16, 32, 32, 32, 64, 64, 64, 128, 128,
        4, 16, 8, 32, 16, 64);

    // The Block_Height table in the spec (Section 9.3. Conversion tables).
    internal static readonly uint8_t* block_size_high = Tab.U8(
        4, 8, 4, 8, 16, 8, 16, 32, 16, 32, 64, 32, 64, 128, 64, 128,
        16, 4, 32, 8, 64, 16);

    // Maps a block size to a context.
    // The Size_Group table in the spec (Section 9.3. Conversion tables).
    // AOMMIN(3, AOMMIN(mi_size_wide_log2(bsize), mi_size_high_log2(bsize)))
    internal static readonly uint8_t* size_group_lookup = Tab.U8(
        0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 3, 3, 3, 3,
        0, 0, 1, 1, 2, 2);

    internal static readonly uint8_t* num_pels_log2_lookup = Tab.U8(
        4, 5, 5, 6, 7, 7, 8, 9, 9, 10, 11, 11, 12, 13, 13, 14,
        6, 6, 8, 8, 10, 10);

    // A compressed version of the Partition_Subsize table in the spec (9.3.
    // Conversion tables), for square block sizes only.
    /* clang-format off */
    internal static readonly A6<BLOCK_SIZE>* subsize_lookup = Tab.Make<A6<BLOCK_SIZE>, int>(
        BLOCK_4X4, BLOCK_8X8, BLOCK_16X16, BLOCK_32X32, BLOCK_64X64, BLOCK_128X128, BLOCK_INVALID, BLOCK_8X4, BLOCK_16X8, BLOCK_32X16, BLOCK_64X32, BLOCK_128X64, BLOCK_INVALID, BLOCK_4X8, BLOCK_8X16, BLOCK_16X32,
        BLOCK_32X64, BLOCK_64X128, BLOCK_INVALID, BLOCK_4X4, BLOCK_8X8, BLOCK_16X16, BLOCK_32X32, BLOCK_64X64, BLOCK_INVALID, BLOCK_INVALID, BLOCK_16X8, BLOCK_32X16, BLOCK_64X32, BLOCK_128X64, BLOCK_INVALID, BLOCK_INVALID,
        BLOCK_16X8, BLOCK_32X16, BLOCK_64X32, BLOCK_128X64, BLOCK_INVALID, BLOCK_INVALID, BLOCK_8X16, BLOCK_16X32, BLOCK_32X64, BLOCK_64X128, BLOCK_INVALID, BLOCK_INVALID, BLOCK_8X16, BLOCK_16X32, BLOCK_32X64, BLOCK_64X128,
        BLOCK_INVALID, BLOCK_INVALID, BLOCK_16X4, BLOCK_32X8, BLOCK_64X16, BLOCK_INVALID, BLOCK_INVALID, BLOCK_INVALID, BLOCK_4X16, BLOCK_8X32, BLOCK_16X64, BLOCK_INVALID);

    internal static readonly TX_SIZE* max_txsize_lookup = Tab.U8(
        TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_16X16, TX_32X32, TX_32X32, TX_32X32, TX_64X64, TX_64X64, TX_64X64, TX_64X64,
        TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_16X16, TX_16X16);

    internal static readonly TX_SIZE* max_txsize_rect_lookup = Tab.U8(
        TX_4X4, TX_4X8, TX_8X4, TX_8X8, TX_8X16, TX_16X8, TX_16X16, TX_16X32, TX_32X16, TX_32X32, TX_32X64, TX_64X32, TX_64X64, TX_64X64, TX_64X64, TX_64X64,
        TX_4X16, TX_16X4, TX_8X32, TX_32X8, TX_16X64, TX_64X16);

    internal static readonly TX_TYPE_1D* vtx_tab = Tab.U8(
        DCT_1D, ADST_1D, DCT_1D, ADST_1D, FLIPADST_1D, DCT_1D, FLIPADST_1D, ADST_1D, FLIPADST_1D, IDTX_1D, DCT_1D, IDTX_1D, ADST_1D, IDTX_1D, FLIPADST_1D, IDTX_1D);

    internal static readonly TX_TYPE_1D* htx_tab = Tab.U8(
        DCT_1D, DCT_1D, ADST_1D, ADST_1D, DCT_1D, FLIPADST_1D, FLIPADST_1D, FLIPADST_1D, ADST_1D, IDTX_1D, IDTX_1D, DCT_1D, IDTX_1D, ADST_1D, IDTX_1D, FLIPADST_1D);

    internal const int TXSIZE_CAT_INVALID = (-1);

    /* clang-format on */

    internal static readonly TX_SIZE* sub_tx_size_map = Tab.U8(
        TX_4X4, TX_4X4, TX_8X8, TX_16X16, TX_32X32, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_32X32, TX_32X32, TX_4X8, TX_8X4, TX_8X16,
        TX_16X8, TX_16X32, TX_32X16);

    internal static readonly TX_SIZE* txsize_horz_map = Tab.U8(
        TX_4X4, TX_8X8, TX_16X16, TX_32X32, TX_64X64, TX_4X4, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_32X32, TX_32X32, TX_64X64, TX_4X4, TX_16X16, TX_8X8,
        TX_32X32, TX_16X16, TX_64X64);

    internal static readonly TX_SIZE* txsize_vert_map = Tab.U8(
        TX_4X4, TX_8X8, TX_16X16, TX_32X32, TX_64X64, TX_8X8, TX_4X4, TX_16X16, TX_8X8, TX_32X32, TX_16X16, TX_64X64, TX_32X32, TX_16X16, TX_4X4, TX_32X32,
        TX_8X8, TX_64X64, TX_16X16);

    internal const int TX_SIZE_W_MIN = 4;

    // Transform block width in pixels
    internal static readonly int* tx_size_wide = Tab.I32(
        4, 8, 16, 32, 64, 4, 8, 8, 16, 16, 32, 32, 64, 4, 16, 8,
        32, 16, 64);

    internal const int TX_SIZE_H_MIN = 4;

    // Transform block height in pixels
    internal static readonly int* tx_size_high = Tab.I32(
        4, 8, 16, 32, 64, 8, 4, 16, 8, 32, 16, 64, 32, 16, 4, 32,
        8, 64, 16);

    // Transform block width in unit
    internal static readonly int* tx_size_wide_unit = Tab.I32(
        1, 2, 4, 8, 16, 1, 2, 2, 4, 4, 8, 8, 16, 1, 4, 2,
        8, 4, 16);

    // Transform block height in unit
    internal static readonly int* tx_size_high_unit = Tab.I32(
        1, 2, 4, 8, 16, 2, 1, 4, 2, 8, 4, 16, 8, 4, 1, 8,
        2, 16, 4);

    // Transform block width in log2
    internal static readonly int* tx_size_wide_log2 = Tab.I32(
        2, 3, 4, 5, 6, 2, 3, 3, 4, 4, 5, 5, 6, 2, 4, 3,
        5, 4, 6);

    // Transform block width in log2 unit
    internal static readonly int* tx_size_wide_unit_log2 = Tab.I32(
        0, 1, 2, 3, 4, 0, 1, 1, 2, 2, 3, 3, 4, 0, 2, 1,
        3, 2, 4);

    // Transform block height in log2
    internal static readonly int* tx_size_high_log2 = Tab.I32(
        2, 3, 4, 5, 6, 3, 2, 4, 3, 5, 4, 6, 5, 4, 2, 5,
        3, 6, 4);

    // Transform block height in log2 unit
    internal static readonly int* tx_size_high_unit_log2 = Tab.I32(
        0, 1, 2, 3, 4, 1, 0, 2, 1, 3, 2, 4, 3, 2, 0, 3,
        1, 4, 2);

    internal static readonly int* tx_size_2d = Tab.I32(
        16, 64, 256, 1024, 4096, 32, 32, 128, 128, 512, 512, 2048, 2048, 64, 64, 256,
        256, 1024, 1024, 0);

    internal static readonly BLOCK_SIZE* txsize_to_bsize = Tab.I32(
        BLOCK_4X4, BLOCK_8X8, BLOCK_16X16, BLOCK_32X32, BLOCK_64X64, BLOCK_4X8, BLOCK_8X4, BLOCK_8X16, BLOCK_16X8, BLOCK_16X32, BLOCK_32X16, BLOCK_32X64, BLOCK_64X32, BLOCK_4X16, BLOCK_16X4, BLOCK_8X32,
        BLOCK_32X8, BLOCK_16X64, BLOCK_64X16);

    internal static readonly TX_SIZE* txsize_sqr_map = Tab.U8(
        TX_4X4, TX_8X8, TX_16X16, TX_32X32, TX_64X64, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_32X32, TX_32X32, TX_4X4, TX_4X4, TX_8X8,
        TX_8X8, TX_16X16, TX_16X16);

    internal static readonly TX_SIZE* txsize_sqr_up_map = Tab.U8(
        TX_4X4, TX_8X8, TX_16X16, TX_32X32, TX_64X64, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_32X32, TX_32X32, TX_64X64, TX_64X64, TX_16X16, TX_16X16, TX_32X32,
        TX_32X32, TX_64X64, TX_64X64);

    internal static readonly int8_t* txsize_log2_minus4 = Tab.I8(
        0, 2, 4, 6, 6, 1, 1, 3, 3, 5, 5, 6, 6, 2, 2, 4,
        4, 5, 5);

    internal static readonly TX_SIZE* tx_mode_to_biggest_tx_size = Tab.U8(
        TX_4X4, TX_64X64, TX_64X64);

    // The Subsampled_Size table in the spec (Section 5.11.38. Get plane residual
    // size function).

    // Generates 5 bit field in which each bit set to 1 represents
    // a blocksize partition  11111 means we split 128x128, 64x64, 32x32, 16x16
    // and 8x8.  10000 means we just split the 128x128 to 64x64
    /* clang-format off */
    // C: static const struct { PARTITION_CONTEXT above, left; } partition_context_lookup[BLOCK_SIZES_ALL]
    internal static readonly partition_context_pair* partition_context_lookup = Tab.Make<partition_context_pair, byte>(
        31, 31, 31, 30, 30, 31, 30, 30, 30, 28, 28, 30, 28, 28, 28, 24, 24, 28, 24, 24, 24, 16, 16, 24, 16, 16, 16, 0, 0, 16, 0, 0, 31, 28, 28, 31, 30, 24, 24, 30, 28, 16, 16, 28);
    /* clang-format on */

    internal static readonly int* intra_mode_context = Tab.I32(
        0, 1, 2, 3, 4, 4, 4, 4, 3, 0, 1, 2, 0);

    // Note: this is also used in unit tests. So whenever one changes the table,
    // the unit tests need to be changed accordingly.
    internal static readonly A2<int>* quant_dist_weight = Tab.Make<A2<int>, int>(
        2, 3, 2, 5, 2, 7, 1, MAX_FRAME_DISTANCE);

    internal static readonly A2<int>* quant_dist_lookup_table = Tab.Make<A2<int>, int>(
        9, 7, 11, 5, 12, 4, 13, 3);

    // ---- common_data.c ----

    // The Subsampled_Size table in the spec (Section 5.11.38. Get plane residual
    // size function).
    /* clang-format off */
    internal static readonly A2<A2<BLOCK_SIZE>>* av1_ss_size_lookup = Tab.Make<A2<A2<BLOCK_SIZE>>, int>(
        BLOCK_4X4, BLOCK_4X4, BLOCK_4X4, BLOCK_4X4, BLOCK_4X8, BLOCK_4X4, BLOCK_INVALID, BLOCK_4X4, BLOCK_8X4, BLOCK_INVALID, BLOCK_4X4, BLOCK_4X4, BLOCK_8X8, BLOCK_8X4, BLOCK_4X8, BLOCK_4X4,
        BLOCK_8X16, BLOCK_8X8, BLOCK_INVALID, BLOCK_4X8, BLOCK_16X8, BLOCK_INVALID, BLOCK_8X8, BLOCK_8X4, BLOCK_16X16, BLOCK_16X8, BLOCK_8X16, BLOCK_8X8, BLOCK_16X32, BLOCK_16X16, BLOCK_INVALID, BLOCK_8X16,
        BLOCK_32X16, BLOCK_INVALID, BLOCK_16X16, BLOCK_16X8, BLOCK_32X32, BLOCK_32X16, BLOCK_16X32, BLOCK_16X16, BLOCK_32X64, BLOCK_32X32, BLOCK_INVALID, BLOCK_16X32, BLOCK_64X32, BLOCK_INVALID, BLOCK_32X32, BLOCK_32X16,
        BLOCK_64X64, BLOCK_64X32, BLOCK_32X64, BLOCK_32X32, BLOCK_64X128, BLOCK_64X64, BLOCK_INVALID, BLOCK_32X64, BLOCK_128X64, BLOCK_INVALID, BLOCK_64X64, BLOCK_64X32, BLOCK_128X128, BLOCK_128X64, BLOCK_64X128, BLOCK_64X64,
        BLOCK_4X16, BLOCK_4X8, BLOCK_INVALID, BLOCK_4X8, BLOCK_16X4, BLOCK_INVALID, BLOCK_8X4, BLOCK_8X4, BLOCK_8X32, BLOCK_8X16, BLOCK_INVALID, BLOCK_4X16, BLOCK_32X8, BLOCK_INVALID, BLOCK_16X8, BLOCK_16X4,
        BLOCK_16X64, BLOCK_16X32, BLOCK_INVALID, BLOCK_8X32, BLOCK_64X16, BLOCK_INVALID, BLOCK_32X16, BLOCK_32X8);
    /* clang-format on */
}

internal struct partition_context_pair
{
    public PARTITION_CONTEXT above;
    public PARTITION_CONTEXT left;
}
