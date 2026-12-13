namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// A first jitter buffer for a call's incoming audio (PLAN.md section 2: "What the browser gave
/// for free"). Packets are decoded as they arrive and written in at their RTP timestamp; the
/// speaker side reads samples out at its own pace.
/// </summary>
/// <remarks>
/// <para>The target is a margin: how much audio should still be waiting at the worst moment of
/// each second, just before the next packet lands. What it does:</para>
/// <list type="bullet">
/// <item>Starts playing once it holds the target plus a packet.</item>
/// <item>Puts packets that arrive out of order in their place.</item>
/// <item>Conceals a lost packet by repeating the last 10 ms, fading out over 50 ms, then silence, and
/// crossfades back into the real audio when it resumes.</item>
/// <item>A packet that arrives after its time is dropped, and the target and the delay go up by
/// how late it was. Running dry (a Wi-Fi stall) raises the target by 20 ms and fills up to it
/// again before playing on. Up to 300 ms.</item>
/// <item>Each second it compares the smallest margin with the target: 20 ms over it for two
/// seconds and it skips the excess, up to 40 ms; 10 ms under, and it inserts 10 ms. That follows the drift between
/// their clock and ours, and brings the delay down after a burst. It waits for a quiet moment to
/// do either, for up to 2 s.</item>
/// <item>When the speaker side stops asking for audio for a while (a route change such as the
/// speaker going on, or the engine starting again), what piled up meanwhile goes at once, down to
/// the target plus a packet (<see cref="CatchUp"/>). The sound broke off anyway, and skipping 40 ms at a time
/// took 10 s to lose the 250 ms a speaker switch left behind.</item>
/// <item>A backlog, more than <see cref="BacklogMs"/> over the target plus a packet, goes too, down to
/// that: as it starts playing again after running dry, or after a second that never came near the
/// target (at a quiet moment, waiting at most 300 ms for one). A stall on a relay reached over TCP
/// loses nothing, it delivers the lot late and at once: on an iPhone on 5G (13 December 2026) a
/// 2 s stall left it holding 1.7 s, which skipping 40 ms at a time took a minute and a half to get
/// back from, the call that far behind meanwhile. Over UDP those packets would have been lost.</item>
/// <item>After 30 s with nothing late, it lowers the target by 5 ms, down to 20 ms.</item>
/// <item>With Opus, a lost packet's audio is made up by the codec as the next packet arrives
/// (its FEC, or Opus's concealment) and written in like any other (<see cref="Write"/>'s
/// recovered), so the repeat-and-fade here is only for what that didn't cover.</item>
/// </list>
/// <para>Not yet: time stretching (an insert repeats 10 ms, which can be heard in speech), or a
/// cleverer concealment for G.722 and G.711. Thread-safe: written from the RTP thread, read
/// from the audio one.</para>
/// </remarks>
public sealed class JitterBuffer
{
    private const int RingSeconds = 2;
    private const int CrossfadeMs = 3;
    private const float QuietLevel = 1e-4f;    // Mean square: -40 dBFS.
    private const int BacklogMs = 200;
    private const int RecoveredReachMs = 200;  // How far past what's arrived a lost packet's audio may go.

    private readonly object _lock = new();
    private readonly float[] _ring;
    private readonly bool[] _have;
    private readonly long _mask;
    private readonly int _ms;                  // Samples per millisecond.

    private bool _started, _playing, _everPlayed;
    private uint _ssrc, _lastTs;
    private long _extTs;                       // The newest RTP timestamp, unwrapped.
    private long _readPos, _maxPos;            // In samples: the next to play, and the end of the newest written.

    private int _target;
    private readonly int _minTarget, _maxTarget;
    private long _samplesRead, _lastTroubleAt, _lastLowerAt;

    // The smallest margin in each second of reading, this one and the last.
    private int _windowRead;
    private long _windowMin = long.MaxValue, _lastWindowMin = long.MaxValue;

    // An adjustment waiting for a quiet moment: + inserts, - skips; and when it was asked for.
    private int _pending;
    private bool _pendingBacklog;              // The skip waiting is a backlog's (DropBacklog).
    private long _pendingSince;
    private int _insert;                       // Samples still to insert (played without moving on).

    // Concealment: the last 10 ms played, replayed with a fade.
    private readonly float[] _history;
    private int _historyWrite, _replay, _missRun, _crossfade;
    private float _crossfadeGain;

    /// <summary>The rate of the decoded audio it holds, in samples a second.</summary>
    public int SampleRate { get; }
    /// <summary>The RTP clock rate of the stream (8,000 for G.722 although it's 16 kHz audio).</summary>
    public int RtpClockRate { get; }

    // Counters, for the log.
    public long Packets { get; private set; }
    public long LatePackets { get; private set; }
    public long ConcealedSamples { get; private set; }
    public long Underruns { get; private set; }
    public long UnderrunSamples { get; private set; }
    public long SkippedSamples { get; private set; }
    public long InsertedSamples { get; private set; }
    public long Resyncs { get; private set; }
    public long CatchUps { get; private set; }
    public long CatchUpSamples { get; private set; }
    public long Backlogs { get; private set; }
    public long BacklogSamples { get; private set; }
    /// <summary>Pieces of lost packets' audio made up by the codec and written in (<see cref="Write"/>'s recovered).</summary>
    public long Recovered { get; private set; }

    public JitterBuffer(int sampleRate, int rtpClockRate, int startTargetMs = 40, int minTargetMs = 20, int maxTargetMs = 300)
    {
        SampleRate = sampleRate;
        RtpClockRate = rtpClockRate;
        _ms = sampleRate / 1000;
        int size = 1;
        while (size < sampleRate * RingSeconds) size <<= 1;
        _ring = new float[size];
        _have = new bool[size];
        _mask = size - 1;
        _target = startTargetMs * _ms;
        _minTarget = minTargetMs * _ms;
        _maxTarget = maxTargetMs * _ms;
        _history = new float[10 * _ms];
    }

    /// <summary>The target margin now, in ms.</summary>
    public int TargetMs { get { lock (_lock) return _target / _ms; } }

    /// <summary>What's buffered now (written but not yet played), in ms.</summary>
    public int LevelMs { get { lock (_lock) return (int)(Math.Max(0, _maxPos - _readPos) / _ms); } }

    /// <summary>One line of its counters, for the log.</summary>
    public string Describe()
    {
        lock (_lock)
        {
            long ms(long samples) => samples / _ms;
            return $"jitter buffer: target {_target / _ms} ms, holding {Math.Max(0, _maxPos - _readPos) / _ms} ms; {Packets} packets, " +
                $"{LatePackets} late, concealed {ms(ConcealedSamples)} ms, ran dry {Underruns}× ({ms(UnderrunSamples)} ms), " +
                $"skipped {ms(SkippedSamples)} ms" +
                (CatchUps > 0 ? $" ({ms(CatchUpSamples)} ms of it catching up after the speaker stopped {CatchUps}×)" : "") +
                (Backlogs > 0 ? $" ({ms(BacklogSamples)} ms of it a backlog after a stall {Backlogs}×)" : "") +
                $", inserted {ms(InsertedSamples)} ms, {Resyncs} restarts" +
                (Recovered > 0 ? $", {Recovered} pieces of lost packets made up by the codec" : "");
        }
    }

    /// <summary>
    /// The speaker side stopped asking for audio for a while (a route change, the engine starting
    /// again), so what arrived meanwhile has piled up: drop it now, down to the target. Called
    /// from the render callback, before it reads; allocates nothing.
    /// </summary>
    public void CatchUp()
    {
        lock (_lock)
        {
            if (!_playing) return;
            // Keep the target plus a packet, as when it starts playing: the target is the margin
            // just before the next packet lands.
            long excess = _maxPos - _readPos - (_target + 20 * _ms);
            if (excess < 20 * _ms) return;
            Clear(_readPos, _readPos + excess);
            _readPos += excess;
            SkippedSamples += excess;
            CatchUpSamples += excess;
            CatchUps++;
            StartMeasuring();
        }
    }

    // What a stall held back, delivered all at once: playing it would keep the call that far
    // behind, so it goes, down to the target plus a packet.
    private void DropBacklog()
    {
        long excess = _maxPos - _readPos - (_target + 20 * _ms);
        if (excess > 0)
        {
            Clear(_readPos, _readPos + excess);
            _readPos += excess;
            SkippedSamples += excess;
            BacklogSamples += excess;
            Backlogs++;
        }
        StartMeasuring();
    }

    // Anything waiting to be skipped or inserted was measured before; start measuring again.
    private void StartMeasuring()
    {
        _pending = 0;
        _pendingBacklog = false;
        _insert = 0;
        _windowMin = _lastWindowMin = long.MaxValue;
        _windowRead = 0;
    }

    /// <summary>
    /// A packet's decoded audio, at its RTP timestamp. A new SSRC starts the buffer again.
    /// <paramref name="recovered"/> audio is a lost packet's, made up by the codec (Opus's FEC or
    /// concealment) when the next one came: if its time's passed it's dropped quietly, not counted
    /// as a late packet, since it wasn't the network that was late.
    /// </summary>
    public void Write(uint ssrc, uint timestamp, ReadOnlySpan<float> pcm, bool recovered = false)
    {
        if (pcm.IsEmpty) return;
        lock (_lock)
        {
            long ext;
            if (recovered && (!_started || ssrc != _ssrc)) return;
            if (!_started || ssrc != _ssrc)
            {
                if (_started) Resyncs++;
                _ssrc = ssrc;
                _lastTs = timestamp;
                _extTs = ext = timestamp;
                Reset(ToSamples(ext));
                _started = true;
            }
            else
            {
                ext = _extTs + (int)(timestamp - _lastTs);
                if (ext > _extTs)
                {
                    _extTs = ext;
                    _lastTs = timestamp;
                }
            }
            WriteAt(ToSamples(ext), pcm, recovered);
        }
    }

    private void WriteAt(long pos, ReadOnlySpan<float> pcm, bool recovered)
    {
        long end = pos + pcm.Length;
        if (recovered)
        {
            // A gap's audio, written just before the packet after it: only where nothing real is,
            // and not far beyond what's arrived (it's never more than a packet and 60 ms).
            if (end <= _readPos || pos - _maxPos > RecoveredReachMs * _ms || end - _readPos > _ring.Length) return;
            for (long p = Math.Max(pos, _readPos); p < end; p++)
            {
                long i = p & _mask;
                if (_have[i]) continue;
                _ring[i] = pcm[(int)(p - pos)];
                _have[i] = true;
            }
            if (end > _maxPos) _maxPos = end;
            Recovered++;
            return;
        }
        if (end <= _readPos)
        {
            // Too late to play. Wait longer from now on, by as much as it was late.
            LatePackets++;
            long late = _readPos - pos;
            if (_playing && late < _maxTarget)
            {
                _target = (int)Math.Min(_maxTarget, _target + late);
                _insert = (int)Math.Min(late + _insert, 100 * _ms);
                _lastTroubleAt = _samplesRead;
            }
            return;
        }
        if (!_playing && _maxPos <= _readPos && pos > _readPos)
        {
            // Empty and filling up, with a gap before this packet: packets lost while it ran dry,
            // or a pause in what they send. There's nothing to play there.
            Clear(_readPos, pos);
            _readPos = pos;
            _maxPos = pos;
        }
        else if (pos - _readPos > _ring.Length - pcm.Length)
        {
            // Far ahead of where it's playing (they paused for longer than it holds): start again there.
            Resyncs++;
            Reset(pos);
        }

        for (long p = Math.Max(pos, _readPos); p < end; p++)
        {
            long i = p & _mask;
            _ring[i] = pcm[(int)(p - pos)];
            _have[i] = true;
        }
        if (end > _maxPos) _maxPos = end;
        Packets++;
    }

    /// <summary>
    /// Fills <paramref name="output"/> with what's due to play now: the audio, concealment for
    /// what's missing, or silence before the first packet.
    /// </summary>
    public void Read(Span<float> output)
    {
        lock (_lock)
        {
            if (!_started)
            {
                output.Clear();
                return;
            }
            int i = 0;
            if (!_playing)
            {
                if (_maxPos - _readPos >= _target + 20 * _ms)
                {
                    _playing = _everPlayed = true;
                    _insert = 0;
                    _pending = 0;
                    _pendingBacklog = false;
                    // A stall's packets, all arriving at once: not to be played a second late.
                    if (_maxPos - _readPos > _target + (20 + BacklogMs) * _ms) DropBacklog();
                }
                else
                {
                    for (; i < output.Length; i++) output[i] = Conceal();
                    if (_everPlayed) UnderrunSamples += output.Length;
                    return;
                }
            }

            ApplyPending();
            for (; i < output.Length; i++)
            {
                if (_insert > 0)
                {
                    output[i] = Conceal();
                    _insert--;
                    InsertedSamples++;
                    continue;
                }
                if (_readPos >= _maxPos)
                {
                    // Ran dry: fill up to a longer target before playing on.
                    _playing = false;
                    Underruns++;
                    _lastTroubleAt = _samplesRead;
                    _target = Math.Min(_maxTarget, _target + 20 * _ms);
                    for (; i < output.Length; i++)
                    {
                        output[i] = Conceal();
                        UnderrunSamples++;
                    }
                    break;
                }
                long idx = _readPos & _mask;
                float s;
                if (_have[idx])
                {
                    s = _ring[idx];
                    _have[idx] = false;
                    if (_missRun > 0)
                    {
                        // Back from concealing: crossfade from where the concealment had got to.
                        _crossfadeGain = ConcealGain();
                        _crossfade = CrossfadeMs * _ms;
                        _missRun = 0;
                    }
                    if (_crossfade > 0)
                    {
                        float a = 1f - (float)_crossfade / (CrossfadeMs * _ms);
                        float c = _history[_replay] * _crossfadeGain;
                        _replay = (_replay + 1) % _history.Length;
                        s = a * s + (1 - a) * c;
                        _crossfade--;
                    }
                    _history[_historyWrite] = s;
                    _historyWrite = (_historyWrite + 1) % _history.Length;
                }
                else
                {
                    s = Conceal();
                    ConcealedSamples++;
                }
                output[i] = s;
                _readPos++;
            }

            _samplesRead += output.Length;
            Adapt(output.Length);
        }
    }

    // Once a second: compare the smallest margin with the target, and lower the target after a
    // long time without trouble.
    private void Adapt(int read)
    {
        if (!_playing) return;
        long margin = _maxPos - _readPos;
        if (margin < _windowMin) _windowMin = margin;
        _windowRead += read;
        if (_windowRead < SampleRate) return;

        long min = _windowMin;
        bool twoWindows = _lastWindowMin != long.MaxValue;
        long both = twoWindows ? Math.Min(_windowMin, _lastWindowMin) : _windowMin;
        _lastWindowMin = _windowMin;
        _windowMin = long.MaxValue;
        _windowRead = 0;

        if (_samplesRead - _lastTroubleAt > 30L * SampleRate && _samplesRead - _lastLowerAt > 30L * SampleRate && _target > _minTarget)
        {
            _target = Math.Max(_minTarget, _target - 5 * _ms);
            _lastLowerAt = _samplesRead;
        }
        if (_insert == 0 && _pending <= 0 && !_pendingBacklog && min > _target + (20 + BacklogMs) * _ms)
        {
            // A backlog (a stall's packets arriving after it started playing again): it goes at
            // the next quiet moment, taking the place of a smaller skip waiting for one.
            if (_pending == 0) _pendingSince = _samplesRead;
            _pending = -1;
            _pendingBacklog = true;
            return;
        }
        if (_pending != 0 || _insert > 0) return;
        if (twoWindows && both > _target + 20 * _ms) Ask(-(int)Math.Min(both - _target - 10 * _ms, 40 * _ms));
        else if (min < _target - 10 * _ms) Ask(10 * _ms);
    }

    private void Ask(int samples)
    {
        _pending = samples;
        _pendingSince = _samplesRead;
    }

    // Makes a waiting adjustment in a quiet moment (what was last played was quiet), or after 2 s
    // anyway; a backlog after 300 ms, since every moment it waits the call is that far behind.
    private void ApplyPending()
    {
        if (_pending == 0) return;
        if (!Quiet() && _samplesRead - _pendingSince < (_pendingBacklog ? SampleRate * 3 / 10 : 2L * SampleRate)) return;
        if (_pending > 0)
        {
            _insert += _pending;
        }
        else if (_pendingBacklog)
        {
            DropBacklog();   // As much as is over the target plus a packet now.
            return;
        }
        else
        {
            int skip = (int)Math.Min(-_pending, Math.Max(0, _maxPos - _readPos - _target));
            Clear(_readPos, _readPos + skip);
            _readPos += skip;
            SkippedSamples += skip;
            _lastWindowMin = long.MaxValue;
        }
        _pending = 0;
    }

    private bool Quiet()
    {
        float sum = 0;
        foreach (var s in _history) sum += s * s;
        return sum / _history.Length < QuietLevel;
    }

    private float Conceal()
    {
        if (_missRun == 0) _replay = _historyWrite;   // The oldest of the last 10 ms.
        float s = _history[_replay] * ConcealGain();
        _replay = (_replay + 1) % _history.Length;
        _missRun++;
        return s;
    }

    // The last 10 ms over again, fading to nothing over 50 ms.
    private float ConcealGain() => Math.Max(0f, 1f - (float)_missRun / (50 * _ms));

    private long ToSamples(long rtpTimestamp) => rtpTimestamp * SampleRate / RtpClockRate;

    private void Reset(long pos)
    {
        Array.Clear(_have);
        _readPos = pos;
        _maxPos = pos;
        _playing = false;
        StartMeasuring();
    }

    private void Clear(long from, long to)
    {
        if (to - from >= _have.Length)
        {
            Array.Clear(_have);
            return;
        }
        for (long p = from; p < to; p++) _have[p & _mask] = false;
    }
}
