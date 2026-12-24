//-----------------------------------------------------------------------------
// Filename: OpusLossEstimatorUnitTest.cs
//
// Description: Unit tests for the loss an OPUS encoder is told to expect, from
// the far end's RTCP reports.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Diagnostics;
using Xunit;

namespace SIPSorcery.Media.UnitTests
{
    [Trait("Category", "unit")]
    public class OpusLossEstimatorUnitTest
    {
        [Theory]
        [InlineData(1.4, 0, 0)]     // 1% is reached from below at 1.5,
        [InlineData(1.5, 0, 1)]
        [InlineData(0.6, 1, 1)]     // and left from above under 0.5.
        [InlineData(0.4, 1, 0)]
        [InlineData(5.9, 1, 1)]
        [InlineData(6, 1, 5)]
        [InlineData(4.1, 5, 5)]
        [InlineData(3.9, 5, 1)]
        [InlineData(11, 5, 10)]
        [InlineData(22, 10, 20)]
        [InlineData(18.5, 20, 20)]
        [InlineData(17.9, 20, 10)]
        [InlineData(100, 0, 20)]
        [InlineData(0, -1, 0)]      // The first report.
        public void QuantizeUnitTest(double percent, int current, int expected)
        {
            Assert.Equal(expected, OpusLossEstimator.Quantize(percent, current));
        }

        /// <summary>
        /// The loss rises with the first bad report, and is back at none once the last 15 seconds were clean.
        /// </summary>
        [Fact]
        public void LossRisesFastAndFallsSlowlyUnitTest()
        {
            var estimator = new OpusLossEstimator();
            Assert.Equal(-1, estimator.LossPercent);

            int Report(double percent, int second)
            {
                estimator.OnReport(percent, second * Stopwatch.Frequency);
                return estimator.LossPercent;
            }

            Assert.Equal(0, Report(0, 0));
            Assert.Equal(0, Report(0, 5));
            Assert.Equal(5, Report(8, 10));
            Assert.Equal(1, Report(0, 15));     // The last 15 seconds: 2.7%.
            Assert.Equal(1, Report(0, 20));
            Assert.Equal(0, Report(0, 25));
        }

        /// <summary>
        /// Reports that come many times a second, as with RTP/AVPF, are averaged over the ones that are kept.
        /// </summary>
        [Fact]
        public void FrequentReportsUnitTest()
        {
            var estimator = new OpusLossEstimator();
            for (int i = 0; i < 100; i++)
            {
                estimator.OnReport(i % 2 == 0 ? 0 : 24, i * Stopwatch.Frequency / 10);
            }
            Assert.Equal(10, estimator.LossPercent);
        }
    }
}
