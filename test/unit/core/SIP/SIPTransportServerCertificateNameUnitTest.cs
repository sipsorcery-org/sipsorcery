//-----------------------------------------------------------------------------
// Filename: SIPTransportServerCertificateNameUnitTest.cs
//
// Description: Unit tests for the name the SIP transport asks a secure channel
// to validate the server's certificate against.
//
// Author(s):
// Aaron Clauson
//
// History:
// 08 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using SIPSorcery.Sys;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPTransportServerCertificateNameUnitTest
    {
        private static readonly SIPEndPoint TlsDestination = SIPEndPoint.ParseSIPEndPoint("tls:203.0.113.20:5061");

        /// <summary>
        /// A TLS channel that records the certificate name each secure send was asked to validate against.
        /// </summary>
        private class SecureRecordingChannel : SIPChannel
        {
            public ConcurrentQueue<(SIPEndPoint Destination, string ServerCertificateName)> SecureSends { get; } =
                new ConcurrentQueue<(SIPEndPoint, string)>();

            public ConcurrentQueue<SIPEndPoint> PlainSends { get; } = new ConcurrentQueue<SIPEndPoint>();

            public SecureRecordingChannel()
            {
                ListeningIPAddress = IPAddress.Loopback;
                Port = 5061;
                SIPProtocol = SIPProtocolsEnum.tls;
                IsSecure = true;
                ID = Crypto.GetRandomInt(5).ToString();
            }

            public override Task<SocketError> SendAsync(SIPEndPoint destinationEndPoint, byte[] buffer, bool canInitiateConnection, string connectionIDHint)
            {
                PlainSends.Enqueue(destinationEndPoint);
                return Task.FromResult(SocketError.Success);
            }

            public override Task<SocketError> SendSecureAsync(SIPEndPoint destinationEndPoint, byte[] buffer, string serverCertificateName, bool canInitiateConnection, string connectionIDHint)
            {
                SecureSends.Enqueue((destinationEndPoint, serverCertificateName));
                return Task.FromResult(SocketError.Success);
            }

            public override void Close() { }
            public override void Dispose() { }
            public override bool HasConnection(string connectionID) => false;
            public override bool HasConnection(SIPEndPoint remoteEndPoint) => false;
            public override bool HasConnection(Uri serverUri) => false;
            public override bool IsAddressFamilySupported(AddressFamily addresFamily) => true;
            public override bool IsProtocolSupported(SIPProtocolsEnum protocol) => protocol == SIPProtocolsEnum.tls;
        }

        private static (SIPTransport Transport, SecureRecordingChannel Channel) Create()
        {
            var transport = new SIPTransport();
            var channel = new SecureRecordingChannel();
            transport.AddSIPChannel(channel);
            return (transport, channel);
        }

        private static string SentCertificateName(SecureRecordingChannel channel)
        {
            Assert.Empty(channel.PlainSends);
            Assert.True(channel.SecureSends.TryDequeue(out var send), "No secure send was made.");
            return send.ServerCertificateName;
        }

        /// <summary>
        /// With no route set the destination was resolved from the request URI, so the certificate
        /// is checked against the URI's host.
        /// </summary>
        [Fact]
        public async Task RequestUriHostIsUsedWithoutARouteSet()
        {
            var (transport, channel) = Create();

            try
            {
                var request = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, SIPURI.ParseSIPURI("sips:bob@example.com"));

                await transport.SendRequestAsync(TlsDestination, request);

                Assert.Equal("example.com", SentCertificateName(channel));
            }
            finally
            {
                transport.Shutdown();
            }
        }

        /// <summary>
        /// With a route set the destination was resolved from the top route, so the certificate is
        /// checked against the top route's host rather than the request URI's.
        /// </summary>
        [Fact]
        public async Task TopRouteHostIsUsedWithARouteSet()
        {
            var (transport, channel) = Create();

            try
            {
                var request = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, SIPURI.ParseSIPURI("sips:bob@example.com"));
                request.Header.Routes.AddBottomRoute(new SIPRoute(SIPURI.ParseSIPURI("sips:edge.example.net;lr"), true));

                await transport.SendRequestAsync(TlsDestination, request);

                Assert.Equal("edge.example.net", SentCertificateName(channel));
            }
            finally
            {
                transport.Shutdown();
            }
        }

        /// <summary>
        /// A name set on the destination end point, such as an outbound proxy's, is the host the
        /// connection is made to, so it takes precedence over both the route set and the request URI.
        /// </summary>
        [Fact]
        public async Task DestinationNameTakesPrecedence()
        {
            var (transport, channel) = Create();

            try
            {
                var proxy = new SIPEndPoint(SIPProtocolsEnum.tls, IPAddress.Parse("203.0.113.10"), 5061)
                {
                    ServerCertificateName = "proxy.example.org"
                };

                var request = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, SIPURI.ParseSIPURI("sips:bob@example.com"));
                request.Header.Routes.AddBottomRoute(new SIPRoute(SIPURI.ParseSIPURI("sips:edge.example.net;lr"), true));

                await transport.SendRequestAsync(proxy, request);

                Assert.Equal("proxy.example.org", SentCertificateName(channel));
            }
            finally
            {
                transport.Shutdown();
            }
        }

        /// <summary>
        /// A transaction sent through an outbound proxy, the way the registration and call user agents
        /// send, has its certificate checked against the proxy's name rather than the registrar's.
        /// </summary>
        [Fact]
        public async Task OutboundProxyNameIsUsedForATransaction()
        {
            var (transport, channel) = Create();

            try
            {
                var proxy = new SIPEndPoint(SIPProtocolsEnum.tls, IPAddress.Parse("203.0.113.10"), 5061)
                {
                    ServerCertificateName = "proxy.example.org"
                };

                var register = SIPRequest.GetRequest(SIPMethodsEnum.REGISTER, SIPURI.ParseSIPURI("sips:example.com"));
                var transaction = new SIPNonInviteTransaction(transport, register, proxy);
                transaction.SendRequest();

                var sw = Stopwatch.StartNew();
                while (channel.SecureSends.IsEmpty && sw.ElapsedMilliseconds < 5000)
                {
                    await Task.Delay(20);
                }

                Assert.True(channel.SecureSends.TryPeek(out var send), "The transaction did not send its request.");
                Assert.Equal("proxy.example.org", send.ServerCertificateName);
                Assert.True(send.Destination.IsSocketEqual(proxy));
            }
            finally
            {
                transport.Shutdown();
            }
        }
    }
}
