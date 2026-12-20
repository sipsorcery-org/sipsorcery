//-----------------------------------------------------------------------------
// Filename: RtpNackRequester.cs
//
// Description: The RTP packets missing from a received stream, and when to ask
// the sender for each again with a generic NACK (RFC 4585).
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
/// The sequence numbers missing from a received RTP stream, and when each is due to be asked for with a generic
/// NACK (RFC 4585 section 6.2.1). It has no clock or timer of its own: the caller says what time it is. Not thread
/// safe.
/// </summary>
internal sealed class RtpNackRequester
{
    /// <summary>
    /// The most packets tracked as missing, libwebrtc's limit. A longer gap isn't worth asking for packet by
    /// packet: a key frame is quicker.
    /// </summary>
    internal const int MAX_MISSING = 1000;

    /// <summary>
    /// How many times a missing packet is asked for before it's given up, libwebrtc's limit.
    /// </summary>
    internal const int MAX_REQUESTS = 10;

    /// <summary>
    /// A packet this far behind the newest is from a sender that started again, not a late one.
    /// </summary>
    internal const int MAX_PACKET_AGE = 10000;

    /// <summary>
    /// How long a missing packet is waited for before it's first asked for, in case it was only reordered on the
    /// way.
    /// </summary>
    internal static readonly TimeSpan ReorderWait = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// The shortest time between two requests for the same packet, however short the round trip.
    /// </summary>
    internal static readonly TimeSpan MinRequestInterval = TimeSpan.FromMilliseconds(20);

    internal enum ReceivedResult
    {
        /// <summary>The newest packet yet, with any packets it skipped now missing.</summary>
        Newest,

        /// <summary>A missing packet that had been asked for.</summary>
        Recovered,

        /// <summary>A missing packet that arrived before it was asked for.</summary>
        Reordered,

        /// <summary>A packet received already, or one given up.</summary>
        Old,

        /// <summary>The stream jumped further than can be asked for, or started again: the tracking started again
        /// from this packet, and the receiver needs a key frame.</summary>
        Discontinuity,
    }

    private sealed class Missing
    {
        internal TimeSpan Since;
        internal TimeSpan? LastRequested;
        internal int Requests;
    }

    private readonly SortedDictionary<long, Missing> _missing = new SortedDictionary<long, Missing>();
    private long? _newest;

    /// <summary>
    /// How many packets are missing.
    /// </summary>
    internal int MissingCount => _missing.Count;

    /// <summary>
    /// Records a packet received from the stream.
    /// </summary>
    internal ReceivedResult PacketReceived(ushort sequenceNumber, TimeSpan now)
    {
        if (!_newest.HasValue)
        {
            _newest = sequenceNumber;
            return ReceivedResult.Newest;
        }

        long newest = _newest.Value;
        long extended = newest + unchecked((short)(sequenceNumber - (ushort)newest));

        if (extended > newest)
        {
            if (extended - newest - 1 > MAX_MISSING)
            {
                Restart(extended);
                return ReceivedResult.Discontinuity;
            }

            for (long missing = newest + 1; missing < extended; missing++)
            {
                _missing[missing] = new Missing { Since = now };
            }
            _newest = extended;

            if (_missing.Count > MAX_MISSING)
            {
                // Lost before it could be asked for: the oldest ones go.
                while (_missing.Count > MAX_MISSING)
                {
                    _missing.Remove(_missing.Keys.First());
                }
                return ReceivedResult.Discontinuity;
            }
            return ReceivedResult.Newest;
        }

        if (newest - extended > MAX_PACKET_AGE)
        {
            Restart(extended);
            return ReceivedResult.Discontinuity;
        }

        if (_missing.TryGetValue(extended, out var entry))
        {
            _missing.Remove(extended);
            return entry.Requests > 0 ? ReceivedResult.Recovered : ReceivedResult.Reordered;
        }

        return ReceivedResult.Old;
    }

    /// <summary>
    /// Takes the packets due to be asked for now and gives up the ones not worth asking for any more.
    /// </summary>
    /// <param name="now">The time.</param>
    /// <param name="requestInterval">How long after asking for a packet to ask again: a round trip, at least
    /// <see cref="MinRequestInterval"/>.</param>
    /// <param name="maxWait">How long a missing packet is worth waiting for. Past this it's given up.</param>
    /// <param name="request">False to give up every packet once it's been missing for <see cref="ReorderWait"/>,
    /// for a stream that only detects loss.</param>
    /// <param name="due">Filled with the sequence numbers to ask for, oldest first.</param>
    /// <returns>How many packets were given up.</returns>
    internal int TakeDue(TimeSpan now, TimeSpan requestInterval, TimeSpan maxWait, bool request, List<ushort> due)
    {
        if (requestInterval < MinRequestInterval)
        {
            requestInterval = MinRequestInterval;
        }

        List<long> givenUp = null;
        foreach (var missing in _missing)
        {
            var entry = missing.Value;
            var waited = now - entry.Since;

            if (waited < ReorderWait)
            {
                // The rest went missing later still.
                break;
            }

            bool isDue = !entry.LastRequested.HasValue || now - entry.LastRequested.Value >= requestInterval;

            if (!request || waited >= maxWait || (isDue && entry.Requests >= MAX_REQUESTS))
            {
                (givenUp ??= new List<long>()).Add(missing.Key);
            }
            else if (isDue)
            {
                entry.LastRequested = now;
                entry.Requests++;
                due.Add(unchecked((ushort)missing.Key));
            }
        }

        if (givenUp != null)
        {
            foreach (long sequence in givenUp)
            {
                _missing.Remove(sequence);
            }
        }

        return givenUp?.Count ?? 0;
    }

    /// <summary>
    /// Forgets the stream, for a new one.
    /// </summary>
    internal void Reset()
    {
        _missing.Clear();
        _newest = null;
    }

    private void Restart(long newest)
    {
        _missing.Clear();
        _newest = newest;
    }
}
