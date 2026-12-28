//-----------------------------------------------------------------------------
// Filename: tab.cs
//
// Description: Static const tables in native memory, so the ported code can
// index them and pass them around as plain pointers, as C does with its
// static const arrays. Each table is copied once from a managed initialiser
// into memory that lives as long as the process (never freed, not counted by
// vpx_mem). Multi-dimensional tables are pointers to the inline arrays of
// inline_arrays.cs: Tab.Make<A4<A2<byte>>>(flat...) indexes as t[i][j][k].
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

#nullable disable

namespace SIPSorcery.AV1;

internal static unsafe class Tab
{
    private static T* Copy<T>(ReadOnlySpan<T> v) where T : unmanaged
    {
        nuint bytes = (nuint)(Math.Max(v.Length, 1) * sizeof(T));
        T* p = (T*)NativeMemory.AlignedAlloc(bytes, 256);
        Unsafe.InitBlockUnaligned(p, 0, (uint)bytes);
        v.CopyTo(new Span<T>(p, v.Length));
        return p;
    }

    public static uint8_t* U8(params uint8_t[] v) => Copy<uint8_t>(v);
    public static int8_t* I8(params int8_t[] v) => Copy<int8_t>(v);
    public static int16_t* I16(params int16_t[] v) => Copy<int16_t>(v);
    public static uint16_t* U16(params uint16_t[] v) => Copy<uint16_t>(v);
    public static int32_t* I32(params int32_t[] v) => Copy<int32_t>(v);
    public static uint32_t* U32(params uint32_t[] v) => Copy<uint32_t>(v);
    public static int64_t* I64(params int64_t[] v) => Copy<int64_t>(v);
    public static uint64_t* U64(params uint64_t[] v) => Copy<uint64_t>(v);
    public static double* F64(params double[] v) => Copy<double>(v);
    public static float* F32(params float[] v) => Copy<float>(v);

    /// <summary>A table of pointers (C's const T *const name[] = { a, b, ... }).</summary>
    public static T** Ptrs<T>(params nint[] v) where T : unmanaged => (T**)Copy<nint>(v);

    /// <summary>A table of function pointers, stored as nint (C# has no generic function pointer element).</summary>
    public static nint* Ptrs(params nint[] v) => Copy<nint>(v);

    /// <summary>A table of T (usually nested inline arrays or a struct) from
    /// its elements flattened in C order.</summary>
    public static T* Make<T, E>(params E[] flat) where T : unmanaged where E : unmanaged
    {
        Debug.Assert(flat.Length * sizeof(E) % sizeof(T) == 0, "table size is not a whole number of elements");
        return (T*)Copy<E>(flat);
    }

    /// <summary>A zeroed table of n elements of T, for tables C fills at start-up.</summary>
    public static T* Zeroed<T>(int n) where T : unmanaged
    {
        nuint bytes = (nuint)(Math.Max(n, 1) * sizeof(T));
        T* p = (T*)NativeMemory.AlignedAlloc(bytes, 256);
        Unsafe.InitBlockUnaligned(p, 0, (uint)bytes);
        return p;
    }

    /// <summary>A NUL-terminated ASCII string, for the const char* fields of the API structs.</summary>
    public static byte* Str(string s)
    {
        byte* p = (byte*)NativeMemory.AlignedAlloc((nuint)(s.Length + 1), 8);
        for (int i = 0; i < s.Length; i++) p[i] = (byte)s[i];
        p[s.Length] = 0;
        return p;
    }

    /// <summary>Reads a NUL-terminated ASCII string.</summary>
    public static string ToStr(byte* p) => p == null ? null : Marshal.PtrToStringAnsi((nint)p);
}
