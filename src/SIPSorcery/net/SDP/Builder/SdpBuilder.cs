//-----------------------------------------------------------------------------
// Filename: SdpBuilder.cs
//
// Description: Builds our SDP offers and answers, for RTPSession (SIP) and
// RTCPeerConnection (WebRTC), from a copy of the session's streams. Step 4 of
// docs/sdp-negotiation-refactor.md.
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
    /// An answer is built the way an offer is, from our streams in the offer's order, with the offer's
    /// m-lines that none of them answers added as rejected (port 0) after. Answers that walk the offer's
    /// m-lines are step 5 of docs/sdp-negotiation-refactor.md.
    /// </remarks>
    internal static class SdpBuilder
    {
        /// <summary>
        /// Builds an offer.
        /// </summary>
        public static SdpBuildResult BuildOffer(SdpBuildInput input, ISdpTransportProfile profile, ILogger logger)
            => Build(SdpType.offer, input, null, profile, logger);

        /// <summary>
        /// Builds an answer to an offer.
        /// </summary>
        /// <param name="input">Our side.</param>
        /// <param name="offer">The offer. Its m-lines that none of our streams answers are rejected.</param>
        /// <param name="profile">SIP or WebRTC.</param>
        /// <param name="logger">For warnings.</param>
        public static SdpBuildResult BuildAnswer(SdpBuildInput input, SDP offer, ISdpTransportProfile profile, ILogger logger)
            => Build(SdpType.answer, input, offer, profile, logger);

        private static SdpBuildResult Build(SdpType mode, SdpBuildInput input, SDP offer, ISdpTransportProfile profile, ILogger logger)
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

            int offerMidExtensionId = mode == SdpType.offer && profile.UsesHeaderExtensions ?
                GetMidHeaderExtensionIdForOffer(result.HeaderExtensionIds, input.Streams, logger) : 0;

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

                var previous = remote?.Media.FirstOrDefault(a => a.MLineIndex == mindex);

                var announcement = new SDPMediaAnnouncement(stream.Kind, profile.GetPort(stream, mode, previous), stream.Formats);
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
                    AddHeaderExtensions(announcement, stream, mode, offerMidExtensionId, result, logger);
                }

                sdp.Media.Add(announcement);
            }

            profile.Finish(sdp, mode, remote, mediaIndex, result, logger);

            if (offer != null)
            {
                sdp.AddRejectedMedia(offer);
            }

            return result;
        }

        /// <summary>
        /// Adds an audio or video m-line's RTP header extensions (a=extmap), for offers and answers alike.
        /// </summary>
        /// <remarks>
        /// An extension keeps the ID it has had in this session's offers and answers. With no remote
        /// extensions for the stream yet, an offer has all of the local track's. Otherwise an offer or
        /// answer has the ones both sides have, by the remote description's URI, at the ID agreed for it.
        /// Each has the MID extension too (RFC 9143 section 9.1).
        /// </remarks>
        private static void AddHeaderExtensions(SDPMediaAnnouncement announcement, SdpBuildStream stream, SdpType mode,
            int offerMidExtensionId, SdpBuildResult result, ILogger logger)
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
