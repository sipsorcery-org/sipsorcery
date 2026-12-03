//-----------------------------------------------------------------------------
// Filename: intrapred_simd.cs
//
// Description: SIMD forms of vpx_dsp/intrapred.c's DC, DC top, DC left, DC 128,
// V, H and TM predictors for 4x4 to 32x32 blocks: the ones the realtime
// encoder's intra search tries, and the commonest in decoding. Not a port:
// written afresh to give exactly what the C predictors give.
//
// Exactness: the DC sums are psadbw against 0 (or its Arm form), and the C's
// (sum + n / 2) / n with n a power of 2. TM's left + above - above[-1] is in
// 16-bit lanes, and its clip_pixel the unsigned saturating pack.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 29 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Runtime.Intrinsics;
using static SIPSorcery.VP9.simd;

namespace SIPSorcery.VP9;

internal static unsafe class intrapred_simd
{
    // ---- helpers, inlined with bs constant ----

    /// <summary>The sum of the <paramref name="bs"/> bytes at <paramref name="p"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Sum(uint8_t* p, int bs)
    {
        Vector128<uint> z = Vector128<uint>.Zero;
        Vector128<byte> zb = Vector128<byte>.Zero;
        return bs switch
        {
            4 => SadTotal(SadAdd(z, Load4(p), zb)),
            8 => SadTotal(SadAdd(z, Load8(p), zb)),
            16 => SadTotal(SadAdd(z, Load16(p), zb)),
            _ => SadTotal(SadAdd(SadAdd(z, Load16(p), zb), Load16(p + 16), zb)),
        };
    }

    /// <summary>A row of <paramref name="bs"/> bytes: <paramref name="lo"/>'s first ones, and <paramref name="hi"/> for bytes 16 to 31.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Row(uint8_t* dst, int bs, Vector128<byte> lo, Vector128<byte> hi)
    {
        switch (bs)
        {
            case 4: Store4(dst, lo); break;
            case 8: Store8(dst, lo); break;
            case 16: Store16(dst, lo); break;
            default: Store16(dst, lo); Store16(dst + 16, hi); break;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Fill(uint8_t* dst, nint stride, int bs, uint value)
    {
        Vector128<byte> v = Vector128.Create((byte)value);
        for (int r = 0; r < bs; r++, dst += stride)
        {
            Row(dst, bs, v, v);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Dc(uint8_t* dst, nint stride, int bs, uint8_t* above, uint8_t* left) =>
        Fill(dst, stride, bs, (Sum(above, bs) + Sum(left, bs) + (uint)bs) / (uint)(2 * bs));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DcTop(uint8_t* dst, nint stride, int bs, uint8_t* above, uint8_t* left) =>
        Fill(dst, stride, bs, (Sum(above, bs) + (uint)(bs >> 1)) / (uint)bs);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DcLeft(uint8_t* dst, nint stride, int bs, uint8_t* above, uint8_t* left) =>
        Fill(dst, stride, bs, (Sum(left, bs) + (uint)(bs >> 1)) / (uint)bs);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Dc128(uint8_t* dst, nint stride, int bs, uint8_t* above, uint8_t* left) =>
        Fill(dst, stride, bs, 128);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void V(uint8_t* dst, nint stride, int bs, uint8_t* above, uint8_t* left)
    {
        Vector128<byte> lo = bs == 4 ? Load4(above) : bs == 8 ? Load8(above) : Load16(above);
        Vector128<byte> hi = bs == 32 ? Load16(above + 16) : lo;
        for (int r = 0; r < bs; r++, dst += stride)
        {
            Row(dst, bs, lo, hi);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void H(uint8_t* dst, nint stride, int bs, uint8_t* above, uint8_t* left)
    {
        for (int r = 0; r < bs; r++, dst += stride)
        {
            Vector128<byte> v = Vector128.Create(left[r]);
            Row(dst, bs, v, v);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Tm(uint8_t* dst, nint stride, int bs, uint8_t* above, uint8_t* left)
    {
        // clip_pixel(left[r] + above[c] - above[-1]), with above[c] - above[-1] worked out once.
        Vector128<short> tl = Vector128.Create((short)above[-1]);
        Vector128<byte> a = bs == 4 ? Load4(above) : bs == 8 ? Load8(above) : Load16(above);
        Vector128<short> d0 = Lo16(a) - tl, d1 = Hi16(a) - tl, d2 = default, d3 = default;
        if (bs == 32)
        {
            a = Load16(above + 16);
            d2 = Lo16(a) - tl;
            d3 = Hi16(a) - tl;
        }
        for (int r = 0; r < bs; r++, dst += stride)
        {
            Vector128<short> l = Vector128.Create((short)left[r]);
            Vector128<byte> lo = bs <= 8 ? PackUs(d0 + l, d0 + l) : PackUs(d0 + l, d1 + l);
            Vector128<byte> hi = bs == 32 ? PackUs(d2 + l, d3 + l) : lo;
            Row(dst, bs, lo, hi);
        }
    }

    // ---- the rtcd entries ----

    internal static void vpx_dc_predictor_4x4_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Dc(dst, stride, 4, above, left); } else { vpx_dc_predictor_4x4_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_predictor_8x8_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Dc(dst, stride, 8, above, left); } else { vpx_dc_predictor_8x8_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_predictor_16x16_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Dc(dst, stride, 16, above, left); } else { vpx_dc_predictor_16x16_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_predictor_32x32_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Dc(dst, stride, 32, above, left); } else { vpx_dc_predictor_32x32_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_top_predictor_4x4_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { DcTop(dst, stride, 4, above, left); } else { vpx_dc_top_predictor_4x4_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_top_predictor_8x8_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { DcTop(dst, stride, 8, above, left); } else { vpx_dc_top_predictor_8x8_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_top_predictor_16x16_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { DcTop(dst, stride, 16, above, left); } else { vpx_dc_top_predictor_16x16_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_top_predictor_32x32_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { DcTop(dst, stride, 32, above, left); } else { vpx_dc_top_predictor_32x32_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_left_predictor_4x4_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { DcLeft(dst, stride, 4, above, left); } else { vpx_dc_left_predictor_4x4_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_left_predictor_8x8_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { DcLeft(dst, stride, 8, above, left); } else { vpx_dc_left_predictor_8x8_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_left_predictor_16x16_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { DcLeft(dst, stride, 16, above, left); } else { vpx_dc_left_predictor_16x16_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_left_predictor_32x32_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { DcLeft(dst, stride, 32, above, left); } else { vpx_dc_left_predictor_32x32_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_128_predictor_4x4_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Dc128(dst, stride, 4, above, left); } else { vpx_dc_128_predictor_4x4_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_128_predictor_8x8_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Dc128(dst, stride, 8, above, left); } else { vpx_dc_128_predictor_8x8_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_128_predictor_16x16_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Dc128(dst, stride, 16, above, left); } else { vpx_dc_128_predictor_16x16_c(dst, stride, above, left); }
    }

    internal static void vpx_dc_128_predictor_32x32_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Dc128(dst, stride, 32, above, left); } else { vpx_dc_128_predictor_32x32_c(dst, stride, above, left); }
    }

    internal static void vpx_v_predictor_4x4_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { V(dst, stride, 4, above, left); } else { vpx_v_predictor_4x4_c(dst, stride, above, left); }
    }

    internal static void vpx_v_predictor_8x8_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { V(dst, stride, 8, above, left); } else { vpx_v_predictor_8x8_c(dst, stride, above, left); }
    }

    internal static void vpx_v_predictor_16x16_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { V(dst, stride, 16, above, left); } else { vpx_v_predictor_16x16_c(dst, stride, above, left); }
    }

    internal static void vpx_v_predictor_32x32_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { V(dst, stride, 32, above, left); } else { vpx_v_predictor_32x32_c(dst, stride, above, left); }
    }

    internal static void vpx_h_predictor_4x4_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { H(dst, stride, 4, above, left); } else { vpx_h_predictor_4x4_c(dst, stride, above, left); }
    }

    internal static void vpx_h_predictor_8x8_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { H(dst, stride, 8, above, left); } else { vpx_h_predictor_8x8_c(dst, stride, above, left); }
    }

    internal static void vpx_h_predictor_16x16_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { H(dst, stride, 16, above, left); } else { vpx_h_predictor_16x16_c(dst, stride, above, left); }
    }

    internal static void vpx_h_predictor_32x32_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { H(dst, stride, 32, above, left); } else { vpx_h_predictor_32x32_c(dst, stride, above, left); }
    }

    internal static void vpx_tm_predictor_4x4_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Tm(dst, stride, 4, above, left); } else { vpx_tm_predictor_4x4_c(dst, stride, above, left); }
    }

    internal static void vpx_tm_predictor_8x8_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Tm(dst, stride, 8, above, left); } else { vpx_tm_predictor_8x8_c(dst, stride, above, left); }
    }

    internal static void vpx_tm_predictor_16x16_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Tm(dst, stride, 16, above, left); } else { vpx_tm_predictor_16x16_c(dst, stride, above, left); }
    }

    internal static void vpx_tm_predictor_32x32_simd(uint8_t* dst, ptrdiff_t stride, uint8_t* above, uint8_t* left)
    {
        if (vpx_simd) { Tm(dst, stride, 32, above, left); } else { vpx_tm_predictor_32x32_c(dst, stride, above, left); }
    }
}
