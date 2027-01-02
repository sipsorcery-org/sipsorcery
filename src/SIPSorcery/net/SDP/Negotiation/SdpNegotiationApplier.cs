//-----------------------------------------------------------------------------
// Filename: SdpNegotiationApplier.cs
//
// Description: Applies what SdpNegotiator decided to the media streams and their
// tracks. RTPSession.SetRemoteDescription calls it, then does what needs the
// session: SDES keys, RTCP, packets held back and events (the design is in
// docs/sdp-negotiation-refactor.md).
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Applies a negotiation that succeeded (<see cref="SdpNegotiator"/>) to the media streams it was
    /// negotiated for. It needs only the streams, with no session or sockets.
    /// </summary>
    internal static class SdpNegotiationApplier
    {
        /// <summary>
        /// Installs the remote tracks and MIDs, then each stream's formats, RTP event IDs, direction,
        /// destinations and FEC, and the format it sends. A stream a remote answer left out is made inactive,
        /// as with port zero.
        /// </summary>
        /// <param name="remote">The remote description.</param>
        /// <param name="negotiation">What negotiating it decided.</param>
        /// <param name="streams">The stream for each of the negotiation's m-lines, in the same order.</param>
        /// <param name="allStreams">All the streams, including those no m-line is matched to.</param>
        /// <param name="isWebRtc">Whether the description was negotiated by WebRTC's rules
        /// (<see cref="SdpNegotiationSnapshot.IsWebRtc"/>).</param>
        /// <param name="openTransport">Gives a stream whose placeholder receives a transport if it has none, or
        /// null where the streams have no transports.</param>
        /// <param name="logger">The caller's logger.</param>
        /// <returns>The streams that are declined, rejected or left out, which agreed no formats.</returns>
        public static HashSet<MediaStream> Apply(SDP remote, SdpNegotiationResult negotiation, IReadOnlyList<MediaStream> streams,
            IReadOnlyList<MediaStream> allStreams, bool isWebRtc, Action<MediaStream> openTransport, ILogger logger)
        {
            // Remote tracks and MIDs. A stream no m-line is matched to has no remote track.
            var matched = new HashSet<MediaStream>(streams);
            foreach (var stream in allStreams.Where(s => !matched.Contains(s)))
            {
                stream.RemoteTrack = null;
                stream.RejectedInAnswer = false;
            }

            for (int i = 0; i < streams.Count; i++)
            {
                var media = negotiation.Media[i];
                var announcement = remote.Media[media.RemoteIndex];

                var remoteTrack = new MediaStreamTrack(media.Kind, true, announcement.MediaFormats.Values.ToList(),
                    announcement.MediaStreamStatus ?? MediaStreamStatusEnum.SendRecv, announcement.SsrcAttributes, announcement.HeaderExtensions);
                remoteTrack.Capabilities = media.RemoteFormats;
                remoteTrack.StreamStatus = media.RemoteStatus;

                streams[i].RemoteTrack = remoteTrack;
                streams[i].MediaID = media.MediaID;
                streams[i].RejectedInAnswer = media.Rejected || media.Declined;
            }

            // Each stream's formats, RTP event IDs, direction, destinations and FEC, then the format it sends.
            var declined = new HashSet<MediaStream>();

            for (int i = 0; i < streams.Count; i++)
            {
                if (!ApplyStream(streams[i], negotiation.Media[i], remote, isWebRtc, openTransport, logger))
                {
                    declined.Add(streams[i]);
                }
            }

            // A video stream the description doesn't have stops FEC and picks its send format again.
            foreach (var videoStream in allStreams.Where(s => s.MediaType == SDPMediaTypesEnum.video && s.RemoteTrack == null))
            {
                videoStream.DisableUlpfec("Remote description omitted the video stream.");
                videoStream.ResetSendingFormat();
            }

            // A stream of ours a remote answer doesn't mention is declined, as with port zero.
            foreach (var omitted in negotiation.Omitted)
            {
                if (omitted.Stream.LocalTrack != null)
                {
                    omitted.Stream.LocalTrack.StreamStatus = MediaStreamStatusEnum.Inactive;
                }

                declined.Add(omitted.Stream);
            }

            return declined;
        }

        /// <summary>
        /// Installs what a negotiation agreed for one stream: its local track's formats, RTP event IDs,
        /// direction and destinations, its FEC, and the format it sends. A stream with no local track gets a
        /// placeholder with the formats negotiation gave it (<see cref="CreatePlaceholderTrack"/>).
        /// </summary>
        /// <param name="stream">The stream the m-line is matched to. Its remote track is already set.</param>
        /// <param name="media">What negotiation agreed for the m-line.</param>
        /// <param name="remote">The remote description.</param>
        /// <param name="isWebRtc">Whether the description was negotiated by WebRTC's rules.</param>
        /// <param name="openTransport">Gives a stream whose placeholder receives a transport if it has none, or
        /// null where the streams have no transports.</param>
        /// <param name="logger">The caller's logger.</param>
        /// <returns>False if the m-line is declined (port 0) or our answer rejects it.</returns>
        public static bool ApplyStream(MediaStream stream, SdpMediaNegotiation media, SDP remote, bool isWebRtc,
            Action<MediaStream> openTransport, ILogger logger)
        {
            // What a remote offer agreed before the codec preferences, for an answer created with others.
            stream.OfferAgreement = media.Declined || media.Rejected ? null : media.OfferAgreement;

            if (media.Declined || media.Rejected)
            {
                // RFC 3264 section 6: port zero declines the stream, the remote party's or ours in the
                // answer. Its formats are kept, so a later offer can offer it again (RFC 3264 section 8).
                if (media.Declined)
                {
                    logger.LogDebug("Remote party declined the {MediaType} stream (port 0).", stream.MediaType);
                }
                else
                {
                    logger.LogWarning("The remote offer's {MediaType} m-line can't be taken ({Reason}), so the answer rejects it.", stream.MediaType, media.RejectReason);
                }

                if (media.CreatesLocalTrack)
                {
                    stream.LocalTrack = CreatePlaceholderTrack(media, isWebRtc);
                }

                SetLocalStatus(stream.LocalTrack, media);

                if (stream.MediaType == SDPMediaTypesEnum.video)
                {
                    stream.DisableUlpfec(media.Declined ? "Remote party declined the video stream." : "The video stream is rejected.");
                }

                return false;
            }

            if (media.CreatesLocalTrack)
            {
                stream.LocalTrack = CreatePlaceholderTrack(media, isWebRtc);
            }

            if (!media.CreatesLocalTrack || media.LocalStatus != MediaStreamStatusEnum.Inactive)
            {
                // A placeholder that receives (WebRTC, recvonly) needs a transport to take the remote party's media.
                if (stream.LocalTrack.IsPlaceholder && media.LocalStatus != MediaStreamStatusEnum.Inactive)
                {
                    openTransport?.Invoke(stream);
                }

                stream.LocalTrack.Capabilities = media.LocalFormats;

                // The reporting session needs the RTP clock rate to pair the NTP and RTP timestamps in its
                // sender reports and to measure jitter in RTP units.
                stream.SetRtcpRtpClockRate(media.RemoteFormats);
                stream.ConfigureResendBuffer(media.RemoteFormats);
                stream.ConfigureLossFeedback(media.RemoteFormats);

                if (media.NegotiatedRtpEventPayloadID.HasValue)
                {
                    stream.NegotiatedRtpEventPayloadID = media.NegotiatedRtpEventPayloadID.Value;
                }

                if (media.OfferedRtpEventPayloadID.HasValue)
                {
                    stream.OfferedRtpEventPayloadID = media.OfferedRtpEventPayloadID.Value;
                }

                SetLocalStatus(stream.LocalTrack, media);

                var announcement = remote.Media[media.RemoteIndex];
                if (announcement.Port < IPEndPoint.MinPort || announcement.Port > IPEndPoint.MaxPort)
                {
                    // The destination's port is left as "9", ignore, to be set some other way, such as by ICE
                    // or the first RTP packet received.
                    logger.LogWarning("Remote {SdpMediaType} announcement contained an invalid port number {Port}.", media.Kind, announcement.Port);
                }

                stream.IsRtcpMuxAgreed = media.IsRtcpMuxAgreed;

                // With ICE the ICE layer sets the destination once it's connected, and the negotiator leaves
                // it alone on renegotiation. For SIP the SDP's address is the destination.
                if (media.DestinationEndPoint != null)
                {
                    stream.DestinationEndPoint = media.DestinationEndPoint;
                }

                if (media.ControlDestinationEndPoint != null)
                {
                    stream.ControlDestinationEndPoint = media.ControlDestinationEndPoint;
                }

                logger.LogDebug("Setting remote {SdpMediaType} track with sdp destination {DestinationEndPoint} and control destination {ControlDestinationEndPoint}.", stream.MediaType, stream.DestinationEndPoint, stream.ControlDestinationEndPoint);
            }

            if (stream.MediaType == SDPMediaTypesEnum.video)
            {
                if (media.Fec != null)
                {
                    stream.EnableUlpfec(media.Fec.RedPayloadType, media.Fec.UlpfecPayloadType, media.Fec.MediaPayloadType, stream.LocalTrack.FecConfig);
                }
                else
                {
                    stream.DisableUlpfec("Video track did not negotiate active RED and ULPFEC protection.");
                }
            }

            // The next send picks its format from what this exchange agreed (RFC 3264 section 7).
            stream.ResetSendingFormat();

            return true;
        }

        /// <summary>
        /// The local track for a remote m-line no local track was there for, with the formats negotiation gave
        /// it: recvonly for WebRTC audio and video, as the transceiver W3C WebRTC creates for it, otherwise inactive
        /// (<see cref="SdpNegotiator.GetPlaceholderStatus"/>), narrowed as the remote description leaves it. A
        /// track the application adds takes its place (<see cref="RTPSession.AddLocalTrack"/>).
        /// </summary>
        private static MediaStreamTrack CreatePlaceholderTrack(SdpMediaNegotiation media, bool isWebRtc) =>
            new MediaStreamTrack(media.Kind, false, media.LocalFormats.ToList(), SdpNegotiator.GetPlaceholderStatus(isWebRtc, media.Kind))
            {
                IsPlaceholder = true,
                StreamStatus = media.LocalStatus,
                StreamStatusBeforeAnswer = media.LocalStatusBeforeAnswer,
            };

        /// <summary>
        /// Sets a local track's direction, and the one it had before an answer narrowed it, as negotiated.
        /// </summary>
        private static void SetLocalStatus(MediaStreamTrack localTrack, SdpMediaNegotiation media)
        {
            if (localTrack != null)
            {
                localTrack.StreamStatus = media.LocalStatus;
                localTrack.StreamStatusBeforeAnswer = media.LocalStatusBeforeAnswer;
            }
        }
    }
}
