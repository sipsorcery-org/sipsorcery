//-----------------------------------------------------------------------------
// Filename: loopfilter_simd.cs
//
// Description: SIMD forms of aom_dsp/loopfilter.c: the 4, 6, 8 and 14 tap loop filters
// across horizontal and vertical edges, on 4 pixels of an edge, 8 (dual, two sets
// of limits) or 16 (quad).
//
// Exactness: the masks and filter4 work in bytes as C's int8 arithmetic does: a
// difference C clamps to int8 is a saturating subtraction, and C's
// clamp(filter + 3 * (qs0 - ps0)) is the saturating chain filter + w + w + w
// (with w the clamped difference, the chain saturates exactly when the sum
// would). The edge test |p0 - q0| * 2 + |p1 - q1| / 2 > blimit saturates at
// 255, so a blimit of 255 runs the C kernel. The longer filters are sums in
// 16-bit lanes (at most 16 * 255 + 8), each got from the one before. Each lane
// takes the 14 tap result where C would (flat2, flat and mask), else the 6 or 8
// tap one (flat and mask), else filter4's, all from the pixels as they were.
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

internal static unsafe class loopfilter_simd
{
    /// <summary>The pixels across an edge, p6 to q6, a lane a pixel along it.</summary>
    private struct Edge
    {
        public Vector128<byte> p6, p5, p4, p3, p2, p1, p0, q0, q1, q2, q3, q4, q5, q6;
    }

    private struct Limits
    {
        public Vector128<byte> blimit, limit, thresh;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Limits(uint8_t* b, uint8_t* l, uint8_t* t)
        {
            blimit = Vector128.Create(*b);
            limit = Vector128.Create(*l);
            thresh = Vector128.Create(*t);
        }

        /// <summary>The first set for 4 pixels, the second for the next 4.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Limits(uint8_t* b0, uint8_t* l0, uint8_t* t0, uint8_t* b1, uint8_t* l1, uint8_t* t1)
        {
            blimit = Zip32Lo(Vector128.Create(*b0), Vector128.Create(*b1));
            limit = Zip32Lo(Vector128.Create(*l0), Vector128.Create(*l1));
            thresh = Zip32Lo(Vector128.Create(*t0), Vector128.Create(*t1));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Max(Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a, b);

    /// <summary>A tap sum of both halves to bytes; the high half only when wide.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Out(Vector128<short> lo, Vector128<short> hi, int shift, bool wide)
    {
        lo = Vector128.ShiftRightLogical(lo, shift);
        return PackUs(lo, wide ? Vector128.ShiftRightLogical(hi, shift) : lo);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Any(Vector128<byte> m, int count) => count == 16 ? m != Vector128<byte>.Zero
        : count == 8 ? m.AsUInt64().ToScalar() != 0 : m.AsUInt32().ToScalar() != 0;

    /// <summary>
    /// The 4, 6, 8 or 14 tap filter on the first count pixels (4, 8 or 16) of an edge; the filtered
    /// values replace the pixels.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter(ref Edge e, int taps, int count, Limits l)
    {
        bool wide = count == 16;
        Vector128<byte> p2 = e.p2, p1 = e.p1, p0 = e.p0, q0 = e.q0, q1 = e.q1, q2 = e.q2;
        Vector128<byte> inner = Max(AbsDiff(p1, p0), AbsDiff(q1, q0)), m = inner;
        if (taps >= 6)
        {
            m = Max(m, Max(AbsDiff(p2, p1), AbsDiff(q2, q1)));
        }
        if (taps >= 8)
        {
            m = Max(m, Max(AbsDiff(e.p3, p2), AbsDiff(e.q3, q2)));
        }
        Vector128<byte> a0 = AbsDiff(p0, q0);
        Vector128<byte> mask = Le(m, l.limit) & Le(AddSatU(AddSatU(a0, a0), ShrU(AbsDiff(p1, q1), 1)), l.blimit);
        if (!Any(mask, count))
        {
            return;
        }
        Vector128<byte> hev = ~Le(inner, l.thresh);

        // filter4
        Vector128<sbyte> k80 = Vector128.Create(unchecked((sbyte)0x80));
        Vector128<sbyte> ps1 = p1.AsSByte() ^ k80, ps0 = p0.AsSByte() ^ k80, qs0 = q0.AsSByte() ^ k80, qs1 = q1.AsSByte() ^ k80;
        Vector128<sbyte> f = SubSatS(ps1, qs1) & hev.AsSByte();
        Vector128<sbyte> w = SubSatS(qs0, ps0);
        f = AddSatS(AddSatS(AddSatS(f, w), w), w) & mask.AsSByte();
        Vector128<sbyte> f1 = Sra(AddSatS(f, Vector128.Create((sbyte)4)), 3);
        Vector128<sbyte> f2 = Sra(AddSatS(f, Vector128.Create((sbyte)3)), 3);
        Vector128<sbyte> f3 = Sra(f1 + Vector128.Create((sbyte)1), 1) & ~hev.AsSByte();
        Vector128<byte> op1 = (AddSatS(ps1, f3) ^ k80).AsByte(), op0 = (AddSatS(ps0, f2) ^ k80).AsByte();
        Vector128<byte> oq0 = (SubSatS(qs0, f1) ^ k80).AsByte(), oq1 = (SubSatS(qs1, f3) ^ k80).AsByte();

        if (taps >= 6)
        {
            Vector128<byte> one = Vector128.Create((byte)1);
            m = Max(inner, Max(AbsDiff(p2, p0), AbsDiff(q2, q0)));
            if (taps >= 8)
            {
                m = Max(m, Max(AbsDiff(e.p3, p0), AbsDiff(e.q3, q0)));
            }
            Vector128<byte> flat = Le(m, one) & mask;
            if (Any(flat, count))
            {
                Vector128<short> p2_l = Lo16(p2), p2_h = wide ? Hi16(p2) : default;
                Vector128<short> p1_l = Lo16(p1), p1_h = wide ? Hi16(p1) : default;
                Vector128<short> p0_l = Lo16(p0), p0_h = wide ? Hi16(p0) : default;
                Vector128<short> q0_l = Lo16(q0), q0_h = wide ? Hi16(q0) : default;
                Vector128<short> q1_l = Lo16(q1), q1_h = wide ? Hi16(q1) : default;
                Vector128<short> q2_l = Lo16(q2), q2_h = wide ? Hi16(q2) : default;
                if (taps == 6)
                {
                    Vector128<short> s6_l = p2_l + p2_l + p2_l + p1_l + p1_l + p0_l + p0_l + q0_l + Vector128.Create((short)4);
                    Vector128<short> s6_h = wide ? p2_h + p2_h + p2_h + p1_h + p1_h + p0_h + p0_h + q0_h + Vector128.Create((short)4) : default;
                    op1 = Vector128.ConditionalSelect(flat, Out(s6_l, s6_h, 3, wide), op1);
                    s6_l += q0_l + q1_l - p2_l - p2_l;
                    s6_h = wide ? s6_h + q0_h + q1_h - p2_h - p2_h : default;
                    op0 = Vector128.ConditionalSelect(flat, Out(s6_l, s6_h, 3, wide), op0);
                    s6_l += q1_l + q2_l - p2_l - p1_l;
                    s6_h = wide ? s6_h + q1_h + q2_h - p2_h - p1_h : default;
                    oq0 = Vector128.ConditionalSelect(flat, Out(s6_l, s6_h, 3, wide), oq0);
                    s6_l += q2_l + q2_l - p1_l - p0_l;
                    s6_h = wide ? s6_h + q2_h + q2_h - p1_h - p0_h : default;
                    oq1 = Vector128.ConditionalSelect(flat, Out(s6_l, s6_h, 3, wide), oq1);
                }
                else
                {
                    Vector128<short> p3_l = Lo16(e.p3), p3_h = wide ? Hi16(e.p3) : default;
                    Vector128<short> q3_l = Lo16(e.q3), q3_h = wide ? Hi16(e.q3) : default;
                    Vector128<byte> op2 = p2, oq2 = q2;
                    Vector128<short> s8_l = p3_l + p3_l + p3_l + p2_l + p2_l + p1_l + p0_l + q0_l + Vector128.Create((short)4);
                    Vector128<short> s8_h = wide ? p3_h + p3_h + p3_h + p2_h + p2_h + p1_h + p0_h + q0_h + Vector128.Create((short)4) : default;
                    op2 = Vector128.ConditionalSelect(flat, Out(s8_l, s8_h, 3, wide), op2);
                    s8_l += p1_l + q1_l - p3_l - p2_l;
                    s8_h = wide ? s8_h + p1_h + q1_h - p3_h - p2_h : default;
                    op1 = Vector128.ConditionalSelect(flat, Out(s8_l, s8_h, 3, wide), op1);
                    s8_l += p0_l + q2_l - p3_l - p1_l;
                    s8_h = wide ? s8_h + p0_h + q2_h - p3_h - p1_h : default;
                    op0 = Vector128.ConditionalSelect(flat, Out(s8_l, s8_h, 3, wide), op0);
                    s8_l += q0_l + q3_l - p3_l - p0_l;
                    s8_h = wide ? s8_h + q0_h + q3_h - p3_h - p0_h : default;
                    oq0 = Vector128.ConditionalSelect(flat, Out(s8_l, s8_h, 3, wide), oq0);
                    s8_l += q1_l + q3_l - p2_l - q0_l;
                    s8_h = wide ? s8_h + q1_h + q3_h - p2_h - q0_h : default;
                    oq1 = Vector128.ConditionalSelect(flat, Out(s8_l, s8_h, 3, wide), oq1);
                    s8_l += q2_l + q3_l - p1_l - q1_l;
                    s8_h = wide ? s8_h + q2_h + q3_h - p1_h - q1_h : default;
                    oq2 = Vector128.ConditionalSelect(flat, Out(s8_l, s8_h, 3, wide), oq2);
                    if (taps == 14)
                    {
                        m = Max(Max(AbsDiff(e.p6, p0), AbsDiff(e.q6, q0)), Max(Max(AbsDiff(e.p5, p0), AbsDiff(e.q5, q0)), Max(AbsDiff(e.p4, p0), AbsDiff(e.q4, q0))));
                        Vector128<byte> flat2 = Le(m, one) & flat;
                        if (Any(flat2, count))
                        {
                            Vector128<short> p6_l = Lo16(e.p6), p6_h = wide ? Hi16(e.p6) : default;
                            Vector128<short> p5_l = Lo16(e.p5), p5_h = wide ? Hi16(e.p5) : default;
                            Vector128<short> p4_l = Lo16(e.p4), p4_h = wide ? Hi16(e.p4) : default;
                            Vector128<short> q4_l = Lo16(e.q4), q4_h = wide ? Hi16(e.q4) : default;
                            Vector128<short> q5_l = Lo16(e.q5), q5_h = wide ? Hi16(e.q5) : default;
                            Vector128<short> q6_l = Lo16(e.q6), q6_h = wide ? Hi16(e.q6) : default;
                            Vector128<short> s14_l = p6_l * (short)7 + p5_l + p5_l + p4_l + p4_l + p3_l + p2_l + p1_l + p0_l + q0_l + Vector128.Create((short)8);
                            Vector128<short> s14_h = wide ? p6_h * (short)7 + p5_h + p5_h + p4_h + p4_h + p3_h + p2_h + p1_h + p0_h + q0_h + Vector128.Create((short)8) : default;
                            e.p5 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), e.p5);
                            s14_l += p3_l + q1_l - p6_l - p6_l;
                            s14_h = wide ? s14_h + p3_h + q1_h - p6_h - p6_h : default;
                            e.p4 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), e.p4);
                            s14_l += p2_l + q2_l - p6_l - p5_l;
                            s14_h = wide ? s14_h + p2_h + q2_h - p6_h - p5_h : default;
                            e.p3 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), e.p3);
                            s14_l += p1_l + q3_l - p6_l - p4_l;
                            s14_h = wide ? s14_h + p1_h + q3_h - p6_h - p4_h : default;
                            op2 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), op2);
                            s14_l += p0_l + q4_l - p6_l - p3_l;
                            s14_h = wide ? s14_h + p0_h + q4_h - p6_h - p3_h : default;
                            op1 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), op1);
                            s14_l += q0_l + q5_l - p6_l - p2_l;
                            s14_h = wide ? s14_h + q0_h + q5_h - p6_h - p2_h : default;
                            op0 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), op0);
                            s14_l += q1_l + q6_l - p6_l - p1_l;
                            s14_h = wide ? s14_h + q1_h + q6_h - p6_h - p1_h : default;
                            oq0 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), oq0);
                            s14_l += q2_l + q6_l - p5_l - p0_l;
                            s14_h = wide ? s14_h + q2_h + q6_h - p5_h - p0_h : default;
                            oq1 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), oq1);
                            s14_l += q3_l + q6_l - p4_l - q0_l;
                            s14_h = wide ? s14_h + q3_h + q6_h - p4_h - q0_h : default;
                            oq2 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), oq2);
                            s14_l += q4_l + q6_l - p3_l - q1_l;
                            s14_h = wide ? s14_h + q4_h + q6_h - p3_h - q1_h : default;
                            e.q3 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), e.q3);
                            s14_l += q5_l + q6_l - p2_l - q2_l;
                            s14_h = wide ? s14_h + q5_h + q6_h - p2_h - q2_h : default;
                            e.q4 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), e.q4);
                            s14_l += q6_l + q6_l - p1_l - q3_l;
                            s14_h = wide ? s14_h + q6_h + q6_h - p1_h - q3_h : default;
                            e.q5 = Vector128.ConditionalSelect(flat2, Out(s14_l, s14_h, 4, wide), e.q5);
                        }
                    }
                    e.p2 = op2;
                    e.q2 = oq2;
                }
            }
        }
        e.p1 = op1;
        e.p0 = op0;
        e.q0 = oq0;
        e.q1 = oq1;
    }

    // ---- across a horizontal edge ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> LoadRow(uint8_t* p, int count) => count == 16 ? Load16(p) : count == 8 ? Load8(p) : Load4(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRow(uint8_t* p, Vector128<byte> v, int count)
    {
        if (count == 16)
        {
            v.Store(p);
        }
        else if (count == 8)
        {
            Store8(p, v);
        }
        else
        {
            Store4(p, v);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Horizontal(uint8_t* s, nint p, int taps, int count, Limits l)
    {
        Edge e = default;
        e.p1 = LoadRow(s - 2 * p, count); e.p0 = LoadRow(s - p, count); e.q0 = LoadRow(s, count); e.q1 = LoadRow(s + p, count);
        if (taps >= 6)
        {
            e.p2 = LoadRow(s - 3 * p, count); e.q2 = LoadRow(s + 2 * p, count);
        }
        if (taps >= 8)
        {
            e.p3 = LoadRow(s - 4 * p, count); e.q3 = LoadRow(s + 3 * p, count);
        }
        if (taps == 14)
        {
            e.p6 = LoadRow(s - 7 * p, count); e.p5 = LoadRow(s - 6 * p, count); e.p4 = LoadRow(s - 5 * p, count);
            e.q4 = LoadRow(s + 4 * p, count); e.q5 = LoadRow(s + 5 * p, count); e.q6 = LoadRow(s + 6 * p, count);
        }
        Filter(ref e, taps, count, l);
        StoreRow(s - 2 * p, e.p1, count); StoreRow(s - p, e.p0, count); StoreRow(s, e.q0, count); StoreRow(s + p, e.q1, count);
        if (taps >= 8)
        {
            StoreRow(s - 3 * p, e.p2, count); StoreRow(s + 2 * p, e.q2, count);
        }
        if (taps == 14)
        {
            StoreRow(s - 6 * p, e.p5, count); StoreRow(s - 5 * p, e.p4, count); StoreRow(s - 4 * p, e.p3, count);
            StoreRow(s + 3 * p, e.q3, count); StoreRow(s + 4 * p, e.q4, count); StoreRow(s + 5 * p, e.q5, count);
        }
    }

    // ---- across a vertical edge ----

    /// <summary>4 or 8 rows of 8 bytes to 8 columns: c0 has columns 0 and 1 in its halves, and so on.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Columns8(uint8_t* s, nint p, int rows, out Vector128<byte> c0, out Vector128<byte> c1, out Vector128<byte> c2, out Vector128<byte> c3)
    {
        Vector128<byte> a0 = Zip8Lo(Load8(s), Load8(s + p)), a1 = Zip8Lo(Load8(s + 2 * p), Load8(s + 3 * p)), a2 = default, a3 = default;
        if (rows == 8)
        {
            s += 4 * p;
            a2 = Zip8Lo(Load8(s), Load8(s + p));
            a3 = Zip8Lo(Load8(s + 2 * p), Load8(s + 3 * p));
        }
        Vector128<byte> b0 = Zip16Lo(a0, a1), b1 = Zip16Hi(a0, a1), b2 = Zip16Lo(a2, a3), b3 = Zip16Hi(a2, a3);
        c0 = Zip32Lo(b0, b2);
        c1 = Zip32Hi(b0, b2);
        c2 = Zip32Lo(b1, b3);
        c3 = Zip32Hi(b1, b3);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadColumns(uint8_t* s, nint p, int count, ref Vector128<byte> c0, ref Vector128<byte> c1, ref Vector128<byte> c2, ref Vector128<byte> c3,
        ref Vector128<byte> c4, ref Vector128<byte> c5, ref Vector128<byte> c6, ref Vector128<byte> c7)
    {
        Columns8(s, p, count == 4 ? 4 : 8, out Vector128<byte> a0, out Vector128<byte> a1, out Vector128<byte> a2, out Vector128<byte> a3);
        Vector128<byte> b0 = default, b1 = default, b2 = default, b3 = default;
        if (count == 16)
        {
            Columns8(s + 8 * p, p, 8, out b0, out b1, out b2, out b3);
        }
        c0 = Zip64Lo(a0, b0); c1 = Zip64Hi(a0, b0); c2 = Zip64Lo(a1, b1); c3 = Zip64Hi(a1, b1);
        c4 = Zip64Lo(a2, b2); c5 = Zip64Hi(a2, b2); c6 = Zip64Lo(a3, b3); c7 = Zip64Hi(a3, b3);
    }

    /// <summary>8 columns back to count rows of 8 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreColumns(uint8_t* s, nint p, int count, Vector128<byte> c0, Vector128<byte> c1, Vector128<byte> c2, Vector128<byte> c3,
        Vector128<byte> c4, Vector128<byte> c5, Vector128<byte> c6, Vector128<byte> c7)
    {
        for (int h = 0; h < (count == 16 ? 2 : 1); h++)
        {
            Vector128<byte> a0 = h == 0 ? Zip8Lo(c0, c1) : Zip8Hi(c0, c1), a1 = h == 0 ? Zip8Lo(c2, c3) : Zip8Hi(c2, c3);
            Vector128<byte> a2 = h == 0 ? Zip8Lo(c4, c5) : Zip8Hi(c4, c5), a3 = h == 0 ? Zip8Lo(c6, c7) : Zip8Hi(c6, c7);
            Vector128<byte> b0 = Zip16Lo(a0, a1), b2 = Zip16Lo(a2, a3);
            Vector128<byte> d0 = Zip32Lo(b0, b2), d1 = Zip32Hi(b0, b2);
            Store8(s, d0); Store8Hi(s + p, d0); Store8(s + 2 * p, d1); Store8Hi(s + 3 * p, d1);
            if (count == 4)
            {
                return;
            }
            Vector128<byte> b1 = Zip16Hi(a0, a1), b3 = Zip16Hi(a2, a3);
            s += 4 * p;
            d0 = Zip32Lo(b1, b3);
            d1 = Zip32Hi(b1, b3);
            Store8(s, d0); Store8Hi(s + p, d0); Store8(s + 2 * p, d1); Store8Hi(s + 3 * p, d1);
            s += 4 * p;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Vertical(uint8_t* s, nint p, int taps, int count, Limits l)
    {
        Edge e = default;
        Vector128<byte> a = default, b = default;
        if (taps == 14)
        {
            LoadColumns(s - 8, p, count, ref a, ref e.p6, ref e.p5, ref e.p4, ref e.p3, ref e.p2, ref e.p1, ref e.p0);
            LoadColumns(s, p, count, ref e.q0, ref e.q1, ref e.q2, ref e.q3, ref e.q4, ref e.q5, ref e.q6, ref b);
            Filter(ref e, taps, count, l);
            StoreColumns(s - 8, p, count, a, e.p6, e.p5, e.p4, e.p3, e.p2, e.p1, e.p0);
            StoreColumns(s, p, count, e.q0, e.q1, e.q2, e.q3, e.q4, e.q5, e.q6, b);
            return;
        }
        LoadColumns(s - 4, p, count, ref e.p3, ref e.p2, ref e.p1, ref e.p0, ref e.q0, ref e.q1, ref e.q2, ref e.q3);
        Filter(ref e, taps, count, l);
        if (taps == 8)
        {
            StoreColumns(s - 4, p, count, e.p3, e.p2, e.p1, e.p0, e.q0, e.q1, e.q2, e.q3);
            return;
        }
        // Only p1 to q1 can have changed.
        s -= 2;
        for (int h = 0; h < (count == 16 ? 2 : 1); h++)
        {
            Vector128<byte> a0 = h == 0 ? Zip8Lo(e.p1, e.p0) : Zip8Hi(e.p1, e.p0), a1 = h == 0 ? Zip8Lo(e.q0, e.q1) : Zip8Hi(e.q0, e.q1);
            for (int k = 0; k < (count == 4 ? 1 : 2); k++)
            {
                Vector128<uint> v = (k == 0 ? Zip16Lo(a0, a1) : Zip16Hi(a0, a1)).AsUInt32();
                Unsafe.WriteUnaligned(s, v.GetElement(0));
                Unsafe.WriteUnaligned(s + p, v.GetElement(1));
                Unsafe.WriteUnaligned(s + 2 * p, v.GetElement(2));
                Unsafe.WriteUnaligned(s + 3 * p, v.GetElement(3));
                s += 4 * p;
            }
        }
    }

    // ---- the entries ----

    // At a blimit of 255 the edge sum, which saturates there, would pass where C's does not.

    internal static void aom_lpf_horizontal_4_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!aom_simd || *blimit == 255)
        {
            aom_lpf_horizontal_4_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Horizontal(s, pitch, 4, 4, new Limits(blimit, limit, thresh));
    }

    internal static void aom_lpf_horizontal_4_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!aom_simd || *blimit0 == 255 || *blimit1 == 255)
        {
            aom_lpf_horizontal_4_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Horizontal(s, pitch, 4, 8, new Limits(blimit0, limit0, thresh0, blimit1, limit1, thresh1));
    }

    internal static void aom_lpf_horizontal_4_quad_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0)
    {
        if (!aom_simd || *blimit0 == 255)
        {
            aom_lpf_horizontal_4_quad_c(s, pitch, blimit0, limit0, thresh0);
            return;
        }
        Horizontal(s, pitch, 4, 16, new Limits(blimit0, limit0, thresh0));
    }

    internal static void aom_lpf_horizontal_6_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!aom_simd || *blimit == 255)
        {
            aom_lpf_horizontal_6_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Horizontal(s, pitch, 6, 4, new Limits(blimit, limit, thresh));
    }

    internal static void aom_lpf_horizontal_6_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!aom_simd || *blimit0 == 255 || *blimit1 == 255)
        {
            aom_lpf_horizontal_6_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Horizontal(s, pitch, 6, 8, new Limits(blimit0, limit0, thresh0, blimit1, limit1, thresh1));
    }

    internal static void aom_lpf_horizontal_6_quad_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0)
    {
        if (!aom_simd || *blimit0 == 255)
        {
            aom_lpf_horizontal_6_quad_c(s, pitch, blimit0, limit0, thresh0);
            return;
        }
        Horizontal(s, pitch, 6, 16, new Limits(blimit0, limit0, thresh0));
    }

    internal static void aom_lpf_horizontal_8_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!aom_simd || *blimit == 255)
        {
            aom_lpf_horizontal_8_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Horizontal(s, pitch, 8, 4, new Limits(blimit, limit, thresh));
    }

    internal static void aom_lpf_horizontal_8_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!aom_simd || *blimit0 == 255 || *blimit1 == 255)
        {
            aom_lpf_horizontal_8_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Horizontal(s, pitch, 8, 8, new Limits(blimit0, limit0, thresh0, blimit1, limit1, thresh1));
    }

    internal static void aom_lpf_horizontal_8_quad_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0)
    {
        if (!aom_simd || *blimit0 == 255)
        {
            aom_lpf_horizontal_8_quad_c(s, pitch, blimit0, limit0, thresh0);
            return;
        }
        Horizontal(s, pitch, 8, 16, new Limits(blimit0, limit0, thresh0));
    }

    internal static void aom_lpf_horizontal_14_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!aom_simd || *blimit == 255)
        {
            aom_lpf_horizontal_14_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Horizontal(s, pitch, 14, 4, new Limits(blimit, limit, thresh));
    }

    internal static void aom_lpf_horizontal_14_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!aom_simd || *blimit0 == 255 || *blimit1 == 255)
        {
            aom_lpf_horizontal_14_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Horizontal(s, pitch, 14, 8, new Limits(blimit0, limit0, thresh0, blimit1, limit1, thresh1));
    }

    internal static void aom_lpf_horizontal_14_quad_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0)
    {
        if (!aom_simd || *blimit0 == 255)
        {
            aom_lpf_horizontal_14_quad_c(s, pitch, blimit0, limit0, thresh0);
            return;
        }
        Horizontal(s, pitch, 14, 16, new Limits(blimit0, limit0, thresh0));
    }

    internal static void aom_lpf_vertical_4_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!aom_simd || *blimit == 255)
        {
            aom_lpf_vertical_4_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vertical(s, pitch, 4, 4, new Limits(blimit, limit, thresh));
    }

    internal static void aom_lpf_vertical_4_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!aom_simd || *blimit0 == 255 || *blimit1 == 255)
        {
            aom_lpf_vertical_4_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Vertical(s, pitch, 4, 8, new Limits(blimit0, limit0, thresh0, blimit1, limit1, thresh1));
    }

    internal static void aom_lpf_vertical_4_quad_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0)
    {
        if (!aom_simd || *blimit0 == 255)
        {
            aom_lpf_vertical_4_quad_c(s, pitch, blimit0, limit0, thresh0);
            return;
        }
        Vertical(s, pitch, 4, 16, new Limits(blimit0, limit0, thresh0));
    }

    internal static void aom_lpf_vertical_6_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!aom_simd || *blimit == 255)
        {
            aom_lpf_vertical_6_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vertical(s, pitch, 6, 4, new Limits(blimit, limit, thresh));
    }

    internal static void aom_lpf_vertical_6_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!aom_simd || *blimit0 == 255 || *blimit1 == 255)
        {
            aom_lpf_vertical_6_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Vertical(s, pitch, 6, 8, new Limits(blimit0, limit0, thresh0, blimit1, limit1, thresh1));
    }

    internal static void aom_lpf_vertical_6_quad_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0)
    {
        if (!aom_simd || *blimit0 == 255)
        {
            aom_lpf_vertical_6_quad_c(s, pitch, blimit0, limit0, thresh0);
            return;
        }
        Vertical(s, pitch, 6, 16, new Limits(blimit0, limit0, thresh0));
    }

    internal static void aom_lpf_vertical_8_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!aom_simd || *blimit == 255)
        {
            aom_lpf_vertical_8_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vertical(s, pitch, 8, 4, new Limits(blimit, limit, thresh));
    }

    internal static void aom_lpf_vertical_8_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!aom_simd || *blimit0 == 255 || *blimit1 == 255)
        {
            aom_lpf_vertical_8_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Vertical(s, pitch, 8, 8, new Limits(blimit0, limit0, thresh0, blimit1, limit1, thresh1));
    }

    internal static void aom_lpf_vertical_8_quad_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0)
    {
        if (!aom_simd || *blimit0 == 255)
        {
            aom_lpf_vertical_8_quad_c(s, pitch, blimit0, limit0, thresh0);
            return;
        }
        Vertical(s, pitch, 8, 16, new Limits(blimit0, limit0, thresh0));
    }

    internal static void aom_lpf_vertical_14_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!aom_simd || *blimit == 255)
        {
            aom_lpf_vertical_14_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vertical(s, pitch, 14, 4, new Limits(blimit, limit, thresh));
    }

    internal static void aom_lpf_vertical_14_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!aom_simd || *blimit0 == 255 || *blimit1 == 255)
        {
            aom_lpf_vertical_14_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Vertical(s, pitch, 14, 8, new Limits(blimit0, limit0, thresh0, blimit1, limit1, thresh1));
    }

    internal static void aom_lpf_vertical_14_quad_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0)
    {
        if (!aom_simd || *blimit0 == 255)
        {
            aom_lpf_vertical_14_quad_c(s, pitch, blimit0, limit0, thresh0);
            return;
        }
        Vertical(s, pitch, 14, 16, new Limits(blimit0, limit0, thresh0));
    }
}
