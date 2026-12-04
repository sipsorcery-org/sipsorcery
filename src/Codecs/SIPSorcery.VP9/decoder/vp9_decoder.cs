//-----------------------------------------------------------------------------
// Filename: vp9_decoder.cs
//
// Description: Port of:
//  - vp9/decoder/vp9_decoder.h
//  - vp9/decoder/vp9_decoder.c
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

internal static unsafe partial class vp9_decoder
{
    // ---- vp9_decoder.h ----

    internal const int EOBS_PER_SB_LOG2 = 8;
    internal const int DQCOEFFS_PER_SB_LOG2 = 12;
    internal const int PARTITIONS_PER_SB = 85;

    // enum JobType
    internal const int PARSE_JOB = 0;
    internal const int RECON_JOB = 1;
    internal const int LPF_JOB = 2;





    /* Structure to queue and dequeue row decode jobs */


    internal static uint8_t read_marker(vpx_decrypt_cb decrypt_cb, void* decrypt_state, uint8_t* data)
    {
  if (decrypt_cb != null) {
    uint8_t marker;
    decrypt_cb(decrypt_state, data, &marker, 1);
    return marker;
  }
  return *data;
}

    // This function is exposed for use in tests, as well as the inlined function
    // "read_marker".

    internal static void decrease_ref_count(int idx, RefCntBuffer* frame_bufs, BufferPool* pool)
    {
  if (idx >= 0 && frame_bufs[idx].ref_count > 0) {
    --frame_bufs[idx].ref_count;
    // A worker may only get a free framebuffer index when calling get_free_fb.
    // But the private buffer is not set up until finish decoding header.
    // So any error happens during decoding header, the frame_bufs will not
    // have valid priv buffer.
    if (((frame_bufs[idx].released) == 0) && frame_bufs[idx].ref_count == 0 &&
        ((frame_bufs[idx].raw_frame_buffer.priv) != null)) {
      pool->release_fb_cb(pool->cb_priv, &frame_bufs[idx].raw_frame_buffer);
      frame_bufs[idx].released = 1;
    }
  }
}

    // ---- vp9_decoder.c ----
    private static int initialize_dec_init_done = 0;

    private static void initialize_dec()
    {
  /* static initialize_dec_init_done hoisted to initialize_dec_init_done */

  if (initialize_dec_init_done == 0) {
    vp9_rtcd();
    vpx_dsp_rtcd();
    vpx_scale_rtcd();
    vp9_init_intra_predictors();
    initialize_dec_init_done = 1;
  }
}

    private static void vp9_dec_setup_mi(VP9_COMMON* cm)
    {
  cm->mi = cm->mip + cm->mi_stride + 1;
  cm->mi_grid_visible = cm->mi_grid_base + cm->mi_stride + 1;
  memset(cm->mi_grid_base, 0,
         cm->mi_stride * (cm->mi_rows + 1) * sizeof(MODE_INFO*));
}

    internal static void vp9_dec_alloc_row_mt_mem(RowMTWorkerData* row_mt_worker_data, VP9_COMMON* cm, int num_sbs, int max_threads, int num_jobs)
    {
  int plane;
  size_t dqcoeff_size = (nuint)((num_sbs << DQCOEFFS_PER_SB_LOG2) *
                              sizeof(tran_low_t));
  row_mt_worker_data->num_jobs = num_jobs;
  row_mt_worker_data->num_sbs = num_sbs;
  for (plane = 0; plane < 3; ++plane) {
    { Debug.Assert((&cm->error)->setjmp != 0); row_mt_worker_data->dqcoeff[plane] = (short*)(vpx_memalign(32, dqcoeff_size)); if (row_mt_worker_data->dqcoeff[plane] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate row_mt_worker_data->dqcoeff[plane]"); }
    memset(row_mt_worker_data->dqcoeff[plane], 0, dqcoeff_size);
    { Debug.Assert((&cm->error)->setjmp != 0); row_mt_worker_data->eob[plane] = (int*)(vpx_calloc(num_sbs << EOBS_PER_SB_LOG2, sizeof(int))); if (row_mt_worker_data->eob[plane] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate row_mt_worker_data->eob[plane]"); }
  }
  { Debug.Assert((&cm->error)->setjmp != 0); row_mt_worker_data->partition = (int*)(vpx_calloc(num_sbs * PARTITIONS_PER_SB, sizeof(PARTITION_TYPE))); if (row_mt_worker_data->partition == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate row_mt_worker_data->partition"); }
  { Debug.Assert((&cm->error)->setjmp != 0); row_mt_worker_data->recon_map = (sbyte*)(vpx_calloc(num_sbs, sizeof(int8_t))); if (row_mt_worker_data->recon_map == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate row_mt_worker_data->recon_map"); }

  // allocate memory for thread_data
  if (row_mt_worker_data->thread_data == null) {
    size_t thread_size = (nuint)(max_threads * sizeof(DecThreadData));
    { Debug.Assert((&cm->error)->setjmp != 0); row_mt_worker_data->thread_data = (DecThreadData*)(vpx_memalign(32, thread_size)); if (row_mt_worker_data->thread_data == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate row_mt_worker_data->thread_data"); }
  }
}

    internal static void vp9_dec_free_row_mt_mem(RowMTWorkerData* row_mt_worker_data)
    {
  if (row_mt_worker_data != null) {
    int plane;
    for (plane = 0; plane < 3; ++plane) {
      vpx_free(row_mt_worker_data->eob[plane]);
      row_mt_worker_data->eob[plane] = null;
      vpx_free(row_mt_worker_data->dqcoeff[plane]);
      row_mt_worker_data->dqcoeff[plane] = null;
    }
    vpx_free(row_mt_worker_data->partition);
    row_mt_worker_data->partition = null;
    vpx_free(row_mt_worker_data->recon_map);
    row_mt_worker_data->recon_map = null;
    vpx_free(row_mt_worker_data->thread_data);
    row_mt_worker_data->thread_data = null;
  }
}

    private static int vp9_dec_alloc_mi(VP9_COMMON* cm, int mi_size)
    {
  cm->mip = (MODE_INFO*)(vpx_calloc(mi_size, sizeof(MODE_INFO)));
  if ((cm->mip) == null) return 1;
  cm->mi_alloc_size = mi_size;
  cm->mi_grid_base = (MODE_INFO **)vpx_calloc(mi_size, sizeof(MODE_INFO*));
  if ((cm->mi_grid_base) == null) return 1;
  return 0;
}

    private static void vp9_dec_free_mi(VP9_COMMON* cm)
    {
  vpx_free(cm->mip);
  cm->mip = null;
  vpx_free(cm->mi_grid_base);
  cm->mi_grid_base = null;
  cm->mi_alloc_size = 0;
}

    internal static VP9Decoder* vp9_decoder_create(BufferPool* pool)
    {
  VP9Decoder* pbi = (VP9Decoder*)(vpx_memalign(32, sizeof(VP9Decoder)));
  VP9_COMMON* cm = (pbi != null) ? &pbi->common : null;

  if (cm == null) return null;

  vp9_zero(ref *pbi);

  try
  {

  cm->error.setjmp = 1;

  { Debug.Assert((&cm->error)->setjmp != 0); cm->fc = (FRAME_CONTEXT *)vpx_calloc(1, sizeof(FRAME_CONTEXT)); if (cm->fc == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cm->fc"); }
  { Debug.Assert((&cm->error)->setjmp != 0); cm->frame_contexts = (FRAME_CONTEXT *)vpx_calloc(FRAME_CONTEXTS, sizeof(FRAME_CONTEXT)); if (cm->frame_contexts == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate cm->frame_contexts"); }

  pbi->need_resync = 1;
  once(&initialize_dec);

  // Initialize the references to not point to any frame buffers.
  memset(cm->ref_frame_map, -1, (8 * sizeof(int)));
  memset(cm->next_ref_frame_map, -1, (8 * sizeof(int)));

  init_frame_indexes(cm);
  pbi->ready_for_new_data = 1;
  pbi->common.buffer_pool = pool;

  cm->bit_depth = VPX_BITS_8;
  cm->dequant_bit_depth = VPX_BITS_8;

  cm->alloc_mi = &vp9_dec_alloc_mi;
  cm->free_mi = &vp9_dec_free_mi;
  cm->setup_mi = &vp9_dec_setup_mi;

  vp9_loop_filter_init(cm);

  cm->error.setjmp = 0;

  vpx_get_worker_interface()->init(&pbi->lf_worker);
  pbi->lf_worker.thread_name = cstr("vpx lf worker");

  return pbi;
  }
  catch (VpxInternalError e) when (e.Info == &cm->error)
  {
    cm->error.setjmp = 0;
    vp9_decoder_remove(pbi);
    return null;
  }
}

    internal static void vp9_decoder_remove(VP9Decoder* pbi)
    {
  int i;

  if (pbi == null) return;

  vpx_get_worker_interface()->end(&pbi->lf_worker);
  vpx_free(pbi->lf_worker.data1);

  for (i = 0; i < pbi->num_tile_workers; ++i) {
    VPxWorker* worker = &pbi->tile_workers[i];
    vpx_get_worker_interface()->end(worker);
  }

  vpx_free(pbi->tile_worker_data);
  vpx_free(pbi->tile_workers);

  if (pbi->num_tile_workers > 0) {
    vp9_loop_filter_dealloc(&pbi->lf_row_sync);
  }

  if (pbi->row_mt == 1) {
    vp9_dec_free_row_mt_mem(pbi->row_mt_worker_data);
    if (pbi->row_mt_worker_data != null) {
      vp9_jobq_deinit(&pbi->row_mt_worker_data->jobq);
      vpx_free(pbi->row_mt_worker_data->jobq_buf);
    }
    vpx_free(pbi->row_mt_worker_data);
  }

  vp9_remove_common(&pbi->common);
  vpx_free(pbi);
}

    private static int equal_dimensions(YV12_BUFFER_CONFIG* a, YV12_BUFFER_CONFIG* b)
    {
  return ((a->y_height == b->y_height && a->y_width == b->y_width &&
         a->uv_height == b->uv_height && a->uv_width == b->uv_width) ? 1 : 0);
}

    internal static vpx_codec_err_t vp9_copy_reference_dec(VP9Decoder* pbi, VP9_REFFRAME ref_frame_flag, YV12_BUFFER_CONFIG* sd)
    {
  VP9_COMMON* cm = &pbi->common;

  /* TODO(jkoleszar): The decoder doesn't have any real knowledge of what the
   * encoder is using the frame buffers for. This is just a stub to keep the
   * vpxenc --test-decode functionality working, and will be replaced in a
   * later commit that adds VP9-specific controls for this functionality.
   */
  if (ref_frame_flag == VP9_LAST_FLAG) {
    YV12_BUFFER_CONFIG* cfg = get_ref_frame(cm, 0);
    if (cfg == null) {
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "No 'last' reference frame");
      return VPX_CODEC_ERROR;
    }
    if ((equal_dimensions(cfg, sd)) == 0)
      vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                         "Incorrect buffer dimensions");
    else
      vpx_yv12_copy_frame_c(cfg, sd);
  } else {
    vpx_internal_error(&cm->error, VPX_CODEC_ERROR, "Invalid reference frame");
  }

  return cm->error.error_code;
}

    internal static vpx_codec_err_t vp9_set_reference_dec(VP9_COMMON* cm, VP9_REFFRAME ref_frame_flag, YV12_BUFFER_CONFIG* sd)
    {
  int idx;
  YV12_BUFFER_CONFIG* ref_buf = null;

  // TODO(jkoleszar): The decoder doesn't have any real knowledge of what the
  // encoder is using the frame buffers for. This is just a stub to keep the
  // vpxenc --test-decode functionality working, and will be replaced in a
  // later commit that adds VP9-specific controls for this functionality.
  // (Yunqing) The set_reference control depends on the following setting in
  // encoder.
  // cpi->lst_fb_idx = 0;
  // cpi->gld_fb_idx = 1;
  // cpi->alt_fb_idx = 2;
  if (ref_frame_flag == VP9_LAST_FLAG) {
    idx = cm->ref_frame_map[0];
  } else if (ref_frame_flag == VP9_GOLD_FLAG) {
    idx = cm->ref_frame_map[1];
  } else if (ref_frame_flag == VP9_ALT_FLAG) {
    idx = cm->ref_frame_map[2];
  } else {
    vpx_internal_error(&cm->error, VPX_CODEC_ERROR, "Invalid reference frame");
    return cm->error.error_code;
  }

  if (idx < 0 || idx >= FRAME_BUFFERS) {
    vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                       "Invalid reference frame map");
    return cm->error.error_code;
  }

  // Get the destination reference buffer.
  ref_buf = addr(ref cm->buffer_pool->frame_bufs[idx].buf);

  if ((equal_dimensions(ref_buf, sd)) == 0) {
    vpx_internal_error(&cm->error, VPX_CODEC_ERROR,
                       "Incorrect buffer dimensions");
  } else {
    // Overwrite the reference frame buffer.
    vpx_yv12_copy_frame_c(sd, ref_buf);
  }

  return cm->error.error_code;
}

    /* If any buffer updating is signaled it should be done here. */
    private static void swap_frame_buffers(VP9Decoder* pbi)
    {
  int ref_index = 0; int mask;
  VP9_COMMON* cm = &pbi->common;
  BufferPool* pool = cm->buffer_pool;
  RefCntBuffer* frame_bufs = (RefCntBuffer*)&(cm->buffer_pool->frame_bufs);

  for (mask = pbi->refresh_frame_flags; (mask != 0); mask >>= 1) {
    int old_idx = cm->ref_frame_map[ref_index];
    // Current thread releases the holding of reference frame.
    decrease_ref_count(old_idx, frame_bufs, pool);

    // Release the reference frame in reference map.
    if ((mask & 1) != 0) {
      decrease_ref_count(old_idx, frame_bufs, pool);
    }
    cm->ref_frame_map[ref_index] = cm->next_ref_frame_map[ref_index];
    ++ref_index;
  }

  // Current thread releases the holding of reference frame.
  for (; ref_index < REF_FRAMES && ((cm->show_existing_frame) == 0); ++ref_index) {
    int old_idx = cm->ref_frame_map[ref_index];
    decrease_ref_count(old_idx, frame_bufs, pool);
    cm->ref_frame_map[ref_index] = cm->next_ref_frame_map[ref_index];
  }
  pbi->hold_ref_buf = 0;
  cm->frame_to_show = get_frame_new_buffer(cm);

  --frame_bufs[cm->new_fb_idx].ref_count;

  // Invalidate these references until the next frame starts.
  for (ref_index = 0; ref_index < 3; ref_index++)
    cm->frame_refs[ref_index].idx = -1;
}

    private static void release_fb_on_decoder_exit(VP9Decoder* pbi)
    {
  VPxWorkerInterface* winterface = vpx_get_worker_interface();
  VP9_COMMON* cm = &pbi->common;
  BufferPool* pool = cm->buffer_pool;
  RefCntBuffer* frame_bufs = (RefCntBuffer*)&(cm->buffer_pool->frame_bufs);
  int i;

  // Synchronize all threads immediately as a subsequent decode call may
  // cause a resize invalidating some allocations.
  winterface->sync(&pbi->lf_worker);
  for (i = 0; i < pbi->num_tile_workers; ++i) {
    winterface->sync(&pbi->tile_workers[i]);
  }

  // Release all the reference buffers if worker thread is holding them.
  if (pbi->hold_ref_buf == 1) {
    int ref_index = 0; int mask;
    for (mask = pbi->refresh_frame_flags; (mask != 0); mask >>= 1) {
      int old_idx = cm->ref_frame_map[ref_index];
      // Current thread releases the holding of reference frame.
      decrease_ref_count(old_idx, frame_bufs, pool);

      // Release the reference frame in reference map.
      if ((mask & 1) != 0) {
        decrease_ref_count(old_idx, frame_bufs, pool);
      }
      ++ref_index;
    }

    // Current thread releases the holding of reference frame.
    for (; ref_index < REF_FRAMES && ((cm->show_existing_frame) == 0); ++ref_index) {
      int old_idx = cm->ref_frame_map[ref_index];
      decrease_ref_count(old_idx, frame_bufs, pool);
    }
    pbi->hold_ref_buf = 0;
  }
}

    internal static int vp9_receive_compressed_data(VP9Decoder* pbi, size_t size, uint8_t** psource)
    {
  VP9_COMMON* cm = &pbi->common;
  BufferPool* pool = cm->buffer_pool;
  RefCntBuffer* frame_bufs = (RefCntBuffer*)&(cm->buffer_pool->frame_bufs);
  uint8_t* source = *psource;
  int retcode = 0;
  cm->error.error_code = VPX_CODEC_OK;

  if (size == 0) {
    // This is used to signal that we are missing frames.
    // We do not know if the missing frame(s) was supposed to update
    // any of the reference buffers, but we act conservative and
    // mark only the last buffer as corrupted.
    //
    // TODO(jkoleszar): Error concealment is undefined and non-normative
    // at this point, but if it becomes so, [0] may not always be the correct
    // thing to do here.
    if (cm->frame_refs[0].idx > 0) {
      Debug.Assert(cm->frame_refs[0].buf != null);
      cm->frame_refs[0].buf->corrupted = 1;
    }
  }

  pbi->ready_for_new_data = 0;

  // Check if the previous frame was a frame without any references to it.
  if (cm->new_fb_idx >= 0 && frame_bufs[cm->new_fb_idx].ref_count == 0 &&
      ((frame_bufs[cm->new_fb_idx].released) == 0)) {
    pool->release_fb_cb(pool->cb_priv,
                        &frame_bufs[cm->new_fb_idx].raw_frame_buffer);
    frame_bufs[cm->new_fb_idx].released = 1;
  }

  // Find a free frame buffer. Return error if can not find any.
  cm->new_fb_idx = get_free_fb(cm);
  if (cm->new_fb_idx == INVALID_IDX) {
    pbi->ready_for_new_data = 1;
    release_fb_on_decoder_exit(pbi);
    ;
    vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                       "Unable to find free frame buffer");
    return cm->error.error_code;
  }

  // Assign a MV array to the frame buffer.
  cm->cur_frame = addr(ref pool->frame_bufs[cm->new_fb_idx]);

  pbi->hold_ref_buf = 0;
  pbi->cur_buf = &frame_bufs[cm->new_fb_idx];

  try
  {

  cm->error.setjmp = 1;
  vp9_decode_frame(pbi, source, source + size, psource);

  swap_frame_buffers(pbi);

  ;

  if ((cm->show_existing_frame) == 0) {
    cm->last_show_frame = cm->show_frame;
    cm->prev_frame = cm->cur_frame;
    if ((cm->seg.enabled) != 0) vp9_swap_current_and_last_seg_map(cm);
  }

  if ((cm->show_frame) != 0) cm->cur_show_frame_fb_idx = cm->new_fb_idx;

  // Update progress in frame parallel decode.
  cm->last_width = cm->width;
  cm->last_height = cm->height;
  if ((cm->show_frame) != 0) {
    cm->current_video_frame++;
  }

  cm->error.setjmp = 0;
  return retcode;
  }
  catch (VpxInternalError e) when (e.Info == &cm->error)
  {
    cm->error.setjmp = 0;
    pbi->ready_for_new_data = 1;
    release_fb_on_decoder_exit(pbi);
    // Release current frame.
    decrease_ref_count(cm->new_fb_idx, frame_bufs, pool);
    ;
    return -1;
  }
}

    internal static int vp9_get_raw_frame(VP9Decoder* pbi, YV12_BUFFER_CONFIG* sd, vp9_ppflags_t* flags)
    {
  VP9_COMMON* cm = &pbi->common;
  int ret = -1;

  if (pbi->ready_for_new_data == 1) return ret;

  pbi->ready_for_new_data = 1;

  /* no raw frame to show!!! */
  if ((cm->show_frame) == 0) return ret;

  pbi->ready_for_new_data = 1;

  *sd = *cm->frame_to_show;
  ret = 0;
  ;
  return ret;
}

    internal static vpx_codec_err_t vp9_parse_superframe_index(uint8_t* data, size_t data_sz, uint32_t* sizes, int* count, vpx_decrypt_cb decrypt_cb, void* decrypt_state)
    {
  // A chunk ending with a byte matching 0xc0 is an invalid chunk unless
  // it is a super frame index. If the last byte of real video compression
  // data is 0xc0 the encoder must add a 0 byte. If we have the marker but
  // not the associated matching marker byte at the front of the index we have
  // an invalid bitstream and need to return an error.

  uint8_t marker;

  Debug.Assert(data_sz != 0);
  marker = read_marker(decrypt_cb, decrypt_state, data + data_sz - 1);
  *count = 0;

  if ((marker & 0xe0) == 0xc0) {
    uint32_t frames = (uint)((marker & 0x7) + 1);
    uint32_t mag = (uint)(((marker >> 3) & 0x3) + 1);
    size_t index_sz = 2 + mag * frames;

    // This chunk is marked as having a superframe index but doesn't have
    // enough data for it, thus it's an invalid superframe index.
    if (data_sz < index_sz) return VPX_CODEC_CORRUPT_FRAME;

    {
      uint8_t marker2 = read_marker(decrypt_cb, decrypt_state, data + data_sz - index_sz);

      // This chunk is marked as having a superframe index but doesn't have
      // the matching marker byte at the front of the index therefore it's an
      // invalid chunk.
      if (marker != marker2) return VPX_CODEC_CORRUPT_FRAME;
    }

    {
      // Found a valid superframe index.
      uint32_t i; uint32_t j;
      uint8_t* x = &data[data_sz - index_sz + 1];

      // Frames has a maximum of 8 and mag has a maximum of 4.
      uint8_t* clear_buffer = stackalloc uint8_t[32];
      Debug.Assert((32 * sizeof(uint8_t)) >= frames * mag);
      if (decrypt_cb != null) {
        decrypt_cb(decrypt_state, x, clear_buffer, (int)(frames * mag));
        x = clear_buffer;
      }

      for (i = 0; i < frames; ++i) {
        uint32_t this_sz = 0;

        for (j = 0; j < mag; ++j) this_sz |= ((uint32_t)(*x++)) << (int)(j * 8);
        sizes[i] = this_sz;
      }
      *count = (int)frames;
    }
  }
  return VPX_CODEC_OK;
}
}

// C: ThreadData (renamed: the encoder has its own ThreadData).
internal unsafe struct DecThreadData
{
    public VP9Decoder* pbi;
    public LFWorkerData* lf_data;
    public VP9LfSync* lf_sync;
}

internal unsafe struct TileBuffer
{
    public uint8_t* data;
    public size_t size;
    public int col;
}

internal unsafe struct TileWorkerData
{
    public uint8_t* data_end;
    public int buf_start;
    public int buf_end;
    public vpx_reader bit_reader;
    public FRAME_COUNTS counts;
    public LFWorkerData* lf_data;
    public VP9LfSync* lf_sync;
    public MACROBLOCKD xd;
    public fixed tran_low_t dqcoeff[32 * 32];
    public fixed uint16_t extend_and_predict_buf[80 * 2 * 80 * 2];
    public vpx_internal_error_info error_info;
}

internal unsafe struct RowMTWorkerData
{
    public int num_sbs;
    public P3<int> eob;
    public PARTITION_TYPE* partition;
    public P3<tran_low_t> dqcoeff;
    public int8_t* recon_map;
    public uint8_t* data_end;
    public uint8_t* jobq_buf;
    public JobQueueRowMt jobq;
    public size_t jobq_size;
    public int num_tiles_done;
    public int num_jobs;
    public DecThreadData* thread_data;
}

internal unsafe struct Job
{
    public int row_num;
    public int tile_col;
    public JobType job_type;
}

internal unsafe struct VP9Decoder
{
    public MACROBLOCKD mb;
    public VP9_COMMON common;
    public int ready_for_new_data;
    public int refresh_frame_flags;
    public RefCntBuffer* cur_buf;
    public VPxWorker lf_worker;
    public VPxWorker* tile_workers;
    public TileWorkerData* tile_worker_data;
    public A64<TileBuffer> tile_buffers;
    public int num_tile_workers;
    public int total_tiles;
    public VP9LfSync lf_row_sync;
    public vpx_decrypt_cb decrypt_cb;
    public void* decrypt_state;
    public int max_threads;
    public int inv_tile_order;
    public int need_resync;
    public int hold_ref_buf;
    public int row_mt;
    public int lpf_mt_opt;
    public RowMTWorkerData* row_mt_worker_data;
}
