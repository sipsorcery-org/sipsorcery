//-----------------------------------------------------------------------------
// Filename: SdpNegotiationSnapshot.cs
//
// Description: Our side of an SDP negotiation, copied from a session before a
// remote description is negotiated against it.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Our side of an SDP negotiation: the session's settings and, per media stream, what
    /// <see cref="SdpNegotiator"/> decides from. The values are copied and the snapshot is immutable, so
    /// negotiating changes neither it nor the session. The streams themselves are kept only to tell them
    /// apart: video FEC payload types are recorded per stream object.
    /// </summary>
    internal sealed class SdpNegotiationSnapshot
    {
        /// <summary>
        /// A WebRTC session (<see cref="RTCPeerConnection"/>), negotiating by RFC 9429 (JSEP): an offer's m-line
        /// it can't take is rejected in the answer however many there are, and DTLS-SRTP keys every m-line, so
        /// SDES crypto lines aren't ours to answer. A SIP session fails an offer it can take none of, for a
        /// 488 (RFC 3261 section 13.3.1.3), and rejects an RTP/SAVP m-line with crypto when it has no SDES.
        /// </summary>
        public bool IsWebRtc { get; }

        public bool IsMediaMultiplexed { get; }

        /// <summary>The session has no RTCP socket, so RTCP is multiplexed whether or not it's agreed.</summary>
        public bool IsRtcpMultiplexed { get; }

        /// <summary>Mandatory SDES: every stream is SRTP, keyed by the SDP's crypto lines.</summary>
        public bool UseSdpCryptoNegotiation { get; }

        /// <summary>Best-effort SDES: SRTP when the far end has a crypto line we can use, otherwise plain RTP.</summary>
        public bool UseSdpCryptoBestEffort { get; }

        /// <summary>The SDES crypto suites we support.</summary>
        public IReadOnlyList<SDPSecurityDescription.CryptoSuites> SrtpCryptoSuites { get; }

        public IReadOnlyList<SdpStreamSnapshot> AudioStreams { get; }

        public IReadOnlyList<SdpStreamSnapshot> VideoStreams { get; }

        public IReadOnlyList<SdpStreamSnapshot> TextStreams { get; }

        private readonly RtpFecPayloadTypes _fec;

        private SdpNegotiationSnapshot(
            RtpSessionConfig config,
            IEnumerable<SDPSecurityDescription.CryptoSuites> srtpCryptoSuites,
            IEnumerable<MediaStream> streams,
            RtpFecPayloadTypes fec,
            bool isWebRtc)
        {
            IReadOnlyList<SdpStreamSnapshot> OfKind(SDPMediaTypesEnum kind) =>
                streams.Where(x => x.MediaType == kind).Select(SdpStreamSnapshot.TakeSnapshot).ToList().AsReadOnly();

            IsWebRtc = isWebRtc;
            IsMediaMultiplexed = config.IsMediaMultiplexed;
            IsRtcpMultiplexed = config.IsRtcpMultiplexed;
            UseSdpCryptoNegotiation = config.UseSdpCryptoNegotiation;
            UseSdpCryptoBestEffort = config.UseSdpCryptoBestEffort;
            SrtpCryptoSuites = (srtpCryptoSuites?.ToList() ?? new List<SDPSecurityDescription.CryptoSuites>()).AsReadOnly();
            AudioStreams = OfKind(SDPMediaTypesEnum.audio);
            VideoStreams = OfKind(SDPMediaTypesEnum.video);
            TextStreams = OfKind(SDPMediaTypesEnum.text);
            _fec = fec?.Clone() ?? new RtpFecPayloadTypes();
        }

        /// <summary>
        /// Takes a snapshot of a session's media streams.
        /// </summary>
        /// <param name="streams">The streams of every kind, those of a kind in the order of their
        /// <see cref="MediaStream.Index"/>.</param>
        /// <param name="isWebRtc">Whether to negotiate by WebRTC's rules, see <see cref="IsWebRtc"/>.</param>
        public static SdpNegotiationSnapshot TakeSnapshot(
            RtpSessionConfig config,
            IEnumerable<SDPSecurityDescription.CryptoSuites> srtpCryptoSuites,
            IEnumerable<MediaStream> streams,
            RtpFecPayloadTypes fec,
            bool isWebRtc) => new SdpNegotiationSnapshot(config, srtpCryptoSuites, streams, fec, isWebRtc);

        /// <summary>
        /// A new copy of the session's video FEC payload type bindings, as they were when the snapshot was
        /// taken, for a negotiation to record the bindings a description agrees in.
        /// </summary>
        public RtpFecPayloadTypes CopyFec() => _fec.Clone();

        public IReadOnlyList<SdpStreamSnapshot> GetStreams(SDPMediaTypesEnum kind)
        {
            switch (kind)
            {
                case SDPMediaTypesEnum.audio:
                    return AudioStreams;
                case SDPMediaTypesEnum.video:
                    return VideoStreams;
                case SDPMediaTypesEnum.text:
                    return TextStreams;
                default:
                    return new List<SdpStreamSnapshot>();
            }
        }
    }

    /// <summary>
    /// One of our media streams, as the negotiator sees it.
    /// </summary>
    internal sealed class SdpStreamSnapshot
    {
        /// <summary>The stream, to tell it apart from the others. The negotiator doesn't change it.</summary>
        public MediaStream Stream { get; }

        public SDPMediaTypesEnum Kind { get; }

        public int Index { get; }

        /// <summary>The stream's local track, or null if it has none.</summary>
        public SdpTrackSnapshot LocalTrack { get; }

        /// <summary>The MID the last description gave the stream.</summary>
        public string MediaID { get; }

        /// <summary>Best-effort SDES: the offer and answer settled on plain RTP.</summary>
        public bool IsPlainRtpAgreed { get; }

        /// <summary>Best-effort SDES: the stream's m-line is RTP/SAVP.</summary>
        public bool UsesSecureProfile { get; }

        /// <summary>The stream's SDES state, or null if it has no SRTP handler.</summary>
        public SdpSrtpSnapshot Srtp { get; }

        public IPEndPoint DestinationEndPoint { get; }

        public IPEndPoint ControlDestinationEndPoint { get; }

        /// <summary>Whether our last offer had a=rtcp-mux for the stream.</summary>
        public bool OfferedRtcpMux { get; }

        /// <summary>
        /// The codec preferences of the stream's transceiver that still apply, or null for none
        /// (<see cref="SdpCodecPreferences.Current"/>).
        /// </summary>
        public IReadOnlyList<SDPAudioVideoMediaFormat> CodecPreferences { get; }

        /// <summary>
        /// The formats our last offer had for the stream, where codec preferences chose them; null where it had
        /// the local track's.
        /// </summary>
        public IReadOnlyList<SDPAudioVideoMediaFormat> OfferedFormats { get; }

        private SdpStreamSnapshot(MediaStream stream)
        {
            var handler = stream.CurrentSrtpHandler;

            Stream = stream;
            Kind = stream.MediaType;
            Index = stream.Index;
            LocalTrack = stream.LocalTrack == null ? null : SdpTrackSnapshot.TakeSnapshot(stream.LocalTrack);
            MediaID = stream.MediaID;
            CodecPreferences = SdpCodecPreferences.Current(stream.CodecPreferences, stream.LocalTrack?.SupportedCapabilities)?.ToList().AsReadOnly();
            OfferedFormats = stream.OfferedFormats?.ToList().AsReadOnly();
            IsPlainRtpAgreed = stream.IsPlainRtpAgreed;
            UsesSecureProfile = stream.UsesSecureProfile;
            Srtp = handler == null ? null : SdpSrtpSnapshot.TakeSnapshot(handler);
            DestinationEndPoint = stream.DestinationEndPoint;
            ControlDestinationEndPoint = stream.ControlDestinationEndPoint;
            OfferedRtcpMux = stream.OfferedRtcpMux;
        }

        public static SdpStreamSnapshot TakeSnapshot(MediaStream stream) => new SdpStreamSnapshot(stream);
    }

    /// <summary>
    /// A local track, as the negotiator sees it.
    /// </summary>
    internal sealed class SdpTrackSnapshot
    {
        /// <summary>The formats the last exchange agreed, or the ones we offered while an offer of ours is out.</summary>
        public IReadOnlyList<SDPAudioVideoMediaFormat> Capabilities { get; }

        /// <summary>The formats the track supports, which a remote offer is negotiated against.</summary>
        public IReadOnlyList<SDPAudioVideoMediaFormat> SupportedCapabilities { get; }

        public MediaStreamStatusEnum StreamStatus { get; }

        public MediaStreamStatusEnum DefaultStreamStatus { get; }

        /// <summary>The direction the track had before an answer narrowed it, if one did.</summary>
        public MediaStreamStatusEnum? StreamStatusBeforeAnswer { get; }

        /// <summary>The direction the application last set, if it set one.</summary>
        public MediaStreamStatusEnum? ApplicationStreamStatus { get; }

        public bool NoDtmfSupport { get; }

        public RtpRedundancyOptions Redundancy { get; }

        public RtpUlpfecConfig FecConfig { get; }

        private SdpTrackSnapshot(MediaStreamTrack track)
        {
            Capabilities = track.Capabilities?.ToList().AsReadOnly();
            SupportedCapabilities = track.SupportedCapabilities?.ToList().AsReadOnly();
            StreamStatus = track.StreamStatus;
            DefaultStreamStatus = track.DefaultStreamStatus;
            StreamStatusBeforeAnswer = track.StreamStatusBeforeAnswer;
            ApplicationStreamStatus = track.ApplicationStreamStatus;
            NoDtmfSupport = track.NoDtmfSupport;
            Redundancy = track.Redundancy;
            FecConfig = track.FecConfig;
        }

        public static SdpTrackSnapshot TakeSnapshot(MediaStreamTrack track) => new SdpTrackSnapshot(track);
    }

    /// <summary>
    /// A stream's SDES state: the keys we offered or answered with, and the pair chosen.
    /// </summary>
    internal sealed class SdpSrtpSnapshot
    {
        public bool IsNegotiationComplete { get; }

        /// <summary>Our crypto lines, or null if we haven't sent any.</summary>
        public IReadOnlyList<SDPSecurityDescription> LocalSecurityDescriptions { get; }

        public SDPSecurityDescription LocalSecurityDescription { get; }

        public SDPSecurityDescription RemoteSecurityDescription { get; }

        private SdpSrtpSnapshot(SrtpHandler handler)
        {
            IsNegotiationComplete = handler.IsNegotiationComplete;
            LocalSecurityDescriptions = handler.LocalSecurityDescriptions?.ToList().AsReadOnly();
            LocalSecurityDescription = handler.LocalSecurityDescription;
            RemoteSecurityDescription = handler.RemoteSecurityDescription;
        }

        public static SdpSrtpSnapshot TakeSnapshot(SrtpHandler handler) => new SdpSrtpSnapshot(handler);
    }
}
