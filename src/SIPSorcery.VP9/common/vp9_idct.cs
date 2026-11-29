//-----------------------------------------------------------------------------
// Filename: vp9_idct.cs
//
// Description: Port of:
//  - vp9/common/vp9_idct.h
//  - vp9/common/vp9_idct.c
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

internal static unsafe partial class vp9_idct
{
    // ---- vp9_idct.h ----


    // ---- vp9_idct.c ----

    internal static void vp9_iht4x4_16_add_c(tran_low_t* input, uint8_t* dest, int stride, int tx_type)
    {
  transform_2d* IHT_4 = stackalloc transform_2d[4]; IHT_4[0].cols = &idct4_c; IHT_4[0].rows = &idct4_c; IHT_4[1].cols = &iadst4_c; IHT_4[1].rows = &idct4_c; IHT_4[2].cols = &idct4_c; IHT_4[2].rows = &iadst4_c; IHT_4[3].cols = &iadst4_c; IHT_4[3].rows = &iadst4_c;

  int i; int j;
  tran_low_t* @out = stackalloc tran_low_t[4*4];
  tran_low_t* outptr = @out;
  tran_low_t* temp_in = stackalloc tran_low_t[4]; tran_low_t* temp_out = stackalloc tran_low_t[4];

  // inverse transform row vectors
  for (i = 0; i < 4; ++i) {
    IHT_4[tx_type].rows(input, outptr);
    input += 4;
    outptr += 4;
  }

  // inverse transform column vectors
  for (i = 0; i < 4; ++i) {
    for (j = 0; j < 4; ++j) temp_in[j] = @out[j * 4 + i];
    IHT_4[tx_type].cols(temp_in, temp_out);
    for (j = 0; j < 4; ++j) {
      dest[j * stride + i] = clip_pixel_add(dest[j * stride + i],
                                            ROUND_POWER_OF_TWO(temp_out[j], 4));
    }
  }
}

    private static readonly transform_2d* IHT_8 = Tab.Make<transform_2d, nint>(
        (nint)(delegate*<short*, short*, void>)&idct8_c, (nint)(delegate*<short*, short*, void>)&idct8_c, (nint)(delegate*<short*, short*, void>)&iadst8_c, (nint)(delegate*<short*, short*, void>)&idct8_c, (nint)(delegate*<short*, short*, void>)&idct8_c, (nint)(delegate*<short*, short*, void>)&iadst8_c, (nint)(delegate*<short*, short*, void>)&iadst8_c, (nint)(delegate*<short*, short*, void>)&iadst8_c);

    internal static void vp9_iht8x8_64_add_c(tran_low_t* input, uint8_t* dest, int stride, int tx_type)
    {
  int i; int j;
  tran_low_t* @out = stackalloc tran_low_t[8*8];
  tran_low_t* outptr = @out;
  tran_low_t* temp_in = stackalloc tran_low_t[8]; tran_low_t* temp_out = stackalloc tran_low_t[8];
  transform_2d ht = IHT_8[tx_type];

  // inverse transform row vectors
  for (i = 0; i < 8; ++i) {
    ht.rows(input, outptr);
    input += 8;
    outptr += 8;
  }

  // inverse transform column vectors
  for (i = 0; i < 8; ++i) {
    for (j = 0; j < 8; ++j) temp_in[j] = @out[j * 8 + i];
    ht.cols(temp_in, temp_out);
    for (j = 0; j < 8; ++j) {
      dest[j * stride + i] = clip_pixel_add(dest[j * stride + i],
                                            ROUND_POWER_OF_TWO(temp_out[j], 5));
    }
  }
}

    private static readonly transform_2d* IHT_16 = Tab.Make<transform_2d, nint>(
        (nint)(delegate*<short*, short*, void>)&idct16_c, (nint)(delegate*<short*, short*, void>)&idct16_c, (nint)(delegate*<short*, short*, void>)&iadst16_c, (nint)(delegate*<short*, short*, void>)&idct16_c, (nint)(delegate*<short*, short*, void>)&idct16_c, (nint)(delegate*<short*, short*, void>)&iadst16_c, (nint)(delegate*<short*, short*, void>)&iadst16_c, (nint)(delegate*<short*, short*, void>)&iadst16_c);

    internal static void vp9_iht16x16_256_add_c(tran_low_t* input, uint8_t* dest, int stride, int tx_type)
    {
  int i; int j;
  tran_low_t* @out = stackalloc tran_low_t[16*16];
  tran_low_t* outptr = @out;
  tran_low_t* temp_in = stackalloc tran_low_t[16]; tran_low_t* temp_out = stackalloc tran_low_t[16];
  transform_2d ht = IHT_16[tx_type];

  // Rows
  for (i = 0; i < 16; ++i) {
    ht.rows(input, outptr);
    input += 16;
    outptr += 16;
  }

  // Columns
  for (i = 0; i < 16; ++i) {
    for (j = 0; j < 16; ++j) temp_in[j] = @out[j * 16 + i];
    ht.cols(temp_in, temp_out);
    for (j = 0; j < 16; ++j) {
      dest[j * stride + i] = clip_pixel_add(dest[j * stride + i],
                                            ROUND_POWER_OF_TWO(temp_out[j], 6));
    }
  }
}

    // idct
    internal static void vp9_idct4x4_add(tran_low_t* input, uint8_t* dest, int stride, int eob)
    {
  if (eob > 1)
    vpx_idct4x4_16_add_simd(input, dest, stride);
  else
    vpx_idct4x4_1_add_simd(input, dest, stride);
}

    internal static void vp9_iwht4x4_add(tran_low_t* input, uint8_t* dest, int stride, int eob)
    {
  if (eob > 1)
    vpx_iwht4x4_16_add_c(input, dest, stride);
  else
    vpx_iwht4x4_1_add_c(input, dest, stride);
}

    internal static void vp9_idct8x8_add(tran_low_t* input, uint8_t* dest, int stride, int eob)
    {
  // If dc is 1, then input[0] is the reconstructed value, do not need
  // dequantization. Also, when dc is 1, dc is counted in eobs, namely eobs >=1.

  // The calculation can be simplified if there are not many non-zero dct
  // coefficients. Use eobs to decide what to do.
  if (eob == 1)
    // DC only DCT coefficient
    vpx_idct8x8_1_add_simd(input, dest, stride);
  else if (eob <= 12)
    vpx_idct8x8_12_add_simd(input, dest, stride);
  else
    vpx_idct8x8_64_add_simd(input, dest, stride);
}

    internal static void vp9_idct16x16_add(tran_low_t* input, uint8_t* dest, int stride, int eob)
    {
  // assert(((intptr_t)input) % 32 == 0): the C# structs do not reproduce
  // DECLARE_ALIGNED (only SIMD kernels need it), so not checked here.
  /* The calculation can be simplified if there are not many non-zero dct
   * coefficients. Use eobs to separate different cases. */
  if (eob == 1) /* DC only DCT coefficient. */
    vpx_idct16x16_1_add_c(input, dest, stride);
  else if (eob <= 10)
    vpx_idct16x16_10_add_c(input, dest, stride);
  else if (eob <= 38)
    vpx_idct16x16_38_add_c(input, dest, stride);
  else
    vpx_idct16x16_256_add_c(input, dest, stride);
}

    internal static void vp9_idct32x32_add(tran_low_t* input, uint8_t* dest, int stride, int eob)
    {
  // assert(((intptr_t)input) % 32 == 0): the C# structs do not reproduce
  // DECLARE_ALIGNED (only SIMD kernels need it), so not checked here.
  if (eob == 1)
    vpx_idct32x32_1_add_c(input, dest, stride);
  else if (eob <= 34)
    // non-zero coeff only in upper-left 8x8
    vpx_idct32x32_34_add_c(input, dest, stride);
  else if (eob <= 135)
    // non-zero coeff only in upper-left 16x16
    vpx_idct32x32_135_add_c(input, dest, stride);
  else
    vpx_idct32x32_1024_add_c(input, dest, stride);
}

    // iht
    internal static void vp9_iht4x4_add(TX_TYPE tx_type, tran_low_t* input, uint8_t* dest, int stride, int eob)
    {
  if (tx_type == DCT_DCT)
    vp9_idct4x4_add(input, dest, stride, eob);
  else
    vp9_iht4x4_16_add_c(input, dest, stride, tx_type);
}

    internal static void vp9_iht8x8_add(TX_TYPE tx_type, tran_low_t* input, uint8_t* dest, int stride, int eob)
    {
  if (tx_type == DCT_DCT) {
    vp9_idct8x8_add(input, dest, stride, eob);
  } else {
    vp9_iht8x8_64_add_c(input, dest, stride, tx_type);
  }
}

    internal static void vp9_iht16x16_add(TX_TYPE tx_type, tran_low_t* input, uint8_t* dest, int stride, int eob)
    {
  if (tx_type == DCT_DCT) {
    vp9_idct16x16_add(input, dest, stride, eob);
  } else {
    vp9_iht16x16_256_add_c(input, dest, stride, tx_type);
  }
}

}

internal unsafe struct transform_2d
{
    public transform_1d cols;
    public transform_1d rows;
}
