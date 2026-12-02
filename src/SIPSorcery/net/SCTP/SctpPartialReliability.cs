//-----------------------------------------------------------------------------
// Filename: SctpPartialReliability.cs
//
// Description: The partial reliability policies a user message can be sent with.
//
// Remarks:
// Timed reliability is defined in section 4.1 of RFC3758:
// https://datatracker.ietf.org/doc/html/rfc3758#section-4.1
// Limited retransmissions is defined in section 3.1 of RFC7496:
// https://datatracker.ietf.org/doc/html/rfc7496#section-3.1
//
// Author(s):
// George Hazboun (georgehazboun925@gmail.com)
//
// History:
// 30 Nov 2026  George Hazboun  Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;

namespace SIPSorcery.Net
{
    /// <summary>
    /// The reliability policy for an SCTP user message. A closed set: a message is either fully
    /// reliable, limited to a number of retransmissions, or limited to a lifetime.
    /// </summary>
    /// <remarks>
    /// Partial reliability only takes effect when the peer supports the FORWARD TSN chunk. Without
    /// it a message with a TSN assigned is always delivered reliably, although a timed message
    /// that expires before its first transmission is still dropped (RFC3758 4.1 TR3).
    /// </remarks>
    public abstract class SctpPartialReliability
    {
        /// <summary>
        /// Messages are retransmitted until acknowledged.
        /// </summary>
        public static SctpPartialReliability Reliable { get; } = new FullyReliable();

        private SctpPartialReliability()
        { }

        /// <summary>
        /// Messages are retransmitted until acknowledged.
        /// </summary>
        public sealed class FullyReliable : SctpPartialReliability
        {
            internal FullyReliable()
            { }
        }

        /// <summary>
        /// A message is abandoned if any of its DATA chunks would be retransmitted more than
        /// <see cref="MaxRetransmissions"/> times (RFC7496 3.1). Zero means each chunk is sent once.
        /// </summary>
        public sealed class LimitedRetransmissions : SctpPartialReliability
        {
            public uint MaxRetransmissions { get; }

            public LimitedRetransmissions(uint maxRetransmissions)
            {
                MaxRetransmissions = maxRetransmissions;
            }
        }

        /// <summary>
        /// A message is abandoned once <see cref="LifetimeMilliseconds"/> have passed since it was
        /// handed to SCTP (RFC3758 4.1).
        /// </summary>
        public sealed class Timed : SctpPartialReliability
        {
            public uint LifetimeMilliseconds { get; }

            public Timed(uint lifetimeMilliseconds)
            {
                LifetimeMilliseconds = lifetimeMilliseconds;
            }
        }
    }

    /// <summary>
    /// A user message waiting to be, or being, sent. Shared by all the DATA chunks the message
    /// is fragmented into so the sender can abandon them together (RFC3758 3.5 A3).
    /// </summary>
    internal sealed class SctpOutboundMessage
    {
        public ushort StreamID { get; }

        public uint PPID { get; }

        public bool Unordered { get; }

        public SctpPartialReliability Reliability { get; }

        /// <summary>
        /// When the message was handed to SCTP, the start of a timed message's lifetime.
        /// </summary>
        public DateTime CreatedAt { get; }

        public SctpOutboundMessage(ushort streamID, uint ppid, bool unordered, SctpPartialReliability reliability, DateTime createdAt)
        {
            StreamID = streamID;
            PPID = ppid;
            Unordered = unordered;
            Reliability = reliability ?? throw new ArgumentNullException(nameof(reliability));
            CreatedAt = createdAt;
        }
    }

    /// <summary>
    /// The decisions the partial reliability policies make about a message.
    /// </summary>
    internal static class SctpPartialReliabilityRules
    {
        /// <summary>
        /// Whether a timed message's lifetime has expired. Never true for other policies.
        /// </summary>
        public static bool IsLifetimeExpired(SctpOutboundMessage message, DateTime now)
        {
            switch (message.Reliability)
            {
                case SctpPartialReliability.Timed timed:
                    return (now - message.CreatedAt).TotalMilliseconds > timed.LifetimeMilliseconds;
                case SctpPartialReliability.LimitedRetransmissions _:
                case SctpPartialReliability.FullyReliable _:
                    return false;
                default:
                    throw new InvalidOperationException($"Unhandled SCTP partial reliability policy {message.Reliability.GetType().Name}.");
            }
        }

        /// <summary>
        /// Whether a chunk of the message that has already been transmitted
        /// <paramref name="sendCount"/> times must be abandoned instead of retransmitted.
        /// </summary>
        public static bool MustAbandonInsteadOfRetransmit(SctpOutboundMessage message, int sendCount, DateTime now)
        {
            switch (message.Reliability)
            {
                case SctpPartialReliability.LimitedRetransmissions limited:
                    // sendCount transmissions so far means the next one is retransmission number sendCount.
                    return (uint)sendCount > limited.MaxRetransmissions;
                case SctpPartialReliability.Timed _:
                    return IsLifetimeExpired(message, now);
                case SctpPartialReliability.FullyReliable _:
                    return false;
                default:
                    throw new InvalidOperationException($"Unhandled SCTP partial reliability policy {message.Reliability.GetType().Name}.");
            }
        }
    }

    /// <summary>
    /// One fragment of a user message queued for sending. The TSN and stream sequence number are
    /// assigned only when it is first transmitted, so an expired message never consumes either
    /// (RFC3758 4.1 TR3).
    /// </summary>
    internal sealed class SctpPendingFragment
    {
        public SctpOutboundMessage Message { get; }

        public byte[] Payload { get; }

        public bool Begining { get; }

        public bool Ending { get; }

        public SctpPendingFragment(SctpOutboundMessage message, byte[] payload, bool begining, bool ending)
        {
            Message = message;
            Payload = payload;
            Begining = begining;
            Ending = ending;
        }
    }
}
