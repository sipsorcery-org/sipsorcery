//-----------------------------------------------------------------------------
// Filename: vp9_ethread.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_ethread.h
//  - vp9/encoder/vp9_ethread.c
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
 *  Copyright (c) 2014 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_ethread
{
    // ---- vp9_ethread.h ----

    internal const int MAX_NUM_TILE_COLS = (1 << 6);
    internal const int MAX_NUM_TILE_ROWS = 4;
    internal const int MAX_NUM_THREADS = 64;



    // Frees EncWorkerData related allocations made by vp9_encode_*_mt().
    // row_mt specific data is freed with vp9_row_mt_mem_dealloc() and is not
    // called by this function.

    // Allocate memory for row based multi-threading synchronization.

    // Deallocate row based multi-threading synchronization related mutex and data.

    // ---- vp9_ethread.c ----

    private static void accumulate_rd_opt(ThreadData* td, ThreadData* td_t)
    {
  int i; int j; int k; int l; int m; int n;

  for (i = 0; i < REFERENCE_MODES; i++)
    td->rd_counts.comp_pred_diff[i] += td_t->rd_counts.comp_pred_diff[i];

  for (i = 0; i < SWITCHABLE_FILTER_CONTEXTS; i++)
    td->rd_counts.filter_diff[i] += td_t->rd_counts.filter_diff[i];

  for (i = 0; i < TX_SIZES; i++)
    for (j = 0; j < PLANE_TYPES; j++)
      for (k = 0; k < REF_TYPES; k++)
        for (l = 0; l < COEF_BANDS; l++)
          for (m = 0; m < COEFF_CONTEXTS; m++)
            for (n = 0; n < ENTROPY_TOKENS; n++)
              td->rd_counts.coef_counts[i][j][k][l][m][n] +=
                  td_t->rd_counts.coef_counts[i][j][k][l][m][n];
}

    internal static int enc_worker_hook(void* arg1, void* unused)
    {
  EncWorkerData* thread_data = (EncWorkerData *)arg1;
  VP9_COMP* cpi = thread_data->cpi;
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  int tile_rows = 1 << cm->log2_tile_rows;
  int t;

  _ = unused;

  for (t = thread_data->start; t < tile_rows * tile_cols;
       t += cpi->num_workers) {
    int tile_row = t / tile_cols;
    int tile_col = t % tile_cols;

    vp9_encode_tile(cpi, thread_data->td, tile_row, tile_col);
  }

  return 1;
}

    private static int get_max_tile_cols(VP9_COMP* cpi)
    {
  int aligned_width = ALIGN_POWER_OF_TWO(cpi->oxcf.width, MI_SIZE_LOG2);
  int mi_cols = aligned_width >> MI_SIZE_LOG2;
  int min_log2_tile_cols; int max_log2_tile_cols;
  int log2_tile_cols;

  vp9_get_tile_n_bits(mi_cols, &min_log2_tile_cols, &max_log2_tile_cols);
  log2_tile_cols =
      clamp(cpi->oxcf.tile_columns, min_log2_tile_cols, max_log2_tile_cols);
  if (cpi->oxcf.target_level == LEVEL_AUTO) {
    int level_tile_cols = log_tile_cols_from_picsize_level((uint)(cpi->common.width), (uint)(cpi->common.height));
    if (log2_tile_cols > level_tile_cols) {
      log2_tile_cols = VPXMAX(level_tile_cols, min_log2_tile_cols);
    }
  }
  return (1 << log2_tile_cols);
}

    private static void create_enc_workers(VP9_COMP* cpi, int num_workers)
    {
  VP9_COMMON* cm = &cpi->common;
  VPxWorkerInterface* winterface = vpx_get_worker_interface();
  int i;
  // While using SVC, we need to allocate threads according to the highest
  // resolution. When row based multithreading is enabled, it is OK to
  // allocate more threads than the number of max tile columns.
  if (((cpi->use_svc) != 0) && ((cpi->row_mt) == 0)) {
    int max_tile_cols = get_max_tile_cols(cpi);
    num_workers = VPXMIN(cpi->oxcf.max_threads, max_tile_cols);
  }
  Debug.Assert(num_workers > 0);
  if (num_workers == cpi->num_workers) return;
  vp9_loop_filter_dealloc(&cpi->lf_row_sync);
  vp9_bitstream_encode_tiles_buffer_dealloc(cpi);
  vp9_encode_free_mt_data(cpi);

  { Debug.Assert((&cm->error)->setjmp != 0); cpi->workers = (VPxWorker*)(vpx_malloc(num_workers * sizeof(VPxWorker))); if (cpi->workers == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->workers"); }

  { Debug.Assert((&cm->error)->setjmp != 0); cpi->tile_thr_data = (EncWorkerData*)(vpx_calloc(num_workers, sizeof(EncWorkerData))); if (cpi->tile_thr_data == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cpi->tile_thr_data"); }

  for (i = 0; i < num_workers; i++) {
    VPxWorker* worker = &cpi->workers[i];
    EncWorkerData* thread_data = &cpi->tile_thr_data[i];

    ++cpi->num_workers;
    winterface->init(worker);
    worker->thread_name = cstr("vpx enc worker");

    if (i < num_workers - 1) {
      thread_data->cpi = cpi;

      // Allocate thread data.
      { Debug.Assert((&cm->error)->setjmp != 0); thread_data->td = (ThreadData*)(vpx_memalign(32, sizeof(ThreadData))); if (thread_data->td == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate thread_data->td"); }
      vp9_zero(ref *thread_data->td);

      // Set up pc_tree.
      thread_data->td->leaf_tree = null;
      thread_data->td->pc_tree = null;
      vp9_setup_pc_tree(cm, thread_data->td);

      // Allocate frame counters in thread data.
      { Debug.Assert((&cm->error)->setjmp != 0); thread_data->td->counts = (FRAME_COUNTS*)(vpx_calloc(1, sizeof(FRAME_COUNTS))); if (thread_data->td->counts == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate thread_data->td->counts"); }

      // Create threads
      if ((winterface->reset(worker)) == 0)
        vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                           "Tile encoder thread creation failed");
    } else {
      // Main thread acts as a worker and uses the thread data in cpi.
      thread_data->cpi = cpi;
      thread_data->td = &cpi->td;
    }
    winterface->sync(worker);
  }
}

    private static void launch_enc_workers(VP9_COMP* cpi, VPxWorkerHook hook, void* data2, int num_workers)
    {
  VPxWorkerInterface* winterface = vpx_get_worker_interface();
  int i;

  for (i = 0; i < num_workers; i++) {
    VPxWorker* worker = &cpi->workers[i];
    worker->hook = hook;
    worker->data1 = &cpi->tile_thr_data[i];
    worker->data2 = data2;
  }

  // Encode a frame
  for (i = 0; i < num_workers; i++) {
    VPxWorker* worker = &cpi->workers[i];
    EncWorkerData* thread_data = (EncWorkerData *)worker->data1;

    // Set the starting tile for each thread.
    thread_data->start = i;

    if (i == cpi->num_workers - 1)
      winterface->execute(worker);
    else
      winterface->launch(worker);
  }

  // Encoding ends.
  for (i = 0; i < num_workers; i++) {
    VPxWorker* worker = &cpi->workers[i];
    winterface->sync(worker);
  }
}

    internal static void vp9_encode_free_mt_data(VP9_COMP* cpi)
    {
  int t;
  for (t = 0; t < cpi->num_workers; ++t) {
    VPxWorker* worker = &cpi->workers[t];
    EncWorkerData* thread_data = &cpi->tile_thr_data[t];

    // Deallocate allocated threads.
    vpx_get_worker_interface()->end(worker);

    // Deallocate allocated thread data.
    if (t < cpi->num_workers - 1) {
      vpx_free(thread_data->td->counts);
      vp9_free_pc_tree(thread_data->td);
      vpx_free(thread_data->td);
    }
  }
  vpx_free(cpi->tile_thr_data);
  cpi->tile_thr_data = null;
  vpx_free(cpi->workers);
  cpi->workers = null;
  cpi->num_workers = 0;
}

    internal static void vp9_encode_tiles_mt(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  int num_workers = VPXMIN(cpi->oxcf.max_threads, tile_cols);
  int i;

  vp9_init_tile_data(cpi);

  create_enc_workers(cpi, num_workers);

  for (i = 0; i < num_workers; i++) {
    EncWorkerData* thread_data = &cpi->tile_thr_data[i];

    // Before encoding a frame, copy the thread data from cpi.
    if (thread_data->td != &cpi->td) {
      thread_data->td->mb = cpi->td.mb;
      thread_data->td->rd_counts = cpi->td.rd_counts;
    }
    if (thread_data->td->counts != &cpi->common.counts) {
      memcpy(thread_data->td->counts, &cpi->common.counts,
             sizeof(FRAME_COUNTS));
    }

    // Handle use_nonrd_pick_mode case.
    if ((cpi->sf.use_nonrd_pick_mode) != 0) {
      MACROBLOCK* x = &thread_data->td->mb;
      MACROBLOCKD* xd = &x->e_mbd;
      macroblock_plane* p = (macroblock_plane*)&(x->plane);
      macroblockd_plane* pd = (macroblockd_plane*)&(xd->plane);
      PICK_MODE_CONTEXT* ctx = &thread_data->td->pc_root->none;
      int j;

      for (j = 0; j < MAX_MB_PLANE; ++j) {
        p[j].coeff = ctx->coeff_pbuf[j][0];
        p[j].qcoeff = ctx->qcoeff_pbuf[j][0];
        pd[j].dqcoeff = ctx->dqcoeff_pbuf[j][0];
        p[j].eobs = ctx->eobs_pbuf[j][0];
      }
    }
  }

  launch_enc_workers(cpi, &enc_worker_hook, null, num_workers);

  for (i = 0; i < num_workers; i++) {
    VPxWorker* worker = &cpi->workers[i];
    EncWorkerData* thread_data = (EncWorkerData *)worker->data1;

    // Accumulate counters.
    if (i < cpi->num_workers - 1) {
      vp9_accumulate_frame_counts(&cm->counts, thread_data->td->counts, 0);
      accumulate_rd_opt(&cpi->td, thread_data->td);
    }
  }
}

    // Allocate memory for row synchronization
    internal static void vp9_row_mt_sync_mem_alloc(VP9RowMTSync* row_mt_sync, VP9_COMMON* cm, int rows)
    {
  row_mt_sync->rows = rows;

  { Debug.Assert((&cm->error)->setjmp != 0); row_mt_sync->cur_col = (int*)(vpx_malloc(sizeof(int) * rows)); if (row_mt_sync->cur_col == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate row_mt_sync->cur_col"); }

  // Set up nsync.
  row_mt_sync->sync_range = 1;
}

    // Deallocate row based multi-threading synchronization related mutex and data
    internal static void vp9_row_mt_sync_mem_dealloc(VP9RowMTSync* row_mt_sync)
    {
  if (row_mt_sync != null) {
    vpx_free(row_mt_sync->cur_col);
    // clear the structure as the source of this call may be dynamic change
    // in tiles in which case this call will be followed by an _alloc()
    // which may fail.
    vp9_zero(ref *row_mt_sync);
  }
}

    internal static void vp9_row_mt_sync_read(VP9RowMTSync* row_mt_sync, int r, int c)
    {
  worker_threads.row_mt_sync_read(row_mt_sync, r, c);
}

    internal static void vp9_row_mt_sync_read_dummy(VP9RowMTSync* row_mt_sync, int r, int c)
    {
  _ = row_mt_sync;
  _ = r;
  _ = c;
  return;
}

    internal static void vp9_row_mt_sync_write(VP9RowMTSync* row_mt_sync, int r, int c, int cols)
    {
  worker_threads.row_mt_sync_write(row_mt_sync, r, c, cols);
}

    internal static void vp9_row_mt_sync_write_dummy(VP9RowMTSync* row_mt_sync, int r, int c, int cols)
    {
  _ = row_mt_sync;
  _ = r;
  _ = c;
  _ = cols;
  return;
}

    internal static int enc_row_mt_worker_hook(void* arg1, void* arg2)
    {
  EncWorkerData* thread_data = (EncWorkerData *)arg1;
  MultiThreadHandle* multi_thread_ctxt = (MultiThreadHandle *)arg2;
  VP9_COMP* cpi = thread_data->cpi;
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  int tile_row; int tile_col;
  int end_of_frame;
  int thread_id = thread_data->thread_id;
  int cur_tile_id = multi_thread_ctxt->thread_id_to_tile_id[thread_id];
  JobNode* proc_job = null;
  int mi_row;

  end_of_frame = 0;
  while (0 == end_of_frame) {
    // Get the next job in the queue
    proc_job =
        (JobNode *)vp9_enc_grp_get_next_job(multi_thread_ctxt, cur_tile_id);
    if (null == proc_job) {
      // Query for the status of other tiles
      end_of_frame = vp9_get_tiles_proc_status(
          multi_thread_ctxt, thread_data->tile_completion_status, &cur_tile_id,
          tile_cols);
    } else {
      tile_col = proc_job->tile_col_id;
      tile_row = proc_job->tile_row_id;
      mi_row = proc_job->vert_unit_row_num * MI_BLOCK_SIZE;

      vp9_encode_sb_row(cpi, thread_data->td, tile_row, tile_col, mi_row);
    }
  }
  return 1;
}

    internal static void vp9_encode_tiles_row_mt(VP9_COMP* cpi)
    {
  VP9_COMMON* cm = &cpi->common;
  int tile_cols = 1 << cm->log2_tile_cols;
  int tile_rows = 1 << cm->log2_tile_rows;
  MultiThreadHandle* multi_thread_ctxt = &cpi->multi_thread_ctxt;
  int num_workers = VPXMAX(cpi->oxcf.max_threads, 1);
  int i;

  if (multi_thread_ctxt->allocated_tile_cols < tile_cols ||
      multi_thread_ctxt->allocated_tile_rows < tile_rows ||
      multi_thread_ctxt->allocated_vert_unit_rows < cm->mb_rows) {
    vp9_row_mt_mem_dealloc(cpi);
    vp9_init_tile_data(cpi);
    vp9_row_mt_mem_alloc(cpi);
  } else {
    vp9_init_tile_data(cpi);
  }

  create_enc_workers(cpi, num_workers);

  vp9_assign_tile_to_thread(multi_thread_ctxt, tile_cols, cpi->num_workers);

  vp9_prepare_job_queue(cpi, ENCODE_JOB);

  vp9_multi_thread_tile_init(cpi);

  for (i = 0; i < num_workers; i++) {
    EncWorkerData* thread_data;
    thread_data = &cpi->tile_thr_data[i];
    // Before encoding a frame, copy the thread data from cpi.
    if (thread_data->td != &cpi->td) {
      thread_data->td->mb = cpi->td.mb;
      thread_data->td->rd_counts = cpi->td.rd_counts;
    }
    if (thread_data->td->counts != &cpi->common.counts) {
      memcpy(thread_data->td->counts, &cpi->common.counts,
             sizeof(FRAME_COUNTS));
    }

    // Handle use_nonrd_pick_mode case.
    if ((cpi->sf.use_nonrd_pick_mode) != 0) {
      MACROBLOCK* x = &thread_data->td->mb;
      MACROBLOCKD* xd = &x->e_mbd;
      macroblock_plane* p = (macroblock_plane*)&(x->plane);
      macroblockd_plane* pd = (macroblockd_plane*)&(xd->plane);
      PICK_MODE_CONTEXT* ctx = &thread_data->td->pc_root->none;
      int j;

      for (j = 0; j < MAX_MB_PLANE; ++j) {
        p[j].coeff = ctx->coeff_pbuf[j][0];
        p[j].qcoeff = ctx->qcoeff_pbuf[j][0];
        pd[j].dqcoeff = ctx->dqcoeff_pbuf[j][0];
        p[j].eobs = ctx->eobs_pbuf[j][0];
      }
    }
  }

  launch_enc_workers(cpi, &enc_row_mt_worker_hook, multi_thread_ctxt,
                     num_workers);

  for (i = 0; i < num_workers; i++) {
    VPxWorker* worker = &cpi->workers[i];
    EncWorkerData* thread_data = (EncWorkerData *)worker->data1;

    // Accumulate counters.
    if (i < cpi->num_workers - 1) {
      vp9_accumulate_frame_counts(&cm->counts, thread_data->td->counts, 0);
      accumulate_rd_opt(&cpi->td, thread_data->td);
    }
  }
}
}

internal unsafe struct EncWorkerData
{
    public VP9_COMP* cpi;
    public ThreadData* td;
    public int start;
    public int thread_id;
    public fixed int tile_completion_status[MAX_NUM_TILE_COLS];
}

// Encoder row synchronization
internal unsafe struct VP9RowMTSync
{
    public int* cur_col;
    public int sync_range;
    public int rows;
}
