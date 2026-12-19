//-----------------------------------------------------------------------------
// Filename: AgentEngines.cs
//
// Description: The speech and AI engines the avatar talks with, from the
// SIPSorcery.RealtimeAgents engine packages. Loaded once, before the plugin
// connects, and shared by every call; each call gets its own speech
// recogniser.
//
// - The voice: ElevenLabs when ELEVENLABS_API_KEY is set, else a local sherpa
//   (Piper) voice from C:\tools\sherpa-tts.
// - Speech recognition: ElevenLabs Scribe, else the sherpa model in
//   SHERPA_STT_DIR or the first under C:\tools\sherpa-stt.
// - The model: an OpenAI-compatible endpoint at LLM_ENDPOINT, else a GGUF in
//   process (LLM_GGUF, or the first in C:\tools\llm), else an echo that
//   repeats what the caller said.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 19 Dec 2026  Aaron Clauson   Created, from WebRTCVrmAvatar's.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.ClientModel;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenAI;
using SIPSorcery.RealtimeAgents;
using SIPSorcery.RealtimeAgents.ElevenLabs;
using SIPSorcery.RealtimeAgents.LlamaSharp;
using SIPSorcery.RealtimeAgents.Sherpa;

namespace AgentAvatar;

public sealed class AgentEngines
{
    private const string SherpaTtsRoot = @"C:\tools\sherpa-tts";
    private const string SherpaSttRoot = @"C:\tools\sherpa-stt";
    private const string LlmDir = @"C:\tools\llm";

    // The sherpa voices tried for each gender, best first, before any other voice in the folder.
    private static readonly string[] MaleVoices = ["vits-piper-en_US-ryan-high"];
    private static readonly string[] FemaleVoices =
    [
        "vits-piper-en_US-hfc_female-medium",
        "vits-piper-en_US-amy-medium",
        "vits-piper-en_US-amy-low",
        "vits-piper-en_US-kathleen-low",
    ];

    private AgentEngines(ISpeechSynthesizer voice, string voiceName)
    {
        Voice = voice;
        VoiceName = voiceName;
    }

    /// <summary>The voice every call speaks with.</summary>
    public ISpeechSynthesizer Voice { get; }

    /// <summary>What the voice is, for the console.</summary>
    public string VoiceName { get; }

    /// <summary>Makes a speech recogniser for a call; null when there's none, and the avatar can't listen.</summary>
    public Func<ISpeechRecognizer>? CreateRecognizer { get; private set; }

    /// <summary>What the speech recognition is, for the console.</summary>
    public string ListeningName { get; private set; } = "none";

    /// <summary>The model, shared by every call: an echo when none is configured.</summary>
    public IChatClient ChatClient { get; private set; } = new EchoChatClient();

    /// <summary>What the model is, for the console.</summary>
    public string ModelName { get; private set; } = "none: an echo repeats what the caller says";

    /// <summary>
    /// Loads and warms the engines. Null, having said why, when there's no voice: the avatar
    /// couldn't say anything.
    /// </summary>
    /// <param name="voice">A sherpa voice folder (a path, a name under C:\tools\sherpa-tts, or
    /// the end of one), or with ElevenLabs a voice id. Null for the default.</param>
    /// <param name="female">The avatar's gender, if known, for the default voice.</param>
    public static async Task<AgentEngines?> LoadAsync(string? voice, bool? female, ILoggerFactory loggerFactory, Action<string> say)
    {
        var elevenLabs = ElevenLabsFromEnvironment(loggerFactory);
        var (synthesizer, voiceName) = elevenLabs != null
            ? await LoadElevenLabsVoiceAsync(elevenLabs, voice, female, loggerFactory, say).ConfigureAwait(false)
            : LoadSherpaVoice(voice, female, loggerFactory, say);
        if (synthesizer == null) return null;
        await WarmUpAsync(synthesizer, say).ConfigureAwait(false);

        var engines = new AgentEngines(synthesizer, voiceName!);
        await engines.LoadListeningAsync(elevenLabs, loggerFactory, say).ConfigureAwait(false);
        await engines.LoadModelAsync(loggerFactory, say).ConfigureAwait(false);
        return engines;
    }

    // --- The voice -----------------------------------------------------------------------

    private static (ISpeechSynthesizer?, string?) LoadSherpaVoice(string? voice, bool? female, ILoggerFactory loggerFactory, Action<string> say)
    {
        string? dir = voice != null ? FindSherpaVoice(voice) : DefaultSherpaVoice(female);
        if (dir == null)
        {
            say(voice != null
                ? $"No sherpa voice called {voice} (a folder, or one under {SherpaTtsRoot})."
                : $"No voice: download a sherpa (Piper) voice to {SherpaTtsRoot}, or set ELEVENLABS_API_KEY. See the README.");
            return (null, null);
        }

        try
        {
            var synthesizer = SherpaSpeechSynthesizer.Load(dir, new SherpaSpeechSynthesizerOptions { LoggerFactory = loggerFactory });
            return (synthesizer, $"{synthesizer.VoiceName} (sherpa-onnx, in process)");
        }
        catch (Exception ex)
        {
            say($"Couldn't load the voice in {dir}: {ex.Message}");
            return (null, null);
        }
    }

    /// <summary>A voice folder: a path, a folder under C:\tools\sherpa-tts, or the end of one's name ("amy-medium").</summary>
    private static string? FindSherpaVoice(string voice)
    {
        if (Directory.Exists(voice)) return Path.GetFullPath(voice);
        return SherpaVoices().FirstOrDefault(d => Path.GetFileName(d).Equals(voice, StringComparison.OrdinalIgnoreCase))
            ?? SherpaVoices().FirstOrDefault(d => Path.GetFileName(d).EndsWith(voice, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The voice for the avatar's gender if there's one, else the other's, else any.</summary>
    private static string? DefaultSherpaVoice(bool? female)
    {
        var preferred = female == true ? FemaleVoices.Concat(MaleVoices) : MaleVoices.Concat(FemaleVoices);
        var installed = SherpaVoices().ToList();
        return preferred.Select(name => installed.FirstOrDefault(d => Path.GetFileName(d).Equals(name, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(d => d != null) ?? installed.FirstOrDefault();
    }

    private static IEnumerable<string> SherpaVoices() => Directory.Exists(SherpaTtsRoot)
        ? Directory.EnumerateDirectories(SherpaTtsRoot).Where(d => Directory.EnumerateFiles(d, "*.onnx").Any()).Order(StringComparer.Ordinal)
        : [];

    /// <summary>
    /// The ElevenLabs voice: the one asked for, checked by saying "Hi." (a few characters of
    /// credit). One the account won't speak with (a Voice Library voice not added to it, or one
    /// that needs a paid plan) has one of the account's own stand in, of the avatar's gender
    /// if there is one.
    /// </summary>
    private static async Task<(ISpeechSynthesizer?, string?)> LoadElevenLabsVoiceAsync(ElevenLabsOptions defaults, string? voice,
        bool? female, ILoggerFactory loggerFactory, Action<string> say)
    {
        var options = WithVoice(defaults, voice ?? Env("ELEVENLABS_VOICE_ID") ?? defaults.VoiceId, loggerFactory);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string? check = null;
        try
        {
            if (!await ElevenLabsVoices.CanSpeakAsync(options, cancellationToken: timeout.Token).ConfigureAwait(false))
            {
                var standIn = await ElevenLabsVoices.FindSpeakingVoiceAsync(options, female switch { true => "female", false => "male", _ => null },
                    cancellationToken: timeout.Token).ConfigureAwait(false);
                if (standIn == null)
                {
                    say($"ElevenLabs won't speak with the voice {options.VoiceId}, nor any other of the account's tried. " +
                        "Add it to the account (My Voices), or set ELEVENLABS_VOICE_ID to one of the account's voices.");
                    return (null, null);
                }
                say($"ElevenLabs won't speak with the voice {options.VoiceId} (add it to the account, or set ELEVENLABS_VOICE_ID): " +
                    $"speaking with the account's {standIn} instead.");
                options = WithVoice(defaults, standIn.VoiceId, loggerFactory);
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
        {
            say($"ElevenLabs won't speak with this key: {ex.Message}");
            return (null, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            check = $", unchecked: {(ex is OperationCanceledException ? "the check timed out" : ex.Message)}";
        }
        return (new ElevenLabsSpeechSynthesizer(options), $"ElevenLabs {options.VoiceId} ({options.SpeechModel}{check})");
    }

    private static ElevenLabsOptions WithVoice(ElevenLabsOptions defaults, string voiceId, ILoggerFactory loggerFactory) => new()
    {
        ApiKey = defaults.ApiKey,
        VoiceId = voiceId,
        SpeechModel = defaults.SpeechModel,
        TranscriptionModel = defaults.TranscriptionModel,
        BaseUri = defaults.BaseUri,
        LoggerFactory = loggerFactory,
    };

    private static ElevenLabsOptions? ElevenLabsFromEnvironment(ILoggerFactory loggerFactory)
    {
        if (Env("ELEVENLABS_API_KEY") is not { } key) return null;
        var defaults = new ElevenLabsOptions { ApiKey = key };
        return new ElevenLabsOptions
        {
            ApiKey = key.Trim(),
            SpeechModel = Env("ELEVENLABS_MODEL") ?? defaults.SpeechModel,
            TranscriptionModel = Env("ELEVENLABS_STT_MODEL") ?? defaults.TranscriptionModel,
            BaseUri = Env("ELEVENLABS_BASE_URL") is { } baseUrl ? new Uri(baseUrl) : defaults.BaseUri,
            LoggerFactory = loggerFactory,
        };
    }

    // --- Listening -----------------------------------------------------------------------

    private async Task LoadListeningAsync(ElevenLabsOptions? elevenLabs, ILoggerFactory loggerFactory, Action<string> say)
    {
        if (elevenLabs != null)
        {
            CreateRecognizer = () => new ElevenLabsSpeechRecognizer(elevenLabs);
            ListeningName = $"ElevenLabs {elevenLabs.TranscriptionModel}";
            return;
        }

        var dir = Env("SHERPA_STT_DIR");
        if (dir == null && Directory.Exists(SherpaSttRoot))
        {
            dir = Directory.EnumerateDirectories(SherpaSttRoot).Order(StringComparer.Ordinal)
                .FirstOrDefault(d => Directory.EnumerateFiles(d, "*encoder*.onnx").Any());
        }
        if (dir == null || !Directory.Exists(dir))
        {
            say($"No speech recognition (download a sherpa model to {SherpaSttRoot}, or set SHERPA_STT_DIR or ELEVENLABS_API_KEY): the avatar can talk but not listen.");
            return;
        }

        try
        {
            var model = SherpaRecognizerModel.Load(dir, new SherpaRecognizerModelOptions
            {
                Provider = Env("SHERPA_STT_PROVIDER") ?? "cpu",
                LoggerFactory = loggerFactory,
            });
            CreateRecognizer = () => new SherpaSpeechRecognizer(model);
            ListeningName = $"{model.Name} (sherpa-onnx {model.Family}, in process)";
            await WarmUpAsync(new SherpaSpeechRecognizer(model), say).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            say($"Couldn't load the speech recognition in {dir}: {ex.Message}. The avatar can talk but not listen.");
        }
    }

    // --- The model -----------------------------------------------------------------------

    private async Task LoadModelAsync(ILoggerFactory loggerFactory, Action<string> say)
    {
        try
        {
            if (Env("LLM_ENDPOINT") is { } endpoint)
            {
                var model = Env("LLM_MODEL") ?? "llama3.2";
                ChatClient = CreateOpenAiCompatibleClient(endpoint, model, Env("LLM_API_KEY"));
                ModelName = $"{model} at {endpoint}";
                return;
            }

            var gguf = Env("LLM_GGUF");
            if (gguf == null && Directory.Exists(LlmDir))
            {
                gguf = Directory.EnumerateFiles(LlmDir, "*.gguf").Order(StringComparer.Ordinal).FirstOrDefault();
            }
            if (gguf == null)
            {
                say($"No model (put a .gguf in {LlmDir}, or set LLM_GGUF or LLM_ENDPOINT): the avatar repeats what the caller says.");
                return;
            }

            int.TryParse(Env("LLM_GPU_LAYERS"), out int gpuLayers);
            var llama = LlamaChatClient.Load(gguf, new LlamaChatClientOptions { GpuLayerCount = gpuLayers, LoggerFactory = loggerFactory });
            ChatClient = llama;
            ModelName = $"{llama.ModelName} (LLamaSharp, in process)";
            await WarmUpAsync(llama, say).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            say($"Couldn't load the model: {ex.Message}. The avatar repeats what the caller says.");
        }
    }

    /// <summary>
    /// An OpenAI-compatible chat endpoint (Ollama, LM Studio, OpenAI itself) through
    /// Microsoft.Extensions.AI. LLM_ENDPOINT is the chat completions URL, or the base it's under.
    /// </summary>
    private static IChatClient CreateOpenAiCompatibleClient(string endpoint, string model, string? apiKey)
    {
        const string ChatCompletions = "/chat/completions";
        var baseUrl = endpoint.TrimEnd('/');
        if (baseUrl.EndsWith(ChatCompletions, StringComparison.OrdinalIgnoreCase)) baseUrl = baseUrl[..^ChatCompletions.Length];
        var openAi = new OpenAIClient(new ApiKeyCredential(apiKey ?? "none"), new OpenAIClientOptions { Endpoint = new Uri(baseUrl) });
        return openAi.GetChatClient(model).AsIChatClient();
    }

    // --- Both ----------------------------------------------------------------------------

    /// <summary>Runs an engine once, so the first call doesn't wait for it to load its weights.</summary>
    private static async Task WarmUpAsync(object engine, Action<string> say)
    {
        if (engine is not IWarmable warmable) return;
        try
        {
            await warmable.WarmUpAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            say($"Warming up {engine.GetType().Name} failed ({ex.Message}); its first use will be slower.");
        }
    }

    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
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
