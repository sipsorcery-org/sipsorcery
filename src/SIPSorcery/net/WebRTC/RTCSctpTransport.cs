//-----------------------------------------------------------------------------
// Filename: RTCSctpTransport.cs
//
// Description: Represents a DTLS based transport for sending and receiving
// SCTP packets. This transport in turn forms the base for WebRTC data
// channels.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Mar 2021	Aaron Clauson	Created.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using Microsoft.Extensions.Logging;
using Org.BouncyCastle.Tls;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    public enum RTCSctpTransportState
    {
        Connecting,
        Connected,
        Closed
    };

    /// <summary>
    /// Represents an SCTP transport that uses a DTLS transport.
    /// </summary>
    /// <remarks>
    /// DTLS encapsulation of SCTP: 
    /// https://tools.ietf.org/html/rfc8261
    /// 
    /// WebRTC API RTCSctpTransport Interface definition:
    /// https://www.w3.org/TR/webrtc/#webidl-1410933428
    /// </remarks>
    public class RTCSctpTransport : SctpTransport
    {
        private const string THREAD_NAME_PREFIX = "rtcsctprecv-";

        /// <summary>
        /// The DTLS transport has no mechanism to cancel a pending receive. The workaround is
        /// to set a timeout on each receive call.
        /// </summary>
        private const int RECEIVE_TIMEOUT_MILLISECONDS = 1000;

        /// <summary>
        /// How often to look for the DTLS transport that takes the place of one that has closed.
        /// </summary>
        private const int REPLACED_TRANSPORT_WAIT_MILLISECONDS = 20;

        /// <summary>
        /// The default maximum size of payload that can be sent on a data channel.
        /// </summary>
        /// <remarks>
        /// https://www.w3.org/TR/webrtc/#sctp-transport-update-mms
        /// </remarks>
        internal const uint SCTP_DEFAULT_MAX_MESSAGE_SIZE = 262144;

        /// <summary>
        /// The size a remote peer accepts when its SDP has no "max-message-size" attribute (RFC 8841 Section 6).
        /// </summary>
        internal const uint SCTP_REMOTE_DEFAULT_MAX_MESSAGE_SIZE = 65536;

        /// <summary>
        /// The largest message the remote peer accepts. It is the local limit until a remote description is applied.
        /// </summary>
        private uint _remoteMaxMessageSize = SCTP_DEFAULT_MAX_MESSAGE_SIZE;

        private static readonly ILogger logger = LogFactory.CreateLogger<RTCSctpTransport>();

        /// <summary>
        /// The SCTP ports are redundant for a DTLS transport. There will only ever be one
        /// SCTP association so the SCTP ports do not need to be used for end point matching.
        /// </summary>
        public override bool IsPortAgnostic => true;

        /// <summary>
        /// The transport over which all SCTP packets for data channels 
        /// will be sent and received.
        /// </summary>
        public DatagramTransport transport { get; private set; }

        /// <summary>
        /// Indicates the role of this peer in the DTLS connection. This influences
        /// the selection of stream ID's for SCTP messages.
        /// </summary>
        public bool IsDtlsClient { get; private set; }

        /// <summary>
        /// The current state of the SCTP transport.
        /// </summary>
        public RTCSctpTransportState state { get; private set; }

        /// <summary>
        /// The maximum size of data that can be passed to RTCDataChannel's send() method. It is the smaller
        /// of the local limit and the limit the remote peer set in its SDP.
        /// </summary>
        /// <remarks>
        /// See https://www.w3.org/TR/webrtc/#sctp-transport-update-mms.
        /// </remarks>
        public uint maxMessageSize => Math.Min(SCTP_DEFAULT_MAX_MESSAGE_SIZE, _remoteMaxMessageSize);

        /// <summary>
        /// The maximum number of data channel's that can be used simultaneously (where each
        /// data channel is a stream on the same SCTP association).
        /// </summary>
        public readonly ushort maxChannels;

        public RTCPeerSctpAssociation RTCSctpAssociation { get; private set; }

        /// <summary>
        /// Event for notifications about changes to the SCTP transport state.
        /// </summary>
        public event Action<RTCSctpTransportState> OnStateChanged;

        private readonly int _dtlsPort;

        private bool _isStarted;
        private volatile bool _isClosed;

        /// <summary>
        /// Set by <see cref="Close"/>, which ends the receive thread. The association ending doesn't: what reads SCTP
        /// from the DTLS transport is what reads its alerts, and the remote peer's close_notify is still to come.
        /// </summary>
        private volatile bool _isStopped;

        /// <summary>
        /// Set while there's a new association with no transport for it yet, the remote peer having replaced its own.
        /// </summary>
        private volatile bool _isAwaitingTransport;

        /// <summary>
        /// True from the association being replaced until the new one is established. The data channels stay open, and
        /// what's sent on them is queued.
        /// </summary>
        internal bool IsReestablishing { get; private set; }

        /// <summary>
        /// Asked on an ABORT from the remote party, whether it's from a remote peer that is replacing its transport. If
        /// so there's a new association, as from <see cref="ReplaceAssociation"/>, and the transport doesn't close.
        /// </summary>
        internal Func<bool> IsAbortForReplacement { get; set; }

        /// <summary>
        /// True once the receive thread has been started.
        /// </summary>
        internal bool IsStarted => _isStarted;

        /// <summary>
        /// True once the transport has been closed. A closed transport can't be started again.
        /// </summary>
        internal bool IsClosed => _isClosed;

        /// <summary>
        /// True if the association was ended by an ABORT from the remote party. The transport then closed with an
        /// error (W3C WebRTC section 6.2.5).
        /// </summary>
        internal bool IsAbortedByRemote { get; private set; }

        /// <summary>
        /// The reason the remote party's ABORT gave, if it gave one.
        /// </summary>
        internal string RemoteAbortReason { get; private set; }

        private Thread _receiveThread;
        private readonly object _lock = new object();

        /// <summary>
        /// Creates a new SCTP transport that runs on top of an established DTLS connection.
        /// </summary>
        /// <param name="sourcePort">The SCTP source port.</param>
        /// <param name="destinationPort">The SCTP destination port.</param>
        /// <param name="dtlsPort">Optional. The local UDP port being used for the DTLS connection. This
        /// will be set on the SCTP association to aid in diagnostics.</param>
        public RTCSctpTransport(ushort sourcePort, ushort destinationPort, int dtlsPort)
        {
            _dtlsPort = dtlsPort;

            SetState(RTCSctpTransportState.Closed);

            RTCSctpAssociation = NewAssociation(sourcePort, destinationPort);
        }

        private RTCPeerSctpAssociation NewAssociation(ushort sourcePort, ushort destinationPort)
        {
            var association = new RTCPeerSctpAssociation(this, sourcePort, destinationPort, _dtlsPort);
            association.OnAssociationStateChanged += state =>
            {
                // One that has been replaced says nothing about the transport.
                if (ReferenceEquals(association, RTCSctpAssociation))
                {
                    OnAssociationStateChanged(state);
                }
            };
            association.OnAbortReceived += reason =>
            {
                if (ReferenceEquals(association, RTCSctpAssociation))
                {
                    OnAssociationAbortReceived(reason);
                }
            };
            return association;
        }

        /// <summary>
        /// Attempts to update the SCTP source port the association managed by this transport will use.
        /// </summary>
        /// <param name="port">The updated source port.</param>
        public void UpdateSourcePort(ushort port)
        {
            if (state != RTCSctpTransportState.Closed)
            {
                logger.LogWarning("SCTP source port cannot be updated when the transport is in state {State}.", state);
            }
            else
            {
                RTCSctpAssociation.UpdateSourcePort(port);
            }
        }

        /// <summary>
        /// Attempts to update the SCTP destination port the association managed by this transport will use.
        /// </summary>
        /// <param name="port">The updated destination port.</param>
        public void UpdateDestinationPort(ushort port)
        {
            if (state != RTCSctpTransportState.Closed)
            {
                logger.LogWarning("SCTP destination port cannot be updated when the transport is in state {State}.", state);
            }
            else
            {
                RTCSctpAssociation.UpdateDestinationPort(port);
            }
        }

        /// <summary>
        /// Sets the largest message the remote peer accepts from the "max-message-size" attribute in its SDP,
        /// as per https://www.w3.org/TR/webrtc/#sctp-transport-update-mms.
        /// </summary>
        /// <param name="hasAttribute">True if the remote SDP had the attribute. If not, 64 KiB applies.</param>
        /// <param name="remoteMaxMessageSize">The attribute value. Zero means the remote peer has no limit.</param>
        internal void UpdateRemoteMaxMessageSize(bool hasAttribute, long remoteMaxMessageSize)
        {
            if (!hasAttribute)
            {
                _remoteMaxMessageSize = SCTP_REMOTE_DEFAULT_MAX_MESSAGE_SIZE;
            }
            else if (remoteMaxMessageSize <= 0 || remoteMaxMessageSize > SCTP_DEFAULT_MAX_MESSAGE_SIZE)
            {
                _remoteMaxMessageSize = SCTP_DEFAULT_MAX_MESSAGE_SIZE;
            }
            else
            {
                _remoteMaxMessageSize = (uint)remoteMaxMessageSize;
            }
        }

        /// <summary>
        /// Starts the SCTP transport receive thread.
        /// </summary>
        public void Start(DatagramTransport dtlsTransport, bool isDtlsClient)
        {
            if (!_isStarted)
            {
                _isStarted = true;

                transport = dtlsTransport;
                IsDtlsClient = isDtlsClient;

                _receiveThread = new Thread(DoReceive);
                _receiveThread.Name = $"{THREAD_NAME_PREFIX}{RTCSctpAssociation.ID}";
                _receiveThread.IsBackground = true;
                _receiveThread.Start();
            }
        }

        /// <summary>
        /// Puts a new association in place of the one that ended with the remote peer's DTLS association, for the data
        /// channels to carry on over. It waits for <see cref="ReplaceTransport"/>. What the old one hadn't delivered is
        /// lost, as it is by the browser.
        /// </summary>
        /// <remarks>
        /// RFC 8841 section 10.5 has the association unaffected by a new DTLS one, but Chrome aborts its own and starts
        /// another. To a remote peer that kept its association, the INIT of ours is a restart (RFC 9260 section 5.2.2).
        /// </remarks>
        internal void ReplaceAssociation()
        {
            SctpAssociation replaced;

            lock (_lock)
            {
                if (!_isStarted || _isStopped || _isAwaitingTransport)
                {
                    return;
                }

                replaced = RTCSctpAssociation;
                var association = NewAssociation(replaced.SourcePort, replaced.DestinationPort);
                association.QueuesUntilEstablished = true;
                _isAwaitingTransport = true;
                IsReestablishing = true;
                RTCSctpAssociation = association;
                _isClosed = false;
            }

            replaced.Abandon();

            if (state != RTCSctpTransportState.Closed)
            {
                SetState(RTCSctpTransportState.Connecting);
            }
        }

        /// <summary>
        /// Moves the association from <see cref="ReplaceAssociation"/> to the DTLS transport that replaces the one it
        /// was waiting to. The receive thread changes over when its read of the old one ends; what the new one has
        /// received by then is waiting for it.
        /// </summary>
        internal void ReplaceTransport(DatagramTransport dtlsTransport)
        {
            lock (_lock)
            {
                transport = dtlsTransport;
                IsAbortedByRemote = false;
                RemoteAbortReason = null;
                _isAwaitingTransport = false;
            }
        }

        /// <summary>
        /// Attempts to create and initialise a new SCTP association with the remote party.
        /// </summary>
        /// <remarks>
        /// The transport becomes connecting when the association sends its INIT. The remote party may have set
        /// the association up already with an INIT of its own, on the receive thread, and then the transport
        /// stays connected.
        /// </remarks>
        public void Associate()
        {
            if (_isAwaitingTransport)
            {
                logger.LogDebug("SCTP association will be initialised when the remote peer's new transport has connected.");
                return;
            }

            RTCSctpAssociation.Init();
        }

        /// <summary>
        /// Closes the SCTP association and stops the receive thread.
        /// </summary>
        public void Close()
        {
            lock (_lock)
            {
                _isStopped = true;

                if (!_isClosed)
                {
                    if (state == RTCSctpTransportState.Connected)
                    {
                        RTCSctpAssociation?.Shutdown();
                    }
                    else
                    {
                        // If not connected (e.g. still in Connecting state), Shutdown() won't be called
                        // which means the data sender thread won't be stopped. Abort ensures cleanup.
                        RTCSctpAssociation?.Abort(new SctpErrorUserInitiatedAbort { AbortReason = "SCTP transport closing." });
                    }
                    _isClosed = true;
                }
            }
        }

        /// <summary>
        /// Event handler to coordinate changes to the SCTP association state with the overall
        /// SCTP transport state.
        /// </summary>
        /// <param name="associationState">The state of the SCTP association.</param>
        /// <remarks>
        /// The association only returns to the closed state when it ends: by an ABORT, received or sent, at the end
        /// of a shutdown, or when it can't be set up. It can't be set up again, so the transport closes with it
        /// (W3C WebRTC section 6.1.2), unless the remote peer is replacing its transport.
        /// </remarks>
        private void OnAssociationStateChanged(SctpAssociationState associationState)
        {
            if (associationState == SctpAssociationState.CookieWait)
            {
                SetState(RTCSctpTransportState.Connecting);
            }
            else if (associationState == SctpAssociationState.Established)
            {
                SetState(RTCSctpTransportState.Connected);
                IsReestablishing = false;
            }
            else if (associationState == SctpAssociationState.Closed && IsAbortedByRemote && !_isStopped && IsAbortForReplacement?.Invoke() == true)
            {
                logger.LogDebug("SCTP association ended with the transport the remote peer is replacing, another will take its place.");
                ReplaceAssociation();
            }
            else if (associationState == SctpAssociationState.Closed)
            {
                IsReestablishing = false;
                _isClosed = true;
                SetState(RTCSctpTransportState.Closed);
            }
        }

        /// <summary>
        /// Event handler for an ABORT from the remote party. It comes just before the association closes.
        /// </summary>
        /// <param name="reason">The reason the ABORT gave, if any.</param>
        private void OnAssociationAbortReceived(string reason)
        {
            RemoteAbortReason = reason;
            IsAbortedByRemote = true;
        }

        /// <summary>
        /// Sets the state for the SCTP transport.
        /// </summary>
        /// <param name="newState">The new state to set.</param>
        private void SetState(RTCSctpTransportState newState)
        {
            state = newState;
            OnStateChanged?.Invoke(state);
        }

        /// <summary>
        /// Gets a cookie to send in an INIT ACK chunk. This SCTP
        /// transport for a WebRTC peer connection needs to use the same
        /// local tag and TSN in every chunk as only a single association
        /// is ever maintained.
        /// </summary>
        protected override SctpTransportCookie GetInitAckCookie(
            ushort sourcePort,
            ushort destinationPort,
            uint remoteTag,
            uint remoteTSN,
            uint remoteARwnd,
            string remoteEndPoint,
            int lifeTimeExtension = 0)
        {
            var cookie = new SctpTransportCookie
            {
                SourcePort = sourcePort,
                DestinationPort = destinationPort,
                RemoteTag = remoteTag,
                RemoteTSN = remoteTSN,
                RemoteARwnd = remoteARwnd,
                RemoteEndPoint = remoteEndPoint,
                Tag = RTCSctpAssociation.VerificationTag,
                TSN = RTCSctpAssociation.TSN,
                ARwnd = SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW,
                CreatedAt = DateTime.UtcNow,
                Lifetime = DEFAULT_COOKIE_LIFETIME_SECONDS + lifeTimeExtension,
                HMAC = null
            };

            return cookie;
        }

        /// <summary>
        /// This method runs on a dedicated thread to listen for incoming SCTP
        /// packets on the DTLS transport.
        /// </summary>
        private void DoReceive(object state)
        {
            byte[] recvBuffer = new byte[SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW];

            while (!_isStopped)
            {
                try
                {
                    int bytesRead = transport.Receive(recvBuffer, 0, recvBuffer.Length, RECEIVE_TIMEOUT_MILLISECONDS);

                    if (bytesRead == DtlsSrtpTransport.DTLS_RETRANSMISSION_CODE)
                    {
                        // Timed out waiting for a packet, this is by design and the receive attempt should
                        // be retired.
                        continue;
                    }
                    else if (bytesRead > 0)
                    {
                        // Parse an exact-length copy of the packet rather than the reused receive buffer.
                        // The chunk parsers check their reads against the length each chunk declares, but
                        // should one ever miss a check, reading past the end of the packet then fails as a
                        // dropped packet instead of quietly picking up bytes earlier packets left behind.
                        var packetBuffer = recvBuffer.AsSpan(0, bytesRead).ToArray();

                        if (!SctpPacket.VerifyChecksum(packetBuffer, 0, packetBuffer.Length))
                        {
                            logger.LogWarning("SCTP packet received on DTLS transport dropped due to invalid checksum.");
                        }
                        else
                        {
                            var pkt = SctpPacket.Parse(packetBuffer, 0, packetBuffer.Length);

                            if (pkt.Chunks.Any(x => x.KnownType == SctpChunkType.INIT))
                            {
                                var initChunk = pkt.Chunks.First(x => x.KnownType == SctpChunkType.INIT) as SctpInitChunk;
                                logger.LogDebug("SCTP INIT packet received, initial tag {InitiateTag}, initial TSN {InitialTSN}.", initChunk.InitiateTag, initChunk.InitialTSN);

                                GotInit(pkt, null);
                            }
                            else if (pkt.Chunks.Any(x => x.KnownType == SctpChunkType.COOKIE_ECHO))
                            {
                                // The COOKIE ECHO chunk is the 3rd step in the SCTP handshake when the remote party has
                                // requested a new association be created.
                                var cookie = base.GetCookie(pkt);

                                if (cookie.IsEmpty())
                                {
                                    logger.LogWarning("SCTP error acquiring handshake cookie from COOKIE ECHO chunk.");
                                }
                                else
                                {
                                    RTCSctpAssociation.GotCookie(cookie);

                                    if (pkt.Chunks.Count() > 1)
                                    {
                                        // There could be DATA chunks after the COOKIE ECHO chunk.
                                        RTCSctpAssociation.OnPacketReceived(pkt);
                                    }
                                }
                            }
                            else
                            {
                                RTCSctpAssociation.OnPacketReceived(pkt);
                            }
                        }
                    }
                    else if (_isStopped)
                    {
                        // The DTLS transport has been closed or is no longer available.
                        logger.LogWarning("SCTP the RTCSctpTransport DTLS transport returned an error.");
                        break;
                    }
                }
                catch (Exception excp) when (_isAwaitingTransport)
                {
                    // The replaced DTLS transport has closed, and the one to read next isn't connected yet.
                    logger.LogDebug("SCTP receive ended on the DTLS transport the remote peer replaced. {Message}", excp.Message);
                    Thread.Sleep(REPLACED_TRANSPORT_WAIT_MILLISECONDS);
                }
                catch (ApplicationException appExcp)
                {
                    // Treat application exceptions as recoverable, things like SCTP packet parse failures.
                    logger.LogWarning("SCTP error processing RTCSctpTransport receive. {Message}", appExcp.Message);
                }
                catch (Exception parseExcp) when (parseExcp is IndexOutOfRangeException || parseExcp is ArgumentException)
                {
                    // Defence in depth for the same class of failure. Malformed input reaching a parser that
                    // indexes the receive buffer without its own length check surfaces as one of these rather
                    // than as an ApplicationException, and the generic handler below would break out of the
                    // loop and end the receive thread for good. A single bad packet from the remote party must
                    // not cost the association, so drop it and carry on. Anything that genuinely leaves the
                    // transport unusable will fail again on the next iteration through the socket or DTLS
                    // exception paths.
                    logger.LogWarning(parseExcp, "SCTP error parsing packet received on RTCSctpTransport, packet dropped. {Message}", parseExcp.Message);
                }
                catch (TlsFatalAlert alert) when (alert.InnerException is SocketException)
                {
                    var sockExcp = alert.InnerException as SocketException;
                    logger.LogWarning(sockExcp, "SCTP RTCSctpTransport receive socket failure {SocketErrorCode}.", sockExcp.SocketErrorCode);
                    break;
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "SCTP fatal error processing RTCSctpTransport receive. {ErrorMessage}", excp.Message);
                    break;
                }
            }

            if (!_isStopped)
            {
                logger.LogWarning("SCTP association {ID} receive thread stopped.", RTCSctpAssociation.ID);
            }

            if (this.state != RTCSctpTransportState.Closed)
            {
                // Not already closed with the association.
                SetState(RTCSctpTransportState.Closed);
            }
        }

        /// <summary>
        /// This method is called by the SCTP association when it wants to send an SCTP packet
        /// to the remote party.
        /// </summary>
        /// <param name="associationID">Not used for the DTLS transport.</param>
        /// <param name="buffer">The buffer containing the data to send.</param>
        /// <param name="offset">The position in the buffer to send from.</param>
        /// <param name="length">The number of bytes to send.</param>
        public override void Send(string associationID, byte[] buffer, int offset, int length)
        {
            // This is an SCTP packet, not a data channel message, so the remote peer's message size limit does not apply.
            if (length > SCTP_DEFAULT_MAX_MESSAGE_SIZE)
            {
                throw new ApplicationException($"RTCSctpTransport was requested to send data of length {length}  that exceeded the maximum allowed message size of {SCTP_DEFAULT_MAX_MESSAGE_SIZE}.");
            }

            if (!_isClosed)
            {
                lock (_lock)
                {
                    if (!_isClosed)
                    {
                        transport.Send(buffer, offset, length);
                    }
                }
            }
        }
    }
}
