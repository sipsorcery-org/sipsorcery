//-----------------------------------------------------------------------------
// Filename: SIPUserAgentDialogMatchingUnitTest.cs
//
// Description: Unit tests for how SIPUserAgent matches requests to its dialog.
// A request is within the dialog only if it has the dialog's Call-ID, the remote
// party's tag in From and ours in To (RFC 3261 section 12.2.2). One with the same
// Call-ID and other tags is a different dialog, such as one a forking proxy set
// up with another phone that answered the same INVITE, and its BYE must not end
// the call.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 20 Dec 2026  Aaron Clauson   Created.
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
using SIPSorcery.UnitTests;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPUserAgentDialogMatchingUnitTest
    {
        private readonly ILogger logger;

        public SIPUserAgentDialogMatchingUnitTest(ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Builds a request with the given Call-ID and tags, the way a request within a dialog is built.
        /// </summary>
        private static SIPRequest CreateInDialogRequest(SIPMethodsEnum method, string callId, string fromTag, string toTag, int cseq, IPEndPoint channelEndPoint)
        {
            var uri = SIPURI.ParseSIPURI($"sip:user@{channelEndPoint}");
            var toHeader = new SIPToHeader(null, uri, toTag);
            var fromHeader = new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:caller@127.0.0.1"), fromTag);

            var request = new SIPRequest(method, uri);
            var header = new SIPHeader(fromHeader, toHeader, cseq, callId);
            request.Header = header;
            header.CSeqMethod = method;
            header.Vias.PushViaHeader(new SIPViaHeader(channelEndPoint, CallProperties.CreateBranchId()));
            header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, uri) };
            header.MaxForwards = 70;

            return request;
        }

        private static void InjectRequest(RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, SIPRequest request)
        {
            var localEP = new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint);
            var remoteEP = new SIPEndPoint(SIPProtocolsEnum.udp, new IPEndPoint(IPAddress.Loopback, 5060));
            channel.FireMessageReceived(localEP, remoteEP, Encoding.UTF8.GetBytes(request.ToString()));
        }

        /// <summary>
        /// The responses the channel has sent for requests with the given method and Call-ID.
        /// </summary>
        private static List<SIPResponse> GetResponses(RecordingMockSIPChannel channel, SIPMethodsEnum method, string callId) =>
            channel.AllSentMessages
                .Where(x => x.StartsWith("SIP/2.0"))
                .Select(x => SIPResponse.ParseSIPResponse(x))
                .Where(x => x.Header.CSeqMethod == method && x.Header.CallId == callId)
                .ToList();

        /// <summary>
        /// Waits for a response to a request with the given method and Call-ID.
        /// </summary>
        private static async Task<SIPResponse> WaitForResponseAsync(RecordingMockSIPChannel channel, SIPMethodsEnum method, string callId)
        {
            for (int i = 0; i < 50; i++)
            {
                var response = GetResponses(channel, method, callId).FirstOrDefault();
                if (response != null)
                {
                    return response;
                }

                await Task.Delay(100);
            }

            return null;
        }

        /// <summary>
        /// A BYE with the call's Call-ID but a different tag for either party is for another dialog.
        /// With an exclusive transport it gets 481 and the call carries on. A different remote tag
        /// is what the BYE from a second phone a forking proxy reached looks like, when that phone's
        /// 200 OK went unacknowledged.
        /// </summary>
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task ByeForOtherDialogDoesNotEndCall(bool otherRemoteTag, bool otherLocalTag)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6181);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var agent = new SIPUserAgent(transport, null, isTransportExclusive: true);

            try
            {
                var (callId, mediaSession) = await SIPUserAgentSingleCallUnitTest.EstablishDialogAsync(agent, channel, channelEndPoint);
                var dialogue = agent.Dialogue;

                bool hungup = false;
                agent.OnCallHungup += (dialog) => hungup = true;

                var bye = CreateInDialogRequest(
                    SIPMethodsEnum.BYE,
                    callId,
                    otherRemoteTag ? CallProperties.CreateNewTag() : dialogue.RemoteTag,
                    otherLocalTag ? CallProperties.CreateNewTag() : dialogue.LocalTag,
                    dialogue.RemoteCSeq + 1,
                    channelEndPoint);

                InjectRequest(channel, channelEndPoint, bye);

                var response = await WaitForResponseAsync(channel, SIPMethodsEnum.BYE, callId);

                Assert.NotNull(response);
                Assert.Equal(SIPResponseStatusCodesEnum.CallLegTransactionDoesNotExist, response.Status);
                Assert.True(agent.IsCallActive, "The call should still be up.");
                Assert.Same(dialogue, agent.Dialogue);
                Assert.Equal(SIPDialogueStateEnum.Confirmed, dialogue.DialogueState);
                Assert.False(mediaSession.IsClosed, "The call's media session should not have been closed.");
                Assert.False(hungup, "OnCallHungup should not have been raised.");
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// A BYE with the call's Call-ID and both of its tags ends the call.
        /// </summary>
        [Fact]
        public async Task ByeForDialogEndsCall()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6182);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var agent = new SIPUserAgent(transport, null, isTransportExclusive: true);

            try
            {
                var (callId, _) = await SIPUserAgentSingleCallUnitTest.EstablishDialogAsync(agent, channel, channelEndPoint);
                var dialogue = agent.Dialogue;

                var bye = CreateInDialogRequest(SIPMethodsEnum.BYE, callId, dialogue.RemoteTag, dialogue.LocalTag, dialogue.RemoteCSeq + 1, channelEndPoint);
                InjectRequest(channel, channelEndPoint, bye);

                var response = await WaitForResponseAsync(channel, SIPMethodsEnum.BYE, callId);

                Assert.NotNull(response);
                Assert.Equal(SIPResponseStatusCodesEnum.Ok, response.Status);
                Assert.False(agent.IsCallActive, "The call should have ended.");
                Assert.Equal(SIPDialogueStateEnum.Terminated, dialogue.DialogueState);
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// When the transport is shared another agent may have the dialog a BYE with the call's
        /// Call-ID and other tags is for, so this agent leaves it alone: no response, and the call
        /// carries on.
        /// </summary>
        [Fact]
        public async Task ByeForOtherDialogIgnoredOnSharedTransport()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6183);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            var agent = new SIPUserAgent(transport, null);

            try
            {
                var (callId, _) = await SIPUserAgentSingleCallUnitTest.EstablishDialogAsync(agent, channel, channelEndPoint);
                var dialogue = agent.Dialogue;

                var bye = CreateInDialogRequest(SIPMethodsEnum.BYE, callId, CallProperties.CreateNewTag(), dialogue.LocalTag, dialogue.RemoteCSeq + 1, channelEndPoint);
                InjectRequest(channel, channelEndPoint, bye);

                await Task.Delay(1000);

                Assert.Empty(GetResponses(channel, SIPMethodsEnum.BYE, callId));
                Assert.True(agent.IsCallActive, "The call should still be up.");
                Assert.Equal(SIPDialogueStateEnum.Confirmed, dialogue.DialogueState);
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }
    }
}
