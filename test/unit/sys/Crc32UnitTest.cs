//-----------------------------------------------------------------------------
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.IO;
using System.Text;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Sys.UnitTests
{
    [Trait("Category", "unit")]
    public class Crc32UnitTest
    {
        /// <summary>
        /// The CRC-32 of the ASCII string "123456789", the standard check value for the IEEE polynomial.
        /// </summary>
        private const uint CheckValue = 0xCBF43926;

        /// <summary>
        /// The CRC-32C (Castagnoli) polynomial, in reversed bit order.
        /// </summary>
        private const uint CastagnoliPolynomial = 0x82F63B78;

        /// <summary>
        /// The CRC-32C of the ASCII string "123456789", the standard check value for the Castagnoli polynomial.
        /// </summary>
        private const uint CastagnoliCheckValue = 0xE3069283;

        private static readonly byte[] CheckData = Encoding.ASCII.GetBytes("123456789");

        private Microsoft.Extensions.Logging.ILogger logger = null;

        public Crc32UnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests that computing the CRC of an array gives the standard check value.
        /// </summary>
        [Fact]
        public void ComputeGivesCheckValue()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var crc = Crc32.Compute(CheckData);

            Assert.Equal(CheckValue, crc);
        }

        /// <summary>
        /// Tests that the CRC of an empty array is zero.
        /// </summary>
        [Fact]
        public void ComputeOfEmptyArrayIsZero()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var crc = Crc32.Compute(Array.Empty<byte>());

            Assert.Equal(0u, crc);
        }

        /// <summary>
        /// Tests that every overload taking an array refuses a null one rather than giving the CRC of no data.
        /// </summary>
        [Fact]
        public void ComputeOfNullArrayThrows()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            Assert.Throws<ArgumentNullException>(() => Crc32.Compute((byte[])null));
            Assert.Throws<ArgumentNullException>(() => Crc32.Compute(Crc32.DefaultSeed, (byte[])null));
            Assert.Throws<ArgumentNullException>(() => Crc32.Compute(Crc32.DefaultPolynomial, Crc32.DefaultSeed, (byte[])null));
        }

        /// <summary>
        /// Tests that the default seed gives the same CRC as the overload without a seed.
        /// </summary>
        [Fact]
        public void ComputeWithDefaultSeedGivesCheckValue()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var crc = Crc32.Compute(Crc32.DefaultSeed, CheckData);

            Assert.Equal(CheckValue, crc);
        }

        /// <summary>
        /// Tests that a CRC can be continued over the next chunk of data by seeding it with the inverted CRC so far.
        /// </summary>
        [Fact]
        public void ComputeWithSeedContinuesCrcOverChunks()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var firstChunk = Encoding.ASCII.GetBytes("1234");
            var secondChunk = Encoding.ASCII.GetBytes("56789");

            var crc = Crc32.Compute(~Crc32.Compute(firstChunk), secondChunk);

            Assert.Equal(CheckValue, crc);
        }

        /// <summary>
        /// Tests that the default polynomial and seed give the standard check value.
        /// </summary>
        [Fact]
        public void ComputeWithDefaultPolynomialGivesCheckValue()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var crc = Crc32.Compute(Crc32.DefaultPolynomial, Crc32.DefaultSeed, CheckData);

            Assert.Equal(CheckValue, crc);
        }

        /// <summary>
        /// Tests that another polynomial gives its own check value, and doesn't replace the cached table of the
        /// default polynomial.
        /// </summary>
        [Fact]
        public void ComputeWithOtherPolynomialGivesItsCheckValue()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var crc = Crc32.Compute(CastagnoliPolynomial, Crc32.DefaultSeed, CheckData);

            Assert.Equal(CastagnoliCheckValue, crc);
            Assert.Equal(CheckValue, Crc32.Compute(CheckData));
        }

        /// <summary>
        /// Tests that hashing an array gives the check value as big-endian bytes, the size of the hash.
        /// </summary>
        [Fact]
        public void ComputeHashGivesCheckValueBigEndian()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var crc32 = new Crc32();

            var hash = crc32.ComputeHash(CheckData);

            Assert.Equal(new byte[] { 0xCB, 0xF4, 0x39, 0x26 }, hash);
            Assert.Equal(32, crc32.HashSize);
        }

        /// <summary>
        /// Tests that hashing a range of an array that doesn't start at its first byte hashes only that range.
        /// </summary>
        [Fact]
        public void ComputeHashOfArrayRangeHashesOnlyThatRange()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var data = Encoding.ASCII.GetBytes("xx123456789yy");
            using var crc32 = new Crc32();

            var hash = crc32.ComputeHash(data, 2, 9);

            Assert.Equal(new byte[] { 0xCB, 0xF4, 0x39, 0x26 }, hash);
        }

        /// <summary>
        /// Tests that hashing an array in blocks gives the same hash as hashing it whole.
        /// </summary>
        [Fact]
        public void TransformBlocksGiveSameHashAsWholeArray()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var crc32 = new Crc32();

            crc32.TransformBlock(CheckData, 0, 4, null, 0);
            crc32.TransformFinalBlock(CheckData, 4, CheckData.Length - 4);

            Assert.Equal(new byte[] { 0xCB, 0xF4, 0x39, 0x26 }, crc32.Hash);
        }

        /// <summary>
        /// Tests that an instance starts again from its seed for each hash, so it can be reused.
        /// </summary>
        [Fact]
        public void ComputeHashTwiceGivesSameHash()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var crc32 = new Crc32();

            var firstHash = crc32.ComputeHash(CheckData);
            var secondHash = crc32.ComputeHash(CheckData);

            Assert.Equal(firstHash, secondHash);
        }

        /// <summary>
        /// Tests that hashing a stream gives the same hash as hashing its contents as an array.
        /// </summary>
        [Fact]
        public void ComputeHashOfStreamGivesCheckValue()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var crc32 = new Crc32();
            using var stream = new MemoryStream(CheckData);

            var hash = crc32.ComputeHash(stream);

            Assert.Equal(new byte[] { 0xCB, 0xF4, 0x39, 0x26 }, hash);
        }

        /// <summary>
        /// Tests that an instance created with another polynomial and seed hashes with them.
        /// </summary>
        [Fact]
        public void ComputeHashWithOtherPolynomialGivesItsCheckValue()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var crc32 = new Crc32(CastagnoliPolynomial, Crc32.DefaultSeed);

            var hash = crc32.ComputeHash(CheckData);

            Assert.Equal(new byte[] { 0xE3, 0x06, 0x92, 0x83 }, hash);
        }
    }
}
