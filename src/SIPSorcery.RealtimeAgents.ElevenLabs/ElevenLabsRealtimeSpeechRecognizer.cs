//-----------------------------------------------------------------------------
// Filename: ElevenLabsRealtimeSpeechRecognizer.cs
//
// Description: ElevenLabs realtime speech-to-text (Scribe v2) over a WebSocket
// (/v1/speech-to-text/realtime). The caller's audio streams to the service,
// which finds the utterances itself and sends partial transcripts as the
// caller speaks and a committed one when they stop. The first partial of an
// utterance is the speech onset the session interrupts itself on.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              ElevenLabsStreamingSpeechRecognizer, with
//                              partials, speech onset and any input rate.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SIPSorcery.RealtimeAgents.ElevenLabs;

/// <summary>
/// A call's ElevenLabs realtime speech recogniser: the audio streams to the
/// service over a WebSocket, which decides where utterances end. Partial
/// transcripts arrive while the caller speaks.
/// </summary>
public sealed class ElevenLabsRealtimeSpeechRecognizer : ISpeechRecognizer
{
    private const int SEND_SAMPLES = ElevenLabsApi.SampleRateHz / 10;   // 100 ms a message.

    private readonly ElevenLabsOptions _options;
    private readonly ILogger _logger;
    private readonly Channel<short[]> _audio = Channel.CreateUnbounded<short[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource _shutdown = new();

    private StreamingResampler? _resampler;
    private ClientWebSocket? _ws;
    private Task? _sending;
    private Task? _receiving;
    private bool _inUtterance;
    private int _started;
    private volatile bool _disposed;

    /// <summary>A recogniser for one call.</summary>
    public ElevenLabsRealtimeSpeechRecognizer(ElevenLabsOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
        _logger = (options.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger<ElevenLabsRealtimeSpeechRecognizer>();
    }

    /// <inheritdoc/>
    public event Action? OnSpeechStarted;

    /// <inheritdoc/>
    public event Action<string>? OnPartialUtterance;

    /// <inheritdoc/>
    public event Action<string>? OnUtterance;

    /// <summary>Connects to the service and starts streaming.</summary>
    /// <exception cref="WebSocketException">The connection failed or was refused.</exception>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(ElevenLabsRealtimeSpeechRecognizer));
        }
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        var uri = ElevenLabsApi.WebSocket(_options,
            $"/v1/speech-to-text/realtime?model_id={Uri.EscapeDataString(_options.RealtimeTranscriptionModel)}" +
            $"&audio_format={ElevenLabsApi.PcmFormat}&commit_strategy=vad");
        using var connecting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
        _ws = await ElevenLabsApi.ConnectAsync(_options, uri, connecting.Token).ConfigureAwait(false);

        _sending = Task.Run(SendLoopAsync);
        _receiving = Task.Run(ReceiveLoopAsync);
        _logger.LogDebug("ElevenLabs realtime speech-to-text connected ({Model}).", _options.RealtimeTranscriptionModel);
    }

    /// <inheritdoc/>
    public void WriteAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        if (_disposed || _sending == null || pcm16.IsEmpty || sampleRateHz <= 0)
        {
            return;
        }

        if (_resampler == null || _resampler.InputRateHz != sampleRateHz)
        {
            _resampler = new StreamingResampler(sampleRateHz, ElevenLabsApi.SampleRateHz);
        }

        var block = _resampler.Process(pcm16);
        if (block.Length > 0)
        {
            _audio.Writer.TryWrite(block);
        }
    }

    private async Task SendLoopAsync()
    {
        var batch = new List<short>(SEND_SAMPLES * 2);
        try
        {
            await foreach (var block in _audio.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
            {
                batch.AddRange(block);
                if (batch.Count < SEND_SAMPLES)
                {
                    continue;
                }

                await ElevenLabsApi.SendJsonAsync(_ws!, new
                {
                    message_type = "input_audio_chunk",
                    audio_base_64 = Convert.ToBase64String(ElevenLabsApi.ToBytes(batch.ToArray())),
                    sample_rate = ElevenLabsApi.SampleRateHz,
                }, _shutdown.Token).ConfigureAwait(false);
                batch.Clear();
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception excp)
        {
            _logger.LogError(excp, "ElevenLabs realtime speech-to-text stopped sending.");
        }
    }

    private async Task ReceiveLoopAsync()
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (!_shutdown.IsCancellationRequested)
            {
                var message = await ElevenLabsApi.ReceiveAsync(_ws!, buffer, _shutdown.Token).ConfigureAwait(false);
                if (message == null)
                {
                    if (!_shutdown.IsCancellationRequested)
                    {
                        _logger.LogWarning("ElevenLabs closed the realtime speech-to-text connection.");
                    }
                    return;
                }
                Handle(message);
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
        }
        catch (Exception excp)
        {
            _logger.LogError(excp, "ElevenLabs realtime speech-to-text stopped receiving.");
        }
    }

    private void Handle(string message)
    {
        using var doc = JsonDocument.Parse(message);
        var root = doc.RootElement;
        if (!root.TryGetProperty("message_type", out var typeElement))
        {
            return;
        }

        var type = typeElement.GetString();
        var text = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()?.Trim() : null;

        switch (type)
        {
            case "partial_transcript":
                if (string.IsNullOrEmpty(text))
                {
                    return;
                }
                if (!_inUtterance)
                {
                    _inUtterance = true;
                    Raise(OnSpeechStarted);
                }
                Raise(OnPartialUtterance, text!);
                break;

            case "committed_transcript":
            case "committed_transcript_with_timestamps":
                _inUtterance = false;
                if (!string.IsNullOrEmpty(text))
                {
                    _logger.LogDebug("ElevenLabs heard \"{Text}\".", text);
                    Raise(OnUtterance, text!);
                }
                break;

            case "session_started":
                break;

            default:
                if (type != null && (type.Contains("error", StringComparison.OrdinalIgnoreCase) || type.Contains("exceeded", StringComparison.OrdinalIgnoreCase)))
                {
                    _logger.LogError("ElevenLabs realtime speech-to-text: {Message}", message);
                }
                break;
        }
    }

    private void Raise(Action? handler)
    {
        try
        {
            handler?.Invoke();
        }
        catch (Exception excp)
        {
            _logger.LogWarning(excp, "OnSpeechStarted handler threw.");
        }
    }

    private void Raise(Action<string>? handler, string text)
    {
        try
        {
            handler?.Invoke(text);
        }
        catch (Exception excp)
        {
            _logger.LogWarning(excp, "Transcript handler threw.");
        }
    }

    /// <summary>Stops streaming and closes the connection.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        // The sender finishes what's queued and stops, so the close isn't sent over a send.
        _audio.Writer.TryComplete();
        try
        {
            _sending?.Wait(TimeSpan.FromSeconds(1));
            if (_ws != null && (_sending?.IsCompleted ?? true))
            {
                ElevenLabsApi.CloseAsync(_ws).Wait(TimeSpan.FromSeconds(2));
            }

            // Cancelling aborts whatever is still pending on the socket.
            _shutdown.Cancel();
            Task.WaitAll(new[] { _sending ?? Task.CompletedTask, _receiving ?? Task.CompletedTask }, TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // The loops log their own failures.
        }
        _ws?.Dispose();
        if ((_sending?.IsCompleted ?? true) && (_receiving?.IsCompleted ?? true))
        {
            _shutdown.Dispose();
        }
    }
}
