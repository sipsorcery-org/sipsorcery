//-----------------------------------------------------------------------------
// Filename: GlbAvatarRenderer.cs
//
// Description: An IAvatarRenderer that draws a glTF/GLB/VRM avatar on the CPU, in
// process: no GPU, game engine or native libraries. The model stays resident and
// each frame only re-poses and re-rasterizes it, the rasterizer spread across the
// cores, which makes skeletal animation, morph-target lip sync and idle liveness
// affordable on a CPU-only host.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from maxheadroom's FastGlbAvatarRenderer.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.RealtimeAgents.GlbAvatar.Animation;
using SIPSorcery.RealtimeAgents.GlbAvatar.LipSync;
using SIPSorcery.RealtimeAgents.GlbAvatar.Rendering;
using SIPSorcery.RealtimeAgents.GlbAvatar.Scene;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.RealtimeAgents.GlbAvatar;

/// <summary>
/// Draws a <see cref="GlbAvatarModel"/> as a video source and moves its mouth with
/// the voice it's given.
/// </summary>
/// <remarks>
/// <para>
/// The lip sync is reactive (<see cref="PacesAudioInternally"/> is false): each
/// window of audio sets the mouth straight away, its loudness opening the mouth and
/// its brightness (zero-crossing rate) choosing between an open "aa" and a spread
/// "ee", so it works with any voice and needs no phoneme timings. The mouth eases
/// open and shut rather than snapping. Blinking and a gentle breathing sway keep
/// the face from looking frozen.
/// </para>
/// <para>
/// <see cref="TriggerAction"/> plays one of the model's VRM Animation clips: the
/// camera pulls back from the face to the whole body, the clip plays once, and the
/// camera comes back in.
/// </para>
/// <para>
/// Frames are BGRA, which every SIPSorcery video encoder takes. The renderer owns
/// the encoder and disposes it.
/// </para>
/// </remarks>
public sealed class GlbAvatarRenderer : IAvatarRenderer
{
    private const int VIDEO_SAMPLING_RATE = 90000;

    // The mouth opens fast and closes a little slower, as a real one does.
    private const double MOUTH_ATTACK_SECONDS = 0.025;
    private const double MOUTH_RELEASE_SECONDS = 0.08;

    // Audio arrives in windows of about 20 ms; a gap longer than this, a stall in the
    // voice, shuts the mouth rather than leaving it open on the last window.
    private const double MOUTH_HOLD_SECONDS = 0.12;

    // An action's camera moves between the face and the whole body take this long.
    private const double ZOOM_SECONDS = 0.6;

    // The head's share of the face shot, in metres of the model.
    private const float HEAD_HEIGHT = 0.26f;

    private const byte BACKGROUND_R = 24, BACKGROUND_G = 26, BACKGROUND_B = 34;

    private static readonly double TicksToSeconds = 1.0 / Stopwatch.Frequency;

    private readonly GlbAvatarModel _model;
    private readonly IVideoEncoder? _encoder;
    private readonly ILogger _logger;
    private readonly int _width;
    private readonly int _height;
    private readonly int _frameRate;

    // The pipeline: this renderer's pose of the shared model, drawn into its own frame.
    private readonly Pose _pose = new();
    private readonly PoseEvaluator _evaluator;
    private readonly VisemeMapper _visemes;
    private readonly LivenessAnimator _liveness;
    private readonly AmplitudeLipSyncDriver _lipSync = new();
    private readonly SoftwareRasterizer _rasterizer = new();
    private readonly Framebuffer _frame;
    private readonly Camera _faceCamera;
    private readonly Camera _bodyCamera;

    // The mouth: set by the audio, read by the render loop.
    private readonly object _mouthLock = new();
    private bool _speaking;
    private VisemeWeights _mouthTarget;
    private long _lastPushAt;
    private VisemeWeights _mouth;                  // Eased towards the target; render loop only.

    // Actions: queued by TriggerAction, run by the render loop.
    private enum ActionPhase { Idle, ZoomOut, Play, ZoomIn }

    private sealed record QueuedAction(string Name, VrmaPlayer Player);

    private volatile QueuedAction? _queuedAction;
    private ActionPhase _phase = ActionPhase.Idle;
    private VrmaPlayer? _action;
    private double _actionTime;
    private double _phaseStart;

    // The video source.
    private readonly object _renderLock = new();   // Held while a tick draws and encodes; Dispose waits for it.
    private readonly Timer _timer;
    private List<VideoFormat> _formats;
    private volatile int _codec = -1;              // The negotiated VideoCodecsEnum, or -1.
    private long _lastTickAt;
    private long _lastRawAt;
    private long _lastEncodedAt;
    private volatile bool _started;
    private volatile bool _paused;
    private volatile bool _closed;
    private volatile bool _faulted;
    private bool _disposed;

    // Timings, logged now and then at debug level.
    private int _statFrames;
    private long _statRenderTicks;
    private long _statEncodeTicks;
    private long _statStartedAt;

    /// <summary>Creates a renderer for a model; it draws nothing until <see cref="StartVideo"/>.</summary>
    /// <param name="model">The avatar, which any number of renderers can share.</param>
    /// <param name="encoder">
    /// The video encoder, which this renderer owns and disposes; its supported formats
    /// are the ones offered. Null for raw frames only (<see cref="OnVideoSourceRawSample"/>).
    /// </param>
    /// <param name="options">Frame size, frame rate and logging; the defaults if null.</param>
    public GlbAvatarRenderer(GlbAvatarModel model, IVideoEncoder? encoder, GlbAvatarRendererOptions? options = null)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        options ??= new GlbAvatarRendererOptions();
        if (options.Width <= 0 || options.Height <= 0 || options.Width % 2 != 0 || options.Height % 2 != 0)
        {
            throw new ArgumentException($"The frame size must be even and positive, not {options.Width}x{options.Height}.", nameof(options));
        }
        if (options.FrameRate is < 1 or > 60)
        {
            throw new ArgumentException($"The frame rate must be 1 to 60, not {options.FrameRate}.", nameof(options));
        }

        _encoder = encoder;
        _logger = (options.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger<GlbAvatarRenderer>();
        _width = options.Width;
        _height = options.Height;
        _frameRate = options.FrameRate;
        _formats = encoder?.SupportedFormats.ToList() ?? new List<VideoFormat>();

        var skinned = model.Skinned;
        _evaluator = new PoseEvaluator(skinned);
        _visemes = new VisemeMapper(skinned);
        _liveness = new LivenessAnimator(skinned);
        _frame = new Framebuffer(_width, _height);

        if (model.FacesAway)
        {
            _pose.ModelTransform = Matrix4x4.CreateRotationY(MathF.PI);
        }
        RestorePose();

        // Both shots are framed on the rest pose: the face (the centre of the mesh with
        // the morph targets) for talking, the whole body for actions.
        var rest = _evaluator.Evaluate(_pose);
        float aspect = (float)_width / _height;
        _faceCamera = FaceCamera(skinned, rest, aspect);
        _bodyCamera = Camera.FrameModel(rest, aspect);

        _timer = new Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>The model this renderer draws.</summary>
    public GlbAvatarModel Model => _model;

    /// <summary>The frame width in pixels.</summary>
    public int Width => _width;

    /// <summary>The frame height in pixels.</summary>
    public int Height => _height;

    /// <summary>The actions <see cref="TriggerAction"/> can play.</summary>
    public IReadOnlyList<string> ActionNames => _model.ActionNames;

    /// <summary>
    /// Plays the action a word names: an exact match, else the first action whose
    /// name starts with it, so "clap" plays "Clapping". It starts on the next frame,
    /// or once a running action ends; a second request before then replaces the
    /// first. Safe from any thread.
    /// </summary>
    /// <returns>True if an action matched and was queued.</returns>
    public bool TriggerAction(string word)
    {
        if (!_model.TryFindAction(word, out var name, out var player))
        {
            return false;
        }
        _queuedAction = new QueuedAction(name, player);
        return true;
    }

    // --- The mouth ---------------------------------------------------------------------

    /// <inheritdoc/>
    public bool PacesAudioInternally => false;

    /// <inheritdoc/>
    public void BeginSpeech()
    {
        long now = Stopwatch.GetTimestamp();
        lock (_mouthLock)
        {
            _speaking = true;
            _mouthTarget = VisemeWeights.Silent;
            _lastPushAt = now;
        }
    }

    /// <inheritdoc/>
    public void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        if (pcm16.Length == 0 || sampleRateHz <= 0)
        {
            return;
        }

        float[]? rented = null;
        Span<float> samples = pcm16.Length <= 2048
            ? stackalloc float[pcm16.Length]
            : (rented = ArrayPool<float>.Shared.Rent(pcm16.Length)).AsSpan(0, pcm16.Length);
        try
        {
            for (int i = 0; i < pcm16.Length; i++)
            {
                samples[i] = pcm16[i] / 32768f;
            }
            var target = _lipSync.Analyze(samples, sampleRateHz);

            long now = Stopwatch.GetTimestamp();
            lock (_mouthLock)
            {
                _mouthTarget = target;
                _lastPushAt = now;
            }
        }
        finally
        {
            if (rented != null)
            {
                ArrayPool<float>.Shared.Return(rented);
            }
        }
    }

    /// <inheritdoc/>
    public void EndSpeech()
    {
        lock (_mouthLock)
        {
            _speaking = false;
            _mouthTarget = VisemeWeights.Silent;
        }
    }

    /// <inheritdoc/>
    /// <remarks>The mouth buffers nothing, so this is <see cref="EndSpeech"/>.</remarks>
    public void AbortSpeech() => EndSpeech();

    // --- The video source --------------------------------------------------------------

    /// <inheritdoc/>
    public event EncodedSampleDelegate? OnVideoSourceEncodedSample;

    /// <summary>
    /// Each frame as BGRA, top row first, before it's encoded: a copy the handler can
    /// keep. Nothing is copied while no one listens.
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
            _timer.Change(0, 1000 / _frameRate);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task PauseVideo()
    {
        _paused = true;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task ResumeVideo()
    {
        _paused = false;
        if (_started && !_closed && !_faulted)
        {
            _timer.Change(0, 1000 / _frameRate);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task CloseVideo()
    {
        _closed = true;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        return Task.CompletedTask;
    }

    /// <summary>Stops the video, waiting for a frame being drawn, and disposes the encoder.</summary>
    public void Dispose()
    {
        _closed = true;
        // Waits for a frame still encoding: freeing the encoder under it is a native
        // use-after-free with some encoders.
        lock (_renderLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _timer.Dispose();
            _encoder?.Dispose();
        }
    }

    /// <summary>Draws and sends a frame now, as a timer tick would; for tests.</summary>
    internal void RenderFrame() => Tick(null);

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
            if (_closed)
            {
                return;
            }

            long start = Stopwatch.GetTimestamp();
            double now = start * TicksToSeconds;
            double dt = _lastTickAt == 0 ? 1.0 / _frameRate : Math.Clamp((start - _lastTickAt) * TicksToSeconds, 1e-4, 0.25);
            _lastTickAt = start;

            UpdateBodyAndCamera(now, dt, out var camera);
            UpdateMouth(start, dt);

            _frame.Clear(BACKGROUND_R, BACKGROUND_G, BACKGROUND_B, 255);
            _rasterizer.Render(_evaluator.Evaluate(_pose), camera, _frame);
            long rendered = Stopwatch.GetTimestamp();

            if (raw)
            {
                uint durationMs = _lastRawAt == 0
                    ? (uint)(1000 / _frameRate)
                    : (uint)Math.Round((rendered - _lastRawAt) * TicksToSeconds * 1000);
                _lastRawAt = rendered;
                OnVideoSourceRawSample?.Invoke(durationMs, _width, _height, (byte[])_frame.Color.Clone(), VideoPixelFormatsEnum.Bgra);
            }

            long encoded = rendered;
            if (encode)
            {
                var sample = _encoder!.EncodeVideo(_width, _height, _frame.Color, VideoPixelFormatsEnum.Bgra, (VideoCodecsEnum)codec);
                encoded = Stopwatch.GetTimestamp();
                if (sample != null)
                {
                    // The time that really passed since the last frame, so the video's RTP
                    // clock keeps to the audio's when a tick is skipped.
                    uint duration = _lastEncodedAt == 0
                        ? (uint)(VIDEO_SAMPLING_RATE / _frameRate)
                        : (uint)Math.Round((encoded - _lastEncodedAt) * TicksToSeconds * VIDEO_SAMPLING_RATE);
                    _lastEncodedAt = encoded;
                    OnVideoSourceEncodedSample?.Invoke(duration, sample);
                }
            }

            LogTimings(start, rendered, encoded);
        }
        catch (Exception excp)
        {
            // A failure here recurs on every frame: stop, and say so once.
            _faulted = true;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            _logger.LogError(excp, "The avatar renderer failed; stopping its video.");
            OnVideoSourceError?.Invoke(excp.Message);
        }
        finally
        {
            Monitor.Exit(_renderLock);
        }
    }

    // Eases the mouth towards the shape the latest audio asked for.
    private void UpdateMouth(long now, double dt)
    {
        VisemeWeights target;
        lock (_mouthLock)
        {
            bool fresh = (now - _lastPushAt) * TicksToSeconds < MOUTH_HOLD_SECONDS;
            target = _speaking && fresh ? _mouthTarget : VisemeWeights.Silent;
        }

        double tau = Total(target) >= Total(_mouth) ? MOUTH_ATTACK_SECONDS : MOUTH_RELEASE_SECONDS;
        float alpha = (float)(1.0 - Math.Exp(-dt / tau));
        _mouth = _mouth.LerpTo(target, alpha);
        _visemes.Apply(_pose, _mouth);
    }

    // Idle liveness, or an action: zoom out to the body, play it once, zoom back in.
    private void UpdateBodyAndCamera(double now, double dt, out Camera camera)
    {
        if (_phase == ActionPhase.Idle && Interlocked.Exchange(ref _queuedAction, null) is { } queued)
        {
            _action = queued.Player;
            _phase = ActionPhase.ZoomOut;
            _phaseStart = now;
            _actionTime = 0;
            _liveness.SwayScale = 0f;              // The clip moves the body; liveness only blinks.
            _logger.LogDebug("Avatar action {Name} started.", queued.Name);
        }

        _liveness.Update(_pose, now);

        float zoom = 0f;                           // 0 is the face, 1 the whole body.
        switch (_phase)
        {
            case ActionPhase.ZoomOut:
            {
                double elapsed = now - _phaseStart;
                zoom = Smooth((float)Math.Clamp(elapsed / ZOOM_SECONDS, 0, 1));
                _action!.Apply(_pose, 0f);         // Holds the first pose while the camera pulls back.
                if (elapsed >= ZOOM_SECONDS)
                {
                    _phase = ActionPhase.Play;
                    _actionTime = 0;
                }
                break;
            }
            case ActionPhase.Play:
                zoom = 1f;
                _actionTime += dt;
                _action!.Apply(_pose, (float)Math.Min(_actionTime, _action.Duration));
                if (_actionTime >= _action.Duration)
                {
                    _phase = ActionPhase.ZoomIn;
                    _phaseStart = now;
                }
                break;

            case ActionPhase.ZoomIn:
            {
                double elapsed = now - _phaseStart;
                zoom = Smooth((float)Math.Clamp(1 - elapsed / ZOOM_SECONDS, 0, 1));
                _action!.Apply(_pose, _action.Duration);   // Holds the last pose while the camera comes in.
                if (elapsed >= ZOOM_SECONDS)
                {
                    _phase = ActionPhase.Idle;
                    _action = null;
                    _liveness.SwayScale = 1f;
                    RestorePose();                 // Drops the clip's bones, back to the relaxed arms.
                }
                break;
            }
        }

        camera = Lerp(_faceCamera, _bodyCamera, zoom);
    }

    private void RestorePose()
    {
        _pose.NodeOverrides.Clear();
        foreach (var bone in _model.RestPose)
        {
            _pose.NodeOverrides[bone.Key] = bone.Value;
        }
    }

    private void LogTimings(long start, long rendered, long encoded)
    {
        if (!_logger.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        if (_statStartedAt == 0)
        {
            _statStartedAt = start;
        }
        _statFrames++;
        _statRenderTicks += rendered - start;
        _statEncodeTicks += encoded - rendered;

        double window = (encoded - _statStartedAt) * TicksToSeconds;
        if (window >= 10)
        {
            _logger.LogDebug(
                "Avatar {Name} {Width}x{Height}: {Fps:0.0} fps, {Render:0.0} ms to draw a frame, {Encode:0.0} ms to encode it.",
                _model.Name, _width, _height, _statFrames / window,
                _statRenderTicks * TicksToSeconds * 1000 / _statFrames,
                _statEncodeTicks * TicksToSeconds * 1000 / _statFrames);
            (_statFrames, _statRenderTicks, _statEncodeTicks, _statStartedAt) = (0, 0, 0, 0);
        }
    }

    private static float Total(in VisemeWeights w) => w.Aa + w.Ih + w.Ou + w.Ee + w.Oh;

    private static float Smooth(float t) => t * t * (3f - 2f * t);

    private static Camera Lerp(Camera from, Camera to, float t)
    {
        if (t <= 0f)
        {
            return from;
        }
        if (t >= 1f)
        {
            return to;
        }
        return new Camera
        {
            Position = Vector3.Lerp(from.Position, to.Position, t),
            Target = Vector3.Lerp(from.Target, to.Target, t),
            Up = from.Up,
            FovY = from.FovY,
            Near = Math.Min(from.Near, to.Near),
            Far = Math.Max(from.Far, to.Far),
        };
    }

    // Frames the face, the centre of the mesh carrying the morph targets, or the whole
    // model when there's no such mesh.
    private static Camera FaceCamera(SkinnedModel skinned, AvatarModel posed, float aspect)
    {
        int face = skinned.Meshes.FindIndex(m => m.MorphTargetNames.Length > 0);
        if (face < 0)
        {
            return Camera.FrameModel(posed, aspect);
        }

        var min = new Vector3(float.MaxValue);
        var max = new Vector3(float.MinValue);
        foreach (var primitive in posed.Meshes[face].Primitives)
        {
            foreach (var p in primitive.Positions)
            {
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }
        return Camera.FrameFace(posed, aspect, headHeight: HEAD_HEIGHT, targetOverride: (min + max) * 0.5f);
    }
}
