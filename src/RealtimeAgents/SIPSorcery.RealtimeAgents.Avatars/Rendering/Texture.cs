//-----------------------------------------------------------------------------
// Filename: Texture.cs
//
// Description: A decoded texture as a plain RGBA byte array, so the rasterizer
// samples it with array indexing and the image decoder's (pooled, disposable)
// image doesn't outlive loading.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Numerics;

namespace SIPSorcery.RealtimeAgents.Avatars.Rendering;

internal sealed class Texture
{
    public Texture(int width, int height, byte[] rgba)
    {
        if (rgba.Length != width * height * 4)
        {
            throw new ArgumentException($"A {width}x{height} RGBA texture needs {width * height * 4} bytes, not {rgba.Length}.", nameof(rgba));
        }
        Width = width;
        Height = height;
        Rgba = rgba;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>RGBA8, row-major, top-left origin.</summary>
    public byte[] Rgba { get; }

    private bool? _hasTransparency;

    /// <summary>True if any texel's alpha is below opaque.</summary>
    public bool HasTransparency => _hasTransparency ??= FindTransparency();

    private bool FindTransparency()
    {
        for (int o = 3; o < Rgba.Length; o += 4)
        {
            if (Rgba[o] != 255)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Nearest-neighbour sample with wrapping, as 0..1 RGBA.</summary>
    public Vector4 SampleNearest(Vector2 uv)
    {
        float u = uv.X - MathF.Floor(uv.X);
        float v = uv.Y - MathF.Floor(uv.Y);
        int px = Math.Clamp((int)(u * Width), 0, Width - 1);
        int py = Math.Clamp((int)(v * Height), 0, Height - 1);
        int o = (py * Width + px) * 4;
        return new Vector4(Rgba[o], Rgba[o + 1], Rgba[o + 2], Rgba[o + 3]) / 255f;
    }
}
