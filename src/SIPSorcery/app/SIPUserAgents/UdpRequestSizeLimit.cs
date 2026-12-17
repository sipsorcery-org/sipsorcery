//-----------------------------------------------------------------------------
// Filename: UdpRequestSizeLimit.cs
//
// Description: Where a user agent client sends a request so that a large one
// isn't fragmented over UDP (RFC 3261 section 18.1.1).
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
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.SIP.App
{
    /// <summary>
    /// RFC 3261 section 18.1.1 for user agent clients: a request larger than 1300 bytes, when the path MTU is
    /// unknown, MUST go over a congestion controlled transport such as TCP rather than UDP. A large UDP datagram is
    /// split into IP fragments, and some networks drop them (carrier NATs on mobile data, for example), so the
    /// request never arrives however often it's retransmitted. An INVITE whose SDP offers video easily passes 1300
    /// bytes.
    ///
    /// The switch is made here, by the user agent that creates a client transaction, and not in the SIP transport,
    /// so a server or proxy never opens TCP connections because of the size of what it's sent. A switched request goes
    /// to the address and port it would have gone to over UDP, and its transaction keeps that end point, so the CANCEL,
    /// the ACK for a non-2xx response and the PRACK follow it. The transport sets the top Via's transport to TCP when
    /// it sends the request.
    /// </summary>
    internal static class UdpRequestSizeLimit
    {
        /// <summary>
        /// The longest host and port the transport can put in place of a 0.0.0.0:0 placeholder, for IPv4 and for IPv6.
        /// </summary>
        internal const int LONGEST_IPV4_HOST = 21;  // 255.255.255.255:65535
        internal const int LONGEST_IPV6_HOST = 47;  // [ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff]:65535

        private const int LONGEST_PORT_SUFFIX = 6;  // :65535

        private static readonly ILogger logger = LogFactory.CreateLogger("SIPSorcery.SIP.App.UdpRequestSizeLimit");

        /// <summary>
        /// Gets the end point to give a request's client transaction. That's the outbound proxy, or null to let the
        /// transport send the request to its next hop, unless the request would go over UDP and is too big for it.
        /// Then it's a TCP end point with the address and port the request would have gone to over UDP.
        /// </summary>
        /// <param name="transport">The transport the request will be sent on.</param>
        /// <param name="request">The request, not yet sent.</param>
        /// <param name="outboundProxy">The end point every request is sent to, or null if requests go to their next hop.</param>
        /// <param name="maxUdpRequestSize">The largest request to send over UDP, or null never to switch to TCP.</param>
        /// <param name="udpRetry">Set to an unsent copy of the request if it's switched to TCP, to retry over UDP if the
        /// far end refuses the TCP connection (see <see cref="IsRefusedConnection"/>). Null otherwise.</param>
        /// <param name="nextHop">Optional. Where the request would go if the caller has already resolved it. If null it's
        /// the outbound proxy, or else the request's next hop as the transport would resolve it from the DNS cache.</param>
        /// <returns>The end point for the request's transaction.</returns>
        internal static SIPEndPoint GetDestination(
            SIPTransport transport,
            SIPRequest request,
            SIPEndPoint outboundProxy,
            int? maxUdpRequestSize,
            out SIPRequest udpRetry,
            SIPEndPoint nextHop = null)
        {
            udpRetry = null;

            if (maxUdpRequestSize == null || transport == null || request == null)
            {
                return outboundProxy;
            }

            var udpDestination = outboundProxy ?? nextHop ?? ResolveNextHopFromCache(transport, request);

            if (udpDestination == null || udpDestination == SIPEndPoint.Empty || udpDestination.Protocol != SIPProtocolsEnum.udp)
            {
                // Either the request isn't going over UDP, or its next hop isn't in the DNS cache yet. The transport
                // resolves it later, so the request goes over UDP whatever its size.
                return outboundProxy;
            }

            int size = GetSendSize(transport, request, udpDestination);

            if (size <= maxUdpRequestSize.Value)
            {
                return outboundProxy;
            }
            else if (!CanSendTcp(transport, udpDestination))
            {
                logger.LogWarning("The {Method} request to {Destination} is about {Size} bytes, more than the {MaxUdpRequestSize} to send over UDP, " +
                    "but the transport has no TCP channel and can't create one, so it goes over UDP and may be fragmented.",
                    request.Method, udpDestination, size, maxUdpRequestSize.Value);
                return outboundProxy;
            }
            else
            {
                var tcpDestination = new SIPEndPoint(SIPProtocolsEnum.tcp, udpDestination.Address, udpDestination.Port);

                logger.LogDebug("The {Method} request to {Destination} is about {Size} bytes, more than the {MaxUdpRequestSize} to send over UDP, " +
                    "so it goes over TCP to {TcpDestination} (RFC 3261 section 18.1.1).",
                    request.Method, udpDestination, size, maxUdpRequestSize.Value, tcpDestination);

                udpRetry = request.Copy();
                return tcpDestination;
            }
        }

        /// <summary>
        /// Whether a request that was switched to TCP should be retried over UDP. RFC 3261 section 18.1.1 says to
        /// retry over UDP when the TCP connection is reset or the protocol isn't supported, for far ends that don't
        /// support TCP. A connection attempt that times out, from a far end or firewall that drops the attempt rather
        /// than refusing it, is treated the same. A transaction that timed out waiting for a response isn't retried:
        /// the TCP connection worked.
        /// </summary>
        /// <param name="transaction">The transaction that failed.</param>
        /// <param name="failureReason">Why it failed.</param>
        /// <returns>True if the TCP connection was refused, reset or not answered.</returns>
        internal static bool IsRefusedConnection(SIPTransaction transaction, SocketError failureReason) =>
            transaction != null &&
            !transaction.HasTimedOut &&
            failureReason is SocketError.ConnectionRefused
                or SocketError.ConnectionReset
                or SocketError.TimedOut
                or SocketError.ProtocolNotSupported
                or SocketError.ProtocolOption;

        /// <summary>
        /// Gets the request to send over UDP in place of one whose TCP connection was refused. It has a new branch,
        /// making it a new transaction (RFC 3263 section 4.3).
        /// </summary>
        /// <param name="udpRetry">The unsent copy of the request from <see cref="GetDestination"/>.</param>
        /// <returns>The request to send over UDP.</returns>
        internal static SIPRequest GetUdpRetry(SIPRequest udpRetry)
        {
            udpRetry.Header.Vias.TopViaHeader.Branch = CallProperties.CreateBranchId();
            return udpRetry;
        }

        /// <summary>
        /// The size a request will be when the transport sends it. The transport sets the Content-Length, and replaces
        /// any 0.0.0.0:0 placeholder host in the top Via, From and Contact headers once it has picked the socket to
        /// send from, so each placeholder is counted as the longest host it could become.
        /// </summary>
        /// <param name="transport">The transport the request will be sent on.</param>
        /// <param name="request">The request, not yet sent.</param>
        /// <param name="destination">Where the request is going.</param>
        /// <returns>The request's size in bytes, at most what it will be when it's sent.</returns>
        internal static int GetSendSize(SIPTransport transport, SIPRequest request, SIPEndPoint destination)
        {
            var header = request.Header;
            int size = request.GetBytes().Length;

            int bodyLength = request.BodyBuffer?.Length ?? 0;
            size += bodyLength.ToString().Length - header.ContentLength.ToString().Length;

            int longestHost = destination.Address.AddressFamily == AddressFamily.InterNetworkV6 ? LONGEST_IPV6_HOST : LONGEST_IPV4_HOST;

            size += GetPlaceholderGrowth(header.Vias?.TopViaHeader?.ContactAddress, longestHost);
            size += GetPlaceholderGrowth(header.From?.FromURI?.Host, longestHost);

            if (header.Contact != null && header.Contact.Count == 1 && header.Contact[0].ContactURI != null)
            {
                string contactHost = header.Contact[0].ContactURI.Host ?? string.Empty;

                if (!string.IsNullOrEmpty(transport.ContactHost))
                {
                    // A custom contact host always replaces the Contact's host, with the port if it's an IP address.
                    size += Math.Max(0, transport.ContactHost.Length + LONGEST_PORT_SUFFIX - contactHost.Length);
                }
                else
                {
                    size += GetPlaceholderGrowth(contactHost, longestHost);
                }
            }

            return size;
        }

        /// <summary>
        /// Gets the next hop the transport sends a request to when its transaction has no outbound proxy: the top
        /// Route if there is one, otherwise the Request-URI. Only the DNS cache is used, as the transport does on
        /// a request's first send.
        /// </summary>
        private static SIPEndPoint ResolveNextHopFromCache(SIPTransport transport, SIPRequest request)
        {
            try
            {
                var routes = request.Header.Routes;
                SIPURI lookupUri = (routes != null && routes.Length > 0) ? routes.TopRoute.URI : request.URI;
                return transport.ResolveSIPUriFromCacheCallback?.Invoke(lookupUri, transport.PreferIPv6NameResolution);
            }
            catch (Exception excp)
            {
                logger.LogDebug(excp, "Could not look up the next hop for the {Method} request in the DNS cache. {ErrorMessage}", request.Method, excp.Message);
                return null;
            }
        }

        /// <summary>
        /// Whether the transport can send to the destination over TCP: it has a TCP channel for the destination's
        /// address family, or can create one.
        /// </summary>
        private static bool CanSendTcp(SIPTransport transport, SIPEndPoint destination) =>
            transport.CanCreateMissingChannels ||
            transport.GetSIPChannels().Any(x => x.IsProtocolSupported(SIPProtocolsEnum.tcp) &&
                x.IsAddressFamilySupported(destination.Address.AddressFamily));

        /// <summary>
        /// How many bytes longer a host gets when the transport fills it in: none unless it's a placeholder, the
        /// same test the transport uses.
        /// </summary>
        private static int GetPlaceholderGrowth(string host, int longestHost)
        {
            bool isPlaceholder = host != null &&
                (host.StartsWith(IPAddress.Any.ToString()) || host.StartsWith(IPAddress.IPv6Any.ToString()));

            return isPlaceholder ? Math.Max(0, longestHost - host.Length) : 0;
        }
    }
}
