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

        /// <summary>
        /// Raised on the receive thread if the DTLS transport fails, for example with a fatal alert from the remote
        /// party. Nothing more can be received or sent on it.
        /// </summary>
        internal event Action<Exception> OnReceiveFailed;

        private volatile bool _isStarted;
        private volatile bool _isClosed;

        /// <summary>
        /// Set to end the receive thread. It's separate from <see cref="_isClosed"/> as the DTLS transport still has to be
        /// read once SCTP has finished with it.
        /// </summary>
        private volatile bool _isReceiveStopped;

        /// <summary>
        /// True once SCTP has been started. The receive thread can be running before that, see <see cref="StartReceiving"/>.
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
            SetState(RTCSctpTransportState.Closed);

            RTCSctpAssociation = new RTCPeerSctpAssociation(this, sourcePort, destinationPort, dtlsPort);
            RTCSctpAssociation.OnAssociationStateChanged += OnAssociationStateChanged;
            RTCSctpAssociation.OnAbortReceived += OnAssociationAbortReceived;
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
        /// Starts SCTP on the DTLS transport, and the receive thread if it isn't running already.
        /// </summary>
        public void Start(DatagramTransport dtlsTransport, bool isDtlsClient)
        {
            if (!_isStarted)
            {
                // Set first: the receive thread discards packets until it is, and the remote party's INIT may be
                // waiting already.
                _isStarted = true;
                StartReceiving(dtlsTransport, isDtlsClient);
            }
        }

        /// <summary>
        /// Starts the receive thread without starting SCTP. Packets are read and discarded until
        /// <see cref="Start"/> is called.
        /// </summary>
        /// <remarks>
        /// The receive thread is the only reader the DTLS transport has once the handshake is complete. It has to be
        /// read whether or not there's an SCTP association on it: that's how an alert, such as the close_notify that
        /// ends the session, is noticed, and unread datagrams would otherwise be left to build up.
        /// </remarks>
        internal void StartReceiving(DatagramTransport dtlsTransport, bool isDtlsClient)
        {
            lock (_lock)
            {
                if (_receiveThread == null && !_isReceiveStopped)
                {
                    transport = dtlsTransport ?? throw new ArgumentNullException(nameof(dtlsTransport));
                    IsDtlsClient = isDtlsClient;

                    _receiveThread = new Thread(DoReceive);
                    _receiveThread.Name = $"{THREAD_NAME_PREFIX}{RTCSctpAssociation.ID}";
                    _receiveThread.IsBackground = true;
                    _receiveThread.Start();
                }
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
            RTCSctpAssociation.Init();
        }

        /// <summary>
        /// Closes the SCTP association and stops the receive thread.
        /// </summary>
        public void Close()
        {
            _isReceiveStopped = true;
            CloseAssociation();
        }

        /// <summary>
        /// Closes the SCTP association and leaves the receive thread reading the DTLS transport, for a peer
        /// connection that carries on without data channels.
        /// </summary>
        internal void CloseAssociation()
        {
            lock (_lock)
            {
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
        /// (W3C WebRTC section 6.1.2). The DTLS transport stays up, and what arrives on it is discarded.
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
            }
            else if (associationState == SctpAssociationState.Closed)
            {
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
        /// <remarks>
        /// It runs for as long as the DTLS transport does. Without an association to give them to, before SCTP is
        /// started and after it has closed, packets are discarded.
        /// </remarks>
        private void DoReceive()
        {
            byte[] recvBuffer = new byte[SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW];
            bool isSctpFailed = false;
            Exception receiveFailure = null;

            while (!_isReceiveStopped)
            {
                bool isDiscarding = _isClosed || isSctpFailed;
                int bytesRead;

                if (isDiscarding)
                {
                    // Closed by this end, rather than with the association.
                    SetClosedIfRequired();
                }

                try
                {
                    // Times out by design, so that a close is noticed.
                    bytesRead = transport.Receive(recvBuffer, 0, recvBuffer.Length, RECEIVE_TIMEOUT_MILLISECONDS);
                }
                catch (Exception excp)
                {
                    // BouncyCastle has failed the DTLS connection, on a fatal alert for one.
                    logger.LogError(excp, "SCTP fatal error receiving from the DTLS transport. {ErrorMessage}", excp.Message);
                    receiveFailure = excp;
                    break;
                }

                if (bytesRead <= 0 || isDiscarding || !_isStarted)
                {
                    continue;
                }

                try
                {
                    ProcessPacket(recvBuffer, bytesRead);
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
                    // than as an ApplicationException, and the generic handler below would end SCTP for good.
                    // A single bad packet from the remote party must not cost the association, so drop it and
                    // carry on. Anything that genuinely leaves the transport unusable will fail again on the
                    // next iteration through the DTLS receive.
                    logger.LogWarning(parseExcp, "SCTP error parsing packet received on RTCSctpTransport, packet dropped. {Message}", parseExcp.Message);
                }
                catch (Exception excp)
                {
                    // The end of SCTP, but not of the DTLS transport, which still has to be read.
                    logger.LogError(excp, "SCTP fatal error processing RTCSctpTransport receive. {ErrorMessage}", excp.Message);
                    isSctpFailed = true;
                }
            }

            if (!_isClosed && _isStarted)
            {
                logger.LogWarning("SCTP association {ID} receive thread stopped.", RTCSctpAssociation.ID);
            }

            SetClosedIfRequired();

            if (receiveFailure != null && !_isReceiveStopped)
            {
                try
                {
                    OnReceiveFailed?.Invoke(receiveFailure);
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception handling a DTLS transport failure. {ErrorMessage}", excp.Message);
                }
            }
        }

        /// <summary>
        /// Moves the transport to the closed state if it didn't get there with the association.
        /// </summary>
        /// <remarks>
        /// This raises the application's data channel close events. An exception from one must not end the receive
        /// thread, or the process.
        /// </remarks>
        private void SetClosedIfRequired()
        {
            if (state != RTCSctpTransportState.Closed)
            {
                try
                {
                    SetState(RTCSctpTransportState.Closed);
                }
                catch (Exception excp)
                {
                    logger.LogError(excp, "Exception handling the SCTP transport closing. {ErrorMessage}", excp.Message);
                }
            }
        }

        /// <summary>
        /// Processes an SCTP packet received on the DTLS transport.
        /// </summary>
        /// <param name="recvBuffer">The receive buffer, which is reused.</param>
        /// <param name="bytesRead">The length of the packet at the start of it.</param>
        private void ProcessPacket(byte[] recvBuffer, int bytesRead)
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
                    var initChunk = (SctpInitChunk)pkt.Chunks.First(x => x.KnownType == SctpChunkType.INIT);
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
