//-----------------------------------------------------------------------------
// Author(s):
// Aaron Clauson
// 
// History:
// 
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPEndPointTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPEndPointTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public void AllFieldsParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "sips:10.0.0.100:5060;lr;transport=tcp;";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.tls, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "10.0.0.100", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5060, "The SIPEndPoint port was incorrectly parsed.");

            Assert.True(true, "True was false.");
        }

        [Fact]
        public void HostOnlyParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "10.0.0.100";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.udp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "10.0.0.100", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5060, "The SIPEndPoint port was incorrectly parsed.");
        }

        [Fact]
        public void HostAndSchemeParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "sip:10.0.0.100";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.udp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "10.0.0.100", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5060, "The SIPEndPoint port was incorrectly parsed.");

            Assert.True(true, "True was false.");
        }

        [Fact]
        public void HostAndPortParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "10.0.0.100:5065";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.udp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "10.0.0.100", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5065, "The SIPEndPoint port was incorrectly parsed.");
        }

        [Fact]
        public void HostAndTransportParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "10.0.0.100;transport=tcp";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.tcp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "10.0.0.100", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5060, "The SIPEndPoint port was incorrectly parsed.");

            Assert.True(true, "True was false.");
        }

        [Fact]
        public void SchemeHostPortParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "sips:10.0.0.100:5063";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.tls, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "10.0.0.100", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5063, "The SIPEndPoint port was incorrectly parsed.");
        }

        [Fact]
        public void SchemeHostTransportParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "sip:10.0.0.100:5063;lr;tag=123;transport=tcp;tag2=abcd";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.tcp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "10.0.0.100", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5063, "The SIPEndPoint port was incorrectly parsed.");
        }

        [Fact]
        public void EqualityTestNoPostHostTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPEndPoint sipEP1 = SIPEndPoint.ParseSIPEndPoint("10.0.0.100");
            SIPEndPoint sipEP2 = SIPEndPoint.ParseSIPEndPoint("10.0.0.100:5060");

            Assert.True(sipEP1 == sipEP2, "The SIP end points should have been detected as equal.");
        }

        [Fact]
        public void EqualityTestTLSHostTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPEndPoint sipEP1 = SIPEndPoint.ParseSIPEndPoint("sips:10.0.0.100");
            SIPEndPoint sipEP2 = SIPEndPoint.ParseSIPEndPoint("10.0.0.100:5061;transport=tls");

            Assert.True(sipEP1 == sipEP2, "The SIP end points should have been detected as equal.");
        }

        [Fact]
        public void EqualityTestRouteTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPEndPoint sipEP1 = SIPEndPoint.ParseSIPEndPoint("sip:10.0.0.100;lr");
            SIPEndPoint sipEP2 = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Parse("10.0.0.100"), 5060));
            Assert.True(sipEP1 == sipEP2, "The SIP end points should have been detected as equal.");
        }

        /// <summary>
        /// Tests that a SIP end point with an IPv6 loopback address gets represented as a string correctly.
        /// </summary>
        [Fact]
        public void IPv6LoopbackToStringTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPEndPoint sipEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.IPv6Loopback, 0));

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.ToString() == "udp:[::1]:5060", "The SIP end point string representation was not correct.");
        }

        /// <summary>
        /// Tests that a SIP end point with an IPv6 loopback address gets parsed correctly.
        /// </summary>
        [Fact]
        public void IPv6LoopbackAndSchemeParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "udp:[::1]";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.udp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "::1", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5060, "The SIPEndPoint port was incorrectly parsed.");
        }

        /// <summary>
        /// Tests that a SIP end point with an IPv6 loopback address and port gets parsed correctly.
        /// </summary>
        [Fact]
        public void IPv6LoopbackAndPortParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "tcp:[::1]:6060";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.tcp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "::1", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6, "The SIPEndPoint IP address family was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 6060, "The SIPEndPoint port was incorrectly parsed.");
        }

        /// <summary>
        /// Tests that a SIP end point with an IPv6 loopback address and scheme gets parsed correctly.
        /// </summary>
        [Fact]
        public void IPv6LoopbackWithScehemeParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "sip:[::1]:6060";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.udp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "::1", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6, "The SIPEndPoint IP address family was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 6060, "The SIPEndPoint port was incorrectly parsed.");
        }

        /// <summary>
        /// Tests that a SIP end point for a web socket with an IPv6 loopback address and port gets parsed correctly.
        /// </summary>
        [Fact]
        public void WebSocketLoopbackAndPortParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "ws:[::1]:6060";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.ws, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "::1", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6, "The SIPEndPoint IP address family was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 6060, "The SIPEndPoint port was incorrectly parsed.");
        }

        /// <summary>
        /// Tests that a SIP end point for a secure web socket gets parsed correctly.
        /// </summary>
        [Fact]
        public void SecureWebSocketLoopbackAndPortParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "wss:[fe80::54a9:d238:b2ee:ceb]:7060";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.wss, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "fe80::54a9:d238:b2ee:ceb", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6, "The SIPEndPoint IP address family was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 7060, "The SIPEndPoint port was incorrectly parsed.");
        }

        /// <summary>
        /// Tests that a SIP end point an IPV6 address and a connection id gets parsed correctly.
        /// </summary>
        [Fact]
        public void IPv6WithConnectionIDParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "udp:[::1];xid=1234567";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.udp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "::1", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5060, "The SIPEndPoint port was incorrectly parsed.");
            Assert.True(sipEndPoint.ConnectionID == "1234567", "The SIPEndPoint connection ID was incorrectly parsed.");
        }

        /// <summary>
        /// Tests that a SIP end point an IPV6 address, a connection id and a channel id gets parsed correctly.
        /// </summary>
        [Fact]
        public void IPv6WithConnectionAndChannelIDParseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            string sipEndPointStr = "udp:[::1];cid=123;xid=1234567";
            SIPEndPoint sipEndPoint = SIPEndPoint.ParseSIPEndPoint(sipEndPointStr);

            logger.LogDebug("SIPEndPoint={SIPEndPoint}.", sipEndPoint.ToString());

            Assert.True(sipEndPoint.Protocol == SIPProtocolsEnum.udp, "The SIPEndPoint protocol was incorrectly parsed.");
            Assert.True(sipEndPoint.Address.ToString() == "::1", "The SIPEndPoint IP address was incorrectly parsed.");
            Assert.True(sipEndPoint.Port == 5060, "The SIPEndPoint port was incorrectly parsed.");
            Assert.True(sipEndPoint.ChannelID == "123", "The SIPEndPoint channel ID was incorrectly parsed.");
            Assert.True(sipEndPoint.ConnectionID == "1234567", "The SIPEndPoint connection ID was incorrectly parsed.");
        }

        /// <summary>
        /// Test that an Empty Sip Endpoint can be copied
        /// </summary>
        [Fact]
        public void EmptyCopyTest()
        {
            var copy = SIPEndPoint.Empty.CopyOf();

            Assert.Equal(SIPEndPoint.Empty, copy);
        }

        /// <summary>
        /// Test that GetHashCode does not throw an exception
        /// </summary>
        [Fact]
        public void EmptyGetHashCodeDoesnotThrowTest()
        {
            SIPEndPoint.Empty.GetHashCode();
        }

        /// <summary>
        /// Tests that a copy keeps the server certificate name. The call user agent copies its outbound
        /// proxy, so a copy that dropped the name would validate the proxy against the wrong host.
        /// </summary>
        [Fact]
        public void CopyKeepsServerCertificateNameTest()
        {
            var proxy = new SIPEndPoint(SIPProtocolsEnum.tls, IPAddress.Parse("203.0.113.10"), 5061)
            {
                ServerCertificateName = "proxy.example.org"
            };

            var copy = proxy.CopyOf();

            Assert.Equal("proxy.example.org", copy.ServerCertificateName);
            Assert.Equal(proxy, copy);
        }

        /// <summary>
        /// Tests that the server certificate name isn't part of an end point's identity, so end points
        /// for the same socket are equal and hash the same whether or not they carry a name.
        /// </summary>
        [Fact]
        public void ServerCertificateNameIgnoredForEqualityTest()
        {
            var named = new SIPEndPoint(SIPProtocolsEnum.tls, IPAddress.Parse("203.0.113.10"), 5061)
            {
                ServerCertificateName = "proxy.example.org"
            };
            var unnamed = SIPEndPoint.ParseSIPEndPoint("tls:203.0.113.10:5061");

            Assert.Equal(unnamed, named);
            Assert.Equal(unnamed.GetHashCode(), named.GetHashCode());
            Assert.Equal("tls:203.0.113.10:5061", named.ToString());
        }
    }
}
