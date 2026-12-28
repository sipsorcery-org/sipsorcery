//-----------------------------------------------------------------------------
// Filename: vp8_dx_iface.cs
//
// Description: Port of:
//  - vp8/vp8_dx_iface.c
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

internal static unsafe partial class vp8_dx_iface
{
    // ---- vp8_dx_iface.c ----

    /* Structures for handling memory allocations */
    // enum mem_seg_id_t
    internal const int VP8_SEG_ALG_PRIV = 256;
    internal const int VP8_SEG_MAX = 257;


    private static int vp8_init_ctx(vpx_codec_ctx_t* ctx)
    {
  vp8_dx_alg_priv* priv = (vp8_dx_alg_priv *)vpx_calloc(1, sizeof(vp8_dx_alg_priv));
  if (priv == null) return 1;

  ctx->priv = (vpx_codec_priv_t *)priv;
  ctx->priv->init_flags = ctx->init_flags;

  priv->si.sz = (uint)(sizeof(vp8_stream_info_t));
  priv->decrypt_cb = null;
  priv->decrypt_state = null;

  if ((ctx->config.dec) != null) {
    /* Update the reference to the config structure to an internal copy. */
    priv->cfg = *ctx->config.dec;
    ctx->config.dec = &priv->cfg;
  }

  return 0;
}

    private static vpx_codec_err_t vp8_init(vpx_codec_ctx_t* ctx, vpx_codec_priv_enc_mr_cfg_t* data)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;
  _ = data;

  vp8_rtcd();
  vpx_dsp_rtcd();
  vpx_scale_rtcd();

  /* This function only allocates space for the vp8_dx_alg_priv
   * structure. More memory may be required at the time the stream
   * information becomes known.
   */
  if ((ctx->priv) == null) {
    vp8_dx_alg_priv* priv;

    if ((vp8_init_ctx(ctx)) != 0) return VPX_CODEC_MEM_ERROR;

    priv = (vp8_dx_alg_priv *)ctx->priv;

    /* initialize number of fragments to zero */
    priv->fragments.count = 0;
    /* is input fragments enabled? */
    priv->fragments.enabled =
        (priv->@base.init_flags & VPX_CODEC_USE_INPUT_FRAGMENTS);

    /*post processing level initialized to do nothing */
  }

  return res;
}

    private static vpx_codec_err_t vp8_destroy(vp8_dx_alg_priv* ctx)
    {
  vp8_remove_decoder_instances(&ctx->yv12_frame_buffers);

  vpx_free(ctx);

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t vp8_peek_si_internal(uint8_t* data, uint data_sz, vpx_codec_stream_info_t* si, vpx_decrypt_cb decrypt_cb, void* decrypt_state)
    {
  vpx_codec_err_t res = VPX_CODEC_OK;

  Debug.Assert(data != null);

  if (data + data_sz <= data) {
    res = VPX_CODEC_INVALID_PARAM;
  } else {
    /* Parse uncompresssed part of key frame header.
     * 3 bytes:- including version, frame type and an offset
     * 3 bytes:- sync code (0x9d, 0x01, 0x2a)
     * 4 bytes:- including image width and height in the lowest 14 bits
     *           of each 2-byte value.
     */
    uint8_t* clear_buffer = stackalloc uint8_t[10];
    uint8_t* clear = data;
    if (decrypt_cb != null) {
      int n = (int)(VPXMIN((10 * sizeof(uint8_t)), data_sz));
      decrypt_cb(decrypt_state, data, clear_buffer, n);
      clear = clear_buffer;
    }
    si->is_kf = 0;

    if (data_sz >= 10 && ((clear[0] & 0x01) == 0)) { /* I-Frame */
      si->is_kf = 1;

      /* vet via sync code */
      if (clear[3] != 0x9d || clear[4] != 0x01 || clear[5] != 0x2a) {
        return VPX_CODEC_UNSUP_BITSTREAM;
      }

      si->w = (uint)((clear[6] | (clear[7] << 8)) & 0x3fff);
      si->h = (uint)((clear[8] | (clear[9] << 8)) & 0x3fff);

      /*printf("w=%d, h=%d\n", si->w, si->h);*/
      if (!(((si->h) != 0) && ((si->w) != 0))) {
        si->w = si->h = 0;
        res = VPX_CODEC_CORRUPT_FRAME;
      }
    } else {
      res = VPX_CODEC_UNSUP_BITSTREAM;
    }
  }

  return res;
}

    private static vpx_codec_err_t vp8_peek_si(uint8_t* data, uint data_sz, vpx_codec_stream_info_t* si)
    {
  return vp8_peek_si_internal(data, data_sz, si, null, null);
}

    private static vpx_codec_err_t vp8_get_si(vp8_dx_alg_priv* ctx, vpx_codec_stream_info_t* si)
    {
  uint sz;

  if (si->sz >= sizeof(vp8_stream_info_t)) {
    sz = (uint)(sizeof(vp8_stream_info_t));
  } else {
    sz = (uint)(sizeof(vpx_codec_stream_info_t));
  }

  memcpy(si, &ctx->si, sz);
  si->sz = sz;

  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t update_error_state(vp8_dx_alg_priv* ctx, vpx_internal_error_info* error)
    {
  vpx_codec_err_t res;

  if ((res = error->error_code) != 0) {
    ctx->@base.err_detail = ((error->has_detail) != 0) ? error->detail : null;
  }

  return res;
}

    private static void yuvconfig2image(vpx_image_t* img, YV12_BUFFER_CONFIG* yv12, void* user_priv)
    {
  /** vpx_img_wrap() doesn't allow specifying independent strides for
   * the Y, U, and V planes, nor other alignment adjustments that
   * might be representable by a YV12_BUFFER_CONFIG, so we just
   * initialize all the fields.*/
  img->fmt = VPX_IMG_FMT_I420;
  img->w = (uint)(yv12->y_stride);
  img->h = (uint)((yv12->y_height + 2 * VP8BORDERINPIXELS + 15) & ~15);
  img->d_w = img->r_w = (uint)(yv12->y_width);
  img->d_h = img->r_h = (uint)(yv12->y_height);
  img->x_chroma_shift = 1;
  img->y_chroma_shift = 1;
  img->planes[VPX_PLANE_Y] = yv12->y_buffer;
  img->planes[VPX_PLANE_U] = yv12->u_buffer;
  img->planes[VPX_PLANE_V] = yv12->v_buffer;
  img->planes[VPX_PLANE_ALPHA] = null;
  img->stride[VPX_PLANE_Y] = yv12->y_stride;
  img->stride[VPX_PLANE_U] = yv12->uv_stride;
  img->stride[VPX_PLANE_V] = yv12->uv_stride;
  img->stride[VPX_PLANE_ALPHA] = yv12->y_stride;
  img->bit_depth = 8;
  img->bps = 12;
  img->user_priv = user_priv;
  img->img_data = yv12->buffer_alloc;
  img->img_data_owner = 0;
  img->self_allocd = 0;
}

    private static int update_fragments(vp8_dx_alg_priv* ctx, uint8_t* data, uint data_sz, vpx_codec_err_t* res)
    {
  *res = VPX_CODEC_OK;

  if (ctx->fragments.count == 0) {
    /* New frame, reset fragment pointers and sizes */
    memset((void *)&(ctx->fragments.ptrs), 0, (9 * sizeof(byte*)));
    memset(ctx->fragments.sizes, 0, (9 * sizeof(uint)));
  }
  if (((ctx->fragments.enabled) != 0) && !(data == null && data_sz == 0)) {
    /* Store a pointer to this fragment and return. We haven't
     * received the complete frame yet, so we will wait with decoding.
     */
    if (ctx->fragments.count >= MAX_PARTITIONS) {
      ctx->fragments.count = 0;
      *res = VPX_CODEC_INVALID_PARAM;
      return -1;
    }
    ctx->fragments.ptrs[(int)(ctx->fragments.count)] = data;
    ctx->fragments.sizes[ctx->fragments.count] = data_sz;
    ctx->fragments.count++;
    return 0;
  }

  if (((ctx->fragments.enabled) == 0) && (data == null && data_sz == 0)) {
    return 0;
  }

  if ((ctx->fragments.enabled) == 0) {
    ctx->fragments.ptrs[0] = data;
    ctx->fragments.sizes[0] = data_sz;
    ctx->fragments.count = 1;
  }

  return 1;
}

    private static vpx_codec_err_t vp8_decode(vp8_dx_alg_priv* ctx, uint8_t* data, uint data_sz, void* user_priv)
    {
  vpx_codec_err_t res;
  uint resolution_change = 0;
  uint w; uint h;

  if (((ctx->fragments.enabled) == 0) && (data == null && data_sz == 0)) {
    return 0;
  }

  /* Update the input fragment data */
  if (update_fragments(ctx, data, data_sz, &res) <= 0) return res;

  /* Determine the stream parameters. Note that we rely on peek_si to
   * validate that we have a buffer that does not wrap around the top
   * of the heap.
   */
  w = ctx->si.w;
  h = ctx->si.h;

  res = vp8_peek_si_internal(ctx->fragments.ptrs[0], ctx->fragments.sizes[0],
                             &ctx->si, ctx->decrypt_cb, ctx->decrypt_state);

  if ((res == VPX_CODEC_UNSUP_BITSTREAM) && ((ctx->si.is_kf) == 0)) {
    /* the peek function returns an error for non keyframes, however for
     * this case, it is not an error */
    res = VPX_CODEC_OK;
  }

  if (((ctx->decoder_init) == 0) && ((ctx->si.is_kf) == 0)) res = VPX_CODEC_UNSUP_BITSTREAM;
  if ((res == 0) && ((ctx->decoder_init) != 0) && w == 0 && h == 0 && ctx->si.h == 0 &&
      ctx->si.w == 0) {
    VP8D_COMP* pbi = ctx->yv12_frame_buffers.pbi[0];
    Debug.Assert(pbi != null);
    Debug.Assert((pbi->common.error.setjmp) == 0);
    res = VPX_CODEC_CORRUPT_FRAME;
    vpx_internal_error(&pbi->common.error, res,
                       "Keyframe / intra-only frame required to reset decoder state");
  }

  if ((ctx->si.h != h) || (ctx->si.w != w)) resolution_change = 1;

  /* Initialize the decoder instance on the first frame*/
  if ((res == 0) && ((ctx->decoder_init) == 0)) {
    VP8D_CONFIG oxcf;

    oxcf.Width = (int)(ctx->si.w);
    oxcf.Height = (int)(ctx->si.h);
    oxcf.Version = 9;
    oxcf.postprocess = 0;
    oxcf.max_threads = (int)(ctx->cfg.threads);
    oxcf.error_concealment =
        (ctx->@base.init_flags & VPX_CODEC_USE_ERROR_CONCEALMENT);

    /* If postprocessing was enabled by the application and a
     * configuration has not been provided, default it.
     */
    if (((ctx->postproc_cfg_set) == 0) &&
        ((ctx->@base.init_flags & VPX_CODEC_USE_POSTPROC) != 0)) {
      ctx->postproc_cfg.post_proc_flag =
          VP8_DEBLOCK | VP8_DEMACROBLOCK | VP8_MFQE;
      ctx->postproc_cfg.deblocking_level = 4;
      ctx->postproc_cfg.noise_level = 0;
    }

    res = vp8_create_decoder_instances(&ctx->yv12_frame_buffers, &oxcf);
    if (res == VPX_CODEC_OK) {
      ctx->decoder_init = 1;
    } else {
      /* on failure clear the cached resolution to ensure a full
       * reallocation is attempted on resync. */
      ctx->si.w = 0;
      ctx->si.h = 0;
    }
  }

  /* Set these even if already initialized.  The caller may have changed the
   * decrypt config between frames.
   */
  if ((ctx->decoder_init) != 0) {
    ctx->yv12_frame_buffers.pbi[0]->decrypt_cb = ctx->decrypt_cb;
    ctx->yv12_frame_buffers.pbi[0]->decrypt_state = ctx->decrypt_state;
  }

  if (res == 0) {
    VP8D_COMP* pbi = ctx->yv12_frame_buffers.pbi[0];
    VP8_COMMON* pc = &pbi->common;
    if (resolution_change != 0) {
      MACROBLOCKD* xd = &pbi->mb;
      pc->Width = (int)(ctx->si.w);
      pc->Height = (int)(ctx->si.h);
      {
        try
        {

        pbi->common.error.setjmp = 1;

        if (pc->Width <= 0) {
          pc->Width = (int)w;
          vpx_internal_error(&pc->error, VPX_CODEC_CORRUPT_FRAME,
                             "Invalid frame width");
        }

        if (pc->Height <= 0) {
          pc->Height = (int)h;
          vpx_internal_error(&pc->error, VPX_CODEC_CORRUPT_FRAME,
                             "Invalid frame height");
        }

        if ((vp8_alloc_frame_buffers(pc, pc->Width, pc->Height)) != 0) {
          vpx_internal_error(&pc->error, VPX_CODEC_MEM_ERROR,
                             "Failed to allocate frame buffers");
        }

        xd->pre = pc->yv12_fb[pc->lst_fb_idx];
        xd->dst = pc->yv12_fb[pc->new_fb_idx];

        vp8_build_block_doffsets(&pbi->mb);

/* allocate memory for last frame MODE_INFO array */
        }
        catch (VpxInternalError e) when (e.Info == &pbi->common.error)
        {
          pbi->common.error.setjmp = 0;
          /* on failure clear the cached resolution to ensure a full
           * reallocation is attempted on resync. */
          ctx->si.w = 0;
          ctx->si.h = 0;
          ;
          /* same return value as used in vp8dx_receive_compressed_data */
          return -1;
        }
}

      pbi->common.error.setjmp = 0;

      /* required to get past the first get_free_fb() call */
      pbi->common.fb_idx_ref_cnt[0] = 0;
    }

    try
    {

    pbi->common.error.setjmp = 1;

    /* update the pbi fragment data */
    pbi->fragments = ctx->fragments;
    ctx->user_priv = user_priv;
    if ((vp8dx_receive_compressed_data(pbi)) != 0) {
      res = update_error_state(ctx, &pbi->common.error);
    }

    /* get ready for the next series of fragments */
    ctx->fragments.count = 0;
    pbi->common.error.setjmp = 0;
    }
    catch (VpxInternalError e) when (e.Info == &pbi->common.error)
    {
      ;
      /* We do not know if the missing frame(s) was supposed to update
       * any of the reference buffers, but we act conservative and
       * mark only the last buffer as corrupted.
       */
      pc->yv12_fb[pc->lst_fb_idx].corrupted = 1;

      if (pc->fb_idx_ref_cnt[pc->new_fb_idx] > 0) {
        pc->fb_idx_ref_cnt[pc->new_fb_idx]--;
      }
      pbi->common.error.setjmp = 0;
      res = update_error_state(ctx, &pbi->common.error);
      return res;
    }
}

  return res;
}

    private static vpx_image_t* vp8_get_frame(vp8_dx_alg_priv* ctx, vpx_codec_iter_t* iter)
    {
  vpx_image_t* img = null;

  /* iter acts as a flip flop, so an image is only returned on the first
   * call to get_frame.
   */
  if (((*iter) == null) && ((ctx->yv12_frame_buffers.pbi[0]) != null)) {
    YV12_BUFFER_CONFIG sd;
    vp8_ppflags_t flags;
    memset(&flags, 0, sizeof(vp8_ppflags_t));

    if ((ctx->@base.init_flags & VPX_CODEC_USE_POSTPROC) != 0) {
      flags.post_proc_flag = ctx->postproc_cfg.post_proc_flag;
      flags.deblocking_level = ctx->postproc_cfg.deblocking_level;
      flags.noise_level = ctx->postproc_cfg.noise_level;
    }

    if (0 == vp8dx_get_raw_frame(ctx->yv12_frame_buffers.pbi[0], &sd, &flags)) {
      yuvconfig2image(&ctx->img, &sd, ctx->user_priv);

      img = &ctx->img;
      *iter = img;
    }
  }

  return img;
}

    private static vpx_codec_err_t image2yuvconfig(vpx_image_t* img, YV12_BUFFER_CONFIG* yv12)
    {
  int y_w = (int)(img->d_w);
  int y_h = (int)(img->d_h);
  int uv_w = (int)((img->d_w + 1) / 2);
  int uv_h = (int)((img->d_h + 1) / 2);
  vpx_codec_err_t res = VPX_CODEC_OK;
  yv12->y_buffer = img->planes[VPX_PLANE_Y];
  yv12->u_buffer = img->planes[VPX_PLANE_U];
  yv12->v_buffer = img->planes[VPX_PLANE_V];

  yv12->y_crop_width = y_w;
  yv12->y_crop_height = y_h;
  yv12->y_width = y_w;
  yv12->y_height = y_h;
  yv12->uv_crop_width = uv_w;
  yv12->uv_crop_height = uv_h;
  yv12->uv_width = uv_w;
  yv12->uv_height = uv_h;

  yv12->y_stride = img->stride[VPX_PLANE_Y];
  yv12->uv_stride = img->stride[VPX_PLANE_U];

  yv12->border = (int)((img->stride[VPX_PLANE_Y] - img->d_w) / 2);
  return res;
}

    private static vpx_codec_err_t vp8_set_reference(vp8_dx_alg_priv* ctx, va_list args)
    {
  vpx_ref_frame_t* data = ((vpx_ref_frame_t*)args);

  if (data != null) {
    vpx_ref_frame_t* frame = (vpx_ref_frame_t *)data;
    YV12_BUFFER_CONFIG sd;

    image2yuvconfig(&frame->img, &sd);

    return vp8dx_set_reference(ctx->yv12_frame_buffers.pbi[0],
                               frame->frame_type, &sd);
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8_get_reference(vp8_dx_alg_priv* ctx, va_list args)
    {
  vpx_ref_frame_t* data = ((vpx_ref_frame_t*)args);

  if (data != null) {
    vpx_ref_frame_t* frame = (vpx_ref_frame_t *)data;
    YV12_BUFFER_CONFIG sd;

    image2yuvconfig(&frame->img, &sd);

    return vp8dx_get_reference(ctx->yv12_frame_buffers.pbi[0],
                               frame->frame_type, &sd);
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8_get_quantizer(vp8_dx_alg_priv* ctx, va_list args)
    {
  int* arg = ((int*)args);
  VP8D_COMP* pbi = ctx->yv12_frame_buffers.pbi[0];
  if (arg == null) return VPX_CODEC_INVALID_PARAM;
  if (pbi == null) return VPX_CODEC_CORRUPT_FRAME;
  *arg = vp8dx_get_quantizer(pbi);
  return VPX_CODEC_OK;
}

    private static vpx_codec_err_t vp8_set_postproc(vp8_dx_alg_priv* ctx, va_list args)
    {
  _ = ctx;
  _ = args;
  return VPX_CODEC_INCAPABLE;
}

    private static vpx_codec_err_t vp8_get_last_ref_updates(vp8_dx_alg_priv* ctx, va_list args)
    {
  int* update_info = ((int*)args);

  if (update_info != null) {
    VP8D_COMP* pbi = (VP8D_COMP *)ctx->yv12_frame_buffers.pbi[0];
    if (pbi == null) return VPX_CODEC_CORRUPT_FRAME;

    *update_info = pbi->common.refresh_alt_ref_frame * (int)VP8_ALTR_FRAME +
                   pbi->common.refresh_golden_frame * (int)VP8_GOLD_FRAME +
                   pbi->common.refresh_last_frame * (int)VP8_LAST_FRAME;

    return VPX_CODEC_OK;
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8_get_last_ref_frame(vp8_dx_alg_priv* ctx, va_list args)
    {
  int* ref_info = ((int*)args);

  if (ref_info != null) {
    VP8D_COMP* pbi = (VP8D_COMP *)ctx->yv12_frame_buffers.pbi[0];
    if (pbi != null) {
      VP8_COMMON* oci = &pbi->common;
      *ref_info =
          (((vp8dx_references_buffer(oci, ALTREF_FRAME)) != 0) ? VP8_ALTR_FRAME : 0) |
          (((vp8dx_references_buffer(oci, GOLDEN_FRAME)) != 0) ? VP8_GOLD_FRAME : 0) |
          (((vp8dx_references_buffer(oci, LAST_FRAME)) != 0) ? VP8_LAST_FRAME : 0);
      return VPX_CODEC_OK;
    } else {
      return VPX_CODEC_CORRUPT_FRAME;
    }
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8_get_frame_corrupted(vp8_dx_alg_priv* ctx, va_list args)
    {
  int* corrupted = ((int*)args);
  VP8D_COMP* pbi = (VP8D_COMP *)ctx->yv12_frame_buffers.pbi[0];

  if ((corrupted != null) && (pbi != null)) {
    YV12_BUFFER_CONFIG* frame = pbi->common.frame_to_show;
    if (frame == null) return VPX_CODEC_ERROR;
    *corrupted = frame->corrupted;
    return VPX_CODEC_OK;
  } else {
    return VPX_CODEC_INVALID_PARAM;
  }
}

    private static vpx_codec_err_t vp8_set_decryptor(vp8_dx_alg_priv* ctx, va_list args)
    {
  vpx_decrypt_init* init = ((vpx_decrypt_init*)args);

  if (init != null) {
    ctx->decrypt_cb = init->decrypt_cb;
    ctx->decrypt_state = init->decrypt_state;
  } else {
    ctx->decrypt_cb = null;
    ctx->decrypt_state = null;
  }
  return VPX_CODEC_OK;
}

    private static readonly vpx_codec_ctrl_fn_map_t* vp8_ctf_maps = vp8_ctf_maps__init();

    private static vpx_codec_ctrl_fn_map_t* vp8_ctf_maps__init()
    {
        vpx_codec_ctrl_fn_map_t* p = Tab.Zeroed<vpx_codec_ctrl_fn_map_t>(9);
        p[0].ctrl_id = unchecked((int)(VP8_SET_REFERENCE));
        p[0].fn = ctrl(&vp8_set_reference);
        p[1].ctrl_id = unchecked((int)(VP8_COPY_REFERENCE));
        p[1].fn = ctrl(&vp8_get_reference);
        p[2].ctrl_id = unchecked((int)(VP8_SET_POSTPROC));
        p[2].fn = ctrl(&vp8_set_postproc);
        p[3].ctrl_id = unchecked((int)(VP8D_GET_LAST_REF_UPDATES));
        p[3].fn = ctrl(&vp8_get_last_ref_updates);
        p[4].ctrl_id = unchecked((int)(VP8D_GET_FRAME_CORRUPTED));
        p[4].fn = ctrl(&vp8_get_frame_corrupted);
        p[5].ctrl_id = unchecked((int)(VP8D_GET_LAST_REF_USED));
        p[5].fn = ctrl(&vp8_get_last_ref_frame);
        p[6].ctrl_id = unchecked((int)(VPXD_GET_LAST_QUANTIZER));
        p[6].fn = ctrl(&vp8_get_quantizer);
        p[7].ctrl_id = unchecked((int)(VPXD_SET_DECRYPTOR));
        p[7].fn = ctrl(&vp8_set_decryptor);
        p[8].ctrl_id = unchecked((int)(-1));
        p[8].fn = null;
        return p;
    }

    private static vpx_codec_control_fn_t ctrl(delegate*<vp8_dx_alg_priv*, va_list, vpx_codec_err_t> f) => (vpx_codec_control_fn_t)(void*)f;

    // In native memory, so its address can be given out.
    private static readonly vpx_codec_iface_t* vpx_codec_vp8_dx_algo = make_vpx_codec_vp8_dx();

    internal static vpx_codec_iface_t* vpx_codec_vp8_dx() { return vpx_codec_vp8_dx_algo; }

    // CODEC_INTERFACE(vpx_codec_vp8_dx) = { ... }
    private static vpx_codec_iface_t* make_vpx_codec_vp8_dx()
    {
        vpx_codec_iface_t* iface = Tab.Zeroed<vpx_codec_iface_t>(1);
        iface->name = cstr("WebM Project VP8 Decoder");
        iface->abi_version = VPX_CODEC_INTERNAL_ABI_VERSION;
        iface->caps = VPX_CODEC_CAP_DECODER | VPX_CODEC_CAP_INPUT_FRAGMENTS;
        iface->init = &vp8_init;
        iface->destroy = (vpx_codec_destroy_fn_t)(void*)(delegate*<vp8_dx_alg_priv*, vpx_codec_err_t>)&vp8_destroy;
        iface->ctrl_maps = vp8_ctf_maps;
        iface->dec.peek_si = &vp8_peek_si;
        iface->dec.get_si = (vpx_codec_get_si_fn_t)(void*)(delegate*<vp8_dx_alg_priv*, vpx_codec_stream_info_t*, vpx_codec_err_t>)&vp8_get_si;
        iface->dec.decode = (vpx_codec_decode_fn_t)(void*)(delegate*<vp8_dx_alg_priv*, uint8_t*, uint, void*, vpx_codec_err_t>)&vp8_decode;
        iface->dec.get_frame = (vpx_codec_get_frame_fn_t)(void*)(delegate*<vp8_dx_alg_priv*, vpx_codec_iter_t*, vpx_image_t*>)&vp8_get_frame;
        return iface;
    }
}

// C: struct vpx_codec_alg_priv (each codec interface defines its own).
internal unsafe struct vp8_dx_alg_priv
{
    public vpx_codec_priv_t @base;
    public vpx_codec_dec_cfg_t cfg;
    public vp8_stream_info_t si;
    public int decoder_init;
    public int postproc_cfg_set;
    public vp8_postproc_cfg_t postproc_cfg;
    public vpx_decrypt_cb decrypt_cb;
    public void* decrypt_state;
    public vpx_image_t img;
    public int img_setup;
    public frame_buffers yv12_frame_buffers;
    public void* user_priv;
    public FRAGMENT_DATA fragments;
}
