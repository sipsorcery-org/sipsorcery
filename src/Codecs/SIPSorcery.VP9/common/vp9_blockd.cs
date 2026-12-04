//-----------------------------------------------------------------------------
// Filename: vp9_blockd.cs
//
// Description: Port of:
//  - vp9/common/vp9_blockd.h
//  - vp9/common/vp9_blockd.c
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

internal static unsafe partial class vp9_blockd
{
    // ---- vp9_blockd.h ----

    internal const int MAX_MB_PLANE = 3;

    // enum FRAME_TYPE
    internal const int KEY_FRAME = 0;
    internal const int INTER_FRAME = 1;
    internal const int FRAME_TYPES = 2;

    internal static int is_inter_mode(PREDICTION_MODE mode)
    {
  return ((mode >= NEARESTMV && mode <= NEWMV) ? 1 : 0);
}

    /* For keyframes, intra block modes are predicted by the (already decoded)
       modes for the Y blocks to the left and above us; for interframes, there
       is a single probability table. */


    // Note that the rate-distortion optimization loop, bit-stream writer, and
    // decoder implementation modules critically rely on the defined entry values
    // specified herein. They should be refactored concurrently.

    internal const int NO_REF_FRAME = (-1);
    internal const int INTRA_FRAME = 0;
    internal const int LAST_FRAME = 1;
    internal const int GOLDEN_FRAME = 2;
    internal const int ALTREF_FRAME = 3;
    internal const int MAX_REF_FRAMES = 4;
    internal const int MAX_INTER_REF_FRAMES = 3;

    internal static int mv_ref_frame_to_inter_ref_idx(MV_REFERENCE_FRAME mv_ref_frame)
    {
  Debug.Assert(mv_ref_frame >= LAST_FRAME && mv_ref_frame < MAX_REF_FRAMES);
  return mv_ref_frame - 1;
}


    internal static PREDICTION_MODE get_y_mode(MODE_INFO* mi, int block)
    {
  return mi->sb_type < BLOCK_8X8 ? mi->bmi[block].as_mode : mi->mode;
}

    internal static int is_inter_block(MODE_INFO* mi)
    {
  return ((mi->ref_frame[0] > INTRA_FRAME) ? 1 : 0);
}

    internal static int has_second_ref(MODE_INFO* mi)
    {
  return ((mi->ref_frame[1] > INTRA_FRAME) ? 1 : 0);
}

    // enum mv_precision
    internal const int MV_PRECISION_Q3 = 0;
    internal const int MV_PRECISION_Q4 = 1;





    internal static PLANE_TYPE get_plane_type(int plane)
    {
  return (PLANE_TYPE)((plane > 0) ? 1 : 0);
}

    internal static BLOCK_SIZE get_subsize(BLOCK_SIZE bsize, PARTITION_TYPE partition)
    {
  return subsize_lookup[partition][bsize];
}

    internal static TX_TYPE get_tx_type(PLANE_TYPE plane_type, MACROBLOCKD* xd)
    {
  MODE_INFO* mi = xd->mi[0];

  if (plane_type != PLANE_TYPE_Y || ((xd->lossless) != 0) || ((is_inter_block(mi)) != 0))
    return DCT_DCT;

  return intra_mode_to_tx_type_lookup[mi->mode];
}

    internal static TX_TYPE get_tx_type_4x4(PLANE_TYPE plane_type, MACROBLOCKD* xd, int ib)
    {
  MODE_INFO* mi = xd->mi[0];

  if (plane_type != PLANE_TYPE_Y || ((xd->lossless) != 0) || ((is_inter_block(mi)) != 0))
    return DCT_DCT;

  return intra_mode_to_tx_type_lookup[get_y_mode(mi, ib)];
}

    internal static TX_SIZE get_uv_tx_size(MODE_INFO* mi, macroblockd_plane* pd)
    {
  Debug.Assert(mi->sb_type < BLOCK_8X8 ||
         ss_size_lookup[mi->sb_type][pd->subsampling_x][pd->subsampling_y] !=
             BLOCK_INVALID);
  return uv_txsize_lookup[mi->sb_type][mi->tx_size][pd->subsampling_x]
                         [pd->subsampling_y];
}

    internal static BLOCK_SIZE get_plane_block_size(BLOCK_SIZE bsize, macroblockd_plane* pd)
    {
  return ss_size_lookup[bsize][pd->subsampling_x][pd->subsampling_y];
}

    internal static void reset_skip_context(MACROBLOCKD* xd, BLOCK_SIZE bsize)
    {
  int i;
  for (i = 0; i < MAX_MB_PLANE; i++) {
    macroblockd_plane* pd = addr(ref xd->plane[i]);
    BLOCK_SIZE plane_bsize = get_plane_block_size(bsize, pd);
    memset(pd->above_context, 0,
           sizeof(ENTROPY_CONTEXT) * num_4x4_blocks_wide_lookup[plane_bsize]);
    memset(pd->left_context, 0,
           sizeof(ENTROPY_CONTEXT) * num_4x4_blocks_high_lookup[plane_bsize]);
  }
}

    internal static vpx_prob* get_y_mode_probs(MODE_INFO* mi, MODE_INFO* above_mi, MODE_INFO* left_mi, int block)
    {
  PREDICTION_MODE above = vp9_above_block_mode(mi, above_mi, block);
  PREDICTION_MODE left = vp9_left_block_mode(mi, left_mi, block);
  return (byte*)addr(ref vp9_kf_y_mode_prob[above][left]);
}

    // ---- vp9_blockd.c ----

    internal static PREDICTION_MODE vp9_left_block_mode(MODE_INFO* cur_mi, MODE_INFO* left_mi, int b)
    {
  if (b == 0 || b == 2) {
    if ((left_mi == null) || ((is_inter_block(left_mi)) != 0)) return DC_PRED;

    return get_y_mode(left_mi, b + 1);
  } else {
    Debug.Assert(b == 1 || b == 3);
    return cur_mi->bmi[b - 1].as_mode;
  }
}

    internal static PREDICTION_MODE vp9_above_block_mode(MODE_INFO* cur_mi, MODE_INFO* above_mi, int b)
    {
  if (b == 0 || b == 1) {
    if ((above_mi == null) || ((is_inter_block(above_mi)) != 0)) return DC_PRED;

    return get_y_mode(above_mi, b + 2);
  } else {
    Debug.Assert(b == 2 || b == 3);
    return cur_mi->bmi[b - 2].as_mode;
  }
}

    internal static void vp9_foreach_transformed_block_in_plane(MACROBLOCKD* xd, BLOCK_SIZE bsize, int plane, foreach_transformed_block_visitor visit, void* arg)
    {
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  MODE_INFO* mi = xd->mi[0];
  // block and transform sizes, in number of 4x4 blocks log 2 ("*_b")
  // 4x4=0, 8x8=2, 16x16=4, 32x32=6, 64x64=8
  // transform size varies per plane, look it up in a common way.
  TX_SIZE tx_size = (plane != 0) ? get_uv_tx_size(mi, pd) : mi->tx_size;
  BLOCK_SIZE plane_bsize = get_plane_block_size(bsize, pd);
  int num_4x4_w = num_4x4_blocks_wide_lookup[plane_bsize];
  int num_4x4_h = num_4x4_blocks_high_lookup[plane_bsize];
  int step = 1 << (tx_size << 1);
  int i = 0; int r; int c;

  // If mb_to_right_edge is < 0 we are in a situation in which
  // the current block size extends into the UMV and we won't
  // visit the sub blocks that are wholly within the UMV.
  int max_blocks_wide = num_4x4_w + (xd->mb_to_right_edge >= 0
                       ? 0
                       : xd->mb_to_right_edge >> (5 + pd->subsampling_x));
  int max_blocks_high = num_4x4_h + (xd->mb_to_bottom_edge >= 0
                       ? 0
                       : xd->mb_to_bottom_edge >> (5 + pd->subsampling_y));
  int extra_step = ((num_4x4_w - max_blocks_wide) >> tx_size) * step;

  // Keep track of the row and column of the blocks we use so that we know
  // if we are in the unrestricted motion border.
  for (r = 0; r < max_blocks_high; r += (1 << tx_size)) {
    // Skip visiting the sub blocks that are wholly within the UMV.
    for (c = 0; c < max_blocks_wide; c += (1 << tx_size)) {
      visit(plane, i, r, c, plane_bsize, tx_size, arg);
      i += step;
    }
    i += extra_step;
  }
}

    internal static void vp9_foreach_transformed_block(MACROBLOCKD* xd, BLOCK_SIZE bsize, foreach_transformed_block_visitor visit, void* arg)
    {
  int plane;

  for (plane = 0; plane < MAX_MB_PLANE; ++plane)
    vp9_foreach_transformed_block_in_plane(xd, bsize, plane, visit, arg);
}

    internal static void vp9_set_contexts(MACROBLOCKD* xd, macroblockd_plane* pd, BLOCK_SIZE plane_bsize, TX_SIZE tx_size, int has_eob, int aoff, int loff)
    {
  ENTROPY_CONTEXT* a = pd->above_context + aoff;
  ENTROPY_CONTEXT* l = pd->left_context + loff;
  int tx_size_in_blocks = 1 << tx_size;

  // above
  if ((has_eob != 0) && xd->mb_to_right_edge < 0) {
    int i;
    int blocks_wide = num_4x4_blocks_wide_lookup[plane_bsize] +
                            (xd->mb_to_right_edge >> (5 + pd->subsampling_x));
    int above_contexts = tx_size_in_blocks;
    if (above_contexts + aoff > blocks_wide)
      above_contexts = blocks_wide - aoff;

    for (i = 0; i < above_contexts; ++i) a[i] = (byte)has_eob;
    for (i = above_contexts; i < tx_size_in_blocks; ++i) a[i] = 0;
  } else {
    memset(a, has_eob, sizeof(ENTROPY_CONTEXT) * tx_size_in_blocks);
  }

  // left
  if ((has_eob != 0) && xd->mb_to_bottom_edge < 0) {
    int i;
    int blocks_high = num_4x4_blocks_high_lookup[plane_bsize] +
                            (xd->mb_to_bottom_edge >> (5 + pd->subsampling_y));
    int left_contexts = tx_size_in_blocks;
    if (left_contexts + loff > blocks_high) left_contexts = blocks_high - loff;

    for (i = 0; i < left_contexts; ++i) l[i] = (byte)has_eob;
    for (i = left_contexts; i < tx_size_in_blocks; ++i) l[i] = 0;
  } else {
    memset(l, has_eob, sizeof(ENTROPY_CONTEXT) * tx_size_in_blocks);
  }
}

    internal static void vp9_setup_block_planes(MACROBLOCKD* xd, int ss_x, int ss_y)
    {
  int i;

  for (i = 0; i < MAX_MB_PLANE; i++) {
    xd->plane[i].subsampling_x = (i != 0) ? ss_x : 0;
    xd->plane[i].subsampling_y = (i != 0) ? ss_y : 0;
  }
}
}

internal unsafe struct b_mode_info
{
    public PREDICTION_MODE as_mode;
    public A2<int_mv> as_mv;
}

// This structure now relates to 8x8 block regions.
internal unsafe struct MODE_INFO
{
    public BLOCK_SIZE sb_type;
    public PREDICTION_MODE mode;
    public TX_SIZE tx_size;
    public int8_t skip;
    public int8_t segment_id;
    public int8_t seg_id_predicted;
    public PREDICTION_MODE uv_mode;
    public INTERP_FILTER interp_filter;
    public fixed MV_REFERENCE_FRAME ref_frame[2];
    public A2<int_mv> mv;
    public A4<b_mode_info> bmi;
}

internal unsafe struct buf_2d
{
    public uint8_t* buf;
    public int stride;
}

internal unsafe struct macroblockd_plane
{
    public tran_low_t* dqcoeff;
    public int subsampling_x;
    public int subsampling_y;
    public buf_2d dst;
    public A2<buf_2d> pre;
    public ENTROPY_CONTEXT* above_context;
    public ENTROPY_CONTEXT* left_context;
    public A8<A2<int16_t>> seg_dequant;
    public uint16_t n4_w;
    public uint16_t n4_h;
    public uint8_t n4_wl;
    public uint8_t n4_hl;
    public int16_t* dequant;
    public int* eob;
}

internal unsafe struct RefBuffer
{
    public int idx;
    public YV12_BUFFER_CONFIG* buf;
    public scale_factors sf;
}

internal unsafe struct MACROBLOCKD
{
    public A3<macroblockd_plane> plane;
    public uint8_t bmode_blocks_wl;
    public uint8_t bmode_blocks_hl;
    public FRAME_COUNTS* counts;
    public TileInfo tile;
    public int mi_stride;
    public MODE_INFO** mi;
    public MODE_INFO* left_mi;
    public MODE_INFO* above_mi;
    public uint max_blocks_wide;
    public uint max_blocks_high;
    public A3<vpx_prob>* partition_probs;   // const vpx_prob (*partition_probs)[PARTITION_TYPES - 1]
    public int mb_to_left_edge;
    public int mb_to_right_edge;
    public int mb_to_top_edge;
    public int mb_to_bottom_edge;
    public FRAME_CONTEXT* fc;
    public P2<RefBuffer> block_refs;
    public YV12_BUFFER_CONFIG* cur_buf;
    public P3<ENTROPY_CONTEXT> above_context;
    public A3<A16<ENTROPY_CONTEXT>> left_context;
    public PARTITION_CONTEXT* above_seg_context;
    public fixed PARTITION_CONTEXT left_seg_context[8];
    public int lossless;
    public int corrupted;
    public vpx_internal_error_info* error_info;
    public PARTITION_TYPE* partition;
}
