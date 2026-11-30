//-----------------------------------------------------------------------------
// Filename: SegmentingSpeechRecognizerTests.cs
//
// Description: Tests for the voice-activity front-end that engines which
// transcribe whole utterances (sherpa-onnx, ElevenLabs Scribe) share.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 30 Nov 2026  Aaron Clauson   Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public class SegmentingSpeechRecognizerTests
{
    private const int RATE = 48000;   // As an Opus call delivers it.

    [Fact]
    public async Task UtteranceRaisesOnsetThenItsText()
    {
        using var recognizer = new RecordingRecognizer();
        await recognizer.StartAsync();

        int blocksAtOnset = -1;
        int blocks = 0;
        recognizer.OnSpeechStarted += () => blocksAtOnset = blocks;

        foreach (var block in Blocks(Silence(500), Tone(1000), Silence(1000)))
        {
            recognizer.WriteAudio(block, RATE);
            blocks++;
        }

        var heard = await recognizer.NextAsync();
        Assert.Equal(1, recognizer.Onsets);

        // The onset comes in the block that brings the speech to 200 ms: after 25 blocks of
        // silence and 9 of tone, or one more for the resampler's delay.
        Assert.InRange(blocksAtOnset, 25 + 9, 25 + 11);

        // 300 ms of pre-roll, the second of speech and the 600 ms of silence that ended it.
        Assert.InRange(heard.Length, Samples(1880), Samples(1920));
        Assert.Equal(16000, SegmentingSpeechRecognizer.SampleRateHz);
    }

    [Fact]
    public async Task ShortBurstIsIgnored()
    {
        using var recognizer = new RecordingRecognizer();
        await recognizer.StartAsync();

        foreach (var block in Blocks(Silence(200), Tone(100), Silence(1000), Tone(1000), Silence(1000)))
        {
            recognizer.WriteAudio(block, RATE);
        }

        // Only the real utterance is heard; the burst neither interrupts nor is transcribed.
        var heard = await recognizer.NextAsync();
        Assert.Equal(1, recognizer.Onsets);
        Assert.InRange(heard.Length, Samples(1880), Samples(1920));
        await Task.Delay(100);
        Assert.Single(recognizer.Transcribed);
    }

    [Fact]
    public async Task PauseShorterThanTheEndKeepsOneUtterance()
    {
        using var recognizer = new RecordingRecognizer();
        await recognizer.StartAsync();

        foreach (var block in Blocks(Tone(500), Silence(400), Tone(500), Silence(800), Tone(500), Silence(800)))
        {
            recognizer.WriteAudio(block, RATE);
        }

        // 400 ms of silence doesn't end an utterance; 800 ms does.
        var first = await recognizer.NextAsync();
        var second = await recognizer.NextAsync();
        Assert.Equal(2, recognizer.Onsets);
        Assert.InRange(first.Length, Samples(1980), Samples(2020));    // 500 + 400 + 500 + 600 trailing.
        Assert.InRange(second.Length, Samples(1280), Samples(1320));   // The 200 ms of silence left as pre-roll, 500 + 600.
    }

    [Fact]
    public async Task LongSpeechIsCutAtTheMaximum()
    {
        using var recognizer = new RecordingRecognizer(new SpeechSegmenterOptions { MaximumUtterance = TimeSpan.FromSeconds(2) });
        await recognizer.StartAsync();

        foreach (var block in Blocks(Tone(3000), Silence(1000)))
        {
            recognizer.WriteAudio(block, RATE);
        }

        var first = await recognizer.NextAsync();
        var second = await recognizer.NextAsync();
        Assert.InRange(first.Length, Samples(2000), Samples(2020));
        Assert.InRange(second.Length, Samples(1580), Samples(1620));   // The last second, and 600 ms of silence.
        Assert.Equal(2, recognizer.Onsets);
    }

    [Fact]
    public async Task NonSpeechMarkersAndFailuresAreDropped()
    {
        using var recognizer = new RecordingRecognizer();
        recognizer.Replies.Enqueue("[BLANK_AUDIO]");
        recognizer.Replies.Enqueue("!throw");
        recognizer.Replies.Enqueue("  Hello there.  ");
        var said = new List<string>();
        recognizer.OnUtterance += said.Add;
        await recognizer.StartAsync();

        foreach (var block in Blocks(Tone(500), Silence(800), Tone(500), Silence(800), Tone(500), Silence(800)))
        {
            recognizer.WriteAudio(block, RATE);
        }

        await recognizer.NextAsync();
        await recognizer.NextAsync();
        await recognizer.NextAsync();
        await WaitUntil(() => said.Count > 0);
        Assert.Equal(new[] { "Hello there." }, said);
    }

    [Fact]
    public async Task HearsNothingBeforeStartAndAnyRate()
    {
        using var recognizer = new RecordingRecognizer();
        foreach (var block in Blocks(Tone(1000), Silence(1000)))
        {
            recognizer.WriteAudio(block, RATE);
        }
        Assert.Equal(0, recognizer.Onsets);

        await recognizer.StartAsync();
        foreach (var block in Blocks(8000, Tone(1000, 8000), Silence(1000, 8000)))   // G.711's 8 kHz.
        {
            recognizer.WriteAudio(block, 8000);
        }

        // No pre-roll: the audio before the tone was never listened to.
        var heard = await recognizer.NextAsync();
        Assert.InRange(heard.Length, Samples(1580), Samples(1620));
    }

    [Fact]
    public void RejectsBadOptions()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecordingRecognizer(new SpeechSegmenterOptions { SpeechThreshold = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RecordingRecognizer(new SpeechSegmenterOptions { MaximumUtterance = TimeSpan.FromMilliseconds(500) }));
    }

    private static int Samples(int ms) => ms * SegmentingSpeechRecognizer.SampleRateHz / 1000;

    private static short[] Tone(int ms, int rate = RATE) =>
        Enumerable.Range(0, ms * rate / 1000).Select(i => (short)(3000 * Math.Sin(2 * Math.PI * 300 * i / rate))).ToArray();

    // Not quite silent: a quiet line has some noise on it.
    private static short[] Silence(int ms, int rate = RATE)
    {
        var random = new Random(ms);
        return Enumerable.Range(0, ms * rate / 1000).Select(_ => (short)random.Next(-50, 50)).ToArray();
    }

    // 20 ms blocks, as a call delivers them.
    private static IEnumerable<short[]> Blocks(params short[][] parts) => Blocks(RATE, parts);

    private static IEnumerable<short[]> Blocks(int rate, params short[][] parts)
    {
        var all = parts.SelectMany(p => p).ToArray();
        int size = rate / 50;
        for (int i = 0; i < all.Length; i += size)
        {
            yield return all.AsSpan(i, Math.Min(size, all.Length - i)).ToArray();
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }
    }

    private sealed class RecordingRecognizer : SegmentingSpeechRecognizer
    {
        private readonly SemaphoreSlim _arrived = new(0);

        public RecordingRecognizer(SpeechSegmenterOptions? options = null) : base(options)
        {
            OnSpeechStarted += () => Interlocked.Increment(ref _onsets);
        }

        private int _onsets;

        public int Onsets => Volatile.Read(ref _onsets);

        public ConcurrentQueue<short[]> Transcribed { get; } = new();

        public ConcurrentQueue<string> Replies { get; } = new();

        private readonly ConcurrentQueue<short[]> _pending = new();

        public async Task<short[]> NextAsync()
        {
            Assert.True(await _arrived.WaitAsync(TimeSpan.FromSeconds(5)), "No utterance was transcribed.");
            Assert.True(_pending.TryDequeue(out var pcm));
            return pcm!;
        }

        protected override Task<string> TranscribeAsync(ReadOnlyMemory<short> pcm16k, CancellationToken cancellationToken)
        {
            var pcm = pcm16k.ToArray();
            Transcribed.Enqueue(pcm);
            _pending.Enqueue(pcm);
            _arrived.Release();

            var reply = Replies.TryDequeue(out var r) ? r : $"{pcm.Length} samples";
            if (reply == "!throw")
            {
                throw new InvalidOperationException("The engine failed.");
            }
            return Task.FromResult(reply);
        }
    }
}
