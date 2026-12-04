//-----------------------------------------------------------------------------
// Filename: vp9_encodeframe.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_encodeframe.h
//  - vp9/encoder/vp9_encodeframe.c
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

internal static unsafe partial class vp9_encodeframe
{
    // ---- vp9_encodeframe.h ----

    // Constants used in SOURCE_VAR_BASED_PARTITION
    internal const int VAR_HIST_MAX_BG_VAR = 1000;
    internal const int VAR_HIST_FACTOR = 10;
    internal const int VAR_HIST_BINS = (VAR_HIST_MAX_BG_VAR / VAR_HIST_FACTOR + 1);
    internal const int VAR_HIST_LARGE_CUT_OFF = 75;
    internal const int VAR_HIST_SMALL_CUT_OFF = 45;

    // ---- vp9_encodeframe.c ----

    // This is used as a reference when computing the source variance for the
    //  purpose of activity masking.
    // Eventually this should be replaced by custom no-reference routines,
    //  which will be faster.
    private static readonly uint8_t* VP9_VAR_OFFS = Tab.U8(
        128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
        128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
        128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128,
        128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128, 128);

    internal static uint vp9_get_sby_variance(VP9_COMP* cpi, buf_2d* @ref, BLOCK_SIZE bs)
    {
  uint sse;
  uint var = cpi->fn_ptr[bs].vf(@ref->buf, @ref->stride, VP9_VAR_OFFS, 0, &sse);
  return var;
}

    internal static uint vp9_get_sby_perpixel_variance(VP9_COMP* cpi, buf_2d* @ref, BLOCK_SIZE bs)
    {
  return ROUND_POWER_OF_TWO(vp9_get_sby_variance(cpi, @ref, bs),
                            num_pels_log2_lookup[bs]);
}

    private static void set_segment_index(VP9_COMP* cpi, MACROBLOCK* x, int mi_row, int mi_col, BLOCK_SIZE bsize, int segment_index)
    {
  VP9_COMMON* cm = &cpi->common;
  segmentation* seg = &cm->seg;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];

  AQ_MODE aq_mode = cpi->oxcf.aq_mode;
  uint8_t* map = ((seg->update_map) != 0) ? cpi->segmentation_map : cm->last_frame_seg_map;

  // Initialize the segmentation index as 0.
  mi->segment_id = 0;

  // Skip the rest if AQ mode is disabled.
  if ((seg->enabled) == 0) return;

  switch (aq_mode) {
    case CYCLIC_REFRESH_AQ:
      mi->segment_id = (sbyte)(get_segment_id(cm, map, bsize, mi_row, mi_col));
      break;
    case LOOKAHEAD_AQ:
      mi->segment_id = (sbyte)(get_segment_id(cm, map, bsize, mi_row, mi_col));
      break;
    case PSNR_AQ: mi->segment_id = (sbyte)segment_index; break;
    case PERCEPTUAL_AQ: mi->segment_id = (sbyte)(x->segment_id); break;
    default:
      // NO_AQ or PSNR_AQ
      break;
  }

  // Set segment index if ROI map or active_map is enabled.
  if (((cpi->roi.enabled) != 0) || ((cpi->active_map.enabled) != 0))
    mi->segment_id = (sbyte)(get_segment_id(cm, map, bsize, mi_row, mi_col));

  vp9_init_plane_quantizers(cpi, x);
}

    // Lighter version of set_offsets that only sets the mode info
    // pointers.
    private static void set_mode_info_offsets(VP9_COMMON* cm, MACROBLOCK* x, MACROBLOCKD* xd, int mi_row, int mi_col)
    {
  int idx_str = xd->mi_stride * mi_row + mi_col;
  xd->mi = cm->mi_grid_visible + idx_str;
  xd->mi[0] = cm->mi + idx_str;
  x->mbmi_ext = x->mbmi_ext_base + (mi_row * cm->mi_cols + mi_col);
}

    private static void set_ssim_rdmult(VP9_COMP* cpi, MACROBLOCK* x, BLOCK_SIZE bsize, int mi_row, int mi_col, int* rdmult)
    {
  VP9_COMMON* cm = &cpi->common;

  int bsize_base = BLOCK_16X16;
  int num_8x8_w = num_8x8_blocks_wide_lookup[bsize_base];
  int num_8x8_h = num_8x8_blocks_high_lookup[bsize_base];
  int num_cols = (cm->mi_cols + num_8x8_w - 1) / num_8x8_w;
  int num_rows = (cm->mi_rows + num_8x8_h - 1) / num_8x8_h;
  int num_bcols = (num_8x8_blocks_wide_lookup[bsize] + num_8x8_w - 1) / num_8x8_w;
  int num_brows = (num_8x8_blocks_high_lookup[bsize] + num_8x8_h - 1) / num_8x8_h;
  int row; int col;
  double num_of_mi = 0.0;
  double geom_mean_of_scale = 0.0;

  Debug.Assert(cpi->oxcf.tuning == VP8_TUNE_SSIM);

  for (row = mi_row / num_8x8_w;
       row < num_rows && row < mi_row / num_8x8_w + num_brows; ++row) {
    for (col = mi_col / num_8x8_h;
         col < num_cols && col < mi_col / num_8x8_h + num_bcols; ++col) {
      int index = row * num_cols + col;
      geom_mean_of_scale += log(cpi->mi_ssim_rdmult_scaling_factors[index]);
      num_of_mi += 1.0;
    }
  }
  geom_mean_of_scale = exp(geom_mean_of_scale / num_of_mi);

  *rdmult = (int)((double)(*rdmult) * geom_mean_of_scale);
  *rdmult = VPXMAX(*rdmult, 0);
  set_error_per_bit(x, *rdmult);
  ;
}

    private static void set_offsets(VP9_COMP* cpi, TileInfo* tile, MACROBLOCK* x, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  VP9_COMMON* cm = &cpi->common;
  VP9EncoderConfig* oxcf = &cpi->oxcf;
  MACROBLOCKD* xd = &x->e_mbd;
  int mi_width = num_8x8_blocks_wide_lookup[bsize];
  int mi_height = num_8x8_blocks_high_lookup[bsize];
  MvLimits* mv_limits = &x->mv_limits;

  set_skip_context(xd, mi_row, mi_col);

  set_mode_info_offsets(cm, x, xd, mi_row, mi_col);

  // Set up destination pointers.
  vp9_setup_dst_planes((macroblockd_plane*)&(xd->plane), get_frame_new_buffer(cm), mi_row, mi_col);

  // Set up limit values for MV components.
  // Mv beyond the range do not produce new/different prediction block.
  mv_limits->row_min = -(((mi_row + mi_height) * MI_SIZE) + VP9_INTERP_EXTEND);
  mv_limits->col_min = -(((mi_col + mi_width) * MI_SIZE) + VP9_INTERP_EXTEND);
  mv_limits->row_max = (cm->mi_rows - mi_row) * MI_SIZE + VP9_INTERP_EXTEND;
  mv_limits->col_max = (cm->mi_cols - mi_col) * MI_SIZE + VP9_INTERP_EXTEND;

  // Set up distance of MB to edge of frame in 1/8th pel units.
  Debug.Assert(((mi_col & (mi_width - 1)) == 0) && ((mi_row & (mi_height - 1)) == 0));
  set_mi_row_col(xd, tile, mi_row, mi_height, mi_col, mi_width, cm->mi_rows,
                 cm->mi_cols);

  // Set up source buffers.
  vp9_setup_src_planes(x, cpi->Source, mi_row, mi_col);

  // R/D setup.
  x->rddiv = cpi->rd.RDDIV;
  x->rdmult = cpi->rd.RDMULT;
  if (oxcf->tuning == VP8_TUNE_SSIM) {
    set_ssim_rdmult(cpi, x, bsize, mi_row, mi_col, &x->rdmult);
  }

  // required by vp9_append_sub8x8_mvs_for_idx() and vp9_find_best_ref_mvs()
  xd->tile = *tile;
}

    private static void duplicate_mode_info_in_sb(VP9_COMMON* cm, MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  int block_width = VPXMIN(num_8x8_blocks_wide_lookup[bsize], cm->mi_cols - mi_col);
  int block_height = VPXMIN(num_8x8_blocks_high_lookup[bsize], cm->mi_rows - mi_row);
  int mi_stride = xd->mi_stride;
  MODE_INFO* src_mi = xd->mi[0];
  int i; int j;

  for (j = 0; j < block_height; ++j)
    for (i = 0; i < block_width; ++i) xd->mi[j * mi_stride + i] = src_mi;
}

    private static void set_block_size(VP9_COMP* cpi, MACROBLOCK* x, MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  if (cpi->common.mi_cols > mi_col && cpi->common.mi_rows > mi_row) {
    set_mode_info_offsets(&cpi->common, x, xd, mi_row, mi_col);
    xd->mi[0]->sb_type = bsize;
  }
}









    // enum TREE_LEVEL
    internal const int V16X16 = 0;
    internal const int V32X32 = 1;
    internal const int V64X64 = 2;

    private static void tree_to_node(void* data, BLOCK_SIZE bsize, variance_node* node)
    {
  int i;
  node->part_variances = null;
  switch (bsize) {
    case BLOCK_64X64: {
      v64x64* vt = (v64x64 *)data;
      node->part_variances = &vt->part_variances;
      for (i = 0; i < 4; i++)
        node->split[i] = addr(ref vt->split[i].part_variances.none);
      break;
    }
    case BLOCK_32X32: {
      v32x32* vt = (v32x32 *)data;
      node->part_variances = &vt->part_variances;
      for (i = 0; i < 4; i++)
        node->split[i] = addr(ref vt->split[i].part_variances.none);
      break;
    }
    case BLOCK_16X16: {
      v16x16* vt = (v16x16 *)data;
      node->part_variances = &vt->part_variances;
      for (i = 0; i < 4; i++)
        node->split[i] = addr(ref vt->split[i].part_variances.none);
      break;
    }
    case BLOCK_8X8: {
      v8x8* vt = (v8x8 *)data;
      node->part_variances = &vt->part_variances;
      for (i = 0; i < 4; i++)
        node->split[i] = addr(ref vt->split[i].part_variances.none);
      break;
    }
    default: {
      v4x4* vt = (v4x4 *)data;
      Debug.Assert(bsize == BLOCK_4X4);
      node->part_variances = &vt->part_variances;
      for (i = 0; i < 4; i++) node->split[i] = addr(ref vt->split[i]);
      break;
    }
  }
}

    // Set variance values given sum square error, sum error, count.
    private static void fill_variance(uint32_t s2, int32_t s, int c, Var* v)
    {
  v->sum_square_error = s2;
  v->sum_error = s;
  v->log2_count = c;
}

    private static void get_variance(Var* v)
    {
  v->variance =
      (int)(256 * (v->sum_square_error -
                   (uint32_t)(((int64_t)v->sum_error * v->sum_error) >>
                              v->log2_count)) >>
            v->log2_count);
}

    private static void sum_2_variances(Var* a, Var* b, Var* r)
    {
  Debug.Assert(a->log2_count == b->log2_count);
  fill_variance(a->sum_square_error + b->sum_square_error,
                a->sum_error + b->sum_error, a->log2_count + 1, r);
}

    private static void fill_variance_tree(void* data, BLOCK_SIZE bsize)
    {
  variance_node node;
  memset(&node, 0, sizeof(variance_node));
  tree_to_node(data, bsize, &node);
  sum_2_variances(node.split[0], node.split[1], addr(ref node.part_variances->horz[0]));
  sum_2_variances(node.split[2], node.split[3], addr(ref node.part_variances->horz[1]));
  sum_2_variances(node.split[0], node.split[2], addr(ref node.part_variances->vert[0]));
  sum_2_variances(node.split[1], node.split[3], addr(ref node.part_variances->vert[1]));
  sum_2_variances(addr(ref node.part_variances->vert[0]), addr(ref node.part_variances->vert[1]),
                  &node.part_variances->none);
}

    private static int set_vt_partitioning(VP9_COMP* cpi, MACROBLOCK* x, MACROBLOCKD* xd, void* data, BLOCK_SIZE bsize, int mi_row, int mi_col, int64_t threshold, BLOCK_SIZE bsize_min, int force_split)
    {
  VP9_COMMON* cm = &cpi->common;
  variance_node vt;
  int block_width = num_8x8_blocks_wide_lookup[bsize];
  int block_height = num_8x8_blocks_high_lookup[bsize];

  Debug.Assert(block_height == block_width);
  tree_to_node(data, bsize, &vt);

  if (force_split == 1) return 0;

  // For bsize=bsize_min (16x16/8x8 for 8x8/4x4 downsampling), select if
  // variance is below threshold, otherwise split will be selected.
  // No check for vert/horiz split as too few samples for variance.
  if (bsize == bsize_min) {
    // Variance already computed to set the force_split.
    if ((frame_is_intra_only(cm)) != 0) get_variance(&vt.part_variances->none);
    if (mi_col + block_width / 2 < cm->mi_cols &&
        mi_row + block_height / 2 < cm->mi_rows &&
        vt.part_variances->none.variance < threshold) {
      set_block_size(cpi, x, xd, mi_row, mi_col, bsize);
      return 1;
    }
    return 0;
  } else if (bsize > bsize_min) {
    // Variance already computed to set the force_split.
    if ((frame_is_intra_only(cm)) != 0) get_variance(&vt.part_variances->none);
    // For key frame: take split for bsize above 32X32 or very high variance.
    if (((frame_is_intra_only(cm)) != 0) &&
        (bsize > BLOCK_32X32 ||
         vt.part_variances->none.variance > (threshold << 4))) {
      return 0;
    }
    // If variance is low, take the bsize (no split).
    if (mi_col + block_width / 2 < cm->mi_cols &&
        mi_row + block_height / 2 < cm->mi_rows &&
        vt.part_variances->none.variance < threshold) {
      set_block_size(cpi, x, xd, mi_row, mi_col, bsize);
      return 1;
    }

    // Check vertical split.
    if (mi_row + block_height / 2 < cm->mi_rows) {
      BLOCK_SIZE subsize = get_subsize(bsize, PARTITION_VERT);
      get_variance(addr(ref vt.part_variances->vert[0]));
      get_variance(addr(ref vt.part_variances->vert[1]));
      if (vt.part_variances->vert[0].variance < threshold &&
          vt.part_variances->vert[1].variance < threshold &&
          get_plane_block_size(subsize, addr(ref xd->plane[1])) < BLOCK_INVALID) {
        set_block_size(cpi, x, xd, mi_row, mi_col, subsize);
        set_block_size(cpi, x, xd, mi_row, mi_col + block_width / 2, subsize);
        return 1;
      }
    }
    // Check horizontal split.
    if (mi_col + block_width / 2 < cm->mi_cols) {
      BLOCK_SIZE subsize = get_subsize(bsize, PARTITION_HORZ);
      get_variance(addr(ref vt.part_variances->horz[0]));
      get_variance(addr(ref vt.part_variances->horz[1]));
      if (vt.part_variances->horz[0].variance < threshold &&
          vt.part_variances->horz[1].variance < threshold &&
          get_plane_block_size(subsize, addr(ref xd->plane[1])) < BLOCK_INVALID) {
        set_block_size(cpi, x, xd, mi_row, mi_col, subsize);
        set_block_size(cpi, x, xd, mi_row + block_height / 2, mi_col, subsize);
        return 1;
      }
    }

    return 0;
  }
  return 0;
}

    private static int64_t scale_part_thresh_sumdiff(int64_t threshold_base, int speed, int width, int height, int content_state)
    {
  if (speed >= 8) {
    if (width <= 640 && height <= 480)
      return (5 * threshold_base) >> 2;
    else if ((content_state == kLowSadLowSumdiff) ||
             (content_state == kHighSadLowSumdiff) ||
             (content_state == kLowVarHighSumdiff))
      return (5 * threshold_base) >> 2;
  } else if (speed == 7) {
    if ((content_state == kLowSadLowSumdiff) ||
        (content_state == kHighSadLowSumdiff) ||
        (content_state == kLowVarHighSumdiff)) {
      return (5 * threshold_base) >> 2;
    }
  }
  return threshold_base;
}

    // Set the variance split thresholds for following the block sizes:
    // 0 - threshold_64x64, 1 - threshold_32x32, 2 - threshold_16x16,
    // 3 - vbp_threshold_8x8. vbp_threshold_8x8 (to split to 4x4 partition) is
    // currently only used on key frame.
    private static void set_vbp_thresholds(VP9_COMP* cpi, int64_t* thresholds, int q, int content_state)
    {
  VP9_COMMON* cm = &cpi->common;
  int is_key_frame = frame_is_intra_only(cm);
  int threshold_multiplier = (is_key_frame != 0) ? 20 : cpi->sf.variance_part_thresh_mult;
  int64_t threshold_base = (int64_t)(threshold_multiplier * cpi->y_dequant[q][1]);

  if (is_key_frame != 0) {
    thresholds[0] = threshold_base;
    thresholds[1] = threshold_base >> 2;
    thresholds[2] = threshold_base >> 2;
    thresholds[3] = threshold_base << 2;
  } else {
    // Increase base variance threshold based on estimated noise level.
    if (((cpi->noise_estimate.enabled) != 0) && cm->width >= 640 && cm->height >= 480) {
      NOISE_LEVEL noise_level = vp9_noise_estimate_extract_level(&cpi->noise_estimate);
      if (noise_level == kHigh)
        threshold_base = 3 * threshold_base;
      else if (noise_level == kMedium)
        threshold_base = threshold_base << 1;
      else if (noise_level < kLow)
        threshold_base = (7 * threshold_base) >> 3;
    }
    // Increase base variance threshold based on content_state/sum_diff level.
    threshold_base = scale_part_thresh_sumdiff(
        threshold_base, cpi->oxcf.speed, cm->width, cm->height, content_state);
    thresholds[0] = threshold_base;
    thresholds[2] = threshold_base << cpi->oxcf.speed;
    if (cm->width >= 1280 && cm->height >= 720 && cpi->oxcf.speed < 7)
      thresholds[2] = thresholds[2] << 1;
    if (cm->width <= 352 && cm->height <= 288) {
      thresholds[0] = threshold_base >> 3;
      thresholds[1] = threshold_base >> 1;
      thresholds[2] = threshold_base << 3;
      if (cpi->rc.avg_frame_qindex[INTER_FRAME] > 220)
        thresholds[2] = thresholds[2] << 2;
      else if (cpi->rc.avg_frame_qindex[INTER_FRAME] > 200)
        thresholds[2] = thresholds[2] << 1;
    } else if (cm->width < 1280 && cm->height < 720) {
      thresholds[1] = (5 * threshold_base) >> 2;
    } else if (cm->width < 1920 && cm->height < 1080) {
      thresholds[1] = threshold_base << 1;
    } else {
      thresholds[1] = (5 * threshold_base) >> 1;
    }
    if ((cpi->sf.disable_16x16part_nonkey) != 0) thresholds[2] = INT64_MAX;
  }
}

    internal static void vp9_set_variance_partition_thresholds(VP9_COMP* cpi, int q, int content_state)
    {
  VP9_COMMON* cm = &cpi->common;
  SPEED_FEATURES* sf = &cpi->sf;
  int is_key_frame = frame_is_intra_only(cm);
  if (sf->partition_search_type != VAR_BASED_PARTITION &&
      sf->partition_search_type != REFERENCE_PARTITION) {
    return;
  } else {
    set_vbp_thresholds(cpi, cpi->vbp_thresholds, q, content_state);
    // The thresholds below are not changed locally.
    if (is_key_frame != 0) {
      cpi->vbp_threshold_sad = 0;
      cpi->vbp_threshold_copy = 0;
      cpi->vbp_bsize_min = BLOCK_8X8;
    } else {
      if (cm->width <= 352 && cm->height <= 288)
        cpi->vbp_threshold_sad = 10;
      else
        cpi->vbp_threshold_sad = (cpi->y_dequant[q][1] << 1) > 1000
                                     ? (cpi->y_dequant[q][1] << 1)
                                     : 1000;
      cpi->vbp_bsize_min = BLOCK_16X16;
      if (cm->width <= 352 && cm->height <= 288)
        cpi->vbp_threshold_copy = 4000;
      else if (cm->width <= 640 && cm->height <= 360)
        cpi->vbp_threshold_copy = 8000;
      else
        cpi->vbp_threshold_copy = (cpi->y_dequant[q][1] << 3) > 8000
                                      ? (cpi->y_dequant[q][1] << 3)
                                      : 8000;
      if (((cpi->rc.high_source_sad) != 0) ||
          (((cpi->use_svc) != 0) && ((cpi->svc.high_source_sad_superframe) != 0))) {
        cpi->vbp_threshold_sad = 0;
        cpi->vbp_threshold_copy = 0;
      }
    }
    cpi->vbp_threshold_minmax = 15 + (q >> 3);
  }
}

    // Compute the minmax over the 8x8 subblocks.
    private static int compute_minmax_8x8(uint8_t* s, int sp, uint8_t* d, int dp, int x16_idx, int y16_idx, int pixels_wide, int pixels_high)
    {
  int k;
  int minmax_max = 0;
  int minmax_min = 255;
  // Loop over the 4 8x8 subblocks.
  for (k = 0; k < 4; k++) {
    int x8_idx = x16_idx + ((k & 1) << 3);
    int y8_idx = y16_idx + ((k >> 1) << 3);
    int min = 0;
    int max = 0;
    if (x8_idx < pixels_wide && y8_idx < pixels_high) {
      vpx_minmax_8x8_simd(s + y8_idx * sp + x8_idx, sp, d + y8_idx * dp + x8_idx, dp,
                     &min, &max);
      if ((max - min) > minmax_max) minmax_max = (max - min);
      if ((max - min) < minmax_min) minmax_min = (max - min);
    }
  }
  return (minmax_max - minmax_min);
}

    private static void fill_variance_4x4avg(uint8_t* s, int sp, uint8_t* d, int dp, int x8_idx, int y8_idx, v8x8* vst, int pixels_wide, int pixels_high, int is_key_frame)
    {
  int k;
  for (k = 0; k < 4; k++) {
    int x4_idx = x8_idx + ((k & 1) << 2);
    int y4_idx = y8_idx + ((k >> 1) << 2);
    uint sse = 0;
    int sum = 0;
    if (x4_idx < pixels_wide && y4_idx < pixels_high) {
      int s_avg;
      int d_avg = 128;
      s_avg = (int)(vpx_avg_4x4_simd(s + y4_idx * sp + x4_idx, sp));
      if (is_key_frame == 0) d_avg = (int)(vpx_avg_4x4_simd(d + y4_idx * dp + x4_idx, dp));
      sum = s_avg - d_avg;
      sse = (uint)(sum * sum);
    }
    fill_variance(sse, sum, 0, addr(ref vst->split[k].part_variances.none));
  }
}

    private static void fill_variance_8x8avg(uint8_t* s, int sp, uint8_t* d, int dp, int x16_idx, int y16_idx, v16x16* vst, int pixels_wide, int pixels_high, int is_key_frame)
    {
  int k;
  for (k = 0; k < 4; k++) {
    int x8_idx = x16_idx + ((k & 1) << 3);
    int y8_idx = y16_idx + ((k >> 1) << 3);
    uint sse = 0;
    int sum = 0;
    if (x8_idx < pixels_wide && y8_idx < pixels_high) {
      int s_avg;
      int d_avg = 128;
      s_avg = (int)(vpx_avg_8x8_simd(s + y8_idx * sp + x8_idx, sp));
      if (is_key_frame == 0) d_avg = (int)(vpx_avg_8x8_simd(d + y8_idx * dp + x8_idx, dp));
      sum = s_avg - d_avg;
      sse = (uint)(sum * sum);
    }
    fill_variance(sse, sum, 0, addr(ref vst->split[k].part_variances.none));
  }
}

    // Check if most of the superblock is skin content, and if so, force split to
    // 32x32, and set x->sb_is_skin for use in mode selection.
    private static int skin_sb_split(VP9_COMP* cpi, int low_res, int mi_row, int mi_col, int* force_split)
    {
  VP9_COMMON* cm = &cpi->common;
  // Avoid checking superblocks on/near boundary and avoid low resolutions.
  // Note superblock may still pick 64X64 if y_sad is very small
  // (i.e., y_sad < cpi->vbp_threshold_sad) below. For now leave this as is.
  if ((low_res == 0) && (mi_col >= 8 && mi_col + 8 < cm->mi_cols && mi_row >= 8 &&
                   mi_row + 8 < cm->mi_rows)) {
    int num_16x16_skin = 0;
    int num_16x16_nonskin = 0;
    int block_index = mi_row * cm->mi_cols + mi_col;
    int bw = num_8x8_blocks_wide_lookup[BLOCK_64X64];
    int bh = num_8x8_blocks_high_lookup[BLOCK_64X64];
    int xmis = VPXMIN(cm->mi_cols - mi_col, bw);
    int ymis = VPXMIN(cm->mi_rows - mi_row, bh);
    // Loop through the 16x16 sub-blocks.
    int i; int j;
    for (i = 0; i < ymis; i += 2) {
      for (j = 0; j < xmis; j += 2) {
        int bl_index = block_index + i * cm->mi_cols + j;
        int is_skin = cpi->skin_map[bl_index];
        num_16x16_skin += is_skin;
        num_16x16_nonskin += (1 - is_skin);
        if (num_16x16_nonskin > 3) {
          // Exit loop if at least 4 of the 16x16 blocks are not skin.
          i = ymis;
          break;
        }
      }
    }
    if (num_16x16_skin > 12) {
      *force_split = 1;
      return 1;
    }
  }
  return 0;
}

    private static void set_low_temp_var_flag(VP9_COMP* cpi, MACROBLOCK* x, MACROBLOCKD* xd, v64x64* vt, int64_t* thresholds, MV_REFERENCE_FRAME ref_frame_partition, int mi_col, int mi_row)
    {
  A2<int>* idx = stackalloc A2<int>[4];
  int i; int j;
  VP9_COMMON* cm = &cpi->common;
  int mv_thr = cm->width > 640 ? 8 : 4;
  // Check temporal variance for bsize >= 16x16, if LAST_FRAME was selected and
  // int_pro mv is small. If the temporal variance is small set the flag
  // variance_low for the block. The variance threshold can be adjusted, the
  // higher the more aggressive.
  if (ref_frame_partition == LAST_FRAME &&
      (cpi->sf.short_circuit_low_temp_var == 1 ||
       (xd->mi[0]->mv[0].as_mv.col < mv_thr &&
        xd->mi[0]->mv[0].as_mv.col > -mv_thr &&
        xd->mi[0]->mv[0].as_mv.row < mv_thr &&
        xd->mi[0]->mv[0].as_mv.row > -mv_thr))) {
    if (xd->mi[0]->sb_type == BLOCK_64X64) {
      if ((vt->part_variances).none.variance < (thresholds[0] >> 1))
        x->variance_low[0] = 1;
    } else if (xd->mi[0]->sb_type == BLOCK_64X32) {
      for (i = 0; i < 2; i++) {
        if (vt->part_variances.horz[i].variance < (thresholds[0] >> 2))
          x->variance_low[i + 1] = 1;
      }
    } else if (xd->mi[0]->sb_type == BLOCK_32X64) {
      for (i = 0; i < 2; i++) {
        if (vt->part_variances.vert[i].variance < (thresholds[0] >> 2))
          x->variance_low[i + 3] = 1;
      }
    } else {
      for (i = 0; i < 4; i++) {
        ((int*)idx)[0] = 0; ((int*)idx)[1] = 0; ((int*)idx)[2] = 0; ((int*)idx)[3] = 4; ((int*)idx)[4] = 4; ((int*)idx)[5] = 0; ((int*)idx)[6] = 4; ((int*)idx)[7] = 4;
        int idx_str = cm->mi_stride * (mi_row + idx[i][0]) + mi_col + idx[i][1];
        MODE_INFO** this_mi = cm->mi_grid_visible + idx_str;

        if (cm->mi_cols <= mi_col + idx[i][1] ||
            cm->mi_rows <= mi_row + idx[i][0])
          continue;

        if ((*this_mi)->sb_type == BLOCK_32X32) {
          int64_t threshold_32x32 = (cpi->sf.short_circuit_low_temp_var == 1 ||
                                     cpi->sf.short_circuit_low_temp_var == 3)
                                        ? ((5 * thresholds[1]) >> 3)
                                        : (thresholds[1] >> 1);
          if (vt->split[i].part_variances.none.variance < threshold_32x32)
            x->variance_low[i + 5] = 1;
        } else if (cpi->sf.short_circuit_low_temp_var >= 2) {
          // For 32x16 and 16x32 blocks, the flag is set on each 16x16 block
          // inside.
          if ((*this_mi)->sb_type == BLOCK_16X16 ||
              (*this_mi)->sb_type == BLOCK_32X16 ||
              (*this_mi)->sb_type == BLOCK_16X32) {
            for (j = 0; j < 4; j++) {
              if (vt->split[i].split[j].part_variances.none.variance <
                  (thresholds[2] >> 8))
                x->variance_low[(i << 2) + j + 9] = 1;
            }
          }
        }
      }
    }
  }
}

    private static void copy_partitioning_helper(VP9_COMP* cpi, MACROBLOCK* x, MACROBLOCKD* xd, BLOCK_SIZE bsize, int mi_row, int mi_col)
    {
  VP9_COMMON* cm = &cpi->common;
  BLOCK_SIZE* prev_part = cpi->prev_partition;
  int start_pos = mi_row * cm->mi_stride + mi_col;

  int bsl = b_width_log2_lookup[bsize];
  int bs = (1 << bsl) >> 2;
  BLOCK_SIZE subsize;
  PARTITION_TYPE partition;

  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  partition = partition_lookup[bsl][prev_part[start_pos]];
  subsize = get_subsize(bsize, partition);

  if (subsize < BLOCK_8X8) {
    set_block_size(cpi, x, xd, mi_row, mi_col, bsize);
  } else {
    switch (partition) {
      case PARTITION_NONE:
        set_block_size(cpi, x, xd, mi_row, mi_col, bsize);
        break;
      case PARTITION_HORZ:
        set_block_size(cpi, x, xd, mi_row, mi_col, subsize);
        set_block_size(cpi, x, xd, mi_row + bs, mi_col, subsize);
        break;
      case PARTITION_VERT:
        set_block_size(cpi, x, xd, mi_row, mi_col, subsize);
        set_block_size(cpi, x, xd, mi_row, mi_col + bs, subsize);
        break;
      default:
        Debug.Assert(partition == PARTITION_SPLIT);
        copy_partitioning_helper(cpi, x, xd, subsize, mi_row, mi_col);
        copy_partitioning_helper(cpi, x, xd, subsize, mi_row + bs, mi_col);
        copy_partitioning_helper(cpi, x, xd, subsize, mi_row, mi_col + bs);
        copy_partitioning_helper(cpi, x, xd, subsize, mi_row + bs, mi_col + bs);
        break;
    }
  }
}

    private static int copy_partitioning(VP9_COMP* cpi, MACROBLOCK* x, MACROBLOCKD* xd, int mi_row, int mi_col, int segment_id, int sb_offset)
    {
  int svc_copy_allowed = 1;
  int frames_since_key_thresh = 1;
  if ((cpi->use_svc) != 0) {
    // For SVC, don't allow copy if base spatial layer is key frame, or if
    // frame is not a temporal enhancement layer frame.
    int layer = ((0) + ( cpi->svc.temporal_layer_id));
    LAYER_CONTEXT* lc = addr(ref cpi->svc.layer_context[layer]);
    if (((lc->is_key_frame) != 0) || ((cpi->svc.non_reference_frame) == 0)) svc_copy_allowed = 0;
    frames_since_key_thresh = cpi->svc.number_spatial_layers << 1;
  }
  if (cpi->rc.frames_since_key > frames_since_key_thresh && (svc_copy_allowed != 0) &&
      ((cpi->resize_pending) == 0) && segment_id == CR_SEGMENT_ID_BASE &&
      cpi->prev_segment_id[sb_offset] == CR_SEGMENT_ID_BASE &&
      cpi->copied_frame_cnt[sb_offset] < cpi->max_copied_frame) {
    if (cpi->prev_partition != null) {
      copy_partitioning_helper(cpi, x, xd, BLOCK_64X64, mi_row, mi_col);
      cpi->copied_frame_cnt[sb_offset] += 1;
      memcpy(x->variance_low, &(cpi->prev_variance_low[sb_offset * 25]),
             (25 * sizeof(uint8_t)));
      return 1;
    }
  }

  return 0;
}

    // Set the partition for mi_col/row_high (current resolution) based on
    // the previous spatial layer (mi_col/row). Returns 0 if partition is set,
    // returns 1 if no scale partitioning is done. Return 1 means the variance
    // partitioning will be used.
    private static int scale_partitioning_svc(VP9_COMP* cpi, MACROBLOCK* x, MACROBLOCKD* xd, BLOCK_SIZE bsize, int mi_row, int mi_col, int mi_row_high, int mi_col_high)
    {
  VP9_COMMON* cm = &cpi->common;
  SVC* svc = &cpi->svc;
  BLOCK_SIZE* prev_part = svc->prev_partition_svc;
  // Variables with _high are for higher resolution.
  int bsize_high = 0;
  int subsize_high = 0;
  int bsl = b_width_log2_lookup[bsize];
  int bs = (1 << bsl) >> 2;
  int has_rows = (((mi_row_high + bs) < cm->mi_rows) ? 1 : 0);
  int has_cols = (((mi_col_high + bs) < cm->mi_cols) ? 1 : 0);

  int start_pos;
  BLOCK_SIZE bsize_low;
  PARTITION_TYPE partition_high;

  // If the lower layer frame is outside the boundary (this can happen for
  // odd size resolutions) then do not scale partitioning from the lower
  // layer. Do variance based partitioning instead (return 1).
  if (mi_row >= svc->mi_rows[svc->spatial_layer_id - 1] ||
      mi_col >= svc->mi_cols[svc->spatial_layer_id - 1])
    return 1;

  // Do not scale partitioning from lower layers on the boundary. Do
  // variance based partitioning instead (return 1).
  if ((has_rows == 0) || (has_cols == 0)) return 1;

  // Find corresponding (mi_col/mi_row) block down-scaled by 2x2.
  start_pos = mi_row * (svc->mi_stride[svc->spatial_layer_id - 1]) + mi_col;
  bsize_low = prev_part[start_pos];

  // For reference frames: return 1 (do variance-based partitioning) if the
  // superblock is not low source sad and lower-resoln bsize is below 32x32.
  if (((cpi->svc.non_reference_frame) == 0) && ((x->skip_low_source_sad) == 0) &&
      bsize_low < BLOCK_32X32)
    return 1;

  // Scale up block size by 2x2. Force 64x64 for size larger than 32x32.
  if (bsize_low < BLOCK_32X32) {
    bsize_high = bsize_low + 3;
  } else if (bsize_low >= BLOCK_32X32) {
    bsize_high = BLOCK_64X64;
  }

  partition_high = partition_lookup[bsl][bsize_high];
  subsize_high = get_subsize(bsize, partition_high);

  if (subsize_high < BLOCK_8X8) {
    set_block_size(cpi, x, xd, mi_row_high, mi_col_high, (byte)bsize_high);
  } else {
    switch (partition_high) {
      case PARTITION_NONE:
        set_block_size(cpi, x, xd, mi_row_high, mi_col_high, (byte)bsize_high);
        break;
      case PARTITION_HORZ:
        set_block_size(cpi, x, xd, mi_row_high, mi_col_high, (byte)subsize_high);
        if (subsize_high < BLOCK_64X64)
          set_block_size(cpi, x, xd, mi_row_high + bs, mi_col_high,
                         (byte)subsize_high);
        break;
      case PARTITION_VERT:
        set_block_size(cpi, x, xd, mi_row_high, mi_col_high, (byte)subsize_high);
        if (subsize_high < BLOCK_64X64)
          set_block_size(cpi, x, xd, mi_row_high, mi_col_high + bs,
                         (byte)subsize_high);
        break;
      default:
        Debug.Assert(partition_high == PARTITION_SPLIT);
        if ((scale_partitioning_svc(cpi, x, xd, (byte)subsize_high, mi_row, mi_col,
                                   mi_row_high, mi_col_high)) != 0)
          return 1;
        if ((scale_partitioning_svc(cpi, x, xd, (byte)subsize_high, mi_row + (bs >> 1),
                                   mi_col, mi_row_high + bs, mi_col_high)) != 0)
          return 1;
        if ((scale_partitioning_svc(cpi, x, xd, (byte)subsize_high, mi_row,
                                   mi_col + (bs >> 1), mi_row_high,
                                   mi_col_high + bs)) != 0)
          return 1;
        if ((scale_partitioning_svc(cpi, x, xd, (byte)subsize_high, mi_row + (bs >> 1),
                                   mi_col + (bs >> 1), mi_row_high + bs,
                                   mi_col_high + bs)) != 0)
          return 1;
        break;
    }
  }

  return 0;
}

    private static void update_partition_svc(VP9_COMP* cpi, BLOCK_SIZE bsize, int mi_row, int mi_col)
    {
  VP9_COMMON* cm = &cpi->common;
  BLOCK_SIZE* prev_part = cpi->svc.prev_partition_svc;
  int start_pos = mi_row * cm->mi_stride + mi_col;
  int bsl = b_width_log2_lookup[bsize];
  int bs = (1 << bsl) >> 2;
  BLOCK_SIZE subsize;
  PARTITION_TYPE partition;
  MODE_INFO* mi = null;
  int xx; int yy;

  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  mi = cm->mi_grid_visible[start_pos];
  partition = partition_lookup[bsl][mi->sb_type];
  subsize = get_subsize(bsize, partition);
  if (subsize < BLOCK_8X8) {
    prev_part[start_pos] = bsize;
  } else {
    switch (partition) {
      case PARTITION_NONE:
        prev_part[start_pos] = bsize;
        if (bsize == BLOCK_64X64) {
          for (xx = 0; xx < 8; xx += 4)
            for (yy = 0; yy < 8; yy += 4) {
              if ((mi_row + xx < cm->mi_rows) && (mi_col + yy < cm->mi_cols))
                prev_part[start_pos + xx * cm->mi_stride + yy] = bsize;
            }
        }
        break;
      case PARTITION_HORZ:
        prev_part[start_pos] = subsize;
        if (mi_row + bs < cm->mi_rows)
          prev_part[start_pos + bs * cm->mi_stride] = subsize;
        break;
      case PARTITION_VERT:
        prev_part[start_pos] = subsize;
        if (mi_col + bs < cm->mi_cols) prev_part[start_pos + bs] = subsize;
        break;
      default:
        Debug.Assert(partition == PARTITION_SPLIT);
        update_partition_svc(cpi, subsize, mi_row, mi_col);
        update_partition_svc(cpi, subsize, mi_row + bs, mi_col);
        update_partition_svc(cpi, subsize, mi_row, mi_col + bs);
        update_partition_svc(cpi, subsize, mi_row + bs, mi_col + bs);
        break;
    }
  }
}

    private static void update_prev_partition_helper(VP9_COMP* cpi, BLOCK_SIZE bsize, int mi_row, int mi_col)
    {
  VP9_COMMON* cm = &cpi->common;
  BLOCK_SIZE* prev_part = cpi->prev_partition;
  int start_pos = mi_row * cm->mi_stride + mi_col;
  int bsl = b_width_log2_lookup[bsize];
  int bs = (1 << bsl) >> 2;
  BLOCK_SIZE subsize;
  PARTITION_TYPE partition;
  MODE_INFO* mi = null;

  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  mi = cm->mi_grid_visible[start_pos];
  partition = partition_lookup[bsl][mi->sb_type];
  subsize = get_subsize(bsize, partition);
  if (subsize < BLOCK_8X8) {
    prev_part[start_pos] = bsize;
  } else {
    switch (partition) {
      case PARTITION_NONE: prev_part[start_pos] = bsize; break;
      case PARTITION_HORZ:
        prev_part[start_pos] = subsize;
        if (mi_row + bs < cm->mi_rows)
          prev_part[start_pos + bs * cm->mi_stride] = subsize;
        break;
      case PARTITION_VERT:
        prev_part[start_pos] = subsize;
        if (mi_col + bs < cm->mi_cols) prev_part[start_pos + bs] = subsize;
        break;
      default:
        Debug.Assert(partition == PARTITION_SPLIT);
        update_prev_partition_helper(cpi, subsize, mi_row, mi_col);
        update_prev_partition_helper(cpi, subsize, mi_row + bs, mi_col);
        update_prev_partition_helper(cpi, subsize, mi_row, mi_col + bs);
        update_prev_partition_helper(cpi, subsize, mi_row + bs, mi_col + bs);
        break;
    }
  }
}

    private static void update_prev_partition(VP9_COMP* cpi, MACROBLOCK* x, int segment_id, int mi_row, int mi_col, int sb_offset)
    {
  update_prev_partition_helper(cpi, BLOCK_64X64, mi_row, mi_col);
  cpi->prev_segment_id[sb_offset] = (sbyte)segment_id;
  memcpy(&(cpi->prev_variance_low[sb_offset * 25]), x->variance_low,
         (25 * sizeof(uint8_t)));
  // Reset the counter for copy partitioning
  cpi->copied_frame_cnt[sb_offset] = 0;
}

    private static void chroma_check(VP9_COMP* cpi, MACROBLOCK* x, int bsize, uint y_sad, int is_key_frame, int scene_change_detected)
    {
  int i;
  MACROBLOCKD* xd = &x->e_mbd;
  int shift = 2;

  if (is_key_frame != 0) return;

  // For speed > 8, avoid the chroma check if y_sad is above threshold.
  if (cpi->oxcf.speed > 8) {
    if (y_sad > cpi->vbp_thresholds[1] &&
        (((cpi->noise_estimate.enabled) == 0) ||
         vp9_noise_estimate_extract_level(&cpi->noise_estimate) < kMedium))
      return;
  }

  if (cpi->oxcf.content == VP9E_CONTENT_SCREEN && (scene_change_detected != 0))
    shift = 5;

  for (i = 1; i <= 2; ++i) {
    uint uv_sad = UINT_MAX;
    macroblock_plane* p = addr(ref x->plane[i]);
    macroblockd_plane* pd = addr(ref xd->plane[i]);
    BLOCK_SIZE bs = get_plane_block_size((byte)bsize, pd);

    if (bs != BLOCK_INVALID)
      uv_sad = cpi->fn_ptr[bs].sdf(p->src.buf, p->src.stride, pd->dst.buf,
                                   pd->dst.stride);

    // TODO(marpan): Investigate if we should lower this threshold if
    // superblock is detected as skin.
    x->color_sensitivity[i - 1] = (byte)((uv_sad > (y_sad >> shift)) ? 1 : 0);
  }
}

    private static uint64_t avg_source_sad(VP9_COMP* cpi, MACROBLOCK* x, int shift, int sb_offset)
    {
  uint tmp_sse;
  uint64_t tmp_sad;
  uint tmp_variance;
  BLOCK_SIZE bsize = BLOCK_64X64;
  uint8_t* src_y = cpi->Source->y_buffer;
  int src_ystride = cpi->Source->y_stride;
  uint8_t* last_src_y = cpi->Last_Source->y_buffer;
  int last_src_ystride = cpi->Last_Source->y_stride;
  uint64_t avg_source_sad_threshold = 10000;
  uint64_t avg_source_sad_threshold2 = 12000;
  src_y += shift;
  last_src_y += shift;
  tmp_sad =
      cpi->fn_ptr[bsize].sdf(src_y, src_ystride, last_src_y, last_src_ystride);
  tmp_variance = vpx_variance64x64_simd(src_y, src_ystride, last_src_y,
                                   last_src_ystride, &tmp_sse);
  // Note: tmp_sse - tmp_variance = ((sum * sum) >> 12)
  if (tmp_sad < avg_source_sad_threshold)
    x->content_state_sb = (byte)(((tmp_sse - tmp_variance) < 25) ? kLowSadLowSumdiff
                                                          : kLowSadHighSumdiff);
  else
    x->content_state_sb = (byte)(((tmp_sse - tmp_variance) < 25) ? kHighSadLowSumdiff
                                                          : kHighSadHighSumdiff);

  // Detect large lighting change.
  if (cpi->oxcf.content != VP9E_CONTENT_SCREEN &&
      cpi->oxcf.rc_mode == VPX_CBR && tmp_variance < (tmp_sse >> 3) &&
      (tmp_sse - tmp_variance) > 10000)
    x->content_state_sb = kLowVarHighSumdiff;
  else if (tmp_sad > (avg_source_sad_threshold << 1))
    x->content_state_sb = kVeryHighSad;

  if (cpi->content_state_sb_fd != null) {
    if (tmp_sad < avg_source_sad_threshold2) {
      // Cap the increment to 255.
      if (cpi->content_state_sb_fd[sb_offset] < 255)
        cpi->content_state_sb_fd[sb_offset]++;
    } else {
      cpi->content_state_sb_fd[sb_offset] = 0;
    }
  }
  if (tmp_sad == 0) x->zero_temp_sad_source = 1;
  return tmp_sad;
}

    // This function chooses partitioning based on the variance between source and
    // reconstructed last, where variance is computed for down-sampled inputs.
    private static int choose_partitioning(VP9_COMP* cpi, TileInfo* tile, MACROBLOCK* x, int mi_row, int mi_col)
    {
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCKD* xd = &x->e_mbd;
  int i; int j; int k; int m;
  v64x64 vt; Unsafe.SkipInit(out vt);
  v16x16* vt2 = null;
  int* force_split = stackalloc int[21];
  int avg_32x32;
  int max_var_32x32 = 0;
  int min_var_32x32 = INT_MAX;
  int var_32x32;
  int* avg_16x16 = stackalloc int[4];
  int* maxvar_16x16 = stackalloc int[4];
  int* minvar_16x16 = stackalloc int[4];
  int64_t threshold_4x4avg;
  NOISE_LEVEL noise_level = kLow;
  int content_state = 0;
  uint8_t* s;
  uint8_t* d;
  int sp;
  int dp;
  int compute_minmax_variance = 1;
  uint y_sad = UINT_MAX;
  BLOCK_SIZE bsize = BLOCK_64X64;
  // Ref frame used in partitioning.
  MV_REFERENCE_FRAME ref_frame_partition = LAST_FRAME;
  int pixels_wide = 64; int pixels_high = 64;
  int64_t* thresholds = stackalloc int64_t[4] { cpi->vbp_thresholds[0], cpi->vbp_thresholds[1], cpi->vbp_thresholds[2], cpi->vbp_thresholds[3] };
  int scene_change_detected = ((((cpi->rc.high_source_sad) != 0) ||
      (((cpi->use_svc) != 0) && ((cpi->svc.high_source_sad_superframe) != 0))) ? 1 : 0);
  int force_64_split = (((scene_change_detected != 0) ||
                       (cpi->oxcf.content == VP9E_CONTENT_SCREEN &&
                        ((cpi->compute_source_sad_onepass) != 0) &&
                        ((cpi->sf.use_source_sad) != 0) && ((x->zero_temp_sad_source) == 0))) ? 1 : 0);

  // For the variance computation under SVC mode, we treat the frame as key if
  // the reference (base layer frame) is key frame (i.e., is_key_frame == 1).
  int is_key_frame = ((((frame_is_intra_only(cm)) != 0) ||
       (((is_one_pass_svc(cpi)) != 0) &&
        ((cpi->svc.layer_context[cpi->svc.temporal_layer_id].is_key_frame) != 0))) ? 1 : 0);

  if (is_key_frame == 0) {
    if (cm->frame_refs[LAST_FRAME - 1].sf.x_scale_fp == REF_INVALID_SCALE ||
        cm->frame_refs[LAST_FRAME - 1].sf.y_scale_fp == REF_INVALID_SCALE)
      is_key_frame = 1;
  }

  // Always use 4x4 partition for key frame.
  int use_4x4_partition = frame_is_intra_only(cm);
  int low_res = ((cm->width <= 352 && cm->height <= 288) ? 1 : 0);
  int* variance4x4downsample = stackalloc int[16];
  int segment_id;
  int sb_offset = (cm->mi_stride >> 3) * (mi_row >> 3) + (mi_col >> 3);

  // For SVC: check if LAST frame is NULL or if the resolution of LAST is
  // different than the current frame resolution, and if so, treat this frame
  // as a key frame, for the purpose of the superblock partitioning.
  // LAST == NULL can happen in some cases where enhancement spatial layers are
  // enabled dyanmically in the stream and the only reference is the spatial
  // reference (GOLDEN).
  if ((cpi->use_svc) != 0) {
    YV12_BUFFER_CONFIG* @ref = get_ref_frame_buffer(cpi, LAST_FRAME);
    if (@ref == null || @ref->y_crop_height != cm->height ||
        @ref->y_crop_width != cm->width)
      is_key_frame = 1;
  }

  set_offsets(cpi, tile, x, mi_row, mi_col, BLOCK_64X64);
  set_segment_index(cpi, x, mi_row, mi_col, BLOCK_64X64, 0);
  segment_id = xd->mi[0]->segment_id;

  if (cpi->oxcf.speed >= 8 || (((cpi->use_svc) != 0) && ((cpi->svc.non_reference_frame) != 0)))
    compute_minmax_variance = 0;

  memset(x->variance_low, 0, (25 * sizeof(uint8_t)));

  if (((cpi->sf.use_source_sad) != 0) && (is_key_frame == 0)) {
    int sb_offset2 = ((cm->mi_cols + 7) >> 3) * (mi_row >> 3) + (mi_col >> 3);
    content_state = x->content_state_sb;
    x->skip_low_source_sad = (byte)((content_state == kLowSadLowSumdiff ||
                              content_state == kLowSadHighSumdiff)
                                 ? 1
                                 : 0);
    x->lowvar_highsumdiff = (byte)((content_state == kLowVarHighSumdiff) ? 1 : 0);
    if (cpi->content_state_sb_fd != null)
      x->last_sb_high_content = cpi->content_state_sb_fd[sb_offset2];

    // For SVC on top spatial layer: use/scale the partition from
    // the lower spatial resolution if svc_use_lowres_part is enabled.
    if (((cpi->sf.svc_use_lowres_part) != 0) &&
        cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 1 &&
        cpi->svc.prev_partition_svc != null && content_state != kVeryHighSad) {
      if ((scale_partitioning_svc(cpi, x, xd, BLOCK_64X64, mi_row >> 1,
                                  mi_col >> 1, mi_row, mi_col)) == 0) {
        if ((cpi->sf.copy_partition_flag) != 0) {
          update_prev_partition(cpi, x, segment_id, mi_row, mi_col, sb_offset);
        }
        return 0;
      }
    }
    // If source_sad is low copy the partition without computing the y_sad.
    if (((x->skip_low_source_sad) != 0) && ((cpi->sf.copy_partition_flag) != 0) &&
        (force_64_split == 0) &&
        ((copy_partitioning(cpi, x, xd, mi_row, mi_col, segment_id, sb_offset)) != 0)) {
      x->sb_use_mv_part = 1;
      if (((cpi->sf.svc_use_lowres_part) != 0) &&
          cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 2)
        update_partition_svc(cpi, BLOCK_64X64, mi_row, mi_col);
      return 0;
    }
  }

  if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ && ((cm->seg.enabled) != 0) &&
      ((cyclic_refresh_segment_id_boosted(segment_id)) != 0)) {
    int q = vp9_get_qindex(&cm->seg, segment_id, cm->base_qindex);
    set_vbp_thresholds(cpi, thresholds, q, content_state);
  } else {
    set_vbp_thresholds(cpi, thresholds, cm->base_qindex, content_state);
  }
  // Decrease 32x32 split threshold for screen on base layer, for scene
  // change/high motion frames.
  if (cpi->oxcf.content == VP9E_CONTENT_SCREEN &&
      cpi->svc.spatial_layer_id == 0 && (force_64_split != 0))
    thresholds[1] = 3 * thresholds[1] >> 2;

  // For non keyframes, disable 4x4 average for low resolution when speed = 8
  threshold_4x4avg = (cpi->oxcf.speed < 8) ? thresholds[1] << 1 : INT64_MAX;

  if (xd->mb_to_right_edge < 0) pixels_wide += (xd->mb_to_right_edge >> 3);
  if (xd->mb_to_bottom_edge < 0) pixels_high += (xd->mb_to_bottom_edge >> 3);

  s = x->plane[0].src.buf;
  sp = x->plane[0].src.stride;

  // Index for force_split: 0 for 64x64, 1-4 for 32x32 blocks,
  // 5-20 for the 16x16 blocks.
  force_split[0] = force_64_split;

  if (is_key_frame == 0) {
    // In the case of spatial/temporal scalable coding, the assumption here is
    // that the temporal reference frame will always be of type LAST_FRAME.
    // TODO(marpan): If that assumption is broken, we need to revisit this code.
    MODE_INFO* mi = xd->mi[0];
    YV12_BUFFER_CONFIG* yv12 = get_ref_frame_buffer(cpi, LAST_FRAME);

    YV12_BUFFER_CONFIG* yv12_g = null;
    uint y_sad_g; uint y_sad_thr; uint y_sad_last;
    bsize = (byte)(BLOCK_32X32 + ((mi_col + 4 < cm->mi_cols) ? 1 : 0) * 2 +
            ((mi_row + 4 < cm->mi_rows) ? 1 : 0));

    Debug.Assert(yv12 != null);

    if (!(((is_one_pass_svc(cpi)) != 0) && ((cpi->svc.spatial_layer_id) != 0)) ||
        ((cpi->svc.use_gf_temporal_ref_current_layer) != 0)) {
      // For now, GOLDEN will not be used for non-zero spatial layers, since
      // it may not be a temporal reference.
      yv12_g = get_ref_frame_buffer(cpi, GOLDEN_FRAME);
    }

    // Only compute y_sad_g (sad for golden reference) for speed < 8.
    if (cpi->oxcf.speed < 8 && (yv12_g != null) && yv12_g != yv12 &&
        ((cpi->ref_frame_flags & VP9_GOLD_FLAG) != 0)) {
      vp9_setup_pre_planes(xd, 0, yv12_g, mi_row, mi_col,
                           addr(ref cm->frame_refs[GOLDEN_FRAME - 1].sf));
      y_sad_g = cpi->fn_ptr[bsize].sdf(
          x->plane[0].src.buf, x->plane[0].src.stride, xd->plane[0].pre[0].buf,
          xd->plane[0].pre[0].stride);
    } else {
      y_sad_g = UINT_MAX;
    }

    if (cpi->oxcf.lag_in_frames > 0 && cpi->oxcf.rc_mode == VPX_VBR &&
        ((cpi->rc.is_src_frame_alt_ref) != 0)) {
      yv12 = get_ref_frame_buffer(cpi, ALTREF_FRAME);
      vp9_setup_pre_planes(xd, 0, yv12, mi_row, mi_col,
                           addr(ref cm->frame_refs[ALTREF_FRAME - 1].sf));
      mi->ref_frame[0] = ALTREF_FRAME;
      y_sad_g = UINT_MAX;
    } else {
      vp9_setup_pre_planes(xd, 0, yv12, mi_row, mi_col,
                           addr(ref cm->frame_refs[LAST_FRAME - 1].sf));
      mi->ref_frame[0] = LAST_FRAME;
    }
    mi->ref_frame[1] = NO_REF_FRAME;
    mi->sb_type = BLOCK_64X64;
    mi->mv[0].as_int = 0;
    mi->interp_filter = BILINEAR;

    if (cpi->oxcf.speed >= 8 && (low_res == 0) &&
        x->content_state_sb != kVeryHighSad) {
      y_sad = cpi->fn_ptr[bsize].sdf(
          x->plane[0].src.buf, x->plane[0].src.stride, xd->plane[0].pre[0].buf,
          xd->plane[0].pre[0].stride);
    } else {
      MV dummy_mv = new MV { row = 0, col = 0 };
      y_sad = vp9_int_pro_motion_estimation(cpi, x, bsize, mi_row, mi_col,
                                            &dummy_mv);
      x->sb_use_mv_part = 1;
      x->sb_mvcol_part = mi->mv[0].as_mv.col;
      x->sb_mvrow_part = mi->mv[0].as_mv.row;
      if (cpi->oxcf.content == VP9E_CONTENT_SCREEN &&
          cpi->svc.spatial_layer_id == cpi->svc.first_spatial_layer_to_encode &&
          ((cpi->svc.high_num_blocks_with_motion) != 0) && ((x->zero_temp_sad_source) == 0) &&
          cm->width > 640 && cm->height > 480) {
        // Disable split below 16x16 block size when scroll motion (horz or
        // vert) is detected.
        // TODO(marpan/jianj): Improve this condition: issue is that search
        // range is hard-coded/limited in vp9_int_pro_motion_estimation() so
        // scroll motion may not be detected here.
        if (((abs(x->sb_mvrow_part) >= 48 && abs(x->sb_mvcol_part) <= 8) ||
             (abs(x->sb_mvcol_part) >= 48 && abs(x->sb_mvrow_part) <= 8)) &&
            y_sad < 100000) {
          compute_minmax_variance = 0;
          thresholds[2] = INT64_MAX;
        }
      }
    }

    y_sad_last = y_sad;
    // Pick ref frame for partitioning, bias last frame when y_sad_g and y_sad
    // are close if short_circuit_low_temp_var is on.
    y_sad_thr = ((cpi->sf.short_circuit_low_temp_var) != 0) ? (y_sad * 7) >> 3 : y_sad;
    if (y_sad_g < y_sad_thr) {
      vp9_setup_pre_planes(xd, 0, yv12_g, mi_row, mi_col,
                           addr(ref cm->frame_refs[GOLDEN_FRAME - 1].sf));
      mi->ref_frame[0] = GOLDEN_FRAME;
      mi->mv[0].as_int = 0;
      y_sad = y_sad_g;
      ref_frame_partition = GOLDEN_FRAME;
    } else {
      x->pred_mv[LAST_FRAME] = mi->mv[0].as_mv;
      ref_frame_partition = LAST_FRAME;
    }

    set_ref_ptrs(cm, xd, mi->ref_frame[0], mi->ref_frame[1]);
    vp9_build_inter_predictors_sb(xd, mi_row, mi_col, BLOCK_64X64);

    if ((cpi->use_skin_detection) != 0)
      x->sb_is_skin = (byte)(skin_sb_split(cpi, low_res, mi_row, mi_col, force_split));

    d = xd->plane[0].dst.buf;
    dp = xd->plane[0].dst.stride;

    // If the y_sad is very small, take 64x64 as partition and exit.
    // Don't check on boosted segment for now, as 64x64 is suppressed there.
    if (segment_id == CR_SEGMENT_ID_BASE && y_sad < cpi->vbp_threshold_sad) {
      int block_width = num_8x8_blocks_wide_lookup[BLOCK_64X64];
      int block_height = num_8x8_blocks_high_lookup[BLOCK_64X64];
      if (mi_col + block_width / 2 < cm->mi_cols &&
          mi_row + block_height / 2 < cm->mi_rows) {
        set_block_size(cpi, x, xd, mi_row, mi_col, BLOCK_64X64);
        x->variance_low[0] = 1;
        chroma_check(cpi, x, bsize, y_sad, is_key_frame, scene_change_detected);
        if (((cpi->sf.svc_use_lowres_part) != 0) &&
            cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 2)
          update_partition_svc(cpi, BLOCK_64X64, mi_row, mi_col);
        if ((cpi->sf.copy_partition_flag) != 0) {
          update_prev_partition(cpi, x, segment_id, mi_row, mi_col, sb_offset);
        }
        return 0;
      }
    }

    // If the y_sad is small enough, copy the partition of the superblock in the
    // last frame to current frame only if the last frame is not a keyframe.
    // Stop the copy every cpi->max_copied_frame to refresh the partition.
    // TODO(jianj) : tune the threshold.
    if (((cpi->sf.copy_partition_flag) != 0) && y_sad_last < cpi->vbp_threshold_copy &&
        ((copy_partitioning(cpi, x, xd, mi_row, mi_col, segment_id, sb_offset)) != 0)) {
      chroma_check(cpi, x, bsize, y_sad, is_key_frame, scene_change_detected);
      if (((cpi->sf.svc_use_lowres_part) != 0) &&
          cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 2)
        update_partition_svc(cpi, BLOCK_64X64, mi_row, mi_col);
      return 0;
    }
  } else {
    d = VP9_VAR_OFFS;
    dp = 0;
  }

  if ((low_res != 0) && threshold_4x4avg < INT64_MAX)
    { Debug.Assert((&cm->error)->setjmp != 0); vt2 = (v16x16*)(vpx_calloc(16, sizeof(v16x16))); if (vt2 == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate vt2"); }
  // Fill in the entire tree of 8x8 (or 4x4 under some conditions) variances
  // for splits.
  for (i = 0; i < 4; i++) {
    int x32_idx = ((i & 1) << 5);
    int y32_idx = ((i >> 1) << 5);
    int i2 = i << 2;
    force_split[i + 1] = 0;
    avg_16x16[i] = 0;
    maxvar_16x16[i] = 0;
    minvar_16x16[i] = INT_MAX;
    for (j = 0; j < 4; j++) {
      int x16_idx = x32_idx + ((j & 1) << 4);
      int y16_idx = y32_idx + ((j >> 1) << 4);
      int split_index = 5 + i2 + j;
      v16x16* vst = addr(ref vt.split[i].split[j]);
      force_split[split_index] = 0;
      variance4x4downsample[i2 + j] = 0;
      if (is_key_frame == 0) {
        fill_variance_8x8avg(s, sp, d, dp, x16_idx, y16_idx, vst,
                             pixels_wide, pixels_high, is_key_frame);
        fill_variance_tree(addr(ref vt.split[i].split[j]), BLOCK_16X16);
        get_variance(addr(ref vt.split[i].split[j].part_variances.none));
        avg_16x16[i] += vt.split[i].split[j].part_variances.none.variance;
        if (vt.split[i].split[j].part_variances.none.variance < minvar_16x16[i])
          minvar_16x16[i] = vt.split[i].split[j].part_variances.none.variance;
        if (vt.split[i].split[j].part_variances.none.variance > maxvar_16x16[i])
          maxvar_16x16[i] = vt.split[i].split[j].part_variances.none.variance;
        if (vt.split[i].split[j].part_variances.none.variance > thresholds[2]) {
          // 16X16 variance is above threshold for split, so force split to 8x8
          // for this 16x16 block (this also forces splits for upper levels).
          force_split[split_index] = 1;
          force_split[i + 1] = 1;
          force_split[0] = 1;
        } else if ((compute_minmax_variance != 0) &&
                   vt.split[i].split[j].part_variances.none.variance >
                       thresholds[1] &&
                   ((cyclic_refresh_segment_id_boosted(segment_id)) == 0)) {
          // We have some nominal amount of 16x16 variance (based on average),
          // compute the minmax over the 8x8 sub-blocks, and if above threshold,
          // force split to 8x8 block for this 16x16 block.
          int minmax = compute_minmax_8x8(s, sp, d, dp, x16_idx, y16_idx,
                                          pixels_wide, pixels_high);
          int thresh_minmax = (int)cpi->vbp_threshold_minmax;
          if (x->content_state_sb == kVeryHighSad)
            thresh_minmax = thresh_minmax << 1;
          if (minmax > thresh_minmax) {
            force_split[split_index] = 1;
            force_split[i + 1] = 1;
            force_split[0] = 1;
          }
        }
      }
      if ((is_key_frame != 0) ||
          ((low_res != 0) && vt.split[i].split[j].part_variances.none.variance >
                          threshold_4x4avg)) {
        force_split[split_index] = 0;
        // Go down to 4x4 down-sampling for variance.
        variance4x4downsample[i2 + j] = 1;
        for (k = 0; k < 4; k++) {
          int x8_idx = x16_idx + ((k & 1) << 3);
          int y8_idx = y16_idx + ((k >> 1) << 3);
          v8x8* vst2 = (is_key_frame != 0) ? addr(ref vst->split[k]) : addr(ref vt2[i2 + j].split[k]);
          fill_variance_4x4avg(s, sp, d, dp, x8_idx, y8_idx, vst2,
                               pixels_wide, pixels_high, is_key_frame);
        }
      }
    }
  }
  if ((cpi->noise_estimate.enabled) != 0)
    noise_level = vp9_noise_estimate_extract_level(&cpi->noise_estimate);
  // Fill the rest of the variance tree by summing split partition values.
  avg_32x32 = 0;
  for (i = 0; i < 4; i++) {
    int i2 = i << 2;
    for (j = 0; j < 4; j++) {
      if (variance4x4downsample[i2 + j] == 1) {
        v16x16* vtemp = (is_key_frame == 0) ? &vt2[i2 + j] : addr(ref vt.split[i].split[j]);
        for (m = 0; m < 4; m++) fill_variance_tree(addr(ref vtemp->split[m]), BLOCK_8X8);
        fill_variance_tree(vtemp, BLOCK_16X16);
        // If variance of this 16x16 block is above the threshold, force block
        // to split. This also forces a split on the upper levels.
        get_variance(&vtemp->part_variances.none);
        if (vtemp->part_variances.none.variance > thresholds[2]) {
          force_split[5 + i2 + j] = 1;
          force_split[i + 1] = 1;
          force_split[0] = 1;
        }
      }
    }
    fill_variance_tree(addr(ref vt.split[i]), BLOCK_32X32);
    // If variance of this 32x32 block is above the threshold, or if its above
    // (some threshold of) the average variance over the sub-16x16 blocks, then
    // force this block to split. This also forces a split on the upper
    // (64x64) level.
    if (force_split[i + 1] == 0) {
      get_variance(addr(ref vt.split[i].part_variances.none));
      var_32x32 = vt.split[i].part_variances.none.variance;
      max_var_32x32 = VPXMAX(var_32x32, max_var_32x32);
      min_var_32x32 = VPXMIN(var_32x32, min_var_32x32);
      if (vt.split[i].part_variances.none.variance > thresholds[1] ||
          ((is_key_frame == 0) &&
           vt.split[i].part_variances.none.variance > (thresholds[1] >> 1) &&
           vt.split[i].part_variances.none.variance > (avg_16x16[i] >> 1))) {
        force_split[i + 1] = 1;
        force_split[0] = 1;
      } else if ((is_key_frame == 0) && noise_level < kLow && cm->height <= 360 &&
                 (maxvar_16x16[i] - minvar_16x16[i]) > (thresholds[1] >> 1) &&
                 maxvar_16x16[i] > thresholds[1]) {
        force_split[i + 1] = 1;
        force_split[0] = 1;
      }
      avg_32x32 += var_32x32;
    }
  }
  if (force_split[0] == 0) {
    fill_variance_tree(&vt, BLOCK_64X64);
    get_variance(&vt.part_variances.none);
    // If variance of this 64x64 block is above (some threshold of) the average
    // variance over the sub-32x32 blocks, then force this block to split.
    // Only checking this for noise level >= medium for now.
    if ((is_key_frame == 0) && noise_level >= kMedium &&
        vt.part_variances.none.variance > (9 * avg_32x32) >> 5)
      force_split[0] = 1;
    // Else if the maximum 32x32 variance minus the miniumum 32x32 variance in
    // a 64x64 block is greater than threshold and the maximum 32x32 variance is
    // above a miniumum threshold, then force the split of a 64x64 block
    // Only check this for low noise.
    else if ((is_key_frame == 0) && noise_level < kMedium &&
             (max_var_32x32 - min_var_32x32) > 3 * (thresholds[0] >> 3) &&
             max_var_32x32 > thresholds[0] >> 1)
      force_split[0] = 1;
  }

  // Now go through the entire structure, splitting every block size until
  // we get to one that's got a variance lower than our threshold.
  if (mi_col + 8 > cm->mi_cols || mi_row + 8 > cm->mi_rows ||
      ((set_vt_partitioning(cpi, x, xd, &vt, BLOCK_64X64, mi_row, mi_col,
                           thresholds[0], BLOCK_16X16, force_split[0])) == 0)) {
    for (i = 0; i < 4; ++i) {
      int x32_idx = ((i & 1) << 2);
      int y32_idx = ((i >> 1) << 2);
      int i2 = i << 2;
      if ((set_vt_partitioning(cpi, x, xd, addr(ref vt.split[i]), BLOCK_32X32,
                               (mi_row + y32_idx), (mi_col + x32_idx),
                               thresholds[1], BLOCK_16X16,
                               force_split[i + 1])) == 0) {
        for (j = 0; j < 4; ++j) {
          int x16_idx = ((j & 1) << 1);
          int y16_idx = ((j >> 1) << 1);
          // For inter frames: if variance4x4downsample[] == 1 for this 16x16
          // block, then the variance is based on 4x4 down-sampling, so use vt2
          // in set_vt_partitioning(), otherwise use vt.
          v16x16* vtemp = ((is_key_frame == 0) && variance4x4downsample[i2 + j] == 1)
                              ? &vt2[i2 + j]
                              : addr(ref vt.split[i].split[j]);
          if ((set_vt_partitioning(
                  cpi, x, xd, vtemp, BLOCK_16X16, mi_row + y32_idx + y16_idx,
                  mi_col + x32_idx + x16_idx, thresholds[2], cpi->vbp_bsize_min,
                  force_split[5 + i2 + j])) == 0) {
            for (k = 0; k < 4; ++k) {
              int x8_idx = (k & 1);
              int y8_idx = (k >> 1);
              if (use_4x4_partition != 0) {
                if ((set_vt_partitioning(cpi, x, xd, addr(ref vtemp->split[k]),
                                         BLOCK_8X8,
                                         mi_row + y32_idx + y16_idx + y8_idx,
                                         mi_col + x32_idx + x16_idx + x8_idx,
                                         thresholds[3], BLOCK_8X8, 0)) == 0) {
                  set_block_size(
                      cpi, x, xd, (mi_row + y32_idx + y16_idx + y8_idx),
                      (mi_col + x32_idx + x16_idx + x8_idx), BLOCK_4X4);
                }
              } else {
                set_block_size(
                    cpi, x, xd, (mi_row + y32_idx + y16_idx + y8_idx),
                    (mi_col + x32_idx + x16_idx + x8_idx), BLOCK_8X8);
              }
            }
          }
        }
      }
    }
  }

  if (((frame_is_intra_only(cm)) == 0) && ((cpi->sf.copy_partition_flag) != 0)) {
    update_prev_partition(cpi, x, segment_id, mi_row, mi_col, sb_offset);
  }

  if (((frame_is_intra_only(cm)) == 0) && ((cpi->sf.svc_use_lowres_part) != 0) &&
      cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 2)
    update_partition_svc(cpi, BLOCK_64X64, mi_row, mi_col);

  if ((cpi->sf.short_circuit_low_temp_var) != 0) {
    set_low_temp_var_flag(cpi, x, xd, &vt, thresholds, ref_frame_partition,
                          mi_col, mi_row);
  }

  chroma_check(cpi, x, bsize, y_sad, is_key_frame, scene_change_detected);
  if (vt2 != null) vpx_free(vt2);
  return 0;
}

    internal static void vp9_setup_src_planes(MACROBLOCK* x, YV12_BUFFER_CONFIG* src, int mi_row, int mi_col)
    {
  uint8_t** buffers = stackalloc uint8_t*[3] { src->y_buffer, src->u_buffer, src->v_buffer };
  int* strides = stackalloc int[3] { src->y_stride, src->uv_stride, src->uv_stride };
  int i;

  // Set current frame pointer.
  x->e_mbd.cur_buf = src;

  for (i = 0; i < MAX_MB_PLANE; i++)
    setup_pred_plane(addr(ref x->plane[i].src), buffers[i], strides[i], mi_row, mi_col,
                     null, x->e_mbd.plane[i].subsampling_x,
                     x->e_mbd.plane[i].subsampling_y);
}

    private static void set_mode_info_seg_skip(MACROBLOCK* x, TX_MODE tx_mode, INTERP_FILTER interp_filter, RD_COST* rd_cost, BLOCK_SIZE bsize)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  INTERP_FILTER filter_ref;

  filter_ref = (byte)(get_pred_context_switchable_interp(xd));
  if (interp_filter == BILINEAR)
    filter_ref = BILINEAR;
  else if (filter_ref == SWITCHABLE_FILTERS)
    filter_ref = EIGHTTAP;

  mi->sb_type = bsize;
  mi->mode = ZEROMV;
  mi->tx_size =
      (byte)(VPXMIN(max_txsize_lookup[bsize], tx_mode_to_biggest_tx_size[tx_mode]));
  mi->skip = 1;
  mi->uv_mode = DC_PRED;
  mi->ref_frame[0] = LAST_FRAME;
  mi->ref_frame[1] = NO_REF_FRAME;
  mi->mv[0].as_int = 0;
  mi->interp_filter = filter_ref;

  xd->mi[0]->bmi[0].as_mv[0].as_int = 0;
  x->skip = 1;

  vp9_rd_cost_init(rd_cost);
}

    private static void update_stats(VP9_COMMON* cm, ThreadData* td)
    {
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  MB_MODE_INFO_EXT* mbmi_ext = x->mbmi_ext;
  BLOCK_SIZE bsize = mi->sb_type;

  if ((frame_is_intra_only(cm)) == 0) {
    FRAME_COUNTS* counts = td->counts;
    int inter_block = is_inter_block(mi);
    int seg_ref_active = segfeature_active(&cm->seg, mi->segment_id, SEG_LVL_REF_FRAME);
    if (seg_ref_active == 0) {
      counts->intra_inter[get_intra_inter_context(xd)][inter_block]++;
      // If the segment reference feature is enabled we have only a single
      // reference frame allowed for the segment so exclude it from
      // the reference frame counts used to work out probabilities.
      if (inter_block != 0) {
        MV_REFERENCE_FRAME ref0 = mi->ref_frame[0];
        if (cm->reference_mode == REFERENCE_MODE_SELECT)
          counts->comp_inter[vp9_get_reference_mode_context(cm, xd)]
                            [has_second_ref(mi)]++;

        if ((has_second_ref(mi)) != 0) {
          int idx = cm->ref_frame_sign_bias[cm->comp_fixed_ref];
          int ctx = vp9_get_pred_context_comp_ref_p(cm, xd);
          int bit = ((mi->ref_frame[((idx == 0) ? 1 : 0)] == cm->comp_var_ref[1]) ? 1 : 0);
          counts->comp_ref[ctx][bit]++;
        } else {
          counts->single_ref[vp9_get_pred_context_single_ref_p1(xd)][0]
                            [((ref0 != LAST_FRAME) ? 1 : 0)]++;
          if (ref0 != LAST_FRAME)
            counts->single_ref[vp9_get_pred_context_single_ref_p2(xd)][1]
                              [((ref0 != GOLDEN_FRAME) ? 1 : 0)]++;
        }
      }
    }
    if ((inter_block != 0) &&
        ((segfeature_active(&cm->seg, mi->segment_id, SEG_LVL_SKIP)) == 0)) {
      int mode_ctx = mbmi_ext->mode_context[mi->ref_frame[0]];
      if (bsize >= BLOCK_8X8) {
        PREDICTION_MODE mode = mi->mode;
        ++counts->inter_mode[mode_ctx][((mode)-NEARESTMV)];
      } else {
        int num_4x4_w = num_4x4_blocks_wide_lookup[bsize];
        int num_4x4_h = num_4x4_blocks_high_lookup[bsize];
        int idx; int idy;
        for (idy = 0; idy < 2; idy += num_4x4_h) {
          for (idx = 0; idx < 2; idx += num_4x4_w) {
            int j = idy * 2 + idx;
            PREDICTION_MODE b_mode = mi->bmi[j].as_mode;
            ++counts->inter_mode[mode_ctx][((b_mode)-NEARESTMV)];
          }
        }
      }
    }
  }
}

    // Check to see if the given partition size is allowed for a specified number
    // of 8x8 block rows and columns remaining in the image.
    // If not then return the largest allowed partition size
    private static BLOCK_SIZE find_partition_size(BLOCK_SIZE bsize, int rows_left, int cols_left, int* bh, int* bw)
    {
  if (rows_left <= 0 || cols_left <= 0) {
    return (byte)(VPXMIN(bsize, BLOCK_8X8));
  } else {
    for (; bsize > 0; bsize -= 3) {
      *bh = num_8x8_blocks_high_lookup[bsize];
      *bw = num_8x8_blocks_wide_lookup[bsize];
      if ((*bh <= rows_left) && (*bw <= cols_left)) {
        break;
      }
    }
  }
  return bsize;
}

    private static void set_partial_b64x64_partition(MODE_INFO* mi, int mis, int bh_in, int bw_in, int row8x8_remaining, int col8x8_remaining, BLOCK_SIZE bsize, MODE_INFO** mi_8x8)
    {
  int bh = bh_in;
  int r; int c;
  for (r = 0; r < MI_BLOCK_SIZE; r += bh) {
    int bw = bw_in;
    for (c = 0; c < MI_BLOCK_SIZE; c += bw) {
      int index = r * mis + c;
      mi_8x8[index] = mi + index;
      mi_8x8[index]->sb_type = find_partition_size(
          bsize, row8x8_remaining - r, col8x8_remaining - c, &bh, &bw);
    }
  }
}

    // This function attempts to set all mode info entries in a given SB64
    // to the same block partition size.
    // However, at the bottom and right borders of the image the requested size
    // may not be allowed in which case this code attempts to choose the largest
    // allowable partition.
    private static void set_fixed_partitioning(VP9_COMP* cpi, TileInfo* tile, MODE_INFO** mi_8x8, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  VP9_COMMON* cm = &cpi->common;
  int mis = cm->mi_stride;
  int row8x8_remaining = tile->mi_row_end - mi_row;
  int col8x8_remaining = tile->mi_col_end - mi_col;
  int block_row; int block_col;
  MODE_INFO* mi_upper_left = cm->mi + mi_row * mis + mi_col;
  int bh = num_8x8_blocks_high_lookup[bsize];
  int bw = num_8x8_blocks_wide_lookup[bsize];

  Debug.Assert((row8x8_remaining > 0) && (col8x8_remaining > 0));

  // Apply the requested partition size to the SB64 if it is all "in image"
  if ((col8x8_remaining >= MI_BLOCK_SIZE) &&
      (row8x8_remaining >= MI_BLOCK_SIZE)) {
    for (block_row = 0; block_row < MI_BLOCK_SIZE; block_row += bh) {
      for (block_col = 0; block_col < MI_BLOCK_SIZE; block_col += bw) {
        int index = block_row * mis + block_col;
        mi_8x8[index] = mi_upper_left + index;
        mi_8x8[index]->sb_type = bsize;
      }
    }
  } else {
    // Else this is a partial SB64.
    set_partial_b64x64_partition(mi_upper_left, mis, bh, bw, row8x8_remaining,
                                 col8x8_remaining, bsize, mi_8x8);
  }
}

    // C: static const struct { int row; int col; } coord_lookup[16]
    private static readonly coord_pair* coord_lookup = Tab.Make<coord_pair, int>(
        0, 0, 0, 2, 2, 0, 2, 2, 0, 4, 0, 6, 2, 4, 2, 6, 4, 0, 4, 2, 6, 0, 6, 2, 4, 4, 4, 6, 6, 4, 6, 6);

    private static void set_source_var_based_partition(VP9_COMP* cpi, TileInfo* tile, MACROBLOCK* x, MODE_INFO** mi_8x8, int mi_row, int mi_col)
    {
  Diff** d16 = stackalloc Diff*[4];
  VP9_COMMON* cm = &cpi->common;
  int mis = cm->mi_stride;
  int row8x8_remaining = tile->mi_row_end - mi_row;
  int col8x8_remaining = tile->mi_col_end - mi_col;
  MODE_INFO* mi_upper_left = cm->mi + mi_row * mis + mi_col;

  vp9_setup_src_planes(x, cpi->Source, mi_row, mi_col);

  Debug.Assert((row8x8_remaining > 0) && (col8x8_remaining > 0));

  // In-image SB64
  if ((col8x8_remaining >= MI_BLOCK_SIZE) &&
      (row8x8_remaining >= MI_BLOCK_SIZE)) {
    int i; int j;
    int index;
    Diff* d32 = stackalloc Diff[4];
    int offset = (mi_row >> 1) * cm->mb_cols + (mi_col >> 1);
    int is_larger_better = 0;
    int use32x32 = 0;
    uint thr = cpi->source_var_thresh;

    memset(d32, 0, (4 * sizeof(Diff)));

    for (i = 0; i < 4; i++) {
      

      for (j = 0; j < 4; j++) {
        int b_mi_row = coord_lookup[i * 4 + j].row;
        int b_mi_col = coord_lookup[i * 4 + j].col;
        int boffset = b_mi_row / 2 * cm->mb_cols + b_mi_col / 2;

        d16[j] = cpi->source_diff_var + offset + boffset;

        index = b_mi_row * mis + b_mi_col;
        mi_8x8[index] = mi_upper_left + index;
        mi_8x8[index]->sb_type = BLOCK_16X16;

        // TODO(yunqingwang): If d16[j].var is very large, use 8x8 partition
        // size to further improve quality.
      }

      is_larger_better = (((d16[0]->var < thr) && (d16[1]->var < thr) &&
                         (d16[2]->var < thr) && (d16[3]->var < thr)) ? 1 : 0);

      // Use 32x32 partition
      if (is_larger_better != 0) {
        use32x32 += 1;

        for (j = 0; j < 4; j++) {
          d32[i].sse += d16[j]->sse;
          d32[i].sum += d16[j]->sum;
        }

        d32[i].var =
            (uint)(d32[i].sse -
                           (uint)(((int64_t)d32[i].sum * d32[i].sum) >>
                                          10));

        index = coord_lookup[i * 4].row * mis + coord_lookup[i * 4].col;
        mi_8x8[index] = mi_upper_left + index;
        mi_8x8[index]->sb_type = BLOCK_32X32;
      }
    }

    if (use32x32 == 4) {
      thr <<= 1;
      is_larger_better = (((d32[0].var < thr) && (d32[1].var < thr) &&
                         (d32[2].var < thr) && (d32[3].var < thr)) ? 1 : 0);

      // Use 64x64 partition
      if (is_larger_better != 0) {
        mi_8x8[0] = mi_upper_left;
        mi_8x8[0]->sb_type = BLOCK_64X64;
      }
    }
  } else {  // partial in-image SB64
    int bh = num_8x8_blocks_high_lookup[BLOCK_16X16];
    int bw = num_8x8_blocks_wide_lookup[BLOCK_16X16];
    set_partial_b64x64_partition(mi_upper_left, mis, bh, bw, row8x8_remaining,
                                 col8x8_remaining, BLOCK_16X16, mi_8x8);
  }
}

    private static void update_state_rt(VP9_COMP* cpi, ThreadData* td, PICK_MODE_CONTEXT* ctx, int mi_row, int mi_col, int bsize)
    {
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  macroblock_plane* p = (macroblock_plane*)&(x->plane);
  segmentation* seg = &cm->seg;
  int bw = num_8x8_blocks_wide_lookup[mi->sb_type];
  int bh = num_8x8_blocks_high_lookup[mi->sb_type];
  int x_mis = VPXMIN(bw, cm->mi_cols - mi_col);
  int y_mis = VPXMIN(bh, cm->mi_rows - mi_row);

  *(xd->mi[0]) = ctx->mic;
  *(x->mbmi_ext) = ctx->mbmi_ext;

  if (((seg->enabled) != 0) && (cpi->oxcf.aq_mode != NO_AQ || ((cpi->roi.enabled) != 0) ||
                       ((cpi->active_map.enabled) != 0))) {
    // Setting segmentation map for cyclic_refresh.
    if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ &&
        ((cpi->cyclic_refresh->content_mode) != 0)) {
      vp9_cyclic_refresh_update_segment(cpi, mi, mi_row, mi_col, (byte)bsize,
                                        ctx->rate, ctx->dist, x->skip, p);
    } else {
      uint8_t* map = ((seg->update_map) != 0) ? cpi->segmentation_map : cm->last_frame_seg_map;
      mi->segment_id = (sbyte)(get_segment_id(cm, map, (byte)bsize, mi_row, mi_col));
    }
    vp9_init_plane_quantizers(cpi, x);
  }

  if ((is_inter_block(mi)) != 0) {
    vp9_update_mv_count(td);
    if (cm->interp_filter == SWITCHABLE) {
      int pred_ctx = get_pred_context_switchable_interp(xd);
      ++td->counts->switchable_interp[pred_ctx][mi->interp_filter];
    }

    if (mi->sb_type < BLOCK_8X8) {
      mi->mv[0].as_int = mi->bmi[3].as_mv[0].as_int;
      mi->mv[1].as_int = mi->bmi[3].as_mv[1].as_int;
    }
  }

  if (((cm->use_prev_frame_mvs) != 0) || ((cm->error_resilient_mode) == 0) ||
      (((cpi->svc.use_base_mv) != 0) && cpi->svc.number_spatial_layers > 1 &&
       cpi->svc.spatial_layer_id != cpi->svc.number_spatial_layers - 1)) {
    MV_REF* frame_mvs = cm->cur_frame->mvs + mi_row * cm->mi_cols + mi_col;
    int w; int h;

    for (h = 0; h < y_mis; ++h) {
      MV_REF* frame_mv = frame_mvs + h * cm->mi_cols;
      for (w = 0; w < x_mis; ++w) {
        MV_REF* mv = frame_mv + w;
        mv->ref_frame[0] = mi->ref_frame[0];
        mv->ref_frame[1] = mi->ref_frame[1];
        mv->mv[0].as_int = mi->mv[0].as_int;
        mv->mv[1].as_int = mi->mv[1].as_int;
      }
    }
  }

  x->skip = ctx->skip;
  x->skip_txfm[0] = (byte)((((mi->segment_id) != 0) || ((xd->lossless) != 0)) ? 0 : ctx->skip_txfm[0]);
}

    private static void encode_b_rt(VP9_COMP* cpi, ThreadData* td, TileInfo* tile, TOKENEXTRA** tp, int mi_row, int mi_col, int output_enabled, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx)
    {
  MACROBLOCK* x = &td->mb;
  set_offsets(cpi, tile, x, mi_row, mi_col, bsize);
  update_state_rt(cpi, td, ctx, mi_row, mi_col, bsize);

  encode_superblock(cpi, td, tp, output_enabled, mi_row, mi_col, bsize, ctx);
  update_stats(&cpi->common, td);

  (*tp)->token = EOSB_TOKEN;
  (*tp)++;
}

    private static void encode_sb_rt(VP9_COMP* cpi, ThreadData* td, TileInfo* tile, TOKENEXTRA** tp, int mi_row, int mi_col, int output_enabled, BLOCK_SIZE bsize, PC_TREE* pc_tree)
    {
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;

  int bsl = b_width_log2_lookup[bsize]; int hbs = (1 << bsl) / 4;
  int ctx;
  PARTITION_TYPE partition;
  BLOCK_SIZE subsize;

  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  if (bsize >= BLOCK_8X8) {
    int idx_str = xd->mi_stride * mi_row + mi_col;
    MODE_INFO** mi_8x8 = cm->mi_grid_visible + idx_str;
    ctx = partition_plane_context(xd, mi_row, mi_col, bsize);
    subsize = mi_8x8[0]->sb_type;
  } else {
    ctx = 0;
    subsize = BLOCK_4X4;
  }

  partition = partition_lookup[bsl][subsize];
  if ((output_enabled != 0) && bsize != BLOCK_4X4)
    td->counts->partition[ctx][partition]++;

  switch (partition) {
    case PARTITION_NONE:
      encode_b_rt(cpi, td, tile, tp, mi_row, mi_col, output_enabled, subsize,
                  &pc_tree->none);
      break;
    case PARTITION_VERT:
      encode_b_rt(cpi, td, tile, tp, mi_row, mi_col, output_enabled, subsize,
                  addr(ref pc_tree->vertical[0]));
      if (mi_col + hbs < cm->mi_cols && bsize > BLOCK_8X8) {
        encode_b_rt(cpi, td, tile, tp, mi_row, mi_col + hbs, output_enabled,
                    subsize, addr(ref pc_tree->vertical[1]));
      }
      break;
    case PARTITION_HORZ:
      encode_b_rt(cpi, td, tile, tp, mi_row, mi_col, output_enabled, subsize,
                  addr(ref pc_tree->horizontal[0]));
      if (mi_row + hbs < cm->mi_rows && bsize > BLOCK_8X8) {
        encode_b_rt(cpi, td, tile, tp, mi_row + hbs, mi_col, output_enabled,
                    subsize, addr(ref pc_tree->horizontal[1]));
      }
      break;
    default:
      Debug.Assert(partition == PARTITION_SPLIT);
      subsize = get_subsize(bsize, PARTITION_SPLIT);
      encode_sb_rt(cpi, td, tile, tp, mi_row, mi_col, output_enabled, subsize,
                   pc_tree->u.split[0]);
      encode_sb_rt(cpi, td, tile, tp, mi_row, mi_col + hbs, output_enabled,
                   subsize, pc_tree->u.split[1]);
      encode_sb_rt(cpi, td, tile, tp, mi_row + hbs, mi_col, output_enabled,
                   subsize, pc_tree->u.split[2]);
      encode_sb_rt(cpi, td, tile, tp, mi_row + hbs, mi_col + hbs,
                   output_enabled, subsize, pc_tree->u.split[3]);
      break;
  }

  if (partition != PARTITION_SPLIT || bsize == BLOCK_8X8)
    update_partition_context(xd, mi_row, mi_col, subsize, bsize);
}

    private static void store_pred_mv(MACROBLOCK* x, PICK_MODE_CONTEXT* ctx)
    {
  memcpy((void*)&(ctx->pred_mv), (void*)&(x->pred_mv), ((nuint)(4 * sizeof(MV))));
}

    private static void load_pred_mv(MACROBLOCK* x, PICK_MODE_CONTEXT* ctx)
    {
  memcpy((void*)&(x->pred_mv), (void*)&(ctx->pred_mv), ((nuint)(4 * sizeof(MV))));
}

    // Calculate prediction based on the given input features and neural net config.
    // Assume there are no more than NN_MAX_NODES_PER_LAYER nodes in each hidden
    // layer.
    private static void nn_predict(float* features, NN_CONFIG* nn_config, float* output)
    {
  int num_input_nodes = nn_config->num_inputs;
  int buf_index = 0;
  A128<float>* buf = stackalloc A128<float>[2];
  float* input_nodes = features;

  // Propagate hidden layers.
  int num_layers = nn_config->num_hidden_layers;
  int layer; int node; int i;
  Debug.Assert(num_layers <= NN_MAX_HIDDEN_LAYERS);
  for (layer = 0; layer < num_layers; ++layer) {
    float* weights = nn_config->weights[layer];
    float* bias = nn_config->bias[layer];
    float* output_nodes = (float*)&buf[buf_index];
    int num_output_nodes = nn_config->num_hidden_nodes[layer];
    Debug.Assert(num_output_nodes < NN_MAX_NODES_PER_LAYER);
    for (node = 0; node < num_output_nodes; ++node) {
      float val = 0.0f;
      for (i = 0; i < num_input_nodes; ++i) val += weights[i] * input_nodes[i];
      val += bias[node];
      // ReLU as activation function.
      val = VPXMAX(val, 0.0f);
      output_nodes[node] = val;
      weights += num_input_nodes;
    }
    num_input_nodes = num_output_nodes;
    input_nodes = output_nodes;
    buf_index = 1 - buf_index;
  }

  // Final output layer.
  {
    float* weights = nn_config->weights[num_layers];
    for (node = 0; node < nn_config->num_outputs; ++node) {
      float* bias = nn_config->bias[num_layers];
      float val = 0.0f;
      for (i = 0; i < num_input_nodes; ++i) val += weights[i] * input_nodes[i];
      output[node] = val + bias[node];
      weights += num_input_nodes;
    }
  }
}

    private static double log_wiener_var(int64_t wiener_variance)
    {
  return log(1.0 + wiener_variance) / log(2.0);
}

    private static void build_kmeans_segmentation(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  BLOCK_SIZE bsize = BLOCK_64X64;
  KMEANS_DATA* kmeans_data;

  vp9_disable_segmentation(&cm->seg);
  if ((cm->show_frame) != 0) {
    int mi_row; int mi_col;
    cpi->kmeans_data_size = 0;
    cpi->kmeans_ctr_num = 8;

    for (mi_row = 0; mi_row < cm->mi_rows; mi_row += MI_BLOCK_SIZE) {
      for (mi_col = 0; mi_col < cm->mi_cols; mi_col += MI_BLOCK_SIZE) {
        int mb_row_start = mi_row >> 1;
        int mb_col_start = mi_col >> 1;
        int mb_row_end = VPXMIN(
            (mi_row + num_8x8_blocks_high_lookup[bsize]) >> 1, cm->mb_rows);
        int mb_col_end = VPXMIN(
            (mi_col + num_8x8_blocks_wide_lookup[bsize]) >> 1, cm->mb_cols);
        int row; int col;
        int64_t wiener_variance = 0;

        for (row = mb_row_start; row < mb_row_end; ++row)
          for (col = mb_col_start; col < mb_col_end; ++col)
            wiener_variance += cpi->mb_wiener_variance[row * cm->mb_cols + col];

        wiener_variance /=
            (mb_row_end - mb_row_start) * (mb_col_end - mb_col_start);

        kmeans_data = &cpi->kmeans_data_arr[cpi->kmeans_data_size++];
        kmeans_data->value = log_wiener_var(wiener_variance);
        kmeans_data->pos = mi_row * cpi->kmeans_data_stride + mi_col;
      }
    }

    vp9_kmeans(cpi->kmeans_ctr_ls, cpi->kmeans_boundary_ls,
               cpi->kmeans_count_ls, cpi->kmeans_ctr_num, cpi->kmeans_data_arr,
               cpi->kmeans_data_size);

    vp9_perceptual_aq_mode_setup(cpi, &cm->seg);
  }
}

    private static void init_encode_frame_mb_context(VP9_COMP* cpi)
    {
  MACROBLOCK* x = &cpi->td.mb;
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCKD* xd = &x->e_mbd;
  int aligned_mi_cols = mi_cols_aligned_to_sb(cm->mi_cols);

  // Copy data over into macro block data structures.
  vp9_setup_src_planes(x, cpi->Source, 0, 0);

  vp9_setup_block_planes(&x->e_mbd, cm->subsampling_x, cm->subsampling_y);

  // Note: this memset assumes above_context[0], [1] and [2]
  // are allocated as part of the same buffer.
  memset(xd->above_context[0], 0,
         sizeof(ENTROPY_CONTEXT) * 2 * aligned_mi_cols * MAX_MB_PLANE);
  memset(xd->above_seg_context, 0,
         sizeof(PARTITION_CONTEXT) * aligned_mi_cols);
}

    private static int check_dual_ref_flags(VP9_COMP* cpi)
    {
  int ref_flags = cpi->ref_frame_flags;

  if ((segfeature_active(&cpi->common.seg, 1, SEG_LVL_REF_FRAME)) != 0) {
    return 0;
  } else {
    return (((((!((ref_flags & VP9_GOLD_FLAG) == 0)) ? 1 : 0) + ((!((ref_flags & VP9_LAST_FLAG) == 0)) ? 1 : 0) +
            ((!((ref_flags & VP9_ALT_FLAG) == 0)) ? 1 : 0)) >= 2) ? 1 : 0);
  }
}

    private static void reset_skip_tx_size(VP9_COMMON* cm, TX_SIZE max_tx_size)
    {
  int mi_row; int mi_col;
  int mis = cm->mi_stride;
  MODE_INFO** mi_ptr = cm->mi_grid_visible;

  for (mi_row = 0; mi_row < cm->mi_rows; ++mi_row, mi_ptr += mis) {
    for (mi_col = 0; mi_col < cm->mi_cols; ++mi_col) {
      if (mi_ptr[mi_col]->tx_size > max_tx_size)
        mi_ptr[mi_col]->tx_size = max_tx_size;
    }
  }
}

    private static MV_REFERENCE_FRAME get_frame_type(VP9_COMP* cpi)
    {
  if ((frame_is_intra_only(&cpi->common)) != 0)
    return INTRA_FRAME;
  else if (((cpi->rc.is_src_frame_alt_ref) != 0) && ((cpi->refresh_golden_frame) != 0))
    return ALTREF_FRAME;
  else if (((cpi->refresh_golden_frame) != 0) || ((cpi->refresh_alt_ref_frame) != 0))
    return GOLDEN_FRAME;
  else
    return LAST_FRAME;
}

    private static TX_MODE select_tx_mode(VP9_COMP* cpi, MACROBLOCKD* xd)
    {
  if ((xd->lossless) != 0) return ONLY_4X4;
  if (cpi->common.frame_type == KEY_FRAME && ((cpi->sf.use_nonrd_pick_mode) != 0))
    return ALLOW_16X16;
  if (cpi->sf.tx_size_search_method == USE_LARGESTALL)
    return ALLOW_32X32;
  else if (cpi->sf.tx_size_search_method == USE_FULL_RD ||
           cpi->sf.tx_size_search_method == USE_TX_8X8)
    return TX_MODE_SELECT;
  else
    return cpi->common.tx_mode;
}

    private static void hybrid_intra_mode_search(VP9_COMP* cpi, MACROBLOCK* x, RD_COST* rd_cost, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx)
    {
  if (((cpi->sf.nonrd_keyframe) == 0) && bsize < BLOCK_16X16)
    vp9_rd_pick_intra_mode_sb(cpi, x, rd_cost, bsize, ctx, INT64_MAX);
  else
    vp9_pick_intra_mode(cpi, x, rd_cost, bsize, ctx);
}

    private static void hybrid_search_svc_baseiskey(VP9_COMP* cpi, MACROBLOCK* x, RD_COST* rd_cost, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx, TileDataEnc* tile_data, int mi_row, int mi_col)
    {
  if (((cpi->sf.nonrd_keyframe) == 0) && bsize <= BLOCK_8X8) {
    vp9_rd_pick_intra_mode_sb(cpi, x, rd_cost, bsize, ctx, INT64_MAX);
  } else {
    if (cpi->svc.disable_inter_layer_pred == INTER_LAYER_PRED_OFF)
      vp9_pick_intra_mode(cpi, x, rd_cost, bsize, ctx);
    else if (bsize >= BLOCK_8X8)
      vp9_pick_inter_mode(cpi, x, tile_data, mi_row, mi_col, rd_cost, bsize,
                          ctx);
    else
      vp9_pick_inter_mode_sub8x8(cpi, x, mi_row, mi_col, rd_cost, bsize, ctx);
  }
}

    private static void hybrid_search_scene_change(VP9_COMP* cpi, MACROBLOCK* x, RD_COST* rd_cost, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx, TileDataEnc* tile_data, int mi_row, int mi_col)
    {
  if (((cpi->sf.nonrd_keyframe) == 0) && bsize <= BLOCK_8X8) {
    vp9_rd_pick_intra_mode_sb(cpi, x, rd_cost, bsize, ctx, INT64_MAX);
  } else {
    vp9_pick_inter_mode(cpi, x, tile_data, mi_row, mi_col, rd_cost, bsize, ctx);
  }
}

    private static void nonrd_pick_sb_modes(VP9_COMP* cpi, TileDataEnc* tile_data, MACROBLOCK* x, int mi_row, int mi_col, RD_COST* rd_cost, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx)
    {
  VP9_COMMON* cm = &cpi->common;
  TileInfo* tile_info = &tile_data->tile_info;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi;
  ENTROPY_CONTEXT* l = stackalloc ENTROPY_CONTEXT[16*MAX_MB_PLANE]; ENTROPY_CONTEXT* a = stackalloc ENTROPY_CONTEXT[16*MAX_MB_PLANE];
  BLOCK_SIZE bs = (byte)(VPXMAX(bsize, BLOCK_8X8));  // processing unit block size
  int num_4x4_blocks_wide = num_4x4_blocks_wide_lookup[bs];
  int num_4x4_blocks_high = num_4x4_blocks_high_lookup[bs];
  int plane;

  set_offsets(cpi, tile_info, x, mi_row, mi_col, bsize);

  set_segment_index(cpi, x, mi_row, mi_col, bsize, 0);

  x->skip_recode = 0;

  mi = xd->mi[0];
  mi->sb_type = bsize;

  for (plane = 0; plane < MAX_MB_PLANE; ++plane) {
    macroblockd_plane* pd = addr(ref xd->plane[plane]);
    memcpy(a + num_4x4_blocks_wide * plane, pd->above_context,
           (sizeof(ENTROPY_CONTEXT) * num_4x4_blocks_wide) >> pd->subsampling_x);
    memcpy(l + num_4x4_blocks_high * plane, pd->left_context,
           (sizeof(ENTROPY_CONTEXT) * num_4x4_blocks_high) >> pd->subsampling_y);
  }

  if (cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ && ((cm->seg.enabled) != 0))
    if ((cyclic_refresh_segment_id_boosted(mi->segment_id)) != 0)
      x->rdmult = vp9_cyclic_refresh_get_rdmult(cpi->cyclic_refresh);

  if ((frame_is_intra_only(cm)) != 0)
    hybrid_intra_mode_search(cpi, x, rd_cost, bsize, ctx);
  else if ((cpi->svc.layer_context[cpi->svc.temporal_layer_id].is_key_frame) != 0)
    hybrid_search_svc_baseiskey(cpi, x, rd_cost, bsize, ctx, tile_data, mi_row,
                                mi_col);
  else if ((segfeature_active(&cm->seg, mi->segment_id, SEG_LVL_SKIP)) != 0)
    set_mode_info_seg_skip(x, cm->tx_mode, cm->interp_filter, rd_cost, bsize);
  else if (bsize >= BLOCK_8X8) {
    if ((cpi->rc.hybrid_intra_scene_change) != 0)
      hybrid_search_scene_change(cpi, x, rd_cost, bsize, ctx, tile_data, mi_row,
                                 mi_col);
    else
      vp9_pick_inter_mode(cpi, x, tile_data, mi_row, mi_col, rd_cost, bsize,
                          ctx);
  } else {
    vp9_pick_inter_mode_sub8x8(cpi, x, mi_row, mi_col, rd_cost, bsize, ctx);
  }

  duplicate_mode_info_in_sb(cm, xd, mi_row, mi_col, bsize);

  for (plane = 0; plane < MAX_MB_PLANE; ++plane) {
    macroblockd_plane* pd = addr(ref xd->plane[plane]);
    memcpy(pd->above_context, a + num_4x4_blocks_wide * plane,
           (sizeof(ENTROPY_CONTEXT) * num_4x4_blocks_wide) >> pd->subsampling_x);
    memcpy(pd->left_context, l + num_4x4_blocks_high * plane,
           (sizeof(ENTROPY_CONTEXT) * num_4x4_blocks_high) >> pd->subsampling_y);
  }

  if (rd_cost->rate == INT_MAX) vp9_rd_cost_reset(rd_cost);

  ctx->rate = rd_cost->rate;
  ctx->dist = rd_cost->dist;
}

    private static void fill_mode_info_sb(VP9_COMMON* cm, MACROBLOCK* x, int mi_row, int mi_col, BLOCK_SIZE bsize, PC_TREE* pc_tree)
    {
  MACROBLOCKD* xd = &x->e_mbd;
  int bsl = b_width_log2_lookup[bsize]; int hbs = (1 << bsl) / 4;
  PARTITION_TYPE partition = pc_tree->partitioning;
  BLOCK_SIZE subsize = get_subsize(bsize, partition);

  Debug.Assert(bsize >= BLOCK_8X8);

  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  switch (partition) {
    case PARTITION_NONE:
      set_mode_info_offsets(cm, x, xd, mi_row, mi_col);
      *(xd->mi[0]) = pc_tree->none.mic;
      *(x->mbmi_ext) = pc_tree->none.mbmi_ext;
      duplicate_mode_info_in_sb(cm, xd, mi_row, mi_col, bsize);
      break;
    case PARTITION_VERT:
      set_mode_info_offsets(cm, x, xd, mi_row, mi_col);
      *(xd->mi[0]) = pc_tree->vertical[0].mic;
      *(x->mbmi_ext) = pc_tree->vertical[0].mbmi_ext;
      duplicate_mode_info_in_sb(cm, xd, mi_row, mi_col, subsize);

      if (mi_col + hbs < cm->mi_cols) {
        set_mode_info_offsets(cm, x, xd, mi_row, mi_col + hbs);
        *(xd->mi[0]) = pc_tree->vertical[1].mic;
        *(x->mbmi_ext) = pc_tree->vertical[1].mbmi_ext;
        duplicate_mode_info_in_sb(cm, xd, mi_row, mi_col + hbs, subsize);
      }
      break;
    case PARTITION_HORZ:
      set_mode_info_offsets(cm, x, xd, mi_row, mi_col);
      *(xd->mi[0]) = pc_tree->horizontal[0].mic;
      *(x->mbmi_ext) = pc_tree->horizontal[0].mbmi_ext;
      duplicate_mode_info_in_sb(cm, xd, mi_row, mi_col, subsize);
      if (mi_row + hbs < cm->mi_rows) {
        set_mode_info_offsets(cm, x, xd, mi_row + hbs, mi_col);
        *(xd->mi[0]) = pc_tree->horizontal[1].mic;
        *(x->mbmi_ext) = pc_tree->horizontal[1].mbmi_ext;
        duplicate_mode_info_in_sb(cm, xd, mi_row + hbs, mi_col, subsize);
      }
      break;
    case PARTITION_SPLIT: {
      fill_mode_info_sb(cm, x, mi_row, mi_col, subsize, pc_tree->u.split[0]);
      fill_mode_info_sb(cm, x, mi_row, mi_col + hbs, subsize,
                        pc_tree->u.split[1]);
      fill_mode_info_sb(cm, x, mi_row + hbs, mi_col, subsize,
                        pc_tree->u.split[2]);
      fill_mode_info_sb(cm, x, mi_row + hbs, mi_col + hbs, subsize,
                        pc_tree->u.split[3]);
      break;
    }
    default: break;
  }
}

    // Reset the prediction pixel ready flag recursively.
    private static void pred_pixel_ready_reset(PC_TREE* pc_tree, BLOCK_SIZE bsize)
    {
  pc_tree->none.pred_pixel_ready = 0;
  pc_tree->horizontal[0].pred_pixel_ready = 0;
  pc_tree->horizontal[1].pred_pixel_ready = 0;
  pc_tree->vertical[0].pred_pixel_ready = 0;
  pc_tree->vertical[1].pred_pixel_ready = 0;

  if (bsize > BLOCK_8X8) {
    BLOCK_SIZE subsize = get_subsize(bsize, PARTITION_SPLIT);
    int i;
    for (i = 0; i < 4; ++i)
      pred_pixel_ready_reset(pc_tree->u.split[i], subsize);
  }
}

    private static int ml_predict_var_partitioning(VP9_COMP* cpi, MACROBLOCK* x, BLOCK_SIZE bsize, int mi_row, int mi_col)
    {
  VP9_COMMON* cm = &cpi->common;
  NN_CONFIG* nn_config = null;

  switch (bsize) {
    case BLOCK_64X64: nn_config = &(*vp9_var_part_nnconfig_64); break;
    case BLOCK_32X32: nn_config = &(*vp9_var_part_nnconfig_32); break;
    case BLOCK_16X16: nn_config = &(*vp9_var_part_nnconfig_16); break;
    case BLOCK_8X8: break;
    default: Debug.Assert(false, "Unexpected block size."); return -1;
  }

  if (nn_config == null) return -1;

  ;

  {
    float thresh = cpi->oxcf.speed <= 5 ? 1.25f : 0.0f;
    float* features = stackalloc float[6] { 0.0f, 0, 0, 0, 0, 0 };
    int dc_q = vp9_dc_quant(cm->base_qindex, 0, cm->bit_depth);
    int feature_idx = 0;
    float* score = stackalloc float[2];

    features[feature_idx++] = logf((float)(dc_q * dc_q) / 256.0f + 1.0f);
    vp9_setup_src_planes(x, cpi->Source, mi_row, mi_col);
    {
      int bs = 4 * num_4x4_blocks_wide_lookup[bsize];
      BLOCK_SIZE subsize = get_subsize(bsize, PARTITION_SPLIT);
      int sb_offset_row = 8 * (mi_row & 7);
      int sb_offset_col = 8 * (mi_col & 7);
      uint8_t* pred = x->est_pred + sb_offset_row * 64 + sb_offset_col;
      uint8_t* src = x->plane[0].src.buf;
      int src_stride = x->plane[0].src.stride;
      int pred_stride = 64;
      uint sse;
      int i;
      // Variance of whole block.
      uint var = cpi->fn_ptr[bsize].vf(src, src_stride, pred, pred_stride, &sse);
      float factor = (var == 0) ? 1.0f : (1.0f / (float)var);

      features[feature_idx++] = logf((float)var + 1.0f);
      for (i = 0; i < 4; ++i) {
        int x_idx = (i & 1) * bs / 2;
        int y_idx = (i >> 1) * bs / 2;
        int src_offset = y_idx * src_stride + x_idx;
        int pred_offset = y_idx * pred_stride + x_idx;
        // Variance of quarter block.
        uint sub_var = cpi->fn_ptr[subsize].vf(src + src_offset, src_stride,
                                    pred + pred_offset, pred_stride, &sse);
        float var_ratio = (var == 0) ? 1.0f : factor * (float)sub_var;
        features[feature_idx++] = var_ratio;
      }
    }

    Debug.Assert(feature_idx == 6);
    nn_predict(features, nn_config, score);
    if (score[0] > thresh) return PARTITION_SPLIT;
    if (score[0] < -thresh) return PARTITION_NONE;
    return -1;
  }
}

    private static void nonrd_pick_partition(VP9_COMP* cpi, ThreadData* td, TileDataEnc* tile_data, TOKENEXTRA** tp, int mi_row, int mi_col, BLOCK_SIZE bsize, RD_COST* rd_cost, int do_recon, int64_t best_rd, PC_TREE* pc_tree)
    {
  SPEED_FEATURES* sf = &cpi->sf;
  VP9_COMMON* cm = &cpi->common;
  TileInfo* tile_info = &tile_data->tile_info;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  int ms = num_8x8_blocks_wide_lookup[bsize] / 2;
  TOKENEXTRA* tp_orig = *tp;
  PICK_MODE_CONTEXT* ctx = &pc_tree->none;
  int i;
  BLOCK_SIZE subsize = bsize;
  RD_COST this_rdc; RD_COST sum_rdc; RD_COST best_rdc;
  int do_split = ((bsize >= BLOCK_8X8) ? 1 : 0);
  int do_rect = 1;
  // Override skipping rectangular partition operations for edge blocks
  int force_horz_split = ((mi_row + ms >= cm->mi_rows) ? 1 : 0);
  int force_vert_split = ((mi_col + ms >= cm->mi_cols) ? 1 : 0);
  int xss = x->e_mbd.plane[1].subsampling_x;
  int yss = x->e_mbd.plane[1].subsampling_y;

  int partition_none_allowed = (((force_horz_split == 0) && (force_vert_split == 0)) ? 1 : 0);
  int partition_horz_allowed = (((force_vert_split == 0) && yss <= xss && bsize >= BLOCK_8X8) ? 1 : 0);
  int partition_vert_allowed = (((force_horz_split == 0) && xss <= yss && bsize >= BLOCK_8X8) ? 1 : 0);
  int use_ml_based_partitioning = ((sf->partition_search_type == ML_BASED_PARTITION) ? 1 : 0);


  // Avoid checking for rectangular partitions for speed >= 5.
  if (cpi->oxcf.speed >= 5) do_rect = 0;

  Debug.Assert(num_8x8_blocks_wide_lookup[bsize] ==
         num_8x8_blocks_high_lookup[bsize]);

  vp9_rd_cost_init(&sum_rdc);
  vp9_rd_cost_reset(&best_rdc);
  best_rdc.rdcost = best_rd;

  // Determine partition types in search according to the speed features.
  // The threshold set here has to be of square block size.
  if ((sf->auto_min_max_partition_size) != 0) {
    partition_none_allowed &=
        ((bsize <= x->max_partition_size && bsize >= x->min_partition_size) ? 1 : 0);
    partition_horz_allowed &=
        (((bsize <= x->max_partition_size && bsize > x->min_partition_size) ||
         (force_horz_split != 0)) ? 1 : 0);
    partition_vert_allowed &=
        (((bsize <= x->max_partition_size && bsize > x->min_partition_size) ||
         (force_vert_split != 0)) ? 1 : 0);
    do_split &= ((bsize > x->min_partition_size) ? 1 : 0);
  }
  if ((sf->use_square_partition_only) != 0) {
    partition_horz_allowed &= force_horz_split;
    partition_vert_allowed &= force_vert_split;
  }

  if (use_ml_based_partitioning != 0) {
    if ((partition_none_allowed != 0) || (do_split != 0)) do_rect = 0;
    if ((partition_none_allowed != 0) && (do_split != 0)) {
      int ml_predicted_partition = ml_predict_var_partitioning(cpi, x, bsize, mi_row, mi_col);
      if (ml_predicted_partition == PARTITION_NONE) do_split = 0;
      if (ml_predicted_partition == PARTITION_SPLIT) partition_none_allowed = 0;
    }
  }

  if ((partition_none_allowed == 0) && (do_split == 0)) do_rect = 1;

  ctx->pred_pixel_ready =
      ((!((partition_vert_allowed != 0) || (partition_horz_allowed != 0) || (do_split != 0))) ? 1 : 0);

  // PARTITION_NONE
  if (partition_none_allowed != 0) {
    nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, &this_rdc, bsize,
                        ctx);
    ctx->mic = *xd->mi[0];
    ctx->mbmi_ext = *x->mbmi_ext;
    ctx->skip_txfm[0] = x->skip_txfm[0];
    ctx->skip = x->skip;

    if (this_rdc.rate != INT_MAX) {
      int pl = partition_plane_context(xd, mi_row, mi_col, bsize);
      this_rdc.rate += cpi->partition_cost[pl][PARTITION_NONE];
      this_rdc.rdcost =
          ROUND_POWER_OF_TWO(((int64_t)( this_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( this_rdc.dist) << ( x->rddiv));
      if (this_rdc.rdcost < best_rdc.rdcost) {
        best_rdc = this_rdc;
        if (bsize >= BLOCK_8X8) pc_tree->partitioning = PARTITION_NONE;

        if (use_ml_based_partitioning == 0) {
          int64_t dist_breakout_thr = sf->partition_search_breakout_thr.dist;
          int64_t rate_breakout_thr = sf->partition_search_breakout_thr.rate;
          dist_breakout_thr >>=
              8 - (b_width_log2_lookup[bsize] + b_height_log2_lookup[bsize]);
          rate_breakout_thr *= num_pels_log2_lookup[bsize];
          if (((x->e_mbd.lossless) == 0) && this_rdc.rate < rate_breakout_thr &&
              this_rdc.dist < dist_breakout_thr) {
            do_split = 0;
            do_rect = 0;
          }
        }
      }
    }
  }

  // store estimated motion vector
  store_pred_mv(x, ctx);

  // PARTITION_SPLIT
  if (do_split != 0) {
    int pl = partition_plane_context(xd, mi_row, mi_col, bsize);
    sum_rdc.rate += cpi->partition_cost[pl][PARTITION_SPLIT];
    sum_rdc.rdcost = ROUND_POWER_OF_TWO(((int64_t)( sum_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( sum_rdc.dist) << ( x->rddiv));
    subsize = get_subsize(bsize, PARTITION_SPLIT);
    for (i = 0; i < 4 && sum_rdc.rdcost < best_rdc.rdcost; ++i) {
      int x_idx = (i & 1) * ms;
      int y_idx = (i >> 1) * ms;

      if (mi_row + y_idx >= cm->mi_rows || mi_col + x_idx >= cm->mi_cols)
        continue;
      load_pred_mv(x, ctx);
      nonrd_pick_partition(
          cpi, td, tile_data, tp, mi_row + y_idx, mi_col + x_idx, subsize,
          &this_rdc, 0, best_rdc.rdcost - sum_rdc.rdcost, pc_tree->u.split[i]);

      if (this_rdc.rate == INT_MAX) {
        vp9_rd_cost_reset(&sum_rdc);
      } else {
        sum_rdc.rate += this_rdc.rate;
        sum_rdc.dist += this_rdc.dist;
        sum_rdc.rdcost += this_rdc.rdcost;
      }
    }

    if (sum_rdc.rdcost < best_rdc.rdcost) {
      best_rdc = sum_rdc;
      pc_tree->partitioning = PARTITION_SPLIT;
    } else {
      // skip rectangular partition test when larger block size
      // gives better rd cost
      if ((sf->less_rectangular_check) != 0) do_rect &= ((partition_none_allowed == 0) ? 1 : 0);
    }
  }

  // PARTITION_HORZ
  if ((partition_horz_allowed != 0) && (do_rect != 0)) {
    subsize = get_subsize(bsize, PARTITION_HORZ);
    load_pred_mv(x, ctx);
    pc_tree->horizontal[0].pred_pixel_ready = 1;
    nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, &sum_rdc, subsize,
                        addr(ref pc_tree->horizontal[0]));

    pc_tree->horizontal[0].mic = *xd->mi[0];
    pc_tree->horizontal[0].mbmi_ext = *x->mbmi_ext;
    pc_tree->horizontal[0].skip_txfm[0] = x->skip_txfm[0];
    pc_tree->horizontal[0].skip = x->skip;

    if (sum_rdc.rdcost < best_rdc.rdcost && mi_row + ms < cm->mi_rows) {
      load_pred_mv(x, ctx);
      pc_tree->horizontal[1].pred_pixel_ready = 1;
      nonrd_pick_sb_modes(cpi, tile_data, x, mi_row + ms, mi_col, &this_rdc,
                          subsize, addr(ref pc_tree->horizontal[1]));

      pc_tree->horizontal[1].mic = *xd->mi[0];
      pc_tree->horizontal[1].mbmi_ext = *x->mbmi_ext;
      pc_tree->horizontal[1].skip_txfm[0] = x->skip_txfm[0];
      pc_tree->horizontal[1].skip = x->skip;

      if (this_rdc.rate == INT_MAX) {
        vp9_rd_cost_reset(&sum_rdc);
      } else {
        int pl = partition_plane_context(xd, mi_row, mi_col, bsize);
        this_rdc.rate += cpi->partition_cost[pl][PARTITION_HORZ];
        sum_rdc.rate += this_rdc.rate;
        sum_rdc.dist += this_rdc.dist;
        sum_rdc.rdcost =
            ROUND_POWER_OF_TWO(((int64_t)( sum_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( sum_rdc.dist) << ( x->rddiv));
      }
    }

    if (sum_rdc.rdcost < best_rdc.rdcost) {
      best_rdc = sum_rdc;
      pc_tree->partitioning = PARTITION_HORZ;
    } else {
      pred_pixel_ready_reset(pc_tree, bsize);
    }
  }

  // PARTITION_VERT
  if ((partition_vert_allowed != 0) && (do_rect != 0)) {
    subsize = get_subsize(bsize, PARTITION_VERT);
    load_pred_mv(x, ctx);
    pc_tree->vertical[0].pred_pixel_ready = 1;
    nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, &sum_rdc, subsize,
                        addr(ref pc_tree->vertical[0]));
    pc_tree->vertical[0].mic = *xd->mi[0];
    pc_tree->vertical[0].mbmi_ext = *x->mbmi_ext;
    pc_tree->vertical[0].skip_txfm[0] = x->skip_txfm[0];
    pc_tree->vertical[0].skip = x->skip;

    if (sum_rdc.rdcost < best_rdc.rdcost && mi_col + ms < cm->mi_cols) {
      load_pred_mv(x, ctx);
      pc_tree->vertical[1].pred_pixel_ready = 1;
      nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col + ms, &this_rdc,
                          subsize, addr(ref pc_tree->vertical[1]));
      pc_tree->vertical[1].mic = *xd->mi[0];
      pc_tree->vertical[1].mbmi_ext = *x->mbmi_ext;
      pc_tree->vertical[1].skip_txfm[0] = x->skip_txfm[0];
      pc_tree->vertical[1].skip = x->skip;

      if (this_rdc.rate == INT_MAX) {
        vp9_rd_cost_reset(&sum_rdc);
      } else {
        int pl = partition_plane_context(xd, mi_row, mi_col, bsize);
        sum_rdc.rate += cpi->partition_cost[pl][PARTITION_VERT];
        sum_rdc.rate += this_rdc.rate;
        sum_rdc.dist += this_rdc.dist;
        sum_rdc.rdcost =
            ROUND_POWER_OF_TWO(((int64_t)( sum_rdc.rate)) * (x->rdmult), VP9_PROB_COST_SHIFT) + (( sum_rdc.dist) << ( x->rddiv));
      }
    }

    if (sum_rdc.rdcost < best_rdc.rdcost) {
      best_rdc = sum_rdc;
      pc_tree->partitioning = PARTITION_VERT;
    } else {
      pred_pixel_ready_reset(pc_tree, bsize);
    }
  }

  *rd_cost = best_rdc;

  if (best_rdc.rate == INT_MAX) {
    vp9_rd_cost_reset(rd_cost);
    return;
  }

  // update mode info array
  fill_mode_info_sb(cm, x, mi_row, mi_col, bsize, pc_tree);

  if (best_rdc.rate < INT_MAX && best_rdc.dist < INT64_MAX && (do_recon != 0)) {
    int output_enabled = ((bsize == BLOCK_64X64) ? 1 : 0);
    encode_sb_rt(cpi, td, tile_info, tp, mi_row, mi_col, output_enabled, bsize,
                 pc_tree);
  }

  if (bsize == BLOCK_64X64 && (do_recon != 0)) {
    Debug.Assert(tp_orig < *tp);
    Debug.Assert(best_rdc.rate < INT_MAX);
    Debug.Assert(best_rdc.dist < INT64_MAX);
  } else {
    Debug.Assert(tp_orig == *tp);
  }
}

    private static void nonrd_select_partition(VP9_COMP* cpi, ThreadData* td, TileDataEnc* tile_data, MODE_INFO** mi, TOKENEXTRA** tp, int mi_row, int mi_col, BLOCK_SIZE bsize, int output_enabled, RD_COST* rd_cost, PC_TREE* pc_tree)
    {
  VP9_COMMON* cm = &cpi->common;
  TileInfo* tile_info = &tile_data->tile_info;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  int bsl = b_width_log2_lookup[bsize]; int hbs = (1 << bsl) / 4;
  int mis = cm->mi_stride;
  PARTITION_TYPE partition;
  BLOCK_SIZE subsize;
  RD_COST this_rdc;
  BLOCK_SIZE subsize_ref = (byte)(((cpi->sf.adapt_partition_source_sad) != 0) ? BLOCK_8X8 : BLOCK_16X16);

  vp9_rd_cost_reset(&this_rdc);
  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  subsize = (byte)((bsize >= BLOCK_8X8) ? mi[0]->sb_type : BLOCK_4X4);
  partition = partition_lookup[bsl][subsize];

  if (bsize == BLOCK_32X32 && subsize == BLOCK_32X32) {
    x->max_partition_size = BLOCK_32X32;
    x->min_partition_size = BLOCK_16X16;
    nonrd_pick_partition(cpi, td, tile_data, tp, mi_row, mi_col, bsize, rd_cost,
                         0, INT64_MAX, pc_tree);
  } else if (bsize == BLOCK_32X32 && partition != PARTITION_NONE &&
             subsize >= subsize_ref) {
    x->max_partition_size = BLOCK_32X32;
    x->min_partition_size = BLOCK_8X8;
    nonrd_pick_partition(cpi, td, tile_data, tp, mi_row, mi_col, bsize, rd_cost,
                         0, INT64_MAX, pc_tree);
  } else if (bsize == BLOCK_16X16 && partition != PARTITION_NONE) {
    x->max_partition_size = BLOCK_16X16;
    x->min_partition_size = BLOCK_8X8;
    nonrd_pick_partition(cpi, td, tile_data, tp, mi_row, mi_col, bsize, rd_cost,
                         0, INT64_MAX, pc_tree);
  } else {
    switch (partition) {
      case PARTITION_NONE:
        pc_tree->none.pred_pixel_ready = 1;
        nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, rd_cost, subsize,
                            &pc_tree->none);
        pc_tree->none.mic = *xd->mi[0];
        pc_tree->none.mbmi_ext = *x->mbmi_ext;
        pc_tree->none.skip_txfm[0] = x->skip_txfm[0];
        pc_tree->none.skip = x->skip;
        break;
      case PARTITION_VERT:
        pc_tree->vertical[0].pred_pixel_ready = 1;
        nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, rd_cost, subsize,
                            addr(ref pc_tree->vertical[0]));
        pc_tree->vertical[0].mic = *xd->mi[0];
        pc_tree->vertical[0].mbmi_ext = *x->mbmi_ext;
        pc_tree->vertical[0].skip_txfm[0] = x->skip_txfm[0];
        pc_tree->vertical[0].skip = x->skip;
        if (mi_col + hbs < cm->mi_cols) {
          pc_tree->vertical[1].pred_pixel_ready = 1;
          nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col + hbs,
                              &this_rdc, subsize, addr(ref pc_tree->vertical[1]));
          pc_tree->vertical[1].mic = *xd->mi[0];
          pc_tree->vertical[1].mbmi_ext = *x->mbmi_ext;
          pc_tree->vertical[1].skip_txfm[0] = x->skip_txfm[0];
          pc_tree->vertical[1].skip = x->skip;
          if (this_rdc.rate != INT_MAX && this_rdc.dist != INT64_MAX &&
              rd_cost->rate != INT_MAX && rd_cost->dist != INT64_MAX) {
            rd_cost->rate += this_rdc.rate;
            rd_cost->dist += this_rdc.dist;
          }
        }
        break;
      case PARTITION_HORZ:
        pc_tree->horizontal[0].pred_pixel_ready = 1;
        nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, rd_cost, subsize,
                            addr(ref pc_tree->horizontal[0]));
        pc_tree->horizontal[0].mic = *xd->mi[0];
        pc_tree->horizontal[0].mbmi_ext = *x->mbmi_ext;
        pc_tree->horizontal[0].skip_txfm[0] = x->skip_txfm[0];
        pc_tree->horizontal[0].skip = x->skip;
        if (mi_row + hbs < cm->mi_rows) {
          pc_tree->horizontal[1].pred_pixel_ready = 1;
          nonrd_pick_sb_modes(cpi, tile_data, x, mi_row + hbs, mi_col,
                              &this_rdc, subsize, addr(ref pc_tree->horizontal[1]));
          pc_tree->horizontal[1].mic = *xd->mi[0];
          pc_tree->horizontal[1].mbmi_ext = *x->mbmi_ext;
          pc_tree->horizontal[1].skip_txfm[0] = x->skip_txfm[0];
          pc_tree->horizontal[1].skip = x->skip;
          if (this_rdc.rate != INT_MAX && this_rdc.dist != INT64_MAX &&
              rd_cost->rate != INT_MAX && rd_cost->dist != INT64_MAX) {
            rd_cost->rate += this_rdc.rate;
            rd_cost->dist += this_rdc.dist;
          }
        }
        break;
      default:
        Debug.Assert(partition == PARTITION_SPLIT);
        subsize = get_subsize(bsize, PARTITION_SPLIT);
        nonrd_select_partition(cpi, td, tile_data, mi, tp, mi_row, mi_col,
                               subsize, output_enabled, rd_cost,
                               pc_tree->u.split[0]);
        nonrd_select_partition(cpi, td, tile_data, mi + hbs, tp, mi_row,
                               mi_col + hbs, subsize, output_enabled, &this_rdc,
                               pc_tree->u.split[1]);
        if (this_rdc.rate != INT_MAX && this_rdc.dist != INT64_MAX &&
            rd_cost->rate != INT_MAX && rd_cost->dist != INT64_MAX) {
          rd_cost->rate += this_rdc.rate;
          rd_cost->dist += this_rdc.dist;
        }
        nonrd_select_partition(cpi, td, tile_data, mi + hbs * mis, tp,
                               mi_row + hbs, mi_col, subsize, output_enabled,
                               &this_rdc, pc_tree->u.split[2]);
        if (this_rdc.rate != INT_MAX && this_rdc.dist != INT64_MAX &&
            rd_cost->rate != INT_MAX && rd_cost->dist != INT64_MAX) {
          rd_cost->rate += this_rdc.rate;
          rd_cost->dist += this_rdc.dist;
        }
        nonrd_select_partition(cpi, td, tile_data, mi + hbs * mis + hbs, tp,
                               mi_row + hbs, mi_col + hbs, subsize,
                               output_enabled, &this_rdc, pc_tree->u.split[3]);
        if (this_rdc.rate != INT_MAX && this_rdc.dist != INT64_MAX &&
            rd_cost->rate != INT_MAX && rd_cost->dist != INT64_MAX) {
          rd_cost->rate += this_rdc.rate;
          rd_cost->dist += this_rdc.dist;
        }
        break;
    }
  }

  if (bsize == BLOCK_64X64 && (output_enabled != 0))
    encode_sb_rt(cpi, td, tile_info, tp, mi_row, mi_col, 1, bsize, pc_tree);
}

    private static void nonrd_use_partition(VP9_COMP* cpi, ThreadData* td, TileDataEnc* tile_data, MODE_INFO** mi, TOKENEXTRA** tp, int mi_row, int mi_col, BLOCK_SIZE bsize, int output_enabled, RD_COST* dummy_cost, PC_TREE* pc_tree)
    {
  VP9_COMMON* cm = &cpi->common;
  TileInfo* tile_info = &tile_data->tile_info;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  int bsl = b_width_log2_lookup[bsize]; int hbs = (1 << bsl) / 4;
  int mis = cm->mi_stride;
  PARTITION_TYPE partition;
  BLOCK_SIZE subsize;

  if (mi_row >= cm->mi_rows || mi_col >= cm->mi_cols) return;

  subsize = (byte)((bsize >= BLOCK_8X8) ? mi[0]->sb_type : BLOCK_4X4);
  partition = partition_lookup[bsl][subsize];

  if ((output_enabled != 0) && bsize != BLOCK_4X4) {
    int ctx = partition_plane_context(xd, mi_row, mi_col, bsize);
    td->counts->partition[ctx][partition]++;
  }

  switch (partition) {
    case PARTITION_NONE:
      pc_tree->none.pred_pixel_ready = 1;
      nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, dummy_cost,
                          subsize, &pc_tree->none);
      pc_tree->none.mic = *xd->mi[0];
      pc_tree->none.mbmi_ext = *x->mbmi_ext;
      pc_tree->none.skip_txfm[0] = x->skip_txfm[0];
      pc_tree->none.skip = x->skip;
      encode_b_rt(cpi, td, tile_info, tp, mi_row, mi_col, output_enabled,
                  subsize, &pc_tree->none);
      break;
    case PARTITION_VERT:
      pc_tree->vertical[0].pred_pixel_ready = 1;
      nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, dummy_cost,
                          subsize, addr(ref pc_tree->vertical[0]));
      pc_tree->vertical[0].mic = *xd->mi[0];
      pc_tree->vertical[0].mbmi_ext = *x->mbmi_ext;
      pc_tree->vertical[0].skip_txfm[0] = x->skip_txfm[0];
      pc_tree->vertical[0].skip = x->skip;
      encode_b_rt(cpi, td, tile_info, tp, mi_row, mi_col, output_enabled,
                  subsize, addr(ref pc_tree->vertical[0]));
      if (mi_col + hbs < cm->mi_cols && bsize > BLOCK_8X8) {
        pc_tree->vertical[1].pred_pixel_ready = 1;
        nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col + hbs, dummy_cost,
                            subsize, addr(ref pc_tree->vertical[1]));
        pc_tree->vertical[1].mic = *xd->mi[0];
        pc_tree->vertical[1].mbmi_ext = *x->mbmi_ext;
        pc_tree->vertical[1].skip_txfm[0] = x->skip_txfm[0];
        pc_tree->vertical[1].skip = x->skip;
        encode_b_rt(cpi, td, tile_info, tp, mi_row, mi_col + hbs,
                    output_enabled, subsize, addr(ref pc_tree->vertical[1]));
      }
      break;
    case PARTITION_HORZ:
      pc_tree->horizontal[0].pred_pixel_ready = 1;
      nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, dummy_cost,
                          subsize, addr(ref pc_tree->horizontal[0]));
      pc_tree->horizontal[0].mic = *xd->mi[0];
      pc_tree->horizontal[0].mbmi_ext = *x->mbmi_ext;
      pc_tree->horizontal[0].skip_txfm[0] = x->skip_txfm[0];
      pc_tree->horizontal[0].skip = x->skip;
      encode_b_rt(cpi, td, tile_info, tp, mi_row, mi_col, output_enabled,
                  subsize, addr(ref pc_tree->horizontal[0]));

      if (mi_row + hbs < cm->mi_rows && bsize > BLOCK_8X8) {
        pc_tree->horizontal[1].pred_pixel_ready = 1;
        nonrd_pick_sb_modes(cpi, tile_data, x, mi_row + hbs, mi_col, dummy_cost,
                            subsize, addr(ref pc_tree->horizontal[1]));
        pc_tree->horizontal[1].mic = *xd->mi[0];
        pc_tree->horizontal[1].mbmi_ext = *x->mbmi_ext;
        pc_tree->horizontal[1].skip_txfm[0] = x->skip_txfm[0];
        pc_tree->horizontal[1].skip = x->skip;
        encode_b_rt(cpi, td, tile_info, tp, mi_row + hbs, mi_col,
                    output_enabled, subsize, addr(ref pc_tree->horizontal[1]));
      }
      break;
    default:
      Debug.Assert(partition == PARTITION_SPLIT);
      subsize = get_subsize(bsize, PARTITION_SPLIT);
      if (bsize == BLOCK_8X8) {
        nonrd_pick_sb_modes(cpi, tile_data, x, mi_row, mi_col, dummy_cost,
                            subsize, pc_tree->u.leaf_split[0]);
        encode_b_rt(cpi, td, tile_info, tp, mi_row, mi_col, output_enabled,
                    subsize, pc_tree->u.leaf_split[0]);
      } else {
        nonrd_use_partition(cpi, td, tile_data, mi, tp, mi_row, mi_col, subsize,
                            output_enabled, dummy_cost, pc_tree->u.split[0]);
        nonrd_use_partition(cpi, td, tile_data, mi + hbs, tp, mi_row,
                            mi_col + hbs, subsize, output_enabled, dummy_cost,
                            pc_tree->u.split[1]);
        nonrd_use_partition(cpi, td, tile_data, mi + hbs * mis, tp,
                            mi_row + hbs, mi_col, subsize, output_enabled,
                            dummy_cost, pc_tree->u.split[2]);
        nonrd_use_partition(cpi, td, tile_data, mi + hbs * mis + hbs, tp,
                            mi_row + hbs, mi_col + hbs, subsize, output_enabled,
                            dummy_cost, pc_tree->u.split[3]);
      }
      break;
  }

  if (partition != PARTITION_SPLIT || bsize == BLOCK_8X8)
    update_partition_context(xd, mi_row, mi_col, subsize, bsize);
}

    // Get a prediction(stored in x->est_pred) for the whole 64x64 superblock.
    private static void get_estimated_pred(VP9_COMP* cpi, TileInfo* tile, MACROBLOCK* x, int mi_row, int mi_col)
    {
  VP9_COMMON* cm = &cpi->common;
  int is_key_frame = frame_is_intra_only(cm);
  MACROBLOCKD* xd = &x->e_mbd;

  set_offsets(cpi, tile, x, mi_row, mi_col, BLOCK_64X64);

  if (is_key_frame == 0) {
    MODE_INFO* mi = xd->mi[0];
    YV12_BUFFER_CONFIG* yv12 = get_ref_frame_buffer(cpi, LAST_FRAME);
    YV12_BUFFER_CONFIG* yv12_g = null;
    BLOCK_SIZE bsize = (byte)(BLOCK_32X32 + ((mi_col + 4 < cm->mi_cols) ? 1 : 0) * 2 +
                             ((mi_row + 4 < cm->mi_rows) ? 1 : 0));
    uint y_sad_g; uint y_sad_thr;
    uint y_sad = UINT_MAX;

    Debug.Assert(yv12 != null);

    if (!(((is_one_pass_svc(cpi)) != 0) && ((cpi->svc.spatial_layer_id) != 0)) ||
        ((cpi->svc.use_gf_temporal_ref_current_layer) != 0)) {
      // For now, GOLDEN will not be used for non-zero spatial layers, since
      // it may not be a temporal reference.
      yv12_g = get_ref_frame_buffer(cpi, GOLDEN_FRAME);
    }

    // Only compute y_sad_g (sad for golden reference) for speed < 8.
    if (cpi->oxcf.speed < 8 && (yv12_g != null) && yv12_g != yv12 &&
        ((cpi->ref_frame_flags & VP9_GOLD_FLAG) != 0)) {
      vp9_setup_pre_planes(xd, 0, yv12_g, mi_row, mi_col,
                           addr(ref cm->frame_refs[GOLDEN_FRAME - 1].sf));
      y_sad_g = cpi->fn_ptr[bsize].sdf(
          x->plane[0].src.buf, x->plane[0].src.stride, xd->plane[0].pre[0].buf,
          xd->plane[0].pre[0].stride);
    } else {
      y_sad_g = UINT_MAX;
    }

    if (cpi->oxcf.lag_in_frames > 0 && cpi->oxcf.rc_mode == VPX_VBR &&
        ((cpi->rc.is_src_frame_alt_ref) != 0)) {
      yv12 = get_ref_frame_buffer(cpi, ALTREF_FRAME);
      vp9_setup_pre_planes(xd, 0, yv12, mi_row, mi_col,
                           addr(ref cm->frame_refs[ALTREF_FRAME - 1].sf));
      mi->ref_frame[0] = ALTREF_FRAME;
      y_sad_g = UINT_MAX;
    } else {
      vp9_setup_pre_planes(xd, 0, yv12, mi_row, mi_col,
                           addr(ref cm->frame_refs[LAST_FRAME - 1].sf));
      mi->ref_frame[0] = LAST_FRAME;
    }
    mi->ref_frame[1] = NO_REF_FRAME;
    mi->sb_type = BLOCK_64X64;
    mi->mv[0].as_int = 0;
    mi->interp_filter = BILINEAR;

    {
      MV dummy_mv = new MV { row = 0, col = 0 };
      y_sad = vp9_int_pro_motion_estimation(cpi, x, bsize, mi_row, mi_col,
                                            &dummy_mv);
      x->sb_use_mv_part = 1;
      x->sb_mvcol_part = mi->mv[0].as_mv.col;
      x->sb_mvrow_part = mi->mv[0].as_mv.row;
    }

    // Pick ref frame for partitioning, bias last frame when y_sad_g and y_sad
    // are close if short_circuit_low_temp_var is on.
    y_sad_thr = ((cpi->sf.short_circuit_low_temp_var) != 0) ? (y_sad * 7) >> 3 : y_sad;
    if (y_sad_g < y_sad_thr) {
      vp9_setup_pre_planes(xd, 0, yv12_g, mi_row, mi_col,
                           addr(ref cm->frame_refs[GOLDEN_FRAME - 1].sf));
      mi->ref_frame[0] = GOLDEN_FRAME;
      mi->mv[0].as_int = 0;
    } else {
      x->pred_mv[LAST_FRAME] = mi->mv[0].as_mv;
    }

    set_ref_ptrs(cm, xd, mi->ref_frame[0], mi->ref_frame[1]);
    xd->plane[0].dst.buf = x->est_pred;
    xd->plane[0].dst.stride = 64;
    vp9_build_inter_predictors_sb(xd, mi_row, mi_col, BLOCK_64X64);
  } else {
    memset(x->est_pred, 128, 64 * 64 * sizeof(uint8_t));
  }
}

    private static void encode_nonrd_sb_row(VP9_COMP* cpi, ThreadData* td, TileDataEnc* tile_data, int mi_row, TOKENEXTRA** tp)
    {
  SPEED_FEATURES* sf = &cpi->sf;
  VP9_COMMON* cm = &cpi->common;
  TileInfo* tile_info = &tile_data->tile_info;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  int mi_col_start = tile_info->mi_col_start;
  int mi_col_end = tile_info->mi_col_end;
  int mi_col;
  int sb_row = mi_row >> MI_BLOCK_SIZE_LOG2;
  int num_sb_cols = get_num_cols(tile_data->tile_info, MI_BLOCK_SIZE_LOG2);
  int sb_col_in_tile;

  // Initialize the left context for the new SB row
  memset(&xd->left_context, 0, (48 * sizeof(ENTROPY_CONTEXT)));
  memset(xd->left_seg_context, 0, (8 * sizeof(PARTITION_CONTEXT)));

  // Code each SB in the row
  for (mi_col = mi_col_start, sb_col_in_tile = 0; mi_col < mi_col_end;
       mi_col += MI_BLOCK_SIZE, ++sb_col_in_tile) {
    segmentation* seg = &cm->seg;
    RD_COST dummy_rdc;
    int idx_str = cm->mi_stride * mi_row + mi_col;
    MODE_INFO** mi = cm->mi_grid_visible + idx_str;
    PARTITION_SEARCH_TYPE partition_search_type = sf->partition_search_type;
    BLOCK_SIZE bsize = BLOCK_64X64;
    int seg_skip = 0;
    int i;

    cpi->row_mt_sync_read_ptr(&tile_data->row_mt_sync, sb_row,
                                   sb_col_in_tile);

    if ((cpi->use_skin_detection) != 0) {
      vp9_compute_skin_sb(cpi, BLOCK_16X16, mi_row, mi_col);
    }

    x->source_variance = UINT_MAX;
    for (i = 0; i < MAX_REF_FRAMES; ++i) {
      x->pred_mv[i].row = INT16_MAX;
      x->pred_mv[i].col = INT16_MAX;
    }
    vp9_rd_cost_init(&dummy_rdc);
    x->color_sensitivity[0] = 0;
    x->color_sensitivity[1] = 0;
    x->sb_is_skin = 0;
    x->skip_low_source_sad = 0;
    x->lowvar_highsumdiff = 0;
    x->content_state_sb = 0;
    x->zero_temp_sad_source = 0;
    x->sb_use_mv_part = 0;
    x->sb_mvcol_part = 0;
    x->sb_mvrow_part = 0;
    x->sb_pickmode_part = 0;
    x->arf_frame_usage = 0;
    x->lastgolden_frame_usage = 0;

    if (((cpi->compute_source_sad_onepass) != 0) && ((cpi->sf.use_source_sad) != 0)) {
      int shift = cpi->Source->y_stride * (mi_row << 3) + (mi_col << 3);
      int sb_offset2 = ((cm->mi_cols + 7) >> 3) * (mi_row >> 3) + (mi_col >> 3);
      int64_t source_sad = (long)(avg_source_sad(cpi, x, shift, sb_offset2));
      if (((sf->adapt_partition_source_sad) != 0) &&
          (cpi->oxcf.rc_mode == VPX_VBR && ((cpi->rc.is_src_frame_alt_ref) == 0) &&
           source_sad > sf->adapt_partition_thresh &&
           (((cpi->refresh_golden_frame) != 0) || ((cpi->refresh_alt_ref_frame) != 0))))
        partition_search_type = REFERENCE_PARTITION;
    }

    if ((seg->enabled) != 0) {
      uint8_t* map = ((seg->update_map) != 0) ? cpi->segmentation_map : cm->last_frame_seg_map;
      int segment_id = get_segment_id(cm, map, BLOCK_64X64, mi_row, mi_col);
      seg_skip = segfeature_active(seg, segment_id, SEG_LVL_SKIP);

      if (((cpi->roi.enabled) != 0) && ((cpi->roi.skip[BACKGROUND_SEG_SKIP_ID]) != 0) &&
          cpi->rc.frames_since_key > FRAMES_NO_SKIPPING_AFTER_KEY &&
          x->content_state_sb > kLowSadLowSumdiff) {
        // For ROI with skip, force segment = 0 (no skip) over whole
        // superblock to avoid artifacts if temporal change in source_sad is
        // not 0.
        int xi; int yi;
        int bw = num_8x8_blocks_wide_lookup[BLOCK_64X64];
        int bh = num_8x8_blocks_high_lookup[BLOCK_64X64];
        int xmis = VPXMIN(cm->mi_cols - mi_col, bw);
        int ymis = VPXMIN(cm->mi_rows - mi_row, bh);
        int block_index = mi_row * cm->mi_cols + mi_col;
        set_mode_info_offsets(cm, x, xd, mi_row, mi_col);
        for (yi = 0; yi < ymis; yi++)
          for (xi = 0; xi < xmis; xi++) {
            int map_offset = block_index + yi * cm->mi_cols + xi;
            cpi->segmentation_map[map_offset] = 0;
          }
        set_segment_index(cpi, x, mi_row, mi_col, BLOCK_64X64, 0);
        seg_skip = 0;
      }
      if (seg_skip != 0) {
        partition_search_type = FIXED_PARTITION;
      }
    }

    // Set the partition type of the 64X64 block
    switch (partition_search_type) {
      case VAR_BASED_PARTITION:
        // TODO(jingning, marpan): The mode decision and encoding process
        // support both intra and inter sub8x8 block coding for RTC mode.
        // Tune the thresholds accordingly to use sub8x8 block coding for
        // coding performance improvement.
        choose_partitioning(cpi, tile_info, x, mi_row, mi_col);
        nonrd_use_partition(cpi, td, tile_data, mi, tp, mi_row, mi_col,
                            BLOCK_64X64, 1, &dummy_rdc, td->pc_root);
        break;
      case ML_BASED_PARTITION:
        get_estimated_pred(cpi, tile_info, x, mi_row, mi_col);
        x->max_partition_size = BLOCK_64X64;
        x->min_partition_size = BLOCK_8X8;
        x->sb_pickmode_part = 1;
        nonrd_pick_partition(cpi, td, tile_data, tp, mi_row, mi_col,
                             BLOCK_64X64, &dummy_rdc, 1, INT64_MAX,
                             td->pc_root);
        break;
      case SOURCE_VAR_BASED_PARTITION:
        set_source_var_based_partition(cpi, tile_info, x, mi, mi_row, mi_col);
        nonrd_use_partition(cpi, td, tile_data, mi, tp, mi_row, mi_col,
                            BLOCK_64X64, 1, &dummy_rdc, td->pc_root);
        break;
      case FIXED_PARTITION:
        if (seg_skip == 0) bsize = sf->always_this_block_size;
        set_fixed_partitioning(cpi, tile_info, mi, mi_row, mi_col, bsize);
        nonrd_use_partition(cpi, td, tile_data, mi, tp, mi_row, mi_col,
                            BLOCK_64X64, 1, &dummy_rdc, td->pc_root);
        break;
      default:
        Debug.Assert(partition_search_type == REFERENCE_PARTITION);
        x->sb_pickmode_part = 1;
        set_offsets(cpi, tile_info, x, mi_row, mi_col, BLOCK_64X64);
        // Use nonrd_pick_partition on scene-cut for VBR mode.
        // nonrd_pick_partition does not support 4x4 partition, so avoid it
        // on key frame for now.
        if ((cpi->oxcf.rc_mode == VPX_VBR && ((cpi->rc.high_source_sad) != 0) &&
             cpi->oxcf.speed < 6 && ((frame_is_intra_only(cm)) == 0) &&
             (((cpi->refresh_golden_frame) != 0) || ((cpi->refresh_alt_ref_frame) != 0)))) {
          // Use lower max_partition_size for low resolutions.
          if (cm->width <= 352 && cm->height <= 288)
            x->max_partition_size = BLOCK_32X32;
          else
            x->max_partition_size = BLOCK_64X64;
          x->min_partition_size = BLOCK_8X8;
          nonrd_pick_partition(cpi, td, tile_data, tp, mi_row, mi_col,
                               BLOCK_64X64, &dummy_rdc, 1, INT64_MAX,
                               td->pc_root);
        } else {
          choose_partitioning(cpi, tile_info, x, mi_row, mi_col);
          // TODO(marpan): Seems like nonrd_select_partition does not support
          // 4x4 partition. Since 4x4 is used on key frame, use this switch
          // for now.
          if ((frame_is_intra_only(cm)) != 0)
            nonrd_use_partition(cpi, td, tile_data, mi, tp, mi_row, mi_col,
                                BLOCK_64X64, 1, &dummy_rdc, td->pc_root);
          else
            nonrd_select_partition(cpi, td, tile_data, mi, tp, mi_row, mi_col,
                                   BLOCK_64X64, 1, &dummy_rdc, td->pc_root);
        }

        break;
    }

    // Update ref_frame usage for inter frame if this group is ARF group.
    if (((cpi->rc.is_src_frame_alt_ref) == 0) && ((cpi->refresh_golden_frame) == 0) &&
        ((cpi->refresh_alt_ref_frame) == 0) && ((cpi->rc.alt_ref_gf_group) != 0) &&
        ((cpi->sf.use_altref_onepass) != 0)) {
      int sboffset = ((cm->mi_cols + 7) >> 3) * (mi_row >> 3) + (mi_col >> 3);
      if (cpi->count_arf_frame_usage != null)
        cpi->count_arf_frame_usage[sboffset] = x->arf_frame_usage;
      if (cpi->count_lastgolden_frame_usage != null)
        cpi->count_lastgolden_frame_usage[sboffset] = x->lastgolden_frame_usage;
    }

    cpi->row_mt_sync_write_ptr(&tile_data->row_mt_sync, sb_row,
                                    sb_col_in_tile, num_sb_cols);
  }
}
    // end RTC play code

    private static uint32_t variance(Diff* d)
    {
  return d->sse - (uint32_t)(((int64_t)d->sum * d->sum) >> 8);
}

    private static int set_var_thresh_from_histogram(VP9_COMP* cpi)
    {
  SPEED_FEATURES* sf = &cpi->sf;
  VP9_COMMON* cm = &cpi->common;

  uint8_t* src = cpi->Source->y_buffer;
  uint8_t* last_src = cpi->Last_Source->y_buffer;
  int src_stride = cpi->Source->y_stride;
  int last_stride = cpi->Last_Source->y_stride;

  // Pick cutoff threshold
  int cutoff = (VPXMIN(cm->width, cm->height) >= 720)
                         ? (cm->MBs * VAR_HIST_LARGE_CUT_OFF / 100)
                         : (cm->MBs * VAR_HIST_SMALL_CUT_OFF / 100);
  int* hist = stackalloc int[VAR_HIST_BINS];
  Diff* var16 = cpi->source_diff_var;

  int sum = 0;
  int i; int j;

  memset(hist, 0, VAR_HIST_BINS * sizeof(int));

  for (i = 0; i < cm->mb_rows; i++) {
    for (j = 0; j < cm->mb_cols; j++) {
      vpx_get16x16var_simd(src, src_stride, last_src, last_stride, &var16->sse,
                      &var16->sum);
      var16->var = variance(var16);

      if (var16->var >= VAR_HIST_MAX_BG_VAR)
        hist[VAR_HIST_BINS - 1]++;
      else
        hist[var16->var / VAR_HIST_FACTOR]++;

      src += 16;
      last_src += 16;
      var16++;
    }

    src = src - cm->mb_cols * 16 + 16 * src_stride;
    last_src = last_src - cm->mb_cols * 16 + 16 * last_stride;
  }

  cpi->source_var_thresh = 0;

  if (hist[VAR_HIST_BINS - 1] < cutoff) {
    for (i = 0; i < VAR_HIST_BINS - 1; i++) {
      sum += hist[i];

      if (sum > cutoff) {
        cpi->source_var_thresh = (uint)((i + 1) * VAR_HIST_FACTOR);
        return 0;
      }
    }
  }

  return sf->search_type_check_frequency;
}

    private static void source_var_based_partition_search_method(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  SPEED_FEATURES* sf = &cpi->sf;

  if (cm->frame_type == KEY_FRAME) {
    // For key frame, use SEARCH_PARTITION.
    sf->partition_search_type = SEARCH_PARTITION;
  } else if ((cm->intra_only) != 0) {
    sf->partition_search_type = FIXED_PARTITION;
  } else {
    if (cm->last_width != cm->width || cm->last_height != cm->height) {
      if ((cpi->source_diff_var) != null) vpx_free(cpi->source_diff_var);

      { Debug.Assert((&cm->error)->setjmp != 0); cpi->source_diff_var = (Diff*)(vpx_calloc(cm->MBs, sizeof(Diff*))); if (cpi->source_diff_var == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->source_diff_var"); }
    }

    if ((cpi->frames_till_next_var_check) == 0)
      cpi->frames_till_next_var_check = set_var_thresh_from_histogram(cpi);

    if (cpi->frames_till_next_var_check > 0) {
      sf->partition_search_type = FIXED_PARTITION;
      cpi->frames_till_next_var_check--;
    }
  }
}

    private static int get_skip_encode_frame(VP9_COMMON* cm, ThreadData* td)
    {
  uint intra_count = 0; uint inter_count = 0;
  int j;

  for (j = 0; j < INTRA_INTER_CONTEXTS; ++j) {
    intra_count += td->counts->intra_inter[j][0];
    inter_count += td->counts->intra_inter[j][1];
  }

  return (((intra_count << 2) < inter_count && cm->frame_type != KEY_FRAME &&
         ((cm->show_frame) != 0)) ? 1 : 0);
}

    internal static void vp9_init_tile_data(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  int tile_rows = 1 << cm->log2_tile_rows;
  int tile_col; int tile_row;
  TOKENEXTRA* pre_tok = cpi->tile_tok[0][0];
  TOKENLIST* tplist = cpi->tplist[0][0];
  int tile_tok = 0;
  int tplist_count = 0;

  if (cpi->tile_data == null || cpi->allocated_tiles < tile_cols * tile_rows) {
    if (cpi->tile_data != null) {
      // Free the row mt memory in cpi->tile_data first.
      vp9_row_mt_mem_dealloc(cpi);
      vpx_free(cpi->tile_data);
    }
    cpi->allocated_tiles = 0;
    { Debug.Assert((&cm->error)->setjmp != 0); cpi->tile_data = (TileDataEnc*)(vpx_malloc(tile_cols * tile_rows * sizeof(TileDataEnc))); if (cpi->tile_data == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->tile_data"); }
    cpi->allocated_tiles = tile_cols * tile_rows;

    for (tile_row = 0; tile_row < tile_rows; ++tile_row)
      for (tile_col = 0; tile_col < tile_cols; ++tile_col) {
        TileDataEnc* tile_data = &cpi->tile_data[tile_row * tile_cols + tile_col];
        int i; int j;
        MV zero_mv = new MV { row = 0, col = 0 };
        for (i = 0; i < BLOCK_SIZES; ++i) {
          for (j = 0; j < MAX_MODES; ++j) {
            tile_data->thresh_freq_fact[i][j] = RD_THRESH_INIT_FACT;
            tile_data->thresh_freq_fact_prev[i][j] = RD_THRESH_INIT_FACT;
            tile_data->mode_map[i][j] = (sbyte)j;
          }
        }
        tile_data->firstpass_top_mv = zero_mv;
        tile_data->row_base_thresh_freq_fact = null;
      }
  }

  for (tile_row = 0; tile_row < tile_rows; ++tile_row) {
    for (tile_col = 0; tile_col < tile_cols; ++tile_col) {
      TileDataEnc* this_tile = &cpi->tile_data[tile_row * tile_cols + tile_col];
      TileInfo* tile_info = &this_tile->tile_info;
      if ((cpi->sf.adaptive_rd_thresh_row_mt) != 0) {
        vp9_row_mt_alloc_rd_thresh(cpi, this_tile);
      }
      vp9_tile_init(tile_info, cm, tile_row, tile_col);

      cpi->tile_tok[tile_row][tile_col] = pre_tok + tile_tok;
      pre_tok = cpi->tile_tok[tile_row][tile_col];
      tile_tok = allocated_tokens(*tile_info);

      cpi->tplist[tile_row][tile_col] = tplist + tplist_count;
      tplist = cpi->tplist[tile_row][tile_col];
      tplist_count = get_num_vert_units(*tile_info, MI_BLOCK_SIZE_LOG2);
    }
  }
}

    internal static void vp9_encode_sb_row(VP9_COMP* cpi, ThreadData* td, int tile_row, int tile_col, int mi_row)
    {
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  TileDataEnc* this_tile = &cpi->tile_data[tile_row * tile_cols + tile_col];
  TileInfo* tile_info = &this_tile->tile_info;
  TOKENEXTRA* tok = null;
  int tile_sb_row;
  int tile_mb_cols = (tile_info->mi_col_end - tile_info->mi_col_start + 1) >> 1;

  tile_sb_row = mi_cols_aligned_to_sb(mi_row - tile_info->mi_row_start) >>
                MI_BLOCK_SIZE_LOG2;
  get_start_tok(cpi, tile_row, tile_col, mi_row, &tok);
  cpi->tplist[tile_row][tile_col][tile_sb_row].start = tok;

  Debug.Assert((cpi->sf.use_nonrd_pick_mode) != 0);
  encode_nonrd_sb_row(cpi, td, this_tile, mi_row, &tok);

  cpi->tplist[tile_row][tile_col][tile_sb_row].stop = tok;
  cpi->tplist[tile_row][tile_col][tile_sb_row].count =
      (uint)(cpi->tplist[tile_row][tile_col][tile_sb_row].stop -
                     cpi->tplist[tile_row][tile_col][tile_sb_row].start);
  Debug.Assert(tok - cpi->tplist[tile_row][tile_col][tile_sb_row].start <=
         get_token_alloc(MI_BLOCK_SIZE >> 1, tile_mb_cols));

  _ = tile_mb_cols;
}

    internal static void vp9_encode_tile(VP9_COMP* cpi, ThreadData* td, int tile_row, int tile_col)
    {
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  TileDataEnc* this_tile = &cpi->tile_data[tile_row * tile_cols + tile_col];
  TileInfo* tile_info = &this_tile->tile_info;
  int mi_row_start = tile_info->mi_row_start;
  int mi_row_end = tile_info->mi_row_end;
  int mi_row;

  for (mi_row = mi_row_start; mi_row < mi_row_end; mi_row += MI_BLOCK_SIZE)
    vp9_encode_sb_row(cpi, td, tile_row, tile_col, mi_row);
}

    private static void encode_tiles(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  int tile_rows = 1 << cm->log2_tile_rows;
  int tile_col; int tile_row;

  vp9_init_tile_data(cpi);

  for (tile_row = 0; tile_row < tile_rows; ++tile_row)
    for (tile_col = 0; tile_col < tile_cols; ++tile_col)
      vp9_encode_tile(cpi, &cpi->td, tile_row, tile_col);
}

    private static int compare_kmeans_data(void* a, void* b)
    {
  if ((( KMEANS_DATA *)a)->value > (( KMEANS_DATA *)b)->value) {
    return 1;
  } else if ((( KMEANS_DATA *)a)->value <
             (( KMEANS_DATA *)b)->value) {
    return -1;
  } else {
    return 0;
  }
}

    private static void compute_boundary_ls(double* ctr_ls, int k, double* boundary_ls)
    {
  // boundary_ls[j] is the upper bound of data centered at ctr_ls[j]
  int j;
  for (j = 0; j < k - 1; ++j) {
    boundary_ls[j] = (ctr_ls[j] + ctr_ls[j + 1]) / 2.0;
  }
  boundary_ls[k - 1] = DBL_MAX;
}

    internal static int vp9_get_group_idx(double value, double* boundary_ls, int k)
    {
  int group_idx = 0;
  while (value >= boundary_ls[group_idx]) {
    ++group_idx;
    if (group_idx == k - 1) {
      break;
    }
  }
  return group_idx;
}

    internal static void vp9_kmeans(double* ctr_ls, double* boundary_ls, int* count_ls, int k, KMEANS_DATA* arr, int size)
    {
  int i; int j;
  int itr;
  int group_idx;
  double* sum = stackalloc double[MAX_KMEANS_GROUPS];
  int* count = stackalloc int[MAX_KMEANS_GROUPS];

  ;

  Debug.Assert(k >= 2 && k <= MAX_KMEANS_GROUPS);

  qsort(arr, (nuint)size, (nuint)(sizeof(KMEANS_DATA)), &compare_kmeans_data);

  // initialize the center points
  for (j = 0; j < k; ++j) {
    ctr_ls[j] = arr[(size * (2 * j + 1)) / (2 * k)].value;
  }

  for (itr = 0; itr < 10; ++itr) {
    compute_boundary_ls(ctr_ls, k, boundary_ls);
    for (i = 0; i < MAX_KMEANS_GROUPS; ++i) {
      sum[i] = 0;
      count[i] = 0;
    }

    // Both the data and centers are sorted in ascending order.
    // As each data point is processed in order, its corresponding group index
    // can only increase. So we only need to reset the group index to zero here.
    group_idx = 0;
    for (i = 0; i < size; ++i) {
      while (arr[i].value >= boundary_ls[group_idx]) {
        // place samples into clusters
        ++group_idx;
        if (group_idx == k - 1) {
          break;
        }
      }
      sum[group_idx] += arr[i].value;
      ++count[group_idx];
    }

    for (group_idx = 0; group_idx < k; ++group_idx) {
      if (count[group_idx] > 0)
        ctr_ls[group_idx] = sum[group_idx] / count[group_idx];

      sum[group_idx] = 0;
      count[group_idx] = 0;
    }
  }

  // compute group_idx, boundary_ls and count_ls
  for (j = 0; j < k; ++j) {
    count_ls[j] = 0;
  }
  compute_boundary_ls(ctr_ls, k, boundary_ls);
  group_idx = 0;
  for (i = 0; i < size; ++i) {
    while (arr[i].value >= boundary_ls[group_idx]) {
      ++group_idx;
      if (group_idx == k - 1) {
        break;
      }
    }
    arr[i].group_idx = group_idx;
    ++count_ls[group_idx];
  }
}

    private static void encode_frame_internal(VP9_COMP* cpi)
    {
  SPEED_FEATURES* sf = &cpi->sf;
  ThreadData* td = &cpi->td;
  MACROBLOCK* x = &td->mb;
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCKD* xd = &x->e_mbd;
  int gf_group_index = cpi->twopass.gf_group.index;

  xd->mi = cm->mi_grid_visible;
  xd->mi[0] = cm->mi;
  vp9_zero(ref *td->counts);
  vp9_zero(ref cpi->td.rd_counts);

  xd->lossless = ((cm->base_qindex == 0 && cm->y_dc_delta_q == 0 &&
                 cm->uv_dc_delta_q == 0 && cm->uv_ac_delta_q == 0) ? 1 : 0);

  x->fwd_txfm4x4 = ((xd->lossless) != 0) ? &vp9_fwht4x4_c : &vpx_fdct4x4_simd;
  x->inv_txfm_add = ((xd->lossless) != 0) ? &vp9_iwht4x4_add : &vp9_idct4x4_add;
  x->optimize = ((sf->optimize_coefficients == 1 && cpi->oxcf.pass != 1) ? 1 : 0);
  if ((xd->lossless) != 0) x->optimize = 0;
  x->sharpness = cpi->oxcf.sharpness;
  x->adjust_rdmult_by_segment = ((cpi->oxcf.aq_mode == VARIANCE_AQ) ? 1 : 0);

  cm->tx_mode = select_tx_mode(cpi, xd);

  vp9_frame_init_quantizer(cpi);

  vp9_initialize_rd_consts(cpi);
  vp9_initialize_me_consts(cpi, x, cm->base_qindex);
  init_encode_frame_mb_context(cpi);
  cm->use_prev_frame_mvs =
      ((((cm->error_resilient_mode) == 0) && cm->width == cm->last_width &&
      cm->height == cm->last_height && ((cm->intra_only) == 0) && ((cm->last_show_frame) != 0)) ? 1 : 0);
  // Special case: set prev_mi to NULL when the previous mode info
  // context cannot be used.
  cm->prev_mi =
      ((cm->use_prev_frame_mvs) != 0) ? cm->prev_mip + cm->mi_stride + 1 : null;

  x->quant_fp = cpi->sf.use_quant_fp;
  memset(x->skip_txfm, 0, (MAX_MB_PLANE << 2) * sizeof(uint8_t));
  if ((sf->use_nonrd_pick_mode) != 0) {
    // Initialize internal buffer pointers for rtc coding, where non-RD
    // mode decision is used and hence no buffer pointer swap needed.
    int i;
    macroblock_plane* p = (macroblock_plane*)&(x->plane);
    macroblockd_plane* pd = (macroblockd_plane*)&(xd->plane);
    PICK_MODE_CONTEXT* ctx = &cpi->td.pc_root->none;

    for (i = 0; i < MAX_MB_PLANE; ++i) {
      p[i].coeff = ctx->coeff_pbuf[i][0];
      p[i].qcoeff = ctx->qcoeff_pbuf[i][0];
      pd[i].dqcoeff = ctx->dqcoeff_pbuf[i][0];
      p[i].eobs = ctx->eobs_pbuf[i][0];
    }
    vp9_zero(ref x->zcoeff_blk);

    if (cm->frame_type != KEY_FRAME && cpi->rc.frames_since_golden == 0 &&
        !(cpi->oxcf.lag_in_frames > 0 && cpi->oxcf.rc_mode == VPX_VBR) &&
        ((cpi->use_svc) == 0))
      cpi->ref_frame_flags &= (~VP9_GOLD_FLAG);

    if (sf->partition_search_type == SOURCE_VAR_BASED_PARTITION)
      source_var_based_partition_search_method(cpi);
  } else if ((gf_group_index != 0) && gf_group_index < MAX_ARF_GOP_SIZE &&
             ((cpi->sf.enable_tpl_model) != 0)) {
    TplDepFrame* tpl_frame = addr(ref cpi->tpl_stats[cpi->twopass.gf_group.index]);
    TplDepStats* tpl_stats = tpl_frame->tpl_stats_ptr;

    int tpl_stride = tpl_frame->stride;
    int64_t intra_cost_base = 0;
    int64_t mc_dep_cost_base = 0;
    int row; int col;

    for (row = 0; row < cm->mi_rows && ((tpl_frame->is_valid) != 0); ++row) {
      for (col = 0; col < cm->mi_cols; ++col) {
        TplDepStats* this_stats = &tpl_stats[row * tpl_stride + col];
        intra_cost_base += this_stats->intra_cost;
        mc_dep_cost_base += this_stats->mc_dep_cost;
      }
    }

    ;

    if ((tpl_frame->is_valid) != 0)
      cpi->rd.r0 = (double)intra_cost_base / mc_dep_cost_base;
  }

  for (MV_REFERENCE_FRAME ref_frame = LAST_FRAME; ref_frame <= ALTREF_FRAME;
       ++ref_frame) {
    if ((cpi->ref_frame_flags & ref_frame_to_flag(ref_frame)) != 0) {
      if (cm->frame_refs[ref_frame - 1].sf.x_scale_fp == REF_INVALID_SCALE ||
          cm->frame_refs[ref_frame - 1].sf.y_scale_fp == REF_INVALID_SCALE)
        cpi->ref_frame_flags &= ~ref_frame_to_flag(ref_frame);
    }
  }

  // Frame segmentation
  if (cpi->oxcf.aq_mode == PERCEPTUAL_AQ) build_kmeans_segmentation(cpi);

  {

    if ((cpi->row_mt) == 0) {
      cpi->row_mt_sync_read_ptr = &vp9_row_mt_sync_read_dummy;
      cpi->row_mt_sync_write_ptr = &vp9_row_mt_sync_write_dummy;
      // If allowed, encoding tiles in parallel with one thread handling one
      // tile when row based multi-threading is disabled.
      if (VPXMIN(cpi->oxcf.max_threads, 1 << cm->log2_tile_cols) > 1)
        vp9_encode_tiles_mt(cpi);
      else
        encode_tiles(cpi);
    } else {
      cpi->row_mt_sync_read_ptr = &vp9_row_mt_sync_read;
      cpi->row_mt_sync_write_ptr = &vp9_row_mt_sync_write;
      vp9_encode_tiles_row_mt(cpi);
    }

  }

  sf->skip_encode_frame =
      ((sf->skip_encode_sb) != 0) ? get_skip_encode_frame(cm, td) : 0;

}

    private static INTERP_FILTER get_interp_filter(int64_t* threshes, int is_alt_ref)
    {
  if ((is_alt_ref == 0) && threshes[EIGHTTAP_SMOOTH] > threshes[EIGHTTAP] &&
      threshes[EIGHTTAP_SMOOTH] > threshes[EIGHTTAP_SHARP] &&
      threshes[EIGHTTAP_SMOOTH] > threshes[SWITCHABLE - 1]) {
    return EIGHTTAP_SMOOTH;
  } else if (threshes[EIGHTTAP_SHARP] > threshes[EIGHTTAP] &&
             threshes[EIGHTTAP_SHARP] > threshes[SWITCHABLE - 1]) {
    return EIGHTTAP_SHARP;
  } else if (threshes[EIGHTTAP] > threshes[SWITCHABLE - 1]) {
    return EIGHTTAP;
  } else {
    return SWITCHABLE;
  }
}

    private static int compute_frame_aq_offset(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  MODE_INFO** mi_8x8_ptr = cm->mi_grid_visible;
  segmentation* seg = &cm->seg;

  int mi_row; int mi_col;
  int sum_delta = 0;
  int qdelta_index;
  int segment_id;

  for (mi_row = 0; mi_row < cm->mi_rows; mi_row++) {
    MODE_INFO** mi_8x8 = mi_8x8_ptr;
    for (mi_col = 0; mi_col < cm->mi_cols; mi_col++, mi_8x8++) {
      segment_id = mi_8x8[0]->segment_id;
      qdelta_index = get_segdata(seg, segment_id, SEG_LVL_ALT_Q);
      sum_delta += qdelta_index;
    }
    mi_8x8_ptr += cm->mi_stride;
  }

  return sum_delta / (cm->mi_rows * cm->mi_cols);
}

    private static void restore_encode_params(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int tile_idx;
  int i; int j;
  TileDataEnc* tile_data;
  RD_OPT* rd_opt = &cpi->rd;
  for (i = 0; i < MAX_REF_FRAMES; i++) {
    for (j = 0; j < REFERENCE_MODES; j++)
      rd_opt->prediction_type_threshes[i][j] =
          rd_opt->prediction_type_threshes_prev[i][j];

    for (j = 0; j < SWITCHABLE_FILTER_CONTEXTS; j++)
      rd_opt->filter_threshes[i][j] = rd_opt->filter_threshes_prev[i][j];
  }

  for (tile_idx = 0; tile_idx < cpi->allocated_tiles; tile_idx++) {
    Debug.Assert((cpi->tile_data) != null);
    tile_data = &cpi->tile_data[tile_idx];
    do {                                   
    Debug.Assert((390 * sizeof(int)) == (390 * sizeof(int))); 
    memcpy((void*)&(tile_data->thresh_freq_fact),  (void*)&(tile_data->thresh_freq_fact_prev), (390 * sizeof(int)));      
  } while (0 != 0);
  }

  cm->interp_filter = cpi->sf.default_interp_filter;
}

    internal static void vp9_encode_frame(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;

  restore_encode_params(cpi);

  // In the longer term the encoder should be generalized to match the
  // decoder such that we allow compound where one of the 3 buffers has a
  // different sign bias and that buffer is then the fixed ref. However, this
  // requires further work in the rd loop. For now the only supported encoder
  // side behavior is where the ALT ref buffer has opposite sign bias to
  // the other two.
  if ((frame_is_intra_only(cm)) == 0) {
    if ((vp9_compound_reference_allowed(cm)) != 0) {
      cpi->allow_comp_inter_inter = 1;
      vp9_setup_compound_reference_mode(cm);
    } else {
      cpi->allow_comp_inter_inter = 0;
    }
  }

  if ((cpi->sf.frame_parameter_update) != 0) {
    int i;
    RD_OPT* rd_opt = &cpi->rd;
    FRAME_COUNTS* counts = cpi->td.counts;
    RD_COUNTS* rdc = &cpi->td.rd_counts;

    // This code does a single RD pass over the whole frame assuming
    // either compound, single or hybrid prediction as per whatever has
    // worked best for that type of frame in the past.
    // It also predicts whether another coding mode would have worked
    // better than this coding mode. If that is the case, it remembers
    // that for subsequent frames.
    // It also does the same analysis for transform size selection.
    MV_REFERENCE_FRAME frame_type = get_frame_type(cpi);
    int64_t* mode_thrs = (long*)addr(ref rd_opt->prediction_type_threshes[frame_type]);
    int64_t* filter_thrs = (long*)addr(ref rd_opt->filter_threshes[frame_type]);
    int is_alt_ref = ((frame_type == ALTREF_FRAME) ? 1 : 0);

    /* prediction (compound, single or hybrid) mode selection */
    if ((is_alt_ref != 0) || ((cpi->allow_comp_inter_inter) == 0))
      cm->reference_mode = SINGLE_REFERENCE;
    else if (mode_thrs[COMPOUND_REFERENCE] > mode_thrs[SINGLE_REFERENCE] &&
             mode_thrs[COMPOUND_REFERENCE] > mode_thrs[REFERENCE_MODE_SELECT] &&
             ((check_dual_ref_flags(cpi)) != 0) && cpi->static_mb_pct == 100)
      cm->reference_mode = COMPOUND_REFERENCE;
    else if (mode_thrs[SINGLE_REFERENCE] > mode_thrs[REFERENCE_MODE_SELECT])
      cm->reference_mode = SINGLE_REFERENCE;
    else
      cm->reference_mode = REFERENCE_MODE_SELECT;

    if (cm->interp_filter == SWITCHABLE)
      cm->interp_filter = get_interp_filter(filter_thrs, is_alt_ref);

    encode_frame_internal(cpi);

    for (i = 0; i < REFERENCE_MODES; ++i)
      mode_thrs[i] = (mode_thrs[i] + rdc->comp_pred_diff[i] / cm->MBs) / 2;

    for (i = 0; i < SWITCHABLE_FILTER_CONTEXTS; ++i)
      filter_thrs[i] = (filter_thrs[i] + rdc->filter_diff[i] / cm->MBs) / 2;

    if (cm->reference_mode == REFERENCE_MODE_SELECT) {
      int single_count_zero = 0;
      int comp_count_zero = 0;

      for (i = 0; i < COMP_INTER_CONTEXTS; i++) {
        single_count_zero += unchecked((int)(counts->comp_inter[i][0]));
        comp_count_zero += unchecked((int)(counts->comp_inter[i][1]));
      }

      if (comp_count_zero == 0) {
        cm->reference_mode = SINGLE_REFERENCE;
        vp9_zero(ref counts->comp_inter);
      } else if (single_count_zero == 0) {
        cm->reference_mode = COMPOUND_REFERENCE;
        vp9_zero(ref counts->comp_inter);
      }
    }

    if (cm->tx_mode == TX_MODE_SELECT) {
      int count4x4 = 0;
      int count8x8_lp = 0; int count8x8_8x8p = 0;
      int count16x16_16x16p = 0; int count16x16_lp = 0;
      int count32x32 = 0;

      for (i = 0; i < TX_SIZE_CONTEXTS; ++i) {
        count4x4 += unchecked((int)(counts->tx.p32x32[i][TX_4X4]));
        count4x4 += unchecked((int)(counts->tx.p16x16[i][TX_4X4]));
        count4x4 += unchecked((int)(counts->tx.p8x8[i][TX_4X4]));

        count8x8_lp += unchecked((int)(counts->tx.p32x32[i][TX_8X8]));
        count8x8_lp += unchecked((int)(counts->tx.p16x16[i][TX_8X8]));
        count8x8_8x8p += unchecked((int)(counts->tx.p8x8[i][TX_8X8]));

        count16x16_16x16p += unchecked((int)(counts->tx.p16x16[i][TX_16X16]));
        count16x16_lp += unchecked((int)(counts->tx.p32x32[i][TX_16X16]));
        count32x32 += unchecked((int)(counts->tx.p32x32[i][TX_32X32]));
      }
      if (count4x4 == 0 && count16x16_lp == 0 && count16x16_16x16p == 0 &&
          count32x32 == 0) {
        cm->tx_mode = ALLOW_8X8;
        reset_skip_tx_size(cm, TX_8X8);
      } else if (count8x8_8x8p == 0 && count16x16_16x16p == 0 &&
                 count8x8_lp == 0 && count16x16_lp == 0 && count32x32 == 0) {
        cm->tx_mode = ONLY_4X4;
        reset_skip_tx_size(cm, TX_4X4);
      } else if (count8x8_lp == 0 && count16x16_lp == 0 && count4x4 == 0) {
        cm->tx_mode = ALLOW_32X32;
      } else if (count32x32 == 0 && count8x8_lp == 0 && count4x4 == 0) {
        cm->tx_mode = ALLOW_16X16;
        reset_skip_tx_size(cm, TX_16X16);
      }
    }
  } else {
    FRAME_COUNTS* counts = cpi->td.counts;
    cm->reference_mode = SINGLE_REFERENCE;
    if (((cpi->allow_comp_inter_inter) != 0) && ((cpi->sf.use_compound_nonrd_pickmode) != 0) &&
        ((cpi->rc.alt_ref_gf_group) != 0) && ((cpi->rc.is_src_frame_alt_ref) == 0) &&
        cm->frame_type != KEY_FRAME)
      cm->reference_mode = REFERENCE_MODE_SELECT;

    encode_frame_internal(cpi);

    if (cm->reference_mode == REFERENCE_MODE_SELECT) {
      int single_count_zero = 0;
      int comp_count_zero = 0;
      int i;
      for (i = 0; i < COMP_INTER_CONTEXTS; i++) {
        single_count_zero += unchecked((int)(counts->comp_inter[i][0]));
        comp_count_zero += unchecked((int)(counts->comp_inter[i][1]));
      }
      if (comp_count_zero == 0) {
        cm->reference_mode = SINGLE_REFERENCE;
        vp9_zero(ref counts->comp_inter);
      } else if (single_count_zero == 0) {
        cm->reference_mode = COMPOUND_REFERENCE;
        vp9_zero(ref counts->comp_inter);
      }
    }
  }

  // If segmented AQ is enabled compute the average AQ weighting.
  if (((cm->seg.enabled) != 0) && (cpi->oxcf.aq_mode != NO_AQ) &&
      (((cm->seg.update_map) != 0) || ((cm->seg.update_data) != 0))) {
    cm->seg.aq_av_offset = compute_frame_aq_offset(cpi);
  }
}

    private static void sum_intra_stats(FRAME_COUNTS* counts, MODE_INFO* mi)
    {
  PREDICTION_MODE y_mode = mi->mode;
  PREDICTION_MODE uv_mode = mi->uv_mode;
  BLOCK_SIZE bsize = mi->sb_type;

  if (bsize < BLOCK_8X8) {
    int idx; int idy;
    int num_4x4_w = num_4x4_blocks_wide_lookup[bsize];
    int num_4x4_h = num_4x4_blocks_high_lookup[bsize];
    for (idy = 0; idy < 2; idy += num_4x4_h)
      for (idx = 0; idx < 2; idx += num_4x4_w)
        ++counts->y_mode[0][mi->bmi[idy * 2 + idx].as_mode];
  } else {
    ++counts->y_mode[size_group_lookup[bsize]][y_mode];
  }

  ++counts->uv_mode[y_mode][uv_mode];
}

    private static void update_zeromv_cnt(VP9_COMP* cpi, MODE_INFO* mi, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  VP9_COMMON* cm = &cpi->common;
  MV mv = mi->mv[0].as_mv;
  int bw = num_8x8_blocks_wide_lookup[bsize];
  int bh = num_8x8_blocks_high_lookup[bsize];
  int xmis = VPXMIN(cm->mi_cols - mi_col, bw);
  int ymis = VPXMIN(cm->mi_rows - mi_row, bh);
  int block_index = mi_row * cm->mi_cols + mi_col;
  int x; int y;
  for (y = 0; y < ymis; y++)
    for (x = 0; x < xmis; x++) {
      int map_offset = block_index + y * cm->mi_cols + x;
      if (mi->ref_frame[0] == LAST_FRAME && ((is_inter_block(mi)) != 0) &&
          mi->segment_id <= CR_SEGMENT_ID_BOOST2) {
        if (abs(mv.row) < 8 && abs(mv.col) < 8) {
          if (cpi->consec_zero_mv[map_offset] < 255)
            cpi->consec_zero_mv[map_offset]++;
        } else {
          cpi->consec_zero_mv[map_offset] = 0;
        }
      }
    }
}

    private static void encode_superblock(VP9_COMP* cpi, ThreadData* td, TOKENEXTRA** t, int output_enabled, int mi_row, int mi_col, BLOCK_SIZE bsize, PICK_MODE_CONTEXT* ctx)
    {
  VP9_COMMON* cm = &cpi->common;
  MACROBLOCK* x = &td->mb;
  MACROBLOCKD* xd = &x->e_mbd;
  MODE_INFO* mi = xd->mi[0];
  int seg_skip = segfeature_active(&cm->seg, mi->segment_id, SEG_LVL_SKIP);
  x->skip_recode = ((((x->select_tx_size) == 0) && mi->sb_type >= BLOCK_8X8 &&
                   cpi->oxcf.aq_mode != COMPLEXITY_AQ &&
                   cpi->oxcf.aq_mode != CYCLIC_REFRESH_AQ &&
                   ((cpi->sf.allow_skip_recode) != 0)) ? 1 : 0);

  if (((x->skip_recode) == 0) && ((cpi->sf.use_nonrd_pick_mode) == 0))
    memset(x->skip_txfm, 0, (12 * sizeof(uint8_t)));

  x->skip_optimize = ctx->is_coded;
  ctx->is_coded = 1;
  x->use_lp32x32fdct = cpi->sf.use_lp32x32fdct;
  x->skip_encode = (((output_enabled == 0) && ((cpi->sf.skip_encode_frame) != 0) &&
                    x->q_index < QIDX_SKIP_THRESH) ? 1 : 0);

  if ((x->skip_encode) != 0) return;

  if ((is_inter_block(mi)) == 0) {
    int plane;
    mi->skip = 1;
    for (plane = 0; plane < MAX_MB_PLANE; ++plane)
      vp9_encode_intra_block_plane(x, (byte)(VPXMAX(bsize, BLOCK_8X8)), plane, 1);
    if (output_enabled != 0) sum_intra_stats(td->counts, mi);
    vp9_tokenize_sb(cpi, td, t, ((output_enabled == 0) ? 1 : 0), seg_skip,
                    (byte)(VPXMAX(bsize, BLOCK_8X8)));
  } else {
    int @ref;
    int is_compound = has_second_ref(mi);
    set_ref_ptrs(cm, xd, mi->ref_frame[0], mi->ref_frame[1]);
    for (@ref = 0; @ref < 1 + is_compound; ++@ref) {
      YV12_BUFFER_CONFIG* cfg = get_ref_frame_buffer(cpi, mi->ref_frame[@ref]);
      Debug.Assert(cfg != null);
      vp9_setup_pre_planes(xd, @ref, cfg, mi_row, mi_col,
                           &xd->block_refs[@ref]->sf);
    }
    if (!(((cpi->sf.reuse_inter_pred_sby) != 0) && ((ctx->pred_pixel_ready) != 0)) || (seg_skip != 0))
      vp9_build_inter_predictors_sby(xd, mi_row, mi_col,
                                     (byte)(VPXMAX(bsize, BLOCK_8X8)));

    vp9_build_inter_predictors_sbuv(xd, mi_row, mi_col,
                                    (byte)(VPXMAX(bsize, BLOCK_8X8)));

    vp9_encode_sb(x, (byte)(VPXMAX(bsize, BLOCK_8X8)), mi_row, mi_col, output_enabled);
    vp9_tokenize_sb(cpi, td, t, ((output_enabled == 0) ? 1 : 0), seg_skip,
                    (byte)(VPXMAX(bsize, BLOCK_8X8)));
  }

  if (seg_skip != 0) {
    Debug.Assert((mi->skip) != 0);
  }

  if (output_enabled != 0) {
    if (cm->tx_mode == TX_MODE_SELECT && mi->sb_type >= BLOCK_8X8 &&
        !(((is_inter_block(mi)) != 0) && ((mi->skip) != 0))) {
      ++get_tx_counts(max_txsize_lookup[bsize], get_tx_size_context(xd),
                      &td->counts->tx)[mi->tx_size];
    } else {
      // The new intra coding scheme requires no change of transform size
      if ((is_inter_block(mi)) != 0) {
        mi->tx_size = (byte)(VPXMIN(tx_mode_to_biggest_tx_size[cm->tx_mode],
                             max_txsize_lookup[bsize]));
      } else {
        mi->tx_size = (byte)((bsize >= BLOCK_8X8) ? mi->tx_size : TX_4X4);
      }
    }

    ++td->counts->tx.tx_totals[mi->tx_size];
    ++td->counts->tx.tx_totals[get_uv_tx_size(mi, addr(ref xd->plane[1]))];
    if (((cm->seg.enabled) != 0) && cpi->oxcf.aq_mode == CYCLIC_REFRESH_AQ &&
        ((cpi->cyclic_refresh->content_mode) != 0))
      vp9_cyclic_refresh_update_sb_postencode(cpi, mi, mi_row, mi_col, bsize);
    if (cpi->oxcf.pass == 0 && cpi->svc.temporal_layer_id == 0 &&
        (((cpi->use_svc) == 0) ||
         (((cpi->use_svc) != 0) &&
          ((cpi->svc.layer_context[cpi->svc.temporal_layer_id].is_key_frame) == 0) &&
          cpi->svc.spatial_layer_id == cpi->svc.number_spatial_layers - 1)))
      update_zeromv_cnt(cpi, mi, mi_row, mi_col, bsize);
  }
}
}

internal unsafe struct Var
{
    public uint32_t sum_square_error;
    public int32_t sum_error;
    public int log2_count;
    public int variance;
}

internal unsafe struct partition_variance
{
    public Var none;
    public A2<Var> horz;
    public A2<Var> vert;
}

internal unsafe struct v4x4
{
    public partition_variance part_variances;
    public A4<Var> split;
}

internal unsafe struct v8x8
{
    public partition_variance part_variances;
    public A4<v4x4> split;
}

internal unsafe struct v16x16
{
    public partition_variance part_variances;
    public A4<v8x8> split;
}

internal unsafe struct v32x32
{
    public partition_variance part_variances;
    public A4<v16x16> split;
}

internal unsafe struct v64x64
{
    public partition_variance part_variances;
    public A4<v32x32> split;
}

internal unsafe struct variance_node
{
    public partition_variance* part_variances;
    public P4<Var> split;
}

internal struct coord_pair
{
    public int row;
    public int col;
}
