//-----------------------------------------------------------------------------
// Filename: ppflags.cs
//
// Description: Port of:
//  - vp8/common/ppflags.h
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

internal static unsafe partial class ppflags
{
    // ---- ppflags.h ----

    // enum (anonymous)
    internal const int VP8D_NOFILTERING = 0;
    internal const int VP8D_DEBLOCK = 1<<0;
    internal const int VP8D_DEMACROBLOCK = 1<<1;
    internal const int VP8D_ADDNOISE = 1<<2;
    internal const int VP8D_MFQE = 1<<3;


}

internal unsafe struct vp8_ppflags_t
{
    public int post_proc_flag;
    public int deblocking_level;
    public int noise_level;
    public int display_ref_frame_flag;
    public int display_mb_modes_flag;
    public int display_b_modes_flag;
    public int display_mv_flag;
}
