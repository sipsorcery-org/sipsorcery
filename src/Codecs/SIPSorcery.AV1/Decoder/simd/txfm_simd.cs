//-----------------------------------------------------------------------------
// Filename: txfm_simd.cs
//
// Description: A SIMD form of the inverse transforms (av1_inv_txfm_add, 8-bit): the
// one dimensional ones of txfm1d_simd.cs over the rows and columns of a block.
//
// Exactness: these are the C's transforms with 16 bits in place of 32, so they
// are used only where no value can need more, by the size of the coefficients
// (LIMIT); real video's nearly always fit. The rest, and lossless blocks, run
// the C. Coefficients past eob are zero, which says how many rows and columns
// need be looked at, and which form of a DCT will do.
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
using static SIPSorcery.AV1.simd;

namespace SIPSorcery.AV1;

internal static unsafe class txfm_simd
{
    // The largest sum of the sizes of a block's coefficients the 16-bit transforms take. Any
    // value inside a DCT or ADST is at most the sum of its inputs' sizes times the square root of
    // 2 (a butterfly's sum, before the rotation that divides it by that), and so, through both
    // passes, at most that of the block's. An identity multiplies by up to 4, twice, less the
    // shifts between.
    private const int LIMIT = 22500, IDENTITY_LIMIT = 8000;

    // ---- helpers ----

    /// <summary>(a * b + (1 &lt;&lt; 14)) >> 15.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> MulRound(Vector128<short> a, Vector128<short> b)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.MultiplyHighRoundScale(a, b);
        }
        if (AdvSimd.IsSupported)
        {
            return AdvSimd.MultiplyRoundedDoublingSaturateHigh(a, b);
        }
        Vector128<int> r = Vector128.Create(1 << 14);
        return Vector128.Narrow(Vector128.ShiftRightArithmetic(Vector128.WidenLower(a) * Vector128.WidenLower(b) + r, 15),
            Vector128.ShiftRightArithmetic(Vector128.WidenUpper(a) * Vector128.WidenUpper(b) + r, 15));
    }

    /// <summary>How many inputs the transform Transform picks reads: at least used.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Used(int kind, int n, int used)
    {
        if (kind != DCT_1D)
        {
            return n;
        }
        return n == 4 ? 4 : n <= 16 && used <= 4 ? 4 : used <= 8 ? 8 : used <= 16 ? 16 : 32;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> LoadCoef128(int32_t* p, int rows) =>
        PackS(Vector128.Load(p), rows == 4 ? Vector128<int>.Zero : Vector128.Load(p + 4));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> LoadCoef256(int32_t* p, int rows) =>
        Avx2.Permute4x64(Avx2.PackSignedSaturate(Vector256.Load(p), Vector256.Load(p + 8)).AsInt64(), 0xD8).AsInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store128(int16_t* p, int stride, Vector128<short> v, Vector128<short> round, int shift) =>
        Vector128.ShiftRightArithmetic(v + round, shift).Store(p);

    /// <summary>The low half to a row, the high half to the row 8 below.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Store256(int16_t* p, int stride, Vector256<short> v, Vector256<short> round, int shift)
    {
        v = Avx2.ShiftRightArithmetic(v + round, Vector128.CreateScalar((short)shift));
        v.GetLower().Store(p);
        v.GetUpper().Store(p + 8 * stride);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Add128(uint8_t* d, Vector128<short> v, int w)
    {
        if (w == 4)
        {
            Store4(d, PackUs(Lo16(Load4(d)) + v, v));
        }
        else
        {
            Vector128<short> s = Lo16(Load8(d)) + v;
            Store8(d, PackUs(s, s));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Add256(uint8_t* d, Vector256<short> v, int w)
    {
        Vector256<short> s = Avx2.ConvertToVector256Int16(Load16(d)) + v;
        PackUs(s.GetLower(), s.GetUpper()).Store(d);
    }

    // ---- Vector128 ----

    /// <summary>ROUND(a * w, 12) for a weight below 4096: the C's half_btf with one input zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> Mul(Vector128<short> a, short w) => MulRound(a, Vector128.Create((short)(8 * w)));

    /// <summary>ROUND(a * w0 + b * w1, 12) of a and b, given interleaved: half_btf.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> Turn(Vector128<short> lo, Vector128<short> hi, short w0, short w1)
    {
        Vector128<short> w = Vector128.Create((ushort)w0 | w1 << 16).AsInt16();
        Vector128<int> round = Vector128.Create(2048);
        return PackS(Vector128.ShiftRightArithmetic(MAdd(lo, w) + round, 12), Vector128.ShiftRightArithmetic(MAdd(hi, w) + round, 12));
    }

    /// <summary>The C's av1_iadst4, whose four outputs are each a sum of the four inputs weighted.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Adst4(Vector128<short>* i, Vector128<short>* o)
    {
        const short S1 = 1321, S2 = 2482, S3 = 3344, S4 = 3803;
        Vector128<short> l0 = ZipLow(i[0], i[1]), h0 = ZipHigh(i[0], i[1]), l1 = ZipLow(i[2], i[3]), h1 = ZipHigh(i[2], i[3]);
        o[0] = Turn(l0, h0, l1, h1, S1, S3, S4, S2);
        o[1] = Turn(l0, h0, l1, h1, S2, S3, -S1, -S4);
        o[2] = Turn(l0, h0, l1, h1, S3, 0, -S3, S3);
        o[3] = Turn(l0, h0, l1, h1, S4, -S3, S2, -S1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Turn(Vector128<short> l0, Vector128<short> h0, Vector128<short> l1, Vector128<short> h1, short w0, short w1, short w2, short w3)
    {
        Vector128<short> a = Vector128.Create((ushort)w0 | w1 << 16).AsInt16(), b = Vector128.Create((ushort)w2 | w3 << 16).AsInt16();
        Vector128<int> round = Vector128.Create(2048);
        return PackS(Vector128.ShiftRightArithmetic(MAdd(l0, a) + MAdd(l1, b) + round, 12), Vector128.ShiftRightArithmetic(MAdd(h0, a) + MAdd(h1, b) + round, 12));
    }

    /// <summary>A one dimensional transform of n inputs, those from used on being zero (and set, up to Used's answer).</summary>
    private static void Transform(int kind, int n, int used, Vector128<short>* i, Vector128<short>* o)
    {
        if (kind == DCT_1D)
        {
            switch (n)
            {
                case 4: txfm1d_simd128.Dct4(i, o); break;
                case 8: if (used <= 4) txfm1d_simd128.Dct8_4(i, o); else txfm1d_simd128.Dct8(i, o); break;
                case 16: if (used <= 4) txfm1d_simd128.Dct16_4(i, o); else if (used <= 8) txfm1d_simd128.Dct16_8(i, o); else txfm1d_simd128.Dct16(i, o); break;
                case 32: if (used <= 8) txfm1d_simd128.Dct32_8(i, o); else if (used <= 16) txfm1d_simd128.Dct32_16(i, o); else txfm1d_simd128.Dct32(i, o); break;
                default: if (used <= 8) txfm1d_simd128.Dct64_8(i, o); else if (used <= 16) txfm1d_simd128.Dct64_16(i, o); else txfm1d_simd128.Dct64_32(i, o); break;
            }
        }
        else if (kind != IDTX_1D)
        {
            switch (n)
            {
                case 4: Adst4(i, o); break;
                case 8: txfm1d_simd128.Adst8(i, o); break;
                default: txfm1d_simd128.Adst16(i, o); break;
            }
        }
        else
        {
            // NewSqrt2, 5793, is 4096 + 1697.
            for (int k = 0; k < n; k++)
            {
                Vector128<short> a = i[k];
                o[k] = n == 4 ? a + Mul(a, 1697) : n == 8 ? a + a : n == 16 ? a + a + Mul(a, 3394) : Vector128.ShiftLeft(a, 2);
            }
        }
    }

    /// <summary>The rows, 8 at a time, to buf turned back into rows.</summary>
    private static void Rows128(int32_t* coef, int coef_rows, int rows, int cols, int w, int kind, bool rect, int shift, bool flip, int16_t* buf, int stride)
    {
        Vector128<short>* i = stackalloc Vector128<short>[64];
        Vector128<short>* o = stackalloc Vector128<short>[64];
        int used = Used(kind, w, cols);
        Vector128<short> round = Vector128.Create((short)(shift == 0 ? 0 : 1 << (shift - 1)));
        for (int c = cols; c < used; c++)
        {
            i[c] = Vector128<short>.Zero;
        }
        for (int c = w; c < 8; c++)
        {
            o[c] = Vector128<short>.Zero;
        }
        for (int r = 0; r < rows; r += 8)
        {
            for (int c = 0; c < cols; c++)
            {
                Vector128<short> v = LoadCoef128(coef + c * coef_rows + r, coef_rows);
                i[c] = rect ? Mul(v, NewInvSqrt2) : v;
            }
            Transform(kind, w, cols, i, o);
            if (flip)
            {
                for (int c = 0; c < w / 2; c++)
                {
                    (o[c], o[w - 1 - c]) = (o[w - 1 - c], o[c]);
                }
            }
            for (int c = 0; c < w; c += 8)
            {
                Vector128<short> a0 = o[c], a1 = o[c + 1], a2 = o[c + 2], a3 = o[c + 3], a4 = o[c + 4], a5 = o[c + 5], a6 = o[c + 6], a7 = o[c + 7];
                Transpose8x8(ref a0, ref a1, ref a2, ref a3, ref a4, ref a5, ref a6, ref a7);
                int16_t* b = buf + r * stride + c;
                Store128(b, stride, a0, round, shift);
                Store128(b + stride, stride, a1, round, shift);
                Store128(b + 2 * stride, stride, a2, round, shift);
                Store128(b + 3 * stride, stride, a3, round, shift);
                Store128(b + 4 * stride, stride, a4, round, shift);
                Store128(b + 5 * stride, stride, a5, round, shift);
                Store128(b + 6 * stride, stride, a6, round, shift);
                Store128(b + 7 * stride, stride, a7, round, shift);
            }
        }
    }

    /// <summary>The columns, 8 at a time, added to the picture.</summary>
    private static void Columns128(int16_t* buf, int stride, int rows, int w, int h, int kind, bool flip, uint8_t* dst, nint dst_stride)
    {
        Vector128<short>* i = stackalloc Vector128<short>[64];
        Vector128<short>* o = stackalloc Vector128<short>[64];
        int used = Used(kind, h, rows);
        Vector128<short> round = Vector128.Create((short)8);
        for (int r = rows; r < used; r++)
        {
            i[r] = Vector128<short>.Zero;
        }
        for (int c = 0; c < w; c += 8)
        {
            for (int r = 0; r < rows; r++)
            {
                i[r] = Vector128.Load(buf + r * stride + c);
            }
            Transform(kind, h, rows, i, o);
            uint8_t* d = dst + c;
            for (int r = 0; r < h; r++)
            {
                Add128(d, Vector128.ShiftRightArithmetic(o[flip ? h - 1 - r : r] + round, 4), w);
                d += dst_stride;
            }
        }
    }

    // ---- Vector256 ----

    /// <summary>ROUND(a * w, 12) for a weight below 4096: the C's half_btf with one input zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> Mul(Vector256<short> a, short w) => Avx2.MultiplyHighRoundScale(a, Vector256.Create((short)(8 * w)));

    /// <summary>ROUND(a * w0 + b * w1, 12) of a and b, given interleaved: half_btf.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> Turn(Vector256<short> lo, Vector256<short> hi, short w0, short w1)
    {
        Vector256<short> w = Vector256.Create((ushort)w0 | w1 << 16).AsInt16();
        Vector256<int> round = Vector256.Create(2048);
        return Avx2.PackSignedSaturate(Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(lo, w) + round, 12), Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(hi, w) + round, 12));
    }

    /// <summary>The C's av1_iadst4, whose four outputs are each a sum of the four inputs weighted.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Adst4(Vector256<short>* i, Vector256<short>* o)
    {
        const short S1 = 1321, S2 = 2482, S3 = 3344, S4 = 3803;
        Vector256<short> l0 = Avx2.UnpackLow(i[0], i[1]), h0 = Avx2.UnpackHigh(i[0], i[1]), l1 = Avx2.UnpackLow(i[2], i[3]), h1 = Avx2.UnpackHigh(i[2], i[3]);
        o[0] = Turn(l0, h0, l1, h1, S1, S3, S4, S2);
        o[1] = Turn(l0, h0, l1, h1, S2, S3, -S1, -S4);
        o[2] = Turn(l0, h0, l1, h1, S3, 0, -S3, S3);
        o[3] = Turn(l0, h0, l1, h1, S4, -S3, S2, -S1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<short> Turn(Vector256<short> l0, Vector256<short> h0, Vector256<short> l1, Vector256<short> h1, short w0, short w1, short w2, short w3)
    {
        Vector256<short> a = Vector256.Create((ushort)w0 | w1 << 16).AsInt16(), b = Vector256.Create((ushort)w2 | w3 << 16).AsInt16();
        Vector256<int> round = Vector256.Create(2048);
        return Avx2.PackSignedSaturate(Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(l0, a) + Avx2.MultiplyAddAdjacent(l1, b) + round, 12), Vector256.ShiftRightArithmetic(Avx2.MultiplyAddAdjacent(h0, a) + Avx2.MultiplyAddAdjacent(h1, b) + round, 12));
    }

    /// <summary>A one dimensional transform of n inputs, those from used on being zero (and set, up to Used's answer).</summary>
    private static void Transform(int kind, int n, int used, Vector256<short>* i, Vector256<short>* o)
    {
        if (kind == DCT_1D)
        {
            switch (n)
            {
                case 4: txfm1d_simd256.Dct4(i, o); break;
                case 8: if (used <= 4) txfm1d_simd256.Dct8_4(i, o); else txfm1d_simd256.Dct8(i, o); break;
                case 16: if (used <= 4) txfm1d_simd256.Dct16_4(i, o); else if (used <= 8) txfm1d_simd256.Dct16_8(i, o); else txfm1d_simd256.Dct16(i, o); break;
                case 32: if (used <= 8) txfm1d_simd256.Dct32_8(i, o); else if (used <= 16) txfm1d_simd256.Dct32_16(i, o); else txfm1d_simd256.Dct32(i, o); break;
                default: if (used <= 8) txfm1d_simd256.Dct64_8(i, o); else if (used <= 16) txfm1d_simd256.Dct64_16(i, o); else txfm1d_simd256.Dct64_32(i, o); break;
            }
        }
        else if (kind != IDTX_1D)
        {
            switch (n)
            {
                case 4: Adst4(i, o); break;
                case 8: txfm1d_simd256.Adst8(i, o); break;
                default: txfm1d_simd256.Adst16(i, o); break;
            }
        }
        else
        {
            // NewSqrt2, 5793, is 4096 + 1697.
            for (int k = 0; k < n; k++)
            {
                Vector256<short> a = i[k];
                o[k] = n == 4 ? a + Mul(a, 1697) : n == 8 ? a + a : n == 16 ? a + a + Mul(a, 3394) : Vector256.ShiftLeft(a, 2);
            }
        }
    }

    /// <summary>The rows, 16 at a time, to buf turned back into rows.</summary>
    private static void Rows256(int32_t* coef, int coef_rows, int rows, int cols, int w, int kind, bool rect, int shift, bool flip, int16_t* buf, int stride)
    {
        Vector256<short>* i = stackalloc Vector256<short>[64];
        Vector256<short>* o = stackalloc Vector256<short>[64];
        int used = Used(kind, w, cols);
        Vector256<short> round = Vector256.Create((short)(shift == 0 ? 0 : 1 << (shift - 1)));
        for (int c = cols; c < used; c++)
        {
            i[c] = Vector256<short>.Zero;
        }
        for (int c = w; c < 8; c++)
        {
            o[c] = Vector256<short>.Zero;
        }
        for (int r = 0; r < rows; r += 16)
        {
            for (int c = 0; c < cols; c++)
            {
                Vector256<short> v = LoadCoef256(coef + c * coef_rows + r, coef_rows);
                i[c] = rect ? Mul(v, NewInvSqrt2) : v;
            }
            Transform(kind, w, cols, i, o);
            if (flip)
            {
                for (int c = 0; c < w / 2; c++)
                {
                    (o[c], o[w - 1 - c]) = (o[w - 1 - c], o[c]);
                }
            }
            for (int c = 0; c < w; c += 8)
            {
                Vector256<short> a0 = o[c], a1 = o[c + 1], a2 = o[c + 2], a3 = o[c + 3], a4 = o[c + 4], a5 = o[c + 5], a6 = o[c + 6], a7 = o[c + 7];
                Transpose8x8(ref a0, ref a1, ref a2, ref a3, ref a4, ref a5, ref a6, ref a7);
                int16_t* b = buf + r * stride + c;
                Store256(b, stride, a0, round, shift);
                Store256(b + stride, stride, a1, round, shift);
                Store256(b + 2 * stride, stride, a2, round, shift);
                Store256(b + 3 * stride, stride, a3, round, shift);
                Store256(b + 4 * stride, stride, a4, round, shift);
                Store256(b + 5 * stride, stride, a5, round, shift);
                Store256(b + 6 * stride, stride, a6, round, shift);
                Store256(b + 7 * stride, stride, a7, round, shift);
            }
        }
    }

    /// <summary>The columns, 16 at a time, added to the picture.</summary>
    private static void Columns256(int16_t* buf, int stride, int rows, int w, int h, int kind, bool flip, uint8_t* dst, nint dst_stride)
    {
        Vector256<short>* i = stackalloc Vector256<short>[64];
        Vector256<short>* o = stackalloc Vector256<short>[64];
        int used = Used(kind, h, rows);
        Vector256<short> round = Vector256.Create((short)8);
        for (int r = rows; r < used; r++)
        {
            i[r] = Vector256<short>.Zero;
        }
        for (int c = 0; c < w; c += 16)
        {
            for (int r = 0; r < rows; r++)
            {
                i[r] = Vector256.Load(buf + r * stride + c);
            }
            Transform(kind, h, rows, i, o);
            uint8_t* d = dst + c;
            for (int r = 0; r < h; r++)
            {
                Add256(d, Vector256.ShiftRightArithmetic(o[flip ? h - 1 - r : r] + round, 4), w);
                d += dst_stride;
            }
        }
    }

    // ---- the entry ----

    /// <summary>The sum of the sizes of the coefficients (each counted as at most 1 &lt;&lt; 20).</summary>
    private static int Sum(int32_t* coef, int coef_rows, int rows, int cols)
    {
        int n = 0;
        if (Avx2.IsSupported && coef_rows >= 8)
        {
            Vector256<int> s = Vector256<int>.Zero, most = Vector256.Create(1 << 20);
            for (int c = 0; c < cols; c++)
            {
                for (int r = 0; r < rows; r += 8)
                {
                    s += Vector256.Min(Vector256.Abs(Vector256.Load(coef + c * coef_rows + r)), most);
                }
            }
            n = Vector256.Sum(s);
        }
        else
        {
            Vector128<int> s = Vector128<int>.Zero, most = Vector128.Create(1 << 20);
            for (int c = 0; c < cols; c++)
            {
                for (int r = 0; r < rows; r += 4)
                {
                    s += Vector128.Min(Vector128.Abs(Vector128.Load(coef + c * coef_rows + r)), most);
                }
            }
            n = Vector128.Sum(s);
        }
        return n;
    }

    /// <summary>A block with only its DC: one value added to every pixel.</summary>
    private static void AddDc(int dc, int rect, int shift, uint8_t* dst, nint stride, int w, int h)
    {
        dc = Math.Clamp(dc, short.MinValue, short.MaxValue);
        if (rect == 1)
        {
            dc = (dc * NewInvSqrt2 + 2048) >> 12;
        }
        dc = (dc * 2896 + 2048) >> 12;
        dc = (dc + (shift == 0 ? 0 : 1 << (shift - 1))) >> shift;
        dc = (dc * 2896 + 2048) >> 12;
        dc = (dc + 8) >> 4;
        // A saturating add or subtract of its size: at most 1024 to 255 is the same.
        Vector128<byte> up = Vector128.Create((byte)Math.Clamp(dc, 0, 255)), down = Vector128.Create((byte)Math.Clamp(-dc, 0, 255));
        for (int y = 0; y < h; y++)
        {
            if (w >= 16)
            {
                for (int x = 0; x < w; x += 16)
                {
                    SubSatU(AddSatU(Load16(dst + x), up), down).Store(dst + x);
                }
            }
            else if (w == 8)
            {
                Store8(dst, SubSatU(AddSatU(Load8(dst), up), down));
            }
            else
            {
                Store4(dst, SubSatU(AddSatU(Load4(dst), up), down));
            }
            dst += stride;
        }
    }

    internal static void av1_inv_txfm_add_simd(tran_low_t* dqcoeff, uint8_t* dst, int stride, TxfmParam* txfm_param)
    {
        if (!aom_simd || txfm_param->lossless != 0 || txfm_param->is_hbd != 0)
        {
            av1_inv_txfm_add_c(dqcoeff, dst, stride, txfm_param);
            return;
        }
        int tx_size = txfm_param->tx_size, tx_type = txfm_param->tx_type, eob = txfm_param->eob;
        int w = tx_size_wide[tx_size], h = tx_size_high[tx_size];
        int cols = AOMMIN(w, 32), rows = AOMMIN(h, 32), coef_rows = rows;
        int rect = abs(get_rect_tx_log_ratio(w, h));
        int shift = -((int8_t*)&av1_inv_txfm_shift_ls[tx_size])[0];
        if (eob == 1 && tx_type == DCT_DCT)
        {
            AddDc(dqcoeff[0], rect, shift, dst, stride, w, h);
            return;
        }
        int row_kind = htx_tab[tx_type], col_kind = vtx_tab[tx_type];
        bool identity = row_kind == IDTX_1D || col_kind == IDTX_1D;
        if (!identity || tx_type == IDTX)
        {
            // These are scanned by diagonals, so eob coefficients reach no further than diagonal k - 1.
            int k = 1, most = AOMMIN(cols, rows);
            while (k * (k + 1) / 2 < eob && k <= most)
            {
                k++;
            }
            if (k <= most)
            {
                cols = k;
                rows = k;
            }
        }
        if (Sum(dqcoeff, coef_rows, rows, cols) > (identity ? IDENTITY_LIMIT : LIMIT))
        {
            av1_inv_txfm_add_c(dqcoeff, dst, stride, txfm_param);
            return;
        }

        int buf_stride = (w + 15) & ~15;
        int16_t* buf = stackalloc int16_t[64 * 40];
        bool flip = row_kind == FLIPADST_1D;
        if (Avx2.IsSupported && rows > 8)
        {
            Rows256(dqcoeff, coef_rows, rows, cols, w, row_kind, rect == 1, shift, flip, buf, buf_stride);
        }
        else
        {
            Rows128(dqcoeff, coef_rows, rows, cols, w, row_kind, rect == 1, shift, flip, buf, buf_stride);
        }
        flip = col_kind == FLIPADST_1D;
        if (Avx2.IsSupported && w >= 16)
        {
            Columns256(buf, buf_stride, rows, w, h, col_kind, flip, dst, stride);
        }
        else
        {
            Columns128(buf, buf_stride, rows, w, h, col_kind, flip, dst, stride);
        }
    }
}
