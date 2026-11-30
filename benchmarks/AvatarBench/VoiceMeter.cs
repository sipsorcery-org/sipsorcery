//-----------------------------------------------------------------------------
// Filename: VoiceMeter.cs
//
// Description: The voice as a level meter, the bench's baseline face: a bar that
// opens with the loudness of the audio it's given, as a mouth would, over a strip
// of the last few seconds' levels. Drawn straight into I420, it costs next to
// nothing, so its frames are never late and any offset it shows is the video
// path's own.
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

#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;

namespace AvatarBench;

/// <summary>
/// A reactive mouth (like the cartoon, it shows what it's given at once) that draws
/// the voice's level: the RMS of the audio pushed since the last frame, in dB from
/// -50 dBFS (shut) to 0 dBFS (fully open).
/// </summary>
public sealed class VoiceMeter : demo.IAvatarRenderer
{
    public const int WIDTH = 640;
    public const int HEIGHT = 480;

    private const int FPS = 25;
    private const int VIDEO_SAMPLING_RATE = 90000;
    private const double FLOOR_DB = -50;

    // The "mouth": a bar centred on the frame that grows up and down from a line.
    private const int MOUTH_WIDTH = 320;
    private const int MOUTH_CENTRE_Y = 190;
    private const int MOUTH_SHUT = 8;
    private const int MOUTH_OPEN = 240;

    // The strip: one column a frame, newest on the right, 3.2 s across.
    private const int STRIP_TOP = 370;
    private const int STRIP_HEIGHT = 80;
    private const int COLUMN_WIDTH = 8;
    private const int COLUMNS = WIDTH / COLUMN_WIDTH;

    // Colours as (Y, U, V), BT.601 studio range.
    private static readonly (byte Y, byte U, byte V) Background = (27, 133, 126);   // #0a0c18
    private static readonly (byte Y, byte U, byte V) Mouth = (134, 144, 42);        // #00c8aa
    private static readonly (byte Y, byte U, byte V) Strip = (86, 137, 77);         // #007864
    private static readonly (byte Y, byte U, byte V) Rule = (60, 128, 128);         // grey

    private static readonly ILogger logger = SIPSorcery.LogFactory.CreateLogger<VoiceMeter>();

    private readonly IVideoEncoder _encoder;
    private readonly byte[] _frame = new byte[WIDTH * HEIGHT * 3 / 2];
    private readonly float[] _levels = new float[COLUMNS];
    private readonly object _levelLock = new();
    private readonly object _renderLock = new();   // held while a tick draws and encodes; Dispose waits for it.
    private readonly Timer _timer;
    private List<VideoFormat> _formats;
    private volatile int _codec = -1;              // the negotiated VideoCodecsEnum, or -1.
    private double _sumSquares;
    private int _samples;
    private int _newest;
    private long _lastFrameAt;
    private volatile bool _started;
    private volatile bool _paused;
    private volatile bool _closed;
    private volatile bool _faulted;

    public VoiceMeter(IVideoEncoder encoder)
    {
        _encoder = encoder;
        _formats = encoder.SupportedFormats.ToList();
        _timer = new Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }

    // --- The mouth ---------------------------------------------------------------------

    public bool PacesAudioInternally => false;

    public void BeginSpeech()
    {
    }

    public void PushAudio(ReadOnlySpan<short> pcm16, int sampleRate)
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

    public void EndSpeech()
    {
        lock (_levelLock)
        {
            _sumSquares = 0;
            _samples = 0;
        }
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

    // --- The video source --------------------------------------------------------------

    public event EncodedSampleDelegate? OnVideoSourceEncodedSample;

    public event SourceErrorDelegate? OnVideoSourceError;

#pragma warning disable CS0067 // It only sends encoded frames.
    public event RawVideoSampleDelegate? OnVideoSourceRawSample;

    public event RawVideoSampleFasterDelegate? OnVideoSourceRawSampleFaster;
#pragma warning restore CS0067

    public List<VideoFormat> GetVideoSourceFormats() => _formats;

    public void SetVideoSourceFormat(VideoFormat videoFormat) => _codec = (int)videoFormat.Codec;

    public void RestrictFormats(Func<VideoFormat, bool> filter) => _formats = _formats.Where(filter).ToList();

    public void ForceKeyFrame() => _encoder.ForceKeyFrame();

    public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;

    public bool IsVideoSourcePaused() => _paused;

    public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat) =>
        throw new NotSupportedException("The voice meter draws its own frames.");

    public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage) =>
        throw new NotSupportedException("The voice meter draws its own frames.");

    public Task StartVideo()
    {
        if (!_started)
        {
            _started = true;
            _timer.Change(0, 1000 / FPS);
        }
        return Task.CompletedTask;
    }

    public Task PauseVideo()
    {
        _paused = true;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        return Task.CompletedTask;
    }

    public Task ResumeVideo()
    {
        _paused = false;
        if (_started && !_closed && !_faulted)
        {
            _timer.Change(0, 1000 / FPS);
        }
        return Task.CompletedTask;
    }

    public Task CloseVideo()
    {
        _closed = true;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _closed = true;
        // Waits for a frame still encoding: freeing the encoder under it is a native use-after-free.
        lock (_renderLock)
        {
            _timer.Dispose();
            _encoder.Dispose();
        }
    }

    private void Tick(object? state)
    {
        int codec = _codec;
        if (_closed || _paused || _faulted || codec < 0 || OnVideoSourceEncodedSample == null)
        {
            return;
        }

        // Timer ticks overlap when one runs long; skip rather than queue, as the faces do.
        if (!Monitor.TryEnter(_renderLock))
        {
            return;
        }

        try
        {
            if (_closed)
            {
                return;
            }

            float level = TakeLevel();
            _newest = (_newest + 1) % COLUMNS;
            _levels[_newest] = level;
            Draw(level);

            var encoded = _encoder.EncodeVideo(WIDTH, HEIGHT, _frame, VideoPixelFormatsEnum.I420, (VideoCodecsEnum)codec);
            if (encoded != null)
            {
                // The time that really passed since the last frame, so the video's RTP clock
                // keeps to the audio's when a tick is skipped.
                long now = Stopwatch.GetTimestamp();
                uint duration = _lastFrameAt == 0
                    ? VIDEO_SAMPLING_RATE / FPS
                    : (uint)Math.Round(Stopwatch.GetElapsedTime(_lastFrameAt, now).TotalSeconds * VIDEO_SAMPLING_RATE);
                _lastFrameAt = now;
                OnVideoSourceEncodedSample?.Invoke(duration, encoded);
            }
        }
        catch (Exception excp)
        {
            // An encoder failure recurs on every frame: stop, and say so once.
            _faulted = true;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            logger.LogError(excp, "The voice meter's encoder failed; stopping its video.");
            OnVideoSourceError?.Invoke(excp.Message);
        }
        finally
        {
            Monitor.Exit(_renderLock);
        }
    }

    private void Draw(float level)
    {
        Fill(0, 0, WIDTH, HEIGHT, Background);

        int half = Even((MOUTH_SHUT + level * (MOUTH_OPEN - MOUTH_SHUT)) / 2);
        Fill((WIDTH - MOUTH_WIDTH) / 2, MOUTH_CENTRE_Y - half, MOUTH_WIDTH, half * 2, Mouth);

        Fill(0, STRIP_TOP + STRIP_HEIGHT, WIDTH, 2, Rule);
        for (int i = 0; i < COLUMNS; i++)
        {
            // Oldest on the left: column i shows the level from COLUMNS - 1 - i frames ago.
            float columnLevel = _levels[(_newest + 1 + i) % COLUMNS];
            int height = Even(columnLevel * STRIP_HEIGHT);
            if (height > 0)
            {
                Fill(i * COLUMN_WIDTH, STRIP_TOP + STRIP_HEIGHT - height, COLUMN_WIDTH - 2, height,
                    i == COLUMNS - 1 ? Mouth : Strip);
            }
        }
    }

    private static int Even(float value) => (int)value & ~1;

    /// <summary>Fills a rectangle in all three planes; even coordinates and sizes keep the chroma aligned.</summary>
    private void Fill(int x, int y, int width, int height, (byte Y, byte U, byte V) colour)
    {
        var luma = _frame.AsSpan(0, WIDTH * HEIGHT);
        for (int row = y; row < y + height; row++)
        {
            luma.Slice(row * WIDTH + x, width).Fill(colour.Y);
        }

        int chromaWidth = WIDTH / 2;
        var u = _frame.AsSpan(WIDTH * HEIGHT, WIDTH * HEIGHT / 4);
        var v = _frame.AsSpan(WIDTH * HEIGHT * 5 / 4, WIDTH * HEIGHT / 4);
        for (int row = y / 2; row < (y + height) / 2; row++)
        {
            u.Slice(row * chromaWidth + x / 2, width / 2).Fill(colour.U);
            v.Slice(row * chromaWidth + x / 2, width / 2).Fill(colour.V);
        }
    }
}
