//-----------------------------------------------------------------------------
// Filename: quantize_simd.cs
//
// Description: SIMD forms of the encoder's per-coefficient kernels:
// vp9/encoder/vp9_quantize.c's vp9_quantize_fp and vp9_quantize_fp_32x32,
// vpx_dsp/quantize.c's vpx_quantize_b and vpx_quantize_b_32x32,
// vp9/encoder/vp9_rdopt.c's vp9_block_error and vp9_block_error_fp, and
// vpx_dsp/subtract.c's vpx_subtract_block.
//
// Exactness: the quantisers work in raster order and take the end of block from
// the inverse scan (the largest scan position + 1 of a non-zero, as C's loop
// over the scan finds); vpx_quantize_b's trimming of trailing coefficients inside
// the zero bin only skips ones that quantise to zero anyway. The 16-bit lanes
// hold C's int intermediates given non-negative rounding and shift tables (as
// vp9_init_quantizer makes them); a call with negative ones runs the C kernel.
// The products C divides by 2 are made in 32-bit lanes. vp9_block_error
// squares in 16-bit lanes, exact while no difference or coefficient needs 17
// bits or is -32768; a block with one runs the C kernel.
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
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using static SIPSorcery.VP9.simd;

namespace SIPSorcery.VP9;

internal static unsafe class quantize_simd
{
    // ---- 16-bit helpers ----

    /// <summary>|c|, with |-32768| saturated to 32767.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> AbsSat(Vector128<short> c) =>
        Vector128.Min(Vector128.Abs(c).AsUInt16(), Vector128.Create((ushort)32767)).AsInt16();

    /// <summary>a + b clamped to 32767, for a and b that are not negative.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> AddSatPos(Vector128<short> a, Vector128<short> b) =>
        Vector128.Min(a.AsUInt16() + b.AsUInt16(), Vector128.Create((ushort)32767)).AsInt16();

    /// <summary>(a * b) >> 16, signed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> MulHi(Vector128<short> a, Vector128<short> b)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.MultiplyHigh(a, b);
        }
        return NarrowTrunc(Vector128.ShiftRightArithmetic(Vector128.WidenLower(a) * Vector128.WidenLower(b), 16),
            Vector128.ShiftRightArithmetic(Vector128.WidenUpper(a) * Vector128.WidenUpper(b), 16));
    }

    /// <summary>(a * b) >> 16, unsigned.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> MulHiU(Vector128<ushort> a, Vector128<ushort> b)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.MultiplyHigh(a, b);
        }
        return Vector128.Narrow(Vector128.ShiftRightLogical(Vector128.WidenLower(a) * Vector128.WidenLower(b), 16),
            Vector128.ShiftRightLogical(Vector128.WidenUpper(a) * Vector128.WidenUpper(b), 16));
    }

    /// <summary>The low 16 bits of (a * b) >> 15 for unsigned a and b.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> MulShr15U(Vector128<ushort> a, Vector128<ushort> b) =>
        Vector128.ShiftLeft(MulHiU(a, b), 1) | Vector128.ShiftRightLogical(a * b, 15);

    /// <summary>The low 16 bits of (a * b) >> 15 for signed a and b (the high half as signed).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> MulShr15(Vector128<short> a, Vector128<short> b) =>
        (Vector128.ShiftLeft(MulHi(a, b).AsUInt16(), 1) | Vector128.ShiftRightLogical((a * b).AsUInt16(), 15)).AsInt16();

    /// <summary>(short)(q * d / 2), C's int product and division (truncating), in 32-bit lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> MulHalf(Vector128<short> q, Vector128<short> d)
    {
        Vector128<int> lo = Vector128.WidenLower(q) * Vector128.WidenLower(d);
        Vector128<int> hi = Vector128.WidenUpper(q) * Vector128.WidenUpper(d);
        lo = Vector128.ShiftRightArithmetic(lo + Vector128.ShiftRightLogical(lo.AsUInt32(), 31).AsInt32(), 1);
        hi = Vector128.ShiftRightArithmetic(hi + Vector128.ShiftRightLogical(hi.AsUInt32(), 31).AsInt32(), 1);
        return NarrowTrunc(lo, hi);
    }

    /// <summary>The largest lane.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static short HMax(Vector128<short> v)
    {
        v = Vector128.Max(v, Vector128.Shuffle(v, Vector128.Create((short)4, 5, 6, 7, 0, 1, 2, 3)));
        v = Vector128.Max(v, Vector128.Shuffle(v, Vector128.Create((short)2, 3, 0, 1, 6, 7, 4, 5)));
        v = Vector128.Max(v, Vector128.Shuffle(v, Vector128.Create((short)1, 0, 3, 2, 5, 4, 7, 6)));
        return v.ToScalar();
    }

    /// <summary>A table's DC entry in lane 0 and its AC entry in the rest.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> DcAc(short dc, short ac) => Vector128.Create(ac).WithElement(0, dc);

    /// <summary>
    /// The scan position + 1 where tmp is not zero, else 0, folded into eob: the inverse scans
    /// hold the positions + 1 already (vp9_scan.c's iscan tables count from 1).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Eob(Vector128<short> eob, Vector128<short> tmp, int16_t* iscan) =>
        Vector128.Max(eob, Vector128.AndNot(Vector128.Load(iscan), Vector128.Equals(tmp, Vector128<short>.Zero)));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> ApplySign(Vector128<short> v, Vector128<short> sign) => (v ^ sign) - sign;

    // ---- the rtcd entries ----

    internal static void vp9_quantize_fp_simd(tran_low_t* coeff_ptr, intptr_t n_coeffs, macroblock_plane* mb_plane, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t* dequant_ptr, uint16_t* eob_ptr, ScanOrder* scan_order)
    {
        int16_t* round_ptr = mb_plane->round_fp;
        int16_t* quant_ptr = mb_plane->quant_fp;
        int n = (int)n_coeffs;
        if (!vpx_simd || n <= 0 || (n & 7) != 0 || round_ptr[0] < 0 || round_ptr[1] < 0)
        {
            vp9_quantize_fp_c(coeff_ptr, n_coeffs, mb_plane, qcoeff_ptr, dqcoeff_ptr, dequant_ptr, eob_ptr, scan_order);
            return;
        }
        int16_t* iscan = scan_order->iscan;
        Vector128<short> rnd = DcAc(round_ptr[0], round_ptr[1]);
        Vector128<short> qnt = DcAc(quant_ptr[0], quant_ptr[1]);
        Vector128<short> dqv = DcAc(dequant_ptr[0], dequant_ptr[1]);
        Vector128<short> eob = Vector128<short>.Zero;
        for (int i = 0; i < n; i += 8)
        {
            Vector128<short> c = Vector128.Load(coeff_ptr + i);
            Vector128<short> sign = Vector128.ShiftRightArithmetic(c, 15);
            Vector128<short> tmp = MulHi(AddSatPos(AbsSat(c), rnd), qnt);
            Vector128<short> q = ApplySign(tmp, sign);
            q.Store(qcoeff_ptr + i);
            (q * dqv).Store(dqcoeff_ptr + i);
            eob = Eob(eob, tmp, iscan + i);
            if (i == 0)
            {
                rnd = Vector128.Create(round_ptr[1]);
                qnt = Vector128.Create(quant_ptr[1]);
                dqv = Vector128.Create(dequant_ptr[1]);
            }
        }
        *eob_ptr = (uint16_t)HMax(eob);
    }

    internal static void vp9_quantize_fp_32x32_simd(tran_low_t* coeff_ptr, intptr_t n_coeffs, macroblock_plane* mb_plane, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t* dequant_ptr, uint16_t* eob_ptr, ScanOrder* scan_order)
    {
        int16_t* round_ptr = mb_plane->round_fp;
        int16_t* quant_ptr = mb_plane->quant_fp;
        int n = (int)n_coeffs;
        if (!vpx_simd || n <= 0 || (n & 7) != 0 || round_ptr[0] < 0 || round_ptr[1] < 0)
        {
            vp9_quantize_fp_32x32_c(coeff_ptr, n_coeffs, mb_plane, qcoeff_ptr, dqcoeff_ptr, dequant_ptr, eob_ptr, scan_order);
            return;
        }
        int16_t* iscan = scan_order->iscan;
        Vector128<short> rnd = DcAc((short)ROUND_POWER_OF_TWO(round_ptr[0], 1), (short)ROUND_POWER_OF_TWO(round_ptr[1], 1));
        Vector128<short> qnt = DcAc(quant_ptr[0], quant_ptr[1]);
        Vector128<short> dqv = DcAc(dequant_ptr[0], dequant_ptr[1]);
        Vector128<short> thr = DcAc((short)(dequant_ptr[0] >> 2), (short)(dequant_ptr[1] >> 2));
        Vector128<short> eob = Vector128<short>.Zero;
        for (int i = 0; i < n; i += 8)
        {
            Vector128<short> c = Vector128.Load(coeff_ptr + i);
            Vector128<short> sign = Vector128.ShiftRightArithmetic(c, 15);
            Vector128<short> abs = AbsSat(c);
            Vector128<short> keep = Vector128.GreaterThanOrEqual(abs, thr);
            Vector128<short> tmp = MulShr15(AddSatPos(abs, rnd), qnt) & keep;
            Vector128<short> q = ApplySign(tmp, sign);
            q.Store(qcoeff_ptr + i);
            MulHalf(q, dqv).Store(dqcoeff_ptr + i);
            eob = Eob(eob, tmp, iscan + i);
            if (i == 0)
            {
                rnd = Vector128.Create((short)ROUND_POWER_OF_TWO(round_ptr[1], 1));
                qnt = Vector128.Create(quant_ptr[1]);
                dqv = Vector128.Create(dequant_ptr[1]);
                thr = Vector128.Create((short)(dequant_ptr[1] >> 2));
            }
        }
        *eob_ptr = (uint16_t)HMax(eob);
    }

    internal static void vpx_quantize_b_simd(tran_low_t* coeff_ptr, intptr_t n_coeffs, macroblock_plane* mb_plane, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t* dequant_ptr, uint16_t* eob_ptr, ScanOrder* scan_order)
    {
        int16_t* zbin_ptr = mb_plane->zbin;
        int16_t* round_ptr = mb_plane->round;
        int16_t* quant_ptr = mb_plane->quant;
        int16_t* shift_ptr = mb_plane->quant_shift;
        int n = (int)n_coeffs;
        if (!vpx_simd || n <= 0 || (n & 7) != 0 || round_ptr[0] < 0 || round_ptr[1] < 0 || shift_ptr[0] < 0 || shift_ptr[1] < 0)
        {
            vpx_quantize_b_c(coeff_ptr, n_coeffs, mb_plane, qcoeff_ptr, dqcoeff_ptr, dequant_ptr, eob_ptr, scan_order);
            return;
        }
        QuantizeB(coeff_ptr, n, zbin_ptr[0], zbin_ptr[1], round_ptr[0], round_ptr[1], quant_ptr, shift_ptr, qcoeff_ptr, dqcoeff_ptr,
            dequant_ptr, eob_ptr, scan_order->iscan, false);
    }

    internal static void vpx_quantize_b_32x32_simd(tran_low_t* coeff_ptr, macroblock_plane* mb_plane, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t* dequant_ptr, uint16_t* eob_ptr, ScanOrder* scan_order)
    {
        int16_t* zbin_ptr = mb_plane->zbin;
        int16_t* round_ptr = mb_plane->round;
        int16_t* quant_ptr = mb_plane->quant;
        int16_t* shift_ptr = mb_plane->quant_shift;
        if (!vpx_simd || round_ptr[0] < 0 || round_ptr[1] < 0 || shift_ptr[0] < 0 || shift_ptr[1] < 0)
        {
            vpx_quantize_b_32x32_c(coeff_ptr, mb_plane, qcoeff_ptr, dqcoeff_ptr, dequant_ptr, eob_ptr, scan_order);
            return;
        }
        QuantizeB(coeff_ptr, 32 * 32, (short)ROUND_POWER_OF_TWO(zbin_ptr[0], 1), (short)ROUND_POWER_OF_TWO(zbin_ptr[1], 1),
            (short)ROUND_POWER_OF_TWO(round_ptr[0], 1), (short)ROUND_POWER_OF_TWO(round_ptr[1], 1), quant_ptr, shift_ptr,
            qcoeff_ptr, dqcoeff_ptr, dequant_ptr, eob_ptr, scan_order->iscan, true);
    }

    /// <summary>
    /// vpx_quantize_b and, with <paramref name="is32x32"/>, its 32x32 form (the zero bin and
    /// rounding already halved, the shift 15 rather than 16 and the dequantised value halved).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void QuantizeB(tran_low_t* coeff_ptr, int n, short zbin0, short zbin1, short round0, short round1, int16_t* quant_ptr,
        int16_t* shift_ptr, tran_low_t* qcoeff_ptr, tran_low_t* dqcoeff_ptr, int16_t* dequant_ptr, uint16_t* eob_ptr, int16_t* iscan, bool is32x32)
    {
        Vector128<short> zbin = DcAc(zbin0, zbin1);
        Vector128<short> rnd = DcAc(round0, round1);
        Vector128<short> qnt = DcAc(quant_ptr[0], quant_ptr[1]);
        Vector128<ushort> shf = DcAc(shift_ptr[0], shift_ptr[1]).AsUInt16();
        Vector128<short> dqv = DcAc(dequant_ptr[0], dequant_ptr[1]);
        Vector128<short> eob = Vector128<short>.Zero;
        for (int i = 0; i < n; i += 8)
        {
            Vector128<short> c = Vector128.Load(coeff_ptr + i);
            Vector128<short> sign = Vector128.ShiftRightArithmetic(c, 15);
            Vector128<short> abs = AbsSat(c);
            Vector128<short> keep = Vector128.GreaterThanOrEqual(abs, zbin);
            Vector128<short> tmp = AddSatPos(abs, rnd);
            // ((tmp * quant) >> 16) + tmp lies in 0..49150: unsigned 16 bits.
            Vector128<ushort> t1 = (MulHi(tmp, qnt) + tmp).AsUInt16();
            Vector128<short> t2 = (is32x32 ? MulShr15U(t1, shf) : MulHiU(t1, shf)).AsInt16() & keep;
            Vector128<short> q = ApplySign(t2, sign);
            q.Store(qcoeff_ptr + i);
            (is32x32 ? MulHalf(q, dqv) : q * dqv).Store(dqcoeff_ptr + i);
            eob = Eob(eob, t2, iscan + i);
            if (i == 0)
            {
                zbin = Vector128.Create(zbin1);
                rnd = Vector128.Create(round1);
                qnt = Vector128.Create(quant_ptr[1]);
                shf = Vector128.Create((ushort)shift_ptr[1]);
                dqv = Vector128.Create(dequant_ptr[1]);
            }
        }
        *eob_ptr = (uint16_t)HMax(eob);
    }

    // ---- block error ----

    /// <summary>a - b saturated to 16 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> SubSat(Vector128<short> a, Vector128<short> b)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.SubtractSaturate(a, b);
        }
        if (AdvSimd.IsSupported)
        {
            return AdvSimd.SubtractSaturate(a, b);
        }
        Vector128<int> lo = Vector128.WidenLower(a) - Vector128.WidenLower(b), hi = Vector128.WidenUpper(a) - Vector128.WidenUpper(b);
        Vector128<int> min = Vector128.Create(-32768), max = Vector128.Create(32767);
        return NarrowTrunc(Vector128.Min(Vector128.Max(lo, min), max), Vector128.Min(Vector128.Max(hi, min), max));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<long> Widen(Vector128<int> v) => Vector128.WidenLower(v) + Vector128.WidenUpper(v);

    /// <summary>
    /// The sums of squares of coeff - dqcoeff and of coeff, or false where a difference or a
    /// coefficient would not square exactly in 16-bit lanes (see the file header).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool BlockError(tran_low_t* coeff, tran_low_t* dqcoeff, int n, bool withSsz, out long error, out long sqcoeff)
    {
        Vector128<long> err = Vector128<long>.Zero, sq = Vector128<long>.Zero;
        Vector128<short> bad = Vector128<short>.Zero, min = Vector128.Create(short.MinValue);
        for (int i = 0; i < n; i += 8)
        {
            Vector128<short> c = Vector128.Load(coeff + i), d = Vector128.Load(dqcoeff + i);
            Vector128<short> diff = c - d;
            bad |= (diff ^ SubSat(c, d)) | Vector128.Equals(diff, min);
            err += Widen(MAdd(diff, diff));
            if (withSsz)
            {
                bad |= Vector128.Equals(c, min);
                sq += Widen(MAdd(c, c));
            }
        }
        error = Vector128.Sum(err);
        sqcoeff = Vector128.Sum(sq);
        return bad == Vector128<short>.Zero;
    }

    internal static int64_t vp9_block_error_simd(tran_low_t* coeff, tran_low_t* dqcoeff, intptr_t block_size, int64_t* ssz)
    {
        int n = (int)block_size;
        if (vpx_simd && n > 0 && (n & 7) == 0 && BlockError(coeff, dqcoeff, n, true, out long error, out long sqcoeff))
        {
            *ssz = sqcoeff;
            return error;
        }
        return vp9_block_error_c(coeff, dqcoeff, block_size, ssz);
    }

    internal static int64_t vp9_block_error_fp_simd(tran_low_t* coeff, tran_low_t* dqcoeff, int block_size)
    {
        if (vpx_simd && block_size > 0 && (block_size & 7) == 0 && BlockError(coeff, dqcoeff, block_size, false, out long error, out _))
        {
            return error;
        }
        return vp9_block_error_fp_c(coeff, dqcoeff, block_size);
    }

    // ---- subtract ----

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
