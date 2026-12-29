//-----------------------------------------------------------------------------
// Filename: STUNXORAddressAttribute.cs
//
// Description: Implements STUN XOR mapped address attribute as defined in RFC5389.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 15 Oct 2014	Aaron Clauson	Created, Hobart, Australia.
//
// License: 
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using CommunityToolkit.HighPerformance.Buffers;

namespace SIPSorcery.Net
{
    /// <summary>
    /// This attribute is the same as the mapped address attribute except the address details are XOR'ed with the STUN magic cookie. 
    /// THe reason for this is to stop NAT application layer gateways from doing string replacements of private IP addresses and ports.
    /// </summary>
    public class STUNXORAddressAttribute : STUNAddressAttributeBase
    {
        /// <summary>
        /// Obsolete.
        /// <br/> For IPv6 support, please parse using
        /// <br/> <see cref="STUNXORAddressAttribute(STUNAttributeTypesEnum, byte[], byte[])"/>
        /// <br/> <br/>
        /// Parses an XOR-d (encoded) IPv4 Address attribute.
        /// </summary>
        [Obsolete("Provided for backward compatibility with RFC3489 clients.")]
        public STUNXORAddressAttribute(STUNAttributeTypesEnum attributeType, byte[] attributeValue)
            : this(attributeType, attributeValue, null)
        {
        }

        /// <summary>
        /// Parses an XOR-d (encoded) Address attribute with IPv4/IPv6 support.
        /// </summary>
        /// <param name="attributeType">of <see cref="STUNAttributeTypesEnum.XORMappedAddress"/>
        /// or <see cref="STUNAttributeTypesEnum.XORPeerAddress"/>
        /// or <see cref="STUNAttributeTypesEnum.XORRelayedAddress"/></param>
        /// <param name="attributeValue">the raw bytes</param>
        /// <param name="transactionId">the <see cref="STUNHeader.TransactionId"/></param>
        public STUNXORAddressAttribute(STUNAttributeTypesEnum attributeType, byte[] attributeValue, byte[] transactionId)
            : this(attributeType, attributeValue.AsMemory(), transactionId)
        {
        }

        /// <summary>
        /// Parses an XOR-d (encoded) address attribute from memory with IPv4/IPv6 support.
        /// </summary>
        /// <param name="attributeType">The XOR address attribute type.</param>
        /// <param name="attributeValue">The raw value, which must remain valid while the attribute is used.</param>
        /// <param name="transactionId">The STUN transaction ID.</param>
        public STUNXORAddressAttribute(STUNAttributeTypesEnum attributeType, ReadOnlyMemory<byte> attributeValue, byte[] transactionId)
            : base(attributeType, attributeValue)
        {
            if (attributeValue.Length < ADDRESS_ATTRIBUTE_IPV4_LENGTH)
            {
                throw new ArgumentException($"A STUN XOR address attribute value must be at least {ADDRESS_ATTRIBUTE_IPV4_LENGTH} bytes.", nameof(attributeValue));
            }

            var value = attributeValue.Span;
            Family = value[1];
            AddressAttributeLength = Family == 1 ? ADDRESS_ATTRIBUTE_IPV4_LENGTH : ADDRESS_ATTRIBUTE_IPV6_LENGTH;
            TransactionId = transactionId;

            byte[] address;

            Port = BinaryPrimitives.ReadUInt16BigEndian(value.Slice(2)) ^ (UInt16)(STUNHeader.MAGIC_COOKIE >> 16);
            uint xorAddrBE = BinaryPrimitives.ReadUInt32BigEndian(value.Slice(4)) ^ STUNHeader.MAGIC_COOKIE;
            address = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(address, xorAddrBE);

            if (Family == STUNAttributeConstants.IPv6AddressFamily[0] && TransactionId != null
                && attributeValue.Length >= ADDRESS_ATTRIBUTE_IPV6_LENGTH && TransactionId.Length >= 12)
            {
                var ipv6Address = new byte[16];
                address.CopyTo(ipv6Address, 0);
                for (var i = 0; i < STUNHeader.TRANSACTION_ID_LENGTH; i++)
                {
                    ipv6Address[4 + i] = (byte)(value[8 + i] ^ TransactionId[i]);
                }
                address = ipv6Address;
            }

            Address = new IPAddress(address);
        }

        /// <summary>
        /// Obsolete.
        /// <br/> For IPv6 support, please create using <see cref="STUNXORAddressAttribute(STUNAttributeTypesEnum, int, IPAddress, byte[])"/>
        /// <br/> <br/>
        /// Creates an XOR-d (encoded) IPv4 Address attribute.
        /// </summary>
        [Obsolete("Provided for backward compatibility with RFC3489 clients.")]
        public STUNXORAddressAttribute(STUNAttributeTypesEnum attributeType, int port, IPAddress address)
            : this(attributeType, port, address, null)
        {
        }

        /// <summary>
        /// Creates an XOR-d (encoded) Address attribute with IPv4/IPv6 support.
        /// </summary>
        /// <param name="attributeType">of <see cref="STUNAttributeTypesEnum.XORMappedAddress"/>
        /// or <see cref="STUNAttributeTypesEnum.XORPeerAddress"/>
        /// or <see cref="STUNAttributeTypesEnum.XORRelayedAddress"/></param>
        /// <param name="port">Allocated Port</param>
        /// <param name="address">Allocated IPAddress</param>
        /// <param name="transactionId">the <see cref="STUNHeader.TransactionId"/></param>
        public STUNXORAddressAttribute(STUNAttributeTypesEnum attributeType, int port, IPAddress address, byte[] transactionId)
            : base(attributeType, null)
        {
            Port = port;
            Address = address;
            Family = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 1 : 2;
            AddressAttributeLength = Family == 1 ? ADDRESS_ATTRIBUTE_IPV4_LENGTH : ADDRESS_ATTRIBUTE_IPV6_LENGTH;
            TransactionId = transactionId;
        }

        /// <summary>
        /// Writes the XOR address attribute, its header and value, to a buffer.
        /// </summary>
        /// <param name="buffer">The buffer to write to.</param>
        /// <param name="startIndex">The index in the buffer to write the attribute at.</param>
        /// <returns>The number of bytes the attribute takes, its header and value.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="startIndex"/> is past the end of
        /// <paramref name="buffer"/>.</exception>
        /// <exception cref="ArgumentException">The buffer has no room for the attribute at
        /// <paramref name="startIndex"/>.</exception>
        public override int ToByteBuffer(byte[] buffer, int startIndex)
        {
            return WriteTo(new MemoryBufferWriter<byte>(buffer.AsMemory(startIndex)));
        }

        /// <summary>
        /// Writes the XOR address attribute, its header and value, to a buffer writer.
        /// </summary>
        /// <remarks>
        /// The attribute is written to a single span, asked for at its full length with one
        /// <see cref="IBufferWriter{T}.GetSpan(int)"/> before anything is written, and committed with one
        /// <see cref="IBufferWriter{T}.Advance(int)"/>.
        /// </remarks>
        /// <param name="writer">The writer to write the attribute to. Its memory may hold stale data, so the
        /// reserved byte, and the rest of an IPv6 address that can't be XOR'ed without a transaction ID, are
        /// zeroed.</param>
        /// <returns>The number of bytes the attribute takes, its header and value.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
        public override int WriteTo(IBufferWriter<byte> writer)
        {
            ArgumentNullException.ThrowIfNull(writer);

            var length = STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + PaddedLength;
            var attribute = writer.GetSpan(length).Slice(0, length);

            BinaryPrimitives.WriteUInt16BigEndian(attribute, (ushort)base.AttributeType);
            BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(2), AddressAttributeLength);

            attribute[4] = 0x00;
            attribute[5] = (byte)Family;

#if NETSTANDARD2_1_OR_GREATER || NETCOREAPP2_1_OR_GREATER
            // The address is written to the stack rather than to a new array. 16 bytes holds an IPv6 address.
            Span<byte> addressBytes = stackalloc byte[16];
            Address.TryWriteBytes(addressBytes, out var addressLength);
            ReadOnlySpan<byte> address = addressBytes.Slice(0, addressLength);
#else
            var address = Address.GetAddressBytes();
#endif

            var xorPort = Convert.ToUInt16(Convert.ToUInt16(Port) ^ (ushort)(STUNHeader.MAGIC_COOKIE >> 16));
            var xorAddress = BinaryPrimitives.ReadUInt32BigEndian(address) ^ STUNHeader.MAGIC_COOKIE;
            BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(6), xorPort);
            BinaryPrimitives.WriteUInt32BigEndian(attribute.Slice(8), xorAddress);

            var addressRemainder = attribute.Slice(12);
            if (Family == STUNAttributeConstants.IPv6AddressFamily[0] && TransactionId is not null)
            {
                // The last 12 bytes of an IPv6 address are XOR'ed with the transaction ID.
                for (var i = 0; i < STUNHeader.TRANSACTION_ID_LENGTH; i++)
                {
                    addressRemainder[i] = (byte)(address[4 + i] ^ TransactionId[i]);
                }
            }
            else
            {
                addressRemainder.Clear();
            }

            writer.Advance(length);
            return length;
        }

        public override string ToString()
        {
            string attrDescrStr = $"STUN XOR_MAPPED_ADDRESS Attribute: {base.AttributeType}, address={Address.ToString()}, port={Port}.";

            return attrDescrStr;
        }

        public IPEndPoint GetIPEndPoint()
        {
            if (Address != null)
            {
                return new IPEndPoint(Address, Port);
            }
            else
            {
                return null;
            }
        }
    }
}
