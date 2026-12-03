//-----------------------------------------------------------------------------
// Filename: vp9_treewriter.cs
//
// Description: Port of:
//  - vp9/encoder/vp9_treewriter.h
//  - vp9/encoder/vp9_treewriter.c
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

internal static unsafe partial class vp9_treewriter
{
    // ---- vp9_treewriter.h ----


    internal static void vp9_write_tree(vpx_writer* w, vpx_tree_index* tree, vpx_prob* probs, int bits, int len, vpx_tree_index i)
    {
  do {
    int bit = (bits >> --len) & 1;
    vpx_write(w, bit, probs[i >> 1]);
    i = tree[i + bit];
  } while (len != 0);
}

    internal static void vp9_write_token(vpx_writer* w, vpx_tree_index* tree, vpx_prob* probs, vp9_token* token)
    {
  vp9_write_tree(w, tree, probs, token->value, token->len, 0);
}

    // ---- vp9_treewriter.c ----

    private static void tree2tok(vp9_token* tokens, vpx_tree_index* tree, int i, int v, int l)
    {
  v += v;
  ++l;

  do {
    vpx_tree_index j = tree[i++];
    if (j <= 0) {
      tokens[-j].value = v;
      tokens[-j].len = l;
    } else {
      tree2tok(tokens, tree, j, v, l);
    }
  } while ((++v & 1) != 0);
}

    internal static void vp9_tokens_from_tree(vp9_token* tokens, vpx_tree_index* tree)
    {
  tree2tok(tokens, tree, 0, 0, 0);
}

    private static uint convert_distribution(uint i, vpx_tree tree, A2<uint>* branch_ct, uint* num_events)
    {
  uint left; uint right;

  if (tree[i] <= 0)
    left = num_events[-tree[i]];
  else
    left = convert_distribution((uint)tree[i], tree, branch_ct, num_events);

  if (tree[i + 1] <= 0)
    right = num_events[-tree[i + 1]];
  else
    right = convert_distribution((uint)tree[i + 1], tree, branch_ct, num_events);

  branch_ct[i >> 1][0] = left;
  branch_ct[i >> 1][1] = right;
  return left + right;
}

    internal static void vp9_tree_probs_from_distribution(vpx_tree tree, A2<uint>* branch_ct, uint* num_events)
    {
  convert_distribution(0, tree, branch_ct, num_events);
}
}

internal unsafe struct vp9_token
{
    public int value;
    public int len;
}
