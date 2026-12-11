//-----------------------------------------------------------------------------
// Filename: ISdpTransportProfile.cs
//
// Description: What differs between a SIP and a WebRTC offer or answer.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using Microsoft.Extensions.Logging;
using SIPSorcery.SIP.App;

namespace SIPSorcery.Net
{
    /// <summary>
    /// What differs between SIP and WebRTC in the SDP <see cref="SdpBuilder"/> makes: addresses and ports,
    /// security, transport attributes, header extensions, grouping and extra m-lines
    /// (docs/sdp-negotiation-refactor.md, section 2.1). A profile holds the values it needs, copied from
    /// the session, and changes nothing in it.
    /// </summary>
    internal interface ISdpTransportProfile
    {
        /// <summary>Whether audio and video m-lines carry RTP header extensions (a=extmap).</summary>
        bool UsesHeaderExtensions { get; }

        /// <summary>Adds the session-level lines, before any m-line.</summary>
        void AddSessionLines(SDP sdp);

        /// <summary>
        /// The MID for a stream's m-line when it's new since the last remote description, and appended after
        /// its m-lines.
        /// </summary>
        /// <param name="mlineIndex">The m-line's index.</param>
        string GetNewMediaID(int mlineIndex);

        /// <summary>The port for a stream's m-line. Port 0 rejects it (RFC 3264 section 6).</summary>
        /// <param name="stream">The stream.</param>
        /// <param name="mode">Whether the SDP is an offer or an answer.</param>
        /// <param name="previous">The last remote description's m-line in the same place, or null. In an
        /// answer, the offer's.</param>
        int GetPort(SdpBuildStream stream, SdpType mode, SDPMediaAnnouncement previous);

        /// <summary>
        /// Adds a stream's transport, connection, security and other attributes to its m-line.
        /// </summary>
        /// <param name="announcement">The m-line, with its port, formats, direction, MID and SSRC.</param>
        /// <param name="stream">The stream.</param>
        /// <param name="mode">Whether the SDP is an offer or an answer.</param>
        /// <param name="previous">The last remote description's m-line in the same place, or null.</param>
        /// <param name="result">For what the session has to install, such as SDES keys.</param>
        void AddMediaLines(SDPMediaAnnouncement announcement, SdpBuildStream stream, SdpType mode, SDPMediaAnnouncement previous, SdpBuildResult result);

        /// <summary>
        /// An answer's m-line for an offer's m-line that isn't audio, video or text, or null to reject it.
        /// </summary>
        /// <param name="answer">The answer so far, with the m-lines for the offer's before this one.</param>
        /// <param name="offer">The offer.</param>
        /// <param name="offered">The offer's m-line.</param>
        /// <param name="logger">For warnings.</param>
        SDPMediaAnnouncement AnswerOtherMedia(SDP answer, SDP offer, SDPMediaAnnouncement offered, ILogger logger);

        /// <summary>
        /// Adds what comes after the m-lines: an offer's extra m-lines, grouping, and anything set on every
        /// m-line.
        /// </summary>
        /// <param name="sdp">The SDP. An offer's has an m-line per stream; an answer's, one per offer m-line.</param>
        /// <param name="mode">Whether the SDP is an offer or an answer.</param>
        /// <param name="remoteDescription">For an offer the last remote description, or null; for an answer the
        /// offer.</param>
        /// <param name="streamCount">The number of m-lines so far.</param>
        /// <param name="result">For what the session has to install or check.</param>
        /// <param name="logger">For warnings.</param>
        void Finish(SDP sdp, SdpType mode, SDP remoteDescription, int streamCount, SdpBuildResult result, ILogger logger);
    }
}
