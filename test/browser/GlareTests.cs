//-----------------------------------------------------------------------------
// Filename: GlareTests.cs
//
// Description: Offers crossing (glare) and rollback between a browser and
// SIPSorcery's RTCPeerConnection.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 12 Dec 2026	Aaron Clauson	Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Threading.Tasks;
using SIPSorcery.Net;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// Glare as the W3C "perfect negotiation" pattern handles it: both sides make an offer at once;
    /// the polite one takes the other's, which rolls its own back (W3C WebRTC section 4.4.1.5), and
    /// answers it; the impolite one ignores the offer it got.
    /// </summary>
    public class GlareTests : BrowserTestBase
    {
        public GlareTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        private async Task<(SipPeer Sip, Signalling Signalling)> AudioCallAsync()
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            sip.AddAudio();
            await signalling.NegotiateAsync(Side.Browser);
            await signalling.WaitConnectedAsync();
            await ExpectMediaAsync(sip, "audio");
            return (sip, signalling);
        }

        /// <summary>
        /// Both add video and offer it at once. The polite side applies the other's offer over its own,
        /// which W3C rolls back for it, and answers; video then flows both ways, each side's track
        /// taking the one m-line.
        /// </summary>
        [Theory]
        [InlineData(Side.Sipsorcery)]
        [InlineData(Side.Browser)]
        public async Task BothOfferVideo(Side polite)
        {
            var (sip, signalling) = await AudioCallAsync();
            Browser.AddVideo();
            sip.AddVideo();

            var browserOffer = Browser.SetLocal(Browser.CreateOffer());
            signalling.LogDescription(Side.Browser, browserOffer);
            var sipOffer = sip.CreateOffer();
            signalling.LogDescription(Side.Sipsorcery, sipOffer);
            await sip.SetLocalAsync(sipOffer);
            Assert.Equal(RTCSignalingState.have_local_offer, sip.Pc.signalingState);

            if (polite == Side.Sipsorcery)
            {
                // The browser's offer arrives while SIPSorcery has its own outstanding.
                var result = sip.Pc.setRemoteDescription(browserOffer);
                Assert.True(result == SetDescriptionResultEnum.OK,
                    $"SIPSorcery refused a remote offer while its own was outstanding: {result} (W3C WebRTC 4.4.1.5 rolls the local offer back).");
                Assert.Equal(RTCSignalingState.have_remote_offer, sip.Pc.signalingState);
                var answer = sip.CreateAnswer();
                signalling.LogDescription(Side.Sipsorcery, answer);
                await sip.SetLocalAsync(answer);
                Browser.SetRemote(answer);
                signalling.Record(new Exchange(Side.Browser, browserOffer, answer));
            }
            else
            {
                Browser.SetRemote(sipOffer);
                Assert.Equal("have-remote-offer", Browser.State().SignalingState);
                var answer = Browser.SetLocal(Browser.CreateAnswer());
                signalling.LogDescription(Side.Browser, answer);
                sip.SetRemote(answer);
                signalling.Record(new Exchange(Side.Sipsorcery, sipOffer, answer));
            }

            Assert.Equal("stable", Browser.State().SignalingState);
            Assert.Equal(RTCSignalingState.stable, sip.Pc.signalingState);
            await ExpectMediaAsync(sip, "video");
            await ExpectMediaAsync(sip, "audio");
            AssertPayloadTypesStable(signalling);
        }

        /// <summary>
        /// SIPSorcery withdraws an offer with a rollback (RFC 9429 section 5.7) and is back where it was:
        /// it answers the browser's next offer, and its own change still goes in a later one.
        /// </summary>
        [Fact]
        public async Task RollbackOwnOffer()
        {
            var (sip, signalling) = await AudioCallAsync();
            sip.AddVideo();

            var withdrawn = sip.CreateOffer();
            await sip.SetLocalAsync(withdrawn);
            Assert.Equal(RTCSignalingState.have_local_offer, sip.Pc.signalingState);
            await sip.SetLocalAsync(new RTCSessionDescriptionInit { type = RTCSdpType.rollback });
            Assert.Equal(RTCSignalingState.stable, sip.Pc.signalingState);

            await signalling.NegotiateAsync(Side.Browser);
            await ExpectMediaAsync(sip, "audio");

            Browser.AddVideo();
            var video = await signalling.NegotiateAsync(Side.Sipsorcery);
            Assert.Equal(new[] { "audio", "video" }, System.Linq.Enumerable.Select(video.AnswerView.Sections, s => s.Kind));
            await ExpectMediaAsync(sip, "video");
        }
    }
}
