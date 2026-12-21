//-----------------------------------------------------------------------------
// Filename: TransportWideCCFeedbackBuilder.cs
//
// Description: When the RTP packets a transport received with a transport-wide
// sequence number arrived, and the TWCC feedback messages that report them to
// their sender (draft-holmer-rmcat-transport-wide-cc-extensions-01).
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;

namespace SIPSorcery.Net;

/// <summary>
/// Records when each packet with a transport-wide sequence number arrived, and builds the TWCC feedback messages
/// that report them (draft-holmer-rmcat-transport-wide-cc-extensions-01 section 3.1). The sender matches them to
/// the times it sent the packets, and the change in delay tells it whether the path is queueing: a browser's
/// congestion control (Google congestion control) sets its bitrate from them. It has no clock or timer of its own:
/// the caller says when each packet arrived, and asks for the feedback. Thread safe.
/// </summary>
/// <remarks>
/// Each message starts where the one before ended, as libwebrtc's periodic feedback does, so a packet missing
/// then is reported as lost. One that arrives later, while the packets reported after it are still kept, starts
/// the next message again from it, so the sender learns it arrived.
/// </remarks>
internal sealed class TransportWideCCFeedbackBuilder
{
    /// <summary>
    /// How long a packet's arrival is kept once it's been reported, so a late packet can be reported along with
    /// the ones after it, libwebrtc's 500 ms.
    /// </summary>
    internal static readonly TimeSpan History = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The most received packets one message reports. With a two byte delta each, and the status chunks for
    /// <see cref="MAX_STATUSES_PER_FEEDBACK"/> packets, a message stays under 1000 bytes, well inside a datagram.
    /// </summary>
    internal const int MAX_RECEIVED_PER_FEEDBACK = 300;

    /// <summary>
    /// The most packets one message reports, received or not.
    /// </summary>
    internal const int MAX_STATUSES_PER_FEEDBACK = 1000;

    /// <summary>
    /// The most arrivals kept. Only reached when the feedback isn't being sent: the oldest are dropped, reported
    /// or not.
    /// </summary>
    internal const int MAX_ARRIVALS = 8192;

    /// <summary>The receive delta unit, 250 µs, in <see cref="TimeSpan"/> ticks.</summary>
    private const long DeltaTickTicks = TimeSpan.TicksPerMillisecond / 4;

    /// <summary>The reference time unit, 64 ms, in <see cref="TimeSpan"/> ticks.</summary>
    private const long ReferenceTimeTickTicks = 64 * TimeSpan.TicksPerMillisecond;

    private readonly object _lock = new object();

    /// <summary>
    /// The arrival time of each packet, by its unwrapped transport-wide sequence number.
    /// </summary>
    private readonly SortedDictionary<long, TimeSpan> _arrivals = new SortedDictionary<long, TimeSpan>();

    /// <summary>
    /// The highest unwrapped sequence number received, which the next one is unwrapped against.
    /// </summary>
    private long _newest;
    private bool _hasNewest;

    /// <summary>
    /// The first sequence number the next message reports, or null before any packet.
    /// </summary>
    private long? _windowStart;

    private uint _mediaSsrc;
    private byte _feedbackPacketCount;

    /// <summary>
    /// Records a packet's arrival.
    /// </summary>
    /// <param name="sequenceNumber">The packet's transport-wide sequence number.</param>
    /// <param name="ssrc">The packet's SSRC, for the media source field of the feedback.</param>
    /// <param name="arrival">When the packet arrived, on a clock that doesn't jump.</param>
    /// <returns>True if the packet is to be reported, false if it's one too late to report or received
    /// already.</returns>
    public bool Record(ushort sequenceNumber, uint ssrc, TimeSpan arrival)
    {
        lock (_lock)
        {
            long seq = Unwrap(sequenceNumber);

            if (_arrivals.ContainsKey(seq))
            {
                // A packet sent again keeps its first arrival.
                return false;
            }

            if (_windowStart.HasValue && seq < _windowStart.Value)
            {
                // Late: the packets after it have been reported. They're reported again with it if they're still
                // kept; otherwise it's too late for the sender to use.
                if (_arrivals.Count == 0 || seq < _arrivals.Keys.First())
                {
                    return false;
                }

                _windowStart = seq;
            }

            _arrivals.Add(seq, arrival);
            _windowStart ??= seq;
            _mediaSsrc = ssrc;

            Trim(arrival);

            return true;
        }
    }

    /// <summary>
    /// Builds the messages that report the packets recorded since the last ones, and moves on past them.
    /// </summary>
    /// <param name="senderSsrc">The SSRC to send the messages from.</param>
    /// <returns>The messages, none if there are no packets to report.</returns>
    public List<RTCPTWCCFeedback> Build(uint senderSsrc)
    {
        var messages = new List<RTCPTWCCFeedback>();

        lock (_lock)
        {
            if (!_windowStart.HasValue || _windowStart.Value > _newest)
            {
                return messages;
            }

            long next = _windowStart.Value;           // The first sequence number not yet in a message.
            long baseSeq = next;
            var statuses = new List<TWCCPacketStatus>();
            int receivedCount = 0;
            long referenceTicks = 0;                  // The message's reference time, in 64 ms units.
            long running = 0;                         // The arrival time the next delta is from, in TimeSpan ticks.

            void Finish()
            {
                if (receivedCount > 0)
                {
                    messages.Add(new RTCPTWCCFeedback(senderSsrc, _mediaSsrc, unchecked((ushort)baseSeq),
                        (uint)(referenceTicks & 0xFFFFFF), _feedbackPacketCount++, statuses));
                }

                statuses = new List<TWCCPacketStatus>();
                receivedCount = 0;
            }

            foreach (var arrival in _arrivals)
            {
                long seq = arrival.Key;
                if (seq < next)
                {
                    continue;
                }

                while (true)
                {
                    if (statuses.Count == 0)
                    {
                        // A new message. A long run of lost packets at its start isn't worth reporting.
                        baseSeq = seq - next > MAX_STATUSES_PER_FEEDBACK / 2 ? seq : next;
                        referenceTicks = arrival.Value.Ticks / ReferenceTimeTickTicks;
                        running = referenceTicks * ReferenceTimeTickTicks;
                    }

                    long lost = seq - (baseSeq + statuses.Count);
                    long deltaTicks = FloorDiv(arrival.Value.Ticks - running, DeltaTickTicks);

                    bool fits = statuses.Count + lost + 1 <= MAX_STATUSES_PER_FEEDBACK &&
                        receivedCount + 1 <= MAX_RECEIVED_PER_FEEDBACK &&
                        deltaTicks >= short.MinValue && deltaTicks <= short.MaxValue;

                    if (!fits && statuses.Count > 0)
                    {
                        // The rest go in another message, with a reference time of its own.
                        next = baseSeq + statuses.Count;
                        Finish();
                        continue;
                    }

                    for (long i = 0; i < lost; i++)
                    {
                        statuses.Add(new TWCCPacketStatus
                        {
                            SequenceNumber = unchecked((ushort)(baseSeq + statuses.Count)),
                            Status = TWCCPacketStatusType.NotReceived
                        });
                    }

                    statuses.Add(new TWCCPacketStatus
                    {
                        SequenceNumber = unchecked((ushort)seq),
                        Status = deltaTicks >= 0 && deltaTicks <= byte.MaxValue ? TWCCPacketStatusType.ReceivedSmallDelta : TWCCPacketStatusType.ReceivedLargeDelta,
                        Delta = (int)deltaTicks * RTCPTWCCFeedback.DELTA_TICK_MICROSECONDS
                    });
                    receivedCount++;

                    // From the delta as sent, so rounding doesn't add up over the message.
                    running += deltaTicks * DeltaTickTicks;
                    next = seq + 1;
                    break;
                }
            }

            Finish();
            _windowStart = next;
        }

        return messages;
    }

    /// <summary>
    /// Drops the arrivals reported more than <see cref="History"/> ago, and the oldest beyond
    /// <see cref="MAX_ARRIVALS"/>.
    /// </summary>
    private void Trim(TimeSpan now)
    {
        while (_arrivals.Count > 0)
        {
            var oldest = _arrivals.First();
            bool reported = oldest.Key < _windowStart;

            if ((reported && now - oldest.Value > History) || _arrivals.Count > MAX_ARRIVALS)
            {
                _arrivals.Remove(oldest.Key);
                if (!reported)
                {
                    _windowStart = oldest.Key + 1;
                }
            }
            else
            {
                break;
            }
        }
    }

    private long Unwrap(ushort sequenceNumber)
    {
        if (!_hasNewest)
        {
            _hasNewest = true;
            _newest = sequenceNumber;
            return sequenceNumber;
        }

        long seq = _newest + unchecked((short)(ushort)(sequenceNumber - (ushort)_newest));
        if (seq > _newest)
        {
            _newest = seq;
        }

        return seq;
    }

    private static long FloorDiv(long value, long divisor)
    {
        long quotient = value / divisor;
        return (value % divisor != 0 && (value < 0) != (divisor < 0)) ? quotient - 1 : quotient;
    }
}
