//-----------------------------------------------------------------------------
// Filename: RtpSendTimeline.cs
//
// Description: Keeps the RTP timestamps of frames sent with the duration based
// send methods in step with the wall clock across pauses in sending (issue
// #1751).
//
// History:
// 21 Dec 2026  Claude Code - Opus 5.5  Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;

namespace SIPSorcery.Net
{
    /// <summary>
    /// Keeps the RTP timestamps of frames sent with the duration based send methods in step with
    /// the wall clock across pauses in sending.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The duration based send methods stamp each frame with the previous frame's timestamp plus
    /// the previous frame's duration, so the timestamp only moves on as media is sent. RFC 3550
    /// section 5.1 has the timestamp reflect the sampling instant instead, and the remote party
    /// depends on that. It maps RTP timestamps to the sender's wall clock with the sender reports,
    /// each of which pairs an NTP timestamp with the RTP timestamp of the same instant (RFC 3550
    /// section 6.4.1). After a pause, such as a mute, a hold, an agent that only sends while it is
    /// speaking or a video source that only sends when the picture changes, the next frame would
    /// carry the timestamp the stream stopped at. The remote party would then place the frame the
    /// whole pause in the past, and its synchronisation against any other stream would be out by
    /// that much.
    /// </para>
    /// <para>
    /// This works out when each frame is due on the stream's timeline. When a frame comes more than
    /// <see cref="PAUSE_THRESHOLD_SECONDS"/> after it was due, its timestamp is moved on by the time
    /// that passed. Smaller lateness is taken as jitter in whatever is driving the sends and left
    /// alone: moving the timestamp for it would put gaps into audio that is only being delivered a
    /// little late. The due times follow the actual send times slowly, over about
    /// <see cref="TRACKING_SECONDS"/>. That way a source whose clock runs a little slower or faster
    /// than the system's doesn't build up into a jump, and a source that sends ahead of time in
    /// bursts isn't taken to have paused while it waits for real time to catch up.
    /// </para>
    /// <para>
    /// Frames sent with an explicit timestamp are timed by the application. The timeline forgets
    /// what it knew when one is sent, see <see cref="Reset"/>.
    /// </para>
    /// </remarks>
    internal sealed class RtpSendTimeline
    {
        /// <summary>
        /// How late a frame can be before it's taken as the first frame after a pause. Longer than
        /// the 200 ms an <see cref="SIPSorcery.Media.AudioFramePacer"/> catches up on, so a source
        /// catching up on late timer ticks is never taken for one that paused.
        /// </summary>
        internal const double PAUSE_THRESHOLD_SECONDS = 0.25;

        /// <summary>
        /// Roughly how long the due times take to follow a change in when frames are actually sent.
        /// </summary>
        internal const double TRACKING_SECONDS = 60;

        private bool _hasPrevious;
        private int _clockRate;
        private uint _previousTimestamp;
        private double _previousDueAt;
        private double _previousSentAt;

        /// <summary>
        /// Gets the timestamp to send the next frame with.
        /// </summary>
        /// <param name="timestamp">The timestamp the frame would be sent with: the previous frame's
        /// timestamp plus its duration.</param>
        /// <param name="now">The time on the session's clock, in seconds.</param>
        /// <param name="clockRate">The stream's RTP clock rate. Zero or less if it isn't known, in
        /// which case <paramref name="timestamp"/> is always used.</param>
        /// <returns><paramref name="timestamp"/>, or a later one if sending had paused.</returns>
        public uint GetTimestamp(uint timestamp, double now, int clockRate)
        {
            if (clockRate <= 0)
            {
                Reset();
                return timestamp;
            }

            if (!_hasPrevious || clockRate != _clockRate)
            {
                Remember(timestamp, now, now, clockRate);
                return timestamp;
            }

            // Consecutive frames are close together on the timeline, so the difference between
            // their timestamps is read as signed, which also takes the 32 bit timestamp wrapping.
            double dueAt = _previousDueAt + unchecked((int)(timestamp - _previousTimestamp)) / (double)clockRate;
            double lateBy = now - dueAt;

            if (lateBy > PAUSE_THRESHOLD_SECONDS)
            {
                // Rounded rather than truncated, and reduced into the 32 bit space first since the pause can
                // be longer than the timestamp space lasts.
                timestamp = unchecked(timestamp + (uint)(long)Math.Round((lateBy * clockRate) % 4294967296.0));
                dueAt = now;
            }
            else
            {
                dueAt += lateBy * Math.Min(1, Math.Max(0, now - _previousSentAt) / TRACKING_SECONDS);
            }

            Remember(timestamp, dueAt, now, clockRate);
            return timestamp;
        }

        /// <summary>
        /// Forgets the timeline, for example once a frame has been sent with an explicit timestamp.
        /// The next frame starts a new one.
        /// </summary>
        public void Reset()
        {
            _hasPrevious = false;
        }

        private void Remember(uint timestamp, double dueAt, double sentAt, int clockRate)
        {
            _previousTimestamp = timestamp;
            _previousDueAt = dueAt;
            _previousSentAt = sentAt;
            _clockRate = clockRate;
            _hasPrevious = true;
        }
    }
}
