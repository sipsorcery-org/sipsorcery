// from http://damieng.com/blog/2006/08/08/Calculating_CRC32_in_C_and_NET

using System;
using System.Security.Cryptography;

namespace SIPSorcery.Sys
{
    public class Crc32 : HashAlgorithm
    {
        public const UInt32 DefaultPolynomial = 0xedb88320;
        public const UInt32 DefaultSeed = 0xffffffff;

        private UInt32 hash;
        private UInt32 seed;
        private UInt32[] table;
        private static UInt32[] defaultTable;

        public Crc32()
        {
            table = InitializeTable(DefaultPolynomial);
            seed = DefaultSeed;
            Initialize();
        }

        public Crc32(UInt32 polynomial, UInt32 seed)
        {
            table = InitializeTable(polynomial);
            this.seed = seed;
            Initialize();
        }

        public override void Initialize()
        {
            hash = seed;
        }

        /// <summary>
        /// Adds a block of data to the CRC being computed.
        /// </summary>
        /// <param name="buffer">The array holding the data.</param>
        /// <param name="start">The index in the array the data starts at.</param>
        /// <param name="length">The number of bytes of data.</param>
        protected override void HashCore(byte[] buffer, int start, int length)
        {
            hash = CalculateHash(table, hash, buffer.AsSpan(start, length));
        }

#if NETSTANDARD2_1_OR_GREATER || NETCOREAPP2_1_OR_GREATER
        /// <summary>
        /// Adds a block of data to the CRC being computed.
        /// </summary>
        /// <param name="source">The data.</param>
        protected override void HashCore(ReadOnlySpan<byte> source)
        {
            hash = CalculateHash(table, hash, source);
        }
#endif

        protected override byte[] HashFinal()
        {
            byte[] hashBuffer = UInt32ToBigEndianBytes(~hash);
            this.HashValue = hashBuffer;
            return hashBuffer;
        }

        public override int HashSize
        {
            get { return 32; }
        }

        /// <summary>
        /// Computes the CRC32 of an array with the default polynomial and seed.
        /// </summary>
        /// <param name="buffer">The data to compute the CRC of.</param>
        /// <returns>The CRC32 of the data.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is null.</exception>
        public static uint Compute(byte[] buffer)
        {
            return Compute(DefaultPolynomial, DefaultSeed, buffer);
        }

        /// <summary>
        /// Computes the CRC32 of an array with the default polynomial.
        /// </summary>
        /// <param name="seed">The initial CRC value.</param>
        /// <param name="buffer">The data to compute the CRC of.</param>
        /// <returns>The CRC32 of the data.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is null.</exception>
        public static uint Compute(uint seed, byte[] buffer)
        {
            return Compute(DefaultPolynomial, seed, buffer);
        }

        /// <summary>
        /// Computes the CRC32 of an array.
        /// </summary>
        /// <param name="polynomial">The CRC polynomial, in reversed bit order.</param>
        /// <param name="seed">The initial CRC value.</param>
        /// <param name="buffer">The data to compute the CRC of.</param>
        /// <returns>The CRC32 of the data.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="buffer"/> is null.</exception>
        public static uint Compute(uint polynomial, uint seed, byte[] buffer)
        {
            // A null array would otherwise become an empty span and silently give the CRC of no data.
            ArgumentNullException.ThrowIfNull(buffer);

            return Compute(polynomial, seed, buffer.AsSpan());
        }

        /// <summary>
        /// Computes the CRC32 of a span with the default polynomial and seed.
        /// </summary>
        /// <param name="buffer">The data to compute the CRC of.</param>
        /// <returns>The CRC32 of the data.</returns>
        public static uint Compute(ReadOnlySpan<byte> buffer)
        {
            return Compute(DefaultPolynomial, DefaultSeed, buffer);
        }

        /// <summary>
        /// Computes the CRC32 of a span with the default polynomial.
        /// </summary>
        /// <param name="seed">The initial CRC value.</param>
        /// <param name="buffer">The data to compute the CRC of.</param>
        /// <returns>The CRC32 of the data.</returns>
        public static uint Compute(uint seed, ReadOnlySpan<byte> buffer)
        {
            return Compute(DefaultPolynomial, seed, buffer);
        }

        /// <summary>
        /// Computes the CRC32 of a span.
        /// </summary>
        /// <param name="polynomial">The CRC polynomial, in reversed bit order.</param>
        /// <param name="seed">The initial CRC value.</param>
        /// <param name="buffer">The data to compute the CRC of.</param>
        /// <returns>The CRC32 of the data.</returns>
        public static uint Compute(uint polynomial, uint seed, ReadOnlySpan<byte> buffer)
        {
            return ~CalculateHash(InitializeTable(polynomial), seed, buffer);
        }

        private static UInt32[] InitializeTable(UInt32 polynomial)
        {
            if (polynomial == DefaultPolynomial && defaultTable != null)
            {
                return defaultTable;
            }

            UInt32[] createTable = new UInt32[256];
            for (int i = 0; i < 256; i++)
            {
                UInt32 entry = (UInt32)i;
                for (int j = 0; j < 8; j++)
                {
                    if ((entry & 1) == 1)
                    {
                        entry = (entry >> 1) ^ polynomial;
                    }
                    else
                    {
                        entry = entry >> 1;
                    }
                }
                createTable[i] = entry;
            }

            if (polynomial == DefaultPolynomial)
            {
                defaultTable = createTable;
            }

            return createTable;
        }

        /// <summary>
        /// Adds data to a CRC, without the final inversion.
        /// </summary>
        /// <param name="table">The lookup table for the CRC polynomial.</param>
        /// <param name="seed">The CRC so far.</param>
        /// <param name="buffer">The data to add.</param>
        /// <returns>The CRC with the data added, not yet inverted.</returns>
        private static uint CalculateHash(uint[] table, uint seed, ReadOnlySpan<byte> buffer)
        {
            var crc = seed;
            foreach (var b in buffer)
            {
                unchecked
                {
                    crc = (crc >> 8) ^ table[b ^ crc & 0xff];
                }
            }
            return crc;
        }

        private byte[] UInt32ToBigEndianBytes(UInt32 x)
        {
            return new byte[] {
                (byte)((x >> 24) & 0xff),
                (byte)((x >> 16) & 0xff),
                (byte)((x >> 8) & 0xff),
                (byte)(x & 0xff)
            };
        }
    }
}
