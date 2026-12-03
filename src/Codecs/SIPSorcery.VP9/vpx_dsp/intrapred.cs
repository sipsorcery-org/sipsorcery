//-----------------------------------------------------------------------------
// Filename: intrapred.cs
//
// Description: Port of:
//  - vpx_dsp/intrapred.c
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

internal static unsafe partial class intrapred
{
    // ---- intrapred.c ----

    private static void d207_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int r; int c;
  _ = above;
  // first column
  for (r = 0; r < bs - 1; ++r) dst[r * stride] = ((byte)(((left[r]) + ( left[r + 1]) + 1) >> 1));
  dst[(bs - 1) * stride] = left[bs - 1];
  dst++;

  // second column
  for (r = 0; r < bs - 2; ++r)
    dst[r * stride] = ((byte)(((left[r]) + 2 * ( left[r + 1]) + ( left[r + 2]) + 2) >> 2));
  dst[(bs - 2) * stride] = ((byte)(((left[bs - 2]) + 2 * ( left[bs - 1]) + ( left[bs - 1]) + 2) >> 2));
  dst[(bs - 1) * stride] = left[bs - 1];
  dst++;

  // rest of last row
  for (c = 0; c < bs - 2; ++c) dst[(bs - 1) * stride + c] = left[bs - 1];

  for (r = bs - 2; r >= 0; --r)
    for (c = 0; c < bs - 2; ++c)
      dst[r * stride + c] = dst[(r + 1) * stride + c - 2];
}

    private static void d63_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int r; int c;
  int size;
  _ = left;
  for (c = 0; c < bs; ++c) {
    dst[c] = ((byte)(((above[c]) + ( above[c + 1]) + 1) >> 1));
    dst[stride + c] = ((byte)(((above[c]) + 2 * ( above[c + 1]) + ( above[c + 2]) + 2) >> 2));
  }
  for (r = 2, size = bs - 2; r < bs; r += 2, --size) {
    memcpy(dst + (r + 0) * stride, dst + (r >> 1), size);
    memset(dst + (r + 0) * stride + size, above[bs - 1], bs - size);
    memcpy(dst + (r + 1) * stride, dst + stride + (r >> 1), size);
    memset(dst + (r + 1) * stride + size, above[bs - 1], bs - size);
  }
}

    private static void d45_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  uint8_t above_right = above[bs - 1];
  uint8_t* dst_row0 = dst;
  int x; int size;
  _ = left;

  for (x = 0; x < bs - 1; ++x) {
    dst[x] = ((byte)(((above[x]) + 2 * ( above[x + 1]) + ( above[x + 2]) + 2) >> 2));
  }
  dst[bs - 1] = above_right;
  dst += stride;
  for (x = 1, size = bs - 2; x < bs; ++x, --size) {
    memcpy(dst, dst_row0 + x, size);
    memset(dst + size, above_right, x + 1);
    dst += stride;
  }
}

    private static void d117_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int r; int c;

  // first row
  for (c = 0; c < bs; c++) dst[c] = ((byte)(((above[c - 1]) + ( above[c]) + 1) >> 1));
  dst += stride;

  // second row
  dst[0] = ((byte)(((left[0]) + 2 * ( above[-1]) + ( above[0]) + 2) >> 2));
  for (c = 1; c < bs; c++) dst[c] = ((byte)(((above[c - 2]) + 2 * ( above[c - 1]) + ( above[c]) + 2) >> 2));
  dst += stride;

  // the rest of first col
  dst[0] = ((byte)(((above[-1]) + 2 * ( left[0]) + ( left[1]) + 2) >> 2));
  for (r = 3; r < bs; ++r)
    dst[(r - 2) * stride] = ((byte)(((left[r - 3]) + 2 * ( left[r - 2]) + ( left[r - 1]) + 2) >> 2));

  // the rest of the block
  for (r = 2; r < bs; ++r) {
    for (c = 1; c < bs; c++) dst[c] = dst[-2 * stride + c - 1];
    dst += stride;
  }
}

    private static void d135_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int i;
  uint8_t* border = stackalloc uint8_t[32+32-1];  // outer border from bottom-left to top-right

  // dst(bs, bs - 2)[0], i.e., border starting at bottom-left
  for (i = 0; i < bs - 2; ++i) {
    border[i] = ((byte)(((left[bs - 3 - i]) + 2 * ( left[bs - 2 - i]) + ( left[bs - 1 - i]) + 2) >> 2));
  }
  border[bs - 2] = ((byte)(((above[-1]) + 2 * ( left[0]) + ( left[1]) + 2) >> 2));
  border[bs - 1] = ((byte)(((left[0]) + 2 * ( above[-1]) + ( above[0]) + 2) >> 2));
  border[bs - 0] = ((byte)(((above[-1]) + 2 * ( above[0]) + ( above[1]) + 2) >> 2));
  // dst[0][2, size), i.e., remaining top border ascending
  for (i = 0; i < bs - 2; ++i) {
    border[bs + 1 + i] = ((byte)(((above[i]) + 2 * ( above[i + 1]) + ( above[i + 2]) + 2) >> 2));
  }

  for (i = 0; i < bs; ++i) {
    memcpy(dst + i * stride, border + bs - 1 - i, bs);
  }
}

    private static void d153_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int r; int c;
  dst[0] = ((byte)(((above[-1]) + ( left[0]) + 1) >> 1));
  for (r = 1; r < bs; r++) dst[r * stride] = ((byte)(((left[r - 1]) + ( left[r]) + 1) >> 1));
  dst++;

  dst[0] = ((byte)(((left[0]) + 2 * ( above[-1]) + ( above[0]) + 2) >> 2));
  dst[stride] = ((byte)(((above[-1]) + 2 * ( left[0]) + ( left[1]) + 2) >> 2));
  for (r = 2; r < bs; r++)
    dst[r * stride] = ((byte)(((left[r - 2]) + 2 * ( left[r - 1]) + ( left[r]) + 2) >> 2));
  dst++;

  for (c = 0; c < bs - 2; c++)
    dst[c] = ((byte)(((above[c - 1]) + 2 * ( above[c]) + ( above[c + 1]) + 2) >> 2));
  dst += stride;

  for (r = 1; r < bs; ++r) {
    for (c = 0; c < bs - 2; c++) dst[c] = dst[-stride + c - 2];
    dst += stride;
  }
}

    private static void v_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int r;
  _ = left;

  for (r = 0; r < bs; r++) {
    memcpy(dst, above, bs);
    dst += stride;
  }
}

    private static void h_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int r;
  _ = above;

  for (r = 0; r < bs; r++) {
    memset(dst, left[r], bs);
    dst += stride;
  }
}

    private static void tm_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int r; int c;
  int ytop_left = above[-1];

  for (r = 0; r < bs; r++) {
    for (c = 0; c < bs; c++)
      dst[c] = clip_pixel(left[r] + above[c] - ytop_left);
    dst += stride;
  }
}

    private static void dc_128_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int r;
  _ = above;
  _ = left;

  for (r = 0; r < bs; r++) {
    memset(dst, 128, bs);
    dst += stride;
  }
}

    private static void dc_left_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int i; int r; int expected_dc; int sum = 0;
  _ = above;

  for (i = 0; i < bs; i++) sum += left[i];
  expected_dc = (sum + (bs >> 1)) / bs;

  for (r = 0; r < bs; r++) {
    memset(dst, expected_dc, bs);
    dst += stride;
  }
}

    private static void dc_top_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int i; int r; int expected_dc; int sum = 0;
  _ = left;

  for (i = 0; i < bs; i++) sum += above[i];
  expected_dc = (sum + (bs >> 1)) / bs;

  for (r = 0; r < bs; r++) {
    memset(dst, expected_dc, bs);
    dst += stride;
  }
}

    private static void dc_predictor(uint8_t* dst, ptrdiff_t stride, int bs, uint8_t* above, uint8_t* left)
    {
  int i; int r; int expected_dc; int sum = 0;
  int count = 2 * bs;

  for (i = 0; i < bs; i++) {
    sum += above[i];
    sum += left[i];
  }

  expected_dc = (sum + (count >> 1)) / count;

  for (r = 0; r < bs; r++) {
    memset(dst, expected_dc, bs);
    dst += stride;
  }
}

    internal static void vpx_he_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int H = above[-1];
  int I = left[0];
  int J = left[1];
  int K = left[2];
  int L = left[3];

  memset(dst + stride * 0, (((H) + 2 * ( I) + ( J) + 2) >> 2), 4);
  memset(dst + stride * 1, (((I) + 2 * ( J) + ( K) + 2) >> 2), 4);
  memset(dst + stride * 2, (((J) + 2 * ( K) + ( L) + 2) >> 2), 4);
  memset(dst + stride * 3, (((K) + 2 * ( L) + ( L) + 2) >> 2), 4);
}

    internal static void vpx_ve_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int H = above[-1];
  int I = above[0];
  int J = above[1];
  int K = above[2];
  int L = above[3];
  int M = above[4];
  _ = left;

  dst[0] = ((byte)(((H) + 2 * ( I) + ( J) + 2) >> 2));
  dst[1] = ((byte)(((I) + 2 * ( J) + ( K) + 2) >> 2));
  dst[2] = ((byte)(((J) + 2 * ( K) + ( L) + 2) >> 2));
  dst[3] = ((byte)(((K) + 2 * ( L) + ( M) + 2) >> 2));
  memcpy(dst + stride * 1, dst, 4);
  memcpy(dst + stride * 2, dst, 4);
  memcpy(dst + stride * 3, dst, 4);
}

    internal static void vpx_d207_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int I = left[0];
  int J = left[1];
  int K = left[2];
  int L = left[3];
  _ = above;
  dst[(0) + ( 0)*stride] = ((byte)(((I) + ( J) + 1) >> 1));
  dst[(2) + ( 0)*stride] = dst[(0) + ( 1)*stride] = ((byte)(((J) + ( K) + 1) >> 1));
  dst[(2) + ( 1)*stride] = dst[(0) + ( 2)*stride] = ((byte)(((K) + ( L) + 1) >> 1));
  dst[(1) + ( 0)*stride] = ((byte)(((I) + 2 * ( J) + ( K) + 2) >> 2));
  dst[(3) + ( 0)*stride] = dst[(1) + ( 1)*stride] = ((byte)(((J) + 2 * ( K) + ( L) + 2) >> 2));
  dst[(3) + ( 1)*stride] = dst[(1) + ( 2)*stride] = ((byte)(((K) + 2 * ( L) + ( L) + 2) >> 2));
  dst[(3) + ( 2)*stride] = dst[(2) + ( 2)*stride] = dst[(0) + ( 3)*stride] = dst[(1) + ( 3)*stride] = dst[(2) + ( 3)*stride] = dst[(3) + ( 3)*stride] = (byte)L;
}

    internal static void vpx_d63_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int A = above[0];
  int B = above[1];
  int C = above[2];
  int D = above[3];
  int E = above[4];
  int F = above[5];
  int G = above[6];
  _ = left;
  dst[(0) + ( 0)*stride] = ((byte)(((A) + ( B) + 1) >> 1));
  dst[(1) + ( 0)*stride] = dst[(0) + ( 2)*stride] = ((byte)(((B) + ( C) + 1) >> 1));
  dst[(2) + ( 0)*stride] = dst[(1) + ( 2)*stride] = ((byte)(((C) + ( D) + 1) >> 1));
  dst[(3) + ( 0)*stride] = dst[(2) + ( 2)*stride] = ((byte)(((D) + ( E) + 1) >> 1));
  dst[(3) + ( 2)*stride] = ((byte)(((E) + ( F) + 1) >> 1));  // differs from vp8

  dst[(0) + ( 1)*stride] = ((byte)(((A) + 2 * ( B) + ( C) + 2) >> 2));
  dst[(1) + ( 1)*stride] = dst[(0) + ( 3)*stride] = ((byte)(((B) + 2 * ( C) + ( D) + 2) >> 2));
  dst[(2) + ( 1)*stride] = dst[(1) + ( 3)*stride] = ((byte)(((C) + 2 * ( D) + ( E) + 2) >> 2));
  dst[(3) + ( 1)*stride] = dst[(2) + ( 3)*stride] = ((byte)(((D) + 2 * ( E) + ( F) + 2) >> 2));
  dst[(3) + ( 3)*stride] = ((byte)(((E) + 2 * ( F) + ( G) + 2) >> 2));  // differs from vp8
}

    internal static void vpx_d63e_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int A = above[0];
  int B = above[1];
  int C = above[2];
  int D = above[3];
  int E = above[4];
  int F = above[5];
  int G = above[6];
  int H = above[7];
  _ = left;
  dst[(0) + ( 0)*stride] = ((byte)(((A) + ( B) + 1) >> 1));
  dst[(1) + ( 0)*stride] = dst[(0) + ( 2)*stride] = ((byte)(((B) + ( C) + 1) >> 1));
  dst[(2) + ( 0)*stride] = dst[(1) + ( 2)*stride] = ((byte)(((C) + ( D) + 1) >> 1));
  dst[(3) + ( 0)*stride] = dst[(2) + ( 2)*stride] = ((byte)(((D) + ( E) + 1) >> 1));
  dst[(3) + ( 2)*stride] = ((byte)(((E) + 2 * ( F) + ( G) + 2) >> 2));

  dst[(0) + ( 1)*stride] = ((byte)(((A) + 2 * ( B) + ( C) + 2) >> 2));
  dst[(1) + ( 1)*stride] = dst[(0) + ( 3)*stride] = ((byte)(((B) + 2 * ( C) + ( D) + 2) >> 2));
  dst[(2) + ( 1)*stride] = dst[(1) + ( 3)*stride] = ((byte)(((C) + 2 * ( D) + ( E) + 2) >> 2));
  dst[(3) + ( 1)*stride] = dst[(2) + ( 3)*stride] = ((byte)(((D) + 2 * ( E) + ( F) + 2) >> 2));
  dst[(3) + ( 3)*stride] = ((byte)(((F) + 2 * ( G) + ( H) + 2) >> 2));
}

    internal static void vpx_d45_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int A = above[0];
  int B = above[1];
  int C = above[2];
  int D = above[3];
  int E = above[4];
  int F = above[5];
  int G = above[6];
  int H = above[7];
  _ = stride;
  _ = left;
  dst[(0) + ( 0)*stride] = ((byte)(((A) + 2 * ( B) + ( C) + 2) >> 2));
  dst[(1) + ( 0)*stride] = dst[(0) + ( 1)*stride] = ((byte)(((B) + 2 * ( C) + ( D) + 2) >> 2));
  dst[(2) + ( 0)*stride] = dst[(1) + ( 1)*stride] = dst[(0) + ( 2)*stride] = ((byte)(((C) + 2 * ( D) + ( E) + 2) >> 2));
  dst[(3) + ( 0)*stride] = dst[(2) + ( 1)*stride] = dst[(1) + ( 2)*stride] = dst[(0) + ( 3)*stride] = ((byte)(((D) + 2 * ( E) + ( F) + 2) >> 2));
  dst[(3) + ( 1)*stride] = dst[(2) + ( 2)*stride] = dst[(1) + ( 3)*stride] = ((byte)(((E) + 2 * ( F) + ( G) + 2) >> 2));
  dst[(3) + ( 2)*stride] = dst[(2) + ( 3)*stride] = ((byte)(((F) + 2 * ( G) + ( H) + 2) >> 2));
  dst[(3) + ( 3)*stride] = (byte)H;  // differs from vp8
}

    internal static void vpx_d45e_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int A = above[0];
  int B = above[1];
  int C = above[2];
  int D = above[3];
  int E = above[4];
  int F = above[5];
  int G = above[6];
  int H = above[7];
  _ = stride;
  _ = left;
  dst[(0) + ( 0)*stride] = ((byte)(((A) + 2 * ( B) + ( C) + 2) >> 2));
  dst[(1) + ( 0)*stride] = dst[(0) + ( 1)*stride] = ((byte)(((B) + 2 * ( C) + ( D) + 2) >> 2));
  dst[(2) + ( 0)*stride] = dst[(1) + ( 1)*stride] = dst[(0) + ( 2)*stride] = ((byte)(((C) + 2 * ( D) + ( E) + 2) >> 2));
  dst[(3) + ( 0)*stride] = dst[(2) + ( 1)*stride] = dst[(1) + ( 2)*stride] = dst[(0) + ( 3)*stride] = ((byte)(((D) + 2 * ( E) + ( F) + 2) >> 2));
  dst[(3) + ( 1)*stride] = dst[(2) + ( 2)*stride] = dst[(1) + ( 3)*stride] = ((byte)(((E) + 2 * ( F) + ( G) + 2) >> 2));
  dst[(3) + ( 2)*stride] = dst[(2) + ( 3)*stride] = ((byte)(((F) + 2 * ( G) + ( H) + 2) >> 2));
  dst[(3) + ( 3)*stride] = ((byte)(((G) + 2 * ( H) + ( H) + 2) >> 2));
}

    internal static void vpx_d117_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int I = left[0];
  int J = left[1];
  int K = left[2];
  int X = above[-1];
  int A = above[0];
  int B = above[1];
  int C = above[2];
  int D = above[3];
  dst[(0) + ( 0)*stride] = dst[(1) + ( 2)*stride] = ((byte)(((X) + ( A) + 1) >> 1));
  dst[(1) + ( 0)*stride] = dst[(2) + ( 2)*stride] = ((byte)(((A) + ( B) + 1) >> 1));
  dst[(2) + ( 0)*stride] = dst[(3) + ( 2)*stride] = ((byte)(((B) + ( C) + 1) >> 1));
  dst[(3) + ( 0)*stride] = ((byte)(((C) + ( D) + 1) >> 1));

  dst[(0) + ( 3)*stride] = ((byte)(((K) + 2 * ( J) + ( I) + 2) >> 2));
  dst[(0) + ( 2)*stride] = ((byte)(((J) + 2 * ( I) + ( X) + 2) >> 2));
  dst[(0) + ( 1)*stride] = dst[(1) + ( 3)*stride] = ((byte)(((I) + 2 * ( X) + ( A) + 2) >> 2));
  dst[(1) + ( 1)*stride] = dst[(2) + ( 3)*stride] = ((byte)(((X) + 2 * ( A) + ( B) + 2) >> 2));
  dst[(2) + ( 1)*stride] = dst[(3) + ( 3)*stride] = ((byte)(((A) + 2 * ( B) + ( C) + 2) >> 2));
  dst[(3) + ( 1)*stride] = ((byte)(((B) + 2 * ( C) + ( D) + 2) >> 2));
}

    internal static void vpx_d135_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int I = left[0];
  int J = left[1];
  int K = left[2];
  int L = left[3];
  int X = above[-1];
  int A = above[0];
  int B = above[1];
  int C = above[2];
  int D = above[3];
  _ = stride;
  dst[(0) + ( 3)*stride] = ((byte)(((J) + 2 * ( K) + ( L) + 2) >> 2));
  dst[(1) + ( 3)*stride] = dst[(0) + ( 2)*stride] = ((byte)(((I) + 2 * ( J) + ( K) + 2) >> 2));
  dst[(2) + ( 3)*stride] = dst[(1) + ( 2)*stride] = dst[(0) + ( 1)*stride] = ((byte)(((X) + 2 * ( I) + ( J) + 2) >> 2));
  dst[(3) + ( 3)*stride] = dst[(2) + ( 2)*stride] = dst[(1) + ( 1)*stride] = dst[(0) + ( 0)*stride] = ((byte)(((A) + 2 * ( X) + ( I) + 2) >> 2));
  dst[(3) + ( 2)*stride] = dst[(2) + ( 1)*stride] = dst[(1) + ( 0)*stride] = ((byte)(((B) + 2 * ( A) + ( X) + 2) >> 2));
  dst[(3) + ( 1)*stride] = dst[(2) + ( 0)*stride] = ((byte)(((C) + 2 * ( B) + ( A) + 2) >> 2));
  dst[(3) + ( 0)*stride] = ((byte)(((D) + 2 * ( C) + ( B) + 2) >> 2));
}

    internal static void vpx_d153_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
  int I = left[0];
  int J = left[1];
  int K = left[2];
  int L = left[3];
  int X = above[-1];
  int A = above[0];
  int B = above[1];
  int C = above[2];

  dst[(0) + ( 0)*stride] = dst[(2) + ( 1)*stride] = ((byte)(((I) + ( X) + 1) >> 1));
  dst[(0) + ( 1)*stride] = dst[(2) + ( 2)*stride] = ((byte)(((J) + ( I) + 1) >> 1));
  dst[(0) + ( 2)*stride] = dst[(2) + ( 3)*stride] = ((byte)(((K) + ( J) + 1) >> 1));
  dst[(0) + ( 3)*stride] = ((byte)(((L) + ( K) + 1) >> 1));

  dst[(3) + ( 0)*stride] = ((byte)(((A) + 2 * ( B) + ( C) + 2) >> 2));
  dst[(2) + ( 0)*stride] = ((byte)(((X) + 2 * ( A) + ( B) + 2) >> 2));
  dst[(1) + ( 0)*stride] = dst[(3) + ( 1)*stride] = ((byte)(((I) + 2 * ( X) + ( A) + 2) >> 2));
  dst[(1) + ( 1)*stride] = dst[(3) + ( 2)*stride] = ((byte)(((J) + 2 * ( I) + ( X) + 2) >> 2));
  dst[(1) + ( 2)*stride] = dst[(3) + ( 3)*stride] = ((byte)(((K) + 2 * ( J) + ( I) + 2) >> 2));
  dst[(1) + ( 3)*stride] = ((byte)(((L) + 2 * ( K) + ( J) + 2) >> 2));
}

    // This serves as a wrapper function, so that all the prediction functions
    // can be unified and accessed as a pointer array. Note that the boundary
    // above and left are not necessarily used all the time.

    internal static void vpx_d207_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d207_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_d207_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d207_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_d207_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d207_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_d63_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d63_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_d63_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d63_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_d63_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d63_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_d45_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d45_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_d45_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d45_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_d45_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d45_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_d117_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d117_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_d117_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d117_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_d117_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d117_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_d135_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d135_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_d135_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d135_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_d135_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d135_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_d153_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d153_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_d153_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d153_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_d153_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     d153_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_v_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     v_predictor(dst, stride,  4, above, left);          }
    internal static void vpx_v_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     v_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_v_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     v_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_v_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     v_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_h_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     h_predictor(dst, stride,  4, above, left);          }
    internal static void vpx_h_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     h_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_h_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     h_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_h_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     h_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_tm_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     tm_predictor(dst, stride,  4, above, left);          }
    internal static void vpx_tm_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     tm_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_tm_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     tm_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_tm_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     tm_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_dc_128_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_128_predictor(dst, stride,  4, above, left);          }
    internal static void vpx_dc_128_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_128_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_dc_128_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_128_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_dc_128_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_128_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_dc_left_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_left_predictor(dst, stride,  4, above, left);          }
    internal static void vpx_dc_left_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_left_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_dc_left_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_left_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_dc_left_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_left_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_dc_top_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_top_predictor(dst, stride,  4, above, left);          }
    internal static void vpx_dc_top_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_top_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_dc_top_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_top_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_dc_top_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_top_predictor(dst, stride,  32, above, left);          }
    internal static void vpx_dc_predictor_4x4_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_predictor(dst, stride,  4, above, left);          }
    internal static void vpx_dc_predictor_8x8_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_predictor(dst, stride,  8, above, left);          }
    internal static void vpx_dc_predictor_16x16_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_predictor(dst, stride,  16, above, left);          }
    internal static void vpx_dc_predictor_32x32_c(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {                                     dc_predictor(dst, stride,  32, above, left);          }
    /* clang-format on */
}
