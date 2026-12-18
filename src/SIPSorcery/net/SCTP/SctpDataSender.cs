//-----------------------------------------------------------------------------
// Filename: SctpDataSender.cs
//
// Description: This class manages sending data chunks to an association's
// remote peer.
//
// Remarks: Most of the logic for this class is specified in
// https://tools.ietf.org/html/rfc4960#section-6.1. The partial reliability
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
        /// Used to limit the number of packets that are sent at any one time, i.e. when 
        /// the transmit timer fires do not send more than this many packets.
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
        private int _lastAckedDataChunkSize;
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
        /// The current Advertised Receiver Window Credit for the remote peer.
        /// This value represents the dedicated  buffer space on the remote peer, 
        /// in number of bytes, that will be used for the receive buffer for DATA 
        /// chunks sent to it.
        /// </summary>
        internal uint _receiverWindow;

        /// <summary>
        /// Slow-start threshold (ssthresh, in bytes), which is used by the
        /// sender to distinguish slow-start and congestion avoidance phases.
        /// </summary>
        private uint _slowStartThreshold;

        /// <summary>
        /// The initial Advertised Receiver Window Credit for the remote peer.
        /// This value represents the dedicated  buffer space on the remote peer, 
        /// in number of bytes, that will be used for the receive buffer for DATA 
        /// chunks sent to it.
        /// </summary>
        private uint _initialRemoteARwnd;

        internal int _burstPeriodMilliseconds = BURST_PERIOD_MILLISECONDS;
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
        /// A count of the bytes currently in-flight to the remote peer.
        /// </summary>
        internal uint _outstandingBytes =>
            (uint)(_unconfirmedChunks.Sum(x => x.Value.UserData.Length));

        /// <summary>
        /// The outstanding bytes less those of chunks marked for retransmission, which are not
        /// in the network until they are resent. This is what the congestion window limits.
        /// </summary>
        private uint FlightBytes =>
            (uint)(_unconfirmedChunks.Where(x => !x.Value.MarkedForRetransmit).Sum(x => x.Value.UserData.Length));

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
        /// The total size (in bytes) of queued user data that will be sent to the peer.
        /// </summary>
        public ulong BufferedAmount => (ulong)_sendQueue.Sum(x => x.Payload.Length);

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
            _initialRemoteARwnd = remoteARwnd;
            _receiverWindow = remoteARwnd;
            _sendForwardTsnChunk = sendForwardTsnChunk;

            // RFC4960 7.2.1 (point 1)
            _congestionWindow = (uint)(Math.Min(4 * _defaultMTU, Math.Max(2 * _defaultMTU, CONGESTION_WINDOW_FACTOR)));

            // RFC4960 7.2.1 (point 3)
            _slowStartThreshold = _initialRemoteARwnd;
        }

        public void SetReceiverWindow(uint remoteARwnd)
        {
            _initialRemoteARwnd = remoteARwnd;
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
                if (_inRetransmitMode)
                {
                    logger.LogTrace("SCTP sender exiting retransmit mode.");
                    _inRetransmitMode = false;
                }

                unchecked
                {
                    // Before the first SACK the cumulative ACK is the initial TSN minus one (RFC9260 3.3.4), not
                    // _cumulativeAckTSN, which is still 0 then. Measuring from 0 let the first SACK acknowledge
                    // up to 2^31 chunks that were never sent.
                    uint cumAckTSNBeforeSackProcessing = EffectiveCumulativeAckTSN;
                    uint lastSentTSN = TSN - 1;

                    // A SACK can acknowledge the chunks sent since the cumulative ACK, and no further.
                    uint maxTSNDistance = SctpDataReceiver.GetDistance(cumAckTSNBeforeSackProcessing, lastSentTSN);
                    bool processGapReports = true;
                    uint newlyAckedBytes = 0;

                    if (_unconfirmedChunks.TryGetValue(sack.CumulativeTsnAck, out var result))
                    {
                        // Don't include retransmits in round trip calculation
                        if (result.SendCount == 1)
                        {
                            UpdateRoundTripTime(result);
                        }

                        _lastAckedDataChunkSize = result.UserData.Length;
                    }

                    if (cumAckTSNBeforeSackProcessing != sack.CumulativeTsnAck &&
                        SctpDataReceiver.GetDistance(cumAckTSNBeforeSackProcessing, sack.CumulativeTsnAck) > maxTSNDistance)
                    {
                        // The gap reports are offsets from this cumulative ACK, so they can't be used either.
                        logger.LogWarning("SCTP SACK TSN from remote peer of {CumulativeTsnAck} was too distant from the expected {CumulativeAckTSN}, ignoring.", sack.CumulativeTsnAck, cumAckTSNBeforeSackProcessing);
                        processGapReports = false;
                    }
                    else if (cumAckTSNBeforeSackProcessing != sack.CumulativeTsnAck &&
                        !SctpDataReceiver.IsNewer(cumAckTSNBeforeSackProcessing, sack.CumulativeTsnAck))
                    {
                        logger.LogWarning("SCTP SACK TSN from remote peer of {CumulativeTsnAck} was behind expected {CumulativeAckTSN}, ignoring.", sack.CumulativeTsnAck, cumAckTSNBeforeSackProcessing);
                        processGapReports = false;
                    }
                    else
                    {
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

                        newlyAckedBytes += RemoveAckedUnconfirmedChunks(sack.CumulativeTsnAck);
                    }

                    if (sack.DuplicateTSN.Count > 0)
                    {
                        // The remote is reporting that we have sent a duplicate TSN. 
                        // This is probably because a SACK chunk was dropped. 
                        // Ensure that we stop sending the duplicate.
                        foreach (uint duplicateTSN in sack.DuplicateTSN)
                        {
                            _unconfirmedChunks.TryRemove(duplicateTSN, out _);
                            _missingChunks.TryRemove(duplicateTSN, out _);
                        }
                    }


                    // Check gap reports. Only process them if the cumulative ACK TSN was acceptable.
                    if (processGapReports && sack.GapAckBlocks.Count > 0)
                    {
                        bool didIncrementCumAckTSN = SctpDataReceiver.IsNewer(cumAckTSNBeforeSackProcessing, _cumulativeAckTSN);
                        newlyAckedBytes += ProcessGapReports(sack.GapAckBlocks, maxTSNDistance, didIncrementCumAckTSN);
                    }

                    // rfc4960 6.2.1 D iv
                    // If the Cumulative TSN Ack matches or exceeds the Fast Recovery exitpoint(Section 7.2.4), Fast Recovery is exited.
                    if (_inFastRecoveryMode && SctpDataReceiver.IsNewerOrEqual(_fastRecoveryExitPoint, _cumulativeAckTSN))
                    {
                        logger.LogTrace("SCTP sender exiting fast recovery at TSN {FastRecoveryExitPoint}", _fastRecoveryExitPoint);
                        _inFastRecoveryMode = false;
                    }

                    _receiverWindow = CalculateReceiverWindow(sack.ARwnd);

                    // A SACK that only covers abandoned chunks MUST NOT advance cwnd (RFC3758 3.5 A2).
                    if (newlyAckedBytes > 0)
                    {
                        _congestionWindow = CalculateCongestionWindow(_lastAckedDataChunkSize);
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
        /// <returns>The number of user data bytes newly acknowledged by the gap reports.</returns>
        private uint ProcessGapReports(List<SctpTsnGapBlock> sackGapBlocks, uint maxTSNDistance, bool didSackIncrementTSN)
        {
            // Receivers list the blocks in ascending order, but earlier versions of SIPSorcery's listed them by
            // TSN, so out of order after the TSN wrapped around to 0. Everything below needs them in order.
            sackGapBlocks = sackGapBlocks.OrderBy(block => block.Start).ToList();

            if (!AreGapBlocksValid(sackGapBlocks))
            {
                logger.LogWarning("SCTP SACK gap report has blocks that overlap or cover chunks that were not sent, ignoring the gap report.");
                return 0;
            }

            uint lastAckTSN = _cumulativeAckTSN;
            uint newlyAckedBytes = 0;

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
                        if (_unconfirmedChunks.TryRemove(goodTSN, out var ackedChunk))
                        {
                            newlyAckedBytes += (uint)ackedChunk.UserData.Length;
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
                            if (!_missingChunks.TryGetValue(missingTSN, out int missCount))
                            {
                                if (_abandonedChunks.ContainsKey(missingTSN))
                                {
                                    // Abandoned, the FORWARD TSN will tell the peer to stop reporting it.
                                }
                                else if (!_unconfirmedChunks.ContainsKey(missingTSN))
                                {
                                    // What to do? Can't retransmit a chunk that's no longer available. 
                                    // Hope it's a transient error from a duplicate or out of order SACK.
                                    // TODO: Maybe keep count of how many time this occurs and send an ABORT if it
                                    // gets to a certain threshold.
                                    logger.LogWarning("SCTP SACK gap report reported missing TSN of {MissingTSN} but no matching unconfirmed chunk available.", missingTSN);
                                    break;
                                }
                                else
                                {
                                    logger.LogTrace("SCTP SACK gap adding retransmit entry for TSN {MissingTSN}.", missingTSN);
                                    _missingChunks.TryAdd(missingTSN, 1);
                                }
                            }
                            else if (
                                // If an endpoint is in Fast Recovery and a SACK arrives that advances the Cumulative TSN Ack
                                // Point, the miss indications are incremented for all TSNs reported missing in the SACK.
                                (_inFastRecoveryMode && didSackIncrementTSN) ||
                                //  For each incoming SACK, miss indications are incremented only
                                //  for missing TSNs prior to the highest TSN newly acknowledged in the SACK.
                                SctpDataReceiver.IsNewer(missingTSN, highestTsnNewlyAcknowledged))
                            {
                                _missingChunks.TryUpdate(missingTSN, missCount + 1, missCount);

                                // rfc 7.2.4: When the third consecutive miss indication is received for a TSN(s), the data sender shall do the following...
                                if (missCount + 1 == 3)
                                {
                                    if (!_inFastRecoveryMode) // RFC4960 7.2.4 (2)
                                    {
                                        _inFastRecoveryMode = true;
                                        // mark the highest outstanding TSN as the Fast Recovery exit point
                                        _fastRecoveryExitPoint = _cumulativeAckTSN + sackGapBlocks.Last().End;

                                        logger.LogTrace("SCTP sender entering fast recovery mode due to missing TSN {MissingTSN}. Fast recovery exit point {FastRecoveryExitPoint}.", missingTSN, _fastRecoveryExitPoint);
                                        // RFC4960 7.2.3
                                        _slowStartThreshold = (uint)Math.Max(_congestionWindow / 2, 4 * _defaultMTU);
                                        _congestionWindow = _defaultMTU;
                                    }
                                }
                            }

                            missingTSN++;
                        }
                    }

                    lastAckTSN = _cumulativeAckTSN + gapBlock.End;
                }
            }

            return newlyAckedBytes;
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
        /// <returns>The number of user data bytes newly acknowledged, excluding abandoned chunks.</returns>
        private uint RemoveAckedUnconfirmedChunks(uint sackTSN)
        {
            logger.LogTrace("SCTP data sender removing unconfirmed chunks cumulative ACK TSN {CumulativeAckTSN}, SACK TSN {SackTSN}.", _cumulativeAckTSN, sackTSN);

            uint ackedBytes = 0;

            lock (_partialReliabilityLock)
            {
                unchecked
                {
                    uint distance = SctpDataReceiver.GetDistance(_cumulativeAckTSN, sackTSN);

                    for (uint offset = 0; offset <= distance; offset++)
                    {
                        uint ackd = _cumulativeAckTSN + offset;
                        if (_unconfirmedChunks.TryRemove(ackd, out var acked))
                        {
                            ackedBytes += (uint)acked.UserData.Length;
                        }
                        _missingChunks.TryRemove(ackd, out _);
                        _abandonedChunks.TryRemove(ackd, out _);
                    }

                    _cumulativeAckTSN = sackTSN;
                }
            }

            return ackedBytes;
        }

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

                var outstandingBytes = _outstandingBytes;
                // DateTime.Now calls have been a tiny bit expensive in the past so get a small saving by only
                // calling once per loop.
                DateTime now = DateTime.UtcNow;

                int burstSize = (_inRetransmitMode || _inFastRecoveryMode || _congestionWindow < FlightBytes || _receiverWindow == 0) ? 1 : MAX_BURST;
                int chunksSent = 0;

                //logger.LogTrace($"SCTP sender burst size {burstSize}, in retransmit mode {_inRetransmitMode}, cwnd {_congestionWindow}, arwnd {_receiverWindow}.");

                // Missing chunks from a SACK gap report take priority.
                if (_missingChunks.Count > 0)
                {
                    foreach (var missing in _missingChunks)
                    {
                        if (missing.Value >= 3)  // RFC4960 7.2.4 Fast retransmission
                        {
                            if (_unconfirmedChunks.TryGetValue(missing.Key, out var missingChunk) &&
                                MustAbandon(missingChunk, now))
                            {
                                // The congestion window was already reduced on the third miss indication,
                                // as RFC3758 3.5 F5 and RFC7496 3.1 require for an abandoned chunk.
                                AbandonMessage(missingChunk.OutboundMessage);
                            }
                            else if (missingChunk != null)
                            {
                                missingChunk.MarkedForRetransmit = false;
                                missingChunk.LastSentAt = now;
                                missingChunk.SendCount += 1;

                                logger.LogTrace("SCTP resending missing data chunk for TSN {TSN}, data length {UserDataLength}, flags {ChunkFlags:X2}, send count {SendCount}.", missingChunk.TSN, missingChunk.UserData.Length, missingChunk.ChunkFlags, missingChunk.SendCount);

                                _sendDataChunk(missingChunk);
                                chunksSent++;
                                _missingChunks.TryUpdate(missing.Key, 0, missing.Value);
                            }
                        }
                        if (chunksSent >= burstSize)
                        {
                            break;
                        }
                    }
                }

                // The retransmission timer has expired if a chunk in flight has gone unacknowledged for
                // longer than the RTO. Chunks marked for retransmission by an earlier expiry are not in
                // flight, so the ones still waiting to be resent can't count as a further expiry.
                bool retransmissionTimerExpired = false;

                if (_unconfirmedChunks.Count > 0)
                {
                    double rto = CurrentRetransmissionTimeout;

                    retransmissionTimerExpired = _unconfirmedChunks
                        .Any(x => !x.Value.MarkedForRetransmit && now.Subtract(x.Value.LastSentAt).TotalMilliseconds > rto);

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
                                chunk.MarkedForRetransmit = true;
                            }
                        }
                    }

                    // Resend the marked chunks, earliest first. Straight after an expiry cwnd is one MTU
                    // (RFC4960 7.2.3), and the chunks that don't fit go as SACKs open the window.
                    uint cumAckTSN = EffectiveCumulativeAckTSN;
                    var marked = _unconfirmedChunks
                        .Where(x => x.Value.MarkedForRetransmit)
                        .Select(x => x.Value)
                        .OrderBy(x => unchecked(x.TSN - cumAckTSN))
                        .ToList();

                    uint flightBytes = marked.Count > 0 ? FlightBytes : 0;

                    foreach (var chunk in marked)
                    {
                        if (chunksSent >= burstSize || flightBytes >= _congestionWindow)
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
                            AbandonMessage(chunk.OutboundMessage);
                            continue;
                        }

                        chunk.MarkedForRetransmit = false;
                        chunk.LastSentAt = DateTime.UtcNow;
                        chunk.SendCount += 1;

                        logger.LogTrace("SCTP retransmitting data chunk for TSN {TSN}, data length {DataLength}, flags {ChunkFlags}, send count {SendCount}.", chunk.TSN, chunk.UserData.Length, chunk.ChunkFlags, chunk.SendCount);

                        _sendDataChunk(chunk);
                        chunksSent++;
                        flightBytes += (uint)chunk.UserData.Length;
                    }
                }
                // rfc4960 6.1: At any given time, the sender MUST NOT transmit new data to a given transport address
                // if it has cwnd or more bytes of data outstanding to that transport address.
                // Chunks still marked for retransmission mean either the burst or cwnd is used up, so they
                // always go before new data (RFC4960 6.1 C).

                // Send any new data chunks that have not yet been sent.
                if (chunksSent < burstSize && _sendQueue.Count > 0 && _congestionWindow > outstandingBytes)
                {
                    while (chunksSent < burstSize && _sendQueue.TryDequeue(out var fragment))
                    {
                        if (!TryAssignTsn(fragment, now, out var dataChunk))
                        {
                            continue;
                        }

                        dataChunk.LastSentAt = DateTime.UtcNow;
                        dataChunk.SendCount = 1;

                        logger.LogTrace("SCTP sending data chunk for TSN {TSN}, data length {UserDataLength}, flags {ChunkFlags:X2}, send count {SendCount}.", dataChunk.TSN, dataChunk.UserData.Length, dataChunk.ChunkFlags, dataChunk.SendCount);

                        _unconfirmedChunks.TryAdd(dataChunk.TSN, dataChunk);
                        _sendDataChunk(dataChunk);
                        chunksSent++;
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

                int wait = GetSendWaitMilliseconds();
                //logger.LogTrace($"SCTP sender wait period {wait}ms, arwnd {_receiverWindow}, cwnd {_congestionWindow} " +
                //    $"outstanding bytes {_outstandingBytes}, send queue {_sendQueue.Count}, missing {_missingChunks.Count} "
                //    + $"unconfirmed {_unconfirmedChunks.Count}.");

                _senderMre.Wait(wait);
            }

            logger.LogDebug("SCTP association data send thread stopped for association {AssociationID}.", _associationID);
        }

        /// <summary>
        /// Determines how many milliseconds the send thread should wait before the next send attempt.
        /// </summary>
        private int GetSendWaitMilliseconds()
        {
            int wait;

            if (_sendQueue.Count > 0 || _missingChunks.Count > 0)
            {
                if (_receiverWindow > 0 && _congestionWindow > _outstandingBytes)
                {
                    wait = _burstPeriodMilliseconds;
                }
                else
                {
                    wait = _rtoMinimumMilliseconds;
                }
            }
            else if (_unconfirmedChunks.Count > 0)
            {
                wait = (int)CurrentRetransmissionTimeout;
            }
            else
            {
                wait = _rtoInitialMilliseconds;
            }

            if (_peerSupportsForwardTsn && IsForwardTsnOutstanding())
            {
                // Abandoned chunks are no longer outstanding so wake for the FORWARD TSN timer instead.
                wait = Math.Min(wait, (int)CurrentRetransmissionTimeout);
            }

            return wait;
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
            // RFC4960 7.2.3
            _slowStartThreshold = (uint)Math.Max(_congestionWindow / 2, 4 * _defaultMTU);
            _congestionWindow = _defaultMTU;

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
                    if (chunk.OutboundMessage == message && _unconfirmedChunks.TryRemove(chunk.TSN, out var abandoned))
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
        /// Calculates the receiver window based on the value supplied from a SACK chunk.
        /// Note the receive window in the SACK chunk does not take account for in flight
        /// DATA chunks hence the need for this calculation.
        /// </summary>
        /// <param name="advertisedReceiveWindow">The last receive window value supplied by the remote peer 
        /// either in the INIT handshake or in a SACK chunk.</param>
        /// <remarks>
        /// See https://tools.ietf.org/html/rfc4960#section-6.2.1.
        /// </remarks>
        /// <returns>The new value to use for the receiver window.</returns>
        private uint CalculateReceiverWindow(uint advertisedReceiveWindow)
        {
            return (advertisedReceiveWindow > _outstandingBytes) ? advertisedReceiveWindow - _outstandingBytes : 0;
        }

        /// <summary>
        /// Calculates an updated value for the congestion window.
        /// </summary>
        /// <param name="lastAckDataChunkSize">The size of last ACK'ed DATA chunk.</param>
        /// <returns>A congestion window value.</returns>
        private uint CalculateCongestionWindow(int lastAckDataChunkSize)
        {
            if (_congestionWindow < _slowStartThreshold)
            {
                // In Slow-Start mode, see RFC4960 7.2.1.

                if (_congestionWindow < _outstandingBytes)
                {
                    // When cwnd is less than or equal to ssthresh, an SCTP endpoint MUST
                    // use the slow - start algorithm to increase cwnd only if the current
                    // congestion window is being fully utilized.
                    uint increasedCwnd = (uint)(_congestionWindow + Math.Min(lastAckDataChunkSize, _defaultMTU));

                    logger.LogTrace("SCTP sender congestion window in slow-start increased from {OldCwnd} to {NewCwnd}.", _congestionWindow, increasedCwnd);

                    return increasedCwnd;
                }
                else
                {
                    return _congestionWindow;
                }
            }
            else
            {
                // In Congestion Avoidance mode, see RFC4960 7.2.2.

                if (_congestionWindow < _outstandingBytes)
                {
                    logger.LogTrace("SCTP sender congestion window in congestion avoidance increased from {OldCwnd} to {NewCwnd}.", _congestionWindow, _congestionWindow + _defaultMTU);

                    return _congestionWindow + _defaultMTU;
                }
                else
                {
                    return _congestionWindow;
                }
            }
        }
    }
}
