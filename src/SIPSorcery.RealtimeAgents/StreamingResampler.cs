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
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;

namespace SIPSorcery.RealtimeAgents;

/// <summary>
/// A streaming windowed-sinc resampler for 16-bit mono PCM. Not thread-safe:
/// one instance per stream. Engines use it to take a call's audio at whatever
/// rate it was negotiated at (8 kHz G.711, 48 kHz Opus) to their model's rate.
/// </summary>
public sealed class StreamingResampler
{
    /// <summary>Zero crossings of the sinc on each side of the centre tap.</summary>
    private const int ZeroCrossings = 12;

    /// <summary>Kernel table entries per input sample (linear interpolation between them).</summary>
    private const int TableResolution = 128;

    /// <summary>The pass band, as a fraction of the lower of the two Nyquist frequencies.</summary>
    private const double PassBand = 0.92;

    private readonly float[]? _kernel;
    private readonly double _halfWidth;
    private readonly int _taps;
    private readonly double _step;

    private float[] _buffer = new float[2048];
    private int _count;
    private double _position;

    /// <summary>A resampler from <paramref name="inputRateHz"/> to <paramref name="outputRateHz"/>. Equal rates pass audio straight through.</summary>
    public StreamingResampler(int inputRateHz, int outputRateHz)
    {
        if (inputRateHz <= 0) { throw new ArgumentOutOfRangeException(nameof(inputRateHz)); }
        if (outputRateHz <= 0) { throw new ArgumentOutOfRangeException(nameof(outputRateHz)); }

        InputRateHz = inputRateHz;
        OutputRateHz = outputRateHz;

        if (inputRateHz == outputRateHz)
        {
            return;
        }

        double cutoff = Math.Min(1.0, (double)outputRateHz / inputRateHz) * PassBand;
        _halfWidth = ZeroCrossings / cutoff;
        _taps = (int)Math.Ceiling(_halfWidth);
        _step = (double)inputRateHz / outputRateHz;

        // h(x) = cutoff * sinc(cutoff * x) * blackman(x / halfWidth), x in input samples.
        _kernel = new float[(int)Math.Ceiling(_halfWidth * TableResolution) + 2];
        for (int i = 0; i < _kernel.Length; i++)
        {
            double x = (double)i / TableResolution;
            if (x >= _halfWidth)
            {
                break;
            }
            double arg = Math.PI * cutoff * x;
            double sinc = x == 0 ? 1.0 : Math.Sin(arg) / arg;
            double phase = Math.PI * x / _halfWidth;
            double window = 0.42 + 0.5 * Math.Cos(phase) + 0.08 * Math.Cos(2 * phase);
            _kernel[i] = (float)(cutoff * sinc * window);
        }

        // Prime with silence so the first output sample lines up with the first input sample.
        _count = _taps;
        _position = _taps;
    }

    /// <summary>The rate of the audio given to <see cref="Process"/>.</summary>
    public int InputRateHz { get; }

    /// <summary>The rate of the audio it returns.</summary>
    public int OutputRateHz { get; }

    /// <summary>Resamples a block. Output lags input by a few samples until <see cref="Flush"/>.</summary>
    public short[] Process(ReadOnlySpan<short> input)
    {
        if (_kernel == null)
        {
            return input.ToArray();
        }

        EnsureCapacity(_count + input.Length);
        for (int i = 0; i < input.Length; i++)
        {
            _buffer[_count + i] = input[i];
        }
        _count += input.Length;

        return Drain();
    }

    /// <summary>Pushes out the tail held back for the filter. The stream is over after this.</summary>
    public short[] Flush()
    {
        if (_kernel == null)
        {
            return Array.Empty<short>();
        }

        EnsureCapacity(_count + _taps + 1);
        Array.Clear(_buffer, _count, _taps + 1);
        _count += _taps + 1;
        return Drain();
    }

    private short[] Drain()
    {
        var output = new List<short>((int)((_count - _position) / _step) + 1);

        while (_position + _taps < _count)
        {
            int centre = (int)_position;
            double acc = 0;

            for (int k = centre - _taps + 1; k <= centre + _taps; k++)
            {
                double distance = Math.Abs(_position - k);
                if (distance >= _halfWidth)
                {
                    continue;
                }
                double t = distance * TableResolution;
                int i0 = (int)t;
                double h = _kernel![i0] + (_kernel[i0 + 1] - _kernel[i0]) * (t - i0);
                acc += _buffer[k] * h;
            }

            output.Add((short)Math.Clamp(Math.Round(acc), short.MinValue, short.MaxValue));
            _position += _step;
        }

        // Drop the input no future output sample can reach.
        int discard = (int)_position - _taps;
        if (discard > 0)
        {
            Array.Copy(_buffer, discard, _buffer, 0, _count - discard);
            _count -= discard;
            _position -= discard;
        }

        return output.ToArray();
    }

    private void EnsureCapacity(int needed)
    {
        if (needed > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(needed, _buffer.Length * 2));
        }
    }
}
