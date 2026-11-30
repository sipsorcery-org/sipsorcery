//-----------------------------------------------------------------------------
// Filename: ChatClients.cs
//
// Description: The demo's two small IChatClients, beside the in-process
// LLamaSharp one:
//
//   * OpenAiCompatibleChatClient - an OpenAI-style chat completions endpoint:
//     a local server (Ollama, LM Studio, llama.cpp) or a hosted gateway such as
//     OpenRouter, where the only difference is an API key. Streams the reply as
//     the tokens arrive, so the avatar starts on the first sentence.
//   * EchoChatClient - for when no model is configured: the reply is the
//     caller's own words, so the avatar still says something.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from AvatarPipeline's LocalLlmClient,
//                              as Microsoft.Extensions.AI chat clients.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;

namespace demo;

/// <summary>
/// An OpenAI-compatible chat completions endpoint (Ollama, LM Studio, llama.cpp,
/// OpenRouter, OpenAI) as an <see cref="IChatClient"/>. Text only: no tools or images.
/// </summary>
public sealed class OpenAiCompatibleChatClient : IChatClient
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private readonly Uri _endpoint;
    private readonly string _model;

    /// <param name="endpoint">The chat completions URL, e.g. http://localhost:11434/v1/chat/completions.</param>
    /// <param name="model">The model's name at the endpoint.</param>
    /// <param name="apiKey">Sent as a bearer token; only hosted gateways need one.</param>
    public OpenAiCompatibleChatClient(Uri endpoint, string model, string apiKey = null)
    {
        _endpoint = endpoint;
        _model = model;

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            // OpenRouter's optional attribution headers; harmless elsewhere.
            _http.DefaultRequestHeaders.Add("HTTP-Referer", "https://sipsorcery.com");
            _http.DefaultRequestHeaders.Add("X-Title", "SIPSorcery Max Headroom Demo");
        }
    }

    public string Description => $"model {_model} at {_endpoint}";

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null,
        CancellationToken cancellationToken = default)
    {
        // JsonSerializer and StringContent rather than the System.Net.Http.Json helpers, whose
        // generic overloads aren't in every host's runtime.
        using var content = Request(messages, options, stream: false);
        using var response = await _http.PostAsync(_endpoint, content, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var completion = JsonSerializer.Deserialize<WireCompletion>(body);
        var text = completion?.Choices is { Length: > 0 } ? completion.Choices[0].Message?.Content : null;
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, text?.Trim() ?? string.Empty));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = Request(messages, options, stream: true),
        };

        // ResponseHeadersRead, so the body is read as it streams rather than buffered.
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            if (TryGetDelta(line, out bool done, out string delta))
            {
                if (done)
                {
                    break;
                }
                yield return new ChatResponseUpdate(ChatRole.Assistant, delta);
            }
        }
    }

    public object GetService(Type serviceType, object serviceKey = null) =>
        serviceKey == null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() => _http.Dispose();

    private StringContent Request(IEnumerable<ChatMessage> messages, ChatOptions options, bool stream)
    {
        var request = new WireRequest
        {
            Model = _model,
            Stream = stream,
            MaxTokens = options?.MaxOutputTokens,
            Temperature = options?.Temperature,
            Messages = messages
                .Where(m => m.Role == ChatRole.System || m.Role == ChatRole.User || m.Role == ChatRole.Assistant)
                .Where(m => !string.IsNullOrWhiteSpace(m.Text))
                .Select(m => new WireMessage { Role = m.Role.Value, Content = m.Text })
                .ToArray(),
        };
        return new StringContent(JsonSerializer.Serialize(request), Encoding.UTF8, "application/json");
    }

    /// <summary>
    /// Parses one server-sent event line, <c>data: {json}</c>: the content of
    /// <c>choices[0].delta</c>, or <paramref name="done"/> for <c>data: [DONE]</c>. False for
    /// anything else, a malformed chunk included.
    /// </summary>
    private static bool TryGetDelta(string line, out bool done, out string content)
    {
        done = false;
        content = null;

        if (string.IsNullOrEmpty(line) || !line.StartsWith("data:", StringComparison.Ordinal))
        {
            return false;
        }

        var payload = line.Substring("data:".Length).Trim();
        if (payload == "[DONE]")
        {
            done = true;
            return true;
        }

        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("delta", out var delta) &&
                delta.TryGetProperty("content", out var c) &&
                c.ValueKind == JsonValueKind.String)
            {
                content = c.GetString();
                return !string.IsNullOrEmpty(content);
            }
        }
        catch (JsonException)
        {
            // A malformed chunk; keep reading.
        }
        return false;
    }

    private sealed class WireRequest
    {
        [JsonPropertyName("model")] public string Model { get; set; }
        [JsonPropertyName("messages")] public WireMessage[] Messages { get; set; }
        [JsonPropertyName("stream")] public bool Stream { get; set; }

        [JsonPropertyName("max_tokens"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? MaxTokens { get; set; }

        [JsonPropertyName("temperature"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public float? Temperature { get; set; }
    }

    private sealed class WireMessage
    {
        [JsonPropertyName("role")] public string Role { get; set; }
        [JsonPropertyName("content")] public string Content { get; set; }
    }

    private sealed class WireCompletion
    {
        [JsonPropertyName("choices")] public WireChoice[] Choices { get; set; }
    }

    private sealed class WireChoice
    {
        [JsonPropertyName("message")] public WireMessage Message { get; set; }
    }
}

/// <summary>
/// The "model" when none is configured: it replies with the caller's last words, so the
/// avatar still talks back.
/// </summary>
public sealed class EchoChatClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions options = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, LastCallerText(messages))));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return new ChatResponseUpdate(ChatRole.Assistant, LastCallerText(messages));
    }

    public object GetService(Type serviceType, object serviceKey = null) =>
        serviceKey == null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private static string LastCallerText(IEnumerable<ChatMessage> messages) =>
        messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
}
