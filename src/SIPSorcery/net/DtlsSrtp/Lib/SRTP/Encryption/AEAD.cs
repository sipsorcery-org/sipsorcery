// SharpSRTP
// Copyright (C) 2025 Lukas Volf
// 
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
// 
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
// 
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE 
// SOFTWARE.

using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Modes;
using Org.BouncyCastle.Crypto.Parameters;
using System;
using System.Buffers.Binary;
#if NET8_0_OR_GREATER
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using ArmAes = System.Runtime.Intrinsics.Arm.Aes;
using ReadOnlyBytes = System.ReadOnlySpan<byte>;
using Bytes = System.Span<byte>;
#else
using ReadOnlyBytes = System.ArraySegment<byte>;
using Bytes = System.ArraySegment<byte>;
#endif

namespace SIPSorcery.Net.SharpSRTP.SRTP.Encryption
{
    internal static class AEAD
    {
        public const int BLOCK_SIZE = 12;

        public static void Encrypt(IAeadBlockCipher engine, bool encrypt, ReadOnlyBytes input, Bytes output, byte[] iv, byte[] K_e, int N_tag, ReadOnlyBytes associatedData)
        {
            Encrypt(engine, encrypt, input, output, iv, new KeyParameter(K_e), N_tag, associatedData);
        }

        public static void Encrypt(IAeadBlockCipher engine, bool encrypt, ReadOnlyBytes input, Bytes output, byte[] iv, KeyParameter K_e, int N_tag, ReadOnlyBytes associatedData)
        {
            var parameters = new AeadParameters(K_e, N_tag << 3, iv);
            engine.Init(encrypt, parameters);

            engine.ProcessAadBytes(associatedData);

            int len = engine.ProcessBytes(input, output);

            // throws when the MAC fails to match
            engine.DoFinal(output.Slice(len));
        }

        /// <summary>Whether a decryption threw <paramref name="exception"/> because the packet isn't authentic.</summary>
        public static bool IsAuthenticationFailure(Exception exception)
        {
            return exception is InvalidCipherTextException;
        }

        public static void GenerateMessageKeyIV(ReadOnlySpan<byte> k_s, uint ssrc, ulong index, Span<byte> iv)
        {
            k_s.Slice(0, BLOCK_SIZE).CopyTo(iv);

            // XOR ssrc at offset 2 (3 bytes for 48-bit index)
            var ssrcSpan = iv.Slice(2, 4);
            BinaryPrimitives.WriteUInt32BigEndian(ssrcSpan,
                BinaryPrimitives.ReadUInt32BigEndian(ssrcSpan) ^ ssrc);

            // XOR index at offset 6 (6 bytes for 48-bit index)
            var indexSpan = iv.Slice(4, 8);
            BinaryPrimitives.WriteUInt64BigEndian(indexSpan,
                BinaryPrimitives.ReadUInt64BigEndian(indexSpan) ^ (index & 0x0000_FFFF_FFFF_FFFF));
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// GCM (NIST SP 800-38D) with a 96-bit IV, on a block cipher keyed once: the key schedule and the hash key stay
    /// between packets and nothing is allocated for them. <see cref="GcmBlockCipher"/> sets the key up again and
    /// allocates its state for every packet, and the platform's AES-GCM costs more for each call than the work of a
    /// packet of audio (OpenSSL and CryptoKit). GHASH multiplies with the CPU's carry-less multiplication, so it runs
    /// in constant time with no tables; where the CPU has none, <see cref="IsSupported"/> is false.
    /// </summary>
    internal sealed class GcmEngine
    {
        private const int BLOCK_SIZE = 16;

        /// <summary>The reduction constant of the bit-reflected field polynomial x^128 + x^7 + x^2 + x + 1.</summary>
        private const ulong REDUCTION = 0xC200_0000_0000_0000;

        public static bool IsSupported => Pclmulqdq.IsSupported || ArmAes.IsSupported;

        private readonly IBlockCipher _cipher;
        private readonly ulong _hashKeyLow;
        private readonly ulong _hashKeyHigh;
        private readonly int _tagSize;
        private readonly byte[] _lastIv = new byte[AEAD.BLOCK_SIZE];
        private bool _hasLastIv;

        /// <param name="cipher">A block cipher of 128-bit blocks, which this engine keys and keeps.</param>
        public GcmEngine(IBlockCipher cipher, byte[] key, int tagSize)
        {
            if (!IsSupported)
            {
                throw new PlatformNotSupportedException("no carry-less multiplication");
            }

            _cipher = cipher;
            _cipher.Init(true, new KeyParameter(key));
            Span<byte> hashKey = stackalloc byte[BLOCK_SIZE];
            _cipher.ProcessBlock(hashKey, hashKey);

            // The blocks are read byte-reversed, which reverses the order of their bits too, so a carry-less product
            // comes out shifted by one bit. H is kept multiplied by x to make up for it.
            var h = BinaryPrimitives.ReadUInt128BigEndian(hashKey);
            var carry = UInt128.Zero - (h >> 127);
            h = (h << 1) ^ (carry & new UInt128(REDUCTION, 1));
            _hashKeyLow = (ulong)h;
            _hashKeyHigh = (ulong)(h >> 64);
            _tagSize = tagSize;
        }

        /// <summary>
        /// Encrypts or decrypts in place or between buffers; the tag follows the ciphertext. A packet that isn't
        /// authentic throws <see cref="InvalidCipherTextException"/> before anything is written.
        /// </summary>
        public void Encrypt(bool encrypt, ReadOnlySpan<byte> input, Span<byte> output, ReadOnlySpan<byte> iv, ReadOnlySpan<byte> associatedData)
        {
            Span<byte> j0 = stackalloc byte[BLOCK_SIZE];
            iv.Slice(0, AEAD.BLOCK_SIZE).CopyTo(j0);
            j0[BLOCK_SIZE - 1] = 1;
            Span<byte> tag = stackalloc byte[BLOCK_SIZE];

            if (encrypt)
            {
                // the same check as GcmBlockCipher: a reused nonce gives the authentication key away
                if (_hasLastIv && iv.SequenceEqual(_lastIv))
                {
                    throw new ArgumentException("cannot reuse nonce for GCM encryption");
                }
                iv.CopyTo(_lastIv);
                _hasLastIv = true;

                var ciphertext = output.Slice(0, input.Length);
                Counter(j0, input, ciphertext);
                Tag(j0, associatedData, ciphertext, tag);
                tag.Slice(0, _tagSize).CopyTo(output.Slice(input.Length));
            }
            else
            {
                var length = input.Length - _tagSize;
                if (length < 0)
                {
                    throw new InvalidCipherTextException("data too short");
                }

                Tag(j0, associatedData, input.Slice(0, length), tag);
                if (!CryptographicOperations.FixedTimeEquals(tag.Slice(0, _tagSize), input.Slice(length, _tagSize)))
                {
                    throw new InvalidCipherTextException("mac check in GCM failed");
                }
                Counter(j0, input.Slice(0, length), output.Slice(0, length));
            }
        }

        /// <summary>GCTR from the block after J0: the counter is the last 32 bits, and wraps within them.</summary>
        private void Counter(ReadOnlySpan<byte> j0, ReadOnlySpan<byte> input, Span<byte> output)
        {
            Span<byte> counter = stackalloc byte[BLOCK_SIZE];
            Span<byte> keyStream = stackalloc byte[BLOCK_SIZE];
            j0.CopyTo(counter);
            var count = BinaryPrimitives.ReadUInt32BigEndian(j0.Slice(12));

            for (var offset = 0; offset < input.Length; offset += BLOCK_SIZE)
            {
                BinaryPrimitives.WriteUInt32BigEndian(counter.Slice(12), ++count);
                _cipher.ProcessBlock(counter, keyStream);
                var length = Math.Min(BLOCK_SIZE, input.Length - offset);
                BinaryExtensions.Xor(input.Slice(offset, length), keyStream.Slice(0, length), output.Slice(offset, length));
            }
        }

        /// <summary>The tag before truncation: GHASH of the associated data, the ciphertext and their lengths, masked with E(K, J0).</summary>
        private void Tag(ReadOnlySpan<byte> j0, ReadOnlySpan<byte> associatedData, ReadOnlySpan<byte> ciphertext, Span<byte> tag)
        {
            var state = Hash(UInt128.Zero, associatedData);
            state = Hash(state, ciphertext);
            state = Multiply(state ^ new UInt128((ulong)associatedData.Length * 8, (ulong)ciphertext.Length * 8));

            _cipher.ProcessBlock(j0, tag);
            Span<byte> hash = stackalloc byte[BLOCK_SIZE];
            BinaryPrimitives.WriteUInt128BigEndian(hash, state);
            BinaryExtensions.Xor128(tag, hash);
        }

        /// <summary>Folds <paramref name="data"/> into the hash, the last block padded with zeros.</summary>
        private UInt128 Hash(UInt128 state, ReadOnlySpan<byte> data)
        {
            var offset = 0;
            for (; offset <= data.Length - BLOCK_SIZE; offset += BLOCK_SIZE)
            {
                state = Multiply(state ^ BinaryPrimitives.ReadUInt128BigEndian(data.Slice(offset)));
            }
            if (offset < data.Length)
            {
                Span<byte> last = stackalloc byte[BLOCK_SIZE];
                last.Clear();
                data.Slice(offset).CopyTo(last);
                state = Multiply(state ^ BinaryPrimitives.ReadUInt128BigEndian(last));
            }
            return state;
        }

        /// <summary>
        /// X·H in GF(2^128), both bit-reflected: a Karatsuba product of three carry-less multiplications, then two folds
        /// of the low half by the reduction constant (Gueron and Kounavis, as in the GCM code of OpenSSL and Go).
        /// </summary>
        private UInt128 Multiply(UInt128 x)
        {
            var xLow = (ulong)x;
            var xHigh = (ulong)(x >> 64);
            var low = CarrylessMultiply(xLow, _hashKeyLow);
            var high = CarrylessMultiply(xHigh, _hashKeyHigh);
            var middle = CarrylessMultiply(xLow ^ xHigh, _hashKeyLow ^ _hashKeyHigh) ^ low ^ high;
            low ^= middle << 64;
            high ^= middle >> 64;

            low = ((low << 64) | (low >> 64)) ^ CarrylessMultiply(REDUCTION, (ulong)low);
            low = ((low << 64) | (low >> 64)) ^ CarrylessMultiply(REDUCTION, (ulong)low);
            return low ^ high;
        }

        private static UInt128 CarrylessMultiply(ulong a, ulong b)
        {
            Vector128<ulong> product;
            if (Pclmulqdq.IsSupported)
            {
                product = Pclmulqdq.CarrylessMultiply(Vector128.CreateScalarUnsafe(a), Vector128.CreateScalarUnsafe(b), 0x00);
            }
            else
            {
                product = ArmAes.PolynomialMultiplyWideningLower(Vector64.Create(a), Vector64.Create(b));
            }
            return new UInt128(product.GetElement(1), product.GetElement(0));
        }
    }
#endif
}
