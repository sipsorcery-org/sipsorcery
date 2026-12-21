//-----------------------------------------------------------------------------
// Filename: PcmLossConcealerUnitTest.cs
//
// Description: Unit tests for the PcmLossConcealer.
//
// History:
// 20 Dec 2026  Tiz             Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Linq;
using Microsoft.Extensions.Logging;
using SIPSorcery.UnitTests;
using Xunit;

namespace SIPSorcery.Media.UnitTests;

[Trait("Category", "unit")]
public class PcmLossConcealerUnitTest
{
    private Microsoft.Extensions.Logging.ILogger logger = null;

    public PcmLossConcealerUnitTest(Xunit.Abstractions.ITestOutputHelper output)
    {
        logger = SIPSorcery.UnitTests.TestLogHelper.InitTestLogger(output);
    }

    /// <summary>
    /// With nothing lost, what comes out is what went in, with no delay.
    /// </summary>
    [Theory]
    [InlineData(8000)]
    [InlineData(16000)]
    [InlineData(48000)]
    public void PassesReceivedAudioThroughUnchangedUnitTest(int rate)
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var voice = Voice(rate, 200);
        var concealer = new PcmLossConcealer(rate);
        var output = Run(concealer, voice, rate, lostFrom: 0, lostMs: 0);

        Assert.Equal(voice, output);
    }

    /// <summary>
    /// A lost 20 ms of a steady voice is made up from its pitch period: what was lost, at full
    /// level for the first 10 ms, and fading by a fifth over the next 10, where leaving it out or
    /// filling it with silence loses all of it.
    /// </summary>
    [Theory]
    [InlineData(8000)]
    [InlineData(16000)]
    [InlineData(48000)]
    public void ConcealsALostPacketWithTheVoiceUnitTest(int rate)
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var voice = Voice(rate, 300);
        var concealer = new PcmLossConcealer(rate);
        int lostFrom = rate / 5, lost = rate / 50;
        var output = Run(concealer, voice, rate, lostFrom, 20);

        double Error(int count) => Rms(Enumerable.Range(lostFrom, count).Select(i => (double)output[i] - voice[i]));
        double signal = Rms(voice.Skip(lostFrom).Take(lost).Select(s => (double)s));
        logger.LogDebug("Error {First:F0} in the first 10 ms, {All:F0} in all, against a signal of {Signal:F0}.", Error(lost / 2), Error(lost), signal);

        // The fade alone is 0 to 20% off over the second 10 ms, about 8% over the 20 ms.
        Assert.True(Error(lost / 2) < signal * 0.02, $"The first 10 ms are {Error(lost / 2):F0} off a signal of {signal:F0}.");
        Assert.True(Error(lost) < signal * 0.1, $"The made up audio is {Error(lost):F0} off a signal of {signal:F0}.");
        Assert.Equal(lost, concealer.ConcealedSamples);
        Assert.Equal(1, concealer.ConcealmentEvents);
    }

    /// <summary>
    /// The made up audio holds for 10 ms, then fades, and is silent from 60 ms into the loss.
    /// </summary>
    [Fact]
    public void FadesToSilenceOver60MsUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        const int rate = 8000;
        var voice = Voice(rate, 400);
        var concealer = new PcmLossConcealer(rate);
        int lostFrom = 1600;
        var output = Run(concealer, voice, rate, lostFrom, 100);

        int start = lostFrom;
        double Level(int fromMs, int toMs) => Rms(output.Skip(start + fromMs * 8).Take((toMs - fromMs) * 8).Select(s => (double)s));
        double full = Level(0, 10);
        Assert.True(Level(20, 30) < full * 0.8);
        Assert.True(Level(40, 50) < Level(20, 30));
        Assert.True(Level(50, 60) < full * 0.25);
        Assert.All(output.Skip(start + 60 * 8).Take(40 * 8), s => Assert.Equal(0, s));
    }

    /// <summary>
    /// A concealer set for a speech recogniser fades at once, and is silent from 30 ms into the loss.
    /// </summary>
    [Fact]
    public void ShorterConcealmentFadesSoonerUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        const int rate = 8000;
        var voice = Voice(rate, 400);
        var concealer = new PcmLossConcealer(rate, 0, 30);
        int lostFrom = 1600;
        var output = Run(concealer, voice, rate, lostFrom, 60);

        int start = lostFrom;
        double Level(int fromMs, int toMs) => Rms(output.Skip(start + fromMs * 8).Take((toMs - fromMs) * 8).Select(s => (double)s));
        Assert.True(Level(10, 20) < Level(0, 10));
        Assert.True(Level(20, 30) < Level(0, 10) * 0.4);
        Assert.All(output.Skip(start + 30 * 8).Take(30 * 8), s => Assert.Equal(0, s));
    }

    /// <summary>
    /// The audio after a loss is crossfaded into: no step bigger than the voice's own.
    /// </summary>
    [Theory]
    [InlineData(20)]
    [InlineData(40)]
    [InlineData(100)]
    public void JoinsTheAudioAfterALossSmoothlyUnitTest(int lostMs)
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        const int rate = 8000;
        var voice = Voice(rate, 400);
        var concealer = new PcmLossConcealer(rate);
        var output = Run(concealer, voice, rate, lostFrom: 1600, lostMs);

        int largestStep = Enumerable.Range(1, voice.Length - 1).Max(i => Math.Abs(voice[i] - voice[i - 1]));
        int largestJoin = Enumerable.Range(1600, (lostMs + 30) * 8).Max(i => Math.Abs(output[i] - output[i - 1]));
        Assert.True(largestJoin <= largestStep * 1.1, $"A step of {largestJoin} where the voice's largest is {largestStep}.");
    }

    /// <summary>
    /// How the received and lost audio is cut into calls doesn't change the output.
    /// </summary>
    [Fact]
    public void GivesTheSameOutputHoweverItsInputIsCutUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        const int rate = 16000;
        var voice = Voice(rate, 1000);
        var random = new Random(7);
        var lost = Enumerable.Range(0, voice.Length / 160).Select(i => i > 4 && random.NextDouble() < 0.3).ToArray();

        short[] Cut(int piece)
        {
            var concealer = new PcmLossConcealer(rate);
            var output = new short[voice.Length];
            for (int at = 0; at < voice.Length;)
            {
                bool isLost = lost[at / 160];
                int count = Math.Min(piece, (at / 160 + 1) * 160 - at);
                if (isLost)
                {
                    concealer.Conceal(output.AsSpan(at, count));
                }
                else
                {
                    concealer.Process(voice.AsSpan(at, count), output.AsSpan(at, count));
                }
                at += count;
            }
            return output;
        }

        var whole = Cut(160);
        Assert.Equal(whole, Cut(37));
        Assert.Equal(whole, Cut(1));
    }

    [Fact]
    public void OutputTooShortThrowsUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        var concealer = new PcmLossConcealer(8000);
        Assert.Throws<ArgumentException>(() => concealer.Process(new short[160], new short[80]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PcmLossConcealer(4000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PcmLossConcealer(8000, -1, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PcmLossConcealer(8000, 0, 0));
    }

#if NETCOREAPP
    [Fact]
    public void AllocatesNothingPerCallUnitTest()
    {
        logger.LogDebug("--> {MethodName}", TestHelper.GetCurrentMethodName());
        logger.BeginScope(TestHelper.GetCurrentMethodName());

        const int rate = 48000;
        var voice = Voice(rate, 100);
        var output = new short[voice.Length];
        var concealer = new PcmLossConcealer(rate);

        void Round()
        {
            concealer.Process(voice, output);
            concealer.Conceal(output.AsSpan(0, 960));
            concealer.Conceal(output.AsSpan(0, 960));
        }

        Round();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++)
        {
            Round();
        }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
#endif

    // A steady voiced sound: 160 Hz and its harmonics, so its period is a whole number of samples at each rate.
    private static short[] Voice(int rate, int milliseconds)
    {
        var samples = new short[rate * milliseconds / 1000];
        for (int i = 0; i < samples.Length; i++)
        {
            double t = (double)i / rate, value = 0;
            for (int harmonic = 1; harmonic <= 5; harmonic++)
            {
                value += Math.Sin(2 * Math.PI * 160 * harmonic * t + harmonic) / harmonic;
            }
            samples[i] = (short)(6000 * value);
        }
        return samples;
    }

    // Plays the voice through the concealer in 10 ms pieces, with lostMs of it lost from sample lostFrom.
    private static short[] Run(PcmLossConcealer concealer, short[] voice, int rate, int lostFrom, int lostMs)
    {
        int piece = rate / 100;
        int lostTo = lostFrom + lostMs * rate / 1000;
        var output = new short[voice.Length];
        for (int at = 0; at < voice.Length; at += piece)
        {
            if (at >= lostFrom && at < lostTo)
            {
                concealer.Conceal(output.AsSpan(at, piece));
            }
            else
            {
                concealer.Process(voice.AsSpan(at, piece), output.AsSpan(at, piece));
            }
        }
        return output;
    }

    private static double Rms(System.Collections.Generic.IEnumerable<double> values) => Math.Sqrt(values.Select(v => v * v).Average());
}
