//-----------------------------------------------------------------------------
// Filename: avg.cs
//
// Description: Port of:
//  - vpx_dsp/avg.c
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
 *  Copyright (c) 2014 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class avg
{
    // ---- avg.c ----

    internal static uint vpx_avg_8x8_c(uint8_t* s, int p)
    {
  int i; int j;
  int sum = 0;
  for (i = 0; i < 8; ++i, s += p)
    for (j = 0; j < 8; sum += s[j], ++j) {
    }

  return (uint)((sum + 32) >> 6);
}

    internal static uint vpx_avg_4x4_c(uint8_t* s, int p)
    {
  int i; int j;
  int sum = 0;
  for (i = 0; i < 4; ++i, s += p)
    for (j = 0; j < 4; sum += s[j], ++j) {
    }

  return (uint)((sum + 8) >> 4);
}

    // src_diff: first pass, 9 bit, dynamic range [-255, 255]
    //           second pass, 12 bit, dynamic range [-2040, 2040]
    private static void hadamard_col8(int16_t* src_diff, ptrdiff_t src_stride, int16_t* coeff)
    {
  int16_t b0 = (short)(src_diff[0 * src_stride] + src_diff[1 * src_stride]);
  int16_t b1 = (short)(src_diff[0 * src_stride] - src_diff[1 * src_stride]);
  int16_t b2 = (short)(src_diff[2 * src_stride] + src_diff[3 * src_stride]);
  int16_t b3 = (short)(src_diff[2 * src_stride] - src_diff[3 * src_stride]);
  int16_t b4 = (short)(src_diff[4 * src_stride] + src_diff[5 * src_stride]);
  int16_t b5 = (short)(src_diff[4 * src_stride] - src_diff[5 * src_stride]);
  int16_t b6 = (short)(src_diff[6 * src_stride] + src_diff[7 * src_stride]);
  int16_t b7 = (short)(src_diff[6 * src_stride] - src_diff[7 * src_stride]);

  int16_t c0 = (short)(b0 + b2);
  int16_t c1 = (short)(b1 + b3);
  int16_t c2 = (short)(b0 - b2);
  int16_t c3 = (short)(b1 - b3);
  int16_t c4 = (short)(b4 + b6);
  int16_t c5 = (short)(b5 + b7);
  int16_t c6 = (short)(b4 - b6);
  int16_t c7 = (short)(b5 - b7);

  coeff[0] = (short)(c0 + c4);
  coeff[7] = (short)(c1 + c5);
  coeff[3] = (short)(c2 + c6);
  coeff[4] = (short)(c3 + c7);
  coeff[2] = (short)(c0 - c4);
  coeff[6] = (short)(c1 - c5);
  coeff[1] = (short)(c2 - c6);
  coeff[5] = (short)(c3 - c7);
}

    // The order of the output coeff of the hadamard is not important. For
    // optimization purposes the final transpose may be skipped.
    internal static void vpx_hadamard_8x8_c(int16_t* src_diff, ptrdiff_t src_stride, tran_low_t* coeff)
    {
  int idx;
  int16_t* buffer = stackalloc int16_t[64];
  int16_t* buffer2 = stackalloc int16_t[64];
  int16_t* tmp_buf = &buffer[0];
  for (idx = 0; idx < 8; ++idx) {
    hadamard_col8(src_diff, src_stride, tmp_buf);  // src_diff: 9 bit
                                                   // dynamic range [-255, 255]
    tmp_buf += 8;
    ++src_diff;
  }

  tmp_buf = &buffer[0];
  for (idx = 0; idx < 8; ++idx) {
    hadamard_col8(tmp_buf, 8, buffer2 + 8 * idx);  // tmp_buf: 12 bit
    // dynamic range [-2040, 2040]
    // buffer2: 15 bit
    // dynamic range [-16320, 16320]
    ++tmp_buf;
  }

  for (idx = 0; idx < 64; ++idx) coeff[idx] = (tran_low_t)buffer2[idx];
}

    // In place 16x16 2D Hadamard transform
    internal static void vpx_hadamard_16x16_c(int16_t* src_diff, ptrdiff_t src_stride, tran_low_t* coeff)
    {
  int idx;
  for (idx = 0; idx < 4; ++idx) {
    // src_diff: 9 bit, dynamic range [-255, 255]
    int16_t* src_ptr = src_diff + (idx >> 1) * 8 * src_stride + (idx & 0x01) * 8;
    vpx_hadamard_8x8_c(src_ptr, src_stride, coeff + idx * 64);
  }

  // coeff: 15 bit, dynamic range [-16320, 16320]
  for (idx = 0; idx < 64; ++idx) {
    tran_low_t a0 = coeff[0];
    tran_low_t a1 = coeff[64];
    tran_low_t a2 = coeff[128];
    tran_low_t a3 = coeff[192];

    tran_low_t b0 = (short)((a0 + a1) >> 1);  // (a0 + a1): 16 bit, [-32640, 32640]
    tran_low_t b1 = (short)((a0 - a1) >> 1);  // b0-b3: 15 bit, dynamic range
    tran_low_t b2 = (short)((a2 + a3) >> 1);  // [-16320, 16320]
    tran_low_t b3 = (short)((a2 - a3) >> 1);

    coeff[0] = (short)(b0 + b2);  // 16 bit, [-32640, 32640]
    coeff[64] = (short)(b1 + b3);
    coeff[128] = (short)(b0 - b2);
    coeff[192] = (short)(b1 - b3);

    ++coeff;
  }
}

    internal static void vpx_hadamard_32x32_c(int16_t* src_diff, ptrdiff_t src_stride, tran_low_t* coeff)
    {
  int idx;
  for (idx = 0; idx < 4; ++idx) {
    // src_diff: 9 bit, dynamic range [-255, 255]
    int16_t* src_ptr = src_diff + (idx >> 1) * 16 * src_stride + (idx & 0x01) * 16;
    vpx_hadamard_16x16_c(src_ptr, src_stride, coeff + idx * 256);
  }

  // coeff: 16 bit, dynamic range [-32768, 32767]
  for (idx = 0; idx < 256; ++idx) {
    tran_low_t a0 = coeff[0];
    tran_low_t a1 = coeff[256];
    tran_low_t a2 = coeff[512];
    tran_low_t a3 = coeff[768];

    tran_low_t b0 = (short)((a0 + a1) >> 2);  // (a0 + a1): 17 bit, [-65536, 65535]
    tran_low_t b1 = (short)((a0 - a1) >> 2);  // b0-b3: 15 bit, dynamic range
    tran_low_t b2 = (short)((a2 + a3) >> 2);  // [-16384, 16383]
    tran_low_t b3 = (short)((a2 - a3) >> 2);

    coeff[0] = (short)(b0 + b2);  // 16 bit, [-32768, 32767]
    coeff[256] = (short)(b1 + b3);
    coeff[512] = (short)(b0 - b2);
    coeff[768] = (short)(b1 - b3);

    ++coeff;
  }
}

    // coeff: 16 bits, dynamic range [-32640, 32640].
    // length: value range {16, 64, 256, 1024}.
    internal static int vpx_satd_c(tran_low_t* coeff, int length)
    {
  int i;
  int satd = 0;
  for (i = 0; i < length; ++i) satd += abs(coeff[i]);

  // satd: 26 bits, dynamic range [-32640 * 1024, 32640 * 1024]
  return satd;
}

    // Integer projection onto row vectors.
    // height: value range {16, 32, 64}.
    internal static void vpx_int_pro_row_c(int16_t* hbuf, uint8_t* @ref, int ref_stride, int height)
    {
  int idx;
  int norm_factor = height >> 1;
  Debug.Assert(height >= 2);
  for (idx = 0; idx < 16; ++idx) {
    int i;
    hbuf[idx] = 0;
    // hbuf[idx]: 14 bit, dynamic range [0, 16320].
    for (i = 0; i < height; ++i) hbuf[idx] += @ref[i * ref_stride];
    // hbuf[idx]: 9 bit, dynamic range [0, 510].
    hbuf[idx] = (short)(hbuf[idx] / norm_factor);
    ++@ref;
  }
}

    // width: value range {16, 32, 64}.
    internal static int16_t vpx_int_pro_col_c(uint8_t* @ref, int width)
    {
  int idx;
  int16_t sum = 0;
  // sum: 14 bit, dynamic range [0, 16320]
  for (idx = 0; idx < width; ++idx) sum += @ref[idx];
  return sum;
}

    // ref: [0 - 510]
    // src: [0 - 510]
    // bwl: {2, 3, 4}
    internal static int vpx_vector_var_c(int16_t* @ref, int16_t* src, int bwl)
    {
  int i;
  int width = 4 << bwl;
  int sse = 0; int mean = 0; int var;

  for (i = 0; i < width; ++i) {
    int diff = @ref[i] - src[i];  // diff: dynamic range [-510, 510], 10 bits.
    mean += diff;                // mean: dynamic range 16 bits.
    sse += diff * diff;          // sse:  dynamic range 26 bits.
  }

  // (mean * mean): dynamic range 31 bits.
  var = sse - ((mean * mean) >> (bwl + 2));
  return var;
}

    internal static void vpx_minmax_8x8_c(uint8_t* s, int p, uint8_t* d, int dp, int* min, int* max)
    {
  int i; int j;
  *min = 255;
  *max = 0;
  for (i = 0; i < 8; ++i, s += p, d += dp) {
    for (j = 0; j < 8; ++j) {
      int diff = abs(s[j] - d[j]);
      *min = diff < *min ? diff : *min;
      *max = diff > *max ? diff : *max;
    }
  }
}

}
