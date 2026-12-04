//-----------------------------------------------------------------------------
// Filename: AzureSpeechSynthesizer.cs
//
// Description: Azure neural text-to-speech as the RealtimeAgents ISpeechSynthesizer
// for the "agent" endpoint's cascade. Each sentence the session hands over is
// synthesised as raw 16 kHz 16-bit mono PCM and returned as one segment; the
// session paces it out and drives the avatar's mouth from it.
//
// A failed synthesis is logged and says nothing, rather than ending the call.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 26 Jun 2026	Aaron Clauson	Created as AzureTts, Wexford, Ireland.
// 04 Dec 2026  Aaron Clauson   An ISpeechSynthesizer for the agent's AgentSession; the
//                              viseme timeline is gone (the avatars follow the audio).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CognitiveServices.Speech;
using Microsoft.Extensions.Logging;
using SIPSorcery.RealtimeAgents;

namespace SIPSorcery.Cli.Commands.Bridge;

public sealed class AzureSpeechSynthesizer : ISpeechSynthesizer
{
    public const int SampleRate = 16000;

    private readonly SpeechConfig _speechConfig;
    private readonly ILogger _logger;

    public AzureSpeechSynthesizer(string subscriptionKey, string region, string voiceName, ILogger logger)
    {
        _logger = logger;
        _speechConfig = SpeechConfig.FromSubscription(subscriptionKey, region);
        _speechConfig.SpeechSynthesisVoiceName = voiceName;
        // Raw 16kHz PCM, no RIFF header.
        _speechConfig.SetSpeechSynthesisOutputFormat(SpeechSynthesisOutputFormat.Raw16Khz16BitMonoPcm);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        byte[] audio;

        // No AudioConfig => the SDK does not play to the local speaker; the rendered PCM is taken
        // from the result instead.
        using (var synthesizer = new SpeechSynthesizer(_speechConfig, null))
        using (var result = await synthesizer.SpeakTextAsync(text).ConfigureAwait(false))
        {
            if (result.Reason != ResultReason.SynthesizingAudioCompleted)
            {
                var details = SpeechSynthesisCancellationDetails.FromResult(result);
                _logger.LogError("Azure TTS failed: {Reason}. {ErrorDetails}", result.Reason, details.ErrorDetails);
                yield break;
            }
            audio = result.AudioData;
        }

        cancellationToken.ThrowIfCancellationRequested();

        var pcm = new short[audio.Length / sizeof(short)];
        Buffer.BlockCopy(audio, 0, pcm, 0, pcm.Length * sizeof(short));
        yield return new AudioSegment(pcm, SampleRate);
    }

    public void Dispose()
    {
        // Each synthesis has its own SDK synthesiser; the config holds nothing to free.
    }
}
