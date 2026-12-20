using System.Collections.Generic;
using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPCallDescriptorUnitTest
    {
        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public SIPCallDescriptorUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Headers the user agent builds itself are dropped from a custom header list, by long or
        /// compact name, in any case and with space before the colon.
        /// </summary>
        [Theory]
        [InlineData("Via: SIP/2.0/UDP 192.0.2.1:5060;branch=z9hG4bKcustom")]
        [InlineData("via: SIP/2.0/UDP 192.0.2.1:5060;branch=z9hG4bKcustom")]
        [InlineData("  Via : SIP/2.0/UDP 192.0.2.1:5060;branch=z9hG4bKcustom")]
        [InlineData("v: SIP/2.0/UDP 192.0.2.1:5060;branch=z9hG4bKcustom")]
        [InlineData("From: <sip:other@example.com>;tag=1234")]
        [InlineData("f: <sip:other@example.com>;tag=1234")]
        [InlineData("Contact: <sip:other@192.0.2.1>")]
        [InlineData("m: <sip:other@192.0.2.1>")]
        [InlineData("CSeq: 99 INVITE")]
        [InlineData("Call-ID: custom-call-id")]
        [InlineData("i: custom-call-id")]
        [InlineData("Max-Forwards: 1")]
        [InlineData("Content-Length: 0")]
        [InlineData("l: 0")]
        public void ProtectedCustomHeaderIsDropped(string protectedHeader)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var customHeaders = SIPCallDescriptor.ParseCustomHeaders($"X-Before: 1|{protectedHeader}|X-After: 2");

            Assert.Equal(new List<string> { "X-Before: 1", "X-After: 2" }, customHeaders);
        }

        /// <summary>
        /// Other headers pass, including ones that share a prefix with a protected name and the
        /// To and User-Agent headers the user agents treat as overrides.
        /// </summary>
        [Fact]
        public void PermittedCustomHeadersAreKept()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var customHeaders = SIPCallDescriptor.ParseCustomHeaders(
                "X-Custom: abc| Call-Info: <http://example.com/photo.png>;purpose=icon |To: <sip:to@example.com>|User-Agent: test|Via-Note: kept");

            Assert.Equal(new List<string>
                {
                    "X-Custom: abc",
                    "Call-Info: <http://example.com/photo.png>;purpose=icon",
                    "To: <sip:to@example.com>",
                    "User-Agent: test",
                    "Via-Note: kept"
                },
                customHeaders);
        }

        /// <summary>
        /// A line break inside an entry can't carry a protected header past the check: each line
        /// is checked on its own.
        /// </summary>
        [Theory]
        [InlineData("X-Custom: abc\r\nVia: SIP/2.0/UDP 192.0.2.1:5060;branch=z9hG4bKcustom")]
        [InlineData("X-Custom: abc\nVia: SIP/2.0/UDP 192.0.2.1:5060;branch=z9hG4bKcustom")]
        [InlineData("X-Custom: abc\rVia: SIP/2.0/UDP 192.0.2.1:5060;branch=z9hG4bKcustom")]
        public void ProtectedHeaderAfterLineBreakIsDropped(string customHeadersText)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var customHeaders = SIPCallDescriptor.ParseCustomHeaders(customHeadersText);

            Assert.Equal(new List<string> { "X-Custom: abc" }, customHeaders);
        }

        /// <summary>
        /// Entries with no colon or no name before it are dropped.
        /// </summary>
        [Fact]
        public void HeaderWithoutNameIsDropped()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var customHeaders = SIPCallDescriptor.ParseCustomHeaders("no colon|: no name|  : no name|X-Custom: abc");

            Assert.Equal(new List<string> { "X-Custom: abc" }, customHeaders);
        }

        /// <summary>
        /// An INVITE built from a parsed custom header list carries the user agent's own Via
        /// only, and the permitted custom header.
        /// </summary>
        [Fact]
        public void InviteHasOneViaWhenCustomHeadersIncludeVia()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            MockSIPChannel channel = new MockSIPChannel(new IPEndPoint(IPAddress.Any, 0));
            transport.AddSIPChannel(channel);
            SIPClientUserAgent userAgent = new SIPClientUserAgent(
                transport,
                new SIPEndPoint(new IPEndPoint(new IPAddress(new byte[] { 192, 168, 11, 50 }), 5060)));

            var customHeaders = SIPCallDescriptor.ParseCustomHeaders(
                "Via: SIP/2.0/UDP 192.0.2.1:5060;branch=z9hG4bKcustom|X-Custom: abc");

            var desc = new SIPCallDescriptor(
                "user",
                "pass",
                "sip:user@host",
                "sip:user@host",
                "sip:destination@destinationhost",
                null,
                customHeaders,
                "user",
                SIPCallDirection.Out,
                null,
                null,
                null);
            userAgent.Call(desc);

            Assert.True(channel.SIPMessageSent.WaitOne(5000));
            var invite = SIPRequest.ParseSIPRequest(channel.LastSIPMessageSent);

            Assert.Equal(1, invite.Header.Vias.Length);
            Assert.DoesNotContain("z9hG4bKcustom", channel.LastSIPMessageSent);
            Assert.Contains("X-Custom: abc", invite.Header.UnknownHeaders);

            transport.Shutdown();
        }
    }
}
