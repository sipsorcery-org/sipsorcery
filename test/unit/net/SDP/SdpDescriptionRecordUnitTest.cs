//-----------------------------------------------------------------------------
// Filename: SdpDescriptionRecordUnitTest.cs
//
// Description: Unit tests for RTPSession.OnDescriptionSet: one record for each
// description set, raised last, with the negotiator's decision per m-line, and
// what the SDP golden transcripts don't reach: the mapping of every negotiation
// field, provisional answers, rollbacks, handlers that throw (to the caller) or
// set a description of their own, and SDES choices without their keys.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 21 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Golden;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

// The record is marked for evaluation (SIPSORCERY002); these are its tests.
#pragma warning disable SIPSORCERY002

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class SdpDescriptionRecordUnitTest
    {
        private const string CRYPTO_80 = "a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz|2^20|1:32";

        private const string SIP_AUDIO_OFFER =
@"v=0
o=- 5000 1 IN IP4 192.0.2.10
s=-
c=IN IP4 192.0.2.10
t=0 0
m=audio 20000 RTP/AVP 0 101
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=sendonly";

        private const string SIP_VIDEO_OFFER =
@"v=0
o=- 5000 2 IN IP4 192.0.2.10
s=-
c=IN IP4 192.0.2.10
t=0 0
m=video 20002 RTP/AVP 96
a=rtpmap:96 VP8/90000
a=sendrecv";

        private static readonly VideoFormat VP8 = new VideoFormat(VideoCodecsEnum.VP8, 96);

        private readonly Microsoft.Extensions.Logging.ILogger logger = null;

        public SdpDescriptionRecordUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// An offer and answer between two peer connections raise one record for each description set, in
        /// order: the offerer's local offer and remote answer, the answerer's remote offer and local answer. A
        /// remote description's record has each audio and video m-line's decision; a local one's has none.
        /// </summary>
        [Fact]
        public async Task OneRecordForEachDescriptionSet()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection();
            var answerer = CreatePeerConnection();
            await offerer.createDataChannel("chat");
            var offererRecords = Records(offerer);
            var answererRecords = Records(answerer);

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));

            Assert.Collection(offererRecords,
                record =>
                {
                    AssertRecord(record, 1, true, RTCSdpType.offer, offer.sdp);
                    Assert.Empty(record.Media);
                    Assert.Equal(RTCSignalingState.stable, record.Before.PeerConnection.SignalingState);
                    Assert.Equal(RTCSignalingState.have_local_offer, record.After.PeerConnection.SignalingState);
                },
                record =>
                {
                    AssertRecord(record, 2, false, RTCSdpType.answer, answer.sdp);
                    Assert.Collection(record.Media,
                        audio => AssertAccepted(audio, 0, SDPMediaTypesEnum.audio, "0"),
                        video => AssertAccepted(video, 1, SDPMediaTypesEnum.video, "1"));
                    Assert.Equal(RTCSignalingState.stable, record.After.PeerConnection.SignalingState);
                });

            Assert.Collection(answererRecords,
                record =>
                {
                    AssertRecord(record, 1, false, RTCSdpType.offer, offer.sdp);
                    Assert.Collection(record.Media,
                        audio => AssertAccepted(audio, 0, SDPMediaTypesEnum.audio, "0"),
                        video => AssertAccepted(video, 1, SDPMediaTypesEnum.video, "1"));
                    Assert.Null(record.Before.RemoteDescriptionVersion);
                    Assert.NotNull(record.After.RemoteDescriptionVersion);
                    Assert.Equal(RTCSignalingState.have_remote_offer, record.After.PeerConnection.SignalingState);
                },
                record =>
                {
                    AssertRecord(record, 2, true, RTCSdpType.answer, answer.sdp);
                    Assert.Empty(record.Media);
                    Assert.Equal(RTCSignalingState.stable, record.After.PeerConnection.SignalingState);
                });

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// A peer connection raises the record after everything else setting a remote offer raises: the
        /// remote description event, the change of signalling state and the track events (W3C WebRTC section
        /// 4.4.1.4).
        /// </summary>
        [Fact]
        public async Task TheRecordComesLast()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection();
            var answerer = CreatePeerConnection();
            var events = new List<string>();
            answerer.OnRemoteDescriptionChanged += _ => events.Add("remote description");
            answerer.onsignalingstatechange += () => events.Add($"signalling {answerer.signalingState}");
            answerer.ontrack += e => events.Add($"track {e.track.Kind}");
            answerer.OnDescriptionSet += record => events.Add($"record {record.Type}");

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

            Assert.Equal(new[] { "remote description", "signalling have_remote_offer", "track audio", "track video", "record offer" }, events);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// A description that fails raises a record too, with the reason and no decisions, and the session as
        /// it was.
        /// </summary>
        [Fact]
        public void AFailureHasItsReason()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection();
            var pc = CreatePeerConnection();
            var records = Records(pc);

            var answer = new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = offerer.createOffer().sdp };
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, pc.setRemoteDescription(answer));

            var record = Assert.Single(records);
            AssertRecord(record, 1, false, RTCSdpType.answer, answer.sdp, SetDescriptionResultEnum.WrongSignalingState);
            Assert.Equal("A remote answer can't be set in signalling state stable.", record.FailureReason);
            Assert.Empty(record.Media);
            Assert.Equal(SdpTranscript.Snapshot(record.Before), SdpTranscript.Snapshot(record.After));

            offerer.close();
            pc.close();
        }

        /// <summary>
        /// A plain RTP session records a remote offer with its decision, our answer, and the failures, with the
        /// negotiator's reason for one it can't take.
        /// </summary>
        [Fact]
        public void SipSessionRecords()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var session = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build();
            var records = Records(session);

            var offer = SDP.ParseSDPDescription(SIP_AUDIO_OFFER);
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, offer));
            var answer = session.CreateAnswer(null);
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.answer, answer));
            Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, session.SetLocalDescription(SdpType.answer, answer));
            Assert.Equal(SetDescriptionResultEnum.NoMatchingMediaType, session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(SIP_VIDEO_OFFER)));

            Assert.Collection(records,
                record =>
                {
                    AssertRecord(record, 1, false, RTCSdpType.offer, SIP_AUDIO_OFFER);
                    Assert.Null(record.Before.PeerConnection);

                    var audio = Assert.Single(record.Media);
                    Assert.Equal(0, audio.MLineIndex);
                    Assert.Equal(SDPMediaTypesEnum.audio, audio.Kind);
                    Assert.Equal(SdpMediaOutcome.Accepted, audio.Outcome);
                    Assert.Null(audio.Mid);
                    Assert.Equal(MediaStreamStatusEnum.RecvOnly, audio.LocalStatus);
                    Assert.Equal(MediaStreamStatusEnum.SendOnly, audio.RemoteStatus);
                    Assert.Equal(new[] { 0, 101 }, audio.LocalFormats.Select(x => x.PayloadType));
                    Assert.All(audio.LocalFormats, x => Assert.True(x.IsInRemote));
                    Assert.Equal("0-16", audio.LocalFormats[1].RemoteFmtp);
                    Assert.Equal(new[] { 0, 101 }, audio.RemotePayloadTypes);
                    Assert.Equal(101, audio.TelephoneEventPayloadType);
                    Assert.Equal("192.0.2.10:20000", audio.Destination);
                    Assert.Equal("192.0.2.10:20001", audio.ControlDestination);
                    Assert.Null(audio.Crypto);
                    Assert.Null(audio.Fec);
                    Assert.False(audio.ClosesRtcp);
                },
                record =>
                {
                    AssertRecord(record, 2, true, RTCSdpType.answer, answer.ToString());
                    Assert.Empty(record.Media);
                },
                record =>
                {
                    AssertRecord(record, 3, true, RTCSdpType.answer, answer.ToString(), SetDescriptionResultEnum.LocalDescriptionModified);
                    Assert.Equal("The answer isn't the one last created by CreateAnswer.", record.FailureReason);
                },
                record =>
                {
                    AssertRecord(record, 4, false, RTCSdpType.offer, SIP_VIDEO_OFFER, SetDescriptionResultEnum.NoMatchingMediaType);
                    Assert.Equal("The description's only m-line is video, and we have no video track.", record.FailureReason);
                    Assert.Empty(record.Media);
                });
        }

        /// <summary>
        /// Best-effort SDES's choice is recorded, the suite with it, but not the keys.
        /// </summary>
        [Fact]
        public void SdesChoiceWithoutTheKeys()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var session = new RtpSessionBuilder().WithSdpCryptoBestEffort().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build();
            var records = Records(session);
            session.CreateAndSetOffer(IPAddress.Loopback);

            var answer = SDP.ParseSDPDescription(
@"v=0
o=- 5000 1 IN IP4 192.0.2.10
s=-
c=IN IP4 192.0.2.10
t=0 0
m=audio 20030 RTP/SAVP 0
a=rtpmap:0 PCMU/8000
" + CRYPTO_80 + @"
a=sendrecv");
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.answer, answer));

            var crypto = records.Last().Media.Single().Crypto;
            Assert.Equal(SdpCryptoOutcome.Srtp, crypto.Outcome);
            Assert.True(crypto.UsesSecureProfile);
            Assert.True(crypto.TakesRemoteKeys);
            Assert.True(crypto.KeysComplete);
            Assert.Equal("AES_CM_128_HMAC_SHA1_80", crypto.CryptoSuite);
            Assert.Equal(MediaStreamSecurity.Srtp, records.Last().After.Streams.Single().Security);
        }

        /// <summary>
        /// A SIP provisional answer on a peer connection is recorded as one, the final response confirming it
        /// as the answer, and a failed re-INVITE's rollback of our offer as a local rollback with no SDP. Our
        /// own rollback and a remote one with no offer outstanding are recorded too.
        /// </summary>
        [Fact]
        public async Task ProvisionalAnswersAndRollbacks()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection();
            var answerer = CreatePeerConnection();
            var records = Records(offerer);

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = SDP.ParseSDPDescription(answerer.createAnswer().sdp);

            Assert.Equal(SetDescriptionResultEnum.OK, offerer.SetRemoteProvisionalAnswer(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.ConfirmProvisionalAnswer());

            await offerer.setLocalDescription(offerer.createOffer());
            offerer.RollbackLocalOffer();

            await offerer.setLocalDescription(offerer.createOffer());
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));
            Assert.Equal(SetDescriptionResultEnum.WrongSignalingState, offerer.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.rollback }));

            Assert.Equal(new[]
                {
                    "1 local offer OK",
                    "2 remote pranswer OK",
                    "3 remote answer OK",
                    "4 local offer OK",
                    "5 local rollback OK",
                    "6 local offer OK",
                    "7 local rollback OK",
                    "8 remote rollback WrongSignalingState",
                },
                records.Select(x => $"{x.Sequence} {(x.IsLocal ? "local" : "remote")} {x.Type} {x.Result}"));

            Assert.Equal(RTCSignalingState.have_remote_pranswer, records[1].After.PeerConnection.SignalingState);
            Assert.Equal(2, records[1].Media.Count);
            Assert.Equal(RTCSignalingState.stable, records[2].After.PeerConnection.SignalingState);
            Assert.All(records.Where(x => x.Type == RTCSdpType.rollback), x => Assert.Null(x.Sdp));
            Assert.Equal("A rollback can't be done in signalling state stable.", records[7].FailureReason);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// A handler's exception goes to the application: it's thrown from the call that set the description,
        /// which is set by then.
        /// </summary>
        [Fact]
        public async Task AHandlerThatThrowsReachesTheCaller()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection();
            var answerer = CreatePeerConnection();
            answerer.OnDescriptionSet += _ => throw new InvalidOperationException("A handler that throws.");

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);

            var excp = Assert.Throws<InvalidOperationException>(() => answerer.setRemoteDescription(offer));
            Assert.Equal("A handler that throws.", excp.Message);
            Assert.Equal(RTCSignalingState.have_remote_offer, answerer.signalingState);
            Assert.NotNull(answerer.remoteDescription);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Every description set is counted, recorded or not, so a handler added later sees the number go on.
        /// </summary>
        [Fact]
        public async Task SetsWithNoHandlerAreCounted()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection();
            var answerer = CreatePeerConnection();

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

            var records = Records(offerer);
            var answer = answerer.createAnswer();
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));

            Assert.Equal(2, Assert.Single(records).Sequence);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// A description set by a handler of an event raised while another is being set has its own record,
        /// raised first, as its call ends first, with the higher number.
        /// </summary>
        [Fact]
        public void ADescriptionSetByAHandlerHasItsOwnRecord()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using var session = new RtpSessionBuilder().WithBindAddress(IPAddress.Loopback).WithAudioTrack().Build();
            var records = Records(session);
            session.OnRemoteDescriptionChanged += _ =>
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.answer, session.CreateAnswer(null)));

            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(SIP_AUDIO_OFFER)));

            Assert.Equal(new[] { "2 local answer", "1 remote offer" },
                records.Select(x => $"{x.Sequence} {(x.IsLocal ? "local" : "remote")} {x.Type}"));
            Assert.Empty(records[0].Media);
            Assert.Single(records[1].Media);
        }

        /// <summary>
        /// Each property of the negotiator's decision for an m-line, and of its SDES choice, is copied into the
        /// public record or named here with why it isn't, so one added to the negotiator and not the record
        /// fails this test.
        /// </summary>
        [Fact]
        public void EveryNegotiationFieldIsCopiedOrNamed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var media = new Dictionary<string, string>
            {
                [nameof(SdpMediaNegotiation.RemoteIndex)] = nameof(SdpMediaDecision.MLineIndex),
                [nameof(SdpMediaNegotiation.Kind)] = nameof(SdpMediaDecision.Kind),
                [nameof(SdpMediaNegotiation.StreamIndex)] = nameof(SdpMediaDecision.StreamIndex),
                [nameof(SdpMediaNegotiation.Stream)] = nameof(SdpMediaDecision.IsNewStream),
                [nameof(SdpMediaNegotiation.Declined)] = nameof(SdpMediaDecision.Outcome),
                [nameof(SdpMediaNegotiation.Rejected)] = nameof(SdpMediaDecision.Outcome),
                [nameof(SdpMediaNegotiation.RejectReason)] = nameof(SdpMediaDecision.RejectReason),
                [nameof(SdpMediaNegotiation.CreatesLocalTrack)] = nameof(SdpMediaDecision.CreatesPlaceholderTrack),
                [nameof(SdpMediaNegotiation.MediaID)] = nameof(SdpMediaDecision.Mid),
                [nameof(SdpMediaNegotiation.RemoteStatus)] = nameof(SdpMediaDecision.RemoteStatus),
                [nameof(SdpMediaNegotiation.LocalStatus)] = nameof(SdpMediaDecision.LocalStatus),
                [nameof(SdpMediaNegotiation.LocalStatusBeforeAnswer)] = nameof(SdpMediaDecision.LocalStatusBeforeAnswer),
                [nameof(SdpMediaNegotiation.RemoteFormats)] = nameof(SdpMediaDecision.RemotePayloadTypes),
                [nameof(SdpMediaNegotiation.LocalFormats)] = nameof(SdpMediaDecision.LocalFormats),
                [nameof(SdpMediaNegotiation.NegotiatedRtpEventPayloadID)] = nameof(SdpMediaDecision.TelephoneEventPayloadType),
                [nameof(SdpMediaNegotiation.OfferedRtpEventPayloadID)] = nameof(SdpMediaDecision.OfferedTelephoneEventPayloadType),
                [nameof(SdpMediaNegotiation.DestinationEndPoint)] = nameof(SdpMediaDecision.Destination),
                [nameof(SdpMediaNegotiation.ControlDestinationEndPoint)] = nameof(SdpMediaDecision.ControlDestination),
                [nameof(SdpMediaNegotiation.Fec)] = nameof(SdpMediaDecision.Fec),
                [nameof(SdpMediaNegotiation.Crypto)] = nameof(SdpMediaDecision.Crypto),
                [nameof(SdpMediaNegotiation.IsRtcpMuxAgreed)] = nameof(SdpMediaDecision.IsRtcpMuxAgreed),
                [nameof(SdpMediaNegotiation.CloseRtcp)] = nameof(SdpMediaDecision.ClosesRtcp),
                // Kept for an answer created after the codec preferences change: the snapshot has the preferences.
                [nameof(SdpMediaNegotiation.OfferAgreement)] = null,
            };

            var crypto = new Dictionary<string, string>
            {
                [nameof(SdpCryptoChoice.Mode)] = nameof(SdpCryptoDecision.Outcome),
                [nameof(SdpCryptoChoice.UsesSecureProfile)] = nameof(SdpCryptoDecision.UsesSecureProfile),
                [nameof(SdpCryptoChoice.TakesRemoteKeys)] = nameof(SdpCryptoDecision.TakesRemoteKeys),
                [nameof(SdpCryptoChoice.NegotiationComplete)] = nameof(SdpCryptoDecision.KeysComplete),
                [nameof(SdpCryptoChoice.Local)] = nameof(SdpCryptoDecision.CryptoSuite),
                // The keys: never copied.
                [nameof(SdpCryptoChoice.Remote)] = null,
                [nameof(SdpCryptoChoice.Context)] = null,
            };

            void AssertNamed(Type from, Type to, Dictionary<string, string> map)
            {
                var properties = from.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(x => x.Name).OrderBy(x => x).ToArray();
                Assert.Equal(map.Keys.OrderBy(x => x), properties);

                var targets = to.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(x => x.Name).ToHashSet();
                Assert.All(map.Values.Where(x => x != null), x => Assert.Contains(x, targets));
            }

            AssertNamed(typeof(SdpMediaNegotiation), typeof(SdpMediaDecision), media);
            AssertNamed(typeof(SdpCryptoChoice), typeof(SdpCryptoDecision), crypto);
        }

        /// <summary>
        /// Each field of the negotiator's decision reaches the record, for an accepted, a declined and a rejected
        /// m-line.
        /// </summary>
        [Fact]
        public void TheDecisionCopiesTheNegotiation()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var vp8 = new SDPAudioVideoMediaFormat(VP8);
            var theirVp8 = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8/90000", "max-fr=30");
            var rtx = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 97, "rtx/90000", "apt=96");

            var negotiation = new SdpMediaNegotiation
            {
                RemoteIndex = 3,
                Kind = SDPMediaTypesEnum.video,
                StreamIndex = 1,
                CreatesLocalTrack = true,
                MediaID = "v1",
                RemoteStatus = MediaStreamStatusEnum.SendOnly,
                LocalStatus = MediaStreamStatusEnum.RecvOnly,
                LocalStatusBeforeAnswer = MediaStreamStatusEnum.SendRecv,
                RemoteFormats = new List<SDPAudioVideoMediaFormat> { rtx, theirVp8 },
                LocalFormats = new List<SDPAudioVideoMediaFormat> { vp8, rtx },
                NegotiatedRtpEventPayloadID = 0,
                OfferedRtpEventPayloadID = 101,
                DestinationEndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 5000),
                ControlDestinationEndPoint = new IPEndPoint(IPAddress.Parse("192.0.2.1"), 5001),
                Fec = new SdpFecChoice { RedPayloadType = 116, UlpfecPayloadType = 117, MediaPayloadType = 96 },
                Crypto = new SdpCryptoChoice
                {
                    Mode = SdpCryptoMode.PlainRtp,
                    TakesRemoteKeys = true,
                    NegotiationComplete = false,
                    Remote = new SDPSecurityDescription(1, SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32),
                },
                CloseRtcp = true,
                IsRtcpMuxAgreed = true,
            };

            var accepted = SdpDescriptionRecording.BuildDecision(negotiation);

            Assert.Equal(3, accepted.MLineIndex);
            Assert.Equal(SDPMediaTypesEnum.video, accepted.Kind);
            Assert.Equal(1, accepted.StreamIndex);
            Assert.Equal("v1", accepted.Mid);
            Assert.Equal(SdpMediaOutcome.Accepted, accepted.Outcome);
            Assert.Null(accepted.RejectReason);
            Assert.True(accepted.IsNewStream);
            Assert.True(accepted.CreatesPlaceholderTrack);
            Assert.Equal(MediaStreamStatusEnum.RecvOnly, accepted.LocalStatus);
            Assert.Equal(MediaStreamStatusEnum.SendOnly, accepted.RemoteStatus);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, accepted.LocalStatusBeforeAnswer);
            Assert.Equal(new[] { 96, 97 }, accepted.LocalFormats.Select(x => x.PayloadType));
            Assert.Equal("max-fr=30", accepted.LocalFormats[0].RemoteFmtp);
            Assert.Equal("apt=96", accepted.LocalFormats[1].Fmtp);
            Assert.Equal(new[] { 97, 96 }, accepted.RemotePayloadTypes);
            Assert.Equal(0, accepted.TelephoneEventPayloadType);
            Assert.Equal(101, accepted.OfferedTelephoneEventPayloadType);
            Assert.Equal("192.0.2.1:5000", accepted.Destination);
            Assert.Equal("192.0.2.1:5001", accepted.ControlDestination);
            Assert.Equal((116, 117, 96), (accepted.Fec.RedPayloadType, accepted.Fec.UlpfecPayloadType, accepted.Fec.MediaPayloadType));
            Assert.Equal(SdpCryptoOutcome.PlainRtp, accepted.Crypto.Outcome);
            Assert.False(accepted.Crypto.UsesSecureProfile);
            Assert.True(accepted.Crypto.TakesRemoteKeys);
            Assert.False(accepted.Crypto.KeysComplete);
            Assert.Equal("AES_CM_128_HMAC_SHA1_32", accepted.Crypto.CryptoSuite);
            Assert.True(accepted.ClosesRtcp);
            Assert.True(accepted.IsRtcpMuxAgreed);

            negotiation.Declined = true;
            negotiation.Crypto = new SdpCryptoChoice();
            var declined = SdpDescriptionRecording.BuildDecision(negotiation);
            Assert.Equal(SdpMediaOutcome.Declined, declined.Outcome);
            Assert.Null(declined.RejectReason);
            Assert.Null(declined.Crypto);

            negotiation.Declined = false;
            negotiation.Rejected = true;
            negotiation.RejectReason = SetDescriptionResultEnum.VideoIncompatible;
            negotiation.LocalFormats = null;
            negotiation.Stream = SdpStreamSnapshot.TakeSnapshot(new VideoStream(new RtpSessionConfig(), 0));
            var rejected = SdpDescriptionRecording.BuildDecision(negotiation);
            Assert.Equal(SdpMediaOutcome.Rejected, rejected.Outcome);
            Assert.Equal(SetDescriptionResultEnum.VideoIncompatible, rejected.RejectReason);
            Assert.Null(rejected.LocalFormats);
            Assert.False(rejected.IsNewStream);
        }

#if NET
        /// <summary>
        /// System.Text.Json writes a record as it is, without settings.
        /// </summary>
        [Fact]
        public async Task SerialisesToJson()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var offerer = CreatePeerConnection();
            var answerer = CreatePeerConnection();
            var records = Records(answerer);

            var offer = offerer.createOffer();
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

            var json = System.Text.Json.JsonSerializer.Serialize(records.Single());
            Assert.Contains("\"Media\":[", json);
            Assert.Contains("\"Mid\":\"1\"", json);
            Assert.Contains("\"After\":{", json);

            offerer.close();
            answerer.close();
        }
#endif

        /// <summary>
        /// A SIP call parses their SDP before it sets it. The record has the text they sent, attributes and all, and
        /// not what we make of it; unless the application changed it since, when that's what was set.
        /// </summary>
        [Fact]
        public void AParsedRemoteDescriptionIsRecordedAsItWasReceived()
        {
            const string offer = "v=0\no=- 1 1 IN IP4 127.0.0.1\ns=-\nc=IN IP4 127.0.0.1\nt=0 0\n" +
                "m=audio 5000 RTP/AVP 0 101\na=ptime:20\na=x-theirs:1\nm=video 0 RTP/AVP 96 100\n";

            using var session = new RTPSession(new RtpSessionConfig { BindAddress = IPAddress.Loopback });
            session.addTrack(new MediaStreamTrack(SDPWellKnownMediaFormatsEnum.PCMU));
            var records = Records(session);

            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(offer)));
            Assert.Equal(offer, records.Single().Sdp);

            var changed = SDP.ParseSDPDescription(offer);
            changed.Media[0].Port = 5002;
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, changed));
            Assert.Contains("m=audio 5002 RTP/AVP 0", records.Last().Sdp);
        }

        private static List<SdpDescriptionRecord> Records(RTPSession session)
        {
            var records = new List<SdpDescriptionRecord>();
            session.OnDescriptionSet += records.Add;
            return records;
        }

        private static void AssertRecord(SdpDescriptionRecord record, long sequence, bool isLocal, RTCSdpType type, string sdp,
            SetDescriptionResultEnum result = SetDescriptionResultEnum.OK)
        {
            Assert.Equal(sequence, record.Sequence);
            Assert.Equal(isLocal, record.IsLocal);
            Assert.Equal(type, record.Type);
            Assert.Equal(sdp, record.Sdp);
            Assert.Equal(result, record.Result);
            Assert.True(record.At > DateTime.UtcNow.AddMinutes(-1) && record.At <= DateTime.UtcNow);
            Assert.NotNull(record.Before);
            Assert.NotNull(record.After);
            Assert.Empty(record.Omitted);

            if (result == SetDescriptionResultEnum.OK)
            {
                Assert.Null(record.FailureReason);
            }
        }

        /// <summary>
        /// An m-line between two peer connections with the same tracks: taken by the stream there already was,
        /// sending both ways, with ICE setting the destination.
        /// </summary>
        private static void AssertAccepted(SdpMediaDecision decision, int index, SDPMediaTypesEnum kind, string mid)
        {
            Assert.Equal(index, decision.MLineIndex);
            Assert.Equal(kind, decision.Kind);
            Assert.Equal(0, decision.StreamIndex);
            Assert.Equal(mid, decision.Mid);
            Assert.Equal(SdpMediaOutcome.Accepted, decision.Outcome);
            Assert.False(decision.IsNewStream);
            Assert.False(decision.CreatesPlaceholderTrack);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, decision.LocalStatus);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, decision.RemoteStatus);
            Assert.NotEmpty(decision.LocalFormats);
            Assert.Null(decision.Crypto);
            Assert.False(decision.ClosesRtcp);
        }

        private static RTCPeerConnection CreatePeerConnection()
        {
            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(new List<AudioFormat>
            {
                new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA),
            }));
            pc.addTrack(new MediaStreamTrack(new List<VideoFormat> { VP8 }));
            return pc;
        }
    }
}
