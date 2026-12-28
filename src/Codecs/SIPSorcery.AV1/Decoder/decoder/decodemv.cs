//-----------------------------------------------------------------------------
// Filename: decodemv.cs
//
// Description: Port of:
//  - av1/decoder/decodemv.h
//  - av1/decoder/decodemv.c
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

internal static unsafe partial class decodemv
{
    // ---- decodemv.h ----

    // ---- decodemv.c ----

    private const int DEC_MISMATCH_DEBUG = 0;

    private static PREDICTION_MODE read_intra_mode(aom_reader* r, aom_cdf_prob* cdf)
    {
  return (PREDICTION_MODE)aom_read_symbol_(r,  cdf,  INTRA_MODES );
}

    private static void read_cdef(AV1_COMMON* cm, aom_reader* r, MACROBLOCKD* xd)
    {
  int skip_txfm = xd->mi[0]->skip_txfm;
  if (cm->features.coded_lossless) return;
  if (cm->features.allow_intrabc) {
    Debug.Assert(cm->cdef_info.cdef_bits == 0);
    return;
  }

  // At the start of a superblock, mark that we haven't yet read CDEF strengths
  // for any of the CDEF units contained in this superblock.
  int sb_mask = (cm->seq_params->mib_size - 1);
  int mi_row_in_sb = (xd->mi_row & sb_mask);
  int mi_col_in_sb = (xd->mi_col & sb_mask);
  if (mi_row_in_sb == 0 && mi_col_in_sb == 0) {
    xd->cdef_transmitted[0] = xd->cdef_transmitted[1] =
        xd->cdef_transmitted[2] = xd->cdef_transmitted[3] = false;
  }

  // CDEF unit size is 64x64 irrespective of the superblock size.
  int cdef_size = 1 << (6 - MI_SIZE_LOG2);

  // Find index of this CDEF unit in this superblock.
  int index_mask = cdef_size;
  int cdef_unit_row_in_sb = (((xd->mi_row & index_mask) != 0) ? 1 : 0);
  int cdef_unit_col_in_sb = (((xd->mi_col & index_mask) != 0) ? 1 : 0);
  int index = (cm->seq_params->sb_size == BLOCK_128X128)
                        ? cdef_unit_col_in_sb + 2 * cdef_unit_row_in_sb
                        : 0;

  // Read CDEF strength from the first non-skip coding block in this CDEF unit.
  if (!xd->cdef_transmitted[index] && (skip_txfm == 0)) {
    // CDEF strength for this CDEF unit needs to be read into the MB_MODE_INFO
    // of the 1st block in this CDEF unit.
    int first_block_mask = ~(cdef_size - 1);
    CommonModeInfoParams* mi_params = &cm->mi_params;
    int grid_idx = get_mi_grid_idx(mi_params, xd->mi_row & first_block_mask,
                        xd->mi_col & first_block_mask);
    MB_MODE_INFO* mbmi = mi_params->mi_grid_base[grid_idx];
    mbmi->cdef_strength =
        (sbyte)(aom_read_literal_(r,  cm->cdef_info.cdef_bits ));
    xd->cdef_transmitted[index] = true;
  }
}

    private static int read_delta_qindex(AV1_COMMON* cm, MACROBLOCKD* xd, aom_reader* r, MB_MODE_INFO* mbmi)
    {
  int sign; int abs; int reduced_delta_qindex = 0;
  BLOCK_SIZE bsize = mbmi->bsize;
  int b_col = xd->mi_col & (cm->seq_params->mib_size - 1);
  int b_row = xd->mi_row & (cm->seq_params->mib_size - 1);
  int read_delta_q_flag = ((b_col == 0 && b_row == 0) ? 1 : 0);
  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;

  if ((bsize != cm->seq_params->sb_size || mbmi->skip_txfm == 0) &&
      (read_delta_q_flag != 0)) {
    abs = aom_read_symbol_(r,  ec_ctx->delta_q_cdf,  DELTA_Q_PROBS + 1 );
    int smallval = ((abs < DELTA_Q_SMALL) ? 1 : 0);

    if (smallval == 0) {
      int rem_bits = aom_read_literal_(r,  3 ) + 1;
      int thr = (1 << rem_bits) + 1;
      abs = aom_read_literal_(r,  rem_bits ) + thr;
    }

    if (abs != 0) {
      sign = aom_read_bit_(r );
    } else {
      sign = 1;
    }

    reduced_delta_qindex = (sign != 0) ? -abs : abs;
  }
  return reduced_delta_qindex;
}
    private static int read_delta_lflevel(AV1_COMMON* cm, aom_reader* r, aom_cdf_prob* cdf, MB_MODE_INFO* mbmi, int mi_col, int mi_row)
    {
  int reduced_delta_lflevel = 0;
  BLOCK_SIZE bsize = mbmi->bsize;
  int b_col = mi_col & (cm->seq_params->mib_size - 1);
  int b_row = mi_row & (cm->seq_params->mib_size - 1);
  int read_delta_lf_flag = ((b_col == 0 && b_row == 0) ? 1 : 0);

  if ((bsize != cm->seq_params->sb_size || mbmi->skip_txfm == 0) &&
      (read_delta_lf_flag != 0)) {
    int abs = aom_read_symbol_(r,  cdf,  DELTA_LF_PROBS + 1 );
    int smallval = ((abs < DELTA_LF_SMALL) ? 1 : 0);
    if (smallval == 0) {
      int rem_bits = aom_read_literal_(r,  3 ) + 1;
      int thr = (1 << rem_bits) + 1;
      abs = aom_read_literal_(r,  rem_bits ) + thr;
    }
    int sign = (abs != 0) ? aom_read_bit_(r ) : 1;
    reduced_delta_lflevel = (sign != 0) ? -abs : abs;
  }
  return reduced_delta_lflevel;
}

    private static UV_PREDICTION_MODE read_intra_mode_uv(FRAME_CONTEXT* ec_ctx, aom_reader* r, CFL_ALLOWED_TYPE cfl_allowed, PREDICTION_MODE y_mode)
    {
  UV_PREDICTION_MODE uv_mode = (byte)(aom_read_symbol_(r,  (ushort*)&(ec_ctx->uv_mode_cdf[cfl_allowed][y_mode]), 
                      UV_INTRA_MODES - ((cfl_allowed == 0) ? 1 : 0) ));
  return uv_mode;
}

    private static uint8_t read_cfl_alphas(FRAME_CONTEXT* ec_ctx, aom_reader* r, int8_t* signs_out)
    {
  int8_t joint_sign = (sbyte)(aom_read_symbol_(r,  ec_ctx->cfl_sign_cdf,  CFL_JOINT_SIGNS ));
  uint8_t idx = 0;
  // Magnitudes are only coded for nonzero values
  if ((((joint_sign + 1) * 11) >> 5) != CFL_SIGN_ZERO) {
    aom_cdf_prob* cdf_u = (ushort*)&(ec_ctx->cfl_alpha_cdf[(joint_sign + 1 - CFL_SIGNS)]);
    idx = (byte)((uint8_t)aom_read_symbol_(r,  cdf_u,  CFL_ALPHABET_SIZE )
          << CFL_ALPHABET_SIZE_LOG2);
  }
  if (((joint_sign + 1) - CFL_SIGNS * (((joint_sign + 1) * 11) >> 5)) != CFL_SIGN_ZERO) {
    aom_cdf_prob* cdf_v = (ushort*)&(ec_ctx->cfl_alpha_cdf[(((joint_sign + 1) - CFL_SIGNS * (((joint_sign + 1) * 11) >> 5)) * CFL_SIGNS + (((joint_sign + 1) * 11) >> 5) - CFL_SIGNS)]);
    idx += (uint8_t)aom_read_symbol_(r,  cdf_v,  CFL_ALPHABET_SIZE );
  }
  *signs_out = joint_sign;
  return idx;
}

    private static INTERINTRA_MODE read_interintra_mode(MACROBLOCKD* xd, aom_reader* r, int size_group)
    {
  INTERINTRA_MODE ii_mode = (INTERINTRA_MODE)aom_read_symbol_(
      r,  (ushort*)&(xd->tile_ctx->interintra_mode_cdf[size_group]),  INTERINTRA_MODES );
  return ii_mode;
}

    private static PREDICTION_MODE read_inter_mode(FRAME_CONTEXT* ec_ctx, aom_reader* r, int16_t ctx)
    {
  int16_t mode_ctx = (short)(ctx & NEWMV_CTX_MASK);
  int is_newmv; int is_zeromv; int is_refmv;
  is_newmv = ((aom_read_symbol_(r,  (ushort*)&(ec_ctx->newmv_cdf[mode_ctx]),  2 ) == 0) ? 1 : 0);
  if (is_newmv != 0) return NEWMV;

  mode_ctx = (short)((ctx >> GLOBALMV_OFFSET) & GLOBALMV_CTX_MASK);
  is_zeromv =
      ((aom_read_symbol_(r,  (ushort*)&(ec_ctx->zeromv_cdf[mode_ctx]),  2 ) == 0) ? 1 : 0);
  if (is_zeromv != 0) return GLOBALMV;

  mode_ctx = (short)((ctx >> REFMV_OFFSET) & REFMV_CTX_MASK);
  is_refmv = ((aom_read_symbol_(r,  (ushort*)&(ec_ctx->refmv_cdf[mode_ctx]),  2 ) == 0) ? 1 : 0);
  if (is_refmv != 0)
    return NEARESTMV;
  else
    return NEARMV;
}

    private static void read_drl_idx(FRAME_CONTEXT* ec_ctx, DecoderCodingBlock* dcb, MB_MODE_INFO* mbmi, aom_reader* r)
    {
  MACROBLOCKD* xd = &dcb->xd;
  uint8_t ref_frame_type = (byte)(av1_ref_frame_type(mbmi->ref_frame));
  mbmi->ref_mv_idx = 0;
  if (mbmi->mode == NEWMV || mbmi->mode == NEW_NEWMV) {
    for (int idx = 0; idx < 2; ++idx) {
      if (dcb->ref_mv_count[ref_frame_type] > idx + 1) {
        uint8_t drl_ctx = av1_drl_ctx((ushort*)&(xd->weight[ref_frame_type]), idx);
        int drl_idx = aom_read_symbol_(r,  (ushort*)&(ec_ctx->drl_cdf[drl_ctx]),  2 );
        mbmi->ref_mv_idx = (byte)(idx + drl_idx);
        if (drl_idx == 0) return;
      }
    }
  }
  if ((have_nearmv_in_inter_mode(mbmi->mode)) != 0) {
    // Offset the NEARESTMV mode.
    // TODO(jingning): Unify the two syntax decoding loops after the NEARESTMV
    // mode is factored in.
    for (int idx = 1; idx < 3; ++idx) {
      if (dcb->ref_mv_count[ref_frame_type] > idx + 1) {
        uint8_t drl_ctx = av1_drl_ctx((ushort*)&(xd->weight[ref_frame_type]), idx);
        int drl_idx = aom_read_symbol_(r,  (ushort*)&(ec_ctx->drl_cdf[drl_ctx]),  2 );
        mbmi->ref_mv_idx = (byte)(idx + drl_idx - 1);
        if (drl_idx == 0) return;
      }
    }
  }
}

    private static MOTION_MODE read_motion_mode(AV1_COMMON* cm, MACROBLOCKD* xd, MB_MODE_INFO* mbmi, aom_reader* r)
    {
  if (((cm->features.switchable_motion_mode) ? 1 : 0) == 0) return SIMPLE_TRANSLATION;
  if ((mbmi->skip_mode) != 0) return SIMPLE_TRANSLATION;

  MOTION_MODE last_motion_mode_allowed = motion_mode_allowed(
      xd->global_motion, xd, mbmi, ((cm->features.allow_warped_motion) ? 1 : 0));
  int motion_mode;

  if (last_motion_mode_allowed == SIMPLE_TRANSLATION) return SIMPLE_TRANSLATION;

  if (last_motion_mode_allowed == OBMC_CAUSAL) {
    motion_mode =
        aom_read_symbol_(r,  (ushort*)&(xd->tile_ctx->obmc_cdf[mbmi->bsize]),  2 );
    return (MOTION_MODE)(SIMPLE_TRANSLATION + motion_mode);
  } else {
    motion_mode = aom_read_symbol_(r,  (ushort*)&(xd->tile_ctx->motion_mode_cdf[mbmi->bsize]), 
                                  MOTION_MODES );
    return (MOTION_MODE)(SIMPLE_TRANSLATION + motion_mode);
  }
}

    private static PREDICTION_MODE read_inter_compound_mode(MACROBLOCKD* xd, aom_reader* r, int16_t ctx)
    {
  int mode = aom_read_symbol_(r,  (ushort*)&(xd->tile_ctx->inter_compound_mode_cdf[ctx]), 
                      INTER_COMPOUND_MODES );
  Debug.Assert((is_inter_compound_mode((byte)(NEAREST_NEARESTMV + mode))) != 0);
  return (byte)(NEAREST_NEARESTMV + mode);
}

    internal static int av1_neg_deinterleave(int diff, int @ref, int max)
    {
  if ((@ref) == 0) return diff;
  if (@ref >= (max - 1)) return max - diff - 1;
  if (2 * @ref < max) {
    if (diff <= 2 * @ref) {
      if ((diff & 1) != 0)
        return @ref + ((diff + 1) >> 1);
      else
        return @ref - (diff >> 1);
    }
    return diff;
  } else {
    if (diff <= 2 * (max - @ref - 1)) {
      if ((diff & 1) != 0)
        return @ref + ((diff + 1) >> 1);
      else
        return @ref - (diff >> 1);
    }
    return max - (diff + 1);
  }
}

    private static int read_segment_id(AV1_COMMON* cm, MACROBLOCKD* xd, aom_reader* r, int skip)
    {
  int cdf_num;
  uint8_t pred = av1_get_spatial_seg_pred(cm, xd, &cdf_num, 0);
  if (skip != 0) return pred;

  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
  segmentation* seg = &cm->seg;
  segmentation_probs* segp = &ec_ctx->seg;
  aom_cdf_prob* pred_cdf = (ushort*)&(segp->spatial_pred_seg_cdf[cdf_num]);
  int coded_id = aom_read_symbol_(r,  pred_cdf,  MAX_SEGMENTS );
  int segment_id = av1_neg_deinterleave(coded_id, pred, seg->last_active_segid + 1);

  if (segment_id < 0 || segment_id > seg->last_active_segid) {
    aom_internal_error(xd->error_info, AOM_CODEC_CORRUPT_FRAME,
                       "Corrupted segment_ids");
  }
  return segment_id;
}

    private static int dec_get_segment_id(AV1_COMMON* cm, uint8_t* segment_ids, int mi_offset, int x_mis, int y_mis)
    {
  int segment_id = INT_MAX;

  for (int y = 0; y < y_mis; y++)
    for (int x = 0; x < x_mis; x++)
      segment_id = AOMMIN(
          segment_id, segment_ids[mi_offset + y * cm->mi_params.mi_cols + x]);

  Debug.Assert(segment_id >= 0 && segment_id < MAX_SEGMENTS);
  return segment_id;
}

    private static int read_intra_segment_id(AV1_COMMON* cm, MACROBLOCKD* xd, BLOCK_SIZE bsize, aom_reader* r, int skip)
    {
  segmentation* seg = &cm->seg;
  if ((seg->enabled) == 0) return 0;  // Default for disabled segmentation
  Debug.Assert(((seg->update_map) != 0) && ((seg->temporal_update) == 0));

  CommonModeInfoParams* mi_params = &cm->mi_params;
  int mi_row = xd->mi_row;
  int mi_col = xd->mi_col;
  int mi_stride = cm->mi_params.mi_cols;
  int mi_offset = mi_row * mi_stride + mi_col;
  int bw = mi_size_wide[bsize];
  int bh = mi_size_high[bsize];
  int x_mis = AOMMIN(mi_params->mi_cols - mi_col, bw);
  int y_mis = AOMMIN(mi_params->mi_rows - mi_row, bh);
  int segment_id = read_segment_id(cm, xd, r, skip);
  set_segment_id(cm->cur_frame->seg_map, mi_offset, x_mis, y_mis, mi_stride,
                 (byte)segment_id);
  return segment_id;
}

    private static void copy_segment_id(CommonModeInfoParams* mi_params, uint8_t* last_segment_ids, uint8_t* current_segment_ids, int mi_offset, int x_mis, int y_mis)
    {
  int stride = mi_params->mi_cols;
  if (last_segment_ids != null) {
    Debug.Assert(last_segment_ids != current_segment_ids);
    for (int y = 0; y < y_mis; y++) {
      memcpy(&current_segment_ids[mi_offset + y * stride],
             &last_segment_ids[mi_offset + y * stride],
             sizeof(uint8_t) * x_mis);
    }
  } else {
    for (int y = 0; y < y_mis; y++) {
      memset(&current_segment_ids[mi_offset + y * stride], 0,
             sizeof(uint8_t) * x_mis);
    }
  }
}

    private static int get_predicted_segment_id(AV1_COMMON* cm, int mi_offset, int x_mis, int y_mis)
    {
  return ((cm->last_frame_seg_map) != null) ? dec_get_segment_id(cm, cm->last_frame_seg_map,
                                                     mi_offset, x_mis, y_mis)
                                : 0;
}

    private static int read_inter_segment_id(AV1_COMMON* cm, MACROBLOCKD* xd, int preskip, aom_reader* r)
    {
  segmentation* seg = &cm->seg;
  CommonModeInfoParams* mi_params = &cm->mi_params;
  MB_MODE_INFO* mbmi = xd->mi[0];
  int mi_row = xd->mi_row;
  int mi_col = xd->mi_col;
  int mi_offset = mi_row * mi_params->mi_cols + mi_col;
  int bw = mi_size_wide[mbmi->bsize];
  int bh = mi_size_high[mbmi->bsize];

  // TODO(slavarnway): move x_mis, y_mis into xd ?????
  int x_mis = AOMMIN(mi_params->mi_cols - mi_col, bw);
  int y_mis = AOMMIN(mi_params->mi_rows - mi_row, bh);

  if ((seg->enabled) == 0) return 0;  // Default for disabled segmentation

  if ((seg->update_map) == 0) {
    copy_segment_id(mi_params, cm->last_frame_seg_map, cm->cur_frame->seg_map,
                    mi_offset, x_mis, y_mis);
    return get_predicted_segment_id(cm, mi_offset, x_mis, y_mis);
  }

  uint8_t segment_id;
  int mi_stride = cm->mi_params.mi_cols;
  if (preskip != 0) {
    if ((seg->segid_preskip) == 0) return 0;
  } else {
    if ((mbmi->skip_txfm) != 0) {
      if ((seg->temporal_update) != 0) {
        mbmi->seg_id_predicted = 0;
      }
      segment_id = (byte)(read_segment_id(cm, xd, r, 1));
      set_segment_id(cm->cur_frame->seg_map, mi_offset, x_mis, y_mis, mi_stride,
                     segment_id);
      return segment_id;
    }
  }

  if ((seg->temporal_update) != 0) {
    uint8_t ctx = av1_get_pred_context_seg_id(xd);
    FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
    segmentation_probs* segp = &ec_ctx->seg;
    aom_cdf_prob* pred_cdf = (ushort*)&(segp->pred_cdf[ctx]);
    mbmi->seg_id_predicted = (byte)(aom_read_symbol_(r,  pred_cdf,  2 ));
    if ((mbmi->seg_id_predicted) != 0) {
      segment_id = (byte)(get_predicted_segment_id(cm, mi_offset, x_mis, y_mis));
    } else {
      segment_id = (byte)(read_segment_id(cm, xd, r, 0));
    }
  } else {
    segment_id = (byte)(read_segment_id(cm, xd, r, 0));
  }
  set_segment_id(cm->cur_frame->seg_map, mi_offset, x_mis, y_mis, mi_stride,
                 segment_id);
  return segment_id;
}

    private static int read_skip_mode(AV1_COMMON* cm, MACROBLOCKD* xd, int segment_id, aom_reader* r)
    {
  if ((cm->current_frame.skip_mode_info.skip_mode_flag) == 0) return 0;

  if ((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_SKIP)) != 0) {
    return 0;
  }

  if ((is_comp_ref_allowed(xd->mi[0]->bsize)) == 0) return 0;

  if (((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_REF_FRAME)) != 0) ||
      ((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_GLOBALMV)) != 0)) {
    // These features imply single-reference mode, while skip mode implies
    // compound reference. Hence, the two are mutually exclusive.
    // In other words, skip_mode is implicitly 0 here.
    return 0;
  }

  int ctx = av1_get_skip_mode_context(xd);
  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
  int skip_mode = aom_read_symbol_(r,  (ushort*)&(ec_ctx->skip_mode_cdfs[ctx]),  2 );
  return skip_mode;
}

    private static int read_skip_txfm(AV1_COMMON* cm, MACROBLOCKD* xd, int segment_id, aom_reader* r)
    {
  if ((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_SKIP)) != 0) {
    return 1;
  } else {
    int ctx = av1_get_skip_txfm_context(xd);
    FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
    int skip_txfm = aom_read_symbol_(r,  (ushort*)&(ec_ctx->skip_txfm_cdfs[ctx]),  2 );
    return skip_txfm;
  }
}

    // Merge the sorted list of cached colors(cached_colors[0...n_cached_colors-1])
    // and the sorted list of transmitted colors(colors[n_cached_colors...n-1]) into
    // one single sorted list(colors[...]).
    private static void merge_colors(uint16_t* colors, uint16_t* cached_colors, int n_colors, int n_cached_colors)
    {
  if (n_cached_colors == 0) return;
  int cache_idx = 0; int trans_idx = n_cached_colors;
  for (int i = 0; i < n_colors; ++i) {
    if (cache_idx < n_cached_colors &&
        (trans_idx >= n_colors ||
         cached_colors[cache_idx] <= colors[trans_idx])) {
      colors[i] = cached_colors[cache_idx++];
    } else {
      Debug.Assert(trans_idx < n_colors);
      colors[i] = colors[trans_idx++];
    }
  }
}

    private static void read_palette_colors_y(MACROBLOCKD* xd, int bit_depth, PALETTE_MODE_INFO* pmi, aom_reader* r)
    {
  uint16_t* color_cache = stackalloc uint16_t[2*PALETTE_MAX_SIZE];
  uint16_t* cached_colors = stackalloc uint16_t[PALETTE_MAX_SIZE];
  int n_cache = av1_get_palette_cache(xd, 0, color_cache);
  int n = pmi->palette_size[0];
  int idx = 0;
  for (int i = 0; i < n_cache && idx < n; ++i)
    if ((aom_read_bit_(r )) != 0) cached_colors[idx++] = color_cache[i];
  if (idx < n) {
    int n_cached_colors = idx;
    pmi->palette_colors[idx++] = (ushort)(aom_read_literal_(r,  bit_depth ));
    if (idx < n) {
      int min_bits = bit_depth - 3;
      int bits = min_bits + aom_read_literal_(r,  2 );
      int range = (1 << bit_depth) - pmi->palette_colors[idx - 1] - 1;
      for (; idx < n; ++idx) {
        Debug.Assert(range >= 0);
        int delta = aom_read_literal_(r,  bits ) + 1;
        pmi->palette_colors[idx] = (ushort)(clamp(pmi->palette_colors[idx - 1] + delta,
                                         0, (1 << bit_depth) - 1));
        range -= (pmi->palette_colors[idx] - pmi->palette_colors[idx - 1]);
        bits = AOMMIN(bits, aom_ceil_log2(range));
      }
    }
    merge_colors(pmi->palette_colors, cached_colors, n, n_cached_colors);
  } else {
    memcpy(pmi->palette_colors, cached_colors, n * sizeof(uint16_t));
  }
}

    private static void read_palette_colors_uv(MACROBLOCKD* xd, int bit_depth, PALETTE_MODE_INFO* pmi, aom_reader* r)
    {
  int n = pmi->palette_size[1];
  // U channel colors.
  uint16_t* color_cache = stackalloc uint16_t[2*PALETTE_MAX_SIZE];
  uint16_t* cached_colors = stackalloc uint16_t[PALETTE_MAX_SIZE];
  int n_cache = av1_get_palette_cache(xd, 1, color_cache);
  int idx = 0;
  for (int i = 0; i < n_cache && idx < n; ++i)
    if ((aom_read_bit_(r )) != 0) cached_colors[idx++] = color_cache[i];
  if (idx < n) {
    int n_cached_colors = idx;
    idx += PALETTE_MAX_SIZE;
    pmi->palette_colors[idx++] = (ushort)(aom_read_literal_(r,  bit_depth ));
    if (idx < PALETTE_MAX_SIZE + n) {
      int min_bits = bit_depth - 3;
      int bits = min_bits + aom_read_literal_(r,  2 );
      int range = (1 << bit_depth) - pmi->palette_colors[idx - 1];
      for (; idx < PALETTE_MAX_SIZE + n; ++idx) {
        Debug.Assert(range >= 0);
        int delta = aom_read_literal_(r,  bits );
        pmi->palette_colors[idx] = (ushort)(clamp(pmi->palette_colors[idx - 1] + delta,
                                         0, (1 << bit_depth) - 1));
        range -= (pmi->palette_colors[idx] - pmi->palette_colors[idx - 1]);
        bits = AOMMIN(bits, aom_ceil_log2(range));
      }
    }
    merge_colors(pmi->palette_colors + PALETTE_MAX_SIZE, cached_colors, n,
                 n_cached_colors);
  } else {
    memcpy(pmi->palette_colors + PALETTE_MAX_SIZE, cached_colors,
           n * sizeof(uint16_t));
  }

  // V channel colors.
  if ((aom_read_bit_(r )) != 0) {  // Delta encoding.
    int min_bits_v = bit_depth - 4;
    int max_val = 1 << bit_depth;
    int bits = min_bits_v + aom_read_literal_(r,  2 );
    pmi->palette_colors[2 * PALETTE_MAX_SIZE] =
        (ushort)(aom_read_literal_(r,  bit_depth ));
    for (int i = 1; i < n; ++i) {
      int delta = aom_read_literal_(r,  bits );
      if ((delta != 0) && ((aom_read_bit_(r )) != 0)) delta = -delta;
      int val = (int)pmi->palette_colors[2 * PALETTE_MAX_SIZE + i - 1] + delta;
      if (val < 0) val += max_val;
      if (val >= max_val) val -= max_val;
      pmi->palette_colors[2 * PALETTE_MAX_SIZE + i] = (ushort)val;
    }
  } else {
    for (int i = 0; i < n; ++i) {
      pmi->palette_colors[2 * PALETTE_MAX_SIZE + i] =
          (ushort)(aom_read_literal_(r,  bit_depth ));
    }
  }
}

    private static void read_palette_mode_info(AV1_COMMON* cm, MACROBLOCKD* xd, aom_reader* r)
    {
  int num_planes = av1_num_planes(cm);
  MB_MODE_INFO* mbmi = xd->mi[0];
  BLOCK_SIZE bsize = mbmi->bsize;
  Debug.Assert((av1_allow_palette(((cm->features.allow_screen_content_tools) ? 1 : 0), bsize)) != 0);
  PALETTE_MODE_INFO* pmi = &mbmi->palette_mode_info;
  int bsize_ctx = av1_get_palette_bsize_ctx(bsize);

  if (mbmi->mode == DC_PRED) {
    int palette_mode_ctx = av1_get_palette_mode_ctx(xd);
    int modev = aom_read_symbol_(
        r,  (ushort*)&(xd->tile_ctx->palette_y_mode_cdf[bsize_ctx][palette_mode_ctx]),  2 );
    if (modev != 0) {
      pmi->palette_size[0] =
          (byte)(aom_read_symbol_(r,  (ushort*)&(xd->tile_ctx->palette_y_size_cdf[bsize_ctx]), 
                          PALETTE_SIZES ) +
          2);
      read_palette_colors_y(xd, cm->seq_params->bit_depth, pmi, r);
    }
  }
  if (num_planes > 1 && mbmi->uv_mode == UV_DC_PRED && xd->is_chroma_ref) {
    int palette_uv_mode_ctx = ((pmi->palette_size[0] > 0) ? 1 : 0);
    int modev = aom_read_symbol_(
        r,  (ushort*)&(xd->tile_ctx->palette_uv_mode_cdf[palette_uv_mode_ctx]),  2 );
    if (modev != 0) {
      pmi->palette_size[1] =
          (byte)(aom_read_symbol_(r,  (ushort*)&(xd->tile_ctx->palette_uv_size_cdf[bsize_ctx]), 
                          PALETTE_SIZES ) +
          2);
      read_palette_colors_uv(xd, cm->seq_params->bit_depth, pmi, r);
    }
  }
}

    private static int read_angle_delta(aom_reader* r, aom_cdf_prob* cdf)
    {
  int sym = aom_read_symbol_(r,  cdf,  2 * MAX_ANGLE_DELTA + 1 );
  return sym - MAX_ANGLE_DELTA;
}

    private static void read_filter_intra_mode_info(AV1_COMMON* cm, MACROBLOCKD* xd, aom_reader* r)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  FILTER_INTRA_MODE_INFO* filter_intra_mode_info = &mbmi->filter_intra_mode_info;

  if ((av1_filter_intra_allowed(cm, mbmi)) != 0) {
    filter_intra_mode_info->use_filter_intra = (byte)(aom_read_symbol_(
        r,  (ushort*)&(xd->tile_ctx->filter_intra_cdfs[mbmi->bsize]),  2 ));
    if ((filter_intra_mode_info->use_filter_intra) != 0) {
      filter_intra_mode_info->filter_intra_mode = (byte)(aom_read_symbol_(
          r,  xd->tile_ctx->filter_intra_mode_cdf,  FILTER_INTRA_MODES ));
    }
  } else {
    filter_intra_mode_info->use_filter_intra = 0;
  }
}

    internal static void av1_read_tx_type(AV1_COMMON* cm, MACROBLOCKD* xd, int blk_row, int blk_col, TX_SIZE tx_size, aom_reader* r)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  uint8_t* tx_type = &xd->tx_type_map[blk_row * xd->tx_type_map_stride + blk_col];
  *tx_type = DCT_DCT;

  // No need to read transform type if block is skipped.
  if (((mbmi->skip_txfm) != 0) ||
      ((segfeature_active(&cm->seg, mbmi->segment_id, SEG_LVL_SKIP)) != 0))
    return;

  // No need to read transform type for lossless mode(qindex==0).
  int qindex = xd->qindex[mbmi->segment_id];
  if (qindex == 0) return;

  int inter_block = is_inter_block(mbmi);
  if (get_ext_tx_types(tx_size, inter_block, ((cm->features.reduced_tx_set_used) ? 1 : 0)) >
      1) {
    TxSetType tx_set_type = av1_get_ext_tx_set_type(
        tx_size, inter_block, ((cm->features.reduced_tx_set_used) ? 1 : 0));
    int eset = get_ext_tx_set(tx_size, inter_block, ((cm->features.reduced_tx_set_used) ? 1 : 0));
    // eset == 0 should correspond to a set with only DCT_DCT and
    // there is no need to read the tx_type
    Debug.Assert(eset != 0);

    TX_SIZE square_tx_size = txsize_sqr_map[tx_size];
    FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
    if (inter_block != 0) {
      *tx_type = (byte)(av1_ext_tx_inv[tx_set_type][aom_read_symbol_(
          r,  (ushort*)&(ec_ctx->inter_ext_tx_cdf[eset][square_tx_size]), 
          av1_num_ext_tx_set[tx_set_type] )]);
    } else {
      PREDICTION_MODE intra_mode = ((mbmi->filter_intra_mode_info.use_filter_intra) != 0)
              ? fimode_to_intradir[mbmi->filter_intra_mode_info
                                       .filter_intra_mode]
              : mbmi->mode;
      *tx_type = (byte)(av1_ext_tx_inv[tx_set_type][aom_read_symbol_(
          r,  (ushort*)&(ec_ctx->intra_ext_tx_cdf[eset][square_tx_size][intra_mode]), 
          av1_num_ext_tx_set[tx_set_type] )]);
    }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int assign_dv(AV1_COMMON* cm, MACROBLOCKD* xd, int_mv* mv, int_mv* ref_mv, int mi_row, int mi_col, BLOCK_SIZE bsize, aom_reader* r)
    {
  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
  read_mv(r, &mv->as_mv, &ref_mv->as_mv, &ec_ctx->ndvc, MV_SUBPEL_NONE);
  // DV should not have sub-pel.
  Debug.Assert((mv->as_mv.col & 7) == 0);
  Debug.Assert((mv->as_mv.row & 7) == 0);
  mv->as_mv.col = (short)((mv->as_mv.col >> 3) * 8);
  mv->as_mv.row = (short)((mv->as_mv.row >> 3) * 8);
  int valid = ((((is_mv_valid(&mv->as_mv)) != 0) &&
              ((av1_is_dv_valid(mv->as_mv, cm, xd, mi_row, mi_col, bsize,
                              cm->seq_params->mib_size_log2)) != 0)) ? 1 : 0);
  return valid;
}

    private static void read_intrabc_info(AV1_COMMON* cm, DecoderCodingBlock* dcb, aom_reader* r)
    {
  MACROBLOCKD* xd = &dcb->xd;
  MB_MODE_INFO* mbmi = xd->mi[0];
  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
  mbmi->use_intrabc = (byte)(aom_read_symbol_(r,  ec_ctx->intrabc_cdf,  2 ));
  if ((mbmi->use_intrabc) != 0) {
    BLOCK_SIZE bsize = mbmi->bsize;
    mbmi->mode = DC_PRED;
    mbmi->uv_mode = UV_DC_PRED;
    mbmi->interp_filters = av1_broadcast_interp_filter(BILINEAR);
    mbmi->motion_mode = SIMPLE_TRANSLATION;

    int16_t* inter_mode_ctx = stackalloc int16_t[MODE_CTX_REF_FRAMES];
    A2<int_mv>* ref_mvs = stackalloc A2<int_mv>[INTRA_FRAME+1];

    av1_find_mv_refs(cm, xd, mbmi, INTRA_FRAME, dcb->ref_mv_count,
                     (A8<CANDIDATE_MV>*)&(xd->ref_mv_stack), (A8<ushort>*)&(xd->weight), ref_mvs, /*global_mvs=*/null,
                     inter_mode_ctx);

    int_mv nearestmv; int_mv nearmv;

    av1_find_best_ref_mvs(0, (int_mv*)&ref_mvs[INTRA_FRAME], &nearestmv, &nearmv, 0);
    int_mv dv_ref = nearestmv.as_int == 0 ? nearmv : nearestmv;
    if (dv_ref.as_int == 0)
      av1_find_ref_dv(&dv_ref, &xd->tile, cm->seq_params->mib_size, xd->mi_row);
    // Ref DV should not have sub-pel.
    int valid_dv = (((dv_ref.as_mv.col & 7) == 0 && (dv_ref.as_mv.row & 7) == 0) ? 1 : 0);
    dv_ref.as_mv.col = (short)((dv_ref.as_mv.col >> 3) * 8);
    dv_ref.as_mv.row = (short)((dv_ref.as_mv.row >> 3) * 8);
    valid_dv = (((valid_dv != 0) && ((assign_dv(cm, xd, &mbmi->mv[0], &dv_ref, xd->mi_row,
                                     xd->mi_col, bsize, r)) != 0)) ? 1 : 0);
    if (valid_dv == 0) {
      // Intra bc motion vectors are not valid - signal corrupt frame
      aom_internal_error(xd->error_info, AOM_CODEC_CORRUPT_FRAME,
                         "Invalid intrabc dv");
    }
  }
}

    // If delta q is present, reads delta_q index.
    // Also reads delta_q loop filter levels, if present.
    private static void read_delta_q_params(AV1_COMMON* cm, MACROBLOCKD* xd, aom_reader* r)
    {
  DeltaQInfo* delta_q_info = &cm->delta_q_info;

  if ((delta_q_info->delta_q_present_flag) != 0) {
    MB_MODE_INFO* mbmi = xd->mi[0];
    xd->current_base_qindex +=
        read_delta_qindex(cm, xd, r, mbmi) * delta_q_info->delta_q_res;
    /* Normative: Clamp to [1,MAXQ] to not interfere with lossless mode */
    xd->current_base_qindex = clamp(xd->current_base_qindex, 1, MAXQ);
    FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
    if ((delta_q_info->delta_lf_present_flag) != 0) {
      int mi_row = xd->mi_row;
      int mi_col = xd->mi_col;
      if ((delta_q_info->delta_lf_multi) != 0) {
        int frame_lf_count = av1_num_planes(cm) > 1 ? FRAME_LF_COUNT : FRAME_LF_COUNT - 2;
        for (int lf_id = 0; lf_id < frame_lf_count; ++lf_id) {
          int tmp_lvl = xd->delta_lf[lf_id] +
              read_delta_lflevel(cm, r, (ushort*)&(ec_ctx->delta_lf_multi_cdf[lf_id]), mbmi,
                                 mi_col, mi_row) *
                  delta_q_info->delta_lf_res;
          mbmi->delta_lf[lf_id] = xd->delta_lf[lf_id] =
              (sbyte)(clamp(tmp_lvl, -MAX_LOOP_FILTER, MAX_LOOP_FILTER));
        }
      } else {
        int tmp_lvl = xd->delta_lf_from_base +
                            read_delta_lflevel(cm, r, ec_ctx->delta_lf_cdf,
                                               mbmi, mi_col, mi_row) *
                                delta_q_info->delta_lf_res;
        mbmi->delta_lf_from_base = xd->delta_lf_from_base =
            (sbyte)(clamp(tmp_lvl, -MAX_LOOP_FILTER, MAX_LOOP_FILTER));
      }
    }
  }
}

    private static void read_intra_frame_mode_info(AV1_COMMON* cm, DecoderCodingBlock* dcb, aom_reader* r)
    {
  MACROBLOCKD* xd = &dcb->xd;
  MB_MODE_INFO* mbmi = xd->mi[0];
  MB_MODE_INFO* above_mi = xd->above_mbmi;
  MB_MODE_INFO* left_mi = xd->left_mbmi;
  BLOCK_SIZE bsize = mbmi->bsize;
  segmentation* seg = &cm->seg;

  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;

  if ((seg->segid_preskip) != 0)
    mbmi->segment_id = (byte)(read_intra_segment_id(cm, xd, bsize, r, 0));

  mbmi->skip_txfm = (byte)(read_skip_txfm(cm, xd, mbmi->segment_id, r));

  if ((seg->segid_preskip) == 0)
    mbmi->segment_id = (byte)(read_intra_segment_id(cm, xd, bsize, r, mbmi->skip_txfm));

  read_cdef(cm, r, xd);

  read_delta_q_params(cm, xd, r);

  mbmi->current_qindex = xd->current_base_qindex;

  mbmi->ref_frame[0] = INTRA_FRAME;
  mbmi->ref_frame[1] = NONE_FRAME;
  mbmi->palette_mode_info.palette_size[0] = 0;
  mbmi->palette_mode_info.palette_size[1] = 0;
  mbmi->filter_intra_mode_info.use_filter_intra = 0;

  int mi_row = xd->mi_row;
  int mi_col = xd->mi_col;
  xd->above_txfm_context = cm->above_contexts.txfm[xd->tile.tile_row] + mi_col;
  xd->left_txfm_context =
      xd->left_txfm_context_buffer + (mi_row & MAX_MIB_MASK);

  if ((av1_allow_intrabc(cm)) != 0) {
    read_intrabc_info(cm, dcb, r);
    if ((is_intrabc_block(mbmi)) != 0) return;
  }

  mbmi->mode = read_intra_mode(r, get_y_mode_cdf(ec_ctx, above_mi, left_mi));

  int use_angle_delta = av1_use_angle_delta(bsize);
  mbmi->angle_delta[PLANE_TYPE_Y] =
      (sbyte)(((use_angle_delta != 0) && ((av1_is_directional_mode(mbmi->mode)) != 0))
          ? read_angle_delta(r, (ushort*)&(ec_ctx->angle_delta_cdf[mbmi->mode - V_PRED]))
          : 0);

  if (((cm->seq_params->monochrome) == 0) && xd->is_chroma_ref) {
    mbmi->uv_mode =
        read_intra_mode_uv(ec_ctx, r, is_cfl_allowed(xd), mbmi->mode);
    if (mbmi->uv_mode == UV_CFL_PRED) {
      mbmi->cfl_alpha_idx = read_cfl_alphas(ec_ctx, r, &mbmi->cfl_alpha_signs);
    }
    PREDICTION_MODE intra_mode = get_uv_mode(mbmi->uv_mode);
    mbmi->angle_delta[PLANE_TYPE_UV] =
        (sbyte)(((use_angle_delta != 0) && ((av1_is_directional_mode(intra_mode)) != 0))
            ? read_angle_delta(r, (ushort*)&(ec_ctx->angle_delta_cdf[intra_mode - V_PRED]))
            : 0);
  } else {
    // Avoid decoding angle_info if there is no chroma prediction
    mbmi->uv_mode = UV_DC_PRED;
  }
  xd->cfl.store_y = store_cfl_required(cm, xd);

  if ((av1_allow_palette(((cm->features.allow_screen_content_tools) ? 1 : 0), bsize)) != 0)
    read_palette_mode_info(cm, xd, r);

  read_filter_intra_mode_info(cm, xd, r);
}

    private static int read_mv_component(aom_reader* r, nmv_component* mvcomp, int use_subpel, int usehp)
    {
  int mag; int d; int fr; int hp;
  int sign = aom_read_symbol_(r,  mvcomp->sign_cdf,  2 );
  int mv_class = aom_read_symbol_(r,  mvcomp->classes_cdf,  MV_CLASSES );
  int class0 = ((mv_class == MV_CLASS_0) ? 1 : 0);

  // Integer part
  if (class0 != 0) {
    d = aom_read_symbol_(r,  mvcomp->class0_cdf,  CLASS0_SIZE );
    mag = 0;
  } else {
    int n = mv_class + CLASS0_BITS - 1;  // number of bits
    d = 0;
    for (int i = 0; i < n; ++i)
      d |= aom_read_symbol_(r,  (ushort*)&(mvcomp->bits_cdf[i]),  2 ) << i;
    mag = CLASS0_SIZE << (mv_class + 2);
  }

  if (use_subpel != 0) {
    // Fractional part
    fr = aom_read_symbol_(r,  (class0 != 0) ? &mvcomp->class0_fp_cdf[d][0] : &mvcomp->fp_cdf[0], 
                         MV_FP_SIZE );

    // High precision part (if hp is not used, the default value of the hp is 1)
    hp = (usehp != 0) ? aom_read_symbol_(
                     r,  (class0 != 0) ? mvcomp->class0_hp_cdf : mvcomp->hp_cdf,  2 )
               : 1;
  } else {
    fr = 3;
    hp = 1;
  }

  // Result
  mag += ((d << 3) | (fr << 1) | hp) + 1;
  return (sign != 0) ? -mag : mag;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void read_mv(aom_reader* r, MV* mv, MV* @ref, nmv_context* ctx, MvSubpelPrecision precision)
    {
  MV diff = kZeroMv;
  MV_JOINT_TYPE joint_type = (MV_JOINT_TYPE)aom_read_symbol_(r,  ctx->joints_cdf,  MV_JOINTS );

  if ((mv_joint_vertical(joint_type)) != 0)
    diff.row = (short)(read_mv_component(r, &ctx->comps[0], ((precision > MV_SUBPEL_NONE) ? 1 : 0),
                                 ((precision > MV_SUBPEL_LOW_PRECISION) ? 1 : 0)));

  if ((mv_joint_horizontal(joint_type)) != 0)
    diff.col = (short)(read_mv_component(r, &ctx->comps[1], ((precision > MV_SUBPEL_NONE) ? 1 : 0),
                                 ((precision > MV_SUBPEL_LOW_PRECISION) ? 1 : 0)));

  mv->row = (short)(@ref->row + diff.row);
  mv->col = (short)(@ref->col + diff.col);
}

    private static REFERENCE_MODE read_block_reference_mode(AV1_COMMON* cm, MACROBLOCKD* xd, aom_reader* r)
    {
  if ((is_comp_ref_allowed(xd->mi[0]->bsize)) == 0) return SINGLE_REFERENCE;
  if (cm->current_frame.reference_mode == REFERENCE_MODE_SELECT) {
    int ctx = av1_get_reference_mode_context(xd);
    REFERENCE_MODE mode = (REFERENCE_MODE)aom_read_symbol_(
        r,  (ushort*)&(xd->tile_ctx->comp_inter_cdf[ctx]),  2 );
    return mode;  // SINGLE_REFERENCE or COMPOUND_REFERENCE
  } else {
    Debug.Assert(cm->current_frame.reference_mode == SINGLE_REFERENCE);
    return cm->current_frame.reference_mode;
  }
}

    private static COMP_REFERENCE_TYPE read_comp_reference_type(MACROBLOCKD* xd, aom_reader* r)
    {
  int ctx = av1_get_comp_reference_type_context(xd);
  COMP_REFERENCE_TYPE comp_ref_type = (COMP_REFERENCE_TYPE)aom_read_symbol_(
          r,  (ushort*)&(xd->tile_ctx->comp_ref_type_cdf[ctx]),  2 );
  return comp_ref_type;  // UNIDIR_COMP_REFERENCE or BIDIR_COMP_REFERENCE
}

    private static void set_ref_frames_for_skip_mode(AV1_COMMON* cm, MV_REFERENCE_FRAME* ref_frame)
    {
  ref_frame[0] = (sbyte)(LAST_FRAME + cm->current_frame.skip_mode_info.ref_frame_idx_0);
  ref_frame[1] = (sbyte)(LAST_FRAME + cm->current_frame.skip_mode_info.ref_frame_idx_1);
}

    // Read the referncence frame
    private static void read_ref_frames(AV1_COMMON* cm, MACROBLOCKD* xd, aom_reader* r, int segment_id, MV_REFERENCE_FRAME* ref_frame)
    {
  if ((xd->mi[0]->skip_mode) != 0) {
    set_ref_frames_for_skip_mode(cm, ref_frame);
    return;
  }

  if ((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_REF_FRAME)) != 0) {
    ref_frame[0] = (MV_REFERENCE_FRAME)get_segdata(&cm->seg, segment_id,
                                                   SEG_LVL_REF_FRAME);
    ref_frame[1] = NONE_FRAME;
  } else if (((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_SKIP)) != 0) ||
             ((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_GLOBALMV)) != 0)) {
    ref_frame[0] = LAST_FRAME;
    ref_frame[1] = NONE_FRAME;
  } else {
    REFERENCE_MODE mode = read_block_reference_mode(cm, xd, r);

    if (mode == COMPOUND_REFERENCE) {
      COMP_REFERENCE_TYPE comp_ref_type = read_comp_reference_type(xd, r);

      if (comp_ref_type == UNIDIR_COMP_REFERENCE) {
        int uni_bit = aom_read_symbol_(r,  av1_get_pred_cdf_uni_comp_ref_p(xd),  2 );
        if (uni_bit != 0) {
          ref_frame[0] = BWDREF_FRAME;
          ref_frame[1] = ALTREF_FRAME;
        } else {
          int bit1 = aom_read_symbol_(r,  av1_get_pred_cdf_uni_comp_ref_p1(xd),  2 );
          if (bit1 != 0) {
            int bit2 = aom_read_symbol_(r,  av1_get_pred_cdf_uni_comp_ref_p2(xd),  2 );
            if (bit2 != 0) {
              ref_frame[0] = LAST_FRAME;
              ref_frame[1] = GOLDEN_FRAME;
            } else {
              ref_frame[0] = LAST_FRAME;
              ref_frame[1] = LAST3_FRAME;
            }
          } else {
            ref_frame[0] = LAST_FRAME;
            ref_frame[1] = LAST2_FRAME;
          }
        }

        return;
      }

      Debug.Assert(comp_ref_type == BIDIR_COMP_REFERENCE);

      int idx = 1;
      int bit = aom_read_symbol_(r,  av1_get_pred_cdf_comp_ref_p(xd),  2 );
      // Decode forward references.
      if (bit == 0) {
        int bit1 = aom_read_symbol_(r,  av1_get_pred_cdf_comp_ref_p1(xd),  2 );
        ref_frame[((idx == 0) ? 1 : 0)] = (sbyte)((bit1 != 0) ? LAST2_FRAME : LAST_FRAME);
      } else {
        int bit2 = aom_read_symbol_(r,  av1_get_pred_cdf_comp_ref_p2(xd),  2 );
        ref_frame[((idx == 0) ? 1 : 0)] = (sbyte)((bit2 != 0) ? GOLDEN_FRAME : LAST3_FRAME);
      }

      // Decode backward references.
      int bit_bwd = aom_read_symbol_(r,  av1_get_pred_cdf_comp_bwdref_p(xd),  2 );
      if (bit_bwd == 0) {
        int bit1_bwd = aom_read_symbol_(r,  av1_get_pred_cdf_comp_bwdref_p1(xd),  2 );
        ref_frame[idx] = (sbyte)((bit1_bwd != 0) ? ALTREF2_FRAME : BWDREF_FRAME);
      } else {
        ref_frame[idx] = ALTREF_FRAME;
      }
    } else if (mode == SINGLE_REFERENCE) {
      int bit0 = aom_read_symbol_(r,  av1_get_pred_cdf_single_ref_p1(xd),  2 );
      if (bit0 != 0) {
        int bit1 = aom_read_symbol_(r,  av1_get_pred_cdf_single_ref_p2(xd),  2 );
        if (bit1 == 0) {
          int bit5 = aom_read_symbol_(r,  av1_get_pred_cdf_single_ref_p6(xd),  2 );
          ref_frame[0] = (sbyte)((bit5 != 0) ? ALTREF2_FRAME : BWDREF_FRAME);
        } else {
          ref_frame[0] = ALTREF_FRAME;
        }
      } else {
        int bit2 = aom_read_symbol_(r,  av1_get_pred_cdf_single_ref_p3(xd),  2 );
        if (bit2 != 0) {
          int bit4 = aom_read_symbol_(r,  av1_get_pred_cdf_single_ref_p5(xd),  2 );
          ref_frame[0] = (sbyte)((bit4 != 0) ? GOLDEN_FRAME : LAST3_FRAME);
        } else {
          int bit3 = aom_read_symbol_(r,  av1_get_pred_cdf_single_ref_p4(xd),  2 );
          ref_frame[0] = (sbyte)((bit3 != 0) ? LAST2_FRAME : LAST_FRAME);
        }
      }

      ref_frame[1] = NONE_FRAME;
    } else {
      Debug.Assert(false, "Invalid prediction mode.");
    }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void read_mb_interp_filter(MACROBLOCKD* xd, InterpFilter interp_filter, bool enable_dual_filter, MB_MODE_INFO* mbmi, aom_reader* r)
    {
  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;

  if ((av1_is_interp_needed(xd)) == 0) {
    set_default_interp_filters(mbmi, interp_filter);
    return;
  }

  if (interp_filter != SWITCHABLE) {
    mbmi->interp_filters = av1_broadcast_interp_filter(interp_filter);
  } else {
    InterpFilter* ref0_filter = stackalloc InterpFilter[2] { EIGHTTAP_REGULAR, EIGHTTAP_REGULAR };
    for (int dir = 0; dir < 2; ++dir) {
      int ctx = av1_get_pred_context_switchable_interp(xd, dir);
      ref0_filter[dir] = (InterpFilter)aom_read_symbol_(
          r,  (ushort*)&(ec_ctx->switchable_interp_cdf[ctx]),  SWITCHABLE_FILTERS );
      if (!enable_dual_filter) {
        ref0_filter[1] = ref0_filter[0];
        break;
      }
    }
    // The index system works as: (0, 1) -> (vertical, horizontal) filter types
    mbmi->interp_filters.as_filters.x_filter = (ushort)ref0_filter[1];
    mbmi->interp_filters.as_filters.y_filter = (ushort)ref0_filter[0];
  }
}

    private static void read_intra_block_mode_info(AV1_COMMON* cm, MACROBLOCKD* xd, MB_MODE_INFO* mbmi, aom_reader* r)
    {
  BLOCK_SIZE bsize = mbmi->bsize;
  int use_angle_delta = av1_use_angle_delta(bsize);

  mbmi->ref_frame[0] = INTRA_FRAME;
  mbmi->ref_frame[1] = NONE_FRAME;

  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;

  mbmi->mode = read_intra_mode(r, (ushort*)&(ec_ctx->y_mode_cdf[size_group_lookup[bsize]]));

  mbmi->angle_delta[PLANE_TYPE_Y] =
      (sbyte)((use_angle_delta != 0) && ((av1_is_directional_mode(mbmi->mode)) != 0)
          ? read_angle_delta(r, (ushort*)&(ec_ctx->angle_delta_cdf[mbmi->mode - V_PRED]))
          : 0);
  if (((cm->seq_params->monochrome) == 0) && xd->is_chroma_ref) {
    mbmi->uv_mode =
        read_intra_mode_uv(ec_ctx, r, is_cfl_allowed(xd), mbmi->mode);
    if (mbmi->uv_mode == UV_CFL_PRED) {
      mbmi->cfl_alpha_idx =
          read_cfl_alphas(xd->tile_ctx, r, &mbmi->cfl_alpha_signs);
    }
    PREDICTION_MODE intra_mode = get_uv_mode(mbmi->uv_mode);
    mbmi->angle_delta[PLANE_TYPE_UV] =
        (sbyte)((use_angle_delta != 0) && ((av1_is_directional_mode(intra_mode)) != 0)
            ? read_angle_delta(r, (ushort*)&(ec_ctx->angle_delta_cdf[intra_mode - V_PRED]))
            : 0);
  } else {
    // Avoid decoding angle_info if there is no chroma prediction
    mbmi->uv_mode = UV_DC_PRED;
  }
  xd->cfl.store_y = store_cfl_required(cm, xd);

  mbmi->palette_mode_info.palette_size[0] = 0;
  mbmi->palette_mode_info.palette_size[1] = 0;
  if ((av1_allow_palette(((cm->features.allow_screen_content_tools) ? 1 : 0), bsize)) != 0)
    read_palette_mode_info(cm, xd, r);

  read_filter_intra_mode_info(cm, xd, r);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int is_mv_valid(MV* mv)
    {
  return ((mv->row > MV_LOW && mv->row < MV_UPP && mv->col > MV_LOW &&
         mv->col < MV_UPP) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int assign_mv(AV1_COMMON* cm, MACROBLOCKD* xd, PREDICTION_MODE mode, MV_REFERENCE_FRAME* ref_frame, int_mv* mv, int_mv* ref_mv, int_mv* nearest_mv, int_mv* near_mv, int is_compound, int allow_hp, aom_reader* r)
    {
  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
  MB_MODE_INFO* mbmi = xd->mi[0];
  BLOCK_SIZE bsize = mbmi->bsize;
  FeatureFlags* features = &cm->features;
  if (features->cur_frame_force_integer_mv) {
    allow_hp = MV_SUBPEL_NONE;
  }
  switch (mode) {
    case NEWMV: {
      nmv_context* nmvc = &ec_ctx->nmvc;
      read_mv(r, &mv[0].as_mv, &ref_mv[0].as_mv, nmvc, (sbyte)allow_hp);
      break;
    }
    case NEARESTMV: {
      mv[0].as_int = nearest_mv[0].as_int;
      break;
    }
    case NEARMV: {
      mv[0].as_int = near_mv[0].as_int;
      break;
    }
    case GLOBALMV: {
      mv[0].as_int = gm_get_motion_vector(&cm->global_motion[ref_frame[0]],
                                          ((features->allow_high_precision_mv) ? 1 : 0),
                                          bsize, xd->mi_col, xd->mi_row,
                                          ((features->cur_frame_force_integer_mv) ? 1 : 0))
                         .as_int;
      break;
    }
    case NEW_NEWMV: {
      Debug.Assert(is_compound != 0);
      for (int i = 0; i < 2; ++i) {
        nmv_context* nmvc = &ec_ctx->nmvc;
        read_mv(r, &mv[i].as_mv, &ref_mv[i].as_mv, nmvc, (sbyte)allow_hp);
      }
      break;
    }
    case NEAREST_NEARESTMV: {
      Debug.Assert(is_compound != 0);
      mv[0].as_int = nearest_mv[0].as_int;
      mv[1].as_int = nearest_mv[1].as_int;
      break;
    }
    case NEAR_NEARMV: {
      Debug.Assert(is_compound != 0);
      mv[0].as_int = near_mv[0].as_int;
      mv[1].as_int = near_mv[1].as_int;
      break;
    }
    case NEW_NEARESTMV: {
      nmv_context* nmvc = &ec_ctx->nmvc;
      read_mv(r, &mv[0].as_mv, &ref_mv[0].as_mv, nmvc, (sbyte)allow_hp);
      Debug.Assert(is_compound != 0);
      mv[1].as_int = nearest_mv[1].as_int;
      break;
    }
    case NEAREST_NEWMV: {
      nmv_context* nmvc = &ec_ctx->nmvc;
      mv[0].as_int = nearest_mv[0].as_int;
      read_mv(r, &mv[1].as_mv, &ref_mv[1].as_mv, nmvc, (sbyte)allow_hp);
      Debug.Assert(is_compound != 0);
      break;
    }
    case NEAR_NEWMV: {
      nmv_context* nmvc = &ec_ctx->nmvc;
      mv[0].as_int = near_mv[0].as_int;
      read_mv(r, &mv[1].as_mv, &ref_mv[1].as_mv, nmvc, (sbyte)allow_hp);
      Debug.Assert(is_compound != 0);
      break;
    }
    case NEW_NEARMV: {
      nmv_context* nmvc = &ec_ctx->nmvc;
      read_mv(r, &mv[0].as_mv, &ref_mv[0].as_mv, nmvc, (sbyte)allow_hp);
      Debug.Assert(is_compound != 0);
      mv[1].as_int = near_mv[1].as_int;
      break;
    }
    case GLOBAL_GLOBALMV: {
      Debug.Assert(is_compound != 0);
      mv[0].as_int = gm_get_motion_vector(&cm->global_motion[ref_frame[0]],
                                          ((features->allow_high_precision_mv) ? 1 : 0),
                                          bsize, xd->mi_col, xd->mi_row,
                                          ((features->cur_frame_force_integer_mv) ? 1 : 0))
                         .as_int;
      mv[1].as_int = gm_get_motion_vector(&cm->global_motion[ref_frame[1]],
                                          ((features->allow_high_precision_mv) ? 1 : 0),
                                          bsize, xd->mi_col, xd->mi_row,
                                          ((features->cur_frame_force_integer_mv) ? 1 : 0))
                         .as_int;
      break;
    }
    default: {
      return 0;
    }
  }

  int ret = is_mv_valid(&mv[0].as_mv);
  if (is_compound != 0) {
    ret = (((ret != 0) && ((is_mv_valid(&mv[1].as_mv)) != 0)) ? 1 : 0);
  }
  return ret;
}

    private static int read_is_inter_block(AV1_COMMON* cm, MACROBLOCKD* xd, int segment_id, aom_reader* r)
    {
  if ((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_REF_FRAME)) != 0) {
    int frame = get_segdata(&cm->seg, segment_id, SEG_LVL_REF_FRAME);
    if (frame < LAST_FRAME) return 0;
    return ((frame != INTRA_FRAME) ? 1 : 0);
  }
  if ((segfeature_active(&cm->seg, (byte)segment_id, SEG_LVL_GLOBALMV)) != 0) {
    return 1;
  }
  int ctx = av1_get_intra_inter_context(xd);
  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;
  int is_inter = aom_read_symbol_(r,  (ushort*)&(ec_ctx->intra_inter_cdf[ctx]),  2 );
  return is_inter;
}

    private static void read_inter_block_mode_info(AV1Decoder* pbi, DecoderCodingBlock* dcb, MB_MODE_INFO* mbmi, aom_reader* r)
    {
  AV1_COMMON* cm = &pbi->common;
  FeatureFlags* features = &cm->features;
  BLOCK_SIZE bsize = mbmi->bsize;
  int allow_hp = ((features->allow_high_precision_mv) ? 1 : 0);
  int_mv* nearestmv = stackalloc int_mv[2]; int_mv* nearmv = stackalloc int_mv[2];
  A2<int_mv>* ref_mvs = stackalloc A2<int_mv>[MODE_CTX_REF_FRAMES]; memset(ref_mvs, 0, 58 * sizeof(int_mv));
  int16_t* inter_mode_ctx = stackalloc int16_t[MODE_CTX_REF_FRAMES];
  int* pts = stackalloc int[SAMPLES_ARRAY_SIZE]; int* pts_inref = stackalloc int[SAMPLES_ARRAY_SIZE];
  MACROBLOCKD* xd = &dcb->xd;
  FRAME_CONTEXT* ec_ctx = xd->tile_ctx;

  mbmi->uv_mode = UV_DC_PRED;
  mbmi->palette_mode_info.palette_size[0] = 0;
  mbmi->palette_mode_info.palette_size[1] = 0;

  av1_collect_neighbors_ref_counts(xd);

  read_ref_frames(cm, xd, r, mbmi->segment_id, mbmi->ref_frame);
  int is_compound = has_second_ref(mbmi);

  MV_REFERENCE_FRAME ref_frame = av1_ref_frame_type(mbmi->ref_frame);
  av1_find_mv_refs(cm, xd, mbmi, ref_frame, dcb->ref_mv_count, (A8<CANDIDATE_MV>*)&(xd->ref_mv_stack),
                   (A8<ushort>*)&(xd->weight), ref_mvs, /*global_mvs=*/null, inter_mode_ctx);

  mbmi->ref_mv_idx = 0;

  if ((mbmi->skip_mode) != 0) {
    Debug.Assert(is_compound != 0);
    mbmi->mode = NEAREST_NEARESTMV;
  } else {
    if (((segfeature_active(&cm->seg, mbmi->segment_id, SEG_LVL_SKIP)) != 0) ||
        ((segfeature_active(&cm->seg, mbmi->segment_id, SEG_LVL_GLOBALMV)) != 0)) {
      mbmi->mode = GLOBALMV;
    } else {
      int mode_ctx = av1_mode_context_analyzer(inter_mode_ctx, mbmi->ref_frame);
      if (is_compound != 0)
        mbmi->mode = read_inter_compound_mode(xd, r, (short)mode_ctx);
      else
        mbmi->mode = read_inter_mode(ec_ctx, r, (short)mode_ctx);
      if (mbmi->mode == NEWMV || mbmi->mode == NEW_NEWMV ||
          ((have_nearmv_in_inter_mode(mbmi->mode)) != 0))
        read_drl_idx(ec_ctx, dcb, mbmi, r);
    }
  }

  if (is_compound != is_inter_compound_mode(mbmi->mode)) {
    aom_internal_error(xd->error_info, AOM_CODEC_CORRUPT_FRAME,
                       "Prediction mode %d invalid with ref frame %d %d",
                       mbmi->mode, mbmi->ref_frame[0], mbmi->ref_frame[1]);
  }

  if ((is_compound == 0) && mbmi->mode != GLOBALMV) {
    av1_find_best_ref_mvs(allow_hp, (int_mv*)&(ref_mvs[mbmi->ref_frame[0]]), &nearestmv[0],
                          &nearmv[0], ((features->cur_frame_force_integer_mv) ? 1 : 0));
  }

  if ((is_compound != 0) && mbmi->mode != GLOBAL_GLOBALMV) {
    int ref_mv_idx = mbmi->ref_mv_idx + 1;
    nearestmv[0] = xd->ref_mv_stack[ref_frame][0].this_mv;
    nearestmv[1] = xd->ref_mv_stack[ref_frame][0].comp_mv;
    nearmv[0] = xd->ref_mv_stack[ref_frame][ref_mv_idx].this_mv;
    nearmv[1] = xd->ref_mv_stack[ref_frame][ref_mv_idx].comp_mv;
    lower_mv_precision(&nearestmv[0].as_mv, allow_hp,
                       ((features->cur_frame_force_integer_mv) ? 1 : 0));
    lower_mv_precision(&nearestmv[1].as_mv, allow_hp,
                       ((features->cur_frame_force_integer_mv) ? 1 : 0));
    lower_mv_precision(&nearmv[0].as_mv, allow_hp,
                       ((features->cur_frame_force_integer_mv) ? 1 : 0));
    lower_mv_precision(&nearmv[1].as_mv, allow_hp,
                       ((features->cur_frame_force_integer_mv) ? 1 : 0));
  } else if (mbmi->ref_mv_idx > 0 && mbmi->mode == NEARMV) {
    nearmv[0] =
        xd->ref_mv_stack[mbmi->ref_frame[0]][1 + mbmi->ref_mv_idx].this_mv;
  }

  int_mv* ref_mv = stackalloc int_mv[2];
  ref_mv[0] = nearestmv[0];
  ref_mv[1] = nearestmv[1];

  if (is_compound != 0) {
    int ref_mv_idx = mbmi->ref_mv_idx;
    // Special case: NEAR_NEWMV and NEW_NEARMV modes use
    // 1 + mbmi->ref_mv_idx (like NEARMV) instead of
    // mbmi->ref_mv_idx (like NEWMV)
    if (mbmi->mode == NEAR_NEWMV || mbmi->mode == NEW_NEARMV)
      ref_mv_idx = 1 + mbmi->ref_mv_idx;

    // TODO(jingning, yunqing): Do we need a lower_mv_precision() call here?
    if (compound_ref0_mode(mbmi->mode) == NEWMV)
      ref_mv[0] = xd->ref_mv_stack[ref_frame][ref_mv_idx].this_mv;

    if (compound_ref1_mode(mbmi->mode) == NEWMV)
      ref_mv[1] = xd->ref_mv_stack[ref_frame][ref_mv_idx].comp_mv;
  } else {
    if (mbmi->mode == NEWMV) {
      if (dcb->ref_mv_count[ref_frame] > 1)
        ref_mv[0] = xd->ref_mv_stack[ref_frame][mbmi->ref_mv_idx].this_mv;
    }
  }

  if ((mbmi->skip_mode) != 0) Debug.Assert(mbmi->mode == NEAREST_NEARESTMV);

  int mv_corrupted_flag = (((assign_mv(cm, xd, mbmi->mode, mbmi->ref_frame, (int_mv*)&(mbmi->mv), ref_mv,
                 nearestmv, nearmv, is_compound, allow_hp, r)) == 0) ? 1 : 0);
  aom_merge_corrupted_flag(&dcb->corrupted, mv_corrupted_flag);

  mbmi->use_wedge_interintra = 0;
  if (((cm->seq_params->enable_interintra_compound) != 0) && ((mbmi->skip_mode) == 0) &&
      ((is_interintra_allowed(mbmi)) != 0)) {
    int bsize_group = size_group_lookup[bsize];
    int interintra = aom_read_symbol_(r,  (ushort*)&(ec_ctx->interintra_cdf[bsize_group]),  2 );
    Debug.Assert(mbmi->ref_frame[1] == NONE_FRAME);
    if (interintra != 0) {
      INTERINTRA_MODE interintra_mode = read_interintra_mode(xd, r, bsize_group);
      mbmi->ref_frame[1] = INTRA_FRAME;
      mbmi->interintra_mode = interintra_mode;
      mbmi->angle_delta[PLANE_TYPE_Y] = 0;
      mbmi->angle_delta[PLANE_TYPE_UV] = 0;
      mbmi->filter_intra_mode_info.use_filter_intra = 0;
      if ((av1_is_wedge_used(bsize)) != 0) {
        mbmi->use_wedge_interintra = (byte)(aom_read_symbol_(
            r,  (ushort*)&(ec_ctx->wedge_interintra_cdf[bsize]),  2 ));
        if ((mbmi->use_wedge_interintra) != 0) {
          mbmi->interintra_wedge_index = (int8_t)aom_read_symbol_(
              r,  (ushort*)&(ec_ctx->wedge_idx_cdf[bsize]),  MAX_WEDGE_TYPES );
        }
      }
    }
  }

  for (int @ref = 0; @ref < 1 + has_second_ref(mbmi); ++@ref) {
    MV_REFERENCE_FRAME frame = mbmi->ref_frame[@ref];
    xd->block_ref_scale_factors[@ref] = get_ref_scale_factors_const(cm, frame);
  }

  mbmi->motion_mode = SIMPLE_TRANSLATION;
  if (((is_motion_variation_allowed_bsize(mbmi->bsize)) != 0) && ((mbmi->skip_mode) == 0) &&
      ((has_second_ref(mbmi)) == 0)) {
    mbmi->num_proj_ref = av1_findSamples(cm, xd, pts, pts_inref);
  }
  av1_count_overlappable_neighbors(cm, xd);

  if (mbmi->ref_frame[1] != INTRA_FRAME)
    mbmi->motion_mode = read_motion_mode(cm, xd, mbmi, r);

  // init
  mbmi->comp_group_idx = 0;
  mbmi->compound_idx = 1;
  mbmi->interinter_comp.type = COMPOUND_AVERAGE;

  if (((has_second_ref(mbmi)) != 0) && ((mbmi->skip_mode) == 0)) {
    // Read idx to indicate current compound inter prediction mode group
    int masked_compound_used = ((((is_any_masked_compound_used(bsize)) != 0) &&
                                     ((cm->seq_params->enable_masked_compound) != 0)) ? 1 : 0);

    if (masked_compound_used != 0) {
      int ctx_comp_group_idx = get_comp_group_idx_context(xd);
      mbmi->comp_group_idx = (uint8_t)aom_read_symbol_(
          r,  (ushort*)&(ec_ctx->comp_group_idx_cdf[ctx_comp_group_idx]),  2 );
    }

    if (mbmi->comp_group_idx == 0) {
      if ((cm->seq_params->order_hint_info.enable_dist_wtd_comp) != 0) {
        int comp_index_ctx = get_comp_index_context(cm, xd);
        mbmi->compound_idx = (uint8_t)aom_read_symbol_(
            r,  (ushort*)&(ec_ctx->compound_index_cdf[comp_index_ctx]),  2 );
        mbmi->interinter_comp.type =
            (byte)(((mbmi->compound_idx) != 0) ? COMPOUND_AVERAGE : COMPOUND_DISTWTD);
      } else {
        // Distance-weighted compound is disabled, so always use average
        mbmi->compound_idx = 1;
        mbmi->interinter_comp.type = COMPOUND_AVERAGE;
      }
    } else {
      Debug.Assert(cm->current_frame.reference_mode != SINGLE_REFERENCE &&
             ((is_inter_compound_mode(mbmi->mode)) != 0) &&
             mbmi->motion_mode == SIMPLE_TRANSLATION);
      Debug.Assert(masked_compound_used != 0);

      // compound_diffwtd, wedge
      if ((is_interinter_compound_used(COMPOUND_WEDGE, bsize)) != 0) {
        mbmi->interinter_comp.type =
            (byte)(COMPOUND_WEDGE + aom_read_symbol_(r, 
                                             (ushort*)&(ec_ctx->compound_type_cdf[bsize]), 
                                             MASKED_COMPOUND_TYPES ));
      } else {
        mbmi->interinter_comp.type = COMPOUND_DIFFWTD;
      }

      if (mbmi->interinter_comp.type == COMPOUND_WEDGE) {
        Debug.Assert((is_interinter_compound_used(COMPOUND_WEDGE, bsize)) != 0);
        mbmi->interinter_comp.wedge_index = (int8_t)aom_read_symbol_(
            r,  (ushort*)&(ec_ctx->wedge_idx_cdf[bsize]),  MAX_WEDGE_TYPES );
        mbmi->interinter_comp.wedge_sign = (int8_t)aom_read_bit_(r );
      } else {
        Debug.Assert(mbmi->interinter_comp.type == COMPOUND_DIFFWTD);
        mbmi->interinter_comp.mask_type =
            (byte)(aom_read_literal_(r,  MAX_DIFFWTD_MASK_BITS ));
      }
    }
  }

  read_mb_interp_filter(xd, features->interp_filter,
                        ((cm->seq_params->enable_dual_filter) != 0), mbmi, r);

  if (mbmi->motion_mode == WARPED_CAUSAL) {
    int mi_row = xd->mi_row;
    int mi_col = xd->mi_col;
    mbmi->wm_params.wmtype = DEFAULT_WMTYPE;
    mbmi->wm_params.invalid = 0;

    if (mbmi->num_proj_ref > 1) {
      mbmi->num_proj_ref = av1_selectSamples(&mbmi->mv[0].as_mv, pts, pts_inref,
                                             mbmi->num_proj_ref, bsize);
    }

    if ((av1_find_projection(mbmi->num_proj_ref, pts, pts_inref, bsize,
                            mbmi->mv[0].as_mv.row, mbmi->mv[0].as_mv.col,
                            &mbmi->wm_params, mi_row, mi_col)) != 0) {
      mbmi->wm_params.invalid = 1;
    }
  }

  xd->cfl.store_y = store_cfl_required(cm, xd);

}

    private static void read_inter_frame_mode_info(AV1Decoder* pbi, DecoderCodingBlock* dcb, aom_reader* r)
    {
  AV1_COMMON* cm = &pbi->common;
  MACROBLOCKD* xd = &dcb->xd;
  MB_MODE_INFO* mbmi = xd->mi[0];
  int inter_block = 1;

  mbmi->mv[0].as_int = 0;
  mbmi->mv[1].as_int = 0;
  mbmi->segment_id = (byte)(read_inter_segment_id(cm, xd, 1, r));

  mbmi->skip_mode = (byte)(read_skip_mode(cm, xd, mbmi->segment_id, r));

  if ((mbmi->skip_mode) != 0)
    mbmi->skip_txfm = 1;
  else
    mbmi->skip_txfm = (byte)(read_skip_txfm(cm, xd, mbmi->segment_id, r));

  if ((cm->seg.segid_preskip) == 0)
    mbmi->segment_id = (byte)(read_inter_segment_id(cm, xd, 0, r));

  read_cdef(cm, r, xd);

  read_delta_q_params(cm, xd, r);

  if ((mbmi->skip_mode) == 0)
    inter_block = read_is_inter_block(cm, xd, mbmi->segment_id, r);

  mbmi->current_qindex = xd->current_base_qindex;

  xd->above_txfm_context =
      cm->above_contexts.txfm[xd->tile.tile_row] + xd->mi_col;
  xd->left_txfm_context =
      xd->left_txfm_context_buffer + (xd->mi_row & MAX_MIB_MASK);

  if (inter_block != 0)
    read_inter_block_mode_info(pbi, dcb, mbmi, r);
  else
    read_intra_block_mode_info(cm, xd, mbmi, r);
}

    private static void intra_copy_frame_mvs(AV1_COMMON* cm, int mi_row, int mi_col, int x_mis, int y_mis)
    {
  int frame_mvs_stride = ROUND_POWER_OF_TWO(cm->mi_params.mi_cols, 1);
  MV_REF* frame_mvs = cm->cur_frame->mvs + (mi_row >> 1) * frame_mvs_stride + (mi_col >> 1);
  x_mis = ROUND_POWER_OF_TWO(x_mis, 1);
  y_mis = ROUND_POWER_OF_TWO(y_mis, 1);

  for (int h = 0; h < y_mis; h++) {
    MV_REF* mv = frame_mvs;
    for (int w = 0; w < x_mis; w++) {
      mv->ref_frame = NONE_FRAME;
      mv++;
    }
    frame_mvs += frame_mvs_stride;
  }
}

    internal static void av1_read_mode_info(AV1Decoder* pbi, DecoderCodingBlock* dcb, aom_reader* r, int x_mis, int y_mis)
    {
  AV1_COMMON* cm = &pbi->common;
  MACROBLOCKD* xd = &dcb->xd;
  MB_MODE_INFO* mi = xd->mi[0];
  mi->use_intrabc = 0;

  if ((frame_is_intra_only(cm)) != 0) {
    read_intra_frame_mode_info(cm, dcb, r);
    if ((cm->seq_params->order_hint_info.enable_ref_frame_mvs) != 0)
      intra_copy_frame_mvs(cm, xd->mi_row, xd->mi_col, x_mis, y_mis);
  } else {
    read_inter_frame_mode_info(pbi, dcb, r);
    if ((cm->seq_params->order_hint_info.enable_ref_frame_mvs) != 0)
      av1_copy_frame_mvs(cm, mi, xd->mi_row, xd->mi_col, x_mis, y_mis);
  }
}
}
