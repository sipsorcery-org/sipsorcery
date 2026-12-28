//-----------------------------------------------------------------------------
// Filename: treewriter.cs
//
// Description: Port of:
//  - vp8/encoder/treewriter.h
//  - vp8/encoder/treewriter.c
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

internal static unsafe partial class treewriter
{
    // ---- treewriter.h ----

    /* Trees map alphabets into huffman-like codes suitable for an arithmetic
       bit coder.  Timothy S Murphy  11 October 2004 */

    /* Approximate length of an encoded bool in 256ths of a bit at given prob */

    /* VP8BC version is scaled by 2^20 rather than 2^8; see bool_coder.h */

    /* Both of these return bits, not scaled bits. */

    internal static uint vp8_cost_branch(uint* ct, vp8_prob p)
    {
  /* Imitate existing calculation */

  return (uint)(((((uint64_t)ct[0]) * (vp8_prob_cost[p])) +
                         (((uint64_t)ct[1]) * (vp8_prob_cost[(255 - (p))]))) >>
                        8);
}

    /* Small functions to write explicit values and tokens, as well as
       estimate their lengths. */

    internal static void vp8_treed_write(vp8_writer* w, vp8_tree t, vp8_prob* p, int v, int n)
    { /* number of bits in v, assumed nonzero */
  vp8_tree_index i = 0;

  do {
    int b = (v >> --n) & 1;
    vp8_encode_bool(w, b, p[i >> 1]);
    i = t[i + b];
  } while (n != 0);
}
    internal static void vp8_write_token(vp8_writer* w, vp8_tree t, vp8_prob* p, vp8_token* x)
    {
  vp8_treed_write(w, t, p, x->value, x->Len);
}

    internal static int vp8_treed_cost(vp8_tree t, vp8_prob* p, int v, int n)
    { /* number of bits in v, assumed nonzero */
  int c = 0;
  vp8_tree_index i = 0;

  do {
    int b = (v >> --n) & 1;
    c += unchecked((int)(vp8_prob_cost[(( b) != 0) ? (255 - (p[i >> 1])) : (p[i >> 1])]));
    i = t[i + b];
  } while (n != 0);

  return c;
}
    internal static int vp8_cost_token(vp8_tree t, vp8_prob* p, vp8_token* x)
    {
  return vp8_treed_cost(t, p, x->value, x->Len);
}

    /* Fill array of costs for all possible token values. */

    // ---- treewriter.c ----

    private static void cost(int* C, vp8_tree T, vp8_prob* P, int i, int c)
    {
  vp8_prob p = P[i >> 1];

  do {
    vp8_tree_index j = T[i];
    int d = (int)(c + (vp8_prob_cost[(( i & 1) != 0) ? (255 - (p)) : (p)]));

    if (j <= 0) {
      C[-j] = d;
    } else {
      cost(C, T, P, j, d);
    }
  } while ((++i & 1) != 0);
}
    internal static void vp8_cost_tokens(int* c, vp8_prob* p, vp8_tree t)
    {
  cost(c, t, p, 0, 0);
}
    internal static void vp8_cost_tokens2(int* c, vp8_prob* p, vp8_tree t, int start)
    {
  cost(c, t, p, start, 0);
}
}
