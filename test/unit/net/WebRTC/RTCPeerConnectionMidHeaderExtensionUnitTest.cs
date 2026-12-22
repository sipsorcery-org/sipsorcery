//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionMidHeaderExtensionUnitTest.cs
//
// Description: Tests for the MID RTP header extension (RFC 9143 Section 15.2,
// issue #1789 C24). Offers have it in every audio and video m= section with one
// ID, answers have it when the offer did, it's sent until an RTCP reception
// report covers the local SSRC, and received packets whose SSRC isn't known yet
// are matched to their m= section by it.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 09 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionMidHeaderExtensionUnitTest
    {
        private const uint LOCAL_SSRC = 0x11223344;
        private static readonly IPEndPoint RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5004);

        private readonly ILogger logger;

        public RTCPeerConnectionMidHeaderExtensionUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// The MID extmap is parsed into an <see cref="SdesMidExtension"/> for audio and video.
        /// </summary>
        [Theory]
        [InlineData(SDPMediaTypesEnum.audio)]
        [InlineData(SDPMediaTypesEnum.video)]
        public void MidExtensionIsRecognised(SDPMediaTypesEnum media)
        {
            var extension = RTPHeaderExtension.GetRTPHeaderExtension(4, SdesMidExtension.RTP_HEADER_EXTENSION_URI, media);

            Assert.IsType<SdesMidExtension>(extension);
            Assert.Equal(4, extension.Id);
        }

        /// <summary>
        /// The one-byte element is the ID and length, then the MID. One that doesn't fit the
        /// one-byte form isn't written.
        /// </summary>
        [Theory]
        [InlineData(4, "0", new byte[] { 0x40, (byte)'0' })]
        [InlineData(14, "abc", new byte[] { 0xE2, (byte)'a', (byte)'b', (byte)'c' })]
        [InlineData(1, "0123456789abcdef", new byte[] { 0x1F, (byte)'0', (byte)'1', (byte)'2', (byte)'3', (byte)'4', (byte)'5', (byte)'6', (byte)'7', (byte)'8', (byte)'9', (byte)'a', (byte)'b', (byte)'c', (byte)'d', (byte)'e', (byte)'f' })]
        [InlineData(1, "0123456789abcdefg", null)]
        [InlineData(15, "0", null)]
        [InlineData(4, "", null)]
        public void MidElementIsTheOneByteForm(int id, string mid, byte[] expected)
        {
            var extension = new SdesMidExtension(id);
            extension.Set(mid);

            Assert.Equal(expected, extension.Marshal());
            Assert.Equal("abc", extension.Unmarshal(null, new byte[] { (byte)'a', (byte)'b', (byte)'c' }));
        }

        /// <summary>
        /// An offer has the MID extension in its audio and video m= sections, with the same ID,
        /// one the tracks' own extensions don't use.
        /// </summary>
        [Fact]
        public async Task OfferHasTheMidExtensionInEveryMediaSection()
        {
            var audioTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) },
                MediaStreamStatusEnum.SendRecv, null,
                new Dictionary<int, RTPHeaderExtension>
                {
                    { 1, new AbsSendTimeExtension(1) },
                    { 2, new AudioLevelExtension(2) },
                });
            using var pc = new PeerConnectionBuilder().WithTrack(audioTrack).WithVideoTrack().Build();

            var offer = pc.createOffer();
            await pc.setLocalDescription(offer);

            Assert.Equal(new[] { 3, 3 }, MidExtensionIds(offer.sdp));
            var audio = SDP.ParseSDPDescription(offer.sdp).Media.First(x => x.Media == SDPMediaTypesEnum.audio);
            Assert.IsType<AbsSendTimeExtension>(audio.HeaderExtensions[1]);
            Assert.IsType<AudioLevelExtension>(audio.HeaderExtensions[2]);
        }

        /// <summary>
        /// The answer to an offer with the MID extension has it at the offer's ID, and both ends then
        /// send it with their m= section's MID. A later offer keeps the ID.
        /// </summary>
        [Theory]
        [InlineData(null)]
        [InlineData(9)]
        public async Task AnswerHasTheMidExtensionWhenTheOfferDoes(int? offerId)
        {
            using var alice = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();

            var offer = alice.createOffer();
            await alice.setLocalDescription(offer);
            if (offerId != null)
            {
                // What Bob gets has the MID extension at another ID. Alice's own offer can't be changed
                // between createOffer and setLocalDescription (W3C WebRTC section 4.4.2).
                offer = new RTCSessionDescriptionInit
                {
                    type = offer.type,
                    sdp = Regex.Replace(offer.sdp, @"a=extmap:\d+ " + Regex.Escape(SdesMidExtension.RTP_HEADER_EXTENSION_URI), $"a=extmap:{offerId} {SdesMidExtension.RTP_HEADER_EXTENSION_URI}")
                };
            }
            int id = MidExtensionIds(offer.sdp).First();
            Assert.NotEqual(0, id);

            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            await bob.setLocalDescription(answer);
            Assert.Equal(new[] { id, id }, MidExtensionIds(answer.sdp));

            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

            foreach (var pc in new[] { alice, bob })
            {
                Assert.Equal((id, "0"), SendMid(pc.AudioStreamList[0]));
                Assert.Equal((id, "1"), SendMid(pc.VideoStreamList[0]));
            }

            Assert.Equal(new[] { id, id }, MidExtensionIds(bob.createOffer().sdp));
        }

        /// <summary>
        /// A remote offer without MID uses the ID offered for MID for another extension. The next
        /// offer moves MID to a free ID, in both m= sections.
        /// </summary>
        [Fact]
        public async Task ReofferMovesMidOffAnIdTheRemoteUsedForAnotherExtension()
        {
            var audioTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false,
                new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) },
                MediaStreamStatusEnum.SendRecv, null,
                new Dictionary<int, RTPHeaderExtension> { { 5, new AbsSendTimeExtension(5) } });
            using var alice = new PeerConnectionBuilder().WithTrack(audioTrack).WithVideoTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();

            var offer = alice.createOffer();
            Assert.Equal(new[] { 1, 1 }, MidExtensionIds(offer.sdp));
            await alice.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();
            await bob.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(answer));

            // Bob's next offer, rewritten to have abs-send-time at 1 and no MID.
            var bobOffer = bob.createOffer();
            bobOffer.sdp = Regex.Replace(bobOffer.sdp, @"a=extmap:\d+ " + Regex.Escape(SdesMidExtension.RTP_HEADER_EXTENSION_URI) + @"\r?\n", "");
            bobOffer.sdp = Regex.Replace(bobOffer.sdp, @"(a=rtpmap:0 PCMU/8000\r?\n)", $"$1a=extmap:1 {AbsSendTimeExtension.RTP_HEADER_EXTENSION_URI}\r\n");
            await bob.setLocalDescription(bobOffer);
            Assert.Equal(SetDescriptionResultEnum.OK, alice.setRemoteDescription(bobOffer));
            var aliceAnswer = alice.createAnswer();
            Assert.Equal(new[] { 0, 0 }, MidExtensionIds(aliceAnswer.sdp));
            await alice.setLocalDescription(aliceAnswer);

            var reoffer = alice.createOffer();

            var ids = MidExtensionIds(reoffer.sdp);
            Assert.NotEqual(0, ids[0]);
            Assert.NotEqual(1, ids[0]);
            Assert.Equal(ids[0], ids[1]);
            var audio = SDP.ParseSDPDescription(reoffer.sdp).Media.First(x => x.Media == SDPMediaTypesEnum.audio);
            Assert.IsType<AbsSendTimeExtension>(audio.HeaderExtensions[1]);
        }

        /// <summary>
        /// The answer to an offer without the MID extension leaves it out, and it isn't sent.
        /// </summary>
        [Fact]
        public async Task NoMidExtensionWhenTheOfferHasNone()
        {
            using var alice = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();
            using var bob = new PeerConnectionBuilder().WithAudioTrack().WithVideoTrack().Build();

            var offer = alice.createOffer();
            offer.sdp = Regex.Replace(offer.sdp, @"a=extmap:\d+ " + Regex.Escape(SdesMidExtension.RTP_HEADER_EXTENSION_URI) + @"\r?\n", "");
            Assert.Equal(new[] { 0, 0 }, MidExtensionIds(offer.sdp));
            await alice.setLocalDescription(offer);

            Assert.Equal(SetDescriptionResultEnum.OK, bob.setRemoteDescription(offer));
            var answer = bob.createAnswer();

            Assert.Equal(new[] { 0, 0 }, MidExtensionIds(answer.sdp));
            Assert.Null(SendMid(bob.AudioStreamList[0]));
            Assert.Null(SendMid(bob.VideoStreamList[0]));
        }

        /// <summary>
        /// MID is sent, ahead of the track's own extensions, until an RTCP reception report covers
        /// the local SSRC, and again when the local SSRC changes.
        /// </summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void MidIsSentUntilAReceptionReportCoversTheSsrc(bool trackHasExtensions)
        {
            var (stream, channel) = CreateSendingStream(5, "0", trackHasExtensions);
            using var closing = channel;

            stream.SendRtpRaw(new byte[160], 1000, 0, 0);
            stream.OnReceptionReport(LOCAL_SSRC + 1);
            stream.SendRtpRaw(new byte[160], 1160, 0, 0);
            stream.OnReceptionReport(LOCAL_SSRC);
            stream.SendRtpRaw(new byte[160], 1320, 0, 0);
            stream.LocalTrack.Ssrc = LOCAL_SSRC + 2;
            stream.SendRtpRaw(new byte[160], 1480, 0, 0);

            var packets = channel.Packets.Select(x => new RTPPacket(x)).ToList();
            Assert.Equal(4, packets.Count);
            Assert.Equal(new string[] { "0", "0", null, "0" }, packets.Select(x => PacketMid(x.Header, 5)).ToArray());

            if (trackHasExtensions)
            {
                Assert.All(packets, x => Assert.Contains(x.Header.GetHeaderExtensions(), e => e.Id == 1));
                Assert.Equal(5, packets[0].Header.GetHeaderExtensions().First().Id);
            }
            else
            {
                Assert.Equal(0, packets[2].Header.HeaderExtensionFlag);
            }
        }

        /// <summary>
        /// MID isn't sent if the remote description doesn't have the extension, or if the ID or
        /// the MID doesn't fit a one-byte header extension.
        /// </summary>
        [Theory]
        [InlineData(0, "0")]
        [InlineData(15, "0")]
        [InlineData(5, "0123456789abcdefg")]
        public void MidIsNotSentWhenItCantBe(int id, string mid)
        {
            var (stream, channel) = CreateSendingStream(id, mid, false);
            using var closing = channel;

            stream.SendRtpRaw(new byte[160], 1000, 0, 0);

            Assert.Equal(0, new RTPPacket(channel.Packets.Single()).Header.HeaderExtensionFlag);
        }

        /// <summary>
        /// Two bundled audio m= sections share payload type 0 and the remote party signals no SSRCs.
        /// Each SSRC goes to the m= section its first packet's MID names, and stays there for the
        /// packets without MID that follow.
        /// </summary>
        [Fact]
        public void BundledStreamsAreMatchedByMid()
        {
            using var session = CreateReceivingSession("a", "b");
            var received = new List<(int Index, uint Ssrc)>();
            foreach (var stream in session.AudioStreamList)
            {
                stream.OnRtpPacketReceivedByIndex += (index, _, _, packet) => received.Add((index, packet.Header.SyncSource));
            }

            Receive(session, 0x1111, 1, "b");
            Receive(session, 0x2222, 1, "a");
            Receive(session, 0x1111, 2, null);
            Receive(session, 0x2222, 2, null);

            Assert.Equal(0x2222u, session.AudioStreamList[0].RemoteTrack.Ssrc);
            Assert.Equal(0x1111u, session.AudioStreamList[1].RemoteTrack.Ssrc);
            Assert.Equal(new[] { (1, 0x1111u), (0, 0x2222u), (1, 0x1111u), (0, 0x2222u) }, received);
        }

        /// <summary>
        /// A packet whose MID matches no m= section isn't decoded (RFC 9143 Section 9.2), even when
        /// there's only one stream its payload type could go to.
        /// </summary>
        [Fact]
        public void PacketWithAnUnknownMidIsDiscarded()
        {
            using var session = CreateReceivingSession("a");
            int received = 0;
            session.AudioStreamList[0].OnRtpPacketReceivedByIndex += (_, _, _, _) => received++;

            Receive(session, 0x1111, 1, "z");

            Assert.Equal(0, received);
            Assert.Equal(0u, session.AudioStreamList[0].RemoteTrack.Ssrc);

            Receive(session, 0x1111, 2, "a");

            Assert.Equal(1, received);
        }

        /// <summary>
        /// An RTCP reception report the session receives for a stream's local SSRC stops MID on
        /// that stream. One for another SSRC doesn't.
        /// </summary>
        [Fact]
        public void ReceptionReportReceivedBySessionStopsMid()
        {
            using var session = CreateReceivingSession("a");
            var stream = session.AudioStreamList[0];
            stream.UpdateMidHeaderExtension();
            Assert.Equal((3, "a"), SendMid(stream));

            ReceiveReceptionReport(session, stream.LocalTrack.Ssrc + 1);
            Assert.False(IsMidAcknowledged(stream));

            ReceiveReceptionReport(session, stream.LocalTrack.Ssrc);
            Assert.True(IsMidAcknowledged(stream));
        }

        /// <summary>
        /// The MID extension IDs in an SDP's audio and video m= sections, 0 where it's missing.
        /// </summary>
        private static int[] MidExtensionIds(string sdp) =>
            SDP.ParseSDPDescription(sdp).Media
                .Where(x => x.Media == SDPMediaTypesEnum.audio || x.Media == SDPMediaTypesEnum.video)
                .Select(x => x.HeaderExtensions.Values.OfType<SdesMidExtension>().SingleOrDefault()?.Id ?? 0)
                .ToArray();

        /// <summary>
        /// The ID and MID a stream sends, or null if it doesn't send MID.
        /// </summary>
        private static (int Id, string Mid)? SendMid(MediaStream stream)
        {
            var field = typeof(MediaStream).GetField("_sendMidExtension", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            var extension = (SdesMidExtension)field.GetValue(stream);
            return extension == null ? null : (extension.Id, extension.Mid);
        }

        private static bool IsMidAcknowledged(MediaStream stream)
        {
            var field = typeof(MediaStream).GetField("_isMidAcknowledged", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            return (bool)field.GetValue(stream);
        }

        /// <summary>
        /// The MID in a packet's header extension element with the given ID, or null.
        /// </summary>
        private static string PacketMid(RTPHeader header, int id) =>
            SdesMidExtension.GetMid(header.GetHeaderExtensions().FirstOrDefault(x => x.Id == id)?.Data);

        /// <summary>
        /// An audio stream whose remote description has the MID extension at the given ID (none for 0),
        /// sending to a channel that captures the packets.
        /// </summary>
        private static (AudioStream Stream, CapturingRtpChannel Channel) CreateSendingStream(int id, string mid, bool trackHasExtensions)
        {
            var formats = new List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU) };

            var localExtensions = trackHasExtensions
                ? new Dictionary<int, RTPHeaderExtension> { { 1, new AudioLevelExtension(1) } }
                : null;
            var remoteExtensions = new Dictionary<int, RTPHeaderExtension>();
            if (id != 0)
            {
                remoteExtensions.Add(id, new SdesMidExtension(id));
            }

            var stream = new AudioStream(new RtpSessionConfig(), 0);
            stream.LocalTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, false, formats, MediaStreamStatusEnum.SendRecv, null, localExtensions);
            stream.LocalTrack.Ssrc = LOCAL_SSRC;
            stream.RemoteTrack = new MediaStreamTrack(SDPMediaTypesEnum.audio, true, formats, MediaStreamStatusEnum.SendRecv, null, remoteExtensions);
            stream.MediaID = mid;
            stream.DestinationEndPoint = RemoteEndPoint;

            var channel = new CapturingRtpChannel();
            stream.AddRtpChannel(channel);
            stream.UpdateMidHeaderExtension();

            return (stream, channel);
        }

        /// <summary>
        /// A bundled RTP session given a remote offer with an audio m= section, all PCMU with the MID
        /// extension at ID 3 and no a=ssrc, for each MID.
        /// </summary>
        private static RTPSession CreateReceivingSession(params string[] mids)
        {
            var session = new RTPSession(true, true, false);
            foreach (var _ in mids)
            {
                session.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU), MediaStreamStatusEnum.SendRecv));
            }

            var sdp = new List<string>
            {
                "v=0",
                "o=- 1 1 IN IP4 127.0.0.1",
                "s=-",
                "t=0 0",
                "a=group:BUNDLE " + string.Join(" ", mids),
            };
            foreach (var mid in mids)
            {
                sdp.Add($"m=audio {RemoteEndPoint.Port} RTP/AVP 0");
                sdp.Add("c=IN IP4 127.0.0.1");
                sdp.Add($"a=mid:{mid}");
                sdp.Add("a=rtcp-mux");
                sdp.Add($"a=extmap:3 {SdesMidExtension.RTP_HEADER_EXTENSION_URI}");
                sdp.Add("a=rtpmap:0 PCMU/8000");
                sdp.Add("a=sendrecv");
            }

            var result = session.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(string.Join("\r\n", sdp) + "\r\n"));
            Assert.Equal(SetDescriptionResultEnum.OK, result);
            Assert.Equal(mids.Length, session.AudioStreamList.Count);

            foreach (var stream in session.AudioStreamList)
            {
                stream.DestinationEndPoint = RemoteEndPoint;
            }

            return session;
        }

        /// <summary>
        /// Hands the session a PCMU packet from the remote end point, with MID at ID 3 if one is given.
        /// </summary>
        private static void Receive(RTPSession session, uint ssrc, ushort sequenceNumber, string mid)
        {
            var packet = new RTPPacket(160);
            packet.Header.SyncSource = ssrc;
            packet.Header.SequenceNumber = sequenceNumber;
            packet.Header.Timestamp = sequenceNumber * 160u;
            packet.Header.PayloadType = 0;

            if (mid != null)
            {
                var midExtension = new SdesMidExtension(3);
                midExtension.Set(mid);
                var element = midExtension.Marshal();
                var payload = new byte[(element.Length + 3) & ~3];
                element.CopyTo(payload, 0);

                packet.Header.HeaderExtensionFlag = 1;
                packet.Header.ExtensionProfile = RTPHeader.ONE_BYTE_EXTENSION_PROFILE;
                packet.Header.ExtensionLength = (ushort)(payload.Length / 4);
                packet.Header.ExtensionPayload = payload;
            }

            InvokeOnReceive(session, packet.GetBytes());
        }

        /// <summary>
        /// Hands the session an RTCP receiver report from the remote end point with a reception report for an SSRC.
        /// </summary>
        private static void ReceiveReceptionReport(RTPSession session, uint ssrc)
        {
            const uint remoteSsrc = 0x5555;
            var receiverReport = new RTCPReceiverReport(remoteSsrc, new List<ReceptionReportSample> { new ReceptionReportSample(ssrc, 0, 0, 1, 0, 0, 0) });
            InvokeOnReceive(session, new RTCPCompoundPacket(receiverReport, new RTCPSDesReport(remoteSsrc, "remote")).GetBytes());
        }

        private static void InvokeOnReceive(RTPSession session, byte[] buffer)
        {
            var onReceive = typeof(RTPSession).GetMethod("OnReceive", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(onReceive);
            onReceive.Invoke(session, new object[] { 0, RemoteEndPoint, buffer });
        }
    }
}
