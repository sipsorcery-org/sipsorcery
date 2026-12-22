using System;
using System.Numerics;
using System.Runtime.CompilerServices;
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
#endif

namespace SIPSorcery.Media
{
    /// <summary>
    /// SpanDSP - a series of DSP components for telephony
    /// 
    /// g722_decode.c - The ITU G.722 codec, decode part.
    /// 
    /// Written by Steve Underwood &lt;steveu@coppice.org&gt;
    /// 
    /// Copyright (C) 2005 Steve Underwood
    /// Ported to C# by Mark Heath 2011
    /// 
    /// Despite my general liking of the GPL, I place my own contributions 
    /// to this code in the public domain for the benefit of all mankind -
    /// even the slimy ones who might try to proprietize my work and use it
    /// to my detriment.
    ///  
    /// Based in part on a single channel G.722 codec which is:
    /// Copyright (c) CMU 1993
    /// Computer Science, Speech Group
    /// Chengxiang Lu and Alex Hauptmann
    /// </summary>
    public class G722Codec
    {
        /// <summary>
        /// The pairs of samples, or the codes, taken at a time: 20 ms.
        /// </summary>
        internal const int CHUNK = 160;

        /// <summary>
        /// The pairs of samples in the QMF's window before the newest.
        /// </summary>
        internal const int HISTORY = 11;

        /// <summary>
        /// hard limits to 16 bit samples: one comparison, as the value nearly always fits
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int Saturate(int amp)
        {
            return (short)amp == amp ? amp : (amp >> 31) ^ Int16.MaxValue;
        }

        /// <summary>
        /// limits to the 15 bits of the band signals (ITU-T G.722 LIMIT)
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int Limit(int amp)
        {
            return (amp << 17) >> 17 == amp ? amp : (amp >> 31) ^ 16383;
        }

        /// <summary>
        /// -value when the mask is -1, value when it's 0. The signs it's used for are as good as
        /// random, so a branch would be mispredicted half the time.
        /// </summary>
        static int NegateIf(int value, int mask)
        {
            return (value ^ mask) - mask;
        }

        static readonly int[] wl = { -60, -30, 58, 172, 334, 538, 1198, 3042 };
        static readonly int[] rl42 = { 0, 7, 6, 5, 4, 3, 2, 1, 7, 6, 5, 4, 3, 2, 1, 0 };
        static readonly int[] ilb = { 2048, 2093, 2139, 2186, 2233, 2282, 2332, 2383, 2435, 2489, 2543, 2599, 2656, 2714, 2774, 2834, 2896, 2960, 3025, 3091, 3158, 3228, 3298, 3371, 3444, 3520, 3597, 3676, 3756, 3838, 3922, 4008 };
        static readonly int[] wh = { 0, -214, 798 };
        static readonly int[] rh2 = { 2, 1, 2, 1 };
        static readonly int[] qm2 = { -7408, -1616, 7408, 1616 };
        static readonly int[] qm4 = { 0, -20456, -12896, -8968, -6288, -4240, -2584, -1200, 20456, 12896, 8968, 6288, 4240, 2584, 1200, 0 };
        static readonly int[] qm5 = { -280, -280, -23352, -17560, -14120, -11664, -9752, -8184, -6864, -5712, -4696, -3784, -2960, -2208, -1520, -880, 23352, 17560, 14120, 11664, 9752, 8184, 6864, 5712, 4696, 3784, 2960, 2208, 1520, 880, 280, -280 };
        static readonly int[] qm6 = { -136, -136, -136, -136, -24808, -21904, -19008, -16704, -14984, -13512, -12280, -11192, -10232, -9360, -8576, -7856, -7192, -6576, -6000, -5456, -4944, -4464, -4008, -3576, -3168, -2776, -2400, -2032, -1688, -1360, -1040, -728, 24808, 21904, 19008, 16704, 14984, 13512, 12280, 11192, 10232, 9360, 8576, 7856, 7192, 6576, 6000, 5456, 4944, 4464, 4008, 3576, 3168, 2776, 2400, 2032, 1688, 1360, 1040, 728, 432, 136, -432, -136 };
        // The coefficients of the even taps, in order, between those of the odd taps, which are the same in reverse.
        static readonly int[] qmf_coeffs = { 3, -11, -11, 53, 12, -156, 32, 362, -210, -805, 951, 3876, 3876, 951, -805, -210, 362, 32, -156, 12, 53, -11, -11, 3 };
        // QUANTL's thresholds over det, from 1 to 29; 0 at 0, 30 and 31, so that every magnitude reaches those three.
        static readonly int[] q6 = { 0, 35, 72, 110, 150, 190, 233, 276, 323, 370, 422, 473, 530, 587, 650, 714, 786, 858, 940, 1023, 1121, 1219, 1339, 1458, 1612, 1765, 1980, 2195, 2557, 2919, 0, 0 };
        static readonly int q6_2 = q6[2], q6_6 = q6[6], q6_10 = q6[10], q6_14 = q6[14], q6_18 = q6[18], q6_22 = q6[22], q6_26 = q6[26];

        // The codes of the low band's positive differences, then those of the negative ones.
        static readonly int[] il =
        {
            0, 61, 60, 59, 58, 57, 56, 55, 54, 53, 52, 51, 50, 49, 48, 47, 46, 45, 44, 43, 42, 41, 40, 39, 38, 37, 36, 35, 34, 33, 32, 0,
            0, 63, 62, 31, 30, 29, 28, 27, 26, 25, 24, 23, 22, 21, 20, 19, 18, 17, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 0
        };

        // LOGSCL's and LOGSCH's step for each code: wl[rl42[code]] and wh[rh2[code]].
        static readonly int[] lowLogSteps = Compose(wl, rl42);
        static readonly int[] highLogSteps = Compose(wh, rh2);

        // SCALEL and SCALEH in one table: det for nb >> 6 in the high band, for (nb >> 6) + 64 in the low band.
        static readonly int[] scales = Scales();

        static int[] Compose(int[] values, int[] indexes)
        {
            var composed = new int[indexes.Length];
            for (int i = 0; i < indexes.Length; i++)
            {
                composed[i] = values[indexes[i]];
            }
            return composed;
        }

        static int[] Scales()
        {
            // the high band's nb goes up to 22528 and the low band's to 18432: 352 either way
            var table = new int[(22528 >> 6) + 1];
            for (int n = 0; n < table.Length; n++)
            {
                int shift = 10 - (n >> 5);
                int value = ilb[n & 31];
                table[n] = (shift < 0 ? value << -shift : value >> shift) << 2;
            }
            return table;
        }

        /// <summary>
        /// One band's adaptive predictor but for its zero section: the estimate s of the band's signal, the pole
        /// section (a1 and a2 over the past signals r and partial signals p) and the scale factor (nb, det).
        /// </summary>
        private struct Poles
        {
            public int s, sp, sz, nb, det, a1, a2, r1, r2, p1, p2;

            public Poles(Band band)
            {
                s = band.s;
                sp = band.sp;
                sz = band.sz;
                nb = band.nb;
                det = band.det;
                a1 = band.a[1];
                a2 = band.a[2];
                r1 = band.r[1];
                r2 = band.r[2];
                p1 = band.p[1];
                p2 = band.p[2];
            }

            public void Save(Band band)
            {
                band.s = s;
                band.sp = sp;
                band.sz = sz;
                band.nb = nb;
                band.det = det;
                band.a[1] = a1;
                band.a[2] = a2;
                band.r[1] = r1;
                band.r[2] = r2;
                band.p[1] = p1;
                band.p[2] = p2;
            }
        }

        /// <summary>
        /// One band's zero section: Block 4's UPZERO, DELAYA for the differences, and FILTEZ.
        /// </summary>
        private interface IZeros
        {
            void Load(Band band);

            void Save(Band band);

            /// <summary>
            /// Takes the band's new difference d and gives the zero section's estimate before it's saturated.
            /// </summary>
            int Next(int d);
        }

        /// <summary>
        /// The six taps one by one, as in the ITU-T reference. Each coefficient comes out of UPZERO within 16 bits
        /// without saturating: the leak takes b from 32767 to 32639 and from -32768 to -32640, and the step is 128.
        /// </summary>
        private struct ScalarZeros : IZeros
        {
            int b1, b2, b3, b4, b5, b6, d1, d2, d3, d4, d5, d6;

            public void Load(Band band)
            {
                int[] b = band.b;
                int[] d = band.d;
                b1 = b[1]; b2 = b[2]; b3 = b[3]; b4 = b[4]; b5 = b[5]; b6 = b[6];
                d1 = d[1]; d2 = d[2]; d3 = d[3]; d4 = d[4]; d5 = d[5]; d6 = d[6];
            }

            public void Save(Band band)
            {
                int[] b = band.b;
                int[] d = band.d;
                b[1] = b1; b[2] = b2; b[3] = b3; b[4] = b4; b[5] = b5; b[6] = b6;
                d[1] = d1; d[2] = d2; d[3] = d3; d[4] = d4; d[5] = d5; d[6] = d6;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public int Next(int d)
            {
                int step = d == 0 ? 0 : 128;
                b1 = Tap(b1, d1, d, step);
                b2 = Tap(b2, d2, d, step);
                b3 = Tap(b3, d3, d, step);
                b4 = Tap(b4, d4, d, step);
                b5 = Tap(b5, d5, d, step);
                b6 = Tap(b6, d6, d, step);
                int sz = Term(b1, d) + Term(b2, d1) + Term(b3, d2) + Term(b4, d3) + Term(b5, d4) + Term(b6, d5);
                d6 = d5;
                d5 = d4;
                d4 = d3;
                d3 = d2;
                d2 = d1;
                d1 = d;
                return sz;
            }

            /// <summary>
            /// UPZERO: up a step when the tap's difference had the sign of the new one, down one when not, and a leak.
            /// </summary>
            static int Tap(int b, int older, int d, int step)
            {
                return NegateIf(step, (older ^ d) >> 31) + ((b * 32640) >> 15);
            }

            static int Term(int b, int newer)
            {
                return (b * Saturate(newer + newer)) >> 15;
            }
        }

#if NET8_0_OR_GREATER
        /// <summary>
        /// The six taps at once, in the lanes of a vector of 16 bit values. Differences fit 16 bits: det is at most
        /// 32064 and the dequantisers at most 24808, so |d| is at most 24272.
        /// </summary>
        private struct VectorZeros : IZeros
        {
            // b1 to b6 and d1 to d6 in lanes 0 to 5; lanes 6 and 7 of d are 0, which keeps those of b out of the sum.
            Vector128<short> b, d;

            public static bool IsSupported => AdvSimd.Arm64.IsSupported || Ssse3.IsSupported;

            public void Load(Band band)
            {
                int[] bs = band.b;
                int[] ds = band.d;
                b = Vector128.Create((short)bs[1], (short)bs[2], (short)bs[3], (short)bs[4], (short)bs[5], (short)bs[6], 0, 0);
                d = Vector128.Create((short)ds[1], (short)ds[2], (short)ds[3], (short)ds[4], (short)ds[5], (short)ds[6], 0, 0);
            }

            public void Save(Band band)
            {
                for (int i = 0; i < 6; i++)
                {
                    band.b[i + 1] = b.GetElement(i);
                    band.d[i + 1] = d.GetElement(i);
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public int Next(int dn)
            {
                var all = Vector128.Create((short)dn);
                var step = Vector128.AndNot(Vector128.Create((short)128), Vector128.Equals(all, Vector128<short>.Zero));
                var sign = Vector128.ShiftRightArithmetic(d ^ all, 15);
                b = ((step ^ sign) - sign) + Leaked(b);
                d = ShiftIn(all, d) & taps;
                return SumOfTerms(b, Doubled(d));
            }
        }

        // the lanes of the six taps
        static readonly Vector128<short> taps = Vector128.Create(-1, -1, -1, -1, -1, -1, 0, 0);

        /// <summary>
        /// UPZERO's leak: (b * 32640) >> 15, which is b + ((b * -128) >> 15).
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Leaked(Vector128<short> b)
        {
            if (AdvSimd.Arm64.IsSupported)
            {
                return b + AdvSimd.MultiplyDoublingSaturateHigh(b, Vector128.Create((short)-128));
            }
            return b + Sse2.MultiplyHigh(b, Vector128.Create((short)-256));
        }

        /// <summary>
        /// The differences moved up one lane, lane 0 taking lane 7 of fill.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> ShiftIn(Vector128<short> fill, Vector128<short> d)
        {
            if (AdvSimd.Arm64.IsSupported)
            {
                return AdvSimd.ExtractVector128(fill, d, 7);
            }
            return Ssse3.AlignRight(d, fill, 14);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Doubled(Vector128<short> d)
        {
            return AdvSimd.Arm64.IsSupported ? AdvSimd.AddSaturate(d, d) : Sse2.AddSaturate(d, d);
        }

        /// <summary>
        /// FILTEZ: the sum of (b * doubled) >> 15 over the lanes.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int SumOfTerms(Vector128<short> b, Vector128<short> doubled)
        {
            Vector128<int> lower, upper;
            if (AdvSimd.Arm64.IsSupported)
            {
                lower = AdvSimd.MultiplyWideningLower(b.GetLower(), doubled.GetLower());
                upper = AdvSimd.MultiplyWideningUpper(b, doubled);
            }
            else
            {
                var low = Sse2.MultiplyLow(b, doubled);
                var high = Sse2.MultiplyHigh(b, doubled);
                lower = Sse2.UnpackLow(low, high).AsInt32();
                upper = Sse2.UnpackHigh(low, high).AsInt32();
            }
            return Vector128.Sum(Vector128.ShiftRightArithmetic(lower, 15) + Vector128.ShiftRightArithmetic(upper, 15));
        }

        // QUANTL's thresholds, in four vectors of 16 bit lanes: q6 << 3 where (q6 * det) >> 12 is taken as a
        // doubling multiply's high half (Arm), q6 << 4 where it's an unsigned multiply's (x86).
        static readonly Vector128<short> q6Lanes0 = Q6Lanes(0), q6Lanes1 = Q6Lanes(8), q6Lanes2 = Q6Lanes(16), q6Lanes3 = Q6Lanes(24);

        static Vector128<short> Q6Lanes(int first)
        {
            int shift = AdvSimd.Arm64.IsSupported ? 3 : 4;
            Span<short> lanes = stackalloc short[8];
            for (int i = 0; i < lanes.Length; i++)
            {
                lanes[i] = (short)(q6[first + i] << shift);
            }
            return Vector128.Create((ReadOnlySpan<short>)lanes);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<short> Thresholds(Vector128<short> q6Lanes, Vector128<short> det)
        {
            if (AdvSimd.Arm64.IsSupported)
            {
                return AdvSimd.MultiplyDoublingSaturateHigh(q6Lanes, det);
            }
            return Sse2.MultiplyHigh(q6Lanes.AsUInt16(), det.AsUInt16()).AsInt16();
        }
#endif

        /// <summary>
        /// QUANTL: 1 and the number of the thresholds (q6[i] * det) >> 12, i from 1 to 29, that the magnitude
        /// of the low band's difference reaches. They go up with i, so the count is where the reference's
        /// search stops.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int QuantizeLow(int magnitude, int det)
        {
#if NET8_0_OR_GREATER
            if (VectorZeros.IsSupported)
            {
                // det is at most 32064 and the magnitude at most 32767
                var m = Vector128.Create((short)magnitude);
                var d = Vector128.Create((short)det);
                var above = Vector128.GreaterThan(Thresholds(q6Lanes0, d), m) + Vector128.GreaterThan(Thresholds(q6Lanes1, d), m)
                    + Vector128.GreaterThan(Thresholds(q6Lanes2, d), m) + Vector128.GreaterThan(Thresholds(q6Lanes3, d), m);
                // 32 lanes, 3 of them reached always: 1 + (32 - 3 - above)
                return 30 + Vector128.Sum(above);
            }
#endif
            int i = 1;
            while (i < 30 && magnitude >= (q6[i] * det) >> 12)
            {
                i++;
            }
            return i;
        }

        /// <summary>
        /// The 4 bit code that the low band adapts to, il[QUANTL] >> 2, from 7 of QUANTL's 29 thresholds: those
        /// where it changes. Each sample's estimate waits for the one before's code, so the encoder is one long
        /// chain through this; the scalar comparisons are shorter in it than QuantizeLow's, and their products
        /// are ready before the difference is.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int LowCode(int el, int det)
        {
            int magnitude = el ^ (el >> 31);
            int reached = (magnitude >= (q6_2 * det) >> 12 ? 1 : 0) + (magnitude >= (q6_6 * det) >> 12 ? 1 : 0)
                + (magnitude >= (q6_10 * det) >> 12 ? 1 : 0) + (magnitude >= (q6_14 * det) >> 12 ? 1 : 0)
                + (magnitude >= (q6_18 * det) >> 12 ? 1 : 0) + (magnitude >= (q6_22 * det) >> 12 ? 1 : 0)
                + (magnitude >= (q6_26 * det) >> 12 ? 1 : 0);
            // 15 down to 8 for a positive difference; for a negative one 15 below the first threshold, else 7 down to 1
            return 15 - reached - ((el >> 31) & (reached == 0 ? 0 : 7));
        }

        /// <summary>
        /// Block 4: the band's predictor takes in its new difference d.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Block4<TZeros>(ref Poles band, ref TZeros zeros, int d) where TZeros : struct, IZeros
        {
            int wd1;
            int wd2;
            int wd3;
            int a1 = band.a1;
            int a2 = band.a2;

            // Block 4, RECONS
            int r0 = Saturate(band.s + d);

            // Block 4, PARREC
            int p0 = Saturate(band.sz + d);

            // Block 4, UPPOL2
            int sameSign = ~(p0 ^ band.p1) >> 31;
            wd1 = Saturate(a1 << 2);

            wd2 = NegateIf(wd1, sameSign);
            if (wd2 > 32767)
            {
                wd2 = 32767;
            }

            wd3 = NegateIf(128, (p0 ^ band.p2) >> 31);
            wd3 += (wd2 >> 7);
            wd3 += (a2 * 32512) >> 15;
            a2 = Math.Min(Math.Max(wd3, -12288), 12288);

            // Block 4, UPPOL1
            wd1 = NegateIf(192, ~sameSign);
            wd2 = (a1 * 32640) >> 15;

            // |a1| stays below 27648 and a2 within 12288, so neither of these leaves 16 bits
            wd3 = 15360 - a2;
            a1 = Math.Min(Math.Max(wd1 + wd2, -wd3), wd3);

            // Block 4, UPZERO, DELAYA and FILTEZ
            int sz = Saturate(zeros.Next(d));

            // Block 4, FILTEP
            wd1 = (a1 * Saturate(r0 + r0)) >> 15;
            wd2 = (a2 * Saturate(band.r1 + band.r1)) >> 15;
            int sp = Saturate(wd1 + wd2);

            // Block 4, DELAYA
            band.r2 = band.r1;
            band.r1 = r0;
            band.p2 = band.p1;
            band.p1 = p0;
            band.a1 = a1;
            band.a2 = a2;
            band.sp = sp;
            band.sz = sz;

            // Block 4, PREDIC
            band.s = Saturate(sp + sz);
        }

        /// <summary>
        /// The low band takes in its 4 bit code: INVQAL, LOGSCL, SCALEL and Block 4.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void AdaptLow<TZeros>(ref Poles low, ref TZeros zeros, int code) where TZeros : struct, IZeros
        {
            int d = (low.det * qm4[code]) >> 15;
            int nb = ((low.nb * 127) >> 7) + lowLogSteps[code];
            low.nb = nb < 0 ? 0 : nb > 18432 ? 18432 : nb;
            low.det = scales[(low.nb >> 6) + 64];
            Block4(ref low, ref zeros, d);
        }

        /// <summary>
        /// The high band takes in its 2 bit code: INVQAH, LOGSCH, SCALEH and Block 4. Gives the reconstructed
        /// signal, RECONS and LIMIT.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int AdaptHigh<TZeros>(ref Poles high, ref TZeros zeros, int code) where TZeros : struct, IZeros
        {
            int d = (high.det * qm2[code]) >> 15;
            int signal = Limit(d + high.s);
            int nb = ((high.nb * 127) >> 7) + highLogSteps[code];
            high.nb = nb < 0 ? 0 : nb > 22528 ? 22528 : nb;
            high.det = scales[high.nb >> 6];
            Block4(ref high, ref zeros, d);
            return signal;
        }

        /// <summary>
        /// The quadrature mirror filter over count pairs of samples, pair m being even[HISTORY + m] and
        /// odd[HISTORY + m]: sumEven[m] over the even taps, sumOdd[m] over the odd ones. The pairs before them
        /// come from the history, and the last ones go back to it.
        /// </summary>
        static void Qmf(int[] history, int[] even, int[] odd, int count, int[] sumEven, int[] sumOdd)
        {
            for (int i = 0; i < HISTORY; i++)
            {
                even[i] = history[2 * i + 2];
                odd[i] = history[2 * i + 3];
            }

            // Each lane is a pair of its own: the sums are over the window's even and odd samples, in step.
            int m = 0;
            if (Vector.IsHardwareAccelerated)
            {
                for (; m + Vector<int>.Count <= count; m += Vector<int>.Count)
                {
                    var a = Vector<int>.Zero;
                    var b = Vector<int>.Zero;
                    for (int k = 0; k <= HISTORY; k++)
                    {
                        a += Load(even, m + k) * qmf_coeffs[2 * k];
                        b += Load(odd, m + k) * qmf_coeffs[2 * k + 1];
                    }
                    a.CopyTo(sumEven, m);
                    b.CopyTo(sumOdd, m);
                }
            }
            for (; m < count; m++)
            {
                int a = 0;
                int b = 0;
                for (int k = 0; k <= HISTORY; k++)
                {
                    a += even[m + k] * qmf_coeffs[2 * k];
                    b += odd[m + k] * qmf_coeffs[2 * k + 1];
                }
                sumEven[m] = a;
                sumOdd[m] = b;
            }

            for (int i = 0; i <= HISTORY; i++)
            {
                history[2 * i] = even[count - 1 + i];
                history[2 * i + 1] = odd[count - 1 + i];
            }
        }

        /// <summary>
        /// The lanes from values[index] on; the caller keeps them within the array.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector<int> Load(int[] values, int index)
        {
#if NET8_0_OR_GREATER
            return Vector.LoadUnsafe(ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(values), (nuint)index);
#else
            return new Vector<int>(values, index);
#endif
        }

        /// <summary>
        /// The transmit QMF's low and high band signals, in place of its sums over the even and odd taps.
        /// </summary>
        static void BandSignals(int[] sumEven, int[] sumOdd, int count)
        {
            int m = 0;
#if NET8_0_OR_GREATER
            if (Vector.IsHardwareAccelerated)
            {
                var top = new Vector<int>(16383);
                var bottom = new Vector<int>(-16384);
                for (; m + Vector<int>.Count <= count; m += Vector<int>.Count)
                {
                    var a = Load(sumEven, m);
                    var b = Load(sumOdd, m);
                    // the reference keeps 16 bits of the sums >> 14, and limits them to 15
                    var low = Vector.ShiftRightArithmetic(Vector.ShiftLeft(b + a, 2), 16);
                    var high = Vector.ShiftRightArithmetic(Vector.ShiftLeft(b - a, 2), 16);
                    Vector.Min(Vector.Max(low, bottom), top).CopyTo(sumEven, m);
                    Vector.Min(Vector.Max(high, bottom), top).CopyTo(sumOdd, m);
                }
            }
#endif
            for (; m < count; m++)
            {
                int a = sumEven[m];
                int b = sumOdd[m];
                sumEven[m] = Limit((short)((b + a) >> 14));
                sumOdd[m] = Limit((short)((b - a) >> 14));
            }
        }

        /// <summary>
        /// The receive QMF's two samples of each pair, saturated, from its sums over the odd and even taps.
        /// </summary>
        static void Samples(int[] sumEven, int[] sumOdd, int count, Span<short> samples)
        {
            int m = 0;
#if NET8_0_OR_GREATER
            if (VectorZeros.IsSupported)
            {
                ref int even = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(sumEven);
                ref int odd = ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(sumOdd);
                for (; m + 4 <= count; m += 4)
                {
                    var first = Vector128.ShiftRightArithmetic(Vector128.LoadUnsafe(ref odd, (nuint)m), 11);
                    var second = Vector128.ShiftRightArithmetic(Vector128.LoadUnsafe(ref even, (nuint)m), 11);
                    Vector128<short> pairs;
                    if (AdvSimd.Arm64.IsSupported)
                    {
                        var lower = AdvSimd.ExtractNarrowingSaturateLower(AdvSimd.Arm64.ZipLow(first, second));
                        pairs = AdvSimd.ExtractNarrowingSaturateUpper(lower, AdvSimd.Arm64.ZipHigh(first, second));
                    }
                    else
                    {
                        pairs = Sse2.PackSignedSaturate(Sse2.UnpackLow(first, second), Sse2.UnpackHigh(first, second));
                    }
                    pairs.CopyTo(samples.Slice(2 * m));
                }
            }
#endif
            for (; m < count; m++)
            {
                samples[2 * m] = (short)Saturate(sumOdd[m] >> 11);
                samples[2 * m + 1] = (short)Saturate(sumEven[m] >> 11);
            }
        }

        /// <summary>
        /// Decodes a buffer of G722
        /// </summary>
        /// <param name="state">Codec state</param>
        /// <param name="outputBuffer">Output buffer (to contain decompressed PCM samples)</param>
        /// <param name="inputG722Data"></param>
        /// <param name="inputLength">Number of bytes in input G722 data to decode</param>
        /// <returns>Number of samples written into output buffer</returns>
        public int Decode(G722CodecState state, short[] outputBuffer, byte[] inputG722Data, int inputLength)
            => Decode(state, outputBuffer, inputG722Data.AsSpan(0, inputLength));

        /// <summary>
        /// Decodes G722 into a buffer of the caller's: two samples for each byte at 64 kbit/s.
        /// </summary>
        /// <param name="state">Codec state</param>
        /// <param name="outputBuffer">Output buffer (to contain decompressed PCM samples)</param>
        /// <param name="inputG722Data">The G722 data to decode</param>
        /// <returns>Number of samples written into output buffer</returns>
        public int Decode(G722CodecState state, Span<short> outputBuffer, ReadOnlySpan<byte> inputG722Data)
        {
#if NET8_0_OR_GREATER
            if (VectorZeros.IsSupported)
            {
                return Decode<VectorZeros>(state, outputBuffer, inputG722Data);
            }
#endif
            return Decode<ScalarZeros>(state, outputBuffer, inputG722Data);
        }

        static int Decode<TZeros>(G722CodecState state, Span<short> outputBuffer, ReadOnlySpan<byte> inputG722Data) where TZeros : struct, IZeros
        {
            var low = new Poles(state.Band[0]);
            var high = new Poles(state.Band[1]);
            var lowZeros = default(TZeros);
            var highZeros = default(TZeros);
            lowZeros.Load(state.Band[0]);
            highZeros.Load(state.Band[1]);

            bool qmf = !state.ItuTestMode && !state.EncodeFrom8000Hz;
            bool packed = state.Packed;
            int bits = state.BitsPerSample;
            uint inBuffer = state.InBuffer;
            int inBits = state.InBits;
            int[] even = state.QmfEven;
            int[] odd = state.QmfOdd;
            int[] sumEven = state.Low;
            int[] sumOdd = state.High;
            int inputLength = inputG722Data.Length;
            int outlen = 0;
            int j = 0;

            // packed codes left whole in the buffer after the last byte are decoded too, not held back for the next call
            while (j < inputLength || (packed && inBits >= bits))
            {
                int count = 0;
                for (; count < CHUNK && (j < inputLength || (packed && inBits >= bits)); count++)
                {
                    int code;
                    if (packed)
                    {
                        // Unpack the code bits
                        if (inBits < bits)
                        {
                            inBuffer |= (uint)(inputG722Data[j++] << inBits);
                            inBits += 8;
                        }
                        code = (int)inBuffer & ((1 << bits) - 1);
                        inBuffer >>= bits;
                        inBits -= bits;
                    }
                    else
                    {
                        code = inputG722Data[j++];
                    }

                    int ilow;
                    int ihigh;
                    int dequantized;
                    switch (bits)
                    {
                        default:
                        case 8:
                            ilow = code & 0x3F;
                            ihigh = (code >> 6) & 0x03;
                            dequantized = qm6[ilow];
                            ilow >>= 2;
                            break;
                        case 7:
                            ilow = code & 0x1F;
                            ihigh = (code >> 5) & 0x03;
                            dequantized = qm5[ilow];
                            ilow >>= 1;
                            break;
                        case 6:
                            ilow = code & 0x0F;
                            ihigh = (code >> 4) & 0x03;
                            dequantized = qm4[ilow];
                            break;
                    }

                    // Block 5L, LOW BAND INVQBL, RECONS; Block 6L, LIMIT
                    int rlow = Limit(low.s + ((low.det * dequantized) >> 15));
                    AdaptLow(ref low, ref lowZeros, ilow);

                    if (state.EncodeFrom8000Hz)
                    {
                        outputBuffer[outlen++] = (short)(rlow << 1);
                        continue;
                    }

                    int rhigh = AdaptHigh(ref high, ref highZeros, ihigh);
                    if (qmf)
                    {
                        even[HISTORY + count] = rlow + rhigh;
                        odd[HISTORY + count] = rlow - rhigh;
                    }
                    else
                    {
                        outputBuffer[outlen++] = (short)(rlow << 1);
                        outputBuffer[outlen++] = (short)(rhigh << 1);
                    }
                }

                if (qmf && count > 0)
                {
                    // Apply the receive QMF
                    Qmf(state.QmfSignalHistory, even, odd, count, sumEven, sumOdd);
                    Samples(sumEven, sumOdd, count, outputBuffer.Slice(outlen, 2 * count));
                    outlen += 2 * count;
                }
            }

            state.InBuffer = inBuffer;
            state.InBits = inBits;
            low.Save(state.Band[0]);
            high.Save(state.Band[1]);
            lowZeros.Save(state.Band[0]);
            highZeros.Save(state.Band[1]);
            return outlen;
        }

        /// <summary>
        /// Encodes a buffer of G722
        /// </summary>
        /// <param name="state">Codec state</param>
        /// <param name="outputBuffer">Output buffer (to contain encoded G722)</param>
        /// <param name="inputBuffer">PCM 16 bit samples to encode</param>
        /// <param name="inputBufferCount">Number of samples in the input buffer to encode</param>
        /// <returns>Number of encoded bytes written into output buffer</returns>
        public int Encode(G722CodecState state, byte[] outputBuffer, short[] inputBuffer, int inputBufferCount)
        {
#if NET8_0_OR_GREATER
            if (VectorZeros.IsSupported)
            {
                return Encode<VectorZeros>(state, outputBuffer, inputBuffer, inputBufferCount);
            }
#endif
            return Encode<ScalarZeros>(state, outputBuffer, inputBuffer, inputBufferCount);
        }

        static int Encode<TZeros>(G722CodecState state, byte[] outputBuffer, short[] inputBuffer, int inputBufferCount) where TZeros : struct, IZeros
        {
            var low = new Poles(state.Band[0]);
            var high = new Poles(state.Band[1]);
            var lowZeros = default(TZeros);
            var highZeros = default(TZeros);
            lowZeros.Load(state.Band[0]);
            highZeros.Load(state.Band[1]);

            bool qmf = !state.ItuTestMode && !state.EncodeFrom8000Hz;
            bool packed = state.Packed;
            int bits = state.BitsPerSample;
            uint outBuffer = state.OutBuffer;
            int outBits = state.OutBits;
            int[] xlow = state.Low;
            int[] xhigh = state.High;
            int g722_bytes = 0;

            for (int j = 0; j < inputBufferCount;)
            {
                int count;
                if (qmf)
                {
                    // Apply the transmit QMF to the chunk's pairs first: it doesn't depend on the rest.
                    int[] even = state.QmfEven;
                    int[] odd = state.QmfOdd;
                    count = Math.Min(CHUNK, (inputBufferCount - j + 1) >> 1);
                    for (int m = 0; m < count; m++)
                    {
                        int sample1 = inputBuffer[j++];
                        //Duplicate the last sample - fix odd shorts issue
                        int sample2 = j < inputBufferCount ? inputBuffer[j++] : sample1;
                        even[HISTORY + m] = sample1;
                        odd[HISTORY + m] = sample2;
                    }
                    Qmf(state.QmfSignalHistory, even, odd, count, xlow, xhigh);
                    BandSignals(xlow, xhigh, count);
                }
                else
                {
                    count = Math.Min(CHUNK, inputBufferCount - j);
                    for (int m = 0; m < count; m++)
                    {
                        xlow[m] = xhigh[m] = inputBuffer[j++] >> 1;
                    }
                }

                for (int m = 0; m < count; m++)
                {
                    // Block 1L, SUBTRA
                    int el = Saturate(xlow[m] - low.s);

                    // Block 1L, QUANTL
                    int ilow = il[((el >> 31) & 32) + QuantizeLow(el ^ (el >> 31), low.det)];
                    AdaptLow(ref low, ref lowZeros, LowCode(el, low.det));

                    int code;
                    if (state.EncodeFrom8000Hz)
                    {
                        // Just leave the high bits as zero
                        code = (0xC0 | ilow) >> (8 - bits);
                    }
                    else
                    {
                        // Block 1H, SUBTRA
                        int eh = Saturate(xhigh[m] - high.s);

                        // Block 1H, QUANTH
                        int wd = eh ^ (eh >> 31);
                        int ihigh = (~(eh >> 31) & 2) | ((wd - ((564 * high.det) >> 12)) >> 31 & 1);

                        AdaptHigh(ref high, ref highZeros, ihigh);
                        code = ((ihigh << 6) | ilow) >> (8 - bits);
                    }

                    if (packed)
                    {
                        // Pack the code bits
                        outBuffer |= (uint)(code << outBits);
                        outBits += bits;
                        if (outBits >= 8)
                        {
                            outputBuffer[g722_bytes++] = (byte)(outBuffer & 0xFF);
                            outBits -= 8;
                            outBuffer >>= 8;
                        }
                    }
                    else
                    {
                        outputBuffer[g722_bytes++] = (byte)code;
                    }
                }
            }

            state.OutBuffer = outBuffer;
            state.OutBits = outBits;
            low.Save(state.Band[0]);
            high.Save(state.Band[1]);
            lowZeros.Save(state.Band[0]);
            highZeros.Save(state.Band[1]);
            return g722_bytes;
        }
    }

    /// <summary>
    /// Stores state to be used between calls to Encode or Decode
    /// </summary>
    public class G722CodecState
    {
        /// <summary>
        /// ITU Test Mode
        /// TRUE if the operating in the special ITU test mode, with the band split filters disabled.
        /// </summary>
        public bool ItuTestMode { get; set; }

        /// <summary>
        /// TRUE if the G.722 data is packed
        /// </summary>
        public bool Packed { get; private set; }

        /// <summary>
        /// 8kHz Sampling
        /// TRUE if encode from 8k samples/second
        /// </summary>
        public bool EncodeFrom8000Hz { get; private set; }

        /// <summary>
        /// Bits Per Sample
        /// 6 for 48000kbps, 7 for 56000kbps, or 8 for 64000kbps.
        /// </summary>
        public int BitsPerSample { get; private set; }

        /// <summary>
        /// Signal history for the QMF (x)
        /// </summary>
        public int[] QmfSignalHistory { get; private set; }

        /// <summary>
        /// Band
        /// </summary>
        public Band[] Band { get; private set; }

        /// <summary>
        /// In bit buffer
        /// </summary>
        public uint InBuffer { get; internal set; }

        /// <summary>
        /// Number of bits in InBuffer
        /// </summary>
        public int InBits { get; internal set; }

        /// <summary>
        /// Out bit buffer
        /// </summary>
        public uint OutBuffer { get; internal set; }

        /// <summary>
        /// Number of bits in OutBuffer
        /// </summary>
        public int OutBits { get; internal set; }

        // The QMF's window of a chunk, its even and its odd samples, and what a chunk of each band holds on its way.
        internal int[] QmfEven { get; } = new int[G722Codec.HISTORY + G722Codec.CHUNK];
        internal int[] QmfOdd { get; } = new int[G722Codec.HISTORY + G722Codec.CHUNK];
        internal int[] Low { get; } = new int[G722Codec.CHUNK];
        internal int[] High { get; } = new int[G722Codec.CHUNK];

        /// <summary>
        /// Creates a new instance of G722 Codec State for a 
        /// new encode or decode session
        /// </summary>
        /// <param name="rate">Bitrate (typically 64000)</param>
        /// <param name="options">Special options</param>
        public G722CodecState(int rate, G722Flags options)
        {
            this.Band = new Band[2] { new Band(), new Band() };
            this.QmfSignalHistory = new int[24];
            this.ItuTestMode = false;

            if (rate == 48000)
            {
                this.BitsPerSample = 6;
            }
            else if (rate == 56000)
            {
                this.BitsPerSample = 7;
            }
            else if (rate == 64000)
            {
                this.BitsPerSample = 8;
            }
            else
            {
                throw new ArgumentException("Invalid rate, should be 48000, 56000 or 64000");
            }

            if ((options & G722Flags.SampleRate8000) == G722Flags.SampleRate8000)
            {
                this.EncodeFrom8000Hz = true;
            }

            if (((options & G722Flags.Packed) == G722Flags.Packed) && this.BitsPerSample != 8)
            {
                this.Packed = true;
            }
            else
            {
                this.Packed = false;
            }

            this.Band[0].det = 32;
            this.Band[1].det = 8;
        }
    }

    /// <summary>
    /// Band data for G722 Codec
    /// </summary>
    public class Band
    {
        /// <summary>s</summary>
        public int s;
        /// <summary>sp</summary>
        public int sp;
        /// <summary>sz</summary>
        public int sz;
        /// <summary>r</summary>
        public int[] r = new int[3];
        /// <summary>a</summary>
        public int[] a = new int[3];
        /// <summary>ap</summary>
        public int[] ap = new int[3];
        /// <summary>p</summary>
        public int[] p = new int[3];
        /// <summary>d</summary>
        public int[] d = new int[7];
        /// <summary>b</summary>
        public int[] b = new int[7];
        /// <summary>bp</summary>
        public int[] bp = new int[7];
        /// <summary>sg</summary>
        public int[] sg = new int[7];
        /// <summary>nb</summary>
        public int nb;
        /// <summary>det</summary>
        public int det;
    }

    /// <summary>
    /// G722 Flags
    /// </summary>
    [Flags]
    public enum G722Flags
    {
        /// <summary>
        /// None
        /// </summary>
        None = 0,
        /// <summary>
        /// Using a G722 sample rate of 8000
        /// </summary>
        SampleRate8000 = 0x0001,
        /// <summary>
        /// Packed
        /// </summary>
        Packed = 0x0002
    }
}
