//-----------------------------------------------------------------------------
// Filename: restoration_simd.cs
//
// Description: SIMD forms of loop restoration's two filters: the self-guided one
// (av1/common/restoration.c) and the Wiener one (av1/common/convolve.c), 8-bit.
//
// Exactness: the self-guided filter is the C's 32-bit arithmetic, with the sums
// over squares of pixels kept as sums of columns that slide down a row at a
// time. The C's comments say why its products fit 32 bits; for 8-bit pixels
// its clamp of p to 0 does nothing. The Wiener filter's sums are 32-bit too;
// its taps are symmetric, so pixels are added in pairs first.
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

using System;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using static SIPSorcery.AV1.simd;

namespace SIPSorcery.AV1;

internal static unsafe class restoration_simd
{
    // Values a row, for a unit's width and its borders, and a vector past them.
    private const int ROW = RESTORATION_PROC_UNIT_SIZE + 16;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Bytes32(uint8_t* p) => Vector128.WidenLower(Vector128.WidenLower(Load4(p))).AsInt32();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Wide32(uint8_t* p) => Avx2.ConvertToVector256Int32(Load8(p));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Bytes16(uint8_t* p) => Lo16(Load8(p));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Wide16(uint8_t* p) => Avx2.ConvertToVector256Int16(Load16(p));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Lookup128(Vector128<int> z) => Vector128.Create(av1_x_by_xplus1[z.GetElement(0)], av1_x_by_xplus1[z.GetElement(1)],
        av1_x_by_xplus1[z.GetElement(2)], av1_x_by_xplus1[z.GetElement(3)]);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Lookup256(Vector256<int> z) => Avx2.GatherVector256(av1_x_by_xplus1, z, 4);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Pixels128(Vector128<int> v)
    {
        Vector128<short> s = PackS(v, v);
        return PackUs(s, s);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Pixels256(Vector256<int> v)
    {
        Vector128<short> s = PackS(v.GetLower(), v.GetUpper());
        return PackUs(s, s);
    }

    // ---- Vector128 ----

    /// <summary>The sums of the pixels, and of their squares, of the 2r + 1 square around each of width + 2 pixels from p - 1; then A and B as the C has them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BoxRow128(int32_t* sums, int32_t* squares, int width, int r, uint s, int32_t* a, int32_t* b)
    {
        int n = (2 * r + 1) * (2 * r + 1);
        Vector128<int> vn = Vector128.Create(n), vs = Vector128.Create((int)s), half = Vector128.Create(1 << (SGRPROJ_MTABLE_BITS - 1)), most = Vector128.Create(255);
        Vector128<int> one = Vector128.Create(av1_one_by_x[n - 1]), top = Vector128.Create(SGRPROJ_SGR), round = Vector128.Create(1 << (SGRPROJ_RECIP_BITS - 1));
        // sums[0] is 2 pixels left of the row's first, the square's corner for r 2.
        for (int x = 0; x < width + 2; x += 4)
        {
            int32_t* q = squares + x + 1, t = sums + x + 1;
            Vector128<int> aa = Vector128.Load(q) + Vector128.Load(q + 1) + Vector128.Load(q + 2), bb = Vector128.Load(t) + Vector128.Load(t + 1) + Vector128.Load(t + 2);
            if (r == 2)
            {
                aa += Vector128.Load(q - 1) + Vector128.Load(q + 3);
                bb += Vector128.Load(t - 1) + Vector128.Load(t + 3);
            }
            Vector128<int> p = aa * vn - bb * bb;
            Vector128<int> z = Vector128.Min(Vector128.ShiftRightLogical(p * vs + half, SGRPROJ_MTABLE_BITS), most);
            Vector128<int> k = Lookup128(z);
            k.Store(a + x);
            Vector128.ShiftRightLogical((top - k) * bb * one + round, SGRPROJ_RECIP_BITS).Store(b + x);
        }
    }

    /// <summary>Row y's pixels added to, and row minus's taken from, the columns' sums.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Slide128(uint8_t* add, uint8_t* minus, int n, int32_t* sums, int32_t* squares)
    {
        for (int x = 0; x < n; x += 4)
        {
            Vector128<int> v = Bytes32(add + x), t = Vector128.Load(sums + x) + v, q = Vector128.Load(squares + x) + v * v;
            if (minus != null)
            {
                v = Bytes32(minus + x);
                t -= v;
                q -= v * v;
            }
            t.Store(sums + x);
            q.Store(squares + x);
        }
    }

    /// <summary>3 of a row in the weights side, middle, side.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Three(int32_t* p, Vector128<int> side, Vector128<int> middle) => (Vector128.Load(p) + Vector128.Load(p + 2)) * side + Vector128.Load(p + 1) * middle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter128(uint8_t* src, nint stride, int32_t* a, int32_t* b, int width, int height, int r, int32_t* dst, int dst_stride)
    {
        Vector128<int> w3 = Vector128.Create(3), w4 = Vector128.Create(4), w5 = Vector128.Create(5), w6 = Vector128.Create(6), r8 = Vector128.Create(128), r9 = Vector128.Create(256);
        for (int y = 0; y < height; y++)
        {
            // Row y's A and B are the second of those kept; with r 2 only every other row (the first, the third...) has them.
            int32_t* a0 = a + y * ROW, b0 = b + y * ROW;
            for (int x = 0; x < width; x += 4)
            {
                Vector128<int> px = Bytes32(src + x), v;
                if (r == 2 && (y & 1) != 0)
                {
                    v = Three(a0 + ROW + x, w5, w6) * px + Three(b0 + ROW + x, w5, w6);
                    v = Vector128.ShiftRightArithmetic(v + r8, 8);
                }
                else if (r == 2)
                {
                    v = (Three(a0 + x, w5, w6) + Three(a0 + 2 * ROW + x, w5, w6)) * px + Three(b0 + x, w5, w6) + Three(b0 + 2 * ROW + x, w5, w6);
                    v = Vector128.ShiftRightArithmetic(v + r9, 9);
                }
                else
                {
                    v = (Three(a0 + x, w3, w4) + Three(a0 + ROW + x, w4, w4) + Three(a0 + 2 * ROW + x, w3, w4)) * px
                        + Three(b0 + x, w3, w4) + Three(b0 + ROW + x, w4, w4) + Three(b0 + 2 * ROW + x, w3, w4);
                    v = Vector128.ShiftRightArithmetic(v + r9, 9);
                }
                v.Store(dst + x);
            }
            src += stride;
            dst += dst_stride;
        }
    }

    private static void SelfGuided128(uint8_t* src, nint stride, int width, int height, int r, uint s, int32_t* dst, int dst_stride)
    {
        int32_t* a = stackalloc int32_t[2 * ROW * (RESTORATION_PROC_UNIT_SIZE + 2)];
        int32_t* b = a + ROW * (RESTORATION_PROC_UNIT_SIZE + 2);
        int32_t* sums = stackalloc int32_t[2 * ROW];
        int32_t* squares = sums + ROW;
        new Span<int32_t>(sums, 2 * ROW).Clear();
        uint8_t* p = src - 3;
        int n = width + 6;
        for (int y = -1 - r; y < r - 1; y++)
        {
            Slide128(p + y * stride, null, n, sums, squares);
        }
        for (int y = -1; y < height + 1; y++)
        {
            Slide128(p + (y + r) * stride, y == -1 ? null : p + (y - r - 1) * stride, n, sums, squares);
            if (r == 1 || (y & 1) != 0)
            {
                BoxRow128(sums, squares, width, r, s, a + (y + 1) * ROW, b + (y + 1) * ROW);
            }
        }
        Filter128(src, stride, a, b, width, height, r, dst, dst_stride);
    }

    private static void Project128(uint8_t* src, nint stride, int32_t* f0, int32_t* f1, int xq0, int xq1, uint8_t* dst, nint dst_stride, int width, int height)
    {
        Vector128<int> q0 = Vector128.Create(xq0), q1 = Vector128.Create(xq1), round = Vector128.Create(1 << (SGRPROJ_PRJ_BITS + SGRPROJ_RST_BITS - 1));
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x += 4)
            {
                Vector128<int> u = Vector128.ShiftLeft(Bytes32(src + x), SGRPROJ_RST_BITS), v = Vector128.ShiftLeft(u, SGRPROJ_PRJ_BITS);
                if (f0 != null)
                {
                    v += q0 * (Vector128.Load(f0 + x) - u);
                }
                if (f1 != null)
                {
                    v += q1 * (Vector128.Load(f1 + x) - u);
                }
                Vector128<byte> o = Pixels128(Vector128.ShiftRightArithmetic(v + round, SGRPROJ_PRJ_BITS + SGRPROJ_RST_BITS));
                int left = width - x;
                if (left >= 4)
                {
                    Store4(dst + x, o);
                }
                else
                {
                    for (int k = 0; k < left; k++)
                    {
                        dst[x + k] = o.GetElement(k);
                    }
                }
            }
            src += stride;
            dst += dst_stride;
            f0 = f0 == null ? null : f0 + ROW;
            f1 = f1 == null ? null : f1 + ROW;
        }
    }

    // The Wiener filter's sum: symmetric taps, so the pixels (or sums across) at either side are added first.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Wiener(Vector128<short> p0, Vector128<short> p1, Vector128<short> p2, Vector128<short> p3, Vector128<short> p4, Vector128<short> p5, Vector128<short> p6,
        Vector128<short> outer, Vector128<short> inner, Vector128<int> round, int shift)
    {
        Vector128<short> a = p0 + p6, b = p1 + p5, c = p2 + p4;
        return PackS(Vector128.ShiftRightArithmetic(MAdd(ZipLow(a, b), outer) + MAdd(ZipLow(c, p3), inner) + round, shift),
            Vector128.ShiftRightArithmetic(MAdd(ZipHigh(a, b), outer) + MAdd(ZipHigh(c, p3), inner) + round, shift));
    }

    private static void Wiener128(uint8_t* src, nint src_stride, uint8_t* dst, nint dst_stride, int16_t* fx, int16_t* fy, int w, int h)
    {
        int16_t* im = stackalloc int16_t[(MAX_SB_SIZE + 16) * (MAX_SB_SIZE + 7)];
        const int IM = MAX_SB_SIZE + 16;
        Vector128<short> outer = Vector128.Create((ushort)fx[0] | fx[1] << 16).AsInt16(), inner = Vector128.Create((ushort)fx[2] | (fx[3] + (1 << FILTER_BITS)) << 16).AsInt16();
        Vector128<int> round = Vector128.Create((1 << 14) + 4);
        Vector128<short> most = Vector128.Create((short)8191);
        src -= 3 * src_stride + 3;
        for (int y = 0; y < h + 6; y++)
        {
            for (int x = 0; x < w; x += 2 * 4)
            {
                uint8_t* p = src + x;
                Vector128<short> v = Wiener(Bytes16(p), Bytes16(p + 1), Bytes16(p + 2), Bytes16(p + 3), Bytes16(p + 4), Bytes16(p + 5), Bytes16(p + 6), outer, inner, round, 3);
                Vector128.Min(Vector128.Max(v, Vector128<short>.Zero), most).Store(im + y * IM + x);
            }
            src += src_stride;
        }
        outer = Vector128.Create((ushort)fy[0] | fy[1] << 16).AsInt16();
        inner = Vector128.Create((ushort)fy[2] | (fy[3] + (1 << FILTER_BITS)) << 16).AsInt16();
        round = Vector128.Create((1 << 10) - (1 << 18));
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x += 2 * 4)
            {
                int16_t* p = im + y * IM + x;
                Vector128<short> v = Wiener(Vector128.Load(p), Vector128.Load(p + IM), Vector128.Load(p + 2 * IM), Vector128.Load(p + 3 * IM), Vector128.Load(p + 4 * IM), Vector128.Load(p + 5 * IM), Vector128.Load(p + 6 * IM), outer, inner, round, 11);
                Vector128<byte> o = PackUs(v, v);
                int left = w - x;
                if (left >= 2 * 4)
                {
                    Store8(dst + x, o);
                }
                else
                {
                    for (int k = 0; k < left; k++)
                    {
                        dst[x + k] = o.GetElement(k);
                    }
                }
            }
            dst += dst_stride;
        }
    }

    // ---- Vector256 ----

    /// <summary>The sums of the pixels, and of their squares, of the 2r + 1 square around each of width + 2 pixels from p - 1; then A and B as the C has them.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BoxRow256(int32_t* sums, int32_t* squares, int width, int r, uint s, int32_t* a, int32_t* b)
    {
        int n = (2 * r + 1) * (2 * r + 1);
        Vector256<int> vn = Vector256.Create(n), vs = Vector256.Create((int)s), half = Vector256.Create(1 << (SGRPROJ_MTABLE_BITS - 1)), most = Vector256.Create(255);
        Vector256<int> one = Vector256.Create(av1_one_by_x[n - 1]), top = Vector256.Create(SGRPROJ_SGR), round = Vector256.Create(1 << (SGRPROJ_RECIP_BITS - 1));
        // sums[0] is 2 pixels left of the row's first, the square's corner for r 2.
        for (int x = 0; x < width + 2; x += 8)
        {
            int32_t* q = squares + x + 1, t = sums + x + 1;
            Vector256<int> aa = Vector256.Load(q) + Vector256.Load(q + 1) + Vector256.Load(q + 2), bb = Vector256.Load(t) + Vector256.Load(t + 1) + Vector256.Load(t + 2);
            if (r == 2)
            {
                aa += Vector256.Load(q - 1) + Vector256.Load(q + 3);
                bb += Vector256.Load(t - 1) + Vector256.Load(t + 3);
            }
            Vector256<int> p = aa * vn - bb * bb;
            Vector256<int> z = Vector256.Min(Vector256.ShiftRightLogical(p * vs + half, SGRPROJ_MTABLE_BITS), most);
            Vector256<int> k = Lookup256(z);
            k.Store(a + x);
            Vector256.ShiftRightLogical((top - k) * bb * one + round, SGRPROJ_RECIP_BITS).Store(b + x);
        }
    }

    /// <summary>Row y's pixels added to, and row minus's taken from, the columns' sums.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Slide256(uint8_t* add, uint8_t* minus, int n, int32_t* sums, int32_t* squares)
    {
        for (int x = 0; x < n; x += 8)
        {
            Vector256<int> v = Wide32(add + x), t = Vector256.Load(sums + x) + v, q = Vector256.Load(squares + x) + v * v;
            if (minus != null)
            {
                v = Wide32(minus + x);
                t -= v;
                q -= v * v;
            }
            t.Store(sums + x);
            q.Store(squares + x);
        }
    }

    /// <summary>3 of a row in the weights side, middle, side.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Three(int32_t* p, Vector256<int> side, Vector256<int> middle) => (Vector256.Load(p) + Vector256.Load(p + 2)) * side + Vector256.Load(p + 1) * middle;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter256(uint8_t* src, nint stride, int32_t* a, int32_t* b, int width, int height, int r, int32_t* dst, int dst_stride)
    {
        Vector256<int> w3 = Vector256.Create(3), w4 = Vector256.Create(4), w5 = Vector256.Create(5), w6 = Vector256.Create(6), r8 = Vector256.Create(128), r9 = Vector256.Create(256);
        for (int y = 0; y < height; y++)
        {
            // Row y's A and B are the second of those kept; with r 2 only every other row (the first, the third...) has them.
            int32_t* a0 = a + y * ROW, b0 = b + y * ROW;
            for (int x = 0; x < width; x += 8)
            {
                Vector256<int> px = Wide32(src + x), v;
                if (r == 2 && (y & 1) != 0)
                {
                    v = Three(a0 + ROW + x, w5, w6) * px + Three(b0 + ROW + x, w5, w6);
                    v = Vector256.ShiftRightArithmetic(v + r8, 8);
                }
                else if (r == 2)
                {
                    v = (Three(a0 + x, w5, w6) + Three(a0 + 2 * ROW + x, w5, w6)) * px + Three(b0 + x, w5, w6) + Three(b0 + 2 * ROW + x, w5, w6);
                    v = Vector256.ShiftRightArithmetic(v + r9, 9);
                }
                else
                {
                    v = (Three(a0 + x, w3, w4) + Three(a0 + ROW + x, w4, w4) + Three(a0 + 2 * ROW + x, w3, w4)) * px
                        + Three(b0 + x, w3, w4) + Three(b0 + ROW + x, w4, w4) + Three(b0 + 2 * ROW + x, w3, w4);
                    v = Vector256.ShiftRightArithmetic(v + r9, 9);
                }
                v.Store(dst + x);
            }
            src += stride;
            dst += dst_stride;
        }
    }

    private static void SelfGuided256(uint8_t* src, nint stride, int width, int height, int r, uint s, int32_t* dst, int dst_stride)
    {
        int32_t* a = stackalloc int32_t[2 * ROW * (RESTORATION_PROC_UNIT_SIZE + 2)];
        int32_t* b = a + ROW * (RESTORATION_PROC_UNIT_SIZE + 2);
        int32_t* sums = stackalloc int32_t[2 * ROW];
        int32_t* squares = sums + ROW;
        new Span<int32_t>(sums, 2 * ROW).Clear();
        uint8_t* p = src - 3;
        int n = width + 6;
        for (int y = -1 - r; y < r - 1; y++)
        {
            Slide256(p + y * stride, null, n, sums, squares);
        }
        for (int y = -1; y < height + 1; y++)
        {
            Slide256(p + (y + r) * stride, y == -1 ? null : p + (y - r - 1) * stride, n, sums, squares);
            if (r == 1 || (y & 1) != 0)
            {
                BoxRow256(sums, squares, width, r, s, a + (y + 1) * ROW, b + (y + 1) * ROW);
            }
        }
        Filter256(src, stride, a, b, width, height, r, dst, dst_stride);
    }

    private static void Project256(uint8_t* src, nint stride, int32_t* f0, int32_t* f1, int xq0, int xq1, uint8_t* dst, nint dst_stride, int width, int height)
    {
        Vector256<int> q0 = Vector256.Create(xq0), q1 = Vector256.Create(xq1), round = Vector256.Create(1 << (SGRPROJ_PRJ_BITS + SGRPROJ_RST_BITS - 1));
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x += 8)
            {
                Vector256<int> u = Vector256.ShiftLeft(Wide32(src + x), SGRPROJ_RST_BITS), v = Vector256.ShiftLeft(u, SGRPROJ_PRJ_BITS);
                if (f0 != null)
                {
                    v += q0 * (Vector256.Load(f0 + x) - u);
                }
                if (f1 != null)
                {
                    v += q1 * (Vector256.Load(f1 + x) - u);
                }
                Vector128<byte> o = Pixels256(Vector256.ShiftRightArithmetic(v + round, SGRPROJ_PRJ_BITS + SGRPROJ_RST_BITS));
                int left = width - x;
                if (left >= 8)
                {
                    Store8(dst + x, o);
                }
                else
                {
                    for (int k = 0; k < left; k++)
                    {
                        dst[x + k] = o.GetElement(k);
                    }
                }
            }
            src += stride;
            dst += dst_stride;
            f0 = f0 == null ? null : f0 + ROW;
            f1 = f1 == null ? null : f1 + ROW;
        }
    }

    // The Wiener filter's sum: symmetric taps, so the pixels (or sums across) at either side are added first.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Wiener(Vector256<short> p0, Vector256<short> p1, Vector256<short> p2, Vector256<short> p3, Vector256<short> p4, Vector256<short> p5, Vector256<short> p6,
        Vector256<short> outer, Vector256<short> inner, Vector256<int> round, int shift)
    {
        Vector256<short> a = p0 + p6, b = p1 + p5, c = p2 + p4;
        return Avx2.PackSignedSaturate(Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(ZipLow(a, b), outer) + Avx2.MultiplyAddAdjacent(ZipLow(c, p3), inner) + round, shift),
            Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(ZipHigh(a, b), outer) + Avx2.MultiplyAddAdjacent(ZipHigh(c, p3), inner) + round, shift));
    }

    private static void Wiener256(uint8_t* src, nint src_stride, uint8_t* dst, nint dst_stride, int16_t* fx, int16_t* fy, int w, int h)
    {
        int16_t* im = stackalloc int16_t[(MAX_SB_SIZE + 16) * (MAX_SB_SIZE + 7)];
        const int IM = MAX_SB_SIZE + 16;
        Vector256<short> outer = Vector256.Create((ushort)fx[0] | fx[1] << 16).AsInt16(), inner = Vector256.Create((ushort)fx[2] | (fx[3] + (1 << FILTER_BITS)) << 16).AsInt16();
        Vector256<int> round = Vector256.Create((1 << 14) + 4);
        Vector256<short> most = Vector256.Create((short)8191);
        src -= 3 * src_stride + 3;
        for (int y = 0; y < h + 6; y++)
        {
            for (int x = 0; x < w; x += 2 * 8)
            {
                uint8_t* p = src + x;
                Vector256<short> v = Wiener(Wide16(p), Wide16(p + 1), Wide16(p + 2), Wide16(p + 3), Wide16(p + 4), Wide16(p + 5), Wide16(p + 6), outer, inner, round, 3);
                Vector256.Min(Vector256.Max(v, Vector256<short>.Zero), most).Store(im + y * IM + x);
            }
            src += src_stride;
        }
        outer = Vector256.Create((ushort)fy[0] | fy[1] << 16).AsInt16();
        inner = Vector256.Create((ushort)fy[2] | (fy[3] + (1 << FILTER_BITS)) << 16).AsInt16();
        round = Vector256.Create((1 << 10) - (1 << 18));
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x += 2 * 8)
            {
                int16_t* p = im + y * IM + x;
                Vector256<short> v = Wiener(Vector256.Load(p), Vector256.Load(p + IM), Vector256.Load(p + 2 * IM), Vector256.Load(p + 3 * IM), Vector256.Load(p + 4 * IM), Vector256.Load(p + 5 * IM), Vector256.Load(p + 6 * IM), outer, inner, round, 11);
                Vector128<byte> o = PackUs(v.GetLower(), v.GetUpper());
                int left = w - x;
                if (left >= 2 * 8)
                {
                    Store16(dst + x, o);
                }
                else
                {
                    for (int k = 0; k < left; k++)
                    {
                        dst[x + k] = o.GetElement(k);
                    }
                }
            }
            dst += dst_stride;
        }
    }

    // ---- the entries ----

    internal static int av1_apply_selfguided_restoration_simd(uint8_t* dat8, int width, int height, int stride, int eps, int* xqd, uint8_t* dst8, int dst_stride, int32_t* tmpbuf, int bit_depth, int highbd)
    {
        if (!aom_simd || highbd != 0 || bit_depth != 8 || width > RESTORATION_PROC_UNIT_SIZE || height > RESTORATION_PROC_UNIT_SIZE)
        {
            return av1_apply_selfguided_restoration_c(dat8, width, height, stride, eps, xqd, dst8, dst_stride, tmpbuf, bit_depth, highbd);
        }
        sgr_params_type* p = &av1_sgr_params[eps];
        int* xq = stackalloc int[2];
        av1_decode_xq(xqd, xq, p);
        int32_t* f0 = p->r[0] > 0 ? tmpbuf : null, f1 = p->r[1] > 0 ? tmpbuf + ROW * RESTORATION_PROC_UNIT_SIZE : null;
        if (Avx2.IsSupported)
        {
            if (f0 != null)
            {
                SelfGuided256(dat8, stride, width, height, 2, (uint)p->s[0], f0, ROW);
            }
            if (f1 != null)
            {
                SelfGuided256(dat8, stride, width, height, 1, (uint)p->s[1], f1, ROW);
            }
            Project256(dat8, stride, f0, f1, xq[0], xq[1], dst8, dst_stride, width, height);
            return 0;
        }
        if (f0 != null)
        {
            SelfGuided128(dat8, stride, width, height, 2, (uint)p->s[0], f0, ROW);
        }
        if (f1 != null)
        {
            SelfGuided128(dat8, stride, width, height, 1, (uint)p->s[1], f1, ROW);
        }
        Project128(dat8, stride, f0, f1, xq[0], xq[1], dst8, dst_stride, width, height);
        return 0;
    }

    internal static void av1_wiener_convolve_add_src_simd(uint8_t* src, ptrdiff_t src_stride, uint8_t* dst, ptrdiff_t dst_stride, int16_t* filter_x, int x_step_q4, int16_t* filter_y, int y_step_q4, int w, int h, WienerConvolveParams* conv_params)
    {
        if (!aom_simd || x_step_q4 != 16 || y_step_q4 != 16 || conv_params->round_0 != 3 || conv_params->round_1 != 11 || w > MAX_SB_SIZE || h > MAX_SB_SIZE
            || !Symmetric(filter_x) || !Symmetric(filter_y))
        {
            av1_wiener_convolve_add_src_c(src, src_stride, dst, dst_stride, filter_x, x_step_q4, filter_y, y_step_q4, w, h, conv_params);
            return;
        }
        if (Avx2.IsSupported)
        {
            Wiener256(src, (nint)src_stride, dst, (nint)dst_stride, filter_x, filter_y, w, h);
        }
        else
        {
            Wiener128(src, (nint)src_stride, dst, (nint)dst_stride, filter_x, filter_y, w, h);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Symmetric(int16_t* f) => f[0] == f[6] && f[1] == f[5] && f[2] == f[4] && f[7] == 0;
}
