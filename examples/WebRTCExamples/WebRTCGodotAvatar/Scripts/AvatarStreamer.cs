// Streams a VRM avatar, rendered and animated entirely in-process by Godot/C#, to a browser
// over WebRTC using SIPSorcery. The avatar-driving half (VRM load + blink/gaze/breath/head +
// simulated-speech lipsync onto VRoid facial morph targets) mirrors the CodexGodot prototype;
// the world is rendered into a fixed-size SubViewport whose frames are read back each tick,
// VP8-encoded (pure C#, SIPSorcery.VP8), and sent over an RTCPeerConnection.
//
// Signalling is a tiny in-process HttpListener that serves the viewer page and answers
// POST /offer - browse http://localhost:8081 and click Connect.
//
// The talking is SIPSorcery.RealtimeAgents: each call gets an AgentSession (speech recognition,
// the model, the voice) on a PeerConnectionMediaStream, with the engines from AgentEngines.
using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents;
using Serilog;
using Serilog.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using Vpx.Net;

// The Godot avatar's mouth is an IAvatarMouth (SpeechMouth below): each call's AgentSession pushes
// the voice through it as it plays, and its loudness drives the model's mouth. The avatar is NOT
// an IAvatarRenderer - it owns its own capture/VP8 video path, which goes out on the call's
// PeerConnectionMediaStream as an IVideoSource.
public partial class AvatarStreamer : Node
{
    private const int Width = 640;
    private const int Height = 480;
    private const int Fps = 25;
    private const uint FrameDurationMs = 1000 / Fps;   // 40ms - an exact ms->RTP divisor for VP8.
    private const int HttpPort = 8081;

    // --- Rendering / avatar (built in code, inside a SubViewport) -------------------------
    private SubViewport _viewport = null!;
    private IAvatarModel _model = null!;   // VRM (3D) or Live2D (2D), chosen at launch.
    private volatile string? _pendingAvatarSwitch;   // set by POST /avatar (HTTP thread), applied in _Process.
    private readonly ConcurrentQueue<AvatarMotionCommand> _pendingMotionCommands = new();
    private string _avatarsJson = "[]";              // available avatar specs, served to the web UI.
    private volatile string _motionsJson = "{\"avatar\":\"\",\"motions\":[]}";
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);
    private sealed record AvatarMotionCommand(bool Stop, string Group = "", int Index = 0, bool Loop = false);
    private double _time;
    private float _mouthOpen;
    private float _audioLevel;

    // --- Capture / encode / WebRTC --------------------------------------------------------
    private double _nextCaptureTime;
    private readonly BlockingCollection<(int W, int H, byte[] Bgr)> _encodeQueue =
        new(new ConcurrentQueue<(int, int, byte[])>(), boundedCapacity: 2);
    private Thread _encodeThread = null!;
    private readonly CancellationTokenSource _cts = new();

    // The encoder is either the pure-C# VP8 endpoint (default: no native dependencies, the
    // Windows dev path) or FFmpeg's native encoder (VIDEO_ENCODER=ffmpeg: ~10x faster VP8 for
    // Linux containers where software rendering leaves no CPU budget for managed encoding).
    private IVideoSource _encoder = null!;
    private Action _forceKeyFrame = null!;
    private volatile RTCPeerConnection? _pc;
    private HttpListener? _http;
    private Label _status = null!;

    // --- Render benchmark mode (RENDER_BENCH=1) -------------------------------------------
    // Runs the full capture -> BGR -> VP8 pipeline without a WebRTC peer and prints stage
    // timings every 5s. Used to measure software-rendered (llvmpipe/Lavapipe) throughput in
    // containers; a synthetic speech envelope keeps the mouth morphs exercised.
    private static readonly bool RenderBench = System.Environment.GetEnvironmentVariable("RENDER_BENCH") == "1";
    private long _benchCaptured;
    private long _benchEncoded;
    private long _benchReadbackUs;
    private long _benchToBgrUs;
    private long _benchEncodeUs;
    private double _benchLastReport;

    // --- Speech (SIPSorcery.RealtimeAgents, in-process) ----------------------------------
    private const string SherpaTtsDir = @"C:\tools\sherpa-tts";
    private const string MaleVoiceDir = SherpaTtsDir + @"\vits-piper-en_US-ryan-high";
    // Female Piper voices tried (in order); falls back to the male voice if none exist.
    private static readonly string[] FemaleVoiceDirs =
    {
        SherpaTtsDir + @"\vits-piper-en_US-hfc_female-medium",
        SherpaTtsDir + @"\vits-piper-en_US-amy-medium",
        SherpaTtsDir + @"\vits-piper-en_US-amy-low",
        SherpaTtsDir + @"\vits-piper-en_US-kathleen-low",
    };
    private const float SpeechToMouthGain = 7.0f;   // RMS of speech (~0.1) -> mouth openness (0..1).
    private string _avatarKind = "vrm";
    private string? _avatarGender;                   // inferred from the model's female/male folder, if any.

    // The avatar's personality (LLM system prompt). Adjustable here or via the AVATAR_PERSONA
    // environment variable - this is the one knob that gives the VRM its own character.
    private const string DefaultPersona =
        "You are Aria, a warm, upbeat virtual avatar streamed live over WebRTC. Reply in one or two " +
        "short, friendly, conversational sentences. Plain text only - no stage directions or emojis.";
    private static string Persona =>
        System.Environment.GetEnvironmentVariable("AVATAR_PERSONA") is { Length: > 0 } p ? p : DefaultPersona;
    private const string Greeting =
        "Hi there. I'm a V-R-M avatar, rendered live in Godot and streamed to you over Web R-T-C by SIP-Sorcery. Ask me anything.";

    private Microsoft.Extensions.Logging.ILoggerFactory _loggerFactory = null!;
    private Task<AgentEngines> _engines = null!;      // loaded in the background; the first call waits for it.
    private readonly SpeechMouth _mouth = new();      // shared by every call's session.
    private AgentSession? _session;                   // the live call's session, for /say.
    private readonly SemaphoreSlim _offerLock = new(1, 1);

    public override void _Ready()
    {
        // Wires SIPSorcery's internal logging (ICE agent, DTLS, RTP) to the console. Without
        // this SIPSorcery.LogFactory stays on its default null logger and ICE/connection
        // failures - the exact case a WebRTC-on-k8s debugging session needs - are invisible;
        // only the app's own GD.Print calls would show up in `kubectl logs`.
        var minLevel = string.Equals(System.Environment.GetEnvironmentVariable("SIPSORCERY_LOG_DEBUG"), "1")
            ? Serilog.Events.LogEventLevel.Debug
            : Serilog.Events.LogEventLevel.Information;
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(minLevel)
            .WriteTo.Console()
            .CreateLogger();
        _loggerFactory = new SerilogLoggerFactory(Log.Logger);
        SIPSorcery.LogFactory.Set(_loggerFactory);

        var (kind, modelName) = ResolveAvatar();
        _avatarKind = kind;
        GD.Print($"Avatar model: {kind}{(modelName is null ? "" : $" ({modelName})")}");
        BuildViewport();
        (_model, _avatarGender) = CreateAvatarModel(kind, modelName);
        _model.Build(_viewport);
        UpdateMotionCatalog(CanonicalAvatarSpec(kind, modelName));
        BuildInterface();
        BuildAvatarsJson();

        // VP8 encoder endpoint. Each call's media stream sends its encoded frames (see
        // HandleOfferAsync). VIDEO_ENCODER=ffmpeg selects the native FFmpeg encoder (requires
        // FFmpeg 8 shared libraries, e.g. LD_LIBRARY_PATH=/opt/ffmpeg/lib in the container);
        // the default is the pure managed VP8 encoder, which needs no native dependencies.
        if (string.Equals(System.Environment.GetEnvironmentVariable("VIDEO_ENCODER"), "ffmpeg",
                StringComparison.OrdinalIgnoreCase))
        {
            var ffmpegEncoder = new SIPSorceryMedia.FFmpeg.FFmpegVideoEndPoint();
            ffmpegEncoder.RestrictFormats(f => f.Codec == VideoCodecsEnum.VP8);
            _encoder = ffmpegEncoder;
            _forceKeyFrame = ffmpegEncoder.ForceKeyFrame;
            GD.Print("Video encoder: FFmpeg (native).");
        }
        else
        {
            var vp8Encoder = new Vp8NetVideoEncoderEndPoint();
            _encoder = vp8Encoder;
            _forceKeyFrame = vp8Encoder.ForceKeyFrame;
        }

        _encodeThread = new Thread(EncodeLoop) { IsBackground = true, Name = "vp8-encode" };
        _encodeThread.Start();

        if (RenderBench)
        {
            // No peer/negotiation in bench mode: pick the first VP8 format so the encoder runs.
            _encoder.SetVideoSourceFormat(_encoder.GetVideoSourceFormats()[0]);
            GD.Print("[bench] RENDER_BENCH=1: capture+encode running without a WebRTC peer.");
        }

        // The voice, speech recognition and model load in the background so the avatar renders
        // straight away; the first call waits for them.
        var voice = new VoiceChoice(ResolveVoiceDir(), IsFemaleAvatar());
        _engines = Task.Run(() => AgentEngines.LoadAsync(voice, _loggerFactory));

        StartHttpListener();
        GD.Print($"Avatar streamer running. Browse to http://localhost:{HttpPort} and click Connect.");
    }

    /// <summary>The avatar's voice gender: an explicit --gender/AVATAR_GENDER, else the avatar's own
    /// folder-inferred gender, else the kind default (VRM -> female, Live2D -> male). Picks the
    /// sherpa voice (<see cref="ResolveVoiceDir"/>) and, with ElevenLabs, the voice for the gender.</summary>
    private bool IsFemaleAvatar()
    {
        var gender = (ResolveArg("--gender", "AVATAR_GENDER") ?? _avatarGender)?.Trim().ToLowerInvariant();
        return gender switch
        {
            "female" or "f" or "woman" => true,
            "male" or "m" or "man" => false,
            _ => _avatarKind is not ("live2d" or "ren" or "cubism"),
        };
    }

    /// <summary>
    /// Switches the voice to suit the avatar now on screen, live calls included. Off the main
    /// thread, since a voice not used before takes a second or so to load.
    /// </summary>
    private void SwitchVoice(VoiceChoice choice)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var engines = await _engines.ConfigureAwait(false);
                await engines.UseVoiceAsync(choice).ConfigureAwait(false);
            }
            catch (Exception excp)
            {
                GD.PushError($"Couldn't switch the voice: {excp.Message}");
            }
        });
    }

    // --- The mouth: each call's AgentSession drives it (called off the main thread) -----------

    /// <summary>
    /// The avatar's <see cref="IAvatarMouth"/>. The session pushes the voice through it as it plays,
    /// and _Process turns its loudness into mouth movement. It reacts to each push at once rather
    /// than buffering, so the session paces the pushes to the playout (PacesAudioInternally is
    /// false). It's its own object rather than the node itself because a session disposes a
    /// disposable avatar when its call ends, and a Godot node is disposable.
    /// </summary>
    private sealed class SpeechMouth : IAvatarMouth
    {
        private volatile bool _speaking;
        private volatile float _level;

        /// <summary>Whether the avatar is speaking.</summary>
        public bool Speaking => _speaking;

        /// <summary>The RMS of the latest pushed audio, 0 to 1.</summary>
        public float Level => _level;

        public bool PacesAudioInternally => false;

        public void BeginSpeech() => _speaking = true;

        // Keep it to a cheap RMS and a volatile write: the render thread does the rest.
        public void PushAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
        {
            if (pcm16.Length == 0)
            {
                return;
            }
            double sumSq = 0;
            for (int i = 0; i < pcm16.Length; i++)
            {
                double s = pcm16[i] / 32768.0;
                sumSq += s * s;
            }
            _level = (float)Math.Sqrt(sumSq / pcm16.Length);
        }

        public void EndSpeech()
        {
            _speaking = false;
            _level = 0f;
        }

        public void AbortSpeech() => EndSpeech();
    }

    public override void _Process(double delta)
    {
        // Apply a pending avatar switch (requested from the HTTP thread) on the main thread.
        var pending = _pendingAvatarSwitch;
        if (pending != null)
        {
            _pendingAvatarSwitch = null;
            while (_pendingMotionCommands.TryDequeue(out _)) { }
            SwitchAvatar(pending);
        }

        while (_pendingMotionCommands.TryDequeue(out var command))
        {
            if (_model is not IAvatarMotionController motions)
            {
                continue;
            }
            if (command.Stop)
            {
                motions.StopMotion();
            }
            else if (!motions.PlayMotion(command.Group, command.Index, command.Loop))
            {
                GD.PushWarning($"Motion '{command.Group}' index {command.Index} is not available on the active avatar.");
            }
        }

        _time += delta;
        // Snapshot the off-thread speech state once for this render frame. In bench mode a
        // synthetic speech envelope keeps the mouth morph updates in the measured cost.
        bool speaking = RenderBench || _mouth.Speaking;
        float speechLevel = RenderBench ? 0.5f + 0.5f * (float)Math.Sin(_time * 3.0) : _mouth.Level;
        if (speaking)
        {
            UpdateAudioLevel(speechLevel);

            // Smooth the mouth toward the current audio level while speech is active.
            var target = Mathf.Clamp(_audioLevel, 0, 1);
            _mouthOpen = Mathf.Lerp(_mouthOpen, target,
                (float)Math.Min(1, delta * (target > _mouthOpen ? 22 : 18)));
        }
        else
        {
            // Do not leave a stale speech envelope on the model. In particular, Ren's
            // ParamMouthOpenY must be exactly zero at idle rather than merely converging to zero.
            _audioLevel = 0f;
            _mouthOpen = 0f;
        }
        _model.Update(delta, _time, _mouthOpen);

        CaptureFrame();
    }

    // --- Scene construction ---------------------------------------------------------------

    /// <summary>
    /// Swaps the live avatar without dropping the WebRTC session: frees the current model's nodes
    /// from the capture viewport and builds the requested one in their place. Must run on the main
    /// thread (called from _Process). The stream keeps flowing - the encoder just reads whatever the
    /// viewport now renders. Note: switching to a VRM whose scene has not been imported yet will fail
    /// to load; Live2D models need no import.
    /// </summary>
    private void SwitchAvatar(string spec)
    {
        var (kind, name) = ParseAvatarSpec(spec);
        GD.Print($"Switching avatar to {kind}{(name is null ? "" : $" ({name})")}.");

        // Stop native motion playback before its gd_cubism node is queued for deletion. This avoids
        // carrying an active motion queue through the deferred teardown when models are switched.
        if (_model is IAvatarMotionController currentMotions)
        {
            currentMotions.StopMotion(returnToIdle: false);
        }
        foreach (var child in _viewport.GetChildren())
        {
            child.QueueFree();
        }

        _avatarKind = kind;
        (_model, _avatarGender) = CreateAvatarModel(kind, name);
        _model.Build(_viewport);
        UpdateMotionCatalog(spec.Trim());
        SwitchVoice(new VoiceChoice(ResolveVoiceDir(), IsFemaleAvatar()));   // the voice follows the new avatar's gender.
    }

    private void UpdateMotionCatalog(string avatarSpec)
    {
        IReadOnlyList<AvatarMotionInfo> motions = _model is IAvatarMotionController controller
            ? controller.Motions
            : Array.Empty<AvatarMotionInfo>();
        _motionsJson = JsonSerializer.Serialize(new { avatar = avatarSpec, motions }, WebJsonOptions);
    }

    private static string CanonicalAvatarSpec(string kind, string? name)
    {
        if (kind == "ren")
        {
            return $"live2d:{name ?? "ren"}";
        }
        if (kind is "live2d" or "cubism")
        {
            return name == null ? "live2d" : $"live2d:{name}";
        }
        return name == null ? kind : $"{kind}:{name}";
    }

    /// <summary>Builds the JSON array of available avatar specs (each VRM under Models/ and each
    /// Live2D model folder) served to the web UI's switcher.</summary>
    private void BuildAvatarsJson()
    {
        var sb = new StringBuilder("[");
        bool first = true;
        void Add(string spec)
        {
            if (!first) { sb.Append(','); }
            sb.Append('"').Append(spec).Append('"');
            first = false;
        }

        // VRM: legacy Models/*.vrm and Models/vrm/*.vrm plus gendered Models/vrm/{female,male}/*.vrm.
        void AddVrmsIn(string dir)
        {
            using var d = DirAccess.Open(dir);
            if (d == null) { return; }
            foreach (var file in d.GetFiles())
            {
                if (file.EndsWith(".vrm", StringComparison.OrdinalIgnoreCase))
                {
                    Add("vrm:" + file.Substring(0, file.Length - 4));
                }
            }
        }
        AddVrmsIn("res://Models");
        AddVrmsIn("res://Models/vrm");
        foreach (var gender in GenderDirs) { AddVrmsIn($"res://Models/vrm/{gender}"); }

        // Live2D: flat Models/Live2D/<name>/ plus gendered Models/Live2D/{female,male}/<name>/.
        void AddLive2DIn(string dir)
        {
            using var d = DirAccess.Open(dir);
            if (d == null) { return; }
            foreach (var sub in d.GetDirectories())
            {
                if (sub is "female" or "male") { continue; }
                if (FindModel3Json($"{dir}/{sub}/runtime") != null)
                {
                    Add("live2d:" + sub);
                }
            }
        }
        AddLive2DIn("res://Models/Live2D");
        foreach (var gender in GenderDirs) { AddLive2DIn($"res://Models/Live2D/{gender}"); }

        sb.Append(']');
        _avatarsJson = sb.ToString();
    }

    private void BuildViewport()
    {
        // A SubViewportContainer shows the avatar in the local window. Stretch is deliberately OFF:
        // a stretching container resizes the SubViewport to the window, which would break the
        // fixed-resolution frame readback below. The avatar model fills the viewport contents.
        var container = new SubViewportContainer { Stretch = false };
        AddChild(container);

        _viewport = new SubViewport
        {
            Size = new Vector2I(Width, Height),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
        };
        container.AddChild(_viewport);
    }

    // Optional voice-gender folders: a model under Models/<type>/female or /male infers that voice
    // gender (overridable with --gender / --voice). Checked in this order; flat layout has no gender.
    private static readonly string[] GenderDirs = { "female", "male" };

    private static (IAvatarModel model, string? gender) CreateAvatarModel(string kind, string? name) => kind switch
    {
        "ren" => CreateLive2DModel(name ?? "ren"),   // the 'ren' alias defaults to the Ren model
        "live2d" or "cubism" => CreateLive2DModel(name),
        _ => CreateVrmModel(name),
    };

    // Per-model Live2D overrides, keyed by the model folder name (case-insensitive). Unlisted models
    // use the defaults (render order). Add an entry when a model needs tuning.
    private static readonly System.Collections.Generic.Dictionary<string, Live2DAvatarConfig> Live2DConfigs =
        new(StringComparer.OrdinalIgnoreCase)
    {
        // gd_cubism does not preserve Ren's closed/open mouth layer ordering. Use normal render
        // order for the model, then cross-fade the two mouth drawable sets from the speech level.
        ["ren"] = new Live2DAvatarConfig
        {
            ForegroundDrawableIds = new[] { "ArtMesh44", "ArtMesh45" },
            ClosedMouthDrawableIds = new[] { "ArtMesh47", "ArtMesh48" },
            OpenMouthDrawableIds = new[] { "ArtMesh49", "ArtMesh50", "ArtMesh51", "ArtMesh52" },
        },
    };

    /// <summary>Builds the VRM avatar for <paramref name="name"/> and returns its inferred voice
    /// gender (from a Models/vrm/female|male folder, or null for a non-gendered location).</summary>
    private static (IAvatarModel, string?) CreateVrmModel(string? name)
    {
        var (path, gender) = ResolveVrmPath(name ?? "UserAvatar");
        return (new VrmAvatarModel(path ?? "res://Models/UserAvatar.vrm"), gender);
    }

    /// <summary>
    /// Resolves a VRM to (res:// path, gender). Gender folders <c>Models/vrm/female|male/</c> are
    /// checked first, then the non-gendered locations <c>Models/vrm/&lt;name&gt;.vrm</c> and the legacy
    /// flat <c>Models/&lt;name&gt;.vrm</c>.
    /// </summary>
    private static (string? path, string? gender) ResolveVrmPath(string name)
    {
        foreach (var gender in GenderDirs)
        {
            string p = $"res://Models/vrm/{gender}/{name}.vrm";
            if (Godot.FileAccess.FileExists(p))
            {
                return (p, gender);
            }
        }
        foreach (var dir in new[] { "res://Models/vrm", "res://Models" })
        {
            string p = $"{dir}/{name}.vrm";
            if (Godot.FileAccess.FileExists(p))
            {
                return (p, null);
            }
        }
        return (null, null);
    }

    /// <summary>
    /// Builds the Live2D avatar for <paramref name="name"/> (or the first model found when
    /// null/missing) and returns its inferred voice gender. Gender folders
    /// (<c>Models/Live2D/female|male/</c>) are checked before the flat <c>Models/Live2D/&lt;name&gt;/</c>.
    /// gd_cubism reads the model at runtime, so no Godot import is needed - just drop the folder in.
    /// </summary>
    private static (IAvatarModel, string?) CreateLive2DModel(string? name)
    {
        var (path, folder, gender) = ResolveLive2D(name);
        if (path is null)
        {
            GD.PushError("No Live2D model found. Add one under Models/Live2D/[female|male/]<name>/runtime/.");
            return (new Live2DAvatarModel(), null);
        }
        var config = Live2DConfigs.GetValueOrDefault(folder) ?? new Live2DAvatarConfig();
        return (new Live2DAvatarModel(path, config), gender);
    }

    /// <summary>
    /// Resolves a Live2D model to (model3.json path, folder name, gender). With a name it checks the
    /// gender folders then the flat location; with no name (or a miss) it auto-discovers the first
    /// model, preferring gendered folders. Gender is null for flat (non-gendered) models.
    /// </summary>
    private static (string? path, string folder, string? gender) ResolveLive2D(string? name)
    {
        if (!string.IsNullOrEmpty(name))
        {
            foreach (var gender in GenderDirs)
            {
                var p = FindModel3Json($"res://Models/Live2D/{gender}/{name}/runtime");
                if (p != null)
                {
                    return (p, name, gender);
                }
            }
            var flat = FindModel3Json($"res://Models/Live2D/{name}/runtime");
            if (flat != null)
            {
                return (flat, name, null);
            }
            GD.PushWarning($"No Live2D model '{name}'; using the first one found.");
        }

        foreach (var gender in GenderDirs)
        {
            using var genderDir = DirAccess.Open($"res://Models/Live2D/{gender}");
            if (genderDir != null)
            {
                foreach (var sub in genderDir.GetDirectories())
                {
                    var p = FindModel3Json($"res://Models/Live2D/{gender}/{sub}/runtime");
                    if (p != null)
                    {
                        return (p, sub, gender);
                    }
                }
            }
        }

        using (var root = DirAccess.Open("res://Models/Live2D"))
        {
            if (root != null)
            {
                foreach (var sub in root.GetDirectories())
                {
                    if (sub is "female" or "male")
                    {
                        continue;
                    }
                    var p = FindModel3Json($"res://Models/Live2D/{sub}/runtime");
                    if (p != null)
                    {
                        return (p, sub, null);
                    }
                }
            }
        }
        return (null, "", null);
    }

    /// <summary>Returns the first <c>*.model3.json</c> in <paramref name="dir"/> (a res:// path), or null.</summary>
    private static string? FindModel3Json(string dir)
    {
        using var da = DirAccess.Open(dir);
        if (da == null)
        {
            return null;
        }
        foreach (var file in da.GetFiles())
        {
            if (file.EndsWith(".model3.json", StringComparison.OrdinalIgnoreCase))
            {
                return $"{dir}/{file}";
            }
        }
        return null;
    }

    /// <summary>
    /// Voice model directory, resolved in priority order:
    /// <list type="number">
    /// <item>an exact voice via <c>--voice</c> / <c>AVATAR_VOICE</c> (a folder under
    /// <c>C:\tools\sherpa-tts</c>, given as the full folder name or the short suffix, e.g.
    /// <c>amy-medium</c> -> <c>vits-piper-en_US-amy-medium</c>);</item>
    /// <item>a gender via <c>--gender</c> / <c>AVATAR_GENDER</c> (<c>male</c> / <c>female</c>);</item>
    /// <item>otherwise the avatar's default (VRM -> female, Live2D -> male).</item>
    /// </list>
    /// A female selection with no female voice installed falls back to the male voice.
    /// </summary>
    private string ResolveVoiceDir()
    {
        // 1. Exact voice override.
        var voice = ResolveArg("--voice", "AVATAR_VOICE");
        if (!string.IsNullOrWhiteSpace(voice))
        {
            var dir = ResolveVoicePath(voice);
            if (System.IO.Directory.Exists(dir))
            {
                return dir;
            }
            GD.PushWarning($"Requested voice '{voice}' not found at {dir}; falling back to a default voice.");
        }

        // 2. Explicit --gender, else the gender inferred from the model's folder, else the kind
        //    default (VRM -> female, Live2D -> male).
        if (IsFemaleAvatar())
        {
            foreach (var dir in FemaleVoiceDirs)
            {
                if (System.IO.Directory.Exists(dir))
                {
                    return dir;
                }
            }
        }
        return MaleVoiceDir;
    }

    /// <summary>Resolves a voice name to a sherpa-tts folder: the exact folder if it exists,
    /// otherwise the conventional <c>vits-piper-en_US-&lt;name&gt;</c> form.</summary>
    private static string ResolveVoicePath(string voice)
    {
        voice = voice.Trim();
        string exact = System.IO.Path.Combine(SherpaTtsDir, voice);
        if (System.IO.Directory.Exists(exact))
        {
            return exact;
        }
        return System.IO.Path.Combine(SherpaTtsDir, $"vits-piper-en_US-{voice}");
    }

    /// <summary>
    /// Reads a launch option from <c>--flag value</c> / <c>--flag=value</c> (after <c>--</c> on the
    /// Godot command line) or the given environment variable, which takes precedence. Returns null
    /// when neither is set.
    /// </summary>
    private static string? ResolveArg(string flag, string envVar)
    {
        string? value = null;
        var args = OS.GetCmdlineUserArgs();
        string eq = flag + "=";
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(eq, StringComparison.OrdinalIgnoreCase))
            {
                value = args[i].Substring(eq.Length);
            }
            else if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                value = args[i + 1];
            }
        }
        var env = System.Environment.GetEnvironmentVariable(envVar);
        if (!string.IsNullOrWhiteSpace(env))
        {
            value = env;
        }
        return value;
    }

    /// <summary>
    /// Avatar selection: <c>--avatar &lt;kind&gt;[:&lt;name&gt;]</c> (space- or =-separated) passed after
    /// <c>--</c> on the Godot command line, or the <c>AVATAR_MODEL</c> environment variable. The
    /// optional <c>:name</c> picks a specific model: <c>vrm:Alice</c> -> <c>Models/Alice.vrm</c>,
    /// <c>live2d:Haru</c> -> <c>Models/Live2D/Haru/runtime/*.model3.json</c>. Defaults to the VRM
    /// (<c>Models/UserAvatar.vrm</c>). Returns the lower-cased kind and the model name, or null when
    /// no name was given (use the default model).
    /// </summary>
    private static (string kind, string? name) ResolveAvatar()
        => ParseAvatarSpec(ResolveArg("--avatar", "AVATAR_MODEL") ?? "vrm");

    /// <summary>Parses a <c>&lt;kind&gt;[:&lt;name&gt;]</c> avatar spec into a lower-cased kind and an
    /// optional (case-preserved) model name.</summary>
    private static (string kind, string? name) ParseAvatarSpec(string spec)
    {
        spec = spec.Trim();
        int colon = spec.IndexOf(':');
        string kind = (colon >= 0 ? spec.Substring(0, colon) : spec).Trim().ToLowerInvariant();
        string? name = colon >= 0 ? spec.Substring(colon + 1).Trim() : null;
        if (string.IsNullOrEmpty(name))
        {
            name = null;
        }
        return (kind, name);
    }

    private void BuildInterface()
    {
        var panel = new PanelContainer { Position = new Vector2(14, 14) };
        AddChild(panel);
        var box = new VBoxContainer();
        panel.AddChild(box);
        var title = new Label { Text = "VRM  ->  WebRTC" };
        title.AddThemeFontSizeOverride("font_size", 16);
        box.AddChild(title);
        _status = new Label { Text = $"Browse http://localhost:{HttpPort} and click Connect." };
        box.AddChild(_status);
    }

    // --- Liveness (adapted from the CodexGodot prototype) ---------------------------------

    private void UpdateAudioLevel(float speechLevel)
    {
        // Driven by real TTS audio while speaking. The idle path in _Process resets the complete
        // mouth envelope directly so a stale high RMS value can never hold the mouth open.
        float target = Mathf.Clamp(speechLevel * SpeechToMouthGain, 0f, 1f);
        float rate = target > _audioLevel ? 0.6f : 0.5f;
        _audioLevel = Mathf.Lerp(_audioLevel, target, rate);
    }

    // --- Capture -> encode ----------------------------------------------------------------

    private void CaptureFrame()
    {
        if (!RenderBench)
        {
            var pc = _pc;
            if (pc == null || pc.connectionState != RTCPeerConnectionState.connected)
            {
                return;
            }
        }
        var now = Time.GetTicksMsec() / 1000.0;
        if (now < _nextCaptureTime)
        {
            return;
        }
        // Drift-free pacing: advance by the frame interval rather than from "now", otherwise
        // every tick that lands just after the deadline pushes the schedule out and the real
        // capture rate lands well under Fps (e.g. ~15fps at a 28fps engine rate). Clamp so a
        // render stall causes at most one immediate catch-up frame, never a burst.
        _nextCaptureTime = Math.Max(_nextCaptureTime + 1.0 / Fps, now);

        long t0 = RenderBench ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var image = _viewport.GetTexture().GetImage();
        if (image == null)
        {
            return;
        }
        if (image.GetFormat() != Image.Format.Rgba8)
        {
            image.Convert(Image.Format.Rgba8);
        }
        long t1 = RenderBench ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

        int w = image.GetWidth();
        int h = image.GetHeight();
        var bgr = ToBgr(image.GetData(), w, h);
        if (!_encodeQueue.TryAdd((w, h, bgr)))
        {
            // Encoder still busy with the previous frame - drop this one.
        }

        if (RenderBench)
        {
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            _benchCaptured++;
            _benchReadbackUs += (t1 - t0) * 1_000_000 / System.Diagnostics.Stopwatch.Frequency;
            _benchToBgrUs += (t2 - t1) * 1_000_000 / System.Diagnostics.Stopwatch.Frequency;
            if (now - _benchLastReport >= 5.0)
            {
                long captured = _benchCaptured, encoded = Interlocked.Read(ref _benchEncoded);
                double secs = _benchLastReport == 0 ? now : now - _benchLastReport;
                GD.Print($"[bench] engine_fps={Engine.GetFramesPerSecond():F1} " +
                         $"captured_fps={captured / secs:F1} encoded_fps={encoded / secs:F1} " +
                         $"readback_ms={(captured > 0 ? _benchReadbackUs / 1000.0 / captured : 0):F1} " +
                         $"tobgr_ms={(captured > 0 ? _benchToBgrUs / 1000.0 / captured : 0):F1} " +
                         $"encode_ms={(encoded > 0 ? Interlocked.Read(ref _benchEncodeUs) / 1000.0 / encoded : 0):F1}");
                _benchCaptured = 0; _benchReadbackUs = 0; _benchToBgrUs = 0;
                Interlocked.Exchange(ref _benchEncoded, 0); Interlocked.Exchange(ref _benchEncodeUs, 0);
                _benchLastReport = now;
            }
        }
    }

    /// <summary>Godot viewport image is top-down RGBA8; the encoder wants top-down BGR24.</summary>
    private static byte[] ToBgr(byte[] rgba, int w, int h)
    {
        var bgr = new byte[w * h * 3];
        int px = Math.Min(w * h, rgba.Length / 4);
        int d = 0;
        for (int p = 0; p < px; p++)
        {
            int i = p * 4;
            bgr[d++] = rgba[i + 2];   // B
            bgr[d++] = rgba[i + 1];   // G
            bgr[d++] = rgba[i + 0];   // R
        }
        return bgr;
    }

    private void EncodeLoop()
    {
        try
        {
            foreach (var (w, h, bgr) in _encodeQueue.GetConsumingEnumerable(_cts.Token))
            {
                long t0 = RenderBench ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                _encoder.ExternalVideoSourceRawSample(FrameDurationMs, w, h, bgr, VideoPixelFormatsEnum.Bgr);
                if (RenderBench)
                {
                    long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                    Interlocked.Increment(ref _benchEncoded);
                    Interlocked.Add(ref _benchEncodeUs, (t1 - t0) * 1_000_000 / System.Diagnostics.Stopwatch.Frequency);
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception excp)
        {
            GD.PushError($"Encode loop failed: {excp}");
        }
    }

    // --- WebRTC + signalling --------------------------------------------------------------

    private void StartHttpListener()
    {
        // Bind all interfaces when possible (needed when serving through a container/ingress);
        // on Windows the wildcard prefix needs admin rights, so fall back to localhost-only.
        _http = new HttpListener();
        _http.Prefixes.Add($"http://*:{HttpPort}/");
        try
        {
            _http.Start();
        }
        catch (HttpListenerException)
        {
            _http = new HttpListener();
            _http.Prefixes.Add($"http://localhost:{HttpPort}/");
            _http.Prefixes.Add($"http://127.0.0.1:{HttpPort}/");
            _http.Start();
        }
        Task.Run(() => HttpLoop(_cts.Token));
    }

    private async Task HttpLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _http != null)
        {
            HttpListenerContext ctx;
            try { ctx = await _http.GetContextAsync().ConfigureAwait(false); }
            catch { break; }

            try
            {
                if (ctx.Request.HttpMethod == "POST" && ctx.Request.Url?.AbsolutePath == "/offer")
                {
                    // Answered off this loop: the first call waits for the engines to load, and
                    // the page's other requests shouldn't wait with it.
                    _ = AnswerOfferAsync(ctx);
                }
                else if (ctx.Request.HttpMethod == "POST" && ctx.Request.Url?.AbsolutePath == "/say")
                {
                    using var reader = new StreamReader(ctx.Request.InputStream);
                    string text = await reader.ReadToEndAsync().ConfigureAwait(false);
                    var session = Volatile.Read(ref _session);
                    if (session != null && !string.IsNullOrWhiteSpace(text))
                    {
                        _ = SayAsync(session, text);
                        await WriteResponse(ctx, "ok", "text/plain").ConfigureAwait(false);
                    }
                    else
                    {
                        ctx.Response.StatusCode = 503;
                        string reason = _engines.IsCompletedSuccessfully && _engines.Result.Voice == null
                            ? "no voice configured"
                            : "no active call - click Connect first";
                        await WriteResponse(ctx, reason, "text/plain").ConfigureAwait(false);
                    }
                }
                else if (ctx.Request.HttpMethod == "GET" && ctx.Request.Url?.AbsolutePath == "/avatars")
                {
                    await WriteResponse(ctx, _avatarsJson, "application/json").ConfigureAwait(false);
                }
                else if (ctx.Request.HttpMethod == "GET" && ctx.Request.Url?.AbsolutePath == "/motions")
                {
                    await WriteResponse(ctx, _motionsJson, "application/json").ConfigureAwait(false);
                }
                else if (ctx.Request.HttpMethod == "POST" && ctx.Request.Url?.AbsolutePath == "/motion/stop")
                {
                    _pendingMotionCommands.Enqueue(new AvatarMotionCommand(Stop: true));
                    await WriteResponse(ctx, "ok", "text/plain").ConfigureAwait(false);
                }
                else if (ctx.Request.HttpMethod == "POST" && ctx.Request.Url?.AbsolutePath == "/motion")
                {
                    using var reader = new StreamReader(ctx.Request.InputStream);
                    string body = await reader.ReadToEndAsync().ConfigureAwait(false);
                    if (TryParseMotionCommand(body, out var command))
                    {
                        _pendingMotionCommands.Enqueue(command);
                        await WriteResponse(ctx, "ok", "text/plain").ConfigureAwait(false);
                    }
                    else
                    {
                        ctx.Response.StatusCode = 400;
                        await WriteResponse(ctx, "expected { group, index, loop }", "text/plain").ConfigureAwait(false);
                    }
                }
                else if (ctx.Request.HttpMethod == "POST" && ctx.Request.Url?.AbsolutePath == "/avatar")
                {
                    using var reader = new StreamReader(ctx.Request.InputStream);
                    string spec = (await reader.ReadToEndAsync().ConfigureAwait(false)).Trim();
                    if (!string.IsNullOrWhiteSpace(spec))
                    {
                        _pendingAvatarSwitch = spec;   // applied on the main thread in _Process.
                        await WriteResponse(ctx, "ok", "text/plain").ConfigureAwait(false);
                    }
                    else
                    {
                        ctx.Response.StatusCode = 400;
                        await WriteResponse(ctx, "missing avatar spec", "text/plain").ConfigureAwait(false);
                    }
                }
                else
                {
                    // Same STUN_URL the server's own offer handler uses (see HandleOffer),
                    // so the client and server always agree on which STUN server to trust.
                    var stunUrl = System.Environment.GetEnvironmentVariable("STUN_URL") ?? "";
                    var page = IndexHtml.Replace("__STUN_URL__", stunUrl);
                    await WriteResponse(ctx, page, "text/html").ConfigureAwait(false);
                }
            }
            catch (Exception excp)
            {
                GD.PushError($"HTTP handler error: {excp.Message}");
                try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
            }
        }
    }

    private static bool TryParseMotionCommand(string body, out AvatarMotionCommand command)
    {
        command = new AvatarMotionCommand(Stop: false);
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            if (!root.TryGetProperty("group", out var groupElement) ||
                groupElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("index", out var indexElement) ||
                !indexElement.TryGetInt32(out int index) || index < 0)
            {
                return false;
            }
            bool loop = root.TryGetProperty("loop", out var loopElement) &&
                loopElement.ValueKind == JsonValueKind.True;
            command = new AvatarMotionCommand(
                Stop: false,
                Group: groupElement.GetString() ?? "",
                Index: index,
                Loop: loop);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task WriteResponse(HttpListenerContext ctx, string body, string contentType)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        ctx.Response.ContentType = contentType;
        ctx.Response.ContentLength64 = bytes.Length;
        await ctx.Response.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
        ctx.Response.Close();
    }

    private async Task AnswerOfferAsync(HttpListenerContext ctx)
    {
        try
        {
            using var reader = new StreamReader(ctx.Request.InputStream);
            string offerJson = await reader.ReadToEndAsync().ConfigureAwait(false);

            // One offer at a time: each new call replaces the last.
            string answerJson;
            await _offerLock.WaitAsync().ConfigureAwait(false);
            try
            {
                answerJson = await HandleOfferAsync(offerJson).ConfigureAwait(false);
            }
            finally
            {
                _offerLock.Release();
            }

            await WriteResponse(ctx, answerJson, "application/json").ConfigureAwait(false);
        }
        catch (Exception excp)
        {
            GD.PushError($"Couldn't answer the offer: {excp.Message}");
            try { ctx.Response.StatusCode = 500; ctx.Response.Close(); } catch { }
        }
    }

    private async Task<string> HandleOfferAsync(string offerJson)
    {
        if (!RTCSessionDescriptionInit.TryParse(offerJson, out var offer))
        {
            throw new ApplicationException("Could not parse SDP offer.");
        }

        Log.Logger.Debug("SDP offer:\n{Offer}", offer.sdp);

        // The first call waits here until the voice, speech recognition and model are loaded.
        var engines = await _engines.ConfigureAwait(false);

        _pc?.Close("replaced");

        // X_ICEIncludeAllInterfaceAddresses: gather a host candidate on every local
        // interface rather than just the OS-chosen default route. Without this, under
        // hostNetwork on k8s, only one (arbitrary) interface gets a candidate; the Max demo
        // deployment sets this and enumerates 5 (public eth0, VPC eth1, cilium_host, DO
        // anchor, cpbridge) - more chances for a connectivity check to land on a working pair.
        // STUN_URL (e.g. stun:stun.cloudflare.com) lets the peer connection learn its
        // server-reflexive address too - needed when serving from k8s/behind NAT.
        var config = new RTCConfiguration { X_ICEIncludeAllInterfaceAddresses = true };
        if (System.Environment.GetEnvironmentVariable("STUN_URL") is { Length: > 0 } stunUrl)
        {
            config.iceServers = new List<RTCIceServer> { new() { urls = stunUrl } };
        }
        var pc = new RTCPeerConnection(config);

        // The call's media. PeerConnectionMediaStream adds the audio track first, send-receive:
        // the avatar's voice goes out (Opus preferred) and the browser microphone comes in. Then
        // the avatar video, send only, from the encoder. Audio before video matters: SIPSorcery
        // emits m-lines (and the BUNDLE's ICE candidates, which only appear on one of them) in
        // track-add order, and with video first the SDP never left ICE state 'new'.
        var stream = new PeerConnectionMediaStream(pc, new PeerConnectionMediaStreamOptions
        {
            VideoFormats = _encoder.GetVideoSourceFormats(),
            LoggerFactory = _loggerFactory,
        });
        stream.SetVideoSource(_encoder);

        // The agent, when there's a voice to speak with: it listens to the caller, answers through
        // the model, speaks the reply and moves the mouth. Without a voice the avatar is only shown.
        AgentSession? session = null;
        if (engines.Voice is { } voice)
        {
            session = new AgentSession(new AgentSessionOptions
            {
                Instructions = Persona,
                Recognizer = engines.CreateRecognizer?.Invoke(),
                ChatClient = engines.ChatClient,
                Synthesizer = voice,
                Avatar = _mouth,
                Greeting = Greeting,
                LoggerFactory = _loggerFactory,
            });
            session.OnTranscript += line => GD.Print(
                $"{(line.Speaker == TranscriptSpeaker.Caller ? "Caller" : "Avatar")}: {line.Text}{(line.Interrupted ? " ..." : "")}");
            session.OnFailed += excp => GD.PushError($"Agent session failed: {excp.Message}");
        }

        // Answer picture-loss requests with a keyframe so a single lost frame can't freeze the
        // picture permanently.
        pc.OnReceiveReport += (ep, media, report) =>
        {
            if (media == SDPMediaTypesEnum.video &&
                report?.Feedback?.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI)
            {
                _forceKeyFrame();
            }
        };

        pc.onconnectionstatechange += async state =>
        {
            GD.Print($"Peer connection state: {state}.");
            if (state == RTCPeerConnectionState.connected)
            {
                // Starts listening and greets the caller.
                if (session != null)
                {
                    try
                    {
                        await session.StartAsync(stream).ConfigureAwait(false);
                        Volatile.Write(ref _session, session);
                    }
                    catch (Exception excp)
                    {
                        GD.PushError($"Couldn't start the agent session: {excp.Message}");
                    }
                }
            }
            else if (state == RTCPeerConnectionState.failed)
            {
                pc.Close("ice failed");
            }
            else if (state == RTCPeerConnectionState.closed)
            {
                Interlocked.CompareExchange(ref _session, null, session);
                if (session != null)
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                }
                stream.Dispose();
            }
        };

        pc.setRemoteDescription(offer);
        var answer = pc.createAnswer();

        // WAIT_FOR_ICE_GATHERING_TO_SEND_ANSWER=true: hold the answer until ICE gathering
        // completes so it carries the host/srflx candidates. Neither this page nor the server
        // trickles candidates, so an early answer would leave the browser with no address to
        // send media to (the k8s/ingress case; same setting as the Max demo deployment).
        bool waitForIce = string.Equals(
            System.Environment.GetEnvironmentVariable("WAIT_FOR_ICE_GATHERING_TO_SEND_ANSWER"),
            "true", StringComparison.OrdinalIgnoreCase);
        var gatheringDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (waitForIce)
        {
            pc.onicegatheringstatechange += state =>
            {
                if (state == RTCIceGatheringState.complete) { gatheringDone.TrySetResult(true); }
            };
        }

        await pc.setLocalDescription(answer).ConfigureAwait(false);

        if (waitForIce && pc.iceGatheringState != RTCIceGatheringState.complete)
        {
            await Task.WhenAny(gatheringDone.Task, Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        }

        _pc = pc;

        Log.Logger.Debug("SDP Answer:\n{Answer}", answer.sdp);

        // Re-serialise after the wait so the SDP includes the gathered candidates.
        return new RTCSessionDescriptionInit
        {
            type = RTCSdpType.answer,
            sdp = pc.localDescription.sdp.ToString()
        }.toJSON();
    }

    /// <summary>Has the live call's avatar say a line verbatim (POST /say).</summary>
    private static async Task SayAsync(AgentSession session, string text)
    {
        try
        {
            await session.SayAsync(text).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The call ended first.
        }
        catch (Exception excp)
        {
            GD.PushError($"Couldn't say \"{text}\": {excp.Message}");
        }
    }

    public override void _ExitTree()
    {
        _cts.Cancel();
        _encodeQueue.CompleteAdding();
        try { _http?.Stop(); } catch { }
        _pc?.Close("shutting down");
    }

    private const string IndexHtml = @"<!DOCTYPE html>
<html><head><title>Godot VRM over WebRTC</title></head>
<body style='background:#111;color:#eee;font-family:sans-serif;text-align:center'>
<h2>Godot VRM avatar over SIPSorcery WebRTC</h2>
<video id='v' autoplay playsinline controls style='width:640px;height:480px;background:#000'></video><br/>
<button onclick='connect()'>Connect</button>
<div style='margin-top:10px'>
  <select id='avatarSel'></select>
  <button onclick='switchAvatar()'>Switch avatar</button>
</div>
<div id='motionPanel' style='margin-top:10px'>
  <select id='motionSel' style='min-width:300px'></select>
  <button id='motionPlay' onclick='playSelectedMotion(false)'>Play</button>
  <button id='motionLoop' onclick='playSelectedMotion(true)'>Loop</button>
  <button id='motionStop' onclick='stopMotion()'>Stop</button>
  <button id='motionAll' onclick='playAllMotions()'>Play all</button>
  <div id='motionStatus' style='margin-top:4px;color:#a9c2d6'></div>
</div>
<div style='margin-top:10px'>
  <input id='say' placeholder='Type something for the avatar to say verbatim' style='width:420px'/>
  <button onclick='say()'>Say</button>
</div>
<p style='color:#888'>Talk to the avatar once connected - the browser mic goes to its speech recognition.</p>
<p id='status' style='color:#7dd3fc'></p>
<script>
let activeMotions = [];
let playAllToken = 0;
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

async function connect() {
  const status = document.getElementById('status');
  // No STUN server needed here: the server already advertises a real public host candidate
  // (it isn't behind NAT), which is enough on its own - the browser's connectivity check
  // toward that address is what the server needs to discover the browser's reachable
  // address (as a peer-reflexive candidate), regardless of what the browser advertised.
  const pc = new RTCPeerConnection();
  pc.ontrack = e => { document.getElementById('v').srcObject = e.streams[0]; };
  pc.oniceconnectionstatechange = () => { status.textContent = 'ice: ' + pc.iceConnectionState; };
  // Audio added before video: the answerer's m-line order must mirror the offer's, and the
  // BUNDLE's ICE candidates only end up on one of them - putting audio first here matches
  // Max/webrtc-isalive (both audio-first end to end), which connect; this app had video
  // first end to end, which never got past ICE state 'new'.
  // Try to add the microphone (sendrecv) so the avatar can also listen; fall back to
  // receive-only audio if the mic is unavailable or denied.
  status.textContent = 'requesting microphone...';
  try {
    const mic = await navigator.mediaDevices.getUserMedia({ audio: true });
    mic.getAudioTracks().forEach(t => pc.addTrack(t, mic));
  } catch (err) {
    pc.addTransceiver('audio', { direction: 'recvonly' });
  }
  pc.addTransceiver('video', { direction: 'recvonly' });
  status.textContent = 'creating offer...';
  const offer = await pc.createOffer();
  await pc.setLocalDescription(offer);
  // Sent immediately, not after waiting for ICE gathering to complete: the offer's own
  // candidates don't matter here (see the STUN comment above), so there's nothing to gain
  // from waiting, and it only adds latency to every connection.
  status.textContent = 'sending offer...';
  const resp = await fetch('/offer', { method: 'POST', body: JSON.stringify(pc.localDescription) });
  await pc.setRemoteDescription(await resp.json());
  status.textContent = 'connected (ice: ' + pc.iceConnectionState + ')';
}
async function loadAvatars() {
  try {
    const list = await (await fetch('/avatars')).json();
    const sel = document.getElementById('avatarSel');
    sel.innerHTML = '';
    list.forEach(s => { const o = document.createElement('option'); o.value = s; o.textContent = s; sel.appendChild(o); });
  } catch (e) {}
}
function renderMotions(data) {
  activeMotions = data.motions || [];
  const sel = document.getElementById('motionSel');
  sel.innerHTML = '';
  activeMotions.forEach((motion, i) => {
    const option = document.createElement('option');
    const group = motion.group || 'Ungrouped';
    const duration = motion.durationSeconds > 0 ? ' (' + motion.durationSeconds.toFixed(2) + 's)' : '';
    option.value = i;
    option.textContent = group + ' / ' + motion.index + ' - ' + motion.name + duration;
    sel.appendChild(option);
  });
  const available = activeMotions.length > 0;
  ['motionPlay', 'motionLoop', 'motionStop', 'motionAll'].forEach(id => {
    document.getElementById(id).disabled = !available;
  });
  document.getElementById('motionStatus').textContent = available
    ? activeMotions.length + ' authored motion' + (activeMotions.length === 1 ? '' : 's')
    : 'No authored motions for this avatar';
  if (data.avatar) {
    const avatarSel = document.getElementById('avatarSel');
    if ([...avatarSel.options].some(option => option.value === data.avatar)) {
      avatarSel.value = data.avatar;
    }
  }
}
async function loadMotions(expectedAvatar) {
  for (let attempt = 0; attempt < 40; attempt++) {
    try {
      const response = await fetch('/motions?t=' + Date.now());
      const data = await response.json();
      if (!expectedAvatar || data.avatar === expectedAvatar) {
        renderMotions(data);
        return;
      }
    } catch (e) {}
    await delay(50);
  }
  document.getElementById('motionStatus').textContent = 'Timed out loading motions';
}
async function switchAvatar() {
  const s = document.getElementById('avatarSel').value;
  if (s) {
    playAllToken++;
    await fetch('/avatar', { method: 'POST', body: s });
    document.getElementById('status').textContent = 'switching to ' + s;
    await loadMotions(s);
    document.getElementById('status').textContent = 'switched to ' + s;
  }
}
async function sendMotion(motion, loop) {
  const response = await fetch('/motion', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ group: motion.group, index: motion.index, loop: loop })
  });
  if (!response.ok) {
    throw new Error(await response.text());
  }
  const group = motion.group || 'Ungrouped';
  document.getElementById('motionStatus').textContent =
    (loop ? 'Looping ' : 'Playing ') + group + ' / ' + motion.index + ' - ' + motion.name;
}
async function playSelectedMotion(loop) {
  playAllToken++;
  const motion = activeMotions[Number(document.getElementById('motionSel').value)];
  if (motion) {
    try { await sendMotion(motion, loop); }
    catch (e) { document.getElementById('motionStatus').textContent = e.message; }
  }
}
async function stopMotion() {
  playAllToken++;
  await fetch('/motion/stop', { method: 'POST' });
  document.getElementById('motionStatus').textContent = 'Motion stopped';
}
async function playAllMotions() {
  const token = ++playAllToken;
  const motions = activeMotions.slice();
  for (let i = 0; i < motions.length && token === playAllToken; i++) {
    document.getElementById('motionSel').value = i;
    try { await sendMotion(motions[i], false); }
    catch (e) { document.getElementById('motionStatus').textContent = e.message; return; }
    const duration = motions[i].durationSeconds > 0 ? motions[i].durationSeconds : 2;
    await delay((duration + 0.35) * 1000);
  }
  if (token === playAllToken) {
    document.getElementById('motionStatus').textContent = 'Finished all motions';
  }
}
loadAvatars().then(() => loadMotions());
async function say() {
  const t = document.getElementById('say').value;
  if (!t) { return; }
  const r = await fetch('/say', { method: 'POST', body: t });
  if (!r.ok) { document.getElementById('status').textContent = await r.text(); }
}
</script></body></html>";
}
