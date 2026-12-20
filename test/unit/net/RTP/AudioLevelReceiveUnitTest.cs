//-----------------------------------------------------------------------------
// Filename: AudioLevelReceiveUnitTest.cs
//
// Description: Tests that a received RTP packet's audio level header extension
// (RFC 6464) is read from that packet and raised, and only for a packet that
// passed SRTP authentication.
//
// Author(s):
// Aaron Clauson
//
// History:
// 20 Dec 2026	Aaron Clauson	Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Net;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class AudioLevelReceiveUnitTest
    {
        private const int AUDIO_LEVEL_ID = 1;
        private const uint REMOTE_SSRC = 1234;

        private readonly Microsoft.Extensions.Logging.ILogger logger;

        public AudioLevelReceiveUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// Each packet's level and V flag are raised as that packet carries them, each in its own object.
        /// </summary>
        [Fact]
        public void ReceivedPacketRaisesItsOwnLevel()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var remote = new IPEndPoint(IPAddress.Loopback, 12000);
            var stream = CreateReceiver(remote);
            var levels = CollectLevels(stream);

            Receive(stream, remote, AudioLevelPacket(1, new byte[] { 0x10, 0x80 | 42, 0, 0 }));
            Receive(stream, remote, AudioLevelPacket(2, new byte[] { 0x10, 127, 0, 0 }));

            Assert.Equal(2, levels.Count);
            Assert.True(levels[0].Voice);
            Assert.Equal(42, levels[0].Level);
            Assert.False(levels[1].Voice);
            Assert.Equal(127, levels[1].Level);
        }

        /// <summary>
        /// A level set on a sending stream arrives as that level at a stream receiving its packets.
        /// </summary>
        [Fact]
        public void SentLevelArrivesAtTheReceiver()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var remote = new IPEndPoint(IPAddress.Loopback, 12000);

            var sender = new AudioStream(new RtpSessionConfig(), 0);
            sender.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) },
                MediaStreamStatusEnum.SendOnly, null,
                new Dictionary<int, RTPHeaderExtension> { { AUDIO_LEVEL_ID, new AudioLevelExtension(AUDIO_LEVEL_ID) } });
            sender.LocalTrack.Ssrc = REMOTE_SSRC;
            sender.DestinationEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);
            var channel = new CapturingRtpChannel();
            sender.AddRtpChannel(channel);

            var receiver = CreateReceiver(remote);
            var levels = CollectLevels(receiver);

            try
            {
                sender.SetRtpHeaderExtensionValue(AudioLevelExtension.RTP_HEADER_EXTENSION_URI,
                    new AudioLevelExtension.AudioLevel { Voice = true, Level = 30 });
                sender.SendAudio(160, new byte[160]);
                sender.SetRtpHeaderExtensionValue(AudioLevelExtension.RTP_HEADER_EXTENSION_URI,
                    new AudioLevelExtension.AudioLevel { Voice = false, Level = 96 });
                sender.SendAudio(160, new byte[160]);
            }
            finally
            {
                channel.Close("test complete");
            }

            Assert.Equal(2, channel.Packets.Count);
            foreach (var packet in channel.Packets)
            {
                Receive(receiver, remote, packet);
            }

            Assert.Equal(2, levels.Count);
            Assert.True(levels[0].Voice);
            Assert.Equal(30, levels[0].Level);
            Assert.False(levels[1].Voice);
            Assert.Equal(96, levels[1].Level);
        }

        /// <summary>
        /// A packet that fails SRTP authentication raises no level, so a forged packet can't show someone talking.
        /// </summary>
        [Fact]
        public void PacketFailingAuthenticationRaisesNoLevel()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var remote = new IPEndPoint(IPAddress.Loopback, 12000);
            var stream = CreateReceiver(remote, secure: true);
            int result = -3;
            stream.SetSecurityContext(Pass, (byte[] b, int l, out int o) => { o = result == 0 ? l : 0; return result; }, Pass, Pass);
            var levels = CollectLevels(stream);

            Receive(stream, remote, AudioLevelPacket(1, new byte[] { 0x10, 0x80 | 5, 0, 0 }));
            Assert.Empty(levels);

            result = 0;
            Receive(stream, remote, AudioLevelPacket(2, new byte[] { 0x10, 0x80 | 6, 0, 0 }));

            Assert.Single(levels);
            Assert.Equal(6, levels[0].Level);
            Assert.Equal(1, stream.SrtpErrors.Authentication);
        }

        /// <summary>
        /// An audio level element that isn't one byte raises nothing, and the packet's media is still delivered.
        /// </summary>
        [Fact]
        public void ElementOfTheWrongLengthRaisesNothing()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());

            var remote = new IPEndPoint(IPAddress.Loopback, 12000);
            var stream = CreateReceiver(remote);
            var levels = CollectLevels(stream);
            int delivered = 0;
            stream.OnRtpPacketReceivedByIndex += (i, ep, m, p) => delivered++;

            // ID 1 with a length field of 1, so two bytes of data (RFC 8285 section 4.2).
            Receive(stream, remote, AudioLevelPacket(1, new byte[] { 0x11, 40, 40, 0 }));

            Assert.Empty(levels);
            Assert.Equal(1, delivered);
        }

        private static AudioStream CreateReceiver(IPEndPoint remote, bool secure = false)
        {
            var formats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) };

            var stream = new AudioStream(new RtpSessionConfig
            {
                RtpSecureMediaOption = secure ? RtpSecureMediaOptionEnum.DtlsSrtp : RtpSecureMediaOptionEnum.None
            }, 0);
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, formats);
            stream.RemoteTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, true, formats, MediaStreamStatusEnum.SendRecv, null,
                new Dictionary<int, RTPHeaderExtension> { { AUDIO_LEVEL_ID, new AudioLevelExtension(AUDIO_LEVEL_ID) } });
            stream.DestinationEndPoint = remote;
            stream.ControlDestinationEndPoint = new IPEndPoint(remote.Address, remote.Port + 1);
            return stream;
        }

        private static List<AudioLevelExtension.AudioLevel> CollectLevels(MediaStream stream)
        {
            var levels = new List<AudioLevelExtension.AudioLevel>();
            stream.OnRtpHeaderReceivedByIndex += (index, ep, media, uri, value) =>
            {
                Assert.Equal(AudioLevelExtension.RTP_HEADER_EXTENSION_URI, uri);
                levels.Add(Assert.IsType<AudioLevelExtension.AudioLevel>(value));
            };
            return levels;
        }

        /// <summary>
        /// A PCMU packet with a one-byte header extension block (RFC 8285 section 4.2) holding the given elements.
        /// </summary>
        private static byte[] AudioLevelPacket(ushort seq, byte[] extensionElements)
        {
            var packet = new RTPPacket(160);
            packet.Header.PayloadType = (int)SDPWellKnownMediaFormatsEnum.PCMU;
            packet.Header.SequenceNumber = seq;
            packet.Header.SyncSource = REMOTE_SSRC;
            packet.Header.Timestamp = (uint)(seq * 160);
            packet.Header.HeaderExtensionFlag = 1;
            packet.Header.ExtensionProfile = RTPHeader.ONE_BYTE_EXTENSION_PROFILE;
            packet.Header.ExtensionLength = (ushort)(extensionElements.Length / 4);
            packet.Header.ExtensionPayload = extensionElements;
            return packet.GetBytes();
        }

        private static void Receive(MediaStream stream, IPEndPoint from, byte[] buffer)
        {
            stream.OnReceiveRTPPacket(new RTPHeader(buffer), 0, from, buffer);
        }

        private static int Pass(byte[] payload, int length, out int outLength)
        {
            outLength = length;
            return 0;
        }
    }
}
