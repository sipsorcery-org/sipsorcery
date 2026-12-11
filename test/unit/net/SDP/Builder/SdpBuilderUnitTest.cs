//-----------------------------------------------------------------------------
// Filename: SdpBuilderUnitTest.cs
//
// Description: Table tests for SdpBuilder (step 4 of
// docs/sdp-negotiation-refactor.md): our streams in, the SDP and what the session
// has to install out, with no session and no sockets. Every offer and answer the
// sessions make goes through the builder too, and the golden tests pin those;
// these pin what it decides on its own, and that it changes nothing.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class SdpBuilderUnitTest
    {
        private const string KEY = "inline:PS1uQCVeeCFCanVmcjkpPywjNWhcYD0mXXtxaVBR";

        private static readonly ILogger Log = NullLogger.Instance;

        private static readonly SDPAudioVideoMediaFormat Pcmu = new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU);
        private static readonly SDPAudioVideoMediaFormat Vp8 = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000);
        private static readonly SDPAudioVideoMediaFormat T140 = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.text, 98, "t140", 1000);

        private static SdpBuildStream Stream(SDPMediaTypesEnum kind, params SDPAudioVideoMediaFormat[] formats)
            => new SdpBuildStream
            {
                Kind = kind,
                Formats = formats.ToList(),
                StreamStatus = MediaStreamStatusEnum.SendRecv,
                DefaultStreamStatus = MediaStreamStatusEnum.SendRecv,
                RtpPort = 49000,
                Ssrc = 1234,
                Cname = "cname",
            };

        private static SdpBuildInput Input(SDP remote, params SdpBuildStream[] streams)
            => new SdpBuildInput { SessionId = "1", RemoteDescription = remote, Streams = streams.ToList() };

        private static SipSdpProfile Sip(bool sdes = false, params SDPSecurityDescription.CryptoSuites[] suites)
            => new SipSdpProfile
            {
                ConnectionAddress = IPAddress.Parse("192.0.2.1"),
                UseSdpCryptoNegotiation = sdes,
                SrtpCryptoSuites = suites.Length > 0 ? suites.ToList() : new List<SDPSecurityDescription.CryptoSuites>
                {
                    SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80,
                    SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32,
                },
            };

        private static WebRtcSdpProfile WebRtc(IceRolesEnum role = IceRolesEnum.actpass)
            => new WebRtcSdpProfile
            {
                MediaProfile = "UDP/TLS/RTP/SAVP",
                IceUfrag = "ufrag",
                IcePwd = "pwd",
                Role = role,
                DtlsFingerprint = "sha-256 AB:CD",
            };

        private static SDP Parse(params string[] lines) => SDP.ParseSDPDescription(string.Join("\r\n", lines) + "\r\n");

        private static SDP SavpOffer(string crypto) => Parse(
            "v=0", "o=- 1 1 IN IP4 192.0.2.10", "s=-", "c=IN IP4 192.0.2.10", "t=0 0",
            "m=audio 4000 RTP/SAVP 0", "a=rtpmap:0 PCMU/8000", crypto);

        [Fact]
        public void SipOfferWithSdesReturnsTheKeysToSetUp()
        {
            var build = SdpBuilder.BuildOffer(Input(null, Stream(SDPMediaTypesEnum.audio, Pcmu)), Sip(sdes: true), Log);

            var media = Assert.Single(build.Sdp.Media);
            Assert.Equal("192.0.2.1", build.Sdp.Connection.ConnectionAddress);
            Assert.Equal(RTPSession.RTP_SECUREMEDIA_PROFILE, media.Transport);
            Assert.Equal(49000, media.Port);
            Assert.Equal("0", media.MediaID);
            Assert.Equal(new uint[] { 1, 2 }, media.SecurityDescriptions.Select(x => x.Tag));

            // The keys for the session to set up are the SDP's own lines.
            var keys = Assert.Single(build.LocalKeys);
            Assert.Same(media.SecurityDescriptions, keys.SecurityDescriptions);
            Assert.Equal(SdpType.offer, keys.Type);
        }

        [Fact]
        public void SipReofferKeepsTheAgreedKeys()
        {
            var agreed = SDPSecurityDescription.CreateNew(1, SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80);
            var audio = Stream(SDPMediaTypesEnum.audio, Pcmu);
            audio.LocalSecurityDescription = agreed;
            audio.IsSrtpNegotiationComplete = true;

            var build = SdpBuilder.BuildOffer(Input(SavpOffer("a=crypto:1 AES_CM_128_HMAC_SHA1_80 " + KEY), audio), Sip(sdes: true), Log);

            Assert.Same(agreed, Assert.Single(build.Sdp.Media.Single().SecurityDescriptions));
            Assert.Null(Assert.Single(build.LocalKeys).SecurityDescriptions);
        }

        [Fact]
        public void SipAnswerToAReofferOnAnotherSuiteHasNewKeys()
        {
            var audio = Stream(SDPMediaTypesEnum.audio, Pcmu);
            audio.LocalSecurityDescription = SDPSecurityDescription.CreateNew(1, SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80);
            audio.IsSrtpNegotiationComplete = true;
            var reoffer = SavpOffer("a=crypto:2 AES_CM_128_HMAC_SHA1_32 " + KEY);

            var build = SdpBuilder.BuildAnswer(Input(reoffer, audio), reoffer, Sip(sdes: true), Log);

            var crypto = Assert.Single(build.Sdp.Media.Single().SecurityDescriptions);
            Assert.Equal(2u, crypto.Tag);
            Assert.Equal(SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_32, crypto.CryptoSuite);
            var keys = Assert.Single(build.LocalKeys);
            Assert.NotNull(keys.SecurityDescriptions);
            Assert.Equal(SdpType.answer, keys.Type);
        }

        [Fact]
        public void SipAnswerWithoutASuiteInCommonThrows()
        {
            var offer = SavpOffer("a=crypto:1 AES_CM_128_HMAC_SHA1_32 " + KEY);

            Assert.Throws<ApplicationException>(() => SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu)), offer,
                Sip(true, SDPSecurityDescription.CryptoSuites.AES_CM_128_HMAC_SHA1_80), Log));
        }

        [Fact]
        public void SipRejectsOnlyWhatItCantTake()
        {
            var noFormats = Stream(SDPMediaTypesEnum.audio);
            var placeholder = Stream(SDPMediaTypesEnum.video, Vp8);
            placeholder.DefaultStreamStatus = MediaStreamStatusEnum.Inactive;
            var onHold = Stream(SDPMediaTypesEnum.text, T140);
            onHold.StreamStatus = MediaStreamStatusEnum.Inactive;

            var media = SdpBuilder.BuildOffer(Input(null, noFormats, placeholder, onHold), Sip(), Log).Sdp.Media;

            Assert.Equal(new[] { 0, 0, 49000 }, media.Select(x => x.Port));
        }

        [Fact]
        public void SipAnswerRejectsWhatTheOfferDeclined()
        {
            var offer = Parse("v=0", "o=- 1 1 IN IP4 192.0.2.10", "s=-", "c=IN IP4 192.0.2.10", "t=0 0",
                "m=audio 4000 RTP/AVP 0", "a=rtpmap:0 PCMU/8000",
                "m=video 0 RTP/AVP 96", "a=rtpmap:96 VP8/90000");

            var media = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.video, Vp8)),
                offer, Sip(), Log).Sdp.Media;

            Assert.Equal(new[] { 49000, 0 }, media.Select(x => x.Port));
        }

        [Fact]
        public void NewStreamsGoAfterTheNegotiatedOnes()
        {
            var remote = Parse("v=0", "o=- 1 1 IN IP4 192.0.2.10", "s=-", "c=IN IP4 192.0.2.10", "t=0 0",
                "m=audio 4000 RTP/AVP 0", "a=rtpmap:0 PCMU/8000", "a=mid:a");

            var sip = SdpBuilder.BuildOffer(Input(remote, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.video, Vp8)), Sip(), Log).Sdp.Media;
            var webRtc = SdpBuilder.BuildOffer(Input(remote, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.video, Vp8)), WebRtc(), Log).Sdp.Media;

            Assert.Equal(new[] { (0, "a"), (1, "") }, sip.Select(x => (x.MLineIndex, x.MediaID)));
            Assert.Equal(new[] { (0, "a"), (1, "1") }, webRtc.Select(x => (x.MLineIndex, x.MediaID)));
        }

        [Fact]
        public void WebRtcTextKeepsItsPlace()
        {
            var offer = Parse("v=0", "o=- 1 1 IN IP4 0.0.0.0", "s=-", "t=0 0", "a=group:BUNDLE 0 1",
                "m=audio 9 UDP/TLS/RTP/SAVPF 0", "c=IN IP4 0.0.0.0", "a=rtpmap:0 PCMU/8000", "a=mid:0",
                "m=text 9 UDP/TLS/RTP/SAVPF 98", "c=IN IP4 0.0.0.0", "a=rtpmap:98 t140/1000", "a=mid:1");

            var sdp = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.text, T140)),
                offer, WebRtc(IceRolesEnum.passive), Log).Sdp;

            Assert.Equal(new[] { (0, "0"), (1, "1") }, sdp.Media.Select(x => (x.MLineIndex, x.MediaID)));
            Assert.Equal("BUNDLE 0 1", sdp.Group);
            Assert.All(sdp.Media, x => Assert.Equal(IceRolesEnum.passive, x.IceRole));
        }

        [Fact]
        public void WebRtcOfferKeepsAnExtensionsIdWithoutChangingTheTrack()
        {
            var absSendTime = new AbsSendTimeExtension(5);
            var audio = Stream(SDPMediaTypesEnum.audio, Pcmu);
            audio.LocalHeaderExtensions = new List<RTPHeaderExtension> { absSendTime };
            var input = Input(null, audio);
            input.HeaderExtensionIds = new Dictionary<string, int> { { AbsSendTimeExtension.RTP_HEADER_EXTENSION_URI, 3 } };

            var build = SdpBuilder.BuildOffer(input, WebRtc(), Log);

            var extensions = build.Sdp.Media.Single().HeaderExtensions;
            Assert.Equal(AbsSendTimeExtension.RTP_HEADER_EXTENSION_URI, extensions[3].Uri);
            Assert.Equal(SdesMidExtension.RTP_HEADER_EXTENSION_URI, extensions[1].Uri);
            Assert.Equal(2, extensions.Count);

            // The session sets the ID on the track's extension; the builder doesn't, or touch the session's map.
            Assert.Equal(5, absSendTime.Id);
            var choice = Assert.Single(build.HeaderExtensions);
            Assert.Same(absSendTime, choice.Extension);
            Assert.Equal(3, choice.Id);
            Assert.Equal(1, build.HeaderExtensionIds[SdesMidExtension.RTP_HEADER_EXTENSION_URI]);
            Assert.False(input.HeaderExtensionIds.ContainsKey(SdesMidExtension.RTP_HEADER_EXTENSION_URI));
        }

        [Fact]
        public void WebRtcAnswerHasTheExtensionsBothSidesHave()
        {
            var audio = Stream(SDPMediaTypesEnum.audio, Pcmu);
            audio.LocalHeaderExtensions = new List<RTPHeaderExtension> { new AbsSendTimeExtension(5), new AudioLevelExtension(6) };
            audio.RemoteHeaderExtensions = new List<RTPHeaderExtension> { new AbsSendTimeExtension(7) };
            var offer = Parse("v=0", "o=- 1 1 IN IP4 0.0.0.0", "s=-", "t=0 0",
                "m=audio 9 UDP/TLS/RTP/SAVPF 0", "c=IN IP4 0.0.0.0", "a=rtpmap:0 PCMU/8000", "a=mid:0",
                $"a=extmap:7 {AbsSendTimeExtension.RTP_HEADER_EXTENSION_URI}");
            var input = Input(offer, audio);
            input.HeaderExtensionIds = new Dictionary<string, int> { { AbsSendTimeExtension.RTP_HEADER_EXTENSION_URI, 7 } };

            var build = SdpBuilder.BuildAnswer(input, offer, WebRtc(IceRolesEnum.passive), Log);

            var extension = Assert.Single(build.Sdp.Media.Single().HeaderExtensions);
            Assert.Equal(7, extension.Key);
            Assert.Equal(AbsSendTimeExtension.RTP_HEADER_EXTENSION_URI, extension.Value.Uri);
        }
    }
}
