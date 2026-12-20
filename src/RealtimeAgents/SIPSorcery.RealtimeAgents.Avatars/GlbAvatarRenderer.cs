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
// 01 Dec 2026  Aaron Clauson   SwitchModel, to change the avatar mid-call.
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
/// camera comes back in. <see cref="SwitchModel"/> puts a different model in its place
/// without stopping the video.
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

    // The model asked for last; the one drawn changes over to it on the next frame.
    private volatile GlbAvatarModel _model;

    // The model being drawn, posed and framed: render loop only. A switch builds its
    // replacement off the render loop and hands it over here.
    private ModelScene _scene;
    private ModelScene? _nextScene;

    private readonly AmplitudeLipSyncDriver _lipSync = new();
    private readonly SoftwareRasterizer _rasterizer = new();
    private readonly Framebuffer _frame;

    // The mouth: set by the audio, read by the render loop.
    private readonly object _mouthLock = new();
    private bool _speaking;
    private VisemeWeights _mouthTarget;
    private long _lastPushAt;
    private VisemeWeights _mouth;                  // Eased towards the target; render loop only.

    // Actions: queued by TriggerAction, run by the render loop.
    private enum ActionPhase { Idle, ZoomOut, Play, ZoomIn }

    private sealed record QueuedAction(GlbAvatarModel Model, string Name, VrmaPlayer Player);

    private QueuedAction? _queuedAction;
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
        _scene = new ModelScene(model, (float)Width / Height);
        _frame = new Framebuffer(Width, Height);
    }

    /// <summary>The model this renderer draws, or is about to: the last one given to <see cref="SwitchModel"/>.</summary>
    public GlbAvatarModel Model => _model;

    /// <summary>The actions <see cref="TriggerAction"/> can play.</summary>
    public IReadOnlyList<string> ActionNames => _model.ActionNames;

    /// <summary>
    /// Draws a different model from the next frame on, without stopping the video. A
    /// running or queued action is dropped; the mouth carries on with the voice. Safe
    /// from any thread. The new model is posed and framed on the calling thread, so
    /// the render loop doesn't stall on it.
    /// </summary>
    /// <param name="model">The avatar to draw, which any number of renderers can share.</param>
    public void SwitchModel(GlbAvatarModel model)
    {
        if (model == null)
        {
            throw new ArgumentNullException(nameof(model));
        }

        var scene = new ModelScene(model, (float)Width / Height);
        lock (_mouthLock)
        {
            _model = model;
            _nextScene = scene;
            _queuedAction = null;
        }
        Logger.LogDebug("Avatar switching to model {Model}.", model.Name);
    }

    /// <summary>
    /// Plays the action a word names: an exact match, else the first action whose
    /// name starts with it, so "clap" plays "Clapping". It starts on the next frame,
    /// or once a running action ends; a second request before then replaces the
    /// first. Safe from any thread.
    /// </summary>
    /// <returns>True if an action matched and was queued.</returns>
    public bool TriggerAction(string word)
    {
        lock (_mouthLock)
        {
            var model = _model;
            if (!model.TryFindAction(word, out var name, out var player))
            {
                return false;
            }
            _queuedAction = new QueuedAction(model, name, player);
            return true;
        }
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
        _rasterizer.Render(_scene.Evaluator.Evaluate(_scene.Pose), camera, _frame);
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
        _scene.Visemes.Apply(_scene.Pose, _mouth);
    }

    // A model switch, else idle liveness or an action: zoom out to the body, play it
    // once, zoom back in.
    private void UpdateBodyAndCamera(double now, double dt, out Camera camera)
    {
        QueuedAction? queued = null;
        lock (_mouthLock)
        {
            if (_nextScene != null)
            {
                _scene = _nextScene;
                _nextScene = null;
                _phase = ActionPhase.Idle;         // The old model's action goes with it.
                _action = null;
                Logger.LogDebug("Avatar model {Model} now drawn.", _scene.Model.Name);
            }
            if (_phase == ActionPhase.Idle && _queuedAction != null)
            {
                queued = _queuedAction;
                _queuedAction = null;
            }
        }

        var scene = _scene;
        if (queued != null && queued.Model == scene.Model)
        {
            _action = queued.Player;
            _phase = ActionPhase.ZoomOut;
            _phaseStart = now;
            _actionTime = 0;
            scene.Liveness.SwayScale = 0f;         // The clip moves the body; liveness only blinks.
            Logger.LogDebug("Avatar {Model} action {Name} started.", scene.Model.Name, queued.Name);
        }

        scene.Liveness.Update(scene.Pose, now);

        float zoom = 0f;                           // 0 is the face, 1 the whole body.
        switch (_phase)
        {
            case ActionPhase.ZoomOut:
            {
                double elapsed = now - _phaseStart;
                zoom = Smooth((float)Math.Clamp(elapsed / ZOOM_SECONDS, 0, 1));
                _action!.Apply(scene.Pose, 0f);    // Holds the first pose while the camera pulls back.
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
                _action!.Apply(scene.Pose, (float)Math.Min(_actionTime, _action.Duration));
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
                _action!.Apply(scene.Pose, _action.Duration);   // Holds the last pose while the camera comes in.
                if (elapsed >= ZOOM_SECONDS)
                {
                    _phase = ActionPhase.Idle;
                    _action = null;
                    scene.Liveness.SwayScale = 1f;
                    scene.RestorePose();           // Drops the clip's bones, back to the relaxed arms.
                }
                break;
            }
        }

        camera = Lerp(scene.FaceCamera, scene.BodyCamera, zoom);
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

    /// <summary>
    /// A model as one renderer draws it: its pose, the evaluator, mouth and liveness
    /// that work on that pose, and the two shots, all framed on the rest pose.
    /// </summary>
    private sealed class ModelScene
    {
        public ModelScene(GlbAvatarModel model, float aspect)
        {
            Model = model;
            var skinned = model.Skinned;
            Evaluator = new PoseEvaluator(skinned);
            Visemes = new VisemeMapper(skinned);
            Liveness = new LivenessAnimator(skinned);

            if (model.FacesAway)
            {
                Pose.ModelTransform = Matrix4x4.CreateRotationY(MathF.PI);
            }
            RestorePose();

            // Both shots are framed on the rest pose: the face (what the mouth and eyes
            // move) for talking, the whole body for actions.
            var rest = Evaluator.Evaluate(Pose);
            var faceMorphs = new List<(int Mesh, int Morph)>(Visemes.DrivenMorphs);
            faceMorphs.AddRange(Liveness.DrivenMorphs);
            FaceCamera = FrameFace(skinned, rest, aspect, faceMorphs);
            BodyCamera = Camera.FrameModel(rest, aspect);
        }

        public GlbAvatarModel Model { get; }

        public Pose Pose { get; } = new();

        public PoseEvaluator Evaluator { get; }

        public VisemeMapper Visemes { get; }

        public LivenessAnimator Liveness { get; }

        public Camera FaceCamera { get; }

        public Camera BodyCamera { get; }

        public void RestorePose()
        {
            Pose.NodeOverrides.Clear();
            foreach (var bone in Model.RestPose)
            {
                Pose.NodeOverrides[bone.Key] = bone.Value;
            }
        }

        // Frames the face: the centre of the primitives the mouth and blink morphs move.
        // Where those are the whole body (one primitive for everything), the centre of
        // the vertices they move instead. With no such morphs, the centre of the first
        // mesh with morph targets, or the whole model when there's none.
        private static Camera FrameFace(SkinnedModel skinned, AvatarModel posed, float aspect, IReadOnlyList<(int Mesh, int Morph)> faceMorphs)
        {
            if (FaceBounds(skinned, posed, faceMorphs) is { } target)
            {
                return Camera.FrameFace(posed, aspect, headHeight: HEAD_HEIGHT, targetOverride: target);
            }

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

        // The centre of the face, from what the face morphs move: null if they move nothing.
        private static Vector3? FaceBounds(SkinnedModel skinned, AvatarModel posed, IReadOnlyList<(int Mesh, int Morph)> faceMorphs)
        {
            // How far each primitive's vertices move: a primitive moving less than a
            // thousandth of the most any moves (a body sharing the face's mesh, whose
            // deltas are rounding) isn't part of the face.
            var moved = new Dictionary<(int Mesh, int Primitive), float>();
            float most = 0f;
            foreach (var (m, morph) in faceMorphs)
            {
                var primitives = skinned.Meshes[m].Primitives;
                for (int p = 0; p < primitives.Count; p++)
                {
                    if (morph >= primitives[p].Morphs.Length) continue;
                    float largest = 0f;
                    foreach (var delta in primitives[p].Morphs[morph].PositionDeltas)
                        largest = MathF.Max(largest, delta.LengthSquared());
                    moved[(m, p)] = MathF.Max(moved.GetValueOrDefault((m, p)), largest);
                    most = MathF.Max(most, largest);
                }
            }
            if (most <= 0f) return null;

            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var ((m, p), largest) in moved)
            {
                if (largest < most * 1e-6f) continue;   // Squared lengths: a thousandth.
                foreach (var position in posed.Meshes[m].Primitives[p].Positions)
                {
                    min = Vector3.Min(min, position);
                    max = Vector3.Max(max, position);
                }
            }
            if (max.Y - min.Y <= 3f * HEAD_HEIGHT)
            {
                return (min + max) * 0.5f;
            }

            // The face is part of a primitive much bigger than a head: centre on the
            // vertices that move, at the depth of the model's centre.
            min = new Vector3(float.MaxValue);
            max = new Vector3(float.MinValue);
            foreach (var (m, morph) in faceMorphs)
            {
                var primitives = skinned.Meshes[m].Primitives;
                for (int p = 0; p < primitives.Count; p++)
                {
                    if (morph >= primitives[p].Morphs.Length) continue;
                    var deltas = primitives[p].Morphs[morph].PositionDeltas;
                    var positions = posed.Meshes[m].Primitives[p].Positions;
                    for (int v = 0; v < deltas.Length && v < positions.Length; v++)
                    {
                        if (deltas[v].LengthSquared() < most * 1e-6f) continue;
                        min = Vector3.Min(min, positions[v]);
                        max = Vector3.Max(max, positions[v]);
                    }
                }
            }
            var centre = (min + max) * 0.5f;
            return new Vector3(centre.X, centre.Y, posed.BoundsCenter.Z);
        }
    }
}
