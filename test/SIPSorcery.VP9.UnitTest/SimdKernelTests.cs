//-----------------------------------------------------------------------------
// Filename: SimdKernelTests.cs
//
// Description: Checks every SIMD kernel in src/Codecs/SIPSorcery.VP9/simd against the
// C kernel it stands in for, on seeded random, extreme and realistic inputs:
// the results and every byte of the output buffers must be the same, and guard
// bytes either side of each buffer catch writes outside it. A SIMD kernel that
// differs from its C kernel on any input breaks the port's byte-exactness, so
// these run alongside the test vectors rather than instead of them.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
// 29 Nov 2026  Claude          Transforms and intra predictors.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Xunit;
using static SIPSorcery.VP9.avg;
using static SIPSorcery.VP9.avg_simd;
using static SIPSorcery.VP9.quantize_dsp;
using static SIPSorcery.VP9.quantize_simd;
using static SIPSorcery.VP9.subtract;
using static SIPSorcery.VP9.vp9_filter;
using static SIPSorcery.VP9.vp9_quant_common;
using static SIPSorcery.VP9.vp9_quantize;
using static SIPSorcery.VP9.vp9_rdopt;
using static SIPSorcery.VP9.vp9_scan;
using static SIPSorcery.VP9.vpx_convolve;
using static SIPSorcery.VP9.vpx_convolve_simd;
using static SIPSorcery.VP9.vpx_sad;
using static SIPSorcery.VP9.vpx_sad_simd;
using static SIPSorcery.VP9.vpx_variance;
using static SIPSorcery.VP9.vpx_variance_simd;

namespace SIPSorcery.VP9.UnitTest;

public unsafe class SimdKernelTests
{
    /// <summary>A block-size kernel: its C form and its SIMD form.</summary>
    private readonly record struct Kernel(int W, int H, string Name, nint C, nint Simd);

    /// <summary>An unmanaged buffer with guard bytes either side.</summary>
    private sealed class Mem : IDisposable
    {
        private const int GUARD = 64;
        private const byte GUARD_BYTE = 0xA5;
        private readonly byte* _base;

        public readonly int Length;

        public Mem(int length)
        {
            Length = length;
            _base = (byte*)NativeMemory.AlignedAlloc((nuint)(length + 2 * GUARD), 64);
            new Span<byte>(_base, length + 2 * GUARD).Fill(GUARD_BYTE);
        }

        public byte* P => _base + GUARD;

        public short* S => (short*)P;

        public Span<byte> Bytes => new(P, Length);

        public bool GuardsIntact()
        {
            for (int i = 0; i < GUARD; i++)
            {
                if (_base[i] != GUARD_BYTE || P[Length + i] != GUARD_BYTE)
                {
                    return false;
                }
            }
            return true;
        }

        public void Dispose() => NativeMemory.AlignedFree(_base);
    }

    /// <summary>Bytes: 0 uniform, 1 one extreme throughout, 2 extremes at random, 3 a noisy ramp.</summary>
    private static void FillBytes(Random r, byte* p, int n, int pattern)
    {
        switch (pattern & 3)
        {
            case 0:
                r.NextBytes(new Span<byte>(p, n));
                break;
            case 1:
                new Span<byte>(p, n).Fill(r.Next(2) == 0 ? (byte)0 : (byte)255);
                break;
            case 2:
                for (int i = 0; i < n; i++)
                {
                    p[i] = r.Next(2) == 0 ? (byte)0 : (byte)255;
                }
                break;
            default:
                int b = r.Next(256);
                for (int i = 0; i < n; i++)
                {
                    p[i] = (byte)Math.Clamp(b + i % 61 - 30 + r.Next(-3, 4), 0, 255);
                }
                break;
        }
    }

    /// <summary>16-bit values uniform in [lo, hi].</summary>
    private static void FillShorts(Random r, short* p, int n, int lo, int hi)
    {
        for (int i = 0; i < n; i++)
        {
            p[i] = (short)r.Next(lo, hi + 1);
        }
    }

    /// <summary>16-bit values: 0 residuals, 1 wider residuals, 2 any, 3 extreme residuals.</summary>
    private static void FillResidual(Random r, short* p, int n, int pattern)
    {
        switch (pattern & 3)
        {
            case 0:
                FillShorts(r, p, n, -255, 255);
                break;
            case 1:
                FillShorts(r, p, n, -510, 510);
                break;
            case 2:
                FillShorts(r, p, n, short.MinValue, short.MaxValue);
                break;
            default:
                for (int i = 0; i < n; i++)
                {
                    p[i] = r.Next(3) switch { 0 => -255, 1 => 255, _ => (short)r.Next(-255, 256) };
                }
                break;
        }
    }

    private static void Same(Mem c, Mem s, string what)
    {
        Assert.True(c.GuardsIntact(), what + ": the C kernel wrote outside its buffer");
        Assert.True(s.GuardsIntact(), what + ": the SIMD kernel wrote outside its buffer");
        for (int i = 0; i < c.Length; i++)
        {
            if (c.P[i] != s.P[i])
            {
                Assert.Fail($"{what}: byte {i} is {c.P[i]} from C, {s.P[i]} from SIMD");
            }
        }
    }

    private static void Same<T>(T c, T s, string what) where T : IEquatable<T>
    {
        if (!c.Equals(s))
        {
            Assert.Fail($"{what}: {c} from C, {s} from SIMD");
        }
    }

    [Fact]
    public void SimdIsOn()
    {
        // The rest only test something with the SIMD kernels switched on.
        Assert.True(rtcd.vpx_simd);
    }

    // ---- convolve ----

    private static readonly (string Name, nint C, nint Simd)[] s_convolve =
    {
        ("vpx_convolve8_horiz", (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_horiz_c, (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_horiz_simd),
        ("vpx_convolve8_avg_horiz", (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_avg_horiz_c, (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_avg_horiz_simd),
        ("vpx_convolve8_vert", (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_vert_c, (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_vert_simd),
        ("vpx_convolve8_avg_vert", (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_avg_vert_c, (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_avg_vert_simd),
        ("vpx_convolve8", (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_c, (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_simd),
        ("vpx_convolve8_avg", (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_avg_c, (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve8_avg_simd),
        ("vpx_convolve_copy", (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve_copy_c, (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve_copy_simd),
        ("vpx_convolve_avg", (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve_avg_c, (nint)(delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)&vpx_convolve_avg_simd),
    };

    [Fact]
    public void Convolve()
    {
        var r = new Random(1);
        const int SRC_STRIDE = 192, DST_STRIDE = 80;
        int[] blocks = { 4, 8, 16, 32, 64 };
        int[] others = { 2, 12, 24, 48 };
        using Mem src = new(SRC_STRIDE * 200), dc = new(DST_STRIDE * 64), ds = new(DST_STRIDE * 64);
        foreach (var k in s_convolve)
        {
            var c = (delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)k.C;
            var s = (delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)k.Simd;
            for (int t = 0; t < 1500; t++)
            {
                int w = t % 8 == 7 ? others[r.Next(others.Length)] : blocks[r.Next(blocks.Length)];
                int h = t % 8 == 6 ? others[r.Next(others.Length)] : blocks[r.Next(blocks.Length)];
                int set = r.Next(5);
                int x0 = r.Next(16), y0 = r.Next(16);
                int xs = t % 16 == 15 ? r.Next(17, 33) : 16, ys = t % 16 == 14 ? r.Next(17, 33) : 16;
                FillBytes(r, src.P, src.Length, t);
                FillBytes(r, dc.P, dc.Length, t >> 2);
                dc.Bytes.CopyTo(ds.Bytes);
                byte* sp = src.P + 8 * SRC_STRIDE + 8 + r.Next(8);
                c(sp, SRC_STRIDE, dc.P, DST_STRIDE, vp9_filter_kernels[set], x0, xs, y0, ys, w, h);
                s(sp, SRC_STRIDE, ds.P, DST_STRIDE, vp9_filter_kernels[set], x0, xs, y0, ys, w, h);
                Same(dc, ds, $"{k.Name} {w}x{h} filters {set} x {x0}/{xs} y {y0}/{ys} trial {t}");
            }
        }
    }

    // ---- SAD ----

    [Fact]
    public void Sad()
    {
        var r = new Random(2);
        const int STRIDE = 160;
        using Mem src = new(STRIDE * 80), rf = new(STRIDE * 80), second = new(64 * 64);
        byte** refs = stackalloc byte*[4];
        uint* sc = stackalloc uint[4];
        uint* ss = stackalloc uint[4];
        for (int t = 0; t < 400; t++)
        {
            FillBytes(r, src.P, src.Length, t);
            FillBytes(r, rf.P, rf.Length, t >> 2);
            FillBytes(r, second.P, second.Length, t >> 1);
            int sst = r.Next(64, STRIDE - 15), rst = r.Next(64, STRIDE - 47);
            byte* sp = src.P + r.Next(16), rp = rf.P + r.Next(16);
            refs[0] = rp;
            refs[1] = rp + 1;
            refs[2] = rp + r.Next(32);
            refs[3] = rp + rst + r.Next(16);
            foreach (Kernel k in s_sad)
            {
                Same(((delegate*<byte*, int, byte*, int, uint>)k.C)(sp, sst, rp, rst),
                    ((delegate*<byte*, int, byte*, int, uint>)k.Simd)(sp, sst, rp, rst), $"{k.Name} trial {t}");
            }
            foreach (Kernel k in s_sadSkip)
            {
                Same(((delegate*<byte*, int, byte*, int, uint>)k.C)(sp, sst, rp, rst),
                    ((delegate*<byte*, int, byte*, int, uint>)k.Simd)(sp, sst, rp, rst), $"{k.Name} trial {t}");
            }
            foreach (Kernel k in s_sadAvg)
            {
                Same(((delegate*<byte*, int, byte*, int, byte*, uint>)k.C)(sp, sst, rp, rst, second.P),
                    ((delegate*<byte*, int, byte*, int, byte*, uint>)k.Simd)(sp, sst, rp, rst, second.P), $"{k.Name} trial {t}");
            }
            foreach (Kernel k in s_sad4d)
            {
                ((delegate*<byte*, int, byte**, int, uint*, void>)k.C)(sp, sst, refs, rst, sc);
                ((delegate*<byte*, int, byte**, int, uint*, void>)k.Simd)(sp, sst, refs, rst, ss);
                for (int i = 0; i < 4; i++)
                {
                    Same(sc[i], ss[i], $"{k.Name} [{i}] trial {t}");
                }
            }
            foreach (Kernel k in s_sadSkip4d)
            {
                ((delegate*<byte*, int, byte**, int, uint*, void>)k.C)(sp, sst, refs, rst, sc);
                ((delegate*<byte*, int, byte**, int, uint*, void>)k.Simd)(sp, sst, refs, rst, ss);
                for (int i = 0; i < 4; i++)
                {
                    Same(sc[i], ss[i], $"{k.Name} [{i}] trial {t}");
                }
            }
        }
    }

    // ---- variance ----

    [Fact]
    public void Variance()
    {
        var r = new Random(3);
        const int STRIDE = 160;
        using Mem src = new(STRIDE * 80), rf = new(STRIDE * 80), second = new(64 * 64), mb = new(256 * 2);
        using Mem pc = new(64 * 64), ps = new(64 * 64);
        int[] blocks = { 4, 8, 16, 32, 64 };
        for (int t = 0; t < 400; t++)
        {
            FillBytes(r, src.P, src.Length, t);
            FillBytes(r, rf.P, rf.Length, t >> 2);
            FillBytes(r, second.P, second.Length, t >> 1);
            int sst = r.Next(65, STRIDE - 15), rst = r.Next(64, STRIDE - 15);
            byte* sp = src.P + r.Next(16), rp = rf.P + r.Next(16);
            uint ec, es;
            foreach (Kernel k in s_variance)
            {
                ec = es = 0;
                Same(((delegate*<byte*, int, byte*, int, uint*, uint>)k.C)(sp, sst, rp, rst, &ec),
                    ((delegate*<byte*, int, byte*, int, uint*, uint>)k.Simd)(sp, sst, rp, rst, &es), $"{k.Name} trial {t}");
                Same(ec, es, $"{k.Name} sse trial {t}");
            }
            foreach (Kernel k in s_mse)
            {
                ec = es = 0;
                Same(((delegate*<byte*, int, byte*, int, uint*, uint>)k.C)(sp, sst, rp, rst, &ec),
                    ((delegate*<byte*, int, byte*, int, uint*, uint>)k.Simd)(sp, sst, rp, rst, &es), $"{k.Name} trial {t}");
                Same(ec, es, $"{k.Name} sse trial {t}");
            }
            int xo = r.Next(8), yo = r.Next(8);
            foreach (Kernel k in s_subPixVar)
            {
                ec = es = 0;
                Same(((delegate*<byte*, int, int, int, byte*, int, uint*, uint>)k.C)(sp, sst, xo, yo, rp, rst, &ec),
                    ((delegate*<byte*, int, int, int, byte*, int, uint*, uint>)k.Simd)(sp, sst, xo, yo, rp, rst, &es), $"{k.Name} {xo},{yo} trial {t}");
                Same(ec, es, $"{k.Name} sse {xo},{yo} trial {t}");
            }
            foreach (Kernel k in s_subPixAvgVar)
            {
                ec = es = 0;
                Same(((delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)k.C)(sp, sst, xo, yo, rp, rst, &ec, second.P),
                    ((delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)k.Simd)(sp, sst, xo, yo, rp, rst, &es, second.P), $"{k.Name} {xo},{yo} trial {t}");
                Same(ec, es, $"{k.Name} sse {xo},{yo} trial {t}");
            }
            int sumc, sums;
            ec = es = 0;
            sumc = sums = 0;
            vpx_get16x16var_c(sp, sst, rp, rst, &ec, &sumc);
            vpx_get16x16var_simd(sp, sst, rp, rst, &es, &sums);
            Same(ec, es, $"vpx_get16x16var sse trial {t}");
            Same(sumc, sums, $"vpx_get16x16var sum trial {t}");
            vpx_get8x8var_c(sp, sst, rp, rst, &ec, &sumc);
            vpx_get8x8var_simd(sp, sst, rp, rst, &es, &sums);
            Same(ec, es, $"vpx_get8x8var sse trial {t}");
            Same(sumc, sums, $"vpx_get8x8var sum trial {t}");
            Same(vpx_get4x4sse_cs_c(sp, sst, rp, rst), vpx_get4x4sse_cs_simd(sp, sst, rp, rst), $"vpx_get4x4sse_cs trial {t}");

            FillResidual(r, mb.S, 256, t);
            Same(vpx_get_mb_ss_c(mb.S), vpx_get_mb_ss_simd(mb.S), $"vpx_get_mb_ss trial {t}");

            int w = t % 8 == 7 ? 12 : blocks[r.Next(blocks.Length)], h = blocks[r.Next(blocks.Length)];
            FillBytes(r, pc.P, pc.Length, t >> 3);
            pc.Bytes.CopyTo(ps.Bytes);
            vpx_comp_avg_pred_c(pc.P, second.P, w, h, rp, rst);
            vpx_comp_avg_pred_simd(ps.P, second.P, w, h, rp, rst);
            Same(pc, ps, $"vpx_comp_avg_pred {w}x{h} trial {t}");
        }
    }

    // ---- avg.c ----

    [Fact]
    public void Avg()
    {
        var r = new Random(4);
        const int STRIDE = 96;
        using Mem src = new(STRIDE * 72), rf = new(STRIDE * 72);
        using Mem diff = new(64 * 64 * 2), cc = new(1024 * 2), cs = new(1024 * 2);
        using Mem v1 = new(64 * 2), v2 = new(64 * 2);
        int[] widths = { 16, 32, 64 };
        (string Name, int N, nint C, nint S)[] hadamards =
        {
            ("vpx_hadamard_8x8", 64, (nint)(delegate*<short*, nint, short*, void>)&vpx_hadamard_8x8_c, (nint)(delegate*<short*, nint, short*, void>)&vpx_hadamard_8x8_simd),
            ("vpx_hadamard_16x16", 256, (nint)(delegate*<short*, nint, short*, void>)&vpx_hadamard_16x16_c, (nint)(delegate*<short*, nint, short*, void>)&vpx_hadamard_16x16_simd),
            ("vpx_hadamard_32x32", 1024, (nint)(delegate*<short*, nint, short*, void>)&vpx_hadamard_32x32_c, (nint)(delegate*<short*, nint, short*, void>)&vpx_hadamard_32x32_simd),
        };
        for (int t = 0; t < 2000; t++)
        {
            FillBytes(r, src.P, src.Length, t);
            FillBytes(r, rf.P, rf.Length, t >> 2);
            int st = r.Next(64, STRIDE - 15), rst = r.Next(64, STRIDE - 15);
            byte* sp = src.P + r.Next(16), rp = rf.P + r.Next(16);
            Same(vpx_avg_8x8_c(sp, st), vpx_avg_8x8_simd(sp, st), $"vpx_avg_8x8 trial {t}");
            Same(vpx_avg_4x4_c(sp, st), vpx_avg_4x4_simd(sp, st), $"vpx_avg_4x4 trial {t}");
            int minc, maxc, mins, maxs;
            vpx_minmax_8x8_c(sp, st, rp, rst, &minc, &maxc);
            vpx_minmax_8x8_simd(sp, st, rp, rst, &mins, &maxs);
            Same(minc, mins, $"vpx_minmax_8x8 min trial {t}");
            Same(maxc, maxs, $"vpx_minmax_8x8 max trial {t}");

            FillResidual(r, diff.S, 64 * 64, t >> 1);
            foreach (var k in hadamards)
            {
                int size = k.N == 64 ? 8 : k.N == 256 ? 16 : 32;
                int stride = r.Next(size, 65);
                cc.Bytes.Fill(0x5A);
                cs.Bytes.Fill(0x5A);
                ((delegate*<short*, nint, short*, void>)k.C)(diff.S, stride, cc.S);
                ((delegate*<short*, nint, short*, void>)k.S)(diff.S, stride, cs.S);
                Same(cc, cs, $"{k.Name} stride {stride} pattern {(t >> 1) & 3} trial {t}");
            }

            int len = 16 << (2 * r.Next(4));
            FillResidual(r, cc.S, len, t);
            if ((t & 4) != 0)
            {
                FillShorts(r, cc.S, len, short.MinValue, short.MaxValue);
            }
            Same(vpx_satd_c(cc.S, len), vpx_satd_simd(cc.S, len), $"vpx_satd {len} trial {t}");

            int height = widths[r.Next(3)];
            v1.Bytes.Fill(0x5A);
            v2.Bytes.Fill(0x5A);
            vpx_int_pro_row_c(v1.S, rp, rst, height);
            vpx_int_pro_row_simd(v2.S, rp, rst, height);
            Same(v1, v2, $"vpx_int_pro_row {height} trial {t}");
            int width = widths[r.Next(3)];
            Same(vpx_int_pro_col_c(sp, width), vpx_int_pro_col_simd(sp, width), $"vpx_int_pro_col {width} trial {t}");

            int bwl = r.Next(1, 5);
            FillShorts(r, v1.S, 64, 0, 510);
            FillShorts(r, v2.S, 64, 0, 510);
            if ((t & 3) == 3)
            {
                new Span<short>(v1.S, 64).Fill(510);
                new Span<short>(v2.S, 64).Fill(0);
            }
            Same(vpx_vector_var_c(v1.S, v2.S, bwl), vpx_vector_var_simd(v1.S, v2.S, bwl), $"vpx_vector_var {bwl} trial {t}");
        }
    }

    // ---- quantisers ----

    /// <summary>vp9_quantize.c's invert_quant.</summary>
    private static void InvertQuant(short* quant, short* shift, int d)
    {
        int l = 31 - BitOperations.LeadingZeroCount((uint)d);
        int m = 1 + (1 << (16 + l)) / d;
        *quant = (short)(m - (1 << 16));
        *shift = (short)(1 << (16 - l));
    }

    [Fact]
    public void Quantize()
    {
        var r = new Random(5);
        using Mem coeff = new(1024 * 2), qc = new(1024 * 2), qs = new(1024 * 2), dc = new(1024 * 2), ds = new(1024 * 2);
        using Mem tabs = new(16 * 2);
        macroblock_plane* mp = (macroblock_plane*)NativeMemory.AllocZeroed((nuint)sizeof(macroblock_plane));
        (string Name, nint C, nint S)[] quantizers =
        {
            ("vp9_quantize_fp", (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vp9_quantize_fp_c,
                (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vp9_quantize_fp_simd),
            ("vpx_quantize_b", (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vpx_quantize_b_c,
                (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vpx_quantize_b_simd),
            ("vp9_quantize_fp_32x32", (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vp9_quantize_fp_32x32_c,
                (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vp9_quantize_fp_32x32_simd),
        };
        try
        {
            short* t16 = tabs.S;
            mp->round_fp = t16;
            mp->quant_fp = t16 + 2;
            mp->quant = t16 + 4;
            mp->quant_shift = t16 + 6;
            mp->zbin = t16 + 8;
            mp->round = t16 + 10;
            short* dequant = t16 + 12;
            for (int t = 0; t < 6000; t++)
            {
                // vp9_init_quantizer's tables for a random q index and sharpness.
                int q = t < 8 ? t : r.Next(256);
                int sharpness = r.Next(4) == 0 ? r.Next(1, 8) : 0;
                int adjust = 16 * (7 - sharpness) / 7;
                int dcq = vp9_dc_quant(q, 0, 8);
                int zbinFactor = q == 0 ? 64 : dcq < 148 ? 84 : 80;
                int roundFactor = q == 0 ? 64 : 48;
                if (sharpness > 0 && q > 0)
                {
                    zbinFactor = 64 + adjust;
                    roundFactor = 64 - adjust;
                }
                for (int i = 0; i < 2; i++)
                {
                    int fpFactor = q == 0 ? 64 : i == 0 ? 48 : 42;
                    if (sharpness > 0)
                    {
                        fpFactor = 64 - adjust;
                    }
                    int quant = i == 0 ? dcq : vp9_ac_quant(q, 0, 8);
                    InvertQuant(&mp->quant[i], &mp->quant_shift[i], quant);
                    mp->quant_fp[i] = (short)((1 << 16) / quant);
                    mp->round_fp[i] = (short)((fpFactor * quant) >> 7);
                    mp->zbin[i] = (short)((zbinFactor * quant + 64) >> 7);
                    mp->round[i] = (short)((roundFactor * quant) >> 7);
                    dequant[i] = (short)quant;
                }

                int tx = r.Next(4);
                ScanOrder* so = &vp9_scan_orders[tx][r.Next(4)];
                int n = 16 << (2 * tx);
                short* cp = coeff.S;
                int ac = dequant[1];
                for (int i = 0; i < 1024; i++)
                {
                    cp[i] = (t & 7) switch
                    {
                        0 or 1 => (short)r.Next(-3 * ac, 3 * ac + 1),
                        2 => r.Next(8) == 0 ? (short)r.Next(-8 * ac, 8 * ac + 1) : (short)0,
                        3 => (short)r.Next(short.MinValue, short.MaxValue + 1),
                        4 => r.Next(5) switch { 0 => short.MinValue, 1 => short.MaxValue, 2 => mp->zbin[1], 3 => (short)-mp->zbin[1], _ => (short)(mp->zbin[1] - 1) },
                        5 => (short)(r.Next(-16 * ac, 16 * ac + 1) / (1 + i)),
                        6 => (short)Math.Clamp(r.Next(-4 * ac, 4 * ac + 1) * 8, short.MinValue, short.MaxValue),
                        _ => (short)r.Next(-ac, ac + 1),
                    };
                }

                foreach (var k in quantizers)
                {
                    ushort ec = 0xEEEE, es = 0xEEEE;
                    qc.Bytes.Fill(0x5A);
                    qs.Bytes.Fill(0x5A);
                    dc.Bytes.Fill(0x5A);
                    ds.Bytes.Fill(0x5A);
                    ((delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)k.C)(cp, n, mp, qc.S, dc.S, dequant, &ec, so);
                    ((delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)k.S)(cp, n, mp, qs.S, ds.S, dequant, &es, so);
                    string what = $"{k.Name} n {n} q {q} sharpness {sharpness} pattern {t & 7} trial {t}";
                    Same(ec, es, what + " eob");
                    Same(qc, qs, what + " qcoeff");
                    Same(dc, ds, what + " dqcoeff");
                }
                if (tx == 3)
                {
                    ushort ec = 0xEEEE, es = 0xEEEE;
                    qc.Bytes.Fill(0x5A);
                    qs.Bytes.Fill(0x5A);
                    dc.Bytes.Fill(0x5A);
                    ds.Bytes.Fill(0x5A);
                    vpx_quantize_b_32x32_c(cp, mp, qc.S, dc.S, dequant, &ec, so);
                    vpx_quantize_b_32x32_simd(cp, mp, qs.S, ds.S, dequant, &es, so);
                    string what = $"vpx_quantize_b_32x32 q {q} sharpness {sharpness} pattern {t & 7} trial {t}";
                    Same(ec, es, what + " eob");
                    Same(qc, qs, what + " qcoeff");
                    Same(dc, ds, what + " dqcoeff");
                }
            }
        }
        finally
        {
            NativeMemory.Free(mp);
        }
    }

    [Fact]
    public void BlockError()
    {
        var r = new Random(6);
        using Mem coeff = new(1024 * 2), dq = new(1024 * 2);
        for (int t = 0; t < 4000; t++)
        {
            int n = 16 << (2 * r.Next(4));
            short* c = coeff.S, d = dq.S;
            for (int i = 0; i < n; i++)
            {
                switch (t & 3)
                {
                    case 0:
                        c[i] = (short)r.Next(-4096, 4097);
                        d[i] = (short)Math.Clamp(c[i] + r.Next(-64, 65), short.MinValue, short.MaxValue);
                        break;
                    case 1:
                        c[i] = (short)r.Next(short.MinValue, short.MaxValue + 1);
                        d[i] = (short)r.Next(short.MinValue, short.MaxValue + 1);
                        break;
                    case 2:
                        c[i] = r.Next(3) switch { 0 => short.MinValue, 1 => short.MaxValue, _ => (short)0 };
                        d[i] = r.Next(3) switch { 0 => short.MinValue, 1 => short.MaxValue, _ => (short)0 };
                        break;
                    default:
                        c[i] = (short)r.Next(-16000, 16001);
                        d[i] = (short)r.Next(-16000, 16001);
                        break;
                }
            }
            long sc = -1, ss = -2;
            Same(vp9_block_error_c(c, d, n, &sc), vp9_block_error_simd(c, d, n, &ss), $"vp9_block_error {n} pattern {t & 3} trial {t}");
            Same(sc, ss, $"vp9_block_error ssz {n} pattern {t & 3} trial {t}");
            Same(vp9_block_error_fp_c(c, d, n), vp9_block_error_fp_simd(c, d, n), $"vp9_block_error_fp {n} pattern {t & 3} trial {t}");
        }
    }

    [Fact]
    public void Subtract()
    {
        var r = new Random(7);
        const int STRIDE = 96;
        using Mem src = new(STRIDE * 64 + 16), pred = new(STRIDE * 64 + 16), dc = new(80 * 64 * 2), ds = new(80 * 64 * 2);
        int[] blocks = { 4, 8, 16, 32, 64 };
        for (int t = 0; t < 2000; t++)
        {
            int rows = blocks[r.Next(5)], cols = t % 8 == 7 ? 12 : blocks[r.Next(5)];
            FillBytes(r, src.P, src.Length, t);
            FillBytes(r, pred.P, pred.Length, t >> 2);
            dc.Bytes.Fill(0x5A);
            ds.Bytes.Fill(0x5A);
            int dst = r.Next(cols, 81), sst = r.Next(cols, STRIDE + 1), pst = r.Next(cols, STRIDE + 1);
            byte* sp = src.P + r.Next(16), pp = pred.P + r.Next(16);
            if (rows == 64)
            {
                sst = Math.Min(sst, STRIDE - 1);
                pst = Math.Min(pst, STRIDE - 1);
            }
            vpx_subtract_block_c(rows, cols, dc.S, dst, sp, sst, pp, pst);
            vpx_subtract_block_simd(rows, cols, ds.S, dst, sp, sst, pp, pst);
            Same(dc, ds, $"vpx_subtract_block {cols}x{rows} trial {t}");
        }
    }

    // ---- loop filters ----

    /// <summary>
    /// Pixels around an edge at (24, 24) in a 64 x 64 block: each line across the edge is noise, a
    /// smooth run (so flat), a step of up to 40 between two smooth sides, or extremes.
    /// </summary>
    private static void FillEdge(Random r, byte* p, bool horizontal)
    {
        for (int along = 0; along < 64; along++)
        {
            int kind = r.Next(4), a = r.Next(256), d = r.Next(-40, 41), noise = r.Next(3);
            for (int across = 0; across < 64; across++)
            {
                int v = kind switch
                {
                    0 => r.Next(256),
                    1 => a + r.Next(-noise, noise + 1),
                    2 => a + (across >= 24 ? d : 0) + r.Next(-noise, noise + 1),
                    _ => r.Next(2) * 255,
                };
                p[horizontal ? across * 64 + along : along * 64 + across] = (byte)Math.Clamp(v, 0, 255);
            }
        }
    }

    /// <summary>A filter level's limits as vp9_loopfilter.c makes them, or any bytes.</summary>
    private static void Limits(Random r, byte* l, int t)
    {
        if ((t & 1) == 0)
        {
            int level = r.Next(64), sharpness = r.Next(8);
            int limit = level >> ((sharpness > 0 ? 1 : 0) + (sharpness > 4 ? 1 : 0));
            if (sharpness > 0 && limit > 9 - sharpness)
            {
                limit = 9 - sharpness;
            }
            limit = Math.Max(limit, 1);
            l[0] = (byte)(2 * (level + 2) + limit);
            l[1] = (byte)limit;
            l[2] = (byte)(level >> 4);
        }
        else
        {
            l[0] = (byte)(t % 7 == 0 ? 255 : r.Next(256));
            l[1] = (byte)r.Next(256);
            l[2] = (byte)r.Next(256);
        }
    }

    [Fact]
    public void LoopFilter()
    {
        var r = new Random(8);
        using Mem bc = new(64 * 64), bs = new(64 * 64), lims = new(6);
        (string Name, bool Horizontal, nint C, nint S)[] singles =
        {
            ("vpx_lpf_horizontal_4", true, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_horizontal_4_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_horizontal_4_simd),
            ("vpx_lpf_horizontal_8", true, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_horizontal_8_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_horizontal_8_simd),
            ("vpx_lpf_horizontal_16", true, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_horizontal_16_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_horizontal_16_simd),
            ("vpx_lpf_horizontal_16_dual", true, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_horizontal_16_dual_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_horizontal_16_dual_simd),
            ("vpx_lpf_vertical_4", false, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_vertical_4_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_vertical_4_simd),
            ("vpx_lpf_vertical_8", false, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_vertical_8_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_vertical_8_simd),
            ("vpx_lpf_vertical_16", false, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_vertical_16_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_vertical_16_simd),
            ("vpx_lpf_vertical_16_dual", false, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_vertical_16_dual_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_vertical_16_dual_simd),
        };
        (string Name, bool Horizontal, nint C, nint S)[] duals =
        {
            ("vpx_lpf_horizontal_4_dual", true, (nint)(delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_horizontal_4_dual_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_horizontal_4_dual_simd),
            ("vpx_lpf_horizontal_8_dual", true, (nint)(delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_horizontal_8_dual_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_horizontal_8_dual_simd),
            ("vpx_lpf_vertical_4_dual", false, (nint)(delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_vertical_4_dual_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_vertical_4_dual_simd),
            ("vpx_lpf_vertical_8_dual", false, (nint)(delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)&loopfilter_dsp.vpx_lpf_vertical_8_dual_c, (nint)(delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)&loopfilter_simd.vpx_lpf_vertical_8_dual_simd),
        };
        byte* l = lims.P;
        for (int t = 0; t < 3000; t++)
        {
            foreach (var k in singles)
            {
                FillEdge(r, bc.P, k.Horizontal);
                bc.Bytes.CopyTo(bs.Bytes);
                Limits(r, l, t);
                byte* sc = bc.P + 24 * 64 + 24, ss = bs.P + 24 * 64 + 24;
                ((delegate*<byte*, int, byte*, byte*, byte*, void>)k.C)(sc, 64, l, l + 1, l + 2);
                ((delegate*<byte*, int, byte*, byte*, byte*, void>)k.S)(ss, 64, l, l + 1, l + 2);
                Same(bc, bs, $"{k.Name} blimit {l[0]} limit {l[1]} thresh {l[2]} trial {t}");
            }
            foreach (var k in duals)
            {
                FillEdge(r, bc.P, k.Horizontal);
                bc.Bytes.CopyTo(bs.Bytes);
                Limits(r, l, t);
                Limits(r, l + 3, t >> 1);
                byte* sc = bc.P + 24 * 64 + 24, ss = bs.P + 24 * 64 + 24;
                ((delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)k.C)(sc, 64, l, l + 1, l + 2, l + 3, l + 4, l + 5);
                ((delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void>)k.S)(ss, 64, l, l + 1, l + 2, l + 3, l + 4, l + 5);
                Same(bc, bs, $"{k.Name} limits {l[0]}/{l[1]}/{l[2]} {l[3]}/{l[4]}/{l[5]} trial {t}");
            }
        }
    }

    // ---- transforms ----

    /// <summary>Coefficients: 0 small and sparse (as dequantised), 1 a DC alone, 2 any 16-bit values, 3 extremes.</summary>
    private static void FillCoeffs(Random r, short* p, int n, int pattern)
    {
        new Span<short>(p, n).Clear();
        switch (pattern & 3)
        {
            case 0:
                for (int i = 0; i < n; i++)
                {
                    if (r.Next(3) == 0)
                    {
                        p[i] = (short)(r.Next(-64, 65) * r.Next(1, 40));
                    }
                }
                break;
            case 1:
                p[0] = (short)r.Next(short.MinValue, short.MaxValue + 1);
                break;
            case 2:
                FillShorts(r, p, n, short.MinValue, short.MaxValue);
                break;
            default:
                for (int i = 0; i < n; i++)
                {
                    p[i] = r.Next(3) switch { 0 => short.MinValue, 1 => short.MaxValue, _ => 0 };
                }
                break;
        }
    }

    [Fact]
    public void Transforms()
    {
        var r = new Random(9);
        const int STRIDE = 40;
        using Mem src = new(STRIDE * 8 * 2), oc = new(64 * 2), os = new(64 * 2), coeffs = new(64 * 2);
        using Mem dc = new(STRIDE * 8), ds = new(STRIDE * 8);
        (int N, string Name, nint C, nint S)[] fwd =
        {
            (4, "vpx_fdct4x4", (nint)(delegate*<short*, short*, int, void>)&fwd_txfm.vpx_fdct4x4_c, (nint)(delegate*<short*, short*, int, void>)&txfm_simd.vpx_fdct4x4_simd),
            (8, "vpx_fdct8x8", (nint)(delegate*<short*, short*, int, void>)&fwd_txfm.vpx_fdct8x8_c, (nint)(delegate*<short*, short*, int, void>)&txfm_simd.vpx_fdct8x8_simd),
        };
        (int N, string Name, nint C, nint S)[] inv =
        {
            (4, "vpx_idct4x4_16_add", (nint)(delegate*<short*, byte*, int, void>)&inv_txfm.vpx_idct4x4_16_add_c, (nint)(delegate*<short*, byte*, int, void>)&txfm_simd.vpx_idct4x4_16_add_simd),
            (4, "vpx_idct4x4_1_add", (nint)(delegate*<short*, byte*, int, void>)&inv_txfm.vpx_idct4x4_1_add_c, (nint)(delegate*<short*, byte*, int, void>)&txfm_simd.vpx_idct4x4_1_add_simd),
            (8, "vpx_idct8x8_64_add", (nint)(delegate*<short*, byte*, int, void>)&inv_txfm.vpx_idct8x8_64_add_c, (nint)(delegate*<short*, byte*, int, void>)&txfm_simd.vpx_idct8x8_64_add_simd),
            (8, "vpx_idct8x8_12_add", (nint)(delegate*<short*, byte*, int, void>)&inv_txfm.vpx_idct8x8_12_add_c, (nint)(delegate*<short*, byte*, int, void>)&txfm_simd.vpx_idct8x8_12_add_simd),
            (8, "vpx_idct8x8_1_add", (nint)(delegate*<short*, byte*, int, void>)&inv_txfm.vpx_idct8x8_1_add_c, (nint)(delegate*<short*, byte*, int, void>)&txfm_simd.vpx_idct8x8_1_add_simd),
        };
        for (int t = 0; t < 20000; t++)
        {
            foreach (var k in fwd)
            {
                int stride = r.Next(k.N, STRIDE + 1);
                FillResidual(r, src.S, src.Length / 2, t);
                oc.Bytes.Fill(0x5A);
                os.Bytes.Fill(0x5A);
                ((delegate*<short*, short*, int, void>)k.C)(src.S, oc.S, stride);
                ((delegate*<short*, short*, int, void>)k.S)(src.S, os.S, stride);
                Same(oc, os, $"{k.Name} stride {stride} pattern {t & 3} trial {t}");
            }
            foreach (var k in inv)
            {
                int stride = r.Next(k.N, STRIDE + 1);
                FillCoeffs(r, coeffs.S, 64, t);
                FillBytes(r, dc.P, dc.Length, t >> 2);
                dc.Bytes.CopyTo(ds.Bytes);
                ((delegate*<short*, byte*, int, void>)k.C)(coeffs.S, dc.P, stride);
                ((delegate*<short*, byte*, int, void>)k.S)(coeffs.S, ds.P, stride);
                Same(dc, ds, $"{k.Name} stride {stride} pattern {t & 3} trial {t}");
            }
        }
    }

    // ---- intra predictors ----

    private static readonly (int Bs, string Name, nint C, nint S)[] s_intraPred =
    {
        (4, "vpx_dc_predictor_4x4", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_predictor_4x4_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_predictor_4x4_simd),
        (8, "vpx_dc_predictor_8x8", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_predictor_8x8_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_predictor_8x8_simd),
        (16, "vpx_dc_predictor_16x16", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_predictor_16x16_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_predictor_16x16_simd),
        (32, "vpx_dc_predictor_32x32", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_predictor_32x32_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_predictor_32x32_simd),
        (4, "vpx_dc_top_predictor_4x4", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_top_predictor_4x4_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_top_predictor_4x4_simd),
        (8, "vpx_dc_top_predictor_8x8", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_top_predictor_8x8_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_top_predictor_8x8_simd),
        (16, "vpx_dc_top_predictor_16x16", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_top_predictor_16x16_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_top_predictor_16x16_simd),
        (32, "vpx_dc_top_predictor_32x32", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_top_predictor_32x32_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_top_predictor_32x32_simd),
        (4, "vpx_dc_left_predictor_4x4", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_left_predictor_4x4_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_left_predictor_4x4_simd),
        (8, "vpx_dc_left_predictor_8x8", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_left_predictor_8x8_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_left_predictor_8x8_simd),
        (16, "vpx_dc_left_predictor_16x16", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_left_predictor_16x16_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_left_predictor_16x16_simd),
        (32, "vpx_dc_left_predictor_32x32", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_left_predictor_32x32_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_left_predictor_32x32_simd),
        (4, "vpx_dc_128_predictor_4x4", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_128_predictor_4x4_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_128_predictor_4x4_simd),
        (8, "vpx_dc_128_predictor_8x8", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_128_predictor_8x8_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_128_predictor_8x8_simd),
        (16, "vpx_dc_128_predictor_16x16", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_128_predictor_16x16_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_128_predictor_16x16_simd),
        (32, "vpx_dc_128_predictor_32x32", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_dc_128_predictor_32x32_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_dc_128_predictor_32x32_simd),
        (4, "vpx_v_predictor_4x4", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_v_predictor_4x4_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_v_predictor_4x4_simd),
        (8, "vpx_v_predictor_8x8", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_v_predictor_8x8_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_v_predictor_8x8_simd),
        (16, "vpx_v_predictor_16x16", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_v_predictor_16x16_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_v_predictor_16x16_simd),
        (32, "vpx_v_predictor_32x32", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_v_predictor_32x32_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_v_predictor_32x32_simd),
        (4, "vpx_h_predictor_4x4", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_h_predictor_4x4_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_h_predictor_4x4_simd),
        (8, "vpx_h_predictor_8x8", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_h_predictor_8x8_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_h_predictor_8x8_simd),
        (16, "vpx_h_predictor_16x16", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_h_predictor_16x16_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_h_predictor_16x16_simd),
        (32, "vpx_h_predictor_32x32", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_h_predictor_32x32_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_h_predictor_32x32_simd),
        (4, "vpx_tm_predictor_4x4", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_tm_predictor_4x4_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_tm_predictor_4x4_simd),
        (8, "vpx_tm_predictor_8x8", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_tm_predictor_8x8_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_tm_predictor_8x8_simd),
        (16, "vpx_tm_predictor_16x16", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_tm_predictor_16x16_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_tm_predictor_16x16_simd),
        (32, "vpx_tm_predictor_32x32", (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred.vpx_tm_predictor_32x32_c, (nint)(delegate*<byte*, nint, byte*, byte*, void>)&intrapred_simd.vpx_tm_predictor_32x32_simd),
    };

    [Fact]
    public void IntraPredictors()
    {
        var r = new Random(10);
        const int STRIDE = 48;
        using Mem edge = new(128), dc = new(STRIDE * 32), ds = new(STRIDE * 32);
        for (int t = 0; t < 2000; t++)
        {
            foreach (var k in s_intraPred)
            {
                FillBytes(r, edge.P, edge.Length, t);
                FillBytes(r, dc.P, dc.Length, t >> 2);
                dc.Bytes.CopyTo(ds.Bytes);
                int stride = r.Next(k.Bs, STRIDE + 1);
                byte* above = edge.P + 16, left = edge.P + 80;   // above[-1] is TM's top left
                ((delegate*<byte*, nint, byte*, byte*, void>)k.C)(dc.P, stride, above, left);
                ((delegate*<byte*, nint, byte*, byte*, void>)k.S)(ds.P, stride, above, left);
                Same(dc, ds, $"{k.Name} stride {stride} pattern {t & 3} trial {t}");
            }
        }
    }

    // ---- the block sizes' tables ----

    private static readonly Kernel[] s_sad =
    {
        new(64, 64, "vpx_sad64x64_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad64x64_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad64x64_simd),
        new(64, 32, "vpx_sad64x32_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad64x32_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad64x32_simd),
        new(32, 64, "vpx_sad32x64_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad32x64_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad32x64_simd),
        new(32, 32, "vpx_sad32x32_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad32x32_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad32x32_simd),
        new(32, 16, "vpx_sad32x16_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad32x16_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad32x16_simd),
        new(16, 32, "vpx_sad16x32_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad16x32_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad16x32_simd),
        new(16, 16, "vpx_sad16x16_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad16x16_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad16x16_simd),
        new(16, 8, "vpx_sad16x8_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad16x8_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad16x8_simd),
        new(8, 16, "vpx_sad8x16_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad8x16_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad8x16_simd),
        new(8, 8, "vpx_sad8x8_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad8x8_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad8x8_simd),
        new(8, 4, "vpx_sad8x4_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad8x4_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad8x4_simd),
        new(4, 8, "vpx_sad4x8_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad4x8_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad4x8_simd),
        new(4, 4, "vpx_sad4x4_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad4x4_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad4x4_simd),
    };

    private static readonly Kernel[] s_sadSkip =
    {
        new(64, 64, "vpx_sad_skip_64x64_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_64x64_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_64x64_simd),
        new(64, 32, "vpx_sad_skip_64x32_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_64x32_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_64x32_simd),
        new(32, 64, "vpx_sad_skip_32x64_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_32x64_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_32x64_simd),
        new(32, 32, "vpx_sad_skip_32x32_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_32x32_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_32x32_simd),
        new(32, 16, "vpx_sad_skip_32x16_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_32x16_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_32x16_simd),
        new(16, 32, "vpx_sad_skip_16x32_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_16x32_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_16x32_simd),
        new(16, 16, "vpx_sad_skip_16x16_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_16x16_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_16x16_simd),
        new(16, 8, "vpx_sad_skip_16x8_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_16x8_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_16x8_simd),
        new(8, 16, "vpx_sad_skip_8x16_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_8x16_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_8x16_simd),
        new(8, 8, "vpx_sad_skip_8x8_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_8x8_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_8x8_simd),
        new(8, 4, "vpx_sad_skip_8x4_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_8x4_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_8x4_simd),
        new(4, 8, "vpx_sad_skip_4x8_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_4x8_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_4x8_simd),
        new(4, 4, "vpx_sad_skip_4x4_c", (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_4x4_c, (nint)(delegate*<byte*, int, byte*, int, uint>)&vpx_sad_skip_4x4_simd),
    };

    private static readonly Kernel[] s_sadAvg =
    {
        new(64, 64, "vpx_sad64x64_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad64x64_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad64x64_avg_simd),
        new(64, 32, "vpx_sad64x32_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad64x32_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad64x32_avg_simd),
        new(32, 64, "vpx_sad32x64_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad32x64_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad32x64_avg_simd),
        new(32, 32, "vpx_sad32x32_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad32x32_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad32x32_avg_simd),
        new(32, 16, "vpx_sad32x16_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad32x16_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad32x16_avg_simd),
        new(16, 32, "vpx_sad16x32_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad16x32_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad16x32_avg_simd),
        new(16, 16, "vpx_sad16x16_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad16x16_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad16x16_avg_simd),
        new(16, 8, "vpx_sad16x8_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad16x8_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad16x8_avg_simd),
        new(8, 16, "vpx_sad8x16_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad8x16_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad8x16_avg_simd),
        new(8, 8, "vpx_sad8x8_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad8x8_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad8x8_avg_simd),
        new(8, 4, "vpx_sad8x4_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad8x4_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad8x4_avg_simd),
        new(4, 8, "vpx_sad4x8_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad4x8_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad4x8_avg_simd),
        new(4, 4, "vpx_sad4x4_avg_c", (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad4x4_avg_c, (nint)(delegate*<byte*, int, byte*, int, byte*, uint>)&vpx_sad4x4_avg_simd),
    };

    private static readonly Kernel[] s_sad4d =
    {
        new(64, 64, "vpx_sad64x64x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad64x64x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad64x64x4d_simd),
        new(64, 32, "vpx_sad64x32x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad64x32x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad64x32x4d_simd),
        new(32, 64, "vpx_sad32x64x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad32x64x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad32x64x4d_simd),
        new(32, 32, "vpx_sad32x32x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad32x32x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad32x32x4d_simd),
        new(32, 16, "vpx_sad32x16x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad32x16x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad32x16x4d_simd),
        new(16, 32, "vpx_sad16x32x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad16x32x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad16x32x4d_simd),
        new(16, 16, "vpx_sad16x16x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad16x16x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad16x16x4d_simd),
        new(16, 8, "vpx_sad16x8x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad16x8x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad16x8x4d_simd),
        new(8, 16, "vpx_sad8x16x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad8x16x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad8x16x4d_simd),
        new(8, 8, "vpx_sad8x8x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad8x8x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad8x8x4d_simd),
        new(8, 4, "vpx_sad8x4x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad8x4x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad8x4x4d_simd),
        new(4, 8, "vpx_sad4x8x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad4x8x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad4x8x4d_simd),
        new(4, 4, "vpx_sad4x4x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad4x4x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad4x4x4d_simd),
    };

    private static readonly Kernel[] s_sadSkip4d =
    {
        new(64, 64, "vpx_sad_skip_64x64x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_64x64x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_64x64x4d_simd),
        new(64, 32, "vpx_sad_skip_64x32x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_64x32x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_64x32x4d_simd),
        new(32, 64, "vpx_sad_skip_32x64x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_32x64x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_32x64x4d_simd),
        new(32, 32, "vpx_sad_skip_32x32x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_32x32x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_32x32x4d_simd),
        new(32, 16, "vpx_sad_skip_32x16x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_32x16x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_32x16x4d_simd),
        new(16, 32, "vpx_sad_skip_16x32x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_16x32x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_16x32x4d_simd),
        new(16, 16, "vpx_sad_skip_16x16x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_16x16x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_16x16x4d_simd),
        new(16, 8, "vpx_sad_skip_16x8x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_16x8x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_16x8x4d_simd),
        new(8, 16, "vpx_sad_skip_8x16x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_8x16x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_8x16x4d_simd),
        new(8, 8, "vpx_sad_skip_8x8x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_8x8x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_8x8x4d_simd),
        new(8, 4, "vpx_sad_skip_8x4x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_8x4x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_8x4x4d_simd),
        new(4, 8, "vpx_sad_skip_4x8x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_4x8x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_4x8x4d_simd),
        new(4, 4, "vpx_sad_skip_4x4x4d_c", (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_4x4x4d_c, (nint)(delegate*<byte*, int, byte**, int, uint*, void>)&vpx_sad_skip_4x4x4d_simd),
    };

    private static readonly Kernel[] s_variance =
    {
        new(64, 64, "vpx_variance64x64_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance64x64_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance64x64_simd),
        new(64, 32, "vpx_variance64x32_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance64x32_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance64x32_simd),
        new(32, 64, "vpx_variance32x64_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance32x64_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance32x64_simd),
        new(32, 32, "vpx_variance32x32_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance32x32_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance32x32_simd),
        new(32, 16, "vpx_variance32x16_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance32x16_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance32x16_simd),
        new(16, 32, "vpx_variance16x32_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance16x32_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance16x32_simd),
        new(16, 16, "vpx_variance16x16_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance16x16_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance16x16_simd),
        new(16, 8, "vpx_variance16x8_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance16x8_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance16x8_simd),
        new(8, 16, "vpx_variance8x16_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance8x16_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance8x16_simd),
        new(8, 8, "vpx_variance8x8_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance8x8_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance8x8_simd),
        new(8, 4, "vpx_variance8x4_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance8x4_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance8x4_simd),
        new(4, 8, "vpx_variance4x8_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance4x8_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance4x8_simd),
        new(4, 4, "vpx_variance4x4_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance4x4_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_variance4x4_simd),
    };

    private static readonly Kernel[] s_subPixVar =
    {
        new(64, 64, "vpx_sub_pixel_variance64x64_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance64x64_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance64x64_simd),
        new(64, 32, "vpx_sub_pixel_variance64x32_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance64x32_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance64x32_simd),
        new(32, 64, "vpx_sub_pixel_variance32x64_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance32x64_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance32x64_simd),
        new(32, 32, "vpx_sub_pixel_variance32x32_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance32x32_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance32x32_simd),
        new(32, 16, "vpx_sub_pixel_variance32x16_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance32x16_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance32x16_simd),
        new(16, 32, "vpx_sub_pixel_variance16x32_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance16x32_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance16x32_simd),
        new(16, 16, "vpx_sub_pixel_variance16x16_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance16x16_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance16x16_simd),
        new(16, 8, "vpx_sub_pixel_variance16x8_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance16x8_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance16x8_simd),
        new(8, 16, "vpx_sub_pixel_variance8x16_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance8x16_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance8x16_simd),
        new(8, 8, "vpx_sub_pixel_variance8x8_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance8x8_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance8x8_simd),
        new(8, 4, "vpx_sub_pixel_variance8x4_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance8x4_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance8x4_simd),
        new(4, 8, "vpx_sub_pixel_variance4x8_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance4x8_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance4x8_simd),
        new(4, 4, "vpx_sub_pixel_variance4x4_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance4x4_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, uint>)&vpx_sub_pixel_variance4x4_simd),
    };

    private static readonly Kernel[] s_subPixAvgVar =
    {
        new(64, 64, "vpx_sub_pixel_avg_variance64x64_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance64x64_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance64x64_simd),
        new(64, 32, "vpx_sub_pixel_avg_variance64x32_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance64x32_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance64x32_simd),
        new(32, 64, "vpx_sub_pixel_avg_variance32x64_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance32x64_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance32x64_simd),
        new(32, 32, "vpx_sub_pixel_avg_variance32x32_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance32x32_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance32x32_simd),
        new(32, 16, "vpx_sub_pixel_avg_variance32x16_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance32x16_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance32x16_simd),
        new(16, 32, "vpx_sub_pixel_avg_variance16x32_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance16x32_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance16x32_simd),
        new(16, 16, "vpx_sub_pixel_avg_variance16x16_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance16x16_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance16x16_simd),
        new(16, 8, "vpx_sub_pixel_avg_variance16x8_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance16x8_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance16x8_simd),
        new(8, 16, "vpx_sub_pixel_avg_variance8x16_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance8x16_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance8x16_simd),
        new(8, 8, "vpx_sub_pixel_avg_variance8x8_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance8x8_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance8x8_simd),
        new(8, 4, "vpx_sub_pixel_avg_variance8x4_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance8x4_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance8x4_simd),
        new(4, 8, "vpx_sub_pixel_avg_variance4x8_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance4x8_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance4x8_simd),
        new(4, 4, "vpx_sub_pixel_avg_variance4x4_c", (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance4x4_c, (nint)(delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)&vpx_sub_pixel_avg_variance4x4_simd),
    };

    private static readonly Kernel[] s_mse =
    {
        new(16, 16, "vpx_mse16x16_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse16x16_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse16x16_simd),
        new(16, 8, "vpx_mse16x8_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse16x8_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse16x8_simd),
        new(8, 16, "vpx_mse8x16_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse8x16_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse8x16_simd),
        new(8, 8, "vpx_mse8x8_c", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse8x8_c, (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse8x8_simd),
    };
}
