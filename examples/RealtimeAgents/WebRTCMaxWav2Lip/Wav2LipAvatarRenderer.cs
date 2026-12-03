//-----------------------------------------------------------------------------
// Filename: Wav2LipAvatarRenderer.cs
//
// Description: A talking head from one photo, fully IN-PROCESS - a C# port of the
// Python prototype sidecar it was developed against (see git history). Wav2Lip runs via
// onnxruntime (DirectML on any DX12 GPU, CPU fallback), the mel front-end is the
// validated MelSpectrogram port, and the compositing (mouth paste, optional matte,
// blinks) is SkiaSharp. No Python, no WebSocket, no external process.
//
// The photo and its geometry come from Wav2LipAvatarOptions. The face box and eye
// rects are fixed per photo (the Python side detected them with Haar cascades; here
// they're configuration - measure them once for each photo).
//
// Pipeline per 25fps tick (mirrors the sidecar's emitter):
//   mouth <- ONNX(mel window) while speaking, else the precomputed idle mouth
//   frame <- ToBgr( FigureTransform(blink(photo+mouth)) over DrawBackground )
// The three hooks are a subclass's: by default the background is black, the photo is
// drawn as it is and the colours are left alone. MaxWav2LipAvatarRenderer overrides
// them for Max's look.
//
// The mouth advances only as fast as its audio's mel is available (never outruns the
// model's ~200ms look-ahead); the frame advances every tick so silence never freezes
// the scene. Audio arrives via PushAudio - burst-pushed by the agent session since
// PacesAudioInternally is true, and resampled to the model's 16 kHz - and the mel is
// recomputed incrementally on a background task, never on the render thread. The frame
// timer and the encoding are the RealtimeAgents library's AvatarRendererBase.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Moved from WebRTCMaxHeadroom onto AvatarRendererBase.
// 01 Dec 2026  Aaron Clauson   Options instead of environment variables, and hooks
//                              for an app's own look; Max Headroom's went to
//                              WebRTCMaxHeadroom.
// 02 Dec 2026  Aaron Clauson   Back in WebRTCMaxHeadroom: the Wav2LipAvatar library
//                              and its place on the avatar bench are gone.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SIPSorcery.RealtimeAgents;
using SIPSorceryMedia.Abstractions;
using SkiaSharp;

namespace demo;

/// <summary>
/// A photo whose mouth Wav2Lip redraws from the voice. It buffers the voice and paces the
/// mouth itself (<see cref="PacesAudioInternally"/>), so the session pushes audio as fast
/// as it has it. Frames are 640x480 BGR at 25 fps.
/// </summary>
/// <remarks>
/// Subclass it for a look of your own: <see cref="DrawBackground"/> draws behind the figure
/// (seen through the matte), <see cref="FigureTransform"/> moves the figure, and
/// <see cref="ToBgr"/> can grade the finished frame. All three run on the render thread.
/// </remarks>
public class Wav2LipAvatarRenderer : AvatarRendererBase
{
    public const int WIDTH = 640;
    public const int HEIGHT = 480;
    public const int FPS = 25;

    // SkiaSharp 3 removed SKPaint.FilterQuality and SKFilterQuality; sampling is chosen per
    // draw/resize call instead. These are the documented equivalents of the old quality levels.
    private static readonly SKSamplingOptions MediumSampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    private const int IMG_SIZE = 96;              // Wav2Lip face crop.
    private const int MEL_STEP = 16;               // mel columns per inference window.
    private const double MEL_PER_FRAME = 80.0 / FPS;

    // For the static paths (the DirectML binding, the shared model, the matte); an
    // instance logs through the base's Logger.
    private static readonly ILogger logger = SIPSorcery.LogFactory.CreateLogger<Wav2LipAvatarRenderer>();

    // sherpa-onnx (TTS/STT) owns runtimes/win-*/native/onnxruntime.dll: its CPU build needs a
    // newer ORT API than the last DirectML build on NuGet. The csproj ships the DirectML build
    // beside it under this name, and the ORT managed API (used only here) is bound to that file
    // before its first native call.
    private const string DIRECTML_ORT_DLL = "onnxruntime_directml.dll";

    static Wav2LipAvatarRenderer() => UseDirectMLOnnxRuntime();

    private static void UseDirectMLOnnxRuntime()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string rid = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "win-x64",
            Architecture.Arm64 => "win-arm64",
            Architecture.X86 => "win-x86",
            _ => null
        };
        string path = rid == null ? null : Path.Combine(AppContext.BaseDirectory, "runtimes", rid, "native", DIRECTML_ORT_DLL);
        if (path == null || !File.Exists(path))
        {
            logger.LogWarning("No {Dll} in the app's runtimes folder; Wav2Lip falls back to the default onnxruntime.dll.", DIRECTML_ORT_DLL);
            return;
        }

        try
        {
            IntPtr handle = NativeLibrary.Load(path);
            NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly,
                (name, _, _) => name == "onnxruntime" ? handle : IntPtr.Zero);
            // ORT's own resolver would be refused now anyway; this only silences its notice.
            OrtEnv.DisableDllImportResolver = true;
        }
        catch (Exception excp)
        {
            logger.LogWarning(excp, "Could not bind onnxruntime to {Path}; Wav2Lip falls back to the default onnxruntime.dll.", path);
        }
    }

    // Renderers are created per peer connection; the ONNX session (model load + DirectML
    // kernel compilation) is heavy and stateless, so share one per model path for the app's life.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, InferenceSession> _sessions = new();

    /// <summary>The model's execution provider, DirectML or CPU, once it's loaded; null until then.</summary>
    public static string ExecutionProvider { get; private set; }

    private static InferenceSession GetSharedSession(string modelPath) =>
        _sessions.GetOrAdd(Path.GetFullPath(modelPath), path =>
        {
            // DirectML (any DX12 GPU) on Windows; the Linux container uses CPU onnxruntime.
            var so = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
            var provider = "CPU";
            if (OperatingSystem.IsWindows())
            {
                try
                {
                    so.AppendExecutionProvider_DML(0);
                    provider = "DirectML";
                    logger.LogInformation("Wav2Lip (in-process) using the DirectML execution provider.");
                }
                catch (Exception)
                {
                    logger.LogWarning("DirectML unavailable; Wav2Lip runs on CPU (may not hold 25fps).");
                }
            }
            else
            {
                logger.LogInformation("Wav2Lip (in-process) using the CPU execution provider.");
            }
            var session = new InferenceSession(path, so);
            ExecutionProvider = provider;
            return session;
        });

    /// <summary>
    /// Loads the shared model session and runs one dummy inference, so the first connection
    /// doesn't pay the model load + DirectML kernel compilation (~1-2s). Call it at app start.
    /// </summary>
    /// <param name="modelPath">The model the renderers will use, <see cref="Wav2LipAvatarOptions.ModelPath"/>.</param>
    public static Task PreloadAsync(string modelPath) => Task.Run(() =>
    {
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var session = GetSharedSession(modelPath);
            lock (session)   // the DML EP does not support concurrent Run.
            {
                using var _ = session.Run(new[]
                {
                    NamedOnnxValue.CreateFromTensor("mel_spectrogram", new DenseTensor<float>(new[] { 1, 1, MelSpectrogram.NMels, MEL_STEP })),
                    NamedOnnxValue.CreateFromTensor("video_frames", new DenseTensor<float>(new[] { 1, 6, IMG_SIZE, IMG_SIZE })),
                });
            }
            logger.LogInformation("Wav2Lip warmed up in {Ms} ms.", sw.ElapsedMilliseconds);
        }
        catch (Exception excp)
        {
            logger.LogWarning(excp, "Wav2Lip warm-up failed (first connection will be slow).");
        }
    });

    private readonly MelSpectrogram _mel = new();

    // Model.
    private readonly InferenceSession _session;
    private readonly DenseTensor<float> _faceInput;     // [1,6,96,96], constant for a static persona.
    private readonly byte[] _idleMouth;                 // 96x96 BGR from a silence mel.

    // Persona (all fixed per session).
    private readonly SKBitmap _persona;                 // BGRA premultiplied by the repaired matte.
    private readonly float[] _matteAlpha;               // repaired matte, per pixel 0..1 (all 1 with none).
    private readonly (int y1, int y2, int x1, int x2) _faceBox;
    private readonly (int x, int y, int w, int h)[] _eyes;

    // Audio -> mouth state (locked).
    private readonly object _audioLock = new();
    private readonly List<short> _pcm = new();          // the utterance so far, at the model's 16 kHz.
    private StreamingResampler _resampler;              // from the voice's rate, when it isn't 16 kHz.
    private int _utterance;                             // bumped per utterance, so a stale mel refresh is dropped.
    private float[,] _melMatrix;
    private int _melSolidCols;                          // columns whose audio can no longer change.
    private bool _melDirty;
    private bool _melRefreshRunning;
    private volatile bool _speaking;
    private int _mouthFrame = -1;                       // last rendered mouth frame index.
    private byte[] _lastMouth;                          // last live 96x96 BGR mouth.
    private readonly System.Diagnostics.Stopwatch _speechClock = new();   // utterance wall clock.

    // Render loop (the base's timer thread).
    private int _frameIdx;

    /// <param name="encoder">
    /// The encoder for the video, which the renderer owns; its formats are the ones offered.
    /// Null for raw BGR frames only.
    /// </param>
    /// <param name="options">The model, the photo and its geometry.</param>
    /// <exception cref="ArgumentException">The options are incomplete or out of the frame.</exception>
    /// <exception cref="FileNotFoundException">The photo can't be read.</exception>
    public Wav2LipAvatarRenderer(IVideoEncoder encoder, Wav2LipAvatarOptions options)
        : base(encoder, VideoPixelFormatsEnum.Bgr,
            new AvatarRendererOptions { Width = WIDTH, Height = HEIGHT, FrameRate = FPS, LoggerFactory = options?.LoggerFactory })
    {
        if (options == null)
        {
            throw new ArgumentNullException(nameof(options));
        }
        options.Validate();

        var box = options.FaceBox;
        _faceBox = (box.Top, box.Bottom, box.Left, box.Right);
        _eyes = (options.Eyes ?? Array.Empty<SKRectI>()).Select(e => (e.Left, e.Top, e.Width, e.Height)).ToArray();

        _session = GetSharedSession(options.ModelPath);

        // Persona at target size; raw pixels are needed for the model's face crop BEFORE
        // the matte alpha is applied.
        using var raw = SKBitmap.Decode(options.PersonaPath)
            ?? throw new FileNotFoundException($"Could not read persona image {options.PersonaPath}.");
        var personaOpaque = raw.Resize(new SKImageInfo(WIDTH, HEIGHT, SKColorType.Bgra8888, SKAlphaType.Premul),
            MediumSampling);

        _faceInput = BuildFaceInput(personaOpaque, _faceBox);
        _idleMouth = Infer(new float[MelSpectrogram.NMels, MEL_STEP], 0);   // silence mel window.

        // Matte -> repaired alpha, baked into the persona's alpha channel (premultiplied) so
        // one SrcOver draw does the whole figure/background blend, warped and all.
        _matteAlpha = LoadRepairedMatte(options.MattePath);
        _persona = ApplyMatte(personaOpaque, _matteAlpha);
        personaOpaque.Dispose();
    }

    // --- The look: a subclass's -------------------------------------------------------------

    /// <summary>
    /// Draws what's behind the figure, which shows only where the matte lets it through.
    /// Nothing (black) unless overridden. Called once a frame, on the render thread.
    /// </summary>
    /// <param name="canvas">The 640x480 frame, cleared to black.</param>
    /// <param name="frameIndex">Frames drawn so far; at 25 fps, the seconds are this over 25.</param>
    protected virtual void DrawBackground(SKCanvas canvas, int frameIndex)
    {
    }

    /// <summary>
    /// Where the figure goes: a transform from the photo's 640x480 to the frame, to zoom or
    /// sway it. The identity unless overridden. Called once a frame, on the render thread.
    /// </summary>
    /// <param name="frameIndex">Frames drawn so far; at 25 fps, the seconds are this over 25.</param>
    protected virtual SKMatrix FigureTransform(int frameIndex) => SKMatrix.Identity;

    /// <summary>
    /// Converts the finished frame to the BGR that's sent; an override can grade the colours
    /// as it goes. A straight copy unless overridden. Called once a frame, on the render thread.
    /// </summary>
    /// <param name="bgra">The frame, 640x480 BGRA, opaque.</param>
    /// <param name="bgr">Where to write it, 640x480 BGR.</param>
    protected virtual void ToBgr(ReadOnlySpan<byte> bgra, byte[] bgr)
    {
        for (int s = 0, d = 0; d < bgr.Length; s += 4, d += 3)
        {
            bgr[d] = bgra[s];
            bgr[d + 1] = bgra[s + 1];
            bgr[d + 2] = bgra[s + 2];
        }
    }

    // --- The mouth --------------------------------------------------------------------------

    /// <summary>The renderer buffers PCM and paces the mouth itself - burst-push audio.</summary>
    public override bool PacesAudioInternally => true;

    public override void BeginSpeech()
    {
        lock (_audioLock)
        {
            ResetAudio();
            _speechClock.Restart();
            _speaking = true;
        }
    }

    public override void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        if (pcm16.Length == 0)
        {
            return;
        }
        lock (_audioLock)
        {
            if (sampleRateHz == MelSpectrogram.SampleRate)
            {
                foreach (var s in pcm16) { _pcm.Add(s); }
            }
            else
            {
                if (_resampler == null || _resampler.InputRateHz != sampleRateHz)
                {
                    _resampler = new StreamingResampler(sampleRateHz, MelSpectrogram.SampleRate);
                }
                _pcm.AddRange(_resampler.Process(pcm16));
            }
            _melDirty = true;
        }
    }

    /// <summary>The voice has finished; the face goes back to its idle mouth.</summary>
    public override void EndSpeech() => _speaking = false;

    /// <summary>Cut short: drops the buffered audio and goes back to the idle mouth at once.</summary>
    public override void AbortSpeech()
    {
        lock (_audioLock)
        {
            _speaking = false;
            ResetAudio();
        }
    }

    /// <summary>Clears the utterance's audio and mouth state; called under the audio lock.</summary>
    private void ResetAudio()
    {
        _utterance++;
        _pcm.Clear();
        _resampler = null;
        _melMatrix = null;
        _melSolidCols = 0;
        _melDirty = false;
        _mouthFrame = -1;
        _lastMouth = null;
    }

    // --- Render loop --------------------------------------------------------------------

    /// <summary>Draws the next frame on the base's timer thread, one at a time (the DirectML
    /// session crashes with an access violation on a concurrent Run), as BGR.</summary>
    protected override byte[] DrawFrame(TimeSpan sinceLastFrame)
    {
        var bgr = RenderFrame(NextMouth(), _frameIdx);
        _frameIdx++;
        return bgr;
    }

    /// <summary>The mouth for this tick, ANCHORED TO THE UTTERANCE WALL CLOCK. The audio track
    /// is paced in real time, so wall time since BeginSpeech IS the audio timeline; deriving
    /// the mouth frame from it (rather than counting ticks) means slow or dropped render ticks
    /// jump to the correct frame instead of accumulating lip-sync lag. Holds the previous
    /// mouth if its mel isn't ready, else idle. Kicks a background mel refresh when new PCM
    /// is waiting - the O(100ms) recompute never runs on the render thread.</summary>
    private byte[] NextMouth()
    {
        if (!_speaking)
        {
            return _idleMouth;
        }

        // The frame whose audio is sounding now (the session starts playback its AvatarLead
        // after BeginSpeech, which covers the video path's extra latency).
        int target = (int)(_speechClock.ElapsedMilliseconds * FPS / 1000);

        float[,] mel;
        int solid;
        bool wantRefresh;
        lock (_audioLock)
        {
            mel = _melMatrix;
            solid = _melSolidCols;
            wantRefresh = _melDirty && !_melRefreshRunning &&
                          (mel == null || (int)(target * MEL_PER_FRAME) + MEL_STEP > solid);
            if (wantRefresh) { _melRefreshRunning = true; }
        }

        if (wantRefresh)
        {
            _ = Task.Run(RefreshMel);
        }

        if (mel != null)
        {
            // Clamp to the last frame whose mel window is fully within the solid columns.
            int maxFrame = (int)((solid - MEL_STEP) / MEL_PER_FRAME);
            int frame = Math.Min(target, maxFrame);
            if (frame > _mouthFrame)
            {
                _mouthFrame = frame;
                _lastMouth = Infer(mel, (int)(frame * MEL_PER_FRAME));
            }
        }
        return _lastMouth ?? _idleMouth;
    }

    /// <summary>Recomputes the mel of the buffered PCM off the render thread.</summary>
    private void RefreshMel()
    {
        try
        {
            short[] snapshot;
            int utterance;
            lock (_audioLock)
            {
                snapshot = _pcm.ToArray();
                utterance = _utterance;
                _melDirty = false;
            }
            if (snapshot.Length < MelSpectrogram.SampleRate / 10)
            {
                return;   // need some audio before the first mel.
            }
            var mel = _mel.Compute(snapshot);
            lock (_audioLock)
            {
                if (utterance != _utterance)
                {
                    return;   // the utterance ended or was cut short while this ran.
                }
                _melMatrix = mel;
                // Columns near the end were computed against zero padding that more audio
                // would change; only trust the "solid" ones (frame window fully in-signal).
                _melSolidCols = Math.Max(0, (snapshot.Length - 400) / 200);
            }
        }
        catch (Exception excp)
        {
            Logger.LogWarning(excp, "Mel refresh failed.");
        }
        finally
        {
            lock (_audioLock) { _melRefreshRunning = false; }
        }
    }

    /// <summary>Runs the model for the 16-column mel window at <paramref name="startCol"/>;
    /// returns the 96x96 BGR mouth patch.</summary>
    private byte[] Infer(float[,] mel, int startCol)
    {
        var melTensor = new DenseTensor<float>(new[] { 1, 1, MelSpectrogram.NMels, MEL_STEP });
        int cols = mel.GetLength(1);
        for (int m = 0; m < MelSpectrogram.NMels; m++)
        {
            for (int c = 0; c < MEL_STEP; c++)
            {
                melTensor[0, 0, m, c] = startCol + c < cols ? mel[m, startCol + c] : 0f;
            }
        }

        // The DirectML EP does not support concurrent Run calls on a session, and the session
        // is shared app-wide - serialize on it (also guards the startup preload racing us).
        IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results;
        lock (_session)
        {
            results = _session.Run(new[]
            {
                NamedOnnxValue.CreateFromTensor("mel_spectrogram", melTensor),
                NamedOnnxValue.CreateFromTensor("video_frames", _faceInput),
            });
        }
        using var _ = results;
        var pred = results.First().AsTensor<float>();     // [1,3,96,96], BGR planes, 0..1.

        var mouth = new byte[IMG_SIZE * IMG_SIZE * 3];
        for (int y = 0; y < IMG_SIZE; y++)
        {
            for (int x = 0; x < IMG_SIZE; x++)
            {
                int o = (y * IMG_SIZE + x) * 3;
                mouth[o + 0] = (byte)Math.Clamp(pred[0, 0, y, x] * 255f, 0f, 255f);
                mouth[o + 1] = (byte)Math.Clamp(pred[0, 1, y, x] * 255f, 0f, 255f);
                mouth[o + 2] = (byte)Math.Clamp(pred[0, 2, y, x] * 255f, 0f, 255f);
            }
        }
        return mouth;
    }

    // --- Frame composition (port of the sidecar's _finish) --------------------------------

    /// <summary>Composites one full frame: mouth+blink on the matted persona, placed by
    /// <see cref="FigureTransform"/> over <see cref="DrawBackground"/>, then
    /// <see cref="ToBgr"/>. Returns BGR24.</summary>
    private byte[] RenderFrame(byte[] mouth96, int idx)
    {
        double t = idx / (double)FPS;

        using var frame = new SKBitmap(new SKImageInfo(WIDTH, HEIGHT, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(frame))
        using (var paint = new SKPaint())
        {
            canvas.Clear(SKColors.Black);
            DrawBackground(canvas, idx);

            // Figure layer: persona copy + live mouth + blink, drawn through the figure's
            // transform so the matte alpha moves with it (one SrcOver draw = the whole blend).
            using var fg = new SKBitmap(_persona.Info);
            _persona.CopyTo(fg);
            using (var fgCanvas = new SKCanvas(fg))
            {
                DrawMouth(fgCanvas, mouth96);
                double blink = BlinkAmount(t);
                if (blink > 0)
                {
                    DrawBlink(fgCanvas, blink);
                }
            }

            canvas.SetMatrix(FigureTransform(idx));
            canvas.DrawBitmap(fg, 0, 0, paint);
            canvas.ResetMatrix();
        }

        var bgr = new byte[WIDTH * HEIGHT * 3];
        ReadOnlySpan<byte> bgra;
        unsafe { bgra = new ReadOnlySpan<byte>((byte*)frame.GetPixels().ToPointer(), WIDTH * HEIGHT * 4); }
        ToBgr(bgra, bgr);
        return bgr;
    }

    private void DrawMouth(SKCanvas fgCanvas, byte[] mouth96)
    {
        var info = new SKImageInfo(IMG_SIZE, IMG_SIZE, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var mouthBmp = new SKBitmap(info);
        unsafe
        {
            var dst = (byte*)mouthBmp.GetPixels().ToPointer();
            for (int i = 0, o = 0; i < mouth96.Length; i += 3, o += 4)
            {
                dst[o] = mouth96[i]; dst[o + 1] = mouth96[i + 1]; dst[o + 2] = mouth96[i + 2]; dst[o + 3] = 255;
            }
        }

        // Scale to the face box, then premultiply by the MATTE alpha for that region before the
        // Src draw - the box edges reach into soft-matte areas (the shadow beside the face), and
        // pasting opaque there would punch a hard rectangle through the figure's alpha.
        var (y1, y2, x1, x2) = _faceBox;
        int bw = x2 - x1, bh = y2 - y1;
        using var scaled = new SKBitmap(new SKImageInfo(bw, bh, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(scaled))
        {
            c.DrawBitmap(mouthBmp, SKRect.Create(bw, bh), MediumSampling);
        }
        unsafe
        {
            var px = (byte*)scaled.GetPixels().ToPointer();
            for (int yy = 0; yy < bh; yy++)
            {
                int rowA = (y1 + yy) * WIDTH + x1;
                int rowP = yy * bw * 4;
                for (int xx = 0; xx < bw; xx++)
                {
                    float a = _matteAlpha[rowA + xx];
                    int o = rowP + xx * 4;
                    px[o] = (byte)(px[o] * a);
                    px[o + 1] = (byte)(px[o + 1] * a);
                    px[o + 2] = (byte)(px[o + 2] * a);
                    px[o + 3] = (byte)(a * 255f);
                }
            }
        }

        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        fgCanvas.DrawBitmap(scaled, x1, y1, paint);
    }

    /// <summary>Blink: stretch the lid skin just above each eye down over it (per the sidecar).</summary>
    private void DrawBlink(SKCanvas fgCanvas, double amount)
    {
        using var paint = new SKPaint { BlendMode = SKBlendMode.Src };
        foreach (var (x, y, w, h) in _eyes)
        {
            int cover = (int)(h * amount);
            if (cover <= 2 || y - h < 0)
            {
                continue;
            }
            int stripH = Math.Max(3, (int)(h * 0.35));
            var src = SKRect.Create(x, y - stripH, w, stripH);
            var dst = SKRect.Create(x, y, w, cover);
            using var strip = new SKBitmap(new SKImageInfo(w, stripH, SKColorType.Bgra8888, SKAlphaType.Premul));
            using (var c = new SKCanvas(strip))
            {
                c.DrawBitmap(_persona, src, SKRect.Create(w, stripH));
            }
            fgCanvas.DrawBitmap(strip, dst, paint);
        }
    }

    /// <summary>0..1 lid closure; a ~200ms triangular blink at a pseudo-random point in each ~3.3s window.</summary>
    private static double BlinkAmount(double t)
    {
        const double period = 3.3;
        int k = (int)(t / period);
        double start = ((uint)(k * 40503) & 0xFFFF) % 100 / 100.0 * (period - 0.3);
        double ph = t - k * period - start;
        return ph >= 0 && ph < 0.20 ? 1.0 - Math.Abs(ph / 0.10 - 1.0) : 0.0;
    }

    // --- One-time setup helpers -----------------------------------------------------------

    /// <summary>The model's constant identity input: face crop, lower half masked, 6 BGR planes.</summary>
    private static DenseTensor<float> BuildFaceInput(SKBitmap persona, (int y1, int y2, int x1, int x2) box)
    {
        var (y1, y2, x1, x2) = box;
        using var crop = new SKBitmap(new SKImageInfo(IMG_SIZE, IMG_SIZE, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var c = new SKCanvas(crop))
        {
            c.DrawBitmap(persona, SKRect.Create(x1, y1, x2 - x1, y2 - y1), SKRect.Create(IMG_SIZE, IMG_SIZE),
                MediumSampling);
        }

        var tensor = new DenseTensor<float>(new[] { 1, 6, IMG_SIZE, IMG_SIZE });
        unsafe
        {
            var px = (byte*)crop.GetPixels().ToPointer();
            for (int y = 0; y < IMG_SIZE; y++)
            {
                for (int x = 0; x < IMG_SIZE; x++)
                {
                    int o = (y * IMG_SIZE + x) * 4;
                    bool masked = y >= IMG_SIZE / 2;
                    // Planes 0-2: masked BGR; planes 3-5: full BGR (matches np.concatenate order).
                    tensor[0, 0, y, x] = masked ? 0f : px[o] / 255f;
                    tensor[0, 1, y, x] = masked ? 0f : px[o + 1] / 255f;
                    tensor[0, 2, y, x] = masked ? 0f : px[o + 2] / 255f;
                    tensor[0, 3, y, x] = px[o] / 255f;
                    tensor[0, 4, y, x] = px[o + 1] / 255f;
                    tensor[0, 5, y, x] = px[o + 2] / 255f;
                }
            }
        }
        return tensor;
    }

    /// <summary>Loads the figure matte and repairs it for a bust portrait: boost weak (dark
    /// suit) alpha, fill down in the shoulder zone, feather. Returns per-pixel 0..1; all 1
    /// (the whole photo) with no matte.</summary>
    private static float[] LoadRepairedMatte(string mattePath)
    {
        var m = new float[WIDTH * HEIGHT];
        if (string.IsNullOrWhiteSpace(mattePath))
        {
            Array.Fill(m, 1f);
        }
        else if (File.Exists(mattePath))
        {
            using var raw = SKBitmap.Decode(mattePath);
            using var resized = raw.Resize(new SKImageInfo(WIDTH, HEIGHT, SKColorType.Bgra8888, SKAlphaType.Premul),
                MediumSampling);
            unsafe
            {
                var px = (byte*)resized.GetPixels().ToPointer();
                for (int p = 0; p < m.Length; p++) { m[p] = px[p * 4] / 255f; }   // raw gray 0..1.
            }

            // Detect polarity. The code expects figure = white (alpha 1), background = black (0),
            // but some tools emit the opposite (figure dark on a light background). The top band of a
            // centred bust portrait is background, so it should be ~0; if it is bright, the matte is
            // inverted - flip it rather than punching the figure through as a transparent hole.
            int topRows = Math.Max(1, (int)(HEIGHT * 0.06));
            double topSum = 0;
            for (int y = 0; y < topRows; y++)
            {
                for (int x = 0; x < WIDTH; x++) { topSum += m[y * WIDTH + x]; }
            }
            bool inverted = topSum / (topRows * WIDTH) > 0.5;
            if (inverted)
            {
                logger.LogWarning("Matte {Path} looks inverted (figure dark on light); auto-inverting. " +
                    "Regenerate it with the figure white to silence this.", mattePath);
            }

            for (int p = 0; p < m.Length; p++)
            {
                float g = inverted ? 1f - m[p] : m[p];
                m[p] = Math.Clamp((g - 0.08f) / 0.24f, 0f, 1f);   // boost weak alpha.
            }

            int y0 = (int)(0.70 * HEIGHT);
            for (int x = 0; x < WIDTH; x++)
            {
                float run = 0f;
                for (int y = y0; y < HEIGHT; y++)
                {
                    int p = y * WIDTH + x;
                    float v = Math.Clamp(m[p] * 1.5f, 0f, 1f);   // extra boost near the corners.
                    run = Math.Max(run, v);                       // bust fill-down.
                    m[p] = run;
                }
            }

            Feather(m);
        }
        else
        {
            logger.LogWarning("No matte at {Path}; the figure will show its original photo background.", mattePath);
            Array.Fill(m, 1f);
        }
        return m;
    }

    /// <summary>Small separable blur to feather the matte edge (stand-in for cv2's 5x5 Gaussian).</summary>
    private static void Feather(float[] m)
    {
        var tmp = new float[m.Length];
        for (int y = 0; y < HEIGHT; y++)
        {
            for (int x = 0; x < WIDTH; x++)
            {
                float acc = 0f;
                for (int k = -2; k <= 2; k++)
                {
                    int xx = Math.Clamp(x + k, 0, WIDTH - 1);
                    acc += m[y * WIDTH + xx] * (k == 0 ? 6 : Math.Abs(k) == 1 ? 4 : 1);
                }
                tmp[y * WIDTH + x] = acc / 16f;
            }
        }
        for (int x = 0; x < WIDTH; x++)
        {
            for (int y = 0; y < HEIGHT; y++)
            {
                float acc = 0f;
                for (int k = -2; k <= 2; k++)
                {
                    int yy = Math.Clamp(y + k, 0, HEIGHT - 1);
                    acc += tmp[yy * WIDTH + x] * (k == 0 ? 6 : Math.Abs(k) == 1 ? 4 : 1);
                }
                m[y * WIDTH + x] = acc / 16f;
            }
        }
    }

    /// <summary>Bakes the matte into the persona as premultiplied alpha (one SrcOver = full blend).</summary>
    private static SKBitmap ApplyMatte(SKBitmap opaque, float[] alpha)
    {
        var matted = new SKBitmap(new SKImageInfo(WIDTH, HEIGHT, SKColorType.Bgra8888, SKAlphaType.Premul));
        unsafe
        {
            var src = (byte*)opaque.GetPixels().ToPointer();
            var dst = (byte*)matted.GetPixels().ToPointer();
            for (int p = 0; p < alpha.Length; p++)
            {
                float a = alpha[p];
                int s = p * 4;
                dst[s] = (byte)(src[s] * a);
                dst[s + 1] = (byte)(src[s + 1] * a);
                dst[s + 2] = (byte)(src[s + 2] * a);
                dst[s + 3] = (byte)(a * 255f);
            }
        }
        return matted;
    }

    // --- Offline smoke test ----------------------------------------------------------------

    /// <summary>Renders <paramref name="count"/> frames driven by <paramref name="pcm16"/> to
    /// PNGs in <paramref name="outDir"/> - validates the whole in-process pipeline with no
    /// WebRTC involved (--avatar-test).</summary>
    public void TestRenderFrames(short[] pcm16, string outDir, int count = 100)
    {
        BeginSpeech();
        PushAudio(pcm16, MelSpectrogram.SampleRate);
        RefreshMel();

        for (int i = 0; i < count; i++)
        {
            var bgr = RenderFrame(NextMouth(), i);
            // Save every 10th frame, plus the pose-snap window around t=3.7s (frames 92-98)
            // so liveness glitches are captured.
            if (i % 10 != 0 && !(i >= 92 && i <= 98))
            {
                continue;
            }
            using var bmp = new SKBitmap(new SKImageInfo(WIDTH, HEIGHT, SKColorType.Bgra8888, SKAlphaType.Opaque));
            unsafe
            {
                var dst = (byte*)bmp.GetPixels().ToPointer();
                for (int p = 0, s = 0, d = 0; p < WIDTH * HEIGHT; p++, s += 3, d += 4)
                {
                    dst[d] = bgr[s]; dst[d + 1] = bgr[s + 1]; dst[d + 2] = bgr[s + 2]; dst[d + 3] = 255;
                }
            }
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 90);
            using var fs = File.OpenWrite(Path.Combine(outDir, $"wav2lip_frame_{i:D3}.png"));
            data.SaveTo(fs);
        }
        EndSpeech();
    }

    /// <summary>Frees the persona; the base calls this once the last frame has finished,
    /// as it's drawn from under a frame. An override must call this one.</summary>
    protected override void Dispose(bool disposing)
    {
        // _session is shared for the app's lifetime (renderers are per-connection).
        _persona.Dispose();
    }
}
