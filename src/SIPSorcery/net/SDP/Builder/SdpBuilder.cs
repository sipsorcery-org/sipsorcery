//-----------------------------------------------------------------------------
// Filename: SdpBuilder.cs
//
// Description: Builds our SDP offers and answers, for RTPSession (SIP) and
// RTCPeerConnection (WebRTC), from a copy of the session's streams (the design
// is in docs/sdp-negotiation-refactor.md).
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
    /// Builds our SDP offers and answers. What differs between SIP and WebRTC is in an
    /// <see cref="ISdpTransportProfile"/>. The builder changes nothing in the session: what has to be
    /// installed for the SDP (SDES keys, header extension IDs) comes back in the
    /// <see cref="SdpBuildResult"/>, for the session to install.
    /// </summary>
    /// <remarks>
    /// An offer has our streams, each in the place the last exchange gave it, and new ones after (RFC 3264
    /// section 8). An answer walks the offer's m-lines (docs/sdp-negotiation-refactor.md, section 2.2): one
    /// m-line for each, in its order and of its media type (RFC 3264 section 6), answered by the stream
    /// negotiation matched to it, or rejected with port 0. Our streams the offer doesn't have wait for our
    /// next offer.
    /// </remarks>
    internal static class SdpBuilder
    {
        /// <summary>
        /// Builds an offer.
        /// </summary>
        public static SdpBuildResult BuildOffer(SdpBuildInput input, ISdpTransportProfile profile, ILogger logger)
        {
            var (sdp, result) = Start(input, profile);

            int offerMidExtensionId = profile.UsesHeaderExtensions ?
                GetMidHeaderExtensionIdForOffer(result.HeaderExtensionIds, input.Streams, logger) : 0;
            int offerTransportWideCCExtensionId = profile.UsesHeaderExtensions ?
                GetTransportWideCCHeaderExtensionIdForOffer(result.HeaderExtensionIds, input.Streams, logger) : 0;

            var remote = input.RemoteDescription;
            int mediaIndex = 0;
            int nextMediaIndex = remote?.Media.Count ?? 0;
            var kindIndexes = new Dictionary<SDPMediaTypesEnum, int>();

            foreach (var stream in input.Streams)
            {
                int mindex;
                string midTag;

                if (remote == null)
                {
                    mindex = mediaIndex;
                    midTag = mediaIndex.ToString();
                }
                else
                {
                    // A stream keeps the place the last exchange gave it: the remote description's m-line of
                    // its kind with the same index.
                    kindIndexes.TryGetValue(stream.Kind, out int kindIndex);
                    kindIndexes[stream.Kind] = kindIndex + 1;
                    (mindex, midTag) = remote.GetIndexForMediaType(stream.Kind, kindIndex);

                    // New media streams follow the existing SDP media sections (RFC 3264 section 8.1).
                    if (mindex == SDP.MEDIA_INDEX_NOT_PRESENT)
                    {
                        mindex = nextMediaIndex++;
                        midTag = profile.GetNewMediaID(mindex);
                    }
                }
                mediaIndex++;

                // By position: an SDP built in code needn't number its m-lines.
                var previous = remote != null && mindex >= 0 && mindex < remote.Media.Count ? remote.Media[mindex] : null;
                sdp.Media.Add(CreateStreamLine(stream, SdpType.offer, mindex, midTag, previous, offerMidExtensionId, offerTransportWideCCExtensionId, profile, result, logger));
            }

            profile.Finish(sdp, SdpType.offer, remote, mediaIndex, result, logger);

            return result;
        }

        /// <summary>
        /// Builds an answer to an offer, with an m-line for each of the offer's, in its order (RFC 3264 section
        /// 6, RFC 9429 section 5.3.1).
        /// </summary>
        /// <param name="input">Our side. An audio, video or text m-line of the offer is answered by our stream of
        /// its kind with the same index, the one negotiation matched it to.</param>
        /// <param name="offer">The offer.</param>
        /// <param name="profile">SIP or WebRTC.</param>
        /// <param name="logger">For warnings.</param>
        /// <remarks>
        /// An m-line is rejected (port 0, the offer's media type, protocol and first format) when there's no stream
        /// for it, the offer declined it or negotiation rejected it (<see cref="SdpBuildStream.RejectedInAnswer"/>),
        /// or it isn't audio,
        /// video or text and the profile doesn't take it (for WebRTC, a data channel). It has the offer's MID if
        /// the offer's m-line had one, and only then (RFC 9429 section 5.3.1).
        /// </remarks>
        public static SdpBuildResult BuildAnswer(SdpBuildInput input, SDP offer, ISdpTransportProfile profile, ILogger logger)
        {
            var (sdp, result) = Start(input, profile);
            var kindIndexes = new Dictionary<SDPMediaTypesEnum, int>();

            for (int mindex = 0; mindex < offer.Media.Count; mindex++)
            {
                var offered = offer.Media[mindex];
                SDPMediaAnnouncement answered = null;

                if (offered.Media == SDPMediaTypesEnum.audio || offered.Media == SDPMediaTypesEnum.video || offered.Media == SDPMediaTypesEnum.text)
                {
                    kindIndexes.TryGetValue(offered.Media, out int kindIndex);
                    kindIndexes[offered.Media] = kindIndex + 1;

                    var stream = input.Streams.FirstOrDefault(s => s.Kind == offered.Media && s.KindIndex == kindIndex);
                    if (stream != null && !stream.RejectedInAnswer)
                    {
                        answered = CreateStreamLine(stream, SdpType.answer, mindex, offered.MediaID, offered, 0, 0, profile, result, logger);
                    }
                }
                else
                {
                    answered = profile.AnswerOtherMedia(sdp, offer, offered, logger);
                }

                if (answered == null)
                {
                    answered = CreateRejectedLine(sdp, offered);
                }

                answered.MLineIndex = mindex;
                sdp.Media.Add(answered);
            }

            profile.Finish(sdp, SdpType.answer, offer, offer.Media.Count, result, logger);

            return result;
        }

        private static (SDP sdp, SdpBuildResult result) Start(SdpBuildInput input, ISdpTransportProfile profile)
        {
            var sdp = new SDP(IPAddress.Loopback);
            sdp.SessionId = input.SessionId;

            var result = new SdpBuildResult
            {
                Sdp = sdp,
                HeaderExtensionIds = input.HeaderExtensionIds == null ?
                    new Dictionary<string, int>() : new Dictionary<string, int>(input.HeaderExtensionIds),
            };

            profile.AddSessionLines(sdp);

            return (sdp, result);
        }

        /// <summary>
        /// A stream's m-line: its port, formats, direction, MID and SSRC, the profile's lines, and for audio and
        /// video the header extensions. In an offer an H.264 format without packetization-mode says mode 1, the one
        /// SIPSorcery sends (<see cref="SdpFmtpConfiguration.WithOurPacketizationMode"/>); an answer's formats have
        /// the offer's mode, which negotiation agrees only as mode 1.
        /// </summary>
        /// <param name="previous">The last remote description's m-line in the same place, or null. In an answer,
        /// the offer's.</param>
        private static SDPMediaAnnouncement CreateStreamLine(SdpBuildStream stream, SdpType mode, int mindex, string midTag,
            SDPMediaAnnouncement previous, int offerMidExtensionId, int offerTransportWideCCExtensionId, ISdpTransportProfile profile,
            SdpBuildResult result, ILogger logger)
        {
            var formats = mode == SdpType.offer && stream.Kind == SDPMediaTypesEnum.video
                ? stream.Formats?.Select(SdpFmtpConfiguration.WithOurPacketizationMode).ToList()
                : stream.Formats;

            var announcement = new SDPMediaAnnouncement(stream.Kind, profile.GetPort(stream, mode, previous), formats);
            announcement.MediaStreamStatus = stream.StreamStatus;
            announcement.MediaID = midTag;
            announcement.MLineIndex = mindex;

            if (stream.Ssrc != 0 && stream.Cname != null)
            {
                announcement.SsrcAttributes.Add(new SDPSsrcAttribute(stream.Ssrc, stream.Cname, null));
            }

            profile.AddMediaLines(announcement, stream, mode, previous, result);

            if (profile.UsesHeaderExtensions &&
                (stream.Kind == SDPMediaTypesEnum.audio || stream.Kind == SDPMediaTypesEnum.video))
            {
                AddHeaderExtensions(announcement, stream, mode, offerMidExtensionId, offerTransportWideCCExtensionId, result, logger);
            }

            return announcement;
        }

        /// <summary>
        /// An offer's m-line rejected in the answer: port 0, with the offer's media type, protocol, first format
        /// and MID, and nothing else (RFC 3264 section 6). It has a connection line of its own if the SDP has none
        /// (RFC 8866 section 5.7).
        /// </summary>
        internal static SDPMediaAnnouncement CreateRejectedLine(SDP answer, SDPMediaAnnouncement offered)
        {
            var rejected = SDPMediaAnnouncement.CreateRejected(offered);

            if (answer.Connection == null)
            {
                rejected.Connection = new SDPConnectionInformation(IPAddress.Any);
            }

            return rejected;
        }

        /// <summary>
        /// Adds an audio or video m-line's RTP header extensions (a=extmap), for offers and answers alike.
        /// </summary>
        /// <remarks>
        /// An extension keeps the ID it has had in this session's offers and answers. With no remote
        /// extensions for the stream yet, an offer has all of the local track's. Otherwise an offer or
        /// answer has the ones both sides have, by the remote description's URI, at the ID agreed for it.
        /// Each has the MID extension too (RFC 9143 section 9.1), and the transport-wide sequence number
        /// extension: in every offer, and in an answer if the offer's m-line has it.
        /// </remarks>
        private static void AddHeaderExtensions(SDPMediaAnnouncement announcement, SdpBuildStream stream, SdpType mode,
            int offerMidExtensionId, int offerTransportWideCCExtensionId, SdpBuildResult result, ILogger logger)
        {
            var ids = result.HeaderExtensionIds;
            var localExtensions = stream.LocalHeaderExtensions;
            var remoteExtensions = stream.RemoteHeaderExtensions;

            if (localExtensions?.Count > 0)
            {
                if (remoteExtensions == null || remoteExtensions.Count == 0)
                {
                    if (mode == SdpType.offer)
                    {
                        foreach (var localExtension in localExtensions)
                        {
                            var (id, uri) = result.GetHeaderExtension(localExtension);

                            // The same ID for an extension every time it's offered.
                            if (ids.TryGetValue(uri, out int usedId))
                            {
                                id = usedId;
                            }
                            else
                            {
                                ids[uri] = id;
                            }

                            ChooseHeaderExtension(announcement, localExtension, id, uri, result, mode, logger, replace: true);
                        }
                    }
                }
                else
                {
                    foreach (var remoteExtension in remoteExtensions)
                    {
                        var localExtension = localExtensions.FirstOrDefault(ext => ext.MatchesExtension(remoteExtension.Uri));
                        if (localExtension != null && ids.TryGetValue(remoteExtension.Uri, out int id))
                        {
                            // The ID agreed for the extension, and the remote description's URI for it.
                            ChooseHeaderExtension(announcement, localExtension, id, remoteExtension.Uri, result, mode, logger, replace: false);
                        }
                    }
                }
            }

            AddMidHeaderExtension(announcement, mode == SdpType.offer ? offerMidExtensionId : stream.RemoteMidHeaderExtensionId, logger);
            AddTransportWideCCHeaderExtension(announcement,
                mode == SdpType.offer ? offerTransportWideCCExtensionId : stream.RemoteTransportWideCCHeaderExtensionId, logger);
        }

        private static void ChooseHeaderExtension(SDPMediaAnnouncement announcement, RTPHeaderExtension localExtension,
            int id, string uri, SdpBuildResult result, SdpType mode, ILogger logger, bool replace)
        {
            result.HeaderExtensions.Add(new SdpHeaderExtensionChoice { Extension = localExtension, Id = id, Uri = uri });

            // A copy with the chosen ID and URI: the track's own extension is the session's to change.
            var entry = RTPHeaderExtension.GetRTPHeaderExtension(id, uri, announcement.Media) ??
                new SdpExtmapEntry(localExtension, id, uri);

            logger.LogDebug("[create{Mode}] - {Media}:[{MediaID}] - Add HeaderExtensions:[{Id} - {Uri}]",
                mode == SdpType.offer ? "Offer" : "Answer", announcement.Media, announcement.MediaID, id, uri);

            if (replace)
            {
                announcement.HeaderExtensions[id] = entry;
            }
            else
            {
                announcement.HeaderExtensions.Add(id, entry);
            }
        }

        /// <summary>
        /// The ID for the MID header extension in an offer. RFC 9143 section 9.1 requires the extension in
        /// each bundled RTP m= section of every offer and answer, and section 12 the same ID in all of them.
        /// </summary>
        /// <param name="ids">The ID of each header extension URI so far. The MID extension's is recorded in it.</param>
        /// <param name="streams">Our streams.</param>
        /// <param name="logger">For a warning if there's no ID free.</param>
        /// <returns>The ID already used for the extension, unless a remote description has since used it for
        /// another one, otherwise the lowest one-byte ID no other header extension uses, or 0 if there's none free.</returns>
        internal static int GetMidHeaderExtensionIdForOffer(Dictionary<string, int> ids, IEnumerable<SdpBuildStream> streams, ILogger logger)
        {
            if (ids.TryGetValue(SdesMidExtension.RTP_HEADER_EXTENSION_URI, out int usedId) &&
                !ids.Any(x => x.Value == usedId && x.Key != SdesMidExtension.RTP_HEADER_EXTENSION_URI))
            {
                return usedId;
            }

            var takenIds = new HashSet<int>(ids.Values);
            foreach (var stream in streams.Where(x => x.Kind == SDPMediaTypesEnum.audio || x.Kind == SDPMediaTypesEnum.video))
            {
                if (stream.LocalHeaderExtensions != null)
                {
                    foreach (var extension in stream.LocalHeaderExtensions)
                    {
                        takenIds.Add(extension.Id);
                    }
                }
            }

            for (int id = 1; id <= SdesMidExtension.MAX_ONE_BYTE_ID; id++)
            {
                if (!takenIds.Contains(id))
                {
                    ids[SdesMidExtension.RTP_HEADER_EXTENSION_URI] = id;
                    return id;
                }
            }

            logger.LogWarning("No header extension ID is free for the MID header extension, it won't be offered.");
            return 0;
        }

        /// <summary>
        /// The ID for the transport-wide sequence number header extension in an offer
        /// (draft-holmer-rmcat-transport-wide-cc-extensions-01 section 4). It's offered in each audio and video
        /// m= section, with the same ID in all of them, so a browser sending to us gets the feedback it sets its
        /// bitrate from.
        /// </summary>
        /// <param name="ids">The ID of each header extension URI so far, the MID extension's included. The
        /// extension's is recorded in it.</param>
        /// <param name="streams">Our streams.</param>
        /// <param name="logger">For a warning if there's no ID free.</param>
        /// <returns>The ID already used for the extension, unless another extension has it since, otherwise the
        /// ID a local track's own extension has, otherwise the lowest one-byte ID no other header extension uses,
        /// or 0 if there's none free.</returns>
        internal static int GetTransportWideCCHeaderExtensionIdForOffer(Dictionary<string, int> ids, IEnumerable<SdpBuildStream> streams, ILogger logger)
        {
            const string uri = TransportWideCCExtension.RTP_HEADER_EXTENSION_URI;

            bool IsFree(int id) => !ids.Any(x => x.Value == id && x.Key != uri);

            if (ids.TryGetValue(uri, out int usedId) && IsFree(usedId))
            {
                return usedId;
            }

            var mediaStreams = streams.Where(x => x.Kind == SDPMediaTypesEnum.audio || x.Kind == SDPMediaTypesEnum.video).ToList();
            var takenIds = new HashSet<int>(ids.Where(x => x.Key != uri).Select(x => x.Value));

            foreach (var stream in mediaStreams)
            {
                if (stream.LocalHeaderExtensions != null)
                {
                    foreach (var extension in stream.LocalHeaderExtensions)
                    {
                        // An extension the application gave a track has the ID it chose.
                        if (extension is TransportWideCCExtension && extension.Id >= 1 && extension.Id <= SdesMidExtension.MAX_ONE_BYTE_ID &&
                            IsFree(extension.Id))
                        {
                            ids[uri] = extension.Id;
                            return extension.Id;
                        }

                        takenIds.Add(extension.Id);
                    }
                }
            }

            for (int id = 1; id <= SdesMidExtension.MAX_ONE_BYTE_ID; id++)
            {
                if (!takenIds.Contains(id))
                {
                    ids[uri] = id;
                    return id;
                }
            }

            logger.LogWarning("No header extension ID is free for the transport-wide sequence number header extension, it won't be offered.");
            return 0;
        }

        /// <summary>
        /// Adds the transport-wide sequence number header extension to an audio or video m= section of an offer or
        /// answer, unless the local track's own extensions have put it there already.
        /// </summary>
        /// <param name="announcement">The m= section.</param>
        /// <param name="id">The ID for the extension, or 0 to leave it out.</param>
        /// <param name="logger">For a warning if the ID is taken.</param>
        private static void AddTransportWideCCHeaderExtension(SDPMediaAnnouncement announcement, int id, ILogger logger)
        {
            if (id == 0 || announcement.HeaderExtensions.Values.Any(x => x is TransportWideCCExtension))
            {
                return;
            }

            if (announcement.HeaderExtensions.TryGetValue(id, out var other))
            {
                logger.LogWarning("The transport-wide sequence number header extension was left out of m= section {MediaID}: its ID {Id} is used by {Uri}.",
                    announcement.MediaID, id, other.Uri);
                return;
            }

            announcement.HeaderExtensions.Add(id, new TransportWideCCExtension(id));
        }

        /// <summary>
        /// Adds the MID header extension to an audio or video m= section of an offer or answer.
        /// </summary>
        /// <param name="announcement">The m= section.</param>
        /// <param name="id">The ID for the extension, or 0 to leave it out.</param>
        /// <param name="logger">For a warning if the ID is taken.</param>
        private static void AddMidHeaderExtension(SDPMediaAnnouncement announcement, int id, ILogger logger)
        {
            if (id == 0 || announcement.HeaderExtensions.Values.Any(x => x is SdesMidExtension))
            {
                return;
            }

            if (announcement.HeaderExtensions.TryGetValue(id, out var other))
            {
                logger.LogWarning("The MID header extension was left out of m= section {MediaID}: its ID {Id} is used by {Uri}.", announcement.MediaID, id, other.Uri);
                return;
            }

            announcement.HeaderExtensions.Add(id, new SdesMidExtension(id));
        }
    }
}
