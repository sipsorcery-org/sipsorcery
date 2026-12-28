//-----------------------------------------------------------------------------
// Filename: convolve_simd.cs
//
// Description: SIMD forms of av1/common/convolve.c's 8-bit motion compensation:
// single predictions (av1_convolve_x_sr, _y_sr, _2d_sr) and compound ones
// (av1_dist_wtd_convolve_*), and those from a reference of another size
// (av1_convolve_2d_scale).
//
// Exactness: AV1's 8 tap filters have even taps, so half of each, and sums of
// halves (at most 23,460 + 8,194, and the C's asserts), fit 16 bits. The C's
// roundings are then done as it does them, one bit less. A horizontal filter
// is done as a vertical one is, from whole vectors loaded one pixel apart, so
// both share a kernel. Taps that are zero at a filter's ends are left out.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 28 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

using static SIPSorcery.AV1.simd;

namespace SIPSorcery.AV1;

internal static unsafe class convolve_simd
{
    private const int ROUND_OFFSET = 6144;   // compound: (1 << 12) + (1 << 11), with round_1 7
    private const int IM_ROWS = MAX_SB_SIZE + SUBPEL_TAPS;

    /// <summary>
    /// The kernel's taps that are not zero, 2, 4, 6 or 8 of them about the middle, or 0 where the
    /// C is to run: the encoder's 12 tap filters, and odd taps, which halving would change.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Taps(InterpFilterParams* p, int16_t* f)
    {
        if (p->taps != SUBPEL_TAPS)
        {
            return 0;
        }
        ulong lo = Unsafe.ReadUnaligned<ulong>(f), hi = Unsafe.ReadUnaligned<ulong>(f + 4);
        if (((lo | hi) & 0x0001000100010001UL) != 0)
        {
            return 0;
        }
        // hi reversed, so that both have the outermost tap in the low 16 bits.
        ulong a = lo | BitOperations.RotateLeft(((hi & 0x0000FFFF0000FFFFUL) << 16) | ((hi >> 16) & 0x0000FFFF0000FFFFUL), 32);
        return (a & 0xFFFF) != 0 ? 8 : (a & 0xFFFF0000UL) != 0 ? 6 : (a & 0xFFFF00000000UL) != 0 ? 4 : 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Width(int w, int h) => w >= 2 && (w & (w - 1)) == 0 && w <= MAX_SB_SIZE && h <= MAX_SB_SIZE;

    // ---- one vector of filter sums ----

    /// <summary>Two taps, as the bytes pmaddubsw multiplies by.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Pair(int16_t* f, int k) => Vector128.Create((short)((byte)(f[k] >> 1) | (f[k + 1] >> 1 << 8)));

    /// <summary>Adds halved taps c times (s0, s1) for 16 pixels to the 16-bit sums lo and hi.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Mac(ref Vector128<short> lo, ref Vector128<short> hi, Vector128<byte> s0, Vector128<byte> s1, Vector128<short> c)
    {
        if (Ssse3.IsSupported)
        {
            lo += Ssse3.MultiplyAddAdjacent(Sse2.UnpackLow(s0, s1), c.AsSByte());
            hi += Ssse3.MultiplyAddAdjacent(Sse2.UnpackHigh(s0, s1), c.AsSByte());
            return;
        }
        Vector128<short> c0 = Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(c, 8), 8), c1 = Vector128.ShiftRightArithmetic(c, 8);
        lo += Lo16(s0) * c0 + Lo16(s1) * c1;
        hi += Hi16(s0) * c0 + Hi16(s1) * c1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Mac(ref Vector256<short> lo, ref Vector256<short> hi, Vector256<byte> s0, Vector256<byte> s1, Vector256<short> c)
    {
        lo += Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(s0, s1), c.AsSByte());
        hi += Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(s0, s1), c.AsSByte());
    }

    // How a vector's pixels are laid out: Wide is one row of 16 (32 with AVX2), Two is two rows of 8
    // (16 with AVX2), Four is four rows of 4 (V128 only).
    private const int WIDE = 0, TWO = 1, FOUR = 2;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Load(uint8_t* p, nint stride, int shape) =>
        shape == WIDE ? Load16(p) : shape == TWO ? Load8x2(p, p + stride) : Load4x4(p, stride);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<byte> Load256(uint8_t* p, nint stride, int shape) => shape == WIDE ? Vector256.Load(p) : Load16x2(p, p + stride);

    /// <summary>The halved filter's sums for a vector of pixels; tap k reads at p + k * step.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sum(uint8_t* p, nint stride, nint step, int shape, int taps, ref Kernel128 c, out Vector128<short> lo, out Vector128<short> hi)
    {
        lo = Vector128<short>.Zero;
        hi = Vector128<short>.Zero;
        Mac(ref lo, ref hi, Load(p, stride, shape), Load(p + step, stride, shape), c.c0);
        if (taps > 2)
        {
            Mac(ref lo, ref hi, Load(p + 2 * step, stride, shape), Load(p + 3 * step, stride, shape), c.c1);
        }
        if (taps > 4)
        {
            Mac(ref lo, ref hi, Load(p + 4 * step, stride, shape), Load(p + 5 * step, stride, shape), c.c2);
        }
        if (taps > 6)
        {
            Mac(ref lo, ref hi, Load(p + 6 * step, stride, shape), Load(p + 7 * step, stride, shape), c.c3);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sum(uint8_t* p, nint stride, nint step, int shape, int taps, ref Kernel256 c, out Vector256<short> lo, out Vector256<short> hi)
    {
        lo = Vector256<short>.Zero;
        hi = Vector256<short>.Zero;
        Mac(ref lo, ref hi, Load256(p, stride, shape), Load256(p + step, stride, shape), c.c0);
        if (taps > 2)
        {
            Mac(ref lo, ref hi, Load256(p + 2 * step, stride, shape), Load256(p + 3 * step, stride, shape), c.c1);
        }
        if (taps > 4)
        {
            Mac(ref lo, ref hi, Load256(p + 4 * step, stride, shape), Load256(p + 5 * step, stride, shape), c.c2);
        }
        if (taps > 6)
        {
            Mac(ref lo, ref hi, Load256(p + 6 * step, stride, shape), Load256(p + 7 * step, stride, shape), c.c3);
        }
    }

    private struct Kernel128
    {
        public Vector128<short> c0, c1, c2, c3;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Kernel128(int16_t* f, int taps)
        {
            f += (SUBPEL_TAPS - taps) / 2;
            c0 = Pair(f, 0);
            c1 = taps > 2 ? Pair(f, 2) : default;
            c2 = taps > 4 ? Pair(f, 4) : default;
            c3 = taps > 6 ? Pair(f, 6) : default;
        }
    }

    private struct Kernel256
    {
        public Vector256<short> c0, c1, c2, c3;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Kernel256(int16_t* f, int taps)
        {
            Kernel128 k = new Kernel128(f, taps);
            c0 = Vector256.Create(k.c0, k.c0);
            c1 = Vector256.Create(k.c1, k.c1);
            c2 = Vector256.Create(k.c2, k.c2);
            c3 = Vector256.Create(k.c3, k.c3);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> RoundShift(Vector128<short> v, Vector128<short> add, int bits) => Vector128.ShiftRightArithmetic(v + add, bits);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> RoundShift(Vector256<short> v, Vector256<short> add, int bits) => Vector256.ShiftRightArithmetic(v + add, bits);

    // ---- one direction, straight to pixels ----

    /// <summary>
    /// A filter along step, to bytes. Horizontally (two = true) C rounds twice, by 3 then 4;
    /// vertically once, by 7. The taps are halved, so by 2 then 4, and by 6.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter1D(uint8_t* src, nint src_stride, uint8_t* dst, nint dst_stride, int w, int h, int16_t* f, int taps, nint step, bool two)
    {
        src -= (taps / 2 - 1) * step;
        int y = 0;
        if (Avx2.IsSupported && w >= 16)
        {
            Kernel256 k = new Kernel256(f, taps);
            Vector256<short> r0 = Vector256.Create((short)(two ? 2 : 32)), r1 = Vector256.Create((short)8);
            if (w == 16)
            {
                for (; y + 2 <= h; y += 2)
                {
                    Vector256<byte> v = Pixels(src, src_stride, step, TWO, taps, ref k, r0, r1, two);
                    v.GetLower().Store(dst);
                    v.GetUpper().Store(dst + dst_stride);
                    src += 2 * src_stride;
                    dst += 2 * dst_stride;
                }
            }
            else
            {
                for (; y < h; y++)
                {
                    for (int x = 0; x < w; x += 32)
                    {
                        Pixels(src + x, src_stride, step, WIDE, taps, ref k, r0, r1, two).Store(dst + x);
                    }
                    src += src_stride;
                    dst += dst_stride;
                }
            }
            if (y == h)
            {
                return;
            }
        }
        {
            Kernel128 k = new Kernel128(f, taps);
            Vector128<short> r0 = Vector128.Create((short)(two ? 2 : 32)), r1 = Vector128.Create((short)8);
            if (w >= 16)
            {
                for (; y < h; y++)
                {
                    for (int x = 0; x < w; x += 16)
                    {
                        Pixels(src + x, src_stride, step, WIDE, taps, ref k, r0, r1, two).Store(dst + x);
                    }
                    src += src_stride;
                    dst += dst_stride;
                }
            }
            else if (w == 8)
            {
                for (; y < h; y += 2)
                {
                    bool last = y + 1 == h;
                    Vector128<byte> v = Pixels(src, last ? 0 : src_stride, step, TWO, taps, ref k, r0, r1, two);
                    Store8(dst, v);
                    if (!last)
                    {
                        Store8Hi(dst + dst_stride, v);
                    }
                    src += 2 * src_stride;
                    dst += 2 * dst_stride;
                }
            }
            else
            {
                for (; y < h; y += 4)
                {
                    int rows = AOMMIN(4, h - y);
                    Vector128<uint> v = (rows == 4 ? Pixels(src, src_stride, step, FOUR, taps, ref k, r0, r1, two)
                        : PixelsPart(src, src_stride, step, taps, ref k, r0, r1, two, rows)).AsUInt32();
                    for (int i = 0; i < rows; i++)
                    {
                        uint p = v.GetElement(i);
                        if (w == 4)
                        {
                            Unsafe.WriteUnaligned(dst, p);
                        }
                        else
                        {
                            Unsafe.WriteUnaligned(dst, (ushort)p);
                        }
                        dst += dst_stride;
                    }
                    src += 4 * src_stride;
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Pixels(uint8_t* p, nint stride, nint step, int shape, int taps, ref Kernel128 k, Vector128<short> r0, Vector128<short> r1, bool two)
    {
        Sum(p, stride, step, shape, taps, ref k, out Vector128<short> lo, out Vector128<short> hi);
        return two ? PackUs(RoundShift(RoundShift(lo, r0, 2), r1, 4), RoundShift(RoundShift(hi, r0, 2), r1, 4))
            : PackUs(RoundShift(lo, r0, 6), RoundShift(hi, r0, 6));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<byte> Pixels(uint8_t* p, nint stride, nint step, int shape, int taps, ref Kernel256 k, Vector256<short> r0, Vector256<short> r1, bool two)
    {
        Sum(p, stride, step, shape, taps, ref k, out Vector256<short> lo, out Vector256<short> hi);
        return two ? Avx2.PackUnsignedSaturate(RoundShift(RoundShift(lo, r0, 2), r1, 4), RoundShift(RoundShift(hi, r0, 2), r1, 4))
            : Avx2.PackUnsignedSaturate(RoundShift(lo, r0, 6), RoundShift(hi, r0, 6));
    }

    /// <summary>1 to 3 rows of 4: each on its own, not to read past the last.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Vector128<byte> PixelsPart(uint8_t* p, nint stride, nint step, int taps, ref Kernel128 k, Vector128<short> r0, Vector128<short> r1, bool two, int rows)
    {
        Vector128<uint> v = default;
        for (int i = 0; i < rows; i++)
        {
            v = v.WithElement(i, Pixels(p + i * stride, 0, step, FOUR, taps, ref k, r0, r1, two).AsUInt32().ToScalar());
        }
        return v.AsByte();
    }

    internal static void av1_convolve_x_sr_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, int subpel_x_qn, ConvolveParams* conv_params)
    {
        int16_t* f = av1_get_interp_filter_subpel_kernel(filter_params_x, subpel_x_qn & SUBPEL_MASK);
        int taps = aom_simd && Width(w, h) && conv_params->round_0 == ROUND0_BITS ? Taps(filter_params_x, f) : 0;
        switch (taps)
        {
            case 0: av1_convolve_x_sr_c(src, src_stride, dst, dst_stride, w, h, filter_params_x, subpel_x_qn, conv_params); break;
            case 2: Filter1D(src, src_stride, dst, dst_stride, w, h, f, 2, 1, true); break;
            case 4: Filter1D(src, src_stride, dst, dst_stride, w, h, f, 4, 1, true); break;
            case 6: Filter1D(src, src_stride, dst, dst_stride, w, h, f, 6, 1, true); break;
            default: Filter1D(src, src_stride, dst, dst_stride, w, h, f, 8, 1, true); break;
        }
    }

    internal static void av1_convolve_y_sr_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_y, int subpel_y_qn)
    {
        int16_t* f = av1_get_interp_filter_subpel_kernel(filter_params_y, subpel_y_qn & SUBPEL_MASK);
        int taps = aom_simd && Width(w, h) ? Taps(filter_params_y, f) : 0;
        switch (taps)
        {
            case 0: av1_convolve_y_sr_c(src, src_stride, dst, dst_stride, w, h, filter_params_y, subpel_y_qn); break;
            case 2: Filter1D(src, src_stride, dst, dst_stride, w, h, f, 2, src_stride, false); break;
            case 4: Filter1D(src, src_stride, dst, dst_stride, w, h, f, 4, src_stride, false); break;
            case 6: Filter1D(src, src_stride, dst, dst_stride, w, h, f, 6, src_stride, false); break;
            default: Filter1D(src, src_stride, dst, dst_stride, w, h, f, 8, src_stride, false); break;
        }
    }

    // ---- to 16 bits ----

    /// <summary>
    /// The halved filter's sums, (sum + add) >> 2, one int16 a pixel, rows w (at least 4) apart. The
    /// 2D filters' first pass (add 8194: C's 1 &lt;&lt; 14 and rounding, halved), and the whole of
    /// the one-way compound filters bar the offset.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void FilterTo16(uint8_t* src, nint src_stride, int16_t* dst, int w, int h, int16_t* f, int taps, nint step, short add, short offset)
    {
        src -= (taps / 2 - 1) * step;
        int y = 0;
        if (Avx2.IsSupported && w >= 16)
        {
            Kernel256 k = new Kernel256(f, taps);
            Vector256<short> r = Vector256.Create(add), o = Vector256.Create(offset);
            if (w == 16)
            {
                for (; y + 2 <= h; y += 2)
                {
                    Sum(src, src_stride, step, TWO, taps, ref k, out Vector256<short> lo, out Vector256<short> hi);
                    lo = RoundShift(lo, r, 2) + o;
                    hi = RoundShift(hi, r, 2) + o;
                    Avx2.Permute2x128(lo, hi, 0x20).Store(dst);
                    Avx2.Permute2x128(lo, hi, 0x31).Store(dst + 16);
                    src += 2 * src_stride;
                    dst += 32;
                }
            }
            else
            {
                for (; y < h; y++)
                {
                    for (int x = 0; x < w; x += 32)
                    {
                        Sum(src + x, src_stride, step, WIDE, taps, ref k, out Vector256<short> lo, out Vector256<short> hi);
                        lo = RoundShift(lo, r, 2) + o;
                        hi = RoundShift(hi, r, 2) + o;
                        Avx2.Permute2x128(lo, hi, 0x20).Store(dst + x);
                        Avx2.Permute2x128(lo, hi, 0x31).Store(dst + x + 16);
                    }
                    src += src_stride;
                    dst += w;
                }
            }
        }
        if (y < h)
        {
            Kernel128 k = new Kernel128(f, taps);
            Vector128<short> r = Vector128.Create(add), o = Vector128.Create(offset);
            for (; y < h; y++)
            {
                if (w >= 16)
                {
                    for (int x = 0; x < w; x += 16)
                    {
                        Sum(src + x, src_stride, step, WIDE, taps, ref k, out Vector128<short> lo, out Vector128<short> hi);
                        (RoundShift(lo, r, 2) + o).Store(dst + x);
                        (RoundShift(hi, r, 2) + o).Store(dst + x + 8);
                    }
                }
                else
                {
                    bool two = w == 8 && y + 1 < h, four = w == 4 && y + 3 < h;
                    if (four)
                    {
                        Sum(src, src_stride, step, FOUR, taps, ref k, out Vector128<short> lo, out Vector128<short> hi);
                        (RoundShift(lo, r, 2) + o).Store(dst);
                        (RoundShift(hi, r, 2) + o).Store(dst + 8);
                        y += 3;
                        src += 4 * src_stride;
                        dst += 16;
                        continue;
                    }
                    if (two)
                    {
                        Sum(src, src_stride, step, TWO, taps, ref k, out Vector128<short> lo, out Vector128<short> hi);
                        (RoundShift(lo, r, 2) + o).Store(dst);
                        (RoundShift(hi, r, 2) + o).Store(dst + 8);
                        y++;
                        src += 2 * src_stride;
                        dst += 16;
                        continue;
                    }
                    if (w == 8)
                    {
                        Sum(src, 0, step, TWO, taps, ref k, out Vector128<short> lo, out _);
                        (RoundShift(lo, r, 2) + o).Store(dst);
                    }
                    else
                    {
                        Sum(src, 0, step, FOUR, taps, ref k, out Vector128<short> lo, out _);
                        Unsafe.WriteUnaligned(dst, (RoundShift(lo, r, 2) + o).AsUInt64().ToScalar());
                    }
                }
                src += src_stride;
                dst += w;
            }
        }
    }

    private static void FilterTo16Any(uint8_t* src, nint src_stride, int16_t* dst, int w, int h, int16_t* f, int taps, nint step, short add, short offset)
    {
        switch (taps)
        {
            case 2: FilterTo16(src, src_stride, dst, w, h, f, 2, step, add, offset); break;
            case 4: FilterTo16(src, src_stride, dst, w, h, f, 4, step, add, offset); break;
            case 6: FilterTo16(src, src_stride, dst, w, h, f, 6, step, add, offset); break;
            default: FilterTo16(src, src_stride, dst, w, h, f, 8, step, add, offset); break;
        }
    }

    // ---- the second pass, down 16-bit rows ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Down(int16_t* p, nint s, int taps, ref Kernel256 c, Vector256<int> add, int shift)
    {
        Vector256<short> a = Vector256.Load(p), b = Vector256.Load(p + s);
        Vector256<int> lo = Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a, b), c.c0), hi = Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a, b), c.c0);
        if (taps > 2)
        {
            a = Vector256.Load(p + 2 * s); b = Vector256.Load(p + 3 * s);
            lo += Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a, b), c.c1); hi += Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a, b), c.c1);
        }
        if (taps > 4)
        {
            a = Vector256.Load(p + 4 * s); b = Vector256.Load(p + 5 * s);
            lo += Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a, b), c.c2); hi += Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a, b), c.c2);
        }
        if (taps > 6)
        {
            a = Vector256.Load(p + 6 * s); b = Vector256.Load(p + 7 * s);
            lo += Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a, b), c.c3); hi += Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a, b), c.c3);
        }
        return Avx2.PackSignedSaturate(Vector256.ShiftRightArithmetic(lo + add, shift), Vector256.ShiftRightArithmetic(hi + add, shift));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Down(int16_t* p, nint s, int taps, ref Kernel128 c, Vector128<int> add, int shift)
    {
        Vector128<short> a = Vector128.Load(p), b = Vector128.Load(p + s);
        Vector128<int> lo = MAdd(ZipLow(a, b), c.c0), hi = MAdd(ZipHigh(a, b), c.c0);
        if (taps > 2)
        {
            a = Vector128.Load(p + 2 * s); b = Vector128.Load(p + 3 * s);
            lo += MAdd(ZipLow(a, b), c.c1); hi += MAdd(ZipHigh(a, b), c.c1);
        }
        if (taps > 4)
        {
            a = Vector128.Load(p + 4 * s); b = Vector128.Load(p + 5 * s);
            lo += MAdd(ZipLow(a, b), c.c2); hi += MAdd(ZipHigh(a, b), c.c2);
        }
        if (taps > 6)
        {
            a = Vector128.Load(p + 6 * s); b = Vector128.Load(p + 7 * s);
            lo += MAdd(ZipLow(a, b), c.c3); hi += MAdd(ZipHigh(a, b), c.c3);
        }
        return PackS(Vector128.ShiftRightArithmetic(lo + add, shift), Vector128.ShiftRightArithmetic(hi + add, shift));
    }

    /// <summary>The kernel's taps in 16-bit lanes, not halved, for Down.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Kernel128 Whole(int16_t* f, int taps)
    {
        f += (SUBPEL_TAPS - taps) / 2;
        Kernel128 k = default;
        k.c0 = Vector128.Create(Unsafe.ReadUnaligned<int>(f)).AsInt16();
        k.c1 = taps > 2 ? Vector128.Create(Unsafe.ReadUnaligned<int>(f + 2)).AsInt16() : default;
        k.c2 = taps > 4 ? Vector128.Create(Unsafe.ReadUnaligned<int>(f + 4)).AsInt16() : default;
        k.c3 = taps > 6 ? Vector128.Create(Unsafe.ReadUnaligned<int>(f + 6)).AsInt16() : default;
        return k;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Kernel256 Whole256(int16_t* f, int taps)
    {
        Kernel128 k = Whole(f, taps);
        Kernel256 r = default;
        r.c0 = Vector256.Create(k.c0, k.c0);
        r.c1 = Vector256.Create(k.c1, k.c1);
        r.c2 = Vector256.Create(k.c2, k.c2);
        r.c3 = Vector256.Create(k.c3, k.c3);
        return r;
    }

    // The first pass left (value + 2048), which the taps' sum of 128 makes 1 << 18. C adds 1 << 19,
    // rounds by 11 and takes off (1 << 8) + (1 << 7), so altogether adds 1024 - (1 << 18) first.
    private const int SR_ADD = 1024 - (1 << 18);

    /// <summary>The second pass of a single prediction, to pixels. The rows are w (at least 4) apart.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DownToPixels(int16_t* im, uint8_t* dst, nint dst_stride, int w, int h, int16_t* f, int taps)
    {
        nint s = AOMMAX(w, 4);
        if (Avx2.IsSupported && w >= 16)
        {
            Kernel256 k = Whole256(f, taps);
            Vector256<int> add = Vector256.Create(SR_ADD);
            for (int y = 0; y < h; y++)
            {
                if (w == 16)
                {
                    Vector256<short> v = Down(im, s, taps, ref k, add, 11);
                    Vector128.Store(PackUs(v.GetLower(), v.GetUpper()), dst);
                }
                else
                {
                    for (int x = 0; x < w; x += 32)
                    {
                        Vector256<byte> v = Avx2.PackUnsignedSaturate(Down(im + x, s, taps, ref k, add, 11), Down(im + x + 16, s, taps, ref k, add, 11));
                        Avx2.Permute4x64(v.AsInt64(), 0xD8).AsByte().Store(dst + x);
                    }
                }
                im += s;
                dst += dst_stride;
            }
            return;
        }
        {
            Kernel128 k = Whole(f, taps);
            Vector128<int> add = Vector128.Create(SR_ADD);
            for (int y = 0; y < h; y++)
            {
                if (w >= 16)
                {
                    for (int x = 0; x < w; x += 16)
                    {
                        PackUs(Down(im + x, s, taps, ref k, add, 11), Down(im + x + 8, s, taps, ref k, add, 11)).Store(dst + x);
                    }
                }
                else
                {
                    Vector128<short> v = Down(im, s, taps, ref k, add, 11);
                    Vector128<byte> p = PackUs(v, v);
                    if (w == 8)
                    {
                        Store8(dst, p);
                    }
                    else if (w == 4)
                    {
                        Store4(dst, p);
                    }
                    else
                    {
                        Unsafe.WriteUnaligned(dst, p.AsUInt16().ToScalar());
                    }
                }
                im += s;
                dst += dst_stride;
            }
        }
    }

    internal static void av1_convolve_2d_sr_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int subpel_y_qn, ConvolveParams* conv_params)
    {
        int16_t* fx = av1_get_interp_filter_subpel_kernel(filter_params_x, subpel_x_qn & SUBPEL_MASK);
        int16_t* fy = av1_get_interp_filter_subpel_kernel(filter_params_y, subpel_y_qn & SUBPEL_MASK);
        int tx = aom_simd && Width(w, h) && conv_params->round_0 == ROUND0_BITS && conv_params->round_1 == 11 ? Taps(filter_params_x, fx) : 0;
        int ty = tx != 0 ? Taps(filter_params_y, fy) : 0;
        if (ty == 0)
        {
            av1_convolve_2d_sr_c(src, src_stride, dst, dst_stride, w, h, filter_params_x, filter_params_y, subpel_x_qn, subpel_y_qn, conv_params);
            return;
        }
        // 16 to spare: Down reads 8 lanes of 4 wide rows.
        int16_t* im = stackalloc int16_t[IM_ROWS * MAX_SB_SIZE + 16];
        FilterTo16Any(src - (ty / 2 - 1) * src_stride, src_stride, im, AOMMAX(w, 4), h + ty - 1, fx, tx, 1, 8194, 0);
        switch (ty)
        {
            case 2: DownToPixels(im, dst, dst_stride, w, h, fy, 2); break;
            case 4: DownToPixels(im, dst, dst_stride, w, h, fy, 4); break;
            case 6: DownToPixels(im, dst, dst_stride, w, h, fy, 6); break;
            default: DownToPixels(im, dst, dst_stride, w, h, fy, 8); break;
        }
    }

    // ---- compound predictions ----

    // (sum + (1 << 19) + 64) >> 7, whose value fits 16 bits.
    private const int COMP_ADD = (1 << 19) + 64;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DownTo16(int16_t* im, int16_t* dst, int w, int h, int16_t* f, int taps)
    {
        nint s = w;
        if (Avx2.IsSupported && w >= 16)
        {
            Kernel256 k = Whole256(f, taps);
            Vector256<int> add = Vector256.Create(COMP_ADD);
            for (int i = 0; i < w * h; i += 16)
            {
                Down(im + i, s, taps, ref k, add, 7).Store(dst + i);
            }
            return;
        }
        {
            Kernel128 k = Whole(f, taps);
            Vector128<int> add = Vector128.Create(COMP_ADD);
            for (int i = 0; i < w * h; i += 8)
            {
                Down(im + i, s, taps, ref k, add, 7).Store(dst + i);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Compound(ConvolveParams* p, int w, int h) =>
        aom_simd && Width(w, h) && w >= 4 && (h & 1) == 0 && p->round_0 == ROUND0_BITS && p->round_1 == COMPOUND_ROUND1_BITS;

    /// <summary>
    /// A prediction's 16-bit values, w apart: kept in conv_params->dst, or averaged with those there,
    /// by halves or by distance weights, to pixels.
    /// </summary>
    private static void Finish(int16_t* res, uint8_t* dst, nint dst_stride, int w, int h, ConvolveParams* conv_params)
    {
        int16_t* dst16 = (int16_t*)conv_params->dst;
        nint stride16 = conv_params->dst_stride;
        if (conv_params->do_average == 0)
        {
            for (int y = 0; y < h; y++)
            {
                Unsafe.CopyBlockUnaligned(dst16, res, (uint)w * 2);
                dst16 += stride16;
                res += w;
            }
            return;
        }
        if (conv_params->use_dist_wtd_comp_avg != 0)
        {
            int weights = conv_params->fwd_offset | conv_params->bck_offset << 16;
            // (sum >> 4), - 6144, + 8, >> 4: the 6144 - 8 stays in 16 bits.
            for (int y = 0; y < h; y++)
            {
                if (Avx2.IsSupported && w >= 16)
                {
                    Vector256<short> c = Vector256.Create(weights).AsInt16(), o = Vector256.Create((short)(8 - ROUND_OFFSET));
                    for (int x = 0; x < w; x += 16)
                    {
                        Vector256<short> a = Vector256.Load(dst16 + x), b = Vector256.Load(res + x);
                        Vector256<short> t = Avx2.PackSignedSaturate(Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a, b), c), DIST_PRECISION_BITS),
                            Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a, b), c), DIST_PRECISION_BITS));
                        t = Vector256.ShiftRightArithmetic(t + o, 4);
                        PackUs(t.GetLower(), t.GetUpper()).Store(dst + x);
                    }
                }
                else
                {
                    Vector128<short> c = Vector128.Create(weights).AsInt16(), o = Vector128.Create((short)(8 - ROUND_OFFSET));
                    for (int x = 0; x < w; x += 8)
                    {
                        Vector128<short> a = w == 4 ? Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(dst16)).AsInt16() : Vector128.Load(dst16 + x);
                        Vector128<short> b = Vector128.Load(res + x);
                        Vector128<short> t = PackS(Vector128.ShiftRightArithmetic(MAdd(ZipLow(a, b), c), DIST_PRECISION_BITS),
                            Vector128.ShiftRightArithmetic(MAdd(ZipHigh(a, b), c), DIST_PRECISION_BITS));
                        t = Vector128.ShiftRightArithmetic(t + o, 4);
                        StoreRow(dst + x, PackUs(t, t), w);
                    }
                }
                dst16 += stride16;
                res += w;
                dst += dst_stride;
            }
            return;
        }
        for (int y = 0; y < h; y++)
        {
            // ((a + b) >> 1) - 6144 + 8 >> 4 = (a + b - 2 * (6144 - 8)) >> 5: floors of floors.
            if (Avx2.IsSupported && w >= 16)
            {
                Vector256<short> o = Vector256.Create((short)(2 * (8 - ROUND_OFFSET)));
                for (int x = 0; x < w; x += 16)
                {
                    Vector256<short> t = Vector256.ShiftRightArithmetic(Vector256.Load(dst16 + x) + Vector256.Load(res + x) + o, 5);
                    PackUs(t.GetLower(), t.GetUpper()).Store(dst + x);
                }
            }
            else
            {
                Vector128<short> o = Vector128.Create((short)(2 * (8 - ROUND_OFFSET)));
                for (int x = 0; x < w; x += 8)
                {
                    Vector128<short> a = w == 4 ? Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(dst16)).AsInt16() : Vector128.Load(dst16 + x);
                    Vector128<short> t = Vector128.ShiftRightArithmetic(a + Vector128.Load(res + x) + o, 5);
                    StoreRow(dst + x, PackUs(t, t), w);
                }
            }
            dst16 += stride16;
            res += w;
            dst += dst_stride;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRow(uint8_t* dst, Vector128<byte> v, int w)
    {
        if (w == 4)
        {
            Store4(dst, v);
        }
        else
        {
            Store8(dst, v);
        }
    }

    internal static void av1_dist_wtd_convolve_2d_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int subpel_y_qn, ConvolveParams* conv_params)
    {
        int16_t* fx = av1_get_interp_filter_subpel_kernel(filter_params_x, subpel_x_qn & SUBPEL_MASK);
        int16_t* fy = av1_get_interp_filter_subpel_kernel(filter_params_y, subpel_y_qn & SUBPEL_MASK);
        int tx = Compound(conv_params, w, h) ? Taps(filter_params_x, fx) : 0;
        int ty = tx != 0 ? Taps(filter_params_y, fy) : 0;
        if (ty == 0)
        {
            av1_dist_wtd_convolve_2d_c(src, src_stride, dst, dst_stride, w, h, filter_params_x, filter_params_y, subpel_x_qn, subpel_y_qn, conv_params);
            return;
        }
        int16_t* im = stackalloc int16_t[IM_ROWS * MAX_SB_SIZE + 16];
        int16_t* res = stackalloc int16_t[MAX_SB_SQUARE + 16];
        FilterTo16Any(src - (ty / 2 - 1) * src_stride, src_stride, im, w, h + ty - 1, fx, tx, 1, 8194, 0);
        switch (ty)
        {
            case 2: DownTo16(im, res, w, h, fy, 2); break;
            case 4: DownTo16(im, res, w, h, fy, 4); break;
            case 6: DownTo16(im, res, w, h, fy, 6); break;
            default: DownTo16(im, res, w, h, fy, 8); break;
        }
        Finish(res, dst, dst_stride, w, h, conv_params);
    }

    internal static void av1_dist_wtd_convolve_x_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, int subpel_x_qn, ConvolveParams* conv_params)
    {
        int16_t* f = av1_get_interp_filter_subpel_kernel(filter_params_x, subpel_x_qn & SUBPEL_MASK);
        int taps = Compound(conv_params, w, h) ? Taps(filter_params_x, f) : 0;
        if (taps == 0)
        {
            av1_dist_wtd_convolve_x_c(src, src_stride, dst, dst_stride, w, h, filter_params_x, subpel_x_qn, conv_params);
            return;
        }
        int16_t* res = stackalloc int16_t[MAX_SB_SQUARE + 16];
        FilterTo16Any(src, src_stride, res, w, h, f, taps, 1, 2, ROUND_OFFSET);
        Finish(res, dst, dst_stride, w, h, conv_params);
    }

    internal static void av1_dist_wtd_convolve_y_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_y, int subpel_y_qn, ConvolveParams* conv_params)
    {
        int16_t* f = av1_get_interp_filter_subpel_kernel(filter_params_y, subpel_y_qn & SUBPEL_MASK);
        int taps = Compound(conv_params, w, h) ? Taps(filter_params_y, f) : 0;
        if (taps == 0)
        {
            av1_dist_wtd_convolve_y_c(src, src_stride, dst, dst_stride, w, h, filter_params_y, subpel_y_qn, conv_params);
            return;
        }
        // (16 * sum + 64) >> 7 is (sum / 2 + 2) >> 2, as horizontally.
        int16_t* res = stackalloc int16_t[MAX_SB_SQUARE + 16];
        FilterTo16Any(src, src_stride, res, w, h, f, taps, src_stride, 2, ROUND_OFFSET);
        Finish(res, dst, dst_stride, w, h, conv_params);
    }

    internal static void av1_dist_wtd_convolve_2d_copy_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, ConvolveParams* conv_params)
    {
        if (!Compound(conv_params, w, h))
        {
            av1_dist_wtd_convolve_2d_copy_c(src, src_stride, dst, dst_stride, w, h, conv_params);
            return;
        }
        int16_t* res = stackalloc int16_t[MAX_SB_SQUARE + 16];
        Vector128<short> o = Vector128.Create((short)ROUND_OFFSET);
        int16_t* r = res;
        for (int y = 0; y < h; y++)
        {
            if (w >= 16)
            {
                for (int x = 0; x < w; x += 16)
                {
                    Vector128<byte> v = Load16(src + x);
                    (Vector128.ShiftLeft(Lo16(v), 4) + o).Store(r + x);
                    (Vector128.ShiftLeft(Hi16(v), 4) + o).Store(r + x + 8);
                }
            }
            else
            {
                (Vector128.ShiftLeft(Lo16(w == 8 ? Load8(src) : Load4(src)), 4) + o).Store(r);
            }
            src += src_stride;
            r += w;
        }
        Finish(res, dst, dst_stride, w, h, conv_params);
    }

    // ---- a reference of another size ----

    internal static void av1_convolve_2d_scale_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h, InterpFilterParams* filter_params_x, InterpFilterParams* filter_params_y, int subpel_x_qn, int x_step_qn, int subpel_y_qn, int y_step_qn, ConvolveParams* conv_params)
    {
        bool compound = conv_params->is_compound != 0;
        int im_h = (((h - 1) * y_step_qn + subpel_y_qn) >> SCALE_SUBPEL_BITS) + SUBPEL_TAPS;
        bool ok = aom_simd && w >= 4 && Width(w, h) && filter_params_x->taps == SUBPEL_TAPS && filter_params_y->taps == SUBPEL_TAPS
            && conv_params->round_0 == 3 && conv_params->round_1 == (compound ? 7 : 11) && im_h <= 2 * MAX_SB_SIZE + SUBPEL_TAPS;

        // Where each pixel of a row reads, and its halved taps as bytes.
        int* at = stackalloc int[MAX_SB_SIZE];
        ulong* taps = stackalloc ulong[MAX_SB_SIZE];
        for (int x = 0, q = subpel_x_qn; ok && x < w; x++, q += x_step_qn)
        {
            Vector128<short> f = Vector128.Load(av1_get_interp_filter_subpel_kernel(filter_params_x, (q & SCALE_SUBPEL_MASK) >> SCALE_EXTRA_BITS));
            ok = (f & Vector128<short>.One) == Vector128<short>.Zero;
            at[x] = (q >> SCALE_SUBPEL_BITS) - (SUBPEL_TAPS / 2 - 1);
            taps[x] = Vector128.Narrow(Vector128.ShiftRightArithmetic(f, 1), f).AsUInt64().ToScalar();
        }
        if (!ok)
        {
            av1_convolve_2d_scale_c(src, src_stride, dst, dst_stride, w, h, filter_params_x, filter_params_y, subpel_x_qn, x_step_qn, subpel_y_qn, y_step_qn, conv_params);
            return;
        }

        int16_t* im = stackalloc int16_t[(2 * MAX_SB_SIZE + SUBPEL_TAPS) * MAX_SB_SIZE + 8];
        uint8_t* s = src - (SUBPEL_TAPS / 2 - 1) * (nint)src_stride;
        Vector128<short> round = Vector128.Create((short)((1 << 13) + 2));
        for (int y = 0; y < im_h; y++)
        {
            for (int x = 0; x < w; x += 8)
            {
                Vector128<short> a = AddPairs(Two(s, at + x, taps + x), Two(s, at + x + 2, taps + x + 2));
                Vector128<short> b = w == 4 ? a : AddPairs(Two(s, at + x + 4, taps + x + 4), Two(s, at + x + 6, taps + x + 6));
                Vector128.ShiftRightArithmetic(AddPairs(a, b) + round, 2).Store(im + y * w + x);
            }
            s += src_stride;
        }

        int16_t* res = stackalloc int16_t[w * h + 8];
        int shift = conv_params->round_1;
        Vector128<int> add = Vector128.Create((1 << 19) + (1 << (shift - 1)) - (compound ? 0 : 384 << 11));
        for (int y = 0, q = subpel_y_qn; y < h; y++, q += y_step_qn)
        {
            int16_t* f = av1_get_interp_filter_subpel_kernel(filter_params_y, (q & SCALE_SUBPEL_MASK) >> SCALE_EXTRA_BITS);
            int16_t* p = im + (q >> SCALE_SUBPEL_BITS) * w;
            Vector128<short> f0 = Vector128.Create(Unsafe.ReadUnaligned<int>(f)).AsInt16(), f1 = Vector128.Create(Unsafe.ReadUnaligned<int>(f + 2)).AsInt16();
            Vector128<short> f2 = Vector128.Create(Unsafe.ReadUnaligned<int>(f + 4)).AsInt16(), f3 = Vector128.Create(Unsafe.ReadUnaligned<int>(f + 6)).AsInt16();
            for (int x = 0; x < w; x += 8)
            {
                Vector128<int> lo = add, hi = add;
                Rows(p + x, w, f0, ref lo, ref hi);
                Rows(p + x + 2 * w, w, f1, ref lo, ref hi);
                Rows(p + x + 4 * w, w, f2, ref lo, ref hi);
                Rows(p + x + 6 * w, w, f3, ref lo, ref hi);
                Vector128<short> v = PackS(Vector128.ShiftRightArithmetic(lo, shift), Vector128.ShiftRightArithmetic(hi, shift));
                if (compound)
                {
                    v.Store(res + y * w + x);
                }
                else
                {
                    StoreRow(dst + x, PackUs(v, v), w);
                }
            }
            dst += compound ? 0 : dst_stride;
        }
        if (compound)
        {
            Finish(res, dst, dst_stride, w, h, conv_params);
        }
    }

    /// <summary>Two pixels' 8 products each, neighbours added.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Two(uint8_t* s, int* at, ulong* taps) => MAddUs(Load8x2(s + at[0], s + at[1]), Vector128.Load(taps).AsSByte());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Rows(int16_t* p, int stride, Vector128<short> f, ref Vector128<int> lo, ref Vector128<int> hi)
    {
        Vector128<short> a = Vector128.Load(p), b = Vector128.Load(p + stride);
        lo += MAdd(ZipLow(a, b), f);
        hi += MAdd(ZipHigh(a, b), f);
    }
}
