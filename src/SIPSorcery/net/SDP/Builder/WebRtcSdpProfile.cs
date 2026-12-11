//-----------------------------------------------------------------------------
// Filename: WebRtcSdpProfile.cs
//
// Description: The WebRTC side of SdpBuilder: ICE, DTLS, rtcp-mux, header
// extensions, the data channel m-line and BUNDLE.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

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
            announcement.Transport = MediaProfile;
            announcement.Connection = new SDPConnectionInformation(DefaultAddress);

            // RTCP is multiplexed with RTP (a=rtcp-mux), so a=rtcp names the same address and port
            // (RFC 5761 section 5.1.3). A peer that checks the default against the candidates (pjsip)
            // otherwise finds no match for the RTP component and, seeing an a=rtcp line, expects a second
            // (RTCP) component it has no candidates for.
            announcement.AddExtra(RTCPeerConnection.RTCP_MUX_ATTRIBUTE);
            announcement.AddExtra(GetRtcpAttribute());

            AddTransport(announcement);
        }

        public void Finish(SDP sdp, SdpType mode, SDP remoteDescription, int streamCount, SdpBuildResult result, ILogger logger)
        {
            if (IncludeDataChannel)
            {
                AddDataChannel(sdp, mode, remoteDescription, streamCount, logger);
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
                // The media announcements are not generated in m= line order (the local media
                // stream list is always ordered audio, video, text) so the candidates have to be
                // placed on the BUNDLE-tag announcement rather than the first announcement that
                // happens to get generated (issue #1763).
                //
                // An answer to a BUNDLE offer has them there only. An offer, or an answer to an
                // offer without BUNDLE, has them on every m= section: they all share the one
                // transport, and a peer that doesn't do BUNDLE (pjsip) reads each m= section on
                // its own. With no candidates, the section's default (its c= and a=rtcp, the
                // same transport) matches nothing, and pjsip, seeing a=rtcp, expects a second
                // (RTCP) component and fails the call with "406 Failed creating media transport".
                // A BUNDLE peer ignores the copies (RFC 8843 7.1.3), and setRemoteDescription
                // drops the repeated candidates when SIPSorcery gets them.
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

            // RFC 8841 section 10.3: an offer with an SCTP port of zero gets one in the answer too.
            if (mode == SdpType.answer && IsRemoteSctpPortZero)
            {
                foreach (var dataChannelAnnouncement in sdp.Media.Where(x => x.Media == SDPMediaTypesEnum.application))
                {
                    dataChannelAnnouncement.SctpPort = 0;
                }
            }
        }

        private void AddDataChannel(SDP sdp, SdpType mode, SDP remoteDescription, int streamCount, ILogger logger)
        {
            (int mindex, string midTag) = remoteDescription == null ?
                (streamCount, streamCount.ToString()) :
                remoteDescription.GetIndexForMediaType(SDPMediaTypesEnum.application, 0);

            if (mindex == SDP.MEDIA_INDEX_NOT_PRESENT)
            {
                logger.LogWarning("Media announcement for data channel establishment omitted due to no reciprocal remote announcement.");
                return;
            }

            var dataChannelAnnouncement = new SDPMediaAnnouncement(
                SDPMediaTypesEnum.application,
                DefaultPort,
                new List<SDPApplicationMediaFormat> { new SDPApplicationMediaFormat(RTCPeerConnection.SDP_DATACHANNEL_FORMAT_ID) });
            dataChannelAnnouncement.Transport = RTCPeerConnection.RTP_MEDIA_DATACHANNEL_UDPDTLS_PROFILE;
            dataChannelAnnouncement.Connection = new SDPConnectionInformation(DefaultAddress);

            dataChannelAnnouncement.SctpPort = RTCPeerConnection.SCTP_DEFAULT_PORT;
            // The local receive limit, not sctp.maxMessageSize which is capped by the remote peer's limit.
            dataChannelAnnouncement.MaxMessageSize = RTCSctpTransport.SCTP_DEFAULT_MAX_MESSAGE_SIZE;
            dataChannelAnnouncement.MLineIndex = mindex;
            dataChannelAnnouncement.MediaID = midTag;
            AddTransport(dataChannelAnnouncement);

            sdp.Media.Add(dataChannelAnnouncement);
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
