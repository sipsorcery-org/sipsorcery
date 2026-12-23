//-----------------------------------------------------------------------------
// Filename: SIPDigestNonces.cs
//
// Description: Issues the nonces for SIP digest challenges and makes sure that
// a response to one of them is only accepted once.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SIPSorcery.Sys;

namespace SIPSorcery.SIP.App
{
    /// <summary>
    /// A nonce carries the time it was issued and is signed, so nothing is stored for a challenge that's never
    /// answered. What's stored, until the nonce expires, is the highest nonce count accepted for each nonce that a
    /// request was authenticated with. Only somebody with an account's password can add to that.
    /// </summary>
    internal sealed class SIPDigestNonces
    {
        internal const int LIFETIME_MILLISECONDS = 120000;

        private const int CLEANUP_INTERVAL_MILLISECONDS = 10000;
        private const int TIME_LENGTH = 16;         // 8 bytes as hex.
        private const int RANDOM_LENGTH = 16;       // 8 bytes as hex.
        private const int SIGNATURE_LENGTH = 32;    // 16 bytes as hex.
        private const int SIGNED_LENGTH = TIME_LENGTH + RANDOM_LENGTH;

        private readonly byte[] m_key = new byte[32];
        private readonly Func<long> m_getMilliseconds;
        private readonly object m_lock = new object();
        private readonly Dictionary<string, UsedNonce> m_used = new Dictionary<string, UsedNonce>();
        private long m_nextCleanup;

        private readonly struct UsedNonce
        {
            public readonly long IssuedAt;
            public readonly uint HighestCount;

            public UsedNonce(long issuedAt, uint highestCount)
            {
                IssuedAt = issuedAt;
                HighestCount = highestCount;
            }
        }

        /// <param name="getMilliseconds">The clock to use. The default doesn't move when the system time is changed.</param>
        internal SIPDigestNonces(Func<long> getMilliseconds = null)
        {
            m_getMilliseconds = getMilliseconds ?? (() => (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency));
            Crypto.GetRandomBytes(m_key);
        }

        /// <summary>
        /// The number of used nonces that are being remembered.
        /// </summary>
        internal int UsedCount
        {
            get
            {
                lock (m_lock)
                {
                    return m_used.Count;
                }
            }
        }

        internal string Create()
        {
            var random = new byte[RANDOM_LENGTH / 2];
            Crypto.GetRandomBytes(random);

            var signed = m_getMilliseconds().ToString("x16", CultureInfo.InvariantCulture) + random.HexStr().ToLowerInvariant();
            return signed + Sign(signed);
        }

        /// <summary>
        /// Uses a nonce for one request. Call this only once the request's digest has been found to be correct,
        /// otherwise somebody without the password could use up a nonce.
        /// </summary>
        /// <param name="nonce">The nonce from the request.</param>
        /// <param name="nonceCount">The nonce count, if the digest covers it (qop=auth). Null if it doesn't, in which
        /// case the nonce is good for a single request.</param>
        /// <returns>False if the nonce wasn't issued here, has expired, or was already used with this nonce count or a
        /// higher one.</returns>
        internal bool TryUse(string nonce, uint? nonceCount)
        {
            if (!TryGetIssueTime(nonce, out var issuedAt))
            {
                return false;
            }

            lock (m_lock)
            {
                // Read inside the lock, so that a nonce the cleanup has removed is always seen as expired here.
                var now = m_getMilliseconds();

                if (now >= m_nextCleanup)
                {
                    foreach (var expired in m_used.Where(x => IsExpired(x.Value.IssuedAt, now)).Select(x => x.Key).ToList())
                    {
                        m_used.Remove(expired);
                    }

                    m_nextCleanup = now + CLEANUP_INTERVAL_MILLISECONDS;
                }

                if (IsExpired(issuedAt, now))
                {
                    return false;
                }

                if (m_used.TryGetValue(nonce, out var used) && (nonceCount == null || nonceCount <= used.HighestCount))
                {
                    return false;
                }

                m_used[nonce] = new UsedNonce(issuedAt, nonceCount ?? uint.MaxValue);
                return true;
            }
        }

        private static bool IsExpired(long issuedAt, long now) => now - issuedAt > LIFETIME_MILLISECONDS;

        private bool TryGetIssueTime(string nonce, out long issuedAt)
        {
            issuedAt = 0;

            if (nonce == null || nonce.Length != SIGNED_LENGTH + SIGNATURE_LENGTH)
            {
                return false;
            }

            var expected = Sign(nonce.Substring(0, SIGNED_LENGTH));
            int difference = 0;
            for (int i = 0; i < SIGNATURE_LENGTH; i++)
            {
                difference |= expected[i] ^ nonce[SIGNED_LENGTH + i];
            }

            return difference == 0 &&
                long.TryParse(nonce.Substring(0, TIME_LENGTH), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out issuedAt);
        }

        private string Sign(string value)
        {
            using (var hmac = new HMACSHA256(m_key))
            {
                return hmac.ComputeHash(Encoding.UTF8.GetBytes(value)).HexStr().ToLowerInvariant().Substring(0, SIGNATURE_LENGTH);
            }
        }
    }
}
