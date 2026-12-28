//-----------------------------------------------------------------------------
// Filename: vp8_idct_simd.cs
//
// Description: SIMD forms of vp8/common/idctllm.c, dequantize.c and
// idct_blk.c: the inverse DCT and Walsh-Hadamard transforms.
//
// Exactness: C keeps the first pass's output in 16 bits, as the lanes here do,
// but works out the second in 32. The inverse DCT's second pass fits 16 bits
// when no coefficient is past IDCT_LIMIT, which a real encoder's are not; the C
// kernel takes the rest. The Walsh-Hadamard's second pass is in 32-bit lanes.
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

internal static unsafe class vp8_idct_simd
{
    /// <summary>
    /// The largest coefficient the 16-bit inverse DCT takes: each pass can multiply by up to
    /// 2 + 1.3066 + 0.5412, and 3.848 * 3.848 * 2200 + 12 is under 32767.
    /// </summary>
    private const short IDCT_LIMIT = 2200;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool Fits(Vector128<short> a, Vector128<short> b) =>
        Vector128.LessThanOrEqualAll(Vector128.Max(a, b), Vector128.Create(IDCT_LIMIT)) &&
        Vector128.GreaterThanOrEqualAll(Vector128.Min(a, b), Vector128.Create((short)-IDCT_LIMIT));

    /// <summary>A pass of the inverse DCT down the columns.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Pass(ref Vector128<short> r0, ref Vector128<short> r1, ref Vector128<short> r2, ref Vector128<short> r3)
    {
        // sinpi8sqrt2, 35468, is past a signed 16 bits: x * 35468 >> 16 is (x * (35468 - 65536) >> 16) + x.
        Vector128<short> sin = Vector128.Create((short)(35468 - 65536)), cos = Vector128.Create((short)20091);
        Vector128<short> a = r0 + r2, b = r0 - r2;
        Vector128<short> c = MulHi(r1, sin) + r1 - (r3 + MulHi(r3, cos));
        Vector128<short> d = r1 + MulHi(r1, cos) + (MulHi(r3, sin) + r3);
        r0 = a + d;
        r3 = a - d;
        r1 = b + c;
        r2 = b - c;
    }

    /// <summary>
    /// The inverse DCT of two blocks, in the low and high halves of the rows, added to the 4 rows
    /// of 8 pixels at dst.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void IdctAdd2(Vector128<short> r0, Vector128<short> r1, Vector128<short> r2, Vector128<short> r3, uint8_t* dst, int stride)
    {
        Pass(ref r0, ref r1, ref r2, ref r3);
        Transpose4x4x2(ref r0, ref r1, ref r2, ref r3);
        r0 += Vector128.Create((short)4);
        Pass(ref r0, ref r1, ref r2, ref r3);
        Transpose4x4x2(ref r0, ref r1, ref r2, ref r3);
        uint8_t* d1 = dst + stride, d2 = d1 + stride, d3 = d2 + stride;
        Vector128<byte> a = PackUs(Vector128.ShiftRightArithmetic(r0, 3) + Lo16(Load8(dst)), Vector128.ShiftRightArithmetic(r1, 3) + Lo16(Load8(d1)));
        Vector128<byte> b = PackUs(Vector128.ShiftRightArithmetic(r2, 3) + Lo16(Load8(d2)), Vector128.ShiftRightArithmetic(r3, 3) + Lo16(Load8(d3)));
        Store8(dst, a);
        Store8Hi(d1, a);
        Store8(d2, b);
        Store8Hi(d3, b);
    }

    /// <summary>The inverse DCT of the block with rows 0 and 1 in a, 2 and 3 in b, added to pred.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void IdctAdd(Vector128<short> a, Vector128<short> b, uint8_t* pred, int pred_stride, uint8_t* dst, int dst_stride)
    {
        Vector128<short> r0 = a, r1 = HalfHigh(a, a), r2 = b, r3 = HalfHigh(b, b);
        Pass(ref r0, ref r1, ref r2, ref r3);
        Vector128<short> t0 = ZipLow(r0, r1), t1 = ZipLow(r2, r3);
        r0 = PairLow(t0, t1) + Vector128.Create(4, 4, 4, 4, 0, 0, 0, 0);
        r1 = HalfHigh(r0, r0);
        r2 = PairHigh(t0, t1);
        r3 = HalfHigh(r2, r2);
        Pass(ref r0, ref r1, ref r2, ref r3);
        t0 = ZipLow(r0, r1);
        t1 = ZipLow(r2, r3);
        AddRows(Vector128.ShiftRightArithmetic(PairLow(t0, t1), 3), Vector128.ShiftRightArithmetic(PairHigh(t0, t1), 3), pred, pred_stride, dst, dst_stride);
    }

    /// <summary>Adds rows 0 and 1 (a), 2 and 3 (b) of a 4x4 block to pred, clamped to bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddRows(Vector128<short> a, Vector128<short> b, uint8_t* pred, int pred_stride, uint8_t* dst, int dst_stride)
    {
        Vector128<byte> p = Load4x4(pred, pred_stride);
        Vector128<uint> o = PackUs(a + Lo16(p), b + Hi16(p)).AsUInt32();
        Unsafe.WriteUnaligned(dst, o.GetElement(0));
        Unsafe.WriteUnaligned(dst + dst_stride, o.GetElement(1));
        Unsafe.WriteUnaligned(dst + 2 * dst_stride, o.GetElement(2));
        Unsafe.WriteUnaligned(dst + 3 * dst_stride, o.GetElement(3));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DcAdd(short dc, uint8_t* pred, int pred_stride, uint8_t* dst, int dst_stride)
    {
        Vector128<short> v = Vector128.Create((short)((dc + 4) >> 3));
        AddRows(v, v, pred, pred_stride, dst, dst_stride);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void DequantIdctAdd(short* input, short* dq, uint8_t* dst, int stride)
    {
        Vector128<short> a = Vector128.Load(input) * Vector128.Load(dq), b = Vector128.Load(input + 8) * Vector128.Load(dq + 8);
        if (!Fits(a, b))
        {
            vp8_dequant_idct_add_c(input, dq, dst, stride);
            return;
        }
        IdctAdd(a, b, dst, stride, dst, stride);
        Vector128<short>.Zero.Store(input);
        Vector128<short>.Zero.Store(input + 8);
    }

    /// <summary>Two blocks side by side: 32 coefficients, 8 pixels across.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Blocks2(short* q, short* dq, uint8_t* dst, int stride, uint8_t* eobs)
    {
        if (eobs[0] > 1 && eobs[1] > 1)
        {
            Vector128<short> d0 = Vector128.Load(dq), d1 = Vector128.Load(dq + 8);
            Vector128<short> a0 = Vector128.Load(q) * d0, a1 = Vector128.Load(q + 8) * d1;
            Vector128<short> b0 = Vector128.Load(q + 16) * d0, b1 = Vector128.Load(q + 24) * d1;
            if (Fits(a0, a1) && Fits(b0, b1))
            {
                IdctAdd2(HalfLow(a0, b0), HalfHigh(a0, b0), HalfLow(a1, b1), HalfHigh(a1, b1), dst, stride);
                Vector128<short>.Zero.Store(q);
                Vector128<short>.Zero.Store(q + 8);
                Vector128<short>.Zero.Store(q + 16);
                Vector128<short>.Zero.Store(q + 24);
                return;
            }
        }
        for (int i = 0; i < 2; i++)
        {
            if (eobs[i] > 1)
            {
                DequantIdctAdd(q, dq, dst, stride);
            }
            else
            {
                DcAdd((short)(q[0] * dq[0]), dst, stride, dst, stride);
                *(int*)q = 0;
            }
            q += 16;
            dst += 4;
        }
    }

    // ---- the rtcd entries ----

    internal static void vp8_short_idct4x4llm_simd(short* input, uint8_t* pred_ptr, int pred_stride, uint8_t* dst_ptr, int dst_stride)
    {
        if (s_on)
        {
            Vector128<short> a = Vector128.Load(input), b = Vector128.Load(input + 8);
            if (Fits(a, b))
            {
                IdctAdd(a, b, pred_ptr, pred_stride, dst_ptr, dst_stride);
                return;
            }
        }
        vp8_short_idct4x4llm_c(input, pred_ptr, pred_stride, dst_ptr, dst_stride);
    }

    internal static void vp8_dc_only_idct_add_simd(short input_dc, uint8_t* pred_ptr, int pred_stride, uint8_t* dst_ptr, int dst_stride)
    {
        if (!s_on)
        {
            vp8_dc_only_idct_add_c(input_dc, pred_ptr, pred_stride, dst_ptr, dst_stride);
            return;
        }
        DcAdd(input_dc, pred_ptr, pred_stride, dst_ptr, dst_stride);
    }

    internal static void vp8_dequant_idct_add_simd(short* input, short* dq, uint8_t* dest, int stride)
    {
        if (!s_on)
        {
            vp8_dequant_idct_add_c(input, dq, dest, stride);
            return;
        }
        DequantIdctAdd(input, dq, dest, stride);
    }

    internal static void vp8_dequant_idct_add_y_block_simd(short* q, short* dq, uint8_t* dst, int stride, uint8_t* eobs)
    {
        if (!s_on)
        {
            vp8_dequant_idct_add_y_block_c(q, dq, dst, stride, eobs);
            return;
        }
        for (int i = 0; i < 4; i++)
        {
            Blocks2(q, dq, dst, stride, eobs);
            Blocks2(q + 32, dq, dst + 8, stride, eobs + 2);
            q += 64;
            eobs += 4;
            dst += 4 * stride;
        }
    }

    internal static void vp8_dequant_idct_add_uv_block_simd(short* q, short* dq, uint8_t* dst_u, uint8_t* dst_v, int stride, uint8_t* eobs)
    {
        if (!s_on)
        {
            vp8_dequant_idct_add_uv_block_c(q, dq, dst_u, dst_v, stride, eobs);
            return;
        }
        Blocks2(q, dq, dst_u, stride, eobs);
        Blocks2(q + 32, dq, dst_u + 4 * stride, stride, eobs + 2);
        Blocks2(q + 64, dq, dst_v, stride, eobs + 4);
        Blocks2(q + 96, dq, dst_v + 4 * stride, stride, eobs + 6);
    }

    internal static void vp8_dequantize_b_simd(BLOCKD* d, short* DQC)
    {
        if (!vpx_simd)
        {
            vp8_dequantize_b_c(d, DQC);
            return;
        }
        (Vector128.Load(d->qcoeff) * Vector128.Load(DQC)).Store(d->dqcoeff);
        (Vector128.Load(d->qcoeff + 8) * Vector128.Load(DQC + 8)).Store(d->dqcoeff + 8);
    }

    internal static void vp8_short_inv_walsh4x4_simd(short* input, short* mb_dqcoeff)
    {
        if (!s_on)
        {
            vp8_short_inv_walsh4x4_c(input, mb_dqcoeff);
            return;
        }
        Vector128<short> r0 = Vector128.Load(input), r2 = Vector128.Load(input + 8);
        Vector128<short> r1 = HalfHigh(r0, r0), r3 = HalfHigh(r2, r2);
        Vector128<short> a = r0 + r3, b = r1 + r2, c = r1 - r2, d = r0 - r3;
        Vector128<short> t0 = ZipLow(a + b, c + d), t1 = ZipLow(a - b, d - c);
        Vector128<short> p = PairLow(t0, t1), q = PairHigh(t0, t1);
        Vector128<int> i0 = Vector128.WidenLower(p), i1 = Vector128.WidenUpper(p), i2 = Vector128.WidenLower(q), i3 = Vector128.WidenUpper(q);
        Vector128<int> three = Vector128.Create(3);
        Vector128<int> a1 = i0 + i3 + three, b1 = i1 + i2, c1 = i1 - i2, d1 = i0 - i3 + three;
        short* o = stackalloc short[16];
        NarrowTrunc(Vector128.ShiftRightArithmetic(a1 + b1, 3), Vector128.ShiftRightArithmetic(d1 + c1, 3)).Store(o);
        NarrowTrunc(Vector128.ShiftRightArithmetic(a1 - b1, 3), Vector128.ShiftRightArithmetic(d1 - c1, 3)).Store(o + 8);
        // o has the columns one after the other.
        for (int r = 0; r < 4; r++)
        {
            mb_dqcoeff[0] = o[r];
            mb_dqcoeff[16] = o[4 + r];
            mb_dqcoeff[32] = o[8 + r];
            mb_dqcoeff[48] = o[12 + r];
            mb_dqcoeff += 64;
        }
    }
}
