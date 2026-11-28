//-----------------------------------------------------------------------------
// Filename: vpx_mem.cs
//
// Description: Port of:
//  - vpx_mem/vpx_mem.h
//  - vpx_mem/vpx_mem.c
// libvpx commit d1186e5b1.
//
// Native memory from NativeMemory.AlignedAlloc. Two differences from C, both
// deliberate: every allocation is zeroed (C's vpx_malloc is not, and nothing
// in libvpx may depend on what uninitialised memory holds), and live
// allocations are counted so tests can check a codec frees everything it
// allocated. The size limits and overflow checks are upstream's.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 28 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
// The ported code is covered by the libvpx LICENSE (BSD 3-Clause) and PATENTS
// files, reproduced in LIBVPX_LICENSE and LIBVPX_PATENTS.
//-----------------------------------------------------------------------------

/*
 *  Copyright (c) 2010 The WebM project authors. All Rights Reserved.
 *
 *  Use of this source code is governed by a BSD-style license
 *  that can be found in the LICENSE file in the root of the source
 *  tree. An additional intellectual property rights grant can be found
 *  in the file PATENTS.  All contributing project authors may
 *  be found in the AUTHORS file in the root of the source tree.
 */

using System.Threading;

namespace SIPSorcery.VP9;

internal static unsafe class vpx_mem
{
    internal const ulong VPX_MAX_ALLOCABLE_MEMORY = 1UL << 40;
    private const int DEFAULT_ALIGNMENT = 16;   // 2 * sizeof(void*)

    private static long s_liveAllocations;

    /// <summary>The number of vpx_malloc'd blocks not yet freed, process wide.</summary>
    public static long vpx_mem_live_allocations => Interlocked.Read(ref s_liveAllocations);

    // Returns 0 in case of overflow of nmemb * size.
    private static int check_size_argument_overflow(ulong nmemb, ulong size)
    {
        ulong total_size = nmemb * size;
        if (nmemb == 0) return 1;
        if (size > VPX_MAX_ALLOCABLE_MEMORY / nmemb) return 0;
        if (total_size != (nuint)total_size) return 0;
        return 1;
    }

    public static void* vpx_memalign(nuint align, nuint size)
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

    public static void* vpx_memalign(int align, nuint size) => vpx_memalign((nuint)align, size);
    public static void* vpx_memalign(int align, int size) => size < 0 ? null : vpx_memalign((nuint)align, (nuint)size);
    public static void* vpx_memalign(int align, long size) => size < 0 ? null : vpx_memalign((nuint)align, (nuint)size);

    public static void* vpx_malloc(nuint size) => vpx_memalign(DEFAULT_ALIGNMENT, size);
    public static void* vpx_malloc(int size) => size < 0 ? null : vpx_malloc((nuint)size);
    public static void* vpx_malloc(uint size) => vpx_malloc((nuint)size);
    public static void* vpx_malloc(long size) => size < 0 ? null : vpx_malloc((nuint)size);
    public static void* vpx_malloc(ulong size) => vpx_malloc((nuint)size);

    public static void* vpx_calloc(nuint num, nuint size)
    {
        if (check_size_argument_overflow(num, size) == 0) return null;
        return vpx_malloc(num * size);   // zeroed by vpx_memalign
    }
    public static void* vpx_calloc(int num, int size) => (num < 0 || size < 0) ? null : vpx_calloc((nuint)num, (nuint)size);
    public static void* vpx_calloc(int num, nuint size) => num < 0 ? null : vpx_calloc((nuint)num, size);
    public static void* vpx_calloc(uint num, int size) => size < 0 ? null : vpx_calloc((nuint)num, (nuint)size);
    public static void* vpx_calloc(long num, int size) => (num < 0 || size < 0) ? null : vpx_calloc((nuint)num, (nuint)size);
    public static void* vpx_calloc(ulong num, int size) => size < 0 ? null : vpx_calloc((nuint)num, (nuint)size);

    public static void vpx_free(void* memblk)
    {
        if (memblk != null)
        {
            NativeMemory.AlignedFree(memblk);
            Interlocked.Decrement(ref s_liveAllocations);
        }
    }
}
