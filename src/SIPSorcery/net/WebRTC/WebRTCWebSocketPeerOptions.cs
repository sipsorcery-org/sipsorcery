//-----------------------------------------------------------------------------
// Filename: WebRTCWebSocketPeerOptions.cs
//
// Description: Options for WebRTCWebSocketPeerAspNet, the helper that signals
// a peer connection over a web socket.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 18 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;

namespace SIPSorcery.Net;

/// <summary>
/// Options for <see cref="WebRTCWebSocketPeerAspNet"/>, the helper that exchanges a peer connection's
/// SDP offers and answers and ICE candidates as JSON over a web socket. The defaults send the first
/// offer and end signalling once the peer connection is connected.
/// </summary>
public class WebRTCWebSocketPeerOptions
{
    /// <summary>
    /// True, the default, for this end to send the first offer. False to wait for one from the
    /// remote party.
    /// </summary>
    public bool SendOffer { get; set; } = true;

    /// <summary>
    /// If false, the default, signalling ends and the web socket is dropped once the peer connection
    /// is connected. If true, the web socket stays open until the remote party closes it or the peer
    /// connection closes, so later offers and answers can be exchanged over it to renegotiate.
    /// </summary>
    public bool KeepOpen { get; set; }

    /// <summary>
    /// If set, a "ping" text message is sent this often while signalling goes on, for proxies that
    /// close idle connections. The remote party must ignore it. Null, the default, sends none. An
    /// ASP.NET Core server already sends web socket keepalive frames of its own, every
    /// WebSocketOptions.KeepAliveInterval.
    /// </summary>
    public TimeSpan? PingInterval { get; set; }

    /// <summary>
    /// Optional options for the offers this end creates.
    /// </summary>
    public RTCOfferOptions OfferOptions { get; set; }

    /// <summary>
    /// Optional options for the answers this end creates.
    /// </summary>
    public RTCAnswerOptions AnswerOptions { get; set; }

    /// <summary>
    /// Optional filter for remote ICE candidates: those it returns false for are not added. It's
    /// meant for testing. Normally every remote candidate should be added.
    /// </summary>
    public Func<RTCIceCandidateInit, bool> FilterRemoteICECandidates { get; set; }

    /// <summary>
    /// A copy, so options shared by many connections, such as an endpoint's, aren't changed by one.
    /// </summary>
    internal WebRTCWebSocketPeerOptions Copy() => (WebRTCWebSocketPeerOptions)MemberwiseClone();
}
