//-----------------------------------------------------------------------------
// Filename: ElevenLabsStreamingSpeechSynthesizer.cs
//
// Description: ElevenLabs text-to-speech over its input-streaming WebSocket
// (/v1/text-to-speech/{voice_id}/stream-input). The reply's sentences are
// sent as the model writes them and the audio streams back meanwhile, so the
// agent starts speaking before the reply is finished.
//
// The session drives the mouth from this audio as it plays; the API's
// alignment timings aren't used (they drifted against chunked playback in
// the example this came from).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              ElevenLabsStreamingTtsSpeaker, with playback and
//                              the mouth left to the session.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SIPSorcery.RealtimeAgents.ElevenLabs;

/// <summary>
/// ElevenLabs text-to-speech over a WebSocket per reply: text goes in as it's
/// generated, audio comes back as it's made. Share one across calls; each
/// reply has its own connection.
/// </summary>
public sealed class ElevenLabsStreamingSpeechSynthesizer : IStreamingSpeechSynthesizer
{
    private readonly ElevenLabsOptions _options;

    /// <summary>A synthesiser speaking with <see cref="ElevenLabsOptions.VoiceId"/>.</summary>
    public ElevenLabsStreamingSpeechSynthesizer(ElevenLabsOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
    }

    /// <summary>Speaks <paramref name="text"/>, at 16 kHz.</summary>
    public IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text, CancellationToken cancellationToken = default) =>
        SynthesizeAsync(One(text), cancellationToken);

    /// <summary>Speaks the text as it arrives, at 16 kHz.</summary>
    /// <exception cref="WebSocketException">The connection failed or was refused.</exception>
    public async IAsyncEnumerable<AudioSegment> SynthesizeAsync(IAsyncEnumerable<string> textChunks,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var uri = ElevenLabsApi.WebSocket(_options,
            $"/v1/text-to-speech/{Uri.EscapeDataString(_options.VoiceId)}/stream-input" +
            $"?model_id={Uri.EscapeDataString(_options.SpeechModel)}&output_format={ElevenLabsApi.PcmFormat}");

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var ws = await ElevenLabsApi.ConnectAsync(_options, uri, stop.Token).ConfigureAwait(false);

        // The stream starts with the voice settings and a space.
        await ElevenLabsApi.SendJsonAsync(ws, new { text = " ", voice_settings = new { stability = 0.5, similarity_boost = 0.8 } }, stop.Token)
            .ConfigureAwait(false);

        var sending = SendTextAsync(ws, textChunks, stop.Token);
        try
        {
            var buffer = new byte[16 * 1024];
            while (true)
            {
                var message = await ElevenLabsApi.ReceiveAsync(ws, buffer, stop.Token).ConfigureAwait(false);
                if (message == null)
                {
                    break;
                }

                var (audio, isFinal, error) = Parse(message);
                if (error != null)
                {
                    throw new WebSocketException($"ElevenLabs text-to-speech failed: {error}");
                }
                if (audio != null && audio.Length > 0)
                {
                    yield return new AudioSegment(audio, ElevenLabsApi.SampleRateHz);
                }
                if (isFinal)
                {
                    break;
                }
            }

            await sending.ConfigureAwait(false);   // Surfaces a failed text stream.
        }
        finally
        {
            stop.Cancel();
            try
            {
                await sending.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Stopping early (the reply was cut off or the audio failed), or its
                // error was thrown above already.
            }
            await ElevenLabsApi.CloseAsync(ws).ConfigureAwait(false);
        }
    }

    private static async Task SendTextAsync(ClientWebSocket ws, IAsyncEnumerable<string> chunks, CancellationToken cancellationToken)
    {
        await foreach (var chunk in chunks.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            if (string.IsNullOrWhiteSpace(chunk))
            {
                continue;
            }
            // A trailing space has the API speak the chunk rather than wait for more of the sentence.
            var text = chunk.EndsWith(' ') ? chunk : chunk + " ";
            await ElevenLabsApi.SendJsonAsync(ws, new { text }, cancellationToken).ConfigureAwait(false);
        }
        await ElevenLabsApi.SendJsonAsync(ws, new { text = "" }, cancellationToken).ConfigureAwait(false);   // The end.
    }

    private static (short[]? Audio, bool IsFinal, string? Error) Parse(string message)
    {
        using var doc = JsonDocument.Parse(message);
        var root = doc.RootElement;

        short[]? audio = null;
        if (root.TryGetProperty("audio", out var audioElement) && audioElement.ValueKind == JsonValueKind.String)
        {
            var base64 = audioElement.GetString();
            if (!string.IsNullOrEmpty(base64))
            {
                audio = ElevenLabsApi.ToSamples(Convert.FromBase64String(base64));
            }
        }

        bool isFinal = root.TryGetProperty("isFinal", out var final) && final.ValueKind == JsonValueKind.True;
        string? error = root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String
            ? $"{errorElement.GetString()}: {(root.TryGetProperty("message", out var m) ? m.ToString() : string.Empty)}"
            : null;
        return (audio, isFinal, error);
    }

    private static async IAsyncEnumerable<string> One(string text)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        yield return text;
    }

    /// <summary>Nothing to free: each reply's connection closes with it.</summary>
    public void Dispose()
    {
    }
}
