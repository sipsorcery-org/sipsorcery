//-----------------------------------------------------------------------------
// Filename: RtpIceChannelTlsCertificateUnitTest.cs
//
// Description: Unit tests for the check of the certificate a STUN or TURN
// server presents over TLS (stuns: and turns:). By default the certificate has
// to be valid for the host name in the server's URI and chain to a trusted root;
// an application can supply its own check, for a test server's self signed
// certificate.
//
// The server here is a STUN server over TLS on loopback with a self signed
// certificate. STUNS and TURNS share the one TLS path in RtpIceChannel, and a
// STUN binding request needs no credentials.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpIceChannelTlsCertificateUnitTest
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public RtpIceChannelTlsCertificateUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A server whose certificate doesn't chain to a trusted root is refused: the channel sends it
        /// nothing, and the server fails without giving a candidate. Until December 2026 any certificate
        /// was accepted, so anyone on the path could stand in for the TURN server.
        /// </summary>
        [Fact]
        public async Task UntrustedCertificateIsRefusedByDefault()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var certificate = CreateCertificate(dnsName: null, ipAddress: IPAddress.Loopback))
            using (var server = new TlsStunServer(certificate, logger))
            {
                var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, IceServers(server.Port));

                try
                {
                    var gathered = WhenGatheringCompletes(channel);
                    channel.StartGathering();

                    Assert.True(await Completes(gathered), "Gathering didn't complete.");

                    var iceServer = Assert.Single(channel._gatherer.Resolver.IceServers.Values);
                    Assert.NotEqual(SocketError.Success, iceServer.Error);
                    Assert.Null(iceServer.ServerReflexiveEndPoint);
                    Assert.False(server.BindingRequest.Task.IsCompleted, "A request was sent to a server whose certificate was refused.");
                }
                finally
                {
                    channel.Close("normal");
                }
            }

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// The application's callback decides instead of the default check. It's given what's wrong with
        /// the certificate, and a test server's self signed one it accepts works as before.
        /// </summary>
        [Fact]
        public async Task UntrustedCertificateIsAcceptedByTheApplicationsCallback()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var certificate = CreateCertificate(dnsName: null, ipAddress: IPAddress.Loopback))
            using (var server = new TlsStunServer(certificate, logger))
            {
                SslPolicyErrors? errorsSeen = null;
                string subjectSeen = null;
                RemoteCertificateValidationCallback accept = (sender, cert, chain, errors) =>
                {
                    errorsSeen = errors;
                    subjectSeen = cert?.Subject;
                    return true;
                };

                var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, IceServers(server.Port),
                    RTCIceTransportPolicy.all, false, 0, null, accept);

                try
                {
                    var gathered = WhenGatheringCompletes(channel);
                    channel.StartGathering();

                    Assert.True(await Completes(server.BindingRequest.Task), "No request reached the server over TLS.");
                    Assert.True(await Completes(gathered), "Gathering didn't complete.");

                    Assert.NotNull(errorsSeen);
                    Assert.True(errorsSeen.Value.HasFlag(SslPolicyErrors.RemoteCertificateChainErrors), $"The callback was given {errorsSeen}.");
                    Assert.Equal(certificate.Subject, subjectSeen);

                    var iceServer = Assert.Single(channel._gatherer.Resolver.IceServers.Values);
                    Assert.Equal(SocketError.Success, iceServer.Error);
                    Assert.Equal(TlsStunServer.MappedEndPoint, iceServer.ServerReflexiveEndPoint);
                }
                finally
                {
                    channel.Close("normal");
                }
            }

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// The certificate is checked against the host name in the server's URI: one for another host is
        /// a name mismatch, which the default check refuses as well.
        /// </summary>
        [Fact]
        public async Task CertificateForAnotherHostIsANameMismatch()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var certificate = CreateCertificate(dnsName: "turn.example.com", ipAddress: null))
            using (var server = new TlsStunServer(certificate, logger))
            {
                var errorsSeen = new TaskCompletionSource<SslPolicyErrors>(TaskCreationOptions.RunContinuationsAsynchronously);
                RemoteCertificateValidationCallback refuse = (sender, cert, chain, errors) =>
                {
                    errorsSeen.TrySetResult(errors);
                    return false;
                };

                var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, IceServers(server.Port),
                    RTCIceTransportPolicy.all, false, 0, null, refuse);

                try
                {
                    var gathered = WhenGatheringCompletes(channel);
                    channel.StartGathering();

                    Assert.True(await Completes(errorsSeen.Task), "The certificate wasn't checked.");
                    var errors = await errorsSeen.Task;
                    Assert.True(errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch), $"The callback was given {errors}.");
                    Assert.False(IceServerConnections.IsIceServerCertificateValid(null, certificate, errors));

                    Assert.True(await Completes(gathered), "Gathering didn't complete.");
                    Assert.NotEqual(SocketError.Success, Assert.Single(channel._gatherer.Resolver.IceServers.Values).Error);
                    Assert.False(server.BindingRequest.Task.IsCompleted, "A request was sent to a server whose certificate was refused.");
                }
                finally
                {
                    channel.Close("normal");
                }
            }

            logger.LogDebug("Test complete.");
        }

        /// <summary>
        /// A TLS handshake that takes longer than the 1.25 s an ICE server has to answer its 25 requests
        /// is waited for: the one request waits for the connection, and no more are sent, or counted, till
        /// it's made.
        /// </summary>
        [Fact]
        public async Task ASlowHandshakeIsWaitedFor()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var certificate = CreateCertificate(dnsName: null, ipAddress: IPAddress.Loopback))
            using (var server = new TlsStunServer(certificate, logger))
            using (var finishHandshake = new ManualResetEventSlim(false))
            {
                var channel = new RtpIceChannel(IPAddress.Loopback, RTCIceComponent.rtp, IceServers(server.Port),
                    RTCIceTransportPolicy.all, false, 0, null, (sender, cert, chain, errors) => finishHandshake.Wait(Timeout));

                try
                {
                    var gathered = WhenGatheringCompletes(channel);
                    channel.StartGathering();

                    await Task.Delay(TimeSpan.FromSeconds(2));

                    var iceServer = Assert.Single(channel._gatherer.Resolver.IceServers.Values);
                    Assert.Equal(SocketError.Success, iceServer.Error);
                    Assert.Equal(1, iceServer.OutstandingRequestsSent);
                    Assert.False(gathered.IsCompleted, "Gathering didn't wait for the handshake.");

                    finishHandshake.Set();

                    Assert.True(await Completes(gathered), "Gathering didn't complete.");
                    Assert.Equal(SocketError.Success, iceServer.Error);
                    Assert.Equal(TlsStunServer.MappedEndPoint, iceServer.ServerReflexiveEndPoint);
                }
                finally
                {
                    finishHandshake.Set();
                    channel.Close("normal");
                }
            }
        }

        /// <summary>
        /// The default check accepts a certificate with no errors, and nothing else.
        /// </summary>
        [Theory]
        [InlineData(SslPolicyErrors.None, true)]
        [InlineData(SslPolicyErrors.RemoteCertificateChainErrors, false)]
        [InlineData(SslPolicyErrors.RemoteCertificateNameMismatch, false)]
        [InlineData(SslPolicyErrors.RemoteCertificateNotAvailable, false)]
        [InlineData(SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch, false)]
        public void DefaultCheckAcceptsOnlyNoErrors(SslPolicyErrors errors, bool expected)
        {
            var uri = new STUNUri(STUNSchemesEnum.turns, "turn.example.com", 5349);
            Assert.Equal(expected, IceServerConnections.IsIceServerCertificateValid(uri, null, errors));
        }

        /// <summary>
        /// A peer connection gives its ICE channel the callback in <see cref="RTCConfiguration.X_IceServerCertificateValidation"/>.
        /// </summary>
        [Fact]
        public async Task PeerConnectionUsesTheConfigurationsCallback()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var certificate = CreateCertificate(dnsName: null, ipAddress: IPAddress.Loopback))
            using (var server = new TlsStunServer(certificate, logger))
            {
                int calls = 0;
                var pc = new RTCPeerConnection(new RTCConfiguration
                {
                    X_BindAddress = IPAddress.Loopback,
                    iceServers = IceServers(server.Port),
                    X_IceServerCertificateValidation = (sender, cert, chain, errors) =>
                    {
                        Interlocked.Increment(ref calls);
                        return true;
                    }
                });

                try
                {
                    Assert.True(await Completes(server.BindingRequest.Task), "No request reached the server over TLS.");
                    Assert.Equal(1, calls);
                }
                finally
                {
                    pc.close();
                }
            }

            logger.LogDebug("Test complete.");
        }

        private static List<RTCIceServer> IceServers(int port) =>
            new List<RTCIceServer> { new RTCIceServer { urls = $"stuns:127.0.0.1:{port}" } };

        private static Task WhenGatheringCompletes(RtpIceChannel channel)
        {
            var completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            channel.OnIceGatheringStateChange += (state) =>
            {
                if (state == RTCIceGatheringState.complete)
                {
                    completed.TrySetResult(true);
                }
            };
            return completed.Task;
        }

        private static async Task<bool> Completes(Task task) =>
            await Task.WhenAny(task, Task.Delay(Timeout)).ConfigureAwait(false) == task;

        /// <summary>
        /// Creates a throwaway self signed certificate usable as a TLS server certificate, for a host
        /// name, an IP address, or both.
        /// </summary>
        internal static X509Certificate2 CreateCertificate(string dnsName, IPAddress ipAddress)
        {
            string commonName = dnsName ?? ipAddress?.ToString() ??
                throw new ArgumentException("A certificate needs a host name, an IP address, or both.");

            using (var key = RSA.Create(2048))
            {
                var request = new CertificateRequest($"CN={commonName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

                var subjectAlternativeName = new SubjectAlternativeNameBuilder();
                if (dnsName != null)
                {
                    subjectAlternativeName.AddDnsName(dnsName);
                }
                if (ipAddress != null)
                {
                    subjectAlternativeName.AddIpAddress(ipAddress);
                }
                request.CertificateExtensions.Add(subjectAlternativeName.Build());

                var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

                // A certificate created in memory holds its private key in an ephemeral key set, which
                // the Windows TLS stack won't use to serve a handshake. The PKCS#12 round trip gives back
                // one whose key is usable on every platform.
#if NET9_0_OR_GREATER
                return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
#else
                return new X509Certificate2(certificate.Export(X509ContentType.Pkcs12));
#endif
            }
        }

        /// <summary>
        /// A STUN server over TLS for one connection. It answers a binding request with a mapped address
        /// of its own choosing, so a response that reached the channel can be told apart.
        /// </summary>
        private sealed class TlsStunServer : IDisposable
        {
            public static readonly IPEndPoint MappedEndPoint = new IPEndPoint(IPAddress.Parse("203.0.113.7"), 40000);

            private readonly TcpListener _listener;
            private readonly X509Certificate2 _certificate;
            private readonly Microsoft.Extensions.Logging.ILogger _logger;
            private readonly CancellationTokenSource _cts = new CancellationTokenSource();
            private TcpClient _client;

            public readonly TaskCompletionSource<STUNMessage> BindingRequest =
                new TaskCompletionSource<STUNMessage>(TaskCreationOptions.RunContinuationsAsynchronously);

            public int Port { get; }

            public TlsStunServer(X509Certificate2 certificate, Microsoft.Extensions.Logging.ILogger logger)
            {
                _certificate = certificate;
                _logger = logger;
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                _ = ServeAsync();
            }

            private async Task ServeAsync()
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    Volatile.Write(ref _client, client);

                    using (var ssl = new SslStream(client.GetStream(), false))
                    {
                        await ssl.AuthenticateAsServerAsync(_certificate).ConfigureAwait(false);

                        var header = await ReadExactlyAsync(ssl, STUNHeader.STUN_HEADER_LENGTH).ConfigureAwait(false);
                        if (header == null)
                        {
                            return;
                        }

                        int bodyLength = (header[2] << 8) | header[3];
                        var body = await ReadExactlyAsync(ssl, bodyLength).ConfigureAwait(false);
                        if (body == null)
                        {
                            return;
                        }

                        var message = new byte[header.Length + body.Length];
                        Buffer.BlockCopy(header, 0, message, 0, header.Length);
                        Buffer.BlockCopy(body, 0, message, header.Length, body.Length);
                        var request = STUNMessage.ParseSTUNMessage(message, message.Length);

                        var response = new STUNMessage(STUNMessageTypesEnum.BindingSuccessResponse);
                        response.Header.TransactionId = request.Header.TransactionId;
                        response.AddXORMappedAddressAttribute(MappedEndPoint.Address, MappedEndPoint.Port);
                        var responseBytes = response.ToByteBuffer(null, false);
                        await ssl.WriteAsync(responseBytes, 0, responseBytes.Length).ConfigureAwait(false);

                        BindingRequest.TrySetResult(request);

                        // Holds the connection, as a server would, until the client goes.
                        await ReadExactlyAsync(ssl, 1).ConfigureAwait(false);
                    }
                }
                // A client that refuses the certificate ends the handshake, or the connection, here. Dispose
                // ends an accept or a read that's still waiting.
                catch (AuthenticationException excp)
                {
                    LogStopped(excp);
                }
                catch (IOException excp)
                {
                    LogStopped(excp);
                }
                catch (SocketException excp)
                {
                    LogStopped(excp);
                }
                catch (ObjectDisposedException excp)
                {
                    LogStopped(excp);
                }
                catch (OperationCanceledException excp)
                {
                    LogStopped(excp);
                }
            }

            /// <summary>
            /// Says in the test's output why the server stopped: an expected end, not a failure of the test.
            /// </summary>
            private void LogStopped(Exception excp) =>
                _logger.LogDebug("TLS STUN server on port {Port} stopped: {ExceptionType} {Message}", Port, excp.GetType().Name, excp.Message);

            private async Task<byte[]> ReadExactlyAsync(Stream stream, int count)
            {
                var buffer = new byte[count];
                int read = 0;
                while (read < count)
                {
                    int n = await stream.ReadAsync(buffer, read, count - read, _cts.Token).ConfigureAwait(false);
                    if (n == 0)
                    {
                        return null;
                    }
                    read += n;
                }
                return buffer;
            }

            public void Dispose()
            {
                _cts.Cancel();
                _listener.Stop();
                Volatile.Read(ref _client)?.Close();
            }
        }
    }
}
