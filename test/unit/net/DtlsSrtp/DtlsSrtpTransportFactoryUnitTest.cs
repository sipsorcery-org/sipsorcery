//-----------------------------------------------------------------------------
// Filename: DtlsSrtpTransportFactoryUnitTest.cs
//
// Description: Tests for the DtlsSrtpTransport factory methods, which are how
// an application with its own socket gets a transport.
//
// History:
// 27 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tls.Crypto.Impl.BC;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class DtlsSrtpTransportFactoryUnitTest
    {
        private const int TIMEOUT_MILLISECONDS = 20000;

        private readonly ILogger logger;

        public DtlsSrtpTransportFactoryUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A server and a client complete a handshake with either type of key, see each other's certificates, and can
        /// exchange data and SRTP.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ServerAndClientCompleteHandshake(bool useRsa)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (serverCert, serverKey) = DtlsUtils.CreateSelfSignedTlsCert(new BcTlsCrypto(), useRsa);
            var (clientCert, clientKey) = DtlsUtils.CreateSelfSignedTlsCert(new BcTlsCrypto(), useRsa);

            var server = DtlsSrtpTransport.CreateServer(serverCert, serverKey);
            var client = DtlsSrtpTransport.CreateClient(clientCert, clientKey);
            server.TimeoutMilliseconds = TIMEOUT_MILLISECONDS;
            client.TimeoutMilliseconds = TIMEOUT_MILLISECONDS;

            Assert.False(server.IsClient);
            Assert.True(client.IsClient);

            server.OnDataReady += client.WriteToRecvStream;
            client.OnDataReady += server.WriteToRecvStream;

            string serverError = null, clientError = null;
            var serverHandshake = Task.Factory.StartNew(() => server.DoHandshake(out serverError), TaskCreationOptions.LongRunning);
            var clientHandshake = Task.Factory.StartNew(() => client.DoHandshake(out clientError), TaskCreationOptions.LongRunning);
            await Task.WhenAll(serverHandshake, clientHandshake);

            Assert.True(await serverHandshake, serverError);
            Assert.True(await clientHandshake, clientError);
            Assert.Equal(DtlsUtils.Fingerprint(clientCert).value, DtlsUtils.Fingerprint(server.GetRemoteCertificate()).value);
            Assert.Equal(DtlsUtils.Fingerprint(serverCert).value, DtlsUtils.Fingerprint(client.GetRemoteCertificate()).value);

            var message = Encoding.UTF8.GetBytes("hello");
            var buffer = new byte[DtlsSrtpTransport.MAXIMUM_MTU];
            client.Transport.Send(message, 0, message.Length);
            int received = server.Transport.Receive(buffer, 0, buffer.Length, TIMEOUT_MILLISECONDS);
            Assert.Equal("hello", Encoding.UTF8.GetString(buffer, 0, received));

            var rtp = new RTPPacket(160).GetBytes();
            var srtp = new byte[rtp.Length + 64];
            Buffer.BlockCopy(rtp, 0, srtp, 0, rtp.Length);
            Assert.Equal(0, client.ProtectRTP(srtp, rtp.Length, out int srtpLength));
            Assert.Equal(0, server.UnprotectRTP(srtp, srtpLength, out int rtpLength));
            Assert.Equal(rtp, srtp.AsSpan(0, rtpLength).ToArray());

            client.Close();
            server.Close();
        }

        /// <summary>
        /// A missing certificate or key is refused, as the DTLS peers would generate a certificate in its place and the
        /// remote peer would be shown one the application doesn't know about.
        /// </summary>
        [Fact]
        public void MissingCertificateOrKeyIsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (cert, key) = DtlsUtils.CreateSelfSignedTlsCert(new BcTlsCrypto());

            Assert.Throws<ArgumentNullException>("certificate", () => DtlsSrtpTransport.CreateServer(null, key));
            Assert.Throws<ArgumentNullException>("privateKey", () => DtlsSrtpTransport.CreateServer(cert, null));
            Assert.Throws<ArgumentNullException>("certificate", () => DtlsSrtpTransport.CreateClient(null, key));
            Assert.Throws<ArgumentNullException>("privateKey", () => DtlsSrtpTransport.CreateClient(cert, null));
        }

        /// <summary>
        /// A key that can't sign with RSA or ECDSA is refused up front, not when the handshake fails.
        /// </summary>
        [Fact]
        public void UnsupportedKeyIsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (cert, _) = DtlsUtils.CreateSelfSignedTlsCert(new BcTlsCrypto());
            var generator = new Ed25519KeyPairGenerator();
            generator.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
            var key = generator.GenerateKeyPair().Private;

            Assert.Throws<ArgumentException>("privateKey", () => DtlsSrtpTransport.CreateServer(cert, key));
            Assert.Throws<ArgumentException>("privateKey", () => DtlsSrtpTransport.CreateClient(cert, key));
        }
    }
}
