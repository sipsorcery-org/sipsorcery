//-----------------------------------------------------------------------------
// Filename: SdpNegotiationApplierUnitTest.cs
//
// Description: Tests for SdpNegotiationApplier: a remote SDP is negotiated and
// applied to media streams that have no session and no sockets. The tests that set
// a remote description on an RTPSession or RTCPeerConnection go through it too.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class SdpNegotiationApplierUnitTest
    {
        private const string HEADER = "v=0\no=- 1 1 IN IP4 192.0.2.10\ns=-\nc=IN IP4 192.0.2.10\nt=0 0\n";
        private const string PCMA_LINE = "m=audio 49170 RTP/AVP 8\na=rtpmap:8 PCMA/8000\n";
        private const string PCMU_LINE = "m=audio 49180 RTP/AVP 0\na=rtpmap:0 PCMU/8000\n";
        private const string VP8_LINE = "m=video 49190 RTP/AVP 96\na=rtpmap:96 VP8/90000\n";
        private const string VP9_LINE = "m=video 49190 RTP/AVP 98\na=rtpmap:98 VP9/90000\n";

        /// <summary>Media streams, and nothing else of a session.</summary>
        private sealed class Streams
        {
            private readonly RtpSessionConfig _config = new RtpSessionConfig();
            private readonly bool _isWebRtc;

            public readonly List<MediaStream> All = new List<MediaStream>();
            public readonly List<MediaStream> TransportsOpened = new List<MediaStream>();
            public HashSet<MediaStream> Declined;

            public Streams(bool isWebRtc = false)
            {
                _isWebRtc = isWebRtc;
            }

            public MediaStream Add(SDPMediaTypesEnum kind, params SDPAudioVideoMediaFormat[] formats)
            {
                var stream = GetOrCreate(kind, OfKind(kind).Count());
                stream.LocalTrack = new MediaStreamTrack(kind, false, formats.ToList());
                return stream;
            }

            public SdpNegotiationResult SetRemote(SdpType type, string sdp, bool hasTransports = true)
            {
                var remote = SDP.ParseSDPDescription(sdp);
                var snapshot = SdpNegotiationSnapshot.Take(_config, new SDPSecurityDescription.CryptoSuites[0],
                    OfKind(SDPMediaTypesEnum.audio), OfKind(SDPMediaTypesEnum.video), OfKind(SDPMediaTypesEnum.text), new RtpFecPayloadTypes());
                snapshot.IsWebRtc = _isWebRtc;

                var negotiation = SdpNegotiator.Negotiate(type, remote, snapshot);
                Assert.True(negotiation.Succeeded, negotiation.FailureReason);

                var matched = negotiation.Media.Select(x => GetOrCreate(x.Kind, x.StreamIndex)).ToList();
                Declined = SdpNegotiationApplier.Apply(remote, negotiation, matched, All, _isWebRtc,
                    hasTransports ? TransportsOpened.Add : (Action<MediaStream>)null, NullLogger.Instance);
                return negotiation;
            }

            private IEnumerable<MediaStream> OfKind(SDPMediaTypesEnum kind) => All.Where(x => x.MediaType == kind);

            private MediaStream GetOrCreate(SDPMediaTypesEnum kind, int index)
            {
                var stream = OfKind(kind).ElementAtOrDefault(index);
                if (stream == null)
                {
                    stream = kind == SDPMediaTypesEnum.audio ? new AudioStream(_config, index) :
                        kind == SDPMediaTypesEnum.video ? new VideoStream(_config, index) :
                        (MediaStream)new TextStream(_config, index);
                    All.Add(stream);
                }
                return stream;
            }
        }

        private static SDPAudioVideoMediaFormat Pcmu => new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMU);
        private static SDPAudioVideoMediaFormat Pcma => new SDPAudioVideoMediaFormat(SDPWellKnownMediaFormatsEnum.PCMA);
        private static SDPAudioVideoMediaFormat Vp8 => new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000);

        private static string Names(MediaStreamTrack track) => string.Join(" ", track.Capabilities.Select(x => x.Name()));

        [Fact]
        public void AnOfferSetsTheTracksFormatsAndDestinations()
        {
            var ours = new Streams();
            var audio = ours.Add(SDPMediaTypesEnum.audio, Pcmu, Pcma);

            ours.SetRemote(SdpType.offer, HEADER + PCMA_LINE + "a=mid:x\n");

            Assert.StartsWith("PCMA", Names(audio.LocalTrack));
            Assert.DoesNotContain("PCMU", Names(audio.LocalTrack));
            Assert.Equal("PCMA", Names(audio.RemoteTrack));
            Assert.Equal("x", audio.MediaID);
            Assert.Equal("192.0.2.10:49170", audio.DestinationEndPoint.ToString());
            Assert.Equal("192.0.2.10:49171", audio.ControlDestinationEndPoint.ToString());
            Assert.Equal(MediaStreamStatusEnum.SendRecv, audio.LocalTrack.StreamStatus);
            Assert.False(audio.RejectedInAnswer);
            Assert.Empty(ours.Declined);
        }

        [Fact]
        public void OnlyTheHeldStreamStopsSending()
        {
            var ours = new Streams();
            var first = ours.Add(SDPMediaTypesEnum.audio, Pcma);
            var second = ours.Add(SDPMediaTypesEnum.audio, Pcmu);

            ours.SetRemote(SdpType.offer, HEADER + PCMA_LINE + PCMU_LINE + "a=sendonly\n");

            Assert.Equal(MediaStreamStatusEnum.SendRecv, first.LocalTrack.StreamStatus);
            Assert.Equal(MediaStreamStatusEnum.RecvOnly, second.LocalTrack.StreamStatus);
            Assert.Equal(MediaStreamStatusEnum.SendRecv, second.LocalTrack.StreamStatusBeforeAnswer);

            ours.SetRemote(SdpType.offer, HEADER + PCMA_LINE + PCMU_LINE);

            Assert.Equal(MediaStreamStatusEnum.SendRecv, second.LocalTrack.StreamStatus);
            Assert.Null(second.LocalTrack.StreamStatusBeforeAnswer);
        }

        [Fact]
        public void ARejectedStreamKeepsItsFormats()
        {
            var ours = new Streams();
            var audio = ours.Add(SDPMediaTypesEnum.audio, Pcma);
            var video = ours.Add(SDPMediaTypesEnum.video, Vp8);

            var negotiation = ours.SetRemote(SdpType.offer, HEADER + PCMA_LINE + VP9_LINE);

            Assert.True(negotiation.Media[1].Rejected);
            Assert.True(video.RejectedInAnswer);
            Assert.Equal("VP8", Names(video.LocalTrack));
            Assert.Null(video.DestinationEndPoint);
            Assert.Same(video, Assert.Single(ours.Declined));
            Assert.False(audio.RejectedInAnswer);
        }

        [Fact]
        public void AStreamTheAnswerLeavesOutIsDeclined()
        {
            var ours = new Streams();
            var audio = ours.Add(SDPMediaTypesEnum.audio, Pcma);
            var video = ours.Add(SDPMediaTypesEnum.video, Vp8);

            ours.SetRemote(SdpType.answer, HEADER + PCMA_LINE);

            Assert.Equal(MediaStreamStatusEnum.SendRecv, audio.LocalTrack.StreamStatus);
            Assert.Null(video.RemoteTrack);
            Assert.Equal(MediaStreamStatusEnum.Inactive, video.LocalTrack.StreamStatus);
            Assert.Same(video, Assert.Single(ours.Declined));
        }

        [Fact]
        public void ALineWithNoTrackGetsAnInactivePlaceholderForSip()
        {
            var ours = new Streams();
            ours.Add(SDPMediaTypesEnum.audio, Pcma);

            ours.SetRemote(SdpType.offer, HEADER + PCMA_LINE + VP8_LINE);

            var video = ours.All.Single(x => x.MediaType == SDPMediaTypesEnum.video);
            Assert.True(video.LocalTrack.IsPlaceholder);
            Assert.Equal(MediaStreamStatusEnum.Inactive, video.LocalTrack.StreamStatus);
            Assert.Empty(ours.TransportsOpened);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AReceivingWebRtcPlaceholderAsksForATransport(bool hasTransports)
        {
            var ours = new Streams(isWebRtc: true);
            ours.Add(SDPMediaTypesEnum.audio, Pcma);

            ours.SetRemote(SdpType.offer, HEADER + PCMA_LINE + VP8_LINE, hasTransports);

            var video = ours.All.Single(x => x.MediaType == SDPMediaTypesEnum.video);
            Assert.True(video.LocalTrack.IsPlaceholder);
            Assert.Equal(MediaStreamStatusEnum.RecvOnly, video.LocalTrack.StreamStatus);
            Assert.Equal(hasTransports ? new[] { video } : new MediaStream[0], ours.TransportsOpened);
        }
    }
}
