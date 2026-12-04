//-----------------------------------------------------------------------------
// Filename: AgentParticipantTests.cs
//
// Description: Unit tests for AgentParticipant, the bridge endpoint hosting an
// AgentSession, driven with fake engines: the cascade's half-duplex turn, and
// a speech-to-speech engine's greeting, voice, transcript and closing.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 04 Dec 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Cli.Commands.Bridge;
using SIPSorcery.Cli.Commands.Route;
using SIPSorcery.RealtimeAgents;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class AgentParticipantTests
{
    private static readonly short[] Speech = BridgeAgentMediaStreamTests.Tone(960);

    private static MediaFrame CallerFrame() =>
        MediaFrame.ForAudio(BridgeAgentMediaStreamTests.OpusFrame(Speech), 960, 960, AudioCommonlyUsedFormats.OpusWebRTC);

    private static async Task WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var deadline = Stopwatch.StartNew();
        while (!condition())
        {
            if (deadline.ElapsedMilliseconds > timeoutMs)
            {
                Assert.Fail($"Timed out waiting for {what}.");
            }
            await Task.Delay(5);
        }
    }

    [Fact]
    public async Task Cascade_answers_what_it_hears()
    {
        var recognizer = new FakeRecognizer();
        var options = new AgentSessionOptions
        {
            Instructions = "Echo.",
            Recognizer = recognizer,
            ChatClient = new EchoChatClient(),
            Synthesizer = new FakeSynthesizer(),
            LoggerFactory = NullLoggerFactory.Instance,
        };
        await using var agent = new AgentParticipant("agent (test)", options, "Hi.", halfDuplex: true, NullLogger.Instance);
        var frames = new ConcurrentQueue<MediaFrame>();
        var transcript = new ConcurrentQueue<(string Speaker, string Text)>();
        agent.OnFrame += frames.Enqueue;
        agent.OnTranscript += (speaker, text) => transcript.Enqueue((speaker, text));

        await agent.StartAsync(CancellationToken.None);
        Assert.NotNull(agent.ConnectTimeMs);
        Assert.Equal("agent (test)", agent.Describe());

        recognizer.Hear("hello there");

        await WaitUntil(() => transcript.Any(t => t.Speaker == "ai"), "the agent's reply");
        Assert.Contains(("you", "hello there"), transcript);
        Assert.Contains(("ai", "hello there"), transcript);
        Assert.NotEmpty(frames);
        Assert.All(frames, f => Assert.Equal(AudioCodecsEnum.OPUS, f.AudioFormat.Codec));
        Assert.True(agent.GetStats().Frames > 0);
    }

    [Fact]
    public async Task Half_duplex_agent_is_deaf_while_it_speaks()
    {
        var recognizer = new FakeRecognizer();
        var options = new AgentSessionOptions
        {
            Instructions = "Echo.",
            Recognizer = recognizer,
            ChatClient = new EchoChatClient(),
            Synthesizer = new FakeSynthesizer { SentenceMs = 2000 },
            LoggerFactory = NullLoggerFactory.Instance,
        };
        await using var agent = new AgentParticipant("agent (test)", options, "Hi.", halfDuplex: true, NullLogger.Instance);
        int sent = 0;
        agent.OnFrame += _ => Interlocked.Increment(ref sent);
        await agent.StartAsync(CancellationToken.None);

        agent.Write(CallerFrame());
        await WaitUntil(() => recognizer.SamplesWritten > 0, "the caller's audio reaching the recogniser");

        recognizer.Hear("a long answer please");
        await WaitUntil(() => Volatile.Read(ref sent) > 0, "the agent speaking");

        int heard = recognizer.SamplesWritten;
        agent.Write(CallerFrame());
        agent.Write(CallerFrame());
        await Task.Delay(100);
        Assert.Equal(heard, recognizer.SamplesWritten);
    }

    [Fact]
    public async Task Speech_to_speech_greets_speaks_and_transcribes()
    {
        var engine = new FakeSpeechToSpeechEngine();
        var options = new AgentSessionOptions
        {
            Instructions = "",
            SpeechToSpeech = engine,
            LoggerFactory = NullLoggerFactory.Instance,
        };
        await using var agent = new AgentParticipant("openai (test)", options, "Welcome aboard.", halfDuplex: false,
            NullLogger.Instance, engine.Closed);
        var frames = new ConcurrentQueue<MediaFrame>();
        var transcript = new ConcurrentQueue<(string Speaker, string Text)>();
        agent.OnFrame += frames.Enqueue;
        agent.OnTranscript += (speaker, text) => transcript.Enqueue((speaker, text));

        // Greeted before it's started: it waits for the start.
        agent.Greet();
        await agent.StartAsync(CancellationToken.None);
        Assert.True(engine.Started);

        await WaitUntil(() => engine.Texts.Any(), "the greeting");
        var greeting = Assert.Single(engine.Texts);
        Assert.Contains("Welcome aboard.", greeting.Text);
        Assert.True(greeting.Respond);

        engine.Reply(BridgeAgentMediaStreamTests.Tone(4800), "Welcome aboard.");
        await WaitUntil(() => frames.Count >= 5, "the agent's voice");
        Assert.All(frames, f => Assert.Equal(960u, f.DurationRtpUnits));

        // Full duplex: the caller is heard while the agent speaks.
        agent.Write(CallerFrame());
        await WaitUntil(() => engine.SamplesWritten > 0, "the caller's audio reaching the engine");

        engine.UserSaid("what's on tonight");
        await WaitUntil(() => transcript.Contains(("you", "what's on tonight")), "the caller's transcript");
    }

    [Fact]
    public async Task Engine_closing_completes_the_participant()
    {
        var engine = new FakeSpeechToSpeechEngine();
        var options = new AgentSessionOptions
        {
            Instructions = "",
            SpeechToSpeech = engine,
            LoggerFactory = NullLoggerFactory.Instance,
        };
        await using var agent = new AgentParticipant("openai (test)", options, "Hi.", halfDuplex: false,
            NullLogger.Instance, engine.Closed);
        await agent.StartAsync(CancellationToken.None);
        Assert.False(agent.Completion.IsCompleted);

        engine.Close();

        await agent.Completion.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Disposing_disposes_the_owned_engines()
    {
        var synthesizer = new FakeSynthesizer();
        var recognizer = new FakeRecognizer();
        var options = new AgentSessionOptions
        {
            Instructions = "Echo.",
            Recognizer = recognizer,
            ChatClient = new EchoChatClient(),
            Synthesizer = synthesizer,
            LoggerFactory = NullLoggerFactory.Instance,
        };
        var agent = new AgentParticipant("agent (test)", options, "Hi.", halfDuplex: true, NullLogger.Instance, null, synthesizer);
        await agent.StartAsync(CancellationToken.None);

        await agent.DisposeAsync();

        Assert.True(synthesizer.Disposed);
        Assert.True(recognizer.Disposed);
        Assert.True(agent.Completion.IsCompleted);
    }

    private sealed class FakeRecognizer : ISpeechRecognizer
    {
        private int _samplesWritten;

        public event Action? OnSpeechStarted;
        public event Action<string>? OnPartialUtterance;
        public event Action<string>? OnUtterance;

        public int SamplesWritten => Volatile.Read(ref _samplesWritten);
        public bool Disposed { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void WriteAudio(ReadOnlySpan<short> pcm16, int sampleRateHz) => Interlocked.Add(ref _samplesWritten, pcm16.Length);

        public void Hear(string text)
        {
            OnSpeechStarted?.Invoke();
            OnPartialUtterance?.Invoke(text);
            OnUtterance?.Invoke(text);
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeSynthesizer : ISpeechSynthesizer
    {
        public int SentenceMs { get; init; } = 100;
        public bool Disposed { get; private set; }

        public async IAsyncEnumerable<AudioSegment> SynthesizeAsync(string text, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            yield return new AudioSegment(BridgeAgentMediaStreamTests.Tone(16000 * SentenceMs / 1000, 16000), 16000);
        }

        public void Dispose() => Disposed = true;
    }

    private sealed class FakeSpeechToSpeechEngine : ISpeechToSpeechEngine
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _samplesWritten;

        public int InputSampleRateHz => 48000;

        public event Action? OnSpeechStarted;
        public event Action<string>? OnUserTranscript;
        public event Action? OnResponseStarted;
        public event Action<AudioSegment>? OnAudio;
        public event Action<string>? OnAgentTranscript;
        public event Action? OnResponseDone;
#pragma warning disable CS0067 // No tools.
        public event Action<FunctionCallContent>? OnToolCall;
#pragma warning restore CS0067

        public bool Started { get; private set; }
        public int SamplesWritten => Volatile.Read(ref _samplesWritten);
        public ConcurrentQueue<(string Text, ChatRole Role, bool Respond)> Texts { get; } = new();
        public Task Closed => _closed.Task;

        public Task StartAsync(string instructions, IReadOnlyList<AITool> tools, CancellationToken cancellationToken = default)
        {
            Started = true;
            return Task.CompletedTask;
        }

        public void WriteAudio(ReadOnlySpan<short> pcm16) => Interlocked.Add(ref _samplesWritten, pcm16.Length);

        public Task SendTextAsync(string text, ChatRole role, bool respond, CancellationToken cancellationToken = default)
        {
            Texts.Enqueue((text, role, respond));
            return Task.CompletedTask;
        }

        public Task SendToolResultAsync(FunctionResultContent result, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public void CancelResponse() { }

        public void Reply(short[] pcm48k, string text)
        {
            OnResponseStarted?.Invoke();
            OnAudio?.Invoke(new AudioSegment(pcm48k, 48000));
            OnAgentTranscript?.Invoke(text);
            OnResponseDone?.Invoke();
        }

        public void UserSaid(string text)
        {
            OnSpeechStarted?.Invoke();
            OnUserTranscript?.Invoke(text);
        }

        public void Close() => _closed.TrySetResult();

        public ValueTask DisposeAsync()
        {
            _closed.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }
}
