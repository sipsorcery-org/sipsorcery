//-----------------------------------------------------------------------------
// Filename: SIPUserAgentMediaDirectionUnitTest.cs
//
// Description: Tests that a SIPUserAgent answering with an RTPSession gives the
// media lines of its answers the direction RFC 3264 section 6.1 requires, for
// the INVITE that sets up the call (a sendonly offer is answered recvonly) and
// for re-INVITEs, where its hold handling (the far end putting the call on hold
// and taking it off again, or this end holding it) has to keep working.
//
// History:
// 16 Nov 2026	Claude Code - Opus 5.5	Created.
// 29 Nov 2026	Vadim Genkin	Inactive answers to re-INVITEs keep the media ports.
// 13 Dec 2026	Claude Code - Opus 5.5	Holding a call the far end holds offers inactive, and the far end
//                                      resuming after an inactive answer is answered sendrecv.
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
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.UnitTests;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPUserAgentMediaDirectionUnitTest
    {
        private static readonly IPEndPoint RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5060);

        private readonly ILogger logger;

        // The far end's CSeq: 1 for the INVITE, then one more for each re-INVITE.
        private int _remoteCSeq = 1;

        public SIPUserAgentMediaDirectionUnitTest(ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The far end's SDP: audio and video, both with the same direction.
        /// </summary>
        private static string RemoteSdp(string direction, int version) =>
            "v=0\r\n" +
            $"o=- 3000 {version} IN IP4 127.0.0.1\r\n" +
            "s=-\r\n" +
            "c=IN IP4 127.0.0.1\r\n" +
            "t=0 0\r\n" +
            "m=audio 49170 RTP/AVP 0\r\n" +
            "a=rtpmap:0 PCMU/8000\r\n" +
            $"a={direction}\r\n" +
            "m=video 49172 RTP/AVP 96\r\n" +
            "a=rtpmap:96 VP8/90000\r\n" +
            $"a={direction}\r\n";

        private static RTPSession CreateMediaSession() =>
            new RtpSessionBuilder().WithAudioTrack().WithVideoTrack().Build();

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
            header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
            header.MaxForwards = 70;
            request.Body = sdp;
            return request;
        }

        /// <summary>
        /// A re-INVITE from the far end on the agent's established dialog.
        /// </summary>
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
            header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
            header.MaxForwards = 70;
            request.Body = sdp;
            return request;
        }

        private static void Inject(RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, SIPRequest request) =>
            channel.FireMessageReceived(
                new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint),
                new SIPEndPoint(SIPProtocolsEnum.udp, RemoteEndPoint),
                Encoding.UTF8.GetBytes(request.ToString()));

        /// <summary>
        /// Waits for the agent's 200 OK to an INVITE (by its Call-ID and CSeq) and returns the SDP
        /// answer in it.
        /// </summary>
        private async Task<SDP> WaitForOkAnswerAsync(RecordingMockSIPChannel channel, string callId, int cseq)
        {
            for (int i = 0; i < 100; i++)
            {
                var ok = channel.AllSentMessages.FirstOrDefault(m =>
                    m.StartsWith("SIP/2.0 200") &&
                    m.Contains(callId) &&
                    m.Contains($"CSeq: {cseq} INVITE"));

                if (ok != null)
                {
                    logger.LogDebug("200 OK for CSeq {CSeq}:\n{Response}", cseq, ok);
                    int bodyStart = ok.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
                    return SDP.ParseSDPDescription(ok.Substring(bodyStart));
                }

                await Task.Delay(50);
            }

            throw new TimeoutException($"No 200 OK was sent for the INVITE with CSeq {cseq}.");
        }

        /// <summary>
        /// Injects an INVITE carrying the given SDP offer, answers it with the media session and
        /// returns the SDP answer the agent sent.
        /// </summary>
        private async Task<SDP> AnswerCallAsync(SIPUserAgent agent, RecordingMockSIPChannel channel,
            IPEndPoint channelEndPoint, RTPSession mediaSession, string offer)
        {
            var incoming = new TaskCompletionSource<SIPRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            agent.OnIncomingCall += (ua, req) => incoming.TrySetResult(req);

            string callId = CallProperties.CreateNewCallId();
            Inject(channel, channelEndPoint, CreateInvite(callId, channelEndPoint, offer));

            await Task.WhenAny(incoming.Task, Task.Delay(5000));
            Assert.True(incoming.Task.IsCompleted, "OnIncomingCall did not fire within timeout.");

            var uas = agent.AcceptCall(incoming.Task.Result);
            Assert.True(await agent.Answer(uas, mediaSession), "Failed to answer the call.");

            return await WaitForOkAnswerAsync(channel, callId, 1);
        }

        /// <summary>
        /// Sends the far end's re-INVITE with the given SDP offer and returns the SDP answer.
        /// </summary>
        private Task<SDP> ReInviteAsync(SIPUserAgent agent, RecordingMockSIPChannel channel,
            IPEndPoint channelEndPoint, string offer)
        {
            var reInvite = CreateReInvite(agent.Dialogue, ++_remoteCSeq, channelEndPoint, offer);
            Inject(channel, channelEndPoint, reInvite);
            return WaitForOkAnswerAsync(channel, reInvite.Header.CallId, reInvite.Header.CSeq);
        }

        /// <summary>
        /// Waits for the re-INVITE the agent sends and returns the SDP offer in it.
        /// </summary>
        private async Task<SDP> WaitForReInviteOfferAsync(RecordingMockSIPChannel channel)
        {
            for (int i = 0; i < 100; i++)
            {
                var reInvite = channel.AllSentMessages.FirstOrDefault(m => m.StartsWith("INVITE "));

                if (reInvite != null)
                {
                    logger.LogDebug("re-INVITE:\n{Request}", reInvite);
                    int bodyStart = reInvite.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
                    return SDP.ParseSDPDescription(reInvite.Substring(bodyStart));
                }

                await Task.Delay(50);
            }

            throw new TimeoutException("The agent sent no re-INVITE.");
        }

        private static void AssertDirection(SDP answer, MediaStreamStatusEnum expected)
        {
            SdpAssert.HasDirection(SdpAssert.Audio(answer), expected);
            SdpAssert.HasDirection(SdpAssert.Video(answer), expected);
        }

        /// <summary>
        /// The case that showed the bug: a call that's offered sendonly audio and video (a caller
        /// that only means to send, so this end can watch) is answered recvonly, not sendrecv, so
        /// the session doesn't send media back to a caller that doesn't want it.
        /// </summary>
        [Fact]
        public async Task SendOnlyInvite_AnsweredRecvOnly()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6170);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = CreateMediaSession();

            try
            {
                SDP answer = await AnswerCallAsync(agent, channel, channelEndPoint, mediaSession, RemoteSdp("sendonly", 0));

                AssertDirection(answer, MediaStreamStatusEnum.RecvOnly);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, mediaSession.AudioStream.LocalTrack.StreamStatus);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, mediaSession.VideoStream.LocalTrack.StreamStatus);
            }
            finally
            {
                agent.Close();
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }

        /// <summary>
        /// The far end puts the call on hold with a sendonly re-INVITE, answered recvonly, and
        /// takes it off with a sendrecv one, answered sendrecv; the hold events fire each way.
        /// </summary>
        [Fact]
        public async Task RemoteHoldAndResume_ReInvitesAnsweredRecvOnlyThenSendRecv()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6171);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = CreateMediaSession();

            int putOnHold = 0, tookOffHold = 0;
            agent.RemotePutOnHold += () => putOnHold++;
            agent.RemoteTookOffHold += () => tookOffHold++;

            try
            {
                AssertDirection(await AnswerCallAsync(agent, channel, channelEndPoint, mediaSession, RemoteSdp("sendrecv", 0)),
                    MediaStreamStatusEnum.SendRecv);

                SDP holdAnswer = await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("sendonly", 1));
                AssertDirection(holdAnswer, MediaStreamStatusEnum.RecvOnly);
                Assert.True(agent.IsOnRemoteHold);
                Assert.Equal(1, putOnHold);

                SDP resumeAnswer = await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("sendrecv", 2));
                AssertDirection(resumeAnswer, MediaStreamStatusEnum.SendRecv);
                Assert.False(agent.IsOnRemoteHold);
                Assert.Equal(1, tookOffHold);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, mediaSession.AudioStream.LocalTrack.StreamStatus);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, mediaSession.VideoStream.LocalTrack.StreamStatus);
            }
            finally
            {
                agent.Close();
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }

        /// <summary>
        /// The hold state alone would answer an inactive or recvonly re-INVITE sendrecv; the
        /// answer can't allow more than the offer, so they're answered inactive and sendonly. The
        /// inactive answer keeps its media ports: port 0 would remove the streams, and a far end
        /// holding the call this way would take that as the end of the call.
        /// </summary>
        [Fact]
        public async Task InactiveAndRecvOnlyReInvites_AnsweredInactiveAndSendOnly()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6172);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = CreateMediaSession();

            try
            {
                await AnswerCallAsync(agent, channel, channelEndPoint, mediaSession, RemoteSdp("sendrecv", 0));

                SDP inactiveAnswer = await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("inactive", 1));
                AssertDirection(inactiveAnswer, MediaStreamStatusEnum.Inactive);
                SdpAssert.IsAccepted(SdpAssert.Audio(inactiveAnswer));
                SdpAssert.IsAccepted(SdpAssert.Video(inactiveAnswer));

                AssertDirection(await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("recvonly", 2)),
                    MediaStreamStatusEnum.SendOnly);

                AssertDirection(await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("sendrecv", 3)),
                    MediaStreamStatusEnum.SendRecv);
            }
            finally
            {
                agent.Close();
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }

        /// <summary>
        /// The far end holds the call with an inactive re-INVITE, answered inactive, and takes it off
        /// with a sendrecv one, answered sendrecv: the inactive answer this end gave isn't taken as
        /// this end's own hold.
        /// </summary>
        [Fact]
        public async Task InactiveReInviteThenResume_AnsweredSendRecv()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6176);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = CreateMediaSession();

            try
            {
                await AnswerCallAsync(agent, channel, channelEndPoint, mediaSession, RemoteSdp("sendrecv", 0));

                AssertDirection(await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("inactive", 1)),
                    MediaStreamStatusEnum.Inactive);

                AssertDirection(await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("sendrecv", 2)),
                    MediaStreamStatusEnum.SendRecv);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, mediaSession.AudioStream.LocalTrack.StreamStatus);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, mediaSession.VideoStream.LocalTrack.StreamStatus);
            }
            finally
            {
                agent.Close();
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }

        /// <summary>
        /// With the call on hold at this end, a sendrecv re-INVITE from the far end is answered
        /// sendonly: the hold stays.
        /// </summary>
        [Fact]
        public async Task LocalHold_SendRecvReInviteAnsweredSendOnly()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6173);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = CreateMediaSession();

            try
            {
                await AnswerCallAsync(agent, channel, channelEndPoint, mediaSession, RemoteSdp("sendrecv", 0));

                agent.PutOnHold();
                Assert.True(agent.IsOnLocalHold);

                AssertDirection(await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("sendrecv", 1)),
                    MediaStreamStatusEnum.SendOnly);
            }
            finally
            {
                agent.Close();
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }

        /// <summary>
        /// With the call on hold at this end, the far end holds it too with a sendonly re-INVITE.
        /// Both ends on hold is answered inactive, on the media ports: port 0 would remove the
        /// streams. When the far end takes its hold off, the answer is sendonly: this end's hold stays.
        /// </summary>
        [Fact]
        public async Task BothEndsOnHold_ReInviteAnsweredInactiveOnTheMediaPorts()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6174);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = CreateMediaSession();

            try
            {
                await AnswerCallAsync(agent, channel, channelEndPoint, mediaSession, RemoteSdp("sendrecv", 0));

                agent.PutOnHold();

                SDP answer = await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("sendonly", 1));
                AssertDirection(answer, MediaStreamStatusEnum.Inactive);
                SdpAssert.IsAccepted(SdpAssert.Audio(answer));
                SdpAssert.IsAccepted(SdpAssert.Video(answer));

                // The far end takes its hold off; this end's stays.
                AssertDirection(await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("sendrecv", 2)),
                    MediaStreamStatusEnum.SendOnly);
            }
            finally
            {
                agent.Close();
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }

        /// <summary>
        /// The far end holds the call (sendonly, answered recvonly), then this end holds it too. A
        /// recvonly stream is put on hold by marking it inactive (RFC 3264 section 8.4), so the
        /// re-INVITE offers inactive, on the media ports, not the tracks' default sendrecv, which
        /// would take the call off hold at both ends.
        /// </summary>
        [Fact]
        public async Task RemoteHoldThenLocalHold_ReInviteOffersInactive()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, 6175);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            var agent = new SIPUserAgent(transport, null);
            var mediaSession = CreateMediaSession();

            try
            {
                await AnswerCallAsync(agent, channel, channelEndPoint, mediaSession, RemoteSdp("sendrecv", 0));

                AssertDirection(await ReInviteAsync(agent, channel, channelEndPoint, RemoteSdp("sendonly", 1)),
                    MediaStreamStatusEnum.RecvOnly);
                Assert.True(agent.IsOnRemoteHold);

                agent.PutOnHold();

                SDP offer = await WaitForReInviteOfferAsync(channel);
                AssertDirection(offer, MediaStreamStatusEnum.Inactive);
                SdpAssert.IsAccepted(SdpAssert.Audio(offer));
                SdpAssert.IsAccepted(SdpAssert.Video(offer));
            }
            finally
            {
                agent.Close();
                mediaSession.Close(null);
                transport.Shutdown();
            }
        }
    }
}
