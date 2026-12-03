//-----------------------------------------------------------------------------
// Filename: vp9_job_queue.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_job_queue.h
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
 *  Copyright (c) 2017 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_job_queue_enc
{
    // ---- vp9_job_queue.h ----

    // enum JOB_TYPE
    internal const int FIRST_PASS_JOB = 0;
    internal const int ENCODE_JOB = 1;
    internal const int ARNR_JOB = 2;
    internal const int NUM_JOB_TYPES = 3;




}

// Encode job parameters
internal unsafe struct JobNode
{
    public int vert_unit_row_num;
    public int tile_col_id;
    public int tile_row_id;
}

// Job queue element parameters
internal unsafe struct JobQueue
{
    public void* next;
    public JobNode job_info;
}

// Job queue handle
internal unsafe struct JobQueueHandle
{
    public void* next;
    public int num_jobs_acquired;
}
