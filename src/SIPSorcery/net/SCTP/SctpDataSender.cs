//-----------------------------------------------------------------------------
// Filename: SctpDataSender.cs
//
// Description: This class manages sending data chunks to an association's
// remote peer.
//
// Remarks: Most of the logic for this class is specified in
// https://www.rfc-editor.org/rfc/rfc9260#section-6.1 (sending DATA within the
// peer's receive window) and https://www.rfc-editor.org/rfc/rfc9260#section-7.2
// (congestion control). The partial reliability
// extension (PR-SCTP) is specified in https://tools.ietf.org/html/rfc3758 and
// https://tools.ietf.org/html/rfc7496.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// Cam Newnham (camnewnham@gmail.com)
// George Hazboun (georgehazboun925@gmail.com)
// 
// History:
// Easter Sunday 2021	Aaron Clauson	Created, Dublin, Ireland.
// 29 Mar 2022          Cam Newnham     Added support for PR-SCTP
// 30 Nov 2026          George Hazboun  Reworked PR-SCTP abandonment and deferred TSN assignment.
// 19 Dec 2026          Claude Code - Opus 5.5  New DATA kept within the peer's receive window, congestion
//                                      window per RFC9260 7.2.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Net
{
    public class SctpDataSender
    {
        /// <summary>
        /// What prompted an attempt to send a FORWARD TSN chunk.
        /// </summary>
        private enum ForwardTsnTrigger
        {
            /// <summary>A SACK arrived (RFC3758 3.5 C1-C3).</summary>
            Sack,
            /// <summary>The send thread abandoned one or more chunks.</summary>
            Abandonment,
            /// <summary>The retransmission timer expired (RFC3758 3.5 A5, C5).</summary>
            RetransmissionTimeout
        }

        public const ushort DEFAULT_SCTP_MTU = 1300;

        public const uint CONGESTION_WINDOW_FACTOR = 4380;

        /// <summary>
        /// The default Max.Burst (RFC9260 6.1 D, 16): the most packets sent at any one time, i.e. when
        /// the transmit timer fires or a SACK arrives do not send more than this many packets.
        /// </summary>
        public const int MAX_BURST = 4;

        /// <summary>
        /// Milliseconds to wait between bursts if no SACK chunks are received in the interim.
        /// Eventually if no SACK chunks are received the congestion or receiver windows
        /// will reach zero and enforce a longer period.
        /// </summary>
        public const int BURST_PERIOD_MILLISECONDS = 50;

        /// <summary>
        /// Retransmission timeout initial value.
        /// </summary>
        public const int RTO_INITIAL_SECONDS = 3;

        /// <summary>
        /// The minimum value for the Retransmission timeout.
        /// </summary>
        public const int RTO_MIN_SECONDS = 1;

        /// <summary>
        /// The maximum value for the Retransmission timeout.
        /// </summary>
        public const int RTO_MAX_SECONDS = 60;

        private static ILogger logger = LogFactory.CreateLogger<SctpDataSender>();

        /// <summary>
        /// Callback method that sends data chunks.
        /// </summary>
        internal Action<SctpDataChunk> _sendDataChunk;

        /// <summary>
        /// Callback method that sends FORWARD TSN chunks.
        /// </summary>
        internal Action<SctpForwardCumulativeTSNChunk> _sendForwardTsnChunk;

        private string _associationID;
        private ushort _defaultMTU;
        private uint _initialTSN;
        private bool _gotFirstSACK;
        private bool _isStarted;
        private bool _isClosed;
        private bool _inRetransmitMode;
        private bool _inFastRecoveryMode;
        private uint _fastRecoveryExitPoint;
        private ManualResetEventSlim _senderMre = new ManualResetEventSlim();

        /// <summary>
        /// Congestion control window (cwnd, in bytes), which is adjusted by
        /// the sender based on observed network conditions.
        /// </summary>
        internal uint _congestionWindow;

        /// <summary>
        /// Slow-start threshold (ssthresh, in bytes), which is used by the
        /// sender to distinguish slow-start and congestion avoidance phases.
        /// </summary>
        internal uint _slowStartThreshold;

        /// <summary>
        /// The bytes acknowledged in congestion avoidance towards the next increase of the
        /// congestion window (partial_bytes_acked, RFC9260 7.2.2).
        /// </summary>
        internal uint _partialBytesAcked;

        /// <summary>
        /// The remote peer's latest Advertised Receiver Window Credit (a_rwnd): from its INIT or
        /// INIT ACK until the first SACK, then from the latest SACK. It is the buffer space the peer
        /// had left when it sent that SACK, so the space it has for new DATA, rwnd, is this less the
        /// bytes still in flight (see <see cref="ReceiverWindow"/>).
        /// </summary>
        private uint _peerARwnd;

        internal int _burstPeriodMilliseconds = BURST_PERIOD_MILLISECONDS;

        /// <summary>
        /// Max.Burst, the most packets sent at any one time (RFC9260 6.1 D).
        /// </summary>
        internal int _maxBurst = MAX_BURST;
        /// <summary>
        /// Retransmission timeout. 
        /// See https://datatracker.ietf.org/doc/html/rfc4960#section-6.3.1
        /// </summary>
        internal double _rto = RTO_INITIAL_SECONDS * 1000;
        internal int _rtoInitialMilliseconds = RTO_INITIAL_SECONDS * 1000;
        internal int _rtoMinimumMilliseconds = RTO_MIN_SECONDS * 1000;
        internal int _rtoMaximumMilliseconds = RTO_MAX_SECONDS * 1000;
        private bool _hasRoundTripTime;
        private double _smoothedRoundTripTime; // "SRTT"
        private double _roundTripTimeVariation; // "RTTVAR"
        private double _rtoAlpha = 0.125; // Suggested value in rfc4960#section-15
        private double _rtoBeta = 0.25; // Suggested value in rfc4960#section-15

        /// <summary>
        /// Guards the outstanding chunks and the byte counts kept for them, which both the SACK handler
        /// and the send thread change. It is only held briefly: never while sending, or while taking
        /// another lock.
        /// </summary>
        private readonly object _outstandingLock = new object();

        /// <summary>
        /// The bytes of user data sent to the remote peer and not yet acknowledged or abandoned,
        /// including the chunks marked for retransmission.
        /// </summary>
        internal uint _outstandingBytes;

        /// <summary>
        /// The outstanding chunks marked for retransmission, and the bytes of user data and number of them.
        /// </summary>
        private readonly HashSet<SctpDataChunk> _markedChunks = new HashSet<SctpDataChunk>();
        private uint _markedBytes;
        private volatile int _markedCount;

        /// <summary>
        /// The outstanding bytes less those of chunks marked for retransmission, which are not
        /// in the network until they are resent: the flightsize, which the congestion window limits.
        /// </summary>
        internal uint FlightBytes
        {
            get
            {
                lock (_outstandingLock)
                {
                    return _outstandingBytes - _markedBytes;
                }
            }
        }

        /// <summary>
        /// The receive buffer space the remote peer has for new DATA (rwnd, RFC9260 6.2.1): its latest
        /// a_rwnd less the bytes in flight. Each chunk sent takes its size off (rule B), and each chunk
        /// marked for retransmission gives it back (rule C), until the next SACK sets it again (rule D).
        /// </summary>
        internal uint ReceiverWindow
        {
            get
            {
                lock (_outstandingLock)
                {
                    uint flightBytes = _outstandingBytes - _markedBytes;
                    return _peerARwnd > flightBytes ? _peerARwnd - flightBytes : 0;
                }
            }
        }

        /// <summary>
        /// Counts the DATA chunks sent, retransmissions included, so that a SACK can tell which of
        /// two chunks was sent last. Send thread only.
        /// </summary>
        private uint _sendSequence;

        /// <summary>
        /// Set when a fast retransmit starts Fast Recovery, so the earliest chunk marked for
        /// retransmission is resent at once, whatever the congestion window (RFC9260 7.2.4 step 3).
        /// </summary>
        private volatile bool _fastRetransmitPending;

        /// <summary>
        /// No outstanding chunk that isn't marked for retransmission was sent before this, so the
        /// retransmission timer can't expire until RTO after it. Send thread only.
        /// </summary>
        private DateTime _unmarkedChunksSentFrom = DateTime.MinValue;

        // Zero window probing (RFC9260 6.1 A). Send thread only.
        private bool _zeroWindowProbeScheduled;
        private DateTime _zeroWindowProbeAt;
        private double _zeroWindowProbeIntervalMilliseconds;

        /// <summary>
        /// The TSN that the remote peer has acknowledged.
        /// </summary>
        private uint _cumulativeAckTSN;

        /// <summary>
        /// Keeps track of the sequence numbers for each of the streams being
        /// used by the association.
        /// </summary>
        private Dictionary<ushort, ushort> _streamSeqnums = new Dictionary<ushort, ushort>();

        /// <summary>
        /// Queue to hold SCTP frames that are waiting to be sent to the remote peer.
        /// </summary>
        private ConcurrentQueue<SctpPendingFragment> _sendQueue = new ConcurrentQueue<SctpPendingFragment>();

        /// <summary>
        /// Chunks that have been sent to the remote peer but have yet to be acknowledged.
        /// </summary>
        private ConcurrentDictionary<uint, SctpDataChunk> _unconfirmedChunks = new ConcurrentDictionary<uint, SctpDataChunk>();

        /// <summary>
        /// Chunks that have been flagged by a gap report from the remote peer as missing
        /// and that need to be re-sent.
        /// </summary>
        internal ConcurrentDictionary<uint, int> _missingChunks = new ConcurrentDictionary<uint, int>();

        /// <summary>
        /// Guards the partial reliability state that both the SACK handler and the send thread
        /// change: the abandoned chunks, the Advanced.Peer.Ack.Point and the FORWARD TSN record.
        /// </summary>
        private readonly object _partialReliabilityLock = new object();

        /// <summary>
        /// Chunks with a TSN that have been abandoned (RFC3758 3.5 A2) and are not yet covered
        /// by the cumulative TSN ACK.
        /// </summary>
        private readonly ConcurrentDictionary<uint, SctpDataChunk> _abandonedChunks = new ConcurrentDictionary<uint, SctpDataChunk>();

        /// <summary>
        /// The theoretical cumulative TSN point of the peer (RFC3758 3.5 A1).
        /// </summary>
        private uint _advancedPeerAckPoint;

        private bool _hasSentForwardTsn;
        private uint _lastForwardTsnCumulativeTSN;
        private DateTime _lastForwardTsnSentAt;

        private volatile bool _peerSupportsForwardTsn;

        // Only touched by the send thread.
        private SctpOutboundMessage _messageInProgress;
        private ushort _messageInProgressSeqNum;
        private bool _messageInProgressFullyAssigned = true;
        private bool _discardMessageInProgress;
        private bool _abandonedSinceForwardTsnCheck;

        /// <summary>
        /// The bytes of user data in <see cref="_sendQueue"/>, kept as fragments are queued and taken off.
        /// </summary>
        private long _bufferedAmount;

        /// <summary>
        /// The total size (in bytes) of queued user data that will be sent to the peer.
        /// </summary>
        public ulong BufferedAmount => (ulong)Math.Max(0, Interlocked.Read(ref _bufferedAmount));

        /// <summary>
        /// True if the peer advertised support for the FORWARD TSN chunk during association
        /// set up. Only then can partially reliable messages be abandoned (RFC3758 3.3).
        /// </summary>
        public bool PeerSupportsForwardTsn => _peerSupportsForwardTsn;

        /// <summary>
        /// The Transaction Sequence Number (TSN) that will be used in the next DATA chunk sent.
        /// </summary>
        public uint TSN { get; internal set; }

        /// <summary>
        /// Creates a sender that cannot send FORWARD TSN chunks, so every message is sent reliably.
        /// </summary>
        public SctpDataSender(
            string associationID,
            Action<SctpDataChunk> sendDataChunk,
            ushort defaultMTU,
            uint initialTSN,
            uint remoteARwnd)
            : this(associationID, sendDataChunk, defaultMTU, initialTSN, remoteARwnd, null)
        { }

        /// <summary>
        /// Creates a sender that can abandon partially reliable messages and tell the peer with
        /// FORWARD TSN chunks, once the peer's support has been set with <see cref="SetPeerSupportsForwardTsn"/>.
        /// </summary>
        public SctpDataSender(
            string associationID,
            Action<SctpDataChunk> sendDataChunk,
            ushort defaultMTU,
            uint initialTSN,
            uint remoteARwnd,
            Action<SctpForwardCumulativeTSNChunk> sendForwardTsnChunk)
        {
            _associationID = associationID;
            _sendDataChunk = sendDataChunk;
            _defaultMTU = defaultMTU > 0 ? defaultMTU : DEFAULT_SCTP_MTU;
            _initialTSN = initialTSN;
            TSN = initialTSN;
            _advancedPeerAckPoint = unchecked(initialTSN - 1);
            _sendForwardTsnChunk = sendForwardTsnChunk;

            // RFC4960 7.2.1 (point 1)
            _congestionWindow = (uint)(Math.Min(4 * _defaultMTU, Math.Max(2 * _defaultMTU, CONGESTION_WINDOW_FACTOR)));

            SetReceiverWindow(remoteARwnd);
        }

        /// <summary>
        /// Sets the remote peer's a_rwnd from its INIT or INIT ACK chunk, when the association is set up.
        /// It is the initial receiver window (RFC9260 6.2.1 A) and the initial slow start threshold: that
        /// SHOULD be arbitrarily high, such as the largest window the peer can advertise (RFC9260 7.2.1).
        /// </summary>
        /// <param name="remoteARwnd">The a_rwnd from the peer's INIT or INIT ACK chunk.</param>
        public void SetReceiverWindow(uint remoteARwnd)
        {
            _peerARwnd = remoteARwnd;
            _slowStartThreshold = remoteARwnd;
        }

        /// <summary>
        /// Records whether the peer advertised the Forward-TSN-Supported parameter. If it did not
        /// the sender MUST NOT send FORWARD TSN chunks (RFC3758 3.3.2).
        /// </summary>
        internal void SetPeerSupportsForwardTsn(bool supported)
        {
            _peerSupportsForwardTsn = supported;
        }

        /// <summary>
        /// Handler for SACK chunks received from the remote peer.
        /// </summary>
        /// <param name="sack">The SACK chunk from the remote peer.</param>
        public void GotSack(SctpSackChunk sack)
        {
            if (sack != null)
            {
                unchecked
                {
                    // Before the first SACK the cumulative ACK is the initial TSN minus one (RFC9260 3.3.4), not
                    // _cumulativeAckTSN, which is still 0 then. Measuring from 0 let the first SACK acknowledge
                    // up to 2^31 chunks that were never sent.
                    uint cumAckTSNBeforeSackProcessing = EffectiveCumulativeAckTSN;
                    uint lastSentTSN = TSN - 1;

                    // A SACK can acknowledge the chunks sent since the cumulative ACK, and no further.
                    uint maxTSNDistance = SctpDataReceiver.GetDistance(cumAckTSNBeforeSackProcessing, lastSentTSN);

                    if (cumAckTSNBeforeSackProcessing != sack.CumulativeTsnAck &&
                        SctpDataReceiver.GetDistance(cumAckTSNBeforeSackProcessing, sack.CumulativeTsnAck) > maxTSNDistance)
                    {
                        // The gap reports are offsets from this cumulative ACK, so they can't be used either.
                        logger.LogWarning("SCTP SACK TSN from remote peer of {CumulativeTsnAck} was too distant from the expected {CumulativeAckTSN}, ignoring.", sack.CumulativeTsnAck, cumAckTSNBeforeSackProcessing);
                        return;
                    }
                    else if (cumAckTSNBeforeSackProcessing != sack.CumulativeTsnAck &&
                        !SctpDataReceiver.IsNewer(cumAckTSNBeforeSackProcessing, sack.CumulativeTsnAck))
                    {
                        // An out of order SACK is dropped (RFC9260 6.2.1 D i): its a_rwnd is out of date too.
                        logger.LogWarning("SCTP SACK TSN from remote peer of {CumulativeTsnAck} was behind expected {CumulativeAckTSN}, ignoring.", sack.CumulativeTsnAck, cumAckTSNBeforeSackProcessing);
                        return;
                    }

                    // Whether the congestion window was fully used is judged on the flightsize before the SACK
                    // (RFC9260 7.2.1, 7.2.2).
                    uint flightBytesBeforeSack = FlightBytes;
                    var acked = new SackAcknowledgements();

                    if (_unconfirmedChunks.TryGetValue(sack.CumulativeTsnAck, out var result))
                    {
                        // Don't include retransmits in round trip calculation
                        if (result.SendCount == 1)
                        {
                            UpdateRoundTripTime(result);
                        }
                    }

                    if (!_gotFirstSACK)
                    {
                        // A first SACK of the initial TSN minus one acknowledges nothing: the initial TSN was
                        // lost. Its gap reports are still used, from that cumulative ACK.
                        logger.LogTrace("SCTP first SACK remote peer TSN ACK {CumulativeTsnAck} next sender TSN {TSN}, arwnd {ARwnd} (gap reports {GapAckBlocksCount}).", sack.CumulativeTsnAck, TSN, sack.ARwnd, sack.GapAckBlocks.Count);
                        _gotFirstSACK = true;
                        _cumulativeAckTSN = cumAckTSNBeforeSackProcessing;
                    }
                    else
                    {
                        logger.LogTrace("SCTP SACK remote peer TSN ACK {CumulativeTsnAck}, next sender TSN {TSN}, arwnd {ARwnd} (gap reports {GapAckBlocksCount}).", sack.CumulativeTsnAck, TSN, sack.ARwnd, sack.GapAckBlocks.Count);
                    }

                    RemoveAckedUnconfirmedChunks(sack.CumulativeTsnAck, ref acked);

                    if (sack.DuplicateTSN.Count > 0)
                    {
                        // The remote is reporting that we have sent a duplicate TSN. 
                        // This is probably because a SACK chunk was dropped. 
                        // Ensure that we stop sending the duplicate.
                        foreach (uint duplicateTSN in sack.DuplicateTSN)
                        {
                            if (TryRemoveOutstanding(duplicateTSN, out var duplicate))
                            {
                                acked.Add(duplicate);
                            }
                            _missingChunks.TryRemove(duplicateTSN, out _);
                        }
                    }

                    // RFC9260 6.2.1 D iv: if the Cumulative TSN Ack matches or exceeds the Fast Recovery exit point
                    // (Section 7.2.4), Fast Recovery is exited. Before the gap reports, so a loss they report starts
                    // a new Fast Recovery.
                    if (_inFastRecoveryMode && SctpDataReceiver.IsNewerOrEqual(_fastRecoveryExitPoint, _cumulativeAckTSN))
                    {
                        logger.LogTrace("SCTP sender exiting fast recovery at TSN {FastRecoveryExitPoint}", _fastRecoveryExitPoint);
                        _inFastRecoveryMode = false;
                    }

                    // The congestion window is increased for what the SACK acknowledges before it is cut for a loss
                    // the SACK reports (RFC9260 7.2.4 note), so the increase goes by the state before that loss.
                    bool wasInFastRecovery = _inFastRecoveryMode;
                    bool enteredFastRecovery = false;

                    if (sack.GapAckBlocks.Count > 0)
                    {
                        bool didIncrementCumAckTSN = SctpDataReceiver.IsNewer(cumAckTSNBeforeSackProcessing, _cumulativeAckTSN);
                        enteredFastRecovery = ProcessGapReports(sack.GapAckBlocks, maxTSNDistance, didIncrementCumAckTSN, ref acked);
                    }

                    if (_inRetransmitMode && acked.Any)
                    {
                        // After a timeout only one packet is in flight until data is acknowledged (RFC9260 7.2.3).
                        logger.LogTrace("SCTP sender exiting retransmit mode.");
                        _inRetransmitMode = false;
                    }

                    // RFC9260 6.2.1 D ii: rwnd is the new a_rwnd less the bytes still in flight.
                    _peerARwnd = sack.ARwnd;

                    // A SACK that only covers abandoned chunks MUST NOT advance cwnd (RFC3758 3.5 A2).
                    if (acked.Bytes > 0)
                    {
                        IncreaseCongestionWindow(acked.Bytes, flightBytesBeforeSack, wasInFastRecovery);
                    }

                    if (enteredFastRecovery)
                    {
                        // RFC9260 7.2.3: a loss reported by SACKs halves the congestion window.
                        uint previousCwnd = _congestionWindow;
                        _slowStartThreshold = Math.Max(_congestionWindow / 2, 4u * _defaultMTU);
                        _congestionWindow = _slowStartThreshold;
                        _partialBytesAcked = 0;

                        logger.LogTrace("SCTP sender entered fast recovery, congestion window reduced from {OldCwnd} to {NewCwnd}, exit point TSN {FastRecoveryExitPoint}.", previousCwnd, _congestionWindow, _fastRecoveryExitPoint);
                    }

                    // RFC9260 7.2.2: partial_bytes_acked starts again once all the data sent has been acknowledged.
                    if (_outstandingBytes == 0)
                    {
                        _partialBytesAcked = 0;
                    }
                }

                if (_peerSupportsForwardTsn)
                {
                    // RFC3758 3.5 A4: C1-C3 run after the normal SACK processing.
                    SendForwardTsnIfRequired(ForwardTsnTrigger.Sack, DateTime.UtcNow);
                }

                // SACK's will normally allow more data to be sent.
                _senderMre.Set();
            }
        }

        /// <summary>
        /// Queues a reliable, ordered user message to send to the remote peer.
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
        /// Queues a user message to send to the remote peer.
        /// </summary>
        /// <param name="streamID">The stream ID to sent the data on.</param>
        /// <param name="ppid">The payload protocol ID for the data.</param>
        /// <param name="data">The byte data to send.</param>
        /// <param name="offset">The offset in <paramref name="data"/> at which to begin sending.</param>
        /// <param name="count">The number of bytes to send, or -1 for all bytes from <paramref name="offset"/> to the end of the array.</param>
        /// <param name="unordered">True to send the message with the (U)nordered bit set.</param>
        /// <param name="reliability">The partial reliability policy for the message.</param>
        public void SendData(ushort streamID, uint ppid, byte[] data, int offset, int count, bool unordered, SctpPartialReliability reliability)
        {
            int dataCount = count < 0 ? data.Length - offset : count;

            // The lifetime of a timed message starts when it is handed to SCTP (RFC8832 5.1).
            var message = new SctpOutboundMessage(streamID, ppid, unordered, reliability, DateTime.UtcNow);

            // The lock keeps the fragments of one message contiguous in the queue.
            lock (_sendQueue)
            {
                // Counted before the fragments are queued, so the send thread never takes off more than was added.
                Interlocked.Add(ref _bufferedAmount, dataCount);

                for (int index = 0; index * _defaultMTU < dataCount; index++)
                {
                    int chunkOffset = index * _defaultMTU;
                    int payloadLength = (chunkOffset + _defaultMTU < dataCount) ? _defaultMTU : dataCount - chunkOffset;

                    // Future TODO: Replace with slice when System.Memory is introduced as a dependency.
                    byte[] payload = new byte[payloadLength];
                    Buffer.BlockCopy(data, offset + chunkOffset, payload, 0, payloadLength);

                    bool isBegining = index == 0;
                    bool isEnd = ((chunkOffset + payloadLength) >= dataCount) ? true : false;

                    _sendQueue.Enqueue(new SctpPendingFragment(message, payload, isBegining, isEnd));
                }

                _senderMre.Set();
            }
        }

        /// <summary>
        /// Start the sending thread to process the new DATA chunks from the application and
        /// any retransmits or timed out chunks.
        /// </summary>
        public void StartSending()
        {
            if (!_isStarted)
            {
                _isStarted = true;
                var sendThread = new Thread(DoSend);
                sendThread.IsBackground = true;
                sendThread.Start();
            }
        }

        /// <summary>
        /// Stops the sending thread.
        /// </summary>
        public void Close()
        {
            _isClosed = true;
        }

        /// <summary>
        /// Updates the sender state for the gap reports received in a SACH chunk from the
        /// remote peer.
        /// </summary>
        /// <param name="sackGapBlocks">The gap reports from the remote peer.</param>
        /// <param name="maxTSNDistance">The maximum distance any valid TSN should be from the current
        /// ACK'ed TSN. If this distance gets exceeded by a gap report then it's likely something has been
        /// miscalculated.</param>
        /// <param name="didSackIncrementTSN">If true, processing of the SACK incremented the <see cref="_cumulativeAckTSN"/></param>
        /// <param name="acked">The chunks the SACK newly acknowledged, which the gap reports add to.</param>
        /// <returns>True if a loss the gap reports show started Fast Recovery (RFC9260 7.2.4).</returns>
        private bool ProcessGapReports(List<SctpTsnGapBlock> sackGapBlocks, uint maxTSNDistance, bool didSackIncrementTSN, ref SackAcknowledgements acked)
        {
            // Receivers list the blocks in ascending order, but earlier versions of SIPSorcery's listed them by
            // TSN, so out of order after the TSN wrapped around to 0. Everything below needs them in order.
            sackGapBlocks = sackGapBlocks.OrderBy(block => block.Start).ToList();

            if (!AreGapBlocksValid(sackGapBlocks))
            {
                logger.LogWarning("SCTP SACK gap report has blocks that overlap or cover chunks that were not sent, ignoring the gap report.");
                return false;
            }

            uint lastAckTSN = _cumulativeAckTSN;
            bool enteredFastRecovery = false;

            // https://www.rfc-editor.org/rfc/rfc4960#section-7.2.4
            // For each incoming SACK, miss indications are incremented only for missing TSNs prior to the highest TSN newly acknowledged in the SACK.
            uint highestTsnNewlyAcknowledged = lastAckTSN;

            unchecked
            {

                // Parse the gap report to identify missing chunks that have now been acknowledged in the gap report
                foreach (var block in sackGapBlocks)
                {
                    // Not a ushort: an offset of 65535 is valid, and the counter has to get past it.
                    for (uint offset = block.Start; offset <= block.End; offset++)
                    {
                        uint goodTSN = _cumulativeAckTSN + offset;

                        _missingChunks.TryRemove(goodTSN, out _);
                        if (TryRemoveOutstanding(goodTSN, out var ackedChunk))
                        {
                            acked.Add(ackedChunk);
                            logger.LogTrace("SCTP acknowledged data chunk receipt in gap report for TSN {goodTSN}", goodTSN);
                            highestTsnNewlyAcknowledged = goodTSN;
                        }
                    }
                }

                foreach (var gapBlock in sackGapBlocks)
                {
                    uint goodTSNStart = _cumulativeAckTSN + gapBlock.Start;

                    if (SctpDataReceiver.GetDistance(lastAckTSN, goodTSNStart) > maxTSNDistance)
                    {
                        logger.LogWarning("SCTP SACK gap report had a start TSN of {goodTSNStart} too distant from last good TSN {lastAckTSN}, ignoring rest of SACK.", goodTSNStart, lastAckTSN);
                        break;
                    }
                    else if (!SctpDataReceiver.IsNewer(lastAckTSN, goodTSNStart))
                    {
                        logger.LogWarning("SCTP SACK gap report had a start TSN of {goodTSNStart} behind last good TSN {lastAckTSN}, ignoring rest of SACK.", goodTSNStart, lastAckTSN);
                        break;
                    }
                    else
                    {
                        uint missingTSN = lastAckTSN + 1;

                        logger.LogTrace("SCTP SACK gap report start TSN {goodTSNStart} gap report end TSN {gapBlockEnd} first missing TSN {missingTSN}.", goodTSNStart, _cumulativeAckTSN + gapBlock.End, missingTSN);

                        while (missingTSN != goodTSNStart)
                        {
                            if (_abandonedChunks.ContainsKey(missingTSN))
                            {
                                // Abandoned, the FORWARD TSN will tell the peer to stop reporting it.
                            }
                            else if (!_unconfirmedChunks.TryGetValue(missingTSN, out var missingChunk))
                            {
                                // What to do? Can't retransmit a chunk that's no longer available.
                                // Hope it's a transient error from a duplicate or out of order SACK.
                                // TODO: Maybe keep count of how many time this occurs and send an ABORT if it
                                // gets to a certain threshold.
                                logger.LogWarning("SCTP SACK gap report reported missing TSN of {MissingTSN} but no matching unconfirmed chunk available.", missingTSN);
                                break;
                            }
                            else if (IsMissIndication(missingChunk, highestTsnNewlyAcknowledged, didSackIncrementTSN, acked))
                            {
                                int missCount = _missingChunks.AddOrUpdate(missingTSN, 1, (tsn, count) => count + 1);

                                // RFC9260 7.2.4: the third miss indication marks the chunk for retransmission (step 1).
                                if (missCount >= 3 && TryMarkForRetransmit(missingChunk))
                                {
                                    logger.LogTrace("SCTP SACK gap report third miss indication for TSN {MissingTSN}, marked for fast retransmit.", missingTSN);

                                    if (!_inFastRecoveryMode)
                                    {
                                        // Step 6: Fast Recovery lasts until the highest TSN outstanding now is acknowledged.
                                        _inFastRecoveryMode = true;
                                        _fastRecoveryExitPoint = TSN - 1;

                                        // Step 3: the earliest marked chunk goes at once. Step 2, the cut in the congestion
                                        // window, is made once the SACK's own increase has been (see GotSack).
                                        _fastRetransmitPending = true;
                                        enteredFastRecovery = true;
                                    }
                                }
                            }

                            missingTSN++;
                        }
                    }

                    lastAckTSN = _cumulativeAckTSN + gapBlock.End;
                }
            }

            return enteredFastRecovery;
        }

        /// <summary>
        /// Whether a SACK that reports a chunk missing counts as a miss indication for it (RFC9260 7.2.4).
        /// </summary>
        /// <param name="chunk">The outstanding chunk the SACK reports missing.</param>
        /// <param name="highestTsnNewlyAcknowledged">The highest TSN the SACK newly acknowledged (HTNA).</param>
        /// <param name="didSackIncrementTSN">True if the SACK advanced the cumulative TSN ACK point.</param>
        /// <param name="acked">The chunks the SACK newly acknowledged.</param>
        private bool IsMissIndication(SctpDataChunk chunk, uint highestTsnNewlyAcknowledged, bool didSackIncrementTSN, SackAcknowledgements acked)
        {
            if (chunk.MarkedForRetransmit)
            {
                // Already waiting to be resent.
                return false;
            }

            if (chunk.SendCount > 1)
            {
                // A retransmitted chunk is only missing once a chunk sent after the retransmission has arrived.
                // SACKs for the chunks sent before it go on reporting it missing for a round trip, and counting
                // those resent it every third SACK. RFC9260 7.2.4 step 5 instead makes a fast retransmitted
                // chunk ineligible for another, which leaves a lost retransmission to the retransmission timer:
                // at least RTO.Min and slow start from one packet.
                return acked.Any && SctpDataReceiver.IsNewer(chunk.LastSendSequence, acked.LastSendSequence);
            }

            // Miss indications follow the HTNA algorithm, except that in Fast Recovery a SACK that advances the
            // cumulative TSN ACK point counts for every TSN it reports missing.
            return (_inFastRecoveryMode && didSackIncrementTSN) ||
                SctpDataReceiver.IsNewer(chunk.TSN, highestTsnNewlyAcknowledged);
        }

        /// <summary>
        /// What one SACK newly acknowledged.
        /// </summary>
        private struct SackAcknowledgements
        {
            /// <summary>
            /// The bytes of user data newly acknowledged. Abandoned chunks are not counted.
            /// </summary>
            public uint Bytes;

            /// <summary>
            /// True if any chunk was newly acknowledged.
            /// </summary>
            public bool Any;

            /// <summary>
            /// The send sequence of the chunk newly acknowledged that was sent last.
            /// </summary>
            public uint LastSendSequence;

            public void Add(SctpDataChunk chunk)
            {
                Bytes += (uint)chunk.UserData.Length;

                if (!Any || SctpDataReceiver.IsNewer(LastSendSequence, chunk.LastSendSequence))
                {
                    LastSendSequence = chunk.LastSendSequence;
                }

                Any = true;
            }
        }


        /// <summary>
        /// Checks gap reports before anything is done with them. They come from the remote peer, and are only
        /// valid if the blocks, sorted by their start, don't overlap and don't go past the last chunk sent. The
        /// work for a SACK is then limited by the number of chunks in flight.
        /// </summary>
        /// <param name="sackGapBlocks">The gap blocks, sorted by their start.</param>
        private bool AreGapBlocksValid(List<SctpTsnGapBlock> sackGapBlocks)
        {
            uint lastSentTSN = unchecked(TSN - 1);
            uint chunksSentSinceAck = SctpDataReceiver.IsNewer(_cumulativeAckTSN, lastSentTSN) ? unchecked(lastSentTSN - _cumulativeAckTSN) : 0;
            uint previousEnd = 0;

            foreach (var block in sackGapBlocks)
            {
                if (block.Start <= previousEnd || block.End < block.Start || block.End > chunksSentSinceAck)
                {
                    return false;
                }
                previousEnd = block.End;
            }

            return true;
        }

        /// <summary>
        /// Removes the chunks waiting for a SACK confirmation from the unconfirmed queue.
        /// </summary>
        /// <param name="sackTSN">The acknowledged TSN received from in a SACK from the remote peer.</param>
        /// <param name="acked">The chunks the SACK newly acknowledged, which the chunks removed are added to.
        /// Abandoned chunks are not.</param>
        private void RemoveAckedUnconfirmedChunks(uint sackTSN, ref SackAcknowledgements acked)
        {
            logger.LogTrace("SCTP data sender removing unconfirmed chunks cumulative ACK TSN {CumulativeAckTSN}, SACK TSN {SackTSN}.", _cumulativeAckTSN, sackTSN);

            lock (_partialReliabilityLock)
            {
                unchecked
                {
                    uint distance = SctpDataReceiver.GetDistance(_cumulativeAckTSN, sackTSN);

                    for (uint offset = 0; offset <= distance; offset++)
                    {
                        uint ackd = _cumulativeAckTSN + offset;
                        if (TryRemoveOutstanding(ackd, out var ackedChunk))
                        {
                            acked.Add(ackedChunk);
                        }
                        _missingChunks.TryRemove(ackd, out _);
                        _abandonedChunks.TryRemove(ackd, out _);
                    }

                    _cumulativeAckTSN = sackTSN;
                }
            }
        }

        /// <summary>
        /// Adds a chunk just given a TSN to the outstanding chunks. Send thread only.
        /// </summary>
        private void AddOutstanding(SctpDataChunk chunk)
        {
            lock (_outstandingLock)
            {
                if (_unconfirmedChunks.TryAdd(chunk.TSN, chunk))
                {
                    _outstandingBytes += (uint)chunk.UserData.Length;
                }
            }
        }

        /// <summary>
        /// Removes a chunk that has been acknowledged or abandoned from the outstanding chunks.
        /// </summary>
        /// <returns>True if the chunk was outstanding.</returns>
        private bool TryRemoveOutstanding(uint tsn, out SctpDataChunk chunk)
        {
            lock (_outstandingLock)
            {
                if (!_unconfirmedChunks.TryRemove(tsn, out chunk))
                {
                    return false;
                }

                _outstandingBytes -= (uint)chunk.UserData.Length;

                if (chunk.MarkedForRetransmit && _markedChunks.Remove(chunk))
                {
                    _markedBytes -= (uint)chunk.UserData.Length;
                    _markedCount = _markedChunks.Count;
                }

                return true;
            }
        }

        /// <summary>
        /// Marks an outstanding chunk for retransmission, which takes it out of flight until it is resent
        /// (RFC9260 6.2.1 C, 6.3.3 E3, 7.2.4).
        /// </summary>
        /// <returns>True if the chunk is outstanding and wasn't already marked.</returns>
        private bool TryMarkForRetransmit(SctpDataChunk chunk)
        {
            lock (_outstandingLock)
            {
                if (chunk.MarkedForRetransmit || !IsOutstanding(chunk))
                {
                    return false;
                }

                chunk.MarkedForRetransmit = true;
                _markedChunks.Add(chunk);
                _markedBytes += (uint)chunk.UserData.Length;
                _markedCount = _markedChunks.Count;
                return true;
            }
        }

        /// <summary>
        /// Clears the mark on a chunk about to be retransmitted, which puts it back in flight. Send thread only.
        /// </summary>
        /// <returns>True if the chunk is still outstanding and marked.</returns>
        private bool TryUnmarkForRetransmit(SctpDataChunk chunk)
        {
            lock (_outstandingLock)
            {
                if (!chunk.MarkedForRetransmit || !IsOutstanding(chunk))
                {
                    return false;
                }

                chunk.MarkedForRetransmit = false;
                _markedChunks.Remove(chunk);
                _markedBytes -= (uint)chunk.UserData.Length;
                _markedCount = _markedChunks.Count;
                return true;
            }
        }

        /// <summary>
        /// The chunks marked for retransmission, earliest TSN first. Send thread only.
        /// </summary>
        private List<SctpDataChunk> GetMarkedChunks()
        {
            List<SctpDataChunk> marked;

            lock (_outstandingLock)
            {
                marked = new List<SctpDataChunk>(_markedChunks);
            }

            uint cumAckTSN = EffectiveCumulativeAckTSN;
            marked.Sort((x, y) => unchecked(x.TSN - cumAckTSN).CompareTo(unchecked(y.TSN - cumAckTSN)));
            return marked;
        }

        private bool IsOutstanding(SctpDataChunk chunk) =>
            _unconfirmedChunks.TryGetValue(chunk.TSN, out var outstanding) && outstanding == chunk;

        /// <summary>
        /// Worker thread to process the send and retransmit queues.
        /// </summary>
        private void DoSend(object state)
        {
            logger.LogDebug("SCTP association data send thread started for association {AssociationID}.", _associationID);

            while (!_isClosed)
            {
                // Reset the sender wake event at the START of each iteration. Resetting
                // AFTER the send work introduces a lost-wakeup race with SACK arrival:
                // a SACK that fires _senderMre.Set() between the last chunk sent and
                // the Reset() gets its signal wiped by Reset(), and the thread then
                // blocks in _senderMre.Wait() for the full BURST_PERIOD_MILLISECONDS
                // even though more work is ready to go. On loopback where SACKs
                // round-trip in microseconds this window is hit almost every burst,
                // capping throughput at the RFC4960 §7.2.2 steady-state of roughly
                // MAX_BURST * MTU / BURST_PERIOD (~104 KB/s for MTU=1300, period=50ms).
                // Resetting first preserves any Set() that happens during send work so
                // Wait() returns immediately on the next iteration.
                _senderMre.Reset();

                // DateTime.Now calls have been a tiny bit expensive in the past so get a small saving by only
                // calling once per loop.
                DateTime now = DateTime.UtcNow;

                // Max.Burst limits the packets sent at a time (RFC9260 6.1 D); the congestion and receiver windows
                // are checked for each chunk.
                int burstSize = _inRetransmitMode ? 1 : _maxBurst;
                int chunksSent = 0;

                // The retransmission timer has expired if a chunk in flight has gone unacknowledged for
                // longer than the RTO. Chunks marked for retransmission are not in flight, so the ones still
                // waiting to be resent can't count as a further expiry.
                bool retransmissionTimerExpired = IsRetransmissionTimerExpired(now);

                if (retransmissionTimerExpired)
                {
                    // The timer reaction applies whether chunks are retransmitted or abandoned (RFC7496 3.1).
                    OnRetransmissionTimeout();

                    // An expiry makes every outstanding chunk due for retransmission (RFC4960 6.3.3 E3), so
                    // all are checked for abandonment and the rest are marked to be resent.
                    foreach (var chunk in _unconfirmedChunks.Values.ToList())
                    {
                        if (!_unconfirmedChunks.ContainsKey(chunk.TSN))
                        {
                            // Acknowledged, or abandoned with an earlier fragment of its message.
                            continue;
                        }

                        if (MustAbandon(chunk, now))
                        {
                            AbandonMessage(chunk.OutboundMessage);
                        }
                        else
                        {
                            TryMarkForRetransmit(chunk);
                        }
                    }

                    // Every chunk left is marked, so none in flight was sent before now.
                    _unmarkedChunksSentFrom = now;
                }

                // After a timeout only one packet is in flight until data is acknowledged (RFC9260 7.2.1, 7.2.3).
                bool mayTransmit = !_inRetransmitMode || FlightBytes == 0;

                // Rule C: chunks marked for retransmission go first, earliest first, limited by the congestion window.
                // Straight after an expiry cwnd is one MTU (RFC9260 7.2.3), and the chunks that don't fit go as SACKs
                // open the window.
                if (mayTransmit && _markedCount > 0)
                {
                    foreach (var chunk in GetMarkedChunks())
                    {
                        // A fast retransmit starting Fast Recovery doesn't wait for the congestion window (RFC9260 7.2.4
                        // step 3).
                        if (chunksSent >= burstSize || (!_fastRetransmitPending && FlightBytes >= _congestionWindow))
                        {
                            break;
                        }

                        if (!_unconfirmedChunks.ContainsKey(chunk.TSN))
                        {
                            // Acknowledged or abandoned since the snapshot.
                            continue;
                        }

                        if (MustAbandon(chunk, now))
                        {
                            // For a fast retransmit the congestion window was already reduced on the third miss
                            // indication, as RFC3758 3.5 F5 and RFC7496 3.1 require for an abandoned chunk.
                            AbandonMessage(chunk.OutboundMessage);
                            continue;
                        }

                        if (!TryUnmarkForRetransmit(chunk))
                        {
                            continue;
                        }

                        _fastRetransmitPending = false;
                        chunk.LastSentAt = DateTime.UtcNow;
                        chunk.SendCount += 1;
                        chunk.LastSendSequence = unchecked(++_sendSequence);
                        RequestImmediateSackIfWindowFull(chunk);

                        // The retransmission needs three miss indications of its own to be resent again.
                        _missingChunks.TryRemove(chunk.TSN, out _);

                        logger.LogTrace("SCTP retransmitting data chunk for TSN {TSN}, data length {DataLength}, flags {ChunkFlags}, send count {SendCount}.", chunk.TSN, chunk.UserData.Length, chunk.ChunkFlags, chunk.SendCount);

                        _sendDataChunk(chunk);
                        chunksSent++;
                    }
                }

                // New data only goes once nothing is waiting to be retransmitted (rule C).
                if (mayTransmit && _markedCount == 0)
                {
                    // Rule B: new data goes while the flightsize is under cwnd, so the last chunk can take it past
                    // cwnd by less than a chunk. Rule D: no more than Max.Burst packets at a time.
                    while (chunksSent < burstSize && FlightBytes < _congestionWindow && _sendQueue.TryPeek(out var next))
                    {
                        // Rule A: new data only goes if the peer's receive window has room for it, except a zero
                        // window probe.
                        bool isZeroWindowProbe = false;

                        if (next.Payload.Length > ReceiverWindow)
                        {
                            if (!IsZeroWindowProbeDue(now))
                            {
                                break;
                            }

                            isZeroWindowProbe = true;
                        }
                        else
                        {
                            _zeroWindowProbeScheduled = false;
                        }

                        if (!_sendQueue.TryDequeue(out var fragment))
                        {
                            break;
                        }

                        Interlocked.Add(ref _bufferedAmount, -fragment.Payload.Length);

                        if (!TryAssignTsn(fragment, now, out var dataChunk))
                        {
                            continue;
                        }

                        dataChunk.LastSentAt = DateTime.UtcNow;
                        dataChunk.SendCount = 1;
                        dataChunk.LastSendSequence = unchecked(++_sendSequence);
                        AddOutstanding(dataChunk);
                        RequestImmediateSackIfWindowFull(dataChunk);

                        logger.LogTrace("SCTP sending data chunk for TSN {TSN}, data length {UserDataLength}, flags {ChunkFlags:X2}, send count {SendCount}{Probe}.", dataChunk.TSN, dataChunk.UserData.Length, dataChunk.ChunkFlags, dataChunk.SendCount, isZeroWindowProbe ? ", zero window probe" : string.Empty);

                        _sendDataChunk(dataChunk);
                        chunksSent++;

                        if (isZeroWindowProbe)
                        {
                            // Further probes at doubling intervals, while the window stays closed.
                            _zeroWindowProbeIntervalMilliseconds = Math.Min(_zeroWindowProbeIntervalMilliseconds * 2, _rtoMaximumMilliseconds);
                            _zeroWindowProbeAt = now.AddMilliseconds(_zeroWindowProbeIntervalMilliseconds);
                            break;
                        }
                    }
                }

                if (_peerSupportsForwardTsn)
                {
                    if (IsForwardTsnTimerExpired(now))
                    {
                        // RFC3758 3.5 C5: the FORWARD TSN is covered by the retransmission timer, so if
                        // a DATA chunk expired in this pass it is the same expiry.
                        if (!retransmissionTimerExpired)
                        {
                            OnRetransmissionTimeout();
                        }

                        SendForwardTsnIfRequired(ForwardTsnTrigger.RetransmissionTimeout, now);
                    }
                    else if (_abandonedSinceForwardTsnCheck)
                    {
                        SendForwardTsnIfRequired(ForwardTsnTrigger.Abandonment, now);
                    }

                    _abandonedSinceForwardTsnCheck = false;
                }

                int wait = GetSendWaitMilliseconds(now);

                _senderMre.Wait(wait);
            }

            logger.LogDebug("SCTP association data send thread stopped for association {AssociationID}.", _associationID);
        }

        /// <summary>
        /// Sets the retransmission timeouts, see <see cref="SctpAssociation.SetRetransmissionTimeouts"/>.
        /// </summary>
        internal void SetRetransmissionTimeouts(int initialMilliseconds, int minimumMilliseconds, int maximumMilliseconds)
        {
            _rtoInitialMilliseconds = initialMilliseconds;
            _rtoMinimumMilliseconds = minimumMilliseconds;
            _rtoMaximumMilliseconds = maximumMilliseconds;
        }

        /// <summary>
        /// Determines how many milliseconds the send thread should wait before the next send attempt.
        /// </summary>
        private int GetSendWaitMilliseconds(DateTime now)
        {
            int wait;

            if (!_sendQueue.IsEmpty || _markedCount > 0)
            {
                if (CanSendMore())
                {
                    // Held back by Max.Burst.
                    wait = _burstPeriodMilliseconds;
                }
                else
                {
                    // Until a SACK opens a window, checking the retransmission timer meanwhile.
                    wait = _rtoMinimumMilliseconds;

                    if (_zeroWindowProbeScheduled && _unconfirmedChunks.IsEmpty)
                    {
                        wait = Math.Min(wait, Math.Max(1, (int)Math.Ceiling((_zeroWindowProbeAt - now).TotalMilliseconds)));
                    }
                }
            }
            else if (!_unconfirmedChunks.IsEmpty)
            {
                wait = (int)CurrentRetransmissionTimeout;
            }
            else
            {
                wait = _rtoInitialMilliseconds;
            }

            if (!_unconfirmedChunks.IsEmpty)
            {
                // The retransmission timer runs from when the earliest chunk in flight was sent, not from now.
                double untilExpiry = CurrentRetransmissionTimeout - (DateTime.UtcNow - _unmarkedChunksSentFrom).TotalMilliseconds;
                wait = Math.Min(wait, (int)Math.Ceiling(Math.Max(1, untilExpiry)));
            }

            if (_peerSupportsForwardTsn && IsForwardTsnOutstanding())
            {
                // Abandoned chunks are no longer outstanding so wake for the FORWARD TSN timer instead.
                wait = Math.Min(wait, (int)CurrentRetransmissionTimeout);
            }

            return wait;
        }

        /// <summary>
        /// Whether the congestion and receiver windows let anything more be sent now. Send thread only.
        /// </summary>
        private bool CanSendMore()
        {
            uint flightBytes = FlightBytes;

            if ((_inRetransmitMode && flightBytes > 0) || flightBytes >= _congestionWindow)
            {
                return false;
            }

            return _markedCount > 0 ||
                (_sendQueue.TryPeek(out var next) && next.Payload.Length <= ReceiverWindow);
        }

        /// <summary>
        /// Asks for the SACK of a chunk about to be sent without delay if nothing more can go until it arrives: the chunk
        /// fills the congestion or receiver window (RFC9260 6.1), or it's the only packet allowed after a timeout. The
        /// peer can otherwise delay it for 200 ms or more (RFC9260 6.2). Send thread only.
        /// </summary>
        private void RequestImmediateSackIfWindowFull(SctpDataChunk chunk)
        {
            if (_inRetransmitMode || FlightBytes >= _congestionWindow || ReceiverWindow == 0)
            {
                chunk.ChunkFlags |= SctpDataChunk.IMMEDIATE_SACK_FLAG;
            }
        }

        /// <summary>
        /// Checks for an outstanding chunk, not marked for retransmission, that was sent more than RTO
        /// ago. The chunks are only looked through once the earliest of them could have been sent that
        /// long ago, so not on every pass of the send loop. Send thread only.
        /// </summary>
        private bool IsRetransmissionTimerExpired(DateTime now)
        {
            if (_unconfirmedChunks.IsEmpty)
            {
                _unmarkedChunksSentFrom = now;
                return false;
            }

            double rto = CurrentRetransmissionTimeout;

            if ((now - _unmarkedChunksSentFrom).TotalMilliseconds <= rto)
            {
                return false;
            }

            DateTime earliest = now;

            foreach (var entry in _unconfirmedChunks)
            {
                var chunk = entry.Value;

                if (!chunk.MarkedForRetransmit)
                {
                    if ((now - chunk.LastSentAt).TotalMilliseconds > rto)
                    {
                        return true;
                    }

                    if (chunk.LastSentAt < earliest)
                    {
                        earliest = chunk.LastSentAt;
                    }
                }
            }

            // Chunks sent from now on, first sends and retransmissions, are sent later than this.
            _unmarkedChunksSentFrom = earliest;
            return false;
        }

        /// <summary>
        /// Whether a zero window probe can go now: a new DATA chunk the peer's receive window has no room
        /// for. Probes are only sent with nothing outstanding, the first one RTO after the window is found
        /// closed and the next ones at doubling intervals (RFC9260 6.1 A). Send thread only.
        /// </summary>
        private bool IsZeroWindowProbeDue(DateTime now)
        {
            if (!_unconfirmedChunks.IsEmpty)
            {
                // The SACKs for the chunks outstanding will update the window.
                return false;
            }

            if (!_zeroWindowProbeScheduled)
            {
                _zeroWindowProbeScheduled = true;
                _zeroWindowProbeIntervalMilliseconds = CurrentRetransmissionTimeout;
                _zeroWindowProbeAt = now.AddMilliseconds(_zeroWindowProbeIntervalMilliseconds);

                logger.LogDebug("SCTP sender for association {AssociationID} found the peer's receive window closed, a_rwnd {ARwnd}, zero window probe in {ProbeInterval:F0} ms.", _associationID, _peerARwnd, _zeroWindowProbeIntervalMilliseconds);
                return false;
            }

            return now >= _zeroWindowProbeAt;
        }

        private double CurrentRetransmissionTimeout => _hasRoundTripTime ? _rto : _rtoInitialMilliseconds;

        /// <summary>
        /// The cumulative TSN ACK point, or the TSN before the initial TSN if no SACK has arrived.
        /// </summary>
        private uint EffectiveCumulativeAckTSN => _gotFirstSACK ? _cumulativeAckTSN : unchecked(_initialTSN - 1);

        /// <summary>
        /// Applies the retransmission timer expiry rules. Called once per expiry: an expiry marks every
        /// outstanding chunk for retransmission and marked chunks can't expire, so the chunks left over
        /// after the first retransmission don't back the timer off again. A retransmission that goes
        /// unacknowledged for the backed off RTO is a new expiry.
        /// </summary>
        private void OnRetransmissionTimeout()
        {
            if (_inRetransmitMode == false)
            {
                logger.LogTrace("SCTP sender entering retransmit mode.");
                _inRetransmitMode = true;
            }

            // When the T3-rtx timer expires on an address, SCTP should perform slow start.
            // RFC9260 7.2.3
            _slowStartThreshold = (uint)Math.Max(_congestionWindow / 2, 4 * _defaultMTU);
            _congestionWindow = _defaultMTU;
            _partialBytesAcked = 0;

            // Slow start doesn't increase the window in Fast Recovery (RFC9260 7.2.1), and the expiry means the fast
            // retransmits didn't repair the losses.
            _inFastRecoveryMode = false;

            // For the destination address for which the timer expires, set RTO <- RTO * 2("back off the timer")
            // RFC4960 6.3.3 E2
            if (_hasRoundTripTime)
            {
                _rto = Math.Min(_rtoMaximumMilliseconds, _rto * 2);
            }
        }

        /// <summary>
        /// Takes the next queued fragment and turns it into a DATA chunk with a TSN, or drops it if
        /// its message has expired or been abandoned. Send thread only.
        /// </summary>
        /// <returns>True if the fragment should be transmitted, false if it was dropped.</returns>
        private bool TryAssignTsn(SctpPendingFragment fragment, DateTime now, out SctpDataChunk dataChunk)
        {
            var message = fragment.Message;

            if (fragment.Begining)
            {
                _messageInProgress = message;
                _messageInProgressFullyAssigned = false;

                // RFC3758 4.1 TR3: an expired message is not assigned a TSN. Allowed without
                // FORWARD TSN support as nothing about the message has reached the peer.
                _discardMessageInProgress = SctpPartialReliabilityRules.IsLifetimeExpired(message, now);

                if (_discardMessageInProgress)
                {
                    logger.LogDebug("SCTP sender dropped expired message on stream {StreamID} before it was sent.", message.StreamID);
                }
                else
                {
                    // Unordered messages do not consume a stream sequence number.
                    _messageInProgressSeqNum = message.Unordered ? (ushort)0 : GetNextStreamSeqNum(message.StreamID);
                }
            }
            else if (_discardMessageInProgress == false &&
                _peerSupportsForwardTsn &&
                SctpPartialReliabilityRules.IsLifetimeExpired(message, now))
            {
                // RFC3758 4.1 TR4: earlier fragments already have TSNs so the whole message is abandoned.
                AbandonUnsentFragment(fragment);
                AbandonMessage(message);
            }

            if (_discardMessageInProgress)
            {
                dataChunk = null;
                return false;
            }

            dataChunk = CreateDataChunk(fragment);
            return true;
        }

        /// <summary>
        /// Assigns the next TSN to a fragment of the message in progress. Send thread only.
        /// </summary>
        private SctpDataChunk CreateDataChunk(SctpPendingFragment fragment)
        {
            var message = fragment.Message;

            var dataChunk =
                new SctpDataChunk(
                    message.Unordered,
                    fragment.Begining,
                    fragment.Ending,
                    TSN,
                    message.StreamID,
                    _messageInProgressSeqNum,
                    message.PPID,
                    fragment.Payload)
                {
                    OutboundMessage = message
                };

            TSN = (TSN == UInt32.MaxValue) ? 0 : TSN + 1;
            _messageInProgressFullyAssigned = fragment.Ending;

            return dataChunk;
        }

        private ushort GetNextStreamSeqNum(ushort streamID)
        {
            unchecked
            {
                ushort seqnum = _streamSeqnums.TryGetValue(streamID, out var last) ? (ushort)(last + 1) : (ushort)0;
                _streamSeqnums[streamID] = seqnum;
                return seqnum;
            }
        }

        /// <summary>
        /// Whether a chunk due for retransmission must be abandoned instead. Partially reliable
        /// messages are only abandoned when the peer can be told with a FORWARD TSN.
        /// </summary>
        private bool MustAbandon(SctpDataChunk chunk, DateTime now) =>
            _peerSupportsForwardTsn &&
            chunk.OutboundMessage != null &&
            SctpPartialReliabilityRules.MustAbandonInsteadOfRetransmit(chunk.OutboundMessage, chunk.SendCount, now);

        /// <summary>
        /// Abandons every outstanding chunk of a message (RFC3758 3.5 A2, A3) and, if the message
        /// is still being fragmented, drops its remaining fragments. Send thread only.
        /// </summary>
        private void AbandonMessage(SctpOutboundMessage message)
        {
            int count = 0;

            lock (_partialReliabilityLock)
            {
                foreach (var chunk in _unconfirmedChunks.Values)
                {
                    if (chunk.OutboundMessage == message && TryRemoveOutstanding(chunk.TSN, out var abandoned))
                    {
                        _abandonedChunks.TryAdd(abandoned.TSN, abandoned);
                        _missingChunks.TryRemove(abandoned.TSN, out _);
                        count++;
                    }
                }
            }

            // Fragments of one message are queued contiguously, so the head of the queue is its next fragment.
            if (message == _messageInProgress &&
                !_messageInProgressFullyAssigned &&
                !_discardMessageInProgress &&
                _sendQueue.TryDequeue(out var nextFragment))
            {
                Interlocked.Add(ref _bufferedAmount, -nextFragment.Payload.Length);
                AbandonUnsentFragment(nextFragment);
                count++;
            }

            _abandonedSinceForwardTsnCheck = true;

            logger.LogDebug("SCTP sender abandoned {Count} chunk(s) of a message on stream {StreamID}.", count, message.StreamID);
        }

        /// <summary>
        /// Gives an unsent fragment of the message in progress a TSN and abandons it without sending
        /// it, then drops the message's remaining fragments. Without this, if every fragment already
        /// sent has been acknowledged, no FORWARD TSN would tell the peer to drop the partial message
        /// or skip its stream sequence number. Send thread only.
        /// </summary>
        private void AbandonUnsentFragment(SctpPendingFragment fragment)
        {
            var abandoned = CreateDataChunk(fragment);

            lock (_partialReliabilityLock)
            {
                _abandonedChunks.TryAdd(abandoned.TSN, abandoned);
            }

            _discardMessageInProgress = true;
        }

        private bool IsForwardTsnOutstanding()
        {
            lock (_partialReliabilityLock)
            {
                return _hasSentForwardTsn && SctpDataReceiver.IsNewer(EffectiveCumulativeAckTSN, _lastForwardTsnCumulativeTSN);
            }
        }

        private bool IsForwardTsnTimerExpired(DateTime now)
        {
            lock (_partialReliabilityLock)
            {
                return _hasSentForwardTsn &&
                    SctpDataReceiver.IsNewer(EffectiveCumulativeAckTSN, _lastForwardTsnCumulativeTSN) &&
                    (now - _lastForwardTsnSentAt).TotalMilliseconds > CurrentRetransmissionTimeout;
            }
        }

        /// <summary>
        /// Advances the Advanced.Peer.Ack.Point and sends a FORWARD TSN if it is ahead of the
        /// cumulative TSN ACK (RFC3758 3.5 C1-C5).
        /// </summary>
        private void SendForwardTsnIfRequired(ForwardTsnTrigger trigger, DateTime now)
        {
            SctpForwardCumulativeTSNChunk forwardTsn;

            lock (_partialReliabilityLock)
            {
                forwardTsn = GetForwardTsnIfRequired(trigger, now);
            }

            if (forwardTsn != null)
            {
                logger.LogTrace("SCTP sending FORWARD TSN {NewCumulativeTSN} with {StreamCount} stream(s), trigger {Trigger}.", forwardTsn.NewCumulativeTSN, forwardTsn.StreamSequences.Count, trigger);
                _sendForwardTsnChunk?.Invoke(forwardTsn);
            }
        }

        /// <summary>
        /// Must be called holding the partial reliability lock.
        /// </summary>
        private SctpForwardCumulativeTSNChunk GetForwardTsnIfRequired(ForwardTsnTrigger trigger, DateTime now)
        {
            unchecked
            {
                uint cumAckTSN = EffectiveCumulativeAckTSN;

                // C1
                if (SctpDataReceiver.IsNewer(_advancedPeerAckPoint, cumAckTSN))
                {
                    _advancedPeerAckPoint = cumAckTSN;
                }

                // C2
                while (_abandonedChunks.ContainsKey(_advancedPeerAckPoint + 1))
                {
                    _advancedPeerAckPoint++;
                }

                // C3
                if (!SctpDataReceiver.IsNewer(cumAckTSN, _advancedPeerAckPoint))
                {
                    return null;
                }

                // C4: one entry per ordered stream with the highest skipped sequence number, and the
                // ack point is lowered if the entries would not fit in a single packet.
                // At least one entry so a stream is always reported, even with an unrealistically small MTU.
                int maxStreamEntries = Math.Max(1, (_defaultMTU - SctpHeader.SCTP_HEADER_LENGTH - SctpForwardCumulativeTSNChunk.GetChunkLength(0))
                    / SctpForwardCumulativeTSNChunk.STREAM_SEQUENCE_LENGTH);
                var streamOrder = new List<ushort>();
                var streamSeqNums = new Dictionary<ushort, ushort>();
                uint newCumulativeTSN = cumAckTSN;

                for (uint tsn = cumAckTSN + 1; ; tsn++)
                {
                    if (!_abandonedChunks.TryGetValue(tsn, out var abandoned))
                    {
                        break;
                    }

                    if (!abandoned.Unordered)
                    {
                        if (!streamSeqNums.ContainsKey(abandoned.StreamID))
                        {
                            if (streamOrder.Count == maxStreamEntries)
                            {
                                break;
                            }

                            streamOrder.Add(abandoned.StreamID);
                        }

                        // Ordered sequence numbers rise with TSN on a stream so the last one is the highest.
                        streamSeqNums[abandoned.StreamID] = abandoned.StreamSeqNum;
                    }

                    newCumulativeTSN = tsn;

                    if (tsn == _advancedPeerAckPoint)
                    {
                        break;
                    }
                }

                _advancedPeerAckPoint = newCumulativeTSN;

                // F2 implementation note: a duplicate is only resent after a round trip unless the
                // retransmission timer has expired.
                double roundTripMilliseconds = _hasRoundTripTime ? _smoothedRoundTripTime : _rtoInitialMilliseconds;
                if (trigger != ForwardTsnTrigger.RetransmissionTimeout &&
                    _hasSentForwardTsn &&
                    _lastForwardTsnCumulativeTSN == newCumulativeTSN &&
                    (now - _lastForwardTsnSentAt).TotalMilliseconds < roundTripMilliseconds)
                {
                    return null;
                }

                _hasSentForwardTsn = true;
                _lastForwardTsnCumulativeTSN = newCumulativeTSN;
                _lastForwardTsnSentAt = now;

                return new SctpForwardCumulativeTSNChunk(
                    newCumulativeTSN,
                    streamOrder.Select(id => new SctpForwardTsnStreamSequence(id, streamSeqNums[id])).ToList());
            }
        }

        /// <summary>
        /// Updates the round trip time. 
        /// See https://datatracker.ietf.org/doc/html/rfc4960#section-6.3.1
        /// </summary>
        /// <param name="acknowledgedChunk">The last sent and acknowledged chunk used to calculate the round trip time</param>
        private void UpdateRoundTripTime(SctpDataChunk acknowledgedChunk)
        {
            // rfc 4960 6.3.1 C5: RTT measurements MUST NOT be made using packets that were retransmitted
            if (acknowledgedChunk.SendCount > 1)
            {
                return;
            }

            var rttMilliseconds = (DateTime.UtcNow - acknowledgedChunk.LastSentAt).TotalMilliseconds;

            if (!_hasRoundTripTime)
            {
                // rfc 4960 6.3.1 C2
                _smoothedRoundTripTime = rttMilliseconds;
                _roundTripTimeVariation = rttMilliseconds / 2;
                _rto = _smoothedRoundTripTime + 4 * _roundTripTimeVariation;
                _hasRoundTripTime = true;
            }
            else
            {
                // rfc 4960 6.3.1 C3
                _roundTripTimeVariation = (1 - _rtoBeta) * _roundTripTimeVariation + _rtoBeta * Math.Abs(_smoothedRoundTripTime - rttMilliseconds);
                _smoothedRoundTripTime = (1 - _rtoAlpha) * _smoothedRoundTripTime + _rtoAlpha * rttMilliseconds;
                _rto = _smoothedRoundTripTime + 4 * _roundTripTimeVariation;
            }

            // rfc 4960 6.3.1 C6-7
            _rto = Math.Min(Math.Max(_rto, _rtoMinimumMilliseconds), _rtoMaximumMilliseconds);
        }

        /// <summary>
        /// Increases the congestion window for the data a SACK newly acknowledged (RFC9260 7.2.1, 7.2.2). It
        /// only grows while it is being fully used, so a sender held back by the peer's receive window or
        /// by the application doesn't grow it past what the path has been shown to carry.
        /// </summary>
        /// <param name="ackedBytes">The bytes of user data the SACK newly acknowledged.</param>
        /// <param name="flightBytesBeforeSack">The flightsize before the SACK.</param>
        /// <param name="inFastRecovery">Whether the sender was in Fast Recovery, before any loss the SACK reports.</param>
        private void IncreaseCongestionWindow(uint ackedBytes, uint flightBytesBeforeSack, bool inFastRecovery)
        {
            // Rule B (RFC9260 6.1) lets the last chunk sent take the flightsize past cwnd, so a sender
            // that cwnd is holding back reaches it.
            bool fullyUsed = flightBytesBeforeSack >= _congestionWindow;

            if (_congestionWindow <= _slowStartThreshold)
            {
                // Slow start, RFC9260 7.2.1: only while cwnd is fully used and not in Fast Recovery, by at most
                // the bytes acknowledged and at most one PMDCS (L = 1).
                if (fullyUsed && !inFastRecovery)
                {
                    uint increasedCwnd = _congestionWindow + Math.Min(ackedBytes, (uint)_defaultMTU);

                    logger.LogTrace("SCTP sender congestion window in slow-start increased from {OldCwnd} to {NewCwnd}.", _congestionWindow, increasedCwnd);

                    _congestionWindow = increasedCwnd;
                }
            }
            else
            {
                // Congestion avoidance, RFC9260 7.2.2: one PMDCS for each cwnd of data acknowledged while cwnd
                // is fully used, so at most one PMDCS per round trip. partial_bytes_acked counts user data,
                // without the chunk headers, as the flightsize and cwnd do here.
                _partialBytesAcked += ackedBytes;

                if (_partialBytesAcked >= _congestionWindow && fullyUsed)
                {
                    _partialBytesAcked -= _congestionWindow;
                    _congestionWindow += _defaultMTU;

                    logger.LogTrace("SCTP sender congestion window in congestion avoidance increased to {NewCwnd}.", _congestionWindow);
                }
                else if (_partialBytesAcked > _congestionWindow && !fullyUsed)
                {
                    _partialBytesAcked = _congestionWindow;
                }
            }
        }
    }
}
