//-----------------------------------------------------------------------------
// Filename: RtpSentFrameTimes.cs
//
// Description: Remembers when the media of the frame a stream is sending was
// sampled, for the sender reports to pair its timestamp with and for the
// abs-capture-time header extension (issue #1751).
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
    /// Remembers when the media of the frame a stream is sending was sampled: its capture time if it was sent with
    /// one, otherwise when it was sent. The sender reports pair the frame's RTP timestamp with its capture time, and
    /// the abs-capture-time header extension carries it, see <see cref="AbsCaptureTimeExtension"/>.
    /// </summary>
    internal sealed class RtpSentFrameTimes
    {
        private uint _frameTimestamp;
        private ulong _frameSampledAtNtp;
        private bool _frameCaptured;
        private bool _hasFrame;

        private uint _absCaptureTimeSentTimestamp;
        private ulong _absCaptureTimeSentNtp;
        private bool _absCaptureTimeSent;
        private uint _absCaptureTimeConsideredTimestamp;
        private bool _absCaptureTimeConsidered;

        /// <summary>
        /// Remembers the frame about to be sent.
        /// </summary>
        /// <param name="timestamp">The frame's RTP timestamp. The packets with it are the frame's.</param>
        /// <param name="sampledAtNtp">When the frame's media was sampled, on the session's clock.</param>
        /// <param name="captured">Whether that is a capture time the frame was sent with, rather than when it was sent.</param>
        public void FramePrepared(uint timestamp, ulong sampledAtNtp, bool captured)
        {
            _frameTimestamp = timestamp;
            _frameSampledAtNtp = sampledAtNtp;
            _frameCaptured = captured;
            _hasFrame = true;
        }

        /// <summary>
        /// Forgets the frame, once one is sent with an explicit timestamp, which is timed by the application.
        /// </summary>
        public void Clear()
        {
            _hasFrame = false;
        }

        /// <summary>
        /// When the media of a packet of the frame was captured, for the sender reports to pair its timestamp with.
        /// </summary>
        /// <param name="timestamp">The packet's RTP timestamp.</param>
        /// <param name="clockRate">The stream's RTP clock rate.</param>
        /// <returns>The capture time on the session's clock, or null if the frame wasn't sent with one or the packet
        /// isn't the frame's.</returns>
        /// <remarks>
        /// An audio frame too big for one packet is split across several, each timestamped where its part of the
        /// frame starts, so a timestamp up to a second on from the frame's is put that much after its capture time.
        /// </remarks>
        public ulong? GetCaptureTimeOfPacket(uint timestamp, int clockRate)
        {
            if (!_hasFrame || !_frameCaptured)
            {
                return null;
            }

            int intoFrame = unchecked((int)(timestamp - _frameTimestamp));

            if (intoFrame == 0)
            {
                return _frameSampledAtNtp;
            }

            if (clockRate <= 0 || intoFrame < 0 || intoFrame > clockRate)
            {
                return null;
            }

            return unchecked(_frameSampledAtNtp + (ulong)Math.Round(intoFrame * 4294967296.0 / clockRate));
        }

        /// <summary>
        /// The abs-capture-time element for a packet about to be sent, or null if it shouldn't carry one. Only the first
        /// packet of the frame can carry one. As the extension's description has senders save bandwidth, it's sent
        /// with the first frame, then once a second, or sooner if the capture time is more than a millisecond from what
        /// the remote party would work out from the last one and the RTP timestamps.
        /// </summary>
        /// <param name="id">The extension's ID.</param>
        /// <param name="timestamp">The packet's RTP timestamp.</param>
        /// <param name="clockRate">The stream's RTP clock rate.</param>
        public byte[] GetAbsCaptureTimeElement(int id, uint timestamp, int clockRate)
        {
            if (!_hasFrame || timestamp != _frameTimestamp ||
                (_absCaptureTimeConsidered && _absCaptureTimeConsideredTimestamp == timestamp))
            {
                return null;
            }

            _absCaptureTimeConsidered = true;
            _absCaptureTimeConsideredTimestamp = timestamp;

            if (_absCaptureTimeSent && clockRate > 0)
            {
                double sinceLast = Ntp64Timestamp.GetElapsedSeconds(_absCaptureTimeSentNtp, _frameSampledAtNtp);
                double fromTimestamps = unchecked((int)(timestamp - _absCaptureTimeSentTimestamp)) / (double)clockRate;

                if (sinceLast >= 0 && sinceLast < AbsCaptureTimeExtension.RESEND_INTERVAL_SECONDS &&
                    Math.Abs(sinceLast - fromTimestamps) <= AbsCaptureTimeExtension.MAX_INTERPOLATION_ERROR_SECONDS)
                {
                    return null;
                }
            }

            _absCaptureTimeSent = true;
            _absCaptureTimeSentNtp = _frameSampledAtNtp;
            _absCaptureTimeSentTimestamp = timestamp;
            return AbsCaptureTimeExtension.Marshal(id, _frameSampledAtNtp);
        }
    }
}
