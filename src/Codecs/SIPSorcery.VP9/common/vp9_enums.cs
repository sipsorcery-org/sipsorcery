//-----------------------------------------------------------------------------
// Filename: vp9_enums.cs
//
// Description: Port of:
//  - vp9/common/vp9_enums.h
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
 *  Copyright (c) 2010 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_enums
{
    // ---- vp9_enums.h ----

    internal const int MI_SIZE_LOG2 = 3;
    internal const int MI_BLOCK_SIZE_LOG2 = (6 - MI_SIZE_LOG2);

    internal const int MI_SIZE = (1 << MI_SIZE_LOG2);
    internal const int MI_BLOCK_SIZE = (1 << MI_BLOCK_SIZE_LOG2);

    internal const int MI_MASK = (MI_BLOCK_SIZE - 1);

    // Bitstream profiles indicated by 2-3 bits in the uncompressed header.
    // 00: Profile 0.  8-bit 4:2:0 only.
    // 10: Profile 1.  8-bit 4:4:4, 4:2:2, and 4:4:0.
    // 01: Profile 2.  10-bit and 12-bit color only, with 4:2:0 sampling.
    // 110: Profile 3. 10-bit and 12-bit color only, with 4:2:2/4:4:4/4:4:0
    //                 sampling.
    // 111: Undefined profile.
    // enum BITSTREAM_PROFILE
    internal const int PROFILE_0 = 0;
    internal const int PROFILE_1 = 1;
    internal const int PROFILE_2 = 2;
    internal const int PROFILE_3 = 3;
    internal const int MAX_PROFILES = 4;

    // enum PARSE_RECON_FLAG
    internal const int PARSE = 1;
    internal const int RECON = 2;

    internal const int BLOCK_4X4 = 0;
    internal const int BLOCK_4X8 = 1;
    internal const int BLOCK_8X4 = 2;
    internal const int BLOCK_8X8 = 3;
    internal const int BLOCK_8X16 = 4;
    internal const int BLOCK_16X8 = 5;
    internal const int BLOCK_16X16 = 6;
    internal const int BLOCK_16X32 = 7;
    internal const int BLOCK_32X16 = 8;
    internal const int BLOCK_32X32 = 9;
    internal const int BLOCK_32X64 = 10;
    internal const int BLOCK_64X32 = 11;
    internal const int BLOCK_64X64 = 12;
    internal const int BLOCK_SIZES = 13;
    internal const int BLOCK_INVALID = BLOCK_SIZES;

    // enum PARTITION_TYPE
    internal const int PARTITION_NONE = 0;
    internal const int PARTITION_HORZ = 1;
    internal const int PARTITION_VERT = 2;
    internal const int PARTITION_SPLIT = 3;
    internal const int PARTITION_TYPES = 4;
    internal const int PARTITION_INVALID = PARTITION_TYPES;

    internal const int PARTITION_PLOFFSET = 4;
    internal const int PARTITION_CONTEXTS = (4 * PARTITION_PLOFFSET);

    // block transform size
    internal const int TX_4X4 = ((TX_SIZE)0);
    internal const int TX_8X8 = ((TX_SIZE)1);
    internal const int TX_16X16 = ((TX_SIZE)2);
    internal const int TX_32X32 = ((TX_SIZE)3);
    internal const int TX_SIZES = ((TX_SIZE)4);

    // frame transform mode
    // enum TX_MODE
    internal const int ONLY_4X4 = 0;
    internal const int ALLOW_8X8 = 1;
    internal const int ALLOW_16X16 = 2;
    internal const int ALLOW_32X32 = 3;
    internal const int TX_MODE_SELECT = 4;
    internal const int TX_MODES = 5;

    // enum TX_TYPE
    internal const int DCT_DCT = 0;
    internal const int ADST_DCT = 1;
    internal const int DCT_ADST = 2;
    internal const int ADST_ADST = 3;
    internal const int TX_TYPES = 4;

    // enum VP9_REFFRAME
    internal const int VP9_LAST_FLAG = 1<<0;
    internal const int VP9_GOLD_FLAG = 1<<1;
    internal const int VP9_ALT_FLAG = 1<<2;

    // enum PLANE_TYPE
    internal const int PLANE_TYPE_Y = 0;
    internal const int PLANE_TYPE_UV = 1;
    internal const int PLANE_TYPES = 2;

    internal const int DC_PRED = 0;
    internal const int V_PRED = 1;
    internal const int H_PRED = 2;
    internal const int D45_PRED = 3;
    internal const int D135_PRED = 4;
    internal const int D117_PRED = 5;
    internal const int D153_PRED = 6;
    internal const int D207_PRED = 7;
    internal const int D63_PRED = 8;
    internal const int TM_PRED = 9;
    internal const int NEARESTMV = 10;
    internal const int NEARMV = 11;
    internal const int ZEROMV = 12;
    internal const int NEWMV = 13;
    internal const int MB_MODE_COUNT = 14;

    internal const int INTRA_MODES = (TM_PRED + 1);

    internal const int INTER_MODES = (1 + NEWMV - NEARESTMV);

    internal const int SKIP_CONTEXTS = 3;
    internal const int INTER_MODE_CONTEXTS = 7;

    /* Segment Feature Masks */
    internal const int MAX_MV_REF_CANDIDATES = 2;

    internal const int INTRA_INTER_CONTEXTS = 4;
    internal const int COMP_INTER_CONTEXTS = 5;
    internal const int REF_CONTEXTS = 5;

}
