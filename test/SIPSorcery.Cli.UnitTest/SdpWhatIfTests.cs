//-----------------------------------------------------------------------------
// Filename: SdpWhatIfTests.cs
//
// Description: Tests for what the inspector page is told of two SDPs that
// weren't exchanged as they are (SdpWhatIf). For two that were, it has to say
// what the session that exchanged them did.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 22 Dec 2026  Aaron Clauson   Created, for the inspector's four lanes.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Cli.Commands.Sdp;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class SdpWhatIfTests
{
    /// <summary>What the page draws from a snapshot, a line for each m-line that's open in both SDPs: it shows one with
    /// port 0 as closed, whatever the session has for it.</summary>
    private static string Streams(JsonNode? snapshot, params JsonObject[] descriptions)
        => string.Join("\n", (snapshot?["streams"]?.AsArray() ?? new JsonArray())
            .Where(x => x!["remoteMLineIndex"] != null && descriptions.All(y => SdpChecks.MediaLines(y["sdp"]!.GetValue<string>())[x["remoteMLineIndex"]!.GetValue<int>()][1] != "0"))
            .OrderBy(x => x!["remoteMLineIndex"]!.GetValue<int>())
            .Select(x => $"{x!["remoteMLineIndex"]} {x["kind"]}: {x["localStatus"]}/{x["remoteStatus"]}{(x["isRejected"]!.GetValue<bool>() ? " rejected" : "")}, " +
                $"sending {x["sending"]?["rtpmap"]} {x["sending"]?["payloadType"]}, agreed {string.Join(" ", x["agreed"]?.AsArray().Select(y => y!["payloadType"]!.ToString()) ?? Array.Empty<string>())}"));

    /// <summary>Each exchange of a trace that was completed: the offer, the answer, and the snapshot after it.</summary>
    private static IEnumerable<(JsonObject Offer, JsonObject Answer, JsonNode? Snapshot)> Exchanges(string trace)
    {
        JsonObject? offer = null, answer = null;

        foreach (var e in SdpTraceReader.Read(trace, "trace").Events)
        {
            switch (e["event"]!.GetValue<string>())
            {
                case "description":
                    offer = e["type"]!.GetValue<string>() == "offer" ? e : e["type"]!.GetValue<string>() == "rollback" ? null : offer;
                    answer = e["type"]!.GetValue<string>() == "answer" ? e : null;
                    break;

                case "snapshot" when answer != null && offer != null && e["cause"]!.GetValue<string>() == "description":
                    yield return (offer, answer, e["snapshot"]);
                    offer = answer = null;
                    break;
            }
        }
    }

    private static async Task<JsonObject> Negotiate(JsonObject offer, JsonObject answer, bool webRtc)
    {
        var weOffer = offer["isLocal"]!.GetValue<bool>();
        var (ours, theirs) = weOffer ? (offer, answer) : (answer, offer);
        return await SdpWhatIf.NegotiateAsync(new JsonObject
        {
            ["webRtc"] = webRtc, ["weOffer"] = weOffer, ["ours"] = ours["sdp"]!.GetValue<string>(), ["theirs"] = theirs["sdp"]!.GetValue<string>(),
        });
    }

    private static List<string> Marks(JsonNode result) => result["marks"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();

    private static Task<JsonObject> Act(SdpLab lab, string action, string? side = null, string? kind = null, string? value = null)
        => lab.ActAsync(new JsonObject { ["action"] = action, ["side"] = side, ["kind"] = kind, ["value"] = value });

    /// <summary>A loopback lab's first exchange, which we offer.</summary>
    private static async Task<(JsonObject Offer, JsonObject Answer)> FirstExchange(string ours = "webrtc-av", string theirs = "webrtc-av")
    {
        using var log = new SdpLabLog();
        using var lab = new SdpLoopbackLab(SdpProfile.Load(ours), SdpProfile.Load(theirs), log, redact: true, NullLogger.Instance);
        await Act(lab, "offer", "ours");
        var (offer, answer, _) = Assert.Single(Exchanges(log.Text));
        return (offer, answer);
    }

    /// <summary>A description with its SDP edited, which has to change it.</summary>
    private static JsonObject Edit(JsonObject description, string from, string to)
    {
        var sdp = description["sdp"]!.GetValue<string>();
        Assert.Contains(from, sdp);
        var edited = description.DeepClone().AsObject();
        edited["sdp"] = sdp.Replace(from, to);
        return edited;
    }

    /// <summary>
    /// Every exchange of a call that holds, resumes, adds a stream, closes one and has offers from both sides: a new
    /// session given its two SDPs ends up with the streams the lab's did, and the same standards marks.
    /// </summary>
    [Theory]
    [InlineData("webrtc-av", "webrtc-av", true)]
    [InlineData("webrtc-av-opus", "webrtc-audio", true)]
    [InlineData("sip-av", "sip-av", false)]
    public async Task TwoSdpsThatWereExchangedComeOutAsTheyDid(string ours, string theirs, bool webRtc)
    {
        using var log = new SdpLabLog();
        using var lab = new SdpLoopbackLab(SdpProfile.Load(ours), SdpProfile.Load(theirs), log, redact: true, NullLogger.Instance);

        await Act(lab, "offer", "ours");
        await Act(lab, "direction", "ours", "audio", "sendonly");
        await Act(lab, "offer", "ours");
        await Act(lab, "direction", "ours", "audio", "sendrecv");
        await Act(lab, "add-track", "theirs", "audio");
        await Act(lab, "offer", "theirs");
        await Act(lab, "remove-track", "ours", "video");
        await Act(lab, "offer", "ours");
        await Act(lab, "offer", "theirs");

        var exchanges = Exchanges(log.Text).ToList();
        Assert.Equal(5, exchanges.Count);

        foreach (var (offer, answer, snapshot) in exchanges)
        {
            var result = await Negotiate(offer, answer, webRtc);

            Assert.Equal("OK", result["result"]!.GetValue<string>());
            Assert.Equal(Streams(snapshot, offer, answer), Streams(result["snapshot"], offer, answer));
            Assert.Equal(Marks(offer).Concat(Marks(answer)).Order(), Marks(result).Order());
        }
    }

    [Fact]
    public async Task AnAnswerWithNoCodecInCommonIsRefused()
    {
        var (offer, answer) = await FirstExchange("sip-audio", "sip-audio");
        var edited = answer.DeepClone().AsObject();
        edited["sdp"] = string.Join("\r\n", answer["sdp"]!.GetValue<string>().ReplaceLineEndings("\n").Split('\n')
            .Where(x => !x.StartsWith("a=rtpmap", StringComparison.Ordinal) && !x.StartsWith("a=fmtp", StringComparison.Ordinal))
            .Select(x => x.StartsWith("m=audio", StringComparison.Ordinal) ? "m=audio 5000 RTP/AVP 18" : x));

        var result = await Negotiate(offer, edited, false);

        Assert.Equal("AudioIncompatible", result["result"]!.GetValue<string>());
        Assert.NotEmpty(result["failureReason"]!.GetValue<string>());
        Assert.Contains(Marks(result), x => x.StartsWith("theirs RFC 3264 section 6.1", StringComparison.Ordinal) && x.Contains("no format in common"));
    }

    /// <summary>An answer that sends to an offer that only sends: taken, but not as it says.</summary>
    [Fact]
    public async Task AnAnswerThatDoesntFitTheOffersDirectionIsMarked()
    {
        var (offer, answer) = await FirstExchange("sip-audio", "sip-audio");

        var result = await Negotiate(Edit(offer, "a=sendrecv", "a=sendonly"), Edit(answer, "a=sendrecv", "a=sendonly"), false);

        Assert.Equal("OK", result["result"]!.GetValue<string>());
        Assert.Contains("theirs RFC 3264 section 6.1: m= line 0 is offered sendonly and answered sendonly.", Marks(result));

        // The other way about, it's our answer that doesn't fit.
        var ours = await Negotiate(Theirs(Edit(offer, "a=sendrecv", "a=recvonly")), Ours(Edit(answer, "a=sendrecv", "a=recvonly")), false);
        Assert.Contains("new RFC 3264 section 6.1: m= line 0 is offered recvonly and answered recvonly.", Marks(ours));
    }

    [Theory]
    [InlineData("a=setup:actpass", "answered a=setup:actpass, and an answer has to choose active or passive")]
    [InlineData("a=setup:active", null)]
    public async Task AnAnswerHasToChooseItsDtlsRole(string setup, string? mark)
    {
        var (offer, answer) = await FirstExchange();

        var marks = Marks(await Negotiate(offer, Edit(answer, "a=setup:active", setup), true));

        if (mark != null)
        {
            Assert.Contains(marks, x => x.Contains(mark));
        }
        else
        {
            Assert.Empty(marks);
        }

        Assert.Contains(Marks(await Negotiate(Edit(offer, "a=setup:actpass", "a=setup:active"), answer, true)), x => x.Contains("so DTLS can't start"));
    }

    [Theory]
    [InlineData("", "it's empty")]
    [InlineData("hello", "no m= line")]
    [InlineData("v=0\r\no=- 1 1 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\n", "no m= line")]
    public async Task AnSdpThatCantBeReadSaysSo(string sdp, string reason)
    {
        var (offer, answer) = await FirstExchange("sip-audio", "sip-audio");
        var bad = answer.DeepClone().AsObject();
        bad["sdp"] = sdp;

        var theirs = await Negotiate(offer, bad, false);
        Assert.Equal("Error", theirs["result"]!.GetValue<string>());
        Assert.StartsWith("Their SDP can't be read", theirs["failureReason"]!.GetValue<string>());
        Assert.Contains(reason, theirs["failureReason"]!.GetValue<string>());

        var ours = await Negotiate(Theirs(offer), Ours(bad), false);
        Assert.StartsWith("Our SDP can't be read", ours["failureReason"]!.GetValue<string>());
    }

    [Fact]
    public async Task ThePageAsksTheServerThatServesIt()
    {
        var (offer, answer) = await FirstExchange();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        using var server = new SdpViewServer(port, "a trace", "trace.jsonl");
        server.Start();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        async Task<(HttpStatusCode Status, JsonNode? Body)> Post(string body, string? origin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, server.Url + SdpViewServer.NEGOTIATE_PATH[1..]) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            if (origin != null)
            {
                request.Headers.Add("Origin", origin);
            }
            using var response = await http.SendAsync(request);
            return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync()));
        }

        var body = new JsonObject { ["webRtc"] = true, ["weOffer"] = true, ["ours"] = offer["sdp"]!.GetValue<string>(), ["theirs"] = answer["sdp"]!.GetValue<string>() };

        Assert.Equal(HttpStatusCode.Forbidden, (await Post(body.ToJsonString(), null)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(body.ToJsonString(), "http://evil.example")).Status);

        var (status, result) = await Post(body.ToJsonString(), server.Origin);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("OK", result!["result"]!.GetValue<string>());
        Assert.Equal(2, result["snapshot"]!["streams"]!.AsArray().Count(x => x!["remoteMLineIndex"] != null));

        body.Remove("theirs");
        var (missing, error) = await Post(body.ToJsonString(), server.Origin);
        Assert.Equal(HttpStatusCode.BadRequest, missing);
        Assert.Equal("The request has no theirs.", error!["error"]!.GetValue<string>());
    }

    private static JsonObject Ours(JsonObject description) => From(description, true);

    private static JsonObject Theirs(JsonObject description) => From(description, false);

    private static JsonObject From(JsonObject description, bool isLocal)
    {
        var e = description.DeepClone().AsObject();
        e["isLocal"] = isLocal;
        return e;
    }
}
