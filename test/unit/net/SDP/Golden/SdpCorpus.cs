//-----------------------------------------------------------------------------
// Filename: SdpCorpus.cs
//
// Description: The SDPs the negotiation golden tests run through RTPSession and
// RTCPeerConnection: offers and answers shaped like what browsers and SIP peers
// send, and the offers from the issue reports that showed a problem. They're
// written from what each peer sends, not copied from captures: the addresses
// are documentation addresses and the ICE credentials, fingerprints and SSRCs
// made up.
//
// As with SdpFixtures, don't change one of these to make a test pass: the
// expected transcripts are what each gives. Add a new one instead.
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

namespace SIPSorcery.Net.UnitTests.Golden
{
    internal static class SdpCorpus
    {
        // ---------------------------------------------------------------
        // SIP peers.
        // ---------------------------------------------------------------

        /// <summary>
        /// Asterisk (chan_pjsip): PCMU, PCMA and telephone-event 101 with 0-16, ptime and maxptime.
        /// </summary>
        public const string AsteriskOffer =
@"v=0
o=- 1638494432 1638494432 IN IP4 192.0.2.20
s=Asterisk
c=IN IP4 192.0.2.20
t=0 0
m=audio 18324 RTP/AVP 0 8 101
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=ptime:20
a=maxptime:150
a=sendrecv";

        /// <summary>
        /// Asterisk putting the call on hold: the same offer, sendonly, the version up one.
        /// </summary>
        public const string AsteriskHoldOffer =
@"v=0
o=- 1638494432 1638494433 IN IP4 192.0.2.20
s=Asterisk
c=IN IP4 192.0.2.20
t=0 0
m=audio 18324 RTP/AVP 0 8 101
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=ptime:20
a=maxptime:150
a=sendonly";

        /// <summary>
        /// Asterisk taking the call off hold.
        /// </summary>
        public const string AsteriskResumeOffer =
@"v=0
o=- 1638494432 1638494434 IN IP4 192.0.2.20
s=Asterisk
c=IN IP4 192.0.2.20
t=0 0
m=audio 18324 RTP/AVP 0 8 101
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=ptime:20
a=maxptime:150
a=sendrecv";

        /// <summary>
        /// FreeSWITCH: Opus first, two telephone-events (48 kHz as 102, 8 kHz as 101), an a=rtcp line.
        /// </summary>
        public const string FreeSwitchOffer =
@"v=0
o=FreeSWITCH 1733800000 1733800001 IN IP4 192.0.2.30
s=FreeSWITCH
c=IN IP4 192.0.2.30
t=0 0
m=audio 25360 RTP/AVP 109 9 0 8 102 101 13
a=rtpmap:109 opus/48000/2
a=fmtp:109 useinbandfec=1; maxplaybackrate=48000; sprop-maxcapturerate=48000; maxaveragebitrate=30000
a=rtpmap:9 G722/8000
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:102 telephone-event/48000
a=fmtp:102 0-16
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=rtpmap:13 CN/8000
a=ptime:20
a=sendrecv
a=rtcp:25361 IN IP4 192.0.2.30";

        /// <summary>
        /// FreeSWITCH re-offering with telephone-event on 96 rather than 101: a payload type number
        /// that moves within a session (theirs, RFC 3264 section 8.3.2), for how our event ID follows it.
        /// </summary>
        public const string FreeSwitchReofferEventMoved =
@"v=0
o=FreeSWITCH 1733800000 1733800002 IN IP4 192.0.2.30
s=FreeSWITCH
c=IN IP4 192.0.2.30
t=0 0
m=audio 25360 RTP/AVP 0 8 96
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:96 telephone-event/8000
a=fmtp:96 0-16
a=ptime:20
a=sendrecv
a=rtcp:25361 IN IP4 192.0.2.30";

        /// <summary>
        /// pjsip (MicroSIP) with SRTP mandatory: RTP/SAVP and two crypto suites.
        /// </summary>
        public const string PjsipSavpOffer =
@"v=0
o=- 3942000000 3942000000 IN IP4 192.0.2.40
s=pjmedia
b=AS:84
t=0 0
a=X-nat:0
m=audio 4000 RTP/SAVP 8 0 101
c=IN IP4 192.0.2.40
b=TIAS:64000
a=rtcp:4001 IN IP4 192.0.2.40
a=sendrecv
a=rtpmap:8 PCMA/8000
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz
a=crypto:2 AES_CM_128_HMAC_SHA1_32 inline:QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNk
a=ssrc:123456789 cname:pjsip-cname";

        /// <summary>
        /// pjsip re-offering the SRTP call with new keys on the other suite only (RFC 4568 section 7.1.4).
        /// </summary>
        public const string PjsipSavpReofferOtherSuite =
@"v=0
o=- 3942000000 3942000001 IN IP4 192.0.2.40
s=pjmedia
b=AS:84
t=0 0
a=X-nat:0
m=audio 4000 RTP/SAVP 8 0 101
c=IN IP4 192.0.2.40
b=TIAS:64000
a=rtcp:4001 IN IP4 192.0.2.40
a=sendrecv
a=rtpmap:8 PCMA/8000
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=crypto:2 AES_CM_128_HMAC_SHA1_32 inline:QUJDREVGR0hJSktMTU5PUFFSU1RVVldYWVphYmNk
a=ssrc:123456789 cname:pjsip-cname";

        /// <summary>
        /// pjsip with SRTP mandatory answering our SDES offer: PCMU, accepting our first crypto line
        /// (tag 1, AES_CM_128_HMAC_SHA1_80) with a key of its own.
        /// </summary>
        public const string PjsipSavpAnswer =
@"v=0
o=- 3942000100 3942000100 IN IP4 192.0.2.40
s=pjmedia
t=0 0
m=audio 4002 RTP/SAVP 0 101
c=IN IP4 192.0.2.40
a=sendrecv
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz";

        /// <summary>
        /// A re-offer of <see cref="Helpers.SdpFixtures.AudioVideoOfferAudioFirst"/> whose video line has a connection
        /// address that isn't an address. The audio line is fine; the description fails on the video line.
        /// </summary>
        public static readonly string ReofferBadVideoAddress = SdpText.WithVersion(Helpers.SdpFixtures.AudioVideoOfferAudioFirst, 1)
            .Replace("m=video 20008 RTP/AVP 96\n", "m=video 20008 RTP/AVP 96\nc=IN IP4 not.an.address\n");

        /// <summary>
        /// pjsip with SRTP optional: RTP/AVP with crypto lines (best effort SDES).
        /// </summary>
        public const string PjsipOptionalSrtpOffer =
@"v=0
o=- 3942000001 3942000001 IN IP4 192.0.2.40
s=pjmedia
t=0 0
m=audio 4002 RTP/AVP 8 0 101
c=IN IP4 192.0.2.40
a=rtcp:4003 IN IP4 192.0.2.40
a=sendrecv
a=rtpmap:8 PCMA/8000
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:WVNfX19zZW1jdGwgKCkgewkyMjA7fQp9CnVubGVz";

        /// <summary>
        /// Linphone: audio, and real-time text with t140 and red (RFC 4103).
        /// </summary>
        public const string LinphoneTextOffer =
@"v=0
o=linphone 2049 3017 IN IP4 192.0.2.50
s=Talk
c=IN IP4 192.0.2.50
t=0 0
a=rtcp-xr:rcvr-rtt=all:10000 stat-summary=loss,dup,jitt,TTL voip-metrics
m=audio 7078 RTP/AVP 96 0 8 101
a=rtpmap:96 opus/48000/2
a=fmtp:96 useinbandfec=1
a=rtpmap:101 telephone-event/8000
a=rtcp-fb:* trr-int 1000
a=rtcp-fb:* ccm tmmbr
m=text 7080 RTP/AVP 98 99
a=rtpmap:98 t140/1000
a=rtpmap:99 red/1000
a=fmtp:99 98/98/98";

        /// <summary>
        /// A re-INVITE that moves the call to T.38 fax: audio rejected, an m=image line.
        /// </summary>
        public const string T38ReOffer =
@"v=0
o=- 1638494432 1638494435 IN IP4 192.0.2.20
s=-
c=IN IP4 192.0.2.20
t=0 0
m=audio 0 RTP/AVP 0
a=rtpmap:0 PCMU/8000
m=image 18326 udptl t38
a=T38FaxVersion:0
a=T38MaxBitRate:14400
a=T38FaxRateManagement:transferredTCF
a=T38FaxMaxBuffer:262
a=T38FaxMaxDatagram:176
a=T38FaxUdpEC:t38UDPRedundancy";

        /// <summary>
        /// Two audio m= lines, the second sendonly with only PCMA.
        /// </summary>
        public const string TwoAudioLinesOffer =
@"v=0
o=- 7100 7100 IN IP4 192.0.2.60
s=-
c=IN IP4 192.0.2.60
t=0 0
m=audio 30000 RTP/AVP 0 101
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=sendrecv
m=audio 30002 RTP/AVP 8
a=rtpmap:8 PCMA/8000
a=sendonly";

        /// <summary>
        /// An audio offer with only a codec we don't have.
        /// </summary>
        public const string AudioOfferNoCommonCodec =
@"v=0
o=- 7200 7200 IN IP4 192.0.2.60
s=-
c=IN IP4 192.0.2.60
t=0 0
m=audio 30004 RTP/AVP 3
a=rtpmap:3 GSM/8000
a=sendrecv";

        /// <summary>
        /// LiveKit SIP's answer to an audio and video offer: it leaves the video line out.
        /// </summary>
        public const string LiveKitAnswerLeavesOutVideo =
@"v=0
o=- 8800 8800 IN IP4 192.0.2.70
s=LiveKit
c=IN IP4 192.0.2.70
t=0 0
m=audio 31000 RTP/AVP 0 101
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=sendrecv";

        /// <summary>
        /// An answer to an audio and video offer: audio as PCMA, video rejected.
        /// </summary>
        public const string SipAnswerRejectsVideo =
@"v=0
o=- 8900 8900 IN IP4 192.0.2.80
s=-
c=IN IP4 192.0.2.80
t=0 0
m=audio 32000 RTP/AVP 8 101
a=rtpmap:8 PCMA/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=sendrecv
m=video 0 RTP/AVP 96
a=rtpmap:96 VP8/90000";

        /// <summary>
        /// The Opus fmtp of the sessions with Opus of their own: wideband at most, as the iPhone softphone
        /// asks for (src/SIPSorcery.Softphone/ios), so a weak mobile link carries 16 kHz audio.
        /// </summary>
        public const string WidebandOpusFmtp = "minptime=10;useinbandfec=1;maxplaybackrate=16000;sprop-maxcapturerate=16000";

        /// <summary>
        /// The SIPSorcery desktop softphone: Opus 111 with minptime and in-band FEC, G722, PCMU, PCMA and
        /// telephone-event 101.
        /// </summary>
        public const string SoftphoneOpusOffer =
@"v=0
o=- 7300 7300 IN IP4 192.0.2.90
s=sipsorcery
c=IN IP4 192.0.2.90
t=0 0
m=audio 40000 RTP/AVP 111 9 0 8 101
a=rtpmap:111 OPUS/48000/2
a=fmtp:111 minptime=10;useinbandfec=1
a=rtpmap:9 G722/8000
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
a=sendrecv";

        /// <summary>
        /// The desktop softphone answering an Opus offer, with its own Opus fmtp and telephone-event 101 for
        /// the DTMF tones only.
        /// </summary>
        public const string SoftphoneOpusAnswer =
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

        /// <summary>
        /// A SIP phone's H.264 offer: Baseline 3.1 written as SIP phones often write it, with spaces, its
        /// parameter sets (sprop-parameter-sets) and its receive limits (max-mbps, max-fs).
        /// </summary>
        public const string SipPhoneH264Offer =
@"v=0
o=- 7500 7500 IN IP4 192.0.2.95
s=-
c=IN IP4 192.0.2.95
t=0 0
m=audio 40010 RTP/AVP 0 101
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-15
a=sendrecv
m=video 40012 RTP/AVP 99
a=rtpmap:99 H264/90000
a=fmtp:99 profile-level-id=42801F; packetization-mode=1; sprop-parameter-sets=Z0KAH9oCgPZA,aM4G4g==; max-mbps=108000; max-fs=3600
a=sendrecv";

        /// <summary>
        /// A SIP phone's answer to our H.264 offer: our configuration at a lower level, level 2.1, with its
        /// parameter sets.
        /// </summary>
        public const string SipPhoneH264Answer =
@"v=0
o=- 7600 7600 IN IP4 192.0.2.96
s=-
c=IN IP4 192.0.2.96
t=0 0
m=audio 40014 RTP/AVP 0 101
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-15
a=sendrecv
m=video 40016 RTP/AVP 100
a=rtpmap:100 H264/90000
a=fmtp:100 packetization-mode=1;profile-level-id=42e015;sprop-parameter-sets=Z0LgFdoCgPZA,aM4G4g==
a=sendrecv";

        /// <summary>
        /// A SIP phone offering H.264 only in single NAL unit mode: no packetization-mode, which is mode 0 (RFC
        /// 6184 section 8.1), as H.241 video phones can.
        /// </summary>
        public const string SipPhoneH264SingleNalOffer =
@"v=0
o=- 7700 7700 IN IP4 192.0.2.98
s=-
c=IN IP4 192.0.2.98
t=0 0
m=audio 40018 RTP/AVP 0 101
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-15
a=sendrecv
m=video 40020 RTP/AVP 98
a=rtpmap:98 H264/90000
a=fmtp:98 profile-level-id=42801E; max-mbps=40500; max-fs=1620
a=sendrecv";

        /// <summary>
        /// VP9 of the sessions with video limits of their own: up to 1080p at 30 frames a second.
        /// </summary>
        public const string OurVp9Fmtp = "max-fs=8160;max-fr=30";

        /// <summary>
        /// H.264 of the sessions with levels of their own: Constrained Baseline at level 4, with level asymmetry.
        /// </summary>
        public const string OurH264BaselineFmtp = "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e028";

        /// <summary>
        /// H.264 of the sessions with levels of their own: Constrained High at level 2.1, without level asymmetry.
        /// </summary>
        public const string OurH264HighFmtp = "packetization-mode=1;profile-level-id=640c15";

        // ---------------------------------------------------------------
        // WebRTC peers.
        // ---------------------------------------------------------------

        private const string FINGERPRINT = "a=fingerprint:sha-256 5D:2B:9A:1C:7E:44:0F:83:B6:21:C9:58:E3:7A:0D:64:F1:92:3E:AB:56:08:C7:1D:E4:39:72:B0:8F:15:6A:C3";

        /// <summary>
        /// Chrome: audio and video, bundled, with Opus, red, G722, PCMU, PCMA, CN, two telephone-events,
        /// VP8, VP9, H264 and AV1 with rtx, and red and ulpfec.
        /// </summary>
        public const string ChromeOffer =
@"v=0
o=- 4611731400430051336 2 IN IP4 127.0.0.1
s=-
t=0 0
a=group:BUNDLE 0 1
a=extmap-allow-mixed
a=msid-semantic: WMS s0
m=audio 9 UDP/TLS/RTP/SAVPF 111 63 9 0 8 13 110 126
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Chr1
a=ice-pwd:ChromeIcePasswordPlaceholder1
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:actpass
a=mid:0
a=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level
a=extmap:2 http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time
a=extmap:3 http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01
a=extmap:4 urn:ietf:params:rtp-hdrext:sdes:mid
a=sendrecv
a=msid:s0 a0
a=rtcp-mux
a=rtcp-rsize
a=rtpmap:111 opus/48000/2
a=rtcp-fb:111 transport-cc
a=fmtp:111 minptime=10;useinbandfec=1
a=rtpmap:63 red/48000/2
a=fmtp:63 111/111
a=rtpmap:9 G722/8000
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:13 CN/8000
a=rtpmap:110 telephone-event/48000
a=rtpmap:126 telephone-event/8000
a=ssrc:1001 cname:chromecname
a=ssrc:1001 msid:s0 a0
m=video 9 UDP/TLS/RTP/SAVPF 96 97 98 99 102 103 45 46 114 115 116
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Chr1
a=ice-pwd:ChromeIcePasswordPlaceholder1
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:actpass
a=mid:1
a=extmap:14 urn:ietf:params:rtp-hdrext:toffset
a=extmap:2 http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time
a=extmap:13 urn:3gpp:video-orientation
a=extmap:3 http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01
a=extmap:4 urn:ietf:params:rtp-hdrext:sdes:mid
a=sendrecv
a=msid:s0 v0
a=rtcp-mux
a=rtcp-rsize
a=rtpmap:96 VP8/90000
a=rtcp-fb:96 goog-remb
a=rtcp-fb:96 transport-cc
a=rtcp-fb:96 ccm fir
a=rtcp-fb:96 nack
a=rtcp-fb:96 nack pli
a=rtpmap:97 rtx/90000
a=fmtp:97 apt=96
a=rtpmap:98 VP9/90000
a=rtcp-fb:98 goog-remb
a=rtcp-fb:98 transport-cc
a=rtcp-fb:98 ccm fir
a=rtcp-fb:98 nack
a=rtcp-fb:98 nack pli
a=fmtp:98 profile-id=0
a=rtpmap:99 rtx/90000
a=fmtp:99 apt=98
a=rtpmap:102 H264/90000
a=rtcp-fb:102 goog-remb
a=rtcp-fb:102 transport-cc
a=rtcp-fb:102 ccm fir
a=rtcp-fb:102 nack
a=rtcp-fb:102 nack pli
a=fmtp:102 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f
a=rtpmap:103 rtx/90000
a=fmtp:103 apt=102
a=rtpmap:45 AV1/90000
a=rtcp-fb:45 goog-remb
a=rtcp-fb:45 transport-cc
a=rtcp-fb:45 ccm fir
a=rtcp-fb:45 nack
a=rtcp-fb:45 nack pli
a=rtpmap:46 rtx/90000
a=fmtp:46 apt=45
a=rtpmap:114 red/90000
a=rtpmap:115 rtx/90000
a=fmtp:115 apt=114
a=rtpmap:116 ulpfec/90000
a=ssrc-group:FID 2001 2002
a=ssrc:2001 cname:chromecname
a=ssrc:2001 msid:s0 v0
a=ssrc:2002 cname:chromecname
a=ssrc:2002 msid:s0 v0";

        /// <summary>
        /// Chrome's re-offer after the first answer: the same, the version up one.
        /// </summary>
        public static readonly string ChromeReoffer = SdpText.WithVersion(ChromeOffer, 3);

        /// <summary>
        /// Chrome's offer with its whole list of video codecs: H.264 as Baseline (42001f), Constrained Baseline
        /// (42e01f), Main (4d001f) and High (64001f), the first three in packetization modes 1 and 0; VP9 profiles 0
        /// and 2; H.265 profiles 1 and 2; AV1; each with rtx, and red and ulpfec.
        /// </summary>
        public static readonly string ChromeVideoCodecsOffer =
            ChromeOffer.Substring(0, ChromeOffer.IndexOf("m=video", System.StringComparison.Ordinal)) +
@"m=video 9 UDP/TLS/RTP/SAVPF 96 97 103 104 107 108 109 114 115 116 117 118 39 40 98 99 100 101 119 120 49 50 51 52 45 46 123 124 125
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Chr1
a=ice-pwd:ChromeIcePasswordPlaceholder1
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:actpass
a=mid:1
a=extmap:3 http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01
a=extmap:4 urn:ietf:params:rtp-hdrext:sdes:mid
a=sendrecv
a=msid:s0 v0
a=rtcp-mux
a=rtcp-rsize
a=rtpmap:96 VP8/90000
a=rtcp-fb:96 transport-cc
a=rtcp-fb:96 ccm fir
a=rtcp-fb:96 nack
a=rtcp-fb:96 nack pli
a=rtpmap:97 rtx/90000
a=fmtp:97 apt=96
a=rtpmap:103 H264/90000
a=rtcp-fb:103 transport-cc
a=rtcp-fb:103 ccm fir
a=rtcp-fb:103 nack
a=rtcp-fb:103 nack pli
a=fmtp:103 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42001f
a=rtpmap:104 rtx/90000
a=fmtp:104 apt=103
a=rtpmap:107 H264/90000
a=rtcp-fb:107 transport-cc
a=rtcp-fb:107 ccm fir
a=rtcp-fb:107 nack
a=rtcp-fb:107 nack pli
a=fmtp:107 level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=42001f
a=rtpmap:108 rtx/90000
a=fmtp:108 apt=107
a=rtpmap:109 H264/90000
a=rtcp-fb:109 transport-cc
a=rtcp-fb:109 ccm fir
a=rtcp-fb:109 nack
a=rtcp-fb:109 nack pli
a=fmtp:109 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f
a=rtpmap:114 rtx/90000
a=fmtp:114 apt=109
a=rtpmap:115 H264/90000
a=rtcp-fb:115 transport-cc
a=rtcp-fb:115 ccm fir
a=rtcp-fb:115 nack
a=rtcp-fb:115 nack pli
a=fmtp:115 level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=42e01f
a=rtpmap:116 rtx/90000
a=fmtp:116 apt=115
a=rtpmap:117 H264/90000
a=rtcp-fb:117 transport-cc
a=rtcp-fb:117 ccm fir
a=rtcp-fb:117 nack
a=rtcp-fb:117 nack pli
a=fmtp:117 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=4d001f
a=rtpmap:118 rtx/90000
a=fmtp:118 apt=117
a=rtpmap:39 H264/90000
a=rtcp-fb:39 transport-cc
a=rtcp-fb:39 ccm fir
a=rtcp-fb:39 nack
a=rtcp-fb:39 nack pli
a=fmtp:39 level-asymmetry-allowed=1;packetization-mode=0;profile-level-id=4d001f
a=rtpmap:40 rtx/90000
a=fmtp:40 apt=39
a=rtpmap:98 VP9/90000
a=rtcp-fb:98 transport-cc
a=rtcp-fb:98 ccm fir
a=rtcp-fb:98 nack
a=rtcp-fb:98 nack pli
a=fmtp:98 profile-id=0
a=rtpmap:99 rtx/90000
a=fmtp:99 apt=98
a=rtpmap:100 VP9/90000
a=rtcp-fb:100 transport-cc
a=rtcp-fb:100 ccm fir
a=rtcp-fb:100 nack
a=rtcp-fb:100 nack pli
a=fmtp:100 profile-id=2
a=rtpmap:101 rtx/90000
a=fmtp:101 apt=100
a=rtpmap:119 H264/90000
a=rtcp-fb:119 transport-cc
a=rtcp-fb:119 ccm fir
a=rtcp-fb:119 nack
a=rtcp-fb:119 nack pli
a=fmtp:119 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=64001f
a=rtpmap:120 rtx/90000
a=fmtp:120 apt=119
a=rtpmap:49 H265/90000
a=rtcp-fb:49 transport-cc
a=rtcp-fb:49 ccm fir
a=rtcp-fb:49 nack
a=rtcp-fb:49 nack pli
a=fmtp:49 level-id=93;profile-id=1;tier-flag=0;tx-mode=SRST
a=rtpmap:50 rtx/90000
a=fmtp:50 apt=49
a=rtpmap:51 H265/90000
a=rtcp-fb:51 transport-cc
a=rtcp-fb:51 ccm fir
a=rtcp-fb:51 nack
a=rtcp-fb:51 nack pli
a=fmtp:51 level-id=93;profile-id=2;tier-flag=0;tx-mode=SRST
a=rtpmap:52 rtx/90000
a=fmtp:52 apt=51
a=rtpmap:45 AV1/90000
a=rtcp-fb:45 transport-cc
a=rtcp-fb:45 ccm fir
a=rtcp-fb:45 nack
a=rtcp-fb:45 nack pli
a=fmtp:45 level-idx=5;profile=0;tier=0
a=rtpmap:46 rtx/90000
a=fmtp:46 apt=45
a=rtpmap:123 red/90000
a=rtpmap:124 rtx/90000
a=fmtp:124 apt=123
a=rtpmap:125 ulpfec/90000
a=ssrc-group:FID 2001 2002
a=ssrc:2001 cname:chromecname
a=ssrc:2001 msid:s0 v0
a=ssrc:2002 cname:chromecname
a=ssrc:2002 msid:s0 v0";

        /// <summary>
        /// Chrome's answer to our audio and video offer (PCMU and VP8): our protocol, and the feedback
        /// for VP8 we offered.
        /// </summary>
        public const string ChromeAnswer =
@"v=0
o=- 5223410098561047713 2 IN IP4 127.0.0.1
s=-
t=0 0
a=group:BUNDLE 0 1
a=extmap-allow-mixed
a=msid-semantic: WMS s0
m=audio 9 UDP/TLS/RTP/SAVP 0 101
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Chr2
a=ice-pwd:ChromeIcePasswordPlaceholder2
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:active
a=mid:0
a=sendrecv
a=msid:s0 a0
a=rtcp-mux
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=ssrc:3001 cname:chromecname
m=video 9 UDP/TLS/RTP/SAVP 96
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Chr2
a=ice-pwd:ChromeIcePasswordPlaceholder2
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:active
a=mid:1
a=sendrecv
a=msid:s0 v0
a=rtcp-mux
a=rtcp-rsize
a=rtpmap:96 VP8/90000
a=rtcp-fb:96 transport-cc
a=rtcp-fb:96 ccm fir
a=rtcp-fb:96 nack
a=rtcp-fb:96 nack pli
a=ssrc:4001 cname:chromecname";

        /// <summary>
        /// An answer to our audio and video offer that doesn't keep to it: UDP/TLS/RTP/SAVPF where our
        /// offer has UDP/TLS/RTP/SAVP (accepted on its own), and goog-remb feedback our offer didn't have (S11).
        /// </summary>
        public const string AnswerWrongProtocolExtraFeedback =
@"v=0
o=- 5223410098561047713 2 IN IP4 127.0.0.1
s=-
t=0 0
a=group:BUNDLE 0 1
a=extmap-allow-mixed
a=msid-semantic: WMS s0
m=audio 9 UDP/TLS/RTP/SAVPF 0 101
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Chr2
a=ice-pwd:ChromeIcePasswordPlaceholder2
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:active
a=mid:0
a=sendrecv
a=msid:s0 a0
a=rtcp-mux
a=rtpmap:0 PCMU/8000
a=rtpmap:101 telephone-event/8000
a=ssrc:3001 cname:chromecname
m=video 9 UDP/TLS/RTP/SAVPF 96
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Chr2
a=ice-pwd:ChromeIcePasswordPlaceholder2
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:active
a=mid:1
a=sendrecv
a=msid:s0 v0
a=rtcp-mux
a=rtcp-rsize
a=rtpmap:96 VP8/90000
a=rtcp-fb:96 goog-remb
a=rtcp-fb:96 transport-cc
a=rtcp-fb:96 ccm fir
a=rtcp-fb:96 nack
a=rtcp-fb:96 nack pli
a=ssrc:4001 cname:chromecname";

        /// <summary>
        /// Chrome's answer to the same offer with the video section left out.
        /// </summary>
        public static readonly string ChromeAnswerLeavesOutVideo = ChromeAnswer.Substring(0, ChromeAnswer.IndexOf("m=video", System.StringComparison.Ordinal)).TrimEnd();

        /// <summary>
        /// Firefox: audio and video, bundled, session-level fingerprint, Opus 109 and telephone-event 101,
        /// VP8 120, VP9 121 and H264 126/97 with rtx.
        /// </summary>
        public const string FirefoxOffer =
@"v=0
o=mozilla...THIS_IS_SDPARTA-133.0 2905561428410485932 0 IN IP4 0.0.0.0
s=-
t=0 0
" + FINGERPRINT + @"
a=group:BUNDLE 0 1
a=ice-options:trickle
a=msid-semantic:WMS *
m=audio 9 UDP/TLS/RTP/SAVPF 109 9 0 8 101
c=IN IP4 0.0.0.0
a=sendrecv
a=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level
a=extmap:2/recvonly urn:ietf:params:rtp-hdrext:csrc-audio-level
a=extmap:3 urn:ietf:params:rtp-hdrext:sdes:mid
a=fmtp:109 maxplaybackrate=48000;stereo=1;useinbandfec=1
a=fmtp:101 0-15
a=ice-pwd:FirefoxIcePasswordPlaceholder1
a=ice-ufrag:ffx1
a=mid:0
a=msid:{s0} {a0}
a=rtcp-mux
a=rtpmap:109 opus/48000/2
a=rtpmap:9 G722/8000/1
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:101 telephone-event/8000
a=setup:actpass
a=ssrc:5001 cname:{firefoxcname}
m=video 9 UDP/TLS/RTP/SAVPF 120 124 121 125 126 127 97 98
c=IN IP4 0.0.0.0
a=sendrecv
a=extmap:3 urn:ietf:params:rtp-hdrext:sdes:mid
a=extmap:4 http://www.webrtc.org/experiments/rtp-hdrext/abs-send-time
a=extmap:5 urn:ietf:params:rtp-hdrext:toffset
a=extmap:7 http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01
a=fmtp:126 profile-level-id=42e01f;level-asymmetry-allowed=1;packetization-mode=1
a=fmtp:97 profile-level-id=42e01f;level-asymmetry-allowed=1
a=fmtp:120 max-fs=12288;max-fr=60
a=fmtp:124 apt=120
a=fmtp:121 max-fs=12288;max-fr=60
a=fmtp:125 apt=121
a=fmtp:127 apt=126
a=fmtp:98 apt=97
a=ice-pwd:FirefoxIcePasswordPlaceholder1
a=ice-ufrag:ffx1
a=mid:1
a=msid:{s0} {v0}
a=rtcp-fb:120 nack
a=rtcp-fb:120 nack pli
a=rtcp-fb:120 ccm fir
a=rtcp-fb:120 goog-remb
a=rtcp-fb:120 transport-cc
a=rtcp-fb:121 nack
a=rtcp-fb:121 nack pli
a=rtcp-fb:121 ccm fir
a=rtcp-fb:121 goog-remb
a=rtcp-fb:121 transport-cc
a=rtcp-fb:126 nack
a=rtcp-fb:126 nack pli
a=rtcp-fb:126 ccm fir
a=rtcp-fb:126 goog-remb
a=rtcp-fb:126 transport-cc
a=rtcp-fb:97 nack
a=rtcp-fb:97 nack pli
a=rtcp-fb:97 ccm fir
a=rtcp-fb:97 goog-remb
a=rtcp-fb:97 transport-cc
a=rtcp-mux
a=rtcp-rsize
a=rtpmap:120 VP8/90000
a=rtpmap:124 rtx/90000
a=rtpmap:121 VP9/90000
a=rtpmap:125 rtx/90000
a=rtpmap:126 H264/90000
a=rtpmap:127 rtx/90000
a=rtpmap:97 H264/90000
a=rtpmap:98 rtx/90000
a=setup:actpass
a=ssrc:6001 cname:{firefoxcname}
a=ssrc:6002 cname:{firefoxcname}
a=ssrc-group:FID 6001 6002";

        /// <summary>
        /// Safari: audio and video, bundled, H264 ahead of VP8, and a data channel.
        /// </summary>
        public const string SafariOffer =
@"v=0
o=- 8143951206716113004 2 IN IP4 127.0.0.1
s=-
t=0 0
a=group:BUNDLE 0 1 2
a=extmap-allow-mixed
a=msid-semantic: WMS s0
m=audio 9 UDP/TLS/RTP/SAVPF 111 63 9 0 8 13 110 126
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Saf1
a=ice-pwd:SafariIcePasswordPlaceholder01
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:actpass
a=mid:0
a=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level
a=extmap:4 urn:ietf:params:rtp-hdrext:sdes:mid
a=sendrecv
a=msid:s0 a0
a=rtcp-mux
a=rtpmap:111 opus/48000/2
a=rtcp-fb:111 transport-cc
a=fmtp:111 minptime=10;useinbandfec=1
a=rtpmap:63 red/48000/2
a=fmtp:63 111/111
a=rtpmap:9 G722/8000
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:13 CN/8000
a=rtpmap:110 telephone-event/48000
a=rtpmap:126 telephone-event/8000
a=ssrc:7001 cname:safaricname
m=video 9 UDP/TLS/RTP/SAVPF 96 97 98 99 100 101 127 125
c=IN IP4 0.0.0.0
a=rtcp:9 IN IP4 0.0.0.0
a=ice-ufrag:Saf1
a=ice-pwd:SafariIcePasswordPlaceholder01
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:actpass
a=mid:1
a=extmap:4 urn:ietf:params:rtp-hdrext:sdes:mid
a=sendrecv
a=msid:s0 v0
a=rtcp-mux
a=rtcp-rsize
a=rtpmap:96 H264/90000
a=rtcp-fb:96 goog-remb
a=rtcp-fb:96 transport-cc
a=rtcp-fb:96 ccm fir
a=rtcp-fb:96 nack
a=rtcp-fb:96 nack pli
a=fmtp:96 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=640c1f
a=rtpmap:97 rtx/90000
a=fmtp:97 apt=96
a=rtpmap:98 H264/90000
a=rtcp-fb:98 goog-remb
a=rtcp-fb:98 transport-cc
a=rtcp-fb:98 ccm fir
a=rtcp-fb:98 nack
a=rtcp-fb:98 nack pli
a=fmtp:98 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f
a=rtpmap:99 rtx/90000
a=fmtp:99 apt=98
a=rtpmap:100 VP8/90000
a=rtcp-fb:100 goog-remb
a=rtcp-fb:100 transport-cc
a=rtcp-fb:100 ccm fir
a=rtcp-fb:100 nack
a=rtcp-fb:100 nack pli
a=rtpmap:101 rtx/90000
a=fmtp:101 apt=100
a=rtpmap:127 red/90000
a=rtpmap:125 ulpfec/90000
a=ssrc-group:FID 8001 8002
a=ssrc:8001 cname:safaricname
a=ssrc:8002 cname:safaricname
m=application 9 UDP/DTLS/SCTP webrtc-datachannel
c=IN IP4 0.0.0.0
a=ice-ufrag:Saf1
a=ice-pwd:SafariIcePasswordPlaceholder01
a=ice-options:trickle
" + FINGERPRINT + @"
a=setup:actpass
a=mid:2
a=sctp-port:5000
a=max-message-size:262144";

        /// <summary>
        /// A browser offering two video sections (a camera and a screen share).
        /// </summary>
        public const string TwoVideoSectionsOffer =
@"v=0
o=- 4611731400430051337 2 IN IP4 127.0.0.1
s=-
t=0 0
a=group:BUNDLE 0 1 2
a=msid-semantic: WMS s0
m=audio 9 UDP/TLS/RTP/SAVPF 111 0
c=IN IP4 0.0.0.0
a=ice-ufrag:Chr3
a=ice-pwd:ChromeIcePasswordPlaceholder3
" + FINGERPRINT + @"
a=setup:actpass
a=mid:0
a=sendrecv
a=rtcp-mux
a=rtpmap:111 opus/48000/2
a=rtpmap:0 PCMU/8000
m=video 9 UDP/TLS/RTP/SAVPF 96
c=IN IP4 0.0.0.0
a=ice-ufrag:Chr3
a=ice-pwd:ChromeIcePasswordPlaceholder3
" + FINGERPRINT + @"
a=setup:actpass
a=mid:1
a=sendrecv
a=rtcp-mux
a=rtpmap:96 VP8/90000
a=rtcp-fb:96 nack
a=rtcp-fb:96 nack pli
m=video 9 UDP/TLS/RTP/SAVPF 96
c=IN IP4 0.0.0.0
a=ice-ufrag:Chr3
a=ice-pwd:ChromeIcePasswordPlaceholder3
" + FINGERPRINT + @"
a=setup:actpass
a=mid:2
a=sendonly
a=rtcp-mux
a=rtpmap:96 VP8/90000
a=rtcp-fb:96 nack
a=rtcp-fb:96 nack pli";

        /// <summary>
        /// A WebRTC offer with audio and real-time text over RTP (t140 and red).
        /// </summary>
        public const string WebRtcAudioTextOffer =
@"v=0
o=- 9100 1 IN IP4 0.0.0.0
s=-
t=0 0
a=group:BUNDLE 0 1
m=audio 9 UDP/TLS/RTP/SAVPF 0
c=IN IP4 0.0.0.0
a=ice-ufrag:txt1
a=ice-pwd:TextIcePasswordPlaceholder0001
" + FINGERPRINT + @"
a=setup:actpass
a=mid:0
a=sendrecv
a=rtcp-mux
a=rtpmap:0 PCMU/8000
m=text 9 UDP/TLS/RTP/SAVPF 98 99
c=IN IP4 0.0.0.0
a=ice-ufrag:txt1
a=ice-pwd:TextIcePasswordPlaceholder0001
" + FINGERPRINT + @"
a=setup:actpass
a=mid:1
a=sendrecv
a=rtcp-mux
a=rtpmap:98 t140/1000
a=rtpmap:99 red/1000
a=fmtp:99 98/98/98";

        /// <summary>
        /// A WebRTC offer with audio and a T.140 data channel agreed in the SDP (RFC 8864), as the
        /// softphone's TextPeerConnection uses.
        /// </summary>
        public const string WebRtcDcmapOffer =
@"v=0
o=- 9200 1 IN IP4 0.0.0.0
s=-
t=0 0
a=group:BUNDLE 0 1
m=audio 9 UDP/TLS/RTP/SAVPF 0
c=IN IP4 0.0.0.0
a=ice-ufrag:dcm1
a=ice-pwd:DcmapIcePasswordPlaceholder001
" + FINGERPRINT + @"
a=setup:actpass
a=mid:0
a=sendrecv
a=rtcp-mux
a=rtpmap:0 PCMU/8000
m=application 9 UDP/DTLS/SCTP webrtc-datachannel
c=IN IP4 0.0.0.0
a=ice-ufrag:dcm1
a=ice-pwd:DcmapIcePasswordPlaceholder001
" + FINGERPRINT + @"
a=setup:actpass
a=mid:1
a=sctp-port:5000
a=max-message-size:262144
a=dcmap:1 label=""t140"";subprotocol=""t140""";

        /// <summary>
        /// A data channel on a transport we don't support (plain SCTP over UDP, no DTLS).
        /// </summary>
        public const string WebRtcUnsupportedDataChannelOffer =
@"v=0
o=- 9300 1 IN IP4 0.0.0.0
s=-
t=0 0
a=group:BUNDLE 0
m=application 9 UDP/SCTP webrtc-datachannel
c=IN IP4 0.0.0.0
a=ice-ufrag:dcu1
a=ice-pwd:DcUnsupportedIcePassword00001
" + FINGERPRINT + @"
a=setup:actpass
a=mid:0
a=sctp-port:5000";

        // ---------------------------------------------------------------
        // Issue #1789: the offers that showed the answer not lining up with
        // the offer (unknown-kind, bad-port, two-data-channels, no-mid) and
        // the control (audio-video). As the report's host sent them: audio
        // 0 8 101, video 97 (VP8).
        // ---------------------------------------------------------------

        private const string ISSUE_1789_SESSION =
@"v=0
o=- 1789 1 IN IP4 127.0.0.1
s=-
t=0 0
";

        private const string ISSUE_1789_TRANSPORT =
@"c=IN IP4 127.0.0.1
a=ice-ufrag:i1789
a=ice-pwd:Issue1789IcePasswordPlaceholder
" + FINGERPRINT + @"
a=setup:actpass
a=rtcp-mux
";

        private const string ISSUE_1789_AUDIO =
@"a=sendrecv
a=rtpmap:0 PCMU/8000
a=rtpmap:8 PCMA/8000
a=rtpmap:101 telephone-event/8000
a=fmtp:101 0-16
";

        private const string ISSUE_1789_VIDEO =
@"m=video 40002 UDP/TLS/RTP/SAVPF 97
" + ISSUE_1789_TRANSPORT + @"a=mid:1
a=sendrecv
a=rtpmap:97 VP8/90000
";

        private const string ISSUE_1789_DATA =
@"m=application 40004 UDP/DTLS/SCTP webrtc-datachannel
" + ISSUE_1789_TRANSPORT + @"a=sctp-port:5000
";

        public const string Issue1789AudioVideo =
            ISSUE_1789_SESSION + "a=group:BUNDLE 0 1\n" +
            "m=audio 40000 UDP/TLS/RTP/SAVPF 0 8 101\n" + ISSUE_1789_TRANSPORT + "a=mid:0\n" + ISSUE_1789_AUDIO +
            ISSUE_1789_VIDEO;

        public const string Issue1789UnknownKind =
            ISSUE_1789_SESSION + "a=group:BUNDLE 0 1\n" +
            "m=control 40000 UDP/TLS/RTP/SAVPF 96\n" + ISSUE_1789_TRANSPORT + "a=mid:0\n" +
            ISSUE_1789_VIDEO;

        public const string Issue1789BadPort =
            ISSUE_1789_SESSION + "a=group:BUNDLE 0 1\n" +
            "m=audio abc UDP/TLS/RTP/SAVPF 0 8 101\n" + ISSUE_1789_TRANSPORT + "a=mid:0\n" + ISSUE_1789_AUDIO +
            ISSUE_1789_VIDEO;

        public static readonly string Issue1789TwoDataChannels =
            ISSUE_1789_SESSION + "a=group:BUNDLE 0 1 2 3\n" +
            "m=audio 40000 UDP/TLS/RTP/SAVPF 0 8 101\n" + ISSUE_1789_TRANSPORT + "a=mid:0\n" + ISSUE_1789_AUDIO +
            ISSUE_1789_DATA + "a=mid:1\n" +
            ISSUE_1789_DATA + "a=mid:2\n" +
            ISSUE_1789_VIDEO.Replace("a=mid:1", "a=mid:3");

        public const string Issue1789NoMid =
            ISSUE_1789_SESSION + "a=group:BUNDLE 1\n" +
            "m=audio 40000 UDP/TLS/RTP/SAVPF 0 8 101\n" + ISSUE_1789_TRANSPORT + ISSUE_1789_AUDIO +
            ISSUE_1789_VIDEO;
    }
}
