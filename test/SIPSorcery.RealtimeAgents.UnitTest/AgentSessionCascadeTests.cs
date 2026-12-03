//-----------------------------------------------------------------------------
// Filename: AgentSessionCascadeTests.cs
//
// Description: Drives AgentSession's cascade (recogniser, chat client,
// synthesiser) end to end with fakes: replies, barge-in, tools behind the
// policy, the host's controls and detaching.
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.AI;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public class AgentSessionCascadeTests
{
    private const string Instructions = "You are a receptionist.";

    private sealed class Rig
    {
        public FakeMediaStream Media { get; init; } = new();
        public FakeRecognizer Recognizer { get; } = new();
        public FakeChatClient Chat { get; } = new();
        public FakeSynthesizer Synthesizer { get; init; } = new();
        public ConcurrentQueue<AgentState> States { get; } = new();
        public ConcurrentQueue<AgentToolActivity> Activity { get; } = new();
        public ConcurrentQueue<Exception> Failures { get; } = new();
        public AgentSession Session { get; private set; } = null!;

        public async Task<Rig> StartAsync(Func<AgentSessionOptions, AgentSessionOptions>? configure = null)
        {
            var options = new AgentSessionOptions
            {
                Instructions = Instructions,
                Recognizer = Recognizer,
                ChatClient = Chat,
                Synthesizer = Synthesizer,
            };
            Session = new AgentSession(configure?.Invoke(options) ?? options);
            Session.OnStateChanged += States.Enqueue;
            Session.OnToolActivity += Activity.Enqueue;
            Session.OnFailed += Failures.Enqueue;
            await Session.StartAsync(Media);
            return this;
        }

        public Task WaitForLines(int count) =>
            TestAudio.WaitUntil(() => Session.Transcript.Count >= count, $"{count} transcript lines");

        public Task WaitForState(AgentState state) =>
            TestAudio.WaitUntil(() => Session.State == state, $"state {state}");
    }

    [Fact]
    public async Task ReplyIsSpokenSentenceBySentenceAndTranscribed()
    {
        var rig = await new Rig().StartAsync();
        rig.Chat.Reply("Hello there. ", "How can ", "I help?");

        rig.Recognizer.Hear("Hi.");
        await rig.WaitForLines(2);
        await rig.WaitForState(AgentState.Listening);

        Assert.Equal(new[]
        {
            new TranscriptLine(TranscriptSpeaker.Caller, "Hi."),
            new TranscriptLine(TranscriptSpeaker.Agent, "Hello there. How can I help?"),
        }, rig.Session.Transcript);

        // Each sentence synthesised on its own, as soon as it was complete.
        Assert.Equal(new[] { "Hello there.", "How can I help?" }, rig.Synthesizer.Texts);

        // All of it went out at the media stream's rate, in whole 20 ms frames.
        Assert.All(rig.Media.Sent, s => Assert.Equal(160, s.Pcm.Length));
        Assert.InRange(rig.Media.SentSamples, 1600, 1600 + 2 * 160);

        var call = Assert.Single(rig.Chat.Calls);
        Assert.Equal(ChatRole.System, call.Messages[0].Role);
        Assert.Equal(Instructions, call.Messages[0].Text);
        Assert.Equal("Hi.", call.Messages[1].Text);
        Assert.Null(call.Options?.Tools);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task StatesFollowTheTurn()
    {
        var rig = new Rig();
        rig.Chat.UpdateDelay = TimeSpan.FromMilliseconds(30);
        rig.Chat.Reply("Sure thing.");
        await rig.StartAsync();

        rig.Recognizer.Hear("Can you help?");
        await rig.WaitForLines(2);
        await rig.WaitForState(AgentState.Listening);

        Assert.Equal(new[] { AgentState.Listening, AgentState.Thinking, AgentState.Speaking, AgentState.Listening }, rig.States);

        await rig.Session.DetachAsync();
        Assert.Equal(AgentState.Detached, rig.States.Last());
    }

    [Fact]
    public async Task GreetingIsSaidFirstAndTheModelKnowsIt()
    {
        var rig = await new Rig().StartAsync(o => new AgentSessionOptions
        {
            Instructions = o.Instructions,
            Recognizer = o.Recognizer,
            ChatClient = o.ChatClient,
            Synthesizer = o.Synthesizer,
            Greeting = "Hi, you've reached the front desk.",
        });

        await rig.WaitForLines(1);
        Assert.Equal(new TranscriptLine(TranscriptSpeaker.Agent, "Hi, you've reached the front desk."), rig.Session.Transcript[0]);
        await rig.WaitForState(AgentState.Listening);

        rig.Recognizer.Hear("Hello.");
        await rig.WaitForLines(3);

        var messages = rig.Chat.Calls.Single().Messages;
        Assert.Equal(new[] { ChatRole.System, ChatRole.Assistant, ChatRole.User }, messages.Select(m => m.Role));
        Assert.Equal("Hi, you've reached the front desk.", messages[1].Text);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task BargeInStopsSpeechAndRecordsOnlyWhatWasSaid()
    {
        var rig = await new Rig { Synthesizer = new FakeSynthesizer { SentenceMs = 400 } }.StartAsync();
        rig.Chat.Reply("The first sentence. ", "The second sentence. ", "The third sentence.");

        rig.Recognizer.Hear("Tell me something.");
        await rig.WaitForState(AgentState.Speaking);
        await TestAudio.WaitUntil(() => rig.Media.SentSamples >= 800, "some speech to go out");

        rig.Recognizer.SpeechStarted();
        await rig.WaitForState(AgentState.Listening);

        int sentAtBargeIn = rig.Media.SentSamples;
        await Task.Delay(150);
        Assert.Equal(sentAtBargeIn, rig.Media.SentSamples); // Nothing more after the barge-in.
        Assert.True(sentAtBargeIn < 3 * 3200, "The whole reply went out.");

        await rig.WaitForLines(2);
        var agentLine = rig.Session.Transcript[1];
        Assert.Equal(TranscriptSpeaker.Agent, agentLine.Speaker);
        Assert.True(agentLine.Interrupted);
        Assert.Equal("The first sentence.", agentLine.Text);

        // The model's next turn sees what was actually said, not the whole reply.
        rig.Recognizer.Hear("Go on.");
        await TestAudio.WaitUntil(() => rig.Chat.Calls.Count == 2, "the second model call");
        var history = rig.Chat.Calls[1].Messages;
        Assert.Equal("The first sentence.", history[2].Text);
        Assert.Equal(ChatRole.Assistant, history[2].Role);
        Assert.Equal("Go on.", history[3].Text);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task TalkingOverTheAgentWithoutOnsetStillCutsItOffAndAnswersBoth()
    {
        var rig = await new Rig { Synthesizer = new FakeSynthesizer { SentenceMs = 500 } }.StartAsync();
        rig.Chat.Reply("Let me tell you a long story. ", "It goes on and on.");
        rig.Chat.Reply("Ah, sorry.");

        rig.Recognizer.Hear("Hi.");
        await rig.WaitForState(AgentState.Speaking);
        rig.Recognizer.Hear("Actually, wait.");

        await TestAudio.WaitUntil(() => rig.Chat.Calls.Count == 2, "the second model call");
        await rig.WaitForLines(4);

        var lines = rig.Session.Transcript;
        Assert.Equal(new[] { "Hi.", "Let me tell you a long story.", "Actually, wait.", "Ah, sorry." }, lines.Select(l => l.Text));
        Assert.True(lines[1].Interrupted);
        Assert.False(lines[3].Interrupted);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task ToolRunsOnceThePolicyAllowsIt()
    {
        var policy = new RecordingToolPolicy();
        var transfer = AIFunctionFactory.Create((string extension) => $"Transferred to {extension}.", "transfer", "Transfers the call.");
        var rig = await new Rig().StartAsync(o => new AgentSessionOptions
        {
            Instructions = o.Instructions,
            Recognizer = o.Recognizer,
            ChatClient = o.ChatClient,
            Synthesizer = o.Synthesizer,
            Tools = new[] { transfer },
            ToolPolicy = policy,
        });
        rig.Chat.ReplyWithToolCall("call-1", "transfer", new Dictionary<string, object?> { ["extension"] = "204" }, "One moment. ");
        rig.Chat.Reply("You're through.");

        rig.Recognizer.Hear("Put me through to 204.");
        await rig.WaitForLines(2);
        await rig.WaitForState(AgentState.Listening);

        // The model only ever saw descriptions it couldn't invoke itself.
        var offered = rig.Chat.Calls[0].Options!.Tools!;
        Assert.Equal("transfer", Assert.Single(offered).Name);
        Assert.False(offered[0] is AIFunction);

        Assert.Equal("204", Assert.Single(policy.Reviewed).Arguments["extension"]?.ToString());

        var activity = rig.Activity.ToArray();
        Assert.Equal(3, activity.Length);
        Assert.Null(activity[0].Verdict);
        Assert.True(activity[1].Verdict!.Allowed);
        Assert.Equal("Transferred to 204.", activity[2].Result?.ToString());

        var second = rig.Chat.Calls[1].Messages;
        var result = second.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        Assert.Equal("call-1", result.CallId);
        Assert.Equal("Transferred to 204.", result.Result?.ToString());

        Assert.Equal("One moment. You're through.", rig.Session.Transcript[1].Text);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task RefusedToolDoesntRunAndTheModelHearsWhy()
    {
        bool ran = false;
        var policy = new RecordingToolPolicy(_ => ToolCallVerdict.Deny("Outside calls aren't allowed."));
        var dial = AIFunctionFactory.Create((string number) => { ran = true; return "Dialled."; }, "dial");
        var rig = await new Rig().StartAsync(o => new AgentSessionOptions
        {
            Instructions = o.Instructions,
            Recognizer = o.Recognizer,
            ChatClient = o.ChatClient,
            Synthesizer = o.Synthesizer,
            Tools = new[] { dial },
            ToolPolicy = policy,
        });
        rig.Chat.ReplyWithToolCall("call-1", "dial", new Dictionary<string, object?> { ["number"] = "0900 123" });
        rig.Chat.Reply("Sorry, I can't do that.");

        rig.Recognizer.Hear("Call 0900 123 for me.");
        await rig.WaitForLines(2);

        Assert.False(ran);
        var result = rig.Chat.Calls[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Single();
        Assert.Equal("Not allowed: Outside calls aren't allowed.", result.Result?.ToString());
        Assert.False(rig.Activity.ToArray()[1].Verdict!.Allowed);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task HostLineWaitsForTheReplyAndCompletesOnceSaid()
    {
        var rig = await new Rig { Synthesizer = new FakeSynthesizer { SentenceMs = 200 } }.StartAsync();
        rig.Chat.Reply("Let me see.");

        rig.Recognizer.Hear("Is Aaron in?");
        await rig.WaitForState(AgentState.Speaking);

        await rig.Session.SayAsync("Aaron's just finishing a call.");

        var lines = rig.Session.Transcript;
        Assert.Equal(new[] { "Is Aaron in?", "Let me see.", "Aaron's just finishing a call." }, lines.Select(l => l.Text));
        Assert.All(lines, l => Assert.False(l.Interrupted));
        Assert.InRange(rig.Media.SentSamples, 3200, 3200 + 4 * 160); // Both lines, nothing dropped.

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task InterruptStopsTheLineAndMarksItCut()
    {
        var rig = await new Rig { Synthesizer = new FakeSynthesizer { SentenceMs = 2000 } }.StartAsync();

        var say = rig.Session.SayAsync("A very long announcement.");
        await rig.WaitForState(AgentState.Speaking);
        rig.Session.Interrupt();

        await say.WaitAsync(TimeSpan.FromSeconds(2));
        await rig.WaitForState(AgentState.Listening);
        var line = Assert.Single(rig.Session.Transcript);
        Assert.True(line.Interrupted);
        Assert.True(rig.Media.SentSamples < 16000);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task PausedSessionNeitherHearsNorAnswersUntilResumed()
    {
        var rig = await new Rig().StartAsync();
        var audio = TestAudio.Tone(20, 8000);

        rig.Session.Pause();
        Assert.Equal(AgentState.Paused, rig.Session.State);
        rig.Media.Receive(audio, 8000);
        rig.Recognizer.Hear("Hello? Anyone?");
        rig.Media.ReceiveText("Hello?");
        await Task.Delay(50);

        Assert.Equal(0, rig.Recognizer.SamplesWritten);
        Assert.Empty(rig.Chat.Calls);
        Assert.Empty(rig.Session.Transcript);

        rig.Session.Resume();
        Assert.Equal(AgentState.Listening, rig.Session.State);
        rig.Media.Receive(audio, 8000);
        Assert.Equal(audio.Length, rig.Recognizer.SamplesWritten);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task HostLineDuringHoldWaitsForResume()
    {
        var rig = await new Rig().StartAsync();

        rig.Session.Pause();
        var say = rig.Session.SayAsync("Thanks for holding.");
        await Task.Delay(150);
        Assert.False(say.IsCompleted);
        Assert.Equal(0, rig.Media.SentSamples);

        rig.Session.Resume();
        await say.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(rig.Media.SentSamples >= 800); // The 100 ms line at 8 kHz.
        Assert.Equal("Thanks for holding.", Assert.Single(rig.Session.Transcript).Text);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task CancelledHostLineIsDropped()
    {
        var rig = await new Rig { Synthesizer = new FakeSynthesizer { SentenceMs = 300 } }.StartAsync();

        var first = rig.Session.SayAsync("First.");
        using var cts = new System.Threading.CancellationTokenSource();
        var second = rig.Session.SayAsync("Second.", cts.Token);
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await first;
        await Task.Delay(50);
        Assert.Equal(new[] { "First." }, rig.Session.Transcript.Select(l => l.Text));
        Assert.DoesNotContain("Second.", rig.Synthesizer.Texts);

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task TypedTextIsAnsweredLikeSpeech()
    {
        var rig = await new Rig { Media = new FakeMediaStream(capabilities: AgentMediaCapabilities.Text) }.StartAsync();
        rig.Chat.Reply("Typed back.");

        rig.Media.ReceiveText("Hello in text.");
        await rig.WaitForLines(2);

        Assert.Equal(new[] { "Hello in text.", "Typed back." }, rig.Session.Transcript.Select(l => l.Text));

        await rig.Session.DisposeAsync();
    }

    [Fact]
    public async Task StreamingSynthesiserTakesTheWholeReplyInOneSession()
    {
        var synthesizer = new FakeStreamingSynthesizer();
        var media = new FakeMediaStream();
        var chat = new FakeChatClient();
        chat.Reply("One. ", "Two. ", "Three.");
        var session = new AgentSession(new AgentSessionOptions { Instructions = Instructions, ChatClient = chat, Synthesizer = synthesizer });
        await session.StartAsync(media);

        media.ReceiveText("Count.");
        await TestAudio.WaitUntil(() => session.Transcript.Count == 2, "the reply");

        Assert.Equal(1, synthesizer.StreamsOpened);
        Assert.Equal(new[] { "One.", "Two.", "Three." }, synthesizer.Texts);
        Assert.Equal("One. Two. Three.", session.Transcript[1].Text);

        await session.DisposeAsync();
    }

    [Fact]
    public async Task DetachLeavesTheCallAndDisposesThePerCallParts()
    {
        var renderer = new FakeAvatarRenderer();
        var media = new FakeMediaStream(capabilities: AgentMediaCapabilities.Video);
        var rig = await new Rig { Media = media }.StartAsync(o => new AgentSessionOptions
        {
            Instructions = o.Instructions,
            Recognizer = o.Recognizer,
            ChatClient = o.ChatClient,
            Synthesizer = o.Synthesizer,
            Avatar = renderer,
        });

        Assert.Same(renderer, media.Video);
        Assert.True(renderer.VideoStarted);
        Assert.True(rig.Recognizer.Started);

        await rig.Session.DetachAsync();

        Assert.Equal(AgentState.Detached, rig.Session.State);
        Assert.Null(media.Video);
        Assert.True(renderer.VideoClosed);
        Assert.True(renderer.Disposed);
        Assert.True(rig.Recognizer.Disposed);
        Assert.False(media.HasCallerSubscribers);
        Assert.False(rig.Recognizer.HasSubscribers);

        // Detaching twice, or saying something after, is harmless.
        await rig.Session.DetachAsync();
        await rig.Session.SayAsync("Anyone there?");
        Assert.Equal(0, media.SentSamples);
    }

    [Fact]
    public async Task EngineFailureRaisesOnFailedAndDetaches()
    {
        var rig = await new Rig { Synthesizer = new FakeSynthesizer { FailOn = "boom" } }.StartAsync();
        rig.Chat.Reply("Here goes boom.");

        rig.Recognizer.Hear("Do the thing.");
        await rig.WaitForState(AgentState.Detached);

        Assert.IsType<InvalidOperationException>(Assert.Single(rig.Failures));
        Assert.True(rig.Recognizer.Disposed);
    }

    [Fact]
    public void OptionsMustNameOnePipeline()
    {
        var chat = new FakeChatClient();
        var synthesizer = new FakeSynthesizer();

        Assert.Throws<ArgumentException>(() => new AgentSession(new AgentSessionOptions { Instructions = Instructions }));
        Assert.Throws<ArgumentException>(() => new AgentSession(new AgentSessionOptions { Instructions = Instructions, ChatClient = chat }));
        Assert.Throws<ArgumentException>(() => new AgentSession(new AgentSessionOptions
        {
            Instructions = Instructions,
            ChatClient = chat,
            Synthesizer = synthesizer,
            SpeechToSpeech = new FakeSpeechToSpeechEngine(),
        }));
        Assert.Throws<ArgumentException>(() => new AgentSession(new AgentSessionOptions
        {
            Instructions = Instructions,
            ChatClient = chat,
            Synthesizer = synthesizer,
            Tools = new[] { AIFunctionFactory.Create(() => "x", "tool") },
        }));
    }

    [Fact]
    public async Task StartingTwiceIsRefused()
    {
        var rig = await new Rig().StartAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Session.StartAsync(new FakeMediaStream()));

        await rig.Session.DisposeAsync();
    }
}
