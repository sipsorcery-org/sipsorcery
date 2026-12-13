//-----------------------------------------------------------------------------
// Filename: SdpAnswerFmtpUnitTest.cs
//
// Description: Whose fmtp an agreed format carries. Where a codec's fmtp is each
// side's own declaration (Opus, VP8, AV1, telephone-event), our answer and our
// offers have ours, with the offer's payload type, and what the far end asked
// for stays readable: the remote track's formats, the sending format and the
// formats-negotiated events have theirs. Where it isn't (H.264's configuration,
// RED's payload types), the answer keeps the offer's. S17 in section 1.6 of
// docs/sdp-negotiation-refactor.md.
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
    public class SdpAnswerFmtpUnitTest
    {
        /// <summary>The iPhone softphone's Opus: wideband at most.</summary>
        private const string OUR_OPUS = "minptime=10;useinbandfec=1;maxplaybackrate=16000;sprop-maxcapturerate=16000";

        /// <summary>The desktop softphone's Opus.</summary>
        private const string THEIR_OPUS = "minptime=10;useinbandfec=1";

        private const string SOFTPHONE_OFFER =
@"v=0
o=- 7300 7300 IN IP4 192.0.2.90
s=sipsorcery
c=IN IP4 192.0.2.90
t=0 0
m=audio 40000 RTP/AVP 111 0 101
a=rtpmap:111 OPUS/48000/2
a=fmtp:111 minptime=10;useinbandfec=1
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-15
a=sendrecv";

        private static RTPSession OpusSession(string fmtp = OUR_OPUS)
            => new RtpSessionBuilder().WithTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 111, "OPUS/48000/2", fmtp),
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
            })).Build();

        private static SDP Answer(RTPSession session, string offer)
        {
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(offer)));
            var answer = session.CreateAnswer(null);
            Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.answer, answer));

            // What goes on the wire, read back.
            return SDP.ParseSDPDescription(answer.ToString());
        }

        private static string Fmtp(IEnumerable<SDPAudioVideoMediaFormat> formats, int id)
            => formats.Single(x => x.ID == id).Fmtp;

        /// <summary>
        /// The desktop softphone's Opus offer, answered by a session whose own Opus asks for wideband: the answer
        /// says what we receive (RFC 7587 section 7.1), and the application still reads what they asked for.
        /// </summary>
        [Fact]
        public void OpusAnswerHasOurFmtpAndTheirsStaysReadable()
        {
            using (var session = OpusSession())
            {
                List<AudioFormat> negotiated = null;
                session.OnAudioFormatsNegotiated += formats => negotiated = formats;

                var answer = Answer(session, SOFTPHONE_OFFER);

                var audio = answer.Media.Single();
                Assert.Equal(OUR_OPUS, audio.MediaFormats[111].Fmtp);

                Assert.Equal(OUR_OPUS, Fmtp(session.AudioStream.LocalTrack.Capabilities, 111));
                Assert.Equal(THEIR_OPUS, Fmtp(session.AudioStream.RemoteTrack.Capabilities, 111));

                var sending = session.AudioStream.GetSendingFormat();
                Assert.Equal(111, sending.ID);
                Assert.Equal(THEIR_OPUS, sending.Fmtp);

                Assert.NotNull(negotiated);
                Assert.Equal(THEIR_OPUS, negotiated.Single(x => x.FormatID == 111).Parameters);
            }
        }

        /// <summary>
        /// An offer with Opus on another payload type, and no fmtp: the answer has the offer's payload type
        /// (RFC 3264 section 6.1) with our fmtp.
        /// </summary>
        [Fact]
        public void OpusOnTheOffersPayloadTypeWithOurFmtp()
        {
            const string offer =
@"v=0
o=- 7301 7301 IN IP4 192.0.2.91
s=-
c=IN IP4 192.0.2.91
t=0 0
m=audio 40002 RTP/AVP 96 0
a=rtpmap:96 opus/48000/2
a=rtpmap:0 PCMU/8000
a=sendrecv";

            using (var session = OpusSession())
            {
                var audio = Answer(session, offer).Media.Single();

                Assert.Equal(new[] { 96, 0 }, audio.MediaFormats.Keys.Where(x => x != 101).ToArray());
                Assert.Equal(OUR_OPUS, audio.MediaFormats[96].Fmtp);
                Assert.Null(session.AudioStream.GetSendingFormat().Fmtp);
            }
        }

        /// <summary>
        /// Our Opus has no fmtp and the offer's has one: the answer has none, the defaults (RFC 7587 section 6.1),
        /// rather than claiming the offer's parameters for us.
        /// </summary>
        [Fact]
        public void OpusOfOursWithoutFmtpAnswersWithout()
        {
            using (var session = OpusSession(fmtp: null))
            {
                var audio = Answer(session, SOFTPHONE_OFFER).Media.Single();

                Assert.True(string.IsNullOrEmpty(audio.MediaFormats[111].Fmtp));
                Assert.Equal(THEIR_OPUS, session.AudioStream.GetSendingFormat().Fmtp);
            }
        }

        /// <summary>
        /// Our offer, and an answer with the far end's Opus fmtp: our next offer keeps ours, and what we send
        /// follows theirs.
        /// </summary>
        [Fact]
        public void OurOfferKeepsOurFmtpAfterTheirAnswer()
        {
            const string answer =
@"v=0
o=- 7400 7400 IN IP4 192.0.2.90
s=sipsorcery
c=IN IP4 192.0.2.90
t=0 0
m=audio 40000 RTP/AVP 111 101
a=rtpmap:111 OPUS/48000/2
a=fmtp:111 minptime=10;useinbandfec=1
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-15
a=sendrecv";

            using (var session = OpusSession())
            {
                var offer = session.CreateOffer(null);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetLocalDescription(SdpType.offer, offer));
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.answer, SDP.ParseSDPDescription(answer)));

                Assert.Equal(OUR_OPUS, Fmtp(session.AudioStream.LocalTrack.Capabilities, 111));
                Assert.Equal("0-16", Fmtp(session.AudioStream.LocalTrack.Capabilities, 101));
                Assert.Equal(THEIR_OPUS, session.AudioStream.GetSendingFormat().Fmtp);

                var reoffer = SDP.ParseSDPDescription(session.CreateOffer(null).ToString()).Media.Single();
                Assert.Equal(OUR_OPUS, reoffer.MediaFormats[111].Fmtp);
                Assert.Equal("0-16", reoffer.MediaFormats[101].Fmtp);
            }
        }

        /// <summary>
        /// telephone-event's list is the events the side that wrote it supports (RFC 4733 section 7.1.1), so the
        /// answer has ours, also on an offer's event format at another clock rate.
        /// </summary>
        [Fact]
        public void TelephoneEventAnswerHasOurEvents()
        {
            const string offer =
@"v=0
o=- 7302 7302 IN IP4 192.0.2.92
s=-
c=IN IP4 192.0.2.92
t=0 0
m=audio 40004 RTP/AVP 111 110
a=rtpmap:111 opus/48000/2
a=rtpmap:110 telephone-event/48000
a=fmtp:110 0-15
a=sendrecv";

            using (var session = OpusSession())
            {
                var audio = Answer(session, offer).Media.Single();

                Assert.Equal("telephone-event/48000", audio.MediaFormats[110].Rtpmap);
                Assert.Equal("0-16", audio.MediaFormats[110].Fmtp);
                Assert.Equal(110, session.AudioStream.NegotiatedRtpEventPayloadID);
            }
        }

        /// <summary>
        /// H.264's profile-level-id and packetization-mode are used symmetrically, and an answer can't reuse an
        /// offer's payload type with another configuration (RFC 6184 section 8.2.2): the answer keeps the offer's.
        /// </summary>
        [Fact]
        public void H264AnswerKeepsTheOffersFmtp()
        {
            const string theirs = "profile-level-id=42e01f;level-asymmetry-allowed=1;packetization-mode=1";
            const string offer =
@"v=0
o=- 7303 7303 IN IP4 192.0.2.93
s=-
c=IN IP4 192.0.2.93
t=0 0
m=video 40006 RTP/AVP 102
a=rtpmap:102 H264/90000
a=fmtp:102 " + theirs + @"
a=sendrecv";

            var session = new RtpSessionBuilder().WithTrack(new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264/90000", "packetization-mode=1;profile-level-id=42e01f"),
            })).Build();

            using (session)
            {
                var video = Answer(session, offer).Media.Single();

                Assert.Equal(theirs, video.MediaFormats[102].Fmtp);
            }
        }

        /// <summary>
        /// RED's fmtp names payload types of the m-line (RFC 2198 section 5), which in an answer are the offer's:
        /// the answer keeps the offer's.
        /// </summary>
        [Fact]
        public void TextRedAnswerKeepsTheOffersFmtp()
        {
            const string offer =
@"v=0
o=- 7304 7304 IN IP4 192.0.2.94
s=-
c=IN IP4 192.0.2.94
t=0 0
m=text 40008 RTP/AVP 100 101
a=rtpmap:100 t140/1000
a=rtpmap:101 red/1000
a=fmtp:101 100/100/100
a=sendrecv";

            var session = new RtpSessionBuilder().WithTrack(new MediaStreamTrack(SDPMediaTypesEnum.text, false, new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000),
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 99, "red/1000", "98/98/98"),
            })).Build();

            using (session)
            {
                var text = Answer(session, offer).Media.Single();

                Assert.Equal("100/100/100", text.MediaFormats[101].Fmtp);
            }
        }

        /// <summary>
        /// A WebRTC answer to Chrome's Opus: ours.
        /// </summary>
        [Fact]
        public void WebRtcOpusAnswerHasOurFmtp()
        {
            var pc = new RTCPeerConnection();
            pc.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.audio, 111, "opus/48000/2", OUR_OPUS),
            }));

            using (pc)
            {
                var offer = new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = Golden.SdpCorpus.ChromeOffer };
                Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(offer));

                var audio = SDP.ParseSDPDescription(pc.createAnswer().sdp).Media.First(x => x.Media == SDPMediaTypesEnum.audio);

                Assert.Equal(OUR_OPUS, audio.MediaFormats[111].Fmtp);
                Assert.Equal(THEIR_OPUS, pc.AudioStream.GetSendingFormat().Fmtp);
            }
        }

        /// <summary>
        /// Which codecs' fmtp is each side's own.
        /// </summary>
        [Theory]
        [InlineData(SDPMediaTypesEnum.audio, "opus/48000/2", true)]
        [InlineData(SDPMediaTypesEnum.audio, "OPUS/48000/2", true)]
        [InlineData(SDPMediaTypesEnum.audio, "telephone-event/8000", true)]
        [InlineData(SDPMediaTypesEnum.audio, "telephone-event/48000", true)]
        [InlineData(SDPMediaTypesEnum.video, "VP8/90000", true)]
        [InlineData(SDPMediaTypesEnum.video, "AV1/90000", true)]
        [InlineData(SDPMediaTypesEnum.video, "H264/90000", false)]
        [InlineData(SDPMediaTypesEnum.video, "H265/90000", false)]
        [InlineData(SDPMediaTypesEnum.video, "VP9/90000", false)]
        [InlineData(SDPMediaTypesEnum.video, "red/90000", false)]
        [InlineData(SDPMediaTypesEnum.video, "rtx/90000", false)]
        [InlineData(SDPMediaTypesEnum.video, "ulpfec/90000", false)]
        [InlineData(SDPMediaTypesEnum.audio, "red/48000/2", false)]
        [InlineData(SDPMediaTypesEnum.audio, "G729/8000", false)]
        [InlineData(SDPMediaTypesEnum.text, "t140/1000", false)]
        public void FmtpIsEachSidesOwn(SDPMediaTypesEnum kind, string rtpmap, bool expected)
        {
            Assert.Equal(expected, SdpNegotiator.IsFmtpEachSidesOwn(new SDPAudioVideoMediaFormat(kind, 100, rtpmap)));
        }
    }
}
