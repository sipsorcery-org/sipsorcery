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
    /// <see cref="SdpNegotiator"/> decides from. The values are copied, so negotiating changes
    /// nothing in the session. The streams themselves are kept only to tell them apart: video FEC
    /// payload types are recorded per stream object.
    /// </summary>
    internal sealed class SdpNegotiationSnapshot
    {
        /// <summary>
        /// A WebRTC session (<see cref="RTCPeerConnection"/>), negotiating by RFC 9429 (JSEP): an offer's m-line
        /// it can't take is rejected in the answer however many there are, and DTLS-SRTP keys every m-line, so
        /// SDES crypto lines aren't ours to answer. A SIP session fails an offer it can take none of, for a
        /// 488 (RFC 3261 section 13.3.1.3), and rejects an RTP/SAVP m-line with crypto when it has no SDES.
        /// </summary>
        public bool IsWebRtc { get; set; }

        public bool IsMediaMultiplexed { get; set; }

        public bool IsRtcpMultiplexed { get; set; }

        /// <summary>Mandatory SDES: every stream is SRTP, keyed by the SDP's crypto lines.</summary>
        public bool UseSdpCryptoNegotiation { get; set; }

        /// <summary>Best-effort SDES: SRTP when the far end has a crypto line we can use, otherwise plain RTP.</summary>
        public bool UseSdpCryptoBestEffort { get; set; }

        /// <summary>The SDES crypto suites we support.</summary>
        public List<SDPSecurityDescription.CryptoSuites> SrtpCryptoSuites { get; set; } = new List<SDPSecurityDescription.CryptoSuites>();

        public List<SdpStreamSnapshot> AudioStreams { get; set; } = new List<SdpStreamSnapshot>();

        public List<SdpStreamSnapshot> VideoStreams { get; set; } = new List<SdpStreamSnapshot>();

        public List<SdpStreamSnapshot> TextStreams { get; set; } = new List<SdpStreamSnapshot>();

        /// <summary>
        /// A copy of the session's video FEC payload type bindings. The negotiator records the
        /// bindings a description agrees in it, so the session's own are left alone.
        /// </summary>
        public RtpFecPayloadTypes Fec { get; set; } = new RtpFecPayloadTypes();

        /// <summary>
        /// Takes a snapshot of a session's media streams.
        /// </summary>
        /// <param name="streams">The streams of every kind, those of a kind in the order of their
        /// <see cref="MediaStream.Index"/>.</param>
        public static SdpNegotiationSnapshot Take(
            RtpSessionConfig config,
            IEnumerable<SDPSecurityDescription.CryptoSuites> srtpCryptoSuites,
            IEnumerable<MediaStream> streams,
            RtpFecPayloadTypes fec)
        {
            List<SdpStreamSnapshot> OfKind(SDPMediaTypesEnum kind) =>
                streams.Where(x => x.MediaType == kind).Select(SdpStreamSnapshot.Take).ToList();

            return new SdpNegotiationSnapshot
            {
                IsMediaMultiplexed = config.IsMediaMultiplexed,
                IsRtcpMultiplexed = config.IsRtcpMultiplexed,
                UseSdpCryptoNegotiation = config.UseSdpCryptoNegotiation,
                UseSdpCryptoBestEffort = config.UseSdpCryptoBestEffort,
                SrtpCryptoSuites = srtpCryptoSuites?.ToList() ?? new List<SDPSecurityDescription.CryptoSuites>(),
                AudioStreams = OfKind(SDPMediaTypesEnum.audio),
                VideoStreams = OfKind(SDPMediaTypesEnum.video),
                TextStreams = OfKind(SDPMediaTypesEnum.text),
                Fec = fec?.Clone() ?? new RtpFecPayloadTypes(),
            };
        }

        public List<SdpStreamSnapshot> GetStreams(SDPMediaTypesEnum kind)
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
        public MediaStream Stream { get; set; }

        public SDPMediaTypesEnum Kind { get; set; }

        public int Index { get; set; }

        /// <summary>The stream's local track, or null if it has none.</summary>
        public SdpTrackSnapshot LocalTrack { get; set; }

        /// <summary>The MID the last description gave the stream.</summary>
        public string MediaID { get; set; }

        /// <summary>Best-effort SDES: the offer and answer settled on plain RTP.</summary>
        public bool IsPlainRtpAgreed { get; set; }

        /// <summary>Best-effort SDES: the stream's m-line is RTP/SAVP.</summary>
        public bool UsesSecureProfile { get; set; }

        /// <summary>The stream's SDES state, or null if it has no SRTP handler.</summary>
        public SdpSrtpSnapshot Srtp { get; set; }

        public IPEndPoint DestinationEndPoint { get; set; }

        public IPEndPoint ControlDestinationEndPoint { get; set; }

        /// <summary>
        /// The codec preferences of the stream's transceiver that still apply, or null for none
        /// (<see cref="SdpCodecPreferences.Current"/>).
        /// </summary>
        public List<SDPAudioVideoMediaFormat> CodecPreferences { get; set; }

        /// <summary>
        /// The formats our last offer had for the stream, where codec preferences chose them; null where it had
        /// the local track's.
        /// </summary>
        public List<SDPAudioVideoMediaFormat> OfferedFormats { get; set; }

        public static SdpStreamSnapshot Take(MediaStream stream)
        {
            var handler = stream.CurrentSrtpHandler;

            return new SdpStreamSnapshot
            {
                Stream = stream,
                Kind = stream.MediaType,
                Index = stream.Index,
                LocalTrack = stream.LocalTrack == null ? null : SdpTrackSnapshot.Take(stream.LocalTrack),
                MediaID = stream.MediaID,
                CodecPreferences = SdpCodecPreferences.Current(stream.CodecPreferences, stream.LocalTrack?.SupportedCapabilities),
                OfferedFormats = stream.OfferedFormats,
                IsPlainRtpAgreed = stream.IsPlainRtpAgreed,
                UsesSecureProfile = stream.UsesSecureProfile,
                Srtp = handler == null ? null : new SdpSrtpSnapshot
                {
                    IsNegotiationComplete = handler.IsNegotiationComplete,
                    LocalSecurityDescriptions = handler.LocalSecurityDescriptions?.ToList(),
                    LocalSecurityDescription = handler.LocalSecurityDescription,
                    RemoteSecurityDescription = handler.RemoteSecurityDescription,
                },
                DestinationEndPoint = stream.DestinationEndPoint,
                ControlDestinationEndPoint = stream.ControlDestinationEndPoint,
            };
        }
    }

    /// <summary>
    /// A local track, as the negotiator sees it.
    /// </summary>
    internal sealed class SdpTrackSnapshot
    {
        /// <summary>The formats the last exchange agreed, or the ones we offered while an offer of ours is out.</summary>
        public List<SDPAudioVideoMediaFormat> Capabilities { get; set; }

        /// <summary>The formats the track supports, which a remote offer is negotiated against.</summary>
        public List<SDPAudioVideoMediaFormat> SupportedCapabilities { get; set; }

        public MediaStreamStatusEnum StreamStatus { get; set; }

        public MediaStreamStatusEnum DefaultStreamStatus { get; set; }

        /// <summary>The direction the track had before an answer narrowed it, if one did.</summary>
        public MediaStreamStatusEnum? StreamStatusBeforeAnswer { get; set; }

        /// <summary>The direction the application last set, if it set one.</summary>
        public MediaStreamStatusEnum? ApplicationStreamStatus { get; set; }

        public bool NoDtmfSupport { get; set; }

        public RtpRedundancyOptions Redundancy { get; set; }

        public RtpUlpfecConfig FecConfig { get; set; }

        public static SdpTrackSnapshot Take(MediaStreamTrack track)
        {
            return new SdpTrackSnapshot
            {
                Capabilities = track.Capabilities?.ToList(),
                SupportedCapabilities = track.SupportedCapabilities?.ToList(),
                StreamStatus = track.StreamStatus,
                DefaultStreamStatus = track.DefaultStreamStatus,
                StreamStatusBeforeAnswer = track.StreamStatusBeforeAnswer,
                ApplicationStreamStatus = track.ApplicationStreamStatus,
                NoDtmfSupport = track.NoDtmfSupport,
                Redundancy = track.Redundancy,
                FecConfig = track.FecConfig,
            };
        }
    }

    /// <summary>
    /// A stream's SDES state: the keys we offered or answered with, and the pair chosen.
    /// </summary>
    internal sealed class SdpSrtpSnapshot
    {
        public bool IsNegotiationComplete { get; set; }

        /// <summary>Our crypto lines, or null if we haven't sent any.</summary>
        public List<SDPSecurityDescription> LocalSecurityDescriptions { get; set; }

        public SDPSecurityDescription LocalSecurityDescription { get; set; }

        public SDPSecurityDescription RemoteSecurityDescription { get; set; }
    }
}
