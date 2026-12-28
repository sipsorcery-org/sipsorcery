//-----------------------------------------------------------------------------
// Filename: KernelTests.cs
//
// Description: Each SIMD kernel of the decoder against the C kernel it stands in
// for: random pixels and arguments, over every size and filter, and the bytes
// around the output checked as well as the output.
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
using System.Runtime.InteropServices;
using Xunit;
using static SIPSorcery.AV1.blend_a64_hmask;
using static SIPSorcery.AV1.blend_a64_mask;
using static SIPSorcery.AV1.blend_a64_vmask;
using static SIPSorcery.AV1.blend_simd;
using static SIPSorcery.AV1.cdef_block;
using static SIPSorcery.AV1.cdef_simd;
using static SIPSorcery.AV1.common_data;
using static SIPSorcery.AV1.convolve;
using static SIPSorcery.AV1.convolve_simd;
using static SIPSorcery.AV1.enums;
using static SIPSorcery.AV1.filter;
using static SIPSorcery.AV1.idct;
using static SIPSorcery.AV1.loopfilter_dsp;
using static SIPSorcery.AV1.loopfilter_simd;
using static SIPSorcery.AV1.reconinter;
using static SIPSorcery.AV1.restoration;
using static SIPSorcery.AV1.restoration_simd;
using static SIPSorcery.AV1.scan;
using static SIPSorcery.AV1.txfm_common;
using static SIPSorcery.AV1.txfm_simd;
using static SIPSorcery.AV1.warp_simd;
using static SIPSorcery.AV1.warped_motion;

namespace SIPSorcery.AV1.TestVectors;

public unsafe class KernelTests
{
    private const int STRIDE = 192;
    private const int ROWS = 160;

    private static readonly int[] s_widths = { 2, 4, 8, 16, 32, 64, 128 };

    /// <summary>A plane of pixels with room about it, of a few kinds of content.</summary>
    private sealed class Plane : IDisposable
    {
        public readonly byte* Base;
        public readonly int Size;

        public Plane(int size = STRIDE * ROWS)
        {
            Size = size;
            Base = (byte*)NativeMemory.AlignedAlloc((nuint)size, 64);
        }

        /// <summary>The first pixel, 16 rows down and 32 pixels in.</summary>
        public byte* At => Base + 16 * STRIDE + 32;

        public void Fill(Random r)
        {
            int kind = r.Next(4);
            for (int i = 0; i < Size; i++)
            {
                Base[i] = (byte)(kind == 0 ? r.Next(256) : kind == 1 ? r.Next(2) * 255 : kind == 2 ? 128 + r.Next(-4, 5) : 100 + i % STRIDE / 3 + r.Next(3));
            }
        }

        public void Copy(Plane other) => Buffer.MemoryCopy(other.Base, Base, Size, Size);

        public ReadOnlySpan<byte> Span => new ReadOnlySpan<byte>(Base, Size);

        public void Dispose() => NativeMemory.AlignedFree(Base);
    }

    private static void Same(Plane expected, Plane actual, string what)
    {
        int i = expected.Span.CommonPrefixLength(actual.Span);
        if (i != expected.Size)
        {
            Assert.Fail($"{what}: byte {i} (row {i / STRIDE - 16}, column {i % STRIDE - 32}) is {actual.Base[i]}, not {expected.Base[i]}");
        }
    }

    public static TheoryData<int> Widths()
    {
        var d = new TheoryData<int>();
        foreach (int w in s_widths)
        {
            d.Add(w);
        }
        return d;
    }

    /// <summary>The 8-bit motion compensation filters, single and compound, over every filter and position.</summary>
    [Theory]
    [MemberData(nameof(Widths))]
    public void Convolve(int w)
    {
        var r = new Random(w);
        using Plane src = new Plane(), start = new Plane(), a = new Plane(), b = new Plane(), c16 = new Plane(2 * STRIDE * ROWS), d16 = new Plane(2 * STRIDE * ROWS);
        ConvolveParams* p = stackalloc ConvolveParams[1];
        foreach (int h in new[] { 2, 4, 8, 16, 32, 64, 128 })
        {
            for (int n = 0; n < 200; n++)
            {
                src.Fill(r);
                start.Fill(r);
                a.Copy(start);
                b.Copy(start);
                InterpFilterParams* fx = av1_get_interp_filter_params_with_block_size((byte)r.Next(4), w);
                InterpFilterParams* fy = av1_get_interp_filter_params_with_block_size((byte)r.Next(4), h);
                int sx = r.Next(1, 16), sy = r.Next(1, 16), kind = n % 7;
                bool compound = kind >= 3;
                // Averaged with values such as a first prediction leaves, not any 16 bits.
                for (int i = 0; i < c16.Size / 2; i++)
                {
                    ((ushort*)c16.Base)[i] = (ushort)r.Next(3000, 14000);
                }
                d16.Copy(c16);
                *p = get_conv_params_no_round(compound ? r.Next(2) : 0, 0, (ushort*)c16.Base, STRIDE, compound ? 1 : 0, 8);
                p->use_dist_wtd_comp_avg = r.Next(2);
                p->fwd_offset = new[] { 9, 11, 12, 13, 7, 5, 4, 3 }[r.Next(8)];
                p->bck_offset = 16 - p->fwd_offset;
                for (int pass = 0; pass < 2; pass++)
                {
                    byte* dst = pass == 0 ? a.At : b.At;
                    p->dst = (ushort*)(pass == 0 ? c16 : d16).Base;
                    switch (kind)
                    {
                        case 0: if (pass == 0) av1_convolve_x_sr_c(src.At, STRIDE, dst, STRIDE, w, h, fx, sx, p); else av1_convolve_x_sr_simd(src.At, STRIDE, dst, STRIDE, w, h, fx, sx, p); break;
                        case 1: if (pass == 0) av1_convolve_y_sr_c(src.At, STRIDE, dst, STRIDE, w, h, fy, sy); else av1_convolve_y_sr_simd(src.At, STRIDE, dst, STRIDE, w, h, fy, sy); break;
                        case 2: if (pass == 0) av1_convolve_2d_sr_c(src.At, STRIDE, dst, STRIDE, w, h, fx, fy, sx, sy, p); else av1_convolve_2d_sr_simd(src.At, STRIDE, dst, STRIDE, w, h, fx, fy, sx, sy, p); break;
                        case 3: if (pass == 0) av1_dist_wtd_convolve_x_c(src.At, STRIDE, dst, STRIDE, w, h, fx, sx, p); else av1_dist_wtd_convolve_x_simd(src.At, STRIDE, dst, STRIDE, w, h, fx, sx, p); break;
                        case 4: if (pass == 0) av1_dist_wtd_convolve_y_c(src.At, STRIDE, dst, STRIDE, w, h, fy, sy, p); else av1_dist_wtd_convolve_y_simd(src.At, STRIDE, dst, STRIDE, w, h, fy, sy, p); break;
                        case 5: if (pass == 0) av1_dist_wtd_convolve_2d_c(src.At, STRIDE, dst, STRIDE, w, h, fx, fy, sx, sy, p); else av1_dist_wtd_convolve_2d_simd(src.At, STRIDE, dst, STRIDE, w, h, fx, fy, sx, sy, p); break;
                        default: if (pass == 0) av1_dist_wtd_convolve_2d_copy_c(src.At, STRIDE, dst, STRIDE, w, h, p); else av1_dist_wtd_convolve_2d_copy_simd(src.At, STRIDE, dst, STRIDE, w, h, p); break;
                    }
                }
                string what = $"kind {kind} {w}x{h} filters {fx->interp_filter} {fy->interp_filter} at {sx},{sy} average {p->do_average} weighted {p->use_dist_wtd_comp_avg}";
                Same(a, b, what);
                Same(c16, d16, what + " 16 bit");
            }
        }
    }

    [Fact]
    public void Cdef()
    {
        var r = new Random(1);
        const int s = 144;
        ushort* buf = (ushort*)NativeMemory.AlignedAlloc(2 * s * 16, 64);
        using Plane start = new Plane(), a = new Plane(), b = new Plane();
        for (int n = 0; n < 40000; n++)
        {
            int amp = new[] { 2, 8, 40, 256 }[r.Next(4)], centre = r.Next(256);
            bool edge = r.Next(3) == 0;
            for (int i = 0; i < s * 16; i++)
            {
                buf[i] = edge && r.Next(6) == 0 ? (ushort)CDEF_VERY_LARGE : (ushort)Math.Clamp(centre + r.Next(-amp, amp + 1), 0, 255);
            }
            ushort* p = buf + 3 * s + 8;
            int w = r.Next(2) == 0 ? 8 : 4, h = r.Next(2) == 0 ? 8 : 4;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    p[y * s + x] = (ushort)(p[y * s + x] & 255);
                }
            }
            int pri = r.Next(16), sec = new[] { 0, 1, 2, 4 }[r.Next(4)], dir = r.Next(8), damping = r.Next(2, 7), kind = n % 3;
            start.Fill(r);
            a.Copy(start);
            b.Copy(start);
            switch (kind)
            {
                case 0: cdef_filter_8_0_c(a.At, STRIDE, p, pri, sec, dir, damping, damping, 0, w, h); cdef_filter_8_0_simd(b.At, STRIDE, p, pri, sec, dir, damping, damping, 0, w, h); break;
                case 1: cdef_filter_8_1_c(a.At, STRIDE, p, pri, sec, dir, damping, damping, 0, w, h); cdef_filter_8_1_simd(b.At, STRIDE, p, pri, sec, dir, damping, damping, 0, w, h); break;
                default: cdef_filter_8_2_c(a.At, STRIDE, p, pri, sec, dir, damping, damping, 0, w, h); cdef_filter_8_2_simd(b.At, STRIDE, p, pri, sec, dir, damping, damping, 0, w, h); break;
            }
            Same(a, b, $"cdef {kind} {w}x{h} strengths {pri} {sec} direction {dir} damping {damping}");
            for (int i = 0; i < s * 16; i++)
            {
                buf[i] = (ushort)(buf[i] & 255);
            }
            int va, vb;
            Assert.Equal(cdef_find_dir_c(p, s, &va, 0), cdef_find_dir_simd(p, s, &vb, 0));
            Assert.Equal(va, vb);
        }
        NativeMemory.AlignedFree(buf);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(14)]
    public void LoopFilter(int taps)
    {
        var r = new Random(taps);
        using Plane start = new Plane(), a = new Plane(), b = new Plane();
        byte* l = stackalloc byte[6];
        for (int n = 0; n < 60000; n++)
        {
            if (n % 20 == 0)
            {
                start.Fill(r);
            }
            // A step across the edge, and near flat ground on both sides of it, for the long filters.
            int step = r.Next(-12, 13), noise = r.Next(4), level = r.Next(40, 200);
            bool vertical = r.Next(2) == 0;
            for (int y = -8; y < 20; y++)
            {
                for (int x = -8; x < 20; x++)
                {
                    start.At[y * STRIDE + x] = (byte)(level + ((vertical ? x : y) >= 0 ? step : 0) + r.Next(-noise, noise + 1) + (r.Next(20) == 0 ? r.Next(-30, 30) : 0));
                }
            }
            a.Copy(start);
            b.Copy(start);
            for (int i = 0; i < 2; i++)
            {
                l[3 * i] = (byte)r.Next(4, 194);
                l[3 * i + 1] = (byte)r.Next(1, 64);
                l[3 * i + 2] = (byte)r.Next(0, 4);
            }
            int size = r.Next(3);
            switch (taps * 8 + size * 2 + (vertical ? 1 : 0))
            {
                case 32: aom_lpf_horizontal_4_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_horizontal_4_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 33: aom_lpf_vertical_4_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_vertical_4_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 34: aom_lpf_horizontal_4_dual_c(a.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); aom_lpf_horizontal_4_dual_simd(b.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); break;
                case 35: aom_lpf_vertical_4_dual_c(a.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); aom_lpf_vertical_4_dual_simd(b.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); break;
                case 36: aom_lpf_horizontal_4_quad_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_horizontal_4_quad_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 37: aom_lpf_vertical_4_quad_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_vertical_4_quad_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 48: aom_lpf_horizontal_6_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_horizontal_6_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 49: aom_lpf_vertical_6_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_vertical_6_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 50: aom_lpf_horizontal_6_dual_c(a.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); aom_lpf_horizontal_6_dual_simd(b.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); break;
                case 51: aom_lpf_vertical_6_dual_c(a.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); aom_lpf_vertical_6_dual_simd(b.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); break;
                case 52: aom_lpf_horizontal_6_quad_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_horizontal_6_quad_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 53: aom_lpf_vertical_6_quad_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_vertical_6_quad_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 64: aom_lpf_horizontal_8_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_horizontal_8_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 65: aom_lpf_vertical_8_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_vertical_8_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 66: aom_lpf_horizontal_8_dual_c(a.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); aom_lpf_horizontal_8_dual_simd(b.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); break;
                case 67: aom_lpf_vertical_8_dual_c(a.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); aom_lpf_vertical_8_dual_simd(b.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); break;
                case 68: aom_lpf_horizontal_8_quad_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_horizontal_8_quad_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 69: aom_lpf_vertical_8_quad_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_vertical_8_quad_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 112: aom_lpf_horizontal_14_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_horizontal_14_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 113: aom_lpf_vertical_14_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_vertical_14_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 114: aom_lpf_horizontal_14_dual_c(a.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); aom_lpf_horizontal_14_dual_simd(b.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); break;
                case 115: aom_lpf_vertical_14_dual_c(a.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); aom_lpf_vertical_14_dual_simd(b.At, STRIDE, l, l + 1, l + 2, l + 3, l + 4, l + 5); break;
                case 116: aom_lpf_horizontal_14_quad_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_horizontal_14_quad_simd(b.At, STRIDE, l, l + 1, l + 2); break;
                case 117: aom_lpf_vertical_14_quad_c(a.At, STRIDE, l, l + 1, l + 2); aom_lpf_vertical_14_quad_simd(b.At, STRIDE, l, l + 1, l + 2); break;
            }
            Same(a, b, $"{taps} taps {(vertical ? "vertical" : "horizontal")} size {size} limits {l[0]} {l[1]} {l[2]}, {l[3]} {l[4]} {l[5]}");
        }
    }

    /// <summary>
    /// The inverse transforms: every size and type, coefficients as many as eob in scan order, and of
    /// sizes to either side of where the 16-bit forms hand over to the C.
    /// </summary>
    [Fact]
    public void InverseTransform()
    {
        var r = new Random(5);
        using Plane start = new Plane(), a = new Plane(), b = new Plane();
        int* coef = (int*)NativeMemory.AlignedAlloc(4 * 1024, 64);
        TxfmParam* p = stackalloc TxfmParam[1];
        for (int size = 0; size < TX_SIZES_ALL; size++)
        {
            int w = tx_size_wide[size], h = tx_size_high[size], area = Math.Min(w, 32) * Math.Min(h, 32);
            for (int type = 0; type < TX_TYPES; type++)
            {
                if (type != DCT_DCT && (Math.Max(w, h) > 32 || (type != IDTX && Math.Max(w, h) > 16)))
                {
                    continue;
                }
                for (int n = 0; n < 400; n++)
                {
                    start.Fill(r);
                    a.Copy(start);
                    b.Copy(start);
                    new Span<int>(coef, 1024).Clear();
                    int eob = n % 4 == 0 ? area : n % 4 == 1 ? r.Next(1, 4) : 1 + r.Next(area) * r.Next(area) / area;
                    short* scan = av1_scan_orders[size][type].scan;
                    // Nearly up to the limit in few or many coefficients, all of one sign at times.
                    int budget = new[] { 200, 2000, 7900, 22400, 60000, 4000000 }[r.Next(6)], sign = r.Next(3);
                    for (int i = 0; i < eob && budget > 0; i++)
                    {
                        int v = r.Next(1 + (r.Next(3) == 0 ? budget : Math.Min(budget, 1 + 3 * budget / eob)));
                        budget -= v;
                        coef[scan[i]] = sign == 0 || (sign == 1 && r.Next(2) == 0) ? v : -v;
                    }
                    *p = default;
                    p->tx_type = (byte)type;
                    p->tx_size = (byte)size;
                    p->eob = eob;
                    p->bd = 8;
                    av1_inv_txfm_add_c(coef, a.At, STRIDE, p);
                    av1_inv_txfm_add_simd(coef, b.At, STRIDE, p);
                    Same(a, b, $"transform {w}x{h} type {type} eob {eob} n {n}");
                }
            }
        }
        NativeMemory.AlignedFree(coef);
    }

    [Fact]
    public void Warp()
    {
        var r = new Random(11);
        using Plane src = new Plane(), start = new Plane(), a = new Plane(), b = new Plane(), c16 = new Plane(2 * STRIDE * ROWS), d16 = new Plane(2 * STRIDE * ROWS);
        ConvolveParams* p = stackalloc ConvolveParams[1];
        int* mat = stackalloc int[6];
        for (int n = 0; n < 6000; n++)
        {
            if (n % 10 == 0)
            {
                src.Fill(r);
                start.Fill(r);
            }
            a.Copy(start);
            b.Copy(start);
            for (int i = 0; i < c16.Size / 2; i++)
            {
                ((ushort*)c16.Base)[i] = (ushort)r.Next(3000, 14000);
            }
            d16.Copy(c16);
            // Shears within what av1_get_shear_params allows: 4 * |alpha| + 7 * |beta| and 4 * |gamma| + 4 * |delta| below 1 << 16.
            int most = r.Next(2) == 0 ? 5900 : 400;
            short alpha = (short)(r.Next(-most, most) & ~63), beta = (short)(r.Next(3) == 0 ? 0 : r.Next(-most, most) & ~63);
            short gamma = (short)(r.Next(-most, most) & ~63), delta = (short)(r.Next(3) == 0 ? 0 : r.Next(-most, most) & ~63);
            const int W = 96, H = 80;
            int w = 8 << r.Next(4), h = 8 << r.Next(3), col = r.Next(W / 8) * 8, row = r.Next(H / 8) * 8, ss = r.Next(2);
            mat[0] = r.Next(-40 << 16, 40 << 16);
            mat[1] = r.Next(-40 << 16, 40 << 16);
            mat[2] = 65536 + alpha;
            mat[3] = beta;
            mat[4] = gamma;
            mat[5] = 65536 + delta;
            *p = get_conv_params_no_round(0, 0, null, STRIDE, r.Next(2), 8);
            p->do_average = p->is_compound != 0 ? r.Next(2) : 0;
            p->use_dist_wtd_comp_avg = r.Next(2);
            p->fwd_offset = r.Next(3, 14);
            p->bck_offset = 16 - p->fwd_offset;
            p->dst = (ushort*)c16.Base;
            av1_warp_affine_c(mat, src.At, W, H, STRIDE, a.At, col, row, w, h, STRIDE, ss, ss, p, alpha, beta, gamma, delta);
            p->dst = (ushort*)d16.Base;
            av1_warp_affine_simd(mat, src.At, W, H, STRIDE, b.At, col, row, w, h, STRIDE, ss, ss, p, alpha, beta, gamma, delta);
            string what = $"warp {w}x{h} at {col},{row} shear {alpha} {beta} {gamma} {delta} compound {p->is_compound} average {p->do_average}";
            Same(a, b, what);
            Same(c16, d16, what + " 16 bit");
        }
    }

    [Fact]
    public void Blend()
    {
        var r = new Random(12);
        using Plane s0 = new Plane(), s1 = new Plane(), m = new Plane(), start = new Plane(), a = new Plane(), b = new Plane(), c16 = new Plane(2 * STRIDE * ROWS), d16 = new Plane(2 * STRIDE * ROWS);
        ConvolveParams p = get_conv_params_no_round(0, 0, null, STRIDE, 1, 8);
        for (int n = 0; n < 6000; n++)
        {
            if (n % 10 == 0)
            {
                s0.Fill(r);
                s1.Fill(r);
                start.Fill(r);
                int kind = r.Next(3), close = r.Next(2) == 0 ? 14000 : 3400;
                for (int i = 0; i < m.Size; i++)
                {
                    m.Base[i] = (byte)(kind == 0 ? r.Next(65) : 64 * r.Next(2));
                    ((ushort*)c16.Base)[i] = (ushort)r.Next(3000, close);
                    ((ushort*)d16.Base)[i] = (ushort)r.Next(3000, close);
                }
            }
            a.Copy(start);
            b.Copy(start);
            int w = 1 << r.Next(1, 7), h = 1 << r.Next(1, 7), subw = r.Next(2), subh = r.Next(2);
            switch (n % 5)
            {
                case 0:
                    aom_blend_a64_mask_c(a.At, STRIDE, s0.At, STRIDE, s1.At, STRIDE, m.At, STRIDE, w, h, subw, subh);
                    aom_blend_a64_mask_simd(b.At, STRIDE, s0.At, STRIDE, s1.At, STRIDE, m.At, STRIDE, w, h, subw, subh);
                    break;
                case 1:
                    aom_blend_a64_hmask_c(a.At, STRIDE, s0.At, STRIDE, s1.At, STRIDE, m.At, w, h);
                    aom_blend_a64_hmask_simd(b.At, STRIDE, s0.At, STRIDE, s1.At, STRIDE, m.At, w, h);
                    break;
                case 2:
                    aom_blend_a64_vmask_c(a.At, STRIDE, s0.At, STRIDE, s1.At, STRIDE, m.At, w, h);
                    aom_blend_a64_vmask_simd(b.At, STRIDE, s0.At, STRIDE, s1.At, STRIDE, m.At, w, h);
                    break;
                case 3:
                    w = Math.Max(w, 4);
                    aom_lowbd_blend_a64_d16_mask_c(a.At, STRIDE, (ushort*)c16.Base, STRIDE, (ushort*)d16.Base, STRIDE, m.At, STRIDE, w, h, subw, subh, &p);
                    aom_lowbd_blend_a64_d16_mask_simd(b.At, STRIDE, (ushort*)c16.Base, STRIDE, (ushort*)d16.Base, STRIDE, m.At, STRIDE, w, h, subw, subh, &p);
                    break;
                default:
                    av1_build_compound_diffwtd_mask_d16_c(a.At, (byte)subw, (ushort*)c16.Base, STRIDE, (ushort*)d16.Base, STRIDE, h, w, &p, 8);
                    av1_build_compound_diffwtd_mask_d16_simd(b.At, (byte)subw, (ushort*)c16.Base, STRIDE, (ushort*)d16.Base, STRIDE, h, w, &p, 8);
                    break;
            }
            Same(a, b, $"blend {n % 5} {w}x{h} sub {subw} {subh}");
        }
    }

    [Fact]
    public void Restoration()
    {
        var r = new Random(13);
        using Plane src = new Plane(), start = new Plane(), a = new Plane(), b = new Plane();
        int* tmp = (int*)NativeMemory.AlignedAlloc(RESTORATION_UNITPELS_MAX * 2 * sizeof(int), 64);
        short* f = stackalloc short[16];
        int* xqd = stackalloc int[2];
        WienerConvolveParams p = get_conv_params_wiener(8);
        for (int n = 0; n < 4000; n++)
        {
            if (n % 10 == 0)
            {
                src.Fill(r);
                start.Fill(r);
            }
            a.Copy(start);
            b.Copy(start);
            int w = r.Next(3) == 0 ? r.Next(1, 65) : 64, h = r.Next(3) == 0 ? r.Next(1, 65) : 64, eps = r.Next(SGRPROJ_PARAMS);
            string what;
            if (n % 2 == 0)
            {
                xqd[0] = r.Next(SGRPROJ_PRJ_MIN0, SGRPROJ_PRJ_MAX0 + 1);
                xqd[1] = r.Next(SGRPROJ_PRJ_MIN1, SGRPROJ_PRJ_MAX1 + 1);
                av1_apply_selfguided_restoration_c(src.At, w, h, STRIDE, eps, xqd, a.At, STRIDE, tmp, 8, 0);
                av1_apply_selfguided_restoration_simd(src.At, w, h, STRIDE, eps, xqd, b.At, STRIDE, tmp, 8, 0);
                what = $"self-guided {w}x{h} set {eps} weights {xqd[0]} {xqd[1]}";
            }
            else
            {
                // The taps a stream can send, WIENER_FILT_TAP0 to 2's ranges.
                for (int k = 0; k < 16; k += 8)
                {
                    f[k] = f[k + 6] = (short)r.Next(-5, 11);
                    f[k + 1] = f[k + 5] = (short)r.Next(-23, 9);
                    f[k + 2] = f[k + 4] = (short)r.Next(-17, 47);
                    f[k + 3] = (short)(-2 * (f[k] + f[k + 1] + f[k + 2]));
                    f[k + 7] = 0;
                }
                av1_wiener_convolve_add_src_c(src.At, STRIDE, a.At, STRIDE, f, 16, f + 8, 16, w, h, &p);
                av1_wiener_convolve_add_src_simd(src.At, STRIDE, b.At, STRIDE, f, 16, f + 8, 16, w, h, &p);
                what = $"wiener {w}x{h} taps {f[0]} {f[1]} {f[2]}, {f[8]} {f[9]} {f[10]}";
            }
            Same(a, b, what);
        }
        NativeMemory.AlignedFree(tmp);
    }

    [Fact]
    public void Scaled()
    {
        var r = new Random(14);
        using Plane src = new Plane(1 << 19), start = new Plane(), a = new Plane(), b = new Plane(), c16 = new Plane(2 * STRIDE * ROWS), d16 = new Plane(2 * STRIDE * ROWS);
        ConvolveParams* p = stackalloc ConvolveParams[1];
        for (int n = 0; n < 6000; n++)
        {
            if (n % 10 == 0)
            {
                src.Fill(r);
                start.Fill(r);
            }
            a.Copy(start);
            b.Copy(start);
            for (int i = 0; i < c16.Size / 2; i++)
            {
                ((ushort*)c16.Base)[i] = (ushort)r.Next(3000, 14000);
            }
            d16.Copy(c16);
            int w = 1 << r.Next(1, 7), h = 1 << r.Next(1, 7), stepX = r.Next(512, 2049), stepY = r.Next(512, 2049), x0 = r.Next(1024), y0 = r.Next(1024);
            InterpFilterParams* fx = av1_get_interp_filter_params_with_block_size((byte)r.Next(4), w), fy = av1_get_interp_filter_params_with_block_size((byte)r.Next(4), h);
            *p = get_conv_params_no_round(0, 0, (ushort*)c16.Base, STRIDE, r.Next(2), 8);
            p->do_average = p->is_compound != 0 ? r.Next(2) : 0;
            p->use_dist_wtd_comp_avg = r.Next(2);
            p->fwd_offset = r.Next(3, 14);
            p->bck_offset = 16 - p->fwd_offset;
            av1_convolve_2d_scale_c(src.At, STRIDE, a.At, STRIDE, w, h, fx, fy, x0, stepX, y0, stepY, p);
            p->dst = (ushort*)d16.Base;
            av1_convolve_2d_scale_simd(src.At, STRIDE, b.At, STRIDE, w, h, fx, fy, x0, stepX, y0, stepY, p);
            string what = $"scaled {w}x{h} steps {stepX} {stepY} from {x0} {y0} compound {p->is_compound} average {p->do_average}";
            Same(a, b, what);
            Same(c16, d16, what + " 16 bit");
        }
    }
}
