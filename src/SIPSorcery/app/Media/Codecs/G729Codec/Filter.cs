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
 * General filter routines.
 *
 * @author Lubomir Marinov (translation of ITU-T C source code to Java)
 */
using System;

namespace SIPSorcery.Media.G729Codec
{
    internal class Filter
    {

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
 File : FILTER.C
 Used for the floating point version of both
 G.729 main body and G.729A
*/

        /**
 * Convolve vectors x and h and put result in y.
 *
 * @param x         input : input vector x[0:l]
 * @param x_offset  input : input vector offset
 * @param h         input : impulse response or second input h[0:l]
 * @param y         output: x convolved with h , y[0:l]
 * @param l         input : dimension of all vectors
 */

        public static void convolve(
            float[] x,
            int x_offset,
            float[] h,
            Span<float> y,
            int l
        )
        {
            /* zeros followed by h[] */
            Span<float> h_b = stackalloc float[2 * l];
            h.AsSpan(0, l).CopyTo(h_b.Slice(l));

            CorFunc.sums_of_products(x.AsSpan(x_offset, l), h_b, l, -1, y.Slice(0, l));
        }

        /**
 * Filter with synthesis filter 1/A(z).
 *
 * @param a          input : predictor coefficients a[0:m]
 * @param a_offset   input : predictor coefficients a offset
 * @param x          input : excitation signal
 * @param x_offset   input : excitation signal offset
 * @param y          output: filtered output signal
 * @param y_offset   output: filtered output signal offset
 * @param l          input : vector dimension
 * @param mem        in/out: filter memory
 * @param mem_offset input : filter memory ofset
 * @param update     input : 0 = no memory update, 1 = update
 */

        public static void syn_filt(
            float[] a,
            int a_offset,
            float[] x,
            int x_offset,
            float[] y,
            int y_offset,
            int l,
            float[] mem,
            int mem_offset,
            int update
        )
        {
            var L_SUBFR = Ld8k.L_SUBFR;
            var M = Ld8k.M;

            int i, j;

            /* This is usually done by memory allocation (l+m) */
            Span<float> yy_b = stackalloc float[L_SUBFR + M];
            float s;
            int yy, py, pa;
            /* Copy mem[] to yy[] */
            yy = 0; //index instead of pointer
            for (i = 0; i < M; i++) yy_b[yy++] = mem[mem_offset++];

            /* Filtering */

            for (i = 0; i < l; i++)
            {
                py = yy;
                pa = 0; //index instead of pointer
                s = x[x_offset++];
                for (j = 0; j < M; j++) s -= a[a_offset + ++pa] * yy_b[--py];
                yy_b[yy++] = s;
                y[y_offset++] = s;
            }

            /* Update memory if required */

            if (update != 0)
                for (i = 0; i < M; i++)
                    mem[--mem_offset] = yy_b[--yy];
        }

        /**
 * Filter input vector with all-zero filter A(Z).
 *
 * @param a         input : prediction coefficients a[0:m+1], a[0]=1.
 * @param a_offset  input : prediction coefficients a offset
 * @param x         input : input signal x[0:l-1], x[-1:m] are needed
 * @param x_offset  input : input signal x offset
 * @param y         output: output signal y[0:l-1].
 *                  NOTE: x[] and y[] cannot point to same array
 * @param y_offset  input : output signal y offset
 * @param l         input : dimension of x and y
 */

        public static void residu(
            float[] a,
            int a_offset,
            float[] x,
            int x_offset,
            float[] y,
            int y_offset,
            int l
        )
        {
            var M = Ld8k.M;

            CorFunc.sums_of_products(a.AsSpan(a_offset, M + 1), x, x_offset, -1, y.AsSpan(y_offset, l));
        }
    }
}