//-----------------------------------------------------------------------------
// Filename: timing.cs
//
// Description: Port of:
//  - av1/common/timing.h
//  - av1/common/timing.c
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

internal static unsafe partial class timing
{
    // ---- timing.h ----

    internal const int MAX_NUM_OP_POINTS = 32;




    // ---- timing.c ----

    /* Tables for AV1 max bitrates for different levels of main and high tier.
     * The tables are in Kbps instead of Mbps in the specification.
     * Note that depending on the profile, a multiplier is needed.
     */
    private const int UNDEFINED_RATE = (1 << 21);
    private const int INVALID_RATE = (0);

    /* Max Bitrates for levels of Main Tier in kbps. Bitrate in main_kbps [31] */
    /* is a dummy value. The decoder model is not applicable for level 31. */
    private static readonly int32_t* main_kbps = Tab.I32(
        1500, 3000, UNDEFINED_RATE, UNDEFINED_RATE, 6000, 10000, UNDEFINED_RATE, UNDEFINED_RATE, 12000, 20000, UNDEFINED_RATE, UNDEFINED_RATE, 30000, 40000, 60000, 60000,
        60000, 100000, 160000, 160000, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE);

    /* Max Bitrates for levels of High Tier in kbps. Bitrate in high_kbps [31] */
    /* is a dummy value. The decoder model is not applicable for level 31. */
    private static readonly int32_t* high_kbps = Tab.I32(
        INVALID_RATE, INVALID_RATE, INVALID_RATE, INVALID_RATE, INVALID_RATE, INVALID_RATE, INVALID_RATE, INVALID_RATE, 30000, 50000, UNDEFINED_RATE, UNDEFINED_RATE, 100000, 160000, 240000, 240000,
        240000, 480000, 800000, 800000, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE, UNDEFINED_RATE);

    /* BitrateProfileFactor */
    private static readonly int* bitrate_profile_factor = Tab.I32(
        1, 2, 3, 0, 0, 0, 0, 0);

    internal static int64_t av1_max_level_bitrate(BITSTREAM_PROFILE seq_profile, int seq_level_idx, int seq_tier)
    {
  int64_t bitrate;

  if (seq_tier != 0) {
    bitrate = high_kbps[seq_level_idx] * bitrate_profile_factor[seq_profile];
  } else {
    bitrate = main_kbps[seq_level_idx] * bitrate_profile_factor[seq_profile];
  }

  return bitrate * 1000;
}

    internal static void av1_set_aom_dec_model_info(aom_dec_model_info_t* decoder_model)
    {
  decoder_model->encoder_decoder_buffer_delay_length = 16;
  decoder_model->buffer_removal_time_length = 10;
  decoder_model->frame_presentation_time_length = 10;
}

    internal static void av1_set_dec_model_op_parameters(aom_dec_model_op_parameters_t* op_params)
    {
  op_params->decoder_model_param_present_flag = 1;
  op_params->decoder_buffer_delay = 90000 >> 1;  //  0.5 s
  op_params->encoder_buffer_delay = 90000 >> 1;  //  0.5 s
  op_params->low_delay_mode_flag = 0;
  op_params->display_model_param_present_flag = 1;
  op_params->initial_display_delay = 8;  // 8 frames delay
}

    internal static void av1_set_resource_availability_parameters(aom_dec_model_op_parameters_t* op_params)
    {
  op_params->decoder_model_param_present_flag = 0;
  op_params->decoder_buffer_delay =
      70000;  // Resource availability mode default
  op_params->encoder_buffer_delay =
      20000;                           // Resource availability mode default
  op_params->low_delay_mode_flag = 0;  // Resource availability mode default
  op_params->display_model_param_present_flag = 1;
  op_params->initial_display_delay = 8;  // 8 frames delay
}
}

internal unsafe struct aom_timing_info_t
{
    public uint32_t num_units_in_display_tick;
    public uint32_t time_scale;
    public int equal_picture_interval;
    public uint32_t num_ticks_per_picture;
}

internal unsafe struct aom_dec_model_info_t
{
    public uint32_t num_units_in_decoding_tick;
    public int encoder_decoder_buffer_delay_length;
    public int buffer_removal_time_length;
    public int frame_presentation_time_length;
}

internal unsafe struct aom_dec_model_op_parameters_t
{
    public int decoder_model_param_present_flag;
    public int64_t bitrate;
    public int64_t buffer_size;
    public uint32_t decoder_buffer_delay;
    public uint32_t encoder_buffer_delay;
    public int low_delay_mode_flag;
    public int display_model_param_present_flag;
    public int initial_display_delay;
}
