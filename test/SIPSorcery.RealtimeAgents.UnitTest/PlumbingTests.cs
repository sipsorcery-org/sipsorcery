//-----------------------------------------------------------------------------
// Filename: PlumbingTests.cs
//
// Description: Tests for the resampler and the sentence splitter.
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
using Xunit;

namespace SIPSorcery.RealtimeAgents.UnitTest;

public class StreamingResamplerTests
{
    [Theory]
    [InlineData(16000, 8000)]
    [InlineData(8000, 48000)]
    [InlineData(24000, 8000)]
    [InlineData(22050, 48000)]
    [InlineData(48000, 16000)]
    public void OutputLengthMatchesTheRatio(int inputRate, int outputRate)
    {
        var resampler = new StreamingResampler(inputRate, outputRate);
        var input = TestAudio.Tone(1000, inputRate);

        int produced = resampler.Process(input).Length + resampler.Flush().Length;

        // The flush adds the filter's tail: at most a few output samples.
        Assert.InRange(produced, outputRate - 2, outputRate + 60);
    }

    [Fact]
    public void ToneInThePassBandKeepsItsLevel()
    {
        var output = Resample(TestAudio.Tone(1000, 16000, frequencyHz: 1000), 16000, 8000);

        Assert.InRange(Rms(output) / Rms(TestAudio.Tone(1000, 8000, frequencyHz: 1000)), 0.95, 1.05);
    }

    [Fact]
    public void ToneAboveTheNewNyquistIsFilteredNotAliased()
    {
        // 6 kHz can't exist at 8 kHz; linear interpolation folds it down to 2 kHz.
        var input = TestAudio.Tone(1000, 16000, frequencyHz: 6000);
        var output = Resample(input, 16000, 8000);

        Assert.True(Rms(output) < 0.03 * Rms(input), $"Aliased energy too high: {Rms(output):F1} vs {Rms(input):F1}.");
    }

    [Fact]
    public void ChunkedInputGivesTheSameOutputAsOneBlock()
    {
        var input = TestAudio.Tone(500, 16000, frequencyHz: 700);

        var whole = Resample(input, 16000, 8000);

        var chunked = new StreamingResampler(16000, 8000);
        var pieces = new List<short>();
        for (int i = 0; i < input.Length; i += 37)
        {
            pieces.AddRange(chunked.Process(input.AsSpan(i, Math.Min(37, input.Length - i))));
        }
        pieces.AddRange(chunked.Flush());

        Assert.Equal(whole, pieces.ToArray());
    }

    [Fact]
    public void SameRatePassesThrough()
    {
        var input = TestAudio.Tone(20, 8000);
        var resampler = new StreamingResampler(8000, 8000);

        Assert.Equal(input, resampler.Process(input));
        Assert.Empty(resampler.Flush());
    }

    private static short[] Resample(short[] input, int inputRate, int outputRate)
    {
        var resampler = new StreamingResampler(inputRate, outputRate);
        return resampler.Process(input).Concat(resampler.Flush()).ToArray();
    }

    /// <summary>RMS, skipping the edges where the filter starts and stops.</summary>
    private static double Rms(short[] pcm)
    {
        int edge = pcm.Length / 10;
        var middle = pcm.Skip(edge).Take(pcm.Length - 2 * edge).ToArray();
        return Math.Sqrt(middle.Average(s => (double)s * s));
    }
}

public class SentenceSplitterTests
{
    [Fact]
    public void SentencesSpanChunks()
    {
        var splitter = new SentenceSplitter();
        var sentences = new List<string>();

        sentences.AddRange(splitter.Append("Hello the"));
        sentences.AddRange(splitter.Append("re. How"));
        sentences.AddRange(splitter.Append(" are you? Fine"));

        Assert.Equal(new[] { "Hello there.", "How are you?" }, sentences);
        Assert.Equal("Fine", splitter.Flush());
        Assert.Null(splitter.Flush());
    }

    [Fact]
    public void WaitsForWhatFollowsAFullStop()
    {
        var splitter = new SentenceSplitter();

        Assert.Empty(splitter.Append("It costs 3."));
        Assert.Empty(splitter.Append("5 dollars"));
        Assert.Equal(new[] { "It costs 3.5 dollars!" }, splitter.Append("! "));
    }

    [Fact]
    public void AbbreviationsAndInitialsDontEndASentence()
    {
        var splitter = new SentenceSplitter();

        var sentences = splitter.Append("Dr. Smith is in, e.g. today. J. Smith is out. Bye ");

        Assert.Equal(new[] { "Dr. Smith is in, e.g. today.", "J. Smith is out." }, sentences);
        Assert.Equal("Bye", splitter.Flush());
    }

    [Fact]
    public void ClosingQuotesStayWithTheirSentence()
    {
        var splitter = new SentenceSplitter();

        Assert.Equal(new[] { "He said \"no.\"" }, splitter.Append("He said \"no.\" Then"));
    }

    [Fact]
    public void LineBreaksEndASentence()
    {
        var splitter = new SentenceSplitter();

        Assert.Equal(new[] { "First line", "Second line" }, splitter.Append("First line\r\nSecond line\n"));
    }

    [Fact]
    public void ARunOnIsCutAtACommaBeforeItGetsTooLong()
    {
        var splitter = new SentenceSplitter();
        var text = string.Join(", ", Enumerable.Repeat("and then something else happened", 10));

        var sentences = splitter.Append(text);

        Assert.NotEmpty(sentences);
        Assert.All(sentences, s => Assert.True(s.Length <= SentenceSplitter.MaxLength));
        Assert.EndsWith(",", sentences[0]);
    }
}
