//-----------------------------------------------------------------------------
// Filename: SdpDescriptionRecorder.cs
//
// Description: Raises a session's OnDescriptionSet: builds the record of each
// description while it's being set, and maps the negotiator's decisions into it.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Threading;

namespace SIPSorcery.Net
{
#pragma warning disable SIPSORCERY002

    /// <summary>
    /// A session's <see cref="RTPSession.OnDescriptionSet"/>: each public and internal way of setting a
    /// description goes through <see cref="Record"/> once, and what it calls to do the work doesn't. The
    /// record is built only when the event has a handler.
    /// </summary>
    /// <remarks>
    /// Descriptions are set on a session one at a time, as they are now. A description set by a handler of an
    /// event raised while another is set (an answer created and set when a remote offer is, say) has its own
    /// record, and puts the other's back when it's done.
    /// </remarks>
    internal sealed class SdpDescriptionRecorder
    {
        /// <summary>How many descriptions have been set on the session.</summary>
        private long _sequence;

        /// <summary>The record of the description being set, while one is and the event has a handler.</summary>
        private SdpDescriptionRecording _current;

        /// <summary>The session's <see cref="RTPSession.OnDescriptionSet"/>.</summary>
        public event Action<SdpDescriptionRecord> DescriptionSet;

        /// <summary>
        /// Sets a description and raises <see cref="DescriptionSet"/> for it, as the last thing the call does. An
        /// exception from a handler goes to the caller, with the description set. Nothing is raised for a call
        /// that throws.
        /// </summary>
        /// <param name="session">The session it's set on, for its snapshots.</param>
        /// <param name="isLocal">Ours, or the remote party's.</param>
        /// <param name="type">The description's type.</param>
        /// <param name="getSdp">The SDP as the call was given it, or null for a rollback. Only called when the
        /// record is built.</param>
        /// <param name="set">Sets it.</param>
        public SetDescriptionResultEnum Record(RTPSession session, bool isLocal, RTCSdpType type, Func<string> getSdp,
            Func<SetDescriptionResultEnum> set)
        {
            long sequence = Interlocked.Increment(ref _sequence);

            if (DescriptionSet == null)
            {
                return set();
            }

            var recording = new SdpDescriptionRecording(sequence, DateTime.UtcNow, isLocal, type, getSdp?.Invoke(), session.GetMediaSnapshot());
            var outer = _current;
            _current = recording;

            SetDescriptionResultEnum result;

            try
            {
                result = set();
            }
            finally
            {
                _current = outer;
            }

            // Not caught: a handler's exception goes to the application, from the call that set the description.
            DescriptionSet?.Invoke(recording.Finish(result, session.GetMediaSnapshot()));

            return result;
        }

        /// <summary>The SDP of the description being set, where the call worked it out.</summary>
        public void SetSdp(string sdp) => _current?.SetSdp(sdp);

        /// <summary>
        /// The text of a remote description a call was given parsed, for its record: what was received, as the
        /// parsed SDP has only what we keep of it. An SDP changed since it was parsed, or never parsed, is written
        /// out as it is, since that's what is set.
        /// </summary>
        public static string GetReceivedText(SDP sdp)
        {
            var given = sdp?.ToString();
            var received = sdp?.RawString();

            return received == given || SDP.ParseSDPDescription(received)?.ToString() == given ? received : given;
        }

        /// <summary>What the negotiator decided for the remote description being set.</summary>
        public void SetNegotiation(SdpNegotiationResult negotiation) => _current?.SetNegotiation(negotiation);

        /// <summary>Why the description being set fails, where there's more to say than the result.</summary>
        public void SetFailureReason(string reason) => _current?.SetFailureReason(reason);
    }

    /// <summary>
    /// The record of one description being set: started when the call begins, given the negotiation and any
    /// failure reason as the call goes, and finished when it ends. Every value is copied as it's given, so
    /// nothing the session changes afterwards reaches it.
    /// </summary>
    internal sealed class SdpDescriptionRecording
    {
        private readonly SdpDescriptionRecord _record;
        private string _failureReason;

        public SdpDescriptionRecording(long sequence, DateTime at, bool isLocal, RTCSdpType type, string sdp, MediaSessionSnapshot before)
        {
            _record = new SdpDescriptionRecord
            {
                Sequence = sequence,
                At = at,
                IsLocal = isLocal,
                Type = type,
                Sdp = sdp,
                Media = Array.Empty<SdpMediaDecision>(),
                Omitted = Array.Empty<SdpOmittedStream>(),
                Before = before,
            };
        }

        public void SetSdp(string sdp) => _record.Sdp = sdp;

        public void SetFailureReason(string reason) => _failureReason = reason;

        /// <summary>What the negotiator decided for a remote description, copied before any of it's applied.</summary>
        public void SetNegotiation(SdpNegotiationResult negotiation)
        {
            _record.Media = negotiation.Media.Select(BuildDecision).ToArray();
            _record.Omitted = negotiation.Omitted
                .Select(x => new SdpOmittedStream { Kind = x.Kind, StreamIndex = x.Index })
                .ToArray();
        }

        /// <summary>
        /// The record, with the result the call returned and the streams as it left them. A failure changes
        /// nothing, so its record has no decisions.
        /// </summary>
        public SdpDescriptionRecord Finish(SetDescriptionResultEnum result, MediaSessionSnapshot after)
        {
            _record.Result = result;
            _record.After = after;

            if (result != SetDescriptionResultEnum.OK)
            {
                _record.FailureReason = _failureReason;
                _record.Media = Array.Empty<SdpMediaDecision>();
                _record.Omitted = Array.Empty<SdpOmittedStream>();
            }

            return _record;
        }

        /// <summary>
        /// The public copy of what the negotiator decided for an m-line. Every property of
        /// <see cref="SdpMediaNegotiation"/> is either copied here or named in the unit test that checks
        /// none is left out, with why it isn't.
        /// </summary>
        internal static SdpMediaDecision BuildDecision(SdpMediaNegotiation media)
        {
            var remoteFormats = media.RemoteFormats?.ToArray();

            return new SdpMediaDecision
            {
                MLineIndex = media.RemoteIndex,
                Kind = media.Kind,
                StreamIndex = media.StreamIndex,
                Mid = media.MediaID,
                Outcome = media.Declined ? SdpMediaOutcome.Declined
                    : media.Rejected ? SdpMediaOutcome.Rejected
                    : SdpMediaOutcome.Accepted,
                RejectReason = media.Rejected && !media.Declined ? media.RejectReason : null,
                IsNewStream = media.Stream == null,
                CreatesPlaceholderTrack = media.CreatesLocalTrack,
                LocalStatus = media.LocalStatus,
                RemoteStatus = media.RemoteStatus,
                LocalStatusBeforeAnswer = media.LocalStatusBeforeAnswer,
                LocalFormats = MediaSessionSnapshotBuilder.BuildFormats(media.LocalFormats, remoteFormats),
                RemotePayloadTypes = remoteFormats?.Select(x => x.ID).ToArray() ?? Array.Empty<int>(),
                TelephoneEventPayloadType = media.NegotiatedRtpEventPayloadID,
                OfferedTelephoneEventPayloadType = media.OfferedRtpEventPayloadID,
                Fec = media.Fec == null ? null : new FecSnapshot
                {
                    RedPayloadType = media.Fec.RedPayloadType,
                    UlpfecPayloadType = media.Fec.UlpfecPayloadType,
                    MediaPayloadType = media.Fec.MediaPayloadType,
                },
                Crypto = BuildCrypto(media.Crypto),
                ClosesRtcp = media.CloseRtcp,
                Destination = media.DestinationEndPoint?.ToString(),
                ControlDestination = media.ControlDestinationEndPoint?.ToString(),
                IsRtcpMuxAgreed = media.IsRtcpMuxAgreed,
            };
        }

        /// <summary>
        /// The public copy of SDES's choice, or null if it doesn't touch the stream. The crypto lines and
        /// SRTP contexts aren't copied: they hold the keys.
        /// </summary>
        internal static SdpCryptoDecision BuildCrypto(SdpCryptoChoice crypto)
        {
            if (crypto == null ||
                (crypto.Mode == SdpCryptoMode.Unchanged && !crypto.UsesSecureProfile && !crypto.TakesRemoteKeys && crypto.NegotiationComplete == null))
            {
                return null;
            }

            return new SdpCryptoDecision
            {
                Outcome = crypto.Mode switch
                {
                    SdpCryptoMode.PlainRtp => SdpCryptoOutcome.PlainRtp,
                    SdpCryptoMode.Srtp => SdpCryptoOutcome.Srtp,
                    _ => SdpCryptoOutcome.Unchanged,
                },
                UsesSecureProfile = crypto.UsesSecureProfile,
                TakesRemoteKeys = crypto.TakesRemoteKeys,
                KeysComplete = crypto.NegotiationComplete,
                CryptoSuite = (crypto.Local ?? crypto.Remote)?.CryptoSuite.ToString(),
            };
        }
    }

#pragma warning restore SIPSORCERY002
}
