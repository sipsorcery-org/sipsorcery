using System;
using System.Buffers;

namespace SIPSorcery.Media
{
    public static class PcmResampler
    {
        /// <summary>
        /// Resamples a block of PCM on its own. For a stream that comes in blocks,
        /// <see cref="PcmStreamResampler"/> carries the filter's state from one block to the next.
        ///
        /// When the rate goes down, the audio goes through the windowed-sinc low-pass filter of
        /// <see cref="PcmStreamResampler"/>: what is above the new Nyquist frequency would otherwise
        /// fold back down as hiss. The block's first and last samples are held beyond its edges, so
        /// a block on its own doesn't fade in and out.
        ///
        /// When the rate goes up, it uses linear interpolation. Not as good as a proper windowed-sinc
        /// filter but a big improvement over sample repetition, which mirrors the source
        /// spectrum at multiples of the input rate. Those images are inaudible through a
        /// narrowband codec (G711 truncates at 4KHz) but are faithfully transmitted by
        /// wideband codecs such as OPUS and make upsampled audio sound harsh and metallic.
        /// </summary>
        public static short[] Resample(short[] pcm, int inRate, int outRate)
        {
            if (inRate == outRate || pcm.Length == 0)
            {
                return pcm;
            }

            int outLength = (int)((long)pcm.Length * outRate / inRate);
            if (outRate < inRate)
            {
                return Downsample(pcm, inRate, outRate, outLength);
            }

            var resampled = new short[outLength];
            double step = (double)inRate / outRate;

            for (int i = 0; i < outLength; i++)
            {
                double srcPos = i * step;
                int srcIndex = (int)srcPos;
                double frac = srcPos - srcIndex;

                short s0 = pcm[srcIndex];
                short s1 = pcm[Math.Min(srcIndex + 1, pcm.Length - 1)];

                resampled[i] = (short)Math.Round(s0 + (s1 - s0) * frac);
            }

            return resampled;
        }

        private static short[] Downsample(short[] pcm, int inRate, int outRate, int outLength)
        {
            var kernel = ResamplerKernel.Get(inRate, outRate);
            int taps = kernel.Taps;

            float[] input = ArrayPool<float>.Shared.Rent(pcm.Length + 2 * taps);
            float[] scratch = ArrayPool<float>.Shared.Rent(2 * taps);
            try
            {
                for (int i = 0; i < pcm.Length; i++)
                {
                    input[taps + i] = pcm[i];
                }

                // Beyond its edges the block goes on as its mirror image turned upside down
                // around the edge sample, which keeps both the level and the slope there.
                int last = taps + pcm.Length - 1;
                for (int k = 1; k <= taps; k++)
                {
                    input[taps - k] = 2 * input[taps] - input[taps + Math.Min(k, pcm.Length - 1)];
                    input[last + k] = 2 * input[last] - input[last - Math.Min(k, pcm.Length - 1)];
                }

                var resampled = new short[outLength];
                for (int i = 0; i < outLength; i++)
                {
                    long position = (long)i * kernel.M;
                    int centre = taps + (int)(position / kernel.L);
                    int phase = (int)(position % kernel.L);
                    resampled[i] = ResamplerKernel.ToSample(kernel.Apply(input, centre, phase, scratch));
                }
                return resampled;
            }
            finally
            {
                ArrayPool<float>.Shared.Return(input);
                ArrayPool<float>.Shared.Return(scratch);
            }
        }
    }
}
