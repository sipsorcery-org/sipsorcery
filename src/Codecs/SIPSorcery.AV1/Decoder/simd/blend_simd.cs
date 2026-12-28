//-----------------------------------------------------------------------------
// Filename: blend_simd.cs
//
// Description: SIMD forms of the mask blends (aom_dsp/blend_a64_*.c) and of the mask
// made from two predictions' difference (av1/common/reconinter.c).
//
// Exactness: a blend of bytes, m * a + (64 - m) * b, is at most 64 * 255, and
// one of compound sums is done in 32 bits; both are the C's sums as they are.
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

internal static unsafe class blend_simd
{
    /// <summary>A row's mask for w (4, 8 or 16) pixels, from one, two or four mask values each.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Mask(uint8_t* m, nint stride, int w, int subw, int subh)
    {
        if (subw == 0)
        {
            return subh == 0 ? LoadW(m, w) : Avg(LoadW(m, w), LoadW(m + stride, w));
        }
        Vector128<sbyte> one = Vector128.Create((sbyte)1);
        Vector128<short> lo = MAddUs(LoadW(m, 2 * w), one), hi = w == 16 ? MAddUs(Load16(m + 16), one) : lo;
        if (subh != 0)
        {
            Vector128<short> two = Vector128.Create((short)2);
            lo = Vector128.ShiftRightLogical(lo + MAddUs(LoadW(m + stride, 2 * w), one) + two, 2);
            hi = w == 16 ? Vector128.ShiftRightLogical(hi + MAddUs(Load16(m + stride + 16), one) + two, 2) : lo;
        }
        else
        {
            lo = Vector128.ShiftRightLogical(lo + Vector128.Create((short)1), 1);
            hi = w == 16 ? Vector128.ShiftRightLogical(hi + Vector128.Create((short)1), 1) : lo;
        }
        return PackUs(lo, hi);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Blend(Vector128<byte> a, Vector128<byte> b, Vector128<byte> m, int w)
    {
        Vector128<byte> n = Vector128.Create((byte)AOM_BLEND_A64_MAX_ALPHA) - m;
        Vector128<short> r = Vector128.Create((short)32);
        Vector128<short> lo = Vector128.ShiftRightLogical(MAddUs(Zip8Lo(a, b), Zip8Lo(m, n).AsSByte()) + r, AOM_BLEND_A64_ROUND_BITS);
        Vector128<short> hi = w >= 16 ? Vector128.ShiftRightLogical(MAddUs(Zip8Hi(a, b), Zip8Hi(m, n).AsSByte()) + r, AOM_BLEND_A64_ROUND_BITS) : lo;
        return PackUs(lo, hi);
    }

    internal static void aom_blend_a64_mask_simd(uint8_t* dst, uint32_t dst_stride, uint8_t* src0, uint32_t src0_stride, uint8_t* src1, uint32_t src1_stride, uint8_t* mask, uint32_t mask_stride, int w, int h, int subw, int subh)
    {
        if (!aom_simd || w < 4)
        {
            aom_blend_a64_mask_c(dst, dst_stride, src0, src0_stride, src1, src1_stride, mask, mask_stride, w, h, subw, subh);
            return;
        }
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x += 16)
            {
                StoreW(dst + x, Blend(LoadW(src0 + x, w), LoadW(src1 + x, w), Mask(mask + (x << subw), (nint)mask_stride, AOMMIN(w, 16), subw, subh), w), w);
            }
            dst += dst_stride;
            src0 += src0_stride;
            src1 += src1_stride;
            mask += mask_stride << subh;
        }
    }

    internal static void aom_blend_a64_hmask_simd(uint8_t* dst, uint32_t dst_stride, uint8_t* src0, uint32_t src0_stride, uint8_t* src1, uint32_t src1_stride, uint8_t* mask, int w, int h)
    {
        if (!aom_simd || w < 4)
        {
            aom_blend_a64_hmask_c(dst, dst_stride, src0, src0_stride, src1, src1_stride, mask, w, h);
            return;
        }
        aom_blend_a64_mask_simd(dst, dst_stride, src0, src0_stride, src1, src1_stride, mask, 0, w, h, 0, 0);
    }

    internal static void aom_blend_a64_vmask_simd(uint8_t* dst, uint32_t dst_stride, uint8_t* src0, uint32_t src0_stride, uint8_t* src1, uint32_t src1_stride, uint8_t* mask, int w, int h)
    {
        if (!aom_simd || w < 4)
        {
            aom_blend_a64_vmask_c(dst, dst_stride, src0, src0_stride, src1, src1_stride, mask, w, h);
            return;
        }
        for (int y = 0; y < h; y++)
        {
            Vector128<byte> m = Vector128.Create(mask[y]);
            for (int x = 0; x < w; x += 16)
            {
                StoreW(dst + x, Blend(LoadW(src0 + x, w), LoadW(src1 + x, w), m, w), w);
            }
            dst += dst_stride;
            src0 += src0_stride;
            src1 += src1_stride;
        }
    }

    /// <summary>8 compound sums (4 for w 4) blended to 16-bit pixels, not yet clipped.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Blend16(CONV_BUF_TYPE* a, CONV_BUF_TYPE* b, Vector128<short> m, int w)
    {
        Vector128<short> s0 = w == 4 ? Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(a)).AsInt16() : Vector128.Load((short*)a);
        Vector128<short> s1 = w == 4 ? Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(b)).AsInt16() : Vector128.Load((short*)b);
        Vector128<short> n = Vector128.Create((short)AOM_BLEND_A64_MAX_ALPHA) - m;
        Vector128<short> r = PackS(Vector128.ShiftRightArithmetic(MAdd(ZipLow(s0, s1), ZipLow(m, n)), AOM_BLEND_A64_ROUND_BITS),
            Vector128.ShiftRightArithmetic(MAdd(ZipHigh(s0, s1), ZipHigh(m, n)), AOM_BLEND_A64_ROUND_BITS));
        // less (1 << 12) + (1 << 11), rounded, >> 4
        return Vector128.ShiftRightArithmetic(r - Vector128.Create((short)(6144 - 8)), 4);
    }

    internal static void aom_lowbd_blend_a64_d16_mask_simd(uint8_t* dst, uint32_t dst_stride, CONV_BUF_TYPE* src0, uint32_t src0_stride, CONV_BUF_TYPE* src1, uint32_t src1_stride, uint8_t* mask, uint32_t mask_stride, int w, int h, int subw, int subh, ConvolveParams* conv_params)
    {
        if (!aom_simd || w < 4 || conv_params->round_0 != 3 || conv_params->round_1 != 7)
        {
            aom_lowbd_blend_a64_d16_mask_c(dst, dst_stride, src0, src0_stride, src1, src1_stride, mask, mask_stride, w, h, subw, subh, conv_params);
            return;
        }
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x += 16)
            {
                Vector128<byte> m = Mask(mask + (x << subw), (nint)mask_stride, AOMMIN(w, 16), subw, subh);
                if (w >= 16 && Avx2.IsSupported)
                {
                    Vector256<short> a = Vector256.Load((short*)src0 + x), b = Vector256.Load((short*)src1 + x);
                    Vector256<short> m16 = Avx2.ConvertToVector256Int16(m), n = Vector256.Create((short)AOM_BLEND_A64_MAX_ALPHA) - m16;
                    Vector256<short> r = Avx2.PackSignedSaturate(
                        Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(Avx2.UnpackLow(a, b), Avx2.UnpackLow(m16, n)), AOM_BLEND_A64_ROUND_BITS),
                        Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(Avx2.UnpackHigh(a, b), Avx2.UnpackHigh(m16, n)), AOM_BLEND_A64_ROUND_BITS));
                    r = Vector256.ShiftRightArithmetic(r - Vector256.Create((short)(6144 - 8)), 4);
                    PackUs(r.GetLower(), r.GetUpper()).Store(dst + x);
                    continue;
                }
                Vector128<short> lo = Blend16(src0 + x, src1 + x, Lo16(m), w);
                StoreW(dst + x, PackUs(lo, w >= 16 ? Blend16(src0 + x + 8, src1 + x + 8, Hi16(m), w) : lo), w);
            }
            dst += dst_stride;
            src0 += src0_stride;
            src1 += src1_stride;
            mask += mask_stride << subh;
        }
    }

    internal static void av1_build_compound_diffwtd_mask_d16_simd(uint8_t* mask, DIFFWTD_MASK_TYPE mask_type, CONV_BUF_TYPE* src0, int src0_stride, CONV_BUF_TYPE* src1, int src1_stride, int h, int w, ConvolveParams* conv_params, int bd)
    {
        if (!aom_simd || w < 8 || bd != 8 || conv_params->round_0 != 3 || conv_params->round_1 != 7)
        {
            av1_build_compound_diffwtd_mask_d16_c(mask, mask_type, src0, src0_stride, src1, src1_stride, h, w, conv_params, bd);
            return;
        }
        // 38 + ((|a - b| + 8) >> 4) / 16, at most 64, or 64 less that.
        Vector128<short> round = Vector128.Create((short)8), most = Vector128.Create((short)AOM_BLEND_A64_MAX_ALPHA), start = Vector128.Create((short)38);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x += 8)
            {
                Vector128<short> d = Vector128.Abs(Vector128.Load((short*)src0 + x) - Vector128.Load((short*)src1 + x));
                d = Vector128.Min(start + Vector128.ShiftRightLogical(d + round, 8), most);
                d = mask_type == DIFFWTD_38_INV ? most - d : d;
                Store8(mask + x, PackUs(d, d));
            }
            src0 += src0_stride;
            src1 += src1_stride;
            mask += w;
        }
    }
}
