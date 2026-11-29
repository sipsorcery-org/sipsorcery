//-----------------------------------------------------------------------------
// Filename: mem.cs
//
// Description: Port of:
//  - vpx_ports/mem.h
//  - vpx_ports/mem_ops.h (the mem_get_* readers the port uses)
//  - vpx_ports/bitops.h
//  - vpx_ports/system_state.h
// libvpx commit d1186e5b1.
//
// DECLARE_ALIGNED has no C# form: aligned locals become stackalloc, aligned
// struct members keep their natural alignment (nothing depends on it without
// SIMD). __builtin_prefetch is a no-op.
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

namespace SIPSorcery.VP9;

internal static class mem
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ROUND_POWER_OF_TWO(int value, int n) => (value + (1 << (n - 1))) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ROUND_POWER_OF_TWO(uint value, int n) => (value + (1u << (n - 1))) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ROUND_POWER_OF_TWO(long value, int n) => (value + (1 << (n - 1))) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ROUND64_POWER_OF_TWO(ulong value, int n) => (value + (1UL << (n - 1))) >> n;
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ROUND64_POWER_OF_TWO(long value, int n) => (long)(((ulong)value + (1UL << (n - 1))) >> n);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ALIGN_POWER_OF_TWO(int value, int n) => (value + ((1 << n) - 1)) & ~((1 << n) - 1);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ALIGN_POWER_OF_TWO(uint value, int n) => (uint)((value + ((1 << n) - 1)) & ~((1 << n) - 1));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ALIGN_POWER_OF_TWO(long value, int n) => (value + ((1 << n) - 1)) & ~((1 << n) - 1);
}

internal static unsafe class mem_ops
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint mem_get_be16(void* vmem) { byte* m = (byte*)vmem; return (uint)(m[0] << 8 | m[1]); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint mem_get_be24(void* vmem) { byte* m = (byte*)vmem; return (uint)(m[0] << 16 | m[1] << 8 | m[2]); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint mem_get_be32(void* vmem) { byte* m = (byte*)vmem; return (uint)m[0] << 24 | (uint)m[1] << 16 | (uint)m[2] << 8 | m[3]; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    // mem_ops.h wraps each reader as <name>_as_<MEM_VALUE_T>; MEM_VALUE_T is int.
    public static uint mem_get_be32_as_int(void* vmem) => mem_get_be32(vmem);

    /// <summary>bitreader's 64-bit byte swap.</summary>
    public static ulong BSwap64(ulong x) => System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(x);

    public static nuint BSwap64(nuint x) => (nuint)System.Buffers.Binary.BinaryPrimitives.ReverseEndianness((ulong)x);

    public static uint mem_get_le16(void* vmem) { byte* m = (byte*)vmem; return (uint)(m[1] << 8 | m[0]); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint mem_get_le24(void* vmem) { byte* m = (byte*)vmem; return (uint)(m[2] << 16 | m[1] << 8 | m[0]); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint mem_get_le32(void* vmem) { byte* m = (byte*)vmem; return (uint)m[3] << 24 | (uint)m[2] << 16 | (uint)m[1] << 8 | m[0]; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void mem_put_le16(void* vmem, int val) { byte* m = (byte*)vmem; m[0] = (byte)val; m[1] = (byte)(val >> 8); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void mem_put_le24(void* vmem, int val) { byte* m = (byte*)vmem; m[0] = (byte)val; m[1] = (byte)(val >> 8); m[2] = (byte)(val >> 16); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void mem_put_le32(void* vmem, int val) { byte* m = (byte*)vmem; m[0] = (byte)val; m[1] = (byte)(val >> 8); m[2] = (byte)(val >> 16); m[3] = (byte)(val >> 24); }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void mem_put_be16(void* vmem, int val) { byte* m = (byte*)vmem; m[0] = (byte)(val >> 8); m[1] = (byte)val; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void mem_put_be24(void* vmem, int val) { byte* m = (byte*)vmem; m[0] = (byte)(val >> 16); m[1] = (byte)(val >> 8); m[2] = (byte)val; }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void mem_put_be32(void* vmem, int val) { byte* m = (byte*)vmem; m[0] = (byte)(val >> 24); m[1] = (byte)(val >> 16); m[2] = (byte)(val >> 8); m[3] = (byte)val; }
    /// <summary>vpx_ports/mem_ops.h names its int-typed wrappers with an _as_int suffix.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void mem_put_be32_as_int(void* vmem, int val) => mem_put_be32(vmem, val);
}

internal static class bitops
{
    /// <summary>The index of the most significant set bit. n must be non-zero, as in C.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int get_msb(uint n)
    {
        Debug.Assert(n != 0);
        return 31 - System.Numerics.BitOperations.LeadingZeroCount(n);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int get_msb(int n) => get_msb((uint)n);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int get_lsb(uint n)
    {
        Debug.Assert(n != 0);
        return System.Numerics.BitOperations.TrailingZeroCount(n);
    }
}

internal static class system_state
{
    /// <summary>A no-op off x86 MMX builds (vpx_ports/system_state.h).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void vpx_clear_system_state() { }
}
