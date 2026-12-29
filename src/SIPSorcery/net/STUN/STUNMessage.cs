//-----------------------------------------------------------------------------
// Filename: STUNMessage.cs
//
// Description: Implements STUN Message as defined in RFC5389.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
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
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.HighPerformance.Buffers;
using Microsoft.Extensions.Logging;
using SIPSorcery.Sys;
#if NET6_0_OR_GREATER
using HmacSha1Key = System.ReadOnlySpan<byte>;
#else
// HMACSHA1 only takes its key as an array on these frameworks, so the key is carried as one, to avoid copying it.
using HmacSha1Key = byte[];
#endif

namespace SIPSorcery.Net
{
    public class STUNMessage
    {
        private const int FINGERPRINT_XOR = 0x5354554e;
        private const int MESSAGE_INTEGRITY_ATTRIBUTE_HMAC_LENGTH = 20;
        private const int FINGERPRINT_ATTRIBUTE_CRC32_LENGTH = 4;
#if NET6_0_OR_GREATER
        // ICE passwords are at most 256 characters, see https://tools.ietf.org/html/rfc8445#section-5.3.
        private const int StackallocKeyMaxLength = 256;
#endif

        private static readonly ILogger logger = LogFactory.CreateLogger<STUNMessage>();

        /// <summary>
        /// For parsed STUN messages this indicates whether a valid fingerprint
        /// as attached to the message.
        /// </summary>
        public bool isFingerprintValid { get; private set; } = false;

        /// <summary>
        /// For received STUN messages this is the raw buffer.
        /// </summary>
        private byte[] _receivedBuffer;

        public STUNHeader Header = new STUNHeader();
        public List<STUNAttribute> Attributes = new List<STUNAttribute>();

        public ushort PaddedSize
        {
            get
            {
                return (ushort)(STUNHeader.STUN_HEADER_LENGTH + Header.MessageLength);
            }
        }

        public STUNMessage()
        { }

        public STUNMessage(STUNMessageTypesEnum stunMessageType)
        {
            Header = new STUNHeader(stunMessageType);
        }

        public void AddUsernameAttribute(string username)
        {
            byte[] usernameBytes = Encoding.UTF8.GetBytes(username);
            Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Username, usernameBytes));
        }

        public void AddNonceAttribute(string nonce)
        {
            byte[] nonceBytes = Encoding.UTF8.GetBytes(nonce);
            Attributes.Add(new STUNAttribute(STUNAttributeTypesEnum.Nonce, nonceBytes));
        }

        public void AddXORMappedAddressAttribute(IPAddress remoteAddress, int remotePort)
        {
            AddXORAddressAttribute(STUNAttributeTypesEnum.XORMappedAddress, remoteAddress, remotePort);
        }

        public void AddXORPeerAddressAttribute(IPAddress remoteAddress, int remotePort)
        {
            AddXORAddressAttribute(STUNAttributeTypesEnum.XORPeerAddress, remoteAddress, remotePort);
        }

        public void AddXORAddressAttribute(STUNAttributeTypesEnum addressType, IPAddress remoteAddress, int remotePort)
        {
            STUNXORAddressAttribute xorAddressAttribute = new STUNXORAddressAttribute(addressType, remotePort, remoteAddress, Header.TransactionId);
            Attributes.Add(xorAddressAttribute);
        }

        /// <summary>
        /// Parses a STUN message from the start of a buffer.
        /// </summary>
        /// <param name="buffer">The buffer to parse.</param>
        /// <param name="bufferLength">The number of bytes in the buffer that belong to the message.</param>
        /// <returns>The parsed message, or null if the buffer cannot hold one.</returns>
        /// <exception cref="ApplicationException">The buffer is long enough to hold a header but does not
        /// begin with the two zero bits every STUN message starts with.</exception>
        public static STUNMessage ParseSTUNMessage(byte[] buffer, int bufferLength)
        {
            if (buffer != null && buffer.Length > 0 && buffer.Length >= bufferLength)
            {
                STUNMessage stunMessage = new STUNMessage();
                stunMessage._receivedBuffer = buffer.AsSpan(0, bufferLength).ToArray();
                stunMessage.Header = STUNHeader.ParseSTUNHeader(buffer);

                if (stunMessage.Header == null)
                {
                    // ParseSTUNHeader returns null for a buffer too short to hold the 20 byte header, and a
                    // buffer whose first two bits are zero takes that null path rather than the "did not
                    // begin with 0x00" throw. Dereferencing the null header raised a NullReferenceException
                    // that callers had no way to tell apart from a bug in this class, and on the TURN over
                    // TLS read loop it ended the loop for good. Report it the way the TURN server already
                    // reads this method's result, as a message that could not be parsed.
                    // See GHSA-6848-qmp4-652w.
                    return null;
                }

                if (stunMessage.Header.MessageLength > 0)
                {
                    // The header claims there are attributes, so attempt to parse them. ParseMessageAttributes
                    // returns null (rather than an empty list) when the buffer is too short or malformed to
                    // contain any attributes. The "?? stunMessage.Attributes" guards against that null: the
                    // Attributes field is initialised to an empty list when the STUNMessage is constructed, so
                    // on a null result we fall back to that empty list rather than overwriting it with null.
                    // This keeps Attributes non-null so the "stunMessage.Attributes.Count" access below (and
                    // any caller that enumerates Attributes) cannot throw a NullReferenceException.
                    stunMessage.Attributes = STUNAttribute.ParseMessageAttributes(buffer, STUNHeader.STUN_HEADER_LENGTH, bufferLength, stunMessage.Header) ?? stunMessage.Attributes;
                }

                if (stunMessage.Attributes.Count > 0 && stunMessage.Attributes.Last().AttributeType == STUNAttributeTypesEnum.FingerPrint)
                {
                    // Check fingerprint.
                    var fingerprintAttribute = stunMessage.Attributes.Last();

                    var input = buffer.AsSpan(0, bufferLength - STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH - FINGERPRINT_ATTRIBUTE_CRC32_LENGTH).ToArray();

                    uint crc = Crc32.Compute(input) ^ FINGERPRINT_XOR;
                    var fingerPrint = new byte[4];
                    BinaryPrimitives.WriteUInt32BigEndian(fingerPrint, crc);

                    //logger.LogDebug($"STUNMessage supplied fingerprint attribute: {fingerprintAttribute.Value.HexStr()}.");
                    //logger.LogDebug($"STUNMessage calculated fingerprint attribute: {fingerPrint.HexStr()}.");

                    if (fingerprintAttribute.Value.Span.SequenceEqual(fingerPrint))
                    {
                        stunMessage.isFingerprintValid = true;
                    }
                }

                return stunMessage;
            }

            return null;
        }

        public byte[] ToByteBufferStringKey(string messageIntegrityKey, bool addFingerprint)
        {
            return ToByteBuffer(messageIntegrityKey.NotNullOrBlank() ? System.Text.Encoding.UTF8.GetBytes(messageIntegrityKey) : null, addFingerprint);
        }

        /// <summary>
        /// Serialises the message to a buffer writer, using a string key for the MESSAGE-INTEGRITY attribute.
        /// </summary>
        /// <param name="writer">The writer to serialise the message to.</param>
        /// <param name="messageIntegrityKey">The key, UTF-8 encoded, to add a MESSAGE-INTEGRITY attribute with, or null or blank for none.</param>
        /// <param name="addFingerprint">Whether to add a FINGERPRINT attribute.</param>
        /// <returns>The number of bytes written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The attributes are too long for a STUN message, or an attribute
        /// writes a different number of bytes than its header and padded length.</exception>
        public int WriteToStringKey(IBufferWriter<byte> writer, ReadOnlySpan<char> messageIntegrityKey, bool addFingerprint)
        {
            // Blank as NotNullOrBlank defines it, which, unlike IsWhiteSpace, counts control characters.
            if (messageIntegrityKey.Trim(TypeExtensions.WhiteSpaceChars).IsEmpty)
            {
                return WriteTo(writer, null, addFingerprint);
            }

#if NET6_0_OR_GREATER
            // The key is encoded to the stack, or to a pooled array when it's long, rather than to a new array.
            var keyLength = Encoding.UTF8.GetByteCount(messageIntegrityKey);
            byte[] rented = null;
            Span<byte> key = keyLength <= StackallocKeyMaxLength
                ? stackalloc byte[StackallocKeyMaxLength]
                : (rented = ArrayPool<byte>.Shared.Rent(keyLength));
            key = key.Slice(0, keyLength);

            try
            {
                Encoding.UTF8.GetBytes(messageIntegrityKey, key);
                return WriteTo(writer, key, addFingerprint);
            }
            finally
            {
                // The key is a password, so it's cleared before the memory is reused.
                key.Clear();

                if (rented is not null)
                {
                    ArrayPool<byte>.Shared.Return(rented);
                }
            }
#else
            return WriteTo(writer, Encoding.UTF8.GetBytes(messageIntegrityKey.ToArray()), addFingerprint);
#endif
        }

#if !NET6_0_OR_GREATER
        /// <summary>
        /// Serialises the message to a buffer writer, using a string key for the MESSAGE-INTEGRITY attribute.
        /// </summary>
        /// <remarks>
        /// Not every one of these frameworks can encode a span without copying it. Callers in this library that hold the
        /// key in a string bind to this overload rather than the <see cref="ReadOnlySpan{T}"/> one, so the key isn't copied.
        /// </remarks>
        /// <param name="writer">The writer to serialise the message to.</param>
        /// <param name="messageIntegrityKey">The key, UTF-8 encoded, to add a MESSAGE-INTEGRITY attribute with, or null or blank for none.</param>
        /// <param name="addFingerprint">Whether to add a FINGERPRINT attribute.</param>
        /// <returns>The number of bytes written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The attributes are too long for a STUN message, or an attribute
        /// writes a different number of bytes than its header and padded length.</exception>
        internal int WriteToStringKey(IBufferWriter<byte> writer, string messageIntegrityKey, bool addFingerprint)
        {
            return WriteTo(writer, messageIntegrityKey.NotNullOrBlank() ? Encoding.UTF8.GetBytes(messageIntegrityKey) : null, addFingerprint);
        }
#endif

        /// <summary>
        /// Serialises the message to a byte array.
        /// </summary>
        /// <param name="messageIntegrityKey">The key to add a MESSAGE-INTEGRITY attribute with, or null or empty for none.</param>
        /// <param name="addFingerprint">Whether to add a FINGERPRINT attribute.</param>
        /// <returns>The serialised message.</returns>
        /// <exception cref="InvalidOperationException">The attributes are too long for a STUN message, or an attribute
        /// writes a different number of bytes than its header and padded length.</exception>
        public byte[] ToByteBuffer(byte[] messageIntegrityKey, bool addFingerprint)
        {
            // The array is allocated at the exact message length, so the writer never has to grow it.
            var buffer = new byte[GetMessageLength(messageIntegrityKey is { Length: > 0 }, addFingerprint)];
            WriteTo(new MemoryBufferWriter<byte>(buffer), messageIntegrityKey, addFingerprint);
            return buffer;
        }

        /// <summary>
        /// Serialises the message to a buffer writer.
        /// </summary>
        /// <remarks>
        /// The whole message is written to a single block of memory, asked for at its full length with one
        /// <see cref="IBufferWriter{T}.GetMemory(int)"/> before anything is written so the writer never has to grow,
        /// and committed with one <see cref="IBufferWriter{T}.Advance(int)"/>. The attributes are written to it
        /// through a <see cref="MemoryBufferWriter{T}"/>.
        /// </remarks>
        /// <param name="writer">The writer to serialise the message to.</param>
        /// <param name="messageIntegrityKey">The key to add a MESSAGE-INTEGRITY attribute with, or empty for none. A null
        /// array converts to an empty span.</param>
        /// <param name="addFingerprint">Whether to add a FINGERPRINT attribute.</param>
        /// <returns>The number of bytes written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The attributes are too long for a STUN message, or an attribute
        /// writes a different number of bytes than its header and padded length.</exception>
        public int WriteTo(IBufferWriter<byte> writer, ReadOnlySpan<byte> messageIntegrityKey, bool addFingerprint)
        {
            // An empty key would authenticate nothing, so it's taken for no key, as a blank string key is.
            var addMessageIntegrity = !messageIntegrityKey.IsEmpty;
#if NET6_0_OR_GREATER
            return WriteTo(writer, messageIntegrityKey, addMessageIntegrity, addFingerprint);
#else
            return WriteTo(writer, addMessageIntegrity ? messageIntegrityKey.ToArray() : null, addMessageIntegrity, addFingerprint);
#endif
        }

#if !NET6_0_OR_GREATER
        /// <summary>
        /// Serialises the message to a buffer writer, with the MESSAGE-INTEGRITY key in an array.
        /// </summary>
        /// <remarks>
        /// HMACSHA1 only takes its key as an array on this framework. Callers in this library that hold the key in an
        /// array bind to this overload rather than the <see cref="ReadOnlySpan{T}"/> one, so the key isn't copied.
        /// </remarks>
        /// <param name="writer">The writer to serialise the message to.</param>
        /// <param name="messageIntegrityKey">The key to add a MESSAGE-INTEGRITY attribute with, or null or empty for none.</param>
        /// <param name="addFingerprint">Whether to add a FINGERPRINT attribute.</param>
        /// <returns>The number of bytes written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The attributes are too long for a STUN message, or an attribute
        /// writes a different number of bytes than its header and padded length.</exception>
        internal int WriteTo(IBufferWriter<byte> writer, byte[] messageIntegrityKey, bool addFingerprint)
        {
            return WriteTo(writer, messageIntegrityKey, messageIntegrityKey is { Length: > 0 }, addFingerprint);
        }
#endif

        /// <summary>
        /// Serialises the message to a buffer writer.
        /// </summary>
        /// <param name="writer">The writer to serialise the message to.</param>
        /// <param name="messageIntegrityKey">The key to add the MESSAGE-INTEGRITY attribute with.</param>
        /// <param name="addMessageIntegrity">Whether to add a MESSAGE-INTEGRITY attribute.</param>
        /// <param name="addFingerprint">Whether to add a FINGERPRINT attribute.</param>
        /// <returns>The number of bytes written.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
        /// <exception cref="InvalidOperationException">The attributes are too long for a STUN message, or an attribute
        /// writes a different number of bytes than its header and padded length.</exception>
        private int WriteTo(IBufferWriter<byte> writer, HmacSha1Key messageIntegrityKey, bool addMessageIntegrity, bool addFingerprint)
        {
            ArgumentNullException.ThrowIfNull(writer);

            var messageLength = GetMessageLength(addMessageIntegrity, addFingerprint);

            // The writer's memory may hold stale data, so every byte of the message is written below.
            var memory = writer.GetMemory(messageLength).Slice(0, messageLength);
            var buffer = memory.Span;

            var fingerprintLength = addFingerprint ? STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + FINGERPRINT_ATTRIBUTE_CRC32_LENGTH : 0;
            var integrityLength = addMessageIntegrity ? STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + MESSAGE_INTEGRITY_ATTRIBUTE_HMAC_LENGTH : 0;
            var attributesLength = messageLength - STUNHeader.STUN_HEADER_LENGTH - fingerprintLength;

            BinaryPrimitives.WriteUInt16BigEndian(buffer, (ushort)Header.MessageType);
            BinaryPrimitives.WriteUInt16BigEndian(buffer.Slice(2), (ushort)attributesLength);
            BinaryPrimitives.WriteUInt32BigEndian(buffer.Slice(4), STUNHeader.MAGIC_COOKIE);

            Header.TransactionId.AsSpan(0, STUNHeader.TRANSACTION_ID_LENGTH).CopyTo(buffer.Slice(8));

            var attributesWriter = new MemoryBufferWriter<byte>(memory.Slice(STUNHeader.STUN_HEADER_LENGTH));
            foreach (var attr in Attributes)
            {
                attr.WriteTo(attributesWriter);
            }

            // The message is sized from each attribute's header and padded length. An attribute that wrote a different
            // number of bytes would misplace MESSAGE-INTEGRITY and FINGERPRINT, and leave bytes of the writer's memory,
            // possibly from an earlier message, unwritten at the end of the message.
            if (attributesWriter.WrittenCount != attributesLength - integrityLength)
            {
                throw new InvalidOperationException("A STUN attribute wrote a different number of bytes than its header and padded length.");
            }

            var attributeIndex = STUNHeader.STUN_HEADER_LENGTH + attributesWriter.WrittenCount;

            //logger.LogDebug($"Pre HMAC STUN message: {ByteBufferInfo.HexStr(buffer, attributeIndex)}");

            if (addMessageIntegrity)
            {
                var integrityAttribute = buffer.Slice(attributeIndex, STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + MESSAGE_INTEGRITY_ATTRIBUTE_HMAC_LENGTH);
                BinaryPrimitives.WriteUInt16BigEndian(integrityAttribute, (ushort)STUNAttributeTypesEnum.MessageIntegrity);
                BinaryPrimitives.WriteUInt16BigEndian(integrityAttribute.Slice(2), MESSAGE_INTEGRITY_ATTRIBUTE_HMAC_LENGTH);
                ComputeHmacSha1(messageIntegrityKey, buffer.Slice(0, attributeIndex), integrityAttribute.Slice(STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH));
                attributeIndex += integrityAttribute.Length;
            }

            if (addFingerprint)
            {
                // The fingerprint attribute length has not been included in the length in the STUN header so adjust it now.
                BinaryPrimitives.WriteUInt16BigEndian(buffer.Slice(2), (ushort)(attributesLength + fingerprintLength));

                var crc = Crc32.Compute(buffer.Slice(0, attributeIndex)) ^ FINGERPRINT_XOR;
                var fingerprintAttribute = buffer.Slice(attributeIndex, fingerprintLength);
                BinaryPrimitives.WriteUInt16BigEndian(fingerprintAttribute, (ushort)STUNAttributeTypesEnum.FingerPrint);
                BinaryPrimitives.WriteUInt16BigEndian(fingerprintAttribute.Slice(2), FINGERPRINT_ATTRIBUTE_CRC32_LENGTH);
                BinaryPrimitives.WriteUInt32BigEndian(fingerprintAttribute.Slice(STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH), crc);
            }

            writer.Advance(messageLength);
            return messageLength;
        }

        /// <summary>
        /// Gets the length the message takes once serialised.
        /// </summary>
        /// <param name="hasMessageIntegrity">Whether a MESSAGE-INTEGRITY attribute is added.</param>
        /// <param name="addFingerprint">Whether a FINGERPRINT attribute is added.</param>
        /// <returns>The length of the serialised message, header included.</returns>
        /// <exception cref="InvalidOperationException">The attributes are too long for the message length field.</exception>
        private int GetMessageLength(bool hasMessageIntegrity, bool addFingerprint)
        {
            var attributesLength = 0;
            foreach (var attribute in Attributes)
            {
                attributesLength += STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + attribute.PaddedLength;
            }

            if (hasMessageIntegrity)
            {
                attributesLength += STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + MESSAGE_INTEGRITY_ATTRIBUTE_HMAC_LENGTH;
            }

            if (addFingerprint)
            {
                attributesLength += STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + FINGERPRINT_ATTRIBUTE_CRC32_LENGTH;
            }

            if (attributesLength is > ushort.MaxValue)
            {
                throw new InvalidOperationException("The STUN message attributes are too long for the message length field.");
            }

            return STUNHeader.STUN_HEADER_LENGTH + attributesLength;
        }

        /// <summary>
        /// Computes an HMAC-SHA1 into a span, without copying the data where the framework allows it.
        /// </summary>
        /// <param name="key">The HMAC key.</param>
        /// <param name="data">The data to authenticate.</param>
        /// <param name="destination">The span to write the 20 byte HMAC to.</param>
        private static void ComputeHmacSha1(HmacSha1Key key, ReadOnlySpan<byte> data, Span<byte> destination)
        {
#if NET6_0_OR_GREATER
            HMACSHA1.HashData(key, data, destination);
#elif NETSTANDARD2_1_OR_GREATER || NETCOREAPP2_1_OR_GREATER
            using var hmacSHA = new HMACSHA1(key);
            hmacSHA.TryComputeHash(data, destination, out _);
#else
            // HMACSHA1 only hashes arrays on this framework.
            using var hmacSHA = new HMACSHA1(key);
            var rented = ArrayPool<byte>.Shared.Rent(data.Length);
            try
            {
                data.CopyTo(rented);
                hmacSHA.ComputeHash(rented, 0, data.Length).CopyTo(destination);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
#endif
        }

        public override string ToString()
        {
            string messageDescr = $"STUN Message: {Header.MessageType.ToString()}, length={Header.MessageLength}";

            foreach (STUNAttribute attribute in Attributes)
            {
                messageDescr += $"\n {attribute.ToString()}";
            }

            return messageDescr;
        }

        /// <summary>
        /// Returns the first attribute of the requested type, or <c>null</c> if none is
        /// present. Plain <c>foreach</c> rather than LINQ so this stays cheap on the hot
        /// path — STUN messages routinely carry only a handful of attributes.
        /// </summary>
        public STUNAttribute GetFirstAttribute(STUNAttributeTypesEnum attributeType)
        {
            foreach (var attribute in Attributes)
            {
                if (attribute.AttributeType == attributeType)
                {
                    return attribute;
                }
            }
            return null;
        }

        /// <summary>
        /// Check that the message integrity attribute is correct.
        /// </summary>
        /// <param name="messageIntegrityKey">The message integrity key that was used to generate
        /// the HMAC for the original message.</param>
        /// <returns>True if the HMAC of the STUN message is valid. False if not.</returns>
        public bool CheckIntegrity(byte[] messageIntegrityKey)
        {
            bool isHmacValid = false;

            // Find the MESSAGE-INTEGRITY attribute. It can be either:
            // - The last attribute (no FINGERPRINT present)
            // - The second-to-last attribute (FINGERPRINT is last)
            STUNAttribute messageIntegrityAttribute = null;
            bool hasFingerprint = false;

            if (Attributes.Count >= 1 && Attributes[Attributes.Count - 1].AttributeType == STUNAttributeTypesEnum.MessageIntegrity)
            {
                messageIntegrityAttribute = Attributes[Attributes.Count - 1];
            }
            else if (Attributes.Count >= 2 && Attributes[Attributes.Count - 1].AttributeType == STUNAttributeTypesEnum.FingerPrint
                     && Attributes[Attributes.Count - 2].AttributeType == STUNAttributeTypesEnum.MessageIntegrity)
            {
                messageIntegrityAttribute = Attributes[Attributes.Count - 2];
                hasFingerprint = true;
            }

            if (messageIntegrityAttribute != null && _receivedBuffer != null)
            {
                // When FINGERPRINT is present and valid, verify it first.
                if (hasFingerprint && !isFingerprintValid)
                {
                    return false;
                }

                // Calculate the pre-image length: everything before the MESSAGE-INTEGRITY attribute.
                int fingerprintSize = hasFingerprint
                    ? STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH + FINGERPRINT_ATTRIBUTE_CRC32_LENGTH
                    : 0;

                int preImageLength = _receivedBuffer.Length
                    - fingerprintSize
                    - STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH
                    - MESSAGE_INTEGRITY_ATTRIBUTE_HMAC_LENGTH;

                // Per RFC 5389 Section 15.4: the message length field must be adjusted to
                // include MESSAGE-INTEGRITY but exclude FINGERPRINT (if present).
                ushort length = hasFingerprint
                    ? (ushort)(Header.MessageLength - STUNAttribute.STUNATTRIBUTE_HEADER_LENGTH - FINGERPRINT_ATTRIBUTE_CRC32_LENGTH)
                    : Header.MessageLength;

                    BinaryPrimitives.WriteUInt16BigEndian(_receivedBuffer.AsSpan(2), length);

                HMACSHA1 hmacSHA = new HMACSHA1(messageIntegrityKey);
                byte[] calculatedHmac = hmacSHA.ComputeHash(_receivedBuffer, 0, preImageLength);

                isHmacValid = messageIntegrityAttribute.Value.Span.SequenceEqual(calculatedHmac);
            }

            return isHmacValid;
        }
    }
}
