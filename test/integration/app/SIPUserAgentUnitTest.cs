//-----------------------------------------------------------------------------
// Filename: SIPUserAgentUnitTest.cs
//
// Description: Unit tests for the SIPUserAgent class.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 17 Dec 2019	Aaron Clauson   Created, Dublin, Ireland.
// 14 Dec 2020  Aaron Clauson   Moved from unit to integration tests (while not 
//              really integration tests the duration is long'ish for a unit test).
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Polyfills;
using SIPSorcery.Media;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.SIP.IntegrationTests
{
    [Trait("Category", "integration")]
    public class SIPUserAgentUnitTest
    {
        private Microsoft.Extensions.Logging.ILogger logger = null;

        public SIPUserAgentUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private string m_CRLF = SIPConstants.CRLF;

        private string CreateInviteRequestWithSdp() =>
            """
            INVITE sip:192.168.11.50:5060 SIP/2.0
            Via: SIP/2.0/UDP 192.168.11.50:60163;rport;branch=z9hG4bKPj869f70960bdd4204b1352eaf242a3691
            To: <sip:2@192.168.11.50>;tag=ZUJSXRRGXQ
            From: <sip:aaron@192.168.11.50>;tag=4a60ce364b774258873ff199e5e39938
            Call-ID: 17324d6df8744d978008c8997bfd208d
            CSeq: 3532 INVITE
            Contact: <sip:aaron@192.168.11.50:60163;ob>
            Max-Forwards: 70
            User-Agent: MicroSIP/3.19.22
            Allow: PRACK, INVITE, ACK, BYE, CANCEL, UPDATE, INFO, SUBSCRIBE, NOTIFY, REFER, MESSAGE, OPTIONS
            Supported: replaces, 100rel, timer, norefersub
            Content-Length: 343
            Content-Type: application/sdp
            Session-Expires: 1800
            Min-SE: 90

            v=0
            o=- 3785527268 3785527269 IN IP4 192.168.11.50
            s=pjmedia
            t=0 0
            m=audio 4032 RTP/AVP 0 101
            c=IN IP4 192.168.11.50
            a=rtpmap:0 PCMU/8000
            a=rtpmap:101 telephone-event/8000
            a=fmtp:101 0-16
            a=sendrecv
            """.ReplaceLineEndings(m_CRLF);

        /// <summary>
        /// Tests that the Blind Transfer function doesn't do anything unexpected. The transfer
        /// request should return false since the Accepted response never arrives.
        /// </summary>
        [Fact]
        public async Task BlindTransferUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            transport.AddSIPChannel(new MockSIPChannel(new System.Net.IPEndPoint(IPAddress.Any, 0)));

            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            var inviteReqStr = CreateInviteRequestWithSdp();

            SIPEndPoint dummySipEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Any, 0));
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(inviteReqStr, dummySipEndPoint, dummySipEndPoint);
            SIPRequest inviteReq = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            UASInviteTransaction uasTx = new UASInviteTransaction(transport, inviteReq, null);
            SIPServerUserAgent mockUas = new SIPServerUserAgent(transport, null, uasTx, null);
            await userAgent.Answer(mockUas, CreateMediaSession());

            CancellationTokenSource cts = new CancellationTokenSource();
            bool result = await userAgent.BlindTransfer(SIPURI.ParseSIPURIRelaxed("127.0.0.1"), TimeSpan.FromSeconds(2), cts.Token);

            Assert.False(result);
        }

        /// <summary>
        /// Tests that the Blind Transfer function can be cancelled properly.
        /// </summary>
        [Fact]
        public async Task BlindTransferCancelUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            transport.AddSIPChannel(new MockSIPChannel(new System.Net.IPEndPoint(IPAddress.Any, 0)));

            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            var inviteReqStr = CreateInviteRequestWithSdp();

            SIPEndPoint dummySipEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Any, 0));
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(inviteReqStr, dummySipEndPoint, dummySipEndPoint);
            SIPRequest inviteReq = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            UASInviteTransaction uasTx = new UASInviteTransaction(transport, inviteReq, null);
            SIPServerUserAgent mockUas = new SIPServerUserAgent(transport, null, uasTx, null);
            await userAgent.Answer(mockUas, CreateMediaSession());

            CancellationTokenSource cts = new CancellationTokenSource();
            var blindTransferTask = userAgent.BlindTransfer(SIPURI.ParseSIPURIRelaxed("127.0.0.1"), TimeSpan.FromSeconds(2), cts.Token);

            cts.Cancel();

            Assert.False(await blindTransferTask);

            //await Assert.ThrowsAnyAsync<TaskCanceledException>(async () => { bool result = ; });
        }

        /// <summary>
        /// Tests that the answering and hanging up a mock call work as expected.
        /// </summary>
        [Fact]
        public async Task HangupUserAgentUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            MockSIPChannel mockChannel = new MockSIPChannel(new System.Net.IPEndPoint(IPAddress.Any, 0));
            transport.AddSIPChannel(mockChannel);

            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            var inviteReqStr = CreateInviteRequestWithSdp();

            SIPEndPoint dummySipEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Loopback, 0));
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(inviteReqStr, dummySipEndPoint, dummySipEndPoint);
            SIPRequest inviteReq = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            UASInviteTransaction uasTx = new UASInviteTransaction(transport, inviteReq, null);
            SIPServerUserAgent mockUas = new SIPServerUserAgent(transport, null, uasTx, null);
            await userAgent.Answer(mockUas, CreateMediaSession());

            // Incremented Cseq and modified Via header from original request. Means the request is the same dialog but different tx.
            var inviteReqStr2 =
                """
                BYE sip:192.168.11.50:5060 SIP/2.0
                Via: SIP/2.0/UDP 192.168.11.50:60163;rport;branch=z9hG4bKPj869f70960bdd4204b1352eaf242a3700
                To: <sip:2@192.168.11.50>;tag=ZUJSXRRGXQ
                From: <sip:aaron@192.168.11.50>;tag=4a60ce364b774258873ff199e5e39938
                Call-ID: 17324d6df8744d978008c8997bfd208d
                CSeq: 3533 BYE
                Contact: <sip:aaron@192.168.11.50:60163;ob>
                Max-Forwards: 70
                User-Agent: MicroSIP/3.19.22
                Allow: PRACK, INVITE, ACK, BYE, CANCEL, UPDATE, INFO, SUBSCRIBE, NOTIFY, REFER, MESSAGE, OPTIONS
                Supported: replaces, 100rel, timer, norefersub

                """.ReplaceLineEndings(m_CRLF);

            mockChannel.FireMessageReceived(dummySipEndPoint, dummySipEndPoint, Encoding.UTF8.GetBytes(inviteReqStr2));
        }

        /// <summary>
        /// Tests that an incoming call without an SDP body gets processed correctly.
        /// </summary>
        [Fact]
        public async Task IncomingCallNoSdpUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            transport.AddSIPChannel(new MockSIPChannel(new System.Net.IPEndPoint(IPAddress.Any, 0)));

            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            var inviteReqStr =
                """
                INVITE sip:192.168.11.50:5060 SIP/2.0
                Via: SIP/2.0/UDP 192.168.11.50:60163;rport;branch=z9hG4bKPj869f70960bdd4204b1352eaf242a3691
                To: <sip:2@192.168.11.50>;tag=ZUJSXRRGXQ
                From: <sip:aaron@192.168.11.50>;tag=4a60ce364b774258873ff199e5e39938
                Call-ID: 17324d6df8744d978008c8997bfd208d
                CSeq: 3532 INVITE
                Contact: <sip:aaron@192.168.11.50:60163;ob>
                Max-Forwards: 70
                Allow: PRACK, INVITE, ACK, BYE, CANCEL, UPDATE, INFO, SUBSCRIBE, NOTIFY, REFER, MESSAGE, OPTIONS
                Supported: replaces, 100rel, timer, norefersub
                Content-Length: 0
                Content-Type: application/sdp
                Session-Expires: 1800


                """.ReplaceLineEndings(m_CRLF);

            SIPEndPoint dummySipEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Loopback, 0));
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(inviteReqStr, dummySipEndPoint, dummySipEndPoint);
            SIPRequest inviteReq = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            var uas = userAgent.AcceptCall(inviteReq);
            await userAgent.Answer(uas, CreateMockVoIPMediaEndPoint());

            // The call attempt should timeout while waiting for the ACK request with the SDP answer.
            Assert.False(userAgent.IsCallActive);
        }

        /// <summary>
        /// Tests that an incoming call without an SDP body and that receives an ACK with an SDP answer
        /// gets processed correctly.
        /// </summary>
        [Fact]
        public async Task IncomingCallNoSdpWithACKUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            transport.AddSIPChannel(new MockSIPChannel(new System.Net.IPEndPoint(IPAddress.Any, 0)));
            var dummySep = SIPEndPoint.ParseSIPEndPoint("udp:127.0.0.1:5060");

            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            var inviteReqStr =
                """
                INVITE sip:1@127.0.0.1 SIP/2.0
                Via: SIP/2.0/UDP 127.0.0.1:51200;branch=z9hG4bKbeed9b0cde8d43cc8a2aae91526b6a1d;rport
                To: <sip:1@127.0.0.1>
                From: <sip:thisis@anonymous.invalid>;tag=GCLNRILCDU
                Call-ID: 7265e19f53a146a1bacdf4f4f8ea70b2
                CSeq: 1 INVITE
                Contact: <sip:127.0.0.1:51200>
                Max-Forwards: 70
                User-Agent: www.sipsorcery.com
                Content-Length: 0
                Content-Type: application/sdp


                """.ReplaceLineEndings(m_CRLF);

            SIPEndPoint dummySipEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Loopback, 0));
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(inviteReqStr, dummySipEndPoint, dummySipEndPoint);
            SIPRequest inviteReq = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            var uas = userAgent.AcceptCall(inviteReq);
            var mediaSession = CreateMediaSession();

            _ = Task.Run(async () =>
            {
                await Task.Delay(2000);

                var ackReqStr =
                    """
                    ACK sip:127.0.0.1:5060 SIP/2.0
                    Via: SIP/2.0/UDP 127.0.0.1:51200;branch=z9hG4bK76dfb1480ea14f778bd24afed1c8ded0;rport
                    To: <sip:1@127.0.0.1>;tag=YWPNZPMLPB
                    From: <sip:thisis@anonymous.invalid>;tag=GCLNRILCDU
                    Call-ID: 7265e19f53a146a1bacdf4f4f8ea70b2
                    CSeq: 1 ACK
                    Max-Forwards: 70
                    Content-Length: 160

                    v=0
                    o=- 67424 0 IN IP4 127.0.0.1
                    s=-
                    c=IN IP4 127.0.0.1
                    t=0 0
                    m=audio 16976 RTP/AVP 8 101
                    a=rtpmap:101 telephone-event/8000
                    a=fmtp:101 0-16
                    a=sendrecv


                    """.ReplaceLineEndings(m_CRLF);

                uas.ClientTransaction.ACKReceived(dummySep, dummySep, SIPRequest.ParseSIPRequest(ackReqStr));
            });

            await userAgent.Answer(uas, mediaSession);

            Assert.True(userAgent.IsCallActive);
        }

        /// <summary>
        /// Tests that the SIPUserAgent can correctly answer an audio only call and set the remote description.
        /// </summary>
        [Fact]
        public async Task AnswerAudioOnlyUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            string inviteReqStr = @"INVITE sip:dummy@0.0.0.0 SIP/2.0
Via: SIP/2.0/UDP 0.0.0.0;branch=z9hG4bK57441c4980b94e1686a06ae080be2935;rport
To: <sip:dummy@0.0.0.0>
From: <sip:0.0.0.0:0>;tag=MYILIYPHQD
Call-ID: ddf0e5a9687b4745925438da9000445d
CSeq: 1 INVITE
Max-Forwards: 70
Allow: ACK, BYE, CANCEL, INFO, INVITE, NOTIFY, OPTIONS, PRACK, REFER, REGISTER, SUBSCRIBE
Content-Length: 0

v=0
o=- 1838015445 0 IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 19762 RTP/AVP 0
a=rtpmap:0 PCMU/8000
a=sendrecv";

            SIPEndPoint dummySipEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Any, 0));
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(inviteReqStr, dummySipEndPoint, dummySipEndPoint);
            SIPRequest inviteReq = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            var uas = userAgent.AcceptCall(inviteReq);
            var result = await userAgent.Answer(uas, CreateMediaSession());

            Assert.True(result);
        }

        /// <summary>
        /// Tests that the SIPUserAgent can correctly place an audio only call and sets the remote description.
        /// </summary>
        [Fact]
        public async Task PlaceCallUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport serverTransport = new SIPTransport();
            SIPUDPChannel udpChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            serverTransport.AddSIPChannel(udpChannel);

            // Set up two user agents: one to answer the test call and one to place it.
            SIPUserAgent userAgentServer = new SIPUserAgent(serverTransport, null);
            SIPUserAgent userAgentClient = new SIPUserAgent(new SIPTransport(), null);

            serverTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
            {
                logger.LogDebug("Request received: {StatusLine}", req.StatusLine);

                var uas = userAgentServer.AcceptCall(req);
                var serverMediaEndPoint = CreateMockVoIPMediaEndPoint();
                var answerResult = await userAgentServer.Answer(uas, serverMediaEndPoint);

                logger.LogDebug("Server agent answer result {AnswerResult}.", answerResult);

                Assert.True(answerResult);
            };

            var dstUri = udpChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));

            logger.LogDebug("Attempting call to {Uri}.", dstUri.ToString());

            var clientMediaEndPoint = CreateMockVoIPMediaEndPoint();
            var callResult = await userAgentClient.Call(dstUri.ToString(), null, null, clientMediaEndPoint);

            logger.LogDebug("Client agent answer result {CallResult}.", callResult);

            Assert.True(callResult);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentClient.Dialogue.DialogueState);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentServer.Dialogue.DialogueState);
        }

        /// <summary>
        /// Tests that the SIPUserAgent can correctly place an audio only call and sets the remote description using sdp descriptor with empty content.
        /// </summary>
        [Fact]
        public async Task PlaceCallUsingSDPDescriptorWithEmptyContentUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport serverTransport = new SIPTransport();
            SIPUDPChannel udpChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            serverTransport.AddSIPChannel(udpChannel);

            // Set up two user agents: one to answer the test call and one to place it.
            SIPUserAgent userAgentServer = new SIPUserAgent(serverTransport, null);
            SIPUserAgent userAgentClient = new SIPUserAgent(new SIPTransport(), null);

            serverTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
            {
                logger.LogDebug("Request received: {StatusLine}", req.StatusLine);

                var uas = userAgentServer.AcceptCall(req);
                var serverMediaEndPoint = CreateMockVoIPMediaEndPoint();
                var answerResult = await userAgentServer.Answer(uas, serverMediaEndPoint);

                logger.LogDebug("Server agent answer result {AnswerResult}.", answerResult);

                Assert.True(answerResult);
            };

            var dstUri = udpChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));

            logger.LogDebug("Attempting call to {Uri}.", dstUri.ToString());

            var clientMediaEndPoint = CreateMockVoIPMediaEndPoint();
            var callDescriptor = CreateCallDescriptor(dstUri, SDP.SDP_MIME_CONTENTTYPE, null);
            var callResult = await userAgentClient.Call(callDescriptor, clientMediaEndPoint);

            logger.LogDebug("Client agent answer result {CallResult}.", callResult);

            Assert.True(callResult);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentClient.Dialogue.DialogueState);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentServer.Dialogue.DialogueState);
        }

        /// <summary>
        /// Tests that the SIPUserAgent will fail to place call with wrong custom content.
        /// </summary>

        [Fact]
        public async Task PlaceCallUsingSDPDescriptorWithWrongContentFailsUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport serverTransport = new SIPTransport();
            SIPUDPChannel udpChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            serverTransport.AddSIPChannel(udpChannel);

            // Set up two user agents: one to answer the test call and one to place it.
            SIPUserAgent userAgentServer = new SIPUserAgent(serverTransport, null);
            SIPUserAgent userAgentClient = new SIPUserAgent(new SIPTransport(), null);

            serverTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
            {
                logger.LogDebug("Request received: {StatusLine}", req.StatusLine);

                var uas = userAgentServer.AcceptCall(req);
                var serverMediaEndPoint = CreateMockVoIPMediaEndPoint();
                var answerResult = await userAgentServer.Answer(uas, serverMediaEndPoint);

                logger.LogDebug("Server agent answer result {AnswerResult}.", answerResult);

                Assert.True(answerResult);
            };

            var dstUri = udpChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));

            logger.LogDebug("Attempting call to {Uri}.", dstUri.ToString());

            var clientMediaEndPoint = CreateMockVoIPMediaEndPoint();
            var callDescriptor = CreateCallDescriptor(dstUri, "multipart/mixed", "wrongcontent");
            var callResult = await userAgentClient.Call(callDescriptor, clientMediaEndPoint);

            logger.LogDebug("Client agent answer result {CallResult}.", callResult);

            Assert.False(callResult);
        }

        /// <summary>
        /// Tests that the SIPUserAgent will place call with correct custom content.
        /// </summary>

        [Fact]
        public async Task PlaceCallUsingSDPDescriptorWithCustomContentUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport serverTransport = new SIPTransport();
            SIPUDPChannel udpChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            serverTransport.AddSIPChannel(udpChannel);

            // Set up two user agents: one to answer the test call and one to place it.
            SIPUserAgent userAgentServer = new SIPUserAgent(serverTransport, null);
            SIPUserAgent userAgentClient = new SIPUserAgent(new SIPTransport(), null);

            serverTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
            {
                logger.LogDebug("Request received: {StatusLine}", req.StatusLine);

                var uas = userAgentServer.AcceptCall(req);
                var serverMediaEndPoint = CreateMockVoIPMediaEndPoint();
                var answerResult = await userAgentServer.Answer(uas, serverMediaEndPoint);

                logger.LogDebug("Server agent answer result {AnswerResult}.", answerResult);

                Assert.True(answerResult);
            };

            var dstUri = udpChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));

            logger.LogDebug("Attempting call to {Uri}.", dstUri.ToString());

            var clientMediaEndPoint = CreateMockVoIPMediaEndPoint();
            var content = @"
v=0
o=- 1838015445 0 IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 19762 RTP/AVP 0
a=rtpmap:0 PCMU/8000
a=sendrecv";
            var callDescriptor = CreateCallDescriptor(dstUri, "multipart/mixed", content);
            var callResult = await userAgentClient.Call(callDescriptor, clientMediaEndPoint);

            logger.LogDebug("Client agent answer result {CallResult}.", callResult);

            Assert.True(callResult);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentClient.Dialogue.DialogueState);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentServer.Dialogue.DialogueState);
        }

        [Fact]
        public async Task PlaceCallUsingSDPDescriptorWithCustomMultiPartContentUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport serverTransport = new SIPTransport();
            SIPUDPChannel udpChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            serverTransport.AddSIPChannel(udpChannel);

            // Set up two user agents: one to answer the test call and one to place it.
            SIPUserAgent userAgentServer = new SIPUserAgent(serverTransport, null);
            SIPUserAgent userAgentClient = new SIPUserAgent(new SIPTransport(), null);

            serverTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
            {
                logger.LogDebug("Request received: {StatusLine}", req.StatusLine);

                var uas = userAgentServer.AcceptCall(req);
                var serverMediaEndPoint = CreateMockVoIPMediaEndPoint();
                var answerResult = await userAgentServer.Answer(uas, serverMediaEndPoint);

                logger.LogDebug("Server agent answer result {AnswerResult}.", answerResult);

                Assert.True(answerResult);
            };

            var dstUri = udpChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));

            logger.LogDebug("Attempting call to {Uri}.", dstUri.ToString());

            var clientMediaEndPoint = CreateMockVoIPMediaEndPoint();
            var content = @"
--testboundary 
v=0
o=- 1838015445 0 IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 19762 RTP/AVP 0
a=rtpmap:0 PCMU/8000
a=sendrecv
--testboundary 

some text
--testboundary 
Content-type: text/plain; charset=us-ascii 

 typed plain text

--testboundary-- 
";
            var callDescriptor = new SIPCallDescriptor(null, null,
                dstUri.ToString(), new SIPFromHeader("AAA", SIPURI.ParseSIPURI("sip:+11111111"), null).ToString(),
                null, null, new List<string> { "Custom header" }, null, SIPCallDirection.Out, "multipart/mixed; boundary=\"testboundary\"", content, null);
            var callResult = await userAgentClient.Call(callDescriptor, clientMediaEndPoint);

            logger.LogDebug("Client agent answer result {CallResult}.", callResult);

            Assert.True(callResult);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentClient.Dialogue.DialogueState);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentServer.Dialogue.DialogueState);
        }



        /// <summary>
        /// Tests that the SIPUserAgent can correctly deal with a call failure due to a mismatched audio codec.
        /// </summary>
        [Fact]
        public async Task PlaceCallMismatchedCapabilitiesUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport serverTransport = new SIPTransport();
            SIPUDPChannel udpChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            serverTransport.AddSIPChannel(udpChannel);

            // Set up two user agents: one to answer the test call and one to place it.
            SIPUserAgent userAgentServer = new SIPUserAgent(serverTransport, null);
            SIPUserAgent userAgentClient = new SIPUserAgent(new SIPTransport(), null);

            serverTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
            {
                logger.LogDebug("Request received: {StatusLine}", req.StatusLine);

                var uas = userAgentServer.AcceptCall(req);
                var serverAudioSession = CreateMockVoIPMediaEndPoint(format => format.Codec == AudioCodecsEnum.PCMU);

                var answerResult = await userAgentServer.Answer(uas, serverAudioSession).ConfigureAwait(false);

                logger.LogDebug("Server agent answer result {AnswerResult}.", answerResult);

                Assert.False(answerResult);
            };

            var dstUri = udpChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));

            logger.LogDebug("Attempting call to {Uri}.", dstUri.ToString());

            var clientMediaEndPoint = CreateMockVoIPMediaEndPoint(format => format.Codec == AudioCodecsEnum.G722);
            var callResult = await userAgentClient.Call(dstUri.ToString(), null, null, clientMediaEndPoint);

            logger.LogDebug("Client agent answer result {CallResult }.", callResult);

            Assert.False(callResult);
        }

        /// <summary>
        /// Tests that the SIPUserAgent can correctly handle the condition where no local audio track has
        /// been added to the RTP session when an answer is attempted.
        /// </summary>
        [Fact]
        public async Task HandleMissingAudioTrackOnAnswerUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            string inviteReqStr = @"INVITE sip:dummy@0.0.0.0 SIP/2.0
Via: SIP/2.0/UDP 0.0.0.0;branch=z9hG4bK57441c4980b94e1686a06ae080be2935;rport
To: <sip:dummy@0.0.0.0>
From: <sip:0.0.0.0:0>;tag=MYILIYPHQD
Call-ID: ddf0e5a9687b4745925438da9000445d
CSeq: 1 INVITE
Max-Forwards: 70
Allow: ACK, BYE, CANCEL, INFO, INVITE, NOTIFY, OPTIONS, PRACK, REFER, REGISTER, SUBSCRIBE
Content-Length: 0

v=0
o=- 1838015445 0 IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 19762 RTP/AVP 0
a=rtpmap:0 PCMU/8000
a=sendrecv";

            SIPEndPoint dummySipEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Any, 0));
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(inviteReqStr, dummySipEndPoint, dummySipEndPoint);
            SIPRequest inviteReq = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            var uas = userAgent.AcceptCall(inviteReq);
            RTPSession rtpSession = new RTPSession(false, false, false);
            var result = await userAgent.Answer(uas, rtpSession);

            Assert.False(result);

            rtpSession.Close("normal");
        }

        /// <summary>
        /// Tests that the SIPUserAgent can correctly handle the condition where the port number
        /// supplied in the remote SDP is invalid. Originally the behaviour was to reject the SDP
        /// with the invalid port number. That has now been changed to use the SDP "ignore" port
        /// number and wait for the port to be set by some other means.
        /// </summary>
        [Fact]
        public async Task HandleInvalidSdpPortOnAnswerUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport transport = new SIPTransport();
            SIPUserAgent userAgent = new SIPUserAgent(transport, null);

            string inviteReqStr = @"INVITE sip:dummy@0.0.0.0 SIP/2.0
Via: SIP/2.0/UDP 0.0.0.0;branch=z9hG4bK57441c4980b94e1686a06ae080be2935;rport
To: <sip:dummy@0.0.0.0>
From: <sip:0.0.0.0:0>;tag=MYILIYPHQD 
Call-ID: ddf0e5a9687b4745925438da9000445d
CSeq: 1 INVITE
Max-Forwards: 70
Allow: ACK, BYE, CANCEL, INFO, INVITE, NOTIFY, OPTIONS, PRACK, REFER, REGISTER, SUBSCRIBE
Content-Length: 0

v=0
o=- 1838015445 0 IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 79762 RTP/AVP 0
a=rtpmap:0 PCMU/8000
a=sendrecv";

            SIPEndPoint dummySipEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Any, 0));
            SIPMessageBuffer sipMessageBuffer = SIPMessageBuffer.ParseSIPMessage(inviteReqStr, dummySipEndPoint, dummySipEndPoint);
            SIPRequest inviteReq = SIPRequest.ParseSIPRequest(sipMessageBuffer);

            var uas = userAgent.AcceptCall(inviteReq);

            RTPSession rtpSession = new RTPSession(false, false, false);
            MediaStreamTrack audioTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) });
            rtpSession.addTrack(audioTrack);

            var result = await userAgent.Answer(uas, rtpSession);

            Assert.True(result);

            rtpSession.Close("normal");
        }

        /// <summary>
        /// Tests that the SIPUserAgent can correctly place a call.
        /// </summary>
        [Fact]
        public async Task CheckCanPlaceCallUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // This transport will act as the call receiver. It allows the test to provide a 
            // tailored response to an incoming call.
            SIPTransport calleeTransport = new SIPTransport();

            // This transport will be used by the SIPUserAgent being tested to place the call.
            SIPTransport callerTransport = new SIPTransport();
            RTPSession rtpSession = new RTPSession(false, false, false);

            try
            {
                calleeTransport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
                calleeTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
                {
                    if (req.Method != SIPMethodsEnum.INVITE)
                    {
                        SIPResponse notAllowedResponse = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.MethodNotAllowed, null);
                        await calleeTransport.SendResponseAsync(notAllowedResponse);
                    }
                    else
                    {
                        UASInviteTransaction uasTransaction = new UASInviteTransaction(calleeTransport, req, null);
                        var uas = new SIPServerUserAgent(calleeTransport, null, uasTransaction, null);
                        uas.Progress(SIPResponseStatusCodesEnum.Trying, null, null, null, null);
                        uas.Progress(SIPResponseStatusCodesEnum.Ringing, null, null, null, null);

                        var answerSdp = @"
v=0
o=- 1838015445 0 IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 19762 RTP/AVP 0
a=rtpmap:0 PCMU/8000
a=sendrecv";
                        uas.Answer(SDP.SDP_MIME_CONTENTTYPE, answerSdp, null, SIPDialogueTransferModesEnum.NotAllowed);
                    }
                };

                SIPUserAgent userAgent = new SIPUserAgent(callerTransport, null);

                MediaStreamTrack audioTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) });
                rtpSession.addTrack(audioTrack);

                SIPURI dstUri = new SIPURI(SIPSchemesEnum.sip, calleeTransport.GetSIPChannels().First().ListeningSIPEndPoint);
                var result = await userAgent.Call(dstUri.ToString(), null, null, rtpSession);
                Assert.True(result);
            }
            finally
            {
                rtpSession?.Close("normal");
                callerTransport?.Shutdown();
                calleeTransport?.Shutdown();
            }
        }

        /// <summary>
        /// Tests that the SIPUserAgent can correctly handle the condition where the port number
        /// supplied in the remote SDP is invalid when a call attempt is made. Originally the 
        /// behaviour was to reject the SDP with the invalid port number. That has now been changed 
        /// to use the SDP "ignore" port number and wait for the port to be set by some other means.
        /// </summary>
        [Fact]
        public async Task HandleInvalidSdpPortOnPlaceCallUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // This transport will act as the call receiver. It allows the test to provide a 
            // tailored response to an incoming call.
            SIPTransport calleeTransport = new SIPTransport();

            // This transport will be used by the SIPUserAgent being tested to place the call.
            SIPTransport callerTransport = new SIPTransport();
            RTPSession rtpSession = new RTPSession(false, false, false);

            try
            {
                calleeTransport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
                calleeTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
                {
                    if (req.Method != SIPMethodsEnum.INVITE)
                    {
                        SIPResponse notAllowedResponse = SIPResponse.GetResponse(req, SIPResponseStatusCodesEnum.MethodNotAllowed, null);
                        await calleeTransport.SendResponseAsync(notAllowedResponse);
                    }
                    else
                    {
                        UASInviteTransaction uasTransaction = new UASInviteTransaction(calleeTransport, req, null);
                        var uas = new SIPServerUserAgent(calleeTransport, null, uasTransaction, null);
                        uas.Progress(SIPResponseStatusCodesEnum.Trying, null, null, null, null);
                        uas.Progress(SIPResponseStatusCodesEnum.Ringing, null, null, null, null);

                        var answerSdp = @"
v=0
o=- 1838015445 0 IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 79762 RTP/AVP 0
a=rtpmap:0 PCMU/8000
a=sendrecv";
                        uas.Answer(SDP.SDP_MIME_CONTENTTYPE, answerSdp, null, SIPDialogueTransferModesEnum.NotAllowed);
                    }
                };

                SIPUserAgent userAgent = new SIPUserAgent(callerTransport, null);

                MediaStreamTrack audioTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) });
                rtpSession.addTrack(audioTrack);

                SIPURI dstUri = new SIPURI(SIPSchemesEnum.sip, calleeTransport.GetSIPChannels().First().ListeningSIPEndPoint);
                var result = await userAgent.Call(dstUri.ToString(), null, null, rtpSession);
                Assert.True(result);
            }
            finally
            {
                rtpSession?.Close("normal");
                callerTransport?.Shutdown();
                calleeTransport?.Shutdown();
            }
        }

        /// <summary>
        /// Tests that the SIPUserAgent can correctly place and be the recipient of an attended transfer
        /// REFER request.
        /// </summary>
        /// <remarks>
        /// This test requires 4 SIPUserAgent instances:
        ///  - User Agent A is the original caller and transferrer.
        ///  - User Agent B calls User Agent D to create the call leg that will be replaced by the transfer.
        ///    This call leg would represent the original caller putting one call leg on hold and then
        ///    calling and talking to the transfer destination before completing the transfer,
        ///  - User Agent C receives and answers call from A and then at a later point gets a REFER 
        ///    request, also from A, to initiate the transfer,
        ///  - User Agent D receives and answer call from A and then at a later point receives a second
        ///    call from B that replaces the call with A.
        /// </remarks>
        [Fact]
        public async Task AttendedTransfereeUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            // User agents A and B can use the same transport as they don't auto-answer incoming calls.
            SIPTransport sipTransportCaller = new SIPTransport();
            sipTransportCaller.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
            var userAgentA = new SIPUserAgent(sipTransportCaller, null);
            var userAgentB = new SIPUserAgent(sipTransportCaller, null);

            SIPTransport sipTransportC = new SIPTransport();
            sipTransportC.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
            var userAgentC = new SIPUserAgent(sipTransportC, null);

            SIPTransport sipTransportD = new SIPTransport();
            sipTransportD.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
            var userAgentD = new SIPUserAgent(sipTransportD, null);

            logger.LogDebug("sip transport for UA's A and B listening on: {ListeningSIPEndPoint}.", sipTransportCaller.GetSIPChannels()[0].ListeningSIPEndPoint);
            logger.LogDebug("sip transport for UA C listening on: {ListeningSIPEndPoint}.", sipTransportC.GetSIPChannels()[0].ListeningSIPEndPoint);
            logger.LogDebug("sip transport for UA D listening on: {ListeningSIPEndPoint}.", sipTransportD.GetSIPChannels()[0].ListeningSIPEndPoint);

            // Set up auto-answer for UA's C and D:
            foreach (var userAgent in new List<SIPUserAgent> { userAgentC, userAgentD })
            {
                userAgent.ServerCallCancelled += (uas, req) => logger.LogDebug("Incoming call cancelled by remote party.");
                userAgent.OnCallHungup += (dialog) => logger.LogDebug("Call hungup by remote party.");
                userAgent.OnIncomingCall += async (ua, req) =>
                {
                    var uas = ua.AcceptCall(req);
                    bool answerResult = await ua.Answer(uas, CreateMediaSession());
                    logger.LogDebug("Answer incoming call result {AnswerResult}.", answerResult);
                };
                // Transfer requests are rejected unless the application explicitly permits them.
                userAgent.OnTransferRequested += (referTo, referredBy) =>
                {
                    logger.LogDebug("Transfer requested to {ReferTo}, accepting.", referTo);
                    return true;
                };
            }

            // Place the two calls from A to C and B to D.
            var dstUriC = sipTransportC.GetSIPChannels()[0].GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));
            logger.LogDebug("UA-A attempting call UA-C on {dstUriC}.", dstUriC);
            var callResultAtoC = await userAgentA.Call(dstUriC.ToString(), null, null, CreateMediaSession());
            logger.LogDebug("Client agent answer result for A to C {callResultAtoC}.", callResultAtoC);

            Assert.True(callResultAtoC);

            var dstUriD = sipTransportD.GetSIPChannels()[0].GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));
            logger.LogDebug("UA-B attempting call UA-D on {dstUriD}.", dstUriD);
            var callResultBtoD = await userAgentB.Call(dstUriD.ToString(), null, null, CreateMediaSession());
            logger.LogDebug("Client agent answer result for B to D {callResultBtoD}.", callResultBtoD);

            Assert.True(callResultBtoD);

            Assert.True(userAgentA.IsCallActive);
            Assert.True(userAgentB.IsCallActive);
            Assert.True(userAgentC.IsCallActive);
            Assert.True(userAgentD.IsCallActive);

            // Initiate attended transfer. A sends REFER request to C such that:
            // - A sends a REFER request to C,
            // - The REFER request Refer-To header tells C who to call and what to put in its INVITE request Replaces header,
            // - The INVITE from C to D tells D this new call from C replaces its call with B,
            // - When D answers it hangs up its call with B,
            // - When C gets the Ok response from C it hangs up its call with A.
            CancellationTokenSource cts = new CancellationTokenSource();
            bool transferResult = await userAgentA.AttendedTransfer(userAgentB.Dialogue, TimeSpan.FromSeconds(2), cts.Token);

            // This means the REFER request was accepted but the transfer still needs to be actioned.
            Assert.True(transferResult);

            // Give the transfer time to be processed.
            await Task.Delay(2000);

            Assert.False(userAgentA.IsCallActive);
            Assert.False(userAgentB.IsCallActive);
            Assert.True(userAgentC.IsCallActive);
            Assert.True(userAgentD.IsCallActive);

            sipTransportCaller.Shutdown();
            sipTransportC.Shutdown();
            sipTransportD.Shutdown();
        }

        /// <summary>
        /// Waits for a condition that is reached on another thread. The limit is only hit when the condition is never
        /// going to be met, it's well above what a busy CI machine needs. The caller asserts the outcome.
        /// </summary>
        private static async Task WaitForAsync(Func<bool> condition, int timeoutMilliseconds = 10000)
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (!condition() && waited.ElapsedMilliseconds < timeoutMilliseconds)
            {
                await Task.Delay(20);
            }
        }

        /// <summary>
        /// Checks that an incoming call can be cancelled after it has been accepted (set to ringing)
        /// by the receiver.
        /// </summary>
        [Fact]
        public async Task CancelCallUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport aliceTransport = new SIPTransport();
            aliceTransport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
            var alice = new SIPUserAgent(aliceTransport, null, true);
            SIPServerUserAgent uas = null;
            // Auto accept but NOT answering.
            alice.OnIncomingCall += (ua, req) => uas = ua.AcceptCall(req);

            SIPTransport bobTransport = new SIPTransport();
            bobTransport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
            var bob = new SIPUserAgent(bobTransport, null, true);

            var callTask = bob.Call(alice.ContactURI.ToString(), null, null, CreateMediaSession());

            // Alice's user agent sends the ringing response before AcceptCall returns, so wait for both.
            await WaitForAsync(() => (bob.IsRinging && uas != null) || callTask.IsCompleted);

            Assert.True(bob.IsRinging, "Bob's call didn't get to ringing.");
            Assert.NotNull(uas);
            Assert.False(uas.IsCancelled);

            bob.Cancel();

            await WaitForAsync(() => uas.IsCancelled);

            Assert.False(alice.IsCallActive);
            Assert.False(bob.IsCallActive);
            Assert.True(uas.IsCancelled);
        }

        /// <summary>
        /// Reproduces https://github.com/sipsorcery-org/sipsorcery/issues/1572: a user agent that
        /// cancels a call it placed, then answers an incoming call, must end that call properly: send a
        /// BYE when it hangs up, and reset when the caller hangs up.
        /// </summary>
        /// <param name="bobHangsUp">True for Bob, who cancelled and then answered, to hang up; false for
        /// Alice, the caller, to.</param>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task HangupAnsweredCallAfterCancelledCallUnitTest(bool bobHangsUp)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport aliceTransport = new SIPTransport();
            aliceTransport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
            var alice = new SIPUserAgent(aliceTransport, null, true);
            SIPServerUserAgent aliceUas = null;
            // Auto accept but NOT answering.
            alice.OnIncomingCall += (ua, req) => aliceUas = ua.AcceptCall(req);

            SIPTransport bobTransport = new SIPTransport();
            bobTransport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));
            var bob = new SIPUserAgent(bobTransport, null, true);
            var bobIncomingCall = new TaskCompletionSource<SIPServerUserAgent>(TaskCreationOptions.RunContinuationsAsynchronously);
            bob.OnIncomingCall += (ua, req) => bobIncomingCall.TrySetResult(ua.AcceptCall(req));

            int byesSentByBob = 0;
            bobTransport.SIPRequestOutTraceEvent += (lep, rep, req) =>
            {
                if (req.Method == SIPMethodsEnum.BYE)
                {
                    Interlocked.Increment(ref byesSentByBob);
                }
            };

            var aliceHungup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            alice.OnCallHungup += (dialogue) => aliceHungup.TrySetResult(true);
            var bobHungup = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bob.OnCallHungup += (dialogue) => bobHungup.TrySetResult(true);

            try
            {
                // Bob calls Alice and cancels before she answers.
                var bobCallTask = bob.Call(alice.ContactURI.ToString(), null, null, CreateMediaSession());

                // Alice's user agent sends the ringing response before AcceptCall returns, so wait for both.
                await WaitForAsync(() => (bob.IsRinging && aliceUas != null) || bobCallTask.IsCompleted);

                Assert.True(bob.IsRinging, "Bob's call didn't get to ringing.");
                Assert.NotNull(aliceUas);

                bob.Cancel();

                await Task.WhenAny(bobCallTask, Task.Delay(5000));
                Assert.True(bobCallTask.IsCompleted, "Bob's cancelled call attempt did not complete.");
                Assert.False(await bobCallTask);

                await WaitForAsync(() => aliceUas.IsCancelled);
                Assert.True(aliceUas.IsCancelled);
                Assert.False(bobHungup.Task.IsCompleted, "Cancelling a call attempt isn't the call being hungup.");

                // Alice calls Bob and he answers.
                var aliceCallTask = alice.Call(bob.ContactURI.ToString(), null, null, CreateMediaSession());

                await Task.WhenAny(bobIncomingCall.Task, Task.Delay(5000));
                Assert.True(bobIncomingCall.Task.IsCompleted, "Bob did not get Alice's call.");

                Assert.True(await bob.Answer(await bobIncomingCall.Task, CreateMediaSession()));

                await Task.WhenAny(aliceCallTask, Task.Delay(5000));
                Assert.True(aliceCallTask.IsCompleted, "Alice's call did not complete.");
                Assert.True(await aliceCallTask, "Alice's call was not answered.");
                Assert.True(alice.IsCallActive);
                Assert.True(bob.IsCallActive);

                if (bobHangsUp)
                {
                    // Bob hangs up: Alice must get a BYE.
                    bob.Hangup();
                }
                else
                {
                    // Alice hangs up: Bob must take her BYE as the end of the call.
                    alice.Hangup();
                }

                await Task.WhenAny(Task.WhenAll(aliceHungup.Task, bobHungup.Task), Task.Delay(3000));

                logger.LogDebug("BYEs sent by Bob {ByeCount}, Alice hungup {AliceHungup}, Bob hungup {BobHungup}, Alice call active {AliceActive}, Bob call active {BobActive}.",
                    byesSentByBob, aliceHungup.Task.IsCompleted, bobHungup.Task.IsCompleted, alice.IsCallActive, bob.IsCallActive);

                // With the call over Bob must be free to place another one.
                // OnCallHungup is raised just before the user agent lets go of the call.
                for (int i = 0; i < 50 && bob.Dialogue != null; i++)
                {
                    await Task.Delay(100);
                }

                string bobNextCallError = null;
                bob.ClientCallFailed += (uac, error, resp) => bobNextCallError ??= error;
                var bobNextCallTask = bob.Call(alice.ContactURI.ToString(), null, null, CreateMediaSession());
                await WaitForAsync(() => bob.IsRinging || bobNextCallTask.IsCompleted);
                bool bobNextCallRinging = bob.IsRinging;
                string bobNextCallRefusal = bobNextCallError;
                logger.LogDebug("Bob's next call ringing {BobRinging}, error {BobNextCallError}.", bobNextCallRinging, bobNextCallRefusal);
                bob.Cancel();
                await Task.WhenAny(bobNextCallTask, Task.Delay(2000));

                Assert.Equal(bobHangsUp ? 1 : 0, byesSentByBob);
                Assert.True(aliceHungup.Task.IsCompleted, "Alice's call was not hungup.");
                Assert.True(bobHungup.Task.IsCompleted, "Bob's call was not hungup.");
                Assert.False(alice.IsCallActive);
                Assert.False(bob.IsCallActive);
                Assert.Null(bobNextCallRefusal);
                Assert.True(bobNextCallRinging, "Bob's next call didn't get to ringing.");
            }
            finally
            {
                aliceTransport.Shutdown();
                bobTransport.Shutdown();
            }
        }

        /// <summary>
        /// Tests that the SIPUserAgent Hangup on an outgoing call works correctly.
        /// </summary>
        [Fact]
        public async Task HangupOutgoingCallUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport serverTransport = new SIPTransport();
            SIPUDPChannel udpChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            serverTransport.AddSIPChannel(udpChannel);

            // Set up two user agents: one to answer the test call and one to place it.
            // The hangup will be done on the user agent placing the call, which is the uac.
            SIPUserAgent userAgentServer = new SIPUserAgent(serverTransport, null);
            SIPUserAgent userAgentClient = new SIPUserAgent(new SIPTransport(), null);

            serverTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
            {
                logger.LogDebug("Request received: {StatusLine}", req.StatusLine);

                var uas = userAgentServer.AcceptCall(req);
                var serverMediaEndPoint = CreateMockVoIPMediaEndPoint();
                var answerResult = await userAgentServer.Answer(uas, serverMediaEndPoint);

                logger.LogDebug("Server agent answer result {AnswerResult}.", answerResult);

                Assert.True(answerResult);
            };

            var dstUri = udpChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));

            logger.LogDebug("Attempting call to {Uri}.", dstUri.ToString());

            var clientMediaEndPoint = CreateMockVoIPMediaEndPoint();
            var callResult = await userAgentClient.Call(dstUri.ToString(), null, null, clientMediaEndPoint);

            logger.LogDebug("Client agent answer result {CallResult }.", callResult);

            Assert.True(callResult);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentClient.Dialogue.DialogueState);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentServer.Dialogue.DialogueState);

            logger.LogDebug("Hanging up client user agent call leg.");

            userAgentClient.Hangup();
        }

        /// <summary>
        /// Tests that the SIPUserAgent Hangup on an incoming call works correctly.
        /// </summary>
        [Fact]
        public async Task HangupIncomingCallUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport serverTransport = new SIPTransport();
            SIPUDPChannel udpChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
            serverTransport.AddSIPChannel(udpChannel);

            // Set up two user agents: one to answer the test call and one to place it.
            // The hangup will be done on the user agent receiving the call, which is the uas.
            SIPUserAgent userAgentServer = new SIPUserAgent(serverTransport, null);
            SIPUserAgent userAgentClient = new SIPUserAgent(new SIPTransport(), null);

            serverTransport.SIPTransportRequestReceived += async (lep, rep, req) =>
            {
                logger.LogDebug("Request received: {StatusLine}", req.StatusLine);

                var uas = userAgentServer.AcceptCall(req);
                var serverMediaEndPoint = CreateMockVoIPMediaEndPoint();
                var answerResult = await userAgentServer.Answer(uas, serverMediaEndPoint);

                logger.LogDebug("Server agent answer result {AnswerResult}.", answerResult);

                Assert.True(answerResult);
            };

            var dstUri = udpChannel.GetContactURI(SIPSchemesEnum.sip, new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 0)));

            logger.LogDebug("Attempting call to {Uri}.", dstUri.ToString());

            var clientMediaEndPoint = CreateMockVoIPMediaEndPoint();
            var callResult = await userAgentClient.Call(dstUri.ToString(), null, null, clientMediaEndPoint);

            logger.LogDebug("Client agent answer result {CallResult }.", callResult);

            Assert.True(callResult);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentClient.Dialogue.DialogueState);
            Assert.Equal(SIPDialogueStateEnum.Confirmed, userAgentServer.Dialogue.DialogueState);

            logger.LogDebug("Hanging up client user agent call leg.");

            userAgentServer.Hangup();
        }

        private IMediaSession CreateMediaSession()
        {
            return new MockMediaSession();
        }

        private VoIPMediaSession CreateMockVoIPMediaEndPoint(Func<AudioFormat, bool> audioFormatFilter = null)
        {
            var audioSource = new AudioExtrasSource();
            audioSource.RestrictFormats(audioFormatFilter);

            MediaEndPoints mockEndPoints = new MediaEndPoints
            {
                AudioSource = audioSource
            };
            return new VoIPMediaSession(mockEndPoints);
        }

        private static SIPCallDescriptor CreateCallDescriptor(SIPURI dstUri, string contentType, string content)
        {
            return new SIPCallDescriptor(
                null,
                null,
                dstUri.ToString(),
                new SIPFromHeader("AAA", SIPURI.ParseSIPURI("sip:+11111111"), null).ToString(),
                null,
                null,
                //new List<string> { "Custom header" },
                null,
                null,
                SIPCallDirection.Out,
                contentType,
                content,
                null
                );
        }
    }
}
