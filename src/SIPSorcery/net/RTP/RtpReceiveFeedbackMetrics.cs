//-----------------------------------------------------------------------------
// Filename: RtpReceiveFeedbackMetrics.cs
//
// Description: Counters for the loss a stream's receiver saw, and the generic
// NACKs (RFC 4585) and key frame requests it sent because of it.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Threading;

namespace SIPSorcery.Net;

/// <summary>
/// Counters for the packets missing from the media a stream received, and the generic NACKs (RFC 4585) and key
/// frame requests (PLI, RFC 4585, or FIR, RFC 5104) it sent the sender because of them.
/// </summary>
public class RtpReceiveFeedbackMetrics
{
    private long _nacksSent;
    private long _retransmissionsRequested;
    private long _packetsRecovered;
    private long _packetsGivenUp;
    private long _framesLost;
    private long _keyFrameRequestsSent;

    /// <summary>
    /// Generic NACK messages sent.
    /// </summary>
    public long NacksSent => Interlocked.Read(ref _nacksSent);

    /// <summary>
    /// Sequence numbers those NACKs asked for, counting each time one was asked for.
    /// </summary>
    public long RetransmissionsRequested => Interlocked.Read(ref _retransmissionsRequested);

    /// <summary>
    /// Packets asked for that then arrived.
    /// </summary>
    public long PacketsRecovered => Interlocked.Read(ref _packetsRecovered);

    /// <summary>
    /// Missing packets given up: asked for as many times as they're worth, or missing too long.
    /// </summary>
    public long PacketsGivenUp => Interlocked.Read(ref _packetsGivenUp);

    /// <summary>
    /// Video frames dropped because packets were missing and weren't repaired in time, or delivered with media
    /// missing before them.
    /// </summary>
    public long FramesLost => Interlocked.Read(ref _framesLost);

    /// <summary>
    /// Picture Loss Indications and Full Intra Requests sent.
    /// </summary>
    public long KeyFrameRequestsSent => Interlocked.Read(ref _keyFrameRequestsSent);

    internal void RecordNack(int retransmissionsRequested)
    {
        Interlocked.Increment(ref _nacksSent);
        Interlocked.Add(ref _retransmissionsRequested, retransmissionsRequested);
    }

    internal void RecordRecovered() => Interlocked.Increment(ref _packetsRecovered);

    internal void RecordGivenUp(int packets) => Interlocked.Add(ref _packetsGivenUp, packets);

    internal void RecordFramesLost(int frames) => Interlocked.Add(ref _framesLost, frames);

    internal void RecordKeyFrameRequest() => Interlocked.Increment(ref _keyFrameRequestsSent);

    public override string ToString() =>
        $"NacksSent: {NacksSent}, Requested: {RetransmissionsRequested}, Recovered: {PacketsRecovered}, " +
        $"GivenUp: {PacketsGivenUp}, FramesLost: {FramesLost}, KeyFrameRequestsSent: {KeyFrameRequestsSent}";
}
