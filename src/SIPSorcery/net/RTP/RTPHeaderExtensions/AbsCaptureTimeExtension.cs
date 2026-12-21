//-----------------------------------------------------------------------------
// Filename: AbsCaptureTimeExtension.cs
//
// Description: The abs-capture-time RTP header extension, which stamps a
// frame's first packet with the NTP time the frame was captured (issue #1751).
//
// History:
// 21 Dec 2026  Claude Code - Opus 5.5  Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;

namespace SIPSorcery.Net
{
    /// <summary>
    /// The abs-capture-time RTP header extension
    /// (http://www.webrtc.org/experiments/rtp-hdrext/abs-capture-time). It carries the NTP time a frame was
    /// captured, on the clock the sender's RTCP sender reports are stamped from, and optionally an estimate of the
    /// offset between the capturing system's clock and the sender's, for a mixer to pass on. Unlike a sender report
    /// it travels with the media, so it survives a system that terminates RTCP.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The extension isn't offered by default. Add it to a local track's header extensions to offer or accept it:
    /// once it's agreed, a <see cref="MediaStream"/> puts the capture time of each frame it sends, or the time it
    /// sent a frame that came without one, in the frame's first packet, and saves bandwidth as the extension's
    /// description suggests, see <see cref="RESEND_INTERVAL_SECONDS"/>. A received one is kept in
    /// <see cref="MediaStreamTrack.LastAbsoluteCaptureTimestamp"/> of the remote track.
    /// </para>
    /// <para>
    /// <see cref="Marshal()"/> gives nothing: the stream writes the element for each frame.
    /// </para>
    /// </remarks>
    public class AbsCaptureTimeExtension : RTPHeaderExtension
    {
        public const string RTP_HEADER_EXTENSION_URI = "http://www.webrtc.org/experiments/rtp-hdrext/abs-capture-time";

        /// <summary>
        /// The size of the element with the capture time alone: a 64 bit NTP timestamp.
        /// </summary>
        internal const int RTP_HEADER_EXTENSION_SIZE = 8;

        /// <summary>
        /// The size of the element with the estimated capture clock offset as well.
        /// </summary>
        internal const int RTP_HEADER_EXTENSION_SIZE_WITH_OFFSET = 16;

        /// <summary>
        /// How often the capture time is sent even when the remote party could work it out from the last one and the
        /// RTP timestamps. The extension's description suggests about once a second, against clock drift and loss.
        /// </summary>
        internal const double RESEND_INTERVAL_SECONDS = 1;

        /// <summary>
        /// How far a frame's capture time can be from what the remote party would work out from the last one sent and
        /// the RTP timestamps before it's sent again sooner than <see cref="RESEND_INTERVAL_SECONDS"/>.
        /// </summary>
        internal const double MAX_INTERPOLATION_ERROR_SECONDS = 0.001;

        /// <summary>
        /// Creates the extension with the ID agreed for it.
        /// </summary>
        /// <param name="id">The extension's ID, from 1 to 14.</param>
        public AbsCaptureTimeExtension(int id)
            : base(id, RTP_HEADER_EXTENSION_URI, RTP_HEADER_EXTENSION_SIZE, RTPHeaderExtensionType.OneByte,
                  SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video)
        {
        }

        /// <summary>
        /// Does nothing: the stream sends each frame's own capture time.
        /// </summary>
        public override void Set(object value)
        {
        }

        /// <summary>
        /// Gives nothing: the stream writes the element for each frame, see <see cref="AbsCaptureTimeExtension"/>.
        /// </summary>
        public override byte[] Marshal() => null;

        /// <summary>
        /// Builds the one-byte header element for a capture time.
        /// </summary>
        /// <param name="id">The extension's ID.</param>
        /// <param name="captureNtpTimestamp">The capture time as a 64 bit NTP timestamp.</param>
        internal static byte[] Marshal(int id, ulong captureNtpTimestamp)
        {
            var element = new byte[1 + RTP_HEADER_EXTENSION_SIZE];
            element[0] = (byte)((id << 4) | (RTP_HEADER_EXTENSION_SIZE - 1));
            BinaryPrimitives.WriteUInt64BigEndian(element.AsSpan(1), captureNtpTimestamp);
            return element;
        }

        /// <summary>
        /// Reads a received element.
        /// </summary>
        /// <param name="header">The header of the packet it came in.</param>
        /// <param name="data">The element's data.</param>
        /// <returns>A <see cref="TimestampPair"/> of the capture time and the packet's RTP timestamp, or null if the
        /// element is neither of the two lengths the extension has. An estimated capture clock offset is left out.</returns>
        public override object Unmarshal(RTPHeader header, byte[] data)
        {
            if (header == null || data == null ||
                (data.Length != RTP_HEADER_EXTENSION_SIZE && data.Length != RTP_HEADER_EXTENSION_SIZE_WITH_OFFSET))
            {
                return null;
            }

            return new TimestampPair
            {
                NtpTimestamp = BinaryPrimitives.ReadUInt64BigEndian(data),
                RtpTimestamp = header.Timestamp
            };
        }
    }
}
