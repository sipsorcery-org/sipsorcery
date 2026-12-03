//-----------------------------------------------------------------------------
// Filename: LookaheadMeterRenderer.cs
//
// Description: The bench's avatar that paces itself. The session hands it the
// voice as fast as it has it, as it would an audio-to-video model, and holds
// the voice back by the lip-sync lead; the meter keeps its own clock from the
// start of each line. It draws the voice meter's bar, opening with the level at
// its playhead, over a strip of the line's levels scrolling past that playhead,
// with what's still to be said already in hand.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Dec 2026  Aaron Clauson   Created, in place of Wav2Lip on the bench.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using SIPSorcery.RealtimeAgents;
using SIPSorceryMedia.Abstractions;

namespace AvatarBench;

/// <summary>
/// A mouth that paces itself (<see cref="PacesAudioInternally"/> is true): the voice meter's
/// counterpart on the session's other path. It keeps the line's levels, one each 40 ms, and
/// plays them on its own clock, which starts with the line.
/// </summary>
/// <remarks>
/// <para>
/// The session gives a face that paces itself the lead as a head start, holding the voice
/// back by it, where it feeds a reactive face (the voice meter) that far ahead of the voice.
/// Both meters draw at next to no cost, so the lead that lines either up with the voice is the
/// video path's own, and the two should agree; a difference is the session's pacing.
/// </para>
/// <para>
/// When the voice runs dry part way (a voice that speaks slower than real time), the playhead
/// waits at the end of what it has and carries on from there, as the session's audio clock
/// does. Once the line has ended it plays out what it holds; cut short, it drops it at once.
/// Frames are I420.
/// </para>
/// </remarks>
public sealed class LookaheadMeterRenderer : AvatarRendererBase
{
    private const int WINDOW_MS = 40;           // A level a window, and a column of the strip.
    private const int PAST_COLUMNS = 25;        // 1 s said, left of the playhead,
    private const int COLUMNS = 75;             // and 2 s still to say, right of it.
    private const double FLOOR_DB = -50;

    // The layout, as fractions of a 640x480 frame: the voice meter's.
    private const double REFERENCE_HEIGHT = 480;
    private const double MOUTH_CENTRE_Y = 190 / REFERENCE_HEIGHT;
    private const double MOUTH_SHUT = 8 / REFERENCE_HEIGHT;
    private const double MOUTH_OPEN = 240 / REFERENCE_HEIGHT;
    private const double STRIP_TOP = 370 / REFERENCE_HEIGHT;
    private const double STRIP_HEIGHT = 80 / REFERENCE_HEIGHT;

    // Colours as (Y, U, V), BT.601 studio range.
    private static readonly (byte Y, byte U, byte V) Background = (27, 133, 126);   // #0a0c18
    private static readonly (byte Y, byte U, byte V) MouthColour = (161, 60, 172);  // #f0a020
    private static readonly (byte Y, byte U, byte V) ComingColour = (89, 94, 150);  // #785010
    private static readonly (byte Y, byte U, byte V) SaidColour = (66, 128, 128);   // grey
    private static readonly (byte Y, byte U, byte V) RuleColour = (110, 128, 128);  // light grey

    private readonly byte[] _frame;
    private readonly float[] _columns = new float[COLUMNS];

    // In pixels, all even so the chroma lines up.
    private readonly int _mouthWidth;
    private readonly int _mouthCentreY;
    private readonly int _mouthShut;
    private readonly int _mouthOpen;
    private readonly int _stripLeft;
    private readonly int _stripTop;
    private readonly int _stripHeight;
    private readonly int _ruleHeight;
    private readonly int _columnWidth;
    private readonly int _barWidth;

    // The line (locked): its levels, its clock, and where the playhead is on it.
    private readonly object _lineLock = new();
    private readonly List<float> _levels = new();
    private readonly Stopwatch _clock = new();
    private double _sumSquares;
    private int _windowFill;
    private bool _allIn = true;                 // The line has ended, or there's none.
    private double _waitedMs;                   // Time the playhead has waited for the voice.
    private double _playheadMs = -1;            // Into the line; below zero before it starts.

    /// <summary>Creates the meter; it draws nothing until <see cref="AvatarRendererBase.StartVideo"/>.</summary>
    /// <param name="encoder">
    /// The video encoder, which the meter owns and disposes. Null for raw frames only.
    /// </param>
    /// <param name="options">Frame size, frame rate and logging; the defaults if null.</param>
    public LookaheadMeterRenderer(IVideoEncoder? encoder, AvatarRendererOptions? options = null)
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

        _columnWidth = Math.Max(2, Even(Width / (double)COLUMNS));
        _stripLeft = Math.Max(0, Even((Width - COLUMNS * _columnWidth) / 2.0));
        _barWidth = _columnWidth > 2 ? _columnWidth - 2 : _columnWidth;
    }

    // --- The mouth ---------------------------------------------------------------------

    /// <summary>It buffers the line and plays it on its own clock: the session pushes the voice as fast as it has it.</summary>
    public override bool PacesAudioInternally => true;

    /// <inheritdoc/>
    public override void BeginSpeech()
    {
        lock (_lineLock)
        {
            ClearLine();
            _allIn = false;
            _waitedMs = 0;
            _playheadMs = -1;
            _clock.Restart();
        }
    }

    /// <inheritdoc/>
    public override void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        int windowSamples = Math.Max(1, sampleRateHz * WINDOW_MS / 1000);
        lock (_lineLock)
        {
            foreach (short s in pcm16)
            {
                _sumSquares += (double)s * s;
                if (++_windowFill >= windowSamples)
                {
                    CloseWindow();
                }
            }
        }
    }

    /// <summary>The line's audio is all in: the meter plays out what it holds, then its mouth shuts.</summary>
    public override void EndSpeech()
    {
        lock (_lineLock)
        {
            if (_windowFill > 0)
            {
                CloseWindow();
            }
            _allIn = true;
        }
    }

    /// <summary>Cut short: what it holds is dropped, and its mouth shuts on the next frame.</summary>
    public override void AbortSpeech()
    {
        lock (_lineLock)
        {
            ClearLine();
            _allIn = true;
        }
    }

    // --- The frame ---------------------------------------------------------------------

    /// <inheritdoc/>
    protected override byte[] DrawFrame(TimeSpan sinceLastFrame)
    {
        int now;
        bool started;
        lock (_lineLock)
        {
            if (_clock.IsRunning)
            {
                double atMs = _clock.Elapsed.TotalMilliseconds - _waitedMs;
                double inHandMs = _levels.Count * (double)WINDOW_MS;
                if (!_allIn && atMs > inHandMs)
                {
                    // The voice hasn't caught up: wait at the end of it, and carry on from there.
                    _waitedMs += atMs - inHandMs;
                    atMs = inHandMs;
                }
                _playheadMs = Math.Max(_playheadMs, atMs);
            }

            started = _playheadMs >= 0;
            now = started ? (int)(_playheadMs / WINDOW_MS) : 0;
            for (int i = 0; i < COLUMNS; i++)
            {
                int index = now - PAST_COLUMNS + i;
                _columns[i] = index >= 0 && index < _levels.Count ? _levels[index] : -1;
            }
        }

        float mouth = started ? Math.Max(0, _columns[PAST_COLUMNS]) : 0;

        Fill(0, 0, Width, Height, Background);

        int half = Even((_mouthShut + mouth * (_mouthOpen - _mouthShut)) / 2.0);
        Fill((Width - _mouthWidth) / 2 & ~1, _mouthCentreY - half, _mouthWidth, half * 2, MouthColour);

        Fill(_stripLeft, _stripTop + _stripHeight, COLUMNS * _columnWidth, _ruleHeight, RuleColour);
        Fill(_stripLeft + PAST_COLUMNS * _columnWidth - _ruleHeight, _stripTop, _ruleHeight, _stripHeight, RuleColour);
        for (int i = 0; i < COLUMNS; i++)
        {
            int height = Even(_columns[i] * _stripHeight);
            if (height > 0)
            {
                var colour = i < PAST_COLUMNS ? SaidColour
                    : i == PAST_COLUMNS && started ? MouthColour
                    : ComingColour;
                Fill(_stripLeft + i * _columnWidth, _stripTop + _stripHeight - height, _barWidth, height, colour);
            }
        }
        return _frame;
    }

    private void ClearLine()
    {
        _levels.Clear();
        _sumSquares = 0;
        _windowFill = 0;
    }

    /// <summary>Adds the window being filled as a level, from -50 dBFS (0) to 0 dBFS (1).</summary>
    private void CloseWindow()
    {
        float level = 0;
        if (_sumSquares > 0)
        {
            double db = 20 * Math.Log10(Math.Sqrt(_sumSquares / _windowFill) / 32768);
            level = (float)Math.Clamp(1 - db / FLOOR_DB, 0, 1);
        }
        _levels.Add(level);
        _sumSquares = 0;
        _windowFill = 0;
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
