//-----------------------------------------------------------------------------
// Filename: Resampler.cs
//
// Description: Converts a stream of 16-bit PCM from one sample rate to another,
// a block at a time: the call's rate (8, 16 or 48 kHz) to OpenAI's 24 kHz and back.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 17 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

namespace OpenAIRealtimePlugin;

/// <summary>
/// A windowed-sinc resampler for a stream. It keeps the last few input samples between blocks,
/// so audio arriving 20 ms at a time joins up without clicks, and it filters below the lower
/// rate's Nyquist, so going down (OpenAI's 24 kHz to a G.711 call's 8 kHz) doesn't fold the
/// voice's highs back into the band as hiss. It holds back a millisecond or so of audio, which
/// the next block pushes out.
/// </summary>
public sealed class Resampler
{
    /// <summary>Zero crossings of the sinc each side of a sample: the filter's sharpness.</summary>
    private const int ZeroCrossings = 8;
    /// <summary>The passband's edge, as a fraction of the lower rate's Nyquist.</summary>
    private const double Passband = 0.9;

    private readonly int _up, _down;      // out = in * _up / _down, in lowest terms
    private readonly int _half;           // taps each side of the output's position, in input samples
    private readonly float[][] _phases;   // [output phase][tap]: _up phases of 2 * _half taps
    private float[] _buffer = new float[1024];
    private int _count;                   // samples in _buffer
    private long _bufferStart;            // the absolute input index of _buffer[0]
    private long _nextOut;                // the absolute index of the next output sample

    public Resampler(int fromRate, int toRate)
    {
        if (fromRate <= 0 || toRate <= 0) throw new ArgumentOutOfRangeException(nameof(fromRate), "Rates must be positive.");
        FromRate = fromRate;
        ToRate = toRate;
        int gcd = Gcd(fromRate, toRate);
        _up = toRate / gcd;
        _down = fromRate / gcd;

        // The cut-off, as a fraction of the input's Nyquist: the input's own band going up,
        // the output's going down. A lower cut-off needs a longer filter for the same sharpness.
        double cutoff = Passband * Math.Min(1.0, (double)_up / _down);
        _half = (int)Math.Ceiling(ZeroCrossings / cutoff);
        _phases = new float[_up][];
        for (int p = 0; p < _up; p++)
        {
            // Phase p is an output sample p/_up of the way past an input sample.
            double frac = (double)p / _up;
            var taps = new double[2 * _half];
            double sum = 0;
            for (int k = -_half + 1; k <= _half; k++)
            {
                double t = k - frac;   // from the output's position to input sample k, in input samples
                double x = t / _half;
                double window = Math.Abs(x) >= 1 ? 0 : 0.42 + 0.5 * Math.Cos(Math.PI * x) + 0.08 * Math.Cos(2 * Math.PI * x);
                double v = cutoff * Sinc(cutoff * t) * window;
                taps[k + _half - 1] = v;
                sum += v;
            }
            // Unity gain at DC in every phase, so no phase is a touch louder than the next.
            _phases[p] = taps.Select(v => (float)(v / sum)).ToArray();
        }
    }

    public int FromRate { get; }
    public int ToRate { get; }

    /// <summary>Resamples the next block of the stream. The output may be a few samples shorter or longer than the exact ratio: what's held back comes out with the next block.</summary>
    public short[] Process(ReadOnlySpan<short> input)
    {
        if (FromRate == ToRate) return input.ToArray();

        if (_count + input.Length > _buffer.Length) Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _count + input.Length));
        for (int i = 0; i < input.Length; i++) _buffer[_count + i] = input[i];
        _count += input.Length;

        var output = new List<short>(input.Length * _up / _down + 2);
        long available = _bufferStart + _count;
        while (true)
        {
            // Output n sits at input position n * _down / _up: sample `at`, plus phase/_up.
            long pos = _nextOut * _down;
            long at = pos / _up;
            int phase = (int)(pos % _up);
            if (at + _half >= available) break;   // needs input not here yet
            var taps = _phases[phase];
            long first = at - _half + 1;           // the first input sample the taps cover
            float acc = 0;
            for (int k = 0; k < taps.Length; k++)
            {
                long j = first + k;
                if (j >= _bufferStart) acc += taps[k] * _buffer[j - _bufferStart];   // before the stream began: silence
            }
            output.Add((short)Math.Clamp(MathF.Round(acc), short.MinValue, short.MaxValue));
            _nextOut++;
        }

        // Keep only the input the next output still needs.
        long keepFrom = Math.Max(_bufferStart, _nextOut * _down / _up - _half + 1);
        int drop = (int)(keepFrom - _bufferStart);
        if (drop > 0)
        {
            Array.Copy(_buffer, drop, _buffer, 0, _count - drop);
            _count -= drop;
            _bufferStart = keepFrom;
        }
        return output.ToArray();
    }

    // sin(πx)/(πx), and its limit, 1, at and very near zero (where the division loses precision).
    private static double Sinc(double x) => Math.Abs(x) < 1e-9 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
