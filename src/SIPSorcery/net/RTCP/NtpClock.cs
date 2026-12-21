//-----------------------------------------------------------------------------
// Filename: NtpClock.cs
//
// Description: The wall clock an RTP session stamps its RTCP sender reports
// from, shared by all the streams of the session (issue #1751).
//
// History:
// 21 Dec 2026  Claude Code - Opus 5.5  Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;

namespace SIPSorcery.Net
{
    /// <summary>
    /// The wall clock an RTP session stamps its RTCP sender reports from. All the streams of a
    /// session share one, so their sender reports, and the RTP timestamps the reports pair with
    /// them, are on the same clock. That is what lets the remote party synchronise the streams
    /// against each other (RFC 3550 section 6.4.1).
    /// </summary>
    /// <remarks>
    /// The clock reads the system time once, when it is created, and counts on from there with
    /// <see cref="Stopwatch"/>. Reading the system time for every timestamp instead would let a
    /// correction of the system clock step every stream's sender reports at once, moving the
    /// remote party's mapping from RTP timestamps to wall clock time and its round trip
    /// measurements, and it would only have the 15.6 ms resolution the system time has on
    /// .NET Framework. The cost is that over a long session the clock can drift from the system
    /// time by the difference in the two clocks' rates, typically a few parts per million. What
    /// the remote party needs from these timestamps is that they are consistent with each other.
    /// </remarks>
    internal sealed class NtpClock
    {
        private const double NTP_FRACTIONS_PER_SECOND = 4294967296.0;

        private readonly Func<long> _getTimestamp;
        private readonly double _frequency;
        private readonly long _startTimestamp;
        private readonly ulong _startNtp;

        /// <summary>
        /// Creates a clock that starts at the current system time.
        /// </summary>
        public NtpClock()
            : this(Stopwatch.GetTimestamp, Stopwatch.Frequency, DateTime.UtcNow)
        { }

        /// <summary>
        /// Creates a clock on a time source of its own, which lets tests move time on.
        /// </summary>
        /// <param name="getTimestamp">Reads the time source, which must never go backwards.</param>
        /// <param name="frequency">The time source's ticks per second.</param>
        /// <param name="startUtc">The wall clock time the clock starts at.</param>
        internal NtpClock(Func<long> getTimestamp, long frequency, DateTime startUtc)
        {
            _getTimestamp = getTimestamp ?? throw new ArgumentNullException(nameof(getTimestamp));
            _frequency = frequency > 0 ? frequency : throw new ArgumentOutOfRangeException(nameof(frequency));
            _startTimestamp = getTimestamp();
            _startNtp = RTCPSession.DateTimeToNtpTimestamp(DateTime.SpecifyKind(startUtc, DateTimeKind.Utc));
        }

        /// <summary>
        /// The number of seconds since the clock was created. Never goes backwards.
        /// </summary>
        public double ElapsedSeconds => Math.Max(0, (_getTimestamp() - _startTimestamp) / _frequency);

        /// <summary>
        /// The current time as a 64 bit NTP timestamp. The NTP era rolls over in 2036, and the
        /// unchecked addition rolls over with it.
        /// </summary>
        public ulong NowNtp => unchecked(_startNtp + (ulong)(ElapsedSeconds * NTP_FRACTIONS_PER_SECOND));

        /// <summary>
        /// The current time as the middle 32 bits of an NTP timestamp, the compact form RTCP uses
        /// for the last sender report and round trip fields (RFC 3550 section 4).
        /// </summary>
        public uint NowNtp32 => RTCPSession.To32Bit(NowNtp);

        /// <summary>
        /// Gets the number of seconds since the clock was created at which a reading of its time source was taken,
        /// such as a frame's capture time from <see cref="Stopwatch.GetTimestamp"/>.
        /// </summary>
        /// <param name="timestamp">A reading of the clock's time source.</param>
        /// <returns>The seconds since the clock was created, negative for a reading from before then.</returns>
        public double GetElapsedSeconds(long timestamp) => (timestamp - _startTimestamp) / _frequency;

        /// <summary>
        /// Gets the NTP timestamp of a number of seconds since the clock was created.
        /// </summary>
        /// <param name="elapsedSeconds">Seconds since the clock was created, negative for a time before then.</param>
        /// <returns>The 64 bit NTP timestamp.</returns>
        public ulong ToNtp(double elapsedSeconds) =>
            unchecked(_startNtp + (ulong)(long)Math.Round(elapsedSeconds * NTP_FRACTIONS_PER_SECOND));
    }
}
