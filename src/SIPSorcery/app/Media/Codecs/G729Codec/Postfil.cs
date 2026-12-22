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
 * Post - filtering : short term + long term.
 * Floating point computation.
 * <pre>
 *      Short term postfilter :
 *      Hst(z) = Hst0(z) Hst1(z)
 *      Hst0(z) = 1/g0 A(gamma2)(z) / A(gamma1)(z)
 *      if {hi} = i.r. filter A(gamma2)/A(gamma1) (truncated)
 *      g0 = SUM(|hi|) if > 1
 *      g0 = 1. else
 *      Hst1(z) = 1/(1+ |mu|) (1 + mu z-1)
 *      with mu = 1st parcor calculated on {hi}

 *      Long term postfilter :
 *      harmonic postfilter :   H0(z) = gl * (1 + b * z-p)
 *      b = gamma_g * gain_ltp
 *      gl = 1 / 1 + b
 *      copmuation of delay on A(gamma2)(z) s(z)
 *      sub optimal research
 *      1. search best integer delay
 *      2. search around integer sub multiples (3 val. / sub mult)
 *      3. search around integer with fractionnal delays (1/8)
 * </pre>
 *
 * @author Lubomir Marinov (translation of ITU-T C source code to Java)
 */
using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace SIPSorcery.Media.G729Codec
{
    internal class Postfil : Ld8k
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
 File : POSTFIL.C
 Used for the floating point version of G.729 main body
 (not for G.729A)
*/

        /* Static arrays and variables */
        /**
 * for gain adjustment
 */
        private float gain_prec;

        /**
 * s.t. postfilter memory
 */
        private readonly float[] mem_stp = new float[M];

        /**
 * null memory to compute h_st
 */
        private readonly float[] mem_zero = new float[M];

        private float[] ptr_mem_stp;

        private int ptr_mem_stp_offset;

        /**
 * A(gamma2) residual
 */
        private readonly float[] res2 = new float[SIZ_RES2];

        /* What post() works on, kept here so as not to allocate it for each subframe */
        private readonly float[] sig_ltp = new float[L_SUBFRP1]; /* H0 output signal             */
        private readonly float[] y_up = new float[SIZ_Y_UP];
        private readonly IntReference _ltpdel = new IntReference(), _phase = new IntReference(), _off_yup = new IntReference();
        private readonly FloatReference _num_gltp = new FloatReference(), _den_gltp = new FloatReference();
        private readonly FloatReference _num2_gltp = new FloatReference(), _den2_gltp = new FloatReference();

        /* Static pointers */
        private int res2_ptr;

        /**
 * Initialize postfilter functions
 */

        public void init_post_filter()
        {
            int i;

            /* Initialize arrays and pointers */

            /* A(gamma2) residual */
            for (i = 0; i < MEM_RES2; i++) res2[i] = 0.0f;
            res2_ptr = MEM_RES2;

            /* 1/A(gamma1) memory */
            for (i = 0; i < M; i++) mem_stp[i] = 0.0f;
            ptr_mem_stp = mem_stp;
            ptr_mem_stp_offset = M - 1;

            /* null memory to compute i.r. of A(gamma2)/A(gamma1) */
            for (i = 0; i < M; i++) mem_zero[i] = 0.0f;

            /* for gain adjustment */
            gain_prec = 1.0f;
        }

        /**
 * Adaptive postfilter main function
 *
 * @param t0                input : pitch delay given by coder
 * @param signal_ptr        input : input signal (pointer to current subframe)
 * @param signal_ptr_offset input : input signal offset
 * @param coeff             input : LPC coefficients for current subframe
 * @param coeff_offset      input : LPC coefficients offset
 * @param sig_out           output: postfiltered output
 * @param sig_out_offset    input: postfiltered output offset
 * @return                  voicing decision 0 = uv,  > 0 delay
 */

        /*
         * The reference's post() is here in four parts, so that its two recursive filters, the impulse
         * response of A(gamma2)/A(gamma1) and the 1/A(gamma1) filtering, can run beside other filters
         * (G729Decoder.ProcessPacket). For each subframe, in order: prepare (its filter runs before
         * post_before), post_before, post_filter (its filter runs before post_after), post_after.
         */

        /* Both subframes' weighted coefficients, with A(gamma2) followed by zeros, and impulse responses */
        private readonly float[][] apond1s = { new float[MP1], new float[MP1] };
        private readonly float[][] apond2s = { new float[L_SUBFR], new float[L_SUBFR] };
        private readonly float[][] hs = { new float[L_SUBFR], new float[L_SUBFR] };
        private float parcor0;

        /**
         * Computes the weighted LPC coefficients of a subframe, and gives the filter of its impulse
         * response of A(gamma2)/A(gamma1); of the L_SUBFR samples it writes, the first LONG_H_ST count.
         *
         * @param subframe      input : 0 or 1
         * @param coeff         input : LPC coefficients for the subframe
         * @param coeff_offset  input : LPC coefficients offset
         */
        internal Filter.SynFilt prepare(int subframe, float[] coeff, int coeff_offset)
        {
            /* Compute weighted LPC coefficients */
            Lpcfunc.weight_az(coeff, coeff_offset, GAMMA1_PST, M, apond1s[subframe]);
            Lpcfunc.weight_az(coeff, coeff_offset, GAMMA2_PST, M, apond2s[subframe]);

            /* computes impulse response of apond1 / apond2 */
            return new Filter.SynFilt(apond1s[subframe], 0, apond2s[subframe], 0, hs[subframe], 0, mem_zero, 0, false);
        }

        /**
         * post() up to its 1/A(gamma1) filtering, once prepare's filter has run.
         *
         * @param subframe          input : 0 or 1
         * @param t0                input : pitch delay given by coder
         * @param signal_ptr        input : input signal (pointer to current subframe)
         * @param signal_ptr_offset input : input signal offset
         * @return                  voicing decision 0 = uv,  > 0 delay
         */
        internal int post_before(int subframe, int t0, float[] signal_ptr, int signal_ptr_offset)
        {
            int vo; /* output: voicing decision 0 = uv,  > 0 delay */
            var sig_ltp_ptr = 1;

            /* Compute A(gamma2) residual */
            Filter.residu(apond2s[subframe], 0, signal_ptr, signal_ptr_offset, res2, res2_ptr, L_SUBFR);

            /* Harmonic filtering */
            vo = pst_ltp(t0, res2, res2_ptr, sig_ltp, sig_ltp_ptr);

            /* Save last output of 1/A(gamma1)  */
            /* (from preceding subframe)        */
            sig_ltp[0] = ptr_mem_stp[ptr_mem_stp_offset];

            /* Control short term pst filter gain and compute parcor0   */
            parcor0 = calc_st_filt(hs[subframe], sig_ltp, sig_ltp_ptr);

            return vo;
        }

        /** The 1/A(gamma1) filtering of the subframe post_before worked on; mem_stp is updated. */
        internal Filter.SynFilt post_filter(int subframe)
        {
            return new Filter.SynFilt(apond1s[subframe], 0, sig_ltp, 1, sig_ltp, 1, mem_stp, 0, true);
        }

        /**
         * post() after its 1/A(gamma1) filtering, once post_filter's filter has run.
         *
         * @param signal_ptr        input : input signal (pointer to current subframe)
         * @param signal_ptr_offset input : input signal offset
         * @param sig_out           output: postfiltered output
         * @param sig_out_offset    input: postfiltered output offset
         */
        internal void post_after(float[] signal_ptr, int signal_ptr_offset, float[] sig_out, int sig_out_offset)
        {
            /* (1 + mu z-1) tilt filtering */
            filt_mu(sig_ltp, sig_out, sig_out_offset, parcor0);

            /* gain control */
            gain_prec = scale_st(signal_ptr, signal_ptr_offset, sig_out, sig_out_offset, gain_prec);

            /* Update for next frame */
            Util.copy(res2, L_SUBFR, res2, MEM_RES2);
        }

        /**
 * Harmonic postfilter
 *
 * @param t0                    input : pitch delay given by coder
 * @param ptr_sig_in            input : postfilter input filter (residu2)
 * @param ptr_sig_in_offset     input : postfilter input filter offset
 * @param ptr_sig_pst0          output: harmonic postfilter output
 * @param ptr_sig_pst0_offset   input: harmonic postfilter offset
 * @return                      voicing decision 0 = uv,  > 0 delay
 */
        private int pst_ltp(
            int t0,
            float[] ptr_sig_in,
            int ptr_sig_in_offset,
            float[] ptr_sig_pst0,
            int ptr_sig_pst0_offset
        )
        {
            int vo;

            /* Declare variables                                 */
            int ltpdel, phase;
            float num_gltp, den_gltp;
            float num2_gltp, den2_gltp;
            float gain_plt;
            float[] ptr_y_up;
            int ptr_y_up_offset;
            int off_yup;

            /* Sub optimal delay search */
            search_del(
                t0,
                ptr_sig_in,
                ptr_sig_in_offset,
                _ltpdel,
                _phase,
                _num_gltp,
                _den_gltp,
                y_up,
                _off_yup);
            ltpdel = _ltpdel.value;
            phase = _phase.value;
            num_gltp = _num_gltp.value;
            den_gltp = _den_gltp.value;
            off_yup = _off_yup.value;

            vo = ltpdel;

            if (num_gltp == 0.0f)
            {
                Util.copy(ptr_sig_in, ptr_sig_in_offset, ptr_sig_pst0, ptr_sig_pst0_offset, L_SUBFR);
            }
            else
            {

                if (phase == 0)
                {
                    ptr_y_up = ptr_sig_in;
                    ptr_y_up_offset = ptr_sig_in_offset - ltpdel;
                }

                else
                {
                    /* Filtering with long filter */
                    compute_ltp_l(
                        ptr_sig_in,
                        ptr_sig_in_offset,
                        ltpdel,
                        phase,
                        ptr_sig_pst0,
                        ptr_sig_pst0_offset,
                        _num2_gltp,
                        _den2_gltp);
                    num2_gltp = _num2_gltp.value;
                    den2_gltp = _den2_gltp.value;

                    if (select_ltp(num_gltp, den_gltp, num2_gltp, den2_gltp) == 1)
                    {

                        /* select short filter */
                        phase_row(phase);
                        ptr_y_up = y_up;
                        ptr_y_up_offset = (phase - 1) * L_SUBFRP1 + off_yup;
                    }
                    else
                    {
                        /* select long filter */
                        num_gltp = num2_gltp;
                        den_gltp = den2_gltp;
                        ptr_y_up = ptr_sig_pst0;
                        ptr_y_up_offset = ptr_sig_pst0_offset;
                    }
                }

                if (num_gltp > den_gltp)
                    gain_plt = MIN_GPLT;
                else
                    gain_plt = den_gltp / (den_gltp + GAMMA_G * num_gltp);

                /* filtering by H0(z) (harmonic filter) */
                filt_plt(
                    ptr_sig_in,
                    ptr_sig_in_offset,
                    ptr_y_up,
                    ptr_y_up_offset,
                    ptr_sig_pst0,
                    ptr_sig_pst0_offset,
                    gain_plt);
            }

            return vo;
        }

        /* The phases padded to whole vectors, and tab_hup_s laid out tap by tap: [k * PhaseLanes + p] = tab_hup_s[p * LH2_S + k] */
        private static readonly int PhaseLanes = (F_UP_PST - 1 + Vector<float>.Count - 1) / Vector<float>.Count * Vector<float>.Count;
        private static readonly float[] HupByTap = hup_by_tap();

        private static float[] hup_by_tap()
        {
            var table = new float[LH2_S * PhaseLanes];
            for (var p = 0; p < F_UP_PST - 1; p++)
                for (var k = 0; k < LH2_S; k++)
                    table[k * PhaseLanes + p] = TabLd8k.tab_hup_s[p * LH2_S + k];
            return table;
        }

        /// <summary>
        /// For every phase p (1 to F_UP_PST - 1, at p - 1): y_up, the reference's interpolation
        /// tab_hup_s · sig_in backwards from past0; the energy common to den0 and den1, the sum of
        /// y_up[n]² for n from 1 to L_SUBFR - 1; and the numerators, the sums of sig[n] y_up[n] and of
        /// sig[n] y_up[n + 1] for n from 0 to L_SUBFR - 1. Every sum in the reference's order from 0;
        /// vectors take one phase per lane, so each value is the reference's, to the bit.
        /// y_up is left in y_rows, sample by sample (y_rows[n * PhaseLanes + p - 1]); phase_row puts
        /// the one phase pst_ltp keeps where the reference has it, in y_up.
        /// </summary>
        private void phases(float[] sig_in, int past0, ReadOnlySpan<float> sig, Span<float> common,
            Span<float> nums0, Span<float> nums1)
        {
            var count = F_UP_PST - 1;
            if (!Vector.IsHardwareAccelerated || PhaseLanes > 2 * Vector<float>.Count || LH2_S != 4)
            {
                for (var p = 0; p < count; p++)
                {
                    CorFunc.sums_of_products(TabLd8k.tab_hup_s.AsSpan(p * LH2_S, LH2_S), sig_in, past0, -1,
                        y_up.AsSpan(p * L_SUBFRP1, L_SUBFRP1));
                    var y = y_up.AsSpan(p * L_SUBFRP1, L_SUBFRP1);
                    float c = 0.0f, a = 0.0f, b = 0.0f;
                    for (var n = 1; n < L_SUBFR; n++) c += y[n] * y[n];
                    for (var n = 0; n < L_SUBFR; n++) a += sig[n] * y[n];
                    for (var n = 0; n < L_SUBFR; n++) b += sig[n] * y[n + 1];
                    common[p] = c;
                    nums0[p] = a;
                    nums1[p] = b;
                    for (var n = 0; n < L_SUBFRP1; n++) y_rows[n * PhaseLanes + p] = y[n];
                }
                return;
            }

            // One or two vectors of phases, both in the same loop so that their sums run side by side
            // (with one, the second set works the same vector out again). Sample n of every phase is
            // ((0 + h0 x[n]) + h1 x[n-1]) + h2 x[n-2]) + h3 x[n-3], x[n] = sig_in[past0 + n]: each
            // sample is broadcast once and moves down the four taps.
            var lanes = PhaseLanes;
            var groups = lanes / Vector<float>.Count;
            var g1 = groups - 1;
            var hup = MemoryMarshal.Cast<float, Vector<float>>(HupByTap.AsSpan());
            Vector<float> h00 = hup[0], h01 = hup[groups], h02 = hup[2 * groups], h03 = hup[3 * groups];
            Vector<float> h10 = hup[g1], h11 = hup[groups + g1], h12 = hup[2 * groups + g1], h13 = hup[3 * groups + g1];
            var rows = MemoryMarshal.Cast<float, Vector<float>>(y_rows.AsSpan(0, L_SUBFRP1 * lanes));
            var x = sig_in.AsSpan(past0 - 3, L_SUBFRP1 + 3); /* x[n - k] is x[n + 3 - k] here */
            var s = sig.Slice(0, L_SUBFR);

            Vector<float> x3 = new Vector<float>(x[0]), x2 = new Vector<float>(x[1]), x1 = new Vector<float>(x[2]);
            var x0 = new Vector<float>(x[3]);
            var prev0 = ((Vector<float>.Zero + h00 * x0 + h01 * x1) + h02 * x2) + h03 * x3;
            var prev1 = ((Vector<float>.Zero + h10 * x0 + h11 * x1) + h12 * x2) + h13 * x3;
            rows[0] = prev0;
            rows[g1] = prev1;
            x3 = x2; x2 = x1; x1 = x0; x0 = new Vector<float>(x[4]);
            var cur0 = ((Vector<float>.Zero + h00 * x0 + h01 * x1) + h02 * x2) + h03 * x3;
            var cur1 = ((Vector<float>.Zero + h10 * x0 + h11 * x1) + h12 * x2) + h13 * x3;
            rows[groups] = cur0;
            rows[groups + g1] = cur1;

            // sums over m from 0: a = sig[m] y[m], b = sig[m] y[m + 1]; c = y[m]² from m = 1
            var sm = new Vector<float>(s[0]);
            Vector<float> c0 = Vector<float>.Zero, c1 = Vector<float>.Zero;
            Vector<float> a0 = Vector<float>.Zero + sm * prev0, a1 = Vector<float>.Zero + sm * prev1;
            Vector<float> b0 = Vector<float>.Zero + sm * cur0, b1 = Vector<float>.Zero + sm * cur1;
            for (var n = 2; n < L_SUBFRP1; n++)
            {
                prev0 = cur0;
                prev1 = cur1;
                x3 = x2; x2 = x1; x1 = x0; x0 = new Vector<float>(x[n + 3]);
                cur0 = ((Vector<float>.Zero + h00 * x0 + h01 * x1) + h02 * x2) + h03 * x3;
                cur1 = ((Vector<float>.Zero + h10 * x0 + h11 * x1) + h12 * x2) + h13 * x3;
                rows[n * groups] = cur0;
                rows[n * groups + g1] = cur1;
                sm = new Vector<float>(s[n - 1]);
                c0 += prev0 * prev0;
                c1 += prev1 * prev1;
                a0 += sm * prev0;
                a1 += sm * prev1;
                b0 += sm * cur0;
                b1 += sm * cur1;
            }

            var results = MemoryMarshal.Cast<float, Vector<float>>(phase_sums.AsSpan());
            results[0] = c0;
            results[g1] = c1;
            results[groups] = a0;
            results[groups + g1] = a1;
            results[2 * groups] = b0;
            results[2 * groups + g1] = b1;
            phase_sums.AsSpan(0, count).CopyTo(common);
            phase_sums.AsSpan(lanes, count).CopyTo(nums0);
            phase_sums.AsSpan(2 * lanes, count).CopyTo(nums1);
        }

        /* y_up of every phase, sample by sample (phases) */
        private readonly float[] y_rows = new float[L_SUBFRP1 * PhaseLanes];

        /* phases' sums, a vector of phases each: common, nums0, nums1 */
        private readonly float[] phase_sums = new float[3 * PhaseLanes];

        /* search_del's values per phase */
        private readonly float[] search_tab_den0 = new float[F_UP_PST - 1], search_tab_den1 = new float[F_UP_PST - 1];
        private readonly float[] search_common = new float[F_UP_PST - 1];
        private readonly float[] search_nums0 = new float[F_UP_PST - 1], search_nums1 = new float[F_UP_PST - 1];

        /** Puts y_up of one phase (1 to F_UP_PST - 1) where the reference keeps it, at y_up[(phase - 1) * L_SUBFRP1]. */
        private void phase_row(int phase)
        {
            var row = y_up.AsSpan((phase - 1) * L_SUBFRP1, L_SUBFRP1);
            for (var n = 0; n < row.Length; n++)
                row[n] = y_rows[n * PhaseLanes + phase - 1];
        }

        /**
 * Computes best (shortest) integer LTP delay + fine search
 *
 * @param t0                input : pitch delay given by coder
 * @param ptr_sig_in        input : input signal (with delay line)
 * @param ptr_sig_in_offset input : input signal offset
 * @param ltpdel            output: delay = *ltpdel - *phase / f_up
 * @param phase             output: phase
 * @param num_gltp          output: numerator of LTP gain
 * @param den_gltp          output: denominator of LTP gain
 * @param y_up
 * @param off_yup
 */
        private void search_del(
            int t0,
            float[] ptr_sig_in,
            int ptr_sig_in_offset,
            IntReference ltpdel,
            IntReference phase,
            FloatReference num_gltp,
            FloatReference den_gltp,
            float[] y_up,
            IntReference off_yup
        )
        {
            /* Variables and local arrays */
            var tab_den0 = search_tab_den0;
            var tab_den1 = search_tab_den1;
            int ptr_den0, ptr_den1;
            int ptr_sig_past0;

            int i, n, ioff, i_max;
            float ener, num, numsq, den0, den1;
            float den_int, num_int;
            float den_max, num_max, numsq_max;
            int phi_max;
            int lambda, phi;
            float temp0, temp1;
            int ptr_y_up;

            /* Compute current signal energy         */
            /* and the numerators and denominators of the 3 integer delays around t0 (only the best one's  */
            /* denominator is used below), each sum in the order of the reference                          */
            lambda = t0 - 1;
            var sig = ptr_sig_in.AsSpan(ptr_sig_in_offset, L_SUBFR);
            var past = ptr_sig_in.AsSpan(ptr_sig_in_offset - lambda - 2, L_SUBFR + 2);
            ener = 0.0f;
            float num0 = 0.0f, num1 = 0.0f, num2 = 0.0f;
            float den_0 = 0.0f, den_1 = 0.0f, den_2 = 0.0f;
            for (n = 0; n < L_SUBFR; n++)
            {
                float s = sig[n];
                float p0 = past[n + 2], p1 = past[n + 1], p2 = past[n];
                ener += s * s;
                num0 += s * p0;
                num1 += s * p1;
                num2 += s * p2;
                den_0 += p0 * p0;
                den_1 += p1 * p1;
                den_2 += p2 * p2;
            }
            if (ener < 0.1f)
            {
                num_gltp.value = 0.0f;
                den_gltp.value = 1.0f;
                ltpdel.value = 0;
                phase.value = 0;
                return;
            }

            /* Selects best of 3 integer delays  */
            /* Maximum of 3 numerators around t0 */
            /* coder LTP delay                   */

            num_int = -1.0e30f;

            /* initialization used only to suppress Microsoft Visual C++ warnings */
            i_max = 0;
            for (i = 0; i < 3; i++)
            {
                num = i == 0 ? num0 : i == 1 ? num1 : num2;
                if (num > num_int)
                {
                    i_max = i;
                    num_int = num;
                }
            }

            if (num_int <= 0.0f)
            {
                num_gltp.value = 0.0f;
                den_gltp.value = 1.0f;
                ltpdel.value = 0;
                phase.value = 0;
                return;
            }

            /* Calculates denominator for lambda_max */
            lambda += i_max;
            den_int = i_max == 0 ? den_0 : i_max == 1 ? den_1 : den_2;
            if (den_int < 0.1f)
            {
                num_gltp.value = 0.0f;
                den_gltp.value = 1.0f;
                ltpdel.value = 0;
                phase.value = 0;
                return;
            }
            /* Select best phase around lambda */

            /* Compute y_up & denominators */
            ptr_y_up = 0;
            den_max = den_int;
            ptr_den0 = 0;
            ptr_den1 = 0;
            ptr_sig_past0 = ptr_sig_in_offset + LH_UP_S - 1 - lambda; /* points on lambda_max+1 */

            /* y_up for every phase, the energies common to den0 and den1, and the numerators for       */
            /* lambda_max+1 and lambda_max, of all the phases at once                                    */
            var common = search_common;
            var nums0 = search_nums0;
            var nums1 = search_nums1;
            phases(ptr_sig_in, ptr_sig_past0, sig, common, nums0, nums1);
            ptr_y_up = 0;

            /* loop on phase  */
            for (phi = 1; phi < F_UP_PST; phi++)
            {

                /* recursive computation of den0 (lambda_max+1) and den1 (lambda_max) */

                /* common part to den0 and den1 */
                temp0 = common[phi - 1];

                /* den0 */
                var first = y_rows[phi - 1];                        /* y_up[ptr_y_up + 0] */
                var last = y_rows[L_SUBFR * PhaseLanes + phi - 1];  /* y_up[ptr_y_up + L_SUBFR] */
                den0 = temp0 + first * first;
                tab_den0[ptr_den0] = den0;
                ptr_den0++;

                /* den1 */
                den1 = temp0 + last * last;
                tab_den1[ptr_den1] = den1;
                ptr_den1++;

                if (Math.Abs(first) > Math.Abs(last))
                {
                    if (den0 > den_max)
                        den_max = den0;
                }
                else
                {
                    if (den1 > den_max)
                        den_max = den1;
                }

                ptr_y_up += L_SUBFRP1;
            }

            if (den_max < 0.1f)
            {
                num_gltp.value = 0.0f;
                den_gltp.value = 1.0f;
                ltpdel.value = 0;
                phase.value = 0;
                return;
            }
            /* Computation of the numerators                */
            /* and selection of best num*num/den            */
            /* for non null phases                          */

            /* Initialize with null phase */
            num_max = num_int;
            den_max = den_int;
            numsq_max = num_max * num_max;
            phi_max = 0;
            ioff = 1;

            ptr_den0 = 0;
            ptr_den1 = 0;
            ptr_y_up = 0;

            /* if den_max = 0 : will be selected and declared unvoiced */
            /* if num!=0 & den=0 : will be selected and declared unvoiced */
            /* degenerated seldom cases, switch off LT is OK */

            /* Loop on phase */
            for (phi = 1; phi < F_UP_PST; phi++)
            {

                /* computes num for lambda_max+1 - phi/F_UP_PST */
                num = nums0[phi - 1];
                if (num < 0.0f) num = 0.0f;
                numsq = num * num;

                /* selection if num/sqrt(den0) max */
                den0 = tab_den0[ptr_den0];
                ptr_den0++;
                temp0 = numsq * den_max;
                temp1 = numsq_max * den0;
                if (temp0 > temp1)
                {
                    num_max = num;
                    numsq_max = numsq;
                    den_max = den0;
                    ioff = 0;
                    phi_max = phi;
                }

                /* computes num for lambda_max - phi/F_UP_PST */
                num = nums1[phi - 1];
                if (num < 0.0f) num = 0.0f;
                numsq = num * num;

                /* selection if num/sqrt(den1) max */
                den1 = tab_den1[ptr_den1];
                ptr_den1++;
                temp0 = numsq * den_max;
                temp1 = numsq_max * den1;
                if (temp0 > temp1)
                {
                    num_max = num;
                    numsq_max = numsq;
                    den_max = den1;
                    ioff = 1;
                    phi_max = phi;
                }

                ptr_y_up += L_SUBFR;
            }

            /* test if normalised crit0[iopt] > THRESCRIT  */

            if (num_max == 0.0f || den_max <= 0.1f)
            {
                num_gltp.value = 0.0f;
                den_gltp.value = 1.0f;
                ltpdel.value = 0;
                phase.value = 0;
                return;
            }

            /* comparison num * num            */
            /* with ener * den x THRESCRIT      */
            temp1 = den_max * ener * THRESCRIT;
            if (numsq_max >= temp1)
            {
                ltpdel.value = lambda + 1 - ioff;
                off_yup.value = ioff;
                phase.value = phi_max;
                num_gltp.value = num_max;
                den_gltp.value = den_max;
            }
            else
            {
                num_gltp.value = 0.0f;
                den_gltp.value = 1.0f;
                ltpdel.value = 0;
                phase.value = 0;
            }
        }

        /**
 * Ltp  postfilter
 *
 * @param s_in          input : input signal with past
 * @param s_in_offset   input : input signal offset
 * @param s_ltp         input : filtered signal with gain 1
 * @param s_ltp_offset  input : filtered signal offset
 * @param s_out         output: output signal
 * @param s_out_offset  input: output signal offset
 * @param gain_plt      input : filter gain
 */
        private void filt_plt(
            float[] s_in,
            int s_in_offset,
            float[] s_ltp,
            int s_ltp_offset,
            float[] s_out,
            int s_out_offset,
            float gain_plt
        )
        {

            /* Local variables */
            int n;
            float temp;
            float gain_plt_1;

            gain_plt_1 = 1.0f - gain_plt;

            for (n = 0; n < L_SUBFR; n++)
            {
                /* s_out(n) = gain_plt x s_in(n) + gain_plt_1 x s_ltp(n)    */
                temp = gain_plt * s_in[s_in_offset + n];
                temp += gain_plt_1 * s_ltp[s_ltp_offset + n];
                s_out[s_out_offset + n] = temp;
            }
        }

        /**
 * Compute delayed signal,
 * num &amp; den of gain for fractional delay
 * with long interpolation filter
 *
 * @param s_in           input signal with past
 * @param s_in_offset    input signal with past
 * @param ltpdel         delay factor
 * @param phase          phase factor
 * @param y_up           delayed signal
 * @param y_up_offset    delayed signal offset
 * @param num            numerator of LTP gain
 * @param den            denominator of LTP gain
 */
        private void compute_ltp_l(
            float[] s_in,
            int s_in_offset,
            int ltpdel,
            int phase,
            float[] y_up,
            int y_up_offset,
            FloatReference num,
            FloatReference den
        )
        {
            var tab_hup_l = TabLd8k.tab_hup_l;

            /* Pointer on table of constants */
            int ptr_h;

            /* Local variables */
            int ptr2;

            /* Filtering with long filter */
            ptr_h = (phase - 1) * LH2_L;
            ptr2 = s_in_offset - ltpdel + LH_UP_L;

            /* Compute y_up */
            CorFunc.sums_of_products(
                tab_hup_l.AsSpan(ptr_h, LH2_L), s_in, ptr2, -1, y_up.AsSpan(y_up_offset, L_SUBFR));

            /* Compute num and den, side by side, each in the reference's order */
            var y = y_up.AsSpan(y_up_offset, L_SUBFR);
            var s = s_in.AsSpan(s_in_offset, L_SUBFR);
            var _num = 0.0f;
            var _den = 0.0f;
            for (var n = 0; n < y.Length; n++)
            {
                _num += y[n] * s[n];
                _den += y[n] * y[n];
            }
            if (_num < 0.0f) _num = 0.0f;
            num.value = _num;
            den.value = _den;
        }

        /**
 * Selects best of (gain1, gain2)
 * with gain1 = num1 / den1
 * and  gain2 = num2 / den2
 *
 * @param num1  input : numerator of gain1
 * @param den1  input : denominator of gain1
 * @param num2  input : numerator of gain2
 * @param den2  input : denominator of gain2
 * @return      1 = 1st gain, 2 = 2nd gain
 */
        private int select_ltp(
            float num1,
            float den1,
            float num2,
            float den2
        )
        {
            if (den2 == 0.0f)
                return 1;
            if (num2 * num2 * den1 > num1 * num1 * den2)
                return 2;
            return 1;
        }

        /**
 * From the impulse response of A(gamma2) / A(gamma1) (prepare's filter),
 * controls gain : computation of energy impulse response as
 *                    SUMn  (abs (h[n])) and computes parcor0
 *
 * @param h                     input : impulse response of A(gamma2) / A(gamma1)
 * @param sig_ltp_ptr           in/out: input of 1/A(gamma1) : scaled by 1/g0
 * @param sig_ltp_ptr_offset    input : input of 1/A(gamma1) ... offset
 * @return  1st parcor calcul. on composed filter
 */
        private float calc_st_filt(
            float[] h,
            float[] sig_ltp_ptr,
            int sig_ltp_ptr_offset
        )
        {
            float parcor0; /* output: 1st parcor calcul. on composed filter */
            float g0, temp;

            /* computes 1st parcor */
            parcor0 = calc_rc0_h(h);

            /* computes gain g0 */
            g0 = 0.0f;
            foreach (var x in h.AsSpan(0, LONG_H_ST))
                g0 += Math.Abs(x);

            /* Scale signal input of 1/A(gamma1) */
            if (g0 > 1.0f)
            {
                temp = 1.0f / g0;
                scale(sig_ltp_ptr.AsSpan(sig_ltp_ptr_offset, L_SUBFR), temp);
            }

            return parcor0;
        }

        /** x[i] = x[i] * k, each product on its own, so lanes give the same bits. */
        private static void scale(Span<float> x, float k)
        {
            var i = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var vk = new Vector<float>(k);
                var lanes = MemoryMarshal.Cast<float, Vector<float>>(x);
                for (var v = 0; v < lanes.Length; v++)
                    lanes[v] *= vk;
                i = lanes.Length * Vector<float>.Count;
            }
            for (; i < x.Length; i++)
                x[i] *= k;
        }

        /**
 * Computes 1st parcor from composed filter impulse response.
 *
 * @param h     input : impulse response of composed filter
 * @return      1st parcor
 */
        private float calc_rc0_h(
            float[] h
        )
        {
            float acf0, acf1;
            int i;

            /* computation of the autocorrelation function acf */
            /* both sums side by side, each in the reference's order */
            var r = h.AsSpan(0, LONG_H_ST);
            acf0 = r[0] * r[0];
            acf1 = 0.0f;
            for (i = 1; i < r.Length; i++)
            {
                acf0 += r[i] * r[i];
                acf1 += r[i - 1] * r[i];
            }

            /* Initialisation of the calculation */
            if (acf0 == 0.0f)
                return 0.0f; /* output: 1st parcor */

            /* Compute 1st parcor */
            if (acf0 < Math.Abs(acf1))
                return 0.0f; /* output: 1st parcor */
            return -acf1 / acf0; /* output: 1st parcor */
        }

        /**
 * Tilt filtering with : (1 + mu z-1) * (1/1-|mu|).
 * computes y[n] = (1/1-|mu|) (x[n]+mu*x[n-1])
 *
 * @param sig_in            input : input signal (beginning at sample -1)
 * @param sig_out           output: output signal
 * @param sig_out_offset    input: output signal offset
 * @param parcor0           input : parcor0 (mu = parcor0 * gamma3)
 */
        private void filt_mu(
            float[] sig_in,
            float[] sig_out,
            int sig_out_offset,
            float parcor0
        )
        {
            int n;
            float mu, ga, temp;

            if (parcor0 > 0.0f)
                mu = parcor0 * GAMMA3_PLUS;
            else
                mu = parcor0 * GAMMA3_MINUS;
            ga = 1.0f / (1.0f - Math.Abs(mu));

            /* sig_in starts at sample -1; every output is its own temp = mu*x[n-1]; temp += x[n]; out = ga*temp */
            var previous = sig_in.AsSpan(0, L_SUBFR);
            var current = sig_in.AsSpan(1, L_SUBFR);
            var output = sig_out.AsSpan(sig_out_offset, L_SUBFR);
            n = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var vmu = new Vector<float>(mu);
                var vga = new Vector<float>(ga);
                for (; n <= L_SUBFR - Vector<float>.Count; n += Vector<float>.Count)
                {
                    var t = vmu * Lanes.load(previous, n);
                    t += Lanes.load(current, n);
                    Lanes.store(output, n, vga * t);
                }
            }
            for (; n < L_SUBFR; n++)
            {
                temp = mu * previous[n];
                temp += current[n];
                output[n] = ga * temp;
            }
        }

        /**
 * Control of the subframe gain.
 * gain[n] = AGC_FAC * gain[n-1] + (1 - AGC_FAC) g_in/g_out
 *
 * @param sig_in            input : postfilter input signal
 * @param sig_in_offset     input : postfilter input signal offset
 * @param sig_out           in/out: postfilter output signal
 * @param sig_out_offset    input: postfilter output signal offset
 * @param gain_prec         input : last value of gain for subframe
 * @return gain_prec        last value of gain for subframe
 */
        private float scale_st(
            float[] sig_in,
            int sig_in_offset,
            float[] sig_out,
            int sig_out_offset,
            float gain_prec
        )
        {
            float gain_in, gain_out;
            float g0;

            /* compute input gain */
            gain_in = 0.0f;
            gain_out = 0.0f;
            var input = sig_in.AsSpan(sig_in_offset, L_SUBFR);
            var output = sig_out.AsSpan(sig_out_offset, L_SUBFR);
            /* with the output gain side by side, each in the reference's order; it only counts when gain_in is not 0 */
            for (int i = 0; i < input.Length; i++)
            {
                gain_in += Math.Abs(input[i]);
                gain_out += Math.Abs(output[i]);
            }
            if (gain_in == 0.0f)
            {
                g0 = 0.0f;
            }
            else
            {

                /* Compute output gain */
                if (gain_out == 0.0f)
                {
                    gain_prec = 0.0f;
                    return gain_prec;
                }

                g0 = gain_in / gain_out;
                g0 *= AGC_FAC1;
            }

            /* compute gain(n) = AGC_FAC gain(n-1) + (1-AGC_FAC)gain_in/gain_out */
            /* sig_out(n) = gain(n) sig_out(n)                                   */
            for (int i = 0; i < output.Length; i++)
            {
                gain_prec *= AGC_FAC;
                gain_prec += g0;
                output[i] *= gain_prec;
            }

            return gain_prec;
        }
    }
}
