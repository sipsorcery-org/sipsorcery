//-----------------------------------------------------------------------------
// Filename: KernelFixtures.cs
//
// Description: Runs each kernel, in its C and its SIMD form, on the inputs
// thirdparty/libvpx-vp8-dotnet-port/refharness/src/kernels.c makes and compares
// the MD5 of everything it writes with libvpx's (reference/kernels.tsv). The
// draws from the generator mirror kernels.c's: keep the two in step. What that
// has no row for, the quantisers and the macroblock errors, is compared between
// the two forms on random inputs.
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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Security.Cryptography;
using Xunit;
using static SIPSorcery.VP8.dct;
using static SIPSorcery.VP8.dequantize;
using static SIPSorcery.VP8.filter;
using static SIPSorcery.VP8.idct_blk;
using static SIPSorcery.VP8.idctllm;
using static SIPSorcery.VP8.intrapred;
using static SIPSorcery.VP8.intrapred_simd;
using static SIPSorcery.VP8.loopfilter_filters;
using static SIPSorcery.VP8.rdopt;
using static SIPSorcery.VP8.reconinter;
using static SIPSorcery.VP8.subtract;
using static SIPSorcery.VP8.vp8_encode_simd;
using static SIPSorcery.VP8.vp8_idct_simd;
using static SIPSorcery.VP8.vp8_loopfilter_simd;
using static SIPSorcery.VP8.vp8_predict_simd;
using static SIPSorcery.VP8.vp8_quantize;
using static SIPSorcery.VP8.vpx_sad;
using static SIPSorcery.VP8.vpx_sad_simd;
using static SIPSorcery.VP8.vpx_variance;
using static SIPSorcery.VP8.vpx_variance_simd;

namespace SIPSorcery.VP8.UnitTest;

public unsafe class KernelFixtures : IDisposable
{
    private const int RUNS = 200;
    private const int S = 64;

    private readonly byte* A = Alloc(S * S), B = Alloc(S * S), D = Alloc(S * S), Lim = Alloc(64);
    private readonly short* I = (short*)Alloc(2048), O = (short*)Alloc(2048), Q = (short*)Alloc(32);
    private uint _rng;
    private IncrementalHash _md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

    private static byte* Alloc(int n) => (byte*)NativeMemory.AlignedAlloc((nuint)n, 32);

    public void Dispose()
    {
        foreach (nint p in new[] { (nint)A, (nint)B, (nint)D, (nint)Lim, (nint)I, (nint)O, (nint)Q })
        {
            NativeMemory.AlignedFree((void*)p);
        }
        _md5.Dispose();
    }

    private uint Next()
    {
        _rng ^= _rng << 13;
        _rng ^= _rng >> 17;
        _rng ^= _rng << 5;
        return _rng;
    }

    private void Pixels(byte* p, int n)
    {
        uint mode = Next() % 4;
        int b = (int)(Next() & 255);
        for (int i = 0; i < n; i++)
        {
            uint r = Next() >> 8;
            p[i] = mode == 0 ? ((r & 1) != 0 ? (byte)255 : (byte)0) : mode == 1 ? (byte)Math.Clamp(b + (int)(r % 9) - 4, 0, 255) : (byte)r;
        }
    }

    private void Coeffs(short* p, int n, int range)
    {
        for (int i = 0; i < n; i++)
        {
            p[i] = (short)((int)((Next() >> 4) % (uint)(2 * range + 1)) - range);
        }
    }

    private void Out(void* p, int n) => _md5.AppendData(new ReadOnlySpan<byte>(p, n));

    private void OutInt(int v) => Out(&v, 4);

    /// <summary>One row of kernels.tsv: its body is run RUNS times.</summary>
    private sealed record Row(string Name, Action<int, bool> Body);

    private List<Row> Rows()
    {
        var rows = new List<Row>();
        void Add(string name, Action<int, bool> body) => rows.Add(new Row(name, body));

        void Pred(string name, delegate*<byte*, int, int, int, byte*, int, void> c, delegate*<byte*, int, int, int, byte*, int, void> s) => Add(name, (i, simd) =>
        {
            int xo = (int)(Next() % 8), yo = (int)(Next() % 8);
            Pixels(A, S * S);
            Pixels(D, S * S);
            if (name.StartsWith("vp8_bilinear") && (xo | yo) == 0 && !simd)
            {
                // The C asserts against this one (NDEBUG in the reference build): it is a copy.
                vp8_bilinear_copy(name, A + 8 * S + 8, D + 8 * S + 8);
            }
            else
            {
                (simd ? s : c)(A + 8 * S + 8, S, xo, yo, D + 8 * S + 8, S);
            }
            Out(D, S * S);
        });
        Pred("vp8_sixtap_predict16x16", &vp8_sixtap_predict16x16_c, &vp8_sixtap_predict16x16_simd);
        Pred("vp8_sixtap_predict8x8", &vp8_sixtap_predict8x8_c, &vp8_sixtap_predict8x8_simd);
        Pred("vp8_sixtap_predict8x4", &vp8_sixtap_predict8x4_c, &vp8_sixtap_predict8x4_simd);
        Pred("vp8_sixtap_predict4x4", &vp8_sixtap_predict4x4_c, &vp8_sixtap_predict4x4_simd);
        Pred("vp8_bilinear_predict16x16", &vp8_bilinear_predict16x16_c, &vp8_bilinear_predict16x16_simd);
        Pred("vp8_bilinear_predict8x8", &vp8_bilinear_predict8x8_c, &vp8_bilinear_predict8x8_simd);
        Pred("vp8_bilinear_predict8x4", &vp8_bilinear_predict8x4_c, &vp8_bilinear_predict8x4_simd);
        Pred("vp8_bilinear_predict4x4", &vp8_bilinear_predict4x4_c, &vp8_bilinear_predict4x4_simd);

        void Copy(string name, delegate*<byte*, int, byte*, int, void> c, delegate*<byte*, int, byte*, int, void> s) => Add(name, (i, simd) =>
        {
            Pixels(A, S * S);
            Pixels(D, S * S);
            (simd ? s : c)(A + 5, S, D + 8 * S + 8, S);
            Out(D, S * S);
        });
        Copy("vp8_copy_mem16x16", &vp8_copy_mem16x16_c, &vp8_copy_mem16x16_simd);
        Copy("vp8_copy_mem8x8", &vp8_copy_mem8x8_c, &vp8_copy_mem8x8_simd);
        Copy("vp8_copy_mem8x4", &vp8_copy_mem8x4_c, &vp8_copy_mem8x4_simd);

        Add("vp8_short_idct4x4llm", (i, simd) =>
        {
            Coeffs(I, 16, (i & 1) != 0 ? 2047 : 32767);
            Pixels(A, S * S);
            Pixels(D, S * S);
            if (simd) { vp8_short_idct4x4llm_simd(I, A, S, D + 8 * S + 8, S); } else { vp8_short_idct4x4llm_c(I, A, S, D + 8 * S + 8, S); }
            Out(D, S * S);
        });
        Add("vp8_dc_only_idct_add", (i, simd) =>
        {
            Coeffs(I, 1, (i & 1) != 0 ? 2047 : 32767);
            Pixels(A, S * S);
            Pixels(D, S * S);
            if (simd) { vp8_dc_only_idct_add_simd(I[0], A, S, D + 8 * S + 8, S); } else { vp8_dc_only_idct_add_c(I[0], A, S, D + 8 * S + 8, S); }
            Out(D, S * S);
        });
        Add("vp8_dequant_idct_add", (i, simd) =>
        {
            Coeffs(I, 16, 2047);
            Coeffs(Q, 16, 157);
            Pixels(D, S * S);
            if (simd) { vp8_dequant_idct_add_simd(I, Q, D + 8 * S + 8, S); } else { vp8_dequant_idct_add_c(I, Q, D + 8 * S + 8, S); }
            Out(D, S * S);
            Out(I, 32);
        });
        Add("vp8_dequant_idct_add_y_block", (i, simd) =>
        {
            byte* eobs = stackalloc byte[16];
            Coeffs(I, 256, 2047);
            Coeffs(Q, 16, 157);
            for (int j = 0; j < 16; j++) { eobs[j] = (byte)(Next() % 4); }
            Pixels(D, S * S);
            if (simd) { vp8_dequant_idct_add_y_block_simd(I, Q, D + 8 * S + 8, S, eobs); } else { vp8_dequant_idct_add_y_block_c(I, Q, D + 8 * S + 8, S, eobs); }
            Out(D, S * S);
            Out(I, 512);
        });
        Add("vp8_dequant_idct_add_uv_block", (i, simd) =>
        {
            byte* eobs = stackalloc byte[8];
            Coeffs(I, 128, 2047);
            Coeffs(Q, 16, 157);
            for (int j = 0; j < 8; j++) { eobs[j] = (byte)(Next() % 4); }
            Pixels(D, S * S);
            byte* u = D + 8 * S + 8, v = D + 8 * S + 32;
            if (simd) { vp8_dequant_idct_add_uv_block_simd(I, Q, u, v, S, eobs); } else { vp8_dequant_idct_add_uv_block_c(I, Q, u, v, S, eobs); }
            Out(D, S * S);
            Out(I, 256);
        });
        Add("vp8_short_inv_walsh4x4", (i, simd) =>
        {
            Coeffs(I, 16, (i & 1) != 0 ? 2047 : 32767);
            Coeffs(O, 400, 100);
            if (simd) { vp8_short_inv_walsh4x4_simd(I, O); } else { vp8_short_inv_walsh4x4_c(I, O); }
            Out(O, 800);
        });
        Add("vp8_short_inv_walsh4x4_1", (i, simd) =>
        {
            Coeffs(I, 16, 32767);
            Coeffs(O, 400, 100);
            vp8_short_inv_walsh4x4_1_c(I, O);
            Out(O, 800);
        });

        void Fdct(string name, int range, int bytes, delegate*<short*, short*, int, void> c, delegate*<short*, short*, int, void> s) => Add(name, (i, simd) =>
        {
            Coeffs(I, 64, range);
            (simd ? s : c)(I, O, 32);
            Out(O, bytes);
        });
        Fdct("vp8_short_fdct4x4", 255, 32, &vp8_short_fdct4x4_c, &vp8_short_fdct4x4_simd);
        Fdct("vp8_short_fdct8x4", 255, 64, &vp8_short_fdct8x4_c, &vp8_short_fdct8x4_simd);
        Fdct("vp8_short_walsh4x4", 2047, 32, &vp8_short_walsh4x4_c, &vp8_short_walsh4x4_simd);
        Add("vp8_block_error", (i, simd) =>
        {
            Coeffs(I, 16, 2047);
            Coeffs(O, 16, 2047);
            OutInt(simd ? vp8_block_error_simd(I, O) : vp8_block_error_c(I, O));
        });

        void Lf(string name, delegate*<byte*, byte*, byte*, int, int, loop_filter_info*, void> c, delegate*<byte*, byte*, byte*, int, int, loop_filter_info*, void> s) => Add(name, (i, simd) =>
        {
            loop_filter_info lfi;
            Limit(0, 140);
            Limit(1, 140);
            Limit(2, 64);
            Limit(3, 4);
            lfi.mblim = Lim;
            lfi.blim = Lim + 16;
            lfi.lim = Lim + 32;
            lfi.hev_thr = Lim + 48;
            Pixels(A, S * S);
            Pixels(B, S * S);
            Pixels(D, S * S);
            (simd ? s : c)(A + 8 * S + 8, B + 8 * S + 8, D + 8 * S + 8, S, S, &lfi);
            Out(A, S * S);
            Out(B, S * S);
            Out(D, S * S);
        });
        void Limit(int n, uint range) => new Span<byte>(Lim + 16 * n, 16).Fill((byte)(Next() % range));
        Lf("vp8_loop_filter_mbv", &vp8_loop_filter_mbv_c, &vp8_loop_filter_mbv_simd);
        Lf("vp8_loop_filter_bv", &vp8_loop_filter_bv_c, &vp8_loop_filter_bv_simd);
        Lf("vp8_loop_filter_mbh", &vp8_loop_filter_mbh_c, &vp8_loop_filter_mbh_simd);
        Lf("vp8_loop_filter_bh", &vp8_loop_filter_bh_c, &vp8_loop_filter_bh_simd);

        void Lfs(string name, delegate*<byte*, int, byte*, void> c, delegate*<byte*, int, byte*, void> s) => Add(name, (i, simd) =>
        {
            Limit(0, 140);
            Pixels(A, S * S);
            (simd ? s : c)(A + 8 * S + 8, S, Lim);
            Out(A, S * S);
        });
        Lfs("vp8_loop_filter_simple_horizontal_edge", &vp8_loop_filter_simple_horizontal_edge_c, &vp8_loop_filter_simple_horizontal_edge_simd);
        Lfs("vp8_loop_filter_simple_vertical_edge", &vp8_loop_filter_simple_vertical_edge_c, &vp8_loop_filter_simple_vertical_edge_simd);
        Lfs("vp8_loop_filter_bhs", &vp8_loop_filter_bhs_c, &vp8_loop_filter_bhs_simd);
        Lfs("vp8_loop_filter_bvs", &vp8_loop_filter_bvs_c, &vp8_loop_filter_bvs_simd);

        void Block(string size,
            delegate*<byte*, int, byte*, int, uint> sad, delegate*<byte*, int, byte*, int, uint> sadS,
            delegate*<byte*, int, byte**, int, uint*, void> sad4, delegate*<byte*, int, byte**, int, uint*, void> sad4S,
            delegate*<byte*, int, byte*, int, uint*, uint> vr, delegate*<byte*, int, byte*, int, uint*, uint> vrS,
            delegate*<byte*, int, int, int, byte*, int, uint*, uint> sv, delegate*<byte*, int, int, int, byte*, int, uint*, uint> svS)
        {
            Add("vpx_sad" + size, (i, simd) =>
            {
                Pixels(A, S * S);
                Pixels(B, S * S);
                OutInt((int)(simd ? sadS : sad)(A, S, B + 3, S));
            });
            Add("vpx_sad" + size + "x4d", (i, simd) =>
            {
                byte** r = stackalloc byte*[4];
                uint* sums = stackalloc uint[4];
                Pixels(A, S * S);
                Pixels(B, S * S);
                for (int j = 0; j < 4; j++) { r[j] = B + Next() % 1024; }
                (simd ? sad4S : sad4)(A, S, r, S, sums);
                Out(sums, 16);
            });
            Add("vpx_variance" + size, (i, simd) =>
            {
                uint sse;
                Pixels(A, S * S);
                Pixels(B, S * S);
                OutInt((int)(simd ? vrS : vr)(A, S, B + 3, S, &sse));
                OutInt((int)sse);
            });
            Add("vpx_sub_pixel_variance" + size, (i, simd) =>
            {
                uint sse;
                int xo = (int)(Next() % 8), yo = (int)(Next() % 8);
                Pixels(A, S * S);
                Pixels(B, S * S);
                OutInt((int)(simd ? svS : sv)(A, S, xo, yo, B + 3, S, &sse));
                OutInt((int)sse);
            });
        }
        Block("16x16", &vpx_sad16x16_c, &vpx_sad16x16_simd, &vpx_sad16x16x4d_c, &vpx_sad16x16x4d_simd, &vpx_variance16x16_c, &vpx_variance16x16_simd, &vpx_sub_pixel_variance16x16_c, &vpx_sub_pixel_variance16x16_simd);
        Block("16x8", &vpx_sad16x8_c, &vpx_sad16x8_simd, &vpx_sad16x8x4d_c, &vpx_sad16x8x4d_simd, &vpx_variance16x8_c, &vpx_variance16x8_simd, &vpx_sub_pixel_variance16x8_c, &vpx_sub_pixel_variance16x8_simd);
        Block("8x16", &vpx_sad8x16_c, &vpx_sad8x16_simd, &vpx_sad8x16x4d_c, &vpx_sad8x16x4d_simd, &vpx_variance8x16_c, &vpx_variance8x16_simd, &vpx_sub_pixel_variance8x16_c, &vpx_sub_pixel_variance8x16_simd);
        Block("8x8", &vpx_sad8x8_c, &vpx_sad8x8_simd, &vpx_sad8x8x4d_c, &vpx_sad8x8x4d_simd, &vpx_variance8x8_c, &vpx_variance8x8_simd, &vpx_sub_pixel_variance8x8_c, &vpx_sub_pixel_variance8x8_simd);
        Block("4x4", &vpx_sad4x4_c, &vpx_sad4x4_simd, &vpx_sad4x4x4d_c, &vpx_sad4x4x4d_simd, &vpx_variance4x4_c, &vpx_variance4x4_simd, &vpx_sub_pixel_variance4x4_c, &vpx_sub_pixel_variance4x4_simd);
        Add("vpx_mse16x16", (i, simd) =>
        {
            uint sse;
            Pixels(A, S * S);
            Pixels(B, S * S);
            OutInt((int)(simd ? vpx_mse16x16_simd(A, S, B + 3, S, &sse) : vpx_mse16x16_c(A, S, B + 3, S, &sse)));
            OutInt((int)sse);
        });
        Add("vpx_get4x4sse_cs", (i, simd) =>
        {
            Pixels(A, S * S);
            Pixels(B, S * S);
            OutInt((int)(simd ? vpx_get4x4sse_cs_simd(A, S, B + 3, S) : vpx_get4x4sse_cs_c(A, S, B + 3, S)));
        });
        Add("vpx_subtract_block", (i, simd) =>
        {
            int n = 4 << (int)(Next() % 3);
            Pixels(A, S * S);
            Pixels(B, S * S);
            new Span<short>(O, 1024).Clear();
            if (simd) { vpx_subtract_block_simd(n, n, O, 32, A, S, B + 3, S); } else { vpx_subtract_block_c(n, n, O, 32, A, S, B + 3, S); }
            Out(O, 1024);
        });

        void Intra(string name, delegate*<byte*, nint, byte*, byte*, void> c, delegate*<byte*, nint, byte*, byte*, void> s) => Add(name, (i, simd) =>
        {
            Pixels(A, 64);
            Pixels(B, 64);
            Pixels(D, S * S);
            (simd ? s : c)(D + 8 * S + 8, S, A + 16, B);
            Out(D, S * S);
        });
        Intra("vpx_dc_predictor_16x16", &vpx_dc_predictor_16x16_c, &vpx_dc_predictor_16x16_simd);
        Intra("vpx_dc_left_predictor_16x16", &vpx_dc_left_predictor_16x16_c, &vpx_dc_left_predictor_16x16_simd);
        Intra("vpx_dc_top_predictor_16x16", &vpx_dc_top_predictor_16x16_c, &vpx_dc_top_predictor_16x16_simd);
        Intra("vpx_dc_128_predictor_16x16", &vpx_dc_128_predictor_16x16_c, &vpx_dc_128_predictor_16x16_simd);
        Intra("vpx_v_predictor_16x16", &vpx_v_predictor_16x16_c, &vpx_v_predictor_16x16_simd);
        Intra("vpx_h_predictor_16x16", &vpx_h_predictor_16x16_c, &vpx_h_predictor_16x16_simd);
        Intra("vpx_tm_predictor_16x16", &vpx_tm_predictor_16x16_c, &vpx_tm_predictor_16x16_simd);
        Intra("vpx_dc_predictor_8x8", &vpx_dc_predictor_8x8_c, &vpx_dc_predictor_8x8_simd);
        Intra("vpx_dc_left_predictor_8x8", &vpx_dc_left_predictor_8x8_c, &vpx_dc_left_predictor_8x8_simd);
        Intra("vpx_dc_top_predictor_8x8", &vpx_dc_top_predictor_8x8_c, &vpx_dc_top_predictor_8x8_simd);
        Intra("vpx_dc_128_predictor_8x8", &vpx_dc_128_predictor_8x8_c, &vpx_dc_128_predictor_8x8_simd);
        Intra("vpx_v_predictor_8x8", &vpx_v_predictor_8x8_c, &vpx_v_predictor_8x8_simd);
        Intra("vpx_h_predictor_8x8", &vpx_h_predictor_8x8_c, &vpx_h_predictor_8x8_simd);
        Intra("vpx_tm_predictor_8x8", &vpx_tm_predictor_8x8_c, &vpx_tm_predictor_8x8_simd);
        Intra("vpx_dc_predictor_4x4", &vpx_dc_predictor_4x4_c, &vpx_dc_predictor_4x4_simd);
        Intra("vpx_tm_predictor_4x4", &vpx_tm_predictor_4x4_c, &vpx_tm_predictor_4x4_simd);
        Intra("vpx_ve_predictor_4x4", &vpx_ve_predictor_4x4_c, &vpx_ve_predictor_4x4_c);
        Intra("vpx_he_predictor_4x4", &vpx_he_predictor_4x4_c, &vpx_he_predictor_4x4_c);
        Intra("vpx_d45e_predictor_4x4", &vpx_d45e_predictor_4x4_c, &vpx_d45e_predictor_4x4_c);
        Intra("vpx_d135_predictor_4x4", &vpx_d135_predictor_4x4_c, &vpx_d135_predictor_4x4_c);
        Intra("vpx_d117_predictor_4x4", &vpx_d117_predictor_4x4_c, &vpx_d117_predictor_4x4_c);
        Intra("vpx_d63e_predictor_4x4", &vpx_d63e_predictor_4x4_c, &vpx_d63e_predictor_4x4_c);
        Intra("vpx_d153_predictor_4x4", &vpx_d153_predictor_4x4_c, &vpx_d153_predictor_4x4_c);
        Intra("vpx_d207_predictor_4x4", &vpx_d207_predictor_4x4_c, &vpx_d207_predictor_4x4_c);
        return rows;
    }

    private static void vp8_bilinear_copy(string name, byte* src, byte* dst)
    {
        int[] size = name.Substring("vp8_bilinear_predict".Length).Split('x').Select(int.Parse).ToArray();
        for (int r = 0; r < size[1]; r++)
        {
            new Span<byte>(src + r * S, size[0]).CopyTo(new Span<byte>(dst + r * S, size[0]));
        }
    }

    /// <summary>The kernels' SIMD forms fall back to C without SIMD, which would test nothing.</summary>
    [Fact]
    public void SimdIsOn() => Assert.Equal(Vector128.IsHardwareAccelerated, rtcd.vpx_simd);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchLibvpx(bool simd)
    {
        var expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "kernels.tsv")).Where(l => l.Length > 0).ToArray();
        var actual = new List<string>();
        uint seed = 1;
        foreach (Row row in Rows())
        {
            _rng = 0x9e3779b9u ^ unchecked(seed++ * 2654435761u);
            for (int i = 0; i < RUNS; i++)
            {
                row.Body(i, simd);
            }
            actual.Add(row.Name + "\t" + Convert.ToHexString(_md5.GetHashAndReset()).ToLowerInvariant());
        }
        Assert.Equal(77, expected.Length);
        Assert.Equal(expected, actual);
    }

    /// <summary>
    /// Both quantisers at every quantiser index, with and without the wider zero bin, on blocks from
    /// nearly empty to full size, set up as the encoder sets them up.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Quantisers(bool regular)
    {
        var r = new Random(7);
        BLOCK b = default;
        BLOCKD d = default;
        byte eob;
        short* t = (short*)Alloc(32 * 12);
        short* q = stackalloc short[16], dq = stackalloc short[16];
        try
        {
            b.coeff = t;
            b.quant = t + 16;
            b.quant_fast = t + 32;
            b.quant_shift = t + 48;
            b.zbin = t + 64;
            b.zrun_zbin_boost = t + 80;
            b.round = t + 96;
            d.qcoeff = t + 112;
            d.dqcoeff = t + 128;
            d.dequant = t + 144;
            d.eob = &eob;
            int[] boost = { 0, 0, 8, 10, 12, 14, 16, 20, 24, 28, 32, 36, 40, 44, 44, 44 };
            int nonzero = 0;
            for (int run = 0; run < 200000; run++)
            {
                for (int i = 0; i < 16; i++)
                {
                    // vp8cx_init_quantizer's factors: any step from 4 to the largest, 157 * 155 / 100.
                    int step = i < 2 ? r.Next(4, 244) : d.dequant[1];
                    int l = 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)step);
                    d.dequant[i] = (short)step;
                    b.quant[i] = (short)(1 + (1 << (16 + l)) / step - (1 << 16));
                    b.quant_shift[i] = (short)(1 << (16 - l));
                    b.quant_fast[i] = (short)((1 << 16) / step);
                    b.zbin[i] = (short)(((run & 1) != 0 ? 84 : 80) * step + 64 >> 7);
                    b.round[i] = (short)(48 * step >> 7);
                    b.zrun_zbin_boost[i] = (short)(d.dequant[1] * boost[i] >> 7);
                    int range = 1 << r.Next(1, 16);
                    b.coeff[i] = r.Next(4) == 0 ? (short)0 : (short)Math.Clamp(r.Next(-range, range + 1), -32640, 32640);
                }
                b.zbin_extra = (short)(r.Next(3) == 0 ? d.dequant[1] * r.Next(0, 300) >> 7 : 0);

                if (regular) { vp8_regular_quantize_b_c(&b, &d); } else { vp8_fast_quantize_b_c(&b, &d); }
                byte expected = eob;
                new Span<short>(d.qcoeff, 16).CopyTo(new Span<short>(q, 16));
                new Span<short>(d.dqcoeff, 16).CopyTo(new Span<short>(dq, 16));
                new Span<short>(d.qcoeff, 32).Fill(99);
                eob = 99;
                if (regular) { vp8_regular_quantize_b_simd(&b, &d); } else { vp8_fast_quantize_b_simd(&b, &d); }
                Assert.Equal(expected, eob);
                Assert.True(new Span<short>(d.qcoeff, 16).SequenceEqual(new Span<short>(q, 16)), $"qcoeff, run {run}");
                Assert.True(new Span<short>(d.dqcoeff, 16).SequenceEqual(new Span<short>(dq, 16)), $"dqcoeff, run {run}");
                nonzero += eob;
            }
            Assert.True(nonzero > 200000);
        }
        finally
        {
            NativeMemory.AlignedFree(t);
        }
    }

    [Fact]
    public void MacroblockErrors()
    {
        var r = new Random(11);
        MACROBLOCK* mb = (MACROBLOCK*)NativeMemory.AlignedAlloc((nuint)sizeof(MACROBLOCK), 32);
        short* t = (short*)Alloc(25 * 16 * 2 * 2);
        try
        {
            for (int i = 0; i < 25; i++)
            {
                mb->block[i].coeff = t + 32 * i;
                mb->e_mbd.block[i].dqcoeff = t + 32 * i + 16;
            }
            for (int run = 0; run < 2000; run++)
            {
                int range = 1 << r.Next(1, 14);
                for (int i = 0; i < 800; i++)
                {
                    t[i] = (short)r.Next(-range, range + 1);
                }
                Assert.Equal(vp8_mbblock_error_c(mb, 0), vp8_mbblock_error_simd(mb, 0));
                Assert.Equal(vp8_mbblock_error_c(mb, 1), vp8_mbblock_error_simd(mb, 1));
                Assert.Equal(vp8_mbuverror_c(mb), vp8_mbuverror_simd(mb));
            }
        }
        finally
        {
            NativeMemory.AlignedFree(t);
            NativeMemory.AlignedFree(mb);
        }
    }
}
