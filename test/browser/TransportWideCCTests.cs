//-----------------------------------------------------------------------------
// Filename: TransportWideCCTests.cs
//
// Description: Transport-wide congestion control feedback between a browser
// and SIPSorcery (draft-holmer-rmcat-transport-wide-cc-extensions-01, issue
// #381). The browser's bandwidth estimate for what it sends SIPSorcery climbs
// as fast as SIPSorcery's feedback lets it, and the browser's feedback on what
// SIPSorcery sends reaches SIPSorcery and is read.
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
            var (sip, signalling) = Connect();
            Browser.AddNoiseVideo(640, 480);
            sip.AddVideo();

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

        private static string Kbps(double? bitsPerSecond) => bitsPerSecond == null ? "none" : $"{bitsPerSecond / 1000:F0} kbit/s";
    }
}
