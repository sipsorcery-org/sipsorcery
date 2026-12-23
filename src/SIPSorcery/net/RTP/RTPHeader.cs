//-----------------------------------------------------------------------------
// Filename: RTPHeader.cs
//
// Description: RTP Header as defined in RFC3550.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 May 2005	Aaron Clauson	Created, Dublin, Ireland.
// 11 Aug 2019  Aaron Clauson   Added full license header.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using SIPSorcery.Sys;

namespace SIPSorcery.Net;

public class RTPHeader
{
    public const int MIN_HEADER_LEN = 12;

    public const int RTP_VERSION = 2;
    public const int ONE_BYTE_EXTENSION_PROFILE = 0xBEDE;
    public const int TWO_BYTE_EXTENSION_PROFILE = 0x1000;

    public int Version = RTP_VERSION;                       // 2 bits.
    public int PaddingFlag = 0;                             // 1 bit.
    public int HeaderExtensionFlag = 0;                     // 1 bit.
    public int CSRCCount = 0;                               // 4 bits
    public int MarkerBit = 0;                               // 1 bit.
    public int PayloadType = 0;                             // 7 bits.
    public UInt16 SequenceNumber;                           // 16 bits.
    public uint Timestamp;                                  // 32 bits.
    public uint SyncSource;                                 // 32 bits.
    public int[] CSRCList;                                  // 32 bits.
    public UInt16 ExtensionProfile;                         // 16 bits.
    public UInt16 ExtensionLength;                          // 16 bits, length of the header extensions in 32 bit words.
    public byte[] ExtensionPayload;

    public int PayloadSize;
    public byte PaddingCount;
    public DateTime ReceivedTime;
    public int Length
    {
        get { return MIN_HEADER_LEN + (CSRCCount * 4) + ((HeaderExtensionFlag == 0) ? 0 : 4 + (ExtensionLength * 4)); }
    }

    public RTPHeader()
    {
        SequenceNumber = Crypto.GetRandomUInt16();
        SyncSource = Crypto.GetRandomUInt();
        Timestamp = Crypto.GetRandomUInt();
    }

    /// <summary>
    /// Creates a header for a packet being sent, whose sequence number, timestamp and SSRC are already known. The
    /// public constructor fills those with random values, three cryptographic random number calls and three small
    /// allocations, that the send path would overwrite on every packet.
    /// </summary>
    internal RTPHeader(ushort sequenceNumber, uint timestamp, uint syncSource)
    {
        SequenceNumber = sequenceNumber;
        Timestamp = timestamp;
        SyncSource = syncSource;
    }

    /// <summary>
    /// Extract and load the RTP header from an RTP packet.
    /// </summary>
    /// <param name="packet"></param>
    public RTPHeader(byte[] packet) : this(new ReadOnlySpan<byte>(packet))
    { }

    /// <summary>
    /// Extract and load the RTP header from an RTP packet that is only part of a buffer, such as one just decrypted in
    /// place.
    /// </summary>
    internal RTPHeader(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < MIN_HEADER_LEN)
        {
            throw new ApplicationException("The packet did not contain the minimum number of bytes for an RTP header packet.");
        }

        UInt16 firstWord = BinaryPrimitives.ReadUInt16BigEndian(packet);
        SequenceNumber = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2));
        Timestamp = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(4));
        SyncSource = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(8));


        Version = firstWord >> 14;
        PaddingFlag = (firstWord >> 13) & 0x1;
        HeaderExtensionFlag = (firstWord >> 12) & 0x1;
        CSRCCount = (firstWord >> 8) & 0xf;

        MarkerBit = (firstWord >> 7) & 0x1;
        PayloadType = firstWord & 0x7f;

        int headerExtensionLength = 0;
        int headerAndCSRCLength = 12 + 4 * CSRCCount;

        if (HeaderExtensionFlag == 1 && (packet.Length >= (headerAndCSRCLength + 4)))
        {
            ExtensionProfile = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(12 + 4 * CSRCCount));
            headerExtensionLength += 2;
            ExtensionLength = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(14 + 4 * CSRCCount));
            headerExtensionLength += 2 + ExtensionLength * 4;

            if (ExtensionLength > 0 && packet.Length >= (headerAndCSRCLength + 4 + ExtensionLength * 4))
            {
                ExtensionPayload = packet.Slice(headerAndCSRCLength + 4, ExtensionLength * 4).ToArray();
            }
        }

        PayloadSize = packet.Length - (headerAndCSRCLength + headerExtensionLength);
        if (PaddingFlag == 1)
        {
            PaddingCount = packet[packet.Length - 1];
            // RFC 3550 section 5.1: the count includes the count octet itself, so a packet that is all padding,
            // as senders use to probe bandwidth, has a count equal to the payload and no payload. A count larger
            // than the payload is invalid and left alone.
            if (PaddingCount <= PayloadSize)
            {
                PayloadSize -= PaddingCount;
            }
        }
    }

    public byte[] GetHeader(UInt16 sequenceNumber, uint timestamp, uint syncSource)
    {
        SequenceNumber = sequenceNumber;
        Timestamp = timestamp;
        SyncSource = syncSource;

        return GetBytes();
    }

    public byte[] GetBytes()
    {
        byte[] header = new byte[Length];
        WriteTo(header);
        return header;
    }

    /// <summary>
    /// Serialises the header into the start of <paramref name="destination"/>, exactly as <see cref="GetBytes"/>
    /// would, so a packet can be built in a single buffer without a separate array for its header.
    /// </summary>
    /// <param name="destination">The buffer to write to. Must be at least <see cref="Length"/> bytes.</param>
    /// <returns>The number of bytes written, which is <see cref="Length"/>.</returns>
    internal int WriteTo(Span<byte> destination)
    {
        int length = Length;
        Span<byte> header = destination.Slice(0, length);

        // GetBytes writes into a new, zeroed, array and leaves the CSRC list zeroed, so do the same here whatever the
        // destination held before.
        header.Clear();

        WriteFixedFields(header, Version * 16384 + PaddingFlag * 8192 + HeaderExtensionFlag * 4096 + CSRCCount * 256 + MarkerBit * 128 + PayloadType,
            SequenceNumber, Timestamp, SyncSource);

        if (HeaderExtensionFlag == 1)
        {
            BinaryPrimitives.WriteUInt16BigEndian(header.Slice(12 + 4 * CSRCCount), ExtensionProfile);
            BinaryPrimitives.WriteUInt16BigEndian(header.Slice(14 + 4 * CSRCCount), ExtensionLength);
        }

        if (ExtensionLength > 0 && ExtensionPayload != null)
        {
            ExtensionPayload.AsSpan(0, ExtensionLength * 4).CopyTo(header.Slice(16 + 4 * CSRCCount));
        }

        return length;
    }

    /// <summary>
    /// Writes the header of a packet with no CSRCs, padding or extensions, the <see cref="MIN_HEADER_LEN"/> bytes that
    /// <see cref="WriteTo"/> would write for it, without the need for a header object.
    /// </summary>
    internal static void WriteMinimal(Span<byte> destination, int markerBit, int payloadType, ushort sequenceNumber, uint timestamp, uint syncSource) =>
        WriteFixedFields(destination, RTP_VERSION * 16384 + markerBit * 128 + payloadType, sequenceNumber, timestamp, syncSource);

    private static void WriteFixedFields(Span<byte> destination, int firstWord, ushort sequenceNumber, uint timestamp, uint syncSource)
    {
        BinaryPrimitives.WriteUInt16BigEndian(destination, Convert.ToUInt16(firstWord));
        BinaryPrimitives.WriteUInt16BigEndian(destination.Slice(2), sequenceNumber);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(4), timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(destination.Slice(8), syncSource);
    }

    /// <summary>
    /// Parses the header extension elements in the one-byte or two-byte form from RFC 8285.
    /// An extension block with any other profile is not parsed.
    /// </summary>
    public List<RTPHeaderExtensionData> GetHeaderExtensions()
    {

        // See https://github.com/pion/rtp/blob/master/packet.go#L88
        /*
         *  0                   1                   2                   3
         *  0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1
         * +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
         * |V=2|P|X|  CC   |M|     PT      |       sequence number         |
         * +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
         * |                           timestamp                           |
         * +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
         * |           synchronization source (SSRC) identifier            |
         * +=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+=+
         * |            contributing source (CSRC) identifiers             |
         * |                             ....                              |
         * +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
         */

        var extensions = new List<RTPHeaderExtensionData>();

        if (ExtensionPayload == null)
        {
            return extensions;
        }

        var type = ExtensionProfile == ONE_BYTE_EXTENSION_PROFILE ? RTPHeaderExtensionType.OneByte : RTPHeaderExtensionType.TwoByte;
        int offset = 0;

        while (TryReadExtensionElement(ExtensionPayload, ExtensionProfile, ref offset, out int id, out var data))
        {
            extensions.Add(new RTPHeaderExtensionData(id, data.ToArray(), type));
        }

        return extensions;
    }

    /// <summary>
    /// Reads the next element of a header extension block (RFC 8285), without copying it.
    /// </summary>
    /// <param name="block">The extension block, after its profile and length.</param>
    /// <param name="profile">The block's profile, which says which form its elements have.</param>
    /// <param name="offset">Where to read from, 0 for the first element. Moved on to the next one.</param>
    /// <param name="id">The element's ID: 1 to 14 in the one-byte form, 1 to 255 in the two-byte form.</param>
    /// <param name="data">The element's data, which in the two-byte form can be empty.</param>
    /// <returns>False if there are no more elements, or the profile isn't one of RFC 8285's.</returns>
    internal static bool TryReadExtensionElement(ReadOnlySpan<byte> block, int profile, ref int offset, out int id, out ReadOnlySpan<byte> data)
    {
        id = 0;
        data = default;

        bool isOneByte = profile == ONE_BYTE_EXTENSION_PROFILE;

        // RFC 8285 Section 4.3: the low 4 bits of the two-byte profile are "appbits" and are ignored.
        bool isTwoByte = (profile & 0xFFF0) == TWO_BYTE_EXTENSION_PROFILE;

        if (!isOneByte && !isTwoByte)
        {
            // We don't recognize this extension, ignore it.
            return false;
        }

        // RFC 8285 Section 4.1.2: a padding byte supplies no ID or length and is skipped.
        while (offset < block.Length && block[offset] == 0)
        {
            offset++;
        }

        if (offset >= block.Length)
        {
            return false;
        }

        int length;
        int start;

        if (isOneByte)
        {
            id = block[offset] >> 4;

            // RFC 8285 Section 4.1.2 and 4.2: ID 0 with a non-zero length, and the reserved ID 15,
            // end the processing of the whole extension block.
            if (id == 0 || id == 15)
            {
                return false;
            }

            // The one-byte form's 4-bit length is the number of data bytes minus one.
            length = (block[offset] & 0x0F) + 1;
            start = offset + 1;
        }
        else
        {
            if (offset + 1 >= block.Length)
            {
                return false;
            }

            // The two-byte form's 8-bit length is the number of data bytes and can be 0.
            id = block[offset];
            length = block[offset + 1];
            start = offset + 2;
        }

        if (start + length > block.Length)
        {
            // The element runs past the end of the extension block.
            return false;
        }

        data = block.Slice(start, length);
        offset = start + length;
        return true;
    }

    public static bool TryParse(
        ReadOnlySpan<byte> buffer,
        out RTPHeader header,
        out int consumed)
    {
        header = new RTPHeader();
        consumed = 0;
        int offset = 0;
        if (buffer.Length < MIN_HEADER_LEN)
        {
            return false;
        }

        var firstWord = BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(offset));
        offset += 2;

        header.SequenceNumber =BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(offset));
        offset += 2;
        header.Timestamp = BinaryPrimitives.ReadUInt32BigEndian(buffer.Slice(offset));
        offset += 4;
        header.SyncSource = BinaryPrimitives.ReadUInt32BigEndian(buffer.Slice(offset));
        offset += 4;

        header.Version = firstWord >> 14;
        header.PaddingFlag = (firstWord >> 13) & 0x1;
        header.HeaderExtensionFlag = (firstWord >> 12) & 0x1;
        header.CSRCCount = (firstWord >> 8) & 0xf;

        header.MarkerBit = (firstWord >> 7) & 0x1;
        header.PayloadType = firstWord & 0x7f;

        int headerAndCSRCLength = offset + 4 * header.CSRCCount;

        if (header.HeaderExtensionFlag == 1 && (buffer.Length >= (headerAndCSRCLength + 4)))
        {
            header.ExtensionProfile =BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(offset));
            offset += 2;
            header.ExtensionLength = BinaryPrimitives.ReadUInt16BigEndian(buffer.Slice(offset));
            offset += 2 + header.ExtensionLength * 4;

            var extensionPayloadLength = header.ExtensionLength * 4;
            if (header.ExtensionLength > 0 && buffer.Length >= extensionPayloadLength)
            {
                header.ExtensionPayload = new byte[extensionPayloadLength];
                Buffer.BlockCopy(buffer.ToArray(), headerAndCSRCLength + 4, header.ExtensionPayload, 0, extensionPayloadLength);
            }
        }

        header.PayloadSize = buffer.Length - offset;
        if (header.PaddingFlag == 1)
        {
            // ReSharper disable once UseIndexFromEndExpression
            header.PaddingCount = buffer[buffer.Length - 1];
            // RFC 3550 section 5.1, see the constructor: a padding-only packet has no payload.
            if (header.PaddingCount <= header.PayloadSize)
            {
                header.PayloadSize -= header.PaddingCount;
            }
        }

        consumed = offset;
        return header.PayloadSize>=0;
    }

    /// <summary>
    /// Given a previously seen RTP timestamp (previousTs), returns
    /// the difference in RTP‐timestamp units between this header’s
    /// Timestamp and previousTs, correctly handling 32‐bit wraparound.
    /// If previousTs is zero, returns 0.
    /// </summary>
    public uint GetTimestampDelta(uint previousTs)
    {
        if (previousTs == 0)
        {
            return 0;
        }

        uint currentTs = this.Timestamp;
        if (currentTs >= previousTs)
        {
            // No wraparound
            return currentTs - previousTs;
        }
        else
        {
            // Wrapped around 2^32
            const ulong FullRange = (ulong)uint.MaxValue + 1UL;
            ulong diff = (ulong)currentTs + FullRange - previousTs;
            return (uint)(diff & 0xFFFFFFFF);
        }
    }
}
