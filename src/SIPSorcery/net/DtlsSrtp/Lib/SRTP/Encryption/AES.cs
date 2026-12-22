using Org.BouncyCastle.Crypto;
#if NET8_0_OR_GREATER
using Org.BouncyCastle.Crypto.Parameters;
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ArmAes = System.Runtime.Intrinsics.Arm.Aes;
#endif

namespace SIPSorcery.Net.SharpSRTP.SRTP.Encryption
{
    internal static class AES
    {
        /// <summary>
        /// The fastest AES engine for the CPU. BouncyCastle has one for the x86 AES instructions, but none for the
        /// Arm ones: there it falls back to lookup tables, ten times slower than <c>ArmAesEngine</c>.
        /// </summary>
        public static IBlockCipher CreateEngine()
        {
#if NET8_0_OR_GREATER
            if (ArmAes.IsSupported)
            {
                return new ArmAesEngine();
            }
#endif
            return AesUtilities.CreateEngine();
        }
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// AES encryption with the Arm AES instructions, the counterpart of BouncyCastle's AesEngine_X86. It only encrypts:
    /// the counter, F8, GCM and CCM modes and the key derivation don't use the inverse cipher.
    /// </summary>
    internal sealed class ArmAesEngine : IBlockCipher
    {
        private Vector128<byte>[] _roundKeys;

        public string AlgorithmName => "AES";

        public int GetBlockSize() => CTR.BLOCK_SIZE;

        public void Init(bool forEncryption, ICipherParameters parameters)
        {
            if (!forEncryption)
            {
                throw new NotSupportedException("The AES engine for SRTP only encrypts.");
            }

            _roundKeys = ExpandKey(((KeyParameter)parameters).GetKey());
        }

        public int ProcessBlock(byte[] inBuf, int inOff, byte[] outBuf, int outOff) =>
            ProcessBlock(inBuf.AsSpan(inOff), outBuf.AsSpan(outOff));

        public int ProcessBlock(ReadOnlySpan<byte> input, Span<byte> output)
        {
            var roundKeys = _roundKeys;
            var block = Vector128.Create(input);

            // AESE adds the round key before it substitutes and shifts, so the last key is added on its own
            for (var i = 0; i < roundKeys.Length - 2; i++)
            {
                block = ArmAes.MixColumns(ArmAes.Encrypt(block, roundKeys[i]));
            }
            block = ArmAes.Encrypt(block, roundKeys[roundKeys.Length - 2]) ^ roundKeys[roundKeys.Length - 1];

            block.CopyTo(output);
            return CTR.BLOCK_SIZE;
        }

        /// <summary>FIPS 197 section 5.2, on little endian words.</summary>
        private static Vector128<byte>[] ExpandKey(ReadOnlySpan<byte> key)
        {
            var keyWords = key.Length / sizeof(uint);
            var rounds = keyWords + 6;
            var roundKeys = new Vector128<byte>[rounds + 1];
            var words = MemoryMarshal.Cast<Vector128<byte>, uint>(roundKeys.AsSpan());
            MemoryMarshal.Cast<byte, uint>(key).CopyTo(words);

            var roundConstant = 1u;
            for (var i = keyWords; i < words.Length; i++)
            {
                var word = words[i - 1];
                if (i % keyWords == 0)
                {
                    word = SubWord(BitOperations.RotateRight(word, 8)) ^ roundConstant;
                    roundConstant = (roundConstant << 1) ^ ((roundConstant >> 7) * 0x11B);
                }
                else if (keyWords > 6 && i % keyWords == 4)
                {
                    word = SubWord(word);
                }
                words[i] = words[i - keyWords] ^ word;
            }

            return roundKeys;
        }

        /// <summary>The S-box on each byte: with four equal columns, AESE's row shift changes nothing.</summary>
        private static uint SubWord(uint word) =>
            ArmAes.Encrypt(Vector128.Create(word).AsByte(), Vector128<byte>.Zero).AsUInt32().ToScalar();
    }
#endif
}
