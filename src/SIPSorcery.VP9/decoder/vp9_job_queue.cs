//-----------------------------------------------------------------------------
// Filename: vp9_job_queue.cs
//
// Description: Port of:
//  - vp9/decoder/vp9_job_queue.h
//  - vp9/decoder/vp9_job_queue.c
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
 *  Copyright (c) 2018 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_job_queue
{
    // ---- vp9_job_queue.h ----


    // ---- vp9_job_queue.c ----

    internal static void vp9_jobq_init(JobQueueRowMt* jobq, uint8_t* buf, size_t buf_size)
    {
  jobq->buf_base = buf;
  jobq->buf_wr = buf;
  jobq->buf_rd = buf;
  jobq->buf_end = buf + buf_size;
  jobq->terminate = 0;
}

    internal static void vp9_jobq_reset(JobQueueRowMt* jobq)
    {
  jobq->buf_wr = jobq->buf_base;
  jobq->buf_rd = jobq->buf_base;
  jobq->terminate = 0;
}

    internal static void vp9_jobq_deinit(JobQueueRowMt* jobq)
    {
  vp9_jobq_reset(jobq);
}

    internal static void vp9_jobq_terminate(JobQueueRowMt* jobq)
    {
  jobq->terminate = 1;
}

    internal static int vp9_jobq_queue(JobQueueRowMt* jobq, void* job, size_t job_size)
    {
  int ret = 0;
  if (jobq->buf_end >= jobq->buf_wr + job_size) {
    memcpy(jobq->buf_wr, job, job_size);
    jobq->buf_wr = jobq->buf_wr + job_size;
    ret = 0;
  } else {
    /* Wrap around case is not supported */
    Debug.Assert(0 != 0);
    ret = 1;
  }
  return ret;
}

    internal static int vp9_jobq_dequeue(JobQueueRowMt* jobq, void* job, size_t job_size, int blocking)
    {
  int ret = 0;
  if (jobq->buf_end >= jobq->buf_rd + job_size) {
    while (1 != 0) {
      if (jobq->buf_wr >= jobq->buf_rd + job_size) {
        memcpy(job, jobq->buf_rd, job_size);
        jobq->buf_rd = jobq->buf_rd + job_size;
        ret = 0;
        break;
      } else {
        /* If all the entries have been dequeued, then break and return */
        if (jobq->terminate == 1) {
          ret = 1;
          break;
        }
        if (blocking == 1) {
        } else {
          /* If there is no job available,
           * and this is non blocking call then return fail */
          ret = 1;
          break;
        }
      }
    }
  } else {
    /* Wrap around case is not supported */
    ret = 1;
  }

  return ret;
}
}

internal unsafe struct JobQueueRowMt
{
    public uint8_t* buf_base;
    public uint8_t* buf_wr;
    public uint8_t* buf_rd;
    public uint8_t* buf_end;
    public int terminate;
}
