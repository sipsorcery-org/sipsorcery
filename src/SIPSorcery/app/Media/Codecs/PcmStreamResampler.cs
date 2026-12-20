//-----------------------------------------------------------------------------
// Filename: PcmStreamResampler.cs
//
// Description: Converts a stream of 16-bit mono PCM from one sample rate to
// another, block by block, with a windowed-sinc low-pass filter. State carries
// across blocks, so chunked audio has no seams.
//
// History:
// 29 Nov 2026  Aaron Clauson   Created, as StreamingResampler in SIPSorcery.RealtimeAgents.
// 20 Dec 2026  Tiz             Moved here, so that the library's own audio can use it, with
//                              the filter worked out once for each pair of rates.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;

namespace SIPSorcery.Media
{
    /// <summary>
    /// A streaming windowed-sinc resampler for 16-bit mono PCM. Not thread-safe: one instance
    /// per stream. The filter matters when the rate goes down: a 24 kHz synthesiser going out on
    /// an 8 kHz G711 call has energy above 4 kHz (sibilants) that taking every third sample
    /// folds back down as hiss.
    /// </summary>
    public sealed class PcmStreamResampler
    {
        private readonly ResamplerKernel _kernel;
        private readonly float[] _scratch;

        private float[] _buffer;
        private int _count;

        /// <summary>Where the next output sample is: _buffer[_centre] plus _phase / L of a sample.</summary>
        private int _centre;
        private int _phase;

        /// <summary>A resampler from <paramref name="inputRateHz"/> to <paramref name="outputRateHz"/>. Equal rates pass audio straight through.</summary>
        /// <param name="keepBlockLength">
        /// False: the output starts in line with the input, and lags it by the filter's half length
        /// until <see cref="Flush"/>, so the first blocks come out shorter. True: each block comes
        /// out as long as it went in, whenever the two rates allow it (20 ms from 24 to 8 kHz, 8
        /// to 48 kHz or 44.1 to 8 kHz), and the whole output is that half length late: about 1.6 ms
        /// from 24 to 8 kHz. What a sender of fixed frames needs, as some codecs, like Opus, take
        /// only certain frame lengths.
        /// </param>
        public PcmStreamResampler(int inputRateHz, int outputRateHz, bool keepBlockLength = false)
        {
            if (inputRateHz <= 0) { throw new ArgumentOutOfRangeException(nameof(inputRateHz)); }
            if (outputRateHz <= 0) { throw new ArgumentOutOfRangeException(nameof(outputRateHz)); }

            InputRateHz = inputRateHz;
            OutputRateHz = outputRateHz;

            if (inputRateHz == outputRateHz)
            {
                return;
            }

            _kernel = ResamplerKernel.Get(inputRateHz, outputRateHz);
            _scratch = new float[2 * _kernel.Taps];
            _buffer = new float[Math.Max(2048, 4 * _kernel.Taps)];

            // Silence before the start. The first output sample is Taps samples into the buffer, so
            // after Taps samples of silence it lines up with the first input sample, and after twice
            // as many it is Taps samples early, and needs no input from after it.
            _count = keepBlockLength ? 2 * _kernel.Taps : _kernel.Taps;
            _centre = _kernel.Taps;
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

            EnsureCapacity(_count + _kernel.Taps + 1);
            Array.Clear(_buffer, _count, _kernel.Taps + 1);
            _count += _kernel.Taps + 1;
            return Drain();
        }

        private short[] Drain()
        {
            int taps = _kernel.Taps;

            // An output sample needs the input up to Taps samples after it.
            int length = 0;
            for (int centre = _centre, phase = _phase; centre + taps < _count; length++)
            {
                Advance(ref centre, ref phase);
            }

            var output = new short[length];
            for (int i = 0; i < output.Length; i++)
            {
                output[i] = ResamplerKernel.ToSample(_kernel.Apply(_buffer, _centre, _phase, _scratch));
                Advance(ref _centre, ref _phase);
            }

            // Drop the input no future output sample can reach.
            int discard = _centre - taps;
            if (discard > 0)
            {
                Array.Copy(_buffer, discard, _buffer, 0, _count - discard);
                _count -= discard;
                _centre -= discard;
            }

            return output;
        }

        private void Advance(ref int centre, ref int phase)
        {
            phase += _kernel.M;
            centre += phase / _kernel.L;
            phase %= _kernel.L;
        }

        private void EnsureCapacity(int needed)
        {
            if (needed > _buffer.Length)
            {
                Array.Resize(ref _buffer, Math.Max(needed, _buffer.Length * 2));
            }
        }
    }
}
