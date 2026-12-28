//-----------------------------------------------------------------------------
// Filename: reconintra.cs
//
// Description: Port of:
//  - vp8/common/reconintra.h
//  - vp8/common/reconintra.c
// libvpx commit d1186e5b1.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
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

namespace SIPSorcery.VP8;

internal static unsafe partial class reconintra
{
    // ---- reconintra.h ----

    // ---- reconintra.c ----

    // enum (anonymous)
    internal const int SIZE_16 = 0;
    internal const int SIZE_8 = 1;
    internal const int NUM_SIZES = 2;

    // intra_pred_fn pred[4][NUM_SIZES], dc_pred[2][2][NUM_SIZES] (stored as nint).
    private static readonly A2<nint>* pred = Tab.Zeroed<A2<nint>>(4);
    private static readonly A2<A2<nint>>* dc_pred = Tab.Zeroed<A2<A2<nint>>>(2);

    private static void vp8_init_intra_predictors_internal()
    {

  pred[V_PRED][SIZE_16] = (nint)(intra_pred_fn)(&vpx_v_predictor_16x16_simd);        
  pred[H_PRED][SIZE_16] = (nint)(intra_pred_fn)(&vpx_h_predictor_16x16_simd);        
  pred[TM_PRED][SIZE_16] = (nint)(intra_pred_fn)(&vpx_tm_predictor_16x16_simd);      
                                                                
  dc_pred[0][0][SIZE_16] = (nint)(intra_pred_fn)(&vpx_dc_128_predictor_16x16_simd);  
  dc_pred[0][1][SIZE_16] = (nint)(intra_pred_fn)(&vpx_dc_top_predictor_16x16_simd);  
  dc_pred[1][0][SIZE_16] = (nint)(intra_pred_fn)(&vpx_dc_left_predictor_16x16_simd); 
  dc_pred[1][1][SIZE_16] = (nint)(intra_pred_fn)(&vpx_dc_predictor_16x16_simd);
  pred[V_PRED][SIZE_8] = (nint)(intra_pred_fn)(&vpx_v_predictor_8x8_simd);        
  pred[H_PRED][SIZE_8] = (nint)(intra_pred_fn)(&vpx_h_predictor_8x8_simd);        
  pred[TM_PRED][SIZE_8] = (nint)(intra_pred_fn)(&vpx_tm_predictor_8x8_simd);      
                                                                
  dc_pred[0][0][SIZE_8] = (nint)(intra_pred_fn)(&vpx_dc_128_predictor_8x8_simd);  
  dc_pred[0][1][SIZE_8] = (nint)(intra_pred_fn)(&vpx_dc_top_predictor_8x8_simd);  
  dc_pred[1][0][SIZE_8] = (nint)(intra_pred_fn)(&vpx_dc_left_predictor_8x8_simd); 
  dc_pred[1][1][SIZE_8] = (nint)(intra_pred_fn)(&vpx_dc_predictor_8x8_simd);
  vp8_init_intra4x4_predictors_internal();
}

    internal static void vp8_build_intra_predictors_mby_s(MACROBLOCKD* x, byte* yabove_row, byte* yleft, int left_stride, byte* ypred_ptr, int y_stride)
    {
  MB_PREDICTION_MODE mode = x->mode_info_context->mbmi.mode;
  uint8_t* yleft_col = stackalloc uint8_t[16];
  int i;
  intra_pred_fn fn;

  for (i = 0; i < 16; ++i) {
    yleft_col[i] = yleft[i * left_stride];
  }

  if (mode == DC_PRED) {
    fn = (intra_pred_fn)dc_pred[x->left_available][x->up_available][SIZE_16];
  } else {
    fn = (intra_pred_fn)pred[mode][SIZE_16];
  }

  fn(ypred_ptr, y_stride, yabove_row, yleft_col);
}

    internal static void vp8_build_intra_predictors_mbuv_s(MACROBLOCKD* x, byte* uabove_row, byte* vabove_row, byte* uleft, byte* vleft, int left_stride, byte* upred_ptr, byte* vpred_ptr, int pred_stride)
    {
  MB_PREDICTION_MODE uvmode = x->mode_info_context->mbmi.uv_mode;
  byte* uleft_col = stackalloc byte[8];
  byte* vleft_col = stackalloc byte[8];
  int i;
  intra_pred_fn fn;

  for (i = 0; i < 8; ++i) {
    uleft_col[i] = uleft[i * left_stride];
    vleft_col[i] = vleft[i * left_stride];
  }

  if (uvmode == DC_PRED) {
    fn = (intra_pred_fn)dc_pred[x->left_available][x->up_available][SIZE_8];
  } else {
    fn = (intra_pred_fn)pred[uvmode][SIZE_8];
  }

  fn(upred_ptr, pred_stride, uabove_row, uleft_col);
  fn(vpred_ptr, pred_stride, vabove_row, vleft_col);
}

    internal static void vp8_init_intra_predictors()
    {
  once(&vp8_init_intra_predictors_internal);
}
}
