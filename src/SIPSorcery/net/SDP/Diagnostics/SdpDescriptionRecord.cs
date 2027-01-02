//-----------------------------------------------------------------------------
// Filename: SdpDescriptionRecord.cs
//
// Description: A read-only record of one offer, answer or rollback set on an
// RTP session or peer connection, and what it decided, for diagnostics.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace SIPSorcery.Net
{
    /// <summary>
    /// One description set on a session, local or remote, whether it succeeded or failed, from
    /// <see cref="RTPSession.OnDescriptionSet"/>: the SDP, the result, what the negotiation decided for
    /// each of a remote description's m-lines, and the session's streams before and after. Like a
    /// <see cref="MediaSessionSnapshot"/>, it holds only values.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class SdpDescriptionRecord
    {
        /// <summary>
        /// Which description set this is on the session, from 1, counting every one, recorded or not. A
        /// description set by a handler of an event raised while another is set is recorded first, since
        /// its call ends first, but has the higher number.
        /// </summary>
        public long Sequence { get; internal set; }

        /// <summary>When the call that set it began, in UTC.</summary>
        public DateTime At { get; internal set; }

        /// <summary>Ours (an offer or answer we created, or a rollback of our offer), or the remote party's.</summary>
        public bool IsLocal { get; internal set; }

        /// <summary>
        /// An offer, answer, provisional answer or rollback. A plain <see cref="RTPSession"/> takes a
        /// provisional answer as the answer, so its records are offers and answers.
        /// </summary>
        public RTCSdpType Type { get; internal set; }

        /// <summary>
        /// The SDP as the call was given it: the remote party's text as it was received, whether the call had it
        /// as text or parsed (one changed since it was parsed is written out as it was set), our offer or answer
        /// as it was created, or null for a rollback. It has what the SDP has, ICE credentials, DTLS
        /// fingerprints and SDES keys included: redact it before it's shared.
        /// </summary>
        public string Sdp { get; internal set; }

        /// <summary>The result the call returned.</summary>
        public SetDescriptionResultEnum Result { get; internal set; }

        /// <summary>
        /// Why it failed, where there's more to say than <see cref="Result"/>, such as the part of the SDP
        /// that couldn't be read or how an answer differs from our offer. Null if it succeeded.
        /// </summary>
        public string FailureReason { get; internal set; }

        /// <summary>
        /// For a remote offer or answer that succeeded, what it decided for each of its audio, video and text
        /// m-lines, in the order it has them. Empty for a local description, a rollback and a failure, which
        /// change nothing the negotiation decides. A local description's changes are the difference between
        /// <see cref="Before"/> and <see cref="After"/>.
        /// </summary>
        public IReadOnlyList<SdpMediaDecision> Media { get; internal set; }

        /// <summary>
        /// Our streams a remote answer left out, taken as declined (a SIP tolerance: some answer an audio
        /// and text offer with audio alone).
        /// </summary>
        public IReadOnlyList<SdpOmittedStream> Omitted { get; internal set; }

        /// <summary>The session's streams when the call began.</summary>
        public MediaSessionSnapshot Before { get; internal set; }

        /// <summary>
        /// The session's streams when the call ended: after every event it raised, including, for a peer
        /// connection, <see cref="RTCPeerConnection.onsignalingstatechange"/> and
        /// <see cref="RTCPeerConnection.ontrack"/>. The same as <see cref="Before"/> for a failure, unless a
        /// handler changed something.
        /// </summary>
        public MediaSessionSnapshot After { get; internal set; }
    }

    /// <summary>
    /// What a remote description decided for one of its m-lines.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public enum SdpMediaOutcome
    {
        /// <summary>The stream takes the m-line.</summary>
        Accepted,

        /// <summary>The remote party declined the stream with port 0 (RFC 3264 section 6).</summary>
        Declined,

        /// <summary>
        /// A remote offer's m-line we can't take (no format in common, or crypto we can't agree), which our
        /// answer rejects with port 0 (RFC 3264 section 6, RFC 9429 section 5.3.1).
        /// </summary>
        Rejected,
    }

    /// <summary>
    /// What a remote description's audio, video or text m-line did to the stream it's matched to, in an
    /// <see cref="SdpDescriptionRecord"/>.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class SdpMediaDecision
    {
        /// <summary>The m-line's position in the description, counting every m-line.</summary>
        public int MLineIndex { get; internal set; }

        /// <summary>Audio, video or text.</summary>
        public SDPMediaTypesEnum Kind { get; internal set; }

        /// <summary>The stream's index among the session's streams of its kind.</summary>
        public int StreamIndex { get; internal set; }

        /// <summary>The MID the m-line gives the stream, or null.</summary>
        public string Mid { get; internal set; }

        /// <summary>Accepted, declined by the remote party, or rejected by us.</summary>
        public SdpMediaOutcome Outcome { get; internal set; }

        /// <summary>Why it's <see cref="SdpMediaOutcome.Rejected"/>, or null.</summary>
        public SetDescriptionResultEnum? RejectReason { get; internal set; }

        /// <summary>The session had no stream for the m-line, so one was made.</summary>
        public bool IsNewStream { get; internal set; }

        /// <summary>
        /// The stream had no local track, so a placeholder was made with the remote party's formats:
        /// recvonly for WebRTC audio and video, as the transceiver a browser makes for it, otherwise inactive.
        /// </summary>
        public bool CreatesPlaceholderTrack { get; internal set; }

        /// <summary>The local track's direction.</summary>
        public MediaStreamStatusEnum LocalStatus { get; internal set; }

        /// <summary>The remote track's direction.</summary>
        public MediaStreamStatusEnum RemoteStatus { get; internal set; }

        /// <summary>The direction the local track had before an answer narrowed it, if one did.</summary>
        public MediaStreamStatusEnum? LocalStatusBeforeAnswer { get; internal set; }

        /// <summary>
        /// The local track's formats: the ones agreed, with the remote party's payload types, and our own
        /// fmtp where that's each side's own declaration. On a declined or rejected m-line, the formats the
        /// stream keeps for a later offer, or null if it has none.
        /// </summary>
        public IReadOnlyList<FormatSnapshot> LocalFormats { get; internal set; }

        /// <summary>
        /// The payload types of the remote track's formats, in the remote party's order: the ones agreed,
        /// or on a declined line the m-line's own. Their fmtp is in each of <see cref="LocalFormats"/>'
        /// <see cref="FormatSnapshot.RemoteFmtp"/>.
        /// </summary>
        public IReadOnlyList<int> RemotePayloadTypes { get; internal set; }

        /// <summary>
        /// The payload type to send and recognise RTP events (telephone-event) on, 0 for none, or null if
        /// unchanged.
        /// </summary>
        public int? TelephoneEventPayloadType { get; internal set; }

        /// <summary>The payload type we offered RTP events on, if they're also taken on it, or null if unchanged.</summary>
        public int? OfferedTelephoneEventPayloadType { get; internal set; }

        /// <summary>Video: the RED, ULPFEC and media payload types to protect with, or null for no FEC.</summary>
        public FecSnapshot Fec { get; internal set; }

        /// <summary>What SDES (RFC 4568) does for the stream, or null if it doesn't touch it.</summary>
        public SdpCryptoDecision Crypto { get; internal set; }

        /// <summary>
        /// The stream's RTCP session is closed: the m-line is declined or inactive (RFC 3264 section 8.2).
        /// </summary>
        public bool ClosesRtcp { get; internal set; }

        /// <summary>The RTP end point to send to, or null to keep the stream's (as with ICE).</summary>
        public string Destination { get; internal set; }

        /// <summary>The RTCP end point to send to, or null to keep the stream's.</summary>
        public string ControlDestination { get; internal set; }

        /// <summary>
        /// Both descriptions have a=rtcp-mux for the stream, or will once an offer is answered: RTCP goes to the RTP
        /// end point (RFC 5761 section 5.1.1).
        /// </summary>
        public bool IsRtcpMuxAgreed { get; internal set; }
    }

    /// <summary>
    /// Best-effort SDES's choice for a stream.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public enum SdpCryptoOutcome
    {
        /// <summary>Best-effort SDES isn't in use, or the line is declined: the stream keeps what it had.</summary>
        Unchanged,

        /// <summary>Best-effort SDES settled on plain RTP: the stream drops any keys it had.</summary>
        PlainRtp,

        /// <summary>Best-effort SDES settled on SRTP.</summary>
        Srtp,
    }

    /// <summary>
    /// What SDES (RFC 4568) does for a stream, in an <see cref="SdpMediaDecision"/>. It never holds keys.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class SdpCryptoDecision
    {
        /// <summary>Best-effort SDES's choice; <see cref="SdpCryptoOutcome.Unchanged"/> with mandatory SDES.</summary>
        public SdpCryptoOutcome Outcome { get; internal set; }

        /// <summary>Best-effort SDES on SRTP: whether the m-line is RTP/SAVP.</summary>
        public bool UsesSecureProfile { get; internal set; }

        /// <summary>
        /// The remote party's crypto lines are taken. False when they're unchanged from a completed exchange.
        /// </summary>
        public bool TakesRemoteKeys { get; internal set; }

        /// <summary>
        /// Whether the stream's keys are complete afterwards, or null if SDES doesn't touch the stream. An
        /// offer's are completed by our answer.
        /// </summary>
        public bool? KeysComplete { get; internal set; }

        /// <summary>For an answer: the crypto suite the two sides chose, such as "AES_CM_128_HMAC_SHA1_80".</summary>
        public string CryptoSuite { get; internal set; }
    }

    /// <summary>
    /// A stream of ours a remote answer left out, in an <see cref="SdpDescriptionRecord"/>.
    /// </summary>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class SdpOmittedStream
    {
        /// <summary>Audio, video or text.</summary>
        public SDPMediaTypesEnum Kind { get; internal set; }

        /// <summary>The stream's index among the session's streams of its kind.</summary>
        public int StreamIndex { get; internal set; }
    }
}
