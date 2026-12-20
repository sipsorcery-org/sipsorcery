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

using System.Linq;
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
    }
}
