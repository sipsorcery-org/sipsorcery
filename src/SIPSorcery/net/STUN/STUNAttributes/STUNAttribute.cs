//-----------------------------------------------------------------------------
// Filename: STUNAttribute.cs
//
// Description: Implements STUN message attributes as defined in RFC5389.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 26 Nov 2010	Aaron Clauson	Created, Hobart, Australia.
// 26 Mar 2021  Aaron Clauson   Added ICE-CONTROLLED attribute.
//
// Notes:
//
// 15.  STUN Attributes
//
//   After the STUN header are zero or more attributes.  Each attribute
//   MUST be TLV encoded, with a 16-bit type, 16-bit length, and value.
//   Each STUN attribute MUST end on a 32-bit boundary.  As mentioned
//   above, all fields in an attribute are transmitted most significant
//   bit first.
//
//       0                   1                   2                   3
//       0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1 2 3 4 5 6 7 8 9 0 1
//      +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
//      |         Type                  |            Length             |
//      +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
//      |                         Value (variable)                ....
//      +-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+-+
//
//                    Figure 4: Format of STUN Attributes
//
//
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using CommunityToolkit.HighPerformance.Buffers;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;

namespace SIPSorcery.Net
{
    public enum STUNAttributeTypesEnum : ushort
    {
        Unknown = 0,
        MappedAddress = 0x0001,
        ResponseAddress = 0x0002,       // Not used in RFC5389.
        ChangeRequest = 0x0003,         // Not used in RFC5389.
        SourceAddress = 0x0004,         // Not used in RFC5389.
        ChangedAddress = 0x0005,        // Not used in RFC5389.
        Username = 0x0006,
        Password = 0x0007,              // Not used in RFC5389.
        MessageIntegrity = 0x0008,
        ErrorCode = 0x0009,
        UnknownAttributes = 0x000A,
        ReflectedFrom = 0x000B,         // Not used in RFC5389.
        Realm = 0x0014,
        Nonce = 0x0015,
        RequestedAddressFamily = 0x0017,// Added in RFC6156.
        XORMappedAddress = 0x0020,

        Software = 0x8022,              // Added in RFC5389.
        AlternateServer = 0x8023,       // Added in RFC5389.
        FingerPrint = 0x8028,           // Added in RFC5389.

        IceControlled = 0x8029,         // Added in RFC8445.
        IceControlling = 0x802a,        // Added in RFC8445.
        Priority = 0x0024,              // Added in RFC8445.

        UseCandidate = 0x0025,          // Added in RFC5245.

        // New attributes defined in TURN (RFC5766).
        ChannelNumber = 0x000C,
        Lifetime = 0x000D,
        XORPeerAddress = 0x0012,
        Data = 0x0013,
        XORRelayedAddress = 0x0016,
        EvenPort = 0x0018,
        RequestedTransport = 0x0019,
        DontFragment = 0x001A,
        ReservationToken = 0x0022,

        ConnectionId = 0x002a,          // Added in RFC6062.
    }

    public class STUNAttributeTypes
    {
        public static STUNAttributeTypesEnum GetSTUNAttributeTypeForId(int stunAttributeTypeId)
        {
            return (STUNAttributeTypesEnum)Enum.Parse(typeof(STUNAttributeTypesEnum), stunAttributeTypeId.ToString(), true);
        }
    }

    public class STUNAttributeConstants
    {
        public static readonly byte[] UdpTransportType = new byte[] { 0x11, 0x00, 0x00, 0x00 };     // The payload type for UDP in a RequestedTransport type attribute.
        public static readonly byte[] TcpTransportType = new byte[] { 0x06, 0x00, 0x00, 0x00 };     // The payload type for TCP in a RequestedTransport type attribute.

        /// <summary>
        /// The requested TURN relay ip address is IPv4 (RFC5389, Section 15.1)
        /// </summary>
        public static readonly byte[] IPv4AddressFamily = new byte[] { 0x01, 0x00, 0x00, 0x00 };
        /// <summary>
        /// The requested TURN relay ip address is IPv6 (RFC5389, Section 15.1)
        /// </summary>
        public static readonly byte[] IPv6AddressFamily = new byte[] { 0x02, 0x00, 0x00, 0x00 };
    }

    public class STUNAttribute
    {
        public const short STUNATTRIBUTE_HEADER_LENGTH = 4;

        /// <summary>
        /// The minimum value length, in bytes, of an attribute whose value is a single 32 bit word.
        /// The CHANGE-REQUEST flags, the ERROR-CODE class/number prefix and the CONNECTION-ID value all
        /// occupy one 32 bit word and their parsers index up to the fourth byte, so their value must be at
        /// least this long.
        /// </summary>
        private const int SINGLE_WORD_VALUE_LENGTH = 4;

        private static readonly ILogger logger = LogFactory.CreateLogger<STUNAttribute>();

        public STUNAttributeTypesEnum AttributeType = STUNAttributeTypesEnum.Unknown;
        /// <summary>
        /// The attribute value. Its backing memory must remain valid while the attribute is used.
        /// </summary>
        public ReadOnlyMemory<byte> Value;

        public virtual UInt16 PaddedLength
        {
            get
            {
                return Convert.ToUInt16((Value.Length % 4 == 0) ? Value.Length : Value.Length + (4 - (Value.Length % 4)));
            }
        }

        public STUNAttribute(STUNAttributeTypesEnum attributeType, byte[] value)
            : this(attributeType, value.AsMemory())
        {
        }

        /// <summary>
        /// Creates an attribute backed by the supplied memory without copying it.
        /// </summary>
        /// <param name="attributeType">The STUN attribute type.</param>
        /// <param name="value">The value, which must remain valid while the attribute is used.</param>
        public STUNAttribute(STUNAttributeTypesEnum attributeType, ReadOnlyMemory<byte> value)
        {
            AttributeType = attributeType;
            Value = value;
        }

        public STUNAttribute(STUNAttributeTypesEnum attributeType, ushort value)
        {
            AttributeType = attributeType;
            Value = NetConvert.GetBytes(value);
        }

        public STUNAttribute(STUNAttributeTypesEnum attributeType, uint value)
        {
            AttributeType = attributeType;
            Value = NetConvert.GetBytes(value);
        }

        public STUNAttribute(STUNAttributeTypesEnum attributeType, ulong value)
        {
            AttributeType = attributeType;
            Value = NetConvert.GetBytes(value);
        }

        public static List<STUNAttribute> ParseMessageAttributes(byte[] buffer, int startIndex, int endIndex) => ParseMessageAttributes(buffer, startIndex, endIndex, null);

        public static List<STUNAttribute> ParseMessageAttributes(byte[] buffer, int startIndex, int endIndex, STUNHeader header)
        {
            if (buffer != null && buffer.Length > startIndex && buffer.Length >= endIndex)
            {
                List<STUNAttribute> attributes = new List<STUNAttribute>();
                int startAttIndex = startIndex;

                while (startAttIndex < endIndex - 4)
                {
                    UInt16 stunAttributeType = NetConvert.ParseUInt16(buffer, startAttIndex);
                    UInt16 stunAttributeLength = NetConvert.ParseUInt16(buffer, startAttIndex + 2);
                    byte[] stunAttributeValue = null;

                    STUNAttributeTypesEnum attributeType = STUNAttributeTypes.GetSTUNAttributeTypeForId(stunAttributeType);

                    if (stunAttributeLength > 0)
                    {
                        if (stunAttributeLength + startAttIndex + 4 > endIndex)
                        {
                            logger.LogWarning("The attribute length on a STUN parameter was greater than the available number of bytes. Type: {AttributeType}", attributeType);
                        }
                        else
                        {
                            stunAttributeValue = new byte[stunAttributeLength];
                            Buffer.BlockCopy(buffer, startAttIndex + 4, stunAttributeValue, 0, stunAttributeLength);
                        }
                    }

                    if(stunAttributeValue == null && stunAttributeLength > 0)
                    {
                        break;
                    }

                    // Guard against malformed/truncated attribute values before handing them to the typed
                    // parsers below, several of which index the value bytes without their own length checks.
                    // A value shorter than the minimum its type requires (including a zero-length value for
                    // a type that needs one) is skipped rather than allowed to throw on untrusted input.
                    int stunAttributeValueLength = stunAttributeValue?.Length ?? 0;
                    if (stunAttributeValueLength < GetMinimumValueLength(attributeType))
                    {
                        logger.LogWarning("A STUN {AttributeType} attribute had a value length of {ValueLength} bytes which is below the minimum required and was skipped.", attributeType, stunAttributeValueLength);
                    }
                    else
                    {
                        STUNAttribute attribute = null;
                        if (attributeType == STUNAttributeTypesEnum.ChangeRequest)
                        {
                            attribute = new STUNChangeRequestAttribute(stunAttributeValue);
                        }
                        else if (attributeType == STUNAttributeTypesEnum.MappedAddress || attributeType == STUNAttributeTypesEnum.AlternateServer)
                        {
                            attribute = new STUNAddressAttribute(attributeType, stunAttributeValue);
                        }
                        else if (attributeType == STUNAttributeTypesEnum.ErrorCode)
                        {
                            attribute = new STUNErrorCodeAttribute(stunAttributeValue);
                        }
                        else if (attributeType == STUNAttributeTypesEnum.XORMappedAddress || attributeType == STUNAttributeTypesEnum.XORPeerAddress || attributeType == STUNAttributeTypesEnum.XORRelayedAddress)
                        {
                            if (header == null)
                            {
                                logger.LogWarning("A STUN {AttributeType} attribute requires a STUN header transaction ID but the header was null and the attribute was skipped.", attributeType);
                            }
                            else
                            {
                                attribute = new STUNXORAddressAttribute(attributeType, stunAttributeValue, header.TransactionId);
                            }
                        }
                        else if(attributeType == STUNAttributeTypesEnum.ConnectionId)
                        {
                            attribute = new STUNConnectionIdAttribute(stunAttributeValue);
                        }
                        else
                        {
                            attribute = new STUNAttribute(attributeType, stunAttributeValue);
                        }

                        if (attribute != null)
                        {
                            attributes.Add(attribute);
                        }
                    }

                    // Attributes start on 32 bit word boundaries so where an attribute length is not a multiple of 4 it gets padded.
                    int padding = (stunAttributeLength % 4 != 0) ? 4 - (stunAttributeLength % 4) : 0;

                    startAttIndex = startAttIndex + 4 + stunAttributeLength + padding;
                }

                return attributes;
            }
            else
            {
                return null;
            }
        }

        /// <summary>
        /// Gets the minimum number of value bytes the typed parser for a given attribute requires in order
        /// to be constructed without indexing past the end of the value. Attributes whose value is shorter
        /// than this are treated as malformed and skipped during parsing. A return value of 0 means the
        /// attribute type imposes no minimum (its parser handles an empty or arbitrary length value safely).
        /// </summary>
        private static int GetMinimumValueLength(STUNAttributeTypesEnum attributeType)
        {
            switch (attributeType)
            {
                case STUNAttributeTypesEnum.MappedAddress:
                case STUNAttributeTypesEnum.AlternateServer:
                case STUNAttributeTypesEnum.XORMappedAddress:
                case STUNAttributeTypesEnum.XORPeerAddress:
                case STUNAttributeTypesEnum.XORRelayedAddress:
                    // Reserved byte, address family, 2 byte port and a 4 byte IPv4 address. An attribute
                    // declaring the IPv6 family requires more and is validated again in the address parser.
                    return STUNAddressAttributeBase.ADDRESS_ATTRIBUTE_IPV4_LENGTH;
                case STUNAttributeTypesEnum.ChangeRequest:
                case STUNAttributeTypesEnum.ErrorCode:
                case STUNAttributeTypesEnum.ConnectionId:
                    return SINGLE_WORD_VALUE_LENGTH;
                default:
                    return 0;
            }
        }

        /// <summary>
        /// Writes the attribute, its header and padded value, to a buffer.
        /// </summary>
        /// <param name="buffer">The buffer to write to.</param>
        /// <param name="startIndex">The index in the buffer to write the attribute at.</param>
        /// <returns>The number of bytes the attribute takes, its header and padded value.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="startIndex"/> is past the end of
        /// <paramref name="buffer"/>.</exception>
        /// <exception cref="ArgumentException">The buffer has no room for the attribute at
        /// <paramref name="startIndex"/>.</exception>
        public virtual int ToByteBuffer(byte[] buffer, int startIndex)
        {
            return WriteTo(new MemoryBufferWriter<byte>(buffer.AsMemory(startIndex)));
        }

        /// <summary>
        /// Writes the attribute, its header and padded value, to a buffer writer.
        /// </summary>
        /// <remarks>
        /// The attribute is written to a single span, asked for at its full length with one
        /// <see cref="IBufferWriter{T}.GetSpan(int)"/> before anything is written, and committed with one
        /// <see cref="IBufferWriter{T}.Advance(int)"/>.
        /// </remarks>
        /// <param name="writer">The writer to write the attribute to. Its memory may hold stale data, so the
        /// padding is zeroed.</param>
        /// <returns>The number of bytes the attribute takes, its header and padded value.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
        /// <exception cref="OverflowException">The value is too long for the attribute length field.</exception>
        public virtual int WriteTo(IBufferWriter<byte> writer)
        {
            ArgumentNullException.ThrowIfNull(writer);

            // A derived attribute may report a fixed padded length shorter than its value, such as a change request
            // parsed from a malformed message. Only as much of the value as fits in that length is written, and the
            // header states that length, so the attribute doesn't claim bytes that the next one occupies.
            var paddedLength = PaddedLength;
            var valueLength = Math.Min(Value.Length, paddedLength);
            var length = STUNATTRIBUTE_HEADER_LENGTH + paddedLength;
            var attribute = writer.GetSpan(length).Slice(0, length);

            BinaryPrimitives.WriteUInt16BigEndian(attribute, (ushort)AttributeType);
            BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(2), (ushort)valueLength);
            Value.Span.Slice(0, valueLength).CopyTo(attribute.Slice(STUNATTRIBUTE_HEADER_LENGTH));
            attribute.Slice(STUNATTRIBUTE_HEADER_LENGTH + valueLength).Clear();

            writer.Advance(length);
            return length;
        }

        public new virtual string ToString()
        {
            string attrDescrString = $"STUN Attribute: {AttributeType.ToString()}, length={PaddedLength}.";

            return attrDescrString;
        }
    }
}
