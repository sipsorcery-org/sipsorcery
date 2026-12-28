//-----------------------------------------------------------------------------
// Filename: cdef_block.cs
//
// Description: Port of:
//  - av1/common/cdef_block.h
//  - av1/common/cdef_block.c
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

internal static unsafe partial class cdef_block
{
    // ---- cdef_block.h ----

    internal const int CDEF_BLOCKSIZE = 64;
    internal const int CDEF_BLOCKSIZE_LOG2 = 6;
    internal const int CDEF_NBLOCKS = ((1 << MAX_SB_SIZE_LOG2) / 8);
    internal const int CDEF_SB_SHIFT = (MAX_SB_SIZE_LOG2 - CDEF_BLOCKSIZE_LOG2);

    /* We need to buffer two vertical lines. */
    internal const int CDEF_VBORDER = (2);
    /* We only need to buffer three horizontal pixels too, but let's align to
       16 bytes (8 x 16 bits) to make vectorization easier. */
    internal const int CDEF_HBORDER = (8);

    internal const int CDEF_VERY_LARGE = (0x4000);


    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void fill_rect(uint16_t* dst, int dstride, int v, int h, uint16_t x)
    {
  for (int i = 0; i < v; i++) {
    for (int j = 0; j < h; j++) {
      dst[i * dstride + j] = x;
    }
  }
}

    // ---- cdef_block.c ----
    private static readonly int* cdef_find_dir_c_div_table = Tab.I32(
        0, 840, 420, 280, 210, 168, 140, 120, 105);
    private static readonly int* av1_cdef_filter_fb_conv422 = Tab.I32(
        7, 0, 2, 4, 5, 6, 6, 6);
    private static readonly int* av1_cdef_filter_fb_conv440 = Tab.I32(
        1, 2, 2, 2, 3, 4, 6, 0);

    /*
    This is Cdef_Directions (section 7.15.3) with 2 padding entries at the
    beginning and end of the table. The cdef direction range is [0, 7] and the
    first index is offset +/-2. This removes the need to constrain the first
    index to the same range using e.g., & 7.
    */
    private static readonly A2<int>* cdef_directions_padded = Tab.Make<A2<int>, int>(
        1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+0, 2*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+0, 1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+0, 2*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)-1, -1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+1, -2*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+2, 0*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+1, -1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+2, 0*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+1, 0*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+2, 0*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+1, 1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+2, 1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+1, 2*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+2, 1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+0, 2*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+1,
        1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+0, 2*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+0, 1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+0, 2*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)-1, -1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+1, -2*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+2, 0*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+1, -1*ALIGN_POWER_OF_TWO((1<<MAX_SB_SIZE_LOG2)+2*CDEF_HBORDER,3)+2);

    internal static A2<int>* cdef_directions = cdef_directions_padded + 2;

    /* Detect direction. 0 means 45-degree up-right, 2 is horizontal, and so on.
       The search minimizes the weighted variance along all the lines in a
       particular direction, i.e. the squared error between the input and a
       "predicted" block where each pixel is replaced by the average along a line
       in a particular direction. Since each direction have the same sum(x^2) term,
       that term is never computed. See Section 2, step 2, of:
       http://jmvalin.ca/notes/intra_paint.pdf */
    internal static int cdef_find_dir_c(uint16_t* img, int stride, int32_t* var, int coeff_shift)
    {
  int i;
  int32_t* cost = stackalloc int32_t[8]; memset(cost, 0, 8 * sizeof(int32_t));
  A15<int>* partial = stackalloc A15<int>[8]; memset(partial, 0, 120 * sizeof(int));
  int32_t best_cost = 0;
  int best_dir = 0;
  /* Instead of dividing by n between 2 and 8, we multiply by 3*5*7*8/n.
     The output is then 840 times larger, but we don't care for finding
     the max. */
  /* static cdef_find_dir_c_div_table hoisted to cdef_find_dir_c_div_table */
  for (i = 0; i < 8; i++) {
    int j;
    for (j = 0; j < 8; j++) {
      int x;
      /* We subtract 128 here to reduce the maximum range of the squared
         partial sums. */
      x = (img[i * stride + j] >> coeff_shift) - 128;
      partial[0][i + j] += x;
      partial[1][i + j / 2] += x;
      partial[2][i] += x;
      partial[3][3 + i - j / 2] += x;
      partial[4][7 + i - j] += x;
      partial[5][3 - i / 2 + j] += x;
      partial[6][j] += x;
      partial[7][i / 2 + j] += x;
    }
  }
  for (i = 0; i < 8; i++) {
    cost[2] += partial[2][i] * partial[2][i];
    cost[6] += partial[6][i] * partial[6][i];
  }
  cost[2] *= cdef_find_dir_c_div_table[8];
  cost[6] *= cdef_find_dir_c_div_table[8];
  for (i = 0; i < 7; i++) {
    cost[0] += (partial[0][i] * partial[0][i] +
                partial[0][14 - i] * partial[0][14 - i]) *
               cdef_find_dir_c_div_table[i + 1];
    cost[4] += (partial[4][i] * partial[4][i] +
                partial[4][14 - i] * partial[4][14 - i]) *
               cdef_find_dir_c_div_table[i + 1];
  }
  cost[0] += partial[0][7] * partial[0][7] * cdef_find_dir_c_div_table[8];
  cost[4] += partial[4][7] * partial[4][7] * cdef_find_dir_c_div_table[8];
  for (i = 1; i < 8; i += 2) {
    int j;
    for (j = 0; j < 4 + 1; j++) {
      cost[i] += partial[i][3 + j] * partial[i][3 + j];
    }
    cost[i] *= cdef_find_dir_c_div_table[8];
    for (j = 0; j < 4 - 1; j++) {
      cost[i] += (partial[i][j] * partial[i][j] +
                  partial[i][10 - j] * partial[i][10 - j]) *
                 cdef_find_dir_c_div_table[2 * j + 2];
    }
  }
  for (i = 0; i < 8; i++) {
    if (cost[i] > best_cost) {
      best_cost = cost[i];
      best_dir = i;
    }
  }
  /* Difference between the optimal variance and the variance along the
     orthogonal direction. Again, the sum(x^2) terms cancel out. */
  *var = best_cost - cost[(best_dir + 4) & 7];
  /* We'd normally divide by 840, but dividing by 1024 is close enough
     for what we're going to do with this. */
  *var >>= 10;
  return best_dir;
}

    internal static void cdef_find_dir_dual_c(uint16_t* img1, uint16_t* img2, int stride, int32_t* var1, int32_t* var2, int coeff_shift, int* out1, int* out2)
    {
  *out1 = cdef_find_dir_c(img1, stride, var1, coeff_shift);
  *out2 = cdef_find_dir_c(img2, stride, var2, coeff_shift);
}

    internal static readonly A2<int>* cdef_pri_taps = Tab.Make<A2<int>, int>(
        4, 2, 3, 3);
    internal static readonly int* cdef_sec_taps = Tab.I32(
        2, 1);

    /* Smooth in the direction detected. */
    private static void cdef_filter_block_internal(uint8_t* dst8, uint16_t* dst16, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height, int enable_primary, int enable_secondary)
    {
  int clipping_required = (((enable_primary != 0) && (enable_secondary != 0)) ? 1 : 0);
  int i; int j; int k;
  int s = ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3);
  int* pri_taps = (int*)&cdef_pri_taps[(pri_strength >> coeff_shift) & 1];
  int* sec_taps = cdef_sec_taps;
  for (i = 0; i < block_height; i++) {
    for (j = 0; j < block_width; j++) {
      int16_t sum = 0;
      int16_t y;
      int16_t x = (short)(@in[i * s + j]);
      int max = x;
      int min = x;
      for (k = 0; k < 2; k++) {
        if (enable_primary != 0) {
          int16_t p0 = (short)(@in[i * s + j + cdef_directions[dir][k]]);
          int16_t p1 = (short)(@in[i * s + j - cdef_directions[dir][k]]);
          sum += unchecked((short)(pri_taps[k] * constrain(p0 - x, pri_strength, pri_damping)));
          sum += unchecked((short)(pri_taps[k] * constrain(p1 - x, pri_strength, pri_damping)));
          if (clipping_required != 0) {
            if (p0 != CDEF_VERY_LARGE) max = AOMMAX(p0, max);
            if (p1 != CDEF_VERY_LARGE) max = AOMMAX(p1, max);
            min = AOMMIN(p0, min);
            min = AOMMIN(p1, min);
          }
        }
        if (enable_secondary != 0) {
          int16_t s0 = (short)(@in[i * s + j + cdef_directions[dir + 2][k]]);
          int16_t s1 = (short)(@in[i * s + j - cdef_directions[dir + 2][k]]);
          int16_t s2 = (short)(@in[i * s + j + cdef_directions[dir - 2][k]]);
          int16_t s3 = (short)(@in[i * s + j - cdef_directions[dir - 2][k]]);
          if (clipping_required != 0) {
            if (s0 != CDEF_VERY_LARGE) max = AOMMAX(s0, max);
            if (s1 != CDEF_VERY_LARGE) max = AOMMAX(s1, max);
            if (s2 != CDEF_VERY_LARGE) max = AOMMAX(s2, max);
            if (s3 != CDEF_VERY_LARGE) max = AOMMAX(s3, max);
            min = AOMMIN(s0, min);
            min = AOMMIN(s1, min);
            min = AOMMIN(s2, min);
            min = AOMMIN(s3, min);
          }
          sum += unchecked((short)(sec_taps[k] * constrain(s0 - x, sec_strength, sec_damping)));
          sum += unchecked((short)(sec_taps[k] * constrain(s1 - x, sec_strength, sec_damping)));
          sum += unchecked((short)(sec_taps[k] * constrain(s2 - x, sec_strength, sec_damping)));
          sum += unchecked((short)(sec_taps[k] * constrain(s3 - x, sec_strength, sec_damping)));
        }
      }
      y = ((short)((int16_t)x + ((8 + sum - ((sum < 0) ? 1 : 0)) >> 4)));
      if (clipping_required != 0) {
        y = (short)(clamp(y, min, max));
      }

      if (dst8 != null)
        dst8[i * dstride + j] = (uint8_t)y;
      else
        dst16[i * dstride + j] = (uint16_t)y;
    }
  }
}

    internal static void cdef_filter_8_0_c(void* dst8, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
  cdef_filter_block_internal((uint8_t *)dst8, null, dstride, @in, pri_strength,
                             sec_strength, dir, pri_damping, sec_damping,
                             coeff_shift, block_width, block_height,
                             /*enable_primary=*/1, /*enable_secondary=*/1);
}

    internal static void cdef_filter_8_1_c(void* dst8, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
  cdef_filter_block_internal((uint8_t *)dst8, null, dstride, @in, pri_strength,
                             sec_strength, dir, pri_damping, sec_damping,
                             coeff_shift, block_width, block_height,
                             /*enable_primary=*/1, /*enable_secondary=*/0);
}

    internal static void cdef_filter_8_2_c(void* dst8, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
  cdef_filter_block_internal((uint8_t *)dst8, null, dstride, @in, pri_strength,
                             sec_strength, dir, pri_damping, sec_damping,
                             coeff_shift, block_width, block_height,
                             /*enable_primary=*/0, /*enable_secondary=*/1);
}

    internal static void cdef_filter_8_3_c(void* dst8, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
  cdef_filter_block_internal((uint8_t *)dst8, null, dstride, @in, pri_strength,
                             sec_strength, dir, pri_damping, sec_damping,
                             coeff_shift, block_width, block_height,
                             /*enable_primary=*/0, /*enable_secondary=*/0);
}

    internal static void cdef_filter_16_0_c(void* dst16, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
  cdef_filter_block_internal(null, (uint16_t *)dst16, dstride, @in, pri_strength,
                             sec_strength, dir, pri_damping, sec_damping,
                             coeff_shift, block_width, block_height,
                             /*enable_primary=*/1, /*enable_secondary=*/1);
}

    internal static void cdef_filter_16_1_c(void* dst16, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
  cdef_filter_block_internal(null, (uint16_t *)dst16, dstride, @in, pri_strength,
                             sec_strength, dir, pri_damping, sec_damping,
                             coeff_shift, block_width, block_height,
                             /*enable_primary=*/1, /*enable_secondary=*/0);
}

    internal static void cdef_filter_16_2_c(void* dst16, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
  cdef_filter_block_internal(null, (uint16_t *)dst16, dstride, @in, pri_strength,
                             sec_strength, dir, pri_damping, sec_damping,
                             coeff_shift, block_width, block_height,
                             /*enable_primary=*/0, /*enable_secondary=*/1);
}

    internal static void cdef_filter_16_3_c(void* dst16, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
  cdef_filter_block_internal(null, (uint16_t *)dst16, dstride, @in, pri_strength,
                             sec_strength, dir, pri_damping, sec_damping,
                             coeff_shift, block_width, block_height,
                             /*enable_primary=*/0, /*enable_secondary=*/0);
}

    /* Compute the primary filter strength for an 8x8 block based on the
       directional variance difference. A high variance difference means
       that we have a highly directional pattern (e.g. a high contrast
       edge), so we can apply more deringing. A low variance means that we
       either have a low contrast edge, or a non-directional texture, so
       we want to be careful not to blur. */
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int adjust_strength(int strength, int32_t var)
    {
  int i = ((var >> 6) != 0) ? AOMMIN(get_msb(var >> 6), 12) : 0;
  /* We use the variance of 8x8 blocks to adjust the strength. */
  return (var != 0) ? (strength * (4 + i) + 8) >> 4 : 0;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void aom_cdef_find_dir(uint16_t* @in, cdef_list* dlist, A16<int>* var, int cdef_count, int coeff_shift, A16<int>* dir)
    {
  int bi;

  // Find direction of two 8x8 blocks together.
  for (bi = 0; bi < cdef_count - 1; bi += 2) {
    int by = dlist[bi].by;
    int bx = dlist[bi].bx;
    int by2 = dlist[bi + 1].by;
    int bx2 = dlist[bi + 1].bx;
    int pos1 = 8 * by * ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3) + 8 * bx;
    int pos2 = 8 * by2 * ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3) + 8 * bx2;
    cdef_find_dir_dual_simd(&@in[pos1], &@in[pos2], ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3), &var[by][bx],
                       &var[by2][bx2], coeff_shift, &dir[by][bx],
                       &dir[by2][bx2]);
  }

  // Process remaining 8x8 blocks here. One 8x8 at a time.
  if ((cdef_count % 2) != 0) {
    int by = dlist[bi].by;
    int bx = dlist[bi].bx;
    dir[by][bx] = cdef_find_dir_simd(&@in[8 * by * ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3) + 8 * bx],
                                ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3), &var[by][bx], coeff_shift);
  }
}

    internal static void av1_cdef_filter_fb(uint8_t* dst8, uint16_t* dst16, int dstride, uint16_t* @in, int xdec, int ydec, A16<int>* dir, int* dirinit, A16<int>* var, int pli, cdef_list* dlist, int cdef_count, int level, int sec_strength, int damping, int coeff_shift)
    {
  int bi;
  int bx;
  int by;
  int pri_strength = level << coeff_shift;
  sec_strength <<= coeff_shift;
  damping += coeff_shift - ((pli != AOM_PLANE_Y) ? 1 : 0);
  int bw_log2 = 3 - xdec;
  int bh_log2 = 3 - ydec;
  if ((dirinit != null) && pri_strength == 0 && sec_strength == 0) {
    // If we're here, both primary and secondary strengths are 0, and
    // we still haven't written anything to y[] yet, so we just copy
    // the input to y[]. This is necessary only for av1_cdef_search()
    // and only av1_cdef_search() sets dirinit.
    for (bi = 0; bi < cdef_count; bi++) {
      by = dlist[bi].by;
      bx = dlist[bi].bx;
      // TODO(stemidts/jmvalin): SIMD optimisations
      for (int iy = 0; iy < 1 << bh_log2; iy++) {
        memcpy(&dst16[(bi << (bw_log2 + bh_log2)) + (iy << bw_log2)],
               &@in[((by << bh_log2) + iy) * ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3) + (bx << bw_log2)],
               ((size_t)1 << bw_log2) * sizeof(uint16_t));
      }
    }
    return;
  }

  if (pli == 0) {
    if ((dirinit == null) || ((*dirinit) == 0)) {
      aom_cdef_find_dir(@in, dlist, var, cdef_count, coeff_shift, dir);
      if (dirinit != null) *dirinit = 1;
    }
  }
  if (pli == 1 && xdec != ydec) {
    for (bi = 0; bi < cdef_count; bi++) {
      /* static av1_cdef_filter_fb_conv422 hoisted to av1_cdef_filter_fb_conv422 */
      /* static av1_cdef_filter_fb_conv440 hoisted to av1_cdef_filter_fb_conv440 */
      by = dlist[bi].by;
      bx = dlist[bi].bx;
      dir[by][bx] = ((xdec != 0) ? av1_cdef_filter_fb_conv422 : av1_cdef_filter_fb_conv440)[dir[by][bx]];
    }
  }

  if (dst8 != null) {
    int block_width = 8 >> xdec;
    int block_height = 8 >> ydec;
    /*
     * strength_index == 0 : enable_primary = 1, enable_secondary = 1
     * strength_index == 1 : enable_primary = 1, enable_secondary = 0
     * strength_index == 2 : enable_primary = 0, enable_secondary = 1
     * strength_index == 3 : enable_primary = 0, enable_secondary = 0
     */
    cdef_filter_block_func* cdef_filter_fn = stackalloc cdef_filter_block_func[4] { &cdef_filter_8_0_simd, &cdef_filter_8_1_simd, &cdef_filter_8_2_simd, &cdef_filter_8_3_c };

    for (bi = 0; bi < cdef_count; bi++) {
      by = dlist[bi].by;
      bx = dlist[bi].bx;
      int t = ((pli != 0) ? pri_strength : adjust_strength(pri_strength, var[by][bx]));
      int strength_index = ((sec_strength == 0) ? 1 : 0) | (((t == 0) ? 1 : 0) << 1);

      cdef_filter_fn[strength_index](
          &dst8[(by << bh_log2) * dstride + (bx << bw_log2)], dstride,
          &@in[(by * ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3) << bh_log2) + (bx << bw_log2)], t,
          sec_strength, (pri_strength != 0) ? dir[by][bx] : 0, damping, damping,
          coeff_shift, block_width, block_height);
    }
  } else {
    int block_width = 8 >> xdec;
    int block_height = 8 >> ydec;
    /*
     * strength_index == 0 : enable_primary = 1, enable_secondary = 1
     * strength_index == 1 : enable_primary = 1, enable_secondary = 0
     * strength_index == 2 : enable_primary = 0, enable_secondary = 1
     * strength_index == 3 : enable_primary = 0, enable_secondary = 0
     */
    cdef_filter_block_func* cdef_filter_fn = stackalloc cdef_filter_block_func[4] { &cdef_filter_16_0_c, &cdef_filter_16_1_c, &cdef_filter_16_2_c, &cdef_filter_16_3_c };

    for (bi = 0; bi < cdef_count; bi++) {
      by = dlist[bi].by;
      bx = dlist[bi].bx;
      int t = ((pli != 0) ? pri_strength : adjust_strength(pri_strength, var[by][bx]));
      int strength_index = ((sec_strength == 0) ? 1 : 0) | (((t == 0) ? 1 : 0) << 1);

      cdef_filter_fn[strength_index](
          &dst16[(dirinit != null) ? bi << (bw_log2 + bh_log2)
                         : (by << bh_log2) * dstride + (bx << bw_log2)],
          (dirinit != null) ? 1 << bw_log2 : dstride,
          &@in[(by * ALIGN_POWER_OF_TWO((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER, 3) << bh_log2) + (bx << bw_log2)], t,
          sec_strength, (pri_strength != 0) ? dir[by][bx] : 0, damping, damping,
          coeff_shift, block_width, block_height);
    }
  }
}
}

internal unsafe struct cdef_list
{
    public uint8_t by;
    public uint8_t bx;
}
