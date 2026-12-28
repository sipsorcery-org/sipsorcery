//-----------------------------------------------------------------------------
// Filename: aom_mem.cs
//
// Description: aom_mem/aom_mem.c and aom_mem.h (libaom commit d03d2c63a).
//
// Native memory from NativeMemory.AlignedAlloc. Two differences from C, both
// deliberate: every allocation is zeroed (C's aom_malloc is not, and nothing
// in libaom may depend on what uninitialised memory holds), and live
// allocations are counted so tests can check a decoder frees everything it
// allocated. The size limits and overflow checks are upstream's.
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

using System.Threading;

namespace SIPSorcery.AV1;

internal static unsafe class aom_mem
{
    internal const ulong AOM_MAX_ALLOCABLE_MEMORY = 8589934592;
    private const int DEFAULT_ALIGNMENT = 16;   // 2 * sizeof(void*)

    private static long s_liveAllocations;

    /// <summary>The number of aom_malloc'd blocks not yet freed, process wide.</summary>
    public static long aom_mem_live_allocations => Interlocked.Read(ref s_liveAllocations);

    // Returns 0 in case of overflow of nmemb * size.
    private static int check_size_argument_overflow(ulong nmemb, ulong size)
    {
        ulong total_size = nmemb * size;
        if (nmemb == 0) return 1;
        if (size > AOM_MAX_ALLOCABLE_MEMORY / nmemb) return 0;
        if (total_size != (nuint)total_size) return 0;
        return 1;
    }

    public static void* aom_memalign(nuint align, nuint size)
    {
        ulong aligned_size = (ulong)size + align - 1 + (ulong)sizeof(nuint);
        if (check_size_argument_overflow(1, aligned_size) == 0) return null;
        if (align < (nuint)sizeof(void*)) align = (nuint)sizeof(void*);
        void* x;
        try
        {
            x = NativeMemory.AlignedAlloc(size == 0 ? 1 : size, align);
        }
        catch (OutOfMemoryException)
        {
            return null;
        }
        NativeMemory.Clear(x, size);
        Interlocked.Increment(ref s_liveAllocations);
        return x;
    }

    public static void* aom_memalign(int align, nuint size) => aom_memalign((nuint)align, size);
    public static void* aom_memalign(int align, int size) => size < 0 ? null : aom_memalign((nuint)align, (nuint)size);
    public static void* aom_memalign(int align, long size) => size < 0 ? null : aom_memalign((nuint)align, (nuint)size);

    public static void* aom_malloc(nuint size) => aom_memalign(DEFAULT_ALIGNMENT, size);
    public static void* aom_malloc(int size) => size < 0 ? null : aom_malloc((nuint)size);
    public static void* aom_malloc(uint size) => aom_malloc((nuint)size);
    public static void* aom_malloc(long size) => size < 0 ? null : aom_malloc((nuint)size);
    public static void* aom_malloc(ulong size) => aom_malloc((nuint)size);

    public static void* aom_calloc(nuint num, nuint size)
    {
        if (check_size_argument_overflow(num, size) == 0) return null;
        return aom_malloc(num * size);   // zeroed by aom_memalign
    }
    public static void* aom_calloc(int num, int size) => (num < 0 || size < 0) ? null : aom_calloc((nuint)num, (nuint)size);
    public static void* aom_calloc(int num, nuint size) => num < 0 ? null : aom_calloc((nuint)num, size);
    public static void* aom_calloc(uint num, int size) => size < 0 ? null : aom_calloc((nuint)num, (nuint)size);
    public static void* aom_calloc(long num, int size) => (num < 0 || size < 0) ? null : aom_calloc((nuint)num, (nuint)size);
    public static void* aom_calloc(ulong num, int size) => size < 0 ? null : aom_calloc((nuint)num, (nuint)size);

    public static void aom_free(void* memblk)
    {
        if (memblk != null)
        {
            NativeMemory.AlignedFree(memblk);
            Interlocked.Decrement(ref s_liveAllocations);
        }
    }

    public static void* aom_memset16(void* dest, int val, nuint length)
    {
        new Span<ushort>(dest, (int)length).Fill((ushort)val);
        return dest;
    }

    public static void* aom_memset16(void* dest, int val, int length) => aom_memset16(dest, val, (nuint)length);
}
