//-----------------------------------------------------------------------------
// Filename: AzureSpeechRecognizer.cs
//
// Description: Continuous speech-to-text with the Azure Speech SDK, as the
// RealtimeAgents ISpeechRecognizer for the "agent" endpoint's cascade. The caller's
// audio is resampled to 16 kHz and pushed in; each final recognised utterance is
// raised on OnUtterance, and the interim hypotheses on OnPartialUtterance.
//
// It doesn't raise OnSpeechStarted: the agent listens half-duplex (see
// AgentParticipant), so there is nothing for an early barge-in to cut off, and the
// session still interrupts on a finished utterance.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 26 Jun 2026	Aaron Clauson	Created, Wexford, Ireland.
// 04 Dec 2026  Aaron Clauson   An ISpeechRecognizer for the agent's AgentSession.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CognitiveServices.Speech;
using Microsoft.CognitiveServices.Speech.Audio;
using Microsoft.Extensions.Logging;
using SIPSorcery.RealtimeAgents;

namespace SIPSorcery.Cli.Commands.Bridge;

public sealed class AzureSpeechRecognizer : ISpeechRecognizer
{
    public const int SampleRate = 16000;

    private readonly ILogger _logger;
    private readonly PushAudioInputStream _pushStream;
    private readonly AudioConfig _audioConfig;
    private readonly SpeechRecognizer _recognizer;
    private readonly object _writeLock = new();
    private StreamingResampler? _resampler;

    private bool _started;
    private volatile bool _disposed;

    /// <inheritdoc/>
    /// <remarks>Never raised; see the file header.</remarks>
    public event Action? OnSpeechStarted
    {
        add { }
        remove { }
    }

    /// <inheritdoc/>
    public event Action<string>? OnPartialUtterance;

    /// <inheritdoc/>
    public event Action<string>? OnUtterance;

    public AzureSpeechRecognizer(string subscriptionKey, string region, ILogger logger)
    {
        _logger = logger;

        var speechConfig = SpeechConfig.FromSubscription(subscriptionKey, region);
        _pushStream = AudioInputStream.CreatePushStream(AudioStreamFormat.GetWaveFormatPCM(SampleRate, 16, 1));
        _audioConfig = AudioConfig.FromStreamInput(_pushStream);
        _recognizer = new SpeechRecognizer(speechConfig, _audioConfig);

        _recognizer.Recognized += (s, e) =>
        {
            if (e.Result.Reason == ResultReason.RecognizedSpeech && !string.IsNullOrWhiteSpace(e.Result.Text))
            {
                _logger.LogInformation("Recognised: \"{Text}\"", e.Result.Text);
                OnUtterance?.Invoke(e.Result.Text);
            }
        };

        // Partial hypotheses (--verbose): if these appear, Azure is getting usable audio and the issue
        // is endpointing/quality; if they never appear while you speak, the audio is not reaching it.
        _recognizer.Recognizing += (s, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Result.Text))
            {
                _logger.LogDebug("Recognising: \"{Text}\"", e.Result.Text);
                OnPartialUtterance?.Invoke(e.Result.Text);
            }
        };

        _recognizer.Canceled += (s, e) =>
            _logger.LogWarning("Speech recognition canceled: {Reason}. {ErrorDetails}", e.Reason, e.ErrorDetails);
    }

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_started)
        {
            return;
        }
        _started = true;
        await _recognizer.StartContinuousRecognitionAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogDebug("Speech recognition started ({Rate}Hz mono).", SampleRate);
    }

    /// <inheritdoc/>
    public void WriteAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        if (_disposed || pcm16.IsEmpty)
        {
            return;
        }

        lock (_writeLock)
        {
            ReadOnlySpan<short> pcm = pcm16;
            if (sampleRateHz != SampleRate)
            {
                if (_resampler == null || _resampler.InputRateHz != sampleRateHz)
                {
                    _resampler = new StreamingResampler(sampleRateHz, SampleRate);
                }
                pcm = _resampler.Process(pcm16);
            }

            if (pcm.IsEmpty)
            {
                return;
            }

            var bytes = new byte[pcm.Length * sizeof(short)];
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(pcm).CopyTo(bytes);
            _pushStream.Write(bytes);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        try
        {
            if (_started)
            {
                _recognizer.StopContinuousRecognitionAsync().Wait(TimeSpan.FromSeconds(2));
            }
        }
        catch (Exception excp)
        {
            _logger.LogDebug("Speech recognizer stop error: {Error}", excp.Message);
        }

        lock (_writeLock)
        {
            try { _pushStream.Close(); } catch { /* best effort */ }
        }
        _recognizer.Dispose();
        _audioConfig.Dispose();
        _pushStream.Dispose();
    }
}
