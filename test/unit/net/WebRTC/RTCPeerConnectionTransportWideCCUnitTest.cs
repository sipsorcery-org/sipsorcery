//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionTransportWideCCUnitTest.cs
//
// Description: Tests for transport-wide congestion control
// (draft-holmer-rmcat-transport-wide-cc-extensions-01, issue #381): offers have
// the transport-wide sequence number header extension in every audio and video
// m= section with one ID, answers have it when the offer did, the streams bundled
// on a transport number their packets with one counter, and the packets that
// arrive with a number are reported in TWCC feedback.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionTransportWideCCUnitTest
    {
        private const int TWCC_ID = 5;
        private const uint LOCAL_SSRC = 0x11223344;
        private const uint REMOTE_SSRC = 0x55667788;
        private static readonly IPEndPoint RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);

        public RTCPeerConnectionTransportWideCCUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        [Fact]
        public async Task OfferHasTheExtensionInEveryMediaSection()
        {
            using var pc = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();

            var offer = pc.createOffer();
            await pc.setLocalDescription(offer);

            var ids = TransportWideCCIds(offer.sdp);
            Assert.Equal(2, ids.Length);
            Assert.NotEqual(0, ids[0]);
            Assert.Equal(ids[0], ids[1]);
            Assert.NotEqual(MidIds(offer.sdp)[0], ids[0]);
        }

        /// <summary>
        /// An answer has the extension at the offer's ID, and once each side has the other's description both send
        /// it and report what they receive. A later offer keeps the ID.
        /// </summary>
        [Fact]
        public async Task AnswerHasTheExtensionWhenTheOfferDoes()
        {
            using var alice = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();

            var offer = alice.createOffer();
            await alice.setLocalDescription(offer);
            int id = TransportWideCCIds(offer.sdp)[0];

            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            await bob.setLocalDescription(answer);
            Assert.Equal(new[] { id, id }, TransportWideCCIds(answer.sdp));

            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

            foreach (var pc in new[] { alice, bob })
            {
                Assert.Equal(id, pc.AudioStreamList[0].TransportWideCCHeaderExtensionId);
                Assert.Equal(id, pc.VideoStreamList[0].TransportWideCCHeaderExtensionId);
            }

            Assert.Equal(new[] { id, id }, TransportWideCCIds(bob.createOffer().sdp));
        }

        /// <summary>
        /// Without the extension in the offer the answer doesn't have it, and neither side sends it.
        /// </summary>
        [Fact]
        public async Task NoExtensionWhenTheOfferHasNone()
        {
            using var alice = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();

            var created = alice.createOffer();
            await alice.setLocalDescription(created);
            var offer = new RTCSessionDescriptionInit
            {
                type = created.type,
                sdp = Regex.Replace(created.sdp, @"a=extmap:\d+ " + Regex.Escape(TransportWideCCExtension.RTP_HEADER_EXTENSION_URI) + @"\r\n", "")
            };

            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            await bob.setLocalDescription(answer);
            Assert.Equal(new[] { 0, 0 }, TransportWideCCIds(answer.sdp));
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

            foreach (var pc in new[] { alice, bob })
            {
                Assert.Equal(0, pc.AudioStreamList[0].TransportWideCCHeaderExtensionId);
                Assert.Equal(0, pc.VideoStreamList[0].TransportWideCCHeaderExtensionId);
            }
        }

        /// <summary>
        /// The audio and video streams bundled on one channel number their packets with one counter, the
        /// transport's, at the negotiated ID.
        /// </summary>
        [Fact]
        public void BundledStreamsNumberTheirPacketsWithOneCounter()
        {
            using var channel = new CapturingRtpChannel();
            var audio = CreateStream(new AudioStream(new RtpSessionConfig(), 0), channel, negotiated: true);
            var video = CreateStream(new VideoStream(new RtpSessionConfig(), 0), channel, negotiated: true);

            audio.SendRtpRaw(new byte[160], 0, 0, 0);
            video.SendRtpRaw(new byte[100], 0, 1, 96);
            audio.SendRtpRaw(new byte[160], 160, 0, 0);
            video.SendRtpRaw(new byte[100], 3000, 1, 96);

            var numbers = channel.Packets.Select(x => TransportWideSequenceNumber(new RTPHeader(x))).ToList();
            Assert.Equal(new int?[] { 0, 1, 2, 3 }, numbers);
        }

        /// <summary>
        /// A stream whose remote description doesn't have the extension doesn't number its packets.
        /// </summary>
        [Fact]
        public void StreamWithoutTheExtensionDoesNotNumberItsPackets()
        {
            using var channel = new CapturingRtpChannel();
            var audio = CreateStream(new AudioStream(new RtpSessionConfig(), 0), channel, negotiated: false);

            audio.SendRtpRaw(new byte[160], 0, 0, 0);

            Assert.Equal(0, new RTPHeader(Assert.Single(channel.Packets)).HeaderExtensionFlag);
        }

        /// <summary>
        /// The packets that arrive with a transport-wide sequence number are reported in TWCC feedback 100 ms after
        /// the first, in a compound packet after an empty receiver report and the CNAME, lost ones included.
        /// Nothing more is sent until more arrive.
        /// </summary>
        [Fact]
        public void ReceivedPacketsAreReportedInFeedback()
        {
            var clock = new FecTestClock();
            using var channel = new CapturingRtpChannel();
            var stream = CreateStream(new AudioStream(new RtpSessionConfig(), 0), channel, negotiated: true);
            stream.SetFecReceiveTiming(() => clock.Now, clock.CreateTimer);

            ushort rtpSequence = 100;
            foreach (ushort transportSequence in new ushort[] { 10, 11, 13 })
            {
                Receive(stream, rtpSequence++, transportSequence);
            }

            Assert.Empty(channel.Packets);
            clock.Advance(MediaStream.TransportFeedbackInterval);

            var compound = new RTCPCompoundPacket(Assert.Single(channel.Packets));
            Assert.Empty(compound.ReceiverReport.ReceptionReports);
            Assert.Equal(stream.RtcpSession.Ssrc, compound.ReceiverReport.SSRC);
            Assert.NotNull(compound.SDesReport);
            var feedback = compound.TWCCFeedback;
            Assert.NotNull(feedback);
            Assert.Equal(stream.RtcpSession.Ssrc, feedback.SenderSSRC);
            Assert.Equal(REMOTE_SSRC, feedback.MediaSSRC);
            Assert.Equal(10, feedback.BaseSequenceNumber);
            Assert.Equal(new[]
            {
                TWCCPacketStatusType.ReceivedSmallDelta,
                TWCCPacketStatusType.ReceivedSmallDelta,
                TWCCPacketStatusType.NotReceived,
                TWCCPacketStatusType.ReceivedSmallDelta,
            }, feedback.PacketStatuses.Select(x => x.Status));

            clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Single(channel.Packets);

            Receive(stream, rtpSequence++, 14);
            clock.Advance(MediaStream.TransportFeedbackInterval);
            Assert.Equal(2, channel.Packets.Count);
            Assert.Equal(14, new RTCPCompoundPacket(channel.Packets[1]).TWCCFeedback.BaseSequenceNumber);
        }

        /// <summary>
        /// Packets with the extension aren't reported unless it was negotiated.
        /// </summary>
        [Fact]
        public void NothingIsReportedWithoutTheExtension()
        {
            var clock = new FecTestClock();
            using var channel = new CapturingRtpChannel();
            var stream = CreateStream(new AudioStream(new RtpSessionConfig(), 0), channel, negotiated: false);
            stream.SetFecReceiveTiming(() => clock.Now, clock.CreateTimer);

            Receive(stream, 100, 10);
            clock.Advance(TimeSpan.FromSeconds(1));

            Assert.Empty(channel.Packets);
        }

        /// <summary>
        /// The transport-wide sequence number extension IDs in an SDP's audio and video m= sections, 0 where it's
        /// missing.
        /// </summary>
        private static int[] TransportWideCCIds(string sdp) =>
            SDP.ParseSDPDescription(sdp).Media
                .Where(x => x.Media == SDPMediaTypesEnum.audio || x.Media == SDPMediaTypesEnum.video)
                .Select(x => x.HeaderExtensions.Values.OfType<TransportWideCCExtension>().SingleOrDefault()?.Id ?? 0)
                .ToArray();

        private static int[] MidIds(string sdp) =>
            SDP.ParseSDPDescription(sdp).Media
                .Where(x => x.Media == SDPMediaTypesEnum.audio || x.Media == SDPMediaTypesEnum.video)
                .Select(x => x.HeaderExtensions.Values.OfType<SdesMidExtension>().SingleOrDefault()?.Id ?? 0)
                .ToArray();

        private static int? TransportWideSequenceNumber(RTPHeader header)
        {
            var element = header.GetHeaderExtensions().SingleOrDefault(x => x.Id == TWCC_ID);
            return element == null ? null : BinaryPrimitives.ReadUInt16BigEndian(element.Data);
        }

        /// <summary>
        /// A stream sending PCMU or VP8 to a channel that captures the packets, whose remote description has the
        /// transport-wide sequence number extension at <see cref="TWCC_ID"/> if it's negotiated.
        /// </summary>
        private static T CreateStream<T>(T stream, CapturingRtpChannel channel, bool negotiated) where T : MediaStream
        {
            var kind = stream is VideoStream ? SDPMediaTypesEnum.video : SDPMediaTypesEnum.audio;
            var formats = new List<SDPAudioVideoMediaFormat>
            {
                kind == SDPMediaTypesEnum.video
                    ? new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000)
                    : new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU)
            };

            var remoteExtensions = new Dictionary<int, RTPHeaderExtension>();
            if (negotiated)
            {
                remoteExtensions.Add(TWCC_ID, new TransportWideCCExtension(TWCC_ID));
            }

            stream.LocalTrack = new MediaStreamTrack(kind, false, formats, MediaStreamStatusEnum.SendRecv);
            stream.LocalTrack.Ssrc = LOCAL_SSRC;
            stream.RemoteTrack = new MediaStreamTrack(kind, true, formats, MediaStreamStatusEnum.SendRecv, null, remoteExtensions);
            stream.DestinationEndPoint = RemoteEndPoint;
            stream.ControlDestinationEndPoint = RemoteEndPoint;
            stream.RtcpSession = new RTCPSession(kind, LOCAL_SSRC);
            stream.AddRtpChannel(channel);
            stream.UpdateTransportWideCCHeaderExtension();

            return stream;
        }

        /// <summary>
        /// Hands the stream a PCMU packet from the remote party with a transport-wide sequence number.
        /// </summary>
        private static void Receive(MediaStream stream, ushort sequenceNumber, ushort transportSequenceNumber)
        {
            var packet = new RTPPacket(160);
            packet.Header.SyncSource = REMOTE_SSRC;
            packet.Header.SequenceNumber = sequenceNumber;
            packet.Header.Timestamp = sequenceNumber * 160u;
            packet.Header.PayloadType = 0;
            packet.Header.HeaderExtensionFlag = 1;
            packet.Header.ExtensionProfile = RTPHeader.ONE_BYTE_EXTENSION_PROFILE;
            packet.Header.ExtensionLength = 1;
            packet.Header.ExtensionPayload = new byte[] { (TWCC_ID << 4) | 1, (byte)(transportSequenceNumber >> 8), (byte)transportSequenceNumber, 0 };

            var bytes = packet.GetBytes();
            stream.OnReceiveRTPPacket(new RTPHeader(bytes), 0, RemoteEndPoint, bytes);
        }
    }
}
