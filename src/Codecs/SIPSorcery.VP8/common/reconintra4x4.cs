//-----------------------------------------------------------------------------
// Filename: reconintra4x4.cs
//
// Description: Port of:
//  - vp8/common/reconintra4x4.h
//  - vp8/common/reconintra4x4.c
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

internal static unsafe partial class reconintra4x4
{
    // ---- reconintra4x4.h ----

    internal static void intra_prediction_down_copy(MACROBLOCKD* xd, byte* above_right_src)
    {
  int dst_stride = xd->dst.y_stride;
  byte* above_right_dst = xd->dst.y_buffer - dst_stride + 16;

  uint* src_ptr = (uint *)above_right_src;
  uint* dst_ptr0 = (uint *)(above_right_dst + 4 * dst_stride);
  uint* dst_ptr1 = (uint *)(above_right_dst + 8 * dst_stride);
  uint* dst_ptr2 = (uint *)(above_right_dst + 12 * dst_stride);

  *dst_ptr0 = *src_ptr;
  *dst_ptr1 = *src_ptr;
  *dst_ptr2 = *src_ptr;
}

    // ---- reconintra4x4.c ----

    private static readonly nint* pred = Tab.Zeroed<nint>(10);   // intra_pred_fn pred[10] (stored as nint)

    internal static void vp8_init_intra4x4_predictors_internal()
    {
  pred[B_DC_PRED] = (nint)(intra_pred_fn)(&vpx_dc_predictor_4x4_simd);
  pred[B_TM_PRED] = (nint)(intra_pred_fn)(&vpx_tm_predictor_4x4_simd);
  pred[B_VE_PRED] = (nint)(intra_pred_fn)(&vpx_ve_predictor_4x4_c);
  pred[B_HE_PRED] = (nint)(intra_pred_fn)(&vpx_he_predictor_4x4_c);
  pred[B_LD_PRED] = (nint)(intra_pred_fn)(&vpx_d45e_predictor_4x4_c);
  pred[B_RD_PRED] = (nint)(intra_pred_fn)(&vpx_d135_predictor_4x4_c);
  pred[B_VR_PRED] = (nint)(intra_pred_fn)(&vpx_d117_predictor_4x4_c);
  pred[B_VL_PRED] = (nint)(intra_pred_fn)(&vpx_d63e_predictor_4x4_c);
  pred[B_HD_PRED] = (nint)(intra_pred_fn)(&vpx_d153_predictor_4x4_c);
  pred[B_HU_PRED] = (nint)(intra_pred_fn)(&vpx_d207_predictor_4x4_c);
}

    internal static void vp8_intra4x4_predict(byte* above, byte* yleft, int left_stride, B_PREDICTION_MODE b_mode, byte* dst, int dst_stride, byte top_left)
    {
/* Power PC implementation uses "vec_vsx_ld" to read 16 bytes from
   Above (aka, Aboveb + 4). Play it safe by reserving enough stack
   space here. Similary for "Left". */
  byte* Aboveb = stackalloc byte[12];
  byte* Above = Aboveb + 4;
  byte* Left = stackalloc byte[4];

  Left[0] = yleft[0];
  Left[1] = yleft[left_stride];
  Left[2] = yleft[2 * left_stride];
  Left[3] = yleft[3 * left_stride];
  memcpy(Above, above, 8);
  Above[-1] = top_left;

  ((intra_pred_fn)pred[b_mode])(dst, dst_stride, Above, Left);
}
}
