//-----------------------------------------------------------------------------
// Filename: SdpLabTests.cs
//
// Description: Tests for "sipsorcery sdp lab": loopback driven by the page's
// actions (a call, a hold, glare, a rollback, an SDP edited before it's sent,
// a track added), SIP against a SIPUserAgent in the same process (a call, our
// hold, their re-INVITE, a hang-up), the media each side sends and what the
// trace has of its packets, and the page server's lab endpoints.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 21 Dec 2026  Aaron Clauson   Created, for SDP inspector step 4.
// 22 Dec 2026  Aaron Clauson   The media and its packets, for step 6.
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
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorceryMedia.Abstractions;
using SIPSorcery.Net;
using SIPSorcery.SIP;
using SIPSorcery.SIP.App;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class SdpLabTests
{
    private static SdpLoopbackLab Loopback(SdpLabLog log, string ours = "webrtc-av", string theirs = "webrtc-audio")
        => new(SdpProfile.Load(ours), SdpProfile.Load(theirs), log, redact: true, NullLogger.Instance);

    private static Task<JsonObject> Act(SdpLab lab, string action, string? side = null, string? kind = null, string? value = null, string? sdp = null)
        => lab.ActAsync(new JsonObject { ["action"] = action, ["side"] = side, ["kind"] = kind, ["value"] = value, ["sdp"] = sdp });

    private static List<JsonObject> Events(SdpLabLog log, string kind)
        => SdpTraceReader.Read(log.Text, "lab").Events.Where(x => x["event"]?.GetValue<string>() == kind).ToList();

    private static string Describe(JsonObject e)
        => $"{(e["isLocal"]!.GetValue<bool>() ? "our" : "their")} {e["type"]} {e["result"]}";

    private static List<string> Descriptions(SdpLabLog log) => Events(log, "description").Select(Describe).ToList();

    private static List<string> Notes(SdpLabLog log) => Events(log, "note").Select(x => x["text"]!.GetValue<string>()).ToList();

    private static string IcePwd(string sdp) => Regex.Match(sdp, @"a=ice-pwd:(\S+)").Groups[1].Value is var pwd && pwd.Length > 0
        ? pwd
        : throw new InvalidOperationException("The SDP has no ICE password.");

    private static MediaStreamStatusEnum? AudioStatus(RTPSession session, bool remote = false)
    {
        var audio = session.GetMediaSnapshot().Streams.First(x => x.Kind == SDPMediaTypesEnum.audio);
        return remote ? audio.RemoteStatus : audio.LocalStatus;
    }

    [Fact]
    public async Task LoopbackOffersAndTheOtherSideAnswers()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log);

        var state = await Act(lab, "offer", "ours");

        Assert.Null(state["error"]);
        Assert.Equal(new[] { "our offer OK", "their answer OK" }, Descriptions(log));
        Assert.Equal("stable", state["sides"]!["ours"]!["signalingState"]!.GetValue<string>());

        // Our video has nothing to go to: the answer is recvonly, so we send only.
        var video = lab.Ours.GetMediaSnapshot().Streams.First(x => x.Kind == SDPMediaTypesEnum.video);
        Assert.Equal(MediaStreamStatusEnum.RecvOnly, video.RemoteStatus);

        // The other side's streams go in as peer events, and the trace is redacted.
        Assert.NotEmpty(Events(log, "peer"));
        Assert.True(SdpTraceReader.Read(log.Text, "lab").IsRedacted);
        Assert.DoesNotContain(IcePwd(((RTCPeerConnection)lab.Ours).localDescription.sdp.ToString()), log.Text);
        Assert.DoesNotContain(IcePwd(((RTCPeerConnection)lab.Theirs).localDescription.sdp.ToString()), log.Text);
    }

    [Fact]
    public async Task LoopbackHoldAndResume()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-audio", "webrtc-audio");

        await Act(lab, "offer", "ours");
        await Act(lab, "hold", "ours");

        Assert.Equal(MediaStreamStatusEnum.SendOnly, AudioStatus(lab.Ours));
        Assert.Equal(MediaStreamStatusEnum.RecvOnly, AudioStatus(lab.Ours, remote: true));
        Assert.Equal(MediaStreamStatusEnum.RecvOnly, AudioStatus(((SdpLoopbackLab)lab).Theirs));
        Assert.Contains(Events(log, "description"), x => x["label"]?.GetValue<string>() == "our offer (hold)");

        await Act(lab, "resume", "ours");

        Assert.Equal(MediaStreamStatusEnum.SendRecv, AudioStatus(lab.Ours));
        Assert.Equal(MediaStreamStatusEnum.SendRecv, AudioStatus(lab.Ours, remote: true));
        Assert.Equal(6, Descriptions(log).Count);
    }

    [Fact]
    public async Task LoopbackGlareIsSettledByAnImplicitRollback()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-audio", "webrtc-audio");
        await Act(lab, "offer", "ours");

        await Act(lab, "hold-before-sending", value: "on");
        await Act(lab, "offer", "ours");
        var state = await Act(lab, "offer", "theirs");

        Assert.NotNull(state["sides"]!["ours"]!["pending"]);
        Assert.NotNull(state["sides"]!["theirs"]!["pending"]);
        Assert.Equal("have_local_offer", state["sides"]!["theirs"]!["signalingState"]!.GetValue<string>());

        // Ours goes first: theirs rolls its own back to take it, and its answer waits.
        state = await Act(lab, "send", "ours");

        Assert.Null(state["error"]);
        Assert.Equal("answer", state["sides"]!["theirs"]!["pending"]!["type"]!.GetValue<string>());
        Assert.Contains(Notes(log), x => x.Contains("implicit rollback"));

        state = await Act(lab, "send", "theirs");

        Assert.Null(state["sides"]!["theirs"]!["pending"]);
        Assert.Equal("stable", state["sides"]!["ours"]!["signalingState"]!.GetValue<string>());
        Assert.Equal("stable", state["sides"]!["theirs"]!["signalingState"]!.GetValue<string>());
        Assert.Equal(new[] { "our offer OK", "their answer OK", "our offer OK", "their answer OK" }, Descriptions(log));
    }

    [Fact]
    public async Task LoopbackRollsBackAHeldOffer()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-audio", "webrtc-audio");
        await Act(lab, "offer", "ours");
        await Act(lab, "hold-before-sending", value: "on");
        await Act(lab, "offer", "ours");

        Assert.Contains(lab.State()["actions"]!.AsArray(), x => x!["action"]!.GetValue<string>() == "rollback" && x["side"]!.GetValue<string>() == "ours");

        var state = await Act(lab, "rollback", "ours");

        Assert.Null(state["error"]);
        Assert.Null(state["sides"]!["ours"]!["pending"]);
        Assert.Equal("stable", state["sides"]!["ours"]!["signalingState"]!.GetValue<string>());
        Assert.Equal("our rollback OK", Descriptions(log).Last());
    }

    [Fact]
    public async Task LoopbackSendsAnSdpEditedByHand()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-audio", "webrtc-audio");
        await Act(lab, "offer", "ours");
        await Act(lab, "hold-before-sending", value: "on");
        var state = await Act(lab, "offer", "theirs");

        var offer = state["sides"]!["theirs"]!["pending"]!["sdp"]!.GetValue<string>();
        var edited = offer.Replace("a=sendrecv", "a=sendonly");
        Assert.NotEqual(offer, edited);

        await Act(lab, "send", "theirs", sdp: edited);

        // We took what was sent, not what their session set.
        Assert.Equal(MediaStreamStatusEnum.SendOnly, AudioStatus(lab.Ours, remote: true));
        Assert.Equal(MediaStreamStatusEnum.RecvOnly, AudioStatus(lab.Ours));
        var note = Events(log, "note").Single(x => x["text"]!.GetValue<string>().StartsWith("Their offer was edited by hand"));
        Assert.Contains("a=sendonly", note["sdp"]!.GetValue<string>());
        Assert.DoesNotContain(IcePwd(edited), note["sdp"]!.GetValue<string>());

        // Ours, edited: the checks are on what was sent.
        state = await Act(lab, "send", "ours");
        state = await Act(lab, "offer", "ours");
        var ours = state["sides"]!["ours"]!["pending"]!["sdp"]!.GetValue<string>();
        await Act(lab, "send", "ours", sdp: Regex.Replace(ours, @"a=fingerprint:sha-256 \S+", "a=fingerprint:sha-256 not-hex"));

        var ourNote = Events(log, "note").Single(x => x["text"]!.GetValue<string>().StartsWith("Our offer was edited by hand"));
        Assert.Contains(ourNote["marks"]!.AsArray(), x => x!.GetValue<string>().StartsWith("S15"));
    }

    [Fact]
    public async Task LoopbackAddsVideoToTheirSide()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-av", "webrtc-audio");
        await Act(lab, "offer", "ours");

        await Act(lab, "add-track", "theirs", "video");
        await Act(lab, "offer", "theirs");

        var video = lab.Ours.GetMediaSnapshot().Streams.First(x => x.Kind == SDPMediaTypesEnum.video);
        Assert.Equal(MediaStreamStatusEnum.SendRecv, video.LocalStatus);
        Assert.Equal(MediaStreamStatusEnum.SendRecv, video.RemoteStatus);
        Assert.Equal("their offer OK", Descriptions(log)[2]);
    }

    [Fact]
    public async Task LoopbackPrefersACodec()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-audio", "webrtc-audio");

        var choice = lab.State()["actions"]!.AsArray().Single(x => x!["action"]!.GetValue<string>() == "prefer" && x["side"]!.GetValue<string>() == "ours");
        Assert.Equal("no preference", choice!["value"]!.GetValue<string>());
        Assert.Contains("PCMA", choice["choices"]!.AsArray().Select(x => x!.GetValue<string>()));

        await Act(lab, "prefer", "ours", "audio", "PCMA");
        await Act(lab, "offer", "ours");

        var offer = Events(log, "description")[0]["sdp"]!.GetValue<string>();
        Assert.Matches(@"m=audio \d+ \S+ 8 ", offer);
        var audio = lab.Ours.GetMediaSnapshot().Streams.First(x => x.Kind == SDPMediaTypesEnum.audio);
        Assert.Equal("PCMA/8000", audio.Sending.Rtpmap);

        choice = lab.State()["actions"]!.AsArray().Single(x => x!["action"]!.GetValue<string>() == "prefer" && x["side"]!.GetValue<string>() == "ours");
        Assert.Equal("PCMA", choice!["value"]!.GetValue<string>());

        var state = await Act(lab, "prefer", "ours", "audio", "OPUS");
        Assert.Contains("has no OPUS", state["error"]!.GetValue<string>());

        // Without a preference the next offer keeps the order that was agreed.
        await Act(lab, "prefer", "ours", "audio", "no preference");
        Assert.Null(lab.Ours.GetMediaSnapshot().Streams.First(x => x.Kind == SDPMediaTypesEnum.audio).CodecPreferences?.FirstOrDefault());
        await Act(lab, "offer", "ours");
        Assert.Matches(@"m=audio \d+ \S+ 8 ", Events(log, "description")[2]["sdp"]!.GetValue<string>());
    }

    /// <summary>
    /// A stream has its controls under its name, as a browser's transceivers do: stopped, it can be started again, and
    /// without its track it can have another on the same m-line, but for SIP. Each control is sent as the state has it, as
    /// the page does.
    /// </summary>
    [Theory]
    [InlineData("webrtc-av", "ours")]
    [InlineData("webrtc-av", "theirs")]
    [InlineData("sip-av", "ours")]
    public async Task AStreamsControlsStayWithIt(string profile, string side)
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, profile, profile);
        var session = side == "ours" ? lab.Ours : lab.Theirs;
        var isWebRtc = session is RTCPeerConnection;
        await Act(lab, "offer", side);

        var names = Groups();
        Assert.Equal(2, names.Length);
        Assert.StartsWith(isWebRtc ? "audio mid " : "audio", names[0]);
        Assert.StartsWith(isWebRtc ? "video mid " : "video", names[1]);
        Assert.Equal(new[] { "Stop it", "Remove its track" }, Buttons(names[1]));

        await Click(names[0], "Stop it");
        await Act(lab, "offer", side);
        Assert.Equal((MediaStreamStatusEnum.Inactive, MediaStreamStatusEnum.SendRecv), (Status(0), Status(1)));
        Assert.Equal(new[] { "Start it again", "Remove its track" }, Buttons(names[0]));

        await Click(names[0], "Start it again");
        await Act(lab, "offer", side);
        Assert.Equal(MediaStreamStatusEnum.SendRecv, Status(0));

        await Click(names[1], "Remove its track");

        if (!isWebRtc)
        {
            // SIP's has port 0 from then on, and another has an m-line of its own.
            await Act(lab, "offer", side);
            Assert.Equal(names[..1], Groups());
            await Act(lab, "add-track", side, "video");
            await Act(lab, "offer", side);
            var offer = Events(log, "description").Last(x => x["type"]!.GetValue<string>() == "offer")["sdp"]!.GetValue<string>();
            Assert.Matches(@"(?s)m=audio [1-9].*m=video 0 .*m=video [1-9].*a=sendrecv", offer);
            Assert.Equal(new[] { names[0], "video 2" }, Groups());
            return;
        }

        Assert.Equal(new[] { "Add a track" }, Buttons(names[1]));
        await Act(lab, "offer", side);
        Assert.Equal(MediaStreamStatusEnum.RecvOnly, Status(1));
        Assert.Equal(new[] { "Stop it", "Add a track" }, Buttons(names[1]));

        await Click(names[1], "Add a track");
        await Act(lab, "offer", side);
        Assert.Equal(MediaStreamStatusEnum.SendRecv, Status(1));
        Assert.Equal(names, Groups());

        JsonObject[] Controls() => lab.State()["actions"]!.AsArray().Select(x => x!.AsObject())
            .Where(x => x["side"]?.GetValue<string>() == side && x["group"] != null).ToArray();
        string[] Groups() => Controls().Select(x => x["group"]!.GetValue<string>()).Distinct().ToArray();
        string[] Buttons(string group) => Controls().Where(x => x["group"]!.GetValue<string>() == group && x["choices"] == null)
            .Select(x => x["label"]!.GetValue<string>()).ToArray();
        MediaStreamStatusEnum? Status(int place) => session.GetMediaSnapshot().Streams[place].LocalStatus;

        async Task Click(string group, string label)
        {
            var control = Controls().Single(x => x["group"]!.GetValue<string>() == group && x["label"]!.GetValue<string>() == label);
            var state = await lab.ActAsync(new JsonObject(new[] { "action", "side", "kind", "target", "value" }
                .Select(x => KeyValuePair.Create(x, control[x]?.DeepClone()))));
            Assert.Null(state["error"]);
        }
    }

    /// <summary>Two streams of a kind each have controls, and what the library can only do to the first is only the first's.</summary>
    [Fact]
    public async Task ASecondStreamOfAKindHasControlsOfItsOwn()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-audio", "webrtc-audio");
        await Act(lab, "add-track", "ours", "audio");
        await Act(lab, "offer", "ours");

        var controls = lab.State()["actions"]!.AsArray().Where(x => x!["side"]?.GetValue<string>() == "ours" && x["group"] != null).ToList();
        Assert.Equal(2, controls.Select(x => x!["group"]!.GetValue<string>()).Distinct().Count());
        Assert.DoesNotContain(controls, x => x!["target"]!.GetValue<string>() == "1" && x["action"]!.GetValue<string>() == "direction");

        var second = new JsonObject { ["action"] = "prefer", ["side"] = "ours", ["kind"] = "audio", ["target"] = "1", ["value"] = "PCMA" };
        Assert.Null((await lab.ActAsync(second))["error"]);
        await Act(lab, "offer", "ours");
        var lines = Events(log, "description")[2]["sdp"]!.GetValue<string>().Split("\r\n").Where(x => x.StartsWith("m=audio")).ToArray();
        Assert.Matches(@"m=audio \d+ \S+ 0 ", lines[0]);
        Assert.Matches(@"m=audio \d+ \S+ 8 ", lines[1]);

        second = new JsonObject { ["action"] = "direction", ["side"] = "ours", ["kind"] = "audio", ["target"] = "1", ["value"] = "inactive" };
        Assert.Contains("first audio stream only", (await lab.ActAsync(second))["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task AnActionThatCantBeTakenIsTheStatesError()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log);

        var state = await Act(lab, "send", "ours");
        Assert.Contains("nothing waiting", state["error"]!.GetValue<string>());

        state = await Act(lab, "offer", "nobody");
        Assert.Contains("isn't a side", state["error"]!.GetValue<string>());

        state = await Act(lab, "dance");
        Assert.Contains("isn't something loopback does", state["error"]!.GetValue<string>());

        // The next action clears it.
        state = await Act(lab, "offer", "ours");
        Assert.Null(state["error"]);
    }

    [Fact]
    public void TheOptionsAreChecked()
    {
        using var log = new SdpLabLog();
        Assert.Throws<SdpLabException>(() => SdpLabCommand.Create(new SdpLabCommand.Options(), log, NullLogger.Instance));
        Assert.Throws<SdpLabException>(() => SdpLabCommand.Create(new SdpLabCommand.Options { Loopback = true, Sip = true }, log, NullLogger.Instance));
        Assert.Throws<SdpLabException>(() => SdpLabCommand.Create(
            new SdpLabCommand.Options { Loopback = true, Profile = "webrtc-av", PeerProfile = "sip-av" }, log, NullLogger.Instance));
        Assert.Throws<SdpLabException>(() => SdpLabCommand.Create(
            new SdpLabCommand.Options { Sip = true, Destination = "sip:a@127.0.0.1", Profile = "webrtc-av" }, log, NullLogger.Instance));
        Assert.Throws<SdpLabException>(() => SdpLabCommand.Create(
            new SdpLabCommand.Options { Sip = true, Destination = "sip:a@127.0.0.1", Listen = 5060 }, log, NullLogger.Instance));
        Assert.Throws<SdpLabException>(() => SdpLabCommand.Create(
            new SdpLabCommand.Options { Loopback = true, Username = "a" }, log, NullLogger.Instance));
    }

    // ---- The media, and its packets ----

    /// <summary>A stream of the last observed event, as "in out payload types in/payload types out", or null for none yet.</summary>
    private static string? Observed(SdpLabLog log, string kind)
        => Events(log, "observed").LastOrDefault()?["streams"]!.AsArray().FirstOrDefault(x => x!["kind"]!.GetValue<string>() == kind) is JsonNode stream
            ? $"{stream["in"]?.GetValue<string>() ?? "-"} {stream["out"]?.GetValue<string>() ?? "-"} " +
                $"{string.Join(",", stream["counters"]!["packetsInByPayloadType"]!.AsObject().Select(x => x.Key))}/" +
                string.Join(",", stream["counters"]!["packetsOutByPayloadType"]!.AsObject().Select(x => x.Key))
            : null;

    [Theory]
    [InlineData("webrtc-av-opus", 111, 96)]     // Opus and VP8
    [InlineData("sip-av", 0, 96)]               // PCMU and VP8, with no peer connection
    [InlineData("sip-audio-sdes", 0, null)]
    [InlineData("webrtc-video-levels", 0, 98)]  // VP9
    [InlineData("""{ "session": "sip", "tracks": [ { "kind": "audio", "formats": [ "9 G722/8000" ] }, { "kind": "video", "formats": [ "45 AV1/90000" ] } ] }""", 9, 45)]
    [InlineData("""{ "session": "sip", "tracks": [ { "kind": "video", "formats": [ "96 VP8/90000" ] } ] }""", null, 96)]
    public async Task BothSidesSendAToneAndATestCard(string profile, int? audio, int? video)
    {
        SdpProfile Profile() => profile.StartsWith('{') ? SdpProfile.Parse(profile) : SdpProfile.Load(profile);
        using var log = new SdpLabLog();
        using var lab = new SdpLoopbackLab(Profile(), Profile(), log, redact: true, NullLogger.Instance);

        await Act(lab, "offer", "ours");
        await WaitFor(() => (audio == null || Observed(log, "audio") == $"Flowing Flowing {audio}/{audio}") &&
            (video == null || Observed(log, "video") == $"Flowing Flowing {video}/{video}"), "packets both ways", 15);

        // Nothing's wrong with them, and redaction leaves their times as they are.
        var last = Events(log, "observed").Last();
        Assert.All(last["streams"]!.AsArray(), x => Assert.Empty(x!["checks"]!.AsArray()));
        Assert.Equal(DateTime.UtcNow, last["streams"]![0]!["counters"]!["lastIn"]!.GetValue<DateTime>().ToUniversalTime(), TimeSpan.FromMinutes(1));

        // On hold they stop, and ours go on.
        await Act(lab, "hold", "ours");
        await WaitFor(() => Observed(log, audio == null ? "video" : "audio")!.StartsWith("- Flowing"), "the hold", 15);
    }

    [Fact]
    public async Task WithAnOfferOutNothingsHeldAgainstThePackets()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-audio", "webrtc-audio");
        await Act(lab, "offer", "ours");
        await WaitFor(() => Observed(log, "audio")?.StartsWith("Flowing Flowing") == true, "packets both ways", 15);

        await Act(lab, "hold-before-sending", value: "on");
        await Act(lab, "offer", "ours");
        await Task.Delay(1500);
        var events = SdpTraceReader.Read(log.Text, "lab").Events.Select(x => x["event"]!.GetValue<string>()).ToList();
        Assert.DoesNotContain("observed", events.Skip(events.LastIndexOf("description")));
    }

    // ---- SIP ----

    private static async Task WaitFor(Func<bool> condition, string what, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException($"Timed out waiting for {what}.");
            }

            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task SipCallsHoldsTakesTheirReinviteAndHangsUp()
    {
        var farTransport = new SIPTransport();
        var farChannel = new SIPUDPChannel(new IPEndPoint(IPAddress.Loopback, 0));
        farTransport.AddSIPChannel(farChannel);
        var far = new SIPUserAgent(farTransport, null, isTransportExclusive: true);
        // Not bound to loopback: its answer has this machine's address on the network.
        var farSession = new RTPSession(false, false, false);
        farSession.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMU)));
        far.OnIncomingCall += async (ua, request) =>
        {
            var uas = ua.AcceptCall(request);
            await ua.Answer(uas, farSession);
        };

        try
        {
            using var log = new SdpLabLog();
            var options = new SdpLabCommand.Options
            {
                Sip = true,
                Destination = $"sip:far@127.0.0.1:{farChannel.ListeningEndPoint.Port}",
                Profile = "sip-audio",
            };
            using var lab = (SdpSipLab)SdpLabCommand.Create(options, log, NullLogger.Instance);

            await lab.StartAsync();
            await WaitFor(() => lab.IsCallUp && far.IsCallActive, "the call");

            Assert.Equal(new[] { "our offer OK", "their answer OK" }, Descriptions(log));
            Assert.Equal("up", lab.State()["call"]!["state"]!.GetValue<string>());
            Assert.Contains(Notes(log), x => x.StartsWith("Our offer went in the INVITE"));
            Assert.StartsWith("200", Events(log, "description")[1]["source"]!.GetValue<string>());

            // Our tone gets to them, and they've nothing for us.
            await WaitFor(() => farSession.AudioStream.GetCounters().PacketsIn > 0 && Observed(log, "audio") == "Waiting Flowing /0", "the tone");

            // Our hold: a re-INVITE, the far end's answer recvonly.
            var state = await Act(lab, "hold");
            Assert.Null(state["error"]);
            await WaitFor(() => Descriptions(log).Count == 4, "the hold's answer");
            Assert.Equal(MediaStreamStatusEnum.SendOnly, AudioStatus(lab.Ours));
            Assert.Equal("our offer (hold)", Events(log, "description")[2]["label"]!.GetValue<string>());

            await Act(lab, "resume");
            await WaitFor(() => Descriptions(log).Count == 6, "the resume's answer");

            // Their re-INVITE: their offer, labelled with the INVITE it came in, and our answer.
            far.PutOnHold();
            await WaitFor(() => Descriptions(log).Count == 8, "their re-INVITE");
            var theirs = Events(log, "description")[6];
            Assert.Equal("their offer OK", Describe(theirs));
            Assert.StartsWith("INVITE", theirs["source"]!.GetValue<string>());
            await WaitFor(() => lab.State()["call"]!["heldByThem"]!.GetValue<bool>(), "their hold to show");

            await Act(lab, "hangup");
            await WaitFor(() => !far.IsCallActive, "the far end to hang up");

            Assert.Equal("ended", lab.State()["call"]!["state"]!.GetValue<string>());
            Assert.Contains("Call: we hung up.", Notes(log));
            Assert.DoesNotContain("Call: they hung up.", Notes(log));
            Assert.Empty(lab.State()["actions"]!.AsArray());
        }
        finally
        {
            far.Dispose();
            farSession.Close("done");
            farTransport.Shutdown();
        }
    }

    [Fact]
    public async Task SipWaitsForACallAndAnswersIt()
    {
        var port = FreePort(ProtocolType.Udp);
        using var log = new SdpLabLog();
        using var lab = (SdpSipLab)SdpLabCommand.Create(
            new SdpLabCommand.Options { Sip = true, Listen = port, Profile = "sip-audio" }, log, NullLogger.Instance);
        await lab.StartAsync();
        Assert.Equal("waiting", lab.State()["call"]!["state"]!.GetValue<string>());

        var callerTransport = new SIPTransport();
        var caller = new SIPUserAgent(callerTransport, null);
        var callerSession = new RTPSession(false, false, false, IPAddress.Loopback);
        callerSession.addTrack(new MediaStreamTrack(new AudioFormat(SDPWellKnownMediaFormatsEnum.PCMA)));

        try
        {
            Assert.True(await caller.Call($"sip:lab@127.0.0.1:{port}", null, null, callerSession));
            await WaitFor(() => lab.IsCallUp, "the lab to answer");

            Assert.Equal(new[] { "their offer OK", "our answer OK" }, Descriptions(log));
            Assert.StartsWith("INVITE", Events(log, "description")[0]["source"]!.GetValue<string>());
            Assert.Contains(Notes(log), x => x.StartsWith("Our answer went in the 200"));

            caller.Hangup();
            await WaitFor(() => lab.State()["call"]!["state"]!.GetValue<string>() == "ended", "the lab to see the hang-up");
            Assert.Contains("Call: they hung up.", Notes(log));
        }
        finally
        {
            caller.Dispose();
            callerSession.Close("done");
            callerTransport.Shutdown();
        }
    }

    // ---- The page server ----

    private static int FreePort(ProtocolType protocol = ProtocolType.Tcp)
    {
        if (protocol == ProtocolType.Tcp)
        {
            using var any = new TcpListener(IPAddress.Any, 0);
            any.Start();
            return ((IPEndPoint)any.LocalEndpoint).Port;
        }

        for (var i = 0; ; i++)
        {
            // SIP listens on both. At random, and not the next one that's free: Windows reserves ports a hundred at a time,
            // UDP's and TCP's apart, and there can be several hundred in a row.
            var port = Random.Shared.Next(20000, 49000);

            try
            {
                using var tcp = new TcpListener(IPAddress.Any, port);
                tcp.Start();
                using var udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                return port;
            }
            catch (SocketException) when (i < 100)
            {
                // Taken, or reserved, so another is tried.
            }
        }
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
    public async Task ThePageServerHasTheLabsStateEventsAndActions()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log);
        var port = FreePort();
        using var server = new SdpViewServer(port, lab, "lab.jsonl");
        server.Start();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var lab0 = $"{server.Url}lab";

        var state = JsonNode.Parse(await http.GetStringAsync(lab0))!.AsObject();
        Assert.Equal("loopback", state["mode"]!.GetValue<string>());
        Assert.NotEmpty(state["actions"]!.AsArray());

        // An action from anywhere but the page, or not JSON, is turned away.
        var action = "{\"action\":\"offer\",\"side\":\"ours\"}";
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Post(lab0, action, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Post(lab0, action, "http://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await http.SendAsync(Post(lab0, action, server.Origin, "text/plain"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(Post(lab0, "[1]", server.Origin))).StatusCode);
        Assert.Empty(Events(log, "description"));

        var response = await http.SendAsync(Post(lab0, action, server.Origin));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]);
        Assert.Equal(2, Events(log, "description").Count);

        // The trace as it's written, and the events: its lines from the one asked for, and the state. The packets are
        // being counted meanwhile, so there can be more of them each time.
        var written = log.Text;
        Assert.StartsWith(written, await http.GetStringAsync($"{server.Url}trace.jsonl"), StringComparison.Ordinal);

        var count = log.Count;
        using var events = await http.GetAsync($"{server.Url}lab/events?from=1", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal("text/event-stream", events.Content.Headers.ContentType?.MediaType);
        using var reader = new StreamReader(await events.Content.ReadAsStreamAsync());
        var seen = new List<string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        while (!seen.Contains("event: lab"))
        {
            var line = await reader.ReadLineAsync(cts.Token);
            Assert.NotNull(line);
            seen.Add(line!);
        }

        Assert.Equal("id: 1", seen.First(x => x.StartsWith("id: ")));
        Assert.DoesNotContain("id: 0", seen);
        Assert.InRange(seen.Count(x => x.StartsWith("data: {\"event\"")), count - 1, log.Count - 1);

        // A trace's page has no lab.
        using var viewer = new SdpViewServer(FreePort(), log.Text, "lab.jsonl");
        viewer.Start();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{viewer.Url}lab")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await http.SendAsync(Post($"{viewer.Url}lab", action, viewer.Origin))).StatusCode);
    }

    private static int Version(JsonObject state) => state["version"]!.GetValue<int>();

    [Fact]
    public async Task AStatesVersionGoesUpWhenTheStateChanges()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log, "webrtc-audio", "webrtc-audio");

        // Reading it changes nothing, and nor does a line in the trace.
        var first = lab.State();
        lab.Note("A line in the trace.");
        Assert.Equal(first.ToJsonString(), lab.State().ToJsonString());

        var held = await Act(lab, "hold-before-sending", value: "on");
        Assert.True(Version(held) > Version(first));

        // Back to what it was, it's a new state all the same: an older one mustn't be taken for it.
        var again = await Act(lab, "hold-before-sending", value: "off");
        Assert.True(Version(again) > Version(held));
        again["version"] = Version(first);
        Assert.Equal(first.ToJsonString(), again.ToJsonString());

        // An error is part of it.
        var failed = await Act(lab, "send", "ours");
        Assert.NotNull(failed["error"]);
        Assert.True(Version(failed) > Version(held));
    }

    [Fact]
    public async Task ThePageServerPushesAStateOnlyWhenItChanges()
    {
        using var log = new SdpLabLog();
        using var lab = Loopback(log);
        using var server = new SdpViewServer(FreePort(), lab, "lab.jsonl");
        server.Start();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var events = await http.GetAsync($"{server.Url}lab/events?from=0", HttpCompletionOption.ResponseHeadersRead);
        using var reader = new StreamReader(await events.Content.ReadAsStreamAsync());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var pushed = new List<JsonObject>();

        // Reads the events up to and including the first line of data that's wanted, keeping the states.
        async Task ReadTo(Func<JsonObject, bool> isWanted)
        {
            var name = string.Empty;

            while (true)
            {
                var line = await reader.ReadLineAsync(cts.Token) ?? throw new EndOfStreamException();

                if (line.StartsWith("data: "))
                {
                    var data = JsonNode.Parse(line["data: ".Length..])!.AsObject();

                    if (name == "event: lab")
                    {
                        pushed.Add(data);
                    }

                    if (isWanted(data))
                    {
                        return;
                    }
                }

                name = line;
            }
        }

        // A state is what has actions: the trace's header has a version as well.
        await ReadTo(x => x["actions"] != null);

        // Lines go one at a time, each a turn of the stream, and the state isn't sent again with them.
        for (var i = 0; i < 5; i++)
        {
            lab.Note($"Line {i}.");
            await ReadTo(x => x["text"]?.GetValue<string>() == $"Line {i}.");
        }

        Assert.Single(pushed);

        // What the page has last is the newest there is: the last push's version is the answer's or a later one.
        var response = await http.SendAsync(Post($"{server.Url}lab", "{\"action\":\"offer\",\"side\":\"ours\"}", server.Origin));
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        await ReadTo(x => x["actions"] != null && Version(x) >= Version(answer));

        Assert.True(Version(answer) > Version(pushed[0]));
        Assert.Equal(pushed.Select(Version).Distinct().Order(), pushed.Select(Version));
        Assert.Equal(lab.State().ToJsonString(), pushed[^1].ToJsonString());

        // Nor is it sent with what the packets show, a line the lab writes by itself: a state would be before the note.
        var count = pushed.Count;
        await ReadTo(x => x["event"]?.GetValue<string>() == "observed");
        lab.Note("After the packets.");
        await ReadTo(x => x["text"]?.GetValue<string>() == "After the packets.");
        Assert.Equal(count, pushed.Count);
    }

    /// <summary>A file another writer has open.</summary>
    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public void TheLabsTraceGoesToAFileAsWell()
    {
        var path = Path.GetTempFileName();

        try
        {
            using (var log = new SdpLabLog(new StreamWriter(path) { NewLine = "\n" }))
            using (var lab = Loopback(log))
            {
                lab.ActAsync(new JsonObject { ["action"] = "offer", ["side"] = "ours" }).GetAwaiter().GetResult();
                // The watch can add a line between the two.
                Assert.StartsWith(log.Text, ReadShared(path), StringComparison.Ordinal);
            }

            var trace = SdpTraceReader.Read(File.ReadAllText(path), "lab.jsonl");
            Assert.Equal("loopback", trace.Header["ours"]!["mode"]!.GetValue<string>());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ATraceFileThatCantBeWrittenStopsAndThePageGoesOn()
    {
        var file = new FullDisk(lines: 2);
        var told = new List<Exception>();

        using var log = new SdpLabLog(file, told.Add);
        using var lab = Loopback(log);
        var (_, _, next) = log.Since(0);
        var state = await Act(lab, "offer", "ours");

        Assert.Null(state["error"]);
        Assert.Equal(new[] { "our offer OK", "their answer OK" }, Descriptions(log));
        Assert.True(next.IsCompleted);
        Assert.Equal("The disk is full.", Assert.Single(told).Message);
        Assert.Equal(log.Since(0).Lines.Take(2), file.Written);
        Assert.True(file.IsDisposed);
    }

    /// <summary>A file with room for so many lines, whose Dispose fails as well, as a StreamWriter's does.</summary>
    private sealed class FullDisk(int lines) : TextWriter
    {
        public List<string?> Written { get; } = new();

        public bool IsDisposed { get; private set; }

        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value)
        {
            if (Written.Count == lines)
            {
                throw new IOException("The disk is full.");
            }

            Written.Add(value);
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            throw new IOException("The disk is full.");
        }
    }
}
