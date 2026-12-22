/*
 * Copyright @ 2015 Atlassian Pty Ltd
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *     http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */
/*
 * WARNING: The use of G.729 may require a license fee and/or royalty fee in
 * some countries and is licensed by
 * <a href="http://www.sipro.com">SIPRO Lab Telecom</a>.
 */

/**
 * Fixed codebook encoding routines.
 *
 * @author Lubomir Marinov (translation of ITU-T C source code to Java)
 */
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static SIPSorcery.Media.G729Codec.Lanes;

namespace SIPSorcery.Media.G729Codec
{
    internal class AcelpCo
    {

        private int extra;

        /* ITU-T G.729 Software Package Release 2 (November 2006) */
        /*
   ITU-T G.729 Annex C - Reference C code for floating point
                         implementation of G.729
                         Version 1.01 of 15.September.98
*/

        /*
----------------------------------------------------------------------
                    COPYRIGHT NOTICE
----------------------------------------------------------------------
   ITU-T G.729 Annex C ANSI C source code
   Copyright (C) 1998, AT&T, France Telecom, NTT, University of
   Sherbrooke.  All rights reserved.

----------------------------------------------------------------------
*/

        /*
 File : ACELP_CO.C
 Used for the floating point version of G.729 main body
 (not for G.729A)
*/

        /**
 *
 * @param x             (i)     :Target vector
 * @param h             (i)     :Impulse response of filters
 * @param t0            (i)     :Pitch lag
 * @param pitch_sharp   (i)     :Last quantized pitch gain
 * @param i_subfr       (i)     :Indicator of 1st subframe,
 * @param code          (o)     :Innovative codebook
 * @param y             (o)     :Filtered innovative codebook
 * @param sign          (o)     :Signs of 4 pulses
 * @return              index of pulses positions
 */

        public int ACELP_codebook(
            float[] x,
            float[] h,
            int t0,
            float pitch_sharp,
            int i_subfr,
            float[] code,
            float[] y,
            IntReference sign
        )
        {
            var DIM_RR = Ld8k.DIM_RR;
            var L_SUBFR = Ld8k.L_SUBFR;

            int i, index;
            Span<float> dn = stackalloc float[L_SUBFR];
            Span<float> rr = stackalloc float[DIM_RR];

            /*----------------------------------------------------------------*
    * Include fixed-gain pitch contribution into impulse resp. h[]    *
    * Find correlations of h[] needed for the codebook search.        *
    *-----------------------------------------------------------------*/

            if (t0 < L_SUBFR)
                for (i = t0; i < L_SUBFR; i++)
                    h[i] += pitch_sharp * h[i - t0];

            cor_h(h, rr);

            /*----------------------------------------------------------------*
    * Compute correlation of target vector with impulse response.     *
    *-----------------------------------------------------------------*/

            CorFunc.cor_h_x(h, x, dn); /* backward filtered target vector dn */

            /*----------------------------------------------------------------*
    * Find innovative codebook.                                       *
    *-----------------------------------------------------------------*/

            index = d4i40_17(dn, rr, h, code, y, sign, i_subfr);

            /*------------------------------------------------------*
    * - Add the fixed-gain pitch contribution to code[].    *
    *-------------------------------------------------------*/

            if (t0 < L_SUBFR)
                for (i = t0; i < L_SUBFR; i++)
                    code[i] += pitch_sharp * code[i - t0];

            return index;
        }

        /**
 * Compute  correlations of h[]  needed for the codebook search.
 *
 * @param h     (i) :Impulse response of filters
 * @param rr    (o) :Correlations of H[]
 */
        private void cor_h(
            float[] h,
            Span<float> rr
        )
        {
            var MSIZE = Ld8k.MSIZE;
            var NB_POS = Ld8k.NB_POS;
            var STEP = Ld8k.STEP;

            int rri0i0, rri1i1, rri2i2, rri3i3, rri4i4;
            int rri0i1, rri0i2, rri0i3, rri0i4;
            int rri1i2, rri1i3, rri1i4;
            int rri2i3, rri2i4;

            int p0, p1, p2, p3, p4;

            int ptr_hd, ptr_hf, ptr_h1, ptr_h2;
            float cor;
            int i, k, ldec, l_fin_sup, l_fin_inf;

            /* Init pointers */
            rri0i0 = 0;
            rri1i1 = rri0i0 + NB_POS;
            rri2i2 = rri1i1 + NB_POS;
            rri3i3 = rri2i2 + NB_POS;
            rri4i4 = rri3i3 + NB_POS;
            rri0i1 = rri4i4 + NB_POS;
            rri0i2 = rri0i1 + MSIZE;
            rri0i3 = rri0i2 + MSIZE;
            rri0i4 = rri0i3 + MSIZE;
            rri1i2 = rri0i4 + MSIZE;
            rri1i3 = rri1i2 + MSIZE;
            rri1i4 = rri1i3 + MSIZE;
            rri2i3 = rri1i4 + MSIZE;
            rri2i4 = rri2i3 + MSIZE;

            /*------------------------------------------------------------*
  * Compute rri0i0[], rri1i1[], rri2i2[], rri3i3 and rri4i4[]  *
  *------------------------------------------------------------*/

            p0 = rri0i0 + NB_POS - 1; /* Init pointers to last position of rrixix[] */
            p1 = rri1i1 + NB_POS - 1;
            p2 = rri2i2 + NB_POS - 1;
            p3 = rri3i3 + NB_POS - 1;
            p4 = rri4i4 + NB_POS - 1;

            ptr_h1 = 0;
            cor = 0.0f;
            for (i = 0; i < NB_POS; i++)
            {
                cor += h[ptr_h1] * h[ptr_h1];
                ptr_h1++;
                rr[p4] = cor;
                p4--;

                cor += h[ptr_h1] * h[ptr_h1];
                ptr_h1++;
                rr[p3] = cor;
                p3--;

                cor += h[ptr_h1] * h[ptr_h1];
                ptr_h1++;
                rr[p2] = cor;
                p2--;

                cor += h[ptr_h1] * h[ptr_h1];
                ptr_h1++;
                rr[p1] = cor;
                p1--;

                cor += h[ptr_h1] * h[ptr_h1];
                ptr_h1++;
                rr[p0] = cor;
                p0--;
            }

            /*-----------------------------------------------------------------*
  * Compute elements of: rri2i3[], rri1i2[], rri0i1[] and rri0i4[]  *
  *-----------------------------------------------------------------*/

            l_fin_sup = MSIZE - 1;
            l_fin_inf = l_fin_sup - 1;
            ldec = NB_POS + 1;

            ptr_hd = 0;
            ptr_hf = ptr_hd + 1;

            for (k = 0; k < NB_POS; k++)
            {

                p3 = rri2i3 + l_fin_sup;
                p2 = rri1i2 + l_fin_sup;
                p1 = rri0i1 + l_fin_sup;
                p0 = rri0i4 + l_fin_inf;
                cor = 0.0f;
                ptr_h1 = ptr_hd;
                ptr_h2 = ptr_hf;

                for (i = k + 1; i < NB_POS; i++)
                {

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p3] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p2] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p1] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p0] = cor;

                    p3 -= ldec;
                    p2 -= ldec;
                    p1 -= ldec;
                    p0 -= ldec;
                }

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p3] = cor;

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p2] = cor;

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p1] = cor;

                l_fin_sup -= NB_POS;
                l_fin_inf--;
                ptr_hf += STEP;
            }

            /*---------------------------------------------------------------------*
  * Compute elements of: rri2i4[], rri1i3[], rri0i2[], rri1i4[], rri0i3 *
  *---------------------------------------------------------------------*/

            ptr_hd = 0;
            ptr_hf = ptr_hd + 2;
            l_fin_sup = MSIZE - 1;
            l_fin_inf = l_fin_sup - 1;
            for (k = 0; k < NB_POS; k++)
            {

                p4 = rri2i4 + l_fin_sup;
                p3 = rri1i3 + l_fin_sup;
                p2 = rri0i2 + l_fin_sup;
                p1 = rri1i4 + l_fin_inf;
                p0 = rri0i3 + l_fin_inf;

                cor = 0.0f;
                ptr_h1 = ptr_hd;
                ptr_h2 = ptr_hf;
                for (i = k + 1; i < NB_POS; i++)
                {

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p4] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p3] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p2] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p1] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p0] = cor;

                    p4 -= ldec;
                    p3 -= ldec;
                    p2 -= ldec;
                    p1 -= ldec;
                    p0 -= ldec;
                }

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p4] = cor;

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p3] = cor;

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p2] = cor;

                l_fin_sup -= NB_POS;
                l_fin_inf--;
                ptr_hf += STEP;
            }

            /*----------------------------------------------------------------------*
  * Compute elements of: rri1i4[], rri0i3[], rri2i4[], rri1i3[], rri0i2  *
  *----------------------------------------------------------------------*/

            ptr_hd = 0;
            ptr_hf = ptr_hd + 3;
            l_fin_sup = MSIZE - 1;
            l_fin_inf = l_fin_sup - 1;
            for (k = 0; k < NB_POS; k++)
            {

                p4 = rri1i4 + l_fin_sup;
                p3 = rri0i3 + l_fin_sup;
                p2 = rri2i4 + l_fin_inf;
                p1 = rri1i3 + l_fin_inf;
                p0 = rri0i2 + l_fin_inf;

                ptr_h1 = ptr_hd;
                ptr_h2 = ptr_hf;
                cor = 0.0f;
                for (i = k + 1; i < NB_POS; i++)
                {

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p4] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p3] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p2] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p1] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p0] = cor;

                    p4 -= ldec;
                    p3 -= ldec;
                    p2 -= ldec;
                    p1 -= ldec;
                    p0 -= ldec;
                }

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p4] = cor;

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p3] = cor;

                l_fin_sup -= NB_POS;
                l_fin_inf--;
                ptr_hf += STEP;
            }

            /*----------------------------------------------------------------------*
  * Compute elements of: rri0i4[], rri2i3[], rri1i2[], rri0i1[]          *
  *----------------------------------------------------------------------*/

            ptr_hd = 0;
            ptr_hf = ptr_hd + 4;
            l_fin_sup = MSIZE - 1;
            l_fin_inf = l_fin_sup - 1;
            for (k = 0; k < NB_POS; k++)
            {

                p3 = rri0i4 + l_fin_sup;
                p2 = rri2i3 + l_fin_inf;
                p1 = rri1i2 + l_fin_inf;
                p0 = rri0i1 + l_fin_inf;

                ptr_h1 = ptr_hd;
                ptr_h2 = ptr_hf;
                cor = 0.0f;
                for (i = k + 1; i < NB_POS; i++)
                {

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p3] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p2] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p1] = cor;

                    cor += h[ptr_h1] * h[ptr_h2];
                    ptr_h1++;
                    ptr_h2++;
                    rr[p0] = cor;

                    p3 -= ldec;
                    p2 -= ldec;
                    p1 -= ldec;
                    p0 -= ldec;
                }

                cor += h[ptr_h1] * h[ptr_h2];
                ptr_h1++;
                ptr_h2++;
                rr[p3] = cor;

                l_fin_sup -= NB_POS;
                l_fin_inf--;
                ptr_hf += STEP;
            }
        }

        /**
 * Algebraic codebook search 17 bits; 4 pulses 40 sampleframe
 *
 * @param dn        (i) : backward filtered target vector
 * @param rr        (i) : autocorrelations of impulse response h[]
 * @param h         (i) : impulse response of filters
 * @param cod       (o) : selected algebraic codeword
 * @param y         (o) : output: selected algebraic codeword
 * @param signs     (o) : signs of 4 pulses
 * @param i_subfr   (i) subframe flag
 * @return          pulse positions
 */
        private int d4i40_17(
            Span<float> dn,
            Span<float> rr,
            float[] h,
            float[] cod,
            float[] y,
            IntReference signs,
            int i_subfr
        )
        {
            var L_SUBFR = Ld8k.L_SUBFR;
            var MAX_TIME = Ld8k.MAX_TIME;
            var MSIZE = Ld8k.MSIZE;
            var NB_POS = Ld8k.NB_POS;
            var STEP = Ld8k.STEP;
            var THRESHFCB = Ld8k.THRESHFCB;

            /*
  * The code length is 40, containing 4 nonzero pulses i0, i1, i2, i3.
  * with pulse spacings of step = 5
  * Each pulses can have 8 possible positions (positive or negative):
  *
  * i0 (+-1) : 0, 5, 10, 15, 20, 25, 30, 35
  * i1 (+-1) : 1, 6, 11, 16, 21, 26, 31, 36
  * i2 (+-1) : 2, 7, 12, 17, 22, 27, 32, 37
  * i3 (+-1) : 3, 8, 13, 18, 23, 28, 33, 38
  *            4, 9, 14, 19, 24, 29, 34, 39
  *---------------------------------------------------------------------------
 */
            int i0, i1, i2, i3, ip0, ip1, ip2, ip3;
            int i, j, time;
            float ps0, ps1, ps2, alp0, alp1, alp2;
            float psc, alpha;
            float average, max0, max1, max2, thres;
            Span<float> p_sign = stackalloc float[L_SUBFR];

            int rri0i0, rri1i1, rri2i2, rri3i3, rri4i4;
            int rri0i1, rri0i2, rri0i3, rri0i4;
            int rri1i2, rri1i3, rri1i4;
            int rri2i3, rri2i4;

            int ptr_ri0i0, ptr_ri1i1;
            int ptr_ri0i1, ptr_ri0i2, ptr_ri0i3, ptr_ri0i4;
            int ptr_ri1i2, ptr_ri1i3, ptr_ri1i4;
            int ptr_ri2i3, ptr_ri2i4;

            /* Init pointers */

            rri0i0 = 0;
            rri1i1 = rri0i0 + NB_POS;
            rri2i2 = rri1i1 + NB_POS;
            rri3i3 = rri2i2 + NB_POS;
            rri4i4 = rri3i3 + NB_POS;

            rri0i1 = rri4i4 + NB_POS;
            rri0i2 = rri0i1 + MSIZE;
            rri0i3 = rri0i2 + MSIZE;
            rri0i4 = rri0i3 + MSIZE;
            rri1i2 = rri0i4 + MSIZE;
            rri1i3 = rri1i2 + MSIZE;
            rri1i4 = rri1i3 + MSIZE;
            rri2i3 = rri1i4 + MSIZE;
            rri2i4 = rri2i3 + MSIZE;

            /*-----------------------------------------------------------------------*
    * Reset max_time for 1st subframe.                                      *
    *-----------------------------------------------------------------------*
    */
            if (i_subfr == 0) extra = 30;

            /*----------------------------------------------------------------------*
    * Chose the signs of the impulses.                                      *
    *-----------------------------------------------------------------------*/

            for (i = 0; i < L_SUBFR; i++)
                if (dn[i] >= 0.0f)
                {
                    p_sign[i] = 1.0f;
                }
                else
                {
                    p_sign[i] = -1.0f;
                    dn[i] = -dn[i];
                }

            /*-------------------------------------------------------------------*
     * - Compute the search threshold after three pulses                 *
     *-------------------------------------------------------------------*/

            average = dn[0] + dn[1] + dn[2];
            max0 = dn[0];
            max1 = dn[1];
            max2 = dn[2];
            for (i = 5; i < L_SUBFR; i += STEP)
            {
                average += dn[i] + dn[i + 1] + dn[i + 2];
                if (dn[i] > max0) max0 = dn[i];
                if (dn[i + 1] > max1) max1 = dn[i + 1];
                if (dn[i + 2] > max2) max2 = dn[i + 2];
            }

            max0 += max1 + max2;
            average *= 0.125f; /* 1/8 */
            thres = average + (max0 - average) * THRESHFCB;

            // The third pulse's track and the fourth pulse's two, each eight positions in a row, for the search below.
            Span<float> dn2 = stackalloc float[NB_POS];
            Span<float> dn3 = stackalloc float[NB_POS];
            Span<float> dn4 = stackalloc float[NB_POS];
            Span<float> ps2s = stackalloc float[NB_POS];
            Span<float> alp2s = stackalloc float[NB_POS];
            Span<int> aboveThres = stackalloc int[NB_POS];
            Span<float> pair3 = stackalloc float[NB_POS];
            Span<float> pair4 = stackalloc float[NB_POS];
            for (i = 0; i < NB_POS; i++)
            {
                dn2[i] = dn[2 + i * STEP];
                dn3[i] = dn[3 + i * STEP];
                dn4[i] = dn[4 + i * STEP];
            }

            /*-------------------------------------------------------------------*
    * Modification of rrixiy to take into account signs.                *
    *-------------------------------------------------------------------*/
            // rr[ix][iy] *= p_sign[ix] * p_sign[iy], one 8 x 8 block for each pair of tracks, a row of
            // vectors at a time; a product of signs is +1 or -1, so each value is the reference's.
            Span<float> trackSigns = stackalloc float[5 * NB_POS];
            for (i = 0; i < L_SUBFR; i++)
                trackSigns[(i % STEP) * NB_POS + i / STEP] = p_sign[i];
            var track0 = trackSigns.Slice(0, NB_POS);
            var track1 = trackSigns.Slice(1 * NB_POS, NB_POS);
            var track2 = trackSigns.Slice(2 * NB_POS, NB_POS);
            var track3 = trackSigns.Slice(3 * NB_POS, NB_POS);
            var track4 = trackSigns.Slice(4 * NB_POS, NB_POS);
            apply_signs(rr.Slice(rri0i1, MSIZE), track0, track1);
            apply_signs(rr.Slice(rri0i2, MSIZE), track0, track2);
            apply_signs(rr.Slice(rri0i3, MSIZE), track0, track3);
            apply_signs(rr.Slice(rri0i4, MSIZE), track0, track4);
            apply_signs(rr.Slice(rri1i2, MSIZE), track1, track2);
            apply_signs(rr.Slice(rri1i3, MSIZE), track1, track3);
            apply_signs(rr.Slice(rri1i4, MSIZE), track1, track4);
            apply_signs(rr.Slice(rri2i3, MSIZE), track2, track3);
            apply_signs(rr.Slice(rri2i4, MSIZE), track2, track4);

            /*-------------------------------------------------------------------*
  * Search the optimum positions of the four  pulses which maximize   *
  *     square(correlation) / energy                                  *
  * The search is performed in four  nested loops. At each loop, one  *
  * pulse contribution is added to the correlation and energy.        *
  *                                                                   *
  * The fourth loop is entered only if the correlation due to the     *
  *  contribution of the first three pulses exceeds the preset        *
  *  threshold.                                                       *
  *-------------------------------------------------------------------*/

            /* Default values */

            ip0 = 0;
            ip1 = 1;
            ip2 = 2;
            ip3 = 3;
            psc = 0.0f;
            alpha = 1000000.0f;
            time = MAX_TIME + extra;

            /* Four loops to search innovation code. */
            ptr_ri0i0 = rri0i0; /* Init. pointers that depend on first loop */
            ptr_ri0i1 = rri0i1;
            ptr_ri0i2 = rri0i2;
            ptr_ri0i3 = rri0i3;
            ptr_ri0i4 = rri0i4;

            for (i0 = 0; i0 < L_SUBFR; i0 += STEP) /* first pulse loop  */
            {
                ps0 = dn[i0];
                alp0 = rr[ptr_ri0i0];
                ptr_ri0i0++;

                ptr_ri1i1 = rri1i1; /* Init. pointers that depend on second loop */
                ptr_ri1i2 = rri1i2;
                ptr_ri1i3 = rri1i3;
                ptr_ri1i4 = rri1i4;

                for (i1 = 1; i1 < L_SUBFR; i1 += STEP) /* second pulse loop */
                {
                    ps1 = ps0 + dn[i1];
                    alp1 = alp0 + rr[ptr_ri1i1] + 2.0f * rr[ptr_ri0i1];
                    ptr_ri1i1++;
                    ptr_ri0i1++;

                    // Without a third pulse above the threshold the fourth loop is never entered.
                    if (!AnyAbove(ps1, dn2, thres))
                    {
                        ptr_ri1i2 += NB_POS;
                        ptr_ri1i3 += NB_POS;
                        ptr_ri1i4 += NB_POS;
                        continue;
                    }

                    // The third pulse's eight positions, each lane in the reference's order, then the
                    // positions above the threshold listed in order without a branch for each: the
                    // fourth loop goes through them as the reference does.
                    ThirdPulse(ps1, alp1, dn2, rr.Slice(rri2i2, NB_POS), rr.Slice(ptr_ri0i2, NB_POS),
                        rr.Slice(ptr_ri1i2, NB_POS), ps2s, alp2s);
                    int above = 0;
                    for (int k = 0; k < NB_POS; k++)
                    {
                        aboveThres[above] = k;
                        above += ps2s[k] > thres ? 1 : 0;
                    }
                    ptr_ri1i2 += NB_POS;

                    // rr[i1][i3] + rr[i0][i3], the first sum in the fourth pulse's energy, is the same
                    // for every third pulse: worked out once here, in the reference's order.
                    if (above > 0)
                    {
                        add(rr.Slice(ptr_ri1i3, NB_POS), rr.Slice(ptr_ri0i3, NB_POS), pair3);
                        add(rr.Slice(ptr_ri1i4, NB_POS), rr.Slice(ptr_ri0i4, NB_POS), pair4);
                    }

                    for (int a = 0; a < above; a++)
                    {
                        int k = aboveThres[a];
                        i2 = 2 + k * STEP;
                        ps2 = ps2s[k];
                        alp2 = alp2s[k];
                        ptr_ri2i3 = rri2i3 + k * NB_POS;
                        ptr_ri2i4 = rri2i4 + k * NB_POS;
                        {
                            i3 = FourthPulse(ps2, alp2, dn3, rr.Slice(rri3i3, NB_POS), pair3,
                                rr.Slice(ptr_ri2i3, NB_POS), ref psc, ref alpha);
                            if (i3 >= 0)
                            {
                                ip0 = i0;
                                ip1 = i1;
                                ip2 = i2;
                                ip3 = 3 + i3 * STEP;
                            }

                            i3 = FourthPulse(ps2, alp2, dn4, rr.Slice(rri4i4, NB_POS), pair4,
                                rr.Slice(ptr_ri2i4, NB_POS), ref psc, ref alpha);
                            if (i3 >= 0)
                            {
                                ip0 = i0;
                                ip1 = i1;
                                ip2 = i2;
                                ip3 = 4 + i3 * STEP;
                            }

                            time--;
                            if (time <= 0) goto end_search; /* Maximum time finish */
                        }
                    } /* end of for i2 = */

                    ptr_ri1i3 += NB_POS;
                    ptr_ri1i4 += NB_POS;

                } /* end of for i1 = */

                ptr_ri0i2 += NB_POS;
                ptr_ri0i3 += NB_POS;
                ptr_ri0i4 += NB_POS;

            } /* end of for i0 = */

            end_search:

            extra = time;

            /* Find the codeword corresponding to the selected positions */

            for (i = 0; i < L_SUBFR; i++) cod[i] = 0.0f;
            cod[ip0] = p_sign[ip0];
            cod[ip1] = p_sign[ip1];
            cod[ip2] = p_sign[ip2];
            cod[ip3] = p_sign[ip3];

            /* find the filtered codeword */

            for (i = 0; i < L_SUBFR; i++) y[i] = 0.0f;

            if (p_sign[ip0] > 0.0f)
                for (i = ip0, j = 0; i < L_SUBFR; i++, j++)
                    y[i] = h[j];
            else
                for (i = ip0, j = 0; i < L_SUBFR; i++, j++)
                    y[i] = -h[j];

            if (p_sign[ip1] > 0.0f)
                for (i = ip1, j = 0; i < L_SUBFR; i++, j++)
                    y[i] = y[i] + h[j];
            else
                for (i = ip1, j = 0; i < L_SUBFR; i++, j++)
                    y[i] = y[i] - h[j];

            if (p_sign[ip2] > 0.0f)
                for (i = ip2, j = 0; i < L_SUBFR; i++, j++)
                    y[i] = y[i] + h[j];
            else
                for (i = ip2, j = 0; i < L_SUBFR; i++, j++)
                    y[i] = y[i] - h[j];

            if (p_sign[ip3] > 0.0f)
                for (i = ip3, j = 0; i < L_SUBFR; i++, j++)
                    y[i] = y[i] + h[j];
            else
                for (i = ip3, j = 0; i < L_SUBFR; i++, j++)
                    y[i] = y[i] - h[j];

            /* find codebook index;  4 bit signs + 13 bit positions */

            i = 0;
            if (p_sign[ip0] > 0.0f) i += 1;
            if (p_sign[ip1] > 0.0f) i += 2;
            if (p_sign[ip2] > 0.0f) i += 4;
            if (p_sign[ip3] > 0.0f) i += 8;
            signs.value = i;

            ip0 = ip0 / 5;
            ip1 = ip1 / 5;
            ip2 = ip2 / 5;
            j = ip3 % 5 - 3;
            ip3 = ((ip3 / 5) << 1) + j;

            i = ip0 + (ip1 << 3) + (ip2 << 6) + (ip3 << 9);

            return i;
        }

        /// <summary>
        /// The search over the fourth pulse's eight positions on one track. Each position's
        /// correlation and energy are worked out with the same operations, in the same order, as the
        /// reference, so the result is the same to the bit. Most positions do not beat the best so
        /// far: vectors test several at once against it, and the positions are only gone through one
        /// by one, as the reference does, from the first group where one of them wins.
        /// </summary>
        /// <returns>The last position that improved the criterion, or -1 if none did.</returns>
        private static int FourthPulse(float ps2, float alp2, ReadOnlySpan<float> dn, ReadOnlySpan<float> rr33,
            ReadOnlySpan<float> rr13rr03, ReadOnlySpan<float> rr23, ref float psc, ref float alpha)
        {
            const int positions = 8;
            int k = 0;

            if (Vector.IsHardwareAccelerated && Vector<float>.Count <= positions)
            {
                int width = Vector<float>.Count;
                var vps2 = new Vector<float>(ps2);
                var valp2 = new Vector<float>(alp2);
                var two = new Vector<float>(2.0f);
                var vpsc = new Vector<float>(psc);
                var valpha = new Vector<float>(alpha);
                for (; k + width <= positions; k += width)
                {
                    var ps3 = vps2 + load_unchecked(dn, k);
                    var alp3 = valp2 + load_unchecked(rr33, k) + two * (load_unchecked(rr13rr03, k) + load_unchecked(rr23, k));
                    if (Vector.GreaterThanAny(ps3 * ps3 * valpha, vpsc * alp3))
                    {
                        break;
                    }
                }
            }

            int best = -1;
            for (; k < positions; k++)
            {
                float ps3 = ps2 + dn[k];
                float alp3 = alp2 + rr33[k] + 2.0f * (rr13rr03[k] + rr23[k]);
                float ps3c = ps3 * ps3;
                if (ps3c * alpha > psc * alp3)
                {
                    psc = ps3c;
                    alpha = alp3;
                    best = k;
                }
            }
            return best;
        }

        /// <summary>sum[k] = a[k] + b[k] over eight positions.</summary>
        private static void add(ReadOnlySpan<float> a, ReadOnlySpan<float> b, Span<float> sum)
        {
            const int positions = 8;
            int k = 0;
            if (Vector.IsHardwareAccelerated && Vector<float>.Count <= positions)
            {
                for (; k + Vector<float>.Count <= positions; k += Vector<float>.Count)
                    store(sum, k, load_unchecked(a, k) + load_unchecked(b, k));
            }
            for (; k < positions; k++)
                sum[k] = a[k] + b[k];
        }

        /// <summary>
        /// block[r * 8 + c] *= rows[r] * columns[c] over an 8 x 8 block, the signs' product first, as the
        /// reference does it.
        /// </summary>
        private static void apply_signs(Span<float> block, ReadOnlySpan<float> rows, ReadOnlySpan<float> columns)
        {
            const int positions = 8;
            int width = Vector<float>.Count;
            if (Vector.IsHardwareAccelerated && positions % width == 0)
            {
                var vectors = MemoryMarshal.Cast<float, Vector<float>>(block);
                Span<Vector<float>> columnSigns = stackalloc Vector<float>[positions / width];
                for (int v = 0; v < columnSigns.Length; v++)
                    columnSigns[v] = load_unchecked(columns, v * width);
                for (int r = 0, v = 0; r < positions; r++)
                {
                    var rowSign = new Vector<float>(rows[r]);
                    for (int c = 0; c < columnSigns.Length; c++, v++)
                        vectors[v] *= rowSign * columnSigns[c];
                }
                return;
            }

            for (int r = 0; r < positions; r++)
                for (int c = 0; c < positions; c++)
                    block[r * positions + c] *= rows[r] * columns[c];
        }

        /// <summary>
        /// The correlation and energy with a third pulse at each of its track's eight positions:
        /// ps2 = ps1 + dn[i2] and alp2 = alp1 + rr[i2][i2] + 2 (rr[i0][i2] + rr[i1][i2]), every lane
        /// with the reference's operations in the reference's order.
        /// </summary>
        private static void ThirdPulse(float ps1, float alp1, ReadOnlySpan<float> dn, ReadOnlySpan<float> rr22,
            ReadOnlySpan<float> rr02, ReadOnlySpan<float> rr12, Span<float> ps2, Span<float> alp2)
        {
            const int positions = 8;
            int k = 0;
            if (Vector.IsHardwareAccelerated && Vector<float>.Count <= positions)
            {
                int width = Vector<float>.Count;
                var vps1 = new Vector<float>(ps1);
                var valp1 = new Vector<float>(alp1);
                var two = new Vector<float>(2.0f);
                for (; k + width <= positions; k += width)
                {
                    store(ps2, k, vps1 + load_unchecked(dn, k));
                    store(alp2, k, valp1 + load_unchecked(rr22, k) + two * (load_unchecked(rr02, k) + load_unchecked(rr12, k)));
                }
            }
            for (; k < positions; k++)
            {
                ps2[k] = ps1 + dn[k];
                alp2[k] = alp1 + rr22[k] + 2.0f * (rr02[k] + rr12[k]);
            }
        }

        /// <summary>
        /// Whether the correlation with a third pulse, ps1 + dn[i2], is above the threshold at one of
        /// its track's eight positions at least: the same sum, in the same precision, as the search.
        /// </summary>
        private static bool AnyAbove(float ps1, ReadOnlySpan<float> dn2, float thres)
        {
            const int positions = 8;
            int k = 0;
            if (Vector.IsHardwareAccelerated && Vector<float>.Count <= positions)
            {
                int width = Vector<float>.Count;
                var vps1 = new Vector<float>(ps1);
                var vthres = new Vector<float>(thres);
                for (; k + width <= positions; k += width)
                {
                    if (Vector.GreaterThanAny(vps1 + load_unchecked(dn2, k), vthres))
                    {
                        return true;
                    }
                }
            }
            for (; k < positions; k++)
            {
                if (ps1 + dn2[k] > thres)
                {
                    return true;
                }
            }
            return false;
        }
    }
}