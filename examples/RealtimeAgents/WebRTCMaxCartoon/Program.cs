//-----------------------------------------------------------------------------
// Filename: Program.cs
//
// Description: A WebRTC demo of a talking cartoon "Max Headroom", put on the call
// by the SIPSorcery.RealtimeAgents library: an AgentSession per call, on a
// PeerConnectionMediaStream. The engines are in the cloud: ElevenLabs for the
// voice and the speech recognition, and OpenAI (or any OpenAI-compatible
// endpoint) for the replies. The cartoon is drawn with SkiaSharp, in process, so
// there are no models to download: only API keys. There are two cartoons, the
// page picks one for each call: CartoonAvatarRenderer (the default) and the boxy
// one, BoxyCartoonAvatarRenderer.
//
// TALK to the avatar: the browser sends its microphone over the same WebRTC
// connection, and the session recognises each utterance, asks the model and
// speaks the reply. Talk over it and it stops to listen.
//
// Endpoints:
//   POST /offer  - WebRTC SDP offer/answer exchange (called by the browser). The
//                  audio track is send/recv: the avatar's voice out, the mic in.
//                  ?avatar=cartoon (the default) or ?avatar=boxy picks the cartoon.
//   POST /say    - body = text. The avatar says it verbatim.
//   GET  /events - server-sent events, a JSON {type, text, interrupted} for each
//                  line of the conversation ("caller" or "agent"), for the page's
//                  speech log.
//   GET  /diagnostics - JSON: the avatar, video encoder, speech recognition,
//                  model and voice in use, the call and the runtime, for the
//                  page's Diagnostics panel. No keys or passwords.
//
// Configuration (environment variables):
//   ELEVENLABS_API_KEY   - the voice and speech recognition. Without it the cartoon
//                          shows, but can't speak or listen. The voice is checked at
//                          startup by saying "Hi." (a few characters of credit): if
//                          the account won't speak with it, one of the account's own
//                          voices that will stands in.
//   ELEVENLABS_VOICE_ID / ELEVENLABS_MODEL / ELEVENLABS_STT_MODEL /
//   ELEVENLABS_STT_REALTIME_MODEL / ELEVENLABS_STREAMING / ELEVENLABS_BASE_URL -
//                          optional ElevenLabs choices.
//   OPENAI_API_KEY       - the replies, from OpenAI (LLM_MODEL, default gpt-5-mini).
//   LLM_ENDPOINT / LLM_MODEL / LLM_API_KEY - another OpenAI-compatible endpoint
//                          instead (Ollama, LM Studio, a hosted gateway). With
//                          neither, Max repeats what you say.
//   VISEME_LEAD_MS       - ms to lead the mouth ahead of the audio (default 0).
//   WAIT_FOR_ICE_GATHERING_TO_SEND_ANSWER / STUN_URL - ICE options.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 02 Dec 2026  Aaron Clauson   Created, from WebRTCMaxHeadroom: its cartoon and its
//                              cloud engines, leaving it Wav2Lip and the local ones.
// 02 Dec 2026  Aaron Clauson   Renamed from WebRTCMaxHeadroomCartoon.
// 02 Dec 2026  Aaron Clauson   The boxy cartoon back, picked on the page.
// 02 Dec 2026  Aaron Clauson   The voice checked at startup, with a stand-in from the
//                              account when it won't speak with it.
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
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenAI;
using Serilog;
using Serilog.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.ElevenLabs;
using SIPSorceryMedia.Abstractions;
using SIPSorceryMedia.FFmpeg;

namespace demo;

class Program
{
    /// <summary>Who the model plays.</summary>
    private const string INSTRUCTIONS =
        "You are Max Headroom, the stuttering, wisecracking 1980s computer-generated TV host. " +
        "Reply in one or two short, punchy, slightly sarcastic sentences. Keep it light and witty. " +
        "Plain text only, no stage directions or emojis.";

    private const string GREETING = "M-m-max Headroom here. Welcome to the show!";

    // Max's ElevenLabs voice, Eldrin - Crisp British Baritone, unless ELEVENLABS_VOICE_ID picks another.
    // It's a Voice Library voice: an account has to add it (My Voices) to speak with it.
    private const string DEFAULT_ELEVENLABS_VOICE_ID = "6WwXjDDEMyNmFG95zycZ";
    private const string DEFAULT_ELEVENLABS_VOICE_NAME = "Eldrin - Crisp British Baritone";

    // How long the startup voice checks can take, a stand-in search included, before the voice
    // is used unchecked.
    private static readonly TimeSpan VOICE_CHECK_TIMEOUT = TimeSpan.FromSeconds(20);

    // The OpenAI model, unless LLM_MODEL picks another; and the one an OpenAI-compatible
    // endpoint (Ollama, say) is asked for.
    private const string DEFAULT_OPENAI_MODEL = "gpt-5-mini";
    private const string DEFAULT_ENDPOINT_MODEL = "llama3.2";

    /// <summary>
    /// The cartoons, by the name the page asks for in /offer?avatar=. Each call gets a new one,
    /// which owns the video encoder it's given.
    /// </summary>
    private static readonly Dictionary<string, Func<IVideoEncoder, AvatarRendererBase>> Cartoons = new(StringComparer.OrdinalIgnoreCase)
    {
        [DEFAULT_CARTOON] = encoder => new CartoonAvatarRenderer(encoder, _loggerFactory),
        ["boxy"] = encoder => new BoxyCartoonAvatarRenderer(encoder, _loggerFactory),
    };
    private const string DEFAULT_CARTOON = "cartoon";

    private static ILoggerFactory _loggerFactory = NullLoggerFactory.Instance;
    private static Microsoft.Extensions.Logging.ILogger _logger = NullLogger.Instance;
    private static readonly ConcurrentDictionary<Guid, Channel<string>> _uiEventClients = new();

    // The engines, shared by the calls.
    private static Engines _engines;

    // The demo drives a single connected viewer.
    private static LiveCall _call;

    private static TimeSpan _avatarLead = TimeSpan.Zero;
    private static bool _waitForIceGatheringToSendAnswer;
    private static string _stunUrl;

    /// <summary>
    /// The engines: the voice and the model are shared, and each call gets a recogniser of its
    /// own. Each comes with what it is, for /diagnostics.
    /// </summary>
    private sealed record Engines(ISpeechSynthesizer Synthesizer, Func<ISpeechRecognizer> CreateRecognizer, IChatClient ChatClient,
        object SttInfo, object LlmInfo, object TtsInfo);

    /// <summary>The connected call. It has no session when there's no voice: the face is only shown.</summary>
    private sealed record LiveCall(RTCPeerConnection PeerConnection, PeerConnectionMediaStream Stream, string Cartoon,
        AvatarRendererBase Avatar, AgentSession Session);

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

        _logger.LogInformation("WebRTC Max Headroom Cartoon Demo");

        // Windows timers default to ~15.6ms resolution, which stretches the 25fps render
        // timer to ~46ms ticks: the video falls behind the (correctly paced) audio and the
        // lip sync drifts. Ask for 1ms resolution.
        if (OperatingSystem.IsWindows())
        {
            _ = TimeBeginPeriod(1);
        }

        var argv = Environment.GetCommandLineArgs();

        // Quick visual sanity check: render a few frames to PNG and exit. "--snapshot boxy"
        // draws the boxy cartoon.
        int snapshotIdx = Array.IndexOf(argv, "--snapshot");
        if (snapshotIdx >= 0)
        {
            bool boxy = snapshotIdx + 1 < argv.Length && string.Equals(argv[snapshotIdx + 1], "boxy", StringComparison.OrdinalIgnoreCase);
            foreach (var v in new[] { 0, 2, 7, 21 })
            {
                if (boxy)
                {
                    using var preview = new BoxyCartoonAvatarRenderer(loggerFactory: _loggerFactory);
                    preview.SaveSnapshot($"maxheadroom_viseme{v}_boxy.png", v);
                }
                else
                {
                    using var preview = new CartoonAvatarRenderer(loggerFactory: _loggerFactory);
                    preview.SaveSnapshot($"maxheadroom_viseme{v}.png", v);
                }
            }
            _logger.LogInformation("Wrote snapshot PNGs to {Dir}.", Environment.CurrentDirectory);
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

        // Cloud engines load at once: there's nothing to page in or warm, only the voice to look up.
        _engines = await LoadEnginesAsync();

        var builder = WebApplication.CreateBuilder();
        builder.Host.UseSerilog();
        var app = builder.Build();

        app.UseDefaultFiles();
        app.UseStaticFiles();

        app.MapGet("/healthz", () => Results.Ok(new { status = "healthy" }));
        app.MapGet("/events", StreamUiEvents);
        app.MapGet("/diagnostics", () => Results.Json(Diagnostics()));
        app.MapPost("/offer", HandleOffer);

        app.MapPost("/say", async (HttpRequest request) =>
        {
            var text = await ReadBody(request);
            var session = Volatile.Read(ref _call)?.Session;
            if (session == null)
            {
                return Results.BadRequest(_engines.Synthesizer == null
                    ? "No voice. Set ELEVENLABS_API_KEY, and ELEVENLABS_VOICE_ID to a voice on the account, then restart."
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

        var cartoon = request.Query["avatar"].ToString();
        if (!Cartoons.ContainsKey(cartoon))
        {
            if (!string.IsNullOrEmpty(cartoon))
            {
                _logger.LogWarning("No cartoon called {Cartoon}; using {Default}.", cartoon, DEFAULT_CARTOON);
            }
            cartoon = DEFAULT_CARTOON;
        }
        cartoon = Cartoons.Keys.First(k => string.Equals(k, cartoon, StringComparison.OrdinalIgnoreCase));

        var pc = CreatePeerConnection(_engines, cartoon);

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
    private static RTCPeerConnection CreatePeerConnection(Engines engines, string cartoon)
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

        var renderer = Cartoons[cartoon](new FFmpegVideoEncoder());
        _logger.LogInformation("The call's cartoon is {Cartoon}.", cartoon);

        // The media stream adds the tracks: a send/recv audio track (the voice out, the mic in;
        // Opus, else G.711 or G.722) and the avatar's send-only video. The video is H264:
        // every browser decodes it, in hardware on most.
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
        var call = new LiveCall(pc, stream, cartoon, renderer, session);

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
                        }
                        else
                        {
                            stream.SetVideoSource(renderer);
                            await renderer.StartVideo();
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
                    pc.Close("ice disconnection");
                    break;

                case RTCPeerConnectionState.closed:
                    Interlocked.CompareExchange(ref _call, null, call);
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

    /// <summary>
    /// Streams the conversation to each open browser using server-sent events. The stream ends
    /// when the browser goes or the app stops: an open one would otherwise hold up Ctrl+C until
    /// Kestrel gives up on it (HostOptions.ShutdownTimeout, 30 s) and aborts the connection.
    /// </summary>
    private static async Task StreamUiEvents(HttpContext context, IHostApplicationLifetime lifetime)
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

        using var done = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, lifetime.ApplicationStopping);
        var token = done.Token;

        try
        {
            await context.Response.WriteAsync(": connected\n\n", token);
            await context.Response.Body.FlushAsync(token);
            await foreach (var message in channel.Reader.ReadAllAsync(token))
            {
                await context.Response.WriteAsync($"data: {message}\n\n", token);
                await context.Response.Body.FlushAsync(token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The browser closed or refreshed the page, or the app is stopping.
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
    /// The engines from configuration: ElevenLabs for the voice and speech recognition, and
    /// OpenAI or an OpenAI-compatible endpoint for the replies. A missing one is logged, not
    /// thrown: with no ElevenLabs key the avatar can't speak or listen, and with no model Max
    /// repeats what he hears.
    /// </summary>
    private static async Task<Engines> LoadEnginesAsync()
    {
        ISpeechSynthesizer synthesizer = null;
        Func<ISpeechRecognizer> createRecognizer = null;
        object ttsInfo = AppDiagnostics.Off("No voice: set ELEVENLABS_API_KEY. The avatar can't speak or listen.");
        object sttInfo = AppDiagnostics.Off("No speech recognition: set ELEVENLABS_API_KEY. The avatar can't listen.");

        var elevenLabs = ElevenLabsFromEnvironment();
        if (elevenLabs != null)
        {
            bool streaming = string.Equals(Environment.GetEnvironmentVariable("ELEVENLABS_STREAMING"), "true", StringComparison.OrdinalIgnoreCase);
            var mode = streaming ? "streaming (WebSocket)" : "batch";

            var (voice, voiceInfo) = await ChooseVoiceAsync(elevenLabs, mode);
            ttsInfo = voiceInfo;
            if (voice != null)
            {
                synthesizer = streaming ? new ElevenLabsStreamingSpeechSynthesizer(voice) : new ElevenLabsSpeechSynthesizer(voice);
            }
            createRecognizer = streaming
                ? () => new ElevenLabsRealtimeSpeechRecognizer(elevenLabs)
                : () => new ElevenLabsSpeechRecognizer(elevenLabs);
            _logger.LogInformation("The voice and speech recognition are ElevenLabs ({Mode}).", streaming ? "streaming" : "batch");

            sttInfo = new
            {
                status = "ready",
                engine = "ElevenLabs",
                where = "cloud",
                model = streaming ? elevenLabs.RealtimeTranscriptionModel : elevenLabs.TranscriptionModel,
                mode,
            };
        }
        else
        {
            _logger.LogWarning("No voice configured (set ELEVENLABS_API_KEY). The avatar will render but can't speak or listen.");
        }

        var chatClient = Load("the LLM", CreateChatClient) ?? new EchoChatClient();
        object llmInfo = chatClient.GetService<ChatClientMetadata>() is { } metadata
            ? new { status = "ready", engine = metadata.ProviderName, where = AppDiagnostics.Endpoint(metadata.ProviderUri), model = metadata.DefaultModelId }
            : new { status = "stand-in", engine = "Echo: Max repeats what you say", reason = "No model: set OPENAI_API_KEY, or LLM_ENDPOINT for an OpenAI-compatible server." };

        return new Engines(synthesizer, createRecognizer, chatClient, sttInfo, llmInfo, ttsInfo);
    }

    /// <summary>
    /// The voice to speak with, and what it is for /diagnostics. It's the configured one if the
    /// ElevenLabs account will speak with it, checked by saying "Hi." (a few characters of
    /// credit). If not, a call would fail on the greeting, so one of the account's own voices
    /// that speaks stands in, a male one if there is; with none, there's no voice. A key or a
    /// quota that won't speak at all means no voice; no answer means the voice is used unchecked.
    /// </summary>
    private static async Task<(ElevenLabsOptions Voice, object Info)> ChooseVoiceAsync(ElevenLabsOptions elevenLabs, string mode)
    {
        var configured = elevenLabs.VoiceId;
        using var timeout = new CancellationTokenSource(VOICE_CHECK_TIMEOUT);

        bool speaks;
        try
        {
            speaks = await ElevenLabsVoices.CanSpeakAsync(elevenLabs, cancellationToken: timeout.Token);
        }
        catch (System.Net.Http.HttpRequestException excp) when (excp.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.TooManyRequests)
        {
            // The key or the quota, not the voice: no voice would speak.
            _logger.LogError("ElevenLabs won't speak with this key: {Error}", excp.Message);
            return (null, AppDiagnostics.Off($"No voice: ElevenLabs won't speak with this key. {excp.Message}"));
        }
        catch (Exception excp) when (excp is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            var why = excp is OperationCanceledException ? "the check timed out" : excp.Message;
            _logger.LogWarning("Couldn't check the ElevenLabs voice {VoiceId}, so it's used unchecked: {Why}", configured, why);
            return (elevenLabs, new { status = "ready", engine = "ElevenLabs", where = "cloud", voice = configured, check = $"unchecked: {why}", model = elevenLabs.SpeechModel, mode });
        }

        // Its name, and whether the account has it at all. The lookup needs the key's voices_read
        // permission, so it may not say.
        ElevenLabsVoice voice = null;
        bool? onAccount = null;
        try
        {
            voice = await ElevenLabsVoices.GetAsync(elevenLabs, cancellationToken: timeout.Token);
            onAccount = voice != null;
        }
        catch (Exception excp) when (excp is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            _logger.LogDebug("Couldn't look up the ElevenLabs voice {VoiceId}: {Error}", configured, excp.Message);
        }

        if (speaks)
        {
            var name = voice?.ToString() ?? configured;
            _logger.LogInformation("Max's voice is {Voice}.", name);
            return (elevenLabs, new { status = "ready", engine = "ElevenLabs", where = "cloud", voice = name, model = elevenLabs.SpeechModel, mode });
        }

        var which = configured == DEFAULT_ELEVENLABS_VOICE_ID
            ? $"Max's voice, {DEFAULT_ELEVENLABS_VOICE_NAME} ({configured}),"
            : $"The voice {configured} (ELEVENLABS_VOICE_ID)";
        var problem = onAccount == true
            ? $"{which} is on this ElevenLabs account, but ElevenLabs won't speak with it (some Voice Library voices " +
              "need a paid plan). Set ELEVENLABS_VOICE_ID to another of the account's voices."
            : $"{which} isn't on this ElevenLabs account. Add it to My Voices from the Voice Library, " +
              "or set ELEVENLABS_VOICE_ID to one of the account's voices.";

        ElevenLabsVoice standIn = null;
        var noStandIn = "None of the account's other voices would speak";
        try
        {
            standIn = await ElevenLabsVoices.FindSpeakingVoiceAsync(elevenLabs, "male", cancellationToken: timeout.Token);
        }
        catch (Exception excp) when (excp is System.Net.Http.HttpRequestException or OperationCanceledException)
        {
            _logger.LogWarning("Couldn't find a stand-in among the account's voices: {Error}", excp.Message);
            noStandIn = excp is System.Net.Http.HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized }
                ? "The key can't list the account's voices to find a stand-in (that needs its voices_read permission)"
                : "The account's voices couldn't be checked for a stand-in";
        }

        if (standIn == null)
        {
            _logger.LogWarning("{Problem} {NoStandIn}, so the avatar can't speak or listen.", problem, noStandIn);
            return (null, AppDiagnostics.Off($"No voice: {problem} {noStandIn}, so the avatar can't speak or listen."));
        }

        _logger.LogWarning("{Problem} Speaking with {StandIn} until then.", problem, standIn);
        return (ElevenLabsFromEnvironment(standIn.VoiceId), new
        {
            status = "stand-in",
            engine = $"the account's voice {standIn.Name}",
            reason = problem,
            where = "cloud",
            voice = standIn.ToString(),
            model = elevenLabs.SpeechModel,
            mode,
        });
    }

    /// <summary>
    /// GET /diagnostics: the avatar, the video encoder, the speech recognition, the model and the
    /// voice the app is running with, the call and the runtime.
    /// </summary>
    private static object Diagnostics()
    {
        var call = Volatile.Read(ref _call);

        return new
        {
            app = "WebRTCMaxCartoon",
            avatar = new
            {
                status = "ready",
                engine = "SkiaSharp cartoon",
                where = "in process",
                cartoon = call?.Cartoon ?? $"no call ({string.Join(" or ", Cartoons.Keys)}; {DEFAULT_CARTOON} by default)",
                lipSync = "the voice's loudness, as viseme mouth shapes",
                lead = $"{_avatarLead.TotalMilliseconds:0} ms",
            },
            video = new { codec = "H264", encoder = "FFmpeg" },
            stt = _engines.SttInfo,
            llm = _engines.LlmInfo,
            tts = _engines.TtsInfo,
            call = AppDiagnostics.Call(call?.PeerConnection, call?.Stream, call?.Avatar, call?.Session, _stunUrl, _waitForIceGatheringToSendAnswer),
            runtime = AppDiagnostics.Runtime(),
        };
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

    /// <summary>
    /// ElevenLabs from ELEVENLABS_API_KEY and friends, speaking with <paramref name="voiceId"/>
    /// if it's given; null when there's no key.
    /// </summary>
    private static ElevenLabsOptions ElevenLabsFromEnvironment(string voiceId = null)
    {
        var key = Env("ELEVENLABS_API_KEY");
        if (key == null)
        {
            return null;
        }

        var defaults = new ElevenLabsOptions { ApiKey = key };
        return new ElevenLabsOptions
        {
            ApiKey = key,
            VoiceId = voiceId ?? Env("ELEVENLABS_VOICE_ID") ?? DEFAULT_ELEVENLABS_VOICE_ID,
            SpeechModel = Env("ELEVENLABS_MODEL") ?? defaults.SpeechModel,
            TranscriptionModel = Env("ELEVENLABS_STT_MODEL") ?? defaults.TranscriptionModel,
            RealtimeTranscriptionModel = Env("ELEVENLABS_STT_REALTIME_MODEL") ?? defaults.RealtimeTranscriptionModel,
            BaseUri = Env("ELEVENLABS_BASE_URL") is { } baseUrl ? new Uri(baseUrl) : defaults.BaseUri,
            LoggerFactory = _loggerFactory,
        };
    }

    /// <summary>
    /// The model: an OpenAI-compatible endpoint at LLM_ENDPOINT (Ollama / LM Studio / a hosted
    /// gateway) when it's set, else OpenAI itself with OPENAI_API_KEY. Null when there's
    /// neither.
    /// </summary>
    private static IChatClient CreateChatClient()
    {
        var endpoint = Env("LLM_ENDPOINT");
        if (endpoint != null)
        {
            var model = Env("LLM_MODEL") ?? DEFAULT_ENDPOINT_MODEL;
            var client = CreateOpenAiCompatibleClient(endpoint, model, Env("LLM_API_KEY"));
            _logger.LogInformation("Replies from {Model} at {Endpoint}.", model, endpoint);
            return client;
        }

        var openAiKey = Env("OPENAI_API_KEY");
        if (openAiKey != null)
        {
            var model = Env("LLM_MODEL") ?? DEFAULT_OPENAI_MODEL;
            var client = new OpenAIClient(new ApiKeyCredential(openAiKey)).GetChatClient(model).AsIChatClient();
            _logger.LogInformation("Replies from OpenAI's {Model}.", model);
            return client;
        }

        _logger.LogWarning("No LLM configured (set OPENAI_API_KEY, or LLM_ENDPOINT for an OpenAI-compatible server): Max repeats what you say.");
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
    /// Synthesises <paramref name="text"/> with the ElevenLabs voice and writes tts_test.wav
    /// next to the app - an engine check with no WebRTC involved (--tts-test).
    /// </summary>
    private static async Task RunTtsTest(string text)
    {
        var elevenLabs = ElevenLabsFromEnvironment();
        if (elevenLabs == null)
        {
            _logger.LogError("--tts-test needs ELEVENLABS_API_KEY.");
            return;
        }
        var (voice, _) = await ChooseVoiceAsync(elevenLabs, "batch");
        if (voice == null)
        {
            return;     // It said why.
        }
        using var synthesizer = new ElevenLabsSpeechSynthesizer(voice);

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

    /// <summary>One in-character reply from the configured model (--llm-test).</summary>
    private static async Task RunLlmTest(string prompt)
    {
        using var chatClient = CreateChatClient();
        if (chatClient == null)
        {
            return;
        }

        var sw = Stopwatch.StartNew();
        var response = await chatClient.GetResponseAsync(new[]
        {
            new ChatMessage(ChatRole.System, INSTRUCTIONS),
            new ChatMessage(ChatRole.User, prompt),
        });
        _logger.LogInformation("LLM reply in {Ms} ms: {Reply}", sw.ElapsedMilliseconds, response.Text);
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
