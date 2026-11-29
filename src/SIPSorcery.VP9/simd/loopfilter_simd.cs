//-----------------------------------------------------------------------------
// Filename: loopfilter_simd.cs
//
// Description: SIMD forms of vpx_dsp/loopfilter.c: the 4, 8 and 16 wide loop
// filters across horizontal edges (16 pixels of a row to a vector) and across
// vertical edges (the rows transposed into columns, filtered the same way and
// transposed back), single and dual.
//
// Exactness: the masks and filter4 work in bytes as C's int8 arithmetic does:
// a difference C clamps to int8 is a saturating byte subtraction, and C's
// clamp(filter + 3 * (qs0 - ps0)) is the saturating chain filter + w + w + w
// (with w the clamped difference, the chain saturates exactly when the sum
// would). The edge test |p0 - q0| * 2 + |p1 - q1| / 2 > blimit saturates at
// 255, so a blimit of 255 runs the C kernel. The 7 and 15 tap filters are sums
// in 16-bit lanes (at most 16 * 255 + 8). Each lane takes the 15 tap result
// where C would (flat2, flat and mask), else the 7 tap (flat and mask), else
// filter4's, all from the pixels as they were.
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
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using static SIPSorcery.VP9.simd;

namespace SIPSorcery.VP9;

internal static unsafe class loopfilter_simd
{
    /// <summary>The byte interleaves the transposes need: SSE2's unpacks or AdvSimd's zips.</summary>
    private static readonly bool s_on = vpx_simd && (Sse2.IsSupported || AdvSimd.Arm64.IsSupported);

    /// <summary>
    /// The vectors of stack a filter call uses: the 16 rows or columns, Filter's 80 and, across a
    /// vertical edge, the 16 rows loaded and the transposes' 32. Only the entry points allocate
    /// (the JIT does not inline a method that does), so the helpers inline with the taps and
    /// width constant.
    /// </summary>
    private const int SCRATCH = 144;

    // ---- byte helpers ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> SubSatU(Vector128<byte> a, Vector128<byte> b) =>
        Sse2.IsSupported ? Sse2.SubtractSaturate(a, b) : AdvSimd.SubtractSaturate(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> AddSatU(Vector128<byte> a, Vector128<byte> b) =>
        Sse2.IsSupported ? Sse2.AddSaturate(a, b) : AdvSimd.AddSaturate(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<sbyte> SubSatS(Vector128<sbyte> a, Vector128<sbyte> b) =>
        Sse2.IsSupported ? Sse2.SubtractSaturate(a, b) : AdvSimd.SubtractSaturate(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<sbyte> AddSatS(Vector128<sbyte> a, Vector128<sbyte> b) =>
        Sse2.IsSupported ? Sse2.AddSaturate(a, b) : AdvSimd.AddSaturate(a, b);

    /// <summary>|a - b| of bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> AbsDiff(Vector128<byte> a, Vector128<byte> b) => SubSatU(a, b) | SubSatU(b, a);

    /// <summary>All ones where x &lt;= lim (unsigned).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Le(Vector128<byte> x, Vector128<byte> lim) => Vector128.Equals(SubSatU(x, lim), Vector128<byte>.Zero);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> ShrU(Vector128<byte> v, int n) =>
        Vector128.ShiftRightLogical(v.AsUInt16(), n).AsByte() & Vector128.Create((byte)(0xFF >> n));

    /// <summary>The arithmetic shift of signed bytes: ((x + 128) >> n) - (128 >> n).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<sbyte> Sra(Vector128<sbyte> v, int n) =>
        (ShrU((v ^ Vector128.Create(unchecked((sbyte)0x80))).AsByte(), n) - Vector128.Create((byte)(0x80 >> n))).AsSByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Zip8Lo(Vector128<byte> a, Vector128<byte> b) =>
        Sse2.IsSupported ? Sse2.UnpackLow(a, b) : AdvSimd.Arm64.ZipLow(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Zip8Hi(Vector128<byte> a, Vector128<byte> b) =>
        Sse2.IsSupported ? Sse2.UnpackHigh(a, b) : AdvSimd.Arm64.ZipHigh(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Zip16Lo(Vector128<byte> a, Vector128<byte> b) =>
        (Sse2.IsSupported ? Sse2.UnpackLow(a.AsUInt16(), b.AsUInt16()) : AdvSimd.Arm64.ZipLow(a.AsUInt16(), b.AsUInt16())).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Zip16Hi(Vector128<byte> a, Vector128<byte> b) =>
        (Sse2.IsSupported ? Sse2.UnpackHigh(a.AsUInt16(), b.AsUInt16()) : AdvSimd.Arm64.ZipHigh(a.AsUInt16(), b.AsUInt16())).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Zip32Lo(Vector128<byte> a, Vector128<byte> b) =>
        (Sse2.IsSupported ? Sse2.UnpackLow(a.AsUInt32(), b.AsUInt32()) : AdvSimd.Arm64.ZipLow(a.AsUInt32(), b.AsUInt32())).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Zip32Hi(Vector128<byte> a, Vector128<byte> b) =>
        (Sse2.IsSupported ? Sse2.UnpackHigh(a.AsUInt32(), b.AsUInt32()) : AdvSimd.Arm64.ZipHigh(a.AsUInt32(), b.AsUInt32())).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Zip64Lo(Vector128<byte> a, Vector128<byte> b) =>
        (Sse2.IsSupported ? Sse2.UnpackLow(a.AsUInt64(), b.AsUInt64()) : AdvSimd.Arm64.ZipLow(a.AsUInt64(), b.AsUInt64())).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Zip64Hi(Vector128<byte> a, Vector128<byte> b) =>
        (Sse2.IsSupported ? Sse2.UnpackHigh(a.AsUInt64(), b.AsUInt64()) : AdvSimd.Arm64.ZipHigh(a.AsUInt64(), b.AsUInt64())).AsByte();

    // ---- transposes ----

    /// <summary>
    /// The last two stages of a byte transpose: b[0..3] hold 4 columns as 32-bit lanes, b[i] rows
    /// 4i to 4i + 3; c[0..3] get the columns, a lane a row.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Columns4(Vector128<byte>* b, Vector128<byte>* c)
    {
        Vector128<byte> c0 = Zip32Lo(b[0], b[1]), c1 = Zip32Lo(b[2], b[3]);
        Vector128<byte> c2 = Zip32Hi(b[0], b[1]), c3 = Zip32Hi(b[2], b[3]);
        c[0] = Zip64Lo(c0, c1);
        c[1] = Zip64Hi(c0, c1);
        c[2] = Zip64Lo(c2, c3);
        c[3] = Zip64Hi(c2, c3);
    }

    /// <summary>
    /// 16 rows of 16 bytes to 16 columns: c[j] lane i is r[i] lane j (its own inverse). t is 32
    /// vectors of scratch.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose16(Vector128<byte>* r, Vector128<byte>* c, Vector128<byte>* t)
    {
        Vector128<byte>* a = t, b = t + 16;
        for (int i = 0; i < 8; i++)
        {
            a[i] = Zip8Lo(r[2 * i], r[2 * i + 1]);
            a[i + 8] = Zip8Hi(r[2 * i], r[2 * i + 1]);
        }
        for (int h = 0; h < 16; h += 8)
        {
            for (int i = 0; i < 4; i++)
            {
                b[h + i] = Zip16Lo(a[h + 2 * i], a[h + 2 * i + 1]);
                b[h + 4 + i] = Zip16Hi(a[h + 2 * i], a[h + 2 * i + 1]);
            }
        }
        for (int g = 0; g < 16; g += 4)
        {
            Columns4(b + g, c + g);
        }
    }

    /// <summary>16 rows of 8 bytes (the low halves of r) to 8 columns of 16 lanes. t is 16 vectors of scratch.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Transpose8Columns(Vector128<byte>* r, Vector128<byte>* c, Vector128<byte>* t)
    {
        Vector128<byte>* a = t, b = t + 8;
        for (int i = 0; i < 8; i++)
        {
            a[i] = Zip8Lo(r[2 * i], r[2 * i + 1]);
        }
        for (int i = 0; i < 4; i++)
        {
            b[i] = Zip16Lo(a[2 * i], a[2 * i + 1]);
            b[4 + i] = Zip16Hi(a[2 * i], a[2 * i + 1]);
        }
        Columns4(b, c);
        Columns4(b + 4, c + 4);
    }

    /// <summary>8 columns of 16 lanes back to rows of 8 bytes, stored at s (the first n rows).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRows8(Vector128<byte>* c, uint8_t* s, int pitch, int n)
    {
        for (int h = 0; h < 2; h++)
        {
            if (h * 8 >= n)
            {
                break;
            }
            // a lane i of a[k] is (c[2k][i], c[2k + 1][i]) for the rows of this half.
            Vector128<byte> a0 = h == 0 ? Zip8Lo(c[0], c[1]) : Zip8Hi(c[0], c[1]);
            Vector128<byte> a1 = h == 0 ? Zip8Lo(c[2], c[3]) : Zip8Hi(c[2], c[3]);
            Vector128<byte> a2 = h == 0 ? Zip8Lo(c[4], c[5]) : Zip8Hi(c[4], c[5]);
            Vector128<byte> a3 = h == 0 ? Zip8Lo(c[6], c[7]) : Zip8Hi(c[6], c[7]);
            Vector128<byte> b0 = Zip16Lo(a0, a1), b1 = Zip16Hi(a0, a1), b2 = Zip16Lo(a2, a3), b3 = Zip16Hi(a2, a3);
            Vector128<byte> d0 = Zip32Lo(b0, b2), d1 = Zip32Hi(b0, b2), d2 = Zip32Lo(b1, b3), d3 = Zip32Hi(b1, b3);
            uint8_t* p = s + h * 8 * pitch;
            Store8(p, d0);
            Store8Hi(p + pitch, d0);
            Store8(p + 2 * pitch, d1);
            Store8Hi(p + 3 * pitch, d1);
            Store8(p + 4 * pitch, d2);
            Store8Hi(p + 5 * pitch, d2);
            Store8(p + 6 * pitch, d3);
            Store8Hi(p + 7 * pitch, d3);
        }
    }

    // ---- the filters ----

    /// <summary>filter8's 7 taps for one half: o[5..10] (op2 to oq2) from x[4..11] (p3 to q3).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Taps7(Vector128<short>* x, Vector128<short>* o)
    {
        Vector128<short> p3 = x[4], p2 = x[5], p1 = x[6], p0 = x[7], q0 = x[8], q1 = x[9], q2 = x[10], q3 = x[11];
        Vector128<short> s = p3 + p3 + p3 + p2 + p2 + p1 + p0 + q0 + Vector128.Create((short)4);
        o[5] = Vector128.ShiftRightLogical(s, 3);
        s += q1 + p1 - p3 - p2;
        o[6] = Vector128.ShiftRightLogical(s, 3);
        s += q2 + p0 - p3 - p1;
        o[7] = Vector128.ShiftRightLogical(s, 3);
        s += q3 + q0 - p3 - p0;
        o[8] = Vector128.ShiftRightLogical(s, 3);
        s += q3 + q1 - p2 - q0;
        o[9] = Vector128.ShiftRightLogical(s, 3);
        s += q3 + q2 - p1 - q1;
        o[10] = Vector128.ShiftRightLogical(s, 3);
    }

    /// <summary>filter16's 15 taps for one half: o[1..14] (op6 to oq6) from x[0..15] (p7 to q7).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Taps15(Vector128<short>* x, Vector128<short>* o)
    {
        Vector128<short> p7 = x[0];
        Vector128<short> s = p7 * (short)7 + x[1] + x[1] + x[2] + x[3] + x[4] + x[5] + x[6] + x[7] + x[8] + Vector128.Create((short)8);
        o[1] = Vector128.ShiftRightLogical(s, 4);
        // op5 to op0: drop p7 and the tap that was doubled, double the next, add the next q.
        for (int k = 2; k <= 7; k++)
        {
            s += x[k] + x[k + 7] - p7 - x[k - 1];
            o[k] = Vector128.ShiftRightLogical(s, 4);
        }
        // oq0 to oq6: drop the p furthest out and the tap that was doubled, double the next, add q7.
        Vector128<short> q7 = x[15];
        for (int k = 8; k <= 14; k++)
        {
            s += x[k] + q7 - x[k - 8] - x[k - 1];
            o[k] = Vector128.ShiftRightLogical(s, 4);
        }
    }

    /// <summary>
    /// The loop filter across an edge: v[0..15] are p7 to q7 (v[4..11] p3 to q3 for the 4 and 8
    /// tap filters), 16 pixels to a vector or the low 8 if not <paramref name="wide"/>; the
    /// filtered values replace them. t is 80 vectors of scratch.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Filter(Vector128<byte>* v, int taps, bool wide, Vector128<byte> blimit, Vector128<byte> limit, Vector128<byte> thresh, Vector128<byte>* t)
    {
        Vector128<byte> p3 = v[4], p2 = v[5], p1 = v[6], p0 = v[7], q0 = v[8], q1 = v[9], q2 = v[10], q3 = v[11];
        Vector128<byte> ap1 = AbsDiff(p1, p0), aq1 = AbsDiff(q1, q0);
        Vector128<byte> m = Vector128.Max(Vector128.Max(Vector128.Max(AbsDiff(p3, p2), AbsDiff(p2, p1)), Vector128.Max(ap1, aq1)),
            Vector128.Max(AbsDiff(q2, q1), AbsDiff(q3, q2)));
        Vector128<byte> a0 = AbsDiff(p0, q0);
        Vector128<byte> edge = AddSatU(AddSatU(a0, a0), ShrU(AbsDiff(p1, q1), 1));
        Vector128<byte> mask = Le(m, limit) & Le(edge, blimit);
        Vector128<byte> hev = ~Le(Vector128.Max(ap1, aq1), thresh);

        // filter4
        Vector128<sbyte> k80 = Vector128.Create(unchecked((sbyte)0x80));
        Vector128<sbyte> ps1 = p1.AsSByte() ^ k80, ps0 = p0.AsSByte() ^ k80, qs0 = q0.AsSByte() ^ k80, qs1 = q1.AsSByte() ^ k80;
        Vector128<sbyte> f = SubSatS(ps1, qs1) & hev.AsSByte();
        Vector128<sbyte> w = SubSatS(qs0, ps0);
        f = AddSatS(AddSatS(AddSatS(f, w), w), w) & mask.AsSByte();
        Vector128<sbyte> f1 = Sra(AddSatS(f, Vector128.Create((sbyte)4)), 3);
        Vector128<sbyte> f2 = Sra(AddSatS(f, Vector128.Create((sbyte)3)), 3);
        Vector128<sbyte> f3 = Sra(f1 + Vector128.Create((sbyte)1), 1) & ~hev.AsSByte();
        Vector128<byte>* o = t;
        for (int i = 0; i < 16; i++)
        {
            o[i] = v[i];
        }
        o[6] = (AddSatS(ps1, f3) ^ k80).AsByte();
        o[7] = (AddSatS(ps0, f2) ^ k80).AsByte();
        o[8] = (SubSatS(qs0, f1) ^ k80).AsByte();
        o[9] = (SubSatS(qs1, f3) ^ k80).AsByte();

        if (taps >= 8)
        {
            Vector128<byte> one = Vector128.Create((byte)1);
            Vector128<byte> flat = Le(Vector128.Max(Vector128.Max(Vector128.Max(ap1, aq1), Vector128.Max(AbsDiff(p2, p0), AbsDiff(q2, q0))),
                Vector128.Max(AbsDiff(p3, p0), AbsDiff(q3, q0))), one) & mask;
            if (wide ? flat != Vector128<byte>.Zero : flat.AsUInt64().ToScalar() != 0)
            {
                int lo = taps == 16 ? 0 : 4, hi = taps == 16 ? 16 : 12;
                Vector128<short>* xl = (Vector128<short>*)(t + 16), xh = xl + 16, ol = xl + 32, oh = xl + 48;
                for (int i = lo; i < hi; i++)
                {
                    xl[i] = Lo16(v[i]);
                    xh[i] = wide ? Hi16(v[i]) : Vector128<short>.Zero;
                }
                Taps7(xl, ol);
                if (wide)
                {
                    Taps7(xh, oh);
                }
                for (int i = 5; i <= 10; i++)
                {
                    o[i] = Vector128.ConditionalSelect(flat, PackUs(ol[i], wide ? oh[i] : Vector128<short>.Zero), o[i]);
                }

                if (taps == 16)
                {
                    Vector128<byte> flat2 = Le(Vector128.Max(
                        Vector128.Max(Vector128.Max(AbsDiff(v[3], p0), AbsDiff(v[12], q0)), Vector128.Max(AbsDiff(v[2], p0), AbsDiff(v[13], q0))),
                        Vector128.Max(Vector128.Max(AbsDiff(v[1], p0), AbsDiff(v[14], q0)), Vector128.Max(AbsDiff(v[0], p0), AbsDiff(v[15], q0)))), one) & flat;
                    if (wide ? flat2 != Vector128<byte>.Zero : flat2.AsUInt64().ToScalar() != 0)
                    {
                        Taps15(xl, ol);
                        if (wide)
                        {
                            Taps15(xh, oh);
                        }
                        for (int i = 1; i <= 14; i++)
                        {
                            o[i] = Vector128.ConditionalSelect(flat2, PackUs(ol[i], wide ? oh[i] : Vector128<short>.Zero), o[i]);
                        }
                    }
                }
            }
        }
        int first = taps == 16 ? 1 : taps == 8 ? 5 : 6, last = taps == 16 ? 14 : taps == 8 ? 10 : 9;
        for (int i = first; i <= last; i++)
        {
            v[i] = o[i];
        }
    }

    /// <summary>A limit for 8 pixels, or for 16 with the second 8's in the high half.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Limits(uint8_t* a, uint8_t* b) => Vector128.Create(Vector64.Create(*a), Vector64.Create(*b));

    /// <summary>Filters across a horizontal edge at row s: 16 pixels if wide, else 8.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Horizontal(uint8_t* s, int pitch, int taps, bool wide, Vector128<byte> blimit, Vector128<byte> limit, Vector128<byte> thresh, Vector128<byte>* v)
    {
        int lo = taps == 16 ? 0 : 4, hi = taps == 16 ? 16 : 12;
        for (int i = lo; i < hi; i++)
        {
            v[i] = wide ? Load16(s + (i - 8) * pitch) : Load8(s + (i - 8) * pitch);
        }
        Filter(v, taps, wide, blimit, limit, thresh, v + 16);
        int first = taps == 16 ? 1 : taps == 8 ? 5 : 6, last = taps == 16 ? 14 : taps == 8 ? 10 : 9;
        for (int i = first; i <= last; i++)
        {
            if (wide)
            {
                Store16(s + (i - 8) * pitch, v[i]);
            }
            else
            {
                Store8(s + (i - 8) * pitch, v[i]);
            }
        }
    }

    /// <summary>Filters the 4 and 8 tap filters across a vertical edge at column s, for n (8 or 16) rows.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Vertical8(uint8_t* s, int pitch, int taps, int n, Vector128<byte> blimit, Vector128<byte> limit, Vector128<byte> thresh, Vector128<byte>* v)
    {
        Vector128<byte>* r = v + 96;
        for (int i = 0; i < 16; i++)
        {
            r[i] = i < n ? Load8(s - 4 + i * pitch) : Vector128<byte>.Zero;
        }
        Transpose8Columns(r, v + 4, r + 16);
        Filter(v, taps, n == 16, blimit, limit, thresh, v + 16);
        StoreRows8(v + 4, s - 4, pitch, n);
    }

    /// <summary>Filters the 16 tap filter across a vertical edge at column s, for n (8 or 16) rows.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Vertical16(uint8_t* s, int pitch, int n, Vector128<byte> blimit, Vector128<byte> limit, Vector128<byte> thresh, Vector128<byte>* v)
    {
        Vector128<byte>* r = v + 96;
        for (int i = 0; i < 16; i++)
        {
            r[i] = i < n ? Load16(s - 8 + i * pitch) : Vector128<byte>.Zero;
        }
        Transpose16(r, v, r + 16);
        Filter(v, 16, n == 16, blimit, limit, thresh, v + 16);
        Transpose16(v, r, r + 16);
        for (int i = 0; i < n; i++)
        {
            Store16(s - 8 + i * pitch, r[i]);
        }
    }

    // ---- the rtcd entries ----

    internal static void vpx_lpf_horizontal_4_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!s_on || *blimit == 255)
        {
            vpx_lpf_horizontal_4_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Horizontal(s, pitch, 4, false, Vector128.Create(*blimit), Vector128.Create(*limit), Vector128.Create(*thresh), t);
    }

    internal static void vpx_lpf_horizontal_4_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!s_on || *blimit0 == 255 || *blimit1 == 255)
        {
            vpx_lpf_horizontal_4_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Horizontal(s, pitch, 4, true, Limits(blimit0, blimit1), Limits(limit0, limit1), Limits(thresh0, thresh1), t);
    }

    internal static void vpx_lpf_horizontal_8_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!s_on || *blimit == 255)
        {
            vpx_lpf_horizontal_8_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Horizontal(s, pitch, 8, false, Vector128.Create(*blimit), Vector128.Create(*limit), Vector128.Create(*thresh), t);
    }

    internal static void vpx_lpf_horizontal_8_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!s_on || *blimit0 == 255 || *blimit1 == 255)
        {
            vpx_lpf_horizontal_8_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Horizontal(s, pitch, 8, true, Limits(blimit0, blimit1), Limits(limit0, limit1), Limits(thresh0, thresh1), t);
    }

    internal static void vpx_lpf_horizontal_16_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!s_on || *blimit == 255)
        {
            vpx_lpf_horizontal_16_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Horizontal(s, pitch, 16, false, Vector128.Create(*blimit), Vector128.Create(*limit), Vector128.Create(*thresh), t);
    }

    internal static void vpx_lpf_horizontal_16_dual_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!s_on || *blimit == 255)
        {
            vpx_lpf_horizontal_16_dual_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Horizontal(s, pitch, 16, true, Vector128.Create(*blimit), Vector128.Create(*limit), Vector128.Create(*thresh), t);
    }

    internal static void vpx_lpf_vertical_4_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!s_on || *blimit == 255)
        {
            vpx_lpf_vertical_4_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Vertical8(s, pitch, 4, 8, Vector128.Create(*blimit), Vector128.Create(*limit), Vector128.Create(*thresh), t);
    }

    internal static void vpx_lpf_vertical_4_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!s_on || *blimit0 == 255 || *blimit1 == 255)
        {
            vpx_lpf_vertical_4_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Vertical8(s, pitch, 4, 16, Limits(blimit0, blimit1), Limits(limit0, limit1), Limits(thresh0, thresh1), t);
    }

    internal static void vpx_lpf_vertical_8_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!s_on || *blimit == 255)
        {
            vpx_lpf_vertical_8_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Vertical8(s, pitch, 8, 8, Vector128.Create(*blimit), Vector128.Create(*limit), Vector128.Create(*thresh), t);
    }

    internal static void vpx_lpf_vertical_8_dual_simd(uint8_t* s, int pitch, uint8_t* blimit0, uint8_t* limit0, uint8_t* thresh0, uint8_t* blimit1, uint8_t* limit1, uint8_t* thresh1)
    {
        if (!s_on || *blimit0 == 255 || *blimit1 == 255)
        {
            vpx_lpf_vertical_8_dual_c(s, pitch, blimit0, limit0, thresh0, blimit1, limit1, thresh1);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Vertical8(s, pitch, 8, 16, Limits(blimit0, blimit1), Limits(limit0, limit1), Limits(thresh0, thresh1), t);
    }

    internal static void vpx_lpf_vertical_16_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!s_on || *blimit == 255)
        {
            vpx_lpf_vertical_16_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Vertical16(s, pitch, 8, Vector128.Create(*blimit), Vector128.Create(*limit), Vector128.Create(*thresh), t);
    }

    internal static void vpx_lpf_vertical_16_dual_simd(uint8_t* s, int pitch, uint8_t* blimit, uint8_t* limit, uint8_t* thresh)
    {
        if (!s_on || *blimit == 255)
        {
            vpx_lpf_vertical_16_dual_c(s, pitch, blimit, limit, thresh);
            return;
        }
        Vector128<byte>* t = stackalloc Vector128<byte>[SCRATCH];
        Vertical16(s, pitch, 16, Vector128.Create(*blimit), Vector128.Create(*limit), Vector128.Create(*thresh), t);
    }
}
