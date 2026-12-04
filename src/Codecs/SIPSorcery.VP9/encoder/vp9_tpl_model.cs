//-----------------------------------------------------------------------------
// Filename: vp9_tpl_model.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_tpl_model.h
//  - vp9/encoder/vp9_tpl_model.c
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
 *  Copyright (c) 2023 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_tpl_model
{
    // ---- vp9_tpl_model.h ----

    internal const double M_LOG2_E = 0.693147180559945309417;

    internal const int TPL_DEP_COST_SCALE_LOG2 = 4;


    // ---- vp9_tpl_model.c ----

    private static int init_gop_frames_rc(VP9_COMP* cpi, GF_PICTURE* gf_picture, GF_GROUP* gf_group, int* tpl_group_frames)
    {
  VP9_COMMON* cm = &cpi->common;
  int frame_idx = 0;
  int i;
  int extend_frame_count = 0;
  int pframe_qindex = cpi->tpl_stats[2].base_qindex;
  int frame_gop_offset = 0;

  int added_overlay = 0;

  RefCntBuffer* frame_bufs = (RefCntBuffer*)&(cm->buffer_pool->frame_bufs);
  int8_t* recon_frame_index = stackalloc int8_t[REFS_PER_FRAME+MAX_ARF_LAYERS];

  memset(recon_frame_index, -1, (9 * sizeof(int8_t)));

  for (i = 0; i < FRAME_BUFFERS; ++i) {
    if (frame_bufs[i].ref_count == 0) {
      alloc_frame_mvs(cm, i);
      if ((vpx_realloc_frame_buffer(&frame_bufs[i].buf, cm->width, cm->height,
                                   cm->subsampling_x, cm->subsampling_y,
                                   VP9_ENC_BORDER_IN_PIXELS, cm->byte_alignment,
                                   null, null, null)) != 0)
        vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                           "Failed to allocate frame buffer");

      recon_frame_index[frame_idx] = (sbyte)i;
      ++frame_idx;

      if (frame_idx >= REFS_PER_FRAME + cpi->oxcf.enable_auto_arf) break;
    }
  }

  for (i = 0; i < REFS_PER_FRAME + 1; ++i) {
    Debug.Assert(recon_frame_index[i] >= 0);
    cpi->tpl_recon_frames[i] = &frame_bufs[recon_frame_index[i]].buf;
  }

  *tpl_group_frames = 0;

  int* ref_table = stackalloc int[3];

  if (gf_group->index == 1 && gf_group->update_type[1] == ARF_UPDATE) {
    if (gf_group->update_type[0] == KF_UPDATE) {
      // This is the only frame in ref buffer. We need it to be on
      // gf_picture[0].
      for (i = 0; i < 3; ++i) ref_table[i] = -REFS_PER_FRAME;

      gf_picture[0].frame =
          addr(ref cm->buffer_pool
               ->frame_bufs[cm->ref_frame_map[gf_group->update_ref_idx[0]]]
               .buf);
      ref_table[gf_group->update_ref_idx[0]] = 0;

      for (i = 0; i < 3; ++i) gf_picture[0].ref_frame[i] = -REFS_PER_FRAME;
      gf_picture[0].update_type = gf_group->update_type[0];
    } else {
      for (i = 0; i < REFS_PER_FRAME; i++) {
        if (cm->ref_frame_map[i] != -1) {
          gf_picture[-i].frame =
              addr(ref cm->buffer_pool->frame_bufs[cm->ref_frame_map[i]].buf);
          ref_table[i] = -i;
        } else {
          ref_table[i] = -REFS_PER_FRAME;
        }
      }
      for (i = 0; i < 3; ++i) {
        gf_picture[0].ref_frame[i] = ref_table[i];
      }
    }
    ++*tpl_group_frames;

    // Initialize base layer ARF frame
    gf_picture[1].frame = cpi->Source;
    for (i = 0; i < 3; ++i) gf_picture[1].ref_frame[i] = ref_table[i];
    gf_picture[1].update_type = gf_group->update_type[1];
    ref_table[gf_group->update_ref_idx[1]] = 1;

    ++*tpl_group_frames;
  } else {
    Debug.Assert(gf_group->index == 0);
    if (gf_group->update_type[0] == KF_UPDATE) {
      // This is the only frame in ref buffer. We need it to be on
      // gf_picture[0].
      gf_picture[0].frame = cpi->Source;
      for (i = 0; i < 3; ++i) gf_picture[0].ref_frame[i] = -REFS_PER_FRAME;
      gf_picture[0].update_type = gf_group->update_type[0];

      for (i = 0; i < 3; ++i) ref_table[i] = -REFS_PER_FRAME;
      ref_table[gf_group->update_ref_idx[0]] = 0;
    } else {
      // Initialize ref table
      for (i = 0; i < REFS_PER_FRAME; i++) {
        if (cm->ref_frame_map[i] != -1) {
          gf_picture[-i].frame =
              addr(ref cm->buffer_pool->frame_bufs[cm->ref_frame_map[i]].buf);
          ref_table[i] = -i;
        } else {
          ref_table[i] = -REFS_PER_FRAME;
        }
      }
      for (i = 0; i < 3; ++i) {
        gf_picture[0].ref_frame[i] = ref_table[i];
      }
      gf_picture[0].update_type = gf_group->update_type[0];
      if (gf_group->update_type[0] != OVERLAY_UPDATE &&
          gf_group->update_ref_idx[0] != -1) {
        ref_table[gf_group->update_ref_idx[0]] = 0;
      }
    }
    ++*tpl_group_frames;
  }

  int has_arf = ((gf_group->gf_group_size > 1 && gf_group->update_type[1] == ARF_UPDATE &&
      gf_group->update_type[gf_group->gf_group_size] == OVERLAY_UPDATE) ? 1 : 0);

  // Initialize P frames
  for (frame_idx = *tpl_group_frames; frame_idx < MAX_ARF_GOP_SIZE;
       ++frame_idx) {
    if (frame_idx >= gf_group->gf_group_size && (has_arf == 0)) break;
    lookahead_entry* buf;
    frame_gop_offset = gf_group->frame_gop_index[frame_idx];
    buf = vp9_lookahead_peek(cpi->lookahead, frame_gop_offset - 1);

    if (buf == null) break;

    gf_picture[frame_idx].frame = &buf->img;
    for (i = 0; i < 3; ++i) {
      gf_picture[frame_idx].ref_frame[i] = ref_table[i];
    }

    if (gf_group->update_type[frame_idx] != OVERLAY_UPDATE &&
        gf_group->update_ref_idx[frame_idx] != -1) {
      ref_table[gf_group->update_ref_idx[frame_idx]] = frame_idx;
    }

    gf_picture[frame_idx].update_type = gf_group->update_type[frame_idx];

    ++*tpl_group_frames;

    // The length of group of pictures is baseline_gf_interval, plus the
    // beginning golden frame from last GOP, plus the last overlay frame in
    // the same GOP.
    if (frame_idx == gf_group->gf_group_size) {
      added_overlay = 1;

      ++frame_idx;
      ++frame_gop_offset;
      break;
    }

    if (frame_idx == gf_group->gf_group_size - 1 &&
        gf_group->update_type[gf_group->gf_group_size] != OVERLAY_UPDATE) {
      ++frame_idx;
      ++frame_gop_offset;
      break;
    }
  }

  int lst_index = frame_idx - 1;
  // Extend two frames outside the current gf group.
  for (; (has_arf != 0) && frame_idx < MAX_LAG_BUFFERS && extend_frame_count < 2;
       ++frame_idx) {
    lookahead_entry* buf = vp9_lookahead_peek(cpi->lookahead, frame_gop_offset - 1);

    if (buf == null) break;

    cpi->tpl_stats[frame_idx].base_qindex = pframe_qindex;

    gf_picture[frame_idx].frame = &buf->img;
    gf_picture[frame_idx].ref_frame[0] = gf_picture[lst_index].ref_frame[0];
    gf_picture[frame_idx].ref_frame[1] = gf_picture[lst_index].ref_frame[1];
    gf_picture[frame_idx].ref_frame[2] = gf_picture[lst_index].ref_frame[2];

    if (gf_picture[frame_idx].ref_frame[0] >
            gf_picture[frame_idx].ref_frame[1] &&
        gf_picture[frame_idx].ref_frame[0] >
            gf_picture[frame_idx].ref_frame[2]) {
      gf_picture[frame_idx].ref_frame[0] = lst_index;
    } else if (gf_picture[frame_idx].ref_frame[1] >
                   gf_picture[frame_idx].ref_frame[0] &&
               gf_picture[frame_idx].ref_frame[1] >
                   gf_picture[frame_idx].ref_frame[2]) {
      gf_picture[frame_idx].ref_frame[1] = lst_index;
    } else {
      gf_picture[frame_idx].ref_frame[2] = lst_index;
    }

    gf_picture[frame_idx].update_type = LF_UPDATE;
    lst_index = frame_idx;
    ++*tpl_group_frames;
    ++extend_frame_count;
    ++frame_gop_offset;
  }

  return extend_frame_count + added_overlay;
}

    private static int init_gop_frames(VP9_COMP* cpi, GF_PICTURE* gf_picture, GF_GROUP* gf_group, int* tpl_group_frames)
    {
  if (((cpi->ext_ratectrl.ready) != 0) &&
      (cpi->ext_ratectrl.funcs.rc_type & VPX_RC_GOP) != 0) {
    return init_gop_frames_rc(cpi, gf_picture, gf_group, tpl_group_frames);
  }

  VP9_COMMON* cm = &cpi->common;
  int frame_idx = 0;
  int i;
  int gld_index = -1;
  int alt_index = -2;
  int lst_index = -1;
  int* arf_index_stack = stackalloc int[MAX_ARF_LAYERS];
  int arf_stack_size = 0;
  int extend_frame_count = 0;
  int pframe_qindex = cpi->tpl_stats[2].base_qindex;
  int frame_gop_offset = 0;

  RefCntBuffer* frame_bufs = (RefCntBuffer*)&(cm->buffer_pool->frame_bufs);
  int8_t* recon_frame_index = stackalloc int8_t[REFS_PER_FRAME+MAX_ARF_LAYERS];

  memset(recon_frame_index, -1, (9 * sizeof(int8_t)));
  stack_init(arf_index_stack, MAX_ARF_LAYERS);

  for (i = 0; i < FRAME_BUFFERS; ++i) {
    if (frame_bufs[i].ref_count == 0) {
      alloc_frame_mvs(cm, i);
      if ((vpx_realloc_frame_buffer(&frame_bufs[i].buf, cm->width, cm->height,
                                   cm->subsampling_x, cm->subsampling_y,
                                   VP9_ENC_BORDER_IN_PIXELS, cm->byte_alignment,
                                   null, null, null)) != 0)
        vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                           "Failed to allocate frame buffer");

      recon_frame_index[frame_idx] = (sbyte)i;
      ++frame_idx;

      if (frame_idx >= REFS_PER_FRAME + cpi->oxcf.enable_auto_arf) break;
    }
  }

  for (i = 0; i < REFS_PER_FRAME + 1; ++i) {
    Debug.Assert(recon_frame_index[i] >= 0);
    cpi->tpl_recon_frames[i] = &frame_bufs[recon_frame_index[i]].buf;
  }

  *tpl_group_frames = 0;

  // Initialize Golden reference frame.
  gf_picture[0].frame = get_ref_frame_buffer(cpi, GOLDEN_FRAME);
  for (i = 0; i < 3; ++i) gf_picture[0].ref_frame[i] = -REFS_PER_FRAME;
  gf_picture[0].update_type = gf_group->update_type[0];
  gld_index = 0;
  ++*tpl_group_frames;

  gf_picture[-1].frame = get_ref_frame_buffer(cpi, LAST_FRAME);
  gf_picture[-2].frame = get_ref_frame_buffer(cpi, ALTREF_FRAME);

  // Initialize base layer ARF frame
  gf_picture[1].frame = cpi->Source;
  gf_picture[1].ref_frame[0] = gld_index;
  gf_picture[1].ref_frame[1] = lst_index;
  gf_picture[1].ref_frame[2] = alt_index;
  gf_picture[1].update_type = gf_group->update_type[1];
  alt_index = 1;
  ++*tpl_group_frames;

  // Initialize P frames
  for (frame_idx = 2; frame_idx < MAX_ARF_GOP_SIZE; ++frame_idx) {
    lookahead_entry* buf;
    frame_gop_offset = gf_group->frame_gop_index[frame_idx];
    buf = vp9_lookahead_peek(cpi->lookahead, frame_gop_offset - 1);

    if (buf == null) break;

    gf_picture[frame_idx].frame = &buf->img;
    gf_picture[frame_idx].ref_frame[0] = gld_index;
    gf_picture[frame_idx].ref_frame[1] = lst_index;
    gf_picture[frame_idx].ref_frame[2] = alt_index;
    gf_picture[frame_idx].update_type = gf_group->update_type[frame_idx];

    switch (gf_group->update_type[frame_idx]) {
      case ARF_UPDATE:
        stack_push(arf_index_stack, alt_index, arf_stack_size);
        ++arf_stack_size;
        alt_index = frame_idx;
        break;
      case LF_UPDATE: lst_index = frame_idx; break;
      case OVERLAY_UPDATE:
        gld_index = frame_idx;
        alt_index = stack_pop(arf_index_stack, arf_stack_size);
        --arf_stack_size;
        break;
      case USE_BUF_FRAME:
        lst_index = alt_index;
        alt_index = stack_pop(arf_index_stack, arf_stack_size);
        --arf_stack_size;
        break;
      default: break;
    }

    ++*tpl_group_frames;

    // The length of group of pictures is baseline_gf_interval, plus the
    // beginning golden frame from last GOP, plus the last overlay frame in
    // the same GOP.
    if (frame_idx == gf_group->gf_group_size) break;
  }

  alt_index = -1;
  ++frame_idx;
  ++frame_gop_offset;

  // Extend two frames outside the current gf group.
  for (; frame_idx < MAX_LAG_BUFFERS && extend_frame_count < 2; ++frame_idx) {
    lookahead_entry* buf = vp9_lookahead_peek(cpi->lookahead, frame_gop_offset - 1);

    if (buf == null) break;

    cpi->tpl_stats[frame_idx].base_qindex = pframe_qindex;

    gf_picture[frame_idx].frame = &buf->img;
    gf_picture[frame_idx].ref_frame[0] = gld_index;
    gf_picture[frame_idx].ref_frame[1] = lst_index;
    gf_picture[frame_idx].ref_frame[2] = alt_index;
    gf_picture[frame_idx].update_type = LF_UPDATE;
    lst_index = frame_idx;
    ++*tpl_group_frames;
    ++extend_frame_count;
    ++frame_gop_offset;
  }

  return extend_frame_count;
}

    private static void init_tpl_stats(VP9_COMP* cpi)
    {
  int frame_idx;
  for (frame_idx = 0; frame_idx < MAX_ARF_GOP_SIZE; ++frame_idx) {
    TplDepFrame* tpl_frame = addr(ref cpi->tpl_stats[frame_idx]);
    memset(tpl_frame->tpl_stats_ptr, 0,
           tpl_frame->height * tpl_frame->width *
               sizeof(TplDepStats));
    tpl_frame->is_valid = 0;
  }
}

    private static void free_tpl_frame_stats_list(VpxTplGopStats* tpl_gop_stats)
    {
  int frame_idx;
  for (frame_idx = 0; frame_idx < tpl_gop_stats->size; ++frame_idx) {
    vpx_free(tpl_gop_stats->frame_stats_list[frame_idx].block_stats_list);
  }
  vpx_free(tpl_gop_stats->frame_stats_list);
}

    private static void init_tpl_stats_before_propagation(vpx_internal_error_info* error_info, VpxTplGopStats* tpl_gop_stats, TplDepFrame* tpl_stats, int tpl_gop_frames, int frame_width, int frame_height)
    {
  int frame_idx;
  free_tpl_frame_stats_list(tpl_gop_stats);
  { Debug.Assert((error_info)->setjmp != 0); tpl_gop_stats->frame_stats_list = (VpxTplFrameStats*)(vpx_calloc(tpl_gop_frames, sizeof(VpxTplFrameStats))); if (tpl_gop_stats->frame_stats_list == null) vpx_internal_error(error_info, VPX_CODEC_MEM_ERROR, "Failed to allocate tpl_gop_stats->frame_stats_list"); }
  tpl_gop_stats->size = tpl_gop_frames;
  for (frame_idx = 0; frame_idx < tpl_gop_frames; ++frame_idx) {
    int mi_rows = tpl_stats[frame_idx].mi_rows;
    int mi_cols = tpl_stats[frame_idx].mi_cols;
    { Debug.Assert((error_info)->setjmp != 0); tpl_gop_stats->frame_stats_list[frame_idx].block_stats_list = (VpxTplBlockStats*)(vpx_calloc( mi_rows * mi_cols, sizeof(VpxTplBlockStats))); if (tpl_gop_stats->frame_stats_list[frame_idx].block_stats_list == null) vpx_internal_error(error_info, VPX_CODEC_MEM_ERROR, "Failed to allocate tpl_gop_stats->frame_stats_list[frame_idx].block_stats_list"); }
    tpl_gop_stats->frame_stats_list[frame_idx].num_blocks = mi_rows * mi_cols;
    tpl_gop_stats->frame_stats_list[frame_idx].frame_width = frame_width;
    tpl_gop_stats->frame_stats_list[frame_idx].frame_height = frame_height;
  }
}

    private static uint32_t motion_compensated_prediction(VP9_COMP* cpi, ThreadData* td, uint8_t* cur_frame_buf, uint8_t* ref_frame_buf, int stride, BLOCK_SIZE bsize, MV* mv)
    {
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  MV_SPEED_FEATURES* mv_sf = &cpi->sf.mv;
  SEARCH_METHODS search_method = NSTEP;
  int step_param;
  int sadpb = x->sadperbit16;
  uint32_t bestsme = UINT_MAX;
  uint32_t distortion;
  uint32_t sse;
  int* cost_list = stackalloc int[5];
  MvLimits tmp_mv_limits = x->mv_limits;

  MV best_ref_mv1 = new MV { row = 0, col = 0 };
  MV best_ref_mv1_full; /* full-pixel value of best_ref_mv1 */

  best_ref_mv1_full.col = (short)(best_ref_mv1.col >> 3);
  best_ref_mv1_full.row = (short)(best_ref_mv1.row >> 3);

  // Setup frame pointers
  x->plane[0].src.buf = cur_frame_buf;
  x->plane[0].src.stride = stride;
  xd->plane[0].pre[0].buf = ref_frame_buf;
  xd->plane[0].pre[0].stride = stride;

  step_param = mv_sf->reduce_first_step_size;
  step_param = VPXMIN(step_param, MAX_MVSEARCH_STEPS - 2);

  vp9_set_mv_search_range(&x->mv_limits, &best_ref_mv1);

  vp9_full_pixel_search(cpi, x, bsize, &best_ref_mv1_full, step_param,
                        search_method, sadpb, cond_cost_list(cpi, cost_list),
                        &best_ref_mv1, mv, 0, 0);

  /* restore UMV window */
  x->mv_limits = tmp_mv_limits;

  // TODO(yunqing): may use higher tap interp filter than 2 taps.
  // Ignore mv costing by sending NULL pointer instead of cost array
  bestsme = cpi->find_fractional_mv_step(
      x, mv, &best_ref_mv1, cpi->common.allow_high_precision_mv, x->errorperbit,
      addr(ref cpi->fn_ptr[bsize]), 0, mv_sf->subpel_search_level,
      cond_cost_list(cpi, cost_list), null, null, &distortion, &sse, null, 0, 0,
      USE_2_TAPS);

  return bestsme;
}

    private static int get_overlap_area(int grid_pos_row, int grid_pos_col, int ref_pos_row, int ref_pos_col, int block, BLOCK_SIZE bsize)
    {
  int width = 0; int height = 0;
  int bw = 4 << b_width_log2_lookup[bsize];
  int bh = 4 << b_height_log2_lookup[bsize];

  switch (block) {
    case 0:
      width = grid_pos_col + bw - ref_pos_col;
      height = grid_pos_row + bh - ref_pos_row;
      break;
    case 1:
      width = ref_pos_col + bw - grid_pos_col;
      height = grid_pos_row + bh - ref_pos_row;
      break;
    case 2:
      width = grid_pos_col + bw - ref_pos_col;
      height = ref_pos_row + bh - grid_pos_row;
      break;
    case 3:
      width = ref_pos_col + bw - grid_pos_col;
      height = ref_pos_row + bh - grid_pos_row;
      break;
    default: Debug.Assert(0 != 0);
  break; }

  return width * height;
}

    private static int round_floor(int ref_pos, int bsize_pix)
    {
  int round;
  if (ref_pos < 0)
    round = -(1 + (-ref_pos - 1) / bsize_pix);
  else
    round = ref_pos / bsize_pix;

  return round;
}

    private static void tpl_model_store(TplDepStats* tpl_stats, int mi_row, int mi_col, BLOCK_SIZE bsize, int stride)
    {
  int mi_height = num_8x8_blocks_high_lookup[bsize];
  int mi_width = num_8x8_blocks_wide_lookup[bsize];
  TplDepStats* src_stats = &tpl_stats[mi_row * stride + mi_col];
  int idx; int idy;

  for (idy = 0; idy < mi_height; ++idy) {
    for (idx = 0; idx < mi_width; ++idx) {
      TplDepStats* tpl_ptr = &tpl_stats[(mi_row + idy) * stride + mi_col + idx];
      int64_t mc_flow = tpl_ptr->mc_flow;
      int64_t mc_ref_cost = tpl_ptr->mc_ref_cost;
      *tpl_ptr = *src_stats;
      tpl_ptr->mc_flow = mc_flow;
      tpl_ptr->mc_ref_cost = mc_ref_cost;
      tpl_ptr->mc_dep_cost = tpl_ptr->intra_cost + tpl_ptr->mc_flow;
    }
  }
}

    private static void tpl_store_before_propagation(VpxTplBlockStats* tpl_block_stats, TplDepStats* tpl_stats, int mi_row, int mi_col, BLOCK_SIZE bsize, int src_stride, int64_t recon_error, int64_t pred_error, int64_t rate_cost, int ref_frame_idx, int mi_rows, int mi_cols)
    {
  int mi_height = num_8x8_blocks_high_lookup[bsize];
  int mi_width = num_8x8_blocks_wide_lookup[bsize];
  TplDepStats* src_stats = &tpl_stats[mi_row * src_stride + mi_col];
  int idx; int idy;

  for (idy = 0; idy < mi_height; ++idy) {
    for (idx = 0; idx < mi_width; ++idx) {
      if (mi_row + idy >= mi_rows || mi_col + idx >= mi_cols) continue;
      VpxTplBlockStats* tpl_block_stats_ptr = &tpl_block_stats[(mi_row + idy) * mi_cols + mi_col + idx];
      tpl_block_stats_ptr->row = (short)(mi_row * 8 + idy * 8);
      tpl_block_stats_ptr->col = (short)(mi_col * 8 + idx * 8);
      tpl_block_stats_ptr->inter_cost = src_stats->inter_cost;
      tpl_block_stats_ptr->intra_cost = src_stats->intra_cost;
      // inter/intra_cost here is calculated with SATD which should be close
      // enough to be used as inter/intra_pred_error
      tpl_block_stats_ptr->inter_pred_err = src_stats->inter_cost;
      tpl_block_stats_ptr->intra_pred_err = src_stats->intra_cost;
      tpl_block_stats_ptr->srcrf_dist = recon_error << TPL_DEP_COST_SCALE_LOG2;
      tpl_block_stats_ptr->srcrf_rate = rate_cost << TPL_DEP_COST_SCALE_LOG2;
      tpl_block_stats_ptr->pred_error = pred_error << TPL_DEP_COST_SCALE_LOG2;
      tpl_block_stats_ptr->mv_r = (short)((src_stats->mv.as_mv.row >= 0 ? 1 : -1) *
                                  (abs(src_stats->mv.as_mv.row) + 4) / 8);
      tpl_block_stats_ptr->mv_c = (short)((src_stats->mv.as_mv.col >= 0 ? 1 : -1) *
                                  (abs(src_stats->mv.as_mv.col) + 4) / 8);
      tpl_block_stats_ptr->ref_frame_index = ref_frame_idx;
    }
  }
}

    private static void tpl_model_update_b(TplDepFrame* tpl_frame, TplDepStats* tpl_stats, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  if (tpl_stats->ref_frame_index < 0) return;

  TplDepFrame* ref_tpl_frame = &tpl_frame[tpl_stats->ref_frame_index];
  TplDepStats* ref_stats = ref_tpl_frame->tpl_stats_ptr;
  MV mv = tpl_stats->mv.as_mv;
  int mv_row = mv.row >> 3;
  int mv_col = mv.col >> 3;

  int ref_pos_row = mi_row * MI_SIZE + mv_row;
  int ref_pos_col = mi_col * MI_SIZE + mv_col;

  int bw = 4 << b_width_log2_lookup[bsize];
  int bh = 4 << b_height_log2_lookup[bsize];
  int mi_height = num_8x8_blocks_high_lookup[bsize];
  int mi_width = num_8x8_blocks_wide_lookup[bsize];
  int pix_num = bw * bh;

  // top-left on grid block location in pixel
  int grid_pos_row_base = round_floor(ref_pos_row, bh) * bh;
  int grid_pos_col_base = round_floor(ref_pos_col, bw) * bw;
  int block;

  for (block = 0; block < 4; ++block) {
    int grid_pos_row = grid_pos_row_base + bh * (block >> 1);
    int grid_pos_col = grid_pos_col_base + bw * (block & 0x01);

    if (grid_pos_row >= 0 && grid_pos_row < ref_tpl_frame->mi_rows * MI_SIZE &&
        grid_pos_col >= 0 && grid_pos_col < ref_tpl_frame->mi_cols * MI_SIZE) {
      int overlap_area = get_overlap_area(
          grid_pos_row, grid_pos_col, ref_pos_row, ref_pos_col, block, bsize);
      int ref_mi_row = round_floor(grid_pos_row, bh) * mi_height;
      int ref_mi_col = round_floor(grid_pos_col, bw) * mi_width;

      int64_t mc_flow = tpl_stats->mc_dep_cost -
                        (tpl_stats->mc_dep_cost * tpl_stats->inter_cost) /
                            tpl_stats->intra_cost;

      int idx; int idy;

      for (idy = 0; idy < mi_height; ++idy) {
        for (idx = 0; idx < mi_width; ++idx) {
          TplDepStats* des_stats = &ref_stats[(ref_mi_row + idy) * ref_tpl_frame->stride +
                         (ref_mi_col + idx)];

          des_stats->mc_flow += (mc_flow * overlap_area) / pix_num;
          des_stats->mc_ref_cost +=
              ((tpl_stats->intra_cost - tpl_stats->inter_cost) * overlap_area) /
              pix_num;
          Debug.Assert(overlap_area >= 0);
        }
      }
    }
  }
}

    private static void tpl_model_update(TplDepFrame* tpl_frame, TplDepStats* tpl_stats, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  int idx; int idy;
  int mi_height = num_8x8_blocks_high_lookup[bsize];
  int mi_width = num_8x8_blocks_wide_lookup[bsize];

  for (idy = 0; idy < mi_height; ++idy) {
    for (idx = 0; idx < mi_width; ++idx) {
      TplDepStats* tpl_ptr = &tpl_stats[(mi_row + idy) * tpl_frame->stride + (mi_col + idx)];
      tpl_model_update_b(tpl_frame, tpl_ptr, mi_row + idy, mi_col + idx,
                         BLOCK_8X8);
    }
  }
}

    private static void get_quantize_error(MACROBLOCK* x, int plane, tran_low_t* coeff, tran_low_t* qcoeff, tran_low_t* dqcoeff, TX_SIZE tx_size, int64_t* recon_error, int64_t* sse, uint16_t* eob)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  macroblock_plane* p = addr(ref x->plane[plane]);
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  ScanOrder* scan_order = &vp9_default_scan_orders[tx_size];
  int pix_num = 1 << num_pels_log2_lookup[txsize_to_bsize[tx_size]];
  int shift = tx_size == TX_32X32 ? 0 : 2;

  // skip block condition should be handled before this is called.
  Debug.Assert((x->skip_block) == 0);

  vp9_quantize_fp_32x32_simd(coeff, pix_num, p, qcoeff, dqcoeff, pd->dequant, eob,
                        scan_order);

  *recon_error = vp9_block_error_simd(coeff, dqcoeff, pix_num, sse) >> shift;
  *recon_error = VPXMAX(*recon_error, 1);

  *sse = (*sse) >> shift;
  *sse = VPXMAX(*sse, 1);
}

    internal static void vp9_wht_fwd_txfm(int16_t* src_diff, int bw, tran_low_t* coeff, TX_SIZE tx_size)
    {
  switch (tx_size) {
    case TX_8X8: vpx_hadamard_8x8_simd(src_diff, bw, coeff); break;
    case TX_16X16: vpx_hadamard_16x16_simd(src_diff, bw, coeff); break;
    case TX_32X32: vpx_hadamard_32x32_simd(src_diff, bw, coeff); break;
    default: Debug.Assert(0 != 0);
  break; }
}

    private static void set_mv_limits(VP9_COMMON* cm, MACROBLOCK* x, int mi_row, int mi_col)
    {
  x->mv_limits.row_min = -((mi_row * MI_SIZE) + (17 - 2 * VP9_INTERP_EXTEND));
  x->mv_limits.row_max =
      (cm->mi_rows - 1 - mi_row) * MI_SIZE + (17 - 2 * VP9_INTERP_EXTEND);
  x->mv_limits.col_min = -((mi_col * MI_SIZE) + (17 - 2 * VP9_INTERP_EXTEND));
  x->mv_limits.col_max =
      ((cm->mi_cols - 1 - mi_col) * MI_SIZE) + (17 - 2 * VP9_INTERP_EXTEND);
}

    private static int rate_estimator(tran_low_t* qcoeff, int eob, TX_SIZE tx_size)
    {
  ScanOrder* scan_order = addr(ref vp9_scan_orders[tx_size][DCT_DCT]);
  int rate_cost = 1;
  int idx;
  Debug.Assert((1 << num_pels_log2_lookup[txsize_to_bsize[tx_size]]) >= eob);
  for (idx = 0; idx < eob; ++idx) {
    uint abs_level = (uint)(abs(qcoeff[scan_order->scan[idx]]));
    rate_cost += get_msb(abs_level + 1) + 1 + ((abs_level > 0) ? 1 : 0);
  }

  return (rate_cost << VP9_PROB_COST_SHIFT);
}

    private static void mode_estimation(VP9_COMP* cpi, MACROBLOCK* x, MACROBLOCKD* xd, scale_factors* sf, GF_PICTURE* gf_picture, int frame_idx, TplDepFrame* tpl_frame, int16_t* src_diff, tran_low_t* coeff, tran_low_t* qcoeff, tran_low_t* dqcoeff, int mi_row, int mi_col, BLOCK_SIZE bsize, TX_SIZE tx_size, YV12_BUFFER_CONFIG** ref_frame, uint8_t* predictor, int64_t* recon_error, int64_t* rate_cost, int64_t* sse, int* ref_frame_idx)
    {
  VP9_COMMON* cm = &cpi->common;
  ThreadData* td = &cpi->td;

  int bw = 4 << b_width_log2_lookup[bsize];
  int bh = 4 << b_height_log2_lookup[bsize];
  int pix_num = bw * bh;
  int best_rf_idx = -1;
  int_mv best_mv;
  int64_t best_inter_cost = INT64_MAX;
  int64_t inter_cost;
  int rf_idx;
  InterpKernel* kernel = vp9_filter_kernels[EIGHTTAP];

  int64_t best_intra_cost = INT64_MAX;
  int64_t intra_cost;
  PREDICTION_MODE mode;
  int mb_y_offset = mi_row * MI_SIZE * xd->cur_buf->y_stride + mi_col * MI_SIZE;
  MODE_INFO mi_above; MODE_INFO mi_left;
  int mi_height = num_8x8_blocks_high_lookup[bsize];
  int mi_width = num_8x8_blocks_wide_lookup[bsize];
  TplDepStats* tpl_stats = &tpl_frame->tpl_stats_ptr[mi_row * tpl_frame->stride + mi_col];

  xd->mb_to_top_edge = -((mi_row * MI_SIZE) * 8);
  xd->mb_to_bottom_edge = ((cm->mi_rows - 1 - mi_row) * MI_SIZE) * 8;
  xd->mb_to_left_edge = -((mi_col * MI_SIZE) * 8);
  xd->mb_to_right_edge = ((cm->mi_cols - 1 - mi_col) * MI_SIZE) * 8;
  xd->above_mi = (mi_row > 0) ? &mi_above : null;
  xd->left_mi = (mi_col > 0) ? &mi_left : null;

  // Intra prediction search
  for (mode = DC_PRED; mode <= TM_PRED; ++mode) {
    uint8_t* src; uint8_t* dst;
    int src_stride; int dst_stride;

    src = xd->cur_buf->y_buffer + mb_y_offset;
    src_stride = xd->cur_buf->y_stride;

    dst = &predictor[0];
    dst_stride = bw;

    xd->mi[0]->sb_type = bsize;
    xd->mi[0]->ref_frame[0] = INTRA_FRAME;

    vp9_predict_intra_block(xd, b_width_log2_lookup[bsize], tx_size, mode, src,
                            src_stride, dst, dst_stride, 0, 0, 0);

    vpx_subtract_block_simd(bh, bw, src_diff, bw, src, src_stride, dst, dst_stride);
    vp9_wht_fwd_txfm(src_diff, bw, coeff, tx_size);
    intra_cost = vpx_satd_simd(coeff, pix_num);

    if (intra_cost < best_intra_cost) best_intra_cost = intra_cost;
  }

  // Motion compensated prediction
  best_mv.as_int = 0;

  set_mv_limits(cm, x, mi_row, mi_col);

  for (rf_idx = 0; rf_idx < MAX_INTER_REF_FRAMES; ++rf_idx) {
    int_mv mv; Unsafe.SkipInit(out mv);
    if (ref_frame[rf_idx] == null) continue;

    motion_compensated_prediction(cpi, td, xd->cur_buf->y_buffer + mb_y_offset,
                                  ref_frame[rf_idx]->y_buffer + mb_y_offset,
                                  xd->cur_buf->y_stride, bsize, &mv.as_mv);

    vp9_build_inter_predictor(ref_frame[rf_idx]->y_buffer + mb_y_offset,
                              ref_frame[rf_idx]->y_stride, &predictor[0], bw,
                              &mv.as_mv, sf, bw, bh, 0, kernel, MV_PRECISION_Q3,
                              mi_col * MI_SIZE, mi_row * MI_SIZE);
    vpx_subtract_block_simd(bh, bw, src_diff, bw,
                       xd->cur_buf->y_buffer + mb_y_offset,
                       xd->cur_buf->y_stride, &predictor[0], bw);
    vp9_wht_fwd_txfm(src_diff, bw, coeff, tx_size);
    inter_cost = vpx_satd_simd(coeff, pix_num);

    if (inter_cost < best_inter_cost) {
      uint16_t eob = 0;
      best_rf_idx = rf_idx;
      best_inter_cost = inter_cost;
      best_mv.as_int = mv.as_int;
      // Since best_inter_cost is initialized as INT64_MAX, recon_error and
      // rate_cost will be calculated with the best reference frame.
      get_quantize_error(x, 0, coeff, qcoeff, dqcoeff, tx_size, recon_error,
                         sse, &eob);
      *rate_cost = rate_estimator(qcoeff, eob, tx_size);
    }
  }
  best_intra_cost = VPXMAX(best_intra_cost, 1);
  best_inter_cost = VPXMIN(best_intra_cost, best_inter_cost);
  tpl_stats->inter_cost = VPXMAX(
      1, (best_inter_cost << TPL_DEP_COST_SCALE_LOG2) / (mi_height * mi_width));
  tpl_stats->intra_cost = VPXMAX(
      1, (best_intra_cost << TPL_DEP_COST_SCALE_LOG2) / (mi_height * mi_width));
  if (best_rf_idx >= 0) {
    tpl_stats->ref_frame_index = gf_picture[frame_idx].ref_frame[best_rf_idx];
  }
  tpl_stats->mv.as_int = best_mv.as_int;
  *ref_frame_idx = best_rf_idx;
}

    private static void mc_flow_dispenser(VP9_COMP* cpi, GF_PICTURE* gf_picture, int frame_idx, BLOCK_SIZE bsize)
    {
  TplDepFrame* tpl_frame = addr(ref cpi->tpl_stats[frame_idx]);
  VpxTplFrameStats* tpl_frame_stats_before_propagation = &cpi->tpl_gop_stats.frame_stats_list[frame_idx];
  YV12_BUFFER_CONFIG* this_frame = gf_picture[frame_idx].frame;
  YV12_BUFFER_CONFIG** ref_frame = stackalloc YV12_BUFFER_CONFIG*[MAX_INTER_REF_FRAMES]; memset(ref_frame, 0, 3 * sizeof(YV12_BUFFER_CONFIG*));

  VP9_COMMON* cm = &cpi->common;
  scale_factors sf;
  int rdmult; int idx;
  ThreadData* td = &cpi->td;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  int mi_row; int mi_col;

  uint8_t* predictor = stackalloc uint8_t[32*32*3];
  int16_t* src_diff = stackalloc int16_t[32*32];
  tran_low_t* coeff = stackalloc tran_low_t[32*32];
  tran_low_t* qcoeff = stackalloc tran_low_t[32*32];
  tran_low_t* dqcoeff = stackalloc tran_low_t[32*32];

  TX_SIZE tx_size = max_txsize_lookup[bsize];
  int mi_height = num_8x8_blocks_high_lookup[bsize];
  int mi_width = num_8x8_blocks_wide_lookup[bsize];

  tpl_frame_stats_before_propagation->frame_width = cm->width;
  tpl_frame_stats_before_propagation->frame_height = cm->height;
  // Setup scaling factor
  vp9_setup_scale_factors_for_frame(
      &sf, this_frame->y_crop_width, this_frame->y_crop_height,
      this_frame->y_crop_width, this_frame->y_crop_height);

  // Prepare reference frame pointers. If any reference frame slot is
  // unavailable, the pointer will be set to Null.
  for (idx = 0; idx < MAX_INTER_REF_FRAMES; ++idx) {
    int rf_idx = gf_picture[frame_idx].ref_frame[idx];
    if (rf_idx != -REFS_PER_FRAME) ref_frame[idx] = gf_picture[rf_idx].frame;
  }

  xd->mi = cm->mi_grid_visible;
  xd->mi[0] = cm->mi;
  xd->cur_buf = this_frame;

  // Get rd multiplier set up.
  rdmult = vp9_compute_rd_mult_based_on_qindex(cpi, tpl_frame->base_qindex);
  set_error_per_bit(&cpi->td.mb, rdmult);
  vp9_initialize_me_consts(cpi, &cpi->td.mb, tpl_frame->base_qindex);

  tpl_frame->is_valid = 1;

  cm->base_qindex = tpl_frame->base_qindex;
  vp9_frame_init_quantizer(cpi);

  for (mi_row = 0; mi_row < cm->mi_rows; mi_row += mi_height) {
    for (mi_col = 0; mi_col < cm->mi_cols; mi_col += mi_width) {
      int64_t recon_error = 0;
      int64_t rate_cost = 0;
      int64_t sse = 0;
      // Ref frame index in the ref frame buffer.
      int ref_frame_idx = -1;
      mode_estimation(cpi, x, xd, &sf, gf_picture, frame_idx, tpl_frame,
                      src_diff, coeff, qcoeff, dqcoeff, mi_row, mi_col, bsize,
                      tx_size, ref_frame, predictor, &recon_error, &rate_cost,
                      &sse, &ref_frame_idx);
      // Motion flow dependency dispenser.
      tpl_model_store(tpl_frame->tpl_stats_ptr, mi_row, mi_col, bsize,
                      tpl_frame->stride);

      tpl_store_before_propagation(
          tpl_frame_stats_before_propagation->block_stats_list,
          tpl_frame->tpl_stats_ptr, mi_row, mi_col, bsize, tpl_frame->stride,
          recon_error, sse, rate_cost, ref_frame_idx, tpl_frame->mi_rows,
          tpl_frame->mi_cols);

      tpl_model_update((TplDepFrame*)&(cpi->tpl_stats), tpl_frame->tpl_stats_ptr, mi_row, mi_col,
                       bsize);
    }
  }
}

    private static void trim_tpl_stats(vpx_internal_error_info* error_info, VpxTplGopStats* tpl_gop_stats, int extra_frames)
    {
  int i;
  VpxTplFrameStats* new_frame_stats;
  int new_size = tpl_gop_stats->size - extra_frames;
  if (tpl_gop_stats->size <= extra_frames)
    vpx_internal_error(
        error_info, VPX_CODEC_ERROR,
        "The number of frames in VpxTplGopStats is fewer than expected.");
  { Debug.Assert((error_info)->setjmp != 0); new_frame_stats = (VpxTplFrameStats*)(vpx_calloc(new_size, sizeof(VpxTplFrameStats))); if (new_frame_stats == null) vpx_internal_error(error_info, VPX_CODEC_MEM_ERROR, "Failed to allocate new_frame_stats"); }
  for (i = 0; i < new_size; i++) {
    VpxTplFrameStats* frame_stats = &tpl_gop_stats->frame_stats_list[i];
    int num_blocks = frame_stats->num_blocks;
    new_frame_stats[i].num_blocks = frame_stats->num_blocks;
    new_frame_stats[i].frame_width = frame_stats->frame_width;
    new_frame_stats[i].frame_height = frame_stats->frame_height;
    new_frame_stats[i].num_blocks = num_blocks;
    { Debug.Assert((error_info)->setjmp != 0); new_frame_stats[i].block_stats_list = (VpxTplBlockStats*)(vpx_calloc(num_blocks, sizeof(VpxTplBlockStats))); if (new_frame_stats[i].block_stats_list == null) vpx_internal_error(error_info, VPX_CODEC_MEM_ERROR, "Failed to allocate new_frame_stats[i].block_stats_list"); }
    memcpy(new_frame_stats[i].block_stats_list, frame_stats->block_stats_list,
           num_blocks * sizeof(VpxTplBlockStats));
  }
  free_tpl_frame_stats_list(tpl_gop_stats);
  tpl_gop_stats->size = new_size;
  tpl_gop_stats->frame_stats_list = new_frame_stats;
}

    internal static void vp9_init_tpl_buffer(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int frame;

  int mi_cols = mi_cols_aligned_to_sb(cm->mi_cols);
  int mi_rows = mi_cols_aligned_to_sb(cm->mi_rows);

  // TODO(jingning): Reduce the actual memory use for tpl model build up.
  for (frame = 0; frame < MAX_ARF_GOP_SIZE; ++frame) {
    if (cpi->tpl_stats[frame].width >= mi_cols &&
        cpi->tpl_stats[frame].height >= mi_rows &&
        ((cpi->tpl_stats[frame].tpl_stats_ptr) != null))
      continue;

    vpx_free(cpi->tpl_stats[frame].tpl_stats_ptr);
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->tpl_stats[frame].tpl_stats_ptr = (TplDepStats*)(vpx_calloc(mi_rows * mi_cols, sizeof(TplDepStats))); if (cpi->tpl_stats[frame].tpl_stats_ptr == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->tpl_stats[frame].tpl_stats_ptr"); }
    cpi->tpl_stats[frame].is_valid = 0;
    cpi->tpl_stats[frame].width = mi_cols;
    cpi->tpl_stats[frame].height = mi_rows;
    cpi->tpl_stats[frame].stride = mi_cols;
    cpi->tpl_stats[frame].mi_rows = cm->mi_rows;
    cpi->tpl_stats[frame].mi_cols = cm->mi_cols;
  }

  for (frame = 0; frame < REF_FRAMES; ++frame) {
    cpi->enc_frame_buf[frame].mem_valid = 0;
    cpi->enc_frame_buf[frame].released = 1;
  }
}

    internal static void vp9_free_tpl_buffer(VP9_COMP* cpi)
    {
  int frame;
  for (frame = 0; frame < MAX_ARF_GOP_SIZE; ++frame) {
    vpx_free(cpi->tpl_stats[frame].tpl_stats_ptr);
    cpi->tpl_stats[frame].is_valid = 0;
  }
  free_tpl_frame_stats_list(&cpi->tpl_gop_stats);
}

    internal static void vp9_estimate_tpl_qp_gop(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int gop_length = cpi->twopass.gf_group.gf_group_size;
  int bottom_index; int top_index;
  int idx;
  int gf_index = cpi->twopass.gf_group.index;
  int is_src_frame_alt_ref = cpi->rc.is_src_frame_alt_ref;
  int refresh_frame_context = cpi->common.refresh_frame_context;

  int sb_size = num_8x8_blocks_wide_lookup[BLOCK_64X64] * MI_SIZE;
  int frame_height_sb = (cm->height + sb_size - 1) / sb_size;
  int frame_width_sb = (cm->width + sb_size - 1) / sb_size;

  vpx_codec_err_t codec_status;
  GF_GROUP* gf_group = &cpi->twopass.gf_group;
  vpx_rc_encodeframe_decision_t encode_frame_decision;

  { Debug.Assert((&cm->error)->setjmp != 0); encode_frame_decision.sb_params_list = (sb_params *)vpx_malloc(frame_height_sb * frame_width_sb * sizeof(sb_params)); if (encode_frame_decision.sb_params_list == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate encode_frame_decision.sb_params_list"); }

  for (idx = gf_index; idx <= gop_length; ++idx) {
    TplDepFrame* tpl_frame = addr(ref cpi->tpl_stats[idx]);
    int target_rate = cpi->twopass.gf_group.bit_allocation[idx];
    cpi->twopass.gf_group.index = (byte)idx;
    vp9_rc_set_frame_target(cpi, target_rate);
    vp9_configure_buffer_updates(cpi, idx);
    if (((cpi->ext_ratectrl.ready) != 0) &&
        (cpi->ext_ratectrl.funcs.rc_type & VPX_RC_QP) != 0 &&
        cpi->ext_ratectrl.funcs.get_encodeframe_decision != null) {
      if (idx == gop_length) break;
      memset(encode_frame_decision.sb_params_list, 0,
             sizeof(sb_params) * frame_height_sb *
                 frame_width_sb);
      codec_status = vp9_extrc_get_encodeframe_decision(
          &cpi->ext_ratectrl, gf_group->index, &encode_frame_decision);
      if (codec_status != VPX_CODEC_OK) {
        vpx_internal_error(&cm->error, codec_status,
                           "vp9_extrc_get_encodeframe_decision() failed");
      }
      for (int i = 0; i < frame_height_sb * frame_width_sb; ++i) {
        cpi->sb_mul_scale[i] =
            (((int64_t)encode_frame_decision.sb_params_list[i].rdmult * 256) /
             (encode_frame_decision.rdmult + 1));
      }
      tpl_frame->base_qindex = encode_frame_decision.q_index;
    } else {
      tpl_frame->base_qindex = vp9_rc_pick_q_and_bounds_two_pass(
          cpi, &bottom_index, &top_index, idx);
      tpl_frame->base_qindex = VPXMAX(tpl_frame->base_qindex, 1);
    }
  }
  // Reset the actual index and frame update
  cpi->twopass.gf_group.index = (byte)gf_index;
  cpi->rc.is_src_frame_alt_ref = is_src_frame_alt_ref;
  cpi->common.refresh_frame_context = refresh_frame_context;
  vp9_configure_buffer_updates(cpi, gf_index);

  vpx_free(encode_frame_decision.sb_params_list);
}

    internal static void vp9_setup_tpl_stats(VP9_COMP* cpi)
    {
  GF_PICTURE* gf_picture_buf = stackalloc GF_PICTURE[MAX_ARF_GOP_SIZE+REFS_PER_FRAME];
  GF_PICTURE* gf_picture = &gf_picture_buf[REFS_PER_FRAME];
  GF_GROUP* gf_group = &cpi->twopass.gf_group;
  int tpl_group_frames = 0;
  int frame_idx;
  int extended_frame_count;
  cpi->tpl_bsize = BLOCK_32X32;

  memset(gf_picture_buf, 0, (53 * sizeof(GF_PICTURE)));
  extended_frame_count =
      init_gop_frames(cpi, gf_picture, gf_group, &tpl_group_frames);

  init_tpl_stats(cpi);

  init_tpl_stats_before_propagation(&cpi->common.error, &cpi->tpl_gop_stats,
                                    (TplDepFrame*)&(cpi->tpl_stats), tpl_group_frames,
                                    cpi->common.width, cpi->common.height);

  // Backward propagation from tpl_group_frames to 1.
  for (frame_idx = tpl_group_frames - 1; frame_idx > 0; --frame_idx) {
    if (gf_picture[frame_idx].update_type == USE_BUF_FRAME) continue;
    mc_flow_dispenser(cpi, gf_picture, frame_idx, cpi->tpl_bsize);
  }

  if (((cpi->ext_ratectrl.ready) != 0) &&
      cpi->ext_ratectrl.funcs.send_tpl_gop_stats != null) {
    // Intra search on key frame
    if (gf_group->update_type[0] != OVERLAY_UPDATE) {
      mc_flow_dispenser(cpi, gf_picture, 0, cpi->tpl_bsize);
    }
    // TPL stats has extra frames from next GOP. Trim those extra frames for
    // Qmode.
    trim_tpl_stats(&cpi->common.error, &cpi->tpl_gop_stats,
                   extended_frame_count);
    vpx_codec_err_t codec_status = vp9_extrc_send_tpl_stats(&cpi->ext_ratectrl, &cpi->tpl_gop_stats);
    if (codec_status != VPX_CODEC_OK) {
      vpx_internal_error(&cpi->common.error, codec_status,
                         "vp9_extrc_send_tpl_stats() failed");
    }
  }

}
}

internal unsafe struct GF_PICTURE
{
    public YV12_BUFFER_CONFIG* frame;
    public fixed int ref_frame[3];
    public FRAME_UPDATE_TYPE update_type;
}
