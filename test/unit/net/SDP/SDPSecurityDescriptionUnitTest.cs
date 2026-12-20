using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.Extensions.Logging;
using Polyfills;
using SIPSorcery.SIP;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    /// <summary>This class contains parameterized unit tests for SDPSecurityDescription</summary>
    [Trait("Category", "unit")]
    public partial class SDPSecurityDescriptionUnitTest
    {
        private static string CRLF = "\r\n";
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SDPSecurityDescriptionUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public void ParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SDPSecurityDescription c1 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80  inline:WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz|2^20|1:4    FEC_ORDER=FEC_SRTP");
            Assert.Equal("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz|2^20|1:4 FEC_ORDER=FEC_SRTP", c1.ToString());
            Assert.Equal(SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz|2^20|1:4 FEC_ORDER=FEC_SRTP").ToString(), c1.ToString());
            Assert.Equal(SDPSecurityDescription.Parse(c1.ToString()).ToString(), c1.ToString());
            Assert.Equal(1u, c1.Tag);
            Assert.Equal(4u, c1.KeyParams[0].MkiLength);
            Assert.Equal(1u, c1.KeyParams[0].MkiValue);
            Assert.Equal(Math.Pow(2, 20), c1.KeyParams[0].LifeTime);
            Assert.Equal("2^20", c1.KeyParams[0].LifeTimeString);
            Assert.Equal("WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz", c1.KeyParams[0].KeySaltBase64);
            Assert.Equal("FEC_ORDER=FEC_SRTP", c1.SessionParam.ToString());

            SDPSecurityDescription c2 = SDPSecurityDescription.Parse("a=crypto:2 F8_128_HMAC_SHA1_80  inline:MTIzNDU2Nzg5QUJDREUwMTIzNDU2Nzg5QUJjZGVm|2^20|1:4;inline:QUJjZGVmMTIzNDU2Nzg5QUJDREUwMTIzNDU2Nzg5|2^20|2:4     FEC_ORDER=FEC_SRTP");
            Assert.Equal("a=crypto:2 F8_128_HMAC_SHA1_80 inline:MTIzNDU2Nzg5QUJDREUwMTIzNDU2Nzg5QUJjZGVm|2^20|1:4;inline:QUJjZGVmMTIzNDU2Nzg5QUJDREUwMTIzNDU2Nzg5|2^20|2:4 FEC_ORDER=FEC_SRTP", c2.ToString());
            Assert.Equal(2, c2.KeyParams.Count);
            Assert.Equal(2u, c2.Tag);
            Assert.Equal(4u, c2.KeyParams[0].MkiLength);
            Assert.Equal(1u, c2.KeyParams[0].MkiValue);
            Assert.Equal(4u, c2.KeyParams[1].MkiLength);
            Assert.Equal(2u, c2.KeyParams[1].MkiValue);
            Assert.Equal((ulong)Math.Pow(2, 20), c2.KeyParams[0].LifeTime);
            Assert.Equal("2^20", c2.KeyParams[0].LifeTimeString);
            Assert.Equal((ulong)Math.Pow(2, 20), c2.KeyParams[1].LifeTime);
            Assert.Equal("2^20", c2.KeyParams[1].LifeTimeString);
            Assert.Equal("MTIzNDU2Nzg5QUJDREUwMTIzNDU2Nzg5QUJjZGVm", c2.KeyParams[0].KeySaltBase64);
            Assert.Equal("QUJjZGVmMTIzNDU2Nzg5QUJDREUwMTIzNDU2Nzg5", c2.KeyParams[1].KeySaltBase64);
            Assert.Equal("FEC_ORDER=FEC_SRTP", c2.SessionParam.ToString());

            SDPSecurityDescription c3 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80  inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20|1:4");
            Assert.Equal("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20|1:4", c3.ToString());
            Assert.Equal(SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80  inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20|1:4").ToString(), c3.ToString());
            Assert.Equal(SDPSecurityDescription.Parse(c3.ToString()).ToString(), c3.ToString());
            Assert.Equal(1u, c3.Tag);
            Assert.Equal(4u, c3.KeyParams[0].MkiLength);
            Assert.Equal(1u, c3.KeyParams[0].MkiValue);
            Assert.Equal((ulong)Math.Pow(2, 20), c3.KeyParams[0].LifeTime);
            Assert.Equal("2^20", c3.KeyParams[0].LifeTimeString);
            Assert.Equal("PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR", c3.KeyParams[0].KeySaltBase64);
            Assert.Null(c3.SessionParam);

            // Simple inline key without optional parameters (RFC 4568 basic example)
            SDPSecurityDescription c4 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR");
            Assert.Equal("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR", c4.ToString());
            Assert.Equal(1u, c4.Tag);
            Assert.Equal(0u, c4.KeyParams[0].MkiLength);
            Assert.Equal(0u, c4.KeyParams[0].MkiValue);
            Assert.Equal(0ul, c4.KeyParams[0].LifeTime);
            Assert.Null(c4.KeyParams[0].LifeTimeString);
            Assert.Null(c4.SessionParam);

            // Lifetime without MKI
            SDPSecurityDescription c5 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20");
            Assert.Equal("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20", c5.ToString());
            Assert.Equal((ulong)Math.Pow(2, 20), c5.KeyParams[0].LifeTime);
            Assert.Equal("2^20", c5.KeyParams[0].LifeTimeString);
            Assert.Equal(0u, c5.KeyParams[0].MkiLength);

            // MKI without lifetime
            SDPSecurityDescription c6 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|1:32");
            Assert.Equal("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|1:32", c6.ToString());
            Assert.Equal(32u, c6.KeyParams[0].MkiLength);
            Assert.Equal(1u, c6.KeyParams[0].MkiValue);
            Assert.Equal(0ul, c6.KeyParams[0].LifeTime);

            // AES_256_CM_HMAC_SHA1_80 crypto suite
            SDPSecurityDescription c7 = SDPSecurityDescription.Parse("a=crypto:1 AES_256_CM_HMAC_SHA1_80 inline:d0RmdmcmVCspeEc3QGZiNWpVLFJhQX1cfHAwJSoj/Jl+xZQ4qrEUAzDN67dOAQ==");
            Assert.Equal(SDPSecurityDescription.CryptoSuites.AES_256_CM_HMAC_SHA1_80, c7.CryptoSuite);
            Assert.NotNull(c7.KeyParams[0].Key);
            Assert.NotNull(c7.KeyParams[0].Salt);

            // AEAD_AES_256_GCM crypto suite (different salt offset) - needs 32 byte key + 12 byte salt = 44 bytes
            SDPSecurityDescription c8 = SDPSecurityDescription.Parse("a=crypto:1 AEAD_AES_256_GCM inline:d0RmdmcmVCspeEc3QGZiNWpVLFJhQX1cfHAwJSoj/Jl+xZQ4qrEUAzDN67dOAUm8tQ==");
            Assert.Equal(SDPSecurityDescription.CryptoSuites.AEAD_AES_256_GCM, c8.CryptoSuite);
            Assert.NotNull(c8.KeyParams[0].Key);
            Assert.Equal(32, c8.KeyParams[0].Key.Length);
            Assert.NotNull(c8.KeyParams[0].Salt);
            Assert.Equal(12, c8.KeyParams[0].Salt.Length);

            // Numeric lifetime format (instead of 2^n)
            SDPSecurityDescription c9 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|1048576");
            Assert.Equal((ulong)Math.Pow(2, 20), c9.KeyParams[0].LifeTime);

            // Different session parameters - KDR
            SDPSecurityDescription c10 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR KDR=10");
            Assert.NotNull(c10.SessionParam);
            Assert.Equal(SDPSecurityDescription.SessionParameter.SrtpSessionParams.kdr, c10.SessionParam.SrtpSessionParam);
            Assert.Equal(10ul, c10.SessionParam.Kdr);

            // Different session parameters - WSH
            SDPSecurityDescription c11 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR WSH=128");
            Assert.NotNull(c11.SessionParam);
            Assert.Equal(SDPSecurityDescription.SessionParameter.SrtpSessionParams.wsh, c11.SessionParam.SrtpSessionParam);
            Assert.Equal(128ul, c11.SessionParam.Wsh);

            // Different session parameters - UNENCRYPTED_SRTP
            SDPSecurityDescription c12 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR UNENCRYPTED_SRTP");
            Assert.NotNull(c12.SessionParam);
            Assert.Equal(SDPSecurityDescription.SessionParameter.SrtpSessionParams.UNENCRYPTED_SRTP, c12.SessionParam.SrtpSessionParam);

            // Different session parameters - UNENCRYPTED_SRTCP
            SDPSecurityDescription c13 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR UNENCRYPTED_SRTCP");
            Assert.NotNull(c13.SessionParam);
            Assert.Equal(SDPSecurityDescription.SessionParameter.SrtpSessionParams.UNENCRYPTED_SRTCP, c13.SessionParam.SrtpSessionParam);

            // Different session parameters - UNAUTHENTICATED_SRTP
            SDPSecurityDescription c14 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR UNAUTHENTICATED_SRTP");
            Assert.NotNull(c14.SessionParam);
            Assert.Equal(SDPSecurityDescription.SessionParameter.SrtpSessionParams.UNAUTHENTICATED_SRTP, c14.SessionParam.SrtpSessionParam);

            // High tag value (edge case)
            SDPSecurityDescription c15 = SDPSecurityDescription.Parse("a=crypto:999999999 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR");
            Assert.Equal(999999999u, c15.Tag);

            // Different lifetime exponents
            SDPSecurityDescription c16 = SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^48");
            Assert.Equal((ulong)Math.Pow(2, 48), c16.KeyParams[0].LifeTime);
            Assert.Equal("2^48", c16.KeyParams[0].LifeTimeString);

            // AES_192_CM_HMAC_SHA1_80 crypto suite
            SDPSecurityDescription c17 = SDPSecurityDescription.Parse("a=crypto:1 AES_192_CM_HMAC_SHA1_80 inline:0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123");
            Assert.Equal(SDPSecurityDescription.CryptoSuites.AES_192_CM_HMAC_SHA1_80, c17.CryptoSuite);

            Assert.Null(SDPSecurityDescription.Parse(null));
            Assert.Null(SDPSecurityDescription.Parse(""));

            Assert.Throws<FormatException>(() => SDPSecurityDescription.Parse("inline:MTIzNDU2Nzg5QUJDREUwMTIzNDU2Nzg5QUJjZGVm|2^20|1:4;inline:QUJjZGVmMTIzNDU2Nzg5QUJDREUwMTIzNDU2Nzg5|2^20|2:4"));
            Assert.Throws<FormatException>(() => SDPSecurityDescription.Parse("a=crypto: AES_CM_128_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20|1:4"));
            Assert.Throws<FormatException>(() => SDPSecurityDescription.Parse("a=crypto:1  inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20|1:4"));
            Assert.Throws<FormatException>(() => SDPSecurityDescription.Parse("a=crypto:1 AES_CM_128_HMAC_SHA1_80 "));
            Assert.Throws<FormatException>(() => SDPSecurityDescription.Parse("a=crypto:1 AES_CM_HMAC_SHA1_80 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20|1:4"));
            Assert.Throws<FormatException>(() => SDPSecurityDescription.Parse("a=crypto:1 1 inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR|2^20|1:4"));
        }

        /// <summary>
        /// Each supported suite extracts the exact key and salt from both parser overloads.
        /// </summary>
        [Theory]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80, 16, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32, 16, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.F8_128_HMAC_SHA1_80, 16, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AEAD_AES_128_GCM, 16, 12)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AEAD_AES_256_GCM, 32, 12)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_192_CM_HMAC_SHA1_80, 24, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_192_CM_HMAC_SHA1_32, 24, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_192_HMAC_SHA1_80, 24, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_192_HMAC_SHA1_32, 24, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_256_CM_HMAC_SHA1_80, 32, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_256_CM_HMAC_SHA1_32, 32, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_256_HMAC_SHA1_80, 32, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_256_HMAC_SHA1_32, 32, 14)]
        public void KeyParameterTryParse_SupportedSuite_DecodesExactKeyAndSalt(
            SDPSecurityDescription.CryptoSuites suite, int keyLength, int saltLength)
        {
            // Arrange

            var material = Enumerable.Range(0, keyLength + saltLength).Select(value => (byte)value).ToArray();
            var keyText = "inline:" + Convert.ToBase64String(material);

            // Act

            var parsedString = SDPSecurityDescription.KeyParameter.TryParse(keyText, out var fromString, suite);
            var parsedSpan = SDPSecurityDescription.KeyParameter.TryParse(keyText.AsSpan(), out var fromSpan, suite);

            // Assert

            Assert.True(parsedString);
            Assert.True(parsedSpan);
            Assert.Equal(material.Take(keyLength), fromString.Key);
            Assert.Equal(material.Skip(keyLength), fromString.Salt);
            Assert.Equal(fromString.Key, fromSpan.Key);
            Assert.Equal(fromString.Salt, fromSpan.Salt);
        }

        /// <summary>
        /// A new key parameter's master key and salt are the lengths the suite takes and random bytes, as RFC 4568
        /// section 6.1 asks: over 64 of them, bytes that aren't the letters A to Z turn up in both keys and salts
        /// (the chance of none is under (26/256)^768), no two keys are the same, and each one reads back from its
        /// a=crypto text.
        /// </summary>
        [Theory]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80, 16, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32, 16, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.F8_128_HMAC_SHA1_80, 16, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AEAD_AES_128_GCM, 16, 12)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AEAD_AES_256_GCM, 32, 12)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_192_CM_HMAC_SHA1_80, 24, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_192_CM_HMAC_SHA1_32, 24, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_192_HMAC_SHA1_80, 24, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_192_HMAC_SHA1_32, 24, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_256_CM_HMAC_SHA1_80, 32, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_256_CM_HMAC_SHA1_32, 32, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_256_HMAC_SHA1_80, 32, 14)]
        [InlineData(SDPSecurityDescription.CryptoSuites.AES_CM_256_HMAC_SHA1_32, 32, 14)]
        public void KeyParameterCreateNew_NewKeyAndSaltAreRandomBytes(
            SDPSecurityDescription.CryptoSuites suite, int keyLength, int saltLength)
        {
            var keys = new List<byte[]>();
            var salts = new List<byte[]>();

            for (int i = 0; i < 64; i++)
            {
                var keyParameter = SDPSecurityDescription.KeyParameter.CreateNew(suite);

                Assert.Equal(keyLength, keyParameter.Key.Length);
                Assert.Equal(saltLength, keyParameter.Salt.Length);
                Assert.True(SDPSecurityDescription.KeyParameter.TryParse(keyParameter.ToString(), out var parsed, suite));
                Assert.Equal(keyParameter.Key, parsed.Key);
                Assert.Equal(keyParameter.Salt, parsed.Salt);

                keys.Add(keyParameter.Key);
                salts.Add(keyParameter.Salt);
            }

            Assert.Contains(keys.SelectMany(x => x), b => b < 'A' || b > 'Z');
            Assert.Contains(salts.SelectMany(x => x), b => b < 'A' || b > 'Z');
            Assert.Equal(keys.Count, keys.Select(Convert.ToBase64String).Distinct().Count());
        }

        /// <summary>
        /// The parameterless key parameter has a new random key and salt of AES_CM_128_HMAC_SHA1_80's lengths, and
        /// a key and salt given to CreateNew are still used as their ASCII bytes. A suite without a known key
        /// length gets none.
        /// </summary>
        [Fact]
        public void KeyParameterCreateNew_GivenKeyAndSaltAreUsed()
        {
            var fresh = new SDPSecurityDescription.KeyParameter();
            var another = new SDPSecurityDescription.KeyParameter();
            var given = SDPSecurityDescription.KeyParameter.CreateNew(
                SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80, "0123456789abcdef", "0123456789abcd");

            Assert.Equal(16, fresh.Key.Length);
            Assert.Equal(14, fresh.Salt.Length);
            Assert.NotEqual(fresh.Key, another.Key);
            Assert.Equal(Encoding.ASCII.GetBytes("0123456789abcdef"), given.Key);
            Assert.Equal(Encoding.ASCII.GetBytes("0123456789abcd"), given.Salt);
            Assert.Null(SDPSecurityDescription.KeyParameter.CreateNew(SDPSecurityDescription.CryptoSuites.unknown));
        }

        /// <summary>
        /// Extra decoded bytes are still ignored, including inputs larger than stack scratch space.
        /// </summary>
        [Theory]
        [InlineData(31)]
        [InlineData(46)]
        [InlineData(63)]
        [InlineData(64)]
        [InlineData(65)]
        [InlineData(256)]
        [InlineData(4096)]
        public void KeyParameterTryParse_ExtraKeyMaterial_IgnoresTrailingBytes(int materialLength)
        {
            // Arrange

            var material = Enumerable.Range(0, materialLength).Select(value => (byte)(value % 256)).ToArray();
            var keyText = "inline:" + Convert.ToBase64String(material);

            // Act

            var parsed = SDPSecurityDescription.KeyParameter.TryParse(keyText.AsSpan(), out var keyParameter);

            // Assert

            Assert.True(parsed);
            Assert.Equal(material.Take(16), keyParameter.Key);
            Assert.Equal(material.Skip(16).Take(14), keyParameter.Salt);
        }

        /// <summary>
        /// Invalid suffixes reject partially decoded material on stack and pooled paths.
        /// </summary>
        [Theory]
        [InlineData(30, "!")]
        [InlineData(30, "=")]
        [InlineData(30, "A")]
        [InlineData(96, "!")]
        [InlineData(96, "=")]
        [InlineData(96, "A")]
        public void KeyParameterTryParse_InvalidBase64_ReturnsFalse(int materialLength, string invalidSuffix)
        {
            // Arrange

            var keyText = "inline:" + Convert.ToBase64String(new byte[materialLength]) + invalidSuffix;

            // Act

            var parsed = SDPSecurityDescription.KeyParameter.TryParse(keyText.AsSpan(), out var keyParameter);

            // Assert

            Assert.False(parsed);
            Assert.Null(keyParameter);
        }

        /// <summary>
        /// Valid Base64 must decode to enough bytes for both the key and salt.
        /// </summary>
        [Theory]
        [InlineData(1)]
        [InlineData(16)]
        [InlineData(29)]
        public void KeyParameterTryParse_ShortKeyMaterial_ReturnsFalse(int materialLength)
        {
            // Arrange

            var keyText = "inline:" + Convert.ToBase64String(new byte[materialLength]);

            // Act

            var parsed = SDPSecurityDescription.KeyParameter.TryParse(keyText.AsSpan(), out var keyParameter);

            // Assert

            Assert.False(parsed);
            Assert.Null(keyParameter);
        }

        /// <summary>
        /// Lifetime and MKI fields remain optional and retain support for either ordering.
        /// </summary>
        [Theory]
        [InlineData("", 0UL, 0U, 0U)]
        [InlineData("|2^20", 1048576UL, 0U, 0U)]
        [InlineData("|1:4", 0UL, 1U, 4U)]
        [InlineData("|2^20|1:4", 1048576UL, 1U, 4U)]
        [InlineData("|1:4|2^20", 1048576UL, 1U, 4U)]
        public void KeyParameterTryParse_OptionalFields_PreservesValues(
            string optionalFields, ulong expectedLifetime, uint expectedMkiValue, uint expectedMkiLength)
        {
            // Arrange

            const string base64 = "PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR";
            var keyText = "inline:" + base64 + optionalFields;

            // Act

            var parsed = SDPSecurityDescription.KeyParameter.TryParse(keyText.AsSpan(), out var keyParameter);

            // Assert

            Assert.True(parsed);
            Assert.Equal(base64, keyParameter.KeySaltBase64);
            Assert.Equal(expectedLifetime, keyParameter.LifeTime);
            Assert.Equal(expectedMkiValue, keyParameter.MkiValue);
            Assert.Equal(expectedMkiLength, keyParameter.MkiLength);
        }

        /// <summary>
        /// Undefined crypto suites cannot produce decoded key parameters.
        /// </summary>
        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(int.MaxValue)]
        public void KeyParameterTryParse_UnknownSuite_ReturnsFalse(int suite)
        {
            // Arrange

            const string keyText = "inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR";

            // Act

            var parsed = SDPSecurityDescription.KeyParameter.TryParse(
                keyText.AsSpan(), out var keyParameter, (SDPSecurityDescription.CryptoSuites)suite);

            // Assert

            Assert.False(parsed);
            Assert.Null(keyParameter);
        }

        [Fact]
        public void ParseCryptoSIPMessage()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipMsg =
                """
                INVITE sip:33@10.2.0.110:5061;transport=tls SIP/2.0
                Via: SIP/2.0/TLS 10.2.19.102:58179;rport;branch=z9hG4bKPj9893426a070f4c26ab494ceb746836a6
                Max-Forwards: 70
                From: <sip:a@10.2.0.110>;tag=b0d60b9dda9043818dea1f0e8ff9667c
                To: <sip:33@10.2.0.110>
                Contact: <sip:a@10.2.19.102:58179;ob>
                Call-ID: 6410bc5eb6724efd8717831ac2af5c35
                CSeq: 9941 INVITE
                Allow: PRACK, INVITE, ACK, BYE, CANCEL, UPDATE, INFO, SUBSCRIBE, NOTIFY, REFER, MESSAGE, OPTIONS
                Supported: replaces, 100rel, timer, norefersub
                Session-Expires: 1800
                Min-SE: 90
                User-Agent: MicroSIP/3.19.8
                Content-Type: application/sdp
                Content-Length:   720

                v=0
                o=- 3784977145 3784977145 IN IP4 10.2.19.102
                s=pjmedia
                b=AS:84
                t=0 0
                a=X-nat:0
                m=audio 4000 RTP/AVP 8 0 101
                c=IN IP4 10.2.19.102
                b=TIAS:64000
                a=rtcp:4001 IN IP4 10.2.19.102
                a=sendrecv
                a=rtpmap:8 PCMA/8000
                a=rtpmap:0 PCMU/8000
                a=rtpmap:101 telephone-event/8000
                a=fmtp:101 0-16
                a=ssrc:370289018 cname:089912e5446c1847
                a=crypto:1 AES_256_CM_HMAC_SHA1_80 inline:i/aQZXuTQXF8NcIPG/8ClKLXjzJZiZkFqNerJJaWtX9ShjuamMQgFocXUEkWCQ==
                a=crypto:2 AES_256_CM_HMAC_SHA1_32 inline:WEXYOzOomH16+KpVRc8RKHkGUEW6DdvYHWSFKePVy9RzC5DB2Ciw+4t9huV8KA==
                a=crypto:3 AES_CM_128_HMAC_SHA1_80 inline:6wGxadTFLGO9iKPSC8XfRQsOFDRFgJdmpBfdWp9r
                a=crypto:4 AES_CM_128_HMAC_SHA1_32 inline:SdihJallj5frjwWc5yeXbMZlJSLlS+o2bkH3Jsle
                """.ReplaceLineEndings(CRLF);

            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(Encoding.UTF8.GetBytes(sipMsg), null, null);
            Assert.True(sipMessageBuffer != null, "The SIP message not parsed correctly.");
            SIPRequest sipRequest = SIPRequest.ParseSIPRequest(sipMessageBuffer);
            Assert.Equal(SIPMethodsEnum.INVITE, sipRequest.Method);
            Assert.Equal(SIPProtocolsEnum.tls, sipRequest.URI.Protocol);

            SDP sdp = SDP.ParseSDPDescription(sipRequest.Body);
            Assert.NotNull(sdp);
            //Assert.Equal("10.2.19.102", sdp.Connection.ConnectionAddress);
            Assert.Equal("-", sdp.Username);
            Assert.Equal("pjmedia", sdp.SessionName);
            Assert.Equal(SDPMediaTypesEnum.audio, sdp.Media[0].Media);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, sdp.Media[0].MediaStreamStatus);

            Assert.NotEmpty(sdp.Media[0].SecurityDescriptions);
            Assert.Equal("10.2.19.102", sdp.Media[0].Connection.ConnectionAddress);
            Assert.Equal(SDPSecurityDescription.CryptoSuites.AES_256_CM_HMAC_SHA1_80, sdp.Media[0].SecurityDescriptions[0].CryptoSuite);
            Assert.NotEmpty(sdp.Media[0].SecurityDescriptions[0].KeyParams);
            Assert.Null(sdp.Media[0].SecurityDescriptions[0].SessionParam);
            Assert.Equal(SDPSecurityDescription.CryptoSuites.AES_256_CM_HMAC_SHA1_32, sdp.Media[0].SecurityDescriptions[1].CryptoSuite);
            Assert.Equal(2u, sdp.Media[0].SecurityDescriptions[1].Tag);
            Assert.Equal(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80, sdp.Media[0].SecurityDescriptions[2].CryptoSuite);
            Assert.Equal("6wGxadTFLGO9iKPSC8XfRQsOFDRFgJdmpBfdWp9r", sdp.Media[0].SecurityDescriptions[2].KeyParams[0].KeySaltBase64);
            Assert.Equal(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32, sdp.Media[0].SecurityDescriptions[3].CryptoSuite);
            Assert.Equal("SdihJallj5frjwWc5yeXbMZlJSLlS+o2bkH3Jsle", sdp.Media[0].SecurityDescriptions[3].KeyParams[0].KeySaltBase64);
        }
    }
}
