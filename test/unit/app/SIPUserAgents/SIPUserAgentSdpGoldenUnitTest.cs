//-----------------------------------------------------------------------------
// Filename: SIPUserAgentSdpGoldenUnitTest.cs
//
// Description: Golden tests for the SDP offer/answer SIPUserAgent does on top of
// its media session: the response to an INVITE and to each re-INVITE (hold, a
// codec we don't have, no SDP, resume), with the SDP in it and the state of the
// media session after. Each pins what happens today, in the Expected/ folder
// beside the SDP golden tests (test/unit/net/SDP/Golden), for step 1 of
// docs/sdp-negotiation-refactor.md, with the standards conflicts of section
// 1.6 of the plan marked: S8 for a 406, S1 for a rejected offer that changed
// the session.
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
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net;
using SIPSorcery.Net.UnitTests.Golden;
using SIPSorcery.UnitTests;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPUserAgentSdpGoldenUnitTest
    {
        private const int WAIT_TIMEOUT_MILLISECONDS = 5000;

        private static readonly IPEndPoint RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5060);

        private readonly ILogger logger;

        public SIPUserAgentSdpGoldenUnitTest(ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// An incoming call from Asterisk, answered, then re-INVITEs: hold, a codec we don't have,
        /// no SDP, and resume.
        /// </summary>
        [Fact]
        public async Task IncomingCallReInvites()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6301);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = RTPSessionSdpGoldenUnitTest.CreateSession(RTPSessionSdpGoldenUnitTest.SipSession.AudioVideo);
            var transcript = new SdpTranscript("SIPUserAgent: an incoming call and its re-INVITEs (RTPSession)");

            try
            {
                transcript.Step("INVITE: Asterisk's offer");
                var incoming = new TaskCompletionSource<SIPRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                agent.OnIncomingCall += (ua, req) => incoming.TrySetResult(req);
                string callId = CallProperties.CreateNewCallId();
                Inject(channel, channelEndPoint, CreateInvite(callId, channelEndPoint, SdpCorpus.AsteriskOffer));
                Assert.True(await Task.WhenAny(incoming.Task, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == incoming.Task, "OnIncomingCall did not fire.");

                var uas = agent.AcceptCall(await incoming.Task);
                transcript.Line($"answered: {await agent.Answer(uas, mediaSession)}");
                await RecordResponseAsync(transcript, channel, callId, 1);
                transcript.Block(SdpTranscript.Snapshot(mediaSession));

                int cseq = 1;
                await ReInviteAsync(transcript, agent, channel, channelEndPoint, mediaSession, ++cseq, "re-INVITE: hold (sendonly)", SdpCorpus.AsteriskHoldOffer);
                await ReInviteAsync(transcript, agent, channel, channelEndPoint, mediaSession, ++cseq, "re-INVITE: no codec in common", SdpCorpus.AudioOfferNoCommonCodec);
                await ReInviteAsync(transcript, agent, channel, channelEndPoint, mediaSession, ++cseq, "re-INVITE: no SDP, our offer in the 200", null, ackSdp: SdpCorpus.AsteriskHoldOffer + "m=video 0 RTP/AVP 96\r\n");
                await ReInviteAsync(transcript, agent, channel, channelEndPoint, mediaSession, ++cseq, "re-INVITE: resume (sendrecv)", SdpCorpus.AsteriskResumeOffer);

                SdpGolden.AssertMatches("SipUserAgent.IncomingCallReInvites", transcript.ToString());
            }
            finally
            {
                agent.Close();
                mediaSession.Close("test done");
                transport.Shutdown();
            }
        }

        /// <summary>
        /// An incoming call whose offer has nothing we can use.
        /// </summary>
        [Fact]
        public async Task IncomingCallNothingUsable()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6303);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = RTPSessionSdpGoldenUnitTest.CreateSession(RTPSessionSdpGoldenUnitTest.SipSession.AudioVideo);
            var transcript = new SdpTranscript("SIPUserAgent: an incoming call with no codec in common (RTPSession)");

            try
            {
                transcript.Step("INVITE: GSM only");
                var incoming = new TaskCompletionSource<SIPRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                agent.OnIncomingCall += (ua, req) => incoming.TrySetResult(req);
                string callId = CallProperties.CreateNewCallId();
                Inject(channel, channelEndPoint, CreateInvite(callId, channelEndPoint, SdpCorpus.AudioOfferNoCommonCodec));
                Assert.True(await Task.WhenAny(incoming.Task, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == incoming.Task, "OnIncomingCall did not fire.");

                var uas = agent.AcceptCall(await incoming.Task);
                transcript.Line($"answered: {await agent.Answer(uas, mediaSession)}");
                await RecordResponseAsync(transcript, channel, callId, 1);
                transcript.Line($"media session closed: {mediaSession.IsClosed}");

                SdpGolden.AssertMatches("SipUserAgent.IncomingCallNothingUsable", transcript.ToString());
            }
            finally
            {
                agent.Close();
                mediaSession.Close("test done");
                transport.Shutdown();
            }
        }

        /// <summary>
        /// An INVITE without SDP: our offer goes in the 200 OK and the answer comes in the ACK (RFC 3261
        /// section 13.2.1), which is applied as an answer since step 3 (S9). With SDES the ACK's keys
        /// complete the exchange; applied as an offer, as before, they waited for an answer of ours that
        /// never came.
        /// </summary>
        [Fact]
        public async Task IncomingCallWithoutOffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6305);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = RTPSessionSdpGoldenUnitTest.CreateSession(RTPSessionSdpGoldenUnitTest.SipSession.AudioSdes);
            var transcript = new SdpTranscript("SIPUserAgent: an incoming call without an offer, with SDES (RTPSession)");

            try
            {
                transcript.Step("INVITE: no SDP");
                var incoming = new TaskCompletionSource<SIPRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
                agent.OnIncomingCall += (ua, req) => incoming.TrySetResult(req);
                string callId = CallProperties.CreateNewCallId();
                var invite = CreateInvite(callId, channelEndPoint, null);
                Inject(channel, channelEndPoint, invite);
                Assert.True(await Task.WhenAny(incoming.Task, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == incoming.Task, "OnIncomingCall did not fire.");

                var uas = agent.AcceptCall(await incoming.Task);
                var answering = agent.Answer(uas, mediaSession);

                transcript.Step("200 OK: our offer");
                await RecordResponseAsync(transcript, channel, callId, 1);
                var ok = channel.AllSentMessages.First(m => m.StartsWith("SIP/2.0 200", StringComparison.Ordinal) && m.Contains(callId));
                var toTag = Regex.Match(ok, @"(?im)^To:.*;tag=([^;\s]+)").Groups[1].Value;

                transcript.Step("ACK: pjsip's answer");
                Inject(channel, channelEndPoint, CreateAck(invite, toTag, channelEndPoint, SdpCorpus.PjsipSavpAnswer));
                Assert.True(await Task.WhenAny(answering, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == answering, "Answer did not complete after the ACK.");
                transcript.Line($"answered: {await answering}");
                transcript.Block(SdpTranscript.Snapshot(mediaSession));

                SdpGolden.AssertMatches("SipUserAgent.IncomingCallWithoutOffer", transcript.ToString());
            }
            finally
            {
                agent.Close();
                mediaSession.Close("test done");
                transport.Shutdown();
            }
        }

        private async Task ReInviteAsync(SdpTranscript transcript, SIPUserAgent agent, RecordingMockSIPChannel channel,
            IPEndPoint channelEndPoint, RTPSession mediaSession, int cseq, string heading, string sdp, string ackSdp = null)
        {
            transcript.Step(heading);

            var before = SdpTranscript.Snapshot(mediaSession);
            var ids = new SessionState.ObjectIds();
            var streamsBefore = SessionState.Capture(mediaSession, ids);
            var reInvite = CreateReInvite(agent.Dialogue, cseq, channelEndPoint, sdp);
            Inject(channel, channelEndPoint, reInvite);

            var status = await RecordResponseAsync(transcript, channel, reInvite.Header.CallId, cseq);

            if (ackSdp != null)
            {
                Assert.Equal(200, status);
                Inject(channel, channelEndPoint, CreateAck(reInvite, agent.Dialogue.LocalTag, channelEndPoint, ackSdp));

                for (int i = 0; i < WAIT_TIMEOUT_MILLISECONDS / 50 && agent.Dialogue.RemoteSDP != ackSdp; i++)
                {
                    await Task.Delay(50);
                }

                transcript.Step("ACK: Asterisk's answer (sendonly, no video)");
                Assert.Equal(ackSdp, agent.Dialogue.RemoteSDP);
            }

            var after = SdpTranscript.Snapshot(mediaSession);
            transcript.Block(after);

            if (status != 200)
            {
                SdpGoldenSession.AssertUnchanged(streamsBefore, SessionState.Capture(mediaSession, ids), heading);

                var diff = SnapshotDiff.Changes(before, after);
                if (diff.Count > 0)
                {
                    transcript.Marks(new[] { "S1 RFC 3261 section 14.1: the re-INVITE was rejected and changed the session:\n" + string.Join("\n", diff) });
                }
            }
        }

        /// <summary>
        /// Waits for the final response to the INVITE with this Call-ID and CSeq, and writes its status
        /// line, any Warning and the SDP in it to the transcript.
        /// </summary>
        private static async Task<int> RecordResponseAsync(SdpTranscript transcript, RecordingMockSIPChannel channel, string callId, int cseq)
        {
            string response = null;

            for (int i = 0; i < WAIT_TIMEOUT_MILLISECONDS / 50 && response == null; i++)
            {
                response = channel.AllSentMessages.FirstOrDefault(m =>
                    m.StartsWith("SIP/2.0 ", StringComparison.Ordinal) &&
                    !m.StartsWith("SIP/2.0 1", StringComparison.Ordinal) &&
                    m.Contains(callId) &&
                    m.Contains($"CSeq: {cseq} INVITE"));

                if (response == null)
                {
                    await Task.Delay(50);
                }
            }

            Assert.True(response != null, $"No final response was sent to the INVITE with CSeq {cseq}.");

            var lines = response.Split(new[] { "\r\n" }, StringSplitOptions.None);
            transcript.Line("response: " + lines[0]);

            foreach (var warning in lines.Where(x => x.StartsWith("Warning:", StringComparison.OrdinalIgnoreCase)))
            {
                transcript.Line(warning);
            }

            int status = int.Parse(lines[0].Split(' ')[1]);
            int bodyStart = response.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
            var body = response.Substring(bodyStart);

            if (string.IsNullOrWhiteSpace(body))
            {
                transcript.Line("no sdp");
            }
            else
            {
                transcript.Sdp("sdp", body);
            }

            if (status == 406)
            {
                transcript.Marks(new[] { "S8 RFC 3261 sections 13.3.1.3 and 14.2: rejected with 406, which is about the Accept header (section 21.4.7), not 488 with a Warning." });
            }

            return status;
        }

        private static SIPRequest CreateInvite(string callId, IPEndPoint channelEndPoint, string sdp)
        {
            var uri = SIPURI.ParseSIPURI($"sip:user@{channelEndPoint}");
            var request = new SIPRequest(SIPMethodsEnum.INVITE, uri);
            var header = new SIPHeader(
                new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:caller@127.0.0.1"), CallProperties.CreateNewTag()),
                new SIPToHeader(null, uri, null),
                1,
                callId);
            request.Header = header;
            header.CSeqMethod = SIPMethodsEnum.INVITE;
            header.Vias.PushViaHeader(new SIPViaHeader(channelEndPoint, CallProperties.CreateBranchId()));
            header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, uri) };
            header.MaxForwards = 70;

            if (sdp != null)
            {
                header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                request.Body = sdp;
            }

            return request;
        }

        /// <summary>
        /// The ACK for our 2xx to an INVITE, in the same dialogue (Call-ID, tags and CSeq), carrying an SDP.
        /// </summary>
        private static SIPRequest CreateAck(SIPRequest invite, string toTag, IPEndPoint channelEndPoint, string sdp)
        {
            var uri = SIPURI.ParseSIPURI($"sip:user@{channelEndPoint}");
            var request = new SIPRequest(SIPMethodsEnum.ACK, uri);
            var header = new SIPHeader(
                new SIPFromHeader(null, invite.Header.From.FromURI, invite.Header.From.FromTag),
                new SIPToHeader(null, uri, toTag),
                invite.Header.CSeq,
                invite.Header.CallId);
            request.Header = header;
            header.CSeqMethod = SIPMethodsEnum.ACK;
            header.Vias.PushViaHeader(new SIPViaHeader(channelEndPoint, CallProperties.CreateBranchId()));
            header.MaxForwards = 70;
            header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
            request.Body = sdp;
            return request;
        }

        private static SIPRequest CreateReInvite(SIPDialogue dialogue, int cseq, IPEndPoint channelEndPoint, string sdp)
        {
            var uri = SIPURI.ParseSIPURI($"sip:user@{channelEndPoint}");
            var request = new SIPRequest(SIPMethodsEnum.INVITE, uri);
            var header = new SIPHeader(
                new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:caller@127.0.0.1"), dialogue.RemoteTag),
                new SIPToHeader(null, uri, dialogue.LocalTag),
                cseq,
                dialogue.CallId);
            request.Header = header;
            header.CSeqMethod = SIPMethodsEnum.INVITE;
            header.Vias.PushViaHeader(new SIPViaHeader(channelEndPoint, CallProperties.CreateBranchId()));
            header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, uri) };
            header.MaxForwards = 70;

            if (sdp != null)
            {
                header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                request.Body = sdp;
            }

            return request;
        }

        private static void Inject(RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, SIPRequest request) =>
            channel.FireMessageReceived(
                new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint),
                new SIPEndPoint(SIPProtocolsEnum.udp, RemoteEndPoint),
                Encoding.UTF8.GetBytes(request.ToString()));
    }
}
