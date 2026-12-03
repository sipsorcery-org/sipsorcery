//-----------------------------------------------------------------------------
// Filename: SctpForwardCumulativeTSNChunk.cs
//
// Description: Represents the SCTP FORWARD TSN chunk.
//
// Remarks:
// Defined in section 3.2 of RFC3758:
// https://datatracker.ietf.org/doc/html/rfc3758#section-3.2
//
// Author(s):
// Cam Newnham (camnewnham@gmail.com)
// George Hazboun (georgehazboun925@gmail.com)
//
// History:
// 21 Mar 2022	Cam Newnham     Created
// 30 Nov 2026  George Hazboun  Made immutable and validated the chunk length on parse.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    /// <summary>
    /// A stream and the largest stream sequence number on it that a FORWARD TSN chunk skips.
    /// </summary>
    public readonly struct SctpForwardTsnStreamSequence
    {
        public ushort StreamID { get; }

        public ushort StreamSeqNum { get; }

        public SctpForwardTsnStreamSequence(ushort streamID, ushort streamSeqNum)
        {
            StreamID = streamID;
            StreamSeqNum = streamSeqNum;
        }
    }

    /// <summary>
    /// This chunk shall be used by the data sender to inform the data
    /// receiver to adjust its cumulative received TSN point forward because
    /// some missing TSNs are associated with data chunks that SHOULD NOT be
    /// transmitted or retransmitted by the sender.
    /// </summary>
    /// <remarks>
    /// https://datatracker.ietf.org/doc/html/rfc3758#section-3.2
    /// </remarks>
    public class SctpForwardCumulativeTSNChunk : SctpChunk
    {
        public const int FIXED_PARAMETERS_LENGTH = 4;

        public const int STREAM_SEQUENCE_LENGTH = 4;

        /// <summary>
        /// The new cumulative TSN for the data receiver. The receiver MUST consider any
        /// missing TSNs earlier than or equal to this value as received.
        /// </summary>
        public uint NewCumulativeTSN { get; }

        /// <summary>
        /// The ordered streams skipped by this chunk, each with the largest stream sequence
        /// number being skipped on it. Unordered chunks are never reported.
        /// </summary>
        public IReadOnlyList<SctpForwardTsnStreamSequence> StreamSequences { get; }

        /// <summary>
        /// Creates a new FORWARD TSN chunk.
        /// </summary>
        /// <param name="newCumulativeTSN">The new cumulative TSN for the data receiver.</param>
        /// <param name="streamSequences">The ordered streams being skipped.</param>
        public SctpForwardCumulativeTSNChunk(uint newCumulativeTSN, IReadOnlyList<SctpForwardTsnStreamSequence> streamSequences)
            : base(SctpChunkType.FORWARDTSN)
        {
            NewCumulativeTSN = newCumulativeTSN;
            StreamSequences = streamSequences ?? throw new ArgumentNullException(nameof(streamSequences));
        }

        /// <summary>
        /// Gets the length of a FORWARD TSN chunk carrying the supplied number of stream entries.
        /// </summary>
        public static int GetChunkLength(int streamSequenceCount) =>
            SCTP_CHUNK_HEADER_LENGTH + FIXED_PARAMETERS_LENGTH + streamSequenceCount * STREAM_SEQUENCE_LENGTH;

        /// <summary>
        /// Calculates the length for the chunk. Always a multiple of 4 so never needs padding.
        /// </summary>
        /// <param name="padded">If true the length field will be padded to a 4 byte boundary.</param>
        /// <returns>The length of the chunk.</returns>
        public override ushort GetChunkLength(bool padded)
        {
            return (ushort)GetChunkLength(StreamSequences.Count);
        }

        /// <summary>
        /// Serialises the FORWARD TSN chunk to a pre-allocated buffer.
        /// </summary>
        /// <param name="buffer">The buffer to write the serialised chunk bytes to. It
        /// must have the required space already allocated.</param>
        /// <param name="posn">The position in the buffer to write to.</param>
        /// <returns>The number of bytes written to the buffer.</returns>
        public override ushort WriteTo(byte[] buffer, int posn)
        {
            WriteChunkHeader(buffer, posn);

            int startPosn = posn + SCTP_CHUNK_HEADER_LENGTH;
            NetConvert.ToBuffer(NewCumulativeTSN, buffer, startPosn);

            int entryPosn = startPosn + FIXED_PARAMETERS_LENGTH;
            foreach (var entry in StreamSequences)
            {
                NetConvert.ToBuffer(entry.StreamID, buffer, entryPosn);
                NetConvert.ToBuffer(entry.StreamSeqNum, buffer, entryPosn + 2);
                entryPosn += STREAM_SEQUENCE_LENGTH;
            }

            return GetChunkLength(true);
        }

        /// <summary>
        /// Parses the FORWARD TSN chunk fields.
        /// </summary>
        /// <param name="buffer">The buffer holding the serialised chunk.</param>
        /// <param name="posn">The position to start parsing at.</param>
        public static SctpForwardCumulativeTSNChunk ParseChunk(byte[] buffer, int posn)
        {
            byte flags = buffer[posn + 1];
            ushort chunkLen = NetConvert.ParseUInt16(buffer, posn + 2);

            if (chunkLen < SCTP_CHUNK_HEADER_LENGTH + FIXED_PARAMETERS_LENGTH ||
                (chunkLen - SCTP_CHUNK_HEADER_LENGTH - FIXED_PARAMETERS_LENGTH) % STREAM_SEQUENCE_LENGTH != 0)
            {
                throw new ApplicationException($"The SCTP FORWARD TSN chunk length of {chunkLen} was invalid.");
            }
            else if (buffer.Length < posn + chunkLen)
            {
                throw new ApplicationException($"The SCTP FORWARD TSN chunk buffer was too short. Required {chunkLen} bytes but only {buffer.Length - posn} available.");
            }

            int startPosn = posn + SCTP_CHUNK_HEADER_LENGTH;
            uint newCumulativeTSN = NetConvert.ParseUInt32(buffer, startPosn);

            int count = (chunkLen - SCTP_CHUNK_HEADER_LENGTH - FIXED_PARAMETERS_LENGTH) / STREAM_SEQUENCE_LENGTH;
            var entries = new List<SctpForwardTsnStreamSequence>(count);
            int entryPosn = startPosn + FIXED_PARAMETERS_LENGTH;

            for (int i = 0; i < count; i++)
            {
                entries.Add(new SctpForwardTsnStreamSequence(
                    NetConvert.ParseUInt16(buffer, entryPosn),
                    NetConvert.ParseUInt16(buffer, entryPosn + 2)));
                entryPosn += STREAM_SEQUENCE_LENGTH;
            }

            // Flags are ignored on receipt (RFC3758 3.2) but kept so the parsed chunk mirrors the wire.
            return new SctpForwardCumulativeTSNChunk(newCumulativeTSN, entries) { ChunkFlags = flags };
        }
    }
}
