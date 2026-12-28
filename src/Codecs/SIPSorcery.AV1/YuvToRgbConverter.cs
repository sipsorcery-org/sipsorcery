//-----------------------------------------------------------------------------
// Filename: YuvToRgbConverter.cs
//
// Description: Turns a decoded picture into packed RGB or BGR, with the matrix
// and range its stream signals. SIPSorceryMedia.Abstractions' PixelConverter only
// knows BT.601, and AV1VideoEncoder signals BT.709 for the RGB it is given.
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

using System;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Av1rt;
using static SIPSorcery.AV1.simd;

namespace SIPSorcery.AV1;

/// <summary>
/// The weights, with 13 fractional bits, that turn Y'CbCr of one matrix and range into RGB, and the conversion.
/// </summary>
internal readonly unsafe struct YuvToRgbConverter
{
    private const int SHIFT = 13;

    private readonly short _y, _rv, _gu, _gv, _bu;
    private readonly short _black;

    private YuvToRgbConverter(double kr, double kb, bool fullRange)
    {
        double kg = 1 - kr - kb, luma = fullRange ? 1 : 255 / 219.0, chroma = fullRange ? 2 : 2 * 255 / 224.0;
        _y = Weight(luma);
        _rv = Weight(chroma * (1 - kr));
        _gu = Weight(-chroma * (1 - kb) * kb / kg);
        _gv = Weight(-chroma * (1 - kr) * kr / kg);
        _bu = Weight(chroma * (1 - kb));
        _black = (short)(fullRange ? 0 : 16);
    }

    private static short Weight(double w) => (short)Math.Round(w * (1 << SHIFT), MidpointRounding.AwayFromZero);

    /// <summary>
    /// The conversion for the matrix a stream signals. A stream that signals none, or one that isn't
    /// a weighting of R, G and B, gets BT.601, as the library's other decoders give: the library's
    /// conversions to I420 are BT.601 too, and <see cref="AV1VideoEncoder"/> passes I420 on unmarked.
    /// </summary>
    public static YuvToRgbConverter For(int matrix, bool fullRange) =>
        RgbToYuvWeights.TryGetLumaWeights((Av1MatrixCoefficients)matrix, out double kr, out double kb)
            ? new YuvToRgbConverter(kr, kb, fullRange) : new YuvToRgbConverter(0.299, 0.114, fullRange);

    /// <summary>Converts one row.</summary>
    /// <param name="half">The chroma has a sample for two pixels, not one each.</param>
    public void Row(byte* y, byte* u, byte* v, bool half, byte* dst, int width, bool blueFirst)
    {
        int x = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            for (; x <= width - 16; x += 16)
            {
                Vector128<byte> l = Load16(y + x), cb, cr;
                if (half)
                {
                    cb = Load8(u + x / 2);
                    cr = Load8(v + x / 2);
                    cb = Zip8Lo(cb, cb);
                    cr = Zip8Lo(cr, cr);
                }
                else
                {
                    cb = Load16(u + x);
                    cr = Load16(v + x);
                }
                Eight(Lo16(l), Lo16(cb), Lo16(cr), out Vector128<short> r0, out Vector128<short> g0, out Vector128<short> b0);
                Eight(Hi16(l), Hi16(cb), Hi16(cr), out Vector128<short> r1, out Vector128<short> g1, out Vector128<short> b1);
                Vector128<byte> r = PackUs(r0, r1), b = PackUs(b0, b1);
                Interleave(dst + 3 * x, blueFirst ? b : r, PackUs(g0, g1), blueFirst ? r : b);
            }
        }
        for (; x < width; x++)
        {
            int c = half ? x / 2 : x, cb = u[c] - 128, cr = v[c] - 128, l = (y[x] - _black) * _y + (1 << (SHIFT - 1));
            byte r = Clamp((l + _rv * cr) >> SHIFT), b = Clamp((l + _bu * cb) >> SHIFT);
            dst[3 * x] = blueFirst ? b : r;
            dst[3 * x + 1] = Clamp((l + _gu * cb + _gv * cr) >> SHIFT);
            dst[3 * x + 2] = blueFirst ? r : b;
        }
    }

    private static byte Clamp(int v) => (byte)Math.Clamp(v, 0, 255);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Eight(Vector128<short> y, Vector128<short> cb, Vector128<short> cr, out Vector128<short> r, out Vector128<short> g, out Vector128<short> b)
    {
        y -= Vector128.Create(_black);
        cb -= Vector128.Create((short)128);
        cr -= Vector128.Create((short)128);
        Vector128<int> round = Vector128.Create(1 << (SHIFT - 1));
        Vector128<short> w = Weights(_y, _rv), one = Vector128.Create((short)1);
        r = PackS(Vector128.ShiftRightArithmetic(MAdd(ZipLow(y, cr), w) + round, SHIFT), Vector128.ShiftRightArithmetic(MAdd(ZipHigh(y, cr), w) + round, SHIFT));
        w = Weights(_y, _bu);
        b = PackS(Vector128.ShiftRightArithmetic(MAdd(ZipLow(y, cb), w) + round, SHIFT), Vector128.ShiftRightArithmetic(MAdd(ZipHigh(y, cb), w) + round, SHIFT));
        w = Weights(_gu, _gv);
        Vector128<short> luma = Weights(_y, 1 << (SHIFT - 1));   // times (y, 1): the rounding too
        g = PackS(Vector128.ShiftRightArithmetic(MAdd(ZipLow(cb, cr), w) + MAdd(ZipLow(y, one), luma), SHIFT),
            Vector128.ShiftRightArithmetic(MAdd(ZipHigh(cb, cr), w) + MAdd(ZipHigh(y, one), luma), SHIFT));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<short> Weights(short a, short b) => Vector128.Create((ushort)a | b << 16).AsInt16();

    /// <summary>16 pixels as 48 bytes, a0 b0 c0 a1 and so on. An index of 255 gives 0.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Interleave(byte* dst, Vector128<byte> a, Vector128<byte> b, Vector128<byte> c)
    {
        const byte z = 255;
        (Pick(a, Vector128.Create((byte)0, z, z, 1, z, z, 2, z, z, 3, z, z, 4, z, z, 5))
            | Pick(b, Vector128.Create(z, 0, z, z, 1, z, z, 2, z, z, 3, z, z, 4, z, z))
            | Pick(c, Vector128.Create(z, z, 0, z, z, 1, z, z, 2, z, z, 3, z, z, 4, z))).Store(dst);
        (Pick(a, Vector128.Create(z, z, 6, z, z, 7, z, z, 8, z, z, 9, z, z, 10, z))
            | Pick(b, Vector128.Create((byte)5, z, z, 6, z, z, 7, z, z, 8, z, z, 9, z, z, 10))
            | Pick(c, Vector128.Create(z, 5, z, z, 6, z, z, 7, z, z, 8, z, z, 9, z, z))).Store(dst + 16);
        (Pick(a, Vector128.Create(z, 11, z, z, 12, z, z, 13, z, z, 14, z, z, 15, z, z))
            | Pick(b, Vector128.Create(z, z, 11, z, z, 12, z, z, 13, z, z, 14, z, z, 15, z))
            | Pick(c, Vector128.Create((byte)10, z, z, 11, z, z, 12, z, z, 13, z, z, 14, z, z, 15))).Store(dst + 32);
    }
}
