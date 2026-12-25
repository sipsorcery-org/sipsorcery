//-----------------------------------------------------------------------------
// Filename: SdpBuilderUnitTest.cs
//
// Description: Table tests for SdpBuilder (steps 4 and 5 of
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
            Assert.Equal(TransportWideCCExtension.RTP_HEADER_EXTENSION_URI, extensions[2].Uri);
            Assert.Equal(3, extensions.Count);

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

        /// <summary>
        /// A WebRTC offer has the transport-wide sequence number header extension in each audio and video m= section,
        /// with the same ID, the lowest the MID extension and the tracks' extensions leave free, so a browser sending
        /// to us stamps its packets and gets the feedback it sets its bitrate from.
        /// </summary>
        [Fact]
        public void WebRtcOfferHasTheTransportWideCCExtensionInEachMediaSection()
        {
            var audio = Stream(SDPMediaTypesEnum.audio, Pcmu);
            audio.LocalHeaderExtensions = new List<RTPHeaderExtension> { new AudioLevelExtension(2) };
            var video = Stream(SDPMediaTypesEnum.video, Vp8);
            var text = Stream(SDPMediaTypesEnum.text, T140);

            var build = SdpBuilder.BuildOffer(Input(null, audio, video, text), WebRtc(), Log);

            foreach (var media in build.Sdp.Media.Where(x => x.Media != SDPMediaTypesEnum.text))
            {
                var extension = Assert.Single(media.HeaderExtensions.Values.OfType<TransportWideCCExtension>());
                Assert.Equal(3, extension.Id);
                Assert.Equal(TransportWideCCExtension.RTP_HEADER_EXTENSION_URI, extension.Uri);
            }

            Assert.Empty(build.Sdp.Media.Single(x => x.Media == SDPMediaTypesEnum.text).HeaderExtensions);
            Assert.Equal(3, build.HeaderExtensionIds[TransportWideCCExtension.RTP_HEADER_EXTENSION_URI]);
            Assert.Contains($"a=extmap:3 {TransportWideCCExtension.RTP_HEADER_EXTENSION_URI}", build.Sdp.ToString());
        }

        /// <summary>
        /// The ID the extension had in the session's earlier offers and answers is kept; one a local track's own
        /// extension has is used rather than a second one.
        /// </summary>
        [Fact]
        public void WebRtcOfferKeepsTheTransportWideCCExtensionsId()
        {
            var video = Stream(SDPMediaTypesEnum.video, Vp8);
            var input = Input(null, video);
            input.HeaderExtensionIds = new Dictionary<string, int> { { TransportWideCCExtension.RTP_HEADER_EXTENSION_URI, 9 } };

            var kept = SdpBuilder.BuildOffer(input, WebRtc(), Log);
            Assert.Equal(9, Assert.Single(kept.Sdp.Media.Single().HeaderExtensions.Values.OfType<TransportWideCCExtension>()).Id);

            var trackExtension = new TransportWideCCExtension(7);
            video.LocalHeaderExtensions = new List<RTPHeaderExtension> { trackExtension };

            var fromTrack = SdpBuilder.BuildOffer(Input(null, video), WebRtc(), Log);
            var extensions = fromTrack.Sdp.Media.Single().HeaderExtensions;
            Assert.Equal(7, Assert.Single(extensions.Values.OfType<TransportWideCCExtension>()).Id);
            Assert.Equal(7, fromTrack.HeaderExtensionIds[TransportWideCCExtension.RTP_HEADER_EXTENSION_URI]);
        }

        /// <summary>
        /// An answer has the extension, at the offer's ID, only in the m= sections whose offer had it.
        /// </summary>
        [Fact]
        public void WebRtcAnswerHasTheTransportWideCCExtensionWhereTheOfferDid()
        {
            var offer = Parse("v=0", "o=- 1 1 IN IP4 0.0.0.0", "s=-", "t=0 0", "a=group:BUNDLE 0 1",
                "m=audio 9 UDP/TLS/RTP/SAVPF 0", "c=IN IP4 0.0.0.0", "a=rtpmap:0 PCMU/8000", "a=mid:0",
                "m=video 9 UDP/TLS/RTP/SAVPF 96", "c=IN IP4 0.0.0.0", "a=rtpmap:96 VP8/90000", "a=mid:1",
                $"a=extmap:5 {TransportWideCCExtension.RTP_HEADER_EXTENSION_URI}");
            var audio = Stream(SDPMediaTypesEnum.audio, Pcmu);
            var video = Stream(SDPMediaTypesEnum.video, Vp8);
            video.RemoteTransportWideCCHeaderExtensionId = 5;

            var sdp = SdpBuilder.BuildAnswer(Input(offer, audio, video), offer, WebRtc(IceRolesEnum.passive), Log).Sdp;

            Assert.Empty(sdp.Media[0].HeaderExtensions.Values.OfType<TransportWideCCExtension>());
            Assert.Equal(5, Assert.Single(sdp.Media[1].HeaderExtensions.Values.OfType<TransportWideCCExtension>()).Id);
        }

        /// <summary>
        /// A SIP offer has no header extensions, the transport-wide sequence number's included.
        /// </summary>
        [Fact]
        public void SipOfferHasNoTransportWideCCExtension()
        {
            var sdp = SdpBuilder.BuildOffer(Input(null, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.video, Vp8)), Sip(), Log).Sdp;

            Assert.All(sdp.Media, x => Assert.Empty(x.HeaderExtensions));
        }

        // ---------------------------------------------------------------
        // Step 5: an answer walks the offer, one m-line for each of its
        // m-lines in its order, with its protocol, and BUNDLE and MIDs per
        // RFC 9143 and RFC 5888.
        // ---------------------------------------------------------------

        private static readonly string[] WebRtcHeader = { "v=0", "o=- 1 1 IN IP4 0.0.0.0", "s=-", "t=0 0" };

        private static SDP WebRtcOffer(string group, params string[] media)
            => Parse(WebRtcHeader.Concat(group != null ? new[] { "a=group:" + group } : new string[0]).Concat(media).ToArray());

        private static string[] Line(string mline, string mid, params string[] attributes)
            => new[] { mline, "c=IN IP4 0.0.0.0" }.Concat(attributes).Concat(mid != null ? new[] { "a=mid:" + mid } : new string[0]).ToArray();

        private static WebRtcSdpProfile WebRtcWithCandidates(bool dataChannel = false)
        {
            var profile = WebRtc(IceRolesEnum.passive);
            profile.IceCandidates = new List<string> { "candidate:1 1 udp 2130706431 192.0.2.1 5000 typ host" };
            profile.IncludeDataChannel = dataChannel;
            return profile;
        }

        /// <summary>
        /// A SIP answer has an m-line for each of the offer's, in its order: T.38's image, which the session
        /// can't take, is rejected with port 0 and the offer's protocol and format (RFC 3264 section 6).
        /// </summary>
        [Fact]
        public void SipAnswerHasALineForEachOfferLine()
        {
            var offer = Parse("v=0", "o=- 1 1 IN IP4 192.0.2.10", "s=-", "c=IN IP4 192.0.2.10", "t=0 0",
                "m=audio 4000 RTP/AVP 0", "a=rtpmap:0 PCMU/8000",
                "m=image 4002 udptl t38",
                "m=video 4004 RTP/AVP 96", "a=rtpmap:96 VP8/90000");

            var sdp = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.video, Vp8)),
                offer, Sip(), Log).Sdp;

            Assert.Equal(new[] { 0, 1, 2 }, sdp.Media.Select(x => x.MLineIndex));
            Assert.Equal(new[] { 49000, 0, 49000 }, sdp.Media.Select(x => x.Port));
            Assert.Contains("m=image 0 udptl t38", sdp.ToString());
        }

        /// <summary>
        /// A stream the negotiator rejected, here a second audio m-line, gets port 0 and the offer's format.
        /// </summary>
        [Fact]
        public void RejectedStreamIsAnsweredWithPortZero()
        {
            var offer = Parse("v=0", "o=- 1 1 IN IP4 192.0.2.10", "s=-", "c=IN IP4 192.0.2.10", "t=0 0",
                "m=audio 4000 RTP/AVP 0", "a=rtpmap:0 PCMU/8000",
                "m=audio 4002 RTP/AVP 3", "a=rtpmap:3 GSM/8000");
            var second = Stream(SDPMediaTypesEnum.audio, Pcmu);
            second.KindIndex = 1;
            second.RejectedInAnswer = true;

            var sdp = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu), second), offer, Sip(), Log).Sdp;

            Assert.Equal(new[] { 49000, 0 }, sdp.Media.Select(x => x.Port));
            Assert.Contains("m=audio 0 RTP/AVP 3", sdp.ToString());
        }

        /// <summary>
        /// A rejected m-line has one of the offer's formats, the first, and says what it is if that's known: its
        /// formats are ignored, but there has to be one, and one is enough (RFC 3264 sections 6 and 8.2). The rest of
        /// what the offer has for its formats, fmtp and rtcp-fb, is left out with the other formats.
        /// </summary>
        [Theory]
        [InlineData("m=video 0 RTP/AVP 96 97 98|a=rtpmap:96 VP8/90000|a=rtcp-fb:96 nack pli|a=rtpmap:97 rtx/90000|a=fmtp:97 apt=96|a=rtpmap:98 H264/90000",
            "m=video 0 RTP/AVP 96|a=rtpmap:96 VP8/90000|")]
        [InlineData("m=video 4002 RTP/AVP 98 96|a=rtpmap:96 VP8/90000|a=rtpmap:98 H264/90000|a=fmtp:98 packetization-mode=1", "m=video 0 RTP/AVP 98|a=rtpmap:98 H264/90000|")]
        [InlineData("m=audio 4002 RTP/AVP 0 8 101|a=rtpmap:101 telephone-event/8000", "m=audio 0 RTP/AVP 0|a=rtpmap:0 PCMU/8000|")]
        [InlineData("m=audio 4002 RTP/AVP 111 0|a=rtpmap:111 opus/48000/2", "m=audio 0 RTP/AVP 111|a=rtpmap:111 opus/48000/2|")]
        [InlineData("m=video 4002 RTP/AVP 96 97", "m=video 0 RTP/AVP 96|")]
        [InlineData("m=application 4002 RTP/AVP 100 101|a=rtpmap:100 H224/4800|a=rtpmap:101 x/90000", "m=application 0 RTP/AVP 100|a=rtpmap:100 H224/4800|")]
        [InlineData("m=image 4002 udptl t38|a=T38FaxVersion:0", "m=image 0 udptl t38|")]
        [InlineData("m=message 4002 TCP/MSRP *|a=accept-types:text/plain", "m=message 0 TCP/MSRP *|")]
        [InlineData("m=foo 4002 RTP/AVP 96 97|a=rtpmap:96 bar/90000", "m=foo 0 RTP/AVP 96|")]
        public void RejectedLineHasOneFormat(string offered, string expected)
        {
            var offer = Parse(new[] { "v=0", "o=- 1 1 IN IP4 192.0.2.10", "s=-", "c=IN IP4 192.0.2.10", "t=0 0", "m=audio 4000 RTP/AVP 0" }
                .Concat(offered.Split('|')).ToArray());

            var text = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu)), offer, Sip(), Log).Sdp.ToString();

            Assert.Equal(expected.Replace("|", "\r\n"), text.Substring(text.LastIndexOf("m=", StringComparison.Ordinal)));

            // It's read back as it was written, and rejecting that gives the same.
            var again = SDP.ParseSDPDescription(text);
            Assert.Null(again.Unreadable);
            Assert.Equal(expected.Replace("|", "\r\n"), SDPMediaAnnouncement.CreateRejected(again.Media[1]).ToString());
        }

        /// <summary>
        /// A WebRTC answer has the offer's protocol on each m-line (RFC 9429 section 5.3.1), here
        /// UDP/TLS/RTP/SAVPF where the session's own is UDP/TLS/RTP/SAVP.
        /// </summary>
        [Fact]
        public void WebRtcAnswerHasTheOffersProtocol()
        {
            var offer = WebRtcOffer("BUNDLE 0 1",
                Line("m=audio 9 UDP/TLS/RTP/SAVPF 0", "0", "a=rtpmap:0 PCMU/8000")
                .Concat(Line("m=video 9 UDP/TLS/RTP/SAVP 96", "1", "a=rtpmap:96 VP8/90000")).ToArray());

            var sdp = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.video, Vp8)),
                offer, WebRtc(IceRolesEnum.passive), Log).Sdp;

            Assert.Equal(new[] { "UDP/TLS/RTP/SAVPF", "UDP/TLS/RTP/SAVP" }, sdp.Media.Select(x => x.Transport));
        }

        /// <summary>
        /// The BUNDLE group has the accepted m-lines the offer's group has, in its order; a rejected one is
        /// left out (RFC 9143 section 7.3.3). The candidates go on the BUNDLE-tag m-line only.
        /// </summary>
        [Fact]
        public void BundleGroupLeavesOutTheRejected()
        {
            var offer = WebRtcOffer("BUNDLE a v t",
                Line("m=audio 9 UDP/TLS/RTP/SAVPF 0", "a", "a=rtpmap:0 PCMU/8000")
                .Concat(Line("m=video 9 UDP/TLS/RTP/SAVPF 96", "v", "a=rtpmap:96 VP8/90000"))
                .Concat(Line("m=text 9 UDP/TLS/RTP/SAVPF 98", "t", "a=rtpmap:98 t140/1000")).ToArray());
            var video = Stream(SDPMediaTypesEnum.video, Vp8);
            video.RejectedInAnswer = true;

            var build = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu), video, Stream(SDPMediaTypesEnum.text, T140)),
                offer, WebRtcWithCandidates(), Log);

            Assert.Equal("BUNDLE a t", build.Sdp.Group);
            Assert.Equal(new[] { "a", "t" }, build.BundledMedia.Select(x => x.MediaID));
            Assert.Equal(new[] { "a", "v", "t" }, build.Sdp.Media.Select(x => x.MediaID));
            Assert.Equal(new[] { 9, 0, 9 }, build.Sdp.Media.Select(x => x.Port));
            Assert.Equal(new[] { 1, 0, 0 }, build.Sdp.Media.Select(x => x.IceCandidates?.Count ?? 0));
        }

        /// <summary>
        /// An offer with no BUNDLE group gets an answer with none (RFC 9143 section 7.3), and candidates on every
        /// accepted m-line.
        /// </summary>
        [Fact]
        public void NoBundleInTheOfferNoBundleInTheAnswer()
        {
            var offer = WebRtcOffer(null,
                Line("m=audio 9 UDP/TLS/RTP/SAVPF 0", "0", "a=rtpmap:0 PCMU/8000")
                .Concat(Line("m=video 9 UDP/TLS/RTP/SAVPF 96", "1", "a=rtpmap:96 VP8/90000")).ToArray());

            var build = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.video, Vp8)),
                offer, WebRtcWithCandidates(), Log);

            Assert.Null(build.Sdp.Group);
            Assert.Null(build.BundledMedia);
            Assert.All(build.Sdp.Media, x => Assert.Single(x.IceCandidates));
        }

        /// <summary>
        /// An offer with an m-line that has no MID gets an answer with no group (RFC 5888 section 6), and the
        /// m-line gets no MID either: it's the offer's.
        /// </summary>
        [Fact]
        public void LineWithoutAMidMeansNoBundle()
        {
            var offer = WebRtcOffer("BUNDLE 1",
                Line("m=audio 9 UDP/TLS/RTP/SAVPF 0", null, "a=rtpmap:0 PCMU/8000")
                .Concat(Line("m=video 9 UDP/TLS/RTP/SAVPF 96", "1", "a=rtpmap:96 VP8/90000")).ToArray());

            var sdp = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu), Stream(SDPMediaTypesEnum.video, Vp8)),
                offer, WebRtcWithCandidates(), Log).Sdp;

            Assert.Null(sdp.Group);
            Assert.Equal(new[] { null, "1" }, sdp.Media.Select(x => string.IsNullOrEmpty(x.MediaID) ? null : x.MediaID));
        }

        /// <summary>
        /// The data channel answers the offer's first application m-line on SCTP over DTLS, with its protocol.
        /// A second one, one on SCTP over plain UDP, one of a media type the library doesn't know, and one when
        /// the session has no data channel are rejected.
        /// </summary>
        [Theory]
        [InlineData(true, "UDP/DTLS/SCTP", "UDP/DTLS/SCTP", new[] { 9, 9, 0, 0 })]
        [InlineData(true, "DTLS/SCTP", "DTLS/SCTP", new[] { 9, 9, 0, 0 })]
        [InlineData(true, "UDP/SCTP", "UDP/SCTP", new[] { 9, 0, 9, 0 })]
        [InlineData(false, "UDP/DTLS/SCTP", "UDP/DTLS/SCTP", new[] { 9, 0, 0, 0 })]
        public void DataChannelAnswersOneApplicationLine(bool dataChannel, string firstTransport, string expectedTransport, int[] ports)
        {
            var offer = WebRtcOffer("BUNDLE 0 1 2 3",
                Line("m=audio 9 UDP/TLS/RTP/SAVPF 0", "0", "a=rtpmap:0 PCMU/8000")
                .Concat(Line($"m=application 9 {firstTransport} webrtc-datachannel", "1", "a=sctp-port:5000"))
                .Concat(Line("m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "2", "a=sctp-port:5000"))
                .Concat(Line("m=foo 9 UDP/TLS/RTP/SAVPF 0", "3")).ToArray());

            var sdp = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu)), offer, WebRtcWithCandidates(dataChannel), Log).Sdp;

            Assert.Equal(ports, sdp.Media.Select(x => x.Port));
            Assert.Equal(expectedTransport, sdp.Media[1].Transport);
            Assert.Contains("m=foo 0 UDP/TLS/RTP/SAVPF 0", sdp.ToString());
        }

        /// <summary>
        /// A data channel m-line offered with port 0 outside the BUNDLE group is declined (RFC 9143 section
        /// 7.5.3) and answered with port 0 (RFC 3264 section 8.2), and the next one is the data channel. Port 0
        /// inside the group is bundle-only, and taken.
        /// </summary>
        [Theory]
        [InlineData("BUNDLE 0 2", new[] { 9, 0, 9 })]
        [InlineData("BUNDLE 0 1 2", new[] { 9, 9, 0 })]
        public void DataChannelSkipsADeclinedApplicationLine(string group, int[] ports)
        {
            var offer = WebRtcOffer(group,
                Line("m=audio 9 UDP/TLS/RTP/SAVPF 0", "0", "a=rtpmap:0 PCMU/8000")
                .Concat(Line("m=application 0 UDP/DTLS/SCTP webrtc-datachannel", "1", "a=sctp-port:5000"))
                .Concat(Line("m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "2", "a=sctp-port:5000")).ToArray());

            var sdp = SdpBuilder.BuildAnswer(Input(offer, Stream(SDPMediaTypesEnum.audio, Pcmu)), offer, WebRtcWithCandidates(true), Log).Sdp;

            Assert.Equal(ports, sdp.Media.Select(x => x.Port));
            Assert.Same(offer.Media[ports[1] == 0 ? 2 : 1], WebRtcSdpProfile.GetDataChannel(offer));
        }

        /// <summary>
        /// When the negotiator has rejected the offerer-tagged audio m-line for want of a codec, and with it the
        /// group's other RTP m-lines, the data channel in the group is rejected too and there's no group (RFC
        /// 9429 section 5.3.1). A rejected tag of a media type we don't know isn't JSEP's case: the group goes
        /// on from the next tag (RFC 9143 section 7.3.1).
        /// </summary>
        [Theory]
        [InlineData("m=audio 9 UDP/TLS/RTP/SAVPF 111", null, new[] { 0, 0, 0 })]
        [InlineData("m=foo 9 UDP/TLS/RTP/SAVPF 111", "BUNDLE v d", new[] { 0, 9, 9 })]
        public void RejectedBundleTagRejectsTheGroup(string firstLine, string group, int[] ports)
        {
            var offer = WebRtcOffer("BUNDLE a v d",
                Line(firstLine, "a", "a=rtpmap:111 opus/48000/2")
                .Concat(Line("m=video 9 UDP/TLS/RTP/SAVPF 96", "v", "a=rtpmap:96 VP8/90000"))
                .Concat(Line("m=application 9 UDP/DTLS/SCTP webrtc-datachannel", "d", "a=sctp-port:5000")).ToArray());
            var audio = Stream(SDPMediaTypesEnum.audio, Pcmu);
            audio.RejectedInAnswer = true;
            var video = Stream(SDPMediaTypesEnum.video, Vp8);
            video.RejectedInAnswer = firstLine.StartsWith("m=audio");

            var build = SdpBuilder.BuildAnswer(Input(offer, audio, video), offer, WebRtcWithCandidates(dataChannel: true), Log);

            Assert.Equal(ports, build.Sdp.Media.Select(x => x.Port));
            Assert.Equal(group, build.Sdp.Group);
            Assert.Equal(new[] { "a", "v", "d" }, build.Sdp.Media.Select(x => x.MediaID));
        }
    }
}
