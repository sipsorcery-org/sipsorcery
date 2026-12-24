//-----------------------------------------------------------------------------
// Filename: SdpLabTests.cs
//
// Description: "sipsorcery sdp lab --browser" with a real browser as the far
// end: the inspector's details page in one window and the lab's peer page in
// another, and then its four lanes, all worked as a person would, by their
// buttons, and read from their DOM. This is the pages' only test in a browser:
// their models and report have tests of their own (test/SIPSorcery.Cli.UnitTest/
// SdpPage), as has the lab with a stand-in for the page (SdpLabFarEndTests there).
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026	Aaron Clauson	Created, for SDP inspector step 5.
// 22 Dec 2026	Aaron Clauson	Added the four lanes.
// 22 Dec 2026	Aaron Clauson	Added the packets, for step 6.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using OpenQA.Selenium;
using SIPSorcery.Cli.Commands.Sdp;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.BrowserTests
{
    [Collection(BrowserCollection.Name)]
    public sealed class SdpLabTests : IDisposable
    {
        private const string OURS = "#lab .lab-side:nth-of-type(1)";
        private const string THEIRS = "#lab .lab-side:nth-of-type(2)";

        private readonly BrowserFixture _fixture;
        private readonly ITestOutputHelper _output;
        private readonly SdpLabHost _host;
        private readonly SdpViewServer _server;
        private readonly string _harnessWindow;
        private readonly string _inspector;
        private readonly string _peer;
        private string? _lanes;

        public SdpLabTests(BrowserFixture fixture, ITestOutputHelper output)
        {
            _fixture = fixture;
            _output = output;

            // The harness's page first, which gives Safari a browser of its own.
            fixture.OpenPage();
            TestLog.Attach(output);

            _host = new SdpLabHost(log => new SdpBrowserLab(SdpProfile.Load("webrtc-av-opus"), log, true, TestLog.Factory.CreateLogger("sdp-lab")));
            _server = new SdpViewServer(FreePort(), _host, "lab.jsonl");
            _server.Start();

            _harnessWindow = Driver.CurrentWindowHandle;
            _inspector = Open(_server.Url + "details.html");
            _peer = Open(_server.Url + SdpBrowserLab.PAGE);

            if (fixture.Kind == BrowserKind.Firefox)
            {
                // For its ICE candidates, as the harness's page has one (README.md): it's by page.
                Assert.Null(((IJavaScriptExecutor)Driver).ExecuteAsyncScript(
                    "const done = arguments[0]; navigator.mediaDevices.getUserMedia({ audio: true }).then(s => { window.microphone = s; done(null); }, e => done(String(e)));"));
            }
        }

        private IWebDriver Driver => _fixture.Driver;

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        private string Open(string url)
        {
            Driver.SwitchTo().NewWindow(WindowType.Tab);
            Driver.Navigate().GoToUrl(url);
            return Driver.CurrentWindowHandle;
        }

        private object? Script(string script, params object[] args) => ((IJavaScriptExecutor)Driver).ExecuteScript(script, args);

        /// <summary>Clicks one of the lab's buttons in the page that's in front, once it's there and can be.</summary>
        private Task ClickAsync(string section, string label) => UntilAsync(
            () => Script("const b = [...document.querySelectorAll(arguments[0] + ' button')].find(b => b.textContent.trim() === arguments[1] && !b.disabled);" +
                         "if (!b) return false; b.click(); return true;", section, label) is true,
            $"a \"{label}\" button in {section}");

        /// <summary>The page's text at a selector, a line for each element that matches.</summary>
        private string[] Texts(string selector)
            => ((IReadOnlyCollection<object>)Script("return [...document.querySelectorAll(arguments[0])].map(e => e.innerText.replace(/\\s+/g, ' ').trim());", selector)!)
                .Select(x => (string)x).ToArray();

        /// <summary>A stream's cells in the grid, one for each exchange.</summary>
        private string[] Cells(string stream)
        {
            var rows = Texts("#grid tbody tr th");
            var row = Array.FindIndex(rows, x => x.StartsWith(stream, StringComparison.Ordinal));
            return row < 0 ? Array.Empty<string>() : Texts($"#grid tbody tr:nth-of-type({row + 1}) td");
        }

        /// <summary>The browser's streams in its controls, in order.</summary>
        private string Groups() => string.Join(" | ", Texts(THEIRS + " .lab-group h4"));

        /// <summary>The arrows between the streams in the four lanes, as they're said to a screen reader.</summary>
        private string Arrows() => (string)Script("return [...document.querySelectorAll('.arrow svg')].map(x => x.getAttribute('aria-label')).join(' | ');")!;

        /// <summary>The halves of the arrows that have packets going, and those that don't, or have ones that weren't agreed.</summary>
        private string Halves() => (string)Script("const n = (x) => document.querySelectorAll(x).length;" +
            "return `${n('.arrow .solid')} solid, ${n('.arrow .hollow')} hollow, ${n('.arrow .wrong')} wrong`;")!;

        /// <summary>What the lab last made of the packets: each stream's, theirs and then ours.</summary>
        private string? Packets => SdpTraceReader.Read(_host.Lab.Log.Text, "lab").Events.LastOrDefault(x => x["event"]!.GetValue<string>() == "observed") is JsonNode last
            ? string.Join(", ", last["streams"]!.AsArray().Select(x => $"{x!["kind"]} {x["in"] ?? "-"} {x["out"] ?? "-"}")) : null;

        private Task PressAsync(string selector) => UntilAsync(
            () => Script("const b = document.querySelector(arguments[0]); if (!b || b.disabled) return false; b.click(); return true;", selector) is true, selector);

        private async Task UntilAsync(Func<bool> condition, string what, int timeoutMs = 20000)
        {
            var clock = Stopwatch.StartNew();

            while (!condition())
            {
                Assert.True(clock.ElapsedMilliseconds < timeoutMs, $"Timed out waiting for {what}. The lab: {_host.Lab.State().ToJsonString()}");
                await Task.Delay(100);
            }
        }

        private JsonNode? TheirSide => _host.Lab.State()["sides"]!["theirs"];

        /// <summary>The browser's last report in the trace.</summary>
        private JsonNode? Report => SdpTraceReader.Read(_host.Lab.Log.Text, "lab").Events
            .LastOrDefault(x => x["event"]!.GetValue<string>() == "peer")?["browser"];

        private JsonNode? Transceiver(string mid)
            => Report?["transceivers"]!.AsArray().FirstOrDefault(x => x!["mid"]?.GetValue<string>() == mid);

        /// <summary>
        /// Our offer, answered by the browser, with its media and its view of it in the inspector page; then a
        /// direction changed on the browser's side from the inspector page, and the browser's own offer with it.
        /// </summary>
        [Fact]
        public async Task TheInspectorShowsBothSidesOfARenegotiation()
        {
            // A click, for the browsers that keep a page's audio off until there's one.
            Driver.FindElement(By.TagName("h1")).Click();
            await UntilAsync(() => TheirSide?["page"]!.GetValue<string>() == "here", "the peer page to join");

            Driver.SwitchTo().Window(_inspector);
            await ClickAsync(OURS, "Offer");
            await UntilAsync(() => Cells("audio 0").Length == 1 && Cells("audio 0")[0].StartsWith('⇄'), "the first exchange in the grid");
            Assert.Equal("⇄ opus 111", Cells("audio 0")[0]);
            Assert.Equal("⇄ VP8 96", Cells("video 0")[0]);

            // The browser's report has its media, and the page shows it by ours. The trace here is ahead of the page,
            // which draws what's in it a little later: what the page shows is waited for, each time.
            await UntilAsync(() => new[] { "0", "1" }.All(x => Transceiver(x)?["out"]!.AsArray().Any(y => y!["flowing"]!.GetValue<bool>()) == true),
                "the browser to send audio and video");
            var audio = Transceiver("0")!;
            Assert.Equal("sendrecv", audio["currentDirection"]!.GetValue<string>());
            Assert.Equal("opus/48000/2", audio["out"]![0]!["rtpmap"]!.GetValue<string>());
            Assert.Equal("connected", Report!["transport"]!["dtls"]!.GetValue<string>());
            var ssrc = audio["out"]![0]!["ssrc"]!.ToString();
            await UntilAsync(() => Texts("#detail .both tr").Any(x => x.StartsWith("They send", StringComparison.Ordinal) && x.Split(ssrc).Length == 3),
                $"the browser's SSRC {ssrc} on both sides of the State tab");
            await UntilAsync(() => Texts("#detail .both tr").Any(x => x.StartsWith("DTLS handshake done", StringComparison.Ordinal) && x.Contains("connected")),
                "DTLS to be done on both sides of the State tab");
            await UntilAsync(() => Packets == "audio Flowing Flowing, video Flowing Flowing", "packets both ways");

            // Its video's direction, from here: the browser does it, and offers.
            await UntilAsync(() => Script(
                "const g = [...document.querySelectorAll(arguments[0] + ' .lab-group')].find(g => g.innerText.includes('video mid 1'));" +
                "const s = g && [...g.querySelectorAll('select')].find(s => [...s.options].some(o => o.value === 'recvonly') && !s.disabled);" +
                "if (!s) return false; s.value = 'recvonly'; s.dispatchEvent(new Event('change', { bubbles: true })); return true;", THEIRS) is true,
                "the browser's video direction");
            await UntilAsync(() => Transceiver("1")?["direction"]!.GetValue<string>() == "recvonly", "the browser to set its direction");
            Assert.Single(Cells("video 0"));
            await ClickAsync(THEIRS, "Offer");

            await UntilAsync(() => Cells("video 0").Length == 2 && Cells("video 0")[1].StartsWith('→'), "the second exchange in the grid");
            Assert.Equal("⇄ opus 111", Cells("audio 0")[1]);
            Assert.Contains("their offer", Texts("#grid thead th").Last());
            await UntilAsync(() => Transceiver("1")?["currentDirection"]?.GetValue<string>() == "recvonly", "the browser to have the direction agreed");

            await TheFourLanesShowItAndAskWhatAnEditWouldDoAsync();

            // Loaded again, the browser's page has a new session, and the inspector page starts afresh.
            var first = _host.Lab;
            Script("window.beforeReload = true;");
            Driver.SwitchTo().Window(_peer);
            Driver.Navigate().Refresh();
            await UntilAsync(() => _host.Lab != first && TheirSide?["page"]!.GetValue<string>() == "here", "the page to join a new session");
            Driver.SwitchTo().Window(_inspector);

            // One script, so it's all of one page: the page may be loading itself again now, when Firefox's driver
            // has null for a script's result.
            await UntilAsync(() => Script("return !window.beforeReload && document.querySelectorAll('#grid tbody tr').length === 2" +
                " && !document.querySelector('#grid tbody td');") is true, "the inspector page to start again");
        }

        /// <summary>
        /// The page the lab opens with: the two exchanges in its four lanes, the first of them by its timeline, and
        /// then an edit of their answer, which SIPSorcery is asked about and the live sessions never see.
        /// </summary>
        private async Task TheFourLanesShowItAndAskWhatAnEditWouldDoAsync()
        {
            _lanes = Open(_server.Url);
            await UntilAsync(() => Arrows() == "opus, both ways | VP8, from us to them", "the second exchange's arrows");
            await UntilAsync(() => Halves() == "3 solid, 0 hollow, 0 wrong", "the second exchange's packets");
            Assert.Equal(new[] { "sendrecv", "recvonly" }, Texts("#theirs-cards .card-dir"));
            Assert.Equal(new[] { "Valid", "Valid" }, Texts("#ours-mark, #theirs-mark"));

            await PressAsync("#theirs-timeline .step:first-child");
            await UntilAsync(() => Arrows() == "opus, both ways | VP8, both ways", "the first exchange's arrows");
            Assert.Equal("4 solid, 0 hollow, 0 wrong", Halves());

            var described = _host.Lab.Log.Text.Split("\"event\":\"description\"").Length;
            await PressAsync("[data-do=edit][data-side=theirs]");
            Script("const t = document.querySelector('#theirs-text'); t.value = t.value.replace(/a=sendrecv/g, 'a=recvonly');" +
                "t.dispatchEvent(new Event('input', { bubbles: true }));");
            Assert.Equal("", Arrows());
            await PressAsync("[data-do=apply]");
            await UntilAsync(() => Arrows() == "opus, from us to them | VP8, from us to them", "SIPSorcery's word on the edited answer");
            await PressAsync("[data-do=reset][data-side=theirs]");
            await UntilAsync(() => Arrows() == "opus, both ways | VP8, both ways", "the first exchange's arrows again");
            Assert.Equal(described, _host.Lab.Log.Text.Split("\"event\":\"description\"").Length);

            Driver.SwitchTo().Window(_inspector);
        }

        /// <summary>
        /// The browser's audio stopped: it stays in its controls, stopped, until its m-line is another's. Started again,
        /// it's a new transceiver on that m-line, and its packets go both ways. The audio is the BUNDLE group's first
        /// m-line, so the browser replaces its transport with each offer.
        /// </summary>
        [Fact]
        public async Task AStoppedStreamCanBeStartedAgain()
        {
            Driver.FindElement(By.TagName("h1")).Click();
            await UntilAsync(() => TheirSide?["page"]!.GetValue<string>() == "here", "the peer page to join");
            Driver.SwitchTo().Window(_inspector);
            await ClickAsync(OURS, "Offer");
            await UntilAsync(() => Packets == "audio Flowing Flowing, video Flowing Flowing", "packets both ways");
            await UntilAsync(() => Groups() == "audio mid 0 | video mid 1", "the browser's streams in its controls");

            await ClickAsync(THEIRS, "Stop it");
            await UntilAsync(() => Groups() == "audio mid 0, stopped | video mid 1", "the stopped audio in the controls");
            await ClickAsync(THEIRS, "Offer");
            await UntilAsync(() => Cells("audio 0").Length == 2 && Transceiver("0") == null && Transceiver("1") != null, "the stop to be negotiated");
            await UntilAsync(() => Packets == "audio - -, video Flowing Flowing", "the video's packets on the browser's new transport");
            Assert.Equal("audio mid 0, stopped | video mid 1", Groups());

            await ClickAsync(THEIRS, "Start it again");
            await UntilAsync(() => Groups().StartsWith("video mid 1 | audio (transceiver", StringComparison.Ordinal), "the new transceiver in the controls");
            await ClickAsync(THEIRS, "Offer");
            await UntilAsync(() => Packets == "audio Flowing Flowing, video Flowing Flowing", "packets both ways again");
            await UntilAsync(() => Groups() == "audio mid 2 | video mid 1", "the new transceiver to have the m-line");
        }

        public void Dispose()
        {
            try
            {
                foreach (var e in SdpTraceReader.Read(_host.Lab.Log.Text, "lab").Events.Where(x => x["event"]!.GetValue<string>() is "note" or "description"))
                {
                    _output.WriteLine(e["text"]?.ToString() ?? $"{e["label"]}: {e["result"]}\n{e["sdp"]}");
                }

                foreach (var window in new[] { _lanes, _peer, _inspector }.OfType<string>())
                {
                    Driver.SwitchTo().Window(window);
                    Driver.Close();
                }

                Driver.SwitchTo().Window(_harnessWindow);
            }
            finally
            {
                _server.Dispose();
                _host.Dispose();
                TestLog.Detach(_output);
            }
        }
    }
}
