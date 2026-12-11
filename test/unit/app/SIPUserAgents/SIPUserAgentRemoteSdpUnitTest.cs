//-----------------------------------------------------------------------------
// Filename: SIPUserAgentRemoteSdpUnitTest.cs
//
// Description: Unit tests for how SIPUserAgent handles an SDP from the remote
// party that can't be used, and exceptions while handling the responses to a
// call it places. An SDP that can't be parsed is a failed negotiation: the call
// is rejected or hung up. An exception, from the media session or from an
// application's event handler, is passed to the application. Either used to be
// thrown from async void handlers, with nothing above them to catch it, which
// ended the process.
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
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.Sys;
using SIPSorceryMedia.Abstractions;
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

        /// <summary>
        /// An SDP whose only m= line is of a media type this library doesn't know. It parses, the line kept as an
        /// invalid one, but there's no media in it for a session with an audio stream. The parser used to throw on
        /// it.
        /// </summary>
        private const string UNKNOWN_MEDIA_SDP =
            "v=0\r\n" +
            "o=- 0 0 IN IP4 127.0.0.1\r\n" +
            "s=-\r\n" +
            "c=IN IP4 127.0.0.1\r\n" +
            "t=0 0\r\n" +
            "m=audio-1 49170 RTP/AVP 0\r\n" +
            "a=rtpmap:0 PCMU/8000\r\n";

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
        /// A media session that throws when given the remote description.
        /// </summary>
        private class ThrowingMediaSession : MockMediaSession, IMediaSession
        {
            public new SetDescriptionResultEnum SetRemoteDescription(SdpType type, SDP sessionDescription)
                => throw new ApplicationException("The media session threw on the remote description.");
        }

        /// <summary>
        /// A media session that, like one with only an audio stream, can't use a remote description with no audio
        /// in it.
        /// </summary>
        private class AudioMediaSession : MockMediaSession, IMediaSession
        {
            public new SetDescriptionResultEnum SetRemoteDescription(SdpType type, SDP sessionDescription) =>
                sessionDescription.Media.Any(x => x.Media == SDPMediaTypesEnum.audio) ?
                    base.SetRemoteDescription(type, sessionDescription) :
                    SetDescriptionResultEnum.NoMatchingMediaType;
        }

        /// <summary>
        /// Verifies that the SDP used here parses, with no audio in it.
        /// </summary>
        [Fact]
        public void UnknownMediaSdpParses()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var sdp = SDP.ParseSDPDescription(UNKNOWN_MEDIA_SDP);

            Assert.Equal(SDPMediaTypesEnum.invalid, sdp.Media.Single().Media);
        }

        /// <summary>
        /// Verifies that a call we place that's answered with an rtpmap out of RTP's payload type range is set
        /// up with the answer's other formats. The answer used to throw out of an async void handler.
        /// </summary>
        [Fact]
        public async Task CallAnsweredWithRtpmapPayloadTypeOutOfRange()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6210);
            var mediaSession = new MockMediaSession();

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6211", null, null, mediaSession);

                await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.Ok, RTPMAP_128_SDP);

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
        /// Verifies that a call we place that's answered with an SDP the media session can't use fails and is hung
        /// up, as one answered without an SDP is. It's the remote party's to fix, so it's no exception here.
        /// </summary>
        [Fact]
        public async Task CallAnsweredWithUnusableSdpFails()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6212);
            string failureReason = null;
            Exception passedException = null;
            agent.ClientCallFailed += (uac, error, resp) => failureReason = error;
            agent.ClientCallException += (uac, excp) => passedException = excp;

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6213", null, null, new AudioMediaSession());

                await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.Ok, UNKNOWN_MEDIA_SDP);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                Assert.False(await callTask, "The call should have failed.");
                Assert.NotNull(failureReason);
                Assert.Null(passedException);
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
        /// Verifies that the media session throwing on the answer to a call we place passes the exception to
        /// the application: Call() throws it and ClientCallException is raised with it. The call is hung up and
        /// ClientCallFailed follows, as for any other failed answer.
        /// </summary>
        [Fact]
        public async Task CallAnsweredMediaSessionExceptionPassedToApplication()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6214);
            string failureReason = null;
            Exception passedException = null;
            agent.ClientCallFailed += (uac, error, resp) => failureReason = error;
            agent.ClientCallException += (uac, excp) => passedException = excp;

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6215", null, null, new ThrowingMediaSession());

                await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.Ok, PCMU_SDP);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                var thrown = await Assert.ThrowsAsync<ApplicationException>(() => callTask);
                Assert.Same(thrown, passedException);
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
        /// Verifies that an application's ClientCallAnswered handler throwing passes the exception back to the
        /// application, from Call(), and doesn't end the process. The answer wasn't handled, so the call is
        /// hung up.
        /// </summary>
        [Fact]
        public async Task CallAnsweredHandlerExceptionPassedToApplication()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6216);
            agent.ClientCallAnswered += (uac, resp) => throw new InvalidOperationException("The application's handler threw.");

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6217", null, null, new MockMediaSession());

                await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.Ok, PCMU_SDP);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => callTask);
                Assert.Equal("The application's handler threw.", thrown.Message);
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
        /// Verifies that Call() doesn't throw until the attempt whose answer couldn't be handled is over: the
        /// application's event handlers have run and the call has been hung up and ended. Completed from the
        /// exception's event, as it was, Call() threw with the call still active. The application's
        /// ClientCallFailed handler, which comes after the exception, is held as a slow one would be.
        /// </summary>
        [Fact]
        public async Task CallAnsweredExceptionEndsCallBeforeCallThrows()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6232);
            bool hungup = false;
            using var failedHandlerEntered = new ManualResetEventSlim();
            using var releaseFailedHandler = new ManualResetEventSlim();
            agent.ClientCallAnswered += (uac, resp) => throw new InvalidOperationException("The application's handler threw.");
            agent.OnCallHungup += (dialogue) => hungup = true;
            agent.ClientCallFailed += (uac, error, resp) =>
            {
                failedHandlerEntered.Set();
                releaseFailedHandler.Wait(WAIT_TIMEOUT_MILLISECONDS);
            };

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6233", null, null, new MockMediaSession());

                await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.Ok, PCMU_SDP);

                Assert.True(await WaitForAsync(() => failedHandlerEntered.IsSet), "ClientCallFailed was not raised.");
                Assert.False(await WaitAsync(callTask, 200), "Call() returned while the application's handler was still running.");
                releaseFailedHandler.Set();

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                await Assert.ThrowsAsync<InvalidOperationException>(() => callTask);
                Assert.False(agent.IsCallActive, "The call was still active when Call() threw.");
                Assert.Null(agent.Dialogue);
                Assert.True(hungup, "OnCallHungup was not raised before Call() threw.");
                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("BYE ")), "The answered call was not hung up.");
            }
            finally
            {
                releaseFailedHandler.Set();
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that an application's ClientCallAnswered handler added after Call() throwing makes Call() throw.
        /// Call() used to take its result from its own handler for the event, which ran before this one, and
        /// returned true for the call that was then hung up.
        /// </summary>
        [Fact]
        public async Task CallAnsweredHandlerAddedAfterCallExceptionPassedToApplication()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6234);

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6235", null, null, new MockMediaSession());
                agent.ClientCallAnswered += (uac, resp) => throw new InvalidOperationException("The application's handler threw.");

                await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.Ok, PCMU_SDP);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                await Assert.ThrowsAsync<InvalidOperationException>(() => callTask);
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
        /// Verifies that Call() for a call that's turned down doesn't return until the attempt is over: the
        /// application's ClientCallFailed handlers have run, this one added after Call() and held, and the attempt
        /// has been ended, its media session closed. Call() used to return false from its own handler for the
        /// event, while the attempt was still being ended.
        /// </summary>
        [Fact]
        public async Task CallRejectedEndedBeforeCallReturns()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6236);
            var mediaSession = new MockMediaSession();
            using var failedHandlerEntered = new ManualResetEventSlim();
            using var releaseFailedHandler = new ManualResetEventSlim();

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6237", null, null, mediaSession);
                agent.ClientCallFailed += (uac, error, resp) =>
                {
                    failedHandlerEntered.Set();
                    releaseFailedHandler.Wait(WAIT_TIMEOUT_MILLISECONDS);
                };

                await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.BusyHere, null);

                Assert.True(await WaitForAsync(() => failedHandlerEntered.IsSet), "ClientCallFailed was not raised.");
                Assert.False(await WaitAsync(callTask, 200), "Call() returned while the application's handler was still running.");
                releaseFailedHandler.Set();

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                Assert.False(await callTask, "The call should have failed.");
                Assert.True(mediaSession.IsClosed, "The media session was not closed when Call() returned.");
                Assert.Null(agent.MediaSession);
            }
            finally
            {
                releaseFailedHandler.Set();
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that the media session throwing on the early media SDP of a 183 passes the exception to the
        /// application, from Call() and ClientCallException, and cancels the call attempt. Call() throws once the
        /// cancel has failed the attempt.
        /// </summary>
        [Fact]
        public async Task CallRingingMediaSessionExceptionPassedToApplication()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6218);
            Exception passedException = null;
            string failureReason = null;
            agent.ClientCallException += (uac, excp) => passedException = excp;
            agent.ClientCallFailed += (uac, error, resp) => failureReason = error;

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6219", null, null, new ThrowingMediaSession());

                await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.SessionProgress, PCMU_SDP);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                var thrown = await Assert.ThrowsAsync<ApplicationException>(() => callTask);
                Assert.Same(thrown, passedException);
                Assert.NotNull(failureReason);
                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("CANCEL ")), "The call attempt was not cancelled.");
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that a 183 whose early media SDP the media session can't use leaves the call ringing: the
        /// answer can still have a usable SDP.
        /// </summary>
        [Fact]
        public async Task CallRingingWithUnusableSdpGoesOn()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6220);
            var mediaSession = new AudioMediaSession();

            try
            {
                var callTask = agent.Call("sip:127.0.0.1:6221", null, null, mediaSession);

                var invite = await RespondToSentInviteAsync(channel, channelEndPoint, SIPResponseStatusCodesEnum.SessionProgress, UNKNOWN_MEDIA_SDP);
                await Task.Delay(200);
                Assert.DoesNotContain(channel.AllSentMessages, x => x.StartsWith("CANCEL "));

                Respond(channel, channelEndPoint, invite, SIPResponseStatusCodesEnum.Ok, PCMU_SDP);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                Assert.True(await callTask, "The call was not set up.");
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that early media into a WebRTC media session is taken as a provisional answer, which the
        /// final response's answer completes (RFC 9429 section 4.1.10.1); or, with no SDP in the final
        /// response, the provisional answer becomes the answer. An answer with no offer outstanding would be
        /// refused.
        /// </summary>
        [Theory]
        [InlineData(6228, true)]
        [InlineData(6230, false)]
        public async Task CallRingingIntoPeerConnectionIsProvisional(int port, bool sdpInOk)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(port);
            using var pc = new PeerConnectionBuilder().WithAudioTrack().Build();
            using var remote = new PeerConnectionBuilder().WithAudioTrack().Build();

            try
            {
                var callTask = agent.Call($"sip:127.0.0.1:{port + 1}", null, null, pc);

                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("INVITE ")), "The INVITE was not sent.");
                var invite = SIPRequest.ParseSIPRequest(
                    SIPMessageBuffer.ParseSIPMessage(channel.AllSentMessages.First(x => x.StartsWith("INVITE ")), RemoteSIPEndPoint, RemoteSIPEndPoint));
                Assert.Equal(RTCSignalingState.have_local_offer, pc.signalingState);

                Assert.Equal(SetDescriptionResultEnum.OK, remote.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = invite.Body }));
                var answer = remote.createAnswer();

                Respond(channel, channelEndPoint, invite, SIPResponseStatusCodesEnum.SessionProgress, answer.sdp);
                Assert.True(await WaitForAsync(() => pc.signalingState == RTCSignalingState.have_remote_pranswer), "The early media wasn't taken as a provisional answer.");
                Assert.Equal(RTCSdpType.pranswer, pc.remoteDescription?.type);

                Respond(channel, channelEndPoint, invite, SIPResponseStatusCodesEnum.Ok, sdpInOk ? answer.sdp : null);

                Assert.True(await WaitAsync(callTask), "Call() did not return.");
                Assert.True(await callTask, "The call was not set up.");
                Assert.Equal(RTCSignalingState.stable, pc.signalingState);
                Assert.Equal(RTCSdpType.answer, pc.currentRemoteDescription?.type);
                Assert.Equal(RTCSdpType.offer, pc.currentLocalDescription?.type);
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

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6222);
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
        /// Verifies that an incoming call whose offer has nothing the media session can use is rejected with 488
        /// Not Acceptable Here and a Warning saying why (RFC 3261 section 13.3.1.3), and Answer() returns false,
        /// as its documentation says, instead of throwing.
        /// </summary>
        [Fact]
        public async Task AnswerOfferWithNothingUsableIsRejected()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6223);
            var mediaSession = new AudioMediaSession();

            try
            {
                var request = await InjectInviteAsync(agent, channel, channelEndPoint, UNKNOWN_MEDIA_SDP);
                var uas = agent.AcceptCall(request);

                Assert.False(await agent.Answer(uas, mediaSession), "The call should not have been answered.");
                Assert.True(mediaSession.IsClosed, "The media session was not closed.");
                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("SIP/2.0 488") && x.Contains("\r\nWarning: 304 ")),
                    "The call was not rejected with 488 and a 304 (media type not available) warning.");
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies the Warning on a 488 to an offer we can't take: the RFC 3261 section 20.43 code for why,
        /// our host and port from the request URI, and the text in quotes.
        /// </summary>
        [Theory]
        [InlineData(SetDescriptionResultEnum.AudioIncompatible, "305 192.168.0.1:5070 \"Incompatible media format: AudioIncompatible\"")]
        [InlineData(SetDescriptionResultEnum.NoMatchingMediaType, "304 192.168.0.1:5070 \"Media type not available: NoMatchingMediaType\"")]
        [InlineData(SetDescriptionResultEnum.DataChannelTransportNotSupported, "302 192.168.0.1:5070 \"Incompatible transport protocol: DataChannelTransportNotSupported\"")]
        [InlineData(SetDescriptionResultEnum.CryptoNegotiationFailed, "306 192.168.0.1:5070 \"Attribute not understood: CryptoNegotiationFailed\"")]
        [InlineData(SetDescriptionResultEnum.MalformedDescription, "307 192.168.0.1:5070 \"Session description parameter not understood: MalformedDescription\"")]
        [InlineData(SetDescriptionResultEnum.Error, "399 192.168.0.1:5070 \"Miscellaneous warning: Error\"")]
        public void OfferWarningSaysWhy(SetDescriptionResultEnum result, string expected)
        {
            var request = new SIPRequest(SIPMethodsEnum.INVITE, SIPURI.ParseSIPURI("sip:user@192.168.0.1:5070"));

            Assert.Equal(expected, SIPUserAgent.GetOfferWarning(request, result));
        }

        /// <summary>
        /// Verifies that an incoming call whose offer has an m= line of a media type this library doesn't know is
        /// answered, and that the answer rejects that line with port zero, so the remote party matches the lines
        /// to its offer. Answer() used to throw on the offer.
        /// </summary>
        [Fact]
        public async Task AnswerOfferWithUnknownMediaTypeRejectsThatLine()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6227);
            var mediaSession = new RTPSession(false, false, false);
            mediaSession.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) }));

            try
            {
                var request = await InjectInviteAsync(agent, channel, channelEndPoint,
                    PCMU_SDP + "m=audio-1 49172 RTP/AVP 0\r\n");
                var uas = agent.AcceptCall(request);

                Assert.True(await agent.Answer(uas, mediaSession), "The call was not answered.");

                var answer = SDP.ParseSDPDescription(uas.ClientTransaction.TransactionFinalResponse.Body);
                Assert.Equal(2, answer.Media.Count);
                Assert.Equal(SDPMediaTypesEnum.audio, answer.Media[0].Media);
                Assert.NotEqual(0, answer.Media[0].Port);
                Assert.Equal(SDPMediaTypesEnum.invalid, answer.Media[1].Media);
                Assert.Equal(0, answer.Media[1].Port);
                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("SIP/2.0 200") && x.Contains("m=audio-1 0 RTP/AVP 0\r\n")),
                    "The 200 OK did not reject the m=audio-1 line.");
            }
            finally
            {
                agent.Close();
                mediaSession.Close("test done");
                transport.Shutdown();
            }
        }

        /// <summary>
        /// Verifies that the media session throwing on an incoming call's offer is passed to the application,
        /// from Answer().
        /// </summary>
        [Fact]
        public async Task AnswerOfferMediaSessionExceptionPassedToApplication()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6224);

            try
            {
                var request = await InjectInviteAsync(agent, channel, channelEndPoint, PCMU_SDP);
                var uas = agent.AcceptCall(request);

                await Assert.ThrowsAsync<ApplicationException>(() => agent.Answer(uas, new ThrowingMediaSession()));
                Assert.Null(agent.Dialogue);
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

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6225);
            var mediaSession = new MockMediaSession();

            try
            {
                var request = await InjectInviteAsync(agent, channel, channelEndPoint, null);
                var uas = agent.AcceptCall(request);

                var answerTask = agent.Answer(uas, mediaSession);
                await InjectAckAsync(channel, channelEndPoint, null);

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
        /// Verifies that the media session throwing on the SDP in the ACK of an incoming call without an offer
        /// is passed to the application, from Answer(), and the call is hung up rather than left as this user
        /// agent's call.
        /// </summary>
        [Fact]
        public async Task AnswerAckMediaSessionExceptionPassedToApplication()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var (agent, channel, channelEndPoint, transport) = CreateAgent(6226);

            try
            {
                var request = await InjectInviteAsync(agent, channel, channelEndPoint, null);
                var uas = agent.AcceptCall(request);

                var answerTask = agent.Answer(uas, new ThrowingMediaSession());
                await InjectAckAsync(channel, channelEndPoint, PCMU_SDP);

                Assert.True(await WaitAsync(answerTask), "Answer() did not return.");
                await Assert.ThrowsAsync<ApplicationException>(() => answerTask);
                Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("BYE ")), "The call was not hung up.");
                Assert.Null(agent.Dialogue);
            }
            finally
            {
                agent.Close();
                transport.Shutdown();
            }
        }

        private static (SIPUserAgent agent, RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, SIPTransport transport) CreateAgent(int port)
        {
            var channelEndPoint = new IPEndPoint(IPAddress.Loopback, port);
            var channel = new RecordingMockSIPChannel(channelEndPoint);
            var transport = new SIPTransport();
            transport.AddSIPChannel(channel);

            return (new SIPUserAgent(transport, null), channel, channelEndPoint, transport);
        }

        /// <summary>
        /// Waits for the INVITE the agent sends and responds to it with the status and SDP. Returns the INVITE.
        /// </summary>
        private static async Task<SIPRequest> RespondToSentInviteAsync(RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, SIPResponseStatusCodesEnum status, string sdp)
        {
            Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("INVITE ")), "The INVITE was not sent.");
            var invite = SIPRequest.ParseSIPRequest(
                SIPMessageBuffer.ParseSIPMessage(channel.AllSentMessages.First(x => x.StartsWith("INVITE ")), RemoteSIPEndPoint, RemoteSIPEndPoint));

            Respond(channel, channelEndPoint, invite, status, sdp);

            return invite;
        }

        private static readonly Dictionary<string, string> s_toTags = new Dictionary<string, string>();

        /// <summary>
        /// Responds to the INVITE with the status and SDP, with the same To tag for every response to it.
        /// </summary>
        private static void Respond(RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, SIPRequest invite, SIPResponseStatusCodesEnum status, string sdp)
        {
            string toTag;
            lock (s_toTags)
            {
                if (!s_toTags.TryGetValue(invite.Header.CallId, out toTag))
                {
                    toTag = CallProperties.CreateNewTag();
                    s_toTags[invite.Header.CallId] = toTag;
                }
            }

            var response = SIPResponse.GetResponse(invite, status, null);
            response.Header.To.ToTag = toTag;
            response.Header.Contact = new List<SIPContactHeader> { new SIPContactHeader(null, SIPURI.ParseSIPURI($"sip:callee@{invite.URI.Host}")) };
            if (sdp != null)
            {
                response.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                response.Header.ContentLength = Encoding.UTF8.GetByteCount(sdp);
                response.Body = sdp;
            }

            channel.FireMessageReceived(new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint), RemoteSIPEndPoint, Encoding.UTF8.GetBytes(response.ToString()));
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

        /// <summary>
        /// Waits for the agent's 200 OK to an INVITE and injects the ACK for it, with the SDP as its body if there
        /// is one.
        /// </summary>
        private static async Task InjectAckAsync(RecordingMockSIPChannel channel, IPEndPoint channelEndPoint, string sdp)
        {
            Assert.True(await WaitForSentAsync(channel, x => x.StartsWith("SIP/2.0 200")), "The call was not answered.");
            var okResponse = SIPResponse.ParseSIPResponse(
                SIPMessageBuffer.ParseSIPMessage(channel.AllSentMessages.First(x => x.StartsWith("SIP/2.0 200")), RemoteSIPEndPoint, RemoteSIPEndPoint));

            var ack = new SIPRequest(SIPMethodsEnum.ACK, okResponse.Header.Contact.Single().ContactURI);
            ack.Header = new SIPHeader(okResponse.Header.From, okResponse.Header.To, okResponse.Header.CSeq, okResponse.Header.CallId);
            ack.Header.CSeqMethod = SIPMethodsEnum.ACK;
            ack.Header.Vias.PushViaHeader(new SIPViaHeader(channelEndPoint, CallProperties.CreateBranchId()));
            ack.Header.MaxForwards = 70;

            if (sdp != null)
            {
                ack.Header.ContentType = SDP.SDP_MIME_CONTENTTYPE;
                ack.Body = sdp;
            }

            channel.FireMessageReceived(new SIPEndPoint(SIPProtocolsEnum.udp, channelEndPoint), RemoteSIPEndPoint, Encoding.UTF8.GetBytes(ack.ToString()));
        }

        private static async Task<bool> WaitAsync(Task task, int timeoutMilliseconds = WAIT_TIMEOUT_MILLISECONDS)
            => await Task.WhenAny(task, Task.Delay(timeoutMilliseconds)) == task;

        private static async Task<bool> WaitForAsync(Func<bool> condition)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(WAIT_TIMEOUT_MILLISECONDS);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    return false;
                }
                await Task.Delay(20);
            }
            return true;
        }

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
