//-----------------------------------------------------------------------------
// Filename: vpx_sad_simd.cs
//
// Description: SIMD forms of vpx_dsp/sad.c: the sums of absolute differences
// of every block size, with a second prediction averaged in (_avg), against
// four references at once (x4d), and on every other row doubled (sad_skip).
// Exact: the sums are of bytes, in 32-bit lanes.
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
using System.Runtime.Intrinsics.X86;
using static SIPSorcery.VP9.simd;

namespace SIPSorcery.VP9;

internal static unsafe class vpx_sad_simd
{
    /// <summary>C's sad(): every row is read in full, 4 and 8 wide rows a few to a vector.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Sad(uint8_t* s, int ss, uint8_t* r, int rs, int w, int h)
    {
        if (w >= 32 && Avx2.IsSupported)
        {
            Vector256<uint> acc = Vector256<uint>.Zero;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 32)
                {
                    acc = SadAdd(acc, Vector256.Load(s + x), Vector256.Load(r + x));
                }
                s += ss;
                r += rs;
            }
            return SadTotal(acc);
        }
        Vector128<uint> a = Vector128<uint>.Zero;
        if (w >= 16)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 16)
                {
                    a = SadAdd(a, Load16(s + x), Load16(r + x));
                }
                s += ss;
                r += rs;
            }
        }
        else if (w == 8)
        {
            for (int y = 0; y < h; y += 2)
            {
                a = SadAdd(a, Load8x2(s, s + ss), Load8x2(r, r + rs));
                s += 2 * ss;
                r += 2 * rs;
            }
        }
        else if ((h & 3) == 0)
        {
            for (int y = 0; y < h; y += 4)
            {
                a = SadAdd(a, Load4x4(s, ss), Load4x4(r, rs));
                s += 4 * ss;
                r += 4 * rs;
            }
        }
        else
        {
            for (int y = 0; y < h; y += 2)
            {
                a = SadAdd(a, Load4x2(s, s + ss), Load4x2(r, r + rs));
                s += 2 * ss;
                r += 2 * rs;
            }
        }
        return SadTotal(a);
    }

    /// <summary>
    /// The _avg forms: C averages the reference with the second prediction (w wide, packed) into
    /// a block first, vpx_comp_avg_pred_c, then takes the SAD.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint SadAvg(uint8_t* s, int ss, uint8_t* r, int rs, uint8_t* p, int w, int h)
    {
        Vector128<uint> a = Vector128<uint>.Zero;
        if (w >= 16)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 16)
                {
                    a = SadAdd(a, Load16(s + x), Avg(Load16(r + x), Load16(p + x)));
                }
                s += ss;
                r += rs;
                p += w;
            }
        }
        else if (w == 8)
        {
            for (int y = 0; y < h; y += 2)
            {
                a = SadAdd(a, Load8x2(s, s + ss), Avg(Load8x2(r, r + rs), Load16(p)));
                s += 2 * ss;
                r += 2 * rs;
                p += 16;
            }
        }
        else
        {
            for (int y = 0; y < h; y += 4)
            {
                a = SadAdd(a, Load4x4(s, ss), Avg(Load4x4(r, rs), Load16(p)));
                s += 4 * ss;
                r += 4 * rs;
                p += 16;
            }
        }
        return SadTotal(a);
    }

    /// <summary>Four SADs, the source read once; each times <paramref name="scale"/> (2 for sad_skip).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Sad4d(uint8_t* s, int ss, uint8_t** refs, int rs, uint32_t* sads, int w, int h, uint scale)
    {
        uint8_t* r0 = refs[0], r1 = refs[1], r2 = refs[2], r3 = refs[3];
        if (w >= 32 && Avx2.IsSupported)
        {
            Vector256<uint> c0 = Vector256<uint>.Zero, c1 = c0, c2 = c0, c3 = c0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 32)
                {
                    Vector256<byte> v = Vector256.Load(s + x);
                    c0 = SadAdd(c0, v, Vector256.Load(r0 + x));
                    c1 = SadAdd(c1, v, Vector256.Load(r1 + x));
                    c2 = SadAdd(c2, v, Vector256.Load(r2 + x));
                    c3 = SadAdd(c3, v, Vector256.Load(r3 + x));
                }
                s += ss;
                r0 += rs;
                r1 += rs;
                r2 += rs;
                r3 += rs;
            }
            sads[0] = scale * SadTotal(c0);
            sads[1] = scale * SadTotal(c1);
            sads[2] = scale * SadTotal(c2);
            sads[3] = scale * SadTotal(c3);
            return;
        }
        Vector128<uint> a0 = Vector128<uint>.Zero, a1 = a0, a2 = a0, a3 = a0;
        if (w >= 16)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 16)
                {
                    Vector128<byte> v = Load16(s + x);
                    a0 = SadAdd(a0, v, Load16(r0 + x));
                    a1 = SadAdd(a1, v, Load16(r1 + x));
                    a2 = SadAdd(a2, v, Load16(r2 + x));
                    a3 = SadAdd(a3, v, Load16(r3 + x));
                }
                s += ss;
                r0 += rs;
                r1 += rs;
                r2 += rs;
                r3 += rs;
            }
        }
        else if (w == 8)
        {
            for (int y = 0; y < h; y += 2)
            {
                Vector128<byte> v = Load8x2(s, s + ss);
                a0 = SadAdd(a0, v, Load8x2(r0, r0 + rs));
                a1 = SadAdd(a1, v, Load8x2(r1, r1 + rs));
                a2 = SadAdd(a2, v, Load8x2(r2, r2 + rs));
                a3 = SadAdd(a3, v, Load8x2(r3, r3 + rs));
                s += 2 * ss;
                r0 += 2 * rs;
                r1 += 2 * rs;
                r2 += 2 * rs;
                r3 += 2 * rs;
            }
        }
        else if ((h & 3) == 0)
        {
            for (int y = 0; y < h; y += 4)
            {
                Vector128<byte> v = Load4x4(s, ss);
                a0 = SadAdd(a0, v, Load4x4(r0, rs));
                a1 = SadAdd(a1, v, Load4x4(r1, rs));
                a2 = SadAdd(a2, v, Load4x4(r2, rs));
                a3 = SadAdd(a3, v, Load4x4(r3, rs));
                s += 4 * ss;
                r0 += 4 * rs;
                r1 += 4 * rs;
                r2 += 4 * rs;
                r3 += 4 * rs;
            }
        }
        else
        {
            for (int y = 0; y < h; y += 2)
            {
                Vector128<byte> v = Load4x2(s, s + ss);
                a0 = SadAdd(a0, v, Load4x2(r0, r0 + rs));
                a1 = SadAdd(a1, v, Load4x2(r1, r1 + rs));
                a2 = SadAdd(a2, v, Load4x2(r2, r2 + rs));
                a3 = SadAdd(a3, v, Load4x2(r3, r3 + rs));
                s += 2 * ss;
                r0 += 2 * rs;
                r1 += 2 * rs;
                r2 += 2 * rs;
                r3 += 2 * rs;
            }
        }
        sads[0] = scale * SadTotal(a0);
        sads[1] = scale * SadTotal(a1);
        sads[2] = scale * SadTotal(a2);
        sads[3] = scale * SadTotal(a3);
    }

    // ---- the rtcd entries ----

    internal static uint vpx_sad64x64_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 64, 64) : vpx_sad64x64_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad64x64_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 64, 64) : vpx_sad64x64_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_64x64_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 64, 32) : vpx_sad_skip_64x64_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad64x64x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad64x64x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 64, 64, 1);
    }

    internal static void vpx_sad_skip_64x64x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_64x64x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 64, 32, 2);
    }

    internal static uint vpx_sad64x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 64, 32) : vpx_sad64x32_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad64x32_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 64, 32) : vpx_sad64x32_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_64x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 64, 16) : vpx_sad_skip_64x32_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad64x32x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad64x32x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 64, 32, 1);
    }

    internal static void vpx_sad_skip_64x32x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_64x32x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 64, 16, 2);
    }

    internal static uint vpx_sad32x64_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 32, 64) : vpx_sad32x64_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad32x64_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 32, 64) : vpx_sad32x64_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_32x64_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 32, 32) : vpx_sad_skip_32x64_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad32x64x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad32x64x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 32, 64, 1);
    }

    internal static void vpx_sad_skip_32x64x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_32x64x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 32, 32, 2);
    }

    internal static uint vpx_sad32x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 32, 32) : vpx_sad32x32_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad32x32_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 32, 32) : vpx_sad32x32_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_32x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 32, 16) : vpx_sad_skip_32x32_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad32x32x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad32x32x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 32, 32, 1);
    }

    internal static void vpx_sad_skip_32x32x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_32x32x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 32, 16, 2);
    }

    internal static uint vpx_sad32x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 32, 16) : vpx_sad32x16_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad32x16_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 32, 16) : vpx_sad32x16_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_32x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 32, 8) : vpx_sad_skip_32x16_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad32x16x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad32x16x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 32, 16, 1);
    }

    internal static void vpx_sad_skip_32x16x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_32x16x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 32, 8, 2);
    }

    internal static uint vpx_sad16x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 16, 32) : vpx_sad16x32_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad16x32_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 16, 32) : vpx_sad16x32_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_16x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 16, 16) : vpx_sad_skip_16x32_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad16x32x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad16x32x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 16, 32, 1);
    }

    internal static void vpx_sad_skip_16x32x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_16x32x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 16, 16, 2);
    }

    internal static uint vpx_sad16x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 16, 16) : vpx_sad16x16_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad16x16_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 16, 16) : vpx_sad16x16_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_16x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 16, 8) : vpx_sad_skip_16x16_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad16x16x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad16x16x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 16, 16, 1);
    }

    internal static void vpx_sad_skip_16x16x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_16x16x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 16, 8, 2);
    }

    internal static uint vpx_sad16x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 16, 8) : vpx_sad16x8_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad16x8_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 16, 8) : vpx_sad16x8_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_16x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 16, 4) : vpx_sad_skip_16x8_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad16x8x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad16x8x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 16, 8, 1);
    }

    internal static void vpx_sad_skip_16x8x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_16x8x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 16, 4, 2);
    }

    internal static uint vpx_sad8x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 8, 16) : vpx_sad8x16_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad8x16_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 8, 16) : vpx_sad8x16_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_8x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 8, 8) : vpx_sad_skip_8x16_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad8x16x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad8x16x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 8, 16, 1);
    }

    internal static void vpx_sad_skip_8x16x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_8x16x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 8, 8, 2);
    }

    internal static uint vpx_sad8x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 8, 8) : vpx_sad8x8_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad8x8_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 8, 8) : vpx_sad8x8_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_8x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 8, 4) : vpx_sad_skip_8x8_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad8x8x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad8x8x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 8, 8, 1);
    }

    internal static void vpx_sad_skip_8x8x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_8x8x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 8, 4, 2);
    }

    internal static uint vpx_sad8x4_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 8, 4) : vpx_sad8x4_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad8x4_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 8, 4) : vpx_sad8x4_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_8x4_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 8, 2) : vpx_sad_skip_8x4_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad8x4x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad8x4x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 8, 4, 1);
    }

    internal static void vpx_sad_skip_8x4x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_8x4x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 8, 2, 2);
    }

    internal static uint vpx_sad4x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 4, 8) : vpx_sad4x8_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad4x8_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 4, 8) : vpx_sad4x8_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_4x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 4, 4) : vpx_sad_skip_4x8_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad4x8x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad4x8x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 4, 8, 1);
    }

    internal static void vpx_sad_skip_4x8x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_4x8x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 4, 4, 2);
    }

    internal static uint vpx_sad4x4_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? Sad(src_ptr, src_stride, ref_ptr, ref_stride, 4, 4) : vpx_sad4x4_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static uint vpx_sad4x4_avg_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint8_t* second_pred) =>
        vpx_simd ? SadAvg(src_ptr, src_stride, ref_ptr, ref_stride, second_pred, 4, 4) : vpx_sad4x4_avg_c(src_ptr, src_stride, ref_ptr, ref_stride, second_pred);

    internal static uint vpx_sad_skip_4x4_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride) =>
        vpx_simd ? 2 * Sad(src_ptr, 2 * src_stride, ref_ptr, 2 * ref_stride, 4, 2) : vpx_sad_skip_4x4_c(src_ptr, src_stride, ref_ptr, ref_stride);

    internal static void vpx_sad4x4x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad4x4x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, src_stride, ref_array, ref_stride, sad_array, 4, 4, 1);
    }

    internal static void vpx_sad_skip_4x4x4d_simd(uint8_t* src_ptr, int src_stride, uint8_t** ref_array, int ref_stride, uint32_t* sad_array)
    {
        if (!vpx_simd)
        {
            vpx_sad_skip_4x4x4d_c(src_ptr, src_stride, ref_array, ref_stride, sad_array);
            return;
        }
        Sad4d(src_ptr, 2 * src_stride, ref_array, 2 * ref_stride, sad_array, 4, 2, 2);
    }
}
