//-----------------------------------------------------------------------------
// Filename: MediaSessionSnapshotUnitTest.cs
//
// Description: Unit tests for RTPSession.GetMediaSnapshot: what the snapshot
// has that the SDP golden transcripts don't print or never reach (a peer
// connection's signalling and data channels, codec preferences, RTCP feedback,
// a local track's header extensions, the MID once a receiver report has come,
// a learnt SSRC), that it holds only values and that taking one changes nothing.
//
// Author(s):
// Claude Opus 5.5 (Anthropic AI assistant, model: claude-opus-5-5), commissioned by Aaron Clauson
//
// History:
// 21 Dec 2026  Claude          Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Golden;
using SIPSorcery.UnitTests;
using SIPSorceryMedia.Abstractions;
using Xunit;

// The snapshot is marked for evaluation (SIPSORCERY002); these are its tests.
#pragma warning disable SIPSORCERY002

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class MediaSessionSnapshotUnitTest
    {
        private const string H264_FMTP = "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f";

        private static readonly VideoFormat VP8 = new VideoFormat(VideoCodecsEnum.VP8, 96);
        private static readonly VideoFormat H264 = new VideoFormat(VideoCodecsEnum.H264, 102, parameters: H264_FMTP);

        private readonly Microsoft.Extensions.Logging.ILogger logger = null;

        public MediaSessionSnapshotUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// After an offer and answer between two peer connections, each one's snapshot has its signalling, its data
        /// channel, the m-line each stream has in the remote description, codec preferences and the format they
        /// make the answerer send, the RTCP feedback agreed, SSRCs, and the MID and transport-wide sequence number
        /// it writes with the remote description's IDs.
        /// </summary>
        [Fact]
        public async Task PeerConnectionsAfterAnOfferAndAnswer()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (offerer, answerer) = await Exchange();

            var ours = offerer.GetMediaSnapshot();
            Assert.Equal(RtpSecureMediaOptionEnum.DtlsSrtp, ours.SecureMediaOption);
            Assert.Equal(offerer.Cname, ours.Cname);
            Assert.False(ours.RequireRenegotiation);

            var pc = ours.PeerConnection;
            Assert.NotNull(pc);
            Assert.Equal(RTCSignalingState.stable, pc.SignalingState);
            Assert.Null(pc.PendingLocalDescription);
            Assert.Equal(RTCSdpType.offer, pc.CurrentLocalDescription);
            Assert.Null(pc.PendingRemoteDescription);
            Assert.Equal(RTCSdpType.answer, pc.CurrentRemoteDescription);
            // The answer's a=setup made the answerer the client; no handshake has happened.
            Assert.False(pc.IsDtlsClient);
            Assert.True(answerer.GetMediaSnapshot().PeerConnection.IsDtlsClient);
            Assert.False(pc.IsDtlsComplete);

            var channel = Assert.Single(pc.DataChannels);
            Assert.Equal("chat", channel.Label);
            Assert.True(channel.Ordered);
            Assert.Equal(RTCDataChannelState.connecting, channel.State);

            // Audio was added first. The data channel's m-line, 2, isn't a stream.
            Assert.Equal(new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video }, ours.Streams.Select(x => x.Kind).ToArray());
            Assert.Equal(new int?[] { 0, 1 }, ours.Streams.Select(x => x.RemoteMLineIndex).ToArray());
            Assert.Equal(new[] { "0", "1" }, ours.Streams.Select(x => x.Mid).ToArray());

            var audio = ours.Streams[0];
            var video = ours.Streams[1];
            Assert.Equal(MediaStreamSecurity.WaitingForKeys, video.Security);
            Assert.False(audio.IsNackAgreed);
            Assert.False(audio.CanRequestKeyFrame);
            Assert.True(video.IsNackAgreed);
            Assert.True(video.CanRequestKeyFrame);
            Assert.Null(audio.Agreed[0].RtcpFeedback);
            Assert.Contains("nack pli", video.Agreed.First(x => x.PayloadType == 96).RtcpFeedback);
            Assert.Equal(offerer.VideoStream.LocalTrack.Ssrc, video.LocalSsrc);
            Assert.Contains(answerer.VideoStream.LocalTrack.Ssrc, video.RemoteSdpSsrcs);
            Assert.Null(video.RemoteSsrc);
            Assert.Null(video.CodecPreferences);
            Assert.Null(video.TelephoneEventPayloadType);
            Assert.NotNull(audio.TelephoneEventPayloadType);

            // The answer put H.264 first, so both send it.
            Assert.Equal("H264/90000", video.Sending.Rtpmap);
            Assert.True(video.Sending.IsInRemote);
            Assert.Equal(H264_FMTP, video.Sending.RemoteFmtp);

            // The MID and transport-wide sequence number go out with the IDs of the remote description.
            var mid = video.HeaderExtensions.Single(x => x.Uri == SdesMidExtension.RTP_HEADER_EXTENSION_URI);
            Assert.NotNull(mid.RemoteId);
            Assert.Equal(mid.RemoteId, mid.SendId);
            Assert.True(mid.IsSentNow);
            Assert.Null(mid.LocalTrackId);
            var twcc = video.HeaderExtensions.Single(x => x.Uri == TransportWideCCExtension.RTP_HEADER_EXTENSION_URI);
            Assert.Equal(twcc.RemoteId, twcc.SendId);
            Assert.Empty(video.UnknownRemoteExtmaps);

            var theirs = answerer.GetMediaSnapshot();
            var theirVideo = theirs.Streams.Single(x => x.Kind == SDPMediaTypesEnum.video);
            Assert.Equal(new[] { "H264/90000", "VP8/90000" }, theirVideo.CodecPreferences.Select(x => x.Rtpmap).ToArray());
            Assert.Equal(new[] { 102, 96 }, theirVideo.Agreed.Select(x => x.PayloadType).ToArray());
            Assert.Equal("H264/90000", theirVideo.Sending.Rtpmap);
            Assert.Equal(RTCSdpType.offer, theirs.PeerConnection.CurrentRemoteDescription);
            Assert.Equal(RTCSdpType.answer, theirs.PeerConnection.CurrentLocalDescription);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// An extension the application put on the local track is sent with its own ID; the MID isn't sent once a
        /// receiver report has covered our SSRC (RFC 9143 section 15); and the remote SSRC is the one learnt from
        /// packets, whether or not their SDP had it.
        /// </summary>
        [Fact]
        public async Task ExtensionsAndSsrcsFollowTheStream()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (offerer, answerer) = await Exchange();
            var stream = offerer.VideoStream;

            stream.LocalTrack.HeaderExtensions.Add(6, new AbsSendTimeExtension(6));
            stream.OnReceptionReport(stream.LocalTrack.Ssrc);
            stream.RemoteTrack.Ssrc = 12345;

            var video = offerer.GetMediaSnapshot().Streams.Single(x => x.Kind == SDPMediaTypesEnum.video);

            var absSendTime = video.HeaderExtensions.Single(x => x.Uri == AbsSendTimeExtension.RTP_HEADER_EXTENSION_URI);
            Assert.Equal(6, absSendTime.LocalTrackId);
            Assert.Equal(6, absSendTime.SendId);
            Assert.True(absSendTime.IsSentNow);

            var mid = video.HeaderExtensions.Single(x => x.Uri == SdesMidExtension.RTP_HEADER_EXTENSION_URI);
            Assert.NotNull(mid.SendId);
            Assert.False(mid.IsSentNow);

            // Each extension once, by ID.
            var ids = video.HeaderExtensions.Select(x => x.RemoteId ?? x.SendId ?? x.LocalTrackId).ToList();
            Assert.Equal(ids.OrderBy(x => x).ToList(), ids);
            Assert.Equal(video.HeaderExtensions.Count, video.HeaderExtensions.Select(x => x.Uri).Distinct().Count());

            Assert.Equal(12345u, video.RemoteSsrc);
            Assert.DoesNotContain(12345u, video.RemoteSdpSsrcs);

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// The a=extmap lines the library doesn't know are listed for the stream whose m-line has them; the ones it
        /// knows are its header extensions, read with the remote IDs.
        /// </summary>
        [Fact]
        public void UnknownExtmapLinesAreListed()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(new List<VideoFormat> { VP8 }));

            var offer = pc.createOffer().sdp.Replace("a=mid:0\r\n",
                "a=mid:0\r\na=extmap:12 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay\r\na=extmap:13 urn:3gpp:video-orientation\r\n");
            var remote = new RTCPeerConnection(null);
            remote.addTrack(new MediaStreamTrack(new List<VideoFormat> { VP8 }));
            Assert.Equal(SetDescriptionResultEnum.OK, remote.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = offer }));

            // The peer connection's primary audio stream, which has no track, isn't listed.
            var video = remote.GetMediaSnapshot().Streams.Single();
            Assert.Equal(new[] { "a=extmap:12 http://www.webrtc.org/experiments/rtp-hdrext/playout-delay" }, video.UnknownRemoteExtmaps);
            var cvo = video.HeaderExtensions.Single(x => x.Uri == CVOExtension.RTP_HEADER_EXTENSION_URI);
            Assert.Equal(13, cvo.RemoteId);
            Assert.Null(cvo.SendId);

            pc.close();
            remote.close();
        }

        /// <summary>
        /// Taking a snapshot changes nothing in the session: the golden transcript's print of it is the same each
        /// time, and the format sent is the one it was.
        /// </summary>
        [Fact]
        public async Task TakingOneChangesNothing()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (offerer, answerer) = await Exchange();

            var sending = offerer.VideoStream.GetSendingFormat();
            var first = SdpTranscript.Snapshot(offerer);
            offerer.GetMediaSnapshot();
            Assert.Equal(first, SdpTranscript.Snapshot(offerer));
            Assert.Equal(sending.ID, offerer.VideoStream.GetSendingFormat().ID);
            Assert.False(offerer.RequireRenegotiation);

            // A session with no remote description, nor tracks, has no streams and no sending format.
            var empty = new RTPSession(false, false, false).GetMediaSnapshot();
            Assert.Null(empty.RemoteDescriptionVersion);
            Assert.Empty(empty.Streams);
            Assert.Null(empty.PeerConnection);

            // A peer connection before any offer has no DTLS transport.
            var fresh = new RTCPeerConnection(null);
            Assert.Null(fresh.GetMediaSnapshot().PeerConnection.IsDtlsClient);
            fresh.close();

            offerer.close();
            answerer.close();
        }

        /// <summary>
        /// Every property of the snapshot's and the description record's types is a value (a string, a number, a
        /// bool, a time, an enum, a nullable of those, another of their types or a read-only list of any of them)
        /// with no public setter, so a snapshot or record keeps nothing alive and can't be changed by its reader.
        /// </summary>
        [Fact]
        public void HoldsOnlyValues()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var snapshotTypes = new HashSet<Type>
            {
                typeof(MediaSessionSnapshot), typeof(PeerConnectionSnapshot), typeof(DataChannelSnapshot),
                typeof(MediaStreamSnapshot), typeof(FormatSnapshot), typeof(FecSnapshot), typeof(HeaderExtensionSnapshot),
                typeof(SdpDescriptionRecord), typeof(SdpMediaDecision), typeof(SdpCryptoDecision), typeof(SdpOmittedStream),
            };

            bool IsValue(Type type)
            {
                if (Nullable.GetUnderlyingType(type) is Type underlying)
                {
                    type = underlying;
                }

                if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
                {
                    return IsValue(type.GetGenericArguments()[0]);
                }

                return type == typeof(string) || type == typeof(DateTime) || type.IsPrimitive || type.IsEnum || snapshotTypes.Contains(type);
            }

            foreach (var type in snapshotTypes)
            {
                Assert.True(type.IsSealed, $"{type.Name} isn't sealed.");

                foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    Assert.True(IsValue(property.PropertyType), $"{type.Name}.{property.Name} is a {property.PropertyType.Name}.");
                    Assert.True(property.SetMethod == null || !property.SetMethod.IsPublic, $"{type.Name}.{property.Name} has a public setter.");
                }
            }
        }

#if NET
        /// <summary>
        /// System.Text.Json writes a snapshot as it is, without settings.
        /// </summary>
        [Fact]
        public async Task SerialisesToJson()
        {
            logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
            logger.BeginScope(TestHelper.GetCurrentMethodName());

            var (offerer, answerer) = await Exchange();

            var json = System.Text.Json.JsonSerializer.Serialize(offerer.GetMediaSnapshot());
            Assert.Contains("\"Streams\":[", json);
            Assert.Contains("\"Rtpmap\":\"H264/90000\"", json);
            Assert.Contains("\"Label\":\"chat\"", json);

            offerer.close();
            answerer.close();
        }
#endif

        /// <summary>
        /// An offer and answer between two peer connections with audio, video and a data channel, the answerer
        /// preferring H.264. They leave out the ICE candidates, so that the two don't start to connect during a test.
        /// </summary>
        private static async Task<(RTCPeerConnection Offerer, RTCPeerConnection Answerer)> Exchange()
        {
            var offerer = CreatePeerConnection();
            var answerer = CreatePeerConnection();
            await offerer.createDataChannel("chat");

            answerer.getTransceivers().Single(x => x.kind == SDPMediaTypesEnum.video)
                .setCodecPreferences(new[] { new RTCRtpCodec(H264), new RTCRtpCodec(VP8) });

            var offer = offerer.createOffer(new RTCOfferOptions { X_ExcludeIceCandidates = true });
            await offerer.setLocalDescription(offer);
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));

            var answer = answerer.createAnswer(new RTCAnswerOptions { X_ExcludeIceCandidates = true });
            await answerer.setLocalDescription(answer);
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));

            return (offerer, answerer);
        }

        private static RTCPeerConnection CreatePeerConnection()
        {
            var pc = new RTCPeerConnection(null);
            pc.addTrack(new MediaStreamTrack(new List<AudioFormat>
            {
                new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU),
                new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA),
            }));
            pc.addTrack(new MediaStreamTrack(new List<VideoFormat> { VP8, H264 }));
            return pc;
        }
    }
}
