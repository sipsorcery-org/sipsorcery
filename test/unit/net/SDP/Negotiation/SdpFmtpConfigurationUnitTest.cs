//-----------------------------------------------------------------------------
// Filename: SdpFmtpConfigurationUnitTest.cs
//
// Description: The fmtp of H.264, H.265 and VP9 in our answers and offers. Their
// media format configuration is used symmetrically, so an answer keeps the
// offer's; the level (within each codec's rules), the receive limits and the
// parameter sets are each side's own, so the answer has ours. After their answer
// to our offer, our next offer is ours again. What we send follows theirs.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class SdpFmtpConfigurationUnitTest
    {
        /// <summary>Constrained Baseline at level 4, with level asymmetry.</summary>
        private const string OUR_BASELINE = "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e028";

        /// <summary>Constrained High at level 2.1, without level asymmetry.</summary>
        private const string OUR_HIGH = "packetization-mode=1;profile-level-id=640c15";

        private const string THEIR_BASELINE = "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f;sprop-parameter-sets=Z0LgH9oCgPZA,aM4G4g==;max-mbps=108000";

        private static RTPSession VideoSession(params SDPAudioVideoMediaFormat[] formats)
            => new RtpSessionBuilder().WithTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, formats.ToList())).Build();

        private static SDPAudioVideoMediaFormat Video(int id, string rtpmap, string fmtp)
            => new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, id, rtpmap, fmtp);

        private static string VideoOffer(params (int id, string rtpmap, string fmtp)[] formats)
        {
            var offer = "v=0\r\no=- 7700 7700 IN IP4 192.0.2.97\r\ns=-\r\nc=IN IP4 192.0.2.97\r\nt=0 0\r\n" +
                "m=video 40020 RTP/AVP " + string.Join(" ", formats.Select(x => x.id)) + "\r\n";

            foreach (var (id, rtpmap, fmtp) in formats)
            {
                offer += $"a=rtpmap:{id} {rtpmap}\r\n";
                if (fmtp != null)
                {
                    offer += $"a=fmtp:{id} {fmtp}\r\n";
                }
            }

            return offer + "a=sendrecv\r\n";
        }

        private static SDPMediaAnnouncement Answer(RTPSession session, string offer)
        {
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(offer)));
            var answer = session.CreateAnswer(null);
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.answer, answer));

            // What goes on the wire, read back.
            return SDP.ParseSDPDescription(answer.ToString()).Media.Single();
        }

        private static string Fmtp(IEnumerable<SDPAudioVideoMediaFormat> formats, int id)
            => formats.Single(x => x.ID == id).Fmtp;

        /// <summary>
        /// An H.264 offer at level 3.1 with its parameter sets and receive limits, answered by a session at level 4:
        /// with level asymmetry on both sides the answer says our level, and none of the offer's parameter sets or
        /// limits, which are the offerer's own (RFC 6184 section 8.2.2). What we send follows the offer.
        /// </summary>
        [Fact]
        public void H264AnswerHasTheOffersConfigurationAndOurLevel()
        {
            using (var session = VideoSession(Video(100, "H264/90000", OUR_BASELINE)))
            {
                var answer = Answer(session, VideoOffer((102, "H264/90000", THEIR_BASELINE)));

                Assert.Equal(OUR_BASELINE, answer.MediaFormats[102].Fmtp);
                Assert.Equal(OUR_BASELINE, Fmtp(session.VideoStream.LocalTrack.Capabilities, 102));
                Assert.Equal(THEIR_BASELINE, Fmtp(session.VideoStream.RemoteTrack.Capabilities, 102));
                Assert.Equal(THEIR_BASELINE, session.VideoStream.GetSendingFormat().Fmtp);
            }
        }

        /// <summary>
        /// Without level asymmetry the answer's level can't be above the offer's (RFC 6184 section 8.2.2).
        /// </summary>
        [Fact]
        public void H264AnswerLevelNoHigherWithoutAsymmetry()
        {
            using (var session = VideoSession(Video(100, "H264/90000", OUR_BASELINE)))
            {
                var answer = Answer(session, VideoOffer((102, "H264/90000", "packetization-mode=1;profile-level-id=42e01f")));

                Assert.Equal("level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", answer.MediaFormats[102].Fmtp);
            }
        }

        /// <summary>
        /// Each offered H.264 format takes its level from our format with the same configuration: Constrained High
        /// from ours at level 2.1, Constrained Baseline from ours at level 4.
        /// </summary>
        [Fact]
        public void H264AnswerTakesOurFormatWithTheSameConfiguration()
        {
            using (var session = VideoSession(Video(100, "H264/90000", OUR_BASELINE), Video(101, "H264/90000", OUR_HIGH)))
            {
                var answer = Answer(session, VideoOffer(
                    (96, "H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=640c1f"),
                    (98, "H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f")));

                Assert.Equal("packetization-mode=1;profile-level-id=640c15", answer.MediaFormats[96].Fmtp);
                Assert.Equal(OUR_BASELINE, answer.MediaFormats[98].Fmtp);
            }
        }

        /// <summary>
        /// Our H.264 offer and an answer at a lower level with its parameter sets: our next offer is ours again,
        /// and what we send follows the answer.
        /// </summary>
        [Fact]
        public void OurOfferKeepsOurH264FmtpAfterTheirAnswer()
        {
            const string theirs = "packetization-mode=1;profile-level-id=42e015;sprop-parameter-sets=Z0LgFdoCgPZA,aM4G4g==";

            using (var session = VideoSession(Video(100, "H264/90000", OUR_BASELINE)))
            {
                var offer = session.CreateOffer(null);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, offer));
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.answer,
                    SDP.ParseSDPDescription(VideoOffer((100, "H264/90000", theirs)))));

                Assert.Equal(OUR_BASELINE, Fmtp(session.VideoStream.LocalTrack.Capabilities, 100));
                Assert.Equal(theirs, session.VideoStream.GetSendingFormat().Fmtp);

                var reoffer = SDP.ParseSDPDescription(session.CreateOffer(null).ToString()).Media.Single();
                Assert.Equal(OUR_BASELINE, reoffer.MediaFormats[100].Fmtp);
            }
        }

        /// <summary>
        /// VP9's profile-id is the configuration and max-fs and max-fr the receiver's limits (RFC 9628 section 6.1.2):
        /// the answer keeps the offer's profile and says our limits.
        /// </summary>
        [Fact]
        public void Vp9AnswerHasTheOffersProfileAndOurLimits()
        {
            using (var session = VideoSession(Video(98, "VP9/90000", "max-fs=8160;max-fr=30")))
            {
                var answer = Answer(session, VideoOffer((100, "VP9/90000", "profile-id=0;max-fs=12288;max-fr=60")));

                Assert.Equal("max-fs=8160;max-fr=30;profile-id=0", answer.MediaFormats[100].Fmtp);
                Assert.Equal("profile-id=0;max-fs=12288;max-fr=60", session.VideoStream.GetSendingFormat().Fmtp);
            }
        }

        /// <summary>
        /// H.265's configuration is the offer's and its level-id can't be above the offer's (RFC 7798 section 7.2.2).
        /// </summary>
        [Fact]
        public void H265AnswerHasTheOffersConfigurationAndALevelNoHigher()
        {
            using (var session = VideoSession(Video(100, "H265/90000", "level-id=120")))
            {
                var answer = Answer(session, VideoOffer((104, "H265/90000", "level-id=156;profile-id=1;tier-flag=0;tx-mode=SRST")));

                Assert.Equal("level-id=120;profile-id=1;tier-flag=0;tx-mode=SRST", answer.MediaFormats[104].Fmtp);
            }
        }

        [Theory]
        // H.264: the offer's packetization-mode and profile, our level with level asymmetry on both sides...
        [InlineData("H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", OUR_BASELINE, OUR_BASELINE)]
        // ...the lower of the two without...
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", OUR_BASELINE, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f")]
        [InlineData("H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", OUR_HIGH, "packetization-mode=1;profile-level-id=42e015")]
        // ...in the offer's profile...
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=640c1f", "packetization-mode=1;profile-level-id=42e015", "packetization-mode=1;profile-level-id=640c15")]
        // ...and packetization-mode, 0 when it isn't there.
        [InlineData("H264/90000", "profile-level-id=42e01f", "packetization-mode=1;profile-level-id=42e01f", "profile-level-id=42e01f")]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "profile-level-id=42e01f", "profile-level-id=42e01f;packetization-mode=1")]
        // The offer's parameter sets and limits are its own, ours are ours.
        [InlineData("H264/90000", "profile-level-id=42801F; packetization-mode=1; sprop-parameter-sets=Z0KAH9oCgPZA,aM4G4g==; max-mbps=108000",
            "packetization-mode=1;profile-level-id=42e01f;max-fs=8192", "packetization-mode=1;profile-level-id=42801F;max-fs=8192")]
        // No level of ours: the offer's.
        [InlineData("H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=64001f", "packetization-mode=1", "packetization-mode=1;profile-level-id=64001f")]
        [InlineData("H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", null, "packetization-mode=1;profile-level-id=42e01f")]
        // An offer without profile-level-id is Baseline at level 1, so that's the most the answer can say.
        [InlineData("H264/90000", "packetization-mode=1", "packetization-mode=1;profile-level-id=42e01f", "packetization-mode=1")]
        // Level 1b: constraint_set3_flag for Baseline, Main and Extended, level_idc 9 for the others.
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "packetization-mode=1;profile-level-id=42f00b", "packetization-mode=1;profile-level-id=42f00b")]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "packetization-mode=1;profile-level-id=640009", "packetization-mode=1;profile-level-id=42f00b")]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=640c1f", "packetization-mode=1;profile-level-id=42f00b", "packetization-mode=1;profile-level-id=640c09")]
        [InlineData("H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42f00b", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f")]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e00a", "packetization-mode=1;profile-level-id=42f00b", "packetization-mode=1;profile-level-id=42e00a")]
        // H.265: the offer's configuration, a level-id no higher than the offer's, nor max-recv-level-id.
        [InlineData("H265/90000", "level-id=156;profile-id=1;tier-flag=0;tx-mode=SRST", "profile-id=1;level-id=120", "profile-id=1;level-id=120;tier-flag=0;tx-mode=SRST")]
        [InlineData("H265/90000", "level-id=93;profile-id=1", "level-id=153;profile-id=1", "level-id=93;profile-id=1")]
        [InlineData("H265/90000", "level-id=156;profile-id=1;tier-flag=0;tx-mode=SRST", null, "profile-id=1;tier-flag=0;tx-mode=SRST;level-id=156")]
        [InlineData("H265/90000", "level-id=120", "level-id=93;max-recv-level-id=153", "level-id=93;max-recv-level-id=120")]
        [InlineData("H265/90000", "level-id=93", "level-id=90;max-recv-level-id=153", "level-id=90;max-recv-level-id=93")]
        [InlineData("H265/90000", "level-id=93", "level-id=120;max-recv-level-id=153", "level-id=93")]
        [InlineData("H265/90000", "level-id=93;sprop-vps=QAEMAf//AWAAAAMAkAAAAwAAAwBdlZgJ;sprop-sps=QgEBAWAAAAMAkAAAAwAAAwBdoAKAgC0WWVmkkyvAQEAAAAMAQAAAB4I=", "level-id=93", "level-id=93")]
        // VP9: the offer's profile-id, our max-fs and max-fr.
        [InlineData("VP9/90000", "profile-id=2", "max-fs=8160;max-fr=30", "max-fs=8160;max-fr=30;profile-id=2")]
        [InlineData("VP9/90000", "max-fs=12288;max-fr=60", "profile-id=0;max-fs=8160", "max-fs=8160")]
        [InlineData("VP9/90000", "profile-id=0", null, "profile-id=0")]
        public void AnswerFmtp(string rtpmap, string offered, string ours, string expected)
        {
            Assert.Equal(expected, SdpFmtpConfiguration.GetAnswerFmtp(Video(102, rtpmap, offered), Video(100, rtpmap, ours)));
        }

        [Theory]
        // H.264: profile and packetization-mode, not the level.
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "packetization-mode=1;profile-level-id=42e028", true)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "profile-level-id=42e01f", false)]
        [InlineData("H264/90000", "packetization-mode=0;profile-level-id=42e01f", "profile-level-id=42E01F", true)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "packetization-mode=1;profile-level-id=640c1f", false)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "packetization-mode=1;profile-level-id=42001f", false)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42f00b", "packetization-mode=1;profile-level-id=42e01f", true)]
        [InlineData("H264/90000", null, "profile-level-id=42001f", true)]
        // H.264 profiles by sub-profile (RFC 6184 Table 5): Constrained Baseline as 42e0, 4240, 4d80 and 58c0...
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "packetization-mode=1;profile-level-id=4d801f", true)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42401f", "packetization-mode=1;profile-level-id=58c01f", true)]
        // ...Baseline as 4200, 4280 and 5880...
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42801F", "packetization-mode=1;profile-level-id=42001f", true)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=58801f", "packetization-mode=1;profile-level-id=42001f", true)]
        // ...Main, High and Constrained High apart.
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=4d001f", "packetization-mode=1;profile-level-id=4d401f", true)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=4d001f", "packetization-mode=1;profile-level-id=42e01f", false)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=64001f", "packetization-mode=1;profile-level-id=640c1f", false)]
        // Combinations Table 5 doesn't have compare as they're written.
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=64081f", "packetization-mode=1;profile-level-id=640828", true)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=64081f", "packetization-mode=1;profile-level-id=64001f", false)]
        // H.265: everything but the level, with the defaults.
        [InlineData("H265/90000", "profile-id=1", null, true)]
        [InlineData("H265/90000", "level-id=93", "level-id=156", true)]
        [InlineData("H265/90000", "tier-flag=1", null, false)]
        [InlineData("H265/90000", "tx-mode=MRST", "tx-mode=SRST", false)]
        [InlineData("H265/90000", "profile-id=1;profile-compatibility-indicator=40000000", "profile-id=1", true)]
        [InlineData("H265/90000", "interop-constraints=B00000000000", null, true)]
        [InlineData("H265/90000", "profile-id=2", null, false)]
        // VP9: profile-id, 0 when it isn't there.
        [InlineData("VP9/90000", "profile-id=0", null, true)]
        [InlineData("VP9/90000", "profile-id=2", "max-fs=8160", false)]
        // No configuration to differ.
        [InlineData("VP8/90000", "max-fs=12288", "max-fs=3600", true)]
        public void SameConfiguration(string rtpmap, string fmtp, string other, bool expected)
        {
            Assert.Equal(expected, SdpFmtpConfiguration.IsSameConfiguration(Video(100, rtpmap, fmtp), Video(101, rtpmap, other)));
            Assert.Equal(expected, SdpFmtpConfiguration.IsSameConfiguration(Video(101, rtpmap, other), Video(100, rtpmap, fmtp)));
        }

        [Theory]
        // H.264: the same sub-profile at any level...
        [InlineData("H264/90000", OUR_BASELINE, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", true)]
        [InlineData("H264/90000", OUR_HIGH, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=640c1f", true)]
        [InlineData("H264/90000", OUR_BASELINE, "packetization-mode=1;profile-level-id=4d801f", true)]
        // ...with Baseline and Constrained Baseline covering each other, a format without profile-level-id being Baseline...
        [InlineData("H264/90000", OUR_BASELINE, "packetization-mode=1;profile-level-id=42001f", true)]
        [InlineData("H264/90000", OUR_BASELINE, "profile-level-id=42801F; packetization-mode=1", true)]
        [InlineData("H264/90000", "packetization-mode=1", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", true)]
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42801f", "packetization-mode=1", true)]
        // ...but no other profile we didn't declare.
        [InlineData("H264/90000", OUR_BASELINE, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=4d001f", false)]
        [InlineData("H264/90000", OUR_BASELINE, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=64001f", false)]
        [InlineData("H264/90000", OUR_BASELINE, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=640c1f", false)]
        [InlineData("H264/90000", OUR_HIGH, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=64001f", false)]
        [InlineData("H264/90000", OUR_HIGH, "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f", false)]
        [InlineData("H264/90000", "packetization-mode=1", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=640c1f", false)]
        // Theirs in packetization mode 1 only, 0 when it isn't there; ours mode 1, as it is when it isn't there.
        [InlineData("H264/90000", OUR_BASELINE, "level-asymmetry-allowed=1;profile-level-id=42e01f", false)]
        [InlineData("H264/90000", OUR_BASELINE, "packetization-mode=0;profile-level-id=42e01f", false)]
        [InlineData("H264/90000", OUR_BASELINE, "packetization-mode=2;profile-level-id=42e01f", false)]
        [InlineData("H264/90000", null, "packetization-mode=1;profile-level-id=42001f", true)]
        [InlineData("H264/90000", null, "profile-level-id=42001f", false)]
        [InlineData("H264/90000", "packetization-mode=0;profile-level-id=42e01f", "profile-level-id=42e01f", false)]
        // A parameter there twice is read as its last, as CheckCompatible reads packetization-mode.
        [InlineData("H264/90000", OUR_BASELINE, "packetization-mode=0;profile-level-id=42e01f;packetization-mode=1", true)]
        [InlineData("H264/90000", OUR_BASELINE, "packetization-mode=1;profile-level-id=42e01f;packetization-mode=0", false)]
        // H.265 and VP9: the same configuration.
        [InlineData("H265/90000", null, "level-id=93;profile-id=1;tier-flag=0;tx-mode=SRST", true)]
        [InlineData("H265/90000", null, "level-id=93;profile-id=2;tier-flag=0;tx-mode=SRST", false)]
        [InlineData("VP9/90000", "max-fs=8160", "profile-id=0", true)]
        [InlineData("VP9/90000", null, "profile-id=2", false)]
        // Codecs without a configuration.
        [InlineData("VP8/90000", "max-fs=3600", "max-fs=12288;max-fr=60", true)]
        public void Covers(string rtpmap, string ours, string theirs, bool expected)
        {
            Assert.Equal(expected, SdpFmtpConfiguration.Covers(Video(100, rtpmap, ours), Video(102, rtpmap, theirs)));
        }

        [Theory]
        // An H.264 format of ours says packetization-mode=1 in our offer when it says no mode...
        [InlineData("H264/90000", null, "packetization-mode=1")]
        [InlineData("H264/90000", "profile-level-id=42e01f", "profile-level-id=42e01f;packetization-mode=1")]
        // ...and keeps the one it says.
        [InlineData("H264/90000", "packetization-mode=1;profile-level-id=42e01f", "packetization-mode=1;profile-level-id=42e01f")]
        [InlineData("H264/90000", "packetization-mode=0", "packetization-mode=0")]
        [InlineData("H265/90000", null, null)]
        [InlineData("VP8/90000", null, null)]
        public void OfferSaysOurPacketizationMode(string rtpmap, string fmtp, string expected)
        {
            Assert.Equal(expected, SdpFmtpConfiguration.WithOurPacketizationMode(Video(100, rtpmap, fmtp)).Fmtp);
        }

        /// <summary>
        /// Chrome's H.264 list offered to a session that declared Constrained Baseline: Baseline and Constrained
        /// Baseline in packetization mode 1 are agreed; Main, High, and the mode 0 formats aren't, since the answer
        /// would have to keep a configuration we didn't declare or can't send (RFC 6184 section 8.2.2).
        /// </summary>
        [Fact]
        public void H264AnswerLeavesOutProfilesAndModesWeDidNotDeclare()
        {
            using (var session = VideoSession(Video(100, "H264/90000", OUR_BASELINE)))
            {
                var answer = Answer(session, VideoOffer(
                    (103, "H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42001f"),
                    (107, "H264/90000", "level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=42001f"),
                    (109, "H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f"),
                    (114, "H264/90000", "level-asymmetry-allowed=1;profile-level-id=42e01f"),
                    (117, "H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=4d001f"),
                    (119, "H264/90000", "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=64001f")));

                Assert.Equal(new[] { 103, 109 }, answer.MediaFormats.Keys.ToArray());
                Assert.Equal("level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=420028", answer.MediaFormats[103].Fmtp);
                Assert.Equal(OUR_BASELINE, answer.MediaFormats[109].Fmtp);
                Assert.Equal(new[] { 103, 109 }, session.VideoStream.RemoteTrack.Capabilities.Select(x => x.ID).ToArray());
                Assert.Equal(103, session.VideoStream.GetSendingFormat().ID);
            }
        }

        /// <summary>
        /// An offer with H.264 only in mode 0, which SIPSorcery can't send, has no video format in common: as the
        /// offer's only m-line, the offer is refused (a 488 for SIP). With audio beside it, the video m-line alone is
        /// rejected (the SipPhoneH264SingleNalOffer golden).
        /// </summary>
        [Fact]
        public void H264OfferOnlyInModeZeroHasNoFormatInCommon()
        {
            using (var session = VideoSession(Video(100, "H264/90000", OUR_BASELINE)))
            {
                Assert.Equal(SetDescriptionResultEnum.VideoIncompatible, session.SetRemoteDescription(SdpType.offer,
                    SDP.ParseSDPDescription(VideoOffer((98, "H264/90000", "profile-level-id=42e01f")))));
            }
        }

        /// <summary>
        /// Our offer of an H.264 format without fmtp says packetization-mode=1, and their answer keeping it in
        /// Constrained Baseline is agreed: our format is Baseline, which covers it.
        /// </summary>
        [Fact]
        public void OurOfferOfH264WithoutFmtpSaysModeOne()
        {
            const string theirs = "packetization-mode=1;profile-level-id=42e01f";

            using (var session = VideoSession(Video(100, "H264/90000", null)))
            {
                var offer = session.CreateOffer(null);
                Assert.Equal("packetization-mode=1", SDP.ParseSDPDescription(offer.ToString()).Media.Single().MediaFormats[100].Fmtp);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, offer));

                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.answer,
                    SDP.ParseSDPDescription(VideoOffer((100, "H264/90000", theirs)))));
                Assert.Equal(theirs, session.VideoStream.GetSendingFormat().Fmtp);
            }
        }

        /// <summary>
        /// An answer that changes our H.264 format's configuration to mode 0 breaks RFC 6184 section 8.2.2, and
        /// SIPSorcery can't send mode 0: the format isn't agreed, so with nothing else the answer fails.
        /// </summary>
        [Fact]
        public void TheirAnswerInModeZeroIsNotAgreed()
        {
            using (var session = VideoSession(Video(100, "H264/90000", OUR_BASELINE)))
            {
                var offer = session.CreateOffer(null);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, offer));

                Assert.Equal(SetDescriptionResultEnum.VideoIncompatible, session.SetRemoteDescription(SdpType.answer,
                    SDP.ParseSDPDescription(VideoOffer((100, "H264/90000", "profile-level-id=42e01f")))));
            }
        }
    }
}
