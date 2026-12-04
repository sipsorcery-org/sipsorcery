//-----------------------------------------------------------------------------
// Filename: vp9_context_tree.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_context_tree.h
//  - vp9/encoder/vp9_context_tree.c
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

internal static unsafe partial class vp9_context_tree
{
    // ---- vp9_context_tree.h ----




    // ---- vp9_context_tree.c ----

    private static readonly BLOCK_SIZE* square = Tab.U8(
        BLOCK_8X8, BLOCK_16X16, BLOCK_32X32, BLOCK_64X64);

    private static void alloc_mode_context(VP9_COMMON* cm, int num_4x4_blk, PICK_MODE_CONTEXT* ctx)
    {
  int num_blk = (num_4x4_blk < 4 ? 4 : num_4x4_blk);
  int num_pix = num_blk << 4;
  int i; int k;
  ctx->num_4x4_blk = num_blk;

  { Debug.Assert((&cm->error)->setjmp != 0); ctx->zcoeff_blk = (byte*)(vpx_calloc(num_blk, sizeof(uint8_t))); if (ctx->zcoeff_blk == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate ctx->zcoeff_blk"); }
  for (i = 0; i < MAX_MB_PLANE; ++i) {
    for (k = 0; k < 3; ++k) {
      { Debug.Assert((&cm->error)->setjmp != 0); ctx->coeff[i][k] = (short*)(vpx_memalign(32, num_pix * sizeof(tran_low_t))); if (ctx->coeff[i][k] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate ctx->coeff[i][k]"); }
      { Debug.Assert((&cm->error)->setjmp != 0); ctx->qcoeff[i][k] = (short*)(vpx_memalign(32, num_pix * sizeof(tran_low_t))); if (ctx->qcoeff[i][k] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate ctx->qcoeff[i][k]"); }
      { Debug.Assert((&cm->error)->setjmp != 0); ctx->dqcoeff[i][k] = (short*)(vpx_memalign(32, num_pix * sizeof(tran_low_t))); if (ctx->dqcoeff[i][k] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate ctx->dqcoeff[i][k]"); }
      { Debug.Assert((&cm->error)->setjmp != 0); ctx->eobs[i][k] = (ushort*)(vpx_memalign(32, num_blk * sizeof(uint16_t))); if (ctx->eobs[i][k] == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate ctx->eobs[i][k]"); }
      ctx->coeff_pbuf[i][k] = ctx->coeff[i][k];
      ctx->qcoeff_pbuf[i][k] = ctx->qcoeff[i][k];
      ctx->dqcoeff_pbuf[i][k] = ctx->dqcoeff[i][k];
      ctx->eobs_pbuf[i][k] = ctx->eobs[i][k];
    }
  }
}

    private static void free_mode_context(PICK_MODE_CONTEXT* ctx)
    {
  int i; int k;
  vpx_free(ctx->zcoeff_blk);
  ctx->zcoeff_blk = null;
  for (i = 0; i < MAX_MB_PLANE; ++i) {
    for (k = 0; k < 3; ++k) {
      vpx_free(ctx->coeff[i][k]);
      ctx->coeff[i][k] = null;
      vpx_free(ctx->qcoeff[i][k]);
      ctx->qcoeff[i][k] = null;
      vpx_free(ctx->dqcoeff[i][k]);
      ctx->dqcoeff[i][k] = null;
      vpx_free(ctx->eobs[i][k]);
      ctx->eobs[i][k] = null;
    }
  }
}

    private static void alloc_tree_contexts(VP9_COMMON* cm, PC_TREE* tree, int num_4x4_blk)
    {
  alloc_mode_context(cm, num_4x4_blk, &tree->none);
  alloc_mode_context(cm, num_4x4_blk / 2, addr(ref tree->horizontal[0]));
  alloc_mode_context(cm, num_4x4_blk / 2, addr(ref tree->vertical[0]));

  if (num_4x4_blk > 4) {
    alloc_mode_context(cm, num_4x4_blk / 2, addr(ref tree->horizontal[1]));
    alloc_mode_context(cm, num_4x4_blk / 2, addr(ref tree->vertical[1]));
  } else {
    memset(addr(ref tree->horizontal[1]), 0, sizeof(PICK_MODE_CONTEXT));
    memset(addr(ref tree->vertical[1]), 0, sizeof(PICK_MODE_CONTEXT));
  }
}

    private static void free_tree_contexts(PC_TREE* tree)
    {
  free_mode_context(&tree->none);
  free_mode_context(addr(ref tree->horizontal[0]));
  free_mode_context(addr(ref tree->horizontal[1]));
  free_mode_context(addr(ref tree->vertical[0]));
  free_mode_context(addr(ref tree->vertical[1]));
}

    // This function sets up a tree of contexts such that at each square
    // partition level. There are contexts for none, horizontal, vertical, and
    // split.  Along with a block_size value and a selected block_size which
    // represents the state of our search.
    internal static void vp9_setup_pc_tree(VP9_COMMON* cm, ThreadData* td)
    {
  int i; int j;
  int leaf_nodes = 64;
  int tree_nodes = 64 + 16 + 4 + 1;
  int pc_tree_index = 0;
  PC_TREE* this_pc;
  PICK_MODE_CONTEXT* this_leaf;
  int square_index = 1;
  int nodes;

  vpx_free(td->leaf_tree);
  { Debug.Assert((&cm->error)->setjmp != 0); td->leaf_tree = (PICK_MODE_CONTEXT*)(vpx_calloc(leaf_nodes, sizeof(PICK_MODE_CONTEXT))); if (td->leaf_tree == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate td->leaf_tree"); }
  vpx_free(td->pc_tree);
  { Debug.Assert((&cm->error)->setjmp != 0); td->pc_tree = (PC_TREE*)(vpx_calloc(tree_nodes, sizeof(PC_TREE))); if (td->pc_tree == null) vpx_internal_error(&cm->error, VPX_CODEC_MEM_ERROR, "Failed to allocate td->pc_tree"); }

  this_pc = &td->pc_tree[0];
  this_leaf = &td->leaf_tree[0];

  // 4x4 blocks smaller than 8x8 but in the same 8x8 block share the same
  // context so we only need to allocate 1 for each 8x8 block.
  for (i = 0; i < leaf_nodes; ++i) alloc_mode_context(cm, 1, &td->leaf_tree[i]);

  // Sets up all the leaf nodes in the tree.
  for (pc_tree_index = 0; pc_tree_index < leaf_nodes; ++pc_tree_index) {
    PC_TREE* tree = &td->pc_tree[pc_tree_index];
    tree->block_size = square[0];
    alloc_tree_contexts(cm, tree, 4);
    tree->u.leaf_split[0] = this_leaf++;
    for (j = 1; j < 4; j++) tree->u.leaf_split[j] = tree->u.leaf_split[0];
  }

  // Each node has 4 leaf nodes, fill each block_size level of the tree
  // from leafs to the root.
  for (nodes = 16; nodes > 0; nodes >>= 2) {
    for (i = 0; i < nodes; ++i) {
      PC_TREE* tree = &td->pc_tree[pc_tree_index];
      alloc_tree_contexts(cm, tree, 4 << (2 * square_index));
      tree->block_size = square[square_index];
      for (j = 0; j < 4; j++) tree->u.split[j] = this_pc++;
      ++pc_tree_index;
    }
    ++square_index;
  }
  td->pc_root = &td->pc_tree[tree_nodes - 1];
  td->pc_root[0].none.best_mode_index = 2;
}

    internal static void vp9_free_pc_tree(ThreadData* td)
    {
  int i;

  if (td == null) return;

  if (td->leaf_tree != null) {
    // Set up all 4x4 mode contexts
    for (i = 0; i < 64; ++i) free_mode_context(&td->leaf_tree[i]);
    vpx_free(td->leaf_tree);
    td->leaf_tree = null;
  }

  if (td->pc_tree != null) {
    int tree_nodes = 64 + 16 + 4 + 1;
    // Sets up all the leaf nodes in the tree.
    for (i = 0; i < tree_nodes; ++i) free_tree_contexts(&td->pc_tree[i]);
    vpx_free(td->pc_tree);
    td->pc_tree = null;
  }
}
}

// Structure to hold snapshot of coding context during the mode picking process
internal unsafe struct PICK_MODE_CONTEXT
{
    public MODE_INFO mic;
    public MB_MODE_INFO_EXT mbmi_ext;
    public uint8_t* zcoeff_blk;
    public A3<P3<tran_low_t>> coeff;
    public A3<P3<tran_low_t>> qcoeff;
    public A3<P3<tran_low_t>> dqcoeff;
    public A3<P3<uint16_t>> eobs;
    public A3<P3<tran_low_t>> coeff_pbuf;
    public A3<P3<tran_low_t>> qcoeff_pbuf;
    public A3<P3<tran_low_t>> dqcoeff_pbuf;
    public A3<P3<uint16_t>> eobs_pbuf;
    public int is_coded;
    public int num_4x4_blk;
    public int skip;
    public int pred_pixel_ready;
    public int skippable;
    public fixed uint8_t skip_txfm[MAX_MB_PLANE << 2];
    public int best_mode_index;
    public int hybrid_pred_diff;
    public int comp_pred_diff;
    public int single_pred_diff;
    public fixed int64_t best_filter_diff[SWITCHABLE_FILTER_CONTEXTS];
    public int rate;
    public int64_t dist;
    public int64_t rdcost;
    public A4<MV> pred_mv;
    public INTERP_FILTER pred_interp_filter;
    public int32_t sum_y_eobs;
    public uint8_t skip_ref_frame_mask;
}

internal unsafe struct PC_TREE
{
    public int index;
    public PARTITION_TYPE partitioning;
    public BLOCK_SIZE block_size;
    public PICK_MODE_CONTEXT none;
    public A2<PICK_MODE_CONTEXT> horizontal;
    public A2<PICK_MODE_CONTEXT> vertical;
    public PC_TREE_u u;
    public MV mv;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct PC_TREE_u
{
    [FieldOffset(0)] public PC_TREE_P4 split;
    [FieldOffset(0)] public P4<PICK_MODE_CONTEXT> leaf_split;
}

// struct PC_TREE *[4]: non-generic, as PC_TREE refers to itself.
internal unsafe struct PC_TREE_P4
{
    private PC_TREE* e0, e1, e2, e3;
    public ref PC_TREE* this[int i] { [MethodImpl(MethodImplOptions.AggressiveInlining)] get { Debug.Assert((uint)i < 4); fixed (PC_TREE** p = &e0) return ref p[i]; } }
}
