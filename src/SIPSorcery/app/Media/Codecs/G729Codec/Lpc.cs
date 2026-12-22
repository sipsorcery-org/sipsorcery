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
 * Lpc analysis routines.
 * NOTE: these routines are assuming that the order is defined as M
 * and that NC is defined as M/2. M has to be even
 *
 * @author Lubomir Marinov (translation of ITU-T C source code to Java)
 */
using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace SIPSorcery.Media.G729Codec
{
    internal class Lpc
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
 File : LPC.C
 Used for the floating point version of G.729 main body
 (not for G.729A)
*/

        /**
 * Compute the auto-correlations of windowed speech signal
 *
 * @param x         (i) input signal x[0:L_WINDOW]
 * @param x_offset  (i) input signal offset
 * @param m         (i) LPC order
 * @param r         (o) auto-correlation vector r[0:M]
 */

        public static void autocorr(
            float[] x,
            int x_offset,
            int m,
            float[] r
        )
        {
            var L_WINDOW = Ld8k.L_WINDOW;
            var hamwindow = TabLd8k.hamwindow;

            /* the windowed samples followed by zeros */
            Span<float> y = stackalloc float[L_WINDOW + m];
            int i;

            for (i = 0; i < L_WINDOW; i++)
                y[i] = x[x_offset + i] * hamwindow[i];

            CorFunc.sums_of_products(y.Slice(0, L_WINDOW), y, 0, 1, r.AsSpan(0, m + 1));

            if (r[0] < 1.0f) r[0] = 1.0f;
        }

        /**
 * Lag windowing of the autocorrelations
 *
 * @param m (i) LPC order
 * @param r (i/o) correlation
 */

        public static void lag_window(
            int m,
            float[] r
        )
        {
            var lwindow = TabLd8k.lwindow;

            int i;

            for (i = 1; i <= m; i++)
                r[i] *= lwindow[i - 1];
        }

        /**
 * Levinson-Durbin recursion to compute LPC parameters.
 *
 * @param r         (i) auto correlation coefficients r[0:M]
 * @param a         (o) lpc coefficients a[0] = 1
 * @param a_offset  (i) lpc coefficients offset
 * @param rc        (o) reflection coefficients rc[0:M-1]
 * @return          prediction error (energy)
 */

        public static float levinson(
            float[] r,
            float[] a,
            int a_offset,
            float[] rc
        )
        {
            var M = Ld8k.M;

            float s, at, err;
            int i, j, l;

            rc[0] = -r[1] / r[0];
            a[a_offset + 0] = 1.0f;
            a[a_offset + 1] = rc[0];
            err = r[0] + r[1] * rc[0];
            for (i = 2; i <= M; i++)
            {
                s = 0.0f;
                for (j = 0; j < i; j++)
                    s += r[i - j] * a[a_offset + j];
                rc[i - 1] = -s / err;
                for (j = 1; j <= i / 2; j++)
                {
                    l = i - j;
                    at = a[a_offset + j] + rc[i - 1] * a[a_offset + l];
                    a[a_offset + l] += rc[i - 1] * a[a_offset + j];
                    a[a_offset + j] = at;
                }

                a[a_offset + i] = rc[i - 1];
                err += rc[i - 1] * s;
                if (err <= 0.0f)
                    err = 0.001f;
            }

            return err;
        }

        /**                                                                                         *
 * Compute the LSPs from  the LP coefficients a[] using Chebyshev
 * polynomials. The found LSPs are in the cosine domain with values
 * in the range from 1 down to -1.
 * The table grid[] contains the points (in the cosine domain) at
 * which the polynomials are evaluated. The table corresponds to
 * NO_POINTS frequencies uniformly spaced between 0 and pi.
 *
 * @param a         (i) LP filter coefficients
 * @param a_offset  (i) LP filter coefficients offset
 * @param lsp       (o) Line spectral pairs (in the cosine domain)
 * @param old_lsp   (i) LSP vector from past frame
 */

        public static void az_lsp(
            float[] a,
            int a_offset,
            float[] lsp,
            float[] old_lsp
        )
        {
            var GRID_POINTS = Ld8k.GRID_POINTS;
            var M = Ld8k.M;
            var NC = Ld8k.NC;
            var grid = TabLd8k.grid;

            int i, j, nf, ip;
            float xlow, ylow, xhigh, yhigh, xmid, ymid, xint;
            Span<float> f1 = stackalloc float[NC + 1], f2 = stackalloc float[NC + 1];
            scoped Span<float> coef;

            /*-------------------------------------------------------------*
  * find the sum and diff polynomials F1(z) and F2(z)           *
  *      F1(z) = [A(z) + z^11 A(z^-1)]/(1+z^-1)                 *
  *      F2(z) = [A(z) - z^11 A(z^-1)]/(1-z^-1)                 *
  *-------------------------------------------------------------*/

            f1[0] = 1.0f;
            f2[0] = 1.0f;
            for (i = 1, j = a_offset + M; i <= NC; i++, j--)
            {
                var ai = a[a_offset + i];
                var aj = a[j];
                f1[i] = ai + aj - f1[i - 1];
                f2[i] = ai - aj + f2[i - 1];
            }

            /*---------------------------------------------------------------------*
  * Find the LSPs (roots of F1(z) and F2(z) ) using the                 *
  * Chebyshev polynomial evaluation.                                    *
  * The roots of F1(z) and F2(z) are alternatively searched.            *
  * We start by finding the first root of F1(z) then we switch          *
  * to F2(z) then back to F1(z) and so on until all roots are found.    *
  *                                                                     *
  *  - Evaluate Chebyshev pol. at grid points and check for sign change.*
  *  - If sign change track the root by subdividing the interval        *
  *    NO_ITER times and ckecking sign change.                          *
  *---------------------------------------------------------------------*/

            nf = 0; /* number of found frequencies */
            ip = 0; /* flag to first polynomial   */

            // Both polynomials at every grid point, worked out up front, in vectors when there are.
            Span<float> grid1 = stackalloc float[PaddedGrid.Length], grid2 = stackalloc float[PaddedGrid.Length];
            chebyshev_grid(f1, grid1);
            chebyshev_grid(f2, grid2);
            scoped Span<float> values = grid1;

            coef = f1; /* start with F1(z) */

            xlow = grid[0];
            ylow = values[0];

            j = 0;
            while (nf < M && j < GRID_POINTS)
            {
                j++;
                xhigh = xlow;
                yhigh = ylow;
                xlow = grid[j];
                ylow = values[j];

                if (ylow * yhigh <= 0.0f) /* if sign change new root exists */
                {
                    j--;

                    /* divide the interval of sign change by 4 */

                    for (i = 0; i < 4; i++)
                    {
                        xmid = 0.5f * (xlow + xhigh);
                        ymid = chebyshev(xmid, coef, NC);
                        if (ylow * ymid <= 0.0f)
                        {
                            yhigh = ymid;
                            xhigh = xmid;
                        }
                        else
                        {
                            ylow = ymid;
                            xlow = xmid;
                        }
                    }

                    /* linear interpolation for evaluating the root */

                    xint = xlow - ylow * (xhigh - xlow) / (yhigh - ylow);

                    lsp[nf] = xint; /* new root */
                    nf++;

                    ip = 1 - ip; /* flag to other polynomial    */
                    coef = ip != 0 ? f2 : f1; /* pointer to other polynomial */
                    values = ip != 0 ? grid2 : grid1;

                    xlow = xint;
                    ylow = chebyshev(xlow, coef, NC);
                }
            }

            /* Check if M roots found */
            /* if not use the LSPs from previous frame */

            if (nf < M)
                for (i = 0; i < M; i++)
                    lsp[i] = old_lsp[i];
        }

        /// <summary>The grid points, padded with zeros to a whole number of vectors.</summary>
        private static readonly float[] PaddedGrid = padded_grid();

        private static float[] padded_grid()
        {
            var width = Vector<float>.Count;
            var grid = new float[(TabLd8k.grid.Length + width - 1) / width * width];
            Array.Copy(TabLd8k.grid, grid, TabLd8k.grid.Length);
            return grid;
        }

        /// <summary>
        /// chebyshev(grid[j], f, NC) for every grid point j, each lane doing the same operations in the
        /// same order as chebyshev, so each value is the one it returns, to the bit.
        /// </summary>
        private static void chebyshev_grid(ReadOnlySpan<float> f, Span<float> values)
        {
            var n = Ld8k.NC;
            var width = Vector<float>.Count;
            if (!Vector.IsHardwareAccelerated)
            {
                for (var j = 0; j < TabLd8k.grid.Length; j++)
                    values[j] = chebyshev(TabLd8k.grid[j], f, n);
                return;
            }

            var two = new Vector<float>(2.0f);
            var one = new Vector<float>(1.0f);
            var last = new Vector<float>(0.5f * f[n]);
            var output = MemoryMarshal.Cast<float, Vector<float>>(values);
            for (var k = 0; k < PaddedGrid.Length / width; k++)
            {
                var x = new Vector<float>(PaddedGrid, k * width);
                var x2 = two * x;
                var b2 = one;
                var b1 = x2 + new Vector<float>(f[1]);
                for (var i = 2; i < n; i++)
                {
                    var b0 = x2 * b1 - b2 + new Vector<float>(f[i]);
                    b2 = b1;
                    b1 = b0;
                }
                output[k] = x * b1 - b2 + last;
            }
        }

        /**
 * Evaluates the Chebyshev polynomial series.
 *
 *  The polynomial order is
 *     n = m/2   (m is the prediction order)
 *  The polynomial is given by
 *    C(x) = T_n(x) + f(1)T_n-1(x) + ... +f(n-1)T_1(x) + f(n)/2
 *
 * @param x     (i) value of evaluation; x=cos(freq)
 * @param f     (i) coefficients of sum or diff polynomial
 * @param n     (i) order of polynomial
 * @return      the value of the polynomial C(x)
 */
        private static float chebyshev(
            float x,
            ReadOnlySpan<float> f,
            int n
        )
        {
            float b1, b2, b0, x2;
            int i; /* for the special case of 10th order */
            /*       filter (n=5)                 */
            x2 = 2.0f * x; /* x2 = 2.0*x;                        */
            b2 = 1.0f; /* f[0] */ /*                                    */
            b1 = x2 + f[1]; /* b1 = x2 + f[1];                    */
            for (i = 2; i < n; i++)
            {
                /*                                    */
                b0 = x2 * b1 - b2 + f[i]; /* b0 = x2 * b1 - 1. + f[2];          */
                b2 = b1; /* b2 = x2 * b0 - b1 + f[3];          */
                b1 = b0; /* b1 = x2 * b2 - b0 + f[4];          */
            } /*                                    */

            return x * b1 - b2 + 0.5f * f[n]; /* return (x*b1 - b2 + 0.5*f[5]);     */
        }
    }
}