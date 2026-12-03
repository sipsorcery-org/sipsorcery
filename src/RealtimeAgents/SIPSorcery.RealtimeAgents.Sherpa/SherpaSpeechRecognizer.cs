//-----------------------------------------------------------------------------
// Filename: SherpaSpeechRecognizer.cs
//
// Description: One call's speech-to-text with a shared sherpa-onnx model. The
// base class does the listening (resampling, voice activity, speech onset);
// each utterance is decoded by the model.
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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.RealtimeAgents.Sherpa;

/// <summary>
/// A call's speech recogniser on a shared <see cref="SherpaRecognizerModel"/>.
/// It's per call, and the session disposes it; the model stays loaded.
/// </summary>
public sealed class SherpaSpeechRecognizer : SegmentingSpeechRecognizer, IWarmable
{
    private readonly SherpaRecognizerModel _model;

    /// <summary>A recogniser for one call, listening with <paramref name="segmenter"/> (the defaults if null).</summary>
    public SherpaSpeechRecognizer(SherpaRecognizerModel model, SpeechSegmenterOptions? segmenter = null)
        : base(segmenter, (model ?? throw new ArgumentNullException(nameof(model))).LoggerFactory.CreateLogger<SherpaSpeechRecognizer>())
    {
        _model = model;
    }

    /// <inheritdoc/>
    public Task WarmUpAsync(CancellationToken cancellationToken = default) => _model.WarmUpAsync(cancellationToken);

    /// <inheritdoc/>
    protected override Task<string> TranscribeAsync(ReadOnlyMemory<short> pcm16k, CancellationToken cancellationToken) =>
        Task.Run(() => _model.Transcribe(pcm16k.Span), cancellationToken);
}
