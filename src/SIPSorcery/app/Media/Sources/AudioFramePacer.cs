//-----------------------------------------------------------------------------
// Filename: AudioFramePacer.cs
//
// Description: Calls a send-one-frame method at a steady frame rate measured
// against a monotonic clock rather than by counting timer ticks, so late timer
// ticks don't add up to a stream that runs slower than real time.
//
// Author(s):
// Claude Code
//
// History:
// 10 Dec 2026  Claude Code    Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Media
{
    /// <summary>
    /// Paces a method that sends one frame, such as 20 ms of encoded audio, at one frame per frame period of
    /// wall-clock time.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A periodic <see cref="Timer"/> on its own can't do this. When a tick fires a whole period or more late,
    /// because the machine is busy or the thread pool is starved, .NET schedules the next tick shortly afterwards
    /// and forgets the rest of the overdue time. A source that sends one frame per tick then falls further behind
    /// with every late tick. Its RTP timestamps still advance one frame per packet, so the far end's jitter buffer
    /// runs dry and plays short gaps. On Windows the timer already fires up to 15.6 ms late when idle, so a little
    /// CPU contention is enough. See https://github.com/sipsorcery/sipsorcery/issues/1477.
    /// </para>
    /// <para>
    /// Here each timer tick still sends one frame, so the timing is the timer's own while it keeps up, but the pacer
    /// also keeps a clock. A tick that finds frames overdue sends them all, and a tick that finds the pacer a frame
    /// ahead sends nothing, so the frames sent never drift more than a frame from the clock. A pacer more than
    /// <see cref="MAX_CATCH_UP_MILLISECONDS"/> behind restarts its schedule from now rather than sending a burst the
    /// far end would mostly discard as late: a prompt being played pauses instead of skipping ahead.
    /// </para>
    /// </remarks>
    internal sealed class AudioFramePacer : IDisposable
    {
        /// <summary>
        /// The most a pacer that has fallen behind will catch up in one go. Any further behind and it restarts its
        /// schedule from the current time instead.
        /// </summary>
        public const int MAX_CATCH_UP_MILLISECONDS = 200;

        private static readonly ILogger Log = LogFactory.CreateLogger<AudioFramePacer>();

        private readonly Action _sendFrame;
        private readonly int _periodMilliseconds;
        private readonly int _initialDelayMilliseconds;
        private readonly Stopwatch _clock = new Stopwatch();
        private readonly object _sendLock = new object();
        private Timer _timer;
        private long _scheduleStartMilliseconds;   // Clock time the current schedule's first frame is due.
        private long _framesSent;                  // Frames sent since the current schedule started.
        private volatile bool _isDisposed;

        /// <param name="sendFrame">Sends one frame. Called on a thread pool thread, never concurrently.</param>
        /// <param name="periodMilliseconds">The duration of one frame.</param>
        /// <param name="initialDelayMilliseconds">How long after <see cref="Start"/> the first frame is due.</param>
        public AudioFramePacer(Action sendFrame, int periodMilliseconds, int initialDelayMilliseconds = 0)
        {
            if (periodMilliseconds <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(periodMilliseconds), "The frame period must be greater than zero.");
            }

            _sendFrame = sendFrame ?? throw new ArgumentNullException(nameof(sendFrame));
            _periodMilliseconds = periodMilliseconds;
            _initialDelayMilliseconds = Math.Max(0, initialDelayMilliseconds);
            _scheduleStartMilliseconds = _initialDelayMilliseconds;
        }

        /// <summary>
        /// Starts the clock and the timer that wakes the pacer once a frame period.
        /// </summary>
        public void Start()
        {
            _clock.Start();
            _timer = new Timer(OnTimerTick, null, _initialDelayMilliseconds, _periodMilliseconds);
        }

        private void OnTimerTick(object state)
        {
            try
            {
                SendDue(_clock.ElapsedMilliseconds);
            }
            catch (Exception excp)
            {
                // An exception escaping a timer callback would take the process down.
                Log.LogError(excp, "Exception sending a paced audio frame.");
            }
        }

        /// <summary>
        /// Sends this tick's frame, plus any that are overdue by <paramref name="elapsedMilliseconds"/> on the pacer's
        /// clock. Called on every timer tick; internal so tests can drive it with their own clock.
        /// </summary>
        /// <returns>The number of frames sent.</returns>
        internal int SendDue(long elapsedMilliseconds)
        {
            // Ticks the thread pool runs late can overlap. One at a time is enough: it sends everything that is
            // overdue, and the next tick picks up anything that falls due meanwhile.
            if (!Monitor.TryEnter(_sendLock))
            {
                return 0;
            }

            try
            {
                // Frame n of the schedule is due n periods after the schedule starts.
                long sinceStart = elapsedMilliseconds - _scheduleStartMilliseconds;
                if (sinceStart < -_periodMilliseconds)
                {
                    // More than a period before the first frame is due.
                    return 0;
                }

                long framesDue = sinceStart < 0 ? 0 : sinceStart / _periodMilliseconds + 1;

                if ((framesDue - _framesSent - 1) * _periodMilliseconds > MAX_CATCH_UP_MILLISECONDS)
                {
                    // Too far behind to catch up: restart the schedule with this tick's frame.
                    _scheduleStartMilliseconds = elapsedMilliseconds;
                    _framesSent = 0;
                    framesDue = 1;
                }

                // One frame per tick, as a timer on its own would send, so ticks a little early or late make no
                // difference. More if frames are overdue, and none if the pacer is already a frame ahead.
                long sendUpTo = _framesSent >= framesDue ? framesDue + 1 : framesDue;

                int sent = 0;
                while (_framesSent < sendUpTo && !_isDisposed)
                {
                    // Counted before sending, so a frame whose send throws isn't retried.
                    _framesSent++;
                    sent++;
                    _sendFrame();
                }

                return sent;
            }
            finally
            {
                Monitor.Exit(_sendLock);
            }
        }

        /// <summary>
        /// Stops the pacer. Safe to call from the send method, which then isn't called again.
        /// </summary>
        public void Dispose()
        {
            _isDisposed = true;
            _timer?.Dispose();
        }
    }
}
