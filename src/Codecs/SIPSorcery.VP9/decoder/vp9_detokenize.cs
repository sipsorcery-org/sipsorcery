//-----------------------------------------------------------------------------
// Filename: vp9_detokenize.cs
//
// Description: Port of:
//  - vp9/decoder/vp9_detokenize.h
//  - vp9/decoder/vp9_detokenize.c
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

internal static unsafe partial class vp9_detokenize
{
    // ---- vp9_detokenize.h ----

    // ---- vp9_detokenize.c ----

    private const int EOB_CONTEXT_NODE = 0;
    private const int ZERO_CONTEXT_NODE = 1;
    private const int ONE_CONTEXT_NODE = 2;

    private static int read_bool(vpx_reader* r, int prob, BD_VALUE* value, int* count, uint* range)
    {
  uint split = (uint)((*range * prob + (256 - prob)) >> CHAR_BIT);
  BD_VALUE bigsplit = (BD_VALUE)split << (((int)sizeof(BD_VALUE) * CHAR_BIT) - CHAR_BIT);

  if (*count < 0) {
    r->value = *value;
    r->count = *count;
    vpx_reader_fill(r);
    *value = r->value;
    *count = r->count;
  }

  if (*value >= bigsplit) {
    *range = *range - split;
    *value = *value - bigsplit;
    {
      int shift = vpx_norm[*range];
      *range <<= shift;
      *value <<= shift;
      *count -= shift;
    }
    return 1;
  }
  *range = split;
  {
    int shift = vpx_norm[*range];
    *range <<= shift;
    *value <<= shift;
    *count -= shift;
  }
  return 0;
}

    private static int read_coeff(vpx_reader* r, vpx_prob* probs, int n, BD_VALUE* value, int* count, uint* range)
    {
  int i; int val = 0;
  for (i = 0; i < n; ++i)
    val = (val << 1) | read_bool(r, probs[i], value, count, range);
  return val;
}

    private static int decode_coefs(MACROBLOCKD* xd, PLANE_TYPE type, tran_low_t* dqcoeff, TX_SIZE tx_size, int16_t* dq, int ctx, int16_t* scan, int16_t* nb, vpx_reader* r)
    {
  FRAME_COUNTS* counts = xd->counts;
  int max_eob = 16 << (tx_size << 1);
  FRAME_CONTEXT* fc = xd->fc;
  int @ref = is_inter_block(xd->mi[0]);
  int band; int c = 0;
  A6<A3<vpx_prob>>* coef_probs = (A6<A3<byte>>*)addr(ref fc->coef_probs[tx_size][type][@ref]);
  vpx_prob* prob;
  A6<A4<uint>>* coef_counts = default;
  A6<uint>* eob_branch_count = default;
  uint8_t* token_cache = stackalloc uint8_t[32*32];
  uint8_t* band_translate = get_band_translate(tx_size);
  int dq_shift = ((tx_size == TX_32X32) ? 1 : 0);
  int v;
  int16_t dqv = dq[0];
  uint8_t* cat6_prob = vp9_cat6_prob;
  int cat6_bits = 14;
  // Keep value, range, and count as locals.  The compiler produces better
  // results with the locals than using r directly.
  BD_VALUE value = r->value;
  uint range = r->range;
  int count = r->count;

  if (counts != null) {
    coef_counts = (A6<A4<uint>>*)addr(ref counts->coef[tx_size][type][@ref]);
    eob_branch_count = (A6<uint>*)addr(ref counts->eob_branch[tx_size][type][@ref]);
  }

  while (c < max_eob) {
    int val = -1;
    band = *band_translate++;
    prob = (byte*)addr(ref coef_probs[band][ctx]);
    if (counts != null) ++eob_branch_count[band][ctx];
    if ((read_bool(r, prob[EOB_CONTEXT_NODE], &value, &count, &range)) == 0) {
      do {                                           
    if (counts != null) ++coef_counts[band][ctx][EOB_MODEL_TOKEN]; 
  } while (0 != 0);
      break;
    }

    while ((read_bool(r, prob[ZERO_CONTEXT_NODE], &value, &count, &range)) == 0) {
      do {                                           
    if (counts != null) ++coef_counts[band][ctx][ZERO_TOKEN]; 
  } while (0 != 0);
      dqv = dq[1];
      token_cache[scan[c]] = 0;
      ++c;
      if (c >= max_eob) {
        r->value = value;
        r->range = range;
        r->count = count;
        return c;  // zero tokens at the end (no eob token)
      }
      ctx = get_coef_context(nb, token_cache, c);
      band = *band_translate++;
      prob = (byte*)addr(ref coef_probs[band][ctx]);
    }

    if ((read_bool(r, prob[ONE_CONTEXT_NODE], &value, &count, &range)) != 0) {
      vpx_prob* p = (byte*)&(vp9_pareto8_full[prob[PIVOT_NODE] - 1]);
      do {                                           
    if (counts != null) ++coef_counts[band][ctx][TWO_TOKEN]; 
  } while (0 != 0);
      if ((read_bool(r, p[0], &value, &count, &range)) != 0) {
        if ((read_bool(r, p[3], &value, &count, &range)) != 0) {
          token_cache[scan[c]] = 5;
          if ((read_bool(r, p[5], &value, &count, &range)) != 0) {
            if ((read_bool(r, p[7], &value, &count, &range)) != 0) {
              val = CAT6_MIN_VAL +
                    read_coeff(r, cat6_prob, cat6_bits, &value, &count, &range);
            } else {
              val = CAT5_MIN_VAL +
                    read_coeff(r, vp9_cat5_prob, 5, &value, &count, &range);
            }
          } else if ((read_bool(r, p[6], &value, &count, &range)) != 0) {
            val = CAT4_MIN_VAL +
                  read_coeff(r, vp9_cat4_prob, 4, &value, &count, &range);
          } else {
            val = CAT3_MIN_VAL +
                  read_coeff(r, vp9_cat3_prob, 3, &value, &count, &range);
          }
        } else {
          token_cache[scan[c]] = 4;
          if ((read_bool(r, p[4], &value, &count, &range)) != 0) {
            val = CAT2_MIN_VAL +
                  read_coeff(r, vp9_cat2_prob, 2, &value, &count, &range);
          } else {
            val = CAT1_MIN_VAL +
                  read_coeff(r, vp9_cat1_prob, 1, &value, &count, &range);
          }
        }
        v = (val * dqv) >> dq_shift;
      } else {
        if ((read_bool(r, p[1], &value, &count, &range)) != 0) {
          token_cache[scan[c]] = 3;
          v = ((3 + read_bool(r, p[2], &value, &count, &range)) * dqv) >>
              dq_shift;
        } else {
          token_cache[scan[c]] = 2;
          v = (2 * dqv) >> dq_shift;
        }
      }
    } else {
      do {                                           
    if (counts != null) ++coef_counts[band][ctx][ONE_TOKEN]; 
  } while (0 != 0);
      token_cache[scan[c]] = 1;
      v = dqv >> dq_shift;
    }
    if ((read_bool(r, 128, &value, &count, &range)) != 0) {
      dqcoeff[scan[c]] = (tran_low_t)(-v);
    } else {
      dqcoeff[scan[c]] = (tran_low_t)v;
    }
    ++c;
    ctx = get_coef_context(nb, token_cache, c);
    dqv = dq[1];
  }

  r->value = value;
  r->range = range;
  r->count = count;
  return c;
}

    private static void get_ctx_shift(MACROBLOCKD* xd, int* ctx_shift_a, int* ctx_shift_l, int x, int y, uint tx_size_in_blocks)
    {
  if ((xd->max_blocks_wide) != 0) {
    if (tx_size_in_blocks + x > xd->max_blocks_wide)
      *ctx_shift_a = (int)((tx_size_in_blocks - (xd->max_blocks_wide - x)) * 8);
  }
  if ((xd->max_blocks_high) != 0) {
    if (tx_size_in_blocks + y > xd->max_blocks_high)
      *ctx_shift_l = (int)((tx_size_in_blocks - (xd->max_blocks_high - y)) * 8);
  }
}

    internal static int vp9_decode_block_tokens(TileWorkerData* twd, int plane, ScanOrder* sc, int x, int y, TX_SIZE tx_size, int seg_id)
    {
  vpx_reader* r = &twd->bit_reader;
  MACROBLOCKD* xd = &twd->xd;
  macroblockd_plane* pd = addr(ref xd->plane[plane]);
  int16_t* dequant = (short*)addr(ref pd->seg_dequant[seg_id]);
  int eob;
  ENTROPY_CONTEXT* a = pd->above_context + x;
  ENTROPY_CONTEXT* l = pd->left_context + y;
  int ctx;
  int ctx_shift_a = 0;
  int ctx_shift_l = 0;

  switch (tx_size) {
    case TX_4X4:
      ctx = ((a[0] != 0) ? 1 : 0);
      ctx += ((l[0] != 0) ? 1 : 0);
      eob = decode_coefs(xd, get_plane_type(plane), pd->dqcoeff, tx_size,
                         dequant, ctx, sc->scan, sc->neighbors, r);
      a[0] = l[0] = ((byte)((eob > 0) ? 1 : 0));
      break;
    case TX_8X8:
      get_ctx_shift(xd, &ctx_shift_a, &ctx_shift_l, x, y, 1 << TX_8X8);
      ctx = ((!((*( uint16_t *)a) == 0)) ? 1 : 0);
      ctx += ((!((*( uint16_t *)l) == 0)) ? 1 : 0);
      eob = decode_coefs(xd, get_plane_type(plane), pd->dqcoeff, tx_size,
                         dequant, ctx, sc->scan, sc->neighbors, r);
      *(uint16_t *)a = (ushort)((((eob > 0) ? 1 : 0) * 0x0101) >> ctx_shift_a);
      *(uint16_t *)l = (ushort)((((eob > 0) ? 1 : 0) * 0x0101) >> ctx_shift_l);
      break;
    case TX_16X16:
      get_ctx_shift(xd, &ctx_shift_a, &ctx_shift_l, x, y, 1 << TX_16X16);
      ctx = ((!((*( uint32_t *)a) == 0)) ? 1 : 0);
      ctx += ((!((*( uint32_t *)l) == 0)) ? 1 : 0);
      eob = decode_coefs(xd, get_plane_type(plane), pd->dqcoeff, tx_size,
                         dequant, ctx, sc->scan, sc->neighbors, r);
      *(uint32_t *)a = (uint)((((eob > 0) ? 1 : 0) * 0x01010101) >> ctx_shift_a);
      *(uint32_t *)l = (uint)((((eob > 0) ? 1 : 0) * 0x01010101) >> ctx_shift_l);
      break;
    case TX_32X32:
      get_ctx_shift(xd, &ctx_shift_a, &ctx_shift_l, x, y, 1 << TX_32X32);
      // NOTE: casting to uint64_t here is safe because the default memory
      // alignment is at least 8 bytes and the TX_32X32 is aligned on 8 byte
      // boundaries.
      ctx = ((!((*( uint64_t *)a) == 0)) ? 1 : 0);
      ctx += ((!((*( uint64_t *)l) == 0)) ? 1 : 0);
      eob = decode_coefs(xd, get_plane_type(plane), pd->dqcoeff, tx_size,
                         dequant, ctx, sc->scan, sc->neighbors, r);
      *(uint64_t *)a = ((ulong)((eob > 0) ? 1 : 0) * 0x0101010101010101UL) >> ctx_shift_a;
      *(uint64_t *)l = ((ulong)((eob > 0) ? 1 : 0) * 0x0101010101010101UL) >> ctx_shift_l;
      break;
    default:
      Debug.Assert(false, "Invalid transform size.");
      eob = 0;
      break;
  }

  return eob;
}
}
