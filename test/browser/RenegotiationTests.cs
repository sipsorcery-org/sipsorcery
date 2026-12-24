//-----------------------------------------------------------------------------
// Filename: RenegotiationTests.cs
//
// Description: Renegotiation between a browser and SIPSorcery's RTCPeerConnection
// once a call is up: adding and removing media, hold, a data channel added
// later, a re-offer that changes nothing, and a stopped transceiver.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
// 20 Dec 2026	Claude Code - Opus 5.5	Video added by the browser alone, received without a track.
// 24 Dec 2026	Claude Code - Opus 5.6	The first m-line stopped, which the browser's transport belongs to.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Linq;
using System.Threading.Tasks;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// Each scenario runs for every pairing of who made the first offer and who makes the re-offer:
    /// a re-offer from the side that answered first is where roles (ICE controlling, DTLS client)
    /// have to stay as they were while the offer/answer direction turns round.
    /// </summary>
    public class RenegotiationTests : BrowserTestBase
    {
        public RenegotiationTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        public static TheoryData<Side, Side> Pairings => new TheoryData<Side, Side>
        {
            { Side.Browser, Side.Browser },
            { Side.Browser, Side.Sipsorcery },
            { Side.Sipsorcery, Side.Sipsorcery },
            { Side.Sipsorcery, Side.Browser }
        };

        // A pairing SIPSorcery fails on a known bug is skipped, with the bug as the reason, so a failure in CI
        // is something new. README.md lists them under "Known failures"; a fix removes its Skips. None are
        // open now.

        private async Task<(SipPeer Sip, Signalling Signalling, Exchange First)> AudioCallAsync(Side initial, bool video = false)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            sip.AddAudio();
            if (video)
            {
                Browser.AddVideo();
                sip.AddVideo();
            }
            var first = await signalling.NegotiateAsync(initial);
            await signalling.WaitConnectedAsync();
            await ExpectMediaAsync(sip, "audio");
            return (sip, signalling, first);
        }

        /// <summary>
        /// Video added to an audio call. The answering side adds its own video track when the offer
        /// arrives, as an application answering a new m-line does, so video flows both ways.
        /// </summary>
        [Theory]
        [MemberData(nameof(Pairings))]
        public async Task AddVideo(Side initial, Side reofferer)
        {
            var (sip, signalling, first) = await AudioCallAsync(initial);

            int sipNegotiationNeeded = sip.NegotiationNeeded;
            if (reofferer == Side.Browser)
            {
                Browser.AddVideo();
            }
            else
            {
                sip.AddVideo();
                // Raised a moment later (W3C: queued), so tracks added together need one exchange.
                await signalling.UntilAsync(() => sip.NegotiationNeeded > sipNegotiationNeeded,
                    () => "SIPSorcery didn't fire negotiationneeded for a track added to a connected call.", 3000);
            }

            var second = await signalling.NegotiateAsync(reofferer, () =>
            {
                if (reofferer == Side.Browser)
                {
                    sip.AddVideo();
                }
                else
                {
                    Browser.AddVideo();
                }
                return Task.CompletedTask;
            });

            AssertMLinesKept(first, second);
            Assert.Equal(new[] { "audio", "video" }, second.AnswerView.Sections.Select(s => s.Kind));
            Assert.False(second.AnswerView.Sections[1].Rejected, $"The answer rejected the new video:\n{second.AnswerView}");
            AssertPayloadTypesStable(signalling);

            await ExpectMediaAsync(sip, "video");
            await ExpectMediaAsync(sip, "audio");
            Assert.Equal("stable", Browser.State().SignalingState);
            Assert.Equal(RTCSignalingState.stable, sip.Pc.signalingState);
        }

        /// <summary>
        /// The browser adds video to an audio call, and SIPSorcery adds no track for it (issue 1135). Setting
        /// the re-offer raises ontrack for the new m-line, the answer is recvonly, as the transceiver W3C
        /// WebRTC creates for it (section 4.4.1.4), and the browser's video reaches SIPSorcery while SIPSorcery
        /// sends none.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task VideoAddedByTheBrowserAlone(Side initial)
        {
            var (sip, signalling, first) = await AudioCallAsync(initial);
            int trackEvents = sip.TrackEvents.Count;

            Browser.AddVideo();
            var second = await signalling.NegotiateAsync(Side.Browser);

            AssertMLinesKept(first, second);
            Assert.Equal(new[] { "audio", "video" }, second.AnswerView.Sections.Select(s => s.Kind));
            Assert.False(second.AnswerView.Sections[1].Rejected, $"The answer rejected the new video:\n{second.AnswerView}");
            Assert.Equal("recvonly", second.AnswerView.Sections[1].Direction);
            AssertPayloadTypesStable(signalling);

            var videoEvent = Assert.Single(sip.TrackEvents.Skip(trackEvents));
            Assert.Equal(SDPMediaTypesEnum.video, videoEvent.transceiver.kind);
            Assert.Equal(second.AnswerView.Sections[1].Mid, videoEvent.transceiver.mid);

            await ExpectMediaAsync(sip, "video", toBrowser: false);
            await ExpectNoMediaAsync(sip, "video", toBrowser: true, fromBrowser: false);
            await ExpectMediaAsync(sip, "audio");
        }

        /// <summary>A data channel opened on a call that started with audio only adds an m=application line.</summary>
        [Theory]
        [InlineData(Side.Browser, Side.Browser)]
        [InlineData(Side.Browser, Side.Sipsorcery)]
        [InlineData(Side.Sipsorcery, Side.Sipsorcery)]
        [InlineData(Side.Sipsorcery, Side.Browser)]
        public async Task AddDataChannel(Side initial, Side reofferer)
        {
            var (sip, signalling, first) = await AudioCallAsync(initial);

            int sipNegotiationNeeded = sip.NegotiationNeeded;
            if (reofferer == Side.Browser)
            {
                Browser.CreateDataChannel("late");
            }
            else
            {
                // Returned connecting: it opens once an exchange has added the data channel m-line.
                var channel = await sip.CreateDataChannelAsync("late");
                Assert.Equal(RTCDataChannelState.connecting, channel.readyState);
                // The first data channel needs negotiation (W3C WebRTC section 6.1).
                await signalling.UntilAsync(() => sip.NegotiationNeeded > sipNegotiationNeeded,
                    () => "SIPSorcery didn't fire negotiationneeded for a data channel added to an audio call.", 3000);
            }

            var second = await signalling.NegotiateAsync(reofferer);

            AssertMLinesKept(first, second);
            Assert.Equal(new[] { "audio", "application" }, second.AnswerView.Sections.Select(s => s.Kind));
            Assert.False(second.AnswerView.Sections[1].Rejected, $"The answer rejected the data channel:\n{second.AnswerView}");

            Browser.WaitForChannel("late");
            await signalling.UntilAsync(() => sip.Channel("late")?.readyState == RTCDataChannelState.open,
                () => $"SIPSorcery's data channel is {sip.Channel("late")?.readyState.ToString() ?? "not announced"}.");
            Browser.Send("late", "ping");
            sip.Channel("late")!.send("pong");
            await signalling.UntilAsync(() => sip.Messages("late").Contains("ping") && Browser.Messages("late").Contains("pong"),
                () => $"SIPSorcery received [{string.Join(", ", sip.Messages("late"))}], the browser [{string.Join(", ", Browser.Messages("late"))}].");
            await ExpectMediaAsync(sip, "audio");
        }

        /// <summary>
        /// Both sides open a data channel on an audio call, and the browser's re-offer, with its new
        /// m=application line, comes before SIPSorcery's: SIPSorcery's channel, waiting for an exchange
        /// with one, opens once it has answered, as the browser's does.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task AddDataChannelOnBothSides(Side initial)
        {
            var (sip, signalling, first) = await AudioCallAsync(initial);

            await sip.CreateDataChannelAsync("sip");
            Browser.CreateDataChannel("browser");

            var second = await signalling.NegotiateAsync(Side.Browser);

            AssertMLinesKept(first, second);
            Assert.Equal(new[] { "audio", "application" }, second.AnswerView.Sections.Select(s => s.Kind));
            Assert.False(second.AnswerView.Sections[1].Rejected, $"The answer rejected the data channel:\n{second.AnswerView}");

            foreach (var label in new[] { "sip", "browser" })
            {
                Browser.WaitForChannel(label);
                await signalling.UntilAsync(() => sip.Channel(label)?.readyState == RTCDataChannelState.open,
                    () => $"SIPSorcery's data channel {label} is {sip.Channel(label)?.readyState.ToString() ?? "not announced"}.");
                Browser.Send(label, $"ping {label}");
                sip.Channel(label)!.send($"pong {label}");
                await signalling.UntilAsync(() => sip.Messages(label).Contains($"ping {label}") && Browser.Messages(label).Contains($"pong {label}"),
                    () => $"On {label} SIPSorcery received [{string.Join(", ", sip.Messages(label))}], the browser [{string.Join(", ", Browser.Messages(label))}].");
            }
            await ExpectMediaAsync(sip, "audio");
            Assert.Equal(RTCSignalingState.stable, sip.Pc.signalingState);
        }

        /// <summary>
        /// The re-offerer stops sending video. Its m-line stays, in place and with its mid (RFC 3264
        /// section 8), now receive only (W3C removeTrack); the other side goes on sending video.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser, Side.Browser)]
        [InlineData(Side.Browser, Side.Sipsorcery)]
        [InlineData(Side.Sipsorcery, Side.Sipsorcery)]
        [InlineData(Side.Sipsorcery, Side.Browser)]
        public async Task RemoveVideo(Side initial, Side reofferer)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            int browserVideo = Browser.AddVideo();
            sip.AddAudio();
            var sipVideo = sip.AddVideo();
            var first = await signalling.NegotiateAsync(initial);
            await signalling.WaitConnectedAsync();
            await ExpectMediaAsync(sip, "video");

            if (reofferer == Side.Browser)
            {
                Browser.RemoveTrack(browserVideo);
            }
            else
            {
                Assert.True(sip.Pc.removeTrack(sipVideo), "SIPSorcery's removeTrack didn't find the video track.");
            }

            var second = await signalling.NegotiateAsync(reofferer);

            AssertMLinesKept(first, second);
            var offeredVideo = second.OfferView.Sections[1];
            var answeredVideo = second.AnswerView.Sections[1];
            Assert.False(offeredVideo.Rejected, $"Removing a track rejected its m-line:\n{second.OfferView}");
            Assert.Equal("recvonly", offeredVideo.Direction);
            Assert.Equal("sendonly", answeredVideo.Direction);

            bool removerIsBrowser = reofferer == Side.Browser;
            await ExpectNoMediaAsync(sip, "video", toBrowser: !removerIsBrowser, fromBrowser: removerIsBrowser);
            await ExpectMediaAsync(sip, "video", toBrowser: removerIsBrowser, fromBrowser: !removerIsBrowser);
            await ExpectMediaAsync(sip, "audio");
        }

        /// <summary>
        /// Hold and resume by direction (RFC 3264 section 8.4): sendonly, answered recvonly, so only the
        /// side holding sends; then inactive, so neither does; then sendrecv again.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser, Side.Browser)]
        [InlineData(Side.Browser, Side.Sipsorcery)]
        [InlineData(Side.Sipsorcery, Side.Sipsorcery)]
        [InlineData(Side.Sipsorcery, Side.Browser)]
        public async Task HoldAndResume(Side initial, Side reofferer)
        {
            var (sip, signalling, _) = await AudioCallAsync(initial);
            bool holderIsBrowser = reofferer == Side.Browser;

            void SetDirection(string direction, MediaStreamStatusEnum status)
            {
                if (holderIsBrowser)
                {
                    Browser.SetDirection(BrowserMid("audio"), direction);
                }
                else
                {
                    sip.Pc.SetMediaStreamStatus(SDPMediaTypesEnum.audio, status);
                }
            }

            SetDirection("sendonly", MediaStreamStatusEnum.SendOnly);
            var hold = await signalling.NegotiateAsync(reofferer);
            Assert.Equal("sendonly", hold.OfferView.Sections[0].Direction);
            Assert.Equal("recvonly", hold.AnswerView.Sections[0].Direction);
            await ExpectNoMediaAsync(sip, "audio", toBrowser: holderIsBrowser, fromBrowser: !holderIsBrowser);
            await ExpectMediaAsync(sip, "audio", toBrowser: !holderIsBrowser, fromBrowser: holderIsBrowser);

            SetDirection("inactive", MediaStreamStatusEnum.Inactive);
            var inactive = await signalling.NegotiateAsync(reofferer);
            Assert.Equal("inactive", inactive.OfferView.Sections[0].Direction);
            Assert.Equal("inactive", inactive.AnswerView.Sections[0].Direction);
            await ExpectNoMediaAsync(sip, "audio", toBrowser: true, fromBrowser: true);

            SetDirection("sendrecv", MediaStreamStatusEnum.SendRecv);
            var resume = await signalling.NegotiateAsync(reofferer);
            Assert.Equal("sendrecv", resume.OfferView.Sections[0].Direction);
            Assert.Equal("sendrecv", resume.AnswerView.Sections[0].Direction);
            await ExpectMediaAsync(sip, "audio");
            AssertPayloadTypesStable(signalling);
        }

        /// <summary>
        /// A re-offer that changes nothing: the same m-lines, mids, directions and payload types come
        /// back, and media and the data channel carry on.
        /// </summary>
        [Theory]
        [MemberData(nameof(Pairings))]
        public async Task ReofferWithNoChanges(Side initial, Side reofferer)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            Browser.AddVideo();
            sip.AddAudio();
            sip.AddVideo();
            if (initial == Side.Browser)
            {
                Browser.CreateDataChannel("dc");
            }
            else
            {
                await sip.CreateDataChannelAsync("dc");
            }
            var first = await signalling.NegotiateAsync(initial);
            await signalling.WaitConnectedAsync();
            Browser.WaitForChannel("dc");

            var second = await signalling.NegotiateAsync(reofferer);

            AssertMLinesKept(first, second);
            Assert.Equal(first.AnswerView.Sections.Select(s => (s.Kind, s.Mid, s.Rejected)),
                second.AnswerView.Sections.Select(s => (s.Kind, s.Mid, s.Rejected)));
            // Directions of the media lines: an m=application line's (Firefox writes one) means nothing.
            Assert.Equal(first.AnswerView.Sections.Where(s => s.Kind != "application").Select(s => s.Direction),
                second.AnswerView.Sections.Where(s => s.Kind != "application").Select(s => s.Direction));
            AssertPayloadTypesStable(signalling);

            await ExpectMediaAsync(sip, "audio");
            await ExpectMediaAsync(sip, "video");
            Browser.Send("dc", "still here");
            await signalling.UntilAsync(() => sip.Messages("dc").Contains("still here"),
                () => $"SIPSorcery received [{string.Join(", ", sip.Messages("dc"))}] on the data channel.");
        }

        /// <summary>
        /// The browser stops its video transceiver (W3C stop()). Its next offer rejects that m-line with
        /// port 0, SIPSorcery's answer does too (RFC 3264 section 8.2), and audio carries on.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task StopVideoTransceiver(Side initial)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            Browser.AddVideo();
            sip.AddAudio();
            sip.AddVideo();
            var first = await signalling.NegotiateAsync(initial);
            await signalling.WaitConnectedAsync();
            await ExpectMediaAsync(sip, "video");

            Browser.StopTransceiver(BrowserMid("video"));
            var second = await signalling.NegotiateAsync(Side.Browser);

            Assert.Equal(2, second.OfferView.Sections.Count);
            Assert.True(second.OfferView.Sections[1].Rejected, $"The browser's offer kept the stopped m-line:\n{second.OfferView}");
            Assert.True(second.AnswerView.Sections[1].Rejected, $"SIPSorcery's answer accepted a rejected m-line:\n{second.AnswerView}");
            Assert.False(second.AnswerView.Sections[0].Rejected);

            await ExpectNoMediaAsync(sip, "video", toBrowser: true, fromBrowser: true);
            await ExpectMediaAsync(sip, "audio");
        }

        /// <summary>
        /// After the browser stops its video transceiver, a new video track may take the rejected
        /// m-line's place with a new mid (RFC 9429 section 5.2.2), which Chrome does. SIPSorcery has
        /// to answer the reused m-line as the new stream it is.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task VideoAfterStoppedTransceiver(Side initial)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            Browser.AddVideo();
            sip.AddAudio();
            sip.AddVideo();
            await signalling.NegotiateAsync(initial);
            await signalling.WaitConnectedAsync();

            Browser.StopTransceiver(BrowserMid("video"));
            await signalling.NegotiateAsync(Side.Browser);

            Browser.AddVideo();
            var third = await signalling.NegotiateAsync(Side.Browser);

            var offeredVideo = third.OfferView.Sections.Where(s => s.Kind == "video" && !s.Rejected).ToList();
            Assert.Single(offeredVideo);
            var answered = third.AnswerView.Sections[offeredVideo[0].Index];
            Assert.False(answered.Rejected, $"SIPSorcery rejected the new video m-line:\n{third.AnswerView}");
            Assert.Equal(offeredVideo[0].Mid, answered.Mid);

            await ExpectMediaAsync(sip, "video", toBrowser: false, fromBrowser: true);
            await ExpectMediaAsync(sip, "audio");
        }

        // Audio is the first m-line in the tests below, so the browser's ICE and DTLS transport, which the others are
        // bundled on, is its: with audio stopped the browser closes that one and makes another, and SIPSorcery has to
        // connect to it. It used to take the old one's DTLS close_notify for the browser closing, and closed.

        /// <summary>
        /// The browser stops its audio, offers, then adds audio again and offers. Without a wait between, the
        /// second change of transport comes while the first is still connecting.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser, true)]
        [InlineData(Side.Browser, false)]
        [InlineData(Side.Sipsorcery, true)]
        [InlineData(Side.Sipsorcery, false)]
        public async Task AudioAfterStoppedFirstTransceiver(Side initial, bool waitBetween)
        {
            var (sip, signalling, _) = await AudioCallAsync(initial, video: true);

            Browser.StopTransceiver(BrowserMid("audio"));
            var second = await signalling.NegotiateAsync(Side.Browser);
            Assert.True(second.OfferView.Sections[0].Rejected, $"The browser's offer hasn't stopped the audio:\n{second.OfferView}");
            Assert.DoesNotContain(second.OfferView.Sections[0].Mid, second.AnswerView.BundleMids);

            if (waitBetween)
            {
                await ExpectMediaAsync(sip, "video");
            }

            Browser.AddAudio();
            var third = await signalling.NegotiateAsync(Side.Browser);
            var offeredAudio = Assert.Single(third.OfferView.Sections, s => s.Kind == "audio" && !s.Rejected);
            Assert.False(third.AnswerView.Sections[offeredAudio.Index].Rejected, $"SIPSorcery rejected the new audio m-line:\n{third.AnswerView}");

            await ExpectMediaAsync(sip, "audio", toBrowser: false, fromBrowser: true);
            await ExpectMediaAsync(sip, "video");
            Assert.Equal(RTCPeerConnectionState.connected, sip.Pc.connectionState);
            Assert.Equal("connected", Browser.State().ConnectionState);
        }

        /// <summary>
        /// The browser stops its audio and adds another before it offers, twice over.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task FirstTransceiverStoppedAndAnotherAddedInOneOffer(Side initial)
        {
            var (sip, signalling, _) = await AudioCallAsync(initial, video: true);

            for (int i = 0; i < 2; i++)
            {
                Browser.StopTransceiver(BrowserMid("audio"));
                Browser.AddAudio();
                await signalling.NegotiateAsync(Side.Browser);

                await ExpectMediaAsync(sip, "audio", toBrowser: false, fromBrowser: true);
                await ExpectMediaAsync(sip, "video");
                Assert.Equal(RTCPeerConnectionState.connected, sip.Pc.connectionState);
            }
        }

        /// <summary>
        /// Chrome's data channels stay open when its transport changes. It aborts the SCTP association and starts another
        /// over the new transport, and SIPSorcery's stay open too. Firefox closes its own.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task DataChannelWithFirstTransceiverStopped(Side initial)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            sip.AddAudio();
            Browser.CreateDataChannel("dc");
            if (initial == Side.Sipsorcery)
            {
                await sip.CreateDataChannelAsync("ours");
            }
            await signalling.NegotiateAsync(initial);
            await signalling.WaitConnectedAsync();
            Browser.WaitForChannel("dc");
            await signalling.UntilAsync(() => sip.Channel("dc")?.readyState == RTCDataChannelState.open, () => "SIPSorcery's data channel didn't open.");

            Browser.StopTransceiver(BrowserMid("audio"));
            await signalling.NegotiateAsync(Side.Browser);
            await signalling.UntilAsync(() => sip.Pc.connectionState == RTCPeerConnectionState.connected && Browser.State().ConnectionState == "connected",
                () => $"The browser is {Browser.State().ConnectionState}, SIPSorcery {sip.Pc.connectionState}.");

            if (Kind == BrowserKind.Firefox)
            {
                return;
            }

            Browser.Send("dc", "from the browser");
            sip.Channel("dc")!.send("from SIPSorcery");
            await signalling.UntilAsync(() => sip.Messages("dc").Contains("from the browser") && Browser.Messages("dc").Contains("from SIPSorcery"),
                () => $"SIPSorcery received [{string.Join(", ", sip.Messages("dc"))}], the browser [{string.Join(", ", Browser.Messages("dc"))}].");
        }
    }
}
