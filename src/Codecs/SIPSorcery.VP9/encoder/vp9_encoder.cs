//-----------------------------------------------------------------------------
// Filename: vp9_encoder.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_encoder.h
//  - vp9/encoder/vp9_encoder.c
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

internal static unsafe partial class vp9_encoder
{
    // ---- vp9_encoder.h ----
    private static readonly int* ref_frame_to_flag_kVp9RefFlagList = Tab.I32(
        0, VP9_LAST_FLAG, VP9_GOLD_FLAG, VP9_ALT_FLAG);

    // vp9 uses 10,000,000 ticks/second as time stamp
    internal const int TICKS_PER_SEC = 10000000;


    // enum ENCODE_BREAKOUT_TYPE
    internal const int ENCODE_BREAKOUT_DISABLED = 0;
    internal const int ENCODE_BREAKOUT_ENABLED = 1;
    internal const int ENCODE_BREAKOUT_LIMITED = 2;

    // enum MODE
    internal const int GOOD = 0;
    internal const int BEST = 1;
    internal const int REALTIME = 2;

    // enum FRAMETYPE_FLAGS
    internal const int FRAMEFLAGS_KEY = 1<<0;
    internal const int FRAMEFLAGS_GOLDEN = 1<<1;
    internal const int FRAMEFLAGS_ALTREF = 1<<2;

    // enum AQ_MODE
    internal const int NO_AQ = 0;
    internal const int VARIANCE_AQ = 1;
    internal const int COMPLEXITY_AQ = 2;
    internal const int CYCLIC_REFRESH_AQ = 3;
    internal const int EQUATOR360_AQ = 4;
    internal const int PERCEPTUAL_AQ = 5;
    internal const int PSNR_AQ = 6;
    internal const int LOOKAHEAD_AQ = 7;
    internal const int AQ_MODE_COUNT = 8;

    // enum RESIZE_TYPE
    internal const int RESIZE_NONE = 0;
    internal const int RESIZE_FIXED = 1;
    internal const int RESIZE_DYNAMIC = 2;

    // enum CONTENT_STATE_SB
    internal const int kInvalid = 0;
    internal const int kLowSadLowSumdiff = 1;
    internal const int kLowSadHighSumdiff = 2;
    internal const int kHighSadLowSumdiff = 3;
    internal const int kHighSadHighSumdiff = 4;
    internal const int kLowVarHighSumdiff = 5;
    internal const int kVeryHighSad = 6;

    // enum LOOPFILTER_CONTROL
    internal const int LOOPFILTER_ALL = 0;
    internal const int LOOPFILTER_REFERENCE = 1;
    internal const int NO_LOOPFILTER = 2;


    internal static int is_lossless_requested(VP9EncoderConfig* cfg)
    {
  return ((cfg->best_allowed_q == 0 && cfg->worst_allowed_q == 0) ? 1 : 0);
}



    internal const int TPL_DEP_COST_SCALE_LOG2 = 4;








    // enum STAT_TYPE
    internal const int Y = 0;
    internal const int U = 1;
    internal const int V = 2;
    internal const int ALL = 3;


    // Kf noise filtering currently disabled by default in build.
    // #define ENABLE_KF_DENOISE 1

    internal const int CPB_WINDOW_SIZE = 4;
    internal const int FRAME_WINDOW_SIZE = 128;
    internal const double SAMPLE_RATE_GRACE_P = 0.015;
    internal const int VP9_LEVELS = 14;

    // enum VP9_LEVEL
    internal const int LEVEL_UNKNOWN = 0;
    internal const int LEVEL_AUTO = 1;
    internal const int LEVEL_1 = 10;
    internal const int LEVEL_1_1 = 11;
    internal const int LEVEL_2 = 20;
    internal const int LEVEL_2_1 = 21;
    internal const int LEVEL_3 = 30;
    internal const int LEVEL_3_1 = 31;
    internal const int LEVEL_4 = 40;
    internal const int LEVEL_4_1 = 41;
    internal const int LEVEL_5 = 50;
    internal const int LEVEL_5_1 = 51;
    internal const int LEVEL_5_2 = 52;
    internal const int LEVEL_6 = 60;
    internal const int LEVEL_6_1 = 61;
    internal const int LEVEL_6_2 = 62;
    internal const int LEVEL_MAX = 255;






    // enum TARGET_LEVEL_FAIL_ID
    internal const int BITRATE_TOO_LARGE = 0;
    internal const int LUMA_PIC_SIZE_TOO_LARGE = 1;
    internal const int LUMA_PIC_BREADTH_TOO_LARGE = 2;
    internal const int LUMA_SAMPLE_RATE_TOO_LARGE = 3;
    internal const int CPB_TOO_LARGE = 4;
    internal const int COMPRESSION_RATIO_TOO_SMALL = 5;
    internal const int TOO_MANY_COLUMN_TILE = 6;
    internal const int ALTREF_DIST_TOO_SMALL = 7;
    internal const int TOO_MANY_REF_BUFFER = 8;
    internal const int TARGET_LEVEL_FAIL_IDS = 9;




    // Maximum operating frame buffer size needed for a GOP using ARF reference.
    // This is used to allocate the memory for TPL stats for a GOP.
    internal const int MAX_ARF_GOP_SIZE = (2 * MAX_LAG_BUFFERS);
    internal const int MAX_KMEANS_GROUPS = 8;




    // receive a frames worth of data. caller can assume that a copy of this
    // frame is made and not just a copy of the pointer..

    // Check for resetting the rc flags (rc_1_frame, rc_2_frame) if the
    // configuration change has a large change in avg_frame_bandwidth.
    // For SVC check for resetting based on spatial layer average bandwidth.
    // Also reset buffer level to optimal level.

    internal static int stack_pop(int* stack, int stack_size)
    {
  int idx;
  int r = stack[0];
  for (idx = 1; idx < stack_size; ++idx) stack[idx - 1] = stack[idx];

  return r;
}

    internal static int stack_top(int* stack)
    { return stack[0]; }

    internal static void stack_push(int* stack, int new_item, int stack_size)
    {
  int idx;
  for (idx = stack_size; idx > 0; --idx) stack[idx] = stack[idx - 1];
  stack[0] = new_item;
}

    internal static void stack_init(int* stack, int length)
    {
  int idx;
  for (idx = 0; idx < length; ++idx) stack[idx] = -1;
}

    internal static int frame_is_kf_gf_arf(VP9_COMP* cpi)
    {
  return ((((frame_is_intra_only(&cpi->common)) != 0) || ((cpi->refresh_alt_ref_frame) != 0) ||
         (((cpi->refresh_golden_frame) != 0) && ((cpi->rc.is_src_frame_alt_ref) == 0))) ? 1 : 0);
}

    internal static int ref_frame_to_flag(int8_t ref_frame)
    {
  /* static ref_frame_to_flag_kVp9RefFlagList hoisted to ref_frame_to_flag_kVp9RefFlagList */
  Debug.Assert(ref_frame >= LAST_FRAME && ref_frame <= ALTREF_FRAME);
  return ref_frame_to_flag_kVp9RefFlagList[ref_frame];
}

    internal static int get_ref_frame_map_idx(VP9_COMP* cpi, MV_REFERENCE_FRAME ref_frame)
    {
  if (ref_frame == LAST_FRAME) {
    return cpi->lst_fb_idx;
  } else if (ref_frame == GOLDEN_FRAME) {
    return cpi->gld_fb_idx;
  } else {
    return cpi->alt_fb_idx;
  }
}

    internal static int get_ref_frame_buf_idx(VP9_COMP* cpi, int ref_frame)
    {
  VP9_COMMON* cm = &cpi->common;
  int map_idx = get_ref_frame_map_idx(cpi, (sbyte)ref_frame);
  return (map_idx != INVALID_IDX) ? cm->ref_frame_map[map_idx] : INVALID_IDX;
}

    internal static RefCntBuffer* get_ref_cnt_buffer(VP9_COMMON* cm, int fb_idx)
    {
  return fb_idx != INVALID_IDX ? addr(ref cm->buffer_pool->frame_bufs[fb_idx]) : null;
}

    internal static void get_ref_frame_bufs(VP9_COMP* cpi, RefCntBuffer** ref_frame_bufs)
    {
  VP9_COMMON* cm = &cpi->common;
  MV_REFERENCE_FRAME ref_frame;
  for (ref_frame = LAST_FRAME; ref_frame < MAX_REF_FRAMES; ++ref_frame) {
    int ref_frame_buf_idx = get_ref_frame_buf_idx(cpi, ref_frame);
    int inter_ref_idx = mv_ref_frame_to_inter_ref_idx(ref_frame);
    ref_frame_bufs[inter_ref_idx] = get_ref_cnt_buffer(cm, ref_frame_buf_idx);
  }
}

    internal static YV12_BUFFER_CONFIG* get_ref_frame_buffer(VP9_COMP* cpi, MV_REFERENCE_FRAME ref_frame)
    {
  VP9_COMMON* cm = &cpi->common;
  int buf_idx = get_ref_frame_buf_idx(cpi, ref_frame);
  return buf_idx != INVALID_IDX ? addr(ref cm->buffer_pool->frame_bufs[buf_idx].buf)
                                : null;
}

    internal static int get_token_alloc(int mb_rows, int mb_cols)
    {
  // TODO(JBB): double check we can't exceed this token count if we have a
  // 32x32 transform crossing a boundary at a multiple of 16.
  // mb_rows, cols are in units of 16 pixels. We assume 3 planes all at full
  // resolution. We assume up to 1 token per pixel, and then allow
  // a head room of 4.

  // Use aligned mb_rows and mb_cols to better align with actual token sizes.
  int aligned_mb_rows = ALIGN_POWER_OF_TWO(mb_rows, MI_BLOCK_SIZE_LOG2 - 1);
  int aligned_mb_cols = ALIGN_POWER_OF_TWO(mb_cols, MI_BLOCK_SIZE_LOG2 - 1);
  return aligned_mb_rows * aligned_mb_cols * (16 * 16 * 3 + 4);
}

    // Get the allocated token size for a tile. It does the same calculation as in
    // the frame token allocation.
    internal static int allocated_tokens(TileInfo tile)
    {
  int tile_mb_rows = (tile.mi_row_end - tile.mi_row_start + 1) >> 1;
  int tile_mb_cols = (tile.mi_col_end - tile.mi_col_start + 1) >> 1;

  return get_token_alloc(tile_mb_rows, tile_mb_cols);
}

    internal static void get_start_tok(VP9_COMP* cpi, int tile_row, int tile_col, int mi_row, TOKENEXTRA** tok)
    {
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  TileDataEnc* this_tile = &cpi->tile_data[tile_row * tile_cols + tile_col];
  TileInfo* tile_info = &this_tile->tile_info;

  int tile_mb_cols = (tile_info->mi_col_end - tile_info->mi_col_start + 1) >> 1;
  int mb_row = (mi_row - tile_info->mi_row_start) >> 1;

  *tok =
      cpi->tile_tok[tile_row][tile_col] + get_token_alloc(mb_row, tile_mb_cols);
}

    internal static int is_one_pass_svc(VP9_COMP* cpi)
    {
  return ((((cpi->use_svc) != 0) && cpi->oxcf.pass == 0) ? 1 : 0);
}

    internal const int MIN_LOOKAHEAD_FOR_ARFS = 4;
    internal static int is_altref_enabled(VP9_COMP* cpi)
    {
  return ((!(cpi->oxcf.mode == REALTIME && cpi->oxcf.rc_mode == VPX_CBR) &&
         cpi->oxcf.lag_in_frames >= MIN_LOOKAHEAD_FOR_ARFS &&
         ((cpi->oxcf.enable_auto_arf) != 0)) ? 1 : 0);
}

    internal static void set_ref_ptrs(VP9_COMMON* cm, MACROBLOCKD* xd, MV_REFERENCE_FRAME ref0, MV_REFERENCE_FRAME ref1)
    {
  xd->block_refs[0] =
      addr(ref cm->frame_refs[ref0 >= LAST_FRAME ? ref0 - LAST_FRAME : 0]);
  xd->block_refs[1] =
      addr(ref cm->frame_refs[ref1 >= LAST_FRAME ? ref1 - LAST_FRAME : 0]);
}

    internal static int get_chessboard_index(int frame_index)
    {
  return frame_index & 0x1;
}

    internal static int* cond_cost_list(VP9_COMP* cpi, int* cost_list)
    {
  return cpi->sf.mv.subpel_search_method != SUBPEL_TREE ? cost_list : null;
}

    internal static int get_num_vert_units(TileInfo tile, int shift)
    {
  int num_vert_units = (tile.mi_row_end - tile.mi_row_start + (1 << shift) - 1) >> shift;
  return num_vert_units;
}

    internal static int get_num_cols(TileInfo tile, int shift)
    {
  int num_cols = (tile.mi_col_end - tile.mi_col_start + (1 << shift) - 1) >> shift;
  return num_cols;
}

    internal static int get_level_index(VP9_LEVEL level)
    {
  int i;
  for (i = 0; i < VP9_LEVELS; ++i) {
    if (level == vp9_level_defs[i].level) return i;
  }
  return -1;
}

    // Return the log2 value of max column tiles corresponding to the level that
    // the picture size fits into.
    internal static int log_tile_cols_from_picsize_level(uint32_t width, uint32_t height)
    {
  int i;
  uint32_t pic_size = width * height;
  uint32_t pic_breadth = VPXMAX(width, height);
  for (i = LEVEL_1; i < LEVEL_MAX; ++i) {
    if (vp9_level_defs[i].max_luma_picture_size >= pic_size &&
        vp9_level_defs[i].max_luma_picture_breadth >= pic_breadth) {
      return get_msb(vp9_level_defs[i].max_col_tiles);
    }
  }
  return INT_MAX;
}

    internal static void alloc_frame_mvs(VP9_COMMON* cm, int buffer_idx)
    {
  RefCntBuffer* new_fb_ptr = addr(ref cm->buffer_pool->frame_bufs[buffer_idx]);
  if (new_fb_ptr->mvs == null || new_fb_ptr->mi_rows < cm->mi_rows ||
      new_fb_ptr->mi_cols < cm->mi_cols) {
    vpx_free(new_fb_ptr->mvs);
    { Debug.Assert((&cm->error)->setjmp != 0); new_fb_ptr->mvs = (MV_REF *)vpx_calloc(cm->mi_rows * cm->mi_cols, sizeof(MV_REF)); if (new_fb_ptr->mvs == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate new_fb_ptr->mvs"); }
    new_fb_ptr->mi_rows = cm->mi_rows;
    new_fb_ptr->mi_cols = cm->mi_cols;
  }
}

    internal static int mv_cost(MV* mv, int* joint_cost, int** comp_cost)
    {
  Debug.Assert(mv->row >= -MV_MAX && mv->row < MV_MAX);
  Debug.Assert(mv->col >= -MV_MAX && mv->col < MV_MAX);
  return joint_cost[vp9_get_mv_joint(mv)] + comp_cost[0][mv->row] +
         comp_cost[1][mv->col];
}

    internal static int mvsad_err_cost(MACROBLOCK* x, MV* mv, MV* @ref, int sad_per_bit)
    {
  MV diff;
  diff.row = (short)(mv->row - @ref->row);
  diff.col = (short)(mv->col - @ref->col);
  return (int)(ROUND_POWER_OF_TWO(
      (uint)mv_cost(&diff, x->nmvjointsadcost, (int**)&(x->nmvsadcost)) * sad_per_bit,
      VP9_PROB_COST_SHIFT));
}

    internal static uint32_t get_start_mv_sad(MACROBLOCK* x, MV* mvp_full, MV* ref_mv_full, vpx_sad_fn_t sad_fn_ptr, int sadpb)
    {
  int src_buf_stride = x->plane[0].src.stride;
  uint8_t* src_buf = x->plane[0].src.buf;
  MACROBLOCKD* xd = &x->e_mbd;
  int pred_buf_stride = xd->plane[0].pre[0].stride;
  uint8_t* pred_buf = xd->plane[0].pre[0].buf + mvp_full->row * pred_buf_stride + mvp_full->col;
  uint32_t start_mv_sad = sad_fn_ptr(src_buf, src_buf_stride, pred_buf, pred_buf_stride);
  start_mv_sad += unchecked((uint)(mvsad_err_cost(x, mvp_full, ref_mv_full, sadpb)));

  return start_mv_sad;
}

    internal static int num_4x4_to_edge(int plane_4x4_dim, int mb_to_edge_dim, int subsampling_dim, int blk_dim)
    {
  return plane_4x4_dim + (mb_to_edge_dim >> (5 + subsampling_dim)) - blk_dim;
}

    // Compute the sum of squares on all visible 4x4s in the transform block.
    internal static int64_t sum_squares_visible(MACROBLOCKD* xd, macroblockd_plane* pd, int16_t* diff, int diff_stride, int blk_row, int blk_col, BLOCK_SIZE plane_bsize, BLOCK_SIZE tx_bsize, int* visible_width, int* visible_height)
    {
  int64_t sse;
  int plane_4x4_w = num_4x4_blocks_wide_lookup[plane_bsize];
  int plane_4x4_h = num_4x4_blocks_high_lookup[plane_bsize];
  int tx_4x4_w = num_4x4_blocks_wide_lookup[tx_bsize];
  int tx_4x4_h = num_4x4_blocks_high_lookup[tx_bsize];
  int b4x4s_to_right_edge = num_4x4_to_edge(
      plane_4x4_w, xd->mb_to_right_edge, pd->subsampling_x, blk_col);
  int b4x4s_to_bottom_edge = num_4x4_to_edge(
      plane_4x4_h, xd->mb_to_bottom_edge, pd->subsampling_y, blk_row);
  if (tx_bsize == BLOCK_4X4 ||
      (b4x4s_to_right_edge >= tx_4x4_w && b4x4s_to_bottom_edge >= tx_4x4_h)) {
    Debug.Assert(tx_4x4_w == tx_4x4_h);
    sse = (int64_t)vpx_sum_squares_2d_i16_c(diff, diff_stride, tx_4x4_w << 2);
    *visible_width = tx_4x4_w << 2;
    *visible_height = tx_4x4_h << 2;
  } else {
    int r; int c;
    int max_r = VPXMIN(b4x4s_to_bottom_edge, tx_4x4_h);
    int max_c = VPXMIN(b4x4s_to_right_edge, tx_4x4_w);
    sse = 0;
    // if we are in the unrestricted motion border.
    for (r = 0; r < max_r; ++r) {
      // Skip visiting the sub blocks that are wholly within the UMV.
      for (c = 0; c < max_c; ++c) {
        sse += (int64_t)vpx_sum_squares_2d_i16_c(
            diff + r * diff_stride * 4 + c * 4, diff_stride, 4);
      }
    }
    *visible_width = max_c << 2;
    *visible_height = max_r << 2;
  }
  return sse;
}

    // Check if trellis coefficient optimization of the transform block is enabled.
    internal static int do_trellis_opt(macroblockd_plane* pd, int16_t* src_diff, int diff_stride, int blk_row, int blk_col, BLOCK_SIZE plane_bsize, TX_SIZE tx_size, void* arg)
    {
  encode_b_args* args = (encode_b_args *)arg;
  MACROBLOCK* x = args->x;

  switch (args->enable_trellis_opt) {
    case DISABLE_TRELLIS_OPT: return 0;
    case ENABLE_TRELLIS_OPT: return 1;
    case ENABLE_TRELLIS_OPT_TX_RD_SRC_VAR: {
      ;

      return (args->trellis_opt_thresh > 0.0)
                 ? ((x->log_block_src_var <= args->trellis_opt_thresh) ? 1 : 0)
                 : 1;
    }
    case ENABLE_TRELLIS_OPT_TX_RD_RESIDUAL_MSE: {
      MACROBLOCKD* xd = &x->e_mbd;
      BLOCK_SIZE tx_bsize = txsize_to_bsize[tx_size];
      int dequant_shift = 3;
      int qstep = pd->dequant[1] >> dequant_shift;
      int* sse_calc_done = args->sse_calc_done;
      int64_t* sse = args->sse;
      int visible_width = 0; int visible_height = 0;

      // TODO: Enable the sf for high bit-depth case
      if (((xd->cur_buf->flags & YV12_FLAG_HIGHBITDEPTH) != 0) || (sse == null) ||
          (sse_calc_done == null))
        return 1;

      *sse = sum_squares_visible(xd, pd, src_diff, diff_stride, blk_row,
                                 blk_col, plane_bsize, tx_bsize, &visible_width,
                                 &visible_height);
      *sse_calc_done = 1;

      ;

      return ((*(sse) <= (int64_t)visible_width * visible_height * qstep *
                            qstep * args->trellis_opt_thresh) ? 1 : 0);
    }
    default: Debug.Assert(false, "Invalid trellis optimization method."); return 1;
  }
}

    // ---- vp9_encoder.c ----

    private const int AM_SEGMENT_ID_INACTIVE = 7;
    private const int AM_SEGMENT_ID_ACTIVE = 0;

    // Whether to use high precision mv for altref computation.
    private const int ALTREF_HIGH_PRECISION_MV = 1;

    // Q threshold for high precision mv. Choose a very high value for now so that
    // HIGH_PRECISION is always chosen.
    private const int HIGH_PRECISION_MV_QTHRESH = 200;

    private const int FRAME_SIZE_FACTOR = 128;
    private const int FRAME_RATE_FACTOR = 8;

    // Test for whether to calculate metrics for the frame.
    private static int is_psnr_calc_enabled(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  VP9EncoderConfig* oxcf = &cpi->oxcf;

  return ((((cpi->b_calculate_psnr) != 0) && (oxcf->pass != 1) && ((cm->show_frame) != 0)) ? 1 : 0);
}

    /* clang-format off */
    internal static readonly Vp9LevelSpec* vp9_level_defs = vp9_level_defs__init();

    private static Vp9LevelSpec* vp9_level_defs__init()
    {
        Vp9LevelSpec* p = Tab.Zeroed<Vp9LevelSpec>(14);
        p[0].level = unchecked((int)(LEVEL_1));
        p[0].max_luma_sample_rate = unchecked((ulong)(829440));
        p[0].max_luma_picture_size = unchecked((uint)(36864));
        p[0].max_luma_picture_breadth = unchecked((uint)(512));
        p[0].average_bitrate = unchecked((double)(200));
        p[0].max_cpb_size = unchecked((double)(400));
        p[0].compression_ratio = unchecked((double)(2));
        p[0].max_col_tiles = unchecked((byte)(1));
        p[0].min_altref_distance = unchecked((uint)(4));
        p[0].max_ref_frame_buffers = unchecked((byte)(8));
        p[1].level = unchecked((int)(LEVEL_1_1));
        p[1].max_luma_sample_rate = unchecked((ulong)(2764800));
        p[1].max_luma_picture_size = unchecked((uint)(73728));
        p[1].max_luma_picture_breadth = unchecked((uint)(768));
        p[1].average_bitrate = unchecked((double)(800));
        p[1].max_cpb_size = unchecked((double)(1000));
        p[1].compression_ratio = unchecked((double)(2));
        p[1].max_col_tiles = unchecked((byte)(1));
        p[1].min_altref_distance = unchecked((uint)(4));
        p[1].max_ref_frame_buffers = unchecked((byte)(8));
        p[2].level = unchecked((int)(LEVEL_2));
        p[2].max_luma_sample_rate = unchecked((ulong)(4608000));
        p[2].max_luma_picture_size = unchecked((uint)(122880));
        p[2].max_luma_picture_breadth = unchecked((uint)(960));
        p[2].average_bitrate = unchecked((double)(1800));
        p[2].max_cpb_size = unchecked((double)(1500));
        p[2].compression_ratio = unchecked((double)(2));
        p[2].max_col_tiles = unchecked((byte)(1));
        p[2].min_altref_distance = unchecked((uint)(4));
        p[2].max_ref_frame_buffers = unchecked((byte)(8));
        p[3].level = unchecked((int)(LEVEL_2_1));
        p[3].max_luma_sample_rate = unchecked((ulong)(9216000));
        p[3].max_luma_picture_size = unchecked((uint)(245760));
        p[3].max_luma_picture_breadth = unchecked((uint)(1344));
        p[3].average_bitrate = unchecked((double)(3600));
        p[3].max_cpb_size = unchecked((double)(2800));
        p[3].compression_ratio = unchecked((double)(2));
        p[3].max_col_tiles = unchecked((byte)(2));
        p[3].min_altref_distance = unchecked((uint)(4));
        p[3].max_ref_frame_buffers = unchecked((byte)(8));
        p[4].level = unchecked((int)(LEVEL_3));
        p[4].max_luma_sample_rate = unchecked((ulong)(20736000));
        p[4].max_luma_picture_size = unchecked((uint)(552960));
        p[4].max_luma_picture_breadth = unchecked((uint)(2048));
        p[4].average_bitrate = unchecked((double)(7200));
        p[4].max_cpb_size = unchecked((double)(6000));
        p[4].compression_ratio = unchecked((double)(2));
        p[4].max_col_tiles = unchecked((byte)(4));
        p[4].min_altref_distance = unchecked((uint)(4));
        p[4].max_ref_frame_buffers = unchecked((byte)(8));
        p[5].level = unchecked((int)(LEVEL_3_1));
        p[5].max_luma_sample_rate = unchecked((ulong)(36864000));
        p[5].max_luma_picture_size = unchecked((uint)(983040));
        p[5].max_luma_picture_breadth = unchecked((uint)(2752));
        p[5].average_bitrate = unchecked((double)(12000));
        p[5].max_cpb_size = unchecked((double)(10000));
        p[5].compression_ratio = unchecked((double)(2));
        p[5].max_col_tiles = unchecked((byte)(4));
        p[5].min_altref_distance = unchecked((uint)(4));
        p[5].max_ref_frame_buffers = unchecked((byte)(8));
        p[6].level = unchecked((int)(LEVEL_4));
        p[6].max_luma_sample_rate = unchecked((ulong)(83558400));
        p[6].max_luma_picture_size = unchecked((uint)(2228224));
        p[6].max_luma_picture_breadth = unchecked((uint)(4160));
        p[6].average_bitrate = unchecked((double)(18000));
        p[6].max_cpb_size = unchecked((double)(16000));
        p[6].compression_ratio = unchecked((double)(4));
        p[6].max_col_tiles = unchecked((byte)(4));
        p[6].min_altref_distance = unchecked((uint)(4));
        p[6].max_ref_frame_buffers = unchecked((byte)(8));
        p[7].level = unchecked((int)(LEVEL_4_1));
        p[7].max_luma_sample_rate = unchecked((ulong)(160432128));
        p[7].max_luma_picture_size = unchecked((uint)(2228224));
        p[7].max_luma_picture_breadth = unchecked((uint)(4160));
        p[7].average_bitrate = unchecked((double)(30000));
        p[7].max_cpb_size = unchecked((double)(18000));
        p[7].compression_ratio = unchecked((double)(4));
        p[7].max_col_tiles = unchecked((byte)(4));
        p[7].min_altref_distance = unchecked((uint)(5));
        p[7].max_ref_frame_buffers = unchecked((byte)(6));
        p[8].level = unchecked((int)(LEVEL_5));
        p[8].max_luma_sample_rate = unchecked((ulong)(311951360));
        p[8].max_luma_picture_size = unchecked((uint)(8912896));
        p[8].max_luma_picture_breadth = unchecked((uint)(8384));
        p[8].average_bitrate = unchecked((double)(60000));
        p[8].max_cpb_size = unchecked((double)(36000));
        p[8].compression_ratio = unchecked((double)(6));
        p[8].max_col_tiles = unchecked((byte)(8));
        p[8].min_altref_distance = unchecked((uint)(6));
        p[8].max_ref_frame_buffers = unchecked((byte)(4));
        p[9].level = unchecked((int)(LEVEL_5_1));
        p[9].max_luma_sample_rate = unchecked((ulong)(588251136));
        p[9].max_luma_picture_size = unchecked((uint)(8912896));
        p[9].max_luma_picture_breadth = unchecked((uint)(8384));
        p[9].average_bitrate = unchecked((double)(120000));
        p[9].max_cpb_size = unchecked((double)(46000));
        p[9].compression_ratio = unchecked((double)(8));
        p[9].max_col_tiles = unchecked((byte)(8));
        p[9].min_altref_distance = unchecked((uint)(10));
        p[9].max_ref_frame_buffers = unchecked((byte)(4));
        p[10].level = unchecked((int)(LEVEL_5_2));
        p[10].max_luma_sample_rate = unchecked((ulong)(1176502272));
        p[10].max_luma_picture_size = unchecked((uint)(8912896));
        p[10].max_luma_picture_breadth = unchecked((uint)(8384));
        p[10].average_bitrate = unchecked((double)(180000));
        p[10].max_cpb_size = unchecked((double)(90000));
        p[10].compression_ratio = unchecked((double)(8));
        p[10].max_col_tiles = unchecked((byte)(8));
        p[10].min_altref_distance = unchecked((uint)(10));
        p[10].max_ref_frame_buffers = unchecked((byte)(4));
        p[11].level = unchecked((int)(LEVEL_6));
        p[11].max_luma_sample_rate = unchecked((ulong)(1176502272));
        p[11].max_luma_picture_size = unchecked((uint)(35651584));
        p[11].max_luma_picture_breadth = unchecked((uint)(16832));
        p[11].average_bitrate = unchecked((double)(180000));
        p[11].max_cpb_size = unchecked((double)(90000));
        p[11].compression_ratio = unchecked((double)(8));
        p[11].max_col_tiles = unchecked((byte)(16));
        p[11].min_altref_distance = unchecked((uint)(10));
        p[11].max_ref_frame_buffers = unchecked((byte)(4));
        p[12].level = unchecked((int)(LEVEL_6_1));
        p[12].max_luma_sample_rate = unchecked((ulong)(2353004544u));
        p[12].max_luma_picture_size = unchecked((uint)(35651584));
        p[12].max_luma_picture_breadth = unchecked((uint)(16832));
        p[12].average_bitrate = unchecked((double)(240000));
        p[12].max_cpb_size = unchecked((double)(180000));
        p[12].compression_ratio = unchecked((double)(8));
        p[12].max_col_tiles = unchecked((byte)(16));
        p[12].min_altref_distance = unchecked((uint)(10));
        p[12].max_ref_frame_buffers = unchecked((byte)(4));
        p[13].level = unchecked((int)(LEVEL_6_2));
        p[13].max_luma_sample_rate = unchecked((ulong)(4706009088u));
        p[13].max_luma_picture_size = unchecked((uint)(35651584));
        p[13].max_luma_picture_breadth = unchecked((uint)(16832));
        p[13].average_bitrate = unchecked((double)(480000));
        p[13].max_cpb_size = unchecked((double)(360000));
        p[13].compression_ratio = unchecked((double)(8));
        p[13].max_col_tiles = unchecked((byte)(16));
        p[13].min_altref_distance = unchecked((uint)(10));
        p[13].max_ref_frame_buffers = unchecked((byte)(4));
        return p;
    }
    /* clang-format on */

    private static readonly byte** level_fail_messages = Tab.Ptrs<byte>(
        (nint)cstr("The average bit-rate is too high."), (nint)cstr("The picture size is too large."), (nint)cstr("The picture width/height is too large."), (nint)cstr("The luma sample rate is too large."),
        (nint)cstr("The CPB size is too large."), (nint)cstr("The compression ratio is too small"), (nint)cstr("Too many column tiles are used."), (nint)cstr("The alt-ref distance is too small."),
        (nint)cstr("Too many reference buffers are used."));

    private static void Scale2Ratio(VPX_SCALING_MODE mode, int* hr, int* hs)
    {
  switch (mode) {
    case VP8E_NORMAL:
      *hr = 1;
      *hs = 1;
      break;
    case VP8E_FOURFIVE:
      *hr = 4;
      *hs = 5;
      break;
    case VP8E_THREEFIVE:
      *hr = 3;
      *hs = 5;
      break;
    default:
      Debug.Assert(mode == VP8E_ONETWO);
      *hr = 1;
      *hs = 2;
      break;
  }
}

    // Mark all inactive blocks as active. Other segmentation features may be set
    // so memset cannot be used, instead only inactive blocks should be reset.
    private static void suppress_active_map(VP9_COMP* cpi)
    {
  byte* seg_map = cpi->segmentation_map;

  if (((cpi->active_map.enabled) != 0) || ((cpi->active_map.update) != 0)) {
    int rows = cpi->common.mi_rows;
    int cols = cpi->common.mi_cols;
    int i;

    for (i = 0; i < rows * cols; ++i)
      if (seg_map[i] == AM_SEGMENT_ID_INACTIVE)
        seg_map[i] = AM_SEGMENT_ID_ACTIVE;
  }
}

    private static void apply_active_map(VP9_COMP* cpi)
    {
  segmentation* seg = &cpi->common.seg;
  byte* seg_map = cpi->segmentation_map;
  byte* active_map = cpi->active_map.map;
  int i;

  Debug.Assert(AM_SEGMENT_ID_ACTIVE == CR_SEGMENT_ID_BASE);

  if ((frame_is_intra_only(&cpi->common)) != 0) {
    cpi->active_map.enabled = 0;
    cpi->active_map.update = 1;
  }

  if ((cpi->active_map.update) != 0) {
    if ((cpi->active_map.enabled) != 0) {
      for (i = 0; i < cpi->common.mi_rows * cpi->common.mi_cols; ++i)
        if (seg_map[i] == AM_SEGMENT_ID_ACTIVE) seg_map[i] = active_map[i];
      vp9_enable_segmentation(seg);
      vp9_enable_segfeature(seg, AM_SEGMENT_ID_INACTIVE, SEG_LVL_SKIP);
      vp9_enable_segfeature(seg, AM_SEGMENT_ID_INACTIVE, SEG_LVL_ALT_LF);
      // Setting the data to -MAX_LOOP_FILTER will result in the computed loop
      // filter level being zero regardless of the value of seg->abs_delta.
      vp9_set_segdata(seg, AM_SEGMENT_ID_INACTIVE, SEG_LVL_ALT_LF,
                      -MAX_LOOP_FILTER);
    } else {
      vp9_disable_segfeature(seg, AM_SEGMENT_ID_INACTIVE, SEG_LVL_SKIP);
      vp9_disable_segfeature(seg, AM_SEGMENT_ID_INACTIVE, SEG_LVL_ALT_LF);
      if ((seg->enabled) != 0) {
        seg->update_data = 1;
        seg->update_map = 1;
      }
    }
    cpi->active_map.update = 0;
  }
}

    private static void apply_roi_map(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  segmentation* seg = &cm->seg;
  vpx_roi_map_t* roi = &cpi->roi;
  int* delta_q = roi->delta_q;
  int* delta_lf = roi->delta_lf;
  int* skip = roi->skip;
  int* ref_frame = stackalloc int[8];
  int* internal_delta_q = stackalloc int[MAX_SEGMENTS];
  int i;

  // TODO(jianj): Investigate why ROI not working in speed < 5 or in non
  // realtime mode.
  if (cpi->oxcf.mode != REALTIME || cpi->oxcf.speed < 5) return;
  if ((roi->enabled) == 0) return;

  memcpy(&ref_frame, roi->ref_frame, (8 * sizeof(int)));

  vp9_enable_segmentation(seg);
  vp9_clearall_segfeatures(seg);
  // Select delta coding method;
  seg->abs_delta = SEGMENT_DELTADATA;

  memcpy(cpi->segmentation_map, roi->roi_map, (cm->mi_rows * cm->mi_cols));

  for (i = 0; i < MAX_SEGMENTS; ++i) {
    // Translate the external delta q values to internal values.
    internal_delta_q[i] = vp9_quantizer_to_qindex(abs(delta_q[i]));
    if (delta_q[i] < 0) internal_delta_q[i] = -internal_delta_q[i];
    vp9_disable_segfeature(seg, i, SEG_LVL_ALT_Q);
    vp9_disable_segfeature(seg, i, SEG_LVL_ALT_LF);
    if (internal_delta_q[i] != 0) {
      vp9_enable_segfeature(seg, i, SEG_LVL_ALT_Q);
      vp9_set_segdata(seg, i, SEG_LVL_ALT_Q, internal_delta_q[i]);
    }
    if (delta_lf[i] != 0) {
      vp9_enable_segfeature(seg, i, SEG_LVL_ALT_LF);
      vp9_set_segdata(seg, i, SEG_LVL_ALT_LF, delta_lf[i]);
    }
    if (skip[i] != 0) {
      vp9_enable_segfeature(seg, i, SEG_LVL_SKIP);
      vp9_set_segdata(seg, i, SEG_LVL_SKIP, 0);
    }
    if (ref_frame[i] >= 0) {
      int valid_ref = 1;
      // ALTREF is not used as reference for nonrd_pickmode with 0 lag.
      if (ref_frame[i] == ALTREF_FRAME && ((cpi->sf.use_nonrd_pick_mode) != 0))
        valid_ref = 0;
      // If GOLDEN is selected, make sure it's set as reference.
      if (ref_frame[i] == GOLDEN_FRAME &&
          ((cpi->ref_frame_flags & ref_frame_to_flag((sbyte)ref_frame[i])) == 0)) {
        valid_ref = 0;
      }
      // GOLDEN was updated in previous encoded frame, so GOLDEN and LAST are
      // same reference.
      if (ref_frame[i] == GOLDEN_FRAME && cpi->rc.frames_since_golden == 0)
        ref_frame[i] = LAST_FRAME;
      if (valid_ref != 0) {
        vp9_enable_segfeature(seg, i, SEG_LVL_REF_FRAME);
        vp9_set_segdata(seg, i, SEG_LVL_REF_FRAME, ref_frame[i]);
      }
    }
  }
  roi->enabled = 1;
}

    private static void init_level_info(Vp9LevelInfo* level_info)
    {
  Vp9LevelStats* level_stats = &level_info->level_stats;
  Vp9LevelSpec* level_spec = &level_info->level_spec;

  memset(level_stats, 0, sizeof(Vp9LevelStats));
  memset(level_spec, 0, sizeof(Vp9LevelSpec));
  level_spec->level = LEVEL_UNKNOWN;
  level_spec->min_altref_distance = INT_MAX;
}

    private static int check_seg_range(int* seg_data, int range)
    {
  int i;
  for (i = 0; i < 8; ++i) {
    // Note abs() alone can't be used as the behavior of abs(INT_MIN) is
    // undefined.
    if (seg_data[i] > range || seg_data[i] < -range) {
      return 0;
    }
  }
  return 1;
}

    internal static VP9_LEVEL vp9_get_level(Vp9LevelSpec* level_spec)
    {
  int i;
  Vp9LevelSpec* this_level;

  ;

  for (i = 0; i < VP9_LEVELS; ++i) {
    this_level = &vp9_level_defs[i];
    if ((double)level_spec->max_luma_sample_rate >
            (double)this_level->max_luma_sample_rate *
                (1 + SAMPLE_RATE_GRACE_P) ||
        level_spec->max_luma_picture_size > this_level->max_luma_picture_size ||
        level_spec->max_luma_picture_breadth >
            this_level->max_luma_picture_breadth ||
        level_spec->average_bitrate > this_level->average_bitrate ||
        level_spec->max_cpb_size > this_level->max_cpb_size ||
        level_spec->compression_ratio < this_level->compression_ratio ||
        level_spec->max_col_tiles > this_level->max_col_tiles ||
        level_spec->min_altref_distance < this_level->min_altref_distance ||
        level_spec->max_ref_frame_buffers > this_level->max_ref_frame_buffers)
      continue;
    break;
  }
  return (i == VP9_LEVELS) ? LEVEL_UNKNOWN : vp9_level_defs[i].level;
}

    internal static vpx_codec_err_t vp9_set_roi_map(VP9_COMP* cpi, byte* map, uint rows, uint cols, int* delta_q, int* delta_lf, int* skip, int* ref_frame)
    {
  VP9_COMMON* cm = &cpi->common;
  vpx_roi_map_t* roi = &cpi->roi;
  int range = 63;
  int ref_frame_range = 3;  // Alt-ref
  int skip_range = 1;
  int frame_rows = cpi->common.mi_rows;
  int frame_cols = cpi->common.mi_cols;

  // Check number of rows and columns match
  if (frame_rows != (int)rows || frame_cols != (int)cols) {
    return VPX_CODEC_INVALID_PARAM;
  }

  if (((check_seg_range(delta_q, range)) == 0) || ((check_seg_range(delta_lf, range)) == 0) ||
      ((check_seg_range(ref_frame, ref_frame_range)) == 0) ||
      ((check_seg_range(skip, skip_range)) == 0))
    return VPX_CODEC_INVALID_PARAM;

  // Also disable segmentation if no deltas are specified.
  if ((map == null) ||
      (((delta_q[0] | delta_q[1] | delta_q[2] | delta_q[3] | delta_q[4] |
         delta_q[5] | delta_q[6] | delta_q[7] | delta_lf[0] | delta_lf[1] |
         delta_lf[2] | delta_lf[3] | delta_lf[4] | delta_lf[5] | delta_lf[6] |
         delta_lf[7] | skip[0] | skip[1] | skip[2] | skip[3] | skip[4] |
         skip[5] | skip[6] | skip[7]) == 0) &&
       (ref_frame[0] == -1 && ref_frame[1] == -1 && ref_frame[2] == -1 &&
        ref_frame[3] == -1 && ref_frame[4] == -1 && ref_frame[5] == -1 &&
        ref_frame[6] == -1 && ref_frame[7] == -1))) {
    vp9_disable_segmentation(&cm->seg);
    cpi->roi.enabled = 0;
    return VPX_CODEC_OK;
  }

  if ((roi->roi_map) != null) {
    vpx_free(roi->roi_map);
    roi->roi_map = null;
  }
  roi->roi_map = (byte*)(vpx_malloc(rows * cols));
  if ((roi->roi_map) == null) return VPX_CODEC_MEM_ERROR;

  // Copy to ROI structure in the compressor.
  memcpy(roi->roi_map, map, rows * cols);
  memcpy(roi->delta_q, delta_q, MAX_SEGMENTS * sizeof(int));
  memcpy(roi->delta_lf, delta_lf, MAX_SEGMENTS * sizeof(int));
  memcpy(roi->skip, skip, MAX_SEGMENTS * sizeof(int));
  memcpy(roi->ref_frame, ref_frame, MAX_SEGMENTS * sizeof(int));
  roi->enabled = 1;
  roi->rows = rows;
  roi->cols = cols;

  return VPX_CODEC_OK;
}

    internal static int vp9_set_active_map(VP9_COMP* cpi, byte* new_map_16x16, int rows, int cols)
    {
  if (rows == cpi->common.mb_rows && cols == cpi->common.mb_cols) {
    byte* active_map_8x8 = cpi->active_map.map;
    int mi_rows = cpi->common.mi_rows;
    int mi_cols = cpi->common.mi_cols;
    cpi->active_map.update = 1;
    if (new_map_16x16 != null) {
      int r; int c;
      for (r = 0; r < mi_rows; ++r) {
        for (c = 0; c < mi_cols; ++c) {
          active_map_8x8[r * mi_cols + c] =
              (byte)((new_map_16x16[(r >> 1) * cols + (c >> 1)] != 0)
                  ? AM_SEGMENT_ID_ACTIVE
                  : AM_SEGMENT_ID_INACTIVE);
        }
      }
      cpi->active_map.enabled = 1;
    } else {
      cpi->active_map.enabled = 0;
    }
    return 0;
  } else {
    return -1;
  }
}

    internal static int vp9_get_active_map(VP9_COMP* cpi, byte* new_map_16x16, int rows, int cols)
    {
  if (rows == cpi->common.mb_rows && cols == cpi->common.mb_cols &&
      (new_map_16x16 != null)) {
    byte* seg_map_8x8 = cpi->segmentation_map;
    int mi_rows = cpi->common.mi_rows;
    int mi_cols = cpi->common.mi_cols;
    memset(new_map_16x16, (((cpi->active_map.enabled) == 0) ? 1 : 0), (nuint)(rows * cols));
    if ((cpi->active_map.enabled) != 0) {
      int r; int c;
      for (r = 0; r < mi_rows; ++r) {
        for (c = 0; c < mi_cols; ++c) {
          // Cyclic refresh segments are considered active despite not having
          // AM_SEGMENT_ID_ACTIVE
          new_map_16x16[(r >> 1) * cols + (c >> 1)] |= unchecked((byte)((seg_map_8x8[r * mi_cols + c] != AM_SEGMENT_ID_INACTIVE) ? 1 : 0));
        }
      }
    }
    return 0;
  } else {
    return -1;
  }
}

    internal static void vp9_set_high_precision_mv(VP9_COMP* cpi, int allow_high_precision_mv)
    {
  MACROBLOCK* mb = &cpi->td.mb;
  cpi->common.allow_high_precision_mv = allow_high_precision_mv;
  if ((cpi->common.allow_high_precision_mv) != 0) {
    mb->mvcost = (int**)&(mb->nmvcost_hp);
    mb->mvsadcost = (int**)&(mb->nmvsadcost_hp);
  } else {
    mb->mvcost = (int**)&(mb->nmvcost);
    mb->mvsadcost = (int**)&(mb->nmvsadcost);
  }
}

    private static void setup_frame(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  // Set up entropy context depending on frame type. The decoder mandates
  // the use of the default context, index 0, for keyframes and inter
  // frames where the error_resilient_mode or intra_only flag is set. For
  // other inter-frames the encoder currently uses only two contexts;
  // context 1 for ALTREF frames and context 0 for the others.
  if (((frame_is_intra_only(cm)) != 0) || ((cm->error_resilient_mode) != 0)) {
    vp9_setup_past_independence(cm);
  } else {
    if ((cpi->use_svc) == 0) cm->frame_context_idx = (uint)(cpi->refresh_alt_ref_frame);
  }

  // TODO(jingning): Overwrite the frame_context_idx index in multi-layer ARF
  // case. Need some further investigation on if we could apply this to single
  // layer ARF case as well.
  if (((cpi->multi_layer_arf) != 0) && ((cpi->use_svc) == 0)) {
    GF_GROUP* gf_group = &cpi->twopass.gf_group;
    int gf_group_index = gf_group->index;
    int boost_frame = ((((cpi->rc.is_src_frame_alt_ref) == 0) &&
        (((cpi->refresh_golden_frame) != 0) || ((cpi->refresh_alt_ref_frame) != 0))) ? 1 : 0);

    // frame_context_idx           Frame Type
    //        0              Intra only frame, base layer ARF
    //        1              ARFs with layer depth = 2,3
    //        2              ARFs with layer depth > 3
    //        3              Non-boosted frames
    if ((frame_is_intra_only(cm)) != 0) {
      cm->frame_context_idx = 0;
    } else if (boost_frame != 0) {
      if (gf_group->rf_level[gf_group_index] == GF_ARF_STD)
        cm->frame_context_idx = 0;
      else if (gf_group->layer_depth[gf_group_index] <= 3)
        cm->frame_context_idx = 1;
      else
        cm->frame_context_idx = 2;
    } else {
      cm->frame_context_idx = 3;
    }
  }

  if (cm->frame_type == KEY_FRAME) {
    cpi->refresh_golden_frame = 1;
    cpi->refresh_alt_ref_frame = 1;
    vp9_zero(ref cpi->interp_filter_selected);
  } else {
    *cm->fc = cm->frame_contexts[cm->frame_context_idx];
    vp9_zero(ref cpi->interp_filter_selected[0]);
  }
}

    private static void vp9_enc_setup_mi(VP9_COMMON* cm)
    {
  int i;
  cm->mi = cm->mip + cm->mi_stride + 1;
  memset(cm->mip, 0, cm->mi_stride * (cm->mi_rows + 1) * sizeof(MODE_INFO));
  cm->prev_mi = cm->prev_mip + cm->mi_stride + 1;
  // Clear top border row
  memset(cm->prev_mip, 0, sizeof(MODE_INFO) * cm->mi_stride);
  // Clear left border column
  for (i = 1; i < cm->mi_rows + 1; ++i)
    memset(&cm->prev_mip[i * cm->mi_stride], 0, sizeof(MODE_INFO));

  cm->mi_grid_visible = cm->mi_grid_base + cm->mi_stride + 1;
  cm->prev_mi_grid_visible = cm->prev_mi_grid_base + cm->mi_stride + 1;

  memset(cm->mi_grid_base, 0,
         cm->mi_stride * (cm->mi_rows + 1) * sizeof(MODE_INFO*));
}

    private static int vp9_enc_alloc_mi(VP9_COMMON* cm, int mi_size)
    {
  cm->mip = (MODE_INFO*)(vpx_calloc(mi_size, sizeof(MODE_INFO)));
  if ((cm->mip) == null) return 1;
  cm->prev_mip = (MODE_INFO*)(vpx_calloc(mi_size, sizeof(MODE_INFO)));
  if ((cm->prev_mip) == null) return 1;
  cm->mi_alloc_size = mi_size;

  cm->mi_grid_base =
      (MODE_INFO **)vpx_calloc(mi_size, sizeof(MODE_INFO*));
  if ((cm->mi_grid_base) == null) return 1;
  cm->prev_mi_grid_base =
      (MODE_INFO **)vpx_calloc(mi_size, sizeof(MODE_INFO*));
  if ((cm->prev_mi_grid_base) == null) return 1;

  return 0;
}

    private static void vp9_enc_free_mi(VP9_COMMON* cm)
    {
  vpx_free(cm->mip);
  cm->mip = null;
  vpx_free(cm->prev_mip);
  cm->prev_mip = null;
  vpx_free(cm->mi_grid_base);
  cm->mi_grid_base = null;
  vpx_free(cm->prev_mi_grid_base);
  cm->prev_mi_grid_base = null;
  cm->mi_alloc_size = 0;
}

    private static void vp9_swap_mi_and_prev_mi(VP9_COMMON* cm)
    {
  // Current mip will be the prev_mip for the next frame.
  MODE_INFO** temp_base = cm->prev_mi_grid_base;
  MODE_INFO* temp = cm->prev_mip;

  // Skip update prev_mi frame in show_existing_frame mode.
  if ((cm->show_existing_frame) != 0) return;

  cm->prev_mip = cm->mip;
  cm->mip = temp;

  // Update the upper left visible macroblock ptrs.
  cm->mi = cm->mip + cm->mi_stride + 1;
  cm->prev_mi = cm->prev_mip + cm->mi_stride + 1;

  cm->prev_mi_grid_base = cm->mi_grid_base;
  cm->mi_grid_base = temp_base;
  cm->mi_grid_visible = cm->mi_grid_base + cm->mi_stride + 1;
  cm->prev_mi_grid_visible = cm->prev_mi_grid_base + cm->mi_stride + 1;
}

    private static void initialize_enc()
    {
  vp9_rtcd();
  vpx_dsp_rtcd();
  vpx_scale_rtcd();
  vp9_init_intra_predictors();
  vp9_init_me_luts();
  vp9_rc_init_minq_luts();
  vp9_entropy_mv_init();
}

    internal static void vp9_initialize_enc()
    { once(&initialize_enc); }

    private static void dealloc_compressor_data(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int i;

  vpx_free(cpi->mbmi_ext_base);
  cpi->mbmi_ext_base = null;

  vpx_free(cpi->tile_data);
  cpi->tile_data = null;

  vpx_free(cpi->segmentation_map);
  cpi->segmentation_map = null;
  vpx_free(cpi->coding_context.last_frame_seg_map_copy);
  cpi->coding_context.last_frame_seg_map_copy = null;

  vpx_free(cpi->nmvcosts[0]);
  vpx_free(cpi->nmvcosts[1]);
  cpi->nmvcosts[0] = null;
  cpi->nmvcosts[1] = null;

  vpx_free(cpi->nmvcosts_hp[0]);
  vpx_free(cpi->nmvcosts_hp[1]);
  cpi->nmvcosts_hp[0] = null;
  cpi->nmvcosts_hp[1] = null;

  vpx_free(cpi->nmvsadcosts[0]);
  vpx_free(cpi->nmvsadcosts[1]);
  cpi->nmvsadcosts[0] = null;
  cpi->nmvsadcosts[1] = null;

  vpx_free(cpi->nmvsadcosts_hp[0]);
  vpx_free(cpi->nmvsadcosts_hp[1]);
  cpi->nmvsadcosts_hp[0] = null;
  cpi->nmvsadcosts_hp[1] = null;

  vpx_free(cpi->skin_map);
  cpi->skin_map = null;

  vpx_free(cpi->prev_partition);
  cpi->prev_partition = null;

  vpx_free(cpi->svc.prev_partition_svc);
  cpi->svc.prev_partition_svc = null;

  vpx_free(cpi->prev_segment_id);
  cpi->prev_segment_id = null;

  vpx_free(cpi->prev_variance_low);
  cpi->prev_variance_low = null;

  vpx_free(cpi->copied_frame_cnt);
  cpi->copied_frame_cnt = null;

  vpx_free(cpi->content_state_sb_fd);
  cpi->content_state_sb_fd = null;

  vpx_free(cpi->count_arf_frame_usage);
  cpi->count_arf_frame_usage = null;
  vpx_free(cpi->count_lastgolden_frame_usage);
  cpi->count_lastgolden_frame_usage = null;

  vp9_cyclic_refresh_free(cpi->cyclic_refresh);
  cpi->cyclic_refresh = null;

  vpx_free(cpi->active_map.map);
  cpi->active_map.map = null;

  vpx_free(cpi->roi.roi_map);
  cpi->roi.roi_map = null;

  vpx_free(cpi->consec_zero_mv);
  cpi->consec_zero_mv = null;

  vpx_free(cpi->mb_wiener_variance);
  cpi->mb_wiener_variance = null;

  vpx_free(cpi->sb_mul_scale);
  cpi->sb_mul_scale = null;

  vpx_free(cpi->mi_ssim_rdmult_scaling_factors);
  cpi->mi_ssim_rdmult_scaling_factors = null;

  vp9_free_ref_frame_buffers(cm->buffer_pool);
  vp9_free_context_buffers(cm);

  vpx_free_frame_buffer(&cpi->last_frame_uf);
  vpx_free_frame_buffer(&cpi->scaled_source);
  vpx_free_frame_buffer(&cpi->scaled_last_source);
  vpx_free_frame_buffer(&cpi->tf_buffer);

  vp9_lookahead_destroy(cpi->lookahead);

  vpx_free(cpi->tile_tok[0][0]);
  cpi->tile_tok[0][0] = null;

  vpx_free(cpi->tplist[0][0]);
  cpi->tplist[0][0] = null;

  vp9_free_pc_tree(&cpi->td);

  for (i = 0; i < cpi->svc.number_spatial_layers; ++i) {
    LAYER_CONTEXT* lc = addr(ref cpi->svc.layer_context[i]);
    vpx_free(lc->rc_twopass_stats_in.buf);
    lc->rc_twopass_stats_in.buf = null;
    lc->rc_twopass_stats_in.sz = 0;
  }

  if (cpi->source_diff_var != null) {
    vpx_free(cpi->source_diff_var);
    cpi->source_diff_var = null;
  }

  for (i = 0; i < MAX_LAG_BUFFERS; ++i) {
    vpx_free_frame_buffer(addr(ref cpi->svc.scaled_frames[i]));
  }
  memset(addr(ref cpi->svc.scaled_frames[0]), 0,
         MAX_LAG_BUFFERS * sizeof(YV12_BUFFER_CONFIG));

  vpx_free_frame_buffer(&cpi->svc.scaled_temp);
  memset(&cpi->svc.scaled_temp, 0, sizeof(YV12_BUFFER_CONFIG));

  vpx_free_frame_buffer(&cpi->svc.empty_frame.img);
  memset(&cpi->svc.empty_frame, 0, sizeof(lookahead_entry));

  vp9_free_svc_cyclic_refresh(cpi);
}

    private static void save_coding_context(VP9_COMP* cpi)
    {
  CODING_CONTEXT* cc = &cpi->coding_context;
  VP9_COMMON* cm = &cpi->common;

  // Stores a snapshot of key state variables which can subsequently be
  // restored with a call to vp9_restore_coding_context. These functions are
  // intended for use in a re-code loop in vp9_compress_frame where the
  // quantizer value is adjusted between loop iterations.
  do {                                   
    Debug.Assert((4 * sizeof(int)) == (4 * sizeof(int))); 
    memcpy(cc->nmvjointcost,  cpi->td.mb.nmvjointcost, (4 * sizeof(int)));      
  } while (0 != 0);

  memcpy((void*)addr(ref cc->nmvcosts[0]), cpi->nmvcosts[0],
         MV_VALS * sizeof(int));
  memcpy((void*)addr(ref cc->nmvcosts[1]), cpi->nmvcosts[1],
         MV_VALS * sizeof(int));
  memcpy((void*)addr(ref cc->nmvcosts_hp[0]), cpi->nmvcosts_hp[0],
         MV_VALS * sizeof(int));
  memcpy((void*)addr(ref cc->nmvcosts_hp[1]), cpi->nmvcosts_hp[1],
         MV_VALS * sizeof(int));

  do {                                   
    Debug.Assert((3 * sizeof(vpx_prob)) == (3 * sizeof(vpx_prob))); 
    memcpy(cc->segment_pred_probs,  cm->seg.pred_probs, (3 * sizeof(vpx_prob)));      
  } while (0 != 0);

  memcpy(cpi->coding_context.last_frame_seg_map_copy, cm->last_frame_seg_map,
         (cm->mi_rows * cm->mi_cols));

  do {                                   
    Debug.Assert((4 * sizeof(sbyte)) == (4 * sizeof(sbyte))); 
    memcpy(cc->last_ref_lf_deltas,  cm->lf.last_ref_deltas, (4 * sizeof(sbyte)));      
  } while (0 != 0);
  do {                                   
    Debug.Assert((2 * sizeof(sbyte)) == (2 * sizeof(sbyte))); 
    memcpy(cc->last_mode_lf_deltas,  cm->lf.last_mode_deltas, (2 * sizeof(sbyte)));      
  } while (0 != 0);

  cc->fc = *cm->fc;
}

    private static void restore_coding_context(VP9_COMP* cpi)
    {
  CODING_CONTEXT* cc = &cpi->coding_context;
  VP9_COMMON* cm = &cpi->common;

  // Restore key state variables to the snapshot state stored in the
  // previous call to vp9_save_coding_context.
  do {                                   
    Debug.Assert((4 * sizeof(int)) == (4 * sizeof(int))); 
    memcpy(cpi->td.mb.nmvjointcost,  cc->nmvjointcost, (4 * sizeof(int)));      
  } while (0 != 0);

  memcpy(cpi->nmvcosts[0], (void*)addr(ref cc->nmvcosts[0]), MV_VALS * sizeof(int));
  memcpy(cpi->nmvcosts[1], (void*)addr(ref cc->nmvcosts[1]), MV_VALS * sizeof(int));
  memcpy(cpi->nmvcosts_hp[0], (void*)addr(ref cc->nmvcosts_hp[0]),
         MV_VALS * sizeof(int));
  memcpy(cpi->nmvcosts_hp[1], (void*)addr(ref cc->nmvcosts_hp[1]),
         MV_VALS * sizeof(int));

  do {                                   
    Debug.Assert((3 * sizeof(vpx_prob)) == (3 * sizeof(vpx_prob))); 
    memcpy(cm->seg.pred_probs,  cc->segment_pred_probs, (3 * sizeof(vpx_prob)));      
  } while (0 != 0);

  memcpy(cm->last_frame_seg_map, cpi->coding_context.last_frame_seg_map_copy,
         (cm->mi_rows * cm->mi_cols));

  do {                                   
    Debug.Assert((4 * sizeof(sbyte)) == (4 * sizeof(sbyte))); 
    memcpy(cm->lf.last_ref_deltas,  cc->last_ref_lf_deltas, (4 * sizeof(sbyte)));      
  } while (0 != 0);
  do {                                   
    Debug.Assert((2 * sizeof(sbyte)) == (2 * sizeof(sbyte))); 
    memcpy(cm->lf.last_mode_deltas,  cc->last_mode_lf_deltas, (2 * sizeof(sbyte)));      
  } while (0 != 0);

  *cm->fc = cc->fc;
}

    private static void update_reference_segmentation_map(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  MODE_INFO** mi_8x8_ptr = cm->mi_grid_visible;
  uint8_t* cache_ptr = cm->last_frame_seg_map;
  int row; int col;

  for (row = 0; row < cm->mi_rows; row++) {
    MODE_INFO** mi_8x8 = mi_8x8_ptr;
    uint8_t* cache = cache_ptr;
    for (col = 0; col < cm->mi_cols; col++, mi_8x8++, cache++)
      cache[0] = (byte)(mi_8x8[0]->segment_id);
    mi_8x8_ptr += cm->mi_stride;
    cache_ptr += cm->mi_cols;
  }
}

    private static void alloc_raw_frame_buffers(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  VP9EncoderConfig* oxcf = &cpi->oxcf;

  if ((cpi->lookahead) == null)
    cpi->lookahead = vp9_lookahead_init((uint)(oxcf->width), (uint)(oxcf->height),
                                        (uint)(cm->subsampling_x), (uint)(cm->subsampling_y),
                                        (uint)(oxcf->lag_in_frames));
  if ((cpi->lookahead) == null)
    vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                       "Failed to allocate lag buffers");

  // TODO(agrange) Check if ARF is enabled and skip allocation if not.
  if ((vpx_realloc_frame_buffer(&cpi->tf_buffer, oxcf->width, oxcf->height,
                               cm->subsampling_x, cm->subsampling_y,
                               VP9_ENC_BORDER_IN_PIXELS, cm->byte_alignment,
                               null, null, null)) != 0)
    vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                       "Failed to allocate temporal filter buffer");
}

    private static void alloc_util_frame_buffers(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  if ((vpx_realloc_frame_buffer(&cpi->last_frame_uf, cm->width, cm->height,
                               cm->subsampling_x, cm->subsampling_y,
                               VP9_ENC_BORDER_IN_PIXELS, cm->byte_alignment,
                               null, null, null)) != 0)
    vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                       "Failed to allocate last frame buffer");

  if ((vpx_realloc_frame_buffer(&cpi->scaled_source, cm->width, cm->height,
                               cm->subsampling_x, cm->subsampling_y,
                               VP9_ENC_BORDER_IN_PIXELS, cm->byte_alignment,
                               null, null, null)) != 0)
    vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                       "Failed to allocate scaled source buffer");

  // For 1 pass cbr: allocate scaled_frame that may be used as an intermediate
  // buffer for a 2 stage down-sampling: two stages of 1:2 down-sampling for a
  // target of 1/4x1/4. number_spatial_layers must be greater than 2.
  if (((is_one_pass_svc(cpi)) != 0) && ((cpi->svc.scaled_temp_is_alloc) == 0) &&
      cpi->svc.number_spatial_layers > 2) {
    cpi->svc.scaled_temp_is_alloc = 1;
    if ((vpx_realloc_frame_buffer(
            &cpi->svc.scaled_temp, cm->width >> 1, cm->height >> 1,
            cm->subsampling_x, cm->subsampling_y,
            VP9_ENC_BORDER_IN_PIXELS, cm->byte_alignment, null, null, null)) != 0)
      vpx_internal_error(&cpi->common.error, VPX_CODEC_MEM_ERROR,
                         "Failed to allocate scaled_frame for svc ");
  }

  if ((vpx_realloc_frame_buffer(&cpi->scaled_last_source, cm->width, cm->height,
                               cm->subsampling_x, cm->subsampling_y,
                               VP9_ENC_BORDER_IN_PIXELS, cm->byte_alignment,
                               null, null, null)) != 0)
    vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                       "Failed to allocate scaled last source buffer");
}

    private static void alloc_context_buffers_ext(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int mi_size = cm->mi_cols * cm->mi_rows;

  { Debug.Assert((&cm->error)->setjmp != 0); cpi->mbmi_ext_base = (MB_MODE_INFO_EXT*)(vpx_calloc(mi_size, sizeof(MB_MODE_INFO_EXT))); if (cpi->mbmi_ext_base == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->mbmi_ext_base"); }
}

    private static void alloc_compressor_data(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int sb_rows;

  if ((vp9_alloc_context_buffers(cm, cm->width, cm->height)) != 0) {
    vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                       "Failed to allocate context buffers");
  }

  alloc_context_buffers_ext(cpi);

  vpx_free(cpi->tile_tok[0][0]);

  {
    uint tokens = (uint)(get_token_alloc(cm->mb_rows, cm->mb_cols));
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->tile_tok[0][0] = (TOKENEXTRA*)(vpx_calloc(tokens, sizeof(TOKENEXTRA))); if (cpi->tile_tok[0][0] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->tile_tok[0][0]"); }
  }

  sb_rows = mi_cols_aligned_to_sb(cm->mi_rows) >> MI_BLOCK_SIZE_LOG2;
  vpx_free(cpi->tplist[0][0]);
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->tplist[0][0] = (TOKENLIST*)(vpx_calloc(sb_rows * 4 * (1 << 6), sizeof(TOKENLIST))); if (cpi->tplist[0][0] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->tplist[0][0]"); }

  vp9_setup_pc_tree(&cpi->common, &cpi->td);
}

    internal static void vp9_new_framerate(VP9_COMP* cpi, double framerate)
    {
  cpi->framerate = framerate < 0.1 ? 30 : framerate;
  vp9_rc_update_framerate(cpi);
}

    private static void set_tile_limits(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;

  int min_log2_tile_cols; int max_log2_tile_cols;
  vp9_get_tile_n_bits(cm->mi_cols, &min_log2_tile_cols, &max_log2_tile_cols);

  cm->log2_tile_cols =
      clamp(cpi->oxcf.tile_columns, min_log2_tile_cols, max_log2_tile_cols);
  cm->log2_tile_rows = cpi->oxcf.tile_rows;

  if (cpi->oxcf.target_level == LEVEL_AUTO) {
    int level_tile_cols = log_tile_cols_from_picsize_level((uint)(cpi->common.width), (uint)(cpi->common.height));
    if (cm->log2_tile_cols > level_tile_cols) {
      cm->log2_tile_cols = VPXMAX(level_tile_cols, min_log2_tile_cols);
    }
  }
}

    private static void update_frame_size(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCKD* xd = &cpi->td.mb.e_mbd;

  vp9_set_mb_mi(cm, cm->width, cm->height);
  vp9_init_context_buffers(cm);
  vp9_init_macroblockd(cm, xd, null);
  cpi->td.mb.mbmi_ext_base = cpi->mbmi_ext_base;
  memset(cpi->mbmi_ext_base, 0,
         cm->mi_rows * cm->mi_cols * sizeof(MB_MODE_INFO_EXT));

  set_tile_limits(cpi);
}

    private static void init_buffer_indices(VP9_COMP* cpi)
    {
  int ref_frame;

  for (ref_frame = 0; ref_frame < REF_FRAMES; ++ref_frame)
    cpi->ref_fb_idx[ref_frame] = ref_frame;

  cpi->lst_fb_idx = cpi->ref_fb_idx[LAST_FRAME - 1];
  cpi->gld_fb_idx = cpi->ref_fb_idx[GOLDEN_FRAME - 1];
  cpi->alt_fb_idx = cpi->ref_fb_idx[ALTREF_FRAME - 1];
}

    private static void init_level_constraint(LevelConstraint* lc)
    {
  lc->level_index = -1;
  lc->max_cpb_size = INT_MAX;
  lc->max_frame_size = INT_MAX;
  lc->fail_flag = 0;
}

    private static void set_level_constraint(LevelConstraint* ls, int8_t level_index)
    {
  ;
  ls->level_index = level_index;
  if (level_index >= 0) {
    ls->max_cpb_size = vp9_level_defs[level_index].max_cpb_size * (double)1000;
  }
}

    private static void init_config(VP9_COMP* cpi, VP9EncoderConfig* oxcf)
    {
  VP9_COMMON* cm = &cpi->common;

  cpi->oxcf = *oxcf;
  cpi->framerate = oxcf->init_framerate;
  cm->profile = oxcf->profile;
  cm->bit_depth = oxcf->bit_depth;
  cm->color_space = oxcf->color_space;
  cm->color_range = oxcf->color_range;

  cpi->target_level = (int)(oxcf->target_level);
  cpi->keep_level_stats = ((oxcf->target_level != LEVEL_MAX) ? 1 : 0);
  set_level_constraint(&cpi->level_constraint,
                       (sbyte)(get_level_index(cpi->target_level)));

  cm->width = oxcf->width;
  cm->height = oxcf->height;
  alloc_compressor_data(cpi);

  cpi->svc.temporal_layering_mode = oxcf->temporal_layering_mode;

  // Single thread case: use counts in common.
  cpi->td.counts = &cm->counts;

  // Spatial scalability.
  cpi->svc.number_spatial_layers = oxcf->ss_number_layers;
  // Temporal scalability.
  cpi->svc.number_temporal_layers = oxcf->ts_number_layers;

  if ((cpi->svc.number_temporal_layers > 1) ||
      ((cpi->svc.number_temporal_layers > 1 ||
        cpi->svc.number_spatial_layers > 1) &&
       cpi->oxcf.pass != 1)) {
    vp9_init_layer_context(cpi);
  }

  // change includes all joint functionality
  vp9_change_config(cpi, oxcf);

  cpi->static_mb_pct = 0;
  cpi->ref_frame_flags = 0;

  init_buffer_indices(cpi);

  vp9_noise_estimate_init(&cpi->noise_estimate, cm->width, cm->height);
  cpi->fixed_qp_onepass = 0;
}

    internal static void vp9_check_reset_rc_flag(VP9_COMP* cpi)
    {
  RATE_CONTROL* rc = &cpi->rc;

  if (cpi->common.current_video_frame >
      (uint)cpi->svc.number_spatial_layers) {
    if ((cpi->use_svc) != 0) {
      vp9_svc_check_reset_layer_rc_flag(cpi);
    } else {
      if (rc->avg_frame_bandwidth / 3 > (rc->last_avg_frame_bandwidth >> 1) ||
          rc->avg_frame_bandwidth < (rc->last_avg_frame_bandwidth >> 1)) {
        rc->rc_1_frame = 0;
        rc->rc_2_frame = 0;
        rc->bits_off_target = rc->optimal_buffer_level;
        rc->buffer_level = rc->optimal_buffer_level;
      }
    }
  }
}

    internal static void vp9_set_rc_buffer_sizes(VP9_COMP* cpi)
    {
  RATE_CONTROL* rc = &cpi->rc;
  VP9EncoderConfig* oxcf = &cpi->oxcf;

  int64_t bandwidth = oxcf->target_bandwidth;
  int64_t starting = oxcf->starting_buffer_level_ms;
  int64_t optimal = oxcf->optimal_buffer_level_ms;
  int64_t maximum = oxcf->maximum_buffer_size_ms;

  rc->starting_buffer_level = starting * bandwidth / 1000;
  rc->optimal_buffer_level =
      (optimal == 0) ? bandwidth / 8 : optimal * bandwidth / 1000;
  rc->maximum_buffer_size =
      (maximum == 0) ? bandwidth / 8 : maximum * bandwidth / 1000;

  // Under a configuration change, where maximum_buffer_size may change,
  // keep buffer level clipped to the maximum allowed buffer size.
  rc->bits_off_target = VPXMIN(rc->bits_off_target, rc->maximum_buffer_size);
  rc->buffer_level = VPXMIN(rc->buffer_level, rc->maximum_buffer_size);
}

    private static void realloc_segmentation_maps(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;

  // Create the encoder segmentation map and set all entries to 0
  vpx_free(cpi->segmentation_map);
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->segmentation_map = (byte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, 1)); if (cpi->segmentation_map == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->segmentation_map"); }

  // Create a map used for cyclic background refresh.
  if ((cpi->cyclic_refresh) != null) vp9_cyclic_refresh_free(cpi->cyclic_refresh);
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->cyclic_refresh = vp9_cyclic_refresh_alloc(cm->mi_rows, cm->mi_cols); if (cpi->cyclic_refresh == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->cyclic_refresh"); }

  // Create a map used to mark inactive areas.
  vpx_free(cpi->active_map.map);
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->active_map.map = (byte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, 1)); if (cpi->active_map.map == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->active_map.map"); }

  // And a place holder structure is the coding context
  // for use if we want to save and restore it
  vpx_free(cpi->coding_context.last_frame_seg_map_copy);
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->coding_context.last_frame_seg_map_copy = (byte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, 1)); if (cpi->coding_context.last_frame_seg_map_copy == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->coding_context.last_frame_seg_map_copy"); }
}

    private static void alloc_copy_partition_data(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  if (cpi->prev_partition == null) {
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->prev_partition = (BLOCK_SIZE *)vpx_calloc(cm->mi_stride * cm->mi_rows, sizeof(BLOCK_SIZE)); if (cpi->prev_partition == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->prev_partition"); }
  }
  if (cpi->prev_segment_id == null) {
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->prev_segment_id = (int8_t *)vpx_calloc((cm->mi_stride >> 3) * ((cm->mi_rows >> 3) + 1), sizeof(int8_t)); if (cpi->prev_segment_id == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->prev_segment_id"); }
  }
  if (cpi->prev_variance_low == null) {
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->prev_variance_low = (uint8_t *)vpx_calloc( (cm->mi_stride >> 3) * ((cm->mi_rows >> 3) + 1) * 25, sizeof(uint8_t)); if (cpi->prev_variance_low == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->prev_variance_low"); }
  }
  if (cpi->copied_frame_cnt == null) {
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->copied_frame_cnt = (uint8_t *)vpx_calloc((cm->mi_stride >> 3) * ((cm->mi_rows >> 3) + 1), sizeof(uint8_t)); if (cpi->copied_frame_cnt == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->copied_frame_cnt"); }
  }
}

    private static void free_copy_partition_data(VP9_COMP* cpi)
    {
  vpx_free(cpi->prev_partition);
  cpi->prev_partition = null;
  vpx_free(cpi->prev_segment_id);
  cpi->prev_segment_id = null;
  vpx_free(cpi->prev_variance_low);
  cpi->prev_variance_low = null;
  vpx_free(cpi->copied_frame_cnt);
  cpi->copied_frame_cnt = null;
}

    internal static void vp9_change_config(VP9_COMP* cpi, VP9EncoderConfig* oxcf)
    {
  VP9_COMMON* cm = &cpi->common;
  RATE_CONTROL* rc = &cpi->rc;
  int last_w = cpi->oxcf.width;
  int last_h = cpi->oxcf.height;

  vp9_init_quantizer(cpi);
  if (cm->profile != oxcf->profile) cm->profile = oxcf->profile;
  cm->bit_depth = oxcf->bit_depth;
  cm->color_space = oxcf->color_space;
  cm->color_range = oxcf->color_range;

  cpi->target_level = (int)(oxcf->target_level);
  cpi->keep_level_stats = ((oxcf->target_level != LEVEL_MAX) ? 1 : 0);
  set_level_constraint(&cpi->level_constraint,
                       (sbyte)(get_level_index(cpi->target_level)));

  if (cm->profile <= PROFILE_1)
    Debug.Assert(cm->bit_depth == VPX_BITS_8);
  else
    Debug.Assert(cm->bit_depth > VPX_BITS_8);

  cpi->oxcf = *oxcf;

  if ((oxcf->pass == 0) && (oxcf->rc_mode == VPX_Q)) {
    rc->baseline_gf_interval = FIXED_GF_INTERVAL;
  } else {
    rc->baseline_gf_interval = (MIN_GF_INTERVAL + MAX_GF_INTERVAL) / 2;
  }

  cpi->refresh_golden_frame = 0;
  cpi->refresh_last_frame = 1;
  cm->refresh_frame_context = 1;
  cm->reset_frame_context = 0;

  vp9_reset_segment_features(&cm->seg);
  vp9_set_high_precision_mv(cpi, 0);

  {
    int i;

    for (i = 0; i < MAX_SEGMENTS; i++)
      cpi->segment_encode_breakout[i] = cpi->oxcf.encode_breakout;
  }
  cpi->encode_breakout = cpi->oxcf.encode_breakout;

  vp9_set_rc_buffer_sizes(cpi);

  // Set up frame rate and related parameters rate control values.
  vp9_new_framerate(cpi, cpi->framerate);

  // Set absolute upper and lower quality limits
  rc->worst_quality = cpi->oxcf.worst_allowed_q;
  rc->best_quality = cpi->oxcf.best_allowed_q;

  cm->interp_filter = cpi->sf.default_interp_filter;

  if (cpi->oxcf.render_width > 0 && cpi->oxcf.render_height > 0) {
    cm->render_width = cpi->oxcf.render_width;
    cm->render_height = cpi->oxcf.render_height;
  } else {
    cm->render_width = cpi->oxcf.width;
    cm->render_height = cpi->oxcf.height;
  }
  if (last_w != cpi->oxcf.width || last_h != cpi->oxcf.height) {
    cm->width = cpi->oxcf.width;
    cm->height = cpi->oxcf.height;
    cpi->external_resize = 1;
  }

  int new_mi_size = 0;
  vp9_set_mb_mi(cm, cm->width, cm->height);
  new_mi_size = cm->mi_stride * calc_mi_size(cm->mi_rows);
  if (cm->mi_alloc_size < new_mi_size) {
    vp9_free_context_buffers(cm);
    vp9_free_pc_tree(&cpi->td);
    vpx_free(cpi->mbmi_ext_base);
    alloc_compressor_data(cpi);
    realloc_segmentation_maps(cpi);
    cpi->initial_width = cpi->initial_height = 0;
    cpi->external_resize = 0;
  } else if (cm->mi_alloc_size == new_mi_size &&
             (cpi->oxcf.width > last_w || cpi->oxcf.height > last_h)) {
    if ((vp9_alloc_loop_filter(cm)) != 0) {
      vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                         "Failed to allocate loop filter data");
    }
  }

  if (cm->current_video_frame == 0 || last_w != cpi->oxcf.width ||
      last_h != cpi->oxcf.height)
    update_frame_size(cpi);

  if (last_w != cpi->oxcf.width || last_h != cpi->oxcf.height) {
    vpx_free(cpi->consec_zero_mv);
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->consec_zero_mv = (byte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, sizeof(uint8_t))); if (cpi->consec_zero_mv == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->consec_zero_mv"); }

    vpx_free(cpi->skin_map);
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->skin_map = (byte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, sizeof(uint8_t))); if (cpi->skin_map == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->skin_map"); }

    if (cpi->svc.number_spatial_layers > 1) {
      if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ) {
        for (int sl = 0; sl < cpi->svc.number_spatial_layers; ++sl) {
          int layer = ((sl) * ( cpi->svc.number_temporal_layers) + ( 0));
          LAYER_CONTEXT* lc = addr(ref cpi->svc.layer_context[layer]);
          lc->sb_index = 0;
          lc->actual_num_seg1_blocks = 0;
          lc->actual_num_seg2_blocks = 0;
          lc->counter_encode_maxq_scene_change = 0;
          vpx_free(lc->map);
          { Debug.Assert((&cm->error)->setjmp != 0); lc->map = (sbyte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, sizeof(sbyte))); if (lc->map == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate lc->map"); }
          vpx_free(lc->last_coded_q_map);
          { Debug.Assert((&cm->error)->setjmp != 0); lc->last_coded_q_map = (byte*)(vpx_malloc(cm->mi_rows * cm->mi_cols * sizeof(uint8_t))); if (lc->last_coded_q_map == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate lc->last_coded_q_map"); }
          memset(lc->last_coded_q_map, MAXQ, cm->mi_rows * cm->mi_cols);
          vpx_free(lc->consec_zero_mv);
          { Debug.Assert((&cm->error)->setjmp != 0); lc->consec_zero_mv = (byte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, sizeof(uint8_t))); if (lc->consec_zero_mv == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate lc->consec_zero_mv"); }
        }
        cpi->refresh_golden_frame = 1;
        cpi->refresh_alt_ref_frame = 1;
      }
    }

    free_copy_partition_data(cpi);
    alloc_copy_partition_data(cpi);
    if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ &&
        cpi->svc.number_spatial_layers == 1)
      vp9_cyclic_refresh_reset_resize(cpi);
    rc->rc_1_frame = 0;
    rc->rc_2_frame = 0;
  }

  if ((cpi->svc.number_temporal_layers > 1) ||
      ((cpi->svc.number_temporal_layers > 1 ||
        cpi->svc.number_spatial_layers > 1) &&
       cpi->oxcf.pass != 1)) {
    vp9_update_layer_context_change_config(cpi,
                                           (int)cpi->oxcf.target_bandwidth);
  }

  vp9_check_reset_rc_flag(cpi);

  cpi->alt_ref_source = null;
  rc->is_src_frame_alt_ref = 0;

  set_tile_limits(cpi);

  cpi->ext_refresh_frame_flags_pending = 0;
  cpi->ext_refresh_frame_context_pending = 0;

  vp9_set_row_mt(cpi);
}

    /***********************************************************************
     * Read before modifying 'cal_nmvjointsadcost' or 'cal_nmvsadcosts'    *
     ***********************************************************************
     * The following 2 functions ('cal_nmvjointsadcost' and                *
     * 'cal_nmvsadcosts') are used to calculate cost lookup tables         *
     * used by 'vp9_diamond_search_sad'. The C implementation of the       *
     * function is generic, but the NEON intrinsics optimised version      *
     * relies on the following properties of the computed tables:          *
     * For cal_nmvjointsadcost:                                            *
     *   - mvjointsadcost[1] == mvjointsadcost[2] == mvjointsadcost[3]     *
     * For cal_nmvsadcosts:                                                *
     *   - For all i: mvsadcost[0][i] == mvsadcost[1][i]                   *
     *         (Equal costs for both components)                           *
     *   - For all i: mvsadcost[0][i] == mvsadcost[0][-i]                  *
     *         (Cost function is even)                                     *
     * If these do not hold, then the NEON optimised version of the        *
     * 'vp9_diamond_search_sad' function cannot be used as it is, in which *
     * case you can revert to using the C function instead.                *
     ***********************************************************************/

    private static void cal_nmvjointsadcost(int* mvjointsadcost)
    {
  /*********************************************************************
   * Warning: Read the comments above before modifying this function   *
   *********************************************************************/
  mvjointsadcost[0] = 600;
  mvjointsadcost[1] = 300;
  mvjointsadcost[2] = 300;
  mvjointsadcost[3] = 300;
}

    private static void cal_nmvsadcosts(int** mvsadcost)
    {
  /*********************************************************************
   * Warning: Read the comments above before modifying this function   *
   *********************************************************************/
  int i = 1;

  mvsadcost[0][0] = 0;
  mvsadcost[1][0] = 0;

  do {
    double z = 256 * (2 * ((log(8 * i) / (float)M_LOG2_E) + 0.6));
    mvsadcost[0][i] = (int)z;
    mvsadcost[1][i] = (int)z;
    mvsadcost[0][-i] = (int)z;
    mvsadcost[1][-i] = (int)z;
  } while (++i <= MV_MAX);
}

    private static void cal_nmvsadcosts_hp(int** mvsadcost)
    {
  int i = 1;

  mvsadcost[0][0] = 0;
  mvsadcost[1][0] = 0;

  do {
    double z = 256 * (2 * ((log(8 * i) / (float)M_LOG2_E) + 0.6));
    mvsadcost[0][i] = (int)z;
    mvsadcost[1][i] = (int)z;
    mvsadcost[0][-i] = (int)z;
    mvsadcost[1][-i] = (int)z;
  } while (++i <= MV_MAX);
}

    private static void init_ref_frame_bufs(VP9_COMMON* cm)
    {
  int i;
  BufferPool* pool = cm->buffer_pool;
  cm->new_fb_idx = INVALID_IDX;
  for (i = 0; i < REF_FRAMES; ++i) {
    cm->ref_frame_map[i] = INVALID_IDX;
  }
  for (i = 0; i < FRAME_BUFFERS; ++i) {
    pool->frame_bufs[i].ref_count = 0;
  }
}

    private static void update_initial_width(VP9_COMP* cpi, int use_highbitdepth, int subsampling_x, int subsampling_y)
    {
  VP9_COMMON* cm = &cpi->common;
  _ = use_highbitdepth;
  Debug.Assert(use_highbitdepth == 0);

  if (((cpi->initial_width) == 0) ||
      cm->subsampling_x != subsampling_x ||
      cm->subsampling_y != subsampling_y) {
    cm->subsampling_x = subsampling_x;
    cm->subsampling_y = subsampling_y;
    alloc_util_frame_buffers(cpi);
    // The initial_width/height is used to clamp the encoding width/height in
    // vp9_set_size_literal(). The check below is added to avoid setting the
    // initial_width/height to a smaller resolution than the one configured.
    // This can happen when the user passes in a lower resolution on the very
    // first frame (after creating the encoder with a larger resolution). For
    // spatial layers this will prevent user from going back up in resolution
    // (i.e., the top layer will get stuck at the lower resolution).
    if (cm->width > cpi->initial_width || cm->height > cpi->initial_height) {
      cpi->initial_width = cm->width;
      cpi->initial_height = cm->height;
    }
    cpi->initial_mbs = cm->MBs;
  }
}

    // TODO(angiebird): Check whether we can move this function to vpx_image.c
    private static void vpx_img_chroma_subsampling(vpx_img_fmt_t fmt, uint* subsampling_x, uint* subsampling_y)
    {
  switch (fmt) {
    case VPX_IMG_FMT_I420:
    case VPX_IMG_FMT_YV12:
    case VPX_IMG_FMT_NV12:
    case VPX_IMG_FMT_I422:
    case VPX_IMG_FMT_I42016:
    case VPX_IMG_FMT_I42216: *subsampling_x = 1; break;
    default: *subsampling_x = 0; break;
  }

  switch (fmt) {
    case VPX_IMG_FMT_I420:
    case VPX_IMG_FMT_I440:
    case VPX_IMG_FMT_YV12:
    case VPX_IMG_FMT_NV12:
    case VPX_IMG_FMT_I42016:
    case VPX_IMG_FMT_I44016: *subsampling_y = 1; break;
    default: *subsampling_y = 0; break;
  }
}

    // TODO(angiebird): Check whether we can move this function to vpx_image.c
    private static int vpx_img_use_highbitdepth(vpx_img_fmt_t fmt)
    {
  return fmt & VPX_IMG_FMT_HIGHBITDEPTH;
}

    internal static void vp9_update_compressor_with_img_fmt(VP9_COMP* cpi, vpx_img_fmt_t img_fmt)
    {
  VP9EncoderConfig* oxcf = &cpi->oxcf;
  uint subsampling_x; uint subsampling_y;
  int use_highbitdepth = vpx_img_use_highbitdepth(img_fmt);
  vpx_img_chroma_subsampling(img_fmt, &subsampling_x, &subsampling_y);

  update_initial_width(cpi, use_highbitdepth, (int)subsampling_x, (int)subsampling_y);

  Debug.Assert(cpi->lookahead == null);
  cpi->lookahead = vp9_lookahead_init((uint)(oxcf->width), (uint)(oxcf->height), subsampling_x,
                                      subsampling_y,
                                      (uint)(oxcf->lag_in_frames));
  alloc_raw_frame_buffers(cpi);
}

    internal static VP9_COMP* vp9_create_compressor(VP9EncoderConfig* oxcf, BufferPool* pool)
    {
  uint i;
  VP9_COMP* cpi = (VP9_COMP*)(vpx_memalign(32, sizeof(VP9_COMP)));
  VP9_COMMON* cm = cpi != null ? &cpi->common : null;

  if (cm == null) return null;

  vp9_zero(ref *cpi);

  try
  {

  cm->error.setjmp = 1;
  cm->alloc_mi = &vp9_enc_alloc_mi;
  cm->free_mi = &vp9_enc_free_mi;
  cm->setup_mi = &vp9_enc_setup_mi;

  { Debug.Assert((&cm->error)->setjmp != 0); cm->fc = (FRAME_CONTEXT *)vpx_calloc(1, sizeof(FRAME_CONTEXT)); if (cm->fc == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cm->fc"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cm->frame_contexts = (FRAME_CONTEXT *)vpx_calloc(FRAME_CONTEXTS, sizeof(FRAME_CONTEXT)); if (cm->frame_contexts == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cm->frame_contexts"); }

  cpi->compute_frame_low_motion_onepass = 1;
  cpi->use_svc = 0;
  cpi->resize_state = ORIG;
  cpi->external_resize = 0;
  cpi->resize_avg_qp = 0;
  cpi->resize_buffer_underflow = 0;
  cpi->use_skin_detection = 0;
  cpi->common.buffer_pool = pool;
  init_ref_frame_bufs(cm);

  cpi->force_update_segmentation = 0;

  init_config(cpi, oxcf);
  cpi->frame_info = vp9_get_frame_info(oxcf);

  vp9_rc_init(&cpi->oxcf, oxcf->pass, &cpi->rc);
  vp9_init_rd_parameters(cpi);

  init_frame_indexes(cm);
  cpi->initial_width = cpi->oxcf.width;
  cpi->initial_height = cpi->oxcf.height;
  cpi->tile_data = null;

  realloc_segmentation_maps(cpi);

  { Debug.Assert((&cm->error)->setjmp != 0); cpi->skin_map = (byte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, sizeof(uint8_t))); if (cpi->skin_map == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->skin_map"); }

  { Debug.Assert((&cm->error)->setjmp != 0); cpi->consec_zero_mv = (byte*)(vpx_calloc(cm->mi_rows * cm->mi_cols, sizeof(uint8_t))); if (cpi->consec_zero_mv == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->consec_zero_mv"); }

  { Debug.Assert((&cm->error)->setjmp != 0); cpi->nmvcosts[0] = (int*)(vpx_calloc(MV_VALS, sizeof(int))); if (cpi->nmvcosts[0] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->nmvcosts[0]"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->nmvcosts[1] = (int*)(vpx_calloc(MV_VALS, sizeof(int))); if (cpi->nmvcosts[1] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->nmvcosts[1]"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->nmvcosts_hp[0] = (int*)(vpx_calloc(MV_VALS, sizeof(int))); if (cpi->nmvcosts_hp[0] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->nmvcosts_hp[0]"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->nmvcosts_hp[1] = (int*)(vpx_calloc(MV_VALS, sizeof(int))); if (cpi->nmvcosts_hp[1] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->nmvcosts_hp[1]"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->nmvsadcosts[0] = (int*)(vpx_calloc(MV_VALS, sizeof(int))); if (cpi->nmvsadcosts[0] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->nmvsadcosts[0]"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->nmvsadcosts[1] = (int*)(vpx_calloc(MV_VALS, sizeof(int))); if (cpi->nmvsadcosts[1] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->nmvsadcosts[1]"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->nmvsadcosts_hp[0] = (int*)(vpx_calloc(MV_VALS, sizeof(int))); if (cpi->nmvsadcosts_hp[0] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->nmvsadcosts_hp[0]"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->nmvsadcosts_hp[1] = (int*)(vpx_calloc(MV_VALS, sizeof(int))); if (cpi->nmvsadcosts_hp[1] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->nmvsadcosts_hp[1]"); }

  for (i = 0; i < ((25 * sizeof(MBGRAPH_FRAME_STATS)) / sizeof(MBGRAPH_FRAME_STATS));
       i++) {
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->mbgraph_stats[(int)i].mb_stats = (MBGRAPH_MB_STATS*)(vpx_calloc(cm->MBs * sizeof(MBGRAPH_MB_STATS), 1)); if (cpi->mbgraph_stats[(int)i].mb_stats == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->mbgraph_stats[i].mb_stats"); }
  }

  cpi->refresh_alt_ref_frame = 0;
  cpi->b_calculate_psnr = CONFIG_INTERNAL_STATS;

  init_level_info(&cpi->level_info);
  init_level_constraint(&cpi->level_constraint);

  cpi->first_time_stamp_ever = INT64_MAX;

  /*********************************************************************
   * Warning: Read the comments around 'cal_nmvjointsadcost' and       *
   * 'cal_nmvsadcosts' before modifying how these tables are computed. *
   *********************************************************************/
  cal_nmvjointsadcost(cpi->td.mb.nmvjointsadcost);
  cpi->td.mb.nmvcost[0] = &cpi->nmvcosts[0][MV_MAX];
  cpi->td.mb.nmvcost[1] = &cpi->nmvcosts[1][MV_MAX];
  cpi->td.mb.nmvsadcost[0] = &cpi->nmvsadcosts[0][MV_MAX];
  cpi->td.mb.nmvsadcost[1] = &cpi->nmvsadcosts[1][MV_MAX];
  cal_nmvsadcosts((int**)&(cpi->td.mb.nmvsadcost));

  cpi->td.mb.nmvcost_hp[0] = &cpi->nmvcosts_hp[0][MV_MAX];
  cpi->td.mb.nmvcost_hp[1] = &cpi->nmvcosts_hp[1][MV_MAX];
  cpi->td.mb.nmvsadcost_hp[0] = &cpi->nmvsadcosts_hp[0][MV_MAX];
  cpi->td.mb.nmvsadcost_hp[1] = &cpi->nmvsadcosts_hp[1][MV_MAX];
  cal_nmvsadcosts_hp((int**)&(cpi->td.mb.nmvsadcost_hp));

  cpi->allow_encode_breakout = ENCODE_BREAKOUT_ENABLED;

  {
    vpx_codec_err_t codec_status = vp9_extrc_init(&cpi->ext_ratectrl);
    if (codec_status != VPX_CODEC_OK) {
      vpx_internal_error(&cm->error, codec_status, "vp9_extrc_init() failed");
    }
  }

  cpi->mb_wiener_var_cols = 0;
  cpi->mb_wiener_var_rows = 0;
  cpi->mb_wiener_variance = null;

  vp9_set_speed_features_framesize_independent(cpi, oxcf->speed);
  vp9_set_speed_features_framesize_dependent(cpi, oxcf->speed);

  {
    int bsize = BLOCK_16X16;
    int w = num_8x8_blocks_wide_lookup[bsize];
    int h = num_8x8_blocks_high_lookup[bsize];
    int num_cols = (cm->mi_cols + w - 1) / w;
    int num_rows = (cm->mi_rows + h - 1) / h;
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->mi_ssim_rdmult_scaling_factors = (double*)(vpx_calloc(num_rows * num_cols, sizeof(double))); if (cpi->mi_ssim_rdmult_scaling_factors == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->mi_ssim_rdmult_scaling_factors"); }
  }

  cpi->kmeans_data_arr_alloc = 0;
  for (i = 0; i < MAX_ARF_GOP_SIZE; ++i) {
    cpi->tpl_stats[(int)i].tpl_stats_ptr = null;
  }

  // Allocate memory to store variances for a frame.
  { Debug.Assert((&cm->error)->setjmp != 0); cpi->source_diff_var = (Diff*)(vpx_calloc(cm->MBs, sizeof(Diff*))); if (cpi->source_diff_var == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->source_diff_var"); }
  cpi->source_var_thresh = 0;
  cpi->frames_till_next_var_check = 0;

  cpi->fn_ptr[BLOCK_32X16].sdf =  &vpx_sad32x16_simd;                                     
  cpi->fn_ptr[BLOCK_32X16].sdsf =  &vpx_sad_skip_32x16_simd;                                   
  cpi->fn_ptr[BLOCK_32X16].sdaf =  &vpx_sad32x16_avg_simd;                                   
  cpi->fn_ptr[BLOCK_32X16].vf = 
      &vpx_variance32x16_simd;                                       
  cpi->fn_ptr[BLOCK_32X16].svf =  &vpx_sub_pixel_variance32x16_simd;                                     
  cpi->fn_ptr[BLOCK_32X16].svaf = 
      &vpx_sub_pixel_avg_variance32x16_simd;                                   
  cpi->fn_ptr[BLOCK_32X16].sdx4df =  &vpx_sad32x16x4d_simd;                               
  cpi->fn_ptr[BLOCK_32X16].sdsx4df =  &vpx_sad_skip_32x16x4d_simd;

  cpi->fn_ptr[BLOCK_16X32].sdf =  &vpx_sad16x32_simd;                                     
  cpi->fn_ptr[BLOCK_16X32].sdsf =  &vpx_sad_skip_16x32_simd;                                   
  cpi->fn_ptr[BLOCK_16X32].sdaf =  &vpx_sad16x32_avg_simd;                                   
  cpi->fn_ptr[BLOCK_16X32].vf = 
      &vpx_variance16x32_simd;                                       
  cpi->fn_ptr[BLOCK_16X32].svf =  &vpx_sub_pixel_variance16x32_simd;                                     
  cpi->fn_ptr[BLOCK_16X32].svaf = 
      &vpx_sub_pixel_avg_variance16x32_simd;                                   
  cpi->fn_ptr[BLOCK_16X32].sdx4df =  &vpx_sad16x32x4d_simd;                               
  cpi->fn_ptr[BLOCK_16X32].sdsx4df =  &vpx_sad_skip_16x32x4d_simd;

  cpi->fn_ptr[BLOCK_64X32].sdf =  &vpx_sad64x32_simd;                                     
  cpi->fn_ptr[BLOCK_64X32].sdsf =  &vpx_sad_skip_64x32_simd;                                   
  cpi->fn_ptr[BLOCK_64X32].sdaf =  &vpx_sad64x32_avg_simd;                                   
  cpi->fn_ptr[BLOCK_64X32].vf = 
      &vpx_variance64x32_simd;                                       
  cpi->fn_ptr[BLOCK_64X32].svf =  &vpx_sub_pixel_variance64x32_simd;                                     
  cpi->fn_ptr[BLOCK_64X32].svaf = 
      &vpx_sub_pixel_avg_variance64x32_simd;                                   
  cpi->fn_ptr[BLOCK_64X32].sdx4df =  &vpx_sad64x32x4d_simd;                               
  cpi->fn_ptr[BLOCK_64X32].sdsx4df =  &vpx_sad_skip_64x32x4d_simd;

  cpi->fn_ptr[BLOCK_32X64].sdf =  &vpx_sad32x64_simd;                                     
  cpi->fn_ptr[BLOCK_32X64].sdsf =  &vpx_sad_skip_32x64_simd;                                   
  cpi->fn_ptr[BLOCK_32X64].sdaf =  &vpx_sad32x64_avg_simd;                                   
  cpi->fn_ptr[BLOCK_32X64].vf = 
      &vpx_variance32x64_simd;                                       
  cpi->fn_ptr[BLOCK_32X64].svf =  &vpx_sub_pixel_variance32x64_simd;                                     
  cpi->fn_ptr[BLOCK_32X64].svaf = 
      &vpx_sub_pixel_avg_variance32x64_simd;                                   
  cpi->fn_ptr[BLOCK_32X64].sdx4df =  &vpx_sad32x64x4d_simd;                               
  cpi->fn_ptr[BLOCK_32X64].sdsx4df =  &vpx_sad_skip_32x64x4d_simd;

  cpi->fn_ptr[BLOCK_32X32].sdf =  &vpx_sad32x32_simd;                                     
  cpi->fn_ptr[BLOCK_32X32].sdsf =  &vpx_sad_skip_32x32_simd;                                   
  cpi->fn_ptr[BLOCK_32X32].sdaf =  &vpx_sad32x32_avg_simd;                                   
  cpi->fn_ptr[BLOCK_32X32].vf = 
      &vpx_variance32x32_simd;                                       
  cpi->fn_ptr[BLOCK_32X32].svf =  &vpx_sub_pixel_variance32x32_simd;                                     
  cpi->fn_ptr[BLOCK_32X32].svaf = 
      &vpx_sub_pixel_avg_variance32x32_simd;                                   
  cpi->fn_ptr[BLOCK_32X32].sdx4df =  &vpx_sad32x32x4d_simd;                               
  cpi->fn_ptr[BLOCK_32X32].sdsx4df =  &vpx_sad_skip_32x32x4d_simd;

  cpi->fn_ptr[BLOCK_64X64].sdf =  &vpx_sad64x64_simd;                                     
  cpi->fn_ptr[BLOCK_64X64].sdsf =  &vpx_sad_skip_64x64_simd;                                   
  cpi->fn_ptr[BLOCK_64X64].sdaf =  &vpx_sad64x64_avg_simd;                                   
  cpi->fn_ptr[BLOCK_64X64].vf = 
      &vpx_variance64x64_simd;                                       
  cpi->fn_ptr[BLOCK_64X64].svf =  &vpx_sub_pixel_variance64x64_simd;                                     
  cpi->fn_ptr[BLOCK_64X64].svaf = 
      &vpx_sub_pixel_avg_variance64x64_simd;                                   
  cpi->fn_ptr[BLOCK_64X64].sdx4df =  &vpx_sad64x64x4d_simd;                               
  cpi->fn_ptr[BLOCK_64X64].sdsx4df =  &vpx_sad_skip_64x64x4d_simd;

  cpi->fn_ptr[BLOCK_16X16].sdf =  &vpx_sad16x16_simd;                                     
  cpi->fn_ptr[BLOCK_16X16].sdsf =  &vpx_sad_skip_16x16_simd;                                   
  cpi->fn_ptr[BLOCK_16X16].sdaf =  &vpx_sad16x16_avg_simd;                                   
  cpi->fn_ptr[BLOCK_16X16].vf = 
      &vpx_variance16x16_simd;                                       
  cpi->fn_ptr[BLOCK_16X16].svf =  &vpx_sub_pixel_variance16x16_simd;                                     
  cpi->fn_ptr[BLOCK_16X16].svaf = 
      &vpx_sub_pixel_avg_variance16x16_simd;                                   
  cpi->fn_ptr[BLOCK_16X16].sdx4df =  &vpx_sad16x16x4d_simd;                               
  cpi->fn_ptr[BLOCK_16X16].sdsx4df =  &vpx_sad_skip_16x16x4d_simd;

  cpi->fn_ptr[BLOCK_16X8].sdf =  &vpx_sad16x8_simd;                                     
  cpi->fn_ptr[BLOCK_16X8].sdsf =  &vpx_sad_skip_16x8_simd;                                   
  cpi->fn_ptr[BLOCK_16X8].sdaf =  &vpx_sad16x8_avg_simd;                                   
  cpi->fn_ptr[BLOCK_16X8].vf = 
      &vpx_variance16x8_simd;                                       
  cpi->fn_ptr[BLOCK_16X8].svf =  &vpx_sub_pixel_variance16x8_simd;                                     
  cpi->fn_ptr[BLOCK_16X8].svaf = 
      &vpx_sub_pixel_avg_variance16x8_simd;                                   
  cpi->fn_ptr[BLOCK_16X8].sdx4df =  &vpx_sad16x8x4d_simd;                               
  cpi->fn_ptr[BLOCK_16X8].sdsx4df =  &vpx_sad_skip_16x8x4d_simd;

  cpi->fn_ptr[BLOCK_8X16].sdf =  &vpx_sad8x16_simd;                                     
  cpi->fn_ptr[BLOCK_8X16].sdsf =  &vpx_sad_skip_8x16_simd;                                   
  cpi->fn_ptr[BLOCK_8X16].sdaf =  &vpx_sad8x16_avg_simd;                                   
  cpi->fn_ptr[BLOCK_8X16].vf = 
      &vpx_variance8x16_simd;                                       
  cpi->fn_ptr[BLOCK_8X16].svf =  &vpx_sub_pixel_variance8x16_simd;                                     
  cpi->fn_ptr[BLOCK_8X16].svaf = 
      &vpx_sub_pixel_avg_variance8x16_simd;                                   
  cpi->fn_ptr[BLOCK_8X16].sdx4df =  &vpx_sad8x16x4d_simd;                               
  cpi->fn_ptr[BLOCK_8X16].sdsx4df =  &vpx_sad_skip_8x16x4d_simd;

  cpi->fn_ptr[BLOCK_8X8].sdf =  &vpx_sad8x8_simd;                                     
  cpi->fn_ptr[BLOCK_8X8].sdsf =  &vpx_sad_skip_8x8_simd;                                   
  cpi->fn_ptr[BLOCK_8X8].sdaf =  &vpx_sad8x8_avg_simd;                                   
  cpi->fn_ptr[BLOCK_8X8].vf =  &vpx_variance8x8_simd;                                       
  cpi->fn_ptr[BLOCK_8X8].svf = 
      &vpx_sub_pixel_variance8x8_simd;                                     
  cpi->fn_ptr[BLOCK_8X8].svaf =  &vpx_sub_pixel_avg_variance8x8_simd;                                   
  cpi->fn_ptr[BLOCK_8X8].sdx4df =  &vpx_sad8x8x4d_simd;                               
  cpi->fn_ptr[BLOCK_8X8].sdsx4df = 
      &vpx_sad_skip_8x8x4d_simd;

  cpi->fn_ptr[BLOCK_8X4].sdf =  &vpx_sad8x4_simd;                                     
  cpi->fn_ptr[BLOCK_8X4].sdsf =  &vpx_sad_skip_8x4_simd;                                   
  cpi->fn_ptr[BLOCK_8X4].sdaf =  &vpx_sad8x4_avg_simd;                                   
  cpi->fn_ptr[BLOCK_8X4].vf =  &vpx_variance8x4_simd;                                       
  cpi->fn_ptr[BLOCK_8X4].svf = 
      &vpx_sub_pixel_variance8x4_simd;                                     
  cpi->fn_ptr[BLOCK_8X4].svaf =  &vpx_sub_pixel_avg_variance8x4_simd;                                   
  cpi->fn_ptr[BLOCK_8X4].sdx4df =  &vpx_sad8x4x4d_simd;                               
  cpi->fn_ptr[BLOCK_8X4].sdsx4df = 
      &vpx_sad_skip_8x4x4d_simd;

  cpi->fn_ptr[BLOCK_4X8].sdf =  &vpx_sad4x8_simd;                                     
  cpi->fn_ptr[BLOCK_4X8].sdsf =  &vpx_sad_skip_4x8_simd;                                   
  cpi->fn_ptr[BLOCK_4X8].sdaf =  &vpx_sad4x8_avg_simd;                                   
  cpi->fn_ptr[BLOCK_4X8].vf =  &vpx_variance4x8_simd;                                       
  cpi->fn_ptr[BLOCK_4X8].svf = 
      &vpx_sub_pixel_variance4x8_simd;                                     
  cpi->fn_ptr[BLOCK_4X8].svaf =  &vpx_sub_pixel_avg_variance4x8_simd;                                   
  cpi->fn_ptr[BLOCK_4X8].sdx4df =  &vpx_sad4x8x4d_simd;                               
  cpi->fn_ptr[BLOCK_4X8].sdsx4df = 
      &vpx_sad_skip_4x8x4d_simd;

  cpi->fn_ptr[BLOCK_4X4].sdf =  &vpx_sad4x4_simd;                                     
  cpi->fn_ptr[BLOCK_4X4].sdsf =  &vpx_sad_skip_4x4_simd;                                   
  cpi->fn_ptr[BLOCK_4X4].sdaf =  &vpx_sad4x4_avg_simd;                                   
  cpi->fn_ptr[BLOCK_4X4].vf =  &vpx_variance4x4_simd;                                       
  cpi->fn_ptr[BLOCK_4X4].svf = 
      &vpx_sub_pixel_variance4x4_simd;                                     
  cpi->fn_ptr[BLOCK_4X4].svaf =  &vpx_sub_pixel_avg_variance4x4_simd;                                   
  cpi->fn_ptr[BLOCK_4X4].sdx4df =  &vpx_sad4x4x4d_simd;                               
  cpi->fn_ptr[BLOCK_4X4].sdsx4df = 
      &vpx_sad_skip_4x4x4d_simd;

  /* vp9_init_quantizer() is first called here. Add check in
   * vp9_frame_init_quantizer() so that vp9_init_quantizer is only
   * called later when needed. This will avoid unnecessary calls of
   * vp9_init_quantizer() for every frame.
   */
  vp9_init_quantizer(cpi);

  vp9_loop_filter_init(cm);

  // Set up the unit scaling factor used during motion search.
  vp9_setup_scale_factors_for_frame(&cpi->me_sf, cm->width, cm->height,
                                    cm->width, cm->height);
  cpi->td.mb.me_sf = &cpi->me_sf;

  cm->error.setjmp = 0;

  return cpi;
  }
  catch (VpxInternalError e) when (e.Info == &cm->error)
  {
    cm->error.setjmp = 0;
    vp9_remove_compressor(cpi);
    return null;
  }
}

    internal static void vp9_remove_compressor(VP9_COMP* cpi)
    {
  VP9_COMMON* cm;
  uint i;

  if (cpi == null) return;

  cm = &cpi->common;
  if (cm->current_video_frame > 0) {

  }

  if ((cpi->kmeans_data_arr_alloc) != 0) {
    vpx_free(cpi->kmeans_data_arr);
  }

  vp9_free_tpl_buffer(cpi);

  vp9_loop_filter_dealloc(&cpi->lf_row_sync);
  vp9_bitstream_encode_tiles_buffer_dealloc(cpi);
  vp9_row_mt_mem_dealloc(cpi);
  worker_threads.release(cpi);
  vp9_encode_free_mt_data(cpi);

  dealloc_compressor_data(cpi);

  for (i = 0; i < (25 * sizeof(MBGRAPH_FRAME_STATS)) / sizeof(MBGRAPH_FRAME_STATS);
       ++i) {
    vpx_free(cpi->mbgraph_stats[(int)i].mb_stats);
  }

  vp9_extrc_delete(&cpi->ext_ratectrl);

  // Help detect use after free of the error detail string.
  memset(cm->error.detail, (byte)'A', (80 * sizeof(byte)) - 1);
  cm->error.detail[(80 * sizeof(byte)) - 1] = (byte)'\0';

  vp9_remove_common(cm);
  vp9_free_ref_frame_buffers(cm->buffer_pool);
  vpx_free(cpi);

}

    internal static int vp9_get_psnr(VP9_COMP* cpi, PSNR_STATS* psnr)
    {
  if ((is_psnr_calc_enabled(cpi)) != 0) {
    vpx_calc_psnr(cpi->raw_source_frame, cpi->common.frame_to_show, psnr);
    return 1;
  } else {
    vp9_zero(ref *psnr);
    return 0;
  }
}

    internal static int vp9_use_as_reference(VP9_COMP* cpi, int ref_frame_flags)
    {
  if (ref_frame_flags > 7) return -1;

  cpi->ref_frame_flags = ref_frame_flags;
  return 0;
}

    internal static void vp9_update_reference(VP9_COMP* cpi, int ref_frame_flags)
    {
  cpi->ext_refresh_golden_frame = (((ref_frame_flags & VP9_GOLD_FLAG) != 0) ? 1 : 0);
  cpi->ext_refresh_alt_ref_frame = (((ref_frame_flags & VP9_ALT_FLAG) != 0) ? 1 : 0);
  cpi->ext_refresh_last_frame = (((ref_frame_flags & VP9_LAST_FLAG) != 0) ? 1 : 0);
  cpi->ext_refresh_frame_flags_pending = 1;
}

    private static YV12_BUFFER_CONFIG* get_vp9_ref_frame_buffer(VP9_COMP* cpi, VP9_REFFRAME ref_frame_flag)
    {
  MV_REFERENCE_FRAME ref_frame = NO_REF_FRAME;
  if (ref_frame_flag == VP9_LAST_FLAG)
    ref_frame = LAST_FRAME;
  else if (ref_frame_flag == VP9_GOLD_FLAG)
    ref_frame = GOLDEN_FRAME;
  else if (ref_frame_flag == VP9_ALT_FLAG)
    ref_frame = ALTREF_FRAME;

  return ref_frame == NO_REF_FRAME ? null
                                   : get_ref_frame_buffer(cpi, ref_frame);
}

    internal static int vp9_copy_reference_enc(VP9_COMP* cpi, VP9_REFFRAME ref_frame_flag, YV12_BUFFER_CONFIG* sd)
    {
  YV12_BUFFER_CONFIG* cfg = get_vp9_ref_frame_buffer(cpi, ref_frame_flag);
  if (cfg != null) {
    vpx_yv12_copy_frame_c(cfg, sd);
    return 0;
  } else {
    return -1;
  }
}

    internal static int vp9_set_reference_enc(VP9_COMP* cpi, VP9_REFFRAME ref_frame_flag, YV12_BUFFER_CONFIG* sd)
    {
  YV12_BUFFER_CONFIG* cfg = get_vp9_ref_frame_buffer(cpi, ref_frame_flag);
  if (cfg != null) {
    vpx_yv12_copy_frame_c(sd, cfg);
    return 0;
  } else {
    return -1;
  }
}

    internal static int vp9_update_entropy(VP9_COMP* cpi, int update)
    {
  cpi->ext_refresh_frame_context = update;
  cpi->ext_refresh_frame_context_pending = 1;
  return 0;
}

    internal static void vp9_scale_and_extend_frame_nonnormative(YV12_BUFFER_CONFIG* src, YV12_BUFFER_CONFIG* dst)
    {
  // TODO(dkovalev): replace YV12_BUFFER_CONFIG with vpx_image_t
  int i;
  uint8_t** srcs = stackalloc uint8_t*[3] { src->y_buffer, src->u_buffer, src->v_buffer };
  int* src_strides = stackalloc int[3] { src->y_stride, src->uv_stride, src->uv_stride };
  int* src_widths = stackalloc int[3] { src->y_crop_width, src->uv_crop_width, src->uv_crop_width };
  int* src_heights = stackalloc int[3] { src->y_crop_height, src->uv_crop_height, src->uv_crop_height };
  uint8_t** dsts = stackalloc uint8_t*[3] { dst->y_buffer, dst->u_buffer, dst->v_buffer };
  int* dst_strides = stackalloc int[3] { dst->y_stride, dst->uv_stride, dst->uv_stride };
  int* dst_widths = stackalloc int[3] { dst->y_crop_width, dst->uv_crop_width, dst->uv_crop_width };
  int* dst_heights = stackalloc int[3] { dst->y_crop_height, dst->uv_crop_height, dst->uv_crop_height };

  for (i = 0; i < MAX_MB_PLANE; ++i) {
    vp9_resize_plane(srcs[i], src_heights[i], src_widths[i], src_strides[i],
                     dsts[i], dst_heights[i], dst_widths[i], dst_strides[i]);
  }
  vpx_extend_frame_borders_c(dst);
}

    private static void update_ref_frames(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  BufferPool* pool = cm->buffer_pool;
  GF_GROUP* gf_group = &cpi->twopass.gf_group;

  if (((cpi->ext_ratectrl.ready) != 0) &&
      (cpi->ext_ratectrl.funcs.rc_type & VPX_RC_GOP) != 0 &&
      cpi->ext_ratectrl.funcs.get_gop_decision != null) {
    int this_gf_index = gf_group->index;
    int update_ref_idx = gf_group->update_ref_idx[this_gf_index];
    if (gf_group->update_type[this_gf_index] == KF_UPDATE) {
      ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[0], cm->new_fb_idx);
      ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[1], cm->new_fb_idx);
      ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[2], cm->new_fb_idx);
    } else if (update_ref_idx != INVALID_IDX) {
      ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs),
                 &cm->ref_frame_map[gf_group->update_ref_idx[this_gf_index]],
                 cm->new_fb_idx);
    }

    int next_gf_index = gf_group->index + 1;

    // Overlay frame should ideally look at the colocated ref frame from rc lib.
    // Here temporarily just don't update the indices.
    if (next_gf_index < gf_group->gf_group_size) {
      cpi->lst_fb_idx = gf_group->ext_rc_ref[next_gf_index].last_index;
      cpi->gld_fb_idx = gf_group->ext_rc_ref[next_gf_index].golden_index;
      cpi->alt_fb_idx = gf_group->ext_rc_ref[next_gf_index].altref_index;
    }

    return;
  }

  if ((cpi->rc.show_arf_as_gld) != 0) {
    int tmp = cpi->alt_fb_idx;
    cpi->alt_fb_idx = cpi->gld_fb_idx;
    cpi->gld_fb_idx = tmp;
  } else if ((cm->show_existing_frame) != 0) {
    // Pop ARF.
    cpi->lst_fb_idx = cpi->alt_fb_idx;
    cpi->alt_fb_idx =
        stack_pop(gf_group->arf_index_stack, gf_group->stack_size);
    --gf_group->stack_size;
  }

  // At this point the new frame has been encoded.
  // If any buffer copy / swapping is signaled it should be done here.
  if (cm->frame_type == KEY_FRAME) {
    ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[cpi->gld_fb_idx],
               cm->new_fb_idx);
    ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[cpi->alt_fb_idx],
               cm->new_fb_idx);
  } else if ((vp9_preserve_existing_gf(cpi)) != 0) {
    // We have decided to preserve the previously existing golden frame as our
    // new ARF frame. However, in the short term in function
    // vp9_get_refresh_mask() we left it in the GF slot and, if
    // we're updating the GF with the current decoded frame, we save it to the
    // ARF slot instead.
    // We now have to update the ARF with the current frame and swap gld_fb_idx
    // and alt_fb_idx so that, overall, we've stored the old GF in the new ARF
    // slot and, if we're updating the GF, the current frame becomes the new GF.
    int tmp;

    ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[cpi->alt_fb_idx],
               cm->new_fb_idx);

    tmp = cpi->alt_fb_idx;
    cpi->alt_fb_idx = cpi->gld_fb_idx;
    cpi->gld_fb_idx = tmp;
  } else { /* For non key/golden frames */
    if ((cpi->refresh_alt_ref_frame) != 0) {
      int arf_idx = gf_group->top_arf_idx;

      // Push new ARF into stack.
      stack_push(gf_group->arf_index_stack, cpi->alt_fb_idx,
                 gf_group->stack_size);
      ++gf_group->stack_size;

      Debug.Assert(arf_idx < REF_FRAMES);

      ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[arf_idx], cm->new_fb_idx);
      memcpy((void*)addr(ref cpi->interp_filter_selected[ALTREF_FRAME]),
             (void*)addr(ref cpi->interp_filter_selected[0]),
             (4 * sizeof(int)));

      cpi->alt_fb_idx = arf_idx;
    }

    if ((cpi->refresh_golden_frame) != 0) {
      ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[cpi->gld_fb_idx],
                 cm->new_fb_idx);
      if ((cpi->rc.is_src_frame_alt_ref) == 0)
        memcpy((void*)addr(ref cpi->interp_filter_selected[GOLDEN_FRAME]),
               (void*)addr(ref cpi->interp_filter_selected[0]),
               (4 * sizeof(int)));
      else
        memcpy((void*)addr(ref cpi->interp_filter_selected[GOLDEN_FRAME]),
               (void*)addr(ref cpi->interp_filter_selected[ALTREF_FRAME]),
               (4 * sizeof(int)));
    }
  }

  if ((cpi->refresh_last_frame) != 0) {
    ref_cnt_fb((RefCntBuffer*)&(pool->frame_bufs), &cm->ref_frame_map[cpi->lst_fb_idx],
               cm->new_fb_idx);
    if ((cpi->rc.is_src_frame_alt_ref) == 0)
      memcpy((void*)addr(ref cpi->interp_filter_selected[LAST_FRAME]),
             (void*)addr(ref cpi->interp_filter_selected[0]),
             (4 * sizeof(int)));
  }

  if (gf_group->update_type[gf_group->index] == MID_OVERLAY_UPDATE) {
    cpi->alt_fb_idx =
        stack_pop(gf_group->arf_index_stack, gf_group->stack_size);
    --gf_group->stack_size;
  }
}

    internal static void vp9_update_reference_frames(VP9_COMP* cpi)
    {
  update_ref_frames(cpi);

  if ((is_one_pass_svc(cpi)) != 0) vp9_svc_update_ref_frame(cpi);
}

    private static void loopfilter_frame(VP9_COMP* cpi, VP9_COMMON* cm)
    {
  MACROBLOCKD* xd = &cpi->td.mb.e_mbd;
  loopfilter* lf = &cm->lf;
  int is_reference_frame = ((cm->frame_type == KEY_FRAME || ((cpi->refresh_last_frame) != 0) ||
       ((cpi->refresh_golden_frame) != 0) || ((cpi->refresh_alt_ref_frame) != 0)) ? 1 : 0);
  if (((cpi->use_svc) != 0) &&
      cpi->svc.temporal_layering_mode == VP9E_TEMPORAL_LAYERING_MODE_BYPASS)
    is_reference_frame = (((cpi->svc.non_reference_frame) == 0) ? 1 : 0);

  // Skip loop filter in show_existing_frame mode.
  if ((cm->show_existing_frame) != 0) {
    lf->filter_level = 0;
    return;
  }

  if (cpi->loopfilter_ctrl == NO_LOOPFILTER ||
      ((is_reference_frame == 0) && cpi->loopfilter_ctrl == LOOPFILTER_REFERENCE)) {
    lf->filter_level = 0;
    vpx_extend_frame_inner_borders_c(cm->frame_to_show);
    return;
  }

  if ((xd->lossless) != 0) {
    lf->filter_level = 0;
    lf->last_filt_level = 0;
  } else {

    ;

    if ((cpi->rc.is_src_frame_alt_ref) == 0) {
      if ((cpi->common.frame_type == KEY_FRAME) &&
          ((cpi->rc.this_key_frame_forced) == 0)) {
        lf->last_filt_level = 0;
      }
      vp9_pick_filter_level(cpi->Source, cpi, cpi->sf.lpf_pick);
      lf->last_filt_level = lf->filter_level;
    } else {
      lf->filter_level = 0;
    }

  }

  if (lf->filter_level > 0 && (is_reference_frame != 0)) {
    if (worker_threads.defer_loop_filter(cpi, xd) != 0) return;
    vp9_build_mask_frame(cm, lf->filter_level, 0);

    if (cpi->num_workers > 1)
      vp9_loop_filter_frame_mt(cm->frame_to_show, cm, (macroblockd_plane*)&(xd->plane),
                               lf->filter_level, 0, 0, cpi->workers,
                               cpi->num_workers, &cpi->lf_row_sync);
    else
      vp9_loop_filter_frame(cm->frame_to_show, cm, xd, lf->filter_level, 0, 0);
  }

  vpx_extend_frame_inner_borders_c(cm->frame_to_show);
}

    internal static void vp9_scale_references(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  MV_REFERENCE_FRAME ref_frame;
  VP9_REFFRAME* ref_mask = stackalloc VP9_REFFRAME[3] { VP9_LAST_FLAG, VP9_GOLD_FLAG, VP9_ALT_FLAG };

  for (ref_frame = LAST_FRAME; ref_frame <= ALTREF_FRAME; ++ref_frame) {
    // Need to convert from VP9_REFFRAME to index into ref_mask (subtract 1).
    if ((cpi->ref_frame_flags & ref_mask[ref_frame - 1]) != 0) {
      BufferPool* pool = cm->buffer_pool;
      YV12_BUFFER_CONFIG* @ref = get_ref_frame_buffer(cpi, ref_frame);

      if (@ref == null) {
        cpi->scaled_ref_idx[ref_frame - 1] = INVALID_IDX;
        continue;
      }

      if (@ref->y_crop_width != cm->width || @ref->y_crop_height != cm->height) {
        RefCntBuffer* new_fb_ptr = null;
        int force_scaling = 0;
        int new_fb = cpi->scaled_ref_idx[ref_frame - 1];
        if (new_fb == INVALID_IDX) {
          new_fb = get_free_fb(cm);
          force_scaling = 1;
        }
        if (new_fb == INVALID_IDX) return;
        new_fb_ptr = addr(ref pool->frame_bufs[new_fb]);
        if ((force_scaling != 0) || new_fb_ptr->buf.y_crop_width != cm->width ||
            new_fb_ptr->buf.y_crop_height != cm->height) {
          if ((vpx_realloc_frame_buffer(&new_fb_ptr->buf, cm->width, cm->height,
                                       cm->subsampling_x, cm->subsampling_y,
                                       VP9_ENC_BORDER_IN_PIXELS,
                                       cm->byte_alignment, null, null, null)) != 0)
            vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                               "Failed to allocate frame buffer");
          vp9_scale_and_extend_frame_c(@ref, &new_fb_ptr->buf, EIGHTTAP, 0);
          cpi->scaled_ref_idx[ref_frame - 1] = new_fb;
          alloc_frame_mvs(cm, new_fb);
        }
      } else {
        int buf_idx;
        RefCntBuffer* buf = null;
        if (cpi->oxcf.pass == 0 && ((cpi->use_svc) == 0)) {
          // Check for release of scaled reference.
          buf_idx = cpi->scaled_ref_idx[ref_frame - 1];
          if (buf_idx != INVALID_IDX) {
            buf = addr(ref pool->frame_bufs[buf_idx]);
            --buf->ref_count;
            cpi->scaled_ref_idx[ref_frame - 1] = INVALID_IDX;
          }
        }
        buf_idx = get_ref_frame_buf_idx(cpi, ref_frame);
        buf = addr(ref pool->frame_bufs[buf_idx]);
        buf->buf.y_crop_width = @ref->y_crop_width;
        buf->buf.y_crop_height = @ref->y_crop_height;
        cpi->scaled_ref_idx[ref_frame - 1] = buf_idx;
        ++buf->ref_count;
      }
    } else {
      if (cpi->oxcf.pass != 0 || ((cpi->use_svc) != 0))
        cpi->scaled_ref_idx[ref_frame - 1] = INVALID_IDX;
    }
  }
}

    private static void release_scaled_references(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int i;
  if (cpi->oxcf.pass == 0 && ((cpi->use_svc) == 0)) {
    // Only release scaled references under certain conditions:
    // if reference will be updated, or if scaled reference has same resolution.
    int* refresh = stackalloc int[3];
    refresh[0] = ((cpi->refresh_last_frame) != 0) ? 1 : 0;
    refresh[1] = ((cpi->refresh_golden_frame) != 0) ? 1 : 0;
    refresh[2] = ((cpi->refresh_alt_ref_frame) != 0) ? 1 : 0;
    for (i = LAST_FRAME; i <= ALTREF_FRAME; ++i) {
      int idx = cpi->scaled_ref_idx[i - 1];
      if (idx != INVALID_IDX) {
        RefCntBuffer* buf = addr(ref cm->buffer_pool->frame_bufs[idx]);
        YV12_BUFFER_CONFIG* @ref = get_ref_frame_buffer(cpi, (sbyte)i);
        if ((refresh[i - 1] != 0) || (buf->buf.y_crop_width == @ref->y_crop_width &&
                               buf->buf.y_crop_height == @ref->y_crop_height)) {
          --buf->ref_count;
          cpi->scaled_ref_idx[i - 1] = INVALID_IDX;
        }
      }
    }
  } else {
    for (i = 0; i < REFS_PER_FRAME; ++i) {
      int idx = cpi->scaled_ref_idx[i];
      if (idx != INVALID_IDX) {
        RefCntBuffer* buf = addr(ref cm->buffer_pool->frame_bufs[idx]);
        --buf->ref_count;
        cpi->scaled_ref_idx[i] = INVALID_IDX;
      }
    }
  }
}

    private static void full_to_model_count(uint* model_count, uint* full_count)
    {
  int n;
  model_count[ZERO_TOKEN] = full_count[ZERO_TOKEN];
  model_count[ONE_TOKEN] = full_count[ONE_TOKEN];
  model_count[TWO_TOKEN] = full_count[TWO_TOKEN];
  for (n = THREE_TOKEN; n < EOB_TOKEN; ++n)
    model_count[TWO_TOKEN] += full_count[n];
  model_count[EOB_MODEL_TOKEN] = full_count[EOB_TOKEN];
}

    private static void full_to_model_counts(vp9_coeff_count_model* model_count, vp9_coeff_count* full_count)
    {
  int i; int j; int k; int l;

  for (i = 0; i < PLANE_TYPES; ++i)
    for (j = 0; j < REF_TYPES; ++j)
      for (k = 0; k < COEF_BANDS; ++k)
        for (l = 0; l < ((k) == 0 ? 3 : COEFF_CONTEXTS); ++l)
          full_to_model_count((uint*)addr(ref model_count[i][j][k][l]), (uint*)addr(ref full_count[i][j][k][l]));
}

    private static void set_mv_search_params(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  uint max_mv_def = (uint)(VPXMIN(cm->width, cm->height));

  // Default based on max resolution.
  cpi->mv_step_param = vp9_init_search_range((int)max_mv_def);

  if ((cpi->sf.mv.auto_mv_step_size) != 0) {
    if ((frame_is_intra_only(cm)) != 0) {
      // Initialize max_mv_magnitude for use in the first INTER frame
      // after a key/intra-only frame.
      cpi->max_mv_magnitude = max_mv_def;
    } else {
      if ((cm->show_frame) != 0) {
        // Allow mv_steps to correspond to twice the max mv magnitude found
        // in the previous frame, capped by the default max_mv_magnitude based
        // on resolution.
        cpi->mv_step_param = vp9_init_search_range(
            (int)(VPXMIN(max_mv_def, 2 * cpi->max_mv_magnitude)));
      }
      cpi->max_mv_magnitude = 0;
    }
  }
}

    private static void set_size_independent_vars(VP9_COMP* cpi)
    {
  vp9_set_speed_features_framesize_independent(cpi, cpi->oxcf.speed);
  vp9_set_rd_speed_thresholds(cpi);
  vp9_set_rd_speed_thresholds_sub8x8(cpi);
  cpi->common.interp_filter = cpi->sf.default_interp_filter;
}

    private static void set_size_dependent_vars(VP9_COMP* cpi, int* q, int* bottom_index, int* top_index)
    {
  VP9_COMMON* cm = &cpi->common;

  // Setup variables that depend on the dimensions of the frame.
  vp9_set_speed_features_framesize_dependent(cpi, cpi->oxcf.speed);

  // Decide q and q bounds.
  *q = vp9_rc_pick_q_and_bounds(cpi, bottom_index, top_index);

  if (cpi->oxcf.rc_mode == VPX_CBR && ((cpi->rc.force_max_q) != 0)) {
    *q = cpi->rc.worst_quality;
    cpi->rc.force_max_q = 0;
  }

  if ((cpi->use_svc) != 0) {
    cpi->svc.base_qindex[cpi->svc.spatial_layer_id] = *q;
  }

  if ((frame_is_intra_only(cm)) == 0) {
    vp9_set_high_precision_mv(cpi, (((*q) < HIGH_PRECISION_MV_QTHRESH) ? 1 : 0));
  }

}

    private static void init_motion_estimation(VP9_COMP* cpi)
    {
  int y_stride = cpi->scaled_source.y_stride;

  if (cpi->sf.mv.search_method == NSTEP) {
    vp9_init3smotion_compensation(&cpi->ss_cfg, y_stride);
  } else if (cpi->sf.mv.search_method == DIAMOND) {
    vp9_init_dsmotion_compensation(&cpi->ss_cfg, y_stride);
  }
}

    private static void set_frame_size(VP9_COMP* cpi)
    {
  int ref_frame;
  VP9_COMMON* cm = &cpi->common;
  VP9EncoderConfig* oxcf = &cpi->oxcf;
  MACROBLOCKD* xd = &cpi->td.mb.e_mbd;

  if (oxcf->pass == 0 && oxcf->rc_mode == VPX_CBR &&
      oxcf->resize_mode == RESIZE_DYNAMIC && cpi->resize_pending != 0) {
    // For SVC scaled width/height will have been set (svc->resize_set=1)
    // in get_svc_params based on the layer width/height.
    if (((cpi->use_svc) == 0) || ((cpi->svc.resize_set) == 0)) {
      oxcf->scaled_frame_width =
          (oxcf->width * cpi->resize_scale_num) / cpi->resize_scale_den;
      oxcf->scaled_frame_height =
          (oxcf->height * cpi->resize_scale_num) / cpi->resize_scale_den;
      // There has been a change in frame size.
      vp9_set_size_literal(cpi, (uint)(oxcf->scaled_frame_width),
                           (uint)(oxcf->scaled_frame_height));
    }

    // TODO(agrange) Scale cpi->max_mv_magnitude if frame-size has changed.
    set_mv_search_params(cpi);

    vp9_noise_estimate_init(&cpi->noise_estimate, cm->width, cm->height);
  }

  if ((oxcf->pass == 2) && ((cpi->use_svc) == 0)) {
    vp9_set_target_rate(cpi);
  }

  alloc_frame_mvs(cm, cm->new_fb_idx);

  // Reset the frame pointers to the current frame size.
  if ((vpx_realloc_frame_buffer(get_frame_new_buffer(cm), cm->width, cm->height,
                               cm->subsampling_x, cm->subsampling_y,
                               VP9_ENC_BORDER_IN_PIXELS, cm->byte_alignment,
                               null, null, null)) != 0)
    vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                       "Failed to allocate frame buffer");

  alloc_util_frame_buffers(cpi);
  init_motion_estimation(cpi);

  int has_valid_ref_frame = 0;
  for (ref_frame = LAST_FRAME; ref_frame <= ALTREF_FRAME; ++ref_frame) {
    RefBuffer* ref_buf = addr(ref cm->frame_refs[ref_frame - 1]);
    int buf_idx = get_ref_frame_buf_idx(cpi, ref_frame);

    ref_buf->idx = buf_idx;

    if (buf_idx != INVALID_IDX) {
      YV12_BUFFER_CONFIG* buf = addr(ref cm->buffer_pool->frame_bufs[buf_idx].buf);
      ref_buf->buf = buf;
      vp9_setup_scale_factors_for_frame(&ref_buf->sf, buf->y_crop_width,
                                        buf->y_crop_height, cm->width,
                                        cm->height);
      has_valid_ref_frame |= vp9_is_valid_scale(&ref_buf->sf);
      if ((vp9_is_scaled(&ref_buf->sf)) != 0) vpx_extend_frame_borders_c(buf);
    } else {
      ref_buf->buf = null;
    }
  }
  if (((frame_is_intra_only(cm)) == 0) && (has_valid_ref_frame == 0)) {
    vpx_internal_error(
        &cm->error, VPX_CODEC_ERROR,
        "Can't find at least one reference frame with valid size");
  }

  set_ref_ptrs(cm, xd, LAST_FRAME, LAST_FRAME);
}

    private static void save_encode_params(VP9_COMP* cpi)
    {
  int tile_idx;
  int i; int j;
  TileDataEnc* tile_data;
  RD_OPT* rd_opt = &cpi->rd;
  for (i = 0; i < MAX_REF_FRAMES; i++) {
    for (j = 0; j < REFERENCE_MODES; j++)
      rd_opt->prediction_type_threshes_prev[i][j] =
          rd_opt->prediction_type_threshes[i][j];

    for (j = 0; j < SWITCHABLE_FILTER_CONTEXTS; j++)
      rd_opt->filter_threshes_prev[i][j] = rd_opt->filter_threshes[i][j];
  }

  for (tile_idx = 0; tile_idx < cpi->allocated_tiles; tile_idx++) {
    Debug.Assert((cpi->tile_data) != null);
    tile_data = &cpi->tile_data[tile_idx];
    do {                                   
    Debug.Assert((390 * sizeof(int)) == (390 * sizeof(int))); 
    memcpy((void*)&(tile_data->thresh_freq_fact_prev),  (void*)&(tile_data->thresh_freq_fact), (390 * sizeof(int)));      
  } while (0 != 0);
  }
}

    private static void set_raw_source_frame(VP9_COMP* cpi)
    {
  cpi->raw_source_frame = cpi->Source;
}

    private static YV12_BUFFER_CONFIG* svc_twostage_scale(VP9_COMMON* cm, YV12_BUFFER_CONFIG* unscaled, YV12_BUFFER_CONFIG* scaled, YV12_BUFFER_CONFIG* scaled_temp, INTERP_FILTER filter_type, int phase_scaler, INTERP_FILTER filter_type2, int phase_scaler2)
    {
  if (cm->mi_cols * MI_SIZE != unscaled->y_width ||
      cm->mi_rows * MI_SIZE != unscaled->y_height) {
    vp9_scale_and_extend_frame_c(unscaled, scaled_temp, filter_type2,
                               phase_scaler2);
    vp9_scale_and_extend_frame_c(scaled_temp, scaled, filter_type, phase_scaler);
    return scaled;
  } else {
    return unscaled;
  }
}

    private static int encode_without_recode_loop(VP9_COMP* cpi, size_t* size, uint8_t* dest, size_t dest_size)
    {
  VP9_COMMON* cm = &cpi->common;
  SVC* svc = &cpi->svc;
  int q = 0; int bottom_index = 0; int top_index = 0;
  int no_drop_scene_change = 0;
  INTERP_FILTER filter_scaler = (byte)(((is_one_pass_svc(cpi)) != 0)
          ? svc->downsample_filter_type[svc->spatial_layer_id]
          : EIGHTTAP);
  int phase_scaler = ((is_one_pass_svc(cpi)) != 0)
          ? svc->downsample_filter_phase[svc->spatial_layer_id]
          : 0;

  if ((cm->show_existing_frame) != 0) {
    cpi->rc.this_frame_target = 0;
    if ((is_psnr_calc_enabled(cpi)) != 0) set_raw_source_frame(cpi);
    return 1;
  }

  svc->time_stamp_prev[svc->spatial_layer_id] = svc->time_stamp_superframe;

  // Flag to check if its valid to compute the source sad (used for
  // scene detection and for superblock content state in CBR mode).
  // The flag may get reset below based on SVC or resizing state.
  cpi->compute_source_sad_onepass = ((cpi->oxcf.mode == REALTIME) ? 1 : 0);

  ;

  set_frame_size(cpi);

  if (((is_one_pass_svc(cpi)) != 0) &&
      cpi->un_scaled_source->y_width == cm->width << 2 &&
      cpi->un_scaled_source->y_height == cm->height << 2 &&
      svc->scaled_temp.y_width == cm->width << 1 &&
      svc->scaled_temp.y_height == cm->height << 1) {
    // For svc, if it is a 1/4x1/4 downscaling, do a two-stage scaling to take
    // advantage of the 1:2 optimized scaler. In the process, the 1/2x1/2
    // result will be saved in scaled_temp and might be used later.
    INTERP_FILTER filter_scaler2 = svc->downsample_filter_type[1];
    int phase_scaler2 = svc->downsample_filter_phase[1];
    cpi->Source = svc_twostage_scale(
        cm, cpi->un_scaled_source, &cpi->scaled_source, &svc->scaled_temp,
        filter_scaler, phase_scaler, filter_scaler2, phase_scaler2);
    svc->scaled_one_half = 1;
  } else if (((is_one_pass_svc(cpi)) != 0) &&
             cpi->un_scaled_source->y_width == cm->width << 1 &&
             cpi->un_scaled_source->y_height == cm->height << 1 &&
             ((svc->scaled_one_half) != 0)) {
    // If the spatial layer is 1/2x1/2 and the scaling is already done in the
    // two-stage scaling, use the result directly.
    cpi->Source = &svc->scaled_temp;
    svc->scaled_one_half = 0;
  } else {
    cpi->Source = vp9_scale_if_required(
        cm, cpi->un_scaled_source, &cpi->scaled_source, ((cpi->oxcf.pass == 0) ? 1 : 0),
        filter_scaler, phase_scaler);
  }
  // Unfiltered raw source used in metrics calculation if the source
  // has been filtered.
  if ((is_psnr_calc_enabled(cpi)) != 0) {
    cpi->raw_source_frame = cpi->Source;
  }

  if ((((cpi->use_svc) != 0) &&
       (svc->spatial_layer_id < svc->number_spatial_layers - 1 ||
        svc->temporal_layer_id < svc->number_temporal_layers - 1 ||
        svc->current_superframe < 1)) ||
      ((cpi->resize_pending) != 0) || ((cpi->resize_state) != 0) || ((cpi->external_resize) != 0) ||
      cpi->resize_state != ORIG) {
    cpi->compute_source_sad_onepass = 0;
    if (cpi->content_state_sb_fd != null)
      memset(cpi->content_state_sb_fd, 0,
             (cm->mi_stride >> 3) * ((cm->mi_rows >> 3) + 1) *
                 sizeof(uint8_t));
  }

  // Avoid scaling last_source unless its needed.
  // Last source is needed if avg_source_sad() is used, or if
  // partition_search_type == SOURCE_VAR_BASED_PARTITION, or if noise
  // estimation is enabled.
  if (cpi->unscaled_last_source != null &&
      (cpi->oxcf.content == VP9E_CONTENT_SCREEN ||
       (cpi->oxcf.pass == 0 && cpi->oxcf.rc_mode == VPX_VBR &&
        cpi->oxcf.mode == REALTIME && cpi->oxcf.speed >= 5) ||
       cpi->sf.partition_search_type == SOURCE_VAR_BASED_PARTITION ||
       (((cpi->noise_estimate.enabled) != 0) && ((cpi->oxcf.noise_sensitivity) == 0)) ||
       ((cpi->compute_source_sad_onepass) != 0)))
    cpi->Last_Source = vp9_scale_if_required(
        cm, cpi->unscaled_last_source, &cpi->scaled_last_source,
        ((cpi->oxcf.pass == 0) ? 1 : 0), EIGHTTAP, 0);

  if (cpi->Last_Source == null ||
      cpi->Last_Source->y_width != cpi->Source->y_width ||
      cpi->Last_Source->y_height != cpi->Source->y_height)
    cpi->compute_source_sad_onepass = 0;

  if (((frame_is_intra_only(cm)) != 0) || cpi->resize_pending != 0) {
    memset(cpi->consec_zero_mv, 0,
           cm->mi_rows * cm->mi_cols * sizeof(uint8_t));
  }

  // Scene detection is always used for VBR mode or screen-content case.
  // For other cases (e.g., CBR mode) use it for 5 <= speed.
  cpi->rc.high_source_sad = 0;
  cpi->rc.hybrid_intra_scene_change = 0;
  cpi->rc.re_encode_maxq_scene_change = 0;
  if (((cm->show_frame) != 0) && cpi->oxcf.mode == REALTIME &&
      ((cpi->disable_scene_detection_rtc_ratectrl) == 0) &&
      (cpi->oxcf.rc_mode == VPX_VBR ||
       cpi->oxcf.content == VP9E_CONTENT_SCREEN || cpi->oxcf.speed >= 5))
    vp9_scene_detection_onepass(cpi);

  if (svc->spatial_layer_id == svc->first_spatial_layer_to_encode) {
    svc->high_source_sad_superframe = cpi->rc.high_source_sad;
    svc->high_num_blocks_with_motion = cpi->rc.high_num_blocks_with_motion;
    // On scene change reset temporal layer pattern to TL0.
    // Note that if the base/lower spatial layers are skipped: instead of
    // inserting base layer here, we force max-q for the next superframe
    // with lower spatial layers: this is done in vp9_encodedframe_overshoot()
    // when max-q is decided for the current layer.
    // Only do this reset for bypass/flexible mode.
    if (((svc->high_source_sad_superframe) != 0) && svc->temporal_layer_id > 0 &&
        svc->temporal_layering_mode == VP9E_TEMPORAL_LAYERING_MODE_BYPASS) {
      // rc->high_source_sad will get reset so copy it to restore it.
      int tmp_high_source_sad = cpi->rc.high_source_sad;
      vp9_svc_reset_temporal_layers(cpi, ((cm->frame_type == KEY_FRAME) ? 1 : 0));
      cpi->rc.high_source_sad = tmp_high_source_sad;
    }
  }

  vp9_update_noise_estimate(cpi);

  // For 1 pass CBR, check if we are dropping this frame.
  // Never drop on key frame, if base layer is key for svc,
  // on scene change, or if superframe has layer sync.
  if ((((cpi->rc.high_source_sad) != 0) || ((svc->high_source_sad_superframe) != 0)) &&
      !(((cpi->rc.use_post_encode_drop) != 0) && ((svc->last_layer_dropped[0]) != 0)))
    no_drop_scene_change = 1;
  if (cpi->oxcf.pass == 0 && cpi->oxcf.rc_mode == VPX_CBR &&
      ((frame_is_intra_only(cm)) == 0) && (no_drop_scene_change == 0) &&
      ((svc->superframe_has_layer_sync) == 0) &&
      (((cpi->use_svc) == 0) ||
       ((svc->layer_context[svc->temporal_layer_id].is_key_frame) == 0))) {
    if ((vp9_rc_drop_frame(cpi)) != 0) return 0;
  }

  // For 1 pass SVC, only ZEROMV is allowed for spatial reference frame
  // when svc->force_zero_mode_spatial_ref = 1. Under those conditions we can
  // avoid this frame-level upsampling (for non intra_only frames).
  // For SVC single_layer mode, dynamic resize is allowed and we need to
  // scale references for this case.
  if (frame_is_intra_only(cm) == 0 &&
      ((((svc->single_layer_svc) != 0) && cpi->oxcf.resize_mode == RESIZE_DYNAMIC) ||
       !(((is_one_pass_svc(cpi)) != 0) && ((svc->force_zero_mode_spatial_ref) != 0)))) {
    vp9_scale_references(cpi);
  }

  set_size_independent_vars(cpi);
  set_size_dependent_vars(cpi, &q, &bottom_index, &top_index);

  // search method and step parameter might be changed in speed settings.
  init_motion_estimation(cpi);

  if ((cpi->sf.copy_partition_flag) != 0) alloc_copy_partition_data(cpi);

  if (((cpi->sf.svc_use_lowres_part) != 0) &&
      svc->spatial_layer_id == svc->number_spatial_layers - 2) {
    if (svc->prev_partition_svc == null) {
      { Debug.Assert((&cm->error)->setjmp != 0); svc->prev_partition_svc = (BLOCK_SIZE *)vpx_calloc(cm->mi_stride * cm->mi_rows, sizeof(BLOCK_SIZE)); if (svc->prev_partition_svc == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate svc->prev_partition_svc"); }
    }
  }

  // TODO(jianj): Look into issue of skin detection with high bitdepth.
  if (cm->bit_depth == 8 && cpi->oxcf.speed >= 5 && cpi->oxcf.pass == 0 &&
      cpi->oxcf.rc_mode == VPX_CBR &&
      cpi->oxcf.content != VP9E_CONTENT_SCREEN &&
      cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ) {
    cpi->use_skin_detection = 1;
  }

  // Enable post encode frame dropping for CBR on non key frame, when
  // ext_use_post_encode_drop is specified by user.
  cpi->rc.use_post_encode_drop = ((((cpi->rc.ext_use_post_encode_drop) != 0) &&
                                 cpi->oxcf.rc_mode == VPX_CBR &&
                                 cm->frame_type != KEY_FRAME) ? 1 : 0);

  vp9_set_quantizer(cpi, q, 0);
  vp9_set_variance_partition_thresholds(cpi, q, 0);

  setup_frame(cpi);

  suppress_active_map(cpi);

  if ((cpi->use_svc) != 0) {
    // On non-zero spatial layer, check for disabling inter-layer
    // prediction.
    if (svc->spatial_layer_id > 0) vp9_svc_constrain_inter_layer_pred(cpi);
    vp9_svc_assert_constraints_pattern(cpi);
  }

  if ((cpi->rc.last_post_encode_dropped_scene_change) != 0) {
    cpi->rc.high_source_sad = 1;
    svc->high_source_sad_superframe = 1;
    // For now disable use_source_sad since Last_Source will not be the previous
    // encoded but the dropped one.
    cpi->sf.use_source_sad = 0;
    cpi->rc.last_post_encode_dropped_scene_change = 0;
  }
  // Check if this high_source_sad (scene/slide change) frame should be
  // encoded at high/max QP, and if so, set the q and adjust some rate
  // control parameters.
  if (cpi->sf.overshoot_detection_cbr_rt == FAST_DETECTION_MAXQ &&
      (((cpi->rc.high_source_sad) != 0) ||
       (((cpi->use_svc) != 0) && ((svc->high_source_sad_superframe) != 0)))) {
    if ((vp9_encodedframe_overshoot(cpi, -1, &q)) != 0) {
      vp9_set_quantizer(cpi, q, 0);
      vp9_set_variance_partition_thresholds(cpi, q, 0);
    }
  }

    // If ROI is enabled and skip feature is used for segmentation, apply cyclic
    // refresh but not apply ROI for skip for the first 20 frames (defined by
    // FRAMES_NO_SKIPPING_AFTER_KEY) after key frame to improve quality.
    if (((cpi->roi.enabled) != 0) && ((frame_is_intra_only(cm)) == 0)) {
      if ((cpi->roi.skip[BACKGROUND_SEG_SKIP_ID]) != 0) {
        if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ)
          vp9_cyclic_refresh_setup(cpi);
        if (cpi->rc.frames_since_key > FRAMES_NO_SKIPPING_AFTER_KEY)
          apply_roi_map(cpi);
      } else {
        apply_roi_map(cpi);
      }
    } else if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ) {
      vp9_cyclic_refresh_setup(cpi);
    }

  apply_active_map(cpi);

  vp9_encode_frame(cpi);

  // Check if we should re-encode this frame at high Q because of high
  // overshoot based on the encoded frame size. Only for frames where
  // high temporal-source SAD is detected.
  // For SVC: all spatial layers are checked for re-encoding.
  if (cpi->sf.overshoot_detection_cbr_rt == RE_ENCODE_MAXQ &&
      (((cpi->rc.high_source_sad) != 0) ||
       (((cpi->use_svc) != 0) && ((svc->high_source_sad_superframe) != 0)))) {
    int frame_size = 0;
    // Get an estimate of the encoded frame size.
    save_coding_context(cpi);
    vp9_pack_bitstream(cpi, dest, dest_size, size);
    restore_coding_context(cpi);
    frame_size = (int)(*size) << 3;
    // Check if encoded frame will overshoot too much, and if so, set the q and
    // adjust some rate control parameters, and return to re-encode the frame.
    if ((vp9_encodedframe_overshoot(cpi, frame_size, &q)) != 0) {
      ;
      vp9_set_quantizer(cpi, q, 0);
      vp9_set_variance_partition_thresholds(cpi, q, 0);
      suppress_active_map(cpi);
      // Turn-off cyclic refresh for re-encoded frame.
      if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ) {
        CYCLIC_REFRESH* cr = cpi->cyclic_refresh;
        byte* seg_map = cpi->segmentation_map;
        memset(seg_map, 0, cm->mi_rows * cm->mi_cols);
        memset(cr->last_coded_q_map, MAXQ,
               cm->mi_rows * cm->mi_cols * sizeof(uint8_t));
        cr->sb_index = 0;
        vp9_disable_segmentation(&cm->seg);
      }
      apply_active_map(cpi);
      vp9_encode_frame(cpi);
    }
  }

  // Update some stats from cyclic refresh, and check for golden frame update.
  if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ && ((cm->seg.enabled) != 0) &&
      ((frame_is_intra_only(cm)) == 0) && ((cpi->cyclic_refresh->content_mode) != 0))
    vp9_cyclic_refresh_postencode(cpi);

  // Update the skip mb flag probabilities based on the distribution
  // seen in the last encoder iteration.
  // update_base_skip_probs(cpi);
  ;
  return 1;
}

    private static int get_ref_frame_flags(VP9_COMP* cpi)
    {
  int* map = cpi->common.ref_frame_map;
  int gold_is_last = ((map[cpi->gld_fb_idx] == map[cpi->lst_fb_idx]) ? 1 : 0);
  int alt_is_last = ((map[cpi->alt_fb_idx] == map[cpi->lst_fb_idx]) ? 1 : 0);
  int gold_is_alt = ((map[cpi->gld_fb_idx] == map[cpi->alt_fb_idx]) ? 1 : 0);
  int flags = VP9_ALT_FLAG | VP9_GOLD_FLAG | VP9_LAST_FLAG;

  if (gold_is_last != 0) flags &= ~VP9_GOLD_FLAG;

  if (cpi->rc.frames_till_gf_update_due == INT_MAX &&
      (cpi->svc.number_temporal_layers == 1 &&
       cpi->svc.number_spatial_layers == 1))
    flags &= ~VP9_GOLD_FLAG;

  if (alt_is_last != 0) flags &= ~VP9_ALT_FLAG;

  if (gold_is_alt != 0) flags &= ~VP9_ALT_FLAG;

  return flags;
}

    private static void set_ext_overrides(VP9_COMP* cpi)
    {
  // Overrides the defaults with the externally supplied values with
  // vp9_update_reference() and vp9_update_entropy() calls
  // Note: The overrides are valid only for the next frame passed
  // to encode_frame_to_data_rate() function
  if ((cpi->ext_refresh_frame_context_pending) != 0) {
    cpi->common.refresh_frame_context = cpi->ext_refresh_frame_context;
    cpi->ext_refresh_frame_context_pending = 0;
  }
  if ((cpi->ext_refresh_frame_flags_pending) != 0) {
    cpi->refresh_last_frame = cpi->ext_refresh_last_frame;
    cpi->refresh_golden_frame = cpi->ext_refresh_golden_frame;
    cpi->refresh_alt_ref_frame = cpi->ext_refresh_alt_ref_frame;
  }
}

    internal static YV12_BUFFER_CONFIG* vp9_scale_if_required(VP9_COMMON* cm, YV12_BUFFER_CONFIG* unscaled, YV12_BUFFER_CONFIG* scaled, int use_normative_scaler, INTERP_FILTER filter_type, int phase_scaler)
    {
  if (cm->mi_cols * MI_SIZE != unscaled->y_width ||
      cm->mi_rows * MI_SIZE != unscaled->y_height) {
    if ((use_normative_scaler != 0) && unscaled->y_width <= (scaled->y_width << 1) &&
        unscaled->y_height <= (scaled->y_height << 1))
      vp9_scale_and_extend_frame_c(unscaled, scaled, filter_type, phase_scaler);
    else
      vp9_scale_and_extend_frame_nonnormative(unscaled, scaled);
    return scaled;
  } else {
    return unscaled;
  }
}

    private static void set_ref_sign_bias(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  RefCntBuffer* ref_buffer = get_ref_cnt_buffer(cm, cm->new_fb_idx);
  int cur_frame_index = ref_buffer->frame_index;
  MV_REFERENCE_FRAME ref_frame;

  for (ref_frame = LAST_FRAME; ref_frame < MAX_REF_FRAMES; ++ref_frame) {
    int buf_idx = get_ref_frame_buf_idx(cpi, ref_frame);
    RefCntBuffer* ref_cnt_buf = get_ref_cnt_buffer(&cpi->common, buf_idx);
    if (ref_cnt_buf != null) {
      cm->ref_frame_sign_bias[ref_frame] =
          ((cur_frame_index < ref_cnt_buf->frame_index) ? 1 : 0);
    }
  }
}

    private static int setup_interp_filter_search_mask(VP9_COMP* cpi)
    {
  INTERP_FILTER ifilter;
  int* ref_total = stackalloc int[MAX_REF_FRAMES]; memset(ref_total, 0, 4 * sizeof(int));
  MV_REFERENCE_FRAME @ref;
  int mask = 0;
  if (cpi->common.last_frame_type == KEY_FRAME || ((cpi->refresh_alt_ref_frame) != 0))
    return mask;
  for (@ref = LAST_FRAME; @ref <= ALTREF_FRAME; ++@ref)
    for (ifilter = EIGHTTAP; ifilter <= EIGHTTAP_SHARP; ++ifilter)
      ref_total[@ref] += cpi->interp_filter_selected[@ref][ifilter];

  for (ifilter = EIGHTTAP; ifilter <= EIGHTTAP_SHARP; ++ifilter) {
    if (((ref_total[LAST_FRAME] != 0) &&
         cpi->interp_filter_selected[LAST_FRAME][ifilter] == 0) &&
        (ref_total[GOLDEN_FRAME] == 0 ||
         cpi->interp_filter_selected[GOLDEN_FRAME][ifilter] * 50 <
             ref_total[GOLDEN_FRAME]) &&
        (ref_total[ALTREF_FRAME] == 0 ||
         cpi->interp_filter_selected[ALTREF_FRAME][ifilter] * 50 <
             ref_total[ALTREF_FRAME]))
      mask |= 1 << ifilter;
  }
  return mask;
}

    private static void set_frame_index(VP9_COMP* cpi, VP9_COMMON* cm)
    {
  RefCntBuffer* ref_buffer = get_ref_cnt_buffer(cm, cm->new_fb_idx);

  if (ref_buffer != null) {
    GF_GROUP* gf_group = &cpi->twopass.gf_group;
    ref_buffer->frame_index =
        (int)(cm->current_video_frame + gf_group->arf_src_offset[gf_group->index]);
    ref_buffer->frame_coding_index = cm->current_frame_coding_index;
  }
}

    private static void set_mb_ssim_rdmult_scaling(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  ThreadData* td = &cpi->td;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  uint8_t* y_buffer = cpi->Source->y_buffer;
  int y_stride = cpi->Source->y_stride;
  int block_size = BLOCK_16X16;

  int num_8x8_w = num_8x8_blocks_wide_lookup[block_size];
  int num_8x8_h = num_8x8_blocks_high_lookup[block_size];
  int num_cols = (cm->mi_cols + num_8x8_w - 1) / num_8x8_w;
  int num_rows = (cm->mi_rows + num_8x8_h - 1) / num_8x8_h;
  double log_sum = 0.0;
  int row; int col;

  // Loop through each 64x64 block.
  for (row = 0; row < num_rows; ++row) {
    for (col = 0; col < num_cols; ++col) {
      int mi_row; int mi_col;
      double var = 0.0; double num_of_var = 0.0;
      int index = row * num_cols + col;

      for (mi_row = row * num_8x8_h;
           mi_row < cm->mi_rows && mi_row < (row + 1) * num_8x8_h; ++mi_row) {
        for (mi_col = col * num_8x8_w;
             mi_col < cm->mi_cols && mi_col < (col + 1) * num_8x8_w; ++mi_col) {
          buf_2d buf;
          int row_offset_y = mi_row << 3;
          int col_offset_y = mi_col << 3;

          buf.buf = y_buffer + row_offset_y * y_stride + col_offset_y;
          buf.stride = y_stride;

          // In order to make SSIM_VAR_SCALE in a same scale for both 8 bit
          // and high bit videos, the variance needs to be divided by 2.0 or
          // 64.0 separately.
          // TODO(sdeng): need to tune for 12bit videos.
            var += vp9_get_sby_variance(cpi, &buf, BLOCK_8X8);

          num_of_var += 1.0;
        }
      }
      var = var / num_of_var / 64.0;

      // Curve fitting with an exponential model on all 16x16 blocks from the
      // Midres dataset.
      var = 67.035434 * (1 - exp(-0.0021489 * var)) + 17.492222;
      cpi->mi_ssim_rdmult_scaling_factors[index] = var;
      log_sum += log(var);
    }
  }
  log_sum = exp(log_sum / (double)(num_rows * num_cols));

  for (row = 0; row < num_rows; ++row) {
    for (col = 0; col < num_cols; ++col) {
      int index = row * num_cols + col;
      cpi->mi_ssim_rdmult_scaling_factors[index] /= log_sum;
    }
  }

  _ = xd;
}

    // Process the wiener variance in 16x16 block basis.
    private static int qsort_comp(void* elem1, void* elem2)
    {
  int a = *((int *)elem1);
  int b = *((int *)elem2);
  if (a > b) return 1;
  if (a < b) return -1;
  return 0;
}

    private static void init_mb_wiener_var_buffer(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;

  if (((cpi->mb_wiener_variance) != null) && cpi->mb_wiener_var_rows >= cm->mb_rows &&
      cpi->mb_wiener_var_cols >= cm->mb_cols)
    return;

  vpx_free(cpi->mb_wiener_variance);
  cpi->mb_wiener_variance = null;

  { Debug.Assert((&cm->error)->setjmp != 0); cpi->mb_wiener_variance = (long*)(vpx_calloc(cm->mb_rows * cm->mb_cols, sizeof(int64_t))); if (cpi->mb_wiener_variance == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->mb_wiener_variance"); }
  cpi->mb_wiener_var_rows = cm->mb_rows;
  cpi->mb_wiener_var_cols = cm->mb_cols;
}

    private static void init_sb_mul_scale_buffer(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;

  if (cpi->mb_wiener_var_rows >= cm->mb_rows &&
      cpi->mb_wiener_var_cols >= cm->mb_cols)
    return;

  vpx_free(cpi->sb_mul_scale);
  cpi->sb_mul_scale = null;

  { Debug.Assert((&cm->error)->setjmp != 0); cpi->sb_mul_scale = (long*)(vpx_calloc(cm->mb_rows * cm->mb_cols, sizeof(int64_t))); if (cpi->sb_mul_scale == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->sb_mul_scale"); }
  cpi->mb_wiener_var_rows = cm->mb_rows;
  cpi->mb_wiener_var_cols = cm->mb_cols;
}

    private static void set_mb_wiener_variance(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  uint8_t* buffer = cpi->Source->y_buffer;
  int buf_stride = cpi->Source->y_stride;

  uint8_t* zero_pred = stackalloc uint8_t[32*32];

  int16_t* src_diff = stackalloc int16_t[32*32];
  tran_low_t* coeff = stackalloc tran_low_t[32*32];

  int mb_row; int mb_col; int count = 0;
  // Hard coded operating block size
  int block_size = 16;
  int coeff_count = block_size * block_size;
  TX_SIZE tx_size = TX_16X16;

  memset(zero_pred, 0, sizeof(uint8_t) * coeff_count);

  cpi->norm_wiener_variance = 0;

  for (mb_row = 0; mb_row < cm->mb_rows; ++mb_row) {
    for (mb_col = 0; mb_col < cm->mb_cols; ++mb_col) {
      int idx;
      int16_t median_val = 0;
      uint8_t* mb_buffer = buffer + mb_row * block_size * buf_stride + mb_col * block_size;
      int64_t wiener_variance = 0;

      vpx_subtract_block_simd(block_size, block_size, src_diff, block_size,
                         mb_buffer, buf_stride, zero_pred, block_size);
      vp9_wht_fwd_txfm(src_diff, block_size, coeff, tx_size);

      coeff[0] = 0;
      for (idx = 1; idx < coeff_count; ++idx) coeff[idx] = (short)(abs(coeff[idx]));

      qsort(coeff, (nuint)(coeff_count - 1), sizeof(tran_low_t), &qsort_comp);

      // Noise level estimation
      median_val = coeff[coeff_count / 2];

      // Wiener filter
      for (idx = 1; idx < coeff_count; ++idx) {
        int64_t sqr_coeff = (int64_t)coeff[idx] * coeff[idx];
        int64_t tmp_coeff = (int64_t)coeff[idx];
        if (median_val != 0) {
          tmp_coeff = (sqr_coeff * coeff[idx]) /
                      (sqr_coeff + (int64_t)median_val * median_val);
        }
        wiener_variance += tmp_coeff * tmp_coeff;
      }
      cpi->mb_wiener_variance[mb_row * cm->mb_cols + mb_col] =
          wiener_variance / coeff_count;
      cpi->norm_wiener_variance +=
          cpi->mb_wiener_variance[mb_row * cm->mb_cols + mb_col];
      ++count;
    }
  }

  if (count != 0) cpi->norm_wiener_variance /= count;
  cpi->norm_wiener_variance = VPXMAX(1, cpi->norm_wiener_variance);
}

    private static void encode_frame_to_data_rate(VP9_COMP* cpi, size_t* size, uint8_t* dest, size_t dest_size, uint* frame_flags, ENCODE_FRAME_RESULT* encode_frame_result)
    {
  VP9_COMMON* cm = &cpi->common;
  VP9EncoderConfig* oxcf = &cpi->oxcf;
  segmentation* seg = &cm->seg;
  TX_SIZE t;

  if ((vp9_svc_check_skip_enhancement_layer(cpi)) != 0) return;

  set_ext_overrides(cpi);
  ;

  if (cm->show_existing_frame == 0) {
    // Update frame index
    set_frame_index(cpi, cm);

    // Set the arf sign bias for this frame.
    set_ref_sign_bias(cpi);
  }

  // On the very first frame set the deadline_mode_previous_frame to
  // the current mode.
  if (cpi->common.current_video_frame == 0)
    cpi->deadline_mode_previous_frame = cpi->oxcf.mode;

  // Set default state for segment based loop filter update flags.
  cm->lf.mode_ref_delta_update = 0;

  if (cpi->oxcf.pass == 2 && ((cpi->sf.adaptive_interp_filter_search) != 0))
    cpi->sf.interp_filter_search_mask = setup_interp_filter_search_mask(cpi);

  // Set various flags etc to special state if it is a key frame.
  if ((frame_is_intra_only(cm)) != 0) {
    // Reset the loop filter deltas and segmentation map.
    vp9_reset_segment_features(&cm->seg);

    // If segmentation is enabled force a map update for key frames.
    if ((seg->enabled) != 0) {
      seg->update_map = 1;
      seg->update_data = 1;
    }

    // The alternate reference frame cannot be active for a key frame.
    cpi->rc.source_alt_ref_active = 0;

    cm->error_resilient_mode = (int)(oxcf->error_resilient_mode);
    cm->frame_parallel_decoding_mode = (int)(oxcf->frame_parallel_decoding_mode);

    // By default, encoder assumes decoder can use prev_mi.
    if ((cm->error_resilient_mode) != 0) {
      cm->frame_parallel_decoding_mode = 1;
      cm->reset_frame_context = 0;
      cm->refresh_frame_context = 0;
    } else if ((cm->intra_only) != 0) {
      // Only reset the current context.
      cm->reset_frame_context = 2;
    }
  }

  if (oxcf->tuning == VP8_TUNE_SSIM) set_mb_ssim_rdmult_scaling(cpi);

  if (oxcf->aq_mode == PERCEPTUAL_AQ) {
    init_mb_wiener_var_buffer(cpi);
    set_mb_wiener_variance(cpi);
  }

  init_sb_mul_scale_buffer(cpi);

  ;

  // Backup to ensure consistency between recodes
  save_encode_params(cpi);
  if (((cpi->ext_ratectrl.ready) != 0) &&
      (cpi->ext_ratectrl.funcs.rc_type & VPX_RC_RDMULT) != 0 &&
      cpi->ext_ratectrl.funcs.get_frame_rdmult != null) {
    vpx_codec_err_t codec_status;
    GF_GROUP* gf_group = &cpi->twopass.gf_group;
    FRAME_UPDATE_TYPE update_type = gf_group->update_type[gf_group->index];
    int ref_frame_flags = get_ref_frame_flags(cpi);
    RefCntBuffer** ref_frame_bufs = stackalloc RefCntBuffer*[MAX_INTER_REF_FRAMES];
    RefCntBuffer* curr_frame_buf = get_ref_cnt_buffer(cm, cm->new_fb_idx);
    // index 0 of a gf group is always KEY/OVERLAY/GOLDEN.
    // index 1 refers to the first encoding frame in a gf group.
    // Therefore if it is ARF_UPDATE, it means this gf group uses alt ref.
    // See function define_gf_group_structure().
    int use_alt_ref = ((gf_group->update_type[1] == ARF_UPDATE) ? 1 : 0);
    int ext_rdmult = VPX_DEFAULT_RDMULT;
    get_ref_frame_bufs(cpi, ref_frame_bufs);
    codec_status = vp9_extrc_get_frame_rdmult(
        &cpi->ext_ratectrl, curr_frame_buf->frame_index,
        cm->current_frame_coding_index, gf_group->index, update_type,
        gf_group->gf_group_size, use_alt_ref, ref_frame_bufs, ref_frame_flags,
        &ext_rdmult);
    if (codec_status != VPX_CODEC_OK) {
      vpx_internal_error(&cm->error, codec_status,
                         "vp9_extrc_get_frame_rdmult() failed");
    }
    cpi->ext_ratectrl.ext_rdmult = ext_rdmult;
  }

  if (cpi->sf.recode_loop == DISALLOW_RECODE) {
    if ((encode_without_recode_loop(cpi, size, dest, dest_size)) == 0) return;
  } else {
  }

  // TODO(jingning): When using show existing frame mode, we assume that the
  // current ARF will be directly used as the final reconstructed frame. This is
  // an encoder control scheme. One could in principle explore other
  // possibilities to arrange the reference frame buffer and their coding order.
  if ((cm->show_existing_frame) != 0) {
    ref_cnt_fb((RefCntBuffer*)&(cm->buffer_pool->frame_bufs), &cm->new_fb_idx,
               cm->ref_frame_map[cpi->alt_fb_idx]);
  }

  // Special case code to reduce pulsing when key frames are forced at a
  // fixed interval. Note the reconstruction error if it is the frame before
  // the force key frame
  if (((cpi->rc.next_key_frame_forced) != 0) && cpi->rc.frames_to_key == 1) {
    cpi->ambient_err = vpx_get_y_sse(cpi->Source, get_frame_new_buffer(cm));
  }

  // If the encoder forced a KEY_FRAME decision
  if (cm->frame_type == KEY_FRAME) cpi->refresh_last_frame = 1;

  cm->frame_to_show = get_frame_new_buffer(cm);
  cm->frame_to_show->color_space = cm->color_space;
  cm->frame_to_show->color_range = cm->color_range;
  cm->frame_to_show->render_width = cm->render_width;
  cm->frame_to_show->render_height = cm->render_height;

  // Pick the loop filter level for the frame.
  loopfilter_frame(cpi, cm);

  if ((cpi->rc.use_post_encode_drop) != 0) save_coding_context(cpi);

  // build the bitstream
  worker_threads.pack_bitstream(cpi, dest, dest_size, size);

  if (((cpi->ext_ratectrl.ready) != 0) &&
      cpi->ext_ratectrl.funcs.update_encodeframe_result != null) {
    vpx_codec_err_t codec_status = vp9_extrc_update_encodeframe_result(
        &cpi->ext_ratectrl, (long)((*size) << 3), cm->base_qindex);
    if (codec_status != VPX_CODEC_OK) {
      vpx_internal_error(&cm->error, codec_status,
                         "vp9_extrc_update_encodeframe_result() failed");
    }
  }
  _ = encode_frame_result;
  Debug.Assert(encode_frame_result == null);

  if (((cpi->rc.use_post_encode_drop) != 0) && cm->base_qindex < cpi->rc.worst_quality &&
      cpi->svc.spatial_layer_id == 0 && ((post_encode_drop_cbr(cpi, size)) != 0)) {
    restore_coding_context(cpi);
    return;
  }

  cpi->last_frame_dropped = 0;
  cpi->svc.last_layer_dropped[cpi->svc.spatial_layer_id] = 0;
  if (cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 1)
    cpi->svc.num_encoded_top_layer++;

  // Keep track of the frame buffer index updated/refreshed for the
  // current encoded TL0 superframe.
  if (cpi->svc.temporal_layer_id == 0) {
    if ((cpi->refresh_last_frame) != 0)
      cpi->svc.fb_idx_upd_tl0[cpi->svc.spatial_layer_id] = cpi->lst_fb_idx;
    else if ((cpi->refresh_golden_frame) != 0)
      cpi->svc.fb_idx_upd_tl0[cpi->svc.spatial_layer_id] = cpi->gld_fb_idx;
    else if ((cpi->refresh_alt_ref_frame) != 0)
      cpi->svc.fb_idx_upd_tl0[cpi->svc.spatial_layer_id] = cpi->alt_fb_idx;
  }

  if ((cm->seg.update_map) != 0) update_reference_segmentation_map(cpi);

  if (frame_is_intra_only(cm) == 0) {
    release_scaled_references(cpi);
  }
  vp9_update_reference_frames(cpi);

  if ((cm->show_existing_frame) == 0) {
    for (t = TX_4X4; t <= TX_32X32; ++t) {
      full_to_model_counts((A2<A6<A6<A4<uint>>>>*)addr(ref cpi->td.counts->coef[t]),
                           (A2<A6<A6<A12<uint>>>>*)addr(ref cpi->td.rd_counts.coef_counts[t]));
    }

    if (((cm->error_resilient_mode) == 0) && ((cm->frame_parallel_decoding_mode) == 0)) {
      if ((frame_is_intra_only(cm)) == 0) {
        vp9_adapt_mode_probs(cm);
        vp9_adapt_mv_probs(cm, cm->allow_high_precision_mv);
      }
      vp9_adapt_coef_probs(cm);
    }
  }

  cpi->ext_refresh_frame_flags_pending = 0;

  if (cpi->refresh_golden_frame == 1)
    cpi->frame_flags |= FRAMEFLAGS_GOLDEN;
  else
    cpi->frame_flags &= ~FRAMEFLAGS_GOLDEN;

  if (cpi->refresh_alt_ref_frame == 1)
    cpi->frame_flags |= FRAMEFLAGS_ALTREF;
  else
    cpi->frame_flags &= ~FRAMEFLAGS_ALTREF;

  cpi->ref_frame_flags = get_ref_frame_flags(cpi);

  cm->last_frame_type = cm->frame_type;

  vp9_rc_postencode_update(cpi, *size);

  if (((cpi->compute_frame_low_motion_onepass) != 0) && oxcf->pass == 0 &&
      ((frame_is_intra_only(cm)) == 0) &&
      (((cpi->use_svc) == 0) ||
       (((cpi->use_svc) != 0) &&
        ((cpi->svc.layer_context[cpi->svc.temporal_layer_id].is_key_frame) == 0) &&
        cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 1))) {
    vp9_compute_frame_low_motion(cpi);
  }

  *size = (nuint)(VPXMAX(1, *size));

  if (cm->frame_type == KEY_FRAME) {
    // Tell the caller that the frame was coded as a key frame
    *frame_flags = (uint)(cpi->frame_flags | FRAMEFLAGS_KEY);
  } else {
    *frame_flags = (uint)(cpi->frame_flags & ~FRAMEFLAGS_KEY);
  }

  // Clear the one shot update flags for segmentation map and mode/ref loop
  // filter deltas.
  cm->seg.update_map = 0;
  cm->seg.update_data = 0;
  cm->lf.mode_ref_delta_update = 0;

  // keep track of the last coded dimensions
  cm->last_width = cm->width;
  cm->last_height = cm->height;

  // reset to normal state now that we are done.
  if ((cm->show_existing_frame) == 0) {
    cm->last_show_frame = cm->show_frame;
    cm->prev_frame = cm->cur_frame;
  }

  if ((cm->show_frame) != 0) {
    vp9_swap_mi_and_prev_mi(cm);
    if ((cpi->use_svc) != 0) vp9_inc_frame_in_layer(cpi);
  }
  update_frame_indexes(cm, cm->show_frame);

  if ((cpi->use_svc) != 0) {
    cpi->svc
        .layer_context[cpi->svc.spatial_layer_id *
                           cpi->svc.number_temporal_layers +
                       cpi->svc.temporal_layer_id]
        .last_frame_type = cm->frame_type;
    // Reset layer_sync back to 0 for next frame.
    cpi->svc.spatial_layer_sync[cpi->svc.spatial_layer_id] = 0;
  }

  cpi->force_update_segmentation = 0;

  cpi->svc.previous_frame_is_intra_only = cm->intra_only;
  cpi->svc.set_intra_only_frame = 0;
}

    private static void SvcEncode(VP9_COMP* cpi, size_t* size, uint8_t* dest, size_t dest_size, uint* frame_flags)
    {
  vp9_rc_get_svc_params(cpi);
  encode_frame_to_data_rate(cpi, size, dest, dest_size, frame_flags,
                            /*encode_frame_result = */ null);
}

    private static void Pass0Encode(VP9_COMP* cpi, size_t* size, uint8_t* dest, size_t dest_size, uint* frame_flags)
    {
  if (cpi->oxcf.rc_mode == VPX_CBR) {
    vp9_rc_get_one_pass_cbr_params(cpi);
  } else {
    vp9_rc_get_one_pass_vbr_params(cpi);
  }
  encode_frame_to_data_rate(cpi, size, dest, dest_size, frame_flags,
                            /*encode_frame_result = */ null);
}

    internal static int vp9_receive_raw_frame(VP9_COMP* cpi, vpx_enc_frame_flags_t frame_flags, YV12_BUFFER_CONFIG* sd, int64_t time_stamp, int64_t end_time)
    {
  VP9_COMMON* cm = &cpi->common;
  int res = 0;
  int subsampling_x = sd->subsampling_x;
  int subsampling_y = sd->subsampling_y;
  int use_highbitdepth = 0;

  update_initial_width(cpi, use_highbitdepth, subsampling_x, subsampling_y);

  alloc_raw_frame_buffers(cpi);

  if ((vp9_lookahead_push(cpi->lookahead, sd, time_stamp, end_time,
                         use_highbitdepth, frame_flags)) != 0)
    res = -1;

  if ((cm->profile == PROFILE_0 || cm->profile == PROFILE_2) &&
      (subsampling_x != 1 || subsampling_y != 1)) {
    vpx_internal_error(&cm->error, VPX_CODEC_INVALID_PARAM,
                       "Non-4:2:0 color format requires profile 1 or 3");
    res = -1;
  }
  if ((cm->profile == PROFILE_1 || cm->profile == PROFILE_3) &&
      (subsampling_x == 1 && subsampling_y == 1)) {
    vpx_internal_error(&cm->error, VPX_CODEC_INVALID_PARAM,
                       "4:2:0 color format requires profile 0 or 2");
    res = -1;
  }

  return res;
}

    private static int frame_is_reference(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;

  return ((cm->frame_type == KEY_FRAME || ((cpi->refresh_last_frame) != 0) ||
         ((cpi->refresh_golden_frame) != 0) || ((cpi->refresh_alt_ref_frame) != 0) ||
         ((cm->refresh_frame_context) != 0) || ((cm->lf.mode_ref_delta_update) != 0) ||
         ((cm->seg.update_map) != 0) || ((cm->seg.update_data) != 0)) ? 1 : 0);
}

    private static void adjust_frame_rate(VP9_COMP* cpi, lookahead_entry* source)
    {
  int64_t this_duration;
  int step = 0;

  if (source->ts_start == cpi->first_time_stamp_ever) {
    this_duration = source->ts_end - source->ts_start;
    step = 1;
  } else {
    int64_t last_duration = cpi->last_end_time_stamp_seen - cpi->last_time_stamp_seen;

    this_duration = source->ts_end - cpi->last_end_time_stamp_seen;

    // do a step update if the duration changes by 10%
    if (last_duration != 0)
      step = (int)((this_duration - last_duration) * 10 / last_duration);
  }

  if (this_duration != 0) {
    if (step != 0) {
      vp9_new_framerate(cpi, 10000000.0 / this_duration);
    } else {
      // Average this frame's rate into the last second's average
      // frame rate. If we haven't seen 1 second yet, then average
      // over the whole interval seen.
      double interval = VPXMIN(
          (double)(source->ts_end - cpi->first_time_stamp_ever), 10000000.0);
      double avg_duration = 10000000.0 / cpi->framerate;
      avg_duration *= (interval - avg_duration + this_duration);
      avg_duration /= interval;

      vp9_new_framerate(cpi, 10000000.0 / avg_duration);
    }
  }
  cpi->last_time_stamp_seen = source->ts_start;
  cpi->last_end_time_stamp_seen = source->ts_end;
}

    // Returns 0 if this is not an alt ref else the offset of the source frame
    // used as the arf midpoint.
    private static int get_arf_src_index(VP9_COMP* cpi)
    {
  RATE_CONTROL* rc = &cpi->rc;
  int arf_src_index = 0;
  if ((is_altref_enabled(cpi)) != 0) {
    if (cpi->oxcf.pass == 2) {
      GF_GROUP* gf_group = &cpi->twopass.gf_group;
      if (gf_group->update_type[gf_group->index] == ARF_UPDATE) {
        arf_src_index = gf_group->arf_src_offset[gf_group->index];
      }
    } else if ((rc->source_alt_ref_pending) != 0) {
      arf_src_index = rc->frames_till_gf_update_due;
    }
  }
  return arf_src_index;
}

    private static void check_src_altref(VP9_COMP* cpi, lookahead_entry* source)
    {
  RATE_CONTROL* rc = &cpi->rc;

  if (cpi->oxcf.pass == 2) {
    GF_GROUP* gf_group = &cpi->twopass.gf_group;
    rc->is_src_frame_alt_ref =
        ((gf_group->update_type[gf_group->index] == OVERLAY_UPDATE) ? 1 : 0);
  } else {
    rc->is_src_frame_alt_ref =
        ((((cpi->alt_ref_source) != null) && (source == cpi->alt_ref_source)) ? 1 : 0);
  }

  if ((rc->is_src_frame_alt_ref) != 0) {
    // Current frame is an ARF overlay frame.
    cpi->alt_ref_source = null;

    // Don't refresh the last buffer for an ARF overlay frame. It will
    // become the GF so preserve last as an alternative prediction option.
    cpi->refresh_last_frame = 0;
  }
}

    // Adjust the maximum allowable frame size for the target level.
    private static void level_rc_framerate(VP9_COMP* cpi, int arf_src_index)
    {
  RATE_CONTROL* rc = &cpi->rc;
  LevelConstraint* ls = &cpi->level_constraint;
  VP9_COMMON* cm = &cpi->common;
  double max_cpb_size = ls->max_cpb_size;
  ;
  rc->max_frame_bandwidth = VPXMIN(rc->max_frame_bandwidth, ls->max_frame_size);
  if ((frame_is_intra_only(cm)) != 0) {
    rc->max_frame_bandwidth =
        VPXMIN(rc->max_frame_bandwidth, (int)(max_cpb_size * 0.5));
  } else if (arf_src_index > 0) {
    rc->max_frame_bandwidth =
        VPXMIN(rc->max_frame_bandwidth, (int)(max_cpb_size * 0.4));
  } else {
    rc->max_frame_bandwidth =
        VPXMIN(rc->max_frame_bandwidth, (int)(max_cpb_size * 0.2));
  }
}

    private static void update_level_info(VP9_COMP* cpi, size_t* size, int arf_src_index)
    {
  VP9_COMMON* cm = &cpi->common;
  Vp9LevelInfo* level_info = &cpi->level_info;
  Vp9LevelSpec* level_spec = &level_info->level_spec;
  Vp9LevelStats* level_stats = &level_info->level_stats;
  int i; int idx;
  uint64_t luma_samples; uint64_t dur_end = default;
  uint32_t luma_pic_size = (uint)(cm->width * cm->height);
  uint32_t luma_pic_breadth = (uint)(VPXMAX(cm->width, cm->height));
  LevelConstraint* level_constraint = &cpi->level_constraint;
  int8_t level_index = level_constraint->level_index;
  double cpb_data_size;

  ;

  // update level_stats
  level_stats->total_compressed_size += *size;
  if ((cm->show_frame) != 0) {
    level_stats->total_uncompressed_size +=
        luma_pic_size +
        2 * (luma_pic_size >> (cm->subsampling_x + cm->subsampling_y));
    level_stats->time_encoded =
        (cpi->last_end_time_stamp_seen - cpi->first_time_stamp_ever) /
        (double)TICKS_PER_SEC;
  }

  if (arf_src_index > 0) {
    if ((level_stats->seen_first_altref) == 0) {
      level_stats->seen_first_altref = 1;
    } else if (level_stats->frames_since_last_altref <
               level_spec->min_altref_distance) {
      level_spec->min_altref_distance = level_stats->frames_since_last_altref;
    }
    level_stats->frames_since_last_altref = 0;
  } else {
    ++level_stats->frames_since_last_altref;
  }

  if (level_stats->frame_window_buffer.len < FRAME_WINDOW_SIZE - 1) {
    idx = (level_stats->frame_window_buffer.start +
           level_stats->frame_window_buffer.len++) %
          FRAME_WINDOW_SIZE;
  } else {
    idx = level_stats->frame_window_buffer.start;
    level_stats->frame_window_buffer.start = (byte)((idx + 1) % FRAME_WINDOW_SIZE);
  }
  level_stats->frame_window_buffer.buf[idx].ts = cpi->last_time_stamp_seen;
  level_stats->frame_window_buffer.buf[idx].size = (uint32_t)(*size);
  level_stats->frame_window_buffer.buf[idx].luma_samples = luma_pic_size;

  if (cm->frame_type == KEY_FRAME) {
    level_stats->ref_refresh_map = 0;
  } else {
    int count = 0;
    level_stats->ref_refresh_map |= vp9_get_refresh_mask(cpi);
    // Also need to consider the case where the encoder refers to a buffer
    // that has been implicitly refreshed after encoding a keyframe.
    if ((cm->intra_only) == 0) {
      level_stats->ref_refresh_map |= (1 << cpi->lst_fb_idx);
      level_stats->ref_refresh_map |= (1 << cpi->gld_fb_idx);
      level_stats->ref_refresh_map |= (1 << cpi->alt_fb_idx);
    }
    for (i = 0; i < REF_FRAMES; ++i) {
      count += (level_stats->ref_refresh_map >> i) & 1;
    }
    if (count > level_spec->max_ref_frame_buffers) {
      level_spec->max_ref_frame_buffers = (byte)count;
    }
  }

  // update average_bitrate
  level_spec->average_bitrate = (double)level_stats->total_compressed_size /
                                125.0 / level_stats->time_encoded;

  // update max_luma_sample_rate
  luma_samples = 0;
  for (i = 0; i < level_stats->frame_window_buffer.len; ++i) {
    idx = (level_stats->frame_window_buffer.start +
           level_stats->frame_window_buffer.len - 1 - i) %
          FRAME_WINDOW_SIZE;
    if (i == 0) {
      dur_end = (ulong)(level_stats->frame_window_buffer.buf[idx].ts);
    }
    if (dur_end - (ulong)(level_stats->frame_window_buffer.buf[idx].ts) >=
        TICKS_PER_SEC) {
      break;
    }
    luma_samples += level_stats->frame_window_buffer.buf[idx].luma_samples;
  }
  if (luma_samples > level_spec->max_luma_sample_rate) {
    level_spec->max_luma_sample_rate = luma_samples;
  }

  // update max_cpb_size
  cpb_data_size = 0;
  for (i = 0; i < CPB_WINDOW_SIZE; ++i) {
    if (i >= level_stats->frame_window_buffer.len) break;
    idx = (level_stats->frame_window_buffer.start +
           level_stats->frame_window_buffer.len - 1 - i) %
          FRAME_WINDOW_SIZE;
    cpb_data_size += level_stats->frame_window_buffer.buf[idx].size;
  }
  cpb_data_size = cpb_data_size / 125.0;
  if (cpb_data_size > level_spec->max_cpb_size) {
    level_spec->max_cpb_size = cpb_data_size;
  }

  // update max_luma_picture_size
  if (luma_pic_size > level_spec->max_luma_picture_size) {
    level_spec->max_luma_picture_size = luma_pic_size;
  }

  // update max_luma_picture_breadth
  if (luma_pic_breadth > level_spec->max_luma_picture_breadth) {
    level_spec->max_luma_picture_breadth = luma_pic_breadth;
  }

  // update compression_ratio
  level_spec->compression_ratio = (double)level_stats->total_uncompressed_size *
                                  cm->bit_depth /
                                  level_stats->total_compressed_size / 8.0;

  // update max_col_tiles
  if (level_spec->max_col_tiles < (1 << cm->log2_tile_cols)) {
    level_spec->max_col_tiles = ((byte)(1 << cm->log2_tile_cols));
  }

  if (level_index >= 0 && level_constraint->fail_flag == 0) {
    if (level_spec->max_luma_picture_size >
        vp9_level_defs[level_index].max_luma_picture_size) {
      level_constraint->fail_flag |= (1 << LUMA_PIC_SIZE_TOO_LARGE);
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "Failed to encode to the target level %d. %s",
                         vp9_level_defs[level_index].level,
                         Tab.ToStr(level_fail_messages[LUMA_PIC_SIZE_TOO_LARGE]));
    }

    if (level_spec->max_luma_picture_breadth >
        vp9_level_defs[level_index].max_luma_picture_breadth) {
      level_constraint->fail_flag |= (1 << LUMA_PIC_BREADTH_TOO_LARGE);
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "Failed to encode to the target level %d. %s",
                         vp9_level_defs[level_index].level,
                         Tab.ToStr(level_fail_messages[LUMA_PIC_BREADTH_TOO_LARGE]));
    }

    if ((double)level_spec->max_luma_sample_rate >
        (double)vp9_level_defs[level_index].max_luma_sample_rate *
            (1 + SAMPLE_RATE_GRACE_P)) {
      level_constraint->fail_flag |= (1 << LUMA_SAMPLE_RATE_TOO_LARGE);
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "Failed to encode to the target level %d. %s",
                         vp9_level_defs[level_index].level,
                         Tab.ToStr(level_fail_messages[LUMA_SAMPLE_RATE_TOO_LARGE]));
    }

    if (level_spec->max_col_tiles > vp9_level_defs[level_index].max_col_tiles) {
      level_constraint->fail_flag |= (1 << TOO_MANY_COLUMN_TILE);
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "Failed to encode to the target level %d. %s",
                         vp9_level_defs[level_index].level,
                         Tab.ToStr(level_fail_messages[TOO_MANY_COLUMN_TILE]));
    }

    if (level_spec->min_altref_distance <
        vp9_level_defs[level_index].min_altref_distance) {
      level_constraint->fail_flag |= (1 << ALTREF_DIST_TOO_SMALL);
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "Failed to encode to the target level %d. %s",
                         vp9_level_defs[level_index].level,
                         Tab.ToStr(level_fail_messages[ALTREF_DIST_TOO_SMALL]));
    }

    if (level_spec->max_ref_frame_buffers >
        vp9_level_defs[level_index].max_ref_frame_buffers) {
      level_constraint->fail_flag |= unchecked((byte)(1 << TOO_MANY_REF_BUFFER));
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "Failed to encode to the target level %d. %s",
                         vp9_level_defs[level_index].level,
                         Tab.ToStr(level_fail_messages[TOO_MANY_REF_BUFFER]));
    }

    if (level_spec->max_cpb_size > vp9_level_defs[level_index].max_cpb_size) {
      level_constraint->fail_flag |= (1 << CPB_TOO_LARGE);
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "Failed to encode to the target level %d. %s",
                         vp9_level_defs[level_index].level,
                         Tab.ToStr(level_fail_messages[CPB_TOO_LARGE]));
    }

    // Set an upper bound for the next frame size. It will be used in
    // level_rc_framerate() before encoding the next frame.
    cpb_data_size = 0;
    for (i = 0; i < CPB_WINDOW_SIZE - 1; ++i) {
      if (i >= level_stats->frame_window_buffer.len) break;
      idx = (level_stats->frame_window_buffer.start +
             level_stats->frame_window_buffer.len - 1 - i) %
            FRAME_WINDOW_SIZE;
      cpb_data_size += level_stats->frame_window_buffer.buf[idx].size;
    }
    cpb_data_size = cpb_data_size / 125.0;
    level_constraint->max_frame_size =
        (int)((vp9_level_defs[level_index].max_cpb_size - cpb_data_size) *
              1000.0);
    if (level_stats->frame_window_buffer.len < CPB_WINDOW_SIZE - 1)
      level_constraint->max_frame_size >>= 1;
  }
}

    internal static void vp9_get_ref_frame_info(FRAME_UPDATE_TYPE update_type, int ref_frame_flags, RefCntBuffer** ref_frame_bufs, int* ref_frame_coding_indexes, int* ref_frame_valid_list)
    {
  if (update_type != KF_UPDATE) {
    VP9_REFFRAME* inter_ref_flags = stackalloc VP9_REFFRAME[3] { VP9_LAST_FLAG, VP9_GOLD_FLAG, VP9_ALT_FLAG };
    int i;
    for (i = 0; i < MAX_INTER_REF_FRAMES; ++i) {
      Debug.Assert(ref_frame_bufs[i] != null);
      ref_frame_coding_indexes[i] = ref_frame_bufs[i]->frame_coding_index;
      ref_frame_valid_list[i] = (((ref_frame_flags & inter_ref_flags[i]) != 0) ? 1 : 0);
    }
  } else {
    // No reference frame is available when this is a key frame.
    int i;
    for (i = 0; i < MAX_INTER_REF_FRAMES; ++i) {
      ref_frame_coding_indexes[i] = -1;
      ref_frame_valid_list[i] = 0;
    }
  }
}

    internal static void vp9_init_encode_frame_result(ENCODE_FRAME_RESULT* encode_frame_result)
    {
  encode_frame_result->show_idx = -1;  // Actual encoding doesn't happen.
}

    // Returns if TPL stats need to be calculated.
    private static int should_run_tpl(VP9_COMP* cpi, int gf_group_index)
    {
  RATE_CONTROL* rc = &cpi->rc;
  if ((cpi->sf.enable_tpl_model) == 0) return 0;
  // If there is an ARF for this GOP, TPL stats is always calculated.
  if (gf_group_index == 1 &&
      cpi->twopass.gf_group.update_type[gf_group_index] == ARF_UPDATE)
    return 1;
  // If this GOP doesn't have an ARF, TPL stats is still calculated, only when
  // external rate control is used.
  if (((cpi->ext_ratectrl.ready) != 0) &&
      cpi->ext_ratectrl.funcs.send_tpl_gop_stats != null &&
      rc->frames_till_gf_update_due == rc->baseline_gf_interval &&
      cpi->twopass.gf_group.update_type[1] != ARF_UPDATE) {
    return 1;
  }
  return 0;
}

    internal static int vp9_get_compressed_data(VP9_COMP* cpi, uint* frame_flags, size_t* size, uint8_t* dest, size_t dest_size, int64_t* time_stamp, int64_t* time_end, int flush, ENCODE_FRAME_RESULT* encode_frame_result)
    {
  VP9EncoderConfig* oxcf = &cpi->oxcf;
  VP9_COMMON* cm = &cpi->common;
  BufferPool* pool = cm->buffer_pool;
  RATE_CONTROL* rc = &cpi->rc;
  YV12_BUFFER_CONFIG* force_src_buffer = null;
  lookahead_entry* last_source = null;
  lookahead_entry* source = null;
  int arf_src_index;
  int gf_group_index = cpi->twopass.gf_group.index;
  int i;

  if ((is_one_pass_svc(cpi)) != 0) {
    vp9_one_pass_svc_start_layer(cpi);
  }

  vp9_set_high_precision_mv(cpi, ALTREF_HIGH_PRECISION_MV);

  // Is multi-arf enabled.
  // Note that at the moment multi_arf is only configured for 2 pass VBR and
  // will not work properly with svc.
  // Enable the Jingning's new "multi_layer_arf" code if "enable_auto_arf"
  // is greater than or equal to 2.
  if ((oxcf->pass == 2) && ((cpi->use_svc) == 0) && (cpi->oxcf.enable_auto_arf >= 2))
    cpi->multi_layer_arf = 1;
  else
    cpi->multi_layer_arf = 0;

  // Normal defaults
  cm->reset_frame_context = 0;
  cm->refresh_frame_context = 1;
  if ((is_one_pass_svc(cpi)) == 0) {
    cpi->refresh_last_frame = 1;
    cpi->refresh_golden_frame = 0;
    cpi->refresh_alt_ref_frame = 0;
  }

  // Should we encode an arf frame.
  arf_src_index = get_arf_src_index(cpi);

  if (arf_src_index != 0) {
    for (i = 0; i <= arf_src_index; ++i) {
      lookahead_entry* e = vp9_lookahead_peek(cpi->lookahead, i);
      // Avoid creating an alt-ref if there's a forced keyframe pending.
      if (e == null) {
        break;
      } else if (e->flags == VPX_EFLAG_FORCE_KF) {
        arf_src_index = 0;
        flush = 1;
        break;
      }
    }
  }

  // Clear arf index stack before group of pictures processing starts.
  if (gf_group_index == 1) {
    stack_init(cpi->twopass.gf_group.arf_index_stack, MAX_LAG_BUFFERS * 2);
    cpi->twopass.gf_group.stack_size = 0;
  }

  if (arf_src_index != 0) {
    if (!(((cpi->ext_ratectrl.ready) != 0) &&
          (cpi->ext_ratectrl.funcs.rc_type & VPX_RC_GOP) != 0 &&
          cpi->ext_ratectrl.funcs.get_gop_decision != null)) {
      // This assert only makes sense when not using external RC.
      Debug.Assert(arf_src_index <= rc->frames_to_key);
    }
    if ((source = vp9_lookahead_peek(cpi->lookahead, arf_src_index)) != null) {
      cpi->alt_ref_source = source;

      cm->show_frame = 0;
      cm->intra_only = 0;
      cpi->refresh_alt_ref_frame = 1;
      cpi->refresh_golden_frame = 0;
      cpi->refresh_last_frame = 0;
      rc->is_src_frame_alt_ref = 0;
      rc->source_alt_ref_pending = 0;
    } else {
      rc->source_alt_ref_pending = 0;
    }
  }

  if (source == null) {
    // Get last frame source.
    if (cm->current_video_frame > 0) {
      if ((last_source = vp9_lookahead_peek(cpi->lookahead, -1)) == null)
        return -1;
    }

    // Read in the source frame.
    if (((cpi->use_svc) != 0) || ((cpi->svc.set_intra_only_frame) != 0))
      source = vp9_svc_lookahead_pop(cpi, cpi->lookahead, flush);
    else
      source = vp9_lookahead_pop(cpi->lookahead, flush);

    if (source != null) {
      cm->show_frame = 1;
      cm->intra_only = 0;
      // If the flags indicate intra frame, but if the current picture is for
      // spatial layer above first_spatial_layer_to_encode, it should not be an
      // intra picture.
      if (((source->flags & VPX_EFLAG_FORCE_KF) != 0) && ((cpi->use_svc) != 0) &&
          cpi->svc.spatial_layer_id > cpi->svc.first_spatial_layer_to_encode) {
        source->flags &= unchecked((int)(~(uint)(VPX_EFLAG_FORCE_KF)));
      }

      // Check to see if the frame should be encoded as an arf overlay.
      check_src_altref(cpi, source);
    }
  }

  if (source != null) {
    cpi->un_scaled_source = cpi->Source =
        (force_src_buffer != null) ? force_src_buffer : &source->img;

    cpi->unscaled_last_source = last_source != null ? &last_source->img : null;

    *time_stamp = source->ts_start;
    *time_end = source->ts_end;
    *frame_flags = (uint)(((source->flags & VPX_EFLAG_FORCE_KF) != 0) ? FRAMEFLAGS_KEY : 0);
  } else {
    *size = 0;
    return -1;
  }

  if (source->ts_start < cpi->first_time_stamp_ever) {
    cpi->first_time_stamp_ever = source->ts_start;
    cpi->last_end_time_stamp_seen = source->ts_start;
  }

  // Clear down mmx registers
  ;

  // adjust frame rates based on timestamps given
  if ((cm->show_frame) != 0) {
    if (((cpi->use_svc) != 0) && ((cpi->svc.use_set_ref_frame_config) != 0) &&
        cpi->svc.duration[cpi->svc.spatial_layer_id] > 0)
      vp9_svc_adjust_frame_rate(cpi);
    else
      adjust_frame_rate(cpi, source);
  }

  if ((is_one_pass_svc(cpi)) != 0) {
    vp9_update_temporal_layer_framerate(cpi);
    vp9_restore_layer_context(cpi);
  }

  // Find a free buffer for the new frame, releasing the reference previously
  // held.
  if (cm->new_fb_idx != INVALID_IDX) {
    --pool->frame_bufs[cm->new_fb_idx].ref_count;
  }
  cm->new_fb_idx = get_free_fb(cm);

  if (cm->new_fb_idx == INVALID_IDX) return -1;
  cm->cur_frame = addr(ref pool->frame_bufs[cm->new_fb_idx]);
  // If the frame buffer for current frame is the same as previous frame, MV in
  // the base layer shouldn't be used as it'll cause data race.
  if (cpi->svc.spatial_layer_id > 0 && cm->cur_frame == cm->prev_frame) {
    cpi->svc.use_base_mv = 0;
  }
  // Start with a 0 size frame.
  *size = 0;

  cpi->frame_flags = (int)(*frame_flags);

  if (oxcf->pass != 1 && cpi->level_constraint.level_index >= 0 &&
      cpi->level_constraint.fail_flag == 0)
    level_rc_framerate(cpi, arf_src_index);

  if (cpi->oxcf.pass != 0 || ((cpi->use_svc) != 0) || frame_is_intra_only(cm) == 1) {
    for (i = 0; i < REFS_PER_FRAME; ++i) cpi->scaled_ref_idx[i] = INVALID_IDX;
  }

  if (cpi->kmeans_data_arr_alloc == 0) {
    int mi_cols = mi_cols_aligned_to_sb(cm->mi_cols);
    int mi_rows = mi_cols_aligned_to_sb(cm->mi_rows);
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->kmeans_data_arr = (KMEANS_DATA*)(vpx_calloc(mi_rows * mi_cols, sizeof(KMEANS_DATA))); if (cpi->kmeans_data_arr == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->kmeans_data_arr"); }
    cpi->kmeans_data_stride = mi_cols;
    cpi->kmeans_data_arr_alloc = 1;
  }

  if ((should_run_tpl(cpi, cpi->twopass.gf_group.index)) != 0) {
    vp9_init_tpl_buffer(cpi);
    vp9_estimate_tpl_qp_gop(cpi);
    vp9_setup_tpl_stats(cpi);
  }

  cpi->td.mb.fp_src_pred = 0;
  _ = encode_frame_result;
  if ((cpi->use_svc) != 0) {
    SvcEncode(cpi, size, dest, dest_size, frame_flags);
  } else {
    // One pass encode
    Pass0Encode(cpi, size, dest, dest_size, frame_flags);
  }

  if ((cm->show_frame) != 0) cm->cur_show_frame_fb_idx = cm->new_fb_idx;

  if ((cm->refresh_frame_context) != 0)
    cm->frame_contexts[cm->frame_context_idx] = *cm->fc;

  // No frame encoded, or frame was dropped, release scaled references.
  if ((*size == 0) && (frame_is_intra_only(cm) == 0)) {
    release_scaled_references(cpi);
  }

  if (*size > 0) {
    cpi->droppable = (((frame_is_reference(cpi)) == 0) ? 1 : 0);
  }

  // Save layer specific state.
  if (((is_one_pass_svc(cpi)) != 0) || ((cpi->svc.number_temporal_layers > 1 ||
                                cpi->svc.number_spatial_layers > 1) &&
                               oxcf->pass == 2)) {
    vp9_save_layer_context(cpi);
  }

  if (cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 1)
    cpi->fixed_qp_onepass = 0;

  if (((cpi->keep_level_stats) != 0) && oxcf->pass != 1)
    update_level_info(cpi, size, arf_src_index);

  if ((is_one_pass_svc(cpi)) != 0) {
    if ((cm->show_frame) != 0) {
      ++cpi->svc.spatial_layer_to_encode;
      if (cpi->svc.spatial_layer_to_encode >= cpi->svc.number_spatial_layers)
        cpi->svc.spatial_layer_to_encode = 0;
    }
  }

  ;
  return 0;
}

    internal static int vp9_get_preview_raw_frame(VP9_COMP* cpi, YV12_BUFFER_CONFIG* dest, vp9_ppflags_t* flags)
    {
  VP9_COMMON* cm = &cpi->common;
  _ = flags;

  if ((cm->show_frame) == 0) {
    return -1;
  } else {
    int ret;
    if ((cm->frame_to_show) != null) {
      *dest = *cm->frame_to_show;
      dest->y_width = cm->width;
      dest->y_height = cm->height;
      dest->uv_width = cm->width >> cm->subsampling_x;
      dest->uv_height = cm->height >> cm->subsampling_y;
      ret = 0;
    } else {
      ret = -1;
    }
    ;
    return ret;
  }
}

    internal static int vp9_set_internal_size(VP9_COMP* cpi, VPX_SCALING_MODE horiz_mode, VPX_SCALING_MODE vert_mode)
    {
  VP9_COMMON* cm = &cpi->common;
  int hr = 0; int hs = 0; int vr = 0; int vs = 0;

  if (horiz_mode > VP8E_ONETWO || vert_mode > VP8E_ONETWO) return -1;

  Scale2Ratio(horiz_mode, &hr, &hs);
  Scale2Ratio(vert_mode, &vr, &vs);

  // always go to the next whole number
  cm->width = (hs - 1 + cpi->oxcf.width * hr) / hs;
  cm->height = (vs - 1 + cpi->oxcf.height * vr) / vs;
  if ((cm->current_video_frame) != 0) {
    Debug.Assert(cm->width <= cpi->initial_width);
    Debug.Assert(cm->height <= cpi->initial_height);
  }

  update_frame_size(cpi);

  return 0;
}

    internal static int vp9_set_size_literal(VP9_COMP* cpi, uint width, uint height)
    {
  VP9_COMMON* cm = &cpi->common;
  update_initial_width(cpi, 0, cpi->common.subsampling_x,
                       cpi->common.subsampling_y);

  alloc_raw_frame_buffers(cpi);
  if (width != 0) {
    cm->width = (int)width;
    if (cm->width > cpi->initial_width) {
      cm->width = cpi->initial_width;
    }
  }

  if (height != 0) {
    cm->height = (int)height;
    if (cm->height > cpi->initial_height) {
      cm->height = cpi->initial_height;
    }
  }
  Debug.Assert(cm->width <= cpi->initial_width);
  Debug.Assert(cm->height <= cpi->initial_height);

  update_frame_size(cpi);

  return 0;
}

    internal static void vp9_set_svc(VP9_COMP* cpi, int use_svc)
    {
  cpi->use_svc = use_svc;
  return;
}

    internal static int vp9_get_quantizer(VP9_COMP* cpi)
    { return cpi->common.base_qindex; }

    internal static void vp9_apply_encoding_flags(VP9_COMP* cpi, vpx_enc_frame_flags_t flags)
    {
  if ((flags &
      (VP8_EFLAG_NO_REF_LAST | VP8_EFLAG_NO_REF_GF | VP8_EFLAG_NO_REF_ARF)) != 0) {
    int @ref = 7;

    if ((flags & VP8_EFLAG_NO_REF_LAST) != 0) @ref ^= VP9_LAST_FLAG;

    if ((flags & VP8_EFLAG_NO_REF_GF) != 0) @ref ^= VP9_GOLD_FLAG;

    if ((flags & VP8_EFLAG_NO_REF_ARF) != 0) @ref ^= VP9_ALT_FLAG;

    vp9_use_as_reference(cpi, @ref);
  }

  if ((flags &
      (VP8_EFLAG_NO_UPD_LAST | VP8_EFLAG_NO_UPD_GF | VP8_EFLAG_NO_UPD_ARF |
       VP8_EFLAG_FORCE_GF | VP8_EFLAG_FORCE_ARF)) != 0) {
    int upd = 7;

    if ((flags & VP8_EFLAG_NO_UPD_LAST) != 0) upd ^= VP9_LAST_FLAG;

    if ((flags & VP8_EFLAG_NO_UPD_GF) != 0) upd ^= VP9_GOLD_FLAG;

    if ((flags & VP8_EFLAG_NO_UPD_ARF) != 0) upd ^= VP9_ALT_FLAG;

    vp9_update_reference(cpi, upd);
  }

  if ((flags & VP8_EFLAG_NO_UPD_ENTROPY) != 0) {
    vp9_update_entropy(cpi, 0);
  }
}

    internal static void vp9_set_row_mt(VP9_COMP* cpi)
    {
  // Enable row based multi-threading for supported modes of encoding
  cpi->row_mt = 0;
  if (((cpi->oxcf.mode == GOOD || cpi->oxcf.mode == BEST) &&
       cpi->oxcf.speed < 5 && cpi->oxcf.pass == 1) &&
      ((cpi->oxcf.row_mt) != 0) && ((cpi->use_svc) == 0))
    cpi->row_mt = 1;

  if (cpi->oxcf.mode == GOOD && cpi->oxcf.speed < 5 &&
      (cpi->oxcf.pass == 0 || cpi->oxcf.pass == 2) && ((cpi->oxcf.row_mt) != 0) &&
      ((cpi->use_svc) == 0))
    cpi->row_mt = 1;

  // In realtime mode, enable row based multi-threading for all the speed levels
  // where non-rd path is used.
  if (cpi->oxcf.mode == REALTIME && cpi->oxcf.speed >= 5 && ((cpi->oxcf.row_mt) != 0)) {
    cpi->row_mt = 1;
  }

  if ((cpi->row_mt) != 0)
    cpi->row_mt_bit_exact = 1;
  else
    cpi->row_mt_bit_exact = 0;
}
}

internal unsafe struct CODING_CONTEXT
{
    public fixed int nmvjointcost[MV_JOINTS];
    public A2<A32767<int>> nmvcosts;
    public A2<A32767<int>> nmvcosts_hp;
    public fixed vpx_prob segment_pred_probs[PREDICTION_PROBS];
    public byte* last_frame_seg_map_copy;
    public fixed sbyte last_ref_lf_deltas[MAX_REF_LF_DELTAS];
    public fixed sbyte last_mode_lf_deltas[MAX_MODE_LF_DELTAS];
    public FRAME_CONTEXT fc;
}

internal unsafe struct VP9EncoderConfig
{
    public BITSTREAM_PROFILE profile;
    public vpx_bit_depth_t bit_depth;
    public int width;
    public int height;
    public uint input_bit_depth;
    public double init_framerate;
    public vpx_rational_t g_timebase;
    public vpx_rational64_t g_timebase_in_ts;
    public int64_t target_bandwidth;
    public int noise_sensitivity;
    public int sharpness;
    public int speed;
    public uint rc_max_intra_bitrate_pct;
    public uint rc_max_inter_bitrate_pct;
    public uint gf_cbr_boost_pct;
    public MODE mode;
    public int pass;
    public int auto_key;
    public int key_freq;
    public int lag_in_frames;
    public vpx_rc_mode rc_mode;
    public int under_shoot_pct;
    public int over_shoot_pct;
    public int64_t starting_buffer_level_ms;
    public int64_t optimal_buffer_level_ms;
    public int64_t maximum_buffer_size_ms;
    public int drop_frames_water_mark;
    public int fixed_q;
    public int worst_allowed_q;
    public int best_allowed_q;
    public int cq_level;
    public AQ_MODE aq_mode;
    public int alt_ref_aq;
    public RESIZE_TYPE resize_mode;
    public int scaled_frame_width;
    public int scaled_frame_height;
    public int frame_periodic_boost;
    public int two_pass_vbrbias;
    public int two_pass_vbrmin_section;
    public int two_pass_vbrmax_section;
    public int vbr_corpus_complexity;
    public int ss_number_layers;
    public int ts_number_layers;
    public fixed int layer_target_bitrate[VPX_MAX_LAYERS];
    public fixed int ss_target_bitrate[VPX_SS_MAX_LAYERS];
    public fixed int ss_enable_auto_arf[VPX_SS_MAX_LAYERS];
    public fixed int ts_rate_decimator[VPX_TS_MAX_LAYERS];
    public int enable_auto_arf;
    public int encode_breakout;
    public uint error_resilient_mode;
    public uint frame_parallel_decoding_mode;
    public int arnr_max_frames;
    public int arnr_strength;
    public int min_gf_interval;
    public int max_gf_interval;
    public int tile_columns;
    public int tile_rows;
    public int enable_tpl_model;
    public int enable_keyframe_filtering;
    public int max_threads;
    public uint target_level;
    public vpx_fixed_buf_t two_pass_stats_in;
    public vp8e_tuning tuning;
    public vp9e_tune_content content;
    public vpx_color_space_t color_space;
    public vpx_color_range_t color_range;
    public int render_width;
    public int render_height;
    public VP9E_TEMPORAL_LAYERING_MODE temporal_layering_mode;
    public int row_mt;
    public uint motion_vector_unit_test;
    public int delta_q_uv;
    public int use_simple_encode_api;
}

internal unsafe struct TplDepStats
{
    public int64_t intra_cost;
    public int64_t inter_cost;
    public int64_t mc_flow;
    public int64_t mc_dep_cost;
    public int64_t mc_ref_cost;
    public int ref_frame_index;
    public int_mv mv;
}

internal unsafe struct TplDepFrame
{
    public uint8_t is_valid;
    public TplDepStats* tpl_stats_ptr;
    public int stride;
    public int width;
    public int height;
    public int mi_rows;
    public int mi_cols;
    public int base_qindex;
}

// TODO(jingning) All spatially adaptive variables should go to TileDataEnc.
internal unsafe struct TileDataEnc
{
    public TileInfo tile_info;
    public A13<A30<int>> thresh_freq_fact;
    public A13<A30<int>> thresh_freq_fact_prev;
    public A13<A30<int8_t>> mode_map;
    public FIRSTPASS_DATA fp_data;
    public VP9RowMTSync row_mt_sync;
    public int* row_base_thresh_freq_fact;
    public int sb_rows;
    public MV firstpass_top_mv;
}

internal unsafe struct RowMTInfo
{
    public JobQueueHandle job_queue_hdl;
}

internal unsafe struct TOKENLIST
{
    public TOKENEXTRA* start;
    public TOKENEXTRA* stop;
    public uint count;
}

internal unsafe struct MultiThreadHandle
{
    public int allocated_tile_rows;
    public int allocated_tile_cols;
    public int allocated_vert_unit_rows;
    public fixed int num_tile_vert_sbs[MAX_NUM_TILE_ROWS];
    public JobQueue* job_queue;
    public int jobs_per_tile_col;
    public A64<RowMTInfo> row_mt_info;
    public fixed int thread_id_to_tile_id[MAX_NUM_THREADS];
}

internal unsafe struct RD_COUNTS
{
    public A4<A2<vp9_coeff_count>> coef_counts;
    public fixed int64_t comp_pred_diff[REFERENCE_MODES];
    public fixed int64_t filter_diff[SWITCHABLE_FILTER_CONTEXTS];
}

internal unsafe struct ThreadData
{
    public MACROBLOCK mb;
    public RD_COUNTS rd_counts;
    public FRAME_COUNTS* counts;
    public PICK_MODE_CONTEXT* leaf_tree;
    public PC_TREE* pc_tree;
    public PC_TREE* pc_root;
}

internal unsafe struct ActiveMap
{
    public int enabled;
    public int update;
    public byte* map;
}

internal unsafe struct ImageStat
{
    public fixed double stat[ALL + 1];
    public double worst;
}

internal unsafe struct Vp9LevelSpec
{
    public VP9_LEVEL level;
    public uint64_t max_luma_sample_rate;
    public uint32_t max_luma_picture_size;
    public uint32_t max_luma_picture_breadth;
    public double average_bitrate;
    public double max_cpb_size;
    public double compression_ratio;
    public uint8_t max_col_tiles;
    public uint32_t min_altref_distance;
    public uint8_t max_ref_frame_buffers;
}

internal unsafe struct FrameRecord
{
    public int64_t ts;
    public uint32_t luma_samples;
    public uint32_t size;
}

internal unsafe struct FrameWindowBuffer
{
    public A128<FrameRecord> buf;
    public uint8_t start;
    public uint8_t len;
}

internal unsafe struct Vp9LevelStats
{
    public uint8_t seen_first_altref;
    public uint32_t frames_since_last_altref;
    public uint64_t total_compressed_size;
    public uint64_t total_uncompressed_size;
    public double time_encoded;
    public FrameWindowBuffer frame_window_buffer;
    public int ref_refresh_map;
}

internal unsafe struct Vp9LevelInfo
{
    public Vp9LevelStats level_stats;
    public Vp9LevelSpec level_spec;
}

internal unsafe struct LevelConstraint
{
    public int8_t level_index;
    public uint8_t fail_flag;
    public int max_frame_size;
    public double max_cpb_size;
}

internal unsafe struct ARNRFilterData
{
    public P25<YV12_BUFFER_CONFIG> frames;
    public int strength;
    public int frame_count;
    public int alt_ref_index;
    public scale_factors sf;
    public YV12_BUFFER_CONFIG* dst;
}

internal unsafe struct EncFrameBuf
{
    public int mem_valid;
    public int released;
    public YV12_BUFFER_CONFIG frame;
}

internal unsafe struct KMEANS_DATA
{
    public double value;
    public int pos;
    public int group_idx;
}

internal unsafe struct VP9_COMP
{
    public FRAME_INFO frame_info;
    public QUANTS quants;
    public ThreadData td;
    public MB_MODE_INFO_EXT* mbmi_ext_base;
    public A256<A8<int16_t>> y_dequant;
    public A256<A8<int16_t>> uv_dequant;
    public VP9_COMMON common;
    public VP9EncoderConfig oxcf;
    public lookahead_ctx* lookahead;
    public lookahead_entry* alt_ref_source;
    public YV12_BUFFER_CONFIG* Source;
    public YV12_BUFFER_CONFIG* Last_Source;
    public YV12_BUFFER_CONFIG* un_scaled_source;
    public YV12_BUFFER_CONFIG scaled_source;
    public YV12_BUFFER_CONFIG* unscaled_last_source;
    public YV12_BUFFER_CONFIG scaled_last_source;
    public YV12_BUFFER_CONFIG* raw_source_frame;
    public BLOCK_SIZE tpl_bsize;
    public A50<TplDepFrame> tpl_stats;
    public VpxTplGopStats tpl_gop_stats;
    public P8<YV12_BUFFER_CONFIG> tpl_recon_frames;
    public A8<EncFrameBuf> enc_frame_buf;
    public int kmeans_data_arr_alloc;
    public KMEANS_DATA* kmeans_data_arr;
    public int kmeans_data_size;
    public int kmeans_data_stride;
    public fixed double kmeans_ctr_ls[MAX_KMEANS_GROUPS];
    public fixed double kmeans_boundary_ls[MAX_KMEANS_GROUPS];
    public fixed int kmeans_count_ls[MAX_KMEANS_GROUPS];
    public int kmeans_ctr_num;
    public TileDataEnc* tile_data;
    public int allocated_tiles;
    public fixed int scaled_ref_idx[REFS_PER_FRAME];
    public int lst_fb_idx;
    public int gld_fb_idx;
    public int alt_fb_idx;
    public fixed int ref_fb_idx[REF_FRAMES];
    public int refresh_last_frame;
    public int refresh_golden_frame;
    public int refresh_alt_ref_frame;
    public int ext_refresh_frame_flags_pending;
    public int ext_refresh_last_frame;
    public int ext_refresh_golden_frame;
    public int ext_refresh_alt_ref_frame;
    public int ext_refresh_frame_context_pending;
    public int ext_refresh_frame_context;
    public int64_t norm_wiener_variance;
    public int64_t* mb_wiener_variance;
    public int mb_wiener_var_rows;
    public int mb_wiener_var_cols;
    public double* mi_ssim_rdmult_scaling_factors;
    public int64_t* sb_mul_scale;
    public YV12_BUFFER_CONFIG last_frame_uf;
    public A4<P64<TOKENEXTRA>> tile_tok;
    public A4<P64<TOKENLIST>> tplist;
    public int64_t ambient_err;
    public RD_CONTROL rd_ctrl;
    public RD_OPT rd;
    public CODING_CONTEXT coding_context;
    public P2<int> nmvcosts;
    public P2<int> nmvcosts_hp;
    public P2<int> nmvsadcosts;
    public P2<int> nmvsadcosts_hp;
    public int64_t last_time_stamp_seen;
    public int64_t last_end_time_stamp_seen;
    public int64_t first_time_stamp_ever;
    public RATE_CONTROL rc;
    public double framerate;
    public A8<A4<int>> interp_filter_selected;
    public vpx_codec_pkt_list* output_pkt_list;
    public A25<MBGRAPH_FRAME_STATS> mbgraph_stats;
    public int mbgraph_n_frames;
    public int static_mb_pct;
    public int ref_frame_flags;
    public SPEED_FEATURES sf;
    public uint32_t max_mv_magnitude;
    public int mv_step_param;
    public int allow_comp_inter_inter;
    public ENCODE_BREAKOUT_TYPE allow_encode_breakout;
    public int encode_breakout;
    public uint8_t* segmentation_map;
    public uint8_t* skin_map;
    public fixed int segment_encode_breakout[MAX_SEGMENTS];
    public CYCLIC_REFRESH* cyclic_refresh;
    public ActiveMap active_map;
    public delegate*<SIPSorcery.VP9.macroblock*, SIPSorcery.VP9.MV*, SIPSorcery.VP9.MV*, int, int, SIPSorcery.VP9.vp9_variance_fn_ptr_t*, int, int, int*, int*, int**, uint*, uint*, byte*, int, int, int, uint> find_fractional_mv_step;
    public scale_factors me_sf;
    public vp9_diamond_search_fn_t diamond_search_sad;
    public A13<vp9_variance_fn_ptr_t> fn_ptr;
    public TWO_PASS twopass;
    public uint8_t force_update_segmentation;
    public YV12_BUFFER_CONFIG tf_buffer;
    public void* alt_ref_aq;   // struct ALT_REF_AQ: not in the realtime build
    public int b_calculate_psnr;
    public int droppable;
    public int initial_width;
    public int initial_height;
    public int initial_mbs;
    public int last_coded_width;
    public int last_coded_height;
    public int use_svc;
    public SVC svc;
    public Diff* source_diff_var;
    public uint source_var_thresh;
    public int frames_till_next_var_check;
    public int frame_flags;
    public search_site_config ss_cfg;
    public fixed int mbmode_cost[INTRA_MODES];
    public A7<A4<uint>> inter_mode_cost;
    public A2<A10<A10<int>>> intra_uv_mode_cost;
    public A10<A10<A10<int>>> y_mode_costs;
    public A4<A3<int>> switchable_interp_costs;
    public A16<A4<int>> partition_cost;
    public A3<A2<A4<int>>> tx_size_cost;
    public int resize_pending;
    public RESIZE_STATE resize_state;
    public int external_resize;
    public int resize_scale_num;
    public int resize_scale_den;
    public int resize_avg_qp;
    public int resize_buffer_underflow;
    public int resize_count;
    public int use_skin_detection;
    public int target_level;
    public NOISE_ESTIMATE noise_estimate;
    public uint8_t* consec_zero_mv;
    public fixed int64_t vbp_thresholds[4];
    public int64_t vbp_threshold_minmax;
    public int64_t vbp_threshold_sad;
    public int64_t vbp_threshold_copy;
    public BLOCK_SIZE vbp_bsize_min;
    public int num_workers;
    public VPxWorker* workers;
    public EncWorkerData* tile_thr_data;
    public VP9LfSync lf_row_sync;
    public VP9BitstreamWorkerData* vp9_bitstream_worker_data;
    public int keep_level_stats;
    public Vp9LevelInfo level_info;
    public MultiThreadHandle multi_thread_ctxt;
    public delegate*<SIPSorcery.VP9.VP9RowMTSync*, int, int, void> row_mt_sync_read_ptr;
    public delegate*<SIPSorcery.VP9.VP9RowMTSync*, int, int, int, void> row_mt_sync_write_ptr;
    public ARNRFilterData arnr_filter_data;
    public int row_mt;
    public uint row_mt_bit_exact;
    public BLOCK_SIZE* prev_partition;
    public int8_t* prev_segment_id;
    public uint8_t* prev_variance_low;
    public uint8_t* copied_frame_cnt;
    public uint8_t max_copied_frame;
    public uint8_t last_frame_dropped;
    public uint8_t* content_state_sb_fd;
    public int compute_source_sad_onepass;
    public int compute_frame_low_motion_onepass;
    public LevelConstraint level_constraint;
    public uint8_t* count_arf_frame_usage;
    public uint8_t* count_lastgolden_frame_usage;
    public int multi_layer_arf;
    public vpx_roi_map_t roi;
    public LOOPFILTER_CONTROL loopfilter_ctrl;
    public EXT_RATECTRL ext_ratectrl;
    public int fixed_qp_onepass;
    public MODE deadline_mode_previous_frame;
    public int disable_scene_detection_rtc_ratectrl;
}

internal unsafe struct ENCODE_FRAME_RESULT
{
    public int show_idx;
    public FRAME_UPDATE_TYPE update_type;
    public int quantize_index;
}
