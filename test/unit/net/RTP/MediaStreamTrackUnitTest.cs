//-----------------------------------------------------------------------------
// Filename: MediaStreamTrackUnitTest.cs
//
// Description: Unit tests for the MediaStreamTrack class.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Linq;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class MediaStreamTrackUnitTest
    {
        /// <summary>
        /// RFC 4568 section 6.4: the first sequence number SHOULD be below 2^15.
        /// </summary>
        [Fact]
        public void FirstSequenceNumberIsRandomInTheLowerHalf()
        {
            var firstNumbers = Enumerable.Range(0, 100)
                .Select(x => (int)new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU)).SeqNum)
                .ToList();

            Assert.All(firstNumbers, x => Assert.InRange(x, 0, short.MaxValue));
            Assert.True(firstNumbers.Distinct().Count() > 1);
        }
    }
}
