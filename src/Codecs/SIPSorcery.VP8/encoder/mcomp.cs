//-----------------------------------------------------------------------------
// Filename: mcomp.cs
//
// Description: Port of:
//  - vp8/encoder/mcomp.h
//  - vp8/encoder/mcomp.c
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

internal static unsafe partial class mcomp
{
    // ---- mcomp.h ----

    /* The maximum number of steps in a step search given the largest allowed
     * initial step
     */
    internal const int MAX_MVSEARCH_STEPS = 8;

    /* Max full pel mv specified in 1 pel units */
    internal const int MAX_FULL_PEL_VAL = ((1 << (MAX_MVSEARCH_STEPS)) - 1);

    /* Maximum size of the first step in full pel units */
    internal const int MAX_FIRST_STEP = (1 << (MAX_MVSEARCH_STEPS - 1));


    // ---- mcomp.c ----

    internal static int vp8_mv_bit_cost(int_mv* mv, int_mv* @ref, int** mvcost, int Weight)
    {
  /* MV costing is based on the distribution of vectors in the previous
   * frame and as such will tend to over state the cost of vectors. In
   * addition coding a new vector can have a knock on effect on the cost
   * of subsequent vectors and the quality of prediction from NEAR and
   * NEAREST for subsequent blocks. The "Weight" parameter allows, to a
   * limited extent, for some account to be taken of these factors.
   */
  int mv_idx_row = clamp((mv->as_mv.row - @ref->as_mv.row) >> 1, 0, MVvals);
  int mv_idx_col = clamp((mv->as_mv.col - @ref->as_mv.col) >> 1, 0, MVvals);
  return ((mvcost[0][mv_idx_row] + mvcost[1][mv_idx_col]) * Weight) >> 7;
}

    private static int mv_err_cost(int_mv* mv, int_mv* @ref, int** mvcost, int error_per_bit)
    {
  /* Ignore mv costing if mvcost is NULL */
  if (mvcost != null) {
    int mv_idx_row = clamp((mv->as_mv.row - @ref->as_mv.row) >> 1, 0, MVvals);
    int mv_idx_col = clamp((mv->as_mv.col - @ref->as_mv.col) >> 1, 0, MVvals);
    return ((mvcost[0][mv_idx_row] + mvcost[1][mv_idx_col]) * error_per_bit +
            128) >>
           8;
  }
  return 0;
}

    private static int mvsad_err_cost(int_mv* mv, int_mv* @ref, int** mvsadcost, int error_per_bit)
    {
  /* Calculate sad error cost on full pixel basis. */
  /* Ignore mv costing if mvsadcost is NULL */
  if (mvsadcost != null) {
    return ((mvsadcost[0][(mv->as_mv.row - @ref->as_mv.row)] +
             mvsadcost[1][(mv->as_mv.col - @ref->as_mv.col)]) *
                error_per_bit +
            128) >>
           8;
  }
  return 0;
}

    internal static void vp8_init_dsmotion_compensation(MACROBLOCK* x, int stride)
    {
  int Len;
  int search_site_count = 0;

  /* Generate offsets for 4 search sites per step. */
  Len = MAX_FIRST_STEP;
  x->ss[search_site_count].mv.col = 0;
  x->ss[search_site_count].mv.row = 0;
  x->ss[search_site_count].offset = 0;
  search_site_count++;

  while (Len > 0) {
    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = 0;
    x->ss[search_site_count].mv.row = (short)(-Len);
    x->ss[search_site_count].offset = -Len * stride;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = 0;
    x->ss[search_site_count].mv.row = (short)Len;
    x->ss[search_site_count].offset = Len * stride;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = (short)(-Len);
    x->ss[search_site_count].mv.row = 0;
    x->ss[search_site_count].offset = -Len;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = (short)Len;
    x->ss[search_site_count].mv.row = 0;
    x->ss[search_site_count].offset = Len;
    search_site_count++;

    /* Contract. */
    Len /= 2;
  }

  x->ss_count = search_site_count;
  x->searches_per_step = 4;
}

    internal static void vp8_init3smotion_compensation(MACROBLOCK* x, int stride)
    {
  int Len;
  int search_site_count = 0;

  /* Generate offsets for 8 search sites per step. */
  Len = MAX_FIRST_STEP;
  x->ss[search_site_count].mv.col = 0;
  x->ss[search_site_count].mv.row = 0;
  x->ss[search_site_count].offset = 0;
  search_site_count++;

  while (Len > 0) {
    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = 0;
    x->ss[search_site_count].mv.row = (short)(-Len);
    x->ss[search_site_count].offset = -Len * stride;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = 0;
    x->ss[search_site_count].mv.row = (short)Len;
    x->ss[search_site_count].offset = Len * stride;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = (short)(-Len);
    x->ss[search_site_count].mv.row = 0;
    x->ss[search_site_count].offset = -Len;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = (short)Len;
    x->ss[search_site_count].mv.row = 0;
    x->ss[search_site_count].offset = Len;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = (short)(-Len);
    x->ss[search_site_count].mv.row = (short)(-Len);
    x->ss[search_site_count].offset = -Len * stride - Len;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = (short)Len;
    x->ss[search_site_count].mv.row = (short)(-Len);
    x->ss[search_site_count].offset = -Len * stride + Len;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = (short)(-Len);
    x->ss[search_site_count].mv.row = (short)Len;
    x->ss[search_site_count].offset = Len * stride - Len;
    search_site_count++;

    /* Compute offsets for search sites. */
    x->ss[search_site_count].mv.col = (short)Len;
    x->ss[search_site_count].mv.row = (short)Len;
    x->ss[search_site_count].offset = Len * stride + Len;
    search_site_count++;

    /* Contract. */
    Len /= 2;
  }

  x->ss_count = search_site_count;
  x->searches_per_step = 8;
}

    /*
     * To avoid the penalty for crossing cache-line read, preload the reference
     * area in a small buffer, which is aligned to make sure there won't be crossing
     * cache-line read while reading from this buffer. This reduced the cpu
     * cycles spent on reading ref data in sub-pixel filter functions.
     * TODO: Currently, since sub-pixel search range here is -3 ~ 3, copy 22 rows x
     * 32 cols area that is enough for 16x16 macroblock. Later, for SPLITMV, we
     * could reduce the area.
     */

    /* estimated cost of a motion vector (r,c) */
    /* pointer to predictor base of a motionvector */
    /* convert motion vector component to offset for svf calc */
    /* returns subpixel variance error function. */
    /* returns distortion + motion vector cost */
    /* checks if (r,c) has better score than previous best */

    internal static int vp8_find_best_sub_pixel_step_iteratively(MACROBLOCK* x, BLOCK* b, BLOCKD* d, int_mv* bestmv, int_mv* ref_mv, int error_per_bit, vp8_variance_fn_ptr_t* vfp, int** mvcost, int* distortion, uint* sse1)
    {
  byte* z = (*(b->base_src) + b->src);

  int rr = ref_mv->as_mv.row >> 1; int rc = ref_mv->as_mv.col >> 1;
  int br = bestmv->as_mv.row * 4; int bc = bestmv->as_mv.col * 4;
  int tr = br; int tc = bc;
  uint besterr;
  uint left; uint right; uint up; uint down; uint diag;
  uint sse;
  uint whichdir;
  uint halfiters = 4;
  uint quarteriters = 4;
  int thismse;

  int minc = VPXMAX(x->mv_col_min * 4,
                    (ref_mv->as_mv.col >> 1) - ((1 << mvlong_width) - 1));
  int maxc = VPXMIN(x->mv_col_max * 4,
                    (ref_mv->as_mv.col >> 1) + ((1 << mvlong_width) - 1));
  int minr = VPXMAX(x->mv_row_min * 4,
                    (ref_mv->as_mv.row >> 1) - ((1 << mvlong_width) - 1));
  int maxr = VPXMIN(x->mv_row_max * 4,
                    (ref_mv->as_mv.row >> 1) + ((1 << mvlong_width) - 1));

  int y_stride;
  int offset;
  int pre_stride = x->e_mbd.pre.y_stride;
  byte* base_pre = x->e_mbd.pre.y_buffer;

  byte* y = base_pre + d->offset + (bestmv->as_mv.row) * pre_stride +
                     bestmv->as_mv.col;
  y_stride = pre_stride;

  offset = (bestmv->as_mv.row) * y_stride + bestmv->as_mv.col;

  /* central mv */
  bestmv->as_mv.row = (short)(clamp(bestmv->as_mv.row * 8, SHRT_MIN, SHRT_MAX));
  bestmv->as_mv.col = (short)(clamp(bestmv->as_mv.col * 8, SHRT_MIN, SHRT_MAX));

  /* calculate central point error */
  besterr = vfp->vf(y, y_stride, z, b->src_stride, sse1);
  *distortion = (int)besterr;
  besterr += unchecked((uint)(mv_err_cost(bestmv, ref_mv, mvcost, error_per_bit)));

  /* TODO: Each subsequent iteration checks at least one point in common
   * with the last iteration could be 2 ( if diag selected)
   */
  while ((--halfiters) != 0) {
    /* 1/2 pel */
    do {                                                      if (  tc - 2 >= minc &&   tc - 2 <= maxc &&                                                       tr >= minr &&                                                       tr <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr) >> 2) * y_stride + ((   tc - 2) >> 2) - (offset))), y_stride, (((  tc - 2)&3) << 1), ((( tr)&3) << 1), z, b->src_stride, &sse));                                   if ((left = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr)-rr] + mvcost[1][(  tc - 2)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = left;                                            br =  tr;                                                 bc =  tc - 2;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       left = UINT_MAX;;                                    } while (0 != 0);
    do {                                                      if (  tc + 2 >= minc &&   tc + 2 <= maxc &&                                                       tr >= minr &&                                                       tr <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr) >> 2) * y_stride + ((   tc + 2) >> 2) - (offset))), y_stride, (((  tc + 2)&3) << 1), ((( tr)&3) << 1), z, b->src_stride, &sse));                                   if ((right = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr)-rr] + mvcost[1][(  tc + 2)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = right;                                            br =  tr;                                                 bc =  tc + 2;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       right = UINT_MAX;;                                    } while (0 != 0);
    do {                                                      if (  tc >= minc &&   tc <= maxc &&                                                       tr - 2 >= minr &&                                                       tr - 2 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr - 2) >> 2) * y_stride + ((   tc) >> 2) - (offset))), y_stride, (((  tc)&3) << 1), ((( tr - 2)&3) << 1), z, b->src_stride, &sse));                                   if ((up = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr - 2)-rr] + mvcost[1][(  tc)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = up;                                            br =  tr - 2;                                                 bc =  tc;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       up = UINT_MAX;;                                    } while (0 != 0);
    do {                                                      if (  tc >= minc &&   tc <= maxc &&                                                       tr + 2 >= minr &&                                                       tr + 2 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr + 2) >> 2) * y_stride + ((   tc) >> 2) - (offset))), y_stride, (((  tc)&3) << 1), ((( tr + 2)&3) << 1), z, b->src_stride, &sse));                                   if ((down = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr + 2)-rr] + mvcost[1][(  tc)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = down;                                            br =  tr + 2;                                                 bc =  tc;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       down = UINT_MAX;;                                    } while (0 != 0);

    whichdir = (uint)((left < right ? 0 : 1) + (up < down ? 0 : 2));

    switch (whichdir) {
      case 0: do {                                                      if (  tc - 2 >= minc &&   tc - 2 <= maxc &&                                                       tr - 2 >= minr &&                                                       tr - 2 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr - 2) >> 2) * y_stride + ((   tc - 2) >> 2) - (offset))), y_stride, (((  tc - 2)&3) << 1), ((( tr - 2)&3) << 1), z, b->src_stride, &sse));                                   if ((diag = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr - 2)-rr] + mvcost[1][(  tc - 2)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = diag;                                            br =  tr - 2;                                                 bc =  tc - 2;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       diag = UINT_MAX;;                                    } while (0 != 0); break;
      case 1: do {                                                      if (  tc + 2 >= minc &&   tc + 2 <= maxc &&                                                       tr - 2 >= minr &&                                                       tr - 2 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr - 2) >> 2) * y_stride + ((   tc + 2) >> 2) - (offset))), y_stride, (((  tc + 2)&3) << 1), ((( tr - 2)&3) << 1), z, b->src_stride, &sse));                                   if ((diag = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr - 2)-rr] + mvcost[1][(  tc + 2)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = diag;                                            br =  tr - 2;                                                 bc =  tc + 2;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       diag = UINT_MAX;;                                    } while (0 != 0); break;
      case 2: do {                                                      if (  tc - 2 >= minc &&   tc - 2 <= maxc &&                                                       tr + 2 >= minr &&                                                       tr + 2 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr + 2) >> 2) * y_stride + ((   tc - 2) >> 2) - (offset))), y_stride, (((  tc - 2)&3) << 1), ((( tr + 2)&3) << 1), z, b->src_stride, &sse));                                   if ((diag = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr + 2)-rr] + mvcost[1][(  tc - 2)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = diag;                                            br =  tr + 2;                                                 bc =  tc - 2;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       diag = UINT_MAX;;                                    } while (0 != 0); break;
      case 3: do {                                                      if (  tc + 2 >= minc &&   tc + 2 <= maxc &&                                                       tr + 2 >= minr &&                                                       tr + 2 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr + 2) >> 2) * y_stride + ((   tc + 2) >> 2) - (offset))), y_stride, (((  tc + 2)&3) << 1), ((( tr + 2)&3) << 1), z, b->src_stride, &sse));                                   if ((diag = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr + 2)-rr] + mvcost[1][(  tc + 2)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = diag;                                            br =  tr + 2;                                                 bc =  tc + 2;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       diag = UINT_MAX;;                                    } while (0 != 0); break;
    }

    /* no reason to check the same one again. */
    if (tr == br && tc == bc) break;

    tr = br;
    tc = bc;
  }

  /* TODO: Each subsequent iteration checks at least one point in common
   * with the last iteration could be 2 ( if diag selected)
   */

  /* 1/4 pel */
  while ((--quarteriters) != 0) {
    do {                                                      if (  tc - 1 >= minc &&   tc - 1 <= maxc &&                                                       tr >= minr &&                                                       tr <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr) >> 2) * y_stride + ((   tc - 1) >> 2) - (offset))), y_stride, (((  tc - 1)&3) << 1), ((( tr)&3) << 1), z, b->src_stride, &sse));                                   if ((left = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr)-rr] + mvcost[1][(  tc - 1)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = left;                                            br =  tr;                                                 bc =  tc - 1;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       left = UINT_MAX;;                                    } while (0 != 0);
    do {                                                      if (  tc + 1 >= minc &&   tc + 1 <= maxc &&                                                       tr >= minr &&                                                       tr <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr) >> 2) * y_stride + ((   tc + 1) >> 2) - (offset))), y_stride, (((  tc + 1)&3) << 1), ((( tr)&3) << 1), z, b->src_stride, &sse));                                   if ((right = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr)-rr] + mvcost[1][(  tc + 1)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = right;                                            br =  tr;                                                 bc =  tc + 1;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       right = UINT_MAX;;                                    } while (0 != 0);
    do {                                                      if (  tc >= minc &&   tc <= maxc &&                                                       tr - 1 >= minr &&                                                       tr - 1 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr - 1) >> 2) * y_stride + ((   tc) >> 2) - (offset))), y_stride, (((  tc)&3) << 1), ((( tr - 1)&3) << 1), z, b->src_stride, &sse));                                   if ((up = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr - 1)-rr] + mvcost[1][(  tc)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = up;                                            br =  tr - 1;                                                 bc =  tc;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       up = UINT_MAX;;                                    } while (0 != 0);
    do {                                                      if (  tc >= minc &&   tc <= maxc &&                                                       tr + 1 >= minr &&                                                       tr + 1 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr + 1) >> 2) * y_stride + ((   tc) >> 2) - (offset))), y_stride, (((  tc)&3) << 1), ((( tr + 1)&3) << 1), z, b->src_stride, &sse));                                   if ((down = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr + 1)-rr] + mvcost[1][(  tc)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = down;                                            br =  tr + 1;                                                 bc =  tc;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       down = UINT_MAX;;                                    } while (0 != 0);

    whichdir = (uint)((left < right ? 0 : 1) + (up < down ? 0 : 2));

    switch (whichdir) {
      case 0: do {                                                      if (  tc - 1 >= minc &&   tc - 1 <= maxc &&                                                       tr - 1 >= minr &&                                                       tr - 1 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr - 1) >> 2) * y_stride + ((   tc - 1) >> 2) - (offset))), y_stride, (((  tc - 1)&3) << 1), ((( tr - 1)&3) << 1), z, b->src_stride, &sse));                                   if ((diag = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr - 1)-rr] + mvcost[1][(  tc - 1)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = diag;                                            br =  tr - 1;                                                 bc =  tc - 1;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       diag = UINT_MAX;;                                    } while (0 != 0); break;
      case 1: do {                                                      if (  tc + 1 >= minc &&   tc + 1 <= maxc &&                                                       tr - 1 >= minr &&                                                       tr - 1 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr - 1) >> 2) * y_stride + ((   tc + 1) >> 2) - (offset))), y_stride, (((  tc + 1)&3) << 1), ((( tr - 1)&3) << 1), z, b->src_stride, &sse));                                   if ((diag = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr - 1)-rr] + mvcost[1][(  tc + 1)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = diag;                                            br =  tr - 1;                                                 bc =  tc + 1;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       diag = UINT_MAX;;                                    } while (0 != 0); break;
      case 2: do {                                                      if (  tc - 1 >= minc &&   tc - 1 <= maxc &&                                                       tr + 1 >= minr &&                                                       tr + 1 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr + 1) >> 2) * y_stride + ((   tc - 1) >> 2) - (offset))), y_stride, (((  tc - 1)&3) << 1), ((( tr + 1)&3) << 1), z, b->src_stride, &sse));                                   if ((diag = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr + 1)-rr] + mvcost[1][(  tc - 1)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = diag;                                            br =  tr + 1;                                                 bc =  tc - 1;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       diag = UINT_MAX;;                                    } while (0 != 0); break;
      case 3: do {                                                      if (  tc + 1 >= minc &&   tc + 1 <= maxc &&                                                       tr + 1 >= minr &&                                                       tr + 1 <= maxr)                                                    {                                                         thismse = (int)(vfp->svf((y + ((( tr + 1) >> 2) * y_stride + ((   tc + 1) >> 2) - (offset))), y_stride, (((  tc + 1)&3) << 1), ((( tr + 1)&3) << 1), z, b->src_stride, &sse));                                   if ((diag = ((uint)(((mvcost != null)                                                                             ? ((mvcost[0][( tr + 1)-rr] + mvcost[1][(  tc + 1)-rc]) * error_per_bit + 128) >> 8         : 0) + thismse))) < besterr) {              besterr = diag;                                            br =  tr + 1;                                                 bc =  tc + 1;                                                 *distortion = thismse;                                  *sse1 = sse;                                          }                                                     } else                                                       diag = UINT_MAX;;                                    } while (0 != 0); break;
    }

    /* no reason to check the same one again. */
    if (tr == br && tc == bc) break;

    tr = br;
    tc = bc;
  }

  bestmv->as_mv.row = (short)(clamp(br * 2, SHRT_MIN, SHRT_MAX));
  bestmv->as_mv.col = (short)(clamp(bc * 2, SHRT_MIN, SHRT_MAX));

  if ((abs(bestmv->as_mv.col - ref_mv->as_mv.col) > (MAX_FULL_PEL_VAL << 3)) ||
      (abs(bestmv->as_mv.row - ref_mv->as_mv.row) > (MAX_FULL_PEL_VAL << 3))) {
    return INT_MAX;
  }

  return (int)besterr;
}

    internal static int vp8_find_best_sub_pixel_step(MACROBLOCK* x, BLOCK* b, BLOCKD* d, int_mv* bestmv, int_mv* ref_mv, int error_per_bit, vp8_variance_fn_ptr_t* vfp, int** mvcost, int* distortion, uint* sse1)
    {
  int bestmse = INT_MAX;
  int_mv startmv;
  int_mv this_mv;
  byte* z = (*(b->base_src) + b->src);
  int left; int right; int up; int down; int diag;
  uint sse;
  int whichdir;
  int thismse;
  int y_stride;
  int pre_stride = x->e_mbd.pre.y_stride;
  byte* base_pre = x->e_mbd.pre.y_buffer;

  byte* y = base_pre + d->offset + (bestmv->as_mv.row) * pre_stride +
                     bestmv->as_mv.col;
  y_stride = pre_stride;

  /* central mv */
  bestmv->as_mv.row = (short)(clamp(bestmv->as_mv.row * 8, SHRT_MIN, SHRT_MAX));
  bestmv->as_mv.col = (short)(clamp(bestmv->as_mv.col * 8, SHRT_MIN, SHRT_MAX));
  startmv = *bestmv;

  /* calculate central point error */
  bestmse = (int)(vfp->vf(y, y_stride, z, b->src_stride, sse1));
  *distortion = bestmse;
  bestmse += mv_err_cost(bestmv, ref_mv, mvcost, error_per_bit);

  /* go left then right and check error */
  this_mv.as_mv.row = startmv.as_mv.row;
  this_mv.as_mv.col = ((short)((startmv.as_mv.col - 8) | 4));
  /* "halfpix" horizontal variance */
  thismse = (int)(vfp->svf(y - 1, y_stride, 4, 0, z, b->src_stride, &sse));
  left = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (left < bestmse) {
    *bestmv = this_mv;
    bestmse = left;
    *distortion = thismse;
    *sse1 = sse;
  }

  this_mv.as_mv.col += 8;
  /* "halfpix" horizontal variance */
  thismse = (int)(vfp->svf(y, y_stride, 4, 0, z, b->src_stride, &sse));
  right = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (right < bestmse) {
    *bestmv = this_mv;
    bestmse = right;
    *distortion = thismse;
    *sse1 = sse;
  }

  /* go up then down and check error */
  this_mv.as_mv.col = startmv.as_mv.col;
  this_mv.as_mv.row = ((short)((startmv.as_mv.row - 8) | 4));
  /* "halfpix" vertical variance */
  thismse = (int)(vfp->svf(y - y_stride, y_stride, 0, 4, z, b->src_stride, &sse));
  up = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (up < bestmse) {
    *bestmv = this_mv;
    bestmse = up;
    *distortion = thismse;
    *sse1 = sse;
  }

  this_mv.as_mv.row += 8;
  /* "halfpix" vertical variance */
  thismse = (int)(vfp->svf(y, y_stride, 0, 4, z, b->src_stride, &sse));
  down = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (down < bestmse) {
    *bestmv = this_mv;
    bestmse = down;
    *distortion = thismse;
    *sse1 = sse;
  }

  /* now check 1 more diagonal */
  whichdir = (left < right ? 0 : 1) + (up < down ? 0 : 2);
  this_mv = startmv;

  switch (whichdir) {
    case 0:
      this_mv.as_mv.col = (short)((this_mv.as_mv.col - 8) | 4);
      this_mv.as_mv.row = (short)((this_mv.as_mv.row - 8) | 4);
      /* "halfpix" horizontal/vertical variance */
      thismse =
          (int)(vfp->svf(y - 1 - y_stride, y_stride, 4, 4, z, b->src_stride, &sse));
      break;
    case 1:
      this_mv.as_mv.col += 4;
      this_mv.as_mv.row = (short)((this_mv.as_mv.row - 8) | 4);
      /* "halfpix" horizontal/vertical variance */
      thismse = (int)(vfp->svf(y - y_stride, y_stride, 4, 4, z, b->src_stride, &sse));
      break;
    case 2:
      this_mv.as_mv.col = (short)((this_mv.as_mv.col - 8) | 4);
      this_mv.as_mv.row += 4;
      /* "halfpix" horizontal/vertical variance */
      thismse = (int)(vfp->svf(y - 1, y_stride, 4, 4, z, b->src_stride, &sse));
      break;
    case 3:
    default:
      this_mv.as_mv.col += 4;
      this_mv.as_mv.row += 4;
      /* "halfpix" horizontal/vertical variance */
      thismse = (int)(vfp->svf(y, y_stride, 4, 4, z, b->src_stride, &sse));
      break;
  }

  diag = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (diag < bestmse) {
    *bestmv = this_mv;
    bestmse = diag;
    *distortion = thismse;
    *sse1 = sse;
  }

  /* time to check quarter pels. */
  if (bestmv->as_mv.row < startmv.as_mv.row) y -= y_stride;

  if (bestmv->as_mv.col < startmv.as_mv.col) y--;

  startmv = *bestmv;

  /* go left then right and check error */
  this_mv.as_mv.row = startmv.as_mv.row;

  if ((startmv.as_mv.col & 7) != 0) {
    this_mv.as_mv.col = (short)(startmv.as_mv.col - 2);
    thismse = (int)(vfp->svf(y, y_stride, this_mv.as_mv.col & 7,
                       this_mv.as_mv.row & 7, z, b->src_stride, &sse));
  } else {
    this_mv.as_mv.col = (short)((startmv.as_mv.col - 8) | 6);
    thismse = (int)(vfp->svf(y - 1, y_stride, 6, this_mv.as_mv.row & 7, z,
                       b->src_stride, &sse));
  }

  left = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (left < bestmse) {
    *bestmv = this_mv;
    bestmse = left;
    *distortion = thismse;
    *sse1 = sse;
  }

  this_mv.as_mv.col += 4;
  thismse = (int)(vfp->svf(y, y_stride, this_mv.as_mv.col & 7, this_mv.as_mv.row & 7,
                     z, b->src_stride, &sse));
  right = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (right < bestmse) {
    *bestmv = this_mv;
    bestmse = right;
    *distortion = thismse;
    *sse1 = sse;
  }

  /* go up then down and check error */
  this_mv.as_mv.col = startmv.as_mv.col;

  if ((startmv.as_mv.row & 7) != 0) {
    this_mv.as_mv.row = (short)(startmv.as_mv.row - 2);
    thismse = (int)(vfp->svf(y, y_stride, this_mv.as_mv.col & 7,
                       this_mv.as_mv.row & 7, z, b->src_stride, &sse));
  } else {
    this_mv.as_mv.row = (short)((startmv.as_mv.row - 8) | 6);
    thismse = (int)(vfp->svf(y - y_stride, y_stride, this_mv.as_mv.col & 7, 6, z,
                       b->src_stride, &sse));
  }

  up = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (up < bestmse) {
    *bestmv = this_mv;
    bestmse = up;
    *distortion = thismse;
    *sse1 = sse;
  }

  this_mv.as_mv.row += 4;
  thismse = (int)(vfp->svf(y, y_stride, this_mv.as_mv.col & 7, this_mv.as_mv.row & 7,
                     z, b->src_stride, &sse));
  down = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (down < bestmse) {
    *bestmv = this_mv;
    bestmse = down;
    *distortion = thismse;
    *sse1 = sse;
  }

  /* now check 1 more diagonal */
  whichdir = (left < right ? 0 : 1) + (up < down ? 0 : 2);

  this_mv = startmv;

  switch (whichdir) {
    case 0:

      if ((startmv.as_mv.row & 7) != 0) {
        this_mv.as_mv.row -= 2;

        if ((startmv.as_mv.col & 7) != 0) {
          this_mv.as_mv.col -= 2;
          thismse = (int)(vfp->svf(y, y_stride, this_mv.as_mv.col & 7,
                             this_mv.as_mv.row & 7, z, b->src_stride, &sse));
        } else {
          this_mv.as_mv.col = (short)((startmv.as_mv.col - 8) | 6);
          thismse = (int)(vfp->svf(y - 1, y_stride, 6, this_mv.as_mv.row & 7, z,
                             b->src_stride, &sse));
        }
      } else {
        this_mv.as_mv.row = (short)((startmv.as_mv.row - 8) | 6);

        if ((startmv.as_mv.col & 7) != 0) {
          this_mv.as_mv.col -= 2;
          thismse = (int)(vfp->svf(y - y_stride, y_stride, this_mv.as_mv.col & 7, 6,
                             z, b->src_stride, &sse));
        } else {
          this_mv.as_mv.col = (short)((startmv.as_mv.col - 8) | 6);
          thismse = (int)(vfp->svf(y - y_stride - 1, y_stride, 6, 6, z, b->src_stride,
                             &sse));
        }
      }

      break;
    case 1:
      this_mv.as_mv.col += 2;

      if ((startmv.as_mv.row & 7) != 0) {
        this_mv.as_mv.row -= 2;
        thismse = (int)(vfp->svf(y, y_stride, this_mv.as_mv.col & 7,
                           this_mv.as_mv.row & 7, z, b->src_stride, &sse));
      } else {
        this_mv.as_mv.row = (short)((startmv.as_mv.row - 8) | 6);
        thismse = (int)(vfp->svf(y - y_stride, y_stride, this_mv.as_mv.col & 7, 6, z,
                           b->src_stride, &sse));
      }

      break;
    case 2:
      this_mv.as_mv.row += 2;

      if ((startmv.as_mv.col & 7) != 0) {
        this_mv.as_mv.col -= 2;
        thismse = (int)(vfp->svf(y, y_stride, this_mv.as_mv.col & 7,
                           this_mv.as_mv.row & 7, z, b->src_stride, &sse));
      } else {
        this_mv.as_mv.col = (short)((startmv.as_mv.col - 8) | 6);
        thismse = (int)(vfp->svf(y - 1, y_stride, 6, this_mv.as_mv.row & 7, z,
                           b->src_stride, &sse));
      }

      break;
    case 3:
      this_mv.as_mv.col += 2;
      this_mv.as_mv.row += 2;
      thismse = (int)(vfp->svf(y, y_stride, this_mv.as_mv.col & 7,
                         this_mv.as_mv.row & 7, z, b->src_stride, &sse));
      break;
  }

  diag = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (diag < bestmse) {
    *bestmv = this_mv;
    bestmse = diag;
    *distortion = thismse;
    *sse1 = sse;
  }

  return bestmse;
}

    internal static int vp8_find_best_half_pixel_step(MACROBLOCK* x, BLOCK* b, BLOCKD* d, int_mv* bestmv, int_mv* ref_mv, int error_per_bit, vp8_variance_fn_ptr_t* vfp, int** mvcost, int* distortion, uint* sse1)
    {
  int bestmse = INT_MAX;
  int_mv startmv;
  int_mv this_mv;
  byte* z = (*(b->base_src) + b->src);
  int left; int right; int up; int down; int diag;
  uint sse;
  int whichdir;
  int thismse;
  int y_stride;
  int pre_stride = x->e_mbd.pre.y_stride;
  byte* base_pre = x->e_mbd.pre.y_buffer;

  byte* y = base_pre + d->offset + (bestmv->as_mv.row) * pre_stride +
                     bestmv->as_mv.col;
  y_stride = pre_stride;

  /* central mv */
  bestmv->as_mv.row = (short)(clamp(bestmv->as_mv.row * 8, SHRT_MIN, SHRT_MAX));
  bestmv->as_mv.col = (short)(clamp(bestmv->as_mv.col * 8, SHRT_MIN, SHRT_MAX));
  startmv = *bestmv;

  /* calculate central point error */
  bestmse = (int)(vfp->vf(y, y_stride, z, b->src_stride, sse1));
  *distortion = bestmse;
  bestmse += mv_err_cost(bestmv, ref_mv, mvcost, error_per_bit);

  /* go left then right and check error */
  this_mv.as_mv.row = startmv.as_mv.row;
  this_mv.as_mv.col = ((short)((startmv.as_mv.col - 8) | 4));
  /* "halfpix" horizontal variance */
  thismse = (int)(vfp->svf(y - 1, y_stride, 4, 0, z, b->src_stride, &sse));
  left = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (left < bestmse) {
    *bestmv = this_mv;
    bestmse = left;
    *distortion = thismse;
    *sse1 = sse;
  }

  this_mv.as_mv.col += 8;
  /* "halfpix" horizontal variance */
  thismse = (int)(vfp->svf(y, y_stride, 4, 0, z, b->src_stride, &sse));
  right = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (right < bestmse) {
    *bestmv = this_mv;
    bestmse = right;
    *distortion = thismse;
    *sse1 = sse;
  }

  /* go up then down and check error */
  this_mv.as_mv.col = startmv.as_mv.col;
  this_mv.as_mv.row = ((short)((startmv.as_mv.row - 8) | 4));
  /* "halfpix" vertical variance */
  thismse = (int)(vfp->svf(y - y_stride, y_stride, 0, 4, z, b->src_stride, &sse));
  up = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (up < bestmse) {
    *bestmv = this_mv;
    bestmse = up;
    *distortion = thismse;
    *sse1 = sse;
  }

  this_mv.as_mv.row += 8;
  /* "halfpix" vertical variance */
  thismse = (int)(vfp->svf(y, y_stride, 0, 4, z, b->src_stride, &sse));
  down = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (down < bestmse) {
    *bestmv = this_mv;
    bestmse = down;
    *distortion = thismse;
    *sse1 = sse;
  }

  /* now check 1 more diagonal - */
  whichdir = (left < right ? 0 : 1) + (up < down ? 0 : 2);
  this_mv = startmv;

  switch (whichdir) {
    case 0:
      this_mv.as_mv.col = (short)((this_mv.as_mv.col - 8) | 4);
      this_mv.as_mv.row = (short)((this_mv.as_mv.row - 8) | 4);
      /* "halfpix" horizontal/vertical variance */
      thismse =
          (int)(vfp->svf(y - 1 - y_stride, y_stride, 4, 4, z, b->src_stride, &sse));
      break;
    case 1:
      this_mv.as_mv.col += 4;
      this_mv.as_mv.row = (short)((this_mv.as_mv.row - 8) | 4);
      /* "halfpix" horizontal/vertical variance */
      thismse = (int)(vfp->svf(y - y_stride, y_stride, 4, 4, z, b->src_stride, &sse));
      break;
    case 2:
      this_mv.as_mv.col = (short)((this_mv.as_mv.col - 8) | 4);
      this_mv.as_mv.row += 4;
      /* "halfpix" horizontal/vertical variance */
      thismse = (int)(vfp->svf(y - 1, y_stride, 4, 4, z, b->src_stride, &sse));
      break;
    case 3:
    default:
      this_mv.as_mv.col += 4;
      this_mv.as_mv.row += 4;
      /* "halfpix" horizontal/vertical variance */
      thismse = (int)(vfp->svf(y, y_stride, 4, 4, z, b->src_stride, &sse));
      break;
  }

  diag = thismse + mv_err_cost(&this_mv, ref_mv, mvcost, error_per_bit);

  if (diag < bestmse) {
    *bestmv = this_mv;
    bestmse = diag;
    *distortion = thismse;
    *sse1 = sse;
  }

  return bestmse;
}

    private static readonly A3<MV>* next_chkpts = Tab.Make<A3<MV>, short>(
        -2, 0, -1, -2, 1, -2, -1, -2,
        1, -2, 2, 0, 1, -2, 2, 0,
        1, 2, 2, 0, 1, 2, -1, 2,
        1, 2, -1, 2, -2, 0, -1, 2,
        -2, 0, -1, -2);

    internal static int vp8_hex_search(MACROBLOCK* x, BLOCK* b, BLOCKD* d, int_mv* ref_mv, int_mv* best_mv, int search_param, int sad_per_bit, vp8_variance_fn_ptr_t* vfp, int** mvsadcost, int_mv* center_mv)
    {
  MV* hex = stackalloc MV[6]; hex[0].row = -1; hex[0].col = -2; hex[1].row = 1; hex[1].col = -2; hex[2].row = 2; hex[2].col = 0; hex[3].row = 1; hex[3].col = 2; hex[4].row = -1; hex[4].col = 2; hex[5].row = -2; hex[5].col = 0;
  MV* neighbors = stackalloc MV[4]; neighbors[0].row = 0; neighbors[0].col = -1; neighbors[1].row = -1; neighbors[1].col = 0; neighbors[2].row = 1; neighbors[2].col = 0; neighbors[3].row = 0; neighbors[3].col = 1;
  int i; int j;

  byte* what = (*(b->base_src) + b->src);
  int what_stride = b->src_stride;
  int pre_stride = x->e_mbd.pre.y_stride;
  byte* base_pre = x->e_mbd.pre.y_buffer;

  int in_what_stride = pre_stride;
  int br; int bc;
  int_mv this_mv;
  uint bestsad;
  uint thissad;
  byte* base_offset;
  byte* this_offset;
  int k = -1;
  int all_in;
  int best_site = -1;
  int hex_range = 127;
  int dia_range = 8;

  int_mv fcenter_mv;
  fcenter_mv.as_mv.row = (short)(center_mv->as_mv.row >> 3);
  fcenter_mv.as_mv.col = (short)(center_mv->as_mv.col >> 3);

  /* adjust ref_mv to make sure it is within MV range */
  vp8_clamp_mv(ref_mv, x->mv_col_min, x->mv_col_max, x->mv_row_min,
               x->mv_row_max);
  br = ref_mv->as_mv.row;
  bc = ref_mv->as_mv.col;

  /* Work out the start point for the search */
  base_offset = (byte *)(base_pre + d->offset);
  this_offset = base_offset + (br * (pre_stride)) + bc;
  this_mv.as_mv.row = (short)br;
  this_mv.as_mv.col = (short)bc;
  bestsad = (uint)(vfp->sdf(what, what_stride, this_offset, in_what_stride) +
            mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit));

  _ = search_param;

  /* hex search */
  do {                                              all_in = 1;                                     all_in &= (((br - 2) >= x->mv_row_min) ? 1 : 0);      all_in &= (((br + 2) <= x->mv_row_max) ? 1 : 0);      all_in &= (((bc - 2) >= x->mv_col_min) ? 1 : 0);      all_in &= (((bc + 2) <= x->mv_col_max) ? 1 : 0);    } while (0 != 0);

  if (all_in != 0) {
    for (i = 0; i < 6; ++i) {
      this_mv.as_mv.row = (short)(br + hex[i].row);
      this_mv.as_mv.col = (short)(bc + hex[i].col);
      this_offset = base_offset + (this_mv.as_mv.row * in_what_stride) +
                    this_mv.as_mv.col;
      thissad = vfp->sdf(what, what_stride, this_offset, in_what_stride);
      do {                                                                        if (thissad < bestsad) {                                                    thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit)));        if (thissad < bestsad) {                                                    bestsad = thissad;                                                        best_site = i;                                                          }                                                                       }                                                                       } while (0 != 0);
    }
  } else {
    for (i = 0; i < 6; ++i) {
      this_mv.as_mv.row = (short)(br + hex[i].row);
      this_mv.as_mv.col = (short)(bc + hex[i].col);
      {                                                       if (this_mv.as_mv.col < x->mv_col_min) continue;      if (this_mv.as_mv.col > x->mv_col_max) continue;      if (this_mv.as_mv.row < x->mv_row_min) continue;      if (this_mv.as_mv.row > x->mv_row_max) continue;    }
      this_offset = base_offset + (this_mv.as_mv.row * in_what_stride) +
                    this_mv.as_mv.col;
      thissad = vfp->sdf(what, what_stride, this_offset, in_what_stride);
      do {                                                                        if (thissad < bestsad) {                                                    thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit)));        if (thissad < bestsad) {                                                    bestsad = thissad;                                                        best_site = i;                                                          }                                                                       }                                                                       } while (0 != 0);
    }
  }

  if (best_site == -1) {
    goto cal_neighbors;
  } else {
    br += hex[best_site].row;
    bc += hex[best_site].col;
    k = best_site;
  }

  for (j = 1; j < hex_range; ++j) {
    best_site = -1;
    do {                                              all_in = 1;                                     all_in &= (((br - 2) >= x->mv_row_min) ? 1 : 0);      all_in &= (((br + 2) <= x->mv_row_max) ? 1 : 0);      all_in &= (((bc - 2) >= x->mv_col_min) ? 1 : 0);      all_in &= (((bc + 2) <= x->mv_col_max) ? 1 : 0);    } while (0 != 0);

    if (all_in != 0) {
      for (i = 0; i < 3; ++i) {
        this_mv.as_mv.row = (short)(br + next_chkpts[k][i].row);
        this_mv.as_mv.col = (short)(bc + next_chkpts[k][i].col);
        this_offset = base_offset + (this_mv.as_mv.row * (in_what_stride)) +
                      this_mv.as_mv.col;
        thissad = vfp->sdf(what, what_stride, this_offset, in_what_stride);
        do {                                                                        if (thissad < bestsad) {                                                    thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit)));        if (thissad < bestsad) {                                                    bestsad = thissad;                                                        best_site = i;                                                          }                                                                       }                                                                       } while (0 != 0);
      }
    } else {
      for (i = 0; i < 3; ++i) {
        this_mv.as_mv.row = (short)(br + next_chkpts[k][i].row);
        this_mv.as_mv.col = (short)(bc + next_chkpts[k][i].col);
        {                                                       if (this_mv.as_mv.col < x->mv_col_min) continue;      if (this_mv.as_mv.col > x->mv_col_max) continue;      if (this_mv.as_mv.row < x->mv_row_min) continue;      if (this_mv.as_mv.row > x->mv_row_max) continue;    }
        this_offset = base_offset + (this_mv.as_mv.row * (in_what_stride)) +
                      this_mv.as_mv.col;
        thissad = vfp->sdf(what, what_stride, this_offset, in_what_stride);
        do {                                                                        if (thissad < bestsad) {                                                    thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit)));        if (thissad < bestsad) {                                                    bestsad = thissad;                                                        best_site = i;                                                          }                                                                       }                                                                       } while (0 != 0);
      }
    }

    if (best_site == -1) {
      break;
    } else {
      br += next_chkpts[k][best_site].row;
      bc += next_chkpts[k][best_site].col;
      k += 5 + best_site;
      if (k >= 12) {
        k -= 12;
      } else if (k >= 6) {
        k -= 6;
      }
    }
  }

/* check 4 1-away neighbors */
cal_neighbors:
  for (j = 0; j < dia_range; ++j) {
    best_site = -1;
    do {                                              all_in = 1;                                     all_in &= (((br - 1) >= x->mv_row_min) ? 1 : 0);      all_in &= (((br + 1) <= x->mv_row_max) ? 1 : 0);      all_in &= (((bc - 1) >= x->mv_col_min) ? 1 : 0);      all_in &= (((bc + 1) <= x->mv_col_max) ? 1 : 0);    } while (0 != 0);

    if (all_in != 0) {
      for (i = 0; i < 4; ++i) {
        this_mv.as_mv.row = (short)(br + neighbors[i].row);
        this_mv.as_mv.col = (short)(bc + neighbors[i].col);
        this_offset = base_offset + (this_mv.as_mv.row * (in_what_stride)) +
                      this_mv.as_mv.col;
        thissad = vfp->sdf(what, what_stride, this_offset, in_what_stride);
        do {                                                                        if (thissad < bestsad) {                                                    thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit)));        if (thissad < bestsad) {                                                    bestsad = thissad;                                                        best_site = i;                                                          }                                                                       }                                                                       } while (0 != 0);
      }
    } else {
      for (i = 0; i < 4; ++i) {
        this_mv.as_mv.row = (short)(br + neighbors[i].row);
        this_mv.as_mv.col = (short)(bc + neighbors[i].col);
        {                                                       if (this_mv.as_mv.col < x->mv_col_min) continue;      if (this_mv.as_mv.col > x->mv_col_max) continue;      if (this_mv.as_mv.row < x->mv_row_min) continue;      if (this_mv.as_mv.row > x->mv_row_max) continue;    }
        this_offset = base_offset + (this_mv.as_mv.row * (in_what_stride)) +
                      this_mv.as_mv.col;
        thissad = vfp->sdf(what, what_stride, this_offset, in_what_stride);
        do {                                                                        if (thissad < bestsad) {                                                    thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit)));        if (thissad < bestsad) {                                                    bestsad = thissad;                                                        best_site = i;                                                          }                                                                       }                                                                       } while (0 != 0);
      }
    }

    if (best_site == -1) {
      break;
    } else {
      br += neighbors[best_site].row;
      bc += neighbors[best_site].col;
    }
  }

  best_mv->as_mv.row = (short)br;
  best_mv->as_mv.col = (short)bc;

  return (int)bestsad;
}

    internal static int vp8_diamond_search_sad_c(MACROBLOCK* x, BLOCK* b, BLOCKD* d, int_mv* ref_mv, int_mv* best_mv, int search_param, int sad_per_bit, int* num00, vp8_variance_fn_ptr_t* fn_ptr, int** mvcost, int_mv* center_mv)
    {
  int i; int j; int step;

  byte* what = (*(b->base_src) + b->src);
  int what_stride = b->src_stride;
  byte* in_what;
  int pre_stride = x->e_mbd.pre.y_stride;
  byte* base_pre = x->e_mbd.pre.y_buffer;
  int in_what_stride = pre_stride;
  byte* best_address;

  int tot_steps;
  int_mv this_mv;

  uint bestsad;
  uint thissad;
  int best_site = 0;
  int last_site = 0;

  int ref_row;
  int ref_col;
  int this_row_offset;
  int this_col_offset;
  search_site* ss;

  byte* check_here;

  int** mvsadcost = stackalloc int*[2];
  int_mv fcenter_mv;

  mvsadcost[0] = x->mvsadcost[0];
  mvsadcost[1] = x->mvsadcost[1];
  fcenter_mv.as_mv.row = (short)(center_mv->as_mv.row >> 3);
  fcenter_mv.as_mv.col = (short)(center_mv->as_mv.col >> 3);

  vp8_clamp_mv(ref_mv, x->mv_col_min, x->mv_col_max, x->mv_row_min,
               x->mv_row_max);
  ref_row = ref_mv->as_mv.row;
  ref_col = ref_mv->as_mv.col;
  *num00 = 0;
  best_mv->as_mv.row = (short)ref_row;
  best_mv->as_mv.col = (short)ref_col;

  /* Work out the start point for the search */
  in_what = (byte *)(base_pre + d->offset + (ref_row * pre_stride) +
                              ref_col);
  best_address = in_what;

  /* Check the starting position */
  bestsad = (uint)(fn_ptr->sdf(what, what_stride, in_what, in_what_stride) +
            mvsad_err_cost(best_mv, &fcenter_mv, mvsadcost, sad_per_bit));

  /* search_param determines the length of the initial step and hence
   * the number of iterations 0 = initial step (MAX_FIRST_STEP) pel :
   * 1 = (MAX_FIRST_STEP/2) pel, 2 = (MAX_FIRST_STEP/4) pel... etc.
   */
  ss = &x->ss[search_param * x->searches_per_step];
  tot_steps = (x->ss_count / x->searches_per_step) - search_param;

  i = 1;

  for (step = 0; step < tot_steps; ++step) {
    for (j = 0; j < x->searches_per_step; ++j) {
      /* Trap illegal vectors */
      this_row_offset = best_mv->as_mv.row + ss[i].mv.row;
      this_col_offset = best_mv->as_mv.col + ss[i].mv.col;

      if ((this_col_offset > x->mv_col_min) &&
          (this_col_offset < x->mv_col_max) &&
          (this_row_offset > x->mv_row_min) &&
          (this_row_offset < x->mv_row_max))

      {
        check_here = ss[i].offset + best_address;
        thissad = fn_ptr->sdf(what, what_stride, check_here, in_what_stride);

        if (thissad < bestsad) {
          this_mv.as_mv.row = (short)this_row_offset;
          this_mv.as_mv.col = (short)this_col_offset;
          thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit)));

          if (thissad < bestsad) {
            bestsad = thissad;
            best_site = i;
          }
        }
      }

      i++;
    }

    if (best_site != last_site) {
      best_mv->as_mv.row += ss[best_site].mv.row;
      best_mv->as_mv.col += ss[best_site].mv.col;
      best_address += ss[best_site].offset;
      last_site = best_site;
    } else if (best_address == in_what) {
      (*num00)++;
    }
  }

  this_mv.as_mv.row = (short)(clamp(best_mv->as_mv.row * 8, SHRT_MIN, SHRT_MAX));
  this_mv.as_mv.col = (short)(clamp(best_mv->as_mv.col * 8, SHRT_MIN, SHRT_MAX));

  return (int)(fn_ptr->vf(what, what_stride, best_address, in_what_stride, &thissad) +
         mv_err_cost(&this_mv, center_mv, mvcost, x->errorperbit));
}

    internal static int vp8_full_search_sad(MACROBLOCK* x, BLOCK* b, BLOCKD* d, int_mv* ref_mv, int sad_per_bit, int distance, vp8_variance_fn_ptr_t* fn_ptr, int** mvcost, int_mv* center_mv)
    {
  byte* what = (*(b->base_src) + b->src);
  int what_stride = b->src_stride;
  byte* in_what;
  int pre_stride = x->e_mbd.pre.y_stride;
  byte* base_pre = x->e_mbd.pre.y_buffer;
  int in_what_stride = pre_stride;
  int mv_stride = pre_stride;
  byte* bestaddress;
  int_mv* best_mv = &d->bmi.mv;
  int_mv this_mv;
  uint bestsad;
  uint thissad;
  int r; int c;

  byte* check_here;

  int ref_row = ref_mv->as_mv.row;
  int ref_col = ref_mv->as_mv.col;

  int row_min = ref_row - distance;
  int row_max = ref_row + distance;
  int col_min = ref_col - distance;
  int col_max = ref_col + distance;

  int** mvsadcost = stackalloc int*[2];
  int_mv fcenter_mv;

  mvsadcost[0] = x->mvsadcost[0];
  mvsadcost[1] = x->mvsadcost[1];
  fcenter_mv.as_mv.row = (short)(center_mv->as_mv.row >> 3);
  fcenter_mv.as_mv.col = (short)(center_mv->as_mv.col >> 3);

  /* Work out the mid point for the search */
  in_what = base_pre + d->offset;
  bestaddress = in_what + (ref_row * pre_stride) + ref_col;

  best_mv->as_mv.row = (short)ref_row;
  best_mv->as_mv.col = (short)ref_col;

  /* Baseline value at the centre */
  bestsad = (uint)(fn_ptr->sdf(what, what_stride, bestaddress, in_what_stride) +
            mvsad_err_cost(best_mv, &fcenter_mv, mvsadcost, sad_per_bit));

  /* Apply further limits to prevent us looking using vectors that stretch
   * beyond the UMV border
   */
  if (col_min < x->mv_col_min) col_min = x->mv_col_min;

  if (col_max > x->mv_col_max) col_max = x->mv_col_max;

  if (row_min < x->mv_row_min) row_min = x->mv_row_min;

  if (row_max > x->mv_row_max) row_max = x->mv_row_max;

  for (r = row_min; r < row_max; ++r) {
    this_mv.as_mv.row = (short)r;
    check_here = r * mv_stride + in_what + col_min;

    for (c = col_min; c < col_max; ++c) {
      thissad = fn_ptr->sdf(what, what_stride, check_here, in_what_stride);

      if (thissad < bestsad) {
        this_mv.as_mv.col = (short)c;
        thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, sad_per_bit)));

        if (thissad < bestsad) {
          bestsad = thissad;
          best_mv->as_mv.row = (short)r;
          best_mv->as_mv.col = (short)c;
          bestaddress = check_here;
        }
      }

      check_here++;
    }
  }

  this_mv.as_mv.row = (short)(clamp(best_mv->as_mv.row * 8, SHRT_MIN, SHRT_MAX));
  this_mv.as_mv.col = (short)(clamp(best_mv->as_mv.col * 8, SHRT_MIN, SHRT_MAX));

  return (int)(fn_ptr->vf(what, what_stride, bestaddress, in_what_stride, &thissad) +
         mv_err_cost(&this_mv, center_mv, mvcost, x->errorperbit));
}

    internal static int vp8_refining_search_sad_c(MACROBLOCK* x, BLOCK* b, BLOCKD* d, int_mv* ref_mv, int error_per_bit, int search_range, vp8_variance_fn_ptr_t* fn_ptr, int** mvcost, int_mv* center_mv)
    {
  MV* neighbors = stackalloc MV[4]; neighbors[0].row = -1; neighbors[0].col = 0; neighbors[1].row = 0; neighbors[1].col = -1; neighbors[2].row = 0; neighbors[2].col = 1; neighbors[3].row = 1; neighbors[3].col = 0;
  int i; int j;
  short this_row_offset; short this_col_offset;

  int what_stride = b->src_stride;
  int pre_stride = x->e_mbd.pre.y_stride;
  byte* base_pre = x->e_mbd.pre.y_buffer;
  int in_what_stride = pre_stride;
  byte* what = (*(b->base_src) + b->src);
  byte* best_address = (byte *)(base_pre + d->offset +
                        (ref_mv->as_mv.row * pre_stride) + ref_mv->as_mv.col);
  byte* check_here;
  int_mv this_mv;
  uint bestsad;
  uint thissad;

  int** mvsadcost = stackalloc int*[2];
  int_mv fcenter_mv;

  mvsadcost[0] = x->mvsadcost[0];
  mvsadcost[1] = x->mvsadcost[1];
  fcenter_mv.as_mv.row = (short)(center_mv->as_mv.row >> 3);
  fcenter_mv.as_mv.col = (short)(center_mv->as_mv.col >> 3);

  bestsad = (uint)(fn_ptr->sdf(what, what_stride, best_address, in_what_stride) +
            mvsad_err_cost(ref_mv, &fcenter_mv, mvsadcost, error_per_bit));

  for (i = 0; i < search_range; ++i) {
    int best_site = -1;

    for (j = 0; j < 4; ++j) {
      this_row_offset = (short)(ref_mv->as_mv.row + neighbors[j].row);
      this_col_offset = (short)(ref_mv->as_mv.col + neighbors[j].col);

      if ((this_col_offset > x->mv_col_min) &&
          (this_col_offset < x->mv_col_max) &&
          (this_row_offset > x->mv_row_min) &&
          (this_row_offset < x->mv_row_max)) {
        check_here = (neighbors[j].row) * in_what_stride + neighbors[j].col +
                     best_address;
        thissad = fn_ptr->sdf(what, what_stride, check_here, in_what_stride);

        if (thissad < bestsad) {
          this_mv.as_mv.row = this_row_offset;
          this_mv.as_mv.col = this_col_offset;
          thissad += unchecked((uint)(mvsad_err_cost(&this_mv, &fcenter_mv, mvsadcost, error_per_bit)));

          if (thissad < bestsad) {
            bestsad = thissad;
            best_site = j;
          }
        }
      }
    }

    if (best_site == -1) {
      break;
    } else {
      ref_mv->as_mv.row += neighbors[best_site].row;
      ref_mv->as_mv.col += neighbors[best_site].col;
      best_address += (neighbors[best_site].row) * in_what_stride +
                      neighbors[best_site].col;
    }
  }

  this_mv.as_mv.row = (short)(clamp(ref_mv->as_mv.row * 8, SHRT_MIN, SHRT_MAX));
  this_mv.as_mv.col = (short)(clamp(ref_mv->as_mv.col * 8, SHRT_MIN, SHRT_MAX));

  return (int)(fn_ptr->vf(what, what_stride, best_address, in_what_stride, &thissad) +
         mv_err_cost(&this_mv, center_mv, mvcost, x->errorperbit));
}

}
