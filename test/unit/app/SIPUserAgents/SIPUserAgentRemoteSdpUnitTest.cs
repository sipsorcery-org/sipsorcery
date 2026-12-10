//-----------------------------------------------------------------------------
// Filename: SIPUserAgentRemoteSdpUnitTest.cs
//
// Description: Unit tests for how SIPUserAgent handles an SDP from the remote
// party that can't be used. It is a failed negotiation, like any other: the
// call is rejected or hung up. It used to be thrown, from handlers with nothing
// above them to catch it, which ended the process.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 10 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.Sys;
using SIPSorcery.UnitTests;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPUserAgentRemoteSdpUnitTest
    {
        private const int WAIT_TIMEOUT_MILLISECONDS = 5000;

        /// <summary>
        /// An SDP with an rtpmap whose payload type doesn't fit in RTP's 7 bits, ahead of usable formats.
        /// </summary>
        private const string RTPMAP_128_SDP =
            "v=0\r\n" +
            "o=- 1000 1000 IN IP4 127.0.0.1\r\n" +
            "s=-\r\n" +
            "c=IN IP4 127.0.0.1\r\n" +
            "t=0 0\r\n" +
            "m=audio 40002 RTP/AVP 0 101\r\n" +
            "a=rtpmap:128 opus/48000/2\r\n" +
            "a=rtpmap:0 PCMU/8000\r\n" +
            "a=rtpmap:101 telephone-event/8000\r\n" +
            "a=fmtp:101 0-16\r\n" +
            "a=sendrecv\r\n";

        private const string PCMU_SDP =
            "v=0\r\n" +
            "o=- 0 0 IN IP4 127.0.0.1\r\n" +
            "s=-\r\n" +
            "c=IN IP4 127.0.0.1\r\n" +
            "t=0 0\r\n" +
            "m=audio 49170 RTP/AVP 0\r\n" +
            "a=rtpmap:0 PCMU/8000\r\n";

        private static readonly SIPEndPoint RemoteSIPEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 5060));

        private readonly ILogger logger;

        public SIPUserAgentRemoteSdpUnitTest(ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A media session that throws when given the remote description, standing in for any description
        /// that can't be parsed or set.
        /// </summary>
        private class ThrowingMediaSession : MockMediaSession, IMediaSession
        {
            public new SetDescriptionResultEnum SetRemoteDescription(SdpType type, SDP sessionDescription)
                => throw new ApplicationException("The remote description can't be used.");
        }

        /// <summary>
        /// Verifies that a call we place that's answered with an rtpmap out of RTP's payload type range is set
        /// up with the answer's other formats. The answer used to throw out of an async void handler.
        /// </summary>
        [Fact]
        public async Task CallAnsweredWithRtpmapPayloadTypeOutOfRange()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6210);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var agent = new SIPUserAgent(transport, null);
            var mediaSession = new MockMediaSession();

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6211", null, null, mediaSession);

                await AnswerSentInviteAsync(channel, channelEndPoint, RTPMAP_128_SDP);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                Assert.True(await callTask, "The call was not set up.");
                Assert.Equal(new[] { 0, 101 }, mediaSession.RemoteDescription.Media.Single().MediaFormats.Keys);
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that a call we place that's answered with an SDP that can't be used fails and is hung up,
        /// as one answered without an SDP is, instead of the exception ending the process.
        /// </summary>
        [Fact]
        public async Task CallAnsweredWithUnusableSdpFails()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6212);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var agent = new SIPUserAgent(transport, null);
            string failureReason = null;
            agent.ClientCallFailed += (uac, error, resp) => failureReason = error;

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6213", null, null, new ThrowingMediaSession());

                await AnswerSentInviteAsync(channel, channelEndPoint, PCMU_SDP);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                Assert.False(await callTask, "The call should have failed.");
                Assert.NotNull(failureReason);
                Assert.False(agent.IsCallActive);
                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("BYE ")), "The answered call was not hung up.");
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that an incoming call whose offer has an rtpmap out of RTP's payload type range is answered
        /// with the offer's other formats. Answer() used to throw.
        /// </summary>
        [Fact]
        public async Task AnswerOfferWithRtpmapPayloadTypeOutOfRange()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6214);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var agent = new SIPUserAgent(transport, null);
            var mediaSession = new MockMediaSession();

            try
            {
                var request = await InjectInviteAsync(agent, channel, channelEndPoint, RTPMAP_128_SDP);
                var uas = agent.AcceptCall(request);

                Assert.True(await agent.Answer(uas, mediaSession), "The call was not answered.");
                Assert.Equal(new[] { 0, 101 }, mediaSession.RemoteDescription.Media.Single().MediaFormats.Keys);
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that an incoming call whose offer can't be used is rejected with 406 Not Acceptable and
        /// Answer() returns false, as its documentation says, instead of throwing.
        /// </summary>
        [Fact]
        public async Task AnswerOfferThatCannotBeUsedIsRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6215);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var agent = new SIPUserAgent(transport, null);
            var mediaSession = new ThrowingMediaSession();

            try
            {
                var request = await InjectInviteAsync(agent, channel, channelEndPoint, PCMU_SDP);
                var uas = agent.AcceptCall(request);

                Assert.False(await agent.Answer(uas, mediaSession), "The call should not have been answered.");
                Assert.True(mediaSession.IsClosed, "The media session was not closed.");
                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("SIP/2.0 406")), "The call was not rejected with 406.");
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that an incoming call without an offer, whose ACK doesn't have the answer either, is hung
        /// up and Answer() returns false. A null description used to go to the media session, which for an
        /// RTPSession throws.
        /// </summary>
        [Fact]
        public async Task AnswerAckWithoutSdpHangsUp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6216);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var agent = new SIPUserAgent(transport, null);
            var mediaSession = new MockMediaSession();

            try
            {
                var request = await InjectInviteAsync(agent, channel, channelEndPoint, null);
                var uas = agent.AcceptCall(request);

                var answerTask = agent.Answer(uas, mediaSession);

                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("SIP/2.0 200")), "The call was not answered.");
                var okResponse = SIPResponse.ParseSIPResponse(
                    SIPMessageBuffer.ParseSIPMessage(channel.AllSentMessages.First(x => x.StartsWith("SIP/2.0 200")), RemoteSIPEndPoint, RemoteSIPEndPoint));

                var ack = new SIPRequest(SIPMethodsEnum.ACK, okResponse.Header.Contact.Single().ContactURI);
                ack.Header = new SIPHeader(okResponse.Header.From, okResponse.Header.To, okResponse.Header.CSeq, okResponse.Header.CallId);
                ack.Header.CSeqMethod = SIPMethodsEnum.ACK;
                ack.Header.Vias.PushViaHeader(new SIPViaHeader(channelEndPoint, CallProperties.CreateBranchId()));
                ack.Header.MaxForwards = 70;
                channel.FireMessageReceived(new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint), RemoteSIPEndPoint, Encoding.UTF8.GetBytes(ack.ToString()));

                Assert.True(await WaitAsync(answerTask), "Answer() did not return.");
                Assert.False(await answerTask, "A call without an SDP answer in the ACK should not be set up.");
                Assert.True(mediaSession.IsClosed, "The media session was not closed.");
                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("BYE ")), "The call was not hung up.");
                Assert.Null(agent.Dialogue);

                // The failed call is no longer this user agent's: the next one is answered, not turned away as busy.
                var nextRequest = await InjectInviteAsync(agent, channel, channelEndPoint, PCMU_SDP);
                Assert.True(await agent.Answer(agent.AcceptCall(nextRequest), new MockMediaSession()), "The next call was not answered.");
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Waits for the INVITE the agent sends and answers it with a 200 OK carrying the SDP.
        /// </summary>
        private static async Task AnswerSentInviteAsync(RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, string sdp)
        {
            Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("INVITE ")), "The INVITE was not sent.");
            var invite = SIPRequest.ParseSIPRequest(
                SIPMessageBuffer.ParseSIPMessage(channel.AllSentMessages.First(x => x.StartsWith("INVITE ")), RemoteSIPEndPoint, RemoteSIPEndPoint));

            var okResponse = SIPResponse.GetResponse(invite, SIPResponseStatusCodesEnum.Ok, null);
            okResponse.Header.To.ToTag = CallProperties.CreateNewTag();
            okResponse.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, SIPURI.ParseSIPURI($"sip:callee@{invite.URI.Host}")) };
            okResponse.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
            okResponse.Header.ContentLength = Encoding.UTF8.GetByteCount(sdp);
            okResponse.Body = sdp;

            channel.FireMessageReceived(new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint), RemoteSIPEndPoint, Encoding.UTF8.GetBytes(okResponse.ToString()));
        }

        /// <summary>
        /// Injects an INVITE, with the SDP as its body if there is one, and returns the request the agent's
        /// incoming call handler was given.
        /// </summary>
        private static async Task<SIPRequest> InjectInviteAsync(SIPUserAgent agent, RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, string sdp)
        {
            var incomingCallReceived = new TaskCompletionSource<SIPRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            Action<SIPUserAgent, SIPRequest> handler = (ua, req) => incomingCallReceived.TrySetResult(req);
            agent.OnIncomingCall += handler;

            try
            {
                var uri = SIPURI.ParseSIPURI($"sip:user@{channelEndPoint}");
                var request = new SIPRequest(SIPMethodsEnum.INVITE, uri);
                request.Header = new SIPHeader(
                    new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:caller@127.0.0.1"), CallProperties.CreateNewTag()),
                    new SIPToHeader(null, uri, null),
                    1,
                    CallProperties.CreateNewCallId());
                request.Header.CSeqMethod = SIPMethodsEnum.INVITE;
                request.Header.Vias.PushViaHeader(new SIPViaHeader(channelEndPoint, CallProperties.CreateBranchId()));
                request.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, SIPURI.ParseSIPURI("sip:caller@127.0.0.1:5060")) };
                request.Header.MaxForwards = 70;

                if (sdp != null)
                {
                    request.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                    request.Body = sdp;
                }

                channel.FireMessageReceived(new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint), RemoteSIPEndPoint, Encoding.UTF8.GetBytes(request.ToString()));

                Assert.True(await WaitAsync(incomingCallReceived.Task), "OnIncomingCall did not fire.");
                return await incomingCallReceived.Task;
            }
            finally
            {
                agent.OnIncomingCall -= handler;
            }
        }

        private static async Task<bool> WaitAsync(Task task)
            => await Task.WhenAny(task, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == task;

        private static async Task<bool> WaitForSentAsync(RecordingMockSIPChannel channel, Func<string, bool> match)
        {
            for (int i = 0; i < WAIT_TIMEOUT_MILLISECONDS / 100; i++)
            {
                if (channel.AllSentMessages.Any(match))
                {
                    return true;
                }

                await Task.Delay(100);
            }

            return channel.AllSentMessages.Any(match);
        }
    }
}
