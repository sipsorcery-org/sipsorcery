//-----------------------------------------------------------------------------
// Filename: TurnChannelData.cs
//
// Description: Framing for TURN ChannelData messages (RFC 8656 Section 12.4).
// Once a channel is bound to a peer, data to and from that peer goes in a 4 byte
// header instead of the 36 bytes a Send or Data indication takes.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 13 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;

namespace SIPSorcery.Net;

/// <summary>
/// Builds and reads TURN ChannelData messages (RFC 8656 Section 12.4): a 2 byte channel number,
/// a 2 byte length and the data. Over TCP and TLS the message is padded to a multiple of four
/// bytes; over UDP the padding is optional, and the length field, not the datagram, says where the
/// data ends (RFC 8656 Section 12.5).
/// </summary>
internal static class TurnChannelData
{
    /// <summary>
    /// The channel number and length fields.
    /// </summary>
    public const int HEADER_LENGTH = 4;

    /// <summary>
    /// The lowest channel number a client can bind (RFC 8656 Section 12).
    /// </summary>
    public const ushort MIN_CHANNEL_NUMBER = 0x4000;

    /// <summary>
    /// The highest channel number a client can bind. RFC 8656 Section 12 narrowed RFC 5766's range,
    /// which went to 0x7FFF, so the first byte of a ChannelData message is 64 to 79 and can be told
    /// apart from STUN, DTLS and RTP on the same socket (RFC 7983).
    /// </summary>
    public const ushort MAX_CHANNEL_NUMBER = 0x4FFF;

    /// <summary>
    /// Whether a message beginning with this byte is ChannelData: its first two bits are 01. That
    /// takes in RFC 5766's whole range, so a server using a channel number above 0x4FFF is still
    /// framed correctly, though this end only binds numbers up to <see cref="MAX_CHANNEL_NUMBER"/>.
    /// </summary>
    public static bool IsChannelData(byte firstByte) => (firstByte & 0xC0) == 0x40;

    /// <summary>
    /// The number of bytes padding a ChannelData message with this much data to a multiple of four.
    /// </summary>
    public static int GetPadding(int dataLength) => (4 - (dataLength % 4)) % 4;

    /// <summary>
    /// Builds a ChannelData message.
    /// </summary>
    /// <param name="channelNumber">The channel bound to the peer.</param>
    /// <param name="data">The data for the peer.</param>
    /// <param name="pad">True to pad the message to a multiple of four bytes, which TCP and TLS
    /// require and UDP doesn't.</param>
    /// <returns>The message.</returns>
    public static byte[] Build(ushort channelNumber, byte[] data, bool pad)
    {
        if (data == null)
        {
            throw new ArgumentNullException(nameof(data));
        }
        else if (data.Length > ushort.MaxValue)
        {
            throw new ArgumentException("ChannelData can carry at most 65535 bytes.", nameof(data));
        }

        var message = new byte[HEADER_LENGTH + data.Length + (pad ? GetPadding(data.Length) : 0)];
        message[0] = (byte)(channelNumber >> 8);
        message[1] = (byte)channelNumber;
        message[2] = (byte)(data.Length >> 8);
        message[3] = (byte)data.Length;
        Buffer.BlockCopy(data, 0, message, HEADER_LENGTH, data.Length);
        return message;
    }

    /// <summary>
    /// Reads a ChannelData message: its channel number and a copy of its data, with any padding left
    /// out.
    /// </summary>
    /// <param name="message">The message, from its first byte. Bytes after the data, padding or not,
    /// are ignored.</param>
    /// <param name="channelNumber">The channel the message is on.</param>
    /// <param name="data">The data the message carries.</param>
    /// <returns>False if the message isn't ChannelData or is shorter than its length field says.</returns>
    public static bool TryParse(byte[] message, out ushort channelNumber, out byte[] data)
    {
        channelNumber = 0;
        data = null;

        if (message == null || message.Length < HEADER_LENGTH || !IsChannelData(message[0]))
        {
            return false;
        }

        int dataLength = (message[2] << 8) | message[3];

        if (message.Length < HEADER_LENGTH + dataLength)
        {
            return false;
        }

        channelNumber = (ushort)((message[0] << 8) | message[1]);
        data = new byte[dataLength];
        Buffer.BlockCopy(message, HEADER_LENGTH, data, 0, dataLength);
        return true;
    }
}
