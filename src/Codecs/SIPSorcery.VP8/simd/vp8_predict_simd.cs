//-----------------------------------------------------------------------------
// Filename: vp8_predict_simd.cs
//
// Description: SIMD forms of vp8/common/filter.c, the six tap and bilinear
// predictors, and of the block copies in reconinter.c.
//
// Exactness: C filters across then down, rounding and clamping to a byte after
// each. A filter at offset 0 is the identity there, so its pass is left out
// here. The six products need 17 bits, so the last is added with saturation:
// the others can't overflow, and a sum past 32767 clamps to 255 either way.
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
using static SIPSorcery.VP8.simd;

namespace SIPSorcery.VP8;

internal static unsafe class vp8_predict_simd
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> Load(uint8_t* p, int w) => w == 16 ? Load16(p) : w == 8 ? Load8(p) : Load4(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store(uint8_t* p, Vector128<byte> v, int w)
    {
        if (w == 16)
        {
            Store16(p, v);
        }
        else if (w == 8)
        {
            Store8(p, v);
        }
        else
        {
            Store4(p, v);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Copy(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride, int w, int h)
    {
        for (int i = 0; i < h; i++)
        {
            Store(dst, Load(src, w), w);
            src += src_stride;
            dst += dst_stride;
        }
    }

    /// <summary>A pair of taps in every pair of lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<sbyte> Pair(short a, short b) => Vector128.Create((short)((byte)a | (b << 8))).AsSByte();

    /// <summary>a * the first of the taps + b * the second, for the low or the high 8 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Mul2(Vector128<byte> a, Vector128<byte> b, Vector128<sbyte> taps, bool high)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.MultiplyAddAdjacent(high ? Zip8Hi(a, b) : Zip8Lo(a, b), taps);
        }
        return (high ? Hi16(a) : Lo16(a)) * (short)taps.GetElement(0) + (high ? Hi16(b) : Lo16(b)) * (short)taps.GetElement(1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Six(Vector128<byte> v0, Vector128<byte> v1, Vector128<byte> v2, Vector128<byte> v3, Vector128<byte> v4, Vector128<byte> v5,
        Vector128<sbyte> t05, Vector128<sbyte> t13, Vector128<sbyte> t24, bool high) =>
        Vector128.ShiftRightArithmetic(AddSat16(Mul2(v0, v5, t05, high) + Vector128.Create((short)64) + Mul2(v1, v3, t13, high),
            Mul2(v2, v4, t24, high)), 7);

    /// <summary>One six tap pass: step is 1 to filter across, the stride to filter down.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SixTapPass(uint8_t* src, int src_stride, nint step, short* f, uint8_t* dst, int dst_stride, int w, int h)
    {
        Vector128<sbyte> t05 = Pair(f[0], f[5]), t13 = Pair(f[1], f[3]), t24 = Pair(f[2], f[4]);
        for (int i = 0; i < h; i++)
        {
            Vector128<byte> v0 = Load(src - 2 * step, w), v1 = Load(src - step, w), v2 = Load(src, w);
            Vector128<byte> v3 = Load(src + step, w), v4 = Load(src + 2 * step, w), v5 = Load(src + 3 * step, w);
            Vector128<short> lo = Six(v0, v1, v2, v3, v4, v5, t05, t13, t24, false);
            Store(dst, PackUs(lo, w == 16 ? Six(v0, v1, v2, v3, v4, v5, t05, t13, t24, true) : lo), w);
            src += src_stride;
            dst += dst_stride;
        }
    }

    /// <summary>tmp is 21 rows of 16 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SixTap(uint8_t* src, int src_stride, int xoffset, int yoffset, uint8_t* dst, int dst_stride, int w, int h, uint8_t* tmp)
    {
        short* fx = (short*)&vp8_sub_pel_filters[xoffset], fy = (short*)&vp8_sub_pel_filters[yoffset];
        if (yoffset == 0)
        {
            if (xoffset == 0)
            {
                Copy(src, src_stride, dst, dst_stride, w, h);
                return;
            }
            SixTapPass(src, src_stride, 1, fx, dst, dst_stride, w, h);
        }
        else if (xoffset == 0)
        {
            SixTapPass(src, src_stride, src_stride, fy, dst, dst_stride, w, h);
        }
        else
        {
            SixTapPass(src - 2 * src_stride, src_stride, 1, fx, tmp, 16, w, h + 5);
            SixTapPass(tmp + 32, 16, 16, fy, dst, dst_stride, w, h);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BilinearPass(uint8_t* src, int src_stride, nint step, int offset, uint8_t* dst, int dst_stride, int w, int h)
    {
        Vector128<sbyte> t = Pair((short)(128 - 16 * offset), (short)(16 * offset));
        Vector128<short> round = Vector128.Create((short)64);
        for (int i = 0; i < h; i++)
        {
            Vector128<byte> a = Load(src, w), b = Load(src + step, w);
            Vector128<short> lo = Vector128.ShiftRightArithmetic(Mul2(a, b, t, false) + round, 7);
            Store(dst, PackUs(lo, w == 16 ? Vector128.ShiftRightArithmetic(Mul2(a, b, t, true) + round, 7) : lo), w);
            src += src_stride;
            dst += dst_stride;
        }
    }

    /// <summary>tmp is 17 rows of 16 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Bilinear(uint8_t* src, int src_stride, int xoffset, int yoffset, uint8_t* dst, int dst_stride, int w, int h, uint8_t* tmp)
    {
        if (yoffset == 0)
        {
            if (xoffset == 0)
            {
                Copy(src, src_stride, dst, dst_stride, w, h);
                return;
            }
            BilinearPass(src, src_stride, 1, xoffset, dst, dst_stride, w, h);
        }
        else if (xoffset == 0)
        {
            BilinearPass(src, src_stride, src_stride, yoffset, dst, dst_stride, w, h);
        }
        else
        {
            BilinearPass(src, src_stride, 1, xoffset, tmp, 16, w, h + 1);
            BilinearPass(tmp, 16, 16, yoffset, dst, dst_stride, w, h);
        }
    }

    // ---- the rtcd entries ----

    internal static void vp8_sixtap_predict16x16_simd(uint8_t* src_ptr, int src_stride, int xoffset, int yoffset, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_sixtap_predict16x16_c(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride);
            return;
        }
        uint8_t* tmp = stackalloc uint8_t[21 * 16];
        SixTap(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride, 16, 16, tmp);
    }

    internal static void vp8_sixtap_predict8x8_simd(uint8_t* src_ptr, int src_stride, int xoffset, int yoffset, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_sixtap_predict8x8_c(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride);
            return;
        }
        uint8_t* tmp = stackalloc uint8_t[21 * 16];
        SixTap(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride, 8, 8, tmp);
    }

    internal static void vp8_sixtap_predict8x4_simd(uint8_t* src_ptr, int src_stride, int xoffset, int yoffset, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_sixtap_predict8x4_c(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride);
            return;
        }
        uint8_t* tmp = stackalloc uint8_t[21 * 16];
        SixTap(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride, 8, 4, tmp);
    }

    internal static void vp8_sixtap_predict4x4_simd(uint8_t* src_ptr, int src_stride, int xoffset, int yoffset, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_sixtap_predict4x4_c(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride);
            return;
        }
        uint8_t* tmp = stackalloc uint8_t[21 * 16];
        SixTap(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride, 4, 4, tmp);
    }

    internal static void vp8_bilinear_predict16x16_simd(uint8_t* src_ptr, int src_stride, int xoffset, int yoffset, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_bilinear_predict16x16_c(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride);
            return;
        }
        uint8_t* tmp = stackalloc uint8_t[17 * 16];
        Bilinear(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride, 16, 16, tmp);
    }

    internal static void vp8_bilinear_predict8x8_simd(uint8_t* src_ptr, int src_stride, int xoffset, int yoffset, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_bilinear_predict8x8_c(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride);
            return;
        }
        uint8_t* tmp = stackalloc uint8_t[17 * 16];
        Bilinear(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride, 8, 8, tmp);
    }

    internal static void vp8_bilinear_predict8x4_simd(uint8_t* src_ptr, int src_stride, int xoffset, int yoffset, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_bilinear_predict8x4_c(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride);
            return;
        }
        uint8_t* tmp = stackalloc uint8_t[17 * 16];
        Bilinear(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride, 8, 4, tmp);
    }

    internal static void vp8_bilinear_predict4x4_simd(uint8_t* src_ptr, int src_stride, int xoffset, int yoffset, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_bilinear_predict4x4_c(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride);
            return;
        }
        uint8_t* tmp = stackalloc uint8_t[17 * 16];
        Bilinear(src_ptr, src_stride, xoffset, yoffset, dst_ptr, dst_stride, 4, 4, tmp);
    }

    internal static void vp8_copy_mem16x16_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride)
    {
        if (!s_on)
        {
            vp8_copy_mem16x16_c(src, src_stride, dst, dst_stride);
            return;
        }
        Copy(src, src_stride, dst, dst_stride, 16, 16);
    }

    internal static void vp8_copy_mem8x8_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride)
    {
        if (!s_on)
        {
            vp8_copy_mem8x8_c(src, src_stride, dst, dst_stride);
            return;
        }
        Copy(src, src_stride, dst, dst_stride, 8, 8);
    }

    internal static void vp8_copy_mem8x4_simd(uint8_t* src, int src_stride, uint8_t* dst, int dst_stride)
    {
        if (!s_on)
        {
            vp8_copy_mem8x4_c(src, src_stride, dst, dst_stride);
            return;
        }
        Copy(src, src_stride, dst, dst_stride, 8, 4);
    }
}
