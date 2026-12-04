//-----------------------------------------------------------------------------
// Filename: vp9_reconinter.cs
//
// Description: Port of:
//  - vp9/common/vp9_reconinter.h
//  - vp9/common/vp9_reconinter.c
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

internal static unsafe partial class vp9_reconinter
{
    // ---- vp9_reconinter.h ----

    internal static void inter_predictor(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int subpel_x, int subpel_y, scale_factors* sf, int w, int h, int @ref, InterpKernel* kernel, int xs, int ys)
    {
  ((convolve_fn_t)sf->predict[subpel_x != 0 ? 1 : 0][subpel_y != 0 ? 1 : 0][@ref])(src, src_stride, dst,
                                                 dst_stride, kernel, subpel_x,
                                                 xs, subpel_y, ys, w, h);
}

    internal static int64_t scaled_buffer_offset(int x_offset, int y_offset, int stride, scale_factors* sf)
    {
  int x = (sf != null) ? sf->scale_value_x(x_offset, sf) : x_offset;
  int y = (sf != null) ? sf->scale_value_y(y_offset, sf) : y_offset;
  return (int64_t)y * stride + x;
}

    internal static void setup_pred_plane(buf_2d* dst, uint8_t* src, int stride, int mi_row, int mi_col, scale_factors* scale, int subsampling_x, int subsampling_y)
    {
  int x = (MI_SIZE * mi_col) >> subsampling_x;
  int y = (MI_SIZE * mi_row) >> subsampling_y;
  dst->buf = src + scaled_buffer_offset(x, y, stride, scale);
  dst->stride = stride;
}

    // ---- vp9_reconinter.c ----

    internal static void vp9_build_inter_predictor(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, MV* src_mv, scale_factors* sf, int w, int h, int @ref, InterpKernel* kernel, mv_precision precision, int x, int y)
    {
  int is_q4 = ((precision == MV_PRECISION_Q4) ? 1 : 0);
  MV mv_q4 = new MV { row = (short)((is_q4 != 0)?src_mv->row:src_mv->row*2), col = (short)((is_q4 != 0)?src_mv->col:src_mv->col*2) };
  MV32 mv = vp9_scale_mv(&mv_q4, x, y, sf);
  int subpel_x = mv.col & SUBPEL_MASK;
  int subpel_y = mv.row & SUBPEL_MASK;

  src += (mv.row >> SUBPEL_BITS) * src_stride + (mv.col >> SUBPEL_BITS);

  inter_predictor(src, src_stride, dst, dst_stride, subpel_x, subpel_y, sf, w,
                  h, @ref, kernel, sf->x_step_q4, sf->y_step_q4);
}

    private static int round_mv_comp_q4(int value)
    {
  return (value < 0 ? value - 2 : value + 2) / 4;
}

    private static MV mi_mv_pred_q4(MODE_INFO* mi, int idx)
    {
  MV res = new MV { row = (short)(round_mv_comp_q4(mi->bmi[0].as_mv[idx].as_mv.row+mi->bmi[1].as_mv[idx].as_mv.row+mi->bmi[2].as_mv[idx].as_mv.row+mi->bmi[3].as_mv[idx].as_mv.row)), col = (short)(round_mv_comp_q4(mi->bmi[0].as_mv[idx].as_mv.col+mi->bmi[1].as_mv[idx].as_mv.col+mi->bmi[2].as_mv[idx].as_mv.col+mi->bmi[3].as_mv[idx].as_mv.col)) };
  return res;
}

    private static int round_mv_comp_q2(int value)
    {
  return (value < 0 ? value - 1 : value + 1) / 2;
}

    private static MV mi_mv_pred_q2(MODE_INFO* mi, int idx, int block0, int block1)
    {
  MV res = new MV { row = (short)(round_mv_comp_q2(mi->bmi[block0].as_mv[idx].as_mv.row+mi->bmi[block1].as_mv[idx].as_mv.row)), col = (short)(round_mv_comp_q2(mi->bmi[block0].as_mv[idx].as_mv.col+mi->bmi[block1].as_mv[idx].as_mv.col)) };
  return res;
}

    // TODO(jkoleszar): yet another mv clamping function :-(
    internal static MV clamp_mv_to_umv_border_sb(MACROBLOCKD* xd, MV* src_mv, int bw, int bh, int ss_x, int ss_y)
    {
  // If the MV points so far into the UMV border that no visible pixels
  // are used for reconstruction, the subpel part of the MV can be
  // discarded and the MV limited to 16 pixels with equivalent results.
  int spel_left = (VP9_INTERP_EXTEND + bw) << SUBPEL_BITS;
  int spel_right = spel_left - SUBPEL_SHIFTS;
  int spel_top = (VP9_INTERP_EXTEND + bh) << SUBPEL_BITS;
  int spel_bottom = spel_top - SUBPEL_SHIFTS;
  MV clamped_mv = new MV { row = (short)(src_mv->row*(1<<(1-ss_y))), col = (short)(src_mv->col*(1<<(1-ss_x))) };
  Debug.Assert(ss_x <= 1);
  Debug.Assert(ss_y <= 1);

  clamp_mv(&clamped_mv, xd->mb_to_left_edge * (1 << (1 - ss_x)) - spel_left,
           xd->mb_to_right_edge * (1 << (1 - ss_x)) + spel_right,
           xd->mb_to_top_edge * (1 << (1 - ss_y)) - spel_top,
           xd->mb_to_bottom_edge * (1 << (1 - ss_y)) + spel_bottom);

  return clamped_mv;
}

    internal static MV average_split_mvs(macroblockd_plane* pd, MODE_INFO* mi, int @ref, int block)
    {
  int ss_idx = (((pd->subsampling_x > 0) ? 1 : 0) << 1) | ((pd->subsampling_y > 0) ? 1 : 0);
  MV res = new MV { row = 0, col = 0 };
  switch (ss_idx) {
    case 0: res = mi->bmi[block].as_mv[@ref].as_mv; break;
    case 1: res = mi_mv_pred_q2(mi, @ref, block, block + 2); break;
    case 2: res = mi_mv_pred_q2(mi, @ref, block, block + 1); break;
    case 3: res = mi_mv_pred_q4(mi, @ref); break;
    default: Debug.Assert(ss_idx <= 3 && ss_idx >= 0);
  break; }
  return res;
}

    private static void build_inter_predictors(MACROBLOCKD* xd, int plane, int block, int bw, int bh, int x, int y, int w, int h, int mi_x, int mi_y)
    {
  uint8_t** buf_array = stackalloc uint8_t*[3];
  int* stride_array = stackalloc int[3];
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  MODE_INFO* mi = xd->mi[0];
  int is_compound = has_second_ref(mi);
  InterpKernel* kernel = vp9_filter_kernels[mi->interp_filter];
  int @ref;

  for (@ref = 0; @ref < 1 + is_compound; ++@ref) {
    scale_factors* sf = &xd->block_refs[@ref]->sf;
    buf_2d* pre_buf = addr(ref pd->pre[@ref]);
    buf_2d* dst_buf = &pd->dst;
    uint8_t* dst = dst_buf->buf + (int64_t)dst_buf->stride * y + x;
    MV mv = mi->sb_type < BLOCK_8X8
                      ? average_split_mvs(pd, mi, @ref, block)
                      : mi->mv[@ref].as_mv;

    // TODO(jkoleszar): This clamping is done in the incorrect place for the
    // scaling case. It needs to be done on the scaled MV, not the pre-scaling
    // MV. Note however that it performs the subsampling aware scaling so
    // that the result is always q4.
    // mv_precision precision is MV_PRECISION_Q4.
    MV mv_q4 = clamp_mv_to_umv_border_sb(
        xd, &mv, bw, bh, pd->subsampling_x, pd->subsampling_y);

    uint8_t* pre;
    MV32 scaled_mv;
    int xs; int ys; int subpel_x; int subpel_y;
    int is_scaled = vp9_is_scaled(sf);

    if (is_scaled != 0) {
      // Co-ordinate of containing block to pixel precision.
      int x_start = (-xd->mb_to_left_edge >> (3 + pd->subsampling_x));
      int y_start = (-xd->mb_to_top_edge >> (3 + pd->subsampling_y));
      YV12_BUFFER_CONFIG* ref_buf = xd->block_refs[@ref]->buf;
      buf_array[0] = ref_buf->y_buffer; buf_array[1] = ref_buf->u_buffer; buf_array[2] = ref_buf->v_buffer;
      stride_array[0] = ref_buf->y_stride; stride_array[1] = ref_buf->uv_stride; stride_array[2] = ref_buf->uv_stride;
      pre_buf->buf = buf_array[plane];
      pre_buf->stride = stride_array[plane];

      pre_buf->buf +=
          scaled_buffer_offset(x_start + x, y_start + y, pre_buf->stride, sf);
      pre = pre_buf->buf;
      scaled_mv = vp9_scale_mv(&mv_q4, mi_x + x, mi_y + y, sf);
      xs = sf->x_step_q4;
      ys = sf->y_step_q4;
    } else {
      pre = pre_buf->buf + ((int64_t)y * pre_buf->stride + x);
      scaled_mv.row = mv_q4.row;
      scaled_mv.col = mv_q4.col;
      xs = ys = 16;
    }
    subpel_x = scaled_mv.col & SUBPEL_MASK;
    subpel_y = scaled_mv.row & SUBPEL_MASK;
    pre += (scaled_mv.row >> SUBPEL_BITS) * pre_buf->stride +
           (scaled_mv.col >> SUBPEL_BITS);

    inter_predictor(pre, pre_buf->stride, dst, dst_buf->stride, subpel_x,
                    subpel_y, sf, w, h, @ref, kernel, xs, ys);
  }
}

    private static void build_inter_predictors_for_planes(MACROBLOCKD* xd, BLOCK_SIZE bsize, int mi_row, int mi_col, int plane_from, int plane_to)
    {
  int plane;
  int mi_x = mi_col * MI_SIZE;
  int mi_y = mi_row * MI_SIZE;
  for (plane = plane_from; plane <= plane_to; ++plane) {
    BLOCK_SIZE plane_bsize = get_plane_block_size(bsize, addr(ref xd->plane[plane]));
    int num_4x4_w = num_4x4_blocks_wide_lookup[plane_bsize];
    int num_4x4_h = num_4x4_blocks_high_lookup[plane_bsize];
    int bw = 4 * num_4x4_w;
    int bh = 4 * num_4x4_h;

    if (xd->mi[0]->sb_type < BLOCK_8X8) {
      int i = 0; int x; int y;
      Debug.Assert(bsize == BLOCK_8X8);
      for (y = 0; y < num_4x4_h; ++y)
        for (x = 0; x < num_4x4_w; ++x)
          build_inter_predictors(xd, plane, i++, bw, bh, 4 * x, 4 * y, 4, 4,
                                 mi_x, mi_y);
    } else {
      build_inter_predictors(xd, plane, 0, bw, bh, 0, 0, bw, bh, mi_x, mi_y);
    }
  }
}

    internal static void vp9_build_inter_predictors_sby(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  build_inter_predictors_for_planes(xd, bsize, mi_row, mi_col, 0, 0);
}

    internal static void vp9_build_inter_predictors_sbp(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE bsize, int plane)
    {
  build_inter_predictors_for_planes(xd, bsize, mi_row, mi_col, plane, plane);
}

    internal static void vp9_build_inter_predictors_sbuv(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  build_inter_predictors_for_planes(xd, bsize, mi_row, mi_col, 1,
                                    MAX_MB_PLANE - 1);
}

    internal static void vp9_build_inter_predictors_sb(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  build_inter_predictors_for_planes(xd, bsize, mi_row, mi_col, 0,
                                    MAX_MB_PLANE - 1);
}

    internal static void vp9_setup_dst_planes(macroblockd_plane* planes, YV12_BUFFER_CONFIG* src, int mi_row, int mi_col)
    {
  uint8_t** buffers = stackalloc uint8_t*[3] { src->y_buffer, src->u_buffer, src->v_buffer };
  int* strides = stackalloc int[3] { src->y_stride, src->uv_stride, src->uv_stride };
  int i;

  for (i = 0; i < MAX_MB_PLANE; ++i) {
    macroblockd_plane* pd = &planes[i];
    setup_pred_plane(&pd->dst, buffers[i], strides[i], mi_row, mi_col, null,
                     pd->subsampling_x, pd->subsampling_y);
  }
}

    internal static void vp9_setup_pre_planes(MACROBLOCKD* xd, int idx, YV12_BUFFER_CONFIG* src, int mi_row, int mi_col, scale_factors* sf)
    {
  if (src != null) {
    int i;
    uint8_t** buffers = stackalloc uint8_t*[3] { src->y_buffer, src->u_buffer, src->v_buffer };
    int* strides = stackalloc int[3] { src->y_stride, src->uv_stride, src->uv_stride };
    for (i = 0; i < MAX_MB_PLANE; ++i) {
      macroblockd_plane* pd = addr(ref xd->plane[i]);
      setup_pred_plane(addr(ref pd->pre[idx]), buffers[i], strides[i], mi_row, mi_col,
                       sf, pd->subsampling_x, pd->subsampling_y);
    }
  }
}
}
