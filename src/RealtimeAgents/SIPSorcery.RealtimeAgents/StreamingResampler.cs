//-----------------------------------------------------------------------------
// Filename: StreamingResampler.cs
//
// Description: Converts a stream of 16-bit mono PCM from one sample rate to
// another, block by block, with a windowed-sinc low-pass filter. The filter
// matters: a 16 kHz synthesiser going out on an 8 kHz G.711 call has energy
// above 4 kHz (sibilants) that plain linear interpolation folds back down as
// hiss. State carries across blocks, so chunked audio has no seams.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
// 30 Nov 2026  Aaron Clauson   Made public, for the engine packages.
// 20 Dec 2026  Tiz             The filter moved to SIPSorcery's PcmStreamResampler, which this uses.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using SIPSorcery.Media;

namespace SIPSorcery.RealtimeAgents;

/// <summary>
/// A streaming windowed-sinc resampler for 16-bit mono PCM. Not thread-safe:
/// one instance per stream. Engines use it to take a call's audio at whatever
/// rate it was negotiated at (8 kHz G.711, 48 kHz Opus) to their model's rate.
/// It is SIPSorcery's <see cref="PcmStreamResampler"/>.
/// </summary>
public sealed class StreamingResampler
{
    private readonly PcmStreamResampler _resampler;

    /// <summary>A resampler from <paramref name="inputRateHz"/> to <paramref name="outputRateHz"/>. Equal rates pass audio straight through.</summary>
    public StreamingResampler(int inputRateHz, int outputRateHz)
    {
        _resampler = new PcmStreamResampler(inputRateHz, outputRateHz);
    }

    /// <summary>The rate of the audio given to <see cref="Process"/>.</summary>
    public int InputRateHz => _resampler.InputRateHz;

    /// <summary>The rate of the audio it returns.</summary>
    public int OutputRateHz => _resampler.OutputRateHz;

    /// <summary>Resamples a block. Output lags input by a few samples until <see cref="Flush"/>.</summary>
    public short[] Process(ReadOnlySpan<short> input) => _resampler.Process(input);

    /// <summary>Pushes out the tail held back for the filter. The stream is over after this.</summary>
    public short[] Flush() => _resampler.Flush();
}
