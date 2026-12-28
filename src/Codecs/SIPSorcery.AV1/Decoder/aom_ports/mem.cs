//-----------------------------------------------------------------------------
// Filename: mem.cs
//
// Description: The macros and inline functions of aom_ports/mem.h, mem_ops.h and bitops.h
// (libaom commit d03d2c63a) that the decoder uses, and AOMMIN and AOMMAX, as inlined
// functions: C# has no macros, and each overload keeps the C macro's result type.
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

#nullable disable

namespace SIPSorcery.AV1;

internal static unsafe class mem
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ROUND_POWER_OF_TWO(int value, int n) => (value + ((1 << n) >> 1)) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ALIGN_POWER_OF_TWO(int value, int n) => (value + ((1 << n) - 1)) & ~((1 << n) - 1);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CEIL_POWER_OF_TWO(int value, int n) => (value + (1 << n) - 1) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ROUND_POWER_OF_TWO(uint value, int n) => (value + ((1u << n) >> 1)) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ALIGN_POWER_OF_TWO(uint value, int n) => (value + ((1u << n) - 1)) & ~((1u << n) - 1);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint CEIL_POWER_OF_TWO(uint value, int n) => (value + (1u << n) - 1) >> n;
    // C adds an int 1 << n to the 64-bit value.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ROUND_POWER_OF_TWO(long value, int n) => (value + ((1 << n) >> 1)) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ROUND_POWER_OF_TWO_64(long value, int n) => (value + ((1L << n) >> 1)) >> n;
    // C adds an int 1 << n to the 64-bit value.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ROUND_POWER_OF_TWO(ulong value, int n) => (value + (ulong)((1 << n) >> 1)) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ROUND_POWER_OF_TWO_64(ulong value, int n) => (value + ((1UL << n) >> 1)) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ROUND_POWER_OF_TWO_SIGNED(int value, int n) => value < 0 ? -ROUND_POWER_OF_TWO(-value, n) : ROUND_POWER_OF_TWO(value, n);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ROUND_POWER_OF_TWO_SIGNED(long value, int n) => value < 0 ? -ROUND_POWER_OF_TWO(-value, n) : ROUND_POWER_OF_TWO(value, n);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ROUND_POWER_OF_TWO_SIGNED_64(long value, int n) => value < 0 ? -ROUND_POWER_OF_TWO_64(-value, n) : ROUND_POWER_OF_TWO_64(value, n);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ALIGN_POWER_OF_TWO_UNSIGNED(uint value, int n) => (value + ((1u << n) - 1)) & ~((1u << n) - 1);

    // High bit depth buffers are uint16_t* passed as uint8_t* with the address halved.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint16_t* CONVERT_TO_SHORTPTR(void* x) => (uint16_t*)((nuint)x << 1);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint8_t* CONVERT_TO_BYTEPTR(void* x) => (uint8_t*)((nuint)x >> 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int AOMMIN(int x, int y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int AOMMAX(int x, int y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint AOMMIN(uint x, uint y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint AOMMAX(uint x, uint y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long AOMMIN(long x, long y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long AOMMAX(long x, long y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong AOMMIN(ulong x, ulong y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong AOMMAX(ulong x, ulong y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nuint AOMMIN(nuint x, nuint y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static nuint AOMMAX(nuint x, nuint y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double AOMMIN(double x, double y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double AOMMAX(double x, double y) => x > y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float AOMMIN(float x, float y) => x < y ? x : y;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float AOMMAX(float x, float y) => x > y ? x : y;

    /// <summary>prob.h's AOM_ICDF: the CDFs are stored inverted.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int AOM_ICDF(int x) => 32768 - x;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool LIKELY(bool v) => v;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool UNLIKELY(bool v) => v;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool LIKELY(int v) => v != 0;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool UNLIKELY(int v) => v != 0;

    /// <summary>aom_dsp_common.h's IMPLIES(a, b): a -> b.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IMPLIES(bool a, bool b) => !a || b;
}

internal static unsafe class mem_ops
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint mem_get_le16(void* vmem) { byte* m = (byte*)vmem; return (uint)m[0] | (uint)m[1] << 8; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint mem_get_le24(void* vmem) { byte* m = (byte*)vmem; return (uint)m[0] | (uint)m[1] << 8 | (uint)m[2] << 16; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint mem_get_le32(void* vmem) { byte* m = (byte*)vmem; return (uint)m[0] | (uint)m[1] << 8 | (uint)m[2] << 16 | (uint)m[3] << 24; }

    // tile sizes, as int (mem_ops.h's MEM_VALUE_T is int)
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int mem_get_le16_as_int(void* mem) => (int)mem_get_le16(mem);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int mem_get_le24_as_int(void* mem) => (int)mem_get_le24(mem);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int mem_get_le32_as_int(void* mem) => (int)mem_get_le32(mem);

    /// <summary>bitreader's big-endian load.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong HToBE64(ulong x) => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x);
}

internal static class bitops
{
    /// <summary>The index of the most significant set bit. n must be non-zero, as in C.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int get_msb(uint n)
    {
        Debug.Assert(n != 0);
        return 31 ^ System.Numerics.BitOperations.LeadingZeroCount(n);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int get_msb(int n) => get_msb((uint)n);
    /// <summary>ceil(log2(n)).</summary>
    public static int aom_ceil_log2(int n) => n < 2 ? 0 : get_msb(n - 1) + 1;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int aom_clzll(ulong n)
    {
        Debug.Assert(n != 0);
        return System.Numerics.BitOperations.LeadingZeroCount(n);
    }
}

/// <summary>config/aom_config.h and aom_version.h: what the decoder reads outside an #if.</summary>
internal static unsafe class aom_config
{
    public const bool FORCE_HIGHBITDEPTH_DECODING = false;
    public const int CONFIG_MAX_DECODE_PROFILE = 2;
    public const bool CONFIG_NORMAL_TILE_MODE = false;
    public const int VERSION_PACKED = (3 << 16) | (15 << 8) | 3;
    public static readonly byte* VERSION_STRING_NOSP = cstr("v3.15.3");
    public static readonly byte* VERSION_EXTRA = cstr("");
}
