//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: A WebRTC demo of a talking "Max Headroom" avatar, put on the call by
// the SIPSorcery.RealtimeAgents library: an AgentSession per call, on a
// PeerConnectionMediaStream. The avatar is a photoreal Wav2Lip head (the Wav2LipAvatar
// example library, with Max's look in MaxWav2LipAvatarRenderer) or a SkiaSharp cartoon.
//
// The whole AI stack runs IN-PROCESS by default: speech recognition and the voice
// via sherpa-onnx, replies via LLamaSharp and the lip sync via onnxruntime. Each
// engine is used when its model files are in the conventional folders (see the
// README's "Everything in-process" section) - no env vars needed.
//
// TALK to the avatar: the browser sends its microphone over the same WebRTC
// connection, and the session recognises each utterance, asks the model and
// speaks the reply. Talk over it and it stops to listen.
//
// Endpoints:
//   POST /offer  - WebRTC SDP offer/answer exchange (called by the browser). The
//                  audio track is send/recv: the avatar's voice out, the mic in.
//   POST /say    - body = text. The avatar says it verbatim.
//   GET  /events - server-sent events, a JSON {type, text, interrupted} for each
//                  line of the conversation ("caller" or "agent"), for the page's
//                  speech log.
//
// Configuration (environment variables, all optional):
//   SHERPA_MODEL_DIR / SHERPA_STT_DIR / SHERPA_STT_PROVIDER - sherpa voice and speech
//                          recognition model folders, and the recogniser's provider.
//   LLM_GGUF / LLM_GPU_LAYERS - in-process LLM model path + GPU offload layers.
//   LLM_ENDPOINT / LLM_MODEL / LLM_API_KEY - OpenAI-compatible endpoint alternative
//                          (Ollama / LM Studio / hosted gateway), through
//                          Microsoft.Extensions.AI.OpenAI.
//   AVATAR_RENDERER      - wav2lip | cartoon. Defaults to wav2lip when its model
//                          files exist.
//   WAV2LIP_ONNX / NEURAL_PERSONA / NEURAL_MATTE / NEURAL_FACE_BOX / NEURAL_EYES -
//                          avatar model, persona image, matte and persona geometry.
//   VISEME_LEAD_MS       - ms to lead the mouth ahead of the audio (default 0).
//   ELEVENLABS_API_KEY (+ ELEVENLABS_VOICE_ID/MODEL/STT_MODEL/STREAMING/...) - cloud
//                          speech engines; when set they take priority for the voice
//                          and speech recognition.
//   WAIT_FOR_ICE_GATHERING_TO_SEND_ANSWER / STUN_URL - ICE options.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Moved onto AgentSession and the RealtimeAgents
//                              engine packages; the typed /ask endpoint went.
// 30 Nov 2026  Aaron Clauson   LLM_ENDPOINT through Microsoft.Extensions.AI.OpenAI.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.ClientModel;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using MaxHeadroomAvatars;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI;
using Serilog;
using Serilog.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.ElevenLabs;
using SIPSorcery.RealtimeAgents.LlamaSharp;
using SIPSorcery.RealtimeAgents.Sherpa;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.FFmpeg;
using Wav2LipAvatar;

namespace demo;

class Program
{
    /// <summary>Who the model plays.</summary>
    private const string INSTRUCTIONS =
        "You are Max Headroom, the stuttering, wisecracking 1980s computer-generated TV host. " +
        "Reply in one or two short, punchy, slightly sarcastic sentences. Keep it light and witty. " +
        "Plain text only, no stage directions or emojis.";

    private const string GREETING = "M-m-max Headroom here. Welcome to the show!";

    // The conventional model locations; see the README's "Everything in-process" section.
    private const string DEFAULT_SHERPA_VOICE_DIR = @"C:\tools\sherpa-tts\vits-piper-en_US-ryan-high";
    private const string DEFAULT_SHERPA_STT_ROOT = @"C:\tools\sherpa-stt";
    private const string DEFAULT_LLM_DIR = @"C:\tools\llm";

    // Max's ElevenLabs voice, Callum - Husky Trickster, unless ELEVENLABS_VOICE_ID picks another.
    private const string DEFAULT_ELEVENLABS_VOICE_ID = "fs2OqxduwXgp9foh2xjK";

    private const int AVATAR_TEST_FRAMES = 100;

    private static ILoggerFactory _loggerFactory = NullLoggerFactory.Instance;
    private static Microsoft.Extensions.Logging.ILogger _logger = NullLogger.Instance;
    private static readonly ConcurrentDictionary<Guid, Channel<string>> _uiEventClients = new();

    // The engines, loaded once in the background and shared by the calls.
    private static Task<Engines> _engines;

    // The demo drives a single connected viewer.
    private static AgentSession _session;

    private static bool _useWav2Lip;
    private static TimeSpan _avatarLead = TimeSpan.Zero;
    private static bool _waitForIceGatheringToSendAnswer;
    private static string _stunUrl;

    /// <summary>The engines: the voice and the model are shared, and each call gets a recogniser of its own.</summary>
    private sealed record Engines(ISpeechSynthesizer Synthesizer, Func<ISpeechRecognizer> CreateRecognizer, IChatClient ChatClient);

    static async Task Main()
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Debug)
            .Enrich.FromLogContext()
            .WriteTo.Console()
            .CreateLogger();

        _loggerFactory = new SerilogLoggerFactory(Log.Logger);
        SIPSorcery.LogFactory.Set(_loggerFactory);
        _logger = _loggerFactory.CreateLogger<Program>();

        _logger.LogInformation("WebRTC Max Headroom Avatar Demo");

        // Windows timers default to ~15.6ms resolution, which stretches the 25fps render
        // timer to ~46ms ticks - video falls behind the (correctly paced) audio and the lip
        // sync drifts. Ask for 1ms resolution, the same fix the Python sidecar needed.
        if (OperatingSystem.IsWindows())
        {
            _ = TimeBeginPeriod(1);
        }

        var argv = Environment.GetCommandLineArgs();

        // Quick visual sanity check: render a few frames to PNG and exit.
        if (Array.Exists(argv, a => a == "--snapshot"))
        {
            using var preview = new CartoonAvatarRenderer(loggerFactory: _loggerFactory);
            foreach (var v in new[] { 0, 2, 7, 21 })
            {
                preview.SaveSnapshot($"maxheadroom_viseme{v}.png", v);
            }
            _logger.LogInformation("Wrote snapshot PNGs to {Dir}.", Environment.CurrentDirectory);
            return;
        }

        // Golden-file check of the C# mel front-end against a librosa-generated reference:
        //   --mel-test <raw-int16-pcm> <reference-csv>
        // (the reference was produced with Wav2Lip's Python audio.py; see MelSpectrogram.cs).
        int melTestIdx = Array.IndexOf(argv, "--mel-test");
        if (melTestIdx >= 0 && melTestIdx + 2 < argv.Length)
        {
            RunMelTest(argv[melTestIdx + 1], argv[melTestIdx + 2]);
            return;
        }

        // Render in-process Wav2Lip frames from raw 16 kHz PCM to PNGs and exit:
        //   --avatar-test <raw-int16-pcm> <out-dir>
        int avatarTestIdx = Array.IndexOf(argv, "--avatar-test");
        if (avatarTestIdx >= 0 && avatarTestIdx + 2 < argv.Length)
        {
            var bytes = File.ReadAllBytes(argv[avatarTestIdx + 1]);
            var pcm = new short[bytes.Length / 2];
            Buffer.BlockCopy(bytes, 0, pcm, 0, pcm.Length * 2);
            using var renderer = new MaxWav2LipAvatarRenderer(encoder: null, _loggerFactory);
            var sw = Stopwatch.StartNew();
            renderer.TestRenderFrames(pcm, argv[avatarTestIdx + 2], AVATAR_TEST_FRAMES);
            _logger.LogInformation("Rendered {Count} in-process frames in {Ms} ms ({PerFrame:F1} ms/frame) to {Dir}.",
                AVATAR_TEST_FRAMES, sw.ElapsedMilliseconds, sw.ElapsedMilliseconds / (double)AVATAR_TEST_FRAMES,
                argv[avatarTestIdx + 2]);
            return;
        }

        // Synthesise a phrase to a WAV and exit - checks the voice without a browser.
        int ttsTestIdx = Array.IndexOf(argv, "--tts-test");
        if (ttsTestIdx >= 0)
        {
            var text = ttsTestIdx + 1 < argv.Length ? argv[ttsTestIdx + 1] : "Max Headroom here, live and in stereo.";
            await RunTtsTest(text);
            return;
        }

        // A round trip and exit: the sherpa voice says a phrase and the sherpa recogniser
        // transcribes it - checks both without a browser.
        int sttTestIdx = Array.IndexOf(argv, "--stt-test");
        if (sttTestIdx >= 0)
        {
            var text = sttTestIdx + 1 < argv.Length ? argv[sttTestIdx + 1] : "The quick brown fox jumps over the lazy dog.";
            RunSttTest(text);
            return;
        }

        // One in-character reply and exit - checks the model without a browser.
        int llmTestIdx = Array.IndexOf(argv, "--llm-test");
        if (llmTestIdx >= 0)
        {
            var prompt = llmTestIdx + 1 < argv.Length ? argv[llmTestIdx + 1] : "What do you think of television these days?";
            await RunLlmTest(prompt);
            return;
        }

        if (int.TryParse(Environment.GetEnvironmentVariable("VISEME_LEAD_MS"), out var lead))
        {
            _avatarLead = TimeSpan.FromMilliseconds(lead);
        }
        bool.TryParse(Environment.GetEnvironmentVariable("WAIT_FOR_ICE_GATHERING_TO_SEND_ANSWER"), out _waitForIceGatheringToSendAnswer);
        _stunUrl = Environment.GetEnvironmentVariable("STUN_URL");

        // The in-process Wav2Lip head whenever its model and persona files are there (the
        // cartoon needs nothing, so it's the fallback). AVATAR_RENDERER overrides: wav2lip | cartoon.
        var rendererKind = Environment.GetEnvironmentVariable("AVATAR_RENDERER");
        _useWav2Lip = string.IsNullOrWhiteSpace(rendererKind)
            ? MaxWav2LipAvatarRenderer.FilesPresent()
            : string.Equals(rendererKind, "wav2lip", StringComparison.OrdinalIgnoreCase);
        _logger.LogInformation("The avatar is the {Kind}{Default}.", _useWav2Lip ? "in-process Wav2Lip head" : "cartoon",
            string.IsNullOrWhiteSpace(rendererKind) ? " (AVATAR_RENDERER not set)" : string.Empty);

        // Load and warm the engines in the background, so the app serves while they do and the
        // first call doesn't pay their one-time costs (weights page-in, DirectML kernel
        // compilation, first synthesis). A call that comes in sooner waits for them.
        _engines = Task.Run(LoadEnginesAsync);
        if (_useWav2Lip)
        {
            _ = MaxWav2LipAvatarRenderer.PreloadAsync();
        }

        var builder = WebApplication.CreateBuilder();
        builder.Host.UseSerilog();
        var app = builder.Build();

        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.MapGet("/healthz", () => Results.Ok(new { status = "healthy" }));
        app.MapGet("/events", StreamUiEvents);
        app.MapPost("/offer", HandleOffer);

        app.MapPost("/say", async (HttpRequest request) =>
        {
            var text = await ReadBody(request);
            var session = _session;
            if (session == null)
            {
                return Results.BadRequest(_engines.IsCompletedSuccessfully && _engines.Result.Synthesizer == null
                    ? "No voice configured. Download a voice folder to C:\\tools\\sherpa-tts or set SHERPA_MODEL_DIR / ELEVENLABS_API_KEY, then restart."
                    : "No active call. Connect a viewer in the browser first.");
            }
            _ = SayAsync(session, text);
            return Results.Ok();
        });

        await app.RunAsync();
    }

    private static async Task<IResult> HandleOffer(HttpRequest request)
    {
        var sdpOffer = await ReadBody(request);
        _logger.LogDebug("Received SDP offer:\n{offer}", sdpOffer);

        var engines = await _engines;
        var pc = CreatePeerConnection(engines);

        var result = pc.setRemoteDescription(new RTCSessionDescriptionInit { sdp = sdpOffer, type = RTCSdpType.offer });
        if (result != SetDescriptionResultEnum.OK)
        {
            _logger.LogError("Failed to set remote description: {Result}", result);
            pc.Close("bad offer");
            return Results.BadRequest(result.ToString());
        }

        var answer = pc.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = _waitForIceGatheringToSendAnswer });
        _logger.LogDebug("Created SDP answer (wait for ICE gathering was {WaitForIceGathering}):\n{answer}", _waitForIceGatheringToSendAnswer, answer.sdp);
        await pc.setLocalDescription(answer);

        return Results.Text(pc.localDescription.sdp.ToString());
    }

    /// <summary>
    /// A peer connection with the call's media stream and agent session on it. The session
    /// starts when the connection does, and is torn down, avatar included, when it closes.
    /// </summary>
    private static RTCPeerConnection CreatePeerConnection(Engines engines)
    {
        var config = new RTCConfiguration
        {
            X_ICEIncludeAllInterfaceAddresses = true
        };

        if (!string.IsNullOrWhiteSpace(_stunUrl))
        {
            config.iceServers = new List<RTCIceServer> { _stunUrl.ParseStunServer() };
        }

        var pc = new RTCPeerConnection(config);

        AvatarRendererBase renderer = _useWav2Lip
            ? new MaxWav2LipAvatarRenderer(new FFmpegVideoEncoder(), _loggerFactory)
            : new CartoonAvatarRenderer(new FFmpegVideoEncoder(), _loggerFactory);

        // The media stream adds the tracks: a send/recv audio track (the voice out, the mic in;
        // Opus, else G.711 or G.722) and the avatar's send-only video. The video is H264, as
        // the demo has always offered: every browser decodes it, in hardware on most.
        var stream = new PeerConnectionMediaStream(pc, new PeerConnectionMediaStreamOptions
        {
            VideoFormats = renderer.GetVideoSourceFormats().Where(f => f.Codec == VideoCodecsEnum.H264).ToList(),
            LoggerFactory = _loggerFactory,
        });

        // The cascade needs a voice. Without one the face still shows, but can't speak or listen.
        AgentSession session = null;
        if (engines.Synthesizer != null)
        {
            session = new AgentSession(new AgentSessionOptions
            {
                Instructions = INSTRUCTIONS,
                Recognizer = engines.CreateRecognizer?.Invoke(),
                ChatClient = engines.ChatClient,
                Synthesizer = engines.Synthesizer,
                Avatar = renderer,
                AvatarLead = _avatarLead,
                Greeting = GREETING,
                LoggerFactory = _loggerFactory,
            });
            session.OnTranscript += PublishUiEvent;
            session.OnFailed += excp => _logger.LogError(excp, "The agent failed.");
        }

        // A browser that joins late or loses packets asks for a key frame.
        pc.OnReceiveReport += (_, _, report) =>
        {
            if (report.FeedbackMessages?.Any(f => f.Header.PacketType == RTCPReportTypesEnum.PSFB &&
                    (f.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.PLI ||
                     f.Header.PayloadFeedbackMessageType == PSFBFeedbackTypesEnum.FIR)) == true)
            {
                renderer.ForceKeyFrame();
            }
        };

        pc.onconnectionstatechange += async (state) =>
        {
            _logger.LogDebug("Peer connection state change to {State}.", state);

            switch (state)
            {
                case RTCPeerConnectionState.connected:
                    try
                    {
                        if (session != null)
                        {
                            // Puts the avatar's video on the call, starts listening and says the greeting.
                            await session.StartAsync(stream);
                            _session = session;
                        }
                        else
                        {
                            stream.SetVideoSource(renderer);
                            await renderer.StartVideo();
                            _logger.LogWarning("Connected, but no voice is configured: the avatar can't speak or listen.");
                        }
                    }
                    catch (Exception excp)
                    {
                        _logger.LogError(excp, "The agent couldn't start.");
                        pc.Close("agent failed");
                    }
                    break;

                case RTCPeerConnectionState.failed:
                    pc.Close("ice disconnection");
                    break;

                case RTCPeerConnectionState.closed:
                    Interlocked.CompareExchange(ref _session, null, session);
                    if (session != null)
                    {
                        await session.DisposeAsync();   // Disposes the avatar too.
                    }
                    renderer.Dispose();                 // For a call with no session; a second Dispose does nothing.
                    stream.Dispose();
                    break;
            }
        };

        pc.oniceconnectionstatechange += (state) => _logger.LogDebug("ICE connection state change to {State}.", state);

        return pc;
    }

    /// <summary>Says a line from /say; it waits its turn behind anything already being said.</summary>
    private static async Task SayAsync(AgentSession session, string text)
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
            _logger.LogError(excp, "Error saying {Text}.", text);
        }
    }

    /// <summary>Streams the conversation to each open browser using server-sent events.</summary>
    private static async Task StreamUiEvents(HttpContext context)
    {
        context.Response.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        context.Response.Headers.Append("X-Accel-Buffering", "no");

        var clientId = Guid.NewGuid();
        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });
        _uiEventClients[clientId] = channel;

        try
        {
            await context.Response.WriteAsync(": connected\n\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            await foreach (var message in channel.Reader.ReadAllAsync(context.RequestAborted))
            {
                await context.Response.WriteAsync($"data: {message}\n\n", context.RequestAborted);
                await context.Response.Body.FlushAsync(context.RequestAborted);
            }
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            // The browser closed or refreshed the page.
        }
        finally
        {
            _uiEventClients.TryRemove(clientId, out _);
            channel.Writer.TryComplete();
        }
    }

    private static void PublishUiEvent(TranscriptLine line)
    {
        var type = line.Speaker == TranscriptSpeaker.Caller ? "caller" : "agent";
        var message = JsonSerializer.Serialize(new { type, text = line.Text, interrupted = line.Interrupted });
        foreach (var client in _uiEventClients.Values)
        {
            client.Writer.TryWrite(message);
        }
    }

    // --- The engines --------------------------------------------------------------------

    /// <summary>
    /// Loads the engines from configuration and warms them. ElevenLabs (cloud) takes the voice
    /// and speech recognition if its API key is set, else sherpa-onnx in process when its model
    /// folders are there. A missing engine is logged, not thrown: the avatar then can't speak
    /// (no voice) or can't listen (no recogniser).
    /// </summary>
    private static async Task<Engines> LoadEnginesAsync()
    {
        ISpeechSynthesizer synthesizer = null;
        Func<ISpeechRecognizer> createRecognizer = null;
        var warmables = new List<IWarmable>();

        var elevenLabs = ElevenLabsFromEnvironment();
        if (elevenLabs != null)
        {
            bool streaming = string.Equals(Environment.GetEnvironmentVariable("ELEVENLABS_STREAMING"), "true", StringComparison.OrdinalIgnoreCase);
            synthesizer = streaming ? new ElevenLabsStreamingSpeechSynthesizer(elevenLabs) : new ElevenLabsSpeechSynthesizer(elevenLabs);
            createRecognizer = streaming
                ? () => new ElevenLabsRealtimeSpeechRecognizer(elevenLabs)
                : () => new ElevenLabsSpeechRecognizer(elevenLabs);
            _logger.LogInformation("The voice and speech recognition are ElevenLabs ({Mode}).", streaming ? "streaming" : "batch");
        }
        else
        {
            var voice = Load("the sherpa voice", LoadSherpaVoice);
            if (voice != null)
            {
                synthesizer = voice;
                warmables.Add(voice);
            }
            var recognizerModel = Load("the sherpa speech recogniser", LoadSherpaRecognizerModel);
            if (recognizerModel != null)
            {
                createRecognizer = () => new SherpaSpeechRecognizer(recognizerModel);
                warmables.Add(new SherpaSpeechRecognizer(recognizerModel));
            }
        }

        if (synthesizer == null)
        {
            _logger.LogWarning("No voice configured (download a voice folder to C:\\tools\\sherpa-tts or set SHERPA_MODEL_DIR / ELEVENLABS_API_KEY). The avatar will render but can't speak or listen.");
        }
        else if (createRecognizer == null)
        {
            _logger.LogWarning("No speech recognition configured (download a model folder to C:\\tools\\sherpa-stt or set SHERPA_STT_DIR / ELEVENLABS_API_KEY). The avatar can speak but not listen.");
        }

        var chatClient = Load("the LLM", CreateChatClient) ?? new EchoChatClient();
        if (chatClient is IWarmable warmableChat)
        {
            warmables.Add(warmableChat);
        }

        foreach (var warmable in warmables)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                await warmable.WarmUpAsync();
                _logger.LogDebug("Warmed up {Engine} in {Ms} ms.", warmable.GetType().Name, sw.ElapsedMilliseconds);
            }
            catch (Exception excp)
            {
                _logger.LogWarning(excp, "Warming up {Engine} failed; the first call will be slower.", warmable.GetType().Name);
            }
        }

        return new Engines(synthesizer, createRecognizer, chatClient);
    }

    private static T Load<T>(string what, Func<T> load) where T : class
    {
        try
        {
            return load();
        }
        catch (Exception excp)
        {
            _logger.LogError(excp, "Couldn't load {What}.", what);
            return null;
        }
    }

    /// <summary>ElevenLabs from ELEVENLABS_API_KEY and friends; null when there's no key.</summary>
    private static ElevenLabsOptions ElevenLabsFromEnvironment()
    {
        var key = Environment.GetEnvironmentVariable("ELEVENLABS_API_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        var defaults = new ElevenLabsOptions { ApiKey = key };
        return new ElevenLabsOptions
        {
            ApiKey = key,
            VoiceId = Env("ELEVENLABS_VOICE_ID") ?? DEFAULT_ELEVENLABS_VOICE_ID,
            SpeechModel = Env("ELEVENLABS_MODEL") ?? defaults.SpeechModel,
            TranscriptionModel = Env("ELEVENLABS_STT_MODEL") ?? defaults.TranscriptionModel,
            RealtimeTranscriptionModel = Env("ELEVENLABS_STT_REALTIME_MODEL") ?? defaults.RealtimeTranscriptionModel,
            LoggerFactory = _loggerFactory,
        };
    }

    /// <summary>The sherpa voice in SHERPA_MODEL_DIR, or the conventional folder; null if it isn't there.</summary>
    private static SherpaSpeechSynthesizer LoadSherpaVoice()
    {
        var dir = Env("SHERPA_MODEL_DIR") ?? DEFAULT_SHERPA_VOICE_DIR;
        return Directory.Exists(dir)
            ? SherpaSpeechSynthesizer.Load(dir, new SherpaSpeechSynthesizerOptions { LoggerFactory = _loggerFactory })
            : null;
    }

    /// <summary>
    /// The sherpa speech recognition model in SHERPA_STT_DIR, else the first folder with an
    /// encoder under C:\tools\sherpa-stt (keep one model there, or set the variable); null if
    /// there's none.
    /// </summary>
    private static SherpaRecognizerModel LoadSherpaRecognizerModel()
    {
        var dir = Env("SHERPA_STT_DIR");
        if (dir == null && Directory.Exists(DEFAULT_SHERPA_STT_ROOT))
        {
            dir = Directory.EnumerateDirectories(DEFAULT_SHERPA_STT_ROOT)
                .OrderBy(d => d, StringComparer.Ordinal)
                .FirstOrDefault(d => Directory.EnumerateFiles(d, "*encoder*.onnx").Any());
        }
        if (dir == null || !Directory.Exists(dir))
        {
            return null;
        }

        return SherpaRecognizerModel.Load(dir, new SherpaRecognizerModelOptions
        {
            Provider = Env("SHERPA_STT_PROVIDER") ?? "cpu",
            LoggerFactory = _loggerFactory,
        });
    }

    /// <summary>
    /// The model: in-process LLamaSharp when LLM_GGUF (or the first .gguf in C:\tools\llm) is
    /// there, else an OpenAI-compatible endpoint at LLM_ENDPOINT (Ollama / LM Studio / a
    /// hosted gateway). Null when there's neither.
    /// </summary>
    private static IChatClient CreateChatClient()
    {
        var gguf = Env("LLM_GGUF");
        if (gguf == null && Directory.Exists(DEFAULT_LLM_DIR))
        {
            gguf = Directory.EnumerateFiles(DEFAULT_LLM_DIR, "*.gguf").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
        }
        if (gguf != null && File.Exists(gguf))
        {
            int.TryParse(Env("LLM_GPU_LAYERS"), out var gpuLayers);
            var llama = LlamaChatClient.Load(gguf, new LlamaChatClientOptions { GpuLayerCount = gpuLayers, LoggerFactory = _loggerFactory });
            _logger.LogInformation("Replies from {Model}, in process.", llama.ModelName);
            return llama;
        }

        var endpoint = Env("LLM_ENDPOINT");
        if (endpoint != null)
        {
            var model = Env("LLM_MODEL") ?? "llama3.2";
            var client = CreateOpenAiCompatibleClient(endpoint, model, Env("LLM_API_KEY"));
            _logger.LogInformation("Replies from {Model} at {Endpoint}.", model, endpoint);
            return client;
        }

        _logger.LogWarning("No LLM configured (put a .gguf in C:\\tools\\llm or set LLM_GGUF / LLM_ENDPOINT): Max repeats what you say.");
        return null;
    }

    /// <summary>
    /// An OpenAI-compatible chat endpoint through Microsoft.Extensions.AI's OpenAI adapter.
    /// LLM_ENDPOINT is the chat completions URL (e.g. http://localhost:11434/v1/chat/completions);
    /// the OpenAI client wants the base it's under. A server without keys takes any.
    /// </summary>
    private static IChatClient CreateOpenAiCompatibleClient(string endpoint, string model, string apiKey)
    {
        const string CHAT_COMPLETIONS = "/chat/completions";
        var baseUrl = endpoint.TrimEnd('/');
        if (baseUrl.EndsWith(CHAT_COMPLETIONS, StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = baseUrl[..^CHAT_COMPLETIONS.Length];
        }

        var openAi = new OpenAIClient(new ApiKeyCredential(apiKey ?? "none"),
            new OpenAIClientOptions { Endpoint = new Uri(baseUrl) });
        return openAi.GetChatClient(model).AsIChatClient();
    }

    private static string Env(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    // --- Command-line checks ------------------------------------------------------------

    /// <summary>
    /// Synthesises <paramref name="text"/> with the configured voice (ElevenLabs or sherpa) and
    /// writes tts_test.wav next to the app - an engine check with no WebRTC involved (--tts-test).
    /// </summary>
    private static async Task RunTtsTest(string text)
    {
        var elevenLabs = ElevenLabsFromEnvironment();
        using ISpeechSynthesizer synthesizer = elevenLabs != null
            ? new ElevenLabsSpeechSynthesizer(elevenLabs)
            : LoadSherpaVoice();
        if (synthesizer == null)
        {
            _logger.LogError("--tts-test needs a voice: SHERPA_MODEL_DIR pointing at an extracted vits-piper voice, or ELEVENLABS_API_KEY.");
            return;
        }

        var samples = new List<short>();
        int rate = 0;
        var sw = Stopwatch.StartNew();
        await foreach (var segment in synthesizer.SynthesizeAsync(text))
        {
            samples.AddRange(segment.Pcm16.ToArray());
            rate = segment.SampleRateHz;
        }
        sw.Stop();

        var path = Path.Combine(Environment.CurrentDirectory, "tts_test.wav");
        WriteWav(path, samples.ToArray(), rate);
        _logger.LogInformation("Synthesised {Ms} ms of audio in {Elapsed} ms -> {Path}",
            samples.Count * 1000L / Math.Max(1, rate), sw.ElapsedMilliseconds, path);
    }

    /// <summary>
    /// Round-trips text through the in-process engines: the sherpa voice says it and the sherpa
    /// recogniser transcribes it back, at the 16 kHz it decodes at (--stt-test).
    /// </summary>
    private static void RunSttTest(string text)
    {
        using var voice = LoadSherpaVoice();
        using var model = LoadSherpaRecognizerModel();
        if (voice == null || model == null)
        {
            _logger.LogError("--stt-test needs both the sherpa voice and speech recognition model folders (see the README).");
            return;
        }

        var said = voice.Synthesize(text);
        var resampler = new StreamingResampler(voice.SampleRateHz, 16000);
        var pcm16k = resampler.Process(said).Concat(resampler.Flush()).ToArray();

        var sw = Stopwatch.StartNew();
        var heard = model.Transcribe(pcm16k);
        _logger.LogInformation("STT round trip in {Ms} ms.\n  said:  {Said}\n  heard: {Heard}",
            sw.ElapsedMilliseconds, text, heard.Trim());
    }

    /// <summary>One in-character reply from the configured model (--llm-test).</summary>
    private static async Task RunLlmTest(string prompt)
    {
        using var chatClient = CreateChatClient();
        if (chatClient == null)
        {
            return;
        }

        // Deliberately race the warm-up against the question - the production shape that
        // crashed llama.cpp before inference was serialised inside the client.
        var warmup = chatClient is IWarmable warmable ? warmable.WarmUpAsync() : Task.CompletedTask;
        var sw = Stopwatch.StartNew();
        var response = await chatClient.GetResponseAsync(new[]
        {
            new ChatMessage(ChatRole.System, INSTRUCTIONS),
            new ChatMessage(ChatRole.User, prompt),
        });
        _logger.LogInformation("LLM reply in {Ms} ms: {Reply}", sw.ElapsedMilliseconds, response.Text);
        await warmup;
    }

    /// <summary>
    /// Compares the C# MelSpectrogram against a Python-generated reference: raw int16 PCM in,
    /// CSV of the librosa mel out. Reports max/mean absolute difference (--mel-test).
    /// </summary>
    private static void RunMelTest(string pcmPath, string csvPath)
    {
        var bytes = File.ReadAllBytes(pcmPath);
        var pcm = new short[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, pcm, 0, pcm.Length * 2);

        var sw = Stopwatch.StartNew();
        var mel = new MelSpectrogram().Compute(pcm);
        sw.Stop();

        var lines = File.ReadAllLines(csvPath);
        int rows = lines.Length;
        int cols = lines[0].Split(',').Length;
        _logger.LogInformation("C# mel [{M},{T}] in {Ms} ms; reference [{RM},{RT}].",
            mel.GetLength(0), mel.GetLength(1), sw.ElapsedMilliseconds, rows, cols);

        if (mel.GetLength(0) != rows || mel.GetLength(1) != cols)
        {
            _logger.LogError("SHAPE MISMATCH - the STFT framing does not match librosa.");
            return;
        }

        double maxDiff = 0, sumDiff = 0;
        for (int m = 0; m < rows; m++)
        {
            var parts = lines[m].Split(',');
            for (int t = 0; t < cols; t++)
            {
                double diff = Math.Abs(mel[m, t] - double.Parse(parts[t], System.Globalization.CultureInfo.InvariantCulture));
                if (diff > maxDiff) { maxDiff = diff; }
                sumDiff += diff;
            }
        }
        _logger.LogInformation("Mel diff vs Python reference: max {Max:E3}, mean {Mean:E3} (range is [-4,4]).",
            maxDiff, sumDiff / (rows * cols));
    }

    /// <summary>Minimal 16-bit mono PCM WAV writer for the --tts-test output.</summary>
    private static void WriteWav(string path, short[] samples, int sampleRate)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);
        int dataLen = samples.Length * sizeof(short);
        bw.Write("RIFF"u8); bw.Write(36 + dataLen); bw.Write("WAVE"u8);
        bw.Write("fmt "u8); bw.Write(16); bw.Write((short)1); bw.Write((short)1);
        bw.Write(sampleRate); bw.Write(sampleRate * sizeof(short)); bw.Write((short)sizeof(short)); bw.Write((short)16);
        bw.Write("data"u8); bw.Write(dataLen);
        foreach (var s in samples) { bw.Write(s); }
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);

    private static async Task<string> ReadBody(HttpRequest request)
    {
        using var reader = new StreamReader(request.Body);
        return await reader.ReadToEndAsync();
    }
}

public static class StunServerExtensions
{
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
