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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.SIP.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPTransactionEngineUnitTest
    {
        private const int TRANSACTION_EXCHANGE_TIMEOUT_MS = 15000;

        private Microsoft.Extensions.Logging.ILogger logger = null;
        protected static readonly string m_CRLF = SIPConstants.CRLF;

        public SIPTransactionEngineUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        //[Fact]
        //public void DuplicateTransactionUnitTest()
        //{
        //    SIPTransactionEngine clientEngine = new SIPTransactionEngine();

        //    SIPURI dummyURI = SIPURI.ParseSIPURI("sip:dummy@mysipswitch.com");
        //    SIPRequest inviteRequest = GetDummyINVITERequest(dummyURI);

        //    SIPEndPoint dummySIPEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Loopback, 1234));
        //    UACInviteTransaction clientTransaction = new UACInviteTransaction(new SIPTransport(MockSIPDNSManager.Resolve, clientEngine), inviteRequest, null);
        //    //clientEngine.AddTransaction(clientTransaction);

        //    Assert.Throws<ApplicationException>(() => clientEngine.AddTransaction(clientTransaction));
        //}

        /// <summary>
        /// Tests that the transaction ID is correctly generated and matched for a request and response pair.
        /// </summary>
        [Fact]
        public void MatchOnRequestAndResponseTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport sipTransport = new SIPTransport();
            SIPTransactionEngine transactionEngine = sipTransport.m_transactionEngine;

            SIPRequest inviteRequest = SIPRequest.ParseSIPRequest($"INVITE sip:dummy@127.0.0.1:12014 SIP/2.0{m_CRLF}Via: SIP/2.0/UDP 127.0.0.1:1234;branch=z9hG4bK5f37455955ca433a902f8fea0ce2dc27{m_CRLF}To: <sip:dummy@127.0.0.1:12014>{m_CRLF}From: <sip:unittest@mysipswitch.com>;tag=2062917371{m_CRLF}Call-ID: 8ae45c15425040179a4285d774ccbaf6{m_CRLF}CSeq: 1 INVITE{m_CRLF}Contact: <sip:127.0.0.1:1234>{m_CRLF}Max-Forwards: 70{m_CRLF}User-Agent: unittest{m_CRLF}Content-Length: 5{m_CRLF}Content-Type: application/sdp{m_CRLF}{m_CRLF}dummy");

            SIPTransaction tx = new UACInviteTransaction(sipTransport, inviteRequest, null);
            transactionEngine.AddTransaction(tx);

            SIPResponse sipResponse = SIPResponse.ParseSIPResponse($"SIP/2.0 603 Nothing listening{m_CRLF}Via: SIP/2.0/UDP 127.0.0.1:1234;branch=z9hG4bK5f37455955ca433a902f8fea0ce2dc27;rport=12013{m_CRLF}To: <sip:dummy@127.0.0.1:12014>{m_CRLF}From: <sip:unittest@mysipswitch.com>;tag=2062917371{m_CRLF}Call-ID: 8ae45c15425040179a4285d774ccbaf6{m_CRLF}CSeq: 1 INVITE{m_CRLF}Content-Length: 0{m_CRLF}{m_CRLF}");

            Assert.True(transactionEngine.GetTransaction(sipResponse) != null, "Transaction should have matched, check the hashing mechanism.");
        }

        /// <summary>
        /// Tests that a non-INVITE transaction created for a RECEIVED request is added to the
        /// transaction engine straight away, rather than when it first sends a response.
        /// </summary>
        /// <remarks>
        /// This is what lets a retransmitted request be recognised as a duplicate. An application
        /// handling something slow - a REFER being relayed to another leg, a MESSAGE being handed
        /// off - can take seconds to produce a final response, and every retransmission arriving in
        /// that window would otherwise be delivered to it as a brand new request.
        ///
        /// The equivalent registration for INVITE lives in the UASInviteTransaction constructor.
        /// This one was lost in Dec 2019 when the SIPTransport.CreateNonInviteTransaction factory,
        /// which used to do the adding, was removed in an async refactor.
        /// </remarks>
        [Fact]
        public void NonInviteServerTransactionAddedToEngineOnCreationTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport sipTransport = new SIPTransport();
            SIPTransactionEngine transactionEngine = sipTransport.m_transactionEngine;

            SIPRequest referRequest = ReceivedReferRequest();

            Assert.Null(transactionEngine.GetTransaction(referRequest));

            SIPNonInviteTransaction tx = new SIPNonInviteTransaction(sipTransport, referRequest, null);

            // Note what has deliberately NOT happened: no response of any kind has been sent.
            var matched = transactionEngine.GetTransaction(referRequest);

            Assert.NotNull(matched);
            Assert.Equal(tx.TransactionId, matched.TransactionId);
        }

        /// <summary>
        /// Tests that a non-INVITE transaction the application creates to SEND a request is not
        /// added to the engine until it is sent.
        /// </summary>
        /// <remarks>
        /// The other half of the rule, pinned so a change to one direction cannot quietly alter the
        /// other. The same class serves both roles and the received end point is what separates
        /// them, so an outbound transaction that registered on construction would put a transaction
        /// into the engine for a request that may never be sent at all.
        /// </remarks>
        [Fact]
        public void NonInviteClientTransactionNotAddedToEngineOnCreationTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport sipTransport = new SIPTransport();
            SIPTransactionEngine transactionEngine = sipTransport.m_transactionEngine;

            // Parsed from a string rather than from a receive buffer, so it carries no remote end
            // point: this is a request the application is about to send.
            SIPRequest referRequest = SIPRequest.ParseSIPRequest(ReferRequestText());

            Assert.Null(referRequest.RemoteSIPEndPoint);

            _ = new SIPNonInviteTransaction(sipTransport, referRequest, null);

            Assert.Null(transactionEngine.GetTransaction(referRequest));
        }

        /// <summary>
        /// A REFER as it arrives off the wire, with the end point it was received from set.
        /// </summary>
        private SIPRequest ReceivedReferRequest()
        {
            var buffer = SIPMessageBuffer.ParseSIPMessage(
                System.Text.Encoding.UTF8.GetBytes(ReferRequestText()),
                new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Loopback, 5060),
                new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Loopback, 1234));

            return SIPRequest.ParseSIPRequest(buffer);
        }

        private string ReferRequestText() =>
            $"REFER sip:dummy@127.0.0.1:12014 SIP/2.0{m_CRLF}" +
            $"Via: SIP/2.0/UDP 127.0.0.1:1234;branch=z9hG4bK4e2f1c9d1b4a4f0d9a6e2c7b3f8a5d1e{m_CRLF}" +
            $"To: <sip:dummy@127.0.0.1:12014>;tag=8675309{m_CRLF}" +
            $"From: <sip:unittest@mysipswitch.com>;tag=2062917371{m_CRLF}" +
            $"Call-ID: 4d8f2a1b6c3e4a7d9b0f5e8c2a1d6b3f{m_CRLF}" +
            $"CSeq: 4 REFER{m_CRLF}" +
            $"Contact: <sip:127.0.0.1:1234>{m_CRLF}" +
            $"Refer-To: <sip:target@mysipswitch.com>{m_CRLF}" +
            $"Max-Forwards: 70{m_CRLF}" +
            $"User-Agent: unittest{m_CRLF}" +
            $"Content-Length: 0{m_CRLF}{m_CRLF}";

        /// <summary>
        /// Tests the production and recognition of an ACK request for this transaction engine.
        /// The test uses two different transaction engine instances with one acting as the client and one as the server.
        /// </summary>
        [Fact]
        [Trait("Category", "txintegration")]
        public async Task AckRecognitionUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport clientTransport = null;
            SIPTransport serverTransport = null;

            try
            {
                TaskCompletionSource<bool> uasConfirmedTask = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<bool> uacConfirmedTask = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

                // Client side of the call.
                clientTransport = new SIPTransport();
                clientTransport.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(IPAddress.Loopback, 0)));
                var clientEngine = clientTransport.m_transactionEngine;
                SetTransportTraceEvents(clientTransport);

                // Server side of the call.
                UASInviteTransaction serverTransaction = null;
                serverTransport = new SIPTransport();
                serverTransport.AddSIPChannel(new SIPUDPChannel(new IPEndPoint(IPAddress.Loopback, 0)));
                SIPTransactionEngine serverEngine = serverTransport.m_transactionEngine;
                SetTransportTraceEvents(serverTransport);
                serverTransport.SIPTransportRequestReceived += (localEndPoint, remoteEndPoint, sipRequest) =>
                {
                    logger.LogDebug("Server Transport Request In: {Method}.", sipRequest.Method);
                    serverTransaction = new UASInviteTransaction(serverTransport, sipRequest, null);
                    SetTransactionTraceEvents(serverTransaction);
                    //serverTransaction.NewCallReceived += (lep, rep, sipTransaction, newCallRequest) =>
                    //{
                    //    logger.LogDebug("Server new call received.");
                    //    var busyResponse = SIPResponse.GetResponse(newCallRequest, SIPResponseStatusCodesEnum.BusyHere, null);
                    //    (sipTransaction as UASInviteTransaction).SendFinalResponse(busyResponse);
                    //    return Task.FromResult(SocketError.Success);
                    //};
                    serverTransaction.TransactionStateChanged += (tx) =>
                    {
                        if (serverTransaction.TransactionState == SIPTransactionStatesEnum.Confirmed)
                        {
                            if (!uasConfirmedTask.TrySetResult(true))
                            {
                                logger.LogWarning("AckRecognitionUnitTest: FAILED to set result on CompletionSource.");
                            }
                        }
                    };
                    SIPResponse busyHereResponse = SIPResponse.GetResponse(sipRequest, SIPResponseStatusCodesEnum.BusyHere, null);
                    serverTransaction.SendFinalResponse(busyHereResponse);

                    return Task.FromResult(0);
                };

                SIPURI dummyURI = new SIPURI("dummy", serverTransport.GetSIPChannels().First().ListeningEndPoint.ToString(), null, SIPSchemesEnum.sip);
                SIPRequest inviteRequest = GetDummyINVITERequest(dummyURI);

                // Send the invite to the server side.
                UACInviteTransaction clientTransaction = new UACInviteTransaction(clientTransport, inviteRequest, null);
                SetTransactionTraceEvents(clientTransaction);
                // The client reaching Confirmed is a separate asynchronous event from the server reaching
                // Confirmed: the server confirms when it receives the ACK, but that ACK can be sent from the
                // duplicate-response path (ResendAckRequest) while the client is still in the Completed state,
                // before the client's own transition to Confirmed has run. Waiting only on the server therefore
                // races the client's state and intermittently fails the client assertion. Signal explicitly
                // when the client reaches Confirmed and wait for both sides below.
                clientTransaction.TransactionStateChanged += (tx) =>
                {
                    if (clientTransaction.TransactionState == SIPTransactionStatesEnum.Confirmed)
                    {
                        uacConfirmedTask.TrySetResult(true);
                    }
                };
                clientEngine.AddTransaction(clientTransaction);
                clientTransaction.SendInviteRequest();

                var timeoutTask = Task.Delay(TimeSpan.FromMilliseconds(TRANSACTION_EXCHANGE_TIMEOUT_MS));
                var completed = await Task.WhenAny(Task.WhenAll(uasConfirmedTask.Task, uacConfirmedTask.Task), timeoutTask);

                if (completed == timeoutTask)
                {
                    logger.LogWarning("Tasks timed out");
                }

                Assert.True(clientTransaction.TransactionState == SIPTransactionStatesEnum.Confirmed, "Client transaction in incorrect state.");
                Assert.True(serverTransaction.TransactionState == SIPTransactionStatesEnum.Confirmed, "Server transaction in incorrect state.");
            }
            finally
            {
                clientTransport.Shutdown();
                serverTransport.Shutdown();
            }
        }

        [Fact]
        public void AckRecognitionIIUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport sipTransport = new SIPTransport();
            SIPTransactionEngine engine = sipTransport.m_transactionEngine;     // Client side of the INVITE.

            string inviteRequestStr =
                $"INVITE sip:303@sip.blueface.ie SIP/2.0{m_CRLF}Via: SIP/2.0/UDP 192.168.1.2:5065;rport;branch=z9hG4bKFBB7EAC06934405182D13950BD51F001{m_CRLF}From: SER Test X <sip:aaronxten@sip.blueface.ie:5065>;tag=196468136{m_CRLF}To: <sip:303@sip.blueface.ie>{m_CRLF}Contact: <sip:aaronxten@192.168.1.2:5065>{m_CRLF}Call-ID: A3DF9A04-0EFE-47E4-98B1-E18AA186F3D6@192.168.1.2{m_CRLF}CSeq: 49429 INVITE{m_CRLF}Max-Forwards: 70{m_CRLF}Content-Type: application/sdp{m_CRLF}User-Agent: Dummy{m_CRLF}{m_CRLF}";

            SIPRequest inviteRequest = SIPRequest.ParseSIPRequest(inviteRequestStr);

            // Server has received the invite.
            SIPEndPoint dummySIPEndPoint = new SIPEndPoint(new IPEndPoint(IPAddress.Loopback, 1234));
            UASInviteTransaction serverTransaction = new UASInviteTransaction(sipTransport, inviteRequest, null, true);
            engine.AddTransaction(serverTransaction);

            string ackRequestStr =
                $"ACK sip:303@sip.blueface.ie SIP/2.0{m_CRLF}Via: SIP/2.0/UDP 192.168.1.2:5065;rport;branch=z9hG4bKFBB7EAC06934405182D13950BD51F001{m_CRLF}From: SER Test X <sip:aaronxten@sip.blueface.ie:5065>;tag=196468136{m_CRLF}To: <sip:303@sip.blueface.ie>{m_CRLF}Contact: <sip:aaronxten@192.168.1.2:5065>{m_CRLF}Call-ID: A3DF9A04-0EFE-47E4-98B1-E18AA186F3D6@192.168.1.2{m_CRLF}CSeq: 49429 ACK{m_CRLF}Max-Forwards: 70{m_CRLF}User-Agent: Dummy{m_CRLF}{m_CRLF}";

            SIPRequest ackRequest = SIPRequest.ParseSIPRequest(ackRequestStr);

            SIPTransaction matchingTransaction = engine.GetTransaction(ackRequest);

            Assert.True(matchingTransaction.TransactionId == serverTransaction.TransactionId, "ACK transaction did not match INVITE transaction.");
        }

        /// <summary>
        /// Tests that an INVITE final response is sent as soon as it is queued rather than on the
        /// engine's next polling interval.
        /// </summary>
        /// <remarks>
        /// A UAS INVITE transaction is added to the engine when it is created, so queuing the final
        /// response later must still wake the engine. A median is used so a single slow scheduling
        /// of the engine thread cannot fail the test, while waiting for the 50ms poll would.
        /// </remarks>
        [Fact]
        public void InviteFinalResponseSentWithoutWaitingForPollUnitTest()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            const int attempts = 20;

            SIPEndPoint localEP = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 5060));
            SIPEndPoint remoteEP = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 5070));

            SIPTransport sipTransport = new SIPTransport();
            MockSIPChannel channel = new MockSIPChannel(localEP.GetIPEndPoint());
            sipTransport.AddSIPChannel(channel);

            try
            {
                var latencies = new List<double>();

                for (int i = 0; i < attempts; i++)
                {
                    string inviteRequestStr =
                        $"INVITE sip:bob@127.0.0.1:5060 SIP/2.0{m_CRLF}" +
                        $"Via: SIP/2.0/UDP 127.0.0.1:5070;branch=z9hG4bK{Guid.NewGuid():N}{m_CRLF}" +
                        $"From: <sip:alice@127.0.0.1:5070>;tag={CallProperties.CreateNewTag()}{m_CRLF}" +
                        $"To: <sip:bob@127.0.0.1:5060>{m_CRLF}" +
                        $"Call-ID: {CallProperties.CreateNewCallId()}{m_CRLF}" +
                        $"CSeq: 1 INVITE{m_CRLF}" +
                        $"Contact: <sip:alice@127.0.0.1:5070>{m_CRLF}" +
                        $"Max-Forwards: 70{m_CRLF}" +
                        $"Content-Length: 0{m_CRLF}{m_CRLF}";

                    SIPRequest inviteRequest = SIPRequest.ParseSIPRequest(SIPMessageBuffer.ParseSIPMessage(inviteRequestStr, localEP, remoteEP));
                    UASInviteTransaction uasTransaction = new UASInviteTransaction(sipTransport, inviteRequest, null);

                    // Let the engine settle into its polling wait with the transaction already pending.
                    System.Threading.Thread.Sleep(10);
                    channel.SIPMessageSent.Reset();

                    var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                    uasTransaction.SendFinalResponse(SIPResponse.GetResponse(inviteRequest, SIPResponseStatusCodesEnum.Ok, null));

                    Assert.True(channel.SIPMessageSent.WaitOne(TimeSpan.FromSeconds(5)), "The final response was not sent.");
                    latencies.Add(stopwatch.Elapsed.TotalMilliseconds);
                    Assert.StartsWith("SIP/2.0 200", channel.LastSIPMessageSent);
                }

                latencies.Sort();
                double median = latencies[attempts / 2];

                logger.LogDebug("Final response send latencies (ms): {Latencies}.", string.Join(", ", latencies.Select(x => x.ToString("0.0"))));

                Assert.True(median < 10, $"Median final response send latency was {median:0.0}ms, expected the engine to be woken immediately.");
            }
            finally
            {
                sipTransport.Shutdown();
            }
        }

        [Fact]
        public void CancelledInviteWithoutCancelledAt_ExpiresUsingCreatedFallback()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport sipTransport = new SIPTransport();
            SIPTransactionEngine engine = sipTransport.m_transactionEngine;

            SIPRequest inviteRequest = GetDummyINVITERequest(SIPURI.ParseSIPURI("sip:dummy@127.0.0.1:12014"));
            var tx = new UACInviteTransaction(sipTransport, inviteRequest, null);
            engine.AddTransaction(tx);

            tx.Created = DateTime.Now.AddMilliseconds(-(SIPTimings.T6 + 1000));

            var stateField = typeof(SIPTransaction).GetField("m_transactionState", BindingFlags.Instance | BindingFlags.NonPublic);
            stateField.SetValue(tx, SIPTransactionStatesEnum.Cancelled);

            var removeExpiredMethod = typeof(SIPTransactionEngine).GetMethod("RemoveExpiredTransactions", BindingFlags.Instance | BindingFlags.NonPublic);
            removeExpiredMethod.Invoke(engine, null);

            Assert.Null(engine.GetTransaction(inviteRequest));

            sipTransport.Shutdown();
        }

        [Fact]
        public void CancelledInviteWithRecentCancelledAt_IsNotExpired()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            SIPTransport sipTransport = new SIPTransport();
            SIPTransactionEngine engine = sipTransport.m_transactionEngine;

            SIPRequest inviteRequest = GetDummyINVITERequest(SIPURI.ParseSIPURI("sip:dummy@127.0.0.1:12014"));
            var tx = new UACInviteTransaction(sipTransport, inviteRequest, null);
            engine.AddTransaction(tx);

            // Flip to Cancelled BEFORE backdating Created. Otherwise there is a brief
            // window in which the transaction has an "old" Created timestamp but is
            // still in the Calling state, and the engine's background sweep thread
            // (started by SIPTransport's constructor) can match the
            // "now - Created >= T6, state == Calling/Trying" fall-through branch in
            // RemoveExpiredTransactions and remove the transaction before this test
            // ever calls the sweep itself. That manifested as a sporadic CI failure
            // on the order of ~5% of runs.
            tx.CancelCall();
            tx.Created = DateTime.Now.AddMilliseconds(-(SIPTimings.T6 * 2));

            var removeExpiredMethod = typeof(SIPTransactionEngine).GetMethod("RemoveExpiredTransactions", BindingFlags.Instance | BindingFlags.NonPublic);
            removeExpiredMethod.Invoke(engine, null);

            Assert.NotNull(engine.GetTransaction(inviteRequest));

            sipTransport.Shutdown();
        }

        private SIPRequest GetDummyINVITERequest(SIPURI dummyURI)
        {
            string dummyFrom = "<sip:unittest@mysipswitch.com>";
            SIPRequest inviteRequest = new SIPRequest(SIPMethodsEnum.INVITE, dummyURI);

            SIPHeader inviteHeader = new SIPHeader(SIPFromHeader.ParseFromHeader(dummyFrom), new SIPToHeader(null, dummyURI, null), 1, CallProperties.CreateNewCallId());
            inviteHeader.From.FromTag = CallProperties.CreateNewTag();
            inviteHeader.Contact = new List<SIPContactHeader> { SIPContactHeader.GetDefaultSIPContactHeader(inviteRequest.URI.Scheme) };
            inviteHeader.CSeqMethod = SIPMethodsEnum.INVITE;
            inviteHeader.UserAgent = "unittest";
            inviteRequest.Header = inviteHeader;

            SIPViaHeader viaHeader = SIPViaHeader.GetDefaultSIPViaHeader();
            inviteRequest.Header.Vias.PushViaHeader(viaHeader);

            inviteRequest.Body = "dummy";
            inviteRequest.Header.ContentLength = inviteRequest.Body.Length;
            inviteRequest.Header.ContentType = "application/sdp";

            return inviteRequest;
        }

        void SetTransportTraceEvents(SIPTransport transport)
        {
            transport.SIPBadRequestInTraceEvent += transport_SIPBadRequestInTraceEvent;
            transport.SIPBadResponseInTraceEvent += transport_SIPBadResponseInTraceEvent;
            transport.SIPRequestInTraceEvent += transport_SIPRequestInTraceEvent;
            transport.SIPRequestOutTraceEvent += transport_SIPRequestOutTraceEvent;
            transport.SIPResponseInTraceEvent += transport_SIPResponseInTraceEvent;
            transport.SIPResponseOutTraceEvent += transport_SIPResponseOutTraceEvent;
            transport.STUNRequestReceived += transport_STUNRequestReceived;
        }

        void SetTransactionTraceEvents(SIPTransaction transaction)
        {
            transaction.TransactionStateChanged += new SIPTransactionStateChangeDelegate(transaction_TransactionStateChanged);
            transaction.TransactionTraceMessage += new SIPTransactionTraceMessageDelegate(transaction_TransactionTraceMessage);
        }

        void transaction_TransactionTraceMessage(SIPTransaction sipTransaction, string message)
        {
            logger.LogDebug("{TransactionType} Trace ({TransactionId}): {Message}", sipTransaction.GetType(), sipTransaction.TransactionId, message);
        }

        void transaction_TransactionStateChanged(SIPTransaction sipTransaction)
        {
            logger.LogDebug("{TransactionType} State Change ({TransactionId}): {TransactionState}", sipTransaction.GetType(), sipTransaction.TransactionId, sipTransaction.TransactionState);
        }

        void transaction_TransactionRemoved(SIPTransaction sipTransaction)
        {
            logger.LogDebug("{TransactionType} Removed ({TransactionId})", sipTransaction.GetType(), sipTransaction.TransactionId);
        }

        void transport_UnrecognisedMessageReceived(SIPEndPoint localEndPoint, SIPEndPoint fromEndPoint, byte[] buffer)
        {
            logger.LogDebug("Unrecognised: {LocalEndPoint}<-{FromEndPoint} {BufferLength} bytes.", localEndPoint, fromEndPoint, buffer.Length);
        }

        void transport_STUNRequestReceived(IPEndPoint receivedEndPoint, IPEndPoint remoteEndPoint, byte[] buffer, int bufferLength)
        {
            logger.LogDebug("STUN: {ReceivedEndPoint}<-{RemoteEndPoint} {BufferLength} bufferLength.", receivedEndPoint, remoteEndPoint.ToString(), buffer.Length);
        }

        void transport_SIPResponseOutTraceEvent(SIPEndPoint localEndPoint, SIPEndPoint toEndPoint, SIPResponse sipResponse)
        {
            logger.LogDebug("Response Out: {LocalEndPoint}->{ToEndPoint}\n{SIPResponse}", localEndPoint, toEndPoint.ToString(), sipResponse.ToString());
        }

        void transport_SIPResponseInTraceEvent(SIPEndPoint localEndPoint, SIPEndPoint fromEndPoint, SIPResponse sipResponse)
        {
            logger.LogDebug("Response In: {LocalEndPoint}<-{FromEndPoint}\n{SIPResponse}", localEndPoint, fromEndPoint, sipResponse.ToString());
        }

        void transport_SIPRequestOutTraceEvent(SIPEndPoint localEndPoint, SIPEndPoint toEndPoint, SIPRequest sipRequest)
        {
            logger.LogDebug("Request Out: {LocalEndPoint}->{ToEndPoint}\n{SIPRequest}", localEndPoint, toEndPoint, sipRequest.ToString());
        }

        void transport_SIPRequestInTraceEvent(SIPEndPoint localEndPoint, SIPEndPoint fromEndPoint, SIPRequest sipRequest)
        {
            logger.LogDebug("Request In: {LocalEndPoint}<-{FromEndPoint}\n{SIPRequest}", localEndPoint, fromEndPoint, sipRequest.ToString());
        }

        void transport_SIPBadResponseInTraceEvent(SIPEndPoint localEndPoint, SIPEndPoint fromEndPoint, string message, SIPValidationFieldsEnum errorField, string rawMessage)
        {
            logger.LogDebug("Bad Response: {LocalEndPoint}<-{FromEndPoint} {ErrorField}. {Message}\n{RawMessage}", localEndPoint, fromEndPoint, errorField, message, rawMessage);
        }

        void transport_SIPBadRequestInTraceEvent(SIPEndPoint localEndPoint, SIPEndPoint fromEndPoint, string message, SIPValidationFieldsEnum errorField, string rawMessage)
        {
            logger.LogDebug("Bad Request: {LocalEndPoint}<-{FromEndPoint} {ErrorField}.{Message}\n{RawMessage}", localEndPoint, fromEndPoint, errorField, message, rawMessage);
        }
    }
}
