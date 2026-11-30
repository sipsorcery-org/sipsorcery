//-----------------------------------------------------------------------------
// Filename: ElevenLabsSpeechRecognizer.cs
//
// Description: ElevenLabs speech-to-text (Scribe) over HTTP, an utterance at a
// time. The base class finds the utterances; each is sent as a 16 kHz WAV to
// /v1/speech-to-text.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              ElevenLabsSpeechRecognizer.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SIPSorcery.RealtimeAgents.ElevenLabs;

/// <summary>
/// A call's ElevenLabs speech recogniser: utterances are found locally and
/// transcribed by Scribe over HTTP, so each is heard a moment after it ends.
/// <see cref="ElevenLabsRealtimeSpeechRecognizer"/> streams instead.
/// </summary>
public sealed class ElevenLabsSpeechRecognizer : SegmentingSpeechRecognizer
{
    private readonly ElevenLabsOptions _options;

    /// <summary>A recogniser for one call, listening with <paramref name="segmenter"/> (the defaults if null).</summary>
    public ElevenLabsSpeechRecognizer(ElevenLabsOptions options, SpeechSegmenterOptions? segmenter = null)
        : base(segmenter, (options?.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger<ElevenLabsSpeechRecognizer>())
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
    }

    /// <inheritdoc/>
    protected override async Task<string> TranscribeAsync(ReadOnlyMemory<short> pcm16k, CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(_options.TranscriptionModel), "model_id");
        var file = new ByteArrayContent(ToWav(pcm16k.Span, SampleRateHz));
        file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(file, "file", "utterance.wav");

        using var request = new HttpRequestMessage(HttpMethod.Post, ElevenLabsApi.Https(_options, "/v1/speech-to-text")) { Content = form };
        request.Headers.Add("xi-api-key", _options.ApiKey);

        using var response = await ElevenLabsApi.Http(_options).SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await ElevenLabsApi.ErrorAsync(response, "speech-to-text", cancellationToken).ConfigureAwait(false);
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString() ?? string.Empty
            : string.Empty;
    }

    /// <summary>16-bit mono PCM in a RIFF WAVE container.</summary>
    internal static byte[] ToWav(ReadOnlySpan<short> pcm, int sampleRateHz)
    {
        var wav = new byte[44 + pcm.Length * 2];
        var span = wav.AsSpan();
        Encoding.ASCII.GetBytes("RIFF", span);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(4), wav.Length - 8);
        Encoding.ASCII.GetBytes("WAVEfmt ", span.Slice(8));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(16), 16);                 // fmt chunk size.
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(20), 1);                  // PCM.
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(22), 1);                  // Mono.
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(24), sampleRateHz);
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(28), sampleRateHz * 2);   // Bytes a second.
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(32), 2);                  // Bytes a frame.
        BinaryPrimitives.WriteInt16LittleEndian(span.Slice(34), 16);                 // Bits a sample.
        Encoding.ASCII.GetBytes("data", span.Slice(36));
        BinaryPrimitives.WriteInt32LittleEndian(span.Slice(40), pcm.Length * 2);
        ElevenLabsApi.ToBytes(pcm).CopyTo(span.Slice(44));
        return wav;
    }
}
