//-----------------------------------------------------------------------------
// Filename: OpenAiRealtimeEngineTests.cs
//
// Description: Unit tests for OpenAiRealtimeEngine's handling of what OpenAI
// sends, with no connection: the model's voice bracketed by the server's output
// buffer events (audio arriving ahead of its started event, and a cancelled
// reply's tail), the caller starting to speak, and the transcripts.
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

using Microsoft.Extensions.Logging.Abstractions;
using SIPSorcery.Cli.Commands.Bridge;
using SIPSorcery.OpenAI.Realtime.Models;
using SIPSorcery.RealtimeAgents;
using SIPSorceryMedia.Abstractions;
using Xunit;

namespace SIPSorcery.Cli.UnitTest;

[Trait("Category", "unit")]
public class OpenAiRealtimeEngineTests
{
    private sealed class Recorder
    {
        public List<string> Events { get; } = new();
        public List<AudioSegment> Audio { get; } = new();

        public Recorder(OpenAiRealtimeEngine engine)
        {
            engine.OnSpeechStarted += () => Events.Add("speech");
            engine.OnResponseStarted += () => Events.Add("started");
            engine.OnResponseDone += () => Events.Add("done");
            engine.OnUserTranscript += text => Events.Add("you: " + text);
            engine.OnAgentTranscript += text => Events.Add("ai: " + text);
            engine.OnAudio += segment =>
            {
                Events.Add("audio");
                Audio.Add(segment);
            };
        }
    }

    private static OpenAiRealtimeEngine NewEngine() =>
        new("sk-test", RealtimeVoicesEnum.marin, NullLoggerFactory.Instance);

    private static EncodedAudioFrame Voice(short amplitude = 8000) =>
        new(0, AudioCommonlyUsedFormats.OpusWebRTC, 20,
            BridgeAgentMediaStreamTests.OpusFrame(BridgeAgentMediaStreamTests.Tone(960, amplitude: amplitude)));

    private static void Server(OpenAiRealtimeEngine engine, RealtimeEventBase message) =>
        engine.OnDataChannelMessage(null!, message);

    private static RealtimeEventBase Started() => new RealtimeServerEventOutputAudioBufferStarted { ResponseID = "r1" };
    private static RealtimeEventBase Stopped() => new RealtimeServerEventOutputAudioBufferStopped { ResponseID = "r1" };
    private static RealtimeEventBase Cleared() => new RealtimeServerEventOutputAudioBufferCleared { ResponseID = "r1" };

    [Fact]
    public async Task Reply_is_bracketed_by_the_output_buffer_events()
    {
        await using var engine = NewEngine();
        var recorder = new Recorder(engine);

        Server(engine, Started());
        engine.OnModelAudio(Voice());
        engine.OnModelAudio(Voice());
        Server(engine, Stopped());

        Assert.Equal(new[] { "started", "audio", "audio", "done" }, recorder.Events);
        Assert.All(recorder.Audio, a =>
        {
            Assert.Equal(48000, a.SampleRateHz);
            Assert.Equal(960, a.Pcm16.Length);
        });
    }

    [Fact]
    public async Task Voice_ahead_of_the_started_event_is_held_for_it()
    {
        await using var engine = NewEngine();
        var recorder = new Recorder(engine);

        // Silence ahead of a reply isn't held. (First: after voice, the decoder's overlap makes it audible.)
        engine.OnModelAudio(Voice(amplitude: 0));
        engine.OnModelAudio(Voice());
        engine.OnModelAudio(Voice());
        Assert.Empty(recorder.Events);

        Server(engine, Started());

        Assert.Equal(new[] { "started", "audio", "audio" }, recorder.Events);
    }

    [Fact]
    public async Task Held_voice_is_capped()
    {
        await using var engine = NewEngine();
        var recorder = new Recorder(engine);

        for (int i = 0; i < 25; i++)
        {
            engine.OnModelAudio(Voice());
        }
        Server(engine, Started());

        Assert.Equal(10, recorder.Audio.Count);
    }

    [Fact]
    public async Task Cancelled_reply_is_dropped_until_cleared()
    {
        await using var engine = NewEngine();
        var recorder = new Recorder(engine);

        Server(engine, Started());
        engine.OnModelAudio(Voice());
        engine.CancelResponse();
        engine.OnModelAudio(Voice());                // The cancelled reply's tail.
        engine.OnModelAudio(Voice());
        Server(engine, Cleared());

        Assert.Equal(new[] { "started", "audio", "done" }, recorder.Events);

        // The next reply plays.
        Server(engine, Started());
        engine.OnModelAudio(Voice());
        Assert.Equal(new[] { "started", "audio", "done", "started", "audio" }, recorder.Events);
    }

    [Fact]
    public async Task Caller_speech_and_transcripts_are_raised()
    {
        await using var engine = NewEngine();
        var recorder = new Recorder(engine);

        Server(engine, new RealtimeServerEventInputAudioBufferSpeechStarted { AudioStartMs = 100, ItemID = "i1" });
        Server(engine, new RealtimeServerEventConversationItemInputAudioTranscriptionCompleted
        {
            ItemID = "i1",
            ContentIndex = 0,
            Transcript = " Who are you? ",
        });
        Server(engine, new RealtimeServerEventConversationItemInputAudioTranscriptionCompleted
        {
            ItemID = "i2",
            ContentIndex = 0,
            Transcript = "  ",
        });
        Server(engine, new RealtimeServerEventResponseAudioTranscriptDone
        {
            ResponseId = "r1",
            ItemId = "i3",
            OutputIndex = 0,
            ContentIndex = 0,
            Transcript = "Max Headroom.",
        });

        Assert.Equal(new[] { "speech", "you: Who are you?", "ai: Max Headroom." }, recorder.Events);
    }

    [Fact]
    public async Task Tools_are_refused()
    {
        await using var engine = NewEngine();
        var tool = Microsoft.Extensions.AI.AIFunctionFactory.Create(() => "x", "noop");

        await Assert.ThrowsAsync<NotSupportedException>(() => engine.StartAsync("", new[] { tool }));
    }
}
