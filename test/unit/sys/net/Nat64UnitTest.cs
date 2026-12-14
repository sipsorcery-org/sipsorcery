//-----------------------------------------------------------------------------
// Filename: Nat64UnitTest.cs
//
// Description: Unit tests for reaching IPv4 addresses through a NAT64 gateway
// (Nat64 and its use in the SIP channels and the RTP channel).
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
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.SIP;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Sys.UnitTests
{
    /// <summary>
    /// The channels' tests stand in for an IPv6-only network with a NAT64 gateway: the translator
    /// gives the IPv6 loopback for <see cref="TEST_IPV4"/>, an address from TEST-NET-1 (RFC 5737)
    /// that nothing answers on, and reports packets from the IPv6 loopback as from it. A channel
    /// told its peer is at <see cref="TEST_IPV4"/> only reaches it through the translator. The unit
    /// tests run one at a time (xunit.runner.json), so setting the static translator doesn't touch
    /// other tests; each test clears it again.
    /// </summary>
    [Trait("Category", "unit")]
    public class Nat64UnitTest
    {
        private static readonly IPAddress TEST_IPV4 = IPAddress.Parse("192.0.2.1");

        private readonly ILogger logger;

        public Nat64UnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A translator for the tests: <see cref="TEST_IPV4"/> to and from the IPv6 loopback.
        /// </summary>
        private class LoopbackNat64 : INat64Translator
        {
            public int Synthesized;
            public int Extracted;

            public IPAddress Synthesize(IPAddress ipv4Address)
            {
                Synthesized++;
                return ipv4Address.Equals(TEST_IPV4) ? IPAddress.IPv6Loopback : null;
            }

            public IPAddress Extract(IPAddress ipv6Address)
            {
                Extracted++;
                return ipv6Address.Equals(IPAddress.IPv6Loopback) ? TEST_IPV4 : null;
            }
        }

        private class ThrowingNat64 : INat64Translator
        {
            public IPAddress Synthesize(IPAddress ipv4Address) => throw new ApplicationException("synthesize");
            public IPAddress Extract(IPAddress ipv6Address) => throw new ApplicationException("extract");
        }

        /// <summary>
        /// With no translator, end points are used as they are.
        /// </summary>
        [Fact]
        public void NoTranslatorLeavesEndPointsUnitTest()
        {
            Nat64.Translator = null;

            var ipv4 = new IPEndPoint(TEST_IPV4, 5060);
            var ipv6 = new IPEndPoint(IPAddress.IPv6Loopback, 5060);

            Assert.Same(ipv4, Nat64.ToNetwork(ipv4));
            Assert.Same(ipv6, Nat64.FromNetwork(ipv6));
            Assert.Null(Nat64.ToNetwork((IPEndPoint)null));
            Assert.Null(Nat64.FromNetwork(null));
        }

        /// <summary>
        /// An IPv4 destination, or an IPv4-mapped IPv6 one, is sent to at the address the translator
        /// synthesises, and a packet from that address is reported as from the IPv4 address.
        /// </summary>
        [Fact]
        public void TranslatesBothWaysUnitTest()
        {
            try
            {
                Nat64.Translator = new LoopbackNat64();

                Assert.Equal(new IPEndPoint(IPAddress.IPv6Loopback, 5060), Nat64.ToNetwork(new IPEndPoint(TEST_IPV4, 5060)));
                Assert.Equal(new IPEndPoint(IPAddress.IPv6Loopback, 5060), Nat64.ToNetwork(new IPEndPoint(TEST_IPV4.MapToIPv6(), 5060)));
                Assert.Equal(new IPEndPoint(TEST_IPV4, 5060), Nat64.FromNetwork(new IPEndPoint(IPAddress.IPv6Loopback, 5060)));
            }
            finally
            {
                Nat64.Translator = null;
            }
        }

        /// <summary>
        /// The translator isn't asked about addresses that never go through a NAT64 gateway, and an
        /// address it has nothing for is used as it is.
        /// </summary>
        [Fact]
        public void LeavesWhatItCantTranslateUnitTest()
        {
            var translator = new LoopbackNat64();
            try
            {
                Nat64.Translator = translator;

                var neverTranslated = new[] { IPAddress.Loopback, IPAddress.Any, IPAddress.Broadcast, IPAddress.IPv6Loopback, IPAddress.IPv6Any }
                    .Select(address => new IPEndPoint(address, 5060));
                foreach (var endPoint in neverTranslated)
                {
                    Assert.Same(endPoint, Nat64.ToNetwork(endPoint));
                }
                Assert.Equal(0, translator.Synthesized);

                // IPv4 sources, and IPv4-mapped IPv6 ones, came over IPv4.
                var mapped = new IPEndPoint(TEST_IPV4.MapToIPv6(), 5060);
                Assert.Same(mapped, Nat64.FromNetwork(mapped));
                var ipv4 = new IPEndPoint(TEST_IPV4, 5060);
                Assert.Same(ipv4, Nat64.FromNetwork(ipv4));
                Assert.Equal(0, translator.Extracted);

                // Asked, with nothing to give.
                var other = new IPEndPoint(IPAddress.Parse("198.51.100.7"), 5060);
                Assert.Same(other, Nat64.ToNetwork(other));
                var otherIPv6 = new IPEndPoint(IPAddress.Parse("2001:db8::7"), 5060);
                Assert.Same(otherIPv6, Nat64.FromNetwork(otherIPv6));
            }
            finally
            {
                Nat64.Translator = null;
            }
        }

        /// <summary>
        /// A translator that throws doesn't stop a send or a receive: the address is used as it is.
        /// </summary>
        [Fact]
        public void ThrowingTranslatorLeavesEndPointsUnitTest()
        {
            try
            {
                Nat64.Translator = new ThrowingNat64();

                var ipv4 = new IPEndPoint(TEST_IPV4, 5060);
                var ipv6 = new IPEndPoint(IPAddress.IPv6Loopback, 5060);
                Assert.Same(ipv4, Nat64.ToNetwork(ipv4));
                Assert.Same(ipv6, Nat64.FromNetwork(ipv6));
            }
            finally
            {
                Nat64.Translator = null;
            }
        }

        /// <summary>
        /// The local address for an IPv4 destination is the one that reaches its synthesised address.
        /// </summary>
        [Fact]
        public void LocalAddressForRemoteFollowsTranslatorUnitTest()
        {
            if (!Socket.OSSupportsIPv6)
            {
                return;
            }

            try
            {
                Nat64.Translator = new LoopbackNat64();
                Assert.Equal(IPAddress.IPv6Loopback, NetServices.GetLocalAddressForRemote(TEST_IPV4));
            }
            finally
            {
                Nat64.Translator = null;
            }
        }

        /// <summary>
        /// An RTP channel on a dual mode socket reaches a peer it knows by an IPv4 address through the
        /// translator, and the peer sees the packet as from the IPv4 address.
        /// </summary>
        [Fact]
        public async Task RtpChannelThroughNat64UnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            if (!Socket.OSSupportsIPv6)
            {
                return;
            }

            var channel1 = new RTPChannel(false, null);
            var channel2 = new RTPChannel(false, null);

            try
            {
                Assert.Equal(AddressFamily.InterNetworkV6, channel1.RTPLocalEndPoint.AddressFamily);

                Nat64.Translator = new LoopbackNat64();

                var received = new TaskCompletionSource<IPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
                channel2.OnRTPDataReceived += (localPort, remoteEndPoint, packet) => received.TrySetResult(remoteEndPoint);

                channel1.Start();
                channel2.Start();

                // 12 byte packet (RTP minimum header length) starting 0x80.
                var packet = new byte[] { 0x80, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01 };
                var deadline = Stopwatch.StartNew();
                while (!received.Task.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(10))
                {
                    Assert.Equal(SocketError.Success, channel1.Send(RTPChannelSocketsEnum.RTP, new IPEndPoint(TEST_IPV4, channel2.RTPPort), packet));
                    await Task.WhenAny(received.Task, Task.Delay(250));
                }

                Assert.True(received.Task.IsCompleted, "The RTP packet didn't arrive.");
                Assert.Equal(new IPEndPoint(TEST_IPV4, channel1.RTPPort), await received.Task);
            }
            finally
            {
                Nat64.Translator = null;
                channel1.Close("normal");
                channel2.Close("normal");
            }
        }

        /// <summary>
        /// A SIP UDP channel on a dual mode socket reaches a peer it knows by an IPv4 address through
        /// the translator, and the peer sees the message as from the IPv4 address.
        /// </summary>
        [Fact]
        public async Task SipUdpChannelThroughNat64UnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            if (!Socket.OSSupportsIPv6)
            {
                return;
            }

            var channel1 = new SIPUDPChannel(new IPEndPoint(IPAddress.IPv6Any, 0), useDualMode: true);
            var channel2 = new SIPUDPChannel(new IPEndPoint(IPAddress.IPv6Any, 0), useDualMode: true);

            try
            {
                Nat64.Translator = new LoopbackNat64();

                var received = new TaskCompletionSource<SIPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
                channel2.SIPMessageReceived = (channel, localEndPoint, remoteEndPoint, buffer) =>
                {
                    received.TrySetResult(remoteEndPoint);
                    return Task.CompletedTask;
                };

                var dst = new SIPEndPoint(SIPProtocolsEnum.udp, TEST_IPV4, channel2.Port);
                var options = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, new SIPURI(SIPSchemesEnum.sip, dst));
                var deadline = Stopwatch.StartNew();
                while (!received.Task.IsCompleted && deadline.Elapsed < TimeSpan.FromSeconds(10))
                {
                    Assert.Equal(SocketError.Success, await channel1.SendAsync(dst, Encoding.UTF8.GetBytes(options.ToString()), false, null));
                    await Task.WhenAny(received.Task, Task.Delay(250));
                }

                Assert.True(received.Task.IsCompleted, "The SIP message didn't arrive.");
                var from = await received.Task;
                Assert.Equal(TEST_IPV4, from.Address);
                Assert.Equal(channel1.Port, from.Port);
            }
            finally
            {
                Nat64.Translator = null;
                channel1.Close();
                channel2.Close();
            }
        }

        /// <summary>
        /// A SIP TCP channel connects through the translator to a peer it knows by an IPv4 address,
        /// keeps the connection under that address, and the peer sees the connection as from an IPv4
        /// address.
        /// </summary>
        [Fact]
        public async Task SipTcpChannelThroughNat64UnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            if (!Socket.OSSupportsIPv6)
            {
                return;
            }

            var channel1 = new SIPTCPChannel(new IPEndPoint(IPAddress.IPv6Any, 0), useDualMode: true);
            var channel2 = new SIPTCPChannel(new IPEndPoint(IPAddress.IPv6Any, 0), useDualMode: true);

            try
            {
                Nat64.Translator = new LoopbackNat64();

                var received = new TaskCompletionSource<SIPEndPoint>(TaskCreationOptions.RunContinuationsAsynchronously);
                channel2.SIPMessageReceived = (channel, localEndPoint, remoteEndPoint, buffer) =>
                {
                    received.TrySetResult(remoteEndPoint);
                    return Task.CompletedTask;
                };

                var dst = new SIPEndPoint(SIPProtocolsEnum.tcp, TEST_IPV4, channel2.Port);
                var options = SIPRequest.GetRequest(SIPMethodsEnum.OPTIONS, new SIPURI(SIPSchemesEnum.sip, dst));
                Assert.Equal(SocketError.Success, await channel1.SendAsync(dst, Encoding.UTF8.GetBytes(options.ToString()), true, null));

                var arrived = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(10)));
                Assert.True(arrived == received.Task, "The SIP message didn't arrive.");
                Assert.Equal(TEST_IPV4, (await received.Task).Address);

                // The connection is kept under the address it was asked for, so the next send uses it.
                Assert.True(channel1.HasConnection(dst));
            }
            finally
            {
                Nat64.Translator = null;
                channel1.Close();
                channel2.Close();
            }
        }
    }
}
