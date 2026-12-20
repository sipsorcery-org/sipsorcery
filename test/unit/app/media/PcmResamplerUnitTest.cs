//-----------------------------------------------------------------------------
// Filename: PcmResamplerUnitTest.cs
//
// Description: Unit tests for the PcmResampler.
//
// Author(s):
// Aaron Clauson (aaron@sipsorcery.com)
//
// History:
// 11 Jun 2026  Aaron Clauson   Created, Dublin, Ireland.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Media.UnitTests;

[Trait("Category", "unit")]
public class PcmResamplerUnitTest
{
    private Microsoft.Extensions.Logging.ILogger logger = null;

    public PcmResamplerUnitTest(Xunit.Abstractions.ITestOutputHelper output)
    {
        logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
    }

    [Theory]
    [InlineData(8000, 16000)]
    [InlineData(8000, 48000)]
    [InlineData(16000, 8000)]
    [InlineData(16000, 48000)]
    [InlineData(48000, 8000)]
    [InlineData(48000, 16000)]
    [InlineData(44100, 48000)]
    public void ResampleProducesCorrectDuration(int inRate, int outRate)
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        short[] pcm = new short[inRate / 50]; // 20ms.

        var resampled = PcmResampler.Resample(pcm, inRate, outRate);

        Assert.Equal(outRate / 50, resampled.Length);
    }

    /// <summary>
    /// Upsampling a linear ramp must interpolate intermediate values rather than repeat
    /// samples. Sample repetition mirrors the source spectrum at multiples of the input
    /// rate, which wideband codecs (e.g. OPUS at 48KHz) transmit faithfully and which is
    /// audible as harsh, metallic artifacts.
    /// </summary>
    [Fact]
    public void UpsampleInterpolatesBetweenSamples()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        short[] ramp = Enumerable.Range(0, 160).Select(x => (short)(x * 60)).ToArray(); // 20ms of 8KHz ramp.

        var resampled = PcmResampler.Resample(ramp, 8000, 48000);

        Assert.Equal(960, resampled.Length);

        // With linear interpolation each output step on a ramp is one sixth of the input
        // step. Sample repetition produces runs of six identical values instead.
        for (int i = 1; i < 12; i++)
        {
            Assert.Equal(10, resampled[i] - resampled[i - 1]);
        }
    }

    [Fact]
    public void ResampleSameRateReturnsInput()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        short[] pcm = { 1, 2, 3, 4 };

        var resampled = PcmResampler.Resample(pcm, 8000, 8000);

        Assert.Same(pcm, resampled);
    }

    /// <summary>
    /// Taken down to 8 kHz, a tone above 4 kHz can't exist. Without a filter it folds back down:
    /// 6 kHz at 24 kHz, one sample in three, is a 2 kHz tone as loud as the original.
    /// </summary>
    [Theory]
    [InlineData(24000, 6000)]
    [InlineData(16000, 5000)]
    [InlineData(48000, 7000)]
    [InlineData(44100, 6000)]
    public void DownsampleFiltersWhatIsAboveTheNewNyquist(int inRate, int frequency)
    {
        var input = Tone(inRate, frequency, 1000);

        var output = ResampleInFrames(input, inRate, 8000);

        Assert.True(Rms(output) < 0.03 * Rms(input), $"Aliased energy too high: {Rms(output):F1} against {Rms(input):F1}.");
    }

    /// <summary>
    /// A tone in the pass band, taken down 20 ms at a time, comes out as the same tone, at the
    /// edges of the frames too.
    /// </summary>
    [Theory]
    [InlineData(24000)]
    [InlineData(16000)]
    [InlineData(48000)]
    [InlineData(44100)]
    public void DownsampleKeepsThePassBandAcrossFramesUnitTest(int inRate)
    {
        var expected = Tone(8000, 1000, 1000);

        var output = ResampleInFrames(Tone(inRate, 1000, 1000), inRate, 8000);

        Assert.Equal(expected.Length, output.Length);
        var error = output.Zip(expected, (a, b) => (short)(a - b)).ToArray();
        Assert.True(Rms(error) < 0.01 * Rms(expected), $"Too far from the tone: {Rms(error):F1} against {Rms(expected):F1}.");
    }

    /// <summary>
    /// The stream resampler gives the same output however its input is cut up, and filters
    /// what is above the new Nyquist frequency.
    /// </summary>
    [Theory]
    [InlineData(24000, 8000)]
    [InlineData(44100, 8000)]
    [InlineData(8000, 48000)]
    public void StreamGivesTheSameOutputHoweverItsInputIsCutUnitTest(int inRate, int outRate)
    {
        var input = Tone(inRate, 700, 500);

        var whole = new PcmStreamResampler(inRate, outRate);
        var expected = whole.Process(input).Concat(whole.Flush()).ToArray();

        var chunked = new PcmStreamResampler(inRate, outRate);
        var pieces = new List<short>();
        for (int i = 0; i < input.Length; i += 37)
        {
            pieces.AddRange(chunked.Process(input.AsSpan(i, Math.Min(37, input.Length - i))));
        }
        pieces.AddRange(chunked.Flush());

        Assert.Equal(expected, pieces.ToArray());
        Assert.InRange(expected.Length, outRate / 2, outRate / 2 + 60);
    }

    [Fact]
    public void StreamFiltersWhatIsAboveTheNewNyquistUnitTest()
    {
        var input = Tone(24000, 6000, 1000);
        var resampler = new PcmStreamResampler(24000, 8000);

        var output = resampler.Process(input).Concat(resampler.Flush()).ToArray();

        Assert.True(Rms(output) < 0.03 * Rms(input), $"Aliased energy too high: {Rms(output):F1} against {Rms(input):F1}.");
    }

    /// <summary>
    /// With keepBlockLength each 20 ms frame comes out as 20 ms, the first one too, as the same
    /// audio as in one block, and with the level of the tone.
    /// </summary>
    [Theory]
    [InlineData(24000, 8000)]
    [InlineData(44100, 8000)]
    [InlineData(8000, 48000)]
    [InlineData(16000, 8000)]
    public void StreamCanKeepTheLengthOfEachBlockUnitTest(int inRate, int outRate)
    {
        var input = Tone(inRate, 700, 500);
        var expected = new PcmStreamResampler(inRate, outRate, keepBlockLength: true).Process(input);

        var resampler = new PcmStreamResampler(inRate, outRate, keepBlockLength: true);
        var output = new List<short>();
        for (int i = 0; i < input.Length; i += inRate / 50)
        {
            var frame = resampler.Process(input.AsSpan(i, inRate / 50));
            Assert.Equal(outRate / 50, frame.Length);
            output.AddRange(frame);
        }

        Assert.Equal(expected, output.ToArray());
        var afterTheStart = output.Skip(outRate / 50).ToArray();
        Assert.InRange(Rms(afterTheStart) / Rms(Tone(outRate, 700, 100)), 0.99, 1.01);
    }

    /// <summary>The way a sending source uses it: each 20 ms frame on its own.</summary>
    private static short[] ResampleInFrames(short[] pcm, int inRate, int outRate)
    {
        int frame = inRate / 50;
        var output = new List<short>();
        for (int i = 0; i < pcm.Length; i += frame)
        {
            output.AddRange(PcmResampler.Resample(pcm.Skip(i).Take(frame).ToArray(), inRate, outRate));
        }
        return output.ToArray();
    }

    private static short[] Tone(int rate, double frequency, int milliseconds)
    {
        var pcm = new short[rate * milliseconds / 1000];
        for (int i = 0; i < pcm.Length; i++)
        {
            pcm[i] = (short)Math.Round(8000 * Math.Sin(2 * Math.PI * frequency * i / rate));
        }
        return pcm;
    }

    private static double Rms(short[] pcm)
    {
        return Math.Sqrt(pcm.Average(x => (double)x * x));
    }
}
