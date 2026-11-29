//-----------------------------------------------------------------------------
// Filename: vp9_common_data.cs
//
// Description: Port of:
//  - vp9/common/vp9_common_data.h
//  - vp9/common/vp9_common_data.c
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

internal static unsafe partial class vp9_common_data
{
    // ---- vp9_common_data.h ----

    // ---- vp9_common_data.c ----

    // Log 2 conversion lookup tables for block width and height
    internal static readonly uint8_t* b_width_log2_lookup = Tab.U8(
        0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4);
    internal static readonly uint8_t* b_height_log2_lookup = Tab.U8(
        0, 1, 0, 1, 2, 1, 2, 3, 2, 3, 4, 3, 4);
    internal static readonly uint8_t* num_4x4_blocks_wide_lookup = Tab.U8(
        1, 1, 2, 2, 2, 4, 4, 4, 8, 8, 8, 16, 16);
    internal static readonly uint8_t* num_4x4_blocks_high_lookup = Tab.U8(
        1, 2, 1, 2, 4, 2, 4, 8, 4, 8, 16, 8, 16);
    // Log 2 conversion lookup tables for modeinfo width and height
    internal static readonly uint8_t* mi_width_log2_lookup = Tab.U8(
        0, 0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3);
    internal static readonly uint8_t* num_8x8_blocks_wide_lookup = Tab.U8(
        1, 1, 1, 1, 1, 2, 2, 2, 4, 4, 4, 8, 8);
    internal static readonly uint8_t* num_8x8_blocks_high_lookup = Tab.U8(
        1, 1, 1, 1, 2, 1, 2, 4, 2, 4, 8, 4, 8);

    // VPXMIN(3, VPXMIN(b_width_log2_lookup(bsize), b_height_log2_lookup(bsize)))
    internal static readonly uint8_t* size_group_lookup = Tab.U8(
        0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 3);

    internal static readonly uint8_t* num_pels_log2_lookup = Tab.U8(
        4, 5, 5, 6, 7, 7, 8, 9, 9, 10, 11, 11, 12);

    internal static readonly A13<PARTITION_TYPE>* partition_lookup = Tab.Make<A13<PARTITION_TYPE>, int>(
        PARTITION_NONE, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_SPLIT, PARTITION_VERT, PARTITION_HORZ,
        PARTITION_NONE, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_VERT, PARTITION_HORZ,
        PARTITION_NONE, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_VERT, PARTITION_HORZ,
        PARTITION_NONE, PARTITION_INVALID, PARTITION_INVALID, PARTITION_INVALID, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_SPLIT, PARTITION_VERT, PARTITION_HORZ,
        PARTITION_NONE);

    internal static readonly A13<BLOCK_SIZE>* subsize_lookup = Tab.Make<A13<BLOCK_SIZE>, byte>(
        BLOCK_4X4, BLOCK_4X8, BLOCK_8X4, BLOCK_8X8, BLOCK_8X16, BLOCK_16X8, BLOCK_16X16, BLOCK_16X32, BLOCK_32X16, BLOCK_32X32, BLOCK_32X64, BLOCK_64X32, BLOCK_64X64, BLOCK_INVALID, BLOCK_INVALID, BLOCK_INVALID,
        BLOCK_8X4, BLOCK_INVALID, BLOCK_INVALID, BLOCK_16X8, BLOCK_INVALID, BLOCK_INVALID, BLOCK_32X16, BLOCK_INVALID, BLOCK_INVALID, BLOCK_64X32, BLOCK_INVALID, BLOCK_INVALID, BLOCK_INVALID, BLOCK_4X8, BLOCK_INVALID, BLOCK_INVALID,
        BLOCK_8X16, BLOCK_INVALID, BLOCK_INVALID, BLOCK_16X32, BLOCK_INVALID, BLOCK_INVALID, BLOCK_32X64, BLOCK_INVALID, BLOCK_INVALID, BLOCK_INVALID, BLOCK_4X4, BLOCK_INVALID, BLOCK_INVALID, BLOCK_8X8, BLOCK_INVALID, BLOCK_INVALID,
        BLOCK_16X16, BLOCK_INVALID, BLOCK_INVALID, BLOCK_32X32);

    internal static readonly TX_SIZE* max_txsize_lookup = Tab.U8(
        TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_16X16, TX_32X32, TX_32X32, TX_32X32, TX_32X32);

    internal static readonly BLOCK_SIZE* txsize_to_bsize = Tab.U8(
        BLOCK_4X4, BLOCK_8X8, BLOCK_16X16, BLOCK_32X32);

    internal static readonly TX_SIZE* tx_mode_to_biggest_tx_size = Tab.U8(
        TX_4X4, TX_8X8, TX_16X16, TX_32X32, TX_32X32);

    internal static readonly A2<A2<BLOCK_SIZE>>* ss_size_lookup = Tab.Make<A2<A2<BLOCK_SIZE>>, byte>(
        BLOCK_4X4, BLOCK_INVALID, BLOCK_INVALID, BLOCK_INVALID, BLOCK_4X8, BLOCK_4X4, BLOCK_INVALID, BLOCK_INVALID, BLOCK_8X4, BLOCK_INVALID, BLOCK_4X4, BLOCK_INVALID, BLOCK_8X8, BLOCK_8X4, BLOCK_4X8, BLOCK_4X4,
        BLOCK_8X16, BLOCK_8X8, BLOCK_INVALID, BLOCK_4X8, BLOCK_16X8, BLOCK_INVALID, BLOCK_8X8, BLOCK_8X4, BLOCK_16X16, BLOCK_16X8, BLOCK_8X16, BLOCK_8X8, BLOCK_16X32, BLOCK_16X16, BLOCK_INVALID, BLOCK_8X16,
        BLOCK_32X16, BLOCK_INVALID, BLOCK_16X16, BLOCK_16X8, BLOCK_32X32, BLOCK_32X16, BLOCK_16X32, BLOCK_16X16, BLOCK_32X64, BLOCK_32X32, BLOCK_INVALID, BLOCK_16X32, BLOCK_64X32, BLOCK_INVALID, BLOCK_32X32, BLOCK_32X16,
        BLOCK_64X64, BLOCK_64X32, BLOCK_32X64, BLOCK_32X32);

    internal static readonly A4<A2<A2<TX_SIZE>>>* uv_txsize_lookup = Tab.Make<A4<A2<A2<TX_SIZE>>>, byte>(
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_4X4,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_4X4, TX_4X4, TX_4X4,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_4X4, TX_4X4,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_4X4, TX_8X8, TX_4X4, TX_8X8, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_4X4, TX_8X8, TX_8X8,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_8X8, TX_8X8, TX_8X8,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_8X8, TX_8X8,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_8X8, TX_16X16, TX_8X8, TX_16X16, TX_8X8, TX_16X16, TX_8X8,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_16X16, TX_16X16, TX_32X32, TX_16X16, TX_16X16, TX_16X16,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_16X16, TX_16X16, TX_32X32, TX_32X32, TX_16X16, TX_16X16,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_16X16, TX_16X16, TX_32X32, TX_16X16, TX_32X32, TX_16X16,
        TX_4X4, TX_4X4, TX_4X4, TX_4X4, TX_8X8, TX_8X8, TX_8X8, TX_8X8, TX_16X16, TX_16X16, TX_16X16, TX_16X16, TX_32X32, TX_32X32, TX_32X32, TX_32X32);

    // Generates 4 bit field in which each bit set to 1 represents
    // a blocksize partition  1111 means we split 64x64, 32x32, 16x16
    // and 8x8.  1000 means we just split the 64x64 to 32x32
    // C: const struct { PARTITION_CONTEXT above, left; } partition_context_lookup[BLOCK_SIZES]
    // (the 0bxxxx above/left bit patterns per block size, 4X4 to 64X64).
    internal static readonly partition_context_pair* partition_context_lookup = Tab.Make<partition_context_pair, byte>(
        15, 15, 15, 14, 14, 15, 14, 14, 14, 12, 12, 14, 12, 12, 12, 8, 8, 12, 8, 8, 8, 0, 0, 8, 0, 0);

}

internal struct partition_context_pair
{
    public PARTITION_CONTEXT above;
    public PARTITION_CONTEXT left;
}
