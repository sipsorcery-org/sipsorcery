//-----------------------------------------------------------------------------
// Filename: RtpPacketCounter.cs
//
// Description: Counts the RTP packets a media stream sends and receives, for
// RtpStreamCounters.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Threading;

namespace SIPSorcery.Net
{
    /// <summary>
    /// The counts behind <see cref="RtpStreamCounters"/>. They're added to for every packet, so recording one takes no
    /// lock, other than for a change of SSRC, and allocates nothing.
    /// </summary>
    internal sealed class RtpPacketCounter
    {
        /// <summary>How many of the SSRCs received are kept.</summary>
        internal const int MAX_SSRCS = 8;

        /// <summary>The packets that went one way.</summary>
        private sealed class Direction
        {
            private readonly long[] _payloadTypes = new long[128];
            private readonly long[] _extensionIds = new long[256];
            private long _bytes;
            private long _lastTicks;

            public long Bytes => Interlocked.Read(ref _bytes);

            public DateTime? Last
            {
                get
                {
                    long ticks = Interlocked.Read(ref _lastTicks);
                    return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
                }
            }

            public void Record(int payloadType, int length, int extensionProfile, ReadOnlySpan<byte> extensions)
            {
                Interlocked.Increment(ref _payloadTypes[payloadType & 0x7f]);
                Interlocked.Add(ref _bytes, length);
                Volatile.Write(ref _lastTicks, DateTime.UtcNow.Ticks);

                int offset = 0;
                while (RTPHeader.TryReadExtensionElement(extensions, extensionProfile, ref offset, out int id, out _))
                {
                    Interlocked.Increment(ref _extensionIds[id]);
                }
            }

            public Dictionary<int, long> CopyPayloadTypes(out long total)
            {
                var copy = Copy(_payloadTypes);

                // Added up from the copy, so the total always matches the payload types beside it.
                total = 0;
                foreach (long count in copy.Values)
                {
                    total += count;
                }

                return copy;
            }

            public Dictionary<int, long> CopyExtensionIds() => Copy(_extensionIds);

            private static Dictionary<int, long> Copy(long[] counts)
            {
                var copy = new Dictionary<int, long>();
                for (int i = 0; i < counts.Length; i++)
                {
                    long count = Interlocked.Read(ref counts[i]);
                    if (count != 0)
                    {
                        copy.Add(i, count);
                    }
                }
                return copy;
            }
        }

        private readonly DateTime _since = DateTime.UtcNow;
        private readonly Direction _in = new Direction();
        private readonly Direction _out = new Direction();
        private readonly List<uint> _ssrcsIn = new List<uint>(MAX_SSRCS);   // Also the lock for itself.
        private long _lastSsrcIn = -1;                                      // -1 until there's a packet, as 0 is an SSRC.
        private long _unknownPayloadTypeIn;
        private long _undecryptedWithoutKeys;
        private long _undecryptedWithKeys;

        /// <summary>Counts a packet received, once it's been decrypted.</summary>
        /// <param name="header">The packet's header.</param>
        /// <param name="length">The packet's length as it arrived.</param>
        public void RecordReceived(RTPHeader header, int length)
        {
            _in.Record(header.PayloadType, length, header.ExtensionProfile, header.ExtensionPayload);

            if (Interlocked.Read(ref _lastSsrcIn) != header.SyncSource)
            {
                RecordSsrc(header.SyncSource);
            }
        }

        private void RecordSsrc(uint ssrc)
        {
            lock (_ssrcsIn)
            {
                if (!_ssrcsIn.Contains(ssrc))
                {
                    if (_ssrcsIn.Count == MAX_SSRCS)
                    {
                        _ssrcsIn.RemoveAt(0);
                    }
                    _ssrcsIn.Add(ssrc);
                }
                Interlocked.Exchange(ref _lastSsrcIn, ssrc);
            }
        }

        /// <summary>Counts a packet, already counted as received, that's dropped for its payload type.</summary>
        public void RecordUnknownPayloadType() => Interlocked.Increment(ref _unknownPayloadTypeIn);

        /// <summary>Counts a packet received that's dropped because it couldn't be decrypted.</summary>
        /// <param name="hasKeys">Whether there were keys to try.</param>
        public void RecordUndecrypted(bool hasKeys)
        {
            if (hasKeys)
            {
                Interlocked.Increment(ref _undecryptedWithKeys);
            }
            else
            {
                Interlocked.Increment(ref _undecryptedWithoutKeys);
            }
        }

        /// <summary>
        /// Counts a packet sent.
        /// </summary>
        /// <param name="packet">The packet as it goes on the wire. SRTP leaves the RTP header, extensions included,
        /// in the clear.</param>
        public void RecordSent(ReadOnlySpan<byte> packet)
        {
            int extensionProfile = 0;
            ReadOnlySpan<byte> extensions = default;

            if ((packet[0] & 0x10) != 0)
            {
                // RFC 3550 section 5.3.1: after the CSRCs, 16 bits of profile and the length in 32 bit words.
                int offset = RTPHeader.MIN_HEADER_LEN + 4 * (packet[0] & 0x0f);
                extensionProfile = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset));
                extensions = packet.Slice(offset + 4, 4 * BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(offset + 2)));
            }

            _out.Record(packet[1], packet.Length, extensionProfile, extensions);
        }

#pragma warning disable SIPSORCERY002 // The counters are the library's own experimental API.

        /// <summary>Takes a copy of the counts.</summary>
        public RtpStreamCounters Copy()
        {
            uint[] ssrcsIn;
            lock (_ssrcsIn)
            {
                ssrcsIn = _ssrcsIn.ToArray();
            }

            // The dropped packets first: one is counted as received before it's counted as dropped, so this way the
            // copy never has more dropped than received.
            var counters = new RtpStreamCounters
            {
                Since = _since,
                UnknownPayloadTypeIn = Interlocked.Read(ref _unknownPayloadTypeIn),
                UndecryptedWithoutKeys = Interlocked.Read(ref _undecryptedWithoutKeys),
                UndecryptedWithKeys = Interlocked.Read(ref _undecryptedWithKeys),
                SsrcsIn = ssrcsIn,
                BytesIn = _in.Bytes,
                BytesOut = _out.Bytes,
                ExtensionIdsIn = _in.CopyExtensionIds(),
                ExtensionIdsOut = _out.CopyExtensionIds(),
                LastIn = _in.Last,
                LastOut = _out.Last
            };

            counters.PacketsInByPayloadType = _in.CopyPayloadTypes(out long packetsIn);
            counters.PacketsOutByPayloadType = _out.CopyPayloadTypes(out long packetsOut);
            counters.PacketsIn = packetsIn;
            counters.PacketsOut = packetsOut;

            return counters;
        }

#pragma warning restore SIPSORCERY002
    }
}
