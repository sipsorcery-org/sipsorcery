//-----------------------------------------------------------------------------
// Filename: TurnChannelDataUnitTest.cs
//
// Description: Unit tests for TURN ChannelData framing (RFC 8656 Section 12.4).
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
using System.Linq;
using CommunityToolkit.HighPerformance.Buffers;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class TurnChannelDataUnitTest
    {
        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public TurnChannelDataUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        private static byte[] Data(int length) => Enumerable.Range(0, length).Select(x => (byte)(x + 1)).ToArray();

        /// <summary>
        /// ChannelData built over TCP or TLS is padded to a multiple of four bytes with zeros, and reads back
        /// as the same channel and data, without the padding, for every remainder of the data's length.
        /// </summary>
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        [InlineData(4)]
        [InlineData(12)]
        [InlineData(173)]
        [InlineData(1200)]
        public void PaddedChannelData_RoundTrips(int length)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var data = Data(length);
            var message = TurnChannelData.Build(0x4001, data, true);

            Assert.Equal(0, message.Length % 4);
            Assert.Equal(TurnChannelData.HEADER_LENGTH + length + TurnChannelData.GetPadding(length), message.Length);
            Assert.Equal(new byte[] { 0x40, 0x01, (byte)(length >> 8), (byte)length }, message.Take(4));
            Assert.All(message.Skip(TurnChannelData.HEADER_LENGTH + length), x => Assert.Equal(0, x));

            Assert.True(TurnChannelData.TryParse(message, out var channelNumber, out var parsed));
            Assert.Equal(0x4001, channelNumber);
            Assert.Equal(data, parsed);
        }

        /// <summary>
        /// ChannelData built into a buffer writer whose memory holds earlier data has its padding zeroed, rather than
        /// sending what the memory held, and is the same as ChannelData built into a new array.
        /// </summary>
        [Fact]
        public void PaddedChannelDataInBufferWriter_ZeroesPadding()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var data = Data(5);
            var memory = Enumerable.Repeat((byte)0xAA, 16).ToArray();
            var writer = new MemoryBufferWriter<byte>(memory);

            var length = TurnChannelData.Build(writer, 0x4001, data, true);

            Assert.Equal(12, length);
            Assert.Equal(new byte[] { 0x40, 0x01, 0x00, 0x05, 0x01, 0x02, 0x03, 0x04, 0x05, 0x00, 0x00, 0x00 }, writer.WrittenSpan.ToArray());
            Assert.Equal(TurnChannelData.Build(0x4001, data, true), writer.WrittenSpan.ToArray());
        }

        /// <summary>
        /// Over UDP the padding is left out, which saves up to three bytes a packet, and the message reads
        /// back the same.
        /// </summary>
        [Theory]
        [InlineData(1)]
        [InlineData(13)]
        [InlineData(1200)]
        public void UnpaddedChannelData_RoundTrips(int length)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var data = Data(length);
            var message = TurnChannelData.Build(TurnChannelData.MAX_CHANNEL_NUMBER, data, false);

            Assert.Equal(TurnChannelData.HEADER_LENGTH + length, message.Length);
            Assert.True(TurnChannelData.TryParse(message, out var channelNumber, out var parsed));
            Assert.Equal(TurnChannelData.MAX_CHANNEL_NUMBER, channelNumber);
            Assert.Equal(data, parsed);
        }

        /// <summary>
        /// ChannelData can be told apart from STUN, DTLS and RTP on the same socket by its first byte
        /// (RFC 7983), and a message shorter than its length field, or that isn't ChannelData, doesn't parse.
        /// </summary>
        [Fact]
        public void ChannelData_IsToldApartAndValidated()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            Assert.True(TurnChannelData.IsChannelData(0x40));
            Assert.True(TurnChannelData.IsChannelData(0x4F));
            Assert.False(TurnChannelData.IsChannelData(0x00));   // STUN
            Assert.False(TurnChannelData.IsChannelData(22));     // DTLS handshake
            Assert.False(TurnChannelData.IsChannelData(0x80));   // RTP and RTCP

            var message = TurnChannelData.Build(0x4000, Data(20), false);

            Assert.False(TurnChannelData.TryParse(message.Take(message.Length - 1).ToArray(), out _, out _));
            Assert.False(TurnChannelData.TryParse(new byte[] { 0x40, 0x00, 0x00 }, out _, out _));
            Assert.False(TurnChannelData.TryParse(new STUNMessage(STUNMessageTypesEnum.BindingRequest).ToByteBuffer(null, false), out _, out _));
            Assert.False(TurnChannelData.TryParse(null, out _, out _));
        }

        /// <summary>
        /// ChannelData with nothing in it is valid, if of no use.
        /// </summary>
        [Fact]
        public void EmptyChannelData_Parses()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            Assert.True(TurnChannelData.TryParse(new byte[] { 0x40, 0x02, 0x00, 0x00 }, out var channelNumber, out var data));
            Assert.Equal(0x4002, channelNumber);
            Assert.Empty(data);
        }

        /// <summary>
        /// ChannelData can't carry more than its 16 bit length field says.
        /// </summary>
        [Fact]
        public void OversizedData_IsRefused()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            Assert.Throws<ArgumentException>(() => TurnChannelData.Build(0x4000, new byte[ushort.MaxValue + 1], true));
        }
    }
}
