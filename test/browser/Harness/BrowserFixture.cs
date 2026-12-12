//-----------------------------------------------------------------------------
// Filename: BrowserFixture.cs
//
// Description: The browser session the tests share, and the base class that
// gives each test a fresh page and a SIPSorcery peer connection.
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

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using OpenQA.Selenium;
using Serilog;
using Serilog.Extensions.Logging;
using SIPSorcery.Net;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    /// <summary>
    /// One browser for the whole run: starting one takes seconds, and Safari allows only one
    /// automation session at a time. Each test loads the page afresh.
    /// </summary>
    public sealed class BrowserFixture : IDisposable
    {
        public BrowserKind Kind { get; }
        public IWebDriver Driver { get; private set; }
        public PageServer Server { get; }

        public BrowserFixture()
        {
            Kind = BrowserFactory.FromEnvironment();
            Server = new PageServer();
            Driver = Start();
        }

        private IWebDriver Start()
        {
            var driver = BrowserFactory.Create(Kind);
            driver.Manage().Timeouts().AsynchronousJavaScript = TimeSpan.FromSeconds(60);
            driver.Manage().Timeouts().PageLoad = TimeSpan.FromSeconds(30);
            return driver;
        }

        private int _pageCount;

        /// <summary>
        /// Whether each test gets a browser of its own. Safari does by default: on GitHub's macOS
        /// runner it kept Web Audio suspended on every page after a session's first, and with a
        /// session per test it ran until its window lost focus (see BringSafariToFront).
        /// SIPSORCERY_BROWSER_PER_TEST set to 1 or 0 overrides it for any browser.
        /// </summary>
        private bool BrowserPerTest => Environment.GetEnvironmentVariable(BrowserFactory.PER_TEST_ENV) switch
        {
            "1" => true,
            "0" => false,
            _ => Kind == BrowserKind.Safari
        };

        public BrowserPeer OpenPage()
        {
            if (_pageCount > 0 && BrowserPerTest)
            {
                Driver.Quit();
                Driver = Start();
            }
            Driver.Navigate().GoToUrl($"{Server.Url}?page={++_pageCount}");
            if (Kind == BrowserKind.Safari && OperatingSystem.IsMacOS())
            {
                BringSafariToFront();
            }
            // A user gesture, for the browsers that keep Web Audio suspended without one.
            Driver.FindElement(By.Id("start")).Click();
            var page = new BrowserPeer(Driver);
            if (Kind == BrowserKind.Firefox)
            {
                page.HoldMicrophone();
            }
            return page;
        }

        /// <summary>
        /// Makes Safari the active app. On GitHub's macOS runner a macOS prompt (may the runner's
        /// agent find devices on local networks?) takes the focus part way through a run, and
        /// without it every page's Web Audio stayed suspended despite the start click.
        /// </summary>
        private static void BringSafariToFront()
        {
            using var open = Process.Start(new ProcessStartInfo("open", "-a Safari") { UseShellExecute = false });
            open?.WaitForExit(5000);
        }

        public void Dispose()
        {
            try
            {
                Driver.Quit();
            }
            finally
            {
                Server.Dispose();
            }
        }
    }

    [CollectionDefinition(Name)]
    public sealed class BrowserCollection : ICollectionFixture<BrowserFixture>
    {
        public const string Name = "browser";
    }

    /// <summary>
    /// Gives each test the page's peer connection, a SIPSorcery one and the signalling between them,
    /// and writes both sides' events to the test's output at the end, for when it fails.
    /// </summary>
    [Collection(BrowserCollection.Name)]
    public abstract class BrowserTestBase : IDisposable
    {
        public const string LOG_LEVEL_ENV = "SIPSORCERY_BROWSER_TEST_LOG";

        protected BrowserFixture Fixture { get; }
        protected ITestOutputHelper Output { get; }
        protected Microsoft.Extensions.Logging.ILogger Logger { get; }
        protected BrowserPeer Browser { get; }
        protected BrowserKind Kind => Fixture.Kind;

        private readonly List<SipPeer> _sipPeers = new List<SipPeer>();
        private Signalling? _signalling;

        protected BrowserTestBase(BrowserFixture fixture, ITestOutputHelper output)
        {
            Fixture = fixture;
            Output = output;
            Logger = InitLogging(output);
            Browser = fixture.OpenPage();
        }

        private static Microsoft.Extensions.Logging.ILogger InitLogging(ITestOutputHelper output)
        {
            var level = Enum.TryParse<Serilog.Events.LogEventLevel>(Environment.GetEnvironmentVariable(LOG_LEVEL_ENV), true, out var parsed)
                ? parsed : Serilog.Events.LogEventLevel.Debug;
            var serilog = new LoggerConfiguration()
                .MinimumLevel.Is(level)
                .WriteTo.TestOutput(output, outputTemplate: "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();
            var factory = new SerilogLoggerFactory(serilog);
            SIPSorcery.LogFactory.Set(factory);
            return factory.CreateLogger("browser-test");
        }

        /// <summary>The SIPSorcery peer connection and the browser's, created with the given configurations.</summary>
        protected (SipPeer Sip, Signalling Signalling) Connect(RTCConfiguration? sipConfiguration = null, object? browserConfiguration = null)
        {
            Browser.Create(browserConfiguration);
            var sip = new SipPeer(sipConfiguration, Logger);
            _sipPeers.Add(sip);
            _signalling = new Signalling(Browser, sip, Logger);
            return (sip, _signalling);
        }

        /// <summary>RTP packets the browser has received and sent, over every transceiver of a kind.</summary>
        protected (long Received, long Sent) BrowserRtp(string kind)
        {
            var rtp = Browser.Rtp().Where(r => r.Kind == kind).ToList();
            return (rtp.Sum(r => r.Received), rtp.Sum(r => r.Sent));
        }

        /// <summary>
        /// Waits for media of a kind to flow both ways: the browser receiving SIPSorcery's, and SIPSorcery
        /// the browser's. <paramref name="fromBrowser"/> and <paramref name="toBrowser"/> pick the directions.
        /// </summary>
        protected async Task ExpectMediaAsync(SipPeer sip, string kind, bool toBrowser = true, bool fromBrowser = true, int timeoutMs = 10000)
        {
            var mediaType = ToMediaType(kind);
            long browserStart = BrowserRtp(kind).Received;
            int sipStart = sip.RtpReceived(mediaType);
            int wanted = kind == "audio" ? 10 : 3;

            await _signalling!.UntilAsync(
                () => (!toBrowser || BrowserRtp(kind).Received - browserStart >= wanted)
                   && (!fromBrowser || sip.RtpReceived(mediaType) - sipStart >= wanted),
                () => $"{kind} RTP: the browser received {BrowserRtp(kind).Received - browserStart} new packets{(toBrowser ? "" : " (not expected)")}, " +
                      $"SIPSorcery {sip.RtpReceived(mediaType) - sipStart}{(fromBrowser ? "" : " (not expected)")}; wanted {wanted} each way.",
                timeoutMs).ConfigureAwait(false);
        }

        /// <summary>
        /// Checks that media of a kind has stopped in a direction: once in-flight packets have had time
        /// to arrive, no more than a couple more in the next second and a half.
        /// </summary>
        protected async Task ExpectNoMediaAsync(SipPeer sip, string kind, bool toBrowser, bool fromBrowser)
        {
            var mediaType = ToMediaType(kind);
            await _signalling!.RunAsync(500).ConfigureAwait(false);
            long browserStart = BrowserRtp(kind).Received;
            int sipStart = sip.RtpReceived(mediaType);
            await _signalling.RunAsync(1500).ConfigureAwait(false);
            long toBrowserCount = BrowserRtp(kind).Received - browserStart;
            int fromBrowserCount = sip.RtpReceived(mediaType) - sipStart;

            if (toBrowser)
            {
                Assert.True(toBrowserCount <= 2, $"SIPSorcery went on sending {kind}: the browser received {toBrowserCount} packets in 1.5 s.");
            }
            if (fromBrowser)
            {
                Assert.True(fromBrowserCount <= 2, $"The browser went on sending {kind}: SIPSorcery received {fromBrowserCount} packets in 1.5 s.");
            }
        }

        /// <summary>
        /// RFC 3264 section 8.3.2: a payload type number keeps its codec for the whole session.
        /// Checked m-line by m-line (mid) on the descriptions SIPSorcery sent, against the mapping
        /// the last description from either side gave the number. Browsers' own descriptions aren't
        /// judged: Firefox without H264 reused, in its re-offer, a number SIPSorcery's first offer had
        /// given H264, and an answer has to follow the offer it answers.
        /// </summary>
        protected static void AssertPayloadTypesStable(Signalling signalling)
        {
            var mapped = new Dictionary<(string Mid, string PayloadType), (string Codec, string Where)>();
            int n = 0;
            foreach (var exchange in signalling.Exchanges)
            {
                n++;
                var descriptions = new[]
                {
                    (exchange.OfferView, exchange.Offerer, $"offer {n} ({exchange.Offerer})"),
                    (exchange.AnswerView, Signalling.Other(exchange.Offerer), $"answer {n} ({Signalling.Other(exchange.Offerer)})")
                };
                foreach (var (view, from, what) in descriptions)
                {
                    foreach (var section in view.Sections.Where(s => s.Mid != null && !s.Rejected))
                    {
                        foreach (var (pt, rtpmap) in section.Rtpmaps)
                        {
                            string codec = rtpmap.ToLowerInvariant();
                            if (from == Side.Sipsorcery && mapped.TryGetValue((section.Mid!, pt), out var before))
                            {
                                Assert.True(before.Codec == codec,
                                    $"Payload type {pt} on mid {section.Mid} was {before.Codec} in {before.Where} and is {codec} in {what} (RFC 3264 section 8.3.2).");
                            }
                            mapped[(section.Mid!, pt)] = (codec, what);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// RFC 3264 section 8: m-lines keep their place, and JSEP their mid, in later offers. One that
        /// was rejected may be reused for something new (RFC 9429 section 5.2.2), so those are skipped.
        /// </summary>
        protected static void AssertMLinesKept(Exchange before, Exchange after)
        {
            var previous = before.AnswerView.Sections;
            var next = after.OfferView.Sections;
            Assert.True(next.Count >= previous.Count, $"The offer has {next.Count} m-lines; the session had {previous.Count} (RFC 3264 section 8).");
            foreach (var section in previous.Where(s => !s.Rejected))
            {
                Assert.Equal(section.Kind, next[section.Index].Kind);
                Assert.Equal(section.Mid, next[section.Index].Mid);
            }
        }

        /// <summary>The mid the browser's first transceiver of a kind has.</summary>
        protected string BrowserMid(string kind) =>
            Browser.State().Transceivers.FirstOrDefault(t => t.Kind == kind && t.Mid != null)?.Mid
            ?? throw new InvalidOperationException($"The browser has no negotiated {kind} transceiver.");

        protected static SDPMediaTypesEnum ToMediaType(string kind) => kind switch
        {
            "audio" => SDPMediaTypesEnum.audio,
            "video" => SDPMediaTypesEnum.video,
            _ => throw new ArgumentException($"Not a media kind: {kind}.")
        };

        public void Dispose()
        {
            try
            {
                Output.WriteLine("---- Browser events ----");
                Output.WriteLine(Browser.Events());
                var state = Browser.State();
                Output.WriteLine($"Browser: signalling {state.SignalingState}, connection {state.ConnectionState}, ICE {state.IceConnectionState}.");
                Output.WriteLine($"Browser local description:\n{state.LocalSdp}");
                Output.WriteLine($"Browser remote description:\n{state.RemoteSdp}");
            }
            catch (Exception excp)
            {
                Output.WriteLine($"Browser state unavailable: {excp.Message}");
            }

            try
            {
                Output.WriteLine($"Browser media: {Browser.Media()}");
                Output.WriteLine("Browser RTP: " + string.Join(", ", Browser.Rtp().Select(r => $"{r.Mid} {r.Kind} received {r.Received} sent {r.Sent}")));
            }
            catch (Exception excp)
            {
                Output.WriteLine($"Browser media unavailable: {excp.Message}");
            }

            foreach (var sip in _sipPeers)
            {
                Output.WriteLine("---- SIPSorcery events ----");
                foreach (var e in sip.Events)
                {
                    Output.WriteLine(e);
                }
                sip.Dispose();
            }

            try
            {
                Browser.Close();
            }
            catch (Exception)
            {
                // The page may already be gone.
            }
        }
    }
}
