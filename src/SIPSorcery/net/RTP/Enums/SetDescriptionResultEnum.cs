//-----------------------------------------------------------------------------
// Filename: SetDescriptionResultEnum.cs
//
// Description: Enum for the results of the SDP negotiation.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 30 May 2025  Aaron Clauson   Refactored from RTPSession.
//
// License: 
// BSD 3-Clause "New" or "Revised" License and the additional
// BDS BY-NC-SA restriction, see included LICENSE.md file.
//-----------------------------------------------------------------------------

namespace SIPSorcery.Net;

public enum SetDescriptionResultEnum
{
    /// <summary>
    /// At least one media stream with a compatible format was available.
    /// </summary>
    OK,

    /// <summary>
    /// Both parties had audio but no compatible format was available.
    /// </summary>
    AudioIncompatible,

    /// <summary>
    /// Both parties had video but no compatible format was available.
    /// </summary>
    VideoIncompatible,

    /// <summary>
    /// Both parties had text but no compatible format was available.
    /// </summary>
    TextIncompatible,

    /// <summary>
    /// No media tracks are available on the local session.
    /// </summary>
    NoLocalMedia,

    /// <summary>
    /// The remote description did not contain any media announcements.
    /// </summary>
    NoRemoteMedia,

    /// <summary>
    /// Indicates there was no media type match. For example only have audio locally
    /// but video remote or vice-versa.
    /// </summary>
    NoMatchingMediaType,

    /// <summary>
    /// An unknown error.
    /// </summary>
    Error,

    /// <summary>
    /// A required DTLS fingerprint was missing from the session description.
    /// </summary>
    DtlsFingerprintMissing,

    /// <summary>
    /// The DTLS fingerprint was present but the format was not recognised.
    /// </summary>
    DtlsFingerprintInvalid,

    /// <summary>
    /// The DTLS fingerprint was provided with an unsupported digest. It won't
    /// be possible to check that the certificate supplied during the DTLS handshake
    /// matched the fingerprint.
    /// </summary>
    DtlsFingerprintDigestNotSupported,

    /// <summary>
    /// An unsupported data channel transport was requested (at the time of writing only
    /// SCTP over DTLS is supported, no TCP option).
    /// </summary>
    DataChannelTransportNotSupported,

    /// <summary>
    /// An SDP offer was received when the local agent had already entered have local offer state. No longer
    /// returned: a remote offer while ours is outstanding rolls ours back first (W3C WebRTC section 4.4.2),
    /// and one in a state where that can't be done is <see cref="WrongSignalingState"/>.
    /// </summary>
    WrongSdpTypeOfferAfterOffer,

    /// <summary>
    /// Crypto attributes invalid or not compatible.
    /// </summary>
    CryptoNegotiationFailed,

    /// <summary>
    /// The DTLS fingerprint in the session description did not match the certificate from the
    /// completed DTLS handshake. Using the new certificate would require a new DTLS handshake,
    /// which is not supported, so the session description was rejected.
    /// </summary>
    DtlsFingerprintChanged,

    /// <summary>
    /// The session description contained media announcements with different DTLS fingerprints.
    /// A single DTLS association is used for the whole session so the certificate requested by
    /// each announcement has to be the same one.
    /// </summary>
    DtlsFingerprintConflict,

    /// <summary>
    /// Part of the session description couldn't be read: an m= line that isn't one, or an RTP payload type
    /// that isn't a number from 0 to 127. The description is rejected as a whole (RFC 9429 section 5.8)
    /// rather than used without the part that couldn't be read.
    /// </summary>
    MalformedDescription,

    /// <summary>
    /// A WebRTC answer that doesn't match our offer: a different number of m= lines, a media type or protocol
    /// that differs from the offer's m= line, or RTCP feedback the offer didn't have (RFC 9429 sections 5.8.3
    /// and 5.11).
    /// </summary>
    AnswerDoesNotMatchOffer,

    /// <summary>
    /// A WebRTC description of a type the signalling state doesn't allow, such as an answer with no offer
    /// outstanding, or any description once the peer connection is closed (RFC 9429 section 5.6; an
    /// InvalidStateError in the W3C WebRTC API). Nothing is changed.
    /// </summary>
    WrongSignalingState,

    /// <summary>
    /// A local WebRTC description whose SDP isn't the one the peer connection last created: an offer has to be
    /// the last from createOffer, and an answer or provisional answer the last from createAnswer (an
    /// InvalidModificationError in the W3C WebRTC API, section 4.4.2). Nothing is changed.
    /// </summary>
    LocalDescriptionModified,

    /// <summary>
    /// A rollback of a remote WebRTC offer. A remote offer is applied to the session when it's set, and that
    /// can't be undone, so the offer stays: answer it, or close the peer connection. A rollback of our own
    /// offer is supported.
    /// </summary>
    RemoteOfferRollbackNotSupported,
}
