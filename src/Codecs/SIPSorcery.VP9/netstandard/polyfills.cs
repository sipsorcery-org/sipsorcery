//-----------------------------------------------------------------------------
// Filename: polyfills.cs
//
// Description: The newer .NET pieces the port uses that netstandard2.1 lacks,
// for the netstandard2.1 build (the one Unity's Mono loads). Only that build
// compiles this folder; the .NET 8 and later builds use the runtime's own.
//  - SkipLocalsInitAttribute and UnscopedRefAttribute, which the compiler
//    recognises by name.
//  - NativeMemory, over Marshal.AllocHGlobal.
//  - BitOperations' bit counts, in software.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 04 Dec 2026  Claude          Created, for the netstandard2.1 build.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Module | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Interface |
        AttributeTargets.Constructor | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Event,
        Inherited = false)]
    internal sealed class SkipLocalsInitAttribute : Attribute
    {
    }
}

namespace System.Diagnostics.CodeAnalysis
{
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Parameter | AttributeTargets.Property,
        AllowMultiple = false, Inherited = false)]
    internal sealed class UnscopedRefAttribute : Attribute
    {
    }
}

namespace System.Runtime.InteropServices
{
    /// <summary>The members of .NET 6's NativeMemory the port uses.</summary>
    internal static unsafe class NativeMemory
    {
        public static void* Alloc(nuint byteCount) =>
            (void*)Marshal.AllocHGlobal((nint)(byteCount == 0 ? 1 : byteCount));

        public static void* AllocZeroed(nuint byteCount)
        {
            void* p = Alloc(byteCount);
            Clear(p, byteCount);
            return p;
        }

        public static void Free(void* ptr)
        {
            if (ptr != null)
            {
                Marshal.FreeHGlobal((IntPtr)ptr);
            }
        }

        /// <summary>
        /// Over-allocates by the alignment and keeps the block's own address just below the
        /// aligned one, for AlignedFree. alignment must be a power of two.
        /// </summary>
        public static void* AlignedAlloc(nuint byteCount, nuint alignment)
        {
            nuint total = byteCount + alignment - 1 + (nuint)sizeof(void*);
            byte* block = (byte*)Alloc(total);
            nuint aligned = ((nuint)block + (nuint)sizeof(void*) + alignment - 1) & ~(alignment - 1);
            ((void**)aligned)[-1] = block;
            return (void*)aligned;
        }

        public static void AlignedFree(void* ptr)
        {
            if (ptr != null)
            {
                Free(((void**)ptr)[-1]);
            }
        }

        public static void Clear(void* ptr, nuint byteCount)
        {
            byte* p = (byte*)ptr;
            while (byteCount > uint.MaxValue)
            {
                Unsafe.InitBlockUnaligned(p, 0, uint.MaxValue);
                p += uint.MaxValue;
                byteCount -= uint.MaxValue;
            }
            Unsafe.InitBlockUnaligned(p, 0, (uint)byteCount);
        }
    }
}

namespace System.Numerics
{
    /// <summary>The members of .NET Core 3's BitOperations the port uses, with their results for 0.</summary>
    internal static class BitOperations
    {
        /// <summary>The index of the highest set bit; 0 for 0.</summary>
        public static int Log2(uint value)
        {
            int r = 0;
            if (value >= 1u << 16) { value >>= 16; r += 16; }
            if (value >= 1u << 8) { value >>= 8; r += 8; }
            if (value >= 1u << 4) { value >>= 4; r += 4; }
            if (value >= 1u << 2) { value >>= 2; r += 2; }
            if (value >= 1u << 1) { r += 1; }
            return r;
        }

        public static int LeadingZeroCount(uint value) => value == 0 ? 32 : 31 - Log2(value);

        public static int TrailingZeroCount(uint value) => value == 0 ? 32 : Log2(value & (uint)-(int)value);

        public static int TrailingZeroCount(int value) => TrailingZeroCount((uint)value);
    }
}
