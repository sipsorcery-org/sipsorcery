//-----------------------------------------------------------------------------
// Filename: SIPDigestNoncesUnitTest.cs
//
// Description: Unit tests for the SIPDigestNonces class.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Linq;
using SIPSorcery.SIP.App;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPDigestNoncesUnitTest
    {
        private long _now = 5000;

        [Fact]
        public void Nonce_ExpiresWithoutAnotherChallengeBeingSent()
        {
            var nonces = new SIPDigestNonces(() => _now);
            var first = nonces.Create();
            var second = nonces.Create();

            _now += SIPDigestNonces.LIFETIME_MILLISECONDS;
            Assert.True(nonces.TryUse(first, 1));

            _now += 1;
            Assert.False(nonces.TryUse(first, 2));
            Assert.False(nonces.TryUse(second, 1));
        }

        [Fact]
        public void UsedNonces_AreForgottenOnlyOnceExpired()
        {
            var nonces = new SIPDigestNonces(() => _now);
            var used = Enumerable.Range(0, 100).Select(_ => nonces.Create()).ToList();
            Assert.All(used, x => Assert.True(nonces.TryUse(x, null)));
            Assert.Equal(100, nonces.UsedCount);

            // Cleanups run while the nonces are still valid.
            for (int i = 0; i < 4; i++)
            {
                _now += SIPDigestNonces.LIFETIME_MILLISECONDS / 4;
                Assert.All(used, x => Assert.False(nonces.TryUse(x, null)));
            }
            Assert.Equal(100, nonces.UsedCount);

            _now += SIPDigestNonces.LIFETIME_MILLISECONDS;
            Assert.True(nonces.TryUse(nonces.Create(), null));
            Assert.Equal(1, nonces.UsedCount);
            Assert.All(used, x => Assert.False(nonces.TryUse(x, null)));
        }

        [Fact]
        public void Nonce_FromAnotherInstanceOrMalformed_IsRefused()
        {
            var nonces = new SIPDigestNonces(() => _now);

            Assert.False(nonces.TryUse(new SIPDigestNonces(() => _now).Create(), 1));
            Assert.False(nonces.TryUse(null, 1));
            Assert.False(nonces.TryUse("", 1));
            Assert.False(nonces.TryUse(new string('z', nonces.Create().Length), 1));

            // A later issue time, with the signature of the original.
            var nonce = nonces.Create();
            Assert.False(nonces.TryUse("00000000ffffffff" + nonce.Substring(16), 1));
            Assert.True(nonces.TryUse(nonce, 1));
        }

        [Fact]
        public void DefaultClock_AcceptsAFreshNonce()
        {
            var nonces = new SIPDigestNonces();
            Assert.True(nonces.TryUse(nonces.Create(), 1));
        }
    }
}
