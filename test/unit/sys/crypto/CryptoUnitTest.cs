//-----------------------------------------------------------------------------
// Author(s):
// Aaron Clauson
// 
// History:
// 
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Sys.UnitTests
{
    [Trait("Category", "unit")]
    public class CryptoUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public CryptoUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public void SampleTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            int initRandomNumber = Crypto.GetRandomInt();
            logger.LogDebug("Random int = {initRandomNumber}.", initRandomNumber);
            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void CallRandomNumberWebServiceUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            logger.LogDebug("Random number = {RandomNumber}", Crypto.GetRandomInt());

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void GetRandomNumberTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            logger.LogDebug("Random number = {RandomNumber}", Crypto.GetRandomInt());

            logger.LogDebug("-----------------------------------------");
        }

        [Fact]
        public void GetOneHundredRandomNumbersTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            for (int index = 0; index < 100; index++)
            {
                logger.LogDebug("Random number = {RandomNumber}", Crypto.GetRandomInt());
            }

            logger.LogDebug("-----------------------------------------");
        }

        /// <summary>
        /// A random string is the length asked for and only the letters A to Z, every one of which turns up over
        /// 200 strings of 28 letters.
        /// </summary>
        [Fact]
        public void RandomStringIsLettersOfTheLengthAsked()
        {
            var letters = new HashSet<char>();

            for (int i = 0; i < 200; i++)
            {
                var value = Crypto.GetRandomString(28);

                Assert.Equal(28, value.Length);
                Assert.All(value, c => Assert.InRange(c, 'A', 'Z'));
                letters.UnionWith(value);
            }

            Assert.Equal(26, letters.Count);
            Assert.Equal(string.Empty, Crypto.GetRandomString(0));
        }

        /// <summary>
        /// Rand gives what Random.Next gives: 0 up to, not including, the maximum, every value of a small range
        /// turning up, and 0 for a maximum of 0 or 1. A negative maximum throws.
        /// </summary>
        [Fact]
        public void RandIsInTheRangeRandomNextGives()
        {
            var values = Enumerable.Range(0, 1000).Select(_ => Crypto.Rand(10)).ToList();

            Assert.All(values, value => Assert.InRange(value, 0, 9));
            Assert.Equal(10, values.Distinct().Count());
            Assert.Equal(0, Crypto.Rand(0));
            Assert.Equal(0, Crypto.Rand(1));
            Assert.InRange(Crypto.Rand(), 0, int.MaxValue - 1);
            Assert.Throws<ArgumentOutOfRangeException>(() => Crypto.Rand(-1));
        }
    }
}
