//-----------------------------------------------------------------------------
// Filename: VoiceMeterRenderer.cs
//
// Description: The voice as a level meter: a bar that opens with the loudness
// of the audio it's given, as a mouth would, over a strip of the last few
// seconds' levels. Drawn straight into I420, it costs next to nothing, so its
// frames are never late: a baseline for judging another avatar's sync, a face
// for an agent that hasn't got one, or a starting point for writing your own
// on AvatarRendererBase.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, in the avatar bench.
// 30 Nov 2026  Aaron Clauson   Moved into the Avatars package, onto
//                              AvatarRendererBase, at any frame size.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.RealtimeAgents.Avatars;

/// <summary>
/// A reactive mouth (<see cref="AvatarRendererBase.PacesAudioInternally"/> is false) that
/// draws the voice's level: the RMS of the audio pushed since the last frame, from
/// -50 dBFS (shut) to 0 dBFS (fully open), over a strip of the last 80 frames' levels
/// (3.2 s at 25 fps).
/// </summary>
/// <remarks>
/// It takes next to no time to draw, so any offset it shows from the voice belongs to the
/// video path (encoder, network, the viewer's jitter buffer), not the avatar. Frames are
/// I420.
/// </remarks>
public sealed class VoiceMeterRenderer : AvatarRendererBase
{
    private const double FLOOR_DB = -50;
    private const int STRIP_COLUMNS = 80;

    // The layout, as fractions of a 640x480 frame.
    private const double REFERENCE_HEIGHT = 480;
    private const double MOUTH_CENTRE_Y = 190 / REFERENCE_HEIGHT;
    private const double MOUTH_SHUT = 8 / REFERENCE_HEIGHT;
    private const double MOUTH_OPEN = 240 / REFERENCE_HEIGHT;
    private const double STRIP_TOP = 370 / REFERENCE_HEIGHT;
    private const double STRIP_HEIGHT = 80 / REFERENCE_HEIGHT;

    // Colours as (Y, U, V), BT.601 studio range.
    private static readonly (byte Y, byte U, byte V) Background = (27, 133, 126);   // #0a0c18
    private static readonly (byte Y, byte U, byte V) MouthColour = (134, 144, 42);  // #00c8aa
    private static readonly (byte Y, byte U, byte V) StripColour = (86, 137, 77);   // #007864
    private static readonly (byte Y, byte U, byte V) RuleColour = (60, 128, 128);   // grey

    private readonly byte[] _frame;
    private readonly float[] _levels;
    private readonly object _levelLock = new();

    // In pixels, all even so the chroma lines up.
    private readonly int _mouthWidth;
    private readonly int _mouthCentreY;
    private readonly int _mouthShut;
    private readonly int _mouthOpen;
    private readonly int _stripTop;
    private readonly int _stripHeight;
    private readonly int _ruleHeight;
    private readonly int _columnWidth;
    private readonly int _barWidth;

    private double _sumSquares;
    private int _samples;
    private int _newest;

    /// <summary>Creates a voice meter; it draws nothing until <see cref="AvatarRendererBase.StartVideo"/>.</summary>
    /// <param name="encoder">
    /// The video encoder, which the meter owns and disposes. Null for raw frames only.
    /// </param>
    /// <param name="options">Frame size, frame rate and logging; the defaults if null.</param>
    public VoiceMeterRenderer(IVideoEncoder? encoder, AvatarRendererOptions? options = null)
        : base(encoder, VideoPixelFormatsEnum.I420, options)
    {
        _frame = new byte[Width * Height * 3 / 2];

        _mouthWidth = Even(Width / 2);
        _mouthCentreY = Even(Height * MOUTH_CENTRE_Y);
        _mouthShut = Math.Max(4, Even(Height * MOUTH_SHUT));
        _mouthOpen = Math.Max(_mouthShut, Even(Height * MOUTH_OPEN));
        _stripTop = Even(Height * STRIP_TOP);
        _stripHeight = Math.Max(2, Even(Height * STRIP_HEIGHT));
        _ruleHeight = Math.Max(2, Even(Height / 240.0));

        // One column a frame, newest on the right.
        _columnWidth = Math.Max(2, Even(Width / (double)STRIP_COLUMNS));
        _levels = new float[Math.Max(1, Width / _columnWidth)];
        _barWidth = _columnWidth > 2 ? _columnWidth - 2 : _columnWidth;
    }

    // --- The mouth ---------------------------------------------------------------------

    /// <inheritdoc/>
    public override void BeginSpeech()
    {
    }

    /// <inheritdoc/>
    public override void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        double sum = 0;
        foreach (short s in pcm16)
        {
            sum += (double)s * s;
        }
        lock (_levelLock)
        {
            _sumSquares += sum;
            _samples += pcm16.Length;
        }
    }

    /// <inheritdoc/>
    public override void EndSpeech()
    {
        lock (_levelLock)
        {
            _sumSquares = 0;
            _samples = 0;
        }
    }

    // --- The frame ---------------------------------------------------------------------

    /// <inheritdoc/>
    protected override byte[] DrawFrame(TimeSpan sinceLastFrame)
    {
        float level = TakeLevel();
        _newest = (_newest + 1) % _levels.Length;
        _levels[_newest] = level;

        Fill(0, 0, Width, Height, Background);

        int half = Even((_mouthShut + level * (_mouthOpen - _mouthShut)) / 2.0);
        Fill((Width - _mouthWidth) / 2 & ~1, _mouthCentreY - half, _mouthWidth, half * 2, MouthColour);

        Fill(0, _stripTop + _stripHeight, Width, _ruleHeight, RuleColour);
        for (int i = 0; i < _levels.Length; i++)
        {
            // Oldest on the left: column i shows the level from _levels.Length - 1 - i frames ago.
            float columnLevel = _levels[(_newest + 1 + i) % _levels.Length];
            int height = Even(columnLevel * _stripHeight);
            if (height > 0)
            {
                Fill(i * _columnWidth, _stripTop + _stripHeight - height, _barWidth, height,
                    i == _levels.Length - 1 ? MouthColour : StripColour);
            }
        }
        return _frame;
    }

    /// <summary>The level of what was pushed since the last frame (0 when nothing was), and resets it.</summary>
    private float TakeLevel()
    {
        double sumSquares;
        int samples;
        lock (_levelLock)
        {
            (sumSquares, samples) = (_sumSquares, _samples);
            (_sumSquares, _samples) = (0, 0);
        }

        if (samples == 0 || sumSquares == 0)
        {
            return 0;
        }
        double db = 20 * Math.Log10(Math.Sqrt(sumSquares / samples) / 32768);
        return (float)Math.Clamp(1 - db / FLOOR_DB, 0, 1);
    }

    private static int Even(double value) => (int)value & ~1;

    /// <summary>Fills a rectangle in all three planes; even coordinates and sizes keep the chroma aligned.</summary>
    private void Fill(int x, int y, int width, int height, (byte Y, byte U, byte V) colour)
    {
        // Clipped to the frame, so a layout rounding never writes outside it.
        int right = Math.Min(x + width, Width);
        int bottom = Math.Min(y + height, Height);
        x = Math.Max(x, 0);
        y = Math.Max(y, 0);
        if (right <= x || bottom <= y)
        {
            return;
        }
        width = right - x;

        var luma = _frame.AsSpan(0, Width * Height);
        for (int row = y; row < bottom; row++)
        {
            luma.Slice(row * Width + x, width).Fill(colour.Y);
        }

        int chromaWidth = Width / 2;
        var u = _frame.AsSpan(Width * Height, Width * Height / 4);
        var v = _frame.AsSpan(Width * Height * 5 / 4, Width * Height / 4);
        for (int row = y / 2; row < bottom / 2; row++)
        {
            u.Slice(row * chromaWidth + x / 2, width / 2).Fill(colour.U);
            v.Slice(row * chromaWidth + x / 2, width / 2).Fill(colour.V);
        }
    }
}
