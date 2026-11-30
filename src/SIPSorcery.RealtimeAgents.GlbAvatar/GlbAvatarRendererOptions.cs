//-----------------------------------------------------------------------------
// Filename: GlbAvatarRendererOptions.cs
//
// Description: Frame size, frame rate and logging for a GlbAvatarRenderer.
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

using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents.GlbAvatar;

/// <summary>Options for a <see cref="GlbAvatarRenderer"/>.</summary>
public sealed class GlbAvatarRendererOptions
{
    /// <summary>
    /// The frame width in pixels; even, for the encoders' 4:2:0 chroma. Default 640.
    /// Rendering time grows with the pixel count, so a smaller frame is the first
    /// thing to try on a slow host.
    /// </summary>
    public int Width { get; init; } = 640;

    /// <summary>The frame height in pixels; even. Default 480.</summary>
    public int Height { get; init; } = 480;

    /// <summary>Frames a second, 1 to 60. Default 25.</summary>
    public int FrameRate { get; init; } = 25;

    /// <summary>Logging; none if null.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }
}
