//-----------------------------------------------------------------------------
// Filename: vpx_convolve_simd.cs
//
// Description: SIMD forms of vpx_dsp/vpx_convolve.c's 8-tap convolutions, the
// inter prediction of both the decoder and the encoder: vpx_convolve8 (2-D),
// _horiz and _vert, their _avg forms, vpx_convolve_copy and vpx_convolve_avg.
// Unscaled steps (x_step_q4 and y_step_q4 16) and widths 4, 8 and multiples of
// 16 take the vector code; anything else runs the C kernel.
//
// Exactness: C sums the 8 products in an int, adds 64, shifts right 7 and
// clips to 0..255. Here the sums are made in 16-bit lanes with wrapping
// multiplies and adds, started at 16384 + 64. For a filter whose positive taps
// sum to at most 192 and negative taps to at least -64 (every VP9 filter:
// sharp's 182 and -54 are the extremes), 16448 + sum lies in 2678..65408, so
// the 16 bits hold it exactly as an unsigned number; shifting that right 7 and
// taking 128 away gives C's rounded value (16384 is 128 * 128), and the
// saturating pack is C's clip. Each call checks its filter and runs the C
// kernel for one outside those bounds.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using static SIPSorcery.VP9.simd;

namespace SIPSorcery.VP9;

internal static unsafe class vpx_convolve_simd
{
    private const short BIAS = 16384 + 64;

    // ---- the rtcd entries ----

    internal static void vpx_convolve8_horiz_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
        short* f = (short*)&filter[x0_q4 & SUBPEL_MASK];
        if (!vpx_simd || x_step_q4 != 16 || !WidthFits(w) || !TapsFit(f))
        {
            vpx_convolve8_horiz_c(src, src_stride, dst, dst_stride, filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h);
            return;
        }
        Horiz(src + (x0_q4 >> SUBPEL_BITS), src_stride, dst, dst_stride, f, w, h, false);
    }

    internal static void vpx_convolve8_avg_horiz_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
        short* f = (short*)&filter[x0_q4 & SUBPEL_MASK];
        if (!vpx_simd || x_step_q4 != 16 || !WidthFits(w) || !TapsFit(f))
        {
            vpx_convolve8_avg_horiz_c(src, src_stride, dst, dst_stride, filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h);
            return;
        }
        Horiz(src + (x0_q4 >> SUBPEL_BITS), src_stride, dst, dst_stride, f, w, h, true);
    }

    internal static void vpx_convolve8_vert_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
        short* f = (short*)&filter[y0_q4 & SUBPEL_MASK];
        if (!vpx_simd || y_step_q4 != 16 || !WidthFits(w) || !TapsFit(f))
        {
            vpx_convolve8_vert_c(src, src_stride, dst, dst_stride, filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h);
            return;
        }
        Vert(src + (y0_q4 >> SUBPEL_BITS) * src_stride, src_stride, dst, dst_stride, f, w, h, false);
    }

    internal static void vpx_convolve8_avg_vert_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
        short* f = (short*)&filter[y0_q4 & SUBPEL_MASK];
        if (!vpx_simd || y_step_q4 != 16 || !WidthFits(w) || !TapsFit(f))
        {
            vpx_convolve8_avg_vert_c(src, src_stride, dst, dst_stride, filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h);
            return;
        }
        Vert(src + (y0_q4 >> SUBPEL_BITS) * src_stride, src_stride, dst, dst_stride, f, w, h, true);
    }

    internal static void vpx_convolve8_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
        if (!Fits2D(filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h))
        {
            vpx_convolve8_c(src, src_stride, dst, dst_stride, filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h);
            return;
        }
        Convolve2D(src, src_stride, dst, dst_stride, filter, x0_q4, y0_q4, w, h, false);
    }

    internal static void vpx_convolve8_avg_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
        if (!Fits2D(filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h))
        {
            vpx_convolve8_avg_c(src, src_stride, dst, dst_stride, filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h);
            return;
        }
        // C convolves into a 64x64 block and averages that into dst: the same as averaging
        // each clipped value as it is made.
        Convolve2D(src, src_stride, dst, dst_stride, filter, x0_q4, y0_q4, w, h, true);
    }

    internal static void vpx_convolve_copy_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
        if (!vpx_simd || !WidthFits(w))
        {
            vpx_convolve_copy_c(src, src_stride, dst, dst_stride, filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h);
            return;
        }
        CopyOrAvg(src, src_stride, dst, dst_stride, w, h, false);
    }

    internal static void vpx_convolve_avg_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h)
    {
        if (!vpx_simd || !WidthFits(w))
        {
            vpx_convolve_avg_c(src, src_stride, dst, dst_stride, filter, x0_q4, x_step_q4, y0_q4, y_step_q4, w, h);
            return;
        }
        CopyOrAvg(src, src_stride, dst, dst_stride, w, h, true);
    }

    // ---- checks ----

    private static bool WidthFits(int w) => w == 4 || w == 8 || (w > 0 && (w & 15) == 0);

    /// <summary>The filter's sums fit the 16-bit lanes (see the file header).</summary>
    private static bool TapsFit(short* f)
    {
        int pos = 0, neg = 0;
        for (int k = 0; k < SUBPEL_TAPS; k++)
        {
            if (f[k] > 0)
            {
                pos += f[k];
            }
            else
            {
                neg += f[k];
            }
        }
        return pos <= 192 && neg >= -64;
    }

    private static bool Fits2D(InterpKernel* filter, int x0_q4, int x_step_q4, int y0_q4, int y_step_q4, int w, int h) =>
        vpx_simd && x_step_q4 == 16 && y_step_q4 == 16 && (uint)x0_q4 < 16 && (uint)y0_q4 < 16 &&
        WidthFits(w) && w <= 64 && h > 0 && h <= 64 &&
        TapsFit((short*)&filter[x0_q4]) && TapsFit((short*)&filter[y0_q4]);

    // ---- the convolutions ----

    private static void Convolve2D(uint8_t* src, nint src_stride, uint8_t* dst, nint dst_stride, InterpKernel* filter, int x0_q4, int y0_q4, int w, int h, bool avg)
    {
        // As vpx_convolve8_c: the horizontal pass makes h + 7 rows from 3 above to 4 below,
        // into a 64 wide block, and the vertical pass filters those.
        uint8_t* temp = stackalloc uint8_t[64 * (64 + 7)];
        Horiz(src - src_stride * (SUBPEL_TAPS / 2 - 1), src_stride, temp, 64, (short*)&filter[x0_q4], w, h + SUBPEL_TAPS - 1, false);
        Vert(temp + 64 * (SUBPEL_TAPS / 2 - 1), 64, dst, dst_stride, (short*)&filter[y0_q4], w, h, avg);
    }

    /// <summary>16448 + sum to the rounded value, still to be clipped (see the file header).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Fin(Vector128<short> acc) =>
        Vector128.ShiftRightLogical(acc.AsUInt16(), FILTER_BITS).AsInt16() - Vector128.Create((short)128);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Fin(Vector256<short> acc) =>
        Vector256.ShiftRightLogical(acc.AsUInt16(), FILTER_BITS).AsInt16() - Vector256.Create((short)128);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Pack256(Vector256<short> v) => PackUs(v.GetLower(), v.GetUpper());

    private static void Horiz(uint8_t* src, nint src_stride, uint8_t* dst, nint dst_stride, short* f, int w, int h, bool avg)
    {
        src -= SUBPEL_TAPS / 2 - 1;
        if (w >= 16 && Avx2.IsSupported)
        {
            Vector256<short> k0 = Vector256.Create(f[0]), k1 = Vector256.Create(f[1]), k2 = Vector256.Create(f[2]), k3 = Vector256.Create(f[3]);
            Vector256<short> k4 = Vector256.Create(f[4]), k5 = Vector256.Create(f[5]), k6 = Vector256.Create(f[6]), k7 = Vector256.Create(f[7]);
            Vector256<short> bias = Vector256.Create(BIAS);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 16)
                {
                    uint8_t* s = src + x;
                    Vector256<short> a = bias + Avx2.ConvertToVector256Int16(s) * k0;
                    a += Avx2.ConvertToVector256Int16(s + 1) * k1;
                    a += Avx2.ConvertToVector256Int16(s + 2) * k2;
                    a += Avx2.ConvertToVector256Int16(s + 3) * k3;
                    a += Avx2.ConvertToVector256Int16(s + 4) * k4;
                    a += Avx2.ConvertToVector256Int16(s + 5) * k5;
                    a += Avx2.ConvertToVector256Int16(s + 6) * k6;
                    a += Avx2.ConvertToVector256Int16(s + 7) * k7;
                    Vector128<byte> r = Pack256(Fin(a));
                    if (avg)
                    {
                        r = Avg(r, Load16(dst + x));
                    }
                    Store16(dst + x, r);
                }
                src += src_stride;
                dst += dst_stride;
            }
            return;
        }

        Vector128<short> t0 = Vector128.Create(f[0]), t1 = Vector128.Create(f[1]), t2 = Vector128.Create(f[2]), t3 = Vector128.Create(f[3]);
        Vector128<short> t4 = Vector128.Create(f[4]), t5 = Vector128.Create(f[5]), t6 = Vector128.Create(f[6]), t7 = Vector128.Create(f[7]);
        Vector128<short> b = Vector128.Create(BIAS);
        if (w == 4)
        {
            int y = 0;
            for (; y + 1 < h; y += 2)
            {
                uint8_t* s0 = src, s1 = src + src_stride;
                Vector128<short> a = b + Lo16(Load4x2(s0, s1)) * t0;
                a += Lo16(Load4x2(s0 + 1, s1 + 1)) * t1;
                a += Lo16(Load4x2(s0 + 2, s1 + 2)) * t2;
                a += Lo16(Load4x2(s0 + 3, s1 + 3)) * t3;
                a += Lo16(Load4x2(s0 + 4, s1 + 4)) * t4;
                a += Lo16(Load4x2(s0 + 5, s1 + 5)) * t5;
                a += Lo16(Load4x2(s0 + 6, s1 + 6)) * t6;
                a += Lo16(Load4x2(s0 + 7, s1 + 7)) * t7;
                Vector128<byte> r = PackUs(Fin(a), Vector128<short>.Zero);
                if (avg)
                {
                    r = Avg(r, Load4x2(dst, dst + dst_stride));
                }
                Store4(dst, r);
                Unsafe.WriteUnaligned(dst + dst_stride, r.AsUInt32().GetElement(1));
                src += 2 * src_stride;
                dst += 2 * dst_stride;
            }
            if (y < h)
            {
                Vector128<short> a = b + Lo16(Load4(src)) * t0;
                a += Lo16(Load4(src + 1)) * t1;
                a += Lo16(Load4(src + 2)) * t2;
                a += Lo16(Load4(src + 3)) * t3;
                a += Lo16(Load4(src + 4)) * t4;
                a += Lo16(Load4(src + 5)) * t5;
                a += Lo16(Load4(src + 6)) * t6;
                a += Lo16(Load4(src + 7)) * t7;
                Vector128<byte> r = PackUs(Fin(a), Vector128<short>.Zero);
                if (avg)
                {
                    r = Avg(r, Load4(dst));
                }
                Store4(dst, r);
            }
            return;
        }
        if (w == 8)
        {
            for (int y = 0; y < h; y++)
            {
                Vector128<short> a = b + Lo16(Load8(src)) * t0;
                a += Lo16(Load8(src + 1)) * t1;
                a += Lo16(Load8(src + 2)) * t2;
                a += Lo16(Load8(src + 3)) * t3;
                a += Lo16(Load8(src + 4)) * t4;
                a += Lo16(Load8(src + 5)) * t5;
                a += Lo16(Load8(src + 6)) * t6;
                a += Lo16(Load8(src + 7)) * t7;
                Vector128<byte> r = PackUs(Fin(a), Vector128<short>.Zero);
                if (avg)
                {
                    r = Avg(r, Load8(dst));
                }
                Store8(dst, r);
                src += src_stride;
                dst += dst_stride;
            }
            return;
        }
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x += 16)
            {
                uint8_t* s = src + x;
                Vector128<byte> v = Load16(s);
                Vector128<short> lo = b + Lo16(v) * t0, hi = b + Hi16(v) * t0;
                v = Load16(s + 1); lo += Lo16(v) * t1; hi += Hi16(v) * t1;
                v = Load16(s + 2); lo += Lo16(v) * t2; hi += Hi16(v) * t2;
                v = Load16(s + 3); lo += Lo16(v) * t3; hi += Hi16(v) * t3;
                v = Load16(s + 4); lo += Lo16(v) * t4; hi += Hi16(v) * t4;
                v = Load16(s + 5); lo += Lo16(v) * t5; hi += Hi16(v) * t5;
                v = Load16(s + 6); lo += Lo16(v) * t6; hi += Hi16(v) * t6;
                v = Load16(s + 7); lo += Lo16(v) * t7; hi += Hi16(v) * t7;
                Vector128<byte> r = PackUs(Fin(lo), Fin(hi));
                if (avg)
                {
                    r = Avg(r, Load16(dst + x));
                }
                Store16(dst + x, r);
            }
            src += src_stride;
            dst += dst_stride;
        }
    }

    private static void Vert(uint8_t* src, nint src_stride, uint8_t* dst, nint dst_stride, short* f, int w, int h, bool avg)
    {
        src -= src_stride * (SUBPEL_TAPS / 2 - 1);
        nint s1 = src_stride, s2 = 2 * src_stride, s3 = 3 * src_stride, s4 = 4 * src_stride;
        nint s5 = 5 * src_stride, s6 = 6 * src_stride, s7 = 7 * src_stride;
        if (w >= 16 && Avx2.IsSupported)
        {
            Vector256<short> k0 = Vector256.Create(f[0]), k1 = Vector256.Create(f[1]), k2 = Vector256.Create(f[2]), k3 = Vector256.Create(f[3]);
            Vector256<short> k4 = Vector256.Create(f[4]), k5 = Vector256.Create(f[5]), k6 = Vector256.Create(f[6]), k7 = Vector256.Create(f[7]);
            Vector256<short> bias = Vector256.Create(BIAS);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 16)
                {
                    uint8_t* s = src + x;
                    Vector256<short> a = bias + Avx2.ConvertToVector256Int16(s) * k0;
                    a += Avx2.ConvertToVector256Int16(s + s1) * k1;
                    a += Avx2.ConvertToVector256Int16(s + s2) * k2;
                    a += Avx2.ConvertToVector256Int16(s + s3) * k3;
                    a += Avx2.ConvertToVector256Int16(s + s4) * k4;
                    a += Avx2.ConvertToVector256Int16(s + s5) * k5;
                    a += Avx2.ConvertToVector256Int16(s + s6) * k6;
                    a += Avx2.ConvertToVector256Int16(s + s7) * k7;
                    Vector128<byte> r = Pack256(Fin(a));
                    if (avg)
                    {
                        r = Avg(r, Load16(dst + x));
                    }
                    Store16(dst + x, r);
                }
                src += src_stride;
                dst += dst_stride;
            }
            return;
        }

        Vector128<short> t0 = Vector128.Create(f[0]), t1 = Vector128.Create(f[1]), t2 = Vector128.Create(f[2]), t3 = Vector128.Create(f[3]);
        Vector128<short> t4 = Vector128.Create(f[4]), t5 = Vector128.Create(f[5]), t6 = Vector128.Create(f[6]), t7 = Vector128.Create(f[7]);
        Vector128<short> b = Vector128.Create(BIAS);
        if (w == 4)
        {
            int y = 0;
            for (; y + 1 < h; y += 2)
            {
                // Two output rows: row y's taps in the low lanes, row y + 1's in the high.
                Vector128<short> a = b + Lo16(Load4x2(src, src + s1)) * t0;
                a += Lo16(Load4x2(src + s1, src + s2)) * t1;
                a += Lo16(Load4x2(src + s2, src + s3)) * t2;
                a += Lo16(Load4x2(src + s3, src + s4)) * t3;
                a += Lo16(Load4x2(src + s4, src + s5)) * t4;
                a += Lo16(Load4x2(src + s5, src + s6)) * t5;
                a += Lo16(Load4x2(src + s6, src + s7)) * t6;
                a += Lo16(Load4x2(src + s7, src + s7 + s1)) * t7;
                Vector128<byte> r = PackUs(Fin(a), Vector128<short>.Zero);
                if (avg)
                {
                    r = Avg(r, Load4x2(dst, dst + dst_stride));
                }
                Store4(dst, r);
                Unsafe.WriteUnaligned(dst + dst_stride, r.AsUInt32().GetElement(1));
                src += 2 * src_stride;
                dst += 2 * dst_stride;
            }
            if (y < h)
            {
                Vector128<short> a = b + Lo16(Load4(src)) * t0;
                a += Lo16(Load4(src + s1)) * t1;
                a += Lo16(Load4(src + s2)) * t2;
                a += Lo16(Load4(src + s3)) * t3;
                a += Lo16(Load4(src + s4)) * t4;
                a += Lo16(Load4(src + s5)) * t5;
                a += Lo16(Load4(src + s6)) * t6;
                a += Lo16(Load4(src + s7)) * t7;
                Vector128<byte> r = PackUs(Fin(a), Vector128<short>.Zero);
                if (avg)
                {
                    r = Avg(r, Load4(dst));
                }
                Store4(dst, r);
            }
            return;
        }
        if (w == 8)
        {
            for (int y = 0; y < h; y++)
            {
                Vector128<short> a = b + Lo16(Load8(src)) * t0;
                a += Lo16(Load8(src + s1)) * t1;
                a += Lo16(Load8(src + s2)) * t2;
                a += Lo16(Load8(src + s3)) * t3;
                a += Lo16(Load8(src + s4)) * t4;
                a += Lo16(Load8(src + s5)) * t5;
                a += Lo16(Load8(src + s6)) * t6;
                a += Lo16(Load8(src + s7)) * t7;
                Vector128<byte> r = PackUs(Fin(a), Vector128<short>.Zero);
                if (avg)
                {
                    r = Avg(r, Load8(dst));
                }
                Store8(dst, r);
                src += src_stride;
                dst += dst_stride;
            }
            return;
        }
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x += 16)
            {
                uint8_t* s = src + x;
                Vector128<byte> v = Load16(s);
                Vector128<short> lo = b + Lo16(v) * t0, hi = b + Hi16(v) * t0;
                v = Load16(s + s1); lo += Lo16(v) * t1; hi += Hi16(v) * t1;
                v = Load16(s + s2); lo += Lo16(v) * t2; hi += Hi16(v) * t2;
                v = Load16(s + s3); lo += Lo16(v) * t3; hi += Hi16(v) * t3;
                v = Load16(s + s4); lo += Lo16(v) * t4; hi += Hi16(v) * t4;
                v = Load16(s + s5); lo += Lo16(v) * t5; hi += Hi16(v) * t5;
                v = Load16(s + s6); lo += Lo16(v) * t6; hi += Hi16(v) * t6;
                v = Load16(s + s7); lo += Lo16(v) * t7; hi += Hi16(v) * t7;
                Vector128<byte> r = PackUs(Fin(lo), Fin(hi));
                if (avg)
                {
                    r = Avg(r, Load16(dst + x));
                }
                Store16(dst + x, r);
            }
            src += src_stride;
            dst += dst_stride;
        }
    }

    private static void CopyOrAvg(uint8_t* src, nint src_stride, uint8_t* dst, nint dst_stride, int w, int h, bool avg)
    {
        for (int y = 0; y < h; y++)
        {
            if (w == 4)
            {
                Vector128<byte> r = Load4(src);
                Store4(dst, avg ? Avg(r, Load4(dst)) : r);
            }
            else if (w == 8)
            {
                Vector128<byte> r = Load8(src);
                Store8(dst, avg ? Avg(r, Load8(dst)) : r);
            }
            else
            {
                for (int x = 0; x < w; x += 16)
                {
                    Vector128<byte> r = Load16(src + x);
                    Store16(dst + x, avg ? Avg(r, Load16(dst + x)) : r);
                }
            }
            src += src_stride;
            dst += dst_stride;
        }
    }
}
