//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: A talking VRM avatar over WebRTC. The SIPSorcery.RealtimeAgents
// library runs the conversation, an AgentSession per call (speech recognition,
// the model, the voice), and its Avatars package draws the face: a VRM, GLB or
// glTF model, rasterised on the CPU in process and VP9 encoded in managed code.
//
// Browse to http://localhost:8081, click Connect and talk to it. The page can
// switch the avatar mid-call (the voice follows its gender), play its VRM
// Animation actions, and make it say a line verbatim.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 14 Jul 2026  Aaron Clauson   Created as WebRTCGodotAvatar, a Godot-rendered VRM or Live2D avatar.
// 01 Dec 2026  Aaron Clauson   Renamed WebRTCVrmAvatar: the Avatars package draws it, not Godot.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.Avatars;
using SIPSorcery.VP9;

namespace WebRTCVrmAvatar;

class Program
{
    /// <summary>Who the model plays; AVATAR_PERSONA overrides it.</summary>
    private const string DEFAULT_PERSONA =
        "You are Aria, a warm, upbeat virtual avatar streamed live over WebRTC. Reply in one or two " +
        "short, friendly, conversational sentences. Plain text only - no stage directions or emojis.";

    private const string GREETING =
        "Hi there. I'm a V-R-M avatar, drawn live by SIP-Sorcery and streamed to you over Web R-T-C. Ask me anything.";

    private const string DEFAULT_URL = "http://localhost:8081";

    private const int WIDTH = 640;
    private const int HEIGHT = 480;
    private const int FRAME_RATE = 25;
    private const int VIDEO_BITRATE_KBPS = 1000;
    private const int KEY_FRAME_INTERVAL = 100;      // Four seconds at 25 fps.

    // The sherpa (Piper) voices, in the conventional folder. Female voices are tried in order,
    // and a female avatar with none of them installed speaks with the male voice.
    private const string SHERPA_TTS_DIR = @"C:\tools\sherpa-tts";
    private const string MALE_VOICE = "vits-piper-en_US-ryan-high";
    private static readonly string[] FemaleVoices =
    [
        "vits-piper-en_US-hfc_female-medium",
        "vits-piper-en_US-amy-medium",
        "vits-piper-en_US-amy-low",
        "vits-piper-en_US-kathleen-low",
    ];

    private static ILoggerFactory _loggerFactory = null!;
    private static Microsoft.Extensions.Logging.ILogger _logger = null!;
    private static AvatarCatalog _catalog = null!;
    private static Task<AgentEngines> _engines = null!;   // Loaded in the background; the first call waits for them.
    private static string _persona = DEFAULT_PERSONA;
    private static string? _gender;                       // --gender: a voice gender whatever the avatar.
    private static string? _voice;                        // --voice: a sherpa voice whatever the avatar.
    private static bool _waitForIceGathering;
    private static string? _stunUrl;

    // The avatar on screen, and the call showing it. One call at a time: a new one replaces it.
    private static readonly object _avatarLock = new();
    private static AvatarCatalog.Entry? _avatar;
    private static GlbAvatarRenderer? _renderer;
    private static RTCPeerConnection? _pc;
    private static LiveCall? _call;
    private static readonly SemaphoreSlim _offerLock = new(1, 1);

    /// <summary>The connected call. It has no session when there's no voice: the avatar is only shown.</summary>
    private sealed record LiveCall(RTCPeerConnection PeerConnection, PeerConnectionMediaStream Stream, AvatarRendererBase Avatar, AgentSession? Session);

    static async Task Main(string[] args)
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Is(Env("SIPSORCERY_LOG_DEBUG") == "1" ? LogEventLevel.Debug : LogEventLevel.Information)
            .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
            .WriteTo.Console()
            .CreateLogger();
        _loggerFactory = new SerilogLoggerFactory(Log.Logger);
        SIPSorcery.LogFactory.Set(_loggerFactory);
        _logger = _loggerFactory.CreateLogger<Program>();

        // Windows timers default to ~15.6 ms resolution, which stretches the 40 ms frame timer
        // to ~47 ms ticks: the video falls behind the voice. Ask for 1 ms.
        if (OperatingSystem.IsWindows())
        {
            _ = TimeBeginPeriod(1);
        }

        _persona = Env("AVATAR_PERSONA") ?? DEFAULT_PERSONA;
        _gender = Arg(args, "--gender", "AVATAR_GENDER");
        _voice = Arg(args, "--voice", "AVATAR_VOICE");
        bool.TryParse(Env("WAIT_FOR_ICE_GATHERING_TO_SEND_ANSWER"), out _waitForIceGathering);
        _stunUrl = Env("STUN_URL");

        // The models, and the actions next to them.
        var modelsFolder = Path.GetFullPath(Arg(args, "--models", "AVATAR_MODELS_DIR") ?? "models");
        var actionsFolder = Arg(args, "--actions", "AVATAR_VRMA_DIR");
        if (actionsFolder == null && Directory.Exists(Path.Combine(modelsFolder, "vrma")))
        {
            actionsFolder = Path.Combine(modelsFolder, "vrma");
        }
        _catalog = AvatarCatalog.Scan(modelsFolder, actionsFolder, _loggerFactory);

        var named = Arg(args, "--avatar", "AVATAR_MODEL");
        _avatar = _catalog.Find(named) ?? _catalog.Entries.FirstOrDefault();
        if (named != null && !named.Equals(_avatar?.Name, StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("No avatar model called {Name}; starting with {Avatar}.", named, _avatar?.Name ?? "none");
        }
        if (_avatar != null)
        {
            var first = _avatar;
            _ = Task.Run(() => TryLoad(first));          // So the first call doesn't wait for it.
        }

        // The voice, speech recognition and model load in the background, so the page is up
        // straight away; the first call waits for them.
        var voice = VoiceFor(_avatar);
        _engines = Task.Run(() => AgentEngines.LoadAsync(voice, _loggerFactory));

        var builder = WebApplication.CreateBuilder(args);
        builder.Host.UseSerilog();
        if (Env("ASPNETCORE_URLS") == null)
        {
            builder.WebHost.UseUrls(DEFAULT_URL);
        }
        var app = builder.Build();

        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.MapGet("/healthz", () => Results.Ok(new { status = "healthy" }));
        app.MapPost("/offer", HandleOffer);
        app.MapPost("/say", Say);
        app.MapGet("/avatars", () => Results.Json(new
        {
            current = Volatile.Read(ref _avatar)?.Name,
            avatars = _catalog.Entries.Select(e => new { name = e.Name, gender = e.Gender }),
        }));
        app.MapPost("/avatar", SwitchAvatar);
        app.MapGet("/actions", ListActions);
        app.MapPost("/action", PlayAction);
        app.MapGet("/diagnostics", () => Results.Json(Diagnostics()));

        _logger.LogInformation("Browse to {Url} and click Connect.", Env("ASPNETCORE_URLS") ?? DEFAULT_URL);
        await app.RunAsync();
    }

    // --- The call ----------------------------------------------------------------------

    private static async Task<IResult> HandleOffer(HttpRequest request)
    {
        if (!RTCSessionDescriptionInit.TryParse(await ReadBody(request), out var offer))
        {
            return Results.BadRequest("Couldn't parse the SDP offer.");
        }
        _logger.LogDebug("SDP offer:\n{Offer}", offer.sdp);

        // The avatar picked on the page, which the call shows.
        string? named = request.Query["avatar"];
        AvatarCatalog.Entry? picked = null;
        if (!string.IsNullOrWhiteSpace(named) && (picked = _catalog.Find(named)) == null)
        {
            return Results.NotFound($"No avatar model called {named}.");
        }

        await _offerLock.WaitAsync();
        try
        {
            // The first call waits here until the voice, speech recognition and model are loaded.
            var engines = await _engines;

            if (picked != null)
            {
                if (await Task.Run(() => TryLoad(picked)) is not { } model)
                {
                    return Results.Problem($"The avatar model {picked.Name} couldn't be loaded; see the log.");
                }
                ShowAvatar(picked, model);
                await UseVoiceForAsync(picked);   // So the greeting is in its voice.
            }

            _pc?.Close("replaced");
            var pc = CreatePeerConnection(engines);

            var result = pc.setRemoteDescription(offer);
            if (result != SetDescriptionResultEnum.OK)
            {
                _logger.LogWarning("Couldn't set the remote description: {Result}.", result);
                pc.Close("bad offer");
                return Results.BadRequest(result.ToString());
            }

            // Neither side trickles candidates, so behind NAT (STUN_URL) the answer waits for
            // gathering to finish and carries them all.
            var answer = pc.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = _waitForIceGathering });
            await pc.setLocalDescription(answer);
            _pc = pc;

            var answerJson = new RTCSessionDescriptionInit
            {
                type = RTCSdpType.answer,
                sdp = pc.localDescription.sdp.ToString(),
            }.toJSON();
            _logger.LogDebug("SDP answer:\n{Answer}", answerJson);
            return Results.Text(answerJson, "application/json");
        }
        finally
        {
            _offerLock.Release();
        }
    }

    /// <summary>
    /// A peer connection with the call's media stream, avatar and agent session on it. The
    /// session starts when the connection does, and is torn down, avatar included, when it closes.
    /// </summary>
    private static RTCPeerConnection CreatePeerConnection(AgentEngines engines)
    {
        var config = new RTCConfiguration { X_ICEIncludeAllInterfaceAddresses = true };
        if (_stunUrl != null)
        {
            config.iceServers = new List<RTCIceServer> { _stunUrl.ParseStunServer() };
        }
        var pc = new RTCPeerConnection(config);

        // The face: the avatar on screen, or the voice meter when there's no model to draw. Each
        // call has a renderer and encoder of its own; the models are shared.
        var options = new AvatarRendererOptions
        {
            Width = WIDTH,
            Height = HEIGHT,
            FrameRate = FRAME_RATE,
            LoggerFactory = _loggerFactory,
        };
        var encoder = new VP9Codec(VIDEO_BITRATE_KBPS, keyFrameInterval: KEY_FRAME_INTERVAL);
        AvatarRendererBase avatar;
        GlbAvatarRenderer? renderer = null;
        lock (_avatarLock)
        {
            var model = _avatar == null ? null : TryLoad(_avatar);
            if (model != null)
            {
                avatar = renderer = new GlbAvatarRenderer(model, encoder, options);
            }
            else
            {
                avatar = new VoiceMeterRenderer(encoder, options);
                _logger.LogWarning("No avatar model to draw, so the voice meter stands in.");
            }
            _renderer = renderer;
        }

        // The media stream adds the tracks: the audio first, send and receive (the voice out,
        // the browser microphone in; Opus preferred), then the avatar's video, send only.
        var stream = new PeerConnectionMediaStream(pc, new PeerConnectionMediaStreamOptions
        {
            VideoFormats = avatar.GetVideoSourceFormats(),
            LoggerFactory = _loggerFactory,
        });

        // The agent, when there's a voice to speak with: it listens to the caller, answers
        // through the model, speaks the reply and moves the mouth. Without a voice the avatar
        // is only shown.
        AgentSession? session = null;
        if (engines.Voice is { } voice)
        {
            session = new AgentSession(new AgentSessionOptions
            {
                Instructions = _persona,
                Recognizer = engines.CreateRecognizer?.Invoke(),
                ChatClient = engines.ChatClient,
                Synthesizer = voice,
                Avatar = avatar,
                Greeting = GREETING,
                LoggerFactory = _loggerFactory,
            });
            session.OnTranscript += line => _logger.LogInformation("{Speaker}: {Text}{Interrupted}",
                line.Speaker == TranscriptSpeaker.Caller ? "Caller" : "Avatar", line.Text, line.Interrupted ? " ..." : string.Empty);
            session.OnFailed += excp => _logger.LogError(excp, "The agent failed.");
        }
        var call = new LiveCall(pc, stream, avatar, session);

        // A browser that joins late or loses packets asks for a key frame.
        pc.OnReceiveReport += (_, _, report) =>
        {
            if (report.FeedbackMessages?.Any(f => f.Header.PacketType == RTCPReportTypesEnum.PSFB &&
                    (f.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI ||
                     f.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR)) == true)
            {
                avatar.ForceKeyFrame();
            }
        };

        pc.onconnectionstatechange += async state =>
        {
            _logger.LogInformation("Peer connection {State}.", state);
            switch (state)
            {
                case RTCPeerConnectionState.connected:
                    try
                    {
                        if (session != null)
                        {
                            // Puts the avatar's video on the call, starts listening and says the greeting.
                            await session.StartAsync(stream);
                        }
                        else
                        {
                            stream.SetVideoSource(avatar);
                            await avatar.StartVideo();
                            _logger.LogWarning("Connected, but no voice is configured: the avatar can't speak or listen.");
                        }
                        Volatile.Write(ref _call, call);
                    }
                    catch (Exception excp)
                    {
                        _logger.LogError(excp, "The agent couldn't start.");
                        pc.Close("agent failed");
                    }
                    break;

                case RTCPeerConnectionState.failed:
                    pc.Close("ice failed");
                    break;

                case RTCPeerConnectionState.closed:
                    Interlocked.CompareExchange(ref _call, null, call);
                    Interlocked.CompareExchange(ref _pc, null, pc);
                    lock (_avatarLock)
                    {
                        if (_renderer == renderer)
                        {
                            _renderer = null;
                        }
                    }
                    if (session != null)
                    {
                        await session.DisposeAsync();   // Disposes the avatar too.
                    }
                    avatar.Dispose();                   // For a call with no session; a second Dispose does nothing.
                    stream.Dispose();
                    break;
            }
        };

        return pc;
    }

    /// <summary>POST /say: the avatar says a line verbatim, after anything it's already saying.</summary>
    private static async Task<IResult> Say(HttpRequest request)
    {
        var text = await ReadBody(request);
        var session = Volatile.Read(ref _call)?.Session;
        if (session == null)
        {
            return Results.Text(_engines.IsCompletedSuccessfully && _engines.Result.Voice == null
                ? "No voice is configured; see the README."
                : "No call. Click Connect first.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            return Results.BadRequest("Nothing to say.");
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await session.SayAsync(text);
            }
            catch (InvalidOperationException)
            {
                // The call ended first.
            }
            catch (Exception excp)
            {
                _logger.LogError(excp, "Couldn't say {Text}.", text);
            }
        });
        return Results.Ok();
    }

    // --- The avatar --------------------------------------------------------------------

    /// <summary>
    /// POST /avatar: shows another avatar on the call and switches the voice to its gender. A
    /// model not shown before loads first, which can take a second.
    /// </summary>
    private static async Task<IResult> SwitchAvatar(HttpRequest request)
    {
        var name = await ReadBody(request);
        if (_catalog.Find(name) is not { } entry)
        {
            return Results.NotFound($"No avatar model called {name}.");
        }

        var model = await Task.Run(() => TryLoad(entry));
        if (model == null)
        {
            return Results.Problem($"The avatar model {entry.Name} couldn't be loaded; see the log.");
        }

        ShowAvatar(entry, model);
        _ = UseVoiceForAsync(entry);
        return Results.Ok();
    }

    /// <summary>Makes an avatar the one shown, on the call if there is one, and the next call's.</summary>
    private static void ShowAvatar(AvatarCatalog.Entry entry, GlbAvatarModel model)
    {
        bool changed;
        lock (_avatarLock)
        {
            changed = _avatar != entry;
            _avatar = entry;
            _renderer?.SwitchModel(model);
        }
        if (changed)
        {
            _logger.LogInformation("Showing the avatar {Avatar}.", entry.Name);
        }
    }

    /// <summary>Switches the voice to the avatar's gender, once the engines are loaded.</summary>
    private static async Task UseVoiceForAsync(AvatarCatalog.Entry entry)
    {
        try
        {
            var engines = await _engines;
            await engines.UseVoiceAsync(VoiceFor(entry));
        }
        catch (Exception excp)
        {
            _logger.LogError(excp, "Couldn't switch the voice.");
        }
    }

    /// <summary>GET /actions: the VRM Animation clips the avatar on screen can play.</summary>
    private static async Task<IResult> ListActions()
    {
        var entry = Volatile.Read(ref _avatar);
        var model = entry == null ? null : await Task.Run(() => TryLoad(entry));
        return Results.Json(new { avatar = entry?.Name, actions = model?.ActionNames ?? Array.Empty<string>() });
    }

    /// <summary>POST /action: the avatar on the call plays a clip, by name or the start of one.</summary>
    private static async Task<IResult> PlayAction(HttpRequest request)
    {
        var name = await ReadBody(request);
        GlbAvatarRenderer? renderer;
        lock (_avatarLock)
        {
            renderer = _renderer;
        }

        if (renderer == null)
        {
            return Results.Text("No avatar on a call. Click Connect first.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        return renderer.TriggerAction(name) ? Results.Ok() : Results.NotFound($"The avatar has no action {name}.");
    }

    private static GlbAvatarModel? TryLoad(AvatarCatalog.Entry entry)
    {
        try
        {
            return _catalog.Load(entry);
        }
        catch (Exception excp)
        {
            _logger.LogError(excp, "Couldn't load the avatar model {Path}.", entry.Path);
            return null;
        }
    }

    /// <summary>
    /// GET /diagnostics: the avatar, the video encoder, the speech recognition, the model and the
    /// voice the app is running with, the call and the runtime. The engines show as loading until
    /// they're loaded and warmed.
    /// </summary>
    private static object Diagnostics()
    {
        var engines = _engines is { IsCompletedSuccessfully: true } loaded ? loaded.Result : null;
        var entry = Volatile.Read(ref _avatar);
        var model = entry == null ? null : _catalog.Loaded(entry);
        var call = Volatile.Read(ref _call);

        object avatar = entry == null
            ? new
            {
                status = "off",
                engine = "Voice meter",
                where = "in process",
                reason = $"No avatar models (.vrm, .glb, .gltf) in {_catalog.Folder}; set AVATAR_MODELS_DIR or --models.",
            }
            : new
            {
                status = model == null ? "loading" : "ready",
                engine = "glTF/VRM CPU rasteriser (SIPSorcery.RealtimeAgents.Avatars)",
                where = "in process",
                model = entry.Name,
                gender = entry.Gender,
                file = entry.Path,
                triangles = model?.TriangleCount,
                actions = model?.ActionNames.Count,
                lipSync = model is { LipSyncMorphs.Count: > 0 } ? string.Join(", ", model.LipSyncMorphs) : null,
                frame = $"{WIDTH}x{HEIGHT} at {FRAME_RATE} fps",
            };

        return new
        {
            app = "WebRTCVrmAvatar",
            avatar,
            video = new
            {
                codec = "VP9",
                encoder = "vp9.net (managed)",
                bitrate = $"{VIDEO_BITRATE_KBPS} kbps",
                keyFrameInterval = $"{KEY_FRAME_INTERVAL} frames",
            },
            stt = engines?.SttInfo ?? AppDiagnostics.Loading,
            llm = engines?.LlmInfo ?? AppDiagnostics.Loading,
            tts = engines?.TtsInfo ?? AppDiagnostics.Loading,
            call = AppDiagnostics.Call(call?.PeerConnection, call?.Stream, call?.Avatar, call?.Session, _stunUrl, _waitForIceGathering),
            runtime = AppDiagnostics.Runtime(),
        };
    }

    // --- The voice ---------------------------------------------------------------------

    /// <summary>
    /// The voice for an avatar: --voice if given, else one for --gender, else for the
    /// avatar's own gender (its female or male folder), else female.
    /// </summary>
    private static VoiceChoice VoiceFor(AvatarCatalog.Entry? avatar)
    {
        bool female = (_gender ?? avatar?.Gender)?.Trim().ToLowerInvariant() switch
        {
            "male" or "m" or "man" => false,
            _ => true,
        };
        return new VoiceChoice(SherpaVoiceFolder(female), female);
    }

    private static string SherpaVoiceFolder(bool female)
    {
        if (_voice != null)
        {
            // The folder's full name, or the end of a Piper voice's: amy-medium is vits-piper-en_US-amy-medium.
            foreach (var folder in new[] { Path.Combine(SHERPA_TTS_DIR, _voice), Path.Combine(SHERPA_TTS_DIR, $"vits-piper-en_US-{_voice}") })
            {
                if (Directory.Exists(folder))
                {
                    return folder;
                }
            }
            _logger.LogWarning("No sherpa voice {Voice} in {Folder}; using the default.", _voice, SHERPA_TTS_DIR);
        }

        if (female && FemaleVoices.Select(v => Path.Combine(SHERPA_TTS_DIR, v)).FirstOrDefault(Directory.Exists) is { } femaleVoice)
        {
            return femaleVoice;
        }
        return Path.Combine(SHERPA_TTS_DIR, MALE_VOICE);
    }

    // --- Plumbing ----------------------------------------------------------------------

    /// <summary>An option from the command line (<c>--name value</c> or <c>--name=value</c>), else the environment.</summary>
    private static string? Arg(string[] args, string flag, string envVar)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(flag + "=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i][(flag.Length + 1)..];
            }
            if (args[i].Equals(flag, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }
        }
        return Env(envVar);
    }

    private static string? Env(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static async Task<string> ReadBody(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        return (await reader.ReadToEndAsync()).Trim();
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);
}

public static class StunServerExtensions
{
    /// <summary>A STUN or TURN server from <c>url[;username;password]</c>.</summary>
    public static RTCIceServer ParseStunServer(this string stunServer)
    {
        var fields = stunServer.Split(';');

        return new RTCIceServer
        {
            urls = fields[0],
            username = fields.Length > 1 ? fields[1] : null,
            credential = fields.Length > 2 ? fields[2] : null,
            credentialType = RTCIceCredentialType.password
        };
    }
}
