//-----------------------------------------------------------------------------
// Filename: onyx.cs
//
// Description: Port of:
//  - vp8/common/onyx.h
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

internal static unsafe partial class onyx
{
    // ---- onyx.h ----

    /* Create/destroy static data structures. */

    // enum END_USAGE
    internal const int USAGE_LOCAL_FILE_PLAYBACK = 0x0;
    internal const int USAGE_STREAM_FROM_SERVER = 0x1;
    internal const int USAGE_CONSTRAINED_QUALITY = 0x2;
    internal const int USAGE_CONSTANT_QUALITY = 0x3;

    // enum MODE
    internal const int MODE_REALTIME = 0x0;
    internal const int MODE_GOODQUALITY = 0x1;
    internal const int MODE_BESTQUALITY = 0x2;
    internal const int MODE_FIRSTPASS = 0x3;
    internal const int MODE_SECONDPASS = 0x4;
    internal const int MODE_SECONDPASS_BEST = 0x5;

    // enum FRAMETYPE_FLAGS
    internal const int FRAMEFLAGS_KEY = 1;
    internal const int FRAMEFLAGS_GOLDEN = 2;
    internal const int FRAMEFLAGS_ALTREF = 4;

    internal static void Scale2Ratio(int mode, int* hr, int* hs)
    {
  switch (mode) {
    case VP8E_NORMAL:
      *hr = 1;
      *hs = 1;
      break;
    case VP8E_FOURFIVE:
      *hr = 4;
      *hs = 5;
      break;
    case VP8E_THREEFIVE:
      *hr = 3;
      *hs = 5;
      break;
    case VP8E_ONETWO:
      *hr = 1;
      *hs = 2;
      break;
    default:
      *hr = 1;
      *hs = 1;
      Debug.Assert(0 != 0);
      break;
  }
}



}

internal unsafe struct VP8_CONFIG
{
    public int Version;
    public int Width;
    public int Height;
    public vpx_rational_t timebase;
    public uint target_bandwidth;
    public int noise_sensitivity;
    public int Sharpness;
    public int cpu_used;
    public uint rc_max_intra_bitrate_pct;
    public uint gf_cbr_boost_pct;
    public uint screen_content_mode;
    public int Mode;
    public int auto_key;
    public int key_freq;
    public int allow_lag;
    public int lag_in_frames;
    public int end_usage;
    public int under_shoot_pct;
    public int over_shoot_pct;
    public int64_t starting_buffer_level;
    public int64_t optimal_buffer_level;
    public int64_t maximum_buffer_size;
    public int64_t starting_buffer_level_in_ms;
    public int64_t optimal_buffer_level_in_ms;
    public int64_t maximum_buffer_size_in_ms;
    public int fixed_q;
    public int worst_allowed_q;
    public int best_allowed_q;
    public int cq_level;
    public int allow_spatial_resampling;
    public int resample_down_water_mark;
    public int resample_up_water_mark;
    public int allow_df;
    public int drop_frames_water_mark;
    public int two_pass_vbrbias;
    public int two_pass_vbrmin_section;
    public int two_pass_vbrmax_section;
    public int play_alternate;
    public int alt_freq;
    public int alt_q;
    public int key_q;
    public int gold_q;
    public int multi_threaded;
    public int token_partitions;
    public int encode_breakout;
    public uint error_resilient_mode;
    public int arnr_max_frames;
    public int arnr_strength;
    public int arnr_type;
    public vpx_fixed_buf_t two_pass_stats_in;
    public vpx_codec_pkt_list* output_pkt_list;
    public vp8e_tuning tuning;
    public uint number_of_layers;
    public fixed uint target_bitrate[VPX_TS_MAX_PERIODICITY];
    public fixed uint rate_decimator[VPX_TS_MAX_PERIODICITY];
    public uint periodicity;
    public fixed uint layer_id[VPX_TS_MAX_PERIODICITY];
}
