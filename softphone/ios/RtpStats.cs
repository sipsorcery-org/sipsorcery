using System.Diagnostics;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// What arrived on a call's audio stream: packets, losses by sequence number, and the
/// interarrival jitter (RFC 3550 section 6.4.1), for the log.
/// </summary>
public sealed class RtpStats
{
    private readonly object _lock = new();
    private readonly int _clockRate;
    private bool _started;
    private uint _ssrc;
    private ushort _maxSeq;
    private long _cycles, _baseSeq;
    private double _jitter;                // In RTP timestamp units.
    private long _lastTransit;
    private long _lastArrivalTicks;

    public long Packets { get; private set; }
    public long Bytes { get; private set; }
    public long OutOfOrder { get; private set; }
    public long SsrcChanges { get; private set; }
    /// <summary>The longest gap between two packets, in ms.</summary>
    public double MaxGapMs { get; private set; }

    public RtpStats(int clockRate) => _clockRate = clockRate;

    public void Add(uint ssrc, ushort seq, uint timestamp, int payloadBytes)
    {
        long now = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (!_started || ssrc != _ssrc)
            {
                if (_started) SsrcChanges++;
                _started = true;
                _ssrc = ssrc;
                _maxSeq = seq;
                _baseSeq = seq;
                _cycles = 0;
                _jitter = 0;
                _lastTransit = Transit(now, timestamp);
                _lastArrivalTicks = now;
                Packets++;
                Bytes += payloadBytes;
                return;
            }

            Packets++;
            Bytes += payloadBytes;
            short delta = (short)(seq - _maxSeq);
            if (delta > 0)
            {
                if (seq < _maxSeq) _cycles += 65536;
                _maxSeq = seq;
            }
            else OutOfOrder++;

            double gap = (now - _lastArrivalTicks) * 1000.0 / Stopwatch.Frequency;
            if (gap > MaxGapMs) MaxGapMs = gap;
            _lastArrivalTicks = now;

            long transit = Transit(now, timestamp);
            long d = Math.Abs(transit - _lastTransit);
            _lastTransit = transit;
            _jitter += (d - _jitter) / 16.0;
        }
    }

    /// <summary>Packets expected from the sequence numbers so far, less those that came.</summary>
    public long Lost
    {
        get
        {
            lock (_lock)
            {
                if (!_started) return 0;
                long expected = _cycles + _maxSeq - _baseSeq + 1;
                return Math.Max(0, expected - Packets);
            }
        }
    }

    public double JitterMs { get { lock (_lock) return _jitter * 1000.0 / _clockRate; } }

    /// <summary>The longest gap since the last call, in ms; starts the next measurement.</summary>
    public double TakeMaxGapMs()
    {
        lock (_lock)
        {
            double g = MaxGapMs;
            MaxGapMs = 0;
            return g;
        }
    }

    // Arrival time in RTP units, less the packet's timestamp.
    private long Transit(long ticks, uint timestamp) => (long)(ticks * (double)_clockRate / Stopwatch.Frequency) - timestamp;
}
