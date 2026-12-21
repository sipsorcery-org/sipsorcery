//-----------------------------------------------------------------------------
// Filename: MediaSessionSnapshot.cs
//
// Description: A read-only copy of what an RTP session or peer connection has
// negotiated for its media streams, for diagnostics.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace SIPSorcery.Net
{
    /// <summary>
    /// The diagnostic IDs and help links of the library's experimental API.
    /// </summary>
    internal static class ExperimentalDiagnostics
    {
        /// <summary>The SDP inspector's: the snapshot of a session's streams and the record of each description set.</summary>
        internal const string MediaSnapshot = "SIPSORCERY002";

        /// <summary>The help page of a diagnostic, by ID.</summary>
        internal const string UrlFormat = "https://github.com/sipsorcery-org/sipsorcery/blob/master/docs/diagnostics/{0}.md";
    }

    /// <summary>
    /// What a session has negotiated for its media streams, and how they stand, at one moment, from
    /// <see cref="RTPSession.GetMediaSnapshot"/>. It holds only values, never a live object: keeping one
    /// keeps nothing else alive, it doesn't change after it's taken, and a JSON serialiser writes it as
    /// it is.
    /// </summary>
    /// <remarks>
    /// Taking one changes nothing. A snapshot taken on another thread while a description is being set
    /// may have some streams from before and some from after it.
    /// </remarks>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class MediaSessionSnapshot
    {
        /// <summary>
        /// The version (o= line) of the last remote description, or null if none has been set.
        /// </summary>
        public ulong? RemoteDescriptionVersion { get; internal set; }

        /// <summary>
        /// Whether something has changed that a new offer has to tell the remote party about
        /// (<see cref="RTPSession.RequireRenegotiation"/>).
        /// </summary>
        public bool RequireRenegotiation { get; internal set; }

        /// <summary>How the session secures its media.</summary>
        public RtpSecureMediaOptionEnum SecureMediaOption { get; internal set; }

        /// <summary>The CNAME the session gives all its streams in RTCP and a=ssrc lines.</summary>
        public string Cname { get; internal set; }

        /// <summary>
        /// The audio, video and text streams, in the order they were added, which is the order of their
        /// m-lines in an offer of ours unless a remote description placed them first. A stream with neither
        /// a local nor a remote track, which has no m-line in either description, isn't listed.
        /// </summary>
        public IReadOnlyList<MediaStreamSnapshot> Streams { get; internal set; }

        /// <summary>
        /// A peer connection's signalling, transport and data channels, or null for an
        /// <see cref="RTPSession"/> that isn't an <see cref="RTCPeerConnection"/>.
        /// </summary>
        public PeerConnectionSnapshot PeerConnection { get; internal set; }
    }

    /// <summary>
    /// A peer connection's signalling, transport and data channels in a <see cref="MediaSessionSnapshot"/>.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class PeerConnectionSnapshot
    {
        /// <summary>The signalling state (W3C WebRTC section 4.3.1).</summary>
        public RTCSignalingState SignalingState { get; internal set; }

        /// <summary>The type of the pending local description, or null if there's none.</summary>
        public RTCSdpType? PendingLocalDescription { get; internal set; }

        /// <summary>The type of the current local description, or null if there's none.</summary>
        public RTCSdpType? CurrentLocalDescription { get; internal set; }

        /// <summary>The type of the pending remote description, or null if there's none.</summary>
        public RTCSdpType? PendingRemoteDescription { get; internal set; }

        /// <summary>The type of the current remote description, or null if there's none.</summary>
        public RTCSdpType? CurrentRemoteDescription { get; internal set; }

        /// <summary>The ICE connection state.</summary>
        public RTCIceConnectionState IceConnectionState { get; internal set; }

        /// <summary>The peer connection's state.</summary>
        public RTCPeerConnectionState ConnectionState { get; internal set; }

        /// <summary>
        /// Whether we're the DTLS client (true) or server (false), or null until the offer and answer have
        /// settled it (a=setup) and the DTLS transport is made, ahead of the handshake.
        /// </summary>
        public bool? IsDtlsClient { get; internal set; }

        /// <summary>Whether the DTLS handshake has completed.</summary>
        public bool IsDtlsComplete { get; internal set; }

        /// <summary>The SCTP transport's state, or null if the peer connection has none.</summary>
        public RTCSctpTransportState? SctpState { get; internal set; }

        /// <summary>
        /// The largest message the data channels can send, the smaller of ours and the remote party's
        /// a=max-message-size, or null if the peer connection has no SCTP transport.
        /// </summary>
        public uint? SctpMaxMessageSize { get; internal set; }

        /// <summary>
        /// The data channels, open or waiting to open, by SCTP stream ID, those without one yet last. A closed
        /// channel isn't kept.
        /// </summary>
        public IReadOnlyList<DataChannelSnapshot> DataChannels { get; internal set; }
    }

    /// <summary>
    /// A data channel in a <see cref="PeerConnectionSnapshot"/>.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class DataChannelSnapshot
    {
        /// <summary>The label.</summary>
        public string Label { get; internal set; }

        /// <summary>The SCTP stream ID, or null until one is chosen.</summary>
        public ushort? Id { get; internal set; }

        /// <summary>The channel's state.</summary>
        public RTCDataChannelState State { get; internal set; }

        /// <summary>Whether messages arrive in the order they were sent.</summary>
        public bool Ordered { get; internal set; }

        /// <summary>For partial reliability, the most times a message is sent again, or null.</summary>
        public ushort? MaxRetransmits { get; internal set; }

        /// <summary>For partial reliability, how long a message is sent again for in milliseconds, or null.</summary>
        public ushort? MaxPacketLifeTime { get; internal set; }

        /// <summary>The subprotocol, or an empty string.</summary>
        public string Protocol { get; internal set; }

        /// <summary>Whether the application negotiated the channel itself, out of band.</summary>
        public bool Negotiated { get; internal set; }

        /// <summary>The bytes waiting to be sent.</summary>
        public ulong BufferedAmount { get; internal set; }
    }

    /// <summary>
    /// How a stream's media is secured in a <see cref="MediaStreamSnapshot"/>.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public enum MediaStreamSecurity
    {
        /// <summary>Plain RTP: the session doesn't use SRTP.</summary>
        Plain,

        /// <summary>Plain RTP, which best-effort SDES settled on in the offer and answer.</summary>
        PlainAgreed,

        /// <summary>SRTP, with the keys in place.</summary>
        Srtp,

        /// <summary>SRTP, waiting for its keys: from the DTLS handshake, or SDES keys from both sides.</summary>
        WaitingForKeys,
    }

    /// <summary>
    /// One audio, video or text stream in a <see cref="MediaSessionSnapshot"/>: what the offers and
    /// answers so far agreed for it, and how it stands now.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class MediaStreamSnapshot
    {
        /// <summary>Audio, video or text.</summary>
        public SDPMediaTypesEnum Kind { get; internal set; }

        /// <summary>
        /// The stream's index among the session's streams of its kind: the session's audio stream 0 is
        /// <c>AudioStreamList[0]</c>.
        /// </summary>
        public int Index { get; internal set; }

        /// <summary>The identification tag (a=mid) of its m-line in the remote description, or null.</summary>
        public string Mid { get; internal set; }

        /// <summary>
        /// The index of its m-line in the remote description, or null if the remote description has no
        /// m-line for it: the session matches a kind's streams to the description's m-lines of that kind
        /// in order.
        /// </summary>
        public int? RemoteMLineIndex { get; internal set; }

        /// <summary>The direction of our side, or null if the stream has no local track.</summary>
        public MediaStreamStatusEnum? LocalStatus { get; internal set; }

        /// <summary>The direction of the remote side, or null if the stream has no remote track.</summary>
        public MediaStreamStatusEnum? RemoteStatus { get; internal set; }

        /// <summary>
        /// Our side's direction before an answer narrowed it to <see cref="LocalStatus"/> (our answer to
        /// their offer, or theirs to ours), which the next offer starts from; null if no answer has.
        /// </summary>
        public MediaStreamStatusEnum? LocalStatusBeforeAnswer { get; internal set; }

        /// <summary>
        /// Whether our answer to the remote offer rejects its m-line (port 0): the offer declined it, or it
        /// can't be taken (no format in common, or crypto that can't be agreed).
        /// </summary>
        public bool IsRejected { get; internal set; }

        /// <summary>
        /// The formats agreed: the local track's, most preferred first, after the last offer and answer.
        /// Null if the stream has no local track.
        /// </summary>
        public IReadOnlyList<FormatSnapshot> Agreed { get; internal set; }

        /// <summary>
        /// The format media sent on the stream goes in, as <see cref="MediaStream.GetSendingFormat"/> gives
        /// it: the first codec both tracks have, or the one track's first where there's only one. Null
        /// where there's none, rather than the exception.
        /// </summary>
        public FormatSnapshot Sending { get; internal set; }

        /// <summary>
        /// The codec preferences set on the stream's transceiver, most preferred first, or null if none
        /// are set.
        /// </summary>
        public IReadOnlyList<FormatSnapshot> CodecPreferences { get; internal set; }

        /// <summary>
        /// Audio: the payload type telephone events (RFC 4733) are sent with; null for video and text.
        /// </summary>
        public int? TelephoneEventPayloadType { get; internal set; }

        /// <summary>
        /// Audio: the telephone-event payload type our last offer had, or 0; null for video and text.
        /// </summary>
        public int? OfferedTelephoneEventPayloadType { get; internal set; }

        /// <summary>
        /// The RTP header extensions the stream knows: each one the remote description or the local track has
        /// for it, or that it writes on the packets it sends; by ID, the remote one where it has one.
        /// </summary>
        public IReadOnlyList<HeaderExtensionSnapshot> HeaderExtensions { get; internal set; }

        /// <summary>
        /// The a=extmap lines of its remote m-line that the library doesn't know, as the description has
        /// them. They aren't read from packets, and an answer of ours doesn't have them.
        /// </summary>
        public IReadOnlyList<string> UnknownRemoteExtmaps { get; internal set; }

        /// <summary>Whether a receiver asks for lost packets again with generic NACKs (RFC 4585).</summary>
        public bool IsNackAgreed { get; internal set; }

        /// <summary>Whether a receiver can ask for a key frame, with PLI or FIR.</summary>
        public bool CanRequestKeyFrame { get; internal set; }

        /// <summary>The SSRC of the local track, or null if the stream has none.</summary>
        public uint? LocalSsrc { get; internal set; }

        /// <summary>The SSRCs the remote description's a=ssrc lines have for the stream.</summary>
        public IReadOnlyList<uint> RemoteSdpSsrcs { get; internal set; }

        /// <summary>
        /// The SSRC learnt from the first RTP packet received on the stream, or null until one arrives.
        /// </summary>
        public uint? RemoteSsrc { get; internal set; }

        /// <summary>Where the stream sends RTP, or null.</summary>
        public string Destination { get; internal set; }

        /// <summary>Where the stream sends RTCP, or null.</summary>
        public string ControlDestination { get; internal set; }

        /// <summary>How the stream's media is secured.</summary>
        public MediaStreamSecurity Security { get; internal set; }

        /// <summary>The stream's ULPFEC (RFC 5109) in RED, or null if it doesn't send any.</summary>
        public FecSnapshot Fec { get; internal set; }

        /// <summary>Whether its RTCP session is open: true, closed: false, or null if it has none.</summary>
        public bool? IsRtcpOpen { get; internal set; }
    }

    /// <summary>
    /// A format (payload type) in a <see cref="MediaStreamSnapshot"/>.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class FormatSnapshot
    {
        /// <summary>The payload type.</summary>
        public int PayloadType { get; internal set; }

        /// <summary>The a=rtpmap value after the payload type, such as "opus/48000/2".</summary>
        public string Rtpmap { get; internal set; }

        /// <summary>Our a=fmtp value after the payload type, or null.</summary>
        public string Fmtp { get; internal set; }

        /// <summary>
        /// Whether the remote description has this payload type for the same codec.
        /// </summary>
        public bool IsInRemote { get; internal set; }

        /// <summary>
        /// The remote description's a=fmtp value for the payload type, where <see cref="IsInRemote"/>: an
        /// empty string if it has none. Null otherwise. Some codecs' fmtp is each side's own, such as what
        /// it can receive, so it can differ from <see cref="Fmtp"/>.
        /// </summary>
        public string RemoteFmtp { get; internal set; }

        /// <summary>
        /// The RTCP feedback (a=rtcp-fb values, such as "nack pli") a video codec has, or null for a format
        /// the library doesn't give any: audio, text, RED, ULPFEC and RTX.
        /// </summary>
        public IReadOnlyList<string> RtcpFeedback { get; internal set; }
    }

    /// <summary>
    /// A stream's ULPFEC in a <see cref="MediaStreamSnapshot"/>.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class FecSnapshot
    {
        /// <summary>The RED payload type the media and FEC are sent in.</summary>
        public int RedPayloadType { get; internal set; }

        /// <summary>The ULPFEC payload type.</summary>
        public int UlpfecPayloadType { get; internal set; }

        /// <summary>The payload type of the media FEC protects.</summary>
        public int MediaPayloadType { get; internal set; }
    }

    /// <summary>
    /// An RTP header extension (RFC 8285) a stream knows, in a <see cref="MediaStreamSnapshot"/>.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class HeaderExtensionSnapshot
    {
        /// <summary>The extension's URI.</summary>
        public string Uri { get; internal set; }

        /// <summary>
        /// Its ID in the remote description's m-line for the stream, or null if it isn't there. The library
        /// reads it, with this ID, from the RTP packets it receives on the stream.
        /// </summary>
        public int? RemoteId { get; internal set; }

        /// <summary>
        /// Its ID on the local track, which the application added it to, or null if the local track
        /// doesn't have it. The library adds the MID and transport-wide sequence number to an offer or
        /// answer itself; those are in the SDP, not on the track.
        /// </summary>
        public int? LocalTrackId { get; internal set; }

        /// <summary>
        /// The ID it's written with on the RTP packets the stream sends, or null if it isn't written.
        /// </summary>
        public int? SendId { get; internal set; }

        /// <summary>
        /// Whether the next packet sent has it; one the application put on the local track goes on only when
        /// it has a value. False where <see cref="SendId"/> is set but the extension is no longer needed:
        /// the MID once an RTCP receiver report has covered our SSRC (RFC 9143 section 15).
        /// </summary>
        public bool IsSentNow { get; internal set; }
    }
}
