//-----------------------------------------------------------------------------
// Filename: AcceptRetryBackoffUnitTest.cs
//
// Description: Unit tests for the AcceptRetryBackoff class.
//
// History:
// 11 Dec 2026	Aaron Clauson	Created, moved from SIPTCPChannelUnitTest.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
using Xunit;

namespace SIPSorcery.UnitTests.sys.net
{
    [Trait("Category", "unit")]
    public class AcceptRetryBackoffUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public AcceptRetryBackoffUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests the waits between failed accepts: none after the first failure, then doubling from 5 ms to a cap of a second.
        /// </summary>
        [Fact]
        public void DelayUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Assert.Equal(0, AcceptRetryBackoff.GetDelayMilliseconds(0));
            Assert.Equal(0, AcceptRetryBackoff.GetDelayMilliseconds(1));
            Assert.Equal(5, AcceptRetryBackoff.GetDelayMilliseconds(2));
            Assert.Equal(10, AcceptRetryBackoff.GetDelayMilliseconds(3));
            Assert.Equal(20, AcceptRetryBackoff.GetDelayMilliseconds(4));
            Assert.Equal(640, AcceptRetryBackoff.GetDelayMilliseconds(9));
            Assert.Equal(1000, AcceptRetryBackoff.GetDelayMilliseconds(10));
            Assert.Equal(1000, AcceptRetryBackoff.GetDelayMilliseconds(11));
            Assert.Equal(1000, AcceptRetryBackoff.GetDelayMilliseconds(int.MaxValue));

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that a run of failures reaches the longest wait at exactly one failure, the one logged as an error.
        /// </summary>
        [Fact]
        public void FirstAtMaxDelayUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Assert.False(AcceptRetryBackoff.IsFirstAtMaxDelay(1));
            Assert.False(AcceptRetryBackoff.IsFirstAtMaxDelay(9));
            Assert.True(AcceptRetryBackoff.IsFirstAtMaxDelay(10));
            Assert.False(AcceptRetryBackoff.IsFirstAtMaxDelay(11));
            Assert.False(AcceptRetryBackoff.IsFirstAtMaxDelay(int.MaxValue));

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// Tests that the count of failures in a row stops at its maximum rather than overflowing.
        /// </summary>
        [Fact]
        public void AddFailureUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Assert.Equal(1, AcceptRetryBackoff.AddFailure(0));
            Assert.Equal(2, AcceptRetryBackoff.AddFailure(1));
            Assert.Equal(int.MaxValue, AcceptRetryBackoff.AddFailure(int.MaxValue - 1));
            Assert.Equal(int.MaxValue, AcceptRetryBackoff.AddFailure(int.MaxValue));

            logger.LogDebug("-----------------------------------------");
        }
    }
}
