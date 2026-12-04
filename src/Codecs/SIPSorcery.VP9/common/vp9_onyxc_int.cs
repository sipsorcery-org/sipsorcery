//-----------------------------------------------------------------------------
// Filename: vp9_onyxc_int.cs
//
// Description: Port of:
//  - vp9/common/vp9_onyxc_int.h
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

internal static unsafe partial class vp9_onyxc_int
{
    // ---- vp9_onyxc_int.h ----

    internal const int REFS_PER_FRAME = 3;

    internal const int REF_FRAMES_LOG2 = 3;
    internal const int REF_FRAMES = (1 << REF_FRAMES_LOG2);

    // 1 scratch frame for the new frame, REFS_PER_FRAME for scaled references on
    // the encoder.
    internal const int FRAME_BUFFERS = (REF_FRAMES + 1 + REFS_PER_FRAME);

    internal const int FRAME_CONTEXTS_LOG2 = 2;
    internal const int FRAME_CONTEXTS = (1 << FRAME_CONTEXTS_LOG2);

    internal const int NUM_PING_PONG_BUFFERS = 2;

    // enum REFERENCE_MODE
    internal const int SINGLE_REFERENCE = 0;
    internal const int COMPOUND_REFERENCE = 1;
    internal const int REFERENCE_MODE_SELECT = 2;
    internal const int REFERENCE_MODES = 3;





    internal static void init_frame_indexes(VP9_COMMON* cm)
    {
  cm->current_video_frame = 0;
  cm->current_frame_coding_index = 0;
}

    internal static void update_frame_indexes(VP9_COMMON* cm, int show_frame)
    {
  if (show_frame != 0) {
    // Don't increment frame counters if this was an altref buffer
    // update not a real frame
    ++cm->current_video_frame;
  }
  ++cm->current_frame_coding_index;
}


    internal static void init_frame_info(FRAME_INFO* frame_info, VP9_COMMON* cm)
    {
  frame_info->frame_width = cm->width;
  frame_info->frame_height = cm->height;
  frame_info->render_frame_width = cm->render_width;
  frame_info->render_frame_height = cm->render_height;
  frame_info->mi_cols = cm->mi_cols;
  frame_info->mi_rows = cm->mi_rows;
  frame_info->mb_cols = cm->mb_cols;
  frame_info->mb_rows = cm->mb_rows;
  frame_info->num_mbs = cm->MBs;
  frame_info->bit_depth = cm->bit_depth;
  // TODO(angiebird): Figure out how to get subsampling_x/y here
}

    internal static YV12_BUFFER_CONFIG* get_buf_frame(VP9_COMMON* cm, int index)
    {
  if (index < 0 || index >= FRAME_BUFFERS) return null;
  if (cm->error.error_code != VPX_CODEC_OK) return null;
  return addr(ref cm->buffer_pool->frame_bufs[index].buf);
}

    internal static YV12_BUFFER_CONFIG* get_ref_frame(VP9_COMMON* cm, int index)
    {
  if (index < 0 || index >= REF_FRAMES) return null;
  if (cm->ref_frame_map[index] < 0) return null;
  Debug.Assert(cm->ref_frame_map[index] < FRAME_BUFFERS);
  return addr(ref cm->buffer_pool->frame_bufs[cm->ref_frame_map[index]].buf);
}

    internal static YV12_BUFFER_CONFIG* get_frame_new_buffer(VP9_COMMON* cm)
    {
  return addr(ref cm->buffer_pool->frame_bufs[cm->new_fb_idx].buf);
}

    internal static int get_free_fb(VP9_COMMON* cm)
    {
  RefCntBuffer* frame_bufs = (RefCntBuffer*)&(cm->buffer_pool->frame_bufs);
  int i;

  for (i = 0; i < FRAME_BUFFERS; ++i)
    if (frame_bufs[i].ref_count == 0) break;

  if (i != FRAME_BUFFERS) {
    frame_bufs[i].ref_count = 1;
  } else {
    // Reset i to be INVALID_IDX to indicate no free buffer found.
    i = INVALID_IDX;
  }

  return i;
}

    internal static void ref_cnt_fb(RefCntBuffer* bufs, int* idx, int new_idx)
    {
  int ref_index = *idx;

  if (ref_index >= 0 && bufs[ref_index].ref_count > 0)
    bufs[ref_index].ref_count--;

  *idx = new_idx;

  bufs[new_idx].ref_count++;
}

    internal static int mi_cols_aligned_to_sb(int n_mis)
    {
  return ALIGN_POWER_OF_TWO(n_mis, MI_BLOCK_SIZE_LOG2);
}

    internal static int frame_is_intra_only(VP9_COMMON* cm)
    {
  return ((cm->frame_type == KEY_FRAME || ((cm->intra_only) != 0)) ? 1 : 0);
}

    internal static void set_partition_probs(VP9_COMMON* cm, MACROBLOCKD* xd)
    {
  xd->partition_probs =
      ((frame_is_intra_only(cm)) != 0)
          ? &vp9_kf_partition_probs[0]
          : (A3<vpx_prob>*)&cm->fc->partition_prob;   // (vpx_prob(*)[PARTITION_TYPES - 1])
}

    internal static void vp9_init_macroblockd(VP9_COMMON* cm, MACROBLOCKD* xd, tran_low_t* dqcoeff)
    {
  int i;

  for (i = 0; i < MAX_MB_PLANE; ++i) {
    xd->plane[i].dqcoeff = dqcoeff;
    xd->above_context[i] =
        cm->above_context +
        i * sizeof(ENTROPY_CONTEXT) * 2 * mi_cols_aligned_to_sb(cm->mi_cols);

    if (get_plane_type(i) == PLANE_TYPE_Y) {
      memcpy((void*)addr(ref xd->plane[i].seg_dequant), (void*)&(cm->y_dequant), (16 * sizeof(int16_t)));
    } else {
      memcpy((void*)addr(ref xd->plane[i].seg_dequant), (void*)&(cm->uv_dequant), (16 * sizeof(int16_t)));
    }
    xd->fc = cm->fc;
  }

  xd->above_seg_context = cm->above_seg_context;
  xd->mi_stride = cm->mi_stride;
  xd->error_info = &cm->error;

  set_partition_probs(cm, xd);
}

    internal static vpx_prob* get_partition_probs(MACROBLOCKD* xd, int ctx)
    {
  return (vpx_prob*)&xd->partition_probs[ctx];
}

    internal static void set_skip_context(MACROBLOCKD* xd, int mi_row, int mi_col)
    {
  int above_idx = mi_col * 2;
  int left_idx = (mi_row * 2) & 15;
  int i;
  for (i = 0; i < MAX_MB_PLANE; ++i) {
    macroblockd_plane* pd = addr(ref xd->plane[i]);
    pd->above_context = &xd->above_context[i][above_idx >> pd->subsampling_x];
    pd->left_context = addr(ref xd->left_context[i][left_idx >> pd->subsampling_y]);
  }
}

    internal static int calc_mi_size(int len)
    {
  // len is in mi units.
  return len + MI_BLOCK_SIZE;
}

    internal static void set_mi_row_col(MACROBLOCKD* xd, TileInfo* tile, int mi_row, int bh, int mi_col, int bw, int mi_rows, int mi_cols)
    {
  xd->mb_to_top_edge = -((mi_row * MI_SIZE) * 8);
  xd->mb_to_bottom_edge = ((mi_rows - bh - mi_row) * MI_SIZE) * 8;
  xd->mb_to_left_edge = -((mi_col * MI_SIZE) * 8);
  xd->mb_to_right_edge = ((mi_cols - bw - mi_col) * MI_SIZE) * 8;

  // Are edges available for intra prediction?
  xd->above_mi = (mi_row != 0) ? xd->mi[-xd->mi_stride] : null;
  xd->left_mi = (mi_col > tile->mi_col_start) ? xd->mi[-1] : null;
}

    internal static void update_partition_context(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE subsize, BLOCK_SIZE bsize)
    {
  PARTITION_CONTEXT* above_ctx = xd->above_seg_context + mi_col;
  PARTITION_CONTEXT* left_ctx = xd->left_seg_context + (mi_row & MI_MASK);

  // num_4x4_blocks_wide_lookup[bsize] / 2
  int bs = num_8x8_blocks_wide_lookup[bsize];

  // update the partition context at the end notes. set partition bits
  // of block sizes larger than the current one to be one, and partition
  // bits of smaller block sizes to be zero.
  memset(above_ctx, partition_context_lookup[subsize].above, bs);
  memset(left_ctx, partition_context_lookup[subsize].left, bs);
}

    internal static int partition_plane_context(MACROBLOCKD* xd, int mi_row, int mi_col, BLOCK_SIZE bsize)
    {
  PARTITION_CONTEXT* above_ctx = xd->above_seg_context + mi_col;
  PARTITION_CONTEXT* left_ctx = xd->left_seg_context + (mi_row & MI_MASK);
  int bsl = mi_width_log2_lookup[bsize];
  int above = (*above_ctx >> bsl) & 1; int left = (*left_ctx >> bsl) & 1;

  Debug.Assert(b_width_log2_lookup[bsize] == b_height_log2_lookup[bsize]);
  Debug.Assert(bsl >= 0);

  return (left * 2 + above) + bsl * PARTITION_PLOFFSET;
}

}

internal unsafe struct MV_REF
{
    public A2<int_mv> mv;
    public fixed MV_REFERENCE_FRAME ref_frame[2];
}

internal unsafe struct RefCntBuffer
{
    public int ref_count;
    public MV_REF* mvs;
    public int mi_rows;
    public int mi_cols;
    public uint8_t released;
    public int frame_index;
    public int frame_coding_index;
    public vpx_codec_frame_buffer_t raw_frame_buffer;
    public YV12_BUFFER_CONFIG buf;
}

internal unsafe struct BufferPool
{
    public void* cb_priv;
    public vpx_get_frame_buffer_cb_fn_t get_fb_cb;
    public vpx_release_frame_buffer_cb_fn_t release_fb_cb;
    public A12<RefCntBuffer> frame_bufs;
    public InternalFrameBufferList int_frame_buffers;
}

internal unsafe struct VP9_COMMON
{
    public vpx_internal_error_info error;
    public vpx_color_space_t color_space;
    public vpx_color_range_t color_range;
    public int width;
    public int height;
    public int render_width;
    public int render_height;
    public int last_width;
    public int last_height;
    public int subsampling_x;
    public int subsampling_y;
    public YV12_BUFFER_CONFIG* frame_to_show;
    public RefCntBuffer* prev_frame;
    public RefCntBuffer* cur_frame;
    public fixed int ref_frame_map[REF_FRAMES];
    public fixed int next_ref_frame_map[REF_FRAMES];
    public A3<RefBuffer> frame_refs;
    public int new_fb_idx;
    public int cur_show_frame_fb_idx;
    public FRAME_TYPE last_frame_type;
    public FRAME_TYPE frame_type;
    public int show_frame;
    public int last_show_frame;
    public int show_existing_frame;
    public uint8_t intra_only;
    public uint8_t last_intra_only;
    public int allow_high_precision_mv;
    public int reset_frame_context;
    public int MBs;
    public int mb_rows;
    public int mi_rows;
    public int mb_cols;
    public int mi_cols;
    public int mi_stride;
    public TX_MODE tx_mode;
    public int base_qindex;
    public int y_dc_delta_q;
    public int uv_dc_delta_q;
    public int uv_ac_delta_q;
    public A8<A2<int16_t>> y_dequant;
    public A8<A2<int16_t>> uv_dequant;
    public int mi_alloc_size;
    public MODE_INFO* mip;
    public MODE_INFO* mi;
    public MODE_INFO* prev_mip;
    public MODE_INFO* prev_mi;
    public delegate*<SIPSorcery.VP9.VP9_COMMON*, int, int> alloc_mi;
    public delegate*<SIPSorcery.VP9.VP9_COMMON*, void> free_mi;
    public delegate*<SIPSorcery.VP9.VP9_COMMON*, void> setup_mi;
    public MODE_INFO** mi_grid_base;
    public MODE_INFO** mi_grid_visible;
    public MODE_INFO** prev_mi_grid_base;
    public MODE_INFO** prev_mi_grid_visible;
    public int use_prev_frame_mvs;
    public int seg_map_idx;
    public int prev_seg_map_idx;
    public P2<uint8_t> seg_map_array;
    public uint8_t* last_frame_seg_map;
    public uint8_t* current_frame_seg_map;
    public int seg_map_alloc_size;
    public INTERP_FILTER interp_filter;
    public loop_filter_info_n lf_info;
    public int refresh_frame_context;
    public fixed int ref_frame_sign_bias[MAX_REF_FRAMES];
    public loopfilter lf;
    public segmentation seg;
    public MV_REFERENCE_FRAME comp_fixed_ref;
    public fixed MV_REFERENCE_FRAME comp_var_ref[2];
    public REFERENCE_MODE reference_mode;
    public FRAME_CONTEXT* fc;
    public FRAME_CONTEXT* frame_contexts;
    public uint frame_context_idx;
    public FRAME_COUNTS counts;
    public uint current_video_frame;
    public int current_frame_coding_index;
    public BITSTREAM_PROFILE profile;
    public vpx_bit_depth_t bit_depth;
    public vpx_bit_depth_t dequant_bit_depth;
    public int error_resilient_mode;
    public int frame_parallel_decoding_mode;
    public int log2_tile_cols;
    public int log2_tile_rows;
    public int byte_alignment;
    public int skip_loop_filter;
    public BufferPool* buffer_pool;
    public PARTITION_CONTEXT* above_seg_context;
    public ENTROPY_CONTEXT* above_context;
    public int above_context_alloc_cols;
    public int lf_row;
}

internal unsafe struct FRAME_INFO
{
    public int frame_width;
    public int frame_height;
    public int render_frame_width;
    public int render_frame_height;
    public int mi_rows;
    public int mi_cols;
    public int mb_rows;
    public int mb_cols;
    public int num_mbs;
    public vpx_bit_depth_t bit_depth;
}
