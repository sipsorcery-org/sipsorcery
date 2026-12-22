//-----------------------------------------------------------------------------
// Filename: G729CodecUnitTest.cs
//
// Description: Unit tests for the G729 codec.
//
// History:
// 20 Dec 2026  Tiz             Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using SIPSorcery.Media.G729Codec;
using Xunit;

namespace SIPSorcery.Media.UnitTests
{
    [Trait("Category", "unit")]
    public class G729CodecUnitTest
    {
        /// <summary>
        /// G729 works on frames of 10 ms, whatever the sizes of the pieces that the speech comes in.
        /// </summary>
        [Fact]
        public void EncodesTheSameHoweverTheSpeechIsSplitUnitTest()
        {
            var speech = CreateSpeech(4000).SelectMany(BitConverter.GetBytes).ToArray();
            var whole = new G729Encoder().Process(speech);

            var encoder = new G729Encoder();
            var sizes = new[] { 1, 159, 160, 161, 320, 500, 33 };
            var pieces = Enumerable.Empty<byte>();
            for (int start = 0, i = 0; start < speech.Length; i++)
            {
                var piece = speech.Skip(start).Take(sizes[i % sizes.Length]).ToArray();
                pieces = pieces.Concat(encoder.Process(piece));
                start += piece.Length;
            }

            Assert.Equal(speech.Length / 160 * 10, whole.Length);
            Assert.Equal(whole, pieces.ToArray());
        }

        [Fact]
        public void FlushPadsWhatIsLeftOverWithSilenceUnitTest()
        {
            var speech = CreateSpeech(120).SelectMany(BitConverter.GetBytes).ToArray();
            var padded = new G729Encoder().Process(speech.Concat(new byte[80]).ToArray());

            var encoder = new G729Encoder();
            var flushed = encoder.Process(speech).Concat(encoder.Flush()).ToArray();

            Assert.Equal(20, flushed.Length);
            Assert.Equal(padded, flushed);
        }

        /// <summary>
        /// The sums that are computed side by side are, to the bit, those computed one by one.
        /// </summary>
        [Theory]
        [InlineData(1)]
        [InlineData(-1)]
        public void SumsOfProductsAreExactUnitTest(int step)
        {
            var samples = CreateSpeech(400).Select(x => x / 7.0f).ToArray();
            var a = samples.Skip(300).Take(40).ToArray();

            for (int count = 0; count <= 70; count++)
            {
                var expected = new float[count];
                for (int k = 0; k < count; k++)
                {
                    for (int i = 0; i < a.Length; i++)
                    {
                        expected[k] += a[i] * samples[100 + k + i * step];
                    }
                }

                var sums = new float[count];
                CorFunc.sums_of_products(a, samples, 100, step, sums);

                Assert.Equal(expected, sums);
            }
        }

        /// <summary>
        /// Synthesis filters run side by side, in the lanes of a vector, give to the bit the outputs and the
        /// memories they give run one by one; a filter that doesn't update keeps its memory.
        /// </summary>
        [Fact]
        public void SynthesisFiltersSideBySideAreExactUnitTest()
        {
            const int L = 40;
            var speech = CreateSpeech(3 * L + 30).Select(x => x / 3.0f).ToArray();
            var random = new Random(7);
            float[] Coefficients() => Enumerable.Range(0, 11).Select(i => i == 0 ? 1.0f : (float)(random.NextDouble() - 0.5) * 0.4f).ToArray();
            float[] Memory() => Enumerable.Range(0, 10).Select(i => (float)(random.NextDouble() - 0.5) * 1000).ToArray();

            var a = new[] { Coefficients(), Coefficients(), Coefficients() };
            var memories = new[] { Memory(), Memory(), Memory() };
            var updates = new[] { true, false, true };

            var expected = new float[3][];
            var expectedMemories = new float[3][];
            for (int k = 0; k < 3; k++)
            {
                expected[k] = new float[L];
                expectedMemories[k] = (float[])memories[k].Clone();
                Filter.syn_filt(a[k], 0, speech, 10 + k * L, expected[k], 0, L, expectedMemories[k], 0, updates[k] ? 1 : 0);
            }

            var outputs = new[] { new float[L], new float[L], new float[L] };
            var lanes = new[] { (float[])memories[0].Clone(), (float[])memories[1].Clone(), (float[])memories[2].Clone() };
            Filter.SynFilt Of(int k) => new Filter.SynFilt(a[k], 0, speech, 10 + k * L, outputs[k], 0, lanes[k], 0, updates[k]);
            Filter.syn_filt(Of(0), Of(1), Of(2), L);
            for (int k = 0; k < 3; k++)
            {
                Assert.Equal(expected[k], outputs[k]);
                Assert.Equal(expectedMemories[k], lanes[k]);
            }

            outputs = new[] { new float[L], new float[L], new float[L] };
            lanes = new[] { (float[])memories[0].Clone(), (float[])memories[1].Clone(), (float[])memories[2].Clone() };
            Filter.syn_filt(Of(0), Of(1), L);
            for (int k = 0; k < 2; k++)
            {
                Assert.Equal(expected[k], outputs[k]);
                Assert.Equal(expectedMemories[k], lanes[k]);
            }
        }

        /// <summary>
        /// A sawtooth that glides and swells, with noise, that goes over the top at times.
        /// </summary>
        private static short[] CreateSpeech(int length)
        {
            var speech = new short[length];
            uint random = 1;
            int phase = 0;
            for (int n = 0; n < length; n++)
            {
                random = unchecked(random * 1664525 + 1013904223);
                phase = (phase + 500 + n / 20 % 900) & 0xffff;
                int swell = Math.Abs(n % 12000 - 6000);
                int sample = (phase - 32768) * swell / 5000 + (int)(random >> 21) - 1024;
                speech[n] = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, sample));
            }
            return speech;
        }
    }
}
