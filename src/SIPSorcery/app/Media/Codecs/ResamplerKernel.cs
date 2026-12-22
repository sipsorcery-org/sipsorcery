//-----------------------------------------------------------------------------
// Filename: ResamplerKernel.cs
//
// Description: The windowed-sinc low-pass filter that PcmResampler and
// PcmStreamResampler share, worked out once for each pair of sample rates.
//
// History:
// 20 Dec 2026  Tiz             Created, from the filter of RealtimeAgents' StreamingResampler.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;

namespace SIPSorcery.Media
{
    /// <summary>
    /// A windowed-sinc low-pass filter from one sample rate to another. Output sample n is at
    /// input position n * <see cref="M"/> / <see cref="L"/>, and is the sum of the
    /// 2 * <see cref="Taps"/> input samples around it, each weighted by the filter at its
    /// distance. The filter cuts at the lower of the two Nyquist frequencies, so audio taken
    /// down to a lower rate doesn't fold back as hiss.
    /// </summary>
    internal sealed class ResamplerKernel
    {
        /// <summary>Zero crossings of the sinc on each side of the centre tap.</summary>
        private const int ZERO_CROSSINGS = 12;

        /// <summary>The pass band, as a fraction of the lower of the two Nyquist frequencies.</summary>
        private const double PASS_BAND = 0.92;

        /// <summary>The most coefficients kept for one pair of rates, 1 MB.</summary>
        private const int MAX_TABLE_LENGTH = 1 << 18;

        private static readonly ConcurrentDictionary<long, ResamplerKernel> _kernels = new ConcurrentDictionary<long, ResamplerKernel>();

        private readonly double _cutoff;
        private readonly double _halfWidth;

        /// <summary>The coefficients of each of the L phases, one after the other, or null when there are too many.</summary>
        private readonly float[] _phases;

        /// <summary>Input samples on each side of an output sample.</summary>
        public readonly int Taps;

        /// <summary>Output samples in a cycle of the two rates.</summary>
        public readonly int L;

        /// <summary>Input samples in a cycle of the two rates.</summary>
        public readonly int M;

        // An output sample is M / L input samples after the one before: _step whole ones, and
        // _remainder / L of one.
        private readonly int _step;
        private readonly int _remainder;

        /// <summary>
        /// The filter from <paramref name="inputRate"/> to <paramref name="outputRate"/>. A
        /// filter doesn't change, so all the streams with the same rates share one.
        /// </summary>
        public static ResamplerKernel Get(int inputRate, int outputRate)
        {
            return _kernels.GetOrAdd(((long)inputRate << 32) | (uint)outputRate, key => new ResamplerKernel((int)(key >> 32), (int)key));
        }

        private ResamplerKernel(int inputRate, int outputRate)
        {
            int divisor = GreatestCommonDivisor(inputRate, outputRate);
            L = outputRate / divisor;
            M = inputRate / divisor;
            _step = M / L;
            _remainder = M % L;

            _cutoff = Math.Min(1.0, (double)outputRate / inputRate) * PASS_BAND;
            _halfWidth = ZERO_CROSSINGS / _cutoff;
            Taps = (int)Math.Ceiling(_halfWidth);

            if ((long)L * 2 * Taps <= MAX_TABLE_LENGTH)
            {
                _phases = new float[L * 2 * Taps];
                for (int phase = 0; phase < L; phase++)
                {
                    Coefficients(phase, _phases.AsSpan(phase * 2 * Taps, 2 * Taps));
                }
            }
        }

        /// <summary>
        /// The output sample at input position <paramref name="centre"/> + <paramref name="phase"/> / L,
        /// from the 2 * Taps samples of <paramref name="input"/> that start at centre - Taps + 1.
        /// </summary>
        /// <param name="scratch">2 * Taps floats, for when the coefficients aren't kept.</param>
        public float Apply(ReadOnlySpan<float> input, int centre, int phase, Span<float> scratch)
        {
            ReadOnlySpan<float> coefficients;
            if (_phases != null)
            {
                coefficients = _phases.AsSpan(phase * 2 * Taps, 2 * Taps);
            }
            else
            {
                scratch = scratch.Slice(0, 2 * Taps);
                Coefficients(phase, scratch);
                coefficients = scratch;
            }

            return Dot(input.Slice(centre - Taps + 1, 2 * Taps), coefficients);
        }

        /// <summary>
        /// The weights of the 2 * Taps input samples around position phase / L: the j-th sample
        /// is Taps - 1 - j + phase / L before it.
        /// </summary>
        private void Coefficients(int phase, Span<float> coefficients)
        {
            double fraction = (double)phase / L;
            for (int j = 0; j < coefficients.Length; j++)
            {
                coefficients[j] = (float)Filter(Math.Abs(Taps - 1 - j + fraction));
            }
        }

        /// <summary>h(x) = cutoff * sinc(cutoff * x) * blackman(x / halfWidth), x in input samples.</summary>
        private double Filter(double x)
        {
            if (x >= _halfWidth)
            {
                return 0;
            }

            double arg = Math.PI * _cutoff * x;
            double sinc = x == 0 ? 1.0 : Math.Sin(arg) / arg;
            double phase = Math.PI * x / _halfWidth;
            double window = 0.42 + 0.5 * Math.Cos(phase) + 0.08 * Math.Cos(2 * phase);
            return _cutoff * sinc * window;
        }

        /// <summary>Moves on to the next output sample, at input sample centre plus phase / L.</summary>
        public void Advance(ref int centre, ref int phase)
        {
            centre += _step;
            phase += _remainder;
            if (phase >= L)
            {
                phase -= L;
                centre++;
            }
        }

        /// <summary>Converts samples to floats, whole vectors at a time where it can.</summary>
        public static void ToFloats(ReadOnlySpan<short> samples, Span<float> floats)
        {
            floats = floats.Slice(0, samples.Length);
            int i = 0;
#if NET8_0_OR_GREATER
            if (Vector.IsHardwareAccelerated)
            {
                ref short from = ref MemoryMarshal.GetReference(samples);
                ref float to = ref MemoryMarshal.GetReference(floats);
                for (; i + Vector<short>.Count <= samples.Length; i += Vector<short>.Count)
                {
                    Vector.Widen(Vector.LoadUnsafe(ref from, (nuint)i), out Vector<int> low, out Vector<int> high);
                    Vector.ConvertToSingle(low).StoreUnsafe(ref to, (nuint)i);
                    Vector.ConvertToSingle(high).StoreUnsafe(ref to, (nuint)(i + Vector<int>.Count));
                }
            }
#endif
            for (; i < samples.Length; i++)
            {
                floats[i] = samples[i];
            }
        }

        /// <summary>
        /// The sum of the products of two spans of the same length. Four sums run side by side: one
        /// alone would wait for each addition to finish before the next could start.
        /// </summary>
        internal static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
        {
            int i = 0;
            float sum = 0;

            if (Vector.IsHardwareAccelerated && a.Length >= Vector<float>.Count)
            {
                var va = MemoryMarshal.Cast<float, Vector<float>>(a);
                var vb = MemoryMarshal.Cast<float, Vector<float>>(b.Slice(0, a.Length));
                Vector<float> s0 = Vector<float>.Zero, s1 = Vector<float>.Zero, s2 = Vector<float>.Zero, s3 = Vector<float>.Zero;
                int v = 0;
                for (; v + 4 <= va.Length; v += 4)
                {
                    s0 = MultiplyAdd(va[v], vb[v], s0);
                    s1 = MultiplyAdd(va[v + 1], vb[v + 1], s1);
                    s2 = MultiplyAdd(va[v + 2], vb[v + 2], s2);
                    s3 = MultiplyAdd(va[v + 3], vb[v + 3], s3);
                }
                for (; v < va.Length; v++)
                {
                    s0 = MultiplyAdd(va[v], vb[v], s0);
                }
                sum = Vector.Dot((s0 + s1) + (s2 + s3), Vector<float>.One);
                i = va.Length * Vector<float>.Count;
            }

            for (; i < a.Length; i++)
            {
                sum += a[i] * b[i];
            }

            return sum;
        }

        /// <summary>a * b + c, in one instruction where the processor has one.</summary>
        private static Vector<float> MultiplyAdd(Vector<float> a, Vector<float> b, Vector<float> c)
        {
#if NET9_0_OR_GREATER
            return Vector.MultiplyAddEstimate(a, b, c);
#else
            return a * b + c;
#endif
        }

        private static int GreatestCommonDivisor(int a, int b)
        {
            while (b != 0)
            {
                (a, b) = (b, a % b);
            }
            return a;
        }

        /// <summary>Rounds and limits a filtered sample to 16 bits.</summary>
        public static short ToSample(float value)
        {
            double rounded = Math.Round(value);
            return rounded > short.MaxValue ? short.MaxValue : rounded < short.MinValue ? short.MinValue : (short)rounded;
        }
    }
}
