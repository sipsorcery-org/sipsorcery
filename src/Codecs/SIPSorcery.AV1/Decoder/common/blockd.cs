//-----------------------------------------------------------------------------
// Filename: blockd.cs
//
// Description: Port of:
//  - av1/common/blockd.h
//  - av1/common/blockd.c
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

internal static unsafe partial class blockd
{
    // ---- blockd.h ----
    private static readonly PREDICTION_MODE* compound_ref0_mode_lut = Tab.U8(
        DC_PRED, V_PRED, H_PRED, D45_PRED, D135_PRED, D113_PRED, D157_PRED, D203_PRED, D67_PRED, SMOOTH_PRED, SMOOTH_V_PRED, SMOOTH_H_PRED, PAETH_PRED, NEARESTMV, NEARMV, GLOBALMV,
        NEWMV, NEARESTMV, NEARMV, NEARESTMV, NEWMV, NEARMV, NEWMV, GLOBALMV, NEWMV);
    private static readonly PREDICTION_MODE* compound_ref1_mode_lut = Tab.U8(
        MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT, MB_MODE_COUNT,
        MB_MODE_COUNT, NEARESTMV, NEARMV, NEWMV, NEARESTMV, NEWMV, NEARMV, GLOBALMV, NEWMV);
    private static readonly PREDICTION_MODE* get_uv_mode_uv2y = Tab.U8(
        DC_PRED, V_PRED, H_PRED, D45_PRED, D135_PRED, D113_PRED, D157_PRED, D203_PRED, D67_PRED, SMOOTH_PRED, SMOOTH_V_PRED, SMOOTH_H_PRED, PAETH_PRED, DC_PRED, INTRA_INVALID, INTRA_INVALID);
    private static readonly MV_REFERENCE_FRAME* comp_ref0_lut = Tab.I8(
        LAST_FRAME, LAST_FRAME, LAST_FRAME, BWDREF_FRAME, LAST2_FRAME, LAST2_FRAME, LAST3_FRAME, BWDREF_FRAME, ALTREF2_FRAME);
    private static readonly MV_REFERENCE_FRAME* comp_ref1_lut = Tab.I8(
        LAST2_FRAME, LAST3_FRAME, GOLDEN_FRAME, ALTREF_FRAME, LAST3_FRAME, GOLDEN_FRAME, GOLDEN_FRAME, ALTREF2_FRAME, ALTREF_FRAME);
    private static readonly TX_TYPE* intra_mode_to_tx_type__intra_mode_to_tx_type = Tab.U8(
        DCT_DCT, ADST_DCT, DCT_ADST, DCT_DCT, ADST_ADST, ADST_DCT, DCT_ADST, DCT_ADST, ADST_DCT, ADST_ADST, ADST_DCT, DCT_ADST, ADST_ADST);
    private static readonly uint8_t* av1_get_txb_size_index_tw_w_log2_table = Tab.U8(
        0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 3, 3, 3,
        0, 1, 1, 2, 2, 3);
    private static readonly uint8_t* av1_get_txb_size_index_tw_h_log2_table = Tab.U8(
        0, 0, 0, 0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 3, 3, 3,
        1, 0, 2, 1, 3, 2);
    private static readonly uint8_t* av1_get_txb_size_index_stride_log2_table = Tab.U8(
        0, 0, 1, 1, 0, 1, 1, 0, 1, 1, 0, 1, 1, 1, 2, 2,
        0, 1, 0, 1, 0, 1);
    private static readonly uint8_t* bsize_to_max_depth_bsize_to_max_depth_table = Tab.U8(
        0, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2);
    private static readonly uint8_t* bsize_to_tx_size_cat_bsize_to_tx_size_depth_table = Tab.U8(
        0, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 4, 4, 4, 4,
        2, 2, 3, 3, 4, 4);
    private static readonly TX_SIZE* av1_get_adjusted_tx_size_adjusted_tx_size = Tab.U8(
        TX_4X4, TX_8X8, TX_16X16, TX_32X32, TX_32X32, TX_4X8, TX_8X4, TX_8X16, TX_16X8, TX_16X32, TX_32X16, TX_32X32, TX_32X32, TX_4X16, TX_16X4, TX_8X32,
        TX_32X8, TX_16X32, TX_32X16);

    internal const int USE_B_QUANT_NO_TRELLIS = 1;

    internal const int MAX_MB_PLANE = 3;

    internal const int MAX_DIFFWTD_MASK_BITS = 1;

    internal const int INTERINTRA_WEDGE_SIGN = 0;

    internal const int DEFAULT_INTER_TX_TYPE = DCT_DCT;

    internal const int MAX_PALETTE_BLOCK_WIDTH = 64;

    internal const int MAX_PALETTE_BLOCK_HEIGHT = 64;

    /*!\cond */

    // DIFFWTD_MASK_TYPES should not surpass 1 << MAX_DIFFWTD_MASK_BITS
    // enum (anonymous)
    internal const int DIFFWTD_38 = 0;
    internal const int DIFFWTD_38_INV = 1;
    internal const int DIFFWTD_MASK_TYPES = 2;

    // enum (anonymous)
    internal const int KEY_FRAME = 0;
    internal const int INTER_FRAME = 1;
    internal const int INTRA_ONLY_FRAME = 2;
    internal const int S_FRAME = 3;
    internal const int FRAME_TYPES = 4;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_comp_ref_allowed(BLOCK_SIZE bsize)
    {
  return ((AOMMIN(block_size_wide[bsize], block_size_high[bsize]) >= 8) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_inter_mode(PREDICTION_MODE mode)
    {
  return ((mode >= INTER_MODE_START && mode < INTER_MODE_END) ? 1 : 0);
}


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_inter_singleref_mode(PREDICTION_MODE mode)
    {
  return ((mode >= SINGLE_INTER_MODE_START && mode < SINGLE_INTER_MODE_END) ? 1 : 0);
}
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_inter_compound_mode(PREDICTION_MODE mode)
    {
  return ((mode >= COMP_INTER_MODE_START && mode < COMP_INTER_MODE_END) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static PREDICTION_MODE compound_ref0_mode(PREDICTION_MODE mode)
    {
  /* static compound_ref0_mode_lut hoisted to compound_ref0_mode_lut */
  Debug.Assert((int)((25 * sizeof(PREDICTION_MODE)) / sizeof(PREDICTION_MODE)) == MB_MODE_COUNT);
  Debug.Assert(((is_inter_compound_mode(mode)) != 0) || ((is_inter_singleref_mode(mode)) != 0));
  return compound_ref0_mode_lut[mode];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static PREDICTION_MODE compound_ref1_mode(PREDICTION_MODE mode)
    {
  /* static compound_ref1_mode_lut hoisted to compound_ref1_mode_lut */
  Debug.Assert((int)((25 * sizeof(PREDICTION_MODE)) / sizeof(PREDICTION_MODE)) == MB_MODE_COUNT);
  Debug.Assert((is_inter_compound_mode(mode)) != 0);
  return compound_ref1_mode_lut[mode];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int have_nearmv_in_inter_mode(PREDICTION_MODE mode)
    {
  return ((mode == NEARMV || mode == NEAR_NEARMV || mode == NEAR_NEWMV ||
          mode == NEW_NEARMV) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int have_newmv_in_inter_mode(PREDICTION_MODE mode)
    {
  return ((mode == NEWMV || mode == NEW_NEWMV || mode == NEAREST_NEWMV ||
          mode == NEW_NEARESTMV || mode == NEAR_NEWMV || mode == NEW_NEARMV) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_masked_compound_type(COMPOUND_TYPE type)
    {
  return ((type == COMPOUND_WEDGE || type == COMPOUND_DIFFWTD) ? 1 : 0);
}

    /* For keyframes, intra block modes are predicted by the (already decoded)
       modes for the Y blocks to the left and above us; for interframes, there
       is a single probability table. */



    internal static readonly PREDICTION_MODE* fimode_to_intradir = Tab.U8(
        DC_PRED, V_PRED, H_PRED, D157_PRED, DC_PRED);



    internal const int INTER_TX_SIZE_BUF_LEN = 16;
    internal const int TXK_TYPE_BUF_LEN = 64;
    /*!\endcond */

    /*! \brief Stores the prediction/txfm mode of the current coding block
     */

    /*!\cond */

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_intrabc_block(MB_MODE_INFO* mbmi)
    {
  return mbmi->use_intrabc;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static PREDICTION_MODE get_uv_mode(UV_PREDICTION_MODE mode)
    {
  Debug.Assert(mode < UV_INTRA_MODES);
  /* static get_uv_mode_uv2y hoisted to get_uv_mode_uv2y */
  return get_uv_mode_uv2y[mode];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_inter_block(MB_MODE_INFO* mbmi)
    {
  return ((((is_intrabc_block(mbmi)) != 0) || mbmi->ref_frame[0] > INTRA_FRAME) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int has_second_ref(MB_MODE_INFO* mbmi)
    {
  return ((mbmi->ref_frame[1] > INTRA_FRAME) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int has_uni_comp_refs(MB_MODE_INFO* mbmi)
    {
  return ((((has_second_ref(mbmi)) != 0) && (!((mbmi->ref_frame[0] >= BWDREF_FRAME) ^
                                    (mbmi->ref_frame[1] >= BWDREF_FRAME)))) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static MV_REFERENCE_FRAME comp_ref0(int ref_idx)
    {
  /* static comp_ref0_lut hoisted to comp_ref0_lut */
  Debug.Assert((int)((9 * sizeof(MV_REFERENCE_FRAME)) / sizeof(MV_REFERENCE_FRAME)) == TOTAL_UNIDIR_COMP_REFS);
  return comp_ref0_lut[ref_idx];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static MV_REFERENCE_FRAME comp_ref1(int ref_idx)
    {
  /* static comp_ref1_lut hoisted to comp_ref1_lut */
  Debug.Assert((int)((9 * sizeof(MV_REFERENCE_FRAME)) / sizeof(MV_REFERENCE_FRAME)) == TOTAL_UNIDIR_COMP_REFS);
  return comp_ref1_lut[ref_idx];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_global_mv_block(MB_MODE_INFO* mbmi, TransformationType type)
    {
  PREDICTION_MODE mode = mbmi->mode;
  BLOCK_SIZE bsize = mbmi->bsize;
  int block_size_allowed = ((AOMMIN(block_size_wide[bsize], block_size_high[bsize]) >= 8) ? 1 : 0);
  return (((mode == GLOBALMV || mode == GLOBAL_GLOBALMV) && type > TRANSLATION &&
         (block_size_allowed != 0)) ? 1 : 0);
}

    // enum (anonymous)
    internal const int MV_PRECISION_Q3 = 0;
    internal const int MV_PRECISION_Q4 = 1;





    /*!\endcond */

    /*!\brief Parameters related to Wiener Filter */

    /*!\brief Parameters related to Sgrproj Filter */

    /*!\cond */

    internal const int CFL_MAX_BLOCK_SIZE = (BLOCK_32X32);
    internal const int CFL_BUF_LINE = (32);
    internal const int CFL_BUF_LINE_I128 = (CFL_BUF_LINE >> 3);
    internal const int CFL_BUF_LINE_I256 = (CFL_BUF_LINE >> 4);
    internal const int CFL_BUF_SQUARE = (CFL_BUF_LINE * CFL_BUF_LINE);


    /*!\endcond */

    /*! \brief Variables related to current coding block.
     *
     * This is a common set of variables used by both encoder and decoder.
     * Most/all of the pointers are mere pointers to actual arrays are allocated
     * elsewhere. This is mostly for coding convenience.
     */

    /*!\cond */

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_cur_buf_hbd(MACROBLOCKD* xd)
    {
  _ = xd;
  return 0;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint8_t* get_buf_by_bd(MACROBLOCKD* xd, uint8_t* buf16)
    {
  _ = xd;
  return buf16;
}


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static BitDepthInfo get_bit_depth_info(MACROBLOCKD* xd)
    {
  BitDepthInfo bit_depth_info;
  bit_depth_info.bit_depth = xd->bd;
  bit_depth_info.use_highbitdepth_buf = is_cur_buf_hbd(xd);
  Debug.Assert(IMPLIES((bit_depth_info.use_highbitdepth_buf == 0),
                 bit_depth_info.bit_depth == 8));
  return bit_depth_info;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_sqr_bsize_idx(BLOCK_SIZE bsize)
    {
  switch (bsize) {
    case BLOCK_4X4: return 0;
    case BLOCK_8X8: return 1;
    case BLOCK_16X16: return 2;
    case BLOCK_32X32: return 3;
    case BLOCK_64X64: return 4;
    case BLOCK_128X128: return 5;
    default: return SQR_BLOCK_SIZES;
  }
}

    // For a square block size 'bsize', returns the size of the sub-blocks used by
    // the given partition type. If the partition produces sub-blocks of different
    // sizes, then the function returns the largest sub-block size.
    // Implements the Partition_Subsize lookup table in the spec (Section 9.3.
    // Conversion tables).
    // Note: the input block size should be square.
    // Otherwise it's considered invalid.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static BLOCK_SIZE get_partition_subsize(BLOCK_SIZE bsize, PARTITION_TYPE partition)
    {
  if (partition == PARTITION_INVALID) {
    return BLOCK_INVALID;
  } else {
    int sqr_bsize_idx = get_sqr_bsize_idx(bsize);
    return sqr_bsize_idx >= SQR_BLOCK_SIZES
               ? BLOCK_INVALID
               : subsize_lookup[partition][sqr_bsize_idx];
  }
}

    internal static TX_TYPE intra_mode_to_tx_type(MB_MODE_INFO* mbmi, PLANE_TYPE plane_type)
    {
  /* static intra_mode_to_tx_type__intra_mode_to_tx_type hoisted to intra_mode_to_tx_type__intra_mode_to_tx_type */
  PREDICTION_MODE mode = (plane_type == PLANE_TYPE_Y) ? mbmi->mode : get_uv_mode(mbmi->uv_mode);
  Debug.Assert(mode < INTRA_MODES);
  return intra_mode_to_tx_type__intra_mode_to_tx_type[mode];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_rect_tx(TX_SIZE tx_size)
    { return ((tx_size >= TX_SIZES) ? 1 : 0); }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int block_signals_txsize(BLOCK_SIZE bsize)
    {
  return ((bsize > BLOCK_4X4) ? 1 : 0);
}

    // Number of transform types in each set type
    internal static readonly int* av1_num_ext_tx_set = Tab.I32(
        1, 2, 5, 7, 12, 16);

    internal static readonly A16<int>* av1_ext_tx_used = Tab.Make<A16<int>, int>(
        1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        1, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0,
        1, 1, 1, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0,
        1, 1, 1, 1, 0, 0, 0, 0, 0, 1, 1, 1, 0, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1);

    // The bitmask corresponds to the transform types as defined in
    // enums.h TX_TYPE enumeration type. Setting the bit 0 means to disable
    // the use of the corresponding transform type in that table.
    // The av1_derived_intra_tx_used_flag table is used when
    // use_reduced_intra_txset is set to 2, where one only searches
    // the transform types derived from residual statistics.
    internal static readonly uint16_t* av1_derived_intra_tx_used_flag = Tab.U16(
        0x0209, 0x0403, 0x0805, 0x020F, 0x0009, 0x0009, 0x0009, 0x0805, 0x0403, 0x0205, 0x0403, 0x0805, 0x0209);

    internal static readonly uint16_t* av1_reduced_intra_tx_used_flag = Tab.U16(
        0x080F, 0x040F, 0x080F, 0x020F, 0x080F, 0x040F, 0x080F, 0x080F, 0x040F, 0x080F, 0x040F, 0x080F, 0x0C0E);

    internal static readonly uint16_t* av1_ext_tx_used_flag = Tab.U16(
        0x0001, 0x0201, 0x020F, 0x0E0F, 0x0FFF, 0xFFFF);

    // av1_ext_tx_set_lookup[use_reduced_set][is_inter][tx_size] (EXT_TX_SET_
    // prefix omitted):
    //
    // use_reduced_set = 0
    // TX_SIZE                         | is_inter = 0    | is_inter = 1
    // 4X4, 8X8, 4X8, 8X4, 8X16, 16X8, | DTT4_IDTX_1DDCT | ALL16
    // 4X16, 16X4                      |                 |
    // 16X16                           | DTT4_IDTX       | DTT9_IDTX_1DDCT
    // 32X32, 16X32, 32X16, 8X32, 32X8 | DCTONLY         | DCT_IDTX
    // 64X64, 32X64, 64X32, 16X64,     | DCTONLY         | DCTONLY
    // 64X16                           |                 |
    //
    // use_reduced_set = 1
    // TX_SIZE                         | is_inter = 0    | is_inter = 1
    // 4X4, 8X8, 4X8, 8X4, 8X16, 16X8, | DTT4_IDTX       | DCT_IDTX
    // 4X16, 16X4, 16X16               |                 |
    // 32X32, 16X32, 32X16, 8X32, 32X8 | DCTONLY         | DCT_IDTX
    // 64X64, 32X64, 64X32, 16X64,     | DCTONLY         | DCTONLY
    // 64X16                           |                 |
    //
    // EXT_TX_SET_LIST() expands one row of the table above to all TX_SIZES_ALL
    // entries. Its arguments are the sets for the four groups of sizes, in the
    // order of the rows above: s4, s16 (16X16), s32 and s64.
    internal static readonly A2<A19<TxSetType>>* av1_ext_tx_set_lookup = Tab.Make<A2<A19<TxSetType>>, byte>(
        EXT_TX_SET_DTT4_IDTX_1DDCT, EXT_TX_SET_DTT4_IDTX_1DDCT, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DTT4_IDTX_1DDCT, EXT_TX_SET_DTT4_IDTX_1DDCT, EXT_TX_SET_DTT4_IDTX_1DDCT, EXT_TX_SET_DTT4_IDTX_1DDCT, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DTT4_IDTX_1DDCT, EXT_TX_SET_DTT4_IDTX_1DDCT, EXT_TX_SET_DCTONLY,
        EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_ALL16, EXT_TX_SET_ALL16, EXT_TX_SET_DTT9_IDTX_1DDCT, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_ALL16, EXT_TX_SET_ALL16, EXT_TX_SET_ALL16, EXT_TX_SET_ALL16, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY,
        EXT_TX_SET_ALL16, EXT_TX_SET_ALL16, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DCTONLY,
        EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DTT4_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX,
        EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCT_IDTX, EXT_TX_SET_DCTONLY, EXT_TX_SET_DCTONLY);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TxSetType av1_get_ext_tx_set_type(TX_SIZE tx_size, int is_inter, int use_reduced_set)
    {
  Debug.Assert(tx_size < TX_SIZES_ALL);
  return av1_ext_tx_set_lookup[((use_reduced_set != 0) ? 1 : 0)][((is_inter != 0) ? 1 : 0)][tx_size];
}

    // Maps tx set types to the indices.
    internal static readonly A6<int>* ext_tx_set_index = Tab.Make<A6<int>, int>(
        0, -1, 2, 1, -1, -1, 0, 3, -1, -1, 2, 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_ext_tx_set(TX_SIZE tx_size, int is_inter, int use_reduced_set)
    {
  TxSetType set_type = av1_get_ext_tx_set_type(tx_size, is_inter, use_reduced_set);
  return ext_tx_set_index[is_inter][set_type];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_ext_tx_types(TX_SIZE tx_size, int is_inter, int use_reduced_set)
    {
  int set_type = av1_get_ext_tx_set_type(tx_size, is_inter, use_reduced_set);
  return av1_num_ext_tx_set[set_type];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_SIZE tx_size_from_tx_mode(BLOCK_SIZE bsize, TX_MODE tx_mode)
    {
  TX_SIZE largest_tx_size = tx_mode_to_biggest_tx_size[tx_mode];
  TX_SIZE max_rect_tx_size = max_txsize_rect_lookup[bsize];
  if (bsize == BLOCK_4X4)
    return (byte)(AOMMIN(max_txsize_lookup[bsize], largest_tx_size));
  if (txsize_sqr_map[max_rect_tx_size] <= largest_tx_size)
    return max_rect_tx_size;
  else
    return largest_tx_size;
}

    internal static readonly uint8_t* mode_to_angle_map = Tab.U8(
        0, 90, 180, 45, 135, 113, 157, 203, 67, 0, 0, 0, 0);

    // Converts block_index for given transform size to index of the block in raster
    // order.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_block_index_to_raster_order(TX_SIZE tx_size, int block_idx)
    {
  // For transform size 4x8, the possible block_idx values are 0 & 2, because
  // block_idx values are incremented in steps of size 'tx_width_unit x
  // tx_height_unit'. But, for this transform size, block_idx = 2 corresponds to
  // block number 1 in raster order, inside an 8x8 MI block.
  // For any other transform size, the two indices are equivalent.
  return (tx_size == TX_4X8 && block_idx == 2) ? 1 : block_idx;
}

    // Inverse of above function.
    // Note: only implemented for transform sizes 4x4, 4x8 and 8x4 right now.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_raster_order_to_block_index(TX_SIZE tx_size, int raster_order)
    {
  Debug.Assert(tx_size == TX_4X4 || tx_size == TX_4X8 || tx_size == TX_8X4);
  // We ensure that block indices are 0 & 2 if tx size is 4x8 or 8x4.
  return (tx_size == TX_4X4) ? raster_order : (raster_order > 0) ? 2 : 0;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_TYPE get_default_tx_type(PLANE_TYPE plane_type, MACROBLOCKD* xd, TX_SIZE tx_size, int use_screen_content_tools)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];

  if (((is_inter_block(mbmi)) != 0) || plane_type != PLANE_TYPE_Y ||
      ((xd->lossless[mbmi->segment_id]) != 0) || tx_size >= TX_32X32 ||
      (use_screen_content_tools != 0))
    return DEFAULT_INTER_TX_TYPE;

  return intra_mode_to_tx_type(mbmi, plane_type);
}

    // Implements the get_plane_residual_size() function in the spec (Section
    // 5.11.38. Get plane residual size function).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static BLOCK_SIZE get_plane_block_size(BLOCK_SIZE bsize, int subsampling_x, int subsampling_y)
    {
  Debug.Assert(bsize < BLOCK_SIZES_ALL);
  Debug.Assert(subsampling_x >= 0 && subsampling_x < 2);
  Debug.Assert(subsampling_y >= 0 && subsampling_y < 2);
  return av1_ss_size_lookup[bsize][subsampling_x][subsampling_y];
}

    /*
     * Logic to generate the lookup tables:
     *
     * TX_SIZE txs = max_txsize_rect_lookup[bsize];
     * for (int level = 0; level < MAX_VARTX_DEPTH - 1; ++level)
     *   txs = sub_tx_size_map[txs];
     * const int tx_w_log2 = tx_size_wide_log2[txs] - MI_SIZE_LOG2;
     * const int tx_h_log2 = tx_size_high_log2[txs] - MI_SIZE_LOG2;
     * const int bw_uint_log2 = mi_size_wide_log2[bsize];
     * const int stride_log2 = bw_uint_log2 - tx_w_log2;
     */
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_txb_size_index(BLOCK_SIZE bsize, int blk_row, int blk_col)
    {
  /* static av1_get_txb_size_index_tw_w_log2_table hoisted to av1_get_txb_size_index_tw_w_log2_table */
  /* static av1_get_txb_size_index_tw_h_log2_table hoisted to av1_get_txb_size_index_tw_h_log2_table */
  /* static av1_get_txb_size_index_stride_log2_table hoisted to av1_get_txb_size_index_stride_log2_table */
  int index = ((blk_row >> av1_get_txb_size_index_tw_h_log2_table[bsize]) << av1_get_txb_size_index_stride_log2_table[bsize]) +
      (blk_col >> av1_get_txb_size_index_tw_w_log2_table[bsize]);
  Debug.Assert(index < INTER_TX_SIZE_BUF_LEN);
  return index;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void update_txk_array(MACROBLOCKD* xd, int blk_row, int blk_col, TX_SIZE tx_size, TX_TYPE tx_type)
    {
  int stride = xd->tx_type_map_stride;
  xd->tx_type_map[blk_row * stride + blk_col] = tx_type;

  int txw = tx_size_wide_unit[tx_size];
  int txh = tx_size_high_unit[tx_size];
  // The 16x16 unit is due to the constraint from tx_64x64 which sets the
  // maximum tx size for chroma as 32x32. Coupled with 4x1 transform block
  // size, the constraint takes effect in 32x16 / 16x32 size too. To solve
  // the intricacy, cover all the 16x16 units inside a 64 level transform.
  if (txw == tx_size_wide_unit[TX_64X64] ||
      txh == tx_size_high_unit[TX_64X64]) {
    int tx_unit = tx_size_wide_unit[TX_16X16];
    for (int idy = 0; idy < txh; idy += tx_unit) {
      for (int idx = 0; idx < txw; idx += tx_unit) {
        xd->tx_type_map[(blk_row + idy) * stride + blk_col + idx] = tx_type;
      }
    }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_TYPE av1_get_tx_type(MACROBLOCKD* xd, PLANE_TYPE plane_type, int blk_row, int blk_col, TX_SIZE tx_size, int reduced_tx_set)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  if (((xd->lossless[mbmi->segment_id]) != 0) || txsize_sqr_up_map[tx_size] > TX_32X32) {
    return DCT_DCT;
  }

  TX_TYPE tx_type;
  if (plane_type == PLANE_TYPE_Y) {
    tx_type = xd->tx_type_map[blk_row * xd->tx_type_map_stride + blk_col];
  } else {
    if ((is_inter_block(mbmi)) != 0) {
      // scale back to y plane's coordinate
      MACROBLOCKD_PLANE* pd = &xd->plane[plane_type];
      blk_row <<= pd->subsampling_y;
      blk_col <<= pd->subsampling_x;
      tx_type = xd->tx_type_map[blk_row * xd->tx_type_map_stride + blk_col];
    } else {
      // In intra mode, uv planes don't share the same prediction mode as y
      // plane, so the tx_type should not be shared
      tx_type = intra_mode_to_tx_type(mbmi, PLANE_TYPE_UV);
    }
    TxSetType tx_set_type = av1_get_ext_tx_set_type(tx_size, is_inter_block(mbmi), reduced_tx_set);
    if (av1_ext_tx_used[tx_set_type][tx_type] == 0) tx_type = DCT_DCT;
  }
  Debug.Assert(tx_type < TX_TYPES);
  Debug.Assert(av1_ext_tx_used[av1_get_ext_tx_set_type(tx_size, is_inter_block(mbmi),
                                                 reduced_tx_set)][tx_type] != 0);
  return tx_type;
}

    /*
     * Logic to generate the lookup table:
     *
     * TX_SIZE tx_size = max_txsize_rect_lookup[bsize];
     * int depth = 0;
     * while (depth < MAX_TX_DEPTH && tx_size != TX_4X4) {
     *   depth++;
     *   tx_size = sub_tx_size_map[tx_size];
     * }
     */
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int bsize_to_max_depth(BLOCK_SIZE bsize)
    {
  /* static bsize_to_max_depth_bsize_to_max_depth_table hoisted to bsize_to_max_depth_bsize_to_max_depth_table */
  return bsize_to_max_depth_bsize_to_max_depth_table[bsize];
}

    /*
     * Logic to generate the lookup table:
     *
     * TX_SIZE tx_size = max_txsize_rect_lookup[bsize];
     * assert(tx_size != TX_4X4);
     * int depth = 0;
     * while (tx_size != TX_4X4) {
     *   depth++;
     *   tx_size = sub_tx_size_map[tx_size];
     * }
     * assert(depth < 10);
     */
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int bsize_to_tx_size_cat(BLOCK_SIZE bsize)
    {
  Debug.Assert(bsize < BLOCK_SIZES_ALL);
  /* static bsize_to_tx_size_cat_bsize_to_tx_size_depth_table hoisted to bsize_to_tx_size_cat_bsize_to_tx_size_depth_table */
  int depth = bsize_to_tx_size_cat_bsize_to_tx_size_depth_table[bsize];
  Debug.Assert(depth <= MAX_TX_CATS);
  return depth - 1;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_SIZE depth_to_tx_size(int depth, BLOCK_SIZE bsize)
    {
  TX_SIZE max_tx_size = max_txsize_rect_lookup[bsize];
  TX_SIZE tx_size = max_tx_size;
  for (int d = 0; d < depth; ++d) tx_size = sub_tx_size_map[tx_size];
  return tx_size;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_SIZE av1_get_adjusted_tx_size(TX_SIZE tx_size)
    {
  /* static av1_get_adjusted_tx_size_adjusted_tx_size hoisted to av1_get_adjusted_tx_size_adjusted_tx_size */
  Debug.Assert(tx_size < TX_SIZES_ALL);
  return av1_get_adjusted_tx_size_adjusted_tx_size[tx_size];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_SIZE av1_get_max_uv_txsize(BLOCK_SIZE bsize, int subsampling_x, int subsampling_y)
    {
  BLOCK_SIZE plane_bsize = get_plane_block_size(bsize, subsampling_x, subsampling_y);
  Debug.Assert(plane_bsize < BLOCK_SIZES_ALL);
  TX_SIZE uv_tx = max_txsize_rect_lookup[plane_bsize];
  return av1_get_adjusted_tx_size(uv_tx);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_SIZE av1_get_tx_size(int plane, MACROBLOCKD* xd)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  if ((xd->lossless[mbmi->segment_id]) != 0) return TX_4X4;
  if (plane == 0) return mbmi->tx_size;
  MACROBLOCKD_PLANE* pd = &xd->plane[plane];
  return av1_get_max_uv_txsize(mbmi->bsize, pd->subsampling_x,
                               pd->subsampling_y);
}

    internal const int MAX_INTERINTRA_SB_SQUARE = 32 * 32;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_interintra_mode(MB_MODE_INFO* mbmi)
    {
  return ((mbmi->ref_frame[0] > INTRA_FRAME &&
          mbmi->ref_frame[1] == INTRA_FRAME) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_interintra_allowed_bsize(BLOCK_SIZE bsize)
    {
  return (((bsize >= BLOCK_8X8) && (bsize <= BLOCK_32X32)) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_interintra_allowed_mode(PREDICTION_MODE mode)
    {
  return (((mode >= SINGLE_INTER_MODE_START) && (mode < SINGLE_INTER_MODE_END)) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_interintra_allowed_ref(MV_REFERENCE_FRAME* rf)
    {
  return (((rf[0] > INTRA_FRAME) && (rf[1] <= INTRA_FRAME)) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_interintra_allowed(MB_MODE_INFO* mbmi)
    {
  return ((((is_interintra_allowed_bsize(mbmi->bsize)) != 0) &&
         ((is_interintra_allowed_mode(mbmi->mode)) != 0) &&
         ((is_interintra_allowed_ref(mbmi->ref_frame)) != 0)) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_interintra_allowed_bsize_group(int group)
    {
  int i;
  for (i = 0; i < BLOCK_SIZES_ALL; i++) {
    if (size_group_lookup[i] == group &&
        ((is_interintra_allowed_bsize((BLOCK_SIZE)i)) != 0)) {
      return 1;
    }
  }
  return 0;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_interintra_pred(MB_MODE_INFO* mbmi)
    {
  return ((mbmi->ref_frame[0] > INTRA_FRAME &&
         mbmi->ref_frame[1] == INTRA_FRAME && ((is_interintra_allowed(mbmi)) != 0)) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_vartx_max_txsize(MACROBLOCKD* xd, BLOCK_SIZE bsize, int plane)
    {
  if ((xd->lossless[xd->mi[0]->segment_id]) != 0) return TX_4X4;
  TX_SIZE max_txsize = max_txsize_rect_lookup[bsize];
  if (plane == 0) return max_txsize;            // luma
  return av1_get_adjusted_tx_size(max_txsize);  // chroma
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_motion_variation_allowed_bsize(BLOCK_SIZE bsize)
    {
  Debug.Assert(bsize < BLOCK_SIZES_ALL);
  return ((AOMMIN(block_size_wide[bsize], block_size_high[bsize]) >= 8) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_motion_variation_allowed_compound(MB_MODE_INFO* mbmi)
    {
  return (((has_second_ref(mbmi)) == 0) ? 1 : 0);
}

    // input: log2 of length, 0(4), 1(8), ...
    internal static readonly int* max_neighbor_obmc = Tab.I32(
        0, 1, 2, 3, 4, 4);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int check_num_overlappable_neighbors(MB_MODE_INFO* mbmi)
    {
  return ((mbmi->overlappable_neighbors != 0) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static MOTION_MODE motion_mode_allowed(WarpedMotionParams* gm_params, MACROBLOCKD* xd, MB_MODE_INFO* mbmi, int allow_warped_motion)
    {
  if ((check_num_overlappable_neighbors(mbmi)) == 0) return SIMPLE_TRANSLATION;
  if (xd->cur_frame_force_integer_mv == 0) {
    TransformationType gm_type = gm_params[mbmi->ref_frame[0]].wmtype;
    if ((is_global_mv_block(mbmi, gm_type)) != 0) return SIMPLE_TRANSLATION;
  }
  if (((is_motion_variation_allowed_bsize(mbmi->bsize)) != 0) &&
      ((is_inter_mode(mbmi->mode)) != 0) && mbmi->ref_frame[1] != INTRA_FRAME &&
      ((is_motion_variation_allowed_compound(mbmi)) != 0)) {
    Debug.Assert((has_second_ref(mbmi)) == 0);
    if (mbmi->num_proj_ref >= 1 && (allow_warped_motion != 0) &&
        ((xd->cur_frame_force_integer_mv) == 0) &&
        ((av1_is_scaled(xd->block_ref_scale_factors[0])) == 0)) {
      return WARPED_CAUSAL;
    }
    return OBMC_CAUSAL;
  }
  return SIMPLE_TRANSLATION;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_neighbor_overlappable(MB_MODE_INFO* mbmi)
    {
  return (is_inter_block(mbmi));
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_allow_palette(int allow_screen_content_tools, BLOCK_SIZE sb_type)
    {
  Debug.Assert(sb_type < BLOCK_SIZES_ALL);
  return (((allow_screen_content_tools != 0) &&
         block_size_wide[sb_type] <= MAX_PALETTE_BLOCK_WIDTH &&
         block_size_high[sb_type] <= MAX_PALETTE_BLOCK_HEIGHT &&
         sb_type >= BLOCK_8X8) ? 1 : 0);
}

    // Returns sub-sampled dimensions of the given block.
    // The output values for 'rows_within_bounds' and 'cols_within_bounds' will
    // differ from 'height' and 'width' when part of the block is outside the
    // right
    // and/or bottom image boundary.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void av1_get_block_dimensions(BLOCK_SIZE bsize, int plane, MACROBLOCKD* xd, int* width, int* height, int* rows_within_bounds, int* cols_within_bounds)
    {
  int block_height = block_size_high[bsize];
  int block_width = block_size_wide[bsize];
  int block_rows = (xd->mb_to_bottom_edge >= 0)
                             ? block_height
                             : (xd->mb_to_bottom_edge >> 3) + block_height;
  int block_cols = (xd->mb_to_right_edge >= 0)
                             ? block_width
                             : (xd->mb_to_right_edge >> 3) + block_width;
  MACROBLOCKD_PLANE* pd = &xd->plane[plane];
  Debug.Assert(IMPLIES(plane == PLANE_TYPE_Y, pd->subsampling_x == 0));
  Debug.Assert(IMPLIES(plane == PLANE_TYPE_Y, pd->subsampling_y == 0));
  Debug.Assert(block_width >= block_cols);
  Debug.Assert(block_height >= block_rows);
  int plane_block_width = block_width >> pd->subsampling_x;
  int plane_block_height = block_height >> pd->subsampling_y;
  // Special handling for chroma sub8x8.
  int is_chroma_sub8_x = ((plane > 0 && plane_block_width < 4) ? 1 : 0);
  int is_chroma_sub8_y = ((plane > 0 && plane_block_height < 4) ? 1 : 0);
  if (width != null) {
    *width = plane_block_width + 2 * is_chroma_sub8_x;
    Debug.Assert(*width >= 0);
  }
  if (height != null) {
    *height = plane_block_height + 2 * is_chroma_sub8_y;
    Debug.Assert(*height >= 0);
  }
  if (rows_within_bounds != null) {
    *rows_within_bounds =
        (block_rows >> pd->subsampling_y) + 2 * is_chroma_sub8_y;
    Debug.Assert(*rows_within_bounds >= 0);
  }
  if (cols_within_bounds != null) {
    *cols_within_bounds =
        (block_cols >> pd->subsampling_x) + 2 * is_chroma_sub8_x;
    Debug.Assert(*cols_within_bounds >= 0);
  }
}

    /* clang-format off */
    // Pointer to a three-dimensional array whose first dimension is PALETTE_SIZES.
    // Pointer to a const three-dimensional array whose first dimension is
    // PALETTE_SIZES.
    /* clang-format on */


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_nontrans_global_motion(MACROBLOCKD* xd, MB_MODE_INFO* mbmi)
    {
  int @ref;

  // First check if all modes are GLOBALMV
  if (mbmi->mode != GLOBALMV && mbmi->mode != GLOBAL_GLOBALMV) return 0;

  if (AOMMIN(mi_size_wide[mbmi->bsize], mi_size_high[mbmi->bsize]) < 2)
    return 0;

  // Now check if all global motion is non translational
  for (@ref = 0; @ref < 1 + has_second_ref(mbmi); ++@ref) {
    if (xd->global_motion[mbmi->ref_frame[@ref]].wmtype == TRANSLATION) return 0;
  }
  return 1;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static PLANE_TYPE get_plane_type(int plane)
    {
  return (byte)((plane == 0) ? PLANE_TYPE_Y : PLANE_TYPE_UV);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_get_max_eob(TX_SIZE tx_size)
    {
  if (tx_size == TX_64X64 || tx_size == TX_64X32 || tx_size == TX_32X64) {
    return 1024;
  }
  if (tx_size == TX_16X64 || tx_size == TX_64X16) {
    return 512;
  }
  return tx_size_2d[tx_size];
}

    /*!\endcond */

    // ---- blockd.c ----

    internal static PREDICTION_MODE av1_left_block_mode(MB_MODE_INFO* left_mi)
    {
  if (left_mi == null) return DC_PRED;
  Debug.Assert(((is_inter_block(left_mi)) == 0) || ((is_intrabc_block(left_mi)) != 0));
  return left_mi->mode;
}

    internal static PREDICTION_MODE av1_above_block_mode(MB_MODE_INFO* above_mi)
    {
  if (above_mi == null) return DC_PRED;
  Debug.Assert(((is_inter_block(above_mi)) == 0) || ((is_intrabc_block(above_mi)) != 0));
  return above_mi->mode;
}

    internal static void av1_set_entropy_contexts(MACROBLOCKD* xd, MACROBLOCKD_PLANE* pd, int plane, BLOCK_SIZE plane_bsize, TX_SIZE tx_size, int has_eob, int aoff, int loff)
    {
  ENTROPY_CONTEXT* a = pd->above_entropy_context + aoff;
  ENTROPY_CONTEXT* l = pd->left_entropy_context + loff;
  int txs_wide = tx_size_wide_unit[tx_size];
  int txs_high = tx_size_high_unit[tx_size];

  // above
  if ((has_eob != 0) && xd->mb_to_right_edge < 0) {
    int blocks_wide = max_block_wide(xd, plane_bsize, plane);
    int above_contexts = AOMMIN(txs_wide, blocks_wide - aoff);
    memset(a, has_eob, sizeof(ENTROPY_CONTEXT) * above_contexts);
    memset(a + above_contexts, 0, sizeof(ENTROPY_CONTEXT) * (txs_wide - above_contexts));
  } else {
    memset(a, has_eob, sizeof(ENTROPY_CONTEXT) * txs_wide);
  }

  // left
  if ((has_eob != 0) && xd->mb_to_bottom_edge < 0) {
    int blocks_high = max_block_high(xd, plane_bsize, plane);
    int left_contexts = AOMMIN(txs_high, blocks_high - loff);
    memset(l, has_eob, sizeof(ENTROPY_CONTEXT) * left_contexts);
    memset(l + left_contexts, 0, sizeof(ENTROPY_CONTEXT) * (txs_high - left_contexts));
  } else {
    memset(l, has_eob, sizeof(ENTROPY_CONTEXT) * txs_high);
  }
}
    internal static void av1_reset_entropy_context(MACROBLOCKD* xd, BLOCK_SIZE bsize, int num_planes)
    {
  Debug.Assert(bsize < BLOCK_SIZES_ALL);
  int nplanes = 1 + (num_planes - 1) * ((xd->is_chroma_ref) ? 1 : 0);
  for (int i = 0; i < nplanes; i++) {
    MACROBLOCKD_PLANE* pd = &xd->plane[i];
    BLOCK_SIZE plane_bsize = get_plane_block_size(bsize, pd->subsampling_x, pd->subsampling_y);
    int txs_wide = mi_size_wide[plane_bsize];
    int txs_high = mi_size_high[plane_bsize];
    memset(pd->above_entropy_context, 0, sizeof(ENTROPY_CONTEXT) * txs_wide);
    memset(pd->left_entropy_context, 0, sizeof(ENTROPY_CONTEXT) * txs_high);
  }
}

    internal static void av1_reset_loop_filter_delta(MACROBLOCKD* xd, int num_planes)
    {
  xd->delta_lf_from_base = 0;
  int frame_lf_count = num_planes > 1 ? FRAME_LF_COUNT : FRAME_LF_COUNT - 2;
  for (int lf_id = 0; lf_id < frame_lf_count; ++lf_id) xd->delta_lf[lf_id] = 0;
}

    internal static void av1_reset_loop_restoration(MACROBLOCKD* xd, int num_planes)
    {
  for (int p = 0; p < num_planes; ++p) {
    set_default_wiener(((WienerInfo*)&(xd->wiener_info)) + p);
    set_default_sgrproj(((SgrprojInfo*)&(xd->sgrproj_info)) + p);
  }
}

    internal static void av1_setup_block_planes(MACROBLOCKD* xd, int ss_x, int ss_y, int num_planes)
    {
  int i;

  for (i = 0; i < num_planes; i++) {
    xd->plane[i].plane_type = get_plane_type(i);
    xd->plane[i].subsampling_x = (i != 0) ? ss_x : 0;
    xd->plane[i].subsampling_y = (i != 0) ? ss_y : 0;
  }
  for (i = num_planes; i < MAX_MB_PLANE; i++) {
    xd->plane[i].subsampling_x = 1;
    xd->plane[i].subsampling_y = 1;
  }
}
}

internal unsafe struct BUFFER_SET
{
    public P3<uint8_t> plane;
    public fixed int stride[MAX_MB_PLANE];
}

internal unsafe struct PALETTE_MODE_INFO
{
    public fixed uint16_t palette_colors[3 * PALETTE_MAX_SIZE];
    public fixed uint8_t palette_size[2];
}

internal unsafe struct FILTER_INTRA_MODE_INFO
{
    public FILTER_INTRA_MODE filter_intra_mode;
    public uint8_t use_filter_intra;
}

internal unsafe struct RD_STATS
{
    public int rate;
    public int zero_rate;
    public int64_t dist;
    public int64_t rdcost;
    public int64_t sse;
    public uint8_t skip_txfm;
}

// This struct is used to group function args that are commonly
// sent together in functions related to interinter compound modes
internal unsafe struct INTERINTER_COMPOUND_DATA
{
    public uint8_t* seg_mask;
    public int8_t wedge_index;
    public int8_t wedge_sign;
    public DIFFWTD_MASK_TYPE mask_type;
    public COMPOUND_TYPE type;
}

internal unsafe struct MB_MODE_INFO
{
    public BLOCK_SIZE bsize;
    public PARTITION_TYPE partition;
    public PREDICTION_MODE mode;
    public UV_PREDICTION_MODE uv_mode;
    public int current_qindex;
    public A2<int_mv> mv;
    public fixed MV_REFERENCE_FRAME ref_frame[2];
    public int_interpfilters interp_filters;
    public MOTION_MODE motion_mode;
    public uint8_t num_proj_ref;
    public uint8_t overlappable_neighbors;
    public WarpedMotionParams wm_params;
    public INTERINTRA_MODE interintra_mode;
    public int8_t interintra_wedge_index;
    public INTERINTER_COMPOUND_DATA interinter_comp;
    public fixed int8_t angle_delta[PLANE_TYPES];
    public FILTER_INTRA_MODE_INFO filter_intra_mode_info;
    public int8_t cfl_alpha_signs;
    public uint8_t cfl_alpha_idx;
    public PALETTE_MODE_INFO palette_mode_info;
    public uint8_t skip_txfm;
    public TX_SIZE tx_size;
    public fixed TX_SIZE inter_tx_size[INTER_TX_SIZE_BUF_LEN];
    public int8_t delta_lf_from_base;
    public fixed int8_t delta_lf[FRAME_LF_COUNT];
    public uint8_t segment_id;
    public uint8_t seg_id_predicted;
    public uint8_t ref_mv_idx;
    public uint8_t skip_mode;
    public uint8_t use_intrabc;
    public uint8_t comp_group_idx;
    public uint8_t compound_idx;
    public uint8_t use_wedge_interintra;
    public int8_t cdef_strength;
}

internal unsafe struct buf_2d
{
    public uint8_t* buf;
    public uint8_t* buf0;
    public int width;
    public int height;
    public int stride;
}

internal unsafe struct eob_info
{
    public uint16_t eob;
    public uint16_t max_scan_line;
}

internal unsafe struct CB_BUFFER
{
    public A3<A16384<tran_low_t>> dqcoeff;
    public A3<A1024<eob_info>> eob_data;
    public A2<A16384<uint8_t>> color_index_map;
}

internal unsafe struct MACROBLOCKD_PLANE
{
    public PLANE_TYPE plane_type;
    public int subsampling_x;
    public int subsampling_y;
    public buf_2d dst;
    public A2<buf_2d> pre;
    public ENTROPY_CONTEXT* above_entropy_context;
    public ENTROPY_CONTEXT* left_entropy_context;
    public A8<A2<int16_t>> seg_dequant_QTX;
    public uint8_t* color_index_map;
    public uint8_t width;
    public uint8_t height;
    public A8<P19<qm_val_t>> seg_iqmatrix;
    public A8<P19<qm_val_t>> seg_qmatrix;
}

internal unsafe struct WienerInfo
{
    public InterpKernel vfilter;
    public InterpKernel hfilter;
}

internal unsafe struct SgrprojInfo
{
    public int ep;
    public fixed int xqd[2];
}

internal unsafe struct CFL_CTX
{
    public fixed uint16_t recon_buf_q3[CFL_BUF_SQUARE];
    public fixed int16_t ac_buf_q3[CFL_BUF_SQUARE];
    public fixed bool dc_pred_is_cached[CFL_PRED_PLANES];
    public bool use_dc_pred_cache;
    public A2<A32<int16_t>> dc_pred_cache;
    public int buf_height;
    public int buf_width;
    public int are_parameters_computed;
    public int subsampling_x;
    public int subsampling_y;
    public int store_y;
}

internal unsafe struct DIST_WTD_COMP_PARAMS
{
    public int use_dist_wtd_comp_avg;
    public int fwd_offset;
    public int bck_offset;
}

internal unsafe struct MACROBLOCKD
{
    public int mi_row;
    public int mi_col;
    public int mi_stride;
    public bool is_chroma_ref;
    public A3<MACROBLOCKD_PLANE> plane;
    public TileInfo tile;
    public MB_MODE_INFO** mi;
    public bool up_available;
    public bool left_available;
    public bool chroma_up_available;
    public bool chroma_left_available;
    public MB_MODE_INFO* left_mbmi;
    public MB_MODE_INFO* above_mbmi;
    public MB_MODE_INFO* chroma_left_mbmi;
    public MB_MODE_INFO* chroma_above_mbmi;
    public uint8_t* tx_type_map;
    public int tx_type_map_stride;
    public int mb_to_left_edge;
    public int mb_to_right_edge;
    public int mb_to_top_edge;
    public int mb_to_bottom_edge;
    public P2<scale_factors> block_ref_scale_factors;
    public YV12_BUFFER_CONFIG* cur_buf;
    public P3<ENTROPY_CONTEXT> above_entropy_context;
    public A3<A32<ENTROPY_CONTEXT>> left_entropy_context;
    public PARTITION_CONTEXT* above_partition_context;
    public fixed PARTITION_CONTEXT left_partition_context[MAX_MIB_SIZE];
    public TXFM_CONTEXT* above_txfm_context;
    public TXFM_CONTEXT* left_txfm_context;
    public fixed TXFM_CONTEXT left_txfm_context_buffer[MAX_MIB_SIZE];
    public A3<WienerInfo> wiener_info;
    public A3<SgrprojInfo> sgrproj_info;
    public uint8_t width;
    public uint8_t height;
    public A29<A8<CANDIDATE_MV>> ref_mv_stack;
    public A29<A8<uint16_t>> weight;
    public bool is_last_vertical_rect;
    public bool is_first_horizontal_rect;
    public fixed uint8_t neighbors_ref_counts[REF_FRAMES];
    public FRAME_CONTEXT* tile_ctx;
    public int bd;
    public fixed int qindex[MAX_SEGMENTS];
    public fixed int lossless[MAX_SEGMENTS];
    public int current_base_qindex;
    public int cur_frame_force_integer_mv;
    public aom_internal_error_info* error_info;
    public WarpedMotionParams* global_motion;
    public int8_t delta_lf_from_base;
    public fixed int8_t delta_lf[FRAME_LF_COUNT];
    public fixed bool cdef_transmitted[4];
    public uint8_t* seg_mask;
    public CFL_CTX cfl;
    public fixed uint16_t color_index_map_offset[2];
    public CONV_BUF_TYPE* tmp_conv_dst;
    public P2<uint8_t> tmp_obmc_bufs;
    public uint8_t* tmp_upsample_pred;
}

internal unsafe struct BitDepthInfo
{
    public int bit_depth;
    public int use_highbitdepth_buf;
}

internal unsafe struct Av1ColorMapParam
{
    public int rows;
    public int cols;
    public int n_colors;
    public int plane_width;
    public int plane_height;
    public uint8_t* color_map;
    public MapCdf map_cdf;
    public ColorCost color_cost;
}
