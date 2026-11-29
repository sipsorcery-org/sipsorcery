//-----------------------------------------------------------------------------
// Filename: KernelFixtures.cs
//
// Description: Replays the C kernel fixtures (thirdparty/libvpx-vp9-dotnet-port/
// refharness/src/kernels_dsp.c, written to reference/kernels.tsv by
// "vp9ref kernels") against the ported kernels. Each procedure below mirrors
// one C procedure draw for draw: the same xorshift32, the same fill order and
// the same output bytes, whose MD5 must match the C row.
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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Xunit;
using static SIPSorcery.VP9.avg;
using static SIPSorcery.VP9.fwd_txfm;
using static SIPSorcery.VP9.intrapred;
using static SIPSorcery.VP9.inv_txfm;
using static SIPSorcery.VP9.loopfilter_dsp;
using static SIPSorcery.VP9.quantize_dsp;
using static SIPSorcery.VP9.sse;
using static SIPSorcery.VP9.subtract;
using static SIPSorcery.VP9.sum_squares;
using static SIPSorcery.VP9.vp9_dct;
using static SIPSorcery.VP9.vp9_filter;
using static SIPSorcery.VP9.vp9_idct;
using static SIPSorcery.VP9.vp9_quantize;
using static SIPSorcery.VP9.vp9_rdopt;
using static SIPSorcery.VP9.vp9_scan;
using static SIPSorcery.VP9.vpx_convolve;
using static SIPSorcery.VP9.vpx_variance;

namespace SIPSorcery.VP9.UnitTest;

public unsafe class KernelFixtures
{
    private const int SEEDS = 24;

    /// <summary>reference/kernels.tsv: "group\tkernel\tparams" to the MD5 of the outputs.</summary>
    private static readonly Lazy<Dictionary<string, string>> s_reference = new(() =>
        File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "kernels.tsv"))
            .Where(l => l.Length > 0)
            .ToDictionary(l => l.Substring(0, l.LastIndexOf('\t')), l => l.Substring(l.LastIndexOf('\t') + 1)));

    /// <summary>kernels.h krng: xorshift32, seeded so that a seed is never 0.</summary>
    private struct Rng
    {
        private uint _s;

        public Rng(int seed) => _s = unchecked((uint)seed * 2654435761U + 0x12345U);

        public uint Next()
        {
            uint x = _s;
            x ^= x << 13;
            x ^= x >> 17;
            x ^= x << 5;
            _s = x;
            return x;
        }

        /// <summary>Uniform in [lo, hi].</summary>
        public int Range(int lo, int hi) => lo + (int)(Next() % (uint)(hi - lo + 1));

        public void FillU8(byte* b, int n)
        {
            for (int i = 0; i < n; i++)
            {
                b[i] = (byte)(Next() >> 24);
            }
        }

        public void FillU8Smooth(byte* b, int n, int @base, int amp)
        {
            for (int i = 0; i < n; i++)
            {
                b[i] = Clamp(@base + Range(-amp, amp));
            }
        }

        public void FillI16(short* b, int n, int lo, int hi)
        {
            for (int i = 0; i < n; i++)
            {
                b[i] = (short)Range(lo, hi);
            }
        }
    }

    private static byte Clamp(int v) => (byte)(v < 0 ? 0 : v > 255 ? 255 : v);

    private static void Put32(byte* p, uint v) => *(uint*)p = v;

    /// <summary>Collects the rows one procedure emits, as kernels_dsp.c kemit writes them.</summary>
    private sealed class Rows
    {
        public readonly List<(string Key, string Md5)> List = new();

        public void Emit(string group, string kernel, string parameters, void* buf, int n)
        {
            string md5 = Convert.ToHexString(MD5.HashData(new ReadOnlySpan<byte>(buf, n))).ToLowerInvariant();
            List.Add((group + "\t" + kernel + "\t" + parameters, md5));
        }
    }

    public static IEnumerable<object[]> Procedures() =>
        new[] { "itx", "ipred", "lpf", "conv", "fdct", "quant", "blk", "var_misc", "avg" }.Select(p => new object[] { p });

    private static Rows Run(string procedure)
    {
        var rows = new Rows();
        switch (procedure)
        {
            case "itx": RunItx(rows); break;
            case "ipred": RunIpred(rows); break;
            case "lpf": RunLpf(rows); break;
            case "conv": RunConv(rows); break;
            case "fdct": RunFdct(rows); break;
            case "quant": RunQuant(rows); break;
            case "blk": RunBlk(rows); break;
            case "var_misc": RunVarMisc(rows); break;
            case "avg": RunAvg(rows); break;
            default: throw new ArgumentException(procedure);
        }
        return rows;
    }

    [Theory]
    [MemberData(nameof(Procedures))]
    public void KernelsMatchReference(string procedure)
    {
        var reference = s_reference.Value;
        var rows = Run(procedure);
        Assert.NotEmpty(rows.List);
        var bad = new List<string>();
        foreach (var (key, md5) in rows.List)
        {
            if (!reference.TryGetValue(key, out string expected))
            {
                bad.Add(key + ": no reference row");
            }
            else if (expected != md5)
            {
                bad.Add(key + ": expected " + expected + ", got " + md5);
            }
        }
        Assert.True(bad.Count == 0, $"{bad.Count} of {rows.List.Count} rows differ:\n" + string.Join("\n", bad.Take(20)));
    }

    /// <summary>Every row of kernels.tsv comes from one of the procedures above.</summary>
    [Fact]
    public void ProceduresCoverTheReference()
    {
        var keys = new HashSet<string>(Procedures().SelectMany(p => Run((string)p[0]).List.Select(r => r.Key)));
        var missing = s_reference.Value.Keys.Where(k => !keys.Contains(k)).ToList();
        Assert.True(missing.Count == 0, $"{missing.Count} reference rows not replayed, e.g. {missing.FirstOrDefault()}");
    }

    // ---------------------------------------------------------------- itx ----

    private readonly struct Itx
    {
        public readonly string Name;
        public readonly delegate*<short*, byte*, int, void> Fn;
        public readonly int Size;

        public Itx(string name, delegate*<short*, byte*, int, void> fn, int size)
        {
            Name = name;
            Fn = fn;
            Size = size;
        }
    }

    private readonly struct Iht
    {
        public readonly string Name;
        public readonly delegate*<short*, byte*, int, int, void> Fn;
        public readonly int Size;

        public Iht(string name, delegate*<short*, byte*, int, int, void> fn, int size)
        {
            Name = name;
            Fn = fn;
            Size = size;
        }
    }

    private static void ItxInputs(ref Rng r, int size, short* coeff, byte* dest)
    {
        int ck = r.Range(0, 4);
        new Span<short>(coeff, 1024).Clear();
        r.FillU8(dest, 64 * 64);
        switch (ck)
        {
            case 0:
                r.FillI16(coeff, size * size, -256, 255);
                break;
            case 1:
            case 2:
                int q = ck == 1 ? size / 2 : (size > 4 ? 4 : 2);
                for (int rr = 0; rr < q; rr++)
                {
                    for (int c = 0; c < q; c++)
                    {
                        coeff[rr * size + c] = (short)r.Range(-2048, 2047);
                    }
                }
                break;
            case 3:
                coeff[0] = (short)r.Range(-4096, 4095);
                break;
            default:
                r.FillI16(coeff, size * size, -4096, 4095);
                break;
        }
    }

    private static void RunItx(Rows rows)
    {
        var k = new Itx[]
        {
            new("vpx_idct4x4_16_add", &vpx_idct4x4_16_add_c, 4),
            new("vpx_idct4x4_1_add", &vpx_idct4x4_1_add_c, 4),
            new("vpx_idct8x8_64_add", &vpx_idct8x8_64_add_c, 8),
            new("vpx_idct8x8_12_add", &vpx_idct8x8_12_add_c, 8),
            new("vpx_idct8x8_1_add", &vpx_idct8x8_1_add_c, 8),
            new("vpx_idct16x16_256_add", &vpx_idct16x16_256_add_c, 16),
            new("vpx_idct16x16_38_add", &vpx_idct16x16_38_add_c, 16),
            new("vpx_idct16x16_10_add", &vpx_idct16x16_10_add_c, 16),
            new("vpx_idct16x16_1_add", &vpx_idct16x16_1_add_c, 16),
            new("vpx_idct32x32_1024_add", &vpx_idct32x32_1024_add_c, 32),
            new("vpx_idct32x32_135_add", &vpx_idct32x32_135_add_c, 32),
            new("vpx_idct32x32_34_add", &vpx_idct32x32_34_add_c, 32),
            new("vpx_idct32x32_1_add", &vpx_idct32x32_1_add_c, 32),
            new("vpx_iwht4x4_16_add", &vpx_iwht4x4_16_add_c, 4),
            new("vpx_iwht4x4_1_add", &vpx_iwht4x4_1_add_c, 4),
        };
        var h = new Iht[]
        {
            new("vp9_iht4x4_16_add", &vp9_iht4x4_16_add_c, 4),
            new("vp9_iht8x8_64_add", &vp9_iht8x8_64_add_c, 8),
            new("vp9_iht16x16_256_add", &vp9_iht16x16_256_add_c, 16),
        };
        short* coeff = stackalloc short[1024];
        byte* dest = stackalloc byte[64 * 64];
        foreach (var t in k)
        {
            for (int s = 1; s <= SEEDS; s++)
            {
                var r = new Rng(s);
                ItxInputs(ref r, t.Size, coeff, dest);
                t.Fn(coeff, dest, 64);
                rows.Emit("itx", t.Name, $"seed={s}", dest, 64 * 64);
            }
        }
        foreach (var t in h)
        {
            for (int tx = 0; tx < 4; tx++)
            {
                for (int s = 1; s <= SEEDS; s++)
                {
                    var r = new Rng(s);
                    ItxInputs(ref r, t.Size, coeff, dest);
                    t.Fn(coeff, dest, 64, tx);
                    rows.Emit("itx", t.Name, $"seed={s} tx_type={tx}", dest, 64 * 64);
                }
            }
        }
    }

    // -------------------------------------------------------------- ipred ----

    private static void RunIpred(Rows rows)
    {
        var k = new List<(string Name, nint Fn)>();
        foreach (string t in new[] { "d207", "d63", "d45", "d117", "d135", "d153", "v", "h", "tm", "dc", "dc_left", "dc_top", "dc_128" })
        {
            foreach (int n in new[] { 4, 8, 16, 32 })
            {
                string name = $"vpx_{t}_predictor_{n}x{n}";
                k.Add((name, Method(typeof(intrapred), name + "_c", typeof(void), typeof(byte*), typeof(nint), typeof(byte*), typeof(byte*))));
            }
        }
        foreach (string name in new[] { "vpx_d45e_predictor_4x4", "vpx_d63e_predictor_4x4", "vpx_he_predictor_4x4", "vpx_ve_predictor_4x4" })
        {
            k.Add((name, Method(typeof(intrapred), name + "_c", typeof(void), typeof(byte*), typeof(nint), typeof(byte*), typeof(byte*))));
        }
        byte* aboveBuf = stackalloc byte[16 + 64 + 16];
        byte* left = stackalloc byte[32];
        byte* dst = stackalloc byte[32 * 32];
        foreach (var (name, fn) in k)
        {
            for (int s = 1; s <= SEEDS; s++)
            {
                var r = new Rng(s);
                int kind = r.Range(0, 5);
                new Span<byte>(dst, 32 * 32).Clear();
                if (kind == 0)
                {
                    new Span<byte>(aboveBuf, 96).Fill(255);
                    new Span<byte>(left, 32).Fill(255);
                }
                else if (kind == 1)
                {
                    new Span<byte>(aboveBuf, 96).Clear();
                    new Span<byte>(left, 32).Clear();
                }
                else if (kind == 2)
                {
                    for (int j = 0; j < 96; j++)
                    {
                        aboveBuf[j] = (byte)(j * 3);
                    }
                    for (int j = 0; j < 32; j++)
                    {
                        left[j] = (byte)(255 - j * 7);
                    }
                }
                else
                {
                    r.FillU8(aboveBuf, 96);
                    r.FillU8(left, 32);
                }
                ((delegate*<byte*, nint, byte*, byte*, void>)fn)(dst, 32, aboveBuf + 16, left);
                rows.Emit("ipred", name, $"seed={s}", dst, 32 * 32);
            }
        }
    }

    // ---------------------------------------------------------------- lpf ----

    private static readonly int[] kAmps = { 1, 2, 4, 8, 16, 40 };

    private readonly struct Lpf
    {
        public readonly string Name;
        public readonly delegate*<byte*, int, byte*, byte*, byte*, void> Fn;
        public readonly bool Vertical;

        public Lpf(string name, delegate*<byte*, int, byte*, byte*, byte*, void> fn, bool vertical)
        {
            Name = name;
            Fn = fn;
            Vertical = vertical;
        }
    }

    private readonly struct LpfDual
    {
        public readonly string Name;
        public readonly delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void> Fn;
        public readonly bool Vertical;

        public LpfDual(string name, delegate*<byte*, int, byte*, byte*, byte*, byte*, byte*, byte*, void> fn, bool vertical)
        {
            Name = name;
            Fn = fn;
            Vertical = vertical;
        }
    }

    /// <summary>thr: six rows of 16 (blimit, limit, thresh) x 2.</summary>
    private static void LpfInputs(ref Rng r, byte* buf, bool vertical, byte* thr)
    {
        int a = r.Range(16, 240);
        int b = r.Range(0, 3) == 0 ? a : r.Range(16, 240);
        int amp = kAmps[r.Range(0, 5)];
        for (int i = 0; i < 2; i++)
        {
            int limit = r.Range(1, 63);
            int blimit = r.Range(limit, 255);
            int thresh = r.Range(0, 3);
            new Span<byte>(thr + (i * 3 + 0) * 16, 16).Fill((byte)blimit);
            new Span<byte>(thr + (i * 3 + 1) * 16, 16).Fill((byte)limit);
            new Span<byte>(thr + (i * 3 + 2) * 16, 16).Fill((byte)thresh);
        }
        for (int row = 0; row < 64; row++)
        {
            for (int col = 0; col < 64; col++)
            {
                bool q = vertical ? col >= 32 : row >= 32;
                buf[row * 64 + col] = Clamp((q ? b : a) + r.Range(-amp, amp));
            }
        }
    }

    private static void RunLpf(Rows rows)
    {
        var k = new Lpf[]
        {
            new("vpx_lpf_horizontal_4", &vpx_lpf_horizontal_4_c, false),
            new("vpx_lpf_horizontal_8", &vpx_lpf_horizontal_8_c, false),
            new("vpx_lpf_horizontal_16", &vpx_lpf_horizontal_16_c, false),
            new("vpx_lpf_horizontal_16_dual", &vpx_lpf_horizontal_16_dual_c, false),
            new("vpx_lpf_vertical_4", &vpx_lpf_vertical_4_c, true),
            new("vpx_lpf_vertical_8", &vpx_lpf_vertical_8_c, true),
            new("vpx_lpf_vertical_16", &vpx_lpf_vertical_16_c, true),
            new("vpx_lpf_vertical_16_dual", &vpx_lpf_vertical_16_dual_c, true),
        };
        var d = new LpfDual[]
        {
            new("vpx_lpf_horizontal_4_dual", &vpx_lpf_horizontal_4_dual_c, false),
            new("vpx_lpf_horizontal_8_dual", &vpx_lpf_horizontal_8_dual_c, false),
            new("vpx_lpf_vertical_4_dual", &vpx_lpf_vertical_4_dual_c, true),
            new("vpx_lpf_vertical_8_dual", &vpx_lpf_vertical_8_dual_c, true),
        };
        byte* buf = stackalloc byte[64 * 64];
        byte* thr = stackalloc byte[6 * 16];
        foreach (var t in k)
        {
            for (int s = 1; s <= SEEDS * 2; s++)
            {
                var r = new Rng(s);
                LpfInputs(ref r, buf, t.Vertical, thr);
                t.Fn(buf + 32 * 64 + 32, 64, thr, thr + 16, thr + 32);
                rows.Emit("lpf", t.Name, $"seed={s}", buf, 64 * 64);
            }
        }
        foreach (var t in d)
        {
            for (int s = 1; s <= SEEDS * 2; s++)
            {
                var r = new Rng(s);
                LpfInputs(ref r, buf, t.Vertical, thr);
                t.Fn(buf + 32 * 64 + 32, 64, thr, thr + 16, thr + 32, thr + 48, thr + 64, thr + 80);
                rows.Emit("lpf", t.Name, $"seed={s}", buf, 64 * 64);
            }
        }
    }

    // --------------------------------------------------------------- conv ----

    private static readonly int[] kSizes = { 4, 8, 16, 32, 64 };
    private static readonly int[] kSteps = { 16, 20, 24, 32 };

    private static void RunConv(Rows rows)
    {
        var k = new (string Name, bool Scaled)[]
        {
            ("vpx_convolve_copy", false), ("vpx_convolve_avg", false), ("vpx_convolve8", false),
            ("vpx_convolve8_horiz", false), ("vpx_convolve8_vert", false), ("vpx_convolve8_avg", false),
            ("vpx_convolve8_avg_horiz", false), ("vpx_convolve8_avg_vert", false), ("vpx_scaled_2d", true),
            ("vpx_scaled_horiz", true), ("vpx_scaled_vert", true), ("vpx_scaled_avg_2d", true),
            ("vpx_scaled_avg_horiz", true), ("vpx_scaled_avg_vert", true),
        };
        byte[] srcArr = new byte[256 * 256];
        byte* dst = stackalloc byte[64 * 64];
        fixed (byte* src = srcArr)
        {
            foreach (var (name, scaled) in k)
            {
                var fn = (delegate*<byte*, nint, byte*, nint, A8<short>*, int, int, int, int, int, int, void>)Method(
                    typeof(vpx_convolve), name + "_c", typeof(void), typeof(byte*), typeof(nint), typeof(byte*), typeof(nint),
                    typeof(A8<short>*), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int));
                for (int s = 1; s <= SEEDS * 2; s++)
                {
                    var r = new Rng(s);
                    int filter = r.Range(0, 3);
                    int w = kSizes[r.Range(0, 4)];
                    int h = kSizes[r.Range(0, 4)];
                    int x0 = r.Range(0, 15);
                    int y0 = r.Range(0, 15);
                    int xs = scaled ? kSteps[r.Range(0, 3)] : 16;
                    int ys = scaled ? kSteps[r.Range(0, 3)] : 16;
                    if (r.Range(0, 1) != 0)
                    {
                        r.FillU8(src, 256 * 256);
                    }
                    else
                    {
                        r.FillU8Smooth(src, 256 * 256, r.Range(30, 220), 25);
                    }
                    r.FillU8(dst, 64 * 64);
                    fn(src + 64 * 256 + 64, 256, dst, 64, vp9_filter_kernels[filter], x0, xs, y0, ys, w, h);
                    rows.Emit("conv", name, $"seed={s} filter={filter} w={w} h={h} x0={x0} y0={y0} xs={xs} ys={ys}", dst, 64 * 64);
                }
            }
        }
    }

    // --------------------------------------------------------------- fdct ----

    private static void FdctInputs(ref Rng r, short* input)
    {
        int kind = r.Range(0, 2);
        for (int i = 0; i < 64 * 64; i++)
        {
            if (kind == 0)
            {
                input[i] = (short)r.Range(-255, 255);
            }
            else if (kind == 1)
            {
                input[i] = (short)r.Range(-16, 16);
            }
            else
            {
                input[i] = (short)(r.Range(0, 1) != 0 ? 255 : -255);
            }
        }
    }

    private static void RunFdct(Rows rows)
    {
        var k = new (string Name, nint Fn)[]
        {
            ("vpx_fdct4x4", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct4x4_c),
            ("vpx_fdct4x4_1", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct4x4_1_c),
            ("vpx_fdct8x8", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct8x8_c),
            ("vpx_fdct8x8_1", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct8x8_1_c),
            ("vpx_fdct16x16", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct16x16_c),
            ("vpx_fdct16x16_1", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct16x16_1_c),
            ("vpx_fdct32x32", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct32x32_c),
            ("vpx_fdct32x32_rd", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct32x32_rd_c),
            ("vpx_fdct32x32_1", (nint)(delegate*<short*, short*, int, void>)&vpx_fdct32x32_1_c),
            ("vp9_fwht4x4", (nint)(delegate*<short*, short*, int, void>)&vp9_fwht4x4_c),
        };
        var h = new (string Name, nint Fn)[]
        {
            ("vp9_fht4x4", (nint)(delegate*<short*, short*, int, int, void>)&vp9_fht4x4_c),
            ("vp9_fht8x8", (nint)(delegate*<short*, short*, int, int, void>)&vp9_fht8x8_c),
            ("vp9_fht16x16", (nint)(delegate*<short*, short*, int, int, void>)&vp9_fht16x16_c),
        };
        short[] inArr = new short[64 * 64];
        short* o = stackalloc short[1024];
        fixed (short* input = inArr)
        {
            foreach (var (name, fn) in k)
            {
                for (int s = 1; s <= SEEDS; s++)
                {
                    var r = new Rng(s);
                    FdctInputs(ref r, input);
                    new Span<short>(o, 1024).Clear();
                    ((delegate*<short*, short*, int, void>)fn)(input, o, 64);
                    rows.Emit("fdct", name, $"seed={s}", o, 1024 * 2);
                }
            }
            foreach (var (name, fn) in h)
            {
                for (int t = 0; t < 4; t++)
                {
                    for (int s = 1; s <= SEEDS; s++)
                    {
                        var r = new Rng(s);
                        FdctInputs(ref r, input);
                        new Span<short>(o, 1024).Clear();
                        ((delegate*<short*, short*, int, int, void>)fn)(input, o, 64, t);
                        rows.Emit("fdct", name, $"seed={s} tx_type={t}", o, 1024 * 2);
                    }
                }
            }
        }
    }

    // -------------------------------------------------------------- quant ----

    private static void InvertQuant(short* quant, short* shift, int d)
    {
        uint t = (uint)d;
        int l;
        for (l = 0; t > 1; l++)
        {
            t >>= 1;
        }
        int m = 1 + (1 << (16 + l)) / d;
        *quant = (short)(m - (1 << 16));
        *shift = (short)(1 << (16 - l));
    }

    private static void Quantize32x32Wrapper(short* coeff, nint n, macroblock_plane* p, short* qcoeff, short* dqcoeff,
        short* dequant, ushort* eob, ScanOrder* scanOrder) =>
        vpx_quantize_b_32x32_c(coeff, p, qcoeff, dqcoeff, dequant, eob, scanOrder);

    private static void RunQuant(Rows rows)
    {
        var k = new (string Name, nint Fn, bool Is32)[]
        {
            ("vpx_quantize_b", (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vpx_quantize_b_c, false),
            ("vpx_quantize_b_32x32", (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&Quantize32x32Wrapper, true),
            ("vp9_quantize_fp", (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vp9_quantize_fp_c, false),
            ("vp9_quantize_fp_32x32", (nint)(delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)&vp9_quantize_fp_32x32_c, true),
        };
        int[] kRanges = { 64, 512, 4096, 32767 };
        macroblock_plane p = default;
        short* zbin = stackalloc short[8], round = stackalloc short[8], quant = stackalloc short[8], quantShift = stackalloc short[8];
        short* roundFp = stackalloc short[8], quantFp = stackalloc short[8], dequant = stackalloc short[8];
        short* coeff = stackalloc short[1024], qcoeff = stackalloc short[1024], dqcoeff = stackalloc short[1024];
        byte* outbuf = stackalloc byte[1024 * 2 * 2 + 2];
        p.zbin = zbin;
        p.round = round;
        p.quant = quant;
        p.quant_shift = quantShift;
        p.round_fp = roundFp;
        p.quant_fp = quantFp;
        foreach (var (name, fn, is32) in k)
        {
            for (int s = 1; s <= SEEDS * 2; s++)
            {
                var r = new Rng(s);
                ushort eob = 0;
                int tx = is32 ? 3 : r.Range(0, 2);
                int n = 16 << (2 * tx);
                for (int j = 0; j < 2; j++)
                {
                    int d = j == 0 ? r.Range(8, 1336) : r.Range(8, 1828);
                    int zf = r.Range(64, 84);
                    int rf = r.Range(40, 64);
                    int rff = r.Range(40, 64);
                    InvertQuant(&quant[j], &quantShift[j], d);
                    quantFp[j] = (short)((1 << 16) / d);
                    roundFp[j] = (short)((rff * d) >> 7);
                    zbin[j] = (short)((zf * d + 64) >> 7);   // ROUND_POWER_OF_TWO(zf * d, 7)
                    round[j] = (short)((rf * d) >> 7);
                    dequant[j] = (short)d;
                }
                for (int j = 2; j < 8; j++)
                {
                    quant[j] = quant[1];
                    quantShift[j] = quantShift[1];
                    quantFp[j] = quantFp[1];
                    roundFp[j] = roundFp[1];
                    zbin[j] = zbin[1];
                    round[j] = round[1];
                    dequant[j] = dequant[1];
                }
                int range = kRanges[r.Range(0, 3)];
                new Span<short>(coeff, 1024).Clear();
                for (int j = 0; j < n; j++)
                {
                    // Mostly zeros near the end, as real residuals are.
                    bool keep = r.Range(0, n - 1) >= j / 2;
                    int v = r.Range(-range, range);
                    coeff[j] = (short)(keep ? v : 0);
                }
                new Span<short>(qcoeff, 1024).Fill(0x5555);
                new Span<short>(dqcoeff, 1024).Fill(0x5555);
                ((delegate*<short*, nint, macroblock_plane*, short*, short*, short*, ushort*, ScanOrder*, void>)fn)(
                    coeff, n, &p, qcoeff, dqcoeff, dequant, &eob, &vp9_default_scan_orders[tx]);
                Buffer.MemoryCopy(qcoeff, outbuf, n * 2, n * 2);
                Buffer.MemoryCopy(dqcoeff, outbuf + n * 2, n * 2, n * 2);
                *(ushort*)(outbuf + n * 4) = eob;
                rows.Emit("quant", name, $"seed={s} tx={tx} eob={eob}", outbuf, n * 4 + 2);
            }
        }
    }

    // ------------------------------------------------------- sad/variance ----

    /// <summary>A static method of the port by its C name, checked against the signature the caller casts it to.</summary>
    private static nint Method(Type owner, string name, Type ret, params Type[] args)
    {
        MethodInfo m = owner.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.True(m != null, name + " not found in " + owner.Name);
        Assert.Equal(ret, m.ReturnType);
        Assert.Equal(args, m.GetParameters().Select(p => p.ParameterType).ToArray());
        return m.MethodHandle.GetFunctionPointer();
    }

    private readonly struct Blk
    {
        public readonly string N;
        public readonly nint Sad, SadSkip, SadAvg, Sad4d, SadSkip4d, Var, SubVar, SubAvg;

        public Blk(int w, int h)
        {
            N = w + "x" + h;
            Type u8p = typeof(byte*);
            Sad = Method(typeof(vpx_sad), $"vpx_sad{N}_c", typeof(uint), u8p, typeof(int), u8p, typeof(int));
            SadSkip = Method(typeof(vpx_sad), $"vpx_sad_skip_{N}_c", typeof(uint), u8p, typeof(int), u8p, typeof(int));
            SadAvg = Method(typeof(vpx_sad), $"vpx_sad{N}_avg_c", typeof(uint), u8p, typeof(int), u8p, typeof(int), u8p);
            Sad4d = Method(typeof(vpx_sad), $"vpx_sad{N}x4d_c", typeof(void), u8p, typeof(int), typeof(byte**), typeof(int), typeof(uint*));
            SadSkip4d = Method(typeof(vpx_sad), $"vpx_sad_skip_{N}x4d_c", typeof(void), u8p, typeof(int), typeof(byte**), typeof(int), typeof(uint*));
            Var = Method(typeof(vpx_variance), $"vpx_variance{N}_c", typeof(uint), u8p, typeof(int), u8p, typeof(int), typeof(uint*));
            SubVar = Method(typeof(vpx_variance), $"vpx_sub_pixel_variance{N}_c", typeof(uint), u8p, typeof(int), typeof(int), typeof(int),
                u8p, typeof(int), typeof(uint*));
            SubAvg = Method(typeof(vpx_variance), $"vpx_sub_pixel_avg_variance{N}_c", typeof(uint), u8p, typeof(int), typeof(int), typeof(int),
                u8p, typeof(int), typeof(uint*), u8p);
        }
    }

    private static readonly (int W, int H)[] kBlk =
    {
        (4, 4), (4, 8), (8, 4), (8, 8), (8, 16), (16, 8), (16, 16), (16, 32), (32, 16), (32, 32), (32, 64), (64, 32), (64, 64),
    };

    /// <summary>src: 80x80 (stride 80), ref: 128x128 (stride 128), pred: 64x64 contiguous.</summary>
    private static void BlkInputs(ref Rng r, byte* src, byte* @ref, byte* pred)
    {
        int kind = r.Range(0, 2);
        r.FillU8(src, 80 * 80);
        if (kind == 0)
        {
            r.FillU8(@ref, 128 * 128);
        }
        else
        {
            // ref close to src (around the offset the kernels read from).
            int amp = kind == 1 ? 3 : 20;
            for (int i = 0; i < 128 * 128; i++)
            {
                int row = i / 128, col = i % 128;
                int @base = (row >= 8 && row < 88 && col >= 8 && col < 88) ? src[(row - 8) * 80 + (col - 8)] : 128;
                @ref[i] = Clamp(@base + r.Range(-amp, amp));
            }
        }
        r.FillU8(pred, 64 * 64);
    }

    private sealed class BlkBuffers : IDisposable
    {
        public readonly byte* Src = (byte*)System.Runtime.InteropServices.NativeMemory.Alloc(80 * 80);
        public readonly byte* Ref = (byte*)System.Runtime.InteropServices.NativeMemory.Alloc(128 * 128);
        public readonly byte* Pred = (byte*)System.Runtime.InteropServices.NativeMemory.Alloc(64 * 64);

        public void Dispose()
        {
            System.Runtime.InteropServices.NativeMemory.Free(Src);
            System.Runtime.InteropServices.NativeMemory.Free(Ref);
            System.Runtime.InteropServices.NativeMemory.Free(Pred);
        }
    }

    private static void RunBlk(Rows rows)
    {
        using var buf = new BlkBuffers();
        byte* src = buf.Src, @ref = buf.Ref, pred = buf.Pred;
        byte* o = stackalloc byte[32];
        byte** refs = stackalloc byte*[4];
        uint* sads = stackalloc uint[4];
        foreach (var (w, h) in kBlk)
        {
            var b = new Blk(w, h);
            for (int s = 1; s <= SEEDS; s++)
            {
                var r = new Rng(s);
                uint sse = 0, v;
                BlkInputs(ref r, src, @ref, pred);
                int xo = r.Range(0, 7);
                int yo = r.Range(0, 7);
                refs[0] = @ref + 8 * 128 + 8;
                refs[1] = @ref + 9 * 128 + 8;
                refs[2] = @ref + 8 * 128 + 7;
                refs[3] = @ref + 7 * 128 + 9;
                string ps = $"seed={s} xo={xo} yo={yo}";
                byte* r0 = @ref + 8 * 128 + 8;

                v = ((delegate*<byte*, int, byte*, int, uint>)b.Sad)(src, 80, r0, 128);
                Put32(o, v);
                rows.Emit("sad", $"vpx_sad{b.N}", ps, o, 4);
                v = ((delegate*<byte*, int, byte*, int, uint>)b.SadSkip)(src, 80, r0, 128);
                Put32(o, v);
                rows.Emit("sad", $"vpx_sad_skip_{b.N}", ps, o, 4);
                v = ((delegate*<byte*, int, byte*, int, byte*, uint>)b.SadAvg)(src, 80, r0, 128, pred);
                Put32(o, v);
                rows.Emit("sad", $"vpx_sad{b.N}_avg", ps, o, 4);
                ((delegate*<byte*, int, byte**, int, uint*, void>)b.Sad4d)(src, 80, refs, 128, sads);
                Buffer.MemoryCopy(sads, o, 16, 16);
                rows.Emit("sad", $"vpx_sad{b.N}x4d", ps, o, 16);
                ((delegate*<byte*, int, byte**, int, uint*, void>)b.SadSkip4d)(src, 80, refs, 128, sads);
                Buffer.MemoryCopy(sads, o, 16, 16);
                rows.Emit("sad", $"vpx_sad_skip_{b.N}x4d", ps, o, 16);

                v = ((delegate*<byte*, int, byte*, int, uint*, uint>)b.Var)(src, 80, r0, 128, &sse);
                Put32(o, v);
                Put32(o + 4, sse);
                rows.Emit("var", $"vpx_variance{b.N}", ps, o, 8);
                v = ((delegate*<byte*, int, int, int, byte*, int, uint*, uint>)b.SubVar)(src, 80, xo, yo, r0, 128, &sse);
                Put32(o, v);
                Put32(o + 4, sse);
                rows.Emit("var", $"vpx_sub_pixel_variance{b.N}", ps, o, 8);
                v = ((delegate*<byte*, int, int, int, byte*, int, uint*, byte*, uint>)b.SubAvg)(src, 80, xo, yo, r0, 128, &sse, pred);
                Put32(o, v);
                Put32(o + 4, sse);
                rows.Emit("var", $"vpx_sub_pixel_avg_variance{b.N}", ps, o, 8);
            }
        }
    }

    private static void RunVarMisc(Rows rows)
    {
        var mse = new (string Name, nint Fn)[]
        {
            ("vpx_mse16x16", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse16x16_c),
            ("vpx_mse16x8", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse16x8_c),
            ("vpx_mse8x16", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse8x16_c),
            ("vpx_mse8x8", (nint)(delegate*<byte*, int, byte*, int, uint*, uint>)&vpx_mse8x8_c),
        };
        using var buf = new BlkBuffers();
        byte* src = buf.Src, @ref = buf.Ref, pred = buf.Pred;
        byte[] oArr = new byte[64 * 64];
        short* mb = stackalloc short[256];
        fixed (byte* o = oArr)
        {
            for (int s = 1; s <= SEEDS; s++)
            {
                var r = new Rng(s);
                uint sse = 0, v;
                int sum = 0;
                BlkInputs(ref r, src, @ref, pred);
                r.FillI16(mb, 256, -255, 255);
                int w = kSizes[r.Range(0, 4)];
                int h = kSizes[r.Range(0, 4)];
                string ps = $"seed={s}";
                byte* r0 = @ref + 8 * 128 + 8;
                foreach (var (name, fn) in mse)
                {
                    v = ((delegate*<byte*, int, byte*, int, uint*, uint>)fn)(src, 80, r0, 128, &sse);
                    Put32(o, v);
                    Put32(o + 4, sse);
                    rows.Emit("var", name, ps, o, 8);
                }
                vpx_get8x8var_c(src, 80, r0, 128, &sse, &sum);
                Put32(o, sse);
                Put32(o + 4, (uint)sum);
                rows.Emit("var", "vpx_get8x8var", ps, o, 8);
                vpx_get16x16var_c(src, 80, r0, 128, &sse, &sum);
                Put32(o, sse);
                Put32(o + 4, (uint)sum);
                rows.Emit("var", "vpx_get16x16var", ps, o, 8);
                v = vpx_get4x4sse_cs_c(src, 80, r0, 128);
                Put32(o, v);
                rows.Emit("var", "vpx_get4x4sse_cs", ps, o, 4);
                v = vpx_get_mb_ss_c(mb);
                Put32(o, v);
                rows.Emit("var", "vpx_get_mb_ss", ps, o, 4);
                Array.Clear(oArr);
                vpx_comp_avg_pred_c(o, pred, w, h, r0, 128);
                rows.Emit("var", "vpx_comp_avg_pred", $"seed={s} w={w} h={h}", o, 64 * 64);
            }
        }
    }

    // ----------------------------------------------------------- avg/misc ----

    private static void RunAvg(Rows rows)
    {
        using var buf = new BlkBuffers();
        byte* src = buf.Src, @ref = buf.Ref, pred = buf.Pred;
        short[] diffArr = new short[64 * 64], diffoutArr = new short[64 * 64], hcArr = new short[1024];
        short* coeff = stackalloc short[1024], coeff2 = stackalloc short[1024];
        short* hbuf = stackalloc short[16], vecRef = stackalloc short[64], vecSrc = stackalloc short[64];
        byte* o = stackalloc byte[16];
        long* eo = stackalloc long[2];
        fixed (short* diff = diffArr, diffout = diffoutArr, hc = hcArr)
        {
            for (int s = 1; s <= SEEDS; s++)
            {
                var r = new Rng(s);
                BlkInputs(ref r, src, @ref, pred);
                r.FillI16(diff, 64 * 64, -255, 255);
                r.FillI16(coeff, 1024, -2000, 2000);
                r.FillI16(coeff2, 1024, -2000, 2000);
                r.FillI16(vecRef, 64, -2000, 2000);
                r.FillI16(vecSrc, 64, -2000, 2000);
                int len = 16 << (2 * r.Range(0, 3));
                int bwl = r.Range(2, 4);
                int ph = kSizes[r.Range(2, 4)];
                int pw = kSizes[r.Range(2, 4)];
                int rows_ = kSizes[r.Range(0, 4)];
                int cols_ = kSizes[r.Range(0, 4)];
                int ss = kSizes[r.Range(0, 4)];
                int bs = 16 << (2 * r.Range(0, 3));
                string ps = $"seed={s} len={len} bwl={bwl} ph={ph} pw={pw} rows={rows_} cols={cols_} ss={ss} bs={bs}";
                byte* r0 = @ref + 8 * 128 + 8;
                uint v;
                int mn, mx;

                v = vpx_avg_4x4_c(src, 80);
                Put32(o, v);
                rows.Emit("avg", "vpx_avg_4x4", ps, o, 4);
                v = vpx_avg_8x8_c(src, 80);
                Put32(o, v);
                rows.Emit("avg", "vpx_avg_8x8", ps, o, 4);
                vpx_minmax_8x8_c(src, 80, r0, 128, &mn, &mx);
                Put32(o, (uint)mn);
                Put32(o + 4, (uint)mx);
                rows.Emit("avg", "vpx_minmax_8x8", ps, o, 8);
                Array.Clear(hcArr);
                vpx_hadamard_8x8_c(diff, 64, hc);
                rows.Emit("avg", "vpx_hadamard_8x8", ps, hc, 2048);
                Array.Clear(hcArr);
                vpx_hadamard_16x16_c(diff, 64, hc);
                rows.Emit("avg", "vpx_hadamard_16x16", ps, hc, 2048);
                Array.Clear(hcArr);
                vpx_hadamard_32x32_c(diff, 64, hc);
                rows.Emit("avg", "vpx_hadamard_32x32", ps, hc, 2048);
                v = (uint)vpx_satd_c(coeff, len);
                Put32(o, v);
                rows.Emit("avg", "vpx_satd", ps, o, 4);
                new Span<short>(hbuf, 16).Clear();
                vpx_int_pro_row_c(hbuf, r0, 128, ph);
                rows.Emit("avg", "vpx_int_pro_row", ps, hbuf, 32);
                short c = vpx_int_pro_col_c(r0, pw);
                rows.Emit("avg", "vpx_int_pro_col", ps, &c, 2);
                v = (uint)vpx_vector_var_c(vecRef, vecSrc, bwl);
                Put32(o, v);
                rows.Emit("avg", "vpx_vector_var", ps, o, 4);
                Array.Clear(diffoutArr);
                vpx_subtract_block_c(rows_, cols_, diffout, 64, src, 80, pred, 64);
                rows.Emit("avg", "vpx_subtract_block", ps, diffout, 64 * 64 * 2);
                ulong u = vpx_sum_squares_2d_i16_c(diff, 64, ss);
                rows.Emit("avg", "vpx_sum_squares_2d_i16", ps, &u, 8);
                long e = vpx_sse_c(src, 80, r0, 128, cols_, rows_);
                rows.Emit("avg", "vpx_sse", ps, &e, 8);
                long ssz = 0;
                eo[0] = vp9_block_error_c(coeff, coeff2, bs, &ssz);
                eo[1] = ssz;
                rows.Emit("avg", "vp9_block_error", ps, eo, 16);
                e = vp9_block_error_fp_c(coeff, coeff2, bs);
                rows.Emit("avg", "vp9_block_error_fp", ps, &e, 8);
            }
        }
    }
}
