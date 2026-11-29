//-----------------------------------------------------------------------------
// Filename: txfm_simd.cs
//
// Description: SIMD forms of the 4x4 and 8x8 DCTs of vpx_dsp/fwd_txfm.c and
// vpx_dsp/inv_txfm.c: vpx_fdct4x4, vpx_fdct8x8, vpx_idct4x4_16_add,
// vpx_idct4x4_1_add, vpx_idct8x8_64_add, vpx_idct8x8_12_add and
// vpx_idct8x8_1_add, and vp9_fht4x4 and vp9_fht8x8 for DCT_DCT. Not a port:
// written afresh to give exactly what the C kernels give.
//
// Exactness, with tran_high_t int32_t and tran_low_t int16_t (no high bit depth):
// - The forward transforms work in 32-bit lanes as the C does, so their sums and
//   products wrap the same for any input, and their outputs are truncated to 16
//   bits where the C stores them to tran_low_t (between the passes and at the end).
// - The inverse transforms' C stores every step to int16_t, which 16-bit lanes'
//   wrapping sums give. Their products are pairs a * c1 + b * c2 of 16-bit values
//   and constants (pmaddwd), which are exact, and C's (a + b) * c is a * c + b * c.
//   ROUND_POWER_OF_TWO(x, n) of a 16-bit x is (x >> n) + ((x >> (n - 1)) & 1),
//   which can't overflow 16 bits as x + (1 << (n - 1)) can.
// - The passes go along 4 or 8 rows (or columns) at once, a lane each, with a
//   transpose between them, so each lane does what one of the C's loops does.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 29 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Runtime.Intrinsics;
using static SIPSorcery.VP9.simd;

namespace SIPSorcery.VP9;

internal static unsafe class txfm_simd
{
    // ---- helpers ----

    /// <summary>C's dct_const_round_shift (and fdct_round_shift): ROUND_POWER_OF_TWO(x, 14) in 32 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Round14(Vector128<int> x) => Vector128.ShiftRightArithmetic(x + Vector128.Create(1 << 13), 14);

    /// <summary>C's store of a 32-bit value to an int16_t, read back: the low 16 bits sign extended.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Trunc16(Vector128<int> x) => Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(x, 16), 16);

    /// <summary>The pmaddwd constant that gives a * c1 + b * c2 for interleaved pairs (a, b).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Pair(int c1, int c2) => Vector128.Create((int)(((uint)c2 << 16) | (ushort)c1)).AsInt16();

    /// <summary>
    /// dct_const_round_shift(a * c1 + b * c2) and dct_const_round_shift(a * d1 + b * d2), each
    /// truncated to 16 bits, lane by lane: <paramref name="k1"/> = Pair(c1, c2), <paramref name="k2"/> = Pair(d1, d2).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Rotate(Vector128<short> a, Vector128<short> b, Vector128<short> k1, Vector128<short> k2,
        out Vector128<short> r1, out Vector128<short> r2)
    {
        Vector128<short> lo = ZipLow(a, b), hi = ZipHigh(a, b);
        r1 = NarrowTrunc(Round14(MAdd(lo, k1)), Round14(MAdd(hi, k1)));
        r2 = NarrowTrunc(Round14(MAdd(lo, k2)), Round14(MAdd(hi, k2)));
    }

    /// <summary>ROUND_POWER_OF_TWO(x, n) of 16-bit lanes, without the 16-bit overflow of x + (1 &lt;&lt; (n - 1)).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> RoundShift(Vector128<short> x, int n) =>
        Vector128.ShiftRightArithmetic(x, n) + (Vector128.ShiftRightArithmetic(x, n - 1) & Vector128.Create((short)1));

    /// <summary>8 pixels at <paramref name="dest"/> plus <paramref name="r"/>, clipped (clip_pixel_add).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Add8(uint8_t* dest, Vector128<short> r)
    {
        Vector128<short> d = Lo16(Load8(dest)) + r;
        Store8(dest, PackUs(d, d));
    }

    // ---- forward transforms ----

    /// <summary>
    /// One pass of vpx_fdct8x8_c over 4 lanes (4 of its loop's iterations): <paramref name="x4"/>
    /// is the first pass, whose sums are multiplied by 4.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Fdct8(Vector128<int> a0, Vector128<int> a1, Vector128<int> a2, Vector128<int> a3,
        Vector128<int> a4, Vector128<int> a5, Vector128<int> a6, Vector128<int> a7, bool x4,
        out Vector128<int> o0, out Vector128<int> o1, out Vector128<int> o2, out Vector128<int> o3,
        out Vector128<int> o4, out Vector128<int> o5, out Vector128<int> o6, out Vector128<int> o7)
    {
        Vector128<int> s0 = a0 + a7, s1 = a1 + a6, s2 = a2 + a5, s3 = a3 + a4;
        Vector128<int> s4 = a3 - a4, s5 = a2 - a5, s6 = a1 - a6, s7 = a0 - a7;
        if (x4)
        {
            s0 = Vector128.ShiftLeft(s0, 2); s1 = Vector128.ShiftLeft(s1, 2);
            s2 = Vector128.ShiftLeft(s2, 2); s3 = Vector128.ShiftLeft(s3, 2);
            s4 = Vector128.ShiftLeft(s4, 2); s5 = Vector128.ShiftLeft(s5, 2);
            s6 = Vector128.ShiftLeft(s6, 2); s7 = Vector128.ShiftLeft(s7, 2);
        }
        Vector128<int> c4 = Vector128.Create((int)cospi_4_64), c8 = Vector128.Create((int)cospi_8_64);
        Vector128<int> c12 = Vector128.Create((int)cospi_12_64), c16 = Vector128.Create((int)cospi_16_64);
        Vector128<int> c20 = Vector128.Create((int)cospi_20_64), c24 = Vector128.Create((int)cospi_24_64);
        Vector128<int> c28 = Vector128.Create((int)cospi_28_64);

        // fdct4(step, step)
        Vector128<int> x0 = s0 + s3, x1 = s1 + s2, x2 = s1 - s2, x3 = s0 - s3;
        o0 = Round14((x0 + x1) * c16);
        o4 = Round14((x0 - x1) * c16);
        o2 = Round14(x2 * c24 + x3 * c8);
        o6 = Round14(x3 * c24 - x2 * c8);

        // Stage 2
        Vector128<int> t2 = Round14((s6 - s5) * c16), t3 = Round14((s6 + s5) * c16);

        // Stage 3
        x0 = s4 + t2;
        x1 = s4 - t2;
        x2 = s7 - t3;
        x3 = s7 + t3;

        // Stage 4
        o1 = Round14(x0 * c28 + x3 * c4);
        o5 = Round14(x1 * c12 + x2 * c20);
        o3 = Round14(x2 * c12 - x1 * c20);
        o7 = Round14(x3 * c28 - x0 * c4);
    }

    internal static void vpx_fdct8x8_simd(int16_t* input, tran_low_t* output, int stride)
    {
        if (!vpx_simd)
        {
            vpx_fdct8x8_c(input, output, stride);
            return;
        }

        // Columns: a lane a column, 0 to 3 in the low halves and 4 to 7 in the high ones.
        Vector128<short> r0 = Vector128.Load(input), r1 = Vector128.Load(input + stride);
        Vector128<short> r2 = Vector128.Load(input + 2 * stride), r3 = Vector128.Load(input + 3 * stride);
        Vector128<short> r4 = Vector128.Load(input + 4 * stride), r5 = Vector128.Load(input + 5 * stride);
        Vector128<short> r6 = Vector128.Load(input + 6 * stride), r7 = Vector128.Load(input + 7 * stride);
        Fdct8(Vector128.WidenLower(r0), Vector128.WidenLower(r1), Vector128.WidenLower(r2), Vector128.WidenLower(r3),
            Vector128.WidenLower(r4), Vector128.WidenLower(r5), Vector128.WidenLower(r6), Vector128.WidenLower(r7), true,
            out Vector128<int> l0, out Vector128<int> l1, out Vector128<int> l2, out Vector128<int> l3,
            out Vector128<int> l4, out Vector128<int> l5, out Vector128<int> l6, out Vector128<int> l7);
        Fdct8(Vector128.WidenUpper(r0), Vector128.WidenUpper(r1), Vector128.WidenUpper(r2), Vector128.WidenUpper(r3),
            Vector128.WidenUpper(r4), Vector128.WidenUpper(r5), Vector128.WidenUpper(r6), Vector128.WidenUpper(r7), true,
            out Vector128<int> h0, out Vector128<int> h1, out Vector128<int> h2, out Vector128<int> h3,
            out Vector128<int> h4, out Vector128<int> h5, out Vector128<int> h6, out Vector128<int> h7);

        // The intermediate buffer is tran_low_t, and its rows are the columns' outputs.
        r0 = NarrowTrunc(l0, h0); r1 = NarrowTrunc(l1, h1); r2 = NarrowTrunc(l2, h2); r3 = NarrowTrunc(l3, h3);
        r4 = NarrowTrunc(l4, h4); r5 = NarrowTrunc(l5, h5); r6 = NarrowTrunc(l6, h6); r7 = NarrowTrunc(l7, h7);
        Transpose8x8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);

        // Rows: a lane an intermediate column.
        Fdct8(Vector128.WidenLower(r0), Vector128.WidenLower(r1), Vector128.WidenLower(r2), Vector128.WidenLower(r3),
            Vector128.WidenLower(r4), Vector128.WidenLower(r5), Vector128.WidenLower(r6), Vector128.WidenLower(r7), false,
            out l0, out l1, out l2, out l3, out l4, out l5, out l6, out l7);
        Fdct8(Vector128.WidenUpper(r0), Vector128.WidenUpper(r1), Vector128.WidenUpper(r2), Vector128.WidenUpper(r3),
            Vector128.WidenUpper(r4), Vector128.WidenUpper(r5), Vector128.WidenUpper(r6), Vector128.WidenUpper(r7), false,
            out h0, out h1, out h2, out h3, out h4, out h5, out h6, out h7);
        r0 = NarrowTrunc(l0, h0); r1 = NarrowTrunc(l1, h1); r2 = NarrowTrunc(l2, h2); r3 = NarrowTrunc(l3, h3);
        r4 = NarrowTrunc(l4, h4); r5 = NarrowTrunc(l5, h5); r6 = NarrowTrunc(l6, h6); r7 = NarrowTrunc(l7, h7);
        Transpose8x8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);

        // output[] /= 2 of int16_t: toward zero.
        Half(r0).Store(output); Half(r1).Store(output + 8); Half(r2).Store(output + 16); Half(r3).Store(output + 24);
        Half(r4).Store(output + 32); Half(r5).Store(output + 40); Half(r6).Store(output + 48); Half(r7).Store(output + 56);
    }

    /// <summary>x / 2 rounded toward zero, as C's division.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Half(Vector128<short> x) =>
        Vector128.ShiftRightArithmetic(x - Vector128.ShiftRightArithmetic(x, 15), 1);

    /// <summary>One pass of vpx_fdct4x4_c over its 4 iterations, a lane each.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Fdct4(Vector128<int> a0, Vector128<int> a1, Vector128<int> a2, Vector128<int> a3,
        out Vector128<int> o0, out Vector128<int> o1, out Vector128<int> o2, out Vector128<int> o3)
    {
        Vector128<int> c8 = Vector128.Create((int)cospi_8_64), c16 = Vector128.Create((int)cospi_16_64);
        Vector128<int> c24 = Vector128.Create((int)cospi_24_64);
        Vector128<int> s0 = a0 + a3, s1 = a1 + a2, s2 = a1 - a2, s3 = a0 - a3;
        o0 = Round14((s0 + s1) * c16);
        o2 = Round14((s0 - s1) * c16);
        o1 = Round14(s2 * c24 + s3 * c8);
        o3 = Round14(s3 * c24 - s2 * c8);
    }

    internal static void vpx_fdct4x4_simd(int16_t* input, tran_low_t* output, int stride)
    {
        if (!vpx_simd)
        {
            vpx_fdct4x4_c(input, output, stride);
            return;
        }

        // Columns, a lane each, inputs times 16 and the first one plus 1 if it isn't 0.
        Vector128<int> r0 = Vector128.ShiftLeft(Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(input)).AsInt16()), 4);
        Vector128<int> r1 = Vector128.ShiftLeft(Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(input + stride)).AsInt16()), 4);
        Vector128<int> r2 = Vector128.ShiftLeft(Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(input + 2 * stride)).AsInt16()), 4);
        Vector128<int> r3 = Vector128.ShiftLeft(Vector128.WidenLower(Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(input + 3 * stride)).AsInt16()), 4);
        r0 += Vector128.CreateScalar(input[0] != 0 ? 1 : 0);
        Fdct4(r0, r1, r2, r3, out Vector128<int> o0, out Vector128<int> o1, out Vector128<int> o2, out Vector128<int> o3);

        // The intermediate buffer is tran_low_t, and its rows are the columns' outputs.
        o0 = Trunc16(o0); o1 = Trunc16(o1); o2 = Trunc16(o2); o3 = Trunc16(o3);
        Transpose4x4(ref o0, ref o1, ref o2, ref o3);

        // Rows.
        Fdct4(o0, o1, o2, o3, out r0, out r1, out r2, out r3);
        Transpose4x4(ref r0, ref r1, ref r2, ref r3);

        // (output + 1) >> 2 of the tran_low_t outputs.
        Vector128<int> one = Vector128.Create(1);
        r0 = Vector128.ShiftRightArithmetic(Trunc16(r0) + one, 2);
        r1 = Vector128.ShiftRightArithmetic(Trunc16(r1) + one, 2);
        r2 = Vector128.ShiftRightArithmetic(Trunc16(r2) + one, 2);
        r3 = Vector128.ShiftRightArithmetic(Trunc16(r3) + one, 2);
        NarrowTrunc(r0, r1).Store(output);
        NarrowTrunc(r2, r3).Store(output + 8);
    }

    // vp9_fht4x4_c and vp9_fht8x8_c (intra blocks' transforms) are vpx_fdct4x4_c and
    // vpx_fdct8x8_c for DCT_DCT, and the ADSTs otherwise, which stay C.

    internal static void vp9_fht4x4_simd(int16_t* input, tran_low_t* output, int stride, int tx_type)
    {
        if (vpx_simd && tx_type == DCT_DCT)
        {
            vpx_fdct4x4_simd(input, output, stride);
            return;
        }
        vp9_fht4x4_c(input, output, stride, tx_type);
    }

    internal static void vp9_fht8x8_simd(int16_t* input, tran_low_t* output, int stride, int tx_type)
    {
        if (vpx_simd && tx_type == DCT_DCT)
        {
            vpx_fdct8x8_simd(input, output, stride);
            return;
        }
        vp9_fht8x8_c(input, output, stride, tx_type);
    }

    // ---- inverse transforms ----

    /// <summary>idct8_c over 8 lanes (8 rows or columns) at once, in place.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Idct8(ref Vector128<short> i0, ref Vector128<short> i1, ref Vector128<short> i2, ref Vector128<short> i3,
        ref Vector128<short> i4, ref Vector128<short> i5, ref Vector128<short> i6, ref Vector128<short> i7)
    {
        int c4 = cospi_4_64, c8 = cospi_8_64, c12 = cospi_12_64, c16 = cospi_16_64;
        int c20 = cospi_20_64, c24 = cospi_24_64, c28 = cospi_28_64;

        // stage 1
        Vector128<short> a0 = i0, a2 = i4, a1 = i2, a3 = i6;
        Rotate(i1, i7, Pair(c28, -c4), Pair(c4, c28), out Vector128<short> a4, out Vector128<short> a7);
        Rotate(i5, i3, Pair(c12, -c20), Pair(c20, c12), out Vector128<short> a5, out Vector128<short> a6);

        // stage 2
        Rotate(a0, a2, Pair(c16, c16), Pair(c16, -c16), out Vector128<short> b0, out Vector128<short> b1);
        Rotate(a1, a3, Pair(c24, -c8), Pair(c8, c24), out Vector128<short> b2, out Vector128<short> b3);
        Vector128<short> b4 = a4 + a5, b5 = a4 - a5, b6 = a7 - a6, b7 = a6 + a7;

        // stage 3
        a0 = b0 + b3;
        a1 = b1 + b2;
        a2 = b1 - b2;
        a3 = b0 - b3;
        Rotate(b6, b5, Pair(c16, -c16), Pair(c16, c16), out a5, out a6);

        // stage 4
        i0 = a0 + b7;
        i1 = a1 + a6;
        i2 = a2 + a5;
        i3 = a3 + b4;
        i4 = a3 - b4;
        i5 = a2 - a5;
        i6 = a1 - a6;
        i7 = a0 - b7;
    }

    /// <summary>vpx_idct8x8_64_add_c, or vpx_idct8x8_12_add_c's when <paramref name="rows"/> is 4.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Idct8x8Add(tran_low_t* input, uint8_t* dest, int stride, int rows)
    {
        Vector128<short> r0 = Vector128.Load(input), r1 = Vector128.Load(input + 8);
        Vector128<short> r2 = Vector128.Load(input + 16), r3 = Vector128.Load(input + 24);
        Vector128<short> r4 = Vector128<short>.Zero, r5 = r4, r6 = r4, r7 = r4;
        if (rows == 8)
        {
            r4 = Vector128.Load(input + 32); r5 = Vector128.Load(input + 40);
            r6 = Vector128.Load(input + 48); r7 = Vector128.Load(input + 56);
        }

        // Rows (a lane each), then columns (a lane each), each rows' outputs transposed first.
        Transpose8x8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        Idct8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        Transpose8x8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        Idct8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);

        Add8(dest, RoundShift(r0, 5));
        Add8(dest + stride, RoundShift(r1, 5));
        Add8(dest + 2 * stride, RoundShift(r2, 5));
        Add8(dest + 3 * stride, RoundShift(r3, 5));
        Add8(dest + 4 * stride, RoundShift(r4, 5));
        Add8(dest + 5 * stride, RoundShift(r5, 5));
        Add8(dest + 6 * stride, RoundShift(r6, 5));
        Add8(dest + 7 * stride, RoundShift(r7, 5));
    }

    internal static void vpx_idct8x8_64_add_simd(tran_low_t* input, uint8_t* dest, int stride)
    {
        if (!vpx_simd)
        {
            vpx_idct8x8_64_add_c(input, dest, stride);
            return;
        }
        Idct8x8Add(input, dest, stride, 8);
    }

    internal static void vpx_idct8x8_12_add_simd(tran_low_t* input, uint8_t* dest, int stride)
    {
        if (!vpx_simd)
        {
            vpx_idct8x8_12_add_c(input, dest, stride);
            return;
        }
        // The C transforms only the first 4 rows and takes the others' outputs as 0, which
        // transforming rows of 0 gives.
        Idct8x8Add(input, dest, stride, 4);
    }

    internal static void vpx_idct8x8_1_add_simd(tran_low_t* input, uint8_t* dest, int stride)
    {
        if (!vpx_simd)
        {
            vpx_idct8x8_1_add_c(input, dest, stride);
            return;
        }
        tran_low_t @out = (tran_low_t)dct_const_round_shift((int16_t)input[0] * cospi_16_64);
        @out = (tran_low_t)dct_const_round_shift(@out * cospi_16_64);
        Vector128<short> a1 = Vector128.Create((short)ROUND_POWER_OF_TWO(@out, 5));
        for (int j = 0; j < 8; j += 2, dest += 2 * stride)
        {
            Vector128<byte> d = Load8x2(dest, dest + stride);
            Vector128<byte> s = PackUs(Lo16(d) + a1, Hi16(d) + a1);
            Store8(dest, s);
            Store8Hi(dest + stride, s);
        }
    }

    /// <summary>
    /// idct4_c over 4 lanes at once. <paramref name="x"/> holds inputs 0 and 1 (lanes 0 to 3 and 4
    /// to 7), <paramref name="y"/> inputs 2 and 3; on return <paramref name="x"/> holds outputs 0
    /// and 1, <paramref name="y"/> outputs 3 and 2.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Idct4(ref Vector128<short> x, ref Vector128<short> y)
    {
        int c8 = cospi_8_64, c16 = cospi_16_64, c24 = cospi_24_64;
        Vector128<short> lo = ZipLow(x, y), hi = ZipHigh(x, y);   // (in0, in2) pairs, (in1, in3) pairs
        Vector128<short> k = Pair(c16, c16);
        Vector128<int> s0 = Round14(MAdd(lo, k));
        k = Pair(c16, -c16);
        Vector128<int> s1 = Round14(MAdd(lo, k));
        k = Pair(c24, -c8);
        Vector128<int> s2 = Round14(MAdd(hi, k));
        k = Pair(c8, c24);
        Vector128<int> s3 = Round14(MAdd(hi, k));
        Vector128<short> e = NarrowTrunc(s0, s1), f = NarrowTrunc(s3, s2);
        x = e + f;
        y = e - f;
    }

    /// <summary>
    /// Transposes a 4x4 block of 16-bit values held two rows a vector (<paramref name="a"/> rows 0
    /// and 1, <paramref name="b"/> rows 2 and 3) to two columns a vector.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose4x4Pairs(ref Vector128<short> a, ref Vector128<short> b)
    {
        Vector128<short> u = ZipLow(a, b), v = ZipHigh(a, b);
        a = ZipLow(u, v);
        b = ZipHigh(u, v);
    }

    internal static void vpx_idct4x4_16_add_simd(tran_low_t* input, uint8_t* dest, int stride)
    {
        if (!vpx_simd)
        {
            vpx_idct4x4_16_add_c(input, dest, stride);
            return;
        }

        // Rows (a lane each), then columns (a lane each), each rows' outputs transposed first.
        Vector128<short> a = Vector128.Load(input), b = Vector128.Load(input + 8);
        Transpose4x4Pairs(ref a, ref b);
        Idct4(ref a, ref b);
        b = Vector128.Create(b.GetUpper(), b.GetLower());   // outputs 2 and 3
        Transpose4x4Pairs(ref a, ref b);
        Idct4(ref a, ref b);

        // a holds rows 0 and 1, b rows 3 and 2.
        Vector128<short> d = Lo16(Load4x2(dest, dest + stride)) + RoundShift(a, 4);
        Vector128<byte> s = PackUs(d, d);
        Store4(dest, s);
        Unsafe.WriteUnaligned(dest + stride, s.AsUInt32().GetElement(1));
        d = Lo16(Load4x2(dest + 3 * stride, dest + 2 * stride)) + RoundShift(b, 4);
        s = PackUs(d, d);
        Store4(dest + 3 * stride, s);
        Unsafe.WriteUnaligned(dest + 2 * stride, s.AsUInt32().GetElement(1));
    }

    internal static void vpx_idct4x4_1_add_simd(tran_low_t* input, uint8_t* dest, int stride)
    {
        if (!vpx_simd)
        {
            vpx_idct4x4_1_add_c(input, dest, stride);
            return;
        }
        tran_low_t @out = (tran_low_t)dct_const_round_shift((int16_t)input[0] * cospi_16_64);
        @out = (tran_low_t)dct_const_round_shift(@out * cospi_16_64);
        Vector128<short> a1 = Vector128.Create((short)ROUND_POWER_OF_TWO(@out, 4));
        Vector128<byte> d = Load4x4(dest, stride);
        Vector128<uint> s = PackUs(Lo16(d) + a1, Hi16(d) + a1).AsUInt32();
        Unsafe.WriteUnaligned(dest, s.GetElement(0));
        Unsafe.WriteUnaligned(dest + stride, s.GetElement(1));
        Unsafe.WriteUnaligned(dest + 2 * stride, s.GetElement(2));
        Unsafe.WriteUnaligned(dest + 3 * stride, s.GetElement(3));
    }
}
