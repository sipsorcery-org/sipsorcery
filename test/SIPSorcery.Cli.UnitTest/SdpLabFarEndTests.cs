//-----------------------------------------------------------------------------
// Filename: SdpLabFarEndTests.cs
//
// Description: Tests for the two far ends "sipsorcery sdp lab" waits for: a
// browser's peer page and a WHIP client. Another RTCPeerConnection stands in
// for each, speaking what the page (peer.js) or the client does. A real
// browser's part is in test/browser.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created, for SDP inspector step 5.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class SdpLabFarEndTests
{
    private const string PROFILE = "webrtc-av-opus";

    private static SdpBrowserLab Browser(SdpLabLog log) => new(SdpProfile.Load(PROFILE), log, redact: true, NullLogger.Instance);

    private static SdpWhipLab Whip(SdpLabLog log) => new(SdpProfile.Load(PROFILE), log, redact: true, NullLogger.Instance);

    private static Task<JsonObject> Act(SdpLab lab, string action, string? side = null, string? kind = null, string? value = null,
        string? target = null, string? sdp = null)
        => lab.ActAsync(new JsonObject
        {
            ["action"] = action, ["side"] = side, ["kind"] = kind, ["value"] = value, ["target"] = target, ["sdp"] = sdp,
        });

    private static List<JsonObject> Events(SdpLabLog log, string kind)
        => SdpTraceReader.Read(log.Text, "lab").Events.Where(x => x["event"]?.GetValue<string>() == kind).ToList();

    private static List<string> Descriptions(SdpLabLog log)
        => Events(log, "description").Select(x => $"{(x["isLocal"]!.GetValue<bool>() ? "our" : "their")} {x["type"]} {x["result"]}").ToList();

    private static List<string> Notes(SdpLabLog log) => Events(log, "note").Select(x => x["text"]!.GetValue<string>()).ToList();

    private static string? Page(JsonObject state) => state["sides"]!["theirs"]!["page"]?.GetValue<string>();

    private static async Task WaitFor(Func<bool> condition, string what, int seconds = 15)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);

        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out waiting for {what}.");
            await Task.Delay(50);
        }
    }

    /// <summary>A peer page, with a peer connection of the library's in place of a browser's.</summary>
    private sealed class FakePage : IDisposable
    {
        private readonly SdpBrowserLab _lab;
        private int _read;

        public FakePage(SdpBrowserLab lab)
        {
            _lab = lab;
        }

        public string Id { get; } = Guid.NewGuid().ToString("N");

        public RTCPeerConnection Pc { get; } = (RTCPeerConnection)SdpProfile.Load(PROFILE).CreateSession(bindToLoopback: false);

        /// <summary>What the lab has sent it, other than descriptions.</summary>
        public List<JsonObject> Others { get; } = new();

        public Task<JsonObject> SendAsync(string type, params (string Name, JsonNode? Value)[] values)
        {
            var message = new JsonObject { ["page"] = Id, ["type"] = type };

            foreach (var (name, value) in values)
            {
                message[name] = value;
            }

            return _lab.TakeMessageAsync(message);
        }

        public Task<JsonObject> HelloAsync(bool takeOver = false) => SendAsync("hello", ("browser", "Chrome 143"), ("takeOver", takeOver));

        public async Task OfferAsync()
        {
            var offer = Pc.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true });
            await Pc.setLocalDescription(offer);
            await SendAsync("offer", ("sdp", offer.sdp));
        }

        /// <summary>Takes what the lab has sent since the last time, answering an offer.</summary>
        public async Task TakeAsync()
        {
            foreach (var line in _lab.OutboxOf(Id)!.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(_read).ToList())
            {
                _read++;
                var message = JsonNode.Parse(line)!.AsObject();

                if (message["do"]!.GetValue<string>() != "description")
                {
                    Others.Add(message);
                    continue;
                }

                var type = Enum.Parse<RTCSdpType>(message["type"]!.GetValue<string>());
                Assert.Equal(SetDescriptionResultEnum.OK,
                    Pc.setRemoteDescription(new RTCSessionDescriptionInit { type = type, sdp = message["sdp"]!.GetValue<string>() }));

                if (type == RTCSdpType.offer)
                {
                    var answer = Pc.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = true });
                    await Pc.setLocalDescription(answer);
                    await SendAsync("answer", ("sdp", answer.sdp));
                }
            }
        }

        public void Dispose() => Pc.close();
    }

    // ---- The browser ----

    [Fact]
    public async Task OurOfferIsAnsweredByThePageAndConnects()
    {
        using var log = new SdpLabLog();
        using var lab = Browser(log);
        using var page = new FakePage(lab);

        // With no page there's nobody to offer to, and nothing's set.
        var state = await Act(lab, "offer", "ours");
        Assert.Contains("no browser", state["error"]!.GetValue<string>());
        Assert.Equal("waiting", Page(state));
        Assert.Empty(Events(log, "description"));

        var hello = await page.HelloAsync();
        Assert.Equal(new[] { "audio", "video" }, hello["tracks"]!.AsArray().Select(x => x!.GetValue<string>()));

        state = await Act(lab, "offer", "ours");
        Assert.Null(state["error"]);
        Assert.Equal("here", Page(state));
        Assert.Equal("Chrome 143", state["sides"]!["theirs"]!["browser"]!.GetValue<string>());

        await page.TakeAsync();
        Assert.Equal(new[] { "our offer OK", "their answer OK" }, Descriptions(log));
        Assert.All(Events(log, "description"), x => Assert.Equal("browser", x["source"]!.GetValue<string>()));

        // What happens to the connection after the exchange is in the trace, and after the description it came from.
        await WaitFor(() => Events(log, "transport").Any(x => x["connectionState"]!.GetValue<string>() == "connected"), "the connection");
        var events = SdpTraceReader.Read(log.Text, "lab").Events.ToList();
        var answerAt = events.FindIndex(x => x["event"]!.GetValue<string>() == "description" && x["type"]!.GetValue<string>() == "answer");
        Assert.Contains(events.Skip(answerAt), x => x["event"]!.GetValue<string>() == "snapshot" && x["cause"]?.GetValue<string>() == "change");
        Assert.True(events.FindIndex(x => x["event"]!.GetValue<string>() == "transport" && x["isDtlsComplete"]!.GetValue<bool>()) > answerAt);
        Assert.DoesNotContain(page.Pc.localDescription.sdp.IceUfrag ?? "no ufrag", log.Text);
    }

    [Fact]
    public async Task ThePagesOwnViewIsHeldAgainstOurs()
    {
        using var log = new SdpLabLog();
        using var lab = Browser(log);
        using var page = new FakePage(lab);
        await page.HelloAsync();
        await Act(lab, "offer", "ours");
        await page.TakeAsync();
        List<string> Checks() => Events(log, "observed").LastOrDefault()?["streams"]!.AsArray()
            .SelectMany(x => x!["checks"]!.AsArray().Select(c => $"{x["kind"]} {c!["severity"]}: {c["text"]}")).ToList() ?? new List<string>();

        // It answered sendrecv, and says that its first transceiver doesn't send. As it happens it sends nothing at all.
        var mid = lab.Ours.GetMediaSnapshot().Streams[0].Mid;
        await WaitFor(() =>
        {
            page.SendAsync("report", ("report", new JsonObject
            {
                ["browser"] = "Chrome 143",
                ["signalingState"] = "stable",
                ["transceivers"] = new JsonArray(new JsonObject { ["mid"] = mid, ["currentDirection"] = "recvonly" }),
            })).GetAwaiter().GetResult();
            return Checks().Count == 3;
        }, "the checks", 25);

        Assert.Equal(new[]
        {
            "audio Odd: nothing has come from them for 5 seconds. They may have nothing to send.",
            "audio Odd: Chrome says it isn’t sending, although it was agreed that it would.",
            "video Odd: nothing has come from them for 5 seconds. They may have nothing to send.",
        }, Checks());
        await WaitFor(() => page.Pc.AudioStream.GetCounters().PacketsIn > 0, "our tone");
    }

    [Fact]
    public async Task ThePagesOfferIsAnswered()
    {
        using var log = new SdpLabLog();
        using var lab = Browser(log);
        using var page = new FakePage(lab);
        await page.HelloAsync();

        await page.OfferAsync();
        await page.TakeAsync();

        Assert.Equal(new[] { "their offer OK", "our answer OK" }, Descriptions(log));
        Assert.Equal(RTCSignalingState.stable, page.Pc.signalingState);

        // No trickle: our answer has our candidates.
        Assert.Contains("a=candidate:", page.Pc.remoteDescription.sdp.ToString());
    }

    [Fact]
    public async Task CrossedOffersAreSettledByTheBrowserAsThePoliteSide()
    {
        using var log = new SdpLabLog();
        using var lab = Browser(log);
        using var page = new FakePage(lab);
        await page.HelloAsync();

        // Ours is on its way when theirs comes.
        await Act(lab, "offer", "ours");
        await page.OfferAsync();

        Assert.Equal(new[] { "our offer OK" }, Descriptions(log));
        Assert.Contains(Notes(log), x => x.Contains("polite side"));

        // The page takes ours over its own, which the library's does by an implicit rollback too.
        await page.TakeAsync();

        Assert.Equal(new[] { "our offer OK", "their answer OK" }, Descriptions(log));
        Assert.Equal(RTCSignalingState.stable, page.Pc.signalingState);
        Assert.Equal(RTCSignalingState.stable, ((RTCPeerConnection)lab.Ours).signalingState);
    }

    [Fact]
    public async Task TheirOfferRollsBackOneOfOursThatsStillHeld()
    {
        using var log = new SdpLabLog();
        using var lab = Browser(log);
        using var page = new FakePage(lab);
        await page.HelloAsync();
        await Act(lab, "hold-before-sending", value: "on");

        var state = await Act(lab, "offer", "ours");
        Assert.Equal("offer", state["sides"]!["ours"]!["pending"]!["type"]!.GetValue<string>());
        await page.TakeAsync();
        Assert.Empty(page.Others);

        await page.OfferAsync();
        state = lab.State();
        Assert.Equal("answer", state["sides"]!["ours"]!["pending"]!["type"]!.GetValue<string>());
        Assert.Equal(RTCSignalingState.have_local_offer, page.Pc.signalingState);

        await Act(lab, "send", "ours");
        await page.TakeAsync();
        Assert.Equal(RTCSignalingState.stable, page.Pc.signalingState);
        Assert.Equal(new[] { "our offer OK", "their offer OK", "our answer OK" }, Descriptions(log));
    }

    [Fact]
    public async Task AnOfferWeRefuseIsSaidSoToThePage()
    {
        using var log = new SdpLabLog();
        using var lab = Browser(log);
        using var page = new FakePage(lab);
        await page.HelloAsync();

        await page.SendAsync("offer", ("sdp", "v=0"));
        await page.TakeAsync();

        Assert.Contains(page.Others, x => x["do"]!.GetValue<string>() == "refused");
        Assert.StartsWith("their offer ", Assert.Single(Descriptions(log)));
        Assert.DoesNotContain("OK", Descriptions(log)[0]);

        // An answer to nothing is dropped, not set.
        await page.SendAsync("answer", ("sdp", "v=0"));
        Assert.Single(Descriptions(log));
        Assert.Contains(Notes(log), x => x.Contains("no offer of ours to answer"));
    }

    private static JsonObject Report(string signalingState, int packets, string direction = "sendrecv") => new()
    {
        ["browser"] = "Chrome 143",
        ["signalingState"] = signalingState,
        ["transceivers"] = new JsonArray(new JsonObject
        {
            ["mid"] = "0", ["kind"] = "audio", ["direction"] = direction,
            ["out"] = new JsonArray(new JsonObject { ["ssrc"] = 1234, ["flowing"] = true, ["packets"] = packets, ["bytes"] = packets * 100 }),
        }),
        ["transport"] = new JsonObject { ["local"] = new JsonObject { ["type"] = "srflx", ["address"] = "8.8.4.4", ["port"] = 5000 } },
    };

    [Fact]
    public async Task TheBrowsersReportIsWrittenWhenItHasNews()
    {
        using var log = new SdpLabLog();
        using var lab = Browser(log);
        using var page = new FakePage(lab);
        await page.HelloAsync();
        var actions = new JsonArray(new JsonObject { ["action"] = "stop", ["label"] = "Stop it", ["target"] = "0", ["side"] = "ours" });

        await page.SendAsync("report", ("report", Report("stable", 10)), ("actions", actions));
        await page.SendAsync("report", ("report", Report("stable", 60)), ("actions", actions.DeepClone()));
        var report = Assert.Single(Events(log, "peer"));
        Assert.Equal(10, report["browser"]!["transceivers"]![0]!["out"]![0]!["packets"]!.GetValue<int>());
        Assert.DoesNotContain("8.8.4.4", log.Text);

        // A direction is news; so is what the browser is.
        await page.SendAsync("report", ("report", Report("stable", 110, "recvonly")), ("actions", actions.DeepClone()));
        Assert.Equal(2, Events(log, "peer").Count);

        // Its controls are the browser's, whatever the page says, and a click on one goes to the page.
        var state = lab.State();
        Assert.Equal("stable", state["sides"]!["theirs"]!["signalingState"]!.GetValue<string>());
        var stop = Assert.Single(state["actions"]!.AsArray(), x => x!["action"]!.GetValue<string>() == "stop");
        Assert.Equal("theirs", stop!["side"]!.GetValue<string>());

        await Act(lab, "stop", "theirs", target: "0");
        await page.TakeAsync();
        var act = Assert.Single(page.Others);
        Assert.Equal("act", act["do"]!.GetValue<string>());
        Assert.Equal("0", act["target"]!.GetValue<string>());

        await page.SendAsync("did", ("text", "Their side: stopped audio mid 0."));
        Assert.Contains("Their side: stopped audio mid 0.", Notes(log));
        await Assert.ThrowsAsync<SdpLabException>(() => page.SendAsync("sing"));
        await Assert.ThrowsAsync<SdpLabException>(() => page.SendAsync("report"));
    }

    [Fact]
    public async Task AnotherPageWaitsForThisOneToGo()
    {
        using var log = new SdpLabLog();
        using var lab = Browser(log);
        using var first = new FakePage(lab);
        using var second = new FakePage(lab);
        await first.HelloAsync();

        // The first is asked whether it's still there, and says so.
        var hello = second.HelloAsync();
        await WaitFor(() => lab.OutboxOf(first.Id)!.Text.Contains("ping"), "the lab to ask");
        await first.SendAsync("here");
        Assert.True((await hello)["taken"]!.GetValue<bool>());
        Assert.Null(lab.OutboxOf(second.Id));

        // Nothing's been negotiated, so the second can have the same session if it insists.
        Assert.True((await second.HelloAsync(takeOver: true))["ok"]!.GetValue<bool>());
        Assert.True((await first.SendAsync("did", ("text", "x")))["gone"]!.GetValue<bool>());
        Assert.False(lab.IsOver);

        // One that doesn't answer has gone.
        Assert.True((await first.HelloAsync())["ok"]!.GetValue<bool>());
        Assert.Contains(Notes(log), x => x.Contains("closed or loaded again"));
    }

    [Fact]
    public async Task APageLoadedAgainHasANewSessionAndTrace()
    {
        var folder = Directory.CreateTempSubdirectory("sdp-lab-");

        try
        {
            var path = Path.Join(folder.FullName, "lab.jsonl");

            using (var host = new SdpLabHost(Browser, path))
            {
                var first = (SdpBrowserLab)host.Lab;
                using var page = new FakePage(first);
                await page.HelloAsync();
                await Act(first, "offer", "ours");
                await page.TakeAsync();

                await page.SendAsync("bye");
                Assert.Equal("gone", Page(first.State()));
                Assert.Contains("no browser", (await Act(first, "offer", "ours"))["error"]!.GetValue<string>());

                using var again = new FakePage(first);
                Assert.True((await again.HelloAsync())["over"]!.GetValue<bool>());
                Assert.True(first.IsOver);

                var second = (SdpBrowserLab)host.Renew(first);
                Assert.NotSame(first, second);
                Assert.Same(second, host.Lab);
                Assert.Same(second, host.Renew(first));
                Assert.NotEqual(first.Started, second.Started);
                Assert.False(second.IsUsed);
            }

            Assert.Equal(new[] { "lab-2.jsonl", "lab.jsonl" }, folder.GetFiles().Select(x => x.Name).Order(StringComparer.Ordinal));
            Assert.NotEmpty(SdpTraceReader.Read(File.ReadAllText(path), "lab").Events);
            Assert.NotEmpty(SdpTraceReader.Read(File.ReadAllText(Path.Join(folder.FullName, "lab-2.jsonl")), "lab").Events);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void ALaterSessionsTraceIsNumbered()
    {
        Assert.Equal("lab.jsonl", SdpLabHost.TracePathOf("lab.jsonl", 1));
        Assert.Equal("lab-2.jsonl", SdpLabHost.TracePathOf("lab.jsonl", 2));
        Assert.Equal(Path.Join("a.b", "lab-3"), SdpLabHost.TracePathOf(Path.Join("a.b", "lab"), 3));
    }

    // ---- Over HTTP ----

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static HttpRequestMessage Post(string url, string body, string? origin, string contentType = "application/json")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(body, Encoding.UTF8) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        if (origin != null)
        {
            request.Headers.Add("Origin", origin);
        }

        return request;
    }

    [Fact]
    public async Task ThePeerPageIsServedAndItsMessagesTaken()
    {
        using var host = new SdpLabHost(Browser);
        using var server = new SdpViewServer(FreePort(), host, "lab.jsonl");
        server.Start();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var peer = $"{server.Url}peer";

        Assert.Contains("peer.js", await http.GetStringAsync($"{server.Url}{lab(host)["peerPage"]}"));
        Assert.Contains("RTCPeerConnection", await http.GetStringAsync($"{server.Url}peer.js"));
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{peer}/events?page=a")).StatusCode);

        // A page elsewhere can't be the far end.
        var hello = "{\"page\":\"a\",\"type\":\"hello\",\"browser\":\"Chrome 143\"}";
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Post(peer, hello, "http://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await http.SendAsync(Post(peer, hello, server.Origin, "text/plain"))).StatusCode);
        Assert.Equal("waiting", Page(lab(host)));

        Assert.True((await Send(hello))["ok"]!.GetValue<bool>());
        Assert.Equal("here", Page(lab(host)));

        // What the lab sends comes as events.
        await http.SendAsync(Post($"{server.Url}lab", "{\"action\":\"offer\",\"side\":\"ours\"}", server.Origin));
        using var events = await http.GetAsync($"{peer}/events?page=a", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", events.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await events.Content.ReadAsStreamAsync());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string? line;

        do
        {
            line = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(line);
        }
        while (!line!.StartsWith("data: "));

        Assert.Equal("offer", JsonNode.Parse(line["data: ".Length..])!["type"]!.GetValue<string>());

        // Loaded again, it has a new session, with one request.
        var first = host.Lab;
        await Send("{\"page\":\"a\",\"type\":\"bye\"}");
        Assert.True((await Send(hello.Replace("\"a\"", "\"b\"")))["ok"]!.GetValue<bool>());
        Assert.NotSame(first, host.Lab);
        Assert.True((await Send("{\"page\":\"a\",\"type\":\"did\",\"text\":\"x\"}"))["gone"]!.GetValue<bool>());
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{peer}/events?page=a")).StatusCode);

        // The WHIP endpoint is only the WHIP mode's.
        Assert.NotEqual(HttpStatusCode.Created, (await http.SendAsync(Post($"{server.Url}whip", "v=0", null, "application/sdp"))).StatusCode);

        async Task<JsonObject> Send(string body)
        {
            var response = await http.SendAsync(Post(peer, body, server.Origin));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        }

        static JsonObject lab(SdpLabHost host) => host.Lab.State();
    }

    [Fact]
    public async Task AWhipClientsOfferIsAnsweredAndItsSessionEnds()
    {
        using var host = new SdpLabHost(Whip);
        using var server = new SdpViewServer(FreePort(), host, "lab.jsonl");
        server.Start();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var whip = $"{server.Url}whip";

        using var client = new RTCPeerConnection(new RTCConfiguration());
        client.addTrack(new MediaStreamTrack(new AudioFormat(AudioCodecsEnum.OPUS, 111, 48000, 2), MediaStreamStatusEnum.SendOnly));
        client.addTrack(new MediaStreamTrack(new VideoFormat(VideoCodecsEnum.H264, 106), MediaStreamStatusEnum.SendOnly));
        var offer = client.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true });
        await client.setLocalDescription(offer);

        // Not from a page elsewhere, nor in another form.
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Post(whip, offer.sdp, "http://evil.example", "application/sdp"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await http.SendAsync(Post(whip, offer.sdp, null, "text/plain"))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.PutAsync(whip, null)).StatusCode);
        using var ask = new HttpRequestMessage(HttpMethod.Options, whip);
        var options = await http.SendAsync(ask);
        Assert.Equal("application/sdp", options.Headers.GetValues("Accept-Post").Single());
        Assert.Equal("waiting", State());

        var response = await http.SendAsync(Post(whip, offer.sdp, null, "application/sdp"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("application/sdp", response.Content.Headers.ContentType?.MediaType);
        var resource = response.Headers.Location!;
        Assert.StartsWith(whip + "/", resource.ToString());
        var answer = await response.Content.ReadAsStringAsync();
        Assert.Equal(SetDescriptionResultEnum.OK, client.setRemoteDescription(new RTCSessionDescriptionInit { type = RTCSdpType.answer, sdp = answer }));
        Assert.Contains("a=recvonly", answer);
        Assert.Equal(new[] { "their offer OK", "our answer OK" }, Descriptions(host.Lab.Log));
        Assert.Equal("answered", State());
        Assert.Empty(host.Lab.State()["actions"]!.AsArray());
        await WaitFor(() => client.connectionState == RTCPeerConnectionState.connected, "the client to connect");

        // One client at a time, and only its own session is its to end.
        Assert.Equal(HttpStatusCode.Conflict, (await http.SendAsync(Post(whip, offer.sdp, null, "application/sdp"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync($"{whip}/other")).StatusCode);
        Assert.Equal("answered", State());

        Assert.Equal(HttpStatusCode.OK, (await http.DeleteAsync(resource)).StatusCode);
        Assert.Equal("ended", State());

        // The next has a new session: one that can't be answered says so, and leaves the lab for another.
        var first = host.Lab;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await http.SendAsync(Post(whip, "v=0", null, "application/sdp"))).StatusCode);
        Assert.NotSame(first, host.Lab);
        Assert.Equal("refused", State());
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync(resource)).StatusCode);

        response = await http.SendAsync(Post(whip, offer.sdp, null, "application/sdp"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotEqual(resource, response.Headers.Location);

        // One that's lost its connection makes way too.
        ((RTCPeerConnection)host.Lab.Ours).close();
        Assert.Equal("lost", State());
        Assert.True(host.Lab.IsOver);

        string State() => host.Lab.State()["whip"]!["state"]!.GetValue<string>();
    }

    [Fact]
    public async Task OurSideOfAWhipSessionIsSetBeforeTheOffer()
    {
        using var log = new SdpLabLog();
        using var lab = Whip(log);
        Assert.Contains(lab.State()["actions"]!.AsArray(), x => x!["action"]!.GetValue<string>() == "direction");
        Assert.DoesNotContain(lab.State()["actions"]!.AsArray(), x => x!["action"]!.GetValue<string>() is "offer" or "hold" or "restart-ice");

        await Act(lab, "remove-track", "ours", "audio");
        Assert.DoesNotContain(lab.Ours.GetMediaSnapshot().Streams, x => x.Kind == SDPMediaTypesEnum.audio && x.LocalStatus != null);

        Assert.Null(await lab.OfferAsync("v=0", null));
        Assert.Contains("one exchange", (await Act(lab, "remove-track", "ours", "video"))["error"]!.GetValue<string>());
        await Assert.ThrowsAsync<SdpLabException>(() => lab.OfferAsync("v=0", null));
    }

    [Fact]
    public void TheModesOptionsAreChecked()
    {
        using var log = new SdpLabLog();
        using (var browser = SdpLabCommand.Create(new SdpLabCommand.Options { Browser = true }, log, NullLogger.Instance))
        {
            Assert.Equal("browser", browser.Mode);
            Assert.Equal(PROFILE, browser.Profile.Name);
        }

        using (var whip = SdpLabCommand.Create(new SdpLabCommand.Options { Whip = true, Profile = "webrtc-av" }, log, NullLogger.Instance))
        {
            Assert.Equal("whip", whip.Mode);
        }

        foreach (var options in new[]
        {
            new SdpLabCommand.Options { Browser = true, Whip = true },
            new SdpLabCommand.Options { Browser = true, Loopback = true },
            new SdpLabCommand.Options { Browser = true, Profile = "sip-av" },
            new SdpLabCommand.Options { Whip = true, Profile = "sip-av" },
            new SdpLabCommand.Options { Browser = true, PeerProfile = "webrtc-av" },
            new SdpLabCommand.Options { Whip = true, Listen = 5060 },
        })
        {
            Assert.Throws<SdpLabException>(() => SdpLabCommand.Create(options, log, NullLogger.Instance));
        }
    }
}
