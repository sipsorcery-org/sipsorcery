//-----------------------------------------------------------------------------
// Filename: IIceRelay.cs
//
// Description: What ICE needs from a relay: whether a peer can be reached through
// it, sending to the peer, and keeping the path to the peer in use alive.
//
// Author(s):
// Claude Opus 5.6 (Anthropic AI assistant, model: claude-opus-5-6), commissioned by Aaron Clauson
//
// History:
// 29 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Net;
using System.Net.Sockets;

namespace SIPSorcery.Net
{
    /// <summary>Whether data to a peer can go through a relay.</summary>
    internal enum RelayPeerState
    {
        /// <summary>The relay has been asked to let the peer through and hasn't answered.</summary>
        Pending,

        /// <summary>The relay lets the peer through.</summary>
        Ready,

        /// <summary>The relay won't let the peer through.</summary>
        Refused
    }

    /// <summary>
    /// Whether data to a peer can go through a relay, with what the diagnostics show about it.
    /// </summary>
    internal readonly struct RelayPeerStatus
    {
        public RelayPeerStatus(RelayPeerState state, int requestsSent, DateTime answeredAt, string error)
        {
            State = state;
            RequestsSent = requestsSent;
            AnsweredAt = answeredAt;
            Error = error;
        }

        public RelayPeerState State { get; }

        /// <summary>The requests sent to let the peer through without an answer, or 1 once it is.</summary>
        public int RequestsSent { get; }

        /// <summary>When the relay last answered, UTC, or MinValue while <see cref="RelayPeerState.Pending"/>.</summary>
        public DateTime AnsweredAt { get; }

        /// <summary>Why the relay refused the peer, or null if it hasn't.</summary>
        public string Error { get; }
    }

    /// <summary>
    /// A relay, as ICE sees it.
    /// </summary>
    internal interface IIceRelay
    {
        /// <summary>
        /// Whether data to a peer can go through the relay yet. If it hasn't been asked to let the peer
        /// through, it is.
        /// </summary>
        RelayPeerStatus Reach(IPEndPoint peer);

        /// <summary>
        /// Notes that the relay has passed on data from a peer, which is proof that it lets it through.
        /// </summary>
        RelayPeerStatus GotDataFrom(IPEndPoint peer);

        /// <summary>
        /// Sends data to a peer through the relay.
        /// </summary>
        /// <param name="peer">The peer.</param>
        /// <param name="data">The data.</param>
        /// <param name="memoryOwner">The optional owner of the data's buffer. Its ownership is transferred to this
        /// method, which disposes of it once the data has been framed for the relay, even when it fails.</param>
        /// <param name="isMedia">True for RTP, which can be dropped if it can't be sent in time.</param>
        SocketError SendTo(IPEndPoint peer, ReadOnlyMemory<byte> data, IDisposable memoryOwner, bool isMedia);

        /// <summary>
        /// Refreshes whatever is due to be for the peer in use. Called every couple of seconds.
        /// </summary>
        RelayPeerStatus KeepAlive(IPEndPoint peer);
    }
}
