//-----------------------------------------------------------------------------
// Filename: restoration.cs
//
// Description: Port of:
//  - av1/common/restoration.h
//  - av1/common/restoration.c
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

internal static unsafe partial class restoration
{
    // ---- restoration.h ----

    /*! @file */

    /*!\cond */

    // Border for Loop restoration buffer
    internal const int AOM_RESTORATION_FRAME_BORDER = 32;

    internal const int RESTORATION_PROC_UNIT_SIZE = 64;

    // Filter stripe grid offset upwards compared to the superblock grid
    internal const int RESTORATION_UNIT_OFFSET = 8;

    internal const int SGRPROJ_BORDER_VERT = 3;
    internal const int SGRPROJ_BORDER_HORZ = 3;

    internal const int WIENER_BORDER_VERT = 2;
    internal const int WIENER_HALFWIN = 3;
    internal const int WIENER_BORDER_HORZ = (WIENER_HALFWIN);

    // RESTORATION_BORDER_VERT determines line buffer requirement for LR.
    // Should be set at the max of SGRPROJ_BORDER_VERT and WIENER_BORDER_VERT.
    // Note the line buffer needed is twice the value of this macro.
    internal const int RESTORATION_BORDER_VERT = (SGRPROJ_BORDER_VERT);

    internal const int RESTORATION_BORDER_HORZ = (SGRPROJ_BORDER_HORZ);

    // How many border pixels do we need for each processing unit?
    internal const int RESTORATION_BORDER = 3;

    // How many rows of deblocked pixels do we save above/below each processing
    // stripe?
    internal const int RESTORATION_CTX_VERT = 2;

    // Additional pixels to the left and right in above/below buffers
    // It is RESTORATION_BORDER_HORZ rounded up to get nicer buffer alignment
    internal const int RESTORATION_EXTRA_HORZ = 4;

    // Pad up to 20 more (may be much less is needed)
    internal const int RESTORATION_PADDING = 20;
    internal const int RESTORATION_PROC_UNIT_PELS = ((RESTORATION_PROC_UNIT_SIZE + RESTORATION_BORDER_HORZ * 2 +      RESTORATION_PADDING) *                                         (RESTORATION_PROC_UNIT_SIZE + RESTORATION_BORDER_VERT * 2 +      RESTORATION_PADDING));

    internal const int RESTORATION_UNITSIZE_MAX = 256;
    internal const int RESTORATION_UNITPELS_HORZ_MAX = (RESTORATION_UNITSIZE_MAX * 3 / 2 + 2 * RESTORATION_BORDER_HORZ + 16);
    internal const int RESTORATION_UNITPELS_VERT_MAX = ((RESTORATION_UNITSIZE_MAX * 3 / 2 + 2 * RESTORATION_BORDER_VERT +      RESTORATION_UNIT_OFFSET));
    internal const int RESTORATION_UNITPELS_MAX = (RESTORATION_UNITPELS_HORZ_MAX * RESTORATION_UNITPELS_VERT_MAX);

    // Two 32-bit buffers needed for the restored versions from two filters
    // TODO(debargha, rupert): Refactor to not need the large tile size to be
    // stored on the decoder side.

    internal const int SGRPROJ_EXTBUF_SIZE = (0);
    internal const int SGRPROJ_PARAMS_BITS = 4;
    internal const int SGRPROJ_PARAMS = (1 << SGRPROJ_PARAMS_BITS);

    // Precision bits for projection
    internal const int SGRPROJ_PRJ_BITS = 7;
    // Restoration precision bits generated higher than source before projection
    internal const int SGRPROJ_RST_BITS = 4;
    // Internal precision bits for core selfguided_restoration
    internal const int SGRPROJ_SGR_BITS = 8;
    internal const int SGRPROJ_SGR = (1 << SGRPROJ_SGR_BITS);

    internal const int SGRPROJ_PRJ_MIN0 = (-(1 << SGRPROJ_PRJ_BITS) * 3 / 4);
    internal const int SGRPROJ_PRJ_MAX0 = (SGRPROJ_PRJ_MIN0 + (1 << SGRPROJ_PRJ_BITS) - 1);
    internal const int SGRPROJ_PRJ_MIN1 = (-(1 << SGRPROJ_PRJ_BITS) / 4);
    internal const int SGRPROJ_PRJ_MAX1 = (SGRPROJ_PRJ_MIN1 + (1 << SGRPROJ_PRJ_BITS) - 1);

    internal const int SGRPROJ_PRJ_SUBEXP_K = 4;

    internal const int SGRPROJ_BITS = (SGRPROJ_PRJ_BITS * 2 + SGRPROJ_PARAMS_BITS);

    internal const int MAX_RADIUS = 2;
    internal const int MAX_NELEM = ((2 * MAX_RADIUS + 1) * (2 * MAX_RADIUS + 1));
    internal const int SGRPROJ_MTABLE_BITS = 20;
    internal const int SGRPROJ_RECIP_BITS = 12;

    internal const int WIENER_HALFWIN1 = (WIENER_HALFWIN + 1);
    internal const int WIENER_WIN = (2 * WIENER_HALFWIN + 1);
    internal const int WIENER_WIN2 = ((WIENER_WIN) * (WIENER_WIN));
    internal const int WIENER_TMPBUF_SIZE = (0);
    internal const int WIENER_EXTBUF_SIZE = (0);

    // If WIENER_WIN_CHROMA == WIENER_WIN - 2, that implies 5x5 filters are used for
    // chroma. To use 7x7 for chroma set WIENER_WIN_CHROMA to WIENER_WIN.
    internal const int WIENER_WIN_CHROMA = (WIENER_WIN - 2);
    internal const int WIENER_WIN_REDUCED = (WIENER_WIN - 2);
    internal const int WIENER_WIN2_CHROMA = ((WIENER_WIN_CHROMA) * (WIENER_WIN_CHROMA));
    internal const int WIENER_STATS_DOWNSAMPLE_FACTOR = 4;

    internal const int WIENER_FILT_PREC_BITS = 7;
    internal const int WIENER_FILT_STEP = (1 << WIENER_FILT_PREC_BITS);

    // Central values for the taps
    internal const int WIENER_FILT_TAP0_MIDV = (3);
    internal const int WIENER_FILT_TAP1_MIDV = (-7);
    internal const int WIENER_FILT_TAP2_MIDV = (15);
    internal const int WIENER_FILT_TAP3_MIDV = (WIENER_FILT_STEP - 2 * (WIENER_FILT_TAP0_MIDV + WIENER_FILT_TAP1_MIDV +                             WIENER_FILT_TAP2_MIDV));

    internal const int WIENER_FILT_TAP0_BITS = 4;
    internal const int WIENER_FILT_TAP1_BITS = 5;
    internal const int WIENER_FILT_TAP2_BITS = 6;

    internal const int WIENER_FILT_BITS = ((WIENER_FILT_TAP0_BITS + WIENER_FILT_TAP1_BITS + WIENER_FILT_TAP2_BITS) * 2);

    internal const int WIENER_FILT_TAP0_MINV = (WIENER_FILT_TAP0_MIDV - (1 << WIENER_FILT_TAP0_BITS) / 2);
    internal const int WIENER_FILT_TAP1_MINV = (WIENER_FILT_TAP1_MIDV - (1 << WIENER_FILT_TAP1_BITS) / 2);
    internal const int WIENER_FILT_TAP2_MINV = (WIENER_FILT_TAP2_MIDV - (1 << WIENER_FILT_TAP2_BITS) / 2);

    internal const int WIENER_FILT_TAP0_MAXV = (WIENER_FILT_TAP0_MIDV - 1 + (1 << WIENER_FILT_TAP0_BITS) / 2);
    internal const int WIENER_FILT_TAP1_MAXV = (WIENER_FILT_TAP1_MIDV - 1 + (1 << WIENER_FILT_TAP1_BITS) / 2);
    internal const int WIENER_FILT_TAP2_MAXV = (WIENER_FILT_TAP2_MIDV - 1 + (1 << WIENER_FILT_TAP2_BITS) / 2);

    internal const int WIENER_FILT_TAP0_SUBEXP_K = 1;
    internal const int WIENER_FILT_TAP1_SUBEXP_K = 2;
    internal const int WIENER_FILT_TAP2_SUBEXP_K = 3;

    // Max of SGRPROJ_TMPBUF_SIZE, DOMAINTXFMRF_TMPBUF_SIZE, WIENER_TMPBUF_SIZE

    // Max of SGRPROJ_EXTBUF_SIZE, WIENER_EXTBUF_SIZE
    internal const int RESTORATION_EXTBUF_SIZE = (WIENER_EXTBUF_SIZE);

    // Check the assumptions of the existing code

    /*!\endcond */

    /*!\brief Parameters related to Restoration Unit Info */

    /*!\cond */

    // A restoration line buffer needs space for two lines plus a horizontal filter
    // margin of RESTORATION_EXTRA_HORZ on each side.
    internal const int RESTORATION_LINEBUFFER_WIDTH = (RESTORATION_UNITSIZE_MAX * 3 / 2 + 2 * RESTORATION_EXTRA_HORZ);

    /*!\endcond */

    /*!\brief Parameters related to Restoration Stripe boundaries */

    /*!\brief Parameters related to Restoration Info */

    /*!\cond */

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_default_sgrproj(SgrprojInfo* sgrproj_info)
    {
  sgrproj_info->xqd[0] = (SGRPROJ_PRJ_MIN0 + SGRPROJ_PRJ_MAX0) / 2;
  sgrproj_info->xqd[1] = (SGRPROJ_PRJ_MIN1 + SGRPROJ_PRJ_MAX1) / 2;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void set_default_wiener(WienerInfo* wiener_info)
    {
  wiener_info->vfilter[0] = wiener_info->hfilter[0] = WIENER_FILT_TAP0_MIDV;
  wiener_info->vfilter[1] = wiener_info->hfilter[1] = WIENER_FILT_TAP1_MIDV;
  wiener_info->vfilter[2] = wiener_info->hfilter[2] = WIENER_FILT_TAP2_MIDV;
  wiener_info->vfilter[WIENER_HALFWIN] = wiener_info->hfilter[WIENER_HALFWIN] =
      -2 *
      (WIENER_FILT_TAP2_MIDV + WIENER_FILT_TAP1_MIDV + WIENER_FILT_TAP0_MIDV);
  wiener_info->vfilter[4] = wiener_info->hfilter[4] = WIENER_FILT_TAP2_MIDV;
  wiener_info->vfilter[5] = wiener_info->hfilter[5] = WIENER_FILT_TAP1_MIDV;
  wiener_info->vfilter[6] = wiener_info->hfilter[6] = WIENER_FILT_TAP0_MIDV;
}




    /*!\endcond */

    /*!\brief Function for applying loop restoration filter to a single unit.
     *
     * \ingroup in_loop_restoration
     * This function applies the loop restoration filter to a single
     * loop restoration unit.
     *
     * \param[in]       limits        Limits of the unit
     * \param[in]       rui           The parameters to use for this unit and its
     *                                coefficients
     * \param[in]       rsb           Deblocked pixels to use for stripe boundaries
     * \param[in]       rlbs          Space to use as a scratch buffer
     * \param[in]       ss_x          Horizontal subsampling for plane
     * \param[in]       ss_y          Vertical subsampling for plane
     * \param[in]       plane_w       Width of the current plane
     * \param[in]       plane_h       Height of the current plane
     * \param[in]       highbd        Whether high bitdepth pipeline is used
     * \param[in]       bit_depth     Bit-depth of the video
     * \param[in]       data8         Frame data (pointing at the top-left corner of
     *                                the frame, not the restoration unit).
     * \param[in]       stride        Stride of \c data8
     * \param[out]      dst8          Buffer where the results will be written. Like
     *                                \c data8, \c dst8 should point at the top-left
     *                                corner of the frame
     * \param[in]       dst_stride    Stride of \c dst8
     * \param[in]       tmpbuf        Scratch buffer used by the sgrproj filter
     *                                which should be at least SGRPROJ_TMPBUF_SIZE
     *                                big.
     * \param[in]       optimized_lr  Whether to use fast optimized Loop Restoration
     * \param[in,out]   error_info    Error info for reporting errors
     *
     * \remark Nothing is returned. Instead, the filtered unit is output in
     * \c dst8 at the proper restoration unit offset.
     */

    /*!\brief Function for applying loop restoration filter to a frame
     *
     * \ingroup in_loop_restoration
     * This function applies the loop restoration filter to a frame.
     *
     * \param[in,out]   frame         Compressed frame buffer
     * \param[in,out]   cm            Pointer to top level common structure
     * \param[in]       optimized_lr  Whether to use fast optimized Loop Restoration
     * \param[in]       lr_ctxt       Loop restoration context
     *
     * \remark Nothing is returned. Instead, the filtered frame is output in
     * \c frame.
     */
    /*!\cond */

    // Return 1 iff the block at mi_row, mi_col with size bsize is a
    // top-level superblock containing the top-left corner of at least one
    // loop restoration unit.
    //
    // If the block is a top-level superblock, the function writes to
    // *rcol0, *rcol1, *rrow0, *rrow1. This means that the parameters for all
    // restoration units in the rectangle [*rcol0, *rcol1) x [*rrow0, *rrow1)
    // are signaled in this superblock.

    /*!\endcond */

    // ---- restoration.c ----
    private static readonly nint* loop_restoration_copy_planes_copy_funs = Tab.Make<nint, nint>(   // fn table of copy_fun
        (nint)((copy_fun)(&aom_yv12_partial_coloc_copy_y_c)), (nint)((copy_fun)(&aom_yv12_partial_coloc_copy_u_c)), (nint)((copy_fun)(&aom_yv12_partial_coloc_copy_v_c)));

    // The 's' values are calculated based on original 'r' and 'e' values in the
    // spec using GenSgrprojVtable().
    // Note: Setting r = 0 skips the filter; with corresponding s = -1 (invalid).
    internal static readonly sgr_params_type* av1_sgr_params = Tab.Make<sgr_params_type, int>(
        2, 1, 140, 3236, 2, 1, 112, 2158,
        2, 1, 93, 1618, 2, 1, 80, 1438,
        2, 1, 70, 1295, 2, 1, 58, 1177,
        2, 1, 47, 1079, 2, 1, 37, 996,
        2, 1, 30, 925, 2, 1, 25, 863,
        0, 1, -1, 2589, 0, 1, -1, 1618,
        0, 1, -1, 1177, 0, 1, -1, 925,
        2, 0, 56, -1, 2, 0, 22, -1);

    internal static void av1_get_upsampled_plane_size(AV1_COMMON* cm, int is_uv, int* plane_w, int* plane_h)
    {
  int ss_x = (((is_uv != 0) && ((cm->seq_params->subsampling_x) != 0)) ? 1 : 0);
  int ss_y = (((is_uv != 0) && ((cm->seq_params->subsampling_y) != 0)) ? 1 : 0);
  *plane_w = ROUND_POWER_OF_TWO(cm->superres_upscaled_width, ss_x);
  *plane_h = ROUND_POWER_OF_TWO(cm->height, ss_y);
}

    // Count horizontal or vertical units in a plane (use a width or height for
    // plane_size, respectively). We basically want to divide the plane size by the
    // size of a restoration unit. Rather than rounding up unconditionally as you
    // might expect, we round to nearest, which models the way a right or bottom
    // restoration unit can extend to up to 150% its normal width or height.
    //
    // The max with 1 is to deal with small frames, which may be smaller than
    // half of an LR unit in size.
    internal static int av1_lr_count_units(int unit_size, int plane_size)
    {
  return AOMMAX((plane_size + (unit_size >> 1)) / unit_size, 1);
}

    internal static void av1_alloc_restoration_struct(AV1_COMMON* cm, RestorationInfo* rsi, int is_uv)
    {
  int plane_w; int plane_h;
  av1_get_upsampled_plane_size(cm, is_uv, &plane_w, &plane_h);

  int unit_size = rsi->restoration_unit_size;
  int horz_units = av1_lr_count_units(unit_size, plane_w);
  int vert_units = av1_lr_count_units(unit_size, plane_h);

  rsi->num_rest_units = horz_units * vert_units;
  rsi->horz_units = horz_units;
  rsi->vert_units = vert_units;

  aom_free(rsi->unit_info);
  { Debug.Assert(((cm)->error)->setjmp != 0); rsi->unit_info = (RestorationUnitInfo *)aom_memalign( 16, sizeof(RestorationUnitInfo) * rsi->num_rest_units); if (rsi->unit_info == null) aom_internal_error((cm)->error, AOM_CODEC_MEM_ERROR, "Failed to allocate rsi->unit_info"); }
}

    internal static void av1_free_restoration_struct(RestorationInfo* rst_info)
    {
  aom_free(rst_info->unit_info);
  rst_info->unit_info = null;
}

    internal static void av1_loop_restoration_precal()
    {
}

    private static void extend_frame_lowbd(uint8_t* data, int width, int height, ptrdiff_t stride, int border_horz, int border_vert)
    {
  uint8_t* data_p;
  int i;
  for (i = 0; i < height; ++i) {
    data_p = data + i * stride;
    memset(data_p - border_horz, data_p[0], border_horz);
    memset(data_p + width, data_p[width - 1], border_horz);
  }
  data_p = data - border_horz;
  for (i = -border_vert; i < 0; ++i) {
    memcpy(data_p + i * stride, data_p, width + 2 * border_horz);
  }
  for (i = height; i < height + border_vert; ++i) {
    memcpy(data_p + i * stride, data_p + (height - 1) * stride,
           width + 2 * border_horz);
  }
}

    internal static void av1_extend_frame(uint8_t* data, int width, int height, int stride, int border_horz, int border_vert, int highbd)
    {
  _ = highbd;
  extend_frame_lowbd(data, width, height, stride, border_horz, border_vert);
}

    private static void copy_rest_unit_lowbd(int width, int height, uint8_t* src, int src_stride, uint8_t* dst, int dst_stride)
    {
  for (int i = 0; i < height; ++i)
    memcpy(dst + i * dst_stride, src + i * src_stride, width);
}

    private static void copy_rest_unit(int width, int height, uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int highbd)
    {
  _ = highbd;
  copy_rest_unit_lowbd(width, height, src, src_stride, dst, dst_stride);
}

    // With striped loop restoration, the filtering for each 64-pixel stripe gets
    // most of its input from the output of CDEF (stored in data8), but we need to
    // fill out a border of 3 pixels above/below the stripe according to the
    // following rules:
    //
    // * At the top and bottom of the frame, we copy the outermost row of CDEF
    //   pixels three times. This extension is done by a call to av1_extend_frame()
    //   at the start of the loop restoration process, so the value of
    //   copy_above/copy_below doesn't strictly matter.
    //
    // * All other boundaries are stripe boundaries within the frame. In that case,
    //   we take 2 rows of deblocked pixels and extend them to 3 rows of context.
    private static void get_stripe_boundary_info(RestorationTileLimits* limits, int plane_w, int plane_h, int ss_y, int* copy_above, int* copy_below)
    {
  _ = plane_w;

  *copy_above = 1;
  *copy_below = 1;

  int full_stripe_height = RESTORATION_PROC_UNIT_SIZE >> ss_y;
  int runit_offset = RESTORATION_UNIT_OFFSET >> ss_y;

  int first_stripe_in_plane = ((limits->v_start == 0) ? 1 : 0);
  int this_stripe_height = full_stripe_height - ((first_stripe_in_plane != 0) ? runit_offset : 0);
  int last_stripe_in_plane = ((limits->v_start + this_stripe_height >= plane_h) ? 1 : 0);

  if (first_stripe_in_plane != 0) *copy_above = 0;
  if (last_stripe_in_plane != 0) *copy_below = 0;
}

    // Overwrite the border pixels around a processing stripe so that the conditions
    // listed above get_stripe_boundary_info() are preserved.
    // We save the pixels which get overwritten into a temporary buffer, so that
    // they can be restored by restore_processing_stripe_boundary() after we've
    // processed the stripe.
    //
    // limits gives the rectangular limits of the remaining stripes for the current
    // restoration unit. rsb is the stored stripe boundaries (taken from either
    // deblock or CDEF output as necessary).
    private static void setup_processing_stripe_boundary(RestorationTileLimits* limits, RestorationStripeBoundaries* rsb, int rsb_row, int use_highbd, int h, uint8_t* data8, int data_stride, RestorationLineBuffers* rlbs, int copy_above, int copy_below, int opt)
    {
  // Offsets within the line buffers. The buffer logically starts at column
  // -RESTORATION_EXTRA_HORZ so the 1st column (at x0 - RESTORATION_EXTRA_HORZ)
  // has column x0 in the buffer.
  int buf_stride = rsb->stripe_boundary_stride;
  int buf_x0_off = limits->h_start;
  int line_width = (limits->h_end - limits->h_start) + 2 * RESTORATION_EXTRA_HORZ;
  int line_size = line_width << use_highbd;

  int data_x0 = limits->h_start - RESTORATION_EXTRA_HORZ;

  // Replace RESTORATION_BORDER pixels above the top of the stripe
  // We expand RESTORATION_CTX_VERT=2 lines from rsb->stripe_boundary_above
  // to fill RESTORATION_BORDER=3 lines of above pixels. This is done by
  // duplicating the topmost of the 2 lines (see the AOMMAX call when
  // calculating src_row, which gets the values 0, 0, 1 for i = -3, -2, -1).
  if (opt == 0) {
    if (copy_above != 0) {
      uint8_t* data8_tl = data8 + data_x0 + limits->v_start * data_stride;

      for (int i = -RESTORATION_BORDER; i < 0; ++i) {
        int buf_row = rsb_row + AOMMAX(i + RESTORATION_CTX_VERT, 0);
        int buf_off = buf_x0_off + buf_row * buf_stride;
        uint8_t* buf = rsb->stripe_boundary_above + (buf_off << use_highbd);
        uint8_t* dst8 = data8_tl + i * data_stride;
        // Save old pixels, then replace with data from stripe_boundary_above
        memcpy((void*)&(rlbs->tmp_save_above[i + RESTORATION_BORDER]),
               (((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), (nuint)line_size);
        memcpy((((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), buf, line_size);
      }
    }

    // Replace RESTORATION_BORDER pixels below the bottom of the stripe.
    // The second buffer row is repeated, so src_row gets the values 0, 1, 1
    // for i = 0, 1, 2.
    if (copy_below != 0) {
      int stripe_end = limits->v_start + h;
      uint8_t* data8_bl = data8 + data_x0 + stripe_end * data_stride;

      for (int i = 0; i < RESTORATION_BORDER; ++i) {
        int buf_row = rsb_row + AOMMIN(i, RESTORATION_CTX_VERT - 1);
        int buf_off = buf_x0_off + buf_row * buf_stride;
        uint8_t* src = rsb->stripe_boundary_below + (buf_off << use_highbd);

        uint8_t* dst8 = data8_bl + i * data_stride;
        // Save old pixels, then replace with data from stripe_boundary_below
        memcpy((void*)&(rlbs->tmp_save_below[i]), (((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), (nuint)line_size);
        memcpy((((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), src, line_size);
      }
    }
  } else {
    if (copy_above != 0) {
      uint8_t* data8_tl = data8 + data_x0 + limits->v_start * data_stride;

      // Only save and overwrite i=-RESTORATION_BORDER line.
      uint8_t* dst8 = data8_tl + (-RESTORATION_BORDER) * data_stride;
      // Save old pixels, then replace with data from stripe_boundary_above
      memcpy((void*)&(rlbs->tmp_save_above[0]), (((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), (nuint)line_size);
      memcpy((((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)),
             (((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR(
                      data8_tl + (-RESTORATION_BORDER + 1) * data_stride) : (
                      data8_tl + (-RESTORATION_BORDER + 1) * data_stride)),
             line_size);
    }

    if (copy_below != 0) {
      int stripe_end = limits->v_start + h;
      uint8_t* data8_bl = data8 + data_x0 + stripe_end * data_stride;

      // Only save and overwrite i=2 line.
      uint8_t* dst8 = data8_bl + 2 * data_stride;
      // Save old pixels, then replace with data from stripe_boundary_below
      memcpy((void*)&(rlbs->tmp_save_below[2]), (((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), (nuint)line_size);
      memcpy((((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)),
             (((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( data8_bl + (2 - 1) * data_stride) : ( data8_bl + (2 - 1) * data_stride)), line_size);
    }
  }
}

    // Once a processing stripe is finished, this function sets the boundary
    // pixels which were overwritten by setup_processing_stripe_boundary()
    // back to their original values
    private static void restore_processing_stripe_boundary(RestorationTileLimits* limits, RestorationLineBuffers* rlbs, int use_highbd, int h, uint8_t* data8, int data_stride, int copy_above, int copy_below, int opt)
    {
  int line_width = (limits->h_end - limits->h_start) + 2 * RESTORATION_EXTRA_HORZ;
  int line_size = line_width << use_highbd;

  int data_x0 = limits->h_start - RESTORATION_EXTRA_HORZ;

  if (opt == 0) {
    if (copy_above != 0) {
      uint8_t* data8_tl = data8 + data_x0 + limits->v_start * data_stride;
      for (int i = -RESTORATION_BORDER; i < 0; ++i) {
        uint8_t* dst8 = data8_tl + i * data_stride;
        memcpy((((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)),
               (void*)&(rlbs->tmp_save_above[i + RESTORATION_BORDER]), (nuint)line_size);
      }
    }

    if (copy_below != 0) {
      int stripe_bottom = limits->v_start + h;
      uint8_t* data8_bl = data8 + data_x0 + stripe_bottom * data_stride;

      for (int i = 0; i < RESTORATION_BORDER; ++i) {
        if (stripe_bottom + i >= limits->v_end + RESTORATION_BORDER) break;

        uint8_t* dst8 = data8_bl + i * data_stride;
        memcpy((((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), (void*)&(rlbs->tmp_save_below[i]), (nuint)line_size);
      }
    }
  } else {
    if (copy_above != 0) {
      uint8_t* data8_tl = data8 + data_x0 + limits->v_start * data_stride;

      // Only restore i=-RESTORATION_BORDER line.
      uint8_t* dst8 = data8_tl + (-RESTORATION_BORDER) * data_stride;
      memcpy((((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), (void*)&(rlbs->tmp_save_above[0]), (nuint)line_size);
    }

    if (copy_below != 0) {
      int stripe_bottom = limits->v_start + h;
      uint8_t* data8_bl = data8 + data_x0 + stripe_bottom * data_stride;

      // Only restore i=2 line.
      if (stripe_bottom + 2 < limits->v_end + RESTORATION_BORDER) {
        uint8_t* dst8 = data8_bl + 2 * data_stride;
        memcpy((((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( dst8) : ( dst8)), (void*)&(rlbs->tmp_save_below[2]), (nuint)line_size);
      }
    }
  }
}

    private static void wiener_filter_stripe(RestorationUnitInfo* rui, int stripe_width, int stripe_height, int procunit_width, uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int32_t* tmpbuf, int bit_depth, aom_internal_error_info* error_info)
    {
  _ = tmpbuf;
  _ = bit_depth;
  _ = error_info;
  Debug.Assert(bit_depth == 8);
  WienerConvolveParams conv_params = get_conv_params_wiener(8);

  for (int j = 0; j < stripe_width; j += procunit_width) {
    int w = AOMMIN(procunit_width, (stripe_width - j + 15) & ~15);
    uint8_t* src_p = src + j;
    uint8_t* dst_p = dst + j;
    av1_wiener_convolve_add_src_simd(
        src_p, src_stride, dst_p, dst_stride, (short*)&(rui->wiener_info.hfilter), 16,
        (short*)&(rui->wiener_info.vfilter), 16, w, stripe_height, &conv_params);
  }
}

    /* Calculate windowed sums (if sqr=0) or sums of squares (if sqr=1)
       over the input. The window is of size (2r + 1)x(2r + 1), and we
       specialize to r = 1, 2, 3. A default function is used for r > 3.
    
       Each loop follows the same format: We keep a window's worth of input
       in individual variables and select data out of that as appropriate.
    */
    private static void boxsum1(int32_t* src, int width, int height, int src_stride, int sqr, int32_t* dst, int dst_stride)
    {
  int i; int j; int a; int b; int c;
  Debug.Assert(width > 2 * SGRPROJ_BORDER_HORZ);
  Debug.Assert(height > 2 * SGRPROJ_BORDER_VERT);

  // Vertical sum over 3-pixel regions, from src into dst.
  if (sqr == 0) {
    for (j = 0; j < width; ++j) {
      a = src[j];
      b = src[src_stride + j];
      c = src[2 * src_stride + j];

      dst[j] = a + b;
      for (i = 1; i < height - 2; ++i) {
        // Loop invariant: At the start of each iteration,
        // a = src[(i - 1) * src_stride + j]
        // b = src[(i    ) * src_stride + j]
        // c = src[(i + 1) * src_stride + j]
        dst[i * dst_stride + j] = a + b + c;
        a = b;
        b = c;
        c = src[(i + 2) * src_stride + j];
      }
      dst[i * dst_stride + j] = a + b + c;
      dst[(i + 1) * dst_stride + j] = b + c;
    }
  } else {
    for (j = 0; j < width; ++j) {
      a = src[j] * src[j];
      b = src[src_stride + j] * src[src_stride + j];
      c = src[2 * src_stride + j] * src[2 * src_stride + j];

      dst[j] = a + b;
      for (i = 1; i < height - 2; ++i) {
        dst[i * dst_stride + j] = a + b + c;
        a = b;
        b = c;
        c = src[(i + 2) * src_stride + j] * src[(i + 2) * src_stride + j];
      }
      dst[i * dst_stride + j] = a + b + c;
      dst[(i + 1) * dst_stride + j] = b + c;
    }
  }

  // Horizontal sum over 3-pixel regions of dst
  for (i = 0; i < height; ++i) {
    a = dst[i * dst_stride];
    b = dst[i * dst_stride + 1];
    c = dst[i * dst_stride + 2];

    dst[i * dst_stride] = a + b;
    for (j = 1; j < width - 2; ++j) {
      // Loop invariant: At the start of each iteration,
      // a = src[i * src_stride + (j - 1)]
      // b = src[i * src_stride + (j    )]
      // c = src[i * src_stride + (j + 1)]
      dst[i * dst_stride + j] = a + b + c;
      a = b;
      b = c;
      c = dst[i * dst_stride + (j + 2)];
    }
    dst[i * dst_stride + j] = a + b + c;
    dst[i * dst_stride + (j + 1)] = b + c;
  }
}

    private static void boxsum2(int32_t* src, int width, int height, int src_stride, int sqr, int32_t* dst, int dst_stride)
    {
  int i; int j; int a; int b; int c; int d; int e;
  Debug.Assert(width > 2 * SGRPROJ_BORDER_HORZ);
  Debug.Assert(height > 2 * SGRPROJ_BORDER_VERT);

  // Vertical sum over 5-pixel regions, from src into dst.
  if (sqr == 0) {
    for (j = 0; j < width; ++j) {
      a = src[j];
      b = src[src_stride + j];
      c = src[2 * src_stride + j];
      d = src[3 * src_stride + j];
      e = src[4 * src_stride + j];

      dst[j] = a + b + c;
      dst[dst_stride + j] = a + b + c + d;
      for (i = 2; i < height - 3; ++i) {
        // Loop invariant: At the start of each iteration,
        // a = src[(i - 2) * src_stride + j]
        // b = src[(i - 1) * src_stride + j]
        // c = src[(i    ) * src_stride + j]
        // d = src[(i + 1) * src_stride + j]
        // e = src[(i + 2) * src_stride + j]
        dst[i * dst_stride + j] = a + b + c + d + e;
        a = b;
        b = c;
        c = d;
        d = e;
        e = src[(i + 3) * src_stride + j];
      }
      dst[i * dst_stride + j] = a + b + c + d + e;
      dst[(i + 1) * dst_stride + j] = b + c + d + e;
      dst[(i + 2) * dst_stride + j] = c + d + e;
    }
  } else {
    for (j = 0; j < width; ++j) {
      a = src[j] * src[j];
      b = src[src_stride + j] * src[src_stride + j];
      c = src[2 * src_stride + j] * src[2 * src_stride + j];
      d = src[3 * src_stride + j] * src[3 * src_stride + j];
      e = src[4 * src_stride + j] * src[4 * src_stride + j];

      dst[j] = a + b + c;
      dst[dst_stride + j] = a + b + c + d;
      for (i = 2; i < height - 3; ++i) {
        dst[i * dst_stride + j] = a + b + c + d + e;
        a = b;
        b = c;
        c = d;
        d = e;
        e = src[(i + 3) * src_stride + j] * src[(i + 3) * src_stride + j];
      }
      dst[i * dst_stride + j] = a + b + c + d + e;
      dst[(i + 1) * dst_stride + j] = b + c + d + e;
      dst[(i + 2) * dst_stride + j] = c + d + e;
    }
  }

  // Horizontal sum over 5-pixel regions of dst
  for (i = 0; i < height; ++i) {
    a = dst[i * dst_stride];
    b = dst[i * dst_stride + 1];
    c = dst[i * dst_stride + 2];
    d = dst[i * dst_stride + 3];
    e = dst[i * dst_stride + 4];

    dst[i * dst_stride] = a + b + c;
    dst[i * dst_stride + 1] = a + b + c + d;
    for (j = 2; j < width - 3; ++j) {
      // Loop invariant: At the start of each iteration,
      // a = src[i * src_stride + (j - 2)]
      // b = src[i * src_stride + (j - 1)]
      // c = src[i * src_stride + (j    )]
      // d = src[i * src_stride + (j + 1)]
      // e = src[i * src_stride + (j + 2)]
      dst[i * dst_stride + j] = a + b + c + d + e;
      a = b;
      b = c;
      c = d;
      d = e;
      e = dst[i * dst_stride + (j + 3)];
    }
    dst[i * dst_stride + j] = a + b + c + d + e;
    dst[i * dst_stride + (j + 1)] = b + c + d + e;
    dst[i * dst_stride + (j + 2)] = c + d + e;
  }
}

    private static void boxsum(int32_t* src, int width, int height, int src_stride, int r, int sqr, int32_t* dst, int dst_stride)
    {
  if (r == 1)
    boxsum1(src, width, height, src_stride, sqr, dst, dst_stride);
  else if (r == 2)
    boxsum2(src, width, height, src_stride, sqr, dst, dst_stride);
  else
    Debug.Assert(false, "Invalid value of r in self-guided filter");
}

    internal static void av1_decode_xq(int* xqd, int* xq, sgr_params_type* @params)
    {
  if (@params->r[0] == 0) {
    xq[0] = 0;
    xq[1] = (1 << SGRPROJ_PRJ_BITS) - xqd[1];
  } else if (@params->r[1] == 0) {
    xq[0] = xqd[0];
    xq[1] = 0;
  } else {
    xq[0] = xqd[0];
    xq[1] = (1 << SGRPROJ_PRJ_BITS) - xq[0] - xqd[1];
  }
}

    internal static readonly int32_t* av1_x_by_xplus1 = Tab.I32(
        1, 128, 171, 192, 205, 213, 219, 224, 228, 230, 233, 235, 236, 238, 239, 240,
        241, 242, 243, 243, 244, 244, 245, 245, 246, 246, 247, 247, 247, 247, 248, 248,
        248, 248, 249, 249, 249, 249, 249, 250, 250, 250, 250, 250, 250, 250, 251, 251,
        251, 251, 251, 251, 251, 251, 251, 251, 252, 252, 252, 252, 252, 252, 252, 252,
        252, 252, 252, 252, 252, 252, 252, 252, 252, 253, 253, 253, 253, 253, 253, 253,
        253, 253, 253, 253, 253, 253, 253, 253, 253, 253, 253, 253, 253, 253, 253, 253,
        253, 253, 253, 253, 253, 253, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254,
        254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254,
        254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254,
        254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 254,
        254, 254, 254, 254, 254, 254, 254, 254, 254, 254, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
        255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 256);

    internal static readonly int32_t* av1_one_by_x = Tab.I32(
        4096, 2048, 1365, 1024, 819, 683, 585, 512, 455, 410, 372, 341, 315, 293, 273, 256,
        241, 228, 216, 205, 195, 186, 178, 171, 164);

    private static void calculate_intermediate_result(int32_t* dgd, int width, int height, int dgd_stride, int bit_depth, int sgr_params_idx, int radius_idx, int pass, int32_t* A, int32_t* B)
    {
  sgr_params_type* @params = &av1_sgr_params[sgr_params_idx];
  int r = @params->r[radius_idx];
  int width_ext = width + 2 * SGRPROJ_BORDER_HORZ;
  int height_ext = height + 2 * SGRPROJ_BORDER_VERT;
  // Adjusting the stride of A and B here appears to avoid bad cache effects,
  // leading to a significant speed improvement.
  // We also align the stride to a multiple of 16 bytes, for consistency
  // with the SIMD version of this function.
  int buf_stride = ((width_ext + 3) & ~3) + 16;
  int step = pass == 0 ? 1 : 2;
  int i; int j;

  Debug.Assert(r <= MAX_RADIUS, "Need MAX_RADIUS >= r");
  Debug.Assert(r <= SGRPROJ_BORDER_VERT - 1 && r <= SGRPROJ_BORDER_HORZ - 1, "Need SGRPROJ_BORDER_* >= r+1");

  boxsum(dgd - dgd_stride * SGRPROJ_BORDER_VERT - SGRPROJ_BORDER_HORZ,
         width_ext, height_ext, dgd_stride, r, 0, B, buf_stride);
  boxsum(dgd - dgd_stride * SGRPROJ_BORDER_VERT - SGRPROJ_BORDER_HORZ,
         width_ext, height_ext, dgd_stride, r, 1, A, buf_stride);
  A += SGRPROJ_BORDER_VERT * buf_stride + SGRPROJ_BORDER_HORZ;
  B += SGRPROJ_BORDER_VERT * buf_stride + SGRPROJ_BORDER_HORZ;
  // Calculate the eventual A[] and B[] arrays. Include a 1-pixel border - ie,
  // for a 64x64 processing unit, we calculate 66x66 pixels of A[] and B[].
  for (i = -1; i < height + 1; i += step) {
    for (j = -1; j < width + 1; ++j) {
      int k = i * buf_stride + j;
      int n = (2 * r + 1) * (2 * r + 1);

      // a < 2^16 * n < 2^22 regardless of bit depth
      uint32_t a = (uint)(ROUND_POWER_OF_TWO(A[k], 2 * (bit_depth - 8)));
      // b < 2^8 * n < 2^14 regardless of bit depth
      uint32_t b = (uint)(ROUND_POWER_OF_TWO(B[k], bit_depth - 8));

      // Each term in calculating p = a * n - b * b is < 2^16 * n^2 < 2^28,
      // and p itself satisfies p < 2^14 * n^2 < 2^26.
      // This bound on p is due to:
      // https://en.wikipedia.org/wiki/Popoviciu's_inequality_on_variances
      //
      // Note: Sometimes, in high bit depth, we can end up with a*n < b*b.
      // This is an artefact of rounding, and can only happen if all pixels
      // are (almost) identical, so in this case we saturate to p=0.
      uint32_t p = (uint)((a * n < b * b) ? 0 : a * n - b * b);

      uint32_t s = (uint)(@params->s[radius_idx]);

      // p * s < (2^14 * n^2) * round(2^20 / n^2 eps) < 2^34 / eps < 2^32
      // as long as eps >= 4. So p * s fits into a uint32_t, and z < 2^12
      // (this holds even after accounting for the rounding in s)
      uint32_t z = ROUND_POWER_OF_TWO(p * s, SGRPROJ_MTABLE_BITS);

      // Note: We have to be quite careful about the value of A[k].
      // This is used as a blend factor between individual pixel values and the
      // local mean. So it logically has a range of [0, 256], including both
      // endpoints.
      //
      // This is a pain for hardware, as we'd like something which can be stored
      // in exactly 8 bits.
      // Further, in the calculation of B[k] below, if z == 0 and r == 2,
      // then A[k] "should be" 0. But then we can end up setting B[k] to a value
      // slightly above 2^(8 + bit depth), due to rounding in the value of
      // av1_one_by_x[25-1].
      //
      // Thus we saturate so that, when z == 0, A[k] is set to 1 instead of 0.
      // This fixes the above issues (256 - A[k] fits in a uint8, and we can't
      // overflow), without significantly affecting the final result: z == 0
      // implies that the image is essentially "flat", so the local mean and
      // individual pixel values are very similar.
      //
      // Note that saturating on the other side, ie. requring A[k] <= 255,
      // would be a bad idea, as that corresponds to the case where the image
      // is very variable, when we want to preserve the local pixel value as
      // much as possible.
      A[k] = av1_x_by_xplus1[AOMMIN(z, 255)];  // in range [1, 256]

      // SGRPROJ_SGR - A[k] < 2^8 (from above), B[k] < 2^(bit_depth) * n,
      // av1_one_by_x[n - 1] = round(2^12 / n)
      // => the product here is < 2^(20 + bit_depth) <= 2^32,
      // and B[k] is set to a value < 2^(8 + bit depth)
      // This holds even with the rounding in av1_one_by_x and in the overall
      // result, as long as SGRPROJ_SGR - A[k] is strictly less than 2^8.
      B[k] = (int32_t)ROUND_POWER_OF_TWO((uint32_t)(SGRPROJ_SGR - A[k]) *
                                             (uint32_t)B[k] *
                                             (uint32_t)av1_one_by_x[n - 1],
                                         SGRPROJ_RECIP_BITS);
    }
  }
}

    private static void selfguided_restoration_fast_internal(int32_t* dgd, int width, int height, int dgd_stride, int32_t* dst, int dst_stride, int bit_depth, int sgr_params_idx, int radius_idx)
    {
  sgr_params_type* @params = &av1_sgr_params[sgr_params_idx];
  int r = @params->r[radius_idx];
  int width_ext = width + 2 * SGRPROJ_BORDER_HORZ;
  // Adjusting the stride of A and B here appears to avoid bad cache effects,
  // leading to a significant speed improvement.
  // We also align the stride to a multiple of 16 bytes, for consistency
  // with the SIMD version of this function.
  int buf_stride = ((width_ext + 3) & ~3) + 16;
  int32_t* A_ = stackalloc int32_t[RESTORATION_PROC_UNIT_PELS];
  int32_t* B_ = stackalloc int32_t[RESTORATION_PROC_UNIT_PELS];
  int32_t* A = A_;
  int32_t* B = B_;
  int i; int j;
  calculate_intermediate_result(dgd, width, height, dgd_stride, bit_depth,
                                sgr_params_idx, radius_idx, 1, A, B);
  A += SGRPROJ_BORDER_VERT * buf_stride + SGRPROJ_BORDER_HORZ;
  B += SGRPROJ_BORDER_VERT * buf_stride + SGRPROJ_BORDER_HORZ;

  // Use the A[] and B[] arrays to calculate the filtered image
  _ = r;
  Debug.Assert(r == 2);
  for (i = 0; i < height; ++i) {
    if ((i & 1) == 0) {  // even row
      for (j = 0; j < width; ++j) {
        int k = i * buf_stride + j;
        int l = i * dgd_stride + j;
        int m = i * dst_stride + j;
        int nb = 5;
        int32_t a = (A[k - buf_stride] + A[k + buf_stride]) * 6 +
                          (A[k - 1 - buf_stride] + A[k - 1 + buf_stride] +
                           A[k + 1 - buf_stride] + A[k + 1 + buf_stride]) *
                              5;
        int32_t b = (B[k - buf_stride] + B[k + buf_stride]) * 6 +
                          (B[k - 1 - buf_stride] + B[k - 1 + buf_stride] +
                           B[k + 1 - buf_stride] + B[k + 1 + buf_stride]) *
                              5;
        int32_t v = a * dgd[l] + b;
        dst[m] =
            ROUND_POWER_OF_TWO(v, SGRPROJ_SGR_BITS + nb - SGRPROJ_RST_BITS);
      }
    } else {  // odd row
      for (j = 0; j < width; ++j) {
        int k = i * buf_stride + j;
        int l = i * dgd_stride + j;
        int m = i * dst_stride + j;
        int nb = 4;
        int32_t a = A[k] * 6 + (A[k - 1] + A[k + 1]) * 5;
        int32_t b = B[k] * 6 + (B[k - 1] + B[k + 1]) * 5;
        int32_t v = a * dgd[l] + b;
        dst[m] =
            ROUND_POWER_OF_TWO(v, SGRPROJ_SGR_BITS + nb - SGRPROJ_RST_BITS);
      }
    }
  }
}

    private static void selfguided_restoration_internal(int32_t* dgd, int width, int height, int dgd_stride, int32_t* dst, int dst_stride, int bit_depth, int sgr_params_idx, int radius_idx)
    {
  int width_ext = width + 2 * SGRPROJ_BORDER_HORZ;
  // Adjusting the stride of A and B here appears to avoid bad cache effects,
  // leading to a significant speed improvement.
  // We also align the stride to a multiple of 16 bytes, for consistency
  // with the SIMD version of this function.
  int buf_stride = ((width_ext + 3) & ~3) + 16;
  int32_t* A_ = stackalloc int32_t[RESTORATION_PROC_UNIT_PELS];
  int32_t* B_ = stackalloc int32_t[RESTORATION_PROC_UNIT_PELS];
  int32_t* A = A_;
  int32_t* B = B_;
  int i; int j;
  calculate_intermediate_result(dgd, width, height, dgd_stride, bit_depth,
                                sgr_params_idx, radius_idx, 0, A, B);
  A += SGRPROJ_BORDER_VERT * buf_stride + SGRPROJ_BORDER_HORZ;
  B += SGRPROJ_BORDER_VERT * buf_stride + SGRPROJ_BORDER_HORZ;

  // Use the A[] and B[] arrays to calculate the filtered image
  for (i = 0; i < height; ++i) {
    for (j = 0; j < width; ++j) {
      int k = i * buf_stride + j;
      int l = i * dgd_stride + j;
      int m = i * dst_stride + j;
      int nb = 5;
      int32_t a = (A[k] + A[k - 1] + A[k + 1] + A[k - buf_stride] + A[k + buf_stride]) *
              4 +
          (A[k - 1 - buf_stride] + A[k - 1 + buf_stride] +
           A[k + 1 - buf_stride] + A[k + 1 + buf_stride]) *
              3;
      int32_t b = (B[k] + B[k - 1] + B[k + 1] + B[k - buf_stride] + B[k + buf_stride]) *
              4 +
          (B[k - 1 - buf_stride] + B[k - 1 + buf_stride] +
           B[k + 1 - buf_stride] + B[k + 1 + buf_stride]) *
              3;
      int32_t v = a * dgd[l] + b;
      dst[m] = ROUND_POWER_OF_TWO(v, SGRPROJ_SGR_BITS + nb - SGRPROJ_RST_BITS);
    }
  }
}

    internal static int av1_selfguided_restoration_c(uint8_t* dgd8, int width, int height, int dgd_stride, int32_t* flt0, int32_t* flt1, int flt_stride, int sgr_params_idx, int bit_depth, int highbd)
    {
  int32_t* dgd32_ = stackalloc int32_t[RESTORATION_PROC_UNIT_PELS];
  int dgd32_stride = width + 2 * SGRPROJ_BORDER_HORZ;
  int32_t* dgd32 = dgd32_ + dgd32_stride * SGRPROJ_BORDER_VERT + SGRPROJ_BORDER_HORZ;

  if (highbd != 0) {
    uint16_t* dgd16 = CONVERT_TO_SHORTPTR(dgd8);
    for (int i = -SGRPROJ_BORDER_VERT; i < height + SGRPROJ_BORDER_VERT; ++i) {
      for (int j = -SGRPROJ_BORDER_HORZ; j < width + SGRPROJ_BORDER_HORZ; ++j) {
        dgd32[i * dgd32_stride + j] = dgd16[i * dgd_stride + j];
      }
    }
  } else {
    for (int i = -SGRPROJ_BORDER_VERT; i < height + SGRPROJ_BORDER_VERT; ++i) {
      for (int j = -SGRPROJ_BORDER_HORZ; j < width + SGRPROJ_BORDER_HORZ; ++j) {
        dgd32[i * dgd32_stride + j] = dgd8[i * dgd_stride + j];
      }
    }
  }

  sgr_params_type* @params = &av1_sgr_params[sgr_params_idx];
  // If params->r == 0 we skip the corresponding filter. We only allow one of
  // the radii to be 0, as having both equal to 0 would be equivalent to
  // skipping SGR entirely.
  Debug.Assert(!(@params->r[0] == 0 && @params->r[1] == 0));

  if (@params->r[0] > 0)
    selfguided_restoration_fast_internal(dgd32, width, height, dgd32_stride,
                                         flt0, flt_stride, bit_depth,
                                         sgr_params_idx, 0);
  if (@params->r[1] > 0)
    selfguided_restoration_internal(dgd32, width, height, dgd32_stride, flt1,
                                    flt_stride, bit_depth, sgr_params_idx, 1);
  return 0;
}

    internal static int av1_apply_selfguided_restoration_c(uint8_t* dat8, int width, int height, int stride, int eps, int* xqd, uint8_t* dst8, int dst_stride, int32_t* tmpbuf, int bit_depth, int highbd)
    {
  int32_t* flt0 = tmpbuf;
  int32_t* flt1 = flt0 + RESTORATION_UNITPELS_MAX;
  Debug.Assert(width * height <= RESTORATION_UNITPELS_MAX);

  int ret = av1_selfguided_restoration_c(
      dat8, width, height, stride, flt0, flt1, width, eps, bit_depth, highbd);
  if (ret != 0) return ret;
  sgr_params_type* @params = &av1_sgr_params[eps];
  int* xq = stackalloc int[2];
  av1_decode_xq(xqd, xq, @params);
  for (int i = 0; i < height; ++i) {
    for (int j = 0; j < width; ++j) {
      int k = i * width + j;
      uint8_t* dst8ij = dst8 + i * dst_stride + j;
      uint8_t* dat8ij = dat8 + i * stride + j;

      uint16_t pre_u = (highbd != 0) ? *CONVERT_TO_SHORTPTR(dat8ij) : *dat8ij;
      int32_t u = (int32_t)pre_u << SGRPROJ_RST_BITS;
      int32_t v = u << SGRPROJ_PRJ_BITS;
      // If params->r == 0 then we skipped the filtering in
      // av1_selfguided_restoration_c, i.e. flt[k] == u
      if (@params->r[0] > 0) v += xq[0] * (flt0[k] - u);
      if (@params->r[1] > 0) v += xq[1] * (flt1[k] - u);
      int16_t w = (int16_t)ROUND_POWER_OF_TWO(v, SGRPROJ_PRJ_BITS + SGRPROJ_RST_BITS);

      uint16_t @out = clip_pixel_highbd(w, bit_depth);
      if (highbd != 0)
        *CONVERT_TO_SHORTPTR(dst8ij) = @out;
      else
        *dst8ij = (uint8_t)@out;
    }
  }
  return 0;
}

    private static void sgrproj_filter_stripe(RestorationUnitInfo* rui, int stripe_width, int stripe_height, int procunit_width, uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int32_t* tmpbuf, int bit_depth, aom_internal_error_info* error_info)
    {
  _ = bit_depth;
  Debug.Assert(bit_depth == 8);

  for (int j = 0; j < stripe_width; j += procunit_width) {
    int w = AOMMIN(procunit_width, stripe_width - j);
    if (av1_apply_selfguided_restoration_simd(
            src + j, w, stripe_height, src_stride, rui->sgrproj_info.ep,
            rui->sgrproj_info.xqd, dst + j, dst_stride, tmpbuf, bit_depth,
            0) != 0) {
      aom_internal_error(
          error_info, AOM_CODEC_MEM_ERROR,
          "Error allocating buffer in av1_apply_selfguided_restoration");
    }
  }
}

    private const int NUM_STRIPE_FILTERS = 2;
    private static readonly nint* stripe_filters = Tab.Make<nint, nint>(   // fn table of stripe_filter_fun
        (nint)((stripe_filter_fun)(&wiener_filter_stripe)), (nint)((stripe_filter_fun)(&sgrproj_filter_stripe)));

    // Filter one restoration unit
    internal static void av1_loop_restoration_filter_unit(RestorationTileLimits* limits, RestorationUnitInfo* rui, RestorationStripeBoundaries* rsb, RestorationLineBuffers* rlbs, int plane_w, int plane_h, int ss_x, int ss_y, int highbd, int bit_depth, uint8_t* data8, int stride, uint8_t* dst8, int dst_stride, int32_t* tmpbuf, int optimized_lr, aom_internal_error_info* error_info)
    {
  RestorationType unit_rtype = rui->restoration_type;

  int unit_h = limits->v_end - limits->v_start;
  int unit_w = limits->h_end - limits->h_start;
  uint8_t* data8_tl = data8 + limits->v_start * (ptrdiff_t)stride + limits->h_start;
  uint8_t* dst8_tl = dst8 + limits->v_start * (ptrdiff_t)dst_stride + limits->h_start;

  if (unit_rtype == RESTORE_NONE) {
    copy_rest_unit(unit_w, unit_h, data8_tl, stride, dst8_tl, dst_stride,
                   highbd);
    return;
  }

  int filter_idx = 2 * highbd + ((unit_rtype == RESTORE_SGRPROJ) ? 1 : 0);
  Debug.Assert(filter_idx < NUM_STRIPE_FILTERS);
  stripe_filter_fun stripe_filter = ((stripe_filter_fun)stripe_filters[filter_idx]);

  int procunit_width = RESTORATION_PROC_UNIT_SIZE >> ss_x;

  // Filter the whole image one stripe at a time
  RestorationTileLimits remaining_stripes = *limits;
  int i = 0;
  while (i < unit_h) {
    int copy_above; int copy_below;
    remaining_stripes.v_start = limits->v_start + i;

    get_stripe_boundary_info(&remaining_stripes, plane_w, plane_h, ss_y,
                             &copy_above, &copy_below);

    int full_stripe_height = RESTORATION_PROC_UNIT_SIZE >> ss_y;
    int runit_offset = RESTORATION_UNIT_OFFSET >> ss_y;

    // Work out where this stripe's boundaries are within
    // rsb->stripe_boundary_{above,below}
    int frame_stripe = (remaining_stripes.v_start + runit_offset) / full_stripe_height;
    int rsb_row = RESTORATION_CTX_VERT * frame_stripe;

    // Calculate this stripe's height, based on two rules:
    // * The topmost stripe in the frame is 8 luma pixels shorter than usual.
    // * We can't extend past the end of the current restoration unit
    int nominal_stripe_height = full_stripe_height - ((frame_stripe == 0) ? runit_offset : 0);
    int h = AOMMIN(nominal_stripe_height,
                         remaining_stripes.v_end - remaining_stripes.v_start);

    setup_processing_stripe_boundary(&remaining_stripes, rsb, rsb_row, highbd,
                                     h, data8, stride, rlbs, copy_above,
                                     copy_below, optimized_lr);

    stripe_filter(rui, unit_w, h, procunit_width, data8_tl + i * stride, stride,
                  dst8_tl + i * dst_stride, dst_stride, tmpbuf, bit_depth,
                  error_info);

    restore_processing_stripe_boundary(&remaining_stripes, rlbs, highbd, h,
                                       data8, stride, copy_above, copy_below,
                                       optimized_lr);

    i += h;
  }
}

    private static void filter_frame_on_unit(RestorationTileLimits* limits, int rest_unit_idx, void* priv, int32_t* tmpbuf, RestorationLineBuffers* rlbs, aom_internal_error_info* error_info)
    {
  FilterFrameCtxt* ctxt = (FilterFrameCtxt *)priv;
  RestorationInfo* rsi = ctxt->rsi;

  av1_loop_restoration_filter_unit(
      limits, &rsi->unit_info[rest_unit_idx], &rsi->boundaries, rlbs,
      ctxt->plane_w, ctxt->plane_h, ctxt->ss_x, ctxt->ss_y, ctxt->highbd,
      ctxt->bit_depth, ctxt->data8, ctxt->data_stride, ctxt->dst8,
      ctxt->dst_stride, tmpbuf, rsi->optimized_lr, error_info);
}

    internal static void av1_loop_restoration_filter_frame_init(AV1LrStruct* lr_ctxt, YV12_BUFFER_CONFIG* frame, AV1_COMMON* cm, int optimized_lr, int num_planes)
    {
  SequenceHeader* seq_params = cm->seq_params;
  int bit_depth = seq_params->bit_depth;
  int highbd = seq_params->use_highbitdepth;
  lr_ctxt->dst = &cm->rst_frame;

  int frame_width = frame->crop_widths[0];
  int frame_height = frame->crop_heights[0];
  if (aom_realloc_frame_buffer(
          lr_ctxt->dst, frame_width, frame_height, seq_params->subsampling_x,
          seq_params->subsampling_y, highbd, AOM_RESTORATION_FRAME_BORDER,
          cm->features.byte_alignment, null, null, null, false,
          0) != AOM_CODEC_OK)
    aom_internal_error(cm->error, AOM_CODEC_MEM_ERROR,
                       "Failed to allocate restoration dst buffer");

  lr_ctxt->on_rest_unit = &filter_frame_on_unit;
  lr_ctxt->frame = frame;
  for (int plane = 0; plane < num_planes; ++plane) {
    RestorationInfo* rsi = &cm->rst_info[plane];
    RestorationType rtype = rsi->frame_restoration_type;
    rsi->optimized_lr = optimized_lr;
    lr_ctxt->ctxt[plane].rsi = rsi;

    if (rtype == RESTORE_NONE) {
      continue;
    }

    int is_uv = ((plane > 0) ? 1 : 0);
    int plane_w; int plane_h;
    av1_get_upsampled_plane_size(cm, is_uv, &plane_w, &plane_h);
    Debug.Assert(plane_w == frame->crop_widths[is_uv]);
    Debug.Assert(plane_h == frame->crop_heights[is_uv]);

    av1_extend_frame(frame->buffers[plane], plane_w, plane_h,
                     frame->strides[is_uv], RESTORATION_BORDER,
                     RESTORATION_BORDER, highbd);

    FilterFrameCtxt* lr_plane_ctxt = &lr_ctxt->ctxt[plane];
    lr_plane_ctxt->ss_x = (((is_uv != 0) && ((seq_params->subsampling_x) != 0)) ? 1 : 0);
    lr_plane_ctxt->ss_y = (((is_uv != 0) && ((seq_params->subsampling_y) != 0)) ? 1 : 0);
    lr_plane_ctxt->plane_w = plane_w;
    lr_plane_ctxt->plane_h = plane_h;
    lr_plane_ctxt->highbd = highbd;
    lr_plane_ctxt->bit_depth = bit_depth;
    lr_plane_ctxt->data8 = frame->buffers[plane];
    lr_plane_ctxt->dst8 = lr_ctxt->dst->buffers[plane];
    lr_plane_ctxt->data_stride = frame->strides[is_uv];
    lr_plane_ctxt->dst_stride = lr_ctxt->dst->strides[is_uv];
  }
}

    private static void loop_restoration_copy_planes(AV1LrStruct* loop_rest_ctxt, AV1_COMMON* cm, int num_planes)
    {
  /* static loop_restoration_copy_planes_copy_funs hoisted to loop_restoration_copy_planes_copy_funs */
  Debug.Assert(num_planes <= 3);
  for (int plane = 0; plane < num_planes; ++plane) {
    if (cm->rst_info[plane].frame_restoration_type == RESTORE_NONE) continue;
    FilterFrameCtxt* lr_plane_ctxt = &loop_rest_ctxt->ctxt[plane];
    ((copy_fun)loop_restoration_copy_planes_copy_funs[plane])(loop_rest_ctxt->dst, loop_rest_ctxt->frame, 0,
                     lr_plane_ctxt->plane_w, 0, lr_plane_ctxt->plane_h);
  }
}

    // Call on_rest_unit for each loop restoration unit in the plane.
    private static void foreach_rest_unit_in_plane(AV1_COMMON* cm, int plane, rest_unit_visitor_t on_rest_unit, void* priv, int32_t* tmpbuf, RestorationLineBuffers* rlbs)
    {
  RestorationInfo* rsi = &cm->rst_info[plane];
  int hnum_rest_units = rsi->horz_units;
  int vnum_rest_units = rsi->vert_units;
  int unit_size = rsi->restoration_unit_size;

  int is_uv = ((plane > 0) ? 1 : 0);
  int ss_y = (((is_uv != 0) && ((cm->seq_params->subsampling_y) != 0)) ? 1 : 0);
  int ext_size = unit_size * 3 / 2;
  int plane_w; int plane_h;
  av1_get_upsampled_plane_size(cm, is_uv, &plane_w, &plane_h);

  int y0 = 0; int i = 0;
  while (y0 < plane_h) {
    int remaining_h = plane_h - y0;
    int h = (remaining_h < ext_size) ? remaining_h : unit_size;

    RestorationTileLimits limits;
    limits.v_start = y0;
    limits.v_end = y0 + h;
    Debug.Assert(limits.v_end <= plane_h);
    // Offset upwards to align with the restoration processing stripe
    int voffset = RESTORATION_UNIT_OFFSET >> ss_y;
    limits.v_start = AOMMAX(0, limits.v_start - voffset);
    if (limits.v_end < plane_h) limits.v_end -= voffset;

    av1_foreach_rest_unit_in_row(&limits, plane_w, on_rest_unit, i, unit_size,
                                 hnum_rest_units, vnum_rest_units, plane, priv,
                                 tmpbuf, rlbs, &av1_lr_sync_read_dummy,
                                 &av1_lr_sync_write_dummy, null, cm->error);

    y0 += h;
    ++i;
  }
}

    private static void foreach_rest_unit_in_planes(AV1LrStruct* lr_ctxt, AV1_COMMON* cm, int num_planes)
    {
  FilterFrameCtxt* ctxt = (FilterFrameCtxt*)&(lr_ctxt->ctxt);

  for (int plane = 0; plane < num_planes; ++plane) {
    if (cm->rst_info[plane].frame_restoration_type == RESTORE_NONE) {
      continue;
    }

    foreach_rest_unit_in_plane(cm, plane, lr_ctxt->on_rest_unit, &ctxt[plane],
                               cm->rst_tmpbuf, cm->rlbs);
  }
}

    internal static void av1_loop_restoration_filter_frame(YV12_BUFFER_CONFIG* frame, AV1_COMMON* cm, int optimized_lr, void* lr_ctxt)
    {
  Debug.Assert(!cm->features.all_lossless);
  int num_planes = av1_num_planes(cm);

  AV1LrStruct* loop_rest_ctxt = (AV1LrStruct *)lr_ctxt;

  av1_loop_restoration_filter_frame_init(loop_rest_ctxt, frame, cm,
                                         optimized_lr, num_planes);

  foreach_rest_unit_in_planes(loop_rest_ctxt, cm, num_planes);

  loop_restoration_copy_planes(loop_rest_ctxt, cm, num_planes);
}

    internal static void av1_foreach_rest_unit_in_row(RestorationTileLimits* limits, int plane_w, rest_unit_visitor_t on_rest_unit, int row_number, int unit_size, int hnum_rest_units, int vnum_rest_units, int plane, void* priv, int32_t* tmpbuf, RestorationLineBuffers* rlbs, sync_read_fn_t on_sync_read, sync_write_fn_t on_sync_write, AV1LrSync* lr_sync, aom_internal_error_info* error_info)
    {
  int ext_size = unit_size * 3 / 2;
  int x0 = 0; int j = 0;
  while (x0 < plane_w) {
    int remaining_w = plane_w - x0;
    int w = (remaining_w < ext_size) ? remaining_w : unit_size;

    limits->h_start = x0;
    limits->h_end = x0 + w;
    Debug.Assert(limits->h_end <= plane_w);

    int unit_idx = row_number * hnum_rest_units + j;

    // No sync for even numbered rows
    // For odd numbered rows, Loop Restoration of current block requires the LR
    // of top-right and bottom-right blocks to be completed

    // top-right sync
    on_sync_read(lr_sync, row_number, j, plane);
    if ((row_number + 1) < vnum_rest_units)
      // bottom-right sync
      on_sync_read(lr_sync, row_number + 2, j, plane);

    if ((lr_sync != null) && lr_sync->num_workers > 1) {
      pthread_mutex_lock(lr_sync->job_mutex);
      bool lr_mt_exit = lr_sync->lr_mt_exit;
      pthread_mutex_unlock(lr_sync->job_mutex);
      // Exit in case any worker has encountered an error.
      if (lr_mt_exit) return;
    }

    on_rest_unit(limits, unit_idx, priv, tmpbuf, rlbs, error_info);

    on_sync_write(lr_sync, row_number, j, hnum_rest_units, plane);

    x0 += w;
    ++j;
  }
}

    internal static void av1_lr_sync_read_dummy(void* lr_sync, int r, int c, int plane)
    {
  _ = lr_sync;
  _ = r;
  _ = c;
  _ = plane;
}

    internal static void av1_lr_sync_write_dummy(void* lr_sync, int r, int c, int sb_cols, int plane)
    {
  _ = lr_sync;
  _ = r;
  _ = c;
  _ = sb_cols;
  _ = plane;
}

    internal static int av1_loop_restoration_corners_in_sb(AV1_COMMON* cm, int plane, int mi_row, int mi_col, BLOCK_SIZE bsize, int* rcol0, int* rcol1, int* rrow0, int* rrow1)
    {
  Debug.Assert((rcol0 != null) && (rcol1 != null) && (rrow0 != null) && (rrow1 != null));

  if (bsize != cm->seq_params->sb_size) return 0;

  Debug.Assert(!cm->features.all_lossless);

  int is_uv = ((plane > 0) ? 1 : 0);

  // Compute the mi-unit corners of the superblock
  int mi_row0 = mi_row;
  int mi_col0 = mi_col;
  int mi_row1 = mi_row0 + mi_size_high[bsize];
  int mi_col1 = mi_col0 + mi_size_wide[bsize];

  RestorationInfo* rsi = &cm->rst_info[plane];
  int size = rsi->restoration_unit_size;
  int horz_units = rsi->horz_units;
  int vert_units = rsi->vert_units;

  // The size of an MI-unit on this plane of the image
  int ss_x = (((is_uv != 0) && ((cm->seq_params->subsampling_x) != 0)) ? 1 : 0);
  int ss_y = (((is_uv != 0) && ((cm->seq_params->subsampling_y) != 0)) ? 1 : 0);
  int mi_size_x = MI_SIZE >> ss_x;
  int mi_size_y = MI_SIZE >> ss_y;

  // Write m for the relative mi column or row, D for the superres denominator
  // and N for the superres numerator. If u is the upscaled pixel offset then
  // we can write the downscaled pixel offset in two ways as:
  //
  //   MI_SIZE * m = N / D u
  //
  // from which we get u = D * MI_SIZE * m / N
  int mi_to_num_x = ((av1_superres_scaled(cm)) != 0)
                              ? mi_size_x * cm->superres_scale_denominator
                              : mi_size_x;
  int mi_to_num_y = mi_size_y;
  int denom_x = ((av1_superres_scaled(cm)) != 0) ? size * SCALE_NUMERATOR : size;
  int denom_y = size;

  int rnd_x = denom_x - 1;
  int rnd_y = denom_y - 1;

  // rcol0/rrow0 should be the first column/row of restoration units that
  // doesn't start left/below of mi_col/mi_row. For this calculation, we need
  // to round up the division (if the sb starts at runit column 10.1, the first
  // matching runit has column index 11)
  *rcol0 = (mi_col0 * mi_to_num_x + rnd_x) / denom_x;
  *rrow0 = (mi_row0 * mi_to_num_y + rnd_y) / denom_y;

  // rel_col1/rel_row1 is the equivalent calculation, but for the superblock
  // below-right. If we're at the bottom or right of the frame, this restoration
  // unit might not exist, in which case we'll clamp accordingly.
  *rcol1 = AOMMIN((mi_col1 * mi_to_num_x + rnd_x) / denom_x, horz_units);
  *rrow1 = AOMMIN((mi_row1 * mi_to_num_y + rnd_y) / denom_y, vert_units);

  return ((*rcol0 < *rcol1 && *rrow0 < *rrow1) ? 1 : 0);
}

    // Extend to left and right
    private static void extend_lines(uint8_t* buf, int width, int height, int stride, int extend, int use_highbitdepth)
    {
  for (int i = 0; i < height; ++i) {
    if (use_highbitdepth != 0) {
      uint16_t* buf16 = (uint16_t *)buf;
      aom_memset16(buf16 - extend, buf16[0], extend);
      aom_memset16(buf16 + width, buf16[width - 1], extend);
    } else {
      memset(buf - extend, buf[0], extend);
      memset(buf + width, buf[width - 1], extend);
    }
    buf += stride;
  }
}

    private static void save_deblock_boundary_lines(YV12_BUFFER_CONFIG* frame, AV1_COMMON* cm, int plane, int row, int stripe, int use_highbd, int is_above, RestorationStripeBoundaries* boundaries)
    {
  int is_uv = ((plane > 0) ? 1 : 0);
  uint8_t* src_buf = (((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( frame->buffers[plane]) : ( frame->buffers[plane]));
  int src_stride = frame->strides[is_uv] << use_highbd;
  uint8_t* src_rows = src_buf + row * (ptrdiff_t)src_stride;

  uint8_t* bdry_buf = (is_above != 0) ? boundaries->stripe_boundary_above
                               : boundaries->stripe_boundary_below;
  uint8_t* bdry_start = bdry_buf + (RESTORATION_EXTRA_HORZ << use_highbd);
  int bdry_stride = boundaries->stripe_boundary_stride << use_highbd;
  uint8_t* bdry_rows = bdry_start + RESTORATION_CTX_VERT * stripe * bdry_stride;

  // There is a rare case in which a processing stripe can end 1px above the
  // crop border. In this case, we do want to use deblocked pixels from below
  // the stripe (hence why we ended up in this function), but instead of
  // fetching 2 "below" rows we need to fetch one and duplicate it.
  // This is equivalent to clamping the sample locations against the crop border
  int lines_to_save = AOMMIN(RESTORATION_CTX_VERT, frame->crop_heights[is_uv] - row);
  Debug.Assert(lines_to_save == 1 || lines_to_save == 2);

  int upscaled_width;
  int line_bytes;
  if ((av1_superres_scaled(cm)) != 0) {
    int ss_x = (((is_uv != 0) && ((cm->seq_params->subsampling_x) != 0)) ? 1 : 0);
    upscaled_width = (cm->superres_upscaled_width + ss_x) >> ss_x;
    line_bytes = upscaled_width << use_highbd;
    if (use_highbd != 0)
      av1_upscale_normative_rows(
          cm, CONVERT_TO_BYTEPTR(src_rows), frame->strides[is_uv],
          CONVERT_TO_BYTEPTR(bdry_rows), boundaries->stripe_boundary_stride,
          plane, lines_to_save);
    else
      av1_upscale_normative_rows(cm, src_rows, frame->strides[is_uv], bdry_rows,
                                 boundaries->stripe_boundary_stride, plane,
                                 lines_to_save);
  } else {
    upscaled_width = frame->crop_widths[is_uv];
    line_bytes = upscaled_width << use_highbd;
    for (int i = 0; i < lines_to_save; i++) {
      memcpy(bdry_rows + i * bdry_stride, src_rows + i * src_stride,
             line_bytes);
    }
  }
  // If we only saved one line, then copy it into the second line buffer
  if (lines_to_save == 1)
    memcpy(bdry_rows + bdry_stride, bdry_rows, line_bytes);

  extend_lines(bdry_rows, upscaled_width, RESTORATION_CTX_VERT, bdry_stride,
               RESTORATION_EXTRA_HORZ, use_highbd);
}

    private static void save_cdef_boundary_lines(YV12_BUFFER_CONFIG* frame, AV1_COMMON* cm, int plane, int row, int stripe, int use_highbd, int is_above, RestorationStripeBoundaries* boundaries)
    {
  int is_uv = ((plane > 0) ? 1 : 0);
  uint8_t* src_buf = (((use_highbd) != 0) ? (uint8_t *)CONVERT_TO_SHORTPTR( frame->buffers[plane]) : ( frame->buffers[plane]));
  int src_stride = frame->strides[is_uv] << use_highbd;
  uint8_t* src_rows = src_buf + row * (ptrdiff_t)src_stride;

  uint8_t* bdry_buf = (is_above != 0) ? boundaries->stripe_boundary_above
                               : boundaries->stripe_boundary_below;
  uint8_t* bdry_start = bdry_buf + (RESTORATION_EXTRA_HORZ << use_highbd);
  int bdry_stride = boundaries->stripe_boundary_stride << use_highbd;
  uint8_t* bdry_rows = bdry_start + RESTORATION_CTX_VERT * stripe * bdry_stride;
  int src_width = frame->crop_widths[is_uv];

  // At the point where this function is called, we've already applied
  // superres. So we don't need to extend the lines here, we can just
  // pull directly from the topmost row of the upscaled frame.
  int ss_x = (((is_uv != 0) && ((cm->seq_params->subsampling_x) != 0)) ? 1 : 0);
  int upscaled_width = ((av1_superres_scaled(cm)) != 0)
                                 ? (cm->superres_upscaled_width + ss_x) >> ss_x
                                 : src_width;
  int line_bytes = upscaled_width << use_highbd;
  for (int i = 0; i < RESTORATION_CTX_VERT; i++) {
    // Copy the line at 'src_rows' into both context lines
    memcpy(bdry_rows + i * bdry_stride, src_rows, line_bytes);
  }
  extend_lines(bdry_rows, upscaled_width, RESTORATION_CTX_VERT, bdry_stride,
               RESTORATION_EXTRA_HORZ, use_highbd);
}

    private static void save_boundary_lines(YV12_BUFFER_CONFIG* frame, int use_highbd, int plane, AV1_COMMON* cm, int after_cdef)
    {
  int is_uv = ((plane > 0) ? 1 : 0);
  int ss_y = (((is_uv != 0) && ((cm->seq_params->subsampling_y) != 0)) ? 1 : 0);
  int stripe_height = RESTORATION_PROC_UNIT_SIZE >> ss_y;
  int stripe_off = RESTORATION_UNIT_OFFSET >> ss_y;

  int plane_w; int plane_h;
  av1_get_upsampled_plane_size(cm, is_uv, &plane_w, &plane_h);

  RestorationStripeBoundaries* boundaries = &cm->rst_info[plane].boundaries;

  int plane_height = ROUND_POWER_OF_TWO(cm->height, ss_y);

  int stripe_idx;
  for (stripe_idx = 0;; ++stripe_idx) {
    int rel_y0 = AOMMAX(0, stripe_idx * stripe_height - stripe_off);
    int y0 = rel_y0;
    if (y0 >= plane_h) break;

    int rel_y1 = (stripe_idx + 1) * stripe_height - stripe_off;
    int y1 = AOMMIN(rel_y1, plane_h);

    // Extend using CDEF pixels at the top and bottom of the frame,
    // and deblocked pixels at internal stripe boundaries
    int use_deblock_above = ((stripe_idx > 0) ? 1 : 0);
    int use_deblock_below = ((y1 < plane_height) ? 1 : 0);

    if (after_cdef == 0) {
      // Save deblocked context at internal stripe boundaries
      if (use_deblock_above != 0) {
        save_deblock_boundary_lines(frame, cm, plane, y0 - RESTORATION_CTX_VERT,
                                    stripe_idx, use_highbd, 1, boundaries);
      }
      if (use_deblock_below != 0) {
        save_deblock_boundary_lines(frame, cm, plane, y1, stripe_idx,
                                    use_highbd, 0, boundaries);
      }
    } else {
      // Save CDEF context at frame boundaries
      if (use_deblock_above == 0) {
        save_cdef_boundary_lines(frame, cm, plane, y0, stripe_idx, use_highbd,
                                 1, boundaries);
      }
      if (use_deblock_below == 0) {
        save_cdef_boundary_lines(frame, cm, plane, y1 - 1, stripe_idx,
                                 use_highbd, 0, boundaries);
      }
    }
  }
}

    // For each RESTORATION_PROC_UNIT_SIZE pixel high stripe, save 4 scan
    // lines to be used as boundary in the loop restoration process. The
    // lines are saved in rst_internal.stripe_boundary_lines
    internal static void av1_loop_restoration_save_boundary_lines(YV12_BUFFER_CONFIG* frame, AV1_COMMON* cm, int after_cdef)
    {
  int num_planes = av1_num_planes(cm);
  int use_highbd = cm->seq_params->use_highbitdepth;
  for (int p = 0; p < num_planes; ++p) {
    save_boundary_lines(frame, use_highbd, p, cm, after_cdef);
  }
}
}

internal unsafe struct sgr_params_type
{
    public fixed int r[2];
    public fixed int s[2];
}

internal unsafe struct RestorationUnitInfo
{
    public RestorationType restoration_type;
    public WienerInfo wiener_info;
    public SgrprojInfo sgrproj_info;
}

internal unsafe struct RestorationLineBuffers
{
    public A3<A392<uint16_t>> tmp_save_above;
    public A3<A392<uint16_t>> tmp_save_below;
}

internal unsafe struct RestorationStripeBoundaries
{
    public uint8_t* stripe_boundary_above;
    public uint8_t* stripe_boundary_below;
    public int stripe_boundary_stride;
    public int stripe_boundary_size;
}

internal unsafe struct RestorationInfo
{
    public RestorationType frame_restoration_type;
    public int restoration_unit_size;
    public int num_rest_units;
    public int vert_units;
    public int horz_units;
    public RestorationUnitInfo* unit_info;
    public RestorationStripeBoundaries boundaries;
    public int optimized_lr;
}

internal unsafe struct RestorationTileLimits
{
    public int h_start;
    public int h_end;
    public int v_start;
    public int v_end;
}

internal unsafe struct FilterFrameCtxt
{
    public RestorationInfo* rsi;
    public int ss_x;
    public int ss_y;
    public int plane_w;
    public int plane_h;
    public int highbd;
    public int bit_depth;
    public uint8_t* data8;
    public uint8_t* dst8;
    public int data_stride;
    public int dst_stride;
}

internal unsafe struct AV1LrStruct
{
    public rest_unit_visitor_t on_rest_unit;
    public A3<FilterFrameCtxt> ctxt;
    public YV12_BUFFER_CONFIG* frame;
    public YV12_BUFFER_CONFIG* dst;
}
