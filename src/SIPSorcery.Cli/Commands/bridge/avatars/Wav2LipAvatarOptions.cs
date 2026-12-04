//-----------------------------------------------------------------------------
// Filename: Wav2LipAvatarOptions.cs
//
// Description: What a Wav2LipAvatarRenderer is made from: the model, the face
// photo and where the face is in it, and optionally the eyes (for blinking) and
// a matte (to put the figure over a background of the app's own).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 01 Dec 2026  Aaron Clauson   Created, from the environment variables the
//                              WebRTCMaxHeadroom Wav2Lip head read.
// 02 Dec 2026  Aaron Clauson   Back in WebRTCMaxHeadroom with the renderer.
// 04 Dec 2026  Aaron Clauson   Copied into the CLI from examples/RealtimeAgents/WebRTCMaxWav2Lip
//                              for the agent --avatar.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace SIPSorcery.Cli.Commands.Bridge;

/// <summary>
/// The model, the photo and the photo's geometry for a <see cref="Wav2LipAvatarRenderer"/>.
/// Positions are in the renderer's 640x480 frame, which the photo is stretched to.
/// </summary>
public sealed class Wav2LipAvatarOptions
{
    /// <summary>The Wav2Lip model as ONNX: wav2lip_gan.onnx, or the plainer wav2lip.onnx.</summary>
    public required string ModelPath { get; init; }

    /// <summary>
    /// The face: a front-facing photo, mouth closed and in view. JPEG, PNG or WebP. It's
    /// stretched to the 640x480 frame, so a 4:3 photo keeps its shape.
    /// </summary>
    public required string PersonaPath { get; init; }

    /// <summary>
    /// Where the face is, from the eyebrows to the chin and cheek to cheek. Wav2Lip sees
    /// this box as a 96x96 square and redraws its lower half, so a box that's roughly
    /// square and snug to the face works best.
    /// </summary>
    public required SKRectI FaceBox { get; init; }

    /// <summary>
    /// The eyes, for blinking: the skin just above each is stretched down over it. None
    /// means no blinking.
    /// </summary>
    public IReadOnlyList<SKRectI> Eyes { get; init; } = Array.Empty<SKRectI>();

    /// <summary>
    /// Optional: a grayscale matte of the figure, white on a black background, so that the
    /// figure can be drawn over a background of the app's own
    /// (<see cref="Wav2LipAvatarRenderer.DrawBackground"/>). It's made for a
    /// head-and-shoulders portrait: weak alpha is boosted and the shoulders are filled down
    /// to the bottom of the frame. Null draws the whole photo.
    /// </summary>
    public string MattePath { get; init; }

    /// <summary>Logging; none if null.</summary>
    public ILoggerFactory LoggerFactory { get; init; }

    /// <summary>
    /// A face box from "top,bottom,left,right" in pixels, Wav2Lip's own order (y1,y2,x1,x2).
    /// Null for null or empty text.
    /// </summary>
    /// <exception cref="FormatException">The text isn't four whole numbers.</exception>
    public static SKRectI? ParseFaceBox(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        var n = ParseNumbers(text, 4, "top,bottom,left,right");
        return new SKRectI(n[2], n[0], n[3], n[1]);
    }

    /// <summary>
    /// Eyes from "x,y,width,height" in pixels, several separated by ';'. Empty for null or
    /// empty text.
    /// </summary>
    /// <exception cref="FormatException">An eye isn't four whole numbers.</exception>
    public static IReadOnlyList<SKRectI> ParseEyes(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? Array.Empty<SKRectI>()
            : text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(eye =>
                {
                    var n = ParseNumbers(eye, 4, "x,y,width,height");
                    return SKRectI.Create(n[0], n[1], n[2], n[3]);
                })
                .ToArray();

    /// <summary>
    /// Checks the options as the renderer will, so an app can find a mistake before its
    /// first call.
    /// </summary>
    /// <exception cref="ArgumentException">A path is missing, or a box is empty or outside the 640x480 frame.</exception>
    public void Validate()
    {
        const int width = Wav2LipAvatarRenderer.WIDTH, height = Wav2LipAvatarRenderer.HEIGHT;
        if (string.IsNullOrWhiteSpace(ModelPath))
        {
            throw new ArgumentException("The options need the model's path.", nameof(ModelPath));
        }
        if (string.IsNullOrWhiteSpace(PersonaPath))
        {
            throw new ArgumentException("The options need the face photo's path.", nameof(PersonaPath));
        }

        var frame = new SKRectI(0, 0, width, height);
        if (FaceBox.Width < 16 || FaceBox.Height < 16 || !frame.Contains(FaceBox))
        {
            throw new ArgumentException(
                $"The face box {FaceBox} must be at least 16x16 and inside the {width}x{height} frame.", nameof(FaceBox));
        }
        foreach (var eye in Eyes ?? Array.Empty<SKRectI>())
        {
            if (eye.Width <= 0 || eye.Height <= 0 || !frame.Contains(eye))
            {
                throw new ArgumentException(
                    $"The eye {eye} must have a size and be inside the {width}x{height} frame.", nameof(Eyes));
            }
        }
    }

    private static int[] ParseNumbers(string text, int count, string format)
    {
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != count)
        {
            throw new FormatException($"\"{text}\" isn't {format}.");
        }
        return parts.Select(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value
                : throw new FormatException($"\"{text}\" isn't {format}."))
            .ToArray();
    }
}
