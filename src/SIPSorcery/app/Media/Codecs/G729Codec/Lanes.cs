//-----------------------------------------------------------------------------
// Filename: Lanes.cs
//
// Description: Vector loads and stores at any offset of a span, for every target framework (the
// Vector<T> span constructor and CopyTo(Span) are not in .NET Framework or .NET Standard).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SIPSorcery.Media.G729Codec
{
    internal static class Lanes
    {
        /// <summary>The vector at source[offset], checked to lie inside source.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Vector<float> load(ReadOnlySpan<float> source, int offset)
        {
            return Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<float, byte>(ref MemoryMarshal.GetReference(source.Slice(offset, Vector<float>.Count))));
        }

        /// <summary>The vector at Unsafe.Add(source, offset), unchecked: the caller has checked the range once.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Vector<float> load(ref float source, int offset)
        {
            return Unsafe.ReadUnaligned<Vector<float>>(ref Unsafe.As<float, byte>(ref Unsafe.Add(ref source, offset)));
        }

        /// <summary>The vector at source[offset], unchecked: for the innermost loops, whose bounds keep it inside source.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Vector<float> load_unchecked(ReadOnlySpan<float> source, int offset)
        {
            return load(ref MemoryMarshal.GetReference(source), offset);
        }

        /// <summary>value into destination[offset], checked to lie inside destination.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void store(Span<float> destination, int offset, Vector<float> value)
        {
            Unsafe.WriteUnaligned(ref Unsafe.As<float, byte>(ref MemoryMarshal.GetReference(destination.Slice(offset, Vector<float>.Count))), value);
        }

        /// <summary>value into destination[offset], checked to lie inside destination.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void store(Span<short> destination, int offset, Vector<short> value)
        {
            Unsafe.WriteUnaligned(ref Unsafe.As<short, byte>(ref MemoryMarshal.GetReference(destination.Slice(offset, Vector<short>.Count))), value);
        }
    }
}
