//-----------------------------------------------------------------------------
// Filename: vp9_reconintra.cs
//
// Description: Port of:
//  - vp9/common/vp9_reconintra.h
//  - vp9/common/vp9_reconintra.c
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

internal static unsafe partial class vp9_reconintra
{
    // ---- vp9_reconintra.h ----

    // ---- vp9_reconintra.c ----

    internal static readonly TX_TYPE* intra_mode_to_tx_type_lookup = Tab.I32(
        DCT_DCT, ADST_DCT, DCT_ADST, DCT_DCT, ADST_ADST, ADST_DCT, DCT_ADST, DCT_ADST, ADST_DCT, ADST_ADST);

    // enum (anonymous)
    internal const int NEED_LEFT = 1<<1;
    internal const int NEED_ABOVE = 1<<2;
    internal const int NEED_ABOVERIGHT = 1<<3;

    private static readonly uint8_t* extend_modes = Tab.U8(
        NEED_ABOVE|NEED_LEFT, NEED_ABOVE, NEED_LEFT, NEED_ABOVERIGHT, NEED_LEFT|NEED_ABOVE, NEED_LEFT|NEED_ABOVE, NEED_LEFT|NEED_ABOVE, NEED_LEFT, NEED_ABOVERIGHT, NEED_LEFT|NEED_ABOVE);

    // intra_pred_fn pred[INTRA_MODES][TX_SIZES], dc_pred[2][2][TX_SIZES] (stored as nint).
    private static readonly A4<nint>* pred = Tab.Zeroed<A4<nint>>(10);
    private static readonly A2<A4<nint>>* dc_pred = Tab.Zeroed<A2<A4<nint>>>(2);

    private static void vp9_init_intra_predictors_internal()
    {

  pred[V_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_v_predictor_4x4_simd);     
  pred[V_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_v_predictor_8x8_simd);     
  pred[V_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_v_predictor_16x16_simd); 
  pred[V_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_v_predictor_32x32_simd);
  pred[H_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_h_predictor_4x4_simd);     
  pred[H_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_h_predictor_8x8_simd);     
  pred[H_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_h_predictor_16x16_simd); 
  pred[H_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_h_predictor_32x32_simd);
  pred[D207_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_d207_predictor_4x4_c);     
  pred[D207_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_d207_predictor_8x8_c);     
  pred[D207_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_d207_predictor_16x16_c); 
  pred[D207_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_d207_predictor_32x32_c);
  pred[D45_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_d45_predictor_4x4_c);     
  pred[D45_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_d45_predictor_8x8_c);     
  pred[D45_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_d45_predictor_16x16_c); 
  pred[D45_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_d45_predictor_32x32_c);
  pred[D63_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_d63_predictor_4x4_c);     
  pred[D63_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_d63_predictor_8x8_c);     
  pred[D63_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_d63_predictor_16x16_c); 
  pred[D63_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_d63_predictor_32x32_c);
  pred[D117_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_d117_predictor_4x4_c);     
  pred[D117_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_d117_predictor_8x8_c);     
  pred[D117_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_d117_predictor_16x16_c); 
  pred[D117_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_d117_predictor_32x32_c);
  pred[D135_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_d135_predictor_4x4_c);     
  pred[D135_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_d135_predictor_8x8_c);     
  pred[D135_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_d135_predictor_16x16_c); 
  pred[D135_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_d135_predictor_32x32_c);
  pred[D153_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_d153_predictor_4x4_c);     
  pred[D153_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_d153_predictor_8x8_c);     
  pred[D153_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_d153_predictor_16x16_c); 
  pred[D153_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_d153_predictor_32x32_c);
  pred[TM_PRED][TX_4X4] = (nint)(intra_pred_fn)(&vpx_tm_predictor_4x4_simd);     
  pred[TM_PRED][TX_8X8] = (nint)(intra_pred_fn)(&vpx_tm_predictor_8x8_simd);     
  pred[TM_PRED][TX_16X16] = (nint)(intra_pred_fn)(&vpx_tm_predictor_16x16_simd); 
  pred[TM_PRED][TX_32X32] = (nint)(intra_pred_fn)(&vpx_tm_predictor_32x32_simd);

  dc_pred[0][0][TX_4X4] = (nint)(intra_pred_fn)(&vpx_dc_128_predictor_4x4_simd);     
  dc_pred[0][0][TX_8X8] = (nint)(intra_pred_fn)(&vpx_dc_128_predictor_8x8_simd);     
  dc_pred[0][0][TX_16X16] = (nint)(intra_pred_fn)(&vpx_dc_128_predictor_16x16_simd); 
  dc_pred[0][0][TX_32X32] = (nint)(intra_pred_fn)(&vpx_dc_128_predictor_32x32_simd);
  dc_pred[0][1][TX_4X4] = (nint)(intra_pred_fn)(&vpx_dc_top_predictor_4x4_simd);     
  dc_pred[0][1][TX_8X8] = (nint)(intra_pred_fn)(&vpx_dc_top_predictor_8x8_simd);     
  dc_pred[0][1][TX_16X16] = (nint)(intra_pred_fn)(&vpx_dc_top_predictor_16x16_simd); 
  dc_pred[0][1][TX_32X32] = (nint)(intra_pred_fn)(&vpx_dc_top_predictor_32x32_simd);
  dc_pred[1][0][TX_4X4] = (nint)(intra_pred_fn)(&vpx_dc_left_predictor_4x4_simd);     
  dc_pred[1][0][TX_8X8] = (nint)(intra_pred_fn)(&vpx_dc_left_predictor_8x8_simd);     
  dc_pred[1][0][TX_16X16] = (nint)(intra_pred_fn)(&vpx_dc_left_predictor_16x16_simd); 
  dc_pred[1][0][TX_32X32] = (nint)(intra_pred_fn)(&vpx_dc_left_predictor_32x32_simd);
  dc_pred[1][1][TX_4X4] = (nint)(intra_pred_fn)(&vpx_dc_predictor_4x4_simd);     
  dc_pred[1][1][TX_8X8] = (nint)(intra_pred_fn)(&vpx_dc_predictor_8x8_simd);     
  dc_pred[1][1][TX_16X16] = (nint)(intra_pred_fn)(&vpx_dc_predictor_16x16_simd); 
  dc_pred[1][1][TX_32X32] = (nint)(intra_pred_fn)(&vpx_dc_predictor_32x32_simd);

}

    private static void build_intra_predictors(MACROBLOCKD* xd, uint8_t* @ref, int ref_stride, uint8_t* dst, int dst_stride, PREDICTION_MODE mode, TX_SIZE tx_size, int up_available, int left_available, int right_available, int x, int y, int plane)
    {
  int i;
  uint8_t* left_col = stackalloc uint8_t[32];
  uint8_t* above_data = stackalloc uint8_t[64+16];
  uint8_t* above_row = above_data + 16;
  uint8_t* const_above_row = above_row;
  int bs = 4 << tx_size;
  int frame_width; int frame_height;
  int x0; int y0;
  macroblockd_plane* pd = addr(ref xd->plane[plane]);

  // 127 127 127 .. 127 127 127 127 127 127
  // 129  A   B  ..  Y   Z
  // 129  C   D  ..  W   X
  // 129  E   F  ..  U   V
  // 129  G   H  ..  S   T   T   T   T   T
  // ..

  // Get current frame pointer, width and height.
  if (plane == 0) {
    frame_width = xd->cur_buf->y_width;
    frame_height = xd->cur_buf->y_height;
  } else {
    frame_width = xd->cur_buf->uv_width;
    frame_height = xd->cur_buf->uv_height;
  }

  // Get block position in current frame.
  x0 = (-xd->mb_to_left_edge >> (3 + pd->subsampling_x)) + x;
  y0 = (-xd->mb_to_top_edge >> (3 + pd->subsampling_y)) + y;

  // NEED_LEFT
  if ((extend_modes[mode] & NEED_LEFT) != 0) {
    if (left_available != 0) {
      if (xd->mb_to_bottom_edge < 0) {
        /* slower path if the block needs border extension */
        if (y0 + bs <= frame_height) {
          for (i = 0; i < bs; ++i) left_col[i] = @ref[i * ref_stride - 1];
        } else {
          int extend_bottom = frame_height - y0;
          for (i = 0; i < extend_bottom; ++i)
            left_col[i] = @ref[i * ref_stride - 1];
          for (; i < bs; ++i)
            left_col[i] = @ref[(extend_bottom - 1) * ref_stride - 1];
        }
      } else {
        /* faster path if the block does not need extension */
        for (i = 0; i < bs; ++i) left_col[i] = @ref[i * ref_stride - 1];
      }
    } else {
      memset(left_col, 129, bs);
    }
  }

  // NEED_ABOVE
  if ((extend_modes[mode] & NEED_ABOVE) != 0) {
    if (up_available != 0) {
      uint8_t* above_ref = @ref - ref_stride;
      if (xd->mb_to_right_edge < 0) {
        /* slower path if the block needs border extension */
        if (x0 + bs <= frame_width) {
          memcpy(above_row, above_ref, bs);
        } else if (x0 <= frame_width) {
          int r = frame_width - x0;
          memcpy(above_row, above_ref, r);
          memset(above_row + r, above_row[r - 1], x0 + bs - frame_width);
        }
      } else {
        /* faster path if the block does not need extension */
        if (bs == 4 && (right_available != 0) && (left_available != 0)) {
          const_above_row = above_ref;
        } else {
          memcpy(above_row, above_ref, bs);
        }
      }
      above_row[-1] = (byte)((left_available != 0) ? above_ref[-1] : 129);
    } else {
      memset(above_row, 127, bs);
      above_row[-1] = 127;
    }
  }

  // NEED_ABOVERIGHT
  if ((extend_modes[mode] & NEED_ABOVERIGHT) != 0) {
    if (up_available != 0) {
      uint8_t* above_ref = @ref - ref_stride;
      if (xd->mb_to_right_edge < 0) {
        /* slower path if the block needs border extension */
        if (x0 + 2 * bs <= frame_width) {
          if ((right_available != 0) && bs == 4) {
            memcpy(above_row, above_ref, 2 * bs);
          } else {
            memcpy(above_row, above_ref, bs);
            memset(above_row + bs, above_row[bs - 1], bs);
          }
        } else if (x0 + bs <= frame_width) {
          int r = frame_width - x0;
          if ((right_available != 0) && bs == 4) {
            memcpy(above_row, above_ref, r);
            memset(above_row + r, above_row[r - 1], x0 + 2 * bs - frame_width);
          } else {
            memcpy(above_row, above_ref, bs);
            memset(above_row + bs, above_row[bs - 1], bs);
          }
        } else if (x0 <= frame_width) {
          int r = frame_width - x0;
          memcpy(above_row, above_ref, r);
          memset(above_row + r, above_row[r - 1], x0 + 2 * bs - frame_width);
        }
      } else {
        /* faster path if the block does not need extension */
        if (bs == 4 && (right_available != 0) && (left_available != 0)) {
          const_above_row = above_ref;
        } else {
          memcpy(above_row, above_ref, bs);
          if (bs == 4 && (right_available != 0))
            memcpy(above_row + bs, above_ref + bs, bs);
          else
            memset(above_row + bs, above_row[bs - 1], bs);
        }
      }
      above_row[-1] = (byte)((left_available != 0) ? above_ref[-1] : 129);
    } else {
      memset(above_row, 127, bs * 2);
      above_row[-1] = 127;
    }
  }

  // predict
  if (mode == DC_PRED) {
    ((intra_pred_fn)dc_pred[left_available][up_available][tx_size])(dst, dst_stride,
                                                   const_above_row, left_col);
  } else {
    ((intra_pred_fn)pred[mode][tx_size])(dst, dst_stride, const_above_row, left_col);
  }
}

    internal static void vp9_predict_intra_block(MACROBLOCKD* xd, int bwl_in, TX_SIZE tx_size, PREDICTION_MODE mode, uint8_t* @ref, int ref_stride, uint8_t* dst, int dst_stride, int aoff, int loff, int plane)
    {
  int bw = (1 << bwl_in);
  int txw = (1 << tx_size);
  int have_top = (((loff != 0) || (xd->above_mi != null)) ? 1 : 0);
  int have_left = (((aoff != 0) || (xd->left_mi != null)) ? 1 : 0);
  int have_right = (((aoff + txw) < bw) ? 1 : 0);
  int x = aoff * 4;
  int y = loff * 4;

  build_intra_predictors(xd, @ref, ref_stride, dst, dst_stride, mode, tx_size,
                         have_top, have_left, have_right, x, y, plane);
}

    internal static void vp9_init_intra_predictors()
    {
  once(&vp9_init_intra_predictors_internal);
}
}
