//-----------------------------------------------------------------------------
// Filename: av1_dx_iface.cs
//
// Description: Port of:
//  - av1/av1_iface_common.h
//  - av1/av1_dx_iface.c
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

internal static unsafe partial class av1_dx_iface
{
    // ---- av1_iface_common.h ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void yuvconfig2image(aom_image_t* img, YV12_BUFFER_CONFIG* yv12, void* user_priv)
    {
  /* aom_img_wrap() doesn't allow specifying independent strides for
   * the Y, U, and V planes, nor other alignment adjustments that
   * might be representable by a YV12_BUFFER_CONFIG, so we just
   * initialize all the fields.
   */
  int bps;
  if ((yv12->subsampling_y) == 0) {
    if ((yv12->subsampling_x) == 0) {
      img->fmt = AOM_IMG_FMT_I444;
      bps = 24;
    } else {
      img->fmt = AOM_IMG_FMT_I422;
      bps = 16;
    }
  } else {
    img->fmt = AOM_IMG_FMT_I420;
    bps = 12;
  }
  img->cp = yv12->color_primaries;
  img->tc = yv12->transfer_characteristics;
  img->mc = yv12->matrix_coefficients;
  img->monochrome = yv12->monochrome;
  img->csp = yv12->chroma_sample_position;
  img->range = yv12->color_range;
  img->bit_depth = 8;
  img->w = (uint)(yv12->y_width);
  img->h = (uint)(yv12->y_height);
  img->d_w = (uint)(yv12->y_crop_width);
  img->d_h = (uint)(yv12->y_crop_height);
  img->r_w = (uint)(yv12->render_width);
  img->r_h = (uint)(yv12->render_height);
  img->x_chroma_shift = (uint)(yv12->subsampling_x);
  img->y_chroma_shift = (uint)(yv12->subsampling_y);
  img->planes[AOM_PLANE_Y] = yv12->y_buffer;
  img->planes[AOM_PLANE_U] = yv12->u_buffer;
  img->planes[AOM_PLANE_V] = yv12->v_buffer;
  img->stride[AOM_PLANE_Y] = yv12->y_stride;
  img->stride[AOM_PLANE_U] = yv12->uv_stride;
  img->stride[AOM_PLANE_V] = yv12->uv_stride;
  if ((yv12->flags & YV12_FLAG_HIGHBITDEPTH) != 0) {
    bps *= 2;
    // aom_image_t uses byte strides and a pointer to the first byte
    // of the image.
    img->fmt = (aom_img_fmt_t)(img->fmt | AOM_IMG_FMT_HIGHBITDEPTH);
    img->bit_depth = yv12->bit_depth;
    img->planes[AOM_PLANE_Y] = (uint8_t *)CONVERT_TO_SHORTPTR(yv12->y_buffer);
    img->planes[AOM_PLANE_U] = (uint8_t *)CONVERT_TO_SHORTPTR(yv12->u_buffer);
    img->planes[AOM_PLANE_V] = (uint8_t *)CONVERT_TO_SHORTPTR(yv12->v_buffer);
    img->stride[AOM_PLANE_Y] = 2 * yv12->y_stride;
    img->stride[AOM_PLANE_U] = 2 * yv12->uv_stride;
    img->stride[AOM_PLANE_V] = 2 * yv12->uv_stride;
  }
  img->bps = bps;
  img->user_priv = user_priv;
  img->img_data = yv12->buffer_alloc;
  img->img_data_owner = 0;
  img->self_allocd = 0;
  img->sz = yv12->frame_size;
  Debug.Assert((yv12->metadata) == null);
  img->metadata = null;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static aom_codec_err_t image2yuvconfig(aom_image_t* img, YV12_BUFFER_CONFIG* yv12)
    {
  yv12->y_buffer = img->planes[AOM_PLANE_Y];
  yv12->u_buffer = img->planes[AOM_PLANE_U];
  yv12->v_buffer = img->planes[AOM_PLANE_V];

  yv12->y_crop_width = (int)(img->d_w);
  yv12->y_crop_height = (int)(img->d_h);
  yv12->render_width = (int)(img->r_w);
  yv12->render_height = (int)(img->r_h);
  yv12->y_width = (int)(img->w);
  yv12->y_height = (int)(img->h);

  yv12->uv_width = (int)((yv12->y_width + img->x_chroma_shift) >> (int)(img->x_chroma_shift));
  yv12->uv_height =
      (int)((yv12->y_height + img->y_chroma_shift) >> (int)(img->y_chroma_shift));
  yv12->uv_crop_width =
      (int)((yv12->y_crop_width + img->x_chroma_shift) >> (int)(img->x_chroma_shift));
  yv12->uv_crop_height =
      (int)((yv12->y_crop_height + img->y_chroma_shift) >> (int)(img->y_chroma_shift));

  yv12->y_stride = img->stride[AOM_PLANE_Y];
  yv12->uv_stride = img->stride[AOM_PLANE_U];
  yv12->color_primaries = img->cp;
  yv12->transfer_characteristics = img->tc;
  yv12->matrix_coefficients = img->mc;
  yv12->monochrome = (byte)(img->monochrome);
  yv12->chroma_sample_position = img->csp;
  yv12->color_range = img->range;

  if ((img->fmt & AOM_IMG_FMT_HIGHBITDEPTH) != 0) {
    // In aom_image_t
    //     planes point to uint8 address of start of data
    //     stride counts uint8s to reach next row
    // In YV12_BUFFER_CONFIG
    //     y_buffer, u_buffer, v_buffer point to uint16 address of data
    //     stride and border counts in uint16s
    // This means that all the address calculations in the main body of code
    // should work correctly.
    // However, before we do any pixel operations we need to cast the address
    // to a uint16 ponter and double its value.
    yv12->y_buffer = CONVERT_TO_BYTEPTR(yv12->y_buffer);
    yv12->u_buffer = CONVERT_TO_BYTEPTR(yv12->u_buffer);
    yv12->v_buffer = CONVERT_TO_BYTEPTR(yv12->v_buffer);
    yv12->y_stride >>= 1;
    yv12->uv_stride >>= 1;
    yv12->flags = YV12_FLAG_HIGHBITDEPTH;
  } else {
    yv12->flags = 0;
  }

  // Note(yunqing): if img is allocated the same as the frame buffer, y_stride
  // is 32-byte aligned. Also, handle the cases while allocating img without a
  // border or stride_align is less than 32.
  int border = (yv12->y_stride - (int)((img->w + 31) & ~31u)) / 2;
  yv12->border = (border < 0) ? 0 : border;
  yv12->subsampling_x = (int)(img->x_chroma_shift);
  yv12->subsampling_y = (int)(img->y_chroma_shift);
  yv12->metadata = img->metadata;
  return AOM_CODEC_OK;
}

    // ---- av1_dx_iface.c ----


    private static aom_codec_err_t decoder_init(aom_codec_ctx_t* ctx)
    {
  // This function only allocates space for the aom_codec_alg_priv_t
  // structure. More memory may be required at the time the stream
  // information becomes known.
  if ((ctx->priv) == null) {
    aom_codec_alg_priv_t* priv = (aom_codec_alg_priv_t *)aom_calloc(1, sizeof(aom_codec_alg_priv_t));
    if (priv == null) return AOM_CODEC_MEM_ERROR;

    ctx->priv = (aom_codec_priv_t *)priv;
    ctx->priv->init_flags = ctx->init_flags;
    priv->flushed = 0;

    // TODO(tdaede): this should not be exposed to the API
    priv->cfg.allow_lowbitdepth = (uint)((!FORCE_HIGHBITDEPTH_DECODING) ? 1 : 0);
    if ((ctx->config.dec) != null) {
      priv->cfg = *ctx->config.dec;
      ctx->config.dec = &priv->cfg;
    }
    priv->num_grain_image_frame_buffers = 0;
    // Turn row_mt on by default.
    priv->row_mt = 1;

    // Turn on normal tile coding mode by default.
    // 0 is for normal tile coding mode, and 1 is for large scale tile coding
    // mode(refer to lightfield example).
    priv->tile_mode = 0;
    priv->decode_tile_row = -1;
    priv->decode_tile_col = -1;

    priv->frame_size_limit = 0;
  }

  return AOM_CODEC_OK;
}

    private static aom_codec_err_t decoder_destroy(aom_codec_alg_priv_t* ctx)
    {
  if (ctx->frame_worker != null) {
    AVxWorker* worker = ctx->frame_worker;
    aom_get_worker_interface()->end(worker);
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
    if (frame_worker_data != null && frame_worker_data->pbi != null) {
      AV1Decoder* pbi = frame_worker_data->pbi;
      aom_free(pbi->common.tpl_mvs);
      pbi->common.tpl_mvs = null;
      av1_remove_common(&pbi->common);
      av1_free_cdef_buffers(&pbi->common, &pbi->cdef_worker, &pbi->cdef_sync);
      av1_free_cdef_sync(&pbi->cdef_sync);
      av1_free_restoration_buffers(&pbi->common);
      av1_decoder_remove(pbi);
    }
    aom_free(frame_worker_data);
  }

  if ((ctx->buffer_pool) != null) {
    for (size_t i = 0; i < ctx->num_grain_image_frame_buffers; i++) {
      ctx->buffer_pool->release_fb_cb(ctx->buffer_pool->cb_priv,
                                      &ctx->grain_image_frame_buffers[(int)i]);
    }
    av1_free_ref_frame_buffers(ctx->buffer_pool);
    av1_free_internal_frame_buffers(&ctx->buffer_pool->int_frame_buffers);
    pthread_mutex_destroy(&ctx->buffer_pool->pool_mutex);
  }

  aom_free(ctx->frame_worker);
  aom_free(ctx->buffer_pool);
  Debug.Assert((ctx->img.self_allocd) == 0);
  aom_img_free(&ctx->img);
  aom_free(ctx);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t parse_timing_info(aom_read_bit_buffer* rb)
    {
  uint32_t num_units_in_display_tick = aom_rb_read_unsigned_literal(rb, 32);
  uint32_t time_scale = aom_rb_read_unsigned_literal(rb, 32);
  if (num_units_in_display_tick == 0 || time_scale == 0)
    return AOM_CODEC_UNSUP_BITSTREAM;
  uint8_t equal_picture_interval = (byte)(aom_rb_read_bit(rb));
  if (equal_picture_interval != 0) {
    uint32_t num_ticks_per_picture_minus_1 = aom_rb_read_uvlc(rb);
    if (num_ticks_per_picture_minus_1 == UINT32_MAX) {
      // num_ticks_per_picture_minus_1 cannot be (1 << 32) - 1.
      return AOM_CODEC_UNSUP_BITSTREAM;
    }
  }
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t parse_decoder_model_info(aom_read_bit_buffer* rb, int* buffer_delay_length_minus_1)
    {
  *buffer_delay_length_minus_1 = aom_rb_read_literal(rb, 5);
  uint32_t num_units_in_decoding_tick = aom_rb_read_unsigned_literal(rb, 32);
  uint8_t buffer_removal_time_length_minus_1 = (byte)(aom_rb_read_literal(rb, 5));
  uint8_t frame_presentation_time_length_minus_1 = (byte)(aom_rb_read_literal(rb, 5));
  _ = num_units_in_decoding_tick;
  _ = buffer_removal_time_length_minus_1;
  _ = frame_presentation_time_length_minus_1;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t parse_op_parameters_info(aom_read_bit_buffer* rb, int buffer_delay_length_minus_1)
    {
  int n = buffer_delay_length_minus_1 + 1;
  uint32_t decoder_buffer_delay = aom_rb_read_unsigned_literal(rb, n);
  uint32_t encoder_buffer_delay = aom_rb_read_unsigned_literal(rb, n);
  uint8_t low_delay_mode_flag = (byte)(aom_rb_read_bit(rb));
  _ = decoder_buffer_delay;
  _ = encoder_buffer_delay;
  _ = low_delay_mode_flag;
  return AOM_CODEC_OK;
}

    // Parses the operating points (including operating_point_idc, seq_level_idx,
    // and seq_tier) and then sets si->number_spatial_layers and
    // si->number_temporal_layers based on operating_point_idc[0].
    private static aom_codec_err_t parse_operating_points(aom_read_bit_buffer* rb, int is_reduced_header, aom_codec_stream_info_t* si)
    {
  int operating_point_idc0 = 0;
  if (is_reduced_header != 0) {
    aom_rb_read_literal(rb, LEVEL_BITS);  // level
  } else {
    uint8_t decoder_model_info_present_flag = 0;
    int buffer_delay_length_minus_1 = 0;
    aom_codec_err_t status;
    uint8_t timing_info_present_flag = (byte)(aom_rb_read_bit(rb));
    if (timing_info_present_flag != 0) {
      if ((status = parse_timing_info(rb)) != AOM_CODEC_OK) return status;
      decoder_model_info_present_flag = (byte)(aom_rb_read_bit(rb));
      if (decoder_model_info_present_flag != 0) {
        if ((status = parse_decoder_model_info(
                 rb, &buffer_delay_length_minus_1)) != AOM_CODEC_OK)
          return status;
      }
    }
    uint8_t initial_display_delay_present_flag = (byte)(aom_rb_read_bit(rb));
    uint8_t operating_points_cnt_minus_1 = (byte)(aom_rb_read_literal(rb, OP_POINTS_CNT_MINUS_1_BITS));
    for (int i = 0; i < operating_points_cnt_minus_1 + 1; i++) {
      int operating_point_idc;
      operating_point_idc = aom_rb_read_literal(rb, OP_POINTS_IDC_BITS);
      if (i == 0) operating_point_idc0 = operating_point_idc;
      int seq_level_idx = aom_rb_read_literal(rb, LEVEL_BITS);  // level
      if (seq_level_idx > 7) aom_rb_read_bit(rb);               // tier
      if (decoder_model_info_present_flag != 0) {
        uint8_t decoder_model_present_for_this_op = (byte)(aom_rb_read_bit(rb));
        if (decoder_model_present_for_this_op != 0) {
          if ((status = parse_op_parameters_info(
                   rb, buffer_delay_length_minus_1)) != AOM_CODEC_OK)
            return status;
        }
      }
      if (initial_display_delay_present_flag != 0) {
        uint8_t initial_display_delay_present_for_this_op = (byte)(aom_rb_read_bit(rb));
        if (initial_display_delay_present_for_this_op != 0)
          aom_rb_read_literal(rb, 4);  // initial_display_delay_minus_1
      }
    }
  }

  return aom_get_num_layers_from_operating_point_idc(
      operating_point_idc0, &si->number_spatial_layers,
      &si->number_temporal_layers);
}

    private static aom_codec_err_t decoder_peek_si_internal(uint8_t* data, size_t data_sz, aom_codec_stream_info_t* si, int* is_intra_only)
    {
  int intra_only_flag = 0;
  int got_sequence_header = 0;
  int found_keyframe = 0;

  if (data + data_sz <= data || data_sz < 1) return AOM_CODEC_INVALID_PARAM;

  si->w = 0;
  si->h = 0;
  si->is_kf = 0;  // is_kf indicates whether the current packet contains a RAP

  ObuHeader obu_header;
  memset(&obu_header, 0, sizeof(ObuHeader));
  size_t payload_size = 0;
  size_t bytes_read = 0;
  uint8_t reduced_still_picture_hdr = 0;
  aom_codec_err_t status = aom_read_obu_header_and_size(
      data, data_sz, (int)(si->is_annexb), &obu_header, &payload_size, &bytes_read);
  if (status != AOM_CODEC_OK) return status;

  // If the first OBU is a temporal delimiter, skip over it and look at the next
  // OBU in the bitstream
  if (obu_header.type == OBU_TEMPORAL_DELIMITER) {
    // Skip any associated payload (there shouldn't be one, but just in case)
    if (data_sz < bytes_read + payload_size) return AOM_CODEC_CORRUPT_FRAME;
    data += bytes_read + payload_size;
    data_sz -= bytes_read + payload_size;

    status = aom_read_obu_header_and_size(
        data, data_sz, (int)(si->is_annexb), &obu_header, &payload_size, &bytes_read);
    if (status != AOM_CODEC_OK) return status;
  }
  while (1 != 0) {
    data += bytes_read;
    data_sz -= bytes_read;
    if (data_sz < payload_size) return AOM_CODEC_CORRUPT_FRAME;
    // Check that the selected OBU is a sequence header
    if (obu_header.type == OBU_SEQUENCE_HEADER) {
      // Sanity check on sequence header size
      if (data_sz < 2) return AOM_CODEC_CORRUPT_FRAME;
      // Read a few values from the sequence header payload
      aom_read_bit_buffer rb = new aom_read_bit_buffer { bit_buffer = data, bit_buffer_end = data+data_sz, bit_offset = 0, error_handler_data = null, error_handler = null };

      av1_read_profile(&rb);  // profile
      uint8_t still_picture = (byte)(aom_rb_read_bit(&rb));
      reduced_still_picture_hdr = (byte)(aom_rb_read_bit(&rb));

      if ((still_picture == 0) && (reduced_still_picture_hdr != 0)) {
        return AOM_CODEC_UNSUP_BITSTREAM;
      }

      status = parse_operating_points(&rb, reduced_still_picture_hdr, si);
      if (status != AOM_CODEC_OK) return status;

      int num_bits_width = aom_rb_read_literal(&rb, 4) + 1;
      int num_bits_height = aom_rb_read_literal(&rb, 4) + 1;
      int max_frame_width = aom_rb_read_literal(&rb, num_bits_width) + 1;
      int max_frame_height = aom_rb_read_literal(&rb, num_bits_height) + 1;
      si->w = (uint)max_frame_width;
      si->h = (uint)max_frame_height;
      got_sequence_header = 1;
    } else if (obu_header.type == OBU_FRAME_HEADER ||
               obu_header.type == OBU_FRAME) {
      if ((got_sequence_header != 0) && (reduced_still_picture_hdr != 0)) {
        found_keyframe = 1;
        break;
      } else {
        // make sure we have enough bits to get the frame type out
        if (data_sz < 1) return AOM_CODEC_CORRUPT_FRAME;
        aom_read_bit_buffer rb = new aom_read_bit_buffer { bit_buffer = data, bit_buffer_end = data+data_sz, bit_offset = 0, error_handler_data = null, error_handler = null };
        int show_existing_frame = aom_rb_read_bit(&rb);
        if (show_existing_frame == 0) {
          FRAME_TYPE frame_type = (FRAME_TYPE)aom_rb_read_literal(&rb, 2);
          if (frame_type == KEY_FRAME) {
            found_keyframe = 1;
            break;  // Stop here as no further OBUs will change the outcome.
          } else if (frame_type == INTRA_ONLY_FRAME) {
            intra_only_flag = 1;
          }
        }
      }
    }
    // skip past any unread OBU header data
    data += payload_size;
    data_sz -= payload_size;
    if (data_sz == 0) break;  // exit if we're out of OBUs
    status = aom_read_obu_header_and_size(
        data, data_sz, (int)(si->is_annexb), &obu_header, &payload_size, &bytes_read);
    if (status != AOM_CODEC_OK) return status;
  }
  if ((got_sequence_header != 0) && (found_keyframe != 0)) si->is_kf = 1;
  if (is_intra_only != null) *is_intra_only = intra_only_flag;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t decoder_peek_si(uint8_t* data, size_t data_sz, aom_codec_stream_info_t* si)
    {
  return decoder_peek_si_internal(data, data_sz, si, null);
}

    private static aom_codec_err_t decoder_get_si(aom_codec_alg_priv_t* ctx, aom_codec_stream_info_t* si)
    {
  *si = ctx->si;

  return AOM_CODEC_OK;
}

    private static void set_error_detail(aom_codec_alg_priv_t* ctx, byte* error)
    {
  ctx->@base.err_detail = error;
}

    private static aom_codec_err_t update_error_state(aom_codec_alg_priv_t* ctx, aom_internal_error_info* error)
    {
  if ((error->error_code) != 0)
    set_error_detail(ctx, ((error->has_detail) != 0) ? error->detail : null);

  return error->error_code;
}

    private static void init_buffer_callbacks(aom_codec_alg_priv_t* ctx)
    {
  AVxWorker* worker = ctx->frame_worker;
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
  AV1Decoder* pbi = frame_worker_data->pbi;
  AV1_COMMON* cm = &pbi->common;
  BufferPool* pool = cm->buffer_pool;

  cm->cur_frame = null;
  cm->features.byte_alignment = ctx->byte_alignment;
  pbi->skip_loop_filter = ctx->skip_loop_filter;
  pbi->skip_film_grain = ctx->skip_film_grain;

  if (ctx->get_ext_fb_cb != null && ctx->release_ext_fb_cb != null) {
    pool->get_fb_cb = ctx->get_ext_fb_cb;
    pool->release_fb_cb = ctx->release_ext_fb_cb;
    pool->cb_priv = ctx->ext_priv;
  } else {
    pool->get_fb_cb = &av1_get_frame_buffer;
    pool->release_fb_cb = &av1_release_frame_buffer;

    if ((av1_alloc_internal_frame_buffers(&pool->int_frame_buffers)) != 0)
      aom_internal_error(&pbi->error, AOM_CODEC_MEM_ERROR,
                         "Failed to initialize internal frame buffers");

    pool->cb_priv = &pool->int_frame_buffers;
  }
}

    private static int frame_worker_hook(void* arg1, void* arg2)
    {
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)arg1;
  uint8_t* data = frame_worker_data->data;
  _ = arg2;

  int result = av1_receive_compressed_data(frame_worker_data->pbi,
                                           frame_worker_data->data_size, &data);
  frame_worker_data->data_end = data;

  if (result != 0) {
    // Check decode result in serial decode.
    frame_worker_data->pbi->need_resync = 1;
  }
  return ((result == 0) ? 1 : 0);
}

    private static aom_codec_err_t init_decoder(aom_codec_alg_priv_t* ctx)
    {
  AVxWorkerInterface* winterface = aom_get_worker_interface();

  ctx->last_show_frame = null;
  ctx->need_resync = 1;
  ctx->flushed = 0;

  ctx->buffer_pool = (BufferPool *)aom_calloc(1, sizeof(BufferPool));
  if (ctx->buffer_pool == null) return AOM_CODEC_MEM_ERROR;
  ctx->buffer_pool->num_frame_bufs = FRAME_BUFFERS;
  ctx->buffer_pool->frame_bufs = (RefCntBuffer *)aom_calloc(
      ctx->buffer_pool->num_frame_bufs, sizeof(RefCntBuffer));
  if (ctx->buffer_pool->frame_bufs == null) {
    ctx->buffer_pool->num_frame_bufs = 0;
    aom_free(ctx->buffer_pool);
    ctx->buffer_pool = null;
    return AOM_CODEC_MEM_ERROR;
  }

  if ((pthread_mutex_init(&ctx->buffer_pool->pool_mutex, null)) != 0) {
    aom_free(ctx->buffer_pool->frame_bufs);
    ctx->buffer_pool->frame_bufs = null;
    ctx->buffer_pool->num_frame_bufs = 0;
    aom_free(ctx->buffer_pool);
    ctx->buffer_pool = null;
    set_error_detail(ctx, cstr("Failed to allocate buffer pool mutex"));
    return AOM_CODEC_MEM_ERROR;
  }

  ctx->frame_worker = (AVxWorker *)aom_malloc(sizeof(AVxWorker));
  if (ctx->frame_worker == null) {
    set_error_detail(ctx, cstr("Failed to allocate frame_worker"));
    return AOM_CODEC_MEM_ERROR;
  }

  AVxWorker* worker = ctx->frame_worker;
  winterface->init(worker);
  worker->thread_name = cstr("aom frameworker");
  worker->data1 = aom_memalign(32, sizeof(FrameWorkerData));
  if (worker->data1 == null) {
    winterface->end(worker);
    aom_free(worker);
    ctx->frame_worker = null;
    set_error_detail(ctx, cstr("Failed to allocate frame_worker_data"));
    return AOM_CODEC_MEM_ERROR;
  }
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
  frame_worker_data->pbi = av1_decoder_create(ctx->buffer_pool);
  if (frame_worker_data->pbi == null) {
    winterface->end(worker);
    aom_free(frame_worker_data);
    aom_free(worker);
    ctx->frame_worker = null;
    set_error_detail(ctx, cstr("Failed to allocate frame_worker_data->pbi"));
    return AOM_CODEC_MEM_ERROR;
  }
  frame_worker_data->frame_context_ready = 0;
  frame_worker_data->received_frame = 0;
  frame_worker_data->pbi->allow_lowbitdepth = (int)(ctx->cfg.allow_lowbitdepth);

  // If decoding in serial mode, FrameWorker thread could create tile worker
  // thread or loopfilter thread.
  frame_worker_data->pbi->max_threads = (int)(ctx->cfg.threads);
  frame_worker_data->pbi->inv_tile_order = ctx->invert_tile_order;
  frame_worker_data->pbi->common.tiles.large_scale = ctx->tile_mode;
  frame_worker_data->pbi->is_annexb = (int)(ctx->is_annexb);
  frame_worker_data->pbi->dec_tile_row = ctx->decode_tile_row;
  frame_worker_data->pbi->dec_tile_col = ctx->decode_tile_col;
  frame_worker_data->pbi->operating_point = ctx->operating_point;
  frame_worker_data->pbi->output_all_layers = ctx->output_all_layers;
  frame_worker_data->pbi->frame_size_limit = ctx->frame_size_limit;
  frame_worker_data->pbi->ext_tile_debug = ctx->ext_tile_debug;
  frame_worker_data->pbi->row_mt = ctx->row_mt;
  frame_worker_data->pbi->is_fwd_kf_present = 0;
  frame_worker_data->pbi->is_arf_frame_present = 0;
  worker->hook = &frame_worker_hook;

  init_buffer_callbacks(ctx);

  return AOM_CODEC_OK;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void check_resync(aom_codec_alg_priv_t* ctx, AV1Decoder* pbi)
    {
  // Clear resync flag if worker got a key frame or intra only frame.
  if (ctx->need_resync == 1 && pbi->need_resync == 0 &&
      ((frame_is_intra_only(&pbi->common)) != 0))
    ctx->need_resync = 0;
}

    private static aom_codec_err_t decode_one(aom_codec_alg_priv_t* ctx, uint8_t** data, size_t data_sz, void* user_priv)
    {
  AVxWorkerInterface* winterface = aom_get_worker_interface();

  // Determine the stream parameters. Note that we rely on peek_si to
  // validate that we have a buffer that does not wrap around the top
  // of the heap.
  if ((ctx->si.h) == 0) {
    int is_intra_only = 0;
    ctx->si.is_annexb = ctx->is_annexb;
    aom_codec_err_t res = decoder_peek_si_internal(*data, data_sz, &ctx->si, &is_intra_only);
    if (res != AOM_CODEC_OK) return res;

    if (((ctx->si.is_kf) == 0) && (is_intra_only == 0)) return AOM_CODEC_ERROR;
  }

  AVxWorker* worker = ctx->frame_worker;
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
  frame_worker_data->data = *data;
  frame_worker_data->data_size = data_sz;
  frame_worker_data->user_priv = user_priv;
  frame_worker_data->received_frame = 1;

  frame_worker_data->pbi->common.tiles.large_scale = ctx->tile_mode;
  frame_worker_data->pbi->dec_tile_row = ctx->decode_tile_row;
  frame_worker_data->pbi->dec_tile_col = ctx->decode_tile_col;
  frame_worker_data->pbi->ext_tile_debug = ctx->ext_tile_debug;
  frame_worker_data->pbi->row_mt = ctx->row_mt;
  frame_worker_data->pbi->ext_refs = ctx->ext_refs;

  frame_worker_data->pbi->is_annexb = (int)(ctx->is_annexb);

  worker->had_error = 0;
  winterface->execute(worker);

  // Update data pointer after decode.
  *data = frame_worker_data->data_end;

  if ((worker->had_error) != 0)
    return update_error_state(ctx, &frame_worker_data->pbi->error);

  check_resync(ctx, frame_worker_data->pbi);

  return AOM_CODEC_OK;
}

    private static void release_pending_output_frames(aom_codec_alg_priv_t* ctx)
    {
  // Release any pending output frames from the previous decoder_decode or
  // decoder_inspect call. We need to do this even if the decoder is being
  // flushed or the input arguments are invalid.
  if ((ctx->frame_worker) != null) {
    BufferPool* pool = ctx->buffer_pool;
    lock_buffer_pool(pool);
    AVxWorker* worker = ctx->frame_worker;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
    AV1Decoder* pbi = frame_worker_data->pbi;
    for (size_t j = 0; j < pbi->num_output_frames; j++) {
      decrease_ref_count(pbi->output_frames[(int)j], pool);
    }
    pbi->num_output_frames = 0;
    unlock_buffer_pool(pool);
    for (size_t j = 0; j < ctx->num_grain_image_frame_buffers; j++) {
      pool->release_fb_cb(pool->cb_priv, &ctx->grain_image_frame_buffers[(int)j]);
      ctx->grain_image_frame_buffers[(int)j].data = null;
      ctx->grain_image_frame_buffers[(int)j].size = 0;
      ctx->grain_image_frame_buffers[(int)j].priv = null;
    }
    ctx->num_grain_image_frame_buffers = 0;
  }
}

    // This function enables the inspector to inspect non visible frames.
    private static aom_codec_err_t decoder_inspect(aom_codec_alg_priv_t* ctx, uint8_t* data, size_t data_sz, void* user_priv)
    {
  aom_codec_err_t res = AOM_CODEC_OK;

  release_pending_output_frames(ctx);

  /* Sanity checks */
  /* NULL data ptr allowed if data_sz is 0 too */
  if (data == null && data_sz == 0) {
    ctx->flushed = 1;
    return AOM_CODEC_OK;
  }
  if (data == null || data_sz == 0) return AOM_CODEC_INVALID_PARAM;

  // Reset flushed when receiving a valid frame.
  ctx->flushed = 0;

  uint8_t* data_start = data;
  uint8_t* data_end = data + data_sz;

  uint64_t frame_size;
  if ((ctx->is_annexb) != 0) {
    // read the size of this temporal unit
    size_t length_of_size;
    uint64_t temporal_unit_size;
    if (aom_uleb_decode(data_start, data_sz, &temporal_unit_size,
                        &length_of_size) != 0) {
      return AOM_CODEC_CORRUPT_FRAME;
    }
    data_start += length_of_size;
    if (temporal_unit_size > (size_t)(data_end - data_start))
      return AOM_CODEC_CORRUPT_FRAME;
    data_end = data_start + temporal_unit_size;

    // read the size of this frame unit
    if (aom_uleb_decode(data_start, (size_t)(data_end - data_start),
                        &frame_size, &length_of_size) != 0) {
      return AOM_CODEC_CORRUPT_FRAME;
    }
    data_start += length_of_size;
    if (frame_size > (size_t)(data_end - data_start))
      return AOM_CODEC_CORRUPT_FRAME;
  } else {
    frame_size = (uint64_t)(data_end - data_start);
  }

  if (ctx->frame_worker == null) {
    res = init_decoder(ctx);
    if (res != AOM_CODEC_OK) return res;
  }
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)ctx->frame_worker->data1;
  AV1Decoder* pbi = frame_worker_data->pbi;
  AV1_COMMON* cm = &pbi->common;
  res = av1_receive_compressed_data(frame_worker_data->pbi, (size_t)frame_size,
                                    &data_start);
  check_resync(ctx, frame_worker_data->pbi);

  if ((ctx->frame_worker->had_error) != 0)
    return update_error_state(ctx, &frame_worker_data->pbi->error);

  // Allow extra zero bytes after the frame end
  while (data_start < data_end) {
    uint8_t marker = data_start[0];
    if (marker != 0) break;
    ++data_start;
  }

  Av1DecodeReturn* data2 = (Av1DecodeReturn *)user_priv;
  data2->idx = -1;
  if ((cm->cur_frame) != null) {
    for (int i = 0; i < REF_FRAMES; ++i)
      if (cm->ref_frame_map[i] == cm->cur_frame) data2->idx = i;
  }
  data2->buf = data_start;
  data2->show_existing = cm->show_existing_frame;
  return res;
}

    private static aom_codec_err_t decoder_decode(aom_codec_alg_priv_t* ctx, uint8_t* data, size_t data_sz, void* user_priv)
    {
  aom_codec_err_t res = AOM_CODEC_OK;

  release_pending_output_frames(ctx);

  /* Sanity checks */
  /* NULL data ptr allowed if data_sz is 0 too */
  if (data == null && data_sz == 0) {
    ctx->flushed = 1;
    return AOM_CODEC_OK;
  }
  if (data == null || data_sz == 0) return AOM_CODEC_INVALID_PARAM;

  // Reset flushed when receiving a valid frame.
  ctx->flushed = 0;

  // Initialize the decoder worker on the first frame.
  if (ctx->frame_worker == null) {
    res = init_decoder(ctx);
    if (res != AOM_CODEC_OK) return res;
  }

  uint8_t* data_start = data;
  uint8_t* data_end = data + data_sz;

  if ((ctx->is_annexb) != 0) {
    // read the size of this temporal unit
    size_t length_of_size;
    uint64_t temporal_unit_size;
    if (aom_uleb_decode(data_start, data_sz, &temporal_unit_size,
                        &length_of_size) != 0) {
      return AOM_CODEC_CORRUPT_FRAME;
    }
    data_start += length_of_size;
    if (temporal_unit_size > (size_t)(data_end - data_start))
      return AOM_CODEC_CORRUPT_FRAME;
    data_end = data_start + temporal_unit_size;
  }

  // Decode in serial mode.
  while (data_start < data_end) {
    uint64_t frame_size;
    if ((ctx->is_annexb) != 0) {
      // read the size of this frame unit
      size_t length_of_size;
      if (aom_uleb_decode(data_start, (size_t)(data_end - data_start),
                          &frame_size, &length_of_size) != 0) {
        return AOM_CODEC_CORRUPT_FRAME;
      }
      data_start += length_of_size;
      if (frame_size > (size_t)(data_end - data_start))
        return AOM_CODEC_CORRUPT_FRAME;
    } else {
      frame_size = (uint64_t)(data_end - data_start);
    }

    res = decode_one(ctx, &data_start, (size_t)frame_size, user_priv);
    if (res != AOM_CODEC_OK) return res;

    // Allow extra zero bytes after the frame end
    while (data_start < data_end) {
      uint8_t marker = data_start[0];
      if (marker != 0) break;
      ++data_start;
    }
  }

  return res;
}


    private static void* AllocWithGetFrameBufferCb(void* priv, size_t size)
    {
  AllocCbParam* param = (AllocCbParam *)priv;
  if (param->pool->get_fb_cb(param->pool->cb_priv, size, param->fb) < 0)
    return null;
  if (param->fb->data == null || param->fb->size < size) return null;
  return param->fb->data;
}

    // If grain_params->apply_grain is false, returns img. Otherwise, adds film
    // grain to img, saves the result in grain_img, and returns grain_img.
    private static aom_image_t* add_grain_if_needed(aom_codec_alg_priv_t* ctx, aom_image_t* img, aom_image_t* grain_img, aom_film_grain_t* grain_params)
    {
  if ((grain_params->apply_grain) == 0) return img;

  int w_even = (int)(ALIGN_POWER_OF_TWO_UNSIGNED(img->d_w, 1));
  int h_even = (int)(ALIGN_POWER_OF_TWO_UNSIGNED(img->d_h, 1));

  BufferPool* pool = ctx->buffer_pool;
  aom_codec_frame_buffer_t* fb = &ctx->grain_image_frame_buffers[(int)(ctx->num_grain_image_frame_buffers)];
  AllocCbParam param;
  param.pool = pool;
  param.fb = fb;
  if ((aom_img_alloc_with_cb(grain_img, img->fmt, (uint)w_even, (uint)h_even, 16,
                             &AllocWithGetFrameBufferCb, &param)) == null) {
    return null;
  }

  grain_img->user_priv = img->user_priv;
  grain_img->fb_priv = fb->priv;
  if ((av1_add_film_grain(grain_params, img, grain_img)) != 0) {
    pool->release_fb_cb(pool->cb_priv, fb);
    return null;
  }

  ctx->num_grain_image_frame_buffers++;
  return grain_img;
}

    // Copies and clears the metadata from AV1Decoder.
    private static void move_decoder_metadata_to_img(AV1Decoder* pbi, aom_image_t* img)
    {
  if (((pbi->metadata) != null) && (img != null)) {
    Debug.Assert((img->metadata) == null);
    img->metadata = pbi->metadata;
    pbi->metadata = null;
  }
}

    private static aom_image_t* decoder_get_frame(aom_codec_alg_priv_t* ctx, aom_codec_iter_t* iter)
    {
  aom_image_t* img = null;

  if (iter == null) {
    return null;
  }

  // To avoid having to allocate any extra storage, treat 'iter' as
  // simply a pointer to an integer index
  uintptr_t* index = (uintptr_t *)iter;

  if (ctx->frame_worker == null) {
    return null;
  }
  AVxWorkerInterface* winterface = aom_get_worker_interface();
  AVxWorker* worker = ctx->frame_worker;
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
  AV1Decoder* pbi = frame_worker_data->pbi;
  pbi->error.error_code = AOM_CODEC_OK;
  pbi->error.has_detail = 0;
  AV1_COMMON* cm = &pbi->common;
  CommonTileParams* tiles = &cm->tiles;
  // Wait for the frame from worker thread.
  if ((winterface->sync(worker)) == 0) {
    // Decoding failed. Release the worker thread.
    frame_worker_data->received_frame = 0;
    ctx->need_resync = 1;
    // TODO(aomedia:3519): Set an error code. Check if a different error code
    // should be used if ctx->flushed != 1.
    return null;
  }
  // Check if worker has received any frames.
  if (frame_worker_data->received_frame == 1) {
    frame_worker_data->received_frame = 0;
    check_resync(ctx, frame_worker_data->pbi);
  }
  YV12_BUFFER_CONFIG* sd;
  aom_film_grain_t* grain_params;
  if (av1_get_raw_frame(frame_worker_data->pbi, *index, &sd, &grain_params) !=
      0) {
    return null;
  }
  RefCntBuffer* output_frame_buf = pbi->output_frames[(int)(*index)];
  ctx->last_show_frame = output_frame_buf;
  if ((ctx->need_resync) != 0) return null;
  aom_img_remove_metadata(&ctx->img);
  yuvconfig2image(&ctx->img, sd, frame_worker_data->user_priv);
  move_decoder_metadata_to_img(pbi, &ctx->img);

  if (((pbi->ext_tile_debug) == 0) && ((tiles->large_scale) != 0)) {
    *index += 1;  // Advance the iterator to point to the next image
    aom_img_remove_metadata(&ctx->img);
    yuvconfig2image(&ctx->img, &pbi->tile_list_outbuf, null);
    move_decoder_metadata_to_img(pbi, &ctx->img);
    img = &ctx->img;
    return img;
  }

  int num_planes = av1_num_planes(cm);
  if (((pbi->ext_tile_debug) != 0) && ((tiles->single_tile_decoding) != 0) &&
      pbi->dec_tile_row >= 0) {
    int tile_width; int tile_height;
    if (!av1_get_uniform_tile_size(cm, &tile_width, &tile_height)) {
      return null;
    }
    int tile_row = AOMMIN(pbi->dec_tile_row, tiles->rows - 1);
    int mi_row = tile_row * tile_height;
    int ssy = (int)(ctx->img.y_chroma_shift);
    int plane;
    ctx->img.planes[0] += mi_row * MI_SIZE * ctx->img.stride[0];
    if (num_planes > 1) {
      for (plane = 1; plane < MAX_MB_PLANE; ++plane) {
        ctx->img.planes[plane] +=
            mi_row * (MI_SIZE >> ssy) * ctx->img.stride[plane];
      }
    }
    ctx->img.d_h =
        (uint)(AOMMIN(tile_height, cm->mi_params.mi_rows - mi_row) * MI_SIZE);
  }

  if (((pbi->ext_tile_debug) != 0) && ((tiles->single_tile_decoding) != 0) &&
      pbi->dec_tile_col >= 0) {
    int tile_width; int tile_height;
    if (!av1_get_uniform_tile_size(cm, &tile_width, &tile_height)) {
      return null;
    }
    int tile_col = AOMMIN(pbi->dec_tile_col, tiles->cols - 1);
    int mi_col = tile_col * tile_width;
    int ssx = (int)(ctx->img.x_chroma_shift);
    int is_hbd = ((ctx->img.fmt & AOM_IMG_FMT_HIGHBITDEPTH) != 0) ? 1 : 0;
    int plane;
    ctx->img.planes[0] += mi_col * MI_SIZE * (1 + is_hbd);
    if (num_planes > 1) {
      for (plane = 1; plane < MAX_MB_PLANE; ++plane) {
        ctx->img.planes[plane] += mi_col * (MI_SIZE >> ssx) * (1 + is_hbd);
      }
    }
    ctx->img.d_w = (uint)(AOMMIN(tile_width, cm->mi_params.mi_cols - mi_col) * MI_SIZE);
  }

  ctx->img.fb_priv = output_frame_buf->raw_frame_buffer.priv;
  img = &ctx->img;
  img->temporal_id = output_frame_buf->temporal_id;
  img->spatial_id = output_frame_buf->spatial_id;
  if ((pbi->skip_film_grain) != 0) grain_params->apply_grain = 0;
  aom_image_t* res = add_grain_if_needed(ctx, img, &ctx->image_with_grain, grain_params);
  if (res == null) {
    pbi->error.error_code = AOM_CODEC_CORRUPT_FRAME;
    pbi->error.has_detail = 1;
    snprintf(pbi->error.detail, ARG_ERR_MSG_MAX_LEN,
             "Grain synthesis failed\n");
    return res;
  }
  *index += 1;  // Advance the iterator to point to the next image
  return res;
}

    private static aom_codec_err_t decoder_set_fb_fn(aom_codec_alg_priv_t* ctx, aom_get_frame_buffer_cb_fn_t cb_get, aom_release_frame_buffer_cb_fn_t cb_release, void* cb_priv)
    {
  if (cb_get == null || cb_release == null) {
    return AOM_CODEC_INVALID_PARAM;
  }
  if (ctx->frame_worker != null) {
    // If the decoder has already been initialized, do not accept changes to
    // the frame buffer functions.
    return AOM_CODEC_ERROR;
  }

  ctx->get_ext_fb_cb = cb_get;
  ctx->release_ext_fb_cb = cb_release;
  ctx->ext_priv = cb_priv;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_reference(aom_codec_alg_priv_t* ctx, va_list args)
    {
  av1_ref_frame_t* data = ((av1_ref_frame_t*)args);

  if (data != null) {
    av1_ref_frame_t* frame = data;
    YV12_BUFFER_CONFIG sd;
    AVxWorker* worker = ctx->frame_worker;
    if (worker == null) return AOM_CODEC_ERROR;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
    image2yuvconfig(&frame->img, &sd);

    aom_internal_error_info* error = frame_worker_data->pbi->common.error;
    try
    {
    error->setjmp = 1;
    av1_set_reference_dec(&frame_worker_data->pbi->common, frame->idx,
                          frame->use_external_ref, &sd);
    error->setjmp = 0;
    return AOM_CODEC_OK;
    }
    catch (AomInternalError e) when (e.Info == error)
    {
      error->setjmp = 0;
      return error->error_code;
    }
} else {
    return AOM_CODEC_INVALID_PARAM;
  }
}

    private static aom_codec_err_t ctrl_copy_reference(aom_codec_alg_priv_t* ctx, va_list args)
    {
  av1_ref_frame_t* frame = ((av1_ref_frame_t*)args);
  if (frame != null) {
    YV12_BUFFER_CONFIG sd;
    AVxWorker* worker = ctx->frame_worker;
    if (worker == null) return AOM_CODEC_ERROR;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
    image2yuvconfig(&frame->img, &sd);
    return av1_copy_reference_dec(frame_worker_data->pbi, frame->idx, &sd);
  } else {
    return AOM_CODEC_INVALID_PARAM;
  }
}

    private static aom_codec_err_t ctrl_get_reference(aom_codec_alg_priv_t* ctx, va_list args)
    {
  av1_ref_frame_t* data = ((av1_ref_frame_t*)args);
  if (data != null) {
    YV12_BUFFER_CONFIG* fb;
    AVxWorker* worker = ctx->frame_worker;
    if (worker == null) return AOM_CODEC_ERROR;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
    fb = get_ref_frame(&frame_worker_data->pbi->common, data->idx);
    if (fb == null) return AOM_CODEC_ERROR;
    yuvconfig2image(&data->img, fb, null);
    return AOM_CODEC_OK;
  } else {
    return AOM_CODEC_INVALID_PARAM;
  }
}

    private static aom_codec_err_t ctrl_get_new_frame_image(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_image_t* new_img = ((aom_image_t*)args);
  if (new_img != null) {
    YV12_BUFFER_CONFIG new_frame;
    AVxWorker* worker = ctx->frame_worker;
    if (worker == null) return AOM_CODEC_ERROR;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;

    if (av1_get_frame_to_show(frame_worker_data->pbi, &new_frame) == 0) {
      yuvconfig2image(new_img, &new_frame, null);
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  } else {
    return AOM_CODEC_INVALID_PARAM;
  }
}

    private static aom_codec_err_t ctrl_copy_new_frame_image(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_image_t* img = ((aom_image_t*)args);
  if (img != null) {
    YV12_BUFFER_CONFIG new_frame;
    AVxWorker* worker = ctx->frame_worker;
    if (worker == null) return AOM_CODEC_ERROR;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;

    if (av1_get_frame_to_show(frame_worker_data->pbi, &new_frame) == 0) {
      YV12_BUFFER_CONFIG sd;
      image2yuvconfig(img, &sd);
      return av1_copy_new_frame_dec(&frame_worker_data->pbi->common, &new_frame,
                                    &sd);
    } else {
      return AOM_CODEC_ERROR;
    }
  } else {
    return AOM_CODEC_INVALID_PARAM;
  }
}

    private static aom_codec_err_t ctrl_get_last_ref_updates(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* update_info = ((int*)args);

  if (update_info != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      *update_info =
          frame_worker_data->pbi->common.current_frame.refresh_frame_flags;
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_last_quantizer(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return AOM_CODEC_INVALID_PARAM;
  if (ctx->frame_worker == null) return AOM_CODEC_ERROR;
  *arg = ((FrameWorkerData *)ctx->frame_worker->data1)
             ->pbi->common.quant_params.base_qindex;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_get_fwd_kf_value(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return AOM_CODEC_INVALID_PARAM;
  if (ctx->frame_worker == null) return AOM_CODEC_ERROR;
  *arg = ((FrameWorkerData *)ctx->frame_worker->data1)->pbi->is_fwd_kf_present;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_get_altref_present(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return AOM_CODEC_INVALID_PARAM;
  if (ctx->frame_worker == null) return AOM_CODEC_ERROR;
  *arg =
      ((FrameWorkerData *)ctx->frame_worker->data1)->pbi->is_arf_frame_present;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_get_frame_flags(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return AOM_CODEC_INVALID_PARAM;
  if (ctx->frame_worker == null) return AOM_CODEC_ERROR;
  AV1Decoder* pbi = ((FrameWorkerData *)ctx->frame_worker->data1)->pbi;
  *arg = 0;
  switch (pbi->common.current_frame.frame_type) {
    case KEY_FRAME:
      *arg |= unchecked((int)AOM_FRAME_IS_KEY);
      *arg |= unchecked((int)AOM_FRAME_IS_INTRAONLY);
      if ((pbi->common.show_frame) == 0) {
        *arg |= unchecked((int)AOM_FRAME_IS_DELAYED_RANDOM_ACCESS_POINT);
      }
      break;
    case INTRA_ONLY_FRAME: *arg |= unchecked((int)AOM_FRAME_IS_INTRAONLY); break;
    case S_FRAME: *arg |= unchecked((int)AOM_FRAME_IS_SWITCH); break;
  }
  if (pbi->common.features.error_resilient_mode) {
    *arg |= unchecked((int)AOM_FRAME_IS_ERROR_RESILIENT);
  }
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_get_tile_info(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_tile_info* tile_info = ((aom_tile_info*)args);

  if (tile_info != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1Decoder* pbi = frame_worker_data->pbi;
      CommonTileParams* tiles = &pbi->common.tiles;

      int tile_rows = tiles->rows;
      int tile_cols = tiles->cols;

      if ((tiles->uniform_spacing) != 0) {
        tile_info->tile_rows = 1 << tiles->log2_rows;
        tile_info->tile_columns = 1 << tiles->log2_cols;
      } else {
        tile_info->tile_rows = tile_rows;
        tile_info->tile_columns = tile_cols;
      }

      for (int tile_col = 1; tile_col <= tile_cols; tile_col++) {
        tile_info->tile_widths[tile_col - 1] =
            tiles->col_start_sb[tile_col] - tiles->col_start_sb[tile_col - 1];
      }

      for (int tile_row = 1; tile_row <= tile_rows; tile_row++) {
        tile_info->tile_heights[tile_row - 1] =
            tiles->row_start_sb[tile_row] - tiles->row_start_sb[tile_row - 1];
      }
      tile_info->num_tile_groups = pbi->num_tile_groups;
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_screen_content_tools_info(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_screen_content_tools_info* sc_info = ((aom_screen_content_tools_info*)args);
  if (sc_info != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1Decoder* pbi = frame_worker_data->pbi;
      sc_info->allow_screen_content_tools =
          ((pbi->common.features.allow_screen_content_tools) ? 1 : 0);
      sc_info->allow_intrabc = ((pbi->common.features.allow_intrabc) ? 1 : 0);
      sc_info->force_integer_mv =
          (int)((pbi->common.features.cur_frame_force_integer_mv) ? 1 : 0);
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }
  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_still_picture(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_still_picture_info* still_picture_info = ((aom_still_picture_info*)args);
  if (still_picture_info != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1Decoder* pbi = frame_worker_data->pbi;
      still_picture_info->is_still_picture = (int)pbi->seq_params.still_picture;
      still_picture_info->is_reduced_still_picture_hdr =
          (int)(pbi->seq_params.reduced_still_picture_hdr);
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }
  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_sb_size(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_superblock_size_t* sb_size = ((aom_superblock_size_t*)args);
  if (sb_size != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1Decoder* pbi = frame_worker_data->pbi;
      if (pbi->seq_params.sb_size == BLOCK_128X128) {
        *sb_size = AOM_SUPERBLOCK_SIZE_128X128;
      } else {
        *sb_size = AOM_SUPERBLOCK_SIZE_64X64;
      }
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }
  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_show_existing_frame_flag(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return AOM_CODEC_INVALID_PARAM;
  if (ctx->frame_worker == null) return AOM_CODEC_ERROR;
  *arg = ((FrameWorkerData *)ctx->frame_worker->data1)
             ->pbi->common.show_existing_frame;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_get_s_frame_info(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_s_frame_info* s_frame_info = ((aom_s_frame_info*)args);
  if (s_frame_info != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1Decoder* pbi = frame_worker_data->pbi;
      s_frame_info->is_s_frame = pbi->sframe_info.is_s_frame;
      s_frame_info->is_s_frame_at_altref =
          pbi->sframe_info.is_s_frame_at_altref;
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }
  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_frame_corrupted(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* corrupted = ((int*)args);

  if (corrupted != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1Decoder* pbi = frame_worker_data->pbi;
      if (((pbi->seen_frame_header) != 0) && pbi->num_output_frames == 0)
        return AOM_CODEC_ERROR;
      if (ctx->last_show_frame != null)
        *corrupted = ctx->last_show_frame->buf.corrupted;
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_frame_size(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* frame_size = ((int*)args);

  if (frame_size != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1_COMMON* cm = &frame_worker_data->pbi->common;
      frame_size[0] = cm->width;
      frame_size[1] = cm->height;
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_frame_header_info(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_tile_data* frame_header_info = ((aom_tile_data*)args);

  if (frame_header_info != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1Decoder* pbi = frame_worker_data->pbi;
      frame_header_info->coded_tile_data_size = pbi->obu_size_hdr.size;
      frame_header_info->coded_tile_data = pbi->obu_size_hdr.data;
      frame_header_info->extra_size = pbi->frame_header_size;
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_tile_data(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_tile_data* tile_data = ((aom_tile_data*)args);

  if (tile_data != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1Decoder* pbi = frame_worker_data->pbi;
      if (pbi->dec_tile_row < 0 || pbi->dec_tile_row >= MAX_TILE_ROWS ||
          pbi->dec_tile_col < 0 || pbi->dec_tile_col >= MAX_TILE_COLS) {
        return AOM_CODEC_ERROR;
      }

      tile_data->coded_tile_data_size =
          pbi->tile_buffers[pbi->dec_tile_row][pbi->dec_tile_col].size;
      tile_data->coded_tile_data =
          pbi->tile_buffers[pbi->dec_tile_row][pbi->dec_tile_col].data;
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_set_ext_ref_ptr(aom_codec_alg_priv_t* ctx, va_list args)
    {
  av1_ext_ref_frame_t* data = ((av1_ext_ref_frame_t*)args);

  if (data != null) {
    av1_ext_ref_frame_t* ext_frames = data;
    ctx->ext_refs.num = ext_frames->num;
    for (int i = 0; i < ctx->ext_refs.num; i++) {
      image2yuvconfig(ext_frames->img++, &ctx->ext_refs.refs[i]);
    }
    return AOM_CODEC_OK;
  } else {
    return AOM_CODEC_INVALID_PARAM;
  }
}

    private static aom_codec_err_t ctrl_get_render_size(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* render_size = ((int*)args);

  if (render_size != null) {
    if ((ctx->frame_worker) != null) {
      AVxWorker* worker = ctx->frame_worker;
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1_COMMON* cm = &frame_worker_data->pbi->common;
      render_size[0] = cm->render_width;
      render_size[1] = cm->render_height;
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_bit_depth(aom_codec_alg_priv_t* ctx, va_list args)
    {
  uint* bit_depth = ((uint*)args);
  AVxWorker* worker = ctx->frame_worker;

  if (bit_depth != null) {
    if (worker != null) {
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1_COMMON* cm = &frame_worker_data->pbi->common;
      *bit_depth = (uint)(cm->seq_params->bit_depth);
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_img_fmt_t get_img_format(int subsampling_x, int subsampling_y, int use_highbitdepth)
    {
  aom_img_fmt_t fmt = 0;

  if (subsampling_x == 0 && subsampling_y == 0)
    fmt = AOM_IMG_FMT_I444;
  else if (subsampling_x == 1 && subsampling_y == 0)
    fmt = AOM_IMG_FMT_I422;
  else if (subsampling_x == 1 && subsampling_y == 1)
    fmt = AOM_IMG_FMT_I420;

  if (use_highbitdepth != 0) fmt |= AOM_IMG_FMT_HIGHBITDEPTH;
  return fmt;
}

    private static aom_codec_err_t ctrl_get_img_format(aom_codec_alg_priv_t* ctx, va_list args)
    {
  aom_img_fmt_t* img_fmt = ((aom_img_fmt_t*)args);
  AVxWorker* worker = ctx->frame_worker;

  if (img_fmt != null) {
    if (worker != null) {
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1_COMMON* cm = &frame_worker_data->pbi->common;

      *img_fmt = get_img_format(cm->seq_params->subsampling_x,
                                cm->seq_params->subsampling_y,
                                cm->seq_params->use_highbitdepth);
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }

  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_tile_size(aom_codec_alg_priv_t* ctx, va_list args)
    {
  uint* tile_size = ((uint*)args);
  AVxWorker* worker = ctx->frame_worker;

  if (tile_size != null) {
    if (worker != null) {
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      AV1_COMMON* cm = &frame_worker_data->pbi->common;
      int tile_width; int tile_height;
      if (!av1_get_uniform_tile_size(cm, &tile_width, &tile_height)) {
        return AOM_CODEC_CORRUPT_FRAME;
      }
      *tile_size = (uint)(((tile_width * MI_SIZE) << 16) + tile_height * MI_SIZE);
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }
  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_tile_count(aom_codec_alg_priv_t* ctx, va_list args)
    {
  uint* tile_count = ((uint*)args);

  if (tile_count != null) {
    AVxWorker* worker = ctx->frame_worker;
    if (worker != null) {
      FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
      *tile_count = (uint)(frame_worker_data->pbi->tile_count_minus_1 + 1);
      return AOM_CODEC_OK;
    } else {
      return AOM_CODEC_ERROR;
    }
  }
  return AOM_CODEC_INVALID_PARAM;
}

    private static aom_codec_err_t ctrl_get_base_q_idx(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return AOM_CODEC_INVALID_PARAM;
  if (ctx->frame_worker == null) return AOM_CODEC_ERROR;
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)ctx->frame_worker->data1;
  *arg = frame_worker_data->pbi->common.quant_params.base_qindex;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_get_show_frame_flag(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null) return AOM_CODEC_INVALID_PARAM;
  if (ctx->frame_worker == null) return AOM_CODEC_ERROR;
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)ctx->frame_worker->data1;
  *arg = frame_worker_data->pbi->common.show_frame;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_get_order_hint(aom_codec_alg_priv_t* ctx, va_list args)
    {
  uint* arg = ((uint*)args);
  if (arg == null) return AOM_CODEC_INVALID_PARAM;
  if (ctx->frame_worker == null) return AOM_CODEC_ERROR;
  FrameWorkerData* frame_worker_data = (FrameWorkerData *)ctx->frame_worker->data1;
  *arg = frame_worker_data->pbi->common.current_frame.order_hint;
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_invert_tile_order(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->invert_tile_order = ((int)args);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_byte_alignment(aom_codec_alg_priv_t* ctx, va_list args)
    {
  int legacy_byte_alignment = 0;
  int min_byte_alignment = 32;
  int max_byte_alignment = 1024;
  int byte_alignment = ((int)args);

  if (byte_alignment != legacy_byte_alignment &&
      (byte_alignment < min_byte_alignment ||
       byte_alignment > max_byte_alignment ||
       (byte_alignment & (byte_alignment - 1)) != 0))
    return AOM_CODEC_INVALID_PARAM;

  ctx->byte_alignment = byte_alignment;
  if ((ctx->frame_worker) != null) {
    AVxWorker* worker = ctx->frame_worker;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
    frame_worker_data->pbi->common.features.byte_alignment = byte_alignment;
  }
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_skip_loop_filter(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->skip_loop_filter = ((int)args);

  if ((ctx->frame_worker) != null) {
    AVxWorker* worker = ctx->frame_worker;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
    frame_worker_data->pbi->skip_loop_filter = ctx->skip_loop_filter;
  }

  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_skip_film_grain(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->skip_film_grain = ((int)args);

  if ((ctx->frame_worker) != null) {
    AVxWorker* worker = ctx->frame_worker;
    FrameWorkerData* frame_worker_data = (FrameWorkerData *)worker->data1;
    frame_worker_data->pbi->skip_film_grain = ctx->skip_film_grain;
  }

  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_frame_size_limit(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->frame_size_limit = ((uint)args);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_decode_tile_row(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->decode_tile_row = ((int)args);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_decode_tile_col(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->decode_tile_col = ((int)args);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_tile_mode(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->tile_mode = ((uint)args);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_is_annexb(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->is_annexb = ((uint)args);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_operating_point(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->operating_point = ((int)args);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_output_all_layers(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->output_all_layers = ((int)args);
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_ext_tile_debug(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->ext_tile_debug = ((uint)((int)args));
  return AOM_CODEC_OK;
}

    private static aom_codec_err_t ctrl_set_row_mt(aom_codec_alg_priv_t* ctx, va_list args)
    {
  ctx->row_mt = ((uint)args);
  return AOM_CODEC_OK;
}

    private static readonly aom_codec_ctrl_fn_map_t* decoder_ctrl_maps = decoder_ctrl_maps__init();

    private static aom_codec_ctrl_fn_map_t* decoder_ctrl_maps__init()
    {
        aom_codec_ctrl_fn_map_t* p = Tab.Zeroed<aom_codec_ctrl_fn_map_t>(43);
        p[0].ctrl_id = unchecked((int)(AV1_COPY_REFERENCE));
        p[0].fn = &ctrl_copy_reference;
        p[1].ctrl_id = unchecked((int)(AV1_SET_REFERENCE));
        p[1].fn = &ctrl_set_reference;
        p[2].ctrl_id = unchecked((int)(AV1_INVERT_TILE_DECODE_ORDER));
        p[2].fn = &ctrl_set_invert_tile_order;
        p[3].ctrl_id = unchecked((int)(AV1_SET_BYTE_ALIGNMENT));
        p[3].fn = &ctrl_set_byte_alignment;
        p[4].ctrl_id = unchecked((int)(AV1_SET_SKIP_LOOP_FILTER));
        p[4].fn = &ctrl_set_skip_loop_filter;
        p[5].ctrl_id = unchecked((int)(AV1_SET_DECODE_TILE_ROW));
        p[5].fn = &ctrl_set_decode_tile_row;
        p[6].ctrl_id = unchecked((int)(AV1_SET_DECODE_TILE_COL));
        p[6].fn = &ctrl_set_decode_tile_col;
        p[7].ctrl_id = unchecked((int)(AV1_SET_TILE_MODE));
        p[7].fn = &ctrl_set_tile_mode;
        p[8].ctrl_id = unchecked((int)(AV1D_SET_IS_ANNEXB));
        p[8].fn = &ctrl_set_is_annexb;
        p[9].ctrl_id = unchecked((int)(AV1D_SET_OPERATING_POINT));
        p[9].fn = &ctrl_set_operating_point;
        p[10].ctrl_id = unchecked((int)(AV1D_SET_OUTPUT_ALL_LAYERS));
        p[10].fn = &ctrl_set_output_all_layers;
        p[11].ctrl_id = unchecked((int)(AV1D_EXT_TILE_DEBUG));
        p[11].fn = &ctrl_ext_tile_debug;
        p[12].ctrl_id = unchecked((int)(AV1D_SET_ROW_MT));
        p[12].fn = &ctrl_set_row_mt;
        p[13].ctrl_id = unchecked((int)(AV1D_SET_EXT_REF_PTR));
        p[13].fn = &ctrl_set_ext_ref_ptr;
        p[14].ctrl_id = unchecked((int)(AV1D_SET_SKIP_FILM_GRAIN));
        p[14].fn = &ctrl_set_skip_film_grain;
        p[15].ctrl_id = unchecked((int)(AOMD_SET_FRAME_SIZE_LIMIT));
        p[15].fn = &ctrl_set_frame_size_limit;
        p[16].ctrl_id = unchecked((int)(AOMD_GET_FRAME_CORRUPTED));
        p[16].fn = &ctrl_get_frame_corrupted;
        p[17].ctrl_id = unchecked((int)(AOMD_GET_LAST_QUANTIZER));
        p[17].fn = &ctrl_get_last_quantizer;
        p[18].ctrl_id = unchecked((int)(AOMD_GET_LAST_REF_UPDATES));
        p[18].fn = &ctrl_get_last_ref_updates;
        p[19].ctrl_id = unchecked((int)(AV1D_GET_BIT_DEPTH));
        p[19].fn = &ctrl_get_bit_depth;
        p[20].ctrl_id = unchecked((int)(AV1D_GET_IMG_FORMAT));
        p[20].fn = &ctrl_get_img_format;
        p[21].ctrl_id = unchecked((int)(AV1D_GET_TILE_SIZE));
        p[21].fn = &ctrl_get_tile_size;
        p[22].ctrl_id = unchecked((int)(AV1D_GET_TILE_COUNT));
        p[22].fn = &ctrl_get_tile_count;
        p[23].ctrl_id = unchecked((int)(AV1D_GET_DISPLAY_SIZE));
        p[23].fn = &ctrl_get_render_size;
        p[24].ctrl_id = unchecked((int)(AV1D_GET_FRAME_SIZE));
        p[24].fn = &ctrl_get_frame_size;
        p[25].ctrl_id = unchecked((int)(AV1_GET_NEW_FRAME_IMAGE));
        p[25].fn = &ctrl_get_new_frame_image;
        p[26].ctrl_id = unchecked((int)(AV1_COPY_NEW_FRAME_IMAGE));
        p[26].fn = &ctrl_copy_new_frame_image;
        p[27].ctrl_id = unchecked((int)(AV1_GET_REFERENCE));
        p[27].fn = &ctrl_get_reference;
        p[28].ctrl_id = unchecked((int)(AV1D_GET_FRAME_HEADER_INFO));
        p[28].fn = &ctrl_get_frame_header_info;
        p[29].ctrl_id = unchecked((int)(AV1D_GET_TILE_DATA));
        p[29].fn = &ctrl_get_tile_data;
        p[30].ctrl_id = unchecked((int)(AOMD_GET_FWD_KF_PRESENT));
        p[30].fn = &ctrl_get_fwd_kf_value;
        p[31].ctrl_id = unchecked((int)(AOMD_GET_ALTREF_PRESENT));
        p[31].fn = &ctrl_get_altref_present;
        p[32].ctrl_id = unchecked((int)(AOMD_GET_FRAME_FLAGS));
        p[32].fn = &ctrl_get_frame_flags;
        p[33].ctrl_id = unchecked((int)(AOMD_GET_TILE_INFO));
        p[33].fn = &ctrl_get_tile_info;
        p[34].ctrl_id = unchecked((int)(AOMD_GET_SCREEN_CONTENT_TOOLS_INFO));
        p[34].fn = &ctrl_get_screen_content_tools_info;
        p[35].ctrl_id = unchecked((int)(AOMD_GET_STILL_PICTURE));
        p[35].fn = &ctrl_get_still_picture;
        p[36].ctrl_id = unchecked((int)(AOMD_GET_SB_SIZE));
        p[36].fn = &ctrl_get_sb_size;
        p[37].ctrl_id = unchecked((int)(AOMD_GET_SHOW_EXISTING_FRAME_FLAG));
        p[37].fn = &ctrl_get_show_existing_frame_flag;
        p[38].ctrl_id = unchecked((int)(AOMD_GET_S_FRAME_INFO));
        p[38].fn = &ctrl_get_s_frame_info;
        p[39].ctrl_id = unchecked((int)(AOMD_GET_SHOW_FRAME_FLAG));
        p[39].fn = &ctrl_get_show_frame_flag;
        p[40].ctrl_id = unchecked((int)(AOMD_GET_BASE_Q_IDX));
        p[40].fn = &ctrl_get_base_q_idx;
        p[41].ctrl_id = unchecked((int)(AOMD_GET_ORDER_HINT));
        p[41].fn = &ctrl_get_order_hint;
        p[42].ctrl_id = unchecked((int)(0));
        p[42].fn = null;
        return p;
    }

    // This data structure and function are exported in aom/aomdx.h
    // C: a aom_codec_iface_t value; here a pointer to it (uses read (*aom_codec_av1_dx_algo)).
    internal static readonly aom_codec_iface* aom_codec_av1_dx_algo = aom_codec_av1_dx_algo__init();

    private static aom_codec_iface* aom_codec_av1_dx_algo__init()
    {
        aom_codec_iface* p = Tab.Zeroed<aom_codec_iface>(1);
        p[0].name = cstr("AOMedia Project AV1 Decoder");
        p[0].abi_version = unchecked((int)(AOM_CODEC_INTERNAL_ABI_VERSION));
        p[0].caps = unchecked((int)(AOM_CODEC_CAP_DECODER|AOM_CODEC_CAP_EXTERNAL_FRAME_BUFFER));
        p[0].init = &decoder_init;
        p[0].destroy = &decoder_destroy;
        p[0].ctrl_maps = decoder_ctrl_maps;
        p[0].dec.peek_si = &decoder_peek_si;
        p[0].dec.get_si = &decoder_get_si;
        p[0].dec.decode = &decoder_decode;
        p[0].dec.get_frame = &decoder_get_frame;
        p[0].dec.set_fb_fn = &decoder_set_fb_fn;
        p[0].set_option = null;
        return p;
    }

    internal static aom_codec_iface_t* aom_codec_av1_dx()
    { return &(*aom_codec_av1_dx_algo); }
}

internal unsafe struct aom_codec_alg_priv
{
    public aom_codec_priv_t @base;
    public aom_codec_dec_cfg_t cfg;
    public aom_codec_stream_info_t si;
    public aom_image_t img;
    public int img_avail;
    public int flushed;
    public int invert_tile_order;
    public RefCntBuffer* last_show_frame;
    public int byte_alignment;
    public int skip_loop_filter;
    public int skip_film_grain;
    public int decode_tile_row;
    public int decode_tile_col;
    public uint tile_mode;
    public uint ext_tile_debug;
    public uint row_mt;
    public EXTERNAL_REFERENCES ext_refs;
    public uint is_annexb;
    public int operating_point;
    public int output_all_layers;
    public uint frame_size_limit;
    public AVxWorker* frame_worker;
    public aom_image_t image_with_grain;
    public A4<aom_codec_frame_buffer_t> grain_image_frame_buffers;
    public size_t num_grain_image_frame_buffers;
    public int need_resync;
    public BufferPool* buffer_pool;
    public void* ext_priv;
    public aom_get_frame_buffer_cb_fn_t get_ext_fb_cb;
    public aom_release_frame_buffer_cb_fn_t release_ext_fb_cb;
}

internal unsafe struct AllocCbParam
{
    public BufferPool* pool;
    public aom_codec_frame_buffer_t* fb;
}
