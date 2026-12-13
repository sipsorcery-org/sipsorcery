//-----------------------------------------------------------------------------
// Filename: OfferAnswerTests.cs
//
// Description: First offer/answer exchanges between a browser and SIPSorcery's
// RTCPeerConnection, with each side as the offerer.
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

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SIPSorcery.Net;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    public class OfferAnswerTests : BrowserTestBase
    {
        public OfferAnswerTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        /// <summary>
        /// Audio only. The answer has one m-line for the offer's one, with a DTLS role decided (RFC 8842
        /// section 5.3: an answer is active or passive, never actpass), and audio flows both ways.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task Audio(Side offerer)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            sip.AddAudio();

            var exchange = await signalling.NegotiateAsync(offerer);
            await signalling.WaitConnectedAsync();

            var answer = exchange.AnswerView;
            Assert.Equal(exchange.OfferView.Sections.Count, answer.Sections.Count);
            Assert.Contains(answer.Sections[0].Setup, new[] { "active", "passive" });
            Assert.False(answer.Sections[0].Rejected);

            await ExpectMediaAsync(sip, "audio");
        }

        /// <summary>
        /// Audio, video and a data channel, bundled on one transport. Media flows both ways on both
        /// m-lines and a message crosses the data channel each way.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task AudioVideoAndDataChannel(Side offerer)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            Browser.AddVideo();
            sip.AddAudio();
            sip.AddVideo();
            if (offerer == Side.Browser)
            {
                Browser.CreateDataChannel("chat");
            }
            else
            {
                await sip.CreateDataChannelAsync("chat");
            }

            var exchange = await signalling.NegotiateAsync(offerer);
            await signalling.WaitConnectedAsync();

            var answer = exchange.AnswerView;
            Assert.Equal(new[] { "audio", "video", "application" }, answer.Sections.Select(s => s.Kind));
            Assert.All(answer.Sections, s => Assert.False(s.Rejected, $"The answer rejected {s.Kind}."));
            Assert.Equal(exchange.OfferView.Sections.Select(s => s.Mid), answer.Sections.Select(s => s.Mid));
            Assert.Equal(answer.Sections.Select(s => s.Mid), answer.BundleMids);

            await ExpectMediaAsync(sip, "audio");
            await ExpectMediaAsync(sip, "video");
            await ExpectMessagesAsync(sip, signalling, "chat");
        }

        /// <summary>A data channel and nothing else.</summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task DataChannelOnly(Side offerer)
        {
            var (sip, signalling) = Connect();
            if (offerer == Side.Browser)
            {
                Browser.CreateDataChannel("data");
            }
            else
            {
                await sip.CreateDataChannelAsync("data");
            }

            var exchange = await signalling.NegotiateAsync(offerer);
            await signalling.WaitConnectedAsync();

            Assert.Equal("application", Assert.Single(exchange.AnswerView.Sections).Kind);
            await ExpectMessagesAsync(sip, signalling, "data");
        }

        /// <summary>
        /// A video m-line the answerer has no codec for is rejected with port 0 (RFC 3264 section 6,
        /// RFC 9429 section 5.3.1) and the call goes on with audio. The browser's offer is limited to
        /// VP8 against SIPSorcery's H264; SIPSorcery's offers only H263, which browsers don't have.
        /// </summary>
        [Theory]
        [InlineData(Side.Browser)]
        [InlineData(Side.Sipsorcery)]
        public async Task VideoWithNoCommonCodecIsRejected(Side offerer)
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            sip.AddAudio();
            if (offerer == Side.Browser)
            {
                Browser.AddVideo("video/VP8");
                sip.AddVideo(new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 100, "H264", 90000, 1, "packetization-mode=1;profile-level-id=42e01f")
                });
            }
            else
            {
                sip.AddVideo(new List<SDPAudioVideoMediaFormat>
                {
                    new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 34, "H263", 90000)
                });
            }

            var exchange = await signalling.NegotiateAsync(offerer);
            await signalling.WaitConnectedAsync();

            var answer = exchange.AnswerView;
            Assert.Equal(2, answer.Sections.Count);
            Assert.False(answer.Sections[0].Rejected, "The answer rejected audio.");
            Assert.True(answer.Sections[1].Rejected, $"The answer accepted video with no common codec:\n{answer}");

            await ExpectMediaAsync(sip, "audio");
        }

        protected async Task ExpectMessagesAsync(SipPeer sip, Signalling signalling, string label)
        {
            Browser.WaitForChannel(label);
            await signalling.UntilAsync(() => sip.Channel(label)?.readyState == RTCDataChannelState.open,
                () => $"SIPSorcery's data channel {label} is {sip.Channel(label)?.readyState.ToString() ?? "not announced"}.");

            Browser.Send(label, "from the browser");
            sip.Channel(label)!.send("from SIPSorcery");

            await signalling.UntilAsync(
                () => sip.Messages(label).Contains("from the browser") && Browser.Messages(label).Contains("from SIPSorcery"),
                () => $"SIPSorcery received [{string.Join(", ", sip.Messages(label))}], the browser [{string.Join(", ", Browser.Messages(label))}].");
        }
    }
}
