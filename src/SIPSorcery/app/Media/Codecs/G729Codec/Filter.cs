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
#if NET7_0_OR_GREATER
using System.Runtime.Intrinsics;
#endif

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
            var none = default(NoStep);
            syn_filt(a, a_offset, x, x_offset, y, y_offset, l, mem, mem_offset, update, ref none);
        }

        /// <summary>A chain of its own that runs a sample at a time in the loop of a syn_filt (see SynFilt.Run).</summary>
        internal interface ISampleStep
        {
            /// <summary>Works out sample <paramref name="i"/>, after sample i - 1.</summary>
            void Step(int i);
        }

        private struct NoStep : ISampleStep
        {
            public void Step(int i) { }
        }

        /// <summary>
        /// syn_filt, with <paramref name="side"/>'s sample i worked out beside output i. Each output waits on
        /// the one before, so the processor runs the two chains side by side; each keeps its own order.
        /// </summary>
        private static void syn_filt<TStep>(
            float[] a,
            int a_offset,
            float[] x,
            int x_offset,
            float[] y,
            int y_offset,
            int l,
            float[] mem,
            int mem_offset,
            int update,
            ref TStep side
        ) where TStep : struct, ISampleStep
        {
            // The coefficients and the last ten outputs (y1 the newest) stay in registers. Each output is the
            // reference's sum in the reference's order: x, then a[1] times the newest output down to a[10].
            var c = a.AsSpan(a_offset + 1, Ld8k.M);
            float a1 = c[0], a2 = c[1], a3 = c[2], a4 = c[3], a5 = c[4], a6 = c[5], a7 = c[6], a8 = c[7], a9 = c[8], a10 = c[9];
            var m = mem.AsSpan(mem_offset, Ld8k.M);
            float y10 = m[0], y9 = m[1], y8 = m[2], y7 = m[3], y6 = m[4], y5 = m[5], y4 = m[6], y3 = m[7], y2 = m[8], y1 = m[9];
            var input = x.AsSpan(x_offset, l);
            var output = y.AsSpan(y_offset, l);

            for (int i = 0; i < input.Length; i++)
            {
                float s = input[i];
                s -= a1 * y1;
                s -= a2 * y2;
                s -= a3 * y3;
                s -= a4 * y4;
                s -= a5 * y5;
                s -= a6 * y6;
                s -= a7 * y7;
                s -= a8 * y8;
                s -= a9 * y9;
                s -= a10 * y10;
                y10 = y9; y9 = y8; y8 = y7; y7 = y6; y6 = y5; y5 = y4; y4 = y3; y3 = y2; y2 = y1; y1 = s;
                output[i] = s;
                side.Step(i);
            }

            if (update != 0)
            {
                m[0] = y10; m[1] = y9; m[2] = y8; m[3] = y7; m[4] = y6; m[5] = y5; m[6] = y4; m[7] = y3; m[8] = y2; m[9] = y1;
            }
        }

        /// <summary>One syn_filt call: its arguments, for running several independent ones together.</summary>
        internal readonly struct SynFilt
        {
            public readonly float[] A, X, Y, Mem;
            public readonly int AOffset, XOffset, YOffset, MemOffset;
            public readonly bool Update;

            public SynFilt(float[] a, int a_offset, float[] x, int x_offset, float[] y, int y_offset, float[] mem,
                int mem_offset, bool update)
            {
                A = a; AOffset = a_offset; X = x; XOffset = x_offset; Y = y; YOffset = y_offset;
                Mem = mem; MemOffset = mem_offset; Update = update;
            }

            public void Run(int l) => syn_filt(A, AOffset, X, XOffset, Y, YOffset, l, Mem, MemOffset, Update ? 1 : 0);

            /// <summary>Run, with <paramref name="side"/>'s samples 0 to l - 1 worked out in the same loop.</summary>
            public void Run<TStep>(int l, ref TStep side) where TStep : struct, ISampleStep =>
                syn_filt(A, AOffset, X, XOffset, Y, YOffset, l, Mem, MemOffset, Update ? 1 : 0, ref side);
        }

        /// <summary>
        /// Three independent syn_filt calls at once, none reading what another writes. Each output waits
        /// for the one before through all ten products, so one filter leaves the processor mostly idle:
        /// here each filter has a lane of a vector, and every lane does that filter's operations in the
        /// reference's order, so each output is the one syn_filt gives, to the bit, for the time of one.
        /// </summary>
        public static void syn_filt(in SynFilt f0, in SynFilt f1, in SynFilt f2, int l)
        {
#if NET7_0_OR_GREATER
            if (System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated)
            {
                syn_filt_lanes(f0, f1, f2, 3, l);
                return;
            }
#endif
            f0.Run(l);
            f1.Run(l);
            f2.Run(l);
        }

        /// <summary>Two independent syn_filt calls at once, as the three above.</summary>
        public static void syn_filt(in SynFilt f0, in SynFilt f1, int l)
        {
#if NET7_0_OR_GREATER
            if (System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated)
            {
                // The third lane works out f1 again, and writes nothing.
                syn_filt_lanes(f0, f1, f1, 2, l);
                return;
            }
#endif
            f0.Run(l);
            f1.Run(l);
        }

#if NET7_0_OR_GREATER
        private static void syn_filt_lanes(in SynFilt f0, in SynFilt f1, in SynFilt f2, int count, int l)
        {
            var c0 = f0.A.AsSpan(f0.AOffset + 1, Ld8k.M);
            var c1 = f1.A.AsSpan(f1.AOffset + 1, Ld8k.M);
            var c2 = f2.A.AsSpan(f2.AOffset + 1, Ld8k.M);
            var m0 = f0.Mem.AsSpan(f0.MemOffset, Ld8k.M);
            var m1 = f1.Mem.AsSpan(f1.MemOffset, Ld8k.M);
            var m2 = f2.Mem.AsSpan(f2.MemOffset, Ld8k.M);

            static System.Runtime.Intrinsics.Vector128<float> at(Span<float> p, Span<float> q, Span<float> r, int j) =>
                System.Runtime.Intrinsics.Vector128.Create(p[j], q[j], r[j], 0.0f);

            // Lane k holds filter k's coefficient, or past output, of each rank.
            var a1 = at(c0, c1, c2, 0); var a2 = at(c0, c1, c2, 1); var a3 = at(c0, c1, c2, 2);
            var a4 = at(c0, c1, c2, 3); var a5 = at(c0, c1, c2, 4); var a6 = at(c0, c1, c2, 5);
            var a7 = at(c0, c1, c2, 6); var a8 = at(c0, c1, c2, 7); var a9 = at(c0, c1, c2, 8);
            var a10 = at(c0, c1, c2, 9);
            var y10 = at(m0, m1, m2, 0); var y9 = at(m0, m1, m2, 1); var y8 = at(m0, m1, m2, 2);
            var y7 = at(m0, m1, m2, 3); var y6 = at(m0, m1, m2, 4); var y5 = at(m0, m1, m2, 5);
            var y4 = at(m0, m1, m2, 6); var y3 = at(m0, m1, m2, 7); var y2 = at(m0, m1, m2, 8);
            var y1 = at(m0, m1, m2, 9);

            var x0 = f0.X.AsSpan(f0.XOffset, l);
            var x1 = f1.X.AsSpan(f1.XOffset, l);
            var x2 = f2.X.AsSpan(f2.XOffset, l);
            var out0 = f0.Y.AsSpan(f0.YOffset, l);
            var out1 = f1.Y.AsSpan(f1.YOffset, l);
            Span<float> unused = count < 3 ? stackalloc float[l] : default;
            var out2 = count < 3 ? unused : f2.Y.AsSpan(f2.YOffset, l);

            for (int i = 0; i < l; i++)
            {
                var s = System.Runtime.Intrinsics.Vector128.Create(x0[i], x1[i], x2[i], 0.0f);
                s -= a1 * y1;
                s -= a2 * y2;
                s -= a3 * y3;
                s -= a4 * y4;
                s -= a5 * y5;
                s -= a6 * y6;
                s -= a7 * y7;
                s -= a8 * y8;
                s -= a9 * y9;
                s -= a10 * y10;
                y10 = y9; y9 = y8; y8 = y7; y7 = y6; y6 = y5; y5 = y4; y4 = y3; y3 = y2; y2 = y1; y1 = s;
                out0[i] = s.GetElement(0);
                out1[i] = s.GetElement(1);
                out2[i] = s.GetElement(2);
            }

            Span<float> last = stackalloc float[Ld8k.M * 4];
            y10.CopyTo(last.Slice(0));
            y9.CopyTo(last.Slice(4));
            y8.CopyTo(last.Slice(8));
            y7.CopyTo(last.Slice(12));
            y6.CopyTo(last.Slice(16));
            y5.CopyTo(last.Slice(20));
            y4.CopyTo(last.Slice(24));
            y3.CopyTo(last.Slice(28));
            y2.CopyTo(last.Slice(32));
            y1.CopyTo(last.Slice(36));
            for (int j = 0; j < Ld8k.M; j++)
            {
                if (f0.Update) m0[j] = last[4 * j];
                if (f1.Update) m1[j] = last[4 * j + 1];
                if (count == 3 && f2.Update) m2[j] = last[4 * j + 2];
            }
        }
#endif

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