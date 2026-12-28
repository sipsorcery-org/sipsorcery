//-----------------------------------------------------------------------------
// Filename: av1_common_int.cs
//
// Description: Port of:
//  - av1/common/av1_common_int.h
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

internal static unsafe partial class av1_common_int
{
    // ---- av1_common_int.h ----
    private static readonly PARTITION_TYPE* get_partition_base_partitions = Tab.U8(
        PARTITION_INVALID, PARTITION_HORZ, PARTITION_VERT, PARTITION_SPLIT);

    internal const int CDEF_MAX_STRENGTHS = 16;

    /* Constant values while waiting for the sequence header */
    internal const int FRAME_ID_LENGTH = 15;
    internal const int DELTA_FRAME_ID_LENGTH = 14;

    internal const int FRAME_CONTEXTS = (FRAME_BUFFERS + 1);
    // Extra frame context which is always kept at default values
    internal const int FRAME_CONTEXT_DEFAULTS = (FRAME_CONTEXTS - 1);
    internal const int PRIMARY_REF_BITS = 3;
    internal const int PRIMARY_REF_NONE = 7;

    internal const int NUM_PING_PONG_BUFFERS = 2;

    internal const int MAX_NUM_TEMPORAL_LAYERS = 8;
    internal const int MAX_NUM_SPATIAL_LAYERS = 4;
    /* clang-format off */
    // clang-format seems to think this is a pointer dereference and not a
    // multiplication.
    internal const int MAX_NUM_OPERATING_POINTS = (MAX_NUM_TEMPORAL_LAYERS * MAX_NUM_SPATIAL_LAYERS);
    /* clang-format on */

    // TODO(jingning): Turning this on to set up transform coefficient
    // processing timer.
    internal const int TXCOEFF_TIMER = 0;
    internal const int TXCOEFF_COST_TIMER = 0;

    /*!\cond */

    // enum (anonymous)
    internal const int SINGLE_REFERENCE = 0;
    internal const int COMPOUND_REFERENCE = 1;
    internal const int REFERENCE_MODE_SELECT = 2;
    internal const int REFERENCE_MODES = 3;

    // enum (anonymous)
    internal const int REFRESH_FRAME_CONTEXT_DISABLED = 0;
    internal const int REFRESH_FRAME_CONTEXT_BACKWARD = 1;

    internal const int MFMV_STACK_SIZE = 3;




    /*!\endcond */

    /*!\brief Parameters related to CDEF */

    /*!\cond */






    /*!\endcond */

    /*!
     * \brief Frame level features.
     */

    /*!
     * \brief Params related to tiles.
     */

    /*!
     * \brief Params related to MB_MODE_INFO arrays and related info.
     */

    /*!
     * \brief Parameters related to quantization at the frame level.
     */

    /*!
     * \brief Contexts used for transmitting various symbols in the bitstream.
     */

    /*!
     * \brief Top level common structure used by both encoder and decoder.
     */

    /*!\cond */

    // TODO(hkuang): Don't need to lock the whole pool after implementing atomic
    // frame reference count.
    internal static void lock_buffer_pool(BufferPool* pool)
    {
  pthread_mutex_lock(&pool->pool_mutex);
}

    internal static void unlock_buffer_pool(BufferPool* pool)
    {
  pthread_mutex_unlock(&pool->pool_mutex);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static YV12_BUFFER_CONFIG* get_ref_frame(AV1_COMMON* cm, int index)
    {
  if (index < 0 || index >= REF_FRAMES) return null;
  if (cm->ref_frame_map[index] == null) return null;
  return &cm->ref_frame_map[index]->buf;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_free_fb(AV1_COMMON* cm)
    {
  RefCntBuffer* frame_bufs = cm->buffer_pool->frame_bufs;
  int i;

  lock_buffer_pool(cm->buffer_pool);
  int num_frame_bufs = cm->buffer_pool->num_frame_bufs;
  for (i = 0; i < num_frame_bufs; ++i)
    if (frame_bufs[i].ref_count == 0) break;

  if (i != num_frame_bufs) {
    if ((frame_bufs[i].buf.use_external_reference_buffers) != 0) {
      // If this frame buffer's y_buffer, u_buffer, and v_buffer point to the
      // external reference buffers. Restore the buffer pointers to point to the
      // internally allocated memory.
      YV12_BUFFER_CONFIG* ybf = &frame_bufs[i].buf;
      ybf->y_buffer = ybf->store_buf_adr[0];
      ybf->u_buffer = ybf->store_buf_adr[1];
      ybf->v_buffer = ybf->store_buf_adr[2];
      ybf->use_external_reference_buffers = 0;
    }

    frame_bufs[i].ref_count = 1;
  } else {
    // We should never run out of free buffers. If this assertion fails, there
    // is a reference leak.
    Debug.Assert(false, "Ran out of free frame buffers. Likely a reference leak.");
    // Reset i to be INVALID_IDX to indicate no free buffer found.
    i = INVALID_IDX;
  }

  unlock_buffer_pool(cm->buffer_pool);
  return i;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static RefCntBuffer* assign_cur_frame_new_fb(AV1_COMMON* cm)
    {
  // Release the previously-used frame-buffer
  if (cm->cur_frame != null) {
    --cm->cur_frame->ref_count;
    cm->cur_frame = null;
  }

  // Assign a new framebuffer
  int new_fb_idx = get_free_fb(cm);
  if (new_fb_idx == INVALID_IDX) return null;

  cm->cur_frame = &cm->buffer_pool->frame_bufs[new_fb_idx];
  memset(cm->cur_frame->interp_filter_selected, 0, (4 * sizeof(int)));
  return cm->cur_frame;
}

    // Modify 'lhs_ptr' to reference the buffer at 'rhs_ptr', and update the ref
    // counts accordingly.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void assign_frame_buffer_p(RefCntBuffer** lhs_ptr, RefCntBuffer* rhs_ptr)
    {
  RefCntBuffer* old_ptr = *lhs_ptr;
  if (old_ptr != null) {
    Debug.Assert(old_ptr->ref_count > 0);
    // One less reference to the buffer at 'old_ptr', so decrease ref count.
    --old_ptr->ref_count;
  }

  *lhs_ptr = rhs_ptr;
  // One more reference to the buffer at 'rhs_ptr', so increase ref count.
  ++rhs_ptr->ref_count;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int frame_is_intra_only(AV1_COMMON* cm)
    {
  return ((cm->current_frame.frame_type == KEY_FRAME ||
         cm->current_frame.frame_type == INTRA_ONLY_FRAME) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int frame_is_sframe(AV1_COMMON* cm)
    {
  return ((cm->current_frame.frame_type == S_FRAME) ? 1 : 0);
}

    // These functions take a reference frame label between LAST_FRAME and
    // EXTREF_FRAME inclusive.  Note that this is different to the indexing
    // previously used by the frame_refs[] array.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_ref_frame_map_idx(AV1_COMMON* cm, MV_REFERENCE_FRAME ref_frame)
    {
  return (ref_frame >= LAST_FRAME && ref_frame <= EXTREF_FRAME)
             ? cm->remapped_ref_idx[ref_frame - LAST_FRAME]
             : INVALID_IDX;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static RefCntBuffer* get_ref_frame_buf(AV1_COMMON* cm, MV_REFERENCE_FRAME ref_frame)
    {
  int map_idx = get_ref_frame_map_idx(cm, ref_frame);
  return (map_idx != INVALID_IDX) ? cm->ref_frame_map[map_idx] : null;
}

    // Both const and non-const versions of this function are provided so that it
    // can be used with a const AV1_COMMON if needed.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static scale_factors* get_ref_scale_factors_const(AV1_COMMON* cm, MV_REFERENCE_FRAME ref_frame)
    {
  int map_idx = get_ref_frame_map_idx(cm, ref_frame);
  return (map_idx != INVALID_IDX) ? &cm->ref_scale_factors[map_idx] : null;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static scale_factors* get_ref_scale_factors(AV1_COMMON* cm, MV_REFERENCE_FRAME ref_frame)
    {
  int map_idx = get_ref_frame_map_idx(cm, ref_frame);
  return (map_idx != INVALID_IDX) ? &cm->ref_scale_factors[map_idx] : null;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static RefCntBuffer* get_primary_ref_frame_buf(AV1_COMMON* cm)
    {
  int primary_ref_frame = cm->features.primary_ref_frame;
  if (primary_ref_frame == PRIMARY_REF_NONE) return null;
  int map_idx = get_ref_frame_map_idx(cm, (sbyte)(primary_ref_frame + 1));
  return (map_idx != INVALID_IDX) ? cm->ref_frame_map[map_idx] : null;
}

    // Returns 1 if this frame might allow mvs from some reference frame.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int frame_might_allow_ref_frame_mvs(AV1_COMMON* cm)
    {
  return ((!cm->features.error_resilient_mode &&
         ((cm->seq_params->order_hint_info.enable_ref_frame_mvs) != 0) &&
         ((cm->seq_params->order_hint_info.enable_order_hint) != 0) &&
         ((frame_is_intra_only(cm)) == 0)) ? 1 : 0);
}

    // Returns 1 if this frame might use warped_motion
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int frame_might_allow_warped_motion(AV1_COMMON* cm)
    {
  return ((!cm->features.error_resilient_mode && ((frame_is_intra_only(cm)) == 0) &&
         ((cm->seq_params->enable_warped_motion) != 0)) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ensure_mv_buffer(RefCntBuffer* buf, AV1_COMMON* cm)
    {
  int buf_rows = buf->mi_rows;
  int buf_cols = buf->mi_cols;
  CommonModeInfoParams* mi_params = &cm->mi_params;

  if (buf->mvs == null || buf_rows != mi_params->mi_rows ||
      buf_cols != mi_params->mi_cols) {
    aom_free(buf->mvs);
    buf->mi_rows = mi_params->mi_rows;
    buf->mi_cols = mi_params->mi_cols;
    { Debug.Assert(((cm)->error)->setjmp != 0); buf->mvs = (MV_REF *)aom_calloc(((mi_params->mi_rows + 1) >> 1) * ((mi_params->mi_cols + 1) >> 1), sizeof(MV_REF)); if (buf->mvs == null) aom_internal_error((cm)->error, AOM_CODEC_MEM_ERROR, "Failed to allocate buf->mvs"); }
    aom_free(buf->seg_map);
    { Debug.Assert(((
        cm)->error)->setjmp != 0); buf->seg_map = (uint8_t *)aom_calloc(mi_params->mi_rows * mi_params->mi_cols, sizeof(uint8_t)); if (buf->seg_map == null) aom_internal_error((
        cm)->error, AOM_CODEC_MEM_ERROR, "Failed to allocate buf->seg_map"); }
  }

  int mem_size = ((mi_params->mi_rows + MAX_MIB_SIZE) >> 1) * (mi_params->mi_stride >> 1);

  if (cm->tpl_mvs == null || cm->tpl_mvs_mem_size < mem_size) {
    aom_free(cm->tpl_mvs);
    { Debug.Assert(((cm)->error)->setjmp != 0); cm->tpl_mvs = (TPL_MV_REF *)aom_calloc(mem_size, sizeof(TPL_MV_REF)); if (cm->tpl_mvs == null) aom_internal_error((cm)->error, AOM_CODEC_MEM_ERROR, "Failed to allocate cm->tpl_mvs"); }
    cm->tpl_mvs_mem_size = mem_size;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_num_planes(AV1_COMMON* cm)
    {
  return ((cm->seq_params->monochrome) != 0) ? 1 : MAX_MB_PLANE;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void av1_init_above_context(CommonContexts* above_contexts, int num_planes, int tile_row, MACROBLOCKD* xd)
    {
  for (int i = 0; i < num_planes; ++i) {
    xd->above_entropy_context[i] = above_contexts->entropy[i][tile_row];
  }
  xd->above_partition_context = above_contexts->partition[tile_row];
  xd->above_txfm_context = above_contexts->txfm[tile_row];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void av1_init_macroblockd(AV1_COMMON* cm, MACROBLOCKD* xd)
    {
  int num_planes = av1_num_planes(cm);
  CommonQuantParams* quant_params = &cm->quant_params;

  for (int i = 0; i < num_planes; ++i) {
    if (xd->plane[i].plane_type == PLANE_TYPE_Y) {
      memcpy((void*)&(xd->plane[i].seg_dequant_QTX), (void*)&(quant_params->y_dequant_QTX),
             (16 * sizeof(int16_t)));
      memcpy((void*)&(xd->plane[i].seg_iqmatrix), (void*)&(quant_params->y_iqmatrix),
             ((nuint)(152 * sizeof(qm_val_t*))));

    } else {
      if (i == AOM_PLANE_U) {
        memcpy((void*)&(xd->plane[i].seg_dequant_QTX), (void*)&(quant_params->u_dequant_QTX),
               (16 * sizeof(int16_t)));
        memcpy((void*)&(xd->plane[i].seg_iqmatrix), (void*)&(quant_params->u_iqmatrix),
               ((nuint)(152 * sizeof(qm_val_t*))));
      } else {
        memcpy((void*)&(xd->plane[i].seg_dequant_QTX), (void*)&(quant_params->v_dequant_QTX),
               (16 * sizeof(int16_t)));
        memcpy((void*)&(xd->plane[i].seg_iqmatrix), (void*)&(quant_params->v_iqmatrix),
               ((nuint)(152 * sizeof(qm_val_t*))));
      }
    }
  }
  xd->mi_stride = cm->mi_params.mi_stride;
  xd->error_info = cm->error;
  cfl_init(&xd->cfl, cm->seq_params);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_entropy_context(MACROBLOCKD* xd, int mi_row, int mi_col, int num_planes)
    {
  int i;
  int row_offset = mi_row;
  int col_offset = mi_col;
  for (i = 0; i < num_planes; ++i) {
    MACROBLOCKD_PLANE* pd = &xd->plane[i];
    // Offset the buffer pointer
    BLOCK_SIZE bsize = xd->mi[0]->bsize;
    if (((pd->subsampling_y) != 0) && ((mi_row & 0x01) != 0) && (mi_size_high[bsize] == 1))
      row_offset = mi_row - 1;
    if (((pd->subsampling_x) != 0) && ((mi_col & 0x01) != 0) && (mi_size_wide[bsize] == 1))
      col_offset = mi_col - 1;
    int above_idx = col_offset;
    int left_idx = row_offset & MAX_MIB_MASK;
    pd->above_entropy_context =
        &xd->above_entropy_context[i][above_idx >> pd->subsampling_x];
    pd->left_entropy_context =
        &xd->left_entropy_context[i][left_idx >> pd->subsampling_y];
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int calc_mi_size(int len)
    {
  // len is in mi units. Align to a multiple of SBs.
  return ALIGN_POWER_OF_TWO(len, MAX_MIB_SIZE_LOG2);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_plane_n4(MACROBLOCKD* xd, int bw, int bh, int num_planes)
    {
  int i;
  for (i = 0; i < num_planes; i++) {
    xd->plane[i].width = (byte)((bw * MI_SIZE) >> xd->plane[i].subsampling_x);
    xd->plane[i].height = (byte)((bh * MI_SIZE) >> xd->plane[i].subsampling_y);

    xd->plane[i].width = (byte)(AOMMAX(xd->plane[i].width, 4));
    xd->plane[i].height = (byte)(AOMMAX(xd->plane[i].height, 4));
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_mi_row_col(MACROBLOCKD* xd, TileInfo* tile, int mi_row, int bh, int mi_col, int bw, int mi_rows, int mi_cols)
    {
  xd->mb_to_top_edge = -((mi_row * MI_SIZE) * 8);
  xd->mb_to_bottom_edge = (((mi_rows - bh - mi_row) * MI_SIZE) * 8);
  xd->mb_to_left_edge = -(((mi_col * MI_SIZE)) * 8);
  xd->mb_to_right_edge = (((mi_cols - bw - mi_col) * MI_SIZE) * 8);

  xd->mi_row = mi_row;
  xd->mi_col = mi_col;

  // Are edges available for intra prediction?
  xd->up_available = (mi_row > tile->mi_row_start);

  int ss_x = xd->plane[1].subsampling_x;
  int ss_y = xd->plane[1].subsampling_y;

  xd->left_available = (mi_col > tile->mi_col_start);
  xd->chroma_up_available = xd->up_available;
  xd->chroma_left_available = xd->left_available;
  if ((ss_x != 0) && bw < mi_size_wide[BLOCK_8X8])
    xd->chroma_left_available = (mi_col - 1) > tile->mi_col_start;
  if ((ss_y != 0) && bh < mi_size_high[BLOCK_8X8])
    xd->chroma_up_available = (mi_row - 1) > tile->mi_row_start;
  if (xd->up_available) {
    xd->above_mbmi = xd->mi[-xd->mi_stride];
  } else {
    xd->above_mbmi = null;
  }

  if (xd->left_available) {
    xd->left_mbmi = xd->mi[-1];
  } else {
    xd->left_mbmi = null;
  }

  int chroma_ref = (((((mi_row & 0x01) != 0) || ((bh & 0x01) == 0) || (ss_y == 0)) &&
                         (((mi_col & 0x01) != 0) || ((bw & 0x01) == 0) || (ss_x == 0))) ? 1 : 0);
  xd->is_chroma_ref = (chroma_ref != 0);
  if (chroma_ref != 0) {
    // To help calculate the "above" and "left" chroma blocks, note that the
    // current block may cover multiple luma blocks (e.g., if partitioned into
    // 4x4 luma blocks).
    // First, find the top-left-most luma block covered by this chroma block
    MB_MODE_INFO** base_mi = &xd->mi[-(mi_row & ss_y) * xd->mi_stride - (mi_col & ss_x)];

    // Then, we consider the luma region covered by the left or above 4x4 chroma
    // prediction. We want to point to the chroma reference block in that
    // region, which is the bottom-right-most mi unit.
    // This leads to the following offsets:
    MB_MODE_INFO* chroma_above_mi = xd->chroma_up_available ? base_mi[-xd->mi_stride + ss_x] : null;
    xd->chroma_above_mbmi = chroma_above_mi;

    MB_MODE_INFO* chroma_left_mi = xd->chroma_left_available ? base_mi[ss_y * xd->mi_stride - 1] : null;
    xd->chroma_left_mbmi = chroma_left_mi;
  }

  xd->height = (byte)bh;
  xd->width = (byte)bw;

  xd->is_last_vertical_rect = (0 != 0);
  if (xd->width < xd->height) {
    if (((mi_col + xd->width) & (xd->height - 1)) == 0) {
      xd->is_last_vertical_rect = (1 != 0);
    }
  }

  xd->is_first_horizontal_rect = (0 != 0);
  if (xd->width > xd->height)
    if ((mi_row & (xd->width - 1)) == 0) xd->is_first_horizontal_rect = (1 != 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob* get_y_mode_cdf(FRAME_CONTEXT* tile_ctx, MB_MODE_INFO* above_mi, MB_MODE_INFO* left_mi)
    {
  PREDICTION_MODE above = av1_above_block_mode(above_mi);
  PREDICTION_MODE left = av1_left_block_mode(left_mi);
  int above_ctx = intra_mode_context[above];
  int left_ctx = intra_mode_context[left];
  return (ushort*)&(tile_ctx->kf_y_cdf[above_ctx][left_ctx]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void update_partition_context(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE subsize, BLOCK_SIZE bsize)
    {
  PARTITION_CONTEXT* above_ctx = xd->above_partition_context + mi_col;
  PARTITION_CONTEXT* left_ctx = xd->left_partition_context + (mi_row & MAX_MIB_MASK);

  int bw = mi_size_wide[bsize];
  int bh = mi_size_high[bsize];
  memset(above_ctx, partition_context_lookup[subsize].above, bw);
  memset(left_ctx, partition_context_lookup[subsize].left, bh);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_chroma_reference(int mi_row, int mi_col, BLOCK_SIZE bsize, int subsampling_x, int subsampling_y)
    {
  Debug.Assert(bsize < BLOCK_SIZES_ALL);
  int bw = mi_size_wide[bsize];
  int bh = mi_size_high[bsize];
  int ref_pos = (((((mi_row & 0x01) != 0) || ((bh & 0x01) == 0) || (subsampling_y == 0)) &&
                (((mi_col & 0x01) != 0) || ((bw & 0x01) == 0) || (subsampling_x == 0))) ? 1 : 0);
  return ref_pos;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_cdf_prob cdf_element_prob(aom_cdf_prob* cdf, size_t element)
    {
  Debug.Assert(cdf != null);
  return (ushort)((element > 0 ? cdf[element - 1] : CDF_PROB_TOP) - cdf[element]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void partition_gather_horz_alike(aom_cdf_prob* @out, aom_cdf_prob* @in, BLOCK_SIZE bsize)
    {
  _ = bsize;
  @out[0] = CDF_PROB_TOP;
  @out[0] -= cdf_element_prob(@in, PARTITION_HORZ);
  @out[0] -= cdf_element_prob(@in, PARTITION_SPLIT);
  @out[0] -= cdf_element_prob(@in, PARTITION_HORZ_A);
  @out[0] -= cdf_element_prob(@in, PARTITION_HORZ_B);
  @out[0] -= cdf_element_prob(@in, PARTITION_VERT_A);
  if (bsize != BLOCK_128X128) @out[0] -= cdf_element_prob(@in, PARTITION_HORZ_4);
  @out[0] = ((ushort)(CDF_PROB_TOP - (@out[0])));
  @out[1] = (CDF_PROB_TOP - (CDF_PROB_TOP));
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void partition_gather_vert_alike(aom_cdf_prob* @out, aom_cdf_prob* @in, BLOCK_SIZE bsize)
    {
  _ = bsize;
  @out[0] = CDF_PROB_TOP;
  @out[0] -= cdf_element_prob(@in, PARTITION_VERT);
  @out[0] -= cdf_element_prob(@in, PARTITION_SPLIT);
  @out[0] -= cdf_element_prob(@in, PARTITION_HORZ_A);
  @out[0] -= cdf_element_prob(@in, PARTITION_VERT_A);
  @out[0] -= cdf_element_prob(@in, PARTITION_VERT_B);
  if (bsize != BLOCK_128X128) @out[0] -= cdf_element_prob(@in, PARTITION_VERT_4);
  @out[0] = ((ushort)(CDF_PROB_TOP - (@out[0])));
  @out[1] = (CDF_PROB_TOP - (CDF_PROB_TOP));
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void update_ext_partition_context(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE subsize, BLOCK_SIZE bsize, PARTITION_TYPE partition)
    {
  if (bsize >= BLOCK_8X8) {
    int hbs = mi_size_wide[bsize] / 2;
    BLOCK_SIZE bsize2 = get_partition_subsize(bsize, PARTITION_SPLIT);
    switch (partition) {
      case PARTITION_SPLIT:
        if (bsize != BLOCK_8X8) break;
        goto case PARTITION_NONE;
      case PARTITION_NONE:
      case PARTITION_HORZ:
      case PARTITION_VERT:
      case PARTITION_HORZ_4:
      case PARTITION_VERT_4:
        update_partition_context(xd, mi_row, mi_col, subsize, bsize);
        break;
      case PARTITION_HORZ_A:
        update_partition_context(xd, mi_row, mi_col, bsize2, subsize);
        update_partition_context(xd, mi_row + hbs, mi_col, subsize, subsize);
        break;
      case PARTITION_HORZ_B:
        update_partition_context(xd, mi_row, mi_col, subsize, subsize);
        update_partition_context(xd, mi_row + hbs, mi_col, bsize2, subsize);
        break;
      case PARTITION_VERT_A:
        update_partition_context(xd, mi_row, mi_col, bsize2, subsize);
        update_partition_context(xd, mi_row, mi_col + hbs, subsize, subsize);
        break;
      case PARTITION_VERT_B:
        update_partition_context(xd, mi_row, mi_col, subsize, subsize);
        update_partition_context(xd, mi_row, mi_col + hbs, bsize2, subsize);
        break;
      default: Debug.Assert(false, "Invalid partition type");
    break; }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int partition_plane_context(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  PARTITION_CONTEXT* above_ctx = xd->above_partition_context + mi_col;
  PARTITION_CONTEXT* left_ctx = xd->left_partition_context + (mi_row & MAX_MIB_MASK);
  // Minimum partition point is 8x8. Offset the bsl accordingly.
  int bsl = mi_size_wide_log2[bsize] - mi_size_wide_log2[BLOCK_8X8];
  int above = (*above_ctx >> bsl) & 1; int left = (*left_ctx >> bsl) & 1;

  Debug.Assert(mi_size_wide_log2[bsize] == mi_size_high_log2[bsize]);
  Debug.Assert(bsl >= 0);

  return (left * 2 + above) + bsl * PARTITION_PLOFFSET;
}

    // Return the number of elements in the partition CDF when
    // partitioning the (square) block with luma block size of bsize.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int partition_cdf_length(BLOCK_SIZE bsize)
    {
  if (bsize <= BLOCK_8X8)
    return PARTITION_TYPES;
  else if (bsize == BLOCK_128X128)
    return EXT_PARTITION_TYPES - 2;
  else
    return EXT_PARTITION_TYPES;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int max_block_wide(MACROBLOCKD* xd, BLOCK_SIZE bsize, int plane)
    {
  Debug.Assert(bsize < BLOCK_SIZES_ALL);
  int max_blocks_wide = block_size_wide[bsize];

  if (xd->mb_to_right_edge < 0) {
    MACROBLOCKD_PLANE* pd = &xd->plane[plane];
    max_blocks_wide += xd->mb_to_right_edge >> (3 + pd->subsampling_x);
  }

  // Scale the width in the transform block unit.
  return max_blocks_wide >> MI_SIZE_LOG2;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int max_block_high(MACROBLOCKD* xd, BLOCK_SIZE bsize, int plane)
    {
  int max_blocks_high = block_size_high[bsize];

  if (xd->mb_to_bottom_edge < 0) {
    MACROBLOCKD_PLANE* pd = &xd->plane[plane];
    max_blocks_high += xd->mb_to_bottom_edge >> (3 + pd->subsampling_y);
  }

  // Scale the height in the transform block unit.
  return max_blocks_high >> MI_SIZE_LOG2;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void av1_zero_above_context(AV1_COMMON* cm, MACROBLOCKD* xd, int mi_col_start, int mi_col_end, int tile_row)
    {
  SequenceHeader* seq_params = cm->seq_params;
  int num_planes = av1_num_planes(cm);
  int width = mi_col_end - mi_col_start;
  int aligned_width = ALIGN_POWER_OF_TWO(width, seq_params->mib_size_log2);
  int offset_y = mi_col_start;
  int width_y = aligned_width;
  int offset_uv = offset_y >> seq_params->subsampling_x;
  int width_uv = width_y >> seq_params->subsampling_x;
  CommonContexts* above_contexts = &cm->above_contexts;

  memset(above_contexts->entropy[0][tile_row] + offset_y, 0,  width_y * SIZEOF((above_contexts->entropy[0][tile_row] + offset_y)));
  if (num_planes > 1) {
    if (((above_contexts->entropy[1][tile_row]) != null) &&
        ((above_contexts->entropy[2][tile_row]) != null)) {
      memset(above_contexts->entropy[1][tile_row] + offset_uv, 0, 
                     width_uv * SIZEOF((above_contexts->entropy[1][tile_row] + offset_uv)));
      memset(above_contexts->entropy[2][tile_row] + offset_uv, 0, 
                     width_uv * SIZEOF((above_contexts->entropy[2][tile_row] + offset_uv)));
    } else {
      aom_internal_error(xd->error_info, AOM_CODEC_CORRUPT_FRAME,
                         "Invalid value of planes");
    }
  }

  memset(above_contexts->partition[tile_row] + mi_col_start, 0, 
                 aligned_width * SIZEOF((above_contexts->partition[tile_row] + mi_col_start)));

  memset(above_contexts->txfm[tile_row] + mi_col_start,
         tx_size_wide[TX_SIZES_LARGEST], aligned_width * sizeof(TXFM_CONTEXT));
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void av1_zero_left_context(MACROBLOCKD* xd)
    {
  memset(&xd->left_entropy_context, 0, (96 * sizeof(ENTROPY_CONTEXT)));
  memset(xd->left_partition_context, 0, (32 * sizeof(PARTITION_CONTEXT)));

  memset(xd->left_txfm_context_buffer, tx_size_high[TX_SIZES_LARGEST],
         (32 * sizeof(TXFM_CONTEXT)));
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_txfm_ctx(TXFM_CONTEXT* txfm_ctx, uint8_t txs, int len)
    {
  int i;
  for (i = 0; i < len; ++i) txfm_ctx[i] = txs;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_txfm_ctxs(TX_SIZE tx_size, int n4_w, int n4_h, int skip, MACROBLOCKD* xd)
    {
  uint8_t bw = (byte)tx_size_wide[tx_size];
  uint8_t bh = (byte)tx_size_high[tx_size];

  if (skip != 0) {
    bw = (byte)(n4_w * MI_SIZE);
    bh = (byte)(n4_h * MI_SIZE);
  }

  set_txfm_ctx(xd->above_txfm_context, bw, n4_w);
  set_txfm_ctx(xd->left_txfm_context, bh, n4_h);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_mi_grid_idx(CommonModeInfoParams* mi_params, int mi_row, int mi_col)
    {
  return mi_row * mi_params->mi_stride + mi_col;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_alloc_mi_idx(CommonModeInfoParams* mi_params, int mi_row, int mi_col)
    {
  int mi_alloc_size_1d = mi_size_wide[mi_params->mi_alloc_bsize];
  int mi_alloc_row = mi_row / mi_alloc_size_1d;
  int mi_alloc_col = mi_col / mi_alloc_size_1d;

  return mi_alloc_row * mi_params->mi_alloc_stride + mi_alloc_col;
}

    // For this partition block, set pointers in mi_params->mi_grid_base and xd->mi.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_mi_offsets(CommonModeInfoParams* mi_params, MACROBLOCKD* xd, int mi_row, int mi_col)
    {
  // 'mi_grid_base' should point to appropriate memory in 'mi'.
  int mi_grid_idx = get_mi_grid_idx(mi_params, mi_row, mi_col);
  int mi_alloc_idx = get_alloc_mi_idx(mi_params, mi_row, mi_col);
  mi_params->mi_grid_base[mi_grid_idx] = &mi_params->mi_alloc[mi_alloc_idx];
  // 'xd->mi' should point to an offset in 'mi_grid_base';
  xd->mi = mi_params->mi_grid_base + mi_grid_idx;
  // 'xd->tx_type_map' should point to an offset in 'mi_params->tx_type_map'.
  xd->tx_type_map = mi_params->tx_type_map + mi_grid_idx;
  xd->tx_type_map_stride = mi_params->mi_stride;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void txfm_partition_update(TXFM_CONTEXT* above_ctx, TXFM_CONTEXT* left_ctx, TX_SIZE tx_size, TX_SIZE txb_size)
    {
  BLOCK_SIZE bsize = txsize_to_bsize[txb_size];
  int bh = mi_size_high[bsize];
  int bw = mi_size_wide[bsize];
  uint8_t txw = (byte)tx_size_wide[tx_size];
  uint8_t txh = (byte)tx_size_high[tx_size];
  int i;
  for (i = 0; i < bh; ++i) left_ctx[i] = txh;
  for (i = 0; i < bw; ++i) above_ctx[i] = txw;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_SIZE get_sqr_tx_size(int tx_dim)
    {
  switch (tx_dim) {
    case 128:
    case 64: return TX_64X64; break;
    case 32: return TX_32X32; break;
    case 16: return TX_16X16; break;
    case 8: return TX_8X8; break;
    default: return TX_4X4;
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static TX_SIZE get_tx_size(int width, int height)
    {
  if (width == height) {
    return get_sqr_tx_size(width);
  }
  if (width < height) {
    if (width + width == height) {
      switch (width) {
        case 4: return TX_4X8; break;
        case 8: return TX_8X16; break;
        case 16: return TX_16X32; break;
        case 32: return TX_32X64; break;
      }
    } else {
      switch (width) {
        case 4: return TX_4X16; break;
        case 8: return TX_8X32; break;
        case 16: return TX_16X64; break;
      }
    }
  } else {
    if (height + height == width) {
      switch (height) {
        case 4: return TX_8X4; break;
        case 8: return TX_16X8; break;
        case 16: return TX_32X16; break;
        case 32: return TX_64X32; break;
      }
    } else {
      switch (height) {
        case 4: return TX_16X4; break;
        case 8: return TX_32X8; break;
        case 16: return TX_64X16; break;
      }
    }
  }
  Debug.Assert(0 != 0);
  return TX_4X4;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int txfm_partition_context(TXFM_CONTEXT* above_ctx, TXFM_CONTEXT* left_ctx, BLOCK_SIZE bsize, TX_SIZE tx_size)
    {
  uint8_t txw = (byte)tx_size_wide[tx_size];
  uint8_t txh = (byte)tx_size_high[tx_size];
  int above = ((*above_ctx < txw) ? 1 : 0);
  int left = ((*left_ctx < txh) ? 1 : 0);
  int category = TXFM_PARTITION_CONTEXTS;

  // dummy return, not used by others.
  if (tx_size <= TX_4X4) return 0;

  TX_SIZE max_tx_size = get_sqr_tx_size(AOMMAX(block_size_wide[bsize], block_size_high[bsize]));

  if (max_tx_size >= TX_8X8) {
    category =
        ((txsize_sqr_up_map[tx_size] != max_tx_size && max_tx_size > TX_8X8) ? 1 : 0) +
        (TX_SIZES - 1 - max_tx_size) * 2;
  }
  Debug.Assert(category != TXFM_PARTITION_CONTEXTS);
  return category * 3 + above + left;
}

    // Compute the next partition in the direction of the sb_type stored in the mi
    // array, starting with bsize.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static PARTITION_TYPE get_partition(AV1_COMMON* cm, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  CommonModeInfoParams* mi_params = &cm->mi_params;
  if (mi_row >= mi_params->mi_rows || mi_col >= mi_params->mi_cols)
    return PARTITION_INVALID;

  int offset = mi_row * mi_params->mi_stride + mi_col;
  MB_MODE_INFO** mi = mi_params->mi_grid_base + offset;
  BLOCK_SIZE subsize = mi[0]->bsize;

  Debug.Assert(bsize < BLOCK_SIZES_ALL);

  if (subsize == bsize) return PARTITION_NONE;

  int bhigh = mi_size_high[bsize];
  int bwide = mi_size_wide[bsize];
  int sshigh = mi_size_high[subsize];
  int sswide = mi_size_wide[subsize];

  if (bsize > BLOCK_8X8 && mi_row + bwide / 2 < mi_params->mi_rows &&
      mi_col + bhigh / 2 < mi_params->mi_cols) {
    // In this case, the block might be using an extended partition
    // type.
    MB_MODE_INFO* mbmi_right = mi[bwide / 2];
    MB_MODE_INFO* mbmi_below = mi[bhigh / 2 * mi_params->mi_stride];

    if (sswide == bwide) {
      // Smaller height but same width. Is PARTITION_HORZ_4, PARTITION_HORZ or
      // PARTITION_HORZ_B. To distinguish the latter two, check if the lower
      // half was split.
      if (sshigh * 4 == bhigh) return PARTITION_HORZ_4;
      Debug.Assert(sshigh * 2 == bhigh);

      if (mbmi_below->bsize == subsize)
        return PARTITION_HORZ;
      else
        return PARTITION_HORZ_B;
    } else if (sshigh == bhigh) {
      // Smaller width but same height. Is PARTITION_VERT_4, PARTITION_VERT or
      // PARTITION_VERT_B. To distinguish the latter two, check if the right
      // half was split.
      if (sswide * 4 == bwide) return PARTITION_VERT_4;
      Debug.Assert(sswide * 2 == bwide);

      if (mbmi_right->bsize == subsize)
        return PARTITION_VERT;
      else
        return PARTITION_VERT_B;
    } else {
      // Smaller width and smaller height. Might be PARTITION_SPLIT or could be
      // PARTITION_HORZ_A or PARTITION_VERT_A. If subsize isn't halved in both
      // dimensions, we immediately know this is a split (which will recurse to
      // get to subsize). Otherwise look down and to the right. With
      // PARTITION_VERT_A, the right block will have height bhigh; with
      // PARTITION_HORZ_A, the lower block with have width bwide. Otherwise
      // it's PARTITION_SPLIT.
      if (sswide * 2 != bwide || sshigh * 2 != bhigh) return PARTITION_SPLIT;

      if (mi_size_wide[mbmi_below->bsize] == bwide) return PARTITION_HORZ_A;
      if (mi_size_high[mbmi_right->bsize] == bhigh) return PARTITION_VERT_A;

      return PARTITION_SPLIT;
    }
  }
  int vert_split = ((sswide < bwide) ? 1 : 0);
  int horz_split = ((sshigh < bhigh) ? 1 : 0);
  int split_idx = (vert_split << 1) | horz_split;
  Debug.Assert(split_idx != 0);

  /* static get_partition_base_partitions hoisted to get_partition_base_partitions */

  return get_partition_base_partitions[split_idx];
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_sb_size(SequenceHeader* seq_params, BLOCK_SIZE sb_size)
    {
  seq_params->sb_size = sb_size;
  seq_params->mib_size = mi_size_wide[seq_params->sb_size];
  seq_params->mib_size_log2 = mi_size_wide_log2[seq_params->sb_size];
}

    // Returns true if the frame is fully lossless at the coded resolution.
    // Note: If super-resolution is used, such a frame will still NOT be lossless at
    // the upscaled resolution.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_coded_lossless(AV1_COMMON* cm, MACROBLOCKD* xd)
    {
  int coded_lossless = 1;
  if ((cm->seg.enabled) != 0) {
    for (int i = 0; i < MAX_SEGMENTS; ++i) {
      if ((xd->lossless[i]) == 0) {
        coded_lossless = 0;
        break;
      }
    }
  } else {
    coded_lossless = xd->lossless[0];
  }
  return coded_lossless;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int is_valid_seq_level_idx(AV1_LEVEL seq_level_idx)
    {
  return ((seq_level_idx == SEQ_LEVEL_MAX ||
         (seq_level_idx < SEQ_LEVELS &&
          // The following levels are currently undefined.
          seq_level_idx != SEQ_LEVEL_2_2 && seq_level_idx != SEQ_LEVEL_2_3 &&
          seq_level_idx != SEQ_LEVEL_3_2 && seq_level_idx != SEQ_LEVEL_3_3 &&
          seq_level_idx != SEQ_LEVEL_4_2 && seq_level_idx != SEQ_LEVEL_4_3
          && seq_level_idx != SEQ_LEVEL_7_0 && seq_level_idx != SEQ_LEVEL_7_1 &&
          seq_level_idx != SEQ_LEVEL_7_2 && seq_level_idx != SEQ_LEVEL_7_3 &&
          seq_level_idx != SEQ_LEVEL_8_0 && seq_level_idx != SEQ_LEVEL_8_1 &&
          seq_level_idx != SEQ_LEVEL_8_2 && seq_level_idx != SEQ_LEVEL_8_3
         )) ? 1 : 0);
}

    /*!\endcond */

}

internal unsafe struct TPL_MV_REF
{
    public int_mv mfmv0;
    public uint8_t ref_frame_offset;
}

internal unsafe struct MV_REF
{
    public int_mv mv;
    public MV_REFERENCE_FRAME ref_frame;
}

internal unsafe struct RefCntBuffer
{
    public int ref_count;
    public uint order_hint;
    public fixed uint ref_order_hints[INTER_REFS_PER_FRAME];
    public uint display_order_hint;
    public fixed uint ref_display_order_hint[INTER_REFS_PER_FRAME];
    public uint pyramid_level;
    public int base_qindex;
    public MV_REF* mvs;
    public uint8_t* seg_map;
    public segmentation seg;
    public int mi_rows;
    public int mi_cols;
    public int width;
    public int height;
    public A8<WarpedMotionParams> global_motion;
    public int showable_frame;
    public uint8_t film_grain_params_present;
    public aom_film_grain_t film_grain_params;
    public aom_codec_frame_buffer_t raw_frame_buffer;
    public YV12_BUFFER_CONFIG buf;
    public int temporal_id;
    public int spatial_id;
    public FRAME_TYPE frame_type;
    public fixed int interp_filter_selected[SWITCHABLE];
    public fixed int8_t ref_deltas[REF_FRAMES];
    public fixed int8_t mode_deltas[MAX_MODE_LF_DELTAS];
    public FRAME_CONTEXT frame_context;
    public fixed int filter_level[2];
}

internal unsafe struct BufferPool
{
    public pthread_mutex_t pool_mutex;
    public void* cb_priv;
    public aom_get_frame_buffer_cb_fn_t get_fb_cb;
    public aom_release_frame_buffer_cb_fn_t release_fb_cb;
    public RefCntBuffer* frame_bufs;
    public uint8_t num_frame_bufs;
    public InternalFrameBufferList int_frame_buffers;
}

internal unsafe struct CdefInfo
{
    public P3<uint16_t> colbuf;
    public P3<uint16_t> linebuf;
    public uint16_t* srcbuf;
    public A3<size_t> allocated_colbuf_size;
    public A3<size_t> allocated_linebuf_size;
    public size_t allocated_srcbuf_size;
    public int cdef_damping;
    public int nb_cdef_strengths;
    public fixed int cdef_strengths[CDEF_MAX_STRENGTHS];
    public fixed int cdef_uv_strengths[CDEF_MAX_STRENGTHS];
    public int cdef_bits;
    public int allocated_mi_rows;
    public int allocated_num_workers;
}

internal unsafe struct DeltaQInfo
{
    public int delta_q_present_flag;
    public int delta_q_res;
    public int delta_lf_present_flag;
    public int delta_lf_res;
    public int delta_lf_multi;
}

internal unsafe struct OrderHintInfo
{
    public int enable_order_hint;
    public int order_hint_bits_minus_1;
    public int enable_dist_wtd_comp;
    public int enable_ref_frame_mvs;
}

// Sequence header structure.
// Note: All syntax elements of sequence_header_obu that need to be
// bit-identical across multiple sequence headers must be part of this struct,
// so that consistency is checked by are_seq_headers_consistent() function.
// One exception is the last member 'op_params' that is ignored by
// are_seq_headers_consistent() function.
internal unsafe struct SequenceHeader
{
    public int num_bits_width;
    public int num_bits_height;
    public int max_frame_width;
    public int max_frame_height;
    public uint8_t frame_id_numbers_present_flag;
    public int frame_id_length;
    public int delta_frame_id_length;
    public BLOCK_SIZE sb_size;
    public int mib_size;
    public int mib_size_log2;
    public OrderHintInfo order_hint_info;
    public uint8_t force_screen_content_tools;
    public uint8_t still_picture;
    public uint8_t reduced_still_picture_hdr;
    public uint8_t force_integer_mv;
    public uint8_t enable_filter_intra;
    public uint8_t enable_intra_edge_filter;
    public uint8_t enable_interintra_compound;
    public uint8_t enable_masked_compound;
    public uint8_t enable_dual_filter;
    public uint8_t enable_warped_motion;
    public uint8_t enable_superres;
    public uint8_t enable_cdef;
    public uint8_t enable_restoration;
    public BITSTREAM_PROFILE profile;
    public aom_bit_depth_t bit_depth;
    public uint8_t use_highbitdepth;
    public uint8_t monochrome;
    public aom_color_primaries_t color_primaries;
    public aom_transfer_characteristics_t transfer_characteristics;
    public aom_matrix_coefficients_t matrix_coefficients;
    public int color_range;
    public int subsampling_x;
    public int subsampling_y;
    public aom_chroma_sample_position_t chroma_sample_position;
    public uint8_t separate_uv_delta_q;
    public uint8_t film_grain_params_present;
    public int operating_points_cnt_minus_1;
    public fixed int operating_point_idc[MAX_NUM_OPERATING_POINTS];
    public bool has_nonzero_operating_point_idc;
    public int timing_info_present;
    public aom_timing_info_t timing_info;
    public uint8_t decoder_model_info_present_flag;
    public aom_dec_model_info_t decoder_model_info;
    public uint8_t display_model_info_present_flag;
    public fixed AV1_LEVEL seq_level_idx[MAX_NUM_OPERATING_POINTS];
    public fixed uint8_t tier[MAX_NUM_OPERATING_POINTS];
    public A33<aom_dec_model_op_parameters_t> op_params;
}

internal unsafe struct SkipModeInfo
{
    public int skip_mode_allowed;
    public int skip_mode_flag;
    public int ref_frame_idx_0;
    public int ref_frame_idx_1;
}

internal unsafe struct CurrentFrame
{
    public FRAME_TYPE frame_type;
    public REFERENCE_MODE reference_mode;
    public uint order_hint;
    public uint display_order_hint;
    public uint pyramid_level;
    public uint frame_number;
    public SkipModeInfo skip_mode_info;
    public int refresh_frame_flags;
    public int frame_refs_short_signaling;
}

internal unsafe struct FeatureFlags
{
    public bool disable_cdf_update;
    public bool allow_high_precision_mv;
    public bool cur_frame_force_integer_mv;
    public bool allow_screen_content_tools;
    public bool allow_intrabc;
    public bool allow_warped_motion;
    public bool allow_ref_frame_mvs;
    public bool coded_lossless;
    public bool all_lossless;
    public bool reduced_tx_set_used;
    public bool error_resilient_mode;
    public bool switchable_motion_mode;
    public TX_MODE tx_mode;
    public InterpFilter interp_filter;
    public int primary_ref_frame;
    public int byte_alignment;
    public REFRESH_FRAME_CONTEXT_MODE refresh_frame_context;
}

internal unsafe struct CommonTileParams
{
    public int cols;
    public int rows;
    public int max_width_sb;
    public int max_height_sb;
    public int min_inner_width;
    public int uniform_spacing;
    public int log2_cols;
    public int log2_rows;
    public int width;
    public int height;
    public int min_log2_cols;
    public int min_log2_rows;
    public int max_log2_cols;
    public int max_log2_rows;
    public int min_log2;
    public fixed int col_start_sb[MAX_TILE_COLS + 1];
    public fixed int row_start_sb[MAX_TILE_ROWS + 1];
    public uint large_scale;
    public uint single_tile_decoding;
}

internal unsafe struct CommonModeInfoParams
{
    public int mb_rows;
    public int mb_cols;
    public int MBs;
    public int mi_rows;
    public int mi_cols;
    public MB_MODE_INFO* mi_alloc;
    public int mi_alloc_size;
    public int mi_alloc_stride;
    public BLOCK_SIZE mi_alloc_bsize;
    public MB_MODE_INFO** mi_grid_base;
    public int mi_grid_size;
    public int mi_stride;
    public TX_TYPE* tx_type_map;
    public delegate*<CommonModeInfoParams*, void> free_mi;
    public delegate*<CommonModeInfoParams*, void> setup_mi;
    public delegate*<CommonModeInfoParams*, int, int, int, void> set_mb_mi;
}

internal unsafe struct CommonQuantParams
{
    public int base_qindex;
    public int sharpness;
    public int y_dc_delta_q;
    public int u_dc_delta_q;
    public int v_dc_delta_q;
    public int u_ac_delta_q;
    public int v_ac_delta_q;
    public A8<A2<int16_t>> y_dequant_QTX;
    public A8<A2<int16_t>> u_dequant_QTX;
    public A8<A2<int16_t>> v_dequant_QTX;
    public A16<A3<P19<qm_val_t>>> giqmatrix;
    public A16<A3<P19<qm_val_t>>> gqmatrix;
    public A8<P19<qm_val_t>> y_iqmatrix;
    public A8<P19<qm_val_t>> u_iqmatrix;
    public A8<P19<qm_val_t>> v_iqmatrix;
    public bool using_qmatrix;
    public int qmatrix_level_y;
    public int qmatrix_level_u;
    public int qmatrix_level_v;
}

internal unsafe struct CommonContexts
{
    public PARTITION_CONTEXT** partition;
    public PP3<ENTROPY_CONTEXT> entropy;
    public TXFM_CONTEXT** txfm;
    public int num_planes;
    public int num_tile_rows;
    public int num_mi_cols;
}

internal unsafe struct AV1_COMMON
{
    public CurrentFrame current_frame;
    public aom_internal_error_info* error;
    public int width;
    public int height;
    public int render_width;
    public int render_height;
    public int superres_upscaled_width;
    public int superres_upscaled_height;
    public uint8_t superres_scale_denominator;
    public fixed uint32_t buffer_removal_times[MAX_NUM_OPERATING_POINTS + 1];
    public uint32_t frame_presentation_time;
    public RefCntBuffer* prev_frame;
    public RefCntBuffer* cur_frame;
    public fixed int remapped_ref_idx[REF_FRAMES];
    public scale_factors sf_identity;
    public A8<scale_factors> ref_scale_factors;
    public P8<RefCntBuffer> ref_frame_map;
    public int show_frame;
    public int showable_frame;
    public int show_existing_frame;
    public FeatureFlags features;
    public CommonModeInfoParams mi_params;
    public CommonQuantParams quant_params;
    public segmentation seg;
    public uint8_t* last_frame_seg_map;
    public loop_filter_info_n lf_info;
    public loopfilter lf;
    public A3<RestorationInfo> rst_info;
    public int32_t* rst_tmpbuf;
    public RestorationLineBuffers* rlbs;
    public YV12_BUFFER_CONFIG rst_frame;
    public CdefInfo cdef_info;
    public aom_film_grain_t film_grain_params;
    public DeltaQInfo delta_q_info;
    public A8<WarpedMotionParams> global_motion;
    public SequenceHeader* seq_params;
    public FRAME_CONTEXT* fc;
    public FRAME_CONTEXT* default_frame_context;
    public CommonTileParams tiles;
    public BufferPool* buffer_pool;
    public CommonContexts above_contexts;
    public int current_frame_id;
    public fixed int ref_frame_id[REF_FRAMES];
    public TPL_MV_REF* tpl_mvs;
    public int tpl_mvs_mem_size;
    public fixed int ref_frame_sign_bias[REF_FRAMES];
    public fixed int8_t ref_frame_side[REF_FRAMES];
    public int temporal_layer_id;
    public int spatial_layer_id;
}
