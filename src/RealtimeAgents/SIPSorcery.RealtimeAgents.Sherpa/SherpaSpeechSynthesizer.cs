//-----------------------------------------------------------------------------
// Filename: SherpaSpeechSynthesizer.cs
//
// Description: Text-to-speech in process with sherpa-onnx
// (https://github.com/k2-fsa/sherpa-onnx) and a Piper VITS voice. The NuGet
// package carries the native libraries, espeak-ng included, so a voice is
// just a folder: the .onnx model, tokens.txt and espeak-ng-data.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              SherpaTtsSpeaker.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SherpaOnnx;

namespace SIPSorcery.RealtimeAgents.Sherpa;

/// <summary>Options for a <see cref="SherpaSpeechSynthesizer"/>.</summary>
public sealed class SherpaSpeechSynthesizerOptions
{
    /// <summary>Speaking rate: above 1 is faster. Default 1.</summary>
    public float Speed { get; init; } = 1.0f;

    /// <summary>The speaker, for a voice with more than one. Default 0.</summary>
    public int SpeakerId { get; init; }

    /// <summary>Threads for synthesis. Default half the cores, from 1 to 4.</summary>
    public int Threads { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>The onnxruntime provider. Default "cpu", which is comfortably faster than real time for VITS.</summary>
    public string Provider { get; init; } = "cpu";

    /// <summary>Logging; none if null.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }
}

/// <summary>
/// A sherpa-onnx Piper VITS voice. Load one and share it across calls: it holds
/// the model, and synthesis is serialised on it (one sentence takes a few
/// hundred milliseconds on a CPU).
/// </summary>
public sealed class SherpaSpeechSynthesizer : ISpeechSynthesizer, IWarmable
{
    private readonly OfflineTts _tts;
    private readonly SherpaSpeechSynthesizerOptions _options;
    private readonly ILogger _logger;
    private readonly object _generateLock = new();
    private Task? _warmUp;
    private bool _disposed;

    private SherpaSpeechSynthesizer(OfflineTts tts, string voiceName, SherpaSpeechSynthesizerOptions options, ILogger logger)
    {
        _tts = tts;
        _options = options;
        _logger = logger;
        VoiceName = voiceName;
        SampleRateHz = tts.SampleRate;
    }

    /// <summary>The voice, from its model's file name.</summary>
    public string VoiceName { get; }

    /// <summary>The rate of the audio the voice makes.</summary>
    public int SampleRateHz { get; }

    /// <summary>
    /// Loads the voice in <paramref name="modelDirectory"/>: an extracted
    /// sherpa-onnx <c>vits-piper-*</c> archive, holding the voice's .onnx model,
    /// tokens.txt and the espeak-ng-data folder.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">The folder isn't there.</exception>
    /// <exception cref="FileNotFoundException">A file the voice needs is missing.</exception>
    public static SherpaSpeechSynthesizer Load(string modelDirectory, SherpaSpeechSynthesizerOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(modelDirectory))
        {
            throw new ArgumentException("The voice's folder is required.", nameof(modelDirectory));
        }
        if (!Directory.Exists(modelDirectory))
        {
            throw new DirectoryNotFoundException($"No voice folder at {modelDirectory}.");
        }

        options ??= new SherpaSpeechSynthesizerOptions();
        var logger = (options.LoggerFactory ?? NullLoggerFactory.Instance).CreateLogger<SherpaSpeechSynthesizer>();

        var model = Directory.EnumerateFiles(modelDirectory, "*.onnx").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault()
            ?? throw new FileNotFoundException($"No .onnx voice model in {modelDirectory}.");
        var tokens = Path.Combine(modelDirectory, "tokens.txt");
        if (!File.Exists(tokens))
        {
            throw new FileNotFoundException($"No tokens.txt in {modelDirectory}.", tokens);
        }
        var data = Path.Combine(modelDirectory, "espeak-ng-data");
        if (!Directory.Exists(data))
        {
            throw new FileNotFoundException($"No espeak-ng-data folder in {modelDirectory}.", data);
        }

        var config = new OfflineTtsConfig();
        config.Model.Vits.Model = model;
        config.Model.Vits.Tokens = tokens;
        config.Model.Vits.DataDir = data;
        config.Model.NumThreads = options.Threads;
        config.Model.Provider = options.Provider;

        var sw = Stopwatch.StartNew();
        var tts = new OfflineTts(config);
        var name = Path.GetFileNameWithoutExtension(model);
        logger.LogInformation("Loaded the voice {Voice} ({Rate} Hz, {Speakers} speaker(s)) in {Ms} ms.",
            name, tts.SampleRate, tts.NumSpeakers, sw.ElapsedMilliseconds);

        return new SherpaSpeechSynthesizer(tts, name, options, logger);
    }

    /// <summary>Speaks <paramref name="text"/> in one segment, at <see cref="SampleRateHz"/>.</summary>
    public async IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        // The native call can't be cancelled; a cancelled caller stops waiting for it.
        var pcm = await Task.Run(() => Generate(text), cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        if (pcm.Length > 0)
        {
            yield return new AudioSegment(pcm, SampleRateHz);
        }
    }

    /// <summary>Speaks <paramref name="text"/> and returns all of it, at <see cref="SampleRateHz"/>.</summary>
    public short[] Synthesize(string text) => string.IsNullOrWhiteSpace(text) ? Array.Empty<short>() : Generate(text);

    /// <summary>The first synthesis is slower than the rest; this pays for it before a call needs it.</summary>
    public Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        lock (_generateLock)
        {
            _warmUp ??= Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                Generate("Warm up.");
                _logger.LogDebug("Voice {Voice} warmed up in {Ms} ms.", VoiceName, sw.ElapsedMilliseconds);
            });
            return _warmUp.WaitAsync(cancellationToken);
        }
    }

    private short[] Generate(string text)
    {
        OfflineTtsGeneratedAudio audio;
        lock (_generateLock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SherpaSpeechSynthesizer));
            }
            // One native instance isn't safe for concurrent calls.
            audio = _tts.Generate(text, _options.Speed, _options.SpeakerId);
        }

        var samples = audio.Samples;
        var pcm = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            pcm[i] = (short)Math.Clamp(samples[i] * 32767f, short.MinValue, short.MaxValue);
        }
        return pcm;
    }

    /// <summary>Frees the voice, after any synthesis in progress.</summary>
    public void Dispose()
    {
        lock (_generateLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _tts.Dispose();
        }
    }
}
