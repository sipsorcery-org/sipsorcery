//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionSdpGoldenUnitTest.cs
//
// Description: Golden tests for SDP negotiation in RTCPeerConnection: each
// WebRTC SDP of the corpus as an offer, the offers from issue #1789, and the
// sequences (re-offers, hold and resume, our offer and their answer, an answer
// with a line left out, an offer while ours is outstanding, an answer with no
// offer). Each pins what happens today, in Expected/, for step 1 of
// docs/sdp-negotiation-refactor.md, with the standards conflicts of section
// 1.6 of the plan marked.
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

using System.Collections.Generic;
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
    public class RTCPeerConnectionSdpGoldenUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionSdpGoldenUnitTest(ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The peer connections the corpus is offered to.
        /// </summary>
        public enum WebRtcSession
        {
            /// <summary>Audio (PCMU, PCMA, G722) and video (VP8 96, H264 100), as the #1789 report's host.</summary>
            AudioVideo,
            /// <summary>Audio and text (t140 98, red 99).</summary>
            AudioText,
            /// <summary>Audio, video and a data channel.</summary>
            AudioVideoData,
            /// <summary>Audio only: Opus 111 with a wideband fmtp of its own (<see cref="SdpCorpus.WidebandOpusFmtp"/>), and PCMU.</summary>
            AudioOpus,
            /// <summary>Audio, and video with H.264 levels and VP9 limits of its own: VP9 98, H264 100 and 101
            /// (<see cref="SdpCorpus.OurVp9Fmtp"/>, <see cref="SdpCorpus.OurH264BaselineFmtp"/>,
            /// <see cref="SdpCorpus.OurH264HighFmtp"/>).</summary>
            VideoLevels,
            /// <summary>Audio, and video as several examples and the FFmpeg helper declare it: VP9 98 and H265 102
            /// with no fmtp, and H264 100 with packetization-mode=1 alone, which is Baseline (RFC 6184 section 8.1).</summary>
            ExampleVideo,
        }

        internal static RTCPeerConnection CreatePeerConnection(WebRtcSession kind)
        {
            var pc = new RTCPeerConnection();

            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false, kind == WebRtcSession.AudioOpus
                ? new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 111, "opus/48000/2", SdpCorpus.WidebandOpusFmtp),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                }
                : new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.G722),
                }));

            if (kind == WebRtcSession.AudioVideo || kind == WebRtcSession.AudioVideoData)
            {
                pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264/90000", "packetization-mode=1;profile-level-id=42e01f"),
                }));
            }

            if (kind == WebRtcSession.VideoLevels)
            {
                pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 98, "VP9/90000", SdpCorpus.OurVp9Fmtp),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264/90000", SdpCorpus.OurH264BaselineFmtp),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 101, "H264/90000", SdpCorpus.OurH264HighFmtp),
                }));
            }

            if (kind == WebRtcSession.ExampleVideo)
            {
                pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 98, "VP9/90000"),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264/90000", "packetization-mode=1"),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 102, "H265/90000"),
                }));
            }

            if (kind == WebRtcSession.AudioText)
            {
                pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.text, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000),
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 99, "red/1000", "98/98/98"),
                }));
            }

            if (kind == WebRtcSession.AudioVideoData)
            {
                _ = pc.createDataChannel("golden");
            }

            return pc;
        }

        /// <summary>
        /// The WebRTC corpus: name, SDP, the peer connection it's offered to.
        /// </summary>
        public static IEnumerable<object[]> Offers()
        {
            yield return new object[] { "ChromeOffer", SdpCorpus.ChromeOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "FirefoxOffer", SdpCorpus.FirefoxOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "SafariOffer", SdpCorpus.SafariOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "SafariOfferWithDataChannel", SdpCorpus.SafariOffer, WebRtcSession.AudioVideoData };
            yield return new object[] { "TwoVideoSectionsOffer", SdpCorpus.TwoVideoSectionsOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "AudioTextOffer", SdpCorpus.WebRtcAudioTextOffer, WebRtcSession.AudioText };
            yield return new object[] { "AudioTextOfferToSessionWithoutText", SdpCorpus.WebRtcAudioTextOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "DcmapOffer", SdpCorpus.WebRtcDcmapOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "UnsupportedDataChannelOffer", SdpCorpus.WebRtcUnsupportedDataChannelOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "Issue1789AudioVideo", SdpCorpus.Issue1789AudioVideo, WebRtcSession.AudioVideo };
            yield return new object[] { "Issue1789UnknownKind", SdpCorpus.Issue1789UnknownKind, WebRtcSession.AudioVideo };
            yield return new object[] { "Issue1789BadPort", SdpCorpus.Issue1789BadPort, WebRtcSession.AudioVideo };
            yield return new object[] { "Issue1789TwoDataChannels", SdpCorpus.Issue1789TwoDataChannels, WebRtcSession.AudioVideo };
            yield return new object[] { "Issue1789NoMid", SdpCorpus.Issue1789NoMid, WebRtcSession.AudioVideo };
            yield return new object[] { "WebRtcAudioOfferOpus", SdpFixtures.WebRtcAudioOfferOpus, WebRtcSession.AudioVideo };
            yield return new object[] { "WebRtcAudioVideoOfferBundled", SdpFixtures.WebRtcAudioVideoOfferBundled, WebRtcSession.AudioVideo };
            yield return new object[] { "FirefoxAudioOnlyWebRtcOffer", SdpFixtures.FirefoxAudioOnlyWebRtcOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "LargeWebRtcOffer", SdpFixtures.LargeWebRtcOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "ChromeAudioVideoWebRtcOfferBadFingerprint", SdpFixtures.ChromeAudioVideoWebRtcOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "NotSdp", "this is not an SDP", WebRtcSession.AudioVideo };
            yield return new object[] { "ChromeOfferToOpusSession", SdpCorpus.ChromeOffer, WebRtcSession.AudioOpus };
            yield return new object[] { "FirefoxAudioOnlyOfferToOpusSession", SdpFixtures.FirefoxAudioOnlyWebRtcOffer, WebRtcSession.AudioOpus };
            yield return new object[] { "ChromeOfferToVideoLevelsSession", SdpCorpus.ChromeOffer, WebRtcSession.VideoLevels };
            yield return new object[] { "FirefoxOfferToVideoLevelsSession", SdpCorpus.FirefoxOffer, WebRtcSession.VideoLevels };
            yield return new object[] { "SafariOfferToVideoLevelsSession", SdpCorpus.SafariOffer, WebRtcSession.VideoLevels };
            yield return new object[] { "ChromeVideoCodecsOffer", SdpCorpus.ChromeVideoCodecsOffer, WebRtcSession.AudioVideo };
            yield return new object[] { "ChromeVideoCodecsOfferToVideoLevelsSession", SdpCorpus.ChromeVideoCodecsOffer, WebRtcSession.VideoLevels };
            yield return new object[] { "ChromeVideoCodecsOfferToExampleVideoSession", SdpCorpus.ChromeVideoCodecsOffer, WebRtcSession.ExampleVideo };
            yield return new object[] { "FirefoxOfferToExampleVideoSession", SdpCorpus.FirefoxOffer, WebRtcSession.ExampleVideo };
            yield return new object[] { "SafariOfferToExampleVideoSession", SdpCorpus.SafariOffer, WebRtcSession.ExampleVideo };
            yield return new object[] { "ChromeVideoCodecsOfferToOpusSession", SdpCorpus.ChromeVideoCodecsOffer, WebRtcSession.AudioOpus };
        }

        /// <summary>
        /// Each SDP of the corpus as the first offer, and our answer.
        /// </summary>
        [Theory]
        [MemberData(nameof(Offers))]
        public void Offer(string name, string offer, WebRtcSession kind)
        {
            logger.LogDebug("--> {MethodName} {Name}", TestHelper.GetCurrentMethodName(), name);

            using (var golden = new SdpGoldenSession(name, CreatePeerConnection(kind)))
            {
                if (golden.Remote("their offer", SdpType.offer, offer) == SetDescriptionResultEnum.OK)
                {
                    golden.Answer();
                }

                golden.Verify("WebRtc." + name);
            }
        }

        /// <summary>
        /// The same offer to two peer connections gives the same answer.
        /// </summary>
        [Theory]
        [MemberData(nameof(Offers))]
        public void SameOfferSameAnswer(string name, string offer, WebRtcSession kind)
        {
            logger.LogDebug("--> {MethodName} {Name}", TestHelper.GetCurrentMethodName(), name);

            string AnswerOnce(RTCPeerConnection pc)
            {
                var result = pc.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer });
                return result == SetDescriptionResultEnum.OK ? SdpTranscript.NormaliseSdp(pc.createAnswer().sdp) : result.ToString();
            }

            var first = CreatePeerConnection(kind);
            var second = CreatePeerConnection(kind);

            try
            {
                Assert.Equal(AnswerOnce(first), AnswerOnce(second));
            }
            finally
            {
                first.close();
                second.close();
            }
        }

        /// <summary>
        /// Offer, re-offer, re-offer: Chrome renegotiating with nothing changed, then putting audio on hold.
        /// </summary>
        [Fact]
        public void ChromeReoffers()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Chrome offer and re-offers", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Remote("their offer", SdpType.offer, SdpCorpus.ChromeOffer);
                golden.Answer();
                golden.Remote("their re-offer: nothing changed", SdpType.offer, SdpCorpus.ChromeReoffer);
                golden.Answer();
                golden.Remote("their re-offer: audio sendonly (hold)", SdpType.offer,
                    SdpText.WithVersion(SdpCorpus.ChromeOffer, 4).Replace("a=sendrecv\na=msid:s0 a0", "a=sendonly\na=msid:s0 a0"));
                golden.Answer();
                golden.Remote("their re-offer: audio sendrecv (resume)", SdpType.offer, SdpText.WithVersion(SdpCorpus.ChromeOffer, 5));
                golden.Answer();

                golden.Verify("WebRtc.Sequence.ChromeReoffers");
            }
        }

        /// <summary>
        /// Video rejected in a re-offer (port 0), then offered again.
        /// </summary>
        [Fact]
        public void DeclinedVideoOfferedAgain()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Video declined in a re-offer, then offered again", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Remote("their offer", SdpType.offer, SdpCorpus.Issue1789AudioVideo);
                golden.Answer();
                golden.Remote("their re-offer: video port 0, out of the bundle", SdpType.offer,
                    SdpText.WithVersion(SdpCorpus.Issue1789AudioVideo, 2)
                        .Replace("a=group:BUNDLE 0 1", "a=group:BUNDLE 0")
                        .Replace("m=video 40002 ", "m=video 0 ")
                        .Replace("a=mid:1\na=sendrecv", "a=mid:1\na=inactive"));
                golden.Answer();
                golden.Remote("their re-offer: video again", SdpType.offer, SdpText.WithVersion(SdpCorpus.Issue1789AudioVideo, 3));
                golden.Answer();

                golden.Verify("WebRtc.Sequence.DeclinedVideoOfferedAgain");
            }
        }

        /// <summary>
        /// Our offer and Chrome's answer, then our re-offer.
        /// </summary>
        [Fact]
        public void OurOfferChromeAnswers()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer, Chrome's answer", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their answer", SdpType.answer, SdpCorpus.ChromeAnswer);
                golden.Offer("our re-offer");

                golden.Verify("WebRtc.Sequence.OurOfferChromeAnswers");
            }
        }

        /// <summary>
        /// Our offer, and an answer with another protocol and feedback we didn't offer (S11). The protocol differs
        /// only in the feedback profile's F, which on its own is accepted; the feedback is what rejects it.
        /// </summary>
        [Fact]
        public void OurOfferAnswerBreaksOffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer, an answer with another protocol and unoffered feedback", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their answer: SAVPF, goog-remb", SdpType.answer, SdpCorpus.AnswerWrongProtocolExtraFeedback);
                golden.Offer("our re-offer");

                golden.Verify("WebRtc.Sequence.OurOfferAnswerBreaksOffer");
            }
        }

        /// <summary>
        /// Our offer, and an answer that leaves the video section out (S11).
        /// </summary>
        [Fact]
        public void OurOfferAnswerLeavesOutVideo()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer, answered without the video section", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their answer: no video section", SdpType.answer, SdpCorpus.ChromeAnswerLeavesOutVideo);
                golden.Offer("our re-offer");

                golden.Verify("WebRtc.Sequence.OurOfferAnswerLeavesOutVideo");
            }
        }

        /// <summary>
        /// Their offer while ours is outstanding rolls ours back (S10), so an answer to ours is refused,
        /// and we answer theirs.
        /// </summary>
        [Fact]
        public void TheirOfferWhileOursOutstanding()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Their offer while ours is outstanding", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their offer (glare): ours is rolled back", SdpType.offer, SdpCorpus.ChromeOffer);
                golden.Remote("their answer to our rolled back offer", SdpType.answer, SdpCorpus.ChromeAnswer);
                golden.Answer();

                golden.Verify("WebRtc.Sequence.TheirOfferWhileOursOutstanding");
            }
        }

        /// <summary>
        /// An answer with no offer of ours (S10).
        /// </summary>
        [Fact]
        public void AnswerWithoutOffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("An answer with no offer of ours", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Remote("their answer", SdpType.answer, SdpCorpus.ChromeAnswer);

                golden.Verify("WebRtc.Sequence.AnswerWithoutOffer");
            }
        }

        /// <summary>
        /// Our offer, a provisional answer, then the final answer (S10): SIP early media in WebRTC terms
        /// (RFC 9429 section 4.1.10.1).
        /// </summary>
        [Fact]
        public void OurOfferProvisionalAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer, a provisional answer, then the answer", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Offer();
                golden.Remote("their provisional answer", RTCSdpType.pranswer, SdpCorpus.ChromeAnswer);
                golden.Remote("their answer", RTCSdpType.answer, SdpCorpus.ChromeAnswer);
                golden.Offer("our re-offer");

                golden.Verify("WebRtc.Sequence.OurOfferProvisionalAnswer");
            }
        }

        /// <summary>
        /// Our offer rolled back (S10): back to stable with nothing set, so an answer is refused, and the
        /// next offer is the first again.
        /// </summary>
        [Fact]
        public void OurOfferRolledBack()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer rolled back", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Offer();
                golden.LocalRollback();
                golden.Remote("their answer to our rolled back offer", SdpType.answer, SdpCorpus.ChromeAnswer);
                golden.Remote("their offer", SdpType.offer, SdpCorpus.ChromeOffer);
                golden.Answer();

                golden.Verify("WebRtc.Sequence.OurOfferRolledBack");
            }
        }

        /// <summary>
        /// A rollback of their offer, which isn't supported: it's applied when it's set (S10). The offer
        /// stays, to be answered.
        /// </summary>
        [Fact]
        public void TheirOfferRolledBack()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("A rollback of their offer", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Remote("their offer", SdpType.offer, SdpCorpus.ChromeOffer);
                golden.Note("W3C WebRTC section 4.4.1.4 allows this rollback; it isn't supported, as the offer has been applied.");
                golden.Remote("their rollback", RTCSdpType.rollback, null);
                golden.Answer();

                golden.Verify("WebRtc.Sequence.TheirOfferRolledBack");
            }
        }

        /// <summary>
        /// Our offer twice with nothing changed: the o= version stays.
        /// </summary>
        [Fact]
        public void OurOfferTwice()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Our offer twice", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Offer();
                golden.Offer("our offer again, nothing changed");

                golden.Verify("WebRtc.Sequence.OurOfferTwice");
            }
        }

        /// <summary>
        /// Their offer and our answer, then our re-offer and their answer: the payload type numbers we
        /// use stay with one codec (S13).
        /// </summary>
        [Fact]
        public void TheirOfferThenOurReoffer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            using (var golden = new SdpGoldenSession("Their offer, our answer, our re-offer", CreatePeerConnection(WebRtcSession.AudioVideo)))
            {
                golden.Remote("their offer", SdpType.offer, SdpCorpus.FirefoxOffer);
                golden.Answer();
                golden.Offer("our re-offer");

                golden.Verify("WebRtc.Sequence.TheirOfferThenOurReoffer");
            }
        }
    }
}
