//-----------------------------------------------------------------------------
// Filename: vp9_dx_iface.cs
//
// Description: Port of:
//  - vp9/vp9_dx_iface.h
//  - vp9/vp9_dx_iface.c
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
 *  Copyright (c) 2015 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

namespace SIPSorcery.VP9;

internal static unsafe partial class vp9_dx_iface
{
    // ---- vp9_dx_iface.h ----


    // ---- vp9_dx_iface.c ----

    private static vpx_codec_err_t decoder_init(vpx_codec_ctx_t* ctx, vpx_codec_priv_enc_mr_cfg_t* data)
    {
  // This function only allocates space for the vp9_dx_alg_priv
  // structure. More memory may be required at the time the stream
  // information becomes known.
  _ = data;

  if ((ctx->priv) == null) {
    vp9_dx_alg_priv* priv = (vp9_dx_alg_priv *)vpx_calloc(1, sizeof(vp9_dx_alg_priv));
    if (priv == null) return VPX_CODEC_MEM_ERROR;

    ctx->priv = (vpx_codec_priv_t *)priv;
    ctx->priv->init_flags = ctx->init_flags;
    priv->si.sz = (uint)sizeof(vpx_codec_stream_info_t);
    priv->flushed = 0;
    if ((ctx->config.dec) != null) {
      priv->cfg = *ctx->config.dec;
      ctx->config.dec = &priv->cfg;
    }
  }

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t decoder_destroy(vp9_dx_alg_priv* ctx)
    {
  if (ctx->pbi != null) {
    vp9_decoder_remove(ctx->pbi);
  }

  if ((ctx->buffer_pool) != null) {
    vp9_free_ref_frame_buffers(ctx->buffer_pool);
    vp9_free_internal_frame_buffers(&ctx->buffer_pool->int_frame_buffers);
  }

  vpx_free(ctx->buffer_pool);
  vpx_free(ctx);
  return VPX_CODEC_OK;
}

    private static int parse_bitdepth_colorspace_sampling(BITSTREAM_PROFILE profile, vpx_read_bit_buffer* rb)
    {
  vpx_color_space_t color_space;
  if (profile >= PROFILE_2) rb->bit_offset += 1;  // Bit-depth 10 or 12.
  color_space = (vpx_color_space_t)vpx_rb_read_literal(rb, 3);
  if (color_space != VPX_CS_SRGB) {
    rb->bit_offset += 1;  // [16,235] (including xvycc) vs [0,255] range.
    if (profile == PROFILE_1 || profile == PROFILE_3) {
      rb->bit_offset += 2;  // subsampling x/y.
      rb->bit_offset += 1;  // unused.
    }
  } else {
    if (profile == PROFILE_1 || profile == PROFILE_3) {
      rb->bit_offset += 1;  // unused
    } else {
      // RGB is only available in version 1.
      return 0;
    }
  }
  return 1;
}

    private static vpx_codec_err_t decoder_peek_si_internal(uint8_t* data, uint data_sz, vpx_codec_stream_info_t* si, int* is_intra_only, vpx_decrypt_cb decrypt_cb, void* decrypt_state)
    {
  int intra_only_flag = 0;
  uint8_t* clear_buffer = stackalloc uint8_t[11];

  if (data + data_sz <= data) return VPX_CODEC_INVALID_PARAM;

  si->is_kf = 0;
  si->w = si->h = 0;

  if (decrypt_cb != null) {
    data_sz = VPXMIN((11 * sizeof(uint8_t)), data_sz);
    decrypt_cb(decrypt_state, data, clear_buffer, (int)data_sz);
    data = clear_buffer;
  }

  // A maximum of 6 bits are needed to read the frame marker, profile and
  // show_existing_frame.
  if (data_sz < 1) return VPX_CODEC_UNSUP_BITSTREAM;

  {
    int show_frame;
    int error_resilient;
    vpx_read_bit_buffer rb = new vpx_read_bit_buffer { bit_buffer = data, bit_buffer_end = data+data_sz, bit_offset = 0, error_handler_data = null, error_handler = null };
    int frame_marker = vpx_rb_read_literal(&rb, 2);
    BITSTREAM_PROFILE profile = vp9_read_profile(&rb);

    if (frame_marker != VP9_FRAME_MARKER) return VPX_CODEC_UNSUP_BITSTREAM;

    if (profile >= MAX_PROFILES) return VPX_CODEC_UNSUP_BITSTREAM;

    if ((vpx_rb_read_bit(&rb)) != 0) {  // show an existing frame
      // If profile is > 2 and show_existing_frame is true, then at least 1 more
      // byte (6+3=9 bits) is needed.
      if (profile > 2 && data_sz < 2) return VPX_CODEC_UNSUP_BITSTREAM;
      vpx_rb_read_literal(&rb, 3);  // Frame buffer to show.
      return VPX_CODEC_OK;
    }

    // For the rest of the function, a maximum of 9 more bytes are needed
    // (computed by taking the maximum possible bits needed in each case). Note
    // that this has to be updated if we read any more bits in this function.
    if (data_sz < 10) return VPX_CODEC_UNSUP_BITSTREAM;

    si->is_kf = (uint)(((vpx_rb_read_bit(&rb)) == 0) ? 1 : 0);
    show_frame = vpx_rb_read_bit(&rb);
    error_resilient = vpx_rb_read_bit(&rb);

    if ((si->is_kf) != 0) {
      if ((vp9_read_sync_code(&rb)) == 0) return VPX_CODEC_UNSUP_BITSTREAM;

      if ((parse_bitdepth_colorspace_sampling(profile, &rb)) == 0)
        return VPX_CODEC_UNSUP_BITSTREAM;
      vp9_read_frame_size(&rb, (int *)&si->w, (int *)&si->h);
    } else {
      intra_only_flag = show_frame != 0 ? 0 : vpx_rb_read_bit(&rb);

      rb.bit_offset += (nuint)(error_resilient != 0 ? 0 : 2);  // reset_frame_context

      if (intra_only_flag != 0) {
        if ((vp9_read_sync_code(&rb)) == 0) return VPX_CODEC_UNSUP_BITSTREAM;
        if (profile > PROFILE_0) {
          if ((parse_bitdepth_colorspace_sampling(profile, &rb)) == 0)
            return VPX_CODEC_UNSUP_BITSTREAM;
          // The colorspace info may cause vp9_read_frame_size() to need 11
          // bytes.
          if (data_sz < 11) return VPX_CODEC_UNSUP_BITSTREAM;
        }
        rb.bit_offset += REF_FRAMES;  // refresh_frame_flags
        vp9_read_frame_size(&rb, (int *)&si->w, (int *)&si->h);
      }
    }
  }
  if (is_intra_only != null) *is_intra_only = intra_only_flag;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t decoder_peek_si(uint8_t* data, uint data_sz, vpx_codec_stream_info_t* si)
    {
  return decoder_peek_si_internal(data, data_sz, si, null, null, null);
}

    private static vpx_codec_err_t decoder_get_si(vp9_dx_alg_priv* ctx, vpx_codec_stream_info_t* si)
    {
  size_t sz = (nuint)((si->sz >= sizeof(vp9_stream_info_t))
                        ? sizeof(vp9_stream_info_t)
                        : sizeof(vpx_codec_stream_info_t));
  memcpy(si, &ctx->si, sz);
  si->sz = (uint)sz;

  return VPX_CODEC_OK;
}

    private static void set_error_detail(vp9_dx_alg_priv* ctx, byte* error)
    {
  ctx->@base.err_detail = error;
}

    private static vpx_codec_err_t update_error_state(vp9_dx_alg_priv* ctx, vpx_internal_error_info* error)
    {
  if ((error->error_code) != 0)
    set_error_detail(ctx, (error->has_detail) != 0 ? error->detail : null);

  return error->error_code;
}

    private static vpx_codec_err_t init_buffer_callbacks(vp9_dx_alg_priv* ctx)
    {
  VP9_COMMON* cm = &ctx->pbi->common;
  BufferPool* pool = cm->buffer_pool;

  cm->new_fb_idx = INVALID_IDX;
  cm->byte_alignment = ctx->byte_alignment;
  cm->skip_loop_filter = ctx->skip_loop_filter;

  if (ctx->get_ext_fb_cb != null && ctx->release_ext_fb_cb != null) {
    pool->get_fb_cb = ctx->get_ext_fb_cb;
    pool->release_fb_cb = ctx->release_ext_fb_cb;
    pool->cb_priv = ctx->ext_priv;
  } else {
    pool->get_fb_cb = &vp9_get_frame_buffer;
    pool->release_fb_cb = &vp9_release_frame_buffer;

    if ((vp9_alloc_internal_frame_buffers(&pool->int_frame_buffers)) != 0) {
      vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR,
                         "Failed to initialize internal frame buffers");
      return VPX_CODEC_MEM_ERROR;
    }

    pool->cb_priv = &pool->int_frame_buffers;
  }

  return VPX_CODEC_OK;
}

    private static void set_default_ppflags(vp8_postproc_cfg_t* cfg)
    {
  cfg->post_proc_flag = VP8_DEBLOCK | VP8_DEMACROBLOCK;
  cfg->deblocking_level = 4;
  cfg->noise_level = 0;
}

    private static void set_ppflags(vp9_dx_alg_priv* ctx, vp9_ppflags_t* flags)
    {
  flags->post_proc_flag = ctx->postproc_cfg.post_proc_flag;

  flags->deblocking_level = ctx->postproc_cfg.deblocking_level;
  flags->noise_level = ctx->postproc_cfg.noise_level;
}

    private static vpx_codec_err_t init_decoder(vp9_dx_alg_priv* ctx)
    {
  vpx_codec_err_t res;
  ctx->last_show_frame = -1;
  ctx->need_resync = 1;
  ctx->flushed = 0;

  ctx->buffer_pool = (BufferPool *)vpx_calloc(1, sizeof(BufferPool));
  if (ctx->buffer_pool == null) return VPX_CODEC_MEM_ERROR;

  ctx->pbi = vp9_decoder_create(ctx->buffer_pool);
  if (ctx->pbi == null) {
    vpx_free(ctx->buffer_pool);
    ctx->buffer_pool = null;
    set_error_detail(ctx, cstr("Failed to allocate decoder"));
    return VPX_CODEC_MEM_ERROR;
  }
  ctx->pbi->max_threads = (int)(ctx->cfg.threads);
  ctx->pbi->inv_tile_order = ctx->invert_tile_order;

  // RANGE_CHECK(ctx, row_mt, 0, 1)
  if (!((ctx->row_mt == 0 || ctx->row_mt > 0) && ctx->row_mt <= 1)) {
    ctx->@base.err_detail = cstr("row_mt out of range [0..1]");
    return VPX_CODEC_INVALID_PARAM;
  }
  ctx->pbi->row_mt = ctx->row_mt;

  // RANGE_CHECK(ctx, lpf_opt, 0, 1)
  if (!((ctx->lpf_opt == 0 || ctx->lpf_opt > 0) && ctx->lpf_opt <= 1)) {
    ctx->@base.err_detail = cstr("lpf_opt out of range [0..1]");
    return VPX_CODEC_INVALID_PARAM;
  }
  ctx->pbi->lpf_mt_opt = ctx->lpf_opt;

  // If postprocessing was enabled by the application and a
  // configuration has not been provided, default it.
  if ((ctx->postproc_cfg_set) == 0 && (ctx->@base.init_flags & VPX_CODEC_USE_POSTPROC) != 0)
    set_default_ppflags(&ctx->postproc_cfg);

  res = init_buffer_callbacks(ctx);
  if (res != VPX_CODEC_OK) {
    vpx_free(ctx->buffer_pool);
    ctx->buffer_pool = null;
    vp9_decoder_remove(ctx->pbi);
    ctx->pbi = null;
  }
  return res;
}

    private static void check_resync(vp9_dx_alg_priv* ctx, VP9Decoder* pbi)
    {
  // Clear resync flag if the decoder got a key frame or intra only frame.
  if (ctx->need_resync == 1 && pbi->need_resync == 0 &&
      ((pbi->common.intra_only) != 0 || pbi->common.frame_type == KEY_FRAME))
    ctx->need_resync = 0;
}

    private static vpx_codec_err_t decode_one(vp9_dx_alg_priv* ctx, uint8_t** data, uint data_sz, void* user_priv)
    {
  // Determine the stream parameters. Note that we rely on peek_si to
  // validate that we have a buffer that does not wrap around the top
  // of the heap.
  if ((ctx->si.h) == 0) {
    int is_intra_only = 0;
    vpx_codec_err_t res = decoder_peek_si_internal(*data, data_sz, &ctx->si, &is_intra_only,
                                 ctx->decrypt_cb, ctx->decrypt_state);
    if (res != VPX_CODEC_OK) return res;

    if ((ctx->si.is_kf) == 0 && is_intra_only == 0) return VPX_CODEC_ERROR;
  }

  ctx->user_priv = user_priv;

  // Set these even if already initialized.  The caller may have changed the
  // decrypt config between frames.
  ctx->pbi->decrypt_cb = ctx->decrypt_cb;
  ctx->pbi->decrypt_state = ctx->decrypt_state;

  if ((vp9_receive_compressed_data(ctx->pbi, data_sz, data)) != 0) {
    ctx->pbi->cur_buf->buf.corrupted = 1;
    ctx->pbi->need_resync = 1;
    ctx->need_resync = 1;
    return update_error_state(ctx, &ctx->pbi->common.error);
  }

  check_resync(ctx, ctx->pbi);

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t decoder_decode(vp9_dx_alg_priv* ctx, uint8_t* data, uint data_sz, void* user_priv)
    {
  uint8_t* data_start = data;
  vpx_codec_err_t res;
  uint32_t* frame_sizes = stackalloc uint32_t[8];
  int frame_count;

  if (data == null && data_sz == 0) {
    ctx->flushed = 1;
    return VPX_CODEC_OK;
  }

  // Reset flushed when receiving a valid frame.
  ctx->flushed = 0;

  // Initialize the decoder on the first frame.
  if (ctx->pbi == null) {
    res = init_decoder(ctx);
    if (res != VPX_CODEC_OK) return res;
  }

  res = vp9_parse_superframe_index(data, data_sz, frame_sizes, &frame_count,
                                   ctx->decrypt_cb, ctx->decrypt_state);
  if (res != VPX_CODEC_OK) return res;

  if ((ctx->svc_decoding) != 0 && ctx->svc_spatial_layer < frame_count - 1)
    frame_count = ctx->svc_spatial_layer + 1;

  // Decode in serial mode.
  if (frame_count > 0) {
    uint8_t* data_end = data + data_sz;
    int i;

    for (i = 0; i < frame_count; ++i) {
      uint8_t* data_start_copy = data_start;
      uint32_t frame_size = frame_sizes[i];
      if (data_start < data || frame_size > (uint32_t)(data_end - data_start)) {
        set_error_detail(ctx, cstr("Invalid frame size in index"));
        return VPX_CODEC_CORRUPT_FRAME;
      }

      res = decode_one(ctx, &data_start_copy, frame_size, user_priv);
      if (res != VPX_CODEC_OK) return res;

      data_start += frame_size;
    }
  } else {
    uint8_t* data_end = data + data_sz;
    while (data_start < data_end) {
      uint32_t frame_size = (uint32_t)(data_end - data_start);
      res = decode_one(ctx, &data_start, frame_size, user_priv);
      if (res != VPX_CODEC_OK) return res;

      // Account for suboptimal termination by the encoder.
      while (data_start < data_end) {
        uint8_t marker = read_marker(ctx->decrypt_cb, ctx->decrypt_state, data_start);
        if (marker != 0) break;
        ++data_start;
      }
    }
  }

  return res;
}

    private static vpx_image_t* decoder_get_frame(vp9_dx_alg_priv* ctx, vpx_codec_iter_t* iter)
    {
  vpx_image_t* img = null;

  // Legacy parameter carried over from VP8. Has no effect for VP9 since we
  // always return only 1 frame per decode call.
  _ = iter;

  if (ctx->pbi != null) {
    YV12_BUFFER_CONFIG sd;
    vp9_ppflags_t flags = new vp9_ppflags_t { post_proc_flag = 0, deblocking_level = 0, noise_level = 0 };
    if ((ctx->@base.init_flags & VPX_CODEC_USE_POSTPROC) != 0) set_ppflags(ctx, &flags);
    if (vp9_get_raw_frame(ctx->pbi, &sd, &flags) == 0) {
      VP9_COMMON* cm = &ctx->pbi->common;
      RefCntBuffer* frame_bufs = (RefCntBuffer*)&(cm->buffer_pool->frame_bufs);
      ctx->last_show_frame = ctx->pbi->common.new_fb_idx;
      if ((ctx->need_resync) != 0) return null;
      yuvconfig2image(&ctx->img, &sd, ctx->user_priv);
      ctx->img.fb_priv = frame_bufs[cm->new_fb_idx].raw_frame_buffer.priv;
      img = &ctx->img;
      return img;
    }
  }
  return null;
}

    private static vpx_codec_err_t decoder_set_fb_fn(vp9_dx_alg_priv* ctx, vpx_get_frame_buffer_cb_fn_t cb_get, vpx_release_frame_buffer_cb_fn_t cb_release, void* cb_priv)
    {
  if (cb_get == null || cb_release == null) {
    return VPX_CODEC_INVALID_PARAM;
  } else if (ctx->pbi == null) {
    // If the decoder has already been initialized, do not accept changes to
    // the frame buffer functions.
    ctx->get_ext_fb_cb = cb_get;
    ctx->release_ext_fb_cb = cb_release;
    ctx->ext_priv = cb_priv;
    return VPX_CODEC_OK;
  }

  return VPX_CODEC_ERROR;
}

    private static vpx_codec_err_t ctrl_set_reference(vp9_dx_alg_priv* ctx, va_list args)
    {
  vpx_ref_frame_t* data = ((vpx_ref_frame_t*)args);

  if (data != null) {
    vpx_ref_frame_t* frame = (vpx_ref_frame_t *)data;
    YV12_BUFFER_CONFIG sd;
    image2yuvconfig(&frame->img, &sd);
    return vp9_set_reference_dec(
        &ctx->pbi->common, ref_frame_to_vp9_reframe(frame->frame_type), &sd);
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t ctrl_copy_reference(vp9_dx_alg_priv* ctx, va_list args)
    {
  vpx_ref_frame_t* data = ((vpx_ref_frame_t*)args);

  if (data != null) {
    vpx_ref_frame_t* frame = (vpx_ref_frame_t *)data;
    YV12_BUFFER_CONFIG sd;
    image2yuvconfig(&frame->img, &sd);
    return vp9_copy_reference_dec(ctx->pbi, (VP9_REFFRAME)frame->frame_type,
                                  &sd);
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t ctrl_get_reference(vp9_dx_alg_priv* ctx, va_list args)
    {
  vp9_ref_frame_t* data = ((vp9_ref_frame_t*)args);

  if (data != null) {
    if ((ctx->pbi) != null) {
      int fb_idx = ctx->pbi->common.cur_show_frame_fb_idx;
      YV12_BUFFER_CONFIG* fb = get_buf_frame(&ctx->pbi->common, fb_idx);
      if (fb == null) return VPX_CODEC_ERROR;
      yuvconfig2image(&data->img, fb, null);
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_ERROR;
    }
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t ctrl_set_postproc(vp9_dx_alg_priv* ctx, va_list args)
    {
  _ = ctx;
  _ = args;
  return VPX_CODEC_INCAPABLE;
}

    private static vpx_codec_err_t ctrl_get_quantizer(vp9_dx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  if (arg == null || ctx->pbi == null) return VPX_CODEC_INVALID_PARAM;
  *arg = ctx->pbi->common.base_qindex;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_get_last_ref_updates(vp9_dx_alg_priv* ctx, va_list args)
    {
  int* update_info = ((int*)args);

  if (update_info != null) {
    if (ctx->pbi != null) {
      *update_info = ctx->pbi->refresh_frame_flags;
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_ERROR;
    }
  }

  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_get_frame_corrupted(vp9_dx_alg_priv* ctx, va_list args)
    {
  int* corrupted = ((int*)args);

  if (corrupted != null) {
    if (ctx->pbi != null) {
      RefCntBuffer* frame_bufs = (RefCntBuffer*)&(ctx->pbi->common.buffer_pool->frame_bufs);
      if (ctx->pbi->common.frame_to_show == null) return VPX_CODEC_ERROR;
      if (ctx->last_show_frame >= 0)
        *corrupted = frame_bufs[ctx->last_show_frame].buf.corrupted;
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_ERROR;
    }
  }

  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_get_frame_size(vp9_dx_alg_priv* ctx, va_list args)
    {
  int* frame_size = ((int*)args);

  if (frame_size != null) {
    if (ctx->pbi != null) {
      VP9_COMMON* cm = &ctx->pbi->common;
      frame_size[0] = cm->width;
      frame_size[1] = cm->height;
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_ERROR;
    }
  }

  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_get_render_size(vp9_dx_alg_priv* ctx, va_list args)
    {
  int* render_size = ((int*)args);

  if (render_size != null) {
    if (ctx->pbi != null) {
      VP9_COMMON* cm = &ctx->pbi->common;
      render_size[0] = cm->render_width;
      render_size[1] = cm->render_height;
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_ERROR;
    }
  }

  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_get_bit_depth(vp9_dx_alg_priv* ctx, va_list args)
    {
  uint* bit_depth = ((uint*)args);

  if (bit_depth != null) {
    if (ctx->pbi != null) {
      VP9_COMMON* cm = &ctx->pbi->common;
      *bit_depth = (uint)(cm->bit_depth);
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_ERROR;
    }
  }

  return VPX_CODEC_INVALID_PARAM;
}

    private static vpx_codec_err_t ctrl_set_invert_tile_order(vp9_dx_alg_priv* ctx, va_list args)
    {
  ctx->invert_tile_order = ((int)args);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_decryptor(vp9_dx_alg_priv* ctx, va_list args)
    {
  vpx_decrypt_init* init = ((vpx_decrypt_init*)args);
  ctx->decrypt_cb = init != null ? init->decrypt_cb : null;
  ctx->decrypt_state = init != null ? init->decrypt_state : null;
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_byte_alignment(vp9_dx_alg_priv* ctx, va_list args)
    {
  int legacy_byte_alignment = 0;
  int min_byte_alignment = 32;
  int max_byte_alignment = 1024;
  int byte_alignment = ((int)args);

  if (byte_alignment != legacy_byte_alignment &&
      (byte_alignment < min_byte_alignment ||
       byte_alignment > max_byte_alignment ||
       (byte_alignment & (byte_alignment - 1)) != 0))
    return VPX_CODEC_INVALID_PARAM;

  ctx->byte_alignment = byte_alignment;
  if (ctx->pbi != null) {
    ctx->pbi->common.byte_alignment = byte_alignment;
  }
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_skip_loop_filter(vp9_dx_alg_priv* ctx, va_list args)
    {
  ctx->skip_loop_filter = ((int)args);

  if (ctx->pbi != null) {
    ctx->pbi->common.skip_loop_filter = ctx->skip_loop_filter;
  }

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_spatial_layer_svc(vp9_dx_alg_priv* ctx, va_list args)
    {
  ctx->svc_decoding = 1;
  ctx->svc_spatial_layer = ((int)args);
  if (ctx->svc_spatial_layer < 0)
    return VPX_CODEC_INVALID_PARAM;
  else
    return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_set_row_mt(vp9_dx_alg_priv* ctx, va_list args)
    {
  ctx->row_mt = ((int)args);

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t ctrl_enable_lpf_opt(vp9_dx_alg_priv* ctx, va_list args)
    {
  ctx->lpf_opt = ((int)args);

  return VPX_CODEC_OK;
}

    // C casts these through the opaque vp9_dx_alg_priv; C# needs the
    // function pointer types converted explicitly.
    private static vpx_codec_control_fn_t ctrl(delegate*<vp9_dx_alg_priv*, va_list, vpx_codec_err_t> f) => (vpx_codec_control_fn_t)(void*)f;

    private static readonly vpx_codec_ctrl_fn_map_t* decoder_ctrl_maps = make_decoder_ctrl_maps();

    private static vpx_codec_ctrl_fn_map_t* make_decoder_ctrl_maps()
    {
        vpx_codec_ctrl_fn_map_t* m = Tab.Zeroed<vpx_codec_ctrl_fn_map_t>(19);
        int i = 0;
        m[i].ctrl_id = VP8_COPY_REFERENCE; m[i++].fn = ctrl(&ctrl_copy_reference);

        // Setters
        m[i].ctrl_id = VP8_SET_REFERENCE; m[i++].fn = ctrl(&ctrl_set_reference);
        m[i].ctrl_id = VP8_SET_POSTPROC; m[i++].fn = ctrl(&ctrl_set_postproc);
        m[i].ctrl_id = VP9_INVERT_TILE_DECODE_ORDER; m[i++].fn = ctrl(&ctrl_set_invert_tile_order);
        m[i].ctrl_id = VPXD_SET_DECRYPTOR; m[i++].fn = ctrl(&ctrl_set_decryptor);
        m[i].ctrl_id = VP9_SET_BYTE_ALIGNMENT; m[i++].fn = ctrl(&ctrl_set_byte_alignment);
        m[i].ctrl_id = VP9_SET_SKIP_LOOP_FILTER; m[i++].fn = ctrl(&ctrl_set_skip_loop_filter);
        m[i].ctrl_id = VP9_DECODE_SVC_SPATIAL_LAYER; m[i++].fn = ctrl(&ctrl_set_spatial_layer_svc);
        m[i].ctrl_id = VP9D_SET_ROW_MT; m[i++].fn = ctrl(&ctrl_set_row_mt);
        m[i].ctrl_id = VP9D_SET_LOOP_FILTER_OPT; m[i++].fn = ctrl(&ctrl_enable_lpf_opt);

        // Getters
        m[i].ctrl_id = VPXD_GET_LAST_QUANTIZER; m[i++].fn = ctrl(&ctrl_get_quantizer);
        m[i].ctrl_id = VP8D_GET_LAST_REF_UPDATES; m[i++].fn = ctrl(&ctrl_get_last_ref_updates);
        m[i].ctrl_id = VP8D_GET_FRAME_CORRUPTED; m[i++].fn = ctrl(&ctrl_get_frame_corrupted);
        m[i].ctrl_id = VP9_GET_REFERENCE; m[i++].fn = ctrl(&ctrl_get_reference);
        m[i].ctrl_id = VP9D_GET_DISPLAY_SIZE; m[i++].fn = ctrl(&ctrl_get_render_size);
        m[i].ctrl_id = VP9D_GET_BIT_DEPTH; m[i++].fn = ctrl(&ctrl_get_bit_depth);
        m[i].ctrl_id = VP9D_GET_FRAME_SIZE; m[i++].fn = ctrl(&ctrl_get_frame_size);

        m[i].ctrl_id = -1; m[i].fn = null;
        return m;
    }

    internal static readonly vpx_codec_iface_t* vpx_codec_vp9_dx_algo = make_vp9_dx_iface();

    internal static vpx_codec_iface_t* vpx_codec_vp9_dx() { return vpx_codec_vp9_dx_algo; }

    private static vpx_codec_iface_t* make_vp9_dx_iface()
    {
        vpx_codec_iface_t* iface = Tab.Zeroed<vpx_codec_iface_t>(1);
        iface->name = Tab.Str("WebM Project VP9 Decoder");
        iface->abi_version = VPX_CODEC_INTERNAL_ABI_VERSION;
        iface->caps = VPX_CODEC_CAP_DECODER | VPX_CODEC_CAP_EXTERNAL_FRAME_BUFFER;   // VP9_CAP_POSTPROC is 0
        iface->init = &decoder_init;
        iface->destroy = (vpx_codec_destroy_fn_t)(void*)(delegate*<vp9_dx_alg_priv*, vpx_codec_err_t>)&decoder_destroy;
        iface->ctrl_maps = decoder_ctrl_maps;
        iface->dec.peek_si = &decoder_peek_si;
        iface->dec.get_si = (vpx_codec_get_si_fn_t)(void*)(delegate*<vp9_dx_alg_priv*, vpx_codec_stream_info_t*, vpx_codec_err_t>)&decoder_get_si;
        iface->dec.decode = (vpx_codec_decode_fn_t)(void*)(delegate*<vp9_dx_alg_priv*, uint8_t*, uint, void*, vpx_codec_err_t>)&decoder_decode;
        iface->dec.get_frame = (vpx_codec_get_frame_fn_t)(void*)(delegate*<vp9_dx_alg_priv*, vpx_codec_iter_t*, vpx_image_t*>)&decoder_get_frame;
        iface->dec.set_fb_fn = (vpx_codec_set_fb_fn_t)(void*)(delegate*<vp9_dx_alg_priv*, vpx_get_frame_buffer_cb_fn_t, vpx_release_frame_buffer_cb_fn_t, void*, vpx_codec_err_t>)&decoder_set_fb_fn;
        // no encoder entries (C: 0 and NULLs)
        return iface;
    }
}

// C: struct vpx_codec_alg_priv (each codec interface defines its own).
internal unsafe struct vp9_dx_alg_priv
{
    public vpx_codec_priv_t @base;
    public vpx_codec_dec_cfg_t cfg;
    public vp9_stream_info_t si;
    public VP9Decoder* pbi;
    public void* user_priv;
    public int postproc_cfg_set;
    public vp8_postproc_cfg_t postproc_cfg;
    public vpx_decrypt_cb decrypt_cb;
    public void* decrypt_state;
    public vpx_image_t img;
    public int img_avail;
    public int flushed;
    public int invert_tile_order;
    public int last_show_frame;
    public int byte_alignment;
    public int skip_loop_filter;
    public int need_resync;
    public BufferPool* buffer_pool;
    public void* ext_priv;
    public vpx_get_frame_buffer_cb_fn_t get_ext_fb_cb;
    public vpx_release_frame_buffer_cb_fn_t release_ext_fb_cb;
    public int svc_decoding;
    public int svc_spatial_layer;
    public int row_mt;
    public int lpf_opt;
}
