//-----------------------------------------------------------------------------
// Filename: vp8_encode_simd.cs
//
// Description: SIMD forms of the encoder's own kernels: vp8/encoder/dct.c, the
// forward DCT and Walsh-Hadamard transforms, vp8_quantize.c's two quantisers,
// rdopt.c's block errors and vpx_dsp/subtract.c.
//
// Exactness: the forward DCT is exact for the residuals it is given, which are
// differences of bytes: its first pass's sums then stay within 16 bits, and its
// products are 32-bit. The Walsh-Hadamard's second pass is in 32-bit lanes. The
// quantisers are exact for the transforms' output, which stays within 32700 and
// never reaches -32768. The regular quantiser's zero run is a scalar loop, over
// the coefficients that pass its lowest threshold only.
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

using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using static SIPSorcery.VP8.simd;

namespace SIPSorcery.VP8;

internal static unsafe class vp8_encode_simd
{
    /// <summary>The pairs' products summed, + round, >> shift, back to 16 bits: 8 lanes of (a * x + b * y).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Rotate(Vector128<short> a, Vector128<short> b, short x, short y, int round, int shift)
    {
        Vector128<short> k = Vector128.Create(x, y, x, y, x, y, x, y);
        Vector128<int> r = Vector128.Create(round);
        return NarrowTrunc(Vector128.ShiftRightArithmetic(MAdd(ZipLow(a, b), k) + r, shift), Vector128.ShiftRightArithmetic(MAdd(ZipHigh(a, b), k) + r, shift));
    }

    /// <summary>The forward DCT of two blocks, in the low and high halves of the rows.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Fdct2(ref Vector128<short> r0, ref Vector128<short> r1, ref Vector128<short> r2, ref Vector128<short> r3)
    {
        Transpose4x4x2(ref r0, ref r1, ref r2, ref r3);
        Vector128<short> a = Vector128.ShiftLeft(r0 + r3, 3), b = Vector128.ShiftLeft(r1 + r2, 3);
        Vector128<short> c = Vector128.ShiftLeft(r1 - r2, 3), d = Vector128.ShiftLeft(r0 - r3, 3);
        r0 = a + b;
        r2 = a - b;
        r1 = Rotate(c, d, 2217, 5352, 14500, 12);
        r3 = Rotate(c, d, -5352, 2217, 7500, 12);
        Transpose4x4x2(ref r0, ref r1, ref r2, ref r3);
        Vector128<short> seven = Vector128.Create((short)7);
        a = r0 + r3 + seven;
        b = r1 + r2;
        c = r1 - r2;
        d = r0 - r3;
        r0 = Vector128.ShiftRightArithmetic(a + b, 4);
        r2 = Vector128.ShiftRightArithmetic(a - b, 4);
        // + 1 where d is not 0.
        r1 = Rotate(c, d, 2217, 5352, 12000, 16) + Vector128.Create((short)1) + Vector128.Equals(d, Vector128<short>.Zero);
        r3 = Rotate(c, d, -5352, 2217, 51000, 16);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Load4s(short* p) => Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(p)).AsInt16();

    internal static void vp8_short_fdct4x4_simd(short* input, short* output, int pitch)
    {
        if (!s_on)
        {
            vp8_short_fdct4x4_c(input, output, pitch);
            return;
        }
        int s = pitch / 2;
        Vector128<short> r0 = Load4s(input), r1 = Load4s(input + s), r2 = Load4s(input + 2 * s), r3 = Load4s(input + 3 * s);
        Fdct2(ref r0, ref r1, ref r2, ref r3);
        HalfLow(r0, r1).Store(output);
        HalfLow(r2, r3).Store(output + 8);
    }

    internal static void vp8_short_fdct8x4_simd(short* input, short* output, int pitch)
    {
        if (!s_on)
        {
            vp8_short_fdct8x4_c(input, output, pitch);
            return;
        }
        int s = pitch / 2;
        Vector128<short> r0 = Vector128.Load(input), r1 = Vector128.Load(input + s), r2 = Vector128.Load(input + 2 * s), r3 = Vector128.Load(input + 3 * s);
        Fdct2(ref r0, ref r1, ref r2, ref r3);
        HalfLow(r0, r1).Store(output);
        HalfLow(r2, r3).Store(output + 8);
        HalfHigh(r0, r1).Store(output + 16);
        HalfHigh(r2, r3).Store(output + 24);
    }

    internal static void vp8_short_walsh4x4_simd(short* input, short* output, int pitch)
    {
        if (!s_on)
        {
            vp8_short_walsh4x4_c(input, output, pitch);
            return;
        }
        int s = pitch / 2;
        Vector128<short> t0 = ZipLow(Load4s(input), Load4s(input + s)), t1 = ZipLow(Load4s(input + 2 * s), Load4s(input + 3 * s));
        Vector128<short> c01 = PairLow(t0, t1), c23 = PairHigh(t0, t1);
        // Lanes 0 to 3: ip[0] + ip[2] and ip[1] + ip[3] of each row; the differences beside them.
        Vector128<short> sum = Vector128.ShiftLeft(c01 + c23, 2), diff = Vector128.ShiftLeft(c01 - c23, 2);
        Vector128<short> a = sum, d = HalfHigh(sum, sum), b = diff, c = HalfHigh(diff, diff);
        Vector128<short> o0 = a + d + Vector128.Create((short)1) + Vector128.Equals(a, Vector128<short>.Zero);
        t0 = ZipLow(o0, b + c);
        t1 = ZipLow(b - c, a - d);
        Vector128<short> p = PairLow(t0, t1), q = PairHigh(t0, t1);
        Vector128<int> r0 = Vector128.WidenLower(p), r1 = Vector128.WidenUpper(p), r2 = Vector128.WidenLower(q), r3 = Vector128.WidenUpper(q);
        Vector128<int> a1 = r0 + r2, d1 = r1 + r3, c1 = r1 - r3, b1 = r0 - r2;
        NarrowTrunc(Round3(a1 + d1), Round3(b1 + c1)).Store(output);
        NarrowTrunc(Round3(b1 - c1), Round3(a1 - d1)).Store(output + 8);
    }

    /// <summary>(x + (x &lt; 0) + 3) >> 3.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> Round3(Vector128<int> x) =>
        Vector128.ShiftRightArithmetic(x - Vector128.ShiftRightArithmetic(x, 31) + Vector128.Create(3), 3);

    // ---- the quantisers ----

    /// <summary>A bit for each coefficient whose lane is all ones, in zigzag order from bit 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ZigzagBits(Vector128<short> lo, Vector128<short> hi)
    {
        Vector128<byte> m = Vector128.Narrow(lo, hi).AsByte();
        return Vector128.Shuffle(m, Vector128.Create((byte)0, 1, 4, 8, 5, 2, 3, 6, 9, 12, 13, 10, 7, 11, 14, 15)).ExtractMostSignificantBits();
    }

    /// <summary>x negated where sign is all ones.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Sign(Vector128<short> x, Vector128<short> sign) => (x ^ sign) - sign;

    internal static void vp8_fast_quantize_b_simd(BLOCK* b, BLOCKD* d)
    {
        if (!vpx_simd)
        {
            vp8_fast_quantize_b_c(b, d);
            return;
        }
        Vector128<short> z0 = Vector128.Load(b->coeff), z1 = Vector128.Load(b->coeff + 8);
        Vector128<short> s0 = Vector128.ShiftRightArithmetic(z0, 15), s1 = Vector128.ShiftRightArithmetic(z1, 15);
        Vector128<short> y0 = MulHi(Sign(z0, s0) + Vector128.Load(b->round), Vector128.Load(b->quant_fast));
        Vector128<short> y1 = MulHi(Sign(z1, s1) + Vector128.Load(b->round + 8), Vector128.Load(b->quant_fast + 8));
        uint zeros = ZigzagBits(Vector128.Equals(y0, Vector128<short>.Zero), Vector128.Equals(y1, Vector128<short>.Zero));
        y0 = Sign(y0, s0);
        y1 = Sign(y1, s1);
        y0.Store(d->qcoeff);
        y1.Store(d->qcoeff + 8);
        (y0 * Vector128.Load(d->dequant)).Store(d->dqcoeff);
        (y1 * Vector128.Load(d->dequant + 8)).Store(d->dqcoeff + 8);
        *d->eob = (byte)(32 - BitOperations.LeadingZeroCount(~zeros & 0xFFFF));
    }

    internal static void vp8_regular_quantize_b_simd(BLOCK* b, BLOCKD* d)
    {
        if (!vpx_simd)
        {
            vp8_regular_quantize_b_c(b, d);
            return;
        }
        short* q = d->qcoeff, dq = d->dqcoeff;
        Vector128<short>.Zero.Store(q);
        Vector128<short>.Zero.Store(q + 8);
        Vector128<short>.Zero.Store(dq);
        Vector128<short>.Zero.Store(dq + 8);

        // zrun_zbin_boost never falls below its first entry, 0, so anything under zbin + extra is out.
        Vector128<short> z0 = Vector128.Load(b->coeff), z1 = Vector128.Load(b->coeff + 8);
        Vector128<short> x0 = Sign(z0, Vector128.ShiftRightArithmetic(z0, 15)), x1 = Sign(z1, Vector128.ShiftRightArithmetic(z1, 15));
        Vector128<short> extra = Vector128.Create(b->zbin_extra);
        Vector128<short> zb0 = Vector128.Load(b->zbin) + extra, zb1 = Vector128.Load(b->zbin + 8) + extra;
        uint bits = ZigzagBits(Vector128.GreaterThanOrEqual(x0, zb0), Vector128.GreaterThanOrEqual(x1, zb1));
        if (bits == 0)
        {
            *d->eob = 0;
            return;
        }
        Quantize(b, d, x0, x1, zb0, zb1, bits);
    }

    private static void Quantize(BLOCK* b, BLOCKD* d, Vector128<short> x0, Vector128<short> x1, Vector128<short> zb0, Vector128<short> zb1, uint bits)
    {
        // How far each is past its threshold: what the zero run's boost has to be within.
        short* over = stackalloc short[32];
        short* y = over + 16;
        (x0 - zb0).Store(over);
        (x1 - zb1).Store(over + 8);
        x0 += Vector128.Load(b->round);
        x1 += Vector128.Load(b->round + 8);
        MulHi(MulHi(x0, Vector128.Load(b->quant)) + x0, Vector128.Load(b->quant_shift)).Store(y);
        MulHi(MulHi(x1, Vector128.Load(b->quant + 8)) + x1, Vector128.Load(b->quant_shift + 8)).Store(y + 8);

        short* boost = b->zrun_zbin_boost;
        int run = 0; // the first coefficient after the last one that did not quantise to 0
        do
        {
            int i = BitOperations.TrailingZeroCount(bits);
            bits &= bits - 1;
            int rc = vp8_default_zig_zag1d[i];
            if (over[rc] >= boost[i - run] && y[rc] != 0)
            {
                short v = b->coeff[rc] < 0 ? (short)-y[rc] : y[rc];
                d->qcoeff[rc] = v;
                d->dqcoeff[rc] = (short)(v * d->dequant[rc]);
                run = i + 1;
            }
        }
        while (bits != 0);
        *d->eob = (byte)run;
    }

    // ---- block errors ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<int> SquaredError(short* coeff, short* dqcoeff, Vector128<short> keep)
    {
        Vector128<short> a = (Vector128.Load(coeff) - Vector128.Load(dqcoeff)) & keep, b = Vector128.Load(coeff + 8) - Vector128.Load(dqcoeff + 8);
        return MAdd(a, a) + MAdd(b, b);
    }

    internal static int vp8_block_error_simd(short* coeff, short* dqcoeff)
    {
        if (!vpx_simd)
        {
            return vp8_block_error_c(coeff, dqcoeff);
        }
        return Vector128.Sum(SquaredError(coeff, dqcoeff, Vector128<short>.AllBitsSet));
    }

    internal static int vp8_mbblock_error_simd(MACROBLOCK* mb, int dc)
    {
        if (!vpx_simd || (uint)dc > 1)
        {
            return vp8_mbblock_error_c(mb, dc);
        }
        // dc 1 leaves out the first coefficient of each block.
        Vector128<short> keep = Vector128<short>.AllBitsSet.WithElement(0, (short)(dc - 1));
        Vector128<int> sum = Vector128<int>.Zero;
        for (int i = 0; i < 16; i++)
        {
            sum += SquaredError(mb->block[i].coeff, mb->e_mbd.block[i].dqcoeff, keep);
        }
        return Vector128.Sum(sum);
    }

    internal static int vp8_mbuverror_simd(MACROBLOCK* mb)
    {
        if (!vpx_simd)
        {
            return vp8_mbuverror_c(mb);
        }
        Vector128<int> sum = Vector128<int>.Zero;
        for (int i = 16; i < 24; i++)
        {
            sum += SquaredError(mb->block[i].coeff, mb->e_mbd.block[i].dqcoeff, Vector128<short>.AllBitsSet);
        }
        return Vector128.Sum(sum);
    }

    internal static void vpx_subtract_block_simd(int rows, int cols, int16_t* diff_ptr, ptrdiff_t diff_stride, uint8_t* src_ptr, ptrdiff_t src_stride, uint8_t* pred_ptr, ptrdiff_t pred_stride)
    {
        if (!vpx_simd || !(cols == 4 || cols == 8 || (cols > 0 && (cols & 15) == 0)))
        {
            vpx_subtract_block_c(rows, cols, diff_ptr, diff_stride, src_ptr, src_stride, pred_ptr, pred_stride);
            return;
        }
        for (int r = 0; r < rows; r++)
        {
            if (cols == 4)
            {
                Unsafe.WriteUnaligned(diff_ptr, (Lo16(Load4(src_ptr)) - Lo16(Load4(pred_ptr))).AsUInt64().ToScalar());
            }
            else if (cols == 8)
            {
                (Lo16(Load8(src_ptr)) - Lo16(Load8(pred_ptr))).Store(diff_ptr);
            }
            else
            {
                for (int c = 0; c < cols; c += 16)
                {
                    Vector128<byte> s = Load16(src_ptr + c), p = Load16(pred_ptr + c);
                    (Lo16(s) - Lo16(p)).Store(diff_ptr + c);
                    (Hi16(s) - Hi16(p)).Store(diff_ptr + c + 8);
                }
            }
            diff_ptr += diff_stride;
            pred_ptr += pred_stride;
            src_ptr += src_stride;
        }
    }
}
