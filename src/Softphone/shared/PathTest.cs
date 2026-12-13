using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace SIPSorcery.Softphone;

/// <summary>
/// One end of a connection test (docs/bandwidth-test.md): what to send when, and what to make of
/// what arrives. Both ends run the same code; the caller leads the schedule:
/// <list type="number">
/// <item><b>Hello</b>: heartbeats both ways, 20 a second, each carrying feedback, and each end's caps
/// and half of the path; at least 2 s and 10 round trips, at most 5 s.</item>
/// <item><b>Caller → callee</b>: the caller's ramp, from the callee's feedback; then a drain and a hold.</item>
/// <item><b>Callee → caller</b>: the same the other way.</item>
/// <item><b>Both ways</b>: each direction at 70% of what it carries, 2 s (skipped if either carries under
/// 200 kbit/s, and in light mode).</item>
/// <item><b>Results</b>: each end's <see cref="PathReport"/>, sent in an INFO (the runner's part).</item>
/// </list>
/// The ramp goes up <see cref="RampKbps"/>, 400 ms a step, in bursts of 1,200-byte packets 30 times
/// a second (as video goes out), and stops at the first of: delay building (the standing queue over
/// <c>T</c> three windows running, or over 150 ms in one), loss (over 2% in a step, or 5% in a
/// window; TURN TCP drops count), no feedback, the ceiling or the byte budget. Then heartbeats only
/// until the queue drains, then a 1.5 s hold just below to confirm (and once more at three
/// quarters if that fails). A step only goes up once feedback covering half the step before has
/// come back clean, so a slow feedback path holds the ramp rather than letting it climb blind.
///
/// Times are microseconds of this end's own clock since its test started (the caller's to give,
/// as <see cref="VideoRate"/>'s are), so the rules can be tried against simulated links. Every
/// method takes the one lock: packets arrive on the receive threads, <see cref="Poll"/> comes on
/// the runner's sending thread.
/// </summary>
public sealed class PathTest
{
    public enum Phase : byte { Hello = 0, CallerSends = 1, CalleeSends = 2, BothWays = 3, Results = 4 }

    public const int DefaultCeilingKbps = 4000, LightCeilingKbps = 1600;
    public const int DefaultBudgetKB = 2500, LightBudgetKB = 700;
    public static readonly int[] RampKbps = [150, 200, 250, 330, 430, 560, 720, 940, 1200, 1600, 2000, 2700, 3500, 4000];

    internal const long WindowUs = 100_000, StepUs = 400_000, BurstUs = 1_000_000 / 30;
    private const long HeartbeatUs = 50_000, SlowHeartbeatUs = 200_000, HelloEveryUs = 200_000;
    private const long HelloMinUs = 2_000_000, HelloMaxUs = 5_000_000, DrainMaxUs = 3_000_000;
    private const long BothUs = 2_000_000, TestMaxUs = 40_000_000, DirectionMaxUs = 12_000_000;
    private const long NothingBackUs = 5_000_000, ReportWaitUs = 600_000, HoldCheckWaitUs = 1_000_000;
    private const long ReorderUs = 50_000;
    private const double QueueFloorMs = 25, QueueDeepMs = 150;

    // The header's step byte: a ramp step's index, or what the sender is doing otherwise.
    internal const byte StepDrain = 0x80, StepHold = 0x81, StepHoldLower = 0x82, StepDone = 0x83, StepBoth = 0x84, StepIdle = 0xFF;

    /// <summary>Abort reasons, as the abort packet carries them.</summary>
    public static readonly string[] AbortReasons = ["", "it was stopped", "the path changed", "the call ended", "it ran too long", "nothing arrived from the other end"];

    private readonly object _lock = new();
    private readonly Random _random = new();
    private readonly byte[] _fill = new byte[PathProbe.LoadSize];

    public bool IsCaller { get; }
    /// <summary>
    /// The test's id, in every packet and both reports. The end that starts a test picks it at random
    /// (<see cref="NewId"/>); the other end takes it from that end's hello. On a call's first test both
    /// ends start as it connects, so the callee takes the caller's (<see cref="ClaimId"/>).
    /// </summary>
    public uint TestId => _testId;
    private volatile uint _testId;
    private bool _tookId;
    /// <summary>
    /// A hello with another test's id: records the id with the call's, and says whether its tests
    /// hadn't had it. The callee takes the caller's id from its first hello if so (never an earlier
    /// test's, whose late packets must not join this one). The caller only records them, so the
    /// callee's hellos from before it took the id can't start a test of the caller's once this one's
    /// done. Null: the callee takes any.
    /// </summary>
    public Func<uint, bool>? ClaimId { get; set; }
    private readonly PathCaps _ours;
    private PathHalf _ourPath;
    private PathCaps? _theirCaps;
    private PathHalf? _theirPath;
    /// <summary>A line for the log: one per step and the result.</summary>
    public event Action<string>? Log;

    public PathTest(bool caller, uint testId, PathCaps caps, PathHalf path)
    {
        IsCaller = caller;
        _testId = testId;
        _ours = caps;
        _ourPath = path;
        _random.NextBytes(_fill);
    }

    /// <summary>
    /// A new test id: random, never 0, and not one <paramref name="used"/> says an earlier test on the
    /// call had. Not from the Call-ID: a B2BUA (sipsorcery.com is one) gives each leg its own.
    /// </summary>
    public static uint NewId(Func<uint, bool>? used = null)
    {
        Span<byte> b = stackalloc byte[4];
        while (true)
        {
            System.Security.Cryptography.RandomNumberGenerator.Fill(b);
            uint id = BinaryPrimitives.ReadUInt32BigEndian(b);
            if (id != 0 && used?.Invoke(id) != true) return id;
        }
    }

    /// <summary>A hello with another id: the callee takes the caller's from its first (see <see cref="TestId"/>).</summary>
    private bool TookCallersId(in PathProbe.Header h)
    {
        if (h.Type != PathProbe.Kind.Hello || h.TestId == 0) return false;
        if (IsCaller)
        {
            ClaimId?.Invoke(h.TestId);
            return false;
        }
        lock (_lock)
        {
            if (_tookId || _phase != Phase.Hello || _firstTheirsAt >= 0) return false;
            if (ClaimId?.Invoke(h.TestId) == false) return false;
            _testId = h.TestId;
            _tookId = true;
        }
        Say($"taking the caller's test id ({h.TestId:x8})");
        return true;
    }

    /// <summary>This end's half of the path: known once the call's media is up (ICE's pair), after the test is made.</summary>
    public void SetPath(PathHalf path) { lock (_lock) _ourPath = path; }

    // ---- The schedule ----

    private Phase _phase = Phase.Hello;
    private long _phaseAt;
    private long _firstTheirsAt = -1, _lastTheirsAt = -1;
    private bool _theyHeardOurHello;
    private byte _theirStep = StepIdle;
    private int _theirCarriesKbps;
    private bool _theirOverloaded;
    private long _resultsAt = -1;
    private bool _reportDue, _reported;
    private string? _aborted;
    private int _abortCode, _abortsLeft;
    private long _now;

    public Phase CurrentPhase { get { lock (_lock) return _phase; } }
    public bool Light => _ours.Metered || _theirCaps?.Metered == true;
    private int Ceiling => Math.Min(_ours.CeilingKbps, _theirCaps?.CeilingKbps ?? _ours.CeilingKbps);
    private long BudgetBytes => 1024L * Math.Min(_ours.BudgetKB, _theirCaps?.BudgetKB ?? _ours.BudgetKB);
    private long HoldUs => Light ? 1_000_000 : 1_500_000;
    private bool WeSendIn(Phase p) => p == (IsCaller ? Phase.CallerSends : Phase.CalleeSends);

    /// <summary>The report's due: the runner sends it (see <see cref="BuildReport"/>). Once.</summary>
    public bool ReportDue { get { lock (_lock) return _reportDue && !_reported; } }
    /// <summary>Why the test stopped early, if it did.</summary>
    public string? Aborted { get { lock (_lock) return _aborted; } }
    /// <summary>All this end has to send is sent (its report too): the runner can stop.</summary>
    public bool Quiet { get { lock (_lock) return _reported && _abortsLeft == 0; } }

    /// <summary>Stops the test: abort packets go three times, and the report (what there is) is due.</summary>
    public void Abort(int code)
    {
        lock (_lock)
        {
            if (_aborted != null || _reported) return;
            _aborted = AbortReasons[Math.Clamp(code, 1, AbortReasons.Length - 1)];
            // A ramp under way: what it got to is still a finding (at least the last clean step).
            if (_tx is Tx.Ramp or Tx.Drain or Tx.Hold or Tx.HoldCheck && _sent.Outcome == "not-run")
            {
                _sent.Outcome = "stopped";
                _sent.CarriesLoadKbps = _sent.LastCleanKbps;
                _sent.CarriesKbps = Math.Max(_sent.PeakKbps, _sent.LastCleanKbps);
            }
            _abortCode = code;
            _abortsLeft = 3;
            _reportDue = true;
            Say($"stopped: {_aborted}");
        }
    }

    // ---- Sending (this end's direction out) ----

    private enum Tx { Idle, Ramp, Drain, Hold, HoldCheck, Both, Done }
    private Tx _tx = Tx.Idle;
    private int _step;
    private long _stepUntil, _modeAt, _holdEnd, _checkUntil, _stopAt = -1;
    private int _holdKbps, _bothKbps;
    private bool _holdLower, _drainThenHold;
    private double _credit;
    private long _nextBurst, _nextHeartbeat, _nextHello;
    private ushort _burst;
    private uint _seqLoad, _seqHb, _seqHello, _seqAbort;
    private long _loadBytesSent;
    private long _tcpDropPackets, _tcpDropBytes, _tcpDropsAtStep;

    private sealed class TxWindow { public Tx Mode; public byte Step; public Phase Phase; public int TargetKbps; public int LoadPackets, HbPackets; public long LoadBytes, HbBytes; }
    private sealed class FbWindow { public int Rx, Lost; public long LoadBytes, OtherBytes; public double MinQ, MedQ, MaxQ; public int CapKbps; }
    private sealed class StepStat { public int Windows, Rx, Lost, CleanRun; public long Started; }
    private readonly Dictionary<uint, TxWindow> _txWin = new();
    private readonly SortedDictionary<uint, FbWindow> _fb = new();
    private readonly Dictionary<int, StepStat> _steps = new();
    private uint _fbNewest, _fbChecked;
    private bool _fbAny;
    private long _lastFeedbackAt = -1;
    private readonly List<(long At, double Ms, Tx Mode, Phase Phase)> _rtts = new();
    private int _overT;
    private readonly List<double> _helloQueues = new();
    private int _helloRx, _helloLost;

    private int _helloWindows;
    private bool _overloaded, _slowHeartbeats, _feedbackLate;
    private readonly PathSenderView _sent = new();
    private readonly List<int> _restRates = new();
    private (int Windows, int Rx, int Lost, long Bytes, double MaxQ, long LastWindow) _hold;
    private (int Windows, int Rx, int Lost, double MaxQ) _both;

    /// <summary>T: how much standing queue the delay rules allow. The larger of 25 ms and the hello's 95th percentile, so a jittery link gets more room.</summary>
    private double T => Math.Max(QueueFloorMs, _helloQueues.Count == 0 ? 0 : RttStats.Pct(_helloQueues.OrderBy(x => x).ToList(), 0.95));

    private double HelloLoss => _helloRx + _helloLost == 0 ? 0 : (double)_helloLost / (_helloRx + _helloLost);

    /// <summary>The TURN TCP relay's drops at this end so far (RtpIceChannel's counters): counted as lost.</summary>
    public void SetTcpDrops(long packets, long bytes)
    {
        lock (_lock)
        {
            if (packets > _tcpDropPackets && _tx == Tx.Ramp)
            {
                var st = Stat(_step);
                st.Lost += (int)(packets - _tcpDropPackets);
                st.CleanRun = 0;
            }
            _tcpDropPackets = packets;
            _tcpDropBytes = bytes;
        }
    }

    /// <summary>
    /// What's due to be sent by <paramref name="nowUs"/>: payloads, each with its RTP timestamp
    /// (90 kHz) and marker bit. Called often (every few ms) by the runner's sending thread.
    /// </summary>
    public List<(byte[] Payload, uint Timestamp, bool Marker)> Poll(long nowUs)
    {
        var due = new List<(byte[], uint, bool)>();
        lock (_lock)
        {
            _now = nowUs;
            if (_abortsLeft > 0)
            {
                for (; _abortsLeft > 0; _abortsLeft--) due.Add((Packet(PathProbe.Kind.Abort, ++_seqAbort, [(byte)_abortCode]), Ts(nowUs), true));
                return due;
            }
            if (_aborted != null || _reported && _theirReportIn) return due;
            Schedule(nowUs);
            SenderTimers(nowUs);

            // Hellos five times a second until the far end's feedback says it has ours, then once a second (for a late start).
            if (_phase <= Phase.CalleeSends && nowUs >= _nextHello)
            {
                _nextHello = nowUs + (_theyHeardOurHello ? 1_000_000 : HelloEveryUs);
                due.Add((Packet(PathProbe.Kind.Hello, ++_seqHello, HelloBody()), Ts(nowUs), true));
            }
            if (nowUs >= _nextHeartbeat)
            {
                _nextHeartbeat = Math.Max(_nextHeartbeat + (_slowHeartbeats ? SlowHeartbeatUs : HeartbeatUs), nowUs - HeartbeatUs);
                var hb = Packet(PathProbe.Kind.Heartbeat, ++_seqHb, Feedback(nowUs));
                CountSent(nowUs, hb.Length, load: false);
                due.Add((hb, Ts(nowUs), true));
            }
            int kbps = LoadKbps;
            if (kbps > 0)
            {
                if (_nextBurst == 0 || nowUs - _nextBurst > 100_000) _nextBurst = nowUs;
                while (nowUs >= _nextBurst)
                {
                    _nextBurst += BurstUs;
                    _credit = Math.Min(_credit + kbps * 1000.0 / 8 / 30, 4 * PathProbe.LoadSize + kbps * 1000.0 / 8 / 30);
                    int n = (int)(_credit / PathProbe.LoadSize);
                    if (n == 0) continue;
                    if (_loadBytesSent + (long)n * PathProbe.LoadSize > BudgetBytes) { OutOfBudget(nowUs); break; }
                    _credit -= n * PathProbe.LoadSize;
                    _burst++;
                    for (int i = 0; i < n; i++)
                    {
                        var p = Packet(PathProbe.Kind.Load, ++_seqLoad, null, (byte)i, (byte)Math.Min(n, 255), (uint)kbps);
                        _loadBytesSent += p.Length;
                        CountSent(nowUs, p.Length, load: true);
                        due.Add((p, Ts(nowUs), i == n - 1));
                    }
                }
            }
            else _credit = 0;
        }
        return due;
    }

    private static uint Ts(long us) => (uint)(us * 9 / 100);

    private byte[] Packet(PathProbe.Kind kind, uint seq, byte[]? body, byte index = 0, byte count = 1, uint target = 0)
    {
        int size = kind == PathProbe.Kind.Load ? PathProbe.LoadSize
            : kind == PathProbe.Kind.Heartbeat ? Math.Max(PathProbe.HeartbeatSize, PathProbe.HeaderSize + (body?.Length ?? 0))
            : PathProbe.HeaderSize + (body?.Length ?? 0);
        var b = new byte[size];
        new PathProbe.Header
        {
            Type = kind, Phase = (byte)_phase, Step = StepByte, TestId = TestId, Seq = seq, SendUs = (uint)_now,
            Burst = _burst, Index = index, Count = count, TargetKbps = target != 0 ? target : (uint)LoadKbps,
        }.Write(b);
        if (kind == PathProbe.Kind.Load) Buffer.BlockCopy(_fill, PathProbe.HeaderSize, b, PathProbe.HeaderSize, size - PathProbe.HeaderSize);
        else body?.CopyTo(b, PathProbe.HeaderSize);
        return b;
    }

    private byte StepByte => _tx switch
    {
        Tx.Ramp => (byte)_step,
        Tx.Drain => StepDrain,
        Tx.Hold or Tx.HoldCheck => _holdLower ? StepHoldLower : StepHold,
        Tx.Both => StepBoth,
        Tx.Done => StepDone,
        _ => StepIdle,
    };

    /// <summary>The load's rate now, kbit/s, or 0 for heartbeats only.</summary>
    private int LoadKbps => _tx switch
    {
        Tx.Ramp when _now >= _modeAt => RampKbps[_step],
        Tx.Hold => _holdKbps,
        Tx.Both => _bothKbps,
        _ => 0,
    };

    private void CountSent(long nowUs, int bytes, bool load)
    {
        uint n = (uint)(nowUs / WindowUs);
        if (!_txWin.TryGetValue(n, out var w))
            _txWin[n] = w = new TxWindow { Mode = _tx == Tx.Ramp && nowUs < _modeAt ? Tx.Idle : _tx, Step = StepByte, Phase = _phase, TargetKbps = LoadKbps };
        if (load) { w.LoadPackets++; w.LoadBytes += bytes; }
        else { w.HbPackets++; w.HbBytes += bytes; }
    }

    private byte[] HelloBody() => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new HelloInfo(_ours, _ourPath)));
    private sealed record HelloInfo(PathCaps Caps, PathHalf Path);

    private void Say(string text) => Log?.Invoke($"path test: {text}");
    private void SayDir(string text) => Log?.Invoke($"path test: {(IsCaller ? "caller" : "callee")} → {(IsCaller ? "callee" : "caller")}: {text}");

    /// <summary>The caller's schedule (the callee follows the phase in the caller's packets), and the test's time limits.</summary>
    private void Schedule(long now)
    {
        if (_phase == Phase.Results)
        {
            if (_resultsAt >= 0 && now - _resultsAt >= ReportWaitUs && !_reportDue) _reportDue = true;
            return;
        }
        if (!IsCaller)
        {
            // The caller gone quiet: report what there is.
            if (now >= TestMaxUs + 5_000_000 || _lastTheirsAt >= 0 && now - _lastTheirsAt > 10_000_000) EnterResults(now);
            else if (_firstTheirsAt < 0 && now >= HelloMaxUs + 5_000_000) Abort(5);
            return;
        }
        if (now >= TestMaxUs) { SayDir("the test's time is up"); EnterResults(now); return; }
        switch (_phase)
        {
            case Phase.Hello:
                bool enough = _firstTheirsAt >= 0 && now - _firstTheirsAt >= HelloMinUs && _rtts.Count >= 10 && _theirCaps != null && _theyHeardOurHello;
                if (enough || now >= HelloMaxUs && (_theirCaps != null || now >= HelloMaxUs + 2_000_000 && _firstTheirsAt >= 0)) SetPhase(Phase.CallerSends, now);
                else if (now >= HelloMaxUs && _firstTheirsAt < 0) Abort(5);
                break;
            case Phase.CallerSends:
                if (_tx == Tx.Done || now - _phaseAt > DirectionMaxUs) SetPhase(Phase.CalleeSends, now);
                break;
            case Phase.CalleeSends:
                if (_theirStep == StepDone || now - _phaseAt > DirectionMaxUs)
                {
                    bool both = !Light && !_overloaded && !_theirOverloaded && _sent.Outcome == "carries" && _sent.CarriesKbps >= 200 && _theirCarriesKbps >= 200;
                    if (both) SetPhase(Phase.BothWays, now);
                    else EnterResults(now);
                }
                break;
            case Phase.BothWays:
                if (now - _phaseAt >= BothUs + 300_000) EnterResults(now);
                break;
        }
    }

    private void SetPhase(Phase p, long now)
    {
        if (p <= _phase) return;
        _phase = p;
        _phaseAt = now;
        if (p == Phase.Results) { _resultsAt = now; _tx = _tx is Tx.Idle ? Tx.Idle : Tx.Done; return; }
        // Our turn's over (the caller moved on after its time limit): stop sending load.
        if (!WeSendIn(p) && _tx is Tx.Ramp or Tx.Drain or Tx.Hold or Tx.HoldCheck)
        {
            // What it got to is still a finding: at least the last clean step, and a way back too slow to say more.
            if (_sent.Outcome == "not-run")
            {
                _sent.Outcome = "timed-out";
                _sent.CarriesLoadKbps = _sent.LastCleanKbps;
                _sent.CarriesKbps = Math.Max(_sent.PeakKbps, _sent.LastCleanKbps);
            }
            SayDir($"out of time{(_sent.LastCleanKbps > 0 ? $": at least {PathSummary.Rate(_sent.CarriesKbps)}" : "")}");
            _tx = Tx.Done;
        }
        if (WeSendIn(p)) StartSending(now);
        if (p == Phase.BothWays) StartBoth(now);
    }

    private void EnterResults(long now)
    {
        if (_phase == Phase.Results) return;
        SetPhase(Phase.Results, now);
    }

    private void StartSending(long now)
    {
        if (_tx != Tx.Idle) return;
        if (_overloaded)
        {
            _sent.Outcome = "overloaded";
            _sent.RestKbps = RestKbps();
            SayDir($"skipped: the heartbeats and the audio alone queue (about {PathSummary.Rate(_sent.RestKbps)} gets through)");
            _tx = Tx.Done;
            return;
        }
        _tx = Tx.Ramp;
        _step = 0;
        while (_step > 0 && RampKbps[_step] > Ceiling) _step--;
        // Steps start on a window boundary, so each window is one step's.
        _modeAt = (now / WindowUs + 1) * WindowUs;
        _stepUntil = _modeAt + StepUs;
        Stat(0).Started = _modeAt;
        _tcpDropsAtStep = _tcpDropPackets;
        SayDir($"ramp from {PathSummary.Rate(RampKbps[0])} (top {PathSummary.Rate(Ceiling)}, T {T:0} ms)");
    }

    private void StartBoth(long now)
    {
        if (_sent.Outcome != "carries" || _sent.CarriesLoadKbps < 100) return;
        _bothKbps = (int)(_sent.CarriesLoadKbps * 0.7);
        _tx = Tx.Both;
        _modeAt = now;
        _both = default;
        SayDir($"both ways: {PathSummary.Rate(_bothKbps)} for 2 s");
    }

    private StepStat Stat(int step) => _steps.TryGetValue(step, out var s) ? s : _steps[step] = new StepStat();

    /// <summary>The sender's timers: the ramp's steps, no feedback, the drain and hold's ends.</summary>
    private void SenderTimers(long now)
    {
        bool sending = _tx is Tx.Ramp or Tx.Hold or Tx.Both;
        // No feedback for a second (or four base round trips): stop sending load at once. Nothing for 5 s ends the direction.
        long since = now - Math.Max(_lastFeedbackAt, _modeAt);
        double baseRtt = _rtts.Count == 0 ? 0 : _rtts.Where(r => r.Phase == Phase.Hello).Select(r => r.Ms).DefaultIfEmpty(_rtts.Min(r => r.Ms)).Min();
        long noFeedback = Math.Max(1_000_000, (long)(4 * baseRtt * 1000));
        if (sending && now >= _modeAt && since > noFeedback)
        {
            if (_tx == Tx.Both) { _tx = Tx.Done; return; }
            StopRamp(now, "no-feedback", $"no feedback for {since / 1000} ms");
            return;
        }
        if (_tx is Tx.Ramp or Tx.Drain or Tx.Hold or Tx.HoldCheck && (_lastFeedbackAt < 0 ? now - _phaseAt : now - _lastFeedbackAt) > NothingBackUs)
        {
            _sent.Outcome = "nothing-back";
            SayDir("nothing came back for 5 s");
            _tx = Tx.Done;
            return;
        }
        switch (_tx)
        {
            case Tx.Ramp when now >= _stepUntil:
            {
                var st = Stat(_step);
                // Up once feedback covering half the step has come back clean: its last two windows.
                if (st.CleanRun >= 2)
                {
                    _sent.LastCleanKbps = RampKbps[_step];
                    if (_step + 1 >= RampKbps.Length || RampKbps[_step + 1] > Ceiling)
                    {
                        StopRamp(now, "ceiling", $"reached the top, {PathSummary.Rate(RampKbps[_step])}");
                        break;
                    }
                    _step++;
                    _stepUntil = (now / WindowUs) * WindowUs + StepUs;
                    if (_stepUntil <= now) _stepUntil += WindowUs;
                    Stat(_step).Started = now;
                    _tcpDropsAtStep = _tcpDropPackets;
                    SayDir($"step {_step + 1}: {PathSummary.Rate(RampKbps[_step])}");
                }
                else if (now - st.Started > 4 * StepUs && st.Windows >= 6)
                {
                    // Never two clean windows running, but no rule's stopped it either: it's as far as it goes.
                    StopRamp(now, "delay", "never steady at this step");
                }
                else
                {
                    // Not enough feedback yet: hold this step a window longer rather than climb blind.
                    if (st.Windows < 2 && !_feedbackLate) { _feedbackLate = true; SayDir($"waiting for feedback at {PathSummary.Rate(RampKbps[_step])}"); }
                    _stepUntil += WindowUs;
                }
                break;
            }
            case Tx.Drain when now - _stopAt >= DrainMaxUs:
                if (!_drainThenHold) { _sent.DrainMs = (int)(DrainMaxUs / 1000); _sent.DrainOver = true; }
                AfterDrain(now);
                break;
            case Tx.Hold when now >= _holdEnd:
                _tx = Tx.HoldCheck;
                _checkUntil = now + HoldCheckWaitUs;
                break;
            case Tx.HoldCheck when now >= _checkUntil:
                DecideHold(now);
                break;
            case Tx.Both when now - _modeAt >= BothUs:
                _tx = Tx.Done;
                break;
        }
    }

    private void StopRamp(long now, string reason, string why)
    {
        if (_tx != Tx.Ramp) return;
        _stopAt = now;
        _sent.StopReason = reason;
        _sent.StopKbps = RampKbps[_step];
        _sent.StopQueueMs = Math.Round(_fb.Count == 0 ? 0 : _fb.Last().Value.MinQ, 1);
        SayDir($"stopped at {PathSummary.Rate(RampKbps[_step])}: {why}");
        if (reason == "ceiling") { _sent.DrainMs = 0; StartHold(now, RampKbps[_step]); return; }
        _tx = Tx.Drain;
        _modeAt = now;
    }

    private void OutOfBudget(long now)
    {
        SayDir("the byte budget ran out");
        if (_tx == Tx.Ramp)
        {
            _sent.Outcome = "budget";
            _sent.StopReason = "budget";
            _sent.StopKbps = RampKbps[_step];
            _sent.CarriesLoadKbps = _sent.LastCleanKbps;
            _sent.CarriesKbps = Math.Max(_sent.PeakKbps, _sent.LastCleanKbps);
            _tx = Tx.Done;
        }
        else if (_tx == Tx.Hold) { _tx = Tx.HoldCheck; _checkUntil = now + HoldCheckWaitUs; }
        else if (_tx == Tx.Both) _tx = Tx.Done;
    }

    private void AfterDrain(long now)
    {
        if (now - _lastFeedbackAt > 2_000_000)
        {
            _sent.Outcome = "nothing-back";
            SayDir("no feedback since the ramp stopped");
            _tx = Tx.Done;
            return;
        }
        if (_drainThenHold)
        {
            _drainThenHold = false;
            StartHold(now, _holdKbps);
            return;
        }
        SayDir($"drained in {_sent.DrainMs} ms{(_sent.DrainOver ? " (or more)" : "")}");
        if (_sent.LastCleanKbps == 0)
        {
            // Even the first step overloaded the path: what got through is the answer.
            _sent.Outcome = "first-step";
            _sent.CarriesKbps = _sent.PeakKbps;
            SayDir($"even {PathSummary.Rate(RampKbps[0])} was too much: about {PathSummary.Rate(_sent.PeakKbps)} got through");
            _tx = Tx.Done;
            return;
        }
        int hold = _sent.PeakLoadKbps > 0 ? Math.Min(_sent.LastCleanKbps, (int)(0.9 * _sent.PeakLoadKbps)) : _sent.LastCleanKbps;
        StartHold(now, Math.Max(hold, 50));
    }

    private void StartHold(long now, int kbps)
    {
        _holdKbps = kbps;
        _tx = Tx.Hold;
        _modeAt = now;
        _holdEnd = now + HoldUs;
        _hold = (0, 0, 0, 0, 0, -1);
        SayDir($"hold at {PathSummary.Rate(kbps)}{(_holdLower ? " (the lower one)" : "")}");
    }

    private void DecideHold(long now)
    {
        if (_tx != Tx.HoldCheck) return;
        double loss = _hold.Rx + _hold.Lost == 0 ? 0 : (double)_hold.Lost / (_hold.Rx + _hold.Lost);
        bool pass = _hold.Windows >= 3 && _hold.MaxQ <= T && loss < 0.01;
        int delivered = _hold.Windows == 0 ? 0 : (int)(_hold.Bytes * 8 / (_hold.Windows * WindowUs / 1000.0));
        if (pass)
        {
            _sent.Outcome = "carries";
            _sent.CarriesLoadKbps = _holdKbps;
            _sent.CarriesKbps = Math.Max(delivered, _holdKbps);
            _sent.RttHoldMs = Median(_rtts.Where(r => r.Mode is Tx.Hold or Tx.HoldCheck && r.Phase == (IsCaller ? Phase.CallerSends : Phase.CalleeSends)).Select(r => r.Ms));
            SayDir($"hold passed: carries {PathSummary.Rate(_sent.CarriesKbps)} ({PathSummary.Rate(_holdKbps)} of load)");
            _tx = Tx.Done;
        }
        else if (!_holdLower)
        {
            SayDir($"hold failed (queue {_hold.MaxQ:0} ms, loss {loss * 100:0.0}%, {_hold.Windows} windows): trying three quarters");
            _holdLower = true;
            _holdKbps = (int)(_holdKbps * 0.75);
            _drainThenHold = true;
            _tx = Tx.Drain;
            _stopAt = now;
            _modeAt = now;
        }
        else
        {
            _sent.Outcome = "less-than";
            _sent.CarriesLoadKbps = _holdKbps;
            _sent.CarriesKbps = Math.Max(delivered, _holdKbps);
            SayDir($"the lower hold failed too: less than {PathSummary.Rate(_sent.CarriesKbps)}");
            _tx = Tx.Done;
        }
    }

    private static double? Median(IEnumerable<double> xs)
    {
        var s = xs.OrderBy(x => x).ToList();
        return s.Count == 0 ? null : Math.Round(RttStats.Pct(s, 0.5), 1);
    }

    /// <summary>What arrived at the far end while only the heartbeats and the audio went: the median of its 500 ms rates in the hello.</summary>
    private int RestKbps() => _restRates.Count == 0 ? 0 : _restRates.OrderBy(x => x).ElementAt(_restRates.Count / 2);

    /// <summary>Feedback from the far end on our direction: the round trip, and the rules.</summary>
    private void OnFeedback(long now, in Fb f)
    {
        _lastFeedbackAt = now;
        _theyHeardOurHello |= f.HeardHello;
        // What arrived over their last 500 ms: at rest, and the peak while we ramp (by arrival, which is what the bottleneck passed).
        if (_phase == Phase.Hello && _tx == Tx.Idle && f.RateKbps > 0) _restRates.Add(f.RateKbps);
        if (_tx is Tx.Ramp or Tx.Drain)
        {
            _sent.PeakKbps = Math.Max(_sent.PeakKbps, f.RateKbps);
            _sent.PeakLoadKbps = Math.Max(_sent.PeakLoadKbps, f.LoadRateKbps);
        }
        if (f.EchoUs != 0)
        {
            double rtt = (now - f.EchoUs - f.HoldUs) / 1000.0;
            if (rtt >= 0 && rtt < 60_000) _rtts.Add((now, rtt, _tx, _phase));
        }
        foreach (var w in f.Windows)
        {
            _fb[w.N] = w.W;
            if (!_fbAny || w.N > _fbNewest) { _fbNewest = w.N; _fbAny = true; }
        }
        // A window is settled once two newer ones have been seen: by then its losses have been declared.
        while (_fbAny && _fbChecked + 2 <= _fbNewest)
        {
            uint n = _fbChecked++;
            if (_fb.TryGetValue(n, out var fw) && _txWin.TryGetValue(n, out var tw)) Settled(now, n, tw, fw);
        }
    }

    private void Settled(long now, uint n, TxWindow tw, FbWindow f)
    {
        double lossW = f.Rx + f.Lost == 0 ? 0 : (double)f.Lost / (f.Rx + f.Lost);
        if (tw.Phase == Phase.Hello && tw.Mode == Tx.Idle)
        {
            _helloQueues.Add(f.MaxQ);
            _helloRx += f.Rx;
            _helloLost += f.Lost;
            _helloWindows++;
            // The heartbeats and the audio alone queue (or lose): no ramp this way, and fewer heartbeats.
            if (_helloWindows >= 8)
            {
                var q = _helloQueues;
                bool growing = f.MinQ > QueueDeepMs && q.Count >= 6 && f.MinQ - q[^6] > 50;
                bool losing = _helloLost >= 5 && HelloLoss > 0.10;
                if ((growing || losing) && !_overloaded)
                {
                    _overloaded = _slowHeartbeats = true;
                    SayDir($"at rest the queue grows ({f.MinQ:0} ms) or loses ({HelloLoss * 100:0}%): heartbeats down to 5 a second");
                }
            }
            if (f.MinQ > T * 2) _slowHeartbeats = true;
        }
        if (tw.Mode == Tx.Ramp && _tx == Tx.Ramp)
        {
            var st = Stat(tw.Step);
            st.Windows++;
            st.Rx += f.Rx;
            st.Lost += f.Lost;
            bool windowLossy = f.Lost >= 2 && lossW > 0.05;
            bool overT = f.MinQ > T;
            st.CleanRun = overT || f.Lost > 0 ? 0 : st.CleanRun + 1;
            _overT = overT ? _overT + 1 : 0;
            double stepLoss = st.Rx + st.Lost == 0 ? 0 : (double)st.Lost / (st.Rx + st.Lost);
            if (f.MinQ > QueueDeepMs) StopRamp(now, "deep-delay", $"standing queue {f.MinQ:0} ms");
            else if (_overT >= 3) StopRamp(now, "delay", $"standing queue over {T:0} ms three windows running ({f.MinQ:0} ms)");
            else if (windowLossy) StopRamp(now, "loss", $"{lossW * 100:0}% lost in a window");
            else if (st.Lost >= 3 && stepLoss > 0.02 && stepLoss > 2 * HelloLoss) StopRamp(now, "loss", $"{stepLoss * 100:0.0}% lost in the step");
        }
        else if (tw.Mode == Tx.Drain && _tx == Tx.Drain && n * WindowUs >= _stopAt && f.MinQ <= T)
        {
            if (!_drainThenHold) _sent.DrainMs = (int)Math.Max(0, (n * WindowUs - _stopAt) / 1000);
            AfterDrain(now);
        }
        else if (tw.Mode is Tx.Hold && _tx is Tx.Hold or Tx.HoldCheck && tw.TargetKbps == _holdKbps)
        {
            // The first window of a hold is the rate settling: not judged.
            if (_hold.LastWindow < 0) { _hold.LastWindow = n; return; }
            _hold.Windows++;
            _hold.Rx += f.Rx;
            _hold.Lost += f.Lost;
            _hold.Bytes += f.LoadBytes + f.OtherBytes;
            _hold.MaxQ = Math.Max(_hold.MaxQ, f.MinQ);
            _hold.LastWindow = n;
            if (_tx == Tx.HoldCheck && _txWin.Keys.Where(k => _txWin[k].Mode == Tx.Hold).DefaultIfEmpty(0u).Max() <= n) DecideHold(now);
        }
        else if (tw.Mode == Tx.Both)
        {
            _both.Windows++;
            _both.Rx += f.Rx;
            _both.Lost += f.Lost;
            _both.MaxQ = Math.Max(_both.MaxQ, f.MinQ);
        }
    }

    // ---- Receiving (their direction in) ----

    private sealed class RxWindow
    {
        public int Packets, Lost;
        public long LoadBytes, OtherBytes;
        public readonly List<long> Delays = new();
        public readonly List<int> Caps = new();
        public byte Phase, Step = StepIdle;
        public uint TargetKbps;
        public long FirstAt = -1;
        public readonly List<double> AudioAdded = new();
    }

    /// <summary>One sequence counter's gaps, with 50 ms allowed for reordering before a gap counts as lost.</summary>
    private sealed class SeqTrack
    {
        public uint Highest;
        public bool Any;
        public readonly Dictionary<uint, (long At, uint Window)> Missing = new();
        public readonly HashSet<uint> Declared = new();
        public readonly Queue<uint> Recent = new();
        public readonly HashSet<uint> Seen = new();
        public long Lost, Reordered, Duplicates, MaxDisplacement, Runs;
        private uint _lastLost;
        private bool _lostAny;

        public void Add(uint seq, long now, uint window)
        {
            if (!Any) { Any = true; Highest = seq; Remember(seq); return; }
            if (seq > Highest)
            {
                for (uint s = Math.Max(Highest + 1, seq > 2000 ? seq - 2000 : 0); s < seq; s++) Missing[s] = (now, window);
                Highest = seq;
                Remember(seq);
            }
            else if (Missing.Remove(seq)) { Reordered++; MaxDisplacement = Math.Max(MaxDisplacement, Highest - seq); Remember(seq); }
            else if (Declared.Remove(seq)) { Lost--; Reordered++; MaxDisplacement = Math.Max(MaxDisplacement, Highest - seq); Remember(seq); }
            else if (Seen.Contains(seq)) Duplicates++;
        }

        private void Remember(uint seq)
        {
            if (!Seen.Add(seq)) return;
            Recent.Enqueue(seq);
            if (Recent.Count > 4096) Seen.Remove(Recent.Dequeue());
        }

        /// <summary>Gaps older than the allowance count as lost, against the window that showed them.</summary>
        public void Sweep(long now, Action<uint> lostIn)
        {
            foreach (var (seq, (at, window)) in Missing.Where(m => now - m.Value.At > ReorderUs).ToList())
            {
                Missing.Remove(seq);
                Declared.Add(seq);
                Lost++;
                if (!_lostAny || seq != _lastLost + 1) Runs++;
                _lastLost = seq;
                _lostAny = true;
                lostIn(window);
            }
        }
    }

    private readonly SortedDictionary<uint, RxWindow> _rxWin = new();
    private uint _rxNewest;
    private bool _rxAny;
    private long _minDelay = long.MaxValue;
    private readonly SeqTrack _seqL = new(), _seqH = new();
    private uint _echoSend;
    private long _echoAt = -1;
    private long _rxLoadPackets, _rxLoadBytes, _rxHbPackets, _rxHbBytes, _rxAudioPackets, _rxAudioBytes;
    private ushort _curBurst;
    private long _burstFirst = -1, _burstLast, _burstBytes;
    private int _burstCount;
    private uint _burstWindow;
    private (double J, long LastArr, long LastSend, bool Any) _jRest, _jHold;
    private (double J, long LastArr, long LastTs, bool Any) _jAudio;
    private long _audioMinTransit = long.MaxValue;
    private long _audioExtTs = -1;
    private uint _audioLastTs;
    private readonly Dictionary<long, (long Bytes, long Load, byte Step)> _arrivals = new();   // 50 ms buckets by arrival
    private bool _theirReportIn;
    private (long Bytes, long First, long Last) _audioRest = (0, -1, -1);

    /// <summary>Which of their packets' windows a packet arriving now counts in (audio has none of its own).</summary>
    private uint _lastRxWindow;

    /// <summary>A probe packet from them (the RTP payload), as it arrived, and its size on the wire (estimated, with the headers).</summary>
    public void OnProbe(ReadOnlySpan<byte> payload, long nowUs, int wireBytes)
    {
        if (!PathProbe.Header.TryRead(payload, out var h)) return;
        if (h.TestId != TestId && !TookCallersId(h)) return;
        lock (_lock)
        {
            _now = nowUs;
            if (_firstTheirsAt < 0) _firstTheirsAt = nowUs;
            _lastTheirsAt = nowUs;
            if (h.Type == PathProbe.Kind.Abort)
            {
                if (_aborted == null && !_reported)
                {
                    int code = payload.Length > PathProbe.HeaderSize ? payload[PathProbe.HeaderSize] : 1;
                    _aborted = code == 1 ? "the other end stopped it" : AbortReasons[Math.Clamp(code, 1, AbortReasons.Length - 1)];
                    _reportDue = true;
                    Say($"they stopped the test ({_aborted})");
                }
                return;
            }
            // The callee follows the caller's phase; either end learns what the other's sender is doing.
            if (!IsCaller && h.Phase > (byte)_phase && h.Phase <= (byte)Phase.Results) SetPhase((Phase)h.Phase, nowUs);
            _theirStep = h.Step;
            if (h.Type == PathProbe.Kind.Hello)
            {
                if (_theirCaps == null && TryHello(payload[PathProbe.HeaderSize..], out var caps, out var path))
                {
                    _theirCaps = caps;
                    _theirPath = path;
                    if (Light) Log?.Invoke($"path test: light mode ({(caps.Metered && !_ours.Metered ? "their" : "a")} network is metered)");
                }
                return;
            }
            uint n = h.SendUs / (uint)WindowUs;
            long delay = nowUs - h.SendUs;
            _minDelay = Math.Min(_minDelay, delay);
            if (!_rxWin.TryGetValue(n, out var w)) _rxWin[n] = w = new RxWindow { Phase = h.Phase, Step = h.Step, TargetKbps = h.TargetKbps, FirstAt = nowUs };
            if (!_rxAny || n > _rxNewest) { _rxNewest = n; _rxAny = true; }
            _lastRxWindow = n;
            w.Packets++;
            w.Delays.Add(delay);
            _echoSend = h.SendUs;
            _echoAt = nowUs;
            Arrived(nowUs, wireBytes, h.Step, h.Type == PathProbe.Kind.Load);
            if (h.Type == PathProbe.Kind.Load)
            {
                _rxLoadPackets++;
                _rxLoadBytes += wireBytes;
                w.LoadBytes += wireBytes;
                _seqL.Add(h.Seq, nowUs, n);
                Burst(h, nowUs, wireBytes, n);
            }
            else
            {
                _rxHbPackets++;
                _rxHbBytes += wireBytes;
                w.OtherBytes += wireBytes;
                _seqH.Add(h.Seq, nowUs, n);
                if (h.Step is StepHold or StepHoldLower) Jitter(ref _jHold, h, nowUs);
                else if (h.Phase == (byte)Phase.Hello) Jitter(ref _jRest, h, nowUs);
                if (Fb.TryRead(payload[PathProbe.HeaderSize..], out var fb))
                {
                    _theirCarriesKbps = fb.CarriesKbps;
                    _theirOverloaded = fb.Overloaded;
                    OnFeedback(nowUs, fb);
                }
            }
        }
    }

    private static void Jitter(ref (double J, long LastArr, long LastSend, bool Any) j, PathProbe.Header h, long now)
    {
        if (j.Any)
        {
            double d = (now - j.LastArr) - ((long)h.SendUs - j.LastSend);
            j.J += (Math.Abs(d) - j.J) / 16;
        }
        j = (j.J, now, h.SendUs, true);
    }

    private void Burst(PathProbe.Header h, long now, int bytes, uint window)
    {
        if (h.Burst != _curBurst || _burstFirst < 0)
        {
            FinishBurst();
            _curBurst = h.Burst;
            _burstFirst = now;
            _burstLast = now;
            _burstBytes = 0;
            _burstCount = 1;
            _burstWindow = window;
            return;
        }
        _burstLast = now;
        _burstBytes += bytes;
        _burstCount++;
        if (_burstCount >= h.Count) FinishBurst();
    }

    /// <summary>A burst of three or more is a packet train: its bytes after the first over the spread of their arrivals.</summary>
    private void FinishBurst()
    {
        if (_burstFirst >= 0 && _burstCount >= 3 && _burstLast > _burstFirst && _rxWin.TryGetValue(_burstWindow, out var w))
            w.Caps.Add((int)Math.Min(int.MaxValue, _burstBytes * 8 * 1000 / (_burstLast - _burstFirst)));
        _burstFirst = -1;
    }

    private void Arrived(long now, int bytes, byte step, bool load)
    {
        long bucket = now / 50_000;
        _arrivals.TryGetValue(bucket, out var a);
        _arrivals[bucket] = (a.Bytes + bytes, a.Load + (load ? bytes : 0), step);
    }

    /// <summary>What's arrived from them over the last 500 ms (the ten whole 50 ms buckets before now), kbit/s: everything, and the load alone.</summary>
    private (int All, int Load) ArrivalRate(long now)
    {
        long cur = now / 50_000, all = 0, load = 0;
        for (long k = cur - 10; k < cur; k++)
            if (_arrivals.TryGetValue(k, out var a)) { all += a.Bytes; load += a.Load; }
        return ((int)(all * 8 / 500), (int)(load * 8 / 500));
    }

    /// <summary>One of the call's audio packets from them: its RTP timestamp at its clock rate, its size on the wire, when it arrived.</summary>
    public void OnAudio(uint rtpTimestamp, int clockRate, int wireBytes, long nowUs)
    {
        if (clockRate <= 0) return;
        lock (_lock)
        {
            _rxAudioPackets++;
            _rxAudioBytes += wireBytes;
            if (_phase == Phase.Hello)
                _audioRest = (_audioRest.Bytes + (_audioRest.First < 0 ? 0 : wireBytes), _audioRest.First < 0 ? nowUs : _audioRest.First, nowUs);
            if (_rxAny && _rxWin.TryGetValue(_lastRxWindow, out var w)) w.OtherBytes += wireBytes;
            Arrived(nowUs, wireBytes, _theirStep, false);
            // Extended timestamp, then transit (arrival less send time): only its changes mean anything.
            if (_audioExtTs < 0) _audioExtTs = rtpTimestamp;
            else _audioExtTs += (int)(rtpTimestamp - _audioLastTs);
            _audioLastTs = rtpTimestamp;
            long sentUs = _audioExtTs * 1_000_000 / clockRate;
            long transit = nowUs - sentUs;
            _audioMinTransit = Math.Min(_audioMinTransit, transit);
            if (_rxAny && _rxWin.TryGetValue(_lastRxWindow, out var aw)) aw.AudioAdded.Add((transit - _audioMinTransit) / 1000.0);
            if (_jAudio.Any)
            {
                double d = (nowUs - _jAudio.LastArr) - (sentUs - _jAudio.LastTs);
                _jAudio.J += (Math.Abs(d) - _jAudio.J) / 16;
            }
            _jAudio = (_jAudio.J, nowUs, sentUs, true);
        }
    }

    // ---- Feedback (in every heartbeat): what we've had of their direction ----

    private readonly struct Fb
    {
        public bool HeardHello { get; init; }
        public bool Done { get; init; }
        public bool Overloaded { get; init; }
        public int CarriesKbps { get; init; }
        public long EchoUs { get; init; }
        public long HoldUs { get; init; }
        public int RateKbps { get; init; }
        public int LoadRateKbps { get; init; }
        public List<(uint N, FbWindow W)> Windows { get; init; }

        // flags, pad, carries (u32), totals (10 × u32), echo send and hold (u32 each), what arrived
        // over the last 500 ms (everything and the load, kbit/s, u32 each), n, then n windows of 32 bytes.
        internal const int Fixed = 2 + 4 + 40 + 8 + 8 + 1, Per = 32;

        public static bool TryRead(ReadOnlySpan<byte> b, out Fb f)
        {
            f = default;
            if (b.Length < Fixed) return false;
            int n = b[Fixed - 1];
            if (n > 3 || b.Length < Fixed + n * Per) return false;
            var ws = new List<(uint, FbWindow)>(n);
            for (int i = 0; i < n; i++)
            {
                var w = b.Slice(Fixed + i * Per, Per);
                ws.Add((BinaryPrimitives.ReadUInt32BigEndian(w), new FbWindow
                {
                    Rx = BinaryPrimitives.ReadUInt16BigEndian(w[4..]),
                    LoadBytes = BinaryPrimitives.ReadUInt32BigEndian(w[6..]),
                    OtherBytes = BinaryPrimitives.ReadUInt32BigEndian(w[10..]),
                    Lost = BinaryPrimitives.ReadUInt16BigEndian(w[14..]),
                    MinQ = BinaryPrimitives.ReadUInt32BigEndian(w[16..]) / 10.0,
                    MedQ = BinaryPrimitives.ReadUInt32BigEndian(w[20..]) / 10.0,
                    MaxQ = BinaryPrimitives.ReadUInt32BigEndian(w[24..]) / 10.0,
                    CapKbps = (int)BinaryPrimitives.ReadUInt32BigEndian(w[28..]),
                }));
            }
            f = new Fb
            {
                HeardHello = (b[0] & 1) != 0, Done = (b[0] & 2) != 0, Overloaded = (b[0] & 4) != 0,
                CarriesKbps = (int)BinaryPrimitives.ReadUInt32BigEndian(b[2..]),
                EchoUs = BinaryPrimitives.ReadUInt32BigEndian(b[46..]),
                HoldUs = BinaryPrimitives.ReadUInt32BigEndian(b[50..]),
                RateKbps = (int)BinaryPrimitives.ReadUInt32BigEndian(b[54..]),
                LoadRateKbps = (int)BinaryPrimitives.ReadUInt32BigEndian(b[58..]),
                Windows = ws,
            };
            return true;
        }
    }

    /// <summary>A heartbeat's feedback on their direction: running totals, the last three windows, and the echo.</summary>
    private byte[] Feedback(long now)
    {
        _seqL.Sweep(now, LostIn);
        _seqH.Sweep(now, LostIn);
        var last = _rxWin.Keys.Reverse().Take(3).Reverse().ToList();
        var b = new byte[Fb.Fixed + last.Count * Fb.Per];
        b[0] = (byte)((_theirCaps != null ? 1 : 0) | (_tx == Tx.Done ? 2 : 0) | (_overloaded ? 4 : 0));
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(2), (uint)(_sent.Outcome == "carries" ? _sent.CarriesKbps : 0));
        uint[] totals = [(uint)_rxLoadPackets, (uint)_rxLoadBytes, (uint)_rxHbPackets, (uint)_rxHbBytes, (uint)_rxAudioPackets, (uint)_rxAudioBytes,
            _seqL.Highest, (uint)(_seqL.Lost + _seqH.Lost), (uint)(_seqL.Reordered + _seqH.Reordered), (uint)(_seqL.Duplicates + _seqH.Duplicates)];
        for (int i = 0; i < totals.Length; i++) BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(6 + i * 4), totals[i]);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(46), _echoAt < 0 ? 0 : _echoSend);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(50), _echoAt < 0 ? 0 : (uint)(now - _echoAt));
        var (all, load) = ArrivalRate(now);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(54), (uint)all);
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(58), (uint)load);
        b[Fb.Fixed - 1] = (byte)last.Count;
        for (int i = 0; i < last.Count; i++)
        {
            var w = _rxWin[last[i]];
            var q = Queues(w);
            var s = b.AsSpan(Fb.Fixed + i * Fb.Per);
            BinaryPrimitives.WriteUInt32BigEndian(s, last[i]);
            BinaryPrimitives.WriteUInt16BigEndian(s[4..], (ushort)Math.Min(w.Packets, ushort.MaxValue));
            BinaryPrimitives.WriteUInt32BigEndian(s[6..], (uint)w.LoadBytes);
            BinaryPrimitives.WriteUInt32BigEndian(s[10..], (uint)w.OtherBytes);
            BinaryPrimitives.WriteUInt16BigEndian(s[14..], (ushort)Math.Min(w.Lost, ushort.MaxValue));
            BinaryPrimitives.WriteUInt32BigEndian(s[16..], (uint)(q.Min * 10));
            BinaryPrimitives.WriteUInt32BigEndian(s[20..], (uint)(q.Med * 10));
            BinaryPrimitives.WriteUInt32BigEndian(s[24..], (uint)(q.Max * 10));
            BinaryPrimitives.WriteUInt32BigEndian(s[28..], (uint)(w.Caps.Count == 0 ? 0 : w.Caps.OrderBy(x => x).ElementAt(w.Caps.Count / 2)));
        }
        return b;
    }

    private void LostIn(uint window)
    {
        if (_rxWin.TryGetValue(window, out var w)) w.Lost++;
    }

    /// <summary>A window's queue: each packet's one-way delay less the least seen, ms. The smallest is the standing queue.</summary>
    private (double Min, double Med, double Max) Queues(RxWindow w)
    {
        if (w.Delays.Count == 0 || _minDelay == long.MaxValue) return (0, 0, 0);
        var q = w.Delays.Select(d => (d - _minDelay) / 1000.0).OrderBy(x => x).ToList();
        return (q[0], q[q.Count / 2], q[^1]);
    }

    private static bool TryHello(ReadOnlySpan<byte> body, out PathCaps caps, out PathHalf path)
    {
        caps = PathCaps.For(false);
        path = PathHalf.Plain;
        try
        {
            if (JsonSerializer.Deserialize<HelloInfo>(body) is not { } h) return false;
            (caps, path) = (h.Caps, h.Path);
            return true;
        }
        catch { return false; }
    }

    // ---- Results ----

    /// <summary>Their report has come (the runner's INFO): nothing more to wait for once ours has gone.</summary>
    public void TheirReportArrived() { lock (_lock) _theirReportIn = true; }

    /// <summary>This end's report: its direction out as sent, its direction in as received. Marks the report sent.</summary>
    public PathReport BuildReport(long nowUs)
    {
        lock (_lock)
        {
            _reported = true;
            _now = nowUs;
            _seqL.Sweep(nowUs + ReorderUs * 2, LostIn);
            _seqH.Sweep(nowUs + ReorderUs * 2, LostIn);
            FinishBurst();
            var sent = _sent;
            if (sent.Outcome == "not-run" && _overloaded) { sent.Outcome = "overloaded"; sent.RestKbps = RestKbps(); }
            sent.RestKbps = sent.RestKbps == 0 ? RestKbps() : sent.RestKbps;
            sent.RttRest = RttStats.Of(_rtts.Where(r => r.Phase == Phase.Hello).Select(r => r.Ms));
            var mine = IsCaller ? Phase.CallerSends : Phase.CalleeSends;
            sent.RttPeakMs = _rtts.Where(r => r.Phase == mine && r.Mode is Tx.Ramp or Tx.Drain).Select(r => (double?)r.Ms).Max();
            sent.TcpDropPackets = _tcpDropPackets;
            sent.TcpDropBytes = _tcpDropBytes;
            sent.FeedbackLate = _feedbackLate;
            if (_both.Windows > 0)
            {
                sent.BothKbps = _bothKbps;
                sent.BothQueueMs = Math.Round(_both.MaxQ, 1);
                sent.BothLossPct = Math.Round(100.0 * _both.Lost / Math.Max(1, _both.Rx + _both.Lost), 2);
            }
            sent.Windows = _fb.Where(kv => _txWin.ContainsKey(kv.Key)).Select(kv => UpPoint(kv.Key, kv.Value)).ToList();
            var r = new PathReport
            {
                TestId = TestId,
                Role = IsCaller ? "caller" : "callee",
                Path = _ourPath,
                Caps = _ours,
                Light = Light,
                Sent = sent,
                Received = Received(),
                Aborted = _aborted,
                DurationMs = nowUs / 1000,
            };
            Log?.Invoke($"path test: report: ↑ {sent.Outcome} {PathSummary.Rate(sent.CarriesKbps)}, ↓ peak {PathSummary.Rate(r.Received.PeakKbps)}, queue {r.Received.MaxQueueMs:0} ms, loss {r.Received.LossPct:0.0}%");
            return r;
        }
    }

    private PathWindow UpPoint(uint n, FbWindow f)
    {
        var t = _txWin[n];
        return new PathWindow(n, t.TargetKbps, (int)(f.LoadBytes * 8 / 100),
            Math.Round(f.MinQ, 1), f.Rx + f.Lost == 0 ? 0 : Math.Round(100.0 * f.Lost / (f.Rx + f.Lost), 1), ModeName(t.Step));
    }

    private PathWindow DownPoint(uint n, RxWindow w) =>
        new(n, (int)w.TargetKbps, (int)(w.LoadBytes * 8 / 100),
            Math.Round(Queues(w).Min, 1), w.Packets + w.Lost == 0 ? 0 : Math.Round(100.0 * w.Lost / (w.Packets + w.Lost), 1), ModeName(w.Step));

    private static string ModeName(byte step) => step switch
    {
        < StepDrain => "ramp",
        StepDrain => "drain",
        StepHold or StepHoldLower => "hold",
        StepBoth => "both",
        StepDone => "done",
        _ => "rest",
    };

    private PathReceiverView Received()
    {
        var v = new PathReceiverView
        {
            Received = _rxLoadPackets + _rxHbPackets,
            Lost = _seqL.Lost + _seqH.Lost,
            Reordered = _seqL.Reordered + _seqH.Reordered,
            ReorderMax = Math.Max(_seqL.MaxDisplacement, _seqH.MaxDisplacement),
            Duplicates = _seqL.Duplicates + _seqH.Duplicates,
            JitterRestMs = Math.Round(_jRest.J / 1000, 1),
            JitterHoldMs = _jHold.Any ? Math.Round(_jHold.J / 1000, 1) : null,
            AudioJitterMs = _jAudio.Any ? Math.Round(_jAudio.J / 1000, 1) : null,
        };
        v.LossPct = v.Received + v.Lost == 0 ? 0 : Math.Round(100.0 * v.Lost / (v.Received + v.Lost), 2);
        long runs = _seqL.Runs + _seqH.Runs;
        v.LossBursty = v.Lost >= 3 && runs > 0 && (double)v.Lost / runs >= 1.5;
        static bool Ramping(byte s) => s < StepDrain || s == StepDrain;
        var theirs = _rxWin.Where(kv => kv.Value.Phase == (byte)(IsCaller ? Phase.CalleeSends : Phase.CallerSends)).ToList();
        v.MaxQueueMs = Math.Round(theirs.Where(kv => Ramping(kv.Value.Step)).Select(kv => Queues(kv.Value).Min).DefaultIfEmpty(0).Max(), 1);
        var rest = _rxWin.Values.Where(w => w.Phase == (byte)Phase.Hello).ToList();
        int restRx = rest.Sum(w => w.Packets), restLost = rest.Sum(w => w.Lost);
        v.LossRestPct = restRx + restLost == 0 ? 0 : Math.Round(100.0 * restLost / (restRx + restLost), 2);
        var hold = theirs.Where(kv => kv.Value.Step is StepHold or StepHoldLower).Select(kv => kv.Value).ToList();
        if (hold.Count > 0)
        {
            int rx = hold.Sum(w => w.Packets), lost = hold.Sum(w => w.Lost);
            v.LossHoldPct = Math.Round(100.0 * lost / Math.Max(1, rx + lost), 2);
            v.AudioAddedHoldMs = Median(hold.SelectMany(w => w.AudioAdded));
        }
        var ramp = theirs.Where(kv => Ramping(kv.Value.Step)).SelectMany(kv => kv.Value.AudioAdded).ToList();
        if (ramp.Count > 0) v.AudioAddedPeakMs = Math.Round(ramp.Max(), 1);
        var both = _rxWin.Values.Where(w => w.Phase == (byte)Phase.BothWays && w.Step == StepBoth).ToList();
        if (both.Count > 0)
        {
            v.BothQueueMs = Math.Round(both.Max(w => Queues(w).Min), 1);
            int rx = both.Sum(w => w.Packets), lost = both.Sum(w => w.Lost);
            v.BothLossPct = Math.Round(100.0 * lost / Math.Max(1, rx + lost), 2);
        }
        // The peak: the most over any ten 50 ms buckets (500 ms) while they ramped.
        var buckets = _arrivals.OrderBy(kv => kv.Key).ToList();
        int peak = 0;
        for (int i = 0; i < buckets.Count; i++)
        {
            if (!Ramping(buckets[i].Value.Step)) continue;
            long sum = 0;
            for (int j = i; j < buckets.Count && buckets[j].Key < buckets[i].Key + 10; j++) sum += buckets[j].Value.Bytes;
            peak = Math.Max(peak, (int)(sum * 8 / 500));
        }
        v.PeakKbps = peak;
        // The audio at rest: what arrived of it in the hello (the first packet starts the clock).
        if (_audioRest.Last > _audioRest.First + 200_000) v.AudioKbps = (int)(_audioRest.Bytes * 8 * 1000 / (_audioRest.Last - _audioRest.First));
        v.Windows = _rxWin.Select(kv => DownPoint(kv.Key, kv.Value)).ToList();
        return v;
    }

    // ---- What the page shows as it goes ----

    /// <summary>The test as it stands, for the page: the phase, each direction's mode and step, and the windows since those given.</summary>
    public PathProgress Progress(uint upAfter, uint downAfter)
    {
        lock (_lock)
        {
            var up = _fb.Where(kv => kv.Key > upAfter && _txWin.ContainsKey(kv.Key) && kv.Key + 1 <= _fbNewest).Select(kv => UpPoint(kv.Key, kv.Value)).ToList();
            var down = _rxWin.Where(kv => kv.Key > downAfter && kv.Key + 1 <= _rxNewest).Select(kv => DownPoint(kv.Key, kv.Value)).ToList();
            return new PathProgress((int)_phase, ModeName(StepByte), LoadKbps, ModeName(_theirStep), _rtts.Count == 0 ? null : Math.Round(_rtts[^1].Ms, 1), up, down);
        }
    }
}

/// <summary>The test as it stands: phase 0–4, what each end's sender is doing, the latest round trip, and new windows each way.</summary>
public sealed record PathProgress(int Phase, string UpMode, int UpKbps, string DownMode, double? RttMs, List<PathWindow> Up, List<PathWindow> Down);
