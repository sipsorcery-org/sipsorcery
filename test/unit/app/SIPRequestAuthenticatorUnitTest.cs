//-----------------------------------------------------------------------------
// Filename: SIPRequestAuthenticatorUnitTest.cs
//
// Description: Unit tests for the SIPRequestAuthenticator class. The main thing
// tested is that an Authorization header can't be used a second time, see
// GHSA-pf62-vx3j-7v5x.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Linq;
using System.Threading.Tasks;
using SIPSorcery.SIP.App;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPRequestAuthenticatorUnitTest
    {
        private const string USERNAME = "alice";
        private const string PASSWORD = "secret";
        private const string DOMAIN = "example.com";
        private const string REQUEST_URI = "sip:example.com";

        private class MockSIPAccount : ISIPAccount
        {
            public string ID => "1";
            public string SIPUsername => USERNAME;
            public string SIPPassword => PASSWORD;
            public string HA1Digest => null;
            public string SIPDomain => DOMAIN;
            public bool IsDisabled => false;
        }

        [Fact]
        public void Challenge_OffersQopAuth()
        {
            var challenge = GetChallenge();

            // RFC 3261 section 22.4 item 8 and the qop-options grammar in section 25.1, which needs the quotes.
            Assert.Equal("auth", challenge.Qop);
            Assert.Contains("qop=\"auth\"", challenge.ToString());
            Assert.DoesNotContain("stale", challenge.ToString());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ReplayedAuthorization_IsRefusedAsStale(bool useQop)
        {
            var authorization = GetAuthorization(GetChallenge().Nonce, useQop ? "1" : null);

            Assert.True(Authenticate(authorization, "sip:alice@10.0.0.1").Authenticated);

            var replay = Authenticate(authorization, "sip:mallory@203.0.113.9");

            Assert.False(replay.Authenticated);
            Assert.Equal(SIPResponseStatusCodesEnum.Unauthorised, replay.ErrorResponse);
            Assert.Contains("stale=true", replay.AuthenticationRequiredHeader.ToString());

            // The real user can carry on with the new nonce.
            var retry = GetAuthorization(replay.AuthenticationRequiredHeader.SIPDigest.Nonce, "1");
            Assert.True(Authenticate(retry, "sip:alice@10.0.0.1").Authenticated);
        }

        [Fact]
        public void NonceReusedWithHigherCount_IsAccepted()
        {
            var nonce = GetChallenge().Nonce;

            // The count is hexadecimal, RFC 2617 section 3.2.2.
            foreach (var count in new[] { "1", "2", "9", "a", "10", "1f" })
            {
                Assert.True(Authenticate(GetAuthorization(nonce, count)).Authenticated, $"nc {count}");
            }

            foreach (var count in new[] { "1", "a", "1f" })
            {
                Assert.False(Authenticate(GetAuthorization(nonce, count)).Authenticated, $"nc {count}");
            }

            Assert.True(Authenticate(GetAuthorization(nonce, "20")).Authenticated);
        }

        [Fact]
        public void NonceCountAddedToHeaderWithoutQop_IsRefused()
        {
            var authorization = GetAuthorization(GetChallenge().Nonce, null);
            Assert.True(Authenticate(authorization).Authenticated);

            // Without qop the count isn't covered by the digest, so an attacker can put any value in it.
            Assert.False(Authenticate(authorization + ",nc=00000005,cnonce=\"abc\"").Authenticated);
            Assert.False(Authenticate(authorization + ",nc=00000005,cnonce=\"abc\",qop=auth-int").Authenticated);
        }

        [Theory]
        [InlineData("00000000")]
        [InlineData("zz")]
        [InlineData("1")]
        public void NonceCountRewritten_IsRefused(string count)
        {
            var authorization = GetAuthorization(GetChallenge().Nonce, "1");
            Assert.True(Authenticate(authorization).Authenticated);

            Assert.False(Authenticate(authorization.Replace("nc=00000001", "nc=" + count)).Authenticated);
        }

        [Fact]
        public void NonceUsedWithQop_IsRefusedWithoutQop()
        {
            var nonce = GetChallenge().Nonce;
            Assert.True(Authenticate(GetAuthorization(nonce, "1")).Authenticated);
            Assert.False(Authenticate(GetAuthorization(nonce, null)).Authenticated);
        }

        [Fact]
        public void WrongPassword_IsNotStaleAndDoesNotUseTheNonce()
        {
            var nonce = GetChallenge().Nonce;

            var result = Authenticate(GetAuthorization(nonce, "1", "wrong"));

            Assert.False(result.Authenticated);
            // stale=true tells the client its password was right, RFC 2617 section 3.2.1.
            Assert.DoesNotContain("stale", result.AuthenticationRequiredHeader.ToString());
            Assert.True(Authenticate(GetAuthorization(nonce, "1")).Authenticated);
        }

        [Fact]
        public void NonceNotIssuedHere_IsRefused()
        {
            Assert.False(Authenticate(GetAuthorization("abc123", "1")).Authenticated);

            // The end of an issued nonce changed.
            var nonce = GetChallenge().Nonce;
            var altered = nonce.Substring(0, nonce.Length - 1) + (nonce.Last() == '0' ? '1' : '0');
            Assert.False(Authenticate(GetAuthorization(altered, "1")).Authenticated);
        }

        [Fact]
        public void SameAuthorizationAtTheSameTime_IsAcceptedOnce()
        {
            for (int i = 0; i < 50; i++)
            {
                var authorization = GetAuthorization(GetChallenge().Nonce, "1");
                int accepted = 0;

                Parallel.For(0, 8, _ =>
                {
                    if (Authenticate(authorization).Authenticated)
                    {
                        System.Threading.Interlocked.Increment(ref accepted);
                    }
                });

                Assert.Equal(1, accepted);
            }
        }

        private static SIPAuthorisationDigest GetChallenge() =>
            SIPRequestAuthenticator.AuthenticateSIPRequest(
                SIPEndPoint.Empty, SIPEndPoint.Empty, GetRequest("sip:alice@10.0.0.1"), new MockSIPAccount())
            .AuthenticationRequiredHeader.SIPDigest;

        /// <summary>
        /// Builds the header value without the library's own client code, so mistakes that the two sides share show up.
        /// </summary>
        private static string GetAuthorization(string nonce, string hexCount, string password = PASSWORD)
        {
            var ha1 = HTTPDigest.DigestCalcHA1(USERNAME, DOMAIN, password);
            var ha2 = HTTPDigest.DigestCalcHA2("REGISTER", REQUEST_URI);
            var start = $"Digest username=\"{USERNAME}\",realm=\"{DOMAIN}\",nonce=\"{nonce}\",uri=\"{REQUEST_URI}\"";

            if (hexCount == null)
            {
                return $"{start},response=\"{HTTPDigest.GetHashHex(DigestAlgorithmsEnum.MD5, $"{ha1}:{nonce}:{ha2}")}\"";
            }

            var nc = hexCount.PadLeft(8, '0');
            var response = HTTPDigest.GetHashHex(DigestAlgorithmsEnum.MD5, $"{ha1}:{nonce}:{nc}:0a4f113b:auth:{ha2}");
            return $"{start},response=\"{response}\",cnonce=\"0a4f113b\",nc={nc},qop=auth";
        }

        private static SIPRequest GetRequest(string contact)
        {
            var request = SIPRequest.GetRequest(SIPMethodsEnum.REGISTER, SIPURI.ParseSIPURI(REQUEST_URI));
            request.Header.Contact = SIPContactHeader.ParseContactHeader($"<{contact}>");
            return request;
        }

        private static SIPRequestAuthenticationResult Authenticate(string authorization, string contact = "sip:alice@10.0.0.1")
        {
            var request = GetRequest(contact);
            request.Header.AuthenticationHeaders.Add(
                SIPAuthenticationHeader.ParseSIPAuthenticationHeader(SIPAuthorisationHeadersEnum.Authorize, authorization));
            return SIPRequestAuthenticator.AuthenticateSIPRequest(
                SIPEndPoint.Empty, SIPEndPoint.Empty, request, new MockSIPAccount());
        }
    }
}
