//-----------------------------------------------------------------------------
// Filename: SherpaRecognizerModel.cs
//
// Description: A sherpa-onnx speech-to-text model, loaded once and shared by
// every call's SherpaSpeechRecognizer. The model family is worked out from
// the files: an encoder, decoder and joiner make a NeMo transducer (Parakeet
// TDT, the best open English model when this was written); an encoder and
// decoder make a Whisper export.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              SherpaSpeechRecognizer.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SherpaOnnx;

namespace SIPSorcery.RealtimeAgents.Sherpa;

/// <summary>Options for loading a <see cref="SherpaRecognizerModel"/>.</summary>
public sealed class SherpaRecognizerModelOptions
{
    /// <summary>The language, for a Whisper model. Default "en". Transducers are trained for one language.</summary>
    public string Language { get; init; } = "en";

    /// <summary>Threads for decoding. Default half the cores, from 1 to 4.</summary>
    public int Threads { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    /// <summary>
    /// The onnxruntime provider: "cpu" (the default), "directml" or "cuda" where
    /// the onnxruntime build has it. sherpa-onnx falls back to the CPU itself.
    /// </summary>
    public string Provider { get; init; } = "cpu";

    /// <summary>Logging; none if null. Recognisers made from the model log here too.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }
}

/// <summary>
/// A sherpa-onnx offline speech-to-text model. Load it once and give it to each
/// call's <see cref="SherpaSpeechRecognizer"/>; decoding is serialised on it.
/// </summary>
public sealed class SherpaRecognizerModel : IDisposable
{
    private readonly OfflineRecognizer _recognizer;
    private readonly object _decodeLock = new();
    private Task? _warmUp;
    private bool _disposed;

    private SherpaRecognizerModel(OfflineRecognizer recognizer, string name, string family, ILoggerFactory loggerFactory)
    {
        _recognizer = recognizer;
        Name = name;
        Family = family;
        LoggerFactory = loggerFactory;
    }

    /// <summary>The model, from its folder's name.</summary>
    public string Name { get; }

    /// <summary>"transducer" or "whisper".</summary>
    public string Family { get; }

    internal ILoggerFactory LoggerFactory { get; }

    /// <summary>
    /// Loads the model in <paramref name="modelDirectory"/>: an extracted
    /// sherpa-onnx ASR archive (https://github.com/k2-fsa/sherpa-onnx/releases/tag/asr-models)
    /// with its encoder, decoder, optional joiner and tokens. The int8 files are
    /// used when they're there: about four times smaller and faster on a CPU, for
    /// very little accuracy.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">The folder isn't there.</exception>
    /// <exception cref="FileNotFoundException">A file the model needs is missing.</exception>
    public static SherpaRecognizerModel Load(string modelDirectory, SherpaRecognizerModelOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(modelDirectory))
        {
            throw new ArgumentException("The model's folder is required.", nameof(modelDirectory));
        }
        if (!Directory.Exists(modelDirectory))
        {
            throw new DirectoryNotFoundException($"No speech-to-text model folder at {modelDirectory}.");
        }

        options ??= new SherpaRecognizerModelOptions();
        var loggerFactory = options.LoggerFactory ?? NullLoggerFactory.Instance;
        var logger = loggerFactory.CreateLogger<SherpaRecognizerModel>();

        string? Pick(string kind) =>
            Directory.EnumerateFiles(modelDirectory, $"*{kind}.int8.onnx").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault()
            ?? Directory.EnumerateFiles(modelDirectory, $"*{kind}.onnx").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault();

        var encoder = Pick("encoder") ?? throw new FileNotFoundException($"No encoder .onnx in {modelDirectory}.");
        var decoder = Pick("decoder") ?? throw new FileNotFoundException($"No decoder .onnx in {modelDirectory}.");
        var joiner = Pick("joiner");
        var tokens = Directory.EnumerateFiles(modelDirectory, "*tokens.txt").OrderBy(f => f, StringComparer.Ordinal).FirstOrDefault()
            ?? throw new FileNotFoundException($"No tokens.txt in {modelDirectory}.");

        var config = new OfflineRecognizerConfig();
        string family;
        if (joiner != null)
        {
            config.ModelConfig.Transducer.Encoder = encoder;
            config.ModelConfig.Transducer.Decoder = decoder;
            config.ModelConfig.Transducer.Joiner = joiner;
            config.ModelConfig.ModelType = "nemo_transducer";
            family = "transducer";
        }
        else
        {
            config.ModelConfig.Whisper.Encoder = encoder;
            config.ModelConfig.Whisper.Decoder = decoder;
            config.ModelConfig.Whisper.Language = options.Language;
            config.ModelConfig.Whisper.Task = "transcribe";
            family = "whisper";
        }
        config.ModelConfig.Tokens = tokens;
        config.ModelConfig.NumThreads = options.Threads;
        config.ModelConfig.Provider = options.Provider;

        var sw = Stopwatch.StartNew();
        var recognizer = new OfflineRecognizer(config);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(modelDirectory)));
        logger.LogInformation("Loaded the speech-to-text model {Model} ({Family}) in {Ms} ms.", name, family, sw.ElapsedMilliseconds);

        return new SherpaRecognizerModel(recognizer, name, family, loggerFactory);
    }

    /// <summary>Transcribes one utterance of 16 kHz mono PCM.</summary>
    public string Transcribe(ReadOnlySpan<short> pcm16k)
    {
        var samples = new float[pcm16k.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            samples[i] = pcm16k[i] / 32768f;
        }
        return Decode(samples);
    }

    /// <summary>The first decode sets up the model's buffers; this pays for it before a call needs it.</summary>
    public Task WarmUpAsync(CancellationToken cancellationToken = default)
    {
        lock (_decodeLock)
        {
            _warmUp ??= Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                Decode(new float[SegmentingSpeechRecognizer.SampleRateHz]);   // A second of silence.
                LoggerFactory.CreateLogger<SherpaRecognizerModel>().LogDebug("Speech-to-text model {Model} warmed up in {Ms} ms.", Name, sw.ElapsedMilliseconds);
            });
            return _warmUp.WaitAsync(cancellationToken);
        }
    }

    private string Decode(float[] samples)
    {
        lock (_decodeLock)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(SherpaRecognizerModel));
            }

            using var stream = _recognizer.CreateStream();
            stream.AcceptWaveform(SegmentingSpeechRecognizer.SampleRateHz, samples);
            _recognizer.Decode(stream);
            return stream.Result.Text;
        }
    }

    /// <summary>Frees the model, after any decode in progress. Recognisers still using it fail their next utterance.</summary>
    public void Dispose()
    {
        lock (_decodeLock)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _recognizer.Dispose();
        }
    }
}
