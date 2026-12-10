//-----------------------------------------------------------------------------
// Filename: RTPSessionRenegotiationFormatsUnitTest.cs
//
// Description: Unit tests for the formats a session is left with across
// renegotiations: an offer that can't be used leaves the call's formats as they
// were, each offer is negotiated against what the track supports rather than
// what the last exchange agreed, and audio and text send with the format the
// latest exchange agreed. From issue 1789.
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
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTPSessionRenegotiationFormatsUnitTest
    {
        private const string AUDIO_PCMU_PCMA_OFFER =
@"v=0
o=- 1000 {0} IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 42702 RTP/AVP 0 8
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=sendrecv";

        private const string AUDIO_PCMA_OFFER =
@"v=0
o=- 1000 {0} IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 42702 RTP/AVP 8
a=rtpmap:8 PCMA/8000
a=sendrecv";

        private const string AUDIO_OPUS_OFFER =
@"v=0
o=- 1000 {0} IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=audio 42702 RTP/AVP 96
a=rtpmap:96 opus/48000/2
a=sendrecv";

        private const string VIDEO_VP8_OFFER =
@"v=0
o=- 1000 {0} IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=video 42704 RTP/AVP 96
a=rtpmap:96 VP8/90000
a=sendrecv";

        private const string VIDEO_H264_OFFER =
@"v=0
o=- 1000 {0} IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=video 42704 RTP/AVP 100
a=rtpmap:100 H264/90000
a=fmtp:100 packetization-mode=1
a=sendrecv";

        private const string TEXT_T140_OFFER =
@"v=0
o=- 1000 {0} IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=text 42706 RTP/AVP 98
a=rtpmap:98 t140/1000
a=sendrecv";

        private const string TEXT_UNKNOWN_OFFER =
@"v=0
o=- 1000 {0} IN IP4 127.0.0.1
s=-
c=IN IP4 127.0.0.1
t=0 0
m=text 42706 RTP/AVP 99
a=rtpmap:99 x-unknown/1000
a=sendrecv";

        private readonly Microsoft.Extensions.Logging.ILogger logger = null;

        public RTPSessionRenegotiationFormatsUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// A call is up with PCMU and PCMA, and a re-INVITE offers opus alone. The re-INVITE is rejected, and the
        /// call keeps its codecs: RTP with PCMU is still taken, and the first offer is accepted again (RFC 3261
        /// section 14.1). The re-INVITE used to leave the audio track with no codec.
        /// </summary>
        [Fact]
        public void RejectedAudioReofferLeavesTheCallsCodecs()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var session = new RtpSessionBuilder().WithTrack(CreateTrack(SDPMediaTypesEnum.audio,
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA))).Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(AUDIO_PCMU_PCMA_OFFER, 0)));
                var remoteDescription = session.RemoteDescription;
                var remoteTrack = session.AudioStream.RemoteTrack;

                Assert.Equal(SetDescriptionResultEnum.AudioIncompatible, session.SetRemoteDescription(SdpType.offer, Offer(AUDIO_OPUS_OFFER, 1)));

                Assert.Same(remoteDescription, session.RemoteDescription);
                Assert.Same(remoteTrack, session.AudioStream.RemoteTrack);
                Assert.True(session.AudioStream.LocalTrack.IsPayloadIDMatch(0));
                Assert.True(session.AudioStream.LocalTrack.IsPayloadIDMatch(8));

                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(AUDIO_PCMU_PCMA_OFFER, 2)));
                Assert.Equal(new[] { 0, 8 }, AudioCodecIDs(session.AudioStream.LocalTrack));
            }
        }

        /// <summary>
        /// The same for video: a re-offer with H264 alone to a VP8 call is rejected and leaves VP8.
        /// </summary>
        [Fact]
        public void RejectedVideoReofferLeavesTheCallsCodecs()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var session = new RtpSessionBuilder().WithTrack(CreateTrack(SDPMediaTypesEnum.video,
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000))).Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(VIDEO_VP8_OFFER, 0)));

                Assert.Equal(SetDescriptionResultEnum.VideoIncompatible, session.SetRemoteDescription(SdpType.offer, Offer(VIDEO_H264_OFFER, 1)));

                Assert.True(session.VideoStream.LocalTrack.IsPayloadIDMatch(96));
                Assert.NotNull(session.VideoStream.RemoteTrack);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(VIDEO_VP8_OFFER, 2)));
            }
        }

        /// <summary>
        /// The same for text: a re-offer with no format in common is rejected and leaves t140.
        /// </summary>
        [Fact]
        public void RejectedTextReofferLeavesTheCallsFormats()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var session = new RtpSessionBuilder().WithTrack(CreateTrack(SDPMediaTypesEnum.text,
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000))).Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(TEXT_T140_OFFER, 0)));

                Assert.Equal(SetDescriptionResultEnum.TextIncompatible, session.SetRemoteDescription(SdpType.offer, Offer(TEXT_UNKNOWN_OFFER, 1)));

                Assert.True(session.TextStream.LocalTrack.IsPayloadIDMatch(98));
                Assert.NotNull(session.TextStream.RemoteTrack);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(TEXT_T140_OFFER, 2)));
            }
        }

        /// <summary>
        /// A re-offer is negotiated against the formats the track supports, not just the ones the last exchange
        /// agreed: a call set up with PCMU alone takes a re-INVITE with PCMA alone, and then one with both. Each
        /// re-offer used to be matched against what the one before agreed, so the PCMA re-INVITE was rejected.
        /// </summary>
        [Fact]
        public void ReofferIsNegotiatedAgainstTheSupportedFormats()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var session = new RtpSessionBuilder().WithTrack(CreateTrack(SDPMediaTypesEnum.audio,
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA))).Build())
            {
                var pcmuOffer = Offer(AUDIO_PCMU_PCMA_OFFER, 0);
                pcmuOffer.Media[0].MediaFormats.Remove(8);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, pcmuOffer));
                Assert.Equal(new[] { 0 }, AudioCodecIDs(session.AudioStream.LocalTrack));

                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(AUDIO_PCMA_OFFER, 1)));
                Assert.Equal(new[] { 8 }, AudioCodecIDs(session.AudioStream.LocalTrack));

                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(AUDIO_PCMU_PCMA_OFFER, 2)));
                Assert.Equal(new[] { 0, 8 }, AudioCodecIDs(session.AudioStream.LocalTrack));

                var answer = session.CreateAnswer(null);
                Assert.Equal(new[] { 0, 8 }, answer.Media.Single().MediaFormats.Keys.Where(id => id != 101));
            }
        }

        /// <summary>
        /// Audio sends with the codec the latest exchange agreed (RFC 3264 section 7). It used to pick its send
        /// format on the first send and keep it, so after a re-INVITE that moved the call from PCMU to PCMA it went
        /// on sending PCMU.
        /// </summary>
        [Fact]
        public void AudioSendFormatFollowsTheLatestExchange()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var session = new RtpSessionBuilder().WithTrack(CreateTrack(SDPMediaTypesEnum.audio,
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA))).Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(AUDIO_PCMU_PCMA_OFFER, 0)));
                session.AudioStream.SendAudio(160, new byte[160]);
                Assert.Equal(0, session.AudioStream.NegotiatedFormat.ID);

                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(AUDIO_PCMA_OFFER, 1)));
                session.AudioStream.SendAudio(160, new byte[160]);
                Assert.Equal(8, session.AudioStream.NegotiatedFormat.ID);
            }
        }

        /// <summary>
        /// The same for text, after a re-offer that moves t140 to another payload type.
        /// </summary>
        [Fact]
        public void TextSendFormatFollowsTheLatestExchange()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            using (var session = new RtpSessionBuilder().WithTrack(CreateTrack(SDPMediaTypesEnum.text,
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000))).Build())
            {
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, Offer(TEXT_T140_OFFER, 0)));
                session.TextStream.SendText(new byte[] { 0x41 });
                Assert.Equal(98, session.TextStream.NegotiatedFormat.ID);

                var reoffer = Offer(TEXT_T140_OFFER.Replace(" 98", " 100").Replace(":98 ", ":100 "), 1);
                Assert.Equal(SetDescriptionResultEnum.OK, session.SetRemoteDescription(SdpType.offer, reoffer));
                session.TextStream.SendText(new byte[] { 0x42 });
                Assert.Equal(100, session.TextStream.NegotiatedFormat.ID);
            }
        }

        private static MediaStreamTrack CreateTrack(SDPMediaTypesEnum kind, params SDPAudioVideoMediaFormat[] formats)
            => new MediaStreamTrack(kind, false, formats.ToList());

        private static SDP Offer(string template, int version)
            => SDP.ParseSDPDescription(string.Format(template, version));

        private static IEnumerable<int> AudioCodecIDs(MediaStreamTrack track)
            => track.Capabilities
                .Where(x => !string.Equals(x.Name(), SDP.TELEPHONE_EVENT_ATTRIBUTE, System.StringComparison.OrdinalIgnoreCase))
                .Select(x => x.ID);
    }
}
