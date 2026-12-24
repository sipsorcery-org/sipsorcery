//-----------------------------------------------------------------------------
// Filename: RTCPeerConnection.TransportReplacement.cs
//
// Description: Follows a remote peer that replaces its ICE and DTLS transports
// part way through a session, as browsers do when the m-line their transport
// belongs to is stopped.
//
// History:
// 24 Dec 2026	Claude Code - Opus 5.6	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Net
{
    /// <remarks>
    /// <para>The m-lines of a BUNDLE group share the transport of the first in it, the tagged one (RFC 9143
    /// section 7.1). When an exchange has another first, since the one that was has been stopped or a new one
    /// has taken its place, Chrome and Firefox close that transport and make a new one: other ports, the same ICE
    /// credentials unless the offer had new ones, and a new DTLS association. The DTLS close_notify of the old one
    /// is all that says so. Both ends of a call between two browsers do it, and stay connected.</para>
    /// <para>A close_notify is otherwise the remote peer closing its peer connection, and closes this one (see
    /// <see cref="OnDtlsAlert"/>). It's taken for a replacement only while one is expected: from an exchange that
    /// moves the tag until <see cref="TRANSPORT_REPLACEMENT_WINDOW_MS"/> after it. This end keeps its socket and its
    /// ICE candidates, looks for the remote peer's new ones, and does a new handshake in the same role. A remote peer
    /// that keeps its transport sends no close_notify, and nothing changes here either.</para>
    /// <para>There's a new SCTP association over the new DTLS one, and the data channels stay open on it, as Chrome's
    /// do. Firefox closes its own.</para>
    /// </remarks>
    public partial class RTCPeerConnection
    {
        /// <summary>
        /// How long after an exchange that moved the BUNDLE tag the remote peer may replace its transport. A browser
        /// does it as it sets the answer, so this has only to allow for the answer getting there.
        /// </summary>
        private const int TRANSPORT_REPLACEMENT_WINDOW_MS = 10000;

        private const string DTLS_CLOSE_NOTIFY_REASON = "Remote DTLS close notification received";

        /// <summary>
        /// How long the remote peer's new transport has to connect. If it doesn't, its close_notify was a real close,
        /// and this peer connection closes.
        /// </summary>
        internal int TransportReplacementTimeoutMs { get; set; } = 10000;

        // All guarded by _dtlsHandleLock.

        /// <summary>The mid of the m-line the BUNDLE group's transport belongs to, as of the last exchange.</summary>
        private string _transportMid;

        /// <summary>Whether a description of the exchange under way has moved the tag.</summary>
        private bool _isTransportMoving;

        /// <summary>Whether the remote peer has replaced its transport already for the exchange under way.</summary>
        private bool _isReplacedInExchange;

        /// <summary>Whether the remote peer has ever replaced its transport, so is one that does.</summary>
        private bool _hasRemoteReplacedTransport;

        /// <summary>Since an exchange that moved the tag was completed. Null once the transport is replaced.</summary>
        private Stopwatch _sinceTransportMoved;

        /// <summary>The mid of a description's BUNDLE tag, the first in the group, or null without one.</summary>
        private static string GetTransportMid(SDP description)
        {
            var group = description?.Group?.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return group?.Length > 1 && group[0] == BUNDLE_ATTRIBUTE ? group[1] : null;
        }

        /// <summary>The m-line a description's BUNDLE group has its transport from, the first without a group.</summary>
        private static int GetTransportMLineIndex(SDP description)
        {
            var mid = GetTransportMid(description);
            return mid == null ? 0 : Math.Max(description.Media.FindIndex(x => x.MediaID == mid), 0);
        }

        /// <summary>
        /// Notes a description as it's set, before its credentials and candidates are taken: if it moves the BUNDLE tag,
        /// the remote peer may replace its transport.
        /// </summary>
        private void NoteTransportOf(SDP description)
        {
            lock (_dtlsHandleLock)
            {
                var mid = GetTransportMid(description);

                if (_isTransportMoving || _transportMid == null || mid == null || mid == _transportMid)
                {
                    return;
                }

                logger.LogDebug("The BUNDLE group's transport moves from m-line {PreviousMid} to {Mid}, the remote peer may replace it.", _transportMid, mid);
                _isTransportMoving = true;
            }

            _rtpIceChannel.ExpectReplacedRemoteTransport();
        }

        /// <summary>Whether the remote peer has replaced its transport, and the new one's handshake isn't done.</summary>
        private bool IsReplacementUnfinished => _hasRemoteReplacedTransport && _dtlsHandle?.IsHandshakeComplete() == false;

        /// <summary>
        /// Notes the candidates of a remote description that moves the BUNDLE tag, once they're taken. With the last
        /// replacement still connecting they can be the first heard of its candidates, and it's about to be replaced
        /// itself.
        /// </summary>
        private void NoteCandidatesOfMove()
        {
            lock (_dtlsHandleLock)
            {
                if (!_isTransportMoving || !IsReplacementUnfinished)
                {
                    return;
                }
            }

            _rtpIceChannel.ExpectReplacedRemoteCandidates();
        }

        /// <summary>
        /// Notes the answer that completes an exchange. The remote peer replaces its transport as it sets that answer,
        /// or did before it sent it.
        /// </summary>
        private void CompleteTransportMove(SDP answer)
        {
            NoteTransportOf(answer);

            DtlsSrtpTransport unfinished = null;

            lock (_dtlsHandleLock)
            {
                var mid = GetTransportMid(answer);

                if (mid != null && _transportMid != null && mid != _transportMid && !_isReplacedInExchange)
                {
                    _sinceTransportMoved = Stopwatch.StartNew();

                    // A second move before the handshake of the first: that transport closes unconnected, so without a
                    // close_notify.
                    unfinished = IsReplacementUnfinished ? _dtlsHandle : null;
                }

                _transportMid = mid ?? _transportMid;
                _isTransportMoving = false;
                _isReplacedInExchange = false;
            }

            if (unfinished != null)
            {
                TryFollowReplacedTransport(unfinished);
            }
        }

        /// <summary>Forgets what was noted of an offer that's been rolled back.</summary>
        private void CancelTransportMove()
        {
            lock (_dtlsHandleLock)
            {
                _isTransportMoving = false;
                _isReplacedInExchange = false;
            }
        }

        /// <summary>For the last completed exchange, though the next may be under way.</summary>
        private bool IsReplacementOfCompletedExchange => _sinceTransportMoved?.ElapsedMilliseconds < TRANSPORT_REPLACEMENT_WINDOW_MS;

        /// <summary>For our offer: the remote peer has set its answer, which is still to get here.</summary>
        private bool IsReplacementOfOurOffer =>
            _isTransportMoving && !_isReplacedInExchange && signalingState != RTCSignalingState.have_remote_offer;

        /// <summary>
        /// Whether an ABORT of the SCTP association is the remote peer replacing its transport. Chrome sends one as it
        /// closes the old transport, just before the close_notify, and keeps its data channels: ours are kept too, if a
        /// replacement follows.
        /// </summary>
        private bool IsSctpAbortForReplacement()
        {
            DtlsSrtpTransport dtlsHandle;

            lock (_dtlsHandleLock)
            {
                if (IsClosed || !(IsReplacementOfCompletedExchange || IsReplacementOfOurOffer))
                {
                    return false;
                }

                dtlsHandle = _dtlsHandle;
            }

            _ = CloseSctpIfNotReplaced(dtlsHandle);
            return true;
        }

        /// <summary>
        /// Closes the data channels after an ABORT that no replacement of the transport followed.
        /// </summary>
        private async Task CloseSctpIfNotReplaced(DtlsSrtpTransport dtlsHandle)
        {
            await Task.Delay(TransportReplacementTimeoutMs).ConfigureAwait(false);

            try
            {
                if (!IsClosed && ReferenceEquals(dtlsHandle, _dtlsHandle))
                {
                    logger.LogDebug("The remote peer ended the SCTP association and hasn't replaced its transport.");
                    sctp.Close();
                }
            }
            catch (Exception excp)
            {
                // From an application's handler, most likely. This is a timer's thread, with no call of the
                // application's to throw it from, and nothing awaits the task.
                logger.LogError(excp, "Exception closing the data channels of an SCTP association the remote peer ended. {ErrorMessage}", excp.Message);
            }
        }

        /// <summary>
        /// Takes up the remote peer's new transport, if one is expected: a new DTLS transport here, and ICE checks to
        /// find where the remote peer's is. The handshake starts once ICE has connected.
        /// </summary>
        /// <param name="replaced">The DTLS transport here whose association the remote peer has ended.</param>
        /// <returns>False if no replacement is expected, so the remote peer has closed the connection.</returns>
        private bool TryFollowReplacedTransport(DtlsSrtpTransport replaced)
        {
            DtlsSrtpTransport replacement;

            lock (_dtlsHandleLock)
            {
                if (IsClosed || !ReferenceEquals(replaced, _dtlsHandle))
                {
                    return false;
                }

                if (IsReplacementOfCompletedExchange)
                {
                    _sinceTransportMoved = null;
                }
                else if (IsReplacementOfOurOffer)
                {
                    _isReplacedInExchange = true;
                }
                else
                {
                    return false;
                }

                _hasRemoteReplacedTransport = true;
                replacement = NewDtlsTransport(replaced.IsClient);

                // In this order, so an ICE connection event in between can't start the old one's handshake again.
                _dtlsHandle = replacement;
                Interlocked.Exchange(ref _dtlsHandshakeStarted, 0);
            }

            logger.LogDebug("The remote peer has replaced its transport, connecting to the new one.");

            // Nothing more is sent with the old keys, and what arrives waits for the new ones.
            SuspendGlobalSecurityContext();
            sctp.ReplaceAssociation();
            replaced.Close();
            SetDtlsState(replaced, RTCDtlsTransportState.closed, "The remote peer replaced its transport.", DtlsTransportInfo.RemoteFingerprint);

            _ = CloseIfNotConnected(replacement);

            if (connectionState != RTCPeerConnectionState.connecting)
            {
                // W3C WebRTC section 4.3.3: connecting, with a transport that is.
                connectionState = RTCPeerConnectionState.connecting;
                onconnectionstatechange?.Invoke(connectionState);
            }

            if (_rtpIceChannel.FollowReplacedRemoteTransport())
            {
                // An ICE restart, or the remote peer's nomination, got there first.
                IceConnectionStateChange(RTCIceConnectionState.connected);
            }

            return true;
        }

        /// <summary>
        /// Closes the peer connection if the remote peer's new transport hasn't connected in time.
        /// </summary>
        private async Task CloseIfNotConnected(DtlsSrtpTransport replacement)
        {
            await Task.Delay(TransportReplacementTimeoutMs).ConfigureAwait(false);

            try
            {
                if (!IsClosed && ReferenceEquals(replacement, _dtlsHandle) && !replacement.IsHandshakeComplete())
                {
                    logger.LogDebug("The remote peer closed its transport and hasn't connected another.");
                    Close(DTLS_CLOSE_NOTIFY_REASON);
                }
            }
            catch (Exception excp)
            {
                // From an application's handler, most likely. This is a timer's thread, with no call of the
                // application's to throw it from, and nothing awaits the task.
                logger.LogError(excp, "Exception closing a peer connection whose remote peer has gone. {ErrorMessage}", excp.Message);
            }
        }

        /// <summary>
        /// Whether a DTLS packet starts a new association in place of the one in use: a ClientHello, for the server, once
        /// connected. With a remote peer that's replacing its transport it does what a close_notify that was lost would
        /// have.
        /// </summary>
        private static bool IsNewAssociation(DtlsSrtpTransport dtlsHandle, byte[] packet)
        {
            const byte HANDSHAKE_CONTENT_TYPE = 22;
            const byte CLIENT_HELLO = 1;
            const int RECORD_HEADER_LENGTH = 13;

            // RFC 6347 section 4.1: the content type, the version, the epoch, zero before there are keys, the sequence
            // number and the length, then the handshake message's type.
            return packet.Length > RECORD_HEADER_LENGTH && packet[0] == HANDSHAKE_CONTENT_TYPE &&
                packet[3] == 0 && packet[4] == 0 && packet[RECORD_HEADER_LENGTH] == CLIENT_HELLO &&
                !dtlsHandle.IsClient && dtlsHandle.IsHandshakeComplete();
        }

        /// <summary>Takes a DTLS packet to the DTLS transport it's for.</summary>
        private void OnDtlsPacketReceived(IPEndPoint remoteEP, byte[] packet)
        {
            var dtlsHandle = _dtlsHandle;

            if (dtlsHandle != null && IsNewAssociation(dtlsHandle, packet) && TryFollowReplacedTransport(dtlsHandle))
            {
                dtlsHandle = _dtlsHandle;
            }

            if (dtlsHandle != null)
            {
                dtlsHandle.WriteToRecvStream(packet);
            }
            else
            {
                logger.LogWarning("DTLS packet received {BufferLength} bytes from {RemoteEndPoint} but no DTLS transport available.", packet.Length, remoteEP);
            }
        }

        /// <summary>
        /// Whether a trickled candidate, or end-of-candidates, is for the transport in use: the first m-line's, or that of
        /// the m-line a BUNDLE group has its transport from. Our offer may be ahead of the answer to it.
        /// </summary>
        private bool IsForTransport(RTCIceCandidateInit candidate) =>
            candidate.sdpMLineIndex == 0 ||
            candidate.sdpMLineIndex == GetTransportMLineIndex(RemoteDescription) ||
            candidate.sdpMLineIndex == GetTransportMLineIndex(_pendingLocalDescription?.sdp);

        /// <summary>
        /// Raises <see cref="onicecandidate"/> with the m-line the BUNDLE group has its transport from: a browser has no
        /// use for a candidate for one that's been stopped.
        /// </summary>
        private void RaiseIceCandidate(RTCIceCandidate candidate)
        {
            var description = _pendingLocalDescription?.sdp ?? _currentLocalDescription?.sdp;
            int index = GetTransportMLineIndex(description);

            _onIceCandidate?.Invoke(index == 0 || candidate == null ? candidate : candidate.ForMLine(description.Media[index].MediaID, (ushort)index));
        }
    }
}
