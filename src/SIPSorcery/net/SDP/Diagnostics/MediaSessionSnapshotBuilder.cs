//-----------------------------------------------------------------------------
// Filename: MediaSessionSnapshotBuilder.cs
//
// Description: Builds a MediaSessionSnapshot from a session's live state,
// without changing it.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;

namespace SIPSorcery.Net
{
#pragma warning disable SIPSORCERY002 // The snapshot is the library's own experimental API.

    /// <summary>
    /// Builds <see cref="RTPSession.GetMediaSnapshot"/>'s snapshot. It only reads: collections are copied
    /// before they're walked, as a description set on another thread can change them, and the sending format
    /// comes from <see cref="MediaStream.TryGetSendingFormat"/>, which creates nothing.
    /// </summary>
    internal static class MediaSessionSnapshotBuilder
    {
        private const string EXTMAP_PREFIX = "a=extmap:";

        public static MediaSessionSnapshot Build(RTPSession session, RtpSecureMediaOptionEnum secureMediaOption)
        {
            var remoteDescription = session.RemoteDescription;

            var streams = new List<(MediaStream Stream, int Index)>();
            AddStreams(streams, session.AudioStreamList.ToArray());
            AddStreams(streams, session.VideoStreamList.ToArray());
            AddStreams(streams, session.TextStreamList.ToArray());

            return new MediaSessionSnapshot
            {
                RemoteDescriptionVersion = remoteDescription?.AnnouncementVersion,
                RequireRenegotiation = session.RequireRenegotiation,
                SecureMediaOption = secureMediaOption,
                Cname = session.Cname,
                Streams = streams
                    .OrderBy(x => x.Stream.MediaInsertionOrder)
                    .Select(x => BuildStream(x.Stream, x.Index, remoteDescription))
                    .ToArray(),
                PeerConnection = session is RTCPeerConnection peerConnection ? BuildPeerConnection(peerConnection) : null,
            };
        }

        private static void AddStreams(List<(MediaStream, int)> streams, MediaStream[] ofKind)
        {
            for (int i = 0; i < ofKind.Length; i++)
            {
                if (ofKind[i].LocalTrack != null || ofKind[i].RemoteTrack != null)
                {
                    streams.Add((ofKind[i], i));
                }
            }
        }

        private static MediaStreamSnapshot BuildStream(MediaStream stream, int index, SDP remoteDescription)
        {
            var localTrack = stream.LocalTrack;
            var remoteTrack = stream.RemoteTrack;
            var remoteFormats = remoteTrack?.Capabilities?.ToArray();
            int? remoteMLineIndex = remoteTrack == null ? null : FindRemoteMLine(remoteDescription, stream.MediaType, index);
            bool isAudio = stream.MediaType == SDPMediaTypesEnum.audio;

            var snapshot = new MediaStreamSnapshot
            {
                Kind = stream.MediaType,
                Index = index,
                Mid = stream.MediaID,
                RemoteMLineIndex = remoteMLineIndex,
                LocalStatus = localTrack?.StreamStatus,
                RemoteStatus = remoteTrack?.StreamStatus,
                LocalStatusBeforeAnswer = localTrack?.StreamStatusBeforeAnswer,
                IsRejected = stream.RejectedInAnswer,
                Agreed = BuildFormats(localTrack?.Capabilities, remoteFormats),
                Sending = stream.TryGetSendingFormat(out var sending) ? BuildFormat(sending, remoteFormats) : null,
                CodecPreferences = BuildFormats(stream.CodecPreferences, remoteFormats),
                TelephoneEventPayloadType = isAudio ? stream.NegotiatedRtpEventPayloadID : null,
                OfferedTelephoneEventPayloadType = isAudio ? stream.OfferedRtpEventPayloadID : null,
                HeaderExtensions = stream.GetHeaderExtensionsForSnapshot().ToArray(),
                UnknownRemoteExtmaps = remoteMLineIndex == null
                    ? Array.Empty<string>()
                    : remoteDescription.Media[remoteMLineIndex.Value].ExtraMediaAttributes.ToArray()
                        .Where(x => x != null && x.StartsWith(EXTMAP_PREFIX, StringComparison.OrdinalIgnoreCase))
                        .ToArray(),
                IsNackAgreed = stream.IsNackAgreed,
                CanRequestKeyFrame = stream.CanRequestKeyFrame,
                LocalSsrc = localTrack?.Ssrc,
                RemoteSdpSsrcs = CopyKeys(remoteTrack?.SdpSsrc),
                RemoteSsrc = remoteTrack == null || remoteTrack.Ssrc == 0 ? null : remoteTrack.Ssrc,
                Destination = stream.DestinationEndPoint?.ToString(),
                ControlDestination = stream.ControlDestinationEndPoint?.ToString(),
                Security = stream.GetSecurityForSnapshot(),
                IsRtcpOpen = stream.RtcpSession == null ? null : !stream.RtcpSession.IsClosed,
            };

            var fec = stream.FecEncoder;
            if (fec != null)
            {
                snapshot.Fec = new FecSnapshot
                {
                    RedPayloadType = fec.RedPayloadType,
                    UlpfecPayloadType = fec.UlpfecPayloadType,
                    MediaPayloadType = fec.MediaPayloadType,
                };
            }

            return snapshot;
        }

        /// <summary>
        /// The m-line of the remote description a kind's stream is matched to: the session matches the n-th
        /// stream of a kind to the n-th m-line of that kind (<see cref="SdpNegotiator"/>).
        /// </summary>
        private static int? FindRemoteMLine(SDP remoteDescription, SDPMediaTypesEnum kind, int index)
        {
            var media = remoteDescription?.Media;
            if (media == null)
            {
                return null;
            }

            int ofKind = 0;
            for (int i = 0; i < media.Count; i++)
            {
                if (media[i].Media == kind && ofKind++ == index)
                {
                    return i;
                }
            }

            return null;
        }

        internal static IReadOnlyList<FormatSnapshot> BuildFormats(List<SDPAudioVideoMediaFormat> formats, SDPAudioVideoMediaFormat[] remoteFormats)
            => formats?.ToArray().Select(x => BuildFormat(x, remoteFormats)).ToArray();

        private static FormatSnapshot BuildFormat(SDPAudioVideoMediaFormat format, SDPAudioVideoMediaFormat[] remoteFormats)
        {
            var snapshot = new FormatSnapshot
            {
                PayloadType = format.ID,
                Rtpmap = format.Rtpmap,
                Fmtp = string.IsNullOrEmpty(format.Fmtp) ? null : format.Fmtp,
                RtcpFeedback = format.IsVideoMediaCodec ? format.SupportedRtcpFeedbackMessages.ToArray() : null,
            };

            foreach (var remote in remoteFormats ?? Array.Empty<SDPAudioVideoMediaFormat>())
            {
                if (remote.ID == format.ID && SDPAudioVideoMediaFormat.AreMatch(remote, format))
                {
                    snapshot.IsInRemote = true;
                    snapshot.RemoteFmtp = remote.Fmtp ?? string.Empty;
                    break;
                }
            }

            return snapshot;
        }

        private static IReadOnlyList<uint> CopyKeys<T>(Dictionary<uint, T> dictionary)
        {
            if (dictionary == null || dictionary.Count == 0)
            {
                return Array.Empty<uint>();
            }

            var keys = new uint[dictionary.Count];
            dictionary.Keys.CopyTo(keys, 0);
            return keys;
        }

        private static PeerConnectionSnapshot BuildPeerConnection(RTCPeerConnection peerConnection)
        {
            var sctp = peerConnection.sctp;

            return new PeerConnectionSnapshot
            {
                SignalingState = peerConnection.signalingState,
                PendingLocalDescription = peerConnection.pendingLocalDescription?.type,
                CurrentLocalDescription = peerConnection.currentLocalDescription?.type,
                PendingRemoteDescription = peerConnection.pendingRemoteDescription?.type,
                CurrentRemoteDescription = peerConnection.currentRemoteDescription?.type,
                IceConnectionState = peerConnection.iceConnectionState,
                ConnectionState = peerConnection.connectionState,
                IsDtlsClient = peerConnection.IsDtlsClient,
                IsDtlsComplete = peerConnection.IsDtlsNegotiationComplete,
                SctpState = sctp?.state,
                SctpMaxMessageSize = sctp?.maxMessageSize,
                DataChannels = peerConnection.DataChannels.ToArray()
                    .OrderBy(x => x.id ?? int.MaxValue)
                    .ThenBy(x => x.label, StringComparer.Ordinal)
                    .Select(x => new DataChannelSnapshot
                    {
                        Label = x.label,
                        Id = x.id,
                        State = x.readyState,
                        Ordered = x.ordered,
                        MaxRetransmits = x.maxRetransmits,
                        MaxPacketLifeTime = x.maxPacketLifeTime,
                        Protocol = x.protocol,
                        Negotiated = x.negotiated,
                        BufferedAmount = x.bufferedAmount,
                    })
                    .ToArray(),
            };
        }
    }

#pragma warning restore SIPSORCERY002
}
