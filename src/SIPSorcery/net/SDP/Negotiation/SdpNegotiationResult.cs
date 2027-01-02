//-----------------------------------------------------------------------------
// Filename: SdpNegotiationResult.cs
//
// Description: What negotiating a remote SDP against our media streams decided.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Net;
using SIPSorcery.Net.SharpSRTP.SRTP;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Net
{
    /// <summary>
    /// What <see cref="SdpNegotiator"/> decided for a remote description: a failure, or what each of
    /// its audio, video and text m-lines does to the stream it's matched to.
    /// </summary>
    internal sealed class SdpNegotiationResult
    {
        public SetDescriptionResultEnum Result { get; set; } = SetDescriptionResultEnum.OK;

        /// <summary>Why the description failed, for the log.</summary>
        public string FailureReason { get; set; }

        /// <summary>The audio, video and text m-lines, in the order the description has them.</summary>
        public List<SdpMediaNegotiation> Media { get; } = new List<SdpMediaNegotiation>();

        /// <summary>
        /// Our streams a remote answer left out, taken as declined (a SIP tolerance: some answer an
        /// audio and text offer with audio alone).
        /// </summary>
        public List<SdpStreamSnapshot> Omitted { get; } = new List<SdpStreamSnapshot>();

        /// <summary>The snapshot's video FEC payload types, with the bindings this description agreed recorded.</summary>
        public RtpFecPayloadTypes Fec { get; set; }

        public bool Succeeded => Result == SetDescriptionResultEnum.OK;

        public static SdpNegotiationResult Failed(SetDescriptionResultEnum result, string reason)
            => new SdpNegotiationResult { Result = result, FailureReason = reason };
    }

    /// <summary>
    /// What a remote audio, video or text m-line does to the stream it's matched to.
    /// </summary>
    internal sealed class SdpMediaNegotiation
    {
        /// <summary>The m-line's position in the remote description, counting every m-line.</summary>
        public int RemoteIndex { get; set; }

        public SDPMediaTypesEnum Kind { get; set; }

        /// <summary>The stream's index among the session's streams of its kind.</summary>
        public int StreamIndex { get; set; }

        /// <summary>The stream it's matched to, or null if a new stream is needed for it.</summary>
        public SdpStreamSnapshot Stream { get; set; }

        /// <summary>The remote party declined the stream with port 0 (RFC 3264 section 6).</summary>
        public bool Declined { get; set; }

        /// <summary>
        /// A remote offer's m-line we can't take (no format in common, or crypto we can't agree), which our
        /// answer rejects with port 0 (RFC 3264 section 6, RFC 9429 section 5.3.1). The stream is left as a
        /// declined one is.
        /// </summary>
        public bool Rejected { get; set; }

        /// <summary>Why <see cref="Rejected"/>: the result the m-line would have failed the description with.</summary>
        public SetDescriptionResultEnum RejectReason { get; set; }

        /// <summary>
        /// The stream has no local track: an inactive one is made for it, with the remote party's formats.
        /// </summary>
        public bool CreatesLocalTrack { get; set; }

        public string MediaID { get; set; }

        /// <summary>The remote track's direction.</summary>
        public MediaStreamStatusEnum RemoteStatus { get; set; }

        /// <summary>The local track's direction.</summary>
        public MediaStreamStatusEnum LocalStatus { get; set; }

        /// <summary>The direction the local track had before an answer narrowed it, if one did.</summary>
        public MediaStreamStatusEnum? LocalStatusBeforeAnswer { get; set; }

        /// <summary>
        /// The remote track's formats: the ones agreed, in the offerer's order, as the remote party wrote
        /// them (its fmtp says what it wants to receive), or the m-line's own on a declined line.
        /// </summary>
        public List<SDPAudioVideoMediaFormat> RemoteFormats { get; set; }

        /// <summary>
        /// The local track's formats: the ones agreed, with the remote party's payload types and our own
        /// fmtp where that's each side's own declaration (<see cref="SdpNegotiator.IsFmtpEachSidesOwn"/>) or,
        /// for H.264, H.265 and VP9, ours with the offer's configuration (<see cref="SdpFmtpConfiguration"/>),
        /// and an audio stream's telephone-event kept or dropped by the rules in
        /// <see cref="RTPSession.SetRemoteDescription(SdpType, SDP)"/>. For a stream with no local track,
        /// the formats of the inactive one made for it.
        /// </summary>
        public List<SDPAudioVideoMediaFormat> LocalFormats { get; set; }

        /// <summary>The payload ID to send and recognise RTP events on, zero for none, or null if unchanged.</summary>
        public int? NegotiatedRtpEventPayloadID { get; set; }

        /// <summary>The payload ID we offered RTP events on, if they're also accepted on it, or null if unchanged.</summary>
        public int? OfferedRtpEventPayloadID { get; set; }

        /// <summary>The RTP end point to send to, or null to keep the stream's.</summary>
        public IPEndPoint DestinationEndPoint { get; set; }

        /// <summary>The RTCP end point to send to, or null to keep the stream's.</summary>
        public IPEndPoint ControlDestinationEndPoint { get; set; }

        /// <summary>
        /// rtcp-mux is agreed (RFC 5761 section 5.1.1): the remote offer has it and our answer will, or our offer had it
        /// and the remote answer does.
        /// </summary>
        public bool IsRtcpMuxAgreed { get; set; }

        /// <summary>Video: the RED, ULPFEC and media payload types to protect with, or null for no FEC.</summary>
        public SdpFecChoice Fec { get; set; }

        /// <summary>What SDES does for the stream.</summary>
        public SdpCryptoChoice Crypto { get; set; } = new SdpCryptoChoice();

        /// <summary>The stream's RTCP session is closed: it's declined or inactive (RFC 3264 section 8.2).</summary>
        public bool CloseRtcp { get; set; }

        /// <summary>
        /// For a remote offer's accepted m-line: what it agreed before the stream's codec preferences, for an
        /// answer created after the application changes them. Null for a remote answer.
        /// </summary>
        public SdpOfferAgreement OfferAgreement { get; set; }
    }

    /// <summary>
    /// What a remote offer's m-line agreed before the stream's codec preferences chose from it, and what the
    /// choice needs. An answer created with other preferences chooses again from these
    /// (<see cref="SdpNegotiator.ChooseAnswerFormats"/>; W3C WebRTC section 4.4.2: createAnswer uses the codec
    /// preferences the transceiver has then; RFC 9429 section 5.3.1).
    /// </summary>
    internal sealed class SdpOfferAgreement
    {
        /// <summary>The offer m-line's formats.</summary>
        public List<SDPAudioVideoMediaFormat> OfferedFormats { get; set; }

        /// <summary>The formats agreed, as the remote party wrote them, in the offer's order.</summary>
        public List<SDPAudioVideoMediaFormat> Agreed { get; set; }

        /// <summary>Our formats the offer was negotiated against, for our own fmtp.</summary>
        public List<SDPAudioVideoMediaFormat> OurFormats { get; set; }

        /// <summary>The local track as it was, or null if the stream had none and one was made for it.</summary>
        public SdpTrackSnapshot LocalTrack { get; set; }

        /// <summary>For a stream that had no local track: the formats of the one made for it.</summary>
        public List<SDPAudioVideoMediaFormat> MadeTrackFormats { get; set; }

        /// <summary>The codec preferences the offer was negotiated with, or null.</summary>
        public List<SDPAudioVideoMediaFormat> CodecPreferences { get; set; }
    }

    /// <summary>
    /// The payload types a video stream's ULPFEC protection uses (RFC 5109).
    /// </summary>
    internal sealed class SdpFecChoice
    {
        public int RedPayloadType { get; set; }

        public int UlpfecPayloadType { get; set; }

        public int MediaPayloadType { get; set; }

        public override string ToString() => $"RED {RedPayloadType}, ULPFEC {UlpfecPayloadType}, media {MediaPayloadType}";
    }

    internal enum SdpCryptoMode
    {
        /// <summary>Best-effort SDES isn't in use, or the line is declined: what the stream had.</summary>
        Unchanged,

        /// <summary>Best-effort SDES settled on plain RTP: the stream drops any keys it had.</summary>
        PlainRtp,

        /// <summary>Best-effort SDES settled on SRTP.</summary>
        Srtp,
    }

    /// <summary>
    /// What SDES (RFC 4568) does for a stream.
    /// </summary>
    internal sealed class SdpCryptoChoice
    {
        public SdpCryptoMode Mode { get; set; }

        /// <summary>Best-effort SDES on SRTP: whether the m-line is RTP/SAVP.</summary>
        public bool UsesSecureProfile { get; set; }

        /// <summary>The remote party's crypto lines are taken. False when they're unchanged from a completed exchange.</summary>
        public bool TakesRemoteKeys { get; set; }

        /// <summary>
        /// Whether the stream's keys are complete afterwards, or null if SDES doesn't touch the stream.
        /// An offer's are completed by our answer.
        /// </summary>
        public bool? NegotiationComplete { get; set; }

        /// <summary>For an answer: our crypto line the far end chose.</summary>
        public SDPSecurityDescription Local { get; set; }

        /// <summary>For an answer: the far end's crypto line.</summary>
        public SDPSecurityDescription Remote { get; set; }

        /// <summary>For an answer: the SRTP contexts for <see cref="Local"/> and <see cref="Remote"/>.</summary>
        public SrtpSessionContext Context { get; set; }
    }
}
