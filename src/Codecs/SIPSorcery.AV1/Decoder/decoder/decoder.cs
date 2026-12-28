//-----------------------------------------------------------------------------
// Filename: decoder.cs
//
// Description: Port of:
//  - av1/decoder/decoder.h
//  - av1/decoder/decoder.c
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

internal static unsafe partial class decoder
{
    // ---- decoder.h ----

    /*!
     * \brief Contains coding block data required by the decoder.
     *
     * This includes:
     * - Coding block info that is common between encoder and decoder.
     * - Other coding block info only needed by the decoder.
     * Contrast this with a similar struct MACROBLOCK on encoder side.
     * This data is also common between ThreadData and AV1Decoder structs.
     */

    /*!\cond */












    // Returns 0 on success. Sets pbi->common.error.error_code to a nonzero error
    // code and returns a nonzero value on failure.

    // Get the frame at a particular index in the output queue

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void decrease_ref_count(RefCntBuffer* buf, BufferPool* pool)
    {
  if (buf != null) {
    --buf->ref_count;
    // Reference counts should never become negative. If this assertion fails,
    // there is a bug in our reference count management.
    Debug.Assert(buf->ref_count >= 0);
    // A worker may only get a free framebuffer index when calling get_free_fb.
    // But the raw frame buffer is not set up until we finish decoding header.
    // So if any error happens during decoding header, frame_bufs[idx] will not
    // have a valid raw frame buffer.
    if (buf->ref_count == 0 && ((buf->raw_frame_buffer.data) != null)) {
      pool->release_fb_cb(pool->cb_priv, &buf->raw_frame_buffer);
      buf->raw_frame_buffer.data = null;
      buf->raw_frame_buffer.size = 0;
      buf->raw_frame_buffer.priv = null;
    }
  }
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int av1_read_uniform(aom_reader* r, int n)
    {
  int l = get_unsigned_bits((uint)n);
  int m = (1 << l) - n;
  int v = aom_read_literal_(r,  l - 1 );
  Debug.Assert(l != 0);
  if (v < m)
    return v;
  else
    return (v << 1) - m + aom_read_literal_(r,  1 );
}

    /*!\endcond */

    // ---- decoder.c ----

    private static void initialize_dec()
    {
  av1_rtcd();
  aom_dsp_rtcd();
  aom_scale_rtcd();
  av1_init_intra_predictors();
  av1_init_wedge_masks();
}

    private static void dec_set_mb_mi(CommonModeInfoParams* mi_params, int width, int height, BLOCK_SIZE min_partition_size)
    {
  _ = min_partition_size;
  // Ensure that the decoded width and height are both multiples of
  // 8 luma pixels (note: this may only be a multiple of 4 chroma pixels if
  // subsampling is used).
  // This simplifies the implementation of various experiments,
  // eg. cdef, which operates on units of 8x8 luma pixels.
  int aligned_width = ALIGN_POWER_OF_TWO(width, 3);
  int aligned_height = ALIGN_POWER_OF_TWO(height, 3);

  mi_params->mi_cols = aligned_width >> MI_SIZE_LOG2;
  mi_params->mi_rows = aligned_height >> MI_SIZE_LOG2;
  mi_params->mi_stride = calc_mi_size(mi_params->mi_cols);

  mi_params->mb_cols = ROUND_POWER_OF_TWO(mi_params->mi_cols, 2);
  mi_params->mb_rows = ROUND_POWER_OF_TWO(mi_params->mi_rows, 2);
  mi_params->MBs = mi_params->mb_rows * mi_params->mb_cols;

  mi_params->mi_alloc_bsize = BLOCK_4X4;
  mi_params->mi_alloc_stride = mi_params->mi_stride;

  Debug.Assert(mi_size_wide[mi_params->mi_alloc_bsize] ==
         mi_size_high[mi_params->mi_alloc_bsize]);
}

    private static void dec_setup_mi(CommonModeInfoParams* mi_params)
    {
  int mi_grid_size = mi_params->mi_stride * calc_mi_size(mi_params->mi_rows);
  memset(mi_params->mi_grid_base, 0,
         mi_grid_size * sizeof(MB_MODE_INFO*));
}

    private static void dec_free_mi(CommonModeInfoParams* mi_params)
    {
  aom_free(mi_params->mi_alloc);
  mi_params->mi_alloc = null;
  mi_params->mi_alloc_size = 0;
  aom_free(mi_params->mi_grid_base);
  mi_params->mi_grid_base = null;
  mi_params->mi_grid_size = 0;
  aom_free(mi_params->tx_type_map);
  mi_params->tx_type_map = null;
}

    internal static AV1Decoder* av1_decoder_create(BufferPool* pool)
    {
  AV1Decoder* pbi = (AV1Decoder*)(aom_memalign(32, sizeof(AV1Decoder)));
  if (pbi == null) return null;
  memset(&*pbi, 0, sizeof(AV1Decoder));

  AV1_COMMON* cm = &pbi->common;
  cm->seq_params = &pbi->seq_params;
  cm->error = &pbi->error;

  // The jmp_buf is valid only for the duration of the function that calls
  // setjmp(). Therefore, this function must reset the 'setjmp' field to 0
  // before it returns.
  try
  {

  pbi->error.setjmp = 1;

  { Debug.Assert(((cm)->error)->setjmp != 0); cm->fc = (FRAME_CONTEXT *)aom_memalign(32, sizeof(FRAME_CONTEXT)); if (cm->fc == null) aom_internal_error((cm)->error, AOM_CODEC_MEM_ERROR, "Failed to allocate cm->fc"); }
  { Debug.Assert(((
      cm)->error)->setjmp != 0); cm->default_frame_context = (FRAME_CONTEXT *)aom_memalign(32, sizeof(FRAME_CONTEXT)); if (cm->default_frame_context == null) aom_internal_error((
      cm)->error, AOM_CODEC_MEM_ERROR, "Failed to allocate cm->default_frame_context"); }
  memset(cm->fc, 0, sizeof(FRAME_CONTEXT));
  memset(cm->default_frame_context, 0, sizeof(FRAME_CONTEXT));

  pbi->need_resync = 1;
  initialize_dec();

  // Initialize the references to not point to any frame buffers.
  for (int i = 0; i < REF_FRAMES; i++) {
    cm->ref_frame_map[i] = null;
  }

  cm->current_frame.frame_number = 0;
  pbi->decoding_first_frame = 1;
  pbi->common.buffer_pool = pool;

  cm->seq_params->bit_depth = AOM_BITS_8;

  cm->mi_params.free_mi = &dec_free_mi;
  cm->mi_params.setup_mi = &dec_setup_mi;
  cm->mi_params.set_mb_mi = &dec_set_mb_mi;

  av1_loop_filter_init(cm);

  av1_qm_init(&cm->quant_params, av1_num_planes(cm));
  av1_loop_restoration_precal();

  pbi->error.setjmp = 0;

  aom_get_worker_interface()->init(&pbi->lf_worker);
  pbi->lf_worker.thread_name = cstr("aom lf worker");

  return pbi;
  }
  catch (AomInternalError e) when (e.Info == &pbi->error)
  {
    pbi->error.setjmp = 0;
    av1_decoder_remove(pbi);
    return null;
  }
}

    internal static void av1_dealloc_dec_jobs(AV1DecTileMT* tile_mt_info)
    {
  if (tile_mt_info != null) {
    if (tile_mt_info->job_mutex != null) {
      pthread_mutex_destroy(tile_mt_info->job_mutex);
      aom_free(tile_mt_info->job_mutex);
    }
    aom_free(tile_mt_info->job_queue);
    // clear the structure as the source of this call may be a resize in which
    // case this call will be followed by an _alloc() which may fail.
    memset(&*tile_mt_info, 0, sizeof(AV1DecTileMT));
  }
}

    internal static void av1_dec_free_cb_buf(AV1Decoder* pbi)
    {
  aom_free(pbi->cb_buffer_base);
  pbi->cb_buffer_base = null;
  pbi->cb_buffer_alloc_size = 0;
}

    internal static void av1_decoder_remove(AV1Decoder* pbi)
    {
  int i;

  if (pbi == null) return;

  // Free the tile list output buffer.
  aom_free_frame_buffer(&pbi->tile_list_outbuf);

  aom_get_worker_interface()->end(&pbi->lf_worker);
  aom_free(pbi->lf_worker.data1);

  if ((pbi->thread_data) != null) {
    for (int worker_idx = 1; worker_idx < pbi->num_workers; worker_idx++) {
      DecWorkerData* thread_data = pbi->thread_data + worker_idx;
      if (thread_data->td != null) {
        av1_free_mc_tmp_buf(thread_data->td);
        aom_free(thread_data->td);
      }
    }
    aom_free(pbi->thread_data);
  }
  aom_free(pbi->dcb.xd.seg_mask);

  for (i = 0; i < pbi->num_workers; ++i) {
    AVxWorker* worker = &pbi->tile_workers[i];
    aom_get_worker_interface()->end(worker);
  }
  if (pbi->row_mt_mutex_ != null) {
    pthread_mutex_destroy(pbi->row_mt_mutex_);
    aom_free(pbi->row_mt_mutex_);
  }
  if (pbi->row_mt_cond_ != null) {
    pthread_cond_destroy(pbi->row_mt_cond_);
    aom_free(pbi->row_mt_cond_);
  }
  for (i = 0; i < pbi->allocated_tiles; i++) {
    TileDataDec* tile_data = pbi->tile_data + i;
    av1_dec_row_mt_dealloc(&tile_data->dec_row_mt_sync);
  }
  aom_free(pbi->tile_data);
  aom_free(pbi->tile_workers);

  if (pbi->num_workers > 0) {
    av1_loop_filter_dealloc(&pbi->lf_row_sync);
    av1_loop_restoration_dealloc(&pbi->lr_row_sync);
    av1_dealloc_dec_jobs(&pbi->tile_mt_info);
  }

  av1_dec_free_cb_buf(pbi);
  av1_free_mc_tmp_buf(&pbi->td);
  aom_img_metadata_array_free(pbi->metadata);
  av1_remove_common(&pbi->common);
  aom_free(pbi);
}

    internal static void av1_visit_palette(AV1Decoder* pbi, MACROBLOCKD* xd, aom_reader* r, palette_visitor_fn_t visit)
    {
  if ((is_inter_block(xd->mi[0])) == 0) {
    for (int plane = 0; plane < AOMMIN(2, av1_num_planes(&pbi->common));
         ++plane) {
      if (plane == 0 || xd->is_chroma_ref) {
        if ((xd->mi[0]->palette_mode_info.palette_size[plane]) != 0)
          visit(xd, plane, r);
      } else {
        Debug.Assert(xd->mi[0]->palette_mode_info.palette_size[plane] == 0);
      }
    }
  }
}

    private static int equal_dimensions(YV12_BUFFER_CONFIG* a, YV12_BUFFER_CONFIG* b)
    {
  return ((a->y_height == b->y_height && a->y_width == b->y_width &&
         a->uv_height == b->uv_height && a->uv_width == b->uv_width) ? 1 : 0);
}

    internal static aom_codec_err_t av1_copy_reference_dec(AV1Decoder* pbi, int idx, YV12_BUFFER_CONFIG* sd)
    {
  AV1_COMMON* cm = &pbi->common;
  int num_planes = av1_num_planes(cm);

  YV12_BUFFER_CONFIG* cfg = get_ref_frame(cm, idx);
  if (cfg == null) {
    aom_set_error(&pbi->error, AOM_CODEC_ERROR, "No reference frame");
    return pbi->error.error_code;
  }
  if ((equal_dimensions(cfg, sd)) == 0) {
    aom_set_error(&pbi->error, AOM_CODEC_ERROR, "Incorrect buffer dimensions");
    return pbi->error.error_code;
  }

  aom_yv12_copy_frame_c(cfg, sd, num_planes);

  return AOM_CODEC_OK;
}

    private static int equal_dimensions_and_border(YV12_BUFFER_CONFIG* a, YV12_BUFFER_CONFIG* b)
    {
  return ((a->y_height == b->y_height && a->y_width == b->y_width &&
         a->uv_height == b->uv_height && a->uv_width == b->uv_width &&
         a->y_stride == b->y_stride && a->uv_stride == b->uv_stride &&
         a->border == b->border &&
         (a->flags & YV12_FLAG_HIGHBITDEPTH) ==
             (b->flags & YV12_FLAG_HIGHBITDEPTH)) ? 1 : 0);
}

    internal static aom_codec_err_t av1_set_reference_dec(AV1_COMMON* cm, int idx, int use_external_ref, YV12_BUFFER_CONFIG* sd)
    {
  int num_planes = av1_num_planes(cm);
  // Ensure that aom_internal_error() calls longjmp().
  Debug.Assert((cm->error->setjmp) != 0);
  // Get the destination reference buffer.
  YV12_BUFFER_CONFIG* ref_buf = get_ref_frame(cm, idx);

  if (ref_buf == null) {
    aom_internal_error(cm->error, AOM_CODEC_ERROR, "No reference frame");
  }

  if (use_external_ref == 0) {
    if ((equal_dimensions(ref_buf, sd)) == 0) {
      aom_internal_error(cm->error, AOM_CODEC_ERROR,
                         "Incorrect buffer dimensions");
    }
    // Overwrite the reference frame buffer.
    aom_yv12_copy_frame_c(sd, ref_buf, num_planes);
  } else {
    if ((equal_dimensions_and_border(ref_buf, sd)) == 0) {
      aom_internal_error(cm->error, AOM_CODEC_ERROR,
                         "Incorrect buffer dimensions");
    }
    // Overwrite the reference frame buffer pointers.
    // Once we no longer need the external reference buffer, these pointers
    // are restored.
    ref_buf->store_buf_adr[0] = ref_buf->y_buffer;
    ref_buf->store_buf_adr[1] = ref_buf->u_buffer;
    ref_buf->store_buf_adr[2] = ref_buf->v_buffer;
    ref_buf->y_buffer = sd->y_buffer;
    ref_buf->u_buffer = sd->u_buffer;
    ref_buf->v_buffer = sd->v_buffer;
    ref_buf->use_external_reference_buffers = 1;
  }

  return AOM_CODEC_OK;
}

    internal static aom_codec_err_t av1_copy_new_frame_dec(AV1_COMMON* cm, YV12_BUFFER_CONFIG* new_frame, YV12_BUFFER_CONFIG* sd)
    {
  int num_planes = av1_num_planes(cm);

  if ((equal_dimensions_and_border(new_frame, sd)) == 0) {
    aom_set_error(cm->error, AOM_CODEC_ERROR, "Incorrect buffer dimensions");
    return cm->error->error_code;
  }

  aom_yv12_copy_frame_c(new_frame, sd, num_planes);

  return AOM_CODEC_OK;
}

    private static void release_current_frame(AV1Decoder* pbi)
    {
  AV1_COMMON* cm = &pbi->common;
  BufferPool* pool = cm->buffer_pool;

  cm->cur_frame->buf.corrupted = 1;
  lock_buffer_pool(pool);
  decrease_ref_count(cm->cur_frame, pool);
  unlock_buffer_pool(pool);
  cm->cur_frame = null;
}

    // If any buffer updating is signaled it should be done here.
    // Consumes a reference to cm->cur_frame.
    //
    // This functions returns void. It reports failure by setting
    // pbi->error.error_code.
    private static void update_frame_buffers(AV1Decoder* pbi, int frame_decoded)
    {
  int ref_index = 0; int mask;
  AV1_COMMON* cm = &pbi->common;
  BufferPool* pool = cm->buffer_pool;

  if (frame_decoded != 0) {
    lock_buffer_pool(pool);

    // In ext-tile decoding, the camera frame header is only decoded once. So,
    // we don't update the references here.
    if ((pbi->camera_frame_header_ready) == 0) {
      // The following for loop needs to release the reference stored in
      // cm->ref_frame_map[ref_index] before storing a reference to
      // cm->cur_frame in cm->ref_frame_map[ref_index].
      for (mask = cm->current_frame.refresh_frame_flags; (mask != 0); mask >>= 1) {
        if ((mask & 1) != 0) {
          decrease_ref_count(cm->ref_frame_map[ref_index], pool);
          cm->ref_frame_map[ref_index] = cm->cur_frame;
          ++cm->cur_frame->ref_count;
        }
        ++ref_index;
      }
    }

    if (((cm->show_existing_frame) != 0) || ((cm->show_frame) != 0)) {
      if ((pbi->output_all_layers) != 0) {
        // Append this frame to the output queue
        if (pbi->num_output_frames >= MAX_NUM_SPATIAL_LAYERS) {
          // We can't store the new frame anywhere, so drop it and return an
          // error
          cm->cur_frame->buf.corrupted = 1;
          decrease_ref_count(cm->cur_frame, pool);
          pbi->error.error_code = AOM_CODEC_UNSUP_BITSTREAM;
        } else {
          pbi->output_frames[(int)(pbi->num_output_frames)] = cm->cur_frame;
          pbi->num_output_frames++;
        }
      } else {
        // Replace any existing output frame
        Debug.Assert(pbi->num_output_frames == 0 || pbi->num_output_frames == 1);
        if (pbi->num_output_frames > 0) {
          decrease_ref_count(pbi->output_frames[0], pool);
        }
        pbi->output_frames[0] = cm->cur_frame;
        pbi->num_output_frames = 1;
      }
    } else {
      decrease_ref_count(cm->cur_frame, pool);
    }

    unlock_buffer_pool(pool);
  } else {
    // Nothing was decoded, so just drop this frame buffer
    lock_buffer_pool(pool);
    decrease_ref_count(cm->cur_frame, pool);
    unlock_buffer_pool(pool);
  }
  cm->cur_frame = null;

  if ((pbi->camera_frame_header_ready) == 0) {
    // Invalidate these references until the next frame starts.
    for (ref_index = 0; ref_index < INTER_REFS_PER_FRAME; ref_index++) {
      cm->remapped_ref_idx[ref_index] = INVALID_IDX;
    }
  }
}

    internal static int av1_receive_compressed_data(AV1Decoder* pbi, size_t size, uint8_t** psource)
    {
  AV1_COMMON* cm = &pbi->common;
  uint8_t* source = *psource;
  pbi->error.error_code = AOM_CODEC_OK;
  pbi->error.has_detail = 0;

  if (size == 0) {
    // This is used to signal that we are missing frames.
    // We do not know if the missing frame(s) was supposed to update
    // any of the reference buffers, but we act conservative and
    // mark only the last buffer as corrupted.
    //
    // TODO(jkoleszar): Error concealment is undefined and non-normative
    // at this point, but if it becomes so, [0] may not always be the correct
    // thing to do here.
    RefCntBuffer* ref_buf = get_ref_frame_buf(cm, LAST_FRAME);
    if (ref_buf != null) ref_buf->buf.corrupted = 1;
  }

  if (assign_cur_frame_new_fb(cm) == null) {
    pbi->error.error_code = AOM_CODEC_MEM_ERROR;
    return 1;
  }

  // The jmp_buf is valid only for the duration of the function that calls
  // setjmp(). Therefore, this function must reset the 'setjmp' field to 0
  // before it returns.
  try
  {

  pbi->error.setjmp = 1;

  int frame_decoded = aom_decode_frame_from_obus(pbi, source, source + size, psource);

  if (frame_decoded < 0) {
    Debug.Assert(pbi->error.error_code != AOM_CODEC_OK);
    release_current_frame(pbi);
    pbi->error.setjmp = 0;
    return 1;
  }

  // Note: At this point, this function holds a reference to cm->cur_frame
  // in the buffer pool. This reference is consumed by update_frame_buffers().
  update_frame_buffers(pbi, frame_decoded);

  if (frame_decoded != 0) {
    pbi->decoding_first_frame = 0;
  }

  if (pbi->error.error_code != AOM_CODEC_OK) {
    pbi->error.setjmp = 0;
    return 1;
  }

  if ((cm->show_existing_frame) == 0) {
    if ((cm->seg.enabled) != 0) {
      if (((cm->prev_frame) != null) &&
          (cm->mi_params.mi_rows == cm->prev_frame->mi_rows) &&
          (cm->mi_params.mi_cols == cm->prev_frame->mi_cols)) {
        cm->last_frame_seg_map = cm->prev_frame->seg_map;
      } else {
        cm->last_frame_seg_map = null;
      }
    }
  }

  // Update progress in frame parallel decode.
  pbi->error.setjmp = 0;

  return 0;
  }
  catch (AomInternalError e) when (e.Info == &pbi->error)
  {
    AVxWorkerInterface* winterface = aom_get_worker_interface();
    int i;

    pbi->error.setjmp = 0;

    // Synchronize all threads immediately as a subsequent decode call may
    // cause a resize invalidating some allocations.
    winterface->sync(&pbi->lf_worker);
    for (i = 0; i < pbi->num_workers; ++i) {
      winterface->sync(&pbi->tile_workers[i]);
    }

    release_current_frame(pbi);
    return -1;
  }
}

    // Get the frame at a particular index in the output queue
    internal static int av1_get_raw_frame(AV1Decoder* pbi, size_t index, YV12_BUFFER_CONFIG** sd, aom_film_grain_t** grain_params)
    {
  if (index >= pbi->num_output_frames) return -1;
  *sd = &pbi->output_frames[(int)index]->buf;
  *grain_params = &pbi->output_frames[(int)index]->film_grain_params;
  return 0;
}

    // Get the highest-spatial-layer output
    // TODO(rachelbarker): What should this do?
    internal static int av1_get_frame_to_show(AV1Decoder* pbi, YV12_BUFFER_CONFIG* frame)
    {
  if (pbi->num_output_frames == 0) return -1;

  *frame = pbi->output_frames[(int)(pbi->num_output_frames - 1)]->buf;
  return 0;
}
}

internal unsafe struct DecoderCodingBlock
{
    public MACROBLOCKD xd;
    public int corrupted;
    public P2<uint8_t> mc_buf;
    public P3<tran_low_t> dqcoeff_block;
    public fixed uint16_t cb_offset[MAX_MB_PLANE];
    public P3<eob_info> eob_data;
    public fixed uint16_t txb_offset[MAX_MB_PLANE];
    public fixed uint8_t ref_mv_count[MODE_CTX_REF_FRAMES];
}

internal unsafe struct ThreadData
{
    public DecoderCodingBlock dcb;
    public CB_BUFFER cb_buffer_base;
    public aom_reader* bit_reader;
    public P2<uint8_t> mc_buf;
    public uint8_t* seg_mask;
    public int32_t mc_buf_size;
    public int mc_buf_use_highbd;
    public CONV_BUF_TYPE* tmp_conv_dst;
    public P2<uint8_t> tmp_obmc_bufs;
    public decode_block_visitor_fn_t read_coeffs_tx_intra_block_visit;
    public decode_block_visitor_fn_t predict_and_recon_intra_block_visit;
    public decode_block_visitor_fn_t read_coeffs_tx_inter_block_visit;
    public decode_block_visitor_fn_t inverse_tx_inter_block_visit;
    public predict_inter_block_visitor_fn_t predict_inter_block_visit;
    public cfl_store_inter_block_visitor_fn_t cfl_store_inter_block_visit;
}

internal unsafe struct AV1DecRowMTJobInfo
{
    public int tile_row;
    public int tile_col;
    public int mi_row;
}

internal unsafe struct AV1DecRowMTSync
{
    public pthread_mutex_t* mutex_;
    public pthread_cond_t* cond_;
    public int allocated_sb_rows;
    public int* cur_sb_col;
    public int sync_range;
    public int intrabc_extra_top_right_sb_delay;
    public int mi_rows;
    public int mi_cols;
    public int mi_rows_parse_done;
    public int mi_rows_decode_started;
    public int num_threads_working;
}

internal unsafe struct AV1DecRowMTInfo
{
    public int tile_rows_start;
    public int tile_rows_end;
    public int tile_cols_start;
    public int tile_cols_end;
    public int start_tile;
    public int end_tile;
    public int mi_rows_to_decode;
    public int mi_rows_parse_done;
    public int mi_rows_decode_started;
    public int row_mt_exit;
}

internal unsafe struct TileDataDec
{
    public TileInfo tile_info;
    public aom_reader bit_reader;
    public FRAME_CONTEXT tctx;
    public AV1DecRowMTSync dec_row_mt_sync;
}

internal unsafe struct TileBufferDec
{
    public uint8_t* data;
    public size_t size;
}

internal unsafe struct DataBuffer
{
    public uint8_t* data;
    public size_t size;
}

internal unsafe struct EXTERNAL_REFERENCES
{
    public A128<YV12_BUFFER_CONFIG> refs;
    public int num;
}

internal unsafe struct TileJobsDec
{
    public TileBufferDec* tile_buffer;
    public TileDataDec* tile_data;
}

internal unsafe struct AV1DecTileMT
{
    public pthread_mutex_t* job_mutex;
    public TileJobsDec* job_queue;
    public int jobs_enqueued;
    public int jobs_dequeued;
    public int alloc_tile_rows;
    public int alloc_tile_cols;
}

internal unsafe struct AV1Decoder
{
    public DecoderCodingBlock dcb;
    public AV1_COMMON common;
    public AVxWorker lf_worker;
    public AV1LfSync lf_row_sync;
    public AV1LrSync lr_row_sync;
    public AV1LrStruct lr_ctxt;
    public AV1CdefSync cdef_sync;
    public AV1CdefWorkerData* cdef_worker;
    public AVxWorker* tile_workers;
    public int num_workers;
    public DecWorkerData* thread_data;
    public ThreadData td;
    public TileDataDec* tile_data;
    public int allocated_tiles;
    public A64<A64<TileBufferDec>> tile_buffers;
    public AV1DecTileMT tile_mt_info;
    public int output_all_layers;
    public P4<RefCntBuffer> output_frames;
    public size_t num_output_frames;
    public int decoding_first_frame;
    public int allow_lowbitdepth;
    public int max_threads;
    public int inv_tile_order;
    public int need_resync;
    public int reset_decoder_state;
    public int tile_size_bytes;
    public int tile_col_size_bytes;
    public int dec_tile_row;
    public int dec_tile_col;
    public int sequence_header_ready;
    public int sequence_header_changed;
    public int operating_point;
    public int current_operating_point;
    public uint frame_size_limit;
    public int seen_frame_header;
    public int next_start_tile;
    public int camera_frame_header_ready;
    public size_t frame_header_size;
    public DataBuffer obu_size_hdr;
    public int output_frame_width_in_tiles_minus_1;
    public int output_frame_height_in_tiles_minus_1;
    public int tile_count_minus_1;
    public uint32_t coded_tile_data_size;
    public uint ext_tile_debug;
    public uint row_mt;
    public EXTERNAL_REFERENCES ext_refs;
    public YV12_BUFFER_CONFIG tile_list_outbuf;
    public CB_BUFFER* cb_buffer_base;
    public int cb_buffer_alloc_size;
    public int allocated_row_mt_sync_rows;
    public pthread_mutex_t* row_mt_mutex_;
    public pthread_cond_t* row_mt_cond_;
    public AV1DecRowMTInfo frame_row_mt_info;
    public aom_metadata_array_t* metadata;
    public int context_update_tile_id;
    public int skip_loop_filter;
    public int skip_film_grain;
    public int is_annexb;
    public fixed int valid_for_referencing[REF_FRAMES];
    public int is_fwd_kf_present;
    public int is_arf_frame_present;
    public int num_tile_groups;
    public aom_s_frame_info sframe_info;
    public SequenceHeader seq_params;
    public bool buffer_removal_time_present;
    public aom_internal_error_info error;
    public uint number_temporal_layers;
    public uint number_spatial_layers;
}
