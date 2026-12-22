//-----------------------------------------------------------------------------
// Filename: RTPPacket.cs
//
// Description: Encapsulation of an RTP packet.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
// 
// History:
// 24 May 2005	Aaron Clauson 	Created, Dublin, Ireland.
// 11 Aug 2019  Aaron Clauson   Added full license header.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
#if !NETCOREAPP2_1_OR_GREATER || NETFRAMEWORK
using System.Linq;
#endif

namespace SIPSorcery.Net
{
    public class RTPPacket
    {
        public RTPHeader Header;
        private byte[] _payload;
        private ArraySegment<byte> _payloadSegment;
        private int _srtpProtectionLength = 0;

        /// <summary>
        /// The payload in an array of its own. For a packet that refers to a larger buffer, as a received one does, the
        /// array is created the first time this is read. <see cref="GetPayloadSegment"/> reads the payload where it is.
        /// </summary>
        public byte[] Payload
        {
            get { return _payload ??= _payloadSegment.Array == null ? null : _payloadSegment.AsSpan().ToArray(); }
            set { _payload = value; }
        }

        public RTPPacket()
        {
            Header = new RTPHeader();
        }

        public RTPPacket(int payloadSize)
        {
            Header = new RTPHeader();
            _payload = new byte[payloadSize];
        }

        public RTPPacket(byte[] packet)
        {
            Header = new RTPHeader(packet);
            _payload = new byte[Header.PayloadSize];
            Array.Copy(packet, Header.Length, _payload, 0, _payload.Length);
        }

        public RTPPacket(ArraySegment<byte> packet, int srtpProtectionLength)
        {
            Header = new RTPHeader();
            _payloadSegment = packet;
            _srtpProtectionLength = srtpProtectionLength;
        }

        /// <summary>
        /// Creates a packet from a header the caller already has and a payload that is part of a larger buffer, which is
        /// referred to rather than copied.
        /// </summary>
        internal RTPPacket(RTPHeader header, ArraySegment<byte> payload)
        {
            Header = header;
            _payloadSegment = payload;
        }

        public uint GetPayloadLength()
        {
            return (uint)(_payload?.Length ?? _payloadSegment.Count);
        }

        public byte[] GetPayloadBytes()
        {
            return Payload;
        }

        public byte GetPayloadByteAt(int index)
        {
#if NETCOREAPP2_1_OR_GREATER && !NETFRAMEWORK
            return _payload?[index] ?? _payloadSegment[index];
#else
            return _payload?[index] ?? _payloadSegment.ElementAt(index);
#endif
        }

        public ArraySegment<byte> GetPayloadSegment(int offset, int length)
        {
            if (_payload != null)
            {
                return new ArraySegment<byte>(_payload, offset, length);
            }

#if NETCOREAPP2_1_OR_GREATER && !NETFRAMEWORK
            return _payloadSegment.Slice(offset, length);
#else
            return new ArraySegment<byte>(_payloadSegment.Array!, offset + _payloadSegment.Offset, length);
#endif
        }

        public byte[] GetBytes()
        {
            byte[] packet = new byte[Length + _srtpProtectionLength];
            WriteTo(packet);
            return packet;
        }

        /// <summary>
        /// The length of the serialised packet, without any space for SRTP protection.
        /// </summary>
        internal int Length => Header.Length + (int)GetPayloadLength();

        /// <summary>
        /// Serialises the packet into the start of <paramref name="destination"/>, which must be at least
        /// <see cref="Length"/> bytes.
        /// </summary>
        internal void WriteTo(Span<byte> destination)
        {
            int headerLength = Header.WriteTo(destination);

            // Test _payload first to match how the packet length was sized above, and test the
            // segment on its backing array rather than against null. "_payloadSegment != null"
            // does not mean the same thing on every target: ArraySegment<T> gains an implicit
            // conversion from T[] on .NET Core, so there the null literal converts to a default
            // segment and the comparison asks "is this segment non-default", while on .NET
            // Framework it lifts to ArraySegment<T>? and is always true. That made GetBytes take
            // the segment branch for a payload backed packet on .NET Framework and throw.
            if (_payload != null)
            {
                _payload.CopyTo(destination.Slice(headerLength));
            }
            else if (_payloadSegment.Array != null)
            {
                _payloadSegment.AsSpan().CopyTo(destination.Slice(headerLength));
            }
            else
            {
                throw new ApplicationException("Either _payloadSegment or _payload should be defined");
            }
        }

        private byte[] GetNullPayload(int numBytes)
        {
            byte[] payload = new byte[numBytes];

            for (int byteCount = 0; byteCount < numBytes; byteCount++)
            {
                payload[byteCount] = 0xff;
            }

            return payload;
        }

        public static bool TryParse(
            ReadOnlySpan<byte> buffer,
            RTPPacket packet,
            out int consumed)
        {
            consumed = 0;
            if (RTPHeader.TryParse(buffer, out var header, out var headerConsumed))
            {
                packet.Header = header;
                consumed += headerConsumed;
                packet._payload = buffer.Slice(headerConsumed, header.PayloadSize).ToArray();
                consumed += header.PayloadSize;
                return true;
            }

            return false;
        }

        public static bool TryParse(
            ReadOnlySpan<byte> buffer,
            out RTPPacket packet,
            out int consumed)
        {
            packet = new RTPPacket();
            return TryParse(buffer, packet, out consumed);
        }
    }
}
