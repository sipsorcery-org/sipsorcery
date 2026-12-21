//-----------------------------------------------------------------------------
// Filename: PcmLossConcealer.cs
//
// Description: Makes up the audio of lost packets from the audio received before
// them, for codecs that don't do it themselves (G.711, G.722, L16), with the
// method of ITU-T G.711 Appendix I.
//
// History:
// 20 Dec 2026  Tiz             Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;

namespace SIPSorcery.Media
{
    /// <summary>
    /// Fills the gap a lost packet leaves in decoded audio, so that it is heard as a short
    /// stretch of the same voice rather than a click and a hole. Give it every piece of received
    /// audio with <see cref="Process"/> and ask it for the audio of each lost one with
    /// <see cref="Conceal"/>, in the order they are to be heard.
    /// </summary>
    /// <remarks>
    /// <para>The method is ITU-T G.711 Appendix I's, for any sample rate: the last pitch period
    /// of the voice is repeated, joined up with a quarter period crossfade; 10 ms into the loss
    /// it repeats the last two periods and 20 ms in the last three, so it doesn't buzz. It fades
    /// by a fifth every 10 ms after the first 10 ms, to silence at 60 ms. When audio comes in
    /// again it crossfades into it from the repetition, over a quarter period plus 4 ms for every
    /// 10 ms lost, up to 10 ms.</para>
    /// <para>How long the made up audio lasts can be changed. Appendix I's is the best for a
    /// listener. A speech recogniser does better with less of it: made up speech in a long loss
    /// is heard as words that weren't said. Measured with Whisper on Italian and English speech
    /// through G.711, fading at once to nothing over 30 ms gave about a quarter fewer word errors
    /// than Appendix I's 60 ms over random and bursty losses, and a fifth fewer than silence.</para>
    /// <para>Unlike Appendix I, it adds no delay: received audio comes out as it goes in. Appendix
    /// I holds back 3.75 ms to blend the end of it into the repetition; here the repetition starts
    /// one pitch period back, where the voice goes on from, which measured the same (PESQ within
    /// 0.02, the same word errors). One instance per stream; not thread-safe. Allocates nothing
    /// after it's made.</para>
    /// </remarks>
    public sealed class PcmLossConcealer
    {
        /// <summary>The most pitch periods repeated.</summary>
        private const int MaxPeriods = 3;

        /// <summary>
        /// Appendix I's floor for the power of a pitch candidate. The coarse search always has 80
        /// terms; the fine one has 160 at 8 kHz, and the floor grows with the rate from there.
        /// </summary>
        private const float MinimumPower = 250;

        private readonly int _frame;             // 10 ms.
        private readonly int _pitchMin;          // 5 ms, 200 Hz.
        private readonly int _pitchMax;          // 15 ms, 66 Hz.
        private readonly int _correlationLength; // 20 ms.
        private readonly int _mergeStep;         // 4 ms.
        private readonly int _decimation;        // To about 4 kHz, for the coarse pitch search.
        private readonly int _quarterMax;        // The longest quarter period.
        private readonly float _fineMinimumPower;
        private readonly int _hold;              // Made up audio is at full level this long, 10 ms;
        private readonly int _fade;              // then fades to nothing over this, 50 ms.

        private readonly float[] _history;       // The newest audio.
        private readonly float[] _repeated;      // The history when the loss began, its end repeated.
        private readonly float[] _lastQuarter;   // The last quarter period before the loss, as it was.
        private readonly float[] _fadingOut;     // The shorter repetition, faded out as a longer one starts.
        private readonly float[] _decimated;     // Scratch for the coarse pitch search.

        private int _lost;                       // Samples made up since the loss began; 0 if there is none.
        private int _pitch;
        private int _quarter;                    // A quarter of the pitch period.
        private int _periods;                    // How many periods are repeated: 1, 2, then 3.
        private int _offset;                     // Where the repetition is, within those periods.
        private int _fadeOutAt = -1;             // Where the crossfade from the shorter repetition is.
        private int _merge;                      // Where the crossfade into received audio is.
        private int _mergeLength;
        private float _mergeGain;

        /// <summary>Makes a concealer for audio at the given rate.</summary>
        /// <param name="sampleRate">The rate of the decoded audio, at least 8000.</param>
        /// <param name="fullMilliseconds">How long the made up audio is at full level: 10 ms in Appendix I.</param>
        /// <param name="fadeMilliseconds">How long it then takes to fade to nothing: 50 ms in Appendix I.
        /// For a speech recogniser, 0 and 30 do better.</param>
        public PcmLossConcealer(int sampleRate, int fullMilliseconds = 10, int fadeMilliseconds = 50)
        {
            if (sampleRate < 8000)
            {
                throw new ArgumentOutOfRangeException(nameof(sampleRate), "The sample rate must be at least 8000.");
            }
            if (fullMilliseconds < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(fullMilliseconds), "The time at full level can't be negative.");
            }
            if (fadeMilliseconds < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(fadeMilliseconds), "The fade must last at least 1 ms.");
            }

            SampleRate = sampleRate;
            _decimation = Math.Max(1, (int)Math.Round(sampleRate / 4000.0));
            _frame = Samples(10);
            _mergeStep = Samples(4);
            _hold = Samples(fullMilliseconds);
            _fade = Math.Max(1, Samples(fadeMilliseconds));
            // The pitch search steps by the decimation, so these are whole multiples of it.
            _pitchMin = Decimated(5) * _decimation;
            _pitchMax = Decimated(15) * _decimation;
            _correlationLength = Decimated(20) * _decimation;
            _quarterMax = _pitchMax / 4;
            _fineMinimumPower = MinimumPower * sampleRate / 8000;

            // Room for the periods repeated and the quarter period blended in before them.
            _history = new float[MaxPeriods * _pitchMax + _quarterMax];
            _repeated = new float[_history.Length];
            _lastQuarter = new float[_quarterMax];
            _fadingOut = new float[_quarterMax];
            _decimated = new float[(_correlationLength + _pitchMax) / _decimation];
        }

        /// <summary>The rate of the audio, in samples a second.</summary>
        public int SampleRate { get; }

        /// <summary>The samples made up so far.</summary>
        public long ConcealedSamples { get; private set; }

        /// <summary>The losses concealed so far, each counted once however long it was.</summary>
        public long ConcealmentEvents { get; private set; }

        /// <summary>How many samples into a loss the made up audio has faded to nothing.</summary>
        internal int AudibleSamples => _hold + _fade;

        /// <summary>
        /// Takes received audio and gives it out. After a loss it crossfades from the made up audio
        /// into it.
        /// </summary>
        /// <param name="input">The decoded audio of a received packet.</param>
        /// <param name="output">Where to put as many samples as the input has.</param>
        public void Process(ReadOnlySpan<short> input, Span<short> output)
        {
            CheckLength(input.Length, output.Length);

            if (_lost > 0)
            {
                StartMerge();
            }

            for (int done = 0; done < input.Length;)
            {
                int count = Math.Min(input.Length - done, _history.Length);
                var fresh = Append(count);
                for (int i = 0; i < count; i++)
                {
                    float sample = input[done + i];
                    if (_merge < _mergeLength)
                    {
                        float weight = (_merge + 1f) / _mergeLength;
                        sample = (1 - weight) * _mergeGain * NextRepeated() + weight * sample;
                        _merge++;
                    }
                    fresh[i] = sample;
                }
                Emit(count, output.Slice(done, count));
                done += count;
            }
        }

        /// <summary>
        /// Gives out audio for a lost stretch of the stream, made up from what came before it.
        /// Call it once for each lost packet, or once for several, in their place in the stream.
        /// </summary>
        /// <param name="output">Where to put the audio, as many samples as were lost.</param>
        public void Conceal(Span<short> output)
        {
            if (output.IsEmpty)
            {
                return;
            }

            if (_lost == 0)
            {
                StartConcealing();
            }
            _merge = _mergeLength = 0;

            for (int done = 0; done < output.Length;)
            {
                int count = Math.Min(output.Length - done, _history.Length);
                var fresh = Append(count);
                for (int i = 0; i < count; i++)
                {
                    fresh[i] = NextConcealed();
                }
                Emit(count, output.Slice(done, count));
                done += count;
            }
            ConcealedSamples += output.Length;
        }

        /// <summary>Forgets the audio so far, as at the start of a new stream.</summary>
        public void Reset()
        {
            Array.Clear(_history, 0, _history.Length);
            _lost = 0;
            _merge = _mergeLength = 0;
            _fadeOutAt = -1;
        }

        private int Samples(int milliseconds) => (int)Math.Round(milliseconds * SampleRate / 1000.0);

        private int Decimated(int milliseconds) => (int)Math.Round(milliseconds * SampleRate / 1000.0 / _decimation);

        private static void CheckLength(int input, int output)
        {
            if (output < input)
            {
                throw new ArgumentException("The output must have room for as many samples as the input.", nameof(output));
            }
        }

        // Moves the history along by count samples and gives the room at its end for the new ones.
        private Span<float> Append(int count)
        {
            _history.AsSpan(count).CopyTo(_history);
            return _history.AsSpan(_history.Length - count, count);
        }

        // Gives out the newest count samples.
        private void Emit(int count, Span<short> output)
        {
            var due = _history.AsSpan(_history.Length - count, count);
            for (int i = 0; i < count; i++)
            {
                output[i] = ResamplerKernel.ToSample(due[i]);
            }
        }

        private void StartConcealing()
        {
            ConcealmentEvents++;
            _history.CopyTo(_repeated, 0);
            _pitch = FindPitch();
            _quarter = _pitch / 4;
            _periods = 1;
            _offset = 0;
            _fadeOutAt = -1;
            _repeated.AsSpan(_repeated.Length - _quarter).CopyTo(_lastQuarter);

            // The repetition starts one period back, where the voice goes on from. Going round from its
            // end back to its start, the last quarter period is blended into the one before the start.
            BlendEndInto(_repeated.Length - _pitch);
        }

        // A longer stretch is repeated from now on: the shorter one fades out over a quarter period.
        private void AddPeriod()
        {
            int offset = _offset;
            for (int i = 0; i < _quarter; i++)
            {
                _fadingOut[i] = NextRepeated();
            }
            _offset = offset;
            while (_offset > _pitch)
            {
                _offset -= _pitch;
            }

            _periods++;
            BlendEndInto(_repeated.Length - _periods * _pitch);
            _fadeOutAt = 0;
        }

        // Crossfades the last quarter period before the loss into the quarter period just before
        // start, at the end of the repeated audio, so that going round from the end back to start
        // is smooth.
        private void BlendEndInto(int start)
        {
            int end = _repeated.Length - _quarter;
            int before = start - _quarter;
            for (int i = 0; i < _quarter; i++)
            {
                float weight = (i + 1f) / _quarter;
                _repeated[end + i] = (1 - weight) * _lastQuarter[i] + weight * _repeated[before + i];
            }
        }

        private float NextConcealed()
        {
            if (_lost % _frame == 0 && _lost > 0 && _lost / _frame < MaxPeriods)
            {
                AddPeriod();
            }

            float sample = 0;
            if (_lost < _hold + _fade)
            {
                sample = NextRepeated();
                if (_fadeOutAt >= 0)
                {
                    float weight = (_fadeOutAt + 1f) / _quarter;
                    sample = (1 - weight) * _fadingOut[_fadeOutAt] + weight * sample;
                    if (++_fadeOutAt == _quarter)
                    {
                        _fadeOutAt = -1;
                    }
                }
                sample *= Gain(_lost);
            }

            _lost++;
            return sample;
        }

        private float NextRepeated()
        {
            int length = _periods * _pitch;
            float sample = _repeated[_repeated.Length - length + _offset];
            if (++_offset == length)
            {
                _offset = 0;
            }
            return sample;
        }

        // Full for the first _hold samples, then down to nothing over _fade.
        private float Gain(int lost) =>
            lost < _hold ? 1 : Math.Max(0, 1 - (float)(lost - _hold) / _fade);

        private void StartMerge()
        {
            int frames = (_lost + _frame - 1) / _frame;
            _mergeGain = Gain(frames * _frame);
            _mergeLength = Math.Min(_quarter + (frames - 1) * _mergeStep, _frame);
            _merge = 0;
            _lost = 0;
            _fadeOutAt = -1;
        }

        // The pitch period of the end of the repeated audio: the lag at which the last 20 ms best
        // matches the audio before it, by normalised cross-correlation. First on every
        // _decimation-th sample at every _decimation-th lag, then at full rate around the best. A
        // tie goes to the shorter lag in the first search and to the longer in the second, as in
        // Appendix I: in silence every lag scores 0, and the repetition is then the shortest.
        private int FindPitch()
        {
            int length = _repeated.Length;
            int terms = _correlationLength / _decimation;
            int first = length - _correlationLength - _pitchMax;
            for (int i = 0; i < _decimated.Length; i++)
            {
                _decimated[i] = _repeated[first + i * _decimation];
            }

            ReadOnlySpan<float> decimated = _decimated;
            var target = decimated.Slice(decimated.Length - terms);
            int best = _pitchMax;
            float bestScore = float.NegativeInfinity;
            for (int lag = _pitchMax / _decimation; lag >= _pitchMin / _decimation; lag--)
            {
                float score = Score(target, decimated.Slice(decimated.Length - terms - lag, terms), MinimumPower);
                if (score >= bestScore)
                {
                    bestScore = score;
                    best = lag * _decimation;
                }
            }

            ReadOnlySpan<float> full = _repeated;
            var end = full.Slice(length - _correlationLength);
            int coarse = best;
            bestScore = float.NegativeInfinity;
            for (int lag = Math.Min(coarse + _decimation - 1, _pitchMax); lag >= Math.Max(coarse - _decimation + 1, _pitchMin); lag--)
            {
                float score = Score(end, full.Slice(length - _correlationLength - lag, _correlationLength), _fineMinimumPower);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = lag;
                }
            }
            return best;
        }

        private static float Score(ReadOnlySpan<float> target, ReadOnlySpan<float> candidate, float minimumPower)
        {
            float power = Math.Max(ResamplerKernel.Dot(candidate, candidate), minimumPower);
            return ResamplerKernel.Dot(target, candidate) / (float)Math.Sqrt(power);
        }
    }
}
