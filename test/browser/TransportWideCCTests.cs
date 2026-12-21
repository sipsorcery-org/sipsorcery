//-----------------------------------------------------------------------------
// Filename: TransportWideCCTests.cs
//
// Description: Transport-wide congestion control feedback between a browser
// and SIPSorcery (draft-holmer-rmcat-transport-wide-cc-extensions-01, issue
// #381). The browser's bandwidth estimate for what it sends SIPSorcery climbs
// as fast as SIPSorcery's feedback lets it, and the browser's feedback on what
// SIPSorcery sends reaches SIPSorcery and is read. Given a start bitrate, a
// browser sends 1080p at full resolution from the start.
//
// Author(s):
// SIPSorcery contributors
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    public class TransportWideCCTests : BrowserTestBase
    {
        private const string TRANSPORT_WIDE_CC_URI = "http://www.ietf.org/id/draft-holmer-rmcat-transport-wide-cc-extensions-01";

        public TransportWideCCTests(BrowserFixture fixture, ITestOutputHelper output) : base(fixture, output)
        {
        }

        /// <summary>
        /// The browser sends video SIPSorcery can't compress, so it sends as much as its bandwidth estimate allows,
        /// and SIPSorcery sends video back. With the transport-wide sequence number in the offer, SIPSorcery's answer
        /// agrees it, and the browser's estimate (availableOutgoingBitrate) climbs past three times where it starts
        /// within seconds: its delay-based estimate, which needs SIPSorcery's feedback, probes upwards at once.
        /// Without it, the browser has only the losses SIPSorcery's receiver reports give, and climbs 8% a second.
        /// The browser's feedback on SIPSorcery's video reaches SIPSorcery and is read in either case only if it
        /// was agreed.
        /// </summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task BrowserBandwidthEstimateClimbsWithFeedback(bool agreed)
        {
            var (sip, signalling, _, feedback) = await ConnectVideoAsync(agreed, () => Browser.AddNoiseVideo(640, 480));
            await ExpectMediaAsync(sip, "video");

            const double startEstimate = 300_000;
            var samples = new List<string>();
            double? estimate = null;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 8000)
            {
                await signalling.RunAsync(500);
                var bandwidth = Browser.Bandwidth();
                estimate = bandwidth.AvailableOutgoingBitrate;
                samples.Add($"{clock.ElapsedMilliseconds,5} ms: estimate {Kbps(estimate)}, target {Kbps(bandwidth.TargetBitrate)}, " +
                    $"sent {bandwidth.VideoBytesSent * 8 / 1000} kbit, {bandwidth.FrameWidth} wide, limited by {bandwidth.Limitation}");
                if (agreed && estimate >= 3 * startEstimate)
                {
                    break;
                }
            }
            Logger.LogInformation("The browser's bandwidth estimate, the transport-wide sequence number {Agreed}:\n{Samples}\n" +
                "Feedback from the browser: {Feedback} messages, {Received} packets reported received.",
                agreed ? "agreed" : "not agreed", string.Join("\n", samples), feedback.Count,
                feedback.Sum(f => f.PacketStatuses.Count(s => s.Status != TWCCPacketStatusType.NotReceived)));

            if (agreed)
            {
                Assert.True(feedback.Any(f => f.PacketStatuses.Any(s => s.Status != TWCCPacketStatusType.NotReceived)),
                    "No TWCC feedback from the browser on the video SIPSorcery sent.");
            }
            else
            {
                Assert.Empty(feedback);
            }

            if (estimate == null)
            {
                // Firefox gives no availableOutgoingBitrate.
                Logger.LogInformation("{Kind} gives no bandwidth estimate.", Kind);
                return;
            }

            if (agreed)
            {
                Assert.True(estimate >= 3 * startEstimate,
                    $"The browser's estimate reached only {Kbps(estimate)} in 8 s with SIPSorcery's feedback:\n{string.Join("\n", samples)}");
            }
            else
            {
                Assert.True(estimate < 3 * startEstimate,
                    $"The browser's estimate reached {Kbps(estimate)} in 8 s without SIPSorcery's feedback, so this test can't tell " +
                    $"what the feedback does:\n{string.Join("\n", samples)}");
            }
        }

        /// <summary>
        /// Issue 381: a browser sending 1080p to SIPSorcery took up to 30 s to send it at full resolution. Chrome and
        /// Edge pick their first resolution from their start bitrate, 300 kbit/s unless told otherwise, before any
        /// feedback arrives, and then step up a size at a time as their encoder's quality allows: SIPSorcery's
        /// feedback takes their bandwidth estimate up at once, but not those steps, and they took 42 s to reach 1920
        /// wide with it (docs/send-side-congestion-control.md has the measurements). An application tells them a start
        /// bitrate with x-google-start-bitrate, Chrome's own fmtp parameter, on its video format. SIPSorcery's answer
        /// carries it, and they send 1920 wide from the first frames. The feedback is agreed, as it should be with a
        /// start bitrate, so the browser can back off if the start was too high. Firefox and Safari don't know the
        /// parameter, so against them the test only logs what they send.
        /// </summary>
        [Fact]
        public async Task BrowserSendsFullResolutionAtOnceGivenAStartBitrate()
        {
            const int fullWidth = 1920;
            const string startBitrate = "x-google-start-bitrate=2500";
            var formats = new List<SDPAudioVideoMediaFormat>
            {
                new SDPAudioVideoMediaFormat(SDPMediaTypesEnum.video, 96, "VP8", 90000, 1, startBitrate)
            };
            var (sip, signalling, exchange, _) = await ConnectVideoAsync(true, () => Browser.AddMovingVideo(fullWidth, 1080, 30), formats);
            var video = exchange.AnswerView.Sections.Single(s => s.Kind == "video");
            Assert.Contains(video.Lines, l => l.StartsWith("a=fmtp:") && l.EndsWith(" " + startBitrate));
            await ExpectMediaAsync(sip, "video");

            var samples = new List<string>();
            int? width = null;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 5000 && !(width >= fullWidth))
            {
                await signalling.RunAsync(250);
                var bandwidth = Browser.Bandwidth();
                width = bandwidth.FrameWidth;
                samples.Add($"{clock.ElapsedMilliseconds,5} ms: {width} wide, estimate {Kbps(bandwidth.AvailableOutgoingBitrate)}, " +
                    $"target {Kbps(bandwidth.TargetBitrate)}, limited by {bandwidth.Limitation}");
            }
            Logger.LogInformation("The browser's 1080p video with {StartBitrate}:\n{Samples}", startBitrate, string.Join("\n", samples));

            if (Kind is not (BrowserKind.Chrome or BrowserKind.Edge))
            {
                Logger.LogInformation("{Kind} doesn't take x-google-start-bitrate, so what it sends isn't checked.", Kind);
                return;
            }
            Assert.True(width >= fullWidth,
                $"The browser sent only {width} wide in 5 s with {startBitrate}:\n{string.Join("\n", samples)}");
        }

        /// <summary>
        /// Connects SIPSorcery to the browser, which sends the video <paramref name="addBrowserVideo"/> adds while
        /// SIPSorcery sends video back, with the transport-wide sequence number taken out of the browser's offer when
        /// it isn't to be <paramref name="agreed"/>. SIPSorcery's video has the <paramref name="sipFormats"/> given, or
        /// its usual ones. Returns the offer and answer, and the TWCC feedback SIPSorcery receives as it arrives.
        /// </summary>
        private async Task<(SipPeer Sip, Signalling Signalling, Exchange Exchange, ConcurrentQueue<RTCPTWCCFeedback> Feedback)> ConnectVideoAsync(
            bool agreed, System.Action addBrowserVideo, List<SDPAudioVideoMediaFormat>? sipFormats = null)
        {
            var (sip, signalling) = Connect();
            addBrowserVideo();
            sip.AddVideo(sipFormats);

            var feedback = new ConcurrentQueue<RTCPTWCCFeedback>();
            sip.Pc.OnReceiveReport += (endPoint, media, report) =>
            {
                if (report.TWCCFeedback != null)
                {
                    feedback.Enqueue(report.TWCCFeedback);
                }
            };

            var offer = Browser.SetLocal(Browser.CreateOffer());
            Assert.Contains(TRANSPORT_WIDE_CC_URI, offer.sdp);
            if (!agreed)
            {
                offer = new RTCSessionDescriptionInit
                {
                    type = offer.type,
                    sdp = Regex.Replace(offer.sdp, @"a=extmap:\d+ " + Regex.Escape(TRANSPORT_WIDE_CC_URI) + @"\r\n", "")
                };
            }
            signalling.LogDescription(Side.Browser, offer);
            sip.SetRemote(offer);
            var answer = sip.CreateAnswer();
            signalling.LogDescription(Side.Sipsorcery, answer);
            await sip.SetLocalAsync(answer);
            Browser.SetRemote(answer);
            var exchange = signalling.Record(new Exchange(Side.Browser, offer, answer));
            await signalling.WaitConnectedAsync();

            var video = exchange.AnswerView.Sections.Single(s => s.Kind == "video");
            Assert.Equal(agreed, video.Lines.Any(l => l.StartsWith("a=extmap:") && l.EndsWith(" " + TRANSPORT_WIDE_CC_URI)));

            return (sip, signalling, exchange, feedback);
        }

        private static string Kbps(double? bitsPerSecond) => bitsPerSecond == null ? "none" : $"{bitsPerSecond / 1000:F0} kbit/s";
    }
}
