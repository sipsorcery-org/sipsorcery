//-----------------------------------------------------------------------------
// Filename: AcceptRetryBackoff.cs
//
// Description: The waits between accepts on a listening socket while they keep
// failing. Shared by the SIP TCP channel and the TURN server.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 11 Dec 2026	Aaron Clauson	Created, moved from SIPTCPChannel.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;

namespace SIPSorcery.Sys
{
    /// <summary>
    /// The waits between accepts on a listening socket while they keep failing. A single failure is retried at once,
    /// since accept can fail for one connection, for example a client that aborted before it was accepted. A listener
    /// that has died fails every accept straight away, so each further failure in a row waits longer, from
    /// <see cref="FIRST_DELAY_MILLISECONDS"/> doubling up to <see cref="MAX_DELAY_MILLISECONDS"/>. A successful
    /// accept starts the count again.
    /// </summary>
    internal static class AcceptRetryBackoff
    {
        /// <summary>
        /// The wait before the accept that follows the second failed accept in a row. Each further failure doubles it,
        /// up to <see cref="MAX_DELAY_MILLISECONDS"/>. The first failure is retried at once.
        /// </summary>
        internal const int FIRST_DELAY_MILLISECONDS = 5;

        /// <summary>
        /// The longest wait between accepts while they keep failing.
        /// </summary>
        internal const int MAX_DELAY_MILLISECONDS = 1000;

        /// <summary>
        /// How long to wait before the next accept after a run of failed ones: none after the first failure, then
        /// <see cref="FIRST_DELAY_MILLISECONDS"/> doubling with each further failure, up to
        /// <see cref="MAX_DELAY_MILLISECONDS"/>.
        /// </summary>
        /// <param name="consecutiveFailures">How many accepts in a row have failed, including the latest.</param>
        /// <returns>The wait in milliseconds.</returns>
        internal static int GetDelayMilliseconds(int consecutiveFailures)
        {
            if (consecutiveFailures <= 1)
            {
                return 0;
            }

            int doublings = Math.Min(consecutiveFailures - 2, 30);
            long delay = (long)FIRST_DELAY_MILLISECONDS << doublings;
            return (int)Math.Min(delay, MAX_DELAY_MILLISECONDS);
        }

        /// <summary>
        /// Whether this failure is the first in its run to wait <see cref="MAX_DELAY_MILLISECONDS"/>. A run is
        /// logged as an error at that point, once, rather than at every failure.
        /// </summary>
        /// <param name="consecutiveFailures">How many accepts in a row have failed, including the latest.</param>
        internal static bool IsFirstAtMaxDelay(int consecutiveFailures)
        {
            return GetDelayMilliseconds(consecutiveFailures) == MAX_DELAY_MILLISECONDS &&
                GetDelayMilliseconds(consecutiveFailures - 1) < MAX_DELAY_MILLISECONDS;
        }

        /// <summary>
        /// Adds a failure to the count of failures in a row, stopping at <see cref="int.MaxValue"/> rather than
        /// overflowing on a listener that fails forever.
        /// </summary>
        internal static int AddFailure(int consecutiveFailures)
        {
            return consecutiveFailures < int.MaxValue ? consecutiveFailures + 1 : consecutiveFailures;
        }
    }
}
