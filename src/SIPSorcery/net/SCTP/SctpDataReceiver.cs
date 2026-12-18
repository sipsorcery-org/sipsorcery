//-----------------------------------------------------------------------------
// Filename: SctpDataReceiver.cs
//
// Description: This class is used to collate incoming DATA chunks into full
// frames.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// Cam Newnham (camnewnham@gmail.com)
// George Hazboun (georgehazboun925@gmail.com)
// 
// History:
// 29 Mar 2021	Aaron Clauson	Created, Dublin, Ireland.
// 29 Mar 2022  Cam Newnham     Added support for PR-SCTP
// 30 Nov 2026  George Hazboun  FORWARD TSN receipt and RFC1982 TSN comparison.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;

namespace SIPSorcery.Net
{
    public struct SctpDataFrame
    {
        public static SctpDataFrame Empty = new SctpDataFrame();

        public bool Unordered;
        public ushort StreamID;
        public ushort StreamSeqNum;
        public uint PPID;
        public byte[] UserData;

        /// <param name="streamID">The stream ID of the chunk.</param>
        /// <param name="streamSeqNum">The stream sequence number of the chunk. Will be 0 for unordered streams.</param>
        /// <param name="ppid">The payload protocol ID for the chunk.</param>
        /// <param name="userData">The chunk data.</param>
        public SctpDataFrame(bool unordered, ushort streamID, ushort streamSeqNum, uint ppid, byte[] userData)
        {
            Unordered = unordered;
            StreamID = streamID;
            StreamSeqNum = streamSeqNum;
            PPID = ppid;
            UserData = userData;
        }

        public bool IsEmpty()
        {
            return UserData == null;
        }
    }

    public struct SctpTsnGapBlock
    {
        /// <summary>
        /// Indicates the Start offset TSN for this Gap Ack Block.  To
        /// calculate the actual TSN number the Cumulative TSN Ack is added to
        /// this offset number.This calculated TSN identifies the first TSN
        /// in this Gap Ack Block that has been received.
        /// </summary>
        public ushort Start;

        /// <summary>
        /// Indicates the End offset TSN for this Gap Ack Block.  To calculate
        /// the actual TSN number, the Cumulative TSN Ack is added to this
        /// offset number.This calculated TSN identifies the TSN of the last
        /// DATA chunk received in this Gap Ack Block.
        /// </summary>
        public ushort End;
    }

    /// <summary>
    /// Processes incoming data chunks and handles fragmentation and congestion control. This
    /// class does NOT handle in order delivery. Different streams on the same association
    /// can have different ordering requirements so it's left up to each stream handler to
    /// deal with full frames as they see fit.
    /// </summary>
    public class SctpDataReceiver
    {
        /// <summary>
        /// The window size is the maximum number of entries that can be recorded in the 
        /// receive dictionary.
        /// </summary>
        private const ushort WINDOW_SIZE_MINIMUM = 100;

        /// <summary>
        /// The chunks held are limited to one for this many bytes of the window, as well as by their bytes.
        /// Each one costs memory beyond its user data, so a peer sending tiny chunks could otherwise have a
        /// very large number held. Fragments of a message are as big as the path allows, and only the last
        /// is smaller.
        /// </summary>
        private const uint WINDOW_BYTES_PER_HELD_CHUNK = 64;

        private static ILogger logger = LogFactory.CreateLogger<SctpDataReceiver>();

        /// <summary>
        /// This dictionary holds data chunk Transaction Sequence Numbers (TSN) that have
        /// been received out of order and are in advance of the expected TSN.
        /// </summary>
        private SortedDictionary<uint, int> _forwardTSN = new SortedDictionary<uint, int>();

        /// <summary>
        /// Storage for fragmented chunks.
        /// </summary>
        private Dictionary<uint, SctpDataChunk> _fragmentedChunks = new Dictionary<uint, SctpDataChunk>();

        /// <summary>
        /// The latest stream sequence number before the first message on a stream, which is
        /// always sequence number 0 (RFC4960 6.5).
        /// </summary>
        private const ushort STREAM_SEQNUM_BEFORE_FIRST = ushort.MaxValue;

        /// <summary>
        /// Keeps track of the latest sequence number for each stream. Used to ensure
        /// stream chunks are delivered in order. A stream with no entry has delivered nothing.
        /// </summary>
        private Dictionary<ushort, ushort> _streamLatestSeqNums = new Dictionary<ushort, ushort>();

        /// <summary>
        /// A dictionary of dictionaries used to hold out of order stream chunks.
        /// </summary>
        private Dictionary<ushort, Dictionary<ushort, SctpDataFrame>> _streamOutOfOrderFrames =
            new Dictionary<ushort, Dictionary<ushort, SctpDataFrame>>();

        /// <summary>
        /// The maximum amount of received data that will be stored at any one time.
        /// This is part of the SCTP congestion window mechanism. It limits the number
        /// of bytes, a sender can send to a particular destination transport address 
        /// before receiving an acknowledgement.
        /// </summary>
        private uint _receiveWindow;

        /// <summary>
        /// The most recent in order TSN received. This is the value that gets used
        /// in the "Cumulative TSN Ack" field to SACK chunks. 
        /// </summary>
        private uint _lastInOrderTSN;

        /// <summary>
        /// The window size is the maximum number of chunks we're prepared to hold in the 
        /// receive dictionary.
        /// </summary>
        private ushort _windowSize;

        /// <summary>
        /// Record of the duplicate Transaction Sequence Number (TSN) chunks received since
        /// the last SACK chunk was generated.
        /// </summary>
        private Dictionary<uint, int> _duplicateTSN = new Dictionary<uint, int>();

        /// <summary>
        /// Gets the Transaction Sequence Number (TSN) that can be acknowledged to the remote peer.
        /// It represents the most recent in order TSN that has been received. If no in order
        /// TSN's have been received then null will be returned.
        /// </summary>
        public uint? CumulativeAckTSN => (_inOrderReceiveCount > 0) ? _lastInOrderTSN : (uint?)null;

        /// <summary>
        /// A count of the total entries in the receive dictionary. Note that if chunks
        /// have been received out of order this count could include chunks that have
        /// already been processed. They are kept in the dictionary as empty chunks to
        /// track which TSN's have been received.
        /// </summary>
        public int ForwardTSNCount => _forwardTSN.Count;

        private uint _initialTSN;
        private uint _inOrderReceiveCount;

        /// <summary>
        /// The user data bytes in <see cref="_fragmentedChunks"/> and <see cref="_streamOutOfOrderFrames"/>.
        /// </summary>
        private long _heldBytes;

        /// <summary>
        /// The number of entries in <see cref="_fragmentedChunks"/> and <see cref="_streamOutOfOrderFrames"/>.
        /// </summary>
        private int _heldCount;

        /// <summary>
        /// The most chunks and frames that are held at once.
        /// </summary>
        private readonly int _maxHeldCount;

        /// <summary>
        /// Creates a new SCTP data receiver instance.
        /// </summary>
        /// <param name="receiveWindow">The size of the receive window. This is the window around the 
        /// expected Transaction Sequence Number (TSN). If a data chunk is received with a TSN outside
        /// the window it is ignored.</param>
        /// <param name="mtu">The Maximum Transmission Unit for the network layer that the SCTP
        /// association is being used with.</param>
        /// <param name="initialTSN">The initial TSN for the association from the INIT handshake.</param>
        public SctpDataReceiver(uint receiveWindow, uint mtu, uint initialTSN)
        {
            _receiveWindow = receiveWindow != 0 ? receiveWindow : SctpAssociation.DEFAULT_ADVERTISED_RECEIVE_WINDOW;
            _initialTSN = initialTSN;

            mtu = mtu != 0 ? mtu : SctpUdpTransport.DEFAULT_UDP_MTU;
            _windowSize = (ushort)(_receiveWindow / mtu);
            _windowSize = (_windowSize < WINDOW_SIZE_MINIMUM) ? WINDOW_SIZE_MINIMUM : _windowSize;

            // No fewer than the chunks that can be out of order, and a few times over.
            _maxHeldCount = (int)Math.Max(_receiveWindow / WINDOW_BYTES_PER_HELD_CHUNK, 4u * _windowSize);

            logger.LogDebug("SCTP windows size for data receiver set at {WindowSize}.", _windowSize);
        }

        /// <summary>
        /// Used to set the initial TSN for the remote party when it's not known at creation time.
        /// </summary>
        /// <param name="tsn">The initial Transaction Sequence Number (TSN) for the 
        /// remote party.</param>
        public void SetInitialTSN(uint tsn)
        {
            _initialTSN = tsn;
        }

        /// <summary>
        /// Handler for processing new data chunks.
        /// </summary>
        /// <param name="dataChunk">The newly received data chunk.</param>
        /// <returns>If the received chunk resulted in a full chunk becoming available one 
        /// or more new frames will be returned otherwise an empty frame is returned. Multiple
        /// frames may be returned if this chunk is part of a stream and was received out
        /// or order. For unordered chunks the list will always have a single entry.</returns>
        public List<SctpDataFrame> OnDataChunk(SctpDataChunk dataChunk)
        {
            var sortedFrames = new List<SctpDataFrame>();
            var frame = SctpDataFrame.Empty;

            if (_inOrderReceiveCount == 0 &&
                GetDistance(_initialTSN, dataChunk.TSN) > _windowSize)
            {
                logger.LogWarning("SCTP data receiver received a data chunk with a TSN {TSN} when the initial TSN was {InitialTSN} and a window size of {WindowSize}, ignoring.", dataChunk.TSN, _initialTSN, _windowSize);
            }
            else if (_inOrderReceiveCount > 0 &&
                GetDistance(_lastInOrderTSN, dataChunk.TSN) > _windowSize)
            {
                logger.LogWarning("SCTP data receiver received a data chunk with a TSN {TSN} when the expected TSN was {ExpectedTSN} and a window size of {WindowSize}, ignoring.", dataChunk.TSN, _lastInOrderTSN + 1, _windowSize);
            }
            else if (_inOrderReceiveCount > 0 &&
                !IsNewer(_lastInOrderTSN, dataChunk.TSN))
            {
                logger.LogWarning("SCTP data receiver received an old data chunk with TSN {TSN} when the expected TSN was {ExpectedTSN}, ignoring.", dataChunk.TSN, _lastInOrderTSN + 1);
            }
            else if (!_forwardTSN.ContainsKey(dataChunk.TSN))
            {
                logger.LogTrace("SCTP receiver got data chunk with TSN {TSN}, last in order TSN {LastInOrderTSN}, in order receive count {InOrderReceiveCount}.", dataChunk.TSN, _lastInOrderTSN, _inOrderReceiveCount);

                bool processFrame = true;

                // Relying on unsigned integer wrapping.
                unchecked
                {
                    bool isInOrder = (_inOrderReceiveCount > 0 && _lastInOrderTSN + 1 == dataChunk.TSN) ||
                        (_inOrderReceiveCount == 0 && dataChunk.TSN == _initialTSN);

                    // With the window full, the only chunk taken is one that fills a gap: an in order chunk
                    // while later TSNs have been received. Any other is past the largest TSN received and is
                    // dropped (RFC9260 6.2), an in order one included. Otherwise a peer that ignores the
                    // window has everything it sends held: the fragments of a message it never ends, or the
                    // messages on a stream after one it never sends. How far past the cumulative TSN a gap
                    // can reach is limited by the TSN window. Held data is bounded by the advertised window,
                    // and by a count that is generous and closes the advertised window as well, so a partially
                    // reliable sender is never left to abandon a chunk that it sent within the window.
                    if (IsWindowFull(dataChunk) && !(isInOrder && _forwardTSN.Count > 0))
                    {
                        logger.LogWarning("SCTP data receiver window is full. Rejected data chunk TSN {TSN} on stream {StreamID}.", dataChunk.TSN, dataChunk.StreamID);
                        processFrame = false;
                    }
                    else if (isInOrder)
                    {
                        _inOrderReceiveCount++;
                        _lastInOrderTSN = dataChunk.TSN;

                        // See if the in order TSN can be bumped using any out of order chunks 
                        // already received.
                        if (_inOrderReceiveCount > 0 && _forwardTSN.Count > 0)
                        {
                            while (_forwardTSN.ContainsKey(_lastInOrderTSN + 1))
                            {
                                _lastInOrderTSN++;
                                _inOrderReceiveCount++;
                                _forwardTSN.Remove(_lastInOrderTSN);
                            }
                        }
                    }
                    else
                    {
                        _forwardTSN.Add(dataChunk.TSN, 1);
                    }
                }

                if (processFrame)
                {
                    // Now go about processing the data chunk.
                    if (dataChunk.Begining && dataChunk.Ending)
                    {
                        // Single packet chunk.
                        frame = new SctpDataFrame(
                            dataChunk.Unordered,
                            dataChunk.StreamID,
                            dataChunk.StreamSeqNum,
                            dataChunk.PPID,
                            dataChunk.UserData);
                    }
                    else
                    {
                        // This is a data chunk fragment.
                        HoldFragment(dataChunk);
                        (var begin, var end) = GetChunkBeginAndEnd(_fragmentedChunks, dataChunk.TSN);

                        if (begin != null && end != null)
                        {
                            frame = GetFragmentedChunk(begin.Value, end.Value);
                        }
                    }
                }
            }
            else
            {
                logger.LogTrace("SCTP duplicate TSN received for {TSN}.", dataChunk.TSN);
                if (!_duplicateTSN.ContainsKey(dataChunk.TSN))
                {
                    _duplicateTSN.Add(dataChunk.TSN, 1);
                }
                else
                {
                    _duplicateTSN[dataChunk.TSN] = _duplicateTSN[dataChunk.TSN] + 1;
                }
            }

            if (!frame.IsEmpty() && !dataChunk.Unordered)
            {
                return ProcessStreamFrame(frame);
            }
            else
            {
                if (!frame.IsEmpty())
                {
                    sortedFrames.Add(frame);
                }

                return sortedFrames;
            }
        }

        /// <summary>
        /// Handler for a FORWARD TSN chunk from a peer that has abandoned DATA chunks.
        /// </summary>
        /// <remarks>
        /// https://datatracker.ietf.org/doc/html/rfc3758#section-3.6. The caller is responsible
        /// for sending a SACK afterwards, as for a DATA chunk, including for an out of date chunk.
        /// </remarks>
        /// <param name="forwardTsn">The FORWARD TSN chunk received.</param>
        /// <returns>Ordered frames that were waiting on skipped stream sequence numbers and are
        /// now deliverable, in delivery order.</returns>
        public List<SctpDataFrame> OnForwardTsnChunk(SctpForwardCumulativeTSNChunk forwardTsn)
        {
            var frames = new List<SctpDataFrame>();

            unchecked
            {
                uint currentCumulativeTSN = _inOrderReceiveCount > 0 ? _lastInOrderTSN : _initialTSN - 1;
                uint newCumulativeTSN = forwardTsn.NewCumulativeTSN;

                if (!IsNewer(currentCumulativeTSN, newCumulativeTSN))
                {
                    // Out of date, the cumulative TSN MUST NOT be updated.
                    logger.LogDebug("SCTP receiver ignoring out of date FORWARD TSN {NewCumulativeTSN}, cumulative TSN {CumulativeTSN}.", newCumulativeTSN, currentCumulativeTSN);
                    return frames;
                }

                // Accepting a FORWARD TSN too far ahead would make the peer's real DATA look old. The bound
                // is the receive window at one byte per TSN, as in usrsctp, not the DATA TSN window, which
                // counts full sized chunks. A sender can abandon a longer run of small messages than that,
                // including DATA chunks this receiver dropped for being beyond the DATA TSN window.
                if (GetDistance(currentCumulativeTSN, newCumulativeTSN) > _receiveWindow)
                {
                    logger.LogWarning("SCTP receiver ignoring FORWARD TSN {NewCumulativeTSN} more than the receive window of {ReceiveWindow} TSNs from cumulative TSN {CumulativeTSN}.", newCumulativeTSN, _receiveWindow, currentCumulativeTSN);
                    return frames;
                }

                RemovePartialMessagesSkippedBy(newCumulativeTSN);

                foreach (var tsn in _forwardTSN.Keys.Where(x => !IsNewer(newCumulativeTSN, x)).ToList())
                {
                    _forwardTSN.Remove(tsn);
                }

                _inOrderReceiveCount += GetDistance(currentCumulativeTSN, newCumulativeTSN);
                _lastInOrderTSN = newCumulativeTSN;

                // Further advance over anything already received beyond the new point.
                while (_forwardTSN.Remove(_lastInOrderTSN + 1))
                {
                    _lastInOrderTSN++;
                    _inOrderReceiveCount++;
                }

                logger.LogTrace("SCTP receiver FORWARD TSN {NewCumulativeTSN} moved cumulative TSN from {OldTSN} to {CumulativeTSN}.", newCumulativeTSN, currentCumulativeTSN, _lastInOrderTSN);
            }

            foreach (var streamSequence in forwardTsn.StreamSequences)
            {
                frames.AddRange(SkipStreamSequence(streamSequence.StreamID, streamSequence.StreamSeqNum));
            }

            return frames;
        }

        /// <summary>
        /// Removes partially reassembled messages that are missing a TSN at or before the new
        /// cumulative TSN, since those TSNs will now never arrive.
        /// </summary>
        private void RemovePartialMessagesSkippedBy(uint newCumulativeTSN)
        {
            unchecked
            {
                foreach (var tsn in _fragmentedChunks.Keys.Where(x => !IsNewer(newCumulativeTSN, x)).ToList())
                {
                    ReleaseFragment(tsn);
                }

                // Messages are not interleaved, so a run of received non-beginning fragments directly
                // after the new point belongs to a message that began at or before it. A missing TSN
                // ends the run as it could be the start of a new message.
                uint next = newCumulativeTSN + 1;
                while (_fragmentedChunks.TryGetValue(next, out var fragment) && !fragment.Begining)
                {
                    ReleaseFragment(next);
                    next++;
                }
            }
        }

        /// <summary>
        /// Moves an ordered stream past a skipped stream sequence number, releasing any frames held
        /// for reordering at or before it, and then any frames that follow on consecutively.
        /// </summary>
        private List<SctpDataFrame> SkipStreamSequence(ushort streamID, ushort skippedSeqNum)
        {
            var frames = new List<SctpDataFrame>();
            ushort latest = GetLatestSeqNum(streamID);

            if (!IsNewerSeqNum(latest, skippedSeqNum))
            {
                return frames;
            }

            unchecked
            {
                _streamOutOfOrderFrames.TryGetValue(streamID, out var outOfOrder);

                if (outOfOrder != null)
                {
                    foreach (var seqNum in outOfOrder.Keys
                        .Where(x => IsNewerSeqNum(latest, x) && !IsNewerSeqNum(skippedSeqNum, x))
                        .OrderBy(x => (ushort)(x - latest))
                        .ToList())
                    {
                        frames.Add(ReleaseStreamFrame(outOfOrder, seqNum));
                    }
                }

                latest = skippedSeqNum;

                while (outOfOrder != null && outOfOrder.ContainsKey((ushort)(latest + 1)))
                {
                    latest++;
                    frames.Add(ReleaseStreamFrame(outOfOrder, latest));
                }

                _streamLatestSeqNums[streamID] = latest;
            }

            return frames;
        }

        /// <summary>
        /// The bytes of user data received but not yet delivered: message fragments awaiting
        /// reassembly and ordered frames awaiting an earlier stream sequence number.
        /// </summary>
        internal long HeldBytes => _heldBytes;

        /// <summary>
        /// The number of message fragments and ordered frames held, as in <see cref="HeldBytes"/>.
        /// </summary>
        internal int HeldCount => _heldCount;

        /// <summary>
        /// Whether a chunk could be held rather than delivered at once. A complete unordered
        /// message never is.
        /// </summary>
        private static bool MayBeHeld(SctpDataChunk chunk) => !(chunk.Unordered && chunk.Begining && chunk.Ending);

        /// <summary>
        /// Whether the window has no room for a chunk: its user data, if it may be held, would take the
        /// held bytes past the window, or none is left, or as many chunks are held as may be.
        /// </summary>
        private bool IsWindowFull(SctpDataChunk chunk) =>
            _heldCount >= _maxHeldCount ||
            (MayBeHeld(chunk) ? _heldBytes + chunk.UserData.Length > _receiveWindow : _heldBytes >= _receiveWindow);

        private void HoldFragment(SctpDataChunk chunk)
        {
            _fragmentedChunks.Add(chunk.TSN, chunk);
            _heldBytes += chunk.UserData.Length;
            _heldCount++;
        }

        private SctpDataChunk ReleaseFragment(uint tsn)
        {
            if (_fragmentedChunks.TryGetValue(tsn, out var chunk))
            {
                _fragmentedChunks.Remove(tsn);
                _heldBytes -= chunk.UserData.Length;
                _heldCount--;
            }

            return chunk;
        }

        private SctpDataFrame ReleaseStreamFrame(Dictionary<ushort, SctpDataFrame> outOfOrder, ushort seqNum)
        {
            var frame = outOfOrder[seqNum];
            outOfOrder.Remove(seqNum);
            _heldBytes -= frame.UserData.Length;
            _heldCount--;
            return frame;
        }

        private ushort GetLatestSeqNum(ushort streamID) =>
            _streamLatestSeqNums.TryGetValue(streamID, out var latest) ? latest : STREAM_SEQNUM_BEFORE_FIRST;

        /// <summary>
        /// Gets a SACK chunk that represents the current state of the receiver.
        /// </summary>
        /// <returns>A SACK chunk that can be sent to the remote peer to update the ACK TSN and
        /// request a retransmit of any missing DATA chunks.</returns>
        public SctpSackChunk GetSackChunk()
        {
            // Can't create a SACK until the initial DATA chunk has been received.
            if (_inOrderReceiveCount > 0)
            {
                // The window is closed, as well, when as many chunks are held as may be.
                uint arwnd = _heldCount < _maxHeldCount && _heldBytes < _receiveWindow ? _receiveWindow - (uint)_heldBytes : 0;
                SctpSackChunk sack = new SctpSackChunk(_lastInOrderTSN, arwnd);
                sack.GapAckBlocks = GetForwardTSNGaps();
                sack.DuplicateTSN = _duplicateTSN.Keys.ToList();
                return sack;
            }
            else
            {
                return null;
            }
        }

        /// <summary>
        /// Gets a list of the gaps in the forward TSN records. Typically the TSN gap
        /// reports are used in SACK chunks to inform the remote peer which DATA chunk
        /// TSNs have not yet been received.
        /// </summary>
        /// <returns>A list of TSN gap blocks. An empty list means there are no gaps.</returns>
        internal List<SctpTsnGapBlock> GetForwardTSNGaps()
        {
            List<SctpTsnGapBlock> gaps = new List<SctpTsnGapBlock>();

            // Can't create gap reports until the initial DATA chunk has been received.
            if (_inOrderReceiveCount > 0)
            {
                uint tsnAck = _lastInOrderTSN;

                if (_forwardTSN.Count > 0)
                {
                    ushort? start = null;
                    uint prev = 0;

                    // The blocks go in ascending order of their offsets from the cumulative TSN ACK, and SHOULD be
                    // isolated (RFC9260 3.3.4), so a block can run across the wrap of the TSN to 0. The
                    // dictionary is sorted by TSN, which puts the TSNs past the wrap first: take the TSNs after
                    // the cumulative TSN ACK, then those past the wrap.
                    var tsnsInOffsetOrder = _forwardTSN.Keys.Where(tsn => tsn > tsnAck)
                        .Concat(_forwardTSN.Keys.Where(tsn => tsn < tsnAck));

                    foreach (var tsn in tsnsInOffsetOrder)
                    {
                        if (start == null)
                        {
                            start = (ushort)(tsn - tsnAck);
                            prev = tsn;
                        }
                        else if (tsn != prev + 1)
                        {
                            ushort end = (ushort)(prev - tsnAck);
                            gaps.Add(new SctpTsnGapBlock { Start = start.Value, End = end });
                            start = (ushort)(tsn - tsnAck);
                            prev = tsn;
                        }
                        else
                        {
                            prev++;
                        }
                    }

                    gaps.Add(new SctpTsnGapBlock { Start = start.Value, End = (ushort)(prev - tsnAck) });
                }
            }

            return gaps;
        }

        /// <summary>
        /// Processes a data frame that is now ready and that is part of an SCTP stream.
        /// Stream frames must be delivered in order.
        /// </summary>
        /// <param name="frame">The data frame that became ready from the latest DATA chunk receive.</param>
        /// <returns>A sorted list of frames for the matching stream ID. Will be empty
        /// if the supplied frame is out of order for its stream.</returns>
        private List<SctpDataFrame> ProcessStreamFrame(SctpDataFrame frame)
        {
            // Relying on unsigned short wrapping.
            unchecked
            {
                // This is a stream chunk. Need to ensure in order delivery.
                var sortedFrames = new List<SctpDataFrame>();

                // A stream starts at sequence number 0, so a later message that arrives first is
                // held rather than delivered ahead of it.
                if ((ushort)(GetLatestSeqNum(frame.StreamID) + 1) == frame.StreamSeqNum)
                {
                    // Expected seqnum for stream.
                    _streamLatestSeqNums[frame.StreamID] = frame.StreamSeqNum;
                    sortedFrames.Add(frame);

                    // There could also be out of order frames that can now be delivered.
                    if (_streamOutOfOrderFrames.ContainsKey(frame.StreamID) &&
                        _streamOutOfOrderFrames[frame.StreamID].Count > 0)
                    {
                        var outOfOrder = _streamOutOfOrderFrames[frame.StreamID];

                        ushort nextSeqnum = (ushort)(_streamLatestSeqNums[frame.StreamID] + 1);
                        while (outOfOrder.ContainsKey(nextSeqnum))
                        {
                            sortedFrames.Add(ReleaseStreamFrame(outOfOrder, nextSeqnum));
                            _streamLatestSeqNums[frame.StreamID] = nextSeqnum;
                            nextSeqnum++;
                        }
                    }
                }
                else
                {
                    // Stream seqnum is out of order.
                    if (!_streamOutOfOrderFrames.TryGetValue(frame.StreamID, out var outOfOrder))
                    {
                        outOfOrder = new Dictionary<ushort, SctpDataFrame>();
                        _streamOutOfOrderFrames[frame.StreamID] = outOfOrder;
                    }

                    if (outOfOrder.ContainsKey(frame.StreamSeqNum))
                    {
                        // Two messages with one stream sequence number: the peer has it wrong. This used to throw.
                        logger.LogWarning("SCTP data receiver already holds a message with stream sequence number {StreamSeqNum} on stream {StreamID}, ignoring another.", frame.StreamSeqNum, frame.StreamID);
                    }
                    else
                    {
                        outOfOrder.Add(frame.StreamSeqNum, frame);
                        _heldBytes += frame.UserData.Length;
                        _heldCount++;
                    }
                }

                return sortedFrames;
            }
        }

        /// <summary>
        /// Checks whether the fragmented chunk for the supplied TSN is complete and if so
        /// returns its begin and end TSNs.
        /// </summary>
        /// <param name="tsn">The TSN of the fragmented chunk to check for completeness.</param>
        /// <param name="fragments">The dictionary containing the chunk fragments.</param>
        /// <returns>If the chunk is complete the begin and end TSNs will be returned. If
        /// the fragmented chunk is incomplete one or both of the begin and/or end TSNs will be null.</returns>
        private (uint?, uint?) GetChunkBeginAndEnd(Dictionary<uint, SctpDataChunk> fragments, uint tsn)
        {
            unchecked
            {
                uint? beginTSN = fragments[tsn].Begining ? (uint?)tsn : null;
                uint? endTSN = fragments[tsn].Ending ? (uint?)tsn : null;

                uint revTSN = tsn - 1;
                while (beginTSN == null && fragments.ContainsKey(revTSN))
                {
                    if (fragments[revTSN].Begining)
                    {
                        beginTSN = revTSN;
                    }
                    else
                    {
                        revTSN--;
                    }
                }

                if (beginTSN != null)
                {
                    uint fwdTSN = tsn + 1;
                    while (endTSN == null && fragments.ContainsKey(fwdTSN))
                    {
                        if (fragments[fwdTSN].Ending)
                        {
                            endTSN = fwdTSN;
                        }
                        else
                        {
                            fwdTSN++;
                        }
                    }
                }

                return (beginTSN, endTSN);
            }
        }

        /// <summary>
        /// Extracts a fragmented chunk from the fragments held and passes it to the ULP.
        /// </summary>
        /// <param name="beginTSN">The beginning TSN for the fragment.</param>
        /// <param name="endTSN">The end TSN for the fragment.</param>
        private SctpDataFrame GetFragmentedChunk(uint beginTSN, uint endTSN)
        {
            unchecked
            {
                uint afterEndTSN = endTSN + 1;

                // The message is as long as its fragments. It used to be copied into a fixed 256 KB buffer, and
                // one any longer threw part way through, leaving the rest of its fragments held for good.
                long length = 0;
                for (uint tsn = beginTSN; tsn != afterEndTSN; tsn++)
                {
                    length += _fragmentedChunks[tsn].UserData.Length;
                }

                byte[] full = new byte[length];
                int posn = 0;
                var beginChunk = _fragmentedChunks[beginTSN];
                var frame = new SctpDataFrame(beginChunk.Unordered, beginChunk.StreamID, beginChunk.StreamSeqNum, beginChunk.PPID, full);

                for (uint tsn = beginTSN; tsn != afterEndTSN; tsn++)
                {
                    var fragment = ReleaseFragment(tsn).UserData;
                    Buffer.BlockCopy(fragment, 0, full, posn, fragment.Length);
                    posn += fragment.Length;
                }

                return frame;
            }
        }

        /// <summary>
        /// Determines if a received TSN is newer than the expected TSN taking
        /// into account if TSN wrap around has occurred.
        /// </summary>
        /// <param name="tsn">The TSN to compare against.</param>
        /// <param name="receivedTSN">The received TSN.</param>
        /// <returns>True if the received TSN is newer than the reference TSN
        /// or false if not.</returns>
        public static bool IsNewer(uint tsn, uint receivedTSN)
        {
            // Serial number arithmetic (RFC1982) as RFC4960 1.6 and RFC3758 2 require. Comparing
            // halves of the number space instead got TSNs either side of 2^31 the wrong way round.
            uint distance = unchecked(receivedTSN - tsn);
            return distance != 0 && distance < 0x80000000U;
        }

        public static bool IsNewerOrEqual(uint tsn, uint receivedTSN)
        {
            return tsn == receivedTSN || IsNewer(tsn, receivedTSN);
        }

        /// <summary>
        /// Determines if a stream sequence number is newer than another using serial number
        /// arithmetic (RFC1982) on the 16 bit sequence space.
        /// </summary>
        /// <param name="seqNum">The stream sequence number to compare against.</param>
        /// <param name="receivedSeqNum">The stream sequence number being checked.</param>
        /// <returns>True if <paramref name="receivedSeqNum"/> is newer than <paramref name="seqNum"/>.</returns>
        public static bool IsNewerSeqNum(ushort seqNum, ushort receivedSeqNum)
        {
            ushort distance = unchecked((ushort)(receivedSeqNum - seqNum));
            return distance != 0 && distance < 0x8000;
        }

        /// <summary>
        /// Gets the distance between two unsigned integers. The "distance" means how many 
        /// points are there between the two unsigned integers and allows wrapping from
        /// the unsigned integer maximum to zero.
        /// </summary>
        /// <returns>The shortest distance between the two unsigned integers.</returns>
        public static uint GetDistance(uint start, uint end)
        {
            uint fwdDistance = end - start;
            uint backDistance = start - end;

            return (fwdDistance < backDistance) ? fwdDistance : backDistance;
        }
    }
}
