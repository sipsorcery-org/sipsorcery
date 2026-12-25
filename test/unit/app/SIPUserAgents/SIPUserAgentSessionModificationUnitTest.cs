//-----------------------------------------------------------------------------
// Filename: SIPUserAgentSessionModificationUnitTest.cs
//
// Description: Tests for the ways SIPUserAgent changes an established call's
// session: a re-INVITE with an offer or without one (RFC 3261 sections 13.2.1 and
// 14) and an UPDATE (RFC 3311), sent and received. The first few run two user
// agents over loopback, the rest one with a scripted far end.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026	Claude Code - Opus 5.6	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;
using Xunit.Abstractions;

#pragma warning disable SIPSORCERY002 // RTPSession.OnDescriptionSet is experimental.

namespace SIPSorcery.SIP.App.UnitTests
{
    [Trait("Category", "unit")]
    public class SIPUserAgentSessionModificationUnitTest
    {
        private const int WAIT_TIMEOUT_MILLISECONDS = 5000;

        private const string ALLOW_WITH_UPDATE = "INVITE, ACK, CANCEL, BYE, OPTIONS, UPDATE";
        private const string ALLOW_WITHOUT_UPDATE = "INVITE, ACK, CANCEL, BYE, OPTIONS";

        private const string VIDEO_MEDIA = "m=video 49172 RTP/AVP 96\r\na=rtpmap:96 VP8/90000\r\na=sendrecv\r\n";

        private readonly ILogger logger;

        public SIPUserAgentSessionModificationUnitTest(ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        #region Two user agents.

        /// <summary>
        /// A re-INVITE without an offer, from either end: the other end's offer goes in its 2xx and the answer in
        /// the ACK, and both ends finish with the exchange complete.
        /// </summary>
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public async Task ReInviteWithoutOfferIsAnsweredInTheAck(bool isCallerSending, bool isWebRtc)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await TwoAgents.CallAsync(isWebRtc);
            var (sender, receiver) = isCallerSending ? (call.Caller, call.Callee) : (call.Callee, call.Caller);
            var senderTransport = isCallerSending ? call.CallerTransport : call.CalleeTransport;

            var sent = new List<SIPRequest>();
            SIPResponse ok = null;
            senderTransport.SIPRequestOutTraceEvent += (_, _, request) => { lock (sent) { sent.Add(request); } };
            senderTransport.SIPResponseInTraceEvent += (_, _, response) => ok = response.StatusCode == 200 ? response : ok;

            var answered = RemoteAnswerAsync(receiver);

            Assert.True(sender.SendReInviteWithoutOffer());

            string answer = await answered;
            await WaitForAsync(() => receiver.Dialogue.RemoteSDP == sender.Dialogue.SDP, "The exchange didn't complete.");

            lock (sent)
            {
                Assert.Null(sent.First(x => x.Method == SIPMethodsEnum.INVITE).Body);
                Assert.Equal(sender.Dialogue.SDP, sent.First(x => x.Method == SIPMethodsEnum.ACK).Body);
            }

            Assert.Equal(ok.Body, sender.Dialogue.RemoteSDP);
            Assert.Equal(ok.Body, receiver.Dialogue.SDP);
            Assert.Equal(answer, sender.Dialogue.SDP);
            Assert.True(sender.IsCallActive && receiver.IsCallActive);
            AssertStable(sender, receiver);
        }

        /// <summary>
        /// The offer that a re-INVITE without one gets keeps the hold the far end has on the call, and so does the
        /// answer in the ACK when it's this end's hold.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ReInviteWithoutOfferKeepsAHold(bool isSenderHolding)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await TwoAgents.CallAsync(false);
            var (holder, held) = isSenderHolding ? (call.Caller, call.Callee) : (call.Callee, call.Caller);

            holder.PutOnHold();
            await WaitForAsync(() => IsAnswered(holder, held, MediaStreamStatusEnum.RecvOnly), "The hold wasn't answered.");

            var answered = RemoteAnswerAsync(call.Callee);
            Assert.True(await RetryAsync(call.Caller.SendReInviteWithoutOffer));
            await answered;
            await WaitForAsync(() => call.Callee.Dialogue.RemoteSDP == call.Caller.Dialogue.SDP, "The exchange didn't complete.");

            Assert.True(held.IsOnRemoteHold);
            Assert.True(holder.IsOnLocalHold);
            Assert.False(holder.IsOnRemoteHold);
            Assert.Equal(MediaStreamStatusEnum.SendOnly, AudioDirection(holder.Dialogue.SDP));

            // The end that's held offers what it wants, and answers no more than it's allowed (RFC 6337 section 5.3).
            Assert.Equal(isSenderHolding ? MediaStreamStatusEnum.SendRecv : MediaStreamStatusEnum.RecvOnly, AudioDirection(held.Dialogue.SDP));

            holder.TakeOffHold();
            await WaitForAsync(() => !held.IsOnRemoteHold, "The hold wasn't taken off.");
        }

        /// <summary>
        /// An UPDATE from either end changes the session: the direction it offers is answered in its 2xx, which
        /// puts the far end on hold and takes it off again.
        /// </summary>
        [Theory]
        [InlineData(true, false)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(false, true)]
        public async Task UpdateChangesTheSession(bool isCallerSending, bool isWebRtc)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await TwoAgents.CallAsync(isWebRtc);
            var (sender, receiver) = isCallerSending ? (call.Caller, call.Callee) : (call.Callee, call.Caller);
            var senderTransport = isCallerSending ? call.CallerTransport : call.CalleeTransport;

            SIPResponse ok = null;
            senderTransport.SIPResponseInTraceEvent += (_, _, response) => ok = response;

            sender.MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
            Assert.True(sender.SendUpdate());

            await WaitForAsync(() => IsAnswered(sender, receiver, MediaStreamStatusEnum.RecvOnly), "The UPDATE wasn't answered.");

            Assert.True(receiver.IsOnRemoteHold);
            Assert.Equal(200, ok.StatusCode);
            Assert.Equal(SIPMethodsEnum.UPDATE, ok.Header.CSeqMethod);
            Assert.Contains("UPDATE", ok.Header.Allow);
            Assert.NotEmpty(ok.Header.Contact);
            Assert.Equal(MediaStreamStatusEnum.SendOnly, AudioDirection(sender.Dialogue.SDP));
            Assert.Equal(sender.Dialogue.SDP, receiver.Dialogue.RemoteSDP);

            sender.MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
            Assert.True(sender.SendUpdate());

            await WaitForAsync(() => IsAnswered(sender, receiver, MediaStreamStatusEnum.SendRecv), "The second UPDATE wasn't answered.");

            Assert.False(receiver.IsOnRemoteHold);
            Assert.True(sender.IsCallActive && receiver.IsCallActive);
            AssertStable(sender, receiver);
        }

        /// <summary>
        /// Both ends put the call on hold at the same time. Neither takes the other's re-INVITE while its own is out,
        /// and each sends its own again at a different time (RFC 3261 section 14.1), so both holds get through.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task HoldsThatCrossBothGetThrough(bool isWebRtc)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await TwoAgents.CallAsync(isWebRtc);
            var rejected = new List<int>();
            var holds = new HashSet<(string From, int CSeq)>();
            var turnedDown = new HashSet<string>();
            using var bothSent = new ManualResetEventSlim();
            using var bothTurnedDown = new ManualResetEventSlim();

            foreach (var transport in new[] { call.CallerTransport, call.CalleeTransport })
            {
                // Makes the holds cross however the threads are scheduled: neither end looks at the other's until both
                // have been sent, and neither 491 goes until both ends have one to send.
                transport.SIPRequestInTraceEvent += (_, _, request) => { if (request.Method == SIPMethodsEnum.INVITE) { bothSent.Wait(WAIT_TIMEOUT_MILLISECONDS); } };
                transport.SIPResponseOutTraceEvent += (_, _, response) =>
                {
                    if (response.StatusCode == 491)
                    {
                        lock (turnedDown) { if (turnedDown.Add(response.Header.From.FromTag) && turnedDown.Count == 2) { bothTurnedDown.Set(); } }
                        bothTurnedDown.Wait(WAIT_TIMEOUT_MILLISECONDS);
                    }
                };
                transport.SIPResponseInTraceEvent += (_, _, response) => { lock (rejected) { if (response.StatusCode >= 300) { rejected.Add(response.StatusCode); } } };
                transport.SIPRequestOutTraceEvent += (_, _, request) => { lock (holds) { if (request.Method == SIPMethodsEnum.INVITE) { holds.Add((request.Header.From.FromTag, request.Header.CSeq)); if (holds.Count == 2) { bothSent.Set(); } } } };
            }

            call.Caller.PutOnHold();
            call.Callee.PutOnHold();

            // The first through is sendonly, the second then inactive.
            await WaitForAsync(() => AudioDirection(call.Caller.Dialogue.SDP) == MediaStreamStatusEnum.Inactive && AudioDirection(call.Callee.Dialogue.SDP) == MediaStreamStatusEnum.Inactive &&
                call.Caller.Dialogue.RemoteSDP == call.Callee.Dialogue.SDP && call.Callee.Dialogue.RemoteSDP == call.Caller.Dialogue.SDP, "The holds didn't both get through.");

            // Both have to have had their own answered: the last to be sent is at most 4 seconds after its 491.
            await WaitForAsync(() => { lock (holds) { return holds.Count == 4; } }, "Each end should have sent its hold twice.");

            lock (rejected)
            {
                Assert.NotEmpty(rejected);
                Assert.All(rejected, x => Assert.Equal(491, x));
            }

            Assert.True(call.Caller.IsCallActive && call.Callee.IsCallActive);
            AssertStable(call.Caller, call.Callee);
        }

        /// <summary>
        /// An UPDATE too large for UDP is tried over TCP first, as an INVITE is (RFC 3261 section 18.1.1), and goes
        /// over UDP when that's refused.
        /// </summary>
        [Fact]
        public async Task LargeUpdateIsRetriedOverUdp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await TwoAgents.CallAsync(true);
            call.Caller.MaxUdpRequestSize = SIPConstants.MAX_UDP_REQUEST_SIZE;

            var protocols = new List<SIPProtocolsEnum>();
            call.CallerTransport.SIPRequestOutTraceEvent += (_, remote, request) => { lock (protocols) { protocols.Add(remote.Protocol); } };

            call.Caller.MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
            Assert.True(call.Caller.SendUpdate());

            await WaitForAsync(() => IsAnswered(call.Caller, call.Callee, MediaStreamStatusEnum.RecvOnly), "The UPDATE wasn't answered.");

            lock (protocols)
            {
                Assert.Equal(new[] { SIPProtocolsEnum.tcp, SIPProtocolsEnum.udp }, protocols.Distinct());
            }
        }

        #endregion

        #region What each end says it takes.

        /// <summary>
        /// Our answer to a call says we take an UPDATE. Our INVITE doesn't: it would say so for before the call is
        /// answered too. An answer from the server user agent on its own, which leaves requests on the call to the
        /// application, still has no Allow header.
        /// </summary>
        [Fact]
        public async Task AllowListsUpdateOnceTheCallIsUp()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var received = await ScriptedCall.ReceivedAsync())
            {
                Assert.Contains("UPDATE", received.WaitForResponse(SIPMethodsEnum.INVITE, 1).Header.Allow);
            }

            using (var placed = await ScriptedCall.PlacedAsync())
            {
                Assert.DoesNotContain("UPDATE", placed.WaitForRequest(SIPMethodsEnum.INVITE).Header.Allow ?? string.Empty);
            }

            using (var served = await ScriptedCall.ReceivedAsync(isServerAgentOnly: true))
            {
                Assert.Null(served.WaitForResponse(SIPMethodsEnum.INVITE, 1).Header.Allow);
            }
        }

        /// <summary>
        /// An UPDATE isn't sent to a far end whose Allow header leaves it out. One without an Allow header has said
        /// nothing either way (RFC 3261 section 20.5), so it's tried.
        /// </summary>
        [Theory]
        [InlineData(ALLOW_WITH_UPDATE, true)]
        [InlineData(ALLOW_WITHOUT_UPDATE, false)]
        [InlineData(null, true)]
        public async Task UpdateIsSentIfTheFarEndMayTakeIt(string allow, bool isSent)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var placed = await ScriptedCall.PlacedAsync(allow))
            {
                Assert.Equal(isSent, placed.Agent.SendUpdate());
            }

            using (var received = await ScriptedCall.ReceivedAsync(allow))
            {
                Assert.Equal(isSent, received.Agent.SendUpdate());
            }
        }

        [Fact]
        public void NothingIsSentWithoutACall()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new SIPTransport();

            try
            {
                using var userAgent = new SIPUserAgent(transport, null);
                Assert.False(userAgent.SendUpdate());
                Assert.False(userAgent.SendReInviteWithoutOffer());
            }
            finally
            {
                transport.Shutdown();
            }
        }

        #endregion

        #region Requests that cross.

        /// <summary>
        /// An UPDATE with an offer that crosses an offer of ours is turned down with a 491 (RFC 3311 section 5.2),
        /// whichever request ours is in, and ours goes on.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.UPDATE)]
        [InlineData(SIPMethodsEnum.INVITE)]
        public async Task UpdateCrossingOurOfferIsRejected(SIPMethodsEnum ourMethod)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            Assert.True(ourMethod == SIPMethodsEnum.UPDATE ? call.Agent.SendUpdate() : call.Agent.SendReInvite());
            var ours = call.WaitForRequest(ourMethod, isInDialog: true);

            Assert.Equal(491, call.Send(SIPMethodsEnum.UPDATE, Sdp("sendonly")).StatusCode);
            Assert.False(call.Agent.IsOnRemoteHold);

            // Without an offer there's nothing to cross.
            Assert.Equal(200, call.Send(SIPMethodsEnum.UPDATE, null).StatusCode);

            string answer = Sdp("sendrecv", version: 7);
            call.Respond(ours, SIPResponseStatusCodesEnum.Ok, answer);
            await WaitForAsync(() => call.Agent.Dialogue.RemoteSDP == answer, "The answer to our offer wasn't set.");

            Assert.Equal(200, call.Send(SIPMethodsEnum.UPDATE, Sdp("sendonly", version: 8)).StatusCode);
            Assert.True(call.Agent.IsOnRemoteHold);
        }

        /// <summary>
        /// An UPDATE that arrives while our offer in the 2xx to the far end's re-INVITE waits for the ACK is turned
        /// down too, as is a second re-INVITE.
        /// </summary>
        [Fact]
        public async Task OffersBeforeTheAckWithTheAnswerAreRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            var ok = call.Send(SIPMethodsEnum.INVITE, null);
            Assert.Equal(200, ok.StatusCode);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, AudioDirection(ok.Body));

            Assert.Equal(491, call.Send(SIPMethodsEnum.UPDATE, Sdp("sendonly")).StatusCode);
            Assert.Equal(491, call.Send(SIPMethodsEnum.INVITE, Sdp("sendonly")).StatusCode);
            Assert.False(call.Agent.SendUpdate());
            Assert.False(call.Agent.SendReInviteWithoutOffer());

            string answer = Sdp("sendonly", version: 7);
            call.SendAck(ok, answer);
            await WaitForAsync(() => call.Agent.IsOnRemoteHold, "The answer in the ACK wasn't set.");
            Assert.Equal(answer, call.Agent.Dialogue.RemoteSDP);

            Assert.Equal(200, call.Send(SIPMethodsEnum.UPDATE, Sdp("sendrecv", version: 8)).StatusCode);
            Assert.False(call.Agent.IsOnRemoteHold);
        }

        /// <summary>
        /// While our re-INVITE without an offer is out, a re-INVITE from the far end gets a 491 (RFC 3261 section
        /// 14.2), and we don't start another change of that kind, nor an UPDATE.
        /// </summary>
        [Fact]
        public async Task ReInviteCrossingOurReInviteWithoutOfferIsRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            Assert.True(call.Agent.SendReInviteWithoutOffer());
            var ours = call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);

            Assert.Equal(491, call.Send(SIPMethodsEnum.INVITE, Sdp("sendonly")).StatusCode);
            Assert.Equal(491, call.Send(SIPMethodsEnum.INVITE, null).StatusCode);
            Assert.False(call.Agent.SendUpdate());
            Assert.False(call.Agent.SendReInviteWithoutOffer());

            string offer = Sdp("sendrecv", version: 7);
            call.Respond(ours, SIPResponseStatusCodesEnum.Ok, offer);

            var ack = call.WaitForRequest(SIPMethodsEnum.ACK, x => x.Header.CSeq == ours.Header.CSeq);
            Assert.Equal(call.Agent.Dialogue.SDP, ack.Body);
            Assert.Equal(offer, call.Agent.Dialogue.RemoteSDP);
        }

        /// <summary>
        /// A re-INVITE that crosses ours with an offer, or our UPDATE, gets a 491 (RFC 3261 section 14.2) and changes
        /// nothing. Once ours is answered the far end's next one is taken.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.INVITE)]
        [InlineData(SIPMethodsEnum.UPDATE)]
        public async Task ReInviteCrossingOurOfferIsRejected(SIPMethodsEnum ourMethod)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            Assert.True(ourMethod == SIPMethodsEnum.UPDATE ? call.Agent.SendUpdate() : call.Agent.SendReInvite());
            var ours = call.WaitForRequest(ourMethod, isInDialog: true);

            Assert.Equal(491, call.Send(SIPMethodsEnum.INVITE, Sdp("sendonly")).StatusCode);
            Assert.Equal(491, call.Send(SIPMethodsEnum.INVITE, null).StatusCode);
            Assert.False(call.Agent.IsOnRemoteHold);

            string answer = Sdp("sendrecv", version: 7);
            call.Respond(ours, SIPResponseStatusCodesEnum.Ok, answer);
            await WaitForAsync(() => call.Agent.Dialogue.RemoteSDP == answer, "The answer to our offer wasn't set.");

            Assert.Equal(200, call.Send(SIPMethodsEnum.INVITE, Sdp("sendonly", version: 8)).StatusCode);
            Assert.True(call.Agent.IsOnRemoteHold);
        }

        /// <summary>
        /// An offer from the far end that arrives while ours is being made, before our request is sent, crosses it
        /// too: it gets a 491 and ours still goes.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.INVITE, SIPMethodsEnum.INVITE)]
        [InlineData(SIPMethodsEnum.INVITE, SIPMethodsEnum.UPDATE)]
        [InlineData(SIPMethodsEnum.UPDATE, SIPMethodsEnum.INVITE)]
        [InlineData(SIPMethodsEnum.UPDATE, SIPMethodsEnum.UPDATE)]
        public async Task OfferArrivingWhileOursIsMadeIsRejected(SIPMethodsEnum ourMethod, SIPMethodsEnum theirMethod)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            Task<SIPResponse> theirs = null;

            ((RTPSession)call.Agent.MediaSession).OnDescriptionSet += record =>
            {
                if (record.IsLocal && record.Type == RTCSdpType.offer && theirs == null)
                {
                    theirs = Task.Run(() => call.Send(theirMethod, Sdp("sendonly", version: 7)));
                    theirs.Wait(WAIT_TIMEOUT_MILLISECONDS);
                }
            };

            Assert.True(Sender(call.Agent, ourMethod, hasOffer: true)());
            Assert.Equal(491, (await theirs).StatusCode);
            Assert.False(call.Agent.IsOnRemoteHold);

            var ours = call.WaitForRequest(ourMethod, isInDialog: true);
            string answer = Sdp("sendrecv", version: 8);
            call.Respond(ours, SIPResponseStatusCodesEnum.Ok, answer);
            await WaitForAsync(() => call.Agent.Dialogue.RemoteSDP == answer, "The answer to our offer wasn't set.");
        }

        /// <summary>
        /// A change of ours doesn't start while the far end's offer is being answered. A re-INVITE goes after it.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.INVITE)]
        [InlineData(SIPMethodsEnum.UPDATE)]
        public async Task OurChangeWaitsWhileTheirsIsAnswered(SIPMethodsEnum theirMethod)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            bool? isUpdateSent = null, isOfferlessSent = null, isReInviteTaken = null;

            ((RTPSession)call.Agent.MediaSession).OnDescriptionSet += record =>
            {
                if (!record.IsLocal && record.Type == RTCSdpType.offer && isUpdateSent == null)
                {
                    isUpdateSent = call.Agent.SendUpdate();
                    isOfferlessSent = call.Agent.SendReInviteWithoutOffer();
                    isReInviteTaken = call.Agent.SendReInvite();
                }
            };

            var response = call.Send(theirMethod, Sdp("sendonly", version: 7));
            Assert.Equal(200, response.StatusCode);
            Assert.Equal((false, false, true), (isUpdateSent, isOfferlessSent, isReInviteTaken));

            if (theirMethod == SIPMethodsEnum.INVITE)
            {
                Assert.Null(call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.To.ToTag != null, 200));
                call.SendAck(response, null);
            }

            call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);
        }

        /// <summary>
        /// Updates and re-INVITEs from several threads at once still have one request of ours out at a time.
        /// </summary>
        [Fact]
        public async Task ChangesFromSeveralThreadsGoOneAtATime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            int last = 0;
            SIPRequest Next(int timeoutMilliseconds) =>
                new[] { SIPMethodsEnum.UPDATE, SIPMethodsEnum.INVITE }
                    .Select(m => call.FindRequest(m, x => x.Header.To.ToTag != null && x.Header.CSeq > last, timeoutMilliseconds))
                    .Where(x => x != null).OrderBy(x => x.Header.CSeq).FirstOrDefault();

            for (int round = 0; round < 20; round++)
            {
                using var barrier = new Barrier(4);
                var sent = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Factory.StartNew(() =>
                {
                    barrier.SignalAndWait();
                    return i switch
                    {
                        0 => call.Agent.SendReInviteWithoutOffer(),
                        1 => call.Agent.SendReInvite(),
                        _ => call.Agent.SendUpdate(),
                    };
                }, TaskCreationOptions.LongRunning)));

                Assert.True(sent[1]);
                Assert.InRange(sent.Count(x => x), 1, 2);

                // One is out, and the re-INVITE waits unless it's the one.
                for (var request = Next(50); request != null; request = Next(50))
                {
                    last = request.Header.CSeq;
                    Assert.Null(Next(10));
                    string sdp = Sdp("sendrecv", version: 10 + last);
                    call.Respond(request, SIPResponseStatusCodesEnum.Ok, sdp);
                    await WaitForAsync(() => call.Agent.Dialogue.RemoteSDP == sdp, "The response wasn't taken.");
                }
            }
        }

        /// <summary>
        /// A re-INVITE the application asks for while one of ours is out waits until that one is over (RFC 3261
        /// section 14.1), however it ends. Several become one, with every change made by then.
        /// </summary>
        [Theory]
        [InlineData(200)]
        [InlineData(488)]
        [InlineData(null)]
        public async Task OurNextReInviteWaitsForOurLast(int? status)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            Assert.True(call.Agent.SendReInvite());
            var first = call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, AudioDirection(first.Body));

            Assert.True(call.Agent.SendReInvite());
            call.Agent.PutOnHold();
            call.Agent.TakeOffHold();
            call.Agent.PutOnHold();
            Assert.Null(call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > first.Header.CSeq, 300));

            if (status == null)
            {
                call.Fail(first, SocketError.HostUnreachable);
            }
            else
            {
                call.Respond(first, (SIPResponseStatusCodesEnum)status, status == 200 ? Sdp("sendrecv", version: 7) : null);
            }

            var second = call.WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > first.Header.CSeq);
            Assert.Equal(MediaStreamStatusEnum.SendOnly, AudioDirection(second.Body));

            string answer = Sdp("recvonly", version: 8);
            call.Respond(second, SIPResponseStatusCodesEnum.Ok, answer);
            await WaitForAsync(() => call.Agent.Dialogue.RemoteSDP == answer, "The answer to the second wasn't set.");
            Assert.Null(call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > second.Header.CSeq, 300));

            call.Agent.TakeOffHold();
            var third = call.WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > second.Header.CSeq);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, AudioDirection(third.Body));
        }

        /// <summary>
        /// Several threads asking for a re-INVITE at once still have one out at a time, and the last has all of
        /// their changes.
        /// </summary>
        [Fact]
        public async Task ReInvitesFromSeveralThreadsGoOneAtATime()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            int last = 0;

            for (int round = 0; round < 20; round++)
            {
                using var barrier = new Barrier(4);
                await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() =>
                {
                    barrier.SignalAndWait();
                    Assert.True(call.Agent.SendReInvite());
                }, TaskCreationOptions.LongRunning)));

                // One is out, and at most one waits.
                for (int sent = 0; sent < 2; sent++)
                {
                    int after = last;
                    var request = sent == 0 ? call.WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.To.ToTag != null && x.Header.CSeq > after) :
                        call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.To.ToTag != null && x.Header.CSeq > after, 50);

                    if (request == null)
                    {
                        break;
                    }

                    last = request.Header.CSeq;
                    Assert.Null(call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > last, 10));
                    string answer = Sdp("sendrecv", version: 10 + last);
                    call.Respond(request, SIPResponseStatusCodesEnum.Ok, answer);
                    await WaitForAsync(() => call.Agent.Dialogue.RemoteSDP == answer, "The answer wasn't set.");
                }

                Assert.Null(call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > last, 20));
            }
        }

        /// <summary>
        /// A re-INVITE of ours waits for one of the far end's until its ACK, whatever our response was and with the
        /// answer in the ACK taken first if that's where it is. From a handler for the far end's hold, say.
        /// </summary>
        [Theory]
        [InlineData(true, 200)]
        [InlineData(false, 200)]
        [InlineData(true, 488)]
        public async Task OurReInviteWaitsForTheAckToTheirs(bool hasOffer, int status)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            int cseq = call.SendOnly(SIPMethodsEnum.INVITE, hasOffer ? Sdp("sendonly", version: 7, codec: status == 200 ? "0 PCMU/8000" : "3 GSM/8000") : null);
            var response = call.WaitForResponse(SIPMethodsEnum.INVITE, cseq);
            Assert.Equal(status, response.StatusCode);

            Assert.True(call.Agent.SendReInvite());
            Assert.Null(call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.To.ToTag != null, 300));

            string answer = hasOffer ? null : Sdp("sendonly", version: 7);
            call.SendAck(response, answer);
            call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);

            if (answer != null)
            {
                Assert.Equal(answer, call.Agent.Dialogue.RemoteSDP);
                Assert.True(call.Agent.IsOnRemoteHold);
            }
        }

        /// <summary>
        /// A re-INVITE of ours waits for an ACK only until the far end's re-INVITE has timed out without one.
        /// </summary>
        [Fact]
        public async Task OurReInviteIsSentWhenTheAckToTheirsIsLost()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            int cseq = call.SendOnly(SIPMethodsEnum.INVITE, Sdp("sendonly", version: 7));
            Assert.Equal(200, call.WaitForResponse(SIPMethodsEnum.INVITE, cseq).StatusCode);

            Assert.True(call.Agent.SendReInvite());
            call.TimeOutTheirs(cseq);

            call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);
            Assert.True(call.Agent.IsCallActive);
        }

        /// <summary>
        /// A re-INVITE that's waiting when the call ends isn't sent, on that call or the next.
        /// </summary>
        [Fact]
        public async Task WaitingReInviteEndsWithTheCall()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            Assert.True(call.Agent.SendReInvite());
            var first = call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);
            Assert.True(call.Agent.SendReInvite());

            await call.EndAsync();
            await call.PlaceAsync(ALLOW_WITH_UPDATE);

            call.Respond(first, SIPResponseStatusCodesEnum.Ok, Sdp("sendrecv", version: 7));
            Assert.Null(call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.To.ToTag != null && x.Header.CSeq != first.Header.CSeq, 500));
        }

        /// <summary>
        /// A request that was still out, or a re-INVITE of the far end's still waiting for its ACK, when a call ended
        /// has nothing to do with the user agent's next call.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task ExchangeLeftOverFromTheLastCallIsForgotten(bool isOurs)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            if (isOurs)
            {
                Assert.True(call.Agent.SendReInvite());
                call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);
            }
            else
            {
                Assert.Equal(200, call.Send(SIPMethodsEnum.INVITE, null).StatusCode);
            }

            await call.EndAsync();
            await call.PlaceAsync(ALLOW_WITH_UPDATE);

            Assert.Equal(200, call.Send(SIPMethodsEnum.UPDATE, Sdp("sendrecv", version: 7)).StatusCode);
            Assert.True(call.Agent.SendUpdate());
        }

        /// <summary>
        /// Our request that gets a 491 is tried once more, with a new offer, and only once (RFC 3261 section 14.1,
        /// RFC 3311 section 5.3). The far end made the Call-ID, so we wait up to 2 seconds.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.UPDATE, true)]
        [InlineData(SIPMethodsEnum.INVITE, true)]
        [InlineData(SIPMethodsEnum.INVITE, false)]
        public async Task OurRequestIsTriedOnceMoreAfterCrossing(SIPMethodsEnum method, bool hasOffer)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.ReceivedAsync();

            Assert.True(Sender(call.Agent, method, hasOffer)());
            var first = call.WaitForRequest(method);
            call.Respond(first, SIPResponseStatusCodesEnum.RequestPending, null);

            var second = call.WaitForRequest(method, x => x.Header.CSeq > first.Header.CSeq);
            Assert.Equal(hasOffer, second.Body != null);
            call.Respond(second, SIPResponseStatusCodesEnum.RequestPending, null);

            Assert.Null(call.FindRequest(method, x => x.Header.CSeq > second.Header.CSeq, 2500));
            Assert.True(call.Agent.IsCallActive);
        }

        /// <summary>
        /// A change the application asks for while our re-INVITE waits to be tried again goes with it, in one
        /// re-INVITE at that time, which can be tried again too.
        /// </summary>
        [Fact]
        public async Task ChangeDuringTheWaitAfterCrossingGoesWithTheRetry()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // The user agent made the Call-ID, so it waits at least 2.1 seconds.
            using var call = await ScriptedCall.PlacedAsync();

            Assert.True(call.Agent.SendReInvite());
            var first = call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);
            var since = Stopwatch.StartNew();
            call.Respond(first, SIPResponseStatusCodesEnum.RequestPending, null);
            await WaitForAsync(() => call.IndexOf(SIPMethodsEnum.ACK, first.Header.CSeq) >= 0 || call.FindRequest(SIPMethodsEnum.ACK, x => x.Header.CSeq == first.Header.CSeq, 1000) != null, "The 491 wasn't acknowledged.");

            call.Agent.PutOnHold();

            // The others don't go ahead of it.
            Assert.False(call.Agent.SendUpdate());
            Assert.False(call.Agent.SendReInviteWithoutOffer());

            var second = call.WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > first.Header.CSeq);
            Assert.InRange(since.ElapsedMilliseconds, 2000, 5000);
            Assert.Equal(MediaStreamStatusEnum.SendOnly, AudioDirection(second.Body));

            call.Respond(second, SIPResponseStatusCodesEnum.RequestPending, null);
            var third = call.WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > second.Header.CSeq);
            Assert.Equal(MediaStreamStatusEnum.SendOnly, AudioDirection(third.Body));
        }

        /// <summary>
        /// A request that's due to be tried again after a 491 while a re-INVITE of the far end's is in progress waits
        /// for that one to be over. It's still the second attempt, so another 491 is the end of it.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.UPDATE, true)]
        [InlineData(SIPMethodsEnum.INVITE, true)]
        [InlineData(SIPMethodsEnum.INVITE, false)]
        public async Task RetryAfterCrossingWaitsForTheFarEndsChange(SIPMethodsEnum method, bool hasOffer)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // The user agent made the Call-ID, so it waits 2.1 to 4 seconds: time for the far end to start its change.
            using var call = await ScriptedCall.PlacedAsync();

            Assert.True(Sender(call.Agent, method, hasOffer)());
            var first = call.WaitForRequest(method, isInDialog: true);
            call.Respond(first, SIPResponseStatusCodesEnum.RequestPending, null);

            // Without an offer, so its ACK has the answer and an UPDATE has to wait for that too. It gets a 491 itself
            // until ours has been dealt with.
            SIPResponse ok = null;
            Assert.True(await RetryAsync(() => (ok = call.Send(SIPMethodsEnum.INVITE, null)).StatusCode == 200), "The far end's re-INVITE wasn't taken.");
            Assert.Null(call.FindRequest(method, x => x.Header.CSeq > first.Header.CSeq, 4200));

            string answer = Sdp("sendrecv", version: 7);
            call.SendAck(ok, answer);

            var second = call.WaitForRequest(method, x => x.Header.CSeq > first.Header.CSeq);
            Assert.Equal(hasOffer, second.Body != null);
            Assert.Equal(answer, call.Agent.Dialogue.RemoteSDP);
            call.Respond(second, SIPResponseStatusCodesEnum.RequestPending, null);

            // It isn't tried a third time, so the next change goes at once: it would have had to wait at least 2.1
            // seconds.
            Assert.True(await RetryAsync(Sender(call.Agent, method, hasOffer)), "The next change couldn't be sent.");
            Assert.NotNull(call.FindRequest(method, x => x.Header.CSeq > second.Header.CSeq, 1500));
            Assert.True(call.Agent.IsCallActive);
        }

        /// <summary>
        /// A re-INVITE, or an UPDATE with an offer, before the application has answered the re-INVITE it's been given
        /// gets a 500 with a Retry-After (RFC 3261 section 14.2, RFC 3311 section 5.2).
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.UPDATE)]
        [InlineData(SIPMethodsEnum.INVITE)]
        public async Task RequestBeforeTheApplicationHasAnsweredAReInviteHasToWait(SIPMethodsEnum method)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            UASInviteTransaction handed = null;
            call.Agent.OnReinviteRequest += tx => handed = tx;
            call.Agent.OnRemoteMediaStreamAdded += _ => throw new ApplicationException("The application can't add video.");

            call.SendOnly(SIPMethodsEnum.INVITE, Sdp("sendrecv") + VIDEO_MEDIA);
            await WaitForAsync(() => handed != null, "The application wasn't given the re-INVITE.");

            var response = call.Send(method, Sdp("sendonly"));
            Assert.Equal(500, response.StatusCode);
            Assert.InRange(int.Parse(response.Header.RetryAfter), 0, 10);

            handed.SendFinalResponse(SIPResponse.GetResponse(handed.TransactionRequest, SIPResponseStatusCodesEnum.NotAcceptableHere, null));
            Assert.Equal(200, call.Send(method, Sdp("sendonly")).StatusCode);
        }

        #endregion

        #region Exchanges that fail.

        /// <summary>
        /// The 2xx to our re-INVITE without an offer gets an ACK whatever is in it. Without an offer that can be
        /// used a BYE follows (RFC 3261 section 13.2.2.4), and the ACK's answer turns the offer's media down.
        /// </summary>
        [Theory]
        [InlineData(null)]
        [InlineData("not an SDP")]
        [InlineData("no codec in common")]
        public async Task ReInviteWithoutOfferGetsNothingUsable(string offer)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            bool isHungup = false;
            call.Agent.OnCallHungup += _ => isHungup = true;

            Assert.True(call.Agent.SendReInviteWithoutOffer());
            var reInvite = call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);

            bool isRejected = offer == "no codec in common";
            call.Respond(reInvite, SIPResponseStatusCodesEnum.Ok, isRejected ? Sdp("sendrecv", codec: "3 GSM/8000") : offer);

            call.WaitForRequest(SIPMethodsEnum.BYE);
            var ack = call.WaitForRequest(SIPMethodsEnum.ACK, x => x.Header.CSeq == reInvite.Header.CSeq);
            Assert.True(call.IndexOf(SIPMethodsEnum.ACK, reInvite.Header.CSeq) < call.IndexOf(SIPMethodsEnum.BYE), "The BYE went before the ACK.");

            if (isRejected)
            {
                var answer = SDP.ParseSDPDescription(ack.Body);
                Assert.Equal(0, Assert.Single(answer.Media).Port);
                Assert.Equal(SDPMediaTypesEnum.audio, answer.Media[0].Media);
            }
            else if (offer == null)
            {
                Assert.Null(ack.Body);
            }

            await WaitForAsync(() => isHungup, "The call wasn't hungup.");
            Assert.False(call.Agent.IsCallActive);
        }

        /// <summary>
        /// A far end that turns our request down leaves the call as it was. One that no longer has the call ends it
        /// (RFC 3261 section 12.2.1.2, RFC 3311 section 5.3).
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.UPDATE, true, 488, true)]
        [InlineData(SIPMethodsEnum.UPDATE, true, 501, true)]
        [InlineData(SIPMethodsEnum.UPDATE, true, 481, false)]
        [InlineData(SIPMethodsEnum.UPDATE, true, 408, false)]
        [InlineData(SIPMethodsEnum.INVITE, true, 488, true)]
        [InlineData(SIPMethodsEnum.INVITE, true, 503, true)]
        [InlineData(SIPMethodsEnum.INVITE, true, 481, false)]
        [InlineData(SIPMethodsEnum.INVITE, true, 408, false)]
        [InlineData(SIPMethodsEnum.INVITE, false, 488, true)]
        [InlineData(SIPMethodsEnum.INVITE, false, 481, false)]
        [InlineData(SIPMethodsEnum.INVITE, false, 408, false)]
        public async Task OurRequestIsTurnedDown(SIPMethodsEnum method, bool hasOffer, int status, bool isCallKept)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            string sdp = call.Agent.Dialogue.SDP;
            string remoteSdp = call.Agent.Dialogue.RemoteSDP;

            call.Agent.MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
            Assert.True(Sender(call.Agent, method, hasOffer)());
            var request = call.WaitForRequest(method, isInDialog: true);
            Assert.Equal(hasOffer, call.Agent.Dialogue.SDP != sdp);
            call.Respond(request, (SIPResponseStatusCodesEnum)status, null);

            if (isCallKept)
            {
                await WaitForAsync(() => call.Agent.Dialogue.SDP == sdp, "The dialogue still has the offer that was turned down.");

                // The next one can be sent, so the first has been dealt with.
                Assert.True(await RetryAsync(call.Agent.SendUpdate));
                Assert.Equal(remoteSdp, call.Agent.Dialogue.RemoteSDP);
                Assert.True(call.Agent.IsCallActive);
            }
            else
            {
                call.WaitForRequest(SIPMethodsEnum.BYE);
                await WaitForAsync(() => !call.Agent.IsCallActive, "The call wasn't ended.");
            }
        }

        /// <summary>
        /// A re-INVITE that gets no response at all ends the call (RFC 3261 sections 12.2.1.2 and 14.1). One that got
        /// a provisional response didn't time out in that sense, and one that couldn't be sent wasn't lost: the call
        /// goes on after either.
        /// </summary>
        [Theory]
        [InlineData(true, false, false)]
        [InlineData(false, false, false)]
        [InlineData(true, true, true)]
        [InlineData(false, true, true)]
        [InlineData(true, false, true)]
        public async Task OurReInviteIsNotAnswered(bool hasOffer, bool isRinging, bool isCallKept)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            Assert.True(Sender(call.Agent, SIPMethodsEnum.INVITE, hasOffer)());
            var request = call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);
            Assert.True(call.Agent.SendReInvite());

            if (isRinging)
            {
                call.Respond(request, SIPResponseStatusCodesEnum.Trying, null);
                await WaitForAsync(() => call.GetTransaction(request).TransactionState == SIPTransactionStatesEnum.Proceeding, "The 100 wasn't taken.");
            }

            if (isCallKept && !isRinging)
            {
                call.Fail(request, SocketError.NetworkUnreachable);
            }
            else
            {
                call.GetTransaction(request).Expire(DateTime.Now);
            }

            Assert.Equal(isCallKept, call.Agent.IsCallActive);

            if (isCallKept)
            {
                call.WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > request.Header.CSeq);
            }
            else
            {
                // The one that was waiting goes with the call.
                call.WaitForRequest(SIPMethodsEnum.BYE);
                Assert.Null(call.FindRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > request.Header.CSeq, 100));
            }
        }

        /// <summary>
        /// No response to an UPDATE doesn't end the call if the far end never said it takes them.
        /// </summary>
        [Fact]
        public async Task UpdateTheFarEndMayHaveIgnoredKeepsTheCall()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync(allow: null);

            Assert.True(call.Agent.SendUpdate());
            call.Respond(call.WaitForRequest(SIPMethodsEnum.UPDATE), SIPResponseStatusCodesEnum.RequestTimeout, null);

            Assert.True(await RetryAsync(call.Agent.SendUpdate));
            Assert.True(call.Agent.IsCallActive);
        }

        /// <summary>
        /// An UPDATE with an offer we can't take gets a 488 that says why, and changes nothing.
        /// </summary>
        [Theory]
        [InlineData("3 GSM/8000")]
        [InlineData(null)]
        public async Task UpdateWithAnUnusableOfferIsRejected(string codec)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            var (sdp, remoteSdp, target) = (call.Agent.Dialogue.SDP, call.Agent.Dialogue.RemoteSDP, call.Agent.Dialogue.RemoteTarget.ToString());

            var response = call.Send(SIPMethodsEnum.UPDATE, codec != null ? Sdp("sendonly", codec: codec) : "v=0\r\nm=nonsense\r\n", contact: "sip:bob@192.0.2.99:5060");

            Assert.Equal(488, response.StatusCode);
            Assert.NotNull(response.Header.Warning);
            Assert.Equal(sdp, call.Agent.Dialogue.SDP);
            Assert.Equal(remoteSdp, call.Agent.Dialogue.RemoteSDP);
            Assert.Equal(target, call.Agent.Dialogue.RemoteTarget.ToString());
            Assert.False(call.Agent.IsOnRemoteHold);
            Assert.True(call.Agent.IsCallActive);
        }

        /// <summary>
        /// An exception from the application's own handler, for an offer the far end sent in an UPDATE, a re-INVITE
        /// or its 2xx to our re-INVITE without one, reaches the application. The far end has had its response, and
        /// only an offer in a 2xx, which can't be turned down any other way, ends the call.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.UPDATE)]
        [InlineData(SIPMethodsEnum.INVITE)]
        [InlineData(SIPMethodsEnum.ACK)]
        public async Task ExceptionInAHandlerReachesTheApplication(SIPMethodsEnum method)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            var dialogue = call.Agent.Dialogue;
            var thrown = new ApplicationException("The application can't add video.");
            var reported = new List<(SIPDialogue Dialogue, Exception Exception)>();
            call.Agent.OnRemoteMediaStreamAdded += _ => throw thrown;
            call.Agent.SessionChangeException += (dlg, excp) => reported.Add((dlg, excp));

            string offer = Sdp("sendrecv") + VIDEO_MEDIA;

            if (method == SIPMethodsEnum.ACK)
            {
                Assert.True(call.Agent.SendReInviteWithoutOffer());
                call.Respond(call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true), SIPResponseStatusCodesEnum.Ok, offer);
                call.WaitForRequest(SIPMethodsEnum.ACK, isInDialog: true);
                call.WaitForRequest(SIPMethodsEnum.BYE);
            }
            else
            {
                Assert.Equal(500, call.Send(method, offer).StatusCode);
            }

            await WaitForAsync(() => reported.Count > 0, "The application wasn't given the exception.");
            Assert.Equal((dialogue, thrown), Assert.Single(reported));
            Assert.Equal(method != SIPMethodsEnum.ACK, call.Agent.IsCallActive);
        }

        /// <summary>
        /// A 200 whose answer to our offer can't be used, can't be read or isn't there leaves the call as it was, with
        /// our offer withdrawn, and the next change can be made.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.INVITE, "codec")]
        [InlineData(SIPMethodsEnum.INVITE, "unreadable")]
        [InlineData(SIPMethodsEnum.INVITE, null)]
        [InlineData(SIPMethodsEnum.UPDATE, "codec")]
        [InlineData(SIPMethodsEnum.UPDATE, "unreadable")]
        [InlineData(SIPMethodsEnum.UPDATE, null)]
        public async Task UnusableAnswerInTheOkKeepsTheCall(SIPMethodsEnum method, string answer)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            string sdp = call.Agent.Dialogue.SDP;
            string remoteSdp = call.Agent.Dialogue.RemoteSDP;

            call.Agent.MediaSession.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
            Assert.True(Sender(call.Agent, method, true)());
            var request = call.WaitForRequest(method, isInDialog: true);
            Assert.NotEqual(sdp, call.Agent.Dialogue.SDP);
            call.Respond(request, SIPResponseStatusCodesEnum.Ok, answer switch
            {
                "codec" => Sdp("sendonly", codec: "3 GSM/8000"),
                "unreadable" => "v=0\r\no=- 1 1 IN IP4 192.0.2.10\r\nm=audio\r\n",
                _ => null
            });

            await WaitForAsync(() => call.Agent.Dialogue.SDP == sdp, "Our offer wasn't withdrawn.");
            Assert.Equal(remoteSdp, call.Agent.Dialogue.RemoteSDP);
            Assert.False(call.Agent.IsOnRemoteHold);
            Assert.True(call.Agent.IsCallActive);

            Assert.True(call.Agent.SendReInvite());
            call.WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.CSeq > request.Header.CSeq);
        }

        /// <summary>
        /// An ACK whose answer to our offer can't be used, or that has none, leaves the call as it was.
        /// </summary>
        [Theory]
        [InlineData("3 GSM/8000")]
        [InlineData(null)]
        public async Task UnusableAnswerInTheAckKeepsTheCall(string codec)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            string remoteSdp = call.Agent.Dialogue.RemoteSDP;

            call.SendAck(call.Send(SIPMethodsEnum.INVITE, null), codec != null ? Sdp("sendonly", codec: codec) : null);

            Assert.True(await RetryAsync(call.Agent.SendUpdate));
            Assert.Equal(remoteSdp, call.Agent.Dialogue.RemoteSDP);
            Assert.False(call.Agent.IsOnRemoteHold);
            Assert.True(call.Agent.IsCallActive);
        }

        /// <summary>
        /// Our 2xx to a re-INVITE without an offer, which has ours, that never gets an ACK ends the call (RFC 3261
        /// section 13.3.1.4). One that couldn't be sent doesn't: the session goes on as it was, without our offer.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task OurOfferInTheOkIsNotAcknowledged(bool isSent)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            string sdp = call.Agent.Dialogue.SDP;
            call.SendResult = isSent ? SocketError.Success : SocketError.NetworkUnreachable;

            int cseq = call.SendOnly(SIPMethodsEnum.INVITE, null);
            Assert.Equal(200, call.WaitForResponse(SIPMethodsEnum.INVITE, cseq).StatusCode);

            if (isSent)
            {
                call.TimeOutTheirs(cseq);
                call.WaitForRequest(SIPMethodsEnum.BYE);
                Assert.False(call.Agent.IsCallActive);
            }
            else
            {
                await WaitForAsync(() => call.GetTheirTransaction(cseq).TransactionState == SIPTransactionStatesEnum.Terminated, "Sending the 200 didn't fail.");
                call.SendResult = SocketError.Success;

                await WaitForAsync(() => call.Agent.Dialogue.SDP == sdp, "Our offer wasn't withdrawn.");
                Assert.True(await RetryAsync(() => call.Send(SIPMethodsEnum.UPDATE, Sdp("sendonly", version: 7)).StatusCode == 200), "The far end's next offer wasn't taken.");
                Assert.True(call.Agent.IsOnRemoteHold);
                Assert.True(call.Agent.IsCallActive);
                Assert.Null(call.FindRequest(SIPMethodsEnum.BYE, null, 200));
            }
        }

        #endregion

        #region Hanging up.

        /// <summary>
        /// OnCallHungup is raised once whichever end hangs up, for our own Hangup() before that returns.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task HangupByEitherEndIsRaised(bool isOurs)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            var dialogue = call.Agent.Dialogue;
            var hungup = new List<SIPDialogue>();
            call.Agent.OnCallHungup += hungup.Add;

            if (isOurs)
            {
                call.Agent.Hangup();
            }
            else
            {
                Assert.Equal(200, call.Send(SIPMethodsEnum.BYE, null).StatusCode);
                await WaitForAsync(() => hungup.Count > 0, "The far end's hang up wasn't raised.");
            }

            Assert.Same(dialogue, Assert.Single(hungup));
        }

        /// <summary>
        /// The user agent has let go of the call by the time OnCallHungup is raised, so a handler can place the
        /// next one.
        /// </summary>
        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public async Task CallCanBePlacedWhenHungup(bool isPlaced, bool isOurs)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = isPlaced ? await ScriptedCall.PlacedAsync() : await ScriptedCall.ReceivedAsync();
            var dialogue = call.Agent.Dialogue;
            var next = new SIPCallDescriptor("alice", "secret", "sip:carol@192.0.2.10", "sip:alice@example.com", "sip:carol@192.0.2.10", null, null, null, SIPCallDirection.Out, null, null, null);
            var hungup = new TaskCompletionSource<(SIPDialogue Ended, SIPDialogue Current)>(TaskCreationOptions.RunContinuationsAsynchronously);
            string failure = null;
            call.Agent.ClientCallFailed += (uac, error, response) => failure = error;
            call.Agent.OnCallHungup += ended =>
            {
                var current = call.Agent.Dialogue;
                _ = call.Agent.InitiateCallAsync(next, CreateMediaSession(false));
                hungup.TrySetResult((ended, current));
            };

            if (isOurs)
            {
                call.Agent.Hangup();
            }
            else
            {
                Assert.Equal(200, call.Send(SIPMethodsEnum.BYE, null).StatusCode);
            }

            Assert.True(await Task.WhenAny(hungup.Task, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == hungup.Task, "The hang up wasn't raised.");
            var (endedDialogue, currentDialogue) = await hungup.Task;
            Assert.Same(dialogue, endedDialogue);
            Assert.Null(currentDialogue);
            Assert.Null(failure);
            call.WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.CallId == next.CallId);
        }

        /// <summary>
        /// A handler of OnCallHungup can dispose of the user agent, which waits for a call that is being ended.
        /// </summary>
        [Fact]
        public async Task UserAgentCanBeDisposedWhenHungup()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            // Not disposed of here: the handler disposes of its user agent, which can only be done once.
            var call = await ScriptedCall.PlacedAsync();
            call.Agent.OnCallHungup += _ => call.Agent.Dispose();

            var hangup = Task.Run(call.Agent.Hangup);

            Assert.True(await Task.WhenAny(hangup, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == hangup, "The hang up didn't return.");
            await hangup;
        }

        /// <summary>
        /// Our Hangup() at the same time as the far end's BYE, which ends the call on another thread and clears the
        /// client or server user agent and the media session that Hangup() is using. Seen on CI as a
        /// NullReferenceException in Hangup() when both ends of a call hung up at once. The window is a few
        /// instructions wide, so this catches it only now and then: in about one run in five on an Apple M3.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task HangupWhileTheFarEndHangsUp(bool isPlaced)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            for (int round = 0; round < 300; round++)
            {
                using var call = isPlaced ? await ScriptedCall.PlacedAsync() : await ScriptedCall.ReceivedAsync();
                var dialogue = call.Agent.Dialogue;
                using var barrier = new Barrier(2);

                await Task.WhenAll(
                    Task.Factory.StartNew(() =>
                    {
                        barrier.SignalAndWait();
                        call.SendOnly(SIPMethodsEnum.BYE, null, dialogue: dialogue);
                    }, TaskCreationOptions.LongRunning),
                    Task.Factory.StartNew(() =>
                    {
                        barrier.SignalAndWait();
                        call.Agent.Hangup();
                    }, TaskCreationOptions.LongRunning));

                await WaitForAsync(() => !call.Agent.IsCallActive, "The call didn't end.");
            }
        }

        /// <summary>
        /// For a call that never came up OnCallHungup is raised, without a dialogue, if the far end turned it down,
        /// and not if we cancelled it.
        /// </summary>
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task HangupOfACallThatNeverCameUp(bool isWebRtc, bool isCancelled)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var channel = new RecordingSIPChannel(SIPProtocolsEnum.udp, 15080);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);
            using var agent = new SIPUserAgent(transport, null) { MaxUdpRequestSize = null };
            var hungup = new List<SIPDialogue>();
            agent.OnCallHungup += hungup.Add;

            try
            {
                var calling = agent.Call("sip:bob@192.0.2.10", null, null, CreateMediaSession(isWebRtc));
                var invite = channel.WaitForRequest(SIPMethodsEnum.INVITE).Request;
                Assert.NotNull(invite);

                if (isCancelled)
                {
                    agent.Cancel();
                }

                var busy = SIPResponse.GetResponse(invite, isCancelled ? SIPResponseStatusCodesEnum.RequestTerminated : SIPResponseStatusCodesEnum.BusyHere, null);
                busy.Header.To.ToTag = CallProperties.CreateNewTag();
                channel.Receive(new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Parse("192.0.2.10"), 5060), busy.ToString());

                Assert.True(await Task.WhenAny(calling, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == calling, "The call attempt didn't end.");
                Assert.False(await calling);
                await Task.Delay(200);
                Assert.Equal(isCancelled ? new SIPDialogue[0] : new SIPDialogue[] { null }, hungup);
            }
            finally
            {
                transport.Shutdown();
            }
        }

        #endregion

        #region Target refresh and credentials.

        /// <summary>
        /// An UPDATE is a target refresh, with an offer or without: the call's requests go to its Contact from then
        /// on (RFC 3311 section 5.1).
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task UpdateMovesTheRemoteTarget(bool hasOffer)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();

            var response = call.Send(SIPMethodsEnum.UPDATE, hasOffer ? Sdp("sendrecv", version: 7) : null, contact: "sip:bob@192.0.2.99:5080");
            Assert.Equal(200, response.StatusCode);
            Assert.Equal(hasOffer, response.Body != null);
            Assert.Equal("alice", response.Header.Contact.Single().ContactURI.User);

            call.Agent.Hangup();
            Assert.Equal("sip:bob@192.0.2.99:5080", call.WaitForRequest(SIPMethodsEnum.BYE).URI.ToString());
        }

        /// <summary>
        /// A re-INVITE is a target refresh whichever end sends it: the call's requests go to the Contact in the far
        /// end's re-INVITE, or in its 2xx to ours, from then on (RFC 3261 section 12.2).
        /// </summary>
        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public async Task ReInviteMovesTheRemoteTarget(bool isOurs, bool hasOffer)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const string NEW_CONTACT = "sip:bob@192.0.2.99:5080";
            using var call = await ScriptedCall.PlacedAsync();
            string sdp = Sdp("sendrecv", version: 7);

            if (isOurs)
            {
                Assert.True(Sender(call.Agent, SIPMethodsEnum.INVITE, hasOffer)());
                call.Respond(call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true), SIPResponseStatusCodesEnum.Ok, sdp, NEW_CONTACT);
            }
            else
            {
                var ok = call.Send(SIPMethodsEnum.INVITE, hasOffer ? sdp : null, NEW_CONTACT);
                Assert.Equal(200, ok.StatusCode);
                call.SendAck(ok, hasOffer ? null : sdp);
            }

            await WaitForAsync(() => call.Agent.Dialogue.RemoteSDP == sdp, "The exchange didn't complete.");
            call.Agent.Hangup();
            Assert.Equal(NEW_CONTACT, call.WaitForRequest(SIPMethodsEnum.BYE).URI.ToString());
        }

        /// <summary>
        /// A re-INVITE that's turned down doesn't move the target, whichever end sent it.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task RejectedReInviteDoesNotMoveTheRemoteTarget(bool isOurs)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            const string NEW_CONTACT = "sip:bob@192.0.2.99:5080";
            using var call = await ScriptedCall.PlacedAsync();
            string target = call.Agent.Dialogue.RemoteTarget.ToString();

            if (isOurs)
            {
                Assert.True(call.Agent.SendReInvite());
                var ours = call.WaitForRequest(SIPMethodsEnum.INVITE, isInDialog: true);
                call.Respond(ours, SIPResponseStatusCodesEnum.NotAcceptableHere, null, NEW_CONTACT);
                call.WaitForRequest(SIPMethodsEnum.ACK, x => x.Header.CSeq == ours.Header.CSeq);
            }
            else
            {
                Assert.Equal(488, call.Send(SIPMethodsEnum.INVITE, Sdp("sendrecv", codec: "3 GSM/8000"), NEW_CONTACT).StatusCode);
            }

            Assert.Equal(target, call.Agent.Dialogue.RemoteTarget.ToString());
        }

        /// <summary>
        /// Each request that's challenged is sent again with the call's credentials and carries on from there: the
        /// answer to an offer is set, a re-INVITE's as well, which used to be dropped, and an offer is answered in
        /// the ACK. The next request's CSeq follows on. Credentials the far end turns down aren't tried again.
        /// </summary>
        [Theory]
        [InlineData(SIPMethodsEnum.UPDATE, true)]
        [InlineData(SIPMethodsEnum.INVITE, true)]
        [InlineData(SIPMethodsEnum.INVITE, false)]
        public async Task ChallengedRequestIsSentWithCredentials(SIPMethodsEnum method, bool hasOffer)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using var call = await ScriptedCall.PlacedAsync();
            var send = Sender(call.Agent, method, hasOffer);

            Assert.True(send());
            var request = call.WaitForRequest(method, isInDialog: true);
            call.Challenge(request);

            var authenticated = call.WaitForRequest(method, x => x.Header.HasAuthenticationHeader);
            string sdp = Sdp("sendrecv", version: 7);
            call.Respond(authenticated, SIPResponseStatusCodesEnum.Ok, sdp);
            await WaitForAsync(() => call.Agent.Dialogue.RemoteSDP == sdp, "The far end's SDP wasn't set.");

            if (method == SIPMethodsEnum.INVITE)
            {
                var ack = call.WaitForRequest(SIPMethodsEnum.ACK, x => x.Header.CSeq == authenticated.Header.CSeq);
                Assert.Equal(!hasOffer, ack.Body != null);
            }

            Assert.True(await RetryAsync(send));
            var next = call.WaitForRequest(method, x => x.Header.CSeq > authenticated.Header.CSeq);
            call.Challenge(next);
            var nextAuthenticated = call.WaitForRequest(method, x => x.Header.CSeq > next.Header.CSeq);
            Assert.True(nextAuthenticated.Header.HasAuthenticationHeader);
            call.Challenge(nextAuthenticated);

            Assert.Null(call.FindRequest(method, x => x.Header.CSeq > nextAuthenticated.Header.CSeq, 500));
            Assert.True(call.Agent.IsCallActive);
        }

        #endregion

        #region Helpers.

        /// <summary>
        /// The far end's SDP: audio only.
        /// </summary>
        private static string Sdp(string direction, int version = 2, string codec = "0 PCMU/8000") =>
            "v=0\r\n" +
            $"o=- 3000 {version} IN IP4 127.0.0.1\r\n" +
            "s=-\r\n" +
            "c=IN IP4 127.0.0.1\r\n" +
            "t=0 0\r\n" +
            $"m=audio 49170 RTP/AVP {codec.Split(' ')[0]}\r\n" +
            $"a=rtpmap:{codec}\r\n" +
            $"a={direction}\r\n";

        private static Func<bool> Sender(SIPUserAgent agent, SIPMethodsEnum method, bool hasOffer) =>
            method == SIPMethodsEnum.UPDATE ? agent.SendUpdate :
            hasOffer ? agent.SendReInvite : agent.SendReInviteWithoutOffer;

        private static MediaStreamStatusEnum? AudioDirection(string sdp) =>
            SDP.ParseSDPDescription(sdp).Media.Single(x => x.Media == SDPMediaTypesEnum.audio).MediaStreamStatus;

        /// <summary>
        /// Whether the offerer has the answer with this direction. IsOnRemoteHold changes before the answer is made,
        /// while both ends still have the SDP of the exchange before.
        /// </summary>
        private static bool IsAnswered(SIPUserAgent offerer, SIPUserAgent answerer, MediaStreamStatusEnum direction) =>
            offerer.Dialogue.RemoteSDP == answerer.Dialogue.SDP && AudioDirection(answerer.Dialogue.SDP) == direction;

        private static void AssertStable(params SIPUserAgent[] agents)
        {
            foreach (var peerConnection in agents.Select(x => x.MediaSession).OfType<RTCPeerConnection>())
            {
                Assert.Equal(RTCSignalingState.stable, peerConnection.signalingState);
            }
        }

        /// <summary>
        /// The next answer the user agent takes from the far end.
        /// </summary>
        private static async Task<string> RemoteAnswerAsync(SIPUserAgent agent)
        {
            var answered = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            ((RTPSession)agent.MediaSession).OnDescriptionSet += record =>
            {
                if (!record.IsLocal && record.Type == RTCSdpType.answer && record.Result == SetDescriptionResultEnum.OK)
                {
                    answered.TrySetResult(record.Sdp);
                }
            };

            Assert.True(await Task.WhenAny(answered.Task, Task.Delay(WAIT_TIMEOUT_MILLISECONDS)) == answered.Task, "No answer was taken from the far end.");
            return await answered.Task;
        }

        private static async Task WaitForAsync(Func<bool> condition, string failure)
        {
            for (int i = 0; i < WAIT_TIMEOUT_MILLISECONDS / 20 && !condition(); i++)
            {
                await Task.Delay(20);
            }

            Assert.True(condition(), failure);
        }

        /// <summary>
        /// Sends a request once the exchange before it is over: the last message of that one, an ACK say, may still
        /// be on its way.
        /// </summary>
        private static async Task<bool> RetryAsync(Func<bool> send)
        {
            for (int i = 0; i < WAIT_TIMEOUT_MILLISECONDS / 20; i++)
            {
                if (send())
                {
                    return true;
                }

                await Task.Delay(20);
            }

            return false;
        }

        private static IMediaSession CreateMediaSession(bool isWebRtc)
        {
            var track = new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU));

            if (isWebRtc)
            {
                var peerConnection = new RTCPeerConnection(null);
                peerConnection.addTrack(track);
                return peerConnection;
            }

            return new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithTrack(track).Build();
        }

        /// <summary>
        /// A call between two user agents over loopback, each with its own transport.
        /// </summary>
        private sealed class TwoAgents : IDisposable
        {
            public SIPTransport CallerTransport { get; } = new SIPTransport();
            public SIPTransport CalleeTransport { get; } = new SIPTransport();
            public SIPUserAgent Caller { get; private set; }
            public SIPUserAgent Callee { get; private set; }

            public static async Task<TwoAgents> CallAsync(bool isWebRtc)
            {
                var call = new TwoAgents();
                var calleeChannel = new SIPUDPChannel(IPAddress.Loopback, 0);
                call.CalleeTransport.AddSIPChannel(calleeChannel);
                call.CallerTransport.AddSIPChannel(new SIPUDPChannel(IPAddress.Loopback, 0));

                // No size limit, so a WebRTC offer goes straight over UDP rather than after TCP has been refused.
                call.Callee = new SIPUserAgent(call.CalleeTransport, null, isTransportExclusive: false) { MaxUdpRequestSize = null };
                call.Caller = new SIPUserAgent(call.CallerTransport, null, isTransportExclusive: false) { MaxUdpRequestSize = null };

                var answered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                call.Callee.OnIncomingCall += async (ua, request) =>
                    answered.TrySetResult(await ua.Answer(ua.AcceptCall(request), CreateMediaSession(isWebRtc)));

                Assert.True(await call.Caller.Call($"sip:callee@{calleeChannel.ListeningEndPoint}", null, null, CreateMediaSession(isWebRtc)), "The call wasn't answered.");
                Assert.True(await answered.Task, "The callee couldn't answer.");
                return call;
            }

            public void Dispose()
            {
                Caller.Dispose();
                Callee.Dispose();
                CallerTransport.Shutdown();
                CalleeTransport.Shutdown();
            }
        }

        /// <summary>
        /// A call between a user agent and a far end the test plays, one message at a time.
        /// </summary>
        private sealed class ScriptedCall : IDisposable
        {
            private static readonly SIPEndPoint FarEndPoint = new SIPEndPoint(SIPProtocolsEnum.udp, IPAddress.Parse("192.0.2.10"), 5060);

            private const string FAR_CONTACT = "sip:bob@192.0.2.10:5060";

            private readonly SIPTransport _transport = new SIPTransport();
            private readonly RecordingSIPChannel _channel = new RecordingSIPChannel(SIPProtocolsEnum.udp, 15080);
            private IMediaSession _mediaSession = CreateMediaSession(false);
            private readonly List<string> _sent = new List<string>();
            private readonly List<SIPRequest> _received = new List<SIPRequest>();
            private int _cseq = 100;

            public SIPUserAgent Agent { get; }

            /// <summary>
            /// What the transport gets for each message the user agent sends.
            /// </summary>
            public SocketError SendResult { set => _channel.SendResult = value; }

            private ScriptedCall()
            {
                _transport.AddSIPChannel(_channel);
                Agent = new SIPUserAgent(_transport, null);
            }

            /// <summary>
            /// A call the user agent placed.
            /// </summary>
            public static async Task<ScriptedCall> PlacedAsync(string allow = ALLOW_WITH_UPDATE)
            {
                var call = new ScriptedCall();
                await call.PlaceAsync(allow);
                return call;
            }

            /// <summary>
            /// Has the user agent place a call, its first or one after the last has ended, and answers it.
            /// </summary>
            public async Task PlaceAsync(string allow)
            {
                if (_mediaSession.IsClosed)
                {
                    _mediaSession = CreateMediaSession(false);
                }

                var descriptor = new SIPCallDescriptor("alice", "secret", "sip:bob@192.0.2.10", "sip:alice@example.com", "sip:bob@192.0.2.10", null, null, null, SIPCallDirection.Out, null, null, null);
                await Agent.InitiateCallAsync(descriptor, _mediaSession);

                var ok = CreateResponse(WaitForRequest(SIPMethodsEnum.INVITE, x => x.Header.CallId == descriptor.CallId), SIPResponseStatusCodesEnum.Ok, Sdp("sendrecv", version: 1));
                ok.Header.To.ToTag = CallProperties.CreateNewTag();
                ok.Header.Allow = allow;
                _channel.Receive(FarEndPoint, ok.ToString());

                await WaitForAsync(() => Agent.IsCallActive, "The call wasn't answered.");
            }

            /// <summary>
            /// A call the user agent answered.
            /// </summary>
            /// <param name="allow">The far end's Allow header, or null for none.</param>
            /// <param name="isServerAgentOnly">True to answer with the server user agent, not the full one.</param>
            public static async Task<ScriptedCall> ReceivedAsync(string allow = ALLOW_WITH_UPDATE, bool isServerAgentOnly = false)
            {
                var call = new ScriptedCall();
                call.Agent.OnIncomingCall += async (ua, request) =>
                {
                    var uas = ua.AcceptCall(request);

                    if (isServerAgentOnly)
                    {
                        uas.Answer(SDP.SDP_MIME_CONTENTTYPE, Sdp("sendrecv"), SIPDialogueTransferModesEnum.Default);
                    }
                    else
                    {
                        await ua.Answer(uas, call._mediaSession);
                    }
                };

                var invite = call.CreateRequest(SIPMethodsEnum.INVITE, 1, Sdp("sendrecv", version: 1), FAR_CONTACT,
                    CallProperties.CreateNewCallId(), CallProperties.CreateNewTag(), null);
                invite.Header.Allow = allow;
                call._channel.Receive(FarEndPoint, invite.ToString());

                call.SendAck(call.WaitForResponse(SIPMethodsEnum.INVITE, 1), null);
                await WaitForAsync(() => isServerAgentOnly || call.Agent.IsCallActive, "The call wasn't answered.");
                return call;
            }

            /// <summary>
            /// Sends a request from the far end and waits for the final response.
            /// </summary>
            public SIPResponse Send(SIPMethodsEnum method, string sdp, string contact = FAR_CONTACT)
            {
                int cseq = SendOnly(method, sdp, contact);
                var response = WaitForResponse(method, cseq);

                if (method == SIPMethodsEnum.INVITE && response.StatusCode >= 300)
                {
                    SendAck(response, null);
                }

                return response;
            }

            /// <param name="dialogue">The call's dialogue when the user agent may no longer have it.</param>
            public int SendOnly(SIPMethodsEnum method, string sdp, string contact = FAR_CONTACT, SIPDialogue dialogue = null)
            {
                dialogue ??= Agent.Dialogue;
                var request = CreateRequest(method, ++_cseq, sdp, contact, dialogue.CallId, dialogue.RemoteTag, dialogue.LocalTag);
                _received.Add(request);
                _channel.Receive(FarEndPoint, request.ToString());
                return _cseq;
            }

            /// <summary>
            /// Acknowledges a response to the far end's INVITE or re-INVITE.
            /// </summary>
            public void SendAck(SIPResponse response, string sdp) =>
                _channel.Receive(FarEndPoint, CreateRequest(SIPMethodsEnum.ACK, response.Header.CSeq, sdp, FAR_CONTACT,
                    response.Header.CallId, response.Header.From.FromTag, response.Header.To.ToTag).ToString());

            /// <summary>
            /// Responds to a request from the user agent.
            /// </summary>
            public void Respond(SIPRequest request, SIPResponseStatusCodesEnum status, string sdp, string contact = FAR_CONTACT) =>
                _channel.Receive(FarEndPoint, CreateResponse(request, status, sdp, contact).ToString());

            /// <summary>
            /// Our transaction for a request the user agent sent.
            /// </summary>
            public SIPTransaction GetTransaction(SIPRequest request) =>
                _transport.m_transactionEngine.GetTransaction(CreateResponse(request, SIPResponseStatusCodesEnum.Ok, null));

            /// <summary>
            /// Has a request the user agent sent fail as if the transport couldn't send it.
            /// </summary>
            public void Fail(SIPRequest request, SocketError reason) => GetTransaction(request).Failed(reason);

            /// <summary>
            /// Times out the far end's INVITE, whose ACK never came.
            /// </summary>
            public void TimeOutTheirs(int cseq) => GetTheirTransaction(cseq).Expire(DateTime.Now);

            /// <summary>
            /// Our transaction for the far end's INVITE.
            /// </summary>
            public SIPTransaction GetTheirTransaction(int cseq) =>
                _transport.m_transactionEngine.GetTransaction(_received.Single(x => x.Header.CSeq == cseq && x.Method == SIPMethodsEnum.INVITE));

            /// <summary>
            /// Hangs up from the far end and waits until the user agent can take another call: that's a little after
            /// <see cref="SIPUserAgent.IsCallActive"/> is false.
            /// </summary>
            public async Task EndAsync()
            {
                Assert.Equal(200, Send(SIPMethodsEnum.BYE, null).StatusCode);
                await WaitForAsync(() => Agent.Dialogue == null, "The call didn't end.");
            }

            public void Challenge(SIPRequest request)
            {
                var challenge = CreateResponse(request, SIPResponseStatusCodesEnum.ProxyAuthenticationRequired, null);
                challenge.Header.AuthenticationHeaders.Add(new SIPAuthenticationHeader(SIPAuthorisationHeadersEnum.ProxyAuthenticate, "sipsorcery.test", CallProperties.CreateNewTag()));
                _channel.Receive(FarEndPoint, challenge.ToString());
            }

            public SIPRequest WaitForRequest(SIPMethodsEnum method, bool isInDialog) => WaitForRequest(method, x => !isInDialog || x.Header.To.ToTag != null);

            public SIPRequest WaitForRequest(SIPMethodsEnum method, Func<SIPRequest, bool> match = null)
            {
                var request = FindRequest(method, match, WAIT_TIMEOUT_MILLISECONDS);
                Assert.True(request != null, $"The {method} wasn't sent.");
                return request;
            }

            /// <summary>
            /// The first request sent with the method that matches, waiting for it, or null if there's none.
            /// </summary>
            public SIPRequest FindRequest(SIPMethodsEnum method, Func<SIPRequest, bool> match, int timeoutMilliseconds) =>
                Find(x => x.StartsWith(method + " ", StringComparison.Ordinal) ? SIPRequest.ParseSIPRequest(x) : null, match, timeoutMilliseconds);

            /// <summary>
            /// The final response to the far end's request.
            /// </summary>
            public SIPResponse WaitForResponse(SIPMethodsEnum method, int cseq)
            {
                var response = Find(x => x.StartsWith("SIP/2.0 ", StringComparison.Ordinal) ? SIPResponse.ParseSIPResponse(x) : null,
                    x => x.StatusCode >= 200 && x.Header.CSeq == cseq && x.Header.CSeqMethod == method, WAIT_TIMEOUT_MILLISECONDS);
                Assert.True(response != null, $"There was no response to the {method} with CSeq {cseq}.");
                return response;
            }

            /// <summary>
            /// Where a request already sent comes in the order they were.
            /// </summary>
            public int IndexOf(SIPMethodsEnum method, int? cseq = null) =>
                _sent.FindIndex(x => x.StartsWith(method + " ", StringComparison.Ordinal) && (cseq == null || SIPRequest.ParseSIPRequest(x).Header.CSeq == cseq));

            private T Find<T>(Func<string, T> parse, Func<T, bool> match, int timeoutMilliseconds) where T : class
            {
                var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);

                for (int i = 0; ; i++)
                {
                    if (i == _sent.Count)
                    {
                        var remaining = deadline - DateTime.UtcNow;
                        if (remaining <= TimeSpan.Zero || !_channel.Sent.TryTake(out var sent, remaining))
                        {
                            return null;
                        }

                        _sent.Add(sent.Message);
                    }

                    var message = parse(_sent[i]);
                    if (message != null && (match == null || match(message)))
                    {
                        return message;
                    }
                }
            }

            private static SIPResponse CreateResponse(SIPRequest request, SIPResponseStatusCodesEnum status, string sdp, string contact = FAR_CONTACT)
            {
                var response = SIPResponse.GetResponse(request, status, null);
                response.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, SIPURI.ParseSIPURI(contact)) };

                if (sdp != null)
                {
                    response.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                    response.Body = sdp;
                }

                return response;
            }

            private SIPRequest CreateRequest(SIPMethodsEnum method, int cseq, string sdp, string contact, string callId, string fromTag, string toTag)
            {
                var uri = SIPURI.ParseSIPURI($"sip:alice@127.0.0.1:{_channel.Port}");
                var request = new SIPRequest(method, uri);
                request.Header = new SIPHeader(
                    new SIPFromHeader(null, SIPURI.ParseSIPURI("sip:bob@192.0.2.10"), fromTag),
                    new SIPToHeader(null, uri, toTag),
                    cseq,
                    callId);
                request.Header.CSeqMethod = method;
                request.Header.Vias.PushViaHeader(new SIPViaHeader(FarEndPoint.GetIPEndPoint(), CallProperties.CreateBranchId()));
                request.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, SIPURI.ParseSIPURI(contact)) };
                request.Header.MaxForwards = 70;

                if (sdp != null)
                {
                    request.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                    request.Body = sdp;
                }

                return request;
            }

            public void Dispose()
            {
                Agent.Dispose();
                _mediaSession.Close(null);
                _transport.Shutdown();
            }
        }

        #endregion
    }
}
