//-----------------------------------------------------------------------------
// Filename: encodemv.cs
//
// Description: Port of:
//  - vp8/encoder/encodemv.h
//  - vp8/encoder/encodemv.c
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

internal static unsafe partial class encodemv
{
    // ---- encodemv.h ----

    // ---- encodemv.c ----

    private static void encode_mvcomponent(vp8_writer* w, int v, MV_CONTEXT* mvc)
    {
  vp8_prob* p = mvc->prob;
  int x = v < 0 ? -v : v;

  if (x < mvnum_short) { /* Small */
    vp8_encode_bool(w, 0, p[mvpis_short]);
    vp8_treed_write(w, vp8_small_mvtree, p + MVPshort, x, 3);

    if (x == 0) return; /* no sign bit */
  } else {          /* Large */
    int i = 0;

    vp8_encode_bool(w, 1, p[mvpis_short]);

    do {
      vp8_encode_bool(w, (x >> i) & 1, p[MVPbits + i]);
    } while (++i < 3);

    i = mvlong_width - 1; /* Skip bit 3, which is sometimes implicit */

    do {
      vp8_encode_bool(w, (x >> i) & 1, p[MVPbits + i]);
    } while (--i > 3);

    if ((x & 0xFFF0) != 0) vp8_encode_bool(w, (x >> 3) & 1, p[MVPbits + 3]);
  }

  vp8_encode_bool(w, ((v < 0) ? 1 : 0), p[MVPsign]);
}
    internal static void vp8_encode_motion_vector(vp8_writer* w, MV* mv, MV_CONTEXT* mvc)
    {

  encode_mvcomponent(w, mv->row >> 1, &mvc[0]);
  encode_mvcomponent(w, mv->col >> 1, &mvc[1]);
}

    private static uint cost_mvcomponent(int v, MV_CONTEXT* mvc)
    {
  vp8_prob* p = mvc->prob;
  int x = v;
  uint cost;

  if (x < mvnum_short) {
    cost = (uint)((vp8_prob_cost[p[mvpis_short]]) +
           vp8_treed_cost(vp8_small_mvtree, p + MVPshort, x, 3));

    if (x == 0) return cost;
  } else {
    int i = 0;
    cost = (vp8_prob_cost[(255 - (p[mvpis_short]))]);

    do {
      cost += (vp8_prob_cost[(( (x >> i) & 1) != 0) ? (255 - (p[MVPbits + i])) : (p[MVPbits + i])]);

    } while (++i < 3);

    i = mvlong_width - 1; /* Skip bit 3, which is sometimes implicit */

    do {
      cost += (vp8_prob_cost[(( (x >> i) & 1) != 0) ? (255 - (p[MVPbits + i])) : (p[MVPbits + i])]);

    } while (--i > 3);

    if ((x & 0xFFF0) != 0) cost += (vp8_prob_cost[(( (x >> 3) & 1) != 0) ? (255 - (p[MVPbits + 3])) : (p[MVPbits + 3])]);
  }

  return cost; /* + vp8_cost_bit( p [MVPsign], v < 0); */
}

    internal static void vp8_build_component_cost_table(int** mvcost, MV_CONTEXT* mvc, int* mvc_flag)
    {
  int i = 1;
  uint cost0 = 0;
  uint cost1 = 0;

  ;

  i = 1;

  if (mvc_flag[0] != 0) {
    mvcost[0][0] = (int)(cost_mvcomponent(0, &mvc[0]));

    do {
      cost0 = cost_mvcomponent(i, &mvc[0]);

      mvcost[0][i] = (int)(cost0 + (vp8_prob_cost[mvc[0].prob[MVPsign]]));
      mvcost[0][-i] = (int)(cost0 + (vp8_prob_cost[(255 - (mvc[0].prob[MVPsign]))]));
    } while (++i <= mv_max);
  }

  i = 1;

  if (mvc_flag[1] != 0) {
    mvcost[1][0] = (int)(cost_mvcomponent(0, &mvc[1]));

    do {
      cost1 = cost_mvcomponent(i, &mvc[1]);

      mvcost[1][i] = (int)(cost1 + (vp8_prob_cost[mvc[1].prob[MVPsign]]));
      mvcost[1][-i] = (int)(cost1 + (vp8_prob_cost[(255 - (mvc[1].prob[MVPsign]))]));
    } while (++i <= mv_max);
  }
}

    /* Motion vector probability table update depends on benefit.
     * Small correction allows for the fact that an update to an MV probability
     * may have benefit in subsequent frames as well as the current one.
     */
    private const int MV_PROB_UPDATE_CORRECTION = -1;

    private static void calc_prob(vp8_prob* p, uint* ct)
    {
  uint tot = ct[0] + ct[1];

  if (tot != 0) {
    vp8_prob x = (byte)(((ct[0] * 255) / tot) & ~1u);
    *p = (byte)((x != 0) ? x : 1);
  }
}

    private static void update(vp8_writer* w, uint* ct, vp8_prob* cur_p, vp8_prob new_p, vp8_prob update_p, int* updated)
    {
  int cur_b = (int)(vp8_cost_branch(ct, *cur_p));
  int new_b = (int)(vp8_cost_branch(ct, new_p));
  int cost = (int)(7 + MV_PROB_UPDATE_CORRECTION +
      (((vp8_prob_cost[(255 - (update_p))]) - (vp8_prob_cost[update_p]) + 128) >> 8));

  if (cur_b - new_b > cost) {
    *cur_p = new_p;
    vp8_encode_bool(w, 1, update_p);
    vp8_encode_value(w, new_p >> 1, 7);
    *updated = 1;

  } else
    vp8_encode_bool(w, 0, update_p);
}

    private static void write_component_probs(vp8_writer* w, MV_CONTEXT* cur_mvc, MV_CONTEXT* default_mvc_, MV_CONTEXT* update_mvc, uint* events, uint rc, int* updated)
    {
  vp8_prob* p = stackalloc vp8_prob[mvnum_short-1];
  vp8_prob* Pcur = cur_mvc->prob;
  vp8_prob* default_mvc = default_mvc_->prob;
  vp8_prob* Pupdate = update_mvc->prob;
  uint* is_short_ct = stackalloc uint[2]; uint* sign_ct = stackalloc uint[2];

  A2<uint>* bit_ct = stackalloc A2<uint>[mvlong_width];

  uint* short_ct = stackalloc uint[mvnum_short];
  A2<uint>* short_bct = stackalloc A2<uint>[mvnum_short-1];

  vp8_prob* Pnew = stackalloc vp8_prob[MVPcount];

  _ = rc;
  do {                                         
    Debug.Assert(sizeof(vp8_prob) == sizeof(vp8_prob)); 
    memcpy(Pnew,  default_mvc, ( MVPcount) * sizeof(vp8_prob));   
  } while (0 != 0);

  memset(is_short_ct, 0, (2 * sizeof(uint)));
  memset(sign_ct, 0, (2 * sizeof(uint)));
  memset(bit_ct, 0, (20 * sizeof(uint)));
  memset(short_ct, 0, (8 * sizeof(uint)));
  memset(short_bct, 0, (14 * sizeof(uint)));

  /* j=0 */
  {
    int c = (int)events[mv_max];

    is_short_ct[0] += unchecked((uint)c); /* Short vector */
    short_ct[0] += unchecked((uint)c);    /* Magnitude distribution */
  }

  /* j: 1 ~ mv_max (1023) */
  {
    int j = 1;

    do {
      int c1 = (int)events[mv_max + j]; /* positive */
      int c2 = (int)events[mv_max - j]; /* negative */
      int c = c1 + c2;
      int a = j;

      sign_ct[0] += unchecked((uint)c1);
      sign_ct[1] += unchecked((uint)c2);

      if (a < mvnum_short) {
        is_short_ct[0] += unchecked((uint)c); /* Short vector */
        short_ct[a] += unchecked((uint)c);    /* Magnitude distribution */
      } else {
        int k = mvlong_width - 1;
        is_short_ct[1] += unchecked((uint)c); /* Long vector */

        /*  bit 3 not always encoded. */
        do {
          bit_ct[k][(a >> k) & 1] += unchecked((uint)c);

        } while (--k >= 0);
      }
    } while (++j <= mv_max);
  }

  calc_prob(Pnew + mvpis_short, is_short_ct);

  calc_prob(Pnew + MVPsign, sign_ct);

  {
     /* actually only need branch ct */
    int j = 0;

    vp8_tree_probs_from_distribution(8, vp8_small_mvencodings, vp8_small_mvtree,
                                     p, short_bct, short_ct, 256, 1);

    do {
      calc_prob(Pnew + MVPshort + j, (uint*)&short_bct[j]);

    } while (++j < mvnum_short - 1);
  }

  {
    int j = 0;

    do {
      calc_prob(Pnew + MVPbits + j, (uint*)&bit_ct[j]);

    } while (++j < mvlong_width);
  }

  update(w, is_short_ct, Pcur + mvpis_short, Pnew[mvpis_short], *Pupdate++,
         updated);

  update(w, sign_ct, Pcur + MVPsign, Pnew[MVPsign], *Pupdate++, updated);

  {
    vp8_prob* new_p = Pnew + MVPshort;
    vp8_prob* cur_p = Pcur + MVPshort;

    int j = 0;

    do {
      update(w, (uint*)&short_bct[j], cur_p + j, new_p[j], *Pupdate++, updated);

    } while (++j < mvnum_short - 1);
  }

  {
    vp8_prob* new_p = Pnew + MVPbits;
    vp8_prob* cur_p = Pcur + MVPbits;

    int j = 0;

    do {
      update(w, (uint*)&bit_ct[j], cur_p + j, new_p[j], *Pupdate++, updated);

    } while (++j < mvlong_width);
  }
}

    internal static void vp8_write_mvprobs(VP8_COMP* cpi)
    {
  vp8_writer* w = (BOOL_CODER*)&(cpi->bc);
  MV_CONTEXT* mvc = (MV_CONTEXT*)&(cpi->common.fc.mvc);
  int* flags = stackalloc int[2]; memset(flags, 0, 2 * sizeof(int));
  write_component_probs(w, &mvc[0], &vp8_default_mv_context[0],
                        &vp8_mv_update_probs[0], (uint*)&(cpi->mb.MVcount[0]), 0,
                        &flags[0]);
  write_component_probs(w, &mvc[1], &vp8_default_mv_context[1],
                        &vp8_mv_update_probs[1], (uint*)&(cpi->mb.MVcount[1]), 1,
                        &flags[1]);

  if ((flags[0] != 0) || (flags[1] != 0)) {
    vp8_build_component_cost_table(
        (int**)&(cpi->mb.mvcost), ( MV_CONTEXT *)&(cpi->common.fc.mvc), flags);
  }
}
}
