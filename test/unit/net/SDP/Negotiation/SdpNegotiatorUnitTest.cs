//-----------------------------------------------------------------------------
// Filename: SdpNegotiatorUnitTest.cs
//
// Description: Table tests for SdpNegotiator (step 2 of
// docs/sdp-negotiation-refactor.md): a remote SDP and our streams in, the
// negotiation result out, with no session and no sockets. Shadow mode checks the
// negotiator against the session for every other test that sets a remote
// description; these pin what it decides on its own.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using SIPSorcery.Net.UnitTests.Golden;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class SdpNegotiatorUnitTest
    {
        private const string KEY = "inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR";

        private static RtpSessionConfig Config(RtpSecureMediaOptionEnum security = RtpSecureMediaOptionEnum.None)
            => new RtpSessionConfig { RtpSecureMediaOption = security };

        private static AudioStream Audio(RtpSessionConfig config, MediaStreamStatusEnum status = MediaStreamStatusEnum.SendRecv, int index = 0)
            => new AudioStream(config, index)
            {
                LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA),
                    new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.G722),
                }, status),
            };

        private static VideoStream Video(RtpSessionConfig config)
            => new VideoStream(config, 0)
            {
                LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000),
                }),
            };

        private static TextStream Text(RtpSessionConfig config)
            => new TextStream(config, 0)
            {
                LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.text, false, new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000),
                }),
            };

        private static SdpNegotiationResult Negotiate(SdpType type, string sdp, RtpSessionConfig config,
            IEnumerable<MediaStream> audio, IEnumerable<MediaStream> video = null, IEnumerable<MediaStream> text = null)
        {
            var snapshot = SdpNegotiationSnapshot.Take(config,
                new[] { SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80 },
                audio, video ?? new MediaStream[0], text ?? new MediaStream[0], new RtpFecPayloadTypes());

            return SdpNegotiator.Negotiate(type, SDP.ParseSDPDescription(sdp), snapshot);
        }

        private static string Ids(IEnumerable<SDPAudioVideoMediaFormat> formats)
            => string.Join(" ", formats.Select(x => $"{x.ID}:{x.Name()}"));

        private static readonly Dictionary<string, string> Rtpmaps = new Dictionary<string, string>
        {
            { "0", "PCMU/8000" },
            { "3", "GSM/8000" },
            { "8", "PCMA/8000" },
            { "9", "G722/8000" },
            { "96", "telephone-event/8000" },
            { "101", "telephone-event/8000" },
        };

        /// <summary>An audio offer or answer from 192.0.2.10, with an rtpmap for each format.</summary>
        private static string AudioOffer(string extra = "", string transport = "RTP/AVP", string formats = "9 8 101", string address = "192.0.2.10")
        {
            var rtpmaps = string.Join("\n", formats.Split(' ').Select(id => $"a=rtpmap:{id} {Rtpmaps[id]}"));

            return $"v=0\no=- 1 1 IN IP4 {address}\ns=-\nc=IN IP4 {address}\nt=0 0\n" +
                $"m=audio 49170 {transport} {formats}\n{rtpmaps}\n{extra}".TrimEnd();
        }

        [Fact]
        public void RemoteOfferAgreesFormatsInTheOfferersOrder()
        {
            var config = Config();
            var result = Negotiate(SdpType.offer, AudioOffer(), config, new[] { Audio(config) });

            Assert.True(result.Succeeded, result.FailureReason);
            var media = Assert.Single(result.Media);
            Assert.Equal("9:G722 8:PCMA 101:telephone-event", Ids(media.RemoteFormats));
            Assert.Equal("9:G722 8:PCMA 101:telephone-event", Ids(media.LocalFormats));
            Assert.Equal(101, media.NegotiatedRtpEventPayloadID);
            Assert.Equal(0, media.OfferedRtpEventPayloadID);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, media.LocalStatus);
            Assert.Equal("192.0.2.10:49170", media.DestinationEndPoint.ToString());
            Assert.Equal("192.0.2.10:49171", media.ControlDestinationEndPoint.ToString());
            Assert.False(media.Declined);
            Assert.False(media.CreatesLocalTrack);
        }

        [Fact]
        public void TelephoneEventTakesTheOfferersPayloadId()
        {
            var config = Config();
            var result = Negotiate(SdpType.offer, AudioOffer(formats: "8 96"), config, new[] { Audio(config) });

            var media = Assert.Single(result.Media);
            Assert.Equal("8:PCMA 96:telephone-event", Ids(media.LocalFormats));
            Assert.Equal(96, media.NegotiatedRtpEventPayloadID);
        }

        [Fact]
        public void OfferWithoutTelephoneEventKeepsOurs()
        {
            // RFC 3264 section 6.1: an answer may list a format the offer didn't.
            var config = Config();
            var result = Negotiate(SdpType.offer, AudioOffer(formats: "8"), config, new[] { Audio(config) });

            var media = Assert.Single(result.Media);
            Assert.Equal("8:PCMA", Ids(media.RemoteFormats));
            Assert.Equal("8:PCMA 101:telephone-event", Ids(media.LocalFormats));
            Assert.Equal(101, media.NegotiatedRtpEventPayloadID);
        }

        [Fact]
        public void NoDtmfSupportDropsTelephoneEvent()
        {
            var config = Config();
            var audio = Audio(config);
            audio.LocalTrack.NoDtmfSupport = true;

            var media = Assert.Single(Negotiate(SdpType.offer, AudioOffer(), config, new[] { audio }).Media);

            Assert.Equal("9:G722 8:PCMA", Ids(media.LocalFormats));
            Assert.Equal(0, media.NegotiatedRtpEventPayloadID);
        }

        [Fact]
        public void RemoteAnswerIsOrderedByOurOfferAndKeepsTheOfferedEventId()
        {
            // We offered PCMU, PCMA, G722 and telephone-event 101; the answer picks PCMA and G722 and
            // puts telephone-event on 96.
            var config = Config();
            var result = Negotiate(SdpType.answer, AudioOffer(formats: "9 8 96"), config, new[] { Audio(config) });

            var media = Assert.Single(result.Media);
            Assert.Equal("8:PCMA 9:G722 96:telephone-event", Ids(media.RemoteFormats));
            Assert.Equal(96, media.NegotiatedRtpEventPayloadID);
            Assert.Equal(101, media.OfferedRtpEventPayloadID);
        }

        [Fact]
        public void SendOnlyOfferIsAnsweredRecvOnlyAndTheDirectionRemembered()
        {
            var config = Config();
            var media = Assert.Single(Negotiate(SdpType.offer, AudioOffer("a=sendonly"), config, new[] { Audio(config) }).Media);

            Assert.Equal(MediaStreamStatusEnum.SendOnly, media.RemoteStatus);
            Assert.Equal(MediaStreamStatusEnum.RecvOnly, media.LocalStatus);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, media.LocalStatusBeforeAnswer);
        }

        [Fact]
        public void OfferAfterAHoldIsAnsweredFromTheDirectionBeforeIt()
        {
            var config = Config();
            var audio = Audio(config);
            audio.LocalTrack.NarrowStreamStatusForAnswer(MediaStreamStatusEnum.RecvOnly);

            var media = Assert.Single(Negotiate(SdpType.offer, AudioOffer("a=sendrecv"), config, new[] { audio }).Media);

            Assert.Equal(MediaStreamStatusEnum.SendRecv, media.LocalStatus);
            Assert.Null(media.LocalStatusBeforeAnswer);
        }

        [Fact]
        public void UnreachableAddressMakesTheStreamInactive()
        {
            var config = Config();
            var media = Assert.Single(Negotiate(SdpType.offer, AudioOffer(address: "0.0.0.0"), config, new[] { Audio(config) }).Media);

            Assert.Equal(MediaStreamStatusEnum.Inactive, media.LocalStatus);
            Assert.True(media.CloseRtcp);
            Assert.Null(media.ControlDestinationEndPoint);
        }

        [Fact]
        public void PortZeroDeclinesOneStream()
        {
            // RFC 3264 section 6: the video line is declined and the audio goes ahead.
            var config = Config();
            var video = Video(config);
            var sdp = AudioOffer() + "\nm=video 0 RTP/AVP 96\na=rtpmap:96 VP8/90000";

            var result = Negotiate(SdpType.answer, sdp, config, new[] { Audio(config) }, new[] { video });

            Assert.True(result.Succeeded, result.FailureReason);
            var declined = result.Media.Single(x => x.Kind == SDPMediaTypesEnum.video);
            Assert.True(declined.Declined);
            Assert.True(declined.CloseRtcp);
            Assert.Equal(MediaStreamStatusEnum.Inactive, declined.LocalStatus);
            Assert.Equal(MediaStreamStatusEnum.Inactive, declined.RemoteStatus);
            Assert.Equal("96:VP8", Ids(declined.LocalFormats));
            Assert.Null(declined.Fec);
        }

        [Fact]
        public void AnswerLeavingOutAStreamDeclinesIt()
        {
            var config = Config();
            var text = Text(config);

            var result = Negotiate(SdpType.answer, AudioOffer(), config, new[] { Audio(config) }, text: new[] { text });

            Assert.True(result.Succeeded, result.FailureReason);
            Assert.Same(text, Assert.Single(result.Omitted).Stream);
        }

        [Fact]
        public void SecondAudioLineGetsANewInactiveStream()
        {
            var config = Config();
            var sdp = AudioOffer() + "\nm=audio 49180 RTP/AVP 0\na=rtpmap:0 PCMU/8000";

            var result = Negotiate(SdpType.offer, sdp, config, new[] { Audio(config) });

            Assert.True(result.Succeeded, result.FailureReason);
            var second = result.Media[1];
            Assert.Null(second.Stream);
            Assert.True(second.CreatesLocalTrack);
            Assert.Equal(1, second.StreamIndex);
            Assert.Equal(MediaStreamStatusEnum.Inactive, second.LocalStatus);
            Assert.Equal("0:PCMU 101:telephone-event", Ids(second.LocalFormats));
        }

        [Theory]
        [InlineData("3", SetDescriptionResultEnum.AudioIncompatible)]
        [InlineData("101", SetDescriptionResultEnum.AudioIncompatible)]
        public void NoCodecInCommonFails(string formats, SetDescriptionResultEnum expected)
        {
            var config = Config();
            var result = Negotiate(SdpType.offer, AudioOffer(formats: formats), config, new[] { Audio(config) });

            Assert.Equal(expected, result.Result);
            Assert.Empty(result.Media);
        }

        [Fact]
        public void OnlyLineOfAKindWeDontHaveFails()
        {
            var config = Config();
            var sdp = "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\nm=video 5000 RTP/AVP 96\na=rtpmap:96 VP8/90000";

            Assert.Equal(SetDescriptionResultEnum.NoMatchingMediaType, Negotiate(SdpType.offer, sdp, config, new[] { Audio(config) }).Result);
        }

        [Fact]
        public void BestEffortSdesTakesSrtpWhenOfferedCrypto()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoBestEffort);
            var media = Assert.Single(Negotiate(SdpType.offer, AudioOffer($"a=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}"), config, new[] { Audio(config) }).Media);

            Assert.Equal(SdpCryptoMode.Srtp, media.Crypto.Mode);
            Assert.False(media.Crypto.UsesSecureProfile);
            Assert.True(media.Crypto.TakesRemoteKeys);
            Assert.False(media.Crypto.NegotiationComplete);
        }

        [Fact]
        public void BestEffortSdesTakesPlainRtpWithoutCrypto()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoBestEffort);
            var media = Assert.Single(Negotiate(SdpType.offer, AudioOffer(), config, new[] { Audio(config) }).Media);

            Assert.Equal(SdpCryptoMode.PlainRtp, media.Crypto.Mode);
            Assert.Null(media.Crypto.NegotiationComplete);
        }

        [Theory]
        [InlineData(RtpSecureMediaOptionEnum.SdpCryptoBestEffort, "RTP/SAVP", "")]
        [InlineData(RtpSecureMediaOptionEnum.SdpCryptoNegotiation, "RTP/AVP", "a=crypto:1 AES_CM_128_HMAC_SHA1_80 " + KEY)]
        [InlineData(RtpSecureMediaOptionEnum.SdpCryptoNegotiation, "RTP/SAVP", "")]
        public void SdesWithoutUsableCryptoFails(RtpSecureMediaOptionEnum security, string transport, string crypto)
        {
            var config = Config(security);
            var result = Negotiate(SdpType.offer, AudioOffer(crypto, transport), config, new[] { Audio(config) });

            Assert.Equal(SetDescriptionResultEnum.CryptoNegotiationFailed, result.Result);
        }

        [Fact]
        public void ConnectionAddressThatIsntAnAddressIsAResult()
        {
            var config = Config();
            var sdp = AudioOffer().Replace("c=IN IP4 192.0.2.10", "c=IN IP4 not.an.address");

            Assert.Equal(SetDescriptionResultEnum.Error, Negotiate(SdpType.offer, sdp, config, new[] { Audio(config) }).Result);
        }

        [Fact]
        public void NegotiatingChangesNothing()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoBestEffort);
            var audio = Audio(config);
            var video = Video(config);
            var formatsBefore = Ids(audio.LocalTrack.Capabilities);
            var sdp = AudioOffer($"a=sendonly\na=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}") + "\nm=video 0 RTP/AVP 96\na=rtpmap:96 VP8/90000";

            var result = Negotiate(SdpType.offer, sdp, config, new[] { audio }, new[] { video });

            Assert.True(result.Succeeded, result.FailureReason);
            Assert.Equal(formatsBefore, Ids(audio.LocalTrack.Capabilities));
            Assert.Equal(MediaStreamStatusEnum.SendRecv, audio.LocalTrack.StreamStatus);
            Assert.Null(audio.LocalTrack.StreamStatusBeforeAnswer);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, video.LocalTrack.StreamStatus);
            Assert.Null(audio.RemoteTrack);
            Assert.Null(video.RemoteTrack);
            Assert.Null(audio.DestinationEndPoint);
            Assert.Null(audio.CurrentSrtpHandler);
            Assert.False(audio.IsPlainRtpAgreed);
        }

        /// <summary>
        /// Shadow mode is on for the whole test project, and the comparison it makes finds a decision the
        /// session didn't make.
        /// </summary>
        [Fact]
        public void ShadowComparisonFindsADisagreement()
        {
            Assert.True(SdpNegotiatorShadow.Enabled);

            var session = RTPSessionSdpGoldenUnitTest.CreateSession(RTPSessionSdpGoldenUnitTest.SipSession.AudioOnly);
            try
            {
                var remote = SDP.ParseSDPDescription(SdpCorpus.AsteriskHoldOffer);
                var prediction = SdpNegotiatorShadow.Predict(session.TakeNegotiationSnapshot, SdpType.offer, remote);

                var result = session.SetRemoteDescription(SdpType.offer, remote);

                Assert.Equal(SetDescriptionResultEnum.OK, result);
                Assert.Null(session.NegotiatorMismatches);
                Assert.Empty(SdpNegotiatorShadow.Compare(prediction, result, session.AudioStreamList, session.VideoStreamList, session.TextStreamList));

                prediction.Result.Media[0].LocalStatus = MediaStreamStatusEnum.SendRecv;
                var diff = Assert.Single(SdpNegotiatorShadow.Compare(prediction, result, session.AudioStreamList, session.VideoStreamList, session.TextStreamList));
                Assert.Contains("direction: negotiator SendRecv, session RecvOnly", diff);

                Assert.Contains("result: negotiator OK",
                    Assert.Single(SdpNegotiatorShadow.Compare(prediction, SetDescriptionResultEnum.AudioIncompatible, session.AudioStreamList, session.VideoStreamList, session.TextStreamList)));
            }
            finally
            {
                session.Close(null);
            }
        }
    }
}
