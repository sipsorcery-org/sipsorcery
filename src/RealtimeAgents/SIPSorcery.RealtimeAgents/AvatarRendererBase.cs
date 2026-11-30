//-----------------------------------------------------------------------------
// Filename: AvatarRendererBase.cs
//
// Description: The video-source half of an in-process avatar, for anyone
// writing their own: a frame timer, a skip-if-busy render lock, encoding with
// the negotiated codec, RTP durations from the time that really passed,
// stopping once on a failure, and a Dispose that waits for the frame being
// drawn. A subclass draws the frames and moves the mouth.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the four avatars (the
//                              WebRTCMaxHeadroom cartoon and Wav2Lip head, the
//                              VRM renderer and the bench's voice meter) that
//                              each had their own copy.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.RealtimeAgents;

/// <summary>
/// A base for an in-process avatar. It is the video source; a subclass draws the frames
/// (<see cref="DrawFrame"/>) and moves the mouth (the <see cref="IAvatarMouth"/> members).
/// </summary>
/// <remarks>
/// <para>
/// A timer asks for a frame <see cref="FrameRate"/> times a second while someone wants
/// the video: an <see cref="OnVideoSourceEncodedSample"/> subscriber once a codec has
/// been negotiated (<see cref="SetVideoSourceFormat"/>), or an
/// <see cref="OnVideoSourceRawSample"/> one. Each frame is encoded with the negotiated
/// codec and sent with an RTP duration measured from the time that really passed since
/// the last, so the video keeps to the audio's clock when a frame is late.
/// </para>
/// <para>
/// A frame that takes longer than its slot (a slow encoder, a big model) makes the next
/// tick skip rather than queue behind it. If drawing or encoding throws, the video
/// stops and <see cref="OnVideoSourceError"/> is raised once, since a failure there
/// would recur on every frame. <see cref="Dispose()"/> waits for the frame being drawn
/// before it frees the subclass's resources (<see cref="Dispose(bool)"/>) and then the
/// encoder, so neither is freed under a frame.
/// </para>
/// <para>
/// Threading: <see cref="DrawFrame"/> runs on a timer thread, one call at a time. The
/// session calls the mouth's members from its speech thread while frames are being
/// drawn, so whatever they share with <see cref="DrawFrame"/> needs a lock. The mouth's
/// members must return quickly; leave the drawing to <see cref="DrawFrame"/>.
/// </para>
/// </remarks>
public abstract class AvatarRendererBase : IAvatarRenderer
{
    private const int VIDEO_SAMPLING_RATE = 90000;     // The RTP clock rate for video.

    // The longest gap DrawFrame is told about: after a pause or a stall, animation
    // steps on rather than jumping.
    private const double MAX_FRAME_GAP_SECONDS = 0.25;
    private const double MIN_FRAME_GAP_SECONDS = 0.0001;
    private const double TIMINGS_LOG_SECONDS = 10;

    private static readonly double TicksToSeconds = 1.0 / Stopwatch.Frequency;

    private readonly IVideoEncoder? _encoder;
    private readonly int _frameLength;
    private readonly object _renderLock = new();       // Held while a tick draws and encodes; Dispose waits for it.
    private readonly Timer _timer;
    private List<VideoFormat> _formats;
    private volatile int _codec = -1;                  // The negotiated VideoCodecsEnum, or -1.
    private long _lastDrawnAt;
    private long _lastRawAt;
    private long _lastEncodedAt;
    private volatile bool _started;
    private volatile bool _paused;
    private volatile bool _closed;
    private volatile bool _faulted;
    private bool _disposed;

    // Timings, logged now and then at debug level.
    private int _statFrames;
    private long _statDrawTicks;
    private long _statEncodeTicks;
    private long _statStartedAt;

    /// <summary>Sets up the video source; nothing is drawn until <see cref="StartVideo"/>.</summary>
    /// <param name="encoder">
    /// The video encoder, which the renderer owns and disposes; its supported formats are
    /// the ones offered. Null for raw frames only (<see cref="OnVideoSourceRawSample"/>).
    /// </param>
    /// <param name="pixelFormat">The layout of the frames <see cref="DrawFrame"/> returns.</param>
    /// <param name="options">Frame size, frame rate and logging; the defaults if null.</param>
    /// <exception cref="ArgumentException">The size or rate is out of range, or the pixel format unknown.</exception>
    protected AvatarRendererBase(IVideoEncoder? encoder, VideoPixelFormatsEnum pixelFormat, AvatarRendererOptions? options = null)
    {
        options ??= new AvatarRendererOptions();
        options.Validate(nameof(options));

        _encoder = encoder;
        Width = options.Width;
        Height = options.Height;
        FrameRate = options.FrameRate;
        PixelFormat = pixelFormat;
        _frameLength = FrameLength(pixelFormat, Width, Height);
        Logger = (options.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger(GetType());
        _formats = encoder?.SupportedFormats.ToList() ?? new List<VideoFormat>();
        _timer = new Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>The frame width in pixels.</summary>
    public int Width { get; }

    /// <summary>The frame height in pixels.</summary>
    public int Height { get; }

    /// <summary>Frames a second.</summary>
    public int FrameRate { get; }

    /// <summary>The layout of the frames, as drawn and as encoded.</summary>
    public VideoPixelFormatsEnum PixelFormat { get; }

    /// <summary>The renderer's logger, under the subclass's name.</summary>
    protected ILogger Logger { get; }

    /// <summary>
    /// Draws the next frame. Called on a timer thread, one call at a time, only while
    /// someone wants the video.
    /// </summary>
    /// <param name="sinceLastFrame">
    /// The time since the last frame was drawn, for moving animation on: one frame's
    /// interval for the first, and at most 250 ms after a pause or a stall.
    /// </param>
    /// <returns>
    /// The frame, <see cref="Width"/> by <see cref="Height"/> in <see cref="PixelFormat"/>,
    /// top row first. The subclass owns it and can reuse it for the next frame; it isn't
    /// kept. Null to send nothing this tick, when there's nothing new to show.
    /// </returns>
    protected abstract byte[]? DrawFrame(TimeSpan sinceLastFrame);

    /// <summary>
    /// Frees the subclass's resources. Called once, from <see cref="Dispose()"/>, after
    /// the last frame has finished and before the encoder is disposed.
    /// </summary>
    /// <param name="disposing">Always true: there's no finalizer.</param>
    protected virtual void Dispose(bool disposing)
    {
    }

    // --- The mouth ---------------------------------------------------------------------

    /// <inheritdoc/>
    /// <remarks>False unless overridden: the session feeds the audio in real time.</remarks>
    public virtual bool PacesAudioInternally => false;

    /// <inheritdoc/>
    public abstract void BeginSpeech();

    /// <inheritdoc/>
    public abstract void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz);

    /// <inheritdoc/>
    public abstract void EndSpeech();

    /// <inheritdoc/>
    /// <remarks>
    /// <see cref="EndSpeech"/> unless overridden, which suits a mouth that buffers
    /// nothing. One that buffers audio must drop it here.
    /// </remarks>
    public virtual void AbortSpeech() => EndSpeech();

    // --- The video source --------------------------------------------------------------

    /// <inheritdoc/>
    public event EncodedSampleDelegate? OnVideoSourceEncodedSample;

    /// <summary>
    /// Each frame before it's encoded, in <see cref="PixelFormat"/>: a copy the handler
    /// can keep. Nothing is copied while no one listens.
    /// </summary>
    public event RawVideoSampleDelegate? OnVideoSourceRawSample;

    /// <inheritdoc/>
    public event SourceErrorDelegate? OnVideoSourceError;

#pragma warning disable CS0067 // Raw frames go out through OnVideoSourceRawSample.
    /// <inheritdoc/>
    public event RawVideoSampleFasterDelegate? OnVideoSourceRawSampleFaster;
#pragma warning restore CS0067

    /// <inheritdoc/>
    public List<VideoFormat> GetVideoSourceFormats() => _formats;

    /// <inheritdoc/>
    public void SetVideoSourceFormat(VideoFormat videoFormat) => _codec = (int)videoFormat.Codec;

    /// <inheritdoc/>
    public void RestrictFormats(Func<VideoFormat, bool> filter) => _formats = _formats.Where(filter).ToList();

    /// <inheritdoc/>
    public void ForceKeyFrame() => _encoder?.ForceKeyFrame();

    /// <inheritdoc/>
    public bool HasEncodedVideoSubscribers() => OnVideoSourceEncodedSample != null;

    /// <inheritdoc/>
    public bool IsVideoSourcePaused() => _paused;

    /// <inheritdoc/>
    public void ExternalVideoSourceRawSample(uint durationMilliseconds, int width, int height, byte[] sample, VideoPixelFormatsEnum pixelFormat) =>
        throw new NotSupportedException("The avatar draws its own frames.");

    /// <inheritdoc/>
    public void ExternalVideoSourceRawSampleFaster(uint durationMilliseconds, RawImage rawImage) =>
        throw new NotSupportedException("The avatar draws its own frames.");

    /// <inheritdoc/>
    public Task StartVideo()
    {
        if (!_started && !_closed)
        {
            _started = true;
            SetTimer(running: true);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task PauseVideo()
    {
        _paused = true;
        SetTimer(running: false);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task ResumeVideo()
    {
        _paused = false;
        if (_started && !_closed && !_faulted)
        {
            SetTimer(running: true);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task CloseVideo()
    {
        _closed = true;
        SetTimer(running: false);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Stops the video, waits for a frame being drawn, then frees the subclass's
    /// resources and the encoder.
    /// </summary>
    public void Dispose()
    {
        _closed = true;
        // Waits for a frame still drawing or encoding: freeing what it uses under it is a
        // native use-after-free with some encoders and graphics libraries.
        lock (_renderLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _timer.Dispose();
            try
            {
                Dispose(true);
            }
            finally
            {
                _encoder?.Dispose();
            }
        }
        GC.SuppressFinalize(this);
    }

    /// <summary>Draws and sends a frame now, as a timer tick would; for tests.</summary>
    internal void RenderNow() => Tick(null);

    private void Tick(object? state)
    {
        int codec = _codec;
        bool encode = _encoder != null && codec >= 0 && OnVideoSourceEncodedSample != null;
        bool raw = OnVideoSourceRawSample != null;
        if (_closed || _paused || _faulted || (!encode && !raw))
        {
            return;
        }

        // Timer ticks overlap when one runs long; skip rather than queue.
        if (!Monitor.TryEnter(_renderLock))
        {
            return;
        }

        try
        {
            if (_closed || _faulted)
            {
                return;
            }

            long start = Stopwatch.GetTimestamp();
            double gap = _lastDrawnAt == 0
                ? 1.0 / FrameRate
                : Math.Clamp((start - _lastDrawnAt) * TicksToSeconds, MIN_FRAME_GAP_SECONDS, MAX_FRAME_GAP_SECONDS);
            _lastDrawnAt = start;

            var frame = DrawFrame(TimeSpan.FromSeconds(gap));
            if (frame == null)
            {
                return;
            }
            if (frame.Length < _frameLength)
            {
                throw new InvalidOperationException(
                    $"The frame was {frame.Length} bytes; {Width}x{Height} {PixelFormat} needs {_frameLength}.");
            }
            long drawn = Stopwatch.GetTimestamp();

            if (raw)
            {
                uint durationMs = _lastRawAt == 0
                    ? (uint)(1000 / FrameRate)
                    : (uint)Math.Round((drawn - _lastRawAt) * TicksToSeconds * 1000);
                _lastRawAt = drawn;
                OnVideoSourceRawSample?.Invoke(durationMs, Width, Height, (byte[])frame.Clone(), PixelFormat);
            }

            long encoded = drawn;
            if (encode && !_closed)                    // A raw handler may have closed or disposed it.
            {
                var sample = _encoder!.EncodeVideo(Width, Height, frame, PixelFormat, (VideoCodecsEnum)codec);
                encoded = Stopwatch.GetTimestamp();
                if (sample != null)
                {
                    // The time that really passed since the last frame, so the video's RTP
                    // clock keeps to the audio's when a tick is skipped.
                    uint duration = _lastEncodedAt == 0
                        ? (uint)(VIDEO_SAMPLING_RATE / FrameRate)
                        : (uint)Math.Max(1, Math.Round((encoded - _lastEncodedAt) * TicksToSeconds * VIDEO_SAMPLING_RATE));
                    _lastEncodedAt = encoded;
                    OnVideoSourceEncodedSample?.Invoke(duration, sample);
                }
            }

            LogTimings(start, drawn, encoded);
        }
        catch (Exception excp)
        {
            // A failure here recurs on every frame: stop, and say so once.
            _faulted = true;
            SetTimer(running: false);
            Logger.LogError(excp, "The avatar renderer failed; stopping its video.");
            OnVideoSourceError?.Invoke(excp.Message);
        }
        finally
        {
            Monitor.Exit(_renderLock);
        }
    }

    private void SetTimer(bool running)
    {
        try
        {
            _timer.Change(running ? 0 : Timeout.Infinite, running ? 1000 / FrameRate : Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // Disposed, so stopped for good.
        }
    }

    private void LogTimings(long start, long drawn, long encoded)
    {
        if (!Logger.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        if (_statStartedAt == 0)
        {
            _statStartedAt = start;
        }
        _statFrames++;
        _statDrawTicks += drawn - start;
        _statEncodeTicks += encoded - drawn;

        double window = (encoded - _statStartedAt) * TicksToSeconds;
        if (window >= TIMINGS_LOG_SECONDS)
        {
            Logger.LogDebug(
                "Avatar {Width}x{Height}: {Fps:0.0} fps, {Draw:0.0} ms to draw a frame, {Encode:0.0} ms to encode it.",
                Width, Height, _statFrames / window,
                _statDrawTicks * TicksToSeconds * 1000 / _statFrames,
                _statEncodeTicks * TicksToSeconds * 1000 / _statFrames);
            (_statFrames, _statDrawTicks, _statEncodeTicks, _statStartedAt) = (0, 0, 0, 0);
        }
    }

    private static int FrameLength(VideoPixelFormatsEnum pixelFormat, int width, int height) => pixelFormat switch
    {
        VideoPixelFormatsEnum.Bgra or VideoPixelFormatsEnum.Rgba => width * height * 4,
        VideoPixelFormatsEnum.Bgr or VideoPixelFormatsEnum.Rgb => width * height * 3,
        VideoPixelFormatsEnum.I420 or VideoPixelFormatsEnum.NV12 => width * height * 3 / 2,
        _ => throw new ArgumentException($"Unknown pixel format {pixelFormat}.", nameof(pixelFormat)),
    };
}
