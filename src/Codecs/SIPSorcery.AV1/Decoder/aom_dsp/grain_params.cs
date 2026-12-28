//-----------------------------------------------------------------------------
// Filename: grain_params.cs
//
// Description: Port of:
//  - aom_dsp/grain_params.h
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

internal static unsafe partial class grain_params
{
    // ---- grain_params.h ----

    /*!\file
     * \brief Describes film grain parameters
     *
     */

    /*!\brief Structure containing film grain synthesis parameters for a frame
     *
     * This structure contains input parameters for film grain synthesis
     */

    /*!\brief Check if two film grain parameters structs are equivalent
     *
     * Check if two film grain parameters are equal, except for the
     * update_parameters and random_seed elements which are ignored.
     *
     * \param[in]    pa               The first set of parameters to compare
     * \param[in]    pb               The second set of parameters to compare
     * \return       Returns 1 if the params are equivalent, 0 otherwise
     */
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int aom_check_grain_params_equiv(aom_film_grain_t* pa, aom_film_grain_t* pb)
    {
  if (pa->apply_grain != pb->apply_grain) return 0;
  // Don't compare update_parameters

  if (pa->num_y_points != pb->num_y_points) return 0;
  if (memcmp((void*)&(pa->scaling_points_y), (void*)&(pb->scaling_points_y),
             (nuint)(pa->num_y_points * 2 * (2 * sizeof(int)))) != 0)
    return 0;

  if (pa->num_cb_points != pb->num_cb_points) return 0;
  if (memcmp((void*)&(pa->scaling_points_cb), (void*)&(pb->scaling_points_cb),
             (nuint)(pa->num_cb_points * 2 * (2 * sizeof(int)))) != 0)
    return 0;

  if (pa->num_cr_points != pb->num_cr_points) return 0;
  if (memcmp((void*)&(pa->scaling_points_cr), (void*)&(pb->scaling_points_cr),
             (nuint)(pa->num_cr_points * 2 * (2 * sizeof(int)))) != 0)
    return 0;

  if (pa->scaling_shift != pb->scaling_shift) return 0;
  if (pa->ar_coeff_lag != pb->ar_coeff_lag) return 0;

  int num_pos = 2 * pa->ar_coeff_lag * (pa->ar_coeff_lag + 1);
  if (memcmp(pa->ar_coeffs_y, pb->ar_coeffs_y,
             num_pos * sizeof(int)) != 0)
    return 0;
  if (memcmp(pa->ar_coeffs_cb, pb->ar_coeffs_cb,
             num_pos * sizeof(int)) != 0)
    return 0;
  if (memcmp(pa->ar_coeffs_cr, pb->ar_coeffs_cr,
             num_pos * sizeof(int)) != 0)
    return 0;

  if (pa->ar_coeff_shift != pb->ar_coeff_shift) return 0;

  if (pa->cb_mult != pb->cb_mult) return 0;
  if (pa->cb_luma_mult != pb->cb_luma_mult) return 0;
  if (pa->cb_offset != pb->cb_offset) return 0;

  if (pa->cr_mult != pb->cr_mult) return 0;
  if (pa->cr_luma_mult != pb->cr_luma_mult) return 0;
  if (pa->cr_offset != pb->cr_offset) return 0;

  if (pa->overlap_flag != pb->overlap_flag) return 0;
  if (pa->clip_to_restricted_range != pb->clip_to_restricted_range) return 0;
  if (pa->bit_depth != pb->bit_depth) return 0;
  if (pa->chroma_scaling_from_luma != pb->chroma_scaling_from_luma) return 0;
  if (pa->grain_scale_shift != pb->grain_scale_shift) return 0;

  return 1;
}

}

internal unsafe struct aom_film_grain_t
{
    public int apply_grain;
    public int update_parameters;
    public A14<A2<int>> scaling_points_y;
    public int num_y_points;
    public A10<A2<int>> scaling_points_cb;
    public int num_cb_points;
    public A10<A2<int>> scaling_points_cr;
    public int num_cr_points;
    public int scaling_shift;
    public int ar_coeff_lag;
    public fixed int ar_coeffs_y[24];
    public fixed int ar_coeffs_cb[25];
    public fixed int ar_coeffs_cr[25];
    public int ar_coeff_shift;
    public int cb_mult;
    public int cb_luma_mult;
    public int cb_offset;
    public int cr_mult;
    public int cr_luma_mult;
    public int cr_offset;
    public int overlap_flag;
    public int clip_to_restricted_range;
    public uint bit_depth;
    public int chroma_scaling_from_luma;
    public int grain_scale_shift;
    public uint16_t random_seed;
}
