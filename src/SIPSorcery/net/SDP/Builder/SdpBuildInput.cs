//-----------------------------------------------------------------------------
// Filename: SdpBuildInput.cs
//
// Description: What SdpBuilder builds an offer or answer from, and what it hands
// back for the session to install.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Our side of an offer or answer, copied from a session for <see cref="SdpBuilder"/>.
    /// </summary>
    internal sealed class SdpBuildInput
    {
        /// <summary>The session ID for the SDP's origin (o=) line.</summary>
        public string SessionId { get; set; }

        /// <summary>
        /// The last remote description, or null if there's none. Our m-lines keep the places it gave them
        /// (RFC 3264 section 8).
        /// </summary>
        public SDP RemoteDescription { get; set; }

        /// <summary>Our media streams, in the order their m-lines were added.</summary>
        public List<SdpBuildStream> Streams { get; set; } = new List<SdpBuildStream>();

        /// <summary>
        /// The ID each RTP header extension URI has had so far in this session's offers and answers. The
        /// builder works on a copy.
        /// </summary>
        public Dictionary<string, int> HeaderExtensionIds { get; set; }

        /// <summary>
        /// Copies what the builder needs from a session's media streams.
        /// </summary>
        /// <param name="sessionId">The SDP session ID.</param>
        /// <param name="remoteDescription">The last remote description, or null.</param>
        /// <param name="streams">The streams, each with a local track.</param>
        /// <param name="rtpPort">The port a stream's m-line has when it's accepted (SIP), or null for none.</param>
        /// <param name="headerExtensionIds">The header extension IDs used so far, or null.</param>
        public static SdpBuildInput Take(
            string sessionId,
            SDP remoteDescription,
            IEnumerable<MediaStream> streams,
            Func<MediaStream, int> rtpPort,
            Dictionary<string, int> headerExtensionIds)
        {
            return new SdpBuildInput
            {
                SessionId = sessionId,
                RemoteDescription = remoteDescription,
                Streams = streams.Select(x => SdpBuildStream.Take(x, rtpPort?.Invoke(x) ?? 0)).ToList(),
                HeaderExtensionIds = headerExtensionIds == null ? null : new Dictionary<string, int>(headerExtensionIds),
            };
        }

        /// <summary>
        /// Takes streams already copied, each with the local track it has in the SDP.
        /// </summary>
        /// <param name="sessionId">The SDP session ID.</param>
        /// <param name="remoteDescription">The last remote description, or null.</param>
        /// <param name="streams">The streams, copied.</param>
        /// <param name="headerExtensionIds">The header extension IDs used so far, or null.</param>
        public static SdpBuildInput Take(
            string sessionId,
            SDP remoteDescription,
            List<SdpBuildStream> streams,
            Dictionary<string, int> headerExtensionIds)
        {
            return new SdpBuildInput
            {
                SessionId = sessionId,
                RemoteDescription = remoteDescription,
                Streams = streams,
                HeaderExtensionIds = headerExtensionIds == null ? null : new Dictionary<string, int>(headerExtensionIds),
            };
        }
    }

    /// <summary>
    /// One of our media streams, as the builder sees it.
    /// </summary>
    internal sealed class SdpBuildStream
    {
        /// <summary>The stream, for what the session installs after. The builder doesn't change it.</summary>
        public MediaStream Stream { get; set; }

        public SDPMediaTypesEnum Kind { get; set; }

        /// <summary>The stream's index among the session's streams of its kind.</summary>
        public int KindIndex { get; set; }

        /// <summary>The answer rejects the remote offer's m-line for the stream: the offer declined it, or it
        /// can't be taken.</summary>
        public bool RejectedInAnswer { get; set; }

        /// <summary>The local track's formats.</summary>
        public List<SDPAudioVideoMediaFormat> Formats { get; set; }

        public MediaStreamStatusEnum StreamStatus { get; set; }

        public MediaStreamStatusEnum DefaultStreamStatus { get; set; }

        public uint Ssrc { get; set; }

        /// <summary>The RTCP CNAME, or null if the stream has no RTCP session.</summary>
        public string Cname { get; set; }

        public uint MaximumBandwidth { get; set; }

        /// <summary>The port the stream's m-line has when it's accepted (SIP).</summary>
        public int RtpPort { get; set; }

        /// <summary>Best-effort SDES: the offer and answer settled on plain RTP.</summary>
        public bool IsPlainRtpAgreed { get; set; }

        /// <summary>Best-effort SDES: the stream's m-line is RTP/SAVP.</summary>
        public bool UsesSecureProfile { get; set; }

        /// <summary>Our SDES keys from the last exchange that agreed them, or null.</summary>
        public SDPSecurityDescription LocalSecurityDescription { get; set; }

        public bool IsSrtpNegotiationComplete { get; set; }

        /// <summary>The local track's header extensions. The objects are the track's, and are only read.</summary>
        public List<RTPHeaderExtension> LocalHeaderExtensions { get; set; }

        /// <summary>The remote track's header extensions.</summary>
        public List<RTPHeaderExtension> RemoteHeaderExtensions { get; set; }

        /// <summary>The ID of the MID header extension in the remote description's m-line, or 0.</summary>
        public int RemoteMidHeaderExtensionId { get; set; }

        public static SdpBuildStream Take(MediaStream stream, int rtpPort) => Take(stream, stream.LocalTrack, rtpPort);

        /// <summary>
        /// Copies a stream with the local track it has in the SDP, which can be one that isn't the stream's
        /// yet.
        /// </summary>
        public static SdpBuildStream Take(MediaStream stream, MediaStreamTrack track, int rtpPort)
        {
            var handler = stream.CurrentSrtpHandler;

            return new SdpBuildStream
            {
                Stream = stream,
                Kind = track.Kind,
                KindIndex = stream.Index,
                RejectedInAnswer = stream.RejectedInAnswer,
                Formats = track.Capabilities?.ToList(),
                StreamStatus = track.StreamStatus,
                DefaultStreamStatus = track.DefaultStreamStatus,
                Ssrc = track.Ssrc,
                Cname = stream.RtcpSession?.Cname,
                MaximumBandwidth = track.MaximumBandwidth,
                RtpPort = rtpPort,
                IsPlainRtpAgreed = stream.IsPlainRtpAgreed,
                UsesSecureProfile = stream.UsesSecureProfile,
                LocalSecurityDescription = handler?.LocalSecurityDescription,
                IsSrtpNegotiationComplete = handler?.IsNegotiationComplete ?? false,
                LocalHeaderExtensions = track.HeaderExtensions?.Values.ToList(),
                RemoteHeaderExtensions = stream.RemoteTrack?.HeaderExtensions?.Values.ToList(),
                RemoteMidHeaderExtensionId = stream.RemoteMidHeaderExtensionId,
            };
        }
    }

    /// <summary>
    /// An offer or answer from <see cref="SdpBuilder"/>, and what the session installs for it.
    /// </summary>
    internal sealed class SdpBuildResult
    {
        public SDP Sdp { get; set; }

        /// <summary>SDES keys of ours, per stream, for the session to set up.</summary>
        public List<SdpLocalKeys> LocalKeys { get; } = new List<SdpLocalKeys>();

        /// <summary>
        /// The ID and URI each local header extension has in the SDP, for the session to set on the track's
        /// extension, in the order they were chosen (a later one for the same extension wins).
        /// </summary>
        public List<SdpHeaderExtensionChoice> HeaderExtensions { get; } = new List<SdpHeaderExtensionChoice>();

        /// <summary>The ID of each header extension URI after this SDP, for the session's next one.</summary>
        public Dictionary<string, int> HeaderExtensionIds { get; set; } = new Dictionary<string, int>();

        /// <summary>WebRTC: the m-lines in the BUNDLE group, in its order.</summary>
        public List<SDPMediaAnnouncement> BundledMedia { get; set; }

        /// <summary>
        /// The ID and URI a local header extension has after this SDP: the one chosen in it, or its own.
        /// </summary>
        internal (int Id, string Uri) GetHeaderExtension(RTPHeaderExtension extension)
        {
            for (int i = HeaderExtensions.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(HeaderExtensions[i].Extension, extension))
                {
                    return (HeaderExtensions[i].Id, HeaderExtensions[i].Uri);
                }
            }

            return (extension.Id, extension.Uri);
        }
    }

    /// <summary>
    /// SDES keys of ours for one stream. The session gets the stream's SRTP handler, sets up the keys if
    /// there are new ones, and once the handler has both sides' keys, the stream's security context.
    /// </summary>
    internal sealed class SdpLocalKeys
    {
        public MediaStream Stream { get; set; }

        /// <summary>Our crypto lines to set up, the SDP's own list, or null to keep the ones the handler has.</summary>
        public List<SDPSecurityDescription> SecurityDescriptions { get; set; }

        /// <summary>Whether the keys go in an offer or an answer.</summary>
        public SdpType Type { get; set; }
    }

    /// <summary>
    /// The ID and URI a local header extension has in an offer or answer.
    /// </summary>
    internal sealed class SdpHeaderExtensionChoice
    {
        /// <summary>The local track's extension.</summary>
        public RTPHeaderExtension Extension { get; set; }

        public int Id { get; set; }

        public string Uri { get; set; }
    }

    /// <summary>
    /// An a=extmap line in an SDP the builder made, for a local extension of a type the library doesn't
    /// create itself. It has the extension's ID and URI, which is all the SDP needs; it doesn't send or
    /// read RTP.
    /// </summary>
    internal sealed class SdpExtmapEntry : RTPHeaderExtension
    {
        public SdpExtmapEntry(RTPHeaderExtension of, int id, string uri)
            : base(id, uri, of.ExtensionSize, of.Type, of.Medias?.ToArray())
        { }

        public override void Set(object obj) => throw new NotSupportedException("An SDP extmap entry doesn't carry a value.");

        public override byte[] Marshal() => throw new NotSupportedException("An SDP extmap entry doesn't carry a value.");

        public override object Unmarshal(RTPHeader header, byte[] data) => throw new NotSupportedException("An SDP extmap entry doesn't carry a value.");
    }
}
