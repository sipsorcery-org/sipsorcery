//-----------------------------------------------------------------------------
// Filename: RTCPeerConnectionCreateOfferUnitTest.cs
//
// Description: Characterization tests for RTCPeerConnection.createOffer.
// Locks down the OBSERVABLE shape of the offer SDP produced by the current
// (pre-refactor) implementation across the matrix of track combinations,
// directions, and WebRTC plumbing it has to emit (ICE creds, DTLS
// fingerprint, BUNDLE group, rtcp-mux, setup:actpass).
//
// Category 2 in the SDP-refactor test plan. Out of scope here:
//   - Answer generation (Category 3)
//   - Codec / payload-type matching (Category 4)
//   - Header-extension negotiation deep dive (Category 6)
//
// History:
// 22 May 2026	Claude Code - Opus 4.7	Created.
// 13 Dec 2026	Claude Code - Opus 5.5	Offers have the transceiver's direction: removeTrack, hold, held.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Helpers;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Net.UnitTests
{
    [Trait("Category", "unit")]
    public class RTCPeerConnectionCreateOfferUnitTest
    {
        private readonly ILogger logger;

        public RTCPeerConnectionCreateOfferUnitTest(Xunit.Abstractions.ITestOutputHelper output)
        {
            logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
        }

        /// <summary>
        /// createOffer on a peer connection with a single PCMU audio track
        /// must return an init wrapper of type=offer with a non-empty sdp
        /// that parses cleanly and advertises exactly one audio m-line.
        /// </summary>
        [Fact]
        public void AudioOnly_ProducesOfferWithSingleAudioMediaLine()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU).Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions());

                Assert.NotNull(offerInit);
                Assert.Equal(RTCSdpType.offer, offerInit.type);
                Assert.False(string.IsNullOrEmpty(offerInit.sdp));

                SDP sdp = SdpAssert.Parse(offerInit.sdp);
                SdpAssert.HasMediaLines(sdp, "audio");
                SdpAssert.HasCodec(SdpAssert.Audio(sdp), "PCMU", 0);
                logger.LogDebug("Offer SDP:\n{Sdp}", offerInit.sdp);
            }
        }

        /// <summary>
        /// Adding a video track only emits a single video m-line, with the
        /// requested dynamic-PT codec advertised.
        /// </summary>
        [Fact]
        public void VideoOnly_ProducesOfferWithSingleVideoMediaLine()
        {
            using (var pc = new PeerConnectionBuilder().WithVideoTrack(96, "VP8", 90000).Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions());

                SDP sdp = SdpAssert.Parse(offerInit.sdp);
                SdpAssert.HasMediaLines(sdp, "video");
                SdpAssert.HasCodec(SdpAssert.Video(sdp), "VP8", 96);
            }
        }

        /// <summary>
        /// m-line order in the offer must match the order tracks were added.
        /// Audio-then-video addition emits audio first.
        /// </summary>
        [Fact]
        public void AudioThenVideo_PreservesInsertionOrderInOffer()
        {
            using (var pc = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .WithVideoTrack(96, "VP8", 90000)
                .Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions());

                SDP sdp = SdpAssert.Parse(offerInit.sdp);
                SdpAssert.HasMediaLines(sdp, "audio", "video");
            }
        }

        /// <summary>
        /// Adding video before audio on an RTCPeerConnection still emits
        /// audio first in the resulting offer. This is asymmetric with
        /// RTPSession.CreateOffer (which preserves insertion order) and is
        /// worth locking down: the WebRTC offer flow canonicalises m-line
        /// order to audio-then-video regardless of addTrack sequence.
        /// </summary>
        [Fact]
        public void VideoThenAudio_RtcPeerConnectionStillEmitsAudioFirst()
        {
            using (var pc = new PeerConnectionBuilder()
                .WithVideoTrack(96, "VP8", 90000)
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions());

                SDP sdp = SdpAssert.Parse(offerInit.sdp);
                SdpAssert.HasMediaLines(sdp, "audio", "video");
            }
        }

        /// <summary>
        /// A WebRTC offer must always carry ICE credentials (ufrag + pwd),
        /// a DTLS fingerprint, and a BUNDLE group attribute, regardless of
        /// how many tracks the local side has configured. These are the
        /// non-negotiable transport bits the spec requires.
        /// </summary>
        [Fact]
        public void Offer_AlwaysIncludesIceFingerprintAndBundle()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions());
                SDP sdp = SdpAssert.Parse(offerInit.sdp);

                SdpAssert.HasIceCredentials(sdp);
                SdpAssert.HasFingerprint(sdp);
                SdpAssert.HasBundle(sdp);
            }
        }

        /// <summary>
        /// Per RFC 5763 §5, an SDP offer must declare a=setup:actpass on
        /// every m-line — the offerer is willing to be either DTLS client
        /// or server. The answerer commits to active or passive in the
        /// answer (covered by Category 3).
        /// </summary>
        [Fact]
        public void Offer_EveryMediaLineHasSetupActpass()
        {
            using (var pc = new PeerConnectionBuilder()
                .WithAudioTrack()
                .WithVideoTrack()
                .Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions());
                SDP sdp = SdpAssert.Parse(offerInit.sdp);

                Assert.NotEmpty(sdp.Media);
                foreach (var media in sdp.Media)
                {
                    Assert.NotNull(media.IceRole);
                    Assert.Equal(IceRolesEnum.actpass, media.IceRole.Value);
                }
                Assert.Contains("a=setup:actpass", offerInit.sdp);
            }
        }

        /// <summary>
        /// An offer with no remote description set must request rtcp-mux
        /// on every m-line. SIPSorcery always offers it.
        /// </summary>
        [Fact]
        public void Offer_EveryMediaLineHasRtcpMux()
        {
            using (var pc = new PeerConnectionBuilder()
                .WithAudioTrack()
                .WithVideoTrack()
                .Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions());

                Assert.Contains("a=rtcp-mux", offerInit.sdp);
                // Both m-lines bundled, so both must declare rtcp-mux.
                int count = 0;
                int idx = 0;
                while ((idx = offerInit.sdp.IndexOf("a=rtcp-mux", idx)) >= 0)
                {
                    count++;
                    idx += "a=rtcp-mux".Length;
                }
                Assert.Equal(2, count);
            }
        }

        /// <summary>
        /// Two distinct peer connections built from the same builder spec
        /// must produce SDPs that match after stripping volatile fields
        /// (session id, ICE creds, fingerprint, ssrc, cname, ports). Locks
        /// down the deterministic component of offer generation so a
        /// refactor that changes attribute ordering or capability set is
        /// caught immediately.
        /// </summary>
        [Fact]
        public void TwoPeerConnectionsSameBuilder_ProduceIdenticalNormalisedOffers()
        {
            string sdp1, sdp2;
            using (var pc1 = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .WithVideoTrack(96, "VP8", 90000)
                .Build())
            {
                sdp1 = pc1.createOffer(new RTCOfferOptions()).sdp;
            }
            using (var pc2 = new PeerConnectionBuilder()
                .WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU)
                .WithVideoTrack(96, "VP8", 90000)
                .Build())
            {
                sdp2 = pc2.createOffer(new RTCOfferOptions()).sdp;
            }

            Assert.Equal(
                SdpNormaliser.NormaliseCompact(sdp1),
                SdpNormaliser.NormaliseCompact(sdp2));
        }

        /// <summary>
        /// Building a peer connection with no tracks must still return an
        /// offer init (not crash), even if the produced SDP has no m-lines.
        /// This documents the current contract; a refactor that changes
        /// this behaviour to e.g. throw is a breaking change and the test
        /// flags it.
        /// </summary>
        [Fact]
        public void NoLocalTracks_ReturnsOfferInitWithNoMediaLines()
        {
            using (var pc = new PeerConnectionBuilder().Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions());

                Assert.NotNull(offerInit);
                Assert.Equal(RTCSdpType.offer, offerInit.type);
                Assert.False(string.IsNullOrEmpty(offerInit.sdp));

                SDP sdp = SdpAssert.Parse(offerInit.sdp);
                Assert.Empty(sdp.Media);
            }
        }

        /// <summary>
        /// createOffer must be idempotent at the SDP shape level — two
        /// calls on the same peer connection produce SDPs that normalise
        /// identically (allowing for the session-id / version bump which
        /// the normaliser strips).
        /// </summary>
        [Fact]
        public void TwoConsecutiveCallsOnSamePeer_ProduceIdenticalNormalisedOffers()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                var offer1 = pc.createOffer(new RTCOfferOptions());
                var offer2 = pc.createOffer(new RTCOfferOptions());

                Assert.Equal(
                    SdpNormaliser.NormaliseCompact(offer1.sdp),
                    SdpNormaliser.NormaliseCompact(offer2.sdp));
            }
        }

        /// <summary>
        /// A track an earlier exchange left inactive is offered in its default direction, and goes back to it
        /// when the offer is set as the local description, not when it's created (RFC 9429 section 4.1.8).
        /// </summary>
        [Fact]
        public async Task InactiveLocalTrack_IsOfferedInDefaultDirection_AndRevertsWhenSet()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                // Force the audio track inactive after addTrack.
                pc.AudioStream.LocalTrack.StreamStatus = MediaStreamStatusEnum.Inactive;

                var offer = pc.createOffer(new RTCOfferOptions());

                // DefaultStreamStatus for a builder-created audio track is SendRecv.
                Assert.Equal(MediaStreamStatusEnum.SendRecv, SdpAssert.Parse(offer.sdp).Media.Single().MediaStreamStatus);
                Assert.Equal(MediaStreamStatusEnum.Inactive, pc.AudioStream.LocalTrack.StreamStatus);

                Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(offer));

                Assert.Equal(MediaStreamStatusEnum.SendRecv, pc.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// createOffer changes nothing (RFC 9429 section 4.1.8): not the signalling state or the local
        /// description, nor the video track's formats, whose RED and ULPFEC payload types the offer has. They
        /// become the track's when the offer is set.
        /// </summary>
        [Fact]
        public async Task CreateOffer_ChangesNothingUntilSet()
        {
            var h264 = new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "H264", 90000, 0,
                "level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f");
            var videoTrack = new MediaStreamTrack(SDPMediaTypesEnum.video, false,
                new List<SDPAudioVideoMediaFormat> { h264 }, MediaStreamStatusEnum.SendRecv);
            videoTrack.Redundancy = RtpRedundancyOptions.Red | RtpRedundancyOptions.Ulpfec;

            using (var pc = new PeerConnectionBuilder().WithTrack(videoTrack).Build())
            {
                var offer = pc.createOffer(new RTCOfferOptions());

                var offeredFormats = SdpAssert.Parse(offer.sdp).Media.Single().MediaFormats.Values.ToList();
                Assert.Contains(offeredFormats, format => format.Name() == "red");
                Assert.Contains(offeredFormats, format => format.Name() == "ulpfec");

                Assert.Equal(RTCSignalingState.stable, pc.signalingState);
                Assert.Null(pc.localDescription);
                Assert.Equal(96, Assert.Single(pc.VideoStream.LocalTrack.Capabilities).ID);

                Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(offer));

                Assert.Equal(RTCSignalingState.have_local_offer, pc.signalingState);
                Assert.Equal(
                    offeredFormats.Select(format => format.ID).OrderBy(id => id),
                    pc.VideoStream.LocalTrack.Capabilities.Select(format => format.ID).OrderBy(id => id));
            }
        }

        /// <summary>
        /// A stream whose local track was removed after an exchange is offered recvonly (W3C WebRTC removeTrack:
        /// a sendrecv transceiver stops sending and still receives), with a new local track that becomes the
        /// stream's when the offer is set, not when it's created. The track has its own formats: the remote
        /// track's are left as they were. The other side answers sendonly and goes on sending.
        /// </summary>
        [Fact]
        public async Task RemovedTrack_GetsRecvOnlyLocalTrack_WhenOfferIsSet()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                await ExchangeAsync(offerer, answerer);

                var audioStream = offerer.AudioStream;
                Assert.NotNull(audioStream.RemoteTrack);
                Assert.True(offerer.removeTrack(audioStream.LocalTrack));
                var remoteFormats = audioStream.RemoteTrack.Capabilities.Select(format => format.ID).ToList();

                var reoffer = offerer.createOffer(new RTCOfferOptions());

                Assert.Equal(MediaStreamStatusEnum.RecvOnly, SdpAssert.Parse(reoffer.sdp).Media.Single().MediaStreamStatus);
                Assert.Null(audioStream.LocalTrack);

                Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(reoffer));

                Assert.NotNull(audioStream.LocalTrack);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, audioStream.LocalTrack.StreamStatus);
                Assert.NotSame(audioStream.RemoteTrack.Capabilities, audioStream.LocalTrack.Capabilities);
                Assert.Equal(remoteFormats, audioStream.RemoteTrack.Capabilities.Select(format => format.ID));

                Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(reoffer));
                var answer = answerer.createAnswer();
                Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));

                Assert.Equal(MediaStreamStatusEnum.SendOnly, SdpAssert.Parse(answer.sdp).Media.Single().MediaStreamStatus);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, audioStream.LocalTrack.StreamStatus);
                Assert.Equal(MediaStreamStatusEnum.SendOnly, answerer.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// The m-line of a removed track the application had made sendonly is offered inactive: without
        /// sending, a sendonly transceiver has nothing left (W3C WebRTC removeTrack).
        /// </summary>
        [Fact]
        public async Task RemovedSendOnlyTrack_IsOfferedInactive()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                await ExchangeAsync(offerer, answerer);

                Assert.True(offerer.removeTrack(offerer.AudioStream.LocalTrack));
                var reoffer = offerer.createOffer(new RTCOfferOptions());

                Assert.Equal(MediaStreamStatusEnum.Inactive, SdpAssert.Parse(reoffer.sdp).Media.Single().MediaStreamStatus);
            }
        }

        /// <summary>
        /// Hold by direction (RFC 3264 section 8.4): sendonly, then inactive, then sendrecv again. The track
        /// the application set inactive is offered inactive, not in its default direction, and stays inactive
        /// after the inactive answer, so a re-offer that changes nothing else keeps the call on hold.
        /// </summary>
        [Fact]
        public async Task InactiveSetByApplication_IsOfferedInactive()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                await ExchangeAsync(offerer, answerer);

                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                var (hold, holdAnswer) = await ExchangeAsync(offerer, answerer);
                Assert.Equal(MediaStreamStatusEnum.SendOnly, Direction(hold));
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, Direction(holdAnswer));

                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.Inactive);
                var (inactive, inactiveAnswer) = await ExchangeAsync(offerer, answerer);
                Assert.Equal(MediaStreamStatusEnum.Inactive, Direction(inactive));
                Assert.Equal(MediaStreamStatusEnum.Inactive, Direction(inactiveAnswer));
                Assert.Equal(MediaStreamStatusEnum.Inactive, offerer.AudioStream.LocalTrack.StreamStatus);

                var (again, _) = await ExchangeAsync(offerer, answerer);
                Assert.Equal(MediaStreamStatusEnum.Inactive, Direction(again));

                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendRecv);
                var (resume, resumeAnswer) = await ExchangeAsync(offerer, answerer);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, Direction(resume));
                Assert.Equal(MediaStreamStatusEnum.SendRecv, Direction(resumeAnswer));
            }
        }

        /// <summary>
        /// A sendonly hold the other side answers inactive leaves the track inactive, but the next offer has
        /// the application's direction, sendonly (RFC 9429 section 4.2.3), not the track's default: sendrecv
        /// would take the call off hold.
        /// </summary>
        [Fact]
        public async Task SendOnlyHoldAnsweredInactive_IsOfferedSendOnlyAgain()
        {
            using (var offerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var answerer = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                await ExchangeAsync(offerer, answerer);

                offerer.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                var hold = offerer.createOffer(new RTCOfferOptions());
                Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(hold));
                Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(hold));
                var answer = answerer.createAnswer();
                Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
                Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(new RTCSessionDescriptionInit
                {
                    type = RTCSdpType.answer,
                    sdp = answer.sdp.Replace("a=recvonly", "a=inactive"),
                }));
                Assert.Equal(MediaStreamStatusEnum.Inactive, offerer.AudioStream.LocalTrack.StreamStatus);

                var reoffer = offerer.createOffer(new RTCOfferOptions());

                Assert.Equal(MediaStreamStatusEnum.SendOnly, Direction(reoffer));
            }
        }

        /// <summary>
        /// The other side holds the call: sendonly, answered recvonly. An offer from this side then has its
        /// transceiver's direction, sendrecv (RFC 9429 section 4.2.3), not the recvonly its answer left. The
        /// other side, still holding, answers sendonly, and this side receives only: the answer's direction
        /// reversed (section 4.2.5's currentDirection).
        /// </summary>
        [Fact]
        public async Task HeldByOtherSide_IsOfferedSendRecv()
        {
            using (var held = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var holder = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                await ExchangeAsync(held, holder);

                holder.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);
                var (_, holdAnswer) = await ExchangeAsync(holder, held);
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, Direction(holdAnswer));

                var (reoffer, reofferAnswer) = await ExchangeAsync(held, holder);
                Assert.Equal(MediaStreamStatusEnum.SendRecv, Direction(reoffer));
                Assert.Equal(MediaStreamStatusEnum.SendOnly, Direction(reofferAnswer));
                Assert.Equal(MediaStreamStatusEnum.RecvOnly, held.AudioStream.LocalTrack.StreamStatus);
                Assert.Equal(MediaStreamStatusEnum.SendOnly, holder.AudioStream.LocalTrack.StreamStatus);
            }
        }

        /// <summary>
        /// One offer/answer exchange between two peer connections, each setting its own description.
        /// </summary>
        private static async Task<(RTCSessionDescriptionInit Offer, RTCSessionDescriptionInit Answer)> ExchangeAsync(
            RTCPeerConnection offerer, RTCPeerConnection answerer)
        {
            var offer = offerer.createOffer(new RTCOfferOptions());
            Assert.Equal(SetDescriptionResultEnum.OK, await offerer.setLocalDescription(offer));
            Assert.Equal(SetDescriptionResultEnum.OK, answerer.setRemoteDescription(offer));
            var answer = answerer.createAnswer();
            Assert.Equal(SetDescriptionResultEnum.OK, await answerer.setLocalDescription(answer));
            Assert.Equal(SetDescriptionResultEnum.OK, offerer.setRemoteDescription(answer));
            return (offer, answer);
        }

        private static MediaStreamStatusEnum? Direction(RTCSessionDescriptionInit description) =>
            SdpAssert.Parse(description.sdp).Media.Single().MediaStreamStatus;

        /// <summary>
        /// An answer completing an exchange forgets the offer created before it (W3C WebRTC section 4.4.1.4):
        /// setting that offer after it is refused, rather than applying what it was created from.
        /// </summary>
        [Fact]
        public async Task OfferCreatedBeforeAnExchange_CantBeSetAfterIt()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            using (var remote = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                var staleOffer = pc.createOffer(new RTCOfferOptions());

                var remoteOffer = remote.createOffer(new RTCOfferOptions());
                Assert.Equal(SetDescriptionResultEnum.OK, await remote.setLocalDescription(remoteOffer));
                Assert.Equal(SetDescriptionResultEnum.OK, pc.setRemoteDescription(remoteOffer));
                Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(pc.createAnswer()));

                Assert.Equal(SetDescriptionResultEnum.LocalDescriptionModified, await pc.setLocalDescription(staleOffer));
                Assert.Equal(RTCSignalingState.stable, pc.signalingState);
            }
        }

        /// <summary>
        /// A direction the application sets between createOffer and setLocalDescription is kept: the offer
        /// doesn't put the one it had back, and the next offer has the application's.
        /// </summary>
        [Fact]
        public async Task DirectionSetAfterCreateOffer_IsKeptWhenOfferIsSet()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                pc.AudioStream.LocalTrack.StreamStatus = MediaStreamStatusEnum.Inactive;

                var offer = pc.createOffer(new RTCOfferOptions());
                pc.SetMediaStreamStatus(SDPMediaTypesEnum.audio, MediaStreamStatusEnum.SendOnly);

                Assert.Equal(SetDescriptionResultEnum.OK, await pc.setLocalDescription(offer));

                Assert.Equal(MediaStreamStatusEnum.SendOnly, pc.AudioStream.LocalTrack.StreamStatus);
                Assert.Equal(MediaStreamStatusEnum.SendOnly,
                    SdpAssert.Parse(pc.createOffer(new RTCOfferOptions()).sdp).Media.Single().MediaStreamStatus);
            }
        }

        /// <summary>
        /// The X_ExcludeIceCandidates offer option suppresses a=candidate
        /// lines in the produced SDP. Used by callers that want to gather
        /// candidates out-of-band.
        /// </summary>
        [Fact]
        public void OfferOptions_ExcludeIceCandidates_ProducesSdpWithNoCandidateLines()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack().Build())
            {
                var offerInit = pc.createOffer(new RTCOfferOptions { X_ExcludeIceCandidates = true });

                Assert.DoesNotContain("a=candidate:", offerInit.sdp);
            }
        }

        /// <summary>
        /// The version in the offer's origin (o=) line goes up by one when
        /// the offer changes and stays the same when it doesn't (RFC 3264
        /// section 8). (An RTCPeerConnection's offers and answers used to be
        /// version 0 however they changed.)
        /// </summary>
        [Fact]
        public void ReOffer_VersionIncrementsOnlyWhenTheOfferChanges()
        {
            using (var pc = new PeerConnectionBuilder().WithAudioTrack(SDPWellKnownMediaFormatsEnum.PCMU).Build())
            {
                var options = new RTCOfferOptions { X_ExcludeIceCandidates = true };

                SDP first = SdpAssert.Parse(pc.createOffer(options).sdp);
                SDP unchanged = SdpAssert.Parse(pc.createOffer(options).sdp);
                Assert.Equal(first.AnnouncementVersion, unchanged.AnnouncementVersion);

                pc.addTrack(new MediaStreamTrack(
                    SDPMediaTypesEnum.video, false,
                    new System.Collections.Generic.List<SDPAudioVideoMediaFormat> { new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000) }));

                SDP changed = SdpAssert.Parse(pc.createOffer(options).sdp);
                Assert.Equal(2, changed.Media.Count);
                Assert.Equal(first.AnnouncementVersion + 1, changed.AnnouncementVersion);
            }
        }
    }
}
