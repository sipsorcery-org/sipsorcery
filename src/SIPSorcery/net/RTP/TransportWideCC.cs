//-----------------------------------------------------------------------------
// Filename: TransportWideCC.cs
//
// Description: The transport-wide congestion control state of one transport
// (draft-holmer-rmcat-transport-wide-cc-extensions-01): one sequence number
// counter for every RTP packet sent on it, and the arrivals of the packets
// received on it, for the feedback.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Threading;

namespace SIPSorcery.Net;

/// <summary>
/// The transport-wide congestion control state of one transport: an RTP channel, with every stream bundled on it.
/// The transport-wide sequence number counts the packets sent on the transport, whichever stream they're from
/// (draft-holmer-rmcat-transport-wide-cc-extensions-01 section 2), and the feedback reports every packet received
/// on it with one.
/// </summary>
internal sealed class TransportWideCC
{
    /// <summary>
    /// The clock packet arrivals are timed by. Unlike the system clock it never jumps.
    /// </summary>
    private static readonly Stopwatch ArrivalClock = Stopwatch.StartNew();

    private int _lastSequenceNumber = -1;

    /// <summary>
    /// The arrivals of the packets received on the transport, and the feedback that reports them.
    /// </summary>
    internal TransportWideCCFeedbackBuilder Feedback { get; } = new TransportWideCCFeedbackBuilder();

    /// <summary>
    /// The current time on the clock arrivals are timed by.
    /// </summary>
    internal static TimeSpan Now => ArrivalClock.Elapsed;

    /// <summary>
    /// Takes the transport-wide sequence number for the next packet sent on the transport.
    /// </summary>
    internal ushort NextSequenceNumber() => unchecked((ushort)Interlocked.Increment(ref _lastSequenceNumber));
}
