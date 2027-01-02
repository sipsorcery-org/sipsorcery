//-----------------------------------------------------------------------------
// Filename: simd.cs
//
// Description: Helpers for the SIMD kernels: narrow loads and stores, widening,
// saturating packs, interleaves and transposes. Not a port: libaom's SIMD kernels
// are x86 and Arm intrinsics, and these are written afresh to give exactly what
// the C kernels give.
//
// The kernels run where rtcd.aom_simd holds (Vector128 accelerated: SSE2 on x86
// and x64, AdvSimd on Arm64). Each helper has an x86 branch, an Arm branch where
// Arm has a better instruction, and a portable one; the JIT keeps only the
// branch for the machine it runs on. The hot kernels also have an AVX2 form.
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

using System.Diagnostics.CodeAnalysis;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace SIPSorcery.AV1;

internal static unsafe class simd
{
    // ---- loads and stores ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Load16(uint8_t* p) => Vector128.Load(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Load8(uint8_t* p) => Vector128.CreateScalar(Unsafe.ReadUnaligned<ulong>(p)).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Load4(uint8_t* p) => Vector128.CreateScalar(Unsafe.ReadUnaligned<uint>(p)).AsByte();

    /// <summary>8 bytes from each of two rows, the first in the low half.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Load8x2(uint8_t* p0, uint8_t* p1) =>
        Vector128.Create(Unsafe.ReadUnaligned<ulong>(p0), Unsafe.ReadUnaligned<ulong>(p1)).AsByte();

    /// <summary>4 bytes from each of two rows, in the low 8 bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Load4x2(uint8_t* p0, uint8_t* p1) =>
        Vector128.Create(Unsafe.ReadUnaligned<uint>(p0), Unsafe.ReadUnaligned<uint>(p1), 0, 0).AsByte();

    /// <summary>4 bytes from each of four rows, the first in the lowest lanes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Load4x4(uint8_t* p, nint stride) =>
        Vector128.Create(Unsafe.ReadUnaligned<uint>(p), Unsafe.ReadUnaligned<uint>(p + stride),
            Unsafe.ReadUnaligned<uint>(p + 2 * stride), Unsafe.ReadUnaligned<uint>(p + 3 * stride)).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store16(uint8_t* p, Vector128<byte> v) => v.Store(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store8(uint8_t* p, Vector128<byte> v) => Unsafe.WriteUnaligned(p, v.AsUInt64().ToScalar());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store4(uint8_t* p, Vector128<byte> v) => Unsafe.WriteUnaligned(p, v.AsUInt32().ToScalar());

    /// <summary>The upper 8 bytes to <paramref name="p"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Store8Hi(uint8_t* p, Vector128<byte> v) => Unsafe.WriteUnaligned(p, v.AsUInt64().GetElement(1));

    /// <summary>16 bytes from each of two rows, the first in the low half.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<byte> Load16x2(uint8_t* p0, uint8_t* p1) => Vector256.Create(Vector128.Load(p0), Vector128.Load(p1));

    // ---- byte helpers ----

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> SubSatU(Vector128<byte> a, Vector128<byte> b) => Vector128.SubtractSaturate(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> AddSatU(Vector128<byte> a, Vector128<byte> b) => Vector128.AddSaturate(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<sbyte> SubSatS(Vector128<sbyte> a, Vector128<sbyte> b) => Vector128.SubtractSaturate(a, b);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<sbyte> AddSatS(Vector128<sbyte> a, Vector128<sbyte> b) => Vector128.AddSaturate(a, b);

    /// <summary>|a - b| of bytes.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> AbsDiff(Vector128<byte> a, Vector128<byte> b) => SubSatU(a, b) | SubSatU(b, a);

    /// <summary>All ones where x &lt;= lim (unsigned).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Le(Vector128<byte> x, Vector128<byte> lim) => Vector128.Equals(SubSatU(x, lim), Vector128<byte>.Zero);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> ShrU(Vector128<byte> v, int n) =>
        Vector128.ShiftRightLogical(v.AsUInt16(), n).AsByte() & Vector128.Create((byte)(0xFF >> n));

    /// <summary>The arithmetic shift of signed bytes: ((x + 128) >> n) - (128 >> n).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<sbyte> Sra(Vector128<sbyte> v, int n) =>
        (ShrU((v ^ Vector128.Create(unchecked((sbyte)0x80))).AsByte(), n) - Vector128.Create((byte)(0x80 >> n))).AsSByte();

    /// <summary>The low 8 bytes of <paramref name="a"/> and <paramref name="b"/> interleaved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Zip8Lo(Vector128<byte> a, Vector128<byte> b) => Sse2.IsSupported ? Sse2.UnpackLow(a, b)
        : AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipLow(a, b)
        : (Vector128.WidenLower(a) | Vector128.ShiftLeft(Vector128.WidenLower(b), 8)).AsByte();

    /// <summary>The high 8 bytes of <paramref name="a"/> and <paramref name="b"/> interleaved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Zip8Hi(Vector128<byte> a, Vector128<byte> b) => Sse2.IsSupported ? Sse2.UnpackHigh(a, b)
        : AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipHigh(a, b)
        : (Vector128.WidenUpper(a) | Vector128.ShiftLeft(Vector128.WidenUpper(b), 8)).AsByte();

    /// <summary>32-bit lanes to 16 bits, clamped to int16.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> PackS(Vector128<int> lo, Vector128<int> hi)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.PackSignedSaturate(lo, hi);
        }
        if (AdvSimd.IsSupported)
        {
            return AdvSimd.ExtractNarrowingSaturateUpper(AdvSimd.ExtractNarrowingSaturateLower(lo), hi);
        }
        return Vector128.NarrowWithSaturation(lo, hi);
    }

    // ---- widening and narrowing ----

    /// <summary>The low 8 bytes, zero extended to 16 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> Lo16(Vector128<byte> v) => Vector128.WidenLower(v).AsInt16();

    /// <summary>The high 8 bytes, zero extended to 16 bits.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> Hi16(Vector128<byte> v) => Vector128.WidenUpper(v).AsInt16();

    /// <summary>16 lanes of 16 bits to bytes, clamped to 0..255 (C's clip_pixel).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> PackUs(Vector128<short> lo, Vector128<short> hi)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.PackUnsignedSaturate(lo, hi);
        }
        if (AdvSimd.IsSupported)
        {
            return AdvSimd.ExtractNarrowingSaturateUnsignedUpper(AdvSimd.ExtractNarrowingSaturateUnsignedLower(lo), hi);
        }
        Vector128<short> zero = Vector128<short>.Zero, max = Vector128.Create((short)255);
        return Vector128.Narrow(Vector128.Min(Vector128.Max(lo, zero), max).AsUInt16(),
            Vector128.Min(Vector128.Max(hi, zero), max).AsUInt16());
    }

    /// <summary>
    /// Narrows 32-bit lanes to 16 bits keeping the low 16 bits of each (C's (int16_t) cast),
    /// <paramref name="lo"/> into lanes 0 to 3.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> NarrowTrunc(Vector128<int> lo, Vector128<int> hi) => Vector128.Narrow(lo, hi);

    // ---- averages ----

    /// <summary>(a + b + 1) >> 1, lane by lane: C's ROUND_POWER_OF_TWO(a + b, 1).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Avg(Vector128<byte> a, Vector128<byte> b)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.Average(a, b);
        }
        if (AdvSimd.IsSupported)
        {
            return AdvSimd.FusedAddRoundedHalving(a, b);
        }
        return (a | b) - Vector128.ShiftRightLogical(a ^ b, 1);
    }

    // ---- sums and square sums ----

    /// <summary>
    /// Adjacent pairs of 16-bit lanes multiplied and added into 32-bit lanes: x86's pmaddwd.
    /// Exact unless both pairs are -32768 * -32768, whose sum 2^31 wraps.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<int> MAdd(Vector128<short> a, Vector128<short> b)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.MultiplyAddAdjacent(a, b);
        }
        if (AdvSimd.Arm64.IsSupported)
        {
            Vector128<int> lo = AdvSimd.MultiplyWideningLower(a.GetLower(), b.GetLower());
            Vector128<int> hi = AdvSimd.MultiplyWideningUpper(a, b);
            return AdvSimd.Arm64.AddPairwise(lo, hi);
        }
        Vector128<int> l = Vector128.WidenLower(a) * Vector128.WidenLower(b);
        Vector128<int> h = Vector128.WidenUpper(a) * Vector128.WidenUpper(b);
        // Pairs (0,1), (2,3) of l then of h: even plus odd lanes.
        Vector128<int> even = Vector128.Shuffle(l, Vector128.Create(0, 2, 0, 2)).WithUpper(Vector128.Shuffle(h, Vector128.Create(0, 2, 0, 2)).GetLower());
        Vector128<int> odd = Vector128.Shuffle(l, Vector128.Create(1, 3, 1, 3)).WithUpper(Vector128.Shuffle(h, Vector128.Create(1, 3, 1, 3)).GetLower());
        return even + odd;
    }

    // ---- interleaves and transposes ----

    /// <summary>The low halves of <paramref name="a"/> and <paramref name="b"/> interleaved: a0 b0 a1 b1 a2 b2 a3 b3.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> ZipLow(Vector128<short> a, Vector128<short> b)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackLow(a, b);
        }
        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipLow(a, b);
        }
        return Vector128.Create(a.GetElement(0), b.GetElement(0), a.GetElement(1), b.GetElement(1),
            a.GetElement(2), b.GetElement(2), a.GetElement(3), b.GetElement(3));
    }

    /// <summary>The high halves of <paramref name="a"/> and <paramref name="b"/> interleaved: a4 b4 a5 b5 a6 b6 a7 b7.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> ZipHigh(Vector128<short> a, Vector128<short> b)
    {
        if (Sse2.IsSupported)
        {
            return Sse2.UnpackHigh(a, b);
        }
        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.ZipHigh(a, b);
        }
        return Vector128.Create(a.GetElement(4), b.GetElement(4), a.GetElement(5), b.GetElement(5),
            a.GetElement(6), b.GetElement(6), a.GetElement(7), b.GetElement(7));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Zip16Lo(Vector128<byte> a, Vector128<byte> b) => ZipLow(a.AsInt16(), b.AsInt16()).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Zip16Hi(Vector128<byte> a, Vector128<byte> b) => ZipHigh(a.AsInt16(), b.AsInt16()).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Zip32Lo(Vector128<byte> a, Vector128<byte> b) => Sse2.IsSupported ? Sse2.UnpackLow(a.AsInt32(), b.AsInt32()).AsByte()
        : AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipLow(a.AsInt32(), b.AsInt32()).AsByte()
        : Vector128.Create(a.AsUInt32().GetElement(0), b.AsUInt32().GetElement(0), a.AsUInt32().GetElement(1), b.AsUInt32().GetElement(1)).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Zip32Hi(Vector128<byte> a, Vector128<byte> b) => Sse2.IsSupported ? Sse2.UnpackHigh(a.AsInt32(), b.AsInt32()).AsByte()
        : AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.ZipHigh(a.AsInt32(), b.AsInt32()).AsByte()
        : Vector128.Create(a.AsUInt32().GetElement(2), b.AsUInt32().GetElement(2), a.AsUInt32().GetElement(3), b.AsUInt32().GetElement(3)).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Zip64Lo(Vector128<byte> a, Vector128<byte> b) => Sse2.IsSupported ? Sse2.UnpackLow(a.AsInt64(), b.AsInt64()).AsByte()
        : Vector128.Create(a.GetLower(), b.GetLower());

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Zip64Hi(Vector128<byte> a, Vector128<byte> b) => Sse2.IsSupported ? Sse2.UnpackHigh(a.AsInt64(), b.AsInt64()).AsByte()
        : Vector128.Create(a.GetUpper(), b.GetUpper());

#pragma warning disable CA1857 // n is a constant at every call, so 2 * n and 8 - n are too once inlined
    /// <summary>The 8 lanes moved up n places, zeros coming in at the bottom. n is a constant, 1 to 7.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> LanesUp(Vector128<short> v, [ConstantExpected(Min = (byte)1, Max = (byte)7)] byte n) => Sse2.IsSupported ? Sse2.ShiftLeftLogical128BitLane(v, (byte)(2 * n))
        : AdvSimd.IsSupported ? AdvSimd.ExtractVector128(Vector128<short>.Zero, v, (byte)(8 - n))
        : Vector128.Shuffle(v, Vector128.Create((short)0, 1, 2, 3, 4, 5, 6, 7) - Vector128.Create((short)n));

    /// <summary>The 8 lanes moved down n places, zeros coming in at the top. n is a constant, 1 to 7.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> LanesDown(Vector128<short> v, [ConstantExpected(Min = (byte)1, Max = (byte)7)] byte n) => Sse2.IsSupported ? Sse2.ShiftRightLogical128BitLane(v, (byte)(2 * n))
        : AdvSimd.IsSupported ? AdvSimd.ExtractVector128(v, Vector128<short>.Zero, n)
        : Vector128.Shuffle(v, Vector128.Create((short)0, 1, 2, 3, 4, 5, 6, 7) + Vector128.Create((short)n));
#pragma warning restore CA1857

    /// <summary>Transposes 4 rows of 4 32-bit lanes in place.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose4x4(ref Vector128<int> r0, ref Vector128<int> r1, ref Vector128<int> r2, ref Vector128<int> r3)
    {
        if (Sse2.IsSupported)
        {
            Vector128<long> a0 = Sse2.UnpackLow(r0, r1).AsInt64(), a1 = Sse2.UnpackHigh(r0, r1).AsInt64();
            Vector128<long> a2 = Sse2.UnpackLow(r2, r3).AsInt64(), a3 = Sse2.UnpackHigh(r2, r3).AsInt64();
            r0 = Sse2.UnpackLow(a0, a2).AsInt32();
            r1 = Sse2.UnpackHigh(a0, a2).AsInt32();
            r2 = Sse2.UnpackLow(a1, a3).AsInt32();
            r3 = Sse2.UnpackHigh(a1, a3).AsInt32();
            return;
        }
        if (AdvSimd.Arm64.IsSupported)
        {
            Vector128<long> a0 = AdvSimd.Arm64.ZipLow(r0, r1).AsInt64(), a1 = AdvSimd.Arm64.ZipHigh(r0, r1).AsInt64();
            Vector128<long> a2 = AdvSimd.Arm64.ZipLow(r2, r3).AsInt64(), a3 = AdvSimd.Arm64.ZipHigh(r2, r3).AsInt64();
            r0 = AdvSimd.Arm64.ZipLow(a0, a2).AsInt32();
            r1 = AdvSimd.Arm64.ZipHigh(a0, a2).AsInt32();
            r2 = AdvSimd.Arm64.ZipLow(a1, a3).AsInt32();
            r3 = AdvSimd.Arm64.ZipHigh(a1, a3).AsInt32();
            return;
        }
        Vector128<int> t0 = r0, t1 = r1, t2 = r2, t3 = r3;
        r0 = Vector128.Create(t0.GetElement(0), t1.GetElement(0), t2.GetElement(0), t3.GetElement(0));
        r1 = Vector128.Create(t0.GetElement(1), t1.GetElement(1), t2.GetElement(1), t3.GetElement(1));
        r2 = Vector128.Create(t0.GetElement(2), t1.GetElement(2), t2.GetElement(2), t3.GetElement(2));
        r3 = Vector128.Create(t0.GetElement(3), t1.GetElement(3), t2.GetElement(3), t3.GetElement(3));
    }

    /// <summary>Transposes 8 rows of 8 16-bit lanes in place.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose8x8(ref Vector128<short> r0, ref Vector128<short> r1, ref Vector128<short> r2, ref Vector128<short> r3,
        ref Vector128<short> r4, ref Vector128<short> r5, ref Vector128<short> r6, ref Vector128<short> r7)
    {
        if (Sse2.IsSupported)
        {
            Vector128<short> a0 = Sse2.UnpackLow(r0, r1), a1 = Sse2.UnpackHigh(r0, r1);
            Vector128<short> a2 = Sse2.UnpackLow(r2, r3), a3 = Sse2.UnpackHigh(r2, r3);
            Vector128<short> a4 = Sse2.UnpackLow(r4, r5), a5 = Sse2.UnpackHigh(r4, r5);
            Vector128<short> a6 = Sse2.UnpackLow(r6, r7), a7 = Sse2.UnpackHigh(r6, r7);
            Vector128<int> b0 = Sse2.UnpackLow(a0.AsInt32(), a2.AsInt32()), b1 = Sse2.UnpackHigh(a0.AsInt32(), a2.AsInt32());
            Vector128<int> b2 = Sse2.UnpackLow(a1.AsInt32(), a3.AsInt32()), b3 = Sse2.UnpackHigh(a1.AsInt32(), a3.AsInt32());
            Vector128<int> b4 = Sse2.UnpackLow(a4.AsInt32(), a6.AsInt32()), b5 = Sse2.UnpackHigh(a4.AsInt32(), a6.AsInt32());
            Vector128<int> b6 = Sse2.UnpackLow(a5.AsInt32(), a7.AsInt32()), b7 = Sse2.UnpackHigh(a5.AsInt32(), a7.AsInt32());
            r0 = Sse2.UnpackLow(b0.AsInt64(), b4.AsInt64()).AsInt16();
            r1 = Sse2.UnpackHigh(b0.AsInt64(), b4.AsInt64()).AsInt16();
            r2 = Sse2.UnpackLow(b1.AsInt64(), b5.AsInt64()).AsInt16();
            r3 = Sse2.UnpackHigh(b1.AsInt64(), b5.AsInt64()).AsInt16();
            r4 = Sse2.UnpackLow(b2.AsInt64(), b6.AsInt64()).AsInt16();
            r5 = Sse2.UnpackHigh(b2.AsInt64(), b6.AsInt64()).AsInt16();
            r6 = Sse2.UnpackLow(b3.AsInt64(), b7.AsInt64()).AsInt16();
            r7 = Sse2.UnpackHigh(b3.AsInt64(), b7.AsInt64()).AsInt16();
            return;
        }
        if (AdvSimd.Arm64.IsSupported)
        {
            Vector128<short> a0 = AdvSimd.Arm64.ZipLow(r0, r1), a1 = AdvSimd.Arm64.ZipHigh(r0, r1);
            Vector128<short> a2 = AdvSimd.Arm64.ZipLow(r2, r3), a3 = AdvSimd.Arm64.ZipHigh(r2, r3);
            Vector128<short> a4 = AdvSimd.Arm64.ZipLow(r4, r5), a5 = AdvSimd.Arm64.ZipHigh(r4, r5);
            Vector128<short> a6 = AdvSimd.Arm64.ZipLow(r6, r7), a7 = AdvSimd.Arm64.ZipHigh(r6, r7);
            Vector128<int> b0 = AdvSimd.Arm64.ZipLow(a0.AsInt32(), a2.AsInt32()), b1 = AdvSimd.Arm64.ZipHigh(a0.AsInt32(), a2.AsInt32());
            Vector128<int> b2 = AdvSimd.Arm64.ZipLow(a1.AsInt32(), a3.AsInt32()), b3 = AdvSimd.Arm64.ZipHigh(a1.AsInt32(), a3.AsInt32());
            Vector128<int> b4 = AdvSimd.Arm64.ZipLow(a4.AsInt32(), a6.AsInt32()), b5 = AdvSimd.Arm64.ZipHigh(a4.AsInt32(), a6.AsInt32());
            Vector128<int> b6 = AdvSimd.Arm64.ZipLow(a5.AsInt32(), a7.AsInt32()), b7 = AdvSimd.Arm64.ZipHigh(a5.AsInt32(), a7.AsInt32());
            r0 = AdvSimd.Arm64.ZipLow(b0.AsInt64(), b4.AsInt64()).AsInt16();
            r1 = AdvSimd.Arm64.ZipHigh(b0.AsInt64(), b4.AsInt64()).AsInt16();
            r2 = AdvSimd.Arm64.ZipLow(b1.AsInt64(), b5.AsInt64()).AsInt16();
            r3 = AdvSimd.Arm64.ZipHigh(b1.AsInt64(), b5.AsInt64()).AsInt16();
            r4 = AdvSimd.Arm64.ZipLow(b2.AsInt64(), b6.AsInt64()).AsInt16();
            r5 = AdvSimd.Arm64.ZipHigh(b2.AsInt64(), b6.AsInt64()).AsInt16();
            r6 = AdvSimd.Arm64.ZipLow(b3.AsInt64(), b7.AsInt64()).AsInt16();
            r7 = AdvSimd.Arm64.ZipHigh(b3.AsInt64(), b7.AsInt64()).AsInt16();
            return;
        }
        Transpose8x8Scalar(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
    }

    // Out of line: a stackalloc would stop Transpose8x8 being inlined.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Transpose8x8Scalar(ref Vector128<short> r0, ref Vector128<short> r1, ref Vector128<short> r2, ref Vector128<short> r3,
        ref Vector128<short> r4, ref Vector128<short> r5, ref Vector128<short> r6, ref Vector128<short> r7)
    {
        short* t = stackalloc short[64];
        r0.Store(t); r1.Store(t + 8); r2.Store(t + 16); r3.Store(t + 24);
        r4.Store(t + 32); r5.Store(t + 40); r6.Store(t + 48); r7.Store(t + 56);
        short* u = stackalloc short[64];
        for (int i = 0; i < 8; i++)
        {
            for (int j = 0; j < 8; j++)
            {
                u[j * 8 + i] = t[i * 8 + j];
            }
        }
        r0 = Vector128.Load(u); r1 = Vector128.Load(u + 8); r2 = Vector128.Load(u + 16); r3 = Vector128.Load(u + 24);
        r4 = Vector128.Load(u + 32); r5 = Vector128.Load(u + 40); r6 = Vector128.Load(u + 48); r7 = Vector128.Load(u + 56);
    }

    /// <summary>ZipLow on both halves.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> ZipLow(Vector256<short> a, Vector256<short> b) => Avx2.UnpackLow(a, b);

    /// <summary>ZipHigh on both halves.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<short> ZipHigh(Vector256<short> a, Vector256<short> b) => Avx2.UnpackHigh(a, b);

    /// <summary>Transpose8x8 on both halves.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Transpose8x8(ref Vector256<short> r0, ref Vector256<short> r1, ref Vector256<short> r2, ref Vector256<short> r3,
        ref Vector256<short> r4, ref Vector256<short> r5, ref Vector256<short> r6, ref Vector256<short> r7)
    {
        Vector256<int> a0 = Avx2.UnpackLow(r0, r1).AsInt32(), a1 = Avx2.UnpackHigh(r0, r1).AsInt32();
        Vector256<int> a2 = Avx2.UnpackLow(r2, r3).AsInt32(), a3 = Avx2.UnpackHigh(r2, r3).AsInt32();
        Vector256<int> a4 = Avx2.UnpackLow(r4, r5).AsInt32(), a5 = Avx2.UnpackHigh(r4, r5).AsInt32();
        Vector256<int> a6 = Avx2.UnpackLow(r6, r7).AsInt32(), a7 = Avx2.UnpackHigh(r6, r7).AsInt32();
        Vector256<long> b0 = Avx2.UnpackLow(a0, a2).AsInt64(), b1 = Avx2.UnpackHigh(a0, a2).AsInt64();
        Vector256<long> b2 = Avx2.UnpackLow(a1, a3).AsInt64(), b3 = Avx2.UnpackHigh(a1, a3).AsInt64();
        Vector256<long> b4 = Avx2.UnpackLow(a4, a6).AsInt64(), b5 = Avx2.UnpackHigh(a4, a6).AsInt64();
        Vector256<long> b6 = Avx2.UnpackLow(a5, a7).AsInt64(), b7 = Avx2.UnpackHigh(a5, a7).AsInt64();
        r0 = Avx2.UnpackLow(b0, b4).AsInt16();
        r1 = Avx2.UnpackHigh(b0, b4).AsInt16();
        r2 = Avx2.UnpackLow(b1, b5).AsInt16();
        r3 = Avx2.UnpackHigh(b1, b5).AsInt16();
        r4 = Avx2.UnpackLow(b2, b6).AsInt16();
        r5 = Avx2.UnpackHigh(b2, b6).AsInt16();
        r6 = Avx2.UnpackLow(b3, b7).AsInt16();
        r7 = Avx2.UnpackHigh(b3, b7).AsInt16();
    }

    /// <summary>Bytes a times signed bytes b, neighbours added, as pmaddubsw does (the sums must fit 16 bits).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> MAddUs(Vector128<byte> a, Vector128<sbyte> b)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.MultiplyAddAdjacent(a, b);
        }
        return AddPairs(Vector128.WidenLower(a).AsInt16() * Vector128.WidenLower(b), Vector128.WidenUpper(a).AsInt16() * Vector128.WidenUpper(b));
    }

    /// <summary>Neighbours of a, then of b, added.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<short> AddPairs(Vector128<short> a, Vector128<short> b)
    {
        if (Ssse3.IsSupported)
        {
            return Ssse3.HorizontalAdd(a, b);
        }
        if (AdvSimd.Arm64.IsSupported)
        {
            return AdvSimd.Arm64.AddPairwise(a, b);
        }
        Vector128<short> even = Vector128.Create((short)0, 2, 4, 6, 0, 0, 0, 0), odd = Vector128.Create((short)1, 3, 5, 7, 0, 0, 0, 0);
        return Vector128.Create((Vector128.Shuffle(a, even) + Vector128.Shuffle(a, odd)).GetLower(), (Vector128.Shuffle(b, even) + Vector128.Shuffle(b, odd)).GetLower());
    }

    /// <summary>The bytes of v that i names, each below 16.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Pick(Vector128<byte> v, Vector128<byte> i) => Ssse3.IsSupported ? Ssse3.Shuffle(v, i)
        : AdvSimd.Arm64.IsSupported ? AdvSimd.Arm64.VectorTableLookup(v, i) : Vector128.Shuffle(v, i);

    /// <summary>The first w (4, 8 or 16) bytes at p.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> LoadW(uint8_t* p, int w) => w >= 16 ? Load16(p) : w == 8 ? Load8(p) : Load4(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreW(uint8_t* p, Vector128<byte> v, int w)
    {
        if (w >= 16)
        {
            v.Store(p);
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
}
