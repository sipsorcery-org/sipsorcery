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
 * @author Lubomir Marinov (translation of ITU-T C source code to Java)
 */
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using static SIPSorcery.Media.G729Codec.Lanes;

namespace SIPSorcery.Media.G729Codec
{
    internal class PredLt3
    {
        /** TapsByPhase[p][i] = inter_3l[p + i*UP_SAMP] in every lane, for the phases 0..UP_SAMP. */
        private static readonly Vector<float>[][] TapsByPhase = taps();

        private static Vector<float>[][] taps()
        {
            var phases = new Vector<float>[Ld8k.UP_SAMP + 1][];
            for (var p = 0; p < phases.Length; p++)
            {
                phases[p] = new Vector<float>[Ld8k.L_INTER10];
                for (var i = 0; i < Ld8k.L_INTER10; i++)
                    phases[p][i] = new Vector<float>(TabLd8k.inter_3l[p + i * Ld8k.UP_SAMP]);
            }
            return phases;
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
 File : PRED_LT3.C
 Used for the floating point version of both
 G.729 main body and G.729A
*/

        /**
 * Compute the result of long term prediction with fractional
 * interpolation of resolution 1/3.
 *
 * On return exc[0..L_subfr-1] contains the interpolated signal
 *   (adaptive codebook excitation)
 *
 * @param exc            in/out: excitation vector, exc[0:l_sub-1] = out
 * @param exc_offset     input: excitation vector offset
 * @param t0             input : pitch lag
 * @param frac           input : Fraction of pitch lag (-1, 0, 1)  / 3
 * @param l_subfr        input : length of subframe.
 */

        public static void pred_lt_3(
            float[] exc,
            int exc_offset,
            int t0,
            int frac,
            int l_subfr
        )
        {
            var L_INTER10 = Ld8k.L_INTER10;
            var UP_SAMP = Ld8k.UP_SAMP;
            var inter_3l = TabLd8k.inter_3l;

            int i, j, k;
            float s;
            int x0, x1, x2, c1, c2;

            x0 = exc_offset - t0;

            frac = -frac;
            if (frac < 0)
            {
                frac += UP_SAMP;
                x0--;
            }

            // Output j reads up to exc[x0 + j + L_INTER10]: with a delay above the vector's width plus
            // L_INTER10 - 1 the outputs of one vector only read samples that are final, those before
            // it. Each lane then adds its products in the order of the loop below.
            int width = Vector<float>.Count;
            if (Vector.IsHardwareAccelerated && t0 >= width + L_INTER10 && l_subfr >= width)
            {
                var c1k = TapsByPhase[frac];
                var c2k = TapsByPhase[UP_SAMP - frac];
                // Every sample the outputs read, exc[x0 - (L_INTER10 - 1)] .. exc[x0 + l_subfr + L_INTER10 - 1],
                // checked once here.
                ref var past = ref MemoryMarshal.GetReference(exc.AsSpan(x0 - (L_INTER10 - 1), l_subfr + 2 * L_INTER10 - 1));
                var output = exc.AsSpan(exc_offset, l_subfr);

                for (j = 0; ; j += width)
                {
                    // The last vector overlaps the one before rather than leaving a remainder; the
                    // outputs it writes again come out the same, as they read the same samples.
                    j = Math.Min(j, l_subfr - width);
                    var sum = Vector<float>.Zero;
                    for (i = 0; i < L_INTER10; i++)
                        sum += load(ref past, j + L_INTER10 - 1 - i) * c1k[i] + load(ref past, j + L_INTER10 + i) * c2k[i];
                    store(output, j, sum);
                    if (j == l_subfr - width) break;
                }
                return;
            }

            for (j = 0; j < l_subfr; j++)
            {
                x1 = x0;
                x0++;
                x2 = x0;
                c1 = frac;
                c2 = UP_SAMP - frac;

                s = 0.0f;
                for (i = 0, k = 0; i < L_INTER10; i++, k += UP_SAMP)
                    s += exc[x1 - i] * inter_3l[c1 + k] + exc[x2 + i] * inter_3l[c2 + k];

                exc[exc_offset + j] = s;
            }
        }
    }
}