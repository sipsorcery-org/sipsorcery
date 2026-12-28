//-----------------------------------------------------------------------------
// Filename: entropy.cs
//
// Description: Port of:
//  - vp8/common/entropy.h
//  - vp8/common/entropy.c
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

internal static unsafe partial class entropy
{
    // ---- entropy.h ----

    /* Coefficient token alphabet */

    internal const int ZERO_TOKEN = 0;
    internal const int ONE_TOKEN = 1;
    internal const int TWO_TOKEN = 2;
    internal const int THREE_TOKEN = 3;
    internal const int FOUR_TOKEN = 4;
    internal const int DCT_VAL_CATEGORY1 = 5;
    internal const int DCT_VAL_CATEGORY2 = 6;
    internal const int DCT_VAL_CATEGORY3 = 7;
    internal const int DCT_VAL_CATEGORY4 = 8;
    internal const int DCT_VAL_CATEGORY5 = 9;
    internal const int DCT_VAL_CATEGORY6 = 10;
    internal const int DCT_EOB_TOKEN = 11;

    internal const int MAX_ENTROPY_TOKENS = 12;
    internal const int ENTROPY_NODES = 11;


    /* indexed by token value */

    internal const int PROB_UPDATE_BASELINE_COST = 7;

    internal const int MAX_PROB = 255;
    internal const int DCT_MAX_VALUE = 2048;

    /* Coefficients are predicted via a 3-dimensional probability table. */

    /* Outside dimension.  0 = Y no DC, 1 = Y2, 2 = UV, 3 = Y with DC */

    internal const int BLOCK_TYPES = 4;

    /* Middle dimension is a coarsening of the coefficient's
       position within the 4x4 DCT. */

    internal const int COEF_BANDS = 8;

    /* Inside dimension is 3-valued measure of nearby complexity, that is,
       the extent to which nearby coefficients are nonzero.  For the first
       coefficient (DC, unless block type is 0), we look at the (already encoded)
       blocks above and to the left of the current block.  The context index is
       then the number (0,1,or 2) of these blocks having nonzero coefficients.
       After decoding a coefficient, the measure is roughly the size of the
       most recently decoded coefficient (0 for 0, 1 for 1, 2 for >1).
       Note that the intuitive meaning of this measure changes as coefficients
       are decoded, e.g., prior to the first token, a zero means that my neighbors
       are empty while, after the first token, because of the use of end-of-block,
       a zero means we just decoded a zero and hence guarantees that a non-zero
       coefficient will appear later in this block.  However, this shift
       in meaning is perfectly OK because our context depends also on the
       coefficient band (and since zigzag positions 0, 1, and 2 are in
       distinct bands). */

    /*# define DC_TOKEN_CONTEXTS        3*/
    /* 00, 0!0, !0!0 */
    internal const int PREV_COEF_CONTEXTS = 3;

    // ---- entropy.c ----

    internal static readonly byte* vp8_norm = Tab.U8(
        0, 7, 6, 6, 5, 5, 5, 5, 4, 4, 4, 4, 4, 4, 4, 4,
        3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    internal static readonly byte* vp8_coef_bands = Tab.U8(
        0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7);

    internal static readonly byte* vp8_prev_token_class = Tab.U8(
        0, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 0);

    internal static readonly int* vp8_default_zig_zag1d = Tab.I32(
        0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15);

    internal static readonly short* vp8_default_inv_zig_zag = Tab.I16(
        1, 2, 6, 7, 3, 5, 8, 13, 4, 9, 12, 14, 10, 11, 15, 16);

    /* vp8_default_zig_zag_mask generated with:
    
        void vp8_init_scan_order_mask()
        {
            int i;
    
            for (i = 0; i < 16; ++i)
            {
                vp8_default_zig_zag_mask[vp8_default_zig_zag1d[i]] = 1 << i;
            }
    
        }
    */
    internal static readonly short* vp8_default_zig_zag_mask = Tab.I16(
        1, 2, 32, 64, 4, 16, 128, 4096, 8, 256, 2048, 8192, 512, 1024, 16384, -32768);

    internal static readonly int* vp8_mb_feature_data_bits = Tab.I32(
        7, 6);

    /* Array indices are identical to previously-existing CONTEXT_NODE indices */
    /* corresponding _CONTEXT_NODEs */
    /* clang-format off */
    internal static readonly vp8_tree_index* vp8_coef_tree = Tab.I8(
        -DCT_EOB_TOKEN, 2, -ZERO_TOKEN, 4, -ONE_TOKEN, 6, 8, 12, -TWO_TOKEN, 10, -THREE_TOKEN, -FOUR_TOKEN, 14, 16, -DCT_VAL_CATEGORY1, -DCT_VAL_CATEGORY2,
        18, 20, -DCT_VAL_CATEGORY3, -DCT_VAL_CATEGORY4, -DCT_VAL_CATEGORY5, -DCT_VAL_CATEGORY6);
    /* clang-format on */

    /* vp8_coef_encodings generated with:
        vp8_tokens_from_tree(vp8_coef_encodings, vp8_coef_tree);
    */
    internal static readonly vp8_token* vp8_coef_encodings = Tab.Make<vp8_token, int>(
        2, 2, 6, 3, 28, 5, 58, 6,
        59, 6, 60, 6, 61, 6, 124, 7,
        125, 7, 126, 7, 127, 7, 0, 1);

    /* Trees for extra bits.  Probabilities are constant and
       do not depend on previously encoded bits */

    private static readonly vp8_prob* Pcat1 = Tab.U8(
        159);
    private static readonly vp8_prob* Pcat2 = Tab.U8(
        165, 145);
    private static readonly vp8_prob* Pcat3 = Tab.U8(
        173, 148, 140);
    private static readonly vp8_prob* Pcat4 = Tab.U8(
        176, 155, 140, 135);
    private static readonly vp8_prob* Pcat5 = Tab.U8(
        180, 157, 141, 134, 130);
    private static readonly vp8_prob* Pcat6 = Tab.U8(
        254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129);

    /* tree index tables generated with:
    
        void init_bit_tree(vp8_tree_index *p, int n) {
          int i = 0;
    
          while (++i < n) {
              p[0] = p[1] = i << 1;
              p += 2;
          }
    
          p[0] = p[1] = 0;
        }
    
        void init_bit_trees(void) {
          init_bit_tree(cat1, 1);
          init_bit_tree(cat2, 2);
          init_bit_tree(cat3, 3);
          init_bit_tree(cat4, 4);
          init_bit_tree(cat5, 5);
          init_bit_tree(cat6, 11);
        }
    */

    private static readonly vp8_tree_index* cat1 = Tab.I8(
        0, 0);
    private static readonly vp8_tree_index* cat2 = Tab.I8(
        2, 2, 0, 0);
    private static readonly vp8_tree_index* cat3 = Tab.I8(
        2, 2, 4, 4, 0, 0);
    private static readonly vp8_tree_index* cat4 = Tab.I8(
        2, 2, 4, 4, 6, 6, 0, 0);
    private static readonly vp8_tree_index* cat5 = Tab.I8(
        2, 2, 4, 4, 6, 6, 8, 8, 0, 0);
    private static readonly vp8_tree_index* cat6 = Tab.I8(
        2, 2, 4, 4, 6, 6, 8, 8, 10, 10, 12, 12, 14, 14, 16, 16,
        18, 18, 20, 20, 0, 0);

    internal static readonly vp8_extra_bit_struct* vp8_extra_bits = vp8_extra_bits__init();

    private static vp8_extra_bit_struct* vp8_extra_bits__init()
    {
        vp8_extra_bit_struct* p = Tab.Zeroed<vp8_extra_bit_struct>(12);
        p[0].tree = null;
        p[0].Len = unchecked((int)(0));
        p[0].base_val = unchecked((int)(0));
        p[1].tree = null;
        p[1].Len = unchecked((int)(0));
        p[1].base_val = unchecked((int)(1));
        p[2].tree = null;
        p[2].Len = unchecked((int)(0));
        p[2].base_val = unchecked((int)(2));
        p[3].tree = null;
        p[3].Len = unchecked((int)(0));
        p[3].base_val = unchecked((int)(3));
        p[4].tree = null;
        p[4].Len = unchecked((int)(0));
        p[4].base_val = unchecked((int)(4));
        p[5].tree = cat1;
        p[5].prob = Pcat1;
        p[5].Len = unchecked((int)(1));
        p[5].base_val = unchecked((int)(5));
        p[6].tree = cat2;
        p[6].prob = Pcat2;
        p[6].Len = unchecked((int)(2));
        p[6].base_val = unchecked((int)(7));
        p[7].tree = cat3;
        p[7].prob = Pcat3;
        p[7].Len = unchecked((int)(3));
        p[7].base_val = unchecked((int)(11));
        p[8].tree = cat4;
        p[8].prob = Pcat4;
        p[8].Len = unchecked((int)(4));
        p[8].base_val = unchecked((int)(19));
        p[9].tree = cat5;
        p[9].prob = Pcat5;
        p[9].Len = unchecked((int)(5));
        p[9].base_val = unchecked((int)(35));
        p[10].tree = cat6;
        p[10].prob = Pcat6;
        p[10].Len = unchecked((int)(11));
        p[10].base_val = unchecked((int)(67));
        p[11].tree = null;
        p[11].Len = unchecked((int)(0));
        p[11].base_val = unchecked((int)(0));
        return p;
    }

    internal static void vp8_default_coef_probs(VP8_COMMON* pc)
    {
  memcpy((void*)&(pc->fc.coef_probs), default_coef_probs, (1056 * sizeof(vp8_prob)));
}
}

internal unsafe struct vp8_extra_bit_struct
{
    public vp8_tree_p tree;
    public vp8_prob* prob;
    public int Len;
    public int base_val;
}
