//-----------------------------------------------------------------------------
// Filename: warp_simd.cs
//
// Description: A SIMD form of av1/common/warped_motion.c's av1_warp_affine, which
// predicts 8x8 blocks with a filter of its own for every pixel.
//
// Exactness: across, the sums are bytes times taps in pairs of taps four apart,
// whose sizes add to at most 127, so no pair passes 16 bits, and the sum with
// its offset fits an unsigned 16-bit lane (at most 61,013) as the C asserts.
// Down, they are 32-bit as in C.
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
using System.Runtime.Intrinsics.X86;
using static SIPSorcery.AV1.simd;

namespace SIPSorcery.AV1;

internal static unsafe class warp_simd
{
    // av1_warped_filter with each filter's taps in the order 0 4 1 5 2 6 3 7.
    private static readonly ulong* s_across = MakeAcross();

    private static ulong* MakeAcross()
    {
        const int N = WARPEDPIXEL_PREC_SHIFTS * 3 + 1;
        ulong* t = Tab.Zeroed<ulong>(N);
        sbyte* f = (sbyte*)av1_warped_filter;
        for (int i = 0; i < N * 8; i++)
        {
            ((sbyte*)t)[i] = f[(i & ~7) + ((i & 7) >> 1) + ((i & 1) << 2)];
        }
        return t;
    }

    // The bytes the 8 taps of a pixel and the next one see.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Window(int l) => Vector128.Create((byte)0, 4, 1, 5, 2, 6, 3, 7, 1, 5, 2, 6, 3, 7, 4, 8) + Vector128.Create((byte)l);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Across(int sx) => s_across[ROUND_POWER_OF_TWO(sx, WARPEDDIFF_PREC_BITS) + WARPEDPIXEL_PREC_SHIFTS];

    private struct Taps
    {
        public Vector128<short> a, b, c, d;
    }

    /// <summary>The down filters of 8 columns: in a their taps 0 and 1, in b 2 and 3, and so on, as pairs of bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Down(int sy, int gamma, out Taps t)
    {
        ulong* f = (ulong*)av1_warped_filter;
        ulong* c = stackalloc ulong[8];
        for (int l = 0; l < 8; l++)
        {
            c[l] = f[ROUND_POWER_OF_TWO(sy, WARPEDDIFF_PREC_BITS) + WARPEDPIXEL_PREC_SHIFTS];
            sy += gamma;
        }
        Vector128<byte> a0 = Zip16Lo(Vector128.CreateScalar(c[0]).AsByte(), Vector128.CreateScalar(c[1]).AsByte());
        Vector128<byte> a1 = Zip16Lo(Vector128.CreateScalar(c[2]).AsByte(), Vector128.CreateScalar(c[3]).AsByte());
        Vector128<byte> a2 = Zip16Lo(Vector128.CreateScalar(c[4]).AsByte(), Vector128.CreateScalar(c[5]).AsByte());
        Vector128<byte> a3 = Zip16Lo(Vector128.CreateScalar(c[6]).AsByte(), Vector128.CreateScalar(c[7]).AsByte());
        Vector128<byte> b0 = Zip32Lo(a0, a1), b1 = Zip32Hi(a0, a1), b2 = Zip32Lo(a2, a3), b3 = Zip32Hi(a2, a3);
        t.a = Zip64Lo(b0, b2).AsInt16();
        t.b = Zip64Hi(b0, b2).AsInt16();
        t.c = Zip64Lo(b1, b3).AsInt16();
        t.d = Zip64Hi(b1, b3).AsInt16();
    }

    /// <summary>Rows p and p + 8 times a pair of taps.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<int> Mul256(int16_t* p, Vector128<short> taps)
    {
        Vector128<short> r0 = Vector128.Load(p), r1 = Vector128.Load(p + 8);
        return Avx2.MultiplyAddAdjacent(Vector256.Create(ZipLow(r0, r1), ZipHigh(r0, r1)), Avx2.ConvertToVector256Int16(taps.AsSByte()));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Mul128(int16_t* p, Vector128<short> taps, ref Vector128<int> lo, ref Vector128<int> hi)
    {
        Vector128<short> r0 = Vector128.Load(p), r1 = Vector128.Load(p + 8);
        lo += MAdd(ZipLow(r0, r1), Vector128.WidenLower(taps.AsSByte()));
        hi += MAdd(ZipHigh(r0, r1), Vector128.WidenUpper(taps.AsSByte()));
    }

    internal static void av1_warp_affine_simd(int32_t* mat, uint8_t* @ref, int width, int height, int stride, uint8_t* pred, int p_col, int p_row, int p_width, int p_height, int p_stride, int subsampling_x, int subsampling_y, ConvolveParams* conv_params, int16_t alpha, int16_t beta, int16_t gamma, int16_t delta)
    {
        bool compound = conv_params->is_compound != 0;
        if (!aom_simd || ((p_width | p_height) & 7) != 0 || conv_params->round_0 != 3 || (compound && conv_params->round_1 != 7))
        {
            av1_warp_affine_c(mat, @ref, width, height, stride, pred, p_col, p_row, p_width, p_height, p_stride, subsampling_x, subsampling_y, conv_params, alpha, beta, gamma, delta);
            return;
        }
        int16_t* tmp = stackalloc int16_t[15 * 8];
        uint8_t* edge = stackalloc uint8_t[16];
        ulong* f = stackalloc ulong[8];
        int shift = compound ? 7 : 11;
        Vector128<int> round = Vector128.Create((1 << 19) + (1 << (shift - 1)) - (compound ? 0 : 384 << 11));
        for (int i = p_row; i < p_row + p_height; i += 8)
        {
            for (int j = p_col; j < p_col + p_width; j += 8)
            {
                int src_x = (j + 4) << subsampling_x, src_y = (i + 4) << subsampling_y;
                long x4 = ((long)mat[2] * src_x + (long)mat[3] * src_y + mat[0]) >> subsampling_x;
                long y4 = ((long)mat[4] * src_x + (long)mat[5] * src_y + mat[1]) >> subsampling_y;
                int ix4 = (int)(x4 >> WARPEDMODEL_PREC_BITS), sx4 = (int)(x4 & ((1 << WARPEDMODEL_PREC_BITS) - 1));
                int iy4 = (int)(y4 >> WARPEDMODEL_PREC_BITS), sy4 = (int)(y4 & ((1 << WARPEDMODEL_PREC_BITS) - 1));
                sx4 = (sx4 - 4 * alpha - 4 * beta) & ~((1 << WARP_PARAM_REDUCE_BITS) - 1);
                sy4 = (sy4 - 4 * gamma - 4 * delta) & ~((1 << WARP_PARAM_REDUCE_BITS) - 1);

                // Across: 15 rows of 8.
                int first = ix4 - 7;
                bool inside = first >= 0 && first <= width - 16;
                Vector256<sbyte> c0 = default, c1 = default;
                for (int k = 0; k < 15; k++)
                {
                    uint8_t* row = @ref + (nint)clamp(iy4 + k - 7, 0, height - 1) * stride;
                    if (inside)
                    {
                        row += first;
                    }
                    else
                    {
                        for (int x = 0; x < 16; x++)
                        {
                            edge[x] = row[clamp(first + x, 0, width - 1)];
                        }
                        row = edge;
                    }
                    if (k == 0 || beta != 0)
                    {
                        int sx = sx4 + beta * (k - 3);
                        for (int l = 0; l < 8; l++)
                        {
                            f[l] = Across(sx);
                            sx += alpha;
                        }
                        c0 = Vector256.Create(f[0], f[1], f[4], f[5]).AsSByte();
                        c1 = Vector256.Create(f[2], f[3], f[6], f[7]).AsSByte();
                    }
                    Vector128<byte> v = Load16(row);
                    Vector128<short> sum;
                    if (Avx2.IsSupported)
                    {
                        Vector256<byte> p = Vector256.Create(v, v);
                        Vector256<short> s = Avx2.HorizontalAdd(Avx2.MultiplyAddAdjacent(Avx2.Shuffle(p, Vector256.Create(Window(0), Window(4))), c0),
                            Avx2.MultiplyAddAdjacent(Avx2.Shuffle(p, Vector256.Create(Window(2), Window(6))), c1));
                        sum = AddPairs(s.GetLower(), s.GetUpper());
                    }
                    else
                    {
                        sum = AddPairs(AddPairs(MAddUs(Pick(v, Window(0)), c0.GetLower()), MAddUs(Pick(v, Window(2)), c1.GetLower())),
                            AddPairs(MAddUs(Pick(v, Window(4)), c0.GetUpper()), MAddUs(Pick(v, Window(6)), c1.GetUpper())));
                    }
                    Vector128.ShiftRightLogical(sum + Vector128.Create((short)((1 << 14) + 4)), 3).Store(tmp + 8 * k);
                }

                // Down.
                Taps t = default;
                for (int k = 0; k < 8; k++)
                {
                    if (k == 0 || delta != 0)
                    {
                        Down(sy4 + delta * k, gamma, out t);
                    }
                    int16_t* p = tmp + 8 * k;
                    Vector128<int> lo, hi;
                    if (Avx2.IsSupported)
                    {
                        Vector256<int> s = Mul256(p, t.a) + Mul256(p + 16, t.b) + Mul256(p + 32, t.c) + Mul256(p + 48, t.d);
                        s = Vector256.ShiftRightArithmetic(s + Vector256.Create(round, round), shift);
                        lo = s.GetLower();
                        hi = s.GetUpper();
                    }
                    else
                    {
                        lo = round;
                        hi = round;
                        Mul128(p, t.a, ref lo, ref hi);
                        Mul128(p + 16, t.b, ref lo, ref hi);
                        Mul128(p + 32, t.c, ref lo, ref hi);
                        Mul128(p + 48, t.d, ref lo, ref hi);
                        lo = Vector128.ShiftRightArithmetic(lo, shift);
                        hi = Vector128.ShiftRightArithmetic(hi, shift);
                    }
                    Vector128<short> r = PackS(lo, hi);
                    uint8_t* dst = pred + (nint)(i - p_row + k) * p_stride + (j - p_col);
                    if (!compound)
                    {
                        Store8(dst, PackUs(r, r));
                        continue;
                    }
                    int16_t* dst16 = (int16_t*)conv_params->dst + (nint)(i - p_row + k) * conv_params->dst_stride + (j - p_col);
                    if (conv_params->do_average == 0)
                    {
                        r.Store(dst16);
                        continue;
                    }
                    Vector128<short> a = Vector128.Load(dst16);
                    if (conv_params->use_dist_wtd_comp_avg != 0)
                    {
                        Vector128<short> w = Vector128.Create(conv_params->fwd_offset | conv_params->bck_offset << 16).AsInt16();
                        a = PackS(Vector128.ShiftRightArithmetic(MAdd(ZipLow(a, r), w), DIST_PRECISION_BITS), Vector128.ShiftRightArithmetic(MAdd(ZipHigh(a, r), w), DIST_PRECISION_BITS));
                    }
                    else
                    {
                        a = Vector128.ShiftRightArithmetic(a + r, 1);
                    }
                    // less (1 << 12) + (1 << 11), rounded, >> 4
                    a = Vector128.ShiftRightArithmetic(a - Vector128.Create((short)(6144 - 8)), 4);
                    Store8(dst, PackUs(a, a));
                }
            }
        }
    }
}
