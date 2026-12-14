//-----------------------------------------------------------------------------
// Filename: Nat64.cs
//
// Description: Lets the library reach IPv4 addresses from a network that has
// only IPv6 and a NAT64 gateway (RFC 6146), as an iPhone on App Review's
// network does.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 14 Dec 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Sys
{
    /// <summary>
    /// Translates between an IPv4 address and the IPv6 address an IPv6-only network reaches it by
    /// through its NAT64 gateway (RFC 6146), an IPv4-embedded IPv6 address (RFC 6052). An
    /// application on such a network sets one on <see cref="Nat64.Translator"/>.
    /// </summary>
    /// <remarks>
    /// Methods are called on the send and receive paths of the SIP channels and the RTP and ICE
    /// sockets, for every packet, so they need to be quick: an implementation caches what it works
    /// out. On Apple's platforms the system's <c>getaddrinfo</c>, given an IPv4 literal with
    /// <c>AI_DEFAULT</c>, gives the synthesised IPv6 address, which is what Apple asks apps to use
    /// rather than putting a prefix together themselves.
    /// </remarks>
    public interface INat64Translator
    {
        /// <summary>
        /// The IPv6 address that reaches an IPv4 address through the network's NAT64 gateway.
        /// </summary>
        /// <param name="ipv4Address">An IPv4 address the library wants to send to.</param>
        /// <returns>The address to send to instead, or null to send to the IPv4 address as it is,
        /// for example on a network that has IPv4 of its own.</returns>
        IPAddress Synthesize(IPAddress ipv4Address);

        /// <summary>
        /// The IPv4 address embedded in an IPv6 address from the network's NAT64 prefix, such as the
        /// source of a packet that came through the NAT64 gateway.
        /// </summary>
        /// <param name="ipv6Address">An IPv6 address a packet came from or a connection is with.</param>
        /// <returns>The IPv4 address it stands for, or null if it isn't one of the NAT64's.</returns>
        IPAddress Extract(IPAddress ipv6Address);
    }

    /// <summary>
    /// Reaching IPv4 addresses from an IPv6-only network through its NAT64 gateway. With a
    /// <see cref="Translator"/> set, the library keeps working with IPv4 addresses (from DNS, SDP,
    /// ICE candidates and SIP headers) as it does on any network: on a dual mode or IPv6 socket the
    /// SIP channels, and the RTP and ICE channels, send to and connect to the address the translator
    /// synthesises for an IPv4 destination, and report a packet or connection from a synthesised
    /// address as from the IPv4 address it stands for. TURN requests still carry the IPv4 addresses,
    /// since the TURN server, not this network, uses them.
    /// </summary>
    public static class Nat64
    {
        private static readonly ILogger logger = LogFactory.CreateLogger(typeof(Nat64).FullName);

        private static int _failures;

        /// <summary>
        /// The translator to use, or null (the default) to send to IPv4 addresses as they are. Set it
        /// before the library's first use of the network: <see cref="NetServices.InternetDefaultAddress"/>
        /// and the local address chosen for a destination are worked out through it and kept.
        /// </summary>
        public static INat64Translator Translator { get; set; }

        /// <summary>
        /// The end point to send to, or connect to, for a destination: the synthesised IPv6 end point
        /// for an IPv4 one (or an IPv4-mapped IPv6 one) when the translator gives one, otherwise the
        /// destination as it is.
        /// </summary>
        internal static IPEndPoint ToNetwork(IPEndPoint destination)
        {
            if (destination == null || Translator == null)
            {
                return destination;
            }

            var address = ToNetwork(destination.Address);
            return ReferenceEquals(address, destination.Address) ? destination : new IPEndPoint(address, destination.Port);
        }

        /// <summary>
        /// The address to send to for a destination address: see <see cref="ToNetwork(IPEndPoint)"/>.
        /// </summary>
        internal static IPAddress ToNetwork(IPAddress destination)
        {
            var translator = Translator;
            if (translator == null || destination == null)
            {
                return destination;
            }

            IPAddress ipv4 = destination.AddressFamily == AddressFamily.InterNetwork ? destination
                : destination.IsIPv4MappedToIPv6 ? destination.MapToIPv4() : null;

            if (ipv4 == null || IPAddress.Any.Equals(ipv4) || IPAddress.Broadcast.Equals(ipv4) || IPAddress.IsLoopback(ipv4))
            {
                return destination;
            }

            try
            {
                var synthesised = translator.Synthesize(ipv4);
                return synthesised != null && synthesised.AddressFamily == AddressFamily.InterNetworkV6 ? synthesised : destination;
            }
            catch (Exception excp)
            {
                LogFailure(excp, nameof(INat64Translator.Synthesize), destination);
                return destination;
            }
        }

        /// <summary>
        /// The end point the library knows for one a packet came from, or a connection is with: the
        /// IPv4 end point a synthesised IPv6 one stands for, otherwise the end point as it is.
        /// </summary>
        internal static IPEndPoint FromNetwork(IPEndPoint source)
        {
            var translator = Translator;
            if (translator == null || source == null ||
                source.AddressFamily != AddressFamily.InterNetworkV6 || source.Address.IsIPv4MappedToIPv6)
            {
                return source;
            }

            try
            {
                var ipv4 = translator.Extract(source.Address);
                return ipv4 != null && ipv4.AddressFamily == AddressFamily.InterNetwork ? new IPEndPoint(ipv4, source.Port) : source;
            }
            catch (Exception excp)
            {
                LogFailure(excp, nameof(INat64Translator.Extract), source.Address);
                return source;
            }
        }

        /// <summary>
        /// A translator that throws would do so for every packet: the first failure is logged, then
        /// one in each thousand.
        /// </summary>
        private static void LogFailure(Exception excp, string method, IPAddress address)
        {
            int failures = System.Threading.Interlocked.Increment(ref _failures);
            if (failures == 1 || failures % 1000 == 0)
            {
                logger.LogWarning(excp, "NAT64 translator's {Method} failed for {Address} ({Failures} failures so far), the address was used as it is. {ErrorMessage}",
                    method, address, failures, excp.Message);
            }
        }
    }
}
