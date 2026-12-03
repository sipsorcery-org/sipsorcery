//-----------------------------------------------------------------------------
// Filename: AgentSessionSpeechToSpeechTests.cs
//
// Description: Drives AgentSession with a fake speech-to-speech engine: the
// engine's audio on the session's clock, barge-in cancelling the response,
// tools through the policy, and the host's lines.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 29 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public class AgentSessionSpeechToSpeechTests
{
    private static async Task<(AgentSession Session, FakeSpeechToSpeechEngine Engine, FakeMediaStream Media)> StartAsync(
        IReadOnlyList<AIFunction>? tools = null, IAgentToolPolicy? policy = null)
    {
        var engine = new FakeSpeechToSpeechEngine();
        var media = new FakeMediaStream();
        var session = new AgentSession(new AgentSessionOptions
        {
            Instructions = "You are a receptionist.",
            SpeechToSpeech = engine,
            Tools = tools ?? Array.Empty<AIFunction>(),
            ToolPolicy = policy,
        });
        await session.StartAsync(media);
        return (session, engine, media);
    }

    [Fact]
    public async Task CallerAudioReachesTheEngineAtItsRate()
    {
        var (session, engine, media) = await StartAsync();
        Assert.Equal("You are a receptionist.", engine.Instructions);

        for (int i = 0; i < 50; i++)
        {
            media.Receive(TestAudio.Tone(20, 8000), 8000); // A second at 8 kHz.
        }

        // Resampled to the engine's 24 kHz, less the filter's few samples of lag.
        Assert.InRange(engine.SamplesWritten, 24000 - 60, 24000);

        await session.DisposeAsync();
        Assert.True(engine.Disposed);
    }

    [Fact]
    public async Task ResponseAudioIsPlayedOnTheSessionsClock()
    {
        var (session, engine, media) = await StartAsync();

        engine.UserSaid("What time do you close?");
        engine.ResponseStarted();
        engine.Audio(100);
        engine.Audio(100);
        engine.ResponseDone();
        engine.AgentSaid("At five.");

        await TestAudio.WaitUntil(() => media.SentSamples >= 1600, "the response to play");
        await TestAudio.WaitUntil(() => session.State == AgentState.Listening, "listening again");

        Assert.InRange(media.SentSamples, 1600, 1600 + 160);
        Assert.Equal(new[]
        {
            new TranscriptLine(TranscriptSpeaker.Caller, "What time do you close?"),
            new TranscriptLine(TranscriptSpeaker.Agent, "At five."),
        }, session.Transcript);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task BargeInCancelsTheResponseAndDropsItsLateAudio()
    {
        var (session, engine, media) = await StartAsync();

        engine.ResponseStarted();
        engine.Audio(2000);
        await TestAudio.WaitUntil(() => session.State == AgentState.Speaking, "speaking");

        engine.SpeechStarted();
        Assert.Equal(1, engine.Cancels);
        await TestAudio.WaitUntil(() => session.State == AgentState.Listening, "listening");

        int sent = media.SentSamples;
        engine.Audio(500); // Still in flight from the cancelled response.
        engine.ResponseDone();
        engine.AgentSaid("Well, the thing about");
        await Task.Delay(100);

        Assert.Equal(sent, media.SentSamples);
        Assert.True(sent < 16000);
        Assert.True(Assert.Single(session.Transcript).Interrupted);

        // The next response plays normally.
        engine.ResponseStarted();
        engine.Audio(100);
        engine.ResponseDone();
        await TestAudio.WaitUntil(() => media.SentSamples >= sent + 800, "the next response");

        await session.DisposeAsync();
    }

    [Fact]
    public async Task ToolCallsGoThroughThePolicyAndBackToTheEngine()
    {
        var policy = new RecordingToolPolicy();
        var hours = AIFunctionFactory.Create(() => "Nine to five.", "opening_hours");
        var (session, engine, _) = await StartAsync(new[] { hours }, policy);

        var offered = Assert.Single(engine.Tools!);
        Assert.False(offered is AIFunction);

        engine.ToolCall(new FunctionCallContent("call-7", "opening_hours", new Dictionary<string, object?>()));
        await TestAudio.WaitUntil(() => engine.ToolResults.Count == 1, "the tool result");

        var result = Assert.Single(engine.ToolResults);
        Assert.Equal("call-7", result.CallId);
        Assert.Equal("Nine to five.", result.Result?.ToString());
        Assert.Single(policy.Reviewed);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task HostLineAsksTheEngineAndWaitsForItToBeSaid()
    {
        var (session, engine, media) = await StartAsync();
        engine.OnTextSent = (text, role) =>
        {
            Assert.Equal(ChatRole.System, role);
            _ = Task.Run(() =>
            {
                engine.ResponseStarted();
                engine.Audio(200);
                engine.ResponseDone();
                engine.AgentSaid("Please hold.");
            });
        };

        await session.SayAsync("Please hold.");

        var sent = Assert.Single(engine.TextsSent);
        Assert.Contains("Please hold.", sent.Text);
        Assert.True(sent.Respond);
        Assert.InRange(media.SentSamples, 1600, 1600 + 160);
        await TestAudio.WaitUntil(() => session.Transcript.Count == 1, "the transcript line");
        Assert.Equal("Please hold.", session.Transcript[0].Text);

        await session.DisposeAsync();
    }
}

public class SpeechPlayoutTests
{
    private static async Task<(AgentSession Session, FakeMediaStream Media)> StartAsync(IAvatarMouth? mouth, int sentenceMs, TimeSpan lead = default)
    {
        var media = new FakeMediaStream(outputRateHz: 48000);
        var session = new AgentSession(new AgentSessionOptions
        {
            Instructions = "x",
            ChatClient = new FakeChatClient(),
            Synthesizer = new FakeSynthesizer { SentenceMs = sentenceMs, Segments = 4 },
            Avatar = mouth,
            AvatarLead = lead,
        });
        await session.StartAsync(media);
        return (session, media);
    }

    [Fact]
    public async Task SpeechGoesOutInRealTime()
    {
        var (session, media) = await StartAsync(null, sentenceMs: 1000);

        await session.SayAsync("A one second line.");

        var sent = media.Sent;
        Assert.All(sent, s => Assert.Equal(960, s.Pcm.Length)); // 20 ms at 48 kHz.
        var span = sent[^1].At - sent[0].At;

        // 50 frames, the first few sent ahead (SendAhead), the rest one every 20 ms.
        Assert.InRange(span.TotalMilliseconds, 850, 1300);
        Assert.InRange(sent.Count, 50, 51);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task ReactiveMouthIsFedAlongsideTheVoice()
    {
        var mouth = new FakeMouth(pacesAudioInternally: false);
        var (session, media) = await StartAsync(mouth, sentenceMs: 600);

        await session.SayAsync("Watch my lips.");

        Assert.Equal(new[] { "begin", "end" }, mouth.Calls);
        var pushes = mouth.Pushes;
        Assert.Equal(16000 * 600 / 1000, pushes.Sum(p => p.Samples)); // All of it, at the synthesiser's rate.

        // Fed over the line's duration, not dumped up front.
        Assert.True((pushes[^1].At - pushes[0].At).TotalMilliseconds > 400);
        Assert.True(pushes.Count > 20);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task SelfPacingMouthGetsTheAudioUpFrontAndAHeadStart()
    {
        var mouth = new FakeMouth(pacesAudioInternally: true);
        var (session, media) = await StartAsync(mouth, sentenceMs: 600, lead: TimeSpan.FromMilliseconds(150));

        await session.SayAsync("Watch my lips.");

        Assert.Equal(new[] { "begin", "end" }, mouth.Calls);
        var pushes = mouth.Pushes;
        Assert.Equal(16000 * 600 / 1000, pushes.Sum(p => p.Samples));

        // The whole line was in the mouth before the voice's first frame went out,
        // and the voice waited out the lead.
        var firstFrame = media.Sent[0].At;
        Assert.True(pushes[^1].At <= firstFrame + TimeSpan.FromMilliseconds(20), "The mouth was fed after the voice started.");
        Assert.True((firstFrame - pushes[0].At).TotalMilliseconds >= 130, "The voice didn't wait for the lead.");

        await session.DisposeAsync();
    }

    [Fact]
    public async Task AvatarLeadCanBeRetunedBetweenLines()
    {
        var mouth = new FakeMouth(pacesAudioInternally: true);
        var (session, media) = await StartAsync(mouth, sentenceMs: 200, lead: TimeSpan.Zero);

        await session.SayAsync("No lead.");
        var noLeadGap = media.Sent[0].At - mouth.Pushes[0].At;

        session.AvatarLead = TimeSpan.FromMilliseconds(250);
        int pushesBefore = mouth.Pushes.Count;
        int sentBefore = media.Sent.Count;
        await session.SayAsync("A long lead.");
        var leadGap = media.Sent[sentBefore].At - mouth.Pushes[pushesBefore].At;

        Assert.Equal(TimeSpan.FromMilliseconds(250), session.AvatarLead);
        Assert.True(noLeadGap.TotalMilliseconds < 100, $"No lead still waited {noLeadGap.TotalMilliseconds} ms.");
        Assert.True(leadGap.TotalMilliseconds >= 230, $"The new lead wasn't applied ({leadGap.TotalMilliseconds} ms).");

        session.AvatarLead = TimeSpan.FromMilliseconds(-5);
        Assert.Equal(TimeSpan.Zero, session.AvatarLead);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task InterruptedMouthIsAbortedNotEnded()
    {
        var mouth = new FakeMouth(pacesAudioInternally: false);
        var (session, _) = await StartAsync(mouth, sentenceMs: 2000);

        var say = session.SayAsync("A long line.");
        await TestAudio.WaitUntil(() => session.State == AgentState.Speaking, "speaking");
        session.Interrupt();
        await say;

        await TestAudio.WaitUntil(() => mouth.Calls.Count == 2, "the mouth to stop");
        Assert.Equal(new[] { "begin", "abort" }, mouth.Calls);

        await session.DisposeAsync();
    }
}
