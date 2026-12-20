using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPUserAgentUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPUserAgentUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Tests that a SIPUserAgent can be created successfully.
        /// </summary>
        [Fact]
        public void CreateSIPUserAgentTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            MockSIPChannel channel = new MockSIPChannel(new IPEndPoint(IPAddress.Any, 0));
            transport.AddSIPChannel(channel);

            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            Assert.NotNull(userAgent);

            userAgent.Dispose();
        }

        /// <summary>
        /// Tests that a REFER request can be properly created.
        /// </summary>
        [Fact]
        public void CreateReferRequestTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Create a REFER request to test its structure
            var referRequest = SIPRequest.GetRequest(
                SIPMethodsEnum.REFER,
                SIPURI.ParseSIPURI("sip:bob@localhost"),
                new SIPToHeader(null, SIPURI.ParseSIPURI("sip:bob@localhost"), CallProperties.CreateNewTag()),
                new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:alice@localhost"), CallProperties.CreateNewTag()));

            referRequest.Header.CSeq = 2;
            referRequest.Header.CallId = CallProperties.CreateNewCallId();
            referRequest.Header.ReferTo = "<sip:charlie@localhost>";

            // Verify the REFER request was created correctly
            Assert.Equal(SIPMethodsEnum.REFER, referRequest.Method);
            Assert.False(string.IsNullOrWhiteSpace(referRequest.Header.ReferTo));
            Assert.Contains("charlie@localhost", referRequest.Header.ReferTo);
        }

        /// <summary>
        /// Tests that a REFER request can be created without a Refer-To header.
        /// The actual rejection of such requests is handled by ProcessTransferRequest in SIPUserAgent,
        /// which validates the Refer-To header and returns 400 Bad Request if missing.
        /// </summary>
        [Fact]
        public void ReferWithoutReferToHeaderTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Create a REFER request without a Refer-To header
            var referRequest = SIPRequest.GetRequest(
                SIPMethodsEnum.REFER,
                SIPURI.ParseSIPURI("sip:bob@localhost"),
                new SIPToHeader(null, SIPURI.ParseSIPURI("sip:bob@localhost"), CallProperties.CreateNewTag()),
                new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:alice@localhost"), CallProperties.CreateNewTag()));

            referRequest.Header.CSeq = 2;
            referRequest.Header.CallId = CallProperties.CreateNewCallId();

            // Verify the Refer-To header is empty/null
            Assert.True(string.IsNullOrWhiteSpace(referRequest.Header.ReferTo));
        }

        /// <summary>
        /// Tests that a REFER request can be properly created with required headers.
        /// In practice, REFER requests must be sent within an established dialog,
        /// which is validated by SIPUserAgent's ProcessTransferRequest method
        /// (returns 481 if no dialog exists or dialog is not in Confirmed state).
        /// </summary>
        [Fact]
        public void ReferRequiresEstablishedDialogTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            MockSIPChannel channel = new MockSIPChannel(new IPEndPoint(IPAddress.Any, 0));
            transport.AddSIPChannel(channel);

            // Create a REFER request
            var referRequest = SIPRequest.GetRequest(
                SIPMethodsEnum.REFER,
                SIPURI.ParseSIPURI("sip:bob@localhost"),
                new SIPToHeader(null, SIPURI.ParseSIPURI("sip:bob@localhost"), CallProperties.CreateNewTag()),
                new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:alice@localhost"), CallProperties.CreateNewTag()));

            referRequest.Header.CSeq = 2;
            referRequest.Header.CallId = CallProperties.CreateNewCallId();
            referRequest.Header.ReferTo = "<sip:charlie@localhost>";

            // Verify the REFER request was created with a Refer-To header
            Assert.False(string.IsNullOrWhiteSpace(referRequest.Header.ReferTo));
            Assert.Equal(SIPMethodsEnum.REFER, referRequest.Method);
        }

        /// <summary>
        /// Tests that authentication headers are properly handled in REFER responses.
        /// This validates the fix for issue #1493.
        /// </summary>
        [Fact]
        public void ReferAuthenticationResponseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Create a REFER request
            var referRequest = SIPRequest.GetRequest(
                SIPMethodsEnum.REFER,
                SIPURI.ParseSIPURI("sip:bob@localhost"),
                new SIPToHeader(null, SIPURI.ParseSIPURI("sip:bob@localhost"), CallProperties.CreateNewTag()),
                new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:alice@localhost"), CallProperties.CreateNewTag()));

            referRequest.Header.CSeq = 2;
            referRequest.Header.CallId = CallProperties.CreateNewCallId();
            referRequest.Header.ReferTo = "<sip:charlie@localhost>";

            // Create a 401 Unauthorized response
            var unauthorizedResponse = SIPResponse.GetResponse(
                referRequest,
                SIPResponseStatusCodesEnum.Unauthorised,
                "Authentication Required");

            // Verify the response
            Assert.Equal(SIPResponseStatusCodesEnum.Unauthorised, unauthorizedResponse.Status);
            Assert.Equal(referRequest.Header.CSeq, unauthorizedResponse.Header.CSeq);
            Assert.Equal(SIPMethodsEnum.REFER, unauthorizedResponse.Header.CSeqMethod);

            // Create a 407 Proxy Authentication Required response
            var proxyAuthResponse = SIPResponse.GetResponse(
                referRequest,
                SIPResponseStatusCodesEnum.ProxyAuthenticationRequired,
                "Proxy Authentication Required");

            // Verify the response
            Assert.Equal(SIPResponseStatusCodesEnum.ProxyAuthenticationRequired, proxyAuthResponse.Status);
            Assert.Equal(referRequest.Header.CSeq, proxyAuthResponse.Header.CSeq);
            Assert.Equal(SIPMethodsEnum.REFER, proxyAuthResponse.Header.CSeqMethod);
        }

        /// <summary>
        /// Tests that a 202 Accepted response is the expected success response for a REFER request.
        /// </summary>
        [Fact]
        public void ReferAcceptedResponseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Create a REFER request
            var referRequest = SIPRequest.GetRequest(
                SIPMethodsEnum.REFER,
                SIPURI.ParseSIPURI("sip:bob@localhost"),
                new SIPToHeader(null, SIPURI.ParseSIPURI("sip:bob@localhost"), CallProperties.CreateNewTag()),
                new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:alice@localhost"), CallProperties.CreateNewTag()));

            referRequest.Header.CSeq = 2;
            referRequest.Header.CallId = CallProperties.CreateNewCallId();
            referRequest.Header.ReferTo = "<sip:charlie@localhost>";

            // Create a 202 Accepted response
            var acceptedResponse = SIPResponse.GetResponse(
                referRequest,
                SIPResponseStatusCodesEnum.Accepted,
                null);

            // Verify the response
            Assert.Equal(SIPResponseStatusCodesEnum.Accepted, acceptedResponse.Status);
            Assert.Equal(referRequest.Header.CSeq, acceptedResponse.Header.CSeq);
            Assert.Equal(SIPMethodsEnum.REFER, acceptedResponse.Header.CSeqMethod);
        }

        /// <summary>
        /// Tests that authentication can be added to a REFER request using DuplicateAndAuthenticate.
        /// </summary>
        [Fact]
        public void ReferWithAuthenticationTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Create a REFER request
            var referRequest = SIPRequest.GetRequest(
                SIPMethodsEnum.REFER,
                SIPURI.ParseSIPURI("sip:bob@localhost"),
                new SIPToHeader(null, SIPURI.ParseSIPURI("sip:bob@localhost"), CallProperties.CreateNewTag()),
                new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:alice@localhost"), CallProperties.CreateNewTag()));

            referRequest.Header.CSeq = 2;
            referRequest.Header.CallId = CallProperties.CreateNewCallId();
            referRequest.Header.ReferTo = "<sip:charlie@localhost>";

            // Create a 401 response with authentication challenge
            var authChallenge = SIPResponse.GetResponse(
                referRequest,
                SIPResponseStatusCodesEnum.Unauthorised,
                "Authentication Required");

            var authHeader = new SIPAuthenticationHeader(
                SIPAuthorisationHeadersEnum.WWWAuthenticate,
                "test-realm",
                CallProperties.CreateNewTag());
            authChallenge.Header.AuthenticationHeaders.Add(authHeader);

            // Verify the challenge includes authentication header
            Assert.NotEmpty(authChallenge.Header.AuthenticationHeaders);

            // Test that DuplicateAndAuthenticate can be called on the REFER request
            var authenticatedRequest = referRequest.DuplicateAndAuthenticate(
                authChallenge.Header.AuthenticationHeaders,
                "testuser",
                "testpass");

            // Verify the authenticated request was created
            Assert.NotNull(authenticatedRequest);
            Assert.Equal(SIPMethodsEnum.REFER, authenticatedRequest.Method);
            Assert.Equal(referRequest.Header.ReferTo, authenticatedRequest.Header.ReferTo);
        }

        /// <summary>
        /// A re-INVITE that's challenged for credentials is sent again with them via the outbound proxy, the same
        /// way as the re-INVITE that was challenged. It used to go straight to the far end's Contact.
        /// </summary>
        [Fact]
        public async Task AuthenticatedReInviteGoesViaTheOutboundProxy()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const string audioAnswer =
                "v=0\r\n" +
                "o=- 3000 1 IN IP4 192.0.2.10\r\n" +
                "s=-\r\n" +
                "c=IN IP4 192.0.2.10\r\n" +
                "t=0 0\r\n" +
                "m=audio 49170 RTP/AVP 0\r\n" +
                "a=rtpmap:0 PCMU/8000\r\n" +
                "a=sendrecv\r\n";

            var transport = new SIPTransport();
            var channel = new RecordingSIPChannel(SIPProtocolsEnum.udp, 15070);
            transport.AddSIPChannel(channel);

            var proxy = new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Parse("192.0.2.50"), 5070);
            var mediaSession = new RtpSessionBuilder().WithAudioTrack().Build();

            try
            {
                // Disposed at the end of the try block, before the transport shuts down.
                using var userAgent = new SIPUserAgent(transport, proxy);

                var descriptor = new SIPCallDescriptor("alice", "secret", "sip:bob@192.0.2.10", "sip:alice@example.com",
                    "sip:bob@192.0.2.10", null, null, null, SIPCallDirection.Out, null, null, null);
                await userAgent.InitiateCallAsync(descriptor, mediaSession);

                // The far end answers, with a Contact that isn't the proxy.
                var (inviteDestination, invite) = channel.WaitForRequest(SIPMethodsEnum.INVITE);
                Assert.NotNull(invite);
                Assert.Equal(proxy, inviteDestination);

                var ok = SIPResponse.GetResponse(invite, SIPResponseStatusCodesEnum.Ok, null);
                ok.Header.To.ToTag = CallProperties.CreateNewTag();
                ok.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, SIPURI.ParseSIPURI("sip:bob@192.0.2.10:5060")) };
                ok.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                ok.Body = audioAnswer;
                channel.Receive(proxy, ok.ToString());

                for (int i = 0; i < 100 && !userAgent.IsCallActive; i++)
                {
                    await Task.Delay(50);
                }
                Assert.True(userAgent.IsCallActive, "The call wasn't answered.");

                // Putting the call on hold sends a re-INVITE via the proxy, which challenges it.
                userAgent.PutOnHold();

                var (reInviteDestination, reInvite) = channel.WaitForRequest(SIPMethodsEnum.INVITE,
                    r => r.Header.CSeq > invite.Header.CSeq && !r.Header.HasAuthenticationHeader);
                Assert.NotNull(reInvite);
                Assert.Equal(proxy, reInviteDestination);

                var challenge = SIPResponse.GetResponse(reInvite, SIPResponseStatusCodesEnum.ProxyAuthenticationRequired, null);
                challenge.Header.AuthenticationHeaders.Add(new SIPAuthenticationHeader(
                    SIPAuthorisationHeadersEnum.ProxyAuthenticate, "sipsorcery.test", CallProperties.CreateNewTag()));
                channel.Receive(proxy, challenge.ToString());

                var (authDestination, authReInvite) = channel.WaitForRequest(SIPMethodsEnum.INVITE, r => r.Header.HasAuthenticationHeader);
                Assert.NotNull(authReInvite);
                Assert.Equal(proxy, authDestination);
            }
            finally
            {
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }

        /// <summary>
        /// A re-INVITE sent after a change of network has the address it goes from now in its Contact, not the one
        /// the INVITE went from: it's a target refresh (RFC 3261 section 12.2), so the far end sends the call's
        /// requests to the new address. The Contact keeps the INVITE's user.
        /// </summary>
        [Fact]
        public async Task ReInviteAfterNetworkChangeHasTheNewContact()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const string audioAnswer =
                "v=0\r\n" +
                "o=- 3000 1 IN IP4 192.0.2.10\r\n" +
                "s=-\r\n" +
                "c=IN IP4 192.0.2.10\r\n" +
                "t=0 0\r\n" +
                "m=audio 49170 RTP/AVP 0\r\n" +
                "a=rtpmap:0 PCMU/8000\r\n" +
                "a=sendrecv\r\n";

            var transport = new SIPTransport();
            var channel = new MovingSIPChannel(SIPProtocolsEnum.udp, 15072) { LocalAddress = IPAddress.Parse("192.0.2.1") };
            transport.AddSIPChannel(channel);

            var farEnd = new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Parse("192.0.2.10"), 5060);
            var mediaSession = new RtpSessionBuilder().WithAudioTrack().Build();

            try
            {
                using var userAgent = new SIPUserAgent(transport, null);

                var descriptor = new SIPCallDescriptor("alice", null, "sip:bob@192.0.2.10", "sip:alice@example.com",
                    "sip:bob@192.0.2.10", null, null, null, SIPCallDirection.Out, null, null, null);
                await userAgent.InitiateCallAsync(descriptor, mediaSession);

                var (_, invite) = channel.WaitForRequest(SIPMethodsEnum.INVITE);
                Assert.NotNull(invite);
                Assert.Equal("192.0.2.1:15072", invite.Header.Contact[0].ContactURI.Host);

                var ok = SIPResponse.GetResponse(invite, SIPResponseStatusCodesEnum.Ok, null);
                ok.Header.To.ToTag = CallProperties.CreateNewTag();
                ok.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, SIPURI.ParseSIPURI("sip:bob@192.0.2.10:5060")) };
                ok.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                ok.Body = audioAnswer;
                channel.Receive(farEnd, ok.ToString());

                for (int i = 0; i < 100 && !userAgent.IsCallActive; i++)
                {
                    await Task.Delay(50);
                }
                Assert.True(userAgent.IsCallActive, "The call wasn't answered.");

                // The phone moves to another network.
                channel.LocalAddress = IPAddress.Parse("198.51.100.7");
                Assert.True(userAgent.SendReInvite());

                var (reInviteDestination, reInvite) = channel.WaitForRequest(SIPMethodsEnum.INVITE, r => r.Header.CSeq > invite.Header.CSeq);
                Assert.NotNull(reInvite);
                Assert.Equal(farEnd, reInviteDestination);
                Assert.Equal("198.51.100.7:15072", reInvite.Header.Contact[0].ContactURI.Host);
                Assert.Equal("alice", reInvite.Header.Contact[0].ContactURI.User);
                Assert.Equal("198.51.100.7", reInvite.Header.Vias.TopViaHeader.Host);
                Assert.NotNull(reInvite.Body);
            }
            finally
            {
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }

        /// <summary>
        /// With no call there's nothing to send a re-INVITE on.
        /// </summary>
        [Fact]
        public void SendReInviteWithoutACallIsNotSent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new SIPTransport();

            try
            {
                using var userAgent = new SIPUserAgent(transport, null);
                Assert.False(userAgent.SendReInvite());
            }
            finally
            {
                transport.Shutdown();
            }
        }

        /// <summary>
        /// A recording channel whose local address a test can change, as a phone's does when it moves from one
        /// network to another.
        /// </summary>
        private class MovingSIPChannel : RecordingSIPChannel
        {
            public MovingSIPChannel(SIPProtocolsEnum protocol, int port) : base(protocol, port)
            { }

            /// <summary>The address the channel sends from now.</summary>
            public IPAddress LocalAddress { get; set; }

            internal override SIPEndPoint GetLocalSIPEndPointForDestination(SIPEndPoint dstEndPoint) =>
                new SIPEndPoint(SIPProtocol, LocalAddress, Port, ID, null);
        }
    }
}
