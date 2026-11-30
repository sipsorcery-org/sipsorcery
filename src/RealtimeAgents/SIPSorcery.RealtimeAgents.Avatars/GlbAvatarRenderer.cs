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
// 30 Nov 2026  Aaron Clauson   Moved onto AvatarRendererBase.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.RealtimeAgents.Avatars.Animation;
using SIPSorcery.RealtimeAgents.Avatars.LipSync;
using SIPSorcery.RealtimeAgents.Avatars.Rendering;
using SIPSorcery.RealtimeAgents.Avatars.Scene;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.RealtimeAgents.Avatars;

/// <summary>
/// Draws a <see cref="GlbAvatarModel"/> as a video source and moves its mouth with
/// the voice it's given.
/// </summary>
/// <remarks>
/// <para>
/// The lip sync is reactive (<see cref="AvatarRendererBase.PacesAudioInternally"/> is
/// false): each window of audio sets the mouth straight away, its loudness opening the
/// mouth and its brightness (zero-crossing rate) choosing between an open "aa" and a
/// spread "ee", so it works with any voice and needs no phoneme timings. The mouth eases
/// open and shut rather than snapping. Blinking and a gentle breathing sway keep the
/// face from looking frozen.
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
public sealed class GlbAvatarRenderer : AvatarRendererBase
{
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

    /// <summary>Creates a renderer for a model; it draws nothing until <see cref="AvatarRendererBase.StartVideo"/>.</summary>
    /// <param name="model">The avatar, which any number of renderers can share.</param>
    /// <param name="encoder">
    /// The video encoder, which this renderer owns and disposes; its supported formats
    /// are the ones offered. Null for raw frames only (<see cref="AvatarRendererBase.OnVideoSourceRawSample"/>).
    /// </param>
    /// <param name="options">Frame size, frame rate and logging; the defaults if null.</param>
    public GlbAvatarRenderer(GlbAvatarModel model, IVideoEncoder? encoder, AvatarRendererOptions? options = null)
        : base(encoder, VideoPixelFormatsEnum.Bgra, options)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));

        var skinned = model.Skinned;
        _evaluator = new PoseEvaluator(skinned);
        _visemes = new VisemeMapper(skinned);
        _liveness = new LivenessAnimator(skinned);
        _frame = new Framebuffer(Width, Height);

        if (model.FacesAway)
        {
            _pose.ModelTransform = Matrix4x4.CreateRotationY(MathF.PI);
        }
        RestorePose();

        // Both shots are framed on the rest pose: the face (the centre of the mesh with
        // the morph targets) for talking, the whole body for actions.
        var rest = _evaluator.Evaluate(_pose);
        float aspect = (float)Width / Height;
        _faceCamera = FaceCamera(skinned, rest, aspect);
        _bodyCamera = Camera.FrameModel(rest, aspect);
    }

    /// <summary>The model this renderer draws.</summary>
    public GlbAvatarModel Model => _model;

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
    public override void BeginSpeech()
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
    public override void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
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
    /// <remarks>The mouth buffers nothing, so this is also what <see cref="AvatarRendererBase.AbortSpeech"/> does.</remarks>
    public override void EndSpeech()
    {
        lock (_mouthLock)
        {
            _speaking = false;
            _mouthTarget = VisemeWeights.Silent;
        }
    }

    // --- The frame ---------------------------------------------------------------------

    /// <inheritdoc/>
    protected override byte[] DrawFrame(TimeSpan sinceLastFrame)
    {
        long start = Stopwatch.GetTimestamp();
        double dt = sinceLastFrame.TotalSeconds;

        UpdateBodyAndCamera(start * TicksToSeconds, dt, out var camera);
        UpdateMouth(start, dt);

        _frame.Clear(BACKGROUND_R, BACKGROUND_G, BACKGROUND_B, 255);
        _rasterizer.Render(_evaluator.Evaluate(_pose), camera, _frame);
        return _frame.Color;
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
            Logger.LogDebug("Avatar {Model} action {Name} started.", _model.Name, queued.Name);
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
