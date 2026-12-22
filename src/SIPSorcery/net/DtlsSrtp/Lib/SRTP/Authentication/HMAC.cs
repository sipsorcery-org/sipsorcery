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

using System;
using System.Security.Cryptography;
#if NET8_0_OR_GREATER
using HMac = System.Security.Cryptography.IncrementalHash;
using ReadOnlyBytes = System.ReadOnlySpan<byte>;
#else
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Macs;
using Org.BouncyCastle.Crypto.Parameters;
using ReadOnlyBytes = System.ArraySegment<byte>;
#endif

namespace SIPSorcery.Net.SharpSRTP.SRTP.Authentication
{
    /// <summary>
    /// HMAC-SHA1 with a key that is set once: on the platform's library, which uses the CPU's SHA instructions, where
    /// it can be given spans, otherwise on BouncyCastle. An <see cref="HMac"/> can only be used by one thread at a time.
    /// </summary>
    internal static class HMAC
    {
        private const int MAC_SIZE = 20;

        /// <remarks>
        /// The platform's hash holds a native handle. Nothing disposes of an SRTP context, as packets can still be in
        /// it when a call ends, so the handle is released by its finaliser.
        /// </remarks>
        public static HMac Create(byte[] key)
        {
#if NET8_0_OR_GREATER
            return HMac.CreateHMAC(HashAlgorithmName.SHA1, key);
#else
            var hmac = new HMac(new Sha1Digest());
            hmac.Init(new KeyParameter(key));
            return hmac;
#endif
        }

        /// <summary>Writes the authentication tag: as many of the first bytes of the HMAC as fit in <paramref name="tag"/>.</summary>
        public static void GenerateAuthTag(HMac hmac, ReadOnlyBytes payload, Span<byte> tag)
        {
#if NET8_0_OR_GREATER
            Span<byte> mac = stackalloc byte[MAC_SIZE];
            hmac.AppendData(payload);
            hmac.GetHashAndReset(mac);
#else
            var mac = new byte[MAC_SIZE];
            hmac.BlockUpdate(payload.Array, payload.Offset, payload.Count);
            hmac.DoFinal(mac, 0);
#endif
            mac.Slice(0, tag.Length).CopyTo(tag);
        }

        /// <summary>Whether <paramref name="tag"/> is the payload's authentication tag, in a time that doesn't depend on where they differ.</summary>
        public static bool VerifyAuthTag(HMac hmac, ReadOnlyBytes payload, ReadOnlySpan<byte> tag)
        {
            Span<byte> expected = stackalloc byte[MAC_SIZE];
            expected = expected.Slice(0, tag.Length);
            GenerateAuthTag(hmac, payload, expected);

            return CryptographicOperations.FixedTimeEquals(expected, tag);
        }
    }
}
