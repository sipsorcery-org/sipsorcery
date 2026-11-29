//-----------------------------------------------------------------------------
// Filename: vp9_thread_common.cs
//
// Description: Port of:
//  - vp9/common/vp9_thread_common.h
//  - vp9/common/vp9_thread_common.c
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

internal static unsafe partial class vp9_thread_common
{
    // ---- vp9_thread_common.h ----


    // Allocate memory for loopfilter row synchronization.

    // Deallocate loopfilter synchronization related mutex and data.

    // Multi-threaded loopfilter that uses the tile threads.

    // Multi-threaded loopfilter initialisations

    // ---- vp9_thread_common.c ----

    private static void sync_read(VP9LfSync* lf_sync, int r, int c)
    {
  worker_threads.lf_sync_read(lf_sync, r, c);
}

    private static void sync_write(VP9LfSync* lf_sync, int r, int c, int sb_cols)
    {
  worker_threads.lf_sync_write(lf_sync, r, c, sb_cols);
}

    // Implement row loopfiltering for each thread.
    private static void thread_loop_filter_rows(YV12_BUFFER_CONFIG* frame_buffer, VP9_COMMON* cm, macroblockd_plane* planes, int start, int stop, int y_only, VP9LfSync* lf_sync)
    {
  int num_planes = (y_only != 0) ? 1 : MAX_MB_PLANE;
  int sb_cols = mi_cols_aligned_to_sb(cm->mi_cols) >> MI_BLOCK_SIZE_LOG2;
  int num_active_workers = lf_sync->num_active_workers;
  int mi_row; int mi_col;
  lf_path path;
  if (y_only != 0)
    path = LF_PATH_444;
  else if (planes[1].subsampling_y == 1 && planes[1].subsampling_x == 1)
    path = LF_PATH_420;
  else if (planes[1].subsampling_y == 0 && planes[1].subsampling_x == 0)
    path = LF_PATH_444;
  else
    path = LF_PATH_SLOW;

  Debug.Assert(num_active_workers > 0);

  for (mi_row = start; mi_row < stop;
       mi_row += num_active_workers * MI_BLOCK_SIZE) {
    MODE_INFO** mi = cm->mi_grid_visible + mi_row * cm->mi_stride;
    LOOP_FILTER_MASK* lfm = get_lfm(&cm->lf, mi_row, 0);

    for (mi_col = 0; mi_col < cm->mi_cols; mi_col += MI_BLOCK_SIZE, ++lfm) {
      int r = mi_row >> MI_BLOCK_SIZE_LOG2;
      int c = mi_col >> MI_BLOCK_SIZE_LOG2;
      int plane;

      sync_read(lf_sync, r, c);

      vp9_setup_dst_planes(planes, frame_buffer, mi_row, mi_col);

      vp9_adjust_mask(cm, mi_row, mi_col, lfm);

      vp9_filter_block_plane_ss00(cm, &planes[0], mi_row, lfm);
      for (plane = 1; plane < num_planes; ++plane) {
        switch (path) {
          case LF_PATH_420:
            vp9_filter_block_plane_ss11(cm, &planes[plane], mi_row, lfm);
            break;
          case LF_PATH_444:
            vp9_filter_block_plane_ss00(cm, &planes[plane], mi_row, lfm);
            break;
          case LF_PATH_SLOW:
            vp9_filter_block_plane_non420(cm, &planes[plane], mi + mi_col,
                                          mi_row, mi_col);
            break;
        }
      }

      sync_write(lf_sync, r, c, sb_cols);
    }
  }
}

    // Row-based multi-threaded loopfilter hook
    internal static int loop_filter_row_worker(void* arg1, void* arg2)
    {
  VP9LfSync* lf_sync = (VP9LfSync *)arg1;
  LFWorkerData* lf_data = (LFWorkerData *)arg2;
  thread_loop_filter_rows(lf_data->frame_buffer, lf_data->cm, (macroblockd_plane*)&(lf_data->planes),
                          lf_data->start, lf_data->stop, lf_data->y_only,
                          lf_sync);
  return 1;
}

    private static void loop_filter_rows_mt(YV12_BUFFER_CONFIG* frame, VP9_COMMON* cm, macroblockd_plane* planes, int start, int stop, int y_only, VPxWorker* workers, int nworkers, VP9LfSync* lf_sync)
    {
  VPxWorkerInterface* winterface = vpx_get_worker_interface();
  // Number of superblock rows and cols
  int sb_rows = mi_cols_aligned_to_sb(cm->mi_rows) >> MI_BLOCK_SIZE_LOG2;
  int num_tile_cols = 1 << cm->log2_tile_cols;
  // Limit the number of workers to prevent changes in frame dimensions from
  // causing incorrect sync calculations when sb_rows < threads/tile_cols.
  // Further restrict them by the number of tile columns should the user
  // request more as this implementation doesn't scale well beyond that.
  int num_workers = VPXMIN(nworkers, VPXMIN(num_tile_cols, sb_rows));
  int i;

  if (((lf_sync->sync_range) == 0) || sb_rows != lf_sync->rows ||
      num_workers > lf_sync->num_workers) {
    vp9_loop_filter_dealloc(lf_sync);
    vp9_loop_filter_alloc(lf_sync, cm, sb_rows, cm->width, num_workers);
  }
  lf_sync->num_active_workers = num_workers;

  // Initialize cur_sb_col to -1 for all SB rows.
  memset(lf_sync->cur_sb_col, -1, sizeof(int) * sb_rows);

  // Set up loopfilter thread data.
  // The decoder is capping num_workers because it has been observed that using
  // more threads on the loopfilter than there are cores will hurt performance
  // on Android. This is because the system will only schedule the tile decode
  // workers on cores equal to the number of tile columns. Then if the decoder
  // tries to use more threads for the loopfilter, it will hurt performance
  // because of contention. If the multithreading code changes in the future
  // then the number of workers used by the loopfilter should be revisited.
  for (i = 0; i < num_workers; ++i) {
    VPxWorker* worker = &workers[i];
    LFWorkerData* lf_data = &lf_sync->lfdata[i];

    worker->hook = &loop_filter_row_worker;
    worker->data1 = lf_sync;
    worker->data2 = lf_data;

    // Loopfilter data
    vp9_loop_filter_data_reset(lf_data, frame, cm, planes);
    lf_data->start = start + i * MI_BLOCK_SIZE;
    lf_data->stop = stop;
    lf_data->y_only = y_only;

    // Start loopfiltering
    if (i == num_workers - 1) {
      winterface->execute(worker);
    } else {
      winterface->launch(worker);
    }
  }

  // Wait till all rows are finished
  for (i = 0; i < num_workers; ++i) {
    winterface->sync(&workers[i]);
  }
}

    internal static void vp9_loop_filter_frame_mt(YV12_BUFFER_CONFIG* frame, VP9_COMMON* cm, macroblockd_plane* planes, int frame_filter_level, int y_only, int partial_frame, VPxWorker* workers, int num_workers, VP9LfSync* lf_sync)
    {
  int start_mi_row; int end_mi_row; int mi_rows_to_filter;

  if (frame_filter_level == 0) return;

  start_mi_row = 0;
  mi_rows_to_filter = cm->mi_rows;
  if ((partial_frame != 0) && cm->mi_rows > 8) {
    start_mi_row = cm->mi_rows >> 1;
    start_mi_row &= unchecked((int)0xfffffff8);
    mi_rows_to_filter = VPXMAX(cm->mi_rows / 8, 8);
  }
  end_mi_row = start_mi_row + mi_rows_to_filter;
  vp9_loop_filter_frame_init(cm, frame_filter_level);

  loop_filter_rows_mt(frame, cm, planes, start_mi_row, end_mi_row, y_only,
                      workers, num_workers, lf_sync);
}

    internal static void vp9_lpf_mt_init(VP9LfSync* lf_sync, VP9_COMMON* cm, int frame_filter_level, int num_workers)
    {
  int sb_rows = mi_cols_aligned_to_sb(cm->mi_rows) >> MI_BLOCK_SIZE_LOG2;

  if (frame_filter_level == 0) return;

  if (((lf_sync->sync_range) == 0) || sb_rows != lf_sync->rows ||
      num_workers > lf_sync->num_workers) {
    vp9_loop_filter_dealloc(lf_sync);
    vp9_loop_filter_alloc(lf_sync, cm, sb_rows, cm->width, num_workers);
  }

  // Initialize cur_sb_col to -1 for all SB rows.
  memset(lf_sync->cur_sb_col, -1, sizeof(int) * sb_rows);

  lf_sync->corrupted = 0;

  memset(lf_sync->num_tiles_done, 0,
         sizeof(int) * sb_rows);
  cm->lf_row = 0;
}

    // Set up nsync by width.
    private static int get_sync_range(int width)
    {
  // nsync numbers are picked by testing. For example, for 4k
  // video, using 4 gives best performance.
  if (width < 640)
    return 1;
  else if (width <= 1280)
    return 2;
  else if (width <= 4096)
    return 4;
  else
    return 8;
}

    // Allocate memory for lf row synchronization
    internal static void vp9_loop_filter_alloc(VP9LfSync* lf_sync, VP9_COMMON* cm, int rows, int width, int num_workers)
    {
  lf_sync->rows = rows;

  { Debug.Assert((&cm->error)->setjmp != 0); lf_sync->lfdata = (LFWorkerData*)(vpx_malloc(num_workers * sizeof(LFWorkerData))); if (lf_sync->lfdata == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate lf_sync->lfdata"); }
  lf_sync->num_workers = num_workers;
  lf_sync->num_active_workers = lf_sync->num_workers;

  { Debug.Assert((&cm->error)->setjmp != 0); lf_sync->cur_sb_col = (int*)(vpx_malloc(sizeof(int) * rows)); if (lf_sync->cur_sb_col == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate lf_sync->cur_sb_col"); }

  { Debug.Assert((&cm->error)->setjmp != 0); lf_sync->num_tiles_done = (int*)(vpx_malloc(sizeof(int) * mi_cols_aligned_to_sb(cm->mi_rows) >> MI_BLOCK_SIZE_LOG2)); if (lf_sync->num_tiles_done == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate lf_sync->num_tiles_done"); }

  // Set up nsync.
  lf_sync->sync_range = get_sync_range(width);
}

    // Deallocate lf synchronization related mutex and data
    internal static void vp9_loop_filter_dealloc(VP9LfSync* lf_sync)
    {
  Debug.Assert(lf_sync != null);

  vpx_free(lf_sync->lfdata);
  vpx_free(lf_sync->cur_sb_col);
  vpx_free(lf_sync->num_tiles_done);
  // clear the structure as the source of this call may be a resize in which
  // case this call will be followed by an _alloc() which may fail.
  vp9_zero(ref *lf_sync);
}

    private static int get_next_row(VP9_COMMON* cm, VP9LfSync* lf_sync)
    {
  int return_val = -1;
  int max_rows = cm->mi_rows;

  _ = lf_sync;
  if (cm->lf_row < max_rows) {
    return_val = cm->lf_row;
    cm->lf_row += MI_BLOCK_SIZE;
  }

  return return_val;
}

    internal static void vp9_loopfilter_rows(LFWorkerData* lf_data, VP9LfSync* lf_sync)
    {
  int mi_row;
  VP9_COMMON* cm = lf_data->cm;

  while ((mi_row = get_next_row(cm, lf_sync)) != -1 && mi_row < cm->mi_rows) {
    lf_data->start = mi_row;
    lf_data->stop = mi_row + MI_BLOCK_SIZE;

    thread_loop_filter_rows(lf_data->frame_buffer, lf_data->cm, (macroblockd_plane*)&(lf_data->planes),
                            lf_data->start, lf_data->stop, lf_data->y_only,
                            lf_sync);
  }
}

    internal static void vp9_set_row(VP9LfSync* lf_sync, int num_tiles, int row, int is_last_row, int corrupted)
    {
  _ = lf_sync;
  _ = num_tiles;
  _ = row;
  _ = is_last_row;
  _ = corrupted;
}

    internal static void vp9_loopfilter_job(LFWorkerData* lf_data, VP9LfSync* lf_sync)
    {
  thread_loop_filter_rows(lf_data->frame_buffer, lf_data->cm, (macroblockd_plane*)&(lf_data->planes),
                          lf_data->start, lf_data->stop, lf_data->y_only,
                          lf_sync);
}

    // Accumulate frame counts.
    internal static void vp9_accumulate_frame_counts(FRAME_COUNTS* accum, FRAME_COUNTS* counts, int is_dec)
    {
  int i; int j; int k; int l; int m;

  for (i = 0; i < BLOCK_SIZE_GROUPS; i++)
    for (j = 0; j < INTRA_MODES; j++)
      accum->y_mode[i][j] += counts->y_mode[i][j];

  for (i = 0; i < INTRA_MODES; i++)
    for (j = 0; j < INTRA_MODES; j++)
      accum->uv_mode[i][j] += counts->uv_mode[i][j];

  for (i = 0; i < PARTITION_CONTEXTS; i++)
    for (j = 0; j < PARTITION_TYPES; j++)
      accum->partition[i][j] += counts->partition[i][j];

  if (is_dec != 0) {
    int n;
    for (i = 0; i < TX_SIZES; i++)
      for (j = 0; j < PLANE_TYPES; j++)
        for (k = 0; k < REF_TYPES; k++)
          for (l = 0; l < COEF_BANDS; l++)
            for (m = 0; m < COEFF_CONTEXTS; m++) {
              accum->eob_branch[i][j][k][l][m] +=
                  counts->eob_branch[i][j][k][l][m];
              for (n = 0; n < UNCONSTRAINED_NODES + 1; n++)
                accum->coef[i][j][k][l][m][n] += counts->coef[i][j][k][l][m][n];
            }
  } else {
    for (i = 0; i < TX_SIZES; i++)
      for (j = 0; j < PLANE_TYPES; j++)
        for (k = 0; k < REF_TYPES; k++)
          for (l = 0; l < COEF_BANDS; l++)
            for (m = 0; m < COEFF_CONTEXTS; m++)
              accum->eob_branch[i][j][k][l][m] +=
                  counts->eob_branch[i][j][k][l][m];
    // In the encoder, coef is only updated at frame
    // level, so not need to accumulate it here.
    // for (n = 0; n < UNCONSTRAINED_NODES + 1; n++)
    //   accum->coef[i][j][k][l][m][n] +=
    //       counts->coef[i][j][k][l][m][n];
  }

  for (i = 0; i < SWITCHABLE_FILTER_CONTEXTS; i++)
    for (j = 0; j < SWITCHABLE_FILTERS; j++)
      accum->switchable_interp[i][j] += counts->switchable_interp[i][j];

  for (i = 0; i < INTER_MODE_CONTEXTS; i++)
    for (j = 0; j < INTER_MODES; j++)
      accum->inter_mode[i][j] += counts->inter_mode[i][j];

  for (i = 0; i < INTRA_INTER_CONTEXTS; i++)
    for (j = 0; j < 2; j++)
      accum->intra_inter[i][j] += counts->intra_inter[i][j];

  for (i = 0; i < COMP_INTER_CONTEXTS; i++)
    for (j = 0; j < 2; j++) accum->comp_inter[i][j] += counts->comp_inter[i][j];

  for (i = 0; i < REF_CONTEXTS; i++)
    for (j = 0; j < 2; j++)
      for (k = 0; k < 2; k++)
        accum->single_ref[i][j][k] += counts->single_ref[i][j][k];

  for (i = 0; i < REF_CONTEXTS; i++)
    for (j = 0; j < 2; j++) accum->comp_ref[i][j] += counts->comp_ref[i][j];

  for (i = 0; i < TX_SIZE_CONTEXTS; i++) {
    for (j = 0; j < TX_SIZES; j++)
      accum->tx.p32x32[i][j] += counts->tx.p32x32[i][j];

    for (j = 0; j < TX_SIZES - 1; j++)
      accum->tx.p16x16[i][j] += counts->tx.p16x16[i][j];

    for (j = 0; j < TX_SIZES - 2; j++)
      accum->tx.p8x8[i][j] += counts->tx.p8x8[i][j];
  }

  for (i = 0; i < TX_SIZES; i++)
    accum->tx.tx_totals[i] += counts->tx.tx_totals[i];

  for (i = 0; i < SKIP_CONTEXTS; i++)
    for (j = 0; j < 2; j++) accum->skip[i][j] += counts->skip[i][j];

  for (i = 0; i < MV_JOINTS; i++) accum->mv.joints[i] += counts->mv.joints[i];

  for (k = 0; k < 2; k++) {
    nmv_component_counts* comps = &accum->mv.comps[k];
    nmv_component_counts* comps_t = &counts->mv.comps[k];

    for (i = 0; i < 2; i++) {
      comps->sign[i] += comps_t->sign[i];
      comps->class0_hp[i] += comps_t->class0_hp[i];
      comps->hp[i] += comps_t->hp[i];
    }

    for (i = 0; i < MV_CLASSES; i++) comps->classes[i] += comps_t->classes[i];

    for (i = 0; i < CLASS0_SIZE; i++) {
      comps->class0[i] += comps_t->class0[i];
      for (j = 0; j < MV_FP_SIZE; j++)
        comps->class0_fp[i][j] += comps_t->class0_fp[i][j];
    }

    for (i = 0; i < MV_OFFSET_BITS; i++)
      for (j = 0; j < 2; j++) comps->bits[i][j] += comps_t->bits[i][j];

    for (i = 0; i < MV_FP_SIZE; i++) comps->fp[i] += comps_t->fp[i];
  }
}
}

// Loopfilter row synchronization
internal unsafe struct VP9LfSync
{
    public int* cur_sb_col;
    public int sync_range;
    public int rows;
    public LFWorkerData* lfdata;
    public int num_workers;
    public int num_active_workers;
    public int* num_tiles_done;
    public int corrupted;
}
