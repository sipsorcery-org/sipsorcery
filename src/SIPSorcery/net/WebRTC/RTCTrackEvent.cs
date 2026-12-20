//-----------------------------------------------------------------------------
// Filename: RTCTrackEvent.cs
//
// Description: The W3C RTCTrackEvent, raised by RTCPeerConnection.ontrack when
// the remote party starts sending a track on one of the audio or video m-lines.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 20 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

namespace SIPSorcery.Net
{
    /// <summary>
    /// What <see cref="RTCPeerConnection.ontrack"/> says: the remote party has started sending a track on one of
    /// the peer connection's audio or video m-lines.
    /// </summary>
    /// <remarks>
    /// As specified at https://www.w3.org/TR/webrtc/#rtctrackevent, with the track and the transceiver. The
    /// receiver and streams (the remote party's a=msid) aren't there yet.
    /// </remarks>
    public sealed class RTCTrackEvent
    {
        internal RTCTrackEvent(MediaStreamTrack track, RTCRtpTransceiver transceiver)
        {
            this.track = track;
            this.transceiver = transceiver;
        }

        /// <summary>
        /// The remote party's track, as the remote description that raised the event has it: its formats,
        /// direction and SSRCs. It's the stream's <see cref="MediaStream.RemoteTrack"/>, which each remote
        /// description replaces; the transceiver stays the same.
        /// </summary>
        public MediaStreamTrack track { get; }

        /// <summary>
        /// The transceiver for the m-line: its mid and kind, and the stream the media arrives on
        /// (<see cref="RTCRtpTransceiver.Stream"/>). The same transceiver
        /// <see cref="RTCPeerConnection.getTransceivers"/> has.
        /// </summary>
        public RTCRtpTransceiver transceiver { get; }
    }
}
