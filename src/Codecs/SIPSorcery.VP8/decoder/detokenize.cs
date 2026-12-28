//-----------------------------------------------------------------------------
// Filename: detokenize.cs
//
// Description: Port of:
//  - vp8/decoder/detokenize.h
//  - vp8/decoder/detokenize.c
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

internal static unsafe partial class detokenize
{
    // ---- detokenize.h ----

    // ---- detokenize.c ----

    internal static void vp8_reset_mb_tokens_context(MACROBLOCKD* x)
    {
  ENTROPY_CONTEXT* a_ctx = ((ENTROPY_CONTEXT *)x->above_context);
  ENTROPY_CONTEXT* l_ctx = ((ENTROPY_CONTEXT *)x->left_context);

  memset(a_ctx, 0, sizeof(ENTROPY_CONTEXT_PLANES) - 1);
  memset(l_ctx, 0, sizeof(ENTROPY_CONTEXT_PLANES) - 1);

  /* Clear entropy contexts for Y2 blocks */
  if ((x->mode_info_context->mbmi.is_4x4) == 0) {
    a_ctx[8] = l_ctx[8] = 0;
  }
}

    /*
        ------------------------------------------------------------------------------
        Residual decoding (Paragraph 13.2 / 13.3)
    */
    private static readonly uint8_t* kBands = Tab.U8(
        0, 1, 2, 3, 6, 4, 5, 6, 6, 6, 6, 6, 6, 6, 6, 7,
        0);

    private static readonly uint8_t* kCat3 = Tab.U8(
        173, 148, 140, 0);
    private static readonly uint8_t* kCat4 = Tab.U8(
        176, 155, 140, 135, 0);
    private static readonly uint8_t* kCat5 = Tab.U8(
        180, 157, 141, 134, 130, 0);
    private static readonly uint8_t* kCat6 = Tab.U8(
        254, 254, 243, 230, 196, 177, 153, 140, 133, 130, 129, 0);
    private static readonly uint8_t** kCat3456 = Tab.Ptrs<uint8_t>(
        (nint)kCat3, (nint)kCat4, (nint)kCat5, (nint)kCat6);
    private static readonly uint8_t* kZigzag = Tab.U8(
        0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15);

    private const int NUM_PROBAS = 11;
    private const int NUM_CTX = 3;

    /* for const-casting */

    // With corrupt / fuzzed streams the calculation of br->value may overflow. See
    // b/148271109.
    private static int GetSigned(BOOL_DECODER* br, int value_to_sign)
    {
  int split = (int)((br->range + 1) >> 1);
  VP8_BD_VALUE bigsplit = (VP8_BD_VALUE)split << (((int)sizeof(VP8_BD_VALUE) * CHAR_BIT) - 8);
  int v;

  if (br->count < 0) vp8dx_bool_decoder_fill(br);

  if (br->value < bigsplit) {
    br->range = (uint)split;
    v = value_to_sign;
  } else {
    br->range = (uint)(br->range - split);
    br->value = br->value - bigsplit;
    v = -value_to_sign;
  }
  br->range += br->range;
  br->value += br->value;
  br->count--;

  return v;
}
    /*
       Returns the position of the last non-zero coeff plus one
       (and 0 if there's no coeff at all)
    */
    private static int GetCoeffs(BOOL_DECODER* br, ProbaArray prob, int ctx, int n, int16_t* @out)
    {
  uint8_t* p = (byte*)&prob[n][ctx];
  if ((vp8dx_decode_bool(br, p[0])) == 0) { /* first EOB is more a 'CBP' bit. */
    return 0;
  }
  while (1 != 0) {
    ++n;
    if ((vp8dx_decode_bool(br, p[1])) == 0) {
      p = (byte*)&(prob[kBands[n]][0]);
    } else { /* non zero coeff */
      int v; int j;
      if ((vp8dx_decode_bool(br, p[2])) == 0) {
        p = (byte*)&(prob[kBands[n]][1]);
        v = 1;
      } else {
        if ((vp8dx_decode_bool(br, p[3])) == 0) {
          if ((vp8dx_decode_bool(br, p[4])) == 0) {
            v = 2;
          } else {
            v = 3 + vp8dx_decode_bool(br, p[5]);
          }
        } else {
          if ((vp8dx_decode_bool(br, p[6])) == 0) {
            if ((vp8dx_decode_bool(br, p[7])) == 0) {
              v = 5 + vp8dx_decode_bool(br, 159);
            } else {
              v = 7 + 2 * vp8dx_decode_bool(br, 165);
              v += vp8dx_decode_bool(br, 145);
            }
          } else {
            uint8_t* tab;
            int bit1 = vp8dx_decode_bool(br, p[8]);
            int bit0 = vp8dx_decode_bool(br, p[9 + bit1]);
            int cat = 2 * bit1 + bit0;
            v = 0;
            for (tab = kCat3456[cat]; ((*tab) != 0); ++tab) {
              v += v + vp8dx_decode_bool(br, *tab);
            }
            v += 3 + (8 << cat);
          }
        }
        p = (byte*)&(prob[kBands[n]][2]);
      }
      j = kZigzag[n - 1];

      @out[j] = (short)(GetSigned(br, v));

      if (n == 16 || ((vp8dx_decode_bool(br, p[0])) == 0)) { /* EOB */
        return n;
      }
    }
    if (n == 16) {
      return 16;
    }
  }
}

    internal static int vp8_decode_mb_tokens(VP8D_COMP* dx, MACROBLOCKD* x)
    {
  BOOL_DECODER* bc = (BOOL_DECODER*)(x->current_bc);
  FRAME_CONTEXT* fc = &dx->common.fc;
  byte* eobs = x->eobs;

  int i;
  int nonzeros;
  int eobtotal = 0;

  short* qcoeff_ptr;
  ProbaArray coef_probs;
  ENTROPY_CONTEXT* a_ctx = ((ENTROPY_CONTEXT *)x->above_context);
  ENTROPY_CONTEXT* l_ctx = ((ENTROPY_CONTEXT *)x->left_context);
  ENTROPY_CONTEXT* a;
  ENTROPY_CONTEXT* l;
  int skip_dc = 0;

  qcoeff_ptr = &x->qcoeff[0];

  if ((x->mode_info_context->mbmi.is_4x4) == 0) {
    a = a_ctx + 8;
    l = l_ctx + 8;

    coef_probs = (A3<A11<byte>>*)&(fc->coef_probs[1]);

    nonzeros = GetCoeffs(bc, coef_probs, (*a + *l), 0, qcoeff_ptr + 24 * 16);
    *a = *l = ((byte)((nonzeros > 0) ? 1 : 0));

    eobs[24] = (byte)nonzeros;
    eobtotal += nonzeros - 16;

    coef_probs = (A3<A11<byte>>*)&(fc->coef_probs[0]);
    skip_dc = 1;
  } else {
    coef_probs = (A3<A11<byte>>*)&(fc->coef_probs[3]);
    skip_dc = 0;
  }

  for (i = 0; i < 16; ++i) {
    a = a_ctx + (i & 3);
    l = l_ctx + ((i & 0xc) >> 2);

    nonzeros = GetCoeffs(bc, coef_probs, (*a + *l), skip_dc, qcoeff_ptr);
    *a = *l = ((byte)((nonzeros > 0) ? 1 : 0));

    nonzeros += skip_dc;
    eobs[i] = (byte)nonzeros;
    eobtotal += nonzeros;
    qcoeff_ptr += 16;
  }

  coef_probs = (A3<A11<byte>>*)&(fc->coef_probs[2]);

  a_ctx += 4;
  l_ctx += 4;
  for (i = 16; i < 24; ++i) {
    a = a_ctx + (((i > 19) ? 1 : 0) << 1) + (i & 1);
    l = l_ctx + (((i > 19) ? 1 : 0) << 1) + (((i & 3) > 1) ? 1 : 0);

    nonzeros = GetCoeffs(bc, coef_probs, (*a + *l), 0, qcoeff_ptr);
    *a = *l = ((byte)((nonzeros > 0) ? 1 : 0));

    eobs[i] = (byte)nonzeros;
    eobtotal += nonzeros;
    qcoeff_ptr += 16;
  }

  return eobtotal;
}
}
