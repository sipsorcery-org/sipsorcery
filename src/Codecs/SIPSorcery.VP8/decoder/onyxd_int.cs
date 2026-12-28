//-----------------------------------------------------------------------------
// Filename: onyxd_int.cs
//
// Description: Port of:
//  - vp8/decoder/onyxd_int.h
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

internal static unsafe partial class onyxd_int
{
    // ---- onyxd_int.h ----




    internal const int MAX_FB_MT_DEC = 32;




}

internal unsafe struct DECODETHREAD_DATA
{
    public int ithread;
    public void* ptr1;
    public void* ptr2;
}

internal unsafe struct MB_ROW_DEC
{
    public MACROBLOCKD mbd;
}

internal unsafe struct FRAGMENT_DATA
{
    public int enabled;
    public uint count;
    public P9<byte> ptrs;
    public fixed uint sizes[MAX_PARTITIONS];
}

internal unsafe struct frame_buffers
{
    public P32<VP8D_COMP> pbi;
}

internal unsafe struct VP8D_COMP
{
    public MACROBLOCKD mb;
    public P4<YV12_BUFFER_CONFIG> dec_fb_ref;
    public VP8_COMMON common;
    public A9<vp8_reader> mbc;
    public VP8D_CONFIG oxcf;
    public FRAGMENT_DATA fragments;
    public int ready_for_new_data;
    public vp8_prob prob_intra;
    public vp8_prob prob_last;
    public vp8_prob prob_gf;
    public vp8_prob prob_skip_false;
    public int ec_enabled;
    public int ec_active;
    public int decoded_key_frame;
    public int independent_partitions;
    public int frame_corrupt_residual;
    public vpx_decrypt_cb decrypt_cb;
    public void* decrypt_state;
}
