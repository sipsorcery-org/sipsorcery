//-----------------------------------------------------------------------------
// Filename: G729DecoderUnitTest.cs
//
// Description: Unit tests for the G729 decoder.
//
// History:
// 20 Dec 2026  Tiz             Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using SIPSorcery.Sys;
using Xunit;

namespace SIPSorcery.Media.UnitTests
{
    [Trait("Category", "unit")]
    public class G729DecoderUnitTest
    {
        /// <summary>
        /// Five frames of a voiced sound. The expected samples are what the ITU-T reference decoder
        /// (G.729 Annex C, floating point) gives for the last one.
        /// </summary>
        [Fact]
        public void DecodesLikeTheReferenceDecoderUnitTest()
        {
            var packets = TypeExtensions.ParseHexStr(
                "23BF8E4000FACB6DC27D" +
                "703B49EB96359DA3532C" +
                "60BE8CF20C55AF7001E9" +
                "7833D959B6B9313B4EA1" +
                "60F78BC0510D70D6C42F");
            var expected = new short[]
            {
                4364, 5011, 3093, 5468, 4571, -9835, -8846, -6174, -4897, -2398, -1689, -1236, -3, 1102, 2309, 3491,
                4254, 2722, 2413, 4204, 2654, 4676, 3043, -8670, -7358, -4429, -3519, -1687, -1192, 120, 387, 1180,
                1507, 2912, 3177, 4289, 5131, 2942, 5096, 3847, -10398, -8266, -6509, -4487, -2333, -2256, -1449, 551,
                2417, 2757, 3994, 4282, 2692, 3381, 3857, 2721, 3051, -4089, -10635, -6238, -3485, -2407, -848, 138,
                1438, 2212, 2619, 2782, 3512, 3428, 4470, 3985, 2468, 5548, 546, -10417, -7332, -6428, -3813, -2362,
            };

            var decoded = new G729Decoder().Process(packets);

            Assert.Equal(5 * 160, decoded.Length);
            for (int i = 0; i < expected.Length; i++)
            {
                // One step of tolerance, as the last bits of a float may change with the platform.
                Assert.InRange(BitConverter.ToInt16(decoded, 4 * 160 + 2 * i), expected[i] - 1, expected[i] + 1);
            }
        }
    }
}
