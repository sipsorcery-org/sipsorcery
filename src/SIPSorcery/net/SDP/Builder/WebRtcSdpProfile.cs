//-----------------------------------------------------------------------------
// Filename: WebRtcSdpProfile.cs
//
// Description: The WebRTC side of SdpBuilder: ICE, DTLS, rtcp-mux, header
// extensions, the data channel m-line and BUNDLE.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Net
{
    /// <summary>
    /// WebRTC offers and answers (<see cref="RTCPeerConnection"/>): every m-line on the one ICE transport,
    /// with its default candidate as the connection address and port, rtcp-mux, ICE credentials, the DTLS
    /// fingerprint and setup role, RTP header extensions, the data channel m-line, and BUNDLE.
    /// </summary>
    /// <remarks>
    /// From https://tools.ietf.org/html/draft-ietf-mmusic-ice-sip-sdp-39#section-4.2.5:
    ///   "The transport address from the peer for the default destination
    ///   is set to IPv4/IPv6 address values "0.0.0.0"/"::" and port value
    ///   of "9".  This MUST NOT be considered as a ICE failure by the peer
    ///   agent and the ICE processing MUST continue as usual."
    /// </remarks>
    internal sealed class WebRtcSdpProfile : ISdpTransportProfile
    {
        /// <summary>The RTP m-lines' protocol: UDP/TLS/RTP/SAVP, or UDP/TLS/RTP/SAVPF.</summary>
        public string MediaProfile { get; set; }

        /// <summary>
        /// The default destination for every m-line's c= line and port: one of the candidates going in the
        /// SDP, as RFC 8839 section 4.2.1.1 has it, or with none the placeholder 0.0.0.0 (or ::) and port 9
        /// that section 4.2.5 allows for trickle ICE.
        /// </summary>
        public IPAddress DefaultAddress { get; set; } = IPAddress.Any;

        public int DefaultPort { get; set; } = SDP.IGNORE_RTP_PORT_NUMBER;

        public string IceUfrag { get; set; }

        public string IcePwd { get; set; }

        /// <summary>
        /// The DTLS setup role on every m-line: actpass in an offer with no DTLS transport yet, and in an
        /// answer active or passive, never actpass (RFC 4145 section 4.1).
        /// </summary>
        public IceRolesEnum Role { get; set; }

        public string DtlsFingerprint { get; set; }

        /// <summary>Our ICE candidates, or null to leave them out.</summary>
        public List<string> IceCandidates { get; set; }

        /// <summary>Whether ICE gathering is complete, so the candidates end with a=end-of-candidates.</summary>
        public bool EndOfCandidates { get; set; }

        /// <summary>Whether there's a data channel m-line: we have data channels, or the remote description has one.</summary>
        public bool IncludeDataChannel { get; set; }

        /// <summary>
        /// The offer's SCTP port was zero, so the answer's is too (RFC 8841 section 10.3).
        /// </summary>
        public bool IsRemoteSctpPortZero { get; set; }

        public bool UsesHeaderExtensions => true;

        public void AddSessionLines(SDP sdp)
        { }

        public string GetNewMediaID(int mlineIndex) => mlineIndex.ToString();

        /// <summary>
        /// The default candidate's port. All the m-lines are bundled on one ICE transport, so they all share it.
        /// </summary>
        public int GetPort(SdpBuildStream stream, SdpType mode, SDPMediaAnnouncement previous) => DefaultPort;

        public void AddMediaLines(SDPMediaAnnouncement announcement, SdpBuildStream stream, SdpType mode, SDPMediaAnnouncement previous, SdpBuildResult result)
        {
            // An answer's protocol is exactly the offer's (RFC 9429 sections 5.1.2 and 5.3.1).
            announcement.Transport = mode == SdpType.answer && previous != null ? previous.Transport : MediaProfile;
            announcement.Connection = new SDPConnectionInformation(DefaultAddress);

            // RTCP is multiplexed with RTP (a=rtcp-mux), so a=rtcp names the same address and port
            // (RFC 5761 section 5.1.3). A peer that checks the default against the candidates (pjsip)
            // otherwise finds no match for the RTP component and, seeing an a=rtcp line, expects a second
            // (RTCP) component it has no candidates for.
            announcement.AddExtra(RTCPeerConnection.RTCP_MUX_ATTRIBUTE);
            announcement.AddExtra(GetRtcpAttribute());

            AddTransport(announcement);
        }

        /// <summary>
        /// The data channel, for the offer's data channel m-line that <see cref="GetDataChannel"/> takes. Any
        /// other application m-line is rejected.
        /// </summary>
        public SDPMediaAnnouncement AnswerOtherMedia(SDP answer, SDP offer, SDPMediaAnnouncement offered, ILogger logger)
        {
            if (offered.Media != SDPMediaTypesEnum.application || !IncludeDataChannel)
            {
                return null;
            }

            if (offered != GetDataChannel(offer))
            {
                if (!SdpNegotiator.IsDeclined(offered, offer, true))
                {
                    logger.LogWarning("The offer's application m-line on {Transport} is rejected: a peer connection has one data channel m-line, with SCTP over DTLS.", offered.Transport);
                }

                return null;
            }

            return CreateDataChannel(offered.MLineIndex, offered.MediaID, offered.Transport);
        }

        /// <summary>
        /// A description's data channel m-line: its first application m-line on SCTP over DTLS that isn't
        /// declined (port 0 outside the BUNDLE group, RFC 9143 section 7.5.3), or null if it has none. A peer
        /// connection has one SCTP association, so a second one is rejected, as is one on a transport we don't
        /// have, such as SCTP over plain UDP.
        /// </summary>
        internal static SDPMediaAnnouncement GetDataChannel(SDP description)
            => description?.Media.FirstOrDefault(x => x.Media == SDPMediaTypesEnum.application &&
                IsDtlsDataChannel(x) && !SdpNegotiator.IsDeclined(x, description, true));

        /// <summary>Whether an application m-line is a data channel on SCTP over DTLS (RFC 8841).</summary>
        internal static bool IsDtlsDataChannel(SDPMediaAnnouncement announcement)
            => announcement.Transport == RTCPeerConnection.RTP_MEDIA_DATACHANNEL_UDPDTLS_PROFILE ||
                announcement.Transport == RTCPeerConnection.RTP_MEDIA_DATACHANNEL_DTLS_PROFILE;

        public void Finish(SDP sdp, SdpType mode, SDP remoteDescription, int streamCount, SdpBuildResult result, ILogger logger)
        {
            if (mode == SdpType.answer)
            {
                FinishAnswer(sdp, remoteDescription, result);
                return;
            }

            if (IncludeDataChannel)
            {
                AddDataChannel(sdp, remoteDescription, streamCount);
            }

            // Set the Bundle attribute to indicate all media announcements are being multiplexed.
            if (sdp.Media?.Count > 0)
            {
                var bundledAnnouncements = sdp.Media.OrderBy(x => x.MLineIndex).ThenBy(x => x.MediaID).ToList();

                sdp.Group = RTCPeerConnection.BUNDLE_ATTRIBUTE;
                foreach (var ann in bundledAnnouncements)
                {
                    sdp.Group += $" {ann.MediaID}";
                }

                result.BundledMedia = bundledAnnouncements;

                // Per RFC 8843 the ICE attributes are only read from the m= section matching the
                // BUNDLE-tag, which is the first identification-tag in the a=group:BUNDLE list.
                //
                // An offer has them on every m= section: they all share the one transport, and a peer that
                // doesn't do BUNDLE (pjsip) reads each m= section on its own. With no candidates, the
                // section's default (its c= and a=rtcp, the same transport) matches nothing, and pjsip,
                // seeing a=rtcp, expects a second (RTCP) component and fails the call with "406 Failed
                // creating media transport". A BUNDLE peer ignores the copies (RFC 8843 7.1.3), and
                // setRemoteDescription drops the repeated candidates when SIPSorcery gets them. A re-offer
                // after a BUNDLE answer has them on the BUNDLE-tag m= section only.
                if (IceCandidates != null)
                {
                    bool remoteBundled = remoteDescription?.Group?.StartsWith(RTCPeerConnection.BUNDLE_ATTRIBUTE) == true;
                    if (remoteDescription == null || !remoteBundled)
                    {
                        bundledAnnouncements.ForEach(AddIceCandidates);
                    }
                    else
                    {
                        AddIceCandidates(bundledAnnouncements[0]);
                    }
                }
            }
        }

        /// <summary>
        /// An answer's BUNDLE group, candidates and SCTP port.
        /// </summary>
        /// <remarks>
        /// The group has the accepted m-lines the offer's BUNDLE group has, in its order, so the first, the
        /// answerer's BUNDLE-tag, is the offer's first that isn't rejected (RFC 9143 section 7.3.1). A rejected
        /// m-line's MID is left out (section 7.3.3, RFC 5888 section 9.2). There's no group if the offer had
        /// none (RFC 9143 section 7.3), or if one of its m-lines has no MID (RFC 5888 section 6). The
        /// candidates go on the BUNDLE-tag m-line, and on every accepted m-line outside the group; a rejected
        /// one has none (RFC 9429 section 5.3.1).
        ///
        /// An offerer-tagged audio, video or text m-line rejected for want of a format in common rejects the
        /// whole group (RFC 9429 section 5.3.1). The negotiator has rejected the group's other RTP m-lines
        /// already; a data channel in it is rejected here.
        /// </remarks>
        private void FinishAnswer(SDP sdp, SDP offer, SdpBuildResult result)
        {
            var offerTags = SdpNegotiator.GetBundleTags(offer);
            if (offerTags?.Count > 0 && offer.Media.All(x => !string.IsNullOrEmpty(x.MediaID)))
            {
                RejectGroupWithRejectedTag(sdp, offer, offerTags);
            }
            else
            {
                offerTags = null;
            }

            var accepted = sdp.Media.Where(x => x.Port != 0).OrderBy(x => x.MLineIndex).ToList();
            var bundled = new List<SDPMediaAnnouncement>();

            if (offerTags != null)
            {
                foreach (var tag in offerTags)
                {
                    var answered = accepted.FirstOrDefault(x => x.MediaID == tag);
                    if (answered != null && !bundled.Contains(answered))
                    {
                        bundled.Add(answered);
                    }
                }
            }

            if (bundled.Count > 0)
            {
                sdp.Group = RTCPeerConnection.BUNDLE_ATTRIBUTE + string.Concat(bundled.Select(x => $" {x.MediaID}"));
                result.BundledMedia = bundled;
            }

            if (IceCandidates != null)
            {
                foreach (var announcement in accepted.Where(x => bundled.Count == 0 || x == bundled[0] || !bundled.Contains(x)))
                {
                    AddIceCandidates(announcement);
                }
            }

            // RFC 8841 section 10.3: an offer with an SCTP port of zero gets one in the answer too.
            if (IsRemoteSctpPortZero)
            {
                foreach (var dataChannelAnnouncement in sdp.Media.Where(x => x.Media == SDPMediaTypesEnum.application && x.Port != 0))
                {
                    dataChannelAnnouncement.SctpPort = 0;
                }
            }
        }

        private static void RejectGroupWithRejectedTag(SDP sdp, SDP offer, List<string> offerTags)
        {
            // The answer has the offer's m-lines in its order, so they're matched by position.
            int taggedIndex = offer.Media.FindIndex(x => x.MediaID == offerTags[0]);
            var tagged = taggedIndex < 0 ? null : offer.Media[taggedIndex];
            var answeredTag = taggedIndex < 0 || taggedIndex >= sdp.Media.Count ? null : sdp.Media[taggedIndex];

            bool isRtp = tagged?.Media == SDPMediaTypesEnum.audio || tagged?.Media == SDPMediaTypesEnum.video || tagged?.Media == SDPMediaTypesEnum.text;
            if (!isRtp || tagged.Port == 0 || answeredTag == null || answeredTag.Port != 0)
            {
                return;
            }

            for (int i = 0; i < sdp.Media.Count && i < offer.Media.Count; i++)
            {
                var answered = sdp.Media[i];
                if (answered.Port != 0 && offerTags.Contains(answered.MediaID))
                {
                    var rejected = SdpBuilder.CreateRejectedLine(sdp, offer.Media[i]);
                    rejected.MLineIndex = answered.MLineIndex;
                    sdp.Media[i] = rejected;
                }
            }
        }

        /// <summary>
        /// An offer's data channel m-line: in the place the last exchange gave it, or, for a data channel
        /// created since an exchange that had none, a new m-line after the existing ones and any new stream's
        /// (RFC 3264 section 8.1, W3C WebRTC section 6.1).
        /// </summary>
        private void AddDataChannel(SDP sdp, SDP remoteDescription, int streamCount)
        {
            if (remoteDescription == null)
            {
                sdp.Media.Add(CreateDataChannel(streamCount, streamCount.ToString(), RTCPeerConnection.RTP_MEDIA_DATACHANNEL_UDPDTLS_PROFILE));
                return;
            }

            (int mindex, string midTag) = remoteDescription.GetIndexForMediaType(SDPMediaTypesEnum.application, 0);

            if (mindex == SDP.MEDIA_INDEX_NOT_PRESENT)
            {
                mindex = Math.Max(remoteDescription.Media.Count, sdp.Media.Count == 0 ? 0 : sdp.Media.Max(x => x.MLineIndex) + 1);
                midTag = GetNewMediaID(mindex);
            }

            sdp.Media.Add(CreateDataChannel(mindex, midTag, RTCPeerConnection.RTP_MEDIA_DATACHANNEL_UDPDTLS_PROFILE));
        }

        private SDPMediaAnnouncement CreateDataChannel(int mindex, string midTag, string transport)
        {
            var dataChannelAnnouncement = new SDPMediaAnnouncement(
                SDPMediaTypesEnum.application,
                DefaultPort,
                new List<SDPApplicationMediaFormat> { new SDPApplicationMediaFormat(RTCPeerConnection.SDP_DATACHANNEL_FORMAT_ID) });
            dataChannelAnnouncement.Transport = transport;
            dataChannelAnnouncement.Connection = new SDPConnectionInformation(DefaultAddress);

            dataChannelAnnouncement.SctpPort = RTCPeerConnection.SCTP_DEFAULT_PORT;
            // The local receive limit, not sctp.maxMessageSize which is capped by the remote peer's limit.
            dataChannelAnnouncement.MaxMessageSize = RTCSctpTransport.SCTP_DEFAULT_MAX_MESSAGE_SIZE;
            dataChannelAnnouncement.MLineIndex = mindex;
            dataChannelAnnouncement.MediaID = midTag;
            AddTransport(dataChannelAnnouncement);

            return dataChannelAnnouncement;
        }

        /// <summary>
        /// The ICE credentials and options, the DTLS role and the fingerprint, which every m-line has.
        /// </summary>
        private void AddTransport(SDPMediaAnnouncement announcement)
        {
            announcement.IceUfrag = IceUfrag;
            announcement.IcePwd = IcePwd;
            announcement.IceOptions = RTCPeerConnection.ICE_OPTIONS;
            announcement.IceRole = Role;
            announcement.DtlsFingerprint = DtlsFingerprint;
        }

        private void AddIceCandidates(SDPMediaAnnouncement announcement)
        {
            announcement.IceCandidates = new List<string>(IceCandidates);

            if (EndOfCandidates)
            {
                announcement.AddExtra($"a={SDP.END_ICE_CANDIDATES_ATTRIBUTE}");
            }
        }

        private string GetRtcpAttribute()
        {
            string addressType = DefaultAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ?
                SDPConnectionInformation.CONNECTION_ADDRESS_TYPE_IPV6 : SDPConnectionInformation.CONNECTION_ADDRESS_TYPE_IPV4;
            return $"a=rtcp:{DefaultPort} IN {addressType} {DefaultAddress}";
        }
    }
}
