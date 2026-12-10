using System.Diagnostics;

namespace SIPSorcery.Softphone.iOS;

/// <summary>
/// Keeps a call's audio going out when the microphone gives nothing: none allowed, or the audio
/// engine restarting or given up. Build 2 sent nothing at all once its engine had stopped, so
/// the desktop heard nothing. Once the microphone has given nothing for <see cref="After"/>,
/// <see cref="Due"/> says how much to send, paced by the clock in whole 20 ms frames; when the
/// microphone gives something again, <see cref="Heard"/> stands the clock down. The send thread
/// fills what it says with silence or the test tone. Times are <see cref="Stopwatch"/> ticks,
/// so the Windows test harness can drive it.
/// </summary>
public sealed class ClockSender
{
    /// <summary>
    /// How long the microphone can give nothing before the clock takes over: longer than a
    /// tap's buffers (about 100 ms), so the clock doesn't send between them.
    /// </summary>
    public static readonly TimeSpan After = TimeSpan.FromMilliseconds(250);

    private long _heardAt;
    private long _from = -1;    // When the clock took over, or -1.
    private long _sent;         // Samples sent since then.
    private int _rate;

    /// <summary>True while the clock's doing the sending.</summary>
    public bool Active => _from >= 0;

    /// <summary>The microphone gave something. True if the clock was sending until now.</summary>
    public bool Heard(long now)
    {
        _heardAt = now;
        bool was = Active;
        _from = -1;
        return was;
    }

    /// <summary>
    /// The samples to send now at <paramref name="rate"/> (0 when there's no call to send to):
    /// a multiple of 20 ms, or 0. After a stall it sends at most 200 ms and lets the rest go.
    /// </summary>
    public int Due(long now, int rate)
    {
        if (rate <= 0)
        {
            // No call yet: the wait starts when there is one.
            _from = -1;
            _heardAt = now;
            return 0;
        }
        if (!Active)
        {
            if (now - _heardAt < (long)(After.TotalSeconds * Stopwatch.Frequency)) return 0;
            Begin(now, rate);
        }
        else if (rate != _rate) Begin(now, rate);

        long due = (long)((now - _from) * (double)rate / Stopwatch.Frequency) - _sent;
        long most = rate / 5;
        if (due > most)
        {
            _sent += due - most;
            due = most;
        }
        int frame = rate / 50;
        int n = (int)(due - due % frame);
        _sent += n;
        return n;
    }

    private void Begin(long now, int rate)
    {
        _from = now;
        _sent = 0;
        _rate = rate;
    }
}

/// <summary>The test tone: 440 Hz at a quarter of full scale, a fifth of a second each second.</summary>
public sealed class Beep
{
    private double _phase;
    private long _sample;

    /// <summary>Writes the next <paramref name="samples"/>.Length samples of the tone at <paramref name="rate"/>.</summary>
    public void Fill(Span<float> samples, int rate)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            bool on = _sample++ % rate < rate / 5;
            samples[i] = on ? 0.25f * (float)Math.Sin(_phase) : 0f;
            _phase += 2 * Math.PI * 440 / rate;
        }
        _phase %= 2 * Math.PI;
    }
}
