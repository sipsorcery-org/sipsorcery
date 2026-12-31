//-----------------------------------------------------------------------------
// Filename: SctpAssociation.cs
//
// Description: Represents an SCTP Association.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// Cam Newnham (camnewnham@gmail.com)
// George Hazboun (georgehazboun925@gmail.com)
// 
// History:
// 20 Mar 2021	Aaron Clauson	Created, Dublin, Ireland.
// 29 Mar 2022  Cam Newnham     Added support for PR-SCTP
// 30 Nov 2026  George Hazboun  PR-SCTP negotiation and FORWARD TSN receipt.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    public enum SctpAssociationState
    {
        Closed,
        CookieWait,
        CookieEchoed,
        Established,
        ShutdownPending,
        ShutdownSent,
        ShutdownReceived,
        ShutdownAckSent
    }

    /// <summary>
    /// Represents the current status of an SCTP association.
    /// </summary>
    /// <remarks>
    /// The address list items have not been included due to the assumption
    /// they are not relevant for SCTP encapsulated in UDP.
    /// The status data is defined on page 115 of the SCTP RFC
    /// https://tools.ietf.org/html/rfc4960#page-115.
    /// </remarks>
    public struct SctpStatus
    {
        public SctpAssociationState AssociationConnectionState;
        public int ReceiverWindowSize;
        public int CongestionWindowSizes;
        public int UnacknowledgedChunksCount;
        public int PendingReceiptChunksCount;
    }

    /// <summary>
    /// An SCTP association represents an established connection between two SCTP endpoints.
    /// This class also represents the Transmission Control Block (TCB) referred to in RFC4960.
    /// </summary>
    public class SctpAssociation
    {
        public const uint DEFAULT_ADVERTISED_RECEIVE_WINDOW = 262144U;
        public const int DEFAULT_NUMBER_OUTBOUND_STREAMS = 65535;
        public const int DEFAULT_NUMBER_INBOUND_STREAMS = 65535;
        /// <summary>
        /// The T bit in the flags of an ABORT or SHUTDOWN COMPLETE chunk: the verification tag is the sender's own.
        /// </summary>
        private const byte CHUNK_TBIT_FLAG = 0x01;

        /// <summary>
        /// Length of time to wait for the INIT ACK response after sending an INIT.
        /// </summary>
        private const int T1_INIT_TIMER_MILLISECONDS = 1000;

        private const int MAX_INIT_RETRANSMITS = 3;

        /// <summary>
        /// Length of time to wait for the COOKIE ACK response after sending a COOKIE ECHO.
        /// </summary>
        private const int T1_COOKIE_TIMER_MILLISECONDS = 1000;

        private const int MAX_COOKIE_ECHO_RETRANSMITS = 3;

        private static ILogger logger = LogFactory.CreateLogger<SctpAssociation>();

        SctpTransport _sctpTransport;
        private ushort _sctpSourcePort;
        private ushort _sctpDestinationPort;
        private ushort _defaultMTU;
        private ushort _numberOutboundStreams;
        private ushort _numberInboundStreams;
        private bool _wasAborted;
        private bool _wasShutdown;
        private bool _initialisationFailed;
        private int _initRetransmits;
        private int _cookieEchoRetransmits;

        /// <summary>
        /// Handles logic for DATA chunk receives (fragmentation, in order delivery etc).
        /// </summary>
        private SctpDataReceiver _dataReceiver;

        /// <summary>
        /// Handles logic for sending DATA chunks (retransmits, windows management etc).
        /// </summary>
        internal SctpDataSender _dataSender;

        /// <summary>
        /// T1 init timer to monitor an INIT request sent to a remote peer.
        /// </summary>
        /// <remarks>
        /// https://tools.ietf.org/html/rfc4960#section-5.1 (section A)
        /// </remarks>
        private Timer _t1Init;

        /// <summary>
        /// T1 init timer to monitor an COOKIE ECHO request sent to a remote peer.
        /// </summary>
        /// <remarks>
        /// https://tools.ietf.org/html/rfc4960#section-5.1 (section C)
        /// </remarks>
        private Timer _t1Cookie;

        /// <summary>
        /// Serialises the steps that set the association up, which happen on different threads: the INIT this end
        /// sends (on the application's thread, or the DTLS handshake's), the remote party's INIT ACK and COOKIE ECHO
        /// (on the transport's receive thread) and the T1 timers. Without it a COOKIE ECHO that established the
        /// association between <see cref="Init"/> finding it closed and setting COOKIE-WAIT was undone, and a timer
        /// that fired as the association was established could still close it.
        /// </summary>
        private readonly object _setupLock = new object();

        /// <summary>
        /// The total size (in bytes) of outgoing user data queued in the <see cref="SctpDataSender"/>.
        /// </summary>
        public ulong SendBufferedAmount => _dataSender?.BufferedAmount ?? 0;

        public uint VerificationTag { get; private set; }

        /// <summary>
        /// Transaction Sequence Number (TSN). A monotonically increasing number that must be
        /// included in every DATA chunk.
        /// </summary>
        public uint TSN => _dataSender.TSN;

        /// <summary>
        /// True if partially reliable messages can be abandoned on this association, which needs
        /// the peer to have advertised FORWARD TSN support during set up (RFC3758 4.2).
        /// </summary>
        public bool SupportsPartialReliability => _dataSender?.PeerSupportsForwardTsn ?? false;

        /// <summary>
        /// A unique ID for this association. The ID is not part of the SCTP protocol. It
        /// is provided as a convenience measure in case a transport of application needs
        /// to keep track of multiple associations.
        /// </summary>
        public readonly string ID;

        /// <summary>
        /// Advertised Receiver Window Credit. This value represents the dedicated 
        /// buffer space, in number of bytes, that will be used for the receive buffer 
        /// for this association.
        /// </summary>
        public uint ARwnd { get; private set; }

        private uint _remoteVerificationTag;
        private uint _remoteInitialTSN;

        /// <summary>
        /// The remote destination end point for this association. The underlying transport
        /// will supply this field if it is needed (the UDP encapsulation transport needs it,
        /// the DTSL transport does not).
        /// </summary>
        public IPEndPoint Destination { get; private set; }

        /// <summary>
        /// Indicates the current connection state of the association.
        /// </summary>
        public SctpAssociationState State { get; private set; }

        /// <summary>
        /// Event to notify application that the association state has changed.
        /// </summary>
        public event Action<SctpAssociationState> OnAssociationStateChanged;

        /// <summary>
        /// Event to notify application that user data is available.
        /// </summary>
        public event Action<SctpDataFrame> OnData;

        /// <summary>
        /// Event to notify the application that the remote party aborted this
        /// association.
        /// </summary>
        public event Action<string> OnAbortReceived;

        /// <summary>
        /// Event to notify the application that an error occurred that caused
        /// the association to be aborted locally.
        /// </summary>
        public event Action<string> OnAborted;

        /// <summary>
        /// Create a new SCTP association instance where the INIT will be generated
        /// from this end of the connection.
        /// </summary>
        /// <param name="sctpTransport">The transport layer doing the actual sending and receiving of
        /// packets, e.g. UDP, DTLS, raw sockets etc.</param>
        /// <param name="destination">Optional. The remote destination end point for this association.
        /// Some transports, such as DTLS, are already established and do not use this parameter.</param>
        /// <param name="sctpSourcePort">The source port for the SCTP packet header.</param>
        /// <param name="sctpDestinationPort">The destination port for the SCTP packet header.</param>
        /// <param name="defaultMTU">The default Maximum Transmission Unit (MTU) for the underlying
        /// transport. This determines the maximum size of an SCTP packet that will be used with
        /// the transport.</param>
        /// <param name="localTransportPort">Optional. The local transport (e.g. UDP or DTLS) port being 
        /// used for the underlying SCTP transport. This be set on the SCTP association's ID to aid in 
        /// diagnostics.</param>
        public SctpAssociation(
            SctpTransport sctpTransport,
            IPEndPoint destination,
            ushort sctpSourcePort,
            ushort sctpDestinationPort,
            ushort defaultMTU,
            int localTransportPort,
            ushort numberOutboundStreams = DEFAULT_NUMBER_OUTBOUND_STREAMS,
            ushort numberInboundStreams = DEFAULT_NUMBER_INBOUND_STREAMS)
        {
            _sctpTransport = sctpTransport;
            Destination = destination;
            _sctpSourcePort = sctpSourcePort;
            _sctpDestinationPort = sctpDestinationPort;
            _defaultMTU = defaultMTU;
            _numberOutboundStreams = numberOutboundStreams;
            _numberInboundStreams = numberInboundStreams;
            VerificationTag = Crypto.GetRandomUInt(true);

            ID = $"{sctpSourcePort}:{sctpDestinationPort}:{localTransportPort}";
            ARwnd = DEFAULT_ADVERTISED_RECEIVE_WINDOW;

            _dataReceiver = new SctpDataReceiver(ARwnd, _defaultMTU, 0);
            _dataSender = new SctpDataSender(ID, this.SendChunk, defaultMTU, Crypto.GetRandomUInt(true), DEFAULT_ADVERTISED_RECEIVE_WINDOW, this.SendChunk);

            State = SctpAssociationState.Closed;
        }

        /// <summary>
        /// Create a new SCTP association instance from the cookie that was previously
        /// sent to the remote party in an INIT ACK chunk.
        /// </summary>
        public SctpAssociation(
            SctpTransport sctpTransport,
            SctpTransportCookie cookie,
            int localTransportPort)
        {
            _sctpTransport = sctpTransport;
            ID = $"{cookie.SourcePort}:{cookie.DestinationPort}:{localTransportPort}";
            State = SctpAssociationState.Closed;

            GotCookie(cookie);
        }

        /// <summary>
        /// Attempts to update the association's SCTP source port.
        /// </summary>
        /// <param name="port">The updated source port.</param>
        public void UpdateSourcePort(ushort port)
        {
            if (State != SctpAssociationState.Closed)
            {
                logger.LogWarning("SCTP source port cannot be updated when the association is in state {State}.", State);
            }
            else
            {
                _sctpSourcePort = port;
            }
        }

        /// <summary>
        /// The SCTP destination port, the remote party's port.
        /// </summary>
        internal ushort DestinationPort => _sctpDestinationPort;

        /// <summary>
        /// Attempts to update the association's SCTP destination port.
        /// </summary>
        /// <param name="port">The updated destination port.</param>
        public void UpdateDestinationPort(ushort port)
        {
            if (State != SctpAssociationState.Closed)
            {
                logger.LogWarning("SCTP destination port cannot be updated when the association is in state {State}.", State);
            }
            else
            {
                _sctpDestinationPort = port;
            }
        }

        /// <summary>
        /// Attempts to initialise the association by sending an INIT chunk to the remote peer.
        /// </summary>
        public void Init()
        {
            lock (_setupLock)
            {
                if (_wasAborted || _wasShutdown || _initialisationFailed)
                {
                    logger.LogWarning("SCTP association cannot be initialised after an abort or shutdown.");
                }
                else if (State == SctpAssociationState.Closed)
                {
                    SendInit();
                }
                else
                {
                    logger.LogWarning("SCTP association cannot be initialised in state {State}.", State);
                }
            }
        }

        /// <summary>
        /// Initialises the association state based on the echoed cookie (the cookie that we sent
        /// to the remote party and was then echoed back to us). An association can only be initialised
        /// from a cookie prior to it being used and prior to it ever having entered the established state.
        /// </summary>
        /// <param name="cookie">The echoed cookie that was returned from the remote party.</param>
        /// <remarks>
        /// An association that has sent its own INIT, and is waiting for the INIT ACK (CookieWait) or
        /// for the COOKIE ACK (CookieEchoed), also accepts a cookie. Both ends sent an INIT at about the
        /// same time, and the remote party's COOKIE ECHO carries the tag from this end's INIT: the
        /// association takes the remote party's tag from the cookie, stops its timers, sends a COOKIE ACK
        /// and is established (RFC 9260 5.2.4, action B). It only applies to a transport, such as
        /// <see cref="RTCSctpTransport"/>, that answers an INIT with the association's own tag and TSN.
        /// A cookie with any other tag is for some other association and is discarded.
        /// </remarks>
        public void GotCookie(SctpTransportCookie cookie)
        {
            lock (_setupLock)
            {
                if (_wasAborted || _wasShutdown)
                {
                    logger.LogWarning("SCTP association cannot initialise with a cookie after an abort or shutdown.");
                }
                else if (!(State == SctpAssociationState.Closed ||
                    State == SctpAssociationState.CookieWait ||
                    State == SctpAssociationState.CookieEchoed))
                {
                    throw new ApplicationException($"SCTP association cannot initialise with a cookie in state {State}.");
                }
                else if (State != SctpAssociationState.Closed && cookie.Tag != VerificationTag)
                {
                    logger.LogWarning("SCTP association {ID} in state {State} discarded a COOKIE ECHO for tag {CookieTag}, its own is {VerificationTag}.", ID, State, cookie.Tag, VerificationTag);
                }
                else
                {
                    _sctpSourcePort = cookie.SourcePort;
                    _sctpDestinationPort = cookie.DestinationPort;
                    VerificationTag = cookie.Tag;
                    ARwnd = cookie.ARwnd;
                    Destination = !string.IsNullOrEmpty(cookie.RemoteEndPoint) ?
                        IPSocket.Parse(cookie.RemoteEndPoint) : null;

                    if (_dataReceiver == null)
                    {
                        _dataReceiver = new SctpDataReceiver(ARwnd, _defaultMTU, cookie.RemoteTSN);
                    }

                    if (_dataSender == null)
                    {
                        _dataSender = new SctpDataSender(ID, this.SendChunk, _defaultMTU, cookie.TSN, cookie.RemoteARwnd, this.SendChunk);
                    }

                    InitRemoteProperties(cookie.RemoteTag, cookie.RemoteTSN, cookie.RemoteARwnd, cookie.PeerSupportsForwardTsn);

                    var cookieAckChunk = new SctpChunk(SctpChunkType.COOKIE_ACK);
                    SendChunk(cookieAckChunk);

                    SetState(SctpAssociationState.Established);
                    _dataSender.StartSending();
                    CancelTimers();
                }
            }
        }

        /// <summary>
        /// Sets how long the sender waits for DATA to be acknowledged before it takes it as lost: RTO.Initial, RTO.Min
        /// and RTO.Max of RFC9260 Section 6.3.1. Call it before the association is established.
        /// </summary>
        /// <param name="initialMilliseconds">The timeout until there is a round trip time.</param>
        /// <param name="minimumMilliseconds">The least the timeout calculated from the round trip times can be. RFC9260
        /// recommends 1 second. With less, a loss the peer can't report is noticed sooner, which suits real time data,
        /// but a peer that delays its SACKs for longer (usually 200 ms) causes retransmissions that weren't needed.</param>
        /// <param name="maximumMilliseconds">The most the timeout can be, however often it's doubled because
        /// it expired again.</param>
        public void SetRetransmissionTimeouts(int initialMilliseconds, int minimumMilliseconds, int maximumMilliseconds)
        {
            if (initialMilliseconds <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(initialMilliseconds), "The initial SCTP retransmission timeout must be more than zero.");
            }
            else if (minimumMilliseconds <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(minimumMilliseconds), "The minimum SCTP retransmission timeout must be more than zero.");
            }
            else if (maximumMilliseconds < minimumMilliseconds)
            {
                throw new ArgumentOutOfRangeException(nameof(maximumMilliseconds), "The maximum SCTP retransmission timeout can't be less than the minimum.");
            }

            _dataSender?.SetRetransmissionTimeouts(initialMilliseconds, minimumMilliseconds, maximumMilliseconds);
        }

        /// <summary>
        /// Initialises the association's properties that record the state of the remote party.
        /// </summary>
        internal void InitRemoteProperties(
            uint remoteVerificationTag,
            uint remoteInitialTSN,
            uint remoteARwnd,
            bool peerSupportsForwardTsn)
        {
            _remoteVerificationTag = remoteVerificationTag;
            _remoteInitialTSN = remoteInitialTSN;

            _dataReceiver.SetInitialTSN(remoteInitialTSN);
            _dataSender.SetReceiverWindow(remoteARwnd);

            // This end always advertises FORWARD TSN support so it is usable whenever the peer's is.
            _dataSender.SetPeerSupportsForwardTsn(peerSupportsForwardTsn);

            logger.LogDebug("SCTP association {ID} peer {Support} the FORWARD TSN chunk.", ID, peerSupportsForwardTsn ? "supports" : "does not support");
        }

        /// <summary>
        /// Handles the INIT ACK answering this end's INIT: echoes its cookie and waits for the COOKIE ACK.
        /// </summary>
        /// <param name="initAckChunk">The INIT ACK chunk received from the remote party.</param>
        private void GotInitAck(SctpInitChunk initAckChunk)
        {
            lock (_setupLock)
            {
                if (State != SctpAssociationState.CookieWait)
                {
                    // The remote party's COOKIE ECHO set the association up, or the INIT timed out, while this INIT ACK
                    // was on its way: it's discarded (RFC 9260 5.2.3).
                    return;
                }

                Interlocked.Exchange(ref _t1Init, null)?.Dispose();

                if (initAckChunk.InitiateTag == 0 ||
                    initAckChunk.NumberInboundStreams == 0 ||
                    initAckChunk.NumberOutboundStreams == 0)
                {
                    // Fatal conditions:
                    //  - The Initiate Tag MUST NOT take the value 0. (RFC4960 pg 30).
                    //  - Note: A receiver of an INIT ACK with the OS value set to 0 SHOULD
                    //    destroy the association discarding its TCB. (RFC4960 pg 31).
                    //  - Note: A receiver of an INIT ACK with the MIS value set to 0 SHOULD
                    //    destroy the association discarding its TCB. (RFC4960 pg 31).
                    Abort(new SctpCauseOnlyError(SctpErrorCauseCode.InvalidMandatoryParameter));
                }
                else
                {
                    InitRemoteProperties(initAckChunk.InitiateTag, initAckChunk.InitialTSN, initAckChunk.ARwnd, initAckChunk.ForwardTSNSupported);

                    var cookie = initAckChunk.StateCookie;

                    // The cookie chunk parameter can be changed to a COOKE ECHO CHUNK by changing the first two bytes.
                    // But it's more convenient to create a new chunk.
                    var cookieEchoChunk = new SctpChunk(SctpChunkType.COOKIE_ECHO) { ChunkValue = cookie };
                    var cookieEchoPkt = GetControlPacket(cookieEchoChunk);

                    if (initAckChunk.UnrecognizedPeerParameters.Count > 0)
                    {
                        var errChunk = new SctpErrorChunk();

                        foreach (var unrecognised in initAckChunk.UnrecognizedPeerParameters)
                        {
                            var unrecognisedParams = new SctpErrorUnrecognizedParameters { UnrecognizedParameters = unrecognised.GetBytes() };
                            errChunk.AddErrorCause(unrecognisedParams);
                        }

                        cookieEchoPkt.AddChunk(errChunk);
                    }

                    SendPacket(cookieEchoPkt);
                    SetState(SctpAssociationState.CookieEchoed);

                    var t1Cookie = new Timer(T1CookieTimerExpired, cookieEchoPkt, Timeout.Infinite, Timeout.Infinite);
                    _t1Cookie = t1Cookie;
                    t1Cookie.Change(T1_COOKIE_TIMER_MILLISECONDS, T1_COOKIE_TIMER_MILLISECONDS);
                }
            }
        }

        /// <summary>
        /// Implements the SCTP association state machine.
        /// </summary>
        /// <param name="packet">An SCTP packet received from the remote party.</param>
        /// <remarks>
        /// SCTP Association State Diagram:
        /// https://tools.ietf.org/html/rfc4960#section-4
        /// </remarks>
        internal void OnPacketReceived(SctpPacket packet)
        {
            if (_wasAborted)
            {
                logger.LogWarning("SCTP packet received but association has been aborted, ignoring.");
            }
            else if (packet.Header.VerificationTag != VerificationTag && !IsReflectedTagAccepted(packet))
            {
                logger.LogWarning("SCTP packet dropped due to wrong verification tag, expected {VerificationTag} got {VerificationTagHeader}.", VerificationTag, packet.Header.VerificationTag);
            }
            else if (IsAbortWithOurTagAndTheTBit(packet))
            {
                // RFC 9260 section 8.5.1, rule B: an ABORT with our tag is accepted only with the T bit clear.
                logger.LogWarning("SCTP packet with an ABORT chunk dropped, it has our verification tag and the T bit set.");
            }
            else if (!_sctpTransport.IsPortAgnostic && packet.Header.DestinationPort != _sctpSourcePort)
            {
                logger.LogWarning("SCTP packet dropped due to wrong SCTP destination port, expected {SourcePort} got {DestinationPort}.", _sctpSourcePort, packet.Header.DestinationPort);
            }
            else if (!_sctpTransport.IsPortAgnostic && packet.Header.SourcePort != _sctpDestinationPort)
            {
                logger.LogWarning("SCTP packet dropped due to wrong SCTP source port, expected {DestinationPort} got {SourcePortHeader}.", _sctpDestinationPort, packet.Header.SourcePort);
            }
            else
            {
                foreach (var chunk in packet.Chunks)
                {
                    if (_wasAborted)
                    {
                        // The association ended on an earlier chunk of this packet, an ABORT received or one sent.
                        // Chunks after an ABORT are ignored (RFC 9260 section 3.3.7).
                        break;
                    }

                    var chunkType = (SctpChunkType)chunk.ChunkType;

                    switch (chunkType)
                    {
                        case SctpChunkType.ABORT:
                            GotAbort(chunk as SctpAbortChunk);
                            break;

                        case var _ when chunkType == SctpChunkType.COOKIE_ACK && State != SctpAssociationState.CookieEchoed:
                            // https://tools.ietf.org/html/rfc4960#section-5.2.5
                            // At any state other than COOKIE-ECHOED, an endpoint should silently
                            // discard a received COOKIE ACK chunk.
                            break;

                        case var _ when chunkType == SctpChunkType.COOKIE_ACK && State == SctpAssociationState.CookieEchoed:
                            lock (_setupLock)
                            {
                                if (State == SctpAssociationState.CookieEchoed)
                                {
                                    SetState(SctpAssociationState.Established);
                                    CancelTimers();
                                    _dataSender.StartSending();
                                }
                            }
                            break;

                        case SctpChunkType.COOKIE_ECHO:
                            // In standard operation an SCTP association gets created when the parent transport 
                            // receives a COOKIE ECHO chunk. The association gets initialised from the chunk and 
                            // does not need to process it.
                            // The scenarios in https://tools.ietf.org/html/rfc4960#section-5.2 describe where
                            // an association could receive a COOKIE ECHO.
                            break;

                        case SctpChunkType.DATA:
                            var dataChunk = chunk as SctpDataChunk;

                            if (dataChunk.UserData == null || dataChunk.UserData.Length == 0)
                            {
                                // Fatal condition:
                                // - If an endpoint receives a DATA chunk with no user data (i.e., the
                                //   Length field is set to 16), it MUST send an ABORT with error cause
                                //   set to "No User Data". (RFC4960 pg. 80)
                                Abort(new SctpErrorNoUserData { TSN = (chunk as SctpDataChunk).TSN });
                            }
                            else
                            {
                                logger.LogTrace("SCTP data chunk received on ID {ID} with TSN {TSN}, payload length {PayloadLength}, flags {Flags}.", ID, dataChunk.TSN, dataChunk.UserData.Length, dataChunk.ChunkFlags);

                                // A received data chunk can result in multiple data frames becoming available.
                                // For example if a stream has out of order frames already received and the next
                                // in order frame arrives then all the in order ones will be supplied.
                                var sortedFrames = _dataReceiver.OnDataChunk(dataChunk);

                                var sack = _dataReceiver.GetSackChunk();
                                if (sack != null)
                                {
                                    SendChunk(sack);
                                }

                                foreach (var frame in sortedFrames)
                                {
                                    OnData?.Invoke(frame);
                                }
                            }

                            break;

                        case SctpChunkType.FORWARDTSN:
                            {
                                var forwardTsnChunk = chunk as SctpForwardCumulativeTSNChunk;

                                logger.LogTrace("SCTP FORWARD TSN chunk received on ID {ID} with new cumulative TSN {NewCumulativeTSN}.", ID, forwardTsnChunk.NewCumulativeTSN);

                                var releasedFrames = _dataReceiver.OnForwardTsnChunk(forwardTsnChunk);

                                // RFC3758 3.6: SACK as for a DATA chunk, and also for an out of date FORWARD TSN
                                // since that suggests the previous SACK was lost.
                                var forwardTsnSack = _dataReceiver.GetSackChunk();
                                if (forwardTsnSack != null)
                                {
                                    SendChunk(forwardTsnSack);
                                }

                                foreach (var frame in releasedFrames)
                                {
                                    OnData?.Invoke(frame);
                                }
                            }
                            break;

                        case SctpChunkType.ERROR:
                            var errorChunk = chunk as SctpErrorChunk;
                            foreach (var err in errorChunk.ErrorCauses)
                            {
                                logger.LogWarning("SCTP error {CauseCode}.", err.CauseCode);
                            }
                            break;

                        case SctpChunkType.HEARTBEAT:
                            // The HEARTBEAT ACK sends back the same chunk but with the type changed.
                            chunk.ChunkType = (byte)SctpChunkType.HEARTBEAT_ACK;
                            SendChunk(chunk);
                            break;

                        case var _ when chunkType == SctpChunkType.INIT_ACK && State != SctpAssociationState.CookieWait:
                            // https://tools.ietf.org/html/rfc4960#section-5.2.3
                            // If an INIT ACK is received by an endpoint in any state other than the
                            // COOKIE - WAIT state, the endpoint should discard the INIT ACK chunk.
                            break;

                        case var _ when chunkType == SctpChunkType.INIT_ACK && State == SctpAssociationState.CookieWait:
                            // The parser makes every INIT ACK chunk an SctpInitChunk.
                            if (chunk is SctpInitChunk initAck)
                            {
                                GotInitAck(initAck);
                            }
                            break;

                        case var _ when chunkType == SctpChunkType.INIT_ACK && State != SctpAssociationState.CookieWait:
                            logger.LogWarning("SCTP association received INIT_ACK chunk in wrong state of {State}, ignoring.", State);
                            break;

                        case SctpChunkType.SACK:
                            _dataSender.GotSack(chunk as SctpSackChunk);
                            break;

                        case var _ when chunkType == SctpChunkType.SHUTDOWN && State == SctpAssociationState.Established:
                            // TODO: Check outstanding data chunks.
                            _dataSender?.Close();
                            var shutdownAck = new SctpChunk(SctpChunkType.SHUTDOWN_ACK);
                            SendChunk(shutdownAck);
                            SetState(SctpAssociationState.ShutdownAckSent);
                            break;

                        case var _ when chunkType == SctpChunkType.SHUTDOWN && State == SctpAssociationState.ShutdownSent:
                            // Both ends sent a SHUTDOWN at once, as they do when both close together. RFC 4960
                            // section 9.2: answer theirs with a SHUTDOWN ACK and move to SHUTDOWN-ACK-SENT, then
                            // their SHUTDOWN ACK to ours completes the shutdown (below).
                            SendChunk(new SctpChunk(SctpChunkType.SHUTDOWN_ACK));
                            SetState(SctpAssociationState.ShutdownAckSent);
                            break;

                        case var _ when chunkType == SctpChunkType.SHUTDOWN_ACK &&
                                (State == SctpAssociationState.ShutdownSent || State == SctpAssociationState.ShutdownAckSent):
                            // In SHUTDOWN-ACK-SENT this is the other end's answer to our SHUTDOWN after a
                            // collision, and it ends the shutdown the same way (RFC 4960 section 9.2).
                            SendShutdownComplete();
                            break;

                        case var ct when ct == SctpChunkType.SHUTDOWN_COMPLETE &&
                                (State == SctpAssociationState.ShutdownAckSent || State == SctpAssociationState.ShutdownSent):
                            _wasShutdown = true;
                            SetState(SctpAssociationState.Closed);
                            break;

                        case var ct when ct == SctpChunkType.SHUTDOWN_COMPLETE && State == SctpAssociationState.Closed:
                            // After a collision both ends send a SHUTDOWN COMPLETE, so theirs can arrive once this
                            // end has closed. Discard it silently (RFC 4960 section 8.4, rule 6).
                            break;

                        default:
                            logger.LogWarning("SCTP association no rule for {ChunkType} in state of {State}.", chunkType, State);
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// Sends a DATA chunk to the remote peer.
        /// </summary>
        /// <param name="streamID">The stream ID to sent the data on.</param>
        /// <param name="ppid">The payload protocol ID for the data.</param>
        /// <param name="message">The string data to send.</param>
        public void SendData(ushort streamID, uint ppid, string message)
        {
            if (string.IsNullOrEmpty(message))
            {
                throw new ArgumentNullException("The message cannot be empty when sending a data chunk on an SCTP association.");
            }

            SendData(streamID, ppid, Encoding.UTF8.GetBytes(message));
        }

        /// <summary>
        /// Sends a DATA chunk to the remote peer.
        /// </summary>
        /// <param name="streamID">The stream ID to sent the data on.</param>
        /// <param name="ppid">The payload protocol ID for the data.</param>
        /// <param name="data">The byte data to send.</param>
        /// <param name="offset">The offset in <paramref name="data"/> at which to begin sending. Defaults to 0.</param>
        /// <param name="count">The number of bytes to send. Defaults to -1, meaning all bytes from <paramref name="offset"/> to the end of the array.</param>
        public void SendData(ushort streamID, uint ppid, byte[] data, int offset = 0, int count = -1)
        {
            SendData(streamID, ppid, data, offset, count, false, SctpPartialReliability.Reliable);
        }

        /// <summary>
        /// Sends a user message to the remote peer.
        /// </summary>
        /// <param name="streamID">The stream ID to sent the data on.</param>
        /// <param name="ppid">The payload protocol ID for the data.</param>
        /// <param name="data">The byte data to send.</param>
        /// <param name="offset">The offset in <paramref name="data"/> at which to begin sending.</param>
        /// <param name="count">The number of bytes to send, or -1 for all bytes from <paramref name="offset"/> to the end of the array.</param>
        /// <param name="unordered">True to send the message unordered.</param>
        /// <param name="reliability">The partial reliability policy for the message. Only takes effect
        /// if <see cref="SupportsPartialReliability"/> is true.</param>
        public void SendData(ushort streamID, uint ppid, byte[] data, int offset, int count, bool unordered, SctpPartialReliability reliability)
        {
            if (_wasAborted)
            {
                logger.LogWarning("SCTP send data is not allowed on an aborted association.");
            }
            else if (!(State == SctpAssociationState.Established ||
                      State == SctpAssociationState.ShutdownPending ||
                      State == SctpAssociationState.ShutdownReceived))
            {
                logger.LogWarning("SCTP send data is not allowed for an association in state {State}.", State);
            }
            else
            {
                _dataSender.SendData(streamID, ppid, data, offset, count, unordered, reliability);
            }
        }

        /// <summary>
        /// Gets an SCTP packet for a control (non-data) chunk.
        /// </summary>
        /// <param name="chunk">The control chunk to get a packet for.</param>
        /// <returns>A single control chunk SCTP packet.</returns>
        public SctpPacket GetControlPacket(SctpChunk chunk)
        {
            SctpPacket pkt = new SctpPacket(
           _sctpSourcePort,
           _sctpDestinationPort,
           _remoteVerificationTag);

            pkt.AddChunk(chunk);

            return pkt;
        }

        /// <summary>
        /// Sends the SHUTDOWN COMPLETE that ends a graceful shutdown, and closes the association. The
        /// association is still in place, so the packet carries the other end's verification tag and no T bit
        /// (RFC 4960 section 8.5.1, rule C). It used to reflect the tag of the SHUTDOWN ACK with the T bit set,
        /// the form for an end without the association, which another SIPSorcery end then dropped.
        /// </summary>
        private void SendShutdownComplete()
        {
            SendChunk(new SctpChunk(SctpChunkType.SHUTDOWN_COMPLETE));
            _wasShutdown = true;
            SetState(SctpAssociationState.Closed);
        }

        /// <summary>
        /// Ends the association on a valid ABORT from the remote party, in any state: set up, or still being set
        /// up. RFC 9260 section 9.1: the association is removed and the upper layer told, first by
        /// <see cref="OnAbortReceived"/> with the reason, then by the change to the closed state. Nothing is sent in
        /// answer.
        /// </summary>
        private void GotAbort(SctpAbortChunk abortChunk)
        {
            string abortReason = abortChunk?.GetAbortReason();
            logger.LogWarning("SCTP packet ABORT chunk received from remote party, reason {AbortReason}.", abortReason);

            // Under the set-up lock so a set-up step on another thread, such as Init, can't move the association
            // on from closed after this.
            lock (_setupLock)
            {
                _wasAborted = true;
                CancelTimers();
                _dataSender?.Close();
                OnAbortReceived?.Invoke(abortReason);
                SetState(SctpAssociationState.Closed);
            }
        }

        /// <summary>
        /// Whether a packet is an ABORT or a SHUTDOWN COMPLETE with the T bit set and the other end's own
        /// verification tag, which RFC 9260 section 8.5.1 (rules B and C) says to accept as well as one with ours.
        /// It's the form an end sends when it doesn't know our tag, or doesn't have the association. SIPSorcery sent
        /// a SHUTDOWN COMPLETE that way before 2026-12.
        /// </summary>
        private bool IsReflectedTagAccepted(SctpPacket packet) =>
            _remoteVerificationTag != 0 &&
            packet.Header.VerificationTag == _remoteVerificationTag &&
            packet.Chunks.Count == 1 &&
            (packet.Chunks[0].KnownType == SctpChunkType.SHUTDOWN_COMPLETE ||
                packet.Chunks[0].KnownType == SctpChunkType.ABORT) &&
            (packet.Chunks[0].ChunkFlags & CHUNK_TBIT_FLAG) != 0;

        /// <summary>
        /// Whether a packet with our verification tag has an ABORT chunk with the T bit set, which RFC 9260 section
        /// 8.5.1 (rule B) says to discard: with the T bit set the tag must be the other end's own.
        /// </summary>
        private bool IsAbortWithOurTagAndTheTBit(SctpPacket packet) =>
            packet.Header.VerificationTag == VerificationTag &&
            packet.Header.VerificationTag != _remoteVerificationTag &&
            packet.Chunks.Any(x => x.KnownType == SctpChunkType.ABORT && (x.ChunkFlags & CHUNK_TBIT_FLAG) != 0);

        /// <summary>
        /// Initiates the shutdown of the association by sending a shutdown
        /// control chunk to the remote party.
        /// </summary>
        public void Shutdown()
        {
            if (!_wasAborted)
            {
                SetState(SctpAssociationState.ShutdownPending);

                // TODO: Check outstanding data chunks.

                // If no DATA chunks have been received use the initial TSN - 1 from 
                // the remote party. Seems weird to use the - 1, and couldn't find anything
                // in the RFC that says to do it, but that's what usrsctp accepts.
                uint? ackTSN = _dataReceiver.CumulativeAckTSN ?? _remoteInitialTSN - 1;

                logger.LogTrace("SCTP sending shutdown for association {ID}, ACK TSN {ackTSN}.", ID, ackTSN);

                SetState(SctpAssociationState.ShutdownSent);

                SctpShutdownChunk shutdownChunk = new SctpShutdownChunk(ackTSN);
                SendChunk(shutdownChunk);

                _dataSender.Close();
            }
        }

        /// <summary>
        /// Sends an SCTP control packet with an abort chunk to terminate 
        /// the association.
        /// </summary>
        /// <param name="errorCause">The cause of the abort.</param>
        /// <remarks>
        /// The ABORT carries the remote party's verification tag with the T bit clear once that's known, and
        /// before then, as while waiting for an INIT ACK, this end's own tag with the T bit set (RFC 9260 section
        /// 8.5.1, rule B). Nothing more is sent on the association after it, and it moves to the closed state. With
        /// no association, neither set up nor being set up, there's nothing to abort and nothing is sent.
        /// </remarks>
        public void Abort(ISctpErrorCause errorCause)
        {
            if (!_wasAborted)
            {
                // Set first so nothing else is sent. SendChunk and SendPacket send nothing once it's set, so the
                // ABORT goes to the transport itself: it used to go through SendChunk, and was never sent.
                _wasAborted = true;

                if (State != SctpAssociationState.Closed)
                {
                    bool isRemoteTagKnown = _remoteVerificationTag != 0;
                    var abortChunk = new SctpAbortChunk(!isRemoteTagKnown);
                    abortChunk.AddErrorCause(errorCause);

                    var abortPacket = new SctpPacket(
                        _sctpSourcePort,
                        _sctpDestinationPort,
                        isRemoteTagKnown ? _remoteVerificationTag : VerificationTag);
                    abortPacket.AddChunk(abortChunk);

                    var buffer = abortPacket.GetBytes();
                    _sctpTransport.Send(ID, buffer, 0, buffer.Length);
                }

                CancelTimers();
                OnAborted?.Invoke(errorCause.CauseCode.ToString());

                _dataSender.Close();

                if (State != SctpAssociationState.Closed)
                {
                    SetState(SctpAssociationState.Closed);
                }
            }
        }

        /// <summary>
        /// Updates the state of the association.
        /// </summary>
        /// <param name="state">The new association state.</param>
        internal void SetState(SctpAssociationState state)
        {
            logger.LogTrace("SCTP state for association {ID} changed to {State}.", ID, state);
            State = state;
            OnAssociationStateChanged?.Invoke(state);
        }

        /// <summary>
        /// Attempts to create an association with a remote party by sending an initialisation
        /// control chunk.
        /// </summary>
        private void SendInit()
        {
            if (!_wasAborted)
            {
                // A packet containing an INIT chunk MUST have a zero Verification Tag (RFC4960 Pg 15).
                SctpPacket init = new SctpPacket(_sctpSourcePort, _sctpDestinationPort, 0);

                SctpInitChunk initChunk = new SctpInitChunk(
                    SctpChunkType.INIT,
                    VerificationTag,
                    TSN,
                    ARwnd,
                    _numberOutboundStreams,
                    _numberInboundStreams);

                // Always advertised: RFC8831 6.2 requires data channel stacks to support PR-SCTP.
                initChunk.ForwardTSNSupported = true;
                init.AddChunk(initChunk);

                SetState(SctpAssociationState.CookieWait);

                byte[] buffer = init.GetBytes();
                _sctpTransport.Send(ID, buffer, 0, buffer.Length);

                var t1Init = new Timer(T1InitTimerExpired, init, Timeout.Infinite, Timeout.Infinite);
                _t1Init = t1Init;
                t1Init.Change(T1_INIT_TIMER_MILLISECONDS, T1_INIT_TIMER_MILLISECONDS);
            }
        }

        /// <summary>
        /// Sends a SCTP chunk to the remote party.
        /// </summary>
        /// <param name="chunk">The chunk to send.</param>
        internal void SendChunk(SctpChunk chunk)
        {
            if (!_wasAborted)
            {
                SctpPacket pkt = new SctpPacket(
                _sctpSourcePort,
                _sctpDestinationPort,
                _remoteVerificationTag);

                pkt.AddChunk(chunk);

                byte[] buffer = pkt.GetBytes();

                _sctpTransport.Send(ID, buffer, 0, buffer.Length);
            }
        }

        /// <summary>
        /// Sends an SCTP packet to the remote peer.
        /// </summary>
        /// <param name="pkt">The packet to send.</param>
        private void SendPacket(SctpPacket pkt)
        {
            if (!_wasAborted)
            {
                byte[] buffer = pkt.GetBytes();
                _sctpTransport.Send(ID, buffer, 0, buffer.Length);
            }
        }

        /// <summary>
        /// Stops the T1-init and T1-cookie timers.
        /// </summary>
        /// <remarks>
        /// Each timer is taken from its field atomically, as <see cref="Abort"/> cancels them without the set-up lock:
        /// it's called with the transport's own lock held, which the timers take inside the set-up lock when they send.
        /// </remarks>
        private void CancelTimers()
        {
            Interlocked.Exchange(ref _t1Init, null)?.Dispose();
            Interlocked.Exchange(ref _t1Cookie, null)?.Dispose();
        }

        private void T1InitTimerExpired(object state)
        {
            lock (_setupLock)
            {
                if (_wasAborted)
                {
                    // A timer an abort's cancel missed, set as the abort happened: stop it.
                    CancelTimers();
                    return;
                }

                if (_t1Init == null || State != SctpAssociationState.CookieWait)
                {
                    // The INIT was answered, or the remote party's COOKIE ECHO set the association up, as the timer fired.
                    return;
                }

                if (_initRetransmits >= MAX_INIT_RETRANSMITS)
                {
                    Interlocked.Exchange(ref _t1Init, null)?.Dispose();
                    _initialisationFailed = true;

                    logger.LogWarning("SCTP timed out waiting for INIT ACK chunk from remote peer.");

                    SetState(SctpAssociationState.Closed);
                }
                else
                {
                    var init = state as SctpPacket;
                    SendPacket(init);
                    _initRetransmits++;
                }
            }
        }

        private void T1CookieTimerExpired(object state)
        {
            lock (_setupLock)
            {
                if (_wasAborted)
                {
                    // A timer an abort's cancel missed, set as the abort happened: stop it.
                    CancelTimers();
                    return;
                }

                if (_t1Cookie == null || State != SctpAssociationState.CookieEchoed)
                {
                    // The COOKIE ACK arrived, or the remote party's COOKIE ECHO set the association up, as the timer fired.
                    return;
                }

                if (_cookieEchoRetransmits >= MAX_COOKIE_ECHO_RETRANSMITS)
                {
                    Interlocked.Exchange(ref _t1Cookie, null)?.Dispose();
                    _initialisationFailed = true;

                    logger.LogWarning("SCTP timed out waiting for COOKIE ACK chunk from remote peer.");

                    SetState(SctpAssociationState.Closed);
                }
                else
                {
                    var cookieEchoPkt = state as SctpPacket;
                    SendPacket(cookieEchoPkt);
                    _cookieEchoRetransmits++;
                }
            }
        }
    }
}
