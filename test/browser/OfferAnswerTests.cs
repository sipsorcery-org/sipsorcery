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
// 13 Dec 2026	Claude Code - Opus 5.5	An audio and video offer to an audio-only peer.
// 20 Dec 2026	Claude Code - Opus 5.5	The audio-only peer answers video recvonly and gets ontrack.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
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
        /// The browser closes its peer connection, which sends an SCTP ABORT (W3C WebRTC section 4.4.2). SIPSorcery's
        /// SCTP transport closes, and its data channel gets an error with the "sctp-failure" detail and closes (W3C
        /// WebRTC sections 6.1.2 and 6.2.5). It used to stay open.
        /// </summary>
        [Fact]
        public async Task BrowserClosingClosesTheDataChannel()
        {
            var (sip, signalling) = Connect();
            await sip.CreateDataChannelAsync("data");
            await signalling.NegotiateAsync(Side.Sipsorcery);
            await signalling.WaitConnectedAsync();
            await ExpectMessagesAsync(sip, signalling, "data");

            var channel = sip.Channel("data")!;
            string? error = null;
            channel.onerror += e => error = e;

            Browser.Close();

            await signalling.UntilAsync(() => channel.readyState == RTCDataChannelState.closed,
                () => $"SIPSorcery's data channel is {channel.readyState}, its SCTP transport {sip.Pc.sctp.state}.");
            Assert.Equal(RTCSctpTransportState.Closed, sip.Pc.sctp.state);
            Assert.NotNull(error);
            Assert.StartsWith("sctp-failure", error);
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

        /// <summary>
        /// The browser offers audio and video to a SIPSorcery peer with only audio. SIPSorcery has no track
        /// for the video m-line, so it answers it recvonly, as the transceiver W3C WebRTC creates for it
        /// (section 4.4.1.4), raises ontrack for it, and the browser takes that answer: every rtx left in it
        /// retransmits a format of the m-line (RFC 4588 section 8.1). Chrome used to refuse it, as it kept the
        /// rtx for the RED it dropped. Audio flows both ways, and the browser's video reaches SIPSorcery.
        /// </summary>
        [Fact]
        public async Task AudioVideoOfferToAudioOnlyPeer()
        {
            var (sip, signalling) = Connect();
            Browser.AddAudio();
            Browser.AddVideo();
            sip.AddAudio();

            var exchange = await signalling.NegotiateAsync(Side.Browser);
            await signalling.WaitConnectedAsync();

            var answer = exchange.AnswerView;
            Assert.Equal(new[] { "audio", "video" }, answer.Sections.Select(s => s.Kind));
            Assert.False(answer.Sections[0].Rejected, $"The answer rejected audio:\n{answer}");
            var video = answer.Sections[1];
            Assert.False(video.Rejected, $"The answer rejected video:\n{answer}");
            Assert.Equal("recvonly", video.Direction);
            foreach (var (rtx, apt) in RtxAssociations(video))
            {
                Assert.True(apt != null && video.Formats.Contains(apt), $"rtx {rtx} retransmits {apt ?? "nothing"}, which isn't on the m-line:\n{answer}");
            }

            Assert.Equal(new[] { SDPMediaTypesEnum.audio, SDPMediaTypesEnum.video }, sip.TrackEvents.Select(e => e.transceiver.kind));

            await ExpectMediaAsync(sip, "audio");
            await ExpectMediaAsync(sip, "video", toBrowser: false);
        }

        /// <summary>Each rtx payload type of an m= section, with the payload type its apt names.</summary>
        private static IEnumerable<(string Rtx, string? Apt)> RtxAssociations(SdpSection section)
        {
            foreach (var (pt, rtpmap) in section.Rtpmaps.Where(kv => kv.Value.StartsWith("rtx/", System.StringComparison.OrdinalIgnoreCase)))
            {
                var fmtp = section.Lines.FirstOrDefault(l => l.StartsWith($"a=fmtp:{pt} ", System.StringComparison.Ordinal));
                var apt = fmtp?.Substring(fmtp.IndexOf(' ') + 1).Split(';').Select(p => p.Trim())
                    .FirstOrDefault(p => p.StartsWith("apt=", System.StringComparison.OrdinalIgnoreCase))?.Substring(4);
                yield return (pt, apt);
            }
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
