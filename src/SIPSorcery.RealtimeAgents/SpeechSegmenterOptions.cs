//-----------------------------------------------------------------------------
// Filename: SpeechSegmenterOptions.cs
//
// Description: Tuning for SegmentingSpeechRecognizer's voice-activity
// detection: how loud is speech, and how much silence ends an utterance.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created, from the WebRTCMaxHeadroom example's
//                              recogniser front-end.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;

namespace SIPSorcery.RealtimeAgents;

/// <summary>
/// How a <see cref="SegmentingSpeechRecognizer"/> cuts the caller's audio into
/// utterances. The defaults suit a browser or softphone microphone with its own
/// gain control and echo cancelling.
/// </summary>
public sealed class SpeechSegmenterOptions
{
    /// <summary>
    /// The loudness, as the RMS of 16-bit samples, above which a block of audio is
    /// speech. Default 350, about -40 dBFS. Raise it for a noisy line.
    /// </summary>
    public double SpeechThreshold { get; init; } = 350;

    /// <summary>
    /// The speech an utterance needs before it counts: shorter bursts (a click, a
    /// cough) neither interrupt the agent nor get transcribed. Default 200 ms.
    /// </summary>
    public TimeSpan MinimumSpeech { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>The silence that ends an utterance. Default 600 ms.</summary>
    public TimeSpan EndOfUtterance { get; init; } = TimeSpan.FromMilliseconds(600);

    /// <summary>The longest utterance; one this long is cut and transcribed. Default 15 s.</summary>
    public TimeSpan MaximumUtterance { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The audio kept from before the first loud block, so a soft start to the
    /// first word isn't clipped. Default 300 ms.
    /// </summary>
    public TimeSpan PreRoll { get; init; } = TimeSpan.FromMilliseconds(300);
}
