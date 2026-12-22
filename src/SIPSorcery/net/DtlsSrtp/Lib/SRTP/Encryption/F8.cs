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
using Org.BouncyCastle.Crypto.Parameters;
using System;
using System.Buffers;
using System.Buffers.Binary;
#if NET8_0_OR_GREATER
using Bytes = System.Span<byte>;
using ReadOnlyBytes = System.ReadOnlySpan<byte>;
#else
using Bytes = byte[];
using ReadOnlyBytes = byte[];
#endif


namespace SIPSorcery.Net.SharpSRTP.SRTP.Encryption
{
    internal static class F8
    {
        public const int BLOCK_SIZE = 16;

        /// <summary>
        /// The engine that turns a packet's IV into IV' = E(k_e XOR m, IV), with m = k_s || 0x55...55 (RFC 3711
        /// section 4.1.2.2). Its key is the same for every packet under one session key, so it is set once here
        /// instead of for each packet.
        /// </summary>
        /// <param name="k_e">The session encryption key.</param>
        /// <param name="k_s">The session salting key.</param>
        public static IBlockCipher CreateIvEngine(byte[] k_e, byte[] k_s)
        {
            var key = new byte[BLOCK_SIZE];
            key.AsSpan().Fill(0x55);
            k_s.CopyTo(key, 0);
            BinaryExtensions.Xor128(key, k_e);

            var engine = AES.CreateEngine();
            engine.Init(true, new KeyParameter(key));
            return engine;
        }

        /// <summary>Writes IV' for an RTP packet into <paramref name="iv"/>.</summary>
        /// <param name="ivEngine">The session's engine from <see cref="CreateIvEngine"/>.</param>
        public static void GenerateRtpMessageKeyIV(IBlockCipher ivEngine, ReadOnlySpan<byte> rtpPacket, uint ROC, Bytes iv)
        {
#if NET8_0_OR_GREATER
            Span<byte> rtpIV = stackalloc byte[BLOCK_SIZE];
#else
            var rtpIV = new byte[BLOCK_SIZE];
#endif
            GenerateRtpIV(rtpIV, rtpPacket, ROC);

            ivEngine.ProcessBlock(rtpIV, iv);
        }

        private static void GenerateRtpIV(Span<byte> iv, ReadOnlySpan<byte> rtpPacket, uint ROC)
        {
            iv[0] = 0;

            // M + PT + SEQ + TS + SSRC
            rtpPacket.Slice(1, 11).CopyTo(iv.Slice(1));

            // ROC (big-endian)
            BinaryPrimitives.WriteUInt32BigEndian(iv.Slice(12, 4), ROC);
        }

        /// <summary>Writes IV' for an RTCP packet into <paramref name="iv"/>.</summary>
        /// <param name="ivEngine">The session's engine from <see cref="CreateIvEngine"/>.</param>
        public static void GenerateRtcpMessageKeyIV(IBlockCipher ivEngine, ReadOnlySpan<byte> rtcpPacket, uint index, Bytes iv)
        {
#if NET8_0_OR_GREATER
            Span<byte> rtcpIV = stackalloc byte[BLOCK_SIZE];
#else
            var rtcpIV = new byte[BLOCK_SIZE];
#endif
            GenerateRtcpIV(rtcpIV, rtcpPacket, index);

            ivEngine.ProcessBlock(rtcpIV, iv);
        }

        private static void GenerateRtcpIV(Span<byte> iv, ReadOnlySpan<byte> rtcpPacket, uint index)
        {
            // 0..0
            iv.Slice(0, 4).Clear();

            // E + SRTCP index
            BinaryPrimitives.WriteUInt32BigEndian(iv.Slice(4, 4), index);

            // V + P + RC + PT + L + SSRC
            rtcpPacket.Slice(0, 8).CopyTo(iv.Slice(BLOCK_SIZE - 8, 8));
        }

        public static void Encrypt(IBlockCipher aes, ReadOnlySpan<byte> input, Span<byte> output, ReadOnlySpan<byte> iv)
        {
            int payloadSize = input.Length;
            int blockCount = (payloadSize + BLOCK_SIZE - 1) / BLOCK_SIZE;

            // the keystream, then one more block for the input of each block's encryption
            int ivOffset = blockCount * BLOCK_SIZE;
            byte[] cipher = ArrayPool<byte>.Shared.Rent(ivOffset + BLOCK_SIZE);

            try
            {
                int blockNo = 0;
                var iv2 = cipher.AsSpan(ivOffset, BLOCK_SIZE);
                for (uint j = 0; j < blockCount; j++)
                {
                    iv.CopyTo(iv2);

                    // IV' xor j
                    BinaryExtensions.Xor32(iv2.Slice(12, 4), j);

                    // IV' xor S(-1) xor j
                    if (blockNo > 0)
                    {
                        var previousBlockIndex = BLOCK_SIZE * (blockNo - 1);
                        BinaryExtensions.Xor128(iv2, cipher.AsSpan(previousBlockIndex + 0));
                    }

                    aes.ProcessBlock(cipher, ivOffset, cipher, BLOCK_SIZE * blockNo);
                    blockNo++;
                }

                BinaryExtensions.Xor(
                    input,
                    cipher.AsSpan(0, payloadSize),
                    output.Slice(0, payloadSize));
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(cipher);
            }
        }
    }
}
