//-----------------------------------------------------------------------------
// Filename: RtpStreamCountersUnitTest.cs
//
// Description: Unit tests for the counts of the RTP packets a media stream has
// sent and received, by payload type and header extension ID.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RtpStreamCountersUnitTest
    {
        private const int PCMU = 0;
        private const int COMFORT_NOISE = 13;
        private const int VP8 = 96;
        private const int TELEPHONE_EVENT = 101;
        private const int RED = 122;
        private const int ULPFEC = 127;
        private const int AUDIO_LEVEL_ID = 5;
        private const int PAYLOAD_LENGTH = 160;
        private const int HEADER_LENGTH = 12;
        private const int SRTP_TAG_LENGTH = 10;
        private const int AUTHENTICATION_FAILED = -3;
        private const uint REMOTE_SSRC = 1234;

        private static readonly IPEndPoint Remote = new IPEndPoint(IPAddress.Loopback, 12000);

        /// <summary>Keeps what's sent rather than putting it on a socket.</summary>
        private sealed class CapturingChannel : RTPChannel
        {
            public readonly List<byte[]> Sent = new List<byte[]>();

            public CapturingChannel() : base(false, IPAddress.Loopback, 0)
            { }

            public override SocketError Send(RTPChannelSocketsEnum sendOn, IPEndPoint dstEndPoint, byte[] buffer)
            {
                Sent.Add(buffer);
                return SocketError.Success;
            }
        }

        private static AudioStream CreateAudioStream(RTPChannel channel = null, bool secure = false, Dictionary<int, RTPHeaderExtension> extensions = null)
        {
            var stream = new AudioStream(new RtpSessionConfig
            {
                RtpSecureMediaOption = secure ? RtpSecureMediaOptionEnum.DtlsSrtp : RtpSecureMediaOptionEnum.None
            }, 0);
            var formats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) };
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, formats, headerExtensions: extensions);
            stream.RemoteTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, true, formats);
            stream.NegotiatedRtpEventPayloadID = TELEPHONE_EVENT;
            stream.DestinationEndPoint = Remote;
            if (channel != null)
            {
                stream.AddRtpChannel(channel);
            }
            return stream;
        }

        /// <param name="extensions">The header extension block, a multiple of 4 bytes, or null for none.</param>
        private static byte[] Packet(int payloadType, ushort sequenceNumber, uint ssrc = REMOTE_SSRC, int extensionProfile = 0, byte[] extensions = null)
        {
            var packet = new RTPPacket(PAYLOAD_LENGTH);
            packet.Header.PayloadType = payloadType;
            packet.Header.SequenceNumber = sequenceNumber;
            packet.Header.Timestamp = (uint)(sequenceNumber * PAYLOAD_LENGTH);
            packet.Header.SyncSource = ssrc;
            if (extensions != null)
            {
                packet.Header.HeaderExtensionFlag = 1;
                packet.Header.ExtensionProfile = (ushort)extensionProfile;
                packet.Header.ExtensionLength = (ushort)(extensions.Length / 4);
                packet.Header.ExtensionPayload = extensions;
            }
            return packet.GetBytes();
        }

        private static void Receive(MediaStream stream, byte[] packet) =>
            stream.OnReceiveRTPPacket(new RTPHeader(packet), 0, Remote, packet);

        private static int Pass(byte[] packet, int length, out int outLength)
        {
            outLength = length;
            return 0;
        }

        private static Dictionary<int, long> Counts(params (int Key, long Count)[] counts) => counts.ToDictionary(c => c.Key, c => c.Count);

        /// <summary>
        /// Nothing is counted until the counters are asked for, and a copy stays as it was when it was taken.
        /// </summary>
        [Fact]
        public void CountsFromTheFirstCallAndACopyDoesNotChange()
        {
            var stream = CreateAudioStream();
            Receive(stream, Packet(PCMU, 1));

            var before = DateTime.UtcNow;
            var first = stream.GetCounters();
            Receive(stream, Packet(PCMU, 2));
            var second = stream.GetCounters();

            Assert.Equal(0, first.PacketsIn);
            Assert.Equal(0, first.BytesIn);
            Assert.Empty(first.PacketsInByPayloadType);
            Assert.Empty(first.SsrcsIn);
            Assert.Null(first.LastIn);
            Assert.InRange(first.Since, before, DateTime.UtcNow);

            Assert.Equal(1, second.PacketsIn);
            Assert.Equal(HEADER_LENGTH + PAYLOAD_LENGTH, second.BytesIn);
            Assert.Equal(first.Since, second.Since);
            var lastIn = Assert.NotNull(second.LastIn);
            Assert.Equal(DateTimeKind.Utc, lastIn.Kind);
            Assert.InRange(lastIn, second.Since, DateTime.UtcNow);
            Assert.Equal(0, second.PacketsOut);
            Assert.Null(second.LastOut);
        }

        /// <summary>
        /// A packet with a payload type that was never agreed is received, then dropped, and says which it was. RTP
        /// events are counted with the rest.
        /// </summary>
        [Fact]
        public void ReceivedPacketsAreCountedByPayloadType()
        {
            var stream = CreateAudioStream();
            stream.GetCounters();

            Receive(stream, Packet(PCMU, 1));
            Receive(stream, Packet(PCMU, 2));
            Receive(stream, Packet(TELEPHONE_EVENT, 3));
            Receive(stream, Packet(COMFORT_NOISE, 4));
            Receive(stream, Packet(COMFORT_NOISE, 5));
            Receive(stream, Packet(COMFORT_NOISE, 6));

            var counters = stream.GetCounters();
            Assert.Equal(Counts((PCMU, 2), (TELEPHONE_EVENT, 1), (COMFORT_NOISE, 3)), counters.PacketsInByPayloadType);
            Assert.Equal(6, counters.PacketsIn);
            Assert.Equal(6 * (HEADER_LENGTH + PAYLOAD_LENGTH), counters.BytesIn);
            Assert.Equal(3, counters.UnknownPayloadTypeIn);
            Assert.Equal(new[] { REMOTE_SSRC }, counters.SsrcsIn);
        }

        /// <summary>
        /// Header extension IDs are counted whether or not they were agreed, in both of RFC 8285's forms.
        /// </summary>
        [Fact]
        public void ReceivedHeaderExtensionsAreCountedById()
        {
            var stream = CreateAudioStream();
            stream.GetCounters();

            // One-byte form: ID 1 with one byte, a padding byte, and ID 14 with two bytes, padded to 8.
            byte[] oneByte = { 0x10, 0xAA, 0x00, 0xE1, 0xBB, 0xCC, 0x00, 0x00 };
            Receive(stream, Packet(PCMU, 1, extensionProfile: RTPHeader.ONE_BYTE_EXTENSION_PROFILE, extensions: oneByte));

            // Two-byte form: ID 1 with nothing in it, and ID 255 with one byte, padded to 8.
            byte[] twoByte = { 0x01, 0x00, 0xFF, 0x01, 0xDD, 0x00, 0x00, 0x00 };
            Receive(stream, Packet(PCMU, 2, extensionProfile: RTPHeader.TWO_BYTE_EXTENSION_PROFILE, extensions: twoByte));

            // Not RFC 8285's: an extension of some other kind has no IDs.
            Receive(stream, Packet(PCMU, 3, extensionProfile: 0x1234, extensions: oneByte));

            var counters = stream.GetCounters();
            Assert.Equal(Counts((1, 2), (14, 1), (255, 1)), counters.ExtensionIdsIn);
            Assert.Equal(3, counters.PacketsIn);
            Assert.Empty(counters.ExtensionIdsOut);
        }

        /// <summary>
        /// Packets that can't be decrypted are counted apart, by whether there were keys, and nothing they claim is.
        /// </summary>
        [Fact]
        public void PacketsThatCannotBeDecryptedAreCountedApart()
        {
            var stream = CreateAudioStream(secure: true);
            stream.GetCounters();

            Receive(stream, Packet(PCMU, 1));

            int result = AUTHENTICATION_FAILED;
            stream.SetSecurityContext(Pass, (byte[] b, int l, out int o) =>
            {
                o = l - SRTP_TAG_LENGTH;
                return result;
            }, Pass, Pass);

            Receive(stream, Packet(COMFORT_NOISE, 2, ssrc: 99));
            Receive(stream, Packet(TELEPHONE_EVENT, 3, ssrc: 99));
            result = 0;
            Receive(stream, Packet(PCMU, 4));

            var counters = stream.GetCounters();
            Assert.Equal(1, counters.UndecryptedWithoutKeys);
            Assert.Equal(2, counters.UndecryptedWithKeys);
            Assert.Equal(stream.SrtpErrors.Total, counters.UndecryptedWithKeys);
            Assert.Equal(Counts((PCMU, 1)), counters.PacketsInByPayloadType);
            Assert.Equal(new[] { REMOTE_SSRC }, counters.SsrcsIn);
            Assert.Equal(0, counters.UnknownPayloadTypeIn);

            // The size is the packet's as it arrived, tag included.
            Assert.Equal(HEADER_LENGTH + PAYLOAD_LENGTH, counters.BytesIn);
        }

        /// <summary>
        /// An RTP event held until there are keys is counted once, when it's decrypted.
        /// </summary>
        [Fact]
        public void APacketHeldForTheKeysIsCountedOnce()
        {
            var stream = CreateAudioStream(secure: true);
            stream.GetCounters();

            Receive(stream, Packet(TELEPHONE_EVENT, 1));
            var held = stream.GetCounters();
            stream.SetSecurityContext(Pass, Pass, Pass, Pass);
            var delivered = stream.GetCounters();

            Assert.Equal(0, held.PacketsIn);
            Assert.Equal(0, held.UndecryptedWithoutKeys);
            Assert.Equal(Counts((TELEPHONE_EVENT, 1)), delivered.PacketsInByPayloadType);
            Assert.Equal(0, delivered.UndecryptedWithoutKeys);
        }

        /// <summary>
        /// Each SSRC is listed once however often the packets alternate, 0 is as good as any other, and the oldest
        /// goes when there are too many.
        /// </summary>
        [Fact]
        public void SsrcsReceivedAreListedInTheOrderTheyArrived()
        {
            var stream = CreateAudioStream();
            stream.GetCounters();

            foreach (uint ssrc in new uint[] { 0, 7, 0, 7, uint.MaxValue })
            {
                Receive(stream, Packet(PCMU, 1, ssrc));
            }
            Assert.Equal(new uint[] { 0, 7, uint.MaxValue }, stream.GetCounters().SsrcsIn);

            var more = Enumerable.Range(100, RtpPacketCounter.MAX_SSRCS - 2).Select(ssrc => (uint)ssrc).ToArray();
            foreach (uint ssrc in more)
            {
                Receive(stream, Packet(PCMU, 1, ssrc));
            }
            Assert.Equal(new uint[] { 7, uint.MaxValue }.Concat(more), stream.GetCounters().SsrcsIn);
        }

        /// <summary>
        /// Packets sent are counted as they go on the wire: with their header extensions and the SRTP tag.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void SentPacketsAreCountedAsTheyAreOnTheWire(bool secure)
        {
            using var channel = new CapturingChannel();
            var extensions = new Dictionary<int, RTPHeaderExtension> { [AUDIO_LEVEL_ID] = new AudioLevelExtension(AUDIO_LEVEL_ID) };
            var stream = CreateAudioStream(channel, secure, extensions);
            if (secure)
            {
                stream.SetSecurityContext((byte[] b, int l, out int o) => { o = l + SRTP_TAG_LENGTH; return 0; }, Pass, Pass, Pass);
            }

            stream.SendAudio(PAYLOAD_LENGTH, new byte[PAYLOAD_LENGTH]);
            Assert.Single(channel.Sent);
            channel.Sent.Clear();

            stream.GetCounters();
            for (int i = 0; i < 3; i++)
            {
                stream.SendAudio(PAYLOAD_LENGTH, new byte[PAYLOAD_LENGTH]);
            }

            var counters = stream.GetCounters();
            Assert.Equal(3, channel.Sent.Count);
            Assert.Equal(3, counters.PacketsOut);
            Assert.Equal(channel.Sent.Sum(packet => packet.Length), counters.BytesOut);
            Assert.Equal(3 * (HEADER_LENGTH + 8 + PAYLOAD_LENGTH + (secure ? SRTP_TAG_LENGTH : 0)), counters.BytesOut);
            Assert.Equal(Counts((PCMU, 3)), counters.PacketsOutByPayloadType);
            Assert.Equal(Counts((AUDIO_LEVEL_ID, 3)), counters.ExtensionIdsOut);
            var lastOut = Assert.NotNull(counters.LastOut);
            Assert.InRange(lastOut, counters.Since, DateTime.UtcNow);
            Assert.Equal(0, counters.PacketsIn);
        }

        /// <summary>
        /// A packet that couldn't be protected never went out, so it isn't counted.
        /// </summary>
        [Fact]
        public void APacketThatCannotBeProtectedIsNotCounted()
        {
            using var channel = new CapturingChannel();
            var stream = CreateAudioStream(channel, secure: true);
            stream.SetSecurityContext((byte[] b, int l, out int o) => { o = 0; return -1; }, Pass, Pass, Pass);
            stream.GetCounters();

            stream.SendAudio(PAYLOAD_LENGTH, new byte[PAYLOAD_LENGTH]);

            Assert.Empty(channel.Sent);
            Assert.Equal(0, stream.GetCounters().PacketsOut);
        }

        /// <summary>
        /// With forward error correction the packets carry RED's payload type, not the video's, and the repair packets
        /// are counted too, at both ends.
        /// </summary>
        [Fact]
        public void ForwardErrorCorrectionIsCountedByItsOwnPayloadTypes()
        {
            using var channel = new CapturingChannel();
            var formats = new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, VP8, "VP8/90000"),
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, RED, "red/90000"),
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, ULPFEC, "ulpfec/90000")
            };

            VideoStream Create()
            {
                var stream = new VideoStream(new RtpSessionConfig(), 0)
                {
                    LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, false, formats),
                    RemoteTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, true, formats),
                    DestinationEndPoint = Remote
                };
                stream.EnableUlpfec(RED, ULPFEC, VP8);
                stream.GetCounters();
                return stream;
            }

            var sender = Create();
            sender.AddRtpChannel(channel);
            sender.SendVp8Frame(3000, VP8, new byte[8000]);

            var receiver = Create();
            foreach (var packet in channel.Sent)
            {
                Receive(receiver, packet);
            }

            var sent = sender.GetCounters();
            Assert.True(channel.Sent.Count > 1);
            Assert.Equal(channel.Sent.Count, sent.PacketsOut);
            Assert.DoesNotContain(VP8, sent.PacketsOutByPayloadType.Keys);
            Assert.True(sent.PacketsOutByPayloadType[RED] > 0);

            var received = receiver.GetCounters();
            Assert.Equal(sent.PacketsOutByPayloadType, received.PacketsInByPayloadType);
            Assert.Equal(sent.BytesOut, received.BytesIn);
            Assert.Equal(0, received.UnknownPayloadTypeIn);
        }

        /// <summary>
        /// Between two sessions with real SRTP, what one counts as sent the other counts as received.
        /// </summary>
        [Fact]
        public async Task WhatOneSessionSendsTheOtherReceives()
        {
            const int packets = 20;

            RTPSession Create()
            {
                var session = new RTPSession(new RtpSessionConfig
                {
                    BindAddress = IPAddress.Loopback,
                    RtpSecureMediaOption = RtpSecureMediaOptionEnum.SdpCryptoNegotiation
                });
                session.addTrack(new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                    new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) },
                    headerExtensions: new Dictionary<int, RTPHeaderExtension> { [AUDIO_LEVEL_ID] = new AudioLevelExtension(AUDIO_LEVEL_ID) }));
                session.AudioStream.GetCounters();
                return session;
            }

            using var caller = Create();
            using var callee = Create();
            var offer = caller.CreateAndSetOffer(IPAddress.Loopback);
            Assert.Equal(SetDescriptionResultEnum.OK, callee.SetRemoteDescription(SdpType.offer, offer));
            var answer = callee.CreateAndSetAnswer(IPAddress.Loopback);
            Assert.Equal(SetDescriptionResultEnum.OK, caller.SetRemoteDescription(SdpType.answer, answer));
            await caller.Start();
            await callee.Start();

            for (int i = 0; i < packets; i++)
            {
                caller.SendAudio(PAYLOAD_LENGTH, new byte[PAYLOAD_LENGTH]);
            }

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (callee.AudioStream.GetCounters().PacketsIn < packets && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }

            var sent = caller.AudioStream.GetCounters();
            var received = callee.AudioStream.GetCounters();
            Assert.Equal(packets, sent.PacketsOut);
            Assert.Equal(sent.PacketsOut, received.PacketsIn);
            Assert.Equal(sent.BytesOut, received.BytesIn);
            Assert.True(sent.BytesOut > packets * (HEADER_LENGTH + PAYLOAD_LENGTH));
            Assert.Equal(sent.PacketsOutByPayloadType, received.PacketsInByPayloadType);
            Assert.Equal(sent.ExtensionIdsOut, received.ExtensionIdsIn);
            Assert.Equal(new[] { caller.AudioStream.LocalTrack.Ssrc }, received.SsrcsIn);
            Assert.Equal(0, received.UndecryptedWithKeys);
        }

        /// <summary>
        /// Packets are counted from more than one thread, such as media from one and packets sent again from another,
        /// without losing any.
        /// </summary>
        [Fact]
        public void CountsFromSeveralThreadsAreAllKept()
        {
            const int threads = 4;
            const int packetsEach = 20000;
            var counter = new RtpPacketCounter();
            byte[] packet = Packet(PCMU, 1, extensionProfile: RTPHeader.ONE_BYTE_EXTENSION_PROFILE, extensions: new byte[] { 0x10, 0xAA, 0, 0 });
            var header = new RTPHeader(packet);

            Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, _ =>
            {
                for (int i = 0; i < packetsEach; i++)
                {
                    counter.RecordSent(packet);
                    counter.RecordReceived(header, packet.Length);
                }
            });

            var counters = counter.Copy();
            const long expected = threads * packetsEach;
            Assert.Equal(expected, counters.PacketsOut);
            Assert.Equal(expected, counters.PacketsIn);
            Assert.Equal(expected * packet.Length, counters.BytesOut);
            Assert.Equal(Counts((1, expected)), counters.ExtensionIdsOut);
            Assert.Equal(Counts((1, expected)), counters.ExtensionIdsIn);
        }

#if NETCOREAPP
        /// <summary>
        /// The counts are added to for every packet, so counting one mustn't allocate.
        /// </summary>
        [Fact]
        public void CountingAPacketAllocatesNothing()
        {
            var counter = new RtpPacketCounter();
            byte[] packet = Packet(PCMU, 1, extensionProfile: RTPHeader.ONE_BYTE_EXTENSION_PROFILE, extensions: new byte[] { 0x10, 0xAA, 0, 0 });
            var header = new RTPHeader(packet);
            counter.RecordSent(packet);
            counter.RecordReceived(header, packet.Length);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                counter.RecordSent(packet);
                counter.RecordReceived(header, packet.Length);
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        /// <summary>
        /// The counters are values only, so they serialise as they are, with a line for each payload type in use.
        /// </summary>
        [Fact]
        public void TheCountersSerialiseToJson()
        {
            var stream = CreateAudioStream();
            stream.GetCounters();
            Receive(stream, Packet(PCMU, 1));

            string json = System.Text.Json.JsonSerializer.Serialize(stream.GetCounters());

            Assert.Contains("\"PacketsInByPayloadType\":{\"0\":1}", json);
            Assert.Contains("\"SsrcsIn\":[1234]", json);
        }
#endif
    }
}
