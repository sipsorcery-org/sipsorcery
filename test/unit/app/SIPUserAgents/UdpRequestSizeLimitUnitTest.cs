//-----------------------------------------------------------------------------
// Filename: UdpRequestSizeLimitUnitTest.cs
//
// Description: Unit tests for user agent clients sending requests too big for
// UDP over TCP (RFC 3261 section 18.1.1).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 17 Dec 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class UdpRequestSizeLimitUnitTest
    {
        private const int LARGE_BODY = 1400;
        private const int SMALL_BODY = 100;
        private const int UDP_PORT = 15060;
        private const int TCP_PORT = 15062;

        private static readonly IPAddress FarEndAddress = IPAddress.Parse("192.0.2.10");

        private readonly ILogger logger;

        public UdpRequestSizeLimitUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A request that fits in UDP goes where it would have gone.
        /// </summary>
        [Fact]
        public void SmallRequestKeepsItsDestination()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            var proxy = new SIPEndPoint(SIPProtocolsEnum.udp, FarEndAddress, 5070);

            var destination = UdpRequestSizeLimit.GetDestination(transport, GetInvite("sip:bob@192.0.2.10", SMALL_BODY), proxy,
                SIPConstants.MAX_UDP_REQUEST_SIZE, out var udpRetry);

            Assert.Same(proxy, destination);
            Assert.Null(udpRetry);

            transport.Shutdown();
        }

        /// <summary>
        /// A request too big for UDP goes over TCP to the same address and port, and an unsent copy is kept to retry
        /// over UDP.
        /// </summary>
        [Fact]
        public void LargeRequestGoesOverTcpToTheSameAddressAndPort()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            var proxy = new SIPEndPoint(SIPProtocolsEnum.udp, FarEndAddress, 5070);
            var request = GetInvite("sip:bob@192.0.2.10", LARGE_BODY);

            var destination = UdpRequestSizeLimit.GetDestination(transport, request, proxy, SIPConstants.MAX_UDP_REQUEST_SIZE, out var udpRetry);

            Assert.Equal(SIPProtocolsEnum.tcp, destination.Protocol);
            Assert.Equal(FarEndAddress, destination.Address);
            Assert.Equal(5070, destination.Port);
            Assert.NotNull(udpRetry);
            Assert.NotSame(request, udpRetry);
            Assert.Equal(WithSortedParameters(request.ToString()), WithSortedParameters(udpRetry.ToString()));

            transport.Shutdown();
        }

        /// <summary>
        /// With no limit set a request goes where it would have gone, whatever its size.
        /// </summary>
        [Fact]
        public void NoLimitNeverSwitches()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            var proxy = new SIPEndPoint(SIPProtocolsEnum.udp, FarEndAddress, 5070);

            var destination = UdpRequestSizeLimit.GetDestination(transport, GetInvite("sip:bob@192.0.2.10", LARGE_BODY), proxy, null, out var udpRetry);

            Assert.Same(proxy, destination);
            Assert.Null(udpRetry);

            transport.Shutdown();
        }

        /// <summary>
        /// A request that isn't going over UDP is left alone.
        /// </summary>
        [Theory]
        [InlineData(SIPProtocolsEnum.tcp)]
        [InlineData(SIPProtocolsEnum.tls)]
        public void NonUdpDestinationIsKept(SIPProtocolsEnum protocol)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            var proxy = new SIPEndPoint(protocol, FarEndAddress, 5070);

            var destination = UdpRequestSizeLimit.GetDestination(transport, GetInvite("sip:bob@192.0.2.10", LARGE_BODY), proxy,
                SIPConstants.MAX_UDP_REQUEST_SIZE, out var udpRetry);

            Assert.Same(proxy, destination);
            Assert.Null(udpRetry);

            transport.Shutdown();
        }

        /// <summary>
        /// With no outbound proxy the request goes over TCP to the Request-URI's address and port.
        /// </summary>
        [Fact]
        public void NextHopIsTheRequestUri()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();

            var destination = UdpRequestSizeLimit.GetDestination(transport, GetInvite("sip:bob@192.0.2.10:5080", LARGE_BODY), null,
                SIPConstants.MAX_UDP_REQUEST_SIZE, out var udpRetry);

            Assert.Equal(new SIPEndPoint(SIPProtocolsEnum.tcp, FarEndAddress, 5080), destination);
            Assert.NotNull(udpRetry);

            transport.Shutdown();
        }

        /// <summary>
        /// With a route set the request goes over TCP to the top Route's address and port, as the transport would
        /// send it.
        /// </summary>
        [Fact]
        public void NextHopIsTheTopRoute()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            var request = GetInvite("sip:bob@192.0.2.10", LARGE_BODY);
            request.Header.Routes = SIPRouteSet.ParseSIPRouteSet("<sip:192.0.2.20;lr>");

            var destination = UdpRequestSizeLimit.GetDestination(transport, request, null, SIPConstants.MAX_UDP_REQUEST_SIZE, out _);

            Assert.Equal(new SIPEndPoint(SIPProtocolsEnum.tcp, IPAddress.Parse("192.0.2.20"), SIPConstants.DEFAULT_SIP_PORT), destination);

            transport.Shutdown();
        }

        /// <summary>
        /// A next hop the caller has already resolved is used rather than the DNS cache.
        /// </summary>
        [Fact]
        public void ResolvedNextHopIsUsed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            var nextHop = new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Parse("192.0.2.30"), 5062);

            var destination = UdpRequestSizeLimit.GetDestination(transport, GetInvite("sip:bob@sip.example.invalid", LARGE_BODY), null,
                SIPConstants.MAX_UDP_REQUEST_SIZE, out _, nextHop);

            Assert.Equal(new SIPEndPoint(SIPProtocolsEnum.tcp, nextHop.Address, nextHop.Port), destination);

            transport.Shutdown();
        }

        /// <summary>
        /// A next hop that isn't in the DNS cache is left to the transport to resolve, over UDP.
        /// </summary>
        [Fact]
        public void UncachedNextHopIsLeftToTheTransport()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            transport.ResolveSIPUriFromCacheCallback = (uri, preferIPv6) => null;

            var destination = UdpRequestSizeLimit.GetDestination(transport, GetInvite("sip:bob@sip.example.invalid", LARGE_BODY), null,
                SIPConstants.MAX_UDP_REQUEST_SIZE, out var udpRetry);

            Assert.Null(destination);
            Assert.Null(udpRetry);

            transport.Shutdown();
        }

        /// <summary>
        /// A transport with no TCP channel that can't create one keeps sending over UDP.
        /// </summary>
        [Fact]
        public void NoTcpChannelKeepsUdp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new SIPTransport();
            transport.CanCreateMissingChannels = false;
            transport.AddSIPChannel(new RecordingSIPChannel(SIPProtocolsEnum.udp, UDP_PORT));
            var proxy = new SIPEndPoint(SIPProtocolsEnum.udp, FarEndAddress, 5070);

            var destination = UdpRequestSizeLimit.GetDestination(transport, GetInvite("sip:bob@192.0.2.10", LARGE_BODY), proxy,
                SIPConstants.MAX_UDP_REQUEST_SIZE, out var udpRetry);

            Assert.Same(proxy, destination);
            Assert.Null(udpRetry);

            transport.Shutdown();
        }

        /// <summary>
        /// A placeholder host the transport fills in when it sends is counted as the longest host it could become,
        /// for the destination's address family.
        /// </summary>
        [Theory]
        [InlineData("192.0.2.10", UdpRequestSizeLimit.LONGEST_IPV4_HOST)]
        [InlineData("2001:db8::10", UdpRequestSizeLimit.LONGEST_IPV6_HOST)]
        public void PlaceholderCountsAsTheLongestHost(string destinationAddress, int longestHost)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            var request = GetInvite("sip:bob@192.0.2.10", SMALL_BODY);

            // Only the top Via is left as a placeholder.
            request.Header.From = new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:alice@example.com"), CallProperties.CreateNewTag());
            request.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, SIPURI.ParseSIPURI("sip:alice@192.0.2.1:5060")) };
            string viaHost = request.Header.Vias.TopViaHeader.ContactAddress;
            Assert.StartsWith(IPAddress.Any.ToString(), viaHost);

            var destination = new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Parse(destinationAddress), 5060);

            Assert.Equal(request.GetBytes().Length + longestHost - viaHost.Length, UdpRequestSizeLimit.GetSendSize(transport, request, destination));

            transport.Shutdown();
        }

        /// <summary>
        /// The size worked out before a request is sent is never less than what the transport sends.
        /// </summary>
        [Fact]
        public async Task SendSizeIsAtLeastWhatIsSent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, _) = CreateTransport();
            var request = GetInvite("sip:bob@192.0.2.10", LARGE_BODY);
            var destination = new SIPEndPoint(SIPProtocolsEnum.udp, FarEndAddress, 5060);

            int sendSize = UdpRequestSizeLimit.GetSendSize(transport, request, destination);
            await transport.SendRequestAsync(destination, request);

            Assert.True(udp.Sent.TryTake(out var sent, 5000));
            int sentSize = Encoding.UTF8.GetByteCount(sent.Message);
            logger.LogDebug("Worked out {SendSize} bytes, sent {SentSize}.", sendSize, sentSize);
            Assert.InRange(sendSize - sentSize, 0, 3 * UdpRequestSizeLimit.LONGEST_IPV4_HOST);

            transport.Shutdown();
        }

        /// <summary>
        /// Only a TCP connection that was refused, reset or not answered is retried over UDP, not a transaction that
        /// timed out waiting for a response.
        /// </summary>
        [Theory]
        [InlineData(SocketError.ConnectionRefused, false, true)]
        [InlineData(SocketError.ConnectionReset, false, true)]
        [InlineData(SocketError.TimedOut, false, true)]
        [InlineData(SocketError.TimedOut, true, false)]
        [InlineData(SocketError.HostUnreachable, false, false)]
        [InlineData(SocketError.NetworkUnreachable, false, false)]
        public void OnlyARefusedConnectionIsRetried(SocketError failureReason, bool transactionTimedOut, bool expected)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, _, _) = CreateTransport();
            var transaction = new UACInviteTransaction(transport, GetInvite("sip:bob@192.0.2.10", LARGE_BODY), null);
            transaction.HasTimedOut = transactionTimedOut;

            Assert.Equal(expected, UdpRequestSizeLimit.IsRefusedConnection(transaction, failureReason));

            transport.Shutdown();
        }

        /// <summary>
        /// The UDP retry is a new transaction, with a new branch.
        /// </summary>
        [Fact]
        public void UdpRetryHasANewBranch()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var request = GetInvite("sip:bob@192.0.2.10", LARGE_BODY);
            string branch = request.Header.Vias.TopViaHeader.Branch;

            var retry = UdpRequestSizeLimit.GetUdpRetry(request.Copy());

            Assert.NotEqual(branch, retry.Header.Vias.TopViaHeader.Branch);
            Assert.StartsWith(SIPConstants.SIP_BRANCH_MAGICCOOKIE, retry.Header.Vias.TopViaHeader.Branch);
        }

        /// <summary>
        /// A client user agent with the limit set sends a large INVITE over TCP, with a TCP Via.
        /// </summary>
        [Fact]
        public void LargeInviteGoesOverTcp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, tcp) = CreateTransport();
            var uac = new SIPClientUserAgent(transport) { MaxUdpRequestSize = SIPConstants.MAX_UDP_REQUEST_SIZE };

            uac.Call(GetCallDescriptor(LARGE_BODY), null);

            var (destination, invite) = tcp.WaitForRequest(SIPMethodsEnum.INVITE);
            Assert.NotNull(invite);
            Assert.Equal(new SIPEndPoint(SIPProtocolsEnum.tcp, FarEndAddress, SIPConstants.DEFAULT_SIP_PORT), destination);
            Assert.Equal(SIPProtocolsEnum.tcp, invite.Header.Vias.TopViaHeader.Transport);
            Assert.Empty(udp.Sent);

            transport.Shutdown();
        }

        /// <summary>
        /// A client user agent sends a small INVITE over UDP with the limit set.
        /// </summary>
        [Fact]
        public void SmallInviteStaysOnUdp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, tcp) = CreateTransport();
            var uac = new SIPClientUserAgent(transport) { MaxUdpRequestSize = SIPConstants.MAX_UDP_REQUEST_SIZE };

            uac.Call(GetCallDescriptor(SMALL_BODY), null);

            var (destination, invite) = udp.WaitForRequest(SIPMethodsEnum.INVITE);
            Assert.NotNull(invite);
            Assert.Equal(SIPProtocolsEnum.udp, destination.Protocol);
            Assert.Empty(tcp.Sent);

            transport.Shutdown();
        }

        /// <summary>
        /// A client user agent is off by default, since servers place calls with it too: a large INVITE goes over UDP.
        /// </summary>
        [Fact]
        public void ClientUserAgentIsOffByDefault()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, tcp) = CreateTransport();
            var uac = new SIPClientUserAgent(transport);
            Assert.Null(uac.MaxUdpRequestSize);

            uac.Call(GetCallDescriptor(LARGE_BODY), null);

            var (destination, invite) = udp.WaitForRequest(SIPMethodsEnum.INVITE);
            Assert.NotNull(invite);
            Assert.Equal(SIPProtocolsEnum.udp, destination.Protocol);
            Assert.Empty(tcp.Sent);

            transport.Shutdown();
        }

        /// <summary>
        /// When the far end refuses the TCP connection the INVITE is retried over UDP, as a new transaction, and the
        /// call carries on.
        /// </summary>
        [Fact]
        public void RefusedTcpConnectionRetriesOverUdp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, tcp) = CreateTransport();
            tcp.SendResult = SocketError.ConnectionRefused;
            var uac = new SIPClientUserAgent(transport) { MaxUdpRequestSize = SIPConstants.MAX_UDP_REQUEST_SIZE };
            string callFailure = null;
            uac.CallFailed += (agent, error, response) => callFailure = error;

            uac.Call(GetCallDescriptor(LARGE_BODY), null);

            var (_, tcpInvite) = tcp.WaitForRequest(SIPMethodsEnum.INVITE);
            Assert.NotNull(tcpInvite);

            var (udpDestination, udpInvite) = udp.WaitForRequest(SIPMethodsEnum.INVITE);
            Assert.NotNull(udpInvite);
            Assert.Equal(new SIPEndPoint(SIPProtocolsEnum.udp, FarEndAddress, SIPConstants.DEFAULT_SIP_PORT), udpDestination);
            Assert.Equal(SIPProtocolsEnum.udp, udpInvite.Header.Vias.TopViaHeader.Transport);
            Assert.NotEqual(tcpInvite.Header.Vias.TopViaHeader.Branch, udpInvite.Header.Vias.TopViaHeader.Branch);
            Assert.Equal(tcpInvite.Header.CSeq, udpInvite.Header.CSeq);
            Assert.Null(callFailure);
            Assert.Equal(SIPProtocolsEnum.udp, uac.ServerTransaction.TransactionRequest.Header.Vias.TopViaHeader.Transport);

            transport.Shutdown();
        }

        /// <summary>
        /// The CANCEL for an INVITE that went over TCP goes over TCP too, to the same place (RFC 3261 section 9.1).
        /// </summary>
        [Fact]
        public void CancelFollowsTheInviteOverTcp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, tcp) = CreateTransport();
            var uac = new SIPClientUserAgent(transport) { MaxUdpRequestSize = SIPConstants.MAX_UDP_REQUEST_SIZE };

            uac.Call(GetCallDescriptor(LARGE_BODY), null);
            var (inviteDestination, invite) = tcp.WaitForRequest(SIPMethodsEnum.INVITE);
            Assert.NotNull(invite);

            uac.Cancel();

            var (cancelDestination, cancel) = tcp.WaitForRequest(SIPMethodsEnum.CANCEL);
            Assert.NotNull(cancel);
            Assert.Equal(inviteDestination, cancelDestination);
            Assert.Equal(WithSortedParameters(invite.Header.Vias.TopViaHeader.ToString()), WithSortedParameters(cancel.Header.Vias.TopViaHeader.ToString()));
            Assert.Empty(udp.Sent);

            transport.Shutdown();
        }

        /// <summary>
        /// A SIP user agent is a client, so it's on by default and places a call with a large INVITE over TCP.
        /// </summary>
        [Fact]
        public async Task UserAgentPlacesALargeCallOverTcp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, tcp) = CreateTransport();
            var userAgent = new SIPUserAgent(transport, null);
            Assert.Equal(SIPConstants.MAX_UDP_REQUEST_SIZE, userAgent.MaxUdpRequestSize);

            await userAgent.InitiateCallAsync(GetCallDescriptor(LARGE_BODY), new MockMediaSession());

            var (destination, invite) = tcp.WaitForRequest(SIPMethodsEnum.INVITE);
            Assert.NotNull(invite);
            Assert.Equal(SIPProtocolsEnum.tcp, destination.Protocol);
            Assert.Empty(udp.Sent);

            userAgent.Cancel();
            transport.Shutdown();
        }

        /// <summary>
        /// A SIP user agent with the limit turned off places a call with a large INVITE over UDP.
        /// </summary>
        [Fact]
        public async Task UserAgentWithNoLimitStaysOnUdp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, tcp) = CreateTransport();
            var userAgent = new SIPUserAgent(transport, null) { MaxUdpRequestSize = null };

            await userAgent.InitiateCallAsync(GetCallDescriptor(LARGE_BODY), new MockMediaSession());

            var (destination, invite) = udp.WaitForRequest(SIPMethodsEnum.INVITE);
            Assert.NotNull(invite);
            Assert.Equal(SIPProtocolsEnum.udp, destination.Protocol);
            Assert.Empty(tcp.Sent);

            userAgent.Cancel();
            transport.Shutdown();
        }

        /// <summary>
        /// The non-INVITE client user agent is off by default and, with the limit set, sends a large request over TCP.
        /// </summary>
        [Fact]
        public void NonInviteClientSendsALargeRequestOverTcp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (transport, udp, tcp) = CreateTransport();
            var descriptor = GetCallDescriptor(LARGE_BODY);
            descriptor.ContentType = "text/plain";

            var offByDefault = new SIPNonInviteClientUserAgent(transport, null, descriptor);
            Assert.Null(offByDefault.MaxUdpRequestSize);

            var client = new SIPNonInviteClientUserAgent(transport, null, descriptor) { MaxUdpRequestSize = SIPConstants.MAX_UDP_REQUEST_SIZE };
            client.SendRequest(SIPMethodsEnum.MESSAGE);

            var (destination, message) = tcp.WaitForRequest(SIPMethodsEnum.MESSAGE);
            Assert.NotNull(message);
            Assert.Equal(SIPProtocolsEnum.tcp, destination.Protocol);
            Assert.Equal(SIPProtocolsEnum.tcp, message.Header.Vias.TopViaHeader.Transport);
            Assert.Empty(udp.Sent);

            transport.Shutdown();
        }

        /// <summary>
        /// A transport with a UDP and a TCP channel that record what's sent on them.
        /// </summary>
        private static (SIPTransport Transport, RecordingSIPChannel Udp, RecordingSIPChannel Tcp) CreateTransport()
        {
            var transport = new SIPTransport();
            var udp = new RecordingSIPChannel(SIPProtocolsEnum.udp, UDP_PORT);
            var tcp = new RecordingSIPChannel(SIPProtocolsEnum.tcp, TCP_PORT);
            transport.AddSIPChannel(udp);
            transport.AddSIPChannel(tcp);
            return (transport, udp, tcp);
        }

        private static SIPRequest GetInvite(string uri, int bodySize)
        {
            var request = SIPRequest.GetRequest(SIPMethodsEnum.INVITE, SIPURI.ParseSIPURI(uri));
            request.Header.ContentType = "application/sdp";
            request.Body = new string('a', bodySize);
            request.Header.ContentLength = bodySize;
            return request;
        }

        /// <summary>
        /// A SIP message with each line's parameters in order, to compare two that may list them in different
        /// orders. The order of parameters isn't significant in SIP, and SIPParameters doesn't keep it: it lists
        /// them in the order of its ConcurrentDictionary, which goes by the string hash codes .NET randomises for
        /// each process. So in a few processes in a hundred a header copied by a round trip through its text, as
        /// SIPRequest.Copy does, lists the same parameters in a different order.
        /// </summary>
        private static string WithSortedParameters(string message) =>
            string.Join("\n", message.Split(new[] { "\r\n" }, StringSplitOptions.None).Select(line =>
            {
                var parts = line.Split(';');
                return parts[0] + string.Concat(parts.Skip(1).OrderBy(x => x, StringComparer.Ordinal).Select(x => ";" + x));
            }));

        private static SIPCallDescriptor GetCallDescriptor(int bodySize) =>
            new SIPCallDescriptor(
                "alice",
                null,
                "sip:bob@192.0.2.10",
                "sip:alice@example.com",
                "sip:bob@192.0.2.10",
                null,
                null,
                null,
                SIPCallDirection.Out,
                "application/sdp",
                new string('a', bodySize),
                null);
    }

    /// <summary>
    /// A channel for one protocol that records the messages sent on it rather than sending them.
    /// </summary>
    internal class RecordingSIPChannel : SIPChannel
    {
        public RecordingSIPChannel(SIPProtocolsEnum protocol, int port)
        {
            ListeningIPAddress = IPAddress.Any;
            Port = port;
            SIPProtocol = protocol;
            ID = Guid.NewGuid().ToString();
        }

        /// <summary>
        /// What sending returns, for example a refused TCP connection.
        /// </summary>
        public SocketError SendResult { get; set; } = SocketError.Success;

        /// <summary>
        /// The messages sent on the channel, with where they were sent.
        /// </summary>
        public BlockingCollection<(SIPEndPoint Destination, string Message)> Sent { get; } = new BlockingCollection<(SIPEndPoint, string)>();

        /// <summary>
        /// Waits for a request with the method to be sent, skipping any others.
        /// </summary>
        /// <param name="method">The request's method.</param>
        /// <param name="match">Optional. A test the request must pass too, for example on its CSeq, to skip
        /// retransmits of an earlier one.</param>
        /// <param name="timeoutMilliseconds">How long to wait.</param>
        /// <returns>Where it was sent and the request, or nulls if none was sent in time.</returns>
        public (SIPEndPoint Destination, SIPRequest Request) WaitForRequest(SIPMethodsEnum method, Func<SIPRequest, bool> match = null, int timeoutMilliseconds = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);

            while (true)
            {
                var remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero || !Sent.TryTake(out var sent, remaining))
                {
                    return (null, null);
                }

                if (sent.Message.StartsWith(method + " "))
                {
                    var request = SIPRequest.ParseSIPRequest(sent.Message);
                    if (match == null || match(request))
                    {
                        return (sent.Destination, request);
                    }
                }
            }
        }

        /// <summary>
        /// Passes a message to the transport as if it had arrived on this channel.
        /// </summary>
        /// <param name="remoteEndPoint">Where the message came from.</param>
        /// <param name="message">The message.</param>
        public void Receive(SIPEndPoint remoteEndPoint, string message) =>
            SIPMessageReceived?.Invoke(this, new SIPEndPoint(SIPProtocol, IPAddress.Loopback, Port, ID, null), remoteEndPoint, Encoding.UTF8.GetBytes(message));

        public override Task<SocketError> SendAsync(SIPEndPoint dstEndPoint, byte[] buffer, bool canInitiateConnection, string connectionIDHint)
        {
            Sent.Add((dstEndPoint, Encoding.UTF8.GetString(buffer)));
            return Task.FromResult(SendResult);
        }

        public override Task<SocketError> SendSecureAsync(SIPEndPoint dstEndPoint, byte[] buffer, string serverCertificateName, bool canInitiateConnection, string connectionIDHint) =>
            throw new NotImplementedException();

        public override bool HasConnection(string connectionID) => false;

        public override bool HasConnection(SIPEndPoint remoteEndPoint) => false;

        public override bool HasConnection(Uri serverUri) => false;

        public override bool IsAddressFamilySupported(AddressFamily addresFamily) => true;

        public override bool IsProtocolSupported(SIPProtocolsEnum protocol) => protocol == SIPProtocol;

        public override void Close()
        { }

        public override void Dispose()
        { }
    }
}
