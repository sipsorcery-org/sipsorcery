//-----------------------------------------------------------------------------
// Filename: OpusLossEstimator.cs
//
// Description: The packet loss to tell an OPUS encoder to expect, from the
// far end's RTCP reports.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Threading;

namespace SIPSorcery.Media
{
    /// <summary>
    /// The loss an OPUS encoder should expect is the higher of the mean over the last 5 and the last 15 seconds of the far
    /// end's reports: it rises with the first bad report, and falls only when the loss has stayed low. It snaps to 0, 1, 5,
    /// 10 or 20%, so that the encoder's in-band FEC doesn't turn on and off with the noise of the reports.
    /// Reports arrive on the RTCP thread and frames on the media thread: only <see cref="LossPercent"/> passes between them.
    /// </summary>
    internal sealed class OpusLossEstimator
    {
        private const int FAST_WINDOW_MILLISECONDS = 5000;
        private const int SLOW_WINDOW_MILLISECONDS = 15000;
        private const int REPORTS_KEPT = 16;

        private readonly object _lock = new object();
        private readonly long[] _reportedAt = new long[REPORTS_KEPT];
        private readonly double[] _reportedPercent = new double[REPORTS_KEPT];
        private int _count, _next;
        private int _lossPercent = -1;

        /// <summary>The loss to expect in percent, or -1 before the first report.</summary>
        public int LossPercent => Volatile.Read(ref _lossPercent);

        /// <param name="percent">The part of our packets that was lost since the far end's last report.</param>
        /// <param name="timestamp">When the report arrived, from <see cref="Stopwatch.GetTimestamp"/>.</param>
        public void OnReport(double percent, long timestamp)
        {
            lock (_lock)
            {
                _reportedAt[_next] = timestamp;
                _reportedPercent[_next] = percent;
                _next = (_next + 1) % REPORTS_KEPT;
                _count = Math.Min(_count + 1, REPORTS_KEPT);

                double estimate = Math.Max(Mean(timestamp, FAST_WINDOW_MILLISECONDS), Mean(timestamp, SLOW_WINDOW_MILLISECONDS));
                Volatile.Write(ref _lossPercent, Quantize(estimate, _lossPercent));
            }
        }

        /// <summary>
        /// The mean of the reports of the last <paramref name="milliseconds"/>, the newest always among them: they're
        /// typically 5 seconds apart, so the short window holds the newest alone.
        /// </summary>
        private double Mean(long now, int milliseconds)
        {
            long from = now - milliseconds * Stopwatch.Frequency / 1000;
            double sum = 0;
            int count = 0;
            while (count < _count)
            {
                int index = (_next - 1 - count + REPORTS_KEPT) % REPORTS_KEPT;
                if (count > 0 && _reportedAt[index] <= from)
                {
                    break;
                }
                sum += _reportedPercent[index];
                count++;
            }
            return sum / count;
        }

        /// <summary>
        /// Snaps a loss to one of the levels WebRTC's OPUS encoder used, given the level it's at now: one is reached from
        /// below only past a margin, and left from above only under it.
        /// </summary>
        internal static int Quantize(double percent, int current)
        {
            ReadOnlySpan<int> levels = [20, 10, 5, 1];
            ReadOnlySpan<double> margins = [2, 1, 1, 0.5];
            for (int i = 0; i < levels.Length; i++)
            {
                if (percent >= levels[i] + (current < levels[i] ? margins[i] : -margins[i]))
                {
                    return levels[i];
                }
            }
            return 0;
        }
    }
}
