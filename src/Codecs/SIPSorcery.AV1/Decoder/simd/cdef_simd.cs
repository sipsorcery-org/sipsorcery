//-----------------------------------------------------------------------------
// Filename: cdef_simd.cs
//
// Description: SIMD forms of av1/common/cdef_block.c's 8-bit filters and direction search,
// and of cdef.c's widening copy.
//
// Exactness: every value the C holds in an int fits 16 bits (pixels, the
// 0x4000 that marks those outside the picture, and sums of 16ths of at most 15
// times the taps), so the filter is the C's in 16-bit lanes. The direction
// search is the one libaom's own SIMD does: partial sums of whole rows moved
// along by lanes, for four directions, and the same on the block turned a
// quarter for the other four.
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

using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using static SIPSorcery.AV1.simd;

namespace SIPSorcery.AV1;

internal static unsafe class cdef_simd
{
    // The stride of the filter's input, CDEF_BSTRIDE.
    private const int S = ((1 << MAX_SB_SIZE_LOG2) + 2 * CDEF_HBORDER + 7) & ~7;

    /// <summary>A row of 8, or two rows of 4.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Load128(uint16_t* p, bool wide) => wide ? Vector128.Load((short*)p)
        : Vector128.Create(Unsafe.ReadUnaligned<ulong>(p), Unsafe.ReadUnaligned<ulong>(p + S)).AsInt16();

    /// <summary>Two rows of 8, or four rows of 4.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Load256(uint16_t* p, bool wide) => wide ? Vector256.Create(Vector128.Load((short*)p), Vector128.Load((short*)(p + S)))
        : Vector256.Create(Load128(p, false), Load128(p + 2 * S, false));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Shr(Vector128<short> v, Vector128<short> n) => Sse2.IsSupported ? Sse2.ShiftRightLogical(v, n)
        : AdvSimd.IsSupported ? AdvSimd.ShiftLogical(v, -Vector128.Create(n.ToScalar()))
        : Vector128.ShiftRightLogical(v, n.ToScalar());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Shr(Vector256<short> v, Vector128<short> n) => Avx2.ShiftRightLogical(v, n);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Constrain(Vector128<short> d, Vector128<short> strength, Vector128<short> shift)
    {
        Vector128<short> a = Vector128.Abs(d);
        Vector128<short> m = Vector128.Min(a, Vector128.Max(strength - Shr(a, shift), Vector128<short>.Zero));
        Vector128<short> sign = Vector128.ShiftRightArithmetic(d, 15);
        return (m ^ sign) - sign;
    }

    /// <summary>The filtered pixels for a vector of them, in 16-bit lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Filter(uint16_t* p, bool wide, bool primary, bool secondary, int* po, int* s0, int* s1,
        Vector128<short> pri, Vector128<short> sec, Vector128<short> pshift, Vector128<short> sshift, Vector128<short> tap0, Vector128<short> tap1)
    {
        Vector128<short> x = Load128(p, wide), sum = Vector128<short>.Zero, max = x, min = x, large = Vector128.Create((short)CDEF_VERY_LARGE);
        bool clip = primary && secondary;
        for (int k = 0; k < 2; k++)
        {
            if (primary)
            {
                Vector128<short> a = Load128(p + po[k], wide), b = Load128(p - po[k], wide);
                sum += (k == 0 ? tap0 : tap1) * (Constrain(a - x, pri, pshift) + Constrain(b - x, pri, pshift));
                if (clip)
                {
                    min = Vector128.Min(min, Vector128.Min(a, b));
                    max = Vector128.Max(max, Vector128.Max(Vector128.AndNot(a, Vector128.Equals(a, large)), Vector128.AndNot(b, Vector128.Equals(b, large))));
                }
            }
            if (secondary)
            {
                Vector128<short> a = Load128(p + s0[k], wide), b = Load128(p - s0[k], wide), c = Load128(p + s1[k], wide), d = Load128(p - s1[k], wide);
                Vector128<short> t = Constrain(a - x, sec, sshift) + Constrain(b - x, sec, sshift) + Constrain(c - x, sec, sshift) + Constrain(d - x, sec, sshift);
                sum += k == 0 ? t + t : t;
                if (clip)
                {
                    min = Vector128.Min(min, Vector128.Min(Vector128.Min(a, b), Vector128.Min(c, d)));
                    max = Vector128.Max(max, Vector128.Max(Vector128.Max(Vector128.AndNot(a, Vector128.Equals(a, large)), Vector128.AndNot(b, Vector128.Equals(b, large))),
                        Vector128.Max(Vector128.AndNot(c, Vector128.Equals(c, large)), Vector128.AndNot(d, Vector128.Equals(d, large)))));
                }
            }
        }
        // x + ((8 + sum - (sum < 0)) >> 4)
        Vector128<short> y = x + Vector128.ShiftRightArithmetic(sum + Vector128.ShiftRightArithmetic(sum, 15) + Vector128.Create((short)8), 4);
        return clip ? Vector128.Min(Vector128.Max(y, min), max) : y;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Constrain(Vector256<short> d, Vector256<short> strength, Vector128<short> shift)
    {
        Vector256<short> a = Vector256.Abs(d);
        Vector256<short> m = Vector256.Min(a, Vector256.Max(strength - Shr(a, shift), Vector256<short>.Zero));
        Vector256<short> sign = Vector256.ShiftRightArithmetic(d, 15);
        return (m ^ sign) - sign;
    }

    /// <summary>The filtered pixels for a vector of them, in 16-bit lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Filter(uint16_t* p, bool wide, bool primary, bool secondary, int* po, int* s0, int* s1,
        Vector256<short> pri, Vector256<short> sec, Vector128<short> pshift, Vector128<short> sshift, Vector256<short> tap0, Vector256<short> tap1)
    {
        Vector256<short> x = Load256(p, wide), sum = Vector256<short>.Zero, max = x, min = x, large = Vector256.Create((short)CDEF_VERY_LARGE);
        bool clip = primary && secondary;
        for (int k = 0; k < 2; k++)
        {
            if (primary)
            {
                Vector256<short> a = Load256(p + po[k], wide), b = Load256(p - po[k], wide);
                sum += (k == 0 ? tap0 : tap1) * (Constrain(a - x, pri, pshift) + Constrain(b - x, pri, pshift));
                if (clip)
                {
                    min = Vector256.Min(min, Vector256.Min(a, b));
                    max = Vector256.Max(max, Vector256.Max(Vector256.AndNot(a, Vector256.Equals(a, large)), Vector256.AndNot(b, Vector256.Equals(b, large))));
                }
            }
            if (secondary)
            {
                Vector256<short> a = Load256(p + s0[k], wide), b = Load256(p - s0[k], wide), c = Load256(p + s1[k], wide), d = Load256(p - s1[k], wide);
                Vector256<short> t = Constrain(a - x, sec, sshift) + Constrain(b - x, sec, sshift) + Constrain(c - x, sec, sshift) + Constrain(d - x, sec, sshift);
                sum += k == 0 ? t + t : t;
                if (clip)
                {
                    min = Vector256.Min(min, Vector256.Min(Vector256.Min(a, b), Vector256.Min(c, d)));
                    max = Vector256.Max(max, Vector256.Max(Vector256.Max(Vector256.AndNot(a, Vector256.Equals(a, large)), Vector256.AndNot(b, Vector256.Equals(b, large))),
                        Vector256.Max(Vector256.AndNot(c, Vector256.Equals(c, large)), Vector256.AndNot(d, Vector256.Equals(d, large)))));
                }
            }
        }
        // x + ((8 + sum - (sum < 0)) >> 4)
        Vector256<short> y = x + Vector256.ShiftRightArithmetic(sum + Vector256.ShiftRightArithmetic(sum, 15) + Vector256.Create((short)8), 4);
        return clip ? Vector256.Min(Vector256.Max(y, min), max) : y;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Block(uint8_t* dst, nint dstride, uint16_t* p, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int w, int h, bool primary, bool secondary)
    {
        // A strength of 0 filters nothing, as constrain has it: min(|d|, 0) here too.
        Vector128<short> pshift = Vector128.CreateScalar((short)(pri_strength != 0 ? AOMMAX(0, pri_damping - get_msb((uint)pri_strength)) : 0));
        Vector128<short> sshift = Vector128.CreateScalar((short)(sec_strength != 0 ? AOMMAX(0, sec_damping - get_msb((uint)sec_strength)) : 0));
        int* po = (int*)&cdef_directions[dir], s0 = (int*)&cdef_directions[dir + 2], s1 = (int*)&cdef_directions[dir - 2];
        int* taps = (int*)&cdef_pri_taps[(pri_strength >> coeff_shift) & 1];
        bool wide = w == 8;
        int y = 0;
        if (Avx2.IsSupported)
        {
            Vector256<short> pri = Vector256.Create((short)pri_strength), sec = Vector256.Create((short)sec_strength);
            Vector256<short> tap0 = Vector256.Create((short)taps[0]), tap1 = Vector256.Create((short)taps[1]);
            for (; y < h; y += wide ? 2 : 4)
            {
                Vector256<short> v = Filter(p, wide, primary, secondary, po, s0, s1, pri, sec, pshift, sshift, tap0, tap1);
                Vector128<byte> b = PackUs(v.GetLower(), v.GetUpper());
                if (wide)
                {
                    Store8(dst, b);
                    Store8Hi(dst + dstride, b);
                    dst += 2 * dstride;
                    p += 2 * S;
                }
                else
                {
                    Vector128<uint> u = b.AsUInt32();
                    Unsafe.WriteUnaligned(dst, u.GetElement(0));
                    Unsafe.WriteUnaligned(dst + dstride, u.GetElement(1));
                    Unsafe.WriteUnaligned(dst + 2 * dstride, u.GetElement(2));
                    Unsafe.WriteUnaligned(dst + 3 * dstride, u.GetElement(3));
                    dst += 4 * dstride;
                    p += 4 * S;
                }
            }
            return;
        }
        {
            Vector128<short> pri = Vector128.Create((short)pri_strength), sec = Vector128.Create((short)sec_strength);
            Vector128<short> tap0 = Vector128.Create((short)taps[0]), tap1 = Vector128.Create((short)taps[1]);
            for (; y < h; y += wide ? 1 : 2)
            {
                Vector128<short> v = Filter(p, wide, primary, secondary, po, s0, s1, pri, sec, pshift, sshift, tap0, tap1);
                Vector128<byte> b = PackUs(v, v);
                if (wide)
                {
                    Store8(dst, b);
                }
                else
                {
                    Unsafe.WriteUnaligned(dst, b.AsUInt32().GetElement(0));
                    dst += dstride;
                    p += S;
                    Unsafe.WriteUnaligned(dst, b.AsUInt32().GetElement(1));
                }
                dst += dstride;
                p += S;
            }
        }
    }

    internal static void cdef_filter_8_0_simd(void* dst8, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
        if (!aom_simd || coeff_shift != 0)
        {
            cdef_filter_8_0_c(dst8, dstride, @in, pri_strength, sec_strength, dir, pri_damping, sec_damping, coeff_shift, block_width, block_height);
            return;
        }
        Block((uint8_t*)dst8, dstride, @in, pri_strength, sec_strength, dir, pri_damping, sec_damping, coeff_shift, block_width, block_height, true, true);
    }

    internal static void cdef_filter_8_1_simd(void* dst8, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
        if (!aom_simd || coeff_shift != 0)
        {
            cdef_filter_8_1_c(dst8, dstride, @in, pri_strength, sec_strength, dir, pri_damping, sec_damping, coeff_shift, block_width, block_height);
            return;
        }
        Block((uint8_t*)dst8, dstride, @in, pri_strength, sec_strength, dir, pri_damping, sec_damping, coeff_shift, block_width, block_height, true, false);
    }

    internal static void cdef_filter_8_2_simd(void* dst8, int dstride, uint16_t* @in, int pri_strength, int sec_strength, int dir, int pri_damping, int sec_damping, int coeff_shift, int block_width, int block_height)
    {
        if (!aom_simd || coeff_shift != 0)
        {
            cdef_filter_8_2_c(dst8, dstride, @in, pri_strength, sec_strength, dir, pri_damping, sec_damping, coeff_shift, block_width, block_height);
            return;
        }
        Block((uint8_t*)dst8, dstride, @in, pri_strength, sec_strength, dir, pri_damping, sec_damping, coeff_shift, block_width, block_height, false, true);
    }

    // ---- the direction search ----

    /// <summary>The square of each partial sum times its weight; b holds those of the lanes past the first 8.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Cost(Vector128<short> a, Vector128<short> b, Vector128<int> w0, Vector128<int> w1)
    {
        b = Ssse3.IsSupported ? Ssse3.Shuffle(b.AsByte(), Vector128.Create((byte)12, 13, 10, 11, 8, 9, 6, 7, 4, 5, 2, 3, 0, 1, 14, 15)).AsInt16()
            : Vector128.Shuffle(b, Vector128.Create((short)6, 5, 4, 3, 2, 1, 0, 7));
        Vector128<short> lo = ZipLow(a, b), hi = ZipHigh(a, b);
        return Vector128.Sum(MAdd(lo, lo) * w0 + MAdd(hi, hi) * w1);
    }

    /// <summary>The costs of directions 4 to 7 of the rows r0 to r7.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Costs(Vector128<short> r0, Vector128<short> r1, Vector128<short> r2, Vector128<short> r3,
        Vector128<short> r4, Vector128<short> r5, Vector128<short> r6, Vector128<short> r7, int* cost)
    {
        Vector128<short> a4 = LanesUp(r0, 7) + LanesUp(r1, 6) + LanesUp(r2, 5) + LanesUp(r3, 4) + LanesUp(r4, 3) + LanesUp(r5, 2) + LanesUp(r6, 1) + r7;
        Vector128<short> b4 = LanesDown(r0, 1) + LanesDown(r1, 2) + LanesDown(r2, 3) + LanesDown(r3, 4) + LanesDown(r4, 5) + LanesDown(r5, 6) + LanesDown(r6, 7);
        Vector128<short> s0 = r0 + r1, s1 = r2 + r3, s2 = r4 + r5, s3 = r6 + r7;
        Vector128<short> a5 = LanesUp(s0, 5) + LanesUp(s1, 4) + LanesUp(s2, 3) + LanesUp(s3, 2);
        Vector128<short> b5 = LanesDown(s0, 3) + LanesDown(s1, 4) + LanesDown(s2, 5) + LanesDown(s3, 6);
        Vector128<short> a7 = LanesUp(s0, 2) + LanesUp(s1, 3) + LanesUp(s2, 4) + LanesUp(s3, 5);
        Vector128<short> b7 = LanesDown(s0, 6) + LanesDown(s1, 5) + LanesDown(s2, 4) + LanesDown(s3, 3);
        Vector128<short> a6 = s0 + s1 + s2 + s3;
        cost[0] = Cost(a4, b4, Vector128.Create(840, 420, 280, 210), Vector128.Create(168, 140, 120, 105));
        Vector128<int> w0 = Vector128.Create(0, 0, 420, 210), w1 = Vector128.Create(140, 105, 105, 105);
        cost[1] = Cost(a5, b5, w0, w1);
        cost[2] = Vector128.Sum(MAdd(a6, a6)) * 105;
        cost[3] = Cost(a7, b7, w0, w1);
    }

    internal static int cdef_find_dir_simd(uint16_t* img, int stride, int32_t* var, int coeff_shift)
    {
        if (!aom_simd)
        {
            return cdef_find_dir_c(img, stride, var, coeff_shift);
        }
        short* p = (short*)img;
        Vector128<short> o = Vector128.Create((short)128);
        Vector128<short> r0 = Vector128.ShiftRightLogical(Vector128.Load(p), coeff_shift) - o;
        Vector128<short> r1 = Vector128.ShiftRightLogical(Vector128.Load(p + stride), coeff_shift) - o;
        Vector128<short> r2 = Vector128.ShiftRightLogical(Vector128.Load(p + 2 * stride), coeff_shift) - o;
        Vector128<short> r3 = Vector128.ShiftRightLogical(Vector128.Load(p + 3 * stride), coeff_shift) - o;
        Vector128<short> r4 = Vector128.ShiftRightLogical(Vector128.Load(p + 4 * stride), coeff_shift) - o;
        Vector128<short> r5 = Vector128.ShiftRightLogical(Vector128.Load(p + 5 * stride), coeff_shift) - o;
        Vector128<short> r6 = Vector128.ShiftRightLogical(Vector128.Load(p + 6 * stride), coeff_shift) - o;
        Vector128<short> r7 = Vector128.ShiftRightLogical(Vector128.Load(p + 7 * stride), coeff_shift) - o;
        int* cost = stackalloc int[8];
        Costs(r0, r1, r2, r3, r4, r5, r6, r7, cost + 4);
        Transpose8x8(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        Costs(r7, r6, r5, r4, r3, r2, r1, r0, cost);
        int best_cost = 0, best_dir = 0;
        for (int i = 0; i < 8; i++)
        {
            if (cost[i] > best_cost)
            {
                best_cost = cost[i];
                best_dir = i;
            }
        }
        *var = (best_cost - cost[(best_dir + 4) & 7]) >> 10;
        return best_dir;
    }

    internal static void cdef_find_dir_dual_simd(uint16_t* img1, uint16_t* img2, int stride, int32_t* var1, int32_t* var2, int coeff_shift, int* out1, int* out2)
    {
        *out1 = cdef_find_dir_simd(img1, stride, var1, coeff_shift);
        *out2 = cdef_find_dir_simd(img2, stride, var2, coeff_shift);
    }

    internal static void cdef_copy_rect8_8bit_to_16bit_simd(uint16_t* dst, int dstride, uint8_t* src, int sstride, int width, int height)
    {
        if (!aom_simd)
        {
            cdef_copy_rect8_8bit_to_16bit_c(dst, dstride, src, sstride, width, height);
            return;
        }
        for (int i = 0; i < height; i++)
        {
            int j = 0;
            for (; j + 16 <= width; j += 16)
            {
                Vector128<byte> v = Load16(src + j);
                Vector128.WidenLower(v).Store(dst + j);
                Vector128.WidenUpper(v).Store(dst + j + 8);
            }
            for (; j + 8 <= width; j += 8)
            {
                Vector128.WidenLower(Load8(src + j)).Store(dst + j);
            }
            for (; j < width; j++)
            {
                dst[j] = src[j];
            }
            dst += dstride;
            src += sstride;
        }
    }
}
