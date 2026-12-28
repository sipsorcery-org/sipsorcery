//-----------------------------------------------------------------------------
// Filename: SdpNegotiatorUnitTest.cs
//
// Description: Table tests for SdpNegotiator (steps 2, 3 and 5 of
// docs/sdp-negotiation-refactor.md): a remote SDP and our streams in, the
// negotiation result out, with no session and no sockets. Every other test that
// sets a remote description goes through the negotiator too; these pin what it
// decides on its own.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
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

        private static readonly SDPSecurityDescription.CryptoSuites[] BothSuites =
        {
            SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80,
            SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32,
        };

        private static SdpNegotiationResult Negotiate(SdpType type, string sdp, RtpSessionConfig config,
            IEnumerable<MediaStream> audio, IEnumerable<MediaStream> video = null, IEnumerable<MediaStream> text = null,
            IEnumerable<SDPSecurityDescription.CryptoSuites> suites = null, bool webRtc = false)
        {
            var snapshot = SdpNegotiationSnapshot.TakeSnapshot(config,
                suites ?? new[] { SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80 },
                audio.Concat(video ?? new MediaStream[0]).Concat(text ?? new MediaStream[0]), new RtpFecPayloadTypes(), webRtc);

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
            { "102", "telephone-event/48000" },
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
        public void RemoteAnswerIsOrderedByTheAnswerAndKeepsTheOfferedEventId()
        {
            // We offered PCMU, PCMA, G722 and telephone-event 101; the answer picks G722 then PCMA and
            // puts telephone-event on 96. We send the answer's first (RFC 3264 section 7).
            var config = Config();
            var result = Negotiate(SdpType.answer, AudioOffer(formats: "9 8 96"), config, new[] { Audio(config) });

            var media = Assert.Single(result.Media);
            Assert.Equal("9:G722 8:PCMA 96:telephone-event", Ids(media.RemoteFormats));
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

            // The remote track keeps the remote party's formats; only the local track gets telephone-event.
            Assert.Equal("0:PCMU", Ids(second.RemoteFormats));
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
        /// An audio stream whose SDES keys are agreed: their offer's AES_CM_128_HMAC_SHA1_80 line, tag 1, and
        /// our answer's.
        /// </summary>
        private static AudioStream SdesAudio(RtpSessionConfig config)
        {
            var audio = Audio(config);
            var handler = audio.GetOrCreateSrtpHandler();
            handler.SetupRemote(new List<SDPSecurityDescription> { SDPSecurityDescription.Parse($"a=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}") }, SdpType.offer);
            handler.SetupLocal(new List<SDPSecurityDescription> { SDPSecurityDescription.CreateNew(1, SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80) }, SdpType.answer);
            Assert.True(handler.IsNegotiationComplete);
            return audio;
        }

        [Fact]
        public void SdesReofferWithTheSameKeysKeepsThem()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoNegotiation);
            var sdp = AudioOffer($"a=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}", "RTP/SAVP");

            var media = Assert.Single(Negotiate(SdpType.offer, sdp, config, new[] { SdesAudio(config) }, suites: BothSuites).Media);

            Assert.False(media.Crypto.TakesRemoteKeys);
            Assert.True(media.Crypto.NegotiationComplete);
        }

        /// <summary>
        /// RFC 4568 section 7.1.4: a re-offer may change keys, and suite. One with new keys on the other suite
        /// only, and no line for the one agreed, is new keys (it failed with Error until step 3).
        /// </summary>
        [Fact]
        public void SdesReofferOnTheOtherSuiteTakesNewKeys()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoNegotiation);
            var sdp = AudioOffer("a=crypto:2 AES_CM_128_HMAC_SHA1_32 inline:QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNk", "RTP/SAVP");

            var result = Negotiate(SdpType.offer, sdp, config, new[] { SdesAudio(config) }, suites: BothSuites);

            Assert.True(result.Succeeded, result.FailureReason);
            var media = Assert.Single(result.Media);
            Assert.True(media.Crypto.TakesRemoteKeys);
            Assert.False(media.Crypto.NegotiationComplete);
        }

        [Fact]
        public void SdesAnswerComesWithItsContexts()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoNegotiation);
            var audio = Audio(config);
            audio.GetOrCreateSrtpHandler().SetupLocal(new List<SDPSecurityDescription>
            {
                SDPSecurityDescription.CreateNew(1, SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80),
                SDPSecurityDescription.CreateNew(2, SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32),
            }, SdpType.offer);

            var result = Negotiate(SdpType.answer, AudioOffer($"a=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}", "RTP/SAVP"), config, new[] { audio }, suites: BothSuites);

            Assert.True(result.Succeeded, result.FailureReason);
            var crypto = Assert.Single(result.Media).Crypto;
            Assert.True(crypto.TakesRemoteKeys);
            Assert.True(crypto.NegotiationComplete);
            Assert.Equal(1u, crypto.Local.Tag);
            Assert.NotNull(crypto.Context);
            Assert.False(audio.CurrentSrtpHandler.IsNegotiationComplete);
        }

        [Fact]
        public void SdesAnswerWithAnotherTagFails()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoNegotiation);
            var audio = Audio(config);
            audio.GetOrCreateSrtpHandler().SetupLocal(new List<SDPSecurityDescription>
            {
                SDPSecurityDescription.CreateNew(1, SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80),
            }, SdpType.offer);

            var result = Negotiate(SdpType.answer, AudioOffer($"a=crypto:2 AES_CM_128_HMAC_SHA1_80 {KEY}", "RTP/SAVP"), config, new[] { audio });

            Assert.Equal(SetDescriptionResultEnum.CryptoNegotiationFailed, result.Result);
        }

        /// <summary>
        /// An answer with crypto to an offer of ours that had none can't have accepted a line of ours
        /// (it was Error until step 3).
        /// </summary>
        [Fact]
        public void SdesAnswerToAnOfferWithoutCryptoFails()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoBestEffort);
            var result = Negotiate(SdpType.answer, AudioOffer($"a=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}", "RTP/SAVP"), config, new[] { Audio(config) });

            Assert.Equal(SetDescriptionResultEnum.CryptoNegotiationFailed, result.Result);
        }

        /// <summary>
        /// With ICE (multiplexed media) a renegotiation leaves the destination ICE chose alone.
        /// </summary>
        [Fact]
        public void MultiplexedRenegotiationKeepsTheDestination()
        {
            var config = Config();
            config.IsMediaMultiplexed = true;
            config.IsRtcpMultiplexed = true;
            var audio = Audio(config);
            audio.DestinationEndPoint = new System.Net.IPEndPoint(System.Net.IPAddress.Parse("198.51.100.1"), 5000);

            var media = Assert.Single(Negotiate(SdpType.offer, AudioOffer(), config, new[] { audio }).Media);

            Assert.Null(media.DestinationEndPoint);
            Assert.Null(media.ControlDestinationEndPoint);
        }

        // ---------------------------------------------------------------
        // Step 5: an offer's m-line we can't take is rejected on its own,
        // SDP the parser couldn't read is rejected whole, telephone-event
        // at the codec's clock rate, and a WebRTC answer checked against
        // our offer.
        // ---------------------------------------------------------------

        private const string AUDIO_AND_H265_VIDEO =
            "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n" +
            "m=audio 49170 RTP/AVP 0\na=rtpmap:0 PCMU/8000\n" +
            "m=video 49172 RTP/AVP 98\na=rtpmap:98 H265/90000";

        /// <summary>
        /// A SIP offer's m-line with no format in common is rejected, and the rest of the offer goes ahead (RFC
        /// 3264 section 6). It used to fail the whole offer.
        /// </summary>
        [Fact]
        public void SipOfferRejectsTheLineItCantTake()
        {
            var config = Config();
            var result = Negotiate(SdpType.offer, AUDIO_AND_H265_VIDEO, config, new[] { Audio(config) }, new[] { Video(config) });

            Assert.True(result.Succeeded);
            Assert.False(result.Media[0].Rejected);
            Assert.True(result.Media[1].Rejected);
            Assert.Equal(SetDescriptionResultEnum.VideoIncompatible, result.Media[1].RejectReason);
            Assert.True(result.Media[1].CloseRtcp);
            Assert.Equal(MediaStreamStatusEnum.Inactive, result.Media[1].LocalStatus);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, result.Media[1].LocalStatusBeforeAnswer);
        }

        /// <summary>
        /// A SIP offer none of whose m-lines can be taken fails, so it's answered with a 488 (RFC 3261 section
        /// 13.3.1.3) and a re-offer leaves the call as it was.
        /// </summary>
        [Fact]
        public void SipOfferWithNothingUsableFails()
        {
            var config = Config();
            var sdp = "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n" +
                "m=audio 49170 RTP/AVP 3\na=rtpmap:3 GSM/8000\n" +
                "m=video 49172 RTP/AVP 98\na=rtpmap:98 H265/90000";

            var result = Negotiate(SdpType.offer, sdp, config, new[] { Audio(config) }, new[] { Video(config) });

            Assert.Equal(SetDescriptionResultEnum.AudioIncompatible, result.Result);
        }

        /// <summary>
        /// A WebRTC offer's m-lines that can't be taken are rejected however many there are (RFC 9429 section
        /// 5.3.1), the only one included.
        /// </summary>
        [Fact]
        public void WebRtcOfferRejectsEveryLineItCantTake()
        {
            var config = Config();
            var result = Negotiate(SdpType.offer, AudioOffer(formats: "3"), config, new[] { Audio(config) }, webRtc: true);

            Assert.True(result.Succeeded);
            var media = Assert.Single(result.Media);
            Assert.True(media.Rejected);
            Assert.Equal(SetDescriptionResultEnum.AudioIncompatible, media.RejectReason);
        }

        /// <summary>
        /// A remote answer with no format in common still fails: it doesn't answer our offer.
        /// </summary>
        [Fact]
        public void AnswerWithNoCodecInCommonFails()
        {
            var config = Config();
            var result = Negotiate(SdpType.answer, AudioOffer(formats: "3"), config, new[] { Audio(config) }, webRtc: true);

            Assert.Equal(SetDescriptionResultEnum.AudioIncompatible, result.Result);
        }

        /// <summary>
        /// A second audio m-line we have no track for, with nothing usable on it, is rejected, and the stream
        /// made for it gets an inactive track.
        /// </summary>
        [Fact]
        public void LineWithNoTrackAndNothingUsableIsRejected()
        {
            var config = Config();
            var sdp = "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n" +
                "m=audio 49170 RTP/AVP 0\na=rtpmap:0 PCMU/8000\n" +
                "m=audio 49172 RTP/AVP 101\na=rtpmap:101 telephone-event/8000";

            var result = Negotiate(SdpType.offer, sdp, config, new[] { Audio(config) });

            Assert.True(result.Succeeded);
            Assert.True(result.Media[1].Rejected);
            Assert.True(result.Media[1].CreatesLocalTrack);
            Assert.Equal(MediaStreamStatusEnum.Inactive, result.Media[1].LocalStatus);
        }

        /// <summary>
        /// S14: a SIP session without SDES rejects an RTP/SAVP m-line with crypto lines, since it can't answer
        /// with one of them (RFC 4568 section 7.1.2). It used to answer it as RTP/AVP.
        /// </summary>
        [Fact]
        public void SavpWithCryptoToASessionWithoutSdesIsRejected()
        {
            var config = Config();
            var sdp = "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n" +
                $"m=audio 49170 RTP/SAVP 0\na=rtpmap:0 PCMU/8000\na=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}\n" +
                "m=video 49172 RTP/AVP 96\na=rtpmap:96 VP8/90000";

            var result = Negotiate(SdpType.offer, sdp, config, new[] { Audio(config) }, new[] { Video(config) });

            Assert.True(result.Succeeded);
            Assert.True(result.Media[0].Rejected);
            Assert.Equal(SetDescriptionResultEnum.CryptoNegotiationFailed, result.Media[0].RejectReason);
            Assert.False(result.Media[0].Crypto.TakesRemoteKeys);
            Assert.False(result.Media[1].Rejected);

            // The only m-line: nothing can be taken.
            Assert.Equal(SetDescriptionResultEnum.CryptoNegotiationFailed,
                Negotiate(SdpType.offer, AudioOffer($"a=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}", "RTP/SAVP"), config, new[] { Audio(config) }).Result);
        }

        /// <summary>
        /// Mandatory SDES and an offer with a plain RTP/AVP m-line beside a secure one: the plain one is
        /// rejected.
        /// </summary>
        [Fact]
        public void MandatorySdesRejectsAPlainLine()
        {
            var config = Config(RtpSecureMediaOptionEnum.SdpCryptoNegotiation);
            var sdp = "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n" +
                $"m=audio 49170 RTP/SAVP 0\na=rtpmap:0 PCMU/8000\na=crypto:1 AES_CM_128_HMAC_SHA1_80 {KEY}\n" +
                "m=video 49172 RTP/AVP 96\na=rtpmap:96 VP8/90000";

            var result = Negotiate(SdpType.offer, sdp, config, new[] { Audio(config) }, new[] { Video(config) });

            Assert.True(result.Succeeded);
            Assert.True(result.Media[0].Crypto.TakesRemoteKeys);
            Assert.True(result.Media[1].Rejected);
            Assert.Equal(SetDescriptionResultEnum.CryptoNegotiationFailed, result.Media[1].RejectReason);
        }

        /// <summary>
        /// S6: a description the parser couldn't read all of is rejected whole (RFC 9429 section 5.8).
        /// </summary>
        [Theory]
        [InlineData("m=audio x RTP/AVP 0\na=rtpmap:0 PCMU/8000")]
        [InlineData("m=audio 49170 RTP/AVP 0 200\na=rtpmap:0 PCMU/8000")]
        [InlineData("m=audio 49170 RTP/AVP 0 abc\na=rtpmap:0 PCMU/8000")]
        [InlineData("m=audio 49170 RTP/AVP 0\na=rtpmap:0 PCMU/8000\na=rtpmap:128 opus/48000/2")]
        [InlineData("m=audio 49170 RTP/AVP 0\na=rtpmap:0 PCMU/8000\na=rtpmap:x opus/48000/2")]
        public void UnreadableDescriptionIsRejected(string media)
        {
            var config = Config();
            var sdp = "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n" +
                "m=video 49172 RTP/AVP 96\na=rtpmap:96 VP8/90000\n" + media;

            var result = Negotiate(SdpType.offer, sdp, config, new[] { Audio(config) }, new[] { Video(config) });

            Assert.Equal(SetDescriptionResultEnum.MalformedDescription, result.Result);
            Assert.Empty(result.Media);
        }

        /// <summary>
        /// Formats on a non-RTP m-line aren't payload types, so they're not checked.
        /// </summary>
        [Fact]
        public void FormatsOnANonRtpLineAreNotPayloadTypes()
        {
            var sdp = SDP.ParseSDPDescription("v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n" +
                "m=audio 49170 RTP/AVP 0\na=rtpmap:0 PCMU/8000\n" +
                "m=image 49172 udptl t38\n" +
                "m=application 9 UDP/DTLS/SCTP webrtc-datachannel");

            Assert.Null(sdp.Unreadable);
        }

        /// <summary>
        /// S16: of an offer's telephone-event formats, the one at the clock rate of the codec that's sent,
        /// since events use the audio's timestamps (RFC 4733 section 2.1). It used to be the first listed.
        /// </summary>
        [Fact]
        public void TelephoneEventAtTheCodecsClockRate()
        {
            var config = Config();
            var media = Assert.Single(Negotiate(SdpType.offer, AudioOffer(formats: "9 0 102 101"), config, new[] { Audio(config) }).Media);

            Assert.Equal(101, media.NegotiatedRtpEventPayloadID);
            Assert.Equal("9:G722 0:PCMU 101:telephone-event", Ids(media.LocalFormats));
        }

        private const string WEBRTC_OFFER =
            "v=0\no=- 1 1 IN IP4 0.0.0.0\ns=-\nt=0 0\n" +
            "m=audio 9 UDP/TLS/RTP/SAVP 0\na=rtpmap:0 PCMU/8000\n" +
            "m=video 9 UDP/TLS/RTP/SAVP 96\na=rtpmap:96 VP8/90000\na=rtcp-fb:96 nack\na=rtcp-fb:96 nack pli";

        /// <summary>
        /// S11: a WebRTC answer is checked against our offer: the m-line count, media types and protocols, and
        /// RTCP feedback the offer didn't have (RFC 9429 sections 5.8.3 and 5.11). New formats are allowed.
        /// </summary>
        [Theory]
        [InlineData(null,
            "m=audio 9 UDP/TLS/RTP/SAVP 0\na=rtpmap:0 PCMU/8000\nm=video 9 UDP/TLS/RTP/SAVP 96\na=rtpmap:96 VP8/90000\na=rtcp-fb:96 nack")]
        [InlineData(null,
            "m=audio 9 UDP/TLS/RTP/SAVP 0 8\na=rtpmap:0 PCMU/8000\na=rtpmap:8 PCMA/8000\nm=video 0 UDP/TLS/RTP/SAVP 96\na=rtpmap:96 VP8/90000\na=rtcp-fb:96 goog-remb")]
        [InlineData("1 m-lines, our offer 2",
            "m=audio 9 UDP/TLS/RTP/SAVP 0\na=rtpmap:0 PCMU/8000")]
        [InlineData("is text in the answer",
            "m=audio 9 UDP/TLS/RTP/SAVP 0\na=rtpmap:0 PCMU/8000\nm=text 9 UDP/TLS/RTP/SAVP 98\na=rtpmap:98 t140/1000")]
        [InlineData(null,
            "m=audio 9 UDP/TLS/RTP/SAVPF 0\na=rtpmap:0 PCMU/8000\nm=video 9 UDP/TLS/RTP/SAVPF 96\na=rtpmap:96 VP8/90000")]
        [InlineData("protocol RTP/AVP in the answer",
            "m=audio 9 RTP/AVP 0\na=rtpmap:0 PCMU/8000\nm=video 9 UDP/TLS/RTP/SAVP 96\na=rtpmap:96 VP8/90000")]
        [InlineData("protocol TCP/DTLS/RTP/SAVPF in the answer",
            "m=audio 9 UDP/TLS/RTP/SAVP 0\na=rtpmap:0 PCMU/8000\nm=video 9 TCP/DTLS/RTP/SAVPF 96\na=rtpmap:96 VP8/90000")]
        [InlineData("RTCP feedback our offer didn't have (goog-remb)",
            "m=audio 9 UDP/TLS/RTP/SAVP 0\na=rtpmap:0 PCMU/8000\nm=video 9 UDP/TLS/RTP/SAVP 96\na=rtpmap:96 VP8/90000\na=rtcp-fb:96 nack\na=rtcp-fb:96 goog-remb")]
        public void WebRtcAnswerHasToMatchTheOffer(string mismatch, string answerMedia)
        {
            var offer = SDP.ParseSDPDescription(WEBRTC_OFFER);
            var answer = SDP.ParseSDPDescription("v=0\no=- 2 1 IN IP4 0.0.0.0\ns=-\nt=0 0\n" + answerMedia);

            var result = SdpNegotiator.CheckAnswerMatchesOffer(offer, answer);

            if (mismatch == null)
            {
                Assert.Null(result);
            }
            else
            {
                Assert.Contains(mismatch, result);
            }
        }

        /// <summary>
        /// An answer whose protocol differs from the offer's only in the feedback profile's F is accepted, either
        /// way round, and the first such m-line is reported for the caller to log. pion, webrtc-rs, werift and
        /// aiortc answer SAVPF to a SAVP offer; SIPSorcery before 2026-12 answered SAVP to a SAVPF one.
        /// </summary>
        [Theory]
        [InlineData("UDP/TLS/RTP/SAVP", "UDP/TLS/RTP/SAVPF")]
        [InlineData("UDP/TLS/RTP/SAVPF", "UDP/TLS/RTP/SAVP")]
        public void WebRtcAnswerDifferingOnlyInFeedbackProfileIsAcceptedAndReported(string offered, string answered)
        {
            var offer = SDP.ParseSDPDescription("v=0\no=- 1 1 IN IP4 0.0.0.0\ns=-\nt=0 0\n" +
                $"m=audio 9 {offered} 0\na=rtpmap:0 PCMU/8000\n" +
                $"m=video 9 {offered} 96\na=rtpmap:96 VP8/90000");
            var answer = SDP.ParseSDPDescription("v=0\no=- 2 1 IN IP4 0.0.0.0\ns=-\nt=0 0\n" +
                $"m=audio 9 {answered} 0\na=rtpmap:0 PCMU/8000\n" +
                $"m=video 9 {answered} 96\na=rtpmap:96 VP8/90000");

            var result = SdpNegotiator.CheckAnswerMatchesOffer(offer, answer, out var tolerated);

            Assert.Null(result);
            Assert.Equal($"m-line 0 has protocol {answered} in the answer, {offered} in our offer", tolerated);
        }

        /// <summary>
        /// An answer that keeps to the offer exactly has nothing to report.
        /// </summary>
        [Fact]
        public void WebRtcAnswerMatchingTheOfferHasNothingTolerated()
        {
            var offer = SDP.ParseSDPDescription(WEBRTC_OFFER);
            var answer = SDP.ParseSDPDescription("v=0\no=- 2 1 IN IP4 0.0.0.0\ns=-\nt=0 0\n" +
                "m=audio 9 UDP/TLS/RTP/SAVP 0\na=rtpmap:0 PCMU/8000\nm=video 9 UDP/TLS/RTP/SAVP 96\na=rtpmap:96 VP8/90000");

            Assert.Null(SdpNegotiator.CheckAnswerMatchesOffer(offer, answer, out var tolerated));
            Assert.Null(tolerated);
        }

        /// <summary>
        /// Only the F of the feedback profile is let go: a different transport, security or profile isn't.
        /// </summary>
        [Theory]
        [InlineData("UDP/TLS/RTP/SAVP", "UDP/TLS/RTP/SAVPF", true)]
        [InlineData("RTP/AVP", "RTP/AVPF", true)]
        [InlineData("RTP/SAVPF", "RTP/SAVP", true)]
        [InlineData("TCP/DTLS/RTP/SAVP", "TCP/DTLS/RTP/SAVPF", true)]
        [InlineData("UDP/TLS/RTP/SAVP", "UDP/TLS/RTP/SAVP", false)]
        [InlineData("UDP/TLS/RTP/SAVP", "TCP/DTLS/RTP/SAVPF", false)]
        [InlineData("UDP/TLS/RTP/SAVPF", "RTP/SAVPF", false)]
        [InlineData("RTP/AVP", "RTP/SAVP", false)]
        [InlineData("RTP/AVPF", "RTP/SAVPF", false)]
        [InlineData("UDP/DTLS/SCTP", "DTLS/SCTP", false)]
        [InlineData("UDP/TLS/RTP/SAVP", null, false)]
        public void OnlyTheFeedbackProfilesFIsLetGo(string a, string b, bool same)
        {
            Assert.Equal(same, SdpNegotiator.IsSameProfileButFeedback(a, b));
            Assert.Equal(same, SdpNegotiator.IsSameProfileButFeedback(b, a));
        }

        private const string BUNDLED_OPUS_AND_VP8 =
            "v=0\no=- 1 1 IN IP4 0.0.0.0\ns=-\nt=0 0\na=group:BUNDLE {0}\n" +
            "m=audio 9 UDP/TLS/RTP/SAVPF 111\nc=IN IP4 0.0.0.0\na=rtpmap:111 opus/48000/2\na=mid:a\n" +
            "m=video 9 UDP/TLS/RTP/SAVPF 96\nc=IN IP4 0.0.0.0\na=rtpmap:96 VP8/90000\na=mid:v";

        /// <summary>
        /// A BUNDLE group whose offerer-tagged m-line has no format in common is rejected whole (RFC 9429
        /// section 5.3.1, RFC 9143 section 7.3.3); one whose other m-line has none keeps its tag.
        /// </summary>
        [Theory]
        [InlineData("a v", true)]
        [InlineData("v a", false)]
        public void RejectedBundleTagRejectsTheGroup(string group, bool videoRejected)
        {
            var config = Config();
            var result = Negotiate(SdpType.offer, string.Format(BUNDLED_OPUS_AND_VP8, group), config,
                new[] { Audio(config) }, new[] { Video(config) }, webRtc: true);

            Assert.True(result.Succeeded);
            Assert.True(result.Media[0].Rejected);
            Assert.Equal(videoRejected, result.Media[1].Rejected);
            if (videoRejected)
            {
                Assert.Equal(SetDescriptionResultEnum.AudioIncompatible, result.Media[1].RejectReason);
                Assert.True(result.Media[1].CloseRtcp);
            }
        }

        /// <summary>
        /// In a BUNDLE session an m-line with port 0 outside the BUNDLE group is declined (RFC 9143 section
        /// 7.5.3, RFC 3264 section 8.2); one in the group is bundle-only and goes ahead (section 6). Both
        /// offers and answers.
        /// </summary>
        [Theory]
        [InlineData(SdpType.offer, "a", true)]
        [InlineData(SdpType.offer, "a v", false)]
        [InlineData(SdpType.answer, "a", true)]
        public void PortZeroOutsideTheBundleGroupIsDeclined(SdpType type, string group, bool declined)
        {
            var config = Config();
            config.IsMediaMultiplexed = true;
            config.IsRtcpMultiplexed = true;
            var sdp = $"v=0\no=- 1 1 IN IP4 0.0.0.0\ns=-\nt=0 0\na=group:BUNDLE {group}\n" +
                "m=audio 9 UDP/TLS/RTP/SAVPF 0\nc=IN IP4 0.0.0.0\na=rtpmap:0 PCMU/8000\na=mid:a\n" +
                // H265 only: a declined m-line's formats aren't matched, so this fails only if it isn't declined.
                "m=video 0 UDP/TLS/RTP/SAVPF 98\nc=IN IP4 0.0.0.0\na=rtpmap:98 " + (declined ? "H265" : "VP8") + "/90000\na=mid:v";

            var result = Negotiate(type, sdp, config, new[] { Audio(config) }, new[] { Video(config) }, webRtc: true);

            Assert.True(result.Succeeded);
            Assert.Equal(declined, result.Media[1].Declined);
            Assert.False(result.Media[1].Rejected);
        }

        /// <summary>
        /// A snapshot stays as it was taken: neither a later change to the stream nor a negotiation, which
        /// records FEC payload types, changes it.
        /// </summary>
        [Fact]
        public void SnapshotDoesNotChange()
        {
            var config = Config();
            var audio = Audio(config);
            audio.OfferedFormats = audio.LocalTrack.Capabilities.ToList();
            var snapshot = SdpNegotiationSnapshot.TakeSnapshot(config, null, new[] { audio }, new RtpFecPayloadTypes(), isWebRtc: false);
            var stream = Assert.Single(snapshot.AudioStreams);
            var offered = Ids(stream.OfferedFormats);
            Assert.NotEmpty(offered);

            audio.OfferedFormats.Clear();
            audio.LocalTrack.StreamStatus = MediaStreamStatusEnum.Inactive;

            Assert.Equal(offered, Ids(stream.OfferedFormats));
            Assert.Equal(MediaStreamStatusEnum.SendRecv, stream.LocalTrack.StreamStatus);

            var remote = SDP.ParseSDPDescription(AudioOffer());
            var first = SdpNegotiator.Negotiate(SdpType.offer, remote, snapshot);
            var second = SdpNegotiator.Negotiate(SdpType.offer, remote, snapshot);

            Assert.True(first.Succeeded, first.FailureReason);
            Assert.True(second.Succeeded, second.FailureReason);
            Assert.NotSame(first.Fec, second.Fec);
        }
    }
}
