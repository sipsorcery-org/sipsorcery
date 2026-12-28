//-----------------------------------------------------------------------------
// Filename: cfl.cs
//
// Description: Port of:
//  - av1/common/cfl.h
//  - av1/common/cfl.c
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

internal static unsafe partial class cfl
{
    // ---- cfl.h ----

    // Can we use CfL for the current block?
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static CFL_ALLOWED_TYPE is_cfl_allowed(MACROBLOCKD* xd)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];
  BLOCK_SIZE bsize = mbmi->bsize;
  Debug.Assert(bsize < BLOCK_SIZES_ALL);
  if ((xd->lossless[mbmi->segment_id]) != 0) {
    // In lossless, CfL is available when the partition size is equal to the
    // transform size.
    int ssx = xd->plane[AOM_PLANE_U].subsampling_x;
    int ssy = xd->plane[AOM_PLANE_U].subsampling_y;
    int plane_bsize = get_plane_block_size(bsize, ssx, ssy);
    return (CFL_ALLOWED_TYPE)((plane_bsize == BLOCK_4X4) ? 1 : 0);
  }
  // Spec: CfL is available to luma partitions lesser than or equal to 32x32
  return (CFL_ALLOWED_TYPE)((block_size_wide[bsize] <= 32 &&
                            block_size_high[bsize] <= 32) ? 1 : 0);
}

    // Do we need to save the luma pixels from the current block,
    // for a possible future CfL prediction?
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static CFL_ALLOWED_TYPE store_cfl_required(AV1_COMMON* cm, MACROBLOCKD* xd)
    {
  MB_MODE_INFO* mbmi = xd->mi[0];

  if ((cm->seq_params->monochrome) != 0) return CFL_DISALLOWED;

  if (!xd->is_chroma_ref) {
    // For non-chroma-reference blocks, we should always store the luma pixels,
    // in case the corresponding chroma-reference block uses CfL.
    // Note that this can only happen for block sizes which are <8 on
    // their shortest side, as otherwise they would be chroma reference
    // blocks.
    return CFL_ALLOWED;
  }

  // If this block has chroma information, we know whether we're
  // actually going to perform a CfL prediction
  return (CFL_ALLOWED_TYPE)((((is_inter_block(mbmi)) == 0) &&
                            mbmi->uv_mode == UV_CFL_PRED) ? 1 : 0);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int get_scaled_luma_q0(int alpha_q3, int16_t pred_buf_q3)
    {
  int scaled_luma_q6 = alpha_q3 * pred_buf_q3;
  return ROUND_POWER_OF_TWO_SIGNED(scaled_luma_q6, 6);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static CFL_PRED_TYPE get_cfl_pred_type(int plane)
    {
  Debug.Assert(plane > 0);
  return (CFL_PRED_TYPE)(plane - 1);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void clear_cfl_dc_pred_cache_flags(CFL_CTX* cfl)
    {
  cfl->use_dc_pred_cache = false;
  cfl->dc_pred_is_cached[CFL_PRED_U] = false;
  cfl->dc_pred_is_cached[CFL_PRED_V] = false;
}

    // Allows the CFL_SUBSAMPLE function to switch types depending on the bitdepth.

    // Declare a size-specific wrapper for the size-generic function. The compiler
    // will inline the size generic function in here, the advantage is that the size
    // will be constant allowing for loop unrolling and other constant propagated
    // goodness.

    // Declare size-specific wrappers for all valid CfL sizes.

    // Declare an architecture-specific array of function pointers for size-specific
    // wrappers.

    // The RTCD script does not support passing in an array, so we wrap it in this
    // function.

    // Declare a size-specific wrapper for the size-generic function. The compiler
    // will inline the size generic function in here, the advantage is that the size
    // will be constant allowing for loop unrolling and other constant propagated
    // goodness.

    // Declare size-specific wrappers for all valid CfL sizes.

    // This wrapper exists because clang format does not like calling macros with
    // lowercase letters.

    // ---- cfl.c ----
    private static readonly nint* cfl_get_subtract_average_fn_c_sub_avg = Tab.Make<nint, nint>(   // fn table of cfl_subtract_average_fn
        (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_4x4_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_8x8_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_16x16_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_32x32_c)),
        0, (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_4x8_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_8x4_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_8x16_c)),
        (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_16x8_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_16x32_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_32x16_c)), 0,
        0, (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_4x16_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_16x4_c)), (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_8x32_c)),
        (nint)((cfl_subtract_average_fn)(&cfl_subtract_average_32x8_c)), 0, 0);
    private static readonly nint* cfl_get_predict_lbd_fn_c_pred = Tab.Make<nint, nint>(   // fn table of cfl_predict_lbd_fn
        (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_4x4_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_8x8_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_16x16_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_32x32_c)),
        0, (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_4x8_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_8x4_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_8x16_c)),
        (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_16x8_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_16x32_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_32x16_c)), 0,
        0, (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_4x16_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_16x4_c)), (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_8x32_c)),
        (nint)((cfl_predict_lbd_fn)(&cfl_predict_lbd_32x8_c)), 0, 0);
    private static readonly nint* cfl_get_luma_subsampling_420_lbd_c_subfn_420 = Tab.Make<nint, nint>(   // fn table of cfl_subsample_lbd_fn
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_4x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_8x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_16x16_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_32x32_c)),
        0, (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_4x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_8x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_8x16_c)),
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_16x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_16x32_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_32x16_c)), 0,
        0, (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_4x16_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_16x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_8x32_c)),
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_420_32x8_c)), 0, 0);
    private static readonly nint* cfl_get_luma_subsampling_422_lbd_c_subfn_422 = Tab.Make<nint, nint>(   // fn table of cfl_subsample_lbd_fn
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_4x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_8x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_16x16_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_32x32_c)),
        0, (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_4x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_8x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_8x16_c)),
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_16x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_16x32_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_32x16_c)), 0,
        0, (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_4x16_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_16x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_8x32_c)),
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_422_32x8_c)), 0, 0);
    private static readonly nint* cfl_get_luma_subsampling_444_lbd_c_subfn_444 = Tab.Make<nint, nint>(   // fn table of cfl_subsample_lbd_fn
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_4x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_8x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_16x16_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_32x32_c)),
        0, (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_4x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_8x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_8x16_c)),
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_16x8_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_16x32_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_32x16_c)), 0,
        0, (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_4x16_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_16x4_c)), (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_8x32_c)),
        (nint)((cfl_subsample_lbd_fn)(&cfl_subsample_lbd_444_32x8_c)), 0, 0);

    internal static void cfl_init(CFL_CTX* cfl, SequenceHeader* seq_params)
    {
  Debug.Assert(block_size_wide[CFL_MAX_BLOCK_SIZE] == CFL_BUF_LINE);
  Debug.Assert(block_size_high[CFL_MAX_BLOCK_SIZE] == CFL_BUF_LINE);

  memset(cfl->recon_buf_q3, 0, (1024 * sizeof(uint16_t)));
  memset(cfl->ac_buf_q3, 0, (1024 * sizeof(int16_t)));
  cfl->subsampling_x = seq_params->subsampling_x;
  cfl->subsampling_y = seq_params->subsampling_y;
  cfl->are_parameters_computed = 0;
  cfl->store_y = 0;
  // The DC_PRED cache is disabled by default and is only enabled in
  // cfl_rd_pick_alpha
  clear_cfl_dc_pred_cache_flags(cfl);
}

    internal static void cfl_store_dc_pred(MACROBLOCKD* xd, uint8_t* input, CFL_PRED_TYPE pred_plane, int width)
    {
  Debug.Assert(pred_plane < CFL_PRED_PLANES);
  Debug.Assert(width <= CFL_BUF_LINE);

  if ((is_cur_buf_hbd(xd)) != 0) {
    uint16_t* input_16 = CONVERT_TO_SHORTPTR(input);
    memcpy((void*)&(xd->cfl.dc_pred_cache[pred_plane]), input_16, (nuint)(width << 1));
    return;
  }

  memcpy((void*)&(xd->cfl.dc_pred_cache[pred_plane]), input, (nuint)width);
}

    private static void cfl_load_dc_pred_lbd(int16_t* dc_pred_cache, uint8_t* dst, int dst_stride, int width, int height)
    {
  // Load the cached 1D row into scalar registers once and broadcast across all
  // height rows to avoid repeated memory reads per row.
  switch (width) {
    case 4: {
      uint32_t v;
      memcpy(&v, dc_pred_cache, 4);
      for (int j = 0; j < height; j++) {
        memcpy(dst, &v, 4);
        dst += dst_stride;
      }
      return;
    }
    case 8: {
      uint64_t v;
      memcpy(&v, dc_pred_cache, 8);
      for (int j = 0; j < height; j++) {
        memcpy(dst, &v, 8);
        dst += dst_stride;
      }
      return;
    }
    case 16: {
      uint64_t v0; uint64_t v1;
      memcpy(&v0, ( uint8_t *)dc_pred_cache, 8);
      memcpy(&v1, ( uint8_t *)dc_pred_cache + 8, 8);
      for (int j = 0; j < height; j++) {
        memcpy(dst, &v0, 8);
        memcpy(dst + 8, &v1, 8);
        dst += dst_stride;
      }
      return;
    }
    case 32: {
      uint64_t v0; uint64_t v1; uint64_t v2; uint64_t v3;
      memcpy(&v0, ( uint8_t *)dc_pred_cache, 8);
      memcpy(&v1, ( uint8_t *)dc_pred_cache + 8, 8);
      memcpy(&v2, ( uint8_t *)dc_pred_cache + 16, 8);
      memcpy(&v3, ( uint8_t *)dc_pred_cache + 24, 8);
      for (int j = 0; j < height; j++) {
        memcpy(dst, &v0, 8);
        memcpy(dst + 8, &v1, 8);
        memcpy(dst + 16, &v2, 8);
        memcpy(dst + 24, &v3, 8);
        dst += dst_stride;
      }
      return;
    }
    default:
      for (int j = 0; j < height; j++) {
        memcpy(dst, dc_pred_cache, width);
        dst += dst_stride;
      }
      return;
  }
}

    private static void cfl_load_dc_pred_hbd(int16_t* dc_pred_cache, uint16_t* dst, int dst_stride, int width, int height)
    {
  // Load the cached 1D row into scalar registers once and broadcast across all
  // height rows to avoid repeated memory reads per row.
  switch (width) {
    case 4: {
      uint64_t v;
      memcpy(&v, dc_pred_cache, 8);
      for (int j = 0; j < height; j++) {
        memcpy(dst, &v, 8);
        dst += dst_stride;
      }
      return;
    }
    case 8: {
      uint64_t v0; uint64_t v1;
      memcpy(&v0, dc_pred_cache, 8);
      memcpy(&v1, dc_pred_cache + 4, 8);
      for (int j = 0; j < height; j++) {
        memcpy(dst, &v0, 8);
        memcpy(dst + 4, &v1, 8);
        dst += dst_stride;
      }
      return;
    }
    case 16: {
      uint64_t v0; uint64_t v1; uint64_t v2; uint64_t v3;
      memcpy(&v0, dc_pred_cache, 8);
      memcpy(&v1, dc_pred_cache + 4, 8);
      memcpy(&v2, dc_pred_cache + 8, 8);
      memcpy(&v3, dc_pred_cache + 12, 8);
      for (int j = 0; j < height; j++) {
        memcpy(dst, &v0, 8);
        memcpy(dst + 4, &v1, 8);
        memcpy(dst + 8, &v2, 8);
        memcpy(dst + 12, &v3, 8);
        dst += dst_stride;
      }
      return;
    }
    default: {
      size_t num_bytes = (nuint)(width << 1);
      for (int j = 0; j < height; j++) {
        memcpy(dst, dc_pred_cache, num_bytes);
        dst += dst_stride;
      }
      return;
    }
  }
}
    internal static void cfl_load_dc_pred(MACROBLOCKD* xd, uint8_t* dst, int dst_stride, TX_SIZE tx_size, CFL_PRED_TYPE pred_plane)
    {
  int width = tx_size_wide[tx_size];
  int height = tx_size_high[tx_size];
  Debug.Assert(pred_plane < CFL_PRED_PLANES);
  Debug.Assert(width <= CFL_BUF_LINE);
  Debug.Assert(height <= CFL_BUF_LINE);
  if ((is_cur_buf_hbd(xd)) != 0) {
    uint16_t* dst_16 = CONVERT_TO_SHORTPTR(dst);
    cfl_load_dc_pred_hbd((short*)&(xd->cfl.dc_pred_cache[pred_plane]), dst_16, dst_stride,
                         width, height);
    return;
  }
  cfl_load_dc_pred_lbd((short*)&(xd->cfl.dc_pred_cache[pred_plane]), dst, dst_stride,
                       width, height);
}

    // Due to frame boundary issues, it is possible that the total area covered by
    // chroma exceeds that of luma. When this happens, we fill the missing pixels by
    // repeating the last columns and/or rows.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void cfl_pad(CFL_CTX* cfl, int width, int height)
    {
  int diff_width = width - cfl->buf_width;
  int diff_height = height - cfl->buf_height;

  if (diff_width > 0) {
    int min_height = height - diff_height;
    uint16_t* recon_buf_q3 = cfl->recon_buf_q3 + (width - diff_width);
    for (int j = 0; j < min_height; j++) {
      uint16_t last_pixel = recon_buf_q3[-1];
      Debug.Assert(recon_buf_q3 + diff_width <= cfl->recon_buf_q3 + CFL_BUF_SQUARE);
      for (int i = 0; i < diff_width; i++) {
        recon_buf_q3[i] = last_pixel;
      }
      recon_buf_q3 += CFL_BUF_LINE;
    }
    cfl->buf_width = width;
  }
  if (diff_height > 0) {
    uint16_t* recon_buf_q3 = cfl->recon_buf_q3 + ((height - diff_height) * CFL_BUF_LINE);
    for (int j = 0; j < diff_height; j++) {
      uint16_t* last_row_q3 = recon_buf_q3 - CFL_BUF_LINE;
      Debug.Assert(recon_buf_q3 + width <= cfl->recon_buf_q3 + CFL_BUF_SQUARE);
      for (int i = 0; i < width; i++) {
        recon_buf_q3[i] = last_row_q3[i];
      }
      recon_buf_q3 += CFL_BUF_LINE;
    }
    cfl->buf_height = height;
  }
}

    private static void subtract_average_c(uint16_t* src, int16_t* dst, int width, int height, int round_offset, int num_pel_log2)
    {
  int sum = round_offset;
  uint16_t* recon = src;
  for (int j = 0; j < height; j++) {
    for (int i = 0; i < width; i++) {
      sum += recon[i];
    }
    recon += CFL_BUF_LINE;
  }
  int avg = sum >> num_pel_log2;
  for (int j = 0; j < height; j++) {
    for (int i = 0; i < width; i++) {
      dst[i] = (short)(src[i] - avg);
    }
    src += CFL_BUF_LINE;
    dst += CFL_BUF_LINE;
  }
}

    internal static void cfl_subtract_average_4x4_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  4,  4,  8,           
                             4);                                   
  }
    internal static void cfl_subtract_average_4x8_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  4,  8,  16,           
                             5);                                   
  }
    internal static void cfl_subtract_average_4x16_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  4,  16,  32,           
                             6);                                   
  }
    internal static void cfl_subtract_average_8x4_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  8,  4,  16,           
                             5);                                   
  }
    internal static void cfl_subtract_average_8x8_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  8,  8,  32,           
                             6);                                   
  }
    internal static void cfl_subtract_average_8x16_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  8,  16,  64,           
                             7);                                   
  }
    internal static void cfl_subtract_average_8x32_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  8,  32,  128,           
                             8);                                   
  }
    internal static void cfl_subtract_average_16x4_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  16,  4,  32,           
                             6);                                   
  }
    internal static void cfl_subtract_average_16x8_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  16,  8,  64,           
                             7);                                   
  }
    internal static void cfl_subtract_average_16x16_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  16,  16,  128,           
                             8);                                   
  }
    internal static void cfl_subtract_average_16x32_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  16,  32,  256,           
                             9);                                   
  }
    internal static void cfl_subtract_average_32x8_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  32,  8,  128,           
                             8);                                   
  }
    internal static void cfl_subtract_average_32x16_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  32,  16,  256,           
                             9);                                   
  }
    internal static void cfl_subtract_average_32x32_c(uint16_t* src, int16_t* dst)
    {      
    subtract_average_c(src, dst,  32,  32,  512,           
                             10);                                   
  }
    internal static cfl_subtract_average_fn cfl_get_subtract_average_fn_c(TX_SIZE tx_size)
    {                                                  
    /* static cfl_get_subtract_average_fn_c_sub_avg hoisted to cfl_get_subtract_average_fn_c_sub_avg */                                                                    
     
                     
    return ((cfl_subtract_average_fn)cfl_get_subtract_average_fn_c_sub_avg[tx_size % TX_SIZES_ALL]);                               
  }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int cfl_idx_to_alpha(uint8_t alpha_idx, int8_t joint_sign, CFL_PRED_TYPE pred_type)
    {
  int alpha_sign = (pred_type == CFL_PRED_U) ? (((joint_sign + 1) * 11) >> 5)
                                                   : ((joint_sign + 1) - CFL_SIGNS * (((joint_sign + 1) * 11) >> 5));
  if (alpha_sign == CFL_SIGN_ZERO) return 0;
  int abs_alpha_q3 = (pred_type == CFL_PRED_U) ? (alpha_idx >> CFL_ALPHABET_SIZE_LOG2) : (alpha_idx & (CFL_ALPHABET_SIZE - 1));
  return (alpha_sign == CFL_SIGN_POS) ? abs_alpha_q3 + 1 : -abs_alpha_q3 - 1;
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void cfl_predict_lbd_c(int16_t* ac_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3, int width, int height)
    {
  for (int j = 0; j < height; j++) {
    for (int i = 0; i < width; i++) {
      dst[i] = clip_pixel(get_scaled_luma_q0(alpha_q3, ac_buf_q3[i]) + dst[i]);
    }
    dst += dst_stride;
    ac_buf_q3 += CFL_BUF_LINE;
  }
}

    internal static void cfl_predict_lbd_4x4_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   4,      
                             4);                                            
  }
    internal static void cfl_predict_lbd_4x8_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   4,      
                             8);                                            
  }
    internal static void cfl_predict_lbd_4x16_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   4,      
                             16);                                            
  }
    internal static void cfl_predict_lbd_8x4_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   8,      
                             4);                                            
  }
    internal static void cfl_predict_lbd_8x8_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   8,      
                             8);                                            
  }
    internal static void cfl_predict_lbd_8x16_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   8,      
                             16);                                            
  }
    internal static void cfl_predict_lbd_8x32_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   8,      
                             32);                                            
  }
    internal static void cfl_predict_lbd_16x4_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   16,      
                             4);                                            
  }
    internal static void cfl_predict_lbd_16x8_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   16,      
                             8);                                            
  }
    internal static void cfl_predict_lbd_16x16_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   16,      
                             16);                                            
  }
    internal static void cfl_predict_lbd_16x32_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   16,      
                             32);                                            
  }
    internal static void cfl_predict_lbd_32x8_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   32,      
                             8);                                            
  }
    internal static void cfl_predict_lbd_32x16_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   32,      
                             16);                                            
  }
    internal static void cfl_predict_lbd_32x32_c(int16_t* pred_buf_q3, uint8_t* dst, int dst_stride, int alpha_q3)
    {                                                          
    cfl_predict_lbd_c(pred_buf_q3, dst, dst_stride, alpha_q3,   32,      
                             32);                                            
  }
    internal static cfl_predict_lbd_fn cfl_get_predict_lbd_fn_c(TX_SIZE tx_size)
    { 
    /* static cfl_get_predict_lbd_fn_c_pred hoisted to cfl_get_predict_lbd_fn_c_pred */                                                                      
       
                       
    return ((cfl_predict_lbd_fn)cfl_get_predict_lbd_fn_c_pred[tx_size % TX_SIZES_ALL]);                                    
  }

    private static void cfl_compute_parameters(MACROBLOCKD* xd, TX_SIZE tx_size)
    {
  CFL_CTX* cfl = &xd->cfl;
  // Do not call cfl_compute_parameters multiple time on the same values.
  Debug.Assert(cfl->are_parameters_computed == 0);

  cfl_pad(cfl, tx_size_wide[tx_size], tx_size_high[tx_size]);
  cfl_get_subtract_average_fn_c(tx_size)(cfl->recon_buf_q3, cfl->ac_buf_q3);
  cfl->are_parameters_computed = 1;
}

    internal static void av1_cfl_predict_block(MACROBLOCKD* xd, uint8_t* dst, int dst_stride, TX_SIZE tx_size, int plane)
    {
  CFL_CTX* cfl = &xd->cfl;
  MB_MODE_INFO* mbmi = xd->mi[0];
  Debug.Assert((is_cfl_allowed(xd)) != 0);

  if ((cfl->are_parameters_computed) == 0) cfl_compute_parameters(xd, tx_size);

  int alpha_q3 = cfl_idx_to_alpha(mbmi->cfl_alpha_idx, mbmi->cfl_alpha_signs, (byte)(plane - 1));
  Debug.Assert((tx_size_high[tx_size] - 1) * CFL_BUF_LINE + tx_size_wide[tx_size] <=
         CFL_BUF_SQUARE);
  cfl_get_predict_lbd_fn_c(tx_size)(cfl->ac_buf_q3, dst, dst_stride, alpha_q3);
}

    private static void cfl_luma_subsampling_420_lbd_c(uint8_t* input, int input_stride, uint16_t* output_q3, int width, int height)
    {
  for (int j = 0; j < height; j += 2) {
    for (int i = 0; i < width; i += 2) {
      int bot = i + input_stride;
      output_q3[i >> 1] =
          (ushort)((input[i] + input[i + 1] + input[bot] + input[bot + 1]) << 1);
    }
    input += input_stride << 1;
    output_q3 += CFL_BUF_LINE;
  }
}

    private static void cfl_luma_subsampling_422_lbd_c(uint8_t* input, int input_stride, uint16_t* output_q3, int width, int height)
    {
  Debug.Assert((height - 1) * CFL_BUF_LINE + width <= CFL_BUF_SQUARE);
  for (int j = 0; j < height; j++) {
    for (int i = 0; i < width; i += 2) {
      output_q3[i >> 1] = (ushort)((input[i] + input[i + 1]) << 2);
    }
    input += input_stride;
    output_q3 += CFL_BUF_LINE;
  }
}

    private static void cfl_luma_subsampling_444_lbd_c(uint8_t* input, int input_stride, uint16_t* output_q3, int width, int height)
    {
  Debug.Assert((height - 1) * CFL_BUF_LINE + width <= CFL_BUF_SQUARE);
  for (int j = 0; j < height; j++) {
    for (int i = 0; i < width; i++) {
      output_q3[i] = (ushort)(input[i] << 3);
    }
    input += input_stride;
    output_q3 += CFL_BUF_LINE;
  }
}

    internal static void cfl_subsample_lbd_420_4x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  4); 
  }
    internal static void cfl_subsample_lbd_420_8x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  8); 
  }
    internal static void cfl_subsample_lbd_420_16x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  16); 
  }
    internal static void cfl_subsample_lbd_420_32x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  32); 
  }
    internal static void cfl_subsample_lbd_420_4x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  8); 
  }
    internal static void cfl_subsample_lbd_420_8x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  4); 
  }
    internal static void cfl_subsample_lbd_420_8x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  16); 
  }
    internal static void cfl_subsample_lbd_420_16x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  8); 
  }
    internal static void cfl_subsample_lbd_420_16x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  32); 
  }
    internal static void cfl_subsample_lbd_420_32x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  16); 
  }
    internal static void cfl_subsample_lbd_420_4x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  16); 
  }
    internal static void cfl_subsample_lbd_420_16x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  4); 
  }
    internal static void cfl_subsample_lbd_420_8x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  32); 
  }
    internal static void cfl_subsample_lbd_420_32x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_420_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  8); 
  }
    internal static cfl_subsample_lbd_fn cfl_get_luma_subsampling_420_lbd_c(TX_SIZE tx_size)
    {                                                  
    /* static cfl_get_luma_subsampling_420_lbd_c_subfn_420 hoisted to cfl_get_luma_subsampling_420_lbd_c_subfn_420 */                           
    return ((cfl_subsample_lbd_fn)cfl_get_luma_subsampling_420_lbd_c_subfn_420[tx_size]);                                          
  }
    internal static void cfl_subsample_lbd_422_4x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  4); 
  }
    internal static void cfl_subsample_lbd_422_8x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  8); 
  }
    internal static void cfl_subsample_lbd_422_16x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  16); 
  }
    internal static void cfl_subsample_lbd_422_32x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  32); 
  }
    internal static void cfl_subsample_lbd_422_4x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  8); 
  }
    internal static void cfl_subsample_lbd_422_8x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  4); 
  }
    internal static void cfl_subsample_lbd_422_8x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  16); 
  }
    internal static void cfl_subsample_lbd_422_16x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  8); 
  }
    internal static void cfl_subsample_lbd_422_16x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  32); 
  }
    internal static void cfl_subsample_lbd_422_32x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  16); 
  }
    internal static void cfl_subsample_lbd_422_4x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  16); 
  }
    internal static void cfl_subsample_lbd_422_16x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  4); 
  }
    internal static void cfl_subsample_lbd_422_8x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  32); 
  }
    internal static void cfl_subsample_lbd_422_32x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_422_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  8); 
  }
    internal static cfl_subsample_lbd_fn cfl_get_luma_subsampling_422_lbd_c(TX_SIZE tx_size)
    {                                                  
    /* static cfl_get_luma_subsampling_422_lbd_c_subfn_422 hoisted to cfl_get_luma_subsampling_422_lbd_c_subfn_422 */                           
    return ((cfl_subsample_lbd_fn)cfl_get_luma_subsampling_422_lbd_c_subfn_422[tx_size]);                                          
  }
    internal static void cfl_subsample_lbd_444_4x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  4); 
  }
    internal static void cfl_subsample_lbd_444_8x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  8); 
  }
    internal static void cfl_subsample_lbd_444_16x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  16); 
  }
    internal static void cfl_subsample_lbd_444_32x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  32); 
  }
    internal static void cfl_subsample_lbd_444_4x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  8); 
  }
    internal static void cfl_subsample_lbd_444_8x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  4); 
  }
    internal static void cfl_subsample_lbd_444_8x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  16); 
  }
    internal static void cfl_subsample_lbd_444_16x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  8); 
  }
    internal static void cfl_subsample_lbd_444_16x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  32); 
  }
    internal static void cfl_subsample_lbd_444_32x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  16); 
  }
    internal static void cfl_subsample_lbd_444_4x16_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  4,  16); 
  }
    internal static void cfl_subsample_lbd_444_16x4_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  16,  4); 
  }
    internal static void cfl_subsample_lbd_444_8x32_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  8,  32); 
  }
    internal static void cfl_subsample_lbd_444_32x8_c(uint8_t* cfl_type, int input_stride, uint16_t* output_q3)
    {     
    cfl_luma_subsampling_444_lbd_c(cfl_type, input_stride,    
                                               output_q3,  32,  8); 
  }
    internal static cfl_subsample_lbd_fn cfl_get_luma_subsampling_444_lbd_c(TX_SIZE tx_size)
    {                                                  
    /* static cfl_get_luma_subsampling_444_lbd_c_subfn_444 hoisted to cfl_get_luma_subsampling_444_lbd_c_subfn_444 */                           
    return ((cfl_subsample_lbd_fn)cfl_get_luma_subsampling_444_lbd_c_subfn_444[tx_size]);                                          
  }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static cfl_subsample_lbd_fn cfl_subsampling_lbd(TX_SIZE tx_size, int sub_x, int sub_y)
    {
  if (sub_x == 1) {
    if (sub_y == 1) {
      return cfl_get_luma_subsampling_420_lbd_c(tx_size);
    }
    return cfl_get_luma_subsampling_422_lbd_c(tx_size);
  }
  return cfl_get_luma_subsampling_444_lbd_c(tx_size);
}

    private static void cfl_store(CFL_CTX* cfl, uint8_t* input, int input_stride, int row, int col, TX_SIZE tx_size, int use_hbd)
    {
  int width = tx_size_wide[tx_size];
  int height = tx_size_high[tx_size];
  int tx_off_log2 = MI_SIZE_LOG2;
  int sub_x = cfl->subsampling_x;
  int sub_y = cfl->subsampling_y;
  int store_row = row << (tx_off_log2 - sub_y);
  int store_col = col << (tx_off_log2 - sub_x);
  int store_height = height >> sub_y;
  int store_width = width >> sub_x;

  // Invalidate current parameters
  cfl->are_parameters_computed = 0;

  // Store the surface of the pixel buffer that was written to, this way we
  // can manage chroma overrun (e.g. when the chroma surfaces goes beyond the
  // frame boundary)
  if (col == 0 && row == 0) {
    cfl->buf_width = store_width;
    cfl->buf_height = store_height;
  } else {
    cfl->buf_width = AOMMAX(store_col + store_width, cfl->buf_width);
    cfl->buf_height = AOMMAX(store_row + store_height, cfl->buf_height);
  }

  // Check that we will remain inside the pixel buffer.
  Debug.Assert(store_row + store_height <= CFL_BUF_LINE);
  Debug.Assert(store_col + store_width <= CFL_BUF_LINE);

  // Store the input into the CfL pixel buffer
  uint16_t* recon_buf_q3 = cfl->recon_buf_q3 + (store_row * CFL_BUF_LINE + store_col);
  _ = use_hbd;
  cfl_subsampling_lbd(tx_size, sub_x, sub_y)(input, input_stride, recon_buf_q3);
}

    // Adjust the row and column of blocks smaller than 8X8, as chroma-referenced
    // and non-chroma-referenced blocks are stored together in the CfL buffer.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void sub8x8_adjust_offset(CFL_CTX* cfl, int mi_row, int mi_col, int* row_out, int* col_out)
    {
  // Increment row index for bottom: 8x4, 16x4 or both bottom 4x4s.
  if (((mi_row & 0x01) != 0) && ((cfl->subsampling_y) != 0)) {
    Debug.Assert(*row_out == 0);
    (*row_out)++;
  }

  // Increment col index for right: 4x8, 4x16 or both right 4x4s.
  if (((mi_col & 0x01) != 0) && ((cfl->subsampling_x) != 0)) {
    Debug.Assert(*col_out == 0);
    (*col_out)++;
  }
}

    internal static void cfl_store_tx(MACROBLOCKD* xd, int row, int col, TX_SIZE tx_size, BLOCK_SIZE bsize)
    {
  CFL_CTX* cfl = &xd->cfl;
  MACROBLOCKD_PLANE* pd = &xd->plane[AOM_PLANE_Y];
  uint8_t* dst = &pd->dst.buf[(row * pd->dst.stride + col) << MI_SIZE_LOG2];

  if (block_size_high[bsize] == 4 || block_size_wide[bsize] == 4) {
    // Only dimensions of size 4 can have an odd offset.
    Debug.Assert(!(((col & 1) != 0) && tx_size_wide[tx_size] != 4));
    Debug.Assert(!(((row & 1) != 0) && tx_size_high[tx_size] != 4));
    sub8x8_adjust_offset(cfl, xd->mi_row, xd->mi_col, &row, &col);
  }
  cfl_store(cfl, dst, pd->dst.stride, row, col, tx_size, is_cur_buf_hbd(xd));
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int max_intra_block_width(MACROBLOCKD* xd, BLOCK_SIZE plane_bsize, int plane, TX_SIZE tx_size)
    {
  int max_blocks_wide = max_block_wide(xd, plane_bsize, plane)
                              << MI_SIZE_LOG2;
  return ALIGN_POWER_OF_TWO(max_blocks_wide, tx_size_wide_log2[tx_size]);
}

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int max_intra_block_height(MACROBLOCKD* xd, BLOCK_SIZE plane_bsize, int plane, TX_SIZE tx_size)
    {
  int max_blocks_high = max_block_high(xd, plane_bsize, plane)
                              << MI_SIZE_LOG2;
  return ALIGN_POWER_OF_TWO(max_blocks_high, tx_size_high_log2[tx_size]);
}

    internal static void cfl_store_block(MACROBLOCKD* xd, BLOCK_SIZE bsize, TX_SIZE tx_size)
    {
  CFL_CTX* cfl = &xd->cfl;
  MACROBLOCKD_PLANE* pd = &xd->plane[AOM_PLANE_Y];
  int row = 0;
  int col = 0;

  if (block_size_high[bsize] == 4 || block_size_wide[bsize] == 4) {
    sub8x8_adjust_offset(cfl, xd->mi_row, xd->mi_col, &row, &col);
  }
  int width = max_intra_block_width(xd, bsize, AOM_PLANE_Y, tx_size);
  int height = max_intra_block_height(xd, bsize, AOM_PLANE_Y, tx_size);
  tx_size = get_tx_size(width, height);
  cfl_store(cfl, pd->dst.buf, pd->dst.stride, row, col, tx_size,
            is_cur_buf_hbd(xd));
}
}
