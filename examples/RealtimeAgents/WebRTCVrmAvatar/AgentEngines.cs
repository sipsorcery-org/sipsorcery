// The speech and AI engines the avatar talks with, from the SIPSorcery.RealtimeAgents engine
// packages. They're loaded once, in the background, and shared by every call; each call gets
// its own speech recogniser and AgentSession (see Program.CreatePeerConnection).
//
// - Voice: ElevenLabs when ELEVENLABS_API_KEY is set, otherwise a local sherpa (Piper) voice.
//   It follows the avatar's gender, and switches mid-call when the avatar is switched. An
//   ElevenLabs voice the account doesn't have is swapped for one of the account's own.
// - Speech recognition: ElevenLabs Scribe, or the sherpa model in SHERPA_STT_DIR (or the first
//   one under C:\tools\sherpa-stt).
// - The model: a GGUF in process (LLM_GGUF, or the first one in C:\tools\llm), else an
//   OpenAI-compatible endpoint at LLM_ENDPOINT, else an echo that repeats what the caller said.
using System;
using System.ClientModel;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenAI;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.ElevenLabs;
using SIPSorcery.RealtimeAgents.LlamaSharp;
using SIPSorcery.RealtimeAgents.Sherpa;

namespace WebRTCVrmAvatar;

/// <summary>The voice to speak with: a sherpa voice folder, or with ElevenLabs a voice for the gender.</summary>
public sealed record VoiceChoice(string SherpaVoiceDir, bool Female);

public sealed class AgentEngines
{
    private const string SherpaSttRoot = @"C:\tools\sherpa-stt";
    private const string LlmDir = @"C:\tools\llm";

    // ElevenLabs voices for each gender, unless ELEVENLABS_VOICE_ID picks one for both. They're
    // Voice Library voices: an account has to add them (My Voices) to speak with them.
    private const string ElevenLabsMaleVoice = "fs2OqxduwXgp9foh2xjK";   // Callum - Husky Trickster.
    private const string ElevenLabsFemaleVoice = "OZ0L6eISlOejga3XjDFt"; // Talia - Warm Soft Guide.

    // How long an ElevenLabs voice lookup can take before the voice is used unchecked.
    private static readonly TimeSpan VoiceLookupTimeout = TimeSpan.FromSeconds(10);

    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger _logger;
    private readonly ElevenLabsOptions? _elevenLabs;
    private readonly bool _streaming;
    private readonly Dictionary<string, ISpeechSynthesizer> _voices = new();
    private readonly Dictionary<string, object> _elevenLabsVoiceInfo = new();
    private readonly object _voicesLock = new();
    private volatile AvatarVoice? _voice;
    private volatile string? _voiceKey;
    private volatile string? _noVoiceReason;
    private int _voiceRequest;

    private AgentEngines(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<AgentEngines>();
        _elevenLabs = ElevenLabsFromEnvironment(loggerFactory);
        _streaming = string.Equals(Env("ELEVENLABS_STREAMING"), "true", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The voice every session speaks with; null when no voice could be loaded.</summary>
    public AvatarVoice? Voice => _voice;

    /// <summary>Makes a speech recogniser for a call; null when none is configured.</summary>
    public Func<ISpeechRecognizer>? CreateRecognizer { get; private set; }

    /// <summary>The model, shared by every call. An echo when none is configured.</summary>
    public IChatClient ChatClient { get; private set; } = new EchoChatClient();

    /// <summary>The speech recognition, for /diagnostics.</summary>
    public object SttInfo { get; private set; } = AppDiagnostics.Loading;

    /// <summary>The model, for /diagnostics.</summary>
    public object LlmInfo { get; private set; } = AppDiagnostics.Loading;

    /// <summary>The voice speaking now, for /diagnostics; it follows the avatar.</summary>
    public object TtsInfo => (_voice?.Current, _voiceKey) switch
    {
        (SherpaSpeechSynthesizer sherpa, _) => new
        {
            status = "ready",
            engine = "sherpa-onnx",
            where = "in process",
            voice = sherpa.VoiceName,
            sampleRate = $"{sherpa.SampleRateHz} Hz",
        },
        ({ }, var voiceId) => ElevenLabsVoiceInfo(voiceId) ?? new
        {
            status = "ready",
            engine = "ElevenLabs",
            where = "cloud",
            voice = voiceId,
            model = _elevenLabs?.SpeechModel,
            mode = ElevenLabsMode,
        },
        _ => AppDiagnostics.Off(_noVoiceReason ?? "No voice: download one to C:\\tools\\sherpa-tts, or set ELEVENLABS_API_KEY. The avatar can't speak."),
    };

    private string ElevenLabsMode => _streaming ? "streaming (WebSocket)" : "batch";

    private object? ElevenLabsVoiceInfo(string? voiceId)
    {
        lock (_voicesLock)
        {
            return voiceId != null && _elevenLabsVoiceInfo.TryGetValue(voiceId, out var info) ? info : null;
        }
    }

    /// <summary>Loads and warms the engines, starting with <paramref name="voice"/>.</summary>
    public static async Task<AgentEngines> LoadAsync(VoiceChoice voice, ILoggerFactory loggerFactory)
    {
        var engines = new AgentEngines(loggerFactory);
        await engines.UseVoiceAsync(voice).ConfigureAwait(false);
        await engines.LoadListeningAndModelAsync().ConfigureAwait(false);
        return engines;
    }

    /// <summary>
    /// Switches the voice, live calls included, once the new one is loaded and warmed. Voices are
    /// kept, so switching back is instant. A later request wins over one still loading.
    /// </summary>
    public async Task UseVoiceAsync(VoiceChoice choice)
    {
        int request = Interlocked.Increment(ref _voiceRequest);
        string key = VoiceKey(choice);

        ISpeechSynthesizer? synthesizer;
        lock (_voicesLock)
        {
            _voices.TryGetValue(key, out synthesizer);
        }

        if (synthesizer == null)
        {
            // An ElevenLabs voice the account doesn't have gets one of the account's own instead.
            var speakWith = _elevenLabs != null ? await ChooseElevenLabsVoiceAsync(key, choice.Female).ConfigureAwait(false) : key;
            synthesizer = speakWith == null ? null : Load($"the voice {speakWith}", () => CreateVoice(speakWith));
            if (synthesizer == null)
            {
                _logger.LogWarning(_voice == null ? "No voice, so the avatar can't speak." : "Keeping the current voice.");
                return;
            }
            await WarmUpAsync(synthesizer).ConfigureAwait(false);
            lock (_voicesLock)
            {
                _voices[key] = synthesizer;
            }
        }

        lock (_voicesLock)
        {
            if (request != _voiceRequest)
            {
                return; // Another switch came in while this voice loaded.
            }

            if (_voice == null)
            {
                _voice = synthesizer is IStreamingSpeechSynthesizer streaming
                    ? new StreamingAvatarVoice(streaming)
                    : new AvatarVoice(synthesizer);
            }
            else
            {
                _voice.Current = synthesizer;
            }
            _voiceKey = key;
        }
        _logger.LogInformation("Speaking with the voice {Voice}.", key);
    }

    /// <summary>An ElevenLabs voice id, or a sherpa voice folder.</summary>
    private string VoiceKey(VoiceChoice choice)
    {
        if (_elevenLabs == null)
        {
            return choice.SherpaVoiceDir;
        }

        return Env("ELEVENLABS_VOICE_ID")
            ?? (choice.Female
                ? Env("ELEVENLABS_VOICE_ID_FEMALE") ?? ElevenLabsFemaleVoice
                : Env("ELEVENLABS_VOICE_ID_MALE") ?? ElevenLabsMaleVoice);
    }

    /// <summary>
    /// The ElevenLabs voice to speak with for <paramref name="voiceId"/>, and what it is for
    /// /diagnostics: the voice itself if the account has it. If not, a call would fail on its
    /// first line ("voice_not_found"), so one of the account's own voices stands in, of the
    /// avatar's gender if there is one; with none, null. A key that can't look voices up gets
    /// the voice unchecked.
    /// </summary>
    private async Task<string?> ChooseElevenLabsVoiceAsync(string voiceId, bool female)
    {
        var elevenLabs = _elevenLabs!;
        using var timeout = new CancellationTokenSource(VoiceLookupTimeout);

        ElevenLabsVoice? voice;
        try
        {
            voice = await ElevenLabsVoices.GetAsync(elevenLabs, voiceId, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception excp) when (excp is HttpRequestException or OperationCanceledException)
        {
            var why = excp switch
            {
                HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } =>
                    "the key can't look voices up (that needs its voices_read permission)",
                OperationCanceledException => "the lookup timed out",
                _ => excp.Message,
            };
            _logger.LogWarning("Couldn't check the ElevenLabs voice {VoiceId}, so it's used unchecked: {Why}.", voiceId, why);
            SetElevenLabsVoiceInfo(voiceId, new { status = "ready", engine = "ElevenLabs", where = "cloud", voice = voiceId, check = $"unchecked: {why}", model = elevenLabs.SpeechModel, mode = ElevenLabsMode });
            return voiceId;
        }

        if (voice != null)
        {
            SetElevenLabsVoiceInfo(voiceId, new { status = "ready", engine = "ElevenLabs", where = "cloud", voice = voice.ToString(), model = elevenLabs.SpeechModel, mode = ElevenLabsMode });
            return voiceId;
        }

        var name = voiceId switch
        {
            ElevenLabsMaleVoice => $"Callum - Husky Trickster ({voiceId})",
            ElevenLabsFemaleVoice => $"Talia - Warm Soft Guide ({voiceId})",
            _ => voiceId,
        };
        var problem = $"The voice {name} isn't on this ElevenLabs account. Add it to My Voices from the Voice Library, " +
            $"or set {(female ? "ELEVENLABS_VOICE_ID_FEMALE" : "ELEVENLABS_VOICE_ID_MALE")} (ELEVENLABS_VOICE_ID for both) to one of the account's voices.";

        ElevenLabsVoice? standIn = null;
        try
        {
            standIn = (await ElevenLabsVoices.ListAsync(elevenLabs, female ? "female" : "male", 1, timeout.Token).ConfigureAwait(false)).FirstOrDefault()
                ?? (await ElevenLabsVoices.ListAsync(elevenLabs, max: 1, cancellationToken: timeout.Token).ConfigureAwait(false)).FirstOrDefault();
        }
        catch (Exception excp) when (excp is HttpRequestException or OperationCanceledException)
        {
            _logger.LogWarning("Couldn't list the ElevenLabs account's voices: {Error}", excp.Message);
        }

        if (standIn == null)
        {
            _logger.LogWarning("{Problem} There's no other voice to stand in.", problem);
            _noVoiceReason = $"No voice: {problem} There's no other voice on it to stand in, so the avatar can't speak.";
            return null;
        }

        _logger.LogWarning("{Problem} Speaking with {StandIn} until then.", problem, standIn);
        SetElevenLabsVoiceInfo(voiceId, new
        {
            status = "stand-in",
            engine = $"the account's voice {standIn.Name}",
            reason = problem,
            where = "cloud",
            voice = standIn.ToString(),
            model = elevenLabs.SpeechModel,
            mode = ElevenLabsMode,
        });
        return standIn.VoiceId;
    }

    private void SetElevenLabsVoiceInfo(string voiceId, object info)
    {
        lock (_voicesLock)
        {
            _elevenLabsVoiceInfo[voiceId] = info;
        }
    }

    private ISpeechSynthesizer? CreateVoice(string key)
    {
        if (_elevenLabs != null)
        {
            var options = new ElevenLabsOptions
            {
                ApiKey = _elevenLabs.ApiKey,
                VoiceId = key,
                SpeechModel = _elevenLabs.SpeechModel,
                TranscriptionModel = _elevenLabs.TranscriptionModel,
                RealtimeTranscriptionModel = _elevenLabs.RealtimeTranscriptionModel,
                BaseUri = _elevenLabs.BaseUri,
                LoggerFactory = _loggerFactory,
            };
            return _streaming ? new ElevenLabsStreamingSpeechSynthesizer(options) : new ElevenLabsSpeechSynthesizer(options);
        }

        if (!Directory.Exists(key))
        {
            _logger.LogWarning("No sherpa voice at {Dir} (download one to C:\\tools\\sherpa-tts, or set ELEVENLABS_API_KEY).", key);
            return null;
        }
        return SherpaSpeechSynthesizer.Load(key, new SherpaSpeechSynthesizerOptions { LoggerFactory = _loggerFactory });
    }

    private async Task LoadListeningAndModelAsync()
    {
        if (_elevenLabs != null)
        {
            var elevenLabs = _elevenLabs;
            CreateRecognizer = _streaming
                ? () => new ElevenLabsRealtimeSpeechRecognizer(elevenLabs)
                : () => new ElevenLabsSpeechRecognizer(elevenLabs);
            _logger.LogInformation("Speech recognition is ElevenLabs ({Mode}).", _streaming ? "realtime" : "batch");
            SttInfo = new
            {
                status = "ready",
                engine = "ElevenLabs",
                where = "cloud",
                model = _streaming ? elevenLabs.RealtimeTranscriptionModel : elevenLabs.TranscriptionModel,
                mode = _streaming ? "streaming (WebSocket)" : "batch",
            };
        }
        else
        {
            var model = Load("the sherpa speech recogniser", LoadSherpaRecognizerModel);
            if (model != null)
            {
                CreateRecognizer = () => new SherpaSpeechRecognizer(model);
                await WarmUpAsync(new SherpaSpeechRecognizer(model)).ConfigureAwait(false);
                SttInfo = new
                {
                    status = "ready",
                    engine = "sherpa-onnx",
                    where = "in process",
                    model = model.Name,
                    family = model.Family,
                    provider = Env("SHERPA_STT_PROVIDER") ?? "cpu",
                };
            }
            else
            {
                _logger.LogWarning("No speech recognition configured (download a model to C:\\tools\\sherpa-stt or set SHERPA_STT_DIR / ELEVENLABS_API_KEY). The avatar can speak but not listen.");
                SttInfo = AppDiagnostics.Off("No speech recognition: download a model to C:\\tools\\sherpa-stt, or set SHERPA_STT_DIR or ELEVENLABS_API_KEY. The avatar can't listen.");
            }
        }

        var chat = Load("the LLM", CreateChatClient);
        if (chat != null)
        {
            ChatClient = chat;
            await WarmUpAsync(chat).ConfigureAwait(false);
        }
        LlmInfo = ChatClient switch
        {
            LlamaChatClient llama => new
            {
                status = "ready",
                engine = "LLamaSharp (llama.cpp)",
                where = "in process",
                model = llama.ModelName,
                gpuLayers = Env("LLM_GPU_LAYERS") ?? "0",
            },
            _ when ChatClient.GetService<ChatClientMetadata>() is { } metadata => new
            {
                status = "ready",
                engine = metadata.ProviderName,
                where = AppDiagnostics.Endpoint(metadata.ProviderUri),
                model = metadata.DefaultModelId,
            },
            _ => new
            {
                status = "stand-in",
                engine = "Echo: the avatar repeats what you say",
                reason = "No model: put a .gguf in C:\\tools\\llm, or set LLM_GGUF or LLM_ENDPOINT.",
            },
        };
    }

    /// <summary>
    /// The sherpa speech recognition model in SHERPA_STT_DIR, else the first folder with an
    /// encoder under C:\tools\sherpa-stt; null if there's none.
    /// </summary>
    private SherpaRecognizerModel? LoadSherpaRecognizerModel()
    {
        var dir = Env("SHERPA_STT_DIR");
        if (dir == null && Directory.Exists(SherpaSttRoot))
        {
            dir = Directory.EnumerateDirectories(SherpaSttRoot)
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
    /// there, else an OpenAI-compatible endpoint at LLM_ENDPOINT (Ollama, LM Studio, a hosted
    /// gateway). Null when there's neither.
    /// </summary>
    private IChatClient? CreateChatClient()
    {
        var gguf = Env("LLM_GGUF");
        if (gguf == null && Directory.Exists(LlmDir))
        {
            gguf = Directory.EnumerateFiles(LlmDir, "*.gguf").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();
        }
        if (gguf != null && File.Exists(gguf))
        {
            int.TryParse(Env("LLM_GPU_LAYERS"), out var gpuLayers);
            var llama = LlamaChatClient.Load(gguf, new LlamaChatClientOptions { GpuLayerCount = gpuLayers, LoggerFactory = _loggerFactory });
            _logger.LogInformation("Replies from {Model}, in process.", llama.ModelName);
            return llama;
        }

        if (Env("LLM_ENDPOINT") is { } endpoint)
        {
            var model = Env("LLM_MODEL") ?? "llama3.2";
            var client = CreateOpenAiCompatibleClient(endpoint, model, Env("LLM_API_KEY"));
            _logger.LogInformation("Replies from {Model} at {Endpoint}.", model, endpoint);
            return client;
        }

        _logger.LogWarning("No LLM configured (put a .gguf in C:\\tools\\llm or set LLM_GGUF / LLM_ENDPOINT): the avatar repeats what you say.");
        return null;
    }

    /// <summary>
    /// An OpenAI-compatible chat endpoint through Microsoft.Extensions.AI's OpenAI adapter.
    /// LLM_ENDPOINT is the chat completions URL (e.g. http://localhost:11434/v1/chat/completions);
    /// the OpenAI client wants the base it's under. A server without keys takes any.
    /// </summary>
    public static IChatClient CreateOpenAiCompatibleClient(string endpoint, string model, string? apiKey)
    {
        const string ChatCompletions = "/chat/completions";
        var baseUrl = endpoint.TrimEnd('/');
        if (baseUrl.EndsWith(ChatCompletions, StringComparison.OrdinalIgnoreCase))
        {
            baseUrl = baseUrl[..^ChatCompletions.Length];
        }

        var openAi = new OpenAIClient(new ApiKeyCredential(apiKey ?? "none"),
            new OpenAIClientOptions { Endpoint = new Uri(baseUrl) });
        return openAi.GetChatClient(model).AsIChatClient();
    }

    private async Task WarmUpAsync(object engine)
    {
        if (engine is not IWarmable warmable)
        {
            return;
        }

        try
        {
            var sw = Stopwatch.StartNew();
            await warmable.WarmUpAsync().ConfigureAwait(false);
            _logger.LogDebug("Warmed up {Engine} in {Ms} ms.", engine.GetType().Name, sw.ElapsedMilliseconds);
        }
        catch (Exception excp)
        {
            _logger.LogWarning(excp, "Warming up {Engine} failed; its first use will be slower.", engine.GetType().Name);
        }
    }

    private T? Load<T>(string what, Func<T?> load) where T : class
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
    private static ElevenLabsOptions? ElevenLabsFromEnvironment(ILoggerFactory loggerFactory)
    {
        if (Env("ELEVENLABS_API_KEY") is not { } key)
        {
            return null;
        }

        var defaults = new ElevenLabsOptions { ApiKey = key };
        return new ElevenLabsOptions
        {
            ApiKey = key,
            SpeechModel = Env("ELEVENLABS_MODEL") ?? defaults.SpeechModel,
            TranscriptionModel = Env("ELEVENLABS_STT_MODEL") ?? defaults.TranscriptionModel,
            RealtimeTranscriptionModel = Env("ELEVENLABS_STT_REALTIME_MODEL") ?? defaults.RealtimeTranscriptionModel,
            BaseUri = Env("ELEVENLABS_BASE_URL") is { } baseUrl ? new Uri(baseUrl) : defaults.BaseUri,
            LoggerFactory = loggerFactory,
        };
    }

    private static string? Env(string name)
    {
        var value = System.Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}

/// <summary>
/// The voice an AgentSession speaks with: whichever engine voice suits the avatar on screen,
/// swapped by <see cref="AgentEngines.UseVoiceAsync"/> when the avatar changes, so it can change
/// mid-call. The next sentence speaks with the new voice.
/// </summary>
public class AvatarVoice : ISpeechSynthesizer
{
    private volatile ISpeechSynthesizer _current;

    internal AvatarVoice(ISpeechSynthesizer initial)
    {
        _current = initial;
    }

    internal ISpeechSynthesizer Current
    {
        get => _current;
        set => _current = value;
    }

    public IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text, CancellationToken cancellationToken = default) =>
        _current.SynthesizeAsync(text, cancellationToken);

    /// <summary>Nothing to free: the voices belong to <see cref="AgentEngines"/>, which keeps them for every call.</summary>
    public void Dispose()
    {
    }
}

/// <summary>An <see cref="AvatarVoice"/> over streaming voices (ElevenLabs over a WebSocket), which take a reply as it's written.</summary>
public sealed class StreamingAvatarVoice : AvatarVoice, IStreamingSpeechSynthesizer
{
    internal StreamingAvatarVoice(IStreamingSpeechSynthesizer initial) : base(initial)
    {
    }

    public IAsyncEnumerable<AudioSegment> SynthesizeAsync(IAsyncEnumerable<string> textChunks, CancellationToken cancellationToken = default) =>
        ((IStreamingSpeechSynthesizer)Current).SynthesizeAsync(textChunks, cancellationToken);
}

/// <summary>The stand-in model when none is configured: it repeats what the caller said.</summary>
public sealed class EchoChatClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, LastCallerText(messages))));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, LastCallerText(messages));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey == null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private static string LastCallerText(IEnumerable<ChatMessage> messages) =>
        messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
}
