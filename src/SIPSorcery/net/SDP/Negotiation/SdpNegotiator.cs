//-----------------------------------------------------------------------------
// Filename: SdpNegotiator.cs
//
// Description: Negotiates a remote SDP offer or answer against a snapshot of our
// media streams, without changing anything. RTPSession.SetRemoteDescription
// negotiates with it, then applies a result that succeeded (steps 2 and 3 of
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
    /// 14.1, RFC 9429 section 5.9). Where the session's behaviour still breaks a standard (section 1.6
    /// of docs/sdp-negotiation-refactor.md) this decides the same way, until the step that fixes it.
    /// </summary>
    internal static class SdpNegotiator
    {
        /// <summary>
        /// Negotiates a remote offer or answer.
        /// </summary>
        /// <param name="sdpType">Whether the remote description is an offer or an answer.</param>
        /// <param name="remote">The remote description.</param>
        /// <param name="ours">Our side. Its <see cref="SdpNegotiationSnapshot.Fec"/> copy gets the
        /// FEC bindings this description agrees.</param>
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

            // A description that leaves a stream with no format it can use is rejected before anything
            // else (RFC 3261 section 14.1, RFC 9429 section 5.9).
            var formatsResult = CheckRemoteFormats(sdpType, remote, ours);
            if (formatsResult != SetDescriptionResultEnum.OK)
            {
                return SdpNegotiationResult.Failed(formatsResult, "A stream has no format in common with the description.");
            }

            var fec = ours.Fec;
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

                var failure = NegotiateMedia(sdpType, announcement, connectionAddress, ours, fec, media);
                if (failure != null)
                {
                    return failure;
                }

                result.Media.Add(media);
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
        /// Negotiates one audio, video or text m-line, filling in <paramref name="media"/>.
        /// </summary>
        /// <returns>Null, or the failure the line causes.</returns>
        private static SdpNegotiationResult NegotiateMedia(
            SdpType sdpType,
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
            // kept, so a later offer can offer the stream again (RFC 3264 section 8). Not for multiplexed
            // (BUNDLE) sessions, where port zero can mean bundle-only.
            if (announcement.Port == 0 && !ours.IsMediaMultiplexed && local != null)
            {
                media.Declined = true;
                media.RemoteStatus = MediaStreamStatusEnum.Inactive;
                media.RemoteFormats = remoteFormats;
                media.LocalFormats = local.Capabilities;
                media.CloseRtcp = true;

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
                return null;
            }

            var cryptoFailure = NegotiateCrypto(sdpType, announcement, ours, media);
            if (cryptoFailure != null)
            {
                return cryptoFailure;
            }

            List<SDPAudioVideoMediaFormat> agreed;

            if (local == null)
            {
                // No local track: an inactive one takes the remote party's formats. Without FEC of its own,
                // a video track keeps none of the remote RED and ULPFEC formats, and an audio track gets the
                // default telephone-event unless a format has its payload ID (as the stream's LocalTrack
                // setter adds it). The remote track keeps the remote party's own.
                agreed = remoteFormats;
                if (announcement.Media == SDPMediaTypesEnum.video)
                {
                    agreed = agreed.Where(format => !format.IsRed && !format.IsUlpfec).ToList();
                }

                var localFormats = agreed.ToList();
                if (announcement.Media == SDPMediaTypesEnum.audio && !localFormats.Any(x => x.ID == RTPSession.DEFAULT_DTMF_EVENT_PAYLOAD_ID))
                {
                    localFormats.Add(MediaStream.DefaultRTPEventFormat);
                }

                media.CreatesLocalTrack = true;
                media.RemoteFormats = agreed;
                media.LocalFormats = localFormats;
                media.LocalStatus = MediaStreamStatusEnum.Inactive;
                media.LocalStatusBeforeAnswer = null;
            }
            else
            {
                // A remote offer is negotiated against what the track supports, a remote answer against
                // what we offered (section 2.3 of the refactor plan).
                var localFormats = sdpType == SdpType.offer ? local.SupportedCapabilities : local.Capabilities;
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

                // The offerer sets the codec priority: the remote party for a remote offer, us for a remote answer.
                SDPAudioVideoMediaFormat.SortMediaCapability(agreed, sdpType == SdpType.offer ? remoteFormats : local.Capabilities);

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

                media.RemoteFormats = agreed;
                media.LocalFormats = agreed;

                if (announcement.Media == SDPMediaTypesEnum.audio)
                {
                    NegotiateRtpEvents(sdpType, local, remoteFormats, agreed, media);
                }

                if (!TryGetRtpDestination(announcement, connectionAddress, out var rtpEndPoint))
                {
                    return SdpNegotiationResult.Failed(SetDescriptionResultEnum.Error, $"The {announcement.Media} connection address {announcement.Connection?.ConnectionAddress} isn't an IP address.");
                }

                var (status, before) = GetLocalStatus(local, media.RemoteStatus, rtpEndPoint, sdpType);
                media.LocalStatus = status;
                media.LocalStatusBeforeAnswer = before;

                // RFC 3264 section 8.2: a stream that's no longer used stops its RTCP too.
                media.CloseRtcp = status == MediaStreamStatusEnum.Inactive;

                IPEndPoint rtcpEndPoint = null;
                if (media.RemoteStatus != MediaStreamStatusEnum.Inactive && status != MediaStreamStatusEnum.Inactive)
                {
                    if (ours.IsRtcpMultiplexed)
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

            var agreedResult = CheckAgreedFormats(announcement.Media, agreed);
            if (agreedResult != SetDescriptionResultEnum.OK)
            {
                return SdpNegotiationResult.Failed(agreedResult, $"The {announcement.Media} stream has no format in common with the description.");
            }

            return null;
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
        private static void NegotiateRtpEvents(
            SdpType sdpType,
            SdpTrackSnapshot local,
            List<SDPAudioVideoMediaFormat> remoteFormats,
            List<SDPAudioVideoMediaFormat> agreed,
            SdpMediaNegotiation media)
        {
            // If we made the offer, the answerer sends its RTP events to us on the payload ID we offered (RFC 3264).
            var offeredEventFormat = sdpType == SdpType.answer
                ? SDPAudioVideoMediaFormat.GetFormatForName(local.Capabilities, SDP.TELEPHONE_EVENT_ATTRIBUTE)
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

            var commonEventFormat = SDPAudioVideoMediaFormat.GetCommonRtpEventFormat(remoteFormats, localFormats);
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

            media.LocalFormats = localFormats;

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
        /// The local track's direction after a description (RFC 3264 section 6.1 for an offer). An answer
        /// narrows the track's direction, remembering the one before so the next offer is answered from it.
        /// </summary>
        private static (MediaStreamStatusEnum status, MediaStreamStatusEnum? before) GetLocalStatus(
            SdpTrackSnapshot local,
            MediaStreamStatusEnum remoteStatus,
            IPEndPoint remoteRtpEndPoint,
            SdpType sdpType)
        {
            var current = local.StreamStatus;
            var before = local.StreamStatusBeforeAnswer;

            if (sdpType == SdpType.offer)
            {
                Restore(ref current, ref before);
            }

            if (current == MediaStreamStatusEnum.Inactive)
            {
                current = local.DefaultStreamStatus;
            }

            var status = sdpType == SdpType.offer
                ? MediaStreamStatusType.GetAnswerMediaStreamStatus(remoteStatus, current)
                : current;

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

            if (sdpType == SdpType.offer)
            {
                Narrow(ref current, ref before, status);
            }
            else
            {
                current = status;
            }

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
        /// Checks, before anything else, that each audio, video and text m-line leaves the stream it's
        /// matched to with a format it can use. Video FEC formats don't count.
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
                var local = index < streams.Count ? streams[index].LocalTrack : null;
                var remoteFormats = announcement.MediaFormats.Values.ToList();

                if (local != null && announcement.Port == 0 && !ours.IsMediaMultiplexed)
                {
                    // Declined, so no formats are negotiated for it.
                    continue;
                }

                var agreed = local == null
                    ? remoteFormats
                    : SDPAudioVideoMediaFormat.GetCompatibleFormats(remoteFormats, sdpType == SdpType.offer ? local.SupportedCapabilities : local.Capabilities);

                var result = CheckAgreedFormats(announcement.Media, agreed);
                if (result != SetDescriptionResultEnum.OK)
                {
                    return result;
                }
            }

            return SetDescriptionResultEnum.OK;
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
    }
}
