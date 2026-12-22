//-----------------------------------------------------------------------------
// Filename: SdpPacketWatchTests.cs
//
// Description: Tests of what sdp lab makes of a session's packets against what
// was agreed (SdpPacketWatch, SdpBrowserView). The session is a real one with
// a socket for a far end, that sends it whatever the test wants: real packets,
// and a clock that's the test's own.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

#pragma warning disable SIPSORCERY002

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using SIPSorcery.Cli.Commands.Sdp;
using SIPSorcery.Net;
using SIPSorcery.SIP.App;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class SdpPacketWatchTests
{
    /// <summary>Our session, and a far end that's only sockets: its SDP is written here, and so are its packets.</summary>
    private sealed class Call : IDisposable
    {
        private const string SDES_KEY = "a=crypto:1 AES_CM_128_HMAC_SHA1_80 inline:GTuZoqOsesiK4wfyL7Rsq6uHHwhqVGA+aVuAUnmm\r\n";

        private readonly UdpClient _audio = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly UdpClient _video = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly bool _sdes;
        private ushort _seq = 100;
        private int _version;

        public Call(bool sdes = false)
        {
            _sdes = sdes;
            Ours = SdpProfile.Load(sdes ? "sip-audio-sdes" : "sip-av").CreateSession();
            Watch = new SdpPacketWatch(Ours, _ => HasEncoder);
        }

        public RTPSession Ours { get; }

        public SdpPacketWatch Watch { get; }

        /// <summary>What the watch is told of our media.</summary>
        public bool? HasEncoder { get; set; } = true;

        /// <summary>The test's clock.</summary>
        public DateTime Now { get; private set; } = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);

        /// <summary>Their offer, and our answer: what the packets are held against.</summary>
        public async Task OfferAsync(string audio = "sendrecv", string video = "sendrecv")
        {
            var sdp = $"v=0\r\no=- 1 {++_version} IN IP4 127.0.0.1\r\ns=-\r\nc=IN IP4 127.0.0.1\r\nt=0 0\r\n" +
                $"m=audio {((IPEndPoint)_audio.Client.LocalEndPoint!).Port} RTP/{(_sdes ? "SAVP" : "AVP")} 0 8 101\r\na=mid:a\r\na=rtpmap:0 PCMU/8000\r\na=rtpmap:8 PCMA/8000\r\n" +
                $"a=rtpmap:101 telephone-event/8000\r\na=extmap:1 urn:ietf:params:rtp-hdrext:ssrc-audio-level\r\n{(_sdes ? SDES_KEY : "")}a={audio}\r\n" +
                (_sdes ? "" : $"m=video {((IPEndPoint)_video.Client.LocalEndPoint!).Port} RTP/AVP 96\r\na=mid:v\r\na=rtpmap:96 VP8/90000\r\na={video}\r\n");

            Watch.Offered();
            Assert.Equal(SetDescriptionResultEnum.OK, Ours.SetRemoteDescription(SdpType.offer, SDP.ParseSDPDescription(sdp)));
            Assert.Null(Watch.Look(Now));

            Assert.Equal(SetDescriptionResultEnum.OK, Ours.SetLocalDescription(SdpType.answer, Ours.CreateAnswer(null)));
            Watch.Agreed(Ours.GetMediaSnapshot(), Now);
            await Ours.Start();
        }

        /// <summary>Sends our session some RTP and waits for it to be counted.</summary>
        public async Task SendAsync(SDPMediaTypesEnum kind, int payloadType, int? extensionId = null, int count = 3)
        {
            var stream = kind == SDPMediaTypesEnum.audio ? (MediaStream)Ours.AudioStream : Ours.VideoStream;
            var before = Count(stream);

            for (int i = 0; i < count; i++)
            {
                var packet = new byte[12 + (extensionId == null ? 0 : 8) + 20];
                packet[0] = (byte)(extensionId == null ? 0x80 : 0x90);
                packet[1] = (byte)payloadType;
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), _seq++);
                BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), _seq * 160u);
                BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8), 0x1000u + (uint)kind);

                if (extensionId is int id)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(12), 0xBEDE0001);
                    packet[16] = (byte)(id << 4);
                    packet[17] = 0x55;
                }

                await (kind == SDPMediaTypesEnum.audio ? _audio : _video).SendAsync(packet, new IPEndPoint(IPAddress.Loopback, stream.GetRTPChannel().RTPPort));
            }

            var deadline = DateTime.UtcNow.AddSeconds(10);

            while (Count(stream) < before + count)
            {
                Assert.True(DateTime.UtcNow < deadline, $"Our session counted {Count(stream) - before} of {count} packets.");
                await Task.Delay(10);
            }
        }

        private static long Count(MediaStream stream)
        {
            var counters = stream.GetCounters();
            return counters.PacketsIn + counters.UndecryptedWithKeys + counters.UndecryptedWithoutKeys;
        }

        /// <summary>Looks when so many seconds have gone by.</summary>
        public SdpObservedStream Look(double seconds, SDPMediaTypesEnum kind = SDPMediaTypesEnum.audio, JsonObject? report = null)
        {
            Now = Now.AddSeconds(seconds);
            return Watch.Look(Now, report, Now)!.First(x => x.Kind == kind);
        }

        public void Dispose()
        {
            Ours.Close("done");
            _audio.Dispose();
            _video.Dispose();
        }
    }

    private const SDPMediaTypesEnum VIDEO = SDPMediaTypesEnum.video;

    private static string Say(SdpObservedStream x) => string.Join(" ", x.Checks.Select(c => $"{c.Severity} [{c.Note}] {c.Text}"));

    private static void SendAudio(Call call, int payloadType = 0, int count = 3)
    {
        for (int i = 0; i < count; i++)
        {
            call.Ours.AudioStream.SendAudioFrame(160, payloadType, new byte[160]);
        }
    }

    [Fact]
    public async Task BothSidesPacketsFlowAndThenStop()
    {
        using var call = new Call();
        await call.OfferAsync();

        var x = call.Look(0);
        Assert.Equal((SdpPacketState.Waiting, SdpPacketState.Waiting), (x.In, x.Out));
        Assert.Equal((0, "a"), (x.RemoteMLineIndex, x.Mid));

        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        SendAudio(call);
        x = call.Look(1);
        Assert.Equal((SdpPacketState.Flowing, SdpPacketState.Flowing), (x.In, x.Out));

        // Four seconds without one is still flowing, or a pause: not yet news.
        x = call.Look(4);
        Assert.Equal((SdpPacketState.Flowing, SdpPacketState.Flowing), (x.In, x.Out));
        Assert.Empty(x.Checks);

        x = call.Look(1);
        Assert.Equal((SdpPacketState.Quiet, SdpPacketState.Quiet), (x.In, x.Out));
        Assert.Equal("Bad [none from us] nothing has gone out from us for 5 seconds, although we have something to send. " +
            "Odd [none from them] nothing has come from them for 5 seconds. They may have nothing to send.", Say(x));

        // And back.
        await call.SendAsync(SDPMediaTypesEnum.audio, 101);
        SendAudio(call);
        x = call.Look(1);
        Assert.Equal((SdpPacketState.Flowing, SdpPacketState.Flowing), (x.In, x.Out));
        Assert.Empty(x.Checks);
    }

    [Fact]
    public async Task NothingEverComing()
    {
        using var call = new Call();
        await call.OfferAsync();
        call.Look(0);

        Assert.Equal(SdpPacketState.Waiting, call.Look(4.9).In);
        Assert.Equal(SdpPacketState.Quiet, call.Look(0.1).In);

        // With no encoder for the format there's nothing for us to send, which is no fault of the SDP's.
        call.HasEncoder = false;
        var x = call.Look(1, VIDEO);
        Assert.Equal(SdpPacketState.Idle, x.Out);
        Assert.Contains("Info [none from us] the lab can’t encode VP8, so nothing goes from us.", Say(x));
    }

    [Fact]
    public async Task AFarEndThatGoesOnSendingAfterAHold()
    {
        using var call = new Call();
        await call.OfferAsync();
        call.Look(0);
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        Assert.Equal(SdpPacketState.Flowing, call.Look(1).In);

        // Now they only listen.
        await call.OfferAsync(audio: "recvonly");
        SendAudio(call);
        call.Look(0);

        // What's still on its way isn't against it.
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        var x = call.Look(2);
        Assert.Null(x.In);
        Assert.Empty(x.Checks);

        call.Look(1);
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        x = call.Look(1);
        Assert.Equal(SdpPacketState.Wrong, x.In);
        Assert.Equal("Bad [theirs wasn’t agreed] they’re still sending, although it was agreed that they wouldn’t.", Say(x));

        // The other stream is as it was.
        Assert.Null(call.Look(0, VIDEO).Checks.FirstOrDefault(c => c.Severity == SdpPacketSeverity.Bad && c.Note!.StartsWith("theirs")));

        // Once they stop, so does the complaint.
        call.Look(5);
        Assert.Null(call.Look(1).In);
    }

    [Fact]
    public async Task APayloadTypeAndAHeaderExtensionThatWerentAgreed()
    {
        using var call = new Call();
        await call.OfferAsync();
        call.Look(0);
        call.Look(3);

        await call.SendAsync(VIDEO, 102);
        var x = call.Look(1, VIDEO);
        Assert.Equal(SdpPacketState.Wrong, x.In);
        Assert.Equal("Bad [theirs: payload type 102] theirs has payload type 102, which wasn’t agreed, so SIPSorcery drops it.", Say(x));

        await call.SendAsync(SDPMediaTypesEnum.audio, 0, extensionId: 1);
        Assert.Empty(call.Look(0).Checks);
        await call.SendAsync(SDPMediaTypesEnum.audio, 0, extensionId: 5);
        x = call.Look(0);
        Assert.Equal(SdpPacketState.Flowing, x.In);
        Assert.Equal("Odd [] theirs has header extension 5, which wasn’t agreed, so SIPSorcery ignores it.", Say(x));

        await call.SendAsync(SDPMediaTypesEnum.audio, 0, extensionId: 7);
        Assert.Contains("theirs has header extensions 5, 7, which weren’t agreed, so SIPSorcery ignores them.", Say(call.Look(0)));
    }

    [Fact]
    public async Task WhatWeSendIsHeldToTheSameRules()
    {
        using var call = new Call();
        await call.OfferAsync();
        call.Look(0);
        call.Look(3);
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);

        SendAudio(call, payloadType: 8);
        var x = call.Look(1);
        Assert.Equal(SdpPacketState.Flowing, x.Out);
        Assert.Equal("Odd [ours is PCMA] we’re sending PCMA, although PCMU is first in what was agreed.", Say(x));

        // A keypad tone or two in with the first codec is as agreed.
        SendAudio(call, payloadType: 0, count: 5);
        SendAudio(call, payloadType: 101);
        Assert.Empty(call.Look(0).Checks);

        SendAudio(call, payloadType: 99);
        x = call.Look(0);
        Assert.Equal(SdpPacketState.Wrong, x.Out);
        Assert.Equal("Bad [ours: payload type 99] ours has payload type 99, which wasn’t agreed.", Say(x));
    }

    [Fact]
    public async Task PacketsThatCantBeDecrypted()
    {
        using var call = new Call(sdes: true);
        await call.OfferAsync();
        call.Look(0);
        SendAudio(call);
        call.Look(3);

        // Not SRTP at all, and so without an authentication tag that matches.
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        SendAudio(call);
        var x = call.Look(1);
        Assert.Equal((SdpPacketState.Wrong, SdpPacketState.Flowing), (x.In, x.Out));
        Assert.Equal("Bad [theirs can’t be decrypted] theirs can’t be decrypted, so the two sides’ keys don’t match, or theirs isn’t encrypted.", Say(x));
    }

    [Fact]
    public async Task NoMediaAgreedIsNothingToGoBy()
    {
        using var call = new Call();
        Assert.Null(call.Watch.Look(call.Now));

        await call.OfferAsync("inactive", "inactive");
        Assert.Null(call.Watch.Look(call.Now));

        await call.OfferAsync();
        Assert.NotNull(call.Watch.Look(call.Now));
        call.Ours.Close("hung up");
        Assert.Null(call.Watch.Look(call.Now));
    }

    [Fact]
    public async Task OnlyNewsIsWritten()
    {
        using var call = new Call();
        await call.OfferAsync();
        bool IsNews(double seconds)
        {
            call.Look(seconds);
            return call.Watch.IsNews(call.Watch.Look(call.Now)!, call.Now);
        }

        Assert.True(IsNews(0));
        Assert.False(IsNews(1));
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        Assert.True(IsNews(1));     // flowing

        // More of the same waits ten seconds, and with no more packets there's nothing to write.
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        Assert.False(IsNews(1));
        await call.SendAsync(SDPMediaTypesEnum.audio, 8);
        Assert.True(IsNews(1));     // another payload type
        Assert.True(IsNews(5));     // quiet
        Assert.False(IsNews(30));

        // An exchange starts again.
        await call.OfferAsync();
        Assert.True(IsNews(0));
    }

    // ---- The browser's view ----

    private static JsonObject Report(string? direction = "sendrecv", string state = "stable", int payloadType = 0, bool isFlowing = true, int extensionId = 1) => new()
    {
        ["browser"] = "Chrome 143",
        ["signalingState"] = state,
        ["transceivers"] = new JsonArray(new JsonObject
        {
            ["mid"] = "a",
            ["currentDirection"] = direction,
            ["sendExtensions"] = new JsonArray(new JsonObject { ["uri"] = "urn:ietf:params:rtp-hdrext:ssrc-audio-level", ["id"] = extensionId }),
            ["out"] = new JsonArray(new JsonObject { ["payloadType"] = payloadType, ["rtpmap"] = "opus/48000/2", ["flowing"] = isFlowing }),
        }),
    };

    [Fact]
    public async Task ABrowserThatSeesItDifferently()
    {
        using var call = new Call();
        await call.OfferAsync();
        call.Look(0);
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        SendAudio(call);

        // A report from just after the exchange can be from before the browser had finished with it.
        Assert.Empty(call.Look(1, report: Report("recvonly")).Checks);
        call.Look(2);
        await call.SendAsync(SDPMediaTypesEnum.audio, 0);
        SendAudio(call);

        Assert.Empty(call.Look(0, report: Report()).Checks);
        Assert.Empty(call.Look(0, report: Report("recvonly", state: "have-local-offer")).Checks);
        Assert.Empty(call.Look(0, report: Report(null)).Checks);
        Assert.Equal("Odd [] Chrome says it isn’t sending, although it was agreed that it would.", Say(call.Look(0, report: Report("recvonly"))));
        Assert.Equal("Odd [] Chrome says it isn’t receiving, although it was agreed that it would.", Say(call.Look(0, report: Report("sendonly"))));
        Assert.Equal("Odd [] Chrome says it’s sending payload type 111 (opus), which wasn’t agreed.", Say(call.Look(0, report: Report(payloadType: 111))));
        Assert.Empty(call.Look(0, report: Report(payloadType: 111, isFlowing: false)).Checks);

        // Nothing in a page's report has to be what it should.
        Assert.Empty(call.Look(0, report: new JsonObject { ["signalingState"] = 3, ["transceivers"] = "none" }).Checks);
    }

    [Fact]
    public async Task ABrowserThatHasAnExtensionByAnotherNumber()
    {
        using var call = new Call();
        await call.OfferAsync();
        var agreed = call.Ours.GetMediaSnapshot().Streams[0];
        var ours = agreed.HeaderExtensions.First(x => x.Uri.EndsWith("ssrc-audio-level", StringComparison.Ordinal)).RemoteId;
        Assert.Equal(1, ours);

        Assert.Empty(SdpBrowserView.Check(Report(), agreed, true, true, false));
        Assert.Equal("Chrome has urn:ietf:params:rtp-hdrext:ssrc-audio-level as header extension 4, and SIPSorcery has it as 1.",
            Assert.Single(SdpBrowserView.Check(Report(extensionId: 4), agreed, true, true, false)).Text);
        Assert.Equal("Chrome says it is sending, although it was agreed that it wouldn’t.",
            Assert.Single(SdpBrowserView.Check(Report(), agreed, false, true, false)).Text);
    }
}
