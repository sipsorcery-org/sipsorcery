//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: The avatar bench. Plays canned lines through an AgentSession to
// a browser, so avatars, video encoders and the lip-sync lead can be compared
// by eye, and by numbers, with no model, microphone or live speech engine in
// the loop: the same lines, the same audio, every time.
//
// The page (wwwroot/index.html) picks the avatar and the encoder, connects,
// plays lines, cuts them off, and moves the lead while you watch. The call is
// the real thing: SIPSorcery.RealtimeAgents' AgentSession on its
// PeerConnectionMediaStream, as an application would use them.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
// 01 Dec 2026  Aaron Clauson   Wav2Lip on a photo of your own, set here.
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
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorceryMedia.FFmpeg;
using Wav2LipAvatar;

namespace AvatarBench;

public class Program
{
    private const string DEFAULT_URL = "http://localhost:8090";

    private const string USAGE =
        """
        Usage: dotnet run -- [options]

        Plays canned lines through an AgentSession to the browser, to compare avatars,
        video encoders and the lip-sync lead.

          --urls <url>        Where the web server listens. The default is http://localhost:8090.
          --lines <dir>       Where the lines' WAVs are. The default is lines/ beside lines.txt.
          --make-lines        Speak every line in lines.txt again with the local voice.
          --voice <dir>       A sherpa-onnx VITS voice for the lines and typed text. The default
                              is C:\tools\sherpa-tts\vits-piper-en_US-ryan-high (SHERPA_MODEL_DIR).
          --lead <ms>         The face's lead over the voice a call starts with. The default is 0.
          --stun <url>        A STUN server for the ICE candidates.
          --bind-port <port>  The UDP port for the media. The default lets the OS choose.
          --ffmpeg-path <dir> Where the FFmpeg shared libraries are, if they aren't found on their own.
          --vrm <file>        The glTF avatar's model, a .vrm, .glb or .gltf (AVATAR_GLB_PATH). The
                              default is maxheadroom's Seed-san, at C:\dev\maxheadroom.
          --vrma <dir>        Its VRM Animation actions (AVATAR_VRMA_DIR). The default is a vrma
                              folder beside the model, or up to two folders above it.
          --wav2lip-model <file>
                              The Wav2Lip model (WAV2LIP_ONNX). The default is wav2lip_gan.onnx, or
                              wav2lip.onnx, in C:\tools\wav2lip\wav2lip-onnx\checkpoints.
          --persona <file>    The photo Wav2Lip animates (WAV2LIP_PERSONA): front-facing, mouth
                              closed, stretched to 640x480. Wav2Lip needs it and --face-box.
          --face-box <box>    Where the face is in that 640x480 frame, eyebrows to chin
                              (WAV2LIP_FACE_BOX): top,bottom,left,right in pixels.
          --eyes <boxes>      The eyes, to blink (WAV2LIP_EYES): x,y,width,height in pixels, the
                              two separated by ';'.
        """;

    private const string DEFAULT_VRM = @"C:\dev\maxheadroom\src\Max\AvatarModels\male\Seed-san.vrm";
    private const string DEFAULT_WAV2LIP_DIR = @"C:\tools\wav2lip\wav2lip-onnx\checkpoints";

    public record SayRequest(string? Line, string? Text, int? CutAfterMs);

    public record LeadRequest(int Ms);

    public record PlayAllRequest(int? GapMs);

    static async Task<int> Main(string[] args)
    {
        Console.WriteLine("Avatar bench");

        if (args.Any(a => a is "-h" or "--help" or "-?" or "/?"))
        {
            Console.WriteLine(USAGE);
            return 0;
        }

        // A flag with no value, which ASP.NET's command line configuration can't take.
        bool remakeLines = args.Contains("--make-lines");
        args = args.Where(a => a != "--make-lines").ToArray();

        var builder = WebApplication.CreateBuilder(args);
        var config = builder.Configuration;

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft", LogEventLevel.Information)
            .MinimumLevel.Override("SIPSorcery.Net", LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.Console()
            .CreateLogger();
        builder.Host.UseSerilog();

        var factory = new SerilogLoggerFactory(Log.Logger);
        SIPSorcery.LogFactory.Set(factory);
        var logger = factory.CreateLogger<Program>();

        if (OperatingSystem.IsWindows())
        {
            // The renderers' frame timers and the audio clock want 1 ms timer ticks, not 15.6.
            TimeBeginPeriod(1);
        }

        // Without FFmpeg the page still has the managed encoders.
        string? ffmpegUnavailable = null;
        try
        {
            FFmpegInit.Initialise(FfmpegLogLevelEnum.AV_LOG_WARNING, config["ffmpeg-path"], logger);
        }
        catch (Exception excp)
        {
            ffmpegUnavailable = $"FFmpeg's shared libraries couldn't be loaded: {excp.Message.Split('\n')[0]}";
            logger.LogWarning("{Unavailable}", ffmpegUnavailable);
        }

        var (vrm, vrmUnavailable) = VrmModel(config, factory, logger);
        var (wav2lip, wav2lipUnavailable) = Wav2LipSettings(config, factory, logger);
        var avatars = Catalog.Avatars(vrm, vrmUnavailable, wav2lip, wav2lipUnavailable, factory);
        var videos = Catalog.Videos(ffmpegUnavailable);
        if (wav2lip != null)
        {
            // Pays the model load and DirectML compile now rather than on the first call.
            _ = Wav2LipAvatarRenderer.PreloadAsync(wav2lip.ModelPath);
        }
        if (vrm != null)
        {
            // Loads and decodes the model now; every call's renderer shares it.
            _ = Task.Run(() => vrm.Value);
        }

        string root = FindBenchRoot(builder.Environment.ContentRootPath);
        var voice = LocalVoice.TryLoad(config["voice"] ?? Environment.GetEnvironmentVariable("SHERPA_MODEL_DIR") ?? LocalVoice.DEFAULT_MODEL_DIR, factory, logger);
        string linesDir = config["lines"] ?? Path.Combine(root, "lines");
        var lines = LineLibrary.Load(Path.Combine(root, "lines.txt"), linesDir, voice, remakeLines, logger);
        logger.LogInformation("{Count} lines ({Seconds:0} s of speech) from {Dir}.", lines.Count, lines.Sum(l => l.DurationMs) / 1000.0, linesDir);

        var bench = new Bench(lines, voice, TimeSpan.FromMilliseconds(config.GetValue("lead", 0)), factory);

        var iceServers = new List<RTCIceServer>();
        if (!string.IsNullOrWhiteSpace(config["stun"]))
        {
            iceServers.Add(new RTCIceServer { urls = config["stun"] });
        }
        int bindPort = config.GetValue("bind-port", 0);

        if (string.IsNullOrWhiteSpace(config["urls"]))
        {
            builder.WebHost.UseUrls(DEFAULT_URL);
        }

        var app = builder.Build();
        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseWebSockets();

        app.MapGet("/catalog", () => new
        {
            avatars = avatars.Select(a => new { id = a.Id, name = a.Name, description = a.Description, hasVideo = a.Create != null, unavailable = a.Unavailable }),
            videos = videos.Select(v => new { id = v.Id, name = v.Name, codec = v.Codec.ToString(), unavailable = v.Unavailable }),
            lines = lines.Select(l => new { id = l.Id, label = l.Label, text = l.Text, durationMs = l.DurationMs, source = l.Source }),
            voice = voice?.VoiceName,
            leadMs = (int)bench.Lead.TotalMilliseconds,
        });

        app.Map("/ws", context => HandleWebSocket(context, bench, avatars, videos, iceServers, bindPort, logger));

        app.MapPost("/say", (SayRequest request) =>
        {
            var line = request.Line == null ? null : lines.FirstOrDefault(l => l.Id == request.Line);
            if (request.Line != null && line == null)
            {
                return Results.NotFound($"No line {request.Line}.");
            }
            return bench.Say(line, request.Text, request.CutAfterMs) ? Results.Ok() : Results.Conflict("No call.");
        });

        app.MapPost("/play-all", (PlayAllRequest request) =>
            bench.PlayAll(Math.Clamp(request.GapMs ?? 700, 0, 10_000)) ? Results.Ok() : Results.Conflict("No call."));

        app.MapPost("/stop", () =>
        {
            bench.Stop();
            return Results.Ok();
        });

        app.MapPost("/hangup", () =>
        {
            bench.HangUp();
            return Results.Ok();
        });

        app.MapPost("/lead", (LeadRequest request) =>
        {
            bench.Lead = TimeSpan.FromMilliseconds(Math.Clamp(request.Ms, 0, 2000));
            return Results.Ok(new { leadMs = (int)bench.Lead.TotalMilliseconds });
        });

        app.MapGet("/stats", () => bench.Stats());

        app.Lifetime.ApplicationStarted.Register(() =>
            logger.LogInformation("Open {Urls} in a browser, pick an avatar and an encoder, and connect.", string.Join(" or ", app.Urls)));

        await app.RunAsync();
        voice?.Dispose();
        return 0;
    }

    /// <summary>
    /// Signalling for one call; the page puts its choice in the query string,
    /// /ws?avatar=cartoon&amp;video=vp9-net. The server offers, the page answers.
    /// </summary>
    private static async Task HandleWebSocket(HttpContext context, Bench bench, List<AvatarOption> avatars, List<VideoOption> videos,
        List<RTCIceServer> iceServers, int bindPort, Microsoft.Extensions.Logging.ILogger logger)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var avatar = avatars.FirstOrDefault(a => a.Id == context.Request.Query["avatar"]);
        var video = videos.FirstOrDefault(v => v.Id == context.Request.Query["video"]);
        string? error = avatar == null ? "Unknown avatar."
            : avatar.Unavailable != null ? $"{avatar.Name} isn't available: {avatar.Unavailable}"
            : avatar.Create != null && video == null ? "Unknown video encoder."
            : avatar.Create != null && video!.Unavailable != null ? $"{video.Name} isn't available: {video.Unavailable}"
            : null;
        if (error != null)
        {
            logger.LogWarning("Web socket refused: {Error}", error);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync(error);
            return;
        }

        var webSocket = await context.WebSockets.AcceptWebSocketAsync();
        var peer = new WebRTCWebSocketPeerAspNet(
            webSocket,
            pcConfig =>
            {
                pcConfig.iceServers = iceServers;
                return Task.FromResult(bench.CreateCall(pcConfig, bindPort, avatar!, avatar!.Create != null ? video : null));
            },
            new RTCConfiguration { X_ICEIncludeAllInterfaceAddresses = true },
            RTCSdpType.offer);

        await peer.Run();
    }

    /// <summary>
    /// The glTF avatar's model, from --vrm, AVATAR_GLB_PATH or the default, and its
    /// actions, from --vrma, AVATAR_VRMA_DIR or a vrma folder near it. Loaded on first
    /// use; null, with the reason, when the file isn't there.
    /// </summary>
    private static (Lazy<SIPSorcery.RealtimeAgents.Avatars.GlbAvatarModel>? Model, string? Unavailable) VrmModel(
        IConfiguration config, ILoggerFactory factory, Microsoft.Extensions.Logging.ILogger logger)
    {
        string path = config["vrm"] ?? Environment.GetEnvironmentVariable("AVATAR_GLB_PATH") ?? DEFAULT_VRM;
        if (!File.Exists(path))
        {
            return (null, $"Its model isn't on disk ({path}); set --vrm or AVATAR_GLB_PATH.");
        }

        string? actions = config["vrma"] ?? Environment.GetEnvironmentVariable("AVATAR_VRMA_DIR");
        if (actions == null)
        {
            var folder = Path.GetDirectoryName(Path.GetFullPath(path));
            for (int up = 0; up <= 2 && folder != null && actions == null; up++, folder = Path.GetDirectoryName(folder))
            {
                string candidate = Path.Combine(folder, "vrma");
                actions = Directory.Exists(candidate) ? candidate : null;
            }
        }

        logger.LogInformation("glTF avatar {Model}, actions from {Actions}.", path, actions ?? "nowhere");
        return (new Lazy<SIPSorcery.RealtimeAgents.Avatars.GlbAvatarModel>(
            () => SIPSorcery.RealtimeAgents.Avatars.GlbAvatarModel.Load(path, actions, loggerFactory: factory)), null);
    }

    /// <summary>
    /// The Wav2Lip head's model, from --wav2lip-model, WAV2LIP_ONNX or the usual folder, and
    /// the photo it animates, from --persona or WAV2LIP_PERSONA, with the face's box and eyes
    /// in it. There's no default photo, so it's unavailable until one is set. Null, with the
    /// reason, when something's missing or wrong.
    /// </summary>
    private static (Wav2LipAvatarOptions? Options, string? Unavailable) Wav2LipSettings(
        IConfiguration config, ILoggerFactory factory, Microsoft.Extensions.Logging.ILogger logger)
    {
        string? model = Setting(config, "wav2lip-model", "WAV2LIP_ONNX")
            ?? new[] { "wav2lip_gan.onnx", "wav2lip.onnx" }.Select(f => Path.Combine(DEFAULT_WAV2LIP_DIR, f)).FirstOrDefault(File.Exists);
        if (model == null || !File.Exists(model))
        {
            return (null, $"Its model isn't on disk ({model ?? DEFAULT_WAV2LIP_DIR}); set --wav2lip-model or WAV2LIP_ONNX.");
        }

        string? persona = Setting(config, "persona", "WAV2LIP_PERSONA");
        string? faceBox = Setting(config, "face-box", "WAV2LIP_FACE_BOX");
        if (persona == null || faceBox == null)
        {
            return (null, "It needs a photo of a face and where the face is in it: set --persona and --face-box (WAV2LIP_PERSONA, WAV2LIP_FACE_BOX).");
        }
        if (!File.Exists(persona))
        {
            return (null, $"Its photo isn't on disk ({persona}).");
        }

        try
        {
            var options = new Wav2LipAvatarOptions
            {
                ModelPath = model,
                PersonaPath = persona,
                FaceBox = Wav2LipAvatarOptions.ParseFaceBox(faceBox)!.Value,
                Eyes = Wav2LipAvatarOptions.ParseEyes(Setting(config, "eyes", "WAV2LIP_EYES")!),
                LoggerFactory = factory,
            };
            options.Validate();
            logger.LogInformation("Wav2Lip on {Persona}, face box {FaceBox}, with {Model}.", persona, options.FaceBox, model);
            return (options, null);
        }
        catch (Exception excp) when (excp is FormatException or ArgumentException)
        {
            return (null, excp.Message);
        }
    }

    /// <summary>A setting from the command line or, failing that, the environment; null if neither has it.</summary>
    private static string? Setting(IConfiguration config, string key, string environmentVariable)
    {
        string? value = config[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            value = Environment.GetEnvironmentVariable(environmentVariable);
        }
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>The folder with lines.txt: the content root, or up from the binaries when run from elsewhere.</summary>
    private static string FindBenchRoot(string contentRoot)
    {
        if (File.Exists(Path.Combine(contentRoot, "lines.txt")))
        {
            return contentRoot;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "lines.txt")))
            {
                return dir.FullName;
            }
        }
        return contentRoot;
    }

    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);
}
