//-----------------------------------------------------------------------------
// Filename: treecoder.cs
//
// Description: Port of:
//  - vp8/common/treecoder.h
//  - vp8/common/treecoder.c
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

internal static unsafe partial class treecoder
{
    // ---- treecoder.h ----

    /* probability index */

    /* We build coding trees compactly in arrays.
       Each node of the tree is a pair of vp8_tree_indices.
       Array index often references a corresponding probability table.
       Index <= 0 means done encoding/decoding and value = -Index,
       Index > 0 means need another bit, specification at index.
       Nonnegative indices are always even;  processing begins at node 0. */


    /* Construct encoding array from tree. */

    /* Convert array of token occurrence counts into a table of probabilities
       for the associated binary encoding tree.  Also writes count of branches
       taken for each node on the tree; this facilitiates decisions as to
       probability updates. */

    /* Variant of above using coder spec rather than hardwired 8-bit probs. */

    // ---- treecoder.c ----

    private static void tree2tok(vp8_token* p, vp8_tree t, int i, int v, int L)
    {
  v += v;
  ++L;

  do {
    vp8_tree_index j = t[i++];

    if (j <= 0) {
      p[-j].value = v;
      p[-j].Len = L;
    } else {
      tree2tok(p, t, j, v, L);
    }
  } while ((++v & 1) != 0);
}

    internal static void vp8_tokens_from_tree(vp8_token* p, vp8_tree t)
    {
  tree2tok(p, t, 0, 0, 0);
}

    internal static void vp8_tokens_from_tree_offset(vp8_token* p, vp8_tree t, int offset)
    {
  tree2tok(p - offset, t, 0, 0, 0);
}

    private static void branch_counts(int n, vp8_token* tok, vp8_tree tree, A2<uint>* branch_ct, uint* num_events)
    {
  int tree_len = n - 1;
  int t = 0;

  Debug.Assert(tree_len != 0);

  do {
    branch_ct[t][0] = branch_ct[t][1] = 0;
  } while (++t < tree_len);

  t = 0;

  do {
    int L = tok[t].Len;
    int enc = tok[t].value;
    uint ct = num_events[t];

    vp8_tree_index i = 0;

    do {
      int b = (enc >> --L) & 1;
      int j = i >> 1;
      Debug.Assert(j < tree_len && 0 <= L);

      branch_ct[j][b] += ct;
      i = tree[i + b];
    } while (i > 0);

    Debug.Assert(L == 0);
  } while (++t < n);
}

    internal static void vp8_tree_probs_from_distribution(int n, vp8_token* tok, vp8_tree tree, vp8_prob* probs, A2<uint>* branch_ct, uint* num_events, uint Pfactor, int Round)
    {
  int tree_len = n - 1;
  int t = 0;

  branch_counts(n, tok, tree, branch_ct, num_events);

  do {
    uint* c = (uint*)&branch_ct[t];
    uint tot = c[0] + c[1];

    if (tot != 0) {
      uint p = (uint)(((uint64_t)c[0] * Pfactor) + ((Round != 0) ? tot >> 1 : 0)) /
          tot;
      probs[t] = (byte)(p < 256 ? ((p != 0) ? p : 1) : 255); /* agree w/old version for now */
    } else {
      probs[t] = ((vp8_prob)128);
    }
  } while (++t < tree_len);
}
}

internal unsafe struct vp8_token
{
    public int value;
    public int Len;
}
