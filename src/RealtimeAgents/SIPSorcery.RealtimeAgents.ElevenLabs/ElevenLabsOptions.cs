//-----------------------------------------------------------------------------
// Filename: ElevenLabsOptions.cs
//
// Description: The account, voice and models every ElevenLabs engine in this
// package is made from, and the plumbing they share: the API's URIs, its
// WebSocket messages and PCM byte handling.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              ElevenLabs engines.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents.ElevenLabs;

/// <summary>
/// An ElevenLabs account and the voice and models to use. One set of options
/// makes any of the package's engines.
/// </summary>
public sealed class ElevenLabsOptions
{
    /// <summary>The API key, sent as the xi-api-key header.</summary>
    public required string ApiKey { get; init; }

    /// <summary>
    /// The voice to speak with. Default "OZ0L6eISlOejga3XjDFt", Talia - Warm Soft Guide.
    /// It was the premade voice Rachel, which ElevenLabs has retired along with the other
    /// premade voices.
    /// </summary>
    public string VoiceId { get; init; } = "OZ0L6eISlOejga3XjDFt";

    /// <summary>The text-to-speech model. Default "eleven_turbo_v2_5", for low latency.</summary>
    public string SpeechModel { get; init; } = "eleven_turbo_v2_5";

    /// <summary>The speech-to-text model for <see cref="ElevenLabsSpeechRecognizer"/>. Default "scribe_v1".</summary>
    public string TranscriptionModel { get; init; } = "scribe_v1";

    /// <summary>The speech-to-text model for <see cref="ElevenLabsRealtimeSpeechRecognizer"/>. Default "scribe_v2_realtime".</summary>
    public string RealtimeTranscriptionModel { get; init; } = "scribe_v2_realtime";

    /// <summary>The API's address. Default https://api.elevenlabs.io; the WebSockets use the same host.</summary>
    public Uri BaseUri { get; init; } = new("https://api.elevenlabs.io");

    /// <summary>
    /// The HTTP client for the HTTP APIs; the engine makes its own if null. Give
    /// one to share its connection pool, or to set a proxy.
    /// </summary>
    public HttpClient? HttpClient { get; init; }

    /// <summary>Logging; none if null.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            throw new ArgumentException("An ElevenLabs API key is required.", nameof(ApiKey));
        }
        if (BaseUri == null || !BaseUri.IsAbsoluteUri)
        {
            throw new ArgumentException("BaseUri must be an absolute URI.", nameof(BaseUri));
        }
    }
}

/// <summary>What the engines share.</summary>
internal static class ElevenLabsApi
{
    /// <summary>The PCM rate asked for, and sent, everywhere: what the speech models work at.</summary>
    public const int SampleRateHz = 16000;

    public const string PcmFormat = "pcm_16000";

    private static readonly Lazy<HttpClient> _sharedHttp = new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });

    public static HttpClient Http(ElevenLabsOptions options) => options.HttpClient ?? _sharedHttp.Value;

    public static Uri Https(ElevenLabsOptions options, string pathAndQuery) => new(options.BaseUri, pathAndQuery);

    /// <summary>The same host as <see cref="ElevenLabsOptions.BaseUri"/>, over ws or wss.</summary>
    public static Uri WebSocket(ElevenLabsOptions options, string pathAndQuery)
    {
        var builder = new UriBuilder(new Uri(options.BaseUri, pathAndQuery))
        {
            Scheme = options.BaseUri.Scheme == Uri.UriSchemeHttp ? "ws" : "wss",
        };
        return builder.Uri;
    }

    public static async Task<ClientWebSocket> ConnectAsync(ElevenLabsOptions options, Uri uri, CancellationToken cancellationToken)
    {
        var ws = new ClientWebSocket();
        try
        {
            ws.Options.SetRequestHeader("xi-api-key", options.ApiKey);
            await ws.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
            return ws;
        }
        catch
        {
            ws.Dispose();
            throw;
        }
    }

    public static Task SendJsonAsync(ClientWebSocket ws, object message, CancellationToken cancellationToken) =>
        ws.SendAsync(JsonSerializer.SerializeToUtf8Bytes(message), WebSocketMessageType.Text, true, cancellationToken);

    /// <summary>Reads one text message, however many frames it came in; null when the socket closes.</summary>
    public static async Task<string?> ReceiveAsync(ClientWebSocket ws, byte[] buffer, CancellationToken cancellationToken)
    {
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
    }

    /// <summary>Closes the socket politely if it's open, without waiting long.</summary>
    public static async Task CloseAsync(ClientWebSocket ws)
    {
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception excp) when (excp is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // It's going anyway.
        }
    }

    /// <summary>Little-endian 16-bit PCM bytes as samples; an odd last byte is dropped.</summary>
    public static short[] ToSamples(ReadOnlySpan<byte> bytes)
    {
        var samples = new short[bytes.Length / 2];
        MemoryMarshal.Cast<byte, short>(bytes.Slice(0, samples.Length * 2)).CopyTo(samples);
        if (!BitConverter.IsLittleEndian)
        {
            for (int i = 0; i < samples.Length; i++)
            {
                samples[i] = System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(samples[i]);
            }
        }
        return samples;
    }

    /// <summary>Samples as little-endian 16-bit PCM bytes.</summary>
    public static byte[] ToBytes(ReadOnlySpan<short> samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), samples[i]);
        }
        return bytes;
    }

    /// <summary>The error's body, for a failed request's exception.</summary>
    public static async Task<HttpRequestException> ErrorAsync(HttpResponseMessage response, string what, CancellationToken cancellationToken) =>
        Error(response, what, await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false));

    /// <summary>A failed request's exception, with what the API said.</summary>
    public static HttpRequestException Error(HttpResponseMessage response, string what, string body)
    {
        if (body.Length > 500)
        {
            body = body.Substring(0, 500);
        }
        return new HttpRequestException($"ElevenLabs {what} failed with {(int)response.StatusCode} {response.ReasonPhrase}: {body}",
            null, response.StatusCode);
    }

    /// <summary>A response's body; empty if it can't be read.</summary>
    public static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception excp) when (excp is HttpRequestException or IOException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// ElevenLabs' code for an error, e.g. "voice_not_found", from its body: detail.code,
    /// detail.status, or a detail that's only a string. Null if there's none.
    /// </summary>
    public static string? ErrorCode(string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("detail", out var detail))
            {
                return null;
            }
            if (detail.ValueKind == JsonValueKind.String)
            {
                return detail.GetString();
            }
            foreach (var name in new[] { "code", "status" })
            {
                if (detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty(name, out var code) && code.ValueKind == JsonValueKind.String)
                {
                    return code.GetString();
                }
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
