//-----------------------------------------------------------------------------
// Filename: SegmentingSpeechRecognizer.cs
//
// Description: The front-end for speech-to-text engines that transcribe a
// whole utterance at a time (sherpa-onnx's offline models, ElevenLabs' batch
// API). It resamples the caller's audio to 16 kHz, finds the utterances with
// an energy voice-activity detector, raises OnSpeechStarted as soon as one
// has enough speech to be real (barge-in) and hands each finished one to the
// engine on a single worker.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              SpeechRecognizer, with speech onset, pre-roll,
//                              any input rate and cancellation added.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SIPSorcery.RealtimeAgents;

/// <summary>
/// A speech recogniser for an engine that transcribes whole utterances. It
/// does the listening: the caller's audio is resampled to 16 kHz and cut into
/// utterances by loudness, and each one is passed to <see cref="TranscribeAsync"/>
/// in turn. An engine only implements that, and <see cref="InitializeAsync"/>
/// if it has set-up to do.
/// </summary>
/// <remarks>
/// <see cref="OnSpeechStarted"/> is raised on the thread that called
/// <see cref="WriteAudio"/>, the moment an utterance has
/// <see cref="SpeechSegmenterOptions.MinimumSpeech"/> of speech; the agent
/// session interrupts itself on it. <see cref="OnUtterance"/> is raised from the
/// worker, one utterance at a time.
/// </remarks>
public abstract class SegmentingSpeechRecognizer : ISpeechRecognizer
{
    /// <summary>The rate of the audio given to <see cref="TranscribeAsync"/>.</summary>
    public const int SampleRateHz = 16000;

    private readonly int _speechThreshold;
    private readonly int _minimumSpeech;
    private readonly int _endOfUtterance;
    private readonly int _maximumUtterance;
    private readonly short[] _preRoll;

    private readonly Channel<short[]> _utterances = Channel.CreateUnbounded<short[]>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource _shutdown = new();

    // Listening state, touched only by WriteAudio's caller.
    private StreamingResampler? _resampler;
    private readonly List<short> _utterance = new();
    private int _preRollStart;
    private int _preRollCount;
    private bool _inUtterance;
    private int _speechSamples;
    private int _trailingSilence;
    private bool _onsetRaised;

    private volatile Task? _worker;
    private int _started;
    private volatile bool _disposed;

    /// <summary>A recogniser with the given voice-activity tuning (the defaults if null).</summary>
    protected SegmentingSpeechRecognizer(SpeechSegmenterOptions? options = null, ILogger? logger = null)
    {
        options ??= new SpeechSegmenterOptions();
        if (options.SpeechThreshold <= 0) { throw new ArgumentOutOfRangeException(nameof(options), "SpeechThreshold must be positive."); }
        if (options.EndOfUtterance <= TimeSpan.Zero) { throw new ArgumentOutOfRangeException(nameof(options), "EndOfUtterance must be positive."); }
        if (options.MaximumUtterance <= options.EndOfUtterance) { throw new ArgumentOutOfRangeException(nameof(options), "MaximumUtterance must be longer than EndOfUtterance."); }
        if (options.MinimumSpeech < TimeSpan.Zero || options.PreRoll < TimeSpan.Zero) { throw new ArgumentOutOfRangeException(nameof(options), "MinimumSpeech and PreRoll can't be negative."); }

        _speechThreshold = (int)Math.Ceiling(options.SpeechThreshold);
        _minimumSpeech = Samples(options.MinimumSpeech);
        _endOfUtterance = Samples(options.EndOfUtterance);
        _maximumUtterance = Samples(options.MaximumUtterance);
        _preRoll = new short[Samples(options.PreRoll)];
        Logger = logger ?? NullLogger.Instance;
    }

    /// <inheritdoc/>
    public event Action? OnSpeechStarted;

    /// <inheritdoc/>
    public event Action<string>? OnPartialUtterance;

    /// <inheritdoc/>
    public event Action<string>? OnUtterance;

    /// <summary>The engine's logger.</summary>
    protected ILogger Logger { get; }

    /// <summary>Cancelled when the recogniser is disposed.</summary>
    protected CancellationToken ShutdownToken => _shutdown.Token;

    /// <summary>One-off set-up (loading a model, say), run by <see cref="StartAsync"/> before listening starts.</summary>
    protected virtual Task InitializeAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Transcribes one utterance of 16 kHz 16-bit mono PCM. Called on the worker,
    /// one utterance at a time. Return empty for nothing said; a thrown exception
    /// is logged and the utterance dropped.
    /// </summary>
    protected abstract Task<string> TranscribeAsync(ReadOnlyMemory<short> pcm16k, CancellationToken cancellationToken);

    /// <summary>For an engine that can show the utterance in progress.</summary>
    protected void RaisePartialUtterance(string text) => Raise(OnPartialUtterance, text, nameof(OnPartialUtterance));

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(GetType().Name);
        }
        if (Interlocked.Exchange(ref _started, 1) == 1)
        {
            return;
        }

        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        _worker = Task.Run(TranscribeLoopAsync);
    }

    /// <inheritdoc/>
    public void WriteAudio(ReadOnlySpan<short> pcm16, int sampleRateHz)
    {
        if (_disposed || _worker == null || pcm16.IsEmpty || sampleRateHz <= 0)
        {
            return;
        }

        if (_resampler == null || _resampler.InputRateHz != sampleRateHz)
        {
            _resampler = new StreamingResampler(sampleRateHz, SampleRateHz);
        }

        var block = _resampler.Process(pcm16);
        if (block.Length > 0)
        {
            Listen(block);
        }
    }

    private void Listen(short[] block)
    {
        if (Rms(block) >= _speechThreshold)
        {
            if (!_inUtterance)
            {
                _inUtterance = true;
                TakePreRoll();
            }
            _utterance.AddRange(block);
            _speechSamples += block.Length;
            _trailingSilence = 0;

            if (!_onsetRaised && _speechSamples >= _minimumSpeech)
            {
                _onsetRaised = true;
                Raise(OnSpeechStarted, nameof(OnSpeechStarted));
            }
        }
        else if (_inUtterance)
        {
            // Trailing silence stays in: it gives the engine a clean end to the last word.
            _utterance.AddRange(block);
            _trailingSilence += block.Length;
        }
        else
        {
            KeepPreRoll(block);
        }

        if (_inUtterance && (_trailingSilence >= _endOfUtterance || _utterance.Count >= _maximumUtterance))
        {
            if (_speechSamples >= _minimumSpeech)
            {
                _utterances.Writer.TryWrite(_utterance.ToArray());
            }

            _utterance.Clear();
            _inUtterance = false;
            _speechSamples = 0;
            _trailingSilence = 0;
            _onsetRaised = false;
        }
    }

    // The pre-roll is a ring of the latest quiet audio.
    private void KeepPreRoll(short[] block)
    {
        if (_preRoll.Length == 0)
        {
            return;
        }

        foreach (var sample in block.AsSpan(Math.Max(0, block.Length - _preRoll.Length)))
        {
            _preRoll[(_preRollStart + _preRollCount) % _preRoll.Length] = sample;
            if (_preRollCount < _preRoll.Length)
            {
                _preRollCount++;
            }
            else
            {
                _preRollStart = (_preRollStart + 1) % _preRoll.Length;
            }
        }
    }

    private void TakePreRoll()
    {
        for (int i = 0; i < _preRollCount; i++)
        {
            _utterance.Add(_preRoll[(_preRollStart + i) % _preRoll.Length]);
        }
        _preRollStart = 0;
        _preRollCount = 0;
    }

    private async Task TranscribeLoopAsync()
    {
        try
        {
            await foreach (var pcm in _utterances.Reader.ReadAllAsync(_shutdown.Token).ConfigureAwait(false))
            {
                string text;
                try
                {
                    text = Clean(await TranscribeAsync(pcm, _shutdown.Token).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception excp)
                {
                    Logger.LogWarning(excp, "{Engine} couldn't transcribe a {Ms} ms utterance.", GetType().Name, pcm.Length * 1000 / SampleRateHz);
                    continue;
                }

                if (text.Length > 0)
                {
                    Logger.LogDebug("{Engine} heard \"{Text}\".", GetType().Name, text);
                    Raise(OnUtterance, text, nameof(OnUtterance));
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    // Whisper says "[BLANK_AUDIO]" or "(silence)" for audio with no words in it.
    private static string Clean(string? text)
    {
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t))
        {
            return string.Empty;
        }
        if ((t![0] == '[' && t[^1] == ']') || (t[0] == '(' && t[^1] == ')'))
        {
            return string.Empty;
        }
        return t;
    }

    private static int Samples(TimeSpan duration) => (int)(duration.TotalSeconds * SampleRateHz);

    private static double Rms(short[] pcm)
    {
        double sum = 0;
        foreach (var sample in pcm)
        {
            sum += (double)sample * sample;
        }
        return Math.Sqrt(sum / pcm.Length);
    }

    private void Raise(Action? handler, string name)
    {
        try
        {
            handler?.Invoke();
        }
        catch (Exception excp)
        {
            Logger.LogWarning(excp, "{Event} handler threw.", name);
        }
    }

    private void Raise(Action<string>? handler, string text, string name)
    {
        try
        {
            handler?.Invoke(text);
        }
        catch (Exception excp)
        {
            Logger.LogWarning(excp, "{Event} handler threw.", name);
        }
    }

    /// <summary>Stops listening, waits briefly for an utterance being transcribed, then frees the engine.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Stops the worker. An engine overriding this calls the base first, so its
    /// own resources are freed after the worker has stopped using them.
    /// </summary>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        if (disposing)
        {
            _shutdown.Cancel();
            _utterances.Writer.TryComplete();
            try
            {
                _worker?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
                // The loop handles its own failures; nothing more to do.
            }

            // A transcription that outlasted the wait still holds the token.
            if (_worker == null || _worker.IsCompleted)
            {
                _shutdown.Dispose();
            }
        }
    }
}
