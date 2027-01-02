//-----------------------------------------------------------------------------
// Filename: SdpNegotiator.cs
//
// Description: Negotiates a remote SDP offer or answer against a snapshot of our
// media streams, without changing anything. RTPSession.SetRemoteDescription
// negotiates with it, then applies a result that succeeded (the design is in
// docs/sdp-negotiation-refactor.md).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Negotiates a remote description against a snapshot of our media streams. It changes nothing:
    /// the result says what each audio, video and text m-line does to the stream it's matched to, or
    /// why the description fails. Everything that can make a description fail is checked here, so
    /// <see cref="RTPSession.SetRemoteDescription(SdpType, SDP)"/> applies a result that succeeded
    /// without failing part way, and one that failed leaves the session as it was (RFC 3261 section
    /// 14.1, RFC 9429 section 5.9).
    /// </summary>
    internal static class SdpNegotiator
    {
        /// <summary>
        /// Negotiates a remote offer or answer.
        /// </summary>
        /// <param name="sdpType">Whether the remote description is an offer or an answer.</param>
        /// <param name="remote">The remote description.</param>
        /// <param name="ours">Our side. The FEC bindings this description agrees are recorded in a copy, which
        /// the result has.</param>
        public static SdpNegotiationResult Negotiate(SdpType sdpType, SDP remote, SdpNegotiationSnapshot ours)
        {
            if (remote == null)
            {
                throw new ArgumentNullException(nameof(remote));
            }

            if (ours == null)
            {
                throw new ArgumentNullException(nameof(ours));
            }

            if (remote.Media == null)
            {
                return SdpNegotiationResult.Failed(SetDescriptionResultEnum.Error, "The description has no media list.");
            }

            // A description the parser couldn't read all of isn't the one the remote party sent, so it's rejected
            // whole rather than used without what couldn't be read (RFC 9429 section 5.8).
            if (remote.Unreadable?.Count > 0)
            {
                return SdpNegotiationResult.Failed(SetDescriptionResultEnum.MalformedDescription, string.Join(" ", remote.Unreadable));
            }

            if (remote.Media.Count == 0)
            {
                return SdpNegotiationResult.Failed(SetDescriptionResultEnum.NoRemoteMedia, "The description has no m-lines.");
            }

            if (remote.Media.Count == 1)
            {
                var kind = remote.Media[0].Media;
                if (kind == SDPMediaTypesEnum.audio || kind == SDPMediaTypesEnum.video || kind == SDPMediaTypesEnum.text)
                {
                    var streams = ours.GetStreams(kind);
                    if (streams.Count == 0 || streams[0].LocalTrack == null)
                    {
                        return SdpNegotiationResult.Failed(SetDescriptionResultEnum.NoMatchingMediaType, $"The description's only m-line is {kind}, and we have no {kind} track.");
                    }
                }
            }

            IPAddress connectionAddress = null;
            if (remote.Connection != null && !string.IsNullOrEmpty(remote.Connection.ConnectionAddress) &&
                !IPAddress.TryParse(remote.Connection.ConnectionAddress, out connectionAddress))
            {
                return SdpNegotiationResult.Failed(SetDescriptionResultEnum.Error, $"The session connection address {remote.Connection.ConnectionAddress} isn't an IP address.");
            }

            // An answer that leaves a stream with no format it can use is rejected before anything else: it
            // doesn't answer our offer (RFC 3264 section 6.1). An offer's m-line like that is rejected on its
            // own, below.
            if (sdpType == SdpType.answer)
            {
                var formatsResult = CheckRemoteFormats(sdpType, remote, ours);
                if (formatsResult != SetDescriptionResultEnum.OK)
                {
                    return SdpNegotiationResult.Failed(formatsResult, "A stream has no format in common with the description.");
                }
            }

            var fec = ours.CopyFec();
            fec.SetNegotiationScope(remote.Media, ours.IsMediaMultiplexed);

            var result = new SdpNegotiationResult { Fec = fec };
            int audioCount = 0;
            int videoCount = 0;
            int textCount = 0;

            for (int remoteIndex = 0; remoteIndex < remote.Media.Count; remoteIndex++)
            {
                var announcement = remote.Media[remoteIndex];

                int streamIndex;
                switch (announcement.Media)
                {
                    case SDPMediaTypesEnum.audio:
                        streamIndex = audioCount++;
                        break;
                    case SDPMediaTypesEnum.video:
                        streamIndex = videoCount++;
                        break;
                    case SDPMediaTypesEnum.text:
                        streamIndex = textCount++;
                        break;
                    default:
                        continue;
                }

                var streams = ours.GetStreams(announcement.Media);
                var stream = streamIndex < streams.Count ? streams[streamIndex] : null;

                var media = new SdpMediaNegotiation
                {
                    RemoteIndex = remoteIndex,
                    Kind = announcement.Media,
                    StreamIndex = streamIndex,
                    Stream = stream,
                    MediaID = announcement.MediaID,
                    RemoteStatus = announcement.MediaStreamStatus ?? MediaStreamStatusEnum.SendRecv,
                };

                var failure = NegotiateMedia(sdpType, remote, announcement, connectionAddress, ours, fec, media);
                if (failure != null)
                {
                    return failure;
                }

                result.Media.Add(media);
            }

            if (sdpType == SdpType.offer && ours.IsWebRtc)
            {
                RejectBundleGroupWithItsTag(remote, result);
            }

            // A SIP offer we can take none of fails, so it's answered with a 488 (RFC 3261 section 13.3.1.3),
            // and a re-offer leaves the call as it was (section 14.1), rather than being answered with every
            // m-line rejected. WebRTC answers it that way (RFC 9429 section 5.3.1).
            if (sdpType == SdpType.offer && !ours.IsWebRtc)
            {
                var rejected = result.Media.Where(x => x.Rejected).ToList();
                if (rejected.Count > 0 && !result.Media.Any(x => !x.Rejected && !x.Declined))
                {
                    var reason = rejected.Select(x => x.RejectReason).Where(IsFormatFailure).DefaultIfEmpty(rejected[0].RejectReason).First();
                    return SdpNegotiationResult.Failed(reason, "No m-line of the offer can be taken.");
                }
            }

            // RFC 3264 section 6: an answer has an m-line for each of the offer's. Some leave one out
            // instead (LiveKit's SIP answers an audio and text offer with audio alone), so a stream of
            // ours an answer doesn't mention is taken as declined. Not for multiplexed (BUNDLE) sessions.
            if (sdpType == SdpType.answer && !ours.IsMediaMultiplexed)
            {
                result.Omitted.AddRange(ours.AudioStreams.Skip(audioCount)
                    .Concat(ours.VideoStreams.Skip(videoCount))
                    .Concat(ours.TextStreams.Skip(textCount))
                    .Where(s => s.LocalTrack != null && s.LocalTrack.StreamStatus != MediaStreamStatusEnum.Inactive));
            }

            return result;
        }

        /// <summary>
        /// Checks a WebRTC answer against our offer (RFC 9429 section 5.8.3): the same number of m-lines, each
        /// with the offer's media type and protocol; and no RTCP feedback type on an accepted m-line's format
        /// that the offer's format didn't have (section 5.11). New formats and header extensions are allowed.
        /// A protocol that differs from the offer's only in the feedback profile's F is accepted, see
        /// <see cref="IsSameProfileButFeedback"/>.
        /// </summary>
        /// <returns>Null if it matches, otherwise why not.</returns>
        public static string CheckAnswerMatchesOffer(SDP offer, SDP answer) => CheckAnswerMatchesOffer(offer, answer, out _);

        /// <summary>
        /// Checks a WebRTC answer against our offer, as <see cref="CheckAnswerMatchesOffer(SDP, SDP)"/> does.
        /// </summary>
        /// <param name="tolerated">The first m-line whose protocol differs from the offer's only in the feedback
        /// profile's F, which is accepted but breaks RFC 9429's rule that it be the same: for the caller to log.
        /// Null if there's none.</param>
        /// <returns>Null if it matches, otherwise why not.</returns>
        public static string CheckAnswerMatchesOffer(SDP offer, SDP answer, out string tolerated)
        {
            tolerated = null;

            if (answer.Media.Count != offer.Media.Count)
            {
                return $"The answer has {answer.Media.Count} m-lines, our offer {offer.Media.Count}.";
            }

            for (int i = 0; i < answer.Media.Count; i++)
            {
                var offered = offer.Media[i];
                var answered = answer.Media[i];

                if (answered.Media != offered.Media || answered.UnknownMediaType != offered.UnknownMediaType)
                {
                    return $"m-line {i} is {answered.UnknownMediaType ?? answered.Media.ToString()} in the answer, {offered.UnknownMediaType ?? offered.Media.ToString()} in our offer.";
                }

                if (answered.Transport != offered.Transport)
                {
                    if (!IsSameProfileButFeedback(answered.Transport, offered.Transport))
                    {
                        return $"m-line {i} has protocol {answered.Transport} in the answer, {offered.Transport} in our offer.";
                    }

                    tolerated ??= $"m-line {i} has protocol {answered.Transport} in the answer, {offered.Transport} in our offer";
                }

                if (answered.Port == 0)
                {
                    continue;
                }

                foreach (var format in answered.MediaFormats.Values)
                {
                    // The offer's format: the one with its payload type, or another of the same codec.
                    if (!offered.MediaFormats.TryGetValue(format.ID, out var ours) || !SDPAudioVideoMediaFormat.AreMatch(ours, format))
                    {
                        var sameCodec = offered.MediaFormats.Values.Where(x => SDPAudioVideoMediaFormat.AreMatch(x, format)).ToList();
                        if (sameCodec.Count == 0)
                        {
                            // A format our offer didn't have: allowed, and there's no feedback of ours to compare.
                            continue;
                        }

                        ours = sameCodec[0];
                    }

                    var extra = format.GetRtcpFeedbackMessagesNotIn(ours);
                    if (extra.Count > 0)
                    {
                        return $"m-line {i} answers {format.Rtpmap ?? format.ID.ToString()} with RTCP feedback our offer didn't have ({string.Join(", ", extra)}).";
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Whether two m-line protocols are the same RTP profile but for the F of the feedback profile: RTP/AVP and
        /// RTP/AVPF, or UDP/TLS/RTP/SAVP and UDP/TLS/RTP/SAVPF. RFC 9429 section 5.8.3 wants an answer's protocol
        /// exactly as offered, but the F only "controls the timing rules used for RTCP feedback" (section 5.1.2),
        /// and peers get it wrong both ways: pion, webrtc-rs, werift and aiortc answer UDP/TLS/RTP/SAVPF whatever
        /// the offer has, and SIPSorcery before 2026-12 answered with its own configured profile. Rejecting their
        /// answers would refuse calls that work.
        /// </summary>
        internal static bool IsSameProfileButFeedback(string a, string b) =>
            a != null && b != null && a != b && WithoutFeedback(a) == WithoutFeedback(b);

        /// <summary>The RTP profile without the F of feedback: UDP/TLS/RTP/SAVPF gives UDP/TLS/RTP/SAVP.</summary>
        private static string WithoutFeedback(string profile) =>
            profile.EndsWith("/AVPF", StringComparison.Ordinal) || profile.EndsWith("/SAVPF", StringComparison.Ordinal)
                ? profile.Substring(0, profile.Length - 1)
                : profile;

        /// <summary>
        /// Negotiates one audio, video or text m-line, filling in <paramref name="media"/>.
        /// </summary>
        /// <returns>Null, or the failure the line causes.</returns>
        private static SdpNegotiationResult NegotiateMedia(
            SdpType sdpType,
            SDP remote,
            SDPMediaAnnouncement announcement,
            IPAddress connectionAddress,
            SdpNegotiationSnapshot ours,
            RtpFecPayloadTypes fec,
            SdpMediaNegotiation media)
        {
            var stream = media.Stream;
            var local = stream?.LocalTrack;
            var remoteFormats = announcement.MediaFormats.Values.ToList();

            // RFC 3264 section 6: a port of zero declines this one stream and the rest of the session goes
            // ahead. The formats on a declined line mean nothing, so they aren't matched. Our formats are
            // kept, so a later offer can offer the stream again (RFC 3264 section 8). In a multiplexed
            // (BUNDLE) session port zero on an m-line in the BUNDLE group means bundle-only (RFC 9143 section
            // 6); one outside it is declined (section 7.5.3).
            if (local != null && IsDeclined(announcement, remote, ours))
            {
                media.Declined = true;
                SetUnused(sdpType, media, local, remoteFormats);
                return null;
            }

            var cryptoFailure = NegotiateCrypto(sdpType, announcement, ours, media);
            if (cryptoFailure != null)
            {
                return RejectOrFail(sdpType, media, local, remoteFormats, cryptoFailure);
            }

            List<SDPAudioVideoMediaFormat> agreed;

            if (local == null)
            {
                // No local track: an inactive one takes the remote party's formats that SIPSorcery could send
                // (not H.264 in packetization mode 0, see SDPAudioVideoMediaFormat.CheckCompatible), so a later
                // offer of ours doesn't say another mode for its payload type. Without FEC of its own, a video
                // track keeps none of the remote RED and ULPFEC formats, nor an rtx format for a format it left
                // out (RFC 4588 section 8.1), and an audio track gets the default telephone-event unless a format
                // has its payload ID (as the stream's LocalTrack setter adds it). The remote track keeps the
                // remote party's own.
                agreed = remoteFormats.Where(format => format.CheckCompatible()).ToList();
                if (announcement.Media == SDPMediaTypesEnum.video)
                {
                    agreed = agreed.Where(format => !format.IsRed && !format.IsUlpfec).ToList();
                }
                agreed = SDPAudioVideoMediaFormat.WithoutOrphanRtx(agreed);

                var agreedResult = CheckAgreedFormats(announcement.Media, agreed);
                if (agreedResult != SetDescriptionResultEnum.OK)
                {
                    return RejectOrFail(sdpType, media, local, remoteFormats,
                        SdpNegotiationResult.Failed(agreedResult, $"The {announcement.Media} m-line has no format a stream can use."));
                }

                var localFormats = agreed.ToList();
                if (announcement.Media == SDPMediaTypesEnum.audio && !localFormats.Any(x => x.ID == RTPSession.DEFAULT_DTMF_EVENT_PAYLOAD_ID))
                {
                    localFormats.Add(MediaStream.DefaultRTPEventFormat);
                }

                media.CreatesLocalTrack = true;
                media.RemoteFormats = agreed;
                media.LocalFormats = localFormats;

                // The track made for it has no codec preferences yet; the application can set some before the
                // answer is created.
                if (sdpType == SdpType.offer)
                {
                    media.OfferAgreement = new SdpOfferAgreement { OfferedFormats = remoteFormats, Agreed = agreed, MadeTrackFormats = localFormats };
                }

                // WebRTC audio and video: the transceiver a remote offer's m-line gets receives (W3C WebRTC
                // section 4.4.1.4, "set the session description": a new transceiver is recvonly), so the answer
                // is recvonly where the offer sends, and the remote party's media arrives without a track of the
                // application's. SIP, and text: inactive.
                var placeholderStatus = GetPlaceholderStatus(ours.IsWebRtc, announcement.Media);
                var status = media.RemoteStatus == MediaStreamStatusEnum.Inactive
                    ? MediaStreamStatusEnum.Inactive
                    : MediaStreamStatusType.GetAnswerMediaStreamStatus(media.RemoteStatus, placeholderStatus);
                media.LocalStatus = status;
                media.LocalStatusBeforeAnswer = status != placeholderStatus ? placeholderStatus : (MediaStreamStatusEnum?)null;
            }
            else
            {
                // A remote offer is negotiated against what the track supports, a remote answer against
                // what we offered (section 2.3 of the refactor plan): the track's formats, or the ones codec
                // preferences chose for the offer.
                var offered = sdpType == SdpType.offer ? null : (stream.OfferedFormats ?? local.Capabilities)?.ToList();
                var localFormats = sdpType == SdpType.offer ? local.SupportedCapabilities?.ToList() : offered;
                if (announcement.Media == SDPMediaTypesEnum.video)
                {
                    localFormats = fec.GetNegotiationCapabilities(stream.Stream, localFormats, remoteFormats, sdpType == SdpType.offer);
                }

                agreed = SDPAudioVideoMediaFormat.GetCompatibleFormats(remoteFormats, localFormats);
                if (announcement.Media == SDPMediaTypesEnum.video)
                {
                    // Codec matching ignores payload IDs; FEC keeps the exact pair chosen for this exchange.
                    agreed.RemoveAll(format => (format.IsRed || format.IsUlpfec) &&
                        !localFormats.Any(candidate => candidate.ID == format.ID &&
                            candidate.Kind == format.Kind &&
                            string.Equals(candidate.Rtpmap?.Trim(), format.Rtpmap?.Trim(), StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(candidate.Fmtp?.Trim() ?? string.Empty, format.Fmtp?.Trim() ?? string.Empty, StringComparison.Ordinal)));
                    if (!agreed.Any(format => format.IsRed) || !agreed.Any(format => format.IsUlpfec))
                    {
                        agreed.RemoveAll(format => format.IsRed || format.IsUlpfec);
                    }
                }

                // A track that lists rtx matches every rtx the remote party has, whatever it retransmits;
                // one for a format that isn't agreed goes (RFC 4588 section 8.1).
                agreed = SDPAudioVideoMediaFormat.WithoutOrphanRtx(agreed);

                // The formats in the order of the remote description: a remote offer's, which the answerer sends
                // the most preferred of (RFC 3264 section 6.1), and a remote answer's, whose first the offerer sends
                // (section 7).
                SDPAudioVideoMediaFormat.SortMediaCapability(agreed, remoteFormats);

                // The codec preferences of the stream's transceiver choose a remote offer's codecs for the answer,
                // and their order whatever the offer's (RFC 9429 section 5.3.1); with none left the m-line is
                // rejected. What was agreed before them is kept, for an answer created with other preferences.
                var agreedBeforePreferences = agreed;
                if (sdpType == SdpType.offer && stream.CodecPreferences != null)
                {
                    agreed = SdpCodecPreferences.Apply(agreed, stream.CodecPreferences.ToList());

                    if (!agreed.Any(SdpCodecPreferences.IsChosenByPreferences))
                    {
                        return RejectOrFail(sdpType, media, local, remoteFormats,
                            SdpNegotiationResult.Failed(announcement.Media == SDPMediaTypesEnum.video ? SetDescriptionResultEnum.VideoIncompatible : SetDescriptionResultEnum.AudioIncompatible,
                                $"The {announcement.Media} transceiver's codec preferences have none of the offer's codecs."));
                    }
                }

                // No format in common: a remote offer's m-line is rejected, a remote answer fails (RFC 3264
                // section 6.1). Checked before the FEC payload types are recorded.
                var agreedResult = CheckAgreedFormats(announcement.Media, agreed);
                if (agreedResult != SetDescriptionResultEnum.OK)
                {
                    return RejectOrFail(sdpType, media, local, remoteFormats,
                        SdpNegotiationResult.Failed(agreedResult, $"The {announcement.Media} stream has no format in common with the description."));
                }

                if (announcement.Media == SDPMediaTypesEnum.video && announcement.Port != 0)
                {
                    try
                    {
                        fec.RecordNegotiatedFormats(stream.Stream, agreed, ours.IsMediaMultiplexed);
                    }
                    catch (Exception excp)
                    {
                        return SdpNegotiationResult.Failed(SetDescriptionResultEnum.Error, $"The video FEC payload types don't fit: {excp.Message}");
                    }
                }

                // The remote track keeps the remote party's entries, fmtp and all: what it asked us to send.
                // The local track has the same payload types with our own fmtp where that's each side's own
                // declaration, so our answer and our next offer say what we receive.
                media.RemoteFormats = agreed;
                media.LocalFormats = WithOurFmtp(agreed, localFormats, sdpType == SdpType.offer);

                if (sdpType == SdpType.offer)
                {
                    media.OfferAgreement = new SdpOfferAgreement
                    {
                        OfferedFormats = remoteFormats,
                        Agreed = agreedBeforePreferences,
                        OurFormats = localFormats,
                        LocalTrack = local,
                        CodecPreferences = stream.CodecPreferences?.ToList(),
                    };
                }

                if (announcement.Media == SDPMediaTypesEnum.audio)
                {
                    NegotiateRtpEvents(sdpType, local, remoteFormats, agreed, localFormats, media);
                }

                if (!TryGetRtpDestination(announcement, connectionAddress, out var rtpEndPoint))
                {
                    return SdpNegotiationResult.Failed(SetDescriptionResultEnum.Error, $"The {announcement.Media} connection address {announcement.Connection?.ConnectionAddress} isn't an IP address.");
                }

                var (status, before) = GetLocalStatus(local, media.RemoteStatus, rtpEndPoint);
                media.LocalStatus = status;
                media.LocalStatusBeforeAnswer = before;

                // RFC 3264 section 8.2: a stream that's no longer used stops its RTCP too.
                media.CloseRtcp = status == MediaStreamStatusEnum.Inactive;

                // RFC 5761 section 5.1.1. Our answer takes it whenever it's offered: RTCP is received on the RTP socket
                // anyway. An answer can't have it if our offer didn't; our WebRTC offers always do. Each description
                // decides it again, so a re-offer without it ends it, and when a call forks the answer set last has the
                // say (section 5.1.2).
                media.IsRtcpMuxAgreed = announcement.HasRtcpMux &&
                    (sdpType == SdpType.offer || stream.OfferedRtcpMux || ours.IsWebRtc);

                IPEndPoint rtcpEndPoint = null;
                if (media.RemoteStatus != MediaStreamStatusEnum.Inactive && status != MediaStreamStatusEnum.Inactive)
                {
                    if (ours.IsRtcpMultiplexed || media.IsRtcpMuxAgreed)
                    {
                        rtcpEndPoint = rtpEndPoint;
                    }
                    else if (rtpEndPoint == null)
                    {
                        return SdpNegotiationResult.Failed(SetDescriptionResultEnum.Error, $"The {announcement.Media} line has no connection address, and RTCP isn't multiplexed.");
                    }
                    else if (rtpEndPoint.Port + 1 > IPEndPoint.MaxPort)
                    {
                        return SdpNegotiationResult.Failed(SetDescriptionResultEnum.Error, $"The {announcement.Media} line's port {rtpEndPoint.Port} leaves no port for RTCP.");
                    }
                    else
                    {
                        rtcpEndPoint = new IPEndPoint(rtpEndPoint.Address, rtpEndPoint.Port + 1);
                    }
                }

                // With ICE (WebRTC, multiplexed) the ICE layer sets the destination once it's connected,
                // so renegotiation doesn't overwrite it. For SIP the SDP's address is the destination.
                if (!ours.IsMediaMultiplexed || stream.DestinationEndPoint == null)
                {
                    if (rtpEndPoint != null && rtpEndPoint.Port != SDP.IGNORE_RTP_PORT_NUMBER)
                    {
                        media.DestinationEndPoint = rtpEndPoint;
                    }

                    if (rtcpEndPoint != null && rtcpEndPoint.Port != SDP.IGNORE_RTP_PORT_NUMBER)
                    {
                        media.ControlDestinationEndPoint = rtcpEndPoint;
                    }
                }
            }

            if (announcement.Media == SDPMediaTypesEnum.video)
            {
                bool requested = local != null && local.Redundancy != RtpRedundancyOptions.None;
                var primary = agreed.FirstOrDefault(format => format.IsVideoMediaCodec);
                var red = agreed.FirstOrDefault(format => format.IsRed);
                var ulpfec = agreed.FirstOrDefault(format => format.IsUlpfec);
                bool active = announcement.Port != 0 &&
                    media.LocalStatus != MediaStreamStatusEnum.Inactive &&
                    media.RemoteStatus != MediaStreamStatusEnum.Inactive;

                if (requested && active && primary.IsVideoMediaCodec && red.IsRed && ulpfec.IsUlpfec)
                {
                    if (local.FecConfig != null && local.FecConfig.MaxReceiveRepairWait < TimeSpan.Zero)
                    {
                        return SdpNegotiationResult.Failed(SetDescriptionResultEnum.Error, "The video track's FEC receive repair wait is negative.");
                    }

                    media.Fec = new SdpFecChoice
                    {
                        RedPayloadType = red.ID,
                        UlpfecPayloadType = ulpfec.ID,
                        MediaPayloadType = primary.ID,
                    };
                }
            }

            return null;
        }

        /// <summary>
        /// Rejects every m-line of an offer's BUNDLE group when its offerer-tagged m-line, the first in the
        /// group, is rejected for want of a format in common (RFC 9429 section 5.3.1, RFC 9143 section 7.3.3).
        /// An m-line rejected for another reason, a media type we don't know, say, isn't one of JSEP's, and the
        /// answer's group goes on from the next tag instead (RFC 9143 section 7.3.1); the builder does that.
        /// </summary>
        private static void RejectBundleGroupWithItsTag(SDP offer, SdpNegotiationResult result)
        {
            var tags = GetBundleTags(offer);
            if (tags == null || tags.Count == 0 || offer.Media.Any(x => string.IsNullOrEmpty(x.MediaID)))
            {
                // RFC 5888 section 6: no grouping at all.
                return;
            }

            var tagged = result.Media.FirstOrDefault(x => x.MediaID == tags[0]);
            if (tagged == null || !tagged.Rejected || !IsFormatFailure(tagged.RejectReason))
            {
                return;
            }

            foreach (var media in result.Media.Where(x => x != tagged && !x.Rejected && !x.Declined && tags.Contains(x.MediaID)))
            {
                var remoteFormats = offer.Media[media.RemoteIndex].MediaFormats.Values.ToList();
                RejectOrFail(SdpType.offer, media, media.Stream?.LocalTrack, remoteFormats,
                    SdpNegotiationResult.Failed(tagged.RejectReason, $"The BUNDLE group's tagged {tagged.Kind} m-line is rejected."));
            }
        }

        /// <summary>
        /// Whether a remote m-line declines its stream: port zero (RFC 3264 section 6), except in a multiplexed
        /// session on an m-line in the description's BUNDLE group, where it means bundle-only (RFC 9143 section
        /// 6). A BUNDLE description's declined m-line is outside the group (sections 7.3.3 and 7.5.3).
        /// </summary>
        private static bool IsDeclined(SDPMediaAnnouncement announcement, SDP remote, SdpNegotiationSnapshot ours)
            => IsDeclined(announcement, remote, ours.IsMediaMultiplexed);

        /// <inheritdoc cref="IsDeclined(SDPMediaAnnouncement, SDP, SdpNegotiationSnapshot)"/>
        internal static bool IsDeclined(SDPMediaAnnouncement announcement, SDP remote, bool multiplexed)
            => announcement.Port == 0 &&
                (!multiplexed || GetBundleTags(remote)?.Contains(announcement.MediaID) != true);

        /// <summary>
        /// The identification tags of a description's BUNDLE group (RFC 9143), or null if it has none.
        /// </summary>
        internal static List<string> GetBundleTags(SDP sdp)
        {
            var group = sdp?.Group;
            if (group == null || !group.StartsWith(RTCPeerConnection.BUNDLE_ATTRIBUTE))
            {
                return null;
            }

            return group.Substring(RTCPeerConnection.BUNDLE_ATTRIBUTE.Length)
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .ToList();
        }

        /// <summary>
        /// A failure on one m-line: a remote offer's m-line is rejected in our answer (RFC 3264 section 6, RFC
        /// 9429 section 5.3.1) and the rest of the offer goes ahead; a remote answer fails.
        /// </summary>
        /// <returns>Null for a rejected m-line, or the failure.</returns>
        private static SdpNegotiationResult RejectOrFail(SdpType sdpType, SdpMediaNegotiation media, SdpTrackSnapshot local,
            List<SDPAudioVideoMediaFormat> remoteFormats, SdpNegotiationResult failure)
        {
            if (sdpType != SdpType.offer)
            {
                return failure;
            }

            media.Rejected = true;
            media.RejectReason = failure.Result;
            media.Crypto = new SdpCryptoChoice();
            media.Fec = null;
            media.NegotiatedRtpEventPayloadID = null;
            media.OfferedRtpEventPayloadID = null;
            media.DestinationEndPoint = null;
            media.ControlDestinationEndPoint = null;
            SetUnused(sdpType, media, local, remoteFormats);

            return null;
        }

        /// <summary>
        /// A stream whose m-line is declined (port 0) or rejected: no media either way, and its RTCP closed
        /// (RFC 3264 section 8.2). Our formats are kept, so a later offer can offer the stream again (section
        /// 8). A stream with no local track gets an inactive one with the remote party's formats.
        /// </summary>
        private static void SetUnused(SdpType sdpType, SdpMediaNegotiation media, SdpTrackSnapshot local, List<SDPAudioVideoMediaFormat> remoteFormats)
        {
            media.RemoteStatus = MediaStreamStatusEnum.Inactive;
            media.RemoteFormats = remoteFormats;
            media.CloseRtcp = true;

            if (local == null)
            {
                media.CreatesLocalTrack = true;
                media.LocalFormats = remoteFormats;
                media.LocalStatus = MediaStreamStatusEnum.Inactive;
                media.LocalStatusBeforeAnswer = null;
                return;
            }

            media.LocalFormats = local.Capabilities?.ToList();

            var status = local.StreamStatus;
            var before = local.StreamStatusBeforeAnswer;
            if (sdpType == SdpType.offer)
            {
                // Remembered, so an offer that brings the stream back is answered as before.
                Restore(ref status, ref before);
                Narrow(ref status, ref before, MediaStreamStatusEnum.Inactive);
            }
            else
            {
                status = MediaStreamStatusEnum.Inactive;
            }

            media.LocalStatus = status;
            media.LocalStatusBeforeAnswer = before;
        }

        /// <summary>
        /// SDES (RFC 4568), mandatory or best effort, for an m-line that isn't declined.
        /// </summary>
        /// <returns>Null, or the failure the line's crypto causes.</returns>
        private static SdpNegotiationResult NegotiateCrypto(SdpType sdpType, SDPMediaAnnouncement announcement, SdpNegotiationSnapshot ours, SdpMediaNegotiation media)
        {
            var crypto = media.Crypto;
            var stream = media.Stream;
            var srtp = stream?.Srtp;
            var descriptions = announcement.SecurityDescriptions ?? new List<SDPSecurityDescription>();
            bool useSdes = ours.UseSdpCryptoNegotiation;

            // RFC 4568 section 7.1.2: an RTP/SAVP m-line with crypto lines is answered with one of them, or
            // rejected. A SIP session without SDES can't do the first. (WebRTC keys every m-line with DTLS-SRTP.)
            if (sdpType == SdpType.offer && !ours.IsWebRtc && !ours.UseSdpCryptoNegotiation && !ours.UseSdpCryptoBestEffort &&
                IsSecureRtpProfile(announcement.Transport) && descriptions.Count > 0)
            {
                return SdpNegotiationResult.Failed(SetDescriptionResultEnum.CryptoNegotiationFailed, $"{announcement.Transport} with crypto, and the session has no SDES.");
            }

            // Best-effort SDES: SRTP if the far end has a crypto line we can use, otherwise plain RTP, except
            // on RTP/SAVP, which has to be SRTP. An answer to an offer of ours that had no crypto (the
            // stream had already settled on plain RTP) stays plain.
            if (ours.UseSdpCryptoBestEffort)
            {
                bool isSavp = announcement.Transport == RTPSession.RTP_SECUREMEDIA_PROFILE;
                bool hasUsableCrypto = descriptions.Any(s => ours.SrtpCryptoSuites.Contains(s.CryptoSuite));
                bool weOfferedPlain = sdpType == SdpType.answer && stream != null && stream.IsPlainRtpAgreed;

                if (isSavp && !hasUsableCrypto)
                {
                    return SdpNegotiationResult.Failed(SetDescriptionResultEnum.CryptoNegotiationFailed, "RTP/SAVP with no crypto suite we support.");
                }
                else if (hasUsableCrypto && (isSavp || !weOfferedPlain))
                {
                    crypto.Mode = SdpCryptoMode.Srtp;
                    crypto.UsesSecureProfile = isSavp;
                    useSdes = true;
                }
                else
                {
                    // Plain RTP drops the stream's SRTP handler and any keys it had.
                    crypto.Mode = SdpCryptoMode.PlainRtp;
                    srtp = null;
                }
            }

            if (!useSdes)
            {
                return null;
            }

            if (ours.UseSdpCryptoNegotiation && announcement.Transport != RTPSession.RTP_SECUREMEDIA_PROFILE)
            {
                return SdpNegotiationResult.Failed(SetDescriptionResultEnum.CryptoNegotiationFailed, $"Transport {announcement.Transport} with mandatory SDES.");
            }

            if (descriptions.Any(s => ours.SrtpCryptoSuites.Contains(s.CryptoSuite)))
            {
                // Keys already agreed stay if the far end's line for the agreed suite hasn't changed. A
                // description with new keys, or with no line for that suite, rekeys the stream: RFC 4568
                // section 7.1.4 lets a re-offer change keys and suite. Without a handler the stream gets a
                // new one, with no keys of ours yet.
                if (srtp != null && srtp.IsNegotiationComplete &&
                    SrtpHandler.IsRemoteSecurityDescriptionUnchanged(srtp.LocalSecurityDescription, srtp.RemoteSecurityDescription, descriptions))
                {
                    crypto.NegotiationComplete = true;
                    return null;
                }

                crypto.TakesRemoteKeys = true;

                if (sdpType == SdpType.offer)
                {
                    // Our answer completes the keys.
                    crypto.NegotiationComplete = false;
                    return null;
                }

                // An answer: its first crypto line has to accept one of ours (RFC 4568 section 7.1.2).
                var locals = srtp?.LocalSecurityDescriptions;
                if (locals == null || locals.Count == 0)
                {
                    return SdpNegotiationResult.Failed(SetDescriptionResultEnum.CryptoNegotiationFailed, $"The answer has crypto for {announcement.Media}, and our offer had none.");
                }

                if (!SrtpHandler.TrySelectAnswerKeys(locals, descriptions, out var localChoice, out var remoteChoice))
                {
                    return SdpNegotiationResult.Failed(SetDescriptionResultEnum.CryptoNegotiationFailed, $"The answer's crypto line doesn't match one of ours for {announcement.Media}.");
                }

                // The contexts are made here, so keys that can't be used are a result and installing them
                // can't fail.
                try
                {
                    crypto.Context = SrtpHandler.CreateSessionContext(localChoice, remoteChoice);
                }
                catch (Exception excp)
                {
                    return SdpNegotiationResult.Failed(SetDescriptionResultEnum.CryptoNegotiationFailed, $"The {announcement.Media} crypto keys can't be used: {excp.Message}");
                }

                crypto.NegotiationComplete = true;
                crypto.Local = localChoice;
                crypto.Remote = remoteChoice;
            }
            else if (announcement.Port != 0)
            {
                return SdpNegotiationResult.Failed(SetDescriptionResultEnum.CryptoNegotiationFailed, "No crypto suite we support.");
            }

            return null;
        }

        /// <summary>
        /// An audio stream's telephone-event (RFC 4733): kept when the remote party didn't list one, so the
        /// stream is ready to send DTMF and offers it again (an answer may list a format the offer didn't,
        /// RFC 3264 section 6.1), unless the track has no DTMF support or a codec uses its payload ID.
        /// </summary>
        /// <param name="sdpType">Whether the remote description is an offer or an answer.</param>
        /// <param name="local">Our track.</param>
        /// <param name="remoteFormats">The remote m-line's formats.</param>
        /// <param name="agreed">The formats agreed, the remote party's entries.</param>
        /// <param name="ourFormats">The formats of ours they were negotiated against, for our own fmtp.</param>
        /// <param name="media">Gets the local formats and the RTP event payload IDs.</param>
        private static void NegotiateRtpEvents(
            SdpType sdpType,
            SdpTrackSnapshot local,
            List<SDPAudioVideoMediaFormat> remoteFormats,
            List<SDPAudioVideoMediaFormat> agreed,
            List<SDPAudioVideoMediaFormat> ourFormats,
            SdpMediaNegotiation media)
        {
            // If we made the offer, the answerer sends its RTP events to us on the payload ID we offered (RFC 3264).
            var offeredEventFormat = sdpType == SdpType.answer
                ? SDPAudioVideoMediaFormat.GetFormatForName(local.Capabilities?.ToList(), SDP.TELEPHONE_EVENT_ATTRIBUTE)
                : SDPAudioVideoMediaFormat.Empty;

            SDPAudioVideoMediaFormat? keptEventFormat = null;
            if (local.NoDtmfSupport)
            {
                // The application opted out of DTMF.
            }
            else if (agreed.Any(IsTelephoneEvent))
            {
                keptEventFormat = agreed.First(IsTelephoneEvent);
            }
            else
            {
                keptEventFormat = MediaStream.DefaultRTPEventFormat;
            }

            var localFormats = agreed.Where(x => !IsTelephoneEvent(x)).ToList();
            if (keptEventFormat != null)
            {
                localFormats.Add(keptEventFormat.Value);
            }

            var commonEventFormat = GetCommonRtpEventFormat(remoteFormats, localFormats, agreed);
            if (!commonEventFormat.IsEmpty())
            {
                localFormats.RemoveAll(IsTelephoneEvent);
                localFormats.Add(commonEventFormat);
            }
            else if (keptEventFormat is { } kept && localFormats.Any(x => x.ID == kept.ID && !IsTelephoneEvent(x)))
            {
                // A codec has the telephone-event payload ID, so there's no ID to send or recognise RTP events on.
                localFormats.RemoveAll(IsTelephoneEvent);
            }

            media.LocalFormats = WithOurFmtp(localFormats, ourFormats, sdpType == SdpType.offer);

            var negotiatedEventFormat = SDPAudioVideoMediaFormat.GetFormatForName(localFormats, SDP.TELEPHONE_EVENT_ATTRIBUTE);
            media.NegotiatedRtpEventPayloadID = negotiatedEventFormat.IsEmpty() ? 0 : negotiatedEventFormat.ID;

            // RTP events are also accepted on the payload ID we offered, when the answer used another and
            // doesn't use ours for a format of its own.
            media.OfferedRtpEventPayloadID =
                !offeredEventFormat.IsEmpty() &&
                offeredEventFormat.ID != media.NegotiatedRtpEventPayloadID &&
                !agreed.Any(x => x.ID == offeredEventFormat.ID)
                    ? offeredEventFormat.ID
                    : 0;
        }

        /// <summary>
        /// The remote party's telephone-event format to use, if both sides have one: the first at the clock
        /// rate of the codec that's sent (the first agreed), since events use the audio's timestamps (RFC 4733
        /// section 2.1), otherwise its first.
        /// </summary>
        private static SDPAudioVideoMediaFormat GetCommonRtpEventFormat(
            List<SDPAudioVideoMediaFormat> remoteFormats,
            List<SDPAudioVideoMediaFormat> localFormats,
            List<SDPAudioVideoMediaFormat> agreed)
        {
            var common = SDPAudioVideoMediaFormat.GetCommonRtpEventFormat(remoteFormats, localFormats);
            var codecs = agreed.Where(x => !IsTelephoneEvent(x)).ToList();

            if (common.IsEmpty() || codecs.Count == 0)
            {
                return common;
            }

            int clockRate = GetRtpClockRate(codecs[0]);
            foreach (var eventFormat in remoteFormats.Where(IsTelephoneEvent))
            {
                if (GetRtpClockRate(eventFormat) == clockRate)
                {
                    return eventFormat;
                }
            }

            return common;
        }

        /// <summary>
        /// A format's RTP clock rate, from its rtpmap (G.722's is 8000, not its sample rate).
        /// </summary>
        private static int GetRtpClockRate(SDPAudioVideoMediaFormat format)
        {
            var fields = format.Rtpmap?.Split('/');
            if (fields != null && fields.Length > 1 && int.TryParse(fields[1].Trim(), out int clockRate))
            {
                return clockRate;
            }

            return format.ClockRate();
        }

        /// <summary>
        /// The agreed formats as our m-line has them: each keeps the remote party's payload type, rtpmap and
        /// RTCP feedback, and gets our fmtp from the format of ours it was matched to where that's ours to say:
        /// <list type="bullet">
        /// <item>A codec whose fmtp is each side's own declaration (<see cref="IsFmtpEachSidesOwn"/>): ours.</item>
        /// <item>A codec with a media format configuration (H.264, H.265, VP9): in an answer, ours with the offer's
        /// configuration and the level the rules allow (<see cref="SdpFmtpConfiguration"/>); after their answer
        /// to our offer, ours, the configuration they had to keep.</item>
        /// </list>
        /// The rest, and a format we have no match for, keep the remote party's fmtp.
        /// </summary>
        /// <param name="formats">The agreed formats, the remote party's entries.</param>
        /// <param name="ourFormats">The formats of ours they were negotiated against.</param>
        /// <param name="theyOffered">True when the formats are from a remote offer, false from a remote answer.</param>
        private static List<SDPAudioVideoMediaFormat> WithOurFmtp(List<SDPAudioVideoMediaFormat> formats, List<SDPAudioVideoMediaFormat> ourFormats, bool theyOffered)
        {
            var result = new List<SDPAudioVideoMediaFormat>(formats.Count);

            foreach (var format in formats)
            {
                var configured = SdpFmtpConfiguration.HasConfiguration(format);

                if ((configured || IsFmtpEachSidesOwn(format)) && TryGetOurFormat(format, ourFormats, out var ours))
                {
                    var fmtp = configured && theyOffered ? SdpFmtpConfiguration.GetAnswerFmtp(format, ours) : ours.Fmtp;
                    result.Add(string.Equals(format.Fmtp, fmtp, StringComparison.Ordinal) ? format : format.WithUpdatedFmtp(fmtp));
                }
                else
                {
                    result.Add(format);
                }
            }

            return result;
        }

        /// <summary>
        /// Whether a format's fmtp says what the side that wrote it receives, independently of the other side's,
        /// so an answer carries the answerer's own rather than the offer's:
        /// <list type="bullet">
        /// <item>Opus: the parameters of an offer and an answer "are completely orthogonal" (RFC 7587 section 7.1):
        /// maxplaybackrate, maxaveragebitrate, stereo, cbr, useinbandfec, usedtx and ptime say what the side
        /// receives, sprop-maxcapturerate and sprop-stereo what it sends.</item>
        /// <item>VP8: max-fr and max-fs signal the receiver's capabilities (RFC 7741 section 6.1).</item>
        /// <item>AV1: profile, level-idx and tier are asymmetrical, the answerer may declare its own (AV1 RTP
        /// specification section 7.2.3).</item>
        /// <item>telephone-event: the events list is the events the side that wrote it supports, and the other
        /// side sends only those (RFC 4733 sections 7.1.1 and 2.5.1.1).</item>
        /// </list>
        /// H.264, H.265 and VP9 mix the two: their media format configuration is used symmetrically, the rest is
        /// each side's own, so an answer has ours with the offer's configuration (<see cref="SdpFmtpConfiguration"/>).
        /// RED (RFC 2198 section 5) and rtx (RFC 4588 section 8.1) keep the offer's: they name payload types of the
        /// m-line, which in an answer are the offer's. For the others (G.729's annexb, iLBC's mode, AMR's, T.140's
        /// cps) the rules haven't been checked, so they stay as they were.
        /// </summary>
        internal static bool IsFmtpEachSidesOwn(SDPAudioVideoMediaFormat format)
        {
            var name = format.Name();

            return string.Equals(name, "opus", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "VP8", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "AV1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, SDP.TELEPHONE_EVENT_ATTRIBUTE, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Our format a remote one was matched to: one with the same codec (<see cref="SDPAudioVideoMediaFormat.AreMatch"/>)
        /// that covers its media format configuration (<see cref="SdpFmtpConfiguration.Covers"/>), best with the same
        /// configuration (<see cref="SdpFmtpConfiguration.IsSameConfiguration"/>), then with the same payload type, then
        /// the first. For telephone-event, whose events list doesn't depend on the
        /// clock rate, our first telephone-event of any rate, or the default one an audio stream gets
        /// (<see cref="MediaStream.DefaultRTPEventFormat"/>).
        /// </summary>
        private static bool TryGetOurFormat(SDPAudioVideoMediaFormat format, List<SDPAudioVideoMediaFormat> ourFormats, out SDPAudioVideoMediaFormat ours)
        {
            ours = SDPAudioVideoMediaFormat.Empty;
            var best = -1;

            if (ourFormats != null)
            {
                foreach (var candidate in ourFormats)
                {
                    if (SDPAudioVideoMediaFormat.AreMatch(format, candidate) && SdpFmtpConfiguration.Covers(candidate, format))
                    {
                        var score = (SdpFmtpConfiguration.IsSameConfiguration(format, candidate) ? 2 : 0) + (candidate.ID == format.ID ? 1 : 0);
                        if (score > best)
                        {
                            ours = candidate;
                            best = score;
                        }
                    }
                }
            }

            if (best >= 0)
            {
                return true;
            }

            if (IsTelephoneEvent(format))
            {
                ours = ourFormats?.Where(IsTelephoneEvent).Take(1).ToList() is { Count: 1 } events
                    ? events[0]
                    : MediaStream.DefaultRTPEventFormat;
                return true;
            }

            ours = SDPAudioVideoMediaFormat.Empty;
            return false;
        }

        /// <summary>
        /// The direction of the local track setting a remote offer gives an m-line no track of the application's
        /// was there for, before the offer narrows it. WebRTC audio and video: recvonly, as the transceiver that
        /// W3C WebRTC section 4.4.1.4 ("set the session description") creates for it, so the remote party's media
        /// arrives and a track the application adds can send as well. SIP, and text, which has no transceiver:
        /// inactive.
        /// </summary>
        internal static MediaStreamStatusEnum GetPlaceholderStatus(bool isWebRtc, SDPMediaTypesEnum kind) =>
            isWebRtc && (kind == SDPMediaTypesEnum.audio || kind == SDPMediaTypesEnum.video)
                ? MediaStreamStatusEnum.RecvOnly
                : MediaStreamStatusEnum.Inactive;

        /// <summary>
        /// The local track's direction after a description, narrowed from the application's: for an offer,
        /// the direction we answer it with (RFC 3264 section 6.1); for the answer to ours, its direction
        /// reversed, as far as we offered, which says whether we send (section 7; RFC 9429 section 4.2.5's
        /// currentDirection). The direction before narrowing is remembered, so the next offer, ours or the far
        /// end's, starts from it. A track an earlier exchange left inactive starts from the direction the
        /// application last set, or its default if it set none, as an offer has it: one the application set
        /// inactive, to hold the call, is answered inactive (RFC 9429 section 5.3.1, the offered direction with
        /// the transceiver's).
        /// </summary>
        private static (MediaStreamStatusEnum status, MediaStreamStatusEnum? before) GetLocalStatus(
            SdpTrackSnapshot local,
            MediaStreamStatusEnum remoteStatus,
            IPEndPoint remoteRtpEndPoint)
        {
            var current = local.StreamStatus;
            var before = local.StreamStatusBeforeAnswer;

            // What we offered, for an answer: a narrowed track keeps its direction until the answer comes, and
            // offers the one before.
            Restore(ref current, ref before);

            if (current == MediaStreamStatusEnum.Inactive)
            {
                current = local.ApplicationStreamStatus ?? local.DefaultStreamStatus;
            }

            var status = MediaStreamStatusType.GetAnswerMediaStreamStatus(remoteStatus, current);

            if (remoteStatus == MediaStreamStatusEnum.Inactive)
            {
                status = MediaStreamStatusEnum.Inactive;
            }
            else if (remoteRtpEndPoint != null)
            {
                if (IPAddress.Any.Equals(remoteRtpEndPoint.Address) || IPAddress.IPv6Any.Equals(remoteRtpEndPoint.Address))
                {
                    // An unreachable connection address means inactive, unless the port is the "ignore" port
                    // 9, which leaves the destination to ICE.
                    if (remoteRtpEndPoint.Port != SDP.IGNORE_RTP_PORT_NUMBER)
                    {
                        status = MediaStreamStatusEnum.Inactive;
                    }
                }
                else if (remoteRtpEndPoint.Port == 0)
                {
                    status = MediaStreamStatusEnum.Inactive;
                }
            }

            Narrow(ref current, ref before, status);

            return (current, before);
        }

        /// <summary>As <see cref="MediaStreamTrack.RestoreStreamStatusBeforeAnswer"/>.</summary>
        private static void Restore(ref MediaStreamStatusEnum status, ref MediaStreamStatusEnum? before)
        {
            if (before.HasValue)
            {
                status = before.Value;
                before = null;
            }
        }

        /// <summary>As <see cref="MediaStreamTrack.NarrowStreamStatusForAnswer"/>.</summary>
        private static void Narrow(ref MediaStreamStatusEnum status, ref MediaStreamStatusEnum? before, MediaStreamStatusEnum narrowed)
        {
            if (narrowed != status)
            {
                before ??= status;
                status = narrowed;
            }
        }

        /// <summary>
        /// The m-line's RTP end point: its own connection address or the session's, and its port, or the
        /// "ignore" port 9 for one out of range.
        /// </summary>
        /// <returns>False if the connection address isn't an IP address.</returns>
        private static bool TryGetRtpDestination(SDPMediaAnnouncement announcement, IPAddress connectionAddress, out IPEndPoint rtpEndPoint)
        {
            rtpEndPoint = null;
            var address = connectionAddress;

            if (announcement.Connection != null && !IPAddress.TryParse(announcement.Connection.ConnectionAddress, out address))
            {
                return false;
            }

            if (address != null)
            {
                rtpEndPoint = announcement.Port < IPEndPoint.MinPort || announcement.Port > IPEndPoint.MaxPort
                    ? new IPEndPoint(address, SDP.IGNORE_RTP_PORT_NUMBER)
                    : new IPEndPoint(address, announcement.Port);
            }

            return true;
        }

        /// <summary>
        /// Checks, before anything else, that each audio, video and text m-line of a remote answer leaves the
        /// stream it's matched to with a format it can use. Video FEC formats don't count.
        /// </summary>
        private static SetDescriptionResultEnum CheckRemoteFormats(SdpType sdpType, SDP remote, SdpNegotiationSnapshot ours)
        {
            int audioIndex = 0;
            int videoIndex = 0;
            int textIndex = 0;

            foreach (var announcement in remote.Media)
            {
                int index;
                switch (announcement.Media)
                {
                    case SDPMediaTypesEnum.audio:
                        index = audioIndex++;
                        break;
                    case SDPMediaTypesEnum.video:
                        index = videoIndex++;
                        break;
                    case SDPMediaTypesEnum.text:
                        index = textIndex++;
                        break;
                    default:
                        continue;
                }

                var streams = ours.GetStreams(announcement.Media);
                var stream = index < streams.Count ? streams[index] : null;
                var local = stream?.LocalTrack;
                var remoteFormats = announcement.MediaFormats.Values.ToList();

                if (local != null && IsDeclined(announcement, remote, ours))
                {
                    // Declined, so no formats are negotiated for it.
                    continue;
                }

                var agreed = local == null
                    ? remoteFormats.Where(format => format.CheckCompatible()).ToList()
                    : SDPAudioVideoMediaFormat.GetCompatibleFormats(remoteFormats, (sdpType == SdpType.offer ? local.SupportedCapabilities : stream.OfferedFormats ?? local.Capabilities)?.ToList());

                var result = CheckAgreedFormats(announcement.Media, agreed);
                if (result != SetDescriptionResultEnum.OK)
                {
                    return result;
                }
            }

            return SetDescriptionResultEnum.OK;
        }

        /// <summary>
        /// The formats of an answer to a remote offer whose m-line agreed these, with other codec preferences
        /// than it was negotiated with: the codecs they choose, in their order, our own fmtp, and for audio the
        /// telephone-event by the usual rules (<see cref="NegotiateRtpEvents"/>). Null if they leave no codec.
        /// </summary>
        /// <param name="agreement">What the offer's m-line agreed before codec preferences.</param>
        /// <param name="kind">The m-line's media type.</param>
        /// <param name="preferences">The codec preferences now, or null for none.</param>
        /// <returns>The remote and local formats and the RTP event payload ID, or null.</returns>
        internal static SdpMediaNegotiation ChooseAnswerFormats(SdpOfferAgreement agreement, SDPMediaTypesEnum kind, List<SDPAudioVideoMediaFormat> preferences)
        {
            var agreed = SdpCodecPreferences.Apply(agreement.Agreed, preferences);
            if (!agreed.Any(SdpCodecPreferences.IsChosenByPreferences))
            {
                return null;
            }

            var media = new SdpMediaNegotiation { Kind = kind, RemoteFormats = agreed };

            if (agreement.LocalTrack == null)
            {
                media.LocalFormats = SdpCodecPreferences.Apply(agreement.MadeTrackFormats, preferences);
                return media;
            }

            media.LocalFormats = WithOurFmtp(agreed, agreement.OurFormats, true);

            if (kind == SDPMediaTypesEnum.audio)
            {
                NegotiateRtpEvents(SdpType.offer, agreement.LocalTrack, agreement.OfferedFormats, agreed, agreement.OurFormats, media);
            }

            return media;
        }

        /// <summary>
        /// Checks the formats agreed for a stream leave it something to send and receive: an audio codec
        /// other than telephone-event, a video codec, or any text format.
        /// </summary>
        internal static SetDescriptionResultEnum CheckAgreedFormats(SDPMediaTypesEnum kind, List<SDPAudioVideoMediaFormat> agreed)
        {
            switch (kind)
            {
                case SDPMediaTypesEnum.audio:
                    return agreed?.Any(x => !IsTelephoneEvent(x)) == true
                        ? SetDescriptionResultEnum.OK
                        : SetDescriptionResultEnum.AudioIncompatible;
                case SDPMediaTypesEnum.video:
                    return agreed?.Any(x => x.IsVideoMediaCodec) == true
                        ? SetDescriptionResultEnum.OK
                        : SetDescriptionResultEnum.VideoIncompatible;
                case SDPMediaTypesEnum.text:
                    return agreed?.Count > 0
                        ? SetDescriptionResultEnum.OK
                        : SetDescriptionResultEnum.TextIncompatible;
                default:
                    return SetDescriptionResultEnum.OK;
            }
        }

        private static bool IsTelephoneEvent(SDPAudioVideoMediaFormat format)
            => string.Equals(format.Name(), SDP.TELEPHONE_EVENT_ATTRIBUTE, StringComparison.OrdinalIgnoreCase);

        private static bool IsSecureRtpProfile(string transport)
            => transport == RTPSession.RTP_SECUREMEDIA_PROFILE || transport == RTPSession.RTP_SECUREMEDIA_PROFILE + "F";

        private static bool IsFormatFailure(SetDescriptionResultEnum result)
            => result == SetDescriptionResultEnum.AudioIncompatible ||
               result == SetDescriptionResultEnum.VideoIncompatible ||
               result == SetDescriptionResultEnum.TextIncompatible;
    }
}
