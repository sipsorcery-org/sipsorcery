//-----------------------------------------------------------------------------
// Filename: Framebuffer.cs
//
// Description: Part of the pure-managed CPU glTF/GLB/VRM avatar renderer,
// ported from the maxheadroom repo's FastAvatar (AvatarRenderer.Core).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Ported from maxheadroom (src/Max/FastAvatar). BGRA,
//                              so a frame goes to the encoder as it is.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Runtime.InteropServices;

namespace SIPSorcery.RealtimeAgents.GlbAvatar.Rendering;

/// <summary>
/// A CPU-side colour + depth buffer. Colour is tightly packed BGRA bytes, the
/// layout the video encoders take as it is; depth is a separate float plane.
/// </summary>
internal sealed class Framebuffer
{
    public int Width { get; }
    public int Height { get; }

    /// <summary>BGRA8, row-major, top-left origin. Length = Width * Height * 4.</summary>
    public byte[] Color { get; }

    /// <summary>Depth buffer in NDC z; smaller is nearer. Cleared to +inf.</summary>
    public float[] Depth { get; }

    public Framebuffer(int width, int height)
    {
        Width = width;
        Height = height;
        Color = new byte[width * height * 4];
        Depth = new float[width * height];
    }

    public void Clear(byte r, byte g, byte b, byte a)
    {
        // Fill colour as packed uint (BGRA in memory, little-endian) and depth in one pass each.
        uint packed = (uint)(b | (g << 8) | (r << 16) | (a << 24));
        MemoryMarshal.Cast<byte, uint>(Color.AsSpan()).Fill(packed);
        Depth.AsSpan().Fill(float.PositiveInfinity);
    }
}
