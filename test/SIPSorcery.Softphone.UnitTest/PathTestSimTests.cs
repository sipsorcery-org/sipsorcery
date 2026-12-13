using SIPSorcery.Softphone;
using Xunit;
using Xunit.Abstractions;

namespace SIPSorcery.Softphone.UnitTest;

/// <summary>
/// The connection test's rules (PathTest) against simulated links with a known answer: each way a
/// bottleneck of a given rate with a queue in front of it (tail drop once it holds more than its
/// buffer), a one-way delay, random loss, and for a TCP relay a stall now and then (head-of-line
/// blocking: nothing lost, everything late). Two PathTests, a caller and a callee with clocks of
/// their own, send each other their packets and the call's audio (G.722-sized, 50 a second)
/// through them, as two softphones would.
/// </summary>
public class PathTestSimTests(ITestOutputHelper output)
{
    /// <summary>One way of a simulated path.</summary>
    private sealed class Link(int kbps, double bufferMs, double delayMs, double loss = 0, int seed = 1)
    {
        private readonly Random _rng = new(seed);
        private long _freeAt;
        /// <summary>Every so often (µs), nothing leaves for a while (µs): TCP's head-of-line blocking.</summary>
        public (long Every, long For) Stall { get; init; }
        public long Dropped { get; private set; }

        public bool Send(long now, int bytes, out long arrival)
        {
            arrival = 0;
            long start = Math.Max(now, _freeAt);
            if (Stall.Every > 0 && start % Stall.Every < Stall.For) start += Stall.For - start % Stall.Every;
            if ((start - now) / 1000.0 > bufferMs || _rng.NextDouble() < loss) { Dropped++; return false; }
            _freeAt = start + (long)(bytes * 8 * 1000.0 / kbps);
            arrival = _freeAt + (long)(delayMs * 1000);
            return true;
        }
    }

    private sealed record Result(PathReport Caller, PathReport Callee, PathSummary Summary);

    /// <summary>
    /// Runs a test from start to results: <paramref name="up"/> carries the caller's packets,
    /// <paramref name="down"/> the callee's. <paramref name="callerStopsAtUs"/>: the caller's user
    /// presses Stop test then. <paramref name="calleeId"/>: the test id the callee starts with (the
    /// caller's is 77); <paramref name="claim"/>, the callee's <see cref="PathTest.ClaimId"/>.
    /// </summary>
    private Result Run(Link up, Link down, bool metered = false, long callerStopsAtUs = -1, uint calleeId = 77, Func<uint, bool>? claim = null)
    {
        const int Overhead = 12 + 8 + 20;          // RTP, UDP and IPv4 headers
        const long Step = 2_000, CalleeLate = 37_000;   // poll every 2 ms; the callee's clock starts 37 ms later
        var a = new PathTest(true, 77, PathCaps.For(metered), new PathHalf("direct", "host", "udp"));
        var b = new PathTest(false, calleeId, PathCaps.For(false), new PathHalf("direct", "srflx", "udp")) { ClaimId = claim };
        a.Log += s => output.WriteLine($"A {s}");
        b.Log += s => output.WriteLine($"B {s}");
        var events = new PriorityQueue<Action, long>();
        PathReport? ra = null, rb = null;
        long nextAudio = 0;
        uint audioTs = 0;
        for (long t = 0; t < 60_000_000 && (ra == null || rb == null); t += Step)
        {
            while (events.TryPeek(out _, out long at) && at <= t) events.Dequeue()();
            if (t == callerStopsAtUs) a.Abort(1);
            foreach (var (p, _, _) in a.Poll(t))
                if (up.Send(t, p.Length + Overhead, out long arr)) { var copy = p; events.Enqueue(() => b.OnProbe(copy, arr - CalleeLate, copy.Length + Overhead), arr); }
            if (t >= CalleeLate)
                foreach (var (p, _, _) in b.Poll(t - CalleeLate))
                    if (down.Send(t, p.Length + Overhead, out long arr)) { var copy = p; events.Enqueue(() => a.OnProbe(copy, arr, copy.Length + Overhead), arr); }
            // The call's audio both ways: 80 bytes every 20 ms (G.722 at 64 kbit/s, 8 kHz RTP clock).
            if (t >= nextAudio)
            {
                nextAudio += 20_000;
                audioTs += 160;
                uint ts = audioTs;
                const int Audio = 80 + Overhead;
                if (up.Send(t, Audio, out long arrUp)) events.Enqueue(() => b.OnAudio(ts, 8000, Audio, arrUp - CalleeLate), arrUp);
                if (down.Send(t, Audio, out long arrDown)) events.Enqueue(() => a.OnAudio(ts, 8000, Audio, arrDown), arrDown);
            }
            if (ra == null && a.ReportDue) { ra = a.BuildReport(t); b.TheirReportArrived(); }
            if (rb == null && t >= CalleeLate && b.ReportDue) { rb = b.BuildReport(t - CalleeLate); a.TheirReportArrived(); }
        }
        Assert.NotNull(ra);
        Assert.NotNull(rb);
        var summary = PathSummary.Combine(ra!, rb, "Bob", new DateTime(2026, 12, 13, 14, 5, 0));
        output.WriteLine(summary.Text);
        output.WriteLine(summary.Short);
        return new Result(ra!, rb!, summary);
    }

    /// <summary>A fast, clean path: both ways ramp to the top, nothing queues, video both ways.</summary>
    [Fact]
    public void FastPathReachesTheTopBothWays()
    {
        var r = Run(new Link(20_000, 100, 20), new Link(20_000, 100, 25));
        Assert.Equal("carries", r.Caller.Sent.Outcome);
        Assert.Equal("ceiling", r.Caller.Sent.StopReason);
        Assert.Equal("carries", r.Callee.Sent.Outcome);
        Assert.Equal("ceiling", r.Callee.Sent.StopReason);
        Assert.InRange(r.Caller.Sent.CarriesKbps, 3900, 4600);
        Assert.InRange(r.Callee.Sent.CarriesKbps, 3900, 4600);
        Assert.NotNull(r.Caller.Sent.RttRest);
        Assert.InRange(r.Caller.Sent.RttRest!.MinMs, 44, 60);
        Assert.True(r.Summary.Up.VideoOk && r.Summary.Down.VideoOk, r.Summary.Verdict);
        Assert.Equal("HD video (720p)", r.Summary.Up.GoodFor);
        Assert.StartsWith("Video both ways: yes", r.Summary.Verdict);
        // Both ways at once ran, and held.
        Assert.NotNull(r.Caller.Sent.BothKbps);
        Assert.NotNull(r.Callee.Received.BothQueueMs);
        Assert.True(r.Caller.DurationMs < 40_000, $"took {r.Caller.DurationMs} ms");
    }

    /// <summary>
    /// A 1 Mbit/s uplink with a deep (cellular) buffer, a fast downlink: the queue builds above about
    /// 1 Mbit/s, the hold finds what it carries, and the other way goes to the top.
    /// </summary>
    [Fact]
    public void DeepBufferedUplinkFindsItsRate()
    {
        var r = Run(new Link(1000, 2000, 30), new Link(20_000, 200, 30));
        var up = r.Caller.Sent;
        Assert.Contains(up.StopReason, new[] { "delay", "deep-delay" });
        Assert.Contains(up.Outcome, new[] { "carries", "less-than" });
        // What it carries is the load plus the heartbeats and audio, under the link's 1 Mbit/s.
        Assert.InRange(up.CarriesKbps, 550, 1050);
        Assert.InRange(up.PeakKbps, 850, 1100);
        Assert.InRange(r.Callee.Received.PeakKbps, 850, 1100);
        Assert.True(r.Callee.Received.MaxQueueMs > 25, $"queue {r.Callee.Received.MaxQueueMs} ms");
        Assert.Equal("ceiling", r.Callee.Sent.StopReason);
        Assert.Contains("builds above", r.Summary.Up.Queue);
        Assert.Equal(0, r.Callee.Received.Lost);
    }

    /// <summary>
    /// The 13 December uplink: about 48 kbit/s, seconds of buffer. The heartbeats and the audio
    /// alone are more than it carries, so that direction skips its ramp and says so.
    /// </summary>
    [Fact]
    public void UplinkTooSlowForTheAudioSkipsItsRamp()
    {
        var r = Run(new Link(20_000, 200, 40), new Link(48, 6000, 40));
        Assert.Equal("overloaded", r.Callee.Sent.Outcome);
        Assert.InRange(r.Callee.Sent.RestKbps, 20, 60);
        Assert.Equal("not even audio", r.Summary.Down.GoodFor);
        Assert.False(r.Summary.Down.VideoOk);
        // The caller's direction still ramps, its feedback arriving late through the slow way back.
        Assert.NotEqual("not-run", r.Caller.Sent.Outcome);
        Assert.StartsWith("Video both ways: no", r.Summary.Verdict);
    }

    /// <summary>Random loss of 4% on a fast path: the ramp stops on loss, and the loss is reported as such.</summary>
    [Fact]
    public void RandomLossStopsTheRampOnLoss()
    {
        var r = Run(new Link(20_000, 100, 20, loss: 0.04, seed: 5), new Link(20_000, 100, 20));
        Assert.InRange(r.Callee.Received.LossPct, 2, 7);
        Assert.Equal("loss", r.Caller.Sent.StopReason);
        Assert.False(r.Summary.Up.VideoOk && r.Caller.Sent.Outcome == "carries" && r.Caller.Sent.CarriesKbps >= 4000);
        Assert.Equal(0, r.Caller.Received.Lost);
    }

    /// <summary>
    /// A TCP relay: nothing lost, but a 300 ms stall every 2 s. The delay rules catch it and
    /// the result says what the path carries between stalls, no more than the link's 3 Mbit/s.
    /// </summary>
    [Fact]
    public void TcpStallsShowAsDelay()
    {
        var r = Run(new Link(3000, 5000, 30) { Stall = (2_000_000, 300_000) }, new Link(20_000, 200, 30));
        Assert.Equal(0, r.Callee.Received.Lost);
        Assert.Contains(r.Caller.Sent.StopReason, new[] { "delay", "deep-delay" });
        Assert.True(r.Caller.Sent.CarriesKbps <= 3000, $"carries {r.Caller.Sent.CarriesKbps}");
    }

    /// <summary>A metered network makes the test light: a 1.6 Mbit/s top, no both-ways phase.</summary>
    [Fact]
    public void MeteredMakesItLight()
    {
        var r = Run(new Link(20_000, 100, 20), new Link(20_000, 100, 20), metered: true);
        Assert.True(r.Caller.Light && r.Callee.Light);
        Assert.Equal("ceiling", r.Callee.Sent.StopReason);
        Assert.Equal(PathTest.LightCeilingKbps, r.Callee.Sent.StopKbps);
        Assert.Null(r.Caller.Sent.BothKbps);
        Assert.True(r.Summary.Light);
    }

    /// <summary>
    /// The report the INFO carries leaves the windows out and stays small enough for SIP over UDP
    /// (RFC 3261 §18.1.1's 1300 bytes, with the INFO's own headers), and the far end reads it back
    /// to the same summary.
    /// </summary>
    [Fact]
    public void WireReportFitsUdpAndReadsBack()
    {
        var r = Run(new Link(1000, 2000, 30), new Link(20_000, 200, 30));
        foreach (var report in new[] { r.Caller, r.Callee })
        {
            var wire = report.ToWireJson();
            output.WriteLine($"{report.Role}: {wire.Length} bytes on the wire, {report.ToJson().Length} in full");
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(wire) < 900, $"{report.Role}'s report is {wire.Length} bytes");
            var back = PathReport.FromJson(wire);
            Assert.NotNull(back);
            Assert.Empty(back!.Sent.Windows);
            Assert.Equal(report.Sent.CarriesKbps, back.Sent.CarriesKbps);
            Assert.Equal(report.Received.PeakKbps, back.Received.PeakKbps);
        }
        var fromWire = PathSummary.Combine(r.Caller, PathReport.FromJson(r.Callee.ToWireJson()), "Bob", DateTime.Now);
        Assert.Equal(r.Summary.Up.Carries, fromWire.Up.Carries);
        Assert.Equal(r.Summary.Down.Peak, fromWire.Down.Peak);
        Assert.Equal(r.Summary.Verdict, fromWire.Verdict);
    }

    /// <summary>
    /// Stop test pressed mid-ramp: both ends say it was stopped, and the caller's direction is still
    /// a finding (at least the last clean step), not "not tested".
    /// </summary>
    [Fact]
    public void StoppedMidRampKeepsWhatItFound()
    {
        // Hello takes 2 s, then a step every 400 ms: 5 s in is about step 7 (720 kbit/s).
        var r = Run(new Link(20_000, 100, 20), new Link(20_000, 100, 25), callerStopsAtUs: 5_000_000);
        Assert.Equal("it was stopped", r.Caller.Aborted);
        Assert.Equal("stopped", r.Caller.Sent.Outcome);
        Assert.InRange(r.Caller.Sent.CarriesKbps, 300, 1500);
        Assert.StartsWith("at least", r.Summary.Up.Carries);
        Assert.Equal("not tested", r.Summary.Down.Carries);
    }

    /// <summary>The probe's header goes and comes back intact, and a packet of another test is ignored.</summary>
    /// <summary>
    /// Through a B2BUA (sipsorcery.com) each leg has its own Call-ID, so the two ends start a call's
    /// first test with ids of their own: the callee takes the caller's from its first hello, and the
    /// test runs as if they'd agreed.
    /// </summary>
    [Fact]
    public void CalleeTakesTheCallersTestId()
    {
        var claimed = new List<uint>();
        var r = Run(new Link(20_000, 100, 20), new Link(20_000, 100, 25), calleeId: 0x5eed, claim: id => { claimed.Add(id); return true; });
        Assert.Equal(77u, r.Caller.TestId);
        Assert.Equal(77u, r.Callee.TestId);
        Assert.Equal([77u], claimed);
        Assert.Equal("carries", r.Caller.Sent.Outcome);
        Assert.Equal("carries", r.Callee.Sent.Outcome);
        Assert.StartsWith("Video both ways: yes", r.Summary.Verdict);
    }

    /// <summary>An earlier test's id is never taken: its late hellos are ignored, and the callee hears nothing.</summary>
    [Fact]
    public void CalleeNeverTakesAnEarlierTestsId()
    {
        var r = Run(new Link(20_000, 100, 20), new Link(20_000, 100, 25), calleeId: 0x5eed, claim: id => id != 77);
        Assert.Equal(0x5eedu, r.Callee.TestId);
        Assert.Equal("nothing arrived from the other end", r.Callee.Aborted);
        Assert.Equal("nothing arrived from the other end", r.Caller.Aborted);
    }

    /// <summary>New ids are never 0 nor one the call's tests have had.</summary>
    [Fact]
    public void NewIdsAreNewForTheCall()
    {
        var had = new HashSet<uint>();
        for (int i = 0; i < 1000; i++)
        {
            uint id = PathTest.NewId(had.Contains);
            Assert.NotEqual(0u, id);
            Assert.True(had.Add(id));
        }
    }

    [Fact]
    public void HeaderRoundTrips()
    {
        var h = new PathProbe.Header { Type = PathProbe.Kind.Load, Phase = 2, Step = 7, TestId = 0xdeadbeef, Seq = 123456, SendUs = 9_876_543, Burst = 513, Index = 3, Count = 9, TargetKbps = 1600 };
        var b = new byte[PathProbe.HeaderSize];
        h.Write(b);
        Assert.True(PathProbe.Header.TryRead(b, out var back));
        Assert.Equal(h, back);
        b[0] = 2;
        Assert.False(PathProbe.Header.TryRead(b, out _));
    }
}
