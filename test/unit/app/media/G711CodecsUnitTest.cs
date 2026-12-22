//-----------------------------------------------------------------------------
// Filename: G711CodecsUnitTest.cs
//
// Description: Unit tests for the G711 A-law and mu-law codecs.
//
// History:
// 20 Dec 2026  Tiz             Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Security.Cryptography;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Media.UnitTests
{
    [Trait("Category", "unit")]
    public class G711CodecsUnitTest
    {
        /// <summary>
        /// Every sample comes back within half of the widest quantisation step, the most negative
        /// one, which has no positive counterpart, included.
        /// </summary>
        [Theory]
        [InlineData(SDPWellKnownMediaFormatsEnum.PCMA, 512)]
        [InlineData(SDPWellKnownMediaFormatsEnum.PCMU, 644)]
        public void RoundTripOfEverySampleUnitTest(SDPWellKnownMediaFormatsEnum codec, int maxError)
        {
            var format = new AudioFormat(codec);
            var encoder = new AudioEncoder();
            var pcm = Enumerable.Range(short.MinValue, ushort.MaxValue + 1).Select(x => (short)x).ToArray();

            var decoded = encoder.DecodeAudio(encoder.EncodeAudio(pcm, format), format);

            Assert.Equal(pcm.Length, decoded.Length);
            Assert.All(pcm.Zip(decoded, (before, after) => (before, after)),
                x => Assert.InRange(x.after, x.before - maxError, x.before + maxError));
        }

        /// <summary>
        /// The codes of all the samples, and the samples of all the codes, are those of the ITU-T reference, the
        /// G.711 of the G.191 Software Tools Library (alaw_compress, ulaw_compress, alaw_expand, ulaw_expand): the
        /// hashes are of its tables.
        /// </summary>
        [Theory]
        [InlineData(SDPWellKnownMediaFormatsEnum.PCMA, "38488F6FD710F468", "E04788D110E58FF8")]
        [InlineData(SDPWellKnownMediaFormatsEnum.PCMU, "90C29DE505FB68E7", "3DAB54339E520BB2")]
        public void SameAsTheItuReferenceUnitTest(SDPWellKnownMediaFormatsEnum codec, string expectedCodes, string expectedSamples)
        {
            var format = new AudioFormat(codec);
            var encoder = new AudioEncoder();
            var pcm = Enumerable.Range(short.MinValue, ushort.MaxValue + 1).Select(x => (short)x).ToArray();
            var codes = Enumerable.Range(0, 256).Select(x => (byte)x).ToArray();

            var encoded = encoder.EncodeAudio(pcm, format);
            var decoded = encoder.DecodeAudio(codes, format);

            var samples = new byte[decoded.Length * sizeof(short)];
            Buffer.BlockCopy(decoded, 0, samples, 0, samples.Length);
            Assert.Equal((expectedCodes, expectedSamples), (Hash(encoded), Hash(samples)));
        }

        /// <summary>
        /// The span methods code and decode in vectors and finish one at a time: wherever a span starts and
        /// ends, they must give what the per-sample methods give, and write nothing past the span.
        /// </summary>
        [Fact]
        public void SpansSameAsEachSampleUnitTest()
        {
            var pcm = Enumerable.Range(0, 300).Select(x => (short)(x * 7919 - 32768)).ToArray();
            var codes = Enumerable.Range(0, 300).Select(x => (byte)(x * 37)).ToArray();
            for (int start = 0; start < 33; start++)
            {
                for (int length = 0; length <= 200; length += 7)
                {
                    var aLaw = new byte[length + 1];
                    var muLaw = new byte[length + 1];
                    var fromALaw = new short[length + 1];
                    var fromMuLaw = new short[length + 1];
                    ALawEncoder.LinearToALaw(pcm.AsSpan(start, length), aLaw);
                    MuLawEncoder.LinearToMuLaw(pcm.AsSpan(start, length), muLaw);
                    ALawDecoder.ALawToLinear(codes.AsSpan(start, length), fromALaw);
                    MuLawDecoder.MuLawToLinear(codes.AsSpan(start, length), fromMuLaw);

                    var samples = pcm.Skip(start).Take(length);
                    var those = codes.Skip(start).Take(length);
                    Assert.Equal(samples.Select(ALawEncoder.LinearToALawSample).Append((byte)0), aLaw);
                    Assert.Equal(samples.Select(MuLawEncoder.LinearToMuLawSample).Append((byte)0), muLaw);
                    Assert.Equal(those.Select(ALawDecoder.ALawToLinearSample).Append((short)0), fromALaw);
                    Assert.Equal(those.Select(MuLawDecoder.MuLawToLinearSample).Append((short)0), fromMuLaw);
                }
            }
        }

        private static string Hash(byte[] data)
        {
            using (var sha256 = SHA256.Create())
            {
                return BitConverter.ToString(sha256.ComputeHash(data)).Replace("-", "").Substring(0, 16);
            }
        }
    }
}
