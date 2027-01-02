//-----------------------------------------------------------------------------
// Filename: SipSdpProfile.cs
//
// Description: The SIP side of SdpBuilder: one connection address, a port per
// stream, b=TIAS, rtcp-mux and SDES.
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
    /// SIP offers and answers (<see cref="RTPSession"/>): the session's connection address, each
    /// stream's own RTP port, b=TIAS, rtcp-mux where it's wanted or offered, and SDES crypto lines
    /// (mandatory or best effort). No header extensions or grouping.
    /// </summary>
    internal sealed class SipSdpProfile : ISdpTransportProfile
    {
        /// <summary>The address for the session's c= line.</summary>
        public IPAddress ConnectionAddress { get; set; }

        /// <summary>Mandatory SDES: every stream is SRTP, keyed by the SDP's crypto lines.</summary>
        public bool UseSdpCryptoNegotiation { get; set; }

        /// <summary>Best-effort SDES: crypto on RTP/AVP, which a far end without SRTP can ignore.</summary>
        public bool UseSdpCryptoBestEffort { get; set; }

        /// <summary>The SDES crypto suites we offer, in order.</summary>
        public List<SDPSecurityDescription.CryptoSuites> SrtpCryptoSuites { get; set; } = new List<SDPSecurityDescription.CryptoSuites>();

        public bool UsesHeaderExtensions => false;

        public void AddSessionLines(SDP sdp)
        {
            sdp.Connection = new SDPConnectionInformation(ConnectionAddress);
        }

        /// <summary>
        /// None: a new stream's m-line has no MID when there's a remote description.
        /// </summary>
        public string GetNewMediaID(int mlineIndex) => SDP.MEDIA_INDEX_TAG_NOT_PRESENT;

        /// <summary>
        /// Port zero rejects the stream (RFC 3264 section 6), so it's only for one we can't take: no formats
        /// in common, a placeholder track (created inactive) for media we don't have, or in an answer a
        /// stream the offer declined with port zero (section 8.2). An inactive stream, a call on hold, is
        /// still accepted: it's answered on our port, marked inactive (section 6.1).
        /// </summary>
        public int GetPort(SdpBuildStream stream, SdpType mode, SDPMediaAnnouncement previous)
        {
            bool isDeclined = stream.Formats == null || stream.Formats.Count == 0 ||
                stream.DefaultStreamStatus == MediaStreamStatusEnum.Inactive ||
                (mode == SdpType.answer && previous?.Port == 0);

            return isDeclined ? 0 : stream.RtpPort;
        }

        public void AddMediaLines(SDPMediaAnnouncement announcement, SdpBuildStream stream, SdpType mode, SDPMediaAnnouncement previous, SdpBuildResult result)
        {
            int rtpPort = announcement.Port;
            bool isAnswer = mode == SdpType.answer;

            // Best-effort SDES: crypto on every stream that hasn't settled on plain RTP, on
            // RTP/AVP so a far end without SRTP can ignore it, unless the far end uses RTP/SAVP.
            // Mandatory SDES: crypto on every stream, except a declined one (port zero) in an
            // answer: the offer's line for it often has no keys to answer, and a stream that
            // carries no media needs none. E.g. MicroSIP declines our real-time text, then puts
            // the call on hold (as it does before an attended transfer) with "m=text 0 RTP/SAVP"
            // and no crypto.
            bool offerSdes = (UseSdpCryptoNegotiation && !(isAnswer && rtpPort == 0)) ||
                (UseSdpCryptoBestEffort && !stream.IsPlainRtpAgreed && rtpPort != 0);
            announcement.Transport = UseSdpCryptoNegotiation || (offerSdes && stream.UsesSecureProfile) ?
                RTPSession.RTP_SECUREMEDIA_PROFILE : RTPSession.RTP_MEDIA_PROFILE;

            if (stream.MaximumBandwidth > 0)
            {
                announcement.TIASBandwidth = stream.MaximumBandwidth;
            }

            // RFC 5761 section 5.1.1: an answer has it only if the offer did, and ours whenever it did.
            if (rtpPort != 0 && (isAnswer ? previous?.HasRtcpMux == true : stream.OffersRtcpMux))
            {
                announcement.AddExtra(RTCPeerConnection.RTCP_MUX_ATTRIBUTE);
                result.RtcpMuxStreams.Add(stream.Stream);
            }

            if (offerSdes)
            {
                AddCrypto(announcement, stream, mode, previous, result);
            }
        }

        /// <summary>
        /// None: an image (T.38), application or other m-line is rejected.
        /// </summary>
        public SDPMediaAnnouncement AnswerOtherMedia(SDP answer, SDP offer, SDPMediaAnnouncement offered, ILogger logger) => null;

        public void Finish(SDP sdp, SdpType mode, SDP remoteDescription, int streamCount, SdpBuildResult result, ILogger logger)
        { }

        /// <summary>
        /// Adds our SDES crypto lines to a stream's m-line, and records the keys for the session to set up.
        /// </summary>
        private void AddCrypto(SDPMediaAnnouncement announcement, SdpBuildStream stream, SdpType mode, SDPMediaAnnouncement previous, SdpBuildResult result)
        {
            List<SDPSecurityDescription> setup = null;

            if (mode == SdpType.offer)
            {
                if (stream.LocalSecurityDescription == null)
                {
                    // First time security negotiation in SDP offer: a key for each suite we support.
                    uint tag = 1;
                    foreach (SDPSecurityDescription.CryptoSuites cryptoSuite in SrtpCryptoSuites)
                    {
                        announcement.SecurityDescriptions.Add(SDPSecurityDescription.CreateNew(tag, cryptoSuite));
                        tag++;
                    }

                    setup = announcement.SecurityDescriptions;
                }
                else
                {
                    // Reuse negotiated security in SDP offer.
                    announcement.SecurityDescriptions.Add(stream.LocalSecurityDescription);
                }
            }
            else
            {
                var offeredSecurityDescriptions = previous?.SecurityDescriptions;

                // Our keys from before are reused if the offer still has the line they answered. A re-offer
                // that doesn't (new keys on another suite or tag, RFC 4568 section 7.1.4) gets new keys,
                // as a first offer does.
                var reusable = stream.LocalSecurityDescription == null ? null :
                    offeredSecurityDescriptions?.FirstOrDefault(s => s.Tag == stream.LocalSecurityDescription.Tag && s.CryptoSuite == stream.LocalSecurityDescription.CryptoSuite);

                if (reusable != null)
                {
                    announcement.SecurityDescriptions.Add(stream.LocalSecurityDescription);

                    // The offer's keys changed (setRemoteDescription then left the negotiation
                    // open): a far end that rekeyed, or another one taking the call over (an INVITE
                    // with Replaces, after an attended transfer). Build the contexts again with
                    // their new key, or what they send can't be decrypted. An offer with the same
                    // keys (hold, say) keeps the contexts, and with them the rollover counters.
                    if (!stream.IsSrtpNegotiationComplete)
                    {
                        setup = announcement.SecurityDescriptions;
                    }
                }
                else
                {
                    // New keys of ours for the first offered line with a suite we support.
                    var sec = offeredSecurityDescriptions?.FirstOrDefault(s => SrtpCryptoSuites.Contains(s.CryptoSuite));
                    if (sec == null)
                    {
                        throw new ApplicationException("Error creating crypto attribute for SDP answer. No compatible offer.");
                    }

                    announcement.SecurityDescriptions.Add(SDPSecurityDescription.CreateNew(sec.Tag, sec.CryptoSuite));
                    setup = announcement.SecurityDescriptions;
                }
            }

            result.LocalKeys.Add(new SdpLocalKeys { Stream = stream.Stream, SecurityDescriptions = setup, Type = mode });
        }
    }
}
