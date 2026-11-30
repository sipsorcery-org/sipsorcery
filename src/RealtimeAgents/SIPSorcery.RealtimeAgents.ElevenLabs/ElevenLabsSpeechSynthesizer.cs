//-----------------------------------------------------------------------------
// Filename: ElevenLabsSpeechSynthesizer.cs
//
// Description: ElevenLabs text-to-speech over HTTP, a request per sentence.
// It asks for raw 16 kHz PCM (output_format=pcm_16000), so there's nothing to
// decode, and passes the audio on in 100 ms segments as it's read.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              ElevenLabsTtsSpeaker.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Threading;

namespace SIPSorcery.RealtimeAgents.ElevenLabs;

/// <summary>
/// ElevenLabs text-to-speech, one HTTP request per sentence. Share one across
/// calls. For a reply that's still being generated,
/// <see cref="ElevenLabsStreamingSpeechSynthesizer"/> starts speaking sooner.
/// </summary>
public sealed class ElevenLabsSpeechSynthesizer : ISpeechSynthesizer
{
    private const int SEGMENT_BYTES = ElevenLabsApi.SampleRateHz / 10 * 2;   // 100 ms.

    private readonly ElevenLabsOptions _options;

    /// <summary>A synthesiser speaking with <see cref="ElevenLabsOptions.VoiceId"/>.</summary>
    public ElevenLabsSpeechSynthesizer(ElevenLabsOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
    }

    /// <summary>Speaks <paramref name="text"/>, at 16 kHz.</summary>
    /// <exception cref="HttpRequestException">ElevenLabs refused the request.</exception>
    public async IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        var uri = ElevenLabsApi.Https(_options,
            $"/v1/text-to-speech/{Uri.EscapeDataString(_options.VoiceId)}?output_format={ElevenLabsApi.PcmFormat}");
        using var request = new HttpRequestMessage(HttpMethod.Post, uri)
        {
            Content = JsonContent.Create(new { text, model_id = _options.SpeechModel }),
        };
        request.Headers.Add("xi-api-key", _options.ApiKey);

        using var response = await ElevenLabsApi.Http(_options)
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await ElevenLabsApi.ErrorAsync(response, "text-to-speech", cancellationToken).ConfigureAwait(false);
        }

        using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[SEGMENT_BYTES];
        int filled = 0;
        int read;
        while ((read = await body.ReadAsync(buffer.AsMemory(filled), cancellationToken).ConfigureAwait(false)) > 0)
        {
            filled += read;
            if (filled == buffer.Length)
            {
                yield return new AudioSegment(ElevenLabsApi.ToSamples(buffer), ElevenLabsApi.SampleRateHz);
                filled = 0;
            }
        }

        if (filled >= 2)
        {
            yield return new AudioSegment(ElevenLabsApi.ToSamples(buffer.AsSpan(0, filled)), ElevenLabsApi.SampleRateHz);
        }
    }

    /// <summary>Nothing to free: the HTTP client is shared, or the caller's.</summary>
    public void Dispose()
    {
    }
}
