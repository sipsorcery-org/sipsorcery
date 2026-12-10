//-----------------------------------------------------------------------------
// Filename: AudioFramePacerUnitTest.cs
//
// Description: Unit tests for the AudioFramePacer, driven with a test clock.
//
// Author(s):
// Claude Code
//
// History:
// 10 Dec 2026  Claude Code    Created.
//
// License:
// BSD 3-Clause "New" or "Revised" License, see included LICENSE.md file.
//-----------------------------------------------------------------------------

using System;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace SIPSorcery.Media.UnitTests;

[Trait("Category", "unit")]
public class AudioFramePacerUnitTest
{
    private const int PERIOD_MS = 20;

    /// <summary>
    /// Ticks on time send one frame each.
    /// </summary>
    [Fact]
    public void OnTimeTicks_SendOneFrameEach()
    {
        int frames = 0;
        var pacer = new AudioFramePacer(() => frames++, PERIOD_MS);

        for (int t = 0; t < 1000; t += PERIOD_MS)
        {
            Assert.Equal(1, pacer.SendDue(t));
        }

        Assert.Equal(50, frames);
    }

    /// <summary>
    /// Ticks a few milliseconds early or late each send one frame, rather than none followed by two.
    /// </summary>
    [Fact]
    public void TicksSlightlyEarlyOrLate_SendOneFrameEach()
    {
        var pacer = new AudioFramePacer(() => { }, PERIOD_MS);

        foreach (long t in new long[] { 0, 19, 38, 63, 79, 102, 118, 141 })
        {
            Assert.Equal(1, pacer.SendDue(t));
        }
    }

    /// <summary>
    /// A 20 ms timer on Windows fires on the 15.625 ms system timer tick, so up to 15.6 ms late.
    /// Each tick still sends one frame.
    /// </summary>
    [Fact]
    public void TicksOnTheWindowsSystemTimerTick_SendOneFrameEach()
    {
        var pacer = new AudioFramePacer(() => { }, PERIOD_MS);

        for (int k = 0; k < 500; k++)
        {
            long tick = (long)(Math.Ceiling(k * PERIOD_MS / 15.625) * 15.625);
            Assert.Equal(1, pacer.SendDue(tick));
        }
    }

    /// <summary>
    /// Ticks jittering either side of their due times, as a timer driven by a coarse clock does,
    /// each send one frame.
    /// </summary>
    [Fact]
    public void TicksJitteringAroundTheirTimes_SendOneFrameEach()
    {
        var pacer = new AudioFramePacer(() => { }, PERIOD_MS);
        var random = new Random(1477);

        Assert.Equal(1, pacer.SendDue(0));
        for (int k = 1; k < 500; k++)
        {
            Assert.Equal(1, pacer.SendDue(k * PERIOD_MS + random.Next(-9, 10)));
        }
    }

    /// <summary>
    /// A tick when the pacer is already a frame ahead of its clock sends nothing.
    /// </summary>
    [Fact]
    public void TickWhenAFrameAhead_SendsNothing()
    {
        var pacer = new AudioFramePacer(() => { }, PERIOD_MS);

        Assert.Equal(1, pacer.SendDue(0));
        Assert.Equal(1, pacer.SendDue(5));
        Assert.Equal(0, pacer.SendDue(10));
        Assert.Equal(1, pacer.SendDue(20));
    }

    /// <summary>
    /// A tick several periods late sends the frames that fell due meanwhile, where a timer that
    /// sends one frame per tick would fall behind for good (issue 1477).
    /// </summary>
    [Fact]
    public void LateTick_CatchesUpTheFramesThatFellDue()
    {
        var pacer = new AudioFramePacer(() => { }, PERIOD_MS);

        Assert.Equal(1, pacer.SendDue(0));
        Assert.Equal(1, pacer.SendDue(20));
        Assert.Equal(1, pacer.SendDue(40));
        // Frames 3 to 6 are due at 60 to 120 ms.
        Assert.Equal(4, pacer.SendDue(130));
        Assert.Equal(1, pacer.SendDue(140));
    }

    /// <summary>
    /// However irregular the ticks, as long as none is too far behind, the frames sent stay within
    /// one frame of the frames due by the clock.
    /// </summary>
    [Fact]
    public void IrregularTicks_FramesSentKeepToTheClock()
    {
        int frames = 0;
        var pacer = new AudioFramePacer(() => frames++, PERIOD_MS);
        var random = new Random(1477);

        for (long t = 0; t < 10_000; t += random.Next(5, 60))
        {
            pacer.SendDue(t);
            long framesDue = t / PERIOD_MS + 1;
            Assert.InRange(frames, framesDue, framesDue + 1);
        }
    }

    /// <summary>
    /// Catching up is allowed up to the limit.
    /// </summary>
    [Fact]
    public void BehindByTheCatchUpLimit_CatchesUp()
    {
        var pacer = new AudioFramePacer(() => { }, PERIOD_MS);

        Assert.Equal(1, pacer.SendDue(0));
        // Frames 1 to 11 are due by 220 ms: this tick's frame plus ten (200 ms) overdue.
        Assert.Equal(11, pacer.SendDue(PERIOD_MS + AudioFramePacer.MAX_CATCH_UP_MILLISECONDS));
    }

    /// <summary>
    /// A pacer further behind than the limit restarts its schedule from the late tick instead of
    /// sending a burst.
    /// </summary>
    [Fact]
    public void TickFarBehind_RestartsTheSchedule()
    {
        var pacer = new AudioFramePacer(() => { }, PERIOD_MS);

        Assert.Equal(1, pacer.SendDue(0));
        Assert.Equal(1, pacer.SendDue(1000));
        Assert.Equal(1, pacer.SendDue(1020));
        Assert.Equal(1, pacer.SendDue(1040));
    }

    [Fact]
    public void InitialDelay_FirstFrameIsDueAfterIt()
    {
        var pacer = new AudioFramePacer(() => { }, PERIOD_MS, 2 * PERIOD_MS);

        Assert.Equal(0, pacer.SendDue(0));
        // A first tick a little early still sends the first frame.
        Assert.Equal(1, pacer.SendDue(38));
        Assert.Equal(1, pacer.SendDue(60));
        Assert.Equal(1, pacer.SendDue(80));
    }

    /// <summary>
    /// The send method can stop the pacer, as a stream does when it runs out, part way through
    /// catching up.
    /// </summary>
    [Fact]
    public void DisposedFromTheSendMethod_SendsNoMore()
    {
        int frames = 0;
        AudioFramePacer pacer = null;
        pacer = new AudioFramePacer(() =>
        {
            if (++frames == 2)
            {
                pacer.Dispose();
            }
        }, PERIOD_MS);

        Assert.Equal(1, pacer.SendDue(0));
        Assert.Equal(1, pacer.SendDue(100));
        Assert.Equal(0, pacer.SendDue(200));
        Assert.Equal(2, frames);
    }

    [Fact]
    public async Task Start_SendsFramesOnTheTimer()
    {
        int frames = 0;
        using var pacer = new AudioFramePacer(() => Interlocked.Increment(ref frames), PERIOD_MS);
        pacer.Start();

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref frames) < 5 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(PERIOD_MS);
        }

        Assert.True(Volatile.Read(ref frames) >= 5);
    }
}
