//-----------------------------------------------------------------------------
// Filename: vpx_variance_simd.cs
//
// Description: SIMD forms of vpx_dsp/variance.c: the variances, sub-pixel
// variances (with and without a second prediction averaged in), MSEs and
// get_var sums of every block size, vpx_get4x4sse_cs, vpx_get_mb_ss and
// vpx_comp_avg_pred.
//
// Exactness: the differences of bytes are summed and squared in 32-bit lanes.
// The sub-pixel forms make C's two bilinear passes in 16-bit lanes, row by row
// rather than through C's blocks: each pass is (a * f0 + b * f1 + 64) >> 7 with
// a and b at most 255 and f0 + f1 = 128, so at most 32704, and the second
// pass's results are the bytes C stores.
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

internal static unsafe class vpx_variance_simd
{
    // variance.c's bilinear_filters: the 2 taps for each eighth pixel offset.
    private static readonly byte* s_bilinear = Tab.Make<byte, byte>(128, 0, 112, 16, 96, 32, 80, 48, 64, 64, 48, 80, 32, 96, 16, 112);

    /// <summary>C's variance(): the sum and the sum of squares of src - ref.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Var(uint8_t* s, int ss, uint8_t* r, int rs, int w, int h, out uint sse, out int sum)
    {
        if (w >= 16 && Avx2.IsSupported)
        {
            Vector256<int> sum8 = Vector256<int>.Zero, sse8 = Vector256<int>.Zero;
            Vector256<short> one = Vector256.Create((short)1);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 16)
                {
                    Vector256<short> d = Avx2.ConvertToVector256Int16(s + x) - Avx2.ConvertToVector256Int16(r + x);
                    sum8 = Avx2.Add(sum8, Avx2.MultiplyAddAdjacent(d, one));
                    sse8 = Avx2.Add(sse8, Avx2.MultiplyAddAdjacent(d, d));
                }
                s += ss;
                r += rs;
            }
            sum = Vector256.Sum(sum8);
            sse = (uint)Vector256.Sum(sse8);
            return;
        }
        Vector128<int> vsum = Vector128<int>.Zero, vsse = Vector128<int>.Zero;
        if (w >= 16)
        {
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x += 16)
                {
                    Vector128<byte> a = Load16(s + x), b = Load16(r + x);
                    SumSse(ref vsum, ref vsse, Lo16(a) - Lo16(b));
                    SumSse(ref vsum, ref vsse, Hi16(a) - Hi16(b));
                }
                s += ss;
                r += rs;
            }
        }
        else if (w == 8)
        {
            for (int y = 0; y < h; y++)
            {
                SumSse(ref vsum, ref vsse, Lo16(Load8(s)) - Lo16(Load8(r)));
                s += ss;
                r += rs;
            }
        }
        else
        {
            for (int y = 0; y < h; y += 2)
            {
                SumSse(ref vsum, ref vsse, Lo16(Load4x2(s, s + ss)) - Lo16(Load4x2(r, r + rs)));
                s += 2 * ss;
                r += 2 * rs;
            }
        }
        sum = Vector128.Sum(vsum);
        sse = (uint)Vector128.Sum(vsse);
    }

    /// <summary>One bilinear pass in 16-bit lanes: (a * f0 + b * f1 + 64) >> 7.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Bil(Vector128<short> a, Vector128<short> b, Vector128<short> f0, Vector128<short> f1) =>
        Vector128.ShiftRightLogical((a * f0 + b * f1 + Vector128.Create((short)64)).AsUInt16(), FILTER_BITS).AsInt16();

    /// <summary>
    /// The sub-pixel variances: C filters h + 1 rows horizontally into 16 bits, those vertically
    /// into bytes, averages in the second prediction (packed, w wide) if there is one, and takes
    /// the variance against ref.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint SubPixVar(uint8_t* src, int ss, int xo, int yo, uint8_t* r, int rs, uint* sse, uint8_t* second, int w, int h)
    {
        Vector128<short> h0 = Vector128.Create((short)s_bilinear[2 * xo]), h1 = Vector128.Create((short)s_bilinear[2 * xo + 1]);
        Vector128<short> v0 = Vector128.Create((short)s_bilinear[2 * yo]), v1 = Vector128.Create((short)s_bilinear[2 * yo + 1]);
        Vector128<int> vsum = Vector128<int>.Zero, vsse = Vector128<int>.Zero;
        if (w >= 16)
        {
            for (int x = 0; x < w; x += 16)
            {
                uint8_t* s = src + x;
                Vector128<byte> a = Load16(s), b = Load16(s + 1);
                Vector128<short> plo = Bil(Lo16(a), Lo16(b), h0, h1), phi = Bil(Hi16(a), Hi16(b), h0, h1);
                uint8_t* rr = r + x;
                uint8_t* sp = second + x;
                for (int y = 0; y < h; y++)
                {
                    s += ss;
                    a = Load16(s);
                    b = Load16(s + 1);
                    Vector128<short> nlo = Bil(Lo16(a), Lo16(b), h0, h1), nhi = Bil(Hi16(a), Hi16(b), h0, h1);
                    Vector128<short> qlo = Bil(plo, nlo, v0, v1), qhi = Bil(phi, nhi, v0, v1);
                    if (second != null)
                    {
                        Vector128<byte> q = Avg(PackUs(qlo, qhi), Load16(sp));
                        qlo = Lo16(q);
                        qhi = Hi16(q);
                        sp += w;
                    }
                    Vector128<byte> t = Load16(rr);
                    SumSse(ref vsum, ref vsse, qlo - Lo16(t));
                    SumSse(ref vsum, ref vsse, qhi - Hi16(t));
                    rr += rs;
                    plo = nlo;
                    phi = nhi;
                }
            }
        }
        else
        {
            // 8 or 4 wide: the low 8 lanes (for 4 wide, the top 4 are zero throughout).
            uint8_t* s = src;
            Vector128<short> p = w == 8 ? Bil(Lo16(Load8(s)), Lo16(Load8(s + 1)), h0, h1) : Bil(Lo16(Load4(s)), Lo16(Load4(s + 1)), h0, h1);
            for (int y = 0; y < h; y++)
            {
                s += ss;
                Vector128<short> n = w == 8 ? Bil(Lo16(Load8(s)), Lo16(Load8(s + 1)), h0, h1) : Bil(Lo16(Load4(s)), Lo16(Load4(s + 1)), h0, h1);
                Vector128<short> q = Bil(p, n, v0, v1);
                if (second != null)
                {
                    q = Lo16(Avg(PackUs(q, Vector128<short>.Zero), w == 8 ? Load8(second) : Load4(second)));
                    second += w;
                }
                Vector128<short> t = w == 8 ? Lo16(Load8(r)) : Lo16(Load4(r));
                SumSse(ref vsum, ref vsse, q - t);
                r += rs;
                p = n;
            }
        }
        int sum = Vector128.Sum(vsum);
        uint e = (uint)Vector128.Sum(vsse);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (w * h));
    }

    // ---- the rtcd entries ----

    internal static uint32_t vpx_get4x4sse_cs_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride)
    {
        if (!vpx_simd)
        {
            return vpx_get4x4sse_cs_c(src_ptr, src_stride, ref_ptr, ref_stride);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 4, 4, out uint e, out _);
        return e;
    }

    internal static uint32_t vpx_get_mb_ss_simd(int16_t* src_ptr)
    {
        if (!vpx_simd)
        {
            return vpx_get_mb_ss_c(src_ptr);
        }
        // Each pair's sum of squares in a 32-bit lane: C's unsigned sum wraps the same way.
        Vector128<int> acc = Vector128<int>.Zero;
        for (int i = 0; i < 256; i += 8)
        {
            Vector128<short> v = Vector128.Load(src_ptr + i);
            acc += MAdd(v, v);
        }
        return (uint)Vector128.Sum(acc);
    }

    internal static void vpx_comp_avg_pred_simd(uint8_t* comp_pred, uint8_t* pred, int width, int height, uint8_t* @ref, int ref_stride)
    {
        if (!vpx_simd || !(width == 4 || width == 8 || (width > 0 && (width & 15) == 0)))
        {
            vpx_comp_avg_pred_c(comp_pred, pred, width, height, @ref, ref_stride);
            return;
        }
        for (int i = 0; i < height; ++i)
        {
            if (width == 4)
            {
                Store4(comp_pred, Avg(Load4(pred), Load4(@ref)));
            }
            else if (width == 8)
            {
                Store8(comp_pred, Avg(Load8(pred), Load8(@ref)));
            }
            else
            {
                for (int j = 0; j < width; j += 16)
                {
                    Store16(comp_pred + j, Avg(Load16(pred + j), Load16(@ref + j)));
                }
            }
            comp_pred += width;
            pred += width;
            @ref += ref_stride;
        }
    }

    internal static uint32_t vpx_variance64x64_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance64x64_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 64, 64, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (64 * 64));
    }

    internal static uint32_t vpx_sub_pixel_variance64x64_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 64, 64)
            : vpx_sub_pixel_variance64x64_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance64x64_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 64, 64)
            : vpx_sub_pixel_avg_variance64x64_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance64x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance64x32_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 64, 32, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (64 * 32));
    }

    internal static uint32_t vpx_sub_pixel_variance64x32_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 64, 32)
            : vpx_sub_pixel_variance64x32_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance64x32_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 64, 32)
            : vpx_sub_pixel_avg_variance64x32_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance32x64_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance32x64_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 32, 64, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (32 * 64));
    }

    internal static uint32_t vpx_sub_pixel_variance32x64_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 32, 64)
            : vpx_sub_pixel_variance32x64_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance32x64_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 32, 64)
            : vpx_sub_pixel_avg_variance32x64_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance32x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance32x32_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 32, 32, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (32 * 32));
    }

    internal static uint32_t vpx_sub_pixel_variance32x32_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 32, 32)
            : vpx_sub_pixel_variance32x32_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance32x32_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 32, 32)
            : vpx_sub_pixel_avg_variance32x32_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance32x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance32x16_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 32, 16, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (32 * 16));
    }

    internal static uint32_t vpx_sub_pixel_variance32x16_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 32, 16)
            : vpx_sub_pixel_variance32x16_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance32x16_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 32, 16)
            : vpx_sub_pixel_avg_variance32x16_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance16x32_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance16x32_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 16, 32, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (16 * 32));
    }

    internal static uint32_t vpx_sub_pixel_variance16x32_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 16, 32)
            : vpx_sub_pixel_variance16x32_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance16x32_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 16, 32)
            : vpx_sub_pixel_avg_variance16x32_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance16x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance16x16_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 16, 16, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (16 * 16));
    }

    internal static uint32_t vpx_sub_pixel_variance16x16_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 16, 16)
            : vpx_sub_pixel_variance16x16_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance16x16_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 16, 16)
            : vpx_sub_pixel_avg_variance16x16_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance16x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance16x8_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 16, 8, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (16 * 8));
    }

    internal static uint32_t vpx_sub_pixel_variance16x8_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 16, 8)
            : vpx_sub_pixel_variance16x8_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance16x8_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 16, 8)
            : vpx_sub_pixel_avg_variance16x8_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance8x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance8x16_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 8, 16, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (8 * 16));
    }

    internal static uint32_t vpx_sub_pixel_variance8x16_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 8, 16)
            : vpx_sub_pixel_variance8x16_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance8x16_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 8, 16)
            : vpx_sub_pixel_avg_variance8x16_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance8x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance8x8_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 8, 8, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (8 * 8));
    }

    internal static uint32_t vpx_sub_pixel_variance8x8_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 8, 8)
            : vpx_sub_pixel_variance8x8_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance8x8_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 8, 8)
            : vpx_sub_pixel_avg_variance8x8_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance8x4_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance8x4_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 8, 4, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (8 * 4));
    }

    internal static uint32_t vpx_sub_pixel_variance8x4_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 8, 4)
            : vpx_sub_pixel_variance8x4_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance8x4_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 8, 4)
            : vpx_sub_pixel_avg_variance8x4_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance4x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance4x8_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 4, 8, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (4 * 8));
    }

    internal static uint32_t vpx_sub_pixel_variance4x8_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 4, 8)
            : vpx_sub_pixel_variance4x8_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance4x8_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 4, 8)
            : vpx_sub_pixel_avg_variance4x8_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_variance4x4_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_variance4x4_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 4, 4, out uint e, out int sum);
        *sse = e;
        return e - (uint32_t)(((int64_t)sum * sum) / (4 * 4));
    }

    internal static uint32_t vpx_sub_pixel_variance4x4_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, null, 4, 4)
            : vpx_sub_pixel_variance4x4_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse);

    internal static uint32_t vpx_sub_pixel_avg_variance4x4_simd(uint8_t* src_ptr, int src_stride, int x_offset, int y_offset, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, uint8_t* second_pred) =>
        vpx_simd ? SubPixVar(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred, 4, 4)
            : vpx_sub_pixel_avg_variance4x4_c(src_ptr, src_stride, x_offset, y_offset, ref_ptr, ref_stride, sse, second_pred);

    internal static uint32_t vpx_mse16x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_mse16x16_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 16, 16, out uint e, out _);
        *sse = e;
        return e;
    }

    internal static uint32_t vpx_mse16x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_mse16x8_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 16, 8, out uint e, out _);
        *sse = e;
        return e;
    }

    internal static uint32_t vpx_mse8x16_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_mse8x16_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 8, 16, out uint e, out _);
        *sse = e;
        return e;
    }

    internal static uint32_t vpx_mse8x8_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse)
    {
        if (!vpx_simd)
        {
            return vpx_mse8x8_c(src_ptr, src_stride, ref_ptr, ref_stride, sse);
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 8, 8, out uint e, out _);
        *sse = e;
        return e;
    }

    internal static void vpx_get16x16var_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, int* sum)
    {
        if (!vpx_simd)
        {
            vpx_get16x16var_c(src_ptr, src_stride, ref_ptr, ref_stride, sse, sum);
            return;
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 16, 16, out uint e, out int s);
        *sse = e;
        *sum = s;
    }

    internal static void vpx_get8x8var_simd(uint8_t* src_ptr, int src_stride, uint8_t* ref_ptr, int ref_stride, uint32_t* sse, int* sum)
    {
        if (!vpx_simd)
        {
            vpx_get8x8var_c(src_ptr, src_stride, ref_ptr, ref_stride, sse, sum);
            return;
        }
        Var(src_ptr, src_stride, ref_ptr, ref_stride, 8, 8, out uint e, out int s);
        *sse = e;
        *sum = s;
    }
}
