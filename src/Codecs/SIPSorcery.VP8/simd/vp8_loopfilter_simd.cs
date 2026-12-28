//-----------------------------------------------------------------------------
// Filename: vp8_loopfilter_simd.cs
//
// Description: SIMD forms of vp8/common/loopfilter_filters.c: the normal loop
// filters of macroblock and inner edges and the simple ones, 16 pixels along an
// edge at a time (U's 8 and V's 8 together).
//
// Exactness: C's filters clamp each step to a signed byte, which is what the
// saturating lanes do. f + 3 * (q0 - p0) is clamped once in C: adding the
// saturated difference three times with saturation gives the same, as the
// steps are all of one sign. The edge test saturates at 255, so a limit of 255
// would differ; VP8's go up to 193, and the C kernel takes any other.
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
using static SIPSorcery.VP8.simd;

namespace SIPSorcery.VP8;

internal static unsafe class vp8_loopfilter_simd
{
    private static Vector128<sbyte> K80
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => Vector128.Create(unchecked((sbyte)0x80));
    }

    // ---- the filters ----

    /// <summary>All ones where |p0 - q0| * 2 + |p1 - q1| / 2 is within blimit.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> EdgeMask(Vector128<byte> p1, Vector128<byte> p0, Vector128<byte> q0, Vector128<byte> q1, Vector128<byte> blimit)
    {
        Vector128<byte> a = AbsDiff(p0, q0);
        return Le(AddSatU(AddSatU(a, a), ShrU(AbsDiff(p1, q1), 1)), blimit);
    }

    /// <summary>vp8_filter_mask and vp8_hevmask.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Masks(Vector128<byte> p3, Vector128<byte> p2, Vector128<byte> p1, Vector128<byte> p0,
        Vector128<byte> q0, Vector128<byte> q1, Vector128<byte> q2, Vector128<byte> q3,
        Vector128<byte> blimit, Vector128<byte> limit, Vector128<byte> thresh, out Vector128<byte> hev)
    {
        Vector128<byte> inner = Vector128.Max(AbsDiff(p1, p0), AbsDiff(q1, q0));
        hev = ~Le(inner, thresh);
        Vector128<byte> m = Vector128.Max(inner, Vector128.Max(Vector128.Max(AbsDiff(p3, p2), AbsDiff(p2, p1)), Vector128.Max(AbsDiff(q2, q1), AbsDiff(q3, q2))));
        return Le(m, limit) & EdgeMask(p1, p0, q0, q1, blimit);
    }

    /// <summary>clamp(f + 3 * (qs0 - ps0)).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<sbyte> Add3(Vector128<sbyte> f, Vector128<sbyte> ps0, Vector128<sbyte> qs0)
    {
        Vector128<sbyte> w = SubSatS(qs0, ps0);
        return AddSatS(AddSatS(AddSatS(f, w), w), w);
    }

    /// <summary>vp8_filter: the 4 tap filter of the edges inside a macroblock.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Inner(ref Vector128<byte> p1, ref Vector128<byte> p0, ref Vector128<byte> q0, ref Vector128<byte> q1, Vector128<byte> mask, Vector128<byte> hev)
    {
        Vector128<sbyte> ps1 = p1.AsSByte() ^ K80, ps0 = p0.AsSByte() ^ K80, qs0 = q0.AsSByte() ^ K80, qs1 = q1.AsSByte() ^ K80;
        Vector128<sbyte> f = Add3(SubSatS(ps1, qs1) & hev.AsSByte(), ps0, qs0) & mask.AsSByte();
        Vector128<sbyte> f1 = Sra(AddSatS(f, Vector128.Create((sbyte)4)), 3);
        Vector128<sbyte> f2 = Sra(AddSatS(f, Vector128.Create((sbyte)3)), 3);
        Vector128<sbyte> f3 = Vector128.AndNot(Sra(f1 + Vector128.Create((sbyte)1), 1), hev.AsSByte());
        q0 = (SubSatS(qs0, f1) ^ K80).AsByte();
        p0 = (AddSatS(ps0, f2) ^ K80).AsByte();
        q1 = (SubSatS(qs1, f3) ^ K80).AsByte();
        p1 = (AddSatS(ps1, f3) ^ K80).AsByte();
    }

    /// <summary>vp8_mbfilter: the 6 tap filter of a macroblock's own edges.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Outer(ref Vector128<byte> p2, ref Vector128<byte> p1, ref Vector128<byte> p0, ref Vector128<byte> q0, ref Vector128<byte> q1, ref Vector128<byte> q2,
        Vector128<byte> mask, Vector128<byte> hev)
    {
        Vector128<sbyte> ps1 = p1.AsSByte() ^ K80, ps0 = p0.AsSByte() ^ K80, qs0 = q0.AsSByte() ^ K80, qs1 = q1.AsSByte() ^ K80;
        Vector128<sbyte> f = Add3(SubSatS(ps1, qs1), ps0, qs0) & mask.AsSByte();
        Vector128<sbyte> h = f & hev.AsSByte();
        qs0 = SubSatS(qs0, Sra(AddSatS(h, Vector128.Create((sbyte)4)), 3));
        ps0 = AddSatS(ps0, Sra(AddSatS(h, Vector128.Create((sbyte)3)), 3));

        f = Vector128.AndNot(f, hev.AsSByte());
        // (63 + f * 9n) >> 7 for n of 3, 2 and 1: at most 27, so narrowing keeps it.
        Vector128<short> lo = Vector128.WidenLower(f), hi = Vector128.WidenUpper(f);
        Vector128<short> lo9 = Vector128.ShiftLeft(lo, 3) + lo, hi9 = Vector128.ShiftLeft(hi, 3) + hi;
        Vector128<short> l = lo9 + Vector128.Create((short)63), h9 = hi9 + Vector128.Create((short)63);
        Vector128<sbyte> u1 = Vector128.Narrow(Vector128.ShiftRightArithmetic(l, 7), Vector128.ShiftRightArithmetic(h9, 7));
        l += lo9;
        h9 += hi9;
        Vector128<sbyte> u2 = Vector128.Narrow(Vector128.ShiftRightArithmetic(l, 7), Vector128.ShiftRightArithmetic(h9, 7));
        l += lo9;
        h9 += hi9;
        Vector128<sbyte> u3 = Vector128.Narrow(Vector128.ShiftRightArithmetic(l, 7), Vector128.ShiftRightArithmetic(h9, 7));
        q0 = (SubSatS(qs0, u3) ^ K80).AsByte();
        p0 = (AddSatS(ps0, u3) ^ K80).AsByte();
        q1 = (SubSatS(qs1, u2) ^ K80).AsByte();
        p1 = (AddSatS(ps1, u2) ^ K80).AsByte();
        q2 = (SubSatS(q2.AsSByte() ^ K80, u1) ^ K80).AsByte();
        p2 = (AddSatS(p2.AsSByte() ^ K80, u1) ^ K80).AsByte();
    }

    /// <summary>vp8_simple_filter with its mask.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Simple(Vector128<byte> p1, ref Vector128<byte> p0, ref Vector128<byte> q0, Vector128<byte> q1, Vector128<byte> blimit)
    {
        Vector128<byte> mask = EdgeMask(p1, p0, q0, q1, blimit);
        Vector128<sbyte> ps0 = p0.AsSByte() ^ K80, qs0 = q0.AsSByte() ^ K80;
        Vector128<sbyte> f = Add3(SubSatS(p1.AsSByte() ^ K80, q1.AsSByte() ^ K80), ps0, qs0) & mask.AsSByte();
        q0 = (SubSatS(qs0, Sra(AddSatS(f, Vector128.Create((sbyte)4)), 3)) ^ K80).AsByte();
        p0 = (AddSatS(ps0, Sra(AddSatS(f, Vector128.Create((sbyte)3)), 3)) ^ K80).AsByte();
    }

    // ---- 16 pixels along an edge: 16 at a, or 8 at a and 8 at b ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> LoadRow(uint8_t* a, uint8_t* b, nint offset, bool wide) => wide ? Load16(a + offset) : Load8x2(a + offset, b + offset);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRow(uint8_t* a, uint8_t* b, nint offset, bool wide, Vector128<byte> v)
    {
        if (wide)
        {
            Store16(a + offset, v);
        }
        else
        {
            Store8(a + offset, v);
            Store8Hi(b + offset, v);
        }
    }

    /// <summary>Filters across a horizontal edge.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Horizontal(uint8_t* a, uint8_t* b, nint s, bool wide, bool outer, Vector128<byte> blimit, Vector128<byte> limit, Vector128<byte> thresh)
    {
        Vector128<byte> p3 = LoadRow(a, b, -4 * s, wide), p2 = LoadRow(a, b, -3 * s, wide), p1 = LoadRow(a, b, -2 * s, wide), p0 = LoadRow(a, b, -s, wide);
        Vector128<byte> q0 = LoadRow(a, b, 0, wide), q1 = LoadRow(a, b, s, wide), q2 = LoadRow(a, b, 2 * s, wide), q3 = LoadRow(a, b, 3 * s, wide);
        Vector128<byte> mask = Masks(p3, p2, p1, p0, q0, q1, q2, q3, blimit, limit, thresh, out Vector128<byte> hev);
        if (mask == Vector128<byte>.Zero)
        {
            return;
        }
        if (outer)
        {
            Outer(ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, mask, hev);
            StoreRow(a, b, -3 * s, wide, p2);
            StoreRow(a, b, 2 * s, wide, q2);
        }
        else
        {
            Inner(ref p1, ref p0, ref q0, ref q1, mask, hev);
        }
        StoreRow(a, b, -2 * s, wide, p1);
        StoreRow(a, b, -s, wide, p0);
        StoreRow(a, b, 0, wide, q0);
        StoreRow(a, b, s, wide, q1);
    }

    /// <summary>Filters across a vertical edge: 8 rows at a and 8 at b.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Vertical(uint8_t* a, uint8_t* b, nint s, bool outer, Vector128<byte> blimit, Vector128<byte> limit, Vector128<byte> thresh)
    {
        a -= 4;
        b -= 4;
        // Rows i and i + 8 to a vector, then a byte transpose of each half's 8 rows.
        Vector128<byte> r0 = Load8x2(a, b), r1 = Load8x2(a + s, b + s), r2 = Load8x2(a + 2 * s, b + 2 * s), r3 = Load8x2(a + 3 * s, b + 3 * s);
        Vector128<byte> r4 = Load8x2(a + 4 * s, b + 4 * s), r5 = Load8x2(a + 5 * s, b + 5 * s), r6 = Load8x2(a + 6 * s, b + 6 * s), r7 = Load8x2(a + 7 * s, b + 7 * s);
        Vector128<byte> t0 = Zip8Lo(r0, r1), t1 = Zip8Lo(r2, r3), t2 = Zip8Lo(r4, r5), t3 = Zip8Lo(r6, r7);
        Vector128<byte> t4 = Zip8Hi(r0, r1), t5 = Zip8Hi(r2, r3), t6 = Zip8Hi(r4, r5), t7 = Zip8Hi(r6, r7);
        Vector128<byte> u0 = Zip16Lo(t0, t1), u1 = Zip16Lo(t2, t3), u2 = Zip16Lo(t4, t5), u3 = Zip16Lo(t6, t7);
        Vector128<byte> u4 = Zip16Hi(t0, t1), u5 = Zip16Hi(t2, t3), u6 = Zip16Hi(t4, t5), u7 = Zip16Hi(t6, t7);
        Vector128<byte> w0 = Zip32Lo(u0, u1), w1 = Zip32Lo(u2, u3), w2 = Zip32Hi(u0, u1), w3 = Zip32Hi(u2, u3);
        Vector128<byte> p3 = Zip64Lo(w0, w1), p2 = Zip64Hi(w0, w1), p1 = Zip64Lo(w2, w3), p0 = Zip64Hi(w2, w3);
        w0 = Zip32Lo(u4, u5);
        w1 = Zip32Lo(u6, u7);
        w2 = Zip32Hi(u4, u5);
        w3 = Zip32Hi(u6, u7);
        Vector128<byte> q0 = Zip64Lo(w0, w1), q1 = Zip64Hi(w0, w1), q2 = Zip64Lo(w2, w3), q3 = Zip64Hi(w2, w3);

        Vector128<byte> mask = Masks(p3, p2, p1, p0, q0, q1, q2, q3, blimit, limit, thresh, out Vector128<byte> hev);
        if (mask == Vector128<byte>.Zero)
        {
            return;
        }
        if (!outer)
        {
            Inner(ref p1, ref p0, ref q0, ref q1, mask, hev);
            StoreColumns4(a + 2, b + 2, s, p1, p0, q0, q1);
            return;
        }
        Outer(ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, mask, hev);
        StoreHalf(a, s, Zip8Lo(p3, p2), Zip8Lo(p1, p0), Zip8Lo(q0, q1), Zip8Lo(q2, q3));
        StoreHalf(b, s, Zip8Hi(p3, p2), Zip8Hi(p1, p0), Zip8Hi(q0, q1), Zip8Hi(q2, q3));
    }

    /// <summary>8 rows of 8 bytes, from their columns interleaved in pairs.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreHalf(uint8_t* p, nint s, Vector128<byte> c01, Vector128<byte> c23, Vector128<byte> c45, Vector128<byte> c67)
    {
        Vector128<byte> b0 = Zip16Lo(c01, c23), b1 = Zip16Hi(c01, c23), b2 = Zip16Lo(c45, c67), b3 = Zip16Hi(c45, c67);
        Vector128<byte> d0 = Zip32Lo(b0, b2), d1 = Zip32Hi(b0, b2), d2 = Zip32Lo(b1, b3), d3 = Zip32Hi(b1, b3);
        Store8(p, d0);
        Store8Hi(p + s, d0);
        Store8(p + 2 * s, d1);
        Store8Hi(p + 3 * s, d1);
        Store8(p + 4 * s, d2);
        Store8Hi(p + 5 * s, d2);
        Store8(p + 6 * s, d3);
        Store8Hi(p + 7 * s, d3);
    }

    /// <summary>16 rows of 4 bytes (8 at a, 8 at b) from their columns.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreColumns4(uint8_t* a, uint8_t* b, nint s, Vector128<byte> c0, Vector128<byte> c1, Vector128<byte> c2, Vector128<byte> c3)
    {
        Vector128<byte> l0 = Zip8Lo(c0, c1), l1 = Zip8Lo(c2, c3), h0 = Zip8Hi(c0, c1), h1 = Zip8Hi(c2, c3);
        StoreRows4(a, s, Zip16Lo(l0, l1).AsUInt32());
        StoreRows4(a + 4 * s, s, Zip16Hi(l0, l1).AsUInt32());
        StoreRows4(b, s, Zip16Lo(h0, h1).AsUInt32());
        StoreRows4(b + 4 * s, s, Zip16Hi(h0, h1).AsUInt32());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRows4(uint8_t* p, nint s, Vector128<uint> v)
    {
        Unsafe.WriteUnaligned(p, v.GetElement(0));
        Unsafe.WriteUnaligned(p + s, v.GetElement(1));
        Unsafe.WriteUnaligned(p + 2 * s, v.GetElement(2));
        Unsafe.WriteUnaligned(p + 3 * s, v.GetElement(3));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SimpleHorizontal(uint8_t* y, nint s, Vector128<byte> blimit)
    {
        Vector128<byte> p0 = Load16(y - s), q0 = Load16(y);
        Simple(Load16(y - 2 * s), ref p0, ref q0, Load16(y + s), blimit);
        Store16(y - s, p0);
        Store16(y, q0);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SimpleVertical(uint8_t* y, nint s, Vector128<byte> blimit)
    {
        y -= 2;
        // Four rows of 4 to a vector, transposed to the 4 columns.
        Vector128<byte> r0 = Load4x4(y, s), r1 = Load4x4(y + 4 * s, s), r2 = Load4x4(y + 8 * s, s), r3 = Load4x4(y + 12 * s, s);
        Columns(ref r0);
        Columns(ref r1);
        Columns(ref r2);
        Columns(ref r3);
        Vector128<byte> t0 = Zip32Lo(r0, r1), t1 = Zip32Lo(r2, r3), t2 = Zip32Hi(r0, r1), t3 = Zip32Hi(r2, r3);
        Vector128<byte> p1 = Zip64Lo(t0, t1), p0 = Zip64Hi(t0, t1), q0 = Zip64Lo(t2, t3), q1 = Zip64Hi(t2, t3);
        Simple(p1, ref p0, ref q0, q1, blimit);
        Vector128<ushort> lo = Zip8Lo(p0, q0).AsUInt16(), hi = Zip8Hi(p0, q0).AsUInt16();
        for (int i = 0; i < 8; i++)
        {
            Unsafe.WriteUnaligned(y + 1 + i * s, lo.GetElement(i));
            Unsafe.WriteUnaligned(y + 1 + (i + 8) * s, hi.GetElement(i));
        }
    }

    /// <summary>A 4x4 of bytes in one vector, transposed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Columns(ref Vector128<byte> v) =>
        v = Vector128.Shuffle(v, Vector128.Create((byte)0, 4, 8, 12, 1, 5, 9, 13, 2, 6, 10, 14, 3, 7, 11, 15));

    // ---- the rtcd entries ----

    internal static void vp8_loop_filter_mbh_simd(uint8_t* y_ptr, uint8_t* u_ptr, uint8_t* v_ptr, int y_stride, int uv_stride, loop_filter_info* lfi)
    {
        if (!s_on || lfi->mblim[0] == 255 || (u_ptr == null) != (v_ptr == null))
        {
            vp8_loop_filter_mbh_c(y_ptr, u_ptr, v_ptr, y_stride, uv_stride, lfi);
            return;
        }
        Vector128<byte> blimit = Vector128.Create(lfi->mblim[0]), limit = Vector128.Create(lfi->lim[0]), thresh = Vector128.Create(lfi->hev_thr[0]);
        Horizontal(y_ptr, null, y_stride, true, true, blimit, limit, thresh);
        if (u_ptr != null)
        {
            Horizontal(u_ptr, v_ptr, uv_stride, false, true, blimit, limit, thresh);
        }
    }

    internal static void vp8_loop_filter_mbv_simd(uint8_t* y_ptr, uint8_t* u_ptr, uint8_t* v_ptr, int y_stride, int uv_stride, loop_filter_info* lfi)
    {
        if (!s_on || lfi->mblim[0] == 255 || (u_ptr == null) != (v_ptr == null))
        {
            vp8_loop_filter_mbv_c(y_ptr, u_ptr, v_ptr, y_stride, uv_stride, lfi);
            return;
        }
        Vector128<byte> blimit = Vector128.Create(lfi->mblim[0]), limit = Vector128.Create(lfi->lim[0]), thresh = Vector128.Create(lfi->hev_thr[0]);
        Vertical(y_ptr, y_ptr + 8 * y_stride, y_stride, true, blimit, limit, thresh);
        if (u_ptr != null)
        {
            Vertical(u_ptr, v_ptr, uv_stride, true, blimit, limit, thresh);
        }
    }

    internal static void vp8_loop_filter_bh_simd(uint8_t* y_ptr, uint8_t* u_ptr, uint8_t* v_ptr, int y_stride, int uv_stride, loop_filter_info* lfi)
    {
        if (!s_on || lfi->blim[0] == 255 || (u_ptr == null) != (v_ptr == null))
        {
            vp8_loop_filter_bh_c(y_ptr, u_ptr, v_ptr, y_stride, uv_stride, lfi);
            return;
        }
        Vector128<byte> blimit = Vector128.Create(lfi->blim[0]), limit = Vector128.Create(lfi->lim[0]), thresh = Vector128.Create(lfi->hev_thr[0]);
        for (int i = 4; i < 16; i += 4)
        {
            Horizontal(y_ptr + i * y_stride, null, y_stride, true, false, blimit, limit, thresh);
        }
        if (u_ptr != null)
        {
            Horizontal(u_ptr + 4 * uv_stride, v_ptr + 4 * uv_stride, uv_stride, false, false, blimit, limit, thresh);
        }
    }

    internal static void vp8_loop_filter_bv_simd(uint8_t* y_ptr, uint8_t* u_ptr, uint8_t* v_ptr, int y_stride, int uv_stride, loop_filter_info* lfi)
    {
        if (!s_on || lfi->blim[0] == 255 || (u_ptr == null) != (v_ptr == null))
        {
            vp8_loop_filter_bv_c(y_ptr, u_ptr, v_ptr, y_stride, uv_stride, lfi);
            return;
        }
        Vector128<byte> blimit = Vector128.Create(lfi->blim[0]), limit = Vector128.Create(lfi->lim[0]), thresh = Vector128.Create(lfi->hev_thr[0]);
        for (int i = 4; i < 16; i += 4)
        {
            Vertical(y_ptr + i, y_ptr + 8 * y_stride + i, y_stride, false, blimit, limit, thresh);
        }
        if (u_ptr != null)
        {
            Vertical(u_ptr + 4, v_ptr + 4, uv_stride, false, blimit, limit, thresh);
        }
    }

    internal static void vp8_loop_filter_simple_horizontal_edge_simd(uint8_t* y_ptr, int y_stride, uint8_t* blimit)
    {
        if (!s_on || blimit[0] == 255)
        {
            vp8_loop_filter_simple_horizontal_edge_c(y_ptr, y_stride, blimit);
            return;
        }
        SimpleHorizontal(y_ptr, y_stride, Vector128.Create(blimit[0]));
    }

    internal static void vp8_loop_filter_simple_vertical_edge_simd(uint8_t* y_ptr, int y_stride, uint8_t* blimit)
    {
        if (!s_on || blimit[0] == 255)
        {
            vp8_loop_filter_simple_vertical_edge_c(y_ptr, y_stride, blimit);
            return;
        }
        SimpleVertical(y_ptr, y_stride, Vector128.Create(blimit[0]));
    }

    internal static void vp8_loop_filter_bhs_simd(uint8_t* y_ptr, int y_stride, uint8_t* blimit)
    {
        if (!s_on || blimit[0] == 255)
        {
            vp8_loop_filter_bhs_c(y_ptr, y_stride, blimit);
            return;
        }
        for (int i = 4; i < 16; i += 4)
        {
            SimpleHorizontal(y_ptr + i * y_stride, y_stride, Vector128.Create(blimit[0]));
        }
    }

    internal static void vp8_loop_filter_bvs_simd(uint8_t* y_ptr, int y_stride, uint8_t* blimit)
    {
        if (!s_on || blimit[0] == 255)
        {
            vp8_loop_filter_bvs_c(y_ptr, y_stride, blimit);
            return;
        }
        for (int i = 4; i < 16; i += 4)
        {
            SimpleVertical(y_ptr + i, y_stride, Vector128.Create(blimit[0]));
        }
    }
}
