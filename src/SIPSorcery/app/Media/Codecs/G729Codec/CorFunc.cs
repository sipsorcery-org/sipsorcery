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
 * Functions corr_xy2() and cor_h_x().
 *
 * @author Lubomir Marinov (translation of ITU-T C source code to Java)
 */
using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SIPSorcery.Media.G729Codec
{
    internal class CorFunc
    {
        /**
 * Computes many sums of products side by side: sums[k] = a[0]*b[start+k] + a[1]*b[start+k+step] +
 * a[2]*b[start+k+2*step] + ... With step 1 these are correlations at consecutive lags, with
 * step -1 the consecutive outputs of a FIR filter. Each sum adds its products in the order
 * written, so it's the same float, bit for bit, whatever the size of the vectors.
 *
 * @param a         input : the samples or coefficients that every sum shares
 * @param b         input : the samples that each sum takes one further on
 * @param start     input : index in b of the first product of the first sum
 * @param step      input : 1 or -1, how b moves from a product to the next
 * @param sums      output: the sums
 */
        public static void sums_of_products(
            ReadOnlySpan<float> a,
            ReadOnlySpan<float> b,
            int start,
            int step,
            Span<float> sums
        )
        {
            if (a.IsEmpty || sums.IsEmpty)
            {
                sums.Clear();
                return;
            }

            // From here on every index is between the first and the last of these.
            var reach = (a.Length - 1) * step;
            b = b.Slice(start + Math.Min(0, reach), a.Length - 1 + sums.Length);
            ref var b0 = ref Unsafe.Add(ref MemoryMarshal.GetReference(b), Math.Max(0, -reach));

            var width = Vector<float>.Count;
            var k = 0;
            if (Vector.IsHardwareAccelerated && sums.Length >= width)
            {
                for (; k <= sums.Length - 4 * width; k += 4 * width)
                {
                    ref var bk = ref Unsafe.Add(ref b0, k);
                    Vector<float> s0 = Vector<float>.Zero, s1 = s0, s2 = s0, s3 = s0;
                    for (int i = 0, j = 0; i < a.Length; i++, j += step)
                    {
                        var ai = new Vector<float>(a[i]);
                        s0 += ai * load(ref bk, j);
                        s1 += ai * load(ref bk, j + width);
                        s2 += ai * load(ref bk, j + 2 * width);
                        s3 += ai * load(ref bk, j + 3 * width);
                    }
                    store(sums, k, s0);
                    store(sums, k + width, s1);
                    store(sums, k + 2 * width, s2);
                    store(sums, k + 3 * width, s3);
                }

                while (k < sums.Length)
                {
                    // The last vector overlaps the one before rather than leaving a remainder.
                    k = Math.Min(k, sums.Length - width);
                    ref var bk = ref Unsafe.Add(ref b0, k);
                    var s = Vector<float>.Zero;
                    for (int i = 0, j = 0; i < a.Length; i++, j += step)
                        s += new Vector<float>(a[i]) * load(ref bk, j);
                    store(sums, k, s);
                    k += width;
                }
            }

            for (; k < sums.Length; k++)
            {
                ref var bk = ref Unsafe.Add(ref b0, k);
                var s = 0.0f;
                for (int i = 0, j = 0; i < a.Length; i++, j += step)
                    s += a[i] * Unsafe.Add(ref bk, j);
                sums[k] = s;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector<float> load(ref float source, int offset)
        {
            return Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref source, offset)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void store(Span<float> destination, int offset, Vector<float> value)
        {
            MemoryMarshal.Cast<float, Vector<float>>(destination.Slice(offset))[0] = value;
        }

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
 File : COR_FUNC.C
 Used for the floating point version of both
 G.729 main body and G.729A
*/

        /**
 * Compute the correlation products needed for gain computation.
 *
 * @param xn        input : target vector x[0:l_subfr]
 * @param y1        input : filtered adaptive codebook vector
 * @param y2        input : filtered 1st codebook innovation
 * @param g_coeff   <![CDATA[ output: <y2,y2> , -2<xn,y2> , and 2<y1,y2> ]]>
 */

        public static void corr_xy2(
            float[] xn,
            float[] y1,
            float[] y2,
            float[] g_coeff
        )
        {
            var L_SUBFR = Ld8k.L_SUBFR;

            float y2y2, xny2, y1y2;
            int i;

            y2y2 = 0.01f;
            for (i = 0; i < L_SUBFR; i++) y2y2 += y2[i] * y2[i];
            g_coeff[2] = y2y2;

            xny2 = 0.01f;
            for (i = 0; i < L_SUBFR; i++) xny2 += xn[i] * y2[i];
            g_coeff[3] = -2.0f * xny2;

            y1y2 = 0.01f;
            for (i = 0; i < L_SUBFR; i++) y1y2 += y1[i] * y2[i];
            g_coeff[4] = 2.0f * y1y2;
        }

        /**
 * Compute  correlations of input response h[] with the target vector X[].
 *
 * @param h     (i) :Impulse response of filters
 * @param x     (i) :Target vector
 * @param d     (o) :Correlations between h[] and x[]
 */

        public static void cor_h_x(
            float[] h,
            float[] x,
            Span<float> d
        )
        {
            var L_SUBFR = Ld8k.L_SUBFR;

            /* x[] followed by zeros */
            Span<float> x_b = stackalloc float[2 * L_SUBFR];
            x.AsSpan(0, L_SUBFR).CopyTo(x_b);

            sums_of_products(h.AsSpan(0, L_SUBFR), x_b, 0, 1, d.Slice(0, L_SUBFR));
        }
    }
}
