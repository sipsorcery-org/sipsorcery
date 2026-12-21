//-----------------------------------------------------------------------------
// Filename: RTPSessionSdpGoldenUnitTest.cs
//
// Description: Golden tests for SDP negotiation in RTPSession, the SIP side:
// each SDP of the corpus as an offer, and the sequences of a call (re-offers,
// hold and resume, our offer and their answer, a declined stream offered again,
// a re-offer that fails). Each pins what happens today, in Expected/, for step
// 1 of docs/sdp-negotiation-refactor.md. Results that break a standard are
// marked in the transcripts with their number from section 1.6 of the plan.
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
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.Net.UnitTests.Golden
{
    [Trait("Category", "unit")]
    public class RTPSessionSdpGoldenUnitTest
    {
        private readonly ILogger logger;

        public RTPSessionSdpGoldenUnitTest(ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The sessions the corpus is offered to.
        /// </summary>
        public enum SipSession
        {
            /// <summary>Audio (PCMU, PCMA, G722) and video (VP8 96, H264 100).</summary>
            AudioVideo,
            /// <summary>Audio, video and text (t140 98, red 99).</summary>
            AudioVideoText,
            /// <summary>Audio only, with SDES crypto required.</summary>
            AudioSdes,
            /// <summary>Audio only.</summary>
            AudioOnly,
            /// <summary>Audio only, with SDES crypto if the far end takes it up.</summary>
            AudioSdesBestEffort,
            /// <summary>Audio only: Opus 111 with a wideband fmtp of its own (<see cref="SdpCorpus.WidebandOpusFmtp"/>), and PCMU.</summary>
            AudioOpus,
            /// <summary>Audio, and video with H264 100 and no fmtp at all, as <c>new VideoFormat(VideoCodecsEnum.H264, 100)</c> makes.</summary>
            AudioBareH264,
        }

        internal static RTPSession CreateSession(SipSession kind)
        {
            var builder = new RtpSessionBuilder();

            if (kind == SipSession.AudioSdes)
            {
                builder.WithSdpCryptoNegotiation();
            }
            else if (kind == SipSession.AudioSdesBestEffort)
            {
                builder.WithSdpCryptoBestEffort();
            }

            builder.WithTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false, kind == SipSession.AudioOpus
                ? new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 111, "OPUS/48000/2", SdpCorpus.WidebandOpusFmtp),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                }
                : new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.G722),
                }));

            if (kind == SipSession.AudioVideo || kind == SipSession.AudioVideoText)
            {
                builder.WithTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264/90000", "packetization-mode=1;profile-level-id=42e01f"),
                }));
            }

            if (kind == SipSession.AudioBareH264)
            {
                builder.WithTrack(new MediaStreamTrack(new List<VideoFormat> { new VideoFormat(VideoCodecsEnum.H264, 100) }));
            }

            if (kind == SipSession.AudioVideoText)
            {
                builder.WithTrack(new MediaStreamTrack(SDPMediaTypesEnum.text, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 99, "red/1000", "98/98/98"),
                }));
            }

            return builder.Build();
        }

        /// <summary>
        /// The corpus offered to a SIP session: name, SDP, the session it's offered to.
        /// </summary>
        public static IEnumerable<object[]> Offers()
        {
            yield return new object[] { "AsteriskOffer", SdpCorpus.AsteriskOffer, SipSession.AudioVideo };
            yield return new object[] { "FreeSwitchOffer", SdpCorpus.FreeSwitchOffer, SipSession.AudioVideo };
            yield return new object[] { "PjsipSavpOffer", SdpCorpus.PjsipSavpOffer, SipSession.AudioSdes };
            yield return new object[] { "PjsipSavpOfferToPlainSession", SdpCorpus.PjsipSavpOffer, SipSession.AudioVideo };
            yield return new object[] { "PjsipOptionalSrtpOffer", SdpCorpus.PjsipOptionalSrtpOffer, SipSession.AudioSdesBestEffort };
            yield return new object[] { "PjsipOptionalSrtpOfferToPlainSession", SdpCorpus.PjsipOptionalSrtpOffer, SipSession.AudioVideo };
            yield return new object[] { "LinphoneTextOffer", SdpCorpus.LinphoneTextOffer, SipSession.AudioVideoText };
            yield return new object[] { "LinphoneTextOfferToSessionWithoutText", SdpCorpus.LinphoneTextOffer, SipSession.AudioVideo };
            yield return new object[] { "T38Offer", SdpCorpus.T38ReOffer, SipSession.AudioVideo };
            yield return new object[] { "TwoAudioLinesOffer", SdpCorpus.TwoAudioLinesOffer, SipSession.AudioVideo };
            yield return new object[] { "AudioOfferNoCommonCodec", SdpCorpus.AudioOfferNoCommonCodec, SipSession.AudioVideo };
            yield return new object[] { "AudioOnlyOfferPcmu", SdpFixtures.AudioOnlyOfferPcmu, SipSession.AudioVideo };
            yield return new object[] { "AudioOfferPcmuWithDtmf", SdpFixtures.AudioOfferPcmuWithDtmf, SipSession.AudioVideo };
            yield return new object[] { "VideoOnlyOfferVp8", SdpFixtures.VideoOnlyOfferVp8, SipSession.AudioVideo };
            yield return new object[] { "AudioVideoOfferAudioFirst", SdpFixtures.AudioVideoOfferAudioFirst, SipSession.AudioVideo };
            yield return new object[] { "AudioVideoOfferVideoFirst", SdpFixtures.AudioVideoOfferVideoFirst, SipSession.AudioVideo };
            yield return new object[] { "AudioOfferSendOnly", SdpFixtures.AudioOfferSendOnly, SipSession.AudioVideo };
            yield return new object[] { "AudioOfferRecvOnly", SdpFixtures.AudioOfferRecvOnly, SipSession.AudioVideo };
            yield return new object[] { "AudioOfferInactive", SdpFixtures.AudioOfferInactive, SipSession.AudioVideo };
            yield return new object[] { "AudioOfferHoldNullConnectionAddress", SdpFixtures.AudioOfferHoldNullConnectionAddress, SipSession.AudioVideo };
            yield return new object[] { "AudioOfferWithSdesCrypto", SdpFixtures.AudioOfferWithSdesCrypto, SipSession.AudioSdes };
            yield return new object[] { "ReInviteRejectsVideoPortZero", SdpFixtures.ReInviteRejectsVideoPortZero, SipSession.AudioVideo };
            yield return new object[] { "NotSdp", "this is not an SDP", SipSession.AudioVideo };
            yield return new object[] { "SoftphoneOpusOffer", SdpCorpus.SoftphoneOpusOffer, SipSession.AudioOpus };
            yield return new object[] { "FreeSwitchOfferToOpusSession", SdpCorpus.FreeSwitchOffer, SipSession.AudioOpus };
            yield return new object[] { "LinphoneTextOfferToOpusSession", SdpCorpus.LinphoneTextOffer, SipSession.AudioOpus };
            yield return new object[] { "SipPhoneH264Offer", SdpCorpus.SipPhoneH264Offer, SipSession.AudioVideo };
            yield return new object[] { "SipPhoneH264SingleNalOffer", SdpCorpus.SipPhoneH264SingleNalOffer, SipSession.AudioVideo };
            yield return new object[] { "SipPhoneH264SingleNalOfferToAudioSession", SdpCorpus.SipPhoneH264SingleNalOffer, SipSession.AudioOnly };
            yield return new object[] { "SipPhoneH264OfferToBareH264Session", SdpCorpus.SipPhoneH264Offer, SipSession.AudioBareH264 };
        }

        /// <summary>
        /// Each SDP of the corpus as the first offer of a call, and our answer.
        /// </summary>
        [Theory]
        [MemberData(nameof(Offers))]
        public void Offer(string name, string offer, SipSession kind)
        {
            logger.LogDebug("--> {MethodName} {Name}", TestHelper.GetCurrentMethodName(), name);

            using (var golden = new SdpGoldenSession(name, CreateSession(kind)))
            {
                if (golden.Remote("their offer", SdpType.offer, offer) == SetDescriptionResultEnum.OK)
                {
                    golden.Answer();
                }

                golden.Verify("Sip." + name);
            }
        }

        /// <summary>
        /// The same offer twice, to two sessions and to one, gives the same answer.
        /// </summary>
        [Theory]
        [MemberData(nameof(Offers))]
        public void SameOfferSameAnswer(string name, string offer, SipSession kind)
        {
            logger.LogDebug("--> {MethodName} {Name}", TestHelper.GetCurrentMethodName(), name);

            string AnswerOnce(RTPSession session)
            {
                var result = session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(offer));
                return result == SetDescriptionResultEnum.OK ? SdpTranscript.NormaliseSdp(session.CreateAnswer(null).ToString()) : result.ToString();
            }

            using (var first = CreateSession(kind))
            using (var second = CreateSession(kind))
            {
                var answer = AnswerOnce(first);

                Assert.Equal(answer, AnswerOnce(second));
                Assert.Equal(answer, AnswerOnce(first));
            }
        }

        /// <summary>
        /// Offer, re-offer, re-offer: Asterisk's call put on hold and taken off it.
        /// </summary>
        [Fact]
        public void AsteriskHoldAndResume()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Asterisk call put on hold and resumed", CreateSession(SipSession.AudioVideo)))
            {
                golden.Remote("their offer", SdpType.offer, SdpCorpus.AsteriskOffer);
                golden.Answer();
                golden.Remote("their re-offer: hold (sendonly)", SdpType.offer, SdpCorpus.AsteriskHoldOffer);
                golden.Answer();
                golden.Remote("their re-offer: resume (sendrecv)", SdpType.offer, SdpCorpus.AsteriskResumeOffer);
                golden.Answer();

                golden.Verify("Sip.Sequence.AsteriskHoldAndResume");
            }
        }

        /// <summary>
        /// FreeSWITCH re-offers with telephone-event on another payload type number.
        /// </summary>
        [Fact]
        public void FreeSwitchTelephoneEventMoves()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("FreeSWITCH re-offer moving telephone-event", CreateSession(SipSession.AudioVideo)))
            {
                golden.Remote("their offer", SdpType.offer, SdpCorpus.FreeSwitchOffer);
                golden.Answer();
                golden.Remote("their re-offer: telephone-event on 96", SdpType.offer, SdpCorpus.FreeSwitchReofferEventMoved);
                golden.Answer();
                golden.Remote("their offer again", SdpType.offer, SdpText.WithVersion(SdpCorpus.FreeSwitchOffer, 1733800003));
                golden.Answer();

                golden.Verify("Sip.Sequence.FreeSwitchTelephoneEventMoves");
            }
        }

        /// <summary>
        /// A re-offer we can't accept, then one we can: the first must leave the call as it was (S1).
        /// </summary>
        [Fact]
        public void FailedReofferThenResume()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("A re-offer with no codec in common, then one that works", CreateSession(SipSession.AudioVideo)))
            {
                golden.Remote("their offer", SdpType.offer, SdpCorpus.AsteriskOffer);
                golden.Answer();
                golden.Remote("their re-offer: no codec in common", SdpType.offer, SdpCorpus.AudioOfferNoCommonCodec);
                golden.Remote("their re-offer: the first again", SdpType.offer, SdpCorpus.AsteriskResumeOffer);
                golden.Answer();

                golden.Verify("Sip.Sequence.FailedReofferThenResume");
            }
        }

        /// <summary>
        /// A re-offer that fails on its second m-line (the video line's connection address isn't an
        /// address), then one that works. Until step 3 the audio line was applied, and every remote track
        /// cleared, before the video line failed; now nothing changes (S1).
        /// </summary>
        [Fact]
        public void ReofferFailsOnItsSecondLine()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("A re-offer that fails on its video line, then one that works", CreateSession(SipSession.AudioVideo)))
            {
                golden.Remote("their offer: audio and video", SdpType.offer, SdpFixtures.AudioVideoOfferAudioFirst);
                golden.Answer();
                golden.Remote("their re-offer: the video line's address isn't one", SdpType.offer, SdpCorpus.ReofferBadVideoAddress);
                golden.Remote("their re-offer: audio and video again", SdpType.offer, SdpText.WithVersion(SdpFixtures.AudioVideoOfferAudioFirst, 2));
                golden.Answer();

                golden.Verify("Sip.Sequence.ReofferFailsOnItsSecondLine");
            }
        }

        /// <summary>
        /// An SDES call, then a re-offer with new keys on the other suite we support, which RFC 4568
        /// section 7.1.4 allows. Found while writing the negotiator (step 2): checking whether the keys
        /// had changed dereferenced the far end's line for the suite already agreed, and there wasn't
        /// one, so the re-offer failed with Error. Since step 3 it's taken as new keys, and answered
        /// with new keys of ours on that suite.
        /// </summary>
        [Fact]
        public void SdesReofferWithTheOtherSuite()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("An SDES call re-offered with the other crypto suite", CreateSession(SipSession.AudioSdes)))
            {
                golden.Remote("their offer: SAVP, both suites", SdpType.offer, SdpCorpus.PjsipSavpOffer);
                golden.Answer();
                golden.Remote("their re-offer: new keys, the other suite only", SdpType.offer, SdpCorpus.PjsipSavpReofferOtherSuite);
                golden.Answer();

                golden.Verify("Sip.Sequence.SdesReofferWithTheOtherSuite");
            }
        }

        /// <summary>
        /// An SDES offer, then a track of ours added before we answer, which sets RequireRenegotiation.
        /// Until step 4 that made CreateAnswer build an offer: a crypto line per suite, with our keys left
        /// waiting for an answer. Since step 4 it's an answer, with one line, and the keys are complete.
        /// </summary>
        [Fact]
        public void SdesAnswerAfterAddingATrack()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("An SDES offer answered after we add a video track", CreateSession(SipSession.AudioSdes)))
            {
                golden.Remote("their offer: SAVP, both suites", SdpType.offer, SdpCorpus.PjsipSavpOffer);
                golden.Session.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false,
                    new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000) }));
                golden.Note($"we add a video track: renegotiation needed {(golden.Session.RequireRenegotiation ? "yes" : "no")}");
                golden.Answer();
                golden.State("after our answer");

                golden.Verify("Sip.Sequence.SdesAnswerAfterAddingATrack");
            }
        }

        /// <summary>
        /// Our offer, and an answer that leaves the video line out (LiveKit SIP), then our re-offer.
        /// </summary>
        [Fact]
        public void OurOfferAnswerLeavesOutVideo()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer, answered without the video line", CreateSession(SipSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their answer: no video line", SdpType.answer, SdpCorpus.LiveKitAnswerLeavesOutVideo);
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.OurOfferAnswerLeavesOutVideo");
            }
        }

        /// <summary>
        /// Our offer, and an answer that rejects video with port 0, then our re-offer.
        /// </summary>
        [Fact]
        public void OurOfferAnswerRejectsVideo()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer, answered with video rejected", CreateSession(SipSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their answer: PCMA, video rejected", SdpType.answer, SdpCorpus.SipAnswerRejectsVideo);
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.OurOfferAnswerRejectsVideo");
            }
        }

        /// <summary>
        /// Audio and video, a re-offer that declines video, then video offered again.
        /// </summary>
        [Fact]
        public void DeclinedVideoOfferedAgain()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Video declined in a re-offer, then offered again", CreateSession(SipSession.AudioVideo)))
            {
                golden.Remote("their offer: audio and video", SdpType.offer, SdpFixtures.AudioVideoOfferAudioFirst);
                golden.Answer();
                golden.Remote("their re-offer: video port 0", SdpType.offer, SdpFixtures.ReInviteRejectsVideoPortZero);
                golden.Answer();
                golden.Remote("their re-offer: video again", SdpType.offer, SdpText.WithVersion(SdpFixtures.AudioVideoOfferAudioFirst, 2));
                golden.Answer();

                golden.Verify("Sip.Sequence.DeclinedVideoOfferedAgain");
            }
        }

        /// <summary>
        /// An audio call moved to T.38 fax by a re-INVITE.
        /// </summary>
        [Fact]
        public void T38Reoffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("An audio call moved to T.38", CreateSession(SipSession.AudioVideo)))
            {
                golden.Remote("their offer", SdpType.offer, SdpCorpus.AsteriskOffer);
                golden.Answer();
                golden.Remote("their re-offer: audio port 0, m=image", SdpType.offer, SdpCorpus.T38ReOffer);
                golden.Answer();

                golden.Verify("Sip.Sequence.T38Reoffer");
            }
        }

        /// <summary>
        /// A recvonly offer answered sendonly, and our next offer in the application's direction, sendrecv,
        /// not the one the answer narrowed it to (RFC 9429 section 4.2.3; RFC 6337 section 5.1: an offer says
        /// what we want "without regard for what the other party in the call may have indicated previously").
        /// </summary>
        [Fact]
        public void RecvOnlyOfferThenOurOffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("A recvonly offer, then our offer", CreateSession(SipSession.AudioVideo)))
            {
                golden.Remote("their offer: recvonly", SdpType.offer, SdpFixtures.AudioOfferRecvOnly);
                golden.Answer();
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.RecvOnlyOfferThenOurOffer");
            }
        }

        /// <summary>
        /// An audio call, then a text track added and offered: the new m= line goes after the others.
        /// </summary>
        [Fact]
        public void TextAddedMidCall()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Real-time text added to an audio call", CreateSession(SipSession.AudioOnly)))
            {
                golden.Remote("their offer: audio", SdpType.offer, SdpCorpus.AsteriskOffer);
                golden.Answer();

                golden.Session.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.text, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000),
                }));
                golden.Note("text track added");
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.TextAddedMidCall");
            }
        }

        /// <summary>
        /// Our offer twice with nothing changed: the o= version stays.
        /// </summary>
        [Fact]
        public void OurOfferTwice()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer twice", CreateSession(SipSession.AudioVideo)))
            {
                golden.Offer();
                golden.Offer("our offer again, nothing changed");

                golden.Verify("Sip.Sequence.OurOfferTwice");
            }
        }

        /// <summary>
        /// A track with NoDtmfSupport: no telephone-event in our offer or our answer.
        /// </summary>
        [Fact]
        public void NoDtmfSupport()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var track = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
            });
            track.NoDtmfSupport = true;

            using (var golden = new SdpGoldenSession("A track with NoDtmfSupport", new RtpSessionBuilder().WithTrack(track).Build()))
            {
                golden.Offer();
                golden.Remote("their offer: PCMU and telephone-event", SdpType.offer, SdpFixtures.AudioOfferPcmuWithDtmf);
                golden.Answer();

                golden.Verify("Sip.Sequence.NoDtmfSupport");
            }
        }

        /// <summary>
        /// A track with its own format on 101: no default telephone-event on that payload type.
        /// </summary>
        [Fact]
        public void TelephoneEventPayloadTypeTaken()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var track = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 101, "opus/48000/2", "useinbandfec=1"),
            });

            using (var golden = new SdpGoldenSession("A track with a format on 101", new RtpSessionBuilder().WithTrack(track).Build()))
            {
                golden.Offer();

                golden.Verify("Sip.Sequence.TelephoneEventPayloadTypeTaken");
            }
        }

        /// <summary>
        /// Our offer, their answer, then their re-offer and our offer again: the payload type numbers
        /// we use stay with one codec (S13).
        /// </summary>
        [Fact]
        public void OurOfferThenTheirReoffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer, their answer, their re-offer, our re-offer", CreateSession(SipSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their answer: PCMA, video rejected", SdpType.answer, SdpCorpus.SipAnswerRejectsVideo);
                golden.Remote("their re-offer: FreeSWITCH", SdpType.offer, SdpCorpus.FreeSwitchOffer);
                golden.Answer();
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.OurOfferThenTheirReoffer");
            }
        }

        /// <summary>
        /// The desktop softphone's Opus offer to a session with a wideband Opus fmtp of its own, then our
        /// re-offer. Our answer and re-offer carry our own Opus and telephone-event fmtp, not the offer's
        /// copied back (S17: RFC 7587 section 7.1, RFC 4733 section 7.1.1); what we send follows theirs.
        /// </summary>
        [Fact]
        public void OpusTheirOfferThenOurReoffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("The desktop softphone's Opus offer, then our re-offer", CreateSession(SipSession.AudioOpus)))
            {
                golden.Remote("their offer: Opus minptime=10;useinbandfec=1", SdpType.offer, SdpCorpus.SoftphoneOpusOffer);
                golden.Answer();
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.OpusTheirOfferThenOurReoffer");
            }
        }

        /// <summary>
        /// Our Opus offer, the desktop softphone's answer with its own Opus fmtp, then our re-offer: the
        /// re-offer keeps our fmtp rather than taking the answer's (S17), and what we send follows the answer's.
        /// </summary>
        [Fact]
        public void OpusOurOfferThenTheirAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our Opus offer, the desktop softphone's answer, our re-offer", CreateSession(SipSession.AudioOpus)))
            {
                golden.Offer();
                golden.Remote("their answer: Opus minptime=10;useinbandfec=1, events 0-15", SdpType.answer, SdpCorpus.SoftphoneOpusAnswer);
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.OpusOurOfferThenTheirAnswer");
            }
        }

        /// <summary>
        /// Our offer with H.264 at level 3.1, a SIP phone's answer at level 2.1 with its parameter sets, then our
        /// re-offer: ours again, since the answerer had to keep our configuration and its level and parameter sets
        /// are its own (RFC 6184 section 8.2.2). What we send follows the answer.
        /// </summary>
        [Fact]
        public void H264OurOfferThenTheirAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our H.264 offer, a SIP phone's answer at a lower level, our re-offer", CreateSession(SipSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their answer: H.264 level 2.1 with sprop-parameter-sets", SdpType.answer, SdpCorpus.SipPhoneH264Answer);
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.H264OurOfferThenTheirAnswer");
            }
        }

        /// <summary>
        /// Our offer from a session whose H.264 format has no fmtp: the offer says packetization-mode=1, the mode
        /// SIPSorcery sends, where leaving it out would say mode 0 (RFC 6184 section 8.1). A SIP phone's answer keeps
        /// it, in Constrained Baseline, which our format's Baseline covers.
        /// </summary>
        [Fact]
        public void BareH264OurOfferThenTheirAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer of H.264 without fmtp, a SIP phone's answer, our re-offer", CreateSession(SipSession.AudioBareH264)))
            {
                golden.Offer();
                golden.Remote("their answer: H.264 Constrained Baseline in mode 1", SdpType.answer, SdpCorpus.SipPhoneH264Answer);
                golden.Offer("our re-offer");

                golden.Verify("Sip.Sequence.BareH264OurOfferThenTheirAnswer");
            }
        }
    }
}
