//-----------------------------------------------------------------------------
// Filename: avg_simd.cs
//
// Description: SIMD forms of vpx_dsp/avg.c: the 8x8 and 4x4 averages, the 8x8
// min and max difference, the 8x8, 16x16 and 32x32 Hadamard transforms,
// vpx_satd, the integral projections vpx_int_pro_row and vpx_int_pro_col, and
// vpx_vector_var.
//
// Exactness: the Hadamards' butterflies are C's int16_t sums, which wrap the
// same in 16-bit lanes; their output is in C's order (libvpx's own SIMD
// Hadamards leave it transposed, which C's order of quantisation and costing
// would see). The 16x16 and 32x32 combining steps' halving and quartering is of
// sums that need 17 bits, so it is done in 32-bit lanes.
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
using static SIPSorcery.VP9.simd;

namespace SIPSorcery.VP9;

internal static unsafe class avg_simd
{
    internal static uint vpx_avg_8x8_simd(uint8_t* s, int p)
    {
        if (!vpx_simd)
        {
            return vpx_avg_8x8_c(s, p);
        }
        Vector128<uint> a = Vector128<uint>.Zero;
        for (int i = 0; i < 8; i += 2, s += 2 * p)
        {
            a = SadAdd(a, Load8x2(s, s + p), Vector128<byte>.Zero);
        }
        return (SadTotal(a) + 32) >> 6;
    }

    internal static uint vpx_avg_4x4_simd(uint8_t* s, int p)
    {
        if (!vpx_simd)
        {
            return vpx_avg_4x4_c(s, p);
        }
        return (SadTotal(SadAdd(Vector128<uint>.Zero, Load4x4(s, p), Vector128<byte>.Zero)) + 8) >> 4;
    }

    internal static void vpx_minmax_8x8_simd(uint8_t* s, int p, uint8_t* d, int dp, int* min, int* max)
    {
        if (!vpx_simd)
        {
            vpx_minmax_8x8_c(s, p, d, dp, min, max);
            return;
        }
        Vector128<byte> lo = Vector128<byte>.AllBitsSet, hi = Vector128<byte>.Zero;
        for (int i = 0; i < 8; i += 2, s += 2 * p, d += 2 * dp)
        {
            Vector128<byte> a = Load8x2(s, s + p), b = Load8x2(d, d + dp);
            Vector128<byte> diff = Vector128.Max(a, b) - Vector128.Min(a, b);
            lo = Vector128.Min(lo, diff);
            hi = Vector128.Max(hi, diff);
        }
        byte* t = stackalloc byte[32];
        lo.Store(t);
        hi.Store(t + 16);
        int mn = 255, mx = 0;
        for (int i = 0; i < 16; i++)
        {
            mn = t[i] < mn ? t[i] : mn;
            mx = t[16 + i] > mx ? t[16 + i] : mx;
        }
        *min = mn;
        *max = mx;
    }

    /// <summary>hadamard_col8 across 8 vectors: each lane is one column, in C's output order.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Col8(ref Vector128<short> r0, ref Vector128<short> r1, ref Vector128<short> r2, ref Vector128<short> r3,
        ref Vector128<short> r4, ref Vector128<short> r5, ref Vector128<short> r6, ref Vector128<short> r7)
    {
        Vector128<short> b0 = r0 + r1, b1 = r0 - r1, b2 = r2 + r3, b3 = r2 - r3;
        Vector128<short> b4 = r4 + r5, b5 = r4 - r5, b6 = r6 + r7, b7 = r6 - r7;
        Vector128<short> c0 = b0 + b2, c1 = b1 + b3, c2 = b0 - b2, c3 = b1 - b3;
        Vector128<short> c4 = b4 + b6, c5 = b5 + b7, c6 = b4 - b6, c7 = b5 - b7;
        r0 = c0 + c4;
        r7 = c1 + c5;
        r3 = c2 + c6;
        r4 = c3 + c7;
        r2 = c0 - c4;
        r6 = c1 - c5;
        r1 = c2 - c6;
        r5 = c3 - c7;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Hadamard8x8(int16_t* src_diff, nint src_stride, tran_low_t* coeff)
    {
        Vector128<short> r0 = Vector128.Load(src_diff), r1 = Vector128.Load(src_diff + src_stride);
        Vector128<short> r2 = Vector128.Load(src_diff + 2 * src_stride), r3 = Vector128.Load(src_diff + 3 * src_stride);
        Vector128<short> r4 = Vector128.Load(src_diff + 4 * src_stride), r5 = Vector128.Load(src_diff + 5 * src_stride);
        Vector128<short> r6 = Vector128.Load(src_diff + 6 * src_stride), r7 = Vector128.Load(src_diff + 7 * src_stride);
        // C's first pass: column c of src_diff to row c of buffer. Here vector j holds output j
        // of every column, so it is column j of buffer.
        Col8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        // The second pass runs down buffer's columns: transposed, vector k is row k of buffer.
        Transpose8x8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        Col8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        // C writes column idx's outputs to row idx of coeff.
        Transpose8x8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        r0.Store(coeff);
        r1.Store(coeff + 8);
        r2.Store(coeff + 16);
        r3.Store(coeff + 24);
        r4.Store(coeff + 32);
        r5.Store(coeff + 40);
        r6.Store(coeff + 48);
        r7.Store(coeff + 56);
    }

    internal static void vpx_hadamard_8x8_simd(int16_t* src_diff, ptrdiff_t src_stride, tran_low_t* coeff)
    {
        if (!vpx_simd)
        {
            vpx_hadamard_8x8_c(src_diff, src_stride, coeff);
            return;
        }
        Hadamard8x8(src_diff, src_stride, coeff);
    }

    /// <summary>(short)((a op b) >> shift) with a op b made in 32 bits, as C's int arithmetic.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> AddShift(Vector128<short> a, Vector128<short> b, int shift) =>
        NarrowTrunc(Vector128.ShiftRightArithmetic(Vector128.WidenLower(a) + Vector128.WidenLower(b), shift),
            Vector128.ShiftRightArithmetic(Vector128.WidenUpper(a) + Vector128.WidenUpper(b), shift));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> SubShift(Vector128<short> a, Vector128<short> b, int shift) =>
        NarrowTrunc(Vector128.ShiftRightArithmetic(Vector128.WidenLower(a) - Vector128.WidenLower(b), shift),
            Vector128.ShiftRightArithmetic(Vector128.WidenUpper(a) - Vector128.WidenUpper(b), shift));

    /// <summary>The 16x16 and 32x32 transforms' step combining the four quarters' coefficients.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Combine(tran_low_t* coeff, int quarter, int shift)
    {
        for (int i = 0; i < quarter; i += 8)
        {
            tran_low_t* c = coeff + i;
            Vector128<short> a0 = Vector128.Load(c), a1 = Vector128.Load(c + quarter);
            Vector128<short> a2 = Vector128.Load(c + 2 * quarter), a3 = Vector128.Load(c + 3 * quarter);
            Vector128<short> b0 = AddShift(a0, a1, shift), b1 = SubShift(a0, a1, shift);
            Vector128<short> b2 = AddShift(a2, a3, shift), b3 = SubShift(a2, a3, shift);
            (b0 + b2).Store(c);
            (b1 + b3).Store(c + quarter);
            (b0 - b2).Store(c + 2 * quarter);
            (b1 - b3).Store(c + 3 * quarter);
        }
    }

    internal static void vpx_hadamard_16x16_simd(int16_t* src_diff, ptrdiff_t src_stride, tran_low_t* coeff)
    {
        if (!vpx_simd)
        {
            vpx_hadamard_16x16_c(src_diff, src_stride, coeff);
            return;
        }
        Hadamard16x16(src_diff, src_stride, coeff);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Hadamard16x16(int16_t* src_diff, nint src_stride, tran_low_t* coeff)
    {
        for (int idx = 0; idx < 4; ++idx)
        {
            Hadamard8x8(src_diff + (idx >> 1) * 8 * src_stride + (idx & 0x01) * 8, src_stride, coeff + idx * 64);
        }
        Combine(coeff, 64, 1);
    }

    internal static void vpx_hadamard_32x32_simd(int16_t* src_diff, ptrdiff_t src_stride, tran_low_t* coeff)
    {
        if (!vpx_simd)
        {
            vpx_hadamard_32x32_c(src_diff, src_stride, coeff);
            return;
        }
        for (int idx = 0; idx < 4; ++idx)
        {
            Hadamard16x16(src_diff + (idx >> 1) * 16 * src_stride + (idx & 0x01) * 16, src_stride, coeff + idx * 256);
        }
        Combine(coeff, 256, 2);
    }

    internal static int vpx_satd_simd(tran_low_t* coeff, int length)
    {
        if (!vpx_simd || (length & 7) != 0)
        {
            return vpx_satd_c(coeff, length);
        }
        // |-32768| is 32768: the absolute values read as unsigned.
        Vector128<uint> acc = Vector128<uint>.Zero;
        for (int i = 0; i < length; i += 8)
        {
            Vector128<ushort> a = Vector128.Abs(Vector128.Load(coeff + i)).AsUInt16();
            acc += Vector128.WidenLower(a) + Vector128.WidenUpper(a);
        }
        return (int)Vector128.Sum(acc);
    }

    internal static void vpx_int_pro_row_simd(int16_t* hbuf, uint8_t* @ref, int ref_stride, int height)
    {
        int shift = height == 16 ? 3 : height == 32 ? 4 : height == 64 ? 5 : -1;
        if (!vpx_simd || shift < 0)
        {
            vpx_int_pro_row_c(hbuf, @ref, ref_stride, height);
            return;
        }
        // Sums of at most 64 bytes, 16320, fit 16 bits; dividing them by height / 2 is a shift.
        Vector128<ushort> lo = Vector128<ushort>.Zero, hi = Vector128<ushort>.Zero;
        for (int i = 0; i < height; ++i, @ref += ref_stride)
        {
            Vector128<byte> v = Load16(@ref);
            lo += Vector128.WidenLower(v);
            hi += Vector128.WidenUpper(v);
        }
        Vector128.ShiftRightLogical(lo, shift).AsInt16().Store(hbuf);
        Vector128.ShiftRightLogical(hi, shift).AsInt16().Store(hbuf + 8);
    }

    internal static int16_t vpx_int_pro_col_simd(uint8_t* @ref, int width)
    {
        if (!vpx_simd || (width & 15) != 0)
        {
            return vpx_int_pro_col_c(@ref, width);
        }
        Vector128<uint> a = Vector128<uint>.Zero;
        for (int idx = 0; idx < width; idx += 16)
        {
            a = SadAdd(a, Load16(@ref + idx), Vector128<byte>.Zero);
        }
        return (int16_t)SadTotal(a);
    }

    internal static int vpx_vector_var_simd(int16_t* @ref, int16_t* src, int bwl)
    {
        if (!vpx_simd || bwl < 1 || bwl > 4)
        {
            return vpx_vector_var_c(@ref, src, bwl);
        }
        // In 32-bit lanes, as C's ints (which the squares' sum may wrap, the same way here).
        int width = 4 << bwl;
        Vector128<int> mean = Vector128<int>.Zero, sse = Vector128<int>.Zero;
        for (int i = 0; i < width; i += 8)
        {
            Vector128<short> r = Vector128.Load(@ref + i), s = Vector128.Load(src + i);
            Vector128<int> dl = Vector128.WidenLower(r) - Vector128.WidenLower(s);
            Vector128<int> dh = Vector128.WidenUpper(r) - Vector128.WidenUpper(s);
            mean += dl + dh;
            sse += dl * dl + dh * dh;
        }
        int m = Vector128.Sum(mean);
        return Vector128.Sum(sse) - ((m * m) >> (bwl + 2));
    }
}
