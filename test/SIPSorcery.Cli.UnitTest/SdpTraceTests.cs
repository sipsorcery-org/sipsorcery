//-----------------------------------------------------------------------------
// Filename: SdpTraceTests.cs
//
// Description: Tests for the SDP inspector's trace (SDP inspector step 3).
// Redaction first: no address, ICE credential, fingerprint, key or CNAME of
// an explained SDP, theirs or ours, survives in the redacted trace; each is
// given the same stand-in every time; and the redacted SDPs still explain as
// the originals did. Then the trace's events and their order, the reader's
// checks, "sdp explain" with a trace file, and the page's server.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 3.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net.UnitTests.Golden;
using SIPSorcery.Net.UnitTests.Helpers;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class SdpTraceTests
{
    private static readonly DateTime _at = new DateTime(2026, 12, 21, 9, 30, 0, DateTimeKind.Utc);

    /// <summary>
    /// SDPs with each kind of secret: WebRTC offers with ICE credentials, candidates and fingerprints (and our
    /// answers' own), SDES offers with keys, SIP offers with addresses and named o= users, and our offer with their
    /// answer.
    /// </summary>
    public static IEnumerable<object[]> Explained()
    {
        yield return new object[] { "chrome", SdpCorpus.ChromeOffer, "webrtc-av", false };
        yield return new object[] { "firefox", SdpCorpus.FirefoxOffer, "webrtc-av", false };
        yield return new object[] { "safari", SdpCorpus.SafariOffer, "webrtc-av-data", false };
        yield return new object[] { "chrome-answer", SdpCorpus.ChromeAnswer, "webrtc-av", true };
        yield return new object[] { "pjsip-savp", SdpCorpus.PjsipSavpOffer, "sip-audio-sdes", false };
        yield return new object[] { "sdes", SdpFixtures.AudioOfferWithSdesCrypto, "sip-audio-sdes", false };
        yield return new object[] { "asterisk", SdpCorpus.AsteriskOffer, "sip-av", false };
        yield return new object[] { "freeswitch", SdpCorpus.FreeSwitchOffer, "sip-av", false };
    }

    /// <summary>
    /// The corpus's addresses are from the documentation ranges, which are also the redactor's stand-ins: moved to
    /// private ranges, a surviving address is told from a stand-in.
    /// </summary>
    private static string Private(string sdp)
        => sdp.Replace("192.0.2.", "10.0.2.").Replace("198.51.100.", "172.16.100.").Replace("203.0.113.", "100.64.113.");

    private static (SdpProfile Profile, SdpInput[] Inputs, SdpExplanation Explanation) Explain(string name, string sdp, string profile, bool weOffer)
    {
        var p = SdpProfile.Load(profile);
        var inputs = new[] { new SdpInput($"{name}.sdp", Private(sdp)) };
        return (p, inputs, SdpExplainCommand.Explain(p, inputs, weOffer));
    }

    // ---- Redaction ----

    /// <summary>
    /// What a trace must not give away, found in it by the SDPs' structure rather than by the redactor's own
    /// patterns: addresses (o=, c=, a=rtcp, candidates and their related addresses, and the library's destinations),
    /// ICE credentials (a=ice-ufrag, a=ice-pwd, and a candidate's ufrag), fingerprints, SDES keys, and CNAMEs.
    /// </summary>
    private static Dictionary<string, HashSet<string>> SecretsOf(SdpTrace trace)
    {
        var found = new Dictionary<string, HashSet<string>>
        {
            ["address"] = new(), ["ufrag"] = new(), ["password"] = new(), ["fingerprint"] = new(), ["key"] = new(), ["cname"] = new(),
        };

        void Address(string value)
        {
            var host = value.StartsWith('[') ? value[1..value.IndexOf(']')] : value.Contains(':') && value.Count(c => c == ':') == 1 ? value[..value.IndexOf(':')] : value;
            if (IPAddress.TryParse(host, out var address) && !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any)
                && !address.Equals(IPAddress.IPv6Any) && !IsDocumentation(host))
            {
                found["address"].Add(host);
            }
        }

        foreach (var e in trace.Of("description"))
        {
            foreach (var raw in (e["sdp"]?.GetValue<string>() ?? "").Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var words = line.Split(' ');
                if (line.StartsWith("o=") || line.StartsWith("c=")) { Address(words[^1]); }
                else if (line.StartsWith("a=rtcp:") && words.Length >= 4) { Address(words[^1]); }
                else if (line.StartsWith("a=candidate:"))
                {
                    Address(words[4]);
                    for (int i = 0; i + 1 < words.Length; i++)
                    {
                        if (words[i] == "raddr") { Address(words[i + 1]); }
                        if (words[i] == "ufrag") { found["ufrag"].Add(words[i + 1]); }
                    }
                }
                else if (line.StartsWith("a=ice-ufrag:")) { found["ufrag"].Add(line["a=ice-ufrag:".Length..]); }
                else if (line.StartsWith("a=ice-pwd:")) { found["password"].Add(line["a=ice-pwd:".Length..]); }
                else if (line.StartsWith("a=fingerprint:")) { found["fingerprint"].Add(words[^1]); }
                else if (line.StartsWith("a=crypto:"))
                {
                    foreach (Match m in Regex.Matches(line, "inline:([^|\\s]+)")) { found["key"].Add(m.Groups[1].Value); }
                }
                else if (line.StartsWith("a=ssrc:") && words.Length > 1 && words[1].StartsWith("cname:")) { found["cname"].Add(words[1]["cname:".Length..]); }
            }

            foreach (var m in e["media"]?.AsArray() ?? new JsonArray())
            {
                foreach (var name in new[] { "destination", "controlDestination" })
                {
                    if (m?[name]?.GetValue<string>() is string d) { Address(d); }
                }
            }
        }

        foreach (var e in trace.Of("snapshot"))
        {
            var snapshot = e["snapshot"]!;
            if (snapshot["cname"]?.GetValue<string>() is string cname) { found["cname"].Add(cname); }
            foreach (var s in snapshot["streams"]?.AsArray() ?? new JsonArray())
            {
                foreach (var name in new[] { "destination", "controlDestination" })
                {
                    if (s?[name]?.GetValue<string>() is string d) { Address(d); }
                }
            }
        }

        return found;
    }

    private static bool IsDocumentation(string address)
        => address.StartsWith("192.0.2.") || address.StartsWith("198.51.100.") || address.StartsWith("203.0.113.")
           || address.StartsWith("2001:db8:", StringComparison.OrdinalIgnoreCase);

    /// <summary>The trace without its header's tool and library versions, which are no secret, and look like addresses.</summary>
    private static string Body(string trace)
        => Regex.Replace(trace, "\"(tool|library)\":\"[^\"]*\"", "");

    [Theory]
    [MemberData(nameof(Explained))]
    public void NoSecretSurvivesRedaction(string name, string sdp, string profile, bool weOffer)
    {
        var (p, inputs, explanation) = Explain(name, sdp, profile, weOffer);
        var raw = SdpTraceWriter.ForExplanation(p, inputs, explanation, redact: false, _at);
        var redacted = SdpTraceWriter.ForExplanation(p, inputs, explanation, redact: true, _at);

        var secrets = SecretsOf(SdpTraceReader.Read(raw, name));
        Assert.NotEmpty(secrets["cname"]);
        if (profile.StartsWith("webrtc"))
        {
            Assert.NotEmpty(secrets["ufrag"]);
            Assert.NotEmpty(secrets["password"]);
            Assert.NotEmpty(secrets["fingerprint"]);
        }
        if (profile.Contains("sdes")) { Assert.NotEmpty(secrets["key"]); }
        if (profile.StartsWith("sip")) { Assert.NotEmpty(secrets["address"]); }

        var body = Body(redacted);
        foreach (var (kind, values) in secrets)
        {
            foreach (var value in values)
            {
                // Whole tokens: a short ufrag could be part of some other word.
                var survives = Regex.IsMatch(body, $"(?<![A-Za-z0-9+/._-]){Regex.Escape(value)}(?![A-Za-z0-9+/_-])");
                Assert.False(survives, $"The {kind} {value} survives redaction of {name}.");
            }
        }

        var trace = SdpTraceReader.Read(redacted, name);
        Assert.True(trace.IsRedacted);
        foreach (var e in trace.Of("description"))
        {
            foreach (var raw2 in (e["sdp"]?.GetValue<string>() ?? "").Split('\n'))
            {
                var line = raw2.TrimEnd('\r');
                if (line.StartsWith("a=ice-ufrag:")) { Assert.Matches("^a=ice-ufrag:ufrag\\d+$", line); }
                if (line.StartsWith("a=ice-pwd:")) { Assert.Matches("^a=ice-pwd:redactedpassword\\d{8}$", line); }
                if (line.StartsWith("o=")) { Assert.Matches("^o=(-|user\\d+) ", line); }
                if (line.StartsWith("a=fingerprint:")) { Assert.Matches("^a=fingerprint:\\S+ (00:)+[0-9A-F]{2}$", line); }
            }
        }
    }

    [Fact]
    public void EachSecretHasOneStandInThroughATrace()
    {
        // The hold and the resume keep Asterisk's address; our answers keep ours.
        var p = SdpProfile.Load("sip-av");
        var inputs = new[]
        {
            new SdpInput("seq #1", Private(SdpCorpus.AsteriskOffer)),
            new SdpInput("seq #2", Private(SdpCorpus.AsteriskHoldOffer)),
            new SdpInput("seq #3", Private(SdpCorpus.AsteriskResumeOffer)),
        };
        var explanation = SdpExplainCommand.Explain(p, inputs, weOffer: false);
        var raw = SdpTraceReader.Read(SdpTraceWriter.ForExplanation(p, inputs, explanation, false, _at), "raw");
        var redacted = SdpTraceReader.Read(SdpTraceWriter.ForExplanation(p, inputs, explanation, true, _at), "redacted");

        static List<string> Connections(SdpTrace trace) => trace.Of("description")
            .SelectMany(e => e["sdp"]!.GetValue<string>().Split('\n'))
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith("c="))
            .Select(l => l.Split(' ')[^1])
            .ToList();

        var before = Connections(raw);
        var after = Connections(redacted);
        Assert.Equal(before.Count, after.Count);
        Assert.True(before.Count >= 6);

        var forward = new Dictionary<string, string>();
        var back = new Dictionary<string, string>();
        for (int i = 0; i < before.Count; i++)
        {
            Assert.Equal(after[i], forward.TryAdd(before[i], after[i]) ? after[i] : forward[before[i]]);
            Assert.Equal(before[i], back.TryAdd(after[i], before[i]) ? before[i] : back[after[i]]);
        }
        Assert.Contains(before, b => b.StartsWith("10.0.2."));
        Assert.All(after, a => Assert.True(IsDocumentation(a) || a == "0.0.0.0" || a == "127.0.0.1", $"{a} isn't a stand-in."));
    }

    [Theory]
    [MemberData(nameof(Explained))]
    public void RedactedSdpsExplainAsTheOriginalsDid(string name, string sdp, string profile, bool weOffer)
    {
        var (p, inputs, explanation) = Explain(name, sdp, profile, weOffer);
        var trace = SdpTraceReader.Read(SdpTraceWriter.ForExplanation(p, inputs, explanation, true, _at), name);
        var theirs = trace.Of("description").First(e => e["isLocal"]?.GetValue<bool>() == false)["sdp"]!.GetValue<string>();

        var again = SdpExplainCommand.Explain(p, new[] { new SdpInput(name, theirs) }, weOffer);

        Assert.Equal(explanation.Steps.Select(s => s.Result), again.Steps.Select(s => s.Result));
        Assert.Equal(explanation.Accepted, again.Accepted);
        Assert.Equal(explanation.Conflicts, again.Conflicts);
        Assert.Equal(
            explanation.Steps.Where(s => s.Decisions != null).SelectMany(s => s.Decisions!).Select(d => $"{d.MLineIndex} {d.Kind} {d.Outcome} {d.LocalStatus} {d.RemoteStatus}"),
            again.Steps.Where(s => s.Decisions != null).SelectMany(s => s.Decisions!).Select(d => $"{d.MLineIndex} {d.Kind} {d.Outcome} {d.LocalStatus} {d.RemoteStatus}"));
    }

    // ---- The events ----

    private static IEnumerable<string> Kinds(SdpTrace trace)
        => trace.Events.Select(e => e["event"]!.GetValue<string>() == "description"
            ? $"{(e["isLocal"]!.GetValue<bool>() ? "our" : "their")} {e["type"]}"
            : e["event"]!.GetValue<string>());

    [Fact]
    public void ASequenceIsEachOfferAndAnswerWithTheStateItLeft()
    {
        var p = SdpProfile.Load("sip-av");
        var inputs = new[]
        {
            new SdpInput("seq #1", SdpCorpus.AsteriskOffer),
            new SdpInput("seq #2", SdpCorpus.AsteriskHoldOffer),
        };
        var trace = SdpTraceReader.Read(SdpTraceWriter.ForExplanation(p, inputs, SdpExplainCommand.Explain(p, inputs, false), true, _at), "seq");

        Assert.Equal(new[]
        {
            "snapshot",
            "their offer", "snapshot", "our answer", "snapshot",
            "their offer", "snapshot", "our answer", "snapshot",
        }, Kinds(trace));

        Assert.Equal("sipsorcery-sdp-trace", trace.Header["format"]!.GetValue<string>());
        Assert.Equal("seq", trace.Header["theirs"]!["name"]!.GetValue<string>());
        Assert.Equal("sip-av", trace.Header["ours"]!["profile"]!["name"]!.GetValue<string>());
        Assert.Equal("start", trace.Events[0]["cause"]!.GetValue<string>());

        // Each description's snapshot follows it, with its sequence; the sequences rise.
        var sequences = new List<long>();
        for (int i = 1; i < trace.Events.Count; i += 2)
        {
            var description = trace.Events[i];
            var snapshot = trace.Events[i + 1];
            Assert.Equal("description", snapshot["cause"]!.GetValue<string>());
            Assert.Equal(description["sequence"]!.GetValue<long>(), snapshot["sequence"]!.GetValue<long>());
            Assert.Equal("OK", description["result"]!.GetValue<string>());
            Assert.NotNull(description["sdp"]);
            Assert.Null(description["before"]);
            sequences.Add(description["sequence"]!.GetValue<long>());
        }
        Assert.Equal(sequences.OrderBy(s => s), sequences);
        Assert.Equal("seq #2", trace.Events[5]["source"]!.GetValue<string>());

        // The hold is in the state the re-offer left.
        var held = trace.Events[6]["snapshot"]!["streams"]!.AsArray().First(s => s!["kind"]!.GetValue<string>() == "audio")!;
        Assert.Equal("SendOnly", held["remoteStatus"]!.GetValue<string>());
    }

    [Fact]
    public void OurOfferComesBeforeTheirAnswer()
    {
        var (p, inputs, explanation) = Explain("answer", SdpCorpus.ChromeAnswer, "webrtc-av", true);
        var trace = SdpTraceReader.Read(SdpTraceWriter.ForExplanation(p, inputs, explanation, true, _at), "answer");

        Assert.Equal(new[] { "snapshot", "our offer", "snapshot", "their answer", "snapshot" }, Kinds(trace));
        Assert.Equal("answer.sdp", trace.Events[3]["source"]!.GetValue<string>());
        Assert.NotEmpty(trace.Events[3]["media"]!.AsArray());
    }

    [Fact]
    public void ARefusedOfferIsInTheTraceWithWhy()
    {
        var (p, inputs, explanation) = Explain("nocodec", SdpCorpus.AudioOfferNoCommonCodec, "sip-av", false);
        var trace = SdpTraceReader.Read(SdpTraceWriter.ForExplanation(p, inputs, explanation, true, _at), "nocodec");

        var offer = trace.Of("description").Single(e => e["type"]!.GetValue<string>() == "offer");
        Assert.NotEqual("OK", offer["result"]!.GetValue<string>());
    }

    // ---- Reading ----

    [Fact]
    public void TheReaderTakesWhatTheWriterWrites()
    {
        var (p, inputs, explanation) = Explain("chrome", SdpCorpus.ChromeOffer, "webrtc-av", false);
        var text = SdpTraceWriter.ForExplanation(p, inputs, explanation, true, _at);
        var trace = SdpTraceReader.Read(text, "chrome");

        Assert.Equal(text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length - 1, trace.Events.Count);
        Assert.Equal(1, trace.Header["version"]!.GetValue<int>());
        Assert.True(trace.IsRedacted);
        Assert.Equal(_at, trace.Header["at"]!.GetValue<DateTime>());
        Assert.DoesNotContain('\r', text.Replace("\\r", ""));
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("{\"event\":\"note\",\"text\":\"x\"}", "doesn't start with a header")]
    [InlineData("{\"event\":\"header\",\"format\":\"something-else\",\"version\":1}", "not a sipsorcery-sdp-trace")]
    [InlineData("{\"event\":\"header\",\"format\":\"sipsorcery-sdp-trace\",\"version\":2}", "version 2")]
    [InlineData("{\"event\":\"header\",\"format\":\"sipsorcery-sdp-trace\",\"version\":1}\n\nnot json", "line 3")]
    [InlineData("{\"event\":\"header\",\"format\":\"sipsorcery-sdp-trace\",\"version\":1}\n[1,2]", "line 2")]
    [InlineData("{\"event\":\"header\",\"format\":\"sipsorcery-sdp-trace\",\"version\":1}\n{\"text\":\"no event\"}", "line 2")]
    public void TheReaderSaysWhatsWrong(string text, string says)
    {
        var excp = Assert.Throws<SdpTraceException>(() => SdpTraceReader.Read(text, "t.jsonl"));
        Assert.Contains(says, excp.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheReaderKeepsEventsItDoesntKnow()
    {
        var trace = SdpTraceReader.Read(
            "{\"event\":\"header\",\"format\":\"sipsorcery-sdp-trace\",\"version\":1}\r\n{\"event\":\"rtcp\",\"x\":1}\r\n", "t");
        Assert.Single(trace.Events);
        Assert.Single(trace.Of("rtcp"));
        Assert.False(trace.IsRedacted);
    }

    // ---- sdp explain --trace ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExplainWritesTheTrace(bool unredacted)
    {
        var folder = Directory.CreateTempSubdirectory("sdp-trace-");
        try
        {
            var path = Path.Combine(folder.FullName, "t.jsonl");
            var stdout = new StringWriter();
            var stderr = new StringWriter();

            var exit = SdpExplainCommand.RunAsync(Array.Empty<string>(), "webrtc-av", false, false,
                new SdpTraceOptions { Path = path, Unredacted = unredacted }, new StringReader(SdpCorpus.ChromeOffer), stdout, stderr, CancellationToken.None).GetAwaiter().GetResult();

            Assert.Equal(Common.ExitCodes.Ok, exit);
            var trace = SdpTraceReader.Read(File.ReadAllText(path), "t.jsonl");
            Assert.Equal(!unredacted, trace.IsRedacted);
            Assert.Contains(path, stderr.ToString());
            Assert.Equal(unredacted, stderr.ToString().Contains("unredacted"));
            Assert.NotEmpty(stdout.ToString());
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void ViewRefusesWhatIsntATrace()
    {
        var folder = Directory.CreateTempSubdirectory("sdp-trace-");
        try
        {
            var path = Path.Combine(folder.FullName, "offer.sdp");
            File.WriteAllText(path, SdpCorpus.AsteriskOffer);
            var stderr = new StringWriter();

            Assert.Equal(Common.ExitCodes.InvalidArgument, SdpViewCommand.RunAsync(path, 0, false, stderr, CancellationToken.None).GetAwaiter().GetResult());
            Assert.Contains("line 1", stderr.ToString());

            Assert.Equal(Common.ExitCodes.InvalidArgument,
                SdpViewCommand.RunAsync(Path.Combine(folder.FullName, "none.jsonl"), 0, false, new StringWriter(), CancellationToken.None).GetAwaiter().GetResult());
        }
        finally
        {
            folder.Delete(true);
        }
    }

    // ---- The page's server ----

    [Theory]
    [InlineData("index.html", "SDP inspector")]
    [InlineData("styles.css", "--bg")]
    [InlineData("inspector.js", "buildModel")]
    [InlineData("model.js", "export function parseTrace")]
    [InlineData("sdpdiff.js", "export function sdpHtml")]
    public void ThePageIsInTheCli(string file, string has)
    {
        var bytes = SdpViewServer.ReadPageFile(file);
        Assert.NotNull(bytes);
        Assert.Contains(has, System.Text.Encoding.UTF8.GetString(bytes!));
    }

    [Theory]
    [InlineData("../SIPSorcery.Cli.dll")]
    [InlineData("..")]
    [InlineData("a/index.html")]
    [InlineData("a\\index.html")]
    [InlineData("none.js")]
    public void ThePageServesOnlyItsOwnFiles(string file)
        => Assert.Null(SdpViewServer.ReadPageFile(file));

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [Fact]
    public async Task ViewServesThePageAndTheTrace()
    {
        var (p, inputs, explanation) = Explain("chrome", SdpCorpus.ChromeOffer, "webrtc-av", false);
        var text = SdpTraceWriter.ForExplanation(p, inputs, explanation, true, _at);
        var port = FreePort();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var stderr = new StringWriter();
        var serving = SdpViewCommand.ServeAsync(text, "chrome.jsonl", port, false, stderr, cts.Token);

        using var http = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}/") };
        HttpResponseMessage page = null!;
        for (int i = 0; ; i++)
        {
            try
            {
                page = await http.GetAsync("/");
                break;
            }
            catch (HttpRequestException) when (i < 50 && !serving.IsCompleted)
            {
                await Task.Delay(100);
            }
        }

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        Assert.Contains("default-src 'self'", page.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("lanespage.js", await page.Content.ReadAsStringAsync());
        Assert.Contains("inspector.js", await http.GetStringAsync("/details.html"));

        var model = await http.GetAsync("/model.js");
        Assert.Equal(HttpStatusCode.OK, model.StatusCode);
        Assert.Equal("text/javascript", model.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/sdpdiff.js")).StatusCode);

        var trace = await http.GetAsync("/trace.jsonl");
        Assert.Equal(HttpStatusCode.OK, trace.StatusCode);
        Assert.Equal(text, await trace.Content.ReadAsStringAsync());
        Assert.Contains("chrome.jsonl", trace.Content.Headers.ContentDisposition?.ToString());

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/none.js")).StatusCode);
        // Windows' HTTP stack refuses this one itself, with a 403; elsewhere it's the page's 404.
        Assert.Contains((await http.GetAsync("/..%2fSIPSorcery.Cli.dll")).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden, HttpStatusCode.BadRequest });
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/page/index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.PostAsync("/", new StringContent("x"))).StatusCode);
        Assert.Contains($"http://localhost:{port}/", stderr.ToString());

        cts.Cancel();
        Assert.Equal(Common.ExitCodes.Ok, await serving);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public async Task ViewRefusesABadPort(int port)
        => Assert.Equal(Common.ExitCodes.InvalidArgument, await SdpViewCommand.ServeAsync("x", "x", port, false, new StringWriter(), CancellationToken.None));
}
