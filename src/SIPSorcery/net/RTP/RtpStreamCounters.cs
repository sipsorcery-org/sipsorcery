//-----------------------------------------------------------------------------
// Filename: RtpStreamCounters.cs
//
// Description: A copy of the counts of the RTP packets a media stream has sent
// and received, by payload type and header extension ID, for diagnostics.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace SIPSorcery.Net
{
    /// <summary>
    /// The RTP packets a media stream has sent and received, from <see cref="MediaStream.GetCounters"/>, to hold
    /// against what was negotiated: the payload types and header extension IDs that are really in the packets, each
    /// way. It holds only values and doesn't change after it's taken; the difference between two is what went by
    /// between them.
    /// </summary>
    /// <remarks>
    /// The packets are counted as they are on the wire, so forward error correction, padding and packets sent again
    /// for a NACK are all in, and a payload type can be RED's rather than that of the media in it. RTCP isn't
    /// counted, nor is a packet the session couldn't match to any stream.
    /// </remarks>
    [Experimental(ExperimentalDiagnostics.MediaSnapshot, UrlFormat = ExperimentalDiagnostics.UrlFormat)]
    public sealed class RtpStreamCounters
    {
        /// <summary>
        /// When the counting started (UTC), which is the first time the stream was asked for its counters. Packets
        /// before that aren't in them.
        /// </summary>
        public DateTime Since { get; internal set; }

        /// <summary>
        /// Packets received, apart from any that couldn't be decrypted (<see cref="UndecryptedWithoutKeys"/> and
        /// <see cref="UndecryptedWithKeys"/>). Those with a payload type the stream has no format for are in here too.
        /// </summary>
        public long PacketsIn { get; internal set; }

        /// <summary>Packets sent, those sent again for a NACK included.</summary>
        public long PacketsOut { get; internal set; }

        /// <summary>The size of <see cref="PacketsIn"/>: RTP header, payload and any SRTP tag, without UDP and IP.</summary>
        public long BytesIn { get; internal set; }

        /// <summary>The size of <see cref="PacketsOut"/>: RTP header, payload and any SRTP tag, without UDP and IP.</summary>
        public long BytesOut { get; internal set; }

        /// <summary><see cref="PacketsIn"/> by payload type. Only the payload types received are in it.</summary>
        public IReadOnlyDictionary<int, long> PacketsInByPayloadType { get; internal set; }

        /// <summary><see cref="PacketsOut"/> by payload type. Only the payload types sent are in it.</summary>
        public IReadOnlyDictionary<int, long> PacketsOutByPayloadType { get; internal set; }

        /// <summary>
        /// How many times each header extension ID (RFC 8285) was in the packets received, whether or not it was
        /// agreed. Only the IDs received are in it.
        /// </summary>
        public IReadOnlyDictionary<int, long> ExtensionIdsIn { get; internal set; }

        /// <summary>
        /// How many times each header extension ID (RFC 8285) was in the packets sent. Only the IDs sent are in it.
        /// </summary>
        public IReadOnlyDictionary<int, long> ExtensionIdsOut { get; internal set; }

        /// <summary>
        /// The SSRCs of the packets received, in the order they first arrived. Only the last eight new ones are kept.
        /// </summary>
        public IReadOnlyList<uint> SsrcsIn { get; internal set; }

        /// <summary>
        /// Packets dropped because the stream has no format for their payload type. They're in <see cref="PacketsIn"/>.
        /// </summary>
        public long UnknownPayloadTypeIn { get; internal set; }

        /// <summary>
        /// Packets dropped because they arrived before the stream had the keys to decrypt them. They aren't in
        /// <see cref="PacketsIn"/>. The session holds packets for a short time while the keys are agreed, and those
        /// are counted as received once they're decrypted.
        /// </summary>
        public long UndecryptedWithoutKeys { get; internal set; }

        /// <summary>
        /// Packets dropped because SRTP turned them away, with <see cref="MediaStream.SrtpErrors"/> saying why. They
        /// aren't in <see cref="PacketsIn"/>, as nothing in a packet that fails authentication can be believed.
        /// </summary>
        public long UndecryptedWithKeys { get; internal set; }

        /// <summary>When the last of <see cref="PacketsIn"/> was handled (UTC), or null if there has been none.</summary>
        public DateTime? LastIn { get; internal set; }

        /// <summary>When the last of <see cref="PacketsOut"/> was sent (UTC), or null if there has been none.</summary>
        public DateTime? LastOut { get; internal set; }
    }
}
