//-----------------------------------------------------------------------------
// Filename: quantize.cs
//
// Description: Port of:
//  - vpx_dsp/quantize.h
//  - vpx_dsp/quantize.c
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
 *  Copyright (c) 2015 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class quantize_dsp
{
    // ---- quantize.h ----

    // ---- quantize.c ----

    internal static void vpx_quantize_dc(tran_low_t* coeff_ptr, int n_coeffs, int16_t* round_ptr, int16_t quant, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t dequant, uint16_t* eob_ptr)
    {
  int rc = 0;
  int coeff = coeff_ptr[rc];
  int coeff_sign = (coeff >> 31);
  int abs_coeff = (coeff ^ coeff_sign) - coeff_sign;
  int tmp; int eob = -1;

  memset(qcoeff_ptr, 0, n_coeffs * sizeof(tran_low_t));
  memset(dqcoeff_ptr, 0, n_coeffs * sizeof(tran_low_t));

  tmp = clamp(abs_coeff + round_ptr[((rc != 0) ? 1 : 0)], INT16_MIN, INT16_MAX);
  tmp = (tmp * quant) >> 16;
  qcoeff_ptr[rc] = (short)((tmp ^ coeff_sign) - coeff_sign);
  dqcoeff_ptr[rc] = (short)(qcoeff_ptr[rc] * dequant);
  if (tmp != 0) eob = 0;

  *eob_ptr = (ushort)(eob + 1);
}

    internal static void vpx_quantize_dc_32x32(tran_low_t* coeff_ptr, int16_t* round_ptr, int16_t quant, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t dequant, uint16_t* eob_ptr)
    {
  int n_coeffs = 1024;
  int rc = 0;
  int coeff = coeff_ptr[rc];
  int coeff_sign = (coeff >> 31);
  int abs_coeff = (coeff ^ coeff_sign) - coeff_sign;
  int tmp; int eob = -1;

  memset(qcoeff_ptr, 0, n_coeffs * sizeof(tran_low_t));
  memset(dqcoeff_ptr, 0, n_coeffs * sizeof(tran_low_t));

  tmp = clamp(abs_coeff + ROUND_POWER_OF_TWO(round_ptr[((rc != 0) ? 1 : 0)], 1), INT16_MIN,
              INT16_MAX);
  tmp = (tmp * quant) >> 15;
  qcoeff_ptr[rc] = (short)((tmp ^ coeff_sign) - coeff_sign);
  dqcoeff_ptr[rc] = (short)(qcoeff_ptr[rc] * dequant / 2);
  if (tmp != 0) eob = 0;

  *eob_ptr = (ushort)(eob + 1);
}

    internal static void vpx_quantize_b_c(tran_low_t* coeff_ptr, intptr_t n_coeffs, macroblock_plane* mb_plane, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t* dequant_ptr, uint16_t* eob_ptr, ScanOrder* scan_order)
    {
  int i; int non_zero_count = (int)n_coeffs; int eob = -1;
  int* zbins = stackalloc int[2] { mb_plane->zbin[0], mb_plane->zbin[1] };
  int* nzbins = stackalloc int[2] { zbins[0]*-1, zbins[1]*-1 };
  int16_t* round_ptr = mb_plane->round;
  int16_t* quant_ptr = mb_plane->quant;
  int16_t* quant_shift_ptr = mb_plane->quant_shift;
  int16_t* scan = scan_order->scan;

  memset(qcoeff_ptr, 0, n_coeffs * sizeof(tran_low_t));
  memset(dqcoeff_ptr, 0, n_coeffs * sizeof(tran_low_t));

  // Pre-scan pass
  for (i = (int)n_coeffs - 1; i >= 0; i--) {
    int rc = scan[i];
    int coeff = coeff_ptr[rc];

    if (coeff < zbins[((rc != 0) ? 1 : 0)] && coeff > nzbins[((rc != 0) ? 1 : 0)])
      non_zero_count--;
    else
      break;
  }

  // Quantization pass: All coefficients with index >= zero_flag are
  // skippable. Note: zero_flag can be zero.
  for (i = 0; i < non_zero_count; i++) {
    int rc = scan[i];
    int coeff = coeff_ptr[rc];
    int coeff_sign = (coeff >> 31);
    int abs_coeff = (coeff ^ coeff_sign) - coeff_sign;

    if (abs_coeff >= zbins[((rc != 0) ? 1 : 0)]) {
      int tmp = clamp(abs_coeff + round_ptr[((rc != 0) ? 1 : 0)], INT16_MIN, INT16_MAX);
      tmp = ((((tmp * quant_ptr[((rc != 0) ? 1 : 0)]) >> 16) + tmp) *
             quant_shift_ptr[((rc != 0) ? 1 : 0)]) >>
            16;  // quantization
      qcoeff_ptr[rc] = (short)((tmp ^ coeff_sign) - coeff_sign);
      dqcoeff_ptr[rc] = (tran_low_t)(qcoeff_ptr[rc] * dequant_ptr[((rc != 0) ? 1 : 0)]);

      if (tmp != 0) eob = i;
    }
  }
  *eob_ptr = (ushort)(eob + 1);
}

    internal static void vpx_quantize_b_32x32_c(tran_low_t* coeff_ptr, macroblock_plane* mb_plane, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t* dequant_ptr, uint16_t* eob_ptr, ScanOrder* scan_order)
    {
  int n_coeffs = 32 * 32;
  int* zbins = stackalloc int[2] { ROUND_POWER_OF_TWO(mb_plane->zbin[0],1), ROUND_POWER_OF_TWO(mb_plane->zbin[1],1) };
  int* nzbins = stackalloc int[2] { zbins[0]*-1, zbins[1]*-1 };
  int16_t* round_ptr = mb_plane->round;
  int16_t* quant_ptr = mb_plane->quant;
  int16_t* quant_shift_ptr = mb_plane->quant_shift;
  int16_t* scan = scan_order->scan;

  int idx = 0;
  int* idx_arr = stackalloc int[32*32];
  int i; int eob = -1;

  memset(qcoeff_ptr, 0, n_coeffs * sizeof(tran_low_t));
  memset(dqcoeff_ptr, 0, n_coeffs * sizeof(tran_low_t));

  // Pre-scan pass
  for (i = 0; i < n_coeffs; i++) {
    int rc = scan[i];
    int coeff = coeff_ptr[rc];

    // If the coefficient is out of the base ZBIN range, keep it for
    // quantization.
    if (coeff >= zbins[((rc != 0) ? 1 : 0)] || coeff <= nzbins[((rc != 0) ? 1 : 0)]) idx_arr[idx++] = i;
  }

  // Quantization pass: only process the coefficients selected in
  // pre-scan pass. Note: idx can be zero.
  for (i = 0; i < idx; i++) {
    int rc = scan[idx_arr[i]];
    int coeff = coeff_ptr[rc];
    int coeff_sign = (coeff >> 31);
    int tmp;
    int abs_coeff = (coeff ^ coeff_sign) - coeff_sign;
    abs_coeff += ROUND_POWER_OF_TWO(round_ptr[((rc != 0) ? 1 : 0)], 1);
    abs_coeff = clamp(abs_coeff, INT16_MIN, INT16_MAX);
    tmp = ((((abs_coeff * quant_ptr[((rc != 0) ? 1 : 0)]) >> 16) + abs_coeff) *
           quant_shift_ptr[((rc != 0) ? 1 : 0)]) >>
          15;

    qcoeff_ptr[rc] = (short)((tmp ^ coeff_sign) - coeff_sign);
    dqcoeff_ptr[rc] = (short)(qcoeff_ptr[rc] * dequant_ptr[((rc != 0) ? 1 : 0)] / 2);

    if (tmp != 0) eob = idx_arr[i];
  }
  *eob_ptr = (ushort)(eob + 1);
}

}
