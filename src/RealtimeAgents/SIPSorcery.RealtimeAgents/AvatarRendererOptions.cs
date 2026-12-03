//-----------------------------------------------------------------------------
// Filename: AvatarRendererOptions.cs
//
// Description: The frame size, frame rate and logging for an avatar built on
// AvatarRendererBase.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from GlbAvatarRendererOptions.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents;

/// <summary>
/// Options for an avatar built on <see cref="AvatarRendererBase"/>. An avatar with
/// options of its own can derive from this.
/// </summary>
public class AvatarRendererOptions
{
    /// <summary>
    /// The frame width in pixels; even, for the encoders' 4:2:0 chroma. Default 640.
    /// Drawing time usually grows with the pixel count, so a smaller frame is the first
    /// thing to try on a slow host.
    /// </summary>
    public int Width { get; init; } = 640;

    /// <summary>The frame height in pixels; even. Default 480.</summary>
    public int Height { get; init; } = 480;

    /// <summary>Frames a second, 1 to 60. Default 25.</summary>
    public int FrameRate { get; init; } = 25;

    /// <summary>Logging; none if null.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }

    /// <summary>Throws an <see cref="ArgumentException"/> for a size or rate the renderer can't use.</summary>
    internal void Validate(string paramName)
    {
        if (Width <= 0 || Height <= 0 || Width % 2 != 0 || Height % 2 != 0)
        {
            throw new ArgumentException($"The frame size must be even and positive, not {Width}x{Height}.", paramName);
        }
        if (FrameRate is < 1 or > 60)
        {
            throw new ArgumentException($"The frame rate must be 1 to 60, not {FrameRate}.", paramName);
        }
    }
}
