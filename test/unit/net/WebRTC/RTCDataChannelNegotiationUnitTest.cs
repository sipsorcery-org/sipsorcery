//-----------------------------------------------------------------------------
// Filename: RTCDataChannelNegotiationUnitTest.cs
//
// Description: Tests for data channel rules from issue #1789:
// - C2: a DCEP OPEN on a stream ID with the parity this peer uses is not
//   acknowledged (RFC 8832 Section 6).
// - C9: data channel sends are limited by the remote peer's SDP
//   max-message-size, which defaults to 64 KiB when absent (RFC 8841
//   Section 6.1).
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 29 Nov 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCDataChannelNegotiationUnitTest
    {
        private const string CRLF = "\r\n";

        private readonly ILogger logger;

        public RTCDataChannelNegotiationUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Theory]
        [InlineData(0, false, true)]    // We are the DTLS server, the remote client opens even IDs.
        [InlineData(1, false, false)]
        [InlineData(2, false, true)]
        [InlineData(1, true, true)]     // We are the DTLS client, the remote server opens odd IDs.
        [InlineData(0, true, false)]
        [InlineData(65534, true, false)]
        public void IsRemoteStreamIDUsesDtlsRoleParity(ushort streamID, bool isLocalDtlsClient, bool expected)
        {
            Assert.Equal(expected, RTCPeerSctpAssociation.IsRemoteStreamID(streamID, isLocalDtlsClient));
        }

        /// <summary>
        /// A DCEP OPEN is only passed on, and so acknowledged, if its stream ID has the remote peer's parity.
        /// </summary>
        [Theory]
        [InlineData(false, (ushort)4, true)]
        [InlineData(false, (ushort)5, false)]
        [InlineData(true, (ushort)5, true)]
        [InlineData(true, (ushort)4, false)]
        public void DcepOpenWithWrongParityIsIgnored(bool isLocalDtlsClient, ushort streamID, bool expectNewChannel)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var transport = new RTCSctpTransport(5000, 5000, 0);
            typeof(RTCSctpTransport).GetProperty(nameof(RTCSctpTransport.IsDtlsClient)).SetValue(transport, isLocalDtlsClient);

            var newChannelIDs = new List<ushort>();
            transport.RTCSctpAssociation.OnNewDataChannel += (id, type, priority, reliability, label, protocol) => newChannelIDs.Add(id);

            var dcepOpen = new DataChannelOpenMessage
            {
                MessageType = (byte)DataChannelMessageTypes.OPEN,
                ChannelType = (byte)DataChannelTypes.DATA_CHANNEL_RELIABLE,
                Label = "label",
                Protocol = string.Empty
            };
            byte[] buffer = new byte[dcepOpen.GetLength()];
            dcepOpen.WriteTo(buffer, 0);

            transport.RTCSctpAssociation.OnDataFrameReceived(
                new SctpDataFrame(false, streamID, 0, (uint)DataChannelPayloadProtocols.WebRTC_DCEP, buffer));

            if (expectNewChannel)
            {
                Assert.Equal(streamID, Assert.Single(newChannelIDs));
            }
            else
            {
                Assert.Empty(newChannelIDs);
            }
        }

        /// <summary>
        /// The send limit is the smaller of the local limit and the remote max-message-size. An absent attribute
        /// means 64 KiB and a value of 0 means the remote peer has no limit.
        /// </summary>
        [Theory]
        [InlineData("a=max-message-size:1000", 1000u)]
        [InlineData(null, RTCSctpTransport.SCTP_REMOTE_DEFAULT_MAX_MESSAGE_SIZE)]
        [InlineData("a=max-message-size:0", RTCSctpTransport.SCTP_DEFAULT_MAX_MESSAGE_SIZE)]
        [InlineData("a=max-message-size:1073741823", RTCSctpTransport.SCTP_DEFAULT_MAX_MESSAGE_SIZE)]
        public void RemoteMaxMessageSizeLimitsSends(string maxMessageSizeLine, uint expectedMaxMessageSize)
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var pc = new RTCPeerConnection(null);
            try
            {
                Assert.Equal(RTCSctpTransport.SCTP_DEFAULT_MAX_MESSAGE_SIZE, pc.sctp.maxMessageSize);

                var result = pc.setRemoteDescription(new RTCSessionDescriptionInit
                {
                    type = RTCSdpType.offer,
                    sdp = GetDataChannelOffer(maxMessageSizeLine)
                });

                Assert.Equal(SetDescriptionResultEnum.OK, result);
                Assert.Equal(expectedMaxMessageSize, pc.sctp.maxMessageSize);

                var dc = new RTCDataChannel(pc.sctp);
                Assert.Throws<ApplicationException>(() => dc.send(new byte[expectedMaxMessageSize + 1]));
                Assert.Throws<ApplicationException>(() => dc.send(new string('a', (int)expectedMaxMessageSize + 1)));

                // At the limit the size check passes. The send itself is dropped as the transport is not connected.
                dc.send(new byte[expectedMaxMessageSize]);

                // The answer still advertises the local receive limit, not the remote one.
                var answer = SDP.ParseSDPDescription(pc.createAnswer().sdp);
                var dataAnn = Assert.Single(answer.Media, x => x.Media == SDPMediaTypesEnum.application);
                Assert.Equal(RTCSctpTransport.SCTP_DEFAULT_MAX_MESSAGE_SIZE, dataAnn.MaxMessageSize);
            }
            finally
            {
                pc.close();
            }
        }

        [Fact]
        public void ParserRecordsWhetherMaxMessageSizeWasPresent()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var withAttribute = SDP.ParseSDPDescription(GetDataChannelOffer("a=max-message-size:0"));
            var withoutAttribute = SDP.ParseSDPDescription(GetDataChannelOffer(null));

            Assert.True(withAttribute.Media[0].HasMaxMessageSizeAttribute);
            Assert.Equal(0, withAttribute.Media[0].MaxMessageSize);
            Assert.False(withoutAttribute.Media[0].HasMaxMessageSizeAttribute);
        }

        private static string GetDataChannelOffer(string maxMessageSizeLine)
        {
            return "v=0" + CRLF +
                "o=- 4000 0 IN IP4 0.0.0.0" + CRLF +
                "s=-" + CRLF +
                "t=0 0" + CRLF +
                "a=group:BUNDLE 0" + CRLF +
                "m=application 9 UDP/DTLS/SCTP webrtc-datachannel" + CRLF +
                "c=IN IP4 0.0.0.0" + CRLF +
                "a=ice-ufrag:abcd" + CRLF +
                "a=ice-pwd:abcdefghijklmnopqrstuvwx" + CRLF +
                "a=fingerprint:sha-256 00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF:00:11:22:33:44:55:66:77:88:99:AA:BB:CC:DD:EE:FF" + CRLF +
                "a=setup:actpass" + CRLF +
                "a=mid:0" + CRLF +
                "a=sctp-port:5000" + CRLF +
                (maxMessageSizeLine != null ? maxMessageSizeLine + CRLF : string.Empty);
        }
    }
}
