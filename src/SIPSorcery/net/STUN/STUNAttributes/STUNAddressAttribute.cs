//-----------------------------------------------------------------------------
// Filename: STUNAddressAttribute.cs
//
// Description: Implements STUN address attribute as defined in RFC5389.
//
// Author(s):
// Aaron Clauson
//
// History:
// 26 Nov 2010	Aaron Clauson	Created, Hobart, Australia.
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
    /// <remarks>
    /// There's no proper explanation of why this STUN attribute was obsoleted. My guess is to favour using the XOR Maoped Address attribute
    /// BUT that does not help when a STUN server provides this atype of address attribute. It will still need to be parsed and understood,
    /// Reverted this obsoletion on 13 Nov 2024 AC. 
    /// </remarks>
    //[Obsolete("Provided for backward compatibility with RFC3489 clients.")]
    public class STUNAddressAttribute : STUNAddressAttributeBase
    {
        /// <summary>
        /// Parses an IPv4 Address attribute.
        /// </summary>
        /// <remarks>
        /// There's no proper explanation of why this STUN attribute was obsoleted. My guess is to favour using the XOR Maoped Address attribute
        /// BUT that does not help when a STUN server provides this atype of address attribute. It will still need to be parsed and understood,
        /// Reverted this obsoletion on 13 Nov 2024 AC. 
        /// </remarks>
        //[Obsolete("Provided for backward compatibility with RFC3489 clients.")]
        public STUNAddressAttribute(byte[] attributeValue)
            : this(STUNAttributeTypesEnum.MappedAddress, attributeValue.AsMemory())
        {
        }

        /// <summary>
        /// Parses an IPv4 address attribute from memory.
        /// </summary>
        /// <param name="attributeValue">The raw value, which must remain valid while the attribute is used.</param>
        public STUNAddressAttribute(ReadOnlyMemory<byte> attributeValue)
            : this(STUNAttributeTypesEnum.MappedAddress, attributeValue)
        {
        }

        /// <summary>
        /// Parses an IPv4 Address attribute.
        /// </summary>
        /// <remarks>
        /// There's no proper explanation of why this STUN attribute was obsoleted. My guess is to favour using the XOR Maoped Address attribute
        /// BUT that does not help when a STUN server provides this atype of address attribute. It will still need to be parsed and understood,
        /// Reverted this obsoletion on 13 Nov 2024 AC. 
        /// </remarks>
        //[Obsolete("Provided for backward compatibility with RFC3489 clients.")]
        public STUNAddressAttribute(STUNAttributeTypesEnum attributeType, byte[] attributeValue)
            : this(attributeType, attributeValue.AsMemory())
        {
        }

        /// <summary>
        /// Parses an IPv4 address attribute of the specified type from memory.
        /// </summary>
        /// <param name="attributeType">The STUN address attribute type.</param>
        /// <param name="attributeValue">The raw value, which must remain valid while the attribute is used.</param>
        public STUNAddressAttribute(STUNAttributeTypesEnum attributeType, ReadOnlyMemory<byte> attributeValue)
            : base(attributeType, attributeValue)
        {
            if (attributeValue.Length < ADDRESS_ATTRIBUTE_IPV4_LENGTH)
            {
                throw new ArgumentException($"A STUN address attribute value must be at least {ADDRESS_ATTRIBUTE_IPV4_LENGTH} bytes.", nameof(attributeValue));
            }

            var value = attributeValue.Span;
            Port = BinaryPrimitives.ReadUInt16BigEndian(value.Slice(2));

            Address = new IPAddress(new byte[] { value[4], value[5], value[6], value[7] });
        }

        /// <summary>
        /// Parses an IPv4 Address attribute.
        /// </summary>
        /// <remarks>
        /// There's no proper explanation of why this STUN attribute was obsoleted. My guess is to favour using the XOR Maoped Address attribute
        /// BUT that does not help when a STUN server provides this atype of address attribute. It will still need to be parsed and understood,
        /// Reverted this obsoletion on 13 Nov 2024 AC. 
        /// </remarks>
        //[Obsolete("Provided for backward compatibility with RFC3489 clients.")]
        public STUNAddressAttribute(STUNAttributeTypesEnum attributeType, int port, IPAddress address)
            : base(attributeType, null)
        {
            Port = port;
            Address = address;

            base.AttributeType = attributeType;
            //base.Length = ADDRESS_ATTRIBUTE_LENGTH;
        }

        /// <summary>
        /// Writes the IPv4 address attribute, its header and value, to a buffer.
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
        /// Writes the IPv4 address attribute, its header and value, to a buffer writer.
        /// </summary>
        /// <remarks>
        /// The attribute is written to a single span, asked for at its full length with one
        /// <see cref="IBufferWriter{T}.GetSpan(int)"/> before anything is written, and committed with one
        /// <see cref="IBufferWriter{T}.Advance(int)"/>.
        /// </remarks>
        /// <param name="writer">The writer to write the attribute to. Its memory may hold stale data, so the
        /// reserved byte is zeroed.</param>
        /// <returns>The number of bytes the attribute takes, its header and value.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
        public override int WriteTo(IBufferWriter<byte> writer)
        {
            ArgumentNullException.ThrowIfNull(writer);

            var length = STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + ADDRESS_ATTRIBUTE_IPV4_LENGTH;
            var attribute = writer.GetSpan(length).Slice(0, length);

            BinaryPrimitives.WriteUInt16BigEndian(attribute, (ushort)base.AttributeType);
            BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(2), ADDRESS_ATTRIBUTE_IPV4_LENGTH);

            attribute[4] = 0x00;
            attribute[5] = (byte)Family;

            BinaryPrimitives.WriteUInt16BigEndian(attribute.Slice(6), Convert.ToUInt16(Port));
#if NETSTANDARD2_1_OR_GREATER || NETCOREAPP2_1_OR_GREATER
            // The address is written to the stack rather than to a new array. 16 bytes holds an IPv6 address, of which,
            // as before, only the first 4 bytes are written.
            Span<byte> addressBytes = stackalloc byte[16];
            Address.TryWriteBytes(addressBytes, out _);
            addressBytes.Slice(0, 4).CopyTo(attribute.Slice(8));
#else
            Address.GetAddressBytes().AsSpan(0, 4).CopyTo(attribute.Slice(8));
#endif

            writer.Advance(length);
            return length;
        }

        public override string ToString()
        {
            string attrDescrStr = $"STUN Attribute: {base.AttributeType}, address={Address.ToString()}, port={Port}.";

            return attrDescrStr;
        }
    }
}
